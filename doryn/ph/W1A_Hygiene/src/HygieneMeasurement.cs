using System.Globalization;
using System.Text;
using Doryn.PostHorizon.W0_Seam;
using Doryn.Training;

namespace Doryn.PostHorizon.W1A_Hygiene;

/// <summary>
/// The bars Rule 3's definitions are read against, fixed on 2026-12-23 before definitions (i) to (iii) were first run
/// (PR_NOTES.md, "How Rule 3's measurements will be read"). They read a measurement; they enforce nothing.
/// </summary>
public static class Rule3Bars
{
    /// <summary>Bar V: fires on at most 1% of the validation plans the lookup answers correctly.</summary>
    public const int MaxRightPlanFiresPercent = 1;

    /// <summary>Bar E: fires on at least this many of the 18 wrong sure external rows...</summary>
    public const int MinWrongCaught = 9;

    /// <summary>...and on at most this many of the 40 right ones.</summary>
    public const int MaxRightFired = 10;

    public static bool MeetsV(int fires, int rightPlans) => fires * 100 <= rightPlans * MaxRightPlanFiresPercent;

    public static bool MeetsE(int caught, int rightFired) => caught >= MinWrongCaught && rightFired <= MaxRightFired;

    public static string Verdict(bool v, bool? e) => (v, e) switch
    {
        (false, _) => "too broad for plans-only use",
        (true, null) => "meets bar V; bar E not read (no external rows)",
        (true, false) => "safe but weak",
        (true, true) => "a candidate for a later wave's plans-only route",
    };
}

/// <summary>How often one definition fired in one group of requests.</summary>
public readonly record struct Fires(int All, int RightPlans, int RightReplies, int WrongSure);

/// <summary>One validation category: its requests, what the lookup did with them, and each definition's fires (in the
/// order of <see cref="Rule3Detector.Definitions"/>).</summary>
public sealed record CategoryReading(string Category, int Requests, int Sure, int RightPlans, int RightReplies, int WrongSure, int OverCap,
                                     IReadOnlyList<Fires> ByDefinition)
{
    public int Right => RightPlans + RightReplies;
}

public sealed record ValidationReading(int TrainingRequests, int TrainingOverCap, IReadOnlyList<CategoryReading> Categories)
{
    public int Requests => Categories.Sum(c => c.Requests);
    public int OverCap => Categories.Sum(c => c.OverCap);
    public int RightPlans => Categories.Sum(c => c.RightPlans);
    public int RightReplies => Categories.Sum(c => c.RightReplies);
    public Fires Total(int definition) => new(
        Categories.Sum(c => c.ByDefinition[definition].All), Categories.Sum(c => c.ByDefinition[definition].RightPlans),
        Categories.Sum(c => c.ByDefinition[definition].RightReplies), Categories.Sum(c => c.ByDefinition[definition].WrongSure));
}

/// <summary>One external plan as the lookup and Rule 3 read it. Holds the row's text in memory only.</summary>
public sealed record ExternalPlan(ExternalRow Row, IReadOnlyList<string> Gold, Reading Reading, Found Found, IReadOnlyList<string>? LookupActions,
                                  Rule3Finding Finding)
{
    public int Steps => Gold.Count;
    public bool Legal => Steps <= ExternalRows.MaxLegalSteps;
    public bool Seen => Found.Level >= 0;
    public bool Right => Found.Sure && LookupActions is not null && LookupActions.SequenceEqual(Gold, StringComparer.Ordinal);
    public bool Wrong => Found.Sure && !Right;

    /// <summary>The key the lookup found, null when training saw none of the request's keys.</summary>
    public string? Key => Seen ? Reading.Keys[Found.Level] : null;
}

public sealed record ExternalReading(int Rows, IReadOnlyDictionary<string, int> Kinds, int OverCap, int NotActionsPlans,
                                     IReadOnlyList<ExternalPlan> Plans, IReadOnlyDictionary<int, string> ConflictedKinds,
                                     IReadOnlyDictionary<int, MisrouteLabel> Labels)
{
    public IEnumerable<ExternalPlan> Legal => Plans.Where(p => p.Legal);
    public IReadOnlyList<int> FourStep => [.. Plans.Where(p => p.Steps == 4).Select(p => p.Row.Id)];
    public IReadOnlyList<int> Longer => [.. Plans.Where(p => p.Steps > 4).Select(p => p.Row.Id)];
    public IReadOnlyList<int> RightIds => [.. Legal.Where(p => p.Right).Select(p => p.Row.Id)];
    public IReadOnlyList<int> WrongIds => [.. Legal.Where(p => p.Wrong).Select(p => p.Row.Id)];
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). W1A's measurements: the lookup and Rule 3's definitions on Pass 2's validation split,
/// on the owner's external rows when they are named, and the host cap's counts. Reports carry counts, rates with their
/// denominators, row numbers and labels; never a row's text. Not a model's accuracy: the lookup is a closed-set table.
/// </summary>
public static class HygieneMeasurement
{
    public const string Date = "2026-12-23";

    public static ValidationReading Validation(HygieneContext c)
    {
        var categories = new List<CategoryReading>();
        foreach (var category in new[] { Category.P, Category.U, Category.O, Category.K })
        {
            int requests = 0, sure = 0, rightPlans = 0, rightReplies = 0, wrongSure = 0, overCap = 0;
            var fires = new int[Rule3Detector.Definitions.Length, 4];
            foreach (var e in c.Data.Validation.Where(e => e.Category == category))
            {
                requests++;
                if (!HostCapGuard.Within(e.Request)) overCap++;
                var reading = c.Reader.Read(e.Request);
                var found = c.Table.Find(reading);
                var finding = c.Rule3.Read(reading);
                bool right = found.Sure && found.Output == c.Data.InView(e, CueReader.View).Output;
                bool plan = right && PlanActions.IsPlan(found.Output!);
                if (found.Sure) sure++;
                if (right && plan) rightPlans++;
                if (right && !plan) rightReplies++;
                if (found.Sure && !right) wrongSure++;
                for (int d = 0; d < Rule3Detector.Definitions.Length; d++)
                {
                    if (!finding.Fires(Rule3Detector.Definitions[d])) continue;
                    fires[d, 0]++;
                    if (right && plan) fires[d, 1]++;
                    if (right && !plan) fires[d, 2]++;
                    if (found.Sure && !right) fires[d, 3]++;
                }
            }
            var by = Enumerable.Range(0, Rule3Detector.Definitions.Length).Select(d => new Fires(fires[d, 0], fires[d, 1], fires[d, 2], fires[d, 3])).ToList();
            categories.Add(new CategoryReading(category.ToString(), requests, sure, rightPlans, rightReplies, wrongSure, overCap, by));
        }
        return new ValidationReading(c.Data.Train.Count, c.Data.Train.Count(e => !HostCapGuard.Within(e.Request)), categories);
    }

    public static ExternalReading External(HygieneContext c, IReadOnlyList<ExternalRow> rows)
    {
        var plans = new List<ExternalPlan>();
        int notActions = 0;
        foreach (var row in rows.Where(r => r.Kind == ExternalRow.Plan))
        {
            if (row.GoldActions is not { } gold) { notActions++; continue; }
            var reading = c.Reader.Read(row.Request);
            var found = c.Table.Find(reading);
            plans.Add(new ExternalPlan(row, gold, reading, found, found.Sure ? PlanActions.Of(found.Output!) : null, c.Rule3.Read(reading)));
        }
        var byId = rows.ToDictionary(r => r.Id);
        var conflicted = ExternalRows.ConflictedAsks.ToDictionary(id => id, id => byId.TryGetValue(id, out var r) ? r.Kind : "missing");
        var labels = plans.Where(p => p.Legal && p.Wrong)
            .ToDictionary(p => p.Row.Id, p => Misroutes.Classify(c.Data.Sources, c.Lexicon, p.Reading, p.Gold));
        var kinds = rows.GroupBy(r => r.Kind, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        return new ExternalReading(rows.Count, kinds, rows.Count(r => !HostCapGuard.Within(r.Request)), notActions, plans, conflicted, labels);
    }

    private static string N(int n) => n.ToString("N0", CultureInfo.InvariantCulture);

    private static string Of(int n, int of) => of == 0 ? $"{N(n)} of 0" : $"{N(n)} of {N(of)} ({Pct(n, of)})";

    private static string Pct(int n, int of) =>
        (100.0 * n / of).ToString("0.0", CultureInfo.InvariantCulture) + "%";

    /// <summary>Rule 3's results: each definition on validation (by category, plans and replies apart) and, when given,
    /// on the external legal plans, with the bars' verdicts.</summary>
    public static string Rule3Markdown(ValidationReading v, ExternalReading? x)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"# Rule 3, measured ({Date})\n\n");
        sb.Append("Experimental (ph/README.md): measured, never enforced. The lookup is W0's cue table of Pass 2's training split; a request is ")
          .Append("*right* when the table is sure and its output equals the gold output in request view 1. Validation and training only; the ")
          .Append("held-out split was not read. Not a model's accuracy.\n\n");
        sb.Append("Definitions (`Rule3Detector`): 0 W0's loose leading cue word; i any unseen word, values included; i' unseen word outside ")
          .Append("the registers; ii unseen word outside registers and outside frame clauses; iii-a an unmatched clause holding an operation ")
          .Append("word; iii-b an unseen word that is a variant of a cue word; iii = iii-a or iii-b.\n\n");
        sb.Append(CultureInfo.InvariantCulture, $"## Pass 2 validation ({N(v.Requests)} requests)\n\n");
        sb.Append("| Category | Requests | Sure | Right plans | Right replies | Sure but wrong |\n|---|---|---|---|---|---|\n");
        foreach (var cat in v.Categories)
            sb.Append(CultureInfo.InvariantCulture, $"| {cat.Category} | {N(cat.Requests)} | {N(cat.Sure)} | {N(cat.RightPlans)} | {N(cat.RightReplies)} | {N(cat.WrongSure)} |\n");
        sb.Append('\n');
        for (int d = 0; d < Rule3Detector.Definitions.Length; d++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"### Definition {Rule3Detector.Name(Rule3Detector.Definitions[d])}\n\n");
            sb.Append("| Category | Fires on all | On right plans | On right replies | On sure but wrong |\n|---|---|---|---|---|\n");
            foreach (var cat in v.Categories)
            {
                var f = cat.ByDefinition[d];
                sb.Append(CultureInfo.InvariantCulture,
                    $"| {cat.Category} | {Of(f.All, cat.Requests)} | {Of(f.RightPlans, cat.RightPlans)} | {Of(f.RightReplies, cat.RightReplies)} | {Of(f.WrongSure, cat.WrongSure)} |\n");
            }
            var t = v.Total(d);
            sb.Append(CultureInfo.InvariantCulture,
                $"| all | {Of(t.All, v.Requests)} | {Of(t.RightPlans, v.RightPlans)} | {Of(t.RightReplies, v.RightReplies)} | {Of(t.WrongSure, v.Categories.Sum(c => c.WrongSure))} |\n\n");
        }
        if (x is not null)
        {
            var legal = x.Legal.ToList();
            var right = legal.Where(p => p.Right).ToList();
            var wrong = legal.Where(p => p.Wrong).ToList();
            var acting = wrong.Where(p => p.LookupActions is not null).ToList();
            sb.Append(CultureInfo.InvariantCulture, $"## External legal plans ({N(legal.Count)})\n\n");
            sb.Append(CultureInfo.InvariantCulture,
                $"The lookup is sure of {N(right.Count + wrong.Count)}: right on {N(right.Count)}, wrong on {N(wrong.Count)}, and on {N(acting.Count)} of the wrong ones its answer is a plan (it would act).\n\n");
            sb.Append("| Definition | Fires on all legal | On the right | On the wrong (catch) | On the wrong that act (plans-only catch) | Wrong rows it misses |\n|---|---|---|---|---|---|\n");
            foreach (var def in Rule3Detector.Definitions)
            {
                var missed = wrong.Where(p => !p.Finding.Fires(def)).Select(p => p.Row.Id);
                sb.Append(CultureInfo.InvariantCulture,
                    $"| {Rule3Detector.Name(def)} | {Of(legal.Count(p => p.Finding.Fires(def)), legal.Count)} | {Of(right.Count(p => p.Finding.Fires(def)), right.Count)} | {Of(wrong.Count(p => p.Finding.Fires(def)), wrong.Count)} | {Of(acting.Count(p => p.Finding.Fires(def)), acting.Count)} | {string.Join(", ", missed)} |\n");
            }
            sb.Append('\n');
        }
        sb.Append("## Verdicts against the bars fixed before the run\n\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"Bar V: fires on at most {Rule3Bars.MaxRightPlanFiresPercent}% of the right validation plans. Bar E: catches at least {Rule3Bars.MinWrongCaught} of the wrong sure external rows and fires on at most {Rule3Bars.MaxRightFired} of the right ones.\n\n");
        sb.Append("| Definition | Bar V | Bar E | Reading |\n|---|---|---|---|\n");
        for (int d = 0; d < Rule3Detector.Definitions.Length; d++)
        {
            var def = Rule3Detector.Definitions[d];
            var t = v.Total(d);
            bool meetsV = Rule3Bars.MeetsV(t.RightPlans, v.RightPlans);
            bool? meetsE = null;
            string e = "not read";
            if (x is not null)
            {
                var legal = x.Legal.ToList();
                int caught = legal.Count(p => p.Wrong && p.Finding.Fires(def)), fired = legal.Count(p => p.Right && p.Finding.Fires(def));
                meetsE = Rule3Bars.MeetsE(caught, fired);
                e = $"{(meetsE.Value ? "met" : "missed")} ({N(caught)} caught, {N(fired)} right fired)";
            }
            sb.Append(CultureInfo.InvariantCulture,
                $"| {Rule3Detector.Name(def)} | {(meetsV ? "met" : "missed")} ({N(t.RightPlans)} of {N(v.RightPlans)}) | {e} | {Rule3Bars.Verdict(meetsV, meetsE)} |\n");
        }
        return sb.ToString();
    }

    /// <summary>The lookup on the external rows: the counts the scratch harness read, the 18 wrong rows and their labels.</summary>
    public static string ExternalMarkdown(ExternalReading x)
    {
        var legal = x.Legal.ToList();
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"# The lookup on the owner's external rows ({Date})\n\n");
        sb.Append("Experimental (ph/README.md). The rows are another language model's output, read from `DORYN_EXTERNAL_CSV` as test material ")
          .Append("only; this file carries row numbers, counts and labels, never a row's text. *Right* compares the lookup's actions with the ")
          .Append("gold plan's, in order (the rows' plans hold literals, so outputs aren't compared whole).\n\n");
        sb.Append("| What | Count |\n|---|---|\n");
        sb.Append(CultureInfo.InvariantCulture, $"| Rows | {N(x.Rows)} ({string.Join(", ", x.Kinds.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key} {N(k.Value)}"))}) |\n");
        sb.Append(CultureInfo.InvariantCulture, $"| Plans that aren't an actions plan | {N(x.NotActionsPlans)} |\n");
        sb.Append(CultureInfo.InvariantCulture, $"| Gold plans | {N(x.Plans.Count)} |\n");
        sb.Append(CultureInfo.InvariantCulture, $"| Legal (one to three steps) | {N(legal.Count)} |\n");
        sb.Append(CultureInfo.InvariantCulture, $"| Four steps | {N(x.FourStep.Count)}; the owner's flags list the same rows: {(x.FourStep.SequenceEqual(ExternalRows.FourStepPlans) ? "yes" : "no")} |\n");
        sb.Append(CultureInfo.InvariantCulture, $"| More than four steps | {N(x.Longer.Count)} |\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"| The owner's 16 conflicted rows | {string.Join(", ", x.ConflictedKinds.Values.GroupBy(k => k, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {N(g.Count())}"))}; among the legal plans: {N(legal.Count(p => x.ConflictedKinds.ContainsKey(p.Row.Id)))} |\n");
        sb.Append(CultureInfo.InvariantCulture, $"| Legal plans whose key training saw | {N(legal.Count(p => p.Seen))} |\n");
        sb.Append(CultureInfo.InvariantCulture, $"| ... with one training output (sure) | {N(legal.Count(p => p.Found.Sure))} |\n");
        sb.Append(CultureInfo.InvariantCulture, $"| ... right (same actions in the same order) | {N(legal.Count(p => p.Right))} |\n");
        sb.Append(CultureInfo.InvariantCulture, $"| ... wrong | {N(legal.Count(p => p.Wrong))}; the scratch harness's 18 rows: {(x.WrongIds.SequenceEqual(ExternalRows.WrongSureRows) ? "the same" : "different")} |\n");
        sb.Append(CultureInfo.InvariantCulture, $"| Requests over the host cap ({HostCapGuard.MaxRequestBytes} UTF-8 bytes), all rows | {N(x.OverCap)} |\n\n");
        sb.Append("## The wrong sure rows, labelled\n\n");
        sb.Append("Labels (`MisrouteLabel`, checked in this order, the first that holds): negation; spurious_cue (a cued role the gold plan ")
          .Append("doesn't use); misspelled_cue_word (a gold action isn't cued and an unseen word is one edit from one of its cue words); ")
          .Append("inflected_cue_word (an unseen word is an inflection of one of its cue heads); unknown_cue_synonym (a gold action isn't ")
          .Append("cued, in words training knows); other.\n\n");
        sb.Append("| Row | Gold steps | Lookup answer | Lookup steps | Label |\n|---|---|---|---|---|\n");
        foreach (var p in legal.Where(p => p.Wrong))
            sb.Append(CultureInfo.InvariantCulture,
                $"| {p.Row.Id} | {p.Steps} | {(p.LookupActions is null ? "a reply" : "a plan")} | {(p.LookupActions is null ? "-" : N(p.LookupActions.Count))} | {Misroutes.Name(x.Labels[p.Row.Id])} |\n");
        sb.Append("\n| Label | Rows |\n|---|---|\n");
        foreach (var label in new[] { MisrouteLabel.Negation, MisrouteLabel.SpuriousCue, MisrouteLabel.MisspelledCueWord, MisrouteLabel.InflectedCueWord, MisrouteLabel.UnknownCueSynonym, MisrouteLabel.Other })
        {
            var ids = x.Labels.Where(kv => kv.Value == label).Select(kv => kv.Key).Order().ToList();
            sb.Append(CultureInfo.InvariantCulture, $"| {Misroutes.Name(label)} | {N(ids.Count)}{(ids.Count > 0 ? ": " + string.Join(", ", ids) : "")} |\n");
        }
        return sb.ToString();
    }

    /// <summary>The host cap's counts.</summary>
    public static string HostCapMarkdown(ValidationReading v, ExternalReading? x)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"# The host cap, counted ({Date})\n\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"`HostCapGuard`: a new host policy (the engine has none). A request over {HostCapGuard.MaxRequestBytes} UTF-8 bytes (`DataGenerator.MaxRequestBytes`, the generator's bound) is answered with one fixed question, never cut short and never an exception.\n\n");
        sb.Append("| Requests | Over the cap |\n|---|---|\n");
        sb.Append(CultureInfo.InvariantCulture, $"| Pass 2 training ({N(v.TrainingRequests)}) | {N(v.TrainingOverCap)} |\n");
        sb.Append(CultureInfo.InvariantCulture, $"| Pass 2 validation ({N(v.Requests)}) | {N(v.OverCap)} |\n");
        sb.Append(x is null ? "| External rows | not read (`DORYN_EXTERNAL_CSV` unset) |\n"
                            : string.Create(CultureInfo.InvariantCulture, $"| External rows ({N(x.Rows)}) | {N(x.OverCap)} |\n"));
        return sb.ToString();
    }
}
