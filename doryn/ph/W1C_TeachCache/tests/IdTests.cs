using Doryn.Automation.Actions;
using Xunit;

namespace Doryn.PostHorizon.W1C_TeachCache;

/// <summary>Helpers shared by this brick's tests.</summary>
public static class Probe
{
    public const string Brick = "W1C_TeachCache";

    /// <summary>
    /// The fewest bytes the current thread allocated in one run of <paramref name="body"/>, over a warm-up and up to six
    /// windows (stopping at a clean one). The runtime's tier-up can allocate once on the thread while a whole suite runs,
    /// so one clean window is the bar, as in the engine's zero-allocation step test.
    /// </summary>
    public static long FewestBytes(Action body)
    {
        body();
        long fewest = long.MaxValue;
        for (int w = 0; w < 6 && fewest > 0; w++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            body();
            fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        return fewest;
    }
}

[Trait("Brick", "W1C_TeachCache")]
public class Uuid128Tests
{
    [Fact]
    public void AnIdComparesAsOneUnsigned128BitNumberHighHalfFirst()
    {
        var small = new Uuid128(1, ulong.MaxValue);
        var big = new Uuid128(2, 0);
        Assert.True(small < big);
        Assert.True(new Uuid128(0x8000_0000_0000_0000UL, 0) > new Uuid128(0x7FFF_FFFF_FFFF_FFFFUL, ulong.MaxValue));
        Assert.True(new Uuid128(5, 0x8000_0000_0000_0000UL) > new Uuid128(5, 1));
        Assert.Equal(0, new Uuid128(3, 4).CompareTo(new Uuid128(3, 4)));
        Assert.True(new Uuid128(3, 4) == new Uuid128(3, 4));
        Assert.True(new Uuid128(3, 4) != new Uuid128(4, 3));
        Assert.False(new Uuid128(3, 4).Equals(new Uuid128(3, 5)));
        // The hash code is a fixed fold of the bits, the same in every process.
        Assert.Equal(unchecked((int)0x01234567u ^ (int)0x89ABCDEFu ^ 7), new Uuid128(0x89ABCDEF_01234567UL, 7).GetHashCode());
    }

    [Fact]
    public void AnIdIsWrittenInRfcFormAndOnlyThatFormIsRead()
    {
        var id = new Uuid128(0x0123456789ABCDEFUL, 0xFEDCBA9876543210UL);
        Assert.Equal("01234567-89ab-cdef-fedc-ba9876543210", id.ToString());
        Assert.Equal(id, Uuid128.Parse(id.ToString()));
        foreach (string bad in new[]
                 {
                     "01234567-89AB-cdef-fedc-ba9876543210", "0123456789ab-cdef-fedc-ba9876543210-", "{01234567-89ab-cdef-fedc-ba987654321}",
                     "01234567-89ab-cdef-fedc-ba987654321", "01234567-89ab-cdef-fedc_ba9876543210", "01234567-89ab-cdef-fedc-ba987654321g", "",
                 })
            Assert.Throws<FormatException>(() => Uuid128.Parse(bad));
    }
}

[Trait("Brick", "W1C_TeachCache")]
public class Uuid7BuilderTests
{
    [Fact]
    public void AnIdCarriesTheTickTheCounterAndVersionSeven()
    {
        var ids = new Uuid7Builder(2026);
        var first = ids.Next(5);
        var second = ids.Next(5);
        var third = ids.Next(9);
        Assert.All(new[] { first, second, third }, id => Assert.True(Uuid7Builder.IsV7(id)));
        Assert.Equal((5UL, 0u), (Uuid7Builder.TickOf(first), Uuid7Builder.CounterOf(first)));
        Assert.Equal((5UL, 1u), (Uuid7Builder.TickOf(second), Uuid7Builder.CounterOf(second)));
        Assert.Equal((9UL, 0u), (Uuid7Builder.TickOf(third), Uuid7Builder.CounterOf(third)));
        var composed = Uuid7Builder.Compose(Uuid7Builder.MaxTick, Uuid7Builder.MaxCounter, ulong.MaxValue);
        Assert.Equal((Uuid7Builder.MaxTick, Uuid7Builder.MaxCounter, 0xFFFF_FFFF_FFFFUL),
                     (Uuid7Builder.TickOf(composed), Uuid7Builder.CounterOf(composed), Uuid7Builder.TailOf(composed)));
        Assert.True(Uuid7Builder.IsV7(composed));
        Assert.Equal("00000000-0005-7000-8", first.ToString()[..20]);
    }

    [Fact]
    public void IdsStrictlyIncreaseWhateverTheTailAndTheBuilderRefusesATickThatGoesBack()
    {
        var ids = new Uuid7Builder(7);
        var previous = ids.Next(1);
        ulong tick = 1;
        var draw = new Doryn.Tensors.SplitMix64(99);
        for (int i = 0; i < 5_000; i++)
        {
            if (draw.NextInt(4) == 0) tick += (ulong)draw.NextInt(3);
            var id = ids.Next(tick);
            Assert.True(id > previous, $"id {i} at tick {tick} is not after the one before");
            previous = id;
        }
        Assert.Throws<InvalidOperationException>(() => ids.Next(tick - 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Uuid7Builder(7).Next(Uuid7Builder.MaxTick + 1));
        // A refused tick leaves the builder where it was.
        Assert.True(ids.Next(tick) > previous);
    }

    [Fact]
    public void TheSameSeedGivesTheSameIdsAndAnotherSeedOnlyAnotherTail()
    {
        Uuid128[] Run(ulong seed)
        {
            var ids = new Uuid7Builder(seed);
            return [.. Enumerable.Range(0, 50).Select(i => ids.Next((ulong)(i / 3)))];
        }
        var a = Run(11);
        Assert.Equal(a, Run(11));
        var b = Run(12);
        Assert.NotEqual(a, b);
        Assert.Equal(a.Select(id => (Uuid7Builder.TickOf(id), Uuid7Builder.CounterOf(id))), b.Select(id => (Uuid7Builder.TickOf(id), Uuid7Builder.CounterOf(id))));
        Assert.NotEqual(a.Select(Uuid7Builder.TailOf), b.Select(Uuid7Builder.TailOf));
    }
}

[Trait("Brick", "W1C_TeachCache")]
public class HashTests
{
    /// <summary>Pinned values: a hash that moved between machines or runtimes would show here (determinism, not quality).</summary>
    [Fact]
    public void TheExactHashIsSeededAndTheSameEverywhere()
    {
        Assert.Equal(Hash128.Of("uppercase $0", 1), Hash128.Of("uppercase $0", 1));
        Assert.NotEqual(Hash128.Of("uppercase $0", 1), Hash128.Of("uppercase $0", 2));
        Assert.NotEqual(Hash128.Of("uppercase $0", 1), Hash128.Of("uppercase $1", 1));
        Assert.NotEqual(Hash128.Of("", 1), Hash128.Of("\0", 1));
        Assert.Equal(Hash128.Of("ab", 3), Hash128.Of("xaby".AsSpan(1, 2), 3));
        Assert.Equal("b84eaa03-e628-579b-5ad0-2440893dc854", Hash128.Of("uppercase $0", 1).ToString());
    }

    [Fact]
    public void SimHashNormalizesTokensAndIsSeeded()
    {
        var a = SimHash128.Of("Uppercase   THE text, then trim it!", 5);
        Assert.Equal(a, SimHash128.Of("uppercase the text then trim it", 5));
        Assert.Equal(0, SimHash128.Distance(a, SimHash128.Of("uppercase-the-text/then trim it", 5)));
        Assert.NotEqual(a, SimHash128.Of("uppercase the text then trim it", 6));
        Assert.Equal(new SimHash128(0, 0), SimHash128.Of(" !? ", 5));
        int near = SimHash128.Distance(a, SimHash128.Of("uppercase the text then trim them", 5));
        int far = SimHash128.Distance(a, SimHash128.Of("count words: how wordy is this list of numbers", 5));
        Assert.InRange(near, 1, far - 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => SimHash128.Of("x", 5, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimHash128.Of("x", 5, SimHash128.MaxGram + 1));
        Assert.Equal("0fe6cdd2e4799604-e9477f401547327e", $"{a.Hi:x16}-{a.Lo:x16}");
    }

    [Fact]
    public void TheDistanceCountsDifferingBitsInBothHalves()
    {
        Assert.Equal(64, SimHash128.Distance(new SimHash128(ulong.MaxValue, 0), new SimHash128(0, 0)));
        Assert.Equal(64, SimHash128.Distance(new SimHash128(0, ulong.MaxValue), new SimHash128(0, 0)));
        Assert.Equal(128, SimHash128.Distance(new SimHash128(ulong.MaxValue, ulong.MaxValue), new SimHash128(0, 0)));
        Assert.Equal(3, SimHash128.Distance(new SimHash128(0b101, 1UL << 63), new SimHash128(0, 0)));
    }

    /// <summary>
    /// Two different requests with the same multiset of unigrams and bigrams have the same SimHash, bit for bit: a
    /// collision of all 128 bits (so of any 64), made by the text, not forced through an API.
    /// </summary>
    [Fact]
    public void TwoDifferentTextsCanShareEverySimHashBit()
    {
        const string A = "trim then upper then trim then lower then trim", B = "trim then lower then trim then upper then trim";
        Assert.Equal(0, SimHash128.Distance(SimHash128.Of(A, 9), SimHash128.Of(B, 9)));
        Assert.False(Id128Primitives.ExactVerify(A, B));
        Assert.NotEqual(Hash128.Of(A, 9), Hash128.Of(B, 9));
        // Trigrams still collide on this pair; four-grams tell them apart.
        Assert.Equal(0, SimHash128.Distance(SimHash128.Of(A, 9, 3), SimHash128.Of(B, 9, 3)));
        Assert.NotEqual(0, SimHash128.Distance(SimHash128.Of(A, 9, 4), SimHash128.Of(B, 9, 4)));
    }

    [Fact]
    public void ExactVerifyIsOrdinalAndWhole()
    {
        Assert.True(Id128Primitives.ExactVerify("uppercase $0", "uppercase $0"));
        Assert.False(Id128Primitives.ExactVerify("uppercase $0", "Uppercase $0"));
        Assert.False(Id128Primitives.ExactVerify("uppercase $0", "uppercase $0 "));
        Assert.False(Id128Primitives.ExactVerify(null, "x"));
        Assert.False(Id128Primitives.ExactVerify("x", null));
        Assert.False(Id128Primitives.ExactVerify(null, null));
    }
}

[Trait("Brick", "W1C_TeachCache")]
public class CapabilityTests
{
    [Fact]
    public void TheScopeFreeMaskIsTheRegistrysScopeFreeActions()
    {
        var registry = ActionRegistry.Default();
        var mask = CapabilityMask.Of(registry);
        Assert.Equal(registry.All.Count(), mask.Bits.Count);
        var free = registry.All.Where(a => a.Scope == ActionScope.None).Select(a => a.Name + "@" + a.Version).ToList();
        Assert.Equal(free, mask.Names(mask.ScopeFree));
        Assert.Equal(15, free.Count);   // the 20 default actions less http.get, http.post, file.read, file.write and file.list
        foreach (var action in registry.All)
            Assert.Equal(action.Scope == ActionScope.None, mask.IsScopeFree(mask.MaskOf(action.Name + "@" + action.Version)));
    }

    [Fact]
    public void AnEntryIsAdmittedOnlyIfEveryActionItRunsIsScopeFree()
    {
        var mask = CapabilityMask.Default();
        ulong chain = mask.MaskOf("text.trim") | mask.MaskOf("text.upper@1") | mask.MaskOf("math.eval");
        Assert.True(mask.IsScopeFree(chain));
        Assert.True(Id128Primitives.Admits(chain, mask.ScopeFree));
        Assert.False(mask.IsScopeFree(chain | mask.MaskOf("file.write")));
        Assert.False(mask.IsScopeFree(mask.MaskOf("http.get@1")));
        Assert.False(Id128Primitives.Admits(mask.MaskOf("text.trim"), mask.MaskOf("text.upper")));
        Assert.True(Id128Primitives.Admits(mask.MaskOf("text.trim"), ulong.MaxValue));
        // An unknown action has no bit: it is refused, never mapped to the empty mask.
        var e = Assert.Throws<ArgumentException>(() => mask.MaskOf("text.uper"));
        Assert.Contains("did you mean text.upper", e.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => mask.MaskOf("text.upper@2"));
    }
}

[Trait("Brick", "W1C_TeachCache")]
public class IdAllocationTests
{
    [Fact]
    public void TheIdHotPathsAllocateNothing()
    {
        var ids = new Uuid7Builder(3);
        var mask = CapabilityMask.Default();
        ulong chain = mask.MaskOf("text.trim") | mask.MaskOf("text.upper");
        string[] texts = [.. Enumerable.Range(0, 64).Select(i => $"trim \"value {i}\" then uppercase it and count words {i * 7}")];
        ulong tick = 0, sink = 0;
        long bytes = Probe.FewestBytes(() =>
        {
            for (int i = 0; i < 4_000; i++)
            {
                if (i % 5 == 0) tick++;
                var id = ids.Next(tick);
                var key = Hash128.Of(texts[i % texts.Length], 17);
                var near = SimHash128.Of(texts[i % texts.Length], 17);
                var other = SimHash128.Of(texts[(i + 1) % texts.Length], 17);
                sink += (ulong)SimHash128.Distance(near, other) + (ulong)id.CompareTo(key) + (id == key ? 1UL : 0UL)
                        + (Id128Primitives.Admits(chain, mask.ScopeFree) ? 1UL : 0UL) + (ulong)key.GetHashCode();
            }
        });
        Assert.NotEqual(0UL, sink);
        Assert.Equal(0, bytes);
    }
}
