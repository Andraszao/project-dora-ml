using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Doryn.Automation;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.IO;
using Doryn.PostHorizon.W0_Seam;
using Doryn.Training;

namespace Doryn.PostHorizon.W1C_TeachCache;

/// <summary>One phrase to teach: its row and line in the batch (from 1), the phrase, the role it targets, and derived:
/// 0 when a person confirmed it, 1 when a machine produced it.</summary>
public sealed record TeachRow(int Row, int Line, string Phrase, string Role, int Derived);

/// <summary>Why a row can't be taught: its row (0: the batch as a whole) and line, a kind from
/// <see cref="TeachOverlayStore.Kinds"/>, and the reason.</summary>
public sealed record TeachConflict(int Row, int Line, string Kind, string Detail)
{
    public JsonObject ToJson() => new() { ["row"] = Row, ["line"] = Line, ["kind"] = Kind, ["detail"] = Detail };
}

/// <summary>A taught phrase: its id (a UUIDv7-style id whose tick is the store version that taught it), that version, the phrase and its role.</summary>
public sealed record TaughtPhrase(Uuid128 Id, ulong Version, string Phrase, string Role);

/// <summary>One accepted edit in the store's append-only log: <c>teach</c> (with a role) or <c>forget</c>.</summary>
public sealed record TeachLogRecord(Uuid128 Id, ulong Version, string Op, string Phrase, string? Role);

/// <summary>
/// A batch checked against one store at one version (a query; <see cref="TeachOverlayStore.Apply"/> is the command).
/// Every row's first conflict, in row order. A batch with one conflict teaches nothing.
/// </summary>
public sealed class TeachReport
{
    internal TeachReport(TeachOverlayStore store, ulong storeVersion, IReadOnlyList<TeachRow> rows, IReadOnlyList<TeachConflict> conflicts) =>
        (Store, StoreVersion, Rows, Conflicts) = (store, storeVersion, rows, conflicts);

    internal TeachOverlayStore Store { get; }

    /// <summary>The store version the rows were checked against.</summary>
    public ulong StoreVersion { get; }

    /// <summary>The rows that parsed, in order.</summary>
    public IReadOnlyList<TeachRow> Rows { get; }

    public IReadOnlyList<TeachConflict> Conflicts { get; }

    public bool Clean => Conflicts.Count == 0 && Rows.Count > 0;

    public JsonObject ToJson() => new()
    {
        ["store_version"] = StoreVersion,
        ["rows"] = Rows.Count,
        ["conflicts"] = new JsonArray([.. Conflicts.Select(c => (JsonNode)c.ToJson())]),
    };
}

/// <summary>
/// What a teach store is checked against: the lexicon's roles, the source files' hashes, the registry's capability
/// mask, and Pass 2's training requests as the lexicon's cues read them (for <see cref="TeachOverlayStore.RereadsTraining"/>).
/// <para>
/// The readings are taken once, under the lexicon alone, and stay valid however much is taught: a phrase is taught only
/// if it moves no training request's roles (<see cref="CueReader.Rereading"/>), so every taught phrase leaves the
/// readings' masked texts and cued roles as they were, and a later phrase is checked against the same ones.
/// </para>
/// </summary>
public sealed class TeachContext
{
    public TeachContext(IReadOnlyDictionary<string, Role> lexicon, JsonObject sources, ActionRegistry registry, IReadOnlyList<Reading> training)
    {
        Lexicon = lexicon;
        Sources = (JsonObject)sources.DeepClone();
        Capabilities = CapabilityMask.Of(registry);
        Training = training;
        var cues = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var role in lexicon.Values.OrderBy(r => r.Name, StringComparer.Ordinal))
            foreach (var cue in role.Cues) cues.TryAdd(PlanGuards.CuePattern(cue.Text), role.Name);
        LexiconCues = cues;
    }

    /// <summary>The context of Pass 2's sources: their roles and files, the default registry, and the training split read by the lexicon's cues.</summary>
    public static TeachContext Of(PhData data)
    {
        var reader = CueReader.For(data.Sources);
        return new TeachContext(data.Sources.Roles, SourcesOf(data.Sources), ActionRegistry.Default(), [.. data.Train.Select(e => reader.Read(e.Request))]);
    }

    /// <summary>Every source file's path and SHA-256: Pass 2's files, then the T2b files under them.</summary>
    public static JsonObject SourcesOf(DataSources sources)
    {
        var o = new JsonObject();
        foreach (var file in sources.Files.Concat(sources.Base?.Files ?? [])) o[file.Path] = file.Sha256;
        return o;
    }

    public IReadOnlyDictionary<string, Role> Lexicon { get; }
    public JsonObject Sources { get; }
    public CapabilityMask Capabilities { get; }
    public IReadOnlyList<Reading> Training { get; }

    /// <summary>Each lexicon cue's pattern with its role (the first role in ordinal order, if two share one).</summary>
    public IReadOnlyDictionary<string, string> LexiconCues { get; }
}

/// <summary>
/// EXPERIMENTAL (ph/README.md: outside PATHWAY.md, never examined, no accuracy claim). Teaching without gradients: a
/// phrase becomes one more cue of a role, read beside the lexicon's (<see cref="Roles"/>). No weight and no training
/// example changes. Only a phrase a person confirmed is taught (derived = 0); one a machine produced (derived = 1) is
/// refused, whatever else it is. A batch is checked first (<see cref="Check(IReadOnlyList{TeachRow})"/>,
/// <see cref="CheckCsv"/>: queries) and taught whole or not at all (<see cref="Apply"/>: the command), and every accepted
/// edit, a batch or a forget, bumps <see cref="Version"/> by one, which a cache in front of the engine takes as its own
/// (<see cref="VersionedS3Fifo{TValue}.Advance"/>).
/// <para>
/// A phrase is identified by its cue pattern (<see cref="PlanGuards.CuePattern"/>: its fixed runs, in order), so two
/// phrases that differ only in their placeholders' names or places are one phrase. <see cref="Find"/> answers only for
/// that exact pattern; <see cref="Near"/> lists close ones by SimHash as suggestions, never as answers.
/// </para>
/// <para>
/// The store is persisted as its append-only log (<see cref="ToJson"/>), written through <see cref="AtomicFile"/> and
/// read through <see cref="JsonValues.Parse(string, int)"/>. Loading replays the log through the same checks and refuses
/// the file, unrepaired, at the first thing that isn't what this class writes.
/// </para>
/// </summary>
public sealed partial class TeachOverlayStore
{
    public const string Format = "doryn-ph-teach-overlay";
    public const int FormatVersion = 1;
    public const string Note = "EXPERIMENTAL (doryn/ph/W1C_TeachCache): taught phrases, no weights, no training data. Written by TeachOverlayStore; don't edit it.";

    /// <summary>The longest phrase, in UTF-8 bytes. A longer one is refused whole, never cut.</summary>
    public const int MaxPhraseBytes = 200;

    /// <summary>The radius, in bits, within which <see cref="Near"/> and a refused forget suggest a taught phrase.</summary>
    public const int SuggestDistance = 24;

    public const string Malformed = "malformed", Derived = "derived", UnknownRole = "unknown_role", NotScopeFree = "not_scope_free",
                        LexiconCollision = "lexicon_collision", ContradictingTarget = "contradicting_target", Duplicate = "duplicate",
                        RereadsTraining = "rereads_training";

    /// <summary>The conflict kinds, in the order a row is checked: a row reports its first.</summary>
    public static readonly string[] Kinds = [Malformed, Derived, UnknownRole, NotScopeFree, LexiconCollision, ContradictingTarget, Duplicate, RereadsTraining];

    private static readonly string[] FileKeys = ["format", "version", "note", "sources", "seed", "log"];
    private static readonly string[] TeachKeys = ["id", "version", "op", "phrase", "role", "derived"];
    private static readonly string[] ForgetKeys = ["id", "version", "op", "phrase"];

    [GeneratedRegex(@"\{([a-z0-9]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    [GeneratedRegex("[a-z0-9]", RegexOptions.CultureInvariant)]
    private static partial Regex WordCharacter();

    private readonly TeachContext _context;
    private readonly Uuid7Builder _ids;
    private readonly List<TeachLogRecord> _log = [];
    private readonly Dictionary<string, TaughtPhrase> _taught = new(StringComparer.Ordinal);
    private NearIndex<TaughtPhrase> _near;

    private TeachOverlayStore(TeachContext context, ulong seed)
    {
        (_context, Seed) = (context, seed);
        _ids = new Uuid7Builder(seed);
        _near = new NearIndex<TaughtPhrase>(seed);
    }

    /// <summary>An empty store at version 0. <paramref name="seed"/> seeds the ids' tails and the suggestions' hashes.</summary>
    public static TeachOverlayStore Create(TeachContext context, ulong seed) => new(context, seed);

    public ulong Seed { get; }

    /// <summary>The number of accepted edits so far.</summary>
    public ulong Version { get; private set; }

    /// <summary>The taught phrases, oldest first.</summary>
    public IReadOnlyList<TaughtPhrase> Entries => [.. _taught.Values.OrderBy(t => t.Id)];

    public IReadOnlyList<TeachLogRecord> Log => _log;

    /// <summary>The phrase's identity: its cue pattern. Throws for a phrase with no fixed word.</summary>
    public static string Canonical(string phrase) => PlanGuards.CuePattern(phrase);

    /// <summary>The taught phrase with exactly this pattern, or null. A near one is never returned here.</summary>
    public TaughtPhrase? Find(string phrase)
    {
        if (Problem(phrase) is not null) return null;
        var found = _near.Find(Canonical(phrase), SuggestDistance);
        return found.Value;
    }

    /// <summary>Taught phrases whose pattern's SimHash is within <paramref name="maxDistance"/> bits: suggestions, nearest first.</summary>
    public IReadOnlyList<(TaughtPhrase Entry, int Distance)> Near(string phrase, int maxDistance = SuggestDistance)
    {
        if (Problem(phrase) is not null) return [];
        return [.. _near.Within(Canonical(phrase), maxDistance).Select(h => (_near.ValueOf(h.Entry)!, h.Distance))];
    }

    /// <summary>The lexicon's roles with each taught phrase added as a cue of its role, after the role's own: what a
    /// <see cref="CueReader"/> and <see cref="PlanGuards"/> built for a route read.</summary>
    public IReadOnlyDictionary<string, Role> Roles()
    {
        var roles = _context.Lexicon.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        foreach (var t in Entries) roles[t.Role] = roles[t.Role] with { Cues = [.. roles[t.Role].Cues, ToCue(t.Phrase)] };
        return roles;
    }

    /// <summary>
    /// Why a phrase can't be a cue, or null: at most <see cref="MaxPhraseBytes"/> bytes, printable ASCII in lower case
    /// (cues match the lower-case request), single spaces inside and none at the ends, braces only as one of the
    /// lexicon's placeholders (<see cref="DataSources.CueSlots"/>), and at least one fixed letter or digit.
    /// </summary>
    public static string? Problem(string phrase)
    {
        if (phrase.Length == 0) return "the phrase is empty";
        int bytes = Encoding.UTF8.GetByteCount(phrase);
        if (bytes > MaxPhraseBytes) return $"the phrase has {bytes} bytes; a taught phrase has at most {MaxPhraseBytes}, and none is cut";
        foreach (char c in phrase)
        {
            if (c is < ' ' or > '~') return "the phrase holds a character outside printable ASCII";
            if (c is >= 'A' and <= 'Z') return "the phrase holds a capital letter; cues are matched in lower case";
        }
        if (phrase[0] == ' ' || phrase[^1] == ' ' || phrase.Contains("  ", StringComparison.Ordinal))
            return "the phrase starts or ends with a space, or holds two in a row";
        string rest = Placeholder().Replace(phrase, m => DataSources.CueSlots.Contains(m.Groups[1].Value) ? " " : m.Value);
        if (rest.Contains('{') || rest.Contains('}'))
            return "a brace may only be part of a placeholder: " + string.Join(", ", DataSources.CueSlots.Select(s => "{" + s + "}"));
        return WordCharacter().IsMatch(rest) ? null : "the phrase has no fixed word";
    }

    /// <summary>A well-formed phrase as a cue: its fixed runs and placeholders, with no parameters set.</summary>
    public static Cue ToCue(string phrase)
    {
        if (Problem(phrase) is { } why) throw new ArgumentException(why, nameof(phrase));
        var pieces = new List<CuePiece>();
        int at = 0;
        foreach (Match m in Placeholder().Matches(phrase))
        {
            if (m.Index > at) pieces.Add(new CuePiece(phrase[at..m.Index], false));
            pieces.Add(new CuePiece(m.Groups[1].Value, true));
            at = m.Index + m.Length;
        }
        if (at < phrase.Length) pieces.Add(new CuePiece(phrase[at..], false));
        return new Cue(phrase, Indirect: false, new JsonObject(), pieces);
    }

    /// <summary>Checks a CSV batch (<see cref="TeachCsv"/>): its broken records and its rows' conflicts, in row order.</summary>
    public TeachReport CheckCsv(string csv)
    {
        var (rows, problems) = TeachCsv.Parse(csv);
        var report = Check(rows);
        return new TeachReport(this, Version, rows, [.. problems.Concat(report.Conflicts).OrderBy(c => c.Row)]);
    }

    /// <summary>
    /// Every row's first conflict, in <see cref="Kinds"/>' order: <see cref="Malformed"/> (see <see cref="Problem"/>,
    /// an empty role, derived other than 0 or 1); <see cref="Derived"/> (a machine produced it); <see cref="UnknownRole"/>;
    /// <see cref="NotScopeFree"/> (the role runs no action, or one with a scope: <see cref="CapabilityMask"/>);
    /// <see cref="LexiconCollision"/> (the pattern is already a lexicon cue, of this role or another);
    /// <see cref="ContradictingTarget"/> (the batch or the store gives the pattern another role: every row of such a
    /// pattern is reported, the first one too); <see cref="Duplicate"/> (an earlier row, or the store, gives the pattern
    /// the same role); <see cref="RereadsTraining"/> (it would change the roles a training request is read with).
    /// Rows are grouped by pattern whatever their other conflicts, so what the batch says is reported even on rows
    /// refused for another reason.
    /// </summary>
    public TeachReport Check(IReadOnlyList<TeachRow> rows)
    {
        var canonical = rows.Select(r => Problem(r.Phrase) is null ? Canonical(r.Phrase) : null).ToList();
        var roles = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        for (int i = 0; i < rows.Count; i++)
            if (canonical[i] is { } c) (roles.TryGetValue(c, out var set) ? set : roles[c] = new HashSet<string>(StringComparer.Ordinal)).Add(rows[i].Role);
        var earlier = new Dictionary<string, int>(StringComparer.Ordinal);
        var conflicts = new List<TeachConflict>();
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            string? key = canonical[i];
            var (kind, detail) = FirstConflict(row, key, key is null ? null : roles[key], earlier);
            if (key is not null) earlier.TryAdd(key + "\n" + row.Role, row.Row);
            if (kind is not null) conflicts.Add(new TeachConflict(row.Row, row.Line, kind, detail!));
        }
        return new TeachReport(this, Version, rows, conflicts);
    }

    private (string? Kind, string? Detail) FirstConflict(TeachRow row, string? key, HashSet<string>? batchRoles, Dictionary<string, int> earlier)
    {
        if (Problem(row.Phrase) is { } why) return (Malformed, why);
        if (row.Role.Length == 0) return (Malformed, "the role is empty");
        if (row.Derived is not (0 or 1)) return (Malformed, "derived is 0 (a person confirmed the row) or 1 (a machine produced it)");
        if (row.Derived == 1) return (Derived, "a machine produced this row (derived = 1); only a phrase a person confirmed is taught");
        if (!_context.Lexicon.TryGetValue(row.Role, out var role))
            return (UnknownRole, $"no role '{row.Role}'" + Suggest.DidYouMean(row.Role, _context.Lexicon.Keys.Order(StringComparer.Ordinal)));
        if (role.Action is null) return (NotScopeFree, $"{row.Role} runs no action (an out-of-scope role); a taught phrase targets a scope-free action");
        if (!TryMask(role.Action, out ulong mask)) return (NotScopeFree, $"{row.Role} runs '{role.Action}', which the registry doesn't hold");
        if (!_context.Capabilities.IsScopeFree(mask))
            return (NotScopeFree, $"{row.Role} runs {role.Action}, which has a scope; a taught phrase targets a scope-free action");
        if (_context.LexiconCues.TryGetValue(key!, out string? owner))
            return (LexiconCollision, owner == row.Role ? $"the phrase is already a lexicon cue of {owner}" : $"the phrase is a lexicon cue of {owner}");
        _taught.TryGetValue(key!, out var taught);
        if (batchRoles!.Count > 1)
            return (ContradictingTarget, "the batch gives this phrase " + batchRoles.Count + " roles: " + string.Join(", ", batchRoles.Order(StringComparer.Ordinal)));
        if (taught is not null && taught.Role != row.Role)
            return (ContradictingTarget, $"the phrase is taught to {taught.Role}; forget it first");
        if (earlier.TryGetValue(key + "\n" + row.Role, out int first)) return (Duplicate, $"row {first} gives the same phrase and role");
        if (taught is not null) return (Duplicate, $"the phrase is already taught to {taught.Role}");
        var rereads = CueReader.Rereading(ToCue(row.Phrase), row.Role);
        int changed = _context.Training.Count(rereads);
        if (changed > 0) return (RereadsTraining, $"the phrase would change the roles {changed} training requests are read with");
        return (null, null);
    }

    private bool TryMask(string action, out ulong mask)
    {
        try
        {
            mask = _context.Capabilities.MaskOf(action);
            return true;
        }
        catch (ArgumentException)
        {
            mask = 0;
            return false;
        }
    }

    /// <summary>
    /// Teaches a clean report's rows (the command): refuses a report with a conflict or no row, one made by another
    /// store, and one made at another version (the store changed since it was checked). One new version for the batch;
    /// each row gets an id at that tick, in row order. Returns the new version.
    /// </summary>
    public ulong Apply(TeachReport report)
    {
        Refuse(report);
        ulong edit = Version + 1;
        foreach (var row in report.Rows)
        {
            var record = new TeachLogRecord(_ids.Next(edit), edit, "teach", row.Phrase, row.Role);
            _log.Add(record);
            _taught.Add(Canonical(row.Phrase), new TaughtPhrase(record.Id, edit, row.Phrase, row.Role));
        }
        Version = edit;
        Reindex();
        return edit;
    }

    private void Refuse(TeachReport report)
    {
        if (!ReferenceEquals(report.Store, this)) throw new InvalidOperationException("the report was checked by another store");
        if (report.StoreVersion != Version)
            throw new InvalidOperationException($"the report was checked at version {report.StoreVersion} and the store is at {Version}; check the batch again");
        if (report.Conflicts.Count > 0)
            throw new InvalidOperationException($"the batch has {report.Conflicts.Count} conflicts and teaches nothing: "
                                                + string.Join("; ", report.Conflicts.Select(c => $"row {c.Row}: {c.Kind}: {c.Detail}")));
        if (report.Rows.Count == 0) throw new InvalidOperationException("the batch has no row");
        if (Version + 1 > Uuid7Builder.MaxTick || report.Rows.Count > Uuid7Builder.MaxCounter + 1L)
            throw new InvalidOperationException("the batch doesn't fit the ids' tick and counter");
    }

    /// <summary>Teaches one phrase: <see cref="Check(IReadOnlyList{TeachRow})"/> then <see cref="Apply"/>.</summary>
    public ulong Teach(string phrase, string role, int derived) => Apply(Check([new TeachRow(1, 1, phrase, role, derived)]));

    /// <summary>Forgets a taught phrase (by its pattern): one new version. Refuses a phrase that isn't taught, with the
    /// closest taught one by edit distance as a suggestion (never forgotten in its place).</summary>
    public ulong Forget(string phrase)
    {
        var taught = Find(phrase);
        if (taught is null)
            throw new InvalidOperationException($"'{phrase}' is not taught" + Suggest.DidYouMean(phrase, Entries.Select(t => t.Phrase)));
        ulong next = Version + 1;
        if (next > Uuid7Builder.MaxTick) throw new InvalidOperationException("the store has used every version its ids can hold");
        _log.Add(new TeachLogRecord(_ids.Next(next), next, "forget", taught.Phrase, null));
        _taught.Remove(Canonical(taught.Phrase));
        Version = next;
        Reindex();
        return next;
    }

    private void Reindex()
    {
        var near = new NearIndex<TaughtPhrase>(Seed);
        foreach (var t in Entries) near.Add(Canonical(t.Phrase), t);
        _near = near;
    }

    public JsonObject ToJson() => new()
    {
        ["format"] = Format,
        ["version"] = FormatVersion,
        ["note"] = Note,
        ["sources"] = _context.Sources.DeepClone(),
        ["seed"] = Seed.ToString("x16", CultureInfo.InvariantCulture),
        ["log"] = new JsonArray([.. _log.Select(r => (JsonNode)(r.Op == "teach"
            ? new JsonObject { ["id"] = r.Id.ToString(), ["version"] = r.Version, ["op"] = r.Op, ["phrase"] = r.Phrase, ["role"] = r.Role, ["derived"] = 0 }
            : new JsonObject { ["id"] = r.Id.ToString(), ["version"] = r.Version, ["op"] = r.Op, ["phrase"] = r.Phrase }))]),
    };

    public void Save(string path) => AtomicFile.WriteText(path, JsonValues.ToIndented(ToJson()) + "\n");

    /// <summary>The store a file holds. Refuses bytes that aren't UTF-8 without a byte-order mark, and then whatever <see cref="Parse"/> refuses.</summary>
    public static TeachOverlayStore Load(string path, TeachContext context)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            throw new InvalidDataException($"{path}: starts with a byte-order mark; the store is written without one");
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { throw new InvalidDataException($"{path}: not UTF-8"); }
        JsonNode? json;
        try { json = JsonValues.Parse(text); }
        catch (JsonException e) { throw new InvalidDataException($"{path}: not JSON: {e.Message}"); }
        return Parse(json, context, path);
    }

    /// <summary>
    /// The store that <see cref="ToJson"/> wrote, replayed record by record through <see cref="Check(IReadOnlyList{TeachRow})"/>
    /// and <see cref="Forget"/>. Refuses: other keys or types; another format or version; sources other than the
    /// context's; a record that isn't a teach or a forget with exactly its keys; derived other than 0; a version that
    /// isn't the next edit's (a batch shares one); an id other than the one the seed gives at that point; a batch the
    /// checks refuse; and a forget of a phrase that isn't taught.
    /// </summary>
    public static TeachOverlayStore Parse(JsonNode? json, TeachContext context, string name = "the store")
    {
        if (json is not JsonObject o || o.Count != FileKeys.Length || FileKeys.Any(k => !o.ContainsKey(k)))
            throw new InvalidDataException($"{name}: a teach store is an object with exactly: {string.Join(", ", FileKeys)}");
        if (Text(o["format"]) != Format) throw new InvalidDataException($"{name}: not a teach store (format '{Format}')");
        if (Integer(o["version"]) != FormatVersion)
            throw new InvalidDataException($"{name}: format version {JsonValues.ToCompact(o["version"])}; this build reads version {FormatVersion}");
        if (Text(o["note"]) is null) throw new InvalidDataException($"{name}: 'note' isn't a string");
        if (o["sources"] is not JsonObject || JsonValues.ToCompact(o["sources"]) != JsonValues.ToCompact(context.Sources))
            throw new InvalidDataException($"{name}: checked against other sources than these; teach its phrases again");
        if (Text(o["seed"]) is not { Length: 16 } seedText || !seedText.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
            throw new InvalidDataException($"{name}: 'seed' is 16 lower-case hexadecimal digits");
        if (o["log"] is not JsonArray log) throw new InvalidDataException($"{name}: 'log' isn't an array");
        var store = new TeachOverlayStore(context, ulong.Parse(seedText, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
        var batch = new List<(Uuid128 Id, TeachRow Row)>();
        for (int i = 0; i <= log.Count; i++)
        {
            var record = i < log.Count ? Record(log[i], $"{name}: log record {i + 1}") : null;
            if (batch.Count > 0 && (record is null || record.Op != "teach" || record.Version != store.Version + 1))
            {
                store.Replay(batch, $"{name}: the batch at version {store.Version + 1}");
                batch.Clear();
            }
            if (record is null) break;
            string at = $"{name}: log record {i + 1}";
            if (record.Version != store.Version + 1) throw new InvalidDataException($"{at}: version {record.Version}; the next edit is version {store.Version + 1}");
            if (record.Op == "teach")
            {
                batch.Add((record.Id, new TeachRow(batch.Count + 1, i + 1, record.Phrase, record.Role!, 0)));
                continue;
            }
            var expected = store._ids.Next(record.Version);
            if (record.Id != expected) throw new InvalidDataException($"{at}: id {record.Id}; this store's seed gives {expected} here");
            var taught = store.Find(record.Phrase);
            if (taught is null || taught.Phrase != record.Phrase) throw new InvalidDataException($"{at}: forgets '{record.Phrase}', which isn't taught");
            store._log.Add(record);
            store._taught.Remove(Canonical(taught.Phrase));
            store.Version = record.Version;
            store.Reindex();
        }
        return store;
    }

    private void Replay(List<(Uuid128 Id, TeachRow Row)> batch, string at)
    {
        var report = Check([.. batch.Select(b => b.Row)]);
        if (report.Conflicts.Count > 0)
            throw new InvalidDataException($"{at}: the checks refuse it: " + string.Join("; ", report.Conflicts.Select(c => $"{c.Kind}: {c.Detail}")));
        ulong next = Version + 1;
        foreach (var (id, row) in batch)
        {
            var expected = _ids.Next(next);
            if (id != expected) throw new InvalidDataException($"{at}: id {id}; this store's seed gives {expected} here");
            _log.Add(new TeachLogRecord(id, next, "teach", row.Phrase, row.Role));
            _taught.Add(Canonical(row.Phrase), new TaughtPhrase(id, next, row.Phrase, row.Role));
        }
        Version = next;
        Reindex();
    }

    private static TeachLogRecord Record(JsonNode? node, string at)
    {
        if (node is not JsonObject r) throw new InvalidDataException($"{at}: a log record is an object");
        string? op = Text(r["op"]);
        var keys = op switch
        {
            "teach" => TeachKeys,
            "forget" => ForgetKeys,
            _ => throw new InvalidDataException($"{at}: 'op' is \"teach\" or \"forget\""),
        };
        if (r.Count != keys.Length || keys.Any(k => !r.ContainsKey(k)))
            throw new InvalidDataException($"{at}: a {op} record has exactly: {string.Join(", ", keys)}");
        Uuid128 id;
        try { id = Uuid128.Parse(Text(r["id"]) ?? ""); }
        catch (FormatException e) { throw new InvalidDataException($"{at}: {e.Message}"); }
        if (Integer(r["version"]) is not { } version || version < 1) throw new InvalidDataException($"{at}: 'version' is an integer from 1");
        string phrase = Text(r["phrase"]) ?? throw new InvalidDataException($"{at}: 'phrase' isn't a string");
        if (op == "forget") return new TeachLogRecord(id, (ulong)version, op, phrase, null);
        string role = Text(r["role"]) ?? throw new InvalidDataException($"{at}: 'role' isn't a string");
        if (Integer(r["derived"]) != 0)
            throw new InvalidDataException($"{at}: derived is {JsonValues.ToCompact(r["derived"])}; a store holds only phrases a person confirmed (derived 0)");
        return new TeachLogRecord(id, (ulong)version, op, phrase, role);
    }

    private static string? Text(JsonNode? node) => node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    /// <summary>A number written as plain digits (no fraction or exponent, as this class writes them), or null.</summary>
    private static long? Integer(JsonNode? node)
    {
        if (JsonValues.TypeOf(node) != "number") return null;
        string text = JsonValues.ToCompact(node);
        return text.Length > 0 && text.All(char.IsAsciiDigit) && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long n) ? n : null;
    }
}
