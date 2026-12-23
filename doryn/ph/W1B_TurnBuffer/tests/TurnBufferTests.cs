using Doryn.Tensors;
using Xunit;

namespace Doryn.PostHorizon.W1B_TurnBuffer;

[Trait("Brick", "W1B_TurnBuffer")]
public class CommitWallTests
{
    private const int Faults = 1_000, Window = 4;

    /// <summary>The 1,000 injected faults: 500 always-wrong predictions (a command whose preview is then corrected) and
    /// 500 late "don't"s, each in the last frame before the cancel window closes. Shuffled with a fixed seed.</summary>
    private static (int Wrong, int Negated, int Corrected) InjectFaults(TurnRingBuffer buffer, Recorder rec)
    {
        var late = new bool[Faults];
        for (int i = 0; i < Faults / 2; i++) late[i] = true;
        var rng = new SplitMix64(20261223);
        for (int i = Faults - 1; i > 0; i--)
        {
            int j = rng.NextInt(i + 1);
            (late[i], late[j]) = (late[j], late[i]);
        }
        for (int i = 0; i < Faults; i++)
        {
            rec.Trial = i;
            if (late[i]) Drive.Pair(buffer, TurnEvent.Cmd(2000 + i), TurnEvent.Of(TurnKind.Negation), Window - 1);
            else Drive.Pair(buffer, TurnEvent.Cmd(1000 + i), TurnEvent.Correct(3000 + i), 1 + rng.NextInt(Window - 1));
        }
        int wrong = 0, negated = 0, corrected = 0;
        for (int i = 0; i < Faults; i++)
        {
            wrong += rec.CommitsById[1000 + i];
            negated += rec.CommitsById[2000 + i];
            corrected += rec.CommitsById[3000 + i] == 1 ? 1 : 0;
        }
        Assert.Equal(Faults / 2, late.Count(x => x));
        return (wrong, negated, corrected);
    }

    [Theory]
    [InlineData(PreviewMode.Speculative)]
    [InlineData(PreviewMode.Serial)]
    public void AThousandInjectedFaultsRunNoSideEffectOutsideActive(PreviewMode mode)
    {
        var rec = new Recorder();
        var buffer = Drive.Buffer(rec, Window, 3, mode);
        var (wrong, negated, corrected) = InjectFaults(buffer, rec);
        Assert.Equal(0, rec.OutsideActive);
        Assert.Equal(0, wrong);          // no mispredicted command ran
        Assert.Equal(0, negated);        // no command ran after its late "don't"
        Assert.Equal(500, corrected);    // every correction ran exactly once
        Assert.Equal(500, rec.Commits);
        var c = buffer.Counters;
        Assert.Equal((500L, 500L), (c.Corrected, c.Negated));
        if (mode == PreviewMode.Speculative) Assert.Equal(1_000, c.Rollbacks);   // every fault was a misprediction to roll back
    }

    /// <summary>The negative control: a preview that runs the side effect in Startup leaks in all 1,000 trials, so the
    /// check above can see a leak.</summary>
    [Fact]
    public void TheControlThatCommitsInStartupLeaksAllThousand()
    {
        var rec = new Recorder();
        var leaky = new LeakyPreview(rec);
        var buffer = new TurnRingBuffer(new TurnBufferOptions(Window, 3, PreviewMode.Speculative), leaky, rec);
        leaky.Buffer = buffer;
        var (wrong, negated, _) = InjectFaults(buffer, rec);
        Assert.Equal(Faults, rec.TrialsWithAnEffectOutsideActive());
        Assert.Equal((500, 500), (wrong, negated));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(7)]
    public void ACancelCountsThroughTheWindowsLastFrameAndNotAfter(int window)
    {
        foreach (var mode in new[] { PreviewMode.Speculative, PreviewMode.Serial })
        {
            for (int offset = 0; offset <= window + 1; offset++)
            {
                var rec = new Recorder();
                var buffer = Drive.Buffer(rec, window, 3, mode);
                Drive.Pair(buffer, TurnEvent.Cmd(7), TurnEvent.Of(TurnKind.Negation), offset);
                int expected = offset >= window ? 1 : 0;
                Assert.True(expected == rec.Commits, $"W={window}, {mode}, don't at +{offset}: {rec.Commits} commits");
                Assert.Equal(1 - expected, buffer.Counters.Negated);
                Assert.Equal(expected, buffer.Counters.LateCancels);   // after the commit it is too late: nothing is undone
                Assert.Equal(0, rec.OutsideActive);
            }
        }
    }

    [Fact]
    public void ACommandCommitsAtTheEndOfItsWindowsLastFrame()
    {
        var rec = new Recorder();
        var buffer = Drive.Buffer(rec, 4, 3);
        Drive.Frame(buffer, TurnEvent.Cmd(5));
        Assert.Equal(TurnPhase.Startup, buffer.Phase);
        Drive.Ticks(buffer, 2);
        Assert.Equal((TurnPhase.Startup, 0L), (buffer.Phase, rec.Commits));
        Drive.Ticks(buffer, 1);   // frame 3 = 0 + 4 - 1
        Assert.Equal((TurnPhase.Hitstop, 1L), (buffer.Phase, rec.Commits));
        Drive.Ticks(buffer, 3);
        Assert.Equal(TurnPhase.Idle, buffer.Phase);
    }

    [Fact]
    public void AnEscalatedCommandWaitsForItsApproval()
    {
        foreach (var mode in new[] { PreviewMode.Speculative, PreviewMode.Serial })
        {
            var rec = new Recorder();
            var buffer = Drive.Buffer(rec, 4, 3, mode);
            Drive.Frame(buffer, TurnEvent.Cmd(9, 0, TurnFlags.NeedsApproval));
            Drive.Ticks(buffer, 50);
            Assert.Equal((TurnPhase.Startup, true, 0L), (buffer.Phase, buffer.HoldOpen, rec.Commits));
            Drive.Frame(buffer, TurnEvent.Of(TurnKind.Approve));
            Assert.Equal(1, rec.Commits);

            // A bare escalation holds a plain pending command; a cancel during the hold drops it.
            Drive.Frame(buffer, TurnEvent.Cmd(10));
            Drive.Frame(buffer, TurnEvent.Of(TurnKind.Escalate));
            Drive.Ticks(buffer, 20);
            Assert.Equal(1, rec.Commits);
            Drive.Frame(buffer, TurnEvent.Of(TurnKind.Cancel));
            Drive.Settle(buffer);
            Assert.Equal((1L, 0), (rec.Commits, rec.CommitsById[10]));

            // The control: the same command without the flag commits when its window closes.
            Drive.Pair(buffer, TurnEvent.Cmd(11), TurnEvent.Of(TurnKind.Approve), 1);
            Assert.Equal(1, rec.CommitsById[11]);
            Assert.Equal(0, rec.OutsideActive);
        }
    }

    [Fact]
    public void AGuardFailureACancelAndASupersedingCommandDropThePendingOneForFree()
    {
        var rec = new Recorder();
        var buffer = Drive.Buffer(rec);
        Drive.Pair(buffer, TurnEvent.Cmd(20), TurnEvent.Of(TurnKind.GuardFail), 2);
        Drive.Pair(buffer, TurnEvent.Cmd(21), TurnEvent.Of(TurnKind.Cancel), 1);
        Drive.Pair(buffer, TurnEvent.Cmd(22), TurnEvent.Cmd(23), 3);
        Assert.Equal((0, 0, 0, 1), (rec.CommitsById[20], rec.CommitsById[21], rec.CommitsById[22], rec.CommitsById[23]));
        var c = buffer.Counters;
        Assert.Equal((1L, 1L, 1L), (c.GuardFailed, c.Cancelled, c.Superseded));
    }
}

[Trait("Brick", "W1B_TurnBuffer")]
public class HitstopTests
{
    /// <summary>A burst: the command, then the same command again in every frame of a 3-frame Hitstop.</summary>
    private static long Burst(int hitstop)
    {
        var rec = new Recorder();
        var buffer = Drive.Buffer(rec, 4, hitstop);
        Drive.Frame(buffer, TurnEvent.Cmd(42, 1));
        Drive.Ticks(buffer, 3);                       // commits at the end of frame 3
        for (int k = 0; k < 3; k++) Drive.Frame(buffer, TurnEvent.Cmd(42, 1));   // frames 4, 5, 6
        Drive.Settle(buffer);
        Assert.Equal(0, rec.OutsideActive);
        return rec.Commits;
    }

    [Fact]
    public void ADuplicateBurstInHitstopFiresOnce() => Assert.Equal(1, Burst(3));

    [Fact]
    public void WithAHitstopOfZeroTheSameBurstFiresTwice() => Assert.Equal(2, Burst(0));

    [Fact]
    public void HitstopSuppressesOnlyTheSameCommandAndOnlyForItsFrames()
    {
        var rec = new Recorder();
        var buffer = Drive.Buffer(rec, 2, 3);
        Drive.Frame(buffer, TurnEvent.Cmd(5, 0));
        Drive.Ticks(buffer, 1);                                   // commits at the end of frame 1
        Drive.Frame(buffer, TurnEvent.Cmd(5, 1));                 // another scope: another command
        Drive.Settle(buffer);
        Assert.Equal((2, 0L), (rec.CommitsById[5], buffer.Counters.Suppressed));

        rec = new Recorder();
        buffer = Drive.Buffer(rec, 2, 3);
        Drive.Frame(buffer, TurnEvent.Cmd(6));
        Drive.Ticks(buffer, 1);                                   // commit in frame 1; Hitstop frames 2, 3, 4
        Drive.Ticks(buffer, 3);
        Drive.Frame(buffer, TurnEvent.Cmd(6));                    // frame 5: after the Hitstop, it runs again
        Drive.Settle(buffer);
        Assert.Equal((2, 0L), (rec.CommitsById[6], buffer.Counters.Suppressed));
    }

    [Fact]
    public void ACancelledCommandThatStartedInHitstopFallsBackIntoIt()
    {
        var rec = new Recorder();
        var buffer = Drive.Buffer(rec, 4, 6);
        Drive.Frame(buffer, TurnEvent.Cmd(30));
        Drive.Ticks(buffer, 3);                                   // commit at frame 3; Hitstop until frame 9
        Drive.Frame(buffer, TurnEvent.Cmd(31));                   // frame 4
        Drive.Frame(buffer, TurnEvent.Of(TurnKind.Negation));     // frame 5
        Assert.Equal(TurnPhase.Hitstop, buffer.Phase);
        Drive.Frame(buffer, TurnEvent.Cmd(30));                   // frame 6: still suppressed
        Drive.Settle(buffer);
        Assert.Equal((1, 0), (rec.CommitsById[30], rec.CommitsById[31]));
    }
}

[Trait("Brick", "W1B_TurnBuffer")]
public class RingTests
{
    [Fact]
    public void PushingAHundredKeepsTheNewestSixteenAndAllocatesNothing()
    {
        var ring = default(EventRing);
        for (int i = 0; i < 100; i++) ring.Push(TurnEvent.Cmd(i), i);   // warm-up
        ring.Clear();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) ring.Push(TurnEvent.Cmd(i), i);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, bytes);
        Assert.Equal((100L, 16, 84L), (ring.Pushed, ring.Count, ring.OldestSeq));
        for (int k = 0; k < 16; k++)
        {
            Assert.Equal(84 + k, ring[k].Event.Command);
            Assert.Equal(84 + k, ring[k].Seq);
            Assert.True(ring.TryGet(84 + k, out var s) && s.Event.Command == 84 + k);
        }
        Assert.False(ring.TryGet(83, out _));
        Assert.False(ring.TryGet(100, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => ring[16]);

        // The control: a growing list keeps all 100 and allocates.
        before = GC.GetAllocatedBytesForCurrentThread();
        var list = new List<TurnEvent>();
        for (int i = 0; i < 100; i++) list.Add(TurnEvent.Cmd(i));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before > 0);
        Assert.Equal(100, list.Count);
    }

    [Fact]
    public void TheBuffersRingKeepsTheNewestSixteenOfAHundredPushedBetweenTicks()
    {
        var rec = new Recorder();
        var buffer = Drive.Buffer(rec);
        for (int i = 0; i < 100; i++) buffer.Push(TurnEvent.Cmd(100 + i));
        Assert.Equal(16, buffer.Ring.Count);
        Assert.Equal(184, buffer.Ring[0].Event.Command);
        buffer.Tick();
        var c = buffer.Counters;
        Assert.Equal((84L, 16L), (c.Dropped, c.Processed));
        Drive.Settle(buffer);
        Assert.Equal(1, rec.Commits);
        Assert.Equal(1, rec.CommitsById[199]);   // each newer command superseded the one before it
    }

    /// <summary>A "don't" overwritten before a tick could read it: the pending command's start left the ring too, so it
    /// is dropped, fail closed. The controls: with one event fewer nothing is lost and the "don't" cancels; with the
    /// same burst and no "don't", the command is dropped all the same (the rule's cost).</summary>
    [Theory]
    [InlineData(PreviewMode.Speculative)]
    [InlineData(PreviewMode.Serial)]
    public void APendingCommandWhoseStartLeftTheRingIsDroppedFailClosed(PreviewMode mode)
    {
        long Run(bool negation, int approvals, out TurnCounters counters)
        {
            var rec = new Recorder();
            var buffer = Drive.Buffer(rec, 4, 3, mode);
            Drive.Frame(buffer, TurnEvent.Cmd(77));
            if (negation) buffer.Push(TurnEvent.Of(TurnKind.Negation));
            for (int i = 0; i < approvals; i++) buffer.Push(TurnEvent.Of(TurnKind.Approve));
            buffer.Tick();
            Drive.Settle(buffer);
            counters = buffer.Counters;
            return rec.Commits;
        }

        Assert.Equal(0, Run(negation: true, approvals: 16, out var lost));
        Assert.Equal((1L, 1L), (lost.Dropped, lost.RingLost));
        Assert.Equal(0, Run(negation: true, approvals: 14, out var kept));
        Assert.Equal((0L, 0L, 1L), (kept.Dropped, kept.RingLost, kept.Negated));
        Assert.Equal(1, Run(negation: false, approvals: 15, out _));
        Assert.Equal(0, Run(negation: false, approvals: 16, out var cost));
        Assert.Equal(1, cost.RingLost);
    }

    [Fact]
    public void PushingFromInsideATickIsRefused()
    {
        TurnRingBuffer? buffer = null;
        var effects = new ReentrantEffects(() => buffer!.Push(TurnEvent.Cmd(1)));
        buffer = Drive.Buffer(effects, 1, 0);
        Drive.Frame(buffer, TurnEvent.Cmd(2));
        Assert.IsType<InvalidOperationException>(effects.Caught);
    }

    private sealed class ReentrantEffects(Action push) : ITurnEffects
    {
        public Exception? Caught { get; private set; }

        public void Commit(in TurnCommand command, in PreviewState preview, TurnPhase phase)
        {
            try { push(); }
            catch (InvalidOperationException e) { Caught = e; }
        }
    }
}

[Trait("Brick", "W1B_TurnBuffer")]
public class RollbackTests
{
    [Fact]
    public void TheSnapshotIsTakenBeforeThePreviewAndARollbackReSimulatesFromTheRing()
    {
        var rec = new Recorder();
        var buffer = Drive.Buffer(rec, 4, 3);
        Drive.Frame(buffer, TurnEvent.Cmd(50, 2, TurnFlags.NeedsApproval));
        Assert.True(buffer.Capture().HasPreview);
        var snap = buffer.LastSnapshot;
        Assert.Equal((TurnPhase.Idle, false), (snap.Phase, snap.HasPreview));
        Drive.Frame(buffer, TurnEvent.Cmd(50, 2));              // a duplicate: kept, no rollback
        Drive.Frame(buffer, TurnEvent.Of(TurnKind.Approve));
        Drive.Frame(buffer, TurnEvent.Correct(51, 2));           // frame 3: a misprediction, before the window closes
        var c = buffer.Counters;
        Assert.Equal((1L, 4L), (c.Rollbacks, c.Replayed));       // the start, the duplicate, the approval, the correction
        Assert.Equal(51, buffer.Pending.Id);
        Assert.False(buffer.HoldOpen);                           // the correction carries no approval flag
        Assert.Equal(1 + (51 & 3), c.PreviewUnits - c.DiscardedUnits);   // only the correction's preview is kept
        Drive.Settle(buffer);
        Assert.Equal((0, 1, 1L), (rec.CommitsById[50], rec.CommitsById[51], rec.Commits));
    }

    /// <summary>Speculation changes how much preview work is done and thrown away, never what commits: on seeded
    /// streams both modes make the same commits, with the same previews, in the same order, and as many as the
    /// stream's own count says.</summary>
    [Theory]
    [InlineData(1UL, 4, 3)]
    [InlineData(2UL, 2, 0)]
    [InlineData(3UL, 1, 1)]
    [InlineData(4UL, 6, 2)]
    public void BothModesCommitTheSameOnSeededStreams(ulong seed, int window, int hitstop)
    {
        var spec = SyntheticDriver.Run(seed, 2_000, new TurnBufferOptions(window, hitstop, PreviewMode.Speculative));
        var serial = SyntheticDriver.Run(seed, 2_000, new TurnBufferOptions(window, hitstop, PreviewMode.Serial));
        Assert.Equal(spec.ExpectedCommits, spec.Commits);
        Assert.Equal(serial.ExpectedCommits, serial.Commits);
        Assert.Equal((spec.Commits, spec.Checksum, spec.Frames), (serial.Commits, serial.Checksum, serial.Frames));
        Assert.Equal((0L, 0L), (spec.OutsideActive, serial.OutsideActive));
        Assert.True(spec.Counters.Rollbacks > 0 && spec.Counters.Replayed > spec.Counters.Rollbacks);
        Assert.True(serial.Counters.DiscardedUnits < spec.Counters.DiscardedUnits);
        if (window > 1) Assert.Equal(0, spec.Counters.CommitFrameUnits);   // speculation keeps the preview off the commit's frame
        Assert.True(serial.Counters.CommitFrameUnits > 0);
    }
}

[Trait("Brick", "W1B_TurnBuffer")]
public class ResetTests
{
    private static SyntheticRun Valid(TurnRingBuffer buffer, CountingEffects effects)
    {
        effects.Clear();
        var stream = new SyntheticTurns(7, 300, buffer.Options.CancelWindow, buffer.Options.Hitstop);
        Span<TurnEvent> events = stackalloc TurnEvent[4];
        return SyntheticDriver.Drive(stream, buffer, effects, events);
    }

    /// <summary>A trap: a commit of the valid stream's commands, a held command started inside its Hitstop, and 40
    /// events pushed but never ticked. It leaves state everywhere.</summary>
    private static void Trap(TurnRingBuffer buffer)
    {
        for (int id = 1; id <= SyntheticTurns.Commands; id++) Drive.Pair(buffer, TurnEvent.Cmd(id, id & 3), TurnEvent.Of(TurnKind.Approve), 1);
        Drive.Frame(buffer, TurnEvent.Cmd(9, 1));
        Drive.Ticks(buffer, buffer.Options.CancelWindow - 1);
        Drive.Frame(buffer, TurnEvent.Cmd(12, 3, TurnFlags.NeedsApproval));
        for (int i = 0; i < 40; i++) buffer.Push(TurnEvent.Cmd(9, 1));
    }

    [Theory]
    [InlineData(PreviewMode.Speculative)]
    [InlineData(PreviewMode.Serial)]
    public void ValidThenTrapThenValidGivesTheSameResult(PreviewMode mode)
    {
        var effects = new CountingEffects();
        var buffer = new TurnRingBuffer(new TurnBufferOptions(4, 3, mode), new SyntheticPreview(), effects);
        var fresh = buffer.Capture();
        var first = Valid(buffer, effects);
        Assert.Equal(first.ExpectedCommits, first.Commits);
        buffer.Reset();
        Trap(buffer);
        Assert.Equal(TurnPhase.Startup, buffer.Phase);
        buffer.Reset();
        Assert.Equal(fresh, buffer.Capture());
        Assert.Equal(default(TurnSnapshot), buffer.LastSnapshot);
        Assert.Equal((0, 0L, 0), (buffer.Ring.Count, buffer.Ring.Pushed, buffer.Frame));
        Assert.Equal(default(TurnCounters), buffer.Counters);
        var again = Valid(buffer, effects);
        Assert.Equal(first, again);

        // The control: without the reset, the trap's state changes the valid run.
        buffer.Reset();
        Trap(buffer);
        Assert.NotEqual(first, Valid(buffer, effects));
    }
}
