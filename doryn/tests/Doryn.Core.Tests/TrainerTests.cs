using Doryn.Model;
using Doryn.Tensors;
using Doryn.Training;
using Doryn.Weights;
using Xunit;

namespace Doryn.Tests;

/// <summary>
/// T4's trainer (PATHWAY.md §5, §6): the schedules, the batches, the weight average, one seed one hash on any thread
/// count, a resumed run equal to an uninterrupted one, and the Q8_0 export.
/// </summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class TrainerTests(DatasetFixture f) : IClassFixture<DatasetFixture>
{
    private static readonly ModelConfig Tiny = ModelConfig.Tiny with { WeightType = WeightDType.F32 };

    /// <summary>Training examples short enough for Tiny's 256 positions as A1 sequences, a few of each category.</summary>
    private List<Example> Short(int perCategory) =>
        [.. Enum.GetValues<Category>().SelectMany(c => f.Data.Train
            .Where(e => e.Category == c && TrainingPlan.Sequence(Arm.A1, 0, e).Length <= 200)
            .Take(perCategory))];

    private TrainerOptions Options(Arm arm = Arm.A1, ulong seed = 2026, long steps = 6, int threads = 1, float decay = TrainingPlan.AverageDecay) =>
        new() { Arm = arm, Seed = seed, Steps = steps, BatchSize = 4, Threads = threads, AverageDecay = decay, Manifest = "0123456789abcdef" };

    [Fact]
    public void TheLearningRateHoldsThenFallsAndNeverRises()
    {
        const long n = 1000;
        var rates = Enumerable.Range(0, (int)n).Select(s => TrainingPlan.LearningRate(s, n)).ToList();
        Assert.All(rates.Take(700), r => Assert.Equal(1e-3f, r));
        Assert.Equal(1e-4f, rates[^1]);
        for (int s = 1; s < n; s++) Assert.True(rates[s] <= rates[s - 1], $"step {s} rises");
        Assert.True(rates[850] < 1e-3f && rates[850] > 1e-4f);
        Assert.Equal(1e-3f, TrainingPlan.LearningRate(0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => TrainingPlan.LearningRate(n, n));

        // Adam refuses a schedule that would rise, so a broken schedule can't train quietly.
        var adam = new AdamOptimizer(4, TrainingPlan.LearningRate(999, n));
        Assert.Throws<InvalidOperationException>(() => adam.LearningRate = TrainingPlan.LearningRate(0, n));
    }

    [Fact]
    public void A2sStagesTakeFortyTwentyTwentyTwenty()
    {
        const long n = 100;
        var stages = Enumerable.Range(0, (int)n).Select(s => TrainingPlan.Stage(Arm.A2, s, n)).ToList();
        Assert.Equal([40, 20, 20, 20], Enumerable.Range(0, 4).Select(k => stages.Count(s => s == k)));
        Assert.Equal(stages.Order(), stages);
        Assert.All(Enumerable.Range(0, (int)n), s => Assert.Equal(0, TrainingPlan.Stage(Arm.A1, s, n)));
        Assert.Equal([1, 2, 4, 6], Enumerable.Range(0, 4).Select(TrainingPlan.ThoughtSteps));

        var e = f.Data.Train.First(x => x.Category == Category.P && x.Trace.Split('\n').Length == 3);
        Assert.Equal(TrainingPlan.Sequence(Arm.A1, 0, e).Tokens, TrainingPlan.Sequence(Arm.A2, 0, e).Tokens);
        var last = TrainingPlan.Sequence(Arm.A2, 3, e);
        Assert.Equal(TrainingPlan.Sequence(Arm.A0, 0, e).Tokens, last.Tokens);
        Assert.Equal(6, last.ThoughtSteps);
        Assert.Equal(2, TrainingPlan.Sequence(Arm.A2, 1, e).ThoughtSteps);
    }

    [Fact]
    public void BatchesDependOnTheSeedAndStepAndKeepSeventyTwentyTen()
    {
        var a = new BatchSampler(f.Data.Train, 2026);
        var b = new BatchSampler(f.Data.Train, 2026);
        var other = new BatchSampler(f.Data.Train, 2027);
        Assert.Equal(a.Batch(17).Select(e => e.Id), b.Batch(17).Select(e => e.Id));
        Assert.NotEqual(a.Batch(17).Select(e => e.Id), a.Batch(18).Select(e => e.Id));
        Assert.NotEqual(a.Batch(17).Select(e => e.Id), other.Batch(17).Select(e => e.Id));

        var counts = new int[3];
        for (int step = 0; step < 2000; step++)
            foreach (var e in a.Batch(step)) counts[(int)e.Category]++;
        double total = counts.Sum();
        Assert.InRange(counts[0] / total, 0.69, 0.71);
        Assert.InRange(counts[1] / total, 0.19, 0.21);
        Assert.InRange(counts[2] / total, 0.09, 0.11);
        Assert.Throws<ArgumentException>(() => new BatchSampler(f.Data.Validation, 2026));
    }

    [Fact]
    public void TheWeightAverageIsBiasCorrected()
    {
        var constant = new WeightAverage(3, 0.999f);
        for (int t = 0; t < 5; t++) constant.Update([1.5f, -2f, 0.25f]);
        var into = new float[3];
        constant.Average(into);
        Assert.Equal([1.5f, -2f, 0.25f], into.Select(x => MathF.Round(x, 5, MidpointRounding.AwayFromZero)));

        var last = new WeightAverage(2, 0f);
        last.Update([1f, 2f]);
        last.Update([3f, -4f]);
        last.Average(into.AsSpan(0, 2));
        Assert.Equal([3f, -4f], into.Take(2));

        // ŵ_t = Σ d^{t−i} (1 − d) w_i / (1 − dᵗ), step by step.
        var avg = new WeightAverage(1, 0.9f);
        var ws = new[] { 1f, 5f, -2f, 7f };
        for (int t = 1; t <= ws.Length; t++)
        {
            avg.Update([ws[t - 1]]);
            double num = 0;
            for (int i = 1; i <= t; i++) num += Math.Pow(0.9, t - i) * 0.1 * ws[i - 1];
            avg.Average(into.AsSpan(0, 1));
            Assert.Equal(num / (1 - Math.Pow(0.9, t)), into[0], 4);
        }
        Assert.Throws<InvalidOperationException>(() => new WeightAverage(1, 0.5f).Average(into.AsSpan(0, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WeightAverage(1, 1f));
    }

    [Fact]
    public void OneSeedGivesOneHashOnAnyThreadCount()
    {
        var train = Short(4);
        string Run(int threads, ulong seed)
        {
            var t = new Trainer(Tiny, Options(seed: seed, steps: 3, threads: threads), train);
            while (!t.Finished) t.TrainStep();
            return Trainer.Hash(t.Model.Parameters);
        }
        string one = Run(1, 2026);
        Assert.Equal(one, Run(1, 2026));
        Assert.Equal(one, Run(3, 2026));
        Assert.NotEqual(one, Run(1, 2027));
    }

    /// <summary>
    /// B-19: a tiny seeded run of each arm keeps pinned bits. The tests around this one compare runs with each other
    /// on one machine; only a pin compares machines, and gate 6 checks it again without intrinsics, so CI's arm64 job
    /// checks that arm64 trains to x64's bits. Five steps take A2 through all four stages, so the pin spans latent
    /// thought's backward pass. A change to the training arithmetic changes these pins on purpose, as with every pin
    /// in Golden.
    /// </summary>
    [Fact]
    public void ATinySeededRunOfEachArmKeepsItsPinnedBits()
    {
        Assert.Equal([0, 0, 1, 2, 3], Enumerable.Range(0, 5).Select(s => TrainingPlan.Stage(Arm.A2, s, 5)));
        var train = Short(4);
        string Run(Arm arm)
        {
            var t = new Trainer(Tiny, Options(arm: arm, steps: 5), train);
            while (!t.Finished) t.TrainStep();
            var hash = new Fnv64();
            hash.Add(t.Model.Parameters);
            hash.Add(t.AveragedModel().Parameters);
            return hash.Value.ToString("x16");
        }
        Assert.Equal((Golden.TrainA0, Golden.TrainA1, Golden.TrainA2, Golden.TrainA2O, Golden.TrainA2One),
                     (Run(Arm.A0), Run(Arm.A1), Run(Arm.A2), Run(Arm.A2O), Run(Arm.A2One)));
    }

    [Fact]
    public void AResumedRunEqualsAnUninterruptedOne()
    {
        var train = Short(4);
        var whole = new Trainer(Tiny, Options(arm: Arm.A2, steps: 5), train);
        while (!whole.Finished) whole.TrainStep();

        var first = new Trainer(Tiny, Options(arm: Arm.A2, steps: 5), train);
        first.TrainStep();
        first.TrainStep();
        var resumed = TrainingCheckpoint.Deserialize(TrainingCheckpoint.Serialize(first), train, threads: 2);
        Assert.Equal(2, resumed.Step);
        while (!resumed.Finished) resumed.TrainStep();

        // Parameters, moments, average and every setting: the whole state, byte for byte. The averaged weights too: they
        // also need dᵗ, which a checkpoint that dropped it would write the same wrong way twice.
        Assert.Equal(TrainingCheckpoint.Serialize(whole), TrainingCheckpoint.Serialize(resumed));
        Assert.Equal(Trainer.Hash(whole.AveragedModel().Parameters), Trainer.Hash(resumed.AveragedModel().Parameters));

        var bytes = TrainingCheckpoint.Serialize(first);
        bytes[bytes.Length / 2] ^= 1;
        Assert.Throws<InvalidDataException>(() => TrainingCheckpoint.Deserialize(bytes, train, 1));
        Assert.Throws<InvalidOperationException>(() => whole.TrainStep());
    }

    /// <summary>
    /// Pass 2 (PATHWAY_NEXT §7, item 3): a model with format 1.1's τ_r trains toward its own rule, and its checkpoint
    /// carries τ_r, so a resumed run is the same run. Without τ_r the checkpoint keeps version 1's bytes.
    /// </summary>
    [Fact]
    public void ATauModelTrainsTowardItsRuleAndItsCheckpointCarriesTau()
    {
        var train = Short(4);
        // τ_r = 0.5 sits above later iterations' r_t on the synthetic weights, so some targets are 1; δ ≤ τ_δ = 0 never holds.
        var tau = Tiny with { ConvergenceEpsilon = 0f, RelativeConvergence = 0.5f };
        var off = Tiny with { ConvergenceEpsilon = 0f };
        (Trainer Trainer, int Positives) Run(ModelConfig config, int steps = 5)
        {
            var t = new Trainer(config, Options(arm: Arm.A2, steps: 5), train);
            int positives = 0;
            for (int k = 0; k < steps; k++) positives += t.TrainStep().Loss.HaltPositives;
            return (t, positives);
        }
        var (withTau, positives) = Run(tau);
        var (without, none) = Run(off);
        Assert.True(positives > 0);
        Assert.Equal(0, none);
        // The targets reach only the halting head (gate 6's detachment test), and they change it.
        Assert.NotEqual(Trainer.Hash(without.Model.Parameters), Trainer.Hash(withTau.Model.Parameters));

        // Version 2 with τ_r, version 1 without it; a τ_r run resumes to the same bytes and the same config.
        var first = Run(tau, steps: 2).Trainer;
        var bytes = TrainingCheckpoint.Serialize(first);
        Assert.Equal((2u, 1u), (BitConverter.ToUInt32(bytes, 8), BitConverter.ToUInt32(TrainingCheckpoint.Serialize(Run(off, 2).Trainer), 8)));
        Assert.Equal((2u, 1u, 1u), (TrainingCheckpoint.VersionFor(tau), TrainingCheckpoint.VersionFor(off), TrainingCheckpoint.VersionFor(Tiny)));
        var resumed = TrainingCheckpoint.Deserialize(bytes, train, threads: 2);
        Assert.Equal(tau, resumed.Model.Config);
        while (!resumed.Finished) resumed.TrainStep();
        Assert.Equal(TrainingCheckpoint.Serialize(withTau), TrainingCheckpoint.Serialize(resumed));

        // τ_r and the request view follow the config's four floats: 8 + 4 + 1 + 8 + 8 + 4 + 4 + 4 + (1 + 16) + 13·4 + 4·4.
        const int At = 126;
        Assert.Equal((0.5f, 0u), (BitConverter.ToSingle(bytes, At), BitConverter.ToUInt32(bytes, At + 4)));
        byte[] Patched(int offset, byte[] value)
        {
            var b = (byte[])bytes.Clone();
            value.CopyTo(b, offset);
            BitConverter.GetBytes(Crc32C.Compute(b.AsSpan(0, b.Length - 4))).CopyTo(b, b.Length - 4);
            return b;
        }
        string Refused(byte[] b) => Assert.Throws<InvalidDataException>(() => TrainingCheckpoint.Deserialize(b, train, 1)).Message;
        Assert.Equal("checkpoint version 4; this build reads 1 to 3", Refused(Patched(8, BitConverter.GetBytes(4u))));
        Assert.Equal("checkpoint version 0; this build reads 1 to 3", Refused(Patched(8, BitConverter.GetBytes(0u))));
        // Version 3 is Tier 4's horizon schedule (HorizonTests): a fractional run's file relabelled 3 is refused.
        Assert.Contains("version 3 holds the horizon schedule", Refused(Patched(8, BitConverter.GetBytes(3u))));
        Assert.Contains("version 1 holds", Refused(Patched(At, BitConverter.GetBytes(0f))));
        Assert.Contains("relative_convergence", Refused(Patched(At, BitConverter.GetBytes(1f))));
        Assert.Contains("request_view 3 ", Refused(Patched(At + 4, BitConverter.GetBytes(3u))));
        Assert.Contains("request_view 4294967295 ", Refused(Patched(At + 4, BitConverter.GetBytes(uint.MaxValue))));
        Assert.Equal(0.25f, TrainingCheckpoint.Deserialize(Patched(At, BitConverter.GetBytes(0.25f)), train, 1).Model.Config.RelativeConvergence);
        var view1 = Patched(At + 4, BitConverter.GetBytes(1u));
        Assert.Contains("reads request view 1, and ", Refused(view1));
        Assert.Equal(1, TrainingCheckpoint.Deserialize(view1, [.. train.Select(e => f.Generator.InView(e, 1))], 1).Model.Config.RequestView);
        var view2 = Patched(At + 4, BitConverter.GetBytes(2u));
        Assert.Contains("reads request view 2, and ", Refused(view2));
        Assert.Contains("reads request view 2, and ", Assert.Throws<InvalidDataException>(
            () => TrainingCheckpoint.Deserialize(view2, [.. train.Select(e => f.Generator.InView(e, 1))], 1)).Message);
        Assert.Equal(2, TrainingCheckpoint.Deserialize(view2, [.. train.Select(e => f.Generator.InView(e, 2))], 1).Model.Config.RequestView);
    }

    /// <summary>
    /// Pass 2 (PATHWAY_NEXT §7, item 4): A2-O is A2 with Adam reset at the first step of each of stages 1, 2 and 3, and
    /// nothing else. Its stages, sequences, decoding and export schedule are A2's; no other arm resets, and no run
    /// resets at its first step. T2b's matrix tooling keeps T2b's three arms.
    /// </summary>
    [Fact]
    public void A2OIsA2WithAdamResetAtTheFirstStepOfStagesOneTwoAndThree()
    {
        const long n = 100;
        var steps = Enumerable.Range(0, (int)n).Select(s => (long)s).ToList();
        Assert.Equal([40L, 60L, 80L], steps.Where(s => TrainingPlan.ResetsOptimizer(Arm.A2O, s, n)));
        foreach (var arm in TrainingPlan.T2bArms) Assert.DoesNotContain(steps, s => TrainingPlan.ResetsOptimizer(arm, s, n));
        Assert.Equal([2L, 3L, 4L], steps.Take(5).Where(s => TrainingPlan.ResetsOptimizer(Arm.A2O, s, 5)));
        Assert.False(TrainingPlan.ResetsOptimizer(Arm.A2O, 0, 1));
        Assert.Equal(steps.Select(s => TrainingPlan.Stage(Arm.A2, s, n)), steps.Select(s => TrainingPlan.Stage(Arm.A2O, s, n)));
        Assert.Equal(steps.Select(s => CheckpointSchedule.Guarded(Arm.A2, s, n)), steps.Select(s => CheckpointSchedule.Guarded(Arm.A2O, s, n)));

        var e = f.Data.Train.First(x => x.Category == Category.P && x.Trace.Split('\n').Length == 3);
        for (int stage = 0; stage < 4; stage++)
        {
            var (a2, a2o) = (TrainingPlan.Sequence(Arm.A2, stage, e), TrainingPlan.Sequence(Arm.A2O, stage, e));
            Assert.Equal(a2.Tokens, a2o.Tokens);
            Assert.Equal(a2.ThoughtSteps, a2o.ThoughtSteps);
            Assert.Equal(PlanEvaluation.Request(Arm.A2, stage, e, masked: true), PlanEvaluation.Request(Arm.A2O, stage, e, masked: true));
        }
        Assert.Equal(["A0", "A1", "A2", "A2-O", "A2-1"], Enum.GetValues<Arm>().Select(TrainingPlan.Name));
        Assert.Equal([false, false, true, true, true], Enum.GetValues<Arm>().Select(TrainingPlan.Curriculum));
        Assert.Equal([Arm.A0, Arm.A1, Arm.A2], TrainingPlan.T2bArms);
    }

    /// <summary>
    /// Pass 2 (PATHWAY §12, 2026-12-13): A2-1 is A2's recipe in every point but one: exactly one core iteration at
    /// &lt;|bot|&gt; at every stage, in training and in decoding. Its stages, dropped lines and modes are A2's; it never
    /// resets Adam, the halting guard never applies to it (one iteration can't stop early), and it is the one arm that
    /// doesn't ship. A checkpoint records it as arm 4 and resumes as A2-1, bit for bit.
    /// </summary>
    [Fact]
    public void A2OneIsA2WithOneCoreIterationAtEveryStage()
    {
        const long n = 100;
        var steps = Enumerable.Range(0, (int)n).Select(s => (long)s).ToList();
        Assert.Equal(steps.Select(s => TrainingPlan.Stage(Arm.A2, s, n)), steps.Select(s => TrainingPlan.Stage(Arm.A2One, s, n)));
        Assert.DoesNotContain(steps, s => TrainingPlan.ResetsOptimizer(Arm.A2One, s, n));
        Assert.DoesNotContain(steps, s => CheckpointSchedule.Guarded(Arm.A2One, s, n));
        Assert.Equal(steps.Select(s => CheckpointSchedule.Stage(Arm.A2, s, n) == 3), steps.Select(s => CheckpointSchedule.Guarded(Arm.A2, s, n)));

        int[] stages = [0, 1, 2, 3];
        Assert.Equal([1, 2, 4, 6], stages.Select(s => TrainingPlan.Iterations(Arm.A2, s)));
        Assert.Equal([1, 2, 4, 6], stages.Select(s => TrainingPlan.Iterations(Arm.A2O, s)));
        foreach (var arm in new[] { Arm.A0, Arm.A1, Arm.A2One })
            Assert.Equal([1, 1, 1, 1], stages.Select(s => TrainingPlan.Iterations(arm, s)));
        Assert.Equal([(1, 1), (2, 2), (4, 4), (1, 6)], stages.Select(s => TrainingPlan.DecodeIterations(Arm.A2, s)));
        Assert.Equal([(1, 1), (1, 1), (1, 1), (1, 1)], stages.Select(s => TrainingPlan.DecodeIterations(Arm.A2One, s)));

        var e = f.Data.Train.First(x => x.Category == Category.P && x.Trace.Split('\n').Length == 3);
        foreach (int stage in stages)
        {
            var (a2, one) = (TrainingPlan.Sequence(Arm.A2, stage, e), TrainingPlan.Sequence(Arm.A2One, stage, e));
            Assert.Equal(a2.Tokens, one.Tokens);
            Assert.Equal(a2.Scored, one.Scored);
            Assert.Equal((a2.ThoughtPosition, 1), (one.ThoughtPosition, one.ThoughtSteps));
            var request = PlanEvaluation.Request(Arm.A2One, stage, e, masked: true);
            Assert.Equal(PlanEvaluation.Request(Arm.A2, stage, e, masked: true) with { MinThoughtSteps = 1, MaxThoughtSteps = 1 }, request);
            Assert.Equal(stage < 3 ? GenerationMode.TracePlan : GenerationMode.Plan, request.Mode);
        }
        Assert.Equal([true, true, true, true, false], Enum.GetValues<Arm>().Select(TrainingPlan.Ships));
        Assert.Equal([Arm.A0, Arm.A2, Arm.A2O, Arm.A2One], TrainingPlan.Pass2Arms);

        var train = Short(4);
        var whole = new Trainer(Tiny, Options(arm: Arm.A2One, steps: 5), train);
        while (!whole.Finished) Assert.False(whole.TrainStep().OptimizerReset);
        var end = TrainingCheckpoint.Serialize(whole);
        var first = new Trainer(Tiny, Options(arm: Arm.A2One, steps: 5), train);
        for (int s = 0; s < 3; s++) first.TrainStep();
        var bytes = TrainingCheckpoint.Serialize(first);
        Assert.Equal(4, bytes[12]);
        var resumed = TrainingCheckpoint.Deserialize(bytes, train, threads: 2);
        Assert.Equal((Arm.A2One, 3L), (resumed.Options.Arm, resumed.Step));
        while (!resumed.Finished) resumed.TrainStep();
        Assert.Equal(end, TrainingCheckpoint.Serialize(resumed));

        // Arm 5 doesn't exist: a checkpoint that names it is refused, even with a good checksum.
        bytes[12] = 5;
        BitConverter.GetBytes(Crc32C.Compute(bytes.AsSpan(0, bytes.Length - 4))).CopyTo(bytes, bytes.Length - 4);
        Assert.Contains("unknown arm 5", Assert.Throws<InvalidDataException>(() => TrainingCheckpoint.Deserialize(bytes, train, threads: 1)).Message);
    }

    /// <summary>
    /// Pass 2 (PATHWAY_NEXT §7, item 4): A2-O's reset step is a fresh optimizer's first step on the same weights, bit for
    /// bit, and a run interrupted before, at or between its stage boundaries resumes to the same bytes. Before its first
    /// reset an A2-O run is an A2 run.
    /// </summary>
    [Fact]
    public void A2OsResetIsAFreshOptimizerAndARunResumesAcrossIt()
    {
        var train = Short(4);
        var whole = new Trainer(Tiny, Options(arm: Arm.A2O, steps: 5), train);
        var resets = new List<bool>();
        while (!whole.Finished) resets.Add(whole.TrainStep().OptimizerReset);
        Assert.Equal([false, false, true, true, true], resets);
        Assert.Equal(1, whole.Optimizer.Step);
        var end = TrainingCheckpoint.Serialize(whole);

        for (int k = 1; k < 5; k++)
        {
            var first = new Trainer(Tiny, Options(arm: Arm.A2O, steps: 5), train);
            for (int s = 0; s < k; s++) first.TrainStep();
            var resumed = TrainingCheckpoint.Deserialize(TrainingCheckpoint.Serialize(first), train, threads: 2);
            Assert.Equal((Arm.A2O, (long)k), (resumed.Options.Arm, resumed.Step));
            while (!resumed.Finished) resumed.TrainStep();
            Assert.Equal(end, TrainingCheckpoint.Serialize(resumed));
        }

        // The arm is byte 12 (after the magic and the version); retagged, two checkpoints compare as states.
        static byte[] As(Arm arm, byte[] bytes)
        {
            var b = (byte[])bytes.Clone();
            b[12] = (byte)arm;
            BitConverter.GetBytes(Crc32C.Compute(b.AsSpan(0, b.Length - 4))).CopyTo(b, b.Length - 4);
            return b;
        }
        var a2o = new Trainer(Tiny, Options(arm: Arm.A2O, steps: 5), train);
        var a2 = new Trainer(Tiny, Options(arm: Arm.A2, steps: 5), train);
        for (int s = 0; s < 2; s++) Assert.Equal(a2.TrainStep().Loss, a2o.TrainStep().Loss);
        var before = TrainingCheckpoint.Serialize(a2o);
        Assert.Equal(before, As(Arm.A2O, TrainingCheckpoint.Serialize(a2)));
        Assert.Equal((byte)Arm.A2O, before[12]);

        // Step 2 by hand: A2 continues from A2-O's state with a new optimizer at step 2's rate and takes the same step.
        var state = TrainingCheckpoint.Deserialize(As(Arm.A2, before), train, threads: 1);
        var options = state.Options;
        var fresh = new Trainer(state.Model, options, train,
                                new AdamOptimizer(state.Model.Layout.Count, TrainingPlan.LearningRate(2, options.Steps)) { ClipNorm = TrainingPlan.ClipNorm },
                                state.Average, 2);
        var reset = a2o.TrainStep();
        var plain = fresh.TrainStep();
        Assert.Equal((true, false, 1L), (reset.OptimizerReset, plain.OptimizerReset, a2o.Optimizer.Step));
        Assert.Equal((plain.Loss, plain.GradientNorm, plain.LearningRate), (reset.Loss, reset.GradientNorm, reset.LearningRate));
        Assert.Equal(TrainingCheckpoint.Serialize(a2o), As(Arm.A2O, TrainingCheckpoint.Serialize(fresh)));
    }

    [Fact]
    public void TheAverageFollowsTheLiveWeights()
    {
        // d = 0 averages to the last step's weights exactly.
        var t = new Trainer(Tiny, Options(steps: 2, decay: 0f), Short(2));
        t.TrainStep();
        t.TrainStep();
        Assert.Equal(Trainer.Hash(t.Model.Parameters), Trainer.Hash(t.AveragedModel().Parameters));
        Assert.Equal(2, t.Average.Steps);
        Assert.Equal(2, t.Optimizer.Step);
    }

    [Fact]
    public void TheLossFallsOnARepeatedBatch()
    {
        // Three examples, one per category, drawn again and again: the model must fit them.
        var t = new Trainer(Tiny, Options(steps: 40), Short(1));
        var first = t.TrainStep();
        StepReport last = first;
        while (!t.Finished) last = t.TrainStep();
        Assert.True(last.Loss.TokenLoss < 0.5 * first.Loss.TokenLoss, $"{first.Loss.TokenLoss} → {last.Loss.TokenLoss}");
        Assert.Equal(1e-4f, last.LearningRate);
    }

    [Fact]
    public void TheQ8ExportIsTheTrainedModelWithinQuantization()
    {
        var t = new Trainer(Tiny, Options(steps: 2), Short(2));
        t.TrainStep();
        t.TrainStep();
        var weights = t.Model.ToWeights(WeightDType.Q8_0, t.Provenance(averaged: false), trained: true);
        using var file = WeightFile.FromBytes(WeightFileWriter.Serialize(weights));
        Assert.True(file.Weights.Trained);
        Assert.Equal("A1 s2026 t2/2 m0123456789abcdef raw", file.Weights.Provenance);
        var back = TrainableModel.FromWeights(file.Weights);
        Assert.Equal(t.Model.Layout.Count, back.Layout.Count);
        var layout = t.Model.Layout;
        for (int i = 0; i < layout.Specs.Count; i++)
        {
            var spec = layout.Specs[i];
            var live = t.Model.Parameters.AsSpan(layout.Offsets[i], (int)spec.Elements);
            var exported = back.Parameters.AsSpan(layout.Offsets[i], (int)spec.Elements);
            for (int j = 0; j < live.Length; j += Q8_0Block)
            {
                int n = Math.Min(Q8_0Block, live.Length - j);
                float max = 0;
                for (int k = 0; k < n; k++) max = Math.Max(max, Math.Abs(live[j + k]));
                for (int k = 0; k < n; k++)
                {
                    float bound = spec.IsWeightMatrix ? max / 127f * 0.5001f + 1e-7f : 0f;
                    Assert.True(Math.Abs(live[j + k] - exported[j + k]) <= bound, $"{spec.Name}[{j + k}]");
                }
            }
        }
        // Tiny has 256 positions: the shipped budgets (256 trace bytes, 512 JSON bytes) fit only Small's 1,024.
        var request = PlanEvaluation.Request(Arm.A1, 0, Short(1)[0], masked: true) with { MaxTraceBytes = 16, MaxNewTokens = 48 };
        var r = new Generator(new RecurrentModel(file.Weights)).Generate(request);
        Assert.Equal(StopReason.JsonComplete, r.Stop);
    }

    [Fact]
    public void EachArmDecodesAsItTrained()
    {
        var e = Short(1)[0];
        var a0 = PlanEvaluation.Request(Arm.A0, 0, e, masked: true);
        Assert.Equal((GenerationMode.Plan, 1, 1, true), (a0.Mode, a0.MaxThoughtSteps, a0.MinThoughtSteps, a0.MaskJson));
        var a1 = PlanEvaluation.Request(Arm.A1, 0, e, masked: false);
        Assert.Equal((GenerationMode.TracePlan, 1, 1, false, 256), (a1.Mode, a1.MaxThoughtSteps, a1.MinThoughtSteps, a1.MaskJson, a1.MaxTraceBytes));
        var a2 = PlanEvaluation.Request(Arm.A2, 2, e, masked: true);
        Assert.Equal((GenerationMode.TracePlan, 4, 4), (a2.Mode, a2.MaxThoughtSteps, a2.MinThoughtSteps));
        var shipped = PlanEvaluation.Request(Arm.A2, 3, e, masked: true);
        Assert.Equal((GenerationMode.Plan, 6, 1), (shipped.Mode, shipped.MaxThoughtSteps, shipped.MinThoughtSteps));
        Assert.All(new[] { a0, a1, a2, shipped }, r => Assert.Equal((0f, 512, e.Request), (r.Temperature, r.MaxNewTokens, r.Prompt)));
    }

    [Fact]
    public void TheSchemaMaskReachesOnlyTheMaskedDecodesThatAskForIt()
    {
        var e = Short(1)[0];
        var schema = PlanSchema.AdHoc(Doryn.Automation.Actions.ActionRegistry.Default());
        var registered = PlanEvaluation.Request(Arm.A0, 0, e, masked: true);
        Assert.Equal((null, true), (registered.Schema, registered.BatchedPrefill));
        var opted = PlanEvaluation.Request(Arm.A2, 3, e, masked: true, schema, batchedPrefill: false);
        Assert.Same(schema, opted.Schema);
        Assert.False(opted.BatchedPrefill);
        Assert.Null(PlanEvaluation.Request(Arm.A1, 0, e, masked: false, schema).Schema);
    }

    private const int Q8_0Block = Doryn.Tensors.Q8_0.BlockSize;
}
