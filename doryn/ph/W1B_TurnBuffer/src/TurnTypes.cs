namespace Doryn.PostHorizon.W1B_TurnBuffer;

/// <summary>
/// The phase of the turn buffer's frame state machine. Only <see cref="Active"/> may run a side effect.
/// </summary>
public enum TurnPhase : byte
{
    /// <summary>Nothing pending.</summary>
    Idle = 0,

    /// <summary>A command is pending: preview only (a dry run), cancellable for free, no side effect.</summary>
    Startup = 1,

    /// <summary>The moment a command commits, once its cancel window has closed and no approval hold is open.</summary>
    Active = 2,

    /// <summary>A short settle window after a commit: the same canonical command arriving again is suppressed.</summary>
    Hitstop = 3,
}

/// <summary>When the preview of a pending command runs.</summary>
public enum PreviewMode : byte
{
    /// <summary>When the cancel window closes: no work is wasted on a command that is then cancelled, but the preview
    /// runs in the frame that commits.</summary>
    Serial = 0,

    /// <summary>As soon as the command arrives: the preview is ready when the window closes, and a correction or a
    /// cancel throws it away (rollback to the snapshot, then a re-simulation from the ring).</summary>
    Speculative = 1,
}

/// <summary>What one event in the ring is.</summary>
public enum TurnKind : byte
{
    /// <summary>A canonical command (its id and scope come from the host).</summary>
    Command = 0,

    /// <summary>"actually ..." / "make that ...": the pending command is replaced by this one.</summary>
    Correction = 1,

    /// <summary>"wait no" / "cancel": the pending command is dropped.</summary>
    Cancel = 2,

    /// <summary>"don't" / "never": the pending command is dropped.</summary>
    Negation = 3,

    /// <summary>A host guard refused the pending command: it is dropped.</summary>
    GuardFail = 4,

    /// <summary>The pending command's scope widened ("send every ..."): it waits for an approval.</summary>
    Escalate = 5,

    /// <summary>The open approval hold is cleared.</summary>
    Approve = 6,
}

/// <summary>Flags on a command or a correction.</summary>
[Flags]
public enum TurnFlags : byte
{
    None = 0,

    /// <summary>The command may not commit before an <see cref="TurnKind.Approve"/> event.</summary>
    NeedsApproval = 1,
}

/// <summary>One turn as the buffer sees it: a value type with no reference in it.</summary>
public readonly record struct TurnEvent(TurnKind Kind, int Command, int Scope, TurnFlags Flags)
{
    public static TurnEvent Cmd(int command, int scope = 0, TurnFlags flags = TurnFlags.None) => new(TurnKind.Command, command, scope, flags);

    public static TurnEvent Correct(int command, int scope = 0, TurnFlags flags = TurnFlags.None) => new(TurnKind.Correction, command, scope, flags);

    /// <summary>An event that carries no command: Cancel, Negation, GuardFail, Escalate or Approve.</summary>
    public static TurnEvent Of(TurnKind kind) => kind is TurnKind.Command or TurnKind.Correction
        ? throw new ArgumentException($"{kind} carries a command: use Cmd or Correct", nameof(kind))
        : new(kind, 0, 0, TurnFlags.None);

    public bool NeedsApproval => (Flags & TurnFlags.NeedsApproval) != 0;
}

/// <summary>An event as the ring holds it: its sequence number (from 0, never reused until a reset) and the frame it
/// was pushed for.</summary>
public readonly record struct StampedEvent(long Seq, int Frame, TurnEvent Event);

/// <summary>The pending command: its canonical id and scope, whether it needs an approval, and the event that started it.</summary>
public readonly record struct TurnCommand(int Id, int Scope, bool NeedsApproval, long Seq, int Frame)
{
    /// <summary>Whether a command is the same canonical command: the same id and the same scope.</summary>
    public bool SameAs(int id, int scope) => Id == id && Scope == scope;
}

/// <summary>What a preview (a dry run) of a command produced. A value type, so it can live in a snapshot.</summary>
public readonly record struct PreviewState(int Command, int Scope, ulong Digest);

/// <summary>
/// The host's preview of a pending command: a dry run that must be pure. It may write only <paramref name="state"/>;
/// it may not change anything outside it, because a preview runs in <see cref="TurnPhase.Startup"/> and can be thrown
/// away. It returns the units of work it did (at least 0), which the buffer counts as preview work.
/// </summary>
public interface ITurnPreview
{
    int Preview(in TurnCommand command, out PreviewState state);
}

/// <summary>
/// The host's side effects. The buffer calls <see cref="Commit"/> once per committed command and only while its phase is
/// <see cref="TurnPhase.Active"/>, which it passes in. The sink must not push into the buffer from inside the call.
/// </summary>
public interface ITurnEffects
{
    void Commit(in TurnCommand command, in PreviewState preview, TurnPhase phase);
}

/// <summary>
/// The buffer's settings. A command that arrives in frame t commits at the end of frame t + CancelWindow - 1 unless an
/// event in frames t .. t + CancelWindow - 1 cancels or corrects it, or an approval hold is open; an event in frame
/// t + CancelWindow is too late. After a commit in frame c, the same canonical command in frames c + 1 .. c + Hitstop
/// is suppressed; with a Hitstop of 0 nothing is.
/// </summary>
public readonly record struct TurnBufferOptions(int CancelWindow, int Hitstop, PreviewMode Mode)
{
    /// <summary>The largest window and Hitstop the buffer takes, in frames.</summary>
    public const int MaxFrames = 1024;

    /// <summary>A 4-frame cancel window, a 3-frame Hitstop, speculative previews.</summary>
    public static TurnBufferOptions Default => new(4, 3, PreviewMode.Speculative);

    /// <summary>Refuses a setting out of range; never clamps it.</summary>
    public TurnBufferOptions Validated()
    {
        if (CancelWindow < 1 || CancelWindow > MaxFrames)
            throw new ArgumentOutOfRangeException(nameof(CancelWindow), CancelWindow, $"the cancel window is 1 to {MaxFrames} frames");
        if (Hitstop < 0 || Hitstop > MaxFrames)
            throw new ArgumentOutOfRangeException(nameof(Hitstop), Hitstop, $"the Hitstop is 0 to {MaxFrames} frames");
        if (Mode is not (PreviewMode.Serial or PreviewMode.Speculative))
            throw new ArgumentOutOfRangeException(nameof(Mode), Mode, "the mode is Serial or Speculative");
        return this;
    }
}
