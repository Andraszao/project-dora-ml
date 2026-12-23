using System.Globalization;
using System.Text;
using Doryn.Training;

namespace Doryn.PostHorizon.W1B_TurnBuffer;

/// <summary>
/// One phrase that a request lexicon writes: its runs of fixed words, in order, split wherever a value goes. A run is
/// written whole wherever the phrase is used, so a mask made of a whole run matches every request that uses it.
/// </summary>
public sealed record SourcePhrase(string Origin, IReadOnlyList<string> Runs);

/// <summary>A mask derived from a source run that holds a turn cue: the run's words, the cue, and where the run comes from.</summary>
public sealed record DerivedMask(string Text, string Cue, string Origin, int Origins);

/// <summary>
/// A source run that holds a turn cue and nothing else but cue words, fillers and object words. Masking it would hide
/// the cue itself ("cancel it" is both), so it is refused, never masked.
/// </summary>
public sealed record MaskConflict(string Run, string Origin);

/// <summary>
/// The rule that replaced run 1's hand-typed masks (run 2, 2026-12-23): <b>every run of fixed words that the request
/// lexicon can write and that holds a turn cue becomes a mask</b>, so that the recognizer never reads the request
/// lexicon's own words as a turn cue. It is computed, never typed: <see cref="PhrasesOf"/> reads every phrase the
/// sources can write (each role's cue template, its object slot filled every way the generator fills it, and every
/// fragment, split at its markers), and <see cref="Derive(TurnLexicon, IEnumerable{SourcePhrase})"/> masks each run in
/// which the lexicon's own matcher finds a cue at any position (a lead cue inside a run counts too: a run's place in a
/// request varies). A run with no word of its own beside cue words, fillers and object words is a conflict: the
/// derivation reports it and <see cref="ToLexicon"/> refuses to build. Values are never read: they are the user's
/// content, not the lexicon's.
/// </summary>
public sealed class SourceMasks
{
    /// <summary>The fragment pools whose entries the generator writes into a cue's object slot as words.</summary>
    public static bool IsObjectWordPool(string pool)
    {
        string name = pool.StartsWith(DataSources.Pass2Prefix, StringComparison.Ordinal) ? pool[DataSources.Pass2Prefix.Length..] : pool;
        return name is "anaphors.value" or "anaphors.result" || IsObjectPhrasePool(name);
    }

    private static bool IsObjectPhrasePool(string name) => name.StartsWith("objp.", StringComparison.Ordinal);

    private SourceMasks(TurnLexicon lexicon, IReadOnlyList<DerivedMask> masks, IReadOnlyList<MaskConflict> conflicts, int phrases, int runs) =>
        (Base, Masks, Conflicts, Phrases, Runs) = (lexicon, masks, conflicts, phrases, runs);

    /// <summary>The lexicon the masks were derived for.</summary>
    public TurnLexicon Base { get; }

    /// <summary>The masks the base lexicon lacks, ordered by text.</summary>
    public IReadOnlyList<DerivedMask> Masks { get; }

    /// <summary>The runs that hold a cue and no word of their own, ordered by text.</summary>
    public IReadOnlyList<MaskConflict> Conflicts { get; }

    /// <summary>How many phrases and runs were read.</summary>
    public int Phrases { get; }

    public int Runs { get; }

    /// <summary>The base lexicon with the derived masks. Refused while there is a conflict.</summary>
    public TurnLexicon ToLexicon()
    {
        if (Conflicts.Count > 0)
            throw new InvalidOperationException(
                $"{Conflicts.Count} source run(s) hold a turn cue and no word of their own, so no mask can separate them: " +
                string.Join("; ", Conflicts.Take(5).Select(c => $"'{c.Run}' ({c.Origin})")));
        return Base.With(Masks.Select(m => CuePhrase.Mask(m.Text)).ToArray());
    }

    /// <summary>The masks for <paramref name="lexicon"/> from the phrases of <paramref name="sources"/>.</summary>
    public static SourceMasks Derive(TurnLexicon lexicon, DataSources sources) => Derive(lexicon, PhrasesOf(sources));

    public static SourceMasks Derive(TurnLexicon lexicon, IEnumerable<SourcePhrase> phrases)
    {
        ArgumentNullException.ThrowIfNull(lexicon);
        var probe = new WordListRecognizer(Probe(lexicon));
        var cues = lexicon.Phrases.Where(p => p.Intent != TurnIntents.None).Select(p => p.Text.Split(' ')).ToArray();
        var existing = lexicon.Phrases.Select(p => p.Text).ToHashSet(StringComparer.Ordinal);
        var found = new SortedDictionary<string, DerivedMask>(StringComparer.Ordinal);
        var conflicts = new SortedDictionary<string, MaskConflict>(StringComparer.Ordinal);
        int phraseCount = 0, runCount = 0;
        foreach (var phrase in phrases)
        {
            phraseCount++;
            foreach (string run in phrase.Runs)
            {
                runCount++;
                var words = Words(run);
                if (words.Length == 0 || probe.Recognize(run).All == TurnIntents.None) continue;
                string text = string.Join(' ', words);
                if (!HasOwnWord(words, cues, lexicon))
                {
                    conflicts.TryAdd(text, new MaskConflict(text, phrase.Origin));
                    continue;
                }
                if (existing.Contains(text)) continue;
                found[text] = found.TryGetValue(text, out var m)
                    ? m with { Origins = m.Origins + 1 }
                    : new DerivedMask(text, CueIn(words, cues), phrase.Origin, 1);
            }
        }
        return new SourceMasks(lexicon, [.. found.Values], [.. conflicts.Values], phraseCount, runCount);
    }

    /// <summary>The lexicon's matcher with every cue read anywhere, and its masks kept.</summary>
    private static TurnLexicon Probe(TurnLexicon lexicon) => new(
        lexicon.Phrases.Select(p => p.Intent == TurnIntents.None ? p : new CuePhrase(p.Intent, p.Text, PhraseAnchor.Anywhere)),
        lexicon.Fillers, lexicon.Objects);

    /// <summary>A run's words as the recognizer reads them: lower case, apostrophes as ASCII, punctuation dropped.</summary>
    public static string[] Words(string run)
    {
        var words = new List<string>();
        int pos = 0;
        var sb = new StringBuilder();
        while (WordListRecognizer.NextWord(run, ref pos, out int s, out int l))
        {
            sb.Clear();
            for (int i = s; i < s + l; i++) sb.Append(WordListRecognizer.Fold(run[i]));
            words.Add(sb.ToString());
        }
        return [.. words];
    }

    /// <summary>Whether a word is left once every cue occurrence, filler and object word is set aside.</summary>
    private static bool HasOwnWord(string[] words, string[][] cues, TurnLexicon lexicon)
    {
        var covered = new bool[words.Length];
        foreach (var cue in cues)
            for (int i = 0; i + cue.Length <= words.Length; i++)
                if (words.AsSpan(i, cue.Length).SequenceEqual(cue))
                    for (int k = 0; k < cue.Length; k++) covered[i + k] = true;
        int own = 0;
        for (int i = 0; i < words.Length; i++)
            if (!covered[i] && !lexicon.Fillers.Contains(words[i]) && !lexicon.Objects.Contains(words[i])) own++;
        return own > 0;
    }

    private static string CueIn(string[] words, string[][] cues)
    {
        foreach (var cue in cues)
            for (int i = 0; i + cue.Length <= words.Length; i++)
                if (words.AsSpan(i, cue.Length).SequenceEqual(cue)) return string.Join(' ', cue);
        return "";
    }

    /// <summary>
    /// Every phrase the sources write, in a fixed order: each role's cue templates (roles by name), with the object slot
    /// filled every way the generator fills it (a value; an object phrase and a value; an anaphor or an object phrase as
    /// words), a separator slot by each separator's name and any other slot by a value; then every fragment of every pool
    /// (pools by name), split at its <c>{markers}</c>.
    /// </summary>
    public static IReadOnlyList<SourcePhrase> PhrasesOf(DataSources sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var objectWords = new List<string>();
        var objectPhrases = new List<string>();
        foreach (var (pool, entries) in sources.Fragments.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!IsObjectWordPool(pool)) continue;
            objectWords.AddRange(entries);
            string name = pool.StartsWith(DataSources.Pass2Prefix, StringComparison.Ordinal) ? pool[DataSources.Pass2Prefix.Length..] : pool;
            if (IsObjectPhrasePool(name)) objectPhrases.AddRange(entries);
        }
        var objFills = new List<Fill> { Fill.Value };
        objFills.AddRange(objectPhrases.Distinct(StringComparer.Ordinal).Select(p => new Fill(p, true)));
        objFills.AddRange(objectWords.Distinct(StringComparer.Ordinal).Select(w => new Fill(w, false)));
        var sepFills = sources.Separators.Select(s => new Fill(s.Name, false)).ToList();

        var phrases = new List<SourcePhrase>();
        foreach (var (roleName, role) in sources.Roles.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            foreach (var cue in role.Cues)
            {
                var slots = cue.Pieces.Select(p => !p.IsSlot ? null : p.Text switch
                {
                    "obj" => objFills,
                    "sep" => sepFills,
                    _ => [Fill.Value],
                }).ToArray();
                Expand(cue, slots, 0, [], new StringBuilder(), [], role: roleName, phrases);
            }
        }
        foreach (var (pool, entries) in sources.Fragments.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            for (int i = 0; i < entries.Count; i++)
                phrases.Add(new SourcePhrase($"fragment {pool}[{i.ToString(CultureInfo.InvariantCulture)}]", SplitAtMarkers(entries[i])));
        return phrases;
    }

    /// <summary>What fills a slot: a value (the run ends), or words, followed by a value when <see cref="ThenValue"/>.</summary>
    private readonly record struct Fill(string? Words, bool ThenValue)
    {
        public static Fill Value => new(null, false);
    }

    private static void Expand(Cue cue, List<Fill>?[] slots, int at, List<string> runs, StringBuilder run, List<string> fills,
                               string role, List<SourcePhrase> into)
    {
        if (at == cue.Pieces.Count)
        {
            var done = new List<string>(runs) { run.ToString() };
            string how = fills.Count == 0 ? "" : $" with {string.Join(", ", fills)}";
            into.Add(new SourcePhrase($"role {role}, cue '{cue.Text}'{how}", done.Where(r => r.Length > 0).ToList()));
            return;
        }
        var piece = cue.Pieces[at];
        if (!piece.IsSlot)
        {
            int mark = run.Length;
            run.Append(piece.Text);
            Expand(cue, slots, at + 1, runs, run, fills, role, into);
            run.Length = mark;
            return;
        }
        foreach (var fill in slots[at]!)
        {
            int mark = run.Length;
            var nextRuns = runs;
            var nextRun = run;
            if (fill.Words is not null) run.Append(fill.Words);
            if (fill.Words is null || fill.ThenValue)
            {
                nextRuns = [.. runs, run.ToString()];
                nextRun = new StringBuilder();
            }
            fills.Add(fill.Words is null ? $"{piece.Text} = a value" : fill.ThenValue ? $"{piece.Text} = '{fill.Words}' and a value" : $"{piece.Text} = '{fill.Words}'");
            Expand(cue, slots, at + 1, nextRuns, nextRun, fills, role, into);
            fills.RemoveAt(fills.Count - 1);
            run.Length = mark;
        }
    }

    /// <summary>A fragment's runs: its text between <c>{markers}</c>.</summary>
    public static IReadOnlyList<string> SplitAtMarkers(string fragment)
    {
        var runs = new List<string>();
        int at = 0;
        while (at <= fragment.Length)
        {
            int open = fragment.IndexOf('{', at);
            int close = open < 0 ? -1 : fragment.IndexOf('}', open);
            if (open < 0 || close < 0)
            {
                runs.Add(fragment[at..]);
                break;
            }
            runs.Add(fragment[at..open]);
            at = close + 1;
        }
        return runs.Where(r => r.Length > 0).ToList();
    }
}

/// <summary>The derived masks as a lexicon (run 2): what W2A's host should read turns with.</summary>
public static class SourceMaskLexicon
{
    /// <summary>
    /// <paramref name="lexicon"/> with every mask <see cref="SourceMasks"/> derives from <paramref name="sources"/>.
    /// Refused while a source run conflicts with a cue.
    /// </summary>
    public static TurnLexicon WithSourceMasks(this TurnLexicon lexicon, DataSources sources) =>
        SourceMasks.Derive(lexicon, sources).ToLexicon();
}
