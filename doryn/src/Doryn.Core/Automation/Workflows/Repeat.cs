using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Doryn.Automation.Json;

namespace Doryn.Automation.Workflows;

/// <summary>
/// Bounded repetition (B-10). A repeat node runs its <c>sub_dag</c> <c>count</c> times (a literal, 1–64); inside it,
/// <c>{{ repeat.previous }}</c> is the previous iteration's <c>result</c> node output (on the first iteration, the
/// <c>initial</c> template) and <c>{{ repeat.index }}</c> the iteration number from 0. Elsewhere,
/// <c>{{ nodes.&lt;repeat id&gt;.output }}</c> is the last iteration's result.
///
/// The node is unrolled when the document is parsed, by rewriting text: iteration i of sub-node s becomes node
/// <c>r#i#s</c> (an id a document can't write), iteration i+1 starts after every node of iteration i, and edges into and
/// out of the repeat attach to the first iteration's roots and the last iteration's sinks. Nothing is evaluated: the
/// validator, the executor and the dry runner only ever see an ordinary acyclic graph of registered actions.
/// </summary>
public static partial class RepeatExpansion
{
    public const int MaxCount = 64;
    public const int MaxExpandedNodes = 1024;
    public const int MaxExpandedEdges = 8192;

    public static string ExpandedId(string repeatId, int iteration, string local) =>
        string.Create(CultureInfo.InvariantCulture, $"{repeatId}#{iteration}#{local}");

    [GeneratedRegex(@"^repeat\.index$")]
    private static partial Regex Index();

    [GeneratedRegex(@"^repeat\.previous(?<path>(?:[.\[]\S*)?)$")]
    private static partial Regex Previous();

    [GeneratedRegex(@"^nodes\.(?<node>[a-z][a-z0-9_]{0,31})\.output(?<path>\S*)$")]
    private static partial Regex NodeOutput();

    [GeneratedRegex(@"^nodes\.[^.\s]*#")]
    private static partial Regex UnrolledName();

    private sealed record SubNode(string Id, string Action, JsonObject Params);

    private sealed record Repeat(string Id, int Count, string? Initial, IReadOnlyList<SubNode> Nodes,
                                 IReadOnlyList<WorkflowEdge> Edges, string Result, IReadOnlyList<string> Roots, IReadOnlyList<string> Sinks)
    {
        public IEnumerable<string> Entry => Roots.Select(r => ExpandedId(Id, 0, r));
        public IEnumerable<string> Exit => Sinks.Select(s => ExpandedId(Id, Count - 1, s));
        public string Last => ExpandedId(Id, Count - 1, Result);
    }

    /// <summary>
    /// The unrolled nodes, edges and output of a schema-valid document. Throws <see cref="WorkflowFormatException"/> for a
    /// repeat that can't be unrolled; everything else (cycles inside a sub_dag, bad templates) is left for the graph stage.
    /// </summary>
    public static (List<WorkflowNode> Nodes, List<WorkflowEdge> Edges, JsonNode? Output) Expand(JsonArray nodes, JsonArray edges, JsonNode? output)
    {
        var repeats = new Dictionary<string, Repeat>(StringComparer.Ordinal);
        foreach (var n in nodes)
            if (n!["repeat"] is JsonObject spec) repeats.TryAdd(n["id"]!.GetValue<string>(), Parse(n["id"]!.GetValue<string>(), spec));
        if (repeats.Count == 0) return Plain(nodes, edges, output);

        // Unrolling renames a repeat's id away, so the graph stage could no longer see it duplicated: check here.
        foreach (var dup in nodes.GroupBy(n => n!["id"]!.GetValue<string>()).Where(g => g.Count() > 1))
            throw new WorkflowFormatException($"node id '{dup.Key}' is used {dup.Count()} times");
        RefuseUnrolledNames(nodes, output);
        int total = nodes.Sum(n => repeats.TryGetValue(n!["id"]!.GetValue<string>(), out var r) ? r.Count * r.Nodes.Count : 1);
        if (total > MaxExpandedNodes)
            throw new WorkflowFormatException($"repeats unroll to {total} nodes; at most {MaxExpandedNodes} are allowed");

        var outNodes = new List<WorkflowNode>();
        var outEdges = new List<WorkflowEdge>();
        foreach (var n in nodes)
        {
            string id = n!["id"]!.GetValue<string>();
            if (n["repeat"] is null)
            {
                var p = n["params"] is JsonObject o ? (JsonObject)o.DeepClone() : new JsonObject();
                outNodes.Add(new WorkflowNode(id, n["action"]!.GetValue<string>(), (JsonObject)Outer(p, repeats)!, outNodes.Count));
                continue;
            }
            var r = repeats[id];
            for (int i = 0; i < r.Count; i++)
            {
                foreach (var s in r.Nodes)
                {
                    var local = Templates.Rewrite(s.Params, e => Inner(e, r, i));
                    outNodes.Add(new WorkflowNode(ExpandedId(r.Id, i, s.Id), s.Action, (JsonObject)Outer(local, repeats)!, outNodes.Count));
                }
                foreach (var e in r.Edges) outEdges.Add(new WorkflowEdge(ExpandedId(r.Id, i, e.From), ExpandedId(r.Id, i, e.To)));
                if (i > 0)
                    foreach (var sink in r.Sinks)
                        foreach (var root in r.Roots)
                            outEdges.Add(new WorkflowEdge(ExpandedId(r.Id, i - 1, sink), ExpandedId(r.Id, i, root)));
            }
        }
        foreach (var e in edges)
        {
            string from = e!["from"]!.GetValue<string>(), to = e["to"]!.GetValue<string>();
            var sources = repeats.TryGetValue(from, out var rf) ? rf.Exit : [from];
            var targets = repeats.TryGetValue(to, out var rt) ? rt.Entry : [to];
            foreach (var s in sources)
                foreach (var t in targets) outEdges.Add(new WorkflowEdge(s, t));
        }
        if (outEdges.Count > MaxExpandedEdges)
            throw new WorkflowFormatException($"repeats unroll to {outEdges.Count} edges; at most {MaxExpandedEdges} are allowed");
        return (outNodes, outEdges, Outer(JsonValues.Clone(output), repeats));
    }

    /// <summary>A document without repeats, parsed as written.</summary>
    private static (List<WorkflowNode>, List<WorkflowEdge>, JsonNode?) Plain(JsonArray nodes, JsonArray edges, JsonNode? output) => (
        nodes.Select((n, i) => new WorkflowNode(n!["id"]!.GetValue<string>(), n["action"]!.GetValue<string>(),
                                                n["params"] is JsonObject p ? (JsonObject)p.DeepClone() : new JsonObject(), i)).ToList(),
        edges.Select(e => new WorkflowEdge(e!["from"]!.GetValue<string>(), e["to"]!.GetValue<string>())).ToList(),
        JsonValues.Clone(output));

    private static Repeat Parse(string id, JsonObject spec)
    {
        string where = $"node '{id}'";
        int count = spec["count"]!.GetValue<int>();
        var sub = (JsonObject)spec["sub_dag"]!;
        var subNodes = ((JsonArray)sub["nodes"]!).Select(s => new SubNode(
            s!["id"]!.GetValue<string>(), s["action"]!.GetValue<string>(),
            s["params"] is JsonObject p ? (JsonObject)p.DeepClone() : new JsonObject())).ToList();
        var ids = subNodes.Select(s => s.Id).ToList();
        if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Count)
            throw new WorkflowFormatException($"{where}: sub_dag node ids must be unique");
        var subEdges = ((JsonArray)sub["edges"]!).Select(e => new WorkflowEdge(e!["from"]!.GetValue<string>(), e["to"]!.GetValue<string>())).ToList();
        foreach (var e in subEdges)
            if (!ids.Contains(e.From) || !ids.Contains(e.To))
                throw new WorkflowFormatException($"{where}: sub_dag edge {e.From} → {e.To} must join two of its own nodes");
        string result = sub["result"]!.GetValue<string>();
        if (!ids.Contains(result)) throw new WorkflowFormatException($"{where}: sub_dag result '{result}' names none of its nodes");

        string? initial = null;
        if (spec["initial"] is { } init)
        {
            string text = init.GetValue<string>();
            TemplateRef? r = null;
            try { if (Templates.IsWhole(text)) r = (TemplateRef)Templates.Split(text)[0]; }
            catch (TemplateException) { }
            if (r is null || (r.Root == TemplateRoot.Node && (ids.Contains(r.Name) || r.Name == id)))
                throw new WorkflowFormatException($"{where}: repeat.initial must be one template naming an input or a node outside the repeat, like \"{{{{ inputs.x }}}}\"");
            initial = r.Text;
        }
        bool usesPrevious = subNodes.SelectMany(s => Templates.Expressions(s.Params)).Any(e => e.StartsWith("repeat.previous", StringComparison.Ordinal));
        if (usesPrevious && initial is null)
            throw new WorkflowFormatException($"{where}: the sub_dag reads repeat.previous, so the repeat needs an initial value");

        var roots = ids.Where(n => !subEdges.Any(e => e.To == n)).ToList();
        var sinks = ids.Where(n => !subEdges.Any(e => e.From == n)).ToList();
        if (roots.Count == 0 || sinks.Count == 0) throw new WorkflowFormatException($"{where}: the sub_dag has a cycle");
        return new Repeat(id, count, initial, subNodes, subEdges, result, roots, sinks);
    }

    /// <summary>Inside iteration <paramref name="i"/>: repeat.index, repeat.previous and the sub_dag's own node ids.</summary>
    private static (string?, JsonNode?) Inner(string expression, Repeat r, int i)
    {
        if (Index().IsMatch(expression)) return (null, i);
        if (Previous().Match(expression) is { Success: true } p)
            return (i == 0 ? r.Initial + p.Groups["path"].Value
                           : $"nodes.{ExpandedId(r.Id, i - 1, r.Result)}.output{p.Groups["path"].Value}", null);
        if (NodeOutput().Match(expression) is { Success: true } n && r.Nodes.Any(s => s.Id == n.Groups["node"].Value))
            return ($"nodes.{ExpandedId(r.Id, i, n.Groups["node"].Value)}.output{n.Groups["path"].Value}", null);
        return (expression, null);
    }

    /// <summary>Everywhere: a repeat's own id reads its last iteration's result.</summary>
    private static JsonNode? Outer(JsonNode? value, IReadOnlyDictionary<string, Repeat> repeats) =>
        repeats.Count == 0 ? value : Templates.Rewrite(value, e =>
            NodeOutput().Match(e) is { Success: true } n && repeats.TryGetValue(n.Groups["node"].Value, out var r)
                ? ($"nodes.{r.Last}.output{n.Groups["path"].Value}", null)
                : (e, null));

    /// <summary>The unrolled ids are internal: a document reads a repeat's result as nodes.&lt;repeat id&gt;.output.</summary>
    private static void RefuseUnrolledNames(JsonArray nodes, JsonNode? output)
    {
        var strings = new List<JsonNode?> { output };
        foreach (var n in nodes)
        {
            strings.Add(n!["params"]);
            if (n["repeat"] is JsonObject spec)
            {
                strings.Add(spec["initial"]);
                strings.AddRange(((JsonArray)spec["sub_dag"]!["nodes"]!).Select(s => s!["params"]));
            }
        }
        if (strings.SelectMany(Templates.Expressions).FirstOrDefault(e => UnrolledName().IsMatch(e)) is { } bad)
            throw new WorkflowFormatException($"'{{{{ {bad} }}}}' names an unrolled repeat node; read a repeat's result as nodes.<repeat id>.output");
    }
}
