using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.PostHorizon.W0_Seam;
using Doryn.Tensors;
using Doryn.Training;
using Xunit;

namespace Doryn.PostHorizon.W1E_View2AndEval;

/// <summary>Pass3SplitAuditor: each check clean on Pass 2's training against validation, and each catching a planted leak.</summary>
[Trait("Brick", "W1E_View2AndEval")]
public class Pass3SplitAuditorTests
{
    [Fact]
    public void Pass2ValidationSharesNothingWithTraining()
    {
        var o = Pass3SplitAuditor.Overlap(W1E.Data.Train, W1E.Data.Validation);
        Assert.Equal(W1E.Data.Train.Count, o.Train);
        Assert.Equal(W1E.Data.Validation.Count, o.Held);
        Assert.Equal(0, o.Ids);
        Assert.Equal(0, o.Prompts);
        Assert.Equal(0, o.Grams);
        Assert.Equal(0, o.Values);
    }

    /// <summary>A held set of 40 validation examples with one training example leaked in a given way.</summary>
    private static SplitOverlap Leaked(Func<Example, Example, Example> leak)
    {
        var held = W1E.ValidationP.Take(40).ToList();
        var train = W1E.Data.Train.Where(e => e.Category == Category.P && e.AuditedValues.Any()).Skip(500).First();
        int at = held.FindIndex(7, e => e.AuditedValues.Any());
        held[at] = leak(held[at], train);
        return Pass3SplitAuditor.Overlap(W1E.Data.Train, held);
    }

    [Fact]
    public void ALeakedIdIsCaught() => Assert.Equal(1, Leaked((h, t) => h with { Id = t.Id }).Ids);

    [Fact]
    public void ALeakedPromptIsCaughtThroughCaseAndSpacing()
    {
        var o = Leaked((h, t) => t with { Id = h.Id, Request = "  " + t.Request.ToUpperInvariant().Replace(" ", "   ", StringComparison.Ordinal) });
        Assert.Equal(1, o.Prompts);
        Assert.Equal(0, o.Ids);
    }

    [Fact]
    public void ALeakedTemplateIsCaughtWithFreshValues()
    {
        var train = W1E.Data.Train.First(e => e.Category == Category.P && e.Values.Count == 1 && e.Values[0].Slot == "text");
        var v = train.Values[0];
        string fresh = "\"zzq qqz\"";
        string request = train.Request[..v.Start] + fresh + train.Request[(v.Start + v.Length)..];
        var copy = train with { Id = "held-1", Request = request, Values = [v with { Text = fresh, Length = fresh.Length }] };
        var o = Pass3SplitAuditor.Overlap(W1E.Data.Train, [copy]);
        Assert.Equal(1, o.Templates);
        Assert.Equal(Pass3SplitAuditor.Template(train), Pass3SplitAuditor.Template(copy));
    }

    [Fact]
    public void ALeakedFourGramIsCaught()
    {
        var o = Leaked((h, t) =>
        {
            return h with { Request = h.Request + " " + string.Join(' ', OverlapAudit.Tokens(t.Request).Take(OverlapAudit.RequestN)) };
        });
        Assert.Equal(1, o.Grams);
    }

    [Fact]
    public void ALeakedValueIsCaught()
    {
        var o = Leaked((h, t) =>
        {
            var mine = h.AuditedValues.First();
            string theirs = t.AuditedValues.First().Text;
            return h with { Values = [.. h.Values.Select(v => v == mine ? v with { Text = theirs } : v)] };
        });
        Assert.Equal(1, o.Values);
        Assert.Equal(0, o.Ids);
    }

    [Fact]
    public void RenamingRegistersAndShufflingDeclarationsChangeNoVerdictOrKey()
    {
        var reader = CueReader.For(W1E.Data.Sources);
        var guards = new PlanGuards(W1E.Data.Sources.Roles, W1E.Data.Sources.Families, W1E.Registry);
        var cases = W1E.ValidationP.Where((_, i) => i % 3 == 0).Select(e => (View2Extractor.Of(e.Request), W1E.Gold(e))).ToList();
        var report = Pass3SplitAuditor.Renaming(cases, v => string.Join(" || ", View2Lookup.Read(reader, guards, v.Request, v).Keys), W1E.Registry, 11, 3);
        Assert.True(report.Clean, report.ToString());
        Assert.Equal(cases.Count * 3, report.Renamings);
        var raw = Pass3SplitAuditor.Renaming(cases, v => v.Text, W1E.Registry, 11, 3);
        Assert.True(raw.KeyChanges > 0);
        var bad = cases.Select(c => (c.Item1, c.Item2.Replace("inputs.arg0 ", "inputs.arg9 ", StringComparison.Ordinal))).Take(50).ToList();
        Assert.True(Pass3SplitAuditor.Renaming(bad, Pass3SplitAuditor.TypedKey, W1E.Registry, 11, 3).Clean);
    }

    [Fact]
    public void ARenamingTheVerifierWouldNoticeIsNoticed()
    {
        var e = W1E.ValidationP.First(x => View2Extractor.Of(x.Request).Registers.Count >= 2);
        var view = View2Extractor.Of(e.Request);
        int[] map = [.. Enumerable.Range(0, view.Registers.Count).Reverse()];
        var renamed = Pass3SplitAuditor.Rename(view, map);
        Assert.Equal(e.Request, renamed.Restore());
        Assert.NotEqual(view.Text, renamed.Text);
        Assert.Equal(Pass3SplitAuditor.TypedKey(view), Pass3SplitAuditor.TypedKey(renamed));
        Assert.True(SMatrixPlanVerifier.Verify(Pass3SplitAuditor.RenamePlan(W1E.Gold(e), map), SMatrixPlanVerifier.Declare(renamed), W1E.Registry).Ok);
        var halfRenamed = SMatrixPlanVerifier.Verify(W1E.Gold(e), SMatrixPlanVerifier.Declare(renamed), W1E.Registry);
        bool sameTypes = view.Registers.All(r => r.Type == renamed.Registers.Single(x => x.Index == r.Index).Type && r.IsList == renamed.Registers.Single(x => x.Index == r.Index).IsList);
        if (!sameTypes) Assert.False(halfRenamed.Ok);
    }

    [Fact]
    public void ChernoffIsOneForOneDistributionAndZeroForDisjointOnes()
    {
        var p = new Dictionary<string, int> { ["a"] = 2, ["b"] = 6 };
        Assert.Equal(1.0, Pass3SplitAuditor.Chernoff(p, new Dictionary<string, int> { ["a"] = 1, ["b"] = 3 }, 0.5), 12);
        Assert.Equal(0.0, Pass3SplitAuditor.Chernoff(p, new Dictionary<string, int> { ["c"] = 4 }, 0.1), 12);
        var q = new Dictionary<string, int> { ["a"] = 1, ["c"] = 1 };
        Assert.Equal(Math.Pow(0.25, 0.5) * Math.Pow(0.5, 0.5), Pass3SplitAuditor.Chernoff(p, q, 0.5), 12);
        Assert.Equal(Math.Pow(0.25, 0.1) * Math.Pow(0.5, 0.9), Pass3SplitAuditor.Chernoff(p, q, 0.1), 12);
        Assert.NotEqual(Pass3SplitAuditor.Chernoff(p, q, 0.1), Pass3SplitAuditor.Chernoff(q, p, 0.1));
        Assert.Equal(0.5, Pass3SplitAuditor.AtomAlpha);
        Assert.Equal(0.1, Pass3SplitAuditor.CompoundAlpha);
    }

    [Fact]
    public void AtomsAndCompoundsOfAPlanAndAReply()
    {
        var replies = ReplyInventory.Of(W1E.Data.Sources);
        string plan = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"math.sum@1\",\"params\":{\"values\":\"{{ inputs.arg0 }}\"}},"
                    + "{\"id\":\"b\",\"action\":\"text.concat@1\",\"params\":{\"parts\":[\"{{ inputs.arg1 }}\",\"{{ nodes.a.output.value }}\"]}}]}";
        var (atoms, compounds) = Pass3SplitAuditor.Structure(plan, replies);
        Assert.Equal(["act:math.sum@1", "act:text.concat@1", "param:math.sum@1.values=register", "param:text.concat@1.parts=[register,step]"], atoms);
        Assert.Equal(["chain:math.sum@1(values=register)>text.concat@1(parts=[register,step])", "pair:math.sum@1>text.concat@1",
                      "step:math.sum@1(values=register)", "step:text.concat@1(parts=[register,step])"], compounds);
        var k = replies.Entries.First(x => x.Template);
        string reply = JsonValues.ToCompact(new JsonObject { ["kind"] = "reply", ["text"] = replies.Write(k.Id, k.Pairs[0].First, k.Pairs[0].Second) });
        var (ra, rc) = Pass3SplitAuditor.Structure(reply, replies);
        Assert.Contains($"reply:{k.Id}", ra);
        Assert.Contains($"fill:{k.Pairs[0].First}", ra);
        Assert.Single(rc);
    }

    [Fact]
    public void Pass2ValidationHasNoCompoundTrainingLacks()
    {
        var replies = ReplyInventory.Of(W1E.Data.Sources);
        var train = W1E.Data.Train.Select(e => W1E.Data.InView(e, 1).Output).ToList();
        var held = W1E.Data.Validation.Select(e => W1E.Data.InView(e, 1).Output).ToList();
        var d = Pass3SplitAuditor.Dbca(train, held, replies);
        Assert.InRange(d.AtomDivergence, 0, 0.1);
        Assert.InRange(d.CompoundDivergence, 0, 0.1);
        Assert.Equal(0, d.HeldCompoundKindsUnseen);
        var sums = W1E.Data.Validation.Where(e => e.Category == Category.P && e.Family.Contains("sum", StringComparison.Ordinal)).Select(e => W1E.Data.InView(e, 1).Output).ToList();
        var noSums = train.Where(o => !o.Contains("math.sum", StringComparison.Ordinal)).ToList();
        var split = Pass3SplitAuditor.Dbca(noSums, sums, replies);
        Assert.Equal(sums.Count, split.HeldExamplesWithUnseenCompound);
        Assert.True(split.CompoundDivergence > 10 * d.CompoundDivergence);
        Assert.True(split.AtomDivergence > d.AtomDivergence);
    }

    [Fact]
    public void DivergenceIsTrainingAgainstHeldWithEachAlpha()
    {
        var replies = ReplyInventory.Of(W1E.Data.Sources);
        string One(string action) => "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"" + action + "\",\"params\":{\"text\":\"{{ inputs.arg0 }}\"}}]}";
        string Two(string first, string second) => "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"" + first + "\",\"params\":{\"text\":\"{{ inputs.arg0 }}\"}},"
            + "{\"id\":\"b\",\"action\":\"" + second + "\",\"params\":{\"text\":\"{{ nodes.a.output }}\"}}]}";
        string[] train = [One("text.upper@1"), One("text.upper@1"), One("text.upper@1"), Two("text.upper@1", "text.lower@1")];
        string[] held = [One("text.lower@1"), Two("text.lower@1", "text.upper@1"), Two("text.upper@1", "text.lower@1")];
        var d = Pass3SplitAuditor.Dbca(train, held, replies);
        Dictionary<string, int> Count(IEnumerable<string> outputs, bool atoms)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string o in outputs)
                foreach (string x in atoms ? Pass3SplitAuditor.Structure(o, replies).Atoms : Pass3SplitAuditor.Structure(o, replies).Compounds)
                    counts[x] = counts.GetValueOrDefault(x) + 1;
            return counts;
        }
        Assert.Equal(1 - Pass3SplitAuditor.Chernoff(Count(train, true), Count(held, true), 0.5), d.AtomDivergence, 12);
        Assert.Equal(1 - Pass3SplitAuditor.Chernoff(Count(train, false), Count(held, false), 0.1), d.CompoundDivergence, 12);
        Assert.NotEqual(1 - Pass3SplitAuditor.Chernoff(Count(held, false), Count(train, false), 0.1), d.CompoundDivergence, 6);
        Assert.Equal(2, d.HeldExamplesWithUnseenCompound);
        Assert.Equal((4, 3), (d.Train, d.Held));
    }

    [Fact]
    public void AnUnseenCueAuditFindsAHeldWordInTraining()
    {
        string[] train = ["split the note on commas", "make it loud please", "count the words"];
        string[] held = ["shatter the note on commas", "Shatter it, please"];
        var clean = Pass3SplitAuditor.UnseenCues(train, held, ["shatter"]);
        Assert.True(clean.Clean);
        Assert.Equal(2, clean.HeldWithHeldWord);
        var leak = Pass3SplitAuditor.UnseenCues([.. train, "then SHATTER it"], held, ["shatter"]);
        Assert.False(leak.Clean);
        Assert.Equal(["shatter"], leak.LeakedWords);
        var partial = Pass3SplitAuditor.UnseenCues(train, [.. held, "split it on dashes"], ["shatter"]);
        Assert.False(partial.Clean);
    }

    [Fact]
    public void FrameTokensLeaveValuesOut()
    {
        var e = W1E.ValidationP.First(x => x.Values.Any(v => v.Slot == "text"));
        var frame = Pass3SplitAuditor.FrameTokens(e);
        var value = e.Values.First(v => v.Slot == "text");
        foreach (string word in OverlapAudit.Tokens(value.Text).Where(w => !OverlapAudit.Tokens(Pass3SplitAuditor.Template(e)).Contains(w)))
            Assert.DoesNotContain(word, frame);
        Assert.NotEmpty(frame);
    }

    [Fact]
    public void EveryLexiconCueWordIsInTraining()
    {
        var use = Pass3SplitAuditor.CueWordUse(W1E.Data.Sources, W1E.Data.Train.Select(e => e.Request));
        Assert.True(use.Count > 50);
        Assert.All(use, kv => Assert.True(kv.Value > 0, kv.Key));
    }

    [Fact]
    public void APermutationIsOneAndRepeatsFromItsSeed()
    {
        var a = Pass3SplitAuditor.Permutation(9, new SplitMix64(3));
        Assert.Equal(Enumerable.Range(0, 9), a.Order());
        Assert.Equal(a, Pass3SplitAuditor.Permutation(9, new SplitMix64(3)));
    }
}

/// <summary>The reply head's targets.</summary>
[Trait("Brick", "W1E_View2AndEval")]
public class ReplyInventoryTests
{
    [Fact]
    public void TwentyFiveReplies22FixedAndThreeTwoSlotTemplates()
    {
        var replies = ReplyInventory.Of(W1E.Data.Sources);
        Assert.Equal(25, replies.Entries.Count);
        Assert.Equal(22, replies.Fixed);
        Assert.Equal(3, replies.Templates);
        Assert.Equal(20, replies.FilledCount);
        Assert.Equal(Enumerable.Range(0, 25), replies.Entries.Select(e => e.Id));
        Assert.All(replies.Entries.Where(e => e.Template), e => Assert.Contains("{1}", e.Text, StringComparison.Ordinal));
        Assert.All(replies.Entries.Where(e => e.Template), e => Assert.Contains("{2}", e.Text, StringComparison.Ordinal));
    }

    [Fact]
    public void EveryTrainingAndValidationReplyDecomposesAndIsWrittenBack()
    {
        var replies = ReplyInventory.Of(W1E.Data.Sources);
        var filled = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in W1E.Data.Train.Concat(W1E.Data.Validation).Where(e => e.Category != Category.P))
        {
            string text = ((JsonObject)JsonValues.Parse(e.Output)!)["text"]!.GetValue<string>();
            var d = replies.Decompose(text);
            Assert.True(d is not null, e.Id);
            Assert.Equal(e.Category == Category.K, d!.Value.Entry.Template);
            Assert.Equal(text, replies.Write(d.Value.Entry.Id, d.Value.First, d.Value.Second));
            if (d.Value.Entry.Template) filled.Add(text);
        }
        Assert.Equal(20, filled.Count);
    }

    [Fact]
    public void AFillTheTemplateDoesNotAllowIsRefused()
    {
        var replies = ReplyInventory.Of(W1E.Data.Sources);
        var k = replies.Entries.First(e => e.Template);
        var f = replies.Entries.First(e => !e.Template);
        Assert.Throws<ArgumentException>(() => replies.Write(k.Id, k.Pairs[0].First, k.Pairs[0].First));
        Assert.Throws<ArgumentException>(() => replies.Write(k.Id));
        Assert.Throws<ArgumentException>(() => replies.Write(f.Id, "the length", "the word count"));
        Assert.Throws<ArgumentOutOfRangeException>(() => replies.Write(25));
        Assert.Null(replies.Decompose("Which one?"));
    }
}

/// <summary>The floor, and the results files against the code.</summary>
[Trait("Brick", "W1E_View2AndEval")]
public class FloorAndResultsTests
{
    [Fact]
    public void TheView1FloorIsW0SeamsPinnedReading()
    {
        var (one, _) = View2Lookup.Floor(W1E.Data, W1E.Data.Train, W1E.Data.Validation, e => View2Data.GoldOf(W1E.Data, e));
        var all = one.Single(c => c.Category == "all");
        Assert.Equal((2200, 1506, 1505), (all.Requests, all.Sure, all.Right));
        Assert.Equal((1300, 643, 642), one.Where(c => c.Category == "P").Select(c => (c.Requests, c.Sure, c.Right)).Single());
    }

    [Fact]
    public void TheView2KeyReadsRegisterKindsWhereTheyStand()
    {
        var reader = CueReader.For(W1E.Data.Sources);
        var guards = new PlanGuards(W1E.Data.Sources.Roles, W1E.Data.Sources.Families, ActionRegistry.Default());
        var e = W1E.ValidationP.First(x => x.Values.Any(v => v.Slot == "sep"));
        var reading = View2Lookup.Read(reader, guards, e.Request, View2Extractor.Of(e.Request));
        Assert.Contains("$Separator", reading.Keys[0], StringComparison.Ordinal);
        Assert.Equal(3, reading.Keys.Count);
        Assert.Equal(reader.Read(e.Request).Cued, reading.Cued);
    }

    [Theory]
    [InlineData(Reports.View2File)]
    [InlineData(Reports.SplitAuditFile)]
    public void AResultsFileWhenPresentIsWhatTheCodeComputes(string name)
    {
        string path = Path.Combine(PhPaths.BrickDirectory("W1E_View2AndEval"), "results", name);
        if (!File.Exists(path)) return;
        Assert.Equal(File.ReadAllText(path), name == Reports.View2File ? Reports.View2Run(W1E.Data) : Reports.SplitAudit(W1E.Data));
    }
}
