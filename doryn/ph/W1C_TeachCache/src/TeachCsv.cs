using System.Text;

namespace Doryn.PostHorizon.W1C_TeachCache;

/// <summary>
/// EXPERIMENTAL (ph/README.md). The teach store's bulk format, read strictly: a header line <c>phrase,role,derived</c>,
/// then one record a row (RFC 4180: a field may be quoted, a quote inside one written twice; lines end in LF or CRLF).
/// Fields are taken as written: nothing is trimmed, unquoted or tidied beyond RFC 4180. A broken record is reported
/// on its own row and reading goes on at the next line; a broken header, a file with no row or with more than
/// <see cref="MaxRows"/> rows is reported as row 0 and no row is read. Adapted from Route 1's parked reader (REPO_MAP
/// section 7), which stopped at the first broken record.
/// </summary>
public static class TeachCsv
{
    public const string Header = "phrase,role,derived";
    public const int MaxRows = 10_000;

    private sealed record Record(int Line, List<string> Fields, string? Error);

    /// <summary>The rows that parsed, and a <see cref="TeachOverlayStore.Malformed"/> conflict for each record that didn't.</summary>
    public static (IReadOnlyList<TeachRow> Rows, IReadOnlyList<TeachConflict> Problems) Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var records = Records(text);
        static TeachConflict File(string why) => new(0, 1, TeachOverlayStore.Malformed, why);
        if (records.Count == 0 || records[0].Error is not null || records[0].Fields is not ["phrase", "role", "derived"])
            return ([], [File($"the first line must be the header {Header}")]);
        if (records.Count == 1) return ([], [File("the file has a header and no row")]);
        if (records.Count - 1 > MaxRows) return ([], [File($"the file has {records.Count - 1} rows; at most {MaxRows}")]);
        var rows = new List<TeachRow>();
        var problems = new List<TeachConflict>();
        for (int r = 1; r < records.Count; r++)
        {
            var (line, fields, error) = records[r];
            string? why = error
                ?? (fields is [""] ? "an empty line" : null)
                ?? (fields.Count != 3 ? $"{fields.Count} fields; a row is a phrase, a role and derived" : null)
                ?? (fields[2] is not ("0" or "1") ? "derived is 0 (a person confirmed the row) or 1 (a machine produced it)" : null);
            if (why is not null) problems.Add(new TeachConflict(r, line, TeachOverlayStore.Malformed, why));
            else rows.Add(new TeachRow(r, line, fields[0], fields[1], fields[2] == "1" ? 1 : 0));
        }
        return (rows, problems);
    }

    private static List<Record> Records(string text)
    {
        var records = new List<Record>();
        int i = 0, line = 1;
        while (i < text.Length)
        {
            int start = line;
            var fields = new List<string>();
            var field = new StringBuilder();
            string? error = null;
            bool quoted = false, closed = false;
            while (i < text.Length)
            {
                char c = text[i++];
                if (quoted)
                {
                    if (c == '"' && i < text.Length && text[i] == '"') { field.Append('"'); i++; }
                    else if (c == '"') (quoted, closed) = (false, true);
                    else
                    {
                        if (c == '\n') line++;
                        field.Append(c);
                    }
                    continue;
                }
                if (c == '\r' && i < text.Length && text[i] == '\n') continue;
                if (c == '\n')
                {
                    line++;
                    break;
                }
                if (error is not null) continue;
                if (c == ',')
                {
                    fields.Add(field.ToString());
                    field.Clear();
                    closed = false;
                }
                else if (c == '"' && field.Length == 0 && !closed) quoted = true;
                else if (c == '"') error = "a quote inside a field; quote the whole field and write a quote inside it twice";
                else if (closed) error = "text after a closing quote";
                else field.Append(c);
            }
            if (quoted) error ??= "a quote is never closed";
            fields.Add(field.ToString());
            records.Add(new Record(start, fields, error));
        }
        return records;
    }
}
