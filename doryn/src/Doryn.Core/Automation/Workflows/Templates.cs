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
    [GeneratedRegex(@"^\s*(?:inputs\.(?<input>[A-Za-z_][A-Za-z0-9_]*)|nodes\.(?<node>[a-z][a-z0-9_]{0,31})\.output)(?<path>\S*?)\s*$")]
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
