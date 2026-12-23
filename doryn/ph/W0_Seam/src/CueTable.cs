using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Doryn.Automation.Actions;
using Doryn.Automation.Planning;
using Doryn.Training;

namespace Doryn.PostHorizon.W0_Seam;

/// <summary>
/// One request as the cue table reads it: its view-1 registers, its text in lower case with every register blanked
/// (so no cue matches inside a value), the roles a cue names with where the first one starts, the table's three keys
/// from most to least specific, and the leading cue words in it that no matched cue explains.
/// </summary>
public sealed record Reading(RequestView View, string Masked, IReadOnlyList<(int Position, string Role)> Cued, IReadOnlyList<string> Keys,
                             IReadOnlyList<string> LooseHeads);

/// <summary>
/// EXPERIMENTAL (outside PATHWAY.md: not pre-registered, never examined, no accuracy claim; ph/README.md). Reads a
/// request against the cues of the roles it is given: the lexicon's, and any a later brick adds. A cue matches as <see cref="PlanGuards.CuePattern"/> says,
/// on the blanked text. The keys are:
/// 0, the cued roles and the typed registers in the order they appear, then the cued scale operators;
/// 1, the roles in order, the register types in order, the operators;
/// 2, the roles sorted and the register types sorted.
/// </summary>
public sealed partial class CueReader
{
    /// <summary>The request view the table reads and answers in: argument registers (SPEC §6.1a).</summary>
    public const int View = 1;

    public const int Levels = 3;

    [GeneratedRegex("[a-z0-9]+(?:'[a-z]+)?", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    private sealed record Entry(Regex Pattern, string[] Runs, string[] Words);

    private readonly List<(string Role, List<Entry> Cues)> _roles = [];
    private readonly PlanGuards _guards;

    /// <summary>Each cue's leading word: the first word of its first fixed run.</summary>
    public IReadOnlySet<string> Heads { get; }

    /// <summary>A reader over <paramref name="roles"/>' cues and the guards built on the same roles.</summary>
    public CueReader(IReadOnlyDictionary<string, Role> roles, PlanGuards guards)
    {
        _guards = guards;
        var heads = new HashSet<string>(StringComparer.Ordinal);
        foreach (var role in roles.Values.OrderBy(r => r.Name, StringComparer.Ordinal))
        {
            var cues = new List<Entry>();
            foreach (var cue in role.Cues)
            {
                var entry = Compile(cue);
                if (entry.Words.Length > 0) heads.Add(entry.Words[0]);
                cues.Add(entry);
            }
            _roles.Add((role.Name, cues));
        }
        Heads = heads;
    }

    /// <summary>A reader over the sources' own roles, with the guards (PATHWAY §12's G1 to G4) built on them.</summary>
    public static CueReader For(DataSources sources, ActionRegistry? registry = null) =>
        new(sources.Roles, new PlanGuards(sources.Roles, sources.Families, registry ?? ActionRegistry.Default()));

    private static Entry Compile(Cue cue)
    {
        var fixedRuns = cue.Pieces.Where(p => !p.IsSlot).Select(p => p.Text).ToList();
        return new Entry(new Regex(PlanGuards.CuePattern(cue.Text), RegexOptions.CultureInvariant | RegexOptions.NonBacktracking),
                         [.. fixedRuns.Select(r => r.Trim()).Where(r => r.Length > 0)],
                         [.. fixedRuns.SelectMany(r => Word().Matches(r.ToLowerInvariant()).Select(m => m.Value))]);
    }

    /// <summary>Where a cue's pattern first matches the blanked text, or -1. A match needs every fixed run, so a text
    /// without one is skipped before the pattern runs.</summary>
    private static int Match(Entry cue, string masked)
    {
        foreach (string run in cue.Runs)
            if (!masked.Contains(run, StringComparison.Ordinal)) return -1;
        var m = cue.Pattern.Match(masked);
        return m.Success ? m.Index : -1;
    }

    /// <summary>The request in lower case with every register's span blanked.</summary>
    public static string Mask(string request, RequestView view)
    {
        var chars = request.ToLowerInvariant().ToCharArray();
        foreach (var r in view.Registers)
            for (int i = r.Start; i < r.Start + r.Length && i < chars.Length; i++) chars[i] = '#';
        return new string(chars);
    }

    public Reading Read(string request)
    {
        var view = RequestView.Of(request, View);
        string masked = Mask(request, view);
        var cued = new List<(int Position, string Role)>();
        var explained = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (role, cues) in _roles)
        {
            int first = -1;
            foreach (var cue in cues)
            {
                int at = Match(cue, masked);
                if (at < 0) continue;
                if (first < 0 || at < first) first = at;
                explained.UnionWith(cue.Words);
            }
            if (first >= 0) cued.Add((first, role));
        }
        cued.Sort((a, b) => a.Position != b.Position ? a.Position.CompareTo(b.Position) : string.CompareOrdinal(a.Role, b.Role));
        var registers = view.Registers.Select(r => (Position: r.Start, Token: "$" + r.Type)).ToList();
        string operators = string.Join(",", _guards.CuedOperators(request));
        var mixed = cued.Select(c => (c.Position, Token: c.Role)).Concat(registers)
            .OrderBy(t => t.Position).ThenBy(t => t.Token, StringComparer.Ordinal).Select(t => t.Token);
        string[] keys =
        [
            string.Join(" ", mixed) + " | " + operators,
            string.Join(" ", cued.Select(c => c.Role)) + " | " + string.Join(" ", registers.Select(t => t.Token)) + " | " + operators,
            string.Join(" ", cued.Select(c => c.Role).Order(StringComparer.Ordinal)) + " | "
                + string.Join(" ", registers.Select(t => t.Token).Order(StringComparer.Ordinal)),
        ];
        var loose = Word().Matches(masked).Select(m => m.Value).Where(w => Heads.Contains(w) && !explained.Contains(w))
            .Distinct(StringComparer.Ordinal).ToList();
        return new Reading(view, masked, cued, keys, loose);
    }

    /// <summary>
    /// Whether a candidate cue for <paramref name="role"/> would change how a reading names that role: it matches, and
    /// the role is not cued there yet or would start earlier. A teach store can refuse a cue that does this to a training request.
    /// </summary>
    public static Func<Reading, bool> Rereading(Cue candidate, string role)
    {
        var cue = Compile(candidate);
        return reading =>
        {
            int at = Match(cue, reading.Masked);
            if (at < 0) return false;
            foreach (var (position, name) in reading.Cued)
                if (name == role) return at < position;
            return true;
        };
    }
}

/// <summary>Where the table found a request: the first level whose key training saw (-1: none), and that key's one
/// output, null when training gave the key more than one output or none.</summary>
public readonly record struct Found(int Level, string? Output)
{
    /// <summary>The table answers only a key with exactly one training output.</summary>
    public bool Sure => Output is not null;
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). The cue table, the lookup of the zero-model checks: for each key level, each key training saw with its one output, or null
/// where training gave it several; and rule 3's words, the cue heads no training request leaves unexplained. It answers
/// at the first level that saw the request's key, and only when that key has one output. It never guesses a majority.
/// </summary>
public sealed class CueTable
{
    private readonly Dictionary<string, string?>[] _levels;

    public IReadOnlySet<string> Heads { get; }

    private CueTable(Dictionary<string, string?>[] levels, IReadOnlySet<string> heads) => (_levels, Heads) = (levels, heads);

    /// <summary>The table of these training pairs (a request and its output in register form), read by <paramref name="reader"/>.</summary>
    public static CueTable Build(CueReader reader, IEnumerable<(string Request, string Output)> training) =>
        Build(reader, training.Select(t => (reader.Read(t.Request), t.Output)));

    /// <summary>The table of Pass 2's training split: each request with its gold output in register form.</summary>
    public static CueTable OfTraining(CueReader reader, PhData data) =>
        Build(reader, data.Train.Select(e => (e.Request, data.InView(e, CueReader.View).Output)));

    public static CueTable Build(CueReader reader, IEnumerable<(Reading Reading, string Output)> training)
    {
        var levels = new Dictionary<string, string?>[CueReader.Levels];
        for (int k = 0; k < levels.Length; k++) levels[k] = new(StringComparer.Ordinal);
        var loose = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (reading, output) in training)
        {
            loose.UnionWith(reading.LooseHeads);
            for (int k = 0; k < levels.Length; k++)
            {
                if (!levels[k].TryGetValue(reading.Keys[k], out string? seen)) levels[k][reading.Keys[k]] = output;
                else if (seen is not null && seen != output) levels[k][reading.Keys[k]] = null;
            }
        }
        return new CueTable(levels, reader.Heads.Where(h => !loose.Contains(h)).ToHashSet(StringComparer.Ordinal));
    }

    public int Count(int level) => _levels[level].Count;

    public Found Find(Reading reading)
    {
        for (int k = 0; k < _levels.Length; k++)
            if (_levels[k].TryGetValue(reading.Keys[k], out string? output)) return new Found(k, output);
        return new Found(-1, null);
    }

    /// <summary>Rule 3: the request's leading cue words that no matched cue explains, among those training never leaves so.</summary>
    public IReadOnlyList<string> Unexplained(Reading reading) => [.. reading.LooseHeads.Where(Heads.Contains)];

    public JsonObject ToJson() => new()
    {
        ["levels"] = new JsonArray([.. _levels.Select(level => (JsonNode)new JsonObject(
            level.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))))]),
        ["heads"] = new JsonArray([.. Heads.Order(StringComparer.Ordinal).Select(h => (JsonNode)h)]),
    };

    /// <summary>The table that <see cref="ToJson"/> wrote. Refuses any other shape; nothing is repaired.</summary>
    public static CueTable Parse(JsonNode? json)
    {
        if (json is not JsonObject o || o.Count != 2 || o["levels"] is not JsonArray levels || levels.Count != CueReader.Levels || o["heads"] is not JsonArray heads)
            throw new InvalidDataException($"the table needs exactly 'levels' ({CueReader.Levels} objects) and 'heads'");
        var parsed = new Dictionary<string, string?>[CueReader.Levels];
        for (int k = 0; k < parsed.Length; k++)
        {
            if (levels[k] is not JsonObject level) throw new InvalidDataException($"the table level {k} isn't an object");
            parsed[k] = new(StringComparer.Ordinal);
            foreach (var (key, value) in level)
                parsed[k][key] = value switch
                {
                    null => null,
                    JsonValue v when v.TryGetValue(out string? text) => text,
                    _ => throw new InvalidDataException($"the table level {k} holds a value that is neither a string nor null"),
                };
        }
        var words = new HashSet<string>(StringComparer.Ordinal);
        foreach (var h in heads)
            if (h is not JsonValue v || !v.TryGetValue(out string? word) || !words.Add(word))
                throw new InvalidDataException("the table heads are distinct strings");
        return new CueTable(parsed, words);
    }
}
