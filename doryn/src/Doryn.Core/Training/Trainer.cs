using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Doryn.Model;

namespace Doryn.Training;

/// <summary>What one optimizer step did.</summary>
/// <param name="Step">The 0-based step just taken.</param>
/// <param name="Stage">A2's curriculum stage at that step (0 for A0 and A1).</param>
/// <param name="LearningRate">The rate the step used.</param>
/// <param name="Loss">The batch's mean losses and counts.</param>
/// <param name="GradientNorm">The gradient's L2 norm before clipping.</param>
/// <param name="Seconds">Wall time of the step: the gradient, the update and the average.</param>
/// <param name="Tokens">Positions run forward and backward (every token of every sequence, thought iterations counted once).</param>
/// <param name="OptimizerReset">Whether the step began by resetting Adam (A2-O, <see cref="TrainingPlan.ResetsOptimizer"/>).</param>
public readonly record struct StepReport(long Step, int Stage, float LearningRate, BatchLoss Loss, double GradientNorm, double Seconds, int Tokens,
                                         bool OptimizerReset);

/// <summary>The settings of one training run (PATHWAY.md §5, §6). Everything but the threads is part of the run's identity.</summary>
public sealed record TrainerOptions
{
    /// <summary>The arm.</summary>
    public required Arm Arm { get; init; }

    /// <summary>The seed: the synthetic initialiser's and the batch order's.</summary>
    public required ulong Seed { get; init; }

    /// <summary>N, the run's optimizer steps: the fractional schedule's rate and A2's stages are fractions of it.</summary>
    public required long Steps { get; init; }

    /// <summary>The schedule (PATHWAY §12): the fractional one of T2b and Pass 2 unless a run names another.</summary>
    public TrainingSchedule Schedule { get; init; } = TrainingSchedule.Fractional;

    /// <summary>Sequences per step.</summary>
    public int BatchSize { get; init; } = TrainingPlan.BatchSize;

    /// <summary>λ, the halting head's loss weight.</summary>
    public float HaltLambda { get; init; } = TrainingPlan.HaltLambda;

    /// <summary>d, the weight average's decay.</summary>
    public float AverageDecay { get; init; } = TrainingPlan.AverageDecay;

    /// <summary>Samples whose gradients run at once. Changes no bit of the result (§5, "Determinism").</summary>
    public int Threads { get; init; } = 1;

    /// <summary>The first 16 hex digits of the data manifest's SHA-256, carried into checkpoints and provenance.</summary>
    public string Manifest { get; init; } = "";
}

/// <summary>
/// One training run (T4): the model in F32, Adam (§5's settings, the moments kept for the whole run), the weight
/// average beside it, and the seeded batches. <see cref="TrainStep"/> takes step <see cref="Step"/>: it draws that
/// step's batch, builds each example's sequence for the arm and stage, sums the per-sample gradients in sample order
/// (<see cref="GradientBatch"/>), sets the scheduled learning rate and updates. A checkpoint
/// (<see cref="TrainingCheckpoint"/>) holds all of this state, so a resumed run takes the same steps bit for bit.
/// </summary>
public sealed class Trainer
{
    private readonly BatchSampler _sampler;
    private readonly GradientBatch _batch;
    private readonly float[] _gradient;

    /// <summary>A fresh run: the shipped synthetic initialiser with the run's seed (§5), zero moments, an empty average.</summary>
    public Trainer(ModelConfig config, TrainerOptions options, IReadOnlyList<Example> train)
        : this(TrainableModel.Synthetic(config, options.Seed), options, train, optimizer: null, average: null, step: 0)
    {
    }

    internal Trainer(TrainableModel model, TrainerOptions options, IReadOnlyList<Example> train, AdamOptimizer? optimizer,
                     WeightAverage? average, long step)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Steps, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.BatchSize, 1);
        if (options.Schedule == TrainingSchedule.Horizon) Horizon.Check(options.Steps);   // also a checkpoint's, whose optimizer is given
        if (step < 0 || step > options.Steps) throw new ArgumentOutOfRangeException(nameof(step));
        if (train.FirstOrDefault(e => e.View != model.Config.RequestView) is { } other)
            throw new ArgumentException($"the model reads request view {model.Config.RequestView}, and {other.Id} is in view {other.View} (DataGenerator.InView)", nameof(train));
        Options = options;
        Model = model;
        Step = step;
        _sampler = new BatchSampler(train, options.Seed);
        _batch = new GradientBatch(model, options.Threads, options.HaltLambda);
        _gradient = new float[model.Layout.Count];
        Optimizer = optimizer ?? new AdamOptimizer(model.Layout.Count, TrainingPlan.LearningRate(options.Schedule, Math.Min(step, options.Steps - 1), options.Steps))
        {
            ClipNorm = TrainingPlan.ClipNorm,
        };
        Average = average ?? new WeightAverage(model.Layout.Count, options.AverageDecay);
    }

    /// <summary>The run's settings.</summary>
    public TrainerOptions Options { get; }

    /// <summary>The live F32 parameters.</summary>
    public TrainableModel Model { get; }

    /// <summary>The optimizer and its moments.</summary>
    public AdamOptimizer Optimizer { get; }

    /// <summary>The weight average, updated after every step.</summary>
    public WeightAverage Average { get; }

    /// <summary>Steps taken: the 0-based index of the next one.</summary>
    public long Step { get; private set; }

    /// <summary>Whether all N steps are taken.</summary>
    public bool Finished => Step >= Options.Steps;

    /// <summary>The batch and sequences of the next step, without taking it.</summary>
    public (Example[] Examples, TrainingSequence[] Sequences, int Stage) NextBatch()
    {
        int stage = TrainingPlan.Stage(Options.Schedule, Options.Arm, Step, Options.Steps);
        var examples = _sampler.Batch(Step, Options.BatchSize);
        return (examples, [.. examples.Select(e => TrainingPlan.Sequence(Options.Arm, stage, e))], stage);
    }

    /// <summary>Takes step <see cref="Step"/>.</summary>
    /// <exception cref="InvalidOperationException">The run is finished.</exception>
    public StepReport TrainStep()
    {
        if (Finished) throw new InvalidOperationException($"the run's {Options.Steps} steps are taken");
        var clock = Stopwatch.StartNew();
        var (_, sequences, stage) = NextBatch();
        var loss = _batch.Compute(sequences, _gradient);
        bool reset = TrainingPlan.ResetsOptimizer(Options.Schedule, Options.Arm, Step, Options.Steps);
        if (reset) Optimizer.Reset();
        float lr = TrainingPlan.LearningRate(Options.Schedule, Step, Options.Steps);
        Optimizer.LearningRate = lr;
        double norm = Optimizer.Apply(Model.Parameters, _gradient);
        Average.Update(Model.Parameters);
        long step = Step++;
        return new StepReport(step, stage, lr, loss, norm, clock.Elapsed.TotalSeconds, sequences.Sum(s => s.Length), reset);
    }

    /// <summary>The averaged parameters as a model of the same layout.</summary>
    public TrainableModel AveragedModel()
    {
        var p = new float[Model.Layout.Count];
        Average.Average(p);
        return new TrainableModel(Model.Layout, p);
    }

    /// <summary>The provenance string of an export (§5): arm, seed, step, manifest, and which weights; at most 64 bytes.</summary>
    public string Provenance(bool averaged) => ProvenanceOf(Options, Step, averaged);

    /// <summary>
    /// The provenance of a run's export after <paramref name="step"/> steps: arm, seed, step of N, the schedule when it
    /// isn't the fractional one (so a fractional run's exports keep their bytes), manifest, and which weights.
    /// </summary>
    public static string ProvenanceOf(TrainerOptions o, long step, bool averaged) =>
        $"{TrainingPlan.Name(o.Arm)} s{o.Seed} t{step}/{o.Steps}"
        + (o.Schedule == TrainingSchedule.Fractional ? "" : " " + TrainingPlan.Name(o.Schedule))
        + $" m{o.Manifest} {(averaged ? "avg" : "raw")}";

    /// <summary>SHA-256 of the raw parameter bits (little-endian floats), the run's fingerprint.</summary>
    public static string Hash(ReadOnlySpan<float> parameters) => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(parameters))).ToLowerInvariant();
}
