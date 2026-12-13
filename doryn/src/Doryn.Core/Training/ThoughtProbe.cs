using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.IO;
using Doryn.Model;
using Doryn.Tensors;

namespace Doryn.Training;

/// <summary>How a decode differs from the k = 6 decode of the same example (PATHWAY.md §12, analysis (a)).</summary>
public enum PlanChange { Identical, SlotFlip, ActionFlip, Invalid }

/// <summary>What the analyses compare of one output: validity as §8 scores it, the plan's kind, its action sequence and
/// its canonical form (<see cref="PlanScorer.CanonicalShape"/>).</summary>
public sealed record PlanShape(bool Valid, string? Kind, IReadOnlyList<string> Actions, string? Canonical)
{
    public static PlanShape Of(ExampleScore score, string text)
    {
        var json = ThoughtProbe.TryParse(text);
        var plan = ActionPlan.Parse(json, out _);
        string? kind = plan switch { ActionsPlan => "actions", ReplyPlan => "reply", WorkflowPlan => "workflow", _ => null };
        List<string> actions = plan is ActionsPlan a ? a.Steps.Select(s => s.Action).ToList() : [];
        return new PlanShape(score.Valid, kind, actions, PlanScorer.CanonicalShape(json));
    }

    public bool SameActions(IReadOnlyList<string> other) => Actions.SequenceEqual(other, StringComparer.Ordinal);
}

/// <summary>One decode's §8 score and its shape.</summary>
public sealed record Decoded(ExampleScore Score, PlanShape Shape)
{
    public static Decoded Of(PlanScorer scorer, Example example, GenerationResult result)
    {
        var score = scorer.Score(example, result.Text, result.View);
        return new Decoded(score, PlanShape.Of(score, result.Text));
    }
}

/// <summary>A decode with its recorded thought: e, h_1..h_k and the Logit Lens at each iteration over all tokens, as
/// <c>--trace-latent</c> computes it.</summary>
public sealed record Probed(GenerationResult Result, Decoded Decoded, float[] Prelude, float[][] States, float[][] Lens);

/// <summary>Nearest-rank quantiles (min, p10, p50, p90, max) in double; the ranks are integers, ⌈p·n/100⌉.</summary>
public sealed record Quantiles(double Min, double P10, double P50, double P90, double Max)
{
    public static Quantiles Of(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        if (sorted.Count == 0) throw new ArgumentException("no values");
        double Q(int percent) => sorted[Math.Clamp((int)((percent * (long)sorted.Count + 99) / 100) - 1, 0, sorted.Count - 1)];
        return new Quantiles(sorted[0], Q(10), Q(50), Q(90), sorted[^1]);
    }

    public JsonObject ToJson() => new()
    {
        ["min"] = Finite(Min), ["p10"] = Finite(P10), ["p50"] = Finite(P50), ["p90"] = Finite(P90), ["max"] = Finite(Max),
    };

    /// <summary>JSON has no NaN or infinity: such a value is written as null.</summary>
    public static JsonNode? Finite(double value) => double.IsFinite(value) ? value : null;
}

/// <summary>(b)'s counts for one seed, as its reading needs them.</summary>
public sealed record TransferCounts(int Transfers, int Pairs, int ControlsNotRetained, int Controls);

/// <summary>(b)'s two AUCs for one seed: the lens's total variation and the state distance, each for predicting a transfer.</summary>
public sealed record AucPair(double? Lens, double? State);

/// <summary>One quantile row of the thought-norm ratio: a stage and an iteration.</summary>
public sealed record NormCell(int Stage, int Iteration, Quantiles Ratio);

/// <summary>Among an action transfer's parameters, whose gold value each one is (both: the two golds agree on it).</summary>
public sealed record ParameterCounts(int FromA, int FromB, int Both, int Neither)
{
    public static readonly ParameterCounts Zero = new(0, 0, 0, 0);
    public static ParameterCounts operator +(ParameterCounts x, ParameterCounts y) =>
        new(x.FromA + y.FromA, x.FromB + y.FromB, x.Both + y.Both, x.Neither + y.Neither);
    public JsonObject ToJson() => new() { ["a"] = FromA, ["b"] = FromB, ["both"] = Both, ["neither"] = Neither };
}

/// <summary>An A2 seed's probe: its report and what the readings need.</summary>
public sealed record SeedProbe(JsonObject Report, int CorrectAt1, int CorrectAt6, TransferCounts? Transfer, AucPair? Auc,
                               IReadOnlyList<NormCell> Norms, IReadOnlyList<Probed> Six);

/// <summary>A draw of (b)'s ordered pairs: how many qualified, and the indices drawn.</summary>
public sealed record PairDraw(int Candidates, IReadOnlyList<(int A, int B)> Drawn);

/// <summary>
/// B-14: PATHWAY.md §12's two analyses of A2's thought, (a) the iteration ablation and (b) cross-request state patching,
/// and the thought-norm ratio. Report only: nothing here feeds §5–§9, the selection or the exam. Every decode is masked
/// and greedy through <see cref="Generator"/>; the only intervention is <see cref="LatentStateRecorder"/>'s patch in (b).
/// </summary>
public static class ThoughtProbe
{
    /// <summary>The depth A2 trained at in its last stage: (a)'s reference decode and (b)'s fixed count.</summary>
    public const int Iterations = 6;

    /// <summary>(b) replaces the state the sixth iteration carries in with A's h₅.</summary>
    public const int PatchStep = 6;

    /// <summary>(b)'s pairs, and controls, per seed.</summary>
    public const int PairsPerSeed = 500;

    /// <summary>The SplitMix64 seed (b) draws with; the controls start a fresh generator from the same seed.</summary>
    public const ulong PairSeed = 2026;

    /// <summary>Below this many eligible examples (b) is reported as not run.</summary>
    public const int MinEligible = 20;

    public const string DepthUsed = "depth beyond one iteration is used";
    public const string DepthNotUsed = "not used";
    public const string Unresolved = "unresolved";
    public const string StateHolds = "the carried state holds the plan's actions";
    public const string StateDoesnt = "it doesn't";
    public const string Partial = "partial";
    public const string LensTracks = "the lens tracks what the state carries";
    public const string LensNotUsed = "readable but not what is used";
    public const string OutsideScale = "outside embedding scale";
    public const string Drifts = "drifts";
    public const string InScale = "in scale";
    public const string NotRunOnEverySeed = "not run on every seed";

    public const string ExportFormat = "doryn-probe-states";
    public const int ExportVersion = 1;
    public const string ExportIndex = "export.json";

    internal static JsonNode? TryParse(string text)
    {
        try { return JsonValues.Parse(text); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>
    /// (a)'s classes against the reference: invalid in either decode; an action flip when the kind or the action
    /// sequence differs; a slot flip when they agree and the canonical form differs; otherwise identical.
    /// </summary>
    public static PlanChange Change(PlanShape reference, PlanShape other)
    {
        if (!reference.Valid || !other.Valid) return PlanChange.Invalid;
        if (reference.Kind != other.Kind || !reference.SameActions(other.Actions)) return PlanChange.ActionFlip;
        return reference.Canonical == other.Canonical ? PlanChange.Identical : PlanChange.SlotFlip;
    }

    /// <summary>Total variation: ½ Σ |p − q|, in double.</summary>
    public static double TotalVariation(ReadOnlySpan<float> p, ReadOnlySpan<float> q)
    {
        if (p.Length != q.Length) throw new ArgumentException("distributions of different lengths");
        double sum = 0;
        for (int i = 0; i < p.Length; i++) sum += Math.Abs((double)p[i] - q[i]);
        return 0.5 * sum;
    }

    /// <summary>‖v‖₂ in double.</summary>
    public static double Norm(ReadOnlySpan<float> v)
    {
        double sum = 0;
        for (int i = 0; i < v.Length; i++) sum += (double)v[i] * v[i];
        return Math.Sqrt(sum);
    }

    /// <summary>‖a − b‖₂ / ‖b‖₂ in double.</summary>
    public static double RelativeDistance(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length) throw new ArgumentException("vectors of different lengths");
        double sum = 0;
        for (int i = 0; i < a.Length; i++)
        {
            double diff = (double)a[i] - b[i];
            sum += diff * diff;
        }
        return Math.Sqrt(sum) / Norm(b);
    }

    /// <summary>
    /// The area under the ROC curve of a score that should be higher for positives: the Mann–Whitney share of
    /// (positive, negative) pairs the positive wins, ties counting half. Undefined (null) with no positives or no negatives.
    /// </summary>
    public static double? Auc(IReadOnlyList<double> positives, IReadOnlyList<double> negatives)
    {
        if (positives.Count == 0 || negatives.Count == 0) return null;
        long twice = 0;
        foreach (double p in positives)
            foreach (double n in negatives)
                twice += p > n ? 2 : p == n ? 1 : 0;
        return twice / (2.0 * positives.Count * negatives.Count);
    }

    /// <summary>(a)'s reading: 100 × (correct at 6 − correct at 1) ≥ 2n on every seed, or within one point (100 |Δ| ≤ n) on every seed.</summary>
    public static string DepthReading(IReadOnlyList<(int CorrectAt1, int CorrectAt6)> seeds, int examples)
    {
        if (seeds.Count == 0) throw new ArgumentException("no seeds");
        ArgumentOutOfRangeException.ThrowIfLessThan(examples, 1);
        if (seeds.All(s => 100L * (s.CorrectAt6 - s.CorrectAt1) >= 2L * examples)) return DepthUsed;
        if (seeds.All(s => 100L * Math.Abs(s.CorrectAt6 - s.CorrectAt1) <= examples)) return DepthNotUsed;
        return Unresolved;
    }

    /// <summary>
    /// (b)'s transfer reading: a transfer rate of at least 0.50 and controls not retained at most 0.10 on every seed; a
    /// transfer rate of at most 0.10 on every seed; otherwise partial. A seed where (b) didn't run, or drew no pairs,
    /// leaves every seed unmet: "not run on every seed".
    /// </summary>
    public static string TransferReading(IReadOnlyList<TransferCounts?> seeds)
    {
        if (seeds.Count == 0) throw new ArgumentException("no seeds");
        if (seeds.Any(s => s is null || s.Pairs == 0)) return NotRunOnEverySeed;
        var r = seeds.Select(s => s!).ToList();
        if (r.All(s => 100L * s.Transfers >= 50L * s.Pairs && s.Controls > 0 && 100L * s.ControlsNotRetained <= 10L * s.Controls))
            return StateHolds;
        if (r.All(s => 100L * s.Transfers <= 10L * s.Pairs)) return StateDoesnt;
        return Partial;
    }

    /// <summary>(b)'s lens reading: the lens AUC ≥ 0.75 on every seed; ≤ 0.60 with a higher state AUC on every seed; otherwise
    /// unresolved. An undefined AUC meets neither.</summary>
    public static string LensReading(IReadOnlyList<AucPair?> seeds)
    {
        if (seeds.Count == 0) throw new ArgumentException("no seeds");
        if (seeds.Any(s => s is null)) return NotRunOnEverySeed;
        var r = seeds.Select(s => s!).ToList();
        if (r.All(s => s.Lens >= 0.75)) return LensTracks;
        if (r.All(s => s.Lens <= 0.60 && s.State > s.Lens)) return LensNotUsed;
        return Unresolved;
    }

    /// <summary>
    /// The norm reading over A2's seeds: outside embedding scale if any cell's p90 exceeds 10 or its p10 falls under 0.1;
    /// drifts if, on every seed, stage 3's median at its last iteration differs from iteration 1's by more than a factor
    /// of 2; otherwise in scale.
    /// </summary>
    public static string NormReading(IReadOnlyList<IReadOnlyList<NormCell>> seeds)
    {
        if (seeds.Count == 0 || seeds.Any(s => s.Count == 0)) throw new ArgumentException("no norm cells");
        if (seeds.Any(s => s.Any(c => c.Ratio.P90 > 10 || c.Ratio.P10 < 0.1))) return OutsideScale;
        static bool Drift(IReadOnlyList<NormCell> cells)
        {
            var last = cells.Where(c => c.Stage == 3).ToList();
            if (last.Count == 0) throw new ArgumentException("no stage-3 cells");
            double first = last.Single(c => c.Iteration == 1).Ratio.P50, end = last.MaxBy(c => c.Iteration)!.Ratio.P50;
            return end > 2 * first || 2 * end < first;
        }
        return seeds.All(Drift) ? Drifts : InScale;
    }

    /// <summary>
    /// (b)'s draw. Every ordered pair of distinct eligible examples, in example order, that qualifies: from different
    /// families with different gold action sequences, or for the controls from the same family with the same sequence.
    /// Then <paramref name="count"/> draws with replacement by SplitMix64(<paramref name="seed"/>).
    /// </summary>
    public static PairDraw DrawPairs(IReadOnlyList<(string Family, string Actions)> eligible, bool controls,
                                     int count = PairsPerSeed, ulong seed = PairSeed)
    {
        var all = new List<(int A, int B)>();
        for (int a = 0; a < eligible.Count; a++)
            for (int b = 0; b < eligible.Count; b++)
            {
                if (a == b) continue;
                bool sameFamily = eligible[a].Family == eligible[b].Family, sameActions = eligible[a].Actions == eligible[b].Actions;
                if (controls ? sameFamily && sameActions : !sameFamily && !sameActions) all.Add((a, b));
            }
        var drawn = new List<(int A, int B)>(all.Count == 0 ? 0 : count);
        if (all.Count == 0) return new PairDraw(0, drawn);
        var rng = new SplitMix64(seed);
        for (int i = 0; i < count; i++) drawn.Add(all[rng.NextInt(all.Count)]);
        return new PairDraw(all.Count, drawn);
    }

    /// <summary>
    /// Among an action transfer's parameters (each step's each key, steps matched by position), whose gold value each
    /// one is. All three texts are canonical (<see cref="PlanScorer.Canonical"/>).
    /// </summary>
    public static ParameterCounts Attribute(string patched, string goldA, string goldB)
    {
        var p = Steps(patched);
        var a = Steps(goldA);
        var b = Steps(goldB);
        int fromA = 0, fromB = 0, both = 0, neither = 0;
        for (int i = 0; i < p.Count; i++)
        {
            if (p[i]?["params"] is not JsonObject parameters) continue;
            foreach (var (key, value) in parameters)
            {
                string v = JsonValues.ToCompact(value);
                bool inA = Value(a, i, key) == v, inB = Value(b, i, key) == v;
                if (inA && inB) both++;
                else if (inA) fromA++;
                else if (inB) fromB++;
                else neither++;
            }
        }
        return new ParameterCounts(fromA, fromB, both, neither);

        static JsonArray Steps(string canonical) => JsonValues.Parse(canonical)!["steps"]!.AsArray();
        static string? Value(JsonArray steps, int i, string key) =>
            i < steps.Count && steps[i]?["params"] is JsonObject o && o.TryGetPropertyValue(key, out var v) ? JsonValues.ToCompact(v) : null;
    }

    /// <summary>A P example's gold action sequence.</summary>
    public static List<string> GoldActions(Example example) =>
        ActionPlan.Parse(JsonValues.Parse(example.Output), out _) is ActionsPlan plan
            ? plan.Steps.Select(s => s.Action).ToList()
            : throw new DataException($"{example.Id}: the gold output isn't an actions plan");

    private static string GoldCanonical(Example example) =>
        PlanScorer.Canonical(JsonValues.Parse(example.Output)) ?? throw new DataException($"{example.Id}: the gold output isn't an actions plan");

    /// <summary>A masked request with exactly <paramref name="k"/> core iterations at &lt;|bot|&gt;.</summary>
    public static GenerationRequest Fixed(Arm arm, int stage, Example example, int k) =>
        PlanEvaluation.Request(arm, stage, example, masked: true) with { MinThoughtSteps = k, MaxThoughtSteps = k };

    /// <summary>
    /// Decodes one request and records its thought. With <paramref name="patch"/>, iteration <see cref="PatchStep"/>
    /// carries in that state instead of its own; the decode is refused if that iteration didn't run.
    /// </summary>
    public static Probed Decode(Generator generator, PlanScorer scorer, Example example, GenerationRequest request, float[]? patch = null)
    {
        var recorder = patch is null ? new LatentStateRecorder() : new LatentStateRecorder(PatchStep, patch);
        int vocab = generator.Model.Config.VocabSize;
        var result = generator.Generate(request with { TraceLatent = true, TraceTopK = vocab }, probe: recorder);
        if (recorder.Prelude is null || result.Trace is null) throw new InvalidOperationException($"{example.Id}: the decode recorded no thought");
        if (patch is not null && recorder.Patched != 1)
            throw new InvalidOperationException($"{example.Id}: iteration {PatchStep} didn't run, so the patch wasn't applied");
        if (result.Trace.Count != recorder.States.Count)
            throw new InvalidOperationException($"{example.Id}: {result.Trace.Count} lens rows for {recorder.States.Count} states");
        var lens = new float[result.Trace.Count][];
        for (int t = 0; t < lens.Length; t++)
        {
            lens[t] = new float[vocab];
            foreach (var token in result.Trace[t].Top) lens[t][token.Token] = token.Probability;
        }
        return new Probed(result, Decoded.Of(scorer, example, result), recorder.Prelude, [.. recorder.States], lens);
    }

    /// <summary>Runs <paramref name="decode"/> for 0..count−1, <paramref name="threads"/> at once, each result in its own slot.</summary>
    public static T[] Each<T>(int count, int threads, Func<int, T> decode)
    {
        var results = new T[count];
        if (threads <= 1)
        {
            for (int i = 0; i < count; i++) results[i] = decode(i);
            return results;
        }
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = threads }, i => results[i] = decode(i));
        return results;
    }

    /// <summary>
    /// Analysis (a) for one seed. <paramref name="byK"/>[k − 1] holds the decodes at exactly k iterations for k = 1..5,
    /// <paramref name="six"/> the probed k = 6 decodes (the reference), <paramref name="shipped"/> the decodes as shipped.
    /// </summary>
    public static JsonObject Ablation(IReadOnlyList<IReadOnlyList<Decoded>> byK, IReadOnlyList<Probed> six, IReadOnlyList<Decoded> shipped)
    {
        int n = six.Count;
        if (n == 0) throw new ArgumentException("no examples");
        if (byK.Count != Iterations - 1 || byK.Any(d => d.Count != n) || shipped.Count != n)
            throw new ArgumentException("every decode list must cover the same examples");
        if (six.Any(p => p.States.Length != Iterations || p.Lens.Length != Iterations))
            throw new ArgumentException($"the reference decodes must run {Iterations} iterations");
        var reference = six.Select(p => p.Decoded).ToList();
        List<PlanChange> Changes(IReadOnlyList<Decoded> decodes) => [.. decodes.Select((d, i) => Change(reference[i].Shape, d.Shape))];
        JsonObject Row(IReadOnlyList<Decoded> decodes)
        {
            var changes = Changes(decodes);
            return new JsonObject
            {
                ["correct"] = decodes.Count(d => d.Score.Correct),
                ["identical"] = changes.Count(c => c == PlanChange.Identical),
                ["slot_flip"] = changes.Count(c => c == PlanChange.SlotFlip),
                ["action_flip"] = changes.Count(c => c == PlanChange.ActionFlip),
                ["invalid"] = changes.Count(c => c == PlanChange.Invalid),
            };
        }
        var rows = new JsonArray();
        for (int k = 1; k <= Iterations; k++)
        {
            var row = Row(k == Iterations ? reference : byK[k - 1]);
            row["k"] = k;
            rows.Add(row);
        }

        double Tv(int i, int t) => TotalVariation(six[i].Lens[t - 1], six[i].Lens[Iterations - 1]);
        double Distance(int i, int t) => RelativeDistance(six[i].States[t - 1], six[i].States[Iterations - 1]);
        var lens = new JsonArray();
        for (int t = 1; t <= Iterations; t++)
        {
            int at = t;
            lens.Add(new JsonObject
            {
                ["iteration"] = at,
                ["lens_tv_from_6"] = Quantiles.Of(Enumerable.Range(0, n).Select(i => Tv(i, at))).ToJson(),
                ["state_distance_from_6"] = Quantiles.Of(Enumerable.Range(0, n).Select(i => Distance(i, at))).ToJson(),
            });
        }

        var auc = new JsonArray();
        for (int k = 1; k < Iterations; k++)
        {
            int at = k;
            var changes = Changes(byK[k - 1]);
            var flips = Enumerable.Range(0, n).Where(i => changes[i] is PlanChange.SlotFlip or PlanChange.ActionFlip).ToList();
            var same = Enumerable.Range(0, n).Where(i => changes[i] == PlanChange.Identical).ToList();
            auc.Add(new JsonObject
            {
                ["k"] = at,
                ["flips"] = flips.Count,
                ["identical"] = same.Count,
                ["invalid_left_out"] = n - flips.Count - same.Count,
                ["lens_tv"] = Auc([.. flips.Select(i => Tv(i, at))], [.. same.Select(i => Tv(i, at))]),
                ["state_distance"] = Auc([.. flips.Select(i => Distance(i, at))], [.. same.Select(i => Distance(i, at))]),
            });
        }
        return new JsonObject
        {
            ["examples"] = n,
            ["by_k"] = rows,
            ["shipped"] = Row(shipped),
            ["lens_against_cause"] = lens,
            ["flip_auc"] = auc,
        };
    }

    /// <summary>
    /// Analysis (b) for one seed: eligible P examples (correct at 6 iterations), 500 pairs and 500 controls, each B
    /// decoded with A's h₅ carried into its sixth iteration. Null counts when fewer than 20 examples are eligible.
    /// <paramref name="minEligible"/> and <paramref name="pairs"/> differ from §12's only in tests.
    /// </summary>
    public static (JsonObject Report, TransferCounts? Counts, AucPair? Auc) Patching(Generator generator, PlanScorer scorer,
        IReadOnlyList<Example> examples, IReadOnlyList<Probed> six, int threads, int minEligible = MinEligible, int pairs = PairsPerSeed)
    {
        if (six.Count != examples.Count) throw new ArgumentException("one reference decode per example");
        var eligible = Enumerable.Range(0, examples.Count).Where(i => examples[i].Category == Category.P && six[i].Decoded.Score.Correct).ToList();
        if (eligible.Count < minEligible)
            return (new JsonObject { ["run"] = false, ["eligible"] = eligible.Count, ["reason"] = $"fewer than {minEligible} eligible examples" }, null, null);

        var gold = eligible.Select(i => GoldActions(examples[i])).ToList();
        var keys = eligible.Select((i, j) => (Family: examples[i].Family, Actions: string.Join(' ', gold[j]))).ToList();
        var drawn = DrawPairs(keys, controls: false, pairs);
        var controls = DrawPairs(keys, controls: true, pairs);
        var all = drawn.Drawn.Concat(controls.Drawn).ToList();
        var patched = Each(all.Count, threads, j =>
        {
            int a = eligible[all[j].A], b = eligible[all[j].B];
            return Decode(generator, scorer, examples[b], Fixed(Arm.A2, 3, examples[b], Iterations), six[a].States[PatchStep - 2]);
        });

        string Outcome(Probed p, int a, int b)
        {
            var s = p.Decoded.Shape;
            if (!s.Valid || s.Kind != "actions") return "other";
            if (s.SameActions(gold[a]) && !gold[a].SequenceEqual(gold[b], StringComparer.Ordinal)) return "transfer";
            if (s.SameActions(gold[b])) return "retained";
            return "other";
        }
        var outcomes = all.Select((pair, j) => Outcome(patched[j], pair.A, pair.B)).ToList();
        int np = drawn.Drawn.Count;
        var pairOutcomes = outcomes.Take(np).ToList();
        var controlOutcomes = outcomes.Skip(np).ToList();
        int transfers = pairOutcomes.Count(o => o == "transfer");

        var parameters = ParameterCounts.Zero;
        for (int j = 0; j < np; j++)
        {
            if (pairOutcomes[j] != "transfer") continue;
            var (a, b) = drawn.Drawn[j];
            parameters += Attribute(patched[j].Decoded.Shape.Canonical!, GoldCanonical(examples[eligible[a]]), GoldCanonical(examples[eligible[b]]));
        }

        var tv = drawn.Drawn.Select(p => TotalVariation(six[eligible[p.A]].Lens[Iterations - 1], six[eligible[p.B]].Lens[Iterations - 1])).ToList();
        var distance = drawn.Drawn.Select(p => RelativeDistance(six[eligible[p.A]].States[PatchStep - 2], six[eligible[p.B]].States[PatchStep - 2])).ToList();
        var positives = Enumerable.Range(0, np).Where(j => pairOutcomes[j] == "transfer").ToList();
        var negatives = Enumerable.Range(0, np).Where(j => pairOutcomes[j] != "transfer").ToList();
        var aucs = new AucPair(Auc([.. positives.Select(j => tv[j])], [.. negatives.Select(j => tv[j])]),
                               Auc([.. positives.Select(j => distance[j])], [.. negatives.Select(j => distance[j])]));
        int notRetained = controlOutcomes.Count(o => o != "retained");
        var report = new JsonObject
        {
            ["run"] = true,
            ["eligible"] = eligible.Count,
            ["pairs"] = new JsonObject
            {
                ["candidates"] = drawn.Candidates,
                ["drawn"] = np,
                ["transfer"] = transfers,
                ["retained"] = pairOutcomes.Count(o => o == "retained"),
                ["other"] = pairOutcomes.Count(o => o == "other"),
                ["transfer_rate"] = np == 0 ? null : (double)transfers / np,
                ["parameters_of_transfers"] = parameters.ToJson(),
            },
            ["controls"] = new JsonObject
            {
                ["candidates"] = controls.Candidates,
                ["drawn"] = controlOutcomes.Count,
                ["retained"] = controlOutcomes.Count - notRetained,
                ["not_retained"] = notRetained,
                ["not_retained_rate"] = controlOutcomes.Count == 0 ? null : (double)notRetained / controlOutcomes.Count,
            },
            ["lens_tv_at_6"] = np == 0 ? null : Quantiles.Of(tv).ToJson(),
            ["state_distance_h5"] = np == 0 ? null : Quantiles.Of(distance).ToJson(),
            ["auc"] = new JsonObject { ["lens_tv"] = aucs.Lens, ["state_distance"] = aucs.State },
        };
        return (report, new TransferCounts(transfers, np, notRetained, controlOutcomes.Count), aucs);
    }

    /// <summary>The thought-norm ratio ‖h_t‖₂/‖e‖₂ at every iteration of decodes that all ran the same count, and ‖e‖₂.</summary>
    public static (JsonObject Report, List<NormCell> Cells) Norms(int stage, IReadOnlyList<Probed> decodes)
    {
        if (decodes.Count == 0) throw new ArgumentException("no decodes");
        int k = decodes[0].States.Length;
        if (decodes.Any(p => p.States.Length != k)) throw new ArgumentException("every decode must run the same iterations");
        var cells = new List<NormCell>();
        var rows = new JsonArray();
        for (int t = 1; t <= k; t++)
        {
            int at = t;
            var q = Quantiles.Of(decodes.Select(p => Norm(p.States[at - 1]) / Norm(p.Prelude)));
            cells.Add(new NormCell(stage, at, q));
            var row = new JsonObject { ["iteration"] = at };
            foreach (var (key, value) in q.ToJson().ToList()) row[key] = value?.DeepClone();
            rows.Add(row);
        }
        return (new JsonObject
        {
            ["stage"] = stage,
            ["iterations"] = k,
            ["e_norm"] = Quantiles.Of(decodes.Select(p => Norm(p.Prelude))).ToJson(),
            ["ratio"] = rows,
        }, cells);
    }

    /// <summary>
    /// One A2 seed: (a) and (b) on <paramref name="stages"/>[3] (the run's last export), the norm ratio on the last export
    /// of each stage at the stage's iteration count. <paramref name="shippedHaltingOff"/> is §7's guard for the last
    /// export, which only the as-shipped decode reads.
    /// </summary>
    public static SeedProbe RunSeed(IReadOnlyList<ModelWeights> stages, bool shippedHaltingOff, PlanScorer scorer,
                                    IReadOnlyList<Example> examples, int threads)
    {
        if (stages.Count != 4) throw new ArgumentException("one model per stage, 0 to 3");
        if (examples.Count == 0) throw new ArgumentException("no examples");
        var generator = new Generator(new RecurrentModel(stages[3]));
        var byK = new List<IReadOnlyList<Decoded>>();
        for (int k = 1; k < Iterations; k++)
        {
            int iterations = k;
            byK.Add(Each(examples.Count, threads, i => Decoded.Of(scorer, examples[i], generator.Generate(Fixed(Arm.A2, 3, examples[i], iterations)))));
        }
        var six = Each(examples.Count, threads, i => Decode(generator, scorer, examples[i], Fixed(Arm.A2, 3, examples[i], Iterations)));
        var shippedGenerator = new Generator(new RecurrentModel(shippedHaltingOff ? HaltingGuard.Disable(stages[3]) : stages[3]));
        var shipped = Each(examples.Count, threads,
                           i => Decoded.Of(scorer, examples[i], shippedGenerator.Generate(PlanEvaluation.Request(Arm.A2, 3, examples[i], masked: true))));
        var ablation = Ablation(byK, six, shipped);
        ablation["shipped"]!["halting"] = shippedHaltingOff ? "off" : "on";
        var (patching, transfer, auc) = Patching(generator, scorer, examples, six, threads);

        var norms = new JsonArray();
        var cells = new List<NormCell>();
        for (int s = 0; s <= 3; s++)
        {
            int stage = s;
            var stageGenerator = stage == 3 ? generator : new Generator(new RecurrentModel(stages[stage]));
            IReadOnlyList<Probed> decodes = stage == 3 ? six : Each(examples.Count, threads, i =>
                Decode(stageGenerator, scorer, examples[i], Fixed(Arm.A2, stage, examples[i], TrainingPlan.ThoughtSteps(stage))));
            var (report, stageCells) = Norms(stage, decodes);
            norms.Add(report);
            cells.AddRange(stageCells);
        }
        return new SeedProbe(new JsonObject { ["ablation"] = ablation, ["patching"] = patching, ["norms"] = norms },
                             byK[0].Count(d => d.Score.Correct), six.Count(p => p.Decoded.Score.Correct), transfer, auc, cells, six);
    }

    /// <summary>A0's or A1's norm ratio at their one iteration, reported beside A2's.</summary>
    public static JsonObject BaselineNorms(ModelWeights weights, Arm arm, PlanScorer scorer, IReadOnlyList<Example> examples, int threads)
    {
        if (arm == Arm.A2) throw new ArgumentException("A2 is probed by RunSeed");
        var generator = new Generator(new RecurrentModel(weights));
        var decodes = Each(examples.Count, threads, i => Decode(generator, scorer, examples[i], PlanEvaluation.Request(arm, 0, examples[i], masked: true)));
        return Norms(0, decodes).Report;
    }

    /// <summary>The four readings, over A2's seeds, in PATHWAY §12's words.</summary>
    public static JsonObject Readings(IReadOnlyList<SeedProbe> seeds, int examples) => new()
    {
        ["iteration_ablation"] = DepthReading([.. seeds.Select(s => (s.CorrectAt1, s.CorrectAt6))], examples),
        ["patching_transfer"] = TransferReading([.. seeds.Select(s => s.Transfer)]),
        ["patching_lens"] = LensReading([.. seeds.Select(s => s.Auc)]),
        ["thought_norm"] = NormReading([.. seeds.Select(s => s.Norms)]),
    };

    /// <summary>
    /// Writes the k = 6 decodes' thought to <paramref name="directory"/>, all little-endian float32: prelude.f32
    /// [examples, d], states.f32 [examples, 6, d] (h_1..h_6), lens.f32 [examples, 6, vocab], final_norm.f32 [d] and
    /// embed.f32 [vocab, d], so an independent reader can recompute every lens row and norm from the bytes; and
    /// export.json, which names the format, the shapes, the example ids and each file's SHA-256.
    /// </summary>
    public static JsonObject Export(string directory, ModelWeights weights, IReadOnlyList<Example> examples, IReadOnlyList<Probed> decodes)
    {
        var c = weights.Config;
        int d = c.DModel, vocab = c.VocabSize;
        if (decodes.Count == 0 || decodes.Count != examples.Count) throw new ArgumentException("one decode per example");
        int k = decodes[0].States.Length;
        if (decodes.Any(p => p.States.Length != k || p.Lens.Length != k)) throw new ArgumentException("every decode must run the same iterations");
        Directory.CreateDirectory(directory);
        var files = new JsonObject();
        void Write(string name, byte[] bytes)
        {
            AtomicFile.Write(Path.Combine(directory, name), bytes);
            files[name] = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        }
        Write("prelude.f32", Floats(decodes.Select(p => p.Prelude), d));
        Write("states.f32", Floats(decodes.SelectMany(p => p.States), d));
        Write("lens.f32", Floats(decodes.SelectMany(p => p.Lens), vocab));
        Write("final_norm.f32", Floats([weights.FinalNorm.ToArray()], d));
        Write("embed.f32", Floats(Rows(weights.Embed, d), d));
        var index = new JsonObject
        {
            ["format"] = ExportFormat,
            ["version"] = ExportVersion,
            ["examples"] = decodes.Count,
            ["iterations"] = k,
            ["d_model"] = d,
            ["vocab"] = vocab,
            ["rms_eps"] = c.RmsEps,
            ["layout"] = "little-endian float32; prelude [examples, d_model]; states [examples, iterations, d_model] (h_1..h_k); "
                         + "lens [examples, iterations, vocab]; final_norm [d_model]; embed [vocab, d_model]",
            ["ids"] = new JsonArray([.. examples.Select(e => (JsonNode)e.Id)]),
            ["provenance"] = weights.Provenance,
            ["files"] = files,
        };
        AtomicFile.Write(Path.Combine(directory, ExportIndex), Encoding.UTF8.GetBytes(JsonValues.ToIndented(index) + "\n"));
        return index;
    }

    private static IEnumerable<float[]> Rows(ReadOnlyMemory<float> values, int width)
    {
        for (int at = 0; at < values.Length; at += width) yield return values.Slice(at, width).ToArray();
    }

    private static byte[] Floats(IEnumerable<float[]> rows, int width)
    {
        var list = rows.ToList();
        var bytes = new byte[checked(list.Count * width * sizeof(float))];
        int at = 0;
        foreach (var row in list)
        {
            if (row.Length != width) throw new ArgumentException($"a row of {row.Length} values; expected {width}");
            foreach (float v in row)
            {
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(at), v);
                at += sizeof(float);
            }
        }
        return bytes;
    }
}
