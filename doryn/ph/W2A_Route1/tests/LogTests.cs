using System.Text.Json.Nodes;
using Doryn.Automation.Json;
using Doryn.PostHorizon.W1C_TeachCache;
using Xunit;
using static Doryn.PostHorizon.W2A_Route1.RouteShared;

namespace Doryn.PostHorizon.W2A_Route1;

/// <summary>
/// The log line: exactly its eight fields; a UUIDv7-style id whose tick is the logical tick (the store's version, never a
/// clock) and whose counter counts the requests at that tick; the outcome; who refused; the cache's version; and a
/// latency that is only measured (this class checks it is a number and nothing else). No text of the request or of any
/// answer is in it.
/// </summary>
[Trait("Brick", "W2A_Route1")]
public class LogTests
{
    private static JsonObject Parsed(JsonObject log) => (JsonObject)JsonValues.Parse(log.ToJsonString())!;

    [Fact]
    public void EachLineHasExactlyItsFieldsAndNoTextOfTheRequestOrAnswer()
    {
        var host = new RouteHost(new Route1(Sources, Script(BrokenJson, UpperPlan), cacheSeed: null), new RecordingExecutor(), 3);
        foreach (string? request in new[] { Replace.Request, Scale.Request, O.Request, OfBytes(201), null, Blorp })
        {
            var reply = host.Handle(request);
            var log = Parsed(reply.Log);
            Assert.Equal(RouteLog.Fields.Order(StringComparer.Ordinal), log.Select(kv => kv.Key).Order(StringComparer.Ordinal));
            Assert.Contains(log["outcome"]!.GetValue<string>(), new[] { Route1.Acted, Route1.Asked, Route1.Declined });
            Assert.Equal(reply.Answer.Outcome, log["outcome"]!.GetValue<string>());
            Assert.Equal(reply.Answer.Stage, log["stage"]!.GetValue<string>());
            Assert.Equal(reply.Answer.Retried, log["retried"]!.GetValue<bool>());
            Assert.Equal(reply.Answer.RefusedBy, log["refused_by"]!.AsArray().Select(n => n!.GetValue<string>()));
            Assert.Equal(reply.Answer.CacheVersion, log["cache_ver"]!.GetValue<ulong>());
            Assert.Equal("number", JsonValues.TypeOf(log["latency_us"]));
            string line = log.ToJsonString();
            if (request is { Length: > 0 }) Assert.DoesNotContain(request, line, StringComparison.Ordinal);
            Assert.DoesNotContain("\"kind\"", line, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheRetryFieldsSayWhoRefusedEachAttempt()
    {
        var host = new RouteHost(new Route1(Sources, Script(BrokenJson, UpperPlan), cacheSeed: null), null, 3);
        var log = Parsed(host.Handle(Blorp).Log);
        Assert.True(log["retried"]!.GetValue<bool>());
        Assert.Equal(["json"], log["refused_by"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(["G2"], log["retry_refused_by"]!.AsArray().Select(n => n!.GetValue<string>()));
        var plain = Parsed(host.Handle(Scale.Request).Log);
        Assert.False(plain["retried"]!.GetValue<bool>());
        Assert.Null(plain["retry_refused_by"]);
        Assert.Empty(plain["refused_by"]!.AsArray());
        var cap = Parsed(host.Handle(OfBytes(300)).Log);
        Assert.Equal([Route1.HostCap], cap["refused_by"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(Route1.Cap, cap["stage"]!.GetValue<string>());
    }

    [Fact]
    public void TheIdIsAUuid7OnTheLogicalTickAndCountsWithinIt()
    {
        var store = TeachOverlayStore.Create(TeachContext.Of(Data), 7);
        var host = new RouteHost(new Route1(Sources, null, store), null, 3);
        var ids = new List<Uuid128>();
        for (int i = 0; i < 3; i++) ids.Add(host.Handle(Scale.Request).Id);
        store.Teach("blorp {obj}", "text.upper", 0);
        var taught = host.Handle(Blorp);
        ids.Add(taught.Id);
        ids.Add(host.Handle(Blorp).Id);
        Assert.All(ids, id => Assert.True(Uuid7Builder.IsV7(id)));
        Assert.Equal([0UL, 0UL, 0UL, 1UL, 1UL], ids.Select(Uuid7Builder.TickOf));
        Assert.Equal([0u, 1u, 2u, 0u, 1u], ids.Select(Uuid7Builder.CounterOf));
        Assert.Equal(ids.Order(), ids);
        Assert.Equal(taught.Id, Uuid128.Parse(taught.Log["id"]!.GetValue<string>()));
        Assert.Equal(1UL, taught.Log["cache_ver"]!.GetValue<ulong>());
    }

    [Fact]
    public void TheSameSeedGivesTheSameIds()
    {
        string Ids(ulong seed)
        {
            var host = new RouteHost(new Route1(Sources), null, seed);
            return string.Join(",", Enumerable.Range(0, 4).Select(_ => host.Handle(Scale.Request).Id.ToString()));
        }
        Assert.Equal(Ids(42), Ids(42));
        Assert.NotEqual(Ids(42), Ids(43));
    }
}
