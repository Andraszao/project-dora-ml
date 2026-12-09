using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;

namespace Doryn.Automation.Workflows;

/// <summary>A schema-valid document whose content still can't be read (a date that doesn't exist).</summary>
public sealed class WorkflowFormatException(string message) : Exception(message);

public abstract record Trigger;

/// <summary>
/// A request that matches the whole pattern runs the workflow; named groups fill inputs. <see cref="Examples"/> are
/// requests the author means to reach this workflow: each must be accepted by its own pattern, and no other active
/// workflow's pattern may accept one (SPEC §4.4, mined rule "No shadowed routes").
/// </summary>
public sealed record PhraseTrigger(string Pattern, IReadOnlyList<string> Examples) : Trigger
{
    /// <summary>
    /// Patterns compile with the non-backtracking engine, so matching is linear in the request's length whatever the
    /// pattern; constructs it doesn't support (lookarounds, backreferences) are refused at validation.
    /// </summary>
    public const RegexOptions Options = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;

    /// <summary>Compiles the pattern as written (so a malformed one is refused), then wrapped to match the whole request.</summary>
    public static Regex Compile(string pattern)
    {
        _ = new Regex(pattern, Options);
        return new Regex("^(?:" + pattern + @")\z", Options);
    }

    /// <summary>
    /// Whether a compiled pattern accepts a request as Tier 1 would present it (trimmed). Requests that start with '/'
    /// or '{' never reach phrase triggers: <see cref="ExampleProblem"/> refuses such examples.
    /// </summary>
    public static bool Accepts(Regex compiled, string request) => compiled.IsMatch(request.Trim());

    /// <summary>Why one example would not reach this workflow through Tier 1, or null when it would.</summary>
    public static string? ExampleProblem(Regex compiled, string example, IReadOnlyList<InputSpec> inputs)
    {
        string text = example.Trim();
        if (text.Length == 0) return $"example \"{example}\" is blank";
        if (text.Length > Routing.DeterministicRouter.MaxRequestChars)
            return $"example \"{example[..40]}…\" is longer than the {Routing.DeterministicRouter.MaxRequestChars} characters Tier 1 reads";
        if (text[0] is '/' or '{')
            return $"example \"{example}\" starts with '{text[0]}', which Tier 1 reads as a command or a JSON call, never as a phrase";
        var m = compiled.Match(text);
        if (!m.Success) return $"example \"{example}\" doesn't match the pattern";
        foreach (var input in inputs)
        {
            var g = m.Groups[input.Name];
            if (g.Success && Coerce(input.Type, g.Value) is null)
                return $"example \"{example}\": '{g.Value}' is not a valid {input.Type} for input '{input.Name}'";
        }
        return null;
    }

    /// <summary>Captured text as an input of the declared type; null when it doesn't parse.</summary>
    public static JsonNode? Coerce(string type, string text) => type switch
    {
        "string" => text,
        "integer" when long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l) => l,
        "number" when decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) => d,
        "boolean" when text.Equals("true", StringComparison.OrdinalIgnoreCase) => true,
        "boolean" when text.Equals("false", StringComparison.OrdinalIgnoreCase) => false,
        _ => null,
    };
}

public sealed record ScheduleTrigger(string Cron) : Trigger;

public sealed record ManualTrigger : Trigger;

public sealed record InputSpec(string Name, string Type, bool Required, JsonNode? Default, bool HasDefault);

public sealed record WorkflowNode(string Id, string Action, JsonObject Params, int Index);

public sealed record WorkflowEdge(string From, string To);

public sealed record Fixtures(IReadOnlyDictionary<string, string> Files, IReadOnlyList<(string Method, string Url, int Status, string Body)> Http,
                              DateTimeOffset? Now)
{
    public static readonly Fixtures None = new(new Dictionary<string, string>(), [], null);

    public ActionEnvironment Environment() => ActionEnvironment.DryRun(Files, Http, Now);
}

/// <summary>One dry-run case. Exactly one of <see cref="ExpectOutput"/> (when <see cref="ExpectsError"/> is false) and
/// <see cref="ExpectError"/> applies. <see cref="Observed"/>: the expectation was recorded from the run it checks
/// (<c>"origin": "observed"</c>, as Tier 3 writes it), so passing it proves reproducibility, not correctness.</summary>
public sealed record WorkflowTest(string Name, JsonObject Inputs, Fixtures Fixtures, bool ExpectsError, JsonNode? ExpectOutput, string? ExpectError,
                                  bool Observed = false);

/// <summary>
/// A workflow document, parsed. Built only from a document that passed the schema (see <see cref="WorkflowValidator"/>),
/// or directly for an ad-hoc chain; the graph and scope stages then check it.
/// </summary>
public sealed class WorkflowDefinition
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required Trigger Trigger { get; init; }
    public required IReadOnlyList<InputSpec> Inputs { get; init; }
    public required Permissions Permissions { get; init; }
    public required IReadOnlyList<WorkflowNode> Nodes { get; init; }
    public required IReadOnlyList<WorkflowEdge> Edges { get; init; }
    public required JsonNode? Output { get; init; }
    public required IReadOnlyList<WorkflowTest> Tests { get; init; }

    /// <summary>The output contract (<c>output_schema</c>): every run's output must satisfy it, or the run fails.</summary>
    public MiniJsonSchema? OutputSchema { get; init; }

    /// <summary>"human", "doryn", or null when the document doesn't say.</summary>
    public string? Author { get; init; }

    /// <summary>
    /// The node-ordering semantics the workflow was written for (<c>execution_order</c>, B-4; absent means 1). Only
    /// <see cref="WorkflowGraph.ExecutionOrder"/> runs; a changed ordering would get a new number, never replace 1.
    /// </summary>
    public int ExecutionOrder { get; init; } = WorkflowGraph.ExecutionOrder;

    public InputSpec? FindInput(string name) => Inputs.FirstOrDefault(i => i.Name == name);
    public WorkflowNode? FindNode(string id) => Nodes.FirstOrDefault(n => n.Id == id);

    /// <summary>Parses a schema-valid document. Behaviour on an invalid one is undefined: validate first.</summary>
    public static WorkflowDefinition FromSchemaValid(JsonObject doc)
    {
        var permissions = (JsonObject)doc["permissions"]!;
        var (nodes, edges, output) = RepeatExpansion.Expand((JsonArray)doc["nodes"]!, (JsonArray)doc["edges"]!, doc["output"]);
        return new WorkflowDefinition
        {
            Id = doc["id"]!.GetValue<string>(),
            Name = doc["name"]!.GetValue<string>(),
            Trigger = ParseTrigger((JsonObject)doc["trigger"]!),
            Inputs = doc["inputs"] is JsonObject inputs ? inputs.Select(kv => ParseInput(kv.Key, (JsonObject)kv.Value!)).ToList() : [],
            Permissions = new Permissions(
                Strings(permissions["scopes"]).Aggregate(ActionScope.None, (acc, s) => acc | Scopes.Parse(s)),
                Strings(permissions["http_hosts"]), Strings(permissions["file_roots"])),
            Nodes = nodes,   // repeat nodes arrive unrolled (B-10): every node here is one registered action
            Edges = edges,
            Output = output,
            Tests = ((JsonArray)doc["tests"]!).Select(t => ParseTest((JsonObject)t!)).ToList(),
            OutputSchema = doc["output_schema"] is JsonObject contract ? ParseContract(contract) : null,
            Author = doc["provenance"]?["author"]?.GetValue<string>(),
            ExecutionOrder = doc["execution_order"]?.GetValue<int>() ?? WorkflowGraph.ExecutionOrder,
        };
    }

    private static Trigger ParseTrigger(JsonObject t) => t["type"]!.GetValue<string>() switch
    {
        "phrase" => new PhraseTrigger(t["pattern"]!.GetValue<string>(), ((JsonArray)t["examples"]!).Select(e => e!.GetValue<string>()).ToList()),
        "schedule" => new ScheduleTrigger(t["cron"]!.GetValue<string>()),
        _ => new ManualTrigger(),
    };

    private static InputSpec ParseInput(string name, JsonObject spec) => new(
        name, spec["type"]!.GetValue<string>(), spec["required"]?.GetValue<bool>() ?? false,
        JsonValues.Clone(spec["default"]), spec.ContainsKey("default"));

    private static WorkflowTest ParseTest(JsonObject t)
    {
        var expect = (JsonObject)t["expect"]!;
        bool expectsError = expect.ContainsKey("error");
        return new WorkflowTest(
            t["name"]!.GetValue<string>(),
            t["inputs"] is JsonObject i ? (JsonObject)i.DeepClone() : new JsonObject(),
            t["fixtures"] is JsonObject f ? ParseFixtures(f) : Fixtures.None,
            expectsError,
            expectsError ? null : JsonValues.Clone(expect["output"]),
            expectsError ? expect["error"]!.GetValue<string>() : null,
            t["origin"]?.GetValue<string>() == "observed");
    }

    private static MiniJsonSchema ParseContract(JsonObject contract)
    {
        try { return MiniJsonSchema.FromNode(contract); }
        catch (SchemaException e) { throw new WorkflowFormatException($"output_schema: {e.Message}"); }
    }

    private static Fixtures ParseFixtures(JsonObject f) => new(
        f["files"] is JsonObject files ? files.ToDictionary(kv => kv.Key, kv => kv.Value!.GetValue<string>(), StringComparer.Ordinal)
                                       : new Dictionary<string, string>(),
        f["http"] is JsonArray http
            ? http.Select(h => (h!["method"]!.GetValue<string>(), h["url"]!.GetValue<string>(), h["status"]!.GetValue<int>(),
                                h["body"]!.GetValue<string>())).ToList()
            : [],
        f["now"] is { } now
            ? ParseUtc(now.GetValue<string>()) ?? throw new WorkflowFormatException($"fixtures.now '{now}' is not a real UTC time")
            : null);

    /// <summary>Parses the schema's <c>YYYY-MM-DDTHH:MM[:SS]Z</c>; null when it isn't a real date.</summary>
    public static DateTimeOffset? ParseUtc(string text) =>
        DateTimeOffset.TryParseExact(text, ["yyyy-MM-dd'T'HH:mm'Z'", "yyyy-MM-dd'T'HH:mm:ss'Z'"], CultureInfo.InvariantCulture,
                                     DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) ? t : null;

    private static IReadOnlyList<string> Strings(JsonNode? array) =>
        array is JsonArray a ? a.Select(x => x!.GetValue<string>()).ToList() : [];
}
