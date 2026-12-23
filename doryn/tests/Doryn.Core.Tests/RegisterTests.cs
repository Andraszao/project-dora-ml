using System.Text.Json.Nodes;
using Doryn.Automation;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Automation.Routing;
using Doryn.Automation.Workflows;
using Xunit;

namespace Doryn.Tests;

/// <summary>
/// Argument registers (PATHWAY_NEXT §2.6, §7 item 5): the extractor's four rules and its cap, the request view, binding,
/// the ad-hoc chain's inputs and their checks, and a view-1 plan from Tier 2 to a Tier 3 draft with typed inputs.
/// </summary>
[Trait(Bricks.Trait, Bricks.Automation)]
public class RegisterTests
{
    private static string Spans(string request) =>
        string.Join(" | ", RegisterExtractor.Extract(request).Select(r => $"{r.Type.ToString().ToLowerInvariant()} {r.Text}"));

    [Theory]
    [InlineData("divide by 23 (needed for a report)", "number 23")]
    [InlineData("work out (9 - 23) * 7 for me", "")]                                  // an arithmetic run stays text
    [InlineData("then 7 + 2", "")]
    [InlineData("then 7, 8 and 9", "number 7 | number 8 | number 9")]
    [InlineData("add 4.", "number 4")]
    [InlineData("add 4.5.", "number 4.5")]
    [InlineData("add 4.5.6", "")]
    [InlineData("007 1.50 -0 -0.0 0 0.5, -0.5 10", "number 0 | number 0.5 | number -0.5 | number 10")]
    [InlineData("0.5 -0.5", "number -0.5")]                                           // "0.5 -" reads as a subtraction
    [InlineData("x5 5x $5 a,5 99999999999999999999999999999999", "number 5")]          // standing alone, a decimal's range
    [InlineData("trim \"  padded  \" now", "string \"  padded  \"")]
    [InlineData("say \"hi and 5", "")]                                                // an unclosed quote ends extraction
    [InlineData("say “hi” and 'yo'", "")]                                    // curly and single quotes aren't registers
    [InlineData("merge {\"a\":[1,{\"b\":\"}\"}]} with [1, 2]", "object {\"a\":[1,{\"b\":\"}\"}]} | array [1, 2]")]
    [InlineData("a {\"a\":1,\"a\":2} b", "string \"a\" | string \"a\"")]               // refused JSON is text
    [InlineData("an [unclosed list", "")]
    [InlineData("get config.server.port, then a.b. and _x.y1", "path config.server.port | path a.b | path _x.y1")]
    [InlineData("not 1a.b a..b a. .a x.y.z(1)", "")]
    public void TheFourRulesTakeTheirSpansLeftToRight(string request, string spans) => Assert.Equal(spans, Spans(request));

    [Fact]
    public void ValuesAreTypedAndExact()
    {
        var r = RegisterExtractor.Extract("pad \"  x \" and {\"k\":[1.5]} with -2.25 at a.b");
        Assert.Equal([RegisterType.String, RegisterType.Object, RegisterType.Number, RegisterType.Path], r.Select(x => x.Type));
        Assert.Equal("  x ", r[0].Value.GetValue<string>());
        Assert.Equal("{\"k\":[1.5]}", JsonValues.ToCompact(r[1].Value));
        Assert.Equal("{\"k\":[1.5]}", r[1].Text);
        Assert.Equal(-2.25m, r[2].Value.GetValue<decimal>());
        Assert.Equal("a.b", r[3].Value.GetValue<string>());
        Assert.Equal(["arg0", "arg1", "arg2", "arg3"], r.Select(x => x.Input));
        Assert.Equal(["string", "object", "number", "string"], r.Select(x => x.SchemaType));
        Assert.Equal((4, 6), (r[0].Start, r[0].Length));
    }

    [Fact]
    public void TheViewNumbersSpansAndDoublesEveryOtherDollar()
    {
        var v = RequestView.Of("pay $5 to \"bob\" or \"$0\" from a.b", 1);
        Assert.Equal("pay $$5 to $0 or $1 from $2", v.Text);
        Assert.Equal("$0", v.Registers[1].Value.GetValue<string>());
        var raw = RequestView.Of("pay $5 to \"bob\"", 0);
        Assert.Equal(("pay $5 to \"bob\"", 0), (raw.Text, raw.Registers.Count));
        Assert.Throws<ArgumentOutOfRangeException>(() => RequestView.Of("x", 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => RequestView.Of("x", -1));
        Assert.Equal(2, RequestView.Latest);                            // view 2 (View2Tests) leaves view 1 as it was
    }

    [Fact]
    public void AtMostSixteenRegistersAndTheRestIsText()
    {
        string request = string.Join(" ", Enumerable.Range(1, 18));
        var v = RequestView.Of(request, 1);
        Assert.Equal(16, v.Registers.Count);
        Assert.Equal(string.Join(" ", Enumerable.Range(0, 16).Select(i => "$" + i)) + " 17 18", v.Text);
        Assert.Equal(18, RegisterExtractor.Extract(request, paths: true, int.MaxValue).Count);
    }

    [Fact]
    public void BindDeclaresTheRegistersReadWithTheirTypesAndValues()
    {
        var v = RequestView.Of("merge {\"a\":1} with \"x\" and 3", 1);
        var (inputs, problem) = v.Bind(["arg2", "arg0_text", "arg0", "arg2"]);
        Assert.Null(problem);
        Assert.Equal(["arg0:object:{\"a\":1}", "arg0_text:string:\"{\\\"a\\\":1}\"", "arg2:number:3"],
                     inputs!.Select(i => $"{i.Name}:{i.Type}:{JsonValues.ToCompact(i.Value)}"));
        Assert.Contains("isn't one of this request's registers (arg0, arg0_text, arg1, arg2)", v.Bind(["arg1_text"]).Problem);
        Assert.Contains("isn't one of this request's registers", v.Bind(["arg3"]).Problem);
        Assert.Contains("this request has no registers", RequestView.Of("hello", 1).Bind(["arg0"]).Problem);
    }

    // ---- the chain -----------------------------------------------------------------------------------------------------

    private static (WorkflowDefinition Chain, IReadOnlyList<Finding> Findings) Chain(string request, string steps)
    {
        var plan = (ActionsPlan)ActionPlan.Parse(JsonNode.Parse($$"""{"kind":"actions","steps":{{steps}}}"""), out var problems)!;
        Assert.Empty(problems);
        var (inputs, problem) = RequestView.Of(request, 1).Bind(AdHocChain.InputsRead(plan.Steps));
        Assert.Null(problem);
        var chain = AdHocChain.Build(plan.Steps, inputs!);
        return (chain, AdHocChain.Check(Flows.Validator, chain));
    }

    [Fact]
    public void ARegisterIsReadOnlyAsAWholeValueOfAFittingType()
    {
        const string request = "use \"x\" with {\"a\":1} and [2] and 3";
        Assert.Empty(Chain(request, """
            [{"id":"a","action":"json.merge","params":{"a":"{{ inputs.arg1 }}","b":{"k":"{{ inputs.arg3 }}","t":"{{ inputs.arg1_text }}"}}},
             {"id":"b","action":"text.concat","params":{"parts":"{{ inputs.arg2 }}","separator":"{{ inputs.arg0 }}"}}]
            """).Findings);
        string Only(string steps) => Assert.Single(Chain(request, steps).Findings).Message;
        Assert.Equal("node 'a'.params.text: '{{ inputs.arg0 }}' is inside a longer string; an input is read only as a whole string value",
                     Only("""[{"id":"a","action":"text.upper","params":{"text":"x{{ inputs.arg0 }}"}}]"""));
        Assert.Equal("node 'a'.params.parts[1]: '{{ inputs.arg3 }}' is inside a longer string; an input is read only as a whole string value",
                     Only("""[{"id":"a","action":"text.concat","params":{"parts":["a","{{ inputs.arg3 }} b"]}}]"""));
        Assert.Equal("node 'a'.params.value: '{{ inputs.arg1.a }}' reads a path; an input is read whole",
                     Only("""[{"id":"a","action":"json.stringify","params":{"value":"{{ inputs.arg1.a }}"}}]"""));
        Assert.Equal("node 'a'.params.text: input 'arg1' is typed object; text.upper takes string here",
                     Only("""[{"id":"a","action":"text.upper","params":{"text":"{{ inputs.arg1 }}"}}]"""));
        Assert.Equal("node 'a'.params.a: input 'arg0' is typed string; json.merge takes object here",
                     Only("""[{"id":"a","action":"json.merge","params":{"a":"{{ inputs.arg0 }}","b":{}}}]"""));
    }

    /// <summary>No registered action takes a number or an integer, so a test action stands in for one.</summary>
    private sealed class Scale() : AtomicAction("test.scale", "test action: a number and an integer", ActionScope.None,
                                                Req("x", ParamType.Number), Req("times", ParamType.Integer))
    {
        public override JsonNode? Execute(JsonObject p, ActionContext c) => null;
    }

    [Fact]
    public void ANumberOrIntegerParameterTakesOnlyANumberInput()
    {
        var registry = new ActionRegistry([new Scale()]);
        var steps = new[] { new PlanStep("a", "test.scale", new JsonObject { ["x"] = "{{ inputs.arg0 }}", ["times"] = "{{ inputs.arg1 }}" }) };
        string[] Findings(string x, string times) =>
            [.. AdHocChain.CheckRegisters(registry, AdHocChain.Build(steps, [("arg0", x, JsonValue.Create("2")), ("arg1", times, JsonValue.Create("3"))]))
                .Select(f => f.Message)];
        Assert.Empty(Findings("number", "integer"));
        Assert.Empty(Findings("integer", "number"));          // a number input is checked for an integer when it runs
        Assert.Equal(["node 'a'.params.x: input 'arg0' is typed string; test.scale takes number here"], Findings("string", "number"));
        Assert.Equal(["node 'a'.params.times: input 'arg1' is typed string; test.scale takes integer here"], Findings("number", "string"));
        Assert.Equal(["node 'a'.params.x: input 'arg0' is typed boolean; test.scale takes number here"], Findings("boolean", "integer"));
    }

    [Fact]
    public void AChainDeclaresOnlyWhatItReadsAndAViewZeroChainNothing()
    {
        var steps = new[] { new PlanStep("a", "text.upper", new JsonObject { ["text"] = "{{ inputs.arg0 }}" }) };
        var unread = AdHocChain.Build(steps, [("arg0", "string", JsonValue.Create("x")), ("arg1", "number", JsonValue.Create(2))]);
        Assert.Equal("input 'arg1' is declared and never read", Assert.Single(AdHocChain.Check(Flows.Validator, unread)).Message);
        var viewZero = AdHocChain.Build(steps);
        Assert.Contains("names undeclared input 'arg0'", Assert.Single(AdHocChain.Check(Flows.Validator, viewZero)).Message);
    }

    [Fact]
    public void NothingIsConverted()
    {
        // An array item is untyped, so a string register passes the static checks; math.sum refuses it when it runs.
        var (chain, findings) = Chain("sum \"4\" and 5", """[{"id":"a","action":"math.sum","params":{"values":["{{ inputs.arg0 }}","{{ inputs.arg1 }}"]}}]""");
        Assert.Empty(findings);
        var run = Flows.Executor.Run(chain, AdHocChain.Values(RequestView.Of("sum \"4\" and 5", 1).Bind(["arg0", "arg1"]).Inputs!), ActionEnvironment.DryRun());
        Assert.False(run.Ok);
        Assert.Contains("number", run.Error);
        // A substituted value is data: a '{{' inside it is never expanded.
        var (echo, none) = Chain("say \"{{ inputs.arg0 }}\"", """[{"id":"a","action":"text.trim","params":{"text":"{{ inputs.arg0 }}"}}]""");
        Assert.Empty(none);
        var said = Flows.Executor.Run(echo, AdHocChain.Values(RequestView.Of("say \"{{ inputs.arg0 }}\"", 1).Bind(["arg0"]).Inputs!), ActionEnvironment.DryRun());
        Assert.True(said.Ok, said.Error);
        Assert.Equal("{{ inputs.arg0 }}", said.Output!.GetValue<string>());
    }

    // ---- through the tiers ---------------------------------------------------------------------------------------------

    private static Orchestrator Orchestrate(TempStore t, IPlanner planner) =>
        new(new DeterministicRouter(Flows.Registry, t.Gate.LoadActive().Loaded), Flows.Validator, Flows.Executor,
            ActionEnvironment.DryRun(now: t.Clock.Now), planner, t.Store);

    [Fact]
    public void AViewOnePlanRunsOnItsRegistersAndCrystallizesThemAsTypedInputs()
    {
        using var t = new TempStore();
        const string request = "shout \"  Hello there \" please";
        const string total = "add 1, 2 and 3 then divide by 4";
        const string parse = "parse {\"a\":[1,2]} and read a";
        var planner = new ScriptedPlanner(new Dictionary<string, string>
        {
            [request] = """{"kind":"actions","steps":[{"id":"a","action":"text.upper","params":{"text":"{{ inputs.arg0 }}"}}]}""",
            [total] = """
                {"kind":"actions","steps":[{"id":"a","action":"math.sum","params":{"values":["{{ inputs.arg0 }}","{{ inputs.arg1 }}","{{ inputs.arg2 }}"]}},
                 {"id":"b","action":"math.eval","params":{"expr":"total / k","variables":{"total":"{{ nodes.a.output.value }}","k":"{{ inputs.arg3 }}"}}}]}
                """,
            [parse] = """
                {"kind":"actions","steps":[{"id":"a","action":"json.parse","params":{"text":"{{ inputs.arg0_text }}"}},
                 {"id":"b","action":"json.get","params":{"value":"{{ nodes.a.output }}","path":"a"}}]}
                """,
            ["read \"x\""] = """{"kind":"actions","steps":[{"id":"a","action":"text.upper","params":{"text":"{{ inputs.arg1 }}"}}]}""",
            ["say \"x\""] = """{"kind":"actions","steps":[{"id":"a","action":"text.upper","params":{"text":"> {{ inputs.arg0 }}"}}]}""",
        }, requestView: 1);
        var o = Orchestrate(t, planner);
        var shout = o.Handle(request);
        Assert.True(shout.Ok, shout.Error);
        Assert.Equal("  HELLO THERE ", shout.Output!.GetValue<string>());                // the padding is the register's, exactly
        Assert.Equal("{\"value\":1.5}", JsonValues.ToCompact(o.Handle(total).Output));
        Assert.Equal("[1,2]", JsonValues.ToCompact(o.Handle(parse).Output));
        Assert.Contains("isn't one of this request's registers (arg0)", o.Handle("read \"x\"").Error);
        Assert.Contains("is inside a longer string", o.Handle("say \"x\"").Error);

        // The draft's inputs are the registers read, typed, the observed values their defaults; the trigger is exact.
        var draft = (JsonObject)JsonNode.Parse(t.Store.ReadDocument(WorkflowStage.Draft, shout.DraftId!)!)!;
        Assert.Equal("""{"arg0":{"type":"string","default":"  Hello there "}}""", JsonValues.ToCompact(draft["inputs"]));
        Assert.Equal(["schema_version", "id", "name", "description", "trigger", "inputs", "permissions", "nodes", "edges", "output", "tests", "provenance"],
                     draft.Select(kv => kv.Key));
        Assert.Equal(request, draft["trigger"]!["examples"]![0]!.GetValue<string>());
        Assert.Equal("{{ inputs.arg0 }}", draft["nodes"]![0]!["params"]!["text"]!.GetValue<string>());
        var totalDraft = (JsonObject)JsonNode.Parse(t.Store.ReadDocument(WorkflowStage.Draft, Crystallizer.IdFor(total))!)!;
        Assert.Equal("""{"arg0":{"type":"number","default":1},"arg1":{"type":"number","default":2},"arg2":{"type":"number","default":3},"arg3":{"type":"number","default":4}}""",
                     JsonValues.ToCompact(totalDraft["inputs"]));

        // A negative test now needs no hand edit of the nodes: an input of the wrong type is an error.
        ((JsonArray)draft["tests"]!).Add(JsonNode.Parse(
            """{"name":"arg0 must be a string","inputs":{"arg0":5},"expect":{"error":"input 'arg0' must be string, got number"}}"""));
        draft["output_schema"] = JsonNode.Parse("""{"type":"string","maxLength":200}""");
        t.AddDraft(shout.DraftId!, draft.ToJsonString());
        Assert.True(t.Gate.Verify(shout.DraftId!).Ok);
        Assert.True(t.Gate.Activate(shout.DraftId!, "Ada Lovelace").Ok);
        var again = Orchestrate(t, planner).Handle(request);
        Assert.Equal((1, "phrase:" + shout.DraftId, "  HELLO THERE "), (again.Tier, again.Route, again.Output!.GetValue<string>()));
    }

    [Fact]
    public void AViewZeroPlannerKeepsItsChainsConstant()
    {
        using var t = new TempStore();
        var planner = new ScriptedPlanner(new Dictionary<string, string>
        {
            ["shout \"x\""] = """{"kind":"actions","steps":[{"id":"a","action":"text.upper","params":{"text":"{{ inputs.arg0 }}"}}]}""",
            ["shout x"] = """{"kind":"actions","steps":[{"id":"a","action":"text.upper","params":{"text":"x"}}]}""",
        });
        var o = Orchestrate(t, planner);
        Assert.Contains("names undeclared input 'arg0'", o.Handle("shout \"x\"").Error);
        var constant = o.Handle("shout x");
        Assert.True(constant.Ok, constant.Error);
        var draft = (JsonObject)JsonNode.Parse(t.Store.ReadDocument(WorkflowStage.Draft, constant.DraftId!)!)!;
        Assert.False(draft.ContainsKey("inputs"));
    }
}
