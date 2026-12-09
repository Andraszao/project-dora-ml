using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Workflows;
using Xunit;

namespace Doryn.Tests;

/// <summary>B-4: versioned action references and the recorded execution order.</summary>
[Trait(Bricks.Trait, Bricks.Automation)]
public class ActionVersionTests
{
    private sealed class EchoV1() : AtomicAction("text.echo", "test action, behaviour 1", ActionScope.None, Req("text", ParamType.String))
    {
        public override JsonNode? Execute(JsonObject p, ActionContext c) => "v1:" + Str(p, "text");
    }

    private sealed class EchoV2() : AtomicAction("text.echo", "test action, behaviour 2", ActionScope.None, Req("text", ParamType.String))
    {
        public override int Version => 2;
        public override JsonNode? Execute(JsonObject p, ActionContext c) => "v2:" + Str(p, "text");
    }

    private static JsonObject EchoFlow(string action)
    {
        var doc = Flows.Minimal();
        doc["nodes"]![0]!["action"] = action;
        doc["tests"] = JsonNode.Parse("""[{"name":"t","inputs":{"text":"a"},"expect":{"output":"v1:a"}}]""");
        return doc;
    }

    private static JsonNode? RunWith(ActionRegistry registry, JsonObject doc)
    {
        var report = new WorkflowValidator(registry).Validate(doc);
        Assert.True(report.Ok, string.Join("\n", report.Findings));
        var run = new WorkflowExecutor(registry).Run(report.Workflow!, new JsonObject { ["text"] = "a" }, ActionEnvironment.DryRun());
        Assert.True(run.Ok, run.Error);
        return run.Output;
    }

    [Fact]
    public void ABareNameMeansVersionOneAndAnExplicitVersionIsExact()
    {
        var registry = new ActionRegistry([.. ActionRegistry.Default().All, new EchoV1(), new EchoV2()]);
        Assert.Equal(1, registry.Find("text.echo")!.Version);
        Assert.Equal(1, registry.Find("text.echo@1")!.Version);
        Assert.Equal(2, registry.Find("text.echo@2")!.Version);
        foreach (var bad in new[] { "text.echo@3", "text.echo@0", "text.echo@01", "text.echo@", "text.echo@1000", "text.echo@x" })
            Assert.Null(registry.Find(bad));
        Assert.Equal("v1:a", RunWith(registry, EchoFlow("text.echo"))!.GetValue<string>());
        Assert.Equal("v2:a", RunWith(registry, EchoFlow("text.echo@2"))!.GetValue<string>());
        Assert.Contains("text.echo has no version 3 (registered: @1, @2)", registry.Problem("text.echo@3"));
        Assert.Throws<ArgumentException>(() => new ActionRegistry([new EchoV2(), new EchoV2()]));
        // Both versions are listed; names once.
        Assert.Equal(["text.echo@1", "text.echo@2"], registry.All.Where(a => a.Name == "text.echo").Select(a => $"{a.Name}@{a.Version}"));
        Assert.Single(registry.Names, n => n == "text.echo");
    }

    [Fact]
    public void AVersionThisBuildLacksIsRefusedNeverRunAsAnother()
    {
        // Version 1 retired: a workflow that names it (bare or @1) is refused, not silently upgraded to @2.
        var registry = new ActionRegistry([.. ActionRegistry.Default().All, new EchoV2()]);
        var validator = new WorkflowValidator(registry);
        foreach (var reference in new[] { "text.echo", "text.echo@1" })
        {
            var report = validator.Validate(EchoFlow(reference));
            Assert.Contains(report.Findings, f => f.Message.Contains("text.echo has no version 1 (registered: @2)"));
        }
        Assert.True(validator.Validate(EchoFlow("text.echo@2")).Ok);
        // The schema refuses malformed suffixes before the registry sees them.
        Flows.AssertFinding(EchoFlow("text.upper@01"), CheckStage.Schema, "doesn't match");

        // Load: an active workflow naming a version this build lacks is refused with that reason.
        using var t = new TempStore();
        var doc = Flows.Minimal();
        doc["nodes"]![0]!["action"] = "text.upper@2";
        var bytes = Encoding.UTF8.GetBytes(doc.ToJsonString());
        t.Store.WriteDocument(WorkflowStage.Active, "minimal", bytes);
        t.Store.WriteRecord(WorkflowStage.Active, "minimal", new JsonObject { ["id"] = "minimal", ["sha256"] = PromotionGate.Sha256Hex(bytes) });
        var set = t.Gate.LoadActive();
        Assert.Empty(set.Loaded);
        Assert.Contains("text.upper has no version 2 (registered: @1)", Assert.Single(set.Refused).Reason);
    }

    [Fact]
    public void ExecutionOrderOneIsTheOnlyOrderAndActivationRecordsWhatRuns()
    {
        var explicitOrder = Flows.Minimal();
        explicitOrder["execution_order"] = 1;
        Assert.Equal(1, Flows.Valid(explicitOrder).ExecutionOrder);
        Assert.Equal(1, Flows.Valid(Flows.Minimal()).ExecutionOrder);
        var two = Flows.Minimal();
        two["execution_order"] = 2;
        Flows.AssertFinding(two, CheckStage.Schema, "execution_order");

        // A definition built in code (as ad-hoc chains are) can't sneak another order past the validator or the executor.
        var wf = Flows.Valid(Flows.Minimal());
        var other = new WorkflowDefinition
        {
            Id = wf.Id, Name = wf.Name, Trigger = wf.Trigger, Inputs = wf.Inputs, Permissions = wf.Permissions, Nodes = wf.Nodes,
            Edges = wf.Edges, Output = wf.Output, Tests = wf.Tests, ExecutionOrder = 2,
        };
        Assert.Contains(Flows.Validator.CheckGraph(other), f => f.Message.Contains("execution_order 2 is not supported"));
        var run = Flows.Executor.Run(other, new JsonObject { ["text"] = "a" }, ActionEnvironment.DryRun());
        Assert.False(run.Ok);
        Assert.Contains("execution_order 2 is not supported", run.Error);

        using var t = new TempStore();
        t.Promote("count-words");
        var record = JsonNode.Parse(t.Store.ReadRecord(WorkflowStage.Active, "count-words")!)!;
        Assert.Equal(1, record["execution_order"]!.GetValue<int>());
        Assert.Equal("""["file.read@1","text.word_count@1"]""", record["actions"]!.ToJsonString());
    }
}

/// <summary>B-6: a node whose output nothing reads, and whose action changes nothing outside the run.</summary>
[Trait(Bricks.Trait, Bricks.Automation)]
public class DeadOutputTests
{
    /// <summary>Minimal plus a pure node nothing reads.</summary>
    private static JsonObject WithSpare()
    {
        var doc = Flows.Minimal();
        doc["nodes"]!.AsArray().Add(JsonNode.Parse("""{"id":"spare","action":"text.lower","params":{"text":"{{ inputs.text }}"}}"""));
        doc["provenance"] = JsonNode.Parse("""{"author":"human"}"""); // so only the dead output stands between it and active/
        return doc;
    }

    [Fact]
    public void ADeadOutputWarnsAtVerifyAndIsRefusedAtActivateAndLoad()
    {
        Assert.Equal(["spare"], Flows.Validator.DeadOutputs(Flows.Valid(WithSpare())));
        using var t = new TempStore();
        t.AddDraft("minimal", WithSpare().ToJsonString());
        var verified = t.Gate.Verify("minimal");
        Assert.True(verified.Ok, string.Join("\n", verified.Findings));
        var warning = Assert.Single(verified.Warnings);
        Assert.Contains("node 'spare': nothing reads its output", warning.Message);
        Assert.Contains("node 'spare'", JsonNode.Parse(t.Store.ReadRecord(WorkflowStage.Verified, "minimal")!)!["warnings"]![0]!.GetValue<string>());

        var activated = t.Gate.Activate("minimal", null);
        Assert.False(activated.Ok);
        Assert.Contains(activated.Findings, f => f.Stage == CheckStage.Policy && f.Message.Contains("(a dead output)"));
        Assert.False(t.Store.Exists(WorkflowStage.Active, "minimal"));

        // Copied into active/ by hand with a correct record: load refuses it too.
        var bytes = Encoding.UTF8.GetBytes(WithSpare().ToJsonString());
        t.Store.WriteDocument(WorkflowStage.Active, "minimal", bytes);
        t.Store.WriteRecord(WorkflowStage.Active, "minimal", new JsonObject { ["id"] = "minimal", ["sha256"] = PromotionGate.Sha256Hex(bytes) });
        Assert.Contains("(a dead output)", Assert.Single(t.Gate.LoadActive().Refused).Reason);
    }

    [Fact]
    public void OutputsTheWorkflowReturnsAndWritesAreNotDead()
    {
        // count-words: "count" is read only by the workflow's output.
        Assert.Empty(Flows.Validator.DeadOutputs(Flows.Valid(Flows.Example("count-words"))));
        foreach (var id in Flows.Examples) Assert.Empty(Flows.Validator.DeadOutputs(Flows.Valid(Flows.Example(id))));

        // A write nobody reads still does its work.
        var doc = Flows.Minimal();
        doc["permissions"] = JsonNode.Parse("""{"scopes":["file.write"],"file_roots":["out/"]}""");
        doc["nodes"]!.AsArray().Add(JsonNode.Parse("""{"id":"save","action":"file.write","params":{"path":"out/a.txt","content":"{{ nodes.up.output }}"}}"""));
        doc["edges"] = JsonNode.Parse("""[{"from":"up","to":"save"}]""");
        Assert.Empty(Flows.Validator.DeadOutputs(Flows.Valid(doc)));

        // A node that reads only itself (refused elsewhere) is not kept alive by that reference.
        var self = Flows.Minimal();
        self["nodes"]!.AsArray().Add(JsonNode.Parse("""{"id":"loop","action":"text.lower","params":{"text":"{{ nodes.loop.output }}"}}"""));
        Assert.Contains("loop", Flows.Validator.DeadOutputs(Flows.Validator.Validate(self).Workflow!));
    }
}

/// <summary>B-10: a repeat node unrolls into an ordinary acyclic graph when the document is parsed.</summary>
[Trait(Bricks.Trait, Bricks.Automation)]
public class RepeatTests
{
    /// <summary>"total" folds math.eval ten times from a seed: start + 0 + 1 + … + 9.</summary>
    private static JsonObject Fold(int count = 10) => (JsonObject)JsonNode.Parse($$$"""
        {
          "schema_version": 1, "id": "fold", "name": "fold", "trigger": { "type": "manual" },
          "inputs": { "start": { "type": "number", "required": true } },
          "permissions": { "scopes": [] },
          "nodes": [
            { "id": "seed", "action": "math.eval", "params": { "expr": "n", "variables": { "n": "{{ inputs.start }}" } } },
            { "id": "total", "repeat": { "count": {{{count}}}, "initial": "{{ nodes.seed.output }}", "sub_dag": {
                "nodes": [ { "id": "acc", "action": "math.eval",
                             "params": { "expr": "p + i", "variables": { "p": "{{ repeat.previous.value }}", "i": "{{ repeat.index }}" } } } ],
                "edges": [], "result": "acc" } } },
            { "id": "show", "action": "text.concat", "params": { "parts": ["sum=", "{{ nodes.total.output.value }}"] } }
          ],
          "edges": [ { "from": "seed", "to": "total" }, { "from": "total", "to": "show" } ],
          "output": "{{ nodes.show.output }}",
          "tests": [ { "name": "ten", "inputs": { "start": 5 }, "expect": { "output": "sum=50" } } ]
        }
        """)!;

    private static JsonObject Repeat(JsonObject doc) => (JsonObject)doc["nodes"]![1]!["repeat"]!;

    [Fact]
    public void ARepeatUnrollsIntoAnAcyclicChainAndFoldsItsResult()
    {
        var wf = Flows.Valid(Fold());
        Assert.Equal(["seed", .. Enumerable.Range(0, 10).Select(i => $"total#{i}#acc"), "show"], wf.Nodes.Select(n => n.Id));
        Assert.Equal(12, wf.Nodes.Count);
        Assert.Null(WorkflowGraph.FindCycle(wf));
        var edges = wf.Edges.Select(e => $"{e.From}>{e.To}").ToHashSet();
        Assert.Equal(11, edges.Count);
        Assert.Contains("seed>total#0#acc", edges);
        Assert.Contains("total#3#acc>total#4#acc", edges);
        Assert.Contains("total#9#acc>show", edges);
        // repeat.index became a literal integer; repeat.previous became the previous iteration's result (initial at 0).
        Assert.Equal(4, wf.Nodes.Single(n => n.Id == "total#4#acc").Params["variables"]!["i"]!.GetValue<int>());
        Assert.Equal("{{ nodes.seed.output.value }}", wf.Nodes.Single(n => n.Id == "total#0#acc").Params["variables"]!["p"]!.GetValue<string>());
        Assert.Equal("{{ nodes.total#4#acc.output.value }}", wf.Nodes.Single(n => n.Id == "total#5#acc").Params["variables"]!["p"]!.GetValue<string>());
        Assert.Equal("{{ nodes.total#9#acc.output.value }}", wf.Nodes.Single(n => n.Id == "show").Params["parts"]![1]!.GetValue<string>());
        Assert.All(Flows.DryRunner.RunAll(wf), o => Assert.True(o.Passed, o.Problem));
        var run = Flows.Executor.Run(wf, new JsonObject { ["start"] = 1 }, ActionEnvironment.DryRun());
        Assert.Equal("sum=46", run.Output!.GetValue<string>());
        Assert.Empty(Flows.Validator.DeadOutputs(wf));

        var once = Flows.Valid(Fold(count: 1));
        Assert.Equal(["seed", "total#0#acc", "show"], once.Nodes.Select(n => n.Id));
        Assert.Equal("sum=5", Flows.Executor.Run(once, new JsonObject { ["start"] = 5 }, ActionEnvironment.DryRun()).Output!.GetValue<string>());
    }

    [Fact]
    public void EdgesAttachToTheFirstIterationsRootsAndTheLastIterationsSinks()
    {
        var doc = Fold(count: 3);
        // Two roots (a, acc) and two sinks (b, acc): every sink of iteration i precedes every root of iteration i + 1.
        Repeat(doc)["sub_dag"] = JsonNode.Parse("""
            { "nodes": [
                { "id": "a", "action": "text.length", "params": { "text": "x{{ repeat.index }}" } },
                { "id": "b", "action": "text.upper", "params": { "text": "{{ nodes.a.output }}" } },
                { "id": "acc", "action": "math.eval", "params": { "expr": "p + i", "variables": { "p": "{{ repeat.previous.value }}", "i": "{{ repeat.index }}" } } } ],
              "edges": [ { "from": "a", "to": "b" } ], "result": "acc" }
            """);
        var wf = new WorkflowValidator(Flows.Registry).Validate(doc).Workflow!;
        var edges = wf.Edges.Select(e => $"{e.From}>{e.To}").ToHashSet();
        Assert.Equal(new[] { "seed>total#0#a", "seed>total#0#acc" }.ToHashSet(), edges.Where(e => e.StartsWith("seed>")).ToHashSet());
        foreach (var e in new[] { "total#0#b>total#1#a", "total#0#b>total#1#acc", "total#0#acc>total#1#a", "total#0#acc>total#1#acc", "total#2#b>show", "total#2#acc>show" })
            Assert.Contains(e, edges);
        Assert.Equal(3 + 2 * 4 + 2 + 2, edges.Count);
        Assert.Equal("x1", wf.Nodes.Single(n => n.Id == "total#1#a").Params["text"]!.GetValue<string>());
        // a and b feed nothing: the lint names each unrolled copy (B-6), and text.length/text.upper change nothing outside the run.
        Assert.Contains("total#2#b", Flows.Validator.DeadOutputs(wf));
    }

    [Theory]
    [InlineData("count0", "above the maximum|below the minimum")]
    [InlineData("count65", "above the maximum")]
    [InlineData("result", "sub_dag result 'nope' names none of its nodes")]
    [InlineData("outsideEdge", "must join two of its own nodes")]
    [InlineData("noInitial", "reads repeat.previous, so the repeat needs an initial value")]
    [InlineData("innerInitial", "repeat.initial must be one template")]
    [InlineData("textInitial", "repeat.initial must be one template")]
    [InlineData("loop", "the sub_dag has a cycle")]
    [InlineData("hashName", "names an unrolled repeat node")]
    [InlineData("duplicate", "node id 'total' is used 2 times")]
    [InlineData("subDupe", "sub_dag node ids must be unique")]
    [InlineData("nested", "matches none")]
    [InlineData("nodes", "unroll to 1026 nodes; at most 1024")]
    [InlineData("edges", "unroll to 16128 edges; at most 8192")]
    public void ARepeatThatCannotBeUnrolledIsRefusedAtTheSchemaStage(string defect, string expected)
    {
        var doc = Fold();
        var repeat = Repeat(doc);
        var sub = (JsonObject)repeat["sub_dag"]!;
        JsonNode Wide(int n) => new JsonArray(Enumerable.Range(0, n).Select(i => JsonNode.Parse($$$"""{"id":"n{{{i}}}","action":"text.trim","params":{"text":"x"}}""")).ToArray());
        switch (defect)
        {
            case "count0": repeat["count"] = 0; break;
            case "count65": repeat["count"] = 65; break;
            case "result": sub["result"] = "nope"; break;
            case "outsideEdge": sub["edges"] = JsonNode.Parse("""[{"from":"acc","to":"show"}]"""); break;
            case "noInitial": repeat.Remove("initial"); break;
            case "innerInitial": repeat["initial"] = "{{ nodes.acc.output }}"; break;
            case "textInitial": repeat["initial"] = "n={{ inputs.start }}"; break;
            case "loop":
                sub["nodes"]!.AsArray().Add(JsonNode.Parse("""{"id":"b","action":"text.trim","params":{"text":"x"}}"""));
                sub["edges"] = JsonNode.Parse("""[{"from":"acc","to":"b"},{"from":"b","to":"acc"}]""");
                break;
            case "hashName": doc["output"] = "{{ nodes.total#9#acc.output }}"; break;
            case "duplicate": doc["nodes"]!.AsArray().Add(JsonNode.Parse("""{"id":"total","action":"text.trim","params":{"text":"x"}}""")); break;
            case "subDupe": sub["nodes"]!.AsArray().Add(sub["nodes"]![0]!.DeepClone()); break;
            case "nested": sub["nodes"]!.AsArray().Add(JsonNode.Parse("""{"id":"inner","repeat":{"count":2,"sub_dag":{"nodes":[{"id":"x","action":"text.trim","params":{"text":"x"}}],"edges":[],"result":"x"}}}""")); break;
            case "nodes":
                repeat["count"] = 64; repeat.Remove("initial");
                sub["nodes"] = Wide(16); sub["result"] = "n0";
                sub["edges"] = new JsonArray(Enumerable.Range(1, 15).Select(i => JsonNode.Parse($$"""{"from":"n{{i - 1}}","to":"n{{i}}"}""")).ToArray());
                break;
            case "edges":
                repeat["count"] = 64; repeat.Remove("initial");
                sub["nodes"] = Wide(16); sub["result"] = "n0";
                doc["nodes"] = new JsonArray(repeat.Parent!.DeepClone());   // 1024 nodes exactly, so only the edge cap can refuse it
                doc["edges"] = new JsonArray();
                break;
        }
        var findings = Flows.Findings(doc);
        Assert.True(findings.Any(f => f.Stage == CheckStage.Schema && expected.Split('|').Any(f.Message.Contains)),
                    $"{defect}: expected a schema finding containing \"{expected}\"; got:\n{string.Join("\n", findings)}");
    }

    [Fact]
    public void RepeatTemplatesOutsideASubDagAreRefused()
    {
        var doc = Fold();
        doc["output"] = "{{ repeat.index }}";
        Flows.AssertFinding(doc, CheckStage.Graph, "only inside a repeat node's sub_dag");
        // A cycle that leaves roots and sinks in place is unrolled, then caught where every cycle is.
        var loop = Fold(count: 2);
        var sub = (JsonObject)Repeat(loop)["sub_dag"]!;
        foreach (var n in new[] { "b", "c" }) sub["nodes"]!.AsArray().Add(JsonNode.Parse($$$"""{"id":"{{{n}}}","action":"text.trim","params":{"text":"x"}}"""));
        sub["edges"] = JsonNode.Parse("""[{"from":"acc","to":"b"},{"from":"b","to":"c"},{"from":"c","to":"b"}]""");
        sub["nodes"]!.AsArray().Add(JsonNode.Parse("""{"id":"d","action":"text.trim","params":{"text":"x"}}"""));
        sub["edges"]!.AsArray().Add(JsonNode.Parse("""{"from":"acc","to":"d"}"""));
        Flows.AssertFinding(loop, CheckStage.Graph, "cycle: ");
    }

    [Fact]
    public void TheRunsTotalOutputIsCappedAcrossUnrolledNodes()
    {
        // Doubling: iteration i holds 2^(i+1) characters; ten iterations hold 2 + 4 + … + 2048 = 4094 in all.
        var doc = Fold();
        doc["inputs"] = JsonNode.Parse("""{ "start": { "type": "string", "required": true } }""");
        doc["nodes"] = JsonNode.Parse("""
            [ { "id": "total", "repeat": { "count": 10, "initial": "{{ inputs.start }}", "sub_dag": {
                "nodes": [ { "id": "twice", "action": "text.concat", "params": { "parts": ["{{ repeat.previous }}", "{{ repeat.previous }}"] } } ],
                "edges": [], "result": "twice" } } },
              { "id": "show", "action": "text.length", "params": { "text": "{{ nodes.total.output }}" } } ]
            """);
        doc["edges"] = JsonNode.Parse("""[{ "from": "total", "to": "show" }]""");
        var wf = Flows.Valid(doc);
        var inputs = new JsonObject { ["start"] = "a" };
        Assert.Equal(1024, Flows.Executor.Run(wf, inputs, ActionEnvironment.DryRun()).Output!["length"]!.GetValue<int>());
        var capped = new WorkflowExecutor(Flows.Registry, maxRunChars: 1000).Run(wf, inputs, ActionEnvironment.DryRun());
        Assert.False(capped.Ok);
        Assert.Contains("the run's outputs total more than 1000 characters", capped.Error);
        Assert.Equal("total#8#twice", capped.FailedNode);
        Assert.Equal(32L * 1024 * 1024, WorkflowExecutor.MaxRunChars);
    }
}

/// <summary>B-9: "did you mean" by edit distance. A suggestion is text in an error; nothing runs under the suggested name.</summary>
[Trait(Bricks.Trait, Bricks.Automation)]
public class SuggestTests
{
    [Fact]
    public void DistanceCountsSingleCharacterEdits()
    {
        Assert.Equal(3, Suggest.Distance("kitten", "sitting"));
        Assert.Equal(2, Suggest.Distance("flaw", "lawn"));
        Assert.Equal(1, Suggest.Distance("text.uper", "text.upper"));
        Assert.Equal(1, Suggest.Distance("verfy", "verify"));
        Assert.Equal(2, Suggest.Distance("ab", "ba"));
        Assert.Equal(3, Suggest.Distance("", "abc"));
        Assert.Equal(0, Suggest.Distance("same", "same"));
        Assert.Equal(Suggest.Distance("intention", "execution"), Suggest.Distance("execution", "intention"));
    }

    [Fact]
    public void OnlyACloseNameIsSuggestedAndTiesAreOrdinal()
    {
        Assert.Equal(" (did you mean --store?)", Suggest.DidYouMean("stor", ["sandbox", "store"], "--"));
        Assert.Equal("", Suggest.DidYouMean("frobnicate", ["route", "run", "bench"]));
        Assert.Null(Suggest.Closest("run", ["run", "rum"]));       // an exact name is never "corrected"
        Assert.Equal("bat", Suggest.Closest("cat", ["hat", "bat"]));   // a tie goes to the ordinal first, whatever the order given
        Assert.Equal("bat", Suggest.Closest("cat", ["bat", "hat"]));
        // max(2, length / 3): two edits always; longer names get proportionally more.
        Assert.Equal("ab", Suggest.Closest("xy", ["ab"]));
        Assert.Null(Suggest.Closest("xyz", ["abc"]));
        Assert.Equal("schedule.next", Suggest.Closest("schedul.nxt", ActionRegistry.Default().Names));
        Assert.Contains("no registered action 'text.uper' (did you mean text.upper?)", ActionRegistry.Default().Problem("text.uper"));
        Assert.Equal("no registered action 'shell.exec'", ActionRegistry.Default().Problem("shell.exec"));
    }

    [Fact]
    public void TheRouterSuggestsCommandsAndWorkflowsButRunsNeither()
    {
        var shout = Flows.Valid(Flows.Example("shout"));
        var router = new Doryn.Automation.Routing.DeterministicRouter(Flows.Registry, [shout]);
        var command = router.Route("/mth 1+1");
        Assert.Equal(Doryn.Automation.Routing.RouteKind.Invalid, command.Kind);
        Assert.Contains("unknown command /mth (did you mean /math?)", command.Problem);
        var workflow = router.Route("""{"workflow": "shuot"}""");
        Assert.Equal(Doryn.Automation.Routing.RouteKind.Invalid, workflow.Kind);
        Assert.Contains("no active workflow 'shuot' (did you mean shout?)", workflow.Problem);
        Assert.Contains("did you mean text.upper?", router.Route("""/action text.uper {"text": "a"}""").Problem);
    }

    [Fact]
    public void TheRegistryTableIsGeneratedAndCheckedAgainstADocument()
    {
        var registry = ActionRegistry.Default();
        string table = RegistryDocs.Markdown(registry);
        Assert.Equal(registry.All.Count() + 2, table.TrimEnd('\n').Split('\n').Length);
        Assert.Contains("| `file.write@1` | file.write | `path`: string, `content`: string |", table);
        Assert.Contains("`indent?`: boolean", table);
        string doc = $"# spec\n\n{RegistryDocs.Begin}\n{table}{RegistryDocs.End}\n\nmore\n";
        Assert.Null(RegistryDocs.Check(doc, registry));
        Assert.Null(RegistryDocs.Check(doc.Replace("\n", "\r\n"), registry));
        Assert.Contains("table line 3", RegistryDocs.Check(doc.Replace("List a directory", "List a folder"), registry));
        Assert.Contains("differs", RegistryDocs.Check(doc.Replace("| `text.trim@1`", "| `text.trim@2`"), registry));
        Assert.Contains("exactly one pair of markers", RegistryDocs.Check(doc.Replace(RegistryDocs.End, ""), registry));
        Assert.Contains("exactly one pair of markers", RegistryDocs.Check(doc + RegistryDocs.Begin, registry));
        // A new version shows up as its own row, so the spec can't hide one.
        var json = RegistryDocs.Json(registry);
        Assert.Equal(20, json.Count);
        Assert.All(json, a => Assert.Matches(@"^[a-z]+\.[a-z_]+@[1-9][0-9]*$", a!["action"]!.GetValue<string>()));
    }
}
