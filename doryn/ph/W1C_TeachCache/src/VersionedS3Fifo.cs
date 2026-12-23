using System.Diagnostics.CodeAnalysis;

namespace Doryn.PostHorizon.W1C_TeachCache;

/// <summary>Where a key is in a <see cref="VersionedS3Fifo{TValue}"/>.</summary>
public enum Residence { None, Small, Main, Ghost }

/// <summary>What <see cref="VersionedS3Fifo{TValue}.Put"/> did.</summary>
public enum PutResult
{
    /// <summary>A new key, into the small queue.</summary>
    Small,

    /// <summary>A key the ghost list remembered, straight into the main queue.</summary>
    Main,

    /// <summary>A resident key's answer replaced: the same canonical text, or a slot whose version isn't current.</summary>
    Updated,

    /// <summary>Refused: the key's live slot holds another canonical text. A live answer is never overwritten by a collision.</summary>
    Collision,
}

/// <summary>
/// EXPERIMENTAL (ph/README.md: outside PATHWAY.md, never examined, no accuracy claim). The cache a host layer uses:
/// <see cref="VersionedS3Fifo{TValue, TChecks}"/> with <see cref="SafeChecks"/>, so every lookup checks the slot's
/// version and its canonical text. Every member is the generic cache's; this class adds only the public constructor.
/// Run 1 turned either check off through constructor flags; since run 2 (2026-12-23) the library has no such path, and
/// the tests' controls are their own structs (the fence: AnswerChecks.cs).
/// </summary>
public sealed class VersionedS3Fifo<TValue> : VersionedS3Fifo<TValue, SafeChecks> where TValue : class
{
    public VersionedS3Fifo(int budgetBytes = DefaultBudgetBytes) : base(budgetBytes) { }
}

/// <summary>
/// EXPERIMENTAL (ph/README.md: outside PATHWAY.md, never examined, no accuracy claim). An S3-FIFO cache (Yang et al.,
/// SOSP 2023) of answers by 128-bit key, with a version on every slot, for a host layer in front of the engine.
/// <para>
/// <b>What it is for.</b> Answers that are expensive to make again: a model's decode, a read from disk. It is not for
/// answers that are already an in-memory lookup: the owner's prototype lost to a plain dictionary there, and nothing
/// here claims to be faster than one.
/// </para>
/// <para>
/// <b>The policy.</b> A new key enters the small queue. A small entry leaves it at the tail: to the main queue if it was
/// hit at least <see cref="PromoteHits"/> times while resident, else to the ghost list (quick demotion), which keeps
/// only its key. A miss on a key the ghost list holds goes straight to the main queue. The main queue is a FIFO with
/// lazy promotion: its hand takes the tail entry and, if it was hit, puts it back at the head with one hit less;
/// otherwise it evicts it. Hits are 2-bit counters (0 to 3). The ghost list is a FIFO of keys as long as the main
/// queue; a key that comes back through it leaves a dead entry behind, which still counts against that length until it
/// is dropped.
/// </para>
/// <para>
/// <b>Versions.</b> Every slot stores the <see cref="Version"/> current when its answer was put. A lookup refuses a
/// slot whose version isn't the current one, so <see cref="Advance"/> invalidates every older answer at once, without
/// a scan. A hit is also refused unless the slot's canonical text is exactly the asked one
/// (<see cref="Id128Primitives.ExactVerify"/>), so a key collision is a miss, never another request's answer.
/// </para>
/// <para>
/// <b>Checks.</b> Both checks are <typeparamref name="TChecks"/>'s, a struct the JIT specializes the cache for. The
/// library holds one, <see cref="SafeChecks"/>, and builds the cache only as <see cref="VersionedS3Fifo{TValue}"/>;
/// this constructor is internal so that the tests can build their negative controls with their own structs.
/// </para>
/// <para>
/// <b>The budget</b> (default 64 KiB) holds the small queue (about 10% of the resident slots), the main queue (the
/// rest), the ghost list and the index, all counted per slot: a resident slot is
/// <see cref="ResidentSlotBytes"/> bytes (the key's two halves 16, version 8, canonical text and answer references 8
/// each as in a 64-bit process, the hit counter and queue bit 1, its place in the free stack 4 and in its queue's ring
/// 4); a ghost is <see cref="GhostSlotBytes"/> bytes (its key); an index entry is <see cref="IndexEntryBytes"/> bytes,
/// with at least twice as many entries as resident slots and ghosts together. Not counted: the arrays' object headers,
/// and the texts and answers the references point to, which belong to the caller. Every array is allocated once, in
/// the constructor; <see cref="TryGet"/>, <see cref="Put"/> and <see cref="Advance"/> allocate nothing.
/// </para>
/// </summary>
public class VersionedS3Fifo<TValue, TChecks> where TValue : class where TChecks : struct, IAnswerChecks
{
    public const int DefaultBudgetBytes = 64 * 1024;
    public const int ResidentSlotBytes = 16 + 8 + 8 + 8 + 1 + 4 + 4, GhostSlotBytes = 16, IndexEntryBytes = 4;

    /// <summary>Hits a small entry needs to move to the main queue when it reaches the tail.</summary>
    public const int PromoteHits = 2;

    private const byte HitMask = 0x3, InMain = 0x4;

    private readonly ulong[] _keyHi, _keyLo, _version;
    private readonly string?[] _canonical;
    private readonly TValue?[] _value;
    private readonly byte[] _meta;
    private readonly int[] _free, _small, _main, _index;
    private readonly ulong[] _ghostHi, _ghostLo;
    private readonly int _shift, _mask;
    private int _freeCount, _smallHead, _smallCount, _mainHead, _mainCount, _ghostHead, _ghostCount;

    /// <summary>A cache of <paramref name="budgetBytes"/> with <typeparamref name="TChecks"/>'s checks. The library
    /// calls it only through <see cref="VersionedS3Fifo{TValue}"/>.</summary>
    internal VersionedS3Fifo(int budgetBytes)
    {
        (Capacity, SmallCapacity, MainCapacity, GhostCapacity, IndexSize) = Plan(budgetBytes);
        BudgetBytes = budgetBytes;
        _keyHi = new ulong[Capacity];
        _keyLo = new ulong[Capacity];
        _version = new ulong[Capacity];
        _canonical = new string?[Capacity];
        _value = new TValue?[Capacity];
        _meta = new byte[Capacity];
        _free = new int[Capacity];
        for (int i = 0; i < Capacity; i++) _free[i] = Capacity - 1 - i;
        _freeCount = Capacity;
        _small = new int[SmallCapacity];
        _main = new int[MainCapacity];
        _ghostHi = new ulong[GhostCapacity];
        _ghostLo = new ulong[GhostCapacity];
        _index = new int[IndexSize];
        _mask = IndexSize - 1;
        _shift = 64 - System.Numerics.BitOperations.Log2((uint)IndexSize);
    }

    /// <summary>
    /// The largest cache that fits a budget: resident slots N, small S = max(1, round(N / 10)), main M = N - S, ghosts
    /// G = M, and an index of the smallest power of two that is at least 2 (N + G) entries. 64 KiB gives 775, 78, 697,
    /// 697 and 4,096: 65,511 bytes.
    /// </summary>
    public static (int Capacity, int Small, int Main, int Ghost, int Index) Plan(int budgetBytes)
    {
        for (int n = budgetBytes / ResidentSlotBytes; n >= 2; n--)
        {
            int s = Math.Max(1, (n + 5) / 10), m = n - s, g = m, t = 1;
            while (t < 2 * (n + g)) t <<= 1;
            if ((long)n * ResidentSlotBytes + (long)g * GhostSlotBytes + (long)t * IndexEntryBytes <= budgetBytes) return (n, s, m, g, t);
        }
        throw new ArgumentOutOfRangeException(nameof(budgetBytes), $"{budgetBytes} bytes hold fewer than 2 resident slots");
    }

    public int BudgetBytes { get; }
    public int Capacity { get; }
    public int SmallCapacity { get; }
    public int MainCapacity { get; }
    public int GhostCapacity { get; }
    public int IndexSize { get; }

    /// <summary>The bytes the per-slot accounting gives this cache: never more than <see cref="BudgetBytes"/>.</summary>
    public long AccountedBytes => (long)Capacity * ResidentSlotBytes + (long)GhostCapacity * GhostSlotBytes + (long)IndexSize * IndexEntryBytes;

    /// <summary>The current version: only slots put at this version answer.</summary>
    public ulong Version { get; private set; }

    public int SmallCount => _smallCount;
    public int MainCount => _mainCount;
    public int GhostCount => _ghostCount;

    public long Hits { get; private set; }
    public long Misses { get; private set; }
    public long StaleRefused { get; private set; }
    public long CollisionsRefused { get; private set; }
    public long Promotions { get; private set; }
    public long Demotions { get; private set; }
    public long GhostHits { get; private set; }
    public long Evictions { get; private set; }

    /// <summary>Moves to a later version; every slot put before answers nothing from now on. A version never goes back.</summary>
    public void Advance(ulong version)
    {
        if (version < Version) throw new ArgumentOutOfRangeException(nameof(version), $"the version went back from {Version} to {version}");
        Version = version;
    }

    /// <summary>The answer for a key whose slot is current and holds exactly <paramref name="canonical"/>; a hit adds one to the slot's counter.</summary>
    public bool TryGet(in Uuid128 key, string canonical, [MaybeNullWhen(false)] out TValue value)
    {
        ArgumentNullException.ThrowIfNull(canonical);
        value = null;
        int at = Locate(key.Hi, key.Lo), code = at < 0 ? 0 : _index[at];
        if (code == 0 || code > Capacity)
        {
            Misses++;
            return false;
        }
        int s = code - 1;
        if (!TChecks.Current(_version[s], Version))
        {
            StaleRefused++;
            return false;
        }
        if (!TChecks.Exact(_canonical[s], canonical))
        {
            CollisionsRefused++;
            return false;
        }
        if ((_meta[s] & HitMask) < HitMask) _meta[s]++;
        Hits++;
        value = _value[s]!;
        return true;
    }

    /// <summary>Stores the answer for a key at the current version (after a miss, once it has been made).</summary>
    public PutResult Put(in Uuid128 key, string canonical, TValue value)
    {
        ArgumentNullException.ThrowIfNull(canonical);
        ArgumentNullException.ThrowIfNull(value);
        int at = Locate(key.Hi, key.Lo), code = at < 0 ? 0 : _index[at];
        if (code != 0 && code <= Capacity)
        {
            int s = code - 1;
            bool live = TChecks.Current(_version[s], Version);
            if (live && !TChecks.Exact(_canonical[s], canonical)) return PutResult.Collision;
            (_canonical[s], _value[s], _version[s]) = (canonical, value, Version);
            return PutResult.Updated;
        }
        bool ghostHit = code != 0;
        if (ghostHit)
        {
            IndexRemoveAt(at);
            GhostHits++;
        }
        int slot = Allocate();
        (_keyHi[slot], _keyLo[slot], _version[slot], _canonical[slot], _value[slot], _meta[slot]) = (key.Hi, key.Lo, Version, canonical, value, 0);
        IndexAdd(key.Hi, key.Lo, slot + 1);
        if (ghostHit) { _meta[slot] = InMain; PushMain(slot); return PutResult.Main; }
        PushSmall(slot);
        return PutResult.Small;
    }

    /// <summary>Where a key is now.</summary>
    public Residence Where(in Uuid128 key)
    {
        int at = Locate(key.Hi, key.Lo);
        if (at < 0) return Residence.None;
        int code = _index[at];
        if (code > Capacity) return Residence.Ghost;
        return (_meta[code - 1] & InMain) != 0 ? Residence.Main : Residence.Small;
    }

    /// <summary>A resident key's hit counter (0 to 3), or -1. For the tests.</summary>
    internal int HitsOf(in Uuid128 key)
    {
        int at = Locate(key.Hi, key.Lo);
        if (at < 0 || _index[at] > Capacity) return -1;
        return _meta[_index[at] - 1] & HitMask;
    }

    private int Allocate()
    {
        while (_freeCount == 0)
        {
            if (_smallCount >= SmallCapacity || _mainCount == 0) EvictSmall();
            else EvictMain();
        }
        return _free[--_freeCount];
    }

    private void PushSmall(int slot)
    {
        while (_smallCount == SmallCapacity) EvictSmall();
        _small[_smallHead] = slot;
        _smallHead = (_smallHead + 1) % SmallCapacity;
        _smallCount++;
    }

    private void PushMain(int slot)
    {
        while (_mainCount == MainCapacity) EvictMain();
        _main[_mainHead] = slot;
        _mainHead = (_mainHead + 1) % MainCapacity;
        _mainCount++;
    }

    /// <summary>The small queue's tail: to main if it was hit enough, else its key to the ghost list and its slot freed.</summary>
    private void EvictSmall()
    {
        int t = _small[(_smallHead - _smallCount + SmallCapacity) % SmallCapacity];
        _smallCount--;
        if ((_meta[t] & HitMask) >= PromoteHits)
        {
            _meta[t] |= InMain;
            Promotions++;
            PushMain(t);
            return;
        }
        ulong hi = _keyHi[t], lo = _keyLo[t];
        IndexRemoveAt(Locate(hi, lo));
        Release(t);
        AddGhost(hi, lo);
        Demotions++;
    }

    /// <summary>The main queue's hand: a hit entry goes back to the head with one hit less, the first one without hits is evicted.</summary>
    private void EvictMain()
    {
        while (true)
        {
            int t = _main[(_mainHead - _mainCount + MainCapacity) % MainCapacity];
            _mainCount--;
            if ((_meta[t] & HitMask) > 0)
            {
                _meta[t]--;
                _main[_mainHead] = t;
                _mainHead = (_mainHead + 1) % MainCapacity;
                _mainCount++;
                continue;
            }
            IndexRemoveAt(Locate(_keyHi[t], _keyLo[t]));
            Release(t);
            Evictions++;
            return;
        }
    }

    private void Release(int slot)
    {
        (_canonical[slot], _value[slot], _meta[slot]) = (null, null, 0);
        _free[_freeCount++] = slot;
    }

    private void AddGhost(ulong hi, ulong lo)
    {
        if (_ghostCount == GhostCapacity)
        {
            int oldest = (_ghostHead - _ghostCount + GhostCapacity) % GhostCapacity;
            int found = Locate(_ghostHi[oldest], _ghostLo[oldest]);
            // A key that came back through the ghost list left this entry dead: its index entry is gone or is another's.
            if (found >= 0 && _index[found] == Capacity + 1 + oldest) IndexRemoveAt(found);
            _ghostCount--;
        }
        int g = _ghostHead;
        (_ghostHi[g], _ghostLo[g]) = (hi, lo);
        _ghostHead = (g + 1) % GhostCapacity;
        _ghostCount++;
        IndexAdd(hi, lo, Capacity + 1 + g);
    }

    // The index: open addressing with linear probing over IndexSize ints. 0 is empty, 1..Capacity a resident slot
    // (slot + 1), above that a ghost (Capacity + 1 + its place in the ring). Removal shifts back, so there are no
    // tombstones, and the load never passes one half.

    private int Home(ulong hi, ulong lo) => (int)(((hi ^ (lo * 0xC2B2AE3D27D4EB4FUL)) * 0x9E3779B97F4A7C15UL) >> _shift);

    private ulong HiOf(int code) => code <= Capacity ? _keyHi[code - 1] : _ghostHi[code - Capacity - 1];
    private ulong LoOf(int code) => code <= Capacity ? _keyLo[code - 1] : _ghostLo[code - Capacity - 1];

    private int Locate(ulong hi, ulong lo)
    {
        for (int i = Home(hi, lo); ; i = (i + 1) & _mask)
        {
            int code = _index[i];
            if (code == 0) return -1;
            if (HiOf(code) == hi && LoOf(code) == lo) return i;
        }
    }

    private void IndexAdd(ulong hi, ulong lo, int code)
    {
        int i = Home(hi, lo);
        while (_index[i] != 0) i = (i + 1) & _mask;
        _index[i] = code;
    }

    private void IndexRemoveAt(int i)
    {
        while (true)
        {
            _index[i] = 0;
            int j = i;
            while (true)
            {
                j = (j + 1) & _mask;
                int code = _index[j];
                if (code == 0) return;
                int home = Home(HiOf(code), LoOf(code));
                bool stays = i <= j ? i < home && home <= j : i < home || home <= j;
                if (stays) continue;
                _index[i] = code;
                i = j;
                break;
            }
        }
    }
}
