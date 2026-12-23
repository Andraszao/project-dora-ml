using Doryn.Automation.Actions;
using Doryn.PostHorizon.W0_Seam;
using Doryn.Training;

namespace Doryn.PostHorizon.W1E_View2AndEval;

/// <summary>One category's lookup reading: requests, those the table is sure of, and those sure and the gold output.</summary>
public sealed record FloorCount(string Category, int Requests, int Sure, int Right);

/// <summary>
/// EXPERIMENTAL (ph/README.md). The anti-vacuity floor's second line (PASS3_SPLIT_SPEC.md §5): W0_Seam's cue table, keyed
/// and answering in request view 2 instead of view 1. The roles are the cue reader's (it blanks view 1's registers;
/// no separator name or arithmetic run is in a cue); the register tokens are view 2's kinds, where they stand. The
/// table is W0_Seam's own: it answers only a key with exactly one training output and never guesses a majority.
/// </summary>
public static class View2Lookup
{
    /// <summary>The reading of <paramref name="request"/> with view 2's keys, at the three levels CueReader defines.</summary>
    public static Reading Read(CueReader reader, PlanGuards guards, string request, View2 view)
    {
        var reading = reader.Read(request);
        var registers = view.Registers.Select(r => (Position: r.Start, Token: "$" + Token(r))).ToList();
        string operators = string.Join(",", guards.CuedOperators(request));
        var mixed = reading.Cued.Select(c => (c.Position, Token: c.Role)).Concat(registers)
            .OrderBy(t => t.Position).ThenBy(t => t.Token, StringComparer.Ordinal).Select(t => t.Token);
        string[] keys =
        [
            string.Join(" ", mixed) + " | " + operators,
            string.Join(" ", reading.Cued.Select(c => c.Role)) + " | " + string.Join(" ", registers.Select(t => t.Token)) + " | " + operators,
            string.Join(" ", reading.Cued.Select(c => c.Role).Order(StringComparer.Ordinal)) + " | "
                + string.Join(" ", registers.Select(t => t.Token).Order(StringComparer.Ordinal)),
        ];
        return reading with { Keys = keys };
    }

    /// <summary>A register's key token: its rule, and for JSON whether it is an object or an array.</summary>
    public static string Token(V2Register r) => r.Kind == V2Kind.Json ? r.Type.ToString() : r.Kind.ToString();

    /// <summary>
    /// The floor on <paramref name="held"/>: the view-1 table (W0_Seam's, as it is) and the view-2 table, each built from
    /// <paramref name="train"/>, read per category and in all. <paramref name="gold2"/> gives an example's gold in view 2.
    /// </summary>
    public static (IReadOnlyList<FloorCount> View1, IReadOnlyList<FloorCount> View2) Floor(
        PhData data, IReadOnlyList<Example> train, IReadOnlyList<Example> held, Func<Example, string> gold2)
    {
        var reader = CueReader.For(data.Sources);
        var guards = new PlanGuards(data.Sources.Roles, data.Sources.Families, ActionRegistry.Default());
        var table1 = CueTable.Build(reader, train.Select(e => (e.Request, data.InView(e, CueReader.View).Output)));
        var table2 = CueTable.Build(reader, train.Select(e => (Read(reader, guards, e.Request, View2Extractor.Of(e.Request)), gold2(e))));
        var one = new List<(string, bool, bool)>();
        var two = new List<(string, bool, bool)>();
        foreach (var e in held)
        {
            var f1 = table1.Find(reader.Read(e.Request));
            one.Add((e.Category.ToString(), f1.Sure, f1.Sure && f1.Output == data.InView(e, CueReader.View).Output));
            var f2 = table2.Find(Read(reader, guards, e.Request, View2Extractor.Of(e.Request)));
            two.Add((e.Category.ToString(), f2.Sure, f2.Sure && f2.Output == gold2(e)));
        }
        return (Count(one), Count(two));
    }

    private static List<FloorCount> Count(List<(string Category, bool Sure, bool Right)> rows)
    {
        var counts = rows.GroupBy(r => r.Category).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new FloorCount(g.Key, g.Count(), g.Count(r => r.Sure), g.Count(r => r.Right))).ToList();
        counts.Add(new FloorCount("all", rows.Count, rows.Count(r => r.Sure), rows.Count(r => r.Right)));
        return counts;
    }
}
