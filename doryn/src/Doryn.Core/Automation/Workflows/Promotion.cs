using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;

namespace Doryn.Automation.Workflows;

public enum WorkflowStage { Draft, Verified, Active }

/// <summary>
/// The three stage directories. Ids are checked against the schema's pattern before they become file names, so an id
/// can't name a path outside its directory. Writes go to a temporary file and are renamed into place.
/// </summary>
public sealed partial class WorkflowStore(string root)
{
    [GeneratedRegex("^[a-z][a-z0-9-]{1,62}$")]
    private static partial Regex IdPattern();

    public string Root { get; } = Path.GetFullPath(root);

    public static bool IsValidId(string id) => IdPattern().IsMatch(id);

    public string Directory(WorkflowStage stage) => Path.Combine(Root, stage.ToString().ToLowerInvariant());

    public string DocumentPath(WorkflowStage stage, string id) => Path.Combine(Directory(stage), CheckedId(id) + ".json");

    public string RecordPath(WorkflowStage stage, string id) => stage switch
    {
        WorkflowStage.Verified => Path.Combine(Directory(stage), CheckedId(id) + ".verification.json"),
        WorkflowStage.Active => Path.Combine(Directory(stage), CheckedId(id) + ".activation.json"),
        _ => throw new ArgumentException("drafts have no record"),
    };

    public bool Exists(WorkflowStage stage, string id) => File.Exists(DocumentPath(stage, id));

    public byte[]? ReadDocument(WorkflowStage stage, string id) => ReadOrNull(DocumentPath(stage, id));

    public byte[]? ReadRecord(WorkflowStage stage, string id) => ReadOrNull(RecordPath(stage, id));

    public void WriteDocument(WorkflowStage stage, string id, byte[] bytes) => WriteAtomic(DocumentPath(stage, id), bytes);

    public void WriteRecord(WorkflowStage stage, string id, JsonObject record) =>
        WriteAtomic(RecordPath(stage, id), Encoding.UTF8.GetBytes(JsonValues.ToIndented(record) + "\n"));

    /// <summary>Workflow ids in a stage, sorted ordinally (records and stray files are skipped).</summary>
    public IReadOnlyList<string> List(WorkflowStage stage)
    {
        string dir = Directory(stage);
        if (!System.IO.Directory.Exists(dir)) return [];
        return System.IO.Directory.EnumerateFiles(dir, "*.json")
            .Select(Path.GetFileName).OfType<string>()
            .Where(f => !f.EndsWith(".verification.json", StringComparison.Ordinal) && !f.EndsWith(".activation.json", StringComparison.Ordinal))
            .Select(f => f[..^".json".Length]).Where(IsValidId).Order(StringComparer.Ordinal).ToList();
    }

    private static string CheckedId(string id) => IsValidId(id) ? id : throw new ArgumentException($"'{id}' is not a workflow id");

    private static byte[]? ReadOrNull(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;

    private static void WriteAtomic(string path, byte[] bytes)
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }
}

public sealed record PromotionReport(string Id, bool Ok, IReadOnlyList<Finding> Findings, string? Sha256, IReadOnlyList<TestOutcome> Tests)
{
    public static PromotionReport Refused(string id, CheckStage stage, string message) => new(id, false, [new Finding(stage, message)], null, []);
}

public sealed record ActiveSet(IReadOnlyList<WorkflowDefinition> Loaded, IReadOnlyList<(string Id, string Reason)> Refused);

/// <summary>
/// draft → verified → active. <see cref="Check"/> is the pure query (all four stages); <see cref="Verify"/> and
/// <see cref="Activate"/> are the commands that move files. Integrity is by SHA-256 of the exact bytes: a document edited
/// after verification can't be activated, and one edited after activation isn't loaded. This guards against accidents and
/// stale copies, not against someone who can rewrite the records too.
/// </summary>
public sealed class PromotionGate(WorkflowValidator validator, DryRunner dryRunner, WorkflowStore store, IClock clock)
{
    public static readonly string[] Checks = ["schema", "graph", "scopes", "dry_run"];

    /// <summary>Scopes an author other than "human" can't activate without a named approval (SPEC §4.4).</summary>
    public const ActionScope ApprovalScopes = ActionScope.HttpRead | ActionScope.HttpWrite | ActionScope.FileWrite;

    public WorkflowStore Store => store;

    public static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static bool NeedsApproval(WorkflowDefinition wf) => wf.Author != "human" && (wf.Permissions.Scopes & ApprovalScopes) != 0;

    /// <summary>All four stages on a document's bytes; nothing is written.</summary>
    public PromotionReport Check(string id, byte[] bytes)
    {
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { return PromotionReport.Refused(id, CheckStage.Schema, "document is not valid UTF-8"); }
        var report = validator.Validate(text);
        string sha = Sha256Hex(bytes);
        if (report.Workflow is null) return new PromotionReport(id, false, report.Findings, sha, []);
        var findings = report.Findings.ToList();
        if (report.Workflow.Id != id) findings.Add(new Finding(CheckStage.Schema, $"document id '{report.Workflow.Id}' doesn't match its file name '{id}'"));
        if (findings.Count > 0) return new PromotionReport(id, false, findings, sha, []);
        var tests = dryRunner.RunAll(report.Workflow);
        findings.AddRange(tests.Where(t => !t.Passed).Select(t => new Finding(CheckStage.DryRun, $"test '{t.Name}': {t.Problem}")));
        return new PromotionReport(id, findings.Count == 0, findings, sha, tests);
    }

    /// <summary>draft/&lt;id&gt;.json → verified/, with a verification record. On failure nothing moves.</summary>
    public PromotionReport Verify(string id)
    {
        if (!WorkflowStore.IsValidId(id)) return PromotionReport.Refused(id, CheckStage.Schema, $"'{id}' is not a workflow id");
        var bytes = store.ReadDocument(WorkflowStage.Draft, id);
        if (bytes is null) return PromotionReport.Refused(id, CheckStage.Schema, $"no draft '{id}'");
        var report = Check(id, bytes);
        if (!report.Ok) return report;
        store.WriteDocument(WorkflowStage.Verified, id, bytes);
        store.WriteRecord(WorkflowStage.Verified, id, new JsonObject
        {
            ["id"] = id,
            ["sha256"] = report.Sha256,
            ["verified_at"] = Timestamp(clock.Now),
            ["checks"] = new JsonArray(Checks.Select(c => (JsonNode?)c).ToArray()),
            ["tests"] = new JsonArray(report.Tests.Select(t => (JsonNode?)t.Name).ToArray()),
        });
        return report;
    }

    /// <summary>verified/ → active/, if the bytes are the ones verified and the approval policy is met.</summary>
    public PromotionReport Activate(string id, string? approvedBy)
    {
        if (!WorkflowStore.IsValidId(id)) return PromotionReport.Refused(id, CheckStage.Policy, $"'{id}' is not a workflow id");
        var bytes = store.ReadDocument(WorkflowStage.Verified, id);
        if (bytes is null) return PromotionReport.Refused(id, CheckStage.Policy, $"'{id}' has not been verified");
        if (RecordProblem(store.ReadRecord(WorkflowStage.Verified, id), id, bytes) is { } problem)
            return PromotionReport.Refused(id, CheckStage.Policy, $"verification record: {problem}");
        var report = Check(id, bytes);
        if (!report.Ok) return report;
        var wf = validator.Validate(Encoding.UTF8.GetString(bytes)).Workflow!;
        if (approvedBy is not null && !IsApprovalName(approvedBy))
            return PromotionReport.Refused(id, CheckStage.Policy, "an approval must be a name of 1–100 printable characters");
        if (NeedsApproval(wf) && approvedBy is null)
            return PromotionReport.Refused(id, CheckStage.Policy,
                $"author '{wf.Author ?? "unknown"}' with {Scopes.Describe(wf.Permissions.Scopes & ApprovalScopes)} needs a named human approval (--approve <name>)");
        store.WriteDocument(WorkflowStage.Active, id, bytes);
        store.WriteRecord(WorkflowStage.Active, id, new JsonObject
        {
            ["id"] = id,
            ["sha256"] = report.Sha256,
            ["activated_at"] = Timestamp(clock.Now),
            ["approved_by"] = approvedBy,
            ["author"] = wf.Author,
            ["scopes"] = new JsonArray(Scopes.ToNames(wf.Permissions.Scopes).Select(s => (JsonNode?)s).ToArray()),
        });
        return report;
    }

    /// <summary>Active workflows whose bytes match their activation record and that still pass the static stages.</summary>
    public ActiveSet LoadActive()
    {
        var loaded = new List<WorkflowDefinition>();
        var refused = new List<(string, string)>();
        foreach (var id in store.List(WorkflowStage.Active))
        {
            var bytes = store.ReadDocument(WorkflowStage.Active, id)!;
            if (RecordProblem(store.ReadRecord(WorkflowStage.Active, id), id, bytes) is { } problem)
            {
                refused.Add((id, $"activation record: {problem}"));
                continue;
            }
            var report = validator.Validate(Encoding.UTF8.GetString(bytes));
            if (!report.Ok) refused.Add((id, string.Join("; ", report.Findings)));
            else if (report.Workflow!.Id != id) refused.Add((id, "document id doesn't match its file name"));
            else loaded.Add(report.Workflow);
        }
        return new ActiveSet(loaded, refused);
    }

    private static string? RecordProblem(byte[]? recordBytes, string id, byte[] document)
    {
        if (recordBytes is null) return "missing";
        JsonNode? record;
        try { record = JsonNode.Parse(recordBytes); }
        catch (JsonException) { return "not JSON"; }
        if (record?["id"] is not JsonValue rid || JsonValues.TypeOf(rid) != "string" || rid.GetValue<string>() != id) return "names another workflow";
        if (record["sha256"] is not JsonValue sha || JsonValues.TypeOf(sha) != "string") return "has no sha256";
        return sha.GetValue<string>() == Sha256Hex(document) ? null : "SHA-256 mismatch: the document changed after it was recorded";
    }

    private static bool IsApprovalName(string name) => name.Trim().Length is > 0 and <= 100 && !name.Any(char.IsControl);

    public static string Timestamp(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
