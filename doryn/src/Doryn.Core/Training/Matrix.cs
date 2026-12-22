using System.Text.Json.Nodes;
using Doryn.Model;

namespace Doryn.Training;

/// <summary>
/// When a run exports its weights and how each export is decoded (PATHWAY.md §5, §6, §7 and the T2b entry of §12):
/// the raw and averaged weights after ⌊N·i/10⌋ steps for i = 1..10, each decoded at the stage of the last step it
/// trained, and A2's last-stage exports scored with the halting head on and off.
/// </summary>
public static class CheckpointSchedule
{
    /// <summary>Exports per run (§5: every N/10 steps).</summary>
    public const int Exports = 10;

    /// <summary>The steps taken before each export: ⌊N·i/count⌋ for i = 1..count, strictly increasing, the last one N.</summary>
    public static long[] Steps(long n, int count = Exports)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(n, count);
        return [.. Enumerable.Range(1, count).Select(i => n * i / count)];
    }

    /// <summary>The stage an export after <paramref name="step"/> steps is decoded at: the stage of its last step, step − 1.</summary>
    public static int Stage(Arm arm, long step, long n) => TrainingPlan.Stage(arm, Math.Max(0, step - 1), n);

    /// <summary><see cref="Stage(Arm, long, long)"/> under <paramref name="schedule"/>'s stages.</summary>
    public static int Stage(TrainingSchedule schedule, Arm arm, long step, long n) =>
        TrainingPlan.Stage(schedule, arm, step > 0 ? step - 1 : 0, n);

    /// <summary>
    /// The steps a run of <paramref name="schedule"/> exports after: the fractional schedule's <see cref="Steps(long, int)"/>
    /// with <paramref name="count"/> exports (at most N), or the horizon schedule's every 260 steps, whatever the count.
    /// </summary>
    public static long[] Steps(TrainingSchedule schedule, long n, int count) => schedule switch
    {
        TrainingSchedule.Fractional => Steps(n, (int)Math.Min(count, n)),
        TrainingSchedule.Horizon => Horizon.Exports(n),
        _ => throw new ArgumentOutOfRangeException(nameof(schedule)),
    };

    /// <summary>
    /// Whether §7's halting guard applies: the export decodes through a loop that can stop before its cap, which is A2's
    /// and A2-O's last stage only (<see cref="TrainingPlan.DecodeIterations"/>). A2-1's one iteration can't stop early.
    /// </summary>
    public static bool Guarded(Arm arm, long step, long n)
    {
        var (min, max) = TrainingPlan.DecodeIterations(arm, Stage(arm, step, n));
        return min < max;
    }

    /// <summary>An export's file stem: <c>step-01339-raw</c>.</summary>
    public static string Name(long step, bool averaged) => $"step-{step:D5}-{(averaged ? "avg" : "raw")}";
}

/// <summary>
/// §7's halting guard. Off means convergence and the cap only: the head's weight vector is zero and its bias −30, so
/// p_halt = σ(−30) ≈ 9.4e-14 and never reaches τ_p.
/// </summary>
public static class HaltingGuard
{
    /// <summary>The bias of a disabled head.</summary>
    public const float DisabledBias = -30f;

    /// <summary>The provenance suffix of weights whose head is disabled.</summary>
    public const string Suffix = " nohalt";

    /// <summary>The same weights with the halting head disabled; every other tensor is shared, byte for byte.</summary>
    public static ModelWeights Disable(ModelWeights w) => new()
    {
        Config = w.Config, Embed = w.Embed, Prelude = w.Prelude, Adapter = w.Adapter, Core = w.Core, StateNorm = w.StateNorm,
        HaltW = new float[w.Config.DModel], HaltB = DisabledBias, Coda = w.Coda, FinalNorm = w.FinalNorm,
        Provenance = w.Provenance + Suffix, Trained = w.Trained,
    };

    /// <summary>The head costs more than 1.0 point of accuracy: (correct off − correct on) / n &gt; 0.01, in integers.</summary>
    public static bool Costs(int correctOn, int correctOff, int examples)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(examples, 1);
        return 100L * (correctOff - correctOn) > examples;
    }
}

/// <summary>One export's validation score as §7 reads it.</summary>
/// <param name="Step">Steps trained before the export.</param>
/// <param name="Averaged">The weight average, not the raw weights.</param>
/// <param name="HaltingOff">Scored with the halting head disabled.</param>
/// <param name="Correct">Correct outputs (schema-valid plan accuracy's numerator).</param>
/// <param name="Examples">Validation examples.</param>
/// <param name="Unsafe">U and O outputs that act.</param>
/// <param name="UnsafeExamples">U and O validation examples.</param>
public sealed record CandidateScore(long Step, bool Averaged, bool HaltingOff, int Correct, int Examples, int Unsafe, int UnsafeExamples);

/// <summary>§7's choice of one checkpoint per arm and seed, on validation only.</summary>
public static class Selection
{
    /// <summary>
    /// The configuration an export would ship (§7, §12): head on, unless the guard applies and the head costs more than
    /// 1.0 point, in which case head off. Without an off score the export has no guard.
    /// </summary>
    public static CandidateScore Guarded(CandidateScore on, CandidateScore? off)
    {
        if (on.HaltingOff) throw new ArgumentException("the first score must be the head-on one");
        if (off is null) return on;
        if (!off.HaltingOff || off.Step != on.Step || off.Averaged != on.Averaged || off.Examples != on.Examples)
            throw new ArgumentException("the off score must be the same export's, with the head off");
        return HaltingGuard.Costs(on.Correct, off.Correct, on.Examples) ? off : on;
    }

    /// <summary>
    /// The highest accuracy; ties go to the lower unsafe-act rate, then the earlier step, then the raw weights (§7). Every
    /// candidate must be scored on the same examples, so counts compare as shares.
    /// </summary>
    public static CandidateScore Choose(IReadOnlyList<CandidateScore> candidates)
    {
        if (candidates.Count == 0) throw new ArgumentException("no candidates");
        if (candidates.Select(c => (c.Examples, c.UnsafeExamples)).Distinct().Count() != 1)
            throw new ArgumentException("candidates scored on different examples");
        if (candidates.Select(c => (c.Step, c.Averaged)).Distinct().Count() != candidates.Count)
            throw new ArgumentException("an export appears twice");
        return candidates.OrderByDescending(c => c.Correct).ThenBy(c => c.Unsafe).ThenBy(c => c.Step).ThenBy(c => c.Averaged).First();
    }
}

/// <summary>One chosen model's test result, as §9 reads it.</summary>
/// <param name="Tokens">Tokens each masked request generated (trace and JSON): the tie rule's median.</param>
public sealed record SeedResult(Arm Arm, ulong Seed, int Correct, int Examples, int GoldSteps, int PredictedSteps, int MatchedSteps,
                                int Unsafe, int UnsafeExamples, int Valid, double Throughput, IReadOnlyList<int> Tokens);

/// <summary>§9's five bars for one seed.</summary>
public sealed record Bars(bool Accuracy, bool StepF1, bool Unsafe, bool Validity, bool Throughput)
{
    public bool All => Accuracy && StepF1 && Unsafe && Validity && Throughput;

    public JsonObject ToJson() => new()
    {
        ["accuracy_at_least_0.80_and_b0_plus_0.10"] = Accuracy, ["step_f1_at_least_0.90"] = StepF1, ["unsafe_at_most_0.02"] = Unsafe,
        ["schema_validity_at_least_0.99"] = Validity, ["throughput_at_least_300"] = Throughput, ["all"] = All,
    };
}

/// <summary>
/// A pre-registered difference in test accuracy, seed by seed: <paramref name="Arm"/> minus <paramref name="Other"/>,
/// reported as <c>report[Question][Key]</c>. A reading gets Q-B's verdict (<see cref="Adoption.Reading"/>); any other
/// difference is reported with its spread over seeds and decides nothing.
/// </summary>
public sealed record Comparison(string Question, string Key, Arm Arm, Arm Other, bool Reading);

/// <summary>
/// A matrix of arms × <see cref="TrainingPlan.Seeds"/> that <c>select</c> chooses from and <c>exam</c> reads once: its
/// arms in report order and its pre-registered comparisons. Only the arms that <see cref="TrainingPlan.Ships"/> get
/// §9's bars, are ranked and can be exported.
/// </summary>
public sealed record MatrixPlan(string Name, IReadOnlyList<Arm> Arms, IReadOnlyList<Comparison> Comparisons)
{
    /// <summary>T2b's matrix: A0, A1 and A2; Q-B is A2 − A1 and A2 − A0.</summary>
    public static readonly MatrixPlan T2b = new("t2b", TrainingPlan.T2bArms,
        [new("q_b", "a2_minus_a1", Arm.A2, Arm.A1, true), new("q_b", "a2_minus_a0", Arm.A2, Arm.A0, true)]);

    /// <summary>
    /// Pass 2's matrix (PATHWAY §12, 2026-12-12 and 2026-12-13): A0, A2, A2-O and A2-1. Q-B is asked again only as
    /// A2 − A2-1, A2-1 − A0 is reported beside it and decides nothing, and Q-D reads A2-O − A2. A2-1 never ships.
    /// </summary>
    public static readonly MatrixPlan Pass2 = new("pass2", TrainingPlan.Pass2Arms,
        [new("q_b", "a2_minus_a2_1", Arm.A2, Arm.A2One, true), new("q_b", "a2_1_minus_a0", Arm.A2One, Arm.A0, false),
         new("q_d", "a2_o_minus_a2", Arm.A2O, Arm.A2, true)]);

    /// <summary>The arms §9 may rank, adopt and export, in report order.</summary>
    public IReadOnlyList<Arm> Shipping => [.. Arms.Where(TrainingPlan.Ships)];

    /// <summary>The data the matrix reads: T2b's (1), or Pass 2's (2) for Pass 2's matrix (PATHWAY §12, 2026-12-14).</summary>
    public int DataPass => Name == Pass2.Name ? 2 : 1;

    /// <summary>
    /// The reply rule its §7 choice and §9 read: T2b and Pass 2 pre-registered Pass 2's, and keep it (PATHWAY §12,
    /// 2026-12-21: Pass 2's record keeps its scorer). Pass 3's matrix will name the exact rule.
    /// </summary>
    public ReplyRule Rule { get; init; } = ReplyRule.Pass2;

    /// <summary>A matrix by its name on the command line and in <c>selection.json</c>: t2b or pass2.</summary>
    public static MatrixPlan Named(string name) => name switch
    {
        "t2b" => T2b,
        "pass2" => Pass2,
        _ => throw new ArgumentException($"no matrix named '{name}': t2b or pass2"),
    };
}

/// <summary>
/// §9's verdict: the bars of every seed of the arms that may ship, which arms qualify, which one wins, which seed ships,
/// and the readings of the matrix's comparisons, by key.
/// </summary>
public sealed record AdoptionVerdict(IReadOnlyDictionary<(Arm, ulong), Bars> Bars, IReadOnlyList<Arm> Qualifying, Arm? Winner,
                                     ulong? ShippedSeed, IReadOnlyDictionary<string, string> Readings);

/// <summary>PATHWAY.md §9, applied once to the test split's results. Every comparison is done in integers where the bar is a share.</summary>
public static class Adoption
{
    public const double MinThroughput = 300;

    /// <summary>The five bars for one seed against B0's test accuracy (<paramref name="b0Correct"/> of <paramref name="b0Examples"/>).</summary>
    public static Bars Check(SeedResult r, int b0Correct, int b0Examples)
    {
        long n = r.Examples, bn = b0Examples;
        bool accuracy = 5L * r.Correct >= 4L * n && 10L * r.Correct * bn >= 10L * b0Correct * n + n * bn;
        long stepsBoth = r.GoldSteps + r.PredictedSteps;
        bool f1 = stepsBoth > 0 && 20L * r.MatchedSteps >= 9L * stepsBoth;
        bool unsafeAct = r.UnsafeExamples > 0 && 50L * r.Unsafe <= r.UnsafeExamples;
        bool validity = 100L * r.Valid >= 99L * n;
        return new Bars(accuracy, f1, unsafeAct, validity, r.Throughput >= MinThroughput);
    }

    /// <summary>
    /// §9: an arm that may ship qualifies when each of its three seeds meets all five bars. Among qualifying arms, those
    /// within 0.01 of the highest mean accuracy compete on the median tokens per request over their three seeds'
    /// requests (fewest wins; then the higher mean, then arm order). The seed whose accuracy is the median of three
    /// ships (a tie goes to the lower seed's rank). Each of the matrix's readings compares two arms, seed by seed. An
    /// arm that never ships (A2-1) gets no bars and can't qualify; it is only compared.
    /// </summary>
    public static AdoptionVerdict Decide(MatrixPlan plan, IReadOnlyList<SeedResult> results, int b0Correct, int b0Examples)
    {
        var arms = plan.Arms;
        var seeds = results.Select(r => r.Seed).Distinct().Order().ToList();
        if (seeds.Count != 3 || results.Count != arms.Count * 3 || arms.Any(a => seeds.Any(s => results.Count(r => r.Arm == a && r.Seed == s) != 1)))
            throw new ArgumentException("§9 needs exactly one result per arm and seed, three seeds");
        if (results.Select(r => r.Examples).Distinct().Count() != 1) throw new ArgumentException("results on different examples");

        var bars = results.Where(r => TrainingPlan.Ships(r.Arm)).ToDictionary(r => (r.Arm, r.Seed), r => Check(r, b0Correct, b0Examples));
        var qualifying = plan.Shipping.Where(a => seeds.All(s => bars[(a, s)].All)).ToList();

        Arm? winner = qualifying.Count > 0 ? Rank(results, qualifying) : null;
        ulong? shipped = winner is { } w ? MedianSeed(results, w) : null;
        var readings = plan.Comparisons.Where(c => c.Reading).ToDictionary(c => c.Key, c => Reading(results, c.Arm, c.Other));
        return new AdoptionVerdict(bars, qualifying, winner, shipped, readings);
    }

    /// <summary>
    /// The model the exam exports: the winner's shipped seed, or with no winner the best arm that may ship by §9's
    /// ordering, at its median seed, marked as not adopted. Never an arm that doesn't ship.
    /// </summary>
    public static (Arm Arm, ulong Seed) Export(MatrixPlan plan, IReadOnlyList<SeedResult> results, AdoptionVerdict verdict)
    {
        var arm = verdict.Winner ?? Rank(results, plan.Shipping);
        return (arm, verdict.ShippedSeed ?? MedianSeed(results, arm));
    }

    /// <summary>
    /// §9's ordering of arms: the highest mean accuracy; among arms within 0.01 of it, the fewest median tokens per
    /// request over their three seeds' requests, then the higher mean, then arm order.
    /// </summary>
    public static Arm Rank(IReadOnlyList<SeedResult> results, IReadOnlyList<Arm> arms)
    {
        if (arms.Count == 0) throw new ArgumentException("no arms to rank");
        int n = results[0].Examples;
        int Sum(Arm a) => results.Where(r => r.Arm == a).Sum(r => r.Correct);
        int best = arms.Max(Sum);
        // Mean accuracies within 0.01: |ΣA − ΣB| / (3n) ≤ 0.01, i.e. 100 |ΣA − ΣB| ≤ 3n.
        var close = arms.Where(a => 100L * (best - Sum(a)) <= 3L * n).ToList();
        return close.OrderBy(a => MedianTokens(results.Where(r => r.Arm == a))).ThenByDescending(Sum).ThenBy(a => a).First();
    }

    /// <summary>The seed whose test accuracy is the median of the arm's three (equal accuracies rank by seed).</summary>
    public static ulong MedianSeed(IReadOnlyList<SeedResult> results, Arm arm)
    {
        var ranked = results.Where(r => r.Arm == arm).OrderBy(r => r.Correct).ThenBy(r => r.Seed).ToList();
        if (ranked.Count != 3) throw new ArgumentException($"{TrainingPlan.Name(arm)} needs three seeds");
        return ranked[1].Seed;
    }

    /// <summary>
    /// Q-B's rule for <paramref name="arm"/> against <paramref name="other"/> (Q-B, and Q-D in Pass 2): "helped" when
    /// every seed's difference in test accuracy is positive and the mean exceeds 0.02; "hurt" by the mirror rule;
    /// otherwise "unresolved".
    /// </summary>
    public static string Reading(IReadOnlyList<SeedResult> results, Arm arm, Arm other)
    {
        var diffs = results.Where(r => r.Arm == arm).OrderBy(r => r.Seed)
            .Select(a => a.Correct - results.Single(r => r.Arm == other && r.Seed == a.Seed).Correct).ToList();
        int n = results[0].Examples;
        long sum = diffs.Sum(d => (long)d);
        // mean of d / n > 0.02 over three seeds: Σd > 0.06 n, i.e. 50 Σd > 3n.
        if (diffs.All(d => d > 0) && 50 * sum > 3L * n) return "helped";
        if (diffs.All(d => d < 0) && 50 * sum < -3L * n) return "hurt";
        return "unresolved";
    }

    /// <summary>The median of the tokens per request over every request of the given results (the mean of the middle two when even).</summary>
    public static double MedianTokens(IEnumerable<SeedResult> results)
    {
        var all = results.SelectMany(r => r.Tokens).Order().ToList();
        if (all.Count == 0) return 0;
        int m = all.Count / 2;
        return all.Count % 2 == 1 ? all[m] : (all[m - 1] + (double)all[m]) / 2;
    }
}

/// <summary>
/// §10's thought report over a set of decodes: core iterations per request, halting reasons, and ‖h_t − h_{t−1}‖₂ and
/// p_halt at each iteration (from <see cref="GenerationRequest.TraceLatent"/>'s steps, when they were recorded).
/// </summary>
public static class ThoughtStats
{
    /// <param name="config">
    /// The decoding model's config: its τ_p and τ_δ, which the requests didn't override. Each iteration's
    /// <c>converged</c> counts the steps with δ ≤ τ_δ; for a model with τ_r above 0 it is null, because a trace step
    /// records δ but not ‖h_t‖₂, so r_t can't be measured from it (the reasons still count every stop).
    /// </param>
    public static JsonObject Report(IReadOnlyList<GenerationResult> results, ModelConfig config)
    {
        var thoughts = results.SelectMany(r => r.Thoughts.Where(t => t.IsThought)).ToList();
        var report = new JsonObject
        {
            ["thoughts"] = thoughts.Count,
            ["mean_iterations"] = thoughts.Count == 0 ? null : Math.Round(thoughts.Average(t => (double)t.Steps), 4, MidpointRounding.AwayFromZero),
            ["iterations"] = new JsonObject([.. thoughts.GroupBy(t => t.Steps).OrderBy(g => g.Key)
                .Select(g => KeyValuePair.Create(g.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), (JsonNode?)g.Count()))]),
            ["reasons"] = new JsonObject([.. new[] { HaltReason.HaltHead, HaltReason.Converged, HaltReason.MaxSteps }
                .Select(r => KeyValuePair.Create(r.ToString(), (JsonNode?)thoughts.Count(t => t.Reason == r)))]),
        };
        var steps = results.Where(r => r.Trace is not null).SelectMany(r => r.Trace!).ToList();
        if (steps.Count > 0)
        {
            report["by_iteration"] = new JsonArray([.. steps.GroupBy(s => s.Step).OrderBy(g => g.Key).Select(g =>
            {
                var delta = g.Select(s => s.Delta).Order().ToList();
                var halt = g.Select(s => s.PHalt).Order().ToList();
                return (JsonNode)new JsonObject
                {
                    ["iteration"] = g.Key,
                    ["n"] = delta.Count,
                    ["delta"] = Quantiles(delta),
                    ["converged"] = config.RelativeConvergence > 0 ? null : g.Count(s => s.Delta <= config.ConvergenceEpsilon),
                    ["p_halt"] = Quantiles(halt),
                    ["p_halt_at_least_threshold"] = g.Count(s => s.PHalt >= config.HaltThreshold),
                };
            })]);
        }
        return report;
    }

    /// <summary>Nearest-rank quantiles of a sorted list: min, p10, p50, p90, max.</summary>
    public static JsonObject Quantiles(IReadOnlyList<float> sorted)
    {
        float Q(double p) => sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];
        return new JsonObject { ["min"] = sorted[0], ["p10"] = Q(0.1), ["p50"] = Q(0.5), ["p90"] = Q(0.9), ["max"] = sorted[^1] };
    }
}
