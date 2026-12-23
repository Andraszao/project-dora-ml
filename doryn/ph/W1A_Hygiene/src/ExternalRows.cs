using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Doryn.Automation.Json;

namespace Doryn.PostHorizon.W1A_Hygiene;

/// <summary>
/// One row of the owner's external file (ph/README.md, "The owner's external rows"): another language model's output,
/// so read-only test material. Nothing that quotes a row is written into this repository; reports carry
/// <see cref="Id"/>, counts and labels only.
/// </summary>
public sealed record ExternalRow(int Id, string Kind, string Request, string Answer, string ExpectedOutput)
{
    public const string Plan = "plan", Ask = "ask", Decline = "decline";

    /// <summary>The gold plan's actions in order (<c>name@version</c>); null for an ask, a decline, or a plan whose
    /// answer isn't an actions plan.</summary>
    public IReadOnlyList<string>? GoldActions => Kind == Plan ? PlanActions.Of(Answer) : null;
}

/// <summary>The actions of an ActionPlan's compact JSON, in step order.</summary>
public static class PlanActions
{
    /// <summary>
    /// The <c>action</c> of each step of an <c>{"kind":"actions","steps":[...]}</c> document, parsed by
    /// <see cref="JsonValues.Parse(string, int)"/>; null for a reply, for text that isn't JSON, and for any other shape
    /// (a step without a string action included). Nothing is repaired.
    /// </summary>
    public static IReadOnlyList<string>? Of(string output)
    {
        JsonNode? root;
        try { root = JsonValues.Parse(output); }
        catch (JsonException) { return null; }
        if (root is not JsonObject o || o["kind"] is not JsonValue kind || !kind.TryGetValue(out string? k) || k != "actions"
            || o["steps"] is not JsonArray steps)
            return null;
        var actions = new List<string>(steps.Count);
        foreach (var step in steps)
        {
            if (step is not JsonObject s || s["action"] is not JsonValue a || !a.TryGetValue(out string? name)) return null;
            actions.Add(name);
        }
        return actions;
    }

    /// <summary>Whether an output is an actions plan (one that would act), as opposed to a reply.</summary>
    public static bool IsPlan(string output) => Of(output) is not null;
}

/// <summary>
/// A strict reader of the owner's external CSV (RFC 4180 with LF line ends): the header
/// <c>id,kind,request,answer,expected_output</c>, then one record a row with exactly five fields, ids 1 to N in order,
/// and a kind of plan, ask or decline. A quoted field may hold commas, doubled quotes and line feeds. Anything else
/// (a carriage return, a byte that isn't UTF-8, a stray or unclosed quote, a blank line, a missing field) is refused
/// with an <see cref="InvalidDataException"/> that names the record, never its text. Nothing is repaired.
/// </summary>
public static class ExternalRows
{
    public static readonly string[] Header = ["id", "kind", "request", "answer", "expected_output"];

    /// <summary>The registered form has one to three steps (PATHWAY §3); a longer gold plan is reported apart.</summary>
    public const int MaxLegalSteps = 3;

    // The owner's flags of 2026-12-22 (the private backup's flags.json), as row numbers only.

    /// <summary>The 45 gold plans of four steps, outside the registered form.</summary>
    public static readonly int[] FourStepPlans =
    [
        15, 42, 44, 50, 58, 104, 122, 138, 141, 197, 200, 211, 237, 247, 277, 287, 347, 386, 388, 424, 433, 506, 517, 521,
        540, 592, 599, 657, 701, 728, 747, 753, 801, 812, 822, 826, 856, 865, 874, 897, 902, 923, 924, 984, 993,
    ];

    /// <summary>Asks that contradict the existing data, excluded from grading and never gold: four "tidy up" asks
    /// (a trim cue that training plans) and twelve bare merges (which training always plans).</summary>
    public static readonly int[] ConflictedAsks = [45, 198, 207, 441, 84, 88, 114, 215, 357, 435, 480, 595, 636, 646, 942, 967];

    /// <summary>The 18 legal plans the scratch harness's lookup was sure of and wrong on (REPO_MAP.md §6, item 11).</summary>
    public static readonly int[] WrongSureRows = [17, 29, 40, 81, 93, 209, 213, 279, 514, 625, 641, 652, 710, 786, 796, 808, 965, 983];

    /// <summary>Reads the file at <paramref name="path"/> as strict UTF-8 (no byte order mark).</summary>
    public static IReadOnlyList<ExternalRow> Read(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { throw new InvalidDataException("the external rows aren't UTF-8"); }
        return Parse(text);
    }

    public static IReadOnlyList<ExternalRow> Parse(string text)
    {
        var records = Records(text);
        if (records.Count == 0 || !records[0].SequenceEqual(Header, StringComparer.Ordinal))
            throw new InvalidDataException($"the first record must be the header {string.Join(",", Header)}");
        var rows = new List<ExternalRow>(records.Count - 1);
        for (int r = 1; r < records.Count; r++)
        {
            var f = records[r];
            if (f.Count != Header.Length) throw new InvalidDataException($"record {r} has {f.Count} fields, not {Header.Length}");
            if (f[0] != r.ToString(System.Globalization.CultureInfo.InvariantCulture))
                throw new InvalidDataException($"record {r} doesn't carry id {r}: ids run from 1 in order");
            if (f[1] is not (ExternalRow.Plan or ExternalRow.Ask or ExternalRow.Decline))
                throw new InvalidDataException($"record {r} has a kind that is none of plan, ask, decline");
            rows.Add(new ExternalRow(r, f[1], f[2], f[3], f[4]));
        }
        return rows;
    }

    /// <summary>The records of RFC 4180 text with LF line ends; one final LF is allowed and nothing after it.</summary>
    private static List<List<string>> Records(string text)
    {
        if (text.Contains('\r')) throw new InvalidDataException("a carriage return: the rows use LF line ends only");
        var records = new List<List<string>>();
        var field = new StringBuilder();
        var record = new List<string>();
        int i = 0;
        while (i < text.Length)
        {
            int n = records.Count;
            if (text[i] == '"')
            {
                i++;
                while (true)
                {
                    if (i >= text.Length) throw new InvalidDataException($"record {n} has a quoted field that isn't closed");
                    if (text[i] == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i += 2; continue; }
                        i++;
                        break;
                    }
                    field.Append(text[i++]);
                }
                if (i < text.Length && text[i] is not (',' or '\n'))
                    throw new InvalidDataException($"record {n} has text after a closing quote");
            }
            else
            {
                while (i < text.Length && text[i] is not (',' or '\n'))
                {
                    if (text[i] == '"') throw new InvalidDataException($"record {n} has a quote inside an unquoted field");
                    field.Append(text[i++]);
                }
            }
            record.Add(field.ToString());
            field.Clear();
            if (i >= text.Length) { records.Add(record); return records; }
            if (text[i] == ',')
            {
                i++;
                // A comma always opens one more field, an empty one at the very end included.
                if (i >= text.Length) { record.Add(""); records.Add(record); return records; }
                continue;
            }
            // A line feed ends the record.
            records.Add(record);
            record = [];
            i++;
            if (i < text.Length && text[i] == '\n') throw new InvalidDataException($"a blank line after record {n}");
        }
        if (record.Count > 0) records.Add(record);
        return records;
    }
}
