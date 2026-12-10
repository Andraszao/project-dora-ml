using System.Globalization;
using System.Text;

namespace Doryn.Training;

/// <summary>A normalised token and the span of the text it came from.</summary>
public readonly record struct TokenSpan(string Token, int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>One text to audit: an example's id and its text (a request, or one literal value).</summary>
public readonly record struct AuditItem(string Id, string Text);

/// <summary>A held-out text that shares a gram with a text on the other side of the comparison.</summary>
/// <param name="Held">The held-out item's id.</param>
/// <param name="Seen">The id of the item it overlaps.</param>
/// <param name="Gram">The first shared gram, in the held-out text's order: its tokens joined by single spaces.</param>
/// <param name="Shared">How many of the held-out text's distinct grams the other text also has.</param>
public sealed record Overlap(string Held, string Seen, string Gram, int Shared);

/// <summary>What <see cref="OverlapAudit.Compare"/> found for one pair of splits.</summary>
/// <param name="Held">The held-out split's name (validation or test).</param>
/// <param name="Seen">The other split's name.</param>
/// <param name="N">The gram length; <see cref="OverlapAudit.WholeText"/> compares whole texts.</param>
/// <param name="Overlaps">Every (held, seen) pair that shares a gram, ordered by held id, then seen id (ordinal).</param>
public sealed record OverlapReport(string Held, string Seen, int N, int HeldItems, int SeenItems, IReadOnlyList<Overlap> Overlaps)
{
    public bool Clean => Overlaps.Count == 0;

    /// <summary>The held-out ids that overlap anything, each once, in order.</summary>
    public IReadOnlyList<string> OverlappingHeld => Overlaps.Select(o => o.Held).Distinct().ToList();
}

/// <summary>The three comparisons of PATHWAY.md §3.5: validation and test against training, and test against validation.</summary>
public sealed record SplitAudit(OverlapReport ValidationVsTrain, OverlapReport TestVsTrain, OverlapReport TestVsValidation)
{
    public bool Clean => ValidationVsTrain.Clean && TestVsTrain.Clean && TestVsValidation.Clean;

    public IReadOnlyList<OverlapReport> Reports => [ValidationVsTrain, TestVsTrain, TestVsValidation];
}

/// <summary>
/// B-11's leakage audit (PATHWAY.md §3.5). Two texts overlap when they share a gram: a window of
/// <see cref="RequestN"/> consecutive normalised tokens, or the whole token sequence of a text shorter than that.
/// Exact: grams are compared as strings, never by hash alone. A query; it reads the texts and changes nothing.
/// </summary>
/// <remarks>
/// A short text is one gram, so it matches only a text with the same tokens; a short training request inside a longer
/// test request is not flagged. The value audit (whole texts, <see cref="WholeText"/>) covers what such a request
/// carries, since splits draw their values from disjoint pools.
/// </remarks>
public static class OverlapAudit
{
    /// <summary>The gram length for requests: 4 tokens.</summary>
    public const int RequestN = 4;

    /// <summary>A gram length no text reaches, so every text is one gram and only equal texts overlap (the value audit).</summary>
    public const int WholeText = int.MaxValue;

    /// <summary>
    /// The text's tokens: full-width forms folded to ASCII, invariant lower case, then maximal runs of letters, digits
    /// and combining marks (by <see cref="Rune"/>). Everything else separates tokens, so "Upper-case", "upper case" and
    /// "ＵＰＰＥＲ ＣＡＳＥ" are the same two tokens.
    /// </summary>
    /// <remarks>
    /// Not NFKC (PATHWAY.md §12): DORYN runs with invariant globalization, where <c>string.Normalize</c> leaves non-ASCII
    /// text as it is, and a host ICU's tables would differ between machines. So other compatibility forms (superscripts,
    /// ligatures) and decomposed accents are not unified; T2 keeps requests and values printable ASCII.
    /// </remarks>
    public static IReadOnlyList<string> Tokens(string text) => TokenSpans(text).Select(t => t.Token).ToList();

    /// <summary>The same tokens as <see cref="Tokens"/>, each with where it stands in <paramref name="text"/> (UTF-16 offsets).</summary>
    public static IReadOnlyList<TokenSpan> TokenSpans(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var tokens = new List<TokenSpan>();
        var current = new StringBuilder();
        int start = 0, at = 0;
        foreach (Rune raw in text.EnumerateRunes())
        {
            Rune r = Rune.ToLowerInvariant(Fold(raw));
            if (IsTokenRune(r))
            {
                if (current.Length == 0) start = at;
                current.Append(r.ToString());
            }
            else if (current.Length > 0) { tokens.Add(new TokenSpan(current.ToString(), start, at - start)); current.Clear(); }
            at += raw.Utf16SequenceLength;
        }
        if (current.Length > 0) tokens.Add(new TokenSpan(current.ToString(), start, at - start));
        return tokens;
    }

    /// <summary>
    /// The text's distinct grams in text order: every window of <paramref name="n"/> tokens, or the whole token sequence
    /// when the text has fewer than <paramref name="n"/> tokens.
    /// </summary>
    /// <exception cref="ArgumentException">The text has no letter or digit, so it can't be audited.</exception>
    public static IReadOnlyList<string> Grams(string text, int n)
    {
        if (n < 1) throw new ArgumentOutOfRangeException(nameof(n), "a gram has at least one token");
        var tokens = Tokens(text);
        if (tokens.Count == 0) throw new ArgumentException($"'{text}' has no letter or digit, so it can't be audited", nameof(text));
        if (tokens.Count < n) return [Key(tokens)];
        var grams = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i + n <= tokens.Count; i++)
        {
            string gram = Key(tokens.Skip(i).Take(n));
            if (seen.Add(gram)) grams.Add(gram);
        }
        return grams;
    }

    /// <summary>Every item of <paramref name="held"/> that shares a gram of length <paramref name="n"/> with an item of <paramref name="seen"/>.</summary>
    /// <exception cref="ArgumentException">An id is empty or repeated within a side, or a text can't be audited.</exception>
    public static OverlapReport Compare(string heldName, IReadOnlyList<AuditItem> held, string seenName, IReadOnlyList<AuditItem> seen, int n)
    {
        CheckIds(held, heldName);
        CheckIds(seen, seenName);
        var index = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int s = 0; s < seen.Count; s++)
            foreach (string gram in Grams(seen[s].Text, n))
            {
                if (!index.TryGetValue(gram, out var list)) index[gram] = list = [];
                list.Add(s);   // a text's grams are distinct, so s is listed once per gram
            }

        var overlaps = new List<Overlap>();
        foreach (var item in held)
        {
            var first = new Dictionary<int, string>();
            var shared = new Dictionary<int, int>();
            foreach (string gram in Grams(item.Text, n))
            {
                if (!index.TryGetValue(gram, out var list)) continue;
                foreach (int s in list)
                {
                    first.TryAdd(s, gram);
                    shared[s] = shared.GetValueOrDefault(s) + 1;
                }
            }
            foreach (var (s, gram) in first) overlaps.Add(new Overlap(item.Id, seen[s].Id, gram, shared[s]));
        }
        var ordered = overlaps.OrderBy(o => o.Held, StringComparer.Ordinal).ThenBy(o => o.Seen, StringComparer.Ordinal).ToList();
        return new OverlapReport(heldName, seenName, n, held.Count, seen.Count, ordered);
    }

    /// <summary>PATHWAY.md §3.5's three comparisons. Ids must be unique across all three splits.</summary>
    public static SplitAudit Splits(IReadOnlyList<AuditItem> train, IReadOnlyList<AuditItem> validation, IReadOnlyList<AuditItem> test, int n)
    {
        CheckIds([.. train, .. validation, .. test], "the splits");
        return new SplitAudit(
            Compare("validation", validation, "train", train, n),
            Compare("test", test, "train", train, n),
            Compare("test", test, "validation", validation, n));
    }

    private static string Key(IEnumerable<string> tokens) => string.Join(' ', tokens);

    /// <summary>Full-width ASCII forms (U+FF01–U+FF5E) as their ASCII characters, and the ideographic space as a space.</summary>
    private static Rune Fold(Rune r) => r.Value switch
    {
        >= 0xFF01 and <= 0xFF5E => new Rune(r.Value - 0xFEE0),
        0x3000 => new Rune(' '),
        _ => r,
    };

    private static bool IsTokenRune(Rune r) =>
        Rune.IsLetterOrDigit(r) || Rune.GetUnicodeCategory(r) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;

    private static void CheckIds(IReadOnlyList<AuditItem> items, string what)
    {
        ArgumentNullException.ThrowIfNull(items);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (string.IsNullOrEmpty(item.Id)) throw new ArgumentException($"{what}: an item has no id");
            ArgumentNullException.ThrowIfNull(item.Text);
            if (!ids.Add(item.Id)) throw new ArgumentException($"{what}: id '{item.Id}' is used more than once");
        }
    }
}
