using System.Text.Json.Nodes;
using Doryn.Automation.Planning;
using Doryn.PostHorizon.W1C_TeachCache;
using Xunit;
using static Doryn.PostHorizon.W2A_Route1.RouteShared;

namespace Doryn.PostHorizon.W2A_Route1;

/// <summary>
/// The decode cache's key holds everything a decode depends on (the decoder's model, the view's version, its registers'
/// indices, types and integer flags, its text; a retry's adds the first attempt and the hint), and nothing else, so a
/// request that differs only in a literal value is served the same decode, run on its own values.
/// </summary>
[Trait("Brick", "W2A_Route1")]
public class CacheKeyTests
{
    private const string Model = "scripted:key";

    [Fact]
    public void TheFirstKeyChangesWithEachThingADecodeReads()
    {
        var view = RequestView.Of("from the quantities 4096, 5 and 35, add up the listed", 1);
        Assert.Equal(3, view.Registers.Count);
        string key = CachedDecoder.FirstKey(Model, view);
        Assert.NotEqual(key, CachedDecoder.FirstKey(Model + "x", view));
        Assert.NotEqual(key, CachedDecoder.FirstKey(Model, view with { Version = 2 }));
        Assert.NotEqual(key, CachedDecoder.FirstKey(Model, view with { Text = view.Text + " " }));
        var r = view.Registers[1];
        Assert.NotEqual(key, CachedDecoder.FirstKey(Model, view with { Registers = [view.Registers[0], r with { Type = RegisterType.String }, view.Registers[2]] }));
        Assert.NotEqual(key, CachedDecoder.FirstKey(Model, view with { Registers = [view.Registers[0], r with { Value = JsonValue.Create(5.5) }, view.Registers[2]] }));
        Assert.NotEqual(key, CachedDecoder.FirstKey(Model, view with { Registers = [view.Registers[0], r with { Index = 7 }, view.Registers[2]] }));
        // A literal value of the same type is not part of it: the model never reads it.
        Assert.Equal(key, CachedDecoder.FirstKey(Model, view with { Registers = [view.Registers[0], r with { Value = JsonValue.Create(6), Text = "6" }, view.Registers[2]] }));
        Assert.Equal(key, CachedDecoder.FirstKey(Model, RequestView.Of("from the quantities 22, 60 and 2, add up the listed", 1)));
    }

    [Fact]
    public void TheRetryKeyChangesWithTheHintAndTheFirstAttempt()
    {
        var view = RequestView.Of(Blorp, 1);
        string key = CachedDecoder.RetryKey(Model, view, UpperPlan, "refused: a");
        Assert.NotEqual(key, CachedDecoder.RetryKey(Model, view, UpperPlan, "refused: b"));
        Assert.NotEqual(key, CachedDecoder.RetryKey(Model, view, BrokenJson, "refused: a"));
        Assert.NotEqual(key, CachedDecoder.FirstKey(Model, view));
        Assert.Equal(key, CachedDecoder.RetryKey(Model, RequestView.Of("blorp \"other words\"", 1), UpperPlan, "refused: a"));
    }

    [Fact]
    public void ACachedDecodeIsServedWithTheAskingRequestsViewAndRunsOnItsValues()
    {
        var decoder = new ScriptedDecoder(1, _ => "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.replace@1\",\"params\":{\"text\":\"{{ inputs.arg0 }}\",\"find\":\"{{ inputs.arg1 }}\",\"with\":\"{{ inputs.arg2 }}\"}}]}");
        var executor = new RecordingExecutor();
        var host = new RouteHost(new Route1(Sources, decoder), executor, 5);
        string one = "the blurb: \"mail the contract to finance\". change every \"contract\" to \"magnet\" in the listed memo-ready";
        string two = "the blurb: \"bring the kettle home\". change every \"kettle\" to \"parrot\" in the listed memo-ready";
        var first = host.Handle(one);
        var second = host.Handle(two);
        Assert.Equal(Route1.Model, first.Answer.Stage);
        Assert.Equal(Route1.Cache, second.Answer.Stage);
        Assert.Equal(1, decoder.Firsts);
        Assert.True(first.Answer.DecodedBytes > 0);
        Assert.Equal(0, second.Answer.DecodedBytes);
        Assert.Equal(Route1.Acted, second.Answer.Outcome);
        Assert.Equal(first.Answer.Text, second.Answer.Text);
        Assert.Equal(two, second.Answer.View!.Request);
        Assert.Equal("mail the magnet to finance", first.Run!.Value.Output!.GetValue<string>());
        Assert.Equal("bring the parrot home", second.Run!.Value.Output!.GetValue<string>());
        Assert.Equal(2, executor.Calls.Count);
    }

    [Fact]
    public void ARetryIsCachedUnderItsOwnKey()
    {
        var decoder = Script(BrokenJson, UpperPlan);
        var route = new Route1(Sources, decoder);
        var a = route.Answer(Blorp);
        var b = route.Answer(Blorp);
        Assert.Equal((1, 1), (decoder.Firsts, decoder.Retries));
        Assert.Equal(a.Outcome, b.Outcome);
        Assert.Equal(a.RetryRefusedBy, b.RetryRefusedBy);
        Assert.True(b.Attempts.All(x => x.Cached));
        Assert.Equal(0, b.DecodedBytes);
        Assert.Equal(2L, route.DecodeCache!.Cache.Hits);
    }

    [Fact]
    public void ARetryAfterAnotherHintIsDecodedAgainAndTheSameHintIsServed()
    {
        var inner = Script(BrokenJson, UpperPlan);
        var cached = new CachedDecoder(inner, 3);
        var first = cached.First(Blorp);
        Assert.NotNull(cached.Retry(Blorp, first, "refused: a"));
        Assert.True(cached.Retry(Blorp, first, "refused: a")!.Cached);
        Assert.False(cached.Retry(Blorp, first, "refused: b")!.Cached);
        Assert.Equal(2, inner.Retries);
        Assert.Equal(["refused: a", "refused: b"], inner.Hints);
    }

    [Fact]
    public void ADecodeForAnotherRequestIsRefused()
    {
        var wrong = new MisboundDecoder();
        Assert.Throws<InvalidOperationException>(() => new Route1(Sources, wrong).Answer(Blorp));
        Assert.Throws<InvalidOperationException>(() => new Route1(Sources, wrong, cacheSeed: null).Answer(Blorp));
    }

    /// <summary>A decoder that answers for another request than it was asked.</summary>
    private sealed class MisboundDecoder : IPlanDecoder
    {
        public int View => 1;
        public string Model => "misbound";
        public Decode First(string request) => new(UpperPlan, RequestView.Of(request + " ", 1), null);
        public Decode? Retry(string request, Decode first, string hint) => null;
    }
}

/// <summary>
/// The teach overlay comes first, by its version: a teach or a forget rebuilds the roles the guards, the reader and the
/// table read, and moves the cache's version, so no decode cached before it is served after it.
/// </summary>
[Trait("Brick", "W2A_Route1")]
public class TeachTests
{
    [Fact]
    public void ATeachAndAForgetChangeTheAnswerAndInvalidateTheCacheByVersion()
    {
        var store = TeachOverlayStore.Create(TeachContext.Of(Data), 7);
        var decoder = Script(UpperPlan, UpperPlan);
        var host = new RouteHost(new Route1(Sources, decoder, store), null, 9);
        var route = host.Route;

        var before = host.Handle(Blorp);
        Assert.Equal((Route1.Asked, Route1.Model, 0UL), (before.Answer.Outcome, before.Answer.Stage, before.Answer.CacheVersion));
        Assert.Equal(["G2"], before.Answer.RefusedBy);
        var cached = host.Handle(Blorp);
        Assert.Equal(Route1.Cache, cached.Answer.Stage);
        Assert.Equal(1, decoder.Firsts);

        Assert.Equal(1UL, store.Teach("blorp {obj}", "text.upper", 0));
        var taught = host.Handle(Blorp);
        Assert.Equal(1UL, taught.Answer.CacheVersion);
        Assert.Equal(1UL, route.State.Version);
        Assert.Equal(Route1.Acted, taught.Answer.Outcome);
        Assert.Equal(Route1.Lookup, taught.Answer.Stage);
        Assert.Equal(UpperPlan, taught.Answer.Text);
        Assert.Equal(1, decoder.Firsts);

        Assert.Equal(2UL, store.Forget("blorp {obj}"));
        var forgotten = host.Handle(Blorp);
        Assert.Equal(2UL, forgotten.Answer.CacheVersion);
        Assert.Equal(Route1.Model, forgotten.Answer.Stage);
        Assert.Equal(Route1.Asked, forgotten.Answer.Outcome);
        Assert.Equal(2, decoder.Firsts);
        Assert.True(route.DecodeCache!.Cache.StaleRefused >= 1);
        Assert.Equal(2UL, route.DecodeCache.Version);
    }

    [Fact]
    public void ATaughtCueGroundsTheDecodersPlanForG2()
    {
        var store = TeachOverlayStore.Create(TeachContext.Of(Data), 7);
        const string request = "zorp \"a quiet harbour\", \"a calm sea\", \"a dark sky\" and \"a long road\" at 5";
        var decoder = Script(UpperPlan, UpperPlan);
        var route = new Route1(Sources, decoder, store, cacheSeed: null);
        Assert.Contains("G2", route.Answer(request).RefusedBy);
        store.Teach("zorp {obj}", "text.upper", 0);
        var a = route.Answer(request);
        Assert.Equal(Route1.Model, a.Stage);
        Assert.Equal(Route1.Acted, a.Outcome);
        Assert.Empty(a.RefusedBy);
        Assert.Equal(2, decoder.Firsts);
    }
}
