namespace Doryn.PostHorizon.W1B_TurnBuffer;

/// <summary>A sink that records every commit: its phase, its id, and which trial it happened in. Preallocated, so a
/// commit allocates nothing.</summary>
public sealed class Recorder : ITurnEffects
{
    public const int Ids = 8192;

    public readonly int[] CommitsById = new int[Ids];
    public readonly int[] OutsideActiveByTrial = new int[2048];
    public int Trial;
    public long Commits;
    public long OutsideActive;
    public int LastFrame = -1;

    public void Commit(in TurnCommand command, in PreviewState preview, TurnPhase phase)
    {
        Commits++;
        CommitsById[command.Id]++;
        if (phase != TurnPhase.Active)
        {
            OutsideActive++;
            OutsideActiveByTrial[Trial]++;
        }
    }

    public int TrialsWithAnEffectOutsideActive() => OutsideActiveByTrial.Count(n => n > 0);
}

/// <summary>
/// The negative control of the commit wall: a preview that is not pure. It runs the side effect itself, while the
/// buffer is still in Startup, which is exactly what a preview may not do.
/// </summary>
public sealed class LeakyPreview(ITurnEffects effects) : ITurnPreview
{
    private readonly SyntheticPreview _inner = new();

    public TurnRingBuffer? Buffer { get; set; }

    public int Preview(in TurnCommand command, out PreviewState state)
    {
        int units = _inner.Preview(in command, out state);
        effects.Commit(in command, in state, Buffer!.Phase);
        return units;
    }
}

public static class Drive
{
    /// <summary>Pushes the events for the coming frame, then ticks it.</summary>
    public static void Frame(TurnRingBuffer b, params TurnEvent[] events)
    {
        foreach (var e in events) b.Push(in e);
        b.Tick();
    }

    public static void Ticks(TurnRingBuffer b, int n)
    {
        for (int i = 0; i < n; i++) b.Tick();
    }

    /// <summary>Ticks until the buffer is idle (at most 10,000 frames).</summary>
    public static void Settle(TurnRingBuffer b)
    {
        for (int i = 0; i < 10_000 && b.Phase != TurnPhase.Idle; i++) b.Tick();
        if (b.Phase != TurnPhase.Idle) throw new InvalidOperationException("the buffer did not settle");
    }

    /// <summary>A command in its own frame, then <paramref name="second"/> <paramref name="offset"/> frames later, then
    /// ticks until idle. An offset of 0 pushes both into the same frame.</summary>
    public static void Pair(TurnRingBuffer b, TurnEvent first, TurnEvent second, int offset)
    {
        if (offset == 0)
        {
            Frame(b, first, second);
        }
        else
        {
            Frame(b, first);
            Ticks(b, offset - 1);
            Frame(b, second);
        }
        Settle(b);
        Ticks(b, 2);
    }

    public static TurnRingBuffer Buffer(ITurnEffects effects, int window = 4, int hitstop = 3, PreviewMode mode = PreviewMode.Speculative) =>
        new(new TurnBufferOptions(window, hitstop, mode), new SyntheticPreview(), effects);
}
