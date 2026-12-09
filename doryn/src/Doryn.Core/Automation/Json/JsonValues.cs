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
