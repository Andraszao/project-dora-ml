using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;

namespace Doryn.Automation.Workflows;

/// <summary>A malformed template, found while validating or resolving.</summary>
public sealed class TemplateException(string message) : Exception(message);

public enum TemplateRoot { Input, Node }

/// <summary>One <c>{{ … }}</c> reference: an input or a node's output, then an optional path.</summary>
public sealed record TemplateRef(TemplateRoot Root, string Name, IReadOnlyList<object> Path, string Text);

/// <summary>
/// Templates are data, not code: <c>{{ inputs.&lt;name&gt;&lt;path&gt; }}</c> and <c>{{ nodes.&lt;id&gt;.output&lt;path&gt; }}</c>,
/// path = <c>.field</c> and <c>[index]</c> segments. A string that is exactly one template takes the value with its JSON
/// type; a template inside a longer string is interpolated. No functions, operators or escapes; a stray <c>{{</c> is an error.
/// </summary>
public static partial class Templates
{
    // A node id is a document's id, or "r#i#s": iteration i of node s in repeat r, which only unrolling writes (B-10).
    [GeneratedRegex(@"^\s*(?:inputs\.(?<input>[A-Za-z_][A-Za-z0-9_]*)|nodes\.(?<node>[a-z][a-z0-9_]{0,31}(?:#[0-9]{1,2}#[a-z][a-z0-9_]{0,31})?)\.output)(?<path>\S*?)\s*$")]
    private static partial Regex Expression();

    /// <summary>The pieces of a string: literal text and references, in order.</summary>
    public static IReadOnlyList<object> Split(string text)
    {
        var parts = new List<object>();
        int at = 0;
        while (at < text.Length)
        {
            int open = text.IndexOf("{{", at, StringComparison.Ordinal);
            if (open < 0)
            {
                CheckLiteral(text[at..], text);
                parts.Add(text[at..]);
                break;
            }
            if (open > at)
            {
                CheckLiteral(text[at..open], text);
                parts.Add(text[at..open]);
            }
            int close = text.IndexOf("}}", open + 2, StringComparison.Ordinal);
            if (close < 0) throw new TemplateException($"unclosed '{{{{' in \"{text}\"");
            parts.Add(ParseRef(text[(open + 2)..close]));
            at = close + 2;
        }
        return parts;
    }

    private static void CheckLiteral(string literal, string whole)
    {
        if (literal.Contains("}}", StringComparison.Ordinal)) throw new TemplateException($"stray '}}}}' in \"{whole}\"");
    }

    public static TemplateRef ParseRef(string expression)
    {
        var m = Expression().Match(expression);
        if (!m.Success && expression.TrimStart().StartsWith("repeat.", StringComparison.Ordinal))
            throw new TemplateException($"'{{{{{expression}}}}}': the repeat templates are repeat.previous[path] and repeat.index, and only inside a repeat node's sub_dag");
        if (!m.Success)
            throw new TemplateException($"'{{{{{expression}}}}}' is not inputs.<name> or nodes.<id>.output (templates have no functions or operators)");
        string pathText = m.Groups["path"].Value;
        if (pathText.Length > 0 && pathText[0] is not ('.' or '['))
            throw new TemplateException($"'{{{{{expression}}}}}': a path must start with '.' or '['");
        IReadOnlyList<object> path;
        try { path = JsonPath.Parse(pathText); }
        catch (ActionException e) { throw new TemplateException(e.Message); }
        return m.Groups["input"].Success
            ? new TemplateRef(TemplateRoot.Input, m.Groups["input"].Value, path, expression.Trim())
            : new TemplateRef(TemplateRoot.Node, m.Groups["node"].Value, path, expression.Trim());
    }

    /// <summary>Every reference in a JSON value (strings at any depth; object keys are never templates).</summary>
    public static IEnumerable<TemplateRef> References(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(kv => References(kv.Value)),
        JsonArray a => a.SelectMany(References),
        JsonValue v when JsonValues.TypeOf(v) == "string" => Split(v.GetValue<string>()).OfType<TemplateRef>(),
        _ => [],
    };

    /// <summary>
    /// A copy of a JSON value with every template expression passed through <paramref name="map"/>, which returns the
    /// new expression, or (Expression null) a literal to put in its place: a whole-string template becomes that value,
    /// one inside a longer string its interpolation. Text only, nothing is evaluated (B-10's unrolling). A malformed
    /// string is copied unchanged, so validation still reports it.
    /// </summary>
    public static JsonNode? Rewrite(JsonNode? node, Func<string, (string? Expression, JsonNode? Literal)> map)
    {
        switch (node)
        {
            case JsonObject o:
                var obj = new JsonObject();
                foreach (var (k, v) in o) obj[k] = Rewrite(v, map);
                return obj;
            case JsonArray a:
                return new JsonArray(a.Select(v => Rewrite(v, map)).ToArray());
            case JsonValue v when JsonValues.TypeOf(v) == "string":
                string text = v.GetValue<string>();
                if (Pieces(text) is not { } pieces) return text;
                if (pieces is [(true, var only)])
                {
                    var (e, literal) = map(only);
                    return e is not null ? "{{ " + e + " }}" : JsonValues.Clone(literal);
                }
                var sb = new StringBuilder();
                foreach (var (isExpression, piece) in pieces)
                {
                    if (!isExpression) { sb.Append(piece); continue; }
                    var (e, literal) = map(piece);
                    sb.Append(e is not null ? "{{ " + e + " }}" : JsonValues.Interpolate(literal));
                }
                return sb.ToString();
            default:
                return JsonValues.Clone(node);
        }
    }

    /// <summary>Every template expression (trimmed) in a JSON value's strings; malformed strings contribute nothing.</summary>
    public static IEnumerable<string> Expressions(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(kv => Expressions(kv.Value)),
        JsonArray a => a.SelectMany(Expressions),
        JsonValue v when JsonValues.TypeOf(v) == "string" => (Pieces(v.GetValue<string>()) ?? []).Where(p => p.IsExpression).Select(p => p.Text),
        _ => [],
    };

    /// <summary>Literal text and trimmed expressions, as <see cref="Split"/> cuts them; null when the braces don't pair.</summary>
    private static List<(bool IsExpression, string Text)>? Pieces(string text)
    {
        var pieces = new List<(bool, string)>();
        int at = 0;
        while (at < text.Length)
        {
            int open = text.IndexOf("{{", at, StringComparison.Ordinal);
            string literal = open < 0 ? text[at..] : text[at..open];
            if (literal.Contains("}}", StringComparison.Ordinal)) return null;
            if (literal.Length > 0) pieces.Add((false, literal));
            if (open < 0) break;
            int close = text.IndexOf("}}", open + 2, StringComparison.Ordinal);
            if (close < 0) return null;
            pieces.Add((true, text[(open + 2)..close].Trim()));
            at = close + 2;
        }
        return pieces;
    }

    /// <summary>True when a string is nothing but one template, so it resolves to a typed value.</summary>
    public static bool IsWhole(string text) => Split(text) is [TemplateRef];

    /// <summary>True when a JSON value contains no template anywhere, so its type is known before running.</summary>
    public static bool IsLiteral(JsonNode? node) => !References(node).Any();

    /// <summary>A copy of <paramref name="node"/> with every template replaced.</summary>
    public static JsonNode? Resolve(JsonNode? node, TemplateScope scope)
    {
        switch (node)
        {
            case JsonObject o:
                var obj = new JsonObject();
                foreach (var (k, v) in o) obj[k] = Resolve(v, scope);
                return obj;
            case JsonArray a:
                return new JsonArray(a.Select(v => Resolve(v, scope)).ToArray());
            case JsonValue v when JsonValues.TypeOf(v) == "string":
                var parts = Split(v.GetValue<string>());
                if (parts is [TemplateRef whole]) return JsonValues.Clone(scope.Lookup(whole));
                var sb = new StringBuilder();
                foreach (var p in parts) sb.Append(p is TemplateRef r ? JsonValues.Interpolate(scope.Lookup(r)) : (string)p);
                return sb.ToString();
            default:
                return JsonValues.Clone(node);
        }
    }
}

/// <summary>What templates can see during a run: the bound inputs and the outputs of nodes that already ran.</summary>
public sealed class TemplateScope(JsonObject inputs, IReadOnlyDictionary<string, JsonNode?> outputs)
{
    public JsonNode? Lookup(TemplateRef r)
    {
        JsonNode? root;
        if (r.Root == TemplateRoot.Input)
        {
            if (!inputs.TryGetPropertyValue(r.Name, out root)) throw new ActionException($"'{{{{ {r.Text} }}}}': no input '{r.Name}'");
        }
        else if (!outputs.TryGetValue(r.Name, out root)) throw new ActionException($"'{{{{ {r.Text} }}}}': node '{r.Name}' has not run");
        return JsonPath.Get(root, r.Path, r.Text);
    }
}
