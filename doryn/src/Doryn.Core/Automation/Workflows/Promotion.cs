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
/// can't name a path outside its directory. Writes are durable: temporary file, flush to disk, rename (AtomicFile).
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

    private static void WriteAtomic(string path, byte[] bytes) => Doryn.IO.AtomicFile.Write(path, bytes);
}

public sealed record PromotionReport(string Id, bool Ok, IReadOnlyList<Finding> Findings, string? Sha256, IReadOnlyList<TestOutcome> Tests)
{
    /// <summary>Problems that don't stop verification but do stop activation (dead outputs, B-6).</summary>
    public IReadOnlyList<Finding> Warnings { get; init; } = [];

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

    /// <summary>Scopes whose use the approval message names explicitly (network and writes).</summary>
    public const ActionScope ApprovalScopes = ActionScope.HttpRead | ActionScope.HttpWrite | ActionScope.FileWrite;

    public WorkflowStore Store => store;

    public static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>Every workflow not authored by "human" (DORYN's, or one that doesn't say) needs a named approval (SPEC §4.4).</summary>
    public static bool NeedsApproval(WorkflowDefinition wf) => wf.Author != "human";

    /// <summary>
    /// What a workflow not authored by "human" still lacks before it may be active (B-3): an output contract
    /// (<c>output_schema</c>), at least one authored test expecting an error (a negative or boundary case, not recorded
    /// from a run), and a named human approval. Empty for human-authored workflows. A pure query.
    /// </summary>
    public static IReadOnlyList<string> MachinePolicyProblems(WorkflowDefinition wf, string? approvedBy)
    {
        if (!NeedsApproval(wf)) return [];
        string who = $"author '{wf.Author ?? "unknown"}'";
        var problems = new List<string>();
        if (wf.OutputSchema is null)
            problems.Add($"{who}: no output_schema; a machine-authored workflow needs an output contract that every run must meet");
        if (!wf.Tests.Any(t => !t.Observed && t.ExpectsError))
            problems.Add($"{who}: no authored negative test; add a test (not \"origin\": \"observed\") that expects an error");
        if (approvedBy is null)
        {
            var risky = wf.Permissions.Scopes & ApprovalScopes;
            string with = risky == ActionScope.None ? "" : $" with {Scopes.Describe(risky)}";
            problems.Add($"{who}{with} needs a named human approval (--approve <name>)");
        }
        return problems;
    }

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
        if (report.Workflow.Tests.All(t => t.Observed))
            findings.Add(new Finding(CheckStage.DryRun,
                "every test was recorded from the run it checks (\"origin\": \"observed\"), which proves reproducibility, not " +
                "correctness; add at least one authored test"));
        var warnings = validator.DeadOutputs(report.Workflow).Select(n => new Finding(CheckStage.Graph, WorkflowValidator.DeadOutputMessage(n))).ToList();
        return new PromotionReport(id, findings.Count == 0, findings, sha, tests) { Warnings = warnings };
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
            ["warnings"] = new JsonArray(report.Warnings.Select(w => (JsonNode?)w.ToString()).ToArray()),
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
        var policy = MachinePolicyProblems(wf, approvedBy).Select(p => new Finding(CheckStage.Policy, p)).ToList();
        policy.AddRange(report.Warnings.Select(w => new Finding(CheckStage.Policy, w.Message)));
        var others = LoadActive().Loaded.Where(w => w.Id != id).ToList();
        policy.AddRange(TriggerOverlap.Find([.. others, wf]).Where(o => o.Owner == id || o.Other == id)
                                      .Select(o => new Finding(CheckStage.Policy, o.ToString())));
        if (policy.Count > 0) return new PromotionReport(id, false, policy, report.Sha256, report.Tests);
        store.WriteDocument(WorkflowStage.Active, id, bytes);
        store.WriteRecord(WorkflowStage.Active, id, new JsonObject
        {
            ["id"] = id,
            ["sha256"] = report.Sha256,
            ["activated_at"] = Timestamp(clock.Now),
            ["approved_by"] = approvedBy,
            ["author"] = wf.Author,
            ["scopes"] = new JsonArray(Scopes.ToNames(wf.Permissions.Scopes).Select(s => (JsonNode?)s).ToArray()),
            ["execution_order"] = wf.ExecutionOrder,
            ["actions"] = new JsonArray(ResolvedActions(wf).Select(a => (JsonNode?)a).ToArray()),
        });
        return report;
    }

    /// <summary>
    /// Active workflows whose bytes match their activation record, that still pass the static stages and the
    /// machine-authored policy, and whose phrase examples no other loaded workflow accepts. Both members of an
    /// overlapping pair are refused: which one Tier 1 would pick depends only on id order, so neither is trusted.
    /// </summary>
    public ActiveSet LoadActive()
    {
        var loaded = new List<WorkflowDefinition>();
        var refused = new List<(string Id, string Reason)>();
        foreach (var id in store.List(WorkflowStage.Active))
        {
            var bytes = store.ReadDocument(WorkflowStage.Active, id)!;
            var record = store.ReadRecord(WorkflowStage.Active, id);
            if (RecordProblem(record, id, bytes) is { } problem)
            {
                refused.Add((id, $"activation record: {problem}"));
                continue;
            }
            var report = validator.Validate(Encoding.UTF8.GetString(bytes));
            if (!report.Ok) refused.Add((id, string.Join("; ", report.Findings)));
            else if (report.Workflow!.Id != id) refused.Add((id, "document id doesn't match its file name"));
            else if (MachinePolicyProblems(report.Workflow, ApprovedBy(record!)) is { Count: > 0 } policy) refused.Add((id, string.Join("; ", policy)));
            else if (validator.DeadOutputs(report.Workflow) is { Count: > 0 } dead) refused.Add((id, string.Join("; ", dead.Select(WorkflowValidator.DeadOutputMessage))));
            else loaded.Add(report.Workflow);
        }
        var overlaps = TriggerOverlap.Find(loaded);
        foreach (var bad in overlaps.SelectMany(o => new[] { o.Owner, o.Other }).Distinct().Order(StringComparer.Ordinal).ToList())
        {
            loaded.RemoveAll(w => w.Id == bad);
            refused.Add((bad, "overlapping phrase trigger: " + string.Join("; ", overlaps.Where(o => o.Owner == bad || o.Other == bad))));
        }
        return new ActiveSet(loaded, refused.OrderBy(r => r.Id, StringComparer.Ordinal).ToList());
    }

    /// <summary>The exact versions a workflow runs (<c>name@N</c>, bare names resolved to @1), distinct and sorted.</summary>
    public static IReadOnlyList<string> ResolvedActions(WorkflowDefinition wf) =>
        wf.Nodes.Select(n => ActionRef.Parse(n.Action)?.ToString() ?? n.Action).Distinct().Order(StringComparer.Ordinal).ToList();

    /// <summary>The record's approval, if it is one Activate would have accepted.</summary>
    private static string? ApprovedBy(byte[] record) =>
        JsonValues.Parse(record)?["approved_by"] is JsonValue v && JsonValues.TypeOf(v) == "string" && IsApprovalName(v.GetValue<string>())
            ? v.GetValue<string>() : null;

    private static string? RecordProblem(byte[]? recordBytes, string id, byte[] document)
    {
        if (recordBytes is null) return "missing";
        JsonNode? record;
        try { record = JsonValues.Parse(recordBytes); }
        catch (JsonException) { return "not JSON"; }
        if (record?["id"] is not JsonValue rid || JsonValues.TypeOf(rid) != "string" || rid.GetValue<string>() != id) return "names another workflow";
        if (record["sha256"] is not JsonValue sha || JsonValues.TypeOf(sha) != "string") return "has no sha256";
        return sha.GetValue<string>() == Sha256Hex(document) ? null : "SHA-256 mismatch: the document changed after it was recorded";
    }

    private static bool IsApprovalName(string name) => name.Trim().Length is > 0 and <= 100 && !name.Any(char.IsControl);

    public static string Timestamp(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
