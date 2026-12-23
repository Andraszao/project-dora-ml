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

/// <summary>A plan and the request view it was made from (PATHWAY_NEXT §2.6): view 1's registers are the chain's inputs.</summary>
public sealed record PlanResult(ActionPlan? Plan, string RawText, string? Problem, GenerationResult? Generation, RequestView? View = null);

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
        GenerationResult result;
        try
        {
            result = generator.Generate(new GenerationRequest
            {
                Prompt = request, Mode = GenerationMode.Plan, MaxNewTokens = maxNewTokens, MaxThoughtSteps = maxThoughtSteps,
            });
        }
        catch (RequestRefusedException e) { return new PlanResult(null, "", e.Message, null); }       // view 2: nothing decoded
        if (result.JsonError is { } refused) return new PlanResult(null, result.Text, $"not JSON: {refused}", result, result.View);
        if (result.Json is null) return new PlanResult(null, result.Text, $"no JSON object (stopped: {result.Stop})", result, result.View);
        var plan = ActionPlan.Parse(result.Json, out var problems);
        return new PlanResult(plan, result.Text, plan is null ? "not an ActionPlan: " + string.Join("; ", problems.Take(3)) : null, result, result.View);
    }
}

/// <summary>
/// A planner that returns fixed plans by exact request; for tests and for scripted demos. It reads requests through
/// <paramref name="requestView"/>, as a model with that view would (PATHWAY_NEXT §2.6), and a request the view refuses
/// gets no plan, as a model's decode would.
/// </summary>
public sealed class ScriptedPlanner(IReadOnlyDictionary<string, string> plans, int requestView = RequestView.Raw) : IPlanner
{
    public PlanResult Plan(string request)
    {
        RequestView view;
        try { view = RequestView.Of(request, requestView); }
        catch (RequestRefusedException e) { return new PlanResult(null, "", e.Message, null); }
        if (!plans.TryGetValue(request.Trim(), out var json)) return new PlanResult(null, "", "no scripted plan", null, view);
        JsonNode? document;
        try { document = JsonValues.Parse(json); }
        catch (JsonException e) { return new PlanResult(null, json, $"not JSON: {e.Message}", null, view); }
        var plan = ActionPlan.Parse(document, out var problems);
        return new PlanResult(plan, json, plan is null ? string.Join("; ", problems) : null, null, view);
    }
}

/// <summary>
/// Ad-hoc chains: steps become a manual workflow with edges i → i+1 and no permissions, so only scope-free actions
/// can pass the scope stage. They go through the same validator and executor as any workflow. A chain built from a
/// view-1 request declares one input per register its plan reads (PATHWAY_NEXT §2.6) and runs with their values.
/// </summary>
public static class AdHocChain
{
    public const string Id = "ad-hoc";

    public static WorkflowDefinition Build(IReadOnlyList<PlanStep> steps) => Build(steps, []);

    /// <summary>The chain, declaring <paramref name="inputs"/> (required, no default): the registers its plan reads.</summary>
    public static WorkflowDefinition Build(IReadOnlyList<PlanStep> steps, IReadOnlyList<(string Name, string Type, JsonNode Value)> inputs) => new()
    {
        Id = Id,
        Name = "ad-hoc chain",
        Trigger = new ManualTrigger(),
        Inputs = [.. inputs.Select(i => new InputSpec(i.Name, i.Type, Required: true, Default: null, HasDefault: false))],
        Permissions = Permissions.PureOnly,
        Nodes = steps.Select((s, i) => new WorkflowNode(s.Id, s.Action, (JsonObject)s.Params.DeepClone(), i)).ToList(),
        Edges = steps.Zip(steps.Skip(1)).Select(p => new WorkflowEdge(p.First.Id, p.Second.Id)).ToList(),
        Output = $"{{{{ nodes.{steps[^1].Id}.output }}}}",
        Tests = [],
        Author = "doryn",
    };

    /// <summary>The values a chain built with <paramref name="inputs"/> runs with.</summary>
    public static JsonObject Values(IReadOnlyList<(string Name, string Type, JsonNode Value)> inputs)
    {
        var o = new JsonObject();
        foreach (var (name, _, value) in inputs) o[name] = JsonValues.Clone(value);
        return o;
    }

    /// <summary>
    /// The inputs a plan's chain declares under the request view its model read (PATHWAY_NEXT §2.6): none under view 0,
    /// so a plan that reads an input fails validation there as before registers; otherwise the registers the steps read,
    /// bound by <see cref="RequestView.Bind"/>. Null, with the reason, when the steps read an input the view lacks.
    /// </summary>
    public static (IReadOnlyList<(string Name, string Type, JsonNode Value)>? Inputs, string? Problem) Inputs(IReadOnlyList<PlanStep> steps,
                                                                                                              RequestView? view) =>
        view is { Version: > RequestView.Raw } v ? v.Bind(InputsRead(steps)) : ([], null);

    /// <summary>The input names a plan's steps read, in ordinal order: the registers it uses. A malformed string gives none.</summary>
    public static IReadOnlyList<string> InputsRead(IReadOnlyList<PlanStep> steps)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var s in steps) Collect(s.Params, names);
        return [.. names];

        static void Collect(JsonNode? node, SortedSet<string> names)
        {
            switch (node)
            {
                case JsonObject o:
                    foreach (var (_, v) in o) Collect(v, names);
                    break;
                case JsonArray a:
                    foreach (var v in a) Collect(v, names);
                    break;
                case JsonValue v when JsonValues.TypeOf(v) == "string":
                    try { names.UnionWith(Templates.Split(v.GetValue<string>()).OfType<TemplateRef>().Where(r => r.Root == TemplateRoot.Input).Select(r => r.Name)); }
                    catch (TemplateException) { /* reported by the graph stage */ }
                    break;
            }
        }
    }

    /// <summary>
    /// Static checks (graph, scopes and registers); empty when the chain may run. <paramref name="view"/> is the request
    /// view the plan's model read: under view 2 it tells a list register's input from rule 1's array (SPEC §6.1a).
    /// </summary>
    public static IReadOnlyList<Finding> Check(WorkflowValidator validator, WorkflowDefinition chain, RequestView? view = null) =>
        [.. validator.CheckGraph(chain), .. validator.CheckScopes(chain), .. CheckRegisters(validator.Registry, chain, view)];

    /// <summary>
    /// PATHWAY_NEXT §2.6's rules for a chain's inputs: an input is read only as a whole JSON string value, without a path
    /// (never inside a longer string, which would turn a number or an object into text); a whole input at a parameter
    /// has a declared type that parameter takes (array items and object members are untyped, so take any); and every
    /// declared input is read. A chain without inputs passes as before, except a non-whole input reference. Under
    /// <paramref name="view"/> 2, a list register's input is read only as the whole value of an <c>array</c> parameter,
    /// never where any value goes, as an array item or as an object member (PATHWAY §12, 2026-12-21: "rule 1's arrays
    /// keep their type").
    /// </summary>
    public static IReadOnlyList<Finding> CheckRegisters(ActionRegistry registry, WorkflowDefinition chain, RequestView? view = null)
    {
        var findings = new List<string>();
        var read = new HashSet<string>(StringComparer.Ordinal);
        var lists = new HashSet<string>(view?.Registers.Where(r => r.IsList).Select(r => r.Input) ?? [], StringComparer.Ordinal);
        foreach (var node in chain.Nodes)
        {
            var action = registry.Find(node.Action);
            foreach (var (name, value) in node.Params)
            {
                string where = $"node '{node.Id}'.params.{name}";
                if (WholeInput(value) is { } whole)
                {
                    read.Add(whole.Name);
                    var spec = action?.Parameters.FirstOrDefault(p => p.Name == name);
                    if (spec is not null && lists.Contains(whole.Name) && spec.Type != ParamType.Array)
                        findings.Add($"{where}: input '{whole.Name}' is a list; {node.Action} takes a list only as a whole array parameter, not {spec.Type.ToString().ToLowerInvariant()}");
                    else if (spec is not null && chain.FindInput(whole.Name) is { } input && !Takes(spec.Type, input.Type))
                        findings.Add($"{where}: input '{whole.Name}' is typed {input.Type}; {node.Action} takes {spec.Type.ToString().ToLowerInvariant()} here");
                }
                else Nested(where, value, read, lists, findings);
            }
        }
        foreach (var input in chain.Inputs.Where(i => !read.Contains(i.Name)))
            findings.Add($"input '{input.Name}' is declared and never read");
        return findings.Select(f => new Finding(CheckStage.Graph, f)).ToList();
    }

    /// <summary>A string that is exactly <c>{{ inputs.&lt;name&gt; }}</c> (no path), as a reference; null otherwise.</summary>
    private static TemplateRef? WholeInput(JsonNode? value)
    {
        if (value is not JsonValue v || JsonValues.TypeOf(v) != "string") return null;
        try { return Templates.Split(v.GetValue<string>()) is [TemplateRef { Root: TemplateRoot.Input, Path.Count: 0 } r] ? r : null; }
        catch (TemplateException) { return null; }
    }

    private static void Nested(string where, JsonNode? value, HashSet<string> read, HashSet<string> lists, List<string> findings)
    {
        switch (value)
        {
            case JsonObject o:
                foreach (var (k, v) in o) Member($"{where}.{k}", v, read, lists, findings);
                break;
            case JsonArray a:
                for (int i = 0; i < a.Count; i++) Member($"{where}[{i}]", a[i], read, lists, findings);
                break;
            case JsonValue v when JsonValues.TypeOf(v) == "string":
                IReadOnlyList<object> parts;
                try { parts = Templates.Split(v.GetValue<string>()); }
                catch (TemplateException) { return; }                    // reported by the graph stage
                foreach (var r in parts.OfType<TemplateRef>().Where(r => r.Root == TemplateRoot.Input))
                {
                    read.Add(r.Name);
                    findings.Add(r.Path.Count > 0 && parts.Count == 1
                        ? $"{where}: '{{{{ {r.Text} }}}}' reads a path; an input is read whole"
                        : $"{where}: '{{{{ {r.Text} }}}}' is inside a longer string; an input is read only as a whole string value");
                }
                break;
        }
    }

    /// <summary>An array item or an object member: untyped, so a whole input of any type is fine, except a list (view 2).</summary>
    private static void Member(string where, JsonNode? value, HashSet<string> read, HashSet<string> lists, List<string> findings)
    {
        if (WholeInput(value) is { } whole)
        {
            read.Add(whole.Name);
            if (lists.Contains(whole.Name))
                findings.Add($"{where}: input '{whole.Name}' is a list; a list is read only as a whole array parameter, never as an item or a member");
        }
        else Nested(where, value, read, lists, findings);
    }

    /// <summary>Whether a parameter of <paramref name="type"/> takes an input declared as <paramref name="inputType"/>.</summary>
    private static bool Takes(ParamType type, string inputType) => type switch
    {
        ParamType.Any => true,
        ParamType.Number => inputType is "number" or "integer",
        ParamType.Integer => inputType is "integer" or "number",          // a number input is checked for an integer at run time
        _ => InputTypes.ToParamType(inputType) == type,
    };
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
    public static JsonObject Draft(string request, IReadOnlyList<PlanStep> steps, JsonNode? observedOutput, DateTimeOffset now) =>
        Draft(request, steps, [], observedOutput, now);

    /// <summary>
    /// The draft of a chain that read registers (PATHWAY_NEXT §2.6): its <c>inputs</c> are those registers, each with its
    /// type and the observed value as its default, so the trigger stays the exact request and a negative test needs no
    /// hand edit. With no inputs the draft is as before, without an <c>inputs</c> key.
    /// </summary>
    public static JsonObject Draft(string request, IReadOnlyList<PlanStep> steps, IReadOnlyList<(string Name, string Type, JsonNode Value)> inputs,
                                   JsonNode? observedOutput, DateTimeOffset now)
    {
        var draft = Document(request, steps, observedOutput, now);
        if (inputs.Count == 0) return draft;
        var declared = new JsonObject();
        foreach (var (name, type, value) in inputs) declared[name] = new JsonObject { ["type"] = type, ["default"] = JsonValues.Clone(value) };
        var ordered = new JsonObject();
        foreach (var (k, v) in draft)                                           // inputs after the trigger, as SPEC §4.1 lists them
        {
            ordered[k] = JsonValues.Clone(v);
            if (k == "trigger") ordered["inputs"] = declared;
        }
        return ordered;
    }

    private static JsonObject Document(string request, IReadOnlyList<PlanStep> steps, JsonNode? observedOutput, DateTimeOffset now) => new()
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
