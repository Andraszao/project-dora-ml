using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Doryn.Automation.Json;
using Doryn.Automation.Routing;

namespace Doryn.Automation.Actions;

public enum ParamType { String, Number, Integer, Boolean, Object, Array, Any }

public sealed record ParamSpec(string Name, ParamType Type, bool Required, string Description);

/// <summary>
/// A registered primitive: the only things a workflow can run. Each declares its scope and parameters, which the
/// validator checks statically and the executor again at run time.
/// </summary>
public interface IAtomicAction
{
    string Name { get; }

    /// <summary>
    /// The behaviour version (B-4). A change that a stored workflow could notice (an output field, a rule, a scope) is a
    /// new version registered beside the old one, so a workflow keeps the behaviour it was verified with.
    /// </summary>
    int Version { get; }

    string Description { get; }
    ActionScope Scope { get; }
    IReadOnlyList<ParamSpec> Parameters { get; }

    /// <summary>Runs with resolved, type-checked parameters. Throws <see cref="ActionException"/> for expected failures.</summary>
    JsonNode? Execute(JsonObject parameters, ActionContext context);
}

/// <summary>Type checks shared by the validator (literal params) and the executor (resolved params).</summary>
public static class ParamTypes
{
    public static bool Matches(ParamType type, JsonNode? value) => type switch
    {
        ParamType.Any => true,
        ParamType.String => JsonValues.TypeOf(value) == "string",
        ParamType.Number => JsonValues.TypeOf(value) == "number",
        ParamType.Integer => JsonValues.IsInteger(value),
        ParamType.Boolean => JsonValues.TypeOf(value) == "boolean",
        ParamType.Object => value is JsonObject,
        ParamType.Array => value is JsonArray,
        _ => false,
    };
}

/// <summary>A small base: declared parameters plus typed getters.</summary>
public abstract class AtomicAction(string name, string description, ActionScope scope, params ParamSpec[] parameters) : IAtomicAction
{
    public string Name { get; } = name;
    public virtual int Version => 1;
    public string Description { get; } = description;
    public ActionScope Scope { get; } = scope;
    public IReadOnlyList<ParamSpec> Parameters { get; } = parameters;

    public abstract JsonNode? Execute(JsonObject parameters, ActionContext context);

    protected static ParamSpec Req(string name, ParamType type, string description = "") => new(name, type, true, description);
    protected static ParamSpec Opt(string name, ParamType type, string description = "") => new(name, type, false, description);

    protected static string Str(JsonObject p, string name) => p[name]!.GetValue<string>();
    protected static string? OptStr(JsonObject p, string name) => p[name]?.GetValue<string>();
    protected static decimal Dec(JsonObject p, string name) =>
        JsonValues.TryDecimal(p[name], out var d) ? d : throw new ActionException($"'{name}' doesn't fit a decimal");

    protected static JsonObject Obj(params (string Key, JsonNode? Value)[] members)
    {
        var o = new JsonObject();
        foreach (var (k, v) in members) o[k] = v;
        return o;
    }
}

// ---- http -------------------------------------------------------------------------------------------------------------

public sealed class HttpGet() : AtomicAction("http.get", "GET a URL on a declared host", ActionScope.HttpRead, Req("url", ParamType.String))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c)
    {
        var r = c.Fetch("GET", Str(p, "url"), null);
        return Obj(("status", r.Status), ("body", r.Body));
    }
}

public sealed class HttpPost() : AtomicAction("http.post", "POST a body to a URL on a declared host", ActionScope.HttpWrite,
                                              Req("url", ParamType.String), Req("body", ParamType.Any))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c)
    {
        string body = JsonValues.Interpolate(p["body"]);
        var r = c.Fetch("POST", Str(p, "url"), body);
        return Obj(("status", r.Status), ("body", r.Body));
    }
}

// ---- file -------------------------------------------------------------------------------------------------------------

public sealed class FileRead() : AtomicAction("file.read", "Read a UTF-8 text file under a declared root", ActionScope.FileRead, Req("path", ParamType.String))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c)
    {
        string text = c.ReadFile(Str(p, "path"));
        return Obj(("content", text), ("length", text.Length));
    }
}

public sealed class FileWrite() : AtomicAction("file.write", "Write a UTF-8 text file under a declared root", ActionScope.FileWrite,
                                               Req("path", ParamType.String), Req("content", ParamType.String))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c)
    {
        string path = Str(p, "path"), content = Str(p, "content");
        c.WriteFile(path, content);
        return Obj(("path", path), ("length", content.Length));
    }
}

public sealed class FileList() : AtomicAction("file.list", "List a directory under a declared root", ActionScope.FileRead, Req("path", ParamType.String))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c) =>
        Obj(("entries", new JsonArray(c.ListFiles(Str(p, "path")).Select(e => (JsonNode?)e).ToArray())));
}

// ---- json -------------------------------------------------------------------------------------------------------------

public sealed class JsonParse() : AtomicAction("json.parse", "Parse JSON text", ActionScope.None, Req("text", ParamType.String))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c)
    {
        try { return JsonValues.Parse(Str(p, "text")); }
        catch (JsonException e) { throw new ActionException($"not JSON: {e.Message}"); }
    }
}

public sealed class JsonStringify() : AtomicAction("json.stringify", "Serialize a value as JSON text", ActionScope.None,
                                                   Req("value", ParamType.Any), Opt("indent", ParamType.Boolean))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c) =>
        p["indent"]?.GetValue<bool>() == true ? JsonValues.ToIndented(p["value"]) : JsonValues.ToCompact(p["value"]);
}

public sealed class JsonGet() : AtomicAction("json.get", "Read a value at a path like a.b[0]", ActionScope.None,
                                             Req("value", ParamType.Any), Req("path", ParamType.String))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c) => JsonValues.Clone(JsonPath.Get(p["value"], Str(p, "path")));
}

public sealed class JsonMerge() : AtomicAction("json.merge", "Shallow-merge two objects (the second wins)", ActionScope.None,
                                               Req("a", ParamType.Object), Req("b", ParamType.Object))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c)
    {
        var merged = (JsonObject)p["a"]!.DeepClone();
        foreach (var (k, v) in (JsonObject)p["b"]!) merged[k] = JsonValues.Clone(v);
        return merged;
    }
}

/// <summary>Paths for json.get and templates: .name and [index] segments; only a leading name may omit its dot.</summary>
public static partial class JsonPath
{
    [GeneratedRegex(@"\G(?:\.?([A-Za-z_][A-Za-z0-9_]*)|\[(\d{1,6})\])")]
    private static partial Regex Segment();

    public static IReadOnlyList<object> Parse(string path)
    {
        var segments = new List<object>();
        int at = 0;
        while (at < path.Length)
        {
            var m = Segment().Match(path, at);
            if (!m.Success || m.Length == 0 || (at > 0 && m.Groups[1].Success && path[at] != '.'))
                throw new ActionException($"bad path '{path}' at {at}");
            segments.Add(m.Groups[1].Success ? m.Groups[1].Value : int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
            at += m.Length;
        }
        return segments;
    }

    public static JsonNode? Get(JsonNode? root, string path) => Get(root, Parse(path), path);

    public static JsonNode? Get(JsonNode? node, IReadOnlyList<object> segments, string display)
    {
        foreach (var s in segments)
        {
            node = s switch
            {
                string key when node is JsonObject o => o.TryGetPropertyValue(key, out var v) ? v : throw new ActionException($"'{display}': no field '{key}'"),
                int i when node is JsonArray a => i < a.Count ? a[i] : throw new ActionException($"'{display}': index {i} is past the end ({a.Count})"),
                _ => throw new ActionException($"'{display}': can't take {s} of a {JsonValues.TypeOf(node)}"),
            };
        }
        return node;
    }
}

// ---- math -------------------------------------------------------------------------------------------------------------

public sealed class MathEval() : AtomicAction("math.eval", "Evaluate arithmetic exactly (decimal)", ActionScope.None,
                                              Req("expr", ParamType.String), Opt("variables", ParamType.Object))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c)
    {
        var vars = new Dictionary<string, decimal>(StringComparer.Ordinal);
        if (p["variables"] is JsonObject v)
            foreach (var (k, value) in v)
                vars[k] = JsonValues.TryDecimal(value, out var d) ? d : throw new ActionException($"variable '{k}' is not a number");
        try { return Obj(("value", JsonValues.Number(ExactMath.Evaluate(Str(p, "expr"), vars)))); }
        catch (MathException e) { throw new ActionException(e.Message); }
    }
}

public sealed class MathSum() : AtomicAction("math.sum", "Sum an array of numbers exactly", ActionScope.None, Req("values", ParamType.Array))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c)
    {
        decimal total = 0;
        foreach (var v in (JsonArray)p["values"]!)
            total += JsonValues.TryDecimal(v, out var d) ? d : throw new ActionException("math.sum: every value must be a number");
        return Obj(("value", JsonValues.Number(total)));
    }
}

// ---- text -------------------------------------------------------------------------------------------------------------

public sealed class TextUpper() : AtomicAction("text.upper", "Upper-case (invariant culture)", ActionScope.None, Req("text", ParamType.String))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c) => Str(p, "text").ToUpperInvariant();
}

public sealed class TextLower() : AtomicAction("text.lower", "Lower-case (invariant culture)", ActionScope.None, Req("text", ParamType.String))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c) => Str(p, "text").ToLowerInvariant();
}

public sealed class TextReplace() : AtomicAction("text.replace", "Replace every occurrence of a literal string", ActionScope.None,
                                                 Req("text", ParamType.String), Req("find", ParamType.String), Req("with", ParamType.String))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c)
    {
        string find = Str(p, "find");
        if (find.Length == 0) throw new ActionException("'find' can't be empty");
        return Str(p, "text").Replace(find, Str(p, "with"), StringComparison.Ordinal);
    }
}

public sealed class TextConcat() : AtomicAction("text.concat", "Join values into one string", ActionScope.None,
                                                Req("parts", ParamType.Array), Opt("separator", ParamType.String))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c) =>
        string.Join(OptStr(p, "separator") ?? "", ((JsonArray)p["parts"]!).Select(JsonValues.Interpolate));
}

public sealed class TextSplit() : AtomicAction("text.split", "Split on a literal separator", ActionScope.None,
                                               Req("text", ParamType.String), Req("separator", ParamType.String))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c)
    {
        string sep = Str(p, "separator");
        if (sep.Length == 0) throw new ActionException("'separator' can't be empty");
        return new JsonArray(Str(p, "text").Split(sep).Select(s => (JsonNode?)s).ToArray());
    }
}

public sealed class TextTrim() : AtomicAction("text.trim", "Trim surrounding whitespace", ActionScope.None, Req("text", ParamType.String))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c) => Str(p, "text").Trim();
}

public sealed class TextWordCount() : AtomicAction("text.word_count", "Count whitespace-separated words", ActionScope.None, Req("text", ParamType.String))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c) =>
        Obj(("count", Str(p, "text").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length));
}

public sealed class TextLength() : AtomicAction("text.length", "Length in UTF-16 code units", ActionScope.None, Req("text", ParamType.String))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c) => Obj(("length", Str(p, "text").Length));
}

// ---- schedule ---------------------------------------------------------------------------------------------------------

public sealed class ScheduleNext() : AtomicAction("schedule.next", "Next fire time of a cron schedule (UTC)", ActionScope.None,
                                                  Req("cron", ParamType.String), Opt("after", ParamType.String))
{
    public override JsonNode? Execute(JsonObject p, ActionContext c)
    {
        if (!Cron.TryParse(Str(p, "cron"), out var cron, out var error)) throw new ActionException(error!);
        var after = c.Clock.Now;
        if (OptStr(p, "after") is { } a &&
            !DateTimeOffset.TryParse(a, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out after))
            throw new ActionException($"'{a}' is not a date-time");
        return Obj(("next", cron!.Next(after).ToString("yyyy-MM-dd'T'HH:mm'Z'", CultureInfo.InvariantCulture)));
    }
}

/// <summary>The registered primitives. Only these can appear in a workflow.</summary>
/// <summary>
/// An action reference as a workflow writes it: <c>name@N</c>, or a bare name, which means <c>@1</c> (never "the latest":
/// a workflow verified against one behaviour must not silently get another). Versions are 1–999 without leading zeros.
/// </summary>
public readonly record struct ActionRef(string Name, int Version)
{
    public const int MaxVersion = 999;

    public override string ToString() => $"{Name}@{Version}";

    public static ActionRef? Parse(string text)
    {
        int at = text.IndexOf('@');
        if (at < 0) return new ActionRef(text, 1);
        string digits = text[(at + 1)..];
        if (digits.Length is 0 or > 3 || digits[0] == '0' || !digits.All(char.IsAsciiDigit)) return null;
        return new ActionRef(text[..at], int.Parse(digits, CultureInfo.InvariantCulture));
    }
}

/// <summary>
/// The registered primitives, keyed by name and version. Every version an active workflow uses stays registered: a
/// workflow that names a version this build lacks is refused at validation and load, never run with another version.
/// </summary>
public sealed class ActionRegistry
{
    private readonly Dictionary<(string Name, int Version), IAtomicAction> _actions = new();

    public ActionRegistry(IEnumerable<IAtomicAction> actions)
    {
        foreach (var a in actions)
        {
            if (a.Version is < 1 or > ActionRef.MaxVersion) throw new ArgumentException($"action '{a.Name}' has version {a.Version}, outside 1..{ActionRef.MaxVersion}");
            if (!_actions.TryAdd((a.Name, a.Version), a)) throw new ArgumentException($"action '{a.Name}@{a.Version}' registered twice");
        }
    }

    public static ActionRegistry Default() => new IAtomicAction[]
    {
        new HttpGet(), new HttpPost(), new FileRead(), new FileWrite(), new FileList(), new JsonParse(), new JsonStringify(),
        new JsonGet(), new JsonMerge(), new MathEval(), new MathSum(), new TextUpper(), new TextLower(), new TextReplace(),
        new TextConcat(), new TextSplit(), new TextTrim(), new TextWordCount(), new TextLength(), new ScheduleNext(),
    }.Pipe(a => new ActionRegistry(a));

    /// <summary>The action a reference names (<c>name</c> = <c>name@1</c>), or null: no fallback to another version.</summary>
    public IAtomicAction? Find(string reference) =>
        ActionRef.Parse(reference) is { } r ? _actions.GetValueOrDefault((r.Name, r.Version)) : null;

    /// <summary>Why a reference resolves to nothing, with a suggestion when one is close; null when it resolves.</summary>
    public string? Problem(string reference)
    {
        if (Find(reference) is not null) return null;
        if (ActionRef.Parse(reference) is not { } r) return $"'{reference}' is not an action reference (name or name@N, N = 1–{ActionRef.MaxVersion})";
        var versions = _actions.Keys.Where(k => k.Name == r.Name).Select(k => k.Version).Order().ToList();
        if (versions.Count > 0)
            return $"{r.Name} has no version {r.Version} (registered: {string.Join(", ", versions.Select(v => "@" + v))}); a version an active workflow uses must stay registered";
        return $"no registered action '{reference}'" + Suggest.DidYouMean(r.Name, Names);
    }

    /// <summary>Every registered version, by name then version.</summary>
    public IEnumerable<IAtomicAction> All => _actions.Values.OrderBy(a => a.Name, StringComparer.Ordinal).ThenBy(a => a.Version);

    /// <summary>The distinct action names, ordinal order.</summary>
    public IEnumerable<string> Names => _actions.Keys.Select(k => k.Name).Distinct().Order(StringComparer.Ordinal);
}

internal static class PipeExtensions
{
    public static TOut Pipe<TIn, TOut>(this TIn value, Func<TIn, TOut> f) => f(value);
}
