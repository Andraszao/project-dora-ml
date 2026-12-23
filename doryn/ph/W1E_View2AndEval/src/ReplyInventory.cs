using Doryn.Training;

namespace Doryn.PostHorizon.W1E_View2AndEval;

/// <summary>
/// One gold reply text of the families: a fixed text (a plain U question, the conflict reply, an O refusal) or a K
/// template whose <c>{1}</c> and <c>{2}</c> a head fills with two part names. <see cref="Pairs"/> are a template's
/// allowed fills, first part then second, as the generator draws them (two different roles).
/// </summary>
public sealed record ReplyEntry(int Id, string Family, Category Category, string? Form, string Text, bool Template,
                                IReadOnlyList<(string First, string Second)> Pairs);

/// <summary>
/// EXPERIMENTAL (ph/README.md). The reply head's targets, read from the families (<c>data/families.json</c> and
/// <c>data/pass2/families.json</c>): every distinct gold reply text once, fixed texts first in file order, then the
/// templates. A K reply is a template id plus two fills from the parts' names (<c>DataSources.FillReply</c>), so a
/// head of 25 fixed texts can't write one whole; PASS3_SPLIT_SPEC.md §6 specifies act + reply id + two slot fills.
/// </summary>
public sealed class ReplyInventory
{
    private readonly Dictionary<string, ReplyEntry> _fixed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (ReplyEntry Entry, string First, string Second)> _filled = new(StringComparer.Ordinal);

    public IReadOnlyList<ReplyEntry> Entries { get; }

    /// <summary>The names a template's slots are filled from: every part name, ordinal order.</summary>
    public IReadOnlyList<string> SlotNames { get; }

    public int Fixed => Entries.Count(e => !e.Template);

    public int Templates => Entries.Count(e => e.Template);

    private ReplyInventory(IReadOnlyList<ReplyEntry> entries, IReadOnlyList<string> slotNames)
    {
        Entries = entries;
        SlotNames = slotNames;
        foreach (var e in entries)
        {
            if (!e.Template)
            {
                if (!_fixed.TryAdd(e.Text, e)) throw new DataException($"reply of {e.Family} is another family's too");
                continue;
            }
            foreach (var (first, second) in e.Pairs)
                if (!_filled.TryAdd(DataSources.FillReply(e.Text, first, second), (e, first, second)))
                    throw new DataException($"a filled reply of {e.Family} is another fill's too");
        }
        if (_filled.Keys.Any(_fixed.ContainsKey)) throw new DataException("a filled template equals a fixed reply");
    }

    /// <summary>The inventory of a pass's families (Pass 2's: T2b's 61 and Pass 2's 29).</summary>
    public static ReplyInventory Of(DataSources sources)
    {
        var entries = new List<ReplyEntry>();
        var texts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in sources.Families.Where(f => f.Reply is not null && f.Category != Category.K))
            if (texts.Add(f.Reply!)) entries.Add(new ReplyEntry(entries.Count, f.Id, f.Category, f.Form, f.Reply!, false, []));
        foreach (var f in sources.Families.Where(f => f.Category == Category.K))
        {
            if (!texts.Add(f.Reply!)) throw new DataException($"template of {f.Id} is repeated");
            var pairs = f.Parts[0].Roles.SelectMany(a => f.Parts[1].Roles.Where(b => b != a).Select(b => (sources.PartNames[a], sources.PartNames[b]))).ToList();
            entries.Add(new ReplyEntry(entries.Count, f.Id, f.Category, f.Form, f.Reply!, true, pairs));
        }
        return new ReplyInventory(entries, [.. sources.PartNames.Values.Distinct().Order(StringComparer.Ordinal)]);
    }

    /// <summary>A gold reply as the head would emit it: its entry, and for a template its two fills; null when it is none.</summary>
    public (ReplyEntry Entry, string? First, string? Second)? Decompose(string reply)
    {
        if (_fixed.TryGetValue(reply, out var entry)) return (entry, null, null);
        if (_filled.TryGetValue(reply, out var filled)) return (filled.Entry, filled.First, filled.Second);
        return null;
    }

    /// <summary>The reply a head's choice writes: a fixed text, or a template filled. Refuses a fill the template's parts don't allow.</summary>
    public string Write(int id, string? first = null, string? second = null)
    {
        if (id < 0 || id >= Entries.Count) throw new ArgumentOutOfRangeException(nameof(id), "no such reply");
        var e = Entries[id];
        if (!e.Template) return first is null && second is null ? e.Text : throw new ArgumentException("a fixed reply takes no fill");
        if (first is null || second is null || !e.Pairs.Contains((first, second))) throw new ArgumentException("a fill the template's parts don't allow");
        return DataSources.FillReply(e.Text, first, second);
    }

    /// <summary>Every distinct filled template, the targets a flat head would need as whole texts.</summary>
    public int FilledCount => _filled.Count;
}
