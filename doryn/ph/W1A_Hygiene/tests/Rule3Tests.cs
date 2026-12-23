using Doryn.PostHorizon.W0_Seam;
using Xunit;

namespace Doryn.PostHorizon.W1A_Hygiene;

[Trait("Brick", "W1A_Hygiene")]
public class Rule3LexiconTests
{
    private static IEnumerable<(string Text, int Clause, bool Matched)> Clauses(string request)
    {
        var c = HygieneShared.Context;
        var analysis = c.Lexicon.Analyze(c.Reader.Read(request));
        return analysis.Words.Select(w => (w.Text, w.Clause, analysis.Matched(w.Clause)));
    }

    [Fact]
    public void AClauseIsCutAtRegistersPunctuationAndSpacedDashesOnly()
    {
        var dashed = Clauses("trim \"a b\" - then - uppercase it").ToList();
        Assert.Equal(["trim", "then", "uppercase", "it"], dashed.Select(w => w.Text));
        Assert.Equal([true, false, true, true], dashed.Select(w => w.Matched));
        Assert.Equal(3, dashed.Select(w => w.Clause).Distinct().Count());
        // A hyphen inside a word is no break: "then upper-case it" is one clause, and a cue reaches it.
        var hyphen = Clauses("trim \"a b\", then upper-case it").ToList();
        Assert.Equal(["trim", "then", "upper", "case", "it"], hyphen.Select(w => w.Text));
        Assert.Single(hyphen.Skip(1).Select(w => w.Clause).Distinct());
        Assert.All(hyphen, w => Assert.True(w.Matched));
        // A register breaks a clause: the same made-up word stands beside a cue or after the value.
        var before = Clauses("trim zorblax \"a b\"").ToList();
        var after = Clauses("trim \"a b\" zorblax").ToList();
        Assert.Equal(before[0].Clause, before[1].Clause);
        Assert.True(before[1].Matched);
        Assert.NotEqual(after[0].Clause, after[1].Clause);
        Assert.False(after[1].Matched);
        // Values are never read as words outside the registers, and always as raw words.
        var c = HygieneShared.Context;
        var analysis = c.Lexicon.Analyze(c.Reader.Read("uppercase \"zorblax quux\""));
        Assert.Equal(["uppercase"], analysis.Words.Select(w => w.Text));
        Assert.Equal(["uppercase", "zorblax", "quux"], analysis.RawWords);
    }

    /// <summary>
    /// A dated measurement (2026-12-23) of the lexicon Pass 2's training split gives: 1,575 words with values, 774
    /// outside them, 138 cue words, 634 frame words and 108 operation words. And by construction no definition fires
    /// on a training request: every word was seen, no operation word stands in an unmatched clause, and W0's heads are
    /// those training never leaves loose.
    /// </summary>
    [Fact]
    public void TheLexiconIsTrainingsOwnAndNoDefinitionFiresOnTraining()
    {
        var c = HygieneShared.Context;
        var lx = c.Lexicon;
        Assert.Equal(24_640, lx.TrainingRequests);
        Assert.Equal([469, 320, 133], Enumerable.Range(0, CueReader.Levels).Select(c.Table.Count));   // W0's table of OfTraining
        Assert.Equal((1_575, 774, 138, 634, 108), (lx.RawVocabulary.Count, lx.Vocabulary.Count, lx.CueVocabulary.Count, lx.FrameWords.Count, lx.OperationWords.Count));
        Assert.Empty(lx.OperationWords.Intersect(lx.FrameWords));
        Assert.Subset(lx.CueVocabulary.ToHashSet(), lx.OperationWords.ToHashSet());
        Assert.Contains("count", lx.OperationWords);
        Assert.Contains("the", lx.FrameWords);
        Assert.Subset(lx.CueVocabulary.ToHashSet(), lx.RoleHeads["text.trim"].ToHashSet());
        Assert.Contains("strip", lx.RoleHeads["text.trim"]);
        Assert.Contains("words", lx.RoleWords["text.word_count"]);
        int[] fires = new int[Rule3Detector.Definitions.Length];
        foreach (var reading in c.TrainingReadings)
        {
            var finding = c.Rule3.Read(reading);
            for (int d = 0; d < fires.Length; d++)
                if (finding.Fires(Rule3Detector.Definitions[d])) fires[d]++;
        }
        Assert.Equal(new int[Rule3Detector.Definitions.Length], fires);
    }

    [Fact]
    public void TheDefinitionsHaveOneShortNameEachInOrder()
    {
        Assert.Equal(["0", "i", "i'", "ii", "iii-a", "iii-b", "iii"], Rule3Detector.Definitions.Select(Rule3Detector.Name));
        Assert.Equal(Enum.GetValues<Rule3Definition>().Length, Rule3Detector.Definitions.Distinct().Count());
    }
}

[Trait("Brick", "W1A_Hygiene")]
public class Rule3DetectorTests
{
    private static Rule3Finding Read(string request)
    {
        var c = HygieneShared.Context;
        return c.Rule3.Read(c.Reader.Read(request));
    }

    private static string Fired(Rule3Finding f) =>
        string.Join(" ", Rule3Detector.Definitions.Where(f.Fires).Select(Rule3Detector.Name));

    [Fact]
    public void ASecondVerbTheCuesDontMatchFiresTheStructuralDefinitions()
    {
        // "count" leads the cue "count words: {obj}"; here it has no colon, so no cue explains it.
        var f = Read("trim \"a b\" then count the words");
        Assert.Equal(["count"], f.LooseHeads);
        Assert.Equal(["count"], f.ClauseOperationWords);
        Assert.Empty(f.UnseenOutside);
        Assert.Equal("0 i iii-a iii", Fired(f));      // i: the value's "b" is a word training's requests never hold
        Assert.Equal(["b"], f.UnseenWords);
    }

    [Fact]
    public void AnUnseenWordIsContentBesideACueAndFillerInAFrameClause()
    {
        var beside = Read("trim zorblax \"a b\"");
        Assert.Equal(["zorblax"], beside.UnseenOutside);
        Assert.Equal(["zorblax"], beside.UnseenContent);
        Assert.Equal("i i' ii", Fired(beside));
        var frame = Read("trim \"a b\" zorblax");
        Assert.Equal(["zorblax"], frame.UnseenOutside);
        Assert.Empty(frame.UnseenContent);
        Assert.Equal("i i'", Fired(frame));
        // Inside a value a word is read by (i) only.
        var value = Read("uppercase \"zorblax quux\"");
        Assert.Equal(["zorblax", "quux"], value.UnseenWords);
        Assert.Equal("i", Fired(value));
    }

    [Fact]
    public void AMisspelledOrInflectedCueWordIsACandidateUnknownVerb()
    {
        var misspelled = Read("trim \"a b\" then uppercse it");
        Assert.Equal(["uppercse"], misspelled.Variants);
        Assert.Empty(misspelled.LooseHeads);
        Assert.Equal("i i' iii-b iii", Fired(misspelled));
        var inflected = Read("lowercase \"a b\" after trimming it");
        Assert.Equal(["trimming"], inflected.Variants);
        Assert.Equal("i i' iii-b iii", Fired(inflected));
        var unknown = Read("trim \"a b\" and then shout it");     // unseen, but close to no cue word
        Assert.Equal(["shout"], unknown.UnseenOutside);
        Assert.Empty(unknown.Variants);
        Assert.Equal("i i'", Fired(unknown));
    }

    [Fact]
    public void Rule3TouchesPlansOnlyUnlessAskedToTouchReplies()
    {
        var fires = Read("trim \"a b\" then count the words");
        var quiet = Read("trim \"a b\", then upper-case it");
        const string plan = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.trim@1\",\"params\":{}}]}";
        const string reply = "{\"kind\":\"reply\",\"text\":\"which text?\"}";
        foreach (var d in new[] { Rule3Definition.Unexplained, Rule3Definition.ClauseOrVariant })
        {
            Assert.True(Rule3Policy.ShouldAsk(fires, d, Rule3Scope.PlansOnly, plan));
            Assert.False(Rule3Policy.ShouldAsk(fires, d, Rule3Scope.PlansOnly, reply));
            Assert.True(Rule3Policy.ShouldAsk(fires, d, Rule3Scope.PlansAndReplies, reply));
            Assert.True(Rule3Policy.ShouldAsk(fires, d, Rule3Scope.PlansAndReplies, plan));
            Assert.False(Rule3Policy.ShouldAsk(quiet, d, Rule3Scope.PlansOnly, plan));
            Assert.False(Rule3Policy.ShouldAsk(quiet, d, Rule3Scope.PlansAndReplies, reply));
        }
        Assert.False(Rule3Policy.Applies(Rule3Scope.PlansOnly, "not json"));
        Assert.False(Rule3Policy.Applies(Rule3Scope.PlansOnly, HostCapGuard.AskReply));
    }
}

[Trait("Brick", "W1A_Hygiene")]
public class MisrouteTests
{
    private static MisrouteLabel Label(string request, params string[] gold)
    {
        var c = HygieneShared.Context;
        return Misroutes.Classify(c.Data.Sources, c.Lexicon, c.Reader.Read(request), gold);
    }

    [Fact]
    public void EachLabelHoldsWhereItsDefinitionSays()
    {
        Assert.Equal(MisrouteLabel.Negation, Label("trim \"a b\" but don't uppercase it", "text.trim@1"));
        // "what is" cues math.eval and "what is ... in" cues json.get: neither is in the gold plan.
        Assert.Equal(MisrouteLabel.SpuriousCue, Label("what is the size of \"a b\" in characters", "text.length@1"));
        Assert.Equal(MisrouteLabel.MisspelledCueWord, Label("trim \"a b\" then uppercse it", "text.trim@1", "text.upper@1"));
        Assert.Equal(MisrouteLabel.InflectedCueWord, Label("lowercase \"a b\" after trimming it", "text.trim@1", "text.lower@1"));
        Assert.Equal(MisrouteLabel.UnknownCueSynonym, Label("trim \"a b\" then count the words", "text.trim@1", "text.word_count@1"));
        Assert.Equal(MisrouteLabel.UnknownCueSynonym, Label("trim \"a b\" and then shout it", "text.trim@1", "text.upper@1"));
        Assert.Equal(MisrouteLabel.Other, Label("uppercase \"a\" and trim \"b\"", "text.trim@1", "text.upper@1"));
    }

    [Fact]
    public void TheOrderDecidesBetweenLabelsThatBothHold()
    {
        // A negation comes first, even where a cue the gold plan lacks and a misspelled gold step hold as well.
        Assert.Equal(MisrouteLabel.Negation, Label("trim \"a b\" then uppercse it, never lowercase it", "text.trim@1", "text.upper@1"));
        Assert.Equal(MisrouteLabel.SpuriousCue, Label("trim \"a b\" then uppercse it, lowercase it", "text.trim@1", "text.upper@1"));
        // A spurious cue comes before a missed step.
        Assert.Equal(MisrouteLabel.SpuriousCue, Label("what is the size of \"a b\" in characters then uppercse it", "text.length@1", "text.upper@1"));
        // A negation word counts only with a cue word close behind it in its clause.
        Assert.Equal(MisrouteLabel.UnknownCueSynonym, Label("trim \"a b\" then count the words, no rush", "text.trim@1", "text.word_count@1"));
        Assert.Equal(6, Enum.GetValues<MisrouteLabel>().Select(Misroutes.Name).Distinct().Count());
    }
}

[Trait("Brick", "W1A_Hygiene")]
public class MeasurementTests
{
    private static string Lookup(ValidationReading v) =>
        string.Join("; ", v.Categories.Select(c => $"{c.Category} {c.Requests}/{c.Sure}/{c.RightPlans}/{c.RightReplies}/{c.WrongSure}"));

    private static string Fires(ValidationReading v) => string.Join("\n", Rule3Detector.Definitions.Select((d, i) =>
        Rule3Detector.Name(d) + ": " + string.Join(", ", v.Categories.Select(c =>
            $"{c.Category} {c.ByDefinition[i].All}/{c.ByDefinition[i].RightPlans}/{c.ByDefinition[i].RightReplies}/{c.ByDefinition[i].WrongSure}"))));

    /// <summary>
    /// A dated measurement (2026-12-23), pinned so that a change to a definition shows: per category, the lookup's
    /// requests / sure / right plans / right replies / sure but wrong (W0's figures), and each definition's fires on
    /// all / right plans / right replies / sure but wrong. Read against the bars in PR_NOTES.md: only definition 0
    /// stays under bar V (0 of 642 right plans); (i) to (iii) fire on half or more of them.
    /// </summary>
    [Fact]
    public void Pass2sValidationIsMeasuredAsPinned()
    {
        var v = HygieneMeasurement.Validation(HygieneShared.Context);
        Assert.Equal("P 1300/643/642/0/1; U 600/564/0/564/0; O 240/240/0/240/0; K 60/59/0/59/0", Lookup(v));
        Assert.Equal((24_640, 0, 0), (v.TrainingRequests, v.TrainingOverCap, v.OverCap));
        Assert.Equal("""
            0: P 0/0/0/0, U 23/0/23/0, O 0/0/0/0, K 0/0/0/0
            i: P 1300/642/0/1, U 600/0/564/0, O 240/0/240/0, K 60/0/59/0
            i': P 1300/642/0/1, U 600/0/564/0, O 240/0/240/0, K 60/0/59/0
            ii: P 1295/637/0/1, U 580/0/544/0, O 240/0/240/0, K 60/0/59/0
            iii-a: P 660/320/0/0, U 28/0/28/0, O 125/0/125/0, K 6/0/6/0
            iii-b: P 711/347/0/1, U 145/0/137/0, O 98/0/98/0, K 6/0/6/0
            iii: P 1090/536/0/1, U 156/0/148/0, O 175/0/175/0, K 12/0/12/0
            """, Fires(v));
        Assert.Equal([true, false, false, false, false, false, false],
                     Enumerable.Range(0, Rule3Detector.Definitions.Length).Select(d => Rule3Bars.MeetsV(v.Total(d).RightPlans, v.RightPlans)));
        string md = HygieneMeasurement.Rule3Markdown(v, null);
        Assert.Contains("| 0 | met (0 of 642) | not read | meets bar V; bar E not read (no external rows) |", md, StringComparison.Ordinal);
        Assert.Contains("| iii | missed (536 of 642) | not read | too broad for plans-only use |", md, StringComparison.Ordinal);
        Assert.Contains("not read (`DORYN_EXTERNAL_CSV` unset)", HygieneMeasurement.HostCapMarkdown(v, null), StringComparison.Ordinal);
    }

    [Fact]
    public void TheBarsReadAsFixedBeforeTheRun()
    {
        Assert.True(Rule3Bars.MeetsV(6, 642));
        Assert.False(Rule3Bars.MeetsV(7, 642));
        Assert.True(Rule3Bars.MeetsE(9, 10));
        Assert.False(Rule3Bars.MeetsE(8, 0));
        Assert.False(Rule3Bars.MeetsE(18, 11));
        Assert.Equal("safe but weak", Rule3Bars.Verdict(true, false));
        Assert.Equal("too broad for plans-only use", Rule3Bars.Verdict(false, true));
        Assert.Equal("a candidate for a later wave's plans-only route", Rule3Bars.Verdict(true, true));
    }

    /// <summary>
    /// The owner's external rows, only when DORYN_EXTERNAL_CSV names them (they are never in this repository; without
    /// them this test checks that the variable is unset and asserts no external number). With them: the counts the
    /// scratch harness read (550 plans, 505 legal, 45 of four steps as the owner's flags list them, 132 keys seen, 58
    /// sure, 40 right, the same 18 wrong rows), the labels, Rule 3's fires (a dated measurement, 2026-12-23) and a
    /// report that quotes no row.
    /// </summary>
    [Fact]
    public void TheExternalRowsReproduceTheScratchHarnessWhenTheyAreNamed()
    {
        string? path = PhPaths.ExternalCsv();
        if (path is null)
        {
            Assert.True(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(PhPaths.ExternalCsvVariable)));
            return;
        }
        var c = HygieneShared.Context;
        var rows = ExternalRows.Read(path);
        var x = HygieneMeasurement.External(c, rows);
        Assert.Equal(1_000, x.Rows);
        Assert.Equal("ask 300, decline 150, plan 550", string.Join(", ", x.Kinds.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key} {k.Value}")));
        Assert.Equal((0, 550, 505, 0, 0), (x.NotActionsPlans, x.Plans.Count, x.Legal.Count(), x.Longer.Count, x.OverCap));
        Assert.Equal(ExternalRows.FourStepPlans, x.FourStep);
        Assert.All(x.ConflictedKinds.Values, k => Assert.Equal(ExternalRow.Ask, k));
        Assert.DoesNotContain(x.Legal, p => x.ConflictedKinds.ContainsKey(p.Row.Id));
        var legal = x.Legal.ToList();
        Assert.Equal((132, 58, 40), (legal.Count(p => p.Seen), legal.Count(p => p.Found.Sure), legal.Count(p => p.Right)));
        Assert.Equal(ExternalRows.WrongSureRows, x.WrongIds);
        Assert.Equal([93], legal.Where(p => p.Wrong && p.LookupActions is null).Select(p => p.Row.Id));
        string Ids(MisrouteLabel l) => string.Join(",", x.Labels.Where(kv => kv.Value == l).Select(kv => kv.Key).Order());
        Assert.Equal(("", "93", "81,625,796,808", "29,279", "17,40,209,213,514,641,652,710,786,965,983", ""),
                     (Ids(MisrouteLabel.Negation), Ids(MisrouteLabel.SpuriousCue), Ids(MisrouteLabel.MisspelledCueWord),
                      Ids(MisrouteLabel.InflectedCueWord), Ids(MisrouteLabel.UnknownCueSynonym), Ids(MisrouteLabel.Other)));
        // Per definition: fires on the 505 / on the 40 right / on the 18 wrong / on the 17 wrong whose answer acts.
        var right = legal.Where(p => p.Right).ToList();
        var wrong = legal.Where(p => p.Wrong).ToList();
        Assert.Equal("0 240/18/13/13; i 468/39/18/17; i' 344/24/10/10; ii 220/19/7/7; iii-a 319/18/13/13; iii-b 93/1/7/7; iii 340/19/17/17",
            string.Join("; ", Rule3Detector.Definitions.Select(d => Rule3Detector.Name(d) + " " + string.Join("/",
                legal.Count(p => p.Finding.Fires(d)), right.Count(p => p.Finding.Fires(d)), wrong.Count(p => p.Finding.Fires(d)),
                wrong.Count(p => p.LookupActions is not null && p.Finding.Fires(d))))));
        // The reports carry numbers and labels only: no row's request or answer, and not one double quote.
        var v = HygieneMeasurement.Validation(c);
        foreach (string md in new[] { HygieneMeasurement.ExternalMarkdown(x), HygieneMeasurement.Rule3Markdown(v, x), HygieneMeasurement.HostCapMarkdown(v, x) })
        {
            Assert.DoesNotContain("\"", md, StringComparison.Ordinal);
            foreach (var row in rows)
            {
                Assert.DoesNotContain(row.Request, md, StringComparison.Ordinal);
                if (row.Answer.Length > 0) Assert.DoesNotContain(row.Answer, md, StringComparison.Ordinal);
            }
        }
    }
}
