using Doryn.Tensors;

namespace Doryn.Training;

/// <summary>The trained arms of PATHWAY.md §6 (B0 trains nothing: <see cref="TemplateRetrieval"/>).</summary>
public enum Arm
{
    /// <summary>Direct: one core iteration at &lt;|bot|&gt;, no trace, then the plan.</summary>
    A0,
    /// <summary>Explicit trace: one core iteration, the whole trace as text, then the plan.</summary>
    A1,
    /// <summary>Coconut-style curriculum: stage k drops k trace lines and runs 2k core iterations instead.</summary>
    A2,
    /// <summary>
    /// A2-O (Pass 2, PATHWAY §12's entry of 2026-12-12): A2's curriculum, with Adam reset at the first step of each of
    /// stages 1, 2 and 3 (<see cref="TrainingPlan.ResetsOptimizer"/>). Named "A2-O" (<see cref="TrainingPlan.Name"/>).
    /// </summary>
    A2O,
}

/// <summary>
/// The schedules of PATHWAY.md §5 and §6, as functions of the step: the learning rate, A2's curriculum stage, the
/// sequence an example becomes, and the batch a seed draws. Each is a pure function of its arguments, so a run resumed
/// from a checkpoint draws exactly what an uninterrupted run would.
/// </summary>
public static class TrainingPlan
{
    /// <summary>The learning rate of the first 70% of the steps.</summary>
    public const float PeakLearningRate = 1e-3f;

    /// <summary>The learning rate at the last step.</summary>
    public const float FinalLearningRate = 1e-4f;

    /// <summary>Sequences per step.</summary>
    public const int BatchSize = 32;

    /// <summary>λ, the halting head's loss weight.</summary>
    public const float HaltLambda = 0.1f;

    /// <summary>d, the weight average's decay.</summary>
    public const float AverageDecay = 0.999f;

    /// <summary>The seeds of every arm (§5): each sets the initialisation and the batch order.</summary>
    public static readonly IReadOnlyList<ulong> Seeds = [2026UL, 2027UL, 2028UL];

    /// <summary>The global gradient norm's clip.</summary>
    public const float ClipNorm = 1f;

    /// <summary>P : U : O in a batch, 70 : 20 : 10 (PATHWAY §3.3): the thresholds a uniform draw is compared with.</summary>
    public const float PShare = 0.7f, PuShare = 0.9f;

    /// <summary>The steps (0-based) that run at <see cref="PeakLearningRate"/>: the first ⌊0.7 N⌋.</summary>
    public static long ConstantSteps(long steps) => steps * 7 / 10;

    /// <summary>
    /// The learning rate of 0-based step <paramref name="step"/> of <paramref name="steps"/>: 1e-3 for the first ⌊0.7 N⌋
    /// steps, then linear down to 1e-4 at step N − 1. It never rises (no warmup), which <see cref="AdamOptimizer"/>
    /// enforces.
    /// </summary>
    public static float LearningRate(long step, long steps)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(steps, 1);
        if (step < 0 || step >= steps) throw new ArgumentOutOfRangeException(nameof(step), $"step {step} of {steps}");
        long flat = ConstantSteps(steps);
        if (step < flat || steps - 1 <= flat) return PeakLearningRate;
        double f = (double)(step - flat) / (steps - 1 - flat);
        return (float)(PeakLearningRate + (FinalLearningRate - (double)PeakLearningRate) * f);
    }

    /// <summary>T2b's arms, in §9's order. T2b's matrix tooling (score, select, exam, probe-a2) covers these and no others.</summary>
    public static readonly IReadOnlyList<Arm> T2bArms = [Arm.A0, Arm.A1, Arm.A2];

    /// <summary>Whether an arm follows A2's curriculum (§6): its stages, sequences and decoding requests. A2 and A2-O.</summary>
    public static bool Curriculum(Arm arm) => arm is Arm.A2 or Arm.A2O;

    /// <summary>An arm's name in PATHWAY, on the command line and in reports and provenance: A0, A1, A2 or A2-O.</summary>
    public static string Name(Arm arm) => arm == Arm.A2O ? "A2-O" : arm.ToString();

    /// <summary>
    /// Whether <paramref name="step"/> starts by resetting Adam: A2-O's first step of each of stages 1, 2 and 3, never
    /// a run's first step. The moments go to zero and the bias-correction products to 1; the learning-rate schedule is
    /// unchanged (PATHWAY §12, 2026-12-12).
    /// </summary>
    public static bool ResetsOptimizer(Arm arm, long step, long steps) =>
        arm == Arm.A2O && step > 0 && Stage(arm, step, steps) != Stage(arm, step - 1, steps);

    /// <summary>A2's stage at a step: 0 for the first 40% of the steps, then 1, 2 and 3 for 20% each (§6). A0 and A1: 0.</summary>
    public static int Stage(Arm arm, long step, long steps)
    {
        if (!Curriculum(arm)) return 0;
        return step < steps * 4 / 10 ? 0 : step < steps * 6 / 10 ? 1 : step < steps * 8 / 10 ? 2 : 3;
    }

    /// <summary>Core iterations at &lt;|bot|&gt; at a stage: 1 at stage 0, else 2k (c = 2 per removed line).</summary>
    public static int ThoughtSteps(int stage) => stage == 0 ? 1 : 2 * stage;

    /// <summary>The training sequence an example becomes for an arm at a stage (§4, §6).</summary>
    public static TrainingSequence Sequence(Arm arm, int stage, Example example) => arm switch
    {
        Arm.A0 => TrainingSequence.Build(example.Request, "", example.Output, 1),
        Arm.A1 => TrainingSequence.Build(example.Request, example.Trace, example.Output, 1),
        _ => TrainingSequence.Build(example.Request, TrainingSequence.DropLines(example.Trace, stage), example.Output, ThoughtSteps(stage)),
    };

    /// <summary>The seed of one step's draw: SplitMix64's finaliser over the run's seed and the step, so steps don't share streams.</summary>
    public static ulong BatchSeed(ulong seed, long step) => Mix(seed ^ Mix(0x6261746368UL + (ulong)step));   // "batch"

    private static ulong Mix(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}

/// <summary>
/// The training batches of one seed (PATHWAY §3.3, §5). Each of a step's sequences draws its category, P with
/// probability 0.7, U 0.2 and O 0.1, then an example uniformly from that category's training examples (with
/// replacement), from <see cref="SplitMix64"/> seeded by <see cref="TrainingPlan.BatchSeed"/>. A batch depends only
/// on the seed, the step and the training split's order (the manifest pins it), never on earlier draws.
/// </summary>
public sealed class BatchSampler
{
    private readonly Example[][] _pools;

    /// <param name="train">The training split, in file order.</param>
    /// <param name="seed">The run's seed (2026, 2027 or 2028).</param>
    public BatchSampler(IReadOnlyList<Example> train, ulong seed)
    {
        if (train.Any(e => e.Split != Split.Train)) throw new ArgumentException("the batch sampler draws from the training split only");
        _pools = [.. Enum.GetValues<Category>().Select(c => train.Where(e => e.Category == c).ToArray())];
        if (_pools.Any(p => p.Length == 0)) throw new ArgumentException("every category needs training examples");
        Seed = seed;
    }

    /// <summary>The run's seed.</summary>
    public ulong Seed { get; }

    /// <summary>The examples of 0-based step <paramref name="step"/>, in batch order.</summary>
    public Example[] Batch(long step, int size = TrainingPlan.BatchSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        var rng = new SplitMix64(TrainingPlan.BatchSeed(Seed, step));
        var batch = new Example[size];
        for (int i = 0; i < size; i++)
        {
            float u = rng.NextFloat();
            var pool = _pools[u < TrainingPlan.PShare ? (int)Category.P : u < TrainingPlan.PuShare ? (int)Category.U : (int)Category.O];
            batch[i] = pool[rng.NextInt(pool.Length)];
        }
        return batch;
    }
}
