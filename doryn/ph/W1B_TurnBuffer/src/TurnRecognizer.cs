namespace Doryn.PostHorizon.W1B_TurnBuffer;

/// <summary>
/// What a turn's words say about the pending command. The values are the precedence: when several are found, the
/// highest is the primary one (a negation over a correction, a correction over a cancel, a cancel over an escalation).
/// </summary>
[Flags]
public enum TurnIntents : byte
{
    None = 0,

    /// <summary>Scope escalation ("send every ..."): the command needs an approval.</summary>
    Escalation = 1,

    /// <summary>"wait no" / "cancel": drop the pending command.</summary>
    Cancel = 2,

    /// <summary>"actually ..." / "make that ...": replace the pending command by what follows.</summary>
    Correction = 4,

    /// <summary>"don't" / "never": drop the pending command.</summary>
    Negation = 8,
}

/// <summary>Where in a turn a phrase counts.</summary>
public enum PhraseAnchor : byte
{
    /// <summary>At the start of the turn, after any filler words ("oh, actually ...").</summary>
    Lead = 0,

    /// <summary>The whole turn, apart from filler words before it and object words after it ("cancel that").</summary>
    Alone = 1,

    /// <summary>Anywhere, as whole words.</summary>
    Anywhere = 2,
}

/// <summary>
/// One phrase of a word list: lower-case words separated by single spaces, each word letters, digits and apostrophes.
/// An intent of <see cref="TurnIntents.None"/> makes it a masking phrase: its words are not read for cues (an idiom
/// such as "if you don't mind" is not a negation), and where one starts at a turn's lead, the lead ends there (since
/// run 2: "make that quiet: ..." is a request, not "make that" and a correction).
/// </summary>
public readonly record struct CuePhrase(TurnIntents Intent, string Text, PhraseAnchor Anchor)
{
    public static CuePhrase Mask(string text) => new(TurnIntents.None, text, PhraseAnchor.Anywhere);
}

/// <summary>
/// What a recognizer found: every intent, the primary one by precedence, and where the corrected request starts (the
/// index just after a correction phrase, or -1 when there is none).
/// </summary>
public readonly record struct Recognition(TurnIntents All, TurnIntents Primary, int Rest)
{
    public static Recognition Nothing => new(TurnIntents.None, TurnIntents.None, -1);

    public bool Has(TurnIntents intent) => (All & intent) != 0;
}

/// <summary>The cancel/override recognizer. W2A may plug in its own; <see cref="WordListRecognizer"/> is the default.</summary>
public interface ITurnRecognizer
{
    /// <summary>Reads one turn. Must allocate nothing.</summary>
    Recognition Recognize(ReadOnlySpan<char> text);
}

/// <summary>
/// The word lists a <see cref="WordListRecognizer"/> reads. Immutable: <see cref="With"/>, <see cref="WithFillers"/> and
/// <see cref="WithObjects"/> return a new lexicon. A phrase or word that isn't in normal form is refused, never repaired,
/// and so is a phrase listed twice.
/// </summary>
public sealed class TurnLexicon
{
    /// <summary>
    /// The card's words: corrections "actually" and "make that" (lead), cancels "wait no" (lead) and "cancel" (alone),
    /// negations "don't", "do not" and "never" (anywhere), escalations "every", "everyone" and "everything" (anywhere).
    /// Masked: "if you don't mind" (a fragment of Pass 2's requests), "change every" (text.replace's own cue) and
    /// "ahead of everything" (a fragment of Pass 2's requests). Unchanged in run 2, and it still reads two of Pass 2's
    /// training requests as corrections: a host in front of the engine reads turns with
    /// <c>TurnLexicon.Default.WithSourceMasks(sources)</c> (<see cref="SourceMasks"/>), which adds a mask for every run of
    /// the request lexicon that holds a cue.
    /// </summary>
    public static TurnLexicon Default { get; } = new(
        new CuePhrase[]
        {
            new(TurnIntents.Correction, "actually", PhraseAnchor.Lead),
            new(TurnIntents.Correction, "make that", PhraseAnchor.Lead),
            new(TurnIntents.Cancel, "wait no", PhraseAnchor.Lead),
            new(TurnIntents.Cancel, "cancel", PhraseAnchor.Alone),
            new(TurnIntents.Negation, "don't", PhraseAnchor.Anywhere),
            new(TurnIntents.Negation, "do not", PhraseAnchor.Anywhere),
            new(TurnIntents.Negation, "never", PhraseAnchor.Anywhere),
            new(TurnIntents.Escalation, "every", PhraseAnchor.Anywhere),
            new(TurnIntents.Escalation, "everyone", PhraseAnchor.Anywhere),
            new(TurnIntents.Escalation, "everything", PhraseAnchor.Anywhere),
            CuePhrase.Mask("if you don't mind"),
            CuePhrase.Mask("change every"),
            CuePhrase.Mask("ahead of everything"),
        },
        new[] { "oh", "um", "uh", "hmm", "ok", "okay", "sorry", "no", "wait", "hey", "please" },
        new[] { "that", "it", "this", "please", "now" });

    public TurnLexicon(IEnumerable<CuePhrase> phrases, IEnumerable<string> fillers, IEnumerable<string> objects)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<CuePhrase>();
        foreach (var p in phrases)
        {
            if (p.Intent != TurnIntents.None && !IsSingle(p.Intent))
                throw new ArgumentException($"phrase '{p.Text}': one intent a phrase, not {p.Intent}", nameof(phrases));
            if (p.Anchor is not (PhraseAnchor.Lead or PhraseAnchor.Alone or PhraseAnchor.Anywhere))
                throw new ArgumentException($"phrase '{p.Text}': unknown anchor {p.Anchor}", nameof(phrases));
            if (p.Intent == TurnIntents.None && p.Anchor != PhraseAnchor.Anywhere)
                throw new ArgumentException($"masking phrase '{p.Text}' must be anchored Anywhere", nameof(phrases));
            if (!IsNormal(p.Text, words: true))
                throw new ArgumentException($"phrase '{p.Text}' is not lower-case words separated by single spaces", nameof(phrases));
            if (!seen.Add(p.Text)) throw new ArgumentException($"phrase '{p.Text}' is listed twice", nameof(phrases));
            list.Add(p);
        }
        Phrases = list.AsReadOnly();
        Fillers = Words(fillers, nameof(fillers));
        Objects = Words(objects, nameof(objects));
    }

    public IReadOnlyList<CuePhrase> Phrases { get; }

    /// <summary>Words that may come before a lead or alone phrase.</summary>
    public IReadOnlyList<string> Fillers { get; }

    /// <summary>Words that may come after an alone phrase.</summary>
    public IReadOnlyList<string> Objects { get; }

    public TurnLexicon With(params CuePhrase[] more) => new(Phrases.Concat(more), Fillers, Objects);

    public TurnLexicon WithFillers(params string[] more) => new(Phrases, Fillers.Concat(more), Objects);

    public TurnLexicon WithObjects(params string[] more) => new(Phrases, Fillers, Objects.Concat(more));

    private static IReadOnlyList<string> Words(IEnumerable<string> words, string name)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var w in words)
        {
            if (!IsNormal(w, words: false)) throw new ArgumentException($"'{w}' is not one lower-case word", name);
            if (!seen.Add(w)) throw new ArgumentException($"'{w}' is listed twice", name);
        }
        return seen.Order(StringComparer.Ordinal).ToList().AsReadOnly();
    }

    private static bool IsSingle(TurnIntents i) => i is TurnIntents.Escalation or TurnIntents.Cancel or TurnIntents.Correction or TurnIntents.Negation;

    /// <summary>Lower-case words of word characters (ASCII apostrophe only), one space between words, none at the ends.</summary>
    private static bool IsNormal(string? text, bool words)
    {
        if (string.IsNullOrEmpty(text) || text[0] == ' ' || text[^1] == ' ') return false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == ' ')
            {
                if (!words || text[i - 1] == ' ') return false;
                continue;
            }
            if (!WordListRecognizer.IsWordChar(c) || WordListRecognizer.Fold(c) != c) return false;
        }
        return true;
    }
}

/// <summary>
/// The default recognizer: whole-word phrase lists, case-insensitive, with typographic apostrophes read as ASCII ones.
/// Text between a pair of double quotes is a value, not a cue, and is skipped (an unpaired quote is not a pair). Reading
/// a turn allocates nothing.
/// </summary>
public sealed class WordListRecognizer : ITurnRecognizer
{
    private readonly Cue[] _anywhere;
    private readonly Cue[] _leading;
    private readonly Cue[] _masks;
    private readonly string[] _fillers;
    private readonly string[] _objects;

    private sealed class Cue(TurnIntents intent, PhraseAnchor anchor, string[] words)
    {
        public TurnIntents Intent { get; } = intent;
        public PhraseAnchor Anchor { get; } = anchor;
        public string[] Words { get; } = words;
    }

    public WordListRecognizer(TurnLexicon lexicon)
    {
        ArgumentNullException.ThrowIfNull(lexicon);
        Lexicon = lexicon;
        Cue Of(CuePhrase p) => new(p.Intent, p.Anchor, p.Text.Split(' '));
        _masks = lexicon.Phrases.Where(p => p.Intent == TurnIntents.None).Select(Of).ToArray();
        _anywhere = lexicon.Phrases.Where(p => p.Intent != TurnIntents.None && p.Anchor == PhraseAnchor.Anywhere).Select(Of).ToArray();
        _leading = lexicon.Phrases.Where(p => p.Intent != TurnIntents.None && p.Anchor != PhraseAnchor.Anywhere).Select(Of).ToArray();
        _fillers = lexicon.Fillers.ToArray();
        _objects = lexicon.Objects.ToArray();
    }

    /// <summary>A recognizer over <see cref="TurnLexicon.Default"/>.</summary>
    public static WordListRecognizer Default { get; } = new(TurnLexicon.Default);

    public TurnLexicon Lexicon { get; }

    public Recognition Recognize(ReadOnlySpan<char> text)
    {
        var all = TurnIntents.None;

        // Anywhere: every word position, left to right; a masking phrase consumes its words first.
        int pos = 0;
        while (NextWord(text, ref pos, out int ws, out _))
        {
            if (MatchAny(text, ws, _masks, out int maskEnd))
            {
                pos = maskEnd;
                continue;
            }
            foreach (var cue in _anywhere)
                if (Matches(text, ws, cue.Words, out _)) all |= cue.Intent;
        }

        // Lead and alone: at the first word, then after each filler word or lead phrase before it. The corrected
        // request starts after the last lead phrase ("oh, actually, make that ...").
        int leadEnd = -1;
        pos = 0;
        while (NextWord(text, ref pos, out int ws, out int wl))
        {
            // A masking phrase is the request's own words (run 2): neither a cue nor a filler, so the lead ends there.
            if (MatchAny(text, ws, _masks, out _)) break;
            int end = -1;
            foreach (var cue in _leading)
            {
                if (!Matches(text, ws, cue.Words, out int e)) continue;
                if (cue.Anchor == PhraseAnchor.Alone && !OnlyObjectsAfter(text, e)) continue;
                all |= cue.Intent;
                if (cue.Anchor == PhraseAnchor.Lead && e > end) end = e;
            }
            if (end >= 0)
            {
                leadEnd = pos = end;
                continue;
            }
            if (!IsIn(text.Slice(ws, wl), _fillers)) break;
        }

        return new Recognition(all, Highest(all), (all & TurnIntents.Correction) != 0 ? leadEnd : -1);
    }

    private static TurnIntents Highest(TurnIntents all)
    {
        if ((all & TurnIntents.Negation) != 0) return TurnIntents.Negation;
        if ((all & TurnIntents.Correction) != 0) return TurnIntents.Correction;
        if ((all & TurnIntents.Cancel) != 0) return TurnIntents.Cancel;
        if ((all & TurnIntents.Escalation) != 0) return TurnIntents.Escalation;
        return TurnIntents.None;
    }

    private static bool MatchAny(ReadOnlySpan<char> text, int ws, Cue[] cues, out int end)
    {
        foreach (var cue in cues)
            if (Matches(text, ws, cue.Words, out end)) return true;
        end = ws;
        return false;
    }

    /// <summary>Whether the phrase's words are the consecutive words starting at <paramref name="ws"/>.</summary>
    private static bool Matches(ReadOnlySpan<char> text, int ws, string[] words, out int end)
    {
        int pos = ws;
        end = ws;
        foreach (var word in words)
        {
            if (!NextWord(text, ref pos, out int s, out int l) || !SameWord(text.Slice(s, l), word)) return false;
            end = s + l;
        }
        return true;
    }

    private bool OnlyObjectsAfter(ReadOnlySpan<char> text, int end)
    {
        int pos = end;
        while (NextWord(text, ref pos, out int s, out int l))
            if (!IsIn(text.Slice(s, l), _objects)) return false;
        return true;
    }

    private static bool IsIn(ReadOnlySpan<char> word, string[] list)
    {
        foreach (var w in list)
            if (SameWord(word, w)) return true;
        return false;
    }

    private static bool SameWord(ReadOnlySpan<char> word, string normal)
    {
        if (word.Length != normal.Length) return false;
        for (int i = 0; i < word.Length; i++)
            if (Fold(word[i]) != normal[i]) return false;
        return true;
    }

    /// <summary>The next word at or after <paramref name="pos"/>, skipping separators and double-quoted values.</summary>
    internal static bool NextWord(ReadOnlySpan<char> text, ref int pos, out int start, out int length)
    {
        int i = pos;
        while (i < text.Length)
        {
            char c = text[i];
            if (IsQuote(c))
            {
                int close = ClosingQuote(text, i + 1);
                i = close >= 0 ? close + 1 : i + 1;
                continue;
            }
            if (IsWordChar(c)) break;
            i++;
        }
        if (i >= text.Length)
        {
            pos = text.Length;
            start = text.Length;
            length = 0;
            return false;
        }
        int j = i;
        while (j < text.Length && IsWordChar(text[j])) j++;
        start = i;
        length = j - i;
        pos = j;
        return true;
    }

    private static int ClosingQuote(ReadOnlySpan<char> text, int from)
    {
        for (int k = from; k < text.Length; k++)
            if (IsQuote(text[k])) return k;
        return -1;
    }

    private static bool IsQuote(char c) => c is '"' or '\u201C' or '\u201D';

    internal static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || IsApostrophe(c);

    private static bool IsApostrophe(char c) => c is '\'' or '\u2019' or '\u2018' or '\u02BC';

    /// <summary>Lower case, and every apostrophe as the ASCII one.</summary>
    internal static char Fold(char c) => IsApostrophe(c) ? '\'' : char.ToLowerInvariant(c);
}

/// <summary>How a host turns what the recognizer found into the event it pushes.</summary>
public static class TurnEvents
{
    /// <summary>
    /// The event for one turn. <paramref name="command"/> is the canonical command the host read from the turn (from
    /// <see cref="Recognition.Rest"/> for a correction), or null when it read none. A negation or a cancel drops the
    /// pending command; a correction without a command is a cancel; an escalation makes the command need an approval,
    /// or, without a command, holds the pending one. False when the turn is neither a cue nor a command (nothing to push).
    /// </summary>
    public static bool TryFromTurn(in Recognition r, int? command, int scope, out TurnEvent e)
    {
        var flags = r.Has(TurnIntents.Escalation) ? TurnFlags.NeedsApproval : TurnFlags.None;
        switch (r.Primary)
        {
            case TurnIntents.Negation:
                e = TurnEvent.Of(TurnKind.Negation);
                return true;
            case TurnIntents.Correction:
                e = command is int c ? TurnEvent.Correct(c, scope, flags) : TurnEvent.Of(TurnKind.Cancel);
                return true;
            case TurnIntents.Cancel:
                e = TurnEvent.Of(TurnKind.Cancel);
                return true;
            case TurnIntents.Escalation:
                e = command is int d ? TurnEvent.Cmd(d, scope, flags) : TurnEvent.Of(TurnKind.Escalate);
                return true;
            default:
                if (command is int n)
                {
                    e = TurnEvent.Cmd(n, scope);
                    return true;
                }
                e = default;
                return false;
        }
    }
}
