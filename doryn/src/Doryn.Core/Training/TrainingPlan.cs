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
    /// <summary>
    /// A2-1 (Pass 2, PATHWAY §12's entry of 2026-12-13): A2's curriculum with exactly one core iteration at &lt;|bot|&gt;
    /// at every stage, in training and in decoding (<see cref="TrainingPlan.Iterations"/>). A comparator for Q-B that
    /// never ships (<see cref="TrainingPlan.Ships"/>). Named "A2-1".
    /// </summary>
    A2One,
}

/// <summary>
/// The schedule a run follows: its learning rate, A2's stages, its exports and the states it keeps (PATHWAY §12). Part of
/// a run's identity, so a run directory resumes only under its own schedule.
/// </summary>
public enum TrainingSchedule
{
    /// <summary>T2b's and Pass 2's: fractions of N (§5, §6). Its runs, checkpoints and exports are as they always were.</summary>
    Fractional,
    /// <summary>Tier 4's horizon probe (PATHWAY §12, 2026-12-21): N = 3,900 with absolute steps (<see cref="Horizon"/>).</summary>
    Horizon,
}

/// <summary>
/// Tier 4's horizon schedule (PATHWAY §12, 2026-12-21). N is 3,900. A2's stages start at Pass 2's steps, 1,040, 1,560
/// and 2,080, so the final stage runs 2,080–3,899. The learning rate is 1e-3 to step 3,119 and falls linearly to 1e-4 at
/// step 3,899, over the 780 steps Pass 2's fall took, so the final stage has 1,040 steps before it. Weights are exported
/// every 260 steps, as in Pass 2, and the trainer's whole state is kept at steps 1,820, 2,600 and 3,120, so a later
/// schedule can fork from them. Up to step 1,820 the rate and the stages are Pass 2's (N = 2,600), so an export there
/// equals Pass 2's run of the same arm and seed (<see cref="ForkStep"/>).
/// </summary>
public static class Horizon
{
    /// <summary>N, the schedule's steps.</summary>
    public const long Steps = 3900;

    /// <summary>The 0-based step the fall starts from, as Pass 2's starts from 1,820: its rate is still 1e-3, each later one lower.</summary>
    public const long DecayStart = 3120;

    /// <summary>The 0-based steps where A2's stages 1, 2 and 3 start: Pass 2's.</summary>
    public static readonly IReadOnlyList<long> StageStarts = [1040, 1560, 2080];

    /// <summary>Steps between exports.</summary>
    public const int ExportEvery = 260;

    /// <summary>The steps after which the trainer's whole state is kept beside the run's checkpoint, never overwritten.</summary>
    public static readonly IReadOnlyList<long> KeptSteps = [1820, 2600, 3120];

    /// <summary>Pass 2's N, whose runs agree with this schedule's for the first <see cref="ForkStep"/> steps.</summary>
    public const long Pass2Steps = 2600;

    /// <summary>The last export at which a run of this schedule and Pass 2's run of the same arm and seed must agree.</summary>
    public const long ForkStep = 1820;

    /// <summary>The steps a run of <paramref name="steps"/> (the schedule's N) exports after: every 260, to 3,900.</summary>
    public static long[] Exports(long steps) =>
        [.. Enumerable.Range(1, (int)(Check(steps) / ExportEvery)).Select(i => (long)i * ExportEvery)];

    /// <summary><paramref name="steps"/> when it is the schedule's N; anything else is refused.</summary>
    public static long Check(long steps) =>
        steps == Steps ? steps : throw new ArgumentOutOfRangeException(nameof(steps), $"the horizon schedule has {Steps} steps, not {steps}");

    /// <summary>A2's stage at a 0-based step: 0 before 1,040, then 1, 2 and 3 from each of <see cref="StageStarts"/>. A0 and A1: 0.</summary>
    public static int StageAt(Arm arm, long step)
    {
        if (!TrainingPlan.Curriculum(arm)) return 0;
        int stage = 0;
        foreach (long start in StageStarts)
            if (step >= start) stage++;
        return stage;
    }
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
    public static float LearningRate(long step, long steps) => Fall(step, steps, ConstantSteps(steps));

    /// <summary>
    /// The learning rate of step <paramref name="step"/> under <paramref name="schedule"/>: the fractional schedule's
    /// <see cref="LearningRate(long, long)"/>, or the horizon schedule's: the same linear fall as Pass 2's, from step
    /// 3,120 (still 1e-3) to 1e-4 at step 3,899, and 1e-3 before it.
    /// </summary>
    public static float LearningRate(TrainingSchedule schedule, long step, long steps) => schedule switch
    {
        TrainingSchedule.Fractional => LearningRate(step, steps),
        TrainingSchedule.Horizon => Fall(step, Horizon.Check(steps), Horizon.DecayStart),
        _ => throw new ArgumentOutOfRangeException(nameof(schedule)),
    };

    /// <summary>1e-3 before step <paramref name="flat"/>, then linear down to 1e-4 at step N − 1.</summary>
    private static float Fall(long step, long steps, long flat)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(steps, 1);
        if (step < 0 || step >= steps) throw new ArgumentOutOfRangeException(nameof(step), $"step {step} of {steps}");
        if (step < flat || steps - 1 <= flat) return PeakLearningRate;
        double f = (double)(step - flat) / (steps - 1 - flat);
        return (float)(PeakLearningRate + (FinalLearningRate - (double)PeakLearningRate) * f);
    }

    /// <summary>T2b's arms, in §9's order (<see cref="MatrixPlan.T2b"/>). probe-a2 covers these and no others.</summary>
    public static readonly IReadOnlyList<Arm> T2bArms = [Arm.A0, Arm.A1, Arm.A2];

    /// <summary>Pass 2's arms, in report order (<see cref="MatrixPlan.Pass2"/>; PATHWAY §12, 2026-12-12 and 2026-12-13).</summary>
    public static readonly IReadOnlyList<Arm> Pass2Arms = [Arm.A0, Arm.A2, Arm.A2O, Arm.A2One];

    /// <summary>
    /// Whether an arm follows A2's curriculum (§6): its stages, its sequences' dropped lines and its decoding modes.
    /// A2, A2-O and A2-1; the core iterations each stage runs are <see cref="Iterations"/>.
    /// </summary>
    public static bool Curriculum(Arm arm) => arm is Arm.A2 or Arm.A2O or Arm.A2One;

    /// <summary>An arm's name in PATHWAY, on the command line and in reports and provenance: A0, A1, A2, A2-O or A2-1.</summary>
    public static string Name(Arm arm) => arm switch
    {
        Arm.A2O => "A2-O",
        Arm.A2One => "A2-1",
        _ => arm.ToString(),
    };

    /// <summary>
    /// Whether an arm may be ranked for §9, adopted and exported: every arm but A2-1, which is selected and examined
    /// only as Q-B's comparator (PATHWAY §12, 2026-12-13).
    /// </summary>
    public static bool Ships(Arm arm) => arm != Arm.A2One;

    /// <summary>
    /// Whether <paramref name="step"/> starts by resetting Adam: A2-O's first step of each of stages 1, 2 and 3, never
    /// a run's first step. The moments go to zero and the bias-correction products to 1; the learning-rate schedule is
    /// unchanged (PATHWAY §12, 2026-12-12).
    /// </summary>
    public static bool ResetsOptimizer(Arm arm, long step, long steps) =>
        arm == Arm.A2O && step > 0 && Stage(arm, step, steps) != Stage(arm, step - 1, steps);

    /// <summary><see cref="ResetsOptimizer(Arm, long, long)"/> under <paramref name="schedule"/>'s stages.</summary>
    public static bool ResetsOptimizer(TrainingSchedule schedule, Arm arm, long step, long steps) =>
        schedule == TrainingSchedule.Fractional ? ResetsOptimizer(arm, step, steps)
        : step > 0 && arm == Arm.A2O && Stage(schedule, arm, step, steps) != Stage(schedule, arm, step - 1, steps);

    /// <summary>A2's stage at a step under <paramref name="schedule"/>: <see cref="Stage(Arm, long, long)"/> or <see cref="Horizon.StageAt"/>.</summary>
    public static int Stage(TrainingSchedule schedule, Arm arm, long step, long steps) => schedule switch
    {
        TrainingSchedule.Fractional => Stage(arm, step, steps),
        TrainingSchedule.Horizon => Horizon.Check(steps) > step && step >= 0 ? Horizon.StageAt(arm, step)
            : throw new ArgumentOutOfRangeException(nameof(step), $"step {step} of {steps}"),
        _ => throw new ArgumentOutOfRangeException(nameof(schedule)),
    };

    /// <summary>The steps after which a run of <paramref name="schedule"/> keeps the trainer's state: none for the fractional one.</summary>
    public static IReadOnlyList<long> KeptSteps(TrainingSchedule schedule) => schedule switch
    {
        TrainingSchedule.Fractional => [],
        TrainingSchedule.Horizon => Horizon.KeptSteps,
        _ => throw new ArgumentOutOfRangeException(nameof(schedule)),
    };

    /// <summary>A schedule's name on the command line, in summaries and in provenance: fractional or horizon.</summary>
    public static string Name(TrainingSchedule schedule) => schedule switch
    {
        TrainingSchedule.Fractional => "fractional",
        TrainingSchedule.Horizon => "horizon",
        _ => throw new ArgumentOutOfRangeException(nameof(schedule)),
    };

    /// <summary>A2's stage at a step: 0 for the first 40% of the steps, then 1, 2 and 3 for 20% each (§6). A0 and A1: 0.</summary>
    public static int Stage(Arm arm, long step, long steps)
    {
        if (!Curriculum(arm)) return 0;
        return step < steps * 4 / 10 ? 0 : step < steps * 6 / 10 ? 1 : step < steps * 8 / 10 ? 2 : 3;
    }

    /// <summary>A2's core iterations at &lt;|bot|&gt; at a stage: 1 at stage 0, else 2k (c = 2 per removed line).</summary>
    public static int ThoughtSteps(int stage) => stage == 0 ? 1 : 2 * stage;

    /// <summary>
    /// The core iterations an arm trains at &lt;|bot|&gt; at a stage: A2's and A2-O's <see cref="ThoughtSteps"/>; one for
    /// A0, A1 and A2-1, whatever the stage.
    /// </summary>
    public static int Iterations(Arm arm, int stage) => arm is Arm.A2 or Arm.A2O ? ThoughtSteps(stage) : 1;

    /// <summary>
    /// The thought's iterations when an arm decodes at a stage, as (min, max): exactly <see cref="Iterations"/>, except
    /// A2's and A2-O's last stage, which runs the shipped loop (cap 6, min 1). Only that loop can stop before its cap.
    /// </summary>
    public static (int Min, int Max) DecodeIterations(Arm arm, int stage)
    {
        if (Curriculum(arm) && stage == 3 && arm != Arm.A2One) return (1, 6);
        int k = Iterations(arm, stage);
        return (k, k);
    }

    /// <summary>The training sequence an example becomes for an arm at a stage (§4, §6).</summary>
    public static TrainingSequence Sequence(Arm arm, int stage, Example example) => arm switch
    {
        Arm.A0 => TrainingSequence.Build(example.Request, "", example.Output, 1),
        Arm.A1 => TrainingSequence.Build(example.Request, example.Trace, example.Output, 1),
        _ => TrainingSequence.Build(example.Request, TrainingSequence.DropLines(example.Trace, stage), example.Output, Iterations(arm, stage)),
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
        // Three pools, P, U and O; K (Pass 2, PATHWAY §12, 2026-12-14) is drawn with U, in file order, so T2b's data
        // gives the pools, and so the batches, it always gave.
        _pools =
        [
            [.. train.Where(e => e.Category == Category.P)],
            [.. train.Where(e => e.Category is Category.U or Category.K)],
            [.. train.Where(e => e.Category == Category.O)],
        ];
        if (_pools.Any(p => p.Length == 0)) throw new ArgumentException("P, U and O each need training examples");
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
            var pool = _pools[u < TrainingPlan.PShare ? 0 : u < TrainingPlan.PuShare ? 1 : 2];
            batch[i] = pool[rng.NextInt(pool.Length)];
        }
        return batch;
    }
}
