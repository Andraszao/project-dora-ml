using Doryn.Tensors;
using Xunit;

namespace Doryn.PostHorizon.W1B_TurnBuffer;

[Trait("Brick", "W1B_TurnBuffer")]
public class ProtectionTests
{
    /// <summary>Fills the arena with keys 0..63 (protected or not), then floods it with 100 more writes and polls the
    /// trigger after each. Returns how many of the first 64 keys still read their value.</summary>
    private static int Flood(ProtectedArena arena, EntryFlags first, EntryFlags flood)
    {
        for (int k = 0; k < ProtectedArena.Capacity; k++) Assert.Equal(PutResult.Inserted, arena.Put(k, 1000 + k, first));
        for (int k = 100; k < 200; k++)
        {
            arena.Put(k, k, flood);
            arena.Put(k % ProtectedArena.Capacity, 5, EntryFlags.None);   // an overwrite of a first key
            arena.SetIdle(true);
            arena.Poll();
        }
        int kept = 0;
        for (int k = 0; k < ProtectedArena.Capacity; k++)
            if (arena.TryGet(k, out int v) && v == 1000 + k) kept++;
        return kept;
    }

    [Fact]
    public void AnArenaFloodedWithProtectedEntriesLosesNone()
    {
        var arena = new ProtectedArena();
        Assert.Equal(64, Flood(arena, EntryFlags.Protected, EntryFlags.Protected));
        var c = arena.Counters;
        Assert.Equal((100L, 100L, 0L, 0L), (c.RefusedFull, c.RefusedProtected, c.Evicted, c.Superseded));
        Assert.Equal((64, 0), (arena.LiveCount, arena.QuarantineCount));
        Assert.True(c.Wakes >= 100);
    }

    /// <summary>The negative control: the same flood over unprotected entries loses them.</summary>
    [Fact]
    public void TheUnguardedControlLosesEntries()
    {
        var arena = new ProtectedArena();
        int kept = Flood(arena, EntryFlags.None, EntryFlags.None);
        Assert.True(kept < 64, $"the unguarded control kept all {kept}");
        Assert.True(arena.Counters.Evicted > 0);
    }

    [Fact]
    public void UnderPressureOnlyUnprotectedEntriesAreEvictedFillersFirst()
    {
        var arena = new ProtectedArena();
        for (int k = 0; k < 32; k++) arena.Put(k, k, EntryFlags.Protected);
        for (int k = 32; k < 48; k++) arena.Put(k, k, EntryFlags.None);
        for (int k = 48; k < 64; k++) arena.Put(k, k, EntryFlags.Filler);
        Assert.Equal(PutResult.InsertedAfterEviction, arena.Put(500, 1, EntryFlags.None));
        Assert.False(arena.TryPeek(48, out _));                  // the first filler went first
        Assert.True(arena.Poll());                               // the load is at least 80%
        Assert.Equal(ProtectedArena.WakeLoad - 1, arena.LiveCount);
        for (int k = 0; k < 32; k++) Assert.True(arena.TryPeek(k, out _));
        for (int k = 32; k < 48; k++) Assert.True(arena.TryPeek(k, out _));   // the fillers covered the whole relief
        for (int k = 0; k < 200; k++) arena.Put(1000 + k, k, EntryFlags.None);
        for (int k = 0; k < 32; k++) Assert.True(arena.TryGet(k, out int v) && v == k);
    }

    [Fact]
    public void OnlyAnExplicitReleaseRemovesAProtectedEntry()
    {
        var arena = new ProtectedArena();
        arena.Put(1, 10, EntryFlags.Protected);
        Assert.Equal(PutResult.RefusedProtected, arena.Put(1, 11, EntryFlags.None));
        Assert.Equal(PutResult.RefusedProtected, arena.Put(1, 12, EntryFlags.Protected));
        Assert.True(arena.TryGet(1, out int v) && v == 10);
        Assert.Equal(0, arena.QuarantineCount);
        Assert.True(arena.Release(1));
        Assert.False(arena.TryGet(1, out _));
        Assert.False(arena.Release(1));
        Assert.Equal(PutResult.Inserted, arena.Put(1, 11, EntryFlags.None));
    }
}

[Trait("Brick", "W1B_TurnBuffer")]
public class QuarantineTests
{
    [Fact]
    public void AnOverwrittenValueLeavesTheLiveReadsAtOnce()
    {
        var arena = new ProtectedArena();
        arena.Put(7, 1, EntryFlags.None);
        Assert.Equal(PutResult.Superseded, arena.Put(7, 2, EntryFlags.None));
        Assert.True(arena.TryGet(7, out int v) && v == 2);
        Span<ArenaEntry> live = stackalloc ArenaEntry[ProtectedArena.Capacity];
        Assert.Equal(1, arena.CopyLive(live));
        Assert.Equal((7, 2, (byte)0), (live[0].Key, live[0].Value, live[0].Header.Superseded));
        Assert.Equal((1, 1), (arena.LiveCount, arena.QuarantineCount));
        Assert.Equal(PromoteResult.Accepted, arena.Promote(7, out var promoted));
        Assert.Equal(2, promoted.Value);
    }

    [Fact]
    public void ATurnsOverwritesAreRestorableOnlyInStartupAndOnlyUntilSealed()
    {
        var arena = new ProtectedArena();
        arena.Put(7, 1, EntryFlags.None);
        arena.Put(7, 2, EntryFlags.None);
        arena.Put(7, 3, EntryFlags.None);
        foreach (var phase in new[] { TurnPhase.Idle, TurnPhase.Active, TurnPhase.Hitstop })
        {
            Assert.Equal(RestoreResult.RefusedPhase, arena.TryRestore(7, phase));
            Assert.True(arena.TryGet(7, out int now) && now == 3);
        }
        Assert.Equal(RestoreResult.Restored, arena.TryRestore(7, TurnPhase.Startup));
        Assert.True(arena.TryGet(7, out int v) && v == 1);        // the value before the turn, not the turn's 2
        Assert.Equal(0, arena.QuarantineCount);
        Assert.Equal(RestoreResult.NotFound, arena.TryRestore(7, TurnPhase.Startup));

        // The next turn overwrites and commits (Seal): its old value is gone for good.
        arena.Put(7, 4, EntryFlags.None);
        arena.Seal();
        Assert.Equal(RestoreResult.NotFound, arena.TryRestore(7, TurnPhase.Startup));
        Assert.True(arena.TryGet(7, out v) && v == 4);
    }

    [Fact]
    public void ARestoreNeverRemovesAProtectedEntry()
    {
        var arena = new ProtectedArena();
        arena.Put(8, 1, EntryFlags.None);
        arena.Put(8, 2, EntryFlags.None);
        Assert.Equal(PutResult.Hit, arena.Put(8, 2, EntryFlags.Protected));   // a hit may raise the protection
        Assert.Equal(RestoreResult.RefusedProtected, arena.TryRestore(8, TurnPhase.Startup));
        Assert.True(arena.TryGet(8, out int v) && v == 2);
    }

    [Fact]
    public void SupersedingRecyclesTheSlotAndADigestPurgesOnlySealedQuarantine()
    {
        var arena = new ProtectedArena();
        for (int n = 0; n < 1_000; n++) arena.Put(3, n, EntryFlags.None);
        Assert.Equal((1, ProtectedArena.QuarantineCapacity), (arena.LiveCount, arena.QuarantineCount));
        Assert.Equal(999 - ProtectedArena.QuarantineCapacity, arena.Counters.QuarantineDropped);
        Assert.True(arena.Poll());
        Assert.Equal((0L, ProtectedArena.QuarantineCapacity), (arena.Counters.Purged, arena.QuarantineCount));   // still restorable
        arena.Seal();
        arena.Put(3, -1, EntryFlags.None);
        arena.Put(3, -2, EntryFlags.None);
        Assert.True(arena.Poll());
        // The two new values overwrote two sealed ones in the ring; the other 14 sealed ones are purged.
        Assert.Equal((14L, 2), (arena.Counters.Purged, arena.QuarantineCount));
        Assert.Equal(RestoreResult.Restored, arena.TryRestore(3, TurnPhase.Startup));
        Assert.True(arena.TryGet(3, out int v) && v == 999);
    }
}

[Trait("Brick", "W1B_TurnBuffer")]
public class TriggerTests
{
    [Fact]
    public void AShortUnpressuredSixEntryStreamWakesTheTriggerZeroTimes()
    {
        var arena = new ProtectedArena();
        (int Key, int Value)[] stream = [(1, 1), (2, 2), (3, 3), (1, 4), (4, 4), (5, 5)];   // one key superseded
        var before = new ArenaEntry[ProtectedArena.Capacity];
        var after = new ArenaEntry[ProtectedArena.Capacity];
        foreach (var (k, value) in stream)
        {
            arena.Put(k, value, EntryFlags.None);
            Assert.Equal(0, arena.PressureSignal);
            int n = arena.CopyLive(before);
            Assert.False(arena.Poll());
            Assert.Equal(n, arena.CopyLive(after));
            Assert.Equal(before, after);                         // asleep, a poll changes nothing
        }
        Assert.Equal(0, arena.Counters.Wakes);

        // The control: a second superseded key wakes it, once.
        arena.Put(2, 6, EntryFlags.None);
        Assert.Equal(2, arena.PressureSignal);
        Assert.True(arena.Poll());
        Assert.False(arena.Poll());
        Assert.Equal(1, arena.Counters.Wakes);
    }

    [Fact]
    public void TheLoadWakesItAtEightyPercentAndNotBelow()
    {
        Assert.Equal(52, ProtectedArena.WakeLoad);
        var arena = new ProtectedArena();
        for (int k = 0; k < 51; k++) arena.Put(k, k, EntryFlags.Protected);
        Assert.Equal(0, arena.PressureSignal);
        Assert.False(arena.Poll());
        arena.Put(51, 51, EntryFlags.Protected);
        Assert.Equal(1, arena.PressureSignal);
        Assert.True(arena.Poll());
        Assert.Equal(52, arena.LiveCount);                       // all protected: none evicted
    }

    [Fact]
    public void TheIdleFlagWakesItOnce()
    {
        var arena = new ProtectedArena();
        arena.Put(1, 1, EntryFlags.None);
        arena.SetIdle(true);
        Assert.Equal(4, arena.PressureSignal);
        Assert.True(arena.Poll());
        Assert.False(arena.Poll());
        Assert.Equal(1, arena.TryPeek(1, out var e) ? e.Header.Age : -1);   // the survivor aged
    }
}

[Trait("Brick", "W1B_TurnBuffer")]
public class DerivedGuardTests
{
    private static ArenaEntry[] Offers(bool withDerived)
    {
        var rng = new SplitMix64(228);
        var offers = new ArenaEntry[1_000];
        for (int i = 0; i < offers.Length; i++)
            offers[i] = new ArenaEntry(i, rng.NextInt(1000), new EntryHeader { Derived = (byte)(withDerived ? rng.NextInt(2) : 0), HitCount = rng.NextInt(5) });
        return offers;
    }

    [Fact]
    public void EveryDerivedPromotionIsRefused()
    {
        var arena = new ProtectedArena();
        var offers = Offers(withDerived: true);
        int derived = 0, refused = 0, accepted = 0;
        foreach (var e in offers)
        {
            derived += e.Header.Derived;
            var verdict = arena.Offer(in e);
            if (verdict == PromoteResult.RefusedDerived) refused++;
            if (verdict == PromoteResult.Accepted) accepted++;
            Assert.Equal(e.Header.Derived == 1 ? PromoteResult.RefusedDerived : PromoteResult.Accepted, verdict);
        }
        Assert.True(derived > 400 && derived < 600);
        Assert.Equal((derived, offers.Length - derived), (refused, accepted));
        Assert.Equal(((long)accepted, (long)refused), (arena.Counters.PromotionsAccepted, arena.Counters.PromotionsRefused));

        // The control: the same entries with the bit at 0 are all accepted, so the refusals were the bit's.
        Assert.All(Offers(withDerived: false), e => Assert.Equal(PromoteResult.Accepted, ProtectedArena.Judge(in e)));
    }

    [Fact]
    public void ALiveDerivedEntryStaysDerivedAndASupersededOneIsStale()
    {
        var arena = new ProtectedArena();
        arena.Put(1, 10, EntryFlags.Derived);
        Assert.Equal(PutResult.Hit, arena.Put(1, 10, EntryFlags.None));   // a hit does not launder it
        Assert.Equal(PromoteResult.RefusedDerived, arena.Promote(1, out _));
        Assert.Equal(PromoteResult.NotFound, arena.Promote(2, out _));
        var stale = new ArenaEntry(3, 3, new EntryHeader { Superseded = 1 });
        Assert.Equal(PromoteResult.RefusedSuperseded, arena.Offer(in stale));
    }
}

[Trait("Brick", "W1B_TurnBuffer")]
public class ArenaResetTests
{
    private static (ArenaCounters, int, int, int, long) Valid(ProtectedArena arena)
    {
        var rng = new SplitMix64(99);
        long sum = 0;
        for (int i = 0; i < 2_000; i++)
        {
            int key = rng.NextInt(80);
            var flags = (EntryFlags)rng.NextInt(8);
            int op = rng.NextInt(10);
            if (op < 6) sum += (long)arena.Put(key, rng.NextInt(4), flags);
            else if (op < 8) sum += arena.TryGet(key, out int v) ? v + 1 : 0;
            else if (op < 9) sum += (long)arena.TryRestore(key, TurnPhase.Startup);
            else arena.Seal();
            if (arena.Poll()) sum += 1_000;
        }
        return (arena.Counters, arena.LiveCount, arena.QuarantineCount, arena.PressureSignal, sum);
    }

    /// <summary>A trap: the arena flooded with protected entries, the quarantine full of restorable values, the idle flag set.</summary>
    private static void Trap(ProtectedArena arena)
    {
        for (int k = 0; k < 70; k++) arena.Put(k, k, EntryFlags.Protected | EntryFlags.Derived);
        arena.Release(0);
        for (int n = 0; n < 40; n++) arena.Put(0, n, EntryFlags.None);
        arena.SetIdle(true);
    }

    [Fact]
    public void ValidThenTrapThenValidGivesTheSameResult()
    {
        var arena = new ProtectedArena();
        var first = Valid(arena);
        arena.Reset();
        Trap(arena);
        arena.Reset();
        Assert.Equal((0, 0, 0, default(ArenaCounters)), (arena.LiveCount, arena.QuarantineCount, arena.PressureSignal, arena.Counters));
        Assert.Equal(first, Valid(arena));

        // The control: without the reset, the trap's state changes the valid run.
        arena.Reset();
        Trap(arena);
        Assert.NotEqual(first, Valid(arena));
    }
}
