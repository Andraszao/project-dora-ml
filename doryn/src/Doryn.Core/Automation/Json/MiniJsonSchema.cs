using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Doryn.Automation.Json;

/// <summary>A schema that uses something <see cref="MiniJsonSchema"/> doesn't implement, or is malformed.</summary>
public sealed class SchemaException(string message) : Exception(message);

/// <summary>
/// The subset of JSON Schema 2020-12 that DORYN's schemas use: type, enum, const, properties, required,
/// additionalProperties, items, minItems, maxItems, minLength, maxLength, pattern, minimum, maximum, oneOf, $ref (local
/// "#/$defs/…"), $defs, and the annotations $schema, $id, title, description. Loading a schema that uses any other
/// keyword fails, so a schema file can never promise a check that isn't made.
/// </summary>
public sealed class MiniJsonSchema
{
    private static readonly HashSet<string> Known =
    [
        "$schema", "$id", "title", "description", "$defs", "$ref", "type", "enum", "const", "properties", "required",
        "additionalProperties", "items", "minItems", "maxItems", "minLength", "maxLength", "pattern", "minimum", "maximum", "oneOf",
    ];

    private static readonly HashSet<string> Types = ["null", "boolean", "number", "integer", "string", "array", "object"];

    private readonly JsonNode _root;
    private readonly bool _allowReferences;
    private readonly Dictionary<string, Regex> _patterns = [];

    private MiniJsonSchema(JsonNode root, bool allowReferences = true)
    {
        _root = root;
        _allowReferences = allowReferences;
        Check(root, "#");
    }

    public static MiniJsonSchema Parse(string json) =>
        new(JsonValues.Parse(json) ?? throw new SchemaException("a schema can't be null"));

    /// <summary>
    /// An author-supplied schema held inside another document (a workflow's output_schema); the node is copied.
    /// <c>$ref</c> and <c>$defs</c> are refused, so the schema is a tree and checking a value costs at most
    /// (schema size × value size): a contract can't recurse or blow up.
    /// </summary>
    public static MiniJsonSchema FromNode(JsonNode node) => new(node.DeepClone(), allowReferences: false);

    /// <summary>One of the schemas compiled into Doryn.Core (from doryn/schemas/).</summary>
    public static MiniJsonSchema Embedded(string fileName)
    {
        using var stream = typeof(MiniJsonSchema).Assembly.GetManifestResourceStream("schemas/" + fileName)
                           ?? throw new SchemaException($"no embedded schema {fileName}");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    public static MiniJsonSchema Workflow => _workflow.Value;
    public static MiniJsonSchema ActionPlan => _plan.Value;
    private static readonly Lazy<MiniJsonSchema> _workflow = new(() => Embedded("workflow.schema.json"));
    private static readonly Lazy<MiniJsonSchema> _plan = new(() => Embedded("action-plan.schema.json"));

    /// <summary>Every violation, each prefixed with the instance location ($ = the root).</summary>
    public IReadOnlyList<string> Validate(JsonNode? instance)
    {
        var errors = new List<string>();
        Apply(_root, instance, "$", errors);
        return errors;
    }

    // ---- loading ---------------------------------------------------------------------------------------------------

    private void Check(JsonNode schema, string where)
    {
        if (schema is JsonValue v && JsonValues.TypeOf(v) == "boolean") return;
        if (schema is not JsonObject o) throw new SchemaException($"{where}: a schema must be an object or a boolean");
        foreach (var (key, value) in o)
        {
            if (!Known.Contains(key)) throw new SchemaException($"{where}: keyword '{key}' is not implemented by MiniJsonSchema");
            if (!_allowReferences && key is "$ref" or "$defs")
                throw new SchemaException($"{where}: '{key}' isn't allowed here (an embedded schema must be a plain tree)");
            switch (key)
            {
                case "minLength" or "maxLength" or "minItems" or "maxItems":
                    // TryGetValue, not IsInteger: Apply reads these with GetValue<int>, which refuses 3.0.
                    if (value is not JsonValue count || !count.TryGetValue<int>(out int bound) || bound < 0)
                        throw new SchemaException($"{where}/{key}: must be a non-negative integer");
                    break;
                case "minimum" or "maximum":
                    if (JsonValues.TypeOf(value) != "number") throw new SchemaException($"{where}/{key}: must be a number");
                    break;
                case "required":
                    if (value is not JsonArray req || req.Any(n => JsonValues.TypeOf(n) != "string"))
                        throw new SchemaException($"{where}/required: must be an array of strings");
                    break;
                case "enum":
                    if (value is not JsonArray { Count: > 0 }) throw new SchemaException($"{where}/enum: must be a non-empty array");
                    break;
                case "properties":
                case "$defs":
                    if (value is not JsonObject members) throw new SchemaException($"{where}/{key}: must be an object");
                    foreach (var (name, sub) in members) Check(sub ?? throw new SchemaException($"{where}/{key}/{name}: null"), $"{where}/{key}/{name}");
                    break;
                case "additionalProperties":
                case "items":
                    Check(value ?? throw new SchemaException($"{where}/{key}: null"), $"{where}/{key}");
                    break;
                case "oneOf":
                    if (value is not JsonArray branches || branches.Count == 0) throw new SchemaException($"{where}/oneOf: must be a non-empty array");
                    for (int i = 0; i < branches.Count; i++) Check(branches[i]!, $"{where}/oneOf/{i}");
                    break;
                case "type":
                    var names = (value is JsonArray a ? a.ToArray() : [value])
                        .Select(x => JsonValues.TypeOf(x) == "string" ? x!.GetValue<string>() : null);
                    foreach (var n in names)
                        if (n is null || !Types.Contains(n)) throw new SchemaException($"{where}/type: unknown type '{n}'");
                    break;
                case "pattern":
                    // Linear-time engine: a workflow's output_schema is author-supplied and runs on every output, so a
                    // pattern must not be able to backtrack (or time out, which would make validation depend on speed).
                    string pattern = value is JsonValue pv && JsonValues.TypeOf(pv) == "string"
                        ? pv.GetValue<string>() : throw new SchemaException($"{where}/pattern: must be a string");
                    try { _patterns[pattern] = new Regex(pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking); }
                    catch (Exception e) when (e is ArgumentException or NotSupportedException)
                    {
                        throw new SchemaException($"{where}/pattern: not a supported linear-time regex: {e.Message}");
                    }
                    break;
                case "$ref":
                    Resolve(JsonValues.TypeOf(value) == "string" ? value!.GetValue<string>() : throw new SchemaException($"{where}/$ref: must be a string"));
                    break;
            }
        }
    }

    private JsonNode Resolve(string reference)
    {
        const string prefix = "#/$defs/";
        if (!reference.StartsWith(prefix, StringComparison.Ordinal)) throw new SchemaException($"$ref '{reference}': only local #/$defs/ references");
        var defs = _root["$defs"] as JsonObject ?? throw new SchemaException("$ref used without $defs");
        return defs[reference[prefix.Length..]] ?? throw new SchemaException($"$ref '{reference}' doesn't resolve");
    }

    // ---- validating ------------------------------------------------------------------------------------------------

    private void Apply(JsonNode schema, JsonNode? x, string at, List<string> errors)
    {
        if (schema is JsonValue b)
        {
            if (!b.GetValue<bool>()) errors.Add($"{at}: no value is allowed here");
            return;
        }
        var s = (JsonObject)schema;
        if (s["$ref"] is { } r) Apply(Resolve(r.GetValue<string>()), x, at, errors);

        string type = JsonValues.TypeOf(x);
        if (s["type"] is { } t)
        {
            var allowed = t is JsonArray arr ? arr.Select(n => n!.GetValue<string>()).ToList() : [t.GetValue<string>()];
            bool ok = allowed.Any(a => a == type || (a == "integer" && JsonValues.IsInteger(x)));
            if (!ok) { errors.Add($"{at}: expected {string.Join(" or ", allowed)}, found {type}"); return; }
        }
        if (s.ContainsKey("const"))
            if (!JsonValues.DeepEquals(s["const"], x)) errors.Add($"{at}: must equal {JsonValues.ToCompact(s["const"])}");
        if (s["enum"] is JsonArray options && !options.Any(o => JsonValues.DeepEquals(o, x)))
            errors.Add($"{at}: must be one of {JsonValues.ToCompact(options)}");

        switch (type)
        {
            case "string":
                string str = x!.GetValue<string>();
                int length = new System.Globalization.StringInfo(str).LengthInTextElements;
                if (s["minLength"] is { } minL && length < minL.GetValue<int>()) errors.Add($"{at}: shorter than {minL}");
                if (s["maxLength"] is { } maxL && length > maxL.GetValue<int>()) errors.Add($"{at}: longer than {maxL}");
                if (s["pattern"] is { } p && !_patterns[p.GetValue<string>()].IsMatch(str)) errors.Add($"{at}: doesn't match {p.GetValue<string>()}");
                break;
            case "number":
                double num = JsonValues.AsDouble(x);
                if (s["minimum"] is { } min && num < JsonValues.AsDouble(min)) errors.Add($"{at}: below the minimum {min}");
                if (s["maximum"] is { } max && num > JsonValues.AsDouble(max)) errors.Add($"{at}: above the maximum {max}");
                break;
            case "array":
                var items = (JsonArray)x!;
                if (s["minItems"] is { } minI && items.Count < minI.GetValue<int>()) errors.Add($"{at}: fewer than {minI} items");
                if (s["maxItems"] is { } maxI && items.Count > maxI.GetValue<int>()) errors.Add($"{at}: more than {maxI} items");
                if (s["items"] is { } itemSchema)
                    for (int i = 0; i < items.Count; i++) Apply(itemSchema, items[i], $"{at}[{i}]", errors);
                break;
            case "object":
                var obj = (JsonObject)x!;
                if (s["required"] is JsonArray required)
                    foreach (var name in required.Select(n => n!.GetValue<string>()))
                        if (!obj.ContainsKey(name)) errors.Add($"{at}: missing required property '{name}'");
                var props = s["properties"] as JsonObject;
                foreach (var (name, value) in obj)
                {
                    string child = $"{at}.{name}";
                    if (props is not null && props.TryGetPropertyValue(name, out var propSchema)) Apply(propSchema!, value, child, errors);
                    else if (s["additionalProperties"] is { } extra) Apply(extra, value, child, errors);
                }
                break;
        }

        if (s["oneOf"] is JsonArray branches)
        {
            var results = branches.Select(br => { var e = new List<string>(); Apply(br!, x, at, e); return e; }).ToList();
            int matches = results.Count(e => e.Count == 0);
            if (matches == 0)
            {
                var ranked = results.OrderBy(e => e.Count).ToList();
                // One branch clearly closest (fewer errors than any other): the document meant that shape, so say what is wrong with it.
                if (ranked.Count == 1 || ranked[0].Count < ranked[1].Count) errors.AddRange(ranked[0]);
                else errors.Add($"{at}: matches none of the {branches.Count} allowed shapes; closest: {string.Join("; ", ranked[0])}");
            }
            else if (matches > 1) errors.Add($"{at}: matches {matches} of the allowed shapes; it must match exactly one");
        }
    }
}
