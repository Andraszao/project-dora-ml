using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Automation.Workflows;
using Doryn.Model;
using Doryn.Training;
using Doryn.Weights;
using Xunit;
using CliApp = Doryn.Cli.Cli;

namespace Doryn.Tests;

/// <summary>
/// Request view 2 on the data (PATHWAY §12, 2026-12-21, Tier 2), and the pin that view 1 doesn't move. Training and
/// validation only: T2b's splits as Pass 2 keeps them in memory, and Pass 2's; the test splits are never read.
/// </summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class View2DataTests(Pass2Fixture f) : IClassFixture<Pass2Fixture>
{
    private const int View = 2;

    /// <summary>
    /// SHA-256 over each request's view-1 text and every register's start, length, type and compact value, in the
    /// splits' order: what the view-1 pin hashes.
    /// </summary>
    internal static (int Requests, string Sha256) ViewOneHash(IEnumerable<Example> examples)
    {
        var sb = new StringBuilder();
        int n = 0;
        foreach (var e in examples)
        {
            var v = RequestView.Of(e.Request, 1);
            sb.Append(JsonValues.ToCompact(JsonValue.Create(v.Text))).Append('\n');
            foreach (var r in v.Registers)
                sb.Append(CultureInfo.InvariantCulture, $"{r.Start} {r.Length} {r.Type} {JsonValues.ToCompact(r.Value)}\n");
            sb.Append('\n');
            n++;
        }
        return (n, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant());
    }

    /// <summary>
    /// W1E's item 8, pinned before request view 2 was wired in (W2B, 2026-12-23) from the unchanged code: view 1's text
    /// and registers over every training and validation request of T2b's data and Pass 2's. View 2 must not move them.
    /// </summary>
    [Fact]
    public void ViewOneIsPinnedOverEveryTrainingAndValidationRequest()
    {
        var t2b = ViewOneHash(f.Set.T2b.Train.Concat(f.Set.T2b.Validation));
        var pass2 = ViewOneHash(f.Data.Train.Concat(f.Data.Validation));
        Assert.Equal((17_380, "b537d0ce8db158d0358f32d88246a5351c2ff7747b9ba66afb4e937c1dfd5944"), t2b);
        Assert.Equal((26_840, "631ed9c046967275911968dfd422d369ac7d1f118fbb5d0593b569dd9722552d"), pass2);
    }

    private IEnumerable<Example> ValidationP => f.Data.Validation.Where(e => e.Category == Category.P);

    [Fact]
    public void TheSeparatorTableIsTheLexicons()
    {
        var lexicon = f.Sources.Separators.Select(s => (s.Name, s.Symbol)).OrderBy(s => s.Name, StringComparer.Ordinal);
        Assert.Equal(lexicon, ViewTwoExtractor.Separators.OrderBy(s => s.Name, StringComparer.Ordinal));
    }

    /// <summary>
    /// Gate 6's annotation check in view 2 (W1E's item 5): every training and validation example of Pass 2 goes into
    /// view 2, which refuses a register outside the annotated values (so PATHWAY's generator refusals hold), a slot that
    /// isn't its one register, a list without one member per item, a run or a separator that isn't its slot's. U, O and
    /// K replies don't change; the view's text is the request with each register's span replaced, byte for byte.
    /// </summary>
    [Fact]
    public void EveryExampleGoesIntoViewTwoAndAgreesWithTheAnnotations()
    {
        int n = 0, changed = 0;
        foreach (var e in f.Data.Train.Concat(f.Data.Validation))
        {
            var view = RequestView.Of(e.Request, View);
            var viewed = f.Generator.InView(e, View);
            Assert.Equal((view.Text, View, e.Id), (viewed.Request, viewed.View, viewed.Id));
            Assert.Equal(e.Request, View2Tests.Restore(view));
            if (e.Category != Category.P) Assert.Equal(e.Output, viewed.Output);
            if (!View2Tests.SameAsView1(RequestView.Of(e.Request, 1), view)) changed++;
            n++;
        }
        // W1E's reading (2026-12-23): view 2 reads as view 1 on 17,840 of 24,640 training and 1,708 of 2,200 validation requests.
        Assert.Equal((24_640 + 2_200, 6_800 + 492), (n, changed));
    }

    [Fact]
    public void TheAgreementCheckCatchesEachKindOfWrongSpan()
    {
        var e = ValidationP.First(x => x.Values.Any(v => v.Slot == "sep"));
        var v = RequestView.Of(e.Request, View);
        Assert.Null(f.Generator.ViewTwoDisagreement(e, v));
        RequestView With(RequestView view, Func<Register, Register> change) => view with { Registers = [.. view.Registers.Select(change)] };
        var shorter = With(v, r => r.Kind == RegisterKind.Separator ? r with { Length = r.Length - 1 } : r);
        Assert.Contains("isn't one register with its span", f.Generator.ViewTwoDisagreement(e, shorter));
        var relabelled = With(v, r => r.Kind == RegisterKind.Separator ? r with { Kind = RegisterKind.Run } : r);
        Assert.Contains("isn't one separator register", f.Generator.ViewTwoDisagreement(e, relabelled));
        var extra = v with { Registers = [.. v.Registers, new Register(v.Registers.Count, RegisterType.String, 0, 1, e.Request[..1], JsonValue.Create(e.Request[..1]))] };
        Assert.Contains("isn't an annotated value", f.Generator.ViewTwoDisagreement(e, extra));

        var list = ValidationP.First(x => x.Values.Any(s => s.Slot == "numbers"));
        var lv = RequestView.Of(list.Request, View);
        Assert.Null(f.Generator.ViewTwoDisagreement(list, lv));
        var dropped = With(lv, r => r.IsList ? r with { Members = [.. r.Members.Take(r.Members.Count - 1)] } : r);
        Assert.Contains("isn't one list of them", f.Generator.ViewTwoDisagreement(list, dropped));
        var swapped = With(lv, r => r.IsList ? r with { Members = [.. r.Members.Skip(1), r.Members[0]] } : r);
        Assert.Contains("isn't the list's member", f.Generator.ViewTwoDisagreement(list, swapped));

        var run = ValidationP.First(x => x.Values.Any(s => s.Slot == "expr"));
        var rv = RequestView.Of(run.Request, View);
        Assert.Null(f.Generator.ViewTwoDisagreement(run, rv));
        var notRun = With(rv, r => r.Kind == RegisterKind.Run ? r with { Kind = RegisterKind.ViewOne } : r);
        Assert.Contains("expr", f.Generator.ViewTwoDisagreement(run, notRun));
        Assert.Throws<DataException>(() => f.Generator.ViewTwoDisagreement(run, RequestView.Of(run.Request, 1)));
    }

    [Fact]
    public void ReadingsR5R6AndR7FollowTheirSlots()
    {
        foreach (var e in f.Data.Validation)
        {
            var v = RequestView.Of(e.Request, View);
            Assert.Equal(e.Values.Count(x => x.Slot is "sep" or "sep2"), v.Registers.Count(r => r.Kind == RegisterKind.Separator));
            Assert.Equal(e.Values.Count(x => x.Slot is "parts" or "numbers"), v.Registers.Count(r => r.IsList));
            Assert.Equal(e.Values.Count(x => x.Slot == "expr"), v.Registers.Count(r => r.Kind == RegisterKind.Run));
        }
    }

    /// <summary>
    /// W2B's bar (W1E's item 4): on Pass 2's validation, every P example's gold in view 2 (<see cref="DataGenerator.InView"/>)
    /// reads every register of its request, passes the ad-hoc checks with the view's list typing, and runs to the
    /// expected output: 1,300 of 1,300. Read through view 1's registers, it fails.
    /// </summary>
    [Fact]
    public void EveryValidationGoldInViewTwoRunsToItsExpectedOutput()
    {
        var registry = ActionRegistry.Default();
        var validator = new WorkflowValidator(registry);
        var executor = new WorkflowExecutor(registry);
        int ran = 0;
        foreach (var e in ValidationP)
        {
            var view = RequestView.Of(e.Request, View);
            string gold = f.Generator.InView(e, View).Output;
            Assert.Equal(gold, f.Generator.RegisterForm(e, view));
            var plan = (ActionsPlan)ActionPlan.Parse(JsonValues.Parse(gold), out _)!;
            var names = AdHocChain.InputsRead(plan.Steps);
            Assert.All(view.Registers, r => Assert.True(names.Contains(r.Input) || names.Contains(r.TextInput), $"{e.Id}: ${r.Index} unread"));
            var run = DataGenerator.RunPlan(gold, validator, executor, view);
            Assert.True(run.Ok, $"{e.Id}: {run.Problem}");
            Assert.True(JsonValues.DeepEquals(run.Output, e.ExpectedOutput), e.Id);
            if (view.Registers.Any(r => r.Kind != RegisterKind.ViewOne))
                Assert.False(DataGenerator.RunPlan(gold, validator, executor, RequestView.Of(e.Request, 1)) is { Ok: true } wrong
                             && JsonValues.DeepEquals(wrong.Output, e.ExpectedOutput), e.Id);
            ran++;
        }
        Assert.Equal(1_300, ran);
    }

    /// <summary>
    /// What view 2 changes in the gold: each list register is read once, whole, as math.sum's values or text.concat's
    /// parts; each separator register as a separator; each arithmetic run as math.eval's expr; and the scale form
    /// ("total * k") stays written out, its k read from k's own occurrence. Tier 3's G1 refuses none of these golds.
    /// </summary>
    [Fact]
    public void ViewTwoGoldReadsListsSeparatorsAndRunsWholeAndKeepsTheScaleForm()
    {
        int lists = 0, separators = 0, runs = 0, scale = 0;
        foreach (var e in ValidationP)
        {
            var view = RequestView.Of(e.Request, View);
            var plan = (ActionsPlan)ActionPlan.Parse(JsonValues.Parse(f.Generator.InView(e, View).Output), out _)!;
            Assert.Empty(f.Guards.G1(plan.Steps, View));
            var whole = plan.Steps.SelectMany(s => s.Params.Select(p => (s.Action, Param: p.Key, Read: p.Value is JsonValue v && JsonValues.TypeOf(v) == "string" ? v.GetValue<string>() : null))).ToList();
            int Reads(Register r, params string[] where) =>
                whole.Count(w => w.Read == $"{{{{ inputs.{r.Input} }}}}" && where.Contains($"{w.Action}.{w.Param}"));
            foreach (var r in view.Registers)
            {
                switch (r.Kind)
                {
                    case RegisterKind.List: Assert.Equal(1, Reads(r, "math.sum@1.values", "text.concat@1.parts")); lists++; break;
                    case RegisterKind.Separator: Assert.Equal(1, Reads(r, "text.split@1.separator", "text.concat@1.separator")); separators++; break;
                    case RegisterKind.Run: Assert.Equal(1, Reads(r, "math.eval@1.expr")); runs++; break;
                }
            }
            foreach (var step in plan.Steps.Where(s => s.Action == "math.eval@1" && s.Params["variables"] is JsonObject))
            {
                Assert.Matches(@"^total [-+*/] k$", step.Params["expr"]!.GetValue<string>());
                var k = e.Values.Single(v => v.Slot == "k");
                var reg = view.Registers.Single(r => r.Start == k.Start && r.Length == k.Length);
                Assert.Equal($"{{{{ inputs.{reg.Input} }}}}", step.Params["variables"]!["k"]!.GetValue<string>());
                scale++;
            }
        }
        // W1E's reading on validation: 60 expressions in a request, 80 in the scale form.
        Assert.Equal((60, 80), (runs, scale));
        Assert.True(lists > 0 && separators > 0, $"{lists} lists, {separators} separators");
    }

    [Fact]
    public void AKThatEqualsAListMemberIsReadFromItsOwnOccurrence()
    {
        int seen = 0;
        foreach (var e in f.Data.Train.Where(e => e.Category == Category.P && e.Values.Any(v => v.Slot == "k") && e.Values.Any(v => v.Slot == "numbers")))
        {
            var k = e.Values.Single(v => v.Slot == "k");
            var numbers = e.Values.Single(v => v.Slot == "numbers");
            var view = RequestView.Of(e.Request, View);
            var list = view.Registers.Single(r => r.Start == numbers.Start);
            if (!list.Members.Any(m => m.Text == k.Text)) continue;
            seen++;
            string gold = f.Generator.InView(e, View).Output;
            var kReg = view.Registers.Single(r => r.Start == k.Start);
            Assert.Contains($"\"k\":\"{{{{ inputs.{kReg.Input} }}}}\"", gold, StringComparison.Ordinal);
            Assert.Contains($"\"values\":\"{{{{ inputs.{list.Input} }}}}\"", gold, StringComparison.Ordinal);
        }
        Assert.True(seen > 0);
    }

    /// <summary>The scorer reads a view-2 decode in its own view: the view-2 gold is correct and matches its execution;
    /// view 1's gold, read through view 2's registers, isn't.</summary>
    [Fact]
    public void TheScorerReadsAViewTwoDecodeInViewTwo()
    {
        var scorer = new PlanScorer(f.Sources);
        foreach (var e in ValidationP.Where((_, i) => i % 5 == 0))
        {
            var view = RequestView.Of(e.Request, View);
            var s = scorer.Score(e, f.Generator.InView(e, View).Output, view);
            Assert.True(s.Valid && s.Correct && s.ExecutionMatch == true && s.MatchedSteps == s.GoldSteps, e.Id);
            if (view.Registers.Any(r => r.Kind != RegisterKind.ViewOne))
                Assert.False(scorer.Score(e, f.Generator.InView(e, 1).Output, view).Correct, e.Id);
        }
    }

    [Fact]
    public void AnExampleOfAnyCategoryWithARegisterOutsideItsValuesIsRefused()
    {
        foreach (var category in new[] { Category.U, Category.O, Category.K, Category.P })
        {
            var e = f.Data.Validation.First(x => x.Category == category);
            Assert.Equal(e.Id, f.Generator.InView(e, View).Id);
            var extra = e with { Request = e.Request + " on commas" };
            Assert.Contains("isn't an annotated value", Assert.Throws<DataException>(() => f.Generator.InView(extra, View)).Message);
        }
    }

    /// <summary>A plan that reads a list as an array item is refused by the scorer (not valid), and its retry hint says how
    /// a list is read, naming no value.</summary>
    [Fact]
    public void AListReadAsAnItemIsInvalidAndItsHintSaysHowAListIsRead()
    {
        var scorer = new PlanScorer(f.Sources);
        var validator = new WorkflowValidator(ActionRegistry.Default());
        var e = ValidationP.First(x => x.Values.Any(v => v.Slot == "numbers") && RequestView.Of(x.Request, View).Registers.Any(r => r.IsList));
        var view = RequestView.Of(e.Request, View);
        var list = view.Registers.First(r => r.IsList);
        string read = "\"{{ inputs." + list.Input + " }}\"";
        string whole = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"math.sum@1\",\"params\":{\"values\":" + read + "}}]}";
        string item = whole.Replace(read, "[" + read + "]", StringComparison.Ordinal);
        Assert.NotEqual(whole, item);
        Assert.True(scorer.Score(e, whole, view).Valid, e.Id);
        var s = scorer.Score(e, item, view);
        Assert.False(s.Valid, e.Id);
        var run = DataGenerator.RunPlan(item, validator, new WorkflowExecutor(validator.Registry), view);
        Assert.False(run.Ok);
        Assert.Contains($"input '{list.Input}' is a list; a list is read only as a whole array parameter", run.Problem);
        Assert.Equal(new Hint("register", "refused: step 1 must read a list register as an array parameter's entire value"), RetryHint.For(item, view, validator));
        Assert.Equal("register", RetryHint.For(whole.Replace("math.sum@1\",\"params\":{\"values\"", "text.upper@1\",\"params\":{\"text\"", StringComparison.Ordinal), view, validator).Category);
    }

    /// <summary>
    /// <c>train --request-view 2</c> (W1E's item 6): a view-2 run's checkpoint records the view, a view-2 model trains on
    /// view 2's examples only, and the command line takes view 2 and resumes a run only under its own view. As gate 6's
    /// view-1 test does, the run's checkpoint is written first (tiny's 256-token context is the tests', shorter than many
    /// training sequences; small's 1,024 holds every one).
    /// </summary>
    [Fact]
    public void TrainTakesRequestViewTwoAndResumesOnlyUnderIt()
    {
        string dir = Path.Combine(Path.GetTempPath(), "doryn-view2-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            (int Code, string Out, string Err) Run(params string[] args)
            {
                var o = new StringWriter();
                var e = new StringWriter();
                int code = CliApp.Run(args, o, e);
                return (code, o.ToString(), e.ToString());
            }
            var config = ModelConfig.Tiny with { WeightType = WeightDType.F32, RequestView = View };
            var examples = Enum.GetValues<Category>().SelectMany(c => f.Set.T2b.Train
                .Where(e => e.Category == c && TrainingPlan.Sequence(Arm.A0, 0, f.Generator.InView(e, View)).Length <= 200).Take(2)).ToList();
            Assert.Contains("reads request view 2, and ", Assert.Throws<ArgumentException>(() => new Trainer(config, Options(), examples)).Message);
            var trainer = new Trainer(config, Options(), [.. examples.Select(e => f.Generator.InView(e, View))]);
            trainer.TrainStep();
            TrainingCheckpoint.Write(trainer, Path.Combine(dir, TrainingRun.CheckpointFile));

            string[] train = ["train", "--arm", "A0", "--steps", "1", "--out", dir, "--config", "tiny", "--threads", "1", "--dir", DatasetFixture.Directory];
            var (code, output, err) = Run([.. train, "--request-view", "2"]);
            Assert.True(code == 0, err);
            var summary = JsonNode.Parse(output[output.IndexOf('{')..])!;
            Assert.Equal((2, true), (summary["request_view"]!.GetValue<int>(), summary["finished"]!.GetValue<bool>()));
            foreach (string other in new[] { "0", "1" })
            {
                (code, _, err) = Run([.. train, "--request-view", other]);
                Assert.Equal(1, code);
                Assert.Contains("reads request view 2", err);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }

        static TrainerOptions Options() => new()
        {
            Arm = Arm.A0, Seed = 2026, Steps = 1, Threads = 1,
            Manifest = DataManifest.ShortHash(File.ReadAllText(Path.Combine(DatasetFixture.Directory, DataManifest.FileName), Encoding.UTF8)),
        };
    }
}
