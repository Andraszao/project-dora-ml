using Doryn.Tensors;
using Xunit;
using Xunit.Abstractions;

namespace Doryn.PostHorizon.W1C_TeachCache;

/// <summary>A plain LRU of the same number of resident answers: the scan-poisoning comparison. It exists only here.</summary>
internal sealed class Lru(int capacity)
{
    private readonly Dictionary<Uuid128, LinkedListNode<(Uuid128 Key, string Value)>> _at = [];
    private readonly LinkedList<(Uuid128 Key, string Value)> _order = new();

    public bool TryGet(Uuid128 key, out string? value)
    {
        if (_at.TryGetValue(key, out var node))
        {
            _order.Remove(node);
            _order.AddFirst(node);
            value = node.Value.Value;
            return true;
        }
        value = null;
        return false;
    }

    public void Put(Uuid128 key, string value)
    {
        if (_at.Count == capacity)
        {
            var last = _order.Last!;
            _order.RemoveLast();
            _at.Remove(last.Value.Key);
        }
        _at[key] = _order.AddFirst((key, value));
    }

    public bool Contains(Uuid128 key) => _at.ContainsKey(key);
}

/// <summary>The scan-poisoning trace: a Zipf(1) hot set of 200 keys and 10,000 keys requested once each, in bursts.</summary>
public static class ScanTrace
{
    public const int HotKeys = 200, Top = 50, WarmUp = 4_000, Rounds = 10, Burst = 1_000, HotPerRound = 2_000;

    /// <summary>The requests: a hot key's rank (0 is the hottest), or -(j + 1) for the j-th scan key. Zipf weights are
    /// integers (2^32 / rank), so the trace is the same on every machine.</summary>
    public static int[] Requests(ulong seed)
    {
        var rng = new SplitMix64(seed);
        var cumulative = new ulong[HotKeys];
        ulong total = 0;
        for (int i = 0; i < HotKeys; i++) cumulative[i] = total += (1UL << 32) / (ulong)(i + 1);
        int Hot()
        {
            ulong u = rng.Next() % total;
            int lo = 0, hi = HotKeys - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (cumulative[mid] > u) hi = mid;
                else lo = mid + 1;
            }
            return lo;
        }
        var requests = new List<int>();
        for (int i = 0; i < WarmUp; i++) requests.Add(Hot());
        int scan = 0;
        for (int r = 0; r < Rounds; r++)
        {
            for (int i = 0; i < Burst; i++) requests.Add(-(++scan));
            for (int i = 0; i < HotPerRound; i++) requests.Add(Hot());
        }
        return [.. requests];
    }

    public static (Uuid128 Key, string Canonical) KeyOf(int request)
    {
        string canonical = request >= 0 ? $"hot request {request}" : $"scan request {-request}";
        return (Hash128.Of(canonical, 41), canonical);
    }

    /// <summary>What one policy did on the trace: hot requests and hits (all, and after the warm-up), and how many of the
    /// top 50 hot keys were resident right after the last burst.</summary>
    public sealed record Outcome(int HotRequests, int HotHits, int HotRequestsAfterWarmUp, int HotHitsAfterWarmUp, int TopResidentAfterLastBurst, int ScanHits)
    {
        public int HotMisses => HotRequests - HotHits;
    }

    public static Outcome Run(int[] requests, Func<int, bool> request, Func<int, bool> resident)
    {
        int hot = 0, hits = 0, hotAfter = 0, hitsAfter = 0, top = 0, scanHits = 0;
        int lastBurstEnd = WarmUp + (Rounds - 1) * (Burst + HotPerRound) + Burst;
        for (int i = 0; i < requests.Length; i++)
        {
            if (i == lastBurstEnd) top = Enumerable.Range(0, Top).Count(resident);
            bool hit = request(requests[i]);
            if (requests[i] < 0)
            {
                if (hit) scanHits++;
                continue;
            }
            hot++;
            if (hit) hits++;
            if (i >= WarmUp)
            {
                hotAfter++;
                if (hit) hitsAfter++;
            }
        }
        return new Outcome(hot, hits, hotAfter, hitsAfter, top, scanHits);
    }

    public static (Outcome Outcome, VersionedS3Fifo<string> Cache) S3Fifo(int[] requests)
    {
        var cache = new VersionedS3Fifo<string>();
        var outcome = Run(requests, r =>
        {
            var (key, canonical) = KeyOf(r);
            if (cache.TryGet(key, canonical, out _)) return true;
            cache.Put(key, canonical, canonical);
            return false;
        }, rank => cache.Where(KeyOf(rank).Key) is Residence.Small or Residence.Main);
        return (outcome, cache);
    }

    public static Outcome LruRun(int[] requests, int capacity)
    {
        var lru = new Lru(capacity);
        return Run(requests, r =>
        {
            var (key, canonical) = KeyOf(r);
            if (lru.TryGet(key, out _)) return true;
            lru.Put(key, canonical);
            return false;
        }, rank => lru.Contains(KeyOf(rank).Key));
    }
}

[Trait("Brick", "W1C_TeachCache")]
public class CacheBudgetTests
{
    [Fact]
    public void SixtyFourKilobytesHoldTheQueuesTheGhostsAndTheIndex()
    {
        var cache = new VersionedS3Fifo<string>();
        Assert.Equal(65_536, cache.BudgetBytes);
        Assert.Equal((775, 78, 697, 697, 4_096), (cache.Capacity, cache.SmallCapacity, cache.MainCapacity, cache.GhostCapacity, cache.IndexSize));
        Assert.Equal(65_511, cache.AccountedBytes);
        Assert.True(cache.AccountedBytes <= cache.BudgetBytes);
        Assert.Equal(cache.Capacity, cache.SmallCapacity + cache.MainCapacity);
        Assert.InRange(cache.SmallCapacity * 10, cache.Capacity - 10, cache.Capacity + 10);   // about 10%
        Assert.Equal(cache.MainCapacity, cache.GhostCapacity);
        Assert.True(2 * (cache.Capacity + cache.GhostCapacity) <= cache.IndexSize);          // the index's load stays under one half
        Assert.Equal(49, VersionedS3Fifo<string>.ResidentSlotBytes);
        // Every budget's plan fits it.
        for (int budget = 400; budget <= 70_000; budget += 997)
        {
            var (n, s, m, g, t) = VersionedS3Fifo<string>.Plan(budget);
            Assert.True((long)n * 49 + (long)g * 16 + (long)t * 4 <= budget);
            Assert.Equal((n, m), (s + m, g));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => new VersionedS3Fifo<string>(100));
    }

    [Fact]
    public void TheVersionNeverGoesBack()
    {
        var cache = new VersionedS3Fifo<string>();
        cache.Advance(4);
        cache.Advance(4);
        Assert.Throws<ArgumentOutOfRangeException>(() => cache.Advance(3));
        Assert.Equal(4UL, cache.Version);
    }
}

[Trait("Brick", "W1C_TeachCache")]
public class CachePolicyTests
{
    /// <summary>1,780 bytes: 20 resident slots, a small queue of 2, a main queue of 18, 18 ghosts and 128 index entries.</summary>
    private const int Tiny = 1_780;

    private static Uuid128 K(string name) => Hash128.Of(name, 1);

    private static VersionedS3Fifo<string> Cache()
    {
        var cache = new VersionedS3Fifo<string>(Tiny);
        Assert.Equal((20, 2, 18, 18, 128), (cache.Capacity, cache.SmallCapacity, cache.MainCapacity, cache.GhostCapacity, cache.IndexSize));
        return cache;
    }

    private static PutResult Put(VersionedS3Fifo<string> cache, string name) => cache.Put(K(name), name, "answer " + name);
    private static bool Get(VersionedS3Fifo<string> cache, string name) => cache.TryGet(K(name), name, out _);

    [Fact]
    public void ASmallEntryHitOnceIsDemotedToTheGhostListAndOneHitTwiceMovesToMain()
    {
        var cache = Cache();
        Assert.Equal(PutResult.Small, Put(cache, "a"));
        Assert.True(Get(cache, "a"));
        Put(cache, "b");
        Put(cache, "c");                                   // the small queue was full: "a", hit once, leaves it
        Assert.Equal(Residence.Ghost, cache.Where(K("a")));
        Assert.Equal(Residence.Small, cache.Where(K("b")));
        Put(cache, "d");                                   // "b", never hit, leaves too
        Assert.Equal(Residence.Ghost, cache.Where(K("b")));
        Assert.True(Get(cache, "d"));
        Assert.True(Get(cache, "d"));
        Put(cache, "e");
        Put(cache, "f");                                   // "d", hit twice, goes to main
        Assert.Equal(Residence.Main, cache.Where(K("d")));
        Assert.Equal((1L, 3L), (cache.Promotions, cache.Demotions));
        Assert.False(Get(cache, "a"));                     // a ghost holds no answer
    }

    [Fact]
    public void AKeyTheGhostListRemembersGoesStraightToMain()
    {
        var cache = Cache();
        foreach (string k in new[] { "a", "b", "c" }) Put(cache, k);
        Assert.Equal(Residence.Ghost, cache.Where(K("a")));
        Assert.Equal(PutResult.Main, Put(cache, "a"));
        Assert.Equal(Residence.Main, cache.Where(K("a")));
        Assert.Equal(1L, cache.GhostHits);
        Assert.True(Get(cache, "a"));
        Assert.Equal(Residence.None, cache.Where(K("never")));
    }

    [Fact]
    public void TheMainHandGivesAHitEntryAnotherPassAndEvictsTheFirstWithoutHits()
    {
        var cache = Cache();
        // Twenty keys through the small queue leave the first eighteen as ghosts; each comes back straight to main.
        for (int i = 0; i < 20; i++) Put(cache, "g" + i);
        for (int i = 0; i < 18; i++) Assert.Equal(PutResult.Main, Put(cache, "g" + i));
        Assert.Equal(18, cache.MainCount);
        for (int i = 0; i < 9; i++) Assert.True(Get(cache, "g" + i));
        // Nine more main insertions: the hand passes g0..g8 (hit once each) and evicts g9..g17.
        for (int i = 0; i < 9; i++)
        {
            Put(cache, "h" + i);
            Put(cache, "x" + i);
            Put(cache, "y" + i);
            Assert.Equal(PutResult.Main, Put(cache, "h" + i));
        }
        for (int i = 0; i < 9; i++) Assert.Equal(Residence.Main, cache.Where(K("g" + i)));
        for (int i = 9; i < 18; i++) Assert.Equal(Residence.None, cache.Where(K("g" + i)));
        Assert.Equal(9L, cache.Evictions);
    }

    [Fact]
    public void AHitCounterHasTwoBits()
    {
        var cache = Cache();
        Put(cache, "a");
        for (int i = 0; i < 10; i++) Assert.True(Get(cache, "a"));
        Assert.Equal(3, cache.HitsOf(K("a")));
        Assert.Equal(-1, cache.HitsOf(K("b")));
    }
}

[Trait("Brick", "W1C_TeachCache")]
public class CacheGuardTests(ITestOutputHelper output)
{
    /// <summary>
    /// 1,000 different requests forced onto the key of another (all 128 bits equal, so any 64-bit half too). With the
    /// verifier, none gets the other's answer and none overwrites it; without it (the control), every one does. A key
    /// equal in one 64-bit half only is a different key to the index, verifier or not.
    /// <para>
    /// Run 2's bar (2026-12-23, set before run 2): the fenced code reproduces run 1's numbers exactly. The verified
    /// cache is the public <see cref="VersionedS3Fifo{TValue}"/>; the control is the same generic cache compiled with
    /// the tests' <see cref="NoExactCheck"/> instead of run 1's constructor flag. Run 1: verified 0 misroutes, 0
    /// overwrites, 0 half-key hits; control 1,000, 1,000 and 0 (both pinned below, as they were in run 1).
    /// </para>
    /// </summary>
    [Fact]
    public void AForcedKeyCollisionNeverServesAnotherRequestsAnswer()
    {
        static (int Misroutes, int Overwrites, int HalfHits) Run<TChecks>(VersionedS3Fifo<string, TChecks> cache) where TChecks : struct, IAnswerChecks
        {
            int misroutes = 0, overwrites = 0, halfHits = 0;
            for (int i = 0; i < 1_000; i++)
            {
                string a = $"uppercase $0 #{i}", b = $"lowercase $0 #{i}";
                var key = Hash128.Of(a, 3);
                cache.Put(key, a, "plan A " + i);
                if (cache.TryGet(key, b, out string? served) && served == "plan A " + i) misroutes++;
                if (cache.Put(key, b, "plan B " + i) != PutResult.Collision) overwrites++;
                if (cache.TryGet(new Uuid128(key.Hi ^ 1, key.Lo), a, out _)) halfHits++;
                if (cache.TryGet(new Uuid128(key.Hi, key.Lo ^ 1), a, out _)) halfHits++;
            }
            return (misroutes, overwrites, halfHits);
        }
        var verified = Run(new VersionedS3Fifo<string>());
        var control = Run(new VersionedS3Fifo<string, NoExactCheck>(VersionedS3Fifo<string>.DefaultBudgetBytes));
        output.WriteLine($"forced collisions: 1000; verified: misroutes {verified.Misroutes}, overwrites {verified.Overwrites}, half-key hits {verified.HalfHits}; "
                         + $"control without the verifier: misroutes {control.Misroutes}, overwrites {control.Overwrites}, half-key hits {control.HalfHits}");
        Assert.Equal((0, 0, 0), verified);
        Assert.Equal((1_000, 1_000, 0), control);
    }

    /// <summary>
    /// 300 keys read 20,000 times (seeded) while 30 of their answers change at each of 19 version bumps. Versioned: no
    /// answer served is stale. The control serves any slot whatever its version, and serves stale answers.
    /// <para>
    /// Run 2's bar (2026-12-23, set before run 2): the fenced code reproduces run 1's numbers exactly, with the control
    /// compiled with the tests' <see cref="NoVersionCheck"/> instead of run 1's constructor flag. Run 1: versioned
    /// 15,324 served, 0 stale; control 19,574 served, 10,863 stale. Pinned below; run 1's own bars stay as they were.
    /// </para>
    /// </summary>
    [Fact]
    public void AVersionBumpLeavesNoStaleAnswer()
    {
        static (int Served, int Stale, int Requests) Run<TChecks>(VersionedS3Fifo<string, TChecks> cache, ulong seed) where TChecks : struct, IAnswerChecks
        {
            var rng = new SplitMix64(seed);
            var generation = new int[300];
            int served = 0, stale = 0;
            for (int i = 0; i < 20_000; i++)
            {
                if (i > 0 && i % 1_000 == 0)
                {
                    cache.Advance(cache.Version + 1);
                    for (int c = 0; c < 30; c++) generation[rng.NextInt(300)]++;
                }
                int k = (int)(rng.Next() % 300 * (rng.Next() % 300) / 300);   // skewed toward low keys
                string canonical = "request " + k, truth = $"answer {k} generation {generation[k]}";
                var key = Hash128.Of(canonical, 5);
                if (cache.TryGet(key, canonical, out string? answer))
                {
                    served++;
                    if (answer != truth) stale++;
                }
                else cache.Put(key, canonical, truth);
            }
            return (served, stale, 20_000);
        }
        var versioned = Run(new VersionedS3Fifo<string>(), 8);
        var control = Run(new VersionedS3Fifo<string, NoVersionCheck>(VersionedS3Fifo<string>.DefaultBudgetBytes), 8);
        output.WriteLine($"staleness over {versioned.Requests} requests, 19 bumps: versioned served {versioned.Served}, stale {versioned.Stale}; "
                         + $"unversioned control served {control.Served}, stale {control.Stale}");
        Assert.Equal(0, versioned.Stale);
        Assert.True(versioned.Served > 10_000);
        Assert.True(control.Stale > 0);
        // Run 2's bar: run 1's numbers, exactly.
        Assert.Equal((15_324, 0), (versioned.Served, versioned.Stale));
        Assert.Equal((19_574, 10_863), (control.Served, control.Stale));
    }

    [Fact]
    public void ValidThenTrapThenValidGivesTheSameAnswer()
    {
        var cache = new VersionedS3Fifo<string>();
        const string Request = "uppercase $0", Other = "lowercase $0";
        var key = Hash128.Of(Request, 1);
        cache.Advance(2);
        Assert.Equal(PutResult.Small, cache.Put(key, Request, "plan upper"));
        Assert.True(cache.TryGet(key, Request, out string? first));
        // Traps: another request on the same key, its answer, a version that goes back, a missing text.
        Assert.False(cache.TryGet(key, Other, out _));
        Assert.Equal(PutResult.Collision, cache.Put(key, Other, "plan lower"));
        Assert.Throws<ArgumentOutOfRangeException>(() => cache.Advance(1));
        Assert.Throws<ArgumentNullException>(() => cache.TryGet(key, null!, out _));
        Assert.Throws<ArgumentNullException>(() => cache.Put(key, Request, null!));
        Assert.True(cache.TryGet(key, Request, out string? second));
        Assert.Equal(first, second);
        Assert.Equal("plan upper", second);
        // After a bump the old answer is refused, and the same request is answered again once it is put.
        cache.Advance(3);
        Assert.False(cache.TryGet(key, Request, out _));
        Assert.Equal(PutResult.Updated, cache.Put(key, Request, "plan upper v3"));
        Assert.True(cache.TryGet(key, Request, out string? third));
        Assert.Equal("plan upper v3", third);
        Assert.Equal((1L, 1L), (cache.StaleRefused, cache.CollisionsRefused));
    }

    /// <summary>
    /// The public cache allocates nothing per <see cref="VersionedS3Fifo{TValue, TChecks}.TryGet"/>, <c>Put</c>,
    /// <c>Where</c> or <c>Advance</c>, while every policy path runs. Run 2's bar (2026-12-23, set before run 2): still 0
    /// bytes with the checks as a struct type argument, as run 1 measured with its flags.
    /// </summary>
    [Fact]
    public void TheCacheAllocatesNothingPerOperation()
    {
        var cache = new VersionedS3Fifo<string>();
        var rng = new SplitMix64(4);
        int[] order = [.. Enumerable.Range(0, 10_000).Select(_ => (int)(rng.Next() % 2_000 * (rng.Next() % 2_000) / 2_000))];
        var keys = Enumerable.Range(0, 2_000).Select(i => Hash128.Of("request " + i, 2)).ToArray();
        string[] texts = [.. Enumerable.Range(0, 2_000).Select(i => "request " + i)];
        string[] answers = [.. Enumerable.Range(0, 2_000).Select(i => "answer " + i)];
        int step = 0;
        long bytes = Probe.FewestBytes(() =>
        {
            foreach (int i in order)
            {
                if (++step % 2_500 == 0) cache.Advance(cache.Version + 1);
                if (!cache.TryGet(keys[i], texts[i], out _)) cache.Put(keys[i], texts[i], answers[i]);
                _ = cache.Where(keys[i]);
            }
        });
        Assert.True(cache.Promotions > 0 && cache.Demotions > 0 && cache.GhostHits > 0 && cache.Evictions > 0 && cache.StaleRefused > 0);
        Assert.Equal(0, bytes);
    }
}

[Trait("Brick", "W1C_TeachCache")]
public class ScanPoisonTests(ITestOutputHelper output)
{
    /// <summary>
    /// Run 1's numbers (2026-12-23, results/teachcache_run1.md, section 1) for each seed: S3-FIFO's hot hits of 24,000
    /// and after the warm-up of 20,000, its top-50 hot keys resident after the last burst; the LRU's same three; and
    /// S3-FIFO's promotions, quick demotions, ghost hits and main evictions.
    /// </summary>
    private static readonly Dictionary<ulong, (int, int, int, int, int, int, long, long, long, long)> Run1 = new()
    {
        [1UL] = (23_702, 19_955, 50, 21_926, 18_125, 0, 145, 10_021, 54, 0),
        [2UL] = (23_708, 19_966, 50, 21_908, 18_108, 0, 141, 10_015, 58, 0),
    };

    /// <summary>
    /// The bars, set before the first run: on each seed, S3-FIFO misses at most half as many hot requests as an LRU
    /// holding as many answers, keeps at least 45 of the top 50 hot keys through the last 1,000-key scan, where the LRU
    /// keeps at most 5, and no scan key is ever a hit.
    /// <para>
    /// Run 2's bar (2026-12-23, set before run 2): on the fenced code every count of run 1 comes back exactly, on both
    /// seeds (<see cref="Run1"/>: seed 1, S3-FIFO 23,702 hot hits, 19,955 after the warm-up, 50 of the top 50 kept;
    /// the LRU 21,926, 18,125 and 0; 145 promotions, 10,021 demotions, 54 ghost hits, 0 main evictions; seed 2,
    /// 23,708, 19,966, 50; 21,908, 18,108, 0; 141, 10,015, 58, 0). A pin of an earlier run proves reproduction only,
    /// not the policy: the bars above are the policy's.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(1UL)]
    [InlineData(2UL)]
    public void AScanDoesNotFlushTheHotSetAsItFlushesAnLru(ulong seed)
    {
        int[] requests = ScanTrace.Requests(seed);
        Assert.Equal(ScanTrace.WarmUp + ScanTrace.Rounds * (ScanTrace.Burst + ScanTrace.HotPerRound), requests.Length);
        Assert.Equal(10_000, requests.Count(r => r < 0));
        Assert.Equal(10_000, requests.Where(r => r < 0).Distinct().Count());
        var (s3, cache) = ScanTrace.S3Fifo(requests);
        var lru = ScanTrace.LruRun(requests, cache.Capacity);
        output.WriteLine($"seed {seed}: S3-FIFO {s3}, hot misses {s3.HotMisses}; LRU({cache.Capacity}) {lru}, hot misses {lru.HotMisses}; "
                         + $"S3-FIFO promotions {cache.Promotions}, demotions {cache.Demotions}, ghost hits {cache.GhostHits}, main evictions {cache.Evictions}");
        Assert.Equal(lru.HotRequests, s3.HotRequests);
        Assert.True(2 * s3.HotMisses <= lru.HotMisses, $"S3-FIFO misses {s3.HotMisses} hot requests, the LRU {lru.HotMisses}");
        Assert.True(s3.TopResidentAfterLastBurst >= 45, $"S3-FIFO keeps {s3.TopResidentAfterLastBurst} of the top 50");
        Assert.True(lru.TopResidentAfterLastBurst <= 5, $"the LRU keeps {lru.TopResidentAfterLastBurst} of the top 50");
        Assert.Equal((0, 0), (s3.ScanHits, lru.ScanHits));
        // Run 2's bar: run 1's numbers, exactly.
        Assert.Equal((24_000, 20_000), (s3.HotRequests, s3.HotRequestsAfterWarmUp));
        Assert.Equal(Run1[seed], (s3.HotHits, s3.HotHitsAfterWarmUp, s3.TopResidentAfterLastBurst, lru.HotHits, lru.HotHitsAfterWarmUp,
                                  lru.TopResidentAfterLastBurst, cache.Promotions, cache.Demotions, cache.GhostHits, cache.Evictions));
    }

    [Fact]
    public void TwoRunsWithOneSeedGiveTheSameResult()
    {
        string Digest(ulong seed)
        {
            int[] requests = ScanTrace.Requests(seed);
            var (outcome, cache) = ScanTrace.S3Fifo(requests);
            string where = string.Concat(Enumerable.Range(0, ScanTrace.HotKeys).Select(r => (int)cache.Where(ScanTrace.KeyOf(r).Key)));
            return $"{outcome} {cache.Promotions} {cache.Demotions} {cache.GhostHits} {cache.Evictions} {cache.SmallCount} {cache.MainCount} {cache.GhostCount} {where}";
        }
        Assert.Equal(ScanTrace.Requests(1), ScanTrace.Requests(1));
        Assert.NotEqual(ScanTrace.Requests(1), ScanTrace.Requests(2));
        Assert.Equal(Digest(1), Digest(1));
    }
}
