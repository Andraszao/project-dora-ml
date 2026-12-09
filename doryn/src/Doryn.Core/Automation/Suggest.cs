namespace Doryn.Automation;

/// <summary>
/// "Did you mean …?" by Levenshtein distance (B-9): unknown CLI options and commands, unknown action names, unknown
/// workflow ids. A suggestion is only text in an error message; nothing is ever run under the suggested name.
/// </summary>
public static class Suggest
{
    /// <summary>Edits (insert, delete, substitute; one each) that turn <paramref name="a"/> into <paramref name="b"/>.</summary>
    public static int Distance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) previous[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int substitute = previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1);
                current[j] = Math.Min(substitute, Math.Min(previous[j] + 1, current[j - 1] + 1));
            }
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }

    /// <summary>
    /// The closest candidate within max(2, length / 3) edits, ties broken by ordinal order (so the answer never depends
    /// on enumeration order); null when nothing is that close, or when <paramref name="input"/> is itself a candidate.
    /// </summary>
    public static string? Closest(string input, IEnumerable<string> candidates)
    {
        int limit = Math.Max(2, input.Length / 3);
        string? best = null;
        int bestDistance = int.MaxValue;
        foreach (var c in candidates.Distinct().Order(StringComparer.Ordinal))
        {
            if (c == input) return null;
            int d = Distance(input, c);
            if (d < bestDistance) (best, bestDistance) = (c, d);
        }
        return bestDistance <= limit ? best : null;
    }

    /// <summary>" (did you mean X?)" or "".</summary>
    public static string DidYouMean(string input, IEnumerable<string> candidates, string prefix = "") =>
        Closest(input, candidates) is { } c ? $" (did you mean {prefix}{c}?)" : "";
}
