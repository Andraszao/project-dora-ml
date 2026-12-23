using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;

namespace Doryn.PostHorizon.W1E_View2AndEval;

/// <summary>Which rule of request view 2 found a span (PATHWAY §12, 2026-12-21, "Tier 2, the data and request view 2").</summary>
public enum V2Kind
{
    /// <summary>Rule 1: JSON, as in view 1.</summary>
    Json,
    /// <summary>Rule 2: a quoted string, as in view 1.</summary>
    Quoted,
    /// <summary>Rule 3, R6: an arithmetic run, one string register.</summary>
    Run,
    /// <summary>Rule 4: a number standing alone outside an arithmetic run, as in view 1.</summary>
    Number,
    /// <summary>Rule 5: a dotted path, as in view 1.</summary>
    Path,
    /// <summary>Rule 6, R5: a separator name right after on, at, with or using, one string register holding its symbol.</summary>
    Separator,
    /// <summary>Rule 7, R7: a prose list of adjacent number registers or adjacent string registers.</summary>
    List,
}

/// <summary>One span the scan found, before the list pass: its rule, where it stands, its exact text and its value.</summary>
public sealed record V2Span(V2Kind Kind, int Start, int Length, string Text, JsonNode Value)
{
    /// <summary>A list's members, in order with every repeat; empty for any other span.</summary>
    public IReadOnlyList<V2Span> Members { get; init; } = [];

    public int End => Start + Length;

    public RegisterType Type => View2Extractor.TypeOf(Kind, Value);
}

/// <summary>
/// One register of request view 2: <see cref="Index"/> after the list pass, read by a plan as <c>{{ inputs.argN }}</c>
/// and, for a JSON register only, as <c>{{ inputs.argN_text }}</c>. A list register's <see cref="Members"/> are the
/// spans it merged, in order with every repeat; they are not registers themselves.
/// </summary>
public sealed record V2Register(int Index, V2Kind Kind, int Start, int Length, string Text, JsonNode Value, IReadOnlyList<V2Span> Members)
{
    public int End => Start + Length;

    public string Input => Register.InputName(Index);

    public string TextInput => Input + Register.TextSuffix;

    /// <summary>Rule 1's object or array: it also has a text input. A list register is not JSON and has none.</summary>
    public bool IsJson => Kind == V2Kind.Json;

    public bool IsList => Kind == V2Kind.List;

    public RegisterType Type => View2Extractor.TypeOf(Kind, Value);

    /// <summary>A fixed text of the register, for comparing two extractions: rule, span, exact text and compact value.</summary>
    public string Describe() => string.Create(CultureInfo.InvariantCulture,
        $"${Index} {Kind} {Start}+{Length} {JsonValues.ToCompact(JsonValue.Create(Text))} = {JsonValues.ToCompact(Value)}");
}

/// <summary>A request in view 2: the request, its registers in order, and the text a model reads.</summary>
public sealed record View2(string Request, IReadOnlyList<V2Register> Registers, string Text)
{
    /// <summary>The request again, from the text and the registers: byte for byte, or an error.</summary>
    public string Restore() => View2Extractor.Restore(Text, Registers);

    /// <summary>A fixed text of the whole view, for comparing two extractions.</summary>
    public string Describe() => Text + "\n" + string.Join("\n", Registers.Select(r => r.Describe()));
}

/// <summary>Thrown for a request view 2 refuses to read. Nothing is cut short or repaired.</summary>
public sealed class View2RefusedException(string message) : Exception(message);

/// <summary>
/// EXPERIMENTAL (ph/README.md: outside PATHWAY.md's matrix, never examined or shipped). Request view 2 as PATHWAY §12
/// pre-registers it (2026-12-21, "Tier 2, the data and request view 2"), standalone: the engine's view 1
/// (<see cref="RegisterExtractor"/>) is not changed, and no model reads this view. A function of the request's
/// characters alone: no model, culture, clock or state between calls.
/// <para>PATHWAY: "The scan, left to right: (1) JSON; (2) a quoted string, exact, edge whitespace kept; (3) an
/// arithmetic run (R6), one string register that math.eval's expr reads whole; (4) a number standing alone outside an
/// arithmetic run, as in view 1; (5) a dotted path; (6) a separator name (R5) right after "on", "at", "with" or
/// "using", one string register holding its symbol (a quoted symbol stays rule 2's). Then a pass over the registers:
/// (7) a prose list (R7), two or more adjacent number registers, or two or more adjacent string registers, with
/// exactly ", ", " and " or ", and " between each pair, becomes one list register. Registers are numbered after the
/// merge, and the cap of 16 applies after it."</para>
/// <para>Rules 1, 2, 4 and 5 are view 1's (SPEC §6.1a), ported here because the engine keeps them private; an unclosed
/// quote still ends the scan. Choices where the text is silent are in PR_NOTES.md, each with a test.</para>
/// </summary>
public static class View2Extractor
{
    public const int Version = 2;

    /// <summary>PATHWAY: "the cap of 16 applies after [the merge]", as view 1's <see cref="RegisterExtractor.MaxRegisters"/>.</summary>
    public const int MaxRegisters = 16;

    /// <summary>
    /// The data generator's bound (<c>DataGenerator.MaxRequestBytes</c>). A longer request is refused here, never cut:
    /// no model was trained on one. W1A builds the shared guard; this one is private to this brick (PR_NOTES.md).
    /// </summary>
    public const int MaxRequestBytes = 200;

    /// <summary>The closed lexicon's separator names and symbols (data/lexicon.json, Pass 2's sources), fixed here so the
    /// view is a function of the characters alone. A test checks they equal the lexicon's.</summary>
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

    // View 1's: what counts as an operator or bracket beside a number, and what may follow a number or path.
    private const string Operators = "+-*/^%()";
    private const string After = ",.;:?!";

    /// <summary>The request in view 2. Throws <see cref="View2RefusedException"/> for a request over
    /// <see cref="MaxRequestBytes"/> UTF-8 bytes; it is refused whole, never truncated.</summary>
    public static View2 Of(string request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Refusal(request) is { } reason) throw new View2RefusedException(reason);
        var registers = Numbered(Merge(request, Scan(request)));
        return new View2(request, registers, Encode(request, registers));
    }

    /// <summary>The engine's register type of a span: a run and a separator are strings, a list is an array.</summary>
    public static RegisterType TypeOf(V2Kind kind, JsonNode value) => kind switch
    {
        V2Kind.Json => value is JsonObject ? RegisterType.Object : RegisterType.Array,
        V2Kind.Number => RegisterType.Number,
        V2Kind.Path => RegisterType.Path,
        V2Kind.List => RegisterType.Array,
        _ => RegisterType.String,
    };

    /// <summary>The view, or null with the reason it is refused.</summary>
    public static (View2? View, string? Refusal) TryOf(string request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Refusal(request) is { } reason) return (null, reason);
        return (Of(request), null);
    }

    /// <summary>Why the request is refused, or null. Private to this brick: the shared guard is W1A's.</summary>
    private static string? Refusal(string request)
    {
        int bytes = Encoding.UTF8.GetByteCount(request);
        return bytes > MaxRequestBytes
            ? string.Create(CultureInfo.InvariantCulture, $"the request has {bytes} UTF-8 bytes, over the {MaxRequestBytes} any training request has; it is asked about, not read")
            : null;
    }

    // ---- the scan: rules 1 to 6 ------------------------------------------------------------------------------------

    /// <summary>
    /// Rules 1 to 6, left to right: "the first rule that matches at a position takes the span and the scan resumes after
    /// it; where none matches, the scan moves one character on" (view 1). The whole request is scanned: the cap is
    /// applied after the list pass.
    /// </summary>
    internal static List<V2Span> Scan(string s)
    {
        var spans = new List<V2Span>();
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            int end;
            // (1) "JSON": a balanced {…} or […] that JsonValues.Parse accepts as an object or array (view 1's rule 1).
            if (c is '{' or '[' && (end = BalancedEnd(s, i)) > 0 && ParseJson(s[i..end]) is { } json)
            {
                spans.Add(new V2Span(V2Kind.Json, i, end - i, s[i..end], json));
                i = end;
                continue;
            }
            // (2) "a quoted string, exact, edge whitespace kept": to the next ", the value exact. As in view 1, an
            // unclosed quote ends the extraction: the rest of the request stays text.
            if (c == '"')
            {
                int close = s.IndexOf('"', i + 1);
                if (close < 0) break;
                spans.Add(new V2Span(V2Kind.Quoted, i, close + 1 - i, s[i..(close + 1)], JsonValue.Create(s[(i + 1)..close])));
                i = close + 1;
                continue;
            }
            // (3) "an arithmetic run (R6), one string register that math.eval's expr reads whole".
            if (RunAt(s, i) is { } run)
            {
                spans.Add(new V2Span(V2Kind.Run, run.Start, run.End - run.Start, s[run.Start..run.End], JsonValue.Create(s[run.Start..run.End])));
                i = run.End;
                continue;
            }
            // (4) "a number standing alone outside an arithmetic run, as in view 1".
            if ((end = NumberEnd(s, i)) > 0 && Canonical(s[i..end]) is { } number)
            {
                spans.Add(new V2Span(V2Kind.Number, i, end - i, s[i..end], number));
                i = end;
                continue;
            }
            // (5) "a dotted path" (view 1's rule 4).
            if ((end = PathEnd(s, i)) > 0)
            {
                spans.Add(new V2Span(V2Kind.Path, i, end - i, s[i..end], JsonValue.Create(s[i..end])));
                i = end;
                continue;
            }
            // (6) "a separator name (R5) right after "on", "at", "with" or "using", one string register holding its
            // symbol (a quoted symbol stays rule 2's)": rule 2 runs first, so a quoted symbol never reaches here.
            if (SeparatorAt(s, i) is { } separator)
            {
                spans.Add(new V2Span(V2Kind.Separator, i, separator.Name.Length, s[i..(i + separator.Name.Length)], JsonValue.Create(separator.Symbol)));
                i += separator.Name.Length;
                continue;
            }
            i++;
        }
        return spans;
    }

    /// <summary>
    /// R6's span at <paramref name="i"/>, or null. PATHWAY: "A run is numbers and brackets joined by at least one binary
    /// operator (`+ - * / ^ %`) with one space on each side. A minus is a sign only directly before a digit, at the
    /// run's start, after "(" or after a spaced operator. So "-3 + 4", "3 - 5" and "3 * -2" are runs; "2026-12-20" and
    /// "3-5" are not, and they stay text, as in view 1."
    /// <para>Choices (PR_NOTES.md): an operand is <c>(* -? digits (.digits)? )*</c>; the run is the longest such chain;
    /// it needs view 1's number boundaries (start, a space or a comma before it; end, a space or one of
    /// <c>, . ; : ? !</c> after it); its brackets must balance once unmatched edge brackets are left out as text,
    /// or there is no run here.</para>
    /// </summary>
    internal static (int Start, int End)? RunAt(string s, int i)
    {
        if (i > 0 && s[i - 1] is not (' ' or ',')) return null;
        int j = i;
        if (!Operand(s, ref j)) return null;
        int operators = 0;
        // "joined by ... binary operator[s] ... with one space on each side": exactly " op ", then another operand.
        while (j + 3 < s.Length && s[j] == ' ' && RunOperators.Contains(s[j + 1]) && s[j + 2] == ' ')
        {
            int k = j + 3;
            if (!Operand(s, ref k)) break;
            j = k;
            operators++;
        }
        if (operators == 0) return null;
        if (j < s.Length && !(s[j] == ' ' || After.Contains(s[j]))) return null;
        if (j + 1 < s.Length && s[j] == '.' && char.IsAsciiDigit(s[j + 1])) return null;
        int start = i, end = j;
        // Unmatched edge brackets stay text: a ")" at the end while there are more ")" than "(", then a "(" at the start
        // while there are more "(" than ")".
        while (end > start && s[end - 1] == ')' && Count(s, start, end, ')') > Count(s, start, end, '(')) end--;
        while (start < end && s[start] == '(' && Count(s, start, end, '(') > Count(s, start, end, ')')) start++;
        return Balanced(s, start, end) ? (start, end) : null;
    }

    /// <summary>One operand: brackets, then "a minus ... directly before a digit" (here always at the run's start,
    /// after "(" or after a spaced operator), digits with an optional fraction, then closing brackets.</summary>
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
    /// R5 at <paramref name="i"/>: a separator name of the closed lexicon, as a whole word, "right after" one of
    /// <see cref="SeparatorLeads"/> (the lead a whole word, then exactly one space). Choices (PR_NOTES.md): letters
    /// match ignoring ASCII case; the name must end the word (end, a space or one of <c>, . ; : ? !</c> after it).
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
            if (e < s.Length && !(s[e] == ' ' || After.Contains(s[e]))) continue;
            return (name, symbol);
        }
        return null;
    }

    // ---- view 1's rules 1, 3 and 4, ported unchanged ---------------------------------------------------------------

    /// <summary>View 1's rule 1 span: the end of the balanced brackets from <paramref name="i"/>, outside JSON strings; −1 if they never close.</summary>
    private static int BalancedEnd(string s, int i)
    {
        int depth = 0;
        bool inString = false;
        for (int j = i; j < s.Length; j++)
        {
            char c = s[j];
            if (inString)
            {
                if (c == '\\') j++;
                else if (c == '"') inString = false;
            }
            else if (c == '"') inString = true;
            else if (c is '{' or '[') depth++;
            else if (c is '}' or ']' && --depth == 0) return j + 1;
        }
        return -1;
    }

    private static JsonNode? ParseJson(string span)
    {
        JsonNode? node;
        try { node = JsonValues.Parse(span); }
        catch (JsonException) { return null; }
        return node is JsonObject or JsonArray ? node : null;
    }

    /// <summary>View 1's rule 3 span: <c>-?[0-9]+(\.[0-9]+)?</c> with start, a space or a comma before it, and end, a
    /// space or one of <c>, . ; : ? !</c> after it, beside no operator that leads to a digit; −1 otherwise.</summary>
    private static int NumberEnd(string s, int i)
    {
        if (i > 0 && s[i - 1] is not (' ' or ',')) return -1;
        int j = i;
        if (j < s.Length && s[j] == '-') j++;
        int digits = j;
        while (j < s.Length && char.IsAsciiDigit(s[j])) j++;
        if (j == digits) return -1;
        if (j + 1 < s.Length && s[j] == '.' && char.IsAsciiDigit(s[j + 1]))
        {
            j += 2;
            while (j < s.Length && char.IsAsciiDigit(s[j])) j++;
        }
        if (j < s.Length && !(s[j] == ' ' || After.Contains(s[j]))) return -1;
        if (j + 1 < s.Length && s[j] == '.' && char.IsAsciiDigit(s[j + 1])) return -1;
        if (Arithmetic(s, i - 1, -1) || Arithmetic(s, j, 1)) return -1;
        return j;
    }

    private static bool Arithmetic(string s, int i, int step)
    {
        while (i >= 0 && i < s.Length && s[i] == ' ') i += step;
        if (i < 0 || i >= s.Length || !Operators.Contains(s[i])) return false;
        int k = i + step;
        while (k >= 0 && k < s.Length && s[k] == ' ') k += step;
        return k >= 0 && k < s.Length && (char.IsAsciiDigit(s[k]) || Operators.Contains(s[k]));
    }

    private static JsonNode? Canonical(string text)
    {
        string digits = text.StartsWith('-') ? text[1..] : text;
        if (text == "-0" || (digits.Length > 1 && digits[0] == '0' && digits[1] != '.')) return null;
        if (text.Contains('.') && text.EndsWith('0')) return null;
        if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal d))
            return null;
        var node = JsonValues.Number(d);
        return JsonValues.ToCompact(node) == text ? node : null;
    }

    private static int PathEnd(string s, int i)
    {
        if (i > 0 && s[i - 1] != ' ') return -1;
        int w = s.IndexOf(' ', i);
        if (w < 0) w = s.Length;
        int e = w;
        while (e > i && After.Contains(s[e - 1])) e--;
        int segments = 0;
        int j = i;
        while (true)
        {
            if (j >= e || !(char.IsAsciiLetter(s[j]) || s[j] == '_')) return -1;
            j++;
            while (j < e && (char.IsAsciiLetterOrDigit(s[j]) || s[j] == '_')) j++;
            segments++;
            if (j == e) break;
            if (s[j] != '.') return -1;
            j++;
        }
        return segments >= 2 ? e : -1;
    }

    // ---- the list pass, numbering and the cap ----------------------------------------------------------------------

    /// <summary>
    /// R7: "two or more adjacent number registers, or two or more adjacent string registers, with exactly ", ", " and "
    /// or ", and " between each pair, becomes one list register." And: "A list register keeps its members' order and
    /// every repeat ... it is never deduplicated or sorted, and its members are not also scalar registers."
    /// <para>Choices (PR_NOTES.md): "string registers" are the registers of the engine's string type, whichever rule found
    /// them (a quoted string, a run or a separator); a dotted path has its own type and never joins a list.</para>
    /// </summary>
    internal static List<V2Span> Merge(string s, List<V2Span> spans)
    {
        var merged = new List<V2Span>();
        var chain = new List<V2Span>();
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

    /// <summary>Whether <paramref name="next"/> continues a list after <paramref name="previous"/>: both numbers or both
    /// strings, and exactly one of <see cref="ListGaps"/> between them.</summary>
    private static bool Joins(string s, V2Span previous, V2Span next) =>
        Listable(previous) && Listable(next) && previous.Type == next.Type && IsListGap(s[previous.End..next.Start]);

    private static bool Listable(V2Span span) => span.Type is RegisterType.Number or RegisterType.String;

    private static bool IsListGap(string gap) => ListGaps.Contains(gap);

    /// <summary>One span for a chain: the span itself when it is alone, else a list over the chain's members.</summary>
    private static V2Span ListOf(string s, List<V2Span> chain)
    {
        if (chain.Count == 1) return chain[0];
        var value = new JsonArray([.. chain.Select(m => JsonValues.Clone(m.Value))]);
        int start = chain[0].Start, end = chain[^1].End;
        return new V2Span(V2Kind.List, start, end - start, s[start..end], value) { Members = [.. chain] };
    }

    /// <summary>"Registers are numbered after the merge, and the cap of 16 applies after it": the first 16 spans become
    /// registers 0 to 15, and every later span stays text.</summary>
    private static List<V2Register> Numbered(List<V2Span> merged)
    {
        var registers = new List<V2Register>();
        foreach (var span in merged)
        {
            if (registers.Count == MaxRegisters) break;
            registers.Add(new V2Register(registers.Count, span.Kind, span.Start, span.Length, span.Text, span.Value, span.Members));
        }
        return registers;
    }

    // ---- the text a model reads, and back -------------------------------------------------------------------------

    /// <summary>As view 1: each register's span replaced by <c>$N</c> and every other <c>$</c> doubled.</summary>
    public static string Encode(string request, IReadOnlyList<V2Register> registers)
    {
        var sb = new StringBuilder(request.Length);
        int at = 0;
        foreach (var r in registers.OrderBy(r => r.Start))
        {
            AppendText(sb, request, at, r.Start);
            sb.Append('$').Append(r.Index.ToString(CultureInfo.InvariantCulture));
            at = r.End;
        }
        AppendText(sb, request, at, request.Length);
        return sb.ToString();
    }

    private static void AppendText(StringBuilder sb, string s, int from, int to)
    {
        for (int i = from; i < to; i++)
        {
            if (s[i] == '$') sb.Append('$');
            sb.Append(s[i]);
        }
    }

    /// <summary>
    /// The request from a view's text and registers: <c>$$</c> is <c>$</c>, and the k-th <c>$N</c> is the k-th register by
    /// position, whose index must be exactly N (so a register followed by a digit is never misread, and a renamed view
    /// restores too). Any other <c>$</c>, a missing register or one left over is an error: nothing is dropped silently.
    /// </summary>
    public static string Restore(string text, IReadOnlyList<V2Register> registers)
    {
        var ordered = registers.OrderBy(r => r.Start).ToList();
        var sb = new StringBuilder(text.Length);
        int next = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '$') { sb.Append(text[i]); continue; }
            if (i + 1 < text.Length && text[i + 1] == '$') { sb.Append('$'); i++; continue; }
            if (next >= ordered.Count) throw new InvalidDataException($"the text names a register at {i}, and every register is placed");
            string digits = ordered[next].Index.ToString(CultureInfo.InvariantCulture);
            if (string.CompareOrdinal(text, i + 1, digits, 0, digits.Length) != 0)
                throw new InvalidDataException($"the text at {i} doesn't name register {digits}, the next by position");
            sb.Append(ordered[next].Text);
            next++;
            i += digits.Length;
        }
        if (next != ordered.Count) throw new InvalidDataException($"{ordered.Count - next} register(s) are not in the text");
        return sb.ToString();
    }
}
