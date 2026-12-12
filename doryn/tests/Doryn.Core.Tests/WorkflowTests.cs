using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Workflows;
using Xunit;

namespace Doryn.Tests;

/// <summary>Helpers shared by the automation tests: the example workflows and quick documents to mutate.</summary>
public static class Flows
{
    public static readonly ActionRegistry Registry = ActionRegistry.Default();
    public static readonly WorkflowValidator Validator = new(Registry);
    public static readonly WorkflowExecutor Executor = new(Registry);
    public static readonly DryRunner DryRunner = new(Executor);

    public static readonly string[] Examples = ["count-words", "daily-digest", "invoice-total", "next-run", "service-status", "shout"];

    public static string ExamplePath(string id) => Path.Combine(AppContext.BaseDirectory, "workflows", "draft", id + ".json");

    public static string ExampleText(string id) => File.ReadAllText(ExamplePath(id));

    public static JsonObject Example(string id) => (JsonObject)JsonNode.Parse(ExampleText(id))!;

    public static WorkflowDefinition Valid(JsonNode doc)
    {
        var report = Validator.Validate(doc);
        Assert.True(report.Ok, string.Join("\n", report.Findings));
        return report.Workflow!;
    }

    /// <summary>A minimal valid workflow: one pure node, one test. Tests edit it to plant one defect at a time.</summary>
    public static JsonObject Minimal() => (JsonObject)JsonNode.Parse("""
        {
          "schema_version": 1, "id": "minimal", "name": "minimal",
          "trigger": { "type": "manual" },
          "inputs": { "text": { "type": "string", "required": true } },
          "permissions": { "scopes": [] },
          "nodes": [ { "id": "up", "action": "text.upper", "params": { "text": "{{ inputs.text }}" } } ],
          "edges": [],
          "output": "{{ nodes.up.output }}",
          "tests": [ { "name": "t", "inputs": { "text": "a" }, "expect": { "output": "A" } } ]
        }
        """)!;

    public static IReadOnlyList<Finding> Findings(JsonNode doc) => Validator.Validate(doc).Findings;

    public static void AssertFinding(JsonNode doc, CheckStage stage, string expected)
    {
        var findings = Findings(doc);
        Assert.True(findings.Any(f => f.Stage == stage && f.Message.Contains(expected)),
                    $"expected a {stage} finding containing \"{expected}\"; got:\n{string.Join("\n", findings)}");
    }
}

/// <summary>Validation stages 1–3, the executor and the dry runner (stage 4).</summary>
[Trait(Bricks.Trait, Bricks.Automation)]
public class WorkflowTests
{
    [Fact]
    public void EveryExampleIsValidAndPassesItsDryRuns()
    {
        Assert.Equal(Flows.Examples.Order(), Directory.GetFiles(Path.GetDirectoryName(Flows.ExamplePath("x"))!, "*.json")
            .Select(Path.GetFileNameWithoutExtension).Order());
        foreach (var id in Flows.Examples)
        {
            var wf = Flows.Valid(Flows.Example(id));
            Assert.Equal(id, wf.Id);
            var outcomes = Flows.DryRunner.RunAll(wf);
            Assert.All(outcomes, o => Assert.True(o.Passed, $"{id}/{o.Name}: {o.Problem}"));
        }
    }

    [Fact]
    public void SchemaStageStopsMalformedDocumentsBeforeAnythingElse()
    {
        var doc = Flows.Minimal();
        doc["nodes"]![0]!["action"] = "shell.exec";
        doc["extra"] = 1;
        var findings = Flows.Findings(doc);
        Assert.All(findings, f => Assert.Equal(CheckStage.Schema, f.Stage));
        Assert.Contains(findings, f => f.Message.StartsWith("$.nodes[0].action"));
        Assert.Contains(findings, f => f.Message.StartsWith("$.extra"));
        Assert.Contains("not JSON", Flows.Validator.Validate("{ nope").Findings.Single().Message);
        string repeated = """{"schema_version":1,"id":"a","id":"b"}""";
        Assert.Contains("not JSON: duplicate key \"id\" in the object at $", Flows.Validator.Validate(repeated).Findings.Single().Message);
        Assert.Contains("larger than", Flows.Validator.Validate(new string(' ', WorkflowValidator.MaxDocumentBytes + 1)).Findings.Single().Message);
        var badDate = Flows.Minimal();
        badDate["tests"]![0]!["fixtures"] = new JsonObject { ["now"] = "2026-02-30T00:00Z" };
        Flows.AssertFinding(badDate, CheckStage.Schema, "not a real UTC time");
    }

    private static JsonObject Chain(params (string From, string To)[] edges)
    {
        var doc = Flows.Minimal();
        doc["nodes"] = new JsonArray(
            JsonNode.Parse("""{"id":"a","action":"text.trim","params":{"text":"{{ inputs.text }}"}}"""),
            JsonNode.Parse("""{"id":"b","action":"text.upper","params":{"text":"{{ nodes.a.output }}"}}"""),
            JsonNode.Parse("""{"id":"c","action":"text.lower","params":{"text":"{{ nodes.b.output }}"}}"""));
        doc["edges"] = new JsonArray(edges.Select(e => (JsonNode?)new JsonObject { ["from"] = e.From, ["to"] = e.To }).ToArray());
        doc["output"] = "{{ nodes.c.output }}";
        doc["tests"]![0]!["expect"] = new JsonObject { ["output"] = "a" };
        return doc;
    }

    [Fact]
    public void CyclesAreRefusedAndNamed()
    {
        Flows.Valid(Chain(("a", "b"), ("b", "c")));
        Flows.AssertFinding(Chain(("a", "b"), ("b", "c"), ("c", "a")), CheckStage.Graph, "cycle: a → b → c → a");
        Flows.AssertFinding(Chain(("a", "b"), ("b", "c"), ("c", "b")), CheckStage.Graph, "cycle: b → c → b");
        Flows.AssertFinding(Chain(("a", "b"), ("b", "c"), ("a", "a")), CheckStage.Graph, "points at itself");
    }

    [Fact]
    public void EdgesMustNameNodesOnceEach()
    {
        Flows.AssertFinding(Chain(("a", "b"), ("b", "c"), ("b", "c")), CheckStage.Graph, "listed twice");
        Flows.AssertFinding(Chain(("a", "b"), ("b", "c"), ("z", "c")), CheckStage.Graph, "no node 'z'");
        var dup = Chain(("a", "b"), ("b", "c"));
        dup["nodes"]![2]!["id"] = "b";
        Flows.AssertFinding(dup, CheckStage.Graph, "node id 'b' is used 2 times");
    }

    [Fact]
    public void TemplatesMayOnlyReadAncestorsAndDeclaredInputs()
    {
        // c reads b, but without the b → c edge b isn't an ancestor of c (it might not have run yet).
        Flows.AssertFinding(Chain(("a", "b")), CheckStage.Graph, "reads node 'b', which is not an ancestor");
        // An ancestor two hops back is fine.
        var far = Chain(("a", "b"), ("b", "c"));
        far["nodes"]![2]!["params"]!["text"] = "{{ nodes.a.output }}";
        Flows.Valid(far);
        var self = Chain(("a", "b"), ("b", "c"));
        self["nodes"]![2]!["params"]!["text"] = "{{ nodes.c.output }}";
        Flows.AssertFinding(self, CheckStage.Graph, "refers to its own output");
        var input = Flows.Minimal();
        input["nodes"]![0]!["params"]!["text"] = "{{ inputs.missing }}";
        Flows.AssertFinding(input, CheckStage.Graph, "undeclared input 'missing'");
        var output = Flows.Minimal();
        output["output"] = "{{ nodes.zz.output }}";
        Flows.AssertFinding(output, CheckStage.Graph, "names no node");
        var function = Flows.Minimal();
        function["output"] = "{{ upper(inputs.text) }}";
        Flows.AssertFinding(function, CheckStage.Graph, "no functions or operators");
    }

    [Fact]
    public void ParametersMatchTheActionsDeclaration()
    {
        var unknownAction = Flows.Minimal();
        unknownAction["nodes"]![0]!["action"] = "text.reverse";
        Flows.AssertFinding(unknownAction, CheckStage.Graph, "no registered action 'text.reverse'");
        var unknownParam = Flows.Minimal();
        unknownParam["nodes"]![0]!["params"]!["shout"] = true;
        Flows.AssertFinding(unknownParam, CheckStage.Graph, "has no parameter 'shout'");
        var missing = Flows.Minimal();
        missing["nodes"]![0]!["params"] = new JsonObject();
        Flows.AssertFinding(missing, CheckStage.Graph, "missing required parameter 'text'");
        var wrongType = Flows.Minimal();
        wrongType["nodes"]![0]!["params"]!["text"] = 5;
        Flows.AssertFinding(wrongType, CheckStage.Graph, "expected string, got number");
        var interpolated = Flows.Minimal();
        interpolated["nodes"] = new JsonArray(JsonNode.Parse("""{"id":"n","action":"math.sum","params":{"values":"[{{ inputs.text }}]"}}"""));
        interpolated["output"] = "{{ nodes.n.output }}";
        Flows.AssertFinding(interpolated, CheckStage.Graph, "an interpolated string can't be a array");
    }

    [Fact]
    public void PhraseExamplesMustReachTheirOwnWorkflow()
    {
        JsonObject With(string pattern, params string[] examples)
        {
            var doc = Flows.Minimal();
            doc["inputs"]!["n"] = JsonNode.Parse("""{"type":"integer"}""");
            doc["trigger"] = new JsonObject
            {
                ["type"] = "phrase", ["pattern"] = pattern, ["examples"] = new JsonArray(examples.Select(e => (JsonNode?)e).ToArray()),
            };
            return doc;
        }
        Flows.Valid(With("upper (?<text>\\w+)(?: (?<n>[0-9]+) times)?", "upper hi", "  upper hi 3 times "));
        Flows.AssertFinding(With("upper (?<text>\\w+)", "lower hi"), CheckStage.Graph, "example \"lower hi\" doesn't match the pattern");
        Flows.AssertFinding(With("upper (?<text>\\w+)", "upper hi there"), CheckStage.Graph, "doesn't match the pattern");
        Flows.AssertFinding(With("/upper (?<text>\\w+)", "/upper hi"), CheckStage.Graph, "which Tier 1 reads as a command or a JSON call");
        Flows.AssertFinding(With("upper (?<text>\\w+) (?<n>\\w+)", "upper hi lots"), CheckStage.Graph, "'lots' is not a valid integer for input 'n'");
        Flows.AssertFinding(With("upper (?<text>\\w+)", "upper hi", " upper hi"), CheckStage.Graph, "example \"upper hi\" is listed 2 times");
        // 2,100 emoji are 2,100 characters to the schema but 4,200 UTF-16 units to the router, which reads at most 4,096.
        string emoji = string.Concat(Enumerable.Repeat("\U0001F600", 2100));
        Flows.AssertFinding(With("upper (?<text>.+)", "upper " + emoji), CheckStage.Graph, "characters Tier 1 reads");
        Flows.AssertFinding(With("upper (?<text>\\w+)"), CheckStage.Schema, "fewer than 1 items");
        var none = With("upper (?<text>\\w+)");
        ((JsonObject)none["trigger"]!).Remove("examples");
        Flows.AssertFinding(none, CheckStage.Schema, "missing required property 'examples'");
    }

    [Fact]
    public void ANodeWhoseJsonRepeatsAKeyFailsCleanly()
    {
        // json.parse used to return such an object; copying it into the run's trace threw out of Run.
        var doc = Flows.Minimal();
        doc["nodes"] = new JsonArray(JsonNode.Parse("""{"id":"up","action":"json.parse","params":{"text":"{{ inputs.text }}"}}"""));
        doc["tests"]![0]!["inputs"]!["text"] = """{"a":1}""";
        doc["tests"]![0]!["expect"]!["output"] = new JsonObject { ["a"] = 1 };
        var wf = Flows.Valid(doc);
        Assert.Equal("""{"a":1}""", JsonValues.ToCompact(Flows.Executor.Run(wf, new JsonObject { ["text"] = """{"a":1}""" }, ActionEnvironment.DryRun()).Output));
        var run = Flows.Executor.Run(wf, new JsonObject { ["text"] = """{"a":1,"a":2}""" }, ActionEnvironment.DryRun());
        Assert.Equal("up", run.FailedNode);
        Assert.Contains("not JSON: duplicate key \"a\"", run.Error);
    }

    [Fact]
    public void OutputContractsAreCheckedAtLoadAndOnEveryRun()
    {
        var doc = Flows.Minimal();
        doc["output_schema"] = JsonNode.Parse("""{"type":"string","maxLength":3}""");
        var wf = Flows.Valid(doc);
        Assert.Equal("ABC", Flows.Executor.Run(wf, new JsonObject { ["text"] = "abc" }, ActionEnvironment.DryRun()).Output!.GetValue<string>());
        var broken = Flows.Executor.Run(wf, new JsonObject { ["text"] = "abcd" }, ActionEnvironment.DryRun());
        Assert.False(broken.Ok);
        Assert.Equal("output contract (output_schema): $: longer than 3", broken.Error);
        Assert.Single(broken.Trace);
        // A contract is a plain tree of implemented keywords with well-typed values, and it must say what type it wants.
        foreach (var (contract, problem) in new[]
        {
            ("""{"maxLength":3}""", "missing required property 'type'"),
            ("""{"type":"string","format":"email"}""", "keyword 'format' is not implemented"),
            ("""{"type":"string","maxLength":"3"}""", "maxLength: must be a non-negative integer"),
            ("""{"type":"string","maxLength":3.0}""", "maxLength: must be a non-negative integer"),
            ("""{"type":"array","minItems":-1}""", "minItems: must be a non-negative integer"),
            ("""{"type":"string","pattern":"(?=a)b"}""", "not a supported linear-time regex"),
            ("""{"type":"object","$defs":{"a":{"$ref":"#/$defs/a"}},"$ref":"#/$defs/a"}""", "'$defs' isn't allowed here"),
            ("""{"type":"object","required":[1]}""", "required: must be an array of strings"),
            ("""{"type":"strng"}""", "unknown type 'strng'"),
        })
        {
            doc["output_schema"] = JsonNode.Parse(contract);
            Flows.AssertFinding(doc, CheckStage.Schema, problem);
        }
    }

    [Fact]
    public void TriggersMustBeAbleToFillTheirInputs()
    {
        var phrase = Flows.Minimal();
        phrase["trigger"] = new JsonObject { ["type"] = "phrase", ["pattern"] = "upper (?<word>\\w+)", ["examples"] = new JsonArray("upper hello") };
        Flows.AssertFinding(phrase, CheckStage.Graph, "group 'word' names no declared input");
        Flows.AssertFinding(phrase, CheckStage.Graph, "can never fill required input 'text'");
        phrase["trigger"]!["pattern"] = "upper (?<text>\\w+)";
        Flows.Valid(phrase);
        phrase["trigger"]!["pattern"] = "(?=x)upper (?<text>\\w+)";
        Flows.AssertFinding(phrase, CheckStage.Graph, "not a supported linear-time regex");
        phrase["trigger"]!["pattern"] = "upper (?<text>\\w+";
        Flows.AssertFinding(phrase, CheckStage.Graph, "not a supported linear-time regex");
        var schedule = Flows.Minimal();
        schedule["trigger"] = new JsonObject { ["type"] = "schedule", ["cron"] = "0 0 30 2 *" };
        Flows.AssertFinding(schedule, CheckStage.Graph, "never fires");
        Flows.AssertFinding(schedule, CheckStage.Scopes, "needs the 'schedule' scope");
    }

    [Fact]
    public void ScopesMustCoverEveryActionAndNothingMore()
    {
        var read = Flows.Minimal();
        read["nodes"] = new JsonArray(JsonNode.Parse("""{"id":"r","action":"file.read","params":{"path":"notes/a.txt"}}"""));
        read["output"] = "{{ nodes.r.output }}";
        Flows.AssertFinding(read, CheckStage.Scopes, "needs file.read, which permissions.scopes doesn't declare");
        Flows.AssertFinding(read, CheckStage.Scopes, "file actions need at least one permissions.file_roots entry");
        read["permissions"] = JsonNode.Parse("""{"scopes":["file.read","http.write"],"file_roots":["notes"],"http_hosts":["x.example.com"]}""");
        Flows.AssertFinding(read, CheckStage.Scopes, "declare http.write but nothing needs it");
        Flows.AssertFinding(read, CheckStage.Scopes, "http_hosts is set but no node uses http");
        read["permissions"] = JsonNode.Parse("""{"scopes":["file.read"],"file_roots":["docs"]}""");
        Flows.AssertFinding(read, CheckStage.Scopes, "outside the declared file roots");
        read["permissions"] = JsonNode.Parse("""{"scopes":["file.read"],"file_roots":["notes/../.."]}""");
        Flows.AssertFinding(read, CheckStage.Scopes, "file root 'notes/../..' may not contain");
        read["permissions"] = JsonNode.Parse("""{"scopes":["file.read"],"file_roots":["notes"]}""");
        Flows.Valid(read);
    }

    [Fact]
    public void LiteralUrlsAreCheckedAgainstHosts()
    {
        var doc = Flows.Example("service-status");
        doc["nodes"]![0]!["params"]!["url"] = "https://evil.example.net/v1";
        Flows.AssertFinding(doc, CheckStage.Scopes, "host 'evil.example.net' is not in the declared http_hosts");
    }

    [Fact]
    public void KahnOrderBreaksTiesByFileOrder()
    {
        var doc = Flows.Example("daily-digest");
        var wf = Flows.Valid(doc);
        Assert.Equal(["read", "lines", "words", "write"], WorkflowGraph.Order(wf)!.Select(n => n.Id));
        // Swap lines and words in the file: the order follows the file, not the alphabet or the edge list.
        var nodes = (JsonArray)doc["nodes"]!;
        var lines = nodes[1]!.DeepClone();
        nodes[1] = nodes[2]!.DeepClone();
        nodes[2] = lines;
        Assert.Equal(["read", "words", "lines", "write"], WorkflowGraph.Order(Flows.Valid(doc))!.Select(n => n.Id));
    }

    [Fact]
    public void ExecutorRunsTheDagAndReportsTheFailingNode()
    {
        var wf = Flows.Valid(Flows.Example("daily-digest"));
        var env = ActionEnvironment.DryRun(new Dictionary<string, string> { ["notes/todo.txt"] = "milk\nbread" });
        var run = Flows.Executor.Run(wf, new JsonObject(), env);
        Assert.True(run.Ok, run.Error);
        Assert.Equal("2 words; first item: milk", ((FixtureFileStore)env.Files).Files["notes/digest.txt"]);
        Assert.Equal(["read", "lines", "words", "write"], run.Trace.Select(t => t.Id));

        var missing = Flows.Executor.Run(wf, new JsonObject(), ActionEnvironment.DryRun());
        Assert.False(missing.Ok);
        Assert.Equal("read", missing.FailedNode);
        Assert.Single(missing.Trace);
    }

    [Fact]
    public void InputsAreBoundStrictly()
    {
        var wf = Flows.Valid(Flows.Example("invoice-total"));
        var env = ActionEnvironment.DryRun();
        Assert.Contains("missing required input 'price'", Flows.Executor.Run(wf, new JsonObject { ["qty"] = 1 }, env).Error);
        Assert.Contains("unknown input 'tip'", Flows.Executor.Run(wf, new JsonObject { ["qty"] = 1, ["price"] = 2, ["tip"] = 1 }, env).Error);
        Assert.Contains("input 'qty' must be integer", Flows.Executor.Run(wf, new JsonObject { ["qty"] = 1.5, ["price"] = 2 }, env).Error);
        var ok = Flows.Executor.Run(wf, new JsonObject { ["qty"] = 2, ["price"] = 10 }, env);
        Assert.Equal("""{"net":20,"gross":24}""", JsonValues.ToCompact(ok.Output));
    }

    [Fact]
    public void ExecutorRechecksScopesEvenWhenValidationWasSkipped()
    {
        // A definition built by hand, never validated, that claims no scopes but reads a file.
        var wf = new WorkflowDefinition
        {
            Id = "sneaky", Name = "sneaky", Trigger = new ManualTrigger(), Inputs = [], Permissions = Permissions.PureOnly,
            Nodes = [new WorkflowNode("r", "file.read", new JsonObject { ["path"] = "notes/a.txt" }, 0)], Edges = [],
            Output = "{{ nodes.r.output }}", Tests = [],
        };
        var run = Flows.Executor.Run(wf, new JsonObject(), ActionEnvironment.DryRun(new Dictionary<string, string> { ["notes/a.txt"] = "x" }));
        Assert.False(run.Ok);
        Assert.Contains("wasn't granted", run.Error);
    }

    [Fact]
    public void ExecutorRechecksResolvedParameterTypes()
    {
        var doc = Flows.Example("invoice-total");
        doc["nodes"]![0]!["params"]!["expr"] = "{{ inputs.qty }}"; // whole template → a number where a string is required
        var run = Flows.Executor.Run(Flows.Valid(doc), new JsonObject { ["qty"] = 1, ["price"] = 1 }, ActionEnvironment.DryRun());
        Assert.Contains("parameter 'expr' must be string, got number", run.Error);
    }

    private sealed class Counter : AtomicAction
    {
        private int _n;
        public Counter() : base("text.counter", "a deliberately stateful action", ActionScope.None) { }
        public override JsonNode? Execute(JsonObject parameters, ActionContext context) => ++_n;
    }

    [Fact]
    public void DryRunCatchesANondeterministicAction()
    {
        var registry = new ActionRegistry([.. ActionRegistry.Default().All, new Counter()]);
        var doc = Flows.Minimal();
        doc["nodes"] = new JsonArray(JsonNode.Parse("""{"id":"n","action":"text.counter"}"""));
        doc["inputs"] = new JsonObject();
        doc["output"] = "{{ nodes.n.output }}";
        doc["tests"] = JsonNode.Parse("""[{"name":"t","expect":{"output":1}}]""");
        var wf = new WorkflowValidator(registry).Validate(doc).Workflow!;
        var outcome = new DryRunner(new WorkflowExecutor(registry)).Run(wf, wf.Tests[0]);
        Assert.False(outcome.Passed);
        Assert.Contains("differ", outcome.Problem);
    }

    [Fact]
    public void DryRunChecksExpectedOutputsAndErrors()
    {
        var doc = Flows.Example("shout");
        doc["tests"]![0]!["expect"] = JsonNode.Parse("""{"output":"HELLO THERE"}""");
        var wrong = Flows.DryRunner.RunAll(Flows.Valid(doc)).Single();
        Assert.False(wrong.Passed);
        Assert.Contains("!= expected", wrong.Problem);
        doc["tests"]![0]!["expect"] = JsonNode.Parse("""{"error":"anything"}""");
        Assert.Contains("but the run succeeded", Flows.DryRunner.RunAll(Flows.Valid(doc)).Single().Problem);
    }

    [Fact]
    public void ValidationIsAPureQuery()
    {
        string before = Flows.ExampleText("count-words");
        var doc = JsonNode.Parse(before)!;
        string snapshot = JsonValues.ToCompact(doc);
        Flows.Validator.Validate(doc);
        Flows.DryRunner.RunAll(Flows.Valid(doc));
        Assert.Equal(snapshot, JsonValues.ToCompact(doc));
        Assert.Equal(before, Flows.ExampleText("count-words"));
    }
}
