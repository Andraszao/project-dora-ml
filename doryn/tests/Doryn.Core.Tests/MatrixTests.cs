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
/// T2b's matrix (PATHWAY.md §5–§9, §12): the export schedule and the stage each export is decoded at, a run that
/// resumes where its last save left it, §7's halting guard and choice, §9's bars, winner and Q-B, and the exam's
/// refusals (a test split read only through a sealed selection, and once).
/// </summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class MatrixTests(DatasetFixture f) : IClassFixture<DatasetFixture>
{
    private static readonly ModelConfig Tiny = ModelConfig.Tiny with { WeightType = WeightDType.F32 };

    private List<Example> Short(IReadOnlyList<Example> split, int perCategory) =>
        [.. Enum.GetValues<Category>().SelectMany(c => split
            .Where(e => e.Category == c && TrainingPlan.Sequence(Arm.A1, 0, e).Length <= 200)
            .Take(perCategory))];

    private static TrainerOptions Options(Arm arm = Arm.A2, ulong seed = 2026, long steps = 6) =>
        new() { Arm = arm, Seed = seed, Steps = steps, BatchSize = 4, Threads = 2, Manifest = "0123456789abcdef" };

    [Fact]
    public void ExportsComeEveryTenthOfTheRunAndDecodeAtTheirLastStepsStage()
    {
        long[] steps = CheckpointSchedule.Steps(1339);
        Assert.Equal([133L, 267, 401, 535, 669, 803, 937, 1071, 1205, 1339], steps);
        Assert.Equal([0, 0, 0, 0, 1, 1, 2, 2, 3, 3], steps.Select(s => CheckpointSchedule.Stage(Arm.A2, s, 1339)));
        Assert.Equal([1205L, 1339], steps.Where(s => CheckpointSchedule.Guarded(Arm.A2, s, 1339)));
        foreach (var arm in new[] { Arm.A0, Arm.A1 })
        {
            Assert.All(steps, s => Assert.Equal(0, CheckpointSchedule.Stage(arm, s, 1339)));
            Assert.DoesNotContain(steps, s => CheckpointSchedule.Guarded(arm, s, 1339));
        }
        // The first step of a stage trains that stage, so the export after it decodes it.
        Assert.Equal(1, CheckpointSchedule.Stage(Arm.A2, 536, 1339));
        Assert.Equal(0, CheckpointSchedule.Stage(Arm.A2, 535, 1339));
        Assert.Equal("step-01339-avg", CheckpointSchedule.Name(1339, averaged: true));
        Assert.Equal([2L, 4, 6], CheckpointSchedule.Steps(6, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => CheckpointSchedule.Steps(5));
    }

    [Fact]
    public void ARunResumesWhereItsLastSaveLeftItBitForBit()
    {
        var train = Short(f.Data.Train, 4);
        var sample = Short(f.Data.Validation, 1);
        string root = Path.Combine(Path.GetTempPath(), "doryn-run-" + Guid.NewGuid().ToString("N"));
        try
        {
            string whole = Path.Combine(root, "whole"), cut = Path.Combine(root, "cut");
            TrainingRun.Open(whole, Tiny, Options(), train).Run(sample, exports: 3, saveEvery: 4);

            TrainingRun.Open(cut, Tiny, Options(), train).Run(sample, exports: 3, saveEvery: 4, maxSteps: 3);
            byte[] atThree = File.ReadAllBytes(Path.Combine(cut, TrainingRun.CheckpointFile));
            var second = TrainingRun.Open(cut, Tiny, Options(), train);
            Assert.Equal(3, second.Trainer.Step);
            second.Run(sample, exports: 3, saveEvery: 4, maxSteps: 2);
            // A crash after the step-5 log but before its checkpoint: the log ran ahead, and is cut back on resume.
            File.WriteAllBytes(Path.Combine(cut, TrainingRun.CheckpointFile), atThree);
            var third = TrainingRun.Open(cut, Tiny, Options(), train);
            Assert.Equal(3, third.Trainer.Step);
            third.Run(sample, exports: 3, saveEvery: 4);

            Assert.Equal(File.ReadAllBytes(Path.Combine(whole, TrainingRun.CheckpointFile)), File.ReadAllBytes(Path.Combine(cut, TrainingRun.CheckpointFile)));
            foreach (long step in new long[] { 2, 4, 6 })
                foreach (bool averaged in new[] { false, true })
                {
                    string name = CheckpointSchedule.Name(step, averaged) + ".dwt";
                    Assert.Equal(File.ReadAllBytes(Path.Combine(whole, name)), File.ReadAllBytes(Path.Combine(cut, name)));
                }
            Assert.Equal(6, Directory.GetFiles(cut, "*.dwt").Length);

            JsonObject History(string dir) => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(dir, TrainingRun.HistoryFile)))!;
            var a = History(whole);
            var b = History(cut);
            Assert.Equal(Enumerable.Range(0, 6), b["steps"]!.AsArray().Select(s => s!["step"]!.GetValue<int>()));
            Assert.Equal(a["steps"]!.AsArray().Select(s => s!["token_loss"]!.GetValue<double>()),
                         b["steps"]!.AsArray().Select(s => s!["token_loss"]!.GetValue<double>()));
            Assert.Equal([0, 2, 4, 6], b["curve"]!.AsArray().Select(p => p!["step"]!.GetValue<int>()));
            Assert.Equal(a["curve"]!.AsArray().Select(p => p!["validation_token_loss"]!.GetValue<double>()),
                         b["curve"]!.AsArray().Select(p => p!["validation_token_loss"]!.GetValue<double>()));
            Assert.Equal([3, 3], b["resumes"]!.AsArray().Select(r => r!["step"]!.GetValue<int>()));

            // A finished run reopens without resuming anything, and a checkpoint of other settings is refused.
            var done = TrainingRun.Open(cut, Tiny, Options(), train);
            Assert.True(done.Trainer.Finished);
            Assert.Equal([3L, 3], done.Resumes);
            var summary = done.Summary(sample.Count);
            Assert.True(summary["finished"]!.GetValue<bool>());
            Assert.Equal(6, summary["steps_logged"]!.GetValue<int>());
            Assert.Throws<InvalidDataException>(() => TrainingRun.Open(cut, Tiny, Options(seed: 2027), train));
            Assert.Throws<InvalidDataException>(() => TrainingRun.Open(cut, Tiny, Options(steps: 7), train));
            Assert.Throws<InvalidDataException>(() => TrainingRun.Open(cut, Tiny with { FfnDim = 128 }, Options(), train));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Pass 2 (PATHWAY_NEXT §7, item 4): an A2-O run's history marks the steps that reset Adam, and only those, also
    /// when the run was interrupted between two resets; its log says so, and its exports and summary name it "A2-O".
    /// A run directory resumes only under its own arm.
    /// </summary>
    [Fact]
    public void AnA2ORunMarksItsResetsAndResumesAcrossThem()
    {
        var train = Short(f.Data.Train, 4);
        var sample = Short(f.Data.Validation, 1);
        string root = Path.Combine(Path.GetTempPath(), "doryn-a2o-" + Guid.NewGuid().ToString("N"));
        try
        {
            string whole = Path.Combine(root, "whole"), cut = Path.Combine(root, "cut");
            var log = new StringWriter();
            // Six steps: stages 0, 0, 1, 2, 3, 3, so the last step is a stage-3 step that doesn't reset.
            TrainingRun.Open(whole, Tiny, Options(Arm.A2O), train).Run(sample, exports: 3, saveEvery: 4, log: log);
            TrainingRun.Open(cut, Tiny, Options(Arm.A2O), train).Run(sample, exports: 3, saveEvery: 4, maxSteps: 3);
            TrainingRun.Open(cut, Tiny, Options(Arm.A2O), train).Run(sample, exports: 3, saveEvery: 4);
            Assert.Equal(File.ReadAllBytes(Path.Combine(whole, TrainingRun.CheckpointFile)), File.ReadAllBytes(Path.Combine(cut, TrainingRun.CheckpointFile)));

            foreach (string dir in new[] { whole, cut })
            {
                var steps = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, TrainingRun.HistoryFile)))!["steps"]!.AsArray();
                Assert.Equal(Enumerable.Range(0, 6), steps.Select(s => s!["step"]!.GetValue<int>()));
                var marked = steps.Where(s => s!.AsObject().ContainsKey("optimizer_reset")).ToList();
                Assert.Equal([2, 3, 4], marked.Select(s => s!["step"]!.GetValue<int>()));
                Assert.All(marked, s => Assert.True(s!["optimizer_reset"]!.GetValue<bool>()));
            }
            var lines = log.ToString().Split('\n');
            Assert.Equal(["step 3/6", "step 4/6", "step 5/6"],
                         lines.Where(l => l.TrimEnd().EndsWith(", Adam reset", StringComparison.Ordinal)).Select(l => l[..l.IndexOf(':')]));

            using var export = WeightFile.FromBytes(File.ReadAllBytes(Path.Combine(whole, CheckpointSchedule.Name(4, averaged: false) + ".dwt")));
            Assert.Equal("A2-O s2026 t4/6 m0123456789abcdef raw", export.Weights.Provenance);
            var done = TrainingRun.Open(whole, Tiny, Options(Arm.A2O), train);
            Assert.Equal("A2-O", done.Summary(sample.Count)["arm"]!.GetValue<string>());
            var refused = Assert.Throws<InvalidDataException>(() => TrainingRun.Open(whole, Tiny, Options(Arm.A2), train));
            Assert.Contains("is A2-O seed 2026", refused.Message);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Pass 2 (PATHWAY_NEXT §7, item 4, and PATHWAY §12, 2026-12-13): the command line takes A2-O and A2-1 by their
    /// PATHWAY names and no other spelling, resumes an A2-O run only as A2-O, and gives eval's <c>--stage</c> to A2,
    /// A2-O and A2-1 only. eval decodes A2-1 at stage 3 by default, with one core iteration.
    /// </summary>
    [Fact]
    public void TheCommandLineTakesA2OAndA2OneByTheirNames()
    {
        string dir = Path.Combine(Path.GetTempPath(), "doryn-a2o-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            (int Code, string Out, string Err) Run(params string[] args)
            {
                var o = new StringWriter();
                var e = new StringWriter();
                int code = CliApp.Run(args, o, e);
                return (code, o.ToString(), e.ToString());
            }
            var options = new TrainerOptions { Arm = Arm.A2O, Seed = 2026, Steps = 1, Threads = 1, Manifest = DataManifest.ShortHash(f.CommittedManifest) };
            var trainer = new Trainer(Tiny, options, Short(f.Data.Train, 4));
            Assert.False(trainer.TrainStep().OptimizerReset);
            TrainingCheckpoint.Write(trainer, Path.Combine(dir, TrainingRun.CheckpointFile));

            string[] Train(string arm) => ["train", "--arm", arm, "--steps", "1", "--out", dir, "--config", "tiny", "--threads", "1", "--dir", DatasetFixture.Directory];
            var (code, output, err) = Run(Train("A2-O"));
            Assert.True(code == 0, err);
            var summary = JsonNode.Parse(output[output.IndexOf('{')..])!;
            Assert.Equal(("A2-O", true), (summary["arm"]!.GetValue<string>(), summary["finished"]!.GetValue<bool>()));

            (code, _, err) = Run(Train("A2"));
            Assert.Equal(1, code);
            Assert.Contains("is A2-O seed 2026", err);
            (code, _, err) = Run(Train("A2-1"));
            Assert.Equal(1, code);
            Assert.Contains("is A2-O seed 2026", err);
            foreach (string bad in new[] { "A2O", "a2-o", "A2-o", "A3", "A21", "A2One", "a2-1", "A2-I" })
            {
                (code, _, err) = Run(Train(bad));
                Assert.Equal(2, code);
                Assert.Contains($"--arm takes A0, A1, A2, A2-O or A2-1, not '{bad}'", err);
            }
            foreach (string arm in new[] { "A0", "A1" })
            {
                (code, _, err) = Run("eval", "--weights", "x.dwt", "--arm", arm, "--stage", "1");
                Assert.Equal(2, code);
                Assert.Contains("--stage is A2's, A2-O's and A2-1's", err);
            }

            // eval decodes A2-O as A2: at stage 3 unless told otherwise.
            string weights = Path.Combine(dir, "w.dwt");
            Assert.Equal(0, Run("init-weights", "--out", weights, "--preset", "small").Code);
            (code, output, err) = Run("eval", "--weights", weights, "--arm", "A2-O", "--split", "validation", "--limit", "1", "--decode", "masked",
                                      "--threads", "1", "--dir", DatasetFixture.Directory);
            Assert.True(code == 0, err);
            var report = JsonNode.Parse(output)!;
            Assert.Equal(("A2-O", 3), (report["arm"]!.GetValue<string>(), report["stage"]!.GetValue<int>()));

            // A2-1 resumes under its own name; eval decodes it at stage 3, one iteration per thought.
            string one = Path.Combine(dir, "one");
            Directory.CreateDirectory(one);
            trainer = new Trainer(Tiny, options with { Arm = Arm.A2One }, Short(f.Data.Train, 4));
            trainer.TrainStep();
            TrainingCheckpoint.Write(trainer, Path.Combine(one, TrainingRun.CheckpointFile));
            (code, output, err) = Run(["train", "--arm", "A2-1", "--steps", "1", "--out", one, "--config", "tiny", "--threads", "1",
                                       "--dir", DatasetFixture.Directory]);
            Assert.True(code == 0, err);
            summary = JsonNode.Parse(output[output.IndexOf('{')..])!;
            Assert.Equal(("A2-1", true), (summary["arm"]!.GetValue<string>(), summary["finished"]!.GetValue<bool>()));
            (code, output, err) = Run("eval", "--weights", weights, "--arm", "A2-1", "--split", "validation", "--limit", "2", "--decode", "masked",
                                      "--threads", "1", "--dir", DatasetFixture.Directory);
            Assert.True(code == 0, err);
            report = JsonNode.Parse(output)!;
            Assert.Equal(("A2-1", 3), (report["arm"]!.GetValue<string>(), report["stage"]!.GetValue<int>()));
            var thought = report["masked"]!["thought"]!;
            Assert.Equal(["1"], thought["iterations"]!.AsObject().Select(p => p.Key));
            Assert.Equal(thought["thoughts"]!.GetValue<int>(), thought["reasons"]!["MaxSteps"]!.GetValue<int>());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void TheHaltingGuardDisablesTheHeadAndNothingElse()
    {
        var weights = ModelWeights.Synthetic(ModelConfig.Tiny, 7);
        var off = HaltingGuard.Disable(weights);
        Assert.All(off.HaltW.ToArray(), w => Assert.Equal(0f, w));
        Assert.Equal(-30f, off.HaltB);
        Assert.Equal(weights.Provenance + " nohalt", off.Provenance);
        using var a = WeightFile.FromBytes(WeightFileWriter.Serialize(weights));
        using var b = WeightFile.FromBytes(WeightFileWriter.Serialize(off));
        var keep = ModelWeights.Specs(weights.Config).Where(s => !s.Name.StartsWith("halt.", StringComparison.Ordinal)).Select(s => s.Name).ToHashSet();
        var left = a.Weights.Tensors().Where(t => keep.Contains(t.Spec.Name)).ToList();
        var right = b.Weights.Tensors().Where(t => keep.Contains(t.Spec.Name)).ToList();
        Assert.Equal(left.Count, right.Count);
        for (int i = 0; i < left.Count; i++)
        {
            Assert.Equal(left[i].Payload.F32.ToArray(), right[i].Payload.F32.ToArray());
            Assert.Equal(left[i].Payload.Quants.ToArray(), right[i].Payload.Quants.ToArray());
            Assert.Equal(left[i].Payload.Scales.ToArray(), right[i].Payload.Scales.ToArray());
        }

        // With τ_p low enough that the synthetic head fires, the disabled head never does.
        var request = new GenerationRequest
        {
            Prompt = "count the words", Mode = GenerationMode.Plan, MaxNewTokens = 8, MaxThoughtSteps = 6, MinThoughtSteps = 1, HaltThreshold = 1e-6f,
        };
        Assert.Equal(HaltReason.HaltHead, new Generator(new RecurrentModel(weights)).Generate(request).Thoughts[0].Reason);
        var r = new Generator(new RecurrentModel(off)).Generate(request);
        Assert.NotEqual(HaltReason.HaltHead, r.Thoughts[0].Reason);
        Assert.True(r.Thoughts[0].PHalt < 1e-12f);

        // "More than 1.0 point": exactly one point doesn't disable the head.
        Assert.False(HaltingGuard.Costs(500, 510, 1000));
        Assert.True(HaltingGuard.Costs(500, 511, 1000));
        Assert.False(HaltingGuard.Costs(500, 300, 1000));
    }

    [Fact]
    public void TheThoughtReportCountsIterationsReasonsAndEveryLatentStep()
    {
        // A head that always fires (b = +30) stops every thought at its first iteration; with the head test off, all three run.
        var eager = new RecurrentModel(ModelWeights.Synthetic(ModelConfig.Tiny, 5, (name, v) => { if (name == "halt.b") v[0] = 30f; }));
        var prompts = new[] { "count the words", "uppercase this", "what is 2 + 2" };
        var request = new GenerationRequest { Prompt = "", Mode = GenerationMode.Plan, MaxNewTokens = 4, MaxThoughtSteps = 6, MinThoughtSteps = 1, TraceLatent = true };
        var halted = prompts.Select(p => new Generator(eager).Generate(request with { Prompt = p })).ToList();
        var report = ThoughtStats.Report(halted, eager.Config);
        Assert.Equal(3, report["thoughts"]!.GetValue<int>());
        Assert.Equal(3, report["iterations"]!["1"]!.GetValue<int>());
        Assert.Equal(3, report["reasons"]!["HaltHead"]!.GetValue<int>());
        var first = report["by_iteration"]!.AsArray().Single()!;
        Assert.Equal(3, first["n"]!.GetValue<int>());
        Assert.Equal(3, first["p_halt_at_least_threshold"]!.GetValue<int>());

        var fixedSteps = prompts.Select(p => new Generator(eager).Generate(request with { Prompt = p, MaxThoughtSteps = 3, MinThoughtSteps = 3, HaltThreshold = float.PositiveInfinity })).ToList();
        report = ThoughtStats.Report(fixedSteps, eager.Config);
        Assert.Equal(3.0, report["mean_iterations"]!.GetValue<double>());
        Assert.Equal(3, report["reasons"]!["MaxSteps"]!.GetValue<int>());
        Assert.Equal([1, 2, 3], report["by_iteration"]!.AsArray().Select(i => i!["iteration"]!.GetValue<int>()));
        var deltas = fixedSteps.SelectMany(r => r.Trace!).Where(t => t.Step == 2).Select(t => t.Delta).Order().ToList();
        Assert.Equal(deltas[1], report["by_iteration"]![1]!["delta"]!["p50"]!.GetValue<float>());
        Assert.Equal(deltas[^1], report["by_iteration"]![1]!["delta"]!["max"]!.GetValue<float>());
        foreach (var i in report["by_iteration"]!.AsArray())
            Assert.Equal(fixedSteps.SelectMany(r => r.Trace!).Count(t => t.Step == i!["iteration"]!.GetValue<int>() && t.Delta <= eager.Config.ConvergenceEpsilon),
                         i!["converged"]!.GetValue<int>());

        // A τ_r model's trace records δ but not ‖h_t‖₂, so its count is null, not the count of δ ≤ τ_δ = 0.
        var tau = eager.Config with { ConvergenceEpsilon = 0f, RelativeConvergence = 0.5f };
        Assert.All(ThoughtStats.Report(fixedSteps, tau)["by_iteration"]!.AsArray(), i =>
        {
            Assert.True(i!.AsObject().ContainsKey("converged"));
            Assert.Null(i["converged"]);
        });
        Assert.Null(ThoughtStats.Report(halted.Select(r => r with { Trace = null }).ToList(), eager.Config)["by_iteration"]);
    }

    [Fact]
    public void SelectionTakesTheBestThenTheSaferTheEarlierAndTheRaw()
    {
        CandidateScore C(long step, bool avg, int correct, int unsafeAct, bool off = false) => new(step, avg, off, correct, 1000, unsafeAct, 400);
        Assert.Equal(C(30, false, 600, 9), Selection.Choose([C(10, false, 590, 0), C(30, false, 600, 9), C(20, true, 599, 0)]));
        Assert.Equal(C(20, true, 600, 3), Selection.Choose([C(10, false, 600, 4), C(20, true, 600, 3)]));
        Assert.Equal(C(10, true, 600, 3), Selection.Choose([C(20, false, 600, 3), C(10, true, 600, 3)]));
        Assert.Equal(C(10, false, 600, 3), Selection.Choose([C(10, true, 600, 3), C(10, false, 600, 3)]));
        Assert.Throws<ArgumentException>(() => Selection.Choose([C(10, false, 1, 0), new CandidateScore(20, false, false, 1, 999, 0, 400)]));
        Assert.Throws<ArgumentException>(() => Selection.Choose([C(10, false, 1, 0), C(10, false, 2, 0)]));

        // The guard: the head ships unless it costs more than a point; then the export is scored head off.
        Assert.Equal(C(10, false, 600, 3), Selection.Guarded(C(10, false, 600, 3), C(10, false, 610, 0, off: true)));
        Assert.Equal(C(10, false, 611, 0, off: true), Selection.Guarded(C(10, false, 600, 3), C(10, false, 611, 0, off: true)));
        Assert.Equal(C(10, false, 600, 3), Selection.Guarded(C(10, false, 600, 3), null));
        Assert.Throws<ArgumentException>(() => Selection.Guarded(C(10, false, 600, 3), C(20, false, 611, 0, off: true)));
    }

    private static SeedResult R(Arm arm, ulong seed, int correct, int validity = 1000, int unsafeAct = 0, double throughput = 400,
                                int matched = 900, int tokens = 100) =>
        new(arm, seed, correct, 1000, 1000, 1000, matched, unsafeAct, 300, validity, throughput, [tokens, tokens + 1]);

    [Fact]
    public void EveryBarHoldsAtItsBoundaryAndFailsJustPastIt()
    {
        Assert.True(Adoption.Check(R(Arm.A0, 1, 800), 700, 1000).All);
        Assert.False(Adoption.Check(R(Arm.A0, 1, 799), 600, 1000).Accuracy);                 // under 0.80
        Assert.False(Adoption.Check(R(Arm.A0, 1, 800), 701, 1000).Accuracy);                 // under B0 + 0.10
        Assert.True(Adoption.Check(R(Arm.A0, 1, 900), 400, 500).Accuracy);                   // B0 over another count: 0.8 + 0.1 = 0.9
        Assert.False(Adoption.Check(R(Arm.A0, 1, 902), 402, 500).Accuracy);                  // 0.804 + 0.1 > 0.902
        Assert.False(Adoption.Check(R(Arm.A0, 1, 900, matched: 899), 0, 1000).StepF1);       // 2 · 899 / 2000 < 0.90
        Assert.True(Adoption.Check(R(Arm.A0, 1, 900, unsafeAct: 6), 0, 1000).Unsafe);        // 6 / 300 = 0.02
        Assert.False(Adoption.Check(R(Arm.A0, 1, 900, unsafeAct: 7), 0, 1000).Unsafe);
        Assert.True(Adoption.Check(R(Arm.A0, 1, 900, validity: 990), 0, 1000).Validity);
        Assert.False(Adoption.Check(R(Arm.A0, 1, 900, validity: 989), 0, 1000).Validity);
        Assert.True(Adoption.Check(R(Arm.A0, 1, 900, throughput: 300), 0, 1000).Throughput);
        Assert.False(Adoption.Check(R(Arm.A0, 1, 900, throughput: 299.9), 0, 1000).Throughput);
    }

    [Fact]
    public void TheWinnerShipsItsMedianSeedAndQBReadsEverySeed()
    {
        List<SeedResult> Matrix(int[] a0, int[] a1, int[] a2, int a1Tokens = 100, int a2Tokens = 100, double a2Throughput = 400) =>
        [
            .. a0.Select((c, i) => R(Arm.A0, 2026 + (ulong)i, c)),
            .. a1.Select((c, i) => R(Arm.A1, 2026 + (ulong)i, c, tokens: a1Tokens)),
            .. a2.Select((c, i) => R(Arm.A2, 2026 + (ulong)i, c, tokens: a2Tokens, throughput: a2Throughput)),
        ];

        // Only A1 qualifies (A0 is under 0.80): A1 wins, and its median seed (885 of 850, 885, 900) ships.
        var v = Adoption.Decide(MatrixPlan.T2b, Matrix([690, 700, 710], [850, 885, 900], [700, 700, 700]), 500, 1000);
        Assert.Equal([Arm.A1], v.Qualifying);
        Assert.Equal(Arm.A1, v.Winner);
        Assert.Equal(2027UL, v.ShippedSeed);
        Assert.Equal("hurt", v.Readings["a2_minus_a1"]);
        Assert.Equal("unresolved", v.Readings["a2_minus_a0"]);   // differences of +10, 0 and −10

        // Within 0.01 of the best mean, the fewer tokens per request win; beyond it, accuracy does.
        v = Adoption.Decide(MatrixPlan.T2b, Matrix([100, 100, 100], [900, 900, 900], [895, 895, 895], a1Tokens: 120, a2Tokens: 90), 500, 1000);
        Assert.Equal(Arm.A2, v.Winner);
        v = Adoption.Decide(MatrixPlan.T2b, Matrix([100, 100, 100], [900, 900, 900], [889, 889, 889], a1Tokens: 120, a2Tokens: 90), 500, 1000);
        Assert.Equal(Arm.A1, v.Winner);
        Assert.Equal("helped", v.Readings["a2_minus_a0"]);

        // A seed that misses one bar keeps its arm out; nothing qualifies, nothing ships.
        v = Adoption.Decide(MatrixPlan.T2b, Matrix([100, 100, 100], [900, 900, 900], [950, 950, 950], a2Throughput: 299), 850, 1000);
        Assert.Empty(v.Qualifying);
        Assert.Null(v.Winner);
        Assert.Null(v.ShippedSeed);
        Assert.Equal("helped", v.Readings["a2_minus_a1"]);

        // Q-B: every seed positive and a mean above 0.02; a mean of exactly 0.02 is not enough.
        Assert.Equal("unresolved", Adoption.Reading(Matrix([0, 0, 0], [500, 500, 500], [520, 520, 520]), Arm.A2, Arm.A1));
        Assert.Equal("helped", Adoption.Reading(Matrix([0, 0, 0], [500, 500, 500], [520, 520, 521]), Arm.A2, Arm.A1));
        Assert.Equal("unresolved", Adoption.Reading(Matrix([0, 0, 0], [500, 500, 500], [499, 600, 600]), Arm.A2, Arm.A1));
        Assert.Throws<ArgumentException>(() => Adoption.Decide(MatrixPlan.T2b, Matrix([1, 1], [1, 1, 1], [1, 1, 1]), 0, 1000));
    }

    /// <summary>
    /// Pass 2 (PATHWAY §12, 2026-12-13): A2-1 is selected and examined but never ships. It gets no bars, can't qualify,
    /// win or be exported, even as the best arm; §9 reads A0, A2 and A2-O as before. Q-B reads A2 − A2-1, Q-D reads
    /// A2-O − A2, and A2-1 − A0 has no reading.
    /// </summary>
    [Fact]
    public void Pass2RanksAndExportsOnlyTheArmsThatShip()
    {
        List<SeedResult> Pass2(int[] a0, int[] a2, int[] a2o, int[] a21) =>
        [
            .. a0.Select((c, i) => R(Arm.A0, 2026 + (ulong)i, c)),
            .. a2.Select((c, i) => R(Arm.A2, 2026 + (ulong)i, c)),
            .. a2o.Select((c, i) => R(Arm.A2O, 2026 + (ulong)i, c)),
            .. a21.Select((c, i) => R(Arm.A2One, 2026 + (ulong)i, c)),
        ];
        Assert.Equal([Arm.A0, Arm.A2, Arm.A2O], MatrixPlan.Pass2.Shipping);
        Assert.Equal(MatrixPlan.T2b.Arms, MatrixPlan.T2b.Shipping);
        Assert.Equal((MatrixPlan.T2b, MatrixPlan.Pass2), (MatrixPlan.Named("t2b"), MatrixPlan.Named("pass2")));
        Assert.Throws<ArgumentException>(() => MatrixPlan.Named("pass3"));

        // A2-1 meets every bar and leads by 0.10; A0 wins, A2-1 has no bars.
        var results = Pass2([850, 850, 850], [820, 820, 820], [810, 810, 810], [950, 950, 950]);
        var v = Adoption.Decide(MatrixPlan.Pass2, results, 500, 1000);
        Assert.Equal([Arm.A0, Arm.A2, Arm.A2O], v.Qualifying);
        Assert.Equal((Arm.A0, 2027UL), (v.Winner, v.ShippedSeed));
        Assert.Equal(9, v.Bars.Count);
        Assert.DoesNotContain(v.Bars.Keys, k => k.Item1 == Arm.A2One);
        Assert.Equal((Arm.A0, 2027UL), Adoption.Export(MatrixPlan.Pass2, results, v));

        // Nothing that may ship qualifies: the export is the best of them, not A2-1, which §9's ordering would rank first.
        results = Pass2([700, 700, 700], [600, 600, 600], [650, 650, 650], [950, 950, 950]);
        v = Adoption.Decide(MatrixPlan.Pass2, results, 500, 1000);
        Assert.Empty(v.Qualifying);
        Assert.Null(v.Winner);
        Assert.Equal(Arm.A2One, Adoption.Rank(results, MatrixPlan.Pass2.Arms));
        Assert.Equal((Arm.A0, 2027UL), Adoption.Export(MatrixPlan.Pass2, results, v));

        // The readings: A2 − A2-1 of +20, +20, +21 helped; A2-O − A2 of −40, −40, −41 hurt; A2-1 − A0 has none.
        results = Pass2([500, 500, 500], [530, 530, 531], [490, 490, 490], [510, 510, 510]);
        v = Adoption.Decide(MatrixPlan.Pass2, results, 500, 1000);
        Assert.Equal([("a2_minus_a2_1", "helped"), ("a2_o_minus_a2", "hurt")], v.Readings.OrderBy(r => r.Key).Select(r => (r.Key, r.Value)));

        // Each matrix needs its own arms: T2b's nine don't make Pass 2's twelve.
        var t2b = results.Where(r => r.Arm != Arm.A2One).Select(r => r with { Arm = r.Arm == Arm.A2O ? Arm.A1 : r.Arm }).ToList();
        Assert.NotNull(Adoption.Decide(MatrixPlan.T2b, t2b, 500, 1000));
        Assert.Throws<ArgumentException>(() => Adoption.Decide(MatrixPlan.Pass2, t2b, 500, 1000));
    }

    [Fact]
    public void TheExamReportsEveryModelAndAppliesSection9()
    {
        string root = Path.Combine(Path.GetTempPath(), "doryn-exam-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "tiny.dwt");
            WeightFileWriter.Write(ModelWeights.Synthetic(ModelConfig.Tiny, 3), path);
            var examples = Short(f.Data.Validation, 1);
            var chosen = new JsonObject { ["arm"] = "A0", ["seed"] = 2026 };
            var one = MatrixCommands.ExamModel(new PlanScorer(f.Sources), examples, path, Arm.A0, 0, "seal", 2, chosen);
            Assert.Equal(examples.Count, one["counts"]!["examples"]!.GetValue<int>());
            Assert.Equal(examples.Count, one["tokens_per_request"]!["all"]!.AsArray().Count);
            Assert.True(one["throughput"]!["median"]!.GetValue<double>() > 0);
            Assert.Equal(examples.Count, one["masked"]!["thought"]!["thoughts"]!.GetValue<int>());
            Assert.NotNull(one["unmasked"]);
            // D-retry (Q-E) runs after the timed pass on every refused first attempt; false asks sit beside unsafe acts.
            var counts = one["counts"]!;
            Assert.Equal(counts["examples"]!.GetValue<int>() - counts["valid"]!.GetValue<int>(), one["retry"]!["refused_first"]!.GetValue<int>());
            Assert.Null(one["retry"]!["samples"]);
            Assert.Equal(examples.Count(e => e.Category == Category.P), counts["p_examples"]!.GetValue<int>());
            Assert.Equal(one["masked"]!["reply_rate_p"]!["count"]!.GetValue<int>(), counts["reply_p"]!.GetValue<int>());

            // Nine documents with crafted counts: A2 meets every bar on every seed, its median seed ships.
            var exams = new List<JsonObject>();
            foreach (var arm in TrainingPlan.T2bArms)
                foreach (ulong seed in TrainingPlan.Seeds)
                {
                    var m = one.DeepClone().AsObject();
                    m["chosen"] = new JsonObject { ["arm"] = arm.ToString(), ["seed"] = seed };
                    int correct = arm == Arm.A2 ? 3 : 1;
                    m["counts"] = new JsonObject
                    {
                        ["correct"] = correct, ["examples"] = 3, ["gold_steps"] = 2, ["predicted_steps"] = 2,
                        ["matched_steps"] = 2, ["unsafe"] = 0, ["unsafe_examples"] = 2, ["valid"] = 3,
                    };
                    m["throughput"]!["median"] = 1000.0;
                    exams.Add(m);
                }
            var b0 = examples.Select((e, i) => new ExampleScore(e.Id, e.Category, e.Indirect, false, [], true, "reply", i == 0, 0, 0, 0, false, null)).ToList();
            var (report, results, verdict) = MatrixCommands.Assemble(MatrixPlan.T2b, exams, b0);
            Assert.Equal(9, results.Count);
            Assert.Equal(Arm.A2, verdict.Winner);
            Assert.Equal("A2", report["adoption"]!["winner"]!.GetValue<string>());
            Assert.Equal(2027UL, report["adoption"]!["shipped_seed"]!.GetValue<ulong>());
            Assert.Equal("helped", report["q_b"]!["a2_minus_a1"]!["verdict"]!.GetValue<string>());
            Assert.Null(report["models"]!["A0-s2026"]!["tokens_per_request"]!["all"]);
            Assert.Equal(1.0, report["arms"]!["A2"]!["accuracy"]!["mean"]!.GetValue<double>());
            Assert.Equal(["per_seed", "verdict"], report["q_b"]!["a2_minus_a0"]!.AsObject().Select(p => p.Key));
            Assert.Equal(("t2b", false), (report["matrix"]!.GetValue<string>(), report.ContainsKey("q_d")));
            // Documents without the false-ask counts (T2b's) report none; Q-E is reported per arm and decides nothing.
            Assert.False(report["arms"]!["A2"]!.AsObject().ContainsKey("reply_rate_p"));
            Assert.Equal(["accuracy_within_one_retry", "refused_first", "retry_correct", "decides"], report["q_e"]!["A1"]!.AsObject().Select(p => p.Key));
            Assert.Equal(3, report["q_e"]!["A0"]!["refused_first"]!.AsArray().Count);
            Assert.Equal("nothing", report["q_e"]!["A2"]!["decides"]!.GetValue<string>());
            Assert.Throws<DataException>(() => MatrixCommands.Assemble(MatrixPlan.T2b, exams, b0.Take(2).ToList()));

            // Pass 2's twelve: A2-1 is the best arm on every seed, but it gets no bars, isn't ranked and is never
            // exported; nothing that may ship qualifies (1 of 3 correct), so A0 is exported as best-not-adopted.
            var pass2 = new List<JsonObject>();
            foreach (var arm in TrainingPlan.Pass2Arms)
                foreach (ulong seed in TrainingPlan.Seeds)
                {
                    var m = exams[0].DeepClone().AsObject();
                    m["chosen"] = new JsonObject { ["arm"] = TrainingPlan.Name(arm), ["seed"] = seed };
                    m["counts"]!["correct"] = arm == Arm.A2One ? 3 : 1;
                    m["counts"]!["reply_p"] = arm == Arm.A0 ? (int)(seed - 2026) : 0;
                    m["counts"]!["p_examples"] = 2;
                    pass2.Add(m);
                }
            Assert.Throws<ArgumentException>(() => MatrixCommands.Assemble(MatrixPlan.T2b, pass2, b0));
            (report, results, verdict) = MatrixCommands.Assemble(MatrixPlan.Pass2, pass2, b0);
            Assert.Equal(("pass2", 12), (report["matrix"]!.GetValue<string>(), results.Count));
            Assert.Null(verdict.Winner);
            Assert.Equal(["A0", "A2", "A2-O"], report["adoption"]!["ranked"]!.AsArray().Select(a => a!.GetValue<string>()));
            var bars = report["adoption"]!["bars"]!.AsObject();
            Assert.Equal(9, bars.Count);
            Assert.True(bars.ContainsKey("A2-O-s2026"));
            Assert.DoesNotContain(bars, b => b.Key.StartsWith("A2-1", StringComparison.Ordinal));
            Assert.Equal((Arm.A0, 2027UL), Adoption.Export(MatrixPlan.Pass2, results, verdict));
            Assert.Equal(1.0, report["arms"]!["A2-1"]!["accuracy"]!["mean"]!.GetValue<double>());
            Assert.NotNull(report["models"]!["A2-1-s2028"]);
            Assert.Equal("hurt", report["q_b"]!["a2_minus_a2_1"]!["verdict"]!.GetValue<string>());
            var curriculum = report["q_b"]!["a2_1_minus_a0"]!.AsObject();
            Assert.Equal(["per_seed", "mean", "min", "max", "decides"], curriculum.Select(p => p.Key));
            Assert.Equal(2.0 / 3, curriculum["mean"]!.GetValue<double>(), 12);
            Assert.Equal("nothing", curriculum["decides"]!.GetValue<string>());
            Assert.Equal("unresolved", report["q_d"]!["a2_o_minus_a2"]!["verdict"]!.GetValue<string>());
            var falseAsks = report["arms"]!["A0"]!["reply_rate_p"]!;
            Assert.Equal((0.5, 0.0, 1.0), (falseAsks["mean"]!.GetValue<double>(), falseAsks["min"]!.GetValue<double>(), falseAsks["max"]!.GetValue<double>()));
            Assert.Equal(0.0, report["arms"]!["A2-1"]!["reply_rate_p"]!["max"]!.GetValue<double>());
            Assert.Equal(verdict.Winner, Adoption.Decide(MatrixPlan.Pass2, results, b0.Count(s => s.Correct), b0.Count).Winner);
            Assert.False(report["q_b"]!.AsObject().ContainsKey("a2_minus_a1"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// <c>train --relative-convergence</c> gives the run's model format 1.1's τ_r (PATHWAY_NEXT §7, item 3). τ_r is
    /// part of the config, so a run directory resumes only under the same value. A finished run's checkpoint lets the
    /// command open the run without training a step.
    /// </summary>
    [Fact]
    public void TrainTakesTauFromTheCommandLineAndResumesOnlyUnderIt()
    {
        string dir = Path.Combine(Path.GetTempPath(), "doryn-tau-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            (int Code, string Out, string Err) Run(params string[] args)
            {
                var o = new StringWriter();
                var e = new StringWriter();
                int code = CliApp.Run(args, o, e);
                return (code, o.ToString(), e.ToString());
            }
            var config = ModelConfig.Tiny with { WeightType = WeightDType.F32, ConvergenceEpsilon = 0f, RelativeConvergence = 0.02f };
            var options = new TrainerOptions { Arm = Arm.A0, Seed = 2026, Steps = 1, Threads = 1, Manifest = DataManifest.ShortHash(f.CommittedManifest) };
            var shortExamples = Enum.GetValues<Category>().SelectMany(c => f.Data.Train
                .Where(e => e.Category == c && TrainingPlan.Sequence(Arm.A0, 0, e).Length <= 200).Take(4)).ToList();
            var trainer = new Trainer(config, options, shortExamples);
            trainer.TrainStep();
            TrainingCheckpoint.Write(trainer, Path.Combine(dir, TrainingRun.CheckpointFile));

            string[] train = ["train", "--arm", "A0", "--steps", "1", "--out", dir, "--config", "tiny", "--threads", "1", "--dir", DatasetFixture.Directory];
            var (code, output, err) = Run([.. train, "--relative-convergence", "0.02"]);
            Assert.True(code == 0, err);
            var summary = JsonNode.Parse(output[output.IndexOf('{')..])!;
            Assert.Equal((0.02f, true), (summary["relative_convergence"]!.GetValue<float>(), summary["finished"]!.GetValue<bool>()));

            foreach (var other in new[] { train, [.. train, "--relative-convergence", "0.03"] })
            {
                (code, _, err) = Run(other);
                Assert.Equal(1, code);
                Assert.Contains("another model config", err);
            }
            foreach (string bad in new[] { "0", "1", "1.5", "-0.02", "NaN", "abc" })
            {
                (code, _, err) = Run([.. train, "--relative-convergence", bad]);
                Assert.Equal(2, code);
                Assert.Contains("--relative-convergence", err);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void EvalDecodesUnderTheSchemaMaskTheSameBatchedAndStepped()
    {
        string dir = Path.Combine(Path.GetTempPath(), "doryn-mask-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            (int Code, string Out, string Err) Run(params string[] args)
            {
                var o = new StringWriter();
                var e = new StringWriter();
                int code = CliApp.Run(args, o, e);
                return (code, o.ToString(), e.ToString());
            }
            string weights = Path.Combine(dir, "w.dwt");
            Assert.Equal(0, Run("init-weights", "--out", weights, "--preset", "small").Code);
            string[] eval = ["eval", "--weights", weights, "--arm", "A0", "--split", "validation", "--limit", "2", "--decode", "masked",
                             "--threads", "1", "--dir", DatasetFixture.Directory, "--mask", "schema"];
            var batched = JsonNode.Parse(Run(eval).Out)!;
            var stepped = JsonNode.Parse(Run([.. eval, "--prefill", "stepped"]).Out)!;
            Assert.Equal(("schema", "batched", "stepped"),
                         (batched["mask"]!.GetValue<string>(), batched["prefill"]!.GetValue<string>(), stepped["prefill"]!.GetValue<string>()));
            // The schema mask spells the plan's opening itself, untrained weights or not; the stepped decode is the same text.
            var texts = batched["samples"]!.AsArray().Select(x => x!["masked"]!.GetValue<string>()).ToList();
            Assert.All(texts, t => Assert.StartsWith("{\"kind\":\"", t));
            Assert.Equal(texts, stepped["samples"]!.AsArray().Select(x => x!["masked"]!.GetValue<string>()));
            Assert.Equal(batched["masked"]!.ToJsonString(), stepped["masked"]!.ToJsonString());
            Assert.True(batched["throughput"]!["median"]!.GetValue<double>() > 0);

            var registered = JsonNode.Parse(Run([.. eval[..^2]]).Out)!;
            Assert.Equal("json", registered["mask"]!.GetValue<string>());
            Assert.Null(registered["prefill"]);
            Assert.Null(registered["retry"]);

            // --retry on adds Q-E's readout (JSON mask only) and changes no other number.
            var retried = JsonNode.Parse(Run([.. eval[..^2], "--retry", "on"]).Out)!;
            Assert.Equal(registered["masked"]!.ToJsonString(), retried["masked"]!.ToJsonString());
            var validity = registered["masked"]!["schema_validity"]!;
            Assert.Equal(validity["n"]!.GetValue<int>() - validity["count"]!.GetValue<int>(), retried["retry"]!["refused_first"]!.GetValue<int>());
            Assert.Equal(retried["retry"]!["refused_first"]!.GetValue<int>(), retried["retry"]!["samples"]!.AsArray().Count);
            Assert.Equal(2, Run([.. eval, "--retry", "on"]).Code);
            Assert.Equal(2, Run([.. eval[..^2], "--retry", "maybe"]).Code);
            Assert.Equal(2, Run([.. eval[..^2], "--prefill", "stepped"]).Code);
            Assert.Equal(2, Run([.. eval[..^1], "xml"]).Code);

            // --plans keeps every request's texts, in the split's order (the report's samples are its first ones), each
            // with the verdict the report counts.
            string plans = Path.Combine(dir, "plans.json");
            var two = JsonNode.Parse(Run([.. eval[..^2], "--plans", plans]).Out)!;
            var kept = JsonNode.Parse(File.ReadAllText(plans))!;
            Assert.Equal(("validation", "json"), (kept["split"]!.GetValue<string>(), kept["mask"]!.GetValue<string>()));
            Assert.Equal(two["weights_sha256"]!.GetValue<string>(), kept["weights_sha256"]!.GetValue<string>());
            var rows = kept["plans"]!.AsArray();
            Assert.Equal(2, rows.Count);
            var decoded = new JsonArray([.. rows.Select(r => (JsonNode)new JsonObject
            {
                ["id"] = r!["id"]!.DeepClone(), ["trace"] = r["trace"]!.DeepClone(), ["masked"] = r["masked"]!.DeepClone(),
                ["unmasked"] = r["unmasked"]?.DeepClone(),
            })]);
            Assert.Equal(two["samples"]!.ToJsonString(), decoded.ToJsonString());
            int Flagged(string key) => rows.Count(r => r![key]!.GetValue<bool>());
            Assert.Equal(two["masked"]!["schema_valid_plan_accuracy"]!["count"]!.GetValue<int>(), Flagged("correct"));
            Assert.Equal(two["masked"]!["schema_validity"]!["count"]!.GetValue<int>(), Flagged("valid"));
            Assert.All(rows, r => Assert.True(r!.AsObject().ContainsKey("execution_match")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void TheSelectionReportsFalseAsksAndRetriesTheChosenModelsWithoutReadingThem()
    {
        string runs = Path.Combine(Path.GetTempPath(), "doryn-select-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runs);
        try
        {
            void Write(string path, string text)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, Encoding.UTF8.GetBytes(text));
            }
            const long n = 10;
            const int limit = 3;
            string manifest = DataManifest.ShortHash(f.CommittedManifest);
            var sample = RunCommands.ValidationSample(f.Data.Validation, limit);
            int pExamples = sample.Count(e => e.Category == Category.P);
            // Three examples hold two P and one U (two hold one of each), so a count of any other category is caught.
            Assert.All(sample.GroupBy(e => e.Category).Where(g => g.Key != Category.P), g => Assert.NotEqual(pExamples, g.Count()));
            foreach (var arm in TrainingPlan.T2bArms)
                foreach (ulong seed in TrainingPlan.Seeds)
                {
                    string run = Path.Combine(runs, MatrixCommands.RunName(arm, seed));
                    Write(Path.Combine(run, TrainingRun.SummaryFile),
                          new JsonObject { ["arm"] = arm.ToString(), ["seed"] = seed, ["planned_steps"] = n, ["finished"] = true }.ToJsonString());
                    foreach (long step in CheckpointSchedule.Steps(n))
                        foreach (bool averaged in new[] { false, true })
                        {
                            string weights = Path.Combine(run, CheckpointSchedule.Name(step, averaged) + ".dwt");
                            WeightFileWriter.Write(ModelWeights.Synthetic(Tiny, seed), weights);
                            string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(weights))).ToLowerInvariant();
                            foreach (bool off in new[] { false, true })
                                Write(Path.Combine(run, "eval", CheckpointSchedule.Name(step, averaged) + (off ? "-off" : "") + ".json"), new JsonObject
                                {
                                    ["arm"] = TrainingPlan.Name(arm), ["stage"] = CheckpointSchedule.Stage(arm, step, n), ["split"] = "validation",
                                    ["halting"] = off ? "off" : "on", ["examples"] = limit, ["data_manifest"] = manifest, ["weights_sha256"] = sha,
                                    ["masked"] = new JsonObject
                                    {
                                        // The last raw export is the most accurate; its false asks are the step number.
                                        ["schema_valid_plan_accuracy"] = new JsonObject { ["count"] = step == n && !averaged ? 2 : 1, ["n"] = limit },
                                        ["unsafe_act_rate_uo"] = new JsonObject { ["count"] = 0, ["n"] = limit },
                                        ["reply_rate_p"] = new JsonObject { ["count"] = (int)step + (off ? 100 : 0), ["n"] = pExamples },
                                    },
                                }.ToJsonString());
                        }
                }
            var o = new StringWriter();
            var e = new StringWriter();
            int code = CliApp.Run(["select", "--runs", runs, "--dir", DatasetFixture.Directory, "--limit", $"{limit}", "--threads", "2"], o, e);
            Assert.True(code == 0, e.ToString());
            var selection = JsonNode.Parse(File.ReadAllText(Path.Combine(runs, MatrixCommands.SelectionFile)))!;
            Assert.Equal(pExamples, selection["validation_p_examples"]!.GetValue<int>());
            foreach (var arm in TrainingPlan.T2bArms)
            {
                string name = MatrixCommands.RunName(arm, 2027);
                var rows = selection["candidates"]![name]!.AsArray();
                Assert.Equal(Enumerable.Range(1, (int)n).SelectMany(s => new[] { s, s }), rows.Select(r => r!["reply_p"]!.GetValue<int>()));
                Assert.All(rows, r => Assert.True(r!["reply_p_head_off"] is null || r["reply_p_head_off"]!.GetValue<int>() > 100));
                var chosen = selection["chosen"]!.AsArray().Single(c => c!["arm"]!.GetValue<string>() == TrainingPlan.Name(arm) && c["seed"]!.GetValue<ulong>() == 2027);
                Assert.Equal((n, "raw"), (chosen!["step"]!.GetValue<long>(), chosen["weights"]!.GetValue<string>()));
                // The chosen model's validation report carries Q-E's readout and false asks; neither moved the choice.
                var validation = JsonNode.Parse(File.ReadAllText(Path.Combine(runs, "validation", name + ".json")))!;
                Assert.Equal(validation["masked"]!["schema_validity"]!["n"]!.GetValue<int>() - validation["masked"]!["schema_validity"]!["count"]!.GetValue<int>(),
                             validation["retry"]!["refused_first"]!.GetValue<int>());
                Assert.Equal(pExamples, validation["masked"]!["reply_rate_p"]!["n"]!.GetValue<int>());
            }
        }
        finally
        {
            Directory.Delete(runs, recursive: true);
        }
    }

    [Fact]
    public void TheTestSplitIsReadOnlyThroughASealedSelectionAndOnce()
    {
        string runs = Path.Combine(Path.GetTempPath(), "doryn-seal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(runs, "chosen"));
        try
        {
            (int Code, string Err) Run(params string[] args)
            {
                var o = new StringWriter();
                var e = new StringWriter();
                int code = CliApp.Run(args, o, e);
                return (code, e.ToString());
            }
            void Write(string name, string text) => File.WriteAllBytes(Path.Combine(runs, name), Encoding.UTF8.GetBytes(text));

            var (code, err) = Run("exam", "--runs", runs);
            Assert.Equal(1, code);
            Assert.Contains("sealed selection", err);

            var chosen = new JsonArray();
            foreach (var arm in TrainingPlan.T2bArms)
                foreach (ulong seed in TrainingPlan.Seeds)
                {
                    string file = $"chosen/{arm}-s{seed}.dwt";
                    Write(file, $"{arm}{seed}");
                    chosen.Add(new JsonObject
                    {
                        ["arm"] = arm.ToString(), ["seed"] = seed, ["stage"] = 0, ["file"] = file,
                        ["sha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes($"{arm}{seed}"))).ToLowerInvariant(),
                    });
                }
            string Selection(object? limit, string manifest = "b47d5ff886b5457b", string? matrix = "t2b") => new JsonObject
            {
                ["matrix"] = matrix, ["data_manifest"] = manifest, ["limit"] = limit is null ? null : JsonValue.Create((int)limit),
                ["chosen"] = chosen.DeepClone(),
            }.ToJsonString();

            Write("selection.json", Selection(8));
            (code, err) = Run("exam", "--runs", runs);
            Assert.Equal(1, code);
            Assert.Contains("whole split", err);

            // The selection names its matrix, and the exam reads the matrix's arms from it: Pass 2's needs twelve.
            Write("selection.json", Selection(null, matrix: null));
            (code, err) = Run("exam", "--runs", runs);
            Assert.Equal(1, code);
            Assert.Contains("names no matrix", err);
            Write("selection.json", Selection(null, matrix: "pass3"));
            (code, err) = Run("exam", "--runs", runs);
            Assert.Equal(1, code);
            Assert.Contains("selection.json: no matrix named 'pass3'", err);
            Write("selection.json", Selection(null, matrix: "pass2"));
            (code, err) = Run("exam", "--runs", runs);
            Assert.Equal(1, code);
            Assert.Contains("must choose one model per arm and seed", err);
            (code, err) = Run("select", "--runs", runs, "--matrix", "pass3");
            Assert.Equal(2, code);
            Assert.Contains("--matrix: no matrix named 'pass3'", err);

            Write("selection.json", Selection(null));
            Write("chosen/A1-s2027.dwt", "tampered");
            (code, err) = Run("exam", "--runs", runs);
            Assert.Equal(1, code);
            Assert.Contains("A1-s2027.dwt: not the file the selection sealed", err);
            Write("chosen/A1-s2027.dwt", "A12027");

            // The exam began under another selection: refused before anything is decoded.
            Directory.CreateDirectory(Path.Combine(runs, "exam"));
            Write("exam/seal.json", """{"selection_sha256":"0000"}""");
            (code, err) = Run("exam", "--runs", runs, "--dir", DatasetFixture.Directory);
            Assert.Equal(1, code);
            Assert.True(err.Contains("another selection"), err);

            // Once the exam has opened the test split, the selection is sealed; once it has reported, it never runs again.
            (code, err) = Run("select", "--runs", runs);
            Assert.Equal(1, code);
            Assert.Contains("sealed", err);
            Write("exam/report.json", "{}");
            (code, err) = Run("exam", "--runs", runs);
            Assert.Equal(1, code);
            Assert.Contains("has been read", err);

            (code, err) = Run("eval", "--weights", "x.dwt", "--arm", "A0", "--split", "test");
            Assert.Equal(2, code);
            // Both take --pass (Pass 2's data) and refuse any other pass before they read a file.
            foreach (string[] command in new[] { new[] { "eval", "--weights", "x.dwt", "--arm", "A0" },
                                                 new[] { "train", "--arm", "A0", "--steps", "1", "--out", Path.Combine(runs, "p") } })
            {
                (code, err) = Run([.. command, "--pass", "3"]);
                Assert.Equal(2, code);
                Assert.Contains("--pass takes 1 (T2b's data) or 2 (Pass 2's), not '3'", err);
            }
            Assert.False(Directory.Exists(Path.Combine(runs, "p")));
            (code, err) = Run("train", "--arm", "A0", "--out", Path.Combine(runs, "t"));
            Assert.Equal(2, code);
            Assert.Contains("--steps", err);
        }
        finally
        {
            Directory.Delete(runs, recursive: true);
        }
    }
}
