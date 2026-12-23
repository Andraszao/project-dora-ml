using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Automation.Workflows;
using Doryn.PostHorizon.W0_Seam;
using Doryn.Training;
using Xunit;

namespace Doryn.PostHorizon.W1E_View2AndEval;

/// <summary>Pass 2's training and validation data through PhData, and every validation P example's view-2 gold, built once.</summary>
public static class W1E
{
    private static readonly Lazy<PhData> Loaded = new(() => PhData.Load());

    private static readonly Lazy<IReadOnlyDictionary<string, string>> Golds = new(() =>
        Data.Validation.Where(e => e.Category == Category.P).ToDictionary(e => e.Id, e => View2Data.GoldOf(Data, e)));

    public static PhData Data => Loaded.Value;

    public static IReadOnlyList<Example> ValidationP => [.. Data.Validation.Where(e => e.Category == Category.P)];

    /// <summary>A validation P example's gold in view 2.</summary>
    public static string Gold(Example e) => Golds.Value[e.Id];

    public static readonly ActionRegistry Registry = ActionRegistry.Default();
}

/// <summary>View 2 on Pass 2's data: the annotations, the gold, and the card's measurement readings fixed in PR_NOTES.md.</summary>
[Trait("Brick", "W1E_View2AndEval")]
public class View2DataTests
{
    [Fact]
    public void TheSeparatorTableIsTheLexicons()
    {
        var lexicon = W1E.Data.Sources.Separators.Select(s => (s.Name, s.Symbol)).OrderBy(s => s.Name, StringComparer.Ordinal);
        Assert.Equal(lexicon, View2Extractor.Separators.OrderBy(s => s.Name, StringComparer.Ordinal));
    }

    [Fact]
    public void View2AgreesWithTheAnnotationsOnEveryTrainingAndValidationExample()
    {
        var separators = W1E.Data.Sources.Separators;
        foreach (var e in W1E.Data.Train.Concat(W1E.Data.Validation))
        {
            var v = View2Extractor.Of(e.Request);
            Assert.True(View2Data.Disagreement(e, v, separators) is null, $"{e.Id}: {View2Data.Disagreement(e, v, separators)}");
            Assert.Equal(e.Request, v.Restore());
        }
    }

    [Fact]
    public void TheAgreementCheckCatchesAWrongSpan()
    {
        var separators = W1E.Data.Sources.Separators;
        var e = W1E.ValidationP.First(x => x.Values.Any(v => v.Slot == "sep"));
        var v = View2Extractor.Of(e.Request);
        var shifted = v with { Registers = [.. v.Registers.Select(r => r.Kind == V2Kind.Separator ? r with { Length = r.Length - 1 } : r)] };
        Assert.NotNull(View2Data.Disagreement(e, shifted, separators));
        var list = W1E.ValidationP.First(x => x.Values.Any(v => v.Slot == "numbers"));
        var lv = View2Extractor.Of(list.Request);
        var dropped = lv with { Registers = [.. lv.Registers.Select(r => r.IsList ? r with { Members = r.Members.Take(r.Members.Count - 1).ToList() } : r)] };
        Assert.NotNull(View2Data.Disagreement(list, dropped, separators));
    }

    [Fact]
    public void ReadingR6CapturesEveryExpressionInARequestWhole()
    {
        var eval = Reports.Eval(W1E.Data, W1E.ValidationP);
        Assert.Equal(eval.ExpressionInRequest, eval.CapturedWhole);
        Assert.Equal(60, eval.ExpressionInRequest);
        Assert.Equal(eval.MathEval, eval.ExpressionInRequest + eval.ScaleForm);
        foreach (var e in W1E.Data.Validation)
        {
            var runs = View2Extractor.Of(e.Request).Registers.Where(r => r.Kind == V2Kind.Run).ToList();
            var slots = e.Values.Where(v => v.Slot == "expr").ToList();
            Assert.Equal(slots.Count, runs.Count);
        }
    }

    [Fact]
    public void ReadingsR5AndR7FollowTheirSlots()
    {
        foreach (var e in W1E.Data.Validation)
        {
            var v = View2Extractor.Of(e.Request);
            Assert.Equal(e.Values.Count(x => x.Slot is "sep" or "sep2"), v.Registers.Count(r => r.Kind == V2Kind.Separator));
            Assert.Equal(e.Values.Count(x => x.Slot is "parts" or "numbers"), v.Registers.Count(r => r.IsList));
        }
    }

    [Fact]
    public void EveryValidationGoldRunsToItsExpectedOutputInView2()
    {
        var registry = W1E.Registry;
        var validator = new WorkflowValidator(registry);
        var executor = new WorkflowExecutor(registry);
        foreach (var e in W1E.ValidationP)
        {
            string gold = W1E.Gold(e);
            var run = View2Data.Run(gold, View2Extractor.Of(e.Request), validator, executor);
            Assert.True(run.Ok, $"{e.Id}: {run.Problem}");
            Assert.True(JsonValues.DeepEquals(run.Output, e.ExpectedOutput), e.Id);
            Assert.DoesNotContain("{{ inputs.arg", e.Output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void View2GoldReadsListsWholeAndTheScaleFormStaysWrittenOut()
    {
        foreach (var e in W1E.ValidationP)
        {
            var plan = (JsonObject)JsonValues.Parse(W1E.Gold(e))!;
            var view = View2Extractor.Of(e.Request);
            foreach (var step in (JsonArray)plan["steps"]!)
            {
                string action = step!["action"]!.GetValue<string>();
                var p = (JsonObject)step["params"]!;
                if (action == "math.sum@1") Assert.Matches(@"^\{\{ inputs\.arg\d+ \}\}$", p["values"]!.GetValue<string>());
                if (action == "math.eval@1" && p["variables"] is JsonObject vars)
                {
                    Assert.Matches(@"^total [-+*/] k$", p["expr"]!.GetValue<string>());
                    var k = e.Values.Single(v => v.Slot == "k");
                    var reg = view.Registers.Single(r => r.Start == k.Start && r.Length == k.Length);
                    Assert.Equal($"{{{{ inputs.{reg.Input} }}}}", vars["k"]!.GetValue<string>());
                }
            }
        }
    }

    [Fact]
    public void AKThatEqualsAListMemberIsReadFromItsOwnOccurrence()
    {
        int seen = 0;
        foreach (var e in W1E.Data.Train.Where(e => e.Category == Category.P && e.Values.Any(v => v.Slot == "k")).Take(4000))
        {
            var k = e.Values.Single(v => v.Slot == "k");
            var numbers = e.Values.Single(v => v.Slot == "numbers");
            var view = View2Extractor.Of(e.Request);
            var list = view.Registers.Single(r => r.Start == numbers.Start);
            if (!list.Members.Any(m => m.Text == k.Text)) continue;
            seen++;
            string gold = View2Data.GoldOf(W1E.Data, e);
            var kReg = view.Registers.Single(r => r.Start == k.Start);
            Assert.Contains($"\"k\":\"{{{{ inputs.{kReg.Input} }}}}\"", gold, StringComparison.Ordinal);
            Assert.Contains($"\"values\":\"{{{{ inputs.{list.Input} }}}}\"", gold, StringComparison.Ordinal);
        }
        Assert.True(seen > 0);
    }

    [Fact]
    public void GoldRefusesAViewOfAnotherRequest()
    {
        var e = W1E.ValidationP[0];
        var other = W1E.ValidationP[1];
        var family = W1E.Data.Sources.Families.First(f => f.Id == e.Family);
        Assert.Throws<DataException>(() => View2Data.Gold(e, family, W1E.Data.InView(e, 1).Output, RequestView.Of(e.Request, 1), View2Extractor.Of(other.Request)));
    }
}

/// <summary>The S-matrix verifier: every gold plan accepted, every planted violation refused for its rule.</summary>
[Trait("Brick", "W1E_View2AndEval")]
public class SMatrixPlanVerifierTests
{
    private static PlanVerdict Check(string plan, params RegisterDecl[] registers) => SMatrixPlanVerifier.Verify(plan, registers, W1E.Registry);

    [Fact]
    public void EveryValidationGoldIsAcceptedInViews0And1And2()
    {
        foreach (var e in W1E.ValidationP)
        {
            Assert.True(SMatrixPlanVerifier.Verify(W1E.Data.InView(e, 0).Output, [], W1E.Registry).Ok, e.Id);
            var v1 = SMatrixPlanVerifier.Verify(W1E.Data.InView(e, 1).Output, SMatrixPlanVerifier.Declare(RequestView.Of(e.Request, 1)), W1E.Registry);
            Assert.True(v1.Ok, $"{e.Id}: {string.Join("; ", v1.Findings)}");
            var v2 = SMatrixPlanVerifier.Verify(W1E.Gold(e), SMatrixPlanVerifier.Declare(View2Extractor.Of(e.Request)), W1E.Registry);
            Assert.True(v2.Ok, $"{e.Id}: {string.Join("; ", v2.Findings)}");
        }
    }

    [Fact]
    public void EveryPlantedViolationIsRefusedForItsRuleAlone()
    {
        var counts = Violations.Refusals(W1E.Data, W1E.ValidationP);
        Assert.Equal(Enum.GetValues<PlanRule>().Length, counts.Count);
        foreach (var c in counts)
        {
            Assert.True(c.Planted > 0, c.Rule.ToString());
            Assert.Equal(c.Planted, c.Refused);
        }
    }

    [Fact]
    public void AReplyHasNothingToVerify()
    {
        var verdict = Check("{\"kind\":\"reply\",\"text\":\"Which text?\"}");
        Assert.True(verdict.Ok);
        Assert.False(verdict.IsActions);
    }

    private const string Upper = "{{\"kind\":\"actions\",\"steps\":[{{\"id\":\"a\",\"action\":\"text.upper@1\",\"params\":{{\"text\":\"{0}\"}}}}]}}";

    [Theory]
    [InlineData("{{ inputs.arg0 }}", "")]
    [InlineData("{{ inputs.arg1 }}", "Register")]
    [InlineData("{{ inputs.name }}", "Input")]
    [InlineData("{{ inputs.arg0_text }}", "Input")]
    [InlineData("x {{ inputs.arg0 }}", "Whole")]
    [InlineData("{{ inputs.arg0.a }}", "Whole")]
    [InlineData("{{ nodes.a.output }}", "Step")]
    [InlineData("{{ nodes.b.output }}", "Step")]
    [InlineData("{{ inputs.arg0", "Parse")]
    public void EachRuleOnOneStep(string text, string rules)
    {
        var verdict = Check(string.Format(System.Globalization.CultureInfo.InvariantCulture, Upper, text), new RegisterDecl(0, RegisterType.String));
        Assert.Equal(rules, verdict.Rules);
    }

    [Fact]
    public void TypesFollowTheMask()
    {
        string sum = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"math.sum@1\",\"params\":{\"values\":\"{{ inputs.arg0 }}\"}}]}";
        Assert.Equal("", Check(sum, new RegisterDecl(0, RegisterType.Array, IsList: true)).Rules);
        Assert.Equal("", Check(sum, new RegisterDecl(0, RegisterType.Array)).Rules);
        Assert.Equal("Type", Check(sum, new RegisterDecl(0, RegisterType.Number)).Rules);
        Assert.Equal("Type", Check(sum, new RegisterDecl(0, RegisterType.String)).Rules);
        string items = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"math.sum@1\",\"params\":{\"values\":[\"{{ inputs.arg0 }}\",\"{{ inputs.arg1 }}\"]}}]}";
        Assert.Equal("", Check(items, new RegisterDecl(0, RegisterType.Number), new RegisterDecl(1, RegisterType.String)).Rules);
        Assert.Equal("Type", Check(items, new RegisterDecl(0, RegisterType.Array, IsList: true), new RegisterDecl(1, RegisterType.Number)).Rules);
        string any = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"json.stringify@1\",\"params\":{\"value\":\"{{ inputs.arg0 }}\"}}]}";
        Assert.Equal("", Check(any, new RegisterDecl(0, RegisterType.Object)).Rules);
        Assert.Equal("Type", Check(any, new RegisterDecl(0, RegisterType.Array, IsList: true)).Rules);
        string text = string.Format(System.Globalization.CultureInfo.InvariantCulture, Upper, "{{ inputs.arg0 }}");
        Assert.Equal("", Check(text, new RegisterDecl(0, RegisterType.Path)).Rules);
        Assert.Equal("Type", Check(text, new RegisterDecl(0, RegisterType.Number)).Rules);
        Assert.Equal("Type", Check(text, new RegisterDecl(0, RegisterType.Array, IsList: true)).Rules);
        string json = string.Format(System.Globalization.CultureInfo.InvariantCulture, Upper, "{{ inputs.arg0_text }}");
        Assert.Equal("", Check(json, new RegisterDecl(0, RegisterType.Object)).Rules);
        Assert.Equal("Input", Check(json, new RegisterDecl(0, RegisterType.Array, IsList: true)).Rules);
        string boolean = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"json.stringify@1\",\"params\":{\"value\":{\"x\":1},\"indent\":\"{{ inputs.arg0 }}\"}}]}";
        Assert.Equal("Type", Check(boolean, new RegisterDecl(0, RegisterType.Number, Integral: true)).Rules);
    }

    [Fact]
    public void ArityIsTheActionsParameters()
    {
        Assert.Equal("Arity", Check("{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.upper@1\",\"params\":{}}]}").Rules);
        Assert.Equal("Arity", Check("{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.upper@1\",\"params\":{\"text\":\"x\",\"size\":\"2\"}}]}").Rules);
        Assert.Equal("Arity", Check("{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.shout@1\",\"params\":{\"text\":\"x\"}}]}").Rules);
        Assert.Equal("", Check("{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.concat@1\",\"params\":{\"parts\":[\"x\"]}}]}").Rules);
    }

    [Fact]
    public void AStepReferencePointsBackToAnExistingStep()
    {
        string ok = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.upper@1\",\"params\":{\"text\":\"x\"}},"
                  + "{\"id\":\"b\",\"action\":\"text.lower@1\",\"params\":{\"text\":\"{{ nodes.a.output }}\"}}]}";
        Assert.True(Check(ok).Ok);
        Assert.Equal("Step", Check(ok.Replace("nodes.a.", "nodes.b.", StringComparison.Ordinal)).Rules);
        Assert.Equal("Step", Check(ok.Replace("nodes.a.", "nodes.z.", StringComparison.Ordinal)).Rules);
        Assert.Equal("Step", Check(ok.Replace("\"id\":\"b\"", "\"id\":\"a\"", StringComparison.Ordinal)).Rules);
        string forward = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.upper@1\",\"params\":{\"text\":\"{{ nodes.b.output }}\"}},"
                       + "{\"id\":\"b\",\"action\":\"text.lower@1\",\"params\":{\"text\":\"x\"}}]}";
        Assert.Equal("Step", Check(forward).Rules);
    }

    [Fact]
    public void AReReadIsAcceptedAndCounted()
    {
        string twice = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.concat@1\",\"params\":{\"parts\":[\"{{ inputs.arg0 }}\",\"{{ inputs.arg0 }}\"]}},"
                     + "{\"id\":\"b\",\"action\":\"text.replace@1\",\"params\":{\"text\":\"{{ nodes.a.output }}\",\"find\":\"{{ inputs.arg0 }}\",\"with\":\"{{ inputs.arg1 }}\"}}]}";
        var verdict = Check(twice, new RegisterDecl(0, RegisterType.String), new RegisterDecl(1, RegisterType.String));
        Assert.True(verdict.Ok, string.Join("; ", verdict.Findings));
        Assert.Equal(1, verdict.ReReads);
        Assert.Equal([2, 0], verdict.Reads[0]);
        Assert.Equal([1, 1], verdict.Reads[1]);
    }

    [Fact]
    public void EveryGoldWithAStepRepeatedIsAcceptedAsAReRead()
    {
        int rereads = 0;
        foreach (var e in W1E.ValidationP)
        {
            var decls = SMatrixPlanVerifier.Declare(View2Extractor.Of(e.Request));
            Assert.Equal(0, SMatrixPlanVerifier.Verify(W1E.Gold(e), decls, W1E.Registry).ReReads);
            if (Violations.ReRead(W1E.Gold(e)) is not { } twice) continue;
            var verdict = SMatrixPlanVerifier.Verify(twice, decls, W1E.Registry);
            Assert.True(verdict.Ok, $"{e.Id}: {string.Join("; ", verdict.Findings)}");
            Assert.True(verdict.ReReads > 0, e.Id);
            rereads++;
        }
        Assert.Equal(W1E.ValidationP.Count, rereads);
        var replace = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.replace@1\",\"params\":{\"text\":\"{{ inputs.arg0 }}\",\"find\":\"{{ inputs.arg0 }}\",\"with\":\"{{ inputs.arg0 }}\"}}]}";
        Assert.True(Check(replace, new RegisterDecl(0, RegisterType.String)).Ok);
    }

    [Fact]
    public void TheDeclarationOrderDoesNotMatter()
    {
        foreach (var e in W1E.ValidationP.Where(e => View2Extractor.Of(e.Request).Registers.Count >= 2).Take(300))
        {
            var decls = SMatrixPlanVerifier.Declare(View2Extractor.Of(e.Request));
            var reversed = decls.Reverse().ToList();
            var a = SMatrixPlanVerifier.Verify(W1E.Gold(e), decls, W1E.Registry);
            var b = SMatrixPlanVerifier.Verify(W1E.Gold(e), reversed, W1E.Registry);
            Assert.True(b.Ok, e.Id);
            Assert.Equal(a.Reads.Select(r => string.Join(",", r)), b.Reads.Select(r => string.Join(",", r)));
            var withoutFirst = decls.Skip(1).ToList();
            var plan = W1E.Gold(e);
            if (plan.Contains("{{ inputs.arg0 }}", StringComparison.Ordinal) || plan.Contains("{{ inputs.arg0_text }}", StringComparison.Ordinal))
                Assert.Contains(SMatrixPlanVerifier.Verify(plan, withoutFirst, W1E.Registry).Findings, f => f.Rule == PlanRule.Register);
        }
    }

    [Fact]
    public void RegisterNamesAreArgNOrArgNText()
    {
        Assert.Equal((0, false), SMatrixPlanVerifier.RegisterInput("arg0"));
        Assert.Equal((12, true), SMatrixPlanVerifier.RegisterInput("arg12_text"));
        Assert.Null(SMatrixPlanVerifier.RegisterInput("arg01"));
        Assert.Null(SMatrixPlanVerifier.RegisterInput("arg"));
        Assert.Null(SMatrixPlanVerifier.RegisterInput("argx"));
        Assert.Null(SMatrixPlanVerifier.RegisterInput("arg1_txt"));
    }
}
