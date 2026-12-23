namespace Doryn.PostHorizon.W1C_TeachCache;

/// <summary>One entry of a <see cref="NearIndex{TValue}"/> and its distance from the asked text's hash.</summary>
public readonly record struct NearHit(int Entry, int Distance);

/// <summary>
/// What a <see cref="NearIndex{TValue}"/> answered. <see cref="Accepted"/> is the entry whose canonical text is
/// exactly the asked one (-1: none), and <see cref="Value"/> its value, null when there is none or when that text was
/// given two different values. <see cref="Nearest"/> is the closest entry within the radius (-1: none), a suggestion
/// only, with its distance.
/// </summary>
public readonly record struct NearLookup<TValue>(int Accepted, TValue? Value, int Nearest, int NearestDistance) where TValue : class
{
    public bool Answered => Value is not null;
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). The near index a host layer uses: <see cref="NearIndex{TValue, TChecks}"/> with
/// <see cref="SafeChecks"/>, so it answers only with an entry whose text is exactly the asked one. Every member is the
/// generic index's; this class adds only the public constructor. Run 1 turned the verifier off through a constructor
/// flag; since run 2 (2026-12-23) the library has no such path (the fence: AnswerChecks.cs).
/// </summary>
public sealed class NearIndex<TValue> : NearIndex<TValue, SafeChecks> where TValue : class
{
    public NearIndex(ulong seed, int gram = SimHash128.DefaultGram) : base(seed, gram) { }
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). Canonical texts with a value each, searched by <see cref="SimHash128"/>. A search
/// reads every entry (a linear scan: no claim that it is faster than a dictionary, and the owner's prototype measured
/// none) and returns the nearest entry within a radius as a suggestion; it answers only with the nearest entry whose
/// text passes <typeparamref name="TChecks"/>'s exact check against the asked one, which for <see cref="SafeChecks"/>
/// (the library's only checks) is the one entry holding that text, at distance 0. A text given two different values
/// answers nothing (no majority, no first-wins), as the cue table does. The version check isn't used: entries have no
/// version.
/// </summary>
public class NearIndex<TValue, TChecks> where TValue : class where TChecks : struct, IAnswerChecks
{
    private readonly List<string> _texts = [];
    private readonly List<ulong> _hi = [], _lo = [];
    private readonly List<TValue?> _values = [];
    private readonly Dictionary<string, int> _at = new(StringComparer.Ordinal);

    /// <summary>An index with <typeparamref name="TChecks"/>'s exact check. The library calls it only through
    /// <see cref="NearIndex{TValue}"/>; the tests build their negative control with their own struct.</summary>
    internal NearIndex(ulong seed, int gram)
    {
        if (gram is < 1 or > SimHash128.MaxGram) throw new ArgumentOutOfRangeException(nameof(gram));
        (Seed, Gram) = (seed, gram);
    }

    public ulong Seed { get; }
    public int Gram { get; }
    public int Count => _texts.Count;

    public string TextOf(int entry) => _texts[entry];
    public TValue? ValueOf(int entry) => _values[entry];
    public SimHash128 HashOf(int entry) => new(_hi[entry], _lo[entry]);

    /// <summary>Adds a text with its value. The same text again with an equal value changes nothing; with another
    /// value, the text answers nothing from then on.</summary>
    public void Add(string canonical, TValue value)
    {
        ArgumentNullException.ThrowIfNull(canonical);
        ArgumentNullException.ThrowIfNull(value);
        if (_at.TryGetValue(canonical, out int at))
        {
            if (_values[at] is { } held && !EqualityComparer<TValue>.Default.Equals(held, value)) _values[at] = null;
            return;
        }
        var hash = SimHash128.Of(canonical, Seed, Gram);
        _at.Add(canonical, _texts.Count);
        _texts.Add(canonical);
        _hi.Add(hash.Hi);
        _lo.Add(hash.Lo);
        _values.Add(value);
    }

    /// <summary>The nearest entry within <paramref name="maxDistance"/> bits of the asked text's hash that passes the exact
    /// check (with <see cref="SafeChecks"/>, the entry that is exactly <paramref name="canonical"/>), and the nearest
    /// entry there whatever its text; the lowest entry on a tie.</summary>
    public NearLookup<TValue> Find(string canonical, int maxDistance)
    {
        ArgumentNullException.ThrowIfNull(canonical);
        ArgumentOutOfRangeException.ThrowIfNegative(maxDistance);
        var asked = SimHash128.Of(canonical, Seed, Gram);
        int accepted = -1, acceptedDistance = int.MaxValue, nearest = -1, nearestDistance = int.MaxValue;
        for (int i = 0; i < _texts.Count; i++)
        {
            int d = SimHash128.Distance(asked, new SimHash128(_hi[i], _lo[i]));
            if (d > maxDistance) continue;
            if (d < nearestDistance) (nearest, nearestDistance) = (i, d);
            if (d < acceptedDistance && TChecks.Exact(_texts[i], canonical)) (accepted, acceptedDistance) = (i, d);
        }
        return new NearLookup<TValue>(accepted, accepted >= 0 ? _values[accepted] : null, nearest, nearest >= 0 ? nearestDistance : -1);
    }

    /// <summary>Every entry within <paramref name="maxDistance"/> bits, nearest first (then by entry): suggestions, never answers.</summary>
    public IReadOnlyList<NearHit> Within(string canonical, int maxDistance)
    {
        ArgumentNullException.ThrowIfNull(canonical);
        ArgumentOutOfRangeException.ThrowIfNegative(maxDistance);
        var asked = SimHash128.Of(canonical, Seed, Gram);
        var hits = new List<NearHit>();
        for (int i = 0; i < _texts.Count; i++)
        {
            int d = SimHash128.Distance(asked, new SimHash128(_hi[i], _lo[i]));
            if (d <= maxDistance) hits.Add(new NearHit(i, d));
        }
        hits.Sort((a, b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : a.Entry.CompareTo(b.Entry));
        return hits;
    }
}
