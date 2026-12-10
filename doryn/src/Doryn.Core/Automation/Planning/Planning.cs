using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Workflows;
using Doryn.Model;

namespace Doryn.Automation.Planning;

/// <summary>Tier 2's typed output (schemas/action-plan.schema.json).</summary>
public abstract record ActionPlan
{
    /// <summary>A schema-valid plan, or the schema's complaints.</summary>
    public static ActionPlan? Parse(JsonNode? json, out IReadOnlyList<string> problems)
    {
        problems = MiniJsonSchema.ActionPlan.Validate(json);
        if (problems.Count > 0) return null;
        var o = (JsonObject)json!;
        return o["kind"]!.GetValue<string>() switch
        {
            "reply" => new ReplyPlan(o["text"]!.GetValue<string>()),
            "actions" => new ActionsPlan(((JsonArray)o["steps"]!).Select((s, i) => new PlanStep(
                s!["id"]?.GetValue<string>() ?? $"s{i + 1}", s["action"]!.GetValue<string>(),
                s["params"] is JsonObject p ? (JsonObject)p.DeepClone() : new JsonObject())).ToList()),
            _ => new WorkflowPlan((JsonObject)o["workflow"]!.DeepClone()),
        };
    }
}

public sealed record ReplyPlan(string Text) : ActionPlan;

public sealed record PlanStep(string Id, string Action, JsonObject Params);

public sealed record ActionsPlan(IReadOnlyList<PlanStep> Steps) : ActionPlan;

public sealed record WorkflowPlan(JsonObject Document) : ActionPlan;

public sealed record PlanResult(ActionPlan? Plan, string RawText, string? Problem, GenerationResult? Generation);

/// <summary>Tier 2: turns a request Tier 1 didn't match into an <see cref="ActionPlan"/>.</summary>
public interface IPlanner
{
    PlanResult Plan(string request);
}

/// <summary>
/// The recurrent model in plan mode: latent thought steps, then one grammar-masked JSON object, checked against the
/// ActionPlan schema. The JSON is always well-formed; whether it is a sensible plan depends entirely on training.
/// </summary>
public sealed class LatentPlanner(Generator generator, int maxNewTokens = 256, int? maxThoughtSteps = null) : IPlanner
{
    public PlanResult Plan(string request)
    {
        var result = generator.Generate(new GenerationRequest
        {
            Prompt = request, Mode = GenerationMode.Plan, MaxNewTokens = maxNewTokens, MaxThoughtSteps = maxThoughtSteps,
        });
        if (result.JsonError is { } refused) return new PlanResult(null, result.Text, $"not JSON: {refused}", result);
        if (result.Json is null) return new PlanResult(null, result.Text, $"no JSON object (stopped: {result.Stop})", result);
        var plan = ActionPlan.Parse(result.Json, out var problems);
        return new PlanResult(plan, result.Text, plan is null ? "not an ActionPlan: " + string.Join("; ", problems.Take(3)) : null, result);
    }
}

/// <summary>A planner that returns fixed plans by exact request; for tests and for scripted demos.</summary>
public sealed class ScriptedPlanner(IReadOnlyDictionary<string, string> plans) : IPlanner
{
    public PlanResult Plan(string request)
    {
        if (!plans.TryGetValue(request.Trim(), out var json)) return new PlanResult(null, "", "no scripted plan", null);
        JsonNode? document;
        try { document = JsonValues.Parse(json); }
        catch (JsonException e) { return new PlanResult(null, json, $"not JSON: {e.Message}", null); }
        var plan = ActionPlan.Parse(document, out var problems);
        return new PlanResult(plan, json, plan is null ? string.Join("; ", problems) : null, null);
    }
}

/// <summary>
/// Ad-hoc chains: steps become a manual workflow with edges i → i+1 and no permissions, so only scope-free actions
/// can pass the scope stage. They go through the same validator and executor as any workflow.
/// </summary>
public static class AdHocChain
{
    public const string Id = "ad-hoc";

    public static WorkflowDefinition Build(IReadOnlyList<PlanStep> steps) => new()
    {
        Id = Id,
        Name = "ad-hoc chain",
        Trigger = new ManualTrigger(),
        Inputs = [],
        Permissions = Permissions.PureOnly,
        Nodes = steps.Select((s, i) => new WorkflowNode(s.Id, s.Action, (JsonObject)s.Params.DeepClone(), i)).ToList(),
        Edges = steps.Zip(steps.Skip(1)).Select(p => new WorkflowEdge(p.First.Id, p.Second.Id)).ToList(),
        Output = $"{{{{ nodes.{steps[^1].Id}.output }}}}",
        Tests = [],
        Author = "doryn",
    };

    /// <summary>Static checks (graph and scopes); empty when the chain may run.</summary>
    public static IReadOnlyList<Finding> Check(WorkflowValidator validator, WorkflowDefinition chain) =>
        [.. validator.CheckGraph(chain), .. validator.CheckScopes(chain)];
}

/// <summary>
/// Tier 3: a successful ad-hoc chain becomes a draft workflow whose trigger is the exact request (also its one
/// example) and whose one dry-run test is the observed run, marked <c>"origin": "observed"</c> (the clock pinned to the
/// run's time). A recorded output proves only that the chain reproduces, so the draft can't be verified until someone
/// adds an authored test, and can't be activated without an output_schema, an authored negative test and a named
/// approval (SPEC §4.4, B-3). Drafts never run until they pass promotion.
/// </summary>
public sealed partial class Crystallizer(WorkflowStore store)
{
    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonSlug();

    /// <summary>A stable id: a slug of the request plus 8 hex digits of its SHA-256.</summary>
    public static string IdFor(string request)
    {
        string slug = NonSlug().Replace(request.ToLowerInvariant(), "-").Trim('-');
        if (slug.Length == 0 || !char.IsAsciiLetterLower(slug[0])) slug = "skill-" + slug;
        slug = slug.Length > 40 ? slug[..40].TrimEnd('-') : slug;
        return slug + "-" + PromotionGate.Sha256Hex(Encoding.UTF8.GetBytes(request))[..8];
    }

    /// <summary>The draft document (a query: nothing is written).</summary>
    public static JsonObject Draft(string request, IReadOnlyList<PlanStep> steps, JsonNode? observedOutput, DateTimeOffset now) => new()
    {
        ["schema_version"] = 1,
        ["id"] = IdFor(request),
        ["name"] = request.Length <= 120 ? request : request[..117] + "...",
        ["description"] = "Crystallized from an ad-hoc chain that ran successfully. Its one test was recorded from that run, " +
                          "so before promotion add an output_schema and an authored test that expects an error, then " +
                          "activate with --approve <name>.",
        ["trigger"] = new JsonObject
        {
            ["type"] = "phrase", ["pattern"] = Regex.Escape(request.Trim()), ["examples"] = new JsonArray(request.Trim()),
        },
        ["permissions"] = new JsonObject { ["scopes"] = new JsonArray() },
        ["nodes"] = new JsonArray(steps.Select(s => (JsonNode?)new JsonObject
        {
            ["id"] = s.Id, ["action"] = s.Action, ["params"] = s.Params.DeepClone(),
        }).ToArray()),
        ["edges"] = new JsonArray(steps.Zip(steps.Skip(1)).Select(p => (JsonNode?)new JsonObject
        {
            ["from"] = p.First.Id, ["to"] = p.Second.Id,
        }).ToArray()),
        ["output"] = $"{{{{ nodes.{steps[^1].Id}.output }}}}",
        ["tests"] = new JsonArray(new JsonObject
        {
            ["name"] = "recorded run",
            ["origin"] = "observed",
            ["fixtures"] = new JsonObject { ["now"] = now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'") },
            ["expect"] = new JsonObject { ["output"] = JsonValues.Clone(observedOutput) },
        }),
        ["provenance"] = new JsonObject
        {
            ["author"] = "doryn", ["created"] = PromotionGate.Timestamp(now), ["source"] = "tier 3 crystallization of: " + request,
        },
    };

    /// <summary>Writes the draft unless one with that id exists. Returns the id, or null when it already existed.</summary>
    public string? Write(JsonObject draft)
    {
        string id = draft["id"]!.GetValue<string>();
        if (store.Exists(WorkflowStage.Draft, id)) return null;
        store.WriteDocument(WorkflowStage.Draft, id, Encoding.UTF8.GetBytes(JsonValues.ToIndented(draft) + "\n"));
        return id;
    }
}
