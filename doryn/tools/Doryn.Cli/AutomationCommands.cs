using System.Text.Json;
using System.Text.Json.Nodes;
using Doryn.Automation;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Routing;
using Doryn.Automation.Workflows;

namespace Doryn.Cli;

/// <summary>route, run and the workflow lifecycle.</summary>
public static class AutomationCommands
{
    public static int Route(Args args, TextWriter o)
    {
        args.Expect(1, 1, Runtime.Options);
        using var rt = Runtime.From(args);
        var (orchestrator, active) = rt.Orchestrate();
        Cli.WriteJson(o, DecisionJson(orchestrator.Router.Route(args.Positional[0]), active));
        return 0;
    }

    public static int RunRequest(Args args, TextWriter o)
    {
        args.Expect(1, 1, Runtime.Options);
        using var rt = Runtime.From(args);
        var (orchestrator, active) = rt.Orchestrate();
        var reply = orchestrator.Handle(args.Positional[0]);
        var json = reply.ToJson();
        if (active.Refused.Count > 0) json["refused_workflows"] = RefusedJson(active);
        Cli.WriteJson(o, json);
        return reply.Ok ? 0 : 1;
    }

    public static int Workflow(Args args, TextWriter o)
    {
        if (args.Positional.Count == 0) throw new UsageException("workflow needs a subcommand: list, validate, verify, activate, run");
        return args.Positional[0] switch
        {
            "list" => List(args.Expect(1, 1, "store"), o),
            "validate" => Validate(args.Expect(2, 2, Runtime.Options), o),
            "verify" => Verify(args.Expect(2, 2, "store"), o),
            "activate" => Activate(args.Expect(2, 2, "store", "approve"), o),
            "run" => RunWorkflow(args.Expect(2, 2, [.. Runtime.Options, "inputs"]), o),
            var s => throw new UsageException($"unknown workflow subcommand '{s}'" + Suggest.DidYouMean(s, Subcommands)),
        };
    }

    private static readonly string[] Subcommands = ["list", "validate", "verify", "activate", "run"];

    /// <summary>B-9: the live registry as a table, as JSON, or checked against a document's generated table.</summary>
    public static int Registry(Args args, TextWriter o)
    {
        args.Expect(0, 0, "json", "markdown", "check");
        var registry = ActionRegistry.Default();
        if ((args.Has("json") ? 1 : 0) + (args.Has("markdown") ? 1 : 0) + (args.Has("check") ? 1 : 0) > 1)
            throw new UsageException("registry takes one of --json, --markdown, --check FILE");
        if (args.Option("check") is { } file)
        {
            if (RegistryDocs.Check(File.ReadAllText(file), registry) is { } problem)
            {
                o.WriteLine($"{file}: {problem}");
                return 1;
            }
            o.WriteLine($"{file}: the action table matches the {registry.All.Count()} registered actions");
            return 0;
        }
        if (args.Has("json")) Cli.WriteJson(o, RegistryDocs.Json(registry));
        else o.Write(RegistryDocs.Markdown(registry));
        return 0;
    }

    private static int List(Args args, TextWriter o)
    {
        using var rt = Runtime.From(args);
        var result = new JsonObject();
        foreach (var stage in Enum.GetValues<WorkflowStage>())
            result[stage.ToString().ToLowerInvariant()] = new JsonArray(rt.Store.List(stage).Select(id => (JsonNode?)id).ToArray());
        var active = rt.Gate.LoadActive();
        if (active.Refused.Count > 0) result["refused"] = RefusedJson(active);
        Cli.WriteJson(o, result);
        return 0;
    }

    /// <summary>All four checks on a file anywhere on disk; its id is its file name. Nothing is written.</summary>
    private static int Validate(Args args, TextWriter o)
    {
        string path = args.Positional[1];
        using var rt = Runtime.From(args);
        string id = Path.GetFileNameWithoutExtension(path);
        var report = rt.Gate.Check(id, File.ReadAllBytes(path));
        Cli.WriteJson(o, ReportJson(report));
        return report.Ok ? 0 : 1;
    }

    private static int Verify(Args args, TextWriter o)
    {
        using var rt = Runtime.From(args);
        var report = rt.Gate.Verify(args.Positional[1]);
        Cli.WriteJson(o, ReportJson(report));
        return report.Ok ? 0 : 1;
    }

    private static int Activate(Args args, TextWriter o)
    {
        using var rt = Runtime.From(args);
        var report = rt.Gate.Activate(args.Positional[1], args.Option("approve"));
        Cli.WriteJson(o, ReportJson(report));
        return report.Ok ? 0 : 1;
    }

    private static int RunWorkflow(Args args, TextWriter o)
    {
        using var rt = Runtime.From(args);
        string id = args.Positional[1];
        var active = rt.Gate.LoadActive();
        var wf = active.Loaded.FirstOrDefault(w => w.Id == id);
        if (wf is null)
        {
            var refused = active.Refused.FirstOrDefault(r => r.Id == id);
            Cli.WriteJson(o, new JsonObject
            {
                ["ok"] = false, ["error"] = refused.Id is null ? $"no active workflow '{id}'" : $"'{id}' is refused: {refused.Reason}",
            });
            return 1;
        }
        JsonObject inputs;
        try { inputs = JsonValues.Parse(args.Option("inputs", "{}")) as JsonObject ?? throw new UsageException("--inputs must be a JSON object"); }
        catch (JsonException e) { throw new UsageException($"--inputs is not JSON: {e.Message}"); }
        var run = rt.Executor.Run(wf, inputs, rt.Live);
        Cli.WriteJson(o, new JsonObject
        {
            ["ok"] = run.Ok, ["output"] = JsonValues.Clone(run.Output), ["error"] = run.Error, ["failed_node"] = run.FailedNode,
            ["trace"] = new JsonArray(run.Trace.Select(n => (JsonNode?)new JsonObject
            {
                ["id"] = n.Id, ["action"] = n.Action, ["error"] = n.Error,
            }).ToArray()),
        });
        return run.Ok ? 0 : 1;
    }

    public static JsonObject DecisionJson(RouteDecision d, ActiveSet active) => new()
    {
        ["kind"] = d.Kind.ToString().ToLowerInvariant(), ["rule"] = d.Rule, ["target"] = d.Target,
        ["arguments"] = JsonValues.Clone(d.Arguments), ["problem"] = d.Problem,
        ["active_workflows"] = active.Loaded.Count,
    };

    public static JsonObject ReportJson(PromotionReport r) => new()
    {
        ["id"] = r.Id, ["ok"] = r.Ok, ["sha256"] = r.Sha256,
        ["findings"] = new JsonArray(r.Findings.Select(f => (JsonNode?)f.ToString()).ToArray()),
        ["warnings"] = new JsonArray(r.Warnings.Select(f => (JsonNode?)f.ToString()).ToArray()),
        ["tests"] = new JsonArray(r.Tests.Select(t => (JsonNode?)new JsonObject
        {
            ["name"] = t.Name, ["passed"] = t.Passed, ["problem"] = t.Problem,
        }).ToArray()),
    };

    private static JsonArray RefusedJson(ActiveSet active) =>
        new(active.Refused.Select(r => (JsonNode?)new JsonObject { ["id"] = r.Id, ["reason"] = r.Reason }).ToArray());
}
