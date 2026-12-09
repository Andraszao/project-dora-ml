using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Doryn.Automation.Actions;
using Doryn.Automation.Workflows;

namespace Doryn.Automation.Routing;

public enum RouteKind
{
    /// <summary>No Tier 1 rule matched; Tier 2 may try.</summary>
    None,
    /// <summary>A Tier 1 rule matched but the request is malformed (unknown workflow, bad JSON). Not passed to Tier 2.</summary>
    Invalid,
    Help,
    /// <summary>One scope-free action, run as an ad-hoc chain.</summary>
    Action,
    /// <summary>An active workflow.</summary>
    Workflow,
}

/// <summary>What Tier 1 decided. A pure description: nothing has run.</summary>
public sealed record RouteDecision(RouteKind Kind, string Rule, string Target, JsonObject Arguments, string? Problem = null)
{
    public static RouteDecision NoMatch { get; } = new(RouteKind.None, "none", "", new JsonObject());

    public static RouteDecision Invalid(string rule, string problem) => new(RouteKind.Invalid, rule, "", new JsonObject(), problem);
}

/// <summary>
/// Tier 1: fixed rules, tried in order, no model. (1) slash commands; (2) a raw JSON call; (3) active workflows' phrase
/// triggers, by id; (4) arithmetic in plain words. Every phrase pattern runs on the non-backtracking engine and must match
/// the whole request, so routing time is linear in the request's length. Immutable after construction; thread-safe.
/// </summary>
public sealed partial class DeterministicRouter
{
    public const int MaxRequestChars = 4096;

    private readonly ActionRegistry _registry;
    private readonly IReadOnlyList<(WorkflowDefinition Workflow, Regex Pattern)> _phrases;
    private readonly IReadOnlyDictionary<string, WorkflowDefinition> _active;

    public DeterministicRouter(ActionRegistry registry, IEnumerable<WorkflowDefinition> active)
    {
        _registry = registry;
        var list = active.OrderBy(w => w.Id, StringComparer.Ordinal).ToList();
        _active = list.ToDictionary(w => w.Id, StringComparer.Ordinal);
        _phrases = list.Where(w => w.Trigger is PhraseTrigger)
            .Select(w => (w, PhraseTrigger.Compile(((PhraseTrigger)w.Trigger).Pattern))).ToList();
    }

    public IReadOnlyDictionary<string, WorkflowDefinition> Active => _active;

    public RouteDecision Route(string request)
    {
        string text = request.Trim();
        if (text.Length == 0 || text.Length > MaxRequestChars) return RouteDecision.NoMatch;
        if (text[0] == '/') return Command(text);
        if (text[0] == '{') return RawCall(text);
        return Phrase(text) ?? NaturalMath(text) ?? RouteDecision.NoMatch;
    }

    // ---- (1) slash commands -------------------------------------------------------------------------------------------

    [GeneratedRegex(@"^/(?<cmd>[a-z]+)(?:\s+(?<rest>.*))?$", RegexOptions.Singleline)]
    private static partial Regex CommandShape();

    [GeneratedRegex(@"^(?<name>\S+)(?:\s+(?<json>.*))?$", RegexOptions.Singleline)]
    private static partial Regex NameAndJson();

    private RouteDecision Command(string text)
    {
        var m = CommandShape().Match(text);
        if (!m.Success) return RouteDecision.Invalid("command", "a command is /<name> [arguments]");
        string rest = m.Groups["rest"].Value.Trim();
        switch (m.Groups["cmd"].Value)
        {
            case "help":
            case "list":
                return new RouteDecision(RouteKind.Help, "command", "", new JsonObject());
            case "math":
                return rest.Length == 0 ? RouteDecision.Invalid("command", "/math needs an expression") : MathCall("command", rest);
            case "action":
            case "run":
                var parts = NameAndJson().Match(rest);
                if (!parts.Success) return RouteDecision.Invalid("command", $"/{m.Groups["cmd"].Value} needs a name");
                var args = ParseObject(parts.Groups["json"].Value, out var problem);
                if (args is null) return RouteDecision.Invalid("command", problem!);
                return m.Groups["cmd"].Value == "run" ? WorkflowCall("command", parts.Groups["name"].Value, args) : ActionCall("command", parts.Groups["name"].Value, args);
            default:
                return RouteDecision.Invalid("command", $"unknown command /{m.Groups["cmd"].Value}"
                                                        + Suggest.DidYouMean(m.Groups["cmd"].Value, SlashCommands, "/") + " (try /help)");
        }
    }

    // ---- (2) raw JSON: {"action": …, "params": …} or {"workflow": …, "inputs": …} --------------------------------------

    private RouteDecision RawCall(string text)
    {
        var call = ParseObject(text, out var problem);
        if (call is null) return RouteDecision.Invalid("json", problem!);
        if (call.Count == 2 && call["action"] is JsonValue a && call["params"] is JsonObject p && a.GetValueKind() == JsonValueKind.String)
            return ActionCall("json", a.GetValue<string>(), (JsonObject)p.DeepClone());
        if (call.Count is 1 or 2 && call["workflow"] is JsonValue w && w.GetValueKind() == JsonValueKind.String
            && (call.Count == 1 || call["inputs"] is JsonObject))
            return WorkflowCall("json", w.GetValue<string>(), call["inputs"] is JsonObject i ? (JsonObject)i.DeepClone() : new JsonObject());
        return RouteDecision.Invalid("json", "a JSON request is {\"action\": name, \"params\": {…}} or {\"workflow\": id, \"inputs\": {…}}");
    }

    // ---- (3) phrase triggers ----------------------------------------------------------------------------------------------

    private RouteDecision? Phrase(string text)
    {
        foreach (var (wf, pattern) in _phrases)
        {
            var m = pattern.Match(text);
            if (!m.Success) continue;
            var inputs = new JsonObject();
            foreach (var input in wf.Inputs)
            {
                var g = m.Groups[input.Name];
                if (!g.Success) continue;
                var value = PhraseTrigger.Coerce(input.Type, g.Value);
                if (value is null) return RouteDecision.Invalid("phrase", $"'{g.Value}' is not a valid {input.Type} for input '{input.Name}' of {wf.Id}");
                inputs[input.Name] = value;
            }
            return new RouteDecision(RouteKind.Workflow, "phrase", wf.Id, inputs);
        }
        return null;
    }

    // ---- (4) arithmetic ----------------------------------------------------------------------------------------------------

    [GeneratedRegex(@"^(?:(?<ask>what\s+is|what's|whats|calculate|compute|evaluate)\s+)?(?<expr>[0-9a-z_\s+\-*/%^().,]+?)\s*=?\s*\??$",
                    RegexOptions.IgnoreCase | RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex MathPhrase();

    [GeneratedRegex(@"[+\-*/%^]|\b(?:abs|floor|ceil|round|min|max)\s*\(", RegexOptions.NonBacktracking)]
    private static partial Regex HasOperator();

    private RouteDecision? NaturalMath(string text)
    {
        var m = MathPhrase().Match(text);
        if (!m.Success || m.Index != 0 || m.Length != text.Length) return null;
        string expr = m.Groups["expr"].Value.Trim();
        if (!expr.Any(char.IsAsciiDigit)) return null;
        if (!m.Groups["ask"].Success && !HasOperator().IsMatch(expr)) return null;
        return ExactMath.TryEvaluate(expr, out _) ? MathCall("math", expr) : null;
    }

    // ---- decisions ---------------------------------------------------------------------------------------------------------

    private static RouteDecision MathCall(string rule, string expr) =>
        new(RouteKind.Action, rule, "math.eval", new JsonObject { ["expr"] = expr });

    private RouteDecision ActionCall(string rule, string name, JsonObject parameters)
    {
        var action = _registry.Find(name);
        if (action is null) return RouteDecision.Invalid(rule, _registry.Problem(name)!);
        if (action.Scope != ActionScope.None)
            return RouteDecision.Invalid(rule, $"{name} needs {Scopes.Describe(action.Scope)}; only scope-free actions run ad hoc (put it in a workflow)");
        return new RouteDecision(RouteKind.Action, rule, name, parameters);
    }

    private RouteDecision WorkflowCall(string rule, string id, JsonObject inputs) =>
        _active.ContainsKey(id) ? new RouteDecision(RouteKind.Workflow, rule, id, inputs)
                                : RouteDecision.Invalid(rule, $"no active workflow '{id}'" + Suggest.DidYouMean(id, _active.Keys));

    private static readonly string[] SlashCommands = ["help", "list", "math", "action", "run"];

    private static JsonObject? ParseObject(string json, out string? problem)
    {
        problem = null;
        if (json.Trim().Length == 0) return new JsonObject();
        try
        {
            if (JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = 32 }) is JsonObject o) return o;
            problem = "expected a JSON object";
        }
        catch (JsonException e) { problem = $"not JSON: {e.Message}"; }
        return null;
    }
}
