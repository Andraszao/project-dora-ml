using System.Text;
using System.Text.Json.Nodes;
using Doryn.Model;
using Doryn.Training;
using Doryn.Weights;
using Xunit;
using CliApp = Doryn.Cli.Cli;

namespace Doryn.Tests;

/// <summary>
/// Tier 4's horizon schedule (PATHWAY §12, 2026-12-21): Pass 2's steps to the fork, the later fall and final stage,
/// the states kept at 1,820, 2,600 and 3,120 and never overwritten, checkpoint version 3, the fork check between a
/// horizon run and Pass 2's, and the command line that trains one and refuses to score it.
/// </summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class HorizonTests(DatasetFixture f) : IClassFixture<DatasetFixture>
{
    private static readonly ModelConfig Tiny = ModelConfig.Tiny with { WeightType = WeightDType.F32 };
    private const string Manifest = "0123456789abcdef";

    private List<Example> Short(int perCategory) =>
        [.. Enum.GetValues<Category>().SelectMany(c => f.Data.Train
            .Where(e => e.Category == c && TrainingPlan.Sequence(Arm.A1, 0, e).Length <= 200)
            .Take(perCategory))];

    private static TrainerOptions Horizon(Arm arm = Arm.A2O, ulong seed = 2026) =>
        new() { Arm = arm, Seed = seed, Steps = Training.Horizon.Steps, BatchSize = 4, Threads = 1, Manifest = Manifest, Schedule = TrainingSchedule.Horizon };

    private static TrainerOptions Pass2(Arm arm = Arm.A2O, ulong seed = 2026) =>
        Horizon(arm, seed) with { Steps = Training.Horizon.Pass2Steps, Schedule = TrainingSchedule.Fractional };

    private static string TempDir(string name)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"doryn-{name}-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>A checkpoint's bytes with its trailing CRC-32C made right again, so only the field changed is wrong.</summary>
    private static byte[] Recrc(byte[] bytes)
    {
        BitConverter.GetBytes(Crc32C.Compute(bytes.AsSpan(0, bytes.Length - 4))).CopyTo(bytes, bytes.Length - 4);
        return bytes;
    }

    [Fact]
    public void TheHorizonKeepsPass2sStepsToTheForkThenFallsAsLate()
    {
        const long n = Training.Horizon.Steps, p2 = Training.Horizon.Pass2Steps;
        var h = TrainingSchedule.Horizon;
        Assert.Equal(1e-3f, TrainingPlan.LearningRate(h, 3120, n));
        Assert.True(TrainingPlan.LearningRate(h, 3121, n) < 1e-3f);
        Assert.Equal(1e-4f, TrainingPlan.LearningRate(h, n - 1, n));
        for (long s = 0; s < n; s++)
        {
            // To step 1,820 the rate and the stages are Pass 2's; the fall is Pass 2's, 1,300 steps later.
            if (s < Training.Horizon.ForkStep) Assert.Equal(TrainingPlan.LearningRate(s, p2), TrainingPlan.LearningRate(h, s, n));
            if (s >= 3120) Assert.Equal(TrainingPlan.LearningRate(s - 1300, p2), TrainingPlan.LearningRate(h, s, n));
            else Assert.Equal(1e-3f, TrainingPlan.LearningRate(h, s, n));
            int stage = TrainingPlan.Stage(h, Arm.A2O, s, n);
            Assert.Equal(s < p2 ? TrainingPlan.Stage(Arm.A2O, s, p2) : 3, stage);
            Assert.Equal(0, TrainingPlan.Stage(h, Arm.A0, s, n));
            Assert.Equal(s is 1040 or 1560 or 2080, TrainingPlan.ResetsOptimizer(h, Arm.A2O, s, n));
            Assert.False(TrainingPlan.ResetsOptimizer(h, Arm.A0, s, n));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => TrainingPlan.LearningRate(h, 0, p2));
        Assert.Throws<ArgumentOutOfRangeException>(() => TrainingPlan.Stage(h, Arm.A2, n, n));

        long[] exports = CheckpointSchedule.Steps(h, n, 3);
        Assert.Equal(Enumerable.Range(1, 15).Select(i => 260L * i), exports);
        Assert.Equal([1820L, 2600, 3120], TrainingPlan.KeptSteps(h));
        Assert.Empty(TrainingPlan.KeptSteps(TrainingSchedule.Fractional));
        Assert.Equal([0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 3, 3, 3, 3, 3], exports.Select(s => CheckpointSchedule.Stage(h, Arm.A2O, s, n)));
        Assert.Equal([260L, 520, 780, 1040, 1300, 1560, 1820], HorizonFork.Steps);
        Assert.Equal(CheckpointSchedule.Steps(10, 3), CheckpointSchedule.Steps(TrainingSchedule.Fractional, 10, 3));

        // Only the horizon names itself in provenance, so a fractional run's exports keep their bytes.
        Assert.Equal("A2-O s2026 t2600/2600 m0123456789abcdef raw", Trainer.ProvenanceOf(Pass2(), 2600, averaged: false));
        Assert.Equal("A2-O s2026 t1820/3900 horizon m0123456789abcdef avg", Trainer.ProvenanceOf(Horizon(), 1820, averaged: true));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trainer(Tiny, Horizon() with { Steps = 2600 }, Short(2)));
    }

    /// <summary>The trainer follows its schedule: at step 1,040 a horizon A2-O run trains stage 1 and resets Adam.</summary>
    [Fact]
    public void AHorizonTrainerTakesItsOwnStagesAndRates()
    {
        var train = Short(3);
        var model = TrainableModel.Synthetic(Tiny, 2026);
        var at1040 = new Trainer(model, Horizon(), train, optimizer: null, average: null, step: 1040).TrainStep();
        Assert.Equal((1, true, 1e-3f), (at1040.Stage, at1040.OptimizerReset, at1040.LearningRate));
        var at3200 = new Trainer(TrainableModel.Synthetic(Tiny, 2026), Horizon(), train, optimizer: null, average: null, step: 3200).TrainStep();
        Assert.Equal((3, false, TrainingPlan.LearningRate(1900, 2600)), (at3200.Stage, at3200.OptimizerReset, at3200.LearningRate));
    }

    [Fact]
    public void AHorizonCheckpointIsVersionThreeAndRoundTrips()
    {
        var train = Short(2);
        var trainer = new Trainer(TrainableModel.Synthetic(Tiny, 2026), Horizon(), train, optimizer: null, average: null, step: 1819);
        trainer.TrainStep();
        byte[] bytes = TrainingCheckpoint.Serialize(trainer);
        Assert.Equal(3u, BitConverter.ToUInt32(bytes, 8));
        var back = TrainingCheckpoint.Deserialize(bytes, train, threads: 1);
        Assert.Equal(trainer.Options, back.Options);
        Assert.Equal(1820, back.Step);
        Assert.Equal(bytes, TrainingCheckpoint.Serialize(back));
        Assert.Equal(1u, BitConverter.ToUInt32(TrainingCheckpoint.Serialize(new Trainer(Tiny, Pass2(), train)), 8));

        // The schedule byte follows the manifest string: a fractional or unknown schedule in version 3 is refused.
        int at = 8 + 4 + 1 + 8 + 8 + 4 + 4 + 4 + 1 + Manifest.Length;
        Assert.Equal((byte)TrainingSchedule.Horizon, bytes[at]);
        foreach (byte schedule in new byte[] { 0, 7 })
        {
            byte[] bad = (byte[])bytes.Clone();
            bad[at] = schedule;
            Assert.Throws<InvalidDataException>(() => TrainingCheckpoint.Deserialize(Recrc(bad), train, threads: 1));
        }
        // A horizon checkpoint of another N is refused though its optimizer comes with it.
        byte[] steps = (byte[])bytes.Clone();
        BitConverter.GetBytes(2600L).CopyTo(steps, 8 + 4 + 1 + 8);
        Assert.Throws<ArgumentOutOfRangeException>(() => TrainingCheckpoint.Deserialize(Recrc(steps), train, threads: 1));
    }

    [Fact]
    public void AHorizonRunKeepsItsStatesAndNeverOverwritesOne()
    {
        var train = Short(2);
        var sample = Short(1).Take(2).ToList();
        string dir = TempDir("horizon-run");
        try
        {
            string checkpoint = Path.Combine(dir, TrainingRun.CheckpointFile), kept = Path.Combine(dir, TrainingRun.KeptFile(1820));
            Assert.Equal("checkpoint-01820.bin", TrainingRun.KeptFile(1820));
            var at1819 = TrainingCheckpoint.Serialize(new Trainer(TrainableModel.Synthetic(Tiny, 2026), Horizon(), train, optimizer: null, average: null, step: 1819));
            File.WriteAllBytes(checkpoint, at1819);
            TrainingRun.Open(dir, Tiny, Horizon(), train).Run(sample, maxSteps: 2);
            Assert.True(File.Exists(kept));
            Assert.Equal(1820, TrainingCheckpoint.Deserialize(File.ReadAllBytes(kept), train, threads: 1).Step);
            Assert.Equal(1821, TrainingRun.Open(dir, Tiny, Horizon(), train).Trainer.Step);
            using (var export = WeightFile.OpenMapped(Path.Combine(dir, "step-01820-raw.dwt")))
                Assert.Equal(Trainer.ProvenanceOf(Horizon(), 1820, averaged: false), export.Weights.Provenance);
            var history = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, TrainingRun.HistoryFile)))!;
            Assert.Equal(2, history["curve"]!.AsArray().Single(p => p!["step"]!.GetValue<long>() == 1820)!["stage"]!.GetValue<int>());
            var summary = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, TrainingRun.SummaryFile)))!;
            Assert.Equal("horizon", summary["schedule"]!.GetValue<string>());
            Assert.Equal([1820L, 2600, 3120], summary["kept_steps"]!.AsArray().Select(s => s!.GetValue<long>()));

            // Taking step 1,820 again writes the same state, so the kept file stands; another state is refused.
            byte[] first = File.ReadAllBytes(kept);
            File.WriteAllBytes(checkpoint, at1819);
            TrainingRun.Open(dir, Tiny, Horizon(), train).Run(sample, maxSteps: 1);
            Assert.Equal(first, File.ReadAllBytes(kept));
            byte[] other = (byte[])first.Clone();
            other[^5] ^= 1;
            File.WriteAllBytes(kept, other);
            File.WriteAllBytes(checkpoint, at1819);
            Assert.Throws<InvalidDataException>(() => TrainingRun.Open(dir, Tiny, Horizon(), train).Run(sample, maxSteps: 1));
            Assert.Equal(other, File.ReadAllBytes(kept));

            // A run at or past a kept step whose state is missing doesn't resume, and the schedule is the run's identity.
            File.Delete(kept);
            File.WriteAllBytes(checkpoint, first);
            Assert.Throws<InvalidDataException>(() => TrainingRun.Open(dir, Tiny, Horizon(), train));
            Assert.Throws<InvalidDataException>(() => TrainingRun.Open(dir, Tiny, Horizon() with { Schedule = TrainingSchedule.Fractional }, train));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void TheForkCheckComparesEverythingButProvenanceAndItsCrc()
    {
        byte[] a = new byte[300], b = new byte[300];
        for (int i = 0; i < a.Length; i++) a[i] = b[i] = (byte)i;
        b[WeightFileFormat.OffProvenance] ^= 1;
        b[WeightFileFormat.OffProvenance + WeightFileFormat.ProvenanceBytes - 1] ^= 1;
        b[WeightFileFormat.OffHeaderCrc] ^= 1;
        b[WeightFileFormat.OffHeaderCrc + 3] ^= 1;
        Assert.Null(HorizonFork.FirstDifference(a, b));
        b[WeightFileFormat.OffProvenance - 1] ^= 1;
        Assert.Equal(WeightFileFormat.OffProvenance - 1, HorizonFork.FirstDifference(a, b));
        Assert.Equal(299, HorizonFork.FirstDifference(a, a.AsSpan(0, 299).ToArray().Append((byte)0).ToArray()));
        Assert.Equal(299, HorizonFork.FirstDifference(a, a.AsSpan(0, 299)));
        // Only those two fields: the bytes just past each, and just before the CRC, are compared.
        foreach (int at in new[] { WeightFileFormat.OffProvenance + WeightFileFormat.ProvenanceBytes, WeightFileFormat.OffHeaderCrc - 1, WeightFileFormat.OffHeaderCrc + 4 })
            Assert.Equal(at, HorizonFork.FirstDifference(a, a.Select((x, i) => i == at ? (byte)(x ^ 1) : x).ToArray()));

        // Two steps of a horizon trainer and of Pass 2's give the same weights; another batch size doesn't.
        var train = Short(2);
        byte[] Export(TrainerOptions o, int steps = 2)
        {
            var t = new Trainer(Tiny, o, train);
            for (int s = 0; s < steps; s++) t.TrainStep();
            return WeightFileWriter.Serialize(t.Model.ToWeights(WeightDType.Q8_0, Trainer.ProvenanceOf(o, 2, averaged: false), trained: true));
        }
        byte[] mine = Export(Horizon()), theirs = Export(Pass2());
        Assert.NotEqual(mine, theirs);
        Assert.True(HorizonFork.Compare(mine, theirs, Horizon(), Pass2(), 2, averaged: false).Equal);
        Assert.False(HorizonFork.Compare(mine, Export(Pass2() with { BatchSize = 3 }), Horizon(), Pass2(), 2, averaged: false).Equal);
        Assert.Throws<DataException>(() => HorizonFork.Compare(mine, Export(Pass2(seed: 2027)), Horizon(), Pass2(), 2, averaged: false));
        Assert.Throws<DataException>(() => HorizonFork.Compare(mine, theirs, Horizon(), Pass2(), 2, averaged: true));
    }

    [Fact]
    public void TheCommandLineTrainsAHorizonRunChecksItsForkAndNeverScoresIt()
    {
        string root = TempDir("horizon-cli");
        try
        {
            (int Code, string Out, string Err) Run(params string[] args)
            {
                var o = new StringWriter();
                var e = new StringWriter();
                int code = CliApp.Run(args, o, e);
                return (code, o.ToString(), e.ToString());
            }
            string run = Path.Combine(root, "A0-s2026"), pass2 = Path.Combine(root, "pass2");
            string[] Train(params string[] more) =>
                [.. new[] { "train", "--arm", "A0", "--out", run, "--config", "tiny", "--threads", "1", "--dir", DatasetFixture.Directory, "--schedule", "horizon" }, .. more];
            Assert.Equal(2, Run(Train("--steps", "2600", "--for", "1")).Code);
            Assert.Equal(2, Run(Train("--exports", "10", "--for", "1")).Code);
            Assert.Equal(2, Run("train", "--arm", "A0", "--out", run, "--config", "tiny", "--steps", "6", "--schedule", "weekly").Code);
            // A finished horizon run (Tiny can't take a step of the full data): its kept states must be there.
            var finished = new TrainerOptions
            {
                Arm = Arm.A0, Seed = 2026, Steps = 3900, Threads = 1, Manifest = DataManifest.ShortHash(f.CommittedManifest), Schedule = TrainingSchedule.Horizon,
            };
            byte[] state = TrainingCheckpoint.Serialize(new Trainer(TrainableModel.Synthetic(Tiny, 2026), finished, Short(1), optimizer: null, average: null, step: 3900));
            Directory.CreateDirectory(run);
            File.WriteAllBytes(Path.Combine(run, TrainingRun.CheckpointFile), state);
            Assert.Equal(1, Run(Train("--eval-sample", "2")).Code);
            foreach (long kept in TrainingPlan.KeptSteps(TrainingSchedule.Horizon)) File.WriteAllBytes(Path.Combine(run, TrainingRun.KeptFile(kept)), state);
            Assert.Equal(1, Run("train", "--arm", "A0", "--out", run, "--config", "tiny", "--threads", "1", "--dir", DatasetFixture.Directory, "--steps", "3900").Code);
            var (code, output, err) = Run(Train("--steps", "3900", "--eval-sample", "2"));
            Assert.True(code == 0, err);
            var summary = JsonNode.Parse(output[output.IndexOf('{')..])!;
            Assert.Equal((3900L, "horizon"), (summary["planned_steps"]!.GetValue<long>(), summary["schedule"]!.GetValue<string>()));
            var score = Run("score", "--run", run);
            Assert.Equal(1, score.Code);
            Assert.Contains("fractional runs only", score.Err);

            // The fork check: the same weights under each run's provenance agree; one changed export at 1,820 doesn't.
            var horizon = Horizon(Arm.A0);
            var p2 = Pass2(Arm.A0);
            var model = TrainableModel.Synthetic(Tiny, 7);
            Directory.CreateDirectory(pass2);
            foreach (long step in HorizonFork.Steps)
                foreach (bool averaged in new[] { false, true })
                {
                    string name = CheckpointSchedule.Name(step, averaged) + ".dwt";
                    WeightFileWriter.Write(model.ToWeights(WeightDType.Q8_0, Trainer.ProvenanceOf(horizon, step, averaged), trained: true), Path.Combine(run, name));
                    WeightFileWriter.Write(model.ToWeights(WeightDType.Q8_0, Trainer.ProvenanceOf(p2, step, averaged), trained: true), Path.Combine(pass2, name));
                }
            void Summary(bool finished, long steps) => File.WriteAllText(Path.Combine(pass2, TrainingRun.SummaryFile),
                $$"""{"arm": "A0", "seed": 2026, "planned_steps": {{steps}}, "finished": {{(finished ? "true" : "false")}}, "data_manifest": "{{Manifest}}"}""", Encoding.UTF8);
            Summary(finished: true, steps: 2600);
            var check = Run("horizon-check", "--run", run, "--pass2", pass2);
            Assert.True(check.Code == 0, check.Err + check.Out);
            var report = JsonNode.Parse(check.Out)!;
            Assert.True(report["equal"]!.GetValue<bool>());
            Assert.Equal(14, report["compared"]!.AsArray().Count);

            Summary(finished: false, steps: 2600);
            Assert.Equal(1, Run("horizon-check", "--run", run, "--pass2", pass2).Code);
            Summary(finished: true, steps: 3900);
            Assert.Equal(1, Run("horizon-check", "--run", run, "--pass2", pass2).Code);
            Summary(finished: true, steps: 2600);
            Assert.Equal(1, Run("horizon-check", "--run", pass2, "--pass2", run).Code);

            var other = TrainableModel.Synthetic(Tiny, 8);
            WeightFileWriter.Write(other.ToWeights(WeightDType.Q8_0, Trainer.ProvenanceOf(horizon, 1820, false), trained: true), Path.Combine(run, "step-01820-raw.dwt"));
            check = Run("horizon-check", "--run", run, "--pass2", pass2);
            Assert.Equal(1, check.Code);
            report = JsonNode.Parse(check.Out)!;
            Assert.False(report["equal"]!.GetValue<bool>());
            Assert.Equal(["step-01820-raw"], report["compared"]!.AsArray().Where(c => !c!["equal"]!.GetValue<bool>())
                .Select(c => CheckpointSchedule.Name(c!["step"]!.GetValue<long>(), c["weights"]!.GetValue<string>() == "avg")));
            File.Delete(Path.Combine(pass2, "step-00260-avg.dwt"));
            Assert.Equal(1, Run("horizon-check", "--run", run, "--pass2", pass2).Code);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
