using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;

namespace Doryn.Automation.Workflows;

public enum CheckStage { Schema, Graph, Scopes, DryRun, Policy }

public sealed record Finding(CheckStage Stage, string Message)
{
    public override string ToString() => $"[{Stage.ToString().ToLowerInvariant()}] {Message}";
}

public sealed record ValidationReport(WorkflowDefinition? Workflow, IReadOnlyList<Finding> Findings)
{
    public bool Ok => Findings.Count == 0 && Workflow is not null;
}

/// <summary>
/// The static stages of SPEC §4.4: schema, then graph and scopes on the parsed definition. Pure queries: nothing is
/// run or written. The dry-run stage is <see cref="DryRunner"/>.
/// </summary>
public sealed class WorkflowValidator(ActionRegistry registry)
{
    public const int MaxDocumentBytes = 256 * 1024;

    public ActionRegistry Registry => registry;

    public ValidationReport Validate(string json)
    {
        if (json.Length > MaxDocumentBytes) return Fail(CheckStage.Schema, $"document is larger than {MaxDocumentBytes} bytes");
        JsonNode? doc;
        try { doc = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = 64 }); }
        catch (Exception e) when (e is JsonException or ArgumentException) { return Fail(CheckStage.Schema, $"not JSON: {e.Message}"); }
        return Validate(doc);
    }

    public ValidationReport Validate(JsonNode? doc)
    {
        var schemaErrors = MiniJsonSchema.Workflow.Validate(doc);
        if (schemaErrors.Count > 0) return new ValidationReport(null, schemaErrors.Select(e => new Finding(CheckStage.Schema, e)).ToList());
        WorkflowDefinition wf;
        try { wf = WorkflowDefinition.FromSchemaValid((JsonObject)doc!); }
        catch (WorkflowFormatException e) { return Fail(CheckStage.Schema, e.Message); }
        return new ValidationReport(wf, [.. CheckGraph(wf), .. CheckScopes(wf)]);
    }

    private static ValidationReport Fail(CheckStage stage, string message) => new(null, [new Finding(stage, message)]);

    // ---- stage 2: graph -------------------------------------------------------------------------------------------------

    public IReadOnlyList<Finding> CheckGraph(WorkflowDefinition wf)
    {
        var findings = new List<string>();
        if (wf.ExecutionOrder != WorkflowGraph.ExecutionOrder)
            findings.Add($"execution_order {wf.ExecutionOrder} is not supported (this build runs execution_order {WorkflowGraph.ExecutionOrder})");
        CheckNodeIds(wf, findings);
        CheckEdges(wf, findings);
        if (WorkflowGraph.FindCycle(wf) is { } cycle) findings.Add($"cycle: {string.Join(" → ", cycle)}");
        var ancestors = WorkflowGraph.Ancestors(wf);
        foreach (var node in wf.Nodes) CheckNode(wf, node, ancestors[node.Id], findings);
        CheckTemplates(wf, "output", wf.Output, null, findings);
        CheckInputs(wf, findings);
        CheckTrigger(wf, findings);
        CheckTests(wf, findings);
        return findings.Select(f => new Finding(CheckStage.Graph, f)).ToList();
    }

    private static void CheckNodeIds(WorkflowDefinition wf, List<string> findings)
    {
        foreach (var dup in wf.Nodes.GroupBy(n => n.Id).Where(g => g.Count() > 1))
            findings.Add($"node id '{dup.Key}' is used {dup.Count()} times");
    }

    private static void CheckEdges(WorkflowDefinition wf, List<string> findings)
    {
        var seen = new HashSet<(string, string)>();
        foreach (var e in wf.Edges)
        {
            if (wf.FindNode(e.From) is null) findings.Add($"edge {e.From} → {e.To}: no node '{e.From}'");
            if (wf.FindNode(e.To) is null) findings.Add($"edge {e.From} → {e.To}: no node '{e.To}'");
            if (e.From == e.To) findings.Add($"edge {e.From} → {e.To} points at itself");
            if (!seen.Add((e.From, e.To))) findings.Add($"edge {e.From} → {e.To} is listed twice");
        }
    }

    private void CheckNode(WorkflowDefinition wf, WorkflowNode node, IReadOnlySet<string> ancestors, List<string> findings)
    {
        string where = $"node '{node.Id}'";
        var action = registry.Find(node.Action);
        if (action is null)
        {
            findings.Add($"{where}: {registry.Problem(node.Action)}");
            return;
        }
        foreach (var (name, value) in node.Params)
        {
            var spec = action.Parameters.FirstOrDefault(p => p.Name == name);
            if (spec is null) findings.Add($"{where}: {node.Action} has no parameter '{name}'");
            else CheckParamValue($"{where}.params.{name}", spec, value, findings);
        }
        foreach (var spec in action.Parameters.Where(p => p.Required && !node.Params.ContainsKey(p.Name)))
            findings.Add($"{where}: missing required parameter '{spec.Name}' of {node.Action}");
        CheckTemplates(wf, where, node.Params, ancestors, findings);
        if (ReferencesItself(node)) findings.Add($"{where} refers to its own output");
    }

    private static bool ReferencesItself(WorkflowNode node)
    {
        try { return Templates.References(node.Params).Any(r => r.Root == TemplateRoot.Node && r.Name == node.Id); }
        catch (TemplateException) { return false; }
    }

    /// <summary>Literal values are type-checked now; a whole-string template is checked at run time; an interpolated
    /// string is a string.</summary>
    private static void CheckParamValue(string where, ParamSpec spec, JsonNode? value, List<string> findings)
    {
        try
        {
            if (Templates.IsLiteral(value))
            {
                if (!ParamTypes.Matches(spec.Type, value))
                    findings.Add($"{where}: expected {spec.Type.ToString().ToLowerInvariant()}, got {JsonValues.TypeOf(value)}");
            }
            else if (value is JsonValue && JsonValues.TypeOf(value) == "string" && !Templates.IsWhole(value.GetValue<string>())
                     && spec.Type is not (ParamType.String or ParamType.Any))
                findings.Add($"{where}: an interpolated string can't be a {spec.Type.ToString().ToLowerInvariant()}");
        }
        catch (TemplateException) { /* reported by CheckTemplates */ }
    }

    /// <summary>Every template parses; inputs are declared; nodes are ancestors (or, for the output, any node).</summary>
    private static void CheckTemplates(WorkflowDefinition wf, string where, JsonNode? value, IReadOnlySet<string>? ancestors, List<string> findings)
    {
        List<TemplateRef> refs;
        try { refs = Templates.References(value).ToList(); }
        catch (TemplateException e)
        {
            findings.Add($"{where}: {e.Message}");
            return;
        }
        foreach (var r in refs)
        {
            if (r.Root == TemplateRoot.Input && wf.FindInput(r.Name) is null)
                findings.Add($"{where}: '{{{{ {r.Text} }}}}' names undeclared input '{r.Name}'");
            else if (r.Root == TemplateRoot.Node && wf.FindNode(r.Name) is null)
                findings.Add($"{where}: '{{{{ {r.Text} }}}}' names no node");
            else if (r.Root == TemplateRoot.Node && ancestors is not null && !ancestors.Contains(r.Name))
                findings.Add($"{where}: '{{{{ {r.Text} }}}}' reads node '{r.Name}', which is not an ancestor along edges");
        }
    }

    private static void CheckInputs(WorkflowDefinition wf, List<string> findings)
    {
        foreach (var input in wf.Inputs.Where(i => i.HasDefault && !InputTypes.Matches(i.Type, i.Default)))
            findings.Add($"input '{input.Name}': default is a {JsonValues.TypeOf(input.Default)}, not a {input.Type}");
    }

    private static void CheckTrigger(WorkflowDefinition wf, List<string> findings)
    {
        var unfillable = wf.Inputs.Where(i => i.Required && !i.HasDefault).Select(i => i.Name).ToHashSet();
        switch (wf.Trigger)
        {
            case PhraseTrigger p:
                Regex regex;
                try { regex = PhraseTrigger.Compile(p.Pattern); }
                catch (Exception e) when (e is ArgumentException or NotSupportedException)
                {
                    findings.Add($"trigger: pattern is not a supported linear-time regex: {e.Message}");
                    return;
                }
                foreach (var group in regex.GetGroupNames().Where(g => !int.TryParse(g, out _)))
                {
                    var input = wf.FindInput(group);
                    if (input is null) findings.Add($"trigger: group '{group}' names no declared input");
                    else if (input.Type is "object" or "array") findings.Add($"trigger: group '{group}' can't fill a {input.Type} input");
                    unfillable.Remove(group);
                }
                foreach (var example in p.Examples)
                    if (PhraseTrigger.ExampleProblem(regex, example, wf.Inputs) is { } problem) findings.Add($"trigger: {problem}");
                foreach (var dup in p.Examples.GroupBy(e => e.Trim(), StringComparer.Ordinal).Where(g => g.Count() > 1))
                    findings.Add($"trigger: example \"{dup.Key}\" is listed {dup.Count()} times");
                break;
            case ScheduleTrigger s:
                if (!Cron.TryParse(s.Cron, out _, out var error)) findings.Add($"trigger: {error}");
                break;
        }
        if (wf.Trigger is not ManualTrigger)
            foreach (var name in unfillable.Order(StringComparer.Ordinal))
                findings.Add($"trigger: can never fill required input '{name}' (no group, no default)");
    }

    private static void CheckTests(WorkflowDefinition wf, List<string> findings)
    {
        foreach (var dup in wf.Tests.GroupBy(t => t.Name).Where(g => g.Count() > 1)) findings.Add($"test name '{dup.Key}' is used twice");
        foreach (var t in wf.Tests)
            foreach (var (name, _) in t.Inputs.Where(kv => wf.FindInput(kv.Key) is null))
                findings.Add($"test '{t.Name}': input '{name}' is not declared");
    }

    // ---- dead outputs (B-6) ----------------------------------------------------------------------------------------------

    /// <summary>Scopes whose actions change something outside the run, so a node with one does work even if nothing reads it.</summary>
    public const ActionScope EffectScopes = ActionScope.FileWrite | ActionScope.HttpWrite;

    /// <summary>
    /// Nodes whose output nothing reads (no template in another node's params or in the workflow's output names them)
    /// and whose action changes nothing outside the run: they cost time and grant nothing (the least-privilege rule,
    /// applied to work). Verify warns; activate and load refuse. A pure query; malformed templates are CheckGraph's.
    /// </summary>
    public IReadOnlyList<string> DeadOutputs(WorkflowDefinition wf)
    {
        var read = new HashSet<string>(StringComparer.Ordinal);
        void Collect(JsonNode? value, string? self)
        {
            try
            {
                foreach (var r in Templates.References(value))
                    if (r.Root == TemplateRoot.Node && r.Name != self) read.Add(r.Name);
            }
            catch (TemplateException) { /* reported by CheckTemplates */ }
        }
        foreach (var node in wf.Nodes) Collect(node.Params, node.Id);
        Collect(wf.Output, null);
        return wf.Nodes.Where(n => !read.Contains(n.Id) && registry.Find(n.Action) is { } a && (a.Scope & EffectScopes) == 0)
                       .Select(n => n.Id).ToList();
    }

    public static string DeadOutputMessage(string id) =>
        $"node '{id}': nothing reads its output and its action changes nothing outside the run (a dead output); use it or remove it";

    // ---- stage 3: static permission scopes -----------------------------------------------------------------------------

    public IReadOnlyList<Finding> CheckScopes(WorkflowDefinition wf)
    {
        var findings = new List<string>();
        var declared = wf.Permissions.Scopes;
        var needed = wf.Trigger is ScheduleTrigger ? ActionScope.Schedule : ActionScope.None;
        foreach (var node in wf.Nodes)
        {
            var action = registry.Find(node.Action);
            if (action is null) continue;
            needed |= action.Scope;
            var missing = action.Scope & ~declared;
            if (missing != ActionScope.None)
                findings.Add($"node '{node.Id}' ({node.Action}) needs {Scopes.Describe(missing)}, which permissions.scopes doesn't declare");
            CheckLiteralTargets(wf, node, findings);
        }
        if (wf.Trigger is ScheduleTrigger && (declared & ActionScope.Schedule) == 0) findings.Add("a schedule trigger needs the 'schedule' scope");
        var unused = declared & ~needed;
        if (unused != ActionScope.None) findings.Add($"permissions declare {Scopes.Describe(unused)} but nothing needs it (least privilege)");
        CheckGrantTargets(wf.Permissions, needed, findings);
        return findings.Select(f => new Finding(CheckStage.Scopes, f)).ToList();
    }

    private static void CheckLiteralTargets(WorkflowDefinition wf, WorkflowNode node, List<string> findings)
    {
        string family = node.Action.Split('.')[0];
        string? param = family switch { "file" => "path", "http" => "url", _ => null };
        if (param is null || node.Params[param] is not JsonValue v || JsonValues.TypeOf(v) != "string") return;
        string text = v.GetValue<string>();
        bool literal;
        try { literal = Templates.IsLiteral(v); }
        catch (TemplateException) { return; }
        if (!literal) return;
        string? problem = family == "file" ? wf.Permissions.PathProblem(text) : wf.Permissions.UrlProblem(text);
        if (problem is not null) findings.Add($"node '{node.Id}': {problem}");
    }

    private static void CheckGrantTargets(Permissions p, ActionScope needed, List<string> findings)
    {
        bool needsFiles = (needed & (ActionScope.FileRead | ActionScope.FileWrite)) != 0;
        bool needsHttp = (needed & (ActionScope.HttpRead | ActionScope.HttpWrite)) != 0;
        if (needsFiles && p.FileRoots.Count == 0) findings.Add("file actions need at least one permissions.file_roots entry");
        if (!needsFiles && p.FileRoots.Count > 0) findings.Add("permissions.file_roots is set but no node uses files (least privilege)");
        if (needsHttp && p.HttpHosts.Count == 0) findings.Add("http actions need at least one permissions.http_hosts entry");
        if (!needsHttp && p.HttpHosts.Count > 0) findings.Add("permissions.http_hosts is set but no node uses http (least privilege)");
        foreach (var root in p.FileRoots.Where(r => r.TrimEnd('/').Split('/').Any(s => s is "" or "." or "..")))
            findings.Add($"file root '{root}' may not contain '.', '..' or empty segments");
    }
}

/// <summary>Order and reachability over a workflow's edges. Unknown node names in edges are ignored here.</summary>
public static class WorkflowGraph
{
    /// <summary>
    /// execution_order 1: Kahn's algorithm over the edges; among ready nodes the one listed first in the file runs
    /// first. The only ordering this build runs.
    /// </summary>
    public const int ExecutionOrder = 1;

    /// <summary>One cycle as a closed walk (first = last), or null when the graph is acyclic.</summary>
    public static IReadOnlyList<string>? FindCycle(WorkflowDefinition wf)
    {
        var next = Successors(wf);
        var state = new Dictionary<string, int>(); // 0 new, 1 on the stack, 2 done
        var stack = new List<string>();
        foreach (var node in wf.Nodes)
            if (Visit(node.Id, next, state, stack) is { } cycle) return cycle;
        return null;
    }

    private static List<string>? Visit(string id, Dictionary<string, List<string>> next, Dictionary<string, int> state, List<string> stack)
    {
        if (state.GetValueOrDefault(id) == 2) return null;
        if (state.GetValueOrDefault(id) == 1) return [.. stack.Skip(stack.IndexOf(id)), id];
        state[id] = 1;
        stack.Add(id);
        foreach (var n in next.GetValueOrDefault(id) ?? [])
            if (Visit(n, next, state, stack) is { } cycle) return cycle;
        stack.RemoveAt(stack.Count - 1);
        state[id] = 2;
        return null;
    }

    /// <summary>Kahn's algorithm; among ready nodes the one listed first in the file runs first. Null on a cycle.</summary>
    public static IReadOnlyList<WorkflowNode>? Order(WorkflowDefinition wf)
    {
        var indegree = wf.Nodes.ToDictionary(n => n.Id, _ => 0);
        var next = Successors(wf);
        foreach (var e in wf.Edges.Distinct()) if (indegree.ContainsKey(e.To) && indegree.ContainsKey(e.From)) indegree[e.To]++;
        var ready = new SortedSet<int>(wf.Nodes.Where(n => indegree[n.Id] == 0).Select(n => n.Index));
        var order = new List<WorkflowNode>();
        while (ready.Count > 0)
        {
            var node = wf.Nodes[ready.Min];
            ready.Remove(node.Index);
            order.Add(node);
            foreach (var n in next.GetValueOrDefault(node.Id) ?? [])
                if (--indegree[n] == 0) ready.Add(wf.FindNode(n)!.Index);
        }
        return order.Count == wf.Nodes.Count ? order : null;
    }

    /// <summary>For each node, every node that can reach it along edges (never itself unless on a cycle).</summary>
    public static IReadOnlyDictionary<string, IReadOnlySet<string>> Ancestors(WorkflowDefinition wf)
    {
        var previous = new Dictionary<string, List<string>>();
        foreach (var e in wf.Edges.Distinct()) (previous.TryGetValue(e.To, out var l) ? l : previous[e.To] = []).Add(e.From);
        var result = new Dictionary<string, IReadOnlySet<string>>();
        foreach (var node in wf.Nodes)
        {
            var seen = new HashSet<string>();
            var work = new Stack<string>(previous.GetValueOrDefault(node.Id) ?? []);
            while (work.Count > 0)
            {
                string id = work.Pop();
                if (!seen.Add(id)) continue;
                foreach (var p in previous.GetValueOrDefault(id) ?? []) work.Push(p);
            }
            result[node.Id] = seen;
        }
        return result;
    }

    private static Dictionary<string, List<string>> Successors(WorkflowDefinition wf)
    {
        var next = new Dictionary<string, List<string>>();
        var ids = wf.Nodes.Select(n => n.Id).ToHashSet();
        foreach (var e in wf.Edges.Distinct().Where(e => ids.Contains(e.From) && ids.Contains(e.To)))
            (next.TryGetValue(e.From, out var l) ? l : next[e.From] = []).Add(e.To);
        return next;
    }
}

/// <summary>Input types (the schema's names) against JSON values.</summary>
public static class InputTypes
{
    public static ParamType ToParamType(string type) => type switch
    {
        "string" => ParamType.String,
        "number" => ParamType.Number,
        "integer" => ParamType.Integer,
        "boolean" => ParamType.Boolean,
        "object" => ParamType.Object,
        "array" => ParamType.Array,
        _ => throw new ArgumentException($"unknown input type '{type}'"),
    };

    public static bool Matches(string type, JsonNode? value) => ParamTypes.Matches(ToParamType(type), value);
}
