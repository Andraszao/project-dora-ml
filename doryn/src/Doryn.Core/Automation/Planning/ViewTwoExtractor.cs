using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Json;

namespace Doryn.Automation.Planning;

/// <summary>Thrown for a request a request view refuses to read (view 2: over 200 UTF-8 bytes). Nothing is cut short or repaired.</summary>
public sealed class RequestRefusedException(string message) : ArgumentException(message);

/// <summary>
/// Request view 2's extractor, as PATHWAY §12 pre-registers it (2026-12-21, "Tier 2, the data and request view 2"), ported
/// from the post-horizon brick W1E's extractor: a function of the request's
/// characters alone (no model, culture, clock or state between calls).
/// <para>PATHWAY: "The scan, left to right: (1) JSON; (2) a quoted string, exact, edge whitespace kept; (3) an
/// arithmetic run (R6), one string register that math.eval's expr reads whole; (4) a number standing alone outside an
/// arithmetic run, as in view 1; (5) a dotted path; (6) a separator name (R5) right after "on", "at", "with" or
/// "using", one string register holding its symbol (a quoted symbol stays rule 2's). Then a pass over the registers:
/// (7) a prose list (R7), two or more adjacent number registers, or two or more adjacent string registers, with
/// exactly ", ", " and " or ", and " between each pair, becomes one list register. Registers are numbered after the
/// merge, and the cap of 16 applies after it."</para>
/// <para>Rules 1, 2, 4 and 5 are view 1's (<see cref="RegisterExtractor"/>, whose code they call); an unclosed quote
/// still ends the scan. A request over <see cref="MaxRequestBytes"/> UTF-8 bytes is refused whole. Changing a rule is a
/// new version, never an edit of this one. SPEC §6.1a states the choices W1E made where PATHWAY is silent.</para>
/// </summary>
public static class ViewTwoExtractor
{
    public const int Version = 2;

    /// <summary>PATHWAY: "the cap of 16 applies after it", after the list merge.</summary>
    public const int MaxRegisters = 16;

    /// <summary>
    /// The data generator's bound (<c>DataGenerator.MaxRequestBytes</c>): no model of this view trained on a longer
    /// request, so one is refused, never cut. Exactly 200 bytes is read.
    /// </summary>
    public const int MaxRequestBytes = 200;

    /// <summary>The closed lexicon's separator names and symbols (data/lexicon.json), fixed here so the view is a function
    /// of the characters alone. Gate 6 checks they are the lexicon's.</summary>
    public static readonly IReadOnlyList<(string Name, string Symbol)> Separators =
    [
        ("commas", ","), ("semicolons", ";"), ("dashes", "-"), ("slashes", "/"),
        ("pipes", "|"), ("colons", ":"), ("underscores", "_"), ("spaces", " "),
    ];

    /// <summary>PATHWAY: a separator name "right after "on", "at", "with" or "using"".</summary>
    public static readonly IReadOnlyList<string> SeparatorLeads = ["on", "at", "with", "using"];

    /// <summary>PATHWAY: "with exactly ", ", " and " or ", and " between each pair".</summary>
    public static readonly IReadOnlyList<string> ListGaps = [", ", " and ", ", and "];

    /// <summary>R6's binary operators: "(`+ - * / ^ %`)".</summary>
    private const string RunOperators = "+-*/^%";

    /// <summary>Why view 2 refuses <paramref name="request"/>, or null when it reads it: over 200 UTF-8 bytes is refused.</summary>
    public static string? Refusal(string request)
    {
        ArgumentNullException.ThrowIfNull(request);
        int bytes = Encoding.UTF8.GetByteCount(request);
        return bytes > MaxRequestBytes
            ? string.Create(CultureInfo.InvariantCulture,
                $"the request has {bytes} UTF-8 bytes; request view 2 reads at most {MaxRequestBytes}, the most any training request has, and refuses a longer one whole")
            : null;
    }

    /// <summary>The registers, numbered after the list pass. Throws <see cref="RequestRefusedException"/> for a request
    /// <see cref="Refusal"/> refuses.</summary>
    public static IReadOnlyList<Register> Extract(string request)
    {
        if (Refusal(request) is { } reason) throw new RequestRefusedException(reason);
        return Numbered(Merge(request, Scan(request)));
    }

    // ---- the scan: rules 1 to 6 ------------------------------------------------------------------------------------

    /// <summary>
    /// Rules 1 to 6, left to right: the first rule that matches at a position takes the span and the scan resumes after
    /// it; where none matches, the scan moves one character on. The whole request is scanned: the cap applies after the
    /// list pass.
    /// </summary>
    internal static List<RegisterSpan> Scan(string s)
    {
        var spans = new List<RegisterSpan>();
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            int end;
            // (1) JSON: view 1's rule 1.
            if (c is '{' or '[' && (end = RegisterExtractor.BalancedEnd(s, i)) > 0 && RegisterExtractor.ParseJson(s[i..end]) is { } json)
            {
                spans.Add(new RegisterSpan(RegisterKind.ViewOne, json is JsonObject ? RegisterType.Object : RegisterType.Array, i, end - i, s[i..end], json));
                i = end;
                continue;
            }
            // (2) A quoted string, exact, to the next ": view 1's rule 2. An unclosed quote ends the scan.
            if (c == '"')
            {
                int close = s.IndexOf('"', i + 1);
                if (close < 0) break;
                spans.Add(new RegisterSpan(RegisterKind.ViewOne, RegisterType.String, i, close + 1 - i, s[i..(close + 1)], JsonValue.Create(s[(i + 1)..close])));
                i = close + 1;
                continue;
            }
            // (3) R6: an arithmetic run, one string register that math.eval's expr reads whole.
            if (RunAt(s, i) is { } run)
            {
                string text = s[run.Start..run.End];
                spans.Add(new RegisterSpan(RegisterKind.Run, RegisterType.String, run.Start, run.End - run.Start, text, JsonValue.Create(text)));
                i = run.End;
                continue;
            }
            // (4) A number standing alone outside an arithmetic run: view 1's rule 3.
            if ((end = RegisterExtractor.NumberEnd(s, i)) > 0 && RegisterExtractor.Canonical(s[i..end]) is { } number)
            {
                spans.Add(new RegisterSpan(RegisterKind.ViewOne, RegisterType.Number, i, end - i, s[i..end], number));
                i = end;
                continue;
            }
            // (5) A dotted path: view 1's rule 4.
            if ((end = RegisterExtractor.PathEnd(s, i)) > 0)
            {
                spans.Add(new RegisterSpan(RegisterKind.ViewOne, RegisterType.Path, i, end - i, s[i..end], JsonValue.Create(s[i..end])));
                i = end;
                continue;
            }
            // (6) R5: a separator name right after a lead, one string register holding its symbol. Rule 2 runs first, so a
            // quoted symbol never reaches here.
            if (SeparatorAt(s, i) is { } separator)
            {
                int length = separator.Name.Length;
                spans.Add(new RegisterSpan(RegisterKind.Separator, RegisterType.String, i, length, s[i..(i + length)], JsonValue.Create(separator.Symbol)));
                i += length;
                continue;
            }
            i++;
        }
        return spans;
    }

    /// <summary>
    /// R6's span at <paramref name="i"/>, or null. PATHWAY: "A run is numbers and brackets joined by at least one binary
    /// operator (`+ - * / ^ %`) with one space on each side. A minus is a sign only directly before a digit, at the
    /// run's start, after "(" or after a spaced operator."
    /// <para>Choices (W1E): an operand is <c>(* -? digits (.digits)? )*</c>; the run is the longest such chain; it needs
    /// view 1's number boundaries (start, a space or a comma before it; end, a space or one of <c>, . ; : ? !</c> after
    /// it, never a dot before a digit); unmatched edge brackets are left out as text, and if the rest doesn't balance
    /// there is no run here.</para>
    /// </summary>
    internal static (int Start, int End)? RunAt(string s, int i)
    {
        if (i > 0 && s[i - 1] is not (' ' or ',')) return null;
        int j = i;
        if (!Operand(s, ref j)) return null;
        int operators = 0;
        while (j + 3 < s.Length && s[j] == ' ' && RunOperators.Contains(s[j + 1]) && s[j + 2] == ' ')
        {
            int k = j + 3;
            if (!Operand(s, ref k)) break;
            j = k;
            operators++;
        }
        if (operators == 0) return null;
        if (j < s.Length && !(s[j] == ' ' || RegisterExtractor.After.Contains(s[j]))) return null;
        if (j + 1 < s.Length && s[j] == '.' && char.IsAsciiDigit(s[j + 1])) return null;
        int start = i, end = j;
        // Unmatched edge brackets stay text: a ")" at the end while there are more ")" than "(", then a "(" at the start
        // while there are more "(" than ")".
        while (end > start && s[end - 1] == ')' && Count(s, start, end, ')') > Count(s, start, end, '(')) end--;
        while (start < end && s[start] == '(' && Count(s, start, end, '(') > Count(s, start, end, ')')) start++;
        return Balanced(s, start, end) ? (start, end) : null;
    }

    /// <summary>One operand: opening brackets, a minus directly before a digit, digits with an optional fraction, closing brackets.</summary>
    private static bool Operand(string s, ref int j)
    {
        int k = j;
        while (k < s.Length && s[k] == '(') k++;
        if (k + 1 < s.Length && s[k] == '-' && char.IsAsciiDigit(s[k + 1])) k++;
        int digits = k;
        while (k < s.Length && char.IsAsciiDigit(s[k])) k++;
        if (k == digits) return false;
        if (k + 1 < s.Length && s[k] == '.' && char.IsAsciiDigit(s[k + 1]))
        {
            k += 2;
            while (k < s.Length && char.IsAsciiDigit(s[k])) k++;
        }
        while (k < s.Length && s[k] == ')') k++;
        j = k;
        return true;
    }

    private static int Count(string s, int from, int to, char c)
    {
        int n = 0;
        for (int k = from; k < to; k++) if (s[k] == c) n++;
        return n;
    }

    private static bool Balanced(string s, int from, int to)
    {
        int depth = 0;
        for (int k = from; k < to; k++)
        {
            if (s[k] == '(') depth++;
            else if (s[k] == ')' && --depth < 0) return false;
        }
        return depth == 0;
    }

    /// <summary>
    /// R5 at <paramref name="i"/>: a separator name of <see cref="Separators"/>, as a whole word, right after one of
    /// <see cref="SeparatorLeads"/> (the lead a whole word, then exactly one space). Choices (W1E): letters match
    /// ignoring ASCII case, and the name must end its word (a space or one of <c>, . ; : ? !</c> after it, or the end).
    /// </summary>
    internal static (string Name, string Symbol)? SeparatorAt(string s, int i)
    {
        if (i < 2 || s[i - 1] != ' ') return null;
        bool led = false;
        foreach (string lead in SeparatorLeads)
        {
            int a = i - 1 - lead.Length;
            if (a < 0 || string.Compare(s, a, lead, 0, lead.Length, StringComparison.OrdinalIgnoreCase) != 0) continue;
            if (a > 0 && (char.IsAsciiLetterOrDigit(s[a - 1]) || s[a - 1] == '_')) continue;
            led = true;
            break;
        }
        if (!led) return null;
        foreach (var (name, symbol) in Separators)
        {
            if (i + name.Length > s.Length || string.Compare(s, i, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) != 0) continue;
            int e = i + name.Length;
            if (e < s.Length && !(s[e] == ' ' || RegisterExtractor.After.Contains(s[e]))) continue;
            return (name, symbol);
        }
        return null;
    }

    // ---- the list pass, numbering and the cap ----------------------------------------------------------------------

    /// <summary>
    /// R7: two or more adjacent number registers, or two or more adjacent string registers, with exactly one of
    /// <see cref="ListGaps"/> between each pair, become one list register. "A list register keeps its members' order and
    /// every repeat ... it is never deduplicated or sorted, and its members are not also scalar registers." Choice (W1E):
    /// string registers are those of the string type, whichever rule found them (a quoted string, a run or a separator);
    /// a dotted path has its own type and never joins a list, and neither does JSON.
    /// </summary>
    internal static List<RegisterSpan> Merge(string s, List<RegisterSpan> spans)
    {
        var merged = new List<RegisterSpan>();
        var chain = new List<RegisterSpan>();
        foreach (var span in spans)
        {
            if (chain.Count > 0 && !Joins(s, chain[^1], span))
            {
                merged.Add(ListOf(s, chain));
                chain.Clear();
            }
            chain.Add(span);
        }
        if (chain.Count > 0) merged.Add(ListOf(s, chain));
        return merged;
    }

    private static bool Joins(string s, RegisterSpan previous, RegisterSpan next) =>
        Listable(previous) && previous.Type == next.Type && ListGaps.Contains(s[previous.End..next.Start]);

    private static bool Listable(RegisterSpan span) => span.Type is RegisterType.Number or RegisterType.String;

    /// <summary>A chain's span: the span itself when it is alone, else one list over the chain's members, in order.</summary>
    private static RegisterSpan ListOf(string s, List<RegisterSpan> chain)
    {
        if (chain.Count == 1) return chain[0];
        int start = chain[0].Start, end = chain[^1].End;
        return new RegisterSpan(RegisterKind.List, RegisterType.Array, start, end - start, s[start..end],
                                new JsonArray([.. chain.Select(m => JsonValues.Clone(m.Value))])) { Members = [.. chain] };
    }

    /// <summary>"Registers are numbered after the merge, and the cap of 16 applies after it": the first 16 spans become
    /// registers 0 to 15, and every later span stays text.</summary>
    private static List<Register> Numbered(List<RegisterSpan> merged) =>
        [.. merged.Take(MaxRegisters).Select((span, index) => new Register(index, span.Type, span.Start, span.Length, span.Text, span.Value)
        {
            Kind = span.Kind, Members = span.Members,
        })];
}
