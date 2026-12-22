using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Doryn.Cli;
using Doryn.Model;
using Doryn.Tensors;
using Doryn.Training;
using Doryn.Weights;
using Xunit;
using CliApp = Doryn.Cli.Cli;

namespace Doryn.Tests;

/// <summary>
/// Q-I, Pass 2's post-selection thought readout (PATHWAY.md §12, 2026-12-13): the direction statistics against a
/// double-precision reference (pairwise cosines and Jacobi eigenvalues), the spread label and the readings over an arm's
/// seeds at their boundaries, the one-iteration comparison's counts and null shares, a chosen checkpoint probed at its
/// own stage's depth, (b) at depth 2, and <c>probe-a2</c> on a selection sealed for Pass 2's matrix.
/// </summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class ThoughtReadoutTests(DatasetFixture f) : IClassFixture<DatasetFixture>
{
    private static readonly ModelConfig Tiny = ModelConfig.Tiny with { WeightType = WeightDType.F32 };

    private List<Example> Short(int perCategory) =>
        [.. Enum.GetValues<Category>().SelectMany(c => f.Data.Validation
            .Where(e => e.Category == c && TrainingPlan.Sequence(Arm.A1, 0, e).Length <= 200)
            .Take(perCategory))];

    private static List<float[]> Random(int n, int d, ulong seed, float offset = 0)
    {
        var rng = new SplitMix64(seed);
        return [.. Enumerable.Range(0, n).Select(_ => Enumerable.Range(0, d).Select(i => rng.NextFloat() * 2 - 1 + (i == 0 ? offset : 0)).ToArray())];
    }

    private static double ReferenceCosine(IReadOnlyList<float[]> states)
    {
        double sum = 0;
        int pairs = 0;
        for (int i = 0; i < states.Count; i++)
            for (int j = i + 1; j < states.Count; j++)
            {
                double dot = 0, a = 0, b = 0;
                for (int t = 0; t < states[i].Length; t++)
                {
                    dot += (double)states[i][t] * states[j][t];
                    a += (double)states[i][t] * states[i][t];
                    b += (double)states[j][t] * states[j][t];
                }
                sum += dot / Math.Sqrt(a * b);
                pairs++;
            }
        return sum / pairs;
    }

    /// <summary>(Σλ)² / Σλ² from the covariance's eigenvalues, by cyclic Jacobi rotations.</summary>
    private static double ReferenceRatio(IReadOnlyList<float[]> states)
    {
        int n = states.Count, d = states[0].Length;
        var mean = new double[d];
        foreach (var h in states)
            for (int i = 0; i < d; i++) mean[i] += h[i] / (double)n;
        var c = new double[d, d];
        foreach (var h in states)
            for (int a = 0; a < d; a++)
                for (int b = 0; b < d; b++) c[a, b] += (h[a] - mean[a]) * (h[b] - mean[b]) / n;
        for (int sweep = 0; sweep < 100; sweep++)
            for (int p = 0; p < d; p++)
                for (int q = p + 1; q < d; q++)
                {
                    if (Math.Abs(c[p, q]) < 1e-300) continue;
                    double theta = (c[q, q] - c[p, p]) / (2 * c[p, q]);
                    double t = Math.Sign(theta == 0 ? 1 : theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    double cos = 1 / Math.Sqrt(t * t + 1), sin = t * cos;
                    for (int k = 0; k < d; k++)
                    {
                        double kp = c[k, p], kq = c[k, q];
                        c[k, p] = cos * kp - sin * kq;
                        c[k, q] = sin * kp + cos * kq;
                    }
                    for (int k = 0; k < d; k++)
                    {
                        double pk = c[p, k], qk = c[q, k];
                        c[p, k] = cos * pk - sin * qk;
                        c[q, k] = sin * pk + cos * qk;
                    }
                }
        var eigen = Enumerable.Range(0, d).Select(i => c[i, i]).ToList();
        return eigen.Sum() * eigen.Sum() / eigen.Sum(l => l * l);
    }

    [Fact]
    public void DirectionStatisticsMatchADoublePrecisionReference()
    {
        foreach (var (n, d, seed, offset) in new[] { (9, 6, 7UL, 3f), (5, 8, 11UL, 0f), (12, 4, 13UL, -2f) })
        {
            var states = Random(n, d, seed, offset);
            Assert.Equal(ReferenceCosine(states), ThoughtDirection.MeanCosine(states)!.Value, 12);
            double ratio = ThoughtDirection.ParticipationRatio(states)!.Value;
            Assert.Equal(ReferenceRatio(states), ratio, 9);
            Assert.InRange(ratio, 1, Math.Min(d, n - 1) + 1e-9);
            // The ratio has no scale, and the centring removes a shared offset.
            Assert.Equal(ratio, ThoughtDirection.ParticipationRatio([.. states.Select(h => h.Select(v => 2 * v).ToArray())])!.Value, 12);
            Assert.Equal(ratio, ThoughtDirection.ParticipationRatio([.. states.Select(h => h.Select(v => v + 5f).ToArray())])!.Value, 4);

            var next = Random(n, d, seed + 100);
            var r = Enumerable.Range(0, n).Select(i => ThoughtProbe.RelativeDistance(states[i], next[i])).Order().ToList();
            double median = n % 2 == 1 ? r[n / 2] : (r[n / 2 - 1] + r[n / 2]) / 2;
            Assert.Equal(median, ThoughtDirection.MedianStep(states, next)!.Value, 15);
        }

        // Spread along ±e1, ±e2, ±e3 is isotropic over three directions; along one line it is one direction.
        float[] E(int i, float s) => [.. Enumerable.Range(0, 5).Select(j => j == i ? s : 0f)];
        Assert.Equal(3.0, ThoughtDirection.ParticipationRatio([E(0, 1), E(0, -1), E(1, 1), E(1, -1), E(2, 1), E(2, -1)])!.Value, 12);
        Assert.Equal(1.0, ThoughtDirection.ParticipationRatio([E(1, 1), E(1, 2), E(1, -3)])!.Value, 12);
        Assert.Equal(-1.0 / 3, ThoughtDirection.MeanCosine([E(0, 1), E(0, -1), E(0, 2)])!.Value, 12);

        // A zero state has no direction; one state, or identical ones, give nothing to compare.
        var some = Random(4, 3, 17);
        Assert.Equal(ThoughtDirection.MeanCosine(some), ThoughtDirection.MeanCosine([.. some, new float[3]]));
        Assert.Null(ThoughtDirection.MeanCosine([some[0], new float[3]]));
        Assert.Null(ThoughtDirection.ParticipationRatio([some[0]]));
        Assert.Null(ThoughtDirection.ParticipationRatio([some[0], some[0], some[0]]));
        Assert.Equal(1.0, ThoughtDirection.MeanCosine([some[0], some[0]])!.Value, 12);
        Assert.Throws<ArgumentException>(() => ThoughtDirection.MeanCosine([some[0], new float[2]]));
        Assert.Throws<ArgumentException>(() => ThoughtDirection.ParticipationRatio([some[0], new float[2]]));

        // Rows read e at k = 0 and h_k at k ≥ 1, and r_k against the state before.
        var preludes = Random(5, 4, 31);
        var h1 = Random(5, 4, 32, offset: 1);
        var h2 = Random(5, 4, 33);
        var probed = Enumerable.Range(0, 5).Select(i => new Probed(new GenerationResult
        {
            Text = "", PromptTokens = [], OutputTokens = [], Thoughts = [], Stop = StopReason.JsonComplete, Positions = 0, ArenaFloats = 0,
            ElapsedMs = 0, View = Doryn.Automation.Planning.RequestView.Of("", 0),
        }, null!, preludes[i], [h1[i], h2[i]], [[1f], [1f]])).ToList();
        var rows = ThoughtDirection.Rows(probed);
        Assert.Equal(new[] { 0, 1, 2 }, rows.Select(r => r.K));
        Assert.Equal((ThoughtDirection.MeanCosine(preludes), ThoughtDirection.ParticipationRatio(preludes), (double?)null),
                     (rows[0].MeanCosine, rows[0].ParticipationRatio, rows[0].MedianR));
        Assert.Equal((ThoughtDirection.MeanCosine(h1), ThoughtDirection.ParticipationRatio(h1), ThoughtDirection.MedianStep(preludes, h1)),
                     (rows[1].MeanCosine, rows[1].ParticipationRatio, rows[1].MedianR));
        Assert.Equal(ThoughtDirection.MedianStep(h1, h2), rows[2].MedianR);
        Assert.Throws<ArgumentException>(() => ThoughtDirection.Rows([probed[0], probed[1] with { States = [h1[1]] }]));

        Assert.Equal(2.0, ThoughtDirection.Median([3.0, 1.0, 2.0]));
        Assert.Equal(2.5, ThoughtDirection.Median([4.0, 1.0, 2.0, 3.0]));
        Assert.Null(ThoughtDirection.Median([]));
        // r_k is left out where h_k is zero.
        Assert.Equal(1.0, ThoughtDirection.MedianStep([[2f, 0f], [1f, 0f]], [[1f, 0f], [0f, 0f]])!.Value, 12);
        Assert.Equal(Math.Sqrt(2), ThoughtDirection.MedianStep([[1f, 0f]], [[0f, 1f]])!.Value, 12);
    }

    private static ModelProbe Probe(int depth, int atOne = 0, int atDepth = 0, double?[]? ratios = null, TransferCounts? transfer = null) =>
        new(new JsonObject(), depth == 1 ? 0 : depth / 2, depth, atOne, atDepth, transfer, transfer is null ? null : new AucPair(0.5, 0.5),
            [.. Enumerable.Range(0, depth + 1).Select(k => new DirectionRow(k, 0.1 * k, ratios is null ? k + 1.0 : ratios[k], k == 0 ? null : 0.01 * k))]);

    [Fact]
    public void TheSpreadLabelAndTheReadingsOverSeedsHoldAtTheirBoundaries()
    {
        Assert.Equal(ThoughtDirection.Widens, ThoughtDirection.SpreadLabel([(2, 1.0, 1.5), (4, 2.0, 2.1), (6, 3.0, 9.0)]));
        Assert.Equal(ThoughtDirection.Narrows, ThoughtDirection.SpreadLabel([(2, 1.5, 1.0), (4, 2.1, 2.0), (6, 9.0, 3.0)]));
        Assert.Equal(ThoughtDirection.Mixed, ThoughtDirection.SpreadLabel([(2, 1.0, 1.5), (4, 2.0, 2.0), (6, 3.0, 9.0)]));
        Assert.Equal(ThoughtDirection.Mixed, ThoughtDirection.SpreadLabel([(2, 1.0, 1.5), (4, null, 2.0), (6, 3.0, 9.0)]));
        Assert.Equal(ThoughtProbe.NotApplicableOnEverySeed, ThoughtDirection.SpreadLabel([(2, 1.0, 1.5), (1, 2.0, 2.0), (6, 3.0, 9.0)]));

        // (a) at the split's scale: 100 × (correct at K − correct at 1) ≥ 2n on every seed, here with n = 300.
        var used = new[] { Probe(2, 10, 16), Probe(4, 10, 16), Probe(6, 0, 6) };
        Assert.Equal(ThoughtProbe.DepthUsed, ThoughtProbe.ArmReadings(used, 300)["iteration_ablation"]!.GetValue<string>());
        var flat = new[] { Probe(2, 10, 13), Probe(4, 10, 7), Probe(6, 5, 5) };
        Assert.Equal(ThoughtProbe.DepthNotUsed, ThoughtProbe.ArmReadings(flat, 300)["iteration_ablation"]!.GetValue<string>());
        var early = new[] { Probe(1, 10, 10), Probe(4, 10, 16), Probe(6, 0, 6) };
        var readings = ThoughtProbe.ArmReadings(early, 300);
        Assert.Equal(ThoughtProbe.NotApplicableOnEverySeed, readings["iteration_ablation"]!.GetValue<string>());
        Assert.Equal(ThoughtProbe.NotApplicableOnEverySeed, readings["direction_spread"]!.GetValue<string>());
        Assert.Equal(ThoughtProbe.NotRunOnEverySeed, readings["patching_transfer"]!.GetValue<string>());
        Assert.Equal(ThoughtProbe.NotRunOnEverySeed, readings["patching_lens"]!.GetValue<string>());
        var transfer = new TransferCounts(5, 100, 0, 100);
        var patched = ThoughtProbe.ArmReadings([Probe(2, transfer: transfer), Probe(4, transfer: transfer), Probe(6, transfer: transfer)], 300);
        Assert.Equal(ThoughtProbe.StateDoesnt, patched["patching_transfer"]!.GetValue<string>());
        Assert.Equal(ThoughtDirection.Widens, patched["direction_spread"]!.GetValue<string>());

        // Over seeds, each k counts the seeds that reach it; an undefined value is left out of the interval.
        var rows = ThoughtDirection.OverSeeds([Probe(2), Probe(4, ratios: [1, null, 3, 4, 5]), Probe(4)]);
        Assert.Equal(new[] { 3, 3, 3, 2, 2 }, rows.Select(r => r!["seeds"]!.GetValue<int>()));
        Assert.Null(rows[0]!["median_r"]);
        var k1 = rows[1]!["participation_ratio"]!;
        Assert.Equal((2.0, 2.0, 2.0, 2), (k1["mean"]!.GetValue<double>(), k1["min"]!.GetValue<double>(), k1["max"]!.GetValue<double>(),
                                          k1["defined"]!.GetValue<int>()));
        var k2 = rows[2]!["participation_ratio"]!;
        Assert.Equal((3.0, 3.0, 3.0, 3), (k2["mean"]!.GetValue<double>(), k2["min"]!.GetValue<double>(), k2["max"]!.GetValue<double>(),
                                          k2["defined"]!.GetValue<int>()));
        Assert.Equal(0.04, rows[4]!["median_r"]!["max"]!.GetValue<double>(), 12);
        Assert.Throws<ArgumentException>(() => ThoughtProbe.ArmReadings([], 300));
    }

    [Fact]
    public void TheOneIterationComparisonCountsAgreementAndLeavesEmptySharesNull()
    {
        var report = ThoughtProbe.OneIteration([("a", true), ("b", false), ("c", false), ("d", true)],
                                               [("a", true), ("x", true), ("c", false), ("y", false)]);
        Assert.Equal((4, 2, 2, 1), (report["examples"]!.GetValue<int>(), report["differ"]!.GetValue<int>(), report["agree"]!.GetValue<int>(),
                                    report["agree_correct"]!.GetValue<int>()));
        Assert.Equal(0.5, report["agree_accuracy"]!.GetValue<double>());
        Assert.Equal((1, 1), (report["differ_correct_shipped"]!.GetValue<int>(), report["differ_correct_one_iteration"]!.GetValue<int>()));
        Assert.Equal((0.5, 0.5), (report["differ_accuracy_shipped"]!.GetValue<double>(), report["differ_accuracy_one_iteration"]!.GetValue<double>()));
        Assert.Equal((2, 1), (report["wrong_shipped"]!.GetValue<int>(), report["wrong_shipped_differ"]!.GetValue<int>()));
        Assert.Equal(0.5, report["wrong_shipped_differ_share"]!.GetValue<double>());

        // No differing decodes and no wrong shipped decodes: those shares have no examples, so they are null, not 0.
        var same = ThoughtProbe.OneIteration([("a", true), ("b", true)], [("a", true), ("b", true)]);
        Assert.Equal(0, same["differ"]!.GetValue<int>());
        Assert.Null(same["differ_accuracy_shipped"]);
        Assert.Null(same["differ_accuracy_one_iteration"]);
        Assert.Null(same["wrong_shipped_differ_share"]);
        Assert.Equal(1.0, same["agree_accuracy"]!.GetValue<double>());
        var apart = ThoughtProbe.OneIteration([("a", false)], [("A", false)]);
        Assert.Null(apart["agree_accuracy"]);
        Assert.Equal(1.0, apart["wrong_shipped_differ_share"]!.GetValue<double>());
        Assert.Throws<ArgumentException>(() => ThoughtProbe.OneIteration([("a", true)], []));
    }

    [Fact]
    public void AChosenCheckpointIsProbedAtItsOwnStagesDepth()
    {
        var examples = Short(1);
        var scorer = new PlanScorer(f.Sources);
        var weights = ModelWeights.Synthetic(Tiny with { RelativeConvergence = 0.02f, ConvergenceEpsilon = 0 }, 21);
        foreach (var (arm, stage, depth) in new[] { (Arm.A2, 0, 1), (Arm.A2O, 1, 2), (Arm.A2, 3, 6) })
        {
            var probe = ThoughtProbe.ProbeModel(weights, arm, stage, scorer, examples, threads: 2);
            var r = probe.Report;
            Assert.Equal((stage, depth), (probe.Stage, probe.Depth));
            Assert.Equal((stage, depth), (r["stage"]!.GetValue<int>(), r["iterations"]!.GetValue<int>()));
            var byK = r["ablation"]!["by_k"]!.AsArray();
            Assert.Equal(Enumerable.Range(1, depth), byK.Select(k => k!["k"]!.GetValue<int>()));
            Assert.Equal(probe.CorrectAtOne, byK[0]!["correct"]!.GetValue<int>());
            Assert.Equal(probe.CorrectAtDepth, byK[depth - 1]!["correct"]!.GetValue<int>());
            Assert.Equal(examples.Count, byK[depth - 1]!["identical"]!.GetValue<int>() + byK[depth - 1]!["invalid"]!.GetValue<int>());
            Assert.NotNull(r["ablation"]!["lens_against_cause"]![0]![$"lens_tv_from_{depth}"]);
            Assert.Equal(depth - 1, r["ablation"]!["flip_auc"]!.AsArray().Count);
            Assert.Equal(stage == 3 ? "adaptive, 1 to 6: the halting head and the relative stop" : $"exactly {depth}",
                         r["ablation"]!["shipped"]!["iterations"]!.GetValue<string>());
            Assert.Equal(0.02, r["ablation"]!["shipped"]!["relative_convergence"]!.GetValue<double>());

            var direction = r["direction"]!["by_k"]!.AsArray();
            Assert.Equal(Enumerable.Range(0, depth + 1), direction.Select(k => k!["k"]!.GetValue<int>()));
            Assert.Equal("e", direction[0]!["state"]!.GetValue<string>());
            Assert.Null(direction[0]!["median_r"]);
            Assert.All(direction.Skip(1), row => Assert.NotNull(row!["median_r"]));
            Assert.Equal(probe.Direction.Select(d => d.ParticipationRatio), direction.Select(row => row!["participation_ratio"]?.GetValue<double>()));

            if (stage == 0)
            {
                Assert.False(r["patching"]!["run"]!.GetValue<bool>());
                Assert.Contains("s = 0", r["patching"]!["reason"]!.GetValue<string>());
                Assert.False(r["one_iteration"]!["applies"]!.GetValue<bool>());
                Assert.Equal(ThoughtProbe.NotApplicable, r["one_iteration"]!["reading"]!.GetValue<string>());
                Assert.Equal(probe.CorrectAtDepth, probe.CorrectAtOne);
            }
            else
            {
                // Untrained weights get nothing right: fewer than 20 eligible examples.
                Assert.False(r["patching"]!["run"]!.GetValue<bool>());
                Assert.Equal(0, r["patching"]!["eligible"]!.GetValue<int>());
                var one = r["one_iteration"]!;
                Assert.True(one["applies"]!.GetValue<bool>());
                Assert.Equal(examples.Count, one["differ"]!.GetValue<int>() + one["agree"]!.GetValue<int>());
            }
        }

        // One thread or two give the same report.
        Assert.Equal(ThoughtProbe.ProbeModel(weights, Arm.A2O, 1, scorer, examples, threads: 1).Report.ToJsonString(),
                     ThoughtProbe.ProbeModel(weights, Arm.A2O, 1, scorer, examples, threads: 2).Report.ToJsonString());
        Assert.Throws<ArgumentException>(() => ThoughtProbe.ProbeModel(weights, Arm.A0, 0, scorer, examples, threads: 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ThoughtProbe.ProbeModel(weights, Arm.A2, 4, scorer, examples, threads: 1));
    }

    [Fact]
    public void PatchingAtDepthTwoCarriesHOneIntoTheSecondIteration()
    {
        // Untrained weights get nothing right, so every P example is marked eligible here to run (b)'s mechanics.
        var ps = f.Data.Validation.Where(e => e.Category == Category.P && TrainingPlan.Sequence(Arm.A1, 0, e).Length <= 200).ToList();
        var twin = ps.GroupBy(e => e.Family).First(g => g.Count() >= 2).Take(2).ToList();
        var others = ps.Where(e => e.Family != twin[0].Family).GroupBy(e => e.Family).Take(2).Select(g => g.First());
        var examples = twin.Concat(others).ToList();
        var scorer = new PlanScorer(f.Sources);
        var generator = new Generator(new RecurrentModel(ModelWeights.Synthetic(Tiny, 5)));
        var two = examples.Select(e => ThoughtProbe.Decode(generator, scorer, e, ThoughtProbe.Fixed(Arm.A2, 1, e, 2)))
            .Select(p => p with { Decoded = p.Decoded with { Score = p.Decoded.Score with { Correct = true } } }).ToList();

        var (report, counts, auc) = ThoughtProbe.Patching(generator, scorer, examples, two, threads: 2, minEligible: 2, pairs: 3, arm: Arm.A2, stage: 1);
        Assert.True(report["run"]!.GetValue<bool>());
        Assert.Equal(3, counts!.Pairs);
        Assert.NotNull(auc);
        Assert.NotNull(report["lens_tv_at_2"]);
        Assert.NotNull(report["state_distance_h1"]);
        Assert.Null(report["lens_tv_at_6"]);

        // The patched decode is B's at depth 2 with A's h1 in the second iteration: patching iteration 2 again with the
        // state it would have carried anyway gives B's own decode.
        var own = ThoughtProbe.Decode(generator, scorer, examples[1], ThoughtProbe.Fixed(Arm.A2, 1, examples[1], 2), two[1].States[0], patchStep: 2);
        Assert.Equal(two[1].Result.Fingerprint(), own.Result.Fingerprint());
        var moved = ThoughtProbe.Decode(generator, scorer, examples[1], ThoughtProbe.Fixed(Arm.A2, 1, examples[1], 2), two[2].States[0], patchStep: 2);
        Assert.NotEqual(two[1].States[1], moved.States[1]);
        Assert.Throws<InvalidOperationException>(() =>
            ThoughtProbe.Decode(generator, scorer, examples[1], ThoughtProbe.Fixed(Arm.A2, 1, examples[1], 1), two[2].States[0], patchStep: 2));

        var one = examples.Select(e => ThoughtProbe.Decode(generator, scorer, e, ThoughtProbe.Fixed(Arm.A2, 0, e, 1))).ToList();
        Assert.Throws<ArgumentException>(() => ThoughtProbe.Patching(generator, scorer, examples, one, threads: 1, minEligible: 2, pairs: 3));
    }

    [Fact]
    public void ProbeA2ReadsAPass2SelectionAndProbesTheChosenA2AndA2OAtTheirStages()
    {
        string runs = Path.Combine(Path.GetTempPath(), "doryn-probe-pass2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(runs, "chosen"));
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
            Directory.CreateDirectory(Path.Combine(runs, MatrixCommands.ExamDirectory));
            Write(Path.Combine(runs, MatrixCommands.ExamDirectory, MatrixCommands.ExamReport), "{}");

            var stages = new Dictionary<Arm, int[]> { [Arm.A2] = [0, 1, 2], [Arm.A2O] = [1, 1, 3] };
            JsonObject Selection(string matrix, string manifest, Arm? skip = null)
            {
                var chosen = new JsonArray();
                foreach (var arm in TrainingPlan.Pass2Arms)
                    foreach (var (seed, i) in TrainingPlan.Seeds.Select((sd, ix) => (sd, ix)))
                    {
                        if (arm == skip && i == 2) continue;
                        string name = MatrixCommands.RunName(arm, seed);
                        string file = Path.Combine("chosen", name + ".dwt");
                        // Only A2's and A2-O's files exist: the readout opens no other arm's.
                        string sha = new string('0', 64);
                        if (stages.TryGetValue(arm, out var s))
                        {
                            string path = Path.Combine(runs, file);
                            if (!File.Exists(path)) WeightFileWriter.Write(ModelWeights.Synthetic(Tiny, seed + (ulong)i), path);
                            sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
                        }
                        chosen.Add(new JsonObject
                        {
                            ["arm"] = TrainingPlan.Name(arm), ["seed"] = seed, ["step"] = 10, ["weights"] = "raw", ["halting"] = "on",
                            ["stage"] = stages.TryGetValue(arm, out var st) ? st[i] : 0, ["file"] = file, ["sha256"] = sha,
                        });
                    }
                return new JsonObject { ["matrix"] = matrix, ["data_manifest"] = manifest, ["chosen"] = chosen };
            }
            // A Pass 2 selection is probed on Pass 2's data, pinned by its own manifest.
            string manifest = DataManifest.ShortHash(File.ReadAllText(Path.Combine(DatasetFixture.Directory, Pass2Manifest.Directory, DataManifest.FileName), Encoding.UTF8));
            string selection = Path.Combine(runs, MatrixCommands.SelectionFile);
            string[] probe = ["probe-a2", "--runs", runs, "--dir", DatasetFixture.Directory, "--limit", "2", "--threads", "2"];

            Write(selection, Selection("pass2", "0000000000").ToJsonString());
            var (code, _, err) = Run(probe);
            Assert.Equal(1, code);
            Assert.Contains("chosen on other data", err);
            Write(selection, Selection("pass9", manifest).ToJsonString());
            (code, _, err) = Run(probe);
            Assert.Equal(1, code);
            Assert.Contains("sealed for matrix 'pass9'", err);
            Write(selection, Selection("pass2", manifest, skip: Arm.A2O).ToJsonString());
            (code, _, err) = Run(probe);
            Assert.Equal(1, code);
            Assert.Contains("chooses no A2-O model for seed 2028", err);

            Write(selection, Selection("pass2", manifest).ToJsonString());
            (code, var output, err) = Run(probe);
            Assert.True(code == 0, err);
            Assert.Contains("A2-s2026: stage 0, correct at 1 iteration", output);
            Assert.Contains("A2-O-s2028: stage 3", output);
            var report = JsonNode.Parse(File.ReadAllText(Path.Combine(runs, "probe", "report.json")))!;
            Assert.Equal(("pass2", "validation", 2, "nothing"), (report["matrix"]!.GetValue<string>(), report["split"]!.GetValue<string>(),
                                                                report["examples"]!.GetValue<int>(), report["decides"]!.GetValue<string>()));
            Assert.Equal(6, report["models"]!.AsObject().Count);
            Assert.Equal(new[] { "A2", "A2-O" }, report["arms"]!.AsObject().Select(a => a.Key));

            var a2 = report["arms"]!["A2"]!;
            Assert.Equal(new[] { 0, 1, 2 }, a2["stages"]!.AsArray().Select(s => s!.GetValue<int>()));
            Assert.Equal(ThoughtProbe.NotApplicableOnEverySeed, a2["readings"]!["iteration_ablation"]!.GetValue<string>());
            Assert.Equal(ThoughtProbe.NotApplicableOnEverySeed, a2["readings"]!["direction_spread"]!.GetValue<string>());
            Assert.Equal(ThoughtProbe.NotRunOnEverySeed, a2["readings"]!["patching_transfer"]!.GetValue<string>());
            Assert.Equal(new[] { 3, 3, 2, 1, 1 }, a2["direction_over_seeds"]!.AsArray().Select(r => r!["seeds"]!.GetValue<int>()));
            Assert.False(a2["one_iteration"]![0]!["one_iteration"]!["applies"]!.GetValue<bool>());
            Assert.Equal("not applicable", a2["one_iteration"]![0]!["one_iteration"]!["reading"]!.GetValue<string>());
            Assert.Equal("exactly 4", a2["one_iteration"]![2]!["shipped_iterations"]!.GetValue<string>());

            var a2o = report["arms"]!["A2-O"]!;
            Assert.Contains(a2o["readings"]!["iteration_ablation"]!.GetValue<string>(),
                            new[] { ThoughtProbe.DepthUsed, ThoughtProbe.DepthNotUsed, ThoughtProbe.Unresolved });
            Assert.Contains(a2o["readings"]!["direction_spread"]!.GetValue<string>(),
                            new[] { ThoughtDirection.Widens, ThoughtDirection.Narrows, ThoughtDirection.Mixed });
            Assert.Equal(3, a2o["one_iteration"]![2]!["stage"]!.GetValue<int>());
            Assert.StartsWith("adaptive", a2o["one_iteration"]![2]!["shipped_iterations"]!.GetValue<string>());

            var model = JsonNode.Parse(File.ReadAllText(Path.Combine(runs, "probe", "A2-O-s2027.json")))!;
            Assert.Equal(("A2-O", 1, 2, "on"), (model["arm"]!.GetValue<string>(), model["stage"]!.GetValue<int>(), model["iterations"]!.GetValue<int>(),
                                                model["halting"]!.GetValue<string>()));
            Assert.Equal(report["models"]!["A2-O-s2027"]!.ToJsonString(), model.ToJsonString());
            Assert.False(File.Exists(Path.Combine(runs, "probe", "A0-s2026.json")));

            // A chosen file that isn't the one the selection sealed is refused.
            WeightFileWriter.Write(ModelWeights.Synthetic(Tiny, 99), Path.Combine(runs, "chosen", "A2-O-s2027.dwt"));
            (code, _, err) = Run(probe);
            Assert.Equal(1, code);
            Assert.Contains("not the file the selection sealed", err);
        }
        finally
        {
            Directory.Delete(runs, recursive: true);
        }
    }

    /// <summary>
    /// Tier 4 (PATHWAY §12, 2026-12-21): beside Pass 2's examined runs, <c>--horizon RUN</c> probes a finished horizon
    /// A2-O run's own raw step-3,900 export at stage 3, on the data the selection was sealed on, and nothing else.
    /// </summary>
    [Fact]
    public void ProbeA2ReadsAFinishedHorizonA2ORunBesidePass2sExaminedRuns()
    {
        string root = Path.Combine(Path.GetTempPath(), "doryn-probe-horizon-" + Guid.NewGuid().ToString("N"));
        string runs = Path.Combine(root, "pass2"), run = Path.Combine(root, "A2-O-s2026");
        Directory.CreateDirectory(Path.Combine(runs, MatrixCommands.ExamDirectory));
        Directory.CreateDirectory(run);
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
            string manifest = DataManifest.ShortHash(File.ReadAllText(Path.Combine(DatasetFixture.Directory, Pass2Manifest.Directory, DataManifest.FileName), Encoding.UTF8));
            string[] probe = ["probe-a2", "--runs", runs, "--horizon", run, "--dir", DatasetFixture.Directory, "--limit", "2", "--threads", "2"];
            string selection = Path.Combine(runs, MatrixCommands.SelectionFile);
            void Summary(string arm = "A2-O", bool finished = true, string? data = null) => Write(Path.Combine(run, TrainingRun.SummaryFile),
                $$"""{"arm": "{{arm}}", "seed": 2026, "planned_steps": 3900, "finished": {{(finished ? "true" : "false")}}, "data_manifest": "{{data ?? manifest}}", "schedule": "horizon"}""");
            var options = new TrainerOptions { Arm = Arm.A2O, Seed = 2026, Steps = 3900, Manifest = manifest, Schedule = TrainingSchedule.Horizon };
            void Export(string provenance) => WeightFileWriter.Write(
                TrainableModel.Synthetic(Tiny, 5).ToWeights(WeightDType.Q8_0, provenance, trained: true), Path.Combine(run, "step-03900-raw.dwt"));
            Summary();
            Export(Trainer.ProvenanceOf(options, 3900, averaged: false));

            // Only after Pass 2's exam, and only beside a selection sealed for Pass 2.
            Write(selection, new JsonObject { ["matrix"] = "pass2", ["data_manifest"] = manifest, ["chosen"] = new JsonArray() }.ToJsonString());
            var (code, _, err) = Run(probe);
            Assert.Equal(1, code);
            Assert.Contains("only after the exam has reported", err);
            Write(Path.Combine(runs, MatrixCommands.ExamDirectory, MatrixCommands.ExamReport), "{}");
            Write(selection, new JsonObject { ["data_manifest"] = manifest, ["chosen"] = new JsonArray() }.ToJsonString());
            Assert.Contains("isn't sealed for pass2", Run(probe).Err);
            Write(selection, new JsonObject { ["matrix"] = "pass2", ["data_manifest"] = manifest, ["chosen"] = new JsonArray() }.ToJsonString());

            Summary(finished: false);
            Assert.Contains("not a finished A2-O run of the horizon schedule", Run(probe).Err);
            Summary(arm: "A0");
            Assert.Contains("not a finished A2-O run of the horizon schedule", Run(probe).Err);
            Summary(data: "0000000000000000");
            Assert.Contains("trained on other data", Run(probe).Err);
            Summary();
            Export(Trainer.ProvenanceOf(options with { Steps = 2600, Schedule = TrainingSchedule.Fractional }, 3900, averaged: false));
            (code, _, err) = Run(probe);
            Assert.Equal(1, code);
            Assert.Contains("not the run's", err);

            Export(Trainer.ProvenanceOf(options, 3900, averaged: false));
            // Its output never goes inside Pass 2's runs: neither their probe directory nor the runs directory itself.
            foreach (string inside in new[] { Path.Combine(runs, "probe"), runs + Path.DirectorySeparatorChar })
            {
                (code, _, err) = Run([.. probe, "--out", inside]);
                Assert.Equal(1, code);
                Assert.Contains("inside Pass 2's runs", err);
            }
            Assert.False(Directory.Exists(Path.Combine(runs, "probe")));
            (code, var output, err) = Run(probe);
            Assert.True(code == 0, err);
            Assert.Contains("A2-O-s2026 (horizon): stage 3", output);
            var report = JsonNode.Parse(File.ReadAllText(Path.Combine(run, "probe", "report.json")))!;
            Assert.Equal(("horizon", "validation", 2), (report["schedule"]!.GetValue<string>(), report["split"]!.GetValue<string>(), report["examples"]!.GetValue<int>()));
            var a2o = report["arms"]!["A2-O"]!;
            Assert.Equal([3], a2o["stages"]!.AsArray().Select(s => s!.GetValue<int>()));
            Assert.Contains(a2o["readings"]!["iteration_ablation"]!.GetValue<string>(),
                            new[] { ThoughtProbe.DepthUsed, ThoughtProbe.DepthNotUsed, ThoughtProbe.Unresolved });
            Assert.StartsWith("adaptive", a2o["one_iteration"]![0]!["shipped_iterations"]!.GetValue<string>());
            var model = JsonNode.Parse(File.ReadAllText(Path.Combine(run, "probe", "A2-O-s2026.json")))!;
            Assert.Equal((3900L, 3, 6), (model["step"]!.GetValue<long>(), model["stage"]!.GetValue<int>(), model["iterations"]!.GetValue<int>()));
            Assert.Equal(report["models"]!["A2-O-s2026"]!.ToJsonString(), model.ToJsonString());
            Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(run, "step-03900-raw.dwt")))).ToLowerInvariant(),
                         model["sha256"]!.GetValue<string>());
            Assert.False(Directory.Exists(Path.Combine(runs, "probe")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
