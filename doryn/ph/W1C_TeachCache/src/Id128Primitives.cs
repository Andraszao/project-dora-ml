using System.Globalization;
using System.Numerics;
using Doryn.Automation.Actions;
using Doryn.Tensors;

namespace Doryn.PostHorizon.W1C_TeachCache;

/// <summary>
/// EXPERIMENTAL (ph/README.md: outside PATHWAY.md, never examined, no accuracy claim). A 128-bit id or key: two
/// unsigned halves that compare as one 128-bit number, high half first. Equality, comparison and hashing allocate
/// nothing, and the hash code is a fixed fold of the bits, never a per-process seed.
/// </summary>
public readonly struct Uuid128 : IEquatable<Uuid128>, IComparable<Uuid128>
{
    public Uuid128(ulong hi, ulong lo)
    {
        Hi = hi;
        Lo = lo;
    }

    public ulong Hi { get; }
    public ulong Lo { get; }

    public bool Equals(Uuid128 other) => Hi == other.Hi && Lo == other.Lo;
    public override bool Equals(object? obj) => obj is Uuid128 other && Equals(other);
    public override int GetHashCode() => (int)(uint)(Hi ^ (Hi >> 32) ^ Lo ^ (Lo >> 32));
    public int CompareTo(Uuid128 other) => Hi != other.Hi ? Hi.CompareTo(other.Hi) : Lo.CompareTo(other.Lo);

    public static bool operator ==(Uuid128 a, Uuid128 b) => a.Equals(b);
    public static bool operator !=(Uuid128 a, Uuid128 b) => !a.Equals(b);
    public static bool operator <(Uuid128 a, Uuid128 b) => a.CompareTo(b) < 0;
    public static bool operator >(Uuid128 a, Uuid128 b) => a.CompareTo(b) > 0;
    public static bool operator <=(Uuid128 a, Uuid128 b) => a.CompareTo(b) <= 0;
    public static bool operator >=(Uuid128 a, Uuid128 b) => a.CompareTo(b) >= 0;

    /// <summary>RFC 9562's text form in lower case: 8-4-4-4-12 hexadecimal digits.</summary>
    public override string ToString()
    {
        string h = Hi.ToString("x16", CultureInfo.InvariantCulture), l = Lo.ToString("x16", CultureInfo.InvariantCulture);
        return h[..8] + "-" + h[8..12] + "-" + h[12..] + "-" + l[..4] + "-" + l[4..];
    }

    /// <summary>The id that <see cref="ToString"/> wrote. Refuses anything else (upper case, braces, a missing hyphen); nothing is repaired.</summary>
    public static Uuid128 Parse(string text)
    {
        if (text is null || text.Length != 36 || text[8] != '-' || text[13] != '-' || text[18] != '-' || text[23] != '-')
            throw new FormatException("an id is 8-4-4-4-12 lower-case hexadecimal digits");
        ulong hi = 0, lo = 0;
        int digits = 0;
        foreach (char c in text)
        {
            if (c == '-') continue;
            int v = c is >= '0' and <= '9' ? c - '0' : c is >= 'a' and <= 'f' ? c - 'a' + 10 : -1;
            if (v < 0) throw new FormatException("an id is 8-4-4-4-12 lower-case hexadecimal digits");
            if (digits < 16) hi = (hi << 4) | (uint)v;
            else lo = (lo << 4) | (uint)v;
            digits++;
        }
        if (digits != 32) throw new FormatException("an id is 8-4-4-4-12 lower-case hexadecimal digits");
        return new Uuid128(hi, lo);
    }
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). UUIDv7-style ids for an append-only log: the high 48 bits are a logical tick that the
/// caller supplies (a store's edit number, never a clock), then the version nibble 7, a 26-bit counter split across
/// RFC 9562's rand_a (12 bits) and the top of rand_b (14 bits) after the variant bits 10, and a 48-bit tail drawn from
/// a <see cref="SplitMix64"/> with an explicit seed. Ids from one builder strictly increase: a tick never goes back,
/// the counter counts within one tick and restarts at 0 on the next. A tick that goes back, a tick wider than 48 bits
/// and a full counter are refused; nothing is bumped to make room. <see cref="Next"/> allocates nothing.
/// </summary>
public sealed class Uuid7Builder
{
    public const int TickBits = 48, CounterBits = 26, TailBits = 48;
    public const ulong MaxTick = (1UL << TickBits) - 1;
    public const uint MaxCounter = (1u << CounterBits) - 1;

    private readonly SplitMix64 _tail;
    private ulong _tick;
    private uint _counter;
    private bool _started;

    public Uuid7Builder(ulong seed) => _tail = new SplitMix64(seed);

    /// <summary>The next id at <paramref name="tick"/>: later than every id this builder made before.</summary>
    public Uuid128 Next(ulong tick)
    {
        if (tick > MaxTick) throw new ArgumentOutOfRangeException(nameof(tick), $"a tick has at most {TickBits} bits");
        if (_started && tick < _tick) throw new InvalidOperationException($"the tick went back from {_tick} to {tick}; ids are ordered by tick");
        if (_started && tick == _tick)
        {
            if (_counter == MaxCounter) throw new InvalidOperationException($"tick {tick} has used all {MaxCounter + 1} ids; take the next tick");
            _counter++;
        }
        else _counter = 0;
        _tick = tick;
        _started = true;
        return Compose(tick, _counter, _tail.Next() >> (64 - TailBits));
    }

    public static Uuid128 Compose(ulong tick, uint counter, ulong tail) =>
        new((tick << 16) | (0x7UL << 12) | (counter >> 14), (0x2UL << 62) | ((ulong)(counter & 0x3FFF) << 48) | (tail & 0xFFFF_FFFF_FFFF));

    public static ulong TickOf(Uuid128 id) => id.Hi >> 16;
    public static uint CounterOf(Uuid128 id) => (uint)(((id.Hi & 0xFFF) << 14) | ((id.Lo >> 48) & 0x3FFF));
    public static ulong TailOf(Uuid128 id) => id.Lo & 0xFFFF_FFFF_FFFF;

    /// <summary>Whether the id carries version 7 and variant 10, as every id this builder makes does.</summary>
    public static bool IsV7(Uuid128 id) => ((id.Hi >> 12) & 0xF) == 7 && (id.Lo >> 62) == 2;
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). An exact, seeded 128-bit hash of a text's UTF-16 code units (two FNV-style lanes with
/// different multipliers, each finished by SplitMix64's output function). It is the same on every machine and in
/// every process (never <c>string.GetHashCode</c>), and it is not collision-resistant against someone choosing the
/// text: a key made with it is only an address, and whoever answers by key also checks the text
/// (<see cref="Id128Primitives.ExactVerify"/>). <see cref="Of"/> allocates nothing.
/// </summary>
public static class Hash128
{
    public static Uuid128 Of(ReadOnlySpan<char> text, ulong seed)
    {
        ulong a = Id128Primitives.Mix64(seed ^ 0x6A09E667F3BCC909UL), b = Id128Primitives.Mix64(seed ^ 0xBB67AE8584CAA73BUL);
        foreach (char c in text)
        {
            a = (a ^ c) * 0x100000001B3UL;
            b = (b ^ c) * 0x9E3779B97F4A7C15UL;
        }
        ulong n = (ulong)text.Length;
        a = Id128Primitives.Mix64(a ^ n);
        b = Id128Primitives.Mix64(b ^ (n * 0xC2B2AE3D27D4EB4FUL) ^ a);
        return new Uuid128(a, b);
    }
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). A 128-bit SimHash: each feature (a token n-gram of the normalized text) votes on all
/// 128 bits through a seeded hash, and a bit is set where the votes are positive. Texts that share most features have
/// a small Hamming distance. Tokens are runs of letters and digits, compared in invariant lower case; everything else
/// separates them. The features are every k-gram of consecutive tokens for k = 1 to <c>gram</c>, hashed in order.
/// <para>
/// A small distance is a suggestion, never an answer: two different texts can have distance 0 (the same multiset of
/// n-grams in another order), so a near hit is accepted only through <see cref="Id128Primitives.ExactVerify"/>
/// (<see cref="NearIndex{TValue}"/>). <see cref="Of"/> and <see cref="Distance"/> allocate nothing.
/// </para>
/// </summary>
public readonly struct SimHash128 : IEquatable<SimHash128>
{
    public const int DefaultGram = 2, MaxGram = 4;

    private const ulong TokenOffset = 0xCBF29CE484222325UL, TokenPrime = 0x100000001B3UL;

    public SimHash128(ulong hi, ulong lo)
    {
        Hi = hi;
        Lo = lo;
    }

    public ulong Hi { get; }
    public ulong Lo { get; }

    public bool Equals(SimHash128 other) => Hi == other.Hi && Lo == other.Lo;
    public override bool Equals(object? obj) => obj is SimHash128 other && Equals(other);
    public override int GetHashCode() => (int)(uint)(Hi ^ (Hi >> 32) ^ Lo ^ (Lo >> 32));

    /// <summary>The number of bits in which two hashes differ, over both halves: 0 to 128.</summary>
    public static int Distance(SimHash128 a, SimHash128 b) => BitOperations.PopCount(a.Hi ^ b.Hi) + BitOperations.PopCount(a.Lo ^ b.Lo);

    public static SimHash128 Of(ReadOnlySpan<char> text, ulong seed, int gram = DefaultGram)
    {
        if (gram is < 1 or > MaxGram) throw new ArgumentOutOfRangeException(nameof(gram), $"a SimHash reads 1- to {MaxGram}-grams");
        Span<int> votes = stackalloc int[128];
        Span<ulong> recent = stackalloc ulong[MaxGram];
        votes.Clear();
        recent.Clear();
        ulong laneA = Id128Primitives.Mix64(seed ^ 0x243F6A8885A308D3UL), laneB = Id128Primitives.Mix64(seed ^ 0x13198A2E03707344UL);
        int seen = 0;
        ulong token = TokenOffset;
        bool inToken = false;
        for (int i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && char.IsLetterOrDigit(text[i]))
            {
                token = (token ^ char.ToLowerInvariant(text[i])) * TokenPrime;
                inToken = true;
                continue;
            }
            if (!inToken) continue;
            recent[seen % MaxGram] = token;
            seen++;
            for (int k = 1; k <= gram && k <= seen; k++)
            {
                ulong feature = (ulong)k * 0x9E3779B97F4A7C15UL;
                for (int j = k - 1; j >= 0; j--) feature = Id128Primitives.Mix64(feature ^ recent[(seen - 1 - j) % MaxGram]);
                Vote(votes, Id128Primitives.Mix64(feature ^ laneA), 0);
                Vote(votes, Id128Primitives.Mix64(feature ^ laneB), 64);
            }
            token = TokenOffset;
            inToken = false;
        }
        ulong hi = 0, lo = 0;
        for (int b = 0; b < 64; b++)
        {
            if (votes[b] > 0) hi |= 1UL << b;
            if (votes[64 + b] > 0) lo |= 1UL << b;
        }
        return new SimHash128(hi, lo);
    }

    private static void Vote(Span<int> votes, ulong bits, int offset)
    {
        for (int b = 0; b < 64; b++) votes[offset + b] += ((bits >> b) & 1) != 0 ? 1 : -1;
    }
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). The checks the teach store and the cache share: exact verification of a hit, the
/// one-operation capability check, and SplitMix64's output function.
/// </summary>
public static class Id128Primitives
{
    /// <summary>
    /// Whether a stored canonical text is the asked one, ordinal and whole. Any hit found by a key or a near hash is
    /// accepted only through this: a key collision or a near text must never answer (the owner's prototype misrouted
    /// 1,063 requests without it and none with it). Null never verifies.
    /// </summary>
    public static bool ExactVerify(string? stored, string? asked) =>
        stored is not null && asked is not null && string.Equals(stored, asked, StringComparison.Ordinal);

    /// <summary>The capability check in one operation: every bit the entry needs is among the allowed bits.</summary>
    public static bool Admits(ulong entryMask, ulong allowedMask) => (entryMask & allowedMask) == entryMask;

    /// <summary>SplitMix64's output function (a bijection on 64 bits).</summary>
    public static ulong Mix64(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). One bit per registered action version (name@version, in the registry's order), and the
/// mask of the scope-free ones, taken from the registry (<see cref="ActionScope.None"/>), not from a hand list. An
/// entry's mask is the OR of the bits of the actions it would run; <see cref="Id128Primitives.Admits"/> against
/// <see cref="ScopeFree"/> admits it only if every one is scope-free. An unknown action has no bit and is refused
/// (<see cref="MaskOf"/> throws): an empty mask would be admitted vacuously, so a caller must never build one for an
/// entry that names no action.
/// </summary>
public sealed class CapabilityMask
{
    private readonly ActionRegistry _registry;
    private readonly Dictionary<string, ulong> _bits;

    private CapabilityMask(ActionRegistry registry, Dictionary<string, ulong> bits, ulong scopeFree) =>
        (_registry, _bits, ScopeFree) = (registry, bits, scopeFree);

    /// <summary>The mask of every scope-free action version.</summary>
    public ulong ScopeFree { get; }

    /// <summary>Every action version with its bit, in the registry's order.</summary>
    public IReadOnlyDictionary<string, ulong> Bits => _bits;

    public static CapabilityMask Of(ActionRegistry registry)
    {
        var bits = new Dictionary<string, ulong>(StringComparer.Ordinal);
        ulong free = 0;
        foreach (var action in registry.All)
        {
            if (bits.Count == 64) throw new ArgumentException("a capability mask has 64 bits; the registry holds more action versions");
            ulong bit = 1UL << bits.Count;
            bits.Add(Reference(action), bit);
            if (action.Scope == ActionScope.None) free |= bit;
        }
        return new CapabilityMask(registry, bits, free);
    }

    public static CapabilityMask Default() => Of(ActionRegistry.Default());

    private static string Reference(IAtomicAction action) => action.Name + "@" + action.Version.ToString(CultureInfo.InvariantCulture);

    /// <summary>The bit of the action a reference names (<c>name</c> is <c>name@1</c>). Refuses an unknown one, with a suggestion.</summary>
    public ulong MaskOf(string reference)
    {
        var action = _registry.Find(reference) ?? throw new ArgumentException(_registry.Problem(reference) ?? $"no action '{reference}'", nameof(reference));
        return _bits[Reference(action)];
    }

    /// <summary>Whether every action in the mask is scope-free.</summary>
    public bool IsScopeFree(ulong entryMask) => Id128Primitives.Admits(entryMask, ScopeFree);

    /// <summary>The names of the actions a mask holds, in the registry's order (for messages).</summary>
    public IReadOnlyList<string> Names(ulong mask) => [.. _bits.Where(p => (p.Value & mask) != 0).Select(p => p.Key)];
}
