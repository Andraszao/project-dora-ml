using System.Runtime.CompilerServices;

namespace Doryn.PostHorizon.W1B_TurnBuffer;

/// <summary>An entry's header. The four flags are bytes that read 0 or 1.</summary>
public record struct EntryHeader
{
    /// <summary>Digests the entry has survived.</summary>
    public int Age;

    /// <summary>The arena's logical clock at the entry's last write or read hit.</summary>
    public long LastHit;

    public int HitCount;

    /// <summary>1 once the key was overwritten: the entry then lives only in the quarantine ring.</summary>
    public byte Superseded;

    /// <summary>1 for a low-information entry: evicted before any other.</summary>
    public byte Filler;

    /// <summary>1: never quarantined and never evicted. Negations ("don't", "not", "never"), safety and approval
    /// flags, unresolved live $N registers, root markers. Only an explicit <see cref="ProtectedArena.Release"/> removes it.</summary>
    public byte ProtectedBit;

    /// <summary>1 for an entry computed from other entries: never promoted as ground truth.</summary>
    public byte Derived;
}

/// <summary>One entry: a key id, a value id and the header. Ids are the host's.</summary>
public record struct ArenaEntry
{
    public int Key;
    public int Value;
    public EntryHeader Header;

    public ArenaEntry(int key, int value, EntryHeader header) => (Key, Value, Header) = (key, value, header);
}

/// <summary>The flags a write gives a new entry.</summary>
[Flags]
public enum EntryFlags : byte
{
    None = 0,
    Protected = 1,
    Derived = 2,
    Filler = 4,
}

public enum PutResult : byte
{
    /// <summary>A new key, in a free slot.</summary>
    Inserted,

    /// <summary>A new key, after the coldest unprotected entry was evicted.</summary>
    InsertedAfterEviction,

    /// <summary>The key already held this value: a hit.</summary>
    Hit,

    /// <summary>The key held another value: the old entry went to quarantine, the new one is live.</summary>
    Superseded,

    /// <summary>The key's live entry is protected: the write is refused and the entry kept.</summary>
    RefusedProtected,

    /// <summary>Every live entry is protected and no slot is free: the write is refused.</summary>
    RefusedFull,
}

public enum RestoreResult : byte
{
    Restored,

    /// <summary>No restorable quarantined value of the key (none, or its turn already committed).</summary>
    NotFound,

    /// <summary>A restore outside <see cref="TurnPhase.Startup"/>: the turn has committed (or there is none).</summary>
    RefusedPhase,

    /// <summary>The key's live entry is protected.</summary>
    RefusedProtected,

    /// <summary>No slot free and every live entry protected.</summary>
    RefusedFull,
}

public enum PromoteResult : byte
{
    Accepted,
    NotFound,

    /// <summary>The entry is derived: it may not become ground truth (no self-consuming drift).</summary>
    RefusedDerived,

    /// <summary>The entry was superseded: a stale value is not ground truth either.</summary>
    RefusedSuperseded,
}

/// <summary>What the arena did, counted.</summary>
public record struct ArenaCounters
{
    public long Inserted;
    public long Hits;
    public long Superseded;
    public long Evicted;
    public long RefusedProtected;
    public long RefusedFull;
    public long QuarantineDropped;
    public long Restored;
    public long Purged;
    public long Released;
    public long PromotionsAccepted;
    public long PromotionsRefused;
    public long Wakes;
}

/// <summary>
/// A fixed arena of 64 entries for a host's turn memory (W1B). An entry whose protected bit is 1 is never quarantined
/// or evicted; the check comes first wherever an entry could be. Overwriting a key moves the old entry to a 16-slot
/// quarantine ring at once, out of every live read; during <see cref="TurnPhase.Startup"/> the turn's own overwrites
/// can be undone with <see cref="TryRestore"/>, and <see cref="Seal"/> (the turn went Active) ends that. A pressure
/// trigger sleeps on one integer compare and wakes only when the load is at least 80%, at least 2 keys were superseded
/// since the last digest, or the host set the Hitstop/idle flag. A derived entry is never promoted as ground truth.
/// <para>No residue digest: requests are a few hundred bytes. Every operation allocates nothing.</para>
/// </summary>
public sealed class ProtectedArena
{
    public const int Capacity = 64;
    public const int QuarantineCapacity = 16;

    /// <summary>80% of the capacity, rounded up: 52 of 64.</summary>
    public const int WakeLoad = (Capacity * 4 + 4) / 5;

    public const int WakeSuperseded = 2;

    private struct Slot
    {
        public ArenaEntry Entry;
        public byte Used;
        public byte Restorable;
    }

    [InlineArray(Capacity)]
    private struct Slots
    {
        private Slot _first;
    }

    [InlineArray(QuarantineCapacity)]
    private struct QuarantineSlots
    {
        private Slot _first;
    }

    private Slots _slots;
    private QuarantineSlots _quarantine;
    private long _quarantined;
    private int _live;
    private long _clock;
    private int _supersededSinceDigest;
    private bool _idle;
    private int _signal;
    private ArenaCounters _counters;

    public int LiveCount => _live;

    /// <summary>Superseded entries still in the quarantine ring.</summary>
    public int QuarantineCount
    {
        get
        {
            int n = 0;
            for (int i = 0; i < QuarantineCapacity; i++) n += _quarantine[i].Used;
            return n;
        }
    }

    /// <summary>The trigger's one integer: 0 while asleep; bit 1 load, bit 2 superseded keys, bit 4 the idle flag.</summary>
    public int PressureSignal => _signal;

    public ArenaCounters Counters => _counters;

    /// <summary>Writes a key's value. See <see cref="PutResult"/>; a protected live entry is never overwritten.</summary>
    public PutResult Put(int key, int value, EntryFlags flags)
    {
        _clock++;
        int at = Find(key);
        if (at >= 0)
        {
            ref Slot s = ref _slots[at];
            if (s.Entry.Value == value)
            {
                // A hit. It may raise the protection; it never clears a flag (a derived value stays derived).
                s.Entry.Header.HitCount++;
                s.Entry.Header.LastHit = _clock;
                if ((flags & EntryFlags.Protected) != 0) s.Entry.Header.ProtectedBit = 1;
                _counters.Hits++;
                return PutResult.Hit;
            }
            // The protected bit first: a protected entry is never superseded, so never quarantined.
            bool guarded = s.Entry.Header.ProtectedBit == 1;
            if (guarded)
            {
                _counters.RefusedProtected++;
                return PutResult.RefusedProtected;
            }
            Quarantine(in s.Entry);
            s.Entry = Fresh(key, value, flags);
            _supersededSinceDigest++;
            _counters.Superseded++;
            UpdateSignal();
            return PutResult.Superseded;
        }

        var result = PutResult.Inserted;
        int free = FreeSlot();
        if (free < 0)
        {
            free = Victim();
            if (free < 0)
            {
                _counters.RefusedFull++;
                return PutResult.RefusedFull;
            }
            Evict(free);
            result = PutResult.InsertedAfterEviction;
        }
        _slots[free] = new Slot { Entry = Fresh(key, value, flags), Used = 1 };
        _live++;
        _counters.Inserted++;
        UpdateSignal();
        return result;
    }

    /// <summary>A key's live value. Quarantined (superseded) values are never read here.</summary>
    public bool TryGet(int key, out int value)
    {
        _clock++;
        int at = Find(key);
        if (at < 0)
        {
            value = 0;
            return false;
        }
        ref Slot s = ref _slots[at];
        s.Entry.Header.HitCount++;
        s.Entry.Header.LastHit = _clock;
        value = s.Entry.Value;
        return true;
    }

    /// <summary>A key's live entry, without counting a hit.</summary>
    public bool TryPeek(int key, out ArenaEntry entry)
    {
        int at = Find(key);
        entry = at >= 0 ? _slots[at].Entry : default;
        return at >= 0;
    }

    /// <summary>
    /// Undoes the current turn's overwrites of a key: the value the key held before the turn (its oldest restorable
    /// quarantined value) becomes live again, and the turn's later values of it are dropped. Only in
    /// <see cref="TurnPhase.Startup"/>, and only until <see cref="Seal"/>.
    /// </summary>
    public RestoreResult TryRestore(int key, TurnPhase phase)
    {
        if (phase != TurnPhase.Startup) return RestoreResult.RefusedPhase;
        int q = OldestRestorable(key);
        if (q < 0) return RestoreResult.NotFound;
        _clock++;
        int at = Find(key);
        if (at >= 0)
        {
            if (_slots[at].Entry.Header.ProtectedBit == 1) return RestoreResult.RefusedProtected;
        }
        else
        {
            at = FreeSlot();
            if (at < 0)
            {
                at = Victim();
                if (at < 0) return RestoreResult.RefusedFull;
                Evict(at);
            }
            _live++;
        }
        var entry = _quarantine[q].Entry;
        entry.Header.Superseded = 0;
        entry.Header.LastHit = _clock;
        _slots[at] = new Slot { Entry = entry, Used = 1 };
        for (int i = 0; i < QuarantineCapacity; i++)
        {
            ref Slot s = ref _quarantine[i];
            if (s.Used == 1 && s.Restorable == 1 && s.Entry.Key == key) s.Used = 0;
        }
        _counters.Restored++;
        UpdateSignal();
        return RestoreResult.Restored;
    }

    /// <summary>The turn went Active: its overwrites can no longer be restored, and a digest may purge them.</summary>
    public void Seal()
    {
        for (int i = 0; i < QuarantineCapacity; i++) _quarantine[i].Restorable = 0;
    }

    /// <summary>Removes a key's live entry, protected or not: the host's explicit act (a register resolved, a
    /// negation lifted). Nothing else removes a protected entry.</summary>
    public bool Release(int key)
    {
        int at = Find(key);
        if (at < 0) return false;
        _slots[at].Used = 0;
        _live--;
        _counters.Released++;
        UpdateSignal();
        return true;
    }

    /// <summary>Offers a key's live entry as ground truth. A derived entry is refused.</summary>
    public PromoteResult Promote(int key, out ArenaEntry entry)
    {
        if (!TryPeek(key, out entry)) return PromoteResult.NotFound;
        return Offer(in entry);
    }

    /// <summary>Offers any entry (from this arena or elsewhere) as ground truth: refused if derived or superseded.</summary>
    public PromoteResult Offer(in ArenaEntry entry)
    {
        var verdict = Judge(in entry);
        if (verdict == PromoteResult.Accepted) _counters.PromotionsAccepted++;
        else _counters.PromotionsRefused++;
        return verdict;
    }

    /// <summary>The promotion rule alone, as a query.</summary>
    public static PromoteResult Judge(in ArenaEntry entry)
    {
        if (entry.Header.Derived != 0) return PromoteResult.RefusedDerived;
        if (entry.Header.Superseded != 0) return PromoteResult.RefusedSuperseded;
        return PromoteResult.Accepted;
    }

    /// <summary>Sets or clears the Hitstop/idle flag, which wakes the trigger once.</summary>
    public void SetIdle(bool idle)
    {
        _idle = idle;
        UpdateSignal();
    }

    /// <summary>The pressure trigger. Asleep it is one integer compare; awake it digests and returns true.</summary>
    public bool Poll()
    {
        if (_signal == 0) return false;
        Digest();
        return true;
    }

    /// <summary>Copies the live entries, in slot order, and returns how many there are.</summary>
    public int CopyLive(Span<ArenaEntry> into)
    {
        int n = 0;
        for (int i = 0; i < Capacity; i++)
        {
            if (_slots[i].Used == 0) continue;
            if (n < into.Length) into[n] = _slots[i].Entry;
            n++;
        }
        return n;
    }

    /// <summary>Forgets everything. Between sessions.</summary>
    public void Reset()
    {
        _slots = default;
        _quarantine = default;
        _quarantined = 0;
        _live = 0;
        _clock = 0;
        _supersededSinceDigest = 0;
        _idle = false;
        _signal = 0;
        _counters = default;
    }

    private EntryHeader Header(EntryFlags flags) => new()
    {
        LastHit = _clock,
        HitCount = 0,
        ProtectedBit = (byte)((flags & EntryFlags.Protected) != 0 ? 1 : 0),
        Derived = (byte)((flags & EntryFlags.Derived) != 0 ? 1 : 0),
        Filler = (byte)((flags & EntryFlags.Filler) != 0 ? 1 : 0),
    };

    private ArenaEntry Fresh(int key, int value, EntryFlags flags) => new(key, value, Header(flags));

    /// <summary>The live slot of a key, or -1. A superseded entry is never live.</summary>
    private int Find(int key)
    {
        for (int i = 0; i < Capacity; i++)
        {
            ref Slot s = ref _slots[i];
            if (s.Used == 1 && s.Entry.Key == key && s.Entry.Header.Superseded == 0) return i;
        }
        return -1;
    }

    private int FreeSlot()
    {
        for (int i = 0; i < Capacity; i++)
            if (_slots[i].Used == 0) return i;
        return -1;
    }

    /// <summary>The slot to evict: never a protected one (checked first); a filler before any other; then the fewest
    /// hits; then the oldest last hit; then the lowest slot. -1 when every live entry is protected.</summary>
    private int Victim()
    {
        int best = -1;
        for (int i = 0; i < Capacity; i++)
        {
            ref Slot s = ref _slots[i];
            if (s.Used == 0) continue;
            if (s.Entry.Header.ProtectedBit == 1) continue;
            if (best < 0 || Colder(in s.Entry.Header, in _slots[best].Entry.Header)) best = i;
        }
        return best;
    }

    private static bool Colder(in EntryHeader a, in EntryHeader b)
    {
        if (a.Filler != b.Filler) return a.Filler > b.Filler;
        if (a.HitCount != b.HitCount) return a.HitCount < b.HitCount;
        return a.LastHit < b.LastHit;
    }

    private void Evict(int i)
    {
        _slots[i].Used = 0;
        _live--;
        _counters.Evicted++;
    }

    private void Quarantine(in ArenaEntry old)
    {
        ref Slot q = ref _quarantine[(int)(_quarantined % QuarantineCapacity)];
        if (q.Used == 1) _counters.QuarantineDropped++;
        q.Entry = old;
        q.Entry.Header.Superseded = 1;
        q.Used = 1;
        q.Restorable = 1;
        _quarantined++;
    }

    private int OldestRestorable(int key)
    {
        long first = _quarantined < QuarantineCapacity ? 0 : _quarantined - QuarantineCapacity;
        for (long n = first; n < _quarantined; n++)
        {
            int i = (int)(n % QuarantineCapacity);
            ref Slot s = ref _quarantine[i];
            if (s.Used == 1 && s.Restorable == 1 && s.Entry.Key == key) return i;
        }
        return -1;
    }

    /// <summary>The trigger's maintenance: purge the sealed quarantine, evict unprotected entries below the wake load,
    /// age the survivors, and clear the superseded count and the idle flag.</summary>
    private void Digest()
    {
        _counters.Wakes++;
        for (int i = 0; i < QuarantineCapacity; i++)
        {
            ref Slot q = ref _quarantine[i];
            if (q.Used == 1 && q.Restorable == 0)
            {
                q.Used = 0;
                _counters.Purged++;
            }
        }
        while (_live >= WakeLoad)
        {
            int v = Victim();
            if (v < 0) break;
            Evict(v);
        }
        for (int i = 0; i < Capacity; i++)
            if (_slots[i].Used == 1) _slots[i].Entry.Header.Age++;
        _supersededSinceDigest = 0;
        _idle = false;
        UpdateSignal();
    }

    private void UpdateSignal() =>
        _signal = (_live >= WakeLoad ? 1 : 0) | (_supersededSinceDigest >= WakeSuperseded ? 2 : 0) | (_idle ? 4 : 0);
}
