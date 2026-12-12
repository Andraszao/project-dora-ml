using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Doryn.Automation.Json;

/// <summary>Small, deterministic helpers over <see cref="JsonNode"/>.</summary>
public static class JsonValues
{
    // Relaxed escaping keeps quotes as \" and non-ASCII as itself; output is data, never embedded in HTML.
    private static readonly JsonSerializerOptions Compact = new() { WriteIndented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>System.Text.Json's default nesting limit, used unless a caller asks for less.</summary>
    public const int DefaultMaxDepth = 64;

    /// <summary>
    /// The only JSON parser in src/ and tools/ (gate 0 checks). It takes RFC 8259 text under I-JSON's rules for names
    /// and strings (RFC 7493 §2.1–2.3): no object repeats a key, and every key and string is valid Unicode. Anything
    /// else is a <see cref="JsonException"/> naming where it is. System.Text.Json accepts all of these and fails on
    /// first use instead (a repeated key throws ArgumentException when the object is read, a bad string
    /// InvalidOperationException), which a <c>catch (JsonException)</c> doesn't see.
    /// </summary>
    public static JsonNode? Parse(string text, int maxDepth = DefaultMaxDepth)
    {
        var options = new JsonDocumentOptions { MaxDepth = maxDepth };
        JsonDocument document;
        try { document = JsonDocument.Parse(text, options); }
        catch (ArgumentException e) { throw new JsonException($"the text is not valid Unicode ({e.Message})", e); }
        using (document) Check(document.RootElement);
        return JsonNode.Parse(text, documentOptions: options);
    }

    /// <summary>As <see cref="Parse(string, int)"/>, for UTF-8 bytes.</summary>
    public static JsonNode? Parse(ReadOnlyMemory<byte> utf8, int maxDepth = DefaultMaxDepth)
    {
        var options = new JsonDocumentOptions { MaxDepth = maxDepth };
        using (var document = JsonDocument.Parse(utf8, options)) Check(document.RootElement);
        return JsonNode.Parse(utf8.Span, documentOptions: options);
    }

    /// <summary>
    /// For scoring only (PATHWAY §8): the string values of <paramref name="key"/> among the top-level members of a JSON
    /// object, read without the unique-key rule, in document order. Empty when the text isn't JSON syntax or its root
    /// isn't an object. Nothing that runs may use this; it reads what a refused text claimed to be.
    /// </summary>
    public static IReadOnlyList<string> TopLevelStrings(string text, string key)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = DefaultMaxDepth }); }
        catch (Exception e) when (e is JsonException or ArgumentException) { return []; }
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object) return [];
            var found = new List<string>();
            foreach (var member in document.RootElement.EnumerateObject())
            {
                if (!member.NameEquals(key) || member.Value.ValueKind != JsonValueKind.String) continue;
                try { found.Add(member.Value.GetString()!); }
                catch (InvalidOperationException) { /* not Unicode: claims nothing */ }
            }
            return found;
        }
    }

    private static void Check(JsonElement root)
    {
        var path = new List<object>();
        try { Check(root, path); }
        catch (InvalidOperationException e) { throw new JsonException($"a key or string at {At(path)} is not valid Unicode ({e.Message})", e); }
    }

    // Decodes every key and string once, in document order, so the first problem reported is the first in the text.
    private static void Check(JsonElement element, List<object> path)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var member in element.EnumerateObject())
                {
                    string name = member.Name;
                    if (!seen.Add(name)) throw new JsonException($"duplicate key \"{name}\" in the object at {At(path)}");
                    path.Add(name);
                    Check(member.Value, path);
                    path.RemoveAt(path.Count - 1);
                }
                break;
            case JsonValueKind.Array:
                int index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    path.Add(index++);
                    Check(item, path);
                    path.RemoveAt(path.Count - 1);
                }
                break;
            case JsonValueKind.String:
                _ = element.GetString();
                break;
        }
    }

    private static string At(List<object> path) =>
        "$" + string.Concat(path.Select(p => p is int i ? $"[{i.ToString(CultureInfo.InvariantCulture)}]" : $".{p}"));

    public static string ToCompact(JsonNode? node) => node is null ? "null" : node.ToJsonString(Compact);
    public static string ToIndented(JsonNode? node) => node is null ? "null" : node.ToJsonString(Indented);

    /// <summary>The JSON type: "null", "boolean", "number", "string", "array" or "object".</summary>
    public static string TypeOf(JsonNode? node) => node switch
    {
        null => "null",
        JsonObject => "object",
        JsonArray => "array",
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.String => "string",
            JsonValueKind.Number => "number",
            JsonValueKind.True or JsonValueKind.False => "boolean",
            _ => "null",
        },
        _ => "null",
    };

    public static bool IsInteger(JsonNode? node) =>
        TypeOf(node) == "number" && TryDecimal(node, out var d) && d == decimal.Truncate(d);

    /// <summary>The number as a decimal, if it fits (|x| &lt; 7.9e28).</summary>
    public static bool TryDecimal(JsonNode? node, out decimal value)
    {
        value = 0;
        if (TypeOf(node) != "number") return false;
        return decimal.TryParse(ToCompact(node), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    public static double AsDouble(JsonNode? node) => double.Parse(ToCompact(node), NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>Structural equality. Numbers compare by value (1 = 1.0), object member order doesn't matter.</summary>
    public static bool DeepEquals(JsonNode? a, JsonNode? b)
    {
        string ta = TypeOf(a), tb = TypeOf(b);
        if (ta != tb) return false;
        switch (ta)
        {
            case "null": return true;
            case "boolean": return a!.GetValue<bool>() == b!.GetValue<bool>();
            case "string": return a!.GetValue<string>() == b!.GetValue<string>();
            case "number":
                if (TryDecimal(a, out var da) && TryDecimal(b, out var db)) return da == db;
                return AsDouble(a) == AsDouble(b);
            case "array":
                var xa = (JsonArray)a!;
                var xb = (JsonArray)b!;
                return xa.Count == xb.Count && xa.Zip(xb).All(p => DeepEquals(p.First, p.Second));
            default:
                var oa = (JsonObject)a!;
                var ob = (JsonObject)b!;
                return oa.Count == ob.Count && oa.All(kv => ob.TryGetPropertyValue(kv.Key, out var other) && DeepEquals(kv.Value, other));
        }
    }

    /// <summary>Text for interpolating into a string: strings as themselves, everything else as compact JSON.</summary>
    public static string Interpolate(JsonNode? node) => TypeOf(node) == "string" ? node!.GetValue<string>() : ToCompact(node);

    public static JsonNode? Clone(JsonNode? node) => node?.DeepClone();

    public static JsonNode Number(decimal value) => JsonValue.Create(Normalize(value));

    /// <summary>Drops trailing fractional zeros (2.50 → 2.5, 4.0 → 4).</summary>
    public static decimal Normalize(decimal value) => value / 1.0000000000000000000000000000m;
}
