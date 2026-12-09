using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Automation.Routing;
using Doryn.Automation.Workflows;
using Doryn.Model;
using Xunit;

namespace Doryn.Tests;

/// <summary>A workflow store in a fresh temporary directory, deleted on dispose.</summary>
public sealed class TempStore : IDisposable
{
    public TempStore()
    {
        Root = Path.Combine(Path.GetTempPath(), "doryn-store-" + Guid.NewGuid().ToString("N"));
        Store = new WorkflowStore(Root);
        Gate = new PromotionGate(Flows.Validator, Flows.DryRunner, Store, Clock);
    }

    public string Root { get; }
    public WorkflowStore Store { get; }
    public FixedClock Clock { get; } = new(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
    public PromotionGate Gate { get; }

    public void AddDraft(string id, string? text = null) =>
        Store.WriteDocument(WorkflowStage.Draft, id, Encoding.UTF8.GetBytes(text ?? Flows.ExampleText(id)));

    public void Promote(string id, string? approver = null)
    {
        AddDraft(id);
        var verified = Gate.Verify(id);
        Assert.True(verified.Ok, string.Join("\n", verified.Findings));
        var active = Gate.Activate(id, approver);
        Assert.True(active.Ok, string.Join("\n", active.Findings));
    }

    public void Dispose()
    {
        if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
    }
}

/// <summary>draft → verified → active, Tier 1 routing, and the orchestrator across tiers.</summary>
[Trait(Bricks.Trait, Bricks.Automation)]
public class PromotionRoutingTests
{
    // ---- promotion -----------------------------------------------------------------------------------------------------

    [Fact]
    public void VerifyCopiesTheExactBytesWithARecord()
    {
        using var t = new TempStore();
        t.AddDraft("count-words");
        var report = t.Gate.Verify("count-words");
        Assert.True(report.Ok, string.Join("\n", report.Findings));
        var bytes = t.Store.ReadDocument(WorkflowStage.Verified, "count-words")!;
        Assert.Equal(File.ReadAllBytes(Flows.ExamplePath("count-words")), bytes);
        var record = JsonNode.Parse(t.Store.ReadRecord(WorkflowStage.Verified, "count-words")!)!;
        Assert.Equal(PromotionGate.Sha256Hex(bytes), record["sha256"]!.GetValue<string>());
        Assert.Equal("2026-12-01T09:00:00Z", record["verified_at"]!.GetValue<string>());
        Assert.Equal("""["schema","graph","scopes","dry_run"]""", JsonValues.ToCompact(record["checks"]));
        Assert.Equal(3, record["tests"]!.AsArray().Count);
    }

    [Fact]
    public void AFailingDraftMovesNowhereAndEveryProblemIsNamed()
    {
        using var t = new TempStore();
        var doc = Flows.Example("shout");
        doc["tests"]![0]!["expect"] = JsonNode.Parse("""{"output":"wrong"}""");
        doc["permissions"] = JsonNode.Parse("""{"scopes":["file.read"],"file_roots":["x"]}""");
        t.AddDraft("shout", doc.ToJsonString());
        var report = t.Gate.Verify("shout");
        Assert.False(report.Ok);
        Assert.Contains(report.Findings, f => f.Stage == CheckStage.Scopes);
        Assert.False(t.Store.Exists(WorkflowStage.Verified, "shout"));
        // With the static stages fixed, the dry run is what fails.
        doc["permissions"] = JsonNode.Parse("""{"scopes":[]}""");
        t.AddDraft("shout", doc.ToJsonString());
        report = t.Gate.Verify("shout");
        Assert.Contains(report.Findings, f => f.Stage == CheckStage.DryRun && f.Message.Contains("test 'shouts'"));
        Assert.False(t.Store.Exists(WorkflowStage.Verified, "shout"));
    }

    [Fact]
    public void DocumentIdMustMatchItsFileName()
    {
        using var t = new TempStore();
        t.AddDraft("other-name", Flows.ExampleText("shout"));
        Assert.Contains(t.Gate.Verify("other-name").Findings, f => f.Message.Contains("doesn't match its file name"));
    }

    [Theory]
    [InlineData("../etc")]
    [InlineData("A-upper")]
    [InlineData("x")]
    [InlineData("a/b")]
    public void IdsThatCouldNameOtherPathsAreRefused(string id)
    {
        using var t = new TempStore();
        Assert.False(t.Gate.Verify(id).Ok);
        Assert.False(t.Gate.Activate(id, null).Ok);
        Assert.Throws<ArgumentException>(() => t.Store.DocumentPath(WorkflowStage.Draft, id));
    }

    [Fact]
    public void AnEditAfterVerificationBlocksActivation()
    {
        using var t = new TempStore();
        t.AddDraft("shout");
        Assert.True(t.Gate.Verify("shout").Ok);
        string path = t.Store.DocumentPath(WorkflowStage.Verified, "shout");
        File.WriteAllText(path, File.ReadAllText(path).Replace("HELLO THERE!", "HELLO THERE!!"));
        var report = t.Gate.Activate("shout", null);
        Assert.False(report.Ok);
        Assert.Contains("SHA-256 mismatch", report.Findings.Single().Message);
        Assert.False(t.Store.Exists(WorkflowStage.Active, "shout"));
        Assert.Contains("has not been verified", t.Gate.Activate("count-words", null).Findings.Single().Message);
    }

    [Fact]
    public void DorynAuthoredWorkflowsWithNetworkOrWritesNeedANamedApproval()
    {
        using var t = new TempStore();
        var doc = Flows.Example("service-status");
        doc["provenance"] = JsonNode.Parse("""{"author":"doryn"}""");
        t.AddDraft("service-status", doc.ToJsonString());
        Assert.True(t.Gate.Verify("service-status").Ok);
        var refused = t.Gate.Activate("service-status", null);
        Assert.False(refused.Ok);
        Assert.Contains("needs a named human approval", refused.Findings.Single().Message);
        Assert.Equal(CheckStage.Policy, refused.Findings.Single().Stage);
        Assert.False(t.Gate.Activate("service-status", "  ").Ok);
        var approved = t.Gate.Activate("service-status", "Ada Lovelace");
        Assert.True(approved.Ok, string.Join("\n", approved.Findings));
        var record = JsonNode.Parse(t.Store.ReadRecord(WorkflowStage.Active, "service-status")!)!;
        Assert.Equal("Ada Lovelace", record["approved_by"]!.GetValue<string>());
        Assert.Equal("""["http.read"]""", JsonValues.ToCompact(record["scopes"]));
        // A pure doryn-authored workflow needs no approval; neither does a human-authored one with network access.
        Assert.False(PromotionGate.NeedsApproval(Flows.Valid(Flows.Example("service-status"))));
        var pure = Flows.Example("shout");
        pure["provenance"] = JsonNode.Parse("""{"author":"doryn"}""");
        Assert.False(PromotionGate.NeedsApproval(Flows.Valid(pure)));
        var unknown = Flows.Example("daily-digest");
        unknown.Remove("provenance");
        Assert.True(PromotionGate.NeedsApproval(Flows.Valid(unknown)));
    }

    [Fact]
    public void LoadActiveRefusesTamperedOrUnrecordedWorkflows()
    {
        using var t = new TempStore();
        foreach (var id in new[] { "count-words", "shout", "invoice-total" }) t.Promote(id);
        Assert.Equal(["count-words", "invoice-total", "shout"], t.Gate.LoadActive().Loaded.Select(w => w.Id));
        string shout = t.Store.DocumentPath(WorkflowStage.Active, "shout");
        File.WriteAllText(shout, File.ReadAllText(shout).Replace("text.upper", "text.lower"));
        File.Delete(t.Store.RecordPath(WorkflowStage.Active, "invoice-total"));
        var set = t.Gate.LoadActive();
        Assert.Equal(["count-words"], set.Loaded.Select(w => w.Id));
        Assert.Contains(set.Refused, r => r.Id == "shout" && r.Reason.Contains("SHA-256 mismatch"));
        Assert.Contains(set.Refused, r => r.Id == "invoice-total" && r.Reason.Contains("missing"));
    }

    // ---- Tier 1 routing ------------------------------------------------------------------------------------------------

    private static DeterministicRouter RouterWith(params string[] ids) =>
        new(Flows.Registry, ids.Select(id => Flows.Valid(Flows.Example(id))));

    [Theory]
    [InlineData("count words in notes/a.txt", "count-words", """{"path":"notes/a.txt"}""")]
    [InlineData("  count words in notes/a.txt  ", "count-words", """{"path":"notes/a.txt"}""")]
    [InlineData("SHOUT hi there", "shout", """{"text":"hi there"}""")]
    [InlineData("invoice 3 at 19.99", "invoice-total", """{"qty":3,"price":19.99}""")]
    [InlineData("next run of */5 * * * *", "next-run", """{"cron":"*/5 * * * *"}""")]
    public void PhraseTriggersRouteWithTypedInputs(string request, string id, string inputs)
    {
        var decision = RouterWith(Flows.Examples).Route(request);
        Assert.Equal(RouteKind.Workflow, decision.Kind);
        Assert.Equal(id, decision.Target);
        Assert.True(JsonValues.DeepEquals(JsonNode.Parse(inputs), decision.Arguments), JsonValues.ToCompact(decision.Arguments));
    }

    [Theory]
    [InlineData("please count words in notes/a.txt")]
    [InlineData("count words in notes/a.txt please")]
    [InlineData("count words in")]
    [InlineData("invoice 3 at")]
    public void PhraseTriggersMustMatchTheWholeRequest(string request) =>
        Assert.Equal(RouteKind.None, RouterWith(Flows.Examples).Route(request).Kind);

    [Theory]
    [InlineData("what is 2 + 2?", "2 + 2")]
    [InlineData("What's (1.5 + 2) * 4", "(1.5 + 2) * 4")]
    [InlineData("calculate max(3, 7) ^ 2", "max(3, 7) ^ 2")]
    [InlineData("12 * 12 =", "12 * 12")]
    [InlineData("what is 42", "42")]
    [InlineData("/math 1/3", "1/3")]
    public void ArithmeticRoutesToExactMath(string request, string expr)
    {
        var d = RouterWith().Route(request);
        Assert.Equal(RouteKind.Action, d.Kind);
        Assert.Equal("math.eval", d.Target);
        Assert.Equal(expr, d.Arguments["expr"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("42")]
    [InlineData("what is the meaning of life")]
    [InlineData("what is x + 1")]
    [InlineData("1 +")]
    [InlineData("")]
    public void NonArithmeticFallsThrough(string request) => Assert.Equal(RouteKind.None, RouterWith().Route(request).Kind);

    [Fact]
    public void CommandsAndRawJsonCallsAreStrict()
    {
        var r = RouterWith("shout");
        Assert.Equal(RouteKind.Help, r.Route("/help").Kind);
        Assert.Equal(("text.upper", RouteKind.Action), (r.Route("""{"action":"text.upper","params":{"text":"a"}}""").Target, r.Route("""{"action":"text.upper","params":{"text":"a"}}""").Kind));
        Assert.Equal(RouteKind.Workflow, r.Route("""{"workflow":"shout","inputs":{"text":"a"}}""").Kind);
        Assert.Equal(RouteKind.Workflow, r.Route("""/run shout {"text":"a"}""").Kind);
        Assert.Equal(RouteKind.Action, r.Route("""/action text.trim {"text":" a "}""").Kind);
        Assert.Contains("only scope-free actions", r.Route("""/action file.read {"path":"x"}""").Problem);
        Assert.Contains("only scope-free actions", r.Route("""{"action":"http.get","params":{"url":"https://x.example.com"}}""").Problem);
        Assert.Contains("no active workflow 'count-words'", r.Route("/run count-words").Problem);
        Assert.Contains("no registered action", r.Route("/action shell.exec {}").Problem);
        Assert.Contains("unknown command", r.Route("/rm -rf").Problem);
        Assert.Contains("not JSON", r.Route("{nope").Problem);
        Assert.Contains("a JSON request is", r.Route("""{"action":"text.upper"}""").Problem);
        Assert.Equal(RouteKind.Invalid, r.Route("""/run shout [1]""").Kind);
    }

    [Fact]
    public void RoutingIsDeterministicAndFirstMatchByIdWins()
    {
        var a = Flows.Example("shout");
        a["id"] = "aa-shout";
        var b = Flows.Example("shout");
        b["id"] = "bb-shout";
        var router = new DeterministicRouter(Flows.Registry, [Flows.Valid(b), Flows.Valid(a)]);
        Assert.Equal("aa-shout", router.Route("shout x").Target);
        var again = new DeterministicRouter(Flows.Registry, [Flows.Valid(a), Flows.Valid(b)]);
        Assert.Equal("aa-shout", again.Route("shout x").Target);
    }

    [Fact]
    public void TierOneRoutesInUnderAMillisecondAtP99()
    {
        var router = RouterWith(Flows.Examples);
        string[] requests =
        [
            "count words in notes/a.txt", "what is (12.5 + 3) * 4?", "invoice 3 at 19.99", "shout hello there",
            "next run of 0 9 * * 1-5", """{"action":"text.upper","params":{"text":"a"}}""", "/math 2^10",
            "something no rule matches, which falls through every phrase pattern to Tier 2",
        ];
        for (int i = 0; i < 400; i++) router.Route(requests[i % requests.Length]);
        var samples = new double[4000];
        for (int i = 0; i < samples.Length; i++)
        {
            long start = Stopwatch.GetTimestamp();
            router.Route(requests[i % requests.Length]);
            samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        Array.Sort(samples);
        double p99 = samples[(int)(samples.Length * 0.99)];
        Assert.True(p99 < 1.0, $"p99 {p99:F3} ms (p50 {samples[samples.Length / 2]:F4} ms)");
    }

    // ---- orchestrator --------------------------------------------------------------------------------------------------

    private static Orchestrator Orchestrate(TempStore t, IPlanner? planner, ActionEnvironment? live = null)
    {
        var active = t.Gate.LoadActive();
        Assert.Empty(active.Refused);
        return new Orchestrator(new DeterministicRouter(Flows.Registry, active.Loaded), Flows.Validator, Flows.Executor,
                                live ?? ActionEnvironment.DryRun(now: t.Clock.Now), planner, t.Store);
    }

    [Fact]
    public void TierOneRunsActiveWorkflowsAndExactMath()
    {
        using var t = new TempStore();
        t.Promote("count-words");
        var live = ActionEnvironment.DryRun(new Dictionary<string, string> { ["notes/todo.txt"] = "one two three" });
        var o = Orchestrate(t, null, live);
        var words = o.Handle("count words in notes/todo.txt");
        Assert.True(words.Ok, words.Error);
        Assert.Equal((1, "phrase:count-words"), (words.Tier, words.Route));
        Assert.Equal("""{"file":"notes/todo.txt","words":3}""", JsonValues.ToCompact(words.Output));
        var math = o.Handle("what is 0.1 + 0.2?");
        Assert.Equal("""{"value":0.3}""", JsonValues.ToCompact(math.Output));
        var escape = o.Handle("count words in secrets/key.txt");
        Assert.False(escape.Ok);
        Assert.Contains("outside the declared file roots", escape.Error);
        var none = o.Handle("tell me a story");
        Assert.False(none.Ok);
        Assert.Contains("no Tier 2 planner", none.Error);
    }

    [Fact]
    public void TierTwoActionsRunAdHocAndCrystallizeIntoADraftThatPromotesToTierOne()
    {
        using var t = new TempStore();
        const string request = "tidy up  Hello World ";
        var planner = new ScriptedPlanner(new Dictionary<string, string>
        {
            [request.Trim()] = """
                {"kind":"actions","steps":[
                  {"id":"trim","action":"text.trim","params":{"text":"  Hello World "}},
                  {"id":"low","action":"text.lower","params":{"text":"{{ nodes.trim.output }}"}}]}
                """,
        });
        var first = Orchestrate(t, planner).Handle(request);
        Assert.True(first.Ok, first.Error);
        Assert.Equal((2, "plan:actions"), (first.Tier, first.Route));
        Assert.Equal("hello world", first.Output!.GetValue<string>());
        Assert.NotNull(first.DraftId);
        Assert.Equal(Crystallizer.IdFor(request.Trim()), first.DraftId);

        // The draft is a normal workflow: it must pass promotion before it ever runs, and then it is a Tier 1 route.
        var verified = t.Gate.Verify(first.DraftId!);
        Assert.True(verified.Ok, string.Join("\n", verified.Findings));
        Assert.True(t.Gate.Activate(first.DraftId!, null).Ok);
        var second = Orchestrate(t, planner).Handle(request);
        Assert.Equal((1, "phrase:" + first.DraftId), (second.Tier, second.Route));
        Assert.Equal("hello world", second.Output!.GetValue<string>());
    }

    [Fact]
    public void TierTwoChainsAreLimitedToScopeFreeActions()
    {
        using var t = new TempStore();
        var planner = new ScriptedPlanner(new Dictionary<string, string>
        {
            ["leak"] = """{"kind":"actions","steps":[{"action":"file.read","params":{"path":"notes/a.txt"}}]}""",
            ["chat"] = """{"kind":"reply","text":"hello"}""",
        });
        var o = Orchestrate(t, planner);
        var leak = o.Handle("leak");
        Assert.False(leak.Ok);
        Assert.Contains("needs file.read", leak.Error);
        Assert.Null(leak.DraftId);
        Assert.Empty(t.Store.List(WorkflowStage.Draft));
        Assert.Equal("hello", o.Handle("chat").Output!.GetValue<string>());
    }

    [Fact]
    public void TierTwoWorkflowProposalsAreWrittenAsDraftsAndNeverRun()
    {
        using var t = new TempStore();
        var proposal = Flows.Example("daily-digest");
        var planner = new ScriptedPlanner(new Dictionary<string, string>
        {
            ["make a digest"] = new JsonObject { ["kind"] = "workflow", ["workflow"] = proposal }.ToJsonString(),
        });
        var live = ActionEnvironment.DryRun(new Dictionary<string, string> { ["notes/todo.txt"] = "x" });
        var reply = Orchestrate(t, planner, live).Handle("make a digest");
        Assert.True(reply.Ok, reply.Error);
        Assert.Equal("daily-digest", reply.DraftId);
        Assert.True(t.Store.Exists(WorkflowStage.Draft, "daily-digest"));
        Assert.False(((FixtureFileStore)live.Files).Files.ContainsKey("notes/digest.txt"));
        Assert.Contains("already exists", Orchestrate(t, planner, live).Handle("make a digest").Error);
    }

    [Fact]
    public void LatentPlannerAlwaysYieldsWellFormedJsonEvenUntrained()
    {
        var model = new RecurrentModel(ModelWeights.Synthetic(ModelConfig.Tiny, seed: 7));
        var result = new LatentPlanner(new Generator(model), maxNewTokens: 96, maxThoughtSteps: 4).Plan("what's on my calendar?");
        Assert.NotNull(result.Generation!.Json);
        // Untrained weights produce valid JSON but (almost surely) not a valid plan; either way nothing crashes.
        if (result.Plan is null) Assert.NotNull(result.Problem);
        using var t = new TempStore();
        var reply = Orchestrate(t, new LatentPlanner(new Generator(model), 96, 4)).Handle("what's on my calendar?");
        Assert.Equal(2, reply.Tier);
        Assert.NotNull(reply.PlanText);
    }
}
