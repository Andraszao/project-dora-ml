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

    /// <summary>Verifies (as DORYN's own) a copy of an example with <paramref name="edit"/> applied, then tries to activate it.</summary>
    private static PromotionReport ActivateAsDoryn(TempStore t, string id, string? approver, Action<JsonObject>? edit = null)
    {
        var doc = Flows.Example(id);
        doc["provenance"] = JsonNode.Parse("""{"author":"doryn"}""");
        edit?.Invoke(doc);
        t.AddDraft(id, doc.ToJsonString());
        var verified = t.Gate.Verify(id);
        Assert.True(verified.Ok, string.Join("\n", verified.Findings));
        return t.Gate.Activate(id, approver);
    }

    private static readonly string StatusContract =
        """{"type":"object","required":["service","http","indicator"],"properties":{"http":{"type":"integer"}}}""";

    [Fact]
    public void MachineAuthoredWorkflowsNeedAContractANegativeTestAndANamedApproval()
    {
        using var t = new TempStore();
        // service-status has an authored negative test but no output contract and, here, no approval.
        var refused = ActivateAsDoryn(t, "service-status", null);
        Assert.False(refused.Ok);
        Assert.All(refused.Findings, f => Assert.Equal(CheckStage.Policy, f.Stage));
        Assert.Contains(refused.Findings, f => f.Message.Contains("no output_schema"));
        Assert.Contains(refused.Findings, f => f.Message.Contains("with http.read needs a named human approval"));
        Assert.DoesNotContain(refused.Findings, f => f.Message.Contains("negative test"));
        Assert.False(t.Store.Exists(WorkflowStage.Active, "service-status"));
        // An approval alone isn't enough: the contract is still missing.
        Assert.Contains("no output_schema", ActivateAsDoryn(t, "service-status", "Ada Lovelace").Findings.Single().Message);
        // With a contract, the approval is the last thing missing; a blank name is not an approval.
        void Contract(JsonObject d) => d["output_schema"] = JsonNode.Parse(StatusContract);
        Assert.Contains("needs a named human approval", ActivateAsDoryn(t, "service-status", null, Contract).Findings.Single().Message);
        Assert.False(t.Gate.Activate("service-status", "  ").Ok);
        var approved = t.Gate.Activate("service-status", "Ada Lovelace");
        Assert.True(approved.Ok, string.Join("\n", approved.Findings));
        var record = JsonNode.Parse(t.Store.ReadRecord(WorkflowStage.Active, "service-status")!)!;
        Assert.Equal("Ada Lovelace", record["approved_by"]!.GetValue<string>());
        Assert.Equal("""["http.read"]""", JsonValues.ToCompact(record["scopes"]));
        Assert.Equal(["service-status"], t.Gate.LoadActive().Loaded.Select(w => w.Id));
        // A negative test recorded from a run doesn't count as an authored one.
        var observed = ActivateAsDoryn(t, "service-status", "Ada Lovelace", d =>
        {
            Contract(d);
            d["tests"]![1]!["origin"] = "observed";
        });
        Assert.Contains("no authored negative test", observed.Findings.Single().Message);
        // Every author but "human" needs approval, pure workflows and unknown authors included.
        Assert.False(PromotionGate.NeedsApproval(Flows.Valid(Flows.Example("service-status"))));
        var pure = Flows.Example("shout");
        pure["provenance"] = JsonNode.Parse("""{"author":"doryn"}""");
        Assert.True(PromotionGate.NeedsApproval(Flows.Valid(pure)));
        var unknown = Flows.Example("daily-digest");
        unknown.Remove("provenance");
        Assert.True(PromotionGate.NeedsApproval(Flows.Valid(unknown)));
        Assert.Empty(PromotionGate.MachinePolicyProblems(Flows.Valid(Flows.Example("shout")), null));
    }

    [Fact]
    public void LoadActiveReappliesTheMachinePolicyToRecords()
    {
        using var t = new TempStore();
        Assert.True(ActivateAsDoryn(t, "service-status", "Ada Lovelace", d => d["output_schema"] = JsonNode.Parse(StatusContract)).Ok);
        // A record rewritten to drop the approval (sha256 still right) no longer loads.
        string path = t.Store.RecordPath(WorkflowStage.Active, "service-status");
        var record = JsonNode.Parse(File.ReadAllText(path))!;
        record["approved_by"] = null;
        File.WriteAllText(path, record.ToJsonString());
        var set = t.Gate.LoadActive();
        Assert.Empty(set.Loaded);
        Assert.Contains("needs a named human approval", Assert.Single(set.Refused).Reason);
        // A blank name is no more an approval in a record than on the command line.
        record["approved_by"] = "   ";
        File.WriteAllText(path, record.ToJsonString());
        Assert.Contains("needs a named human approval", Assert.Single(t.Gate.LoadActive().Refused).Reason);
    }

    // ---- B-2: phrase triggers may not overlap -----------------------------------------------------------------------

    /// <summary>shout's document under another id, with another example: its pattern accepts every "shout …".</summary>
    private static string Yell(string id = "yell", string example = "shout louder") =>
        Flows.ExampleText("shout").Replace("\"id\": \"shout\"", $"\"id\": \"{id}\"")
                                  .Replace("\"examples\": [ \"shout hello there\", \"SHOUT hi\" ]", $"\"examples\": [ \"{example}\" ]");

    [Fact]
    public void ActivationRefusesAPhraseTriggerThatOverlapsAnActiveOne()
    {
        using var t = new TempStore();
        t.Promote("shout");
        t.AddDraft("yell", Yell());
        Assert.True(t.Gate.Verify("yell").Ok);
        var refused = t.Gate.Activate("yell", null);
        Assert.False(refused.Ok);
        Assert.All(refused.Findings, f => Assert.Equal(CheckStage.Policy, f.Stage));
        // Both directions: shout's examples reach yell's pattern, and yell's example reaches shout's.
        Assert.Contains(refused.Findings, f => f.Message.Contains("example \"shout louder\" of 'yell' is also accepted by the phrase trigger of 'shout'"));
        Assert.Contains(refused.Findings, f => f.Message.Contains("example \"shout hello there\" of 'shout' is also accepted by the phrase trigger of 'yell'"));
        Assert.False(t.Store.Exists(WorkflowStage.Active, "yell"));
        Assert.Equal(["shout"], t.Gate.LoadActive().Loaded.Select(w => w.Id));
        // Re-activating a workflow is not an overlap with its own earlier version.
        Assert.True(t.Gate.Activate("shout", null).Ok);
    }

    [Fact]
    public void LoadActiveRefusesBothMembersOfAnOverlap()
    {
        using var t = new TempStore();
        foreach (var id in new[] { "count-words", "shout" }) t.Promote(id);
        // Copied in by hand, with a correct record: the gate never saw it next to shout.
        var bytes = Encoding.UTF8.GetBytes(Yell("aa-yell"));
        t.Store.WriteDocument(WorkflowStage.Active, "aa-yell", bytes);
        t.Store.WriteRecord(WorkflowStage.Active, "aa-yell", new JsonObject { ["id"] = "aa-yell", ["sha256"] = PromotionGate.Sha256Hex(bytes) });
        var set = t.Gate.LoadActive();
        Assert.Equal(["count-words"], set.Loaded.Select(w => w.Id));
        Assert.Equal(["aa-yell", "shout"], set.Refused.Select(r => r.Id));
        Assert.All(set.Refused, r => Assert.Contains("overlapping phrase trigger", r.Reason));
        // Without the refusal, aa-yell would win "shout hello there" on id order alone.
        Assert.Contains("of the two, Tier 1 tries 'aa-yell' first", set.Refused[1].Reason);
    }

    [Fact]
    public void EveryExampleOfTheExampleWorkflowsRoutesToItsOwnWorkflow()
    {
        var all = Flows.Examples.Select(id => Flows.Valid(Flows.Example(id))).ToList();
        Assert.Empty(TriggerOverlap.Find(all));
        var router = new DeterministicRouter(Flows.Registry, all);
        int examples = 0;
        foreach (var wf in all)
            foreach (var example in (wf.Trigger as PhraseTrigger)?.Examples ?? [])
            {
                var d = router.Route(example);
                Assert.True((RouteKind.Workflow, wf.Id) == (d.Kind, d.Target), $"\"{example}\" routed to {d.Kind} {d.Target}");
                examples++;
            }
        Assert.Equal(9, examples);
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
        var repeated = r.Route("""{"action":"text.upper","params":{"text":"a","text":"b"}}""");
        Assert.Equal(RouteKind.Invalid, repeated.Kind);
        Assert.Contains("duplicate key \"text\" in the object at $.params", repeated.Problem);
        Assert.Contains("a JSON request is", r.Route("""{"action":"text.upper"}""").Problem);
        Assert.Equal(RouteKind.Invalid, r.Route("""/run shout [1]""").Kind);
    }

    /// <summary>The router itself still breaks ties by id; LoadActive and Activate keep such sets from ever reaching it.</summary>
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
    public void TierOneRoutesWithinTheSpeedBudgetAtP99()
    {
        // B-7: the contract is 1 ms at p99; the gate allows the machine's measured pace (and DORYN_SLOW_MACHINE) on top.
        var budget = SpeedBudget.Measure();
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
        Assert.True(p99 < budget.BudgetMs,
                    $"p99 {p99:F3} ms (p50 {samples[samples.Length / 2]:F4} ms) over the budget {budget.BudgetMs:F2} ms "
                    + $"(reference {budget.ReferenceMs:F3} ms, pace {budget.Pace:F2}, {SpeedBudget.SlowMachineVariable} {budget.SlowFactor})");
    }

    [Fact]
    public void TheSpeedBudgetIsTheContractScaledByPaceNeverTighter()
    {
        Assert.Equal(1.0, SpeedBudget.ContractMs);
        Assert.Equal(1.0, SpeedBudget.Pace(SpeedBudget.ReferenceNominalMs / 3));     // a faster machine is held to the contract
        Assert.Equal(1.0, SpeedBudget.Pace(SpeedBudget.ReferenceNominalMs));
        Assert.Equal(2.5, SpeedBudget.Pace(SpeedBudget.ReferenceNominalMs * 2.5), 9);
        Assert.Equal(SpeedBudget.MaxPace, SpeedBudget.Pace(SpeedBudget.ReferenceNominalMs * 1e6));
        Assert.Equal(1.0, SpeedBudget.SlowFactor(null));
        Assert.Equal(1.0, SpeedBudget.SlowFactor(" "));
        Assert.Equal(3.0, SpeedBudget.SlowFactor("3"));
        Assert.Equal(1.5, SpeedBudget.SlowFactor("1.5"));
        foreach (var bad in new[] { "0.5", "0", "-2", "101", "fast", "NaN", "Infinity", "2,5" })
            Assert.Contains("DORYN_SLOW_MACHINE must be a number from 1 to 100", Assert.Throws<ArgumentException>(() => SpeedBudget.SlowFactor(bad)).Message);
        Assert.Equal(6.0, SpeedBudget.BudgetMs(2, 3), 9);
        Assert.Equal(SpeedBudget.ContractMs, SpeedBudget.BudgetMs(1, 1));
        var (reference, pace, _, budget) = SpeedBudget.Measure();
        Assert.True(reference > 0 && pace >= 1 && budget >= SpeedBudget.ContractMs);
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
    public void APlanThatRepeatsAKeyIsRefusedBeforeAnythingRuns()
    {
        var planner = new ScriptedPlanner(new Dictionary<string, string> { ["shout it"] = """{"kind":"actions","kind":"reply","steps":[]}""" });
        var result = planner.Plan("shout it");
        Assert.Null(result.Plan);
        Assert.Contains("not JSON: duplicate key \"kind\"", result.Problem);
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

        // The draft's trigger is the request, its one example; its one test was recorded from the run it checks.
        string id = first.DraftId!;
        var draft = (JsonObject)JsonNode.Parse(t.Store.ReadDocument(WorkflowStage.Draft, id)!)!;
        Assert.Equal(request.Trim(), draft["trigger"]!["examples"]![0]!.GetValue<string>());
        Assert.Equal("observed", draft["tests"]![0]!["origin"]!.GetValue<string>());
        Assert.Equal("doryn", draft["provenance"]!["author"]!.GetValue<string>());

        // B-3: a recorded test alone doesn't verify anything.
        var unverified = t.Gate.Verify(id);
        Assert.False(unverified.Ok);
        Assert.Contains("proves reproducibility, not correctness", unverified.Findings.Single().Message);
        Assert.False(t.Store.Exists(WorkflowStage.Verified, id));

        // A crystallized chain is constant (literal parameters, no inputs), so it can't fail; a negative case needs a
        // human to turn a literal into an input. With an authored negative test it verifies, but it can't be activated
        // without an output contract ...
        draft["inputs"] = JsonNode.Parse("""{"text":{"type":"string","default":"  Hello World "}}""");
        draft["nodes"]![0]!["params"]!["text"] = "{{ inputs.text }}";
        ((JsonArray)draft["tests"]!).Add(JsonNode.Parse(
            """{"name":"text must be a string","inputs":{"text":5},"expect":{"error":"input 'text' must be string, got number"}}"""));
        t.AddDraft(id, draft.ToJsonString());
        Assert.True(t.Gate.Verify(id).Ok);
        Assert.Contains("no output_schema", t.Gate.Activate(id, "Ada Lovelace").Findings.Single().Message);
        // ... that every run, the recorded one included, must meet ...
        draft["output_schema"] = JsonNode.Parse("""{"type":"string","pattern":"^[A-Z ]+$"}""");
        t.AddDraft(id, draft.ToJsonString());
        Assert.Contains(t.Gate.Verify(id).Findings, f => f.Message.Contains("test 'recorded run': run failed: output contract"));
        draft["output_schema"] = JsonNode.Parse("""{"type":"string","maxLength":200,"pattern":"^[^A-Z]*$"}""");
        t.AddDraft(id, draft.ToJsonString());
        Assert.True(t.Gate.Verify(id).Ok);
        // ... nor without a named approval. Then, and only then, it is a Tier 1 route.
        Assert.Contains("needs a named human approval", t.Gate.Activate(id, null).Findings.Single().Message);
        Assert.True(t.Gate.Activate(id, "Ada Lovelace").Ok);
        var second = Orchestrate(t, planner).Handle(request);
        Assert.Equal((1, "phrase:" + id), (second.Tier, second.Route));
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
        var claimsHuman = proposal.ToJsonString();
        proposal["provenance"] = JsonNode.Parse("""{"author":"doryn"}""");
        var planner = new ScriptedPlanner(new Dictionary<string, string>
        {
            ["make a digest"] = new JsonObject { ["kind"] = "workflow", ["workflow"] = proposal }.ToJsonString(),
            ["impersonate"] = $$"""{"kind":"workflow","workflow":{{claimsHuman}}}""",
        });
        // A proposal can't claim the human author that the activation policy trusts.
        var impostor = Orchestrate(t, planner).Handle("impersonate");
        Assert.False(impostor.Ok);
        Assert.Contains("can't claim provenance.author \"human\"", impostor.Error);
        Assert.False(t.Store.Exists(WorkflowStage.Draft, "daily-digest"));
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
