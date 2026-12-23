namespace Doryn.PostHorizon.W1B_TurnBuffer;

/// <summary>
/// The pure state of the turn buffer's frame state machine: a value type, so a copy is a snapshot. The ring and the
/// counters are not in it: the ring is the input log a rollback re-simulates from, and the counters are measurements
/// that a rollback must not undo.
/// </summary>
public record struct TurnSnapshot
{
    public TurnPhase Phase;
    public TurnCommand Pending;
    public bool Hold;
    public int CloseAt;
    public long StartSeq;
    public bool HasPreview;
    public PreviewState Preview;
    public int PreviewCost;
    public int PreviewFrame;
    public bool HasLast;
    public int LastId;
    public int LastScope;
    public int HitstopUntil;
}

/// <summary>What the buffer did, counted. Preview work is in the units the host's preview returns.</summary>
public record struct TurnCounters
{
    /// <summary>Events taken from the ring and applied.</summary>
    public long Processed;

    /// <summary>Events overwritten in the ring before a tick could apply them.</summary>
    public long Dropped;

    /// <summary>Commands that entered Startup.</summary>
    public long Started;

    /// <summary>Commands that committed (one side effect each, in Active).</summary>
    public long Committed;

    /// <summary>The same canonical command again while it was pending: absorbed.</summary>
    public long Duplicates;

    /// <summary>The same canonical command again during Hitstop: suppressed.</summary>
    public long Suppressed;

    /// <summary>A different command while one was pending: the pending one was dropped.</summary>
    public long Superseded;

    /// <summary>Corrections of a pending command.</summary>
    public long Corrected;

    /// <summary>Corrections with nothing pending: taken as a new command (an effect already run is never undone).</summary>
    public long LateCorrections;

    public long Cancelled;
    public long Negated;
    public long GuardFailed;

    /// <summary>A cancel, a negation or a guard failure with nothing pending: too late, or about nothing.</summary>
    public long LateCancels;

    /// <summary>Pending commands dropped because the event that started them left the ring (fail closed).</summary>
    public long RingLost;

    /// <summary>Approval holds opened and cleared.</summary>
    public long Held;
    public long Approved;

    /// <summary>Restores of the snapshot, and the events re-simulated from the ring after them.</summary>
    public long Rollbacks;
    public long Replayed;

    /// <summary>Previews run, the units of work they did, and the units thrown away by a rollback or a drop.</summary>
    public long Previews;
    public long PreviewUnits;
    public long DiscardedUnits;

    /// <summary>Preview units run in the same frame as the commit that used them (on the commit's own path).</summary>
    public long CommitFrameUnits;
}

/// <summary>
/// A host-layer turn buffer (W1B): a fixed ring of the newest 16 turn events and a frame state machine that lets a
/// command commit only after its cancel window has closed and every approval hold has cleared. Until then the command
/// is in <see cref="TurnPhase.Startup"/>, where it may be previewed (a pure dry run) but never executed, and where a
/// correction, a cancel, a negation or a guard failure drops it for free. The side effect runs once, in
/// <see cref="TurnPhase.Active"/>; then a <see cref="TurnPhase.Hitstop"/> window suppresses the same command arriving
/// again. In <see cref="PreviewMode.Speculative"/> mode the preview runs on arrival from a snapshot of the pure state;
/// a correction or a cancel restores that snapshot and re-simulates the events from the ring. A side effect is never
/// rolled back, and there is none before Active.
/// <para>The engine is stateless per request (doryn/CLAUDE.md); this buffer is state between requests and belongs in a
/// host in front of it. Nothing in the engine uses it. Push and Tick allocate nothing.</para>
/// </summary>
public sealed class TurnRingBuffer
{
    private readonly ITurnPreview _previewer;
    private readonly ITurnEffects _effects;
    private EventRing _ring;
    private TurnSnapshot _state;
    private TurnSnapshot _before;
    private TurnCounters _counters;
    private long _next;
    private int _frame;
    private bool _inTick;

    public TurnRingBuffer(TurnBufferOptions options, ITurnPreview previewer, ITurnEffects effects)
    {
        Options = options.Validated();
        _previewer = previewer ?? throw new ArgumentNullException(nameof(previewer));
        _effects = effects ?? throw new ArgumentNullException(nameof(effects));
    }

    public TurnBufferOptions Options { get; }

    public TurnPhase Phase => _state.Phase;

    /// <summary>The frame the next tick runs; events pushed now are stamped with it.</summary>
    public int Frame => _frame;

    public bool HasPending => _state.Phase == TurnPhase.Startup;

    /// <summary>The pending command (default when none).</summary>
    public TurnCommand Pending => _state.Pending;

    public bool HoldOpen => _state.Hold;

    public TurnCounters Counters => _counters;

    /// <summary>A copy of the ring.</summary>
    public EventRing Ring => _ring;

    /// <summary>The pure state now.</summary>
    public TurnSnapshot Capture() => _state;

    /// <summary>The snapshot taken before the pending command started (and so before its preview).</summary>
    public TurnSnapshot LastSnapshot => _before;

    /// <summary>Records an event for the coming tick. Past 16 unprocessed events the oldest are overwritten (and the
    /// next tick fails closed on a pending command whose start left the ring). Throws only when called from inside a
    /// tick, which is a host bug.</summary>
    public long Push(in TurnEvent e)
    {
        if (_inTick) throw new InvalidOperationException("push from inside a tick (a preview or a commit): push before the next tick instead");
        return _ring.Push(in e, _frame);
    }

    /// <summary>Runs one frame: applies the events pushed since the last tick, in order, then lets the pending
    /// command commit if its window has closed, or Hitstop end.</summary>
    public void Tick()
    {
        if (_inTick) throw new InvalidOperationException("a tick from inside a tick");
        _inTick = true;
        try
        {
            int f = _frame;
            long oldest = _ring.OldestSeq;
            if (_next < oldest)
            {
                _counters.Dropped += oldest - _next;
                _next = oldest;
            }
            // The ring is the source of truth for a re-simulation: a pending command whose start it no longer holds
            // can't be re-simulated, so it is dropped (fail closed), in both modes alike.
            if (_state.Phase == TurnPhase.Startup && _state.StartSeq < oldest) LoseToTheRing(f);
            for (; _next < _ring.Pushed; _next++)
            {
                if (!_ring.TryGet(_next, out var stamped)) continue;
                Process(in stamped);
            }
            Advance(f);
            _frame = f + 1;
        }
        finally
        {
            _inTick = false;
        }
    }

    /// <summary>Forgets everything: the ring, the state, the snapshot, the counters and the frame. Between sessions.</summary>
    public void Reset()
    {
        if (_inTick) throw new InvalidOperationException("a reset from inside a tick");
        _ring.Clear();
        _state = default;
        _before = default;
        _counters = default;
        _next = 0;
        _frame = 0;
    }

    private void Process(in StampedEvent s)
    {
        _counters.Processed++;
        if (_state.Phase == TurnPhase.Startup && _state.HasPreview && Invalidates(s.Event))
        {
            Rollback(s.Seq);
            return;
        }
        Apply(in s, count: true, replay: false);
    }

    /// <summary>Whether an event makes the pending command's preview wrong: anything that replaces or drops it.</summary>
    private bool Invalidates(in TurnEvent e) => e.Kind switch
    {
        TurnKind.Command => !_state.Pending.SameAs(e.Command, e.Scope),
        TurnKind.Correction or TurnKind.Cancel or TurnKind.Negation or TurnKind.GuardFail => true,
        _ => false,
    };

    /// <summary>The preview was a misprediction: discard it, restore the snapshot taken before the pending command
    /// started, and re-simulate the ring's events from that start through the event that ended it.</summary>
    private void Rollback(long trigger)
    {
        _counters.Rollbacks++;
        _counters.DiscardedUnits += _state.PreviewCost;
        long from = _state.StartSeq;
        _state = _before;
        for (long seq = from; seq <= trigger; seq++)
        {
            if (!_ring.TryGet(seq, out var s))
            {
                // Unreachable while Tick checks the start first; if it ever happens, fail closed.
                _counters.RingLost++;
                End(_frame);
                return;
            }
            _counters.Replayed++;
            Apply(in s, count: seq == trigger, replay: true);
        }
        if (Options.Mode == PreviewMode.Speculative && _state.Phase == TurnPhase.Startup && !_state.HasPreview) RunPreview();
    }

    /// <summary>The transition for one event. During a replay it neither previews nor counts (except the trigger).</summary>
    private void Apply(in StampedEvent s, bool count, bool replay)
    {
        var e = s.Event;
        switch (e.Kind)
        {
            case TurnKind.Command:
                if (_state.Phase == TurnPhase.Startup)
                {
                    if (_state.Pending.SameAs(e.Command, e.Scope))
                    {
                        if (count) _counters.Duplicates++;
                        if (e.NeedsApproval) OpenHold(count);
                        return;
                    }
                    if (count) _counters.Superseded++;
                    Start(in s, count, replay);
                    return;
                }
                if (_state.Phase == TurnPhase.Hitstop && _state.HasLast && _state.LastId == e.Command && _state.LastScope == e.Scope)
                {
                    if (count) _counters.Suppressed++;
                    return;
                }
                Start(in s, count, replay);
                return;

            case TurnKind.Correction:
                if (_state.Phase == TurnPhase.Startup)
                {
                    if (count) _counters.Corrected++;
                    Start(in s, count, replay);
                    return;
                }
                if (count) _counters.LateCorrections++;
                goto case TurnKind.Command;

            case TurnKind.Cancel:
            case TurnKind.Negation:
            case TurnKind.GuardFail:
                if (_state.Phase != TurnPhase.Startup)
                {
                    if (count) _counters.LateCancels++;
                    return;
                }
                if (count)
                {
                    if (e.Kind == TurnKind.Cancel) _counters.Cancelled++;
                    else if (e.Kind == TurnKind.Negation) _counters.Negated++;
                    else _counters.GuardFailed++;
                }
                End(s.Frame);
                return;

            case TurnKind.Escalate:
                if (_state.Phase == TurnPhase.Startup) OpenHold(count);
                return;

            case TurnKind.Approve:
                if (_state.Phase == TurnPhase.Startup && _state.Hold)
                {
                    _state.Hold = false;
                    if (count) _counters.Approved++;
                }
                return;
        }
    }

    private void OpenHold(bool count)
    {
        if (!_state.Hold && count) _counters.Held++;
        _state.Hold = true;
    }

    /// <summary>A command enters Startup. The snapshot is the pure state before it, so before its preview.</summary>
    private void Start(in StampedEvent s, bool count, bool replay)
    {
        _before = _state;
        var e = s.Event;
        _state.Phase = TurnPhase.Startup;
        _state.Pending = new TurnCommand(e.Command, e.Scope, e.NeedsApproval, s.Seq, s.Frame);
        _state.StartSeq = s.Seq;
        _state.CloseAt = s.Frame + Options.CancelWindow - 1;
        _state.Hold = false;
        _state.HasPreview = false;
        _state.Preview = default;
        _state.PreviewCost = 0;
        _state.PreviewFrame = 0;
        if (count) _counters.Started++;
        if (e.NeedsApproval) OpenHold(count);
        if (!replay && Options.Mode == PreviewMode.Speculative) RunPreview();
    }

    /// <summary>The pending command is dropped with no side effect. A command that had started during a Hitstop falls
    /// back into it, so a duplicate of the last commit is still suppressed.</summary>
    private void End(int frame)
    {
        _state.Phase = _state.HasLast && frame <= _state.HitstopUntil ? TurnPhase.Hitstop : TurnPhase.Idle;
        _state.Pending = default;
        _state.Hold = false;
        _state.CloseAt = 0;
        _state.StartSeq = 0;
        _state.HasPreview = false;
        _state.Preview = default;
        _state.PreviewCost = 0;
        _state.PreviewFrame = 0;
    }

    private void LoseToTheRing(int frame)
    {
        _counters.RingLost++;
        if (_state.HasPreview) _counters.DiscardedUnits += _state.PreviewCost;
        End(frame);
    }

    private void RunPreview()
    {
        int cost = _previewer.Preview(in _state.Pending, out var preview);
        if (cost < 0) throw new InvalidOperationException($"a preview reported {cost} units of work; a count is at least 0");
        _state.Preview = preview;
        _state.PreviewCost = cost;
        _state.PreviewFrame = _frame;
        _state.HasPreview = true;
        _counters.Previews++;
        _counters.PreviewUnits += cost;
    }

    private void Advance(int f)
    {
        switch (_state.Phase)
        {
            case TurnPhase.Startup:
                if (f < _state.CloseAt) return;
                // The input has settled: in Serial mode this is the first preview, and an open hold asks about it.
                if (!_state.HasPreview) RunPreview();
                if (_state.Hold) return;
                Commit(f);
                return;
            case TurnPhase.Hitstop:
                if (f >= _state.HitstopUntil) _state.Phase = TurnPhase.Idle;
                return;
        }
    }

    private void Commit(int f)
    {
        _state.Phase = TurnPhase.Active;
        _effects.Commit(in _state.Pending, in _state.Preview, _state.Phase);
        _counters.Committed++;
        if (_state.PreviewFrame == f) _counters.CommitFrameUnits += _state.PreviewCost;
        _state.HasLast = true;
        _state.LastId = _state.Pending.Id;
        _state.LastScope = _state.Pending.Scope;
        _state.HitstopUntil = f + Options.Hitstop;
        End(f);
        _state.Phase = Options.Hitstop > 0 ? TurnPhase.Hitstop : TurnPhase.Idle;
    }
}
