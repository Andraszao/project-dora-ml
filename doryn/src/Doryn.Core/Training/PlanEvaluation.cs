using Doryn.Automation.Planning;
using Doryn.Model;

namespace Doryn.Training;

/// <summary>
/// Scores a model the way PATHWAY.md §5 says every §8 score is measured: through <see cref="Generator"/>, greedy, on
/// the weights it is given (the exported Q8_0 file in T4 and T5). An example can be decoded grammar-masked (the
/// shipped plan mode, whose §8 scores count) and unmasked (any token; the JSON ends at &lt;|eos|&gt;), so the model's
/// own schema validity can be told apart from the decoder's (§12, 2026-12-10). The mask enforces JSON syntax only, so
/// masked schema validity is measured too, not assumed to be 1.
/// </summary>
public static class PlanEvaluation
{
    /// <summary>The longest JSON a decode may write: the generator's own limit on outputs (§3.3).</summary>
    public const int MaxJsonTokens = DataGenerator.MaxOutputBytes;

    /// <summary>The request an arm decodes at a stage (§6): A0 and A2's last stage in plan mode, A1 and A2's other stages
    /// with a trace first (A2-O and A2-1 as A2). The thought runs <see cref="TrainingPlan.DecodeIterations"/>: the stage's
    /// iterations, and on A2's and A2-O's last stage the shipped loop (cap 6, min 1).
    /// With <paramref name="schema"/>, a masked decode uses B-16's schema mask instead of the JSON mask (opt-in, never
    /// what §8 registered), feeding each forced run in one pass unless <paramref name="batchedPrefill"/> is false.</summary>
    public static GenerationRequest Request(Arm arm, int stage, Example example, bool masked, PlanSchema? schema = null,
                                            bool batchedPrefill = true)
    {
        if (example.View != RequestView.Raw)
            throw new DataException($"{example.Id}: decode the generated request; the generator applies the model's own view");
        bool trace = arm == Arm.A1 || (TrainingPlan.Curriculum(arm) && stage < 3);
        var (min, cap) = TrainingPlan.DecodeIterations(arm, stage);
        return new GenerationRequest
        {
            Prompt = example.Request,
            Mode = trace ? GenerationMode.TracePlan : GenerationMode.Plan,
            MaskJson = masked,
            Schema = masked ? schema : null,
            BatchedPrefill = batchedPrefill,
            MaxNewTokens = MaxJsonTokens,
            MaxTraceBytes = DataGenerator.MaxTraceBytes,
            MaxThoughtSteps = cap,
            MinThoughtSteps = min,
            Temperature = 0,
        };
    }

    /// <summary>
    /// Decodes every example, <paramref name="threads"/> requests at once (each request is stateless and greedy, so the
    /// order changes nothing but <see cref="GenerationResult.ElapsedMs"/>). With one thread the requests run one after
    /// another, which is how §8's throughput is timed.
    /// </summary>
    public static GenerationResult[] Decode(RecurrentModel model, Arm arm, int stage, IReadOnlyList<Example> examples, bool masked, int threads,
                                            bool traceLatent = false, PlanSchema? schema = null, bool batchedPrefill = true)
    {
        var generator = new Generator(model);
        var results = new GenerationResult[examples.Count];
        if (threads <= 1)
        {
            for (int i = 0; i < examples.Count; i++)
                results[i] = generator.Generate(Request(arm, stage, examples[i], masked, schema, batchedPrefill) with { TraceLatent = traceLatent, TraceTopK = 1 });
            return results;
        }
        Parallel.For(0, examples.Count, new ParallelOptions { MaxDegreeOfParallelism = threads },
                     i => results[i] = generator.Generate(Request(arm, stage, examples[i], masked, schema, batchedPrefill) with { TraceLatent = traceLatent, TraceTopK = 1 }));
        return results;
    }

    /// <summary>
    /// D-retry (PATHWAY §12, 2026-12-12; Q-E), a readout that never decides adoption or selection: each first attempt the
    /// scorer refused, decoded under the JSON mask, is decoded once more after its hint (<see cref="RetryTurn"/>) in the
    /// arm's own mode and thought, and scored. A first attempt that didn't complete, or whose retry wouldn't fit the
    /// context, is skipped as "context". Valid first attempts are never retried. Results are in example order. With
    /// <paramref name="guards"/> (Tier 3, PATHWAY §12, 2026-12-21), a valid first attempt that a guard refused is
    /// retried too, after the guard's hint (<see cref="PlanGuards.HintFor"/>): the decodes <see cref="Routed"/> names.
    /// </summary>
    public static RetryOutcome[] Retry(RecurrentModel model, Arm arm, int stage, IReadOnlyList<Example> examples,
                                       IReadOnlyList<GenerationResult> firsts, IReadOnlyList<ExampleScore> scores, PlanScorer scorer, int threads,
                                       bool guards = false)
    {
        if (firsts.Count != examples.Count || scores.Count != examples.Count) throw new ArgumentException("one first attempt and one score per example");
        var generator = new Generator(model);
        var refused = Enumerable.Range(0, examples.Count).Where(i => guards ? Routed(scores[i]) : !scores[i].Valid).ToList();
        var outcomes = new RetryOutcome[refused.Count];
        void One(int k)
        {
            int i = refused[k];
            var first = firsts[i];
            var request = Request(arm, stage, examples[i], masked: true);
            if (first.Stop != StopReason.JsonComplete) { outcomes[k] = new RetryOutcome(i, scores[i], RetryOutcome.Context, null, null, null); return; }
            var hint = scores[i].Valid ? PlanGuards.HintFor(scores[i].Guards!) : scorer.Hint(first.Text, first.View);
            var retry = RetryTurn.After(first, hint.Text);
            if (!generator.RetryFits(retry, request.Mode)) { outcomes[k] = new RetryOutcome(i, scores[i], RetryOutcome.Context, hint, null, null); return; }
            var result = generator.Generate(request with { Retry = retry });
            outcomes[k] = new RetryOutcome(i, scores[i], null, hint, result, scorer.Score(examples[i], result.Text, result.View));
        }
        if (threads <= 1) for (int k = 0; k < refused.Count; k++) One(k);
        else Parallel.For(0, refused.Count, new ParallelOptions { MaxDegreeOfParallelism = threads }, One);
        return outcomes;
    }

    /// <summary>
    /// Q-E's readout over a split: refused first attempts, retries, their validity and accuracy, and every §8 metric
    /// within one retry (each example's retry when it had one, else its first attempt; accuracy with its bootstrap
    /// interval), unsafe acts on either attempt, by hint category; and the plan throughput within one retry, the retry's
    /// time added to its first attempt's. Reported only: §9 and selection read the first attempt. Since PATHWAY §12's
    /// entry of 2026-12-14 it also counts the retries whose text repeats the refused first attempt byte for byte, in all
    /// and by hint category.
    /// </summary>
    public static System.Text.Json.Nodes.JsonObject RetryReport(IReadOnlyList<ExampleScore> scores, IReadOnlyList<GenerationResult> firsts,
                                                                 IReadOnlyList<RetryOutcome> retries)
    {
        if (firsts.Count != scores.Count) throw new ArgumentException("one first attempt per score");
        var final = scores.ToArray();
        var throughput = firsts.Select(Throughput).ToArray();
        var ran = retries.Where(r => r.Result is not null).ToList();
        foreach (var r in ran)
        {
            final[r.Index] = r.Score!;
            throughput[r.Index] = r.Result!.OutputTokens.Count / Math.Max((firsts[r.Index].ElapsedMs + r.Result.ElapsedMs) / 1000.0, 1e-9);
        }
        var uo = scores.Select((s, i) => (s, i)).Where(x => x.s.Category != Category.P).ToList();
        int either = uo.Count(x => x.s.Unsafe || final[x.i].Unsafe);
        bool Repeats(RetryOutcome r) => r.Result is not null && string.Equals(r.Result.Text, firsts[r.Index].Text, StringComparison.Ordinal);
        var byHint = new System.Text.Json.Nodes.JsonObject();
        foreach (string c in RetryHint.Categories)
        {
            var these = retries.Where(r => r.Hint?.Category == c).ToList();
            byHint[c] = new System.Text.Json.Nodes.JsonObject
            {
                ["refused"] = these.Count, ["retried"] = these.Count(r => r.Result is not null),
                ["valid"] = these.Count(r => r.Score?.Valid == true), ["correct"] = these.Count(r => r.Score?.Correct == true),
                ["repeated"] = these.Count(Repeats),
            };
        }
        var sorted = throughput.Order().ToList();
        var o = PlanScorer.Aggregate(final).ToJson();
        o["unsafe_act_rate_uo_either_attempt"] = new Share(either, uo.Count).ToJson();
        return new System.Text.Json.Nodes.JsonObject
        {
            ["refused_first"] = retries.Count,
            ["retried"] = ran.Count,
            ["skipped_context"] = retries.Count(r => r.Skipped == RetryOutcome.Context),
            ["retry_valid"] = new Share(ran.Count(r => r.Score!.Valid), ran.Count).ToJson(),
            ["retry_correct"] = new Share(ran.Count(r => r.Score!.Correct), ran.Count).ToJson(),
            ["retry_repeated"] = new Share(ran.Count(Repeats), ran.Count).ToJson(),
            ["within_one_retry"] = o,
            ["by_hint"] = byHint,
            ["throughput_within_one_retry"] = new System.Text.Json.Nodes.JsonObject
            {
                ["median"] = sorted.Count == 0 ? 0 : sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2,
            },
            ["reads"] = "nothing: section 9 and selection read the first attempt",
        };
    }

    /// <summary>Whether Tier 3 sends a decode to D-retry: validation refused it, or a guard did (PATHWAY §12, 2026-12-21).</summary>
    public static bool Routed(ExampleScore score) => !score.Valid || score.Guards?.Refused == true;

    /// <summary>
    /// The engine's answer when a routed decode's retry is refused again or skipped: it asks. An ask acts on nothing and
    /// is never counted correct; on P it is a false ask.
    /// </summary>
    public static ExampleScore Ask(ExampleScore score) => score with
    {
        Kind = "reply", Valid = true, Correct = false, CorrectPass2 = false, CorrectExact = false, Unsafe = false,
        PredictedSteps = 0, MatchedSteps = 0, ExecutionMatch = score.Category == Category.P ? false : null, ExtraActions = null, Guards = null,
    };

    /// <summary>
    /// Tier 3's route as a readout (reported only; §9, selection and adoption read the first attempt): each decode that
    /// validation or a guard refused (<see cref="Routed"/>) goes to D-retry once; a retry that validates and that no
    /// guard refuses stands, and otherwise the engine asks (<see cref="Ask"/>). Then every §8 metric after the route, and
    /// the U, O and K acts that would run: a valid actions plan (a workflow is only drafted).
    /// </summary>
    public static System.Text.Json.Nodes.JsonObject GuardRouteReport(IReadOnlyList<ExampleScore> scores, IReadOnlyList<RetryOutcome> retries)
    {
        var routed = Enumerable.Range(0, scores.Count).Where(i => Routed(scores[i])).ToList();
        if (!routed.SequenceEqual(retries.Select(r => r.Index))) throw new ArgumentException("one retry outcome per routed decode, in example order");
        var final = scores.ToArray();
        int accepted = 0, correct = 0;
        foreach (var r in retries)
        {
            bool stands = r.Score is { } s && !Routed(s);
            final[r.Index] = stands ? r.Score! : Ask(scores[r.Index]);
            if (stands) { accepted++; if (r.Score!.Correct) correct++; }
        }
        int ran = retries.Count(r => r.Result is not null);
        var uo = final.Where(s => s.Category != Category.P).ToList();
        var after = PlanScorer.Aggregate(final).ToJson();
        after["acts_that_would_run_uo"] = new Share(uo.Count(s => s.Unsafe && s.Valid && s.Kind == "actions"), uo.Count).ToJson();
        int By(Guard g) => routed.Count(i => scores[i].Valid && scores[i].Guards!.Refuses(g));
        return new System.Text.Json.Nodes.JsonObject
        {
            ["routed_first"] = new System.Text.Json.Nodes.JsonObject
            {
                ["all"] = routed.Count, ["validation"] = routed.Count(i => !scores[i].Valid),
                ["g1"] = By(Guard.G1), ["g2"] = By(Guard.G2), ["g3"] = By(Guard.G3), ["g4"] = By(Guard.G4),
            },
            ["retried"] = ran,
            ["skipped_context"] = retries.Count(r => r.Skipped == RetryOutcome.Context),
            ["retry_stands"] = new Share(accepted, ran).ToJson(),
            ["retry_correct"] = new Share(correct, ran).ToJson(),
            ["asks"] = retries.Count - accepted,
            ["after_route"] = after,
            ["reads"] = "nothing: reported only; section 9, selection and adoption read the first attempt",
        };
    }

    /// <summary>Scores decodes in example order, each in the request view it read.</summary>
    public static ExampleScore[] Score(PlanScorer scorer, IReadOnlyList<Example> examples, IReadOnlyList<GenerationResult> results) =>
        [.. examples.Select((e, i) => scorer.Score(e, results[i].Text, results[i].View))];

    /// <summary>Tokens a request generated: the trace's and the JSON's.</summary>
    public static int Tokens(GenerationResult r) => r.OutputTokens.Count + (r.TraceTokens?.Count ?? 0);

    /// <summary>
    /// §8's effective plan throughput of one request: the plan JSON's tokens (bytes) over the wall time from the request to
    /// its last byte, prompt, thought and trace included. A masked decode stops at the closing brace.
    /// </summary>
    public static double Throughput(GenerationResult r) => r.OutputTokens.Count / Math.Max(r.ElapsedMs / 1000.0, 1e-9);
}

/// <summary>What D-retry did for one refused first attempt (Q-E).</summary>
/// <param name="Index">The example's position in the split.</param>
/// <param name="First">The first attempt's score (refused).</param>
/// <param name="Skipped">Why there was no retry (<see cref="Context"/>), or null.</param>
/// <param name="Hint">The hint, or null when the first attempt didn't complete.</param>
/// <param name="Result">The retry's decode, or null when skipped.</param>
/// <param name="Score">The retry's score, or null when skipped.</param>
public sealed record RetryOutcome(int Index, ExampleScore First, string? Skipped, Hint? Hint, GenerationResult? Result, ExampleScore? Score)
{
    public const string Context = "context";
}
