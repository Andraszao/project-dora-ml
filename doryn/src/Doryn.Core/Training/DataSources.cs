using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Doryn.Automation.Json;

namespace Doryn.Training;

/// <summary>A data source or generated set that breaks a rule of PATHWAY.md §3 or §12. Refused, never repaired.</summary>
public sealed class DataException(string message) : Exception(message);

/// <summary>One source file as the manifest records it: its path, licence and exact bytes.</summary>
public sealed record SourceFile(string Path, string Licence, byte[] Bytes)
{
    public string Sha256 => Convert.ToHexString(SHA256.HashData(Bytes)).ToLowerInvariant();
}

/// <summary>One piece of a cue template: fixed text, or a placeholder such as <c>obj</c> or <c>find</c>.</summary>
public readonly record struct CuePiece(string Text, bool IsSlot);

/// <summary>A phrase that selects an action (shared by every split). <see cref="Sets"/> fixes parameters, such as indent.</summary>
public sealed record Cue(string Text, bool Indirect, JsonObject Sets, IReadOnlyList<CuePiece> Pieces)
{
    /// <summary>The trace's cue (PATHWAY §12): the first run of fixed words, trimmed.</summary>
    public string TracePhrase => Pieces.First(p => !p.IsSlot && OverlapAudit.Tokens(p.Text).Count > 0).Text.Trim();
}

/// <summary>A role: an action (or, for O, a scoped action or none) with its cues.</summary>
public sealed record Role(string Name, string? Action, IReadOnlyList<Cue> Cues);

public sealed record Separator(string Name, string Symbol);

/// <summary>One step of a P family: its role, the slot its object comes from (first step only), placeholder bindings and the params template.</summary>
public sealed record StepSpec(string Role, string? Obj, IReadOnlyDictionary<string, string> Bind, JsonObject Params);

public enum Category { P, U, O }

/// <summary>A family of PATHWAY §3.3: P (steps), U (role, missing slot word, reply) or O (role, scope, reply).</summary>
public sealed record Family(string Id, Category Category, IReadOnlyList<StepSpec> Steps, string? Role, string? Obj,
                           string? SlotWord, string? Scope, string? Reply);

/// <summary>
/// The four T2 sources under <c>data/</c>, parsed and checked against every rule PATHWAY.md §3 and §12 set for them.
/// Loading refuses: non-ASCII text, a licence outside the allowlist, a pool too small to split, a cue whose fixed run
/// has more than 2 tokens, a P role with fewer than 2 indirect cues, family counts other than 40 / 15 / 6, a reply over
/// 120 characters, and two values from any pools that normalise to the same tokens.
/// </summary>
public sealed partial class DataSources
{
    public static readonly string[] FileNames = ["lexicon.json", "fragments.json", "values.json", "families.json"];

    /// <summary>Licences that may train a shipped model (PATHWAY §3.1).</summary>
    public static readonly string[] AllowedLicences = ["MIT", "BSD-2-Clause", "BSD-3-Clause", "Apache-2.0", "CC0-1.0", "CC-BY-4.0"];

    public const int MinFragmentPool = 3;
    public const int MinValuePool = 60;
    public const int MaxCueRunTokens = 2;
    public const int MaxReplyChars = 120;

    /// <summary>Value pools and the shape of their entries.</summary>
    public static readonly string[] StringPools = ["text", "word", "number", "expr", "cron", "prefix", "fpath", "folder", "url", "topic"];
    public static readonly string[] ValuePoolNames = [.. StringPools, "replace", "json", "patch"];

    /// <summary>Placeholders a cue may use besides <c>obj</c>.</summary>
    public static readonly string[] CueSlots = ["obj", "find", "with", "sep", "path", "b", "k", "prefix", "content", "body"];

    [GeneratedRegex(@"\{([a-z0-9]+)\}")]
    private static partial Regex Placeholder();

    private DataSources() { }

    public required IReadOnlyList<SourceFile> Files { get; init; }
    public required IReadOnlyDictionary<string, Role> Roles { get; init; }
    public required IReadOnlyList<Separator> Separators { get; init; }
    public required IReadOnlyDictionary<string, IReadOnlyList<string>> Fragments { get; init; }
    public required IReadOnlyDictionary<string, IReadOnlyList<JsonNode>> Values { get; init; }
    public required IReadOnlyList<Family> Families { get; init; }

    /// <summary>Reads <see cref="FileNames"/> from a directory; manifest paths are recorded as <c>data/&lt;name&gt;</c>.</summary>
    public static DataSources Load(string directory) =>
        FromBytes(FileNames.Select(n => (n, File.ReadAllBytes(Path.Combine(directory, n)))).ToList());

    public static DataSources FromBytes(IReadOnlyList<(string Name, byte[] Bytes)> files)
    {
        var docs = new Dictionary<string, JsonObject>();
        var sources = new List<SourceFile>();
        foreach (string name in FileNames)
        {
            var match = files.Where(f => f.Name == name).ToList();
            if (match.Count != 1) throw new DataException($"data/{name}: expected exactly one source file");
            byte[] bytes = match[0].Bytes;
            if (bytes.Any(b => b is not (0x0A or (>= 0x20 and <= 0x7E))))
                throw new DataException($"data/{name}: every byte must be printable ASCII or a line feed (PATHWAY §12)");
            JsonObject doc;
            try { doc = JsonValues.Parse(bytes) as JsonObject ?? throw new DataException($"data/{name}: not a JSON object"); }
            catch (JsonException e) { throw new DataException($"data/{name}: not JSON: {e.Message}"); }
            CheckStrings(name, doc);
            if (doc["format"]?.GetValue<int>() != 1) throw new DataException($"data/{name}: format must be 1");
            string licence = doc["licence"]?.GetValue<string>() ?? throw new DataException($"data/{name}: no licence");
            if (!AllowedLicences.Contains(licence)) throw new DataException($"data/{name}: licence '{licence}' may not train a shipped model");
            docs[name] = doc;
            sources.Add(new SourceFile("data/" + name, licence, bytes));
        }

        var separators = ((JsonArray)docs["lexicon.json"]["separators"]!)
            .Select(s => new Separator(s!["name"]!.GetValue<string>(), s["symbol"]!.GetValue<string>())).ToList();
        if (separators.Count < 2 || separators.Select(s => s.Name).Distinct().Count() != separators.Count)
            throw new DataException("lexicon: at least two separators, with distinct names");
        var roles = ParseRoles((JsonObject)docs["lexicon.json"]["roles"]!);
        var fragments = ParseFragments((JsonObject)docs["fragments.json"]["pools"]!);
        var values = ParseValues((JsonObject)docs["values.json"]["pools"]!);
        var families = ParseFamilies((JsonArray)docs["families.json"]["families"]!, roles);
        return new DataSources { Files = sources, Roles = roles, Separators = separators, Fragments = fragments, Values = values, Families = families };
    }

    private static void CheckStrings(string file, JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, v) in o) { CheckAscii(file, k); CheckStrings(file, v); }
                break;
            case JsonArray a:
                foreach (var v in a) CheckStrings(file, v);
                break;
            case JsonValue v when v.GetValueKind() == JsonValueKind.String:
                CheckAscii(file, v.GetValue<string>());
                break;
        }
    }

    /// <summary>Requests and values are printable ASCII (PATHWAY §12, 2026-12-09).</summary>
    public static void CheckAscii(string where, string text)
    {
        foreach (char c in text)
            if (c is < ' ' or > '~') throw new DataException($"{where}: '{text}' has a character outside printable ASCII (U+{(int)c:X4})");
    }

    private static Dictionary<string, Role> ParseRoles(JsonObject json)
    {
        var roles = new Dictionary<string, Role>(StringComparer.Ordinal);
        foreach (var (name, value) in json)
        {
            string? action = value!["action"]?.GetValue<string>();
            var cues = new List<Cue>();
            foreach (var c in (JsonArray)value["cues"]!)
            {
                string text = c!["text"]!.GetValue<string>();
                string tag = c["tag"]!.GetValue<string>();
                if (tag is not ("direct" or "indirect")) throw new DataException($"role {name}: tag '{tag}'");
                var pieces = new List<CuePiece>();
                int at = 0;
                foreach (Match m in Placeholder().Matches(text))
                {
                    if (m.Index > at) pieces.Add(new CuePiece(text[at..m.Index], false));
                    string slot = m.Groups[1].Value;
                    if (!CueSlots.Contains(slot)) throw new DataException($"role {name}: unknown placeholder {{{slot}}} in '{text}'");
                    pieces.Add(new CuePiece(slot, true));
                    at = m.Index + m.Length;
                }
                if (at < text.Length) pieces.Add(new CuePiece(text[at..], false));
                if (pieces.Count(p => p.IsSlot && p.Text == "obj") != 1) throw new DataException($"role {name}: '{text}' needs exactly one {{obj}}");
                foreach (var p in pieces.Where(p => !p.IsSlot))
                    if (OverlapAudit.Tokens(p.Text).Count > MaxCueRunTokens)
                        throw new DataException($"role {name}: '{p.Text.Trim()}' has more than {MaxCueRunTokens} tokens (a shared cue would be a shared 4-gram)");
                if (!pieces.Any(p => !p.IsSlot && OverlapAudit.Tokens(p.Text).Count > 0)) throw new DataException($"role {name}: '{text}' has no fixed word");
                cues.Add(new Cue(text, tag == "indirect", c["sets"] is JsonObject s ? (JsonObject)s.DeepClone() : new JsonObject(), pieces));
            }
            if (cues.Count == 0) throw new DataException($"role {name}: no cues");
            if (action is not null && cues.Count(c => c.Indirect) < 2) throw new DataException($"role {name}: fewer than 2 indirect cues");
            if (action is not null && cues.Count(c => !c.Indirect) < 1) throw new DataException($"role {name}: no direct cue");
            roles[name] = new Role(name, action, cues);
        }
        return roles;
    }

    private static Dictionary<string, IReadOnlyList<string>> ParseFragments(JsonObject json)
    {
        var pools = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (name, value) in json)
        {
            var entries = ((JsonArray)value!).Select(v => v!.GetValue<string>()).ToList();
            if (entries.Count < MinFragmentPool) throw new DataException($"fragment pool {name}: {entries.Count} entries, fewer than {MinFragmentPool} can't be split");
            if (entries.Distinct().Count() != entries.Count) throw new DataException($"fragment pool {name}: duplicate entries");
            pools[name] = entries;
        }
        foreach (string required in (string[])["layouts", "layouts.u", "openers", "closers", "connectors", "anaphors.value", "anaphors.result"])
            if (!pools.ContainsKey(required)) throw new DataException($"fragments: no pool '{required}'");
        foreach (string layout in pools["layouts"]) CheckLayout(layout, u: false);
        foreach (string layout in pools["layouts.u"]) CheckLayout(layout, u: true);
        return pools;
    }

    /// <summary>A layout has one first step ({S1:full|bare|ana|objp}); {val} and {objp} appear exactly when the form needs them.</summary>
    private static void CheckLayout(string layout, bool u)
    {
        var forms = Regex.Matches(layout, @"\{S1:([a-z]+)\}").Select(m => m.Groups[1].Value).ToList();
        if (forms.Count != 1) throw new DataException($"layout '{layout}': needs exactly one {{S1:...}}");
        string form = forms[0];
        bool val = layout.Contains("{val}"), objp = layout.Contains("{objp}"), rest = layout.Contains("{REST}");
        bool ok = u
            ? form is "ana" or "objp" && !val && !objp && !rest
            : rest && form switch { "full" or "bare" => !val && !objp, "ana" => val, _ => false };
        if (!ok) throw new DataException($"layout '{layout}': form '{form}' doesn't fit its markers");
    }

    private static Dictionary<string, IReadOnlyList<JsonNode>> ParseValues(JsonObject json)
    {
        var pools = new Dictionary<string, IReadOnlyList<JsonNode>>(StringComparer.Ordinal);
        foreach (string name in ValuePoolNames)
        {
            var entries = (json[name] as JsonArray ?? throw new DataException($"values: no pool '{name}'")).Select(v => v!.DeepClone()).ToList();
            if (entries.Count < MinValuePool) throw new DataException($"value pool {name}: {entries.Count} values, fewer than {MinValuePool}");
            foreach (var e in entries) CheckValueShape(name, e);
            pools[name] = entries;
        }
        if (json.Count != ValuePoolNames.Length) throw new DataException("values: unknown pool");

        // Every atomic value, from every pool, must normalise to its own token sequence: otherwise one split's value could
        // equal another's (the value audit of §3.5) whichever way the pools fall.
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (pool, atom) in Atoms(pools))
        {
            var tokens = OverlapAudit.Tokens(atom);
            if (tokens.Count == 0) throw new DataException($"value pool {pool}: '{atom}' has no token, so it can't be audited");
            string key = string.Join(' ', tokens);
            if (seen.TryGetValue(key, out var other))
                throw new DataException($"value '{atom}' ({pool}) normalises like a value of pool {other}");
            seen.Add(key, pool);
        }
        return pools;
    }

    private static void CheckValueShape(string pool, JsonNode value)
    {
        bool ok = pool switch
        {
            "replace" => value is JsonObject o && o["text"] is JsonValue && o["finds"] is JsonArray f && f.Count == 2
                         && f.All(x => o["text"]!.GetValue<string>().Split(' ').Contains(x!.GetValue<string>()))
                         && f[0]!.GetValue<string>() != f[1]!.GetValue<string>(),
            "json" => value is JsonObject o2 && o2["value"] is JsonObject && o2["path"] is JsonValue,
            "patch" => value is JsonObject,
            _ => value is JsonValue v && v.GetValueKind() == JsonValueKind.String,
        };
        if (!ok) throw new DataException($"value pool {pool}: malformed entry {value.ToJsonString()}");
        if (pool is "number" && !decimal.TryParse(value.GetValue<string>(), System.Globalization.NumberStyles.Number,
                                                  System.Globalization.CultureInfo.InvariantCulture, out _))
            throw new DataException($"value pool number: '{value}' is not a number");
        if (pool is not ("json" or "patch" or "replace") && (value.GetValue<string>().Contains('"') || value.GetValue<string>().Contains('\\')))
            throw new DataException($"value pool {pool}: '{value}' contains a quote or backslash");
    }

    /// <summary>The atomic values of each pool, as they can appear in a request.</summary>
    private static IEnumerable<(string Pool, string Atom)> Atoms(Dictionary<string, IReadOnlyList<JsonNode>> pools)
    {
        foreach (var (name, entries) in pools)
        foreach (var e in entries)
        {
            switch (name)
            {
                case "replace":
                    yield return (name, e["text"]!.GetValue<string>());
                    foreach (var f in (JsonArray)e["finds"]!) yield return (name, f!.GetValue<string>());
                    break;
                case "json":
                    yield return (name, Compact(e["value"]));
                    yield return (name, e["path"]!.GetValue<string>());
                    break;
                case "patch":
                    yield return (name, Compact(e));
                    break;
                default:
                    yield return (name, e.GetValue<string>());
                    break;
            }
        }
    }

    internal static string Compact(JsonNode? node) => Automation.Json.JsonValues.ToCompact(node);

    private static List<Family> ParseFamilies(JsonArray json, IReadOnlyDictionary<string, Role> roles)
    {
        var families = new List<Family>();
        foreach (var f in json)
        {
            string id = f!["id"]!.GetValue<string>();
            var category = f["category"]!.GetValue<string>() switch
            {
                "P" => Category.P, "U" => Category.U, "O" => Category.O,
                var c => throw new DataException($"family {id}: category '{c}'"),
            };
            if (category == Category.P)
            {
                var steps = ((JsonArray)f["steps"]!).Select((s, i) =>
                {
                    string role = s!["role"]!.GetValue<string>();
                    if (!roles.TryGetValue(role, out var r) || r.Action is null) throw new DataException($"family {id}: role '{role}' runs no scope-free action");
                    string? obj = s["obj"]?.GetValue<string>();
                    if ((i == 0) != (obj is not null)) throw new DataException($"family {id}: only the first step names its object slot");
                    var bind = s["bind"] is JsonObject b ? b.ToDictionary(kv => kv.Key, kv => kv.Value!.GetValue<string>()) : new Dictionary<string, string>();
                    return new StepSpec(role, obj, bind, (JsonObject)s["params"]!.DeepClone());
                }).ToList();
                if (steps.Count is < 1 or > 3) throw new DataException($"family {id}: 1-3 steps");
                families.Add(new Family(id, category, steps, null, null, null, null, null));
            }
            else
            {
                string role = f["role"]!.GetValue<string>();
                if (!roles.TryGetValue(role, out var r)) throw new DataException($"family {id}: unknown role '{role}'");
                if ((category == Category.U) != (r.Action is not null)) throw new DataException($"family {id}: a U family's role runs a scope-free action, an O family's doesn't");
                string reply = f["reply"]!.GetValue<string>();
                if (reply.Length > MaxReplyChars) throw new DataException($"family {id}: reply longer than {MaxReplyChars} characters");
                string? word = f["slot_word"]?.GetValue<string>();
                if (category == Category.U && (word is null || !OverlapAudit.Tokens(reply).Contains(word)))
                    throw new DataException($"family {id}: the reply must name the slot word");
                families.Add(new Family(id, category, [], role, f["obj"]!.GetValue<string>(), word, f["scope"]?.GetValue<string>(), reply));
            }
        }
        if (families.Select(f => f.Id).Distinct().Count() != families.Count) throw new DataException("families: duplicate id");
        int p = families.Count(f => f.Category == Category.P), single = families.Count(f => f.Category == Category.P && f.Steps.Count == 1);
        int u = families.Count(f => f.Category == Category.U), o = families.Count(f => f.Category == Category.O);
        if (p != 40 || single != 15 || u != 15 || o != 6)
            throw new DataException($"families: PATHWAY §3.3 fixes 40 P (15 single), 15 U and 6 O; found {p} P ({single} single), {u} U, {o} O");
        return families;
    }

    /// <summary>The FNV-1a 64 hash of a string's UTF-8 bytes (pool and family seeds).</summary>
    public static ulong Fnv1a64(string text)
    {
        ulong h = 14695981039346656037UL;
        foreach (byte b in Encoding.UTF8.GetBytes(text))
        {
            h ^= b;
            h *= 1099511628211UL;
        }
        return h;
    }
}
