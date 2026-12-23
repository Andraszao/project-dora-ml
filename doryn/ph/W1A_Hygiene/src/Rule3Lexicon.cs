using System.Text.RegularExpressions;
using Doryn.PostHorizon.W0_Seam;
using Doryn.Training;

namespace Doryn.PostHorizon.W1A_Hygiene;

/// <summary>A word of a request outside its registers: its text, where it starts, and the clause it stands in.</summary>
public readonly record struct ClauseWord(string Text, int Start, int Clause);

/// <summary>
/// A request cut into clauses, as Rule 3's definitions (ii) and (iii) read it. The text is <see cref="CueReader"/>'s
/// masked text: lower case, every register blanked, so quoted, numeric, JSON and dotted-path values are never read as
/// words. A clause is a maximal run of that text with no break in it, where a break is a register, one of the
/// characters <c>, ; : . ! ? ( )</c>, or a dash with a space on each side. A clause is matched when one of its words
/// starts inside a span where a cue of the lexicon matches (<see cref="Doryn.Training.PlanGuards.CuePattern"/>).
/// </summary>
public sealed class RequestAnalysis
{
    internal RequestAnalysis(string masked, IReadOnlyList<string> rawWords, IReadOnlyList<ClauseWord> words, IReadOnlySet<int> matchedClauses) =>
        (Masked, RawWords, Words, MatchedClauses) = (masked, rawWords, words, matchedClauses);

    public string Masked { get; }

    /// <summary>Every word of the request in lower case, values included, in order.</summary>
    public IReadOnlyList<string> RawWords { get; }

    /// <summary>The words outside the registers, in order, each with its clause.</summary>
    public IReadOnlyList<ClauseWord> Words { get; }

    /// <summary>The clauses (by number) that a cue match reaches.</summary>
    public IReadOnlySet<int> MatchedClauses { get; }

    public bool Matched(int clause) => MatchedClauses.Contains(clause);
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). What Rule 3's definitions know, all of it taken from the sources' lexicon and from
/// Pass 2's training requests (never from validation or the external rows):
/// <list type="bullet">
/// <item>the words of training requests, values included (<see cref="RawVocabulary"/>) and outside the registers
/// (<see cref="Vocabulary"/>);</item>
/// <item>the cue words: every word of a cue's fixed text, and Pass 2's per-role cue-word sets (<see cref="CueVocabulary"/>);</item>
/// <item>the frame words: words that stand in a training clause no cue reaches (openers, closers, layouts, object
/// phrases), and the operation words, the cue words that training never leaves in such a clause
/// (<see cref="OperationWords"/>). That split is the data's own definition of filler: no word list is chosen by hand.</item>
/// </list>
/// </summary>
public sealed partial class Rule3Lexicon
{
    [GeneratedRegex("[a-z0-9]+(?:'[a-z]+)?", RegexOptions.CultureInvariant)]
    internal static partial Regex Word();

    private sealed record CompiledCue(string Role, Regex Pattern, string[] Runs);

    private readonly IReadOnlyList<CompiledCue> _cues;

    private Rule3Lexicon(IReadOnlyList<CompiledCue> cues) => _cues = cues;

    public IReadOnlySet<string> RawVocabulary { get; private set; } = new HashSet<string>();
    public IReadOnlySet<string> Vocabulary { get; private set; } = new HashSet<string>();
    public IReadOnlySet<string> CueVocabulary { get; private set; } = new HashSet<string>();
    public IReadOnlySet<string> FrameWords { get; private set; } = new HashSet<string>();
    public IReadOnlySet<string> OperationWords { get; private set; } = new HashSet<string>();

    /// <summary>Per role: the words of its cues' fixed text, and its Pass 2 cue-word set if it has one.</summary>
    public IReadOnlyDictionary<string, IReadOnlySet<string>> RoleWords { get; private set; } = new Dictionary<string, IReadOnlySet<string>>();

    /// <summary>Per role: its cues' leading words (the first word of each cue's first fixed run).</summary>
    public IReadOnlyDictionary<string, IReadOnlySet<string>> RoleHeads { get; private set; } = new Dictionary<string, IReadOnlySet<string>>();

    /// <summary>The training requests this lexicon read.</summary>
    public int TrainingRequests { get; private set; }

    /// <summary>The lexicon of <paramref name="sources"/>' roles and of these training readings (each a training request
    /// read by a <see cref="CueReader"/> over the same sources).</summary>
    public static Rule3Lexicon Build(DataSources sources, IEnumerable<Reading> training)
    {
        var cues = new List<CompiledCue>();
        var roleWords = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        var roleHeads = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        foreach (var role in sources.Roles.Values.OrderBy(r => r.Name, StringComparer.Ordinal))
        {
            var words = new HashSet<string>(StringComparer.Ordinal);
            var heads = new HashSet<string>(StringComparer.Ordinal);
            foreach (var cue in role.Cues)
            {
                var fixedRuns = cue.Pieces.Where(p => !p.IsSlot).Select(p => p.Text).ToList();
                var cueWords = fixedRuns.SelectMany(r => Word().Matches(r.ToLowerInvariant()).Select(m => m.Value)).ToList();
                if (cueWords.Count > 0) heads.Add(cueWords[0]);
                words.UnionWith(cueWords);
                cues.Add(new CompiledCue(role.Name,
                    new Regex(PlanGuards.CuePattern(cue.Text), RegexOptions.CultureInvariant | RegexOptions.NonBacktracking),
                    [.. fixedRuns.Select(r => r.Trim()).Where(r => r.Length > 0)]));
            }
            if (sources.CueWords.TryGetValue(role.Name, out var set)) words.UnionWith(set);
            roleWords[role.Name] = words;
            roleHeads[role.Name] = heads;
        }
        var lexicon = new Rule3Lexicon(cues);
        var raw = new HashSet<string>(StringComparer.Ordinal);
        var vocabulary = new HashSet<string>(StringComparer.Ordinal);
        var frame = new HashSet<string>(StringComparer.Ordinal);
        int n = 0;
        foreach (var reading in training)
        {
            n++;
            var analysis = lexicon.Analyze(reading);
            raw.UnionWith(analysis.RawWords);
            foreach (var w in analysis.Words)
            {
                vocabulary.Add(w.Text);
                if (!analysis.Matched(w.Clause)) frame.Add(w.Text);
            }
        }
        var cueVocabulary = roleWords.Values.SelectMany(w => w).ToHashSet(StringComparer.Ordinal);
        lexicon.RawVocabulary = raw;
        lexicon.Vocabulary = vocabulary;
        lexicon.CueVocabulary = cueVocabulary;
        lexicon.FrameWords = frame;
        lexicon.OperationWords = cueVocabulary.Where(w => !frame.Contains(w)).ToHashSet(StringComparer.Ordinal);
        lexicon.RoleWords = roleWords;
        lexicon.RoleHeads = roleHeads;
        lexicon.TrainingRequests = n;
        return lexicon;
    }

    /// <summary>The request of <paramref name="reading"/> cut into clauses (see <see cref="RequestAnalysis"/>).</summary>
    public RequestAnalysis Analyze(Reading reading)
    {
        string masked = reading.Masked;
        var inRegister = new bool[masked.Length];
        foreach (var r in reading.View.Registers)
            for (int i = r.Start; i < r.Start + r.Length && i < inRegister.Length; i++) inRegister[i] = true;
        // clause[i]: how many breaks stand before position i, so two positions share a clause when no break lies between.
        var clause = new int[masked.Length];
        int breaks = 0;
        for (int i = 0; i < masked.Length; i++)
        {
            if (inRegister[i] || IsBreak(masked, i)) breaks++;
            clause[i] = breaks;
        }
        var spans = new List<(int Start, int End)>();
        foreach (var cue in _cues)
        {
            if (!cue.Runs.All(run => masked.Contains(run, StringComparison.Ordinal))) continue;
            foreach (var m in cue.Pattern.EnumerateMatches(masked)) spans.Add((m.Index, m.Index + m.Length));
        }
        var words = new List<ClauseWord>();
        var matched = new HashSet<int>();
        foreach (var m in Word().EnumerateMatches(masked))
        {
            var word = new ClauseWord(masked.Substring(m.Index, m.Length), m.Index, clause[m.Index]);
            words.Add(word);
            foreach (var (start, end) in spans)
                if (word.Start >= start && word.Start < end) { matched.Add(word.Clause); break; }
        }
        string lower = reading.View.Request.ToLowerInvariant();
        var rawWords = new List<string>();
        foreach (var m in Word().EnumerateMatches(lower)) rawWords.Add(lower.Substring(m.Index, m.Length));
        return new RequestAnalysis(masked, rawWords, words, matched);
    }

    private static bool IsBreak(string s, int i) => s[i] switch
    {
        ',' or ';' or ':' or '.' or '!' or '?' or '(' or ')' => true,
        '-' => i > 0 && i + 1 < s.Length && s[i - 1] == ' ' && s[i + 1] == ' ',
        _ => false,
    };
}
