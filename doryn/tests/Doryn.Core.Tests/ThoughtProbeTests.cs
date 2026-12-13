using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Doryn.Cli;
using Doryn.Model;
using Doryn.Training;
using Doryn.Weights;
using Xunit;
using CliApp = Doryn.Cli.Cli;

namespace Doryn.Tests;

/// <summary>
/// B-14's analyses (PATHWAY.md §12, 2026-12-10): (a)'s change classes and distances against k = 6, the AUCs and the
/// quantiles, every reading at its boundaries, (b)'s seeded pairs and controls and its parameter attribution, a whole
/// seed on synthetic weights with its export read back by an independent reader, and <c>probe-a2</c>, which refuses
/// to start before the exam has reported and reads §7's guard from <c>score</c>'s reports.
/// </summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class ThoughtProbeTests(DatasetFixture f) : IClassFixture<DatasetFixture>
{
    private static readonly ModelConfig Tiny = ModelConfig.Tiny with { WeightType = WeightDType.F32 };

    private List<Example> Short(int perCategory) =>
        [.. Enum.GetValues<Category>().SelectMany(c => f.Data.Validation
            .Where(e => e.Category == c && TrainingPlan.Sequence(Arm.A1, 0, e).Length <= 200)
            .Take(perCategory))];

    private static PlanShape Shape(string? kind, string actions, string canonical, bool valid = true) =>
        new(valid, kind, actions.Length == 0 ? [] : actions.Split(' '), canonical);

    private static Decoded D(PlanShape shape, bool correct = false) =>
        new(new ExampleScore("x", Category.P, false, false, [], shape.Valid, shape.Kind, correct, 0, 0, 0, false, null), shape);

    private static GenerationResult Result() => new()
    {
        Text = "", PromptTokens = [], OutputTokens = [], Thoughts = [], Stop = StopReason.JsonComplete, Positions = 0, ArenaFloats = 0,
        ElapsedMs = 0, View = Doryn.Automation.Planning.RequestView.Of("", 0),
    };

    [Fact]
    public void TheChangeClassesFollowTheKindTheActionsAndTheCanonicalForm()
    {
        var six = Shape("actions", "text.upper@1 text.trim@1", "c1");
        Assert.Equal(PlanChange.Identical, ThoughtProbe.Change(six, Shape("actions", "text.upper@1 text.trim@1", "c1")));
        Assert.Equal(PlanChange.SlotFlip, ThoughtProbe.Change(six, Shape("actions", "text.upper@1 text.trim@1", "c2")));
        Assert.Equal(PlanChange.ActionFlip, ThoughtProbe.Change(six, Shape("actions", "text.trim@1 text.upper@1", "c3")));
        Assert.Equal(PlanChange.ActionFlip, ThoughtProbe.Change(six, Shape("reply", "", "c4")));
        Assert.Equal(PlanChange.Invalid, ThoughtProbe.Change(six, Shape("actions", "text.upper@1 text.trim@1", "c1", valid: false)));
        Assert.Equal(PlanChange.Invalid, ThoughtProbe.Change(Shape(null, "", "x", valid: false), six));

        // Shapes of real outputs, scored as §8 scores them.
        var scorer = new PlanScorer(f.Sources);
        var p = f.Data.Validation.First(e => e.Category == Category.P);
        var gold = PlanShape.Of(scorer.Score(p, p.Output), p.Output);
        Assert.True(gold.Valid);
        Assert.Equal("actions", gold.Kind);
        Assert.Equal(ThoughtProbe.GoldActions(p), gold.Actions);
        Assert.Equal(PlanScorer.Canonical(JsonNode.Parse(p.Output)), gold.Canonical);
        var junk = PlanShape.Of(scorer.Score(p, "{\"kind\""), "{\"kind\"");
        Assert.False(junk.Valid);
        Assert.Null(junk.Kind);
        Assert.Null(junk.Canonical);
        string reply = """{"text":"hi","kind":"reply"}""";
        var r = PlanShape.Of(scorer.Score(p, reply), reply);
        Assert.Equal("reply", r.Kind);
        Assert.Empty(r.Actions);
        Assert.Equal("""{"kind":"reply","text":"hi"}""", r.Canonical);
    }

    [Fact]
    public void DistancesAucsAndQuantilesAreExact()
    {
        Assert.Equal(0.9, ThoughtProbe.TotalVariation([0.1f, 0.9f, 0f], [1f, 0f, 0f]), 6);
        Assert.Equal(0.0, ThoughtProbe.TotalVariation([0.25f, 0.75f], [0.25f, 0.75f]));
        Assert.Equal(5.0, ThoughtProbe.Norm([3f, 4f]));
        Assert.Equal(0.4, ThoughtProbe.RelativeDistance([3f, 2f], [3f, 4f])); // ‖(0, −2)‖ / ‖b‖ = 2 / 5, not 2 / √13

        Assert.Equal(0.875, ThoughtProbe.Auc([3.0, 2.0], [1.0, 2.0]));
        Assert.Equal(0.5, ThoughtProbe.Auc([1.0], [1.0]));
        Assert.Equal(0.0, ThoughtProbe.Auc([1.0], [2.0]));
        Assert.Null(ThoughtProbe.Auc([], [1.0]));
        Assert.Null(ThoughtProbe.Auc([1.0], []));

        var q = Quantiles.Of(Enumerable.Range(1, 10).Select(i => (double)i).Reverse());
        Assert.Equal((1.0, 1.0, 5.0, 9.0, 10.0), (q.Min, q.P10, q.P50, q.P90, q.Max));
        var big = Quantiles.Of(Enumerable.Range(1, 1220).Select(i => (double)i));
        Assert.Equal((122.0, 610.0, 1098.0), (big.P10, big.P50, big.P90));
        Assert.Equal(7.0, Quantiles.Of([7.0]).P90);
        Assert.Throws<ArgumentException>(() => Quantiles.Of([]));
        Assert.Null(Quantiles.Of([1.0, double.PositiveInfinity]).ToJson()["max"]);
    }

    [Fact]
    public void EveryReadingHoldsAtItsBoundaries()
    {
        Assert.Equal(ThoughtProbe.DepthUsed, ThoughtProbe.DepthReading([(100, 124), (0, 24), (5, 30)], 1200));
        Assert.Equal(ThoughtProbe.Unresolved, ThoughtProbe.DepthReading([(100, 124), (0, 23)], 1200));
        Assert.Equal(ThoughtProbe.DepthNotUsed, ThoughtProbe.DepthReading([(100, 112), (112, 100), (5, 5)], 1200));
        Assert.Equal(ThoughtProbe.Unresolved, ThoughtProbe.DepthReading([(100, 113)], 1200));

        static TransferCounts T(int transfers, int notRetained) => new(transfers, 500, notRetained, 500);
        Assert.Equal(ThoughtProbe.StateHolds, ThoughtProbe.TransferReading([T(250, 50), T(500, 0), T(300, 10)]));
        Assert.Equal(ThoughtProbe.Partial, ThoughtProbe.TransferReading([T(250, 51), T(500, 0), T(300, 10)]));
        Assert.Equal(ThoughtProbe.Partial, ThoughtProbe.TransferReading([T(249, 0), T(500, 0), T(300, 0)]));
        Assert.Equal(ThoughtProbe.StateDoesnt, ThoughtProbe.TransferReading([T(50, 400), T(0, 0), T(10, 500)]));
        Assert.Equal(ThoughtProbe.Partial, ThoughtProbe.TransferReading([T(51, 0), T(0, 0), T(0, 0)]));
        Assert.Equal(ThoughtProbe.NotRunOnEverySeed, ThoughtProbe.TransferReading([T(500, 0), null, T(500, 0)]));
        Assert.Equal(ThoughtProbe.NotRunOnEverySeed, ThoughtProbe.TransferReading([T(500, 0), new TransferCounts(0, 0, 0, 0)]));

        Assert.Equal(ThoughtProbe.LensTracks, ThoughtProbe.LensReading([new AucPair(0.75, 0.1), new AucPair(0.9, null)]));
        Assert.Equal(ThoughtProbe.LensNotUsed, ThoughtProbe.LensReading([new AucPair(0.60, 0.61), new AucPair(0.2, 0.9)]));
        Assert.Equal(ThoughtProbe.Unresolved, ThoughtProbe.LensReading([new AucPair(0.60, 0.60)]));
        Assert.Equal(ThoughtProbe.Unresolved, ThoughtProbe.LensReading([new AucPair(null, 0.9)]));
        Assert.Equal(ThoughtProbe.Unresolved, ThoughtProbe.LensReading([new AucPair(0.75, 0.1), new AucPair(0.74, 0.9)]));
        Assert.Equal(ThoughtProbe.NotRunOnEverySeed, ThoughtProbe.LensReading([new AucPair(0.9, 0.9), null]));

        static Quantiles Q(double p10, double p50, double p90) => new(p10, p10, p50, p90, p90);
        static List<NormCell> Seed(double first, double last, double p90 = 5, double p10 = 0.5) =>
            [new NormCell(0, 1, Q(p10, 1, p90)), new NormCell(3, 1, Q(0.5, first, 5)), new NormCell(3, 6, Q(0.5, last, 5))];
        Assert.Equal(ThoughtProbe.InScale, ThoughtProbe.NormReading([Seed(1, 2), Seed(1, 0.5)]));
        Assert.Equal(ThoughtProbe.Drifts, ThoughtProbe.NormReading([Seed(1, 2.01), Seed(1, 0.49)]));
        Assert.Equal(ThoughtProbe.InScale, ThoughtProbe.NormReading([Seed(1, 2.01), Seed(1, 1.5)]));
        Assert.Equal(ThoughtProbe.OutsideScale, ThoughtProbe.NormReading([Seed(1, 1, p90: 10.01), Seed(1, 1)]));
        Assert.Equal(ThoughtProbe.OutsideScale, ThoughtProbe.NormReading([Seed(1, 2.01, p10: 0.099), Seed(1, 2.01)]));
        Assert.Equal(ThoughtProbe.InScale, ThoughtProbe.NormReading([Seed(1, 1, p90: 10, p10: 0.1)]));
    }

    [Fact]
    public void PairsAreSeededAndEveryDrawnPairQualifies()
    {
        var eligible = new List<(string Family, string Actions)> { ("f1", "a"), ("f1", "a"), ("f1", "b"), ("f2", "b"), ("f2", "c"), ("f3", "a") };
        var pairs = ThoughtProbe.DrawPairs(eligible, controls: false);
        Assert.Equal(16, pairs.Candidates);
        Assert.Equal(ThoughtProbe.PairsPerSeed, pairs.Drawn.Count);
        Assert.All(pairs.Drawn, p =>
        {
            Assert.NotEqual(eligible[p.A].Family, eligible[p.B].Family);
            Assert.NotEqual(eligible[p.A].Actions, eligible[p.B].Actions);
        });
        Assert.Equal(16, pairs.Drawn.Distinct().Count());
        Assert.Equal(pairs.Drawn, ThoughtProbe.DrawPairs(eligible, controls: false).Drawn);
        Assert.NotEqual(pairs.Drawn, ThoughtProbe.DrawPairs(eligible, controls: false, seed: 7).Drawn);

        var controls = ThoughtProbe.DrawPairs(eligible, controls: true);
        Assert.Equal(2, controls.Candidates);
        Assert.All(controls.Drawn, p => Assert.True(p.A != p.B && eligible[p.A] == eligible[p.B]));
        var none = ThoughtProbe.DrawPairs([("f1", "a"), ("f2", "a")], controls: false);
        Assert.Equal(0, none.Candidates);
        Assert.Empty(none.Drawn);

        static string Plan(params (string Action, string Params)[] steps) => "{\"kind\":\"actions\",\"steps\":["
            + string.Join(",", steps.Select((s, i) => $"{{\"action\":\"{s.Action}\",\"id\":\"s{i + 1}\",\"params\":{s.Params}}}")) + "]}";
        string a = Plan(("text.upper@1", """{"text":"x"}"""), ("text.trim@1", """{"n":1,"text":"y"}"""));
        string b = Plan(("text.lower@1", """{"m":2,"text":"x"}"""));
        string patched = Plan(("text.upper@1", """{"m":2,"text":"x"}"""), ("text.trim@1", """{"n":1,"text":"z"}"""));
        Assert.Equal(new ParameterCounts(1, 1, 1, 1), ThoughtProbe.Attribute(patched, a, b));
    }

    [Fact]
    public void TheAblationCountsChangesAgainstSixAndScoresTheDistancesAtK()
    {
        var reference = Shape("actions", "text.upper@1", "c");
        Probed P(float[] lens1, float[] h1, bool correct) => new(Result(), D(reference, correct), [1f, 0f],
            [h1, .. Enumerable.Repeat(new float[] { 1f, 0f }, 5)], [lens1, .. Enumerable.Repeat(new float[] { 1f, 0f, 0f }, 5)]);
        Probed[] six = [P([0.1f, 0.9f, 0f], [0f, 3f], correct: true), P([0.9f, 0.1f, 0f], [1f, 0.5f], correct: false)];
        List<IReadOnlyList<Decoded>> byK =
        [
            [D(Shape("actions", "text.lower@1", "d")), D(reference)],
            [D(reference), D(reference)], [D(reference), D(reference)], [D(reference), D(reference)], [D(reference), D(reference)],
        ];
        Decoded[] shipped = [D(reference, correct: true), D(Shape("actions", "text.upper@1", "e"))];

        var report = ThoughtProbe.Ablation(byK, six, shipped);
        var k1 = report["by_k"]![0]!;
        Assert.Equal((1, 0, 1, 0, 0), (k1["k"]!.GetValue<int>(), k1["correct"]!.GetValue<int>(), k1["identical"]!.GetValue<int>(),
                                       k1["slot_flip"]!.GetValue<int>(), k1["invalid"]!.GetValue<int>()));
        Assert.Equal(1, k1["action_flip"]!.GetValue<int>());
        var k6 = report["by_k"]![5]!;
        Assert.Equal((6, 1, 2), (k6["k"]!.GetValue<int>(), k6["correct"]!.GetValue<int>(), k6["identical"]!.GetValue<int>()));
        Assert.Equal((1, 1, 1), (report["shipped"]!["correct"]!.GetValue<int>(), report["shipped"]!["identical"]!.GetValue<int>(),
                                 report["shipped"]!["slot_flip"]!.GetValue<int>()));

        var t1 = report["lens_against_cause"]![0]!;
        Assert.Equal(0.9, t1["lens_tv_from_6"]!["max"]!.GetValue<double>(), 6);
        Assert.Equal(Math.Sqrt(10), t1["state_distance_from_6"]!["max"]!.GetValue<double>(), 9);
        Assert.Equal(0.0, report["lens_against_cause"]![5]!["lens_tv_from_6"]!["max"]!.GetValue<double>());

        var auc1 = report["flip_auc"]![0]!;
        Assert.Equal((1, 1, 0), (auc1["flips"]!.GetValue<int>(), auc1["identical"]!.GetValue<int>(), auc1["invalid_left_out"]!.GetValue<int>()));
        Assert.Equal(1.0, auc1["lens_tv"]!.GetValue<double>());
        Assert.Equal(1.0, auc1["state_distance"]!.GetValue<double>());
        Assert.Null(report["flip_auc"]![1]!["lens_tv"]);
        Assert.Throws<ArgumentException>(() => ThoughtProbe.Ablation(byK.Take(4).ToList(), six, shipped));
    }

    [Fact]
    public void ASeedRunsEveryAnalysisAndItsExportReadsBack()
    {
        var examples = Short(1);
        var stages = Enumerable.Range(0, 4).Select(s => ModelWeights.Synthetic(Tiny, (ulong)(11 + s))).ToList();
        var scorer = new PlanScorer(f.Sources);
        var probe = ThoughtProbe.RunSeed(stages, shippedHaltingOff: true, scorer, examples, threads: 2);

        var r = probe.Report;
        Assert.Equal(6, r["ablation"]!["by_k"]!.AsArray().Count);
        Assert.Equal(examples.Count, r["ablation"]!["examples"]!.GetValue<int>());
        Assert.Equal("off", r["ablation"]!["shipped"]!["halting"]!.GetValue<string>());
        Assert.False(r["patching"]!["run"]!.GetValue<bool>());   // untrained weights get nothing right: fewer than 20 eligible
        Assert.Null(probe.Transfer);
        Assert.Equal(new[] { 1, 2, 4, 6 }, r["norms"]!.AsArray().Select(n => n!["iterations"]!.GetValue<int>()));
        Assert.Equal(13, probe.Norms.Count);

        // With no intervention, every probed decode is Generator's own, bit for bit.
        var g = new Generator(new RecurrentModel(stages[3]));
        for (int i = 0; i < examples.Count; i++)
        {
            Assert.Equal(g.Generate(ThoughtProbe.Fixed(Arm.A2, 3, examples[i], 6)).Fingerprint(), probe.Six[i].Result.Fingerprint());
            Assert.Equal(6, probe.Six[i].States.Length);
        }

        string dir = Path.Combine(Path.GetTempPath(), "doryn-probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            ThoughtProbe.Export(dir, stages[3], examples, probe.Six);
            ReadBack(dir, examples, probe);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>An independent reader: JSON by System.Text.Json, floats by BinaryPrimitives, every lens row and the norm
    /// ratios recomputed in double from the bytes.</summary>
    private static void ReadBack(string dir, IReadOnlyList<Example> examples, SeedProbe probe)
    {
        var index = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "export.json")))!;
        Assert.Equal("doryn-probe-states", index["format"]!.GetValue<string>());
        Assert.Equal(1, index["version"]!.GetValue<int>());
        int n = index["examples"]!.GetValue<int>(), k = index["iterations"]!.GetValue<int>();
        int d = index["d_model"]!.GetValue<int>(), vocab = index["vocab"]!.GetValue<int>();
        double eps = index["rms_eps"]!.GetValue<double>();
        Assert.Equal((examples.Count, 6), (n, k));
        Assert.Equal(examples.Select(e => e.Id), index["ids"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.Equal(5, index["files"]!.AsObject().Count);
        foreach (var (name, sha) in index["files"]!.AsObject())
            Assert.Equal(sha!.GetValue<string>(), Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(dir, name)))).ToLowerInvariant());

        float[] Read(string name, int count)
        {
            var bytes = File.ReadAllBytes(Path.Combine(dir, name));
            Assert.Equal(count * 4, bytes.Length);
            var values = new float[count];
            for (int i = 0; i < count; i++) values[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(4 * i));
            return values;
        }
        var prelude = Read("prelude.f32", n * d);
        var states = Read("states.f32", n * k * d);
        var lens = Read("lens.f32", n * k * vocab);
        var gain = Read("final_norm.f32", d);
        var embed = Read("embed.f32", vocab * d);
        for (int i = 0; i < n; i++)
            for (int t = 0; t < k; t++)
            {
                int h = (i * k + t) * d;
                double meanSquare = 0;
                for (int j = 0; j < d; j++) meanSquare += (double)states[h + j] * states[h + j];
                double inv = 1 / Math.Sqrt(meanSquare / d + eps);
                var logits = new double[vocab];
                for (int v = 0; v < vocab; v++)
                {
                    double sum = 0;
                    for (int j = 0; j < d; j++) sum += states[h + j] * inv * gain[j] * embed[v * d + j];
                    logits[v] = sum;
                }
                double max = logits.Max(), z = logits.Sum(x => Math.Exp(x - max));
                for (int v = 0; v < vocab; v++)
                {
                    double want = Math.Exp(logits[v] - max) / z, got = lens[(i * k + t) * vocab + v];
                    Assert.True(Math.Abs(want - got) < 1e-4, $"example {i}, iteration {t + 1}, token {v}: {got} vs {want}");
                }
            }

        static double Norm(float[] values, int at, int width)
        {
            double sum = 0;
            for (int j = 0; j < width; j++) sum += (double)values[at + j] * values[at + j];
            return Math.Sqrt(sum);
        }
        for (int t = 1; t <= k; t++)
        {
            var ratios = Enumerable.Range(0, n).Select(i => Norm(states, (i * k + t - 1) * d, d) / Norm(prelude, i * d, d)).Order().ToList();
            var cell = probe.Norms.Single(c => c.Stage == 3 && c.Iteration == t);
            Assert.Equal(ratios[0], cell.Ratio.Min, 12);
            Assert.Equal(ratios[^1], cell.Ratio.Max, 12);
        }
    }

    [Fact]
    public void PatchingDrawsPairsAndControlsOfEligibleExamples()
    {
        // Untrained weights get nothing right, so every P example is marked eligible here to run (b)'s mechanics.
        var ps = f.Data.Validation.Where(e => e.Category == Category.P && TrainingPlan.Sequence(Arm.A1, 0, e).Length <= 200).ToList();
        var twin = ps.GroupBy(e => e.Family).First(g => g.Count() >= 2).Take(2).ToList();
        var others = ps.Where(e => e.Family != twin[0].Family).GroupBy(e => e.Family).Take(2).Select(g => g.First());
        var examples = twin.Concat(others).ToList();
        var scorer = new PlanScorer(f.Sources);
        var generator = new Generator(new RecurrentModel(ModelWeights.Synthetic(Tiny, 5)));
        var six = examples.Select(e => ThoughtProbe.Decode(generator, scorer, e, ThoughtProbe.Fixed(Arm.A2, 3, e, 6)))
            .Select(p => p with { Decoded = p.Decoded with { Score = p.Decoded.Score with { Correct = true } } }).ToList();

        var (report, counts, auc) = ThoughtProbe.Patching(generator, scorer, examples, six, threads: 2, minEligible: 2, pairs: 3);
        Assert.True(report["run"]!.GetValue<bool>());
        Assert.Equal(4, report["eligible"]!.GetValue<int>());
        if (counts is null) throw new InvalidOperationException("(b) didn't run");
        Assert.Equal(3, counts.Pairs);
        var drawn = report["pairs"]!;
        Assert.Equal(3, drawn["transfer"]!.GetValue<int>() + drawn["retained"]!.GetValue<int>() + drawn["other"]!.GetValue<int>());
        int controls = report["controls"]!["candidates"]!.GetValue<int>();
        Assert.Equal(controls > 0 ? 3 : 0, counts.Controls);
        Assert.NotNull(auc);

        var (refused, none, _) = ThoughtProbe.Patching(generator, scorer, examples, six, threads: 2, minEligible: 5);
        Assert.False(refused["run"]!.GetValue<bool>());
        Assert.Null(none);
        Assert.Throws<InvalidOperationException>(() =>
            ThoughtProbe.Decode(generator, scorer, examples[0], ThoughtProbe.Fixed(Arm.A2, 3, examples[0], 4), six[1].States[4]));
    }

    [Fact]
    public void ProbeA2RunsOnlyAfterTheExamAndReadsTheGuardFromScore()
    {
        string runs = Path.Combine(Path.GetTempPath(), "doryn-probe-a2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runs);
        try
        {
            (int Code, string Out, string Err) Run(params string[] args)
            {
                var o = new StringWriter();
                var e = new StringWriter();
                int code = CliApp.Run(args, o, e);
                return (code, o.ToString(), e.ToString());
            }
            void Write(string path, string text) => File.WriteAllBytes(path, Encoding.UTF8.GetBytes(text));

            var (code, _, err) = Run("probe-a2", "--runs", runs, "--dir", DatasetFixture.Directory);
            Assert.Equal(1, code);
            Assert.Contains("after the exam has reported", err);
            Assert.Equal(2, Run("probe-a2").Code);

            Directory.CreateDirectory(Path.Combine(runs, MatrixCommands.ExamDirectory));
            Write(Path.Combine(runs, MatrixCommands.ExamDirectory, MatrixCommands.ExamReport), "{}");
            const long n = 10;
            string manifest = DataManifest.ShortHash(f.CommittedManifest);
            int validation = f.Data.Validation.Count;
            string onReport = "";
            foreach (var arm in TrainingPlan.T2bArms)
                foreach (ulong seed in TrainingPlan.Seeds)
                {
                    string run = Path.Combine(runs, MatrixCommands.RunName(arm, seed));
                    Directory.CreateDirectory(Path.Combine(run, "eval"));
                    Write(Path.Combine(run, TrainingRun.SummaryFile),
                          new JsonObject { ["arm"] = arm.ToString(), ["seed"] = seed, ["planned_steps"] = n, ["finished"] = true }.ToJsonString());
                    foreach (long step in arm == Arm.A2 ? new long[] { 4, 6, 8, 10 } : [10])
                        WeightFileWriter.Write(ModelWeights.Synthetic(Tiny, seed + (ulong)step), Path.Combine(run, CheckpointSchedule.Name(step, false) + ".dwt"));
                    if (arm != Arm.A2) continue;
                    string weights = Path.Combine(run, CheckpointSchedule.Name(n, false) + ".dwt");
                    string sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(weights))).ToLowerInvariant();
                    foreach (bool off in new[] { false, true })
                    {
                        string path = Path.Combine(run, "eval", CheckpointSchedule.Name(n, false) + (off ? "-off" : "") + ".json");
                        if (!off && seed == TrainingPlan.Seeds[0]) onReport = path;
                        Write(path, new JsonObject
                        {
                            ["arm"] = "A2", ["stage"] = 3, ["split"] = "validation", ["halting"] = off ? "off" : "on", ["examples"] = validation,
                            ["data_manifest"] = manifest, ["weights_sha256"] = sha,
                            // The head costs 20 of 1,220 points' worth: §7's guard ships it off.
                            ["masked"] = new JsonObject { ["schema_valid_plan_accuracy"] = new JsonObject { ["count"] = off ? 30 : 10, ["n"] = validation } },
                        }.ToJsonString());
                    }
                }

            (code, var output, err) = Run("probe-a2", "--runs", runs, "--dir", DatasetFixture.Directory, "--limit", "2", "--threads", "2");
            Assert.True(code == 0, err);
            Assert.Contains("A2-s2028: correct at 1 iteration", output);
            var report = JsonNode.Parse(File.ReadAllText(Path.Combine(runs, "probe", "report.json")))!;
            Assert.Equal(2, report["examples"]!.GetValue<int>());
            Assert.True(report["smoke_test"]!.GetValue<bool>());
            Assert.Equal("validation", report["split"]!.GetValue<string>());
            var seed2026 = report["seeds"]!["A2-s2026"]!;
            Assert.Equal("off", seed2026["shipped_halting"]!.GetValue<string>());
            Assert.Equal(new long[] { 4, 6, 8, 10 }, seed2026["models"]!.AsArray().Select(m => m!["step"]!.GetValue<long>()));
            Assert.Equal(ThoughtProbe.NotRunOnEverySeed, report["readings"]!["patching_transfer"]!.GetValue<string>());
            Assert.Contains(report["readings"]!["thought_norm"]!.GetValue<string>(), new[] { ThoughtProbe.OutsideScale, ThoughtProbe.Drifts, ThoughtProbe.InScale });
            Assert.Equal(6, report["a0_a1_norms"]!.AsObject().Count);
            Assert.True(File.Exists(Path.Combine(runs, "probe", "A2-s2027.json")));
            Assert.True(File.Exists(Path.Combine(runs, "probe", "A2-s2028-states", "export.json")));

            // A guard report that doesn't name the export it scored is refused.
            Write(onReport, File.ReadAllText(onReport).Replace("\"weights_sha256\":\"", "\"weights_sha256\":\"00"));
            (code, _, err) = Run("probe-a2", "--runs", runs, "--dir", DatasetFixture.Directory, "--limit", "2");
            Assert.Equal(1, code);
            Assert.Contains("doesn't describe", err);
        }
        finally
        {
            Directory.Delete(runs, recursive: true);
        }
    }
}
