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
