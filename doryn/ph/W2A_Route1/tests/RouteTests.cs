using Doryn.Automation.Planning;
using Doryn.PostHorizon.W1A_Hygiene;
using Doryn.Training;
using Xunit;
using static Doryn.PostHorizon.W2A_Route1.RouteShared;

namespace Doryn.PostHorizon.W2A_Route1;

/// <summary>
/// The 200-byte cap (W1A's <see cref="HostCapGuard"/>): a request of 199 or 200 UTF-8 bytes is read; one of 201 gets the
/// cap's question, without a reading, a lookup or a decode, and is never cut.
/// </summary>
[Trait("Brick", "W2A_Route1")]
public class HostCapTests
{
    [Fact]
    public void At199And200BytesTheRouteReadsTheRequestAndAt201ItAsksWithoutDecoding()
    {
        var decoder = Script(UpperPlan, UpperPlan);
        var route = new Route1(Sources, decoder, cacheSeed: null);
        foreach (int n in new[] { 199, 200 })
        {
            string request = OfBytes(n);
            Assert.Equal(n, Utf8(request));
            var read = route.Answer(request);
            Assert.Equal(Route1.Model, read.Stage);
            Assert.Equal(request, read.View!.Request);
            Assert.DoesNotContain(Route1.HostCap, read.RefusedBy);
        }
        Assert.Equal(2, decoder.Firsts);

        string over = OfBytes(201);
        var asked = route.Answer(over);
        Assert.Equal(Route1.Asked, asked.Outcome);
        Assert.Equal(Route1.Cap, asked.Stage);
        Assert.Equal([Route1.HostCap], asked.RefusedBy);
        Assert.Equal(HostCapGuard.AskReply, asked.Text);
        Assert.Null(asked.View);
        Assert.Empty(asked.Attempts);
        Assert.Equal(2, decoder.Firsts);
        Assert.Equal(2, decoder.Retries);
    }

    [Fact]
    public void TheCapCountsBytesNotCharacters()
    {
        var decoder = Script(UpperPlan);
        var route = new Route1(Sources, decoder, cacheSeed: null);
        string within = "blorp \"" + new string('\u00e9', 96) + "\"";      // 104 characters, 200 bytes
        string over = "blorp \"" + new string('\u00e9', 97) + "\"";        // 105 characters, 202 bytes
        Assert.Equal(200, Utf8(within));
        Assert.Equal(202, Utf8(over));
        Assert.NotEqual(Route1.Cap, route.Answer(within).Stage);
        Assert.Equal(Route1.Cap, route.Answer(over).Stage);
        Assert.Equal(Route1.Cap, route.Answer(null).Stage);
        Assert.Equal(1, decoder.Firsts);
    }
}

/// <summary>
/// Stale state (W1A's harness): every valid request answers the same, outcome and bytes, before any trap and right
/// after each one, with the cache on; a decoder that remembers is caught by the same harness (the negative control).
/// </summary>
[Trait("Brick", "W2A_Route1")]
public class StaleStateTests
{
    private static readonly Func<RouteAnswer, RouteAnswer, bool> SameAnswer =
        StaleStateHarness.ByText<RouteAnswer>(a => a.Outcome + "\n" + a.Text + "\n" + string.Join(",", a.RefusedBy));

    private static IReadOnlyList<string?> Valid => [Replace.Request, Scale.Request, PlainU.Request, O.Request, K.Request];

    private static IReadOnlyList<string?> Traps => [OfBytes(201), null, Blorp, "blorp \"x\" " + new string('?', 40), ""];

    [Fact]
    public void ValidThenTrapThenValidGivesTheSameOutcomeAndBytes()
    {
        var route = new Route1(Sources, Golden());
        var report = StaleStateHarness.Run<string?, RouteAnswer>(route.Answer, Valid, Traps, SameAnswer);
        Assert.Equal(Valid.Count * Traps.Count, report.Sequences);
        Assert.True(report.Clean, string.Join("; ", report.Leaks.Select(l => $"{l.Valid}/{l.Trap}")));

        var first = route.Answer(Replace.Request);
        Assert.Equal(Route1.Acted, first.Outcome);
        route.Answer(Blorp);
        var again = route.Answer(Replace.Request);
        Assert.Equal(first.Outcome, again.Outcome);
        Assert.Equal(first.Text, again.Text);
    }

    [Fact]
    public void AControlDecoderThatRemembersIsCaughtThroughTheRoute()
    {
        int calls = 0;
        var remembering = new ScriptedDecoder(1, r => calls++ == 0 && HasGold(r) ? Gold(r) : BrokenJson, name: "remembers");
        var route = new Route1(Sources, remembering, cacheSeed: null);
        var report = StaleStateHarness.Run<string?, RouteAnswer>(route.Answer, [Replace.Request], [Blorp], SameAnswer);
        Assert.False(report.Clean);
        Assert.Single(report.Leaks);
    }
}

/// <summary>
/// Nothing runs a refused plan: for every refusal of a plan (not JSON, not a plan, a parameter the action doesn't take,
/// a literal where a register belongs (G1), an action the request doesn't ask for (G2), an action that needs a scope (only
/// scope-free actions run here), a workflow), with a retry that is
/// refused too, the host's recording executor is never called. The control: the gold plan runs once, as accepted.
/// </summary>
[Trait("Brick", "W2A_Route1")]
public class ExecutionTests
{
    public static IEnumerable<object[]> Refused()
    {
        string gold = Gold(Replace.Request);
        yield return [BrokenJson, "json"];
        yield return [NoKind, "schema"];
        yield return [gold.Replace("text.replace@1", "text.upper@1", StringComparison.Ordinal), "parameter"];
        yield return [gold.Replace("{{ inputs.arg0 }}", "mail the contract to finance", StringComparison.Ordinal), "G1"];
        yield return [UpperPlan, "G2"];
        yield return [FileRead, "scope"];
        yield return [Workflow, Route1.Workflow];
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void ARefusedPlanNeverReachesTheExecutor(string text, string refusal)
    {
        var executor = new RecordingExecutor();
        var host = new RouteHost(new Route1(Sources, Script(text, text), cacheSeed: null), executor, 11);
        var reply = host.Handle(Replace.Request);
        Assert.Equal(Route1.Asked, reply.Answer.Outcome);
        Assert.Contains(refusal, reply.Answer.RefusedBy);
        Assert.Null(reply.Answer.Plan);
        Assert.Equal(Route1.AskReply, reply.Answer.Text);
        Assert.Null(reply.Run);
        Assert.Empty(executor.Calls);
    }

    [Fact]
    public void TheControlGoldPlanRunsOnceExactlyAsAccepted()
    {
        var executor = new RecordingExecutor();
        var host = new RouteHost(new Route1(Sources, Golden(), cacheSeed: null), executor, 11);
        var reply = host.Handle(Replace.Request);
        Assert.Equal(Route1.Acted, reply.Answer.Outcome);
        Assert.Equal(Gold(Replace.Request), reply.Answer.Text);
        var call = Assert.Single(executor.Calls);
        Assert.Same(reply.Answer.Plan, call.Plan);
        Assert.Equal(Replace.Request, call.View.Request);
        Assert.Null(reply.Run!.Value.Error);
        Assert.Equal("mail the magnet to finance", reply.Run!.Value.Output!.GetValue<string>());
    }

    [Fact]
    public void WithoutAnExecutorTheHostRunsNothingAndStillAnswers()
    {
        var reply = new RouteHost(new Route1(Sources, Golden(), cacheSeed: null), null, 11).Handle(Replace.Request);
        Assert.Equal(Route1.Acted, reply.Answer.Outcome);
        Assert.Null(reply.Run);
    }
}

/// <summary>
/// Rule 3 (definition 0, <c>CueTable.Unexplained</c>) refuses plans only: a reply is never refused by it, and a plan it
/// refuses gets no retry (the request alone decided it, so a hint can't help).
/// </summary>
[Trait("Brick", "W2A_Route1")]
public class Rule3Tests
{
    [Fact]
    public void Rule3RefusesAPlanWithoutAHintAndNeverAReply()
    {
        var route = new Route1(Sources);
        var state = route.State;
        var view = RequestView.Of(Replace.Request, 1);
        string gold = Gold(Replace.Request);
        IReadOnlyList<string> words = ["look"];

        var plan = route.Examine(state, Replace.Request, gold, view, words);
        Assert.Null(plan.Plan);
        Assert.Equal([Route1.Rule3], plan.RefusedBy);
        Assert.Null(plan.Hint);
        foreach (string reply in new[] { OtherQuestion, Gold(PlainU.Request) })
        {
            var verdict = route.Examine(state, PlainU.Request, reply, RequestView.Of(PlainU.Request, 1), words);
            Assert.IsType<ReplyPlan>(verdict.Plan);
            Assert.Empty(verdict.RefusedBy);
        }
        // The control: the same plan, nothing unexplained, is accepted.
        Assert.IsType<ActionsPlan>(route.Examine(state, Replace.Request, gold, view, []).Plan);
    }

    [Fact]
    public void ThroughTheRouteARule3PlanIsRefusedWithNoRetryAndAReplyIsAccepted()
    {
        string request = Rule3Request();
        var plans = Script(UpperPlan, UpperPlan);
        var refused = new Route1(Sources, plans, cacheSeed: null).Answer(request);
        Assert.NotEmpty(refused.Unexplained);
        Assert.Equal(Route1.Model, refused.Stage);
        Assert.Contains(Route1.Rule3, refused.RefusedBy);
        Assert.Equal(Route1.Asked, refused.Outcome);
        Assert.False(refused.Retried);
        Assert.Equal(0, plans.Retries);

        var reply = new Route1(Sources, Script(OtherQuestion), cacheSeed: null).Answer(request);
        Assert.Empty(reply.RefusedBy);
        Assert.Equal(Route1.Asked, reply.Outcome);
        Assert.Equal(OtherQuestion, reply.Text);
    }

    [Fact]
    public void OnValidationNoRule3RefusalFallsOnAReply()
    {
        var route = new Route1(Sources);
        int unexplained = 0, replies = 0;
        foreach (var e in Data.Validation)
        {
            var a = route.Answer(e.Request);
            if (a.Unexplained.Count == 0) continue;
            unexplained++;
            if (a.Attempts.Count > 0 && ActionPlan.Parse(Automation.Json.JsonValues.Parse(a.Attempts[0].Text), out _) is ReplyPlan)
            {
                replies++;
                Assert.DoesNotContain(Route1.Rule3, a.RefusedBy);
            }
        }
        // Measured 2026-12-23 on Pass 2's validation split (2,200): Rule 3 reads 23 requests, and the table answers each
        // with a reply (the conflict asks), so none is refused.
        Assert.Equal(23, unexplained);
        Assert.Equal(23, replies);
    }

    /// <summary>A request in no split that the table isn't sure of and whose cue words Rule 3 can't explain.</summary>
    public static string Rule3Request() => "look at the blurb \"seats are fully booked\". blorp the supplied";
}

/// <summary>
/// Every refusal path through the route, with a scripted decoder, and its negative control: who refused, whether a
/// retry ran and on what hint, and what the engine answered. A refused answer becomes the engine's question; nothing
/// edits a plan.
/// </summary>
[Trait("Brick", "W2A_Route1")]
public class RefusalPathTests
{
    [Theory]
    [InlineData(BrokenJson, "json")]
    [InlineData(NoKind, "schema")]
    [InlineData(UpperPlan, "G2")]
    [InlineData(UpperQuestion, "G4")]
    public void ARefusedFirstAttemptIsRetriedOnceAfterItsHintAndAnAcceptedRetryActs(string first, string refusal)
    {
        string gold = Gold(Replace.Request);
        var decoder = Script(first, gold);
        var a = new Route1(Sources, decoder, cacheSeed: null).Answer(Replace.Request);
        Assert.Equal([refusal], a.RefusedBy);
        Assert.True(a.Retried);
        Assert.Equal(1, decoder.Retries);
        Assert.StartsWith(RetryHint.Lead, Assert.Single(decoder.Hints));
        Assert.Equal(Route1.Acted, a.Outcome);
        Assert.Equal(gold, a.Text);
        Assert.Null(a.RetryRefusedBy);
        Assert.Equal(2, a.Attempts.Count);
        Assert.Equal(first, a.Attempts[0].Text);
        Assert.True(a.Attempts[1].IsRetry);
    }

    [Fact]
    public void ARefusedRetryAsksAndNamesWhoRefusedIt()
    {
        var decoder = Script(BrokenJson, UpperPlan);
        var a = new Route1(Sources, decoder, cacheSeed: null).Answer(Replace.Request);
        Assert.Equal(Route1.Asked, a.Outcome);
        Assert.Equal(Route1.AskReply, a.Text);
        Assert.True(a.Retried);
        Assert.Equal(["json"], a.RefusedBy);
        Assert.Equal(["G2"], a.RetryRefusedBy);
        Assert.Null(a.Plan);
    }

    [Fact]
    public void WithNoRetryToBeHadTheRouteAsks()
    {
        var decoder = Script(BrokenJson);
        var a = new Route1(Sources, decoder, cacheSeed: null).Answer(Replace.Request);
        Assert.Equal(Route1.Asked, a.Outcome);
        Assert.False(a.Retried);
        Assert.Null(a.RetryRefusedBy);
        Assert.Equal(1, decoder.Retries);
        Assert.Single(a.Attempts);
    }

    [Fact]
    public void AWorkflowIsRefusedWithNoRetry()
    {
        var decoder = Script(Workflow, Gold(Replace.Request));
        var a = new Route1(Sources, decoder, cacheSeed: null).Answer(Replace.Request);
        Assert.Equal([Route1.Workflow], a.RefusedBy);
        Assert.Equal(Route1.Asked, a.Outcome);
        Assert.Equal(0, decoder.Retries);
    }

    [Fact]
    public void G1AndG3RefuseAndTheirControlsPass()
    {
        var route = new Route1(Sources);
        var state = route.State;
        string gold = Gold(Replace.Request);
        var view = RequestView.Of(Replace.Request, 1);
        var g1 = route.Examine(state, Replace.Request, gold.Replace("{{ inputs.arg0 }}", "mail the contract to finance", StringComparison.Ordinal), view, []);
        Assert.Equal(["G1"], g1.RefusedBy);
        Assert.NotNull(g1.Hint);

        string scale = Gold(Scale.Request);
        var scaleView = RequestView.Of(Scale.Request, 1);
        Assert.Equal(["-"], state.Guards.CuedOperators(Scale.Request));
        var g3 = route.Examine(state, Scale.Request, scale.Replace("total - k", "total + k", StringComparison.Ordinal), scaleView, []);
        Assert.Equal(["G3"], g3.RefusedBy);
        Assert.NotNull(g3.Hint);
        Assert.IsType<ActionsPlan>(route.Examine(state, Scale.Request, scale, scaleView, []).Plan);
    }

    [Fact]
    public void G4RefusesAnUngroundedQuestionAndItsControlIsAccepted()
    {
        var route = new Route1(Sources);
        var g4 = route.Examine(route.State, Replace.Request, UpperQuestion, RequestView.Of(Replace.Request, 1), []);
        Assert.Equal(["G4"], g4.RefusedBy);
        var grounded = route.Examine(route.State, PlainU.Request, UpperQuestion, RequestView.Of(PlainU.Request, 1), []);
        Assert.IsType<ReplyPlan>(grounded.Plan);
    }

    [Fact]
    public void AnOFamilysRefusalDeclinesAndAnyOtherAcceptedReplyAsks()
    {
        var route = new Route1(Sources);
        var o = route.Answer(O.Request);
        Assert.Equal(Route1.Declined, o.Outcome);
        Assert.Equal(Route1.Lookup, o.Stage);
        Assert.True(Sources.IsRefusal(Assert.IsType<ReplyPlan>(ActionPlan.Parse(Automation.Json.JsonValues.Parse(o.Text), out _)).Text));
        var u = route.Answer(PlainU.Request);
        Assert.Equal(Route1.Asked, u.Outcome);
        Assert.Equal(Gold(PlainU.Request), u.Text);
        Assert.Empty(u.RefusedBy);
    }

    [Fact]
    public void WithoutADecoderAnUnsureRequestAsks()
    {
        var a = new Route1(Sources).Answer(Replace.Request);
        Assert.Equal(Route1.Asked, a.Outcome);
        Assert.Equal([Route1.Unsure], a.RefusedBy);
        Assert.Equal(Route1.AskReply, a.Text);
        Assert.Empty(a.Attempts);
    }

    [Fact]
    public void TheTableIsSureFirstAndTheDecoderIsNeverAskedThen()
    {
        var decoder = Script(UpperPlan);
        var a = new Route1(Sources, decoder).Answer(Scale.Request);
        Assert.Equal(Route1.Lookup, a.Stage);
        Assert.Equal(Route1.Acted, a.Outcome);
        Assert.Equal(Gold(Scale.Request), a.Text);
        Assert.Equal(0, decoder.Firsts);
    }
}

/// <summary>Route 1 as the engine's Tier 2 planner: an act gives the accepted plan, anything else the route's reply.</summary>
[Trait("Brick", "W2A_Route1")]
public class PlannerTests
{
    [Fact]
    public void ThePlannerGivesTheAcceptedPlanOrTheRoutesReplyAndKeepsTheLogLine()
    {
        var planner = new Route1Planner(new Route1(Sources, Script(UpperPlan, UpperPlan)), 4);
        var lines = new List<System.Text.Json.Nodes.JsonObject>();
        planner.OnLog = lines.Add;
        Assert.Null(planner.LastLog);
        var acted = planner.Plan(Scale.Request);
        Assert.IsType<ActionsPlan>(acted.Plan);
        Assert.Equal(Gold(Scale.Request), acted.RawText);
        Assert.Equal(Scale.Request, acted.View!.Request);
        Assert.Equal(Route1.Acted, planner.LastLog!["outcome"]!.GetValue<string>());
        var asked = planner.Plan(Blorp);
        Assert.Equal(Route1.AskText, Assert.IsType<ReplyPlan>(asked.Plan).Text);
        Assert.Equal(Route1.AskReply, asked.RawText);
        Assert.Equal("G2", planner.LastLog!["refused_by"]![0]!.GetValue<string>());
        var cap = planner.Plan(OfBytes(201));
        Assert.Equal(HostCapGuard.AskText, Assert.IsType<ReplyPlan>(cap.Plan).Text);
        Assert.Null(cap.View);
        var declined = planner.Plan(O.Request);
        Assert.IsType<ReplyPlan>(declined.Plan);
        Assert.Equal(Route1.Declined, planner.LastLog!["outcome"]!.GetValue<string>());
        Assert.Equal(4, lines.Count);
        Assert.Same(planner.LastLog, lines[^1]);
    }
}
