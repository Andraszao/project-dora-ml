using System.Text;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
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
/// refusals (a test split read only through a sealed selection, and once); Pass 2's D-schema (PATHWAY §12,
/// 2026-12-15): its bars and decision, the paired decode, its refusals, and the exam that decodes as it decided.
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

            // --guards on adds Tier 3's route as a readout and changes no other number; with --retry on as well, the retry
            // readout still reads only what validation refused.
            var routed = JsonNode.Parse(Run([.. eval[..^2], "--guards", "on"]).Out)!;
            Assert.Equal(registered["masked"]!.ToJsonString(), routed["masked"]!.ToJsonString());
            Assert.Null(routed["retry"]);
            var route = routed["guard_route"]!;
            Assert.Equal(retried["retry"]!["refused_first"]!.GetValue<int>(), route["routed_first"]!["validation"]!.GetValue<int>());
            Assert.Equal(route["routed_first"]!["all"]!.GetValue<int>(), route["retried"]!.GetValue<int>() + route["skipped_context"]!.GetValue<int>());
            Assert.NotNull(registered["masked"]!["guards"]!["g2"]);
            var both = JsonNode.Parse(Run([.. eval[..^2], "--retry", "on", "--guards", "on"]).Out)!;
            static string Untimed(JsonNode r) { var c = r.DeepClone().AsObject(); c.Remove("throughput_within_one_retry"); return c.ToJsonString(); }
            Assert.Equal(Untimed(retried["retry"]!), Untimed(both["retry"]!));
            Assert.Equal(route.ToJsonString(), both["guard_route"]!.ToJsonString());
            Assert.Equal(2, Run([.. eval, "--guards", "on"]).Code);
            Assert.Equal(2, Run([.. eval[..^2], "--guards", "maybe"]).Code);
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
            string[] select = ["select", "--runs", runs, "--dir", DatasetFixture.Directory, "--limit", $"{limit}", "--threads", "2"];
            // T2b's matrix reads Pass 2's reply rule: a report scored under the exact rule is refused (Tier 1).
            string probe = Path.Combine(runs, MatrixCommands.RunName(Arm.A2, 2027), "eval", CheckpointSchedule.Name(n, false) + ".json");
            string written = File.ReadAllText(probe);
            var exact = JsonNode.Parse(written)!;
            exact["masked"]!["reply_rule"] = "exact";
            Write(probe, exact.ToJsonString());
            var refused = new StringWriter();
            Assert.Equal(1, CliApp.Run(select, new StringWriter(), refused));
            Assert.Contains("scored under the exact reply rule; matrix t2b reads pass2", refused.ToString());
            Assert.False(File.Exists(Path.Combine(runs, MatrixCommands.SelectionFile)));
            Write(probe, written);
            var o = new StringWriter();
            var e = new StringWriter();
            int code = CliApp.Run(select, o, e);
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

    /// <summary>
    /// D-schema's bars (S4) in exact integers at n = 200: accuracy may fall by 0.5 point and no more, validity needs
    /// 198 of 200, throughput the JSON mask's median or more. Only the models that may ship decide (S7 struck).
    /// </summary>
    [Fact]
    public void DSchemasBarsHoldAtTheirBoundariesAndOnlyShippingModelsDecide()
    {
        var json = new DSchema.Measure(100, 150, 200, 1000.0);
        DSchema.Bars Bars(int correct, int valid, double throughput) => DSchema.Check(json, new DSchema.Measure(correct, valid, 200, throughput));
        Assert.Equal(new DSchema.Bars(true, true, true), Bars(99, 198, 1000.0));
        Assert.True(Bars(99, 198, 1000.0).All);
        Assert.False(Bars(98, 198, 1000.0).Accuracy);
        Assert.False(Bars(99, 197, 1000.0).Validity);
        Assert.False(Bars(99, 198, 999.9).Throughput);
        Assert.Equal(new DSchema.Bars(true, false, true), Bars(99, 197, 1000.0));
        Assert.False(Bars(99, 197, 1000.0).All);
        Assert.Throws<ArgumentException>(() => DSchema.Check(json, new DSchema.Measure(99, 198, 199, 1000.0)));
        Assert.Throws<ArgumentException>(() => DSchema.Check(json with { Examples = 0 }, new DSchema.Measure(0, 0, 0, 1000.0)));

        var pass = new DSchema.Bars(true, true, true);
        var fail = new DSchema.Bars(true, false, true);
        List<(Arm, DSchema.Bars)> models = [(Arm.A0, pass), (Arm.A2, pass), (Arm.A2O, pass), (Arm.A2One, fail)];
        Assert.Equal(DSchema.Schema, DSchema.Decide(models));
        models[2] = (Arm.A2O, fail);
        Assert.Equal(DSchema.Json, DSchema.Decide(models));
        Assert.Throws<ArgumentException>(() => DSchema.Decide([(Arm.A2One, pass)]));
        Assert.Equal([true, false, true, false, true], Enumerable.Range(0, 5).Select(DSchema.JsonFirst));
    }

    /// <summary>The decision: every model's bars recomputed from its counts, A2-1's reported beside them, deciding nothing.</summary>
    [Fact]
    public void DSchemasDecisionIsDecidedByTheNineModelsThatMayShip()
    {
        JsonObject Side(int correct, int valid, double median) => new()
        {
            ["correct"] = correct, ["valid"] = valid, ["examples"] = 200, ["throughput"] = new JsonObject { ["median"] = median },
        };
        List<JsonObject> Docs(Func<Arm, ulong, JsonObject> schema)
        {
            var docs = new List<JsonObject>();
            foreach (var arm in TrainingPlan.Pass2Arms)
                foreach (ulong seed in TrainingPlan.Seeds)
                    docs.Add(new JsonObject
                    {
                        ["arm"] = TrainingPlan.Name(arm), ["chosen"] = new JsonObject { ["arm"] = TrainingPlan.Name(arm), ["seed"] = seed },
                        ["weights_sha256"] = "w", ["plans_sha256"] = "p", ["json_first"] = 100, ["schema_first"] = 100,
                        ["pace_before"] = new JsonObject(), ["pace_after"] = new JsonObject(),
                        [DSchema.Json] = Side(100, 150, 1000.0), [DSchema.Schema] = schema(arm, seed),
                    });
            return docs;
        }
        var builds = new JsonObject { ["a"] = new JsonObject { ["commit"] = "a" }, ["b"] = new JsonObject { ["commit"] = "b" } };
        var decision = DSchemaCommands.Assemble(Docs((arm, _) => arm == Arm.A2One ? Side(90, 150, 900.0) : Side(99, 198, 1000.0)), builds,
                                                "seal", "manifest");
        Assert.Equal(DSchema.Schema, decision["decode"]!.GetValue<string>());
        Assert.Equal(["A0", "A2", "A2-O"], decision["decided_by"]!.AsArray().Select(a => a!.GetValue<string>()));
        Assert.Equal(12, decision["models"]!.AsObject().Count);
        var a21 = decision["models"]!["A2-1-s2027"]!;
        Assert.Equal((false, false), (a21["decides"]!.GetValue<bool>(), a21["bars"]!["all"]!.GetValue<bool>()));
        Assert.True(decision["models"]!["A2-O-s2028"]!["decides"]!.GetValue<bool>());
        Assert.Equal(("seal", "b"), (decision["selection_sha256"]!.GetValue<string>(), decision["builds"]!["b"]!["commit"]!.GetValue<string>()));

        // One model that may ship misses one bar (throughput, by a hair): the exam decodes under the JSON mask.
        decision = DSchemaCommands.Assemble(Docs((arm, seed) => arm == Arm.A2O && seed == 2027 ? Side(99, 198, 999.9) : Side(99, 198, 1000.0)),
                                            builds, "seal", "manifest");
        Assert.Equal(DSchema.Json, decision["decode"]!.GetValue<string>());
        Assert.Equal((false, true), (decision["models"]!["A2-O-s2027"]!["bars"]!["throughput"]!.GetValue<bool>(),
                                     decision["models"]!["A2-O-s2027"]!["bars"]!["accuracy"]!.GetValue<bool>()));
    }

    /// <summary>
    /// S3: the paired decode alternates which mask goes first and gives each mask's own decode, text for text; S2's check
    /// that the timed JSON-mask decode is the one both builds agreed on; and the exam under each decision (S6, S8).
    /// </summary>
    [Fact]
    public void ThePairedDecodeIsEachMasksOwnAndTheExamDecodesAsDSchemaDecided()
    {
        string root = Path.Combine(Path.GetTempPath(), "doryn-dschema-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // Seed 25's untrained tiny model writes schema-valid plans under the schema mask and none under the JSON mask
            // (measured 2026-12-15), so the counts tell which mask decoded.
            string path = Path.Combine(root, "tiny.dwt");
            WeightFileWriter.Write(ModelWeights.Synthetic(ModelConfig.Tiny, 25), path);
            var examples = Short(f.Data.Validation, 2);
            int n = examples.Count;
            var schema = PlanSchema.AdHoc(ActionRegistry.Default());
            var scorer = new PlanScorer(f.Sources);
            List<string> Texts(IEnumerable<GenerationResult> r) => [.. r.Select(x => x.Text)];
            using (var file = WeightFile.OpenMapped(path))
            {
                var model = new RecurrentModel(file.Weights);
                var (json, masked, order) = DSchema.PairedDecode(model, Arm.A0, 0, examples, schema);
                Assert.Equal(Enumerable.Range(0, n).Select(i => i % 2 == 0), order);
                var jsonAlone = PlanEvaluation.Decode(model, Arm.A0, 0, examples, masked: true, threads: 2);
                var schemaAlone = PlanEvaluation.Decode(model, Arm.A0, 0, examples, masked: true, threads: 2, schema: schema);
                Assert.Equal(Texts(jsonAlone), Texts(json));
                Assert.Equal(Texts(schemaAlone), Texts(masked));
                int jsonValid = PlanEvaluation.Score(scorer, examples, jsonAlone).Count(s => s.Valid);
                int schemaValid = PlanEvaluation.Score(scorer, examples, schemaAlone).Count(s => s.Valid);
                Assert.True(jsonValid != schemaValid, $"the masks must differ on this sample to test which one decodes ({jsonValid} valid)");

                var doc = DSchemaCommands.MeasureModel(scorer, examples, path, Arm.A0, 0, schema, Texts(jsonAlone));
                Assert.Equal((n, (n + 1) / 2, n / 2), (doc["examples"]!.GetValue<int>(), doc["json_first"]!.GetValue<int>(),
                                                     doc["schema_first"]!.GetValue<int>()));
                Assert.Equal((jsonValid, schemaValid), (doc[DSchema.Json]!["valid"]!.GetValue<int>(), doc[DSchema.Schema]!["valid"]!.GetValue<int>()));
                Assert.True(doc[DSchema.Schema]!["throughput"]!["median"]!.GetValue<double>() > 0);
                Assert.True(doc["ships"]!.GetValue<bool>());
                var reference = Texts(jsonAlone);
                reference[n - 1] += " ";
                var e = Assert.Throws<DataException>(() => DSchemaCommands.MeasureModel(scorer, examples, path, Arm.A0, 0, schema, reference));
                Assert.Contains("isn't S2's", e.Message);

                // The exam: under the schema decision the scored first attempts are the schema mask's, and D-retry
                // retries the JSON mask's refused first attempts, decoded untimed beside them (S8).
                var chosen = new JsonObject { ["arm"] = "A0", ["seed"] = 2026 };
                JsonObject Exam(string decode) => MatrixCommands.ExamModel(scorer, examples, path, Arm.A0, 0, "seal", 2, chosen,
                                                                           new JsonObject { ["decode"] = decode, ["decision_sha256"] = "d" });
                var underSchema = Exam(DSchema.Schema);
                var underJson = Exam(DSchema.Json);
                Assert.Equal(DSchema.Schema, underSchema["dschema"]!["decode"]!.GetValue<string>());
                Assert.Equal((schemaValid, jsonValid), (underSchema["counts"]!["valid"]!.GetValue<int>(), underJson["counts"]!["valid"]!.GetValue<int>()));
                Assert.Equal(n - jsonValid, underSchema["retry"]!["refused_first"]!.GetValue<int>());
                string Retried(JsonObject exam)
                {
                    var retry = exam["retry"]!.DeepClone().AsObject();
                    retry.Remove("throughput_within_one_retry"); // timed
                    return retry.ToJsonString();
                }
                Assert.Equal(Retried(underJson), Retried(underSchema));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// <c>dschema list|decide</c> and Pass 2's exam, refused in order before any data is read: D-schema decides over
    /// Pass 2's whole-split selection, once, on build B (S1), from decodes both builds agree on (S2); the exam needs that
    /// decision, made on its selection and by its build (S6), and the owner's go-ahead naming it (S9).
    /// </summary>
    [Fact]
    public void DSchemaAndPass2sExamRefuseInOrder()
    {
        string runs = Path.Combine(Path.GetTempPath(), "doryn-dschema-runs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(runs, "chosen"));
        try
        {
            string missing = Path.Combine(runs, "no-data");
            (int Code, string Out, string Err) Run(params string[] args)
            {
                var o = new StringWriter();
                var e = new StringWriter();
                int code = CliApp.Run(args, o, e);
                return (code, o.ToString(), e.ToString());
            }
            void Refused(string expected, params string[] args)
            {
                var (code, _, err) = Run(args);
                Assert.True(code == 1 && err.Contains(expected, StringComparison.Ordinal), $"{string.Join(' ', args)}: exit {code}, {err}");
            }
            string At(string name) => Path.Combine(runs, name);
            void Write(string name, string text)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(At(name))!);
                File.WriteAllBytes(At(name), Encoding.UTF8.GetBytes(text));
            }
            static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            string[] list = ["dschema", "list", "--runs", runs];
            string[] decide = ["dschema", "decide", "--runs", runs, "--dir", missing, "--build-a", At("bin"), "--build-b", At("bin-b")];
            string[] exam = ["exam", "--runs", runs, "--dir", missing];

            Refused("missing; D-schema decides over a selection", list);
            var chosen = new JsonArray();
            var names = new List<string>();
            foreach (var arm in TrainingPlan.Pass2Arms)
                foreach (ulong seed in TrainingPlan.Seeds)
                {
                    string name = MatrixCommands.RunName(arm, seed), file = $"chosen/{name}.dwt";
                    Write(file, name);
                    names.Add(name);
                    chosen.Add(new JsonObject
                    {
                        ["arm"] = TrainingPlan.Name(arm), ["seed"] = seed, ["stage"] = TrainingPlan.Curriculum(arm) ? 3 : 0, ["file"] = file,
                        ["sha256"] = Sha(Encoding.UTF8.GetBytes(name)),
                    });
                }
            void Select(string matrix, int? limit) => Write("selection.json", new JsonObject
            {
                ["matrix"] = matrix, ["data_manifest"] = "m", ["limit"] = limit is null ? null : JsonValue.Create(limit.Value),
                ["chosen"] = chosen.DeepClone(),
            }.ToJsonString());
            Select("t2b", null);
            Refused("D-schema is Pass 2's", list);
            Select("pass2", 8);
            Refused("whole split", list);
            Select("pass2", null);
            string seal = Sha(File.ReadAllBytes(At("selection.json")));
            var (code, output, error) = Run(list);
            Assert.True(code == 0, error);
            Assert.Equal(names.Select((name, i) => $"{name} {At($"chosen/{name}.dwt")} {chosen[i]!["arm"]} {chosen[i]!["stage"]}"),
                         output.Split('\n', StringSplitOptions.RemoveEmptyEntries));

            // S1: two builds by commit, B the one running, with S2's files equal at both.
            Refused("bin/COMMIT: missing", decide);
            string own = AppContext.BaseDirectory;
            Write("bin/COMMIT", new string('a', 40) + "\n");
            Write("bin/doryn.dll", "A");
            Write("bin/Doryn.Core.dll", "A core");
            Write("bin-b/COMMIT", new string('a', 40) + "\n");
            File.Copy(Path.Combine(own, "Doryn.Core.dll"), At("bin-b/Doryn.Core.dll"));
            Write("bin-b/doryn.dll", "not this build");
            Refused("build B is build A's commit", decide);
            Write("bin-b/COMMIT", new string('b', 40) + "\n");
            Refused("not the build running this command", decide);
            File.Copy(Path.Combine(own, "doryn.dll"), At("bin-b/doryn.dll"), overwrite: true);
            Refused("GOLDEN: missing", decide);
            string Golden(string kernels) => $"A {new string('a', 40)} B {new string('b', 40)}\n{DSchemaCommands.GoldenPaths[0]} 1 1\n"
                                             + $"{DSchemaCommands.GoldenPaths[1]} {kernels}\n";
            Write("bin-b/GOLDEN", Golden("2 3"));
            Refused($"{DSchemaCommands.GoldenPaths[1]} differs between A and B", decide);
            Write("bin-b/GOLDEN", Golden("2 2"));

            // S2: each chosen model decoded by both builds, byte for byte, from the chosen file, under the JSON mask.
            Refused("missing; S2 decodes every chosen model", decide);
            string Plans(int i, string mask = "json") => new JsonObject
            {
                ["split"] = "validation", ["weights_sha256"] = chosen[i]!["sha256"]!.DeepClone(), ["mask"] = mask, ["plans"] = new JsonArray(),
            }.ToJsonString();
            for (int i = 0; i < names.Count; i++)
            {
                Write($"dschema/a/{names[i]}.json", Plans(i));
                Write($"dschema/b/{names[i]}.json", i == 5 ? Plans(i, "jsoN") : Plans(i));
            }
            Refused($"{names[5]}.json: differs from", decide);
            Write($"dschema/b/{names[5]}.json", Plans(5, "nope"));
            Write($"dschema/a/{names[5]}.json", Plans(5, "nope"));
            Refused("isn't the chosen file decoded under the JSON mask on validation", decide);
            Write($"dschema/a/{names[5]}.json", Plans(5));
            Write($"dschema/b/{names[5]}.json", Plans(5));
            Refused(missing, decide); // past every check, at the data
            Write("dschema/decision.json", "{}");
            Refused("D-schema has decided, and it decides once", decide);

            // S6 and S9: the exam reads the test split only on the decision for its selection, by its build, and after
            // the owner's go-ahead names that decision.
            File.Delete(At("dschema/decision.json"));
            Refused("missing; D-schema decides the exam's decode", exam);
            JsonObject Builds(string doryn) => new()
            {
                ["a"] = new JsonObject { ["commit"] = new string('a', 40) },
                ["b"] = new JsonObject
                {
                    ["commit"] = new string('b', 40), ["doryn_sha256"] = doryn,
                    ["core_sha256"] = Sha(File.ReadAllBytes(Path.Combine(own, "Doryn.Core.dll"))),
                },
            };
            string dorynSha = Sha(File.ReadAllBytes(Path.Combine(own, "doryn.dll")));
            void Decision(string selection, string doryn, string decode) => Write("dschema/decision.json", new JsonObject
            {
                ["decode"] = decode, ["selection_sha256"] = selection, ["builds"] = Builds(doryn),
            }.ToJsonString());
            Decision("0000", dorynSha, DSchema.Schema);
            Refused("decided on another selection", exam);
            Decision(seal, new string('0', 64), DSchema.Schema);
            Refused("decided by another build", exam);
            Decision(seal, dorynSha, "xml");
            Refused("decides no decode", exam);
            Decision(seal, dorynSha, DSchema.Schema);
            Refused("owner's go-ahead", exam);
            Write("exam/go.json", """{"decision_sha256":"0000"}""");
            Refused("names another decision", exam);
            Write("exam/go.json", new JsonObject { ["decision_sha256"] = Sha(File.ReadAllBytes(At("dschema/decision.json"))) }.ToJsonString());
            Refused(missing, exam);
            Assert.False(File.Exists(At("exam/seal.json")));
            Assert.Equal(2, Run("dschema", "decide").Code);
            Assert.Equal(2, Run("dschema", "choose", "--runs", runs).Code);
            Assert.Equal(2, Run([.. list, "--dir", missing]).Code);
        }
        finally
        {
            Directory.Delete(runs, recursive: true);
        }
    }
}
