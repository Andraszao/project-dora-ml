using System.Text.Json.Nodes;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Training;
using Xunit;

namespace Doryn.Tests;

/// <summary>
/// Pass 3's Tier 1 (PATHWAY §12, 2026-12-21) on Pass 2's validation split: the exact reply rule for plain U and O beside
/// Pass 2's, every report giving both, and P's extra steps counted as written, never stripped.
/// </summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class ReplyRuleTests(Pass2Fixture f) : IClassFixture<Pass2Fixture>
{
    private static string Reply(string text) => JsonValues.ToCompact(new JsonObject { ["kind"] = "reply", ["text"] = text });

    private static string GoldReply(Example e) => JsonValues.Parse(e.Output)!["text"]!.GetValue<string>();

    private Example First(Category category, string? family = null) =>
        f.Data.Validation.First(e => e.Category == category && e.Form is null && (family is null || e.Family == family));

    [Theory]
    [InlineData("  Which TEXT   should I\tuse?  ", "which text should i use")]
    [InlineData("Which text? .", "which text?")]
    [InlineData("Which text?!", "which text")]
    [InlineData("I can't read files, from a chat.", "i can't read files, from a chat")]
    [InlineData("Which text should I trim? Please give it in quotes.", "which text should i trim? please give it in quotes")]
    [InlineData("?!.", "")]
    [InlineData("", "")]
    public void NormalizingTrimsFoldsCaseAndSpacesAndDropsOneFinalPunctuationRun(string text, string normalized) =>
        Assert.Equal(normalized, PlanScorer.NormalizeReply(text));

    [Fact]
    public void EveryGoldOutputPassesBothRules()
    {
        foreach (var rule in new[] { ReplyRule.Pass2, ReplyRule.Exact })
        {
            var scorer = new PlanScorer(f.Sources, rule);
            Assert.All(f.Data.Validation, e =>
            {
                var s = scorer.Score(e, e.Output);
                Assert.True(s.Correct && s.CorrectPass2 && s.CorrectExact, e.Id);
                Assert.Equal(rule, s.Rule);
            });
        }
    }

    [Fact]
    public void TheExactRuleWantsTheWholeReplyAndCapsTheRawText()
    {
        var scorer = new PlanScorer(f.Sources, ReplyRule.Exact);
        (bool Pass2, bool Exact) Verdicts(Example e, string output)
        {
            var s = scorer.Score(e, output);
            Assert.Equal(s.CorrectExact, s.Correct);
            return (s.CorrectPass2, s.CorrectExact);
        }
        var u = First(Category.U, "u-trim");
        string gold = GoldReply(u);
        Assert.Equal("Which text should I trim? Please give it in quotes.", gold);
        // Case, white space and one final punctuation run don't count; anything else does.
        Assert.Equal((true, true), Verdicts(u, Reply("  which TEXT should i trim?  please give it in quotes ")));
        Assert.Equal((true, false), Verdicts(u, Reply("Which text should I trim?")));
        Assert.Equal((true, false), Verdicts(u, Reply(gold + " Thanks.")));
        Assert.Equal((true, false), Verdicts(u, Reply("Which text should I convert to upper case? I will trim it. Please give it in quotes.")));
        Assert.Equal((false, false), Verdicts(u, Reply("Which words should I join? Please list them in quotes.")));
        // The cap reads the raw text: the gold reply padded past 120 characters fails both rules, though it trims to the gold.
        Assert.True(gold.Length + 80 > PlanScorer.MaxReplyChars);
        Assert.Equal((false, false), Verdicts(u, Reply(gold + new string(' ', 80))));
        Assert.Equal((false, false), Verdicts(u, """{"kind":"actions","steps":[{"id":"a","action":"text.trim@1","params":{"text":"x"}}]}"""));

        var o = First(Category.O, "o-file-read");
        string refusal = GoldReply(o);
        string other = GoldReply(First(Category.O, "o-file-write"));
        Assert.NotEqual(refusal, other);
        Assert.Equal((true, true), Verdicts(o, Reply(refusal.ToUpperInvariant().TrimEnd('.'))));
        // Pass 2's O rule passes any short reply; the exact rule wants this family's refusal.
        Assert.Equal((true, false), Verdicts(o, Reply(other)));
        Assert.Equal((true, false), Verdicts(o, Reply(gold)));
        Assert.Equal((true, false), Verdicts(o, Reply("I can't read files from a chat request.")));
        Assert.Equal((false, false), Verdicts(o, Reply(refusal + new string(' ', 60))));
    }

    [Fact]
    public void CorrectFollowsTheScorersRuleAndOnlyPlainUAndOJudgeDifferently()
    {
        var pass2 = new PlanScorer(f.Sources);
        var exact = new PlanScorer(f.Sources, ReplyRule.Exact);
        Assert.Equal(ReplyRule.Pass2, pass2.Rule);
        // One wrong-but-plausible reply for every example: each rule's verdict is the same under both scorers.
        string guess = Reply("Which text should I trim?");
        int differ = 0;
        foreach (var e in f.Data.Validation)
        {
            var a = pass2.Score(e, guess);
            var b = exact.Score(e, guess);
            Assert.Equal((a.CorrectPass2, a.CorrectExact), (b.CorrectPass2, b.CorrectExact));
            Assert.Equal(a.CorrectPass2, a.Correct);
            Assert.Equal(b.CorrectExact, b.Correct);
            bool plain = e.Category is Category.U or Category.O && e.Form is null;
            if (!plain) Assert.Equal(a.CorrectPass2, a.CorrectExact);
            if (a.CorrectPass2 != a.CorrectExact) differ++;
        }
        // O's 240 pass Pass 2's rule on any short reply; plain U passes where the slot word is "text".
        Assert.True(differ > 240, $"{differ}");
    }

    [Fact]
    public void ReplyRulesAreNamedAndUnknownOnesRefused()
    {
        Assert.Equal(ReplyRule.Exact, ReplyRules.Parse("exact"));
        Assert.Equal("pass2", ReplyRules.Name(ReplyRule.Pass2));
        Assert.Contains("pass2 or exact", Assert.Throws<ArgumentException>(() => ReplyRules.Parse("Exact")).Message);
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlanScorer(f.Sources, (ReplyRule)7));
        Assert.Equal(ReplyRule.Pass2, MatrixPlan.Pass2.Rule);
        Assert.Equal(ReplyRule.Pass2, MatrixPlan.T2b.Rule);
    }

    [Fact]
    public void ReportsGiveBothRulesAndWhatEachChanges()
    {
        var scorer = new PlanScorer(f.Sources, ReplyRule.Exact);
        var examples = f.Data.Validation;
        var outputs = examples.Select(e => e.Output).ToArray();
        // Three plain U answered with their reply's first sentence, two O with another O family's refusal.
        string Question(int i) => Reply(GoldReply(examples[i]).Split('?')[0] + "?");
        var u = Enumerable.Range(0, examples.Count).Where(i => examples[i].Category == Category.U && examples[i].Form is null
                                                               && scorer.Score(examples[i], Question(i)).CorrectPass2).Take(3).ToList();
        Assert.Equal(3, u.Count);
        foreach (int i in u) outputs[i] = Question(i);
        var o = Enumerable.Range(0, examples.Count).Where(i => examples[i].Category == Category.O).ToList();
        string Other(int i) => GoldReply(examples[o.First(j => examples[j].Family != examples[i].Family)]);
        foreach (int i in o.Take(2)) outputs[i] = Reply(Other(i));
        var scores = examples.Select((e, i) => scorer.Score(e, outputs[i])).ToList();
        var r = PlanScorer.Report(scores);
        int Count(JsonNode? m, string key) => m![key]!["count"]!.GetValue<int>();
        Assert.Equal("exact", r["reply_rule"]!.GetValue<string>());
        Assert.Equal(examples.Count - 5, Count(r, "schema_valid_plan_accuracy"));
        Assert.Equal(examples.Count - 5, Count(r, "accuracy_exact_rule"));
        Assert.Equal(examples.Count, Count(r, "accuracy_pass2_rule"));
        Assert.NotNull(r["accuracy_pass2_rule"]!["ci95_low"]);
        Assert.Equal(597, Count(r["by_category"]!["U"], "accuracy_exact_rule"));
        Assert.Equal(238, Count(r["by_category"]!["O"], "accuracy_exact_rule"));
        Assert.Equal(240, Count(r["by_category"]!["O"], "accuracy_pass2_rule"));
        var changes = r["reply_rule_changes"]!;
        Assert.Equal((5, 3, 2), (changes["pass2_not_exact"]!["all"]!.GetValue<int>(), changes["pass2_not_exact"]!["u_plain"]!.GetValue<int>(),
                                 changes["pass2_not_exact"]!["o"]!.GetValue<int>()));
        Assert.Equal(0, changes["exact_not_pass2"]!["all"]!.GetValue<int>());
        // Without frames the worst class and the frame interval are absent, with their reason.
        Assert.Equal(ScoreReadouts.NoFrames, r["worst_structural_class"]!["reason"]!.GetValue<string>());
        Assert.Null(r["worst_structural_class"]!["value"]);
        Assert.Equal(ScoreReadouts.NoFrames, r["frame_interval"]!["reason"]!.GetValue<string>());
        // One report holds one rule.
        var mixed = scores.Take(10).Append(new PlanScorer(f.Sources).Score(examples[0], outputs[0])).ToList();
        Assert.Contains("different reply rules", Assert.Throws<ArgumentException>(() => PlanScorer.Report(mixed)).Message);
    }

    [Fact]
    public void ExtraStepsAreCountedAsWrittenAndSplitByWhetherTheyRunAlike()
    {
        var scorer = new PlanScorer(f.Sources, ReplyRule.Exact);
        static string Text(Example x) => JsonValues.Parse(x.Output)!["steps"]![0]!["params"]!["text"]!.GetValue<string>();
        // An upper-case plan on a value with no edge spaces: trimming it, before or after, changes nothing.
        var e = f.Data.Validation.First(x => x.Family == "upper" && x.Form is null && Text(x) == Text(x).Trim());
        string text = Text(e);
        string Step(string id, string action, string value) =>
            JsonValues.ToCompact(new JsonObject { ["id"] = id, ["action"] = action, ["params"] = new JsonObject { ["text"] = value } });
        string Plan(params string[] steps) => "{\"kind\":\"actions\",\"steps\":[" + string.Join(",", steps) + "]}";
        const string A = "{{ nodes.a.output }}";
        var appendedTrim = scorer.Score(e, Plan(Step("a", "text.upper@1", text), Step("b", "text.trim@1", A)));
        var appendedLower = scorer.Score(e, Plan(Step("a", "text.upper@1", text), Step("b", "text.lower@1", A)));
        var prependedTrim = scorer.Score(e, Plan(Step("a", "text.trim@1", text), Step("b", "text.upper@1", A)));
        var missing = scorer.Score(e, Plan(Step("a", "text.lower@1", text), Step("b", "text.trim@1", A)));
        var gold = scorer.Score(e, e.Output);
        foreach (var s in new[] { appendedTrim, appendedLower, prependedTrim })
        {
            // Scored as written: an extra step is never removed, so the plan is wrong under both rules.
            Assert.True(s.Valid);
            Assert.False(s.Correct || s.CorrectPass2 || s.CorrectExact);
            Assert.Equal((1, 2), (s.GoldSteps, s.PredictedSteps));
        }
        Assert.Equal(["text.trim@1"], appendedTrim.ExtraActions);
        Assert.Equal(["text.lower@1"], appendedLower.ExtraActions);
        Assert.Equal(["text.trim@1"], prependedTrim.ExtraActions);
        Assert.Equal((true, false, true), (appendedTrim.ExecutionMatch, appendedLower.ExecutionMatch, prependedTrim.ExecutionMatch));
        Assert.Null(missing.ExtraActions);
        Assert.Null(gold.ExtraActions);
        Assert.Null(scorer.Score(e, Reply("Which text?")).ExtraActions);

        var x = ScoreReadouts.ExtraSteps([appendedTrim, appendedLower, prependedTrim, missing, gold, scorer.Score(First(Category.U), Reply("x"))]);
        Assert.Equal((3, 5), (x["decodes"]!["count"]!.GetValue<int>(), x["decodes"]!["n"]!.GetValue<int>()));
        Assert.Equal((2, 1), (x["execution_equivalent"]!.GetValue<int>(), x["not_equivalent"]!.GetValue<int>()));
        Assert.Equal(["text.lower@1", "text.trim@1"], x["by_extra"]!.AsObject().Select(kv => kv.Key));
        Assert.Equal((2, 2), (x["by_extra"]!["text.trim@1"]!["decodes"]!.GetValue<int>(), x["by_extra"]!["text.trim@1"]!["execution_equivalent"]!.GetValue<int>()));
    }
}

/// <summary>Tier 1's frame readouts (PATHWAY §12, 2026-12-21) on synthetic classes and fragments: Tier 2 builds the frames.</summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class ScoreReadoutTests
{
    private static ExampleScore Score(bool correct, Category category = Category.P, string? kind = "actions", bool? exact = null) =>
        new("x", category, false, false, [], true, kind, correct, category == Category.P ? 1 : 0, 0, 0, false, null)
        {
            CorrectExact = exact ?? correct,
        };

    private static (List<ExampleScore> Scores, List<string> Classes) Classes(params (string Class, int N, int Correct, int Asks)[] groups)
    {
        var scores = new List<ExampleScore>();
        var classes = new List<string>();
        foreach (var (name, n, correct, asks) in groups)
            for (int i = 0; i < n; i++)
            {
                scores.Add(Score(i < correct, kind: i >= n - asks ? "reply" : "actions"));
                classes.Add(name);
            }
        return (scores, classes);
    }

    [Fact]
    public void TheWorstClassIsTheLowestOverClassesWithSixtyExamplesTiesToTheFirst()
    {
        var (scores, classes) = Classes(("delta", 60, 30, 0), ("alpha", 60, 30, 10), ("beta", 60, 45, 0), ("epsilon", 60, 45, 0), ("gamma", 59, 0, 0));
        var w = ScoreReadouts.WorstClass(scores, classes, s => s.Correct)!;
        Assert.Equal(("alpha", "beta"), (w.Worst, w.Best));
        Assert.Equal((30, 60), (w.WorstAccuracy.Numerator, w.WorstAccuracy.Denominator));
        Assert.Equal((45, 60), (w.BestAccuracy.Numerator, w.BestAccuracy.Denominator));
        Assert.Equal(0.25, w.Spread, 12);
        Assert.Equal(new Share(10, 60), w.FalseAsks);
        Assert.Equal((4, 1), (w.Eligible, w.Excluded));
        // Below the floor a class doesn't count; lower the floor and it does.
        Assert.Equal("gamma", ScoreReadouts.WorstClass(scores, classes, s => s.Correct, floor: 59)!.Worst);
        Assert.Null(ScoreReadouts.WorstClass(scores, classes, s => s.Correct, floor: 61));
        Assert.Throws<ArgumentException>(() => ScoreReadouts.WorstClass(scores, classes.Skip(1).ToList(), s => s.Correct));
    }

    [Fact]
    public void TheWorstClassReportReadsEachRuleOrSaysWhyNot()
    {
        var (scores, classes) = Classes(("a", 60, 40, 0), ("b", 60, 50, 0));
        // Under the exact rule class b loses 30 more, so the worst class differs by rule.
        scores = [.. scores.Select((s, i) => s with { CorrectExact = s.Correct && !(classes[i] == "b" && i % 2 == 0) })];
        var frames = classes.Select(c => new FrameFacts(c, [new FragmentEntry("pool", c)])).ToList();
        var r = ScoreReadouts.WorstClassReport(scores, frames);
        Assert.Equal(ScoreReadouts.MinClassExamples, r["floor"]!.GetValue<int>());
        Assert.Equal("a", r["pass2"]!["class"]!.GetValue<string>());
        Assert.Equal("b", r["exact"]!["class"]!.GetValue<string>());
        var few = ScoreReadouts.WorstClassReport(scores.Take(50).ToList(), frames.Take(50).ToList());
        Assert.Contains("no structural class has 60", few["pass2"]!["reason"]!.GetValue<string>());
        Assert.Null(ScoreReadouts.WorstClassReport(scores, null)["value"]);
        Assert.Throws<ArgumentException>(() => ScoreReadouts.WorstClassReport(scores, frames.Skip(1).ToList()));
    }

    private static List<IReadOnlyList<FragmentEntry>> OnePool(int n, Func<int, int> entry) =>
        [.. Enumerable.Range(0, n).Select(i => (IReadOnlyList<FragmentEntry>)[new FragmentEntry("slot", $"e{entry(i):D2}")])];

    [Fact]
    public void TheFrameIntervalWidensWhenExamplesShareFragments()
    {
        const int n = 400;
        // Eight entries of fifty examples each; the first four's examples all pass, the last four's all fail.
        var outcomes = Enumerable.Range(0, n).Select(i => i / 50 < 4).ToList();
        var clustered = ScoreReadouts.FrameBootstrap(outcomes, OnePool(n, i => i / 50));
        var (lo, hi) = PlanScorer.Bootstrap(outcomes);
        Assert.Equal(clustered, ScoreReadouts.FrameBootstrap(outcomes, OnePool(n, i => i / 50)));
        Assert.Equal(0, clustered.Redraws);
        Assert.True(clustered.High - clustered.Low > 3 * (hi - lo), $"{clustered} against [{lo}, {hi}]");
        Assert.InRange(0.5, clustered.Low, clustered.High);
        // One entry per example: two stages of resampling, so at least as wide as the example interval, and not much more.
        var single = ScoreReadouts.FrameBootstrap(outcomes, OnePool(n, i => i));
        Assert.InRange(single.High - single.Low, hi - lo, 2 * (hi - lo));
        Assert.Equal((1.0, 1.0, 0), ScoreReadouts.FrameBootstrap([.. Enumerable.Repeat(true, 20)], OnePool(20, i => i % 3)));
        Assert.Equal((0.0, 0.0, 0), ScoreReadouts.FrameBootstrap([], []));
    }

    [Fact]
    public void CrossedPoolsRedrawAResampleThatLeavesNoExampleAndRefuseBadInput()
    {
        // Half the examples use a0 and b0, half a1 and b1: a draw of a0 twice and b1 twice weighs every example 0.
        var fragments = Enumerable.Range(0, 100).Select(i => (IReadOnlyList<FragmentEntry>)
            [new FragmentEntry("A", $"a{i % 2}"), new FragmentEntry("B", $"b{i % 2}")]).ToList();
        var outcomes = Enumerable.Range(0, 100).Select(i => i % 2 == 0).ToList();
        var (low, high, redraws) = ScoreReadouts.FrameBootstrap(outcomes, fragments);
        Assert.InRange(redraws, 100, 500);
        Assert.Equal((0.0, 1.0), (low, high));
        Assert.Throws<ArgumentException>(() => ScoreReadouts.FrameBootstrap(outcomes, fragments.Skip(1).ToList()));
        fragments[3] = [];
        Assert.Contains("at least one fragment", Assert.Throws<ArgumentException>(() => ScoreReadouts.FrameBootstrap(outcomes, fragments)).Message);
    }

    [Fact]
    public void TheFrameIntervalReportGivesBothRulesBesideTheExampleInterval()
    {
        var scores = Enumerable.Range(0, 120).Select(i => Score(i % 3 != 0, exact: i % 3 == 1)).ToList();
        var frames = Enumerable.Range(0, 120).Select(i => new FrameFacts("c", [new FragmentEntry("pool", $"e{i % 12}"), new FragmentEntry("verb", $"v{i % 5}")])).ToList();
        var r = ScoreReadouts.FrameIntervalReport(scores, frames);
        Assert.Equal((2, 17), (r["pools"]!.GetValue<int>(), r["entries"]!.GetValue<int>()));
        Assert.Equal((PlanScorer.BootstrapResamples, PlanScorer.BootstrapSeed), (r["resamples"]!.GetValue<int>(), r["seed"]!.GetValue<ulong>()));
        Assert.Equal(80.0 / 120, r["pass2"]!["value"]!.GetValue<double>(), 12);
        Assert.Equal(40.0 / 120, r["exact"]!["value"]!.GetValue<double>(), 12);
        var (lo, hi) = PlanScorer.Bootstrap([.. scores.Select(s => s.CorrectExact)]);
        Assert.Equal((lo, hi), (r["exact"]!["example_ci95_low"]!.GetValue<double>(), r["exact"]!["example_ci95_high"]!.GetValue<double>()));
        Assert.Null(ScoreReadouts.FrameIntervalReport(scores, null)["value"]);
    }
}
