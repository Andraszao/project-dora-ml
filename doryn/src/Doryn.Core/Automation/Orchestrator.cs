using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Automation.Routing;
using Doryn.Automation.Workflows;

namespace Doryn.Automation;

/// <summary>What one request produced, and which tier produced it.</summary>
public sealed record OrchestratorReply
{
    public required int Tier { get; init; }
    public required string Route { get; init; }
    public required bool Ok { get; init; }
    public JsonNode? Output { get; init; }
    public string? Error { get; init; }
    public IReadOnlyList<NodeRun>? Trace { get; init; }
    public string? PlanText { get; init; }
    public string? DraftId { get; init; }

    public JsonObject ToJson() => new()
    {
        ["tier"] = Tier, ["route"] = Route, ["ok"] = Ok, ["output"] = JsonValues.Clone(Output), ["error"] = Error,
        ["plan"] = PlanText, ["draft"] = DraftId,
    };
}

/// <summary>
/// One request through the tiers: Tier 1 (<see cref="DeterministicRouter"/>) runs matches directly; otherwise Tier 2
/// (an <see cref="IPlanner"/>) may answer, run a scope-free chain, or propose a workflow draft; Tier 3 crystallizes a
/// successful chain into a draft. Nothing is kept between requests except files the store or a workflow writes.
/// </summary>
public sealed class Orchestrator(
    DeterministicRouter router, WorkflowValidator validator, WorkflowExecutor executor, ActionEnvironment live,
    IPlanner? planner = null, WorkflowStore? store = null, bool crystallize = true)
{
    public DeterministicRouter Router => router;

    public OrchestratorReply Handle(string request)
    {
        var decision = router.Route(request);
        return decision.Kind switch
        {
            RouteKind.None => planner is null ? NoRoute() : Tier2(request),
            RouteKind.Invalid => new OrchestratorReply { Tier = 1, Route = decision.Rule, Ok = false, Error = decision.Problem },
            RouteKind.Help => new OrchestratorReply { Tier = 1, Route = "help", Ok = true, Output = Help() },
            RouteKind.Action => RunChain(1, decision.Rule, [new PlanStep("a", decision.Target, decision.Arguments)], [], null),
            _ => RunWorkflow(decision),
        };
    }

    private static OrchestratorReply NoRoute() => new()
    {
        Tier = 1, Route = "none", Ok = false, Error = "no Tier 1 route matched, and no Tier 2 planner is loaded",
    };

    private OrchestratorReply RunWorkflow(RouteDecision decision)
    {
        var wf = router.Active[decision.Target];
        var run = executor.Run(wf, decision.Arguments, live);
        return new OrchestratorReply
        {
            Tier = 1, Route = $"{decision.Rule}:{wf.Id}", Ok = run.Ok, Output = run.Output, Error = run.Error, Trace = run.Trace,
        };
    }

    /// <summary>
    /// Runs an ad-hoc chain. <paramref name="inputs"/> are the registers its plan reads (PATHWAY_NEXT §2.6): declared
    /// with their types and bound to their values, never converted. Tier 1's chains have none. <paramref name="view"/> is
    /// the request view Tier 2's plan was made from, which the register checks read (a view-2 list, SPEC §6.1a).
    /// </summary>
    private OrchestratorReply RunChain(int tier, string route, IReadOnlyList<PlanStep> steps,
                                       IReadOnlyList<(string Name, string Type, JsonNode Value)> inputs, string? planText, string? crystallizeAs = null,
                                       RequestView? view = null)
    {
        var chain = AdHocChain.Build(steps, inputs);
        var findings = AdHocChain.Check(validator, chain, view);
        if (findings.Count > 0)
            return new OrchestratorReply { Tier = tier, Route = route, Ok = false, Error = string.Join("; ", findings), PlanText = planText };
        var now = TruncateToSeconds(live.Clock.Now);
        var run = executor.Run(chain, AdHocChain.Values(inputs), live with { Clock = new FixedClock(now) });
        string? draft = run.Ok && crystallize && crystallizeAs is not null && store is not null ? Crystallize(crystallizeAs, steps, inputs, run.Output, now) : null;
        return new OrchestratorReply
        {
            Tier = tier, Route = route, Ok = run.Ok, Output = run.Output, Error = run.Error, Trace = run.Trace, PlanText = planText, DraftId = draft,
        };
    }

    private OrchestratorReply Tier2(string request)
    {
        var result = planner!.Plan(request);
        switch (result.Plan)
        {
            case null:
                return new OrchestratorReply { Tier = 2, Route = "plan", Ok = false, Error = result.Problem, PlanText = result.RawText };
            case ReplyPlan reply:
                return new OrchestratorReply { Tier = 2, Route = "plan:reply", Ok = true, Output = reply.Text, PlanText = result.RawText };
            case ActionsPlan actions:
                var (inputs, problem) = AdHocChain.Inputs(actions.Steps, result.View);
                if (inputs is null)
                    return new OrchestratorReply { Tier = 2, Route = "plan:actions", Ok = false, Error = problem, PlanText = result.RawText };
                return RunChain(2, "plan:actions", actions.Steps, inputs, result.RawText, crystallizeAs: request.Trim(), view: result.View);
            case WorkflowPlan proposal:
                return ProposeDraft(proposal, result.RawText);
            default:
                throw new InvalidOperationException("unknown plan kind");
        }
    }

    /// <summary>
    /// A proposed workflow is written to draft/ (never run) if it passes the static stages, the id is free, and it
    /// doesn't claim a human author: the activation policy for machine-authored workflows keys on that field.
    /// </summary>
    private OrchestratorReply ProposeDraft(WorkflowPlan proposal, string planText)
    {
        var doc = (JsonObject)proposal.Document.DeepClone();
        var report = validator.Validate(doc);
        string? problem = !report.Ok ? string.Join("; ", report.Findings)
            : report.Workflow!.Author == "human" ? "a Tier 2 proposal can't claim provenance.author \"human\""
            : store is null ? "no workflow store is configured"
            : store.Exists(WorkflowStage.Draft, report.Workflow!.Id) ? $"a draft '{report.Workflow.Id}' already exists" : null;
        if (problem is not null) return new OrchestratorReply { Tier = 2, Route = "plan:workflow", Ok = false, Error = problem, PlanText = planText };
        store!.WriteDocument(WorkflowStage.Draft, report.Workflow!.Id, System.Text.Encoding.UTF8.GetBytes(JsonValues.ToIndented(doc) + "\n"));
        return new OrchestratorReply
        {
            Tier = 2, Route = "plan:workflow", Ok = true, Output = $"draft '{report.Workflow.Id}' written; verify and activate it to use it",
            PlanText = planText, DraftId = report.Workflow.Id,
        };
    }

    private string? Crystallize(string request, IReadOnlyList<PlanStep> steps, IReadOnlyList<(string Name, string Type, JsonNode Value)> inputs,
                                JsonNode? output, DateTimeOffset now)
    {
        var draft = Crystallizer.Draft(request, steps, inputs, output, now);
        if (!validator.Validate(draft).Ok) return null;
        return new Crystallizer(store!).Write(draft);
    }

    private JsonNode Help() => new JsonObject
    {
        ["commands"] = new JsonArray("/math <expr>", "/action <name> {params}", "/run <workflow> {inputs}", "/help"),
        ["ad_hoc_actions"] = new JsonArray(executor.Registry.All.Where(a => a.Scope == ActionScope.None).Select(a => (JsonNode?)$"{a.Name}@{a.Version}").ToArray()),
        ["active_workflows"] = new JsonArray(router.Active.Keys.Select(k => (JsonNode?)k).ToArray()),
    };

    private static DateTimeOffset TruncateToSeconds(DateTimeOffset t) =>
        new(t.UtcDateTime.Ticks - t.UtcDateTime.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
}
