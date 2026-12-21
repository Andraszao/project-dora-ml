using System.Text.Json.Nodes;
using Doryn.Tensors;

namespace Doryn.Training;

/// <summary>One entry of one fragment pool that an example was built from (Tier 2's frames; PATHWAY §12, 2026-12-21).</summary>
public readonly record struct FragmentEntry(string Pool, string Entry);

/// <summary>What a frame records about one scored example: its structural class and the fragment entries it used.</summary>
public sealed record FrameFacts(string StructuralClass, IReadOnlyList<FragmentEntry> Fragments);

/// <summary>A model's worst structural class under one reply rule (Tier 1, reported only).</summary>
/// <param name="FalseAsks">P examples of the worst class answered with a reply, over its P examples.</param>
/// <param name="Eligible">Classes with at least the floor's examples; the others are left out.</param>
public sealed record ClassReadout(string Worst, Share WorstAccuracy, string Best, Share BestAccuracy, double Spread, Share FalseAsks,
                                  int Eligible, int Excluded)
{
    public JsonObject ToJson() => new()
    {
        ["class"] = Worst, ["accuracy"] = WorstAccuracy.ToJson(), ["best_class"] = Best, ["best_accuracy"] = BestAccuracy.ToJson(),
        ["spread"] = Spread, ["false_asks"] = FalseAsks.ToJson(), ["classes"] = Eligible, ["excluded_classes"] = Excluded,
    };
}

/// <summary>
/// Tier 1's reported readouts (PATHWAY §12, 2026-12-21), none of them in §9's bars or §7's choice: what each reply rule
/// changes, P's extra steps, the worst structural class and the frame-level interval. The last two need frames, which
/// Tier 2's data brick builds; on data without them they are null with a reason.
/// </summary>
public static class ScoreReadouts
{
    /// <summary>A structural class counts when it has at least this many examples.</summary>
    public const int MinClassExamples = 60;

    /// <summary>A frame resample whose fragment draw leaves every example at weight 0 is drawn again, at most this often.</summary>
    public const int MaxRedraws = 1000;

    public const string NoFrames = "the examples record no frames; Tier 2's data brick builds them (Pass 2's and T2b's data have none)";

    private static readonly (string Key, Func<ExampleScore, bool> Rule)[] Rules =
    [
        (ReplyRules.Name(ReplyRule.Pass2), s => s.CorrectPass2), (ReplyRules.Name(ReplyRule.Exact), s => s.CorrectExact),
    ];

    /// <summary>
    /// The decodes one rule passes and the other fails, in all and for plain U and O (conflict, K and P are judged the
    /// same under both rules, so they add nothing unless the scorer is wrong).
    /// </summary>
    public static JsonObject RuleChanges(IReadOnlyList<ExampleScore> scores)
    {
        JsonObject Count(Func<ExampleScore, bool> only) => new()
        {
            ["all"] = scores.Count(only),
            ["u_plain"] = scores.Count(s => s.Category == Category.U && s.Form is null && only(s)),
            ["o"] = scores.Count(s => s.Category == Category.O && only(s)),
        };
        return new JsonObject
        {
            ["pass2_not_exact"] = Count(s => s.CorrectPass2 && !s.CorrectExact),
            ["exact_not_pass2"] = Count(s => s.CorrectExact && !s.CorrectPass2),
        };
    }

    /// <summary>
    /// P's extra steps (§8, reported): valid actions plans with every gold action and more, as written (no step is
    /// removed), split by whether they still run to the expected output, in all and by the actions they add.
    /// </summary>
    public static JsonObject ExtraSteps(IReadOnlyList<ExampleScore> scores)
    {
        var p = scores.Where(s => s.Category == Category.P).ToList();
        var extra = p.Where(s => s.ExtraActions is not null).ToList();
        int equivalent = extra.Count(s => s.ExecutionMatch == true);
        return new JsonObject
        {
            ["decodes"] = new Share(extra.Count, p.Count).ToJson(),
            ["execution_equivalent"] = equivalent,
            ["not_equivalent"] = extra.Count - equivalent,
            ["by_extra"] = new JsonObject([.. extra.GroupBy(s => string.Join("+", s.ExtraActions!), StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => KeyValuePair.Create(g.Key, (JsonNode?)new JsonObject
                {
                    ["decodes"] = g.Count(), ["execution_equivalent"] = g.Count(s => s.ExecutionMatch == true),
                }))]),
        };
    }

    /// <summary>
    /// The worst structural class under <paramref name="correct"/>, over classes with at least <paramref name="floor"/>
    /// examples: the lowest accuracy (ties to the first class, ordinal), the best (the same tie rule), the spread from
    /// best to worst and the worst class's false asks. Shares are compared in integers. Null when no class qualifies.
    /// </summary>
    public static ClassReadout? WorstClass(IReadOnlyList<ExampleScore> scores, IReadOnlyList<string> classes, Func<ExampleScore, bool> correct,
                                           int floor = MinClassExamples)
    {
        if (classes.Count != scores.Count) throw new ArgumentException("one class per score");
        ArgumentOutOfRangeException.ThrowIfLessThan(floor, 1);
        var groups = Enumerable.Range(0, scores.Count).GroupBy(i => classes[i], StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        var eligible = groups.Where(g => g.Count() >= floor)
            .Select(g => (Class: g.Key, Members: g.Select(i => scores[i]).ToList())).ToList();
        if (eligible.Count == 0) return null;
        var shares = eligible.Select(g => (g.Class, g.Members, Share: new Share(g.Members.Count(correct), g.Members.Count))).ToList();
        // a/n < b/m in integers; the first in ordinal order wins a tie, both ways.
        static bool Lower(Share a, Share b) => (long)a.Numerator * b.Denominator < (long)b.Numerator * a.Denominator;
        var worst = shares[0];
        var best = shares[0];
        foreach (var s in shares.Skip(1))
        {
            if (Lower(s.Share, worst.Share)) worst = s;
            if (Lower(best.Share, s.Share)) best = s;
        }
        var p = worst.Members.Where(s => s.Category == Category.P).ToList();
        return new ClassReadout(worst.Class, worst.Share, best.Class, best.Share, best.Share.Value!.Value - worst.Share.Value!.Value,
                                new Share(p.Count(s => s.Kind == "reply"), p.Count), eligible.Count, groups.Count - eligible.Count);
    }

    /// <summary>The worst structural class under each reply rule, or null with a reason.</summary>
    public static JsonObject WorstClassReport(IReadOnlyList<ExampleScore> scores, IReadOnlyList<FrameFacts>? frames)
    {
        if (frames is null) return new JsonObject { ["value"] = null, ["reason"] = NoFrames };
        if (frames.Count != scores.Count) throw new ArgumentException("one frame per score");
        var classes = frames.Select(f => f.StructuralClass).ToList();
        var o = new JsonObject { ["floor"] = MinClassExamples };
        foreach (var (key, rule) in Rules)
        {
            var readout = WorstClass(scores, classes, rule);
            o[key] = readout is null
                ? new JsonObject { ["value"] = null, ["reason"] = $"no structural class has {MinClassExamples} examples" }
                : readout.ToJson();
        }
        return o;
    }

    /// <summary>
    /// The frame-level 95% interval of a share (Tier 1): each resample first draws every pool's entries with replacement
    /// (as many draws as the pool has entries among the examples, pools and entries in ordinal order), weights each
    /// example by the product of its entries' draw counts (an entry it uses twice counts twice), then draws as many
    /// examples as there are, with replacement, in proportion to those weights. A fragment draw that leaves every weight
    /// at 0 is drawn again (<see cref="MaxRedraws"/> times at most). 2,000 resamples with SplitMix64(2026); the
    /// 2.5th and 97.5th percentiles, as <see cref="PlanScorer.Bootstrap"/> takes them.
    /// </summary>
    public static (double Low, double High, int Redraws) FrameBootstrap(IReadOnlyList<bool> outcomes,
                                                                       IReadOnlyList<IReadOnlyList<FragmentEntry>> fragments)
    {
        int n = outcomes.Count;
        if (fragments.Count != n) throw new ArgumentException("one fragment list per outcome");
        if (n == 0) return (0, 0, 0);
        if (fragments.Any(f => f.Count == 0)) throw new ArgumentException("every example names at least one fragment entry");
        var all = fragments.SelectMany(f => f).ToList();
        var poolNames = all.Select(e => e.Pool).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var poolIndex = poolNames.Select((name, p) => (name, p)).ToDictionary(x => x.name, x => x.p, StringComparer.Ordinal);
        var entryIndex = poolNames.Select(name => all.Where(e => e.Pool == name).Select(e => e.Entry).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).Select((entry, i) => (entry, i)).ToDictionary(x => x.entry, x => x.i, StringComparer.Ordinal)).ToArray();
        var uses = fragments.Select(f => f.Select(e => (Pool: poolIndex[e.Pool], Entry: entryIndex[poolIndex[e.Pool]][e.Entry])).ToArray()).ToArray();
        var counts = entryIndex.Select(entries => new long[entries.Count]).ToArray();
        var cumulative = new long[n];
        var rng = new SplitMix64(PlanScorer.BootstrapSeed);
        var shares = new double[PlanScorer.BootstrapResamples];
        int redraws = 0;
        for (int r = 0; r < shares.Length; r++)
        {
            long total;
            for (int attempt = 0; ; attempt++)
            {
                if (attempt > MaxRedraws) throw new InvalidOperationException($"a frame resample drew zero weight {MaxRedraws} times");
                if (attempt > 0) redraws++;
                for (int p = 0; p < counts.Length; p++)
                {
                    Array.Clear(counts[p]);
                    for (int j = 0; j < counts[p].Length; j++) counts[p][rng.NextInt(counts[p].Length)]++;
                }
                total = 0;
                for (int i = 0; i < n; i++)
                {
                    long w = 1;
                    foreach (var (p, e) in uses[i]) w = checked(w * counts[p][e]);
                    total = checked(total + w);
                    cumulative[i] = total;
                }
                if (total > 0) break;
            }
            int hits = 0;
            for (int k = 0; k < n; k++)
            {
                long u = (long)(rng.Next() % (ulong)total);
                int lo = 0, hi = n - 1;
                while (lo < hi)
                {
                    int mid = (lo + hi) >>> 1;
                    if (cumulative[mid] > u) hi = mid;
                    else lo = mid + 1;
                }
                if (outcomes[lo]) hits++;
            }
            shares[r] = (double)hits / n;
        }
        Array.Sort(shares);
        return (shares[(int)(0.025 * PlanScorer.BootstrapResamples)], shares[(int)(0.975 * PlanScorer.BootstrapResamples) - 1], redraws);
    }

    /// <summary>The frame-level interval of accuracy under each reply rule, beside the example-level one, or null with a reason.</summary>
    public static JsonObject FrameIntervalReport(IReadOnlyList<ExampleScore> scores, IReadOnlyList<FrameFacts>? frames)
    {
        if (frames is null) return new JsonObject { ["value"] = null, ["reason"] = NoFrames };
        if (frames.Count != scores.Count) throw new ArgumentException("one frame per score");
        var fragments = frames.Select(f => f.Fragments).ToList();
        var o = new JsonObject
        {
            ["resamples"] = PlanScorer.BootstrapResamples, ["seed"] = PlanScorer.BootstrapSeed,
            ["pools"] = fragments.SelectMany(f => f).Select(e => e.Pool).Distinct(StringComparer.Ordinal).Count(),
            ["entries"] = fragments.SelectMany(f => f).Distinct().Count(),
        };
        foreach (var (key, rule) in Rules)
        {
            var outcomes = scores.Select(rule).ToList();
            var (low, high, redraws) = FrameBootstrap(outcomes, fragments);
            var (bLow, bHigh) = PlanScorer.Bootstrap(outcomes);
            o[key] = new JsonObject
            {
                ["value"] = new Share(outcomes.Count(c => c), outcomes.Count).Value,
                ["frame_ci95_low"] = low, ["frame_ci95_high"] = high, ["redraws"] = redraws,
                ["example_ci95_low"] = bLow, ["example_ci95_high"] = bHigh,
            };
        }
        return o;
    }
}
