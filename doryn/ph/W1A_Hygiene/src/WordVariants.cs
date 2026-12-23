namespace Doryn.PostHorizon.W1A_Hygiene;

/// <summary>
/// How close two words are, for Rule 3's unknown-word variants and the misroute labels. Both relations are fixed here,
/// not learned: an inflection adds one of the endings s, es, d, ed, ing (a final e may drop before ing, a final
/// consonant may double before ed or ing, a final y may become ies or ied), and a misspelling is one edit of optimal
/// string alignment (a letter added, dropped, changed, or two neighbours swapped) between words of four letters or more
/// that are not inflections of each other.
/// </summary>
public static class WordVariants
{
    private static readonly string[] Endings = ["s", "es", "d", "ed", "ing"];

    /// <summary>Whether <paramref name="word"/> is <paramref name="stem"/> with an inflectional ending (stem of three letters or more).</summary>
    public static bool IsInflection(string word, string stem)
    {
        if (stem.Length < 3 || word.Length <= stem.Length) return false;
        foreach (string e in Endings)
            if (word.Length == stem.Length + e.Length && word.StartsWith(stem, StringComparison.Ordinal) && word.EndsWith(e, StringComparison.Ordinal))
                return true;
        char last = stem[^1];
        if (last == 'e' && word == stem[..^1] + "ing") return true;
        if (last == 'y' && (word == stem[..^1] + "ies" || word == stem[..^1] + "ied")) return true;
        if (!IsVowel(last) && last is not ('w' or 'x' or 'y') && (word == stem + last + "ing" || word == stem + last + "ed")) return true;
        return false;
    }

    /// <summary>Whether either word is an inflection of the other.</summary>
    public static bool Related(string a, string b) => IsInflection(a, b) || IsInflection(b, a);

    /// <summary>One edit apart, both at least four letters, and not inflections of each other.</summary>
    public static bool IsMisspelling(string word, string target) =>
        word.Length >= 4 && target.Length >= 4 && Math.Abs(word.Length - target.Length) <= 1 && Distance(word, target) == 1
        && !Related(word, target);

    /// <summary>A misspelling or an inflection of <paramref name="target"/>, either way round.</summary>
    public static bool IsVariant(string word, string target) => word != target && (IsMisspelling(word, target) || Related(word, target));

    /// <summary>The optimal string alignment distance: insertions, deletions, substitutions and swaps of neighbours.</summary>
    public static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                int best = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) best = Math.Min(best, d[i - 2, j - 2] + 1);
                d[i, j] = best;
            }
        return d[a.Length, b.Length];
    }

    private static bool IsVowel(char c) => c is 'a' or 'e' or 'i' or 'o' or 'u';
}
