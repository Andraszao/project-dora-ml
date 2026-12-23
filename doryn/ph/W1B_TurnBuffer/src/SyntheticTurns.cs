using Doryn.Tensors;

namespace Doryn.PostHorizon.W1B_TurnBuffer;

/// <summary>The kinds of synthetic turn <see cref="SyntheticTurns"/> draws, with their shares in percent.</summary>
public enum SyntheticCase : byte
{
    /// <summary>30%: a command, nothing else. Commits once.</summary>
    Plain,

    /// <summary>20%: a command, then a correction to another command inside the window. The correction commits.</summary>
    Correction,

    /// <summary>10%: a command, then "don't" inside the window. Nothing commits.</summary>
    Negation,

    /// <summary>5%: a command, then "wait no" inside the window. Nothing commits.</summary>
    Cancel,

    /// <summary>5%: a command, then a host guard failure inside the window. Nothing commits.</summary>
    GuardFail,

    /// <summary>5%: a command, then a different command inside the window. The second commits.</summary>
    Supersede,

    /// <summary>7%: a command that needs an approval, approved 0 to 2 frames after its window. Commits once.</summary>
    EscalateApproved,

    /// <summary>3%: a command that needs an approval, cancelled 0 to 2 frames after its window. Nothing commits.</summary>
    EscalateCancelled,

    /// <summary>10%: a command, then the same command in a Hitstop frame. Commits once (twice with a Hitstop of 0).</summary>
    DuplicateInHitstop,

    /// <summary>5%: a command, then the same command inside the window. Commits once.</summary>
    DuplicateInStartup,
}

/// <summary>
/// A seeded synthetic stream of turns for the turn buffer, frame by frame. Each turn is one <see cref="SyntheticCase"/>
/// (shares in its documentation), a command id from 1 to 48 and a scope from 0 to 3; a perturbation inside the window
/// lands 1 to W - 1 frames after the command (0 for W = 1). The next turn starts once the last one has committed and its
/// Hitstop has ended, after a gap of 1 to 4 idle frames, so turns don't interact. It counts the commits a correct buffer
/// must make (<see cref="ExpectedCommits"/>), worked out from the cases alone. Drawing a frame allocates nothing.
/// </summary>
public sealed class SyntheticTurns
{
    public const int Commands = 48;
    private const int MaxEvents = 2;

    private readonly SplitMix64 _rng;
    private readonly int _window;
    private readonly int _hitstop;
    private readonly int _turns;
    private readonly long[] _caseCounts = new long[10];
    private readonly (int Offset, TurnEvent Event)[] _plan = new (int, TurnEvent)[MaxEvents];
    private int _planned;
    private int _drawn;
    private int _frame;
    private int _start = -1;
    private int _nextStart;
    private long _expected;

    public SyntheticTurns(ulong seed, int turns, int cancelWindow, int hitstop)
    {
        if (turns < 0) throw new ArgumentOutOfRangeException(nameof(turns));
        new TurnBufferOptions(cancelWindow, hitstop, PreviewMode.Serial).Validated();
        _rng = new SplitMix64(seed);
        _turns = turns;
        _window = cancelWindow;
        _hitstop = hitstop;
    }

    /// <summary>Whether every turn has been drawn and its last frame emitted (the buffer may still need ticks to settle).</summary>
    public bool Done => _drawn == _turns && _frame >= _nextStart;

    /// <summary>The commits a correct buffer makes on the turns drawn so far.</summary>
    public long ExpectedCommits => _expected;

    /// <summary>How many turns of a case were drawn.</summary>
    public long Count(SyntheticCase c) => _caseCounts[(int)c];

    /// <summary>Writes the next frame's events (0 to 2) into <paramref name="into"/> and returns how many.</summary>
    public int Next(Span<TurnEvent> into)
    {
        if (_frame >= _nextStart && _drawn < _turns) Draw();
        int n = 0;
        int offset = _frame - _start;
        for (int i = 0; i < _planned; i++)
            if (_plan[i].Offset == offset) into[n++] = _plan[i].Event;
        _frame++;
        return n;
    }

    private void Draw()
    {
        _start = _frame;
        _drawn++;
        int w = _window, h = _hitstop;
        int c = 1 + _rng.NextInt(Commands);
        int other = 1 + (c + _rng.NextInt(Commands - 1)) % Commands;   // any id but c
        int scope = _rng.NextInt(4);
        int d = w > 1 ? 1 + _rng.NextInt(w - 1) : 0;
        int r = _rng.NextInt(100);
        var kind = r < 30 ? SyntheticCase.Plain
            : r < 50 ? SyntheticCase.Correction
            : r < 60 ? SyntheticCase.Negation
            : r < 65 ? SyntheticCase.Cancel
            : r < 70 ? SyntheticCase.GuardFail
            : r < 75 ? SyntheticCase.Supersede
            : r < 82 ? SyntheticCase.EscalateApproved
            : r < 85 ? SyntheticCase.EscalateCancelled
            : r < 95 ? SyntheticCase.DuplicateInHitstop
            : SyntheticCase.DuplicateInStartup;
        _caseCounts[(int)kind]++;
        var cmd = TurnEvent.Cmd(c, scope);
        _planned = 2;
        // The frame of the turn's last commit, from its start (-1: none), for the next turn's start.
        int lastCommit;
        switch (kind)
        {
            case SyntheticCase.Plain:
                _plan[0] = (0, cmd);
                _planned = 1;
                lastCommit = w - 1;
                _expected++;
                break;
            case SyntheticCase.Correction:
                _plan[0] = (0, cmd);
                _plan[1] = (d, TurnEvent.Correct(other, scope));
                lastCommit = d + w - 1;
                _expected++;
                break;
            case SyntheticCase.Negation:
            case SyntheticCase.Cancel:
            case SyntheticCase.GuardFail:
                _plan[0] = (0, cmd);
                _plan[1] = (d, TurnEvent.Of(kind == SyntheticCase.Negation ? TurnKind.Negation : kind == SyntheticCase.Cancel ? TurnKind.Cancel : TurnKind.GuardFail));
                lastCommit = d;
                break;
            case SyntheticCase.Supersede:
                _plan[0] = (0, cmd);
                _plan[1] = (d, TurnEvent.Cmd(other, scope));
                lastCommit = d + w - 1;
                _expected++;
                break;
            case SyntheticCase.EscalateApproved:
            case SyntheticCase.EscalateCancelled:
                int late = w + _rng.NextInt(3);
                _plan[0] = (0, TurnEvent.Cmd(c, scope, TurnFlags.NeedsApproval));
                _plan[1] = (late, kind == SyntheticCase.EscalateApproved ? TurnEvent.Of(TurnKind.Approve) : TurnEvent.Of(TurnKind.Cancel));
                lastCommit = late;
                if (kind == SyntheticCase.EscalateApproved) _expected++;
                break;
            case SyntheticCase.DuplicateInHitstop:
                int again = w + (h > 0 ? _rng.NextInt(h) : 0);
                _plan[0] = (0, cmd);
                _plan[1] = (again, cmd);
                lastCommit = h > 0 ? w - 1 : again + w - 1;
                _expected += h > 0 ? 1 : 2;
                break;
            default:
                _plan[0] = (0, cmd);
                _plan[1] = (d, cmd);
                lastCommit = w - 1;
                _expected++;
                break;
        }
        int lastEvent = _plan[_planned - 1].Offset;
        int settled = Math.Max(lastEvent, lastCommit + h);
        _nextStart = _start + settled + 1 + 1 + _rng.NextInt(4);
    }
}

/// <summary>A pure synthetic preview: 1 to 4 units of mixing work, by the command's id, and a digest of them.</summary>
public sealed class SyntheticPreview : ITurnPreview
{
    public int Preview(in TurnCommand command, out PreviewState state)
    {
        int units = 1 + (command.Id & 3);
        ulong h = 0xCBF29CE484222325UL ^ (uint)command.Id;
        for (int u = 0; u < units; u++) h = Mix(h + (ulong)(uint)command.Scope + (ulong)u);
        state = new PreviewState(command.Id, command.Scope, h);
        return units;
    }

    internal static ulong Mix(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}

/// <summary>A side-effect sink that only counts: commits, commits outside Active, and an order-sensitive checksum.</summary>
public sealed class CountingEffects : ITurnEffects
{
    public long Commits { get; private set; }
    public long OutsideActive { get; private set; }
    public ulong Checksum { get; private set; } = 0xCBF29CE484222325UL;

    public void Commit(in TurnCommand command, in PreviewState preview, TurnPhase phase)
    {
        Commits++;
        if (phase != TurnPhase.Active) OutsideActive++;
        Checksum = SyntheticPreview.Mix(Checksum ^ (uint)command.Id ^ ((ulong)(uint)command.Scope << 32)) ^ preview.Digest ^ (ulong)command.Frame;
    }

    public void Clear()
    {
        Commits = 0;
        OutsideActive = 0;
        Checksum = 0xCBF29CE484222325UL;
    }
}

/// <summary>What one run of a synthetic stream through a buffer gave.</summary>
public readonly record struct SyntheticRun(TurnCounters Counters, long Commits, long OutsideActive, ulong Checksum, long ExpectedCommits, int Frames)
{
    /// <summary>The share of preview work thrown away, as discarded / total units (0 when there was none).</summary>
    public double DiscardedShare => Counters.PreviewUnits == 0 ? 0 : (double)Counters.DiscardedUnits / Counters.PreviewUnits;
}

/// <summary>Runs a synthetic stream through a turn buffer, one push per event and one tick per frame.</summary>
public static class SyntheticDriver
{
    /// <summary>Runs <paramref name="turns"/> seeded turns, then ticks until the buffer is idle.</summary>
    public static SyntheticRun Run(ulong seed, int turns, TurnBufferOptions options) =>
        Run(new SyntheticTurns(seed, turns, options.CancelWindow, options.Hitstop), options, new SyntheticPreview(), new CountingEffects());

    public static SyntheticRun Run(SyntheticTurns stream, TurnBufferOptions options, ITurnPreview preview, CountingEffects effects)
    {
        var buffer = new TurnRingBuffer(options, preview, effects);
        Span<TurnEvent> events = stackalloc TurnEvent[4];
        return Drive(stream, buffer, effects, events);
    }

    /// <summary>The loop alone: the caller owns the buffer and the sink. Allocates nothing.</summary>
    public static SyntheticRun Drive(SyntheticTurns stream, TurnRingBuffer buffer, CountingEffects effects, Span<TurnEvent> events)
    {
        int frames = 0;
        while (!stream.Done)
        {
            int n = stream.Next(events);
            for (int i = 0; i < n; i++) buffer.Push(in events[i]);
            buffer.Tick();
            frames++;
        }
        while (buffer.Phase != TurnPhase.Idle)
        {
            buffer.Tick();
            frames++;
        }
        return new SyntheticRun(buffer.Counters, effects.Commits, effects.OutsideActive, effects.Checksum, stream.ExpectedCommits, frames);
    }
}
