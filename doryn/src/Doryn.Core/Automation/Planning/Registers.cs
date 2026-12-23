using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Doryn.Automation.Json;

namespace Doryn.Automation.Planning;

/// <summary>A register's type (PATHWAY_NEXT §2.6). A dotted path's value is a string; its type says which rule found it.</summary>
public enum RegisterType : byte { String, Number, Object, Array, Path }

/// <summary>
/// Which rule found a register. View 1's four rules are <see cref="ViewOne"/>, told apart by type; request view 2 adds an
/// arithmetic run (R6) and a separator name (R5), both of the string type, and a list (R7), of the array type with its
/// members (SPEC §6.1a).
/// </summary>
public enum RegisterKind : byte { ViewOne, Run, Separator, List }

/// <summary>A span the view-2 scan found, before the list pass numbers it: a list's <see cref="Members"/> are the spans it merged, in order.</summary>
public sealed record RegisterSpan(RegisterKind Kind, RegisterType Type, int Start, int Length, string Text, JsonNode Value)
{
    public IReadOnlyList<RegisterSpan> Members { get; init; } = Register.NoMembers;

    public int End => Start + Length;
}

/// <summary>
/// One span of a request turned into a typed value (PATHWAY_NEXT §2.6): register <see cref="Index"/>, read by a plan as
/// <c>{{ inputs.argN }}</c>, and for a JSON register also as <c>{{ inputs.argN_text }}</c>, its exact text. View 2's
/// registers also carry the rule that found them (<see cref="Kind"/>) and, for a list, its members; view 1's are
/// <see cref="RegisterKind.ViewOne"/> with no members, so their equality and every use of them stay as they were.
/// </summary>
public sealed record Register(int Index, RegisterType Type, int Start, int Length, string Text, JsonNode Value)
{
    internal static readonly IReadOnlyList<RegisterSpan> NoMembers = [];

    /// <summary>The rule that found the register (view 1's registers: <see cref="RegisterKind.ViewOne"/>).</summary>
    public RegisterKind Kind { get; init; }

    /// <summary>A list register's members, in the request's order, every repeat kept; empty for any other register.</summary>
    public IReadOnlyList<RegisterSpan> Members { get; init; } = NoMembers;

    /// <summary>A view-2 list (R7): an array value with no text input, read only as the whole value of an array parameter.</summary>
    public bool IsList => Kind == RegisterKind.List;

    /// <summary>The input a plan reads the value through: <c>argN</c>.</summary>
    public string Input => InputName(Index);

    /// <summary>The input a plan reads a JSON register's exact text through: <c>argN_text</c>.</summary>
    public string TextInput => Input + TextSuffix;

    /// <summary>An object or an array found by rule 1 (not a list): it also has a text input.</summary>
    public bool IsJson => !IsList && Type is RegisterType.Object or RegisterType.Array;

    /// <summary>The value's JSON type, as a workflow input declares it.</summary>
    public string SchemaType => Type switch
    {
        RegisterType.Number => "number",
        RegisterType.Object => "object",
        RegisterType.Array => "array",
        _ => "string",
    };

    public const string TextSuffix = "_text";

    public static string InputName(int index) => "arg" + index.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// The request view a model reads (PATHWAY_NEXT §2.6), by the version its weights record (format 1.1, header byte 192).
/// Version 0 is the raw request with no registers. Version 1 is <see cref="RegisterExtractor"/>'s four span rules, each
/// span replaced by <c>$N</c> and every other <c>$</c> doubled, so a <c>$</c> followed by a digit always names a register.
/// Version 2 is <see cref="ViewTwoExtractor"/>'s (PATHWAY §12, 2026-12-21), written the same way; it refuses a request
/// over 200 UTF-8 bytes with <see cref="RequestRefusedException"/>.
/// </summary>
public sealed record RequestView(int Version, string Request, IReadOnlyList<Register> Registers, string Text)
{
    public const int Raw = 0;

    /// <summary>The views this build implements, 0 to this one.</summary>
    public const int Latest = ViewTwoExtractor.Version;

    public static RequestView Of(string request, int version)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (version == Raw) return new RequestView(Raw, request, [], request);
        if (version is not (RegisterExtractor.Version or ViewTwoExtractor.Version))
            throw new ArgumentOutOfRangeException(nameof(version), $"request view {(uint)version} isn't implemented (0 to {Latest})");
        var registers = version == ViewTwoExtractor.Version ? ViewTwoExtractor.Extract(request) : RegisterExtractor.Extract(request);
        return new RequestView(version, request, registers, Encode(request, registers));
    }

    /// <summary>The request with each register's span replaced by <c>$N</c> and every other <c>$</c> doubled.</summary>
    public static string Encode(string request, IReadOnlyList<Register> registers)
    {
        var sb = new StringBuilder(request.Length);
        int at = 0;
        foreach (var r in registers)
        {
            AppendText(sb, request, at, r.Start);
            sb.Append('$').Append(r.Index.ToString(CultureInfo.InvariantCulture));
            at = r.Start + r.Length;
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
    /// The inputs a chain that reads <paramref name="names"/> declares and binds: <c>argN</c> with the register's type and
    /// value, <c>argN_text</c> as a string with a JSON register's exact text. Null, with the reason, when a name isn't one
    /// of this view's registers (or a text input of one that isn't JSON). Nothing is converted.
    /// </summary>
    public (IReadOnlyList<(string Name, string Type, JsonNode Value)>? Inputs, string? Problem) Bind(IEnumerable<string> names)
    {
        var list = new List<(string, string, JsonNode)>();
        foreach (string name in names.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var r = Registers.FirstOrDefault(x => x.Input == name);
            if (r is not null) { list.Add((name, r.SchemaType, JsonValues.Clone(r.Value)!)); continue; }
            r = Registers.FirstOrDefault(x => x.IsJson && x.TextInput == name);
            if (r is not null) { list.Add((name, "string", JsonValue.Create(r.Text))); continue; }
            return (null, Registers.Count == 0
                ? $"the plan reads input '{name}', and this request has no registers"
                : $"the plan reads input '{name}', which isn't one of this request's registers ({string.Join(", ", Names())})");
        }
        return (list, null);
    }

    /// <summary>Every input name this view offers: <c>argN</c>, and <c>argN_text</c> for a JSON register (never a list).</summary>
    public IEnumerable<string> Names() =>
        Registers.SelectMany(r => r.IsJson ? new[] { r.Input, r.TextInput } : [r.Input]);
}

/// <summary>
/// PATHWAY_NEXT §2.6's extractor, version 1: a function of the request's characters alone (no model, culture or clock).
/// Left to right, the first rule that matches at a position takes the span and the scan resumes after it; where none
/// matches, the scan moves one character on. At most <see cref="MaxRegisters"/>; from the next span on the request stays
/// text. Changing a rule is a new version, never an edit of this one.
/// </summary>
public static class RegisterExtractor
{
    public const int Version = 1;
    public const int MaxRegisters = 16;

    private const string Operators = "+-*/^%()";
    internal const string After = ",.;:?!";

    public static IReadOnlyList<Register> Extract(string request) => Extract(request, paths: true, MaxRegisters);

    /// <summary>The rules with rule 4 on or off (off only to reproduce the prototype's measurement), up to <paramref name="limit"/>.</summary>
    internal static List<Register> Extract(string s, bool paths, int limit)
    {
        ArgumentNullException.ThrowIfNull(s);
        var regs = new List<Register>();
        int i = 0;
        while (i < s.Length && regs.Count < limit)
        {
            char c = s[i];
            int end;
            if (c is '{' or '[' && (end = BalancedEnd(s, i)) > 0 && ParseJson(s[i..end]) is { } json)
            {
                regs.Add(new Register(regs.Count, json is JsonObject ? RegisterType.Object : RegisterType.Array, i, end - i, s[i..end], json));
                i = end;
                continue;
            }
            if (c == '"')
            {
                int close = s.IndexOf('"', i + 1);
                if (close < 0) break;                                           // an unclosed quote ends the extraction
                regs.Add(new Register(regs.Count, RegisterType.String, i, close + 1 - i, s[i..(close + 1)], JsonValue.Create(s[(i + 1)..close])));
                i = close + 1;
                continue;
            }
            if ((end = NumberEnd(s, i)) > 0 && Canonical(s[i..end]) is { } number)
            {
                regs.Add(new Register(regs.Count, RegisterType.Number, i, end - i, s[i..end], number));
                i = end;
                continue;
            }
            if (paths && (end = PathEnd(s, i)) > 0)
            {
                regs.Add(new Register(regs.Count, RegisterType.Path, i, end - i, s[i..end], JsonValue.Create(s[i..end])));
                i = end;
                continue;
            }
            i++;
        }
        return regs;
    }

    /// <summary>Rule 1's span: the end of the balanced brackets from <paramref name="i"/>, counted outside JSON strings; −1 if they never close.</summary>
    internal static int BalancedEnd(string s, int i)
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

    /// <summary>Rule 1's value: an object or an array that <see cref="JsonValues.Parse(string, int)"/> accepts, else null (the span is text).</summary>
    internal static JsonNode? ParseJson(string span)
    {
        JsonNode? node;
        try { node = JsonValues.Parse(span); }
        catch (JsonException) { return null; }
        return node is JsonObject or JsonArray ? node : null;
    }

    /// <summary>
    /// Rule 3's span: <c>-?[0-9]+(\.[0-9]+)?</c> with start, a space or a comma before it, and end, a space or one of
    /// <c>, . ; : ? !</c> after it (a <c>.</c> not followed by a digit), outside an arithmetic run; −1 otherwise.
    /// </summary>
    internal static int NumberEnd(string s, int i)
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

    /// <summary>On this side, the nearest non-space character is an operator or a bracket, with a digit, an operator or a bracket past it.</summary>
    private static bool Arithmetic(string s, int i, int step)
    {
        while (i >= 0 && i < s.Length && s[i] == ' ') i += step;
        if (i < 0 || i >= s.Length || !Operators.Contains(s[i])) return false;
        int k = i + step;
        while (k >= 0 && k < s.Length && s[k] == ' ') k += step;
        return k >= 0 && k < s.Length && (char.IsAsciiDigit(s[k]) || Operators.Contains(s[k]));
    }

    /// <summary>
    /// Rule 3's value: the number, when its text is the form <see cref="JsonValues.Number"/> writes back (no leading
    /// zero, no trailing fractional zero, not <c>-0</c>, and within a decimal's range and precision); else null.
    /// </summary>
    internal static JsonNode? Canonical(string text)
    {
        string digits = text.StartsWith('-') ? text[1..] : text;
        if (text == "-0" || (digits.Length > 1 && digits[0] == '0' && digits[1] != '.')) return null;
        if (text.Contains('.') && text.EndsWith('0')) return null;
        if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal d))
            return null;
        var node = JsonValues.Number(d);
        return JsonValues.ToCompact(node) == text ? node : null;
    }

    /// <summary>
    /// Rule 4's span: a word between spaces, its trailing <c>. , ; : ? !</c> removed, that matches
    /// <c>[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)+</c>; −1 otherwise.
    /// </summary>
    internal static int PathEnd(string s, int i)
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
}
