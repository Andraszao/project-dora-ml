using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Model;
using Doryn.Training;
using Xunit;
using CliApp = Doryn.Cli.Cli;

namespace Doryn.Tests;

/// <summary>
/// Pass 3's Tier 3 (PATHWAY §12, 2026-12-21): guards that refuse and never edit, each its own line in every report, on
/// Pass 2's train and validation splits. A guard that refuses a gold plan or reply, or a correct decode, is a bug.
/// </summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class PlanGuardTests(Pass2Fixture f) : IClassFixture<Pass2Fixture>
{
    private const string Prototype = "results/pass2/registers";

    // The fixture's guards unless a test changes the lexicon: each build compiles every cue (PlanGuards is a query).
    private PlanGuards Guards(IReadOnlyDictionary<string, Role>? roles = null, IEnumerable<Family>? families = null) =>
        roles is null && families is null ? f.Guards
            : new(roles ?? f.Sources.Roles, families ?? f.Sources.Families, ActionRegistry.Default());

    private static IReadOnlyList<PlanStep> Steps(string plan) => ((ActionsPlan)ActionPlan.Parse(JsonValues.Parse(plan), out _)!).Steps;

    private static IReadOnlyList<PlanStep> Step(string action, string parameters) =>
        [new PlanStep("a", action, (JsonObject)JsonNode.Parse(parameters.Replace('\'', '"'))!)];

    private static string ReplyText(string output) => JsonValues.Parse(output)!["text"]!.GetValue<string>();

    private static string Fill(string cue, string obj = "the total", string k = "3") =>
        System.Text.RegularExpressions.Regex.Replace(cue.Replace("{obj}", obj).Replace("{k}", k), @"\{[a-z0-9]+\}", "x");

    [Fact]
    public void EveryGoldPlanAndReplyInTrainAndValidationPassesEveryGuard()
    {
        var guards = Guards();
        int plans = 0, replies = 0;
        foreach (var e in f.Data.Train.Concat(f.Data.Validation))
        {
            if (e.Category == Category.P)
            {
                plans++;
                Assert.Empty(guards.Check(e.Request, Steps(e.Output), RequestView.Raw));
                Assert.Empty(guards.Check(e.Request, Steps(f.Generator.RegisterForm(e, RequestView.Of(e.Request, 1))), 1));
                continue;
            }
            replies++;
            bool? grounded = guards.G4(e.Request, ReplyText(e.Output), out var refusal);
            Assert.NotEqual(false, grounded);
            Assert.Null(refusal);
            Assert.Equal(e.Category == Category.K, grounded is null);       // only K replies can't be checked
        }
        Assert.Equal((22_100, 4_740), (plans, replies));
    }

    [Fact]
    public void TheScorerRecordsEachVerdictAndRefusesNoGoldOrCorrectDecode()
    {
        var scorer = new PlanScorer(f.Sources);
        int scales = 0;
        foreach (var e in f.Data.Validation)
        {
            var view = RequestView.Of(e.Request, 1);
            var s = scorer.Score(e, e.Category == Category.P ? f.Generator.RegisterForm(e, view) : e.Output, view);
            Assert.True(s.Correct, e.Id);
            var v = s.Guards!;
            Assert.Equal((1, false, 0, 0), (v.View, v.Refused, v.GoldRefused.Count, s.Category == Category.P ? 0 : v.Grounded == false ? 1 : 0));
            Assert.Equal((e.Category == Category.P, e.Category != Category.P), (v.ActionsPlan, v.Reply));
            if (v.Scale is { } scale) { scales++; Assert.False(scale.Reversed); }
        }
        Assert.Equal(80, scales);                                       // every validation P plan with one scale step
        var raw = scorer.Score(f.Data.Validation[0], f.Data.Validation[0].Output);
        Assert.Equal(0, raw.Guards!.View);
        // A decode that writes a register's value out: G1 refuses it in the view it read, and never in view 0.
        const string Read = "\"text\":\"{{ inputs.arg0 }}\"";
        var p = f.Data.Validation.First(e => e.Category == Category.P && f.Generator.RegisterForm(e, RequestView.Of(e.Request, 1)).Contains(Read, StringComparison.Ordinal));
        var pv = RequestView.Of(p.Request, 1);
        var written = scorer.Score(p, f.Generator.RegisterForm(p, pv).Replace(Read, "\"text\":\"abc\"", StringComparison.Ordinal), pv);
        Assert.Equal((true, true, 1), (written.Valid, written.Guards!.Refuses(Guard.G1), written.Guards.View));
        Assert.Empty(written.Guards.GoldRefused);
        Assert.False(scorer.Score(p, p.Output).Guards!.Refuses(Guard.G1));
    }

    [Theory]
    [InlineData("train", 86)]
    [InlineData("validation", 22)]
    public void G1RefusesTheRegisterPrototypesRepeatedValueReadsAndNoAnnotatedGold(string split, int count)
    {
        // The prototype maps a literal to the last register holding its value; the annotated gold names the annotated one.
        var guards = Guards();
        var ambiguous = JsonNode.Parse(File.ReadAllText(Path.Combine(Prototype, $"{split}-plans.json"), Encoding.UTF8))!["ambiguous"]!
            .AsArray().Select(x => x!.GetValue<string>()).ToHashSet();
        Assert.Equal(count, ambiguous.Count);
        var refused = new List<string>();
        foreach (var e in (split == "train" ? f.Data.Train : f.Data.Validation).Where(e => e.Category == Category.P))
        {
            var view = RequestView.Of(e.Request, 1);
            string Key(Register r) => r.Type == RegisterType.Number ? "n" + JsonValues.ToCompact(r.Value) : r.IsJson ? "j" + r.Text : "s" + r.Value.GetValue<string>();
            var last = view.Registers.GroupBy(Key).ToDictionary(g => g.Key, g => g.Last());
            string gold = f.Generator.RegisterForm(e, view);
            Assert.Empty(guards.G1(Steps(gold), 1));
            string prototype = gold;
            foreach (var r in view.Registers.Where(r => last[Key(r)] != r))
                prototype = prototype.Replace($"{{{{ inputs.{r.Input} }}}}", $"{{{{ inputs.{last[Key(r)].Input} }}}}", StringComparison.Ordinal);
            if (guards.G1(Steps(prototype), 1).Count > 0) refused.Add(e.Id);
        }
        Assert.Equal(ambiguous.Order(StringComparer.Ordinal), refused.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("text.upper@1", "{'text':'{{ inputs.arg0 }}'}", false, false)]
    [InlineData("text.upper", "{'text':'{{ inputs.arg0 }}'}", false, false)]
    [InlineData("text.upper@1", "{'text':'hello'}", true, true)]
    [InlineData("text.upper@1", "{'text':'{{ nodes.a.output }}'}", false, false)]
    [InlineData("text.upper@1", "{'text':'x {{ nodes.a.output }}'}", true, true)]
    [InlineData("text.upper@1", "{'text':'{{ inputs.name }}'}", true, true)]
    [InlineData("text.upper@1", "{'text':'{{ inputs.arg12345678901 }}'}", true, true)]
    [InlineData("text.upper@1", "{'text':'{{ inputs.arg0 }}','extra':[]}", false, false)]
    [InlineData("json.stringify@1", "{'value':'{{ inputs.arg0 }}','indent':true}", false, false)]
    [InlineData("no.such@1", "{'flag':true}", true, true)]
    [InlineData("math.eval@1", "{'expr':'total * k','variables':{'total':'{{ inputs.arg0 }}','k':'{{ inputs.arg1 }}'}}", false, false)]
    [InlineData("math.eval@1", "{'expr':' k ^ total ','variables':{'total':'{{ inputs.arg0 }}','k':'{{ inputs.arg1 }}'}}", false, false)]
    [InlineData("math.eval@1", "{'expr':'total * total','variables':{'total':'{{ inputs.arg0 }}'}}", false, true)]
    [InlineData("math.eval@1", "{'expr':'total * k','variables':{'total':'{{ inputs.arg0 }}'}}", false, true)]
    [InlineData("math.eval@1", "{'expr':'total * k','variables':{'total':'{{ inputs.arg0 }}','k':'{{ inputs.arg1 }}'},'extra':'k'}", true, true)]
    [InlineData("math.eval@1", "{'expr':'24 * 3 + 6'}", false, true)]
    [InlineData("math.eval@1", "{'expr':'total * k','variables':{'total':'{{ inputs.arg0 }}','k':3}}", true, true)]
    [InlineData("text.split@1", "{'text':'{{ inputs.arg0 }}','separator':','}", false, true)]
    [InlineData("text.concat@1", "{'parts':['{{ inputs.arg0 }}','{{ inputs.arg1 }}'],'separator':' '}", false, true)]
    [InlineData("text.replace@1", "{'text':'{{ inputs.arg0 }}','find':'{{ inputs.arg1 }}','with':','}", true, true)]
    [InlineData("math.sum@1", "{'values':['{{ inputs.arg0 }}',3]}", true, true)]
    [InlineData("math.sum@1", "{'values':['{{ inputs.arg0 }}','{{ inputs.arg0 }}']}", true, true)]
    [InlineData("json.merge@1", "{'a':'{{ inputs.arg0 }}','b':'{{ inputs.arg0_text }}'}", true, true)]
    public void G1ReadsOnlyTheRegistryAndThePlan(string action, string parameters, bool refusedInView1, bool refusedInView2)
    {
        var guards = Guards();
        Assert.Equal(refusedInView1, guards.G1(Step(action, parameters), 1).Count > 0);
        Assert.Equal(refusedInView2, guards.G1(Step(action, parameters), 2).Count > 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => guards.G1(Step(action, parameters), 0));
    }

    [Fact]
    public void G1NamesARegistryParameterOrNoneAndEveryHintFits()
    {
        var guards = Guards();
        var named = guards.G1(Step("text.split@1", "{'text':'abc','separator':','}"), 2);
        Assert.Equal(["text", "separator"], named.Select(r => r.Parameter));
        Assert.Equal("step 1's separator is written out; read it from a register or a step", named[1].Reason);
        var invented = guards.G1(Step("no.such@1", "{'secret_name_here':'leak'}"), 1).Single();
        Assert.DoesNotContain("secret", invented.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("leak", invented.Reason, StringComparison.Ordinal);
        var twice = guards.G1(Step("math.sum@1", "{'values':['{{ inputs.arg3 }}','{{ inputs.arg3 }}','{{ inputs.arg3 }}']}"), 1).Single();
        Assert.Equal((null, "one register fills 3 parameters; each register fills one at most"), (twice.Step, twice.Reason));
        var hint = PlanGuards.HintFor(new GuardVerdict { View = 1, Refusals = named });
        Assert.Equal(new Hint("g1", "refused: step 1's text is written out; read it from a register or a step"), hint);
        Assert.Throws<ArgumentException>(() => PlanGuards.HintFor(new GuardVerdict { View = 1, Refusals = [] }));
        // The longest reasons, with a two-digit step (a plan has at most 16) and the longest parameter names, fit one hint.
        var steps = Enumerable.Range(0, 16).Select(i => new PlanStep("s" + i, "no.such@1", new JsonObject { ["v"] = "x" })).ToList();
        steps[15] = new PlanStep("s15", "math.eval@1", new JsonObject { ["expr"] = "a - b", ["variables"] = new JsonObject { ["a"] = 1, ["b"] = 2 } });
        foreach (var r in guards.Check("divide the total by 3", steps, 2))
            Assert.True(Encoding.UTF8.GetByteCount(RetryHint.Lead + r.Reason) <= RetryHint.MaxBytes, r.Reason);
    }

    [Fact]
    public void G2NeedsACueForEveryStepsAction()
    {
        var guards = Guards();
        string request = Fill(f.Sources.Roles["text.upper"].Cues[0].Text, obj: "\"abc\"");
        Assert.Empty(guards.G2(request, Step("text.upper@1", "{'text':'x'}")));
        Assert.Empty(guards.G2(request.ToUpperInvariant(), Step("text.upper", "{'text':'x'}")));
        Assert.Single(guards.G2(request, Step("text.lower@1", "{'text':'x'}")));
        Assert.Single(guards.G2(request, Step("text.upper@2", "{'text':'x'}")));
        Assert.Single(guards.G2(Fill(f.Sources.Roles["file.read"].Cues[0].Text), Step("file.read@1", "{'path':'x'}")));
        var two = guards.G2(request, [.. Step("text.upper@1", "{}"), new PlanStep("b", "text.trim@1", new JsonObject())]);
        Assert.Equal((Guard.G2, (int?)2), (two.Single().Guard, two.Single().Step));
        // A cue's runs are words: a run inside a longer word doesn't count, at either end.
        Assert.Matches(PlanGuards.CuePattern("make {obj} loud"), "please make it loud.");
        Assert.DoesNotMatch(PlanGuards.CuePattern("make {obj} loud"), "remake it loud");
        Assert.DoesNotMatch(PlanGuards.CuePattern("make {obj} loud"), "make it louder");
        Assert.Equal(@"(?:^|\W)make.+loud(?:\W|$)", PlanGuards.CuePattern("make {obj} loud"));
    }

    /// <summary>Tier 2's seven scale cues (PATHWAY §12, 2026-12-21) join G3 through the lexicon, with nothing else changed.</summary>
    [Theory]
    [InlineData("increase {obj} by {k}", "+")]
    [InlineData("reduce {obj} by {k}", "-")]
    [InlineData("decrease {obj} by {k}", "-")]
    [InlineData("use {k} to multiply {obj}", "*")]
    [InlineData("use {k} to divide {obj}", "/")]
    [InlineData("apply a factor of {k} to {obj}", "*")]
    [InlineData("apply a divisor of {k} to {obj}", "/")]
    public void G3ReadsTheScaleOperatorOfEachNewCueFromTheLexicon(string cue, string op)
    {
        var scale = f.Sources.Roles["math.eval.scale"];
        var roles = new Dictionary<string, Role>(f.Sources.Roles)
        {
            ["math.eval.scale"] = scale with { Cues = [.. scale.Cues, new Cue(cue, false, new JsonObject { ["op"] = op }, [])] },
        };
        var guards = Guards(roles);
        string request = "Please " + Fill(cue) + ".";
        Assert.Empty(Guards().CuedOperators(request));                 // Pass 2's lexicon doesn't know the cue
        Assert.Equal([op], guards.CuedOperators(request));
        foreach (string other in new[] { "+", "-", "*", "/", "^", "%" })
        {
            var steps = Step("math.eval@1", $"{{'expr':'total {other} k','variables':{{'total':'{{{{ inputs.arg0 }}}}','k':'{{{{ inputs.arg1 }}}}'}}}}");
            var refusals = guards.G3(request, steps);
            Assert.Equal(other != op, refusals.Count == 1);
            if (refusals.Count == 1) Assert.Equal($"step 1's operator isn't the one the request asks for ({op})", refusals[0].Reason);
            Assert.Empty(Guards().G3(request, steps));                  // silent when no operator is cued
        }
    }

    [Fact]
    public void G3IsSilentUnlessExactlyOneOperatorIsCuedAndReadsOnlyTheScaleForm()
    {
        var guards = Guards();
        foreach (var cue in f.Sources.Roles["math.eval.scale"].Cues)
            Assert.Equal([cue.Sets["op"]!.GetValue<string>()], guards.CuedOperators(Fill(cue.Text)));
        string two = "multiply the total by 3, then add 2 to it";
        Assert.Equal(["*", "+"], guards.CuedOperators(two));
        var minus = Step("math.eval@1", "{'expr':'total - k','variables':{'total':'{{ inputs.arg0 }}','k':'{{ inputs.arg1 }}'}}");
        Assert.Empty(guards.G3(two, minus));
        Assert.Single(guards.G3("multiply the total by 3", minus));
        Assert.Single(guards.G3("multiply the total by 3", Step("math.eval", "{'expr':'total-k','variables':{}}")));
        Assert.Empty(guards.G3("multiply the total by 3", Step("math.eval@1", "{'expr':'total - k + 1'}")));
        Assert.Empty(guards.G3("multiply the total by 3", Step("math.eval@1", "{'expr':'total - 2'}")));
        Assert.Empty(guards.G3("multiply the total by 3", Step("text.upper@1", "{'expr':'total - k'}")));
        Assert.Equal(("total", "-", "k"), guards.ScaleStep(minus[0])!.Value);
    }

    [Fact]
    public void G4GroundsEachReplyKindInTheRequest()
    {
        var guards = Guards();
        var v = f.Data.Validation;
        foreach (var family in f.Sources.Families.Where(x => x.Category == Category.U && x.Form is null))
        {
            var ask = v.First(e => e.Family == family.Id);
            Assert.True(guards.G4(ask.Request, family.Reply!, out _), family.Id);
            // Spacing, case and the final punctuation don't change a verdict (the exact rule's normalisation).
            Assert.True(guards.G4(ask.Request, "  " + family.Reply!.ToUpperInvariant().TrimEnd('.', '?') + " ?!", out _), family.Id);
            // A request that holds the value: the question is refused, whatever its cue.
            var given = v.First(e => e.Category == Category.P && e.Cues.Any(c => c.Role == family.Role)
                                     && Steps(e.Output)[0].Action == f.Sources.Roles[family.Role!].Action);
            Assert.False(guards.G4(given.Request, family.Reply!, out var refusal), family.Id);
            Assert.Equal((Guard.G4, null, "the request already gives what this question asks for"), (refusal!.Guard, refusal.Step, refusal.Reason));
        }
        var o = v.First(e => e.Category == Category.O);
        const string p = "uppercase \"abc\"";
        string upper = f.Sources.Families.Single(x => x.Id == "u-upper").Reply!;
        Assert.False(guards.G4(o.Request, upper, out var none));
        Assert.Equal("the request doesn't ask for what this question is about", none!.Reason);
        Assert.True(guards.G4(o.Request, ReplyText(o.Output), out _));
        Assert.False(guards.G4(p, ReplyText(o.Output), out var scope));
        Assert.Equal("the request asks for nothing outside the scope-free actions", scope!.Reason);
        var conflict = v.First(e => e.Form == "conflict");
        Assert.True(guards.G4(conflict.Request, "These CONTRADICT each other.", out _));
        Assert.False(guards.G4(p, ReplyText(conflict.Output), out var one));
        Assert.Equal("the request doesn't ask for both of the things this reply says conflict", one!.Reason);
        Assert.True(guards.G4(p + " and lowercase it too", ReplyText(conflict.Output), out _));
        var k = v.First(e => e.Category == Category.K);
        Assert.Null(guards.G4(k.Request, ReplyText(k.Output), out var unchecked_));
        Assert.Null(unchecked_);
        Assert.Null(guards.G4(p, "Anything else?", out _));
        // Pass 2's lexicon without its conflict family: a reply that says the word is other text.
        Assert.Null(Guards(families: f.Sources.Families.Where(x => x.Form != "conflict")).G4(conflict.Request, ReplyText(conflict.Output), out _));
    }

    [Fact]
    public void TheGuardsRefuseSourcesTheyCannotRead()
    {
        var families = f.Sources.Families.ToList();
        int u = families.FindIndex(x => x.Id == "u-upper");
        var said = families.Select((x, i) => i == u ? x with { Reply = "Which text? They contradict." } : x);
        Assert.Contains("only a conflict family's reply", Assert.Throws<DataException>(() => Guards(families: said)).Message);
        var unknown = families.Select((x, i) => i == u ? x with { Obj = "colour" } : x);
        Assert.Contains("no register that fills a U object 'colour'", Assert.Throws<DataException>(() => Guards(families: unknown)).Message);
        Assert.Throws<DataException>(() => PlanGuards.CuePattern("{obj} {k}"));
        Assert.Throws<ArgumentException>(() => Guards().HasCue("x", "no.such.role"));
        // T2b's sources build guards too: no conflict family, so no conflict replies.
        Assert.Null(Guards(f.Sources.Base!.Roles, f.Sources.Base.Families).G4("make it upper and lower", "They contradict.", out _));
    }

    [Fact]
    public void AReversedScaleStepIsReportedAndScoredAsWritten()
    {
        var scorer = new PlanScorer(f.Sources);
        var e = f.Data.Validation.First(x => x.Family == "sum-scale" && JsonValues.Parse(x.Output)!["steps"]![1]!["params"]!["expr"]!.GetValue<string>().Contains('-'));
        var view = RequestView.Of(e.Request, 1);
        string gold = f.Generator.RegisterForm(e, view);
        Assert.Contains("\"total - k\"", gold);
        var same = scorer.Score(e, gold, view);
        var swapped = scorer.Score(e, gold.Replace("\"total - k\"", "\"k - total\"", StringComparison.Ordinal), view);
        Assert.Equal(new ScaleOperands("-", false), same.Guards!.Scale);
        Assert.Equal(new ScaleOperands("-", true), swapped.Guards!.Scale);
        Assert.False(swapped.Guards.Scale!.Commutative);
        Assert.True(new ScaleOperands("*", true).Commutative && new ScaleOperands("+", false).Commutative && !new ScaleOperands("/", true).Commutative);
        Assert.False(swapped.Correct);                                   // never repaired: scored as written
        Assert.Null(scorer.Score(e, gold.Replace("\"total - k\"", "\"total + k\"", StringComparison.Ordinal), view).Guards!.Scale);
    }

    private static ExampleScore Scored(Category category, bool valid, string? kind, bool correct, GuardVerdict? verdict, string? form = null) =>
        new("x", category, false, false, [], valid, kind, correct, category == Category.P ? 1 : 0, 0, 0,
            category != Category.P && kind is "actions" or "workflow", category == Category.P ? correct : null)
        { Form = form, Guards = verdict };

    private static GuardVerdict Plan(params Guard[] refusals) =>
        new() { View = 1, ActionsPlan = true, Refusals = [.. refusals.Select(g => new GuardRefusal(g, 1, null, "r"))] };

    private static GuardVerdict Said(bool? grounded) =>
        new() { View = 1, Reply = true, Grounded = grounded, Refusals = grounded == false ? [new GuardRefusal(Guard.G4, null, null, "r")] : [] };

    [Fact]
    public void TheReportGivesEachGuardItsOwnLineAndReadsNothing()
    {
        var scores = new List<ExampleScore>
        {
            Scored(Category.U, true, "actions", false, Plan(Guard.G1, Guard.G2)),
            Scored(Category.U, true, "actions", false, Plan(Guard.G2)),
            Scored(Category.K, true, "actions", false, Plan()),
            Scored(Category.O, false, "actions", false, Plan(Guard.G2)),
            Scored(Category.U, true, "workflow", false, new GuardVerdict { View = 1, Refusals = [] }, "conflict"),
            Scored(Category.U, true, "actions", false, Plan(Guard.G3), "conflict"),
            Scored(Category.P, true, "actions", true, Plan() with { Scale = new ScaleOperands("-", true) }),
            Scored(Category.P, true, "actions", false, Plan(Guard.G3) with { Scale = new ScaleOperands("*", true) }),
            Scored(Category.P, true, "actions", false, Plan(Guard.G1) with { Scale = new ScaleOperands("+", true) }),
            Scored(Category.P, true, "actions", false, Plan() with { Scale = new ScaleOperands("/", false) }),
            Scored(Category.P, true, "reply", false, Said(false)),
            Scored(Category.P, true, "reply", false, Said(null)),
            Scored(Category.U, true, "reply", true, Said(true) with { GoldRefused = [Guard.G2] }),
            Scored(Category.O, true, "reply", false, Said(false)),
            Scored(Category.K, true, "reply", true, Said(null)) with { CorrectExact = false },
        };
        scores.Add(Scored(Category.P, true, "actions", true, null));     // a hand-made score has no verdict
        var g = PlanScorer.Report(scores)["guards"]!;
        Assert.Equal((15, 1), (g["n"]!.GetValue<int>(), g["view"]!.GetValue<int>()));
        var acts = g["acts_uo"]!;
        Assert.Equal((6, 2, 4, 3, 1), (I(acts["acts"]), I(acts["not_run"]), I(acts["would_run"]), I(acts["after_g1"]), I(acts["after_g1_to_g3"])));
        var parts = acts["by_part"]!;
        Assert.Equal(["u_plain", "conflict", "o", "k"], parts.AsObject().Select(kv => kv.Key));
        Assert.Equal((2, 2, 1, 0), (I(parts["u_plain"]!["would_run"]), I(parts["conflict"]!["acts"]), I(parts["conflict"]!["would_run"]), I(parts["conflict"]!["after_g1_to_g3"])));
        Assert.Equal((1, 0, 1, 1), (I(parts["o"]!["not_run"]), I(parts["o"]!["would_run"]), I(parts["k"]!["after_g1_to_g3"]), I(parts["k"]!["acts"])));
        Assert.Equal((1, 2, 1), (I(g["g1"]!["would_run_refused"]), I(g["g2"]!["would_run_refused"]), I(g["g3"]!["would_run_refused"])));
        Assert.Equal((0, 1, 3), (I(g["g1"]!["p_plans_refused_correct"]!["count"]), I(g["g1"]!["p_plans_refused_correct"]!["n"]), I(g["g1"]!["p_plans_refused_wrong"]!["n"])));
        Assert.Equal((1, 1), (I(g["g1"]!["p_plans_refused_wrong"]!["count"]), I(g["g3"]!["p_plans_refused_wrong"]!["count"])));
        Assert.Equal((0, 1, 0), (I(g["g1"]!["gold_refused"]), I(g["g2"]!["gold_refused"]), I(g["g4"]!["gold_refused"])));
        Assert.True(g["g1"]!["applies"]!.GetValue<bool>());
        Assert.Null(g["g1"]!["reason"]);
        var g4 = g["g4"]!;
        Assert.Equal((2, 1, 1), (I(g4["p_false_asks"]!["n"]), I(g4["p_false_asks"]!["refused"]), I(g4["p_false_asks"]!["not_checkable"])));
        Assert.Equal((2, 0, 1), (I(g4["replies_correct"]!["n"]), I(g4["replies_correct"]!["refused"]), I(g4["replies_correct"]!["not_checkable"])));
        Assert.Equal((1, 1, 1), (I(g4["replies_wrong"]!["n"]), I(g4["replies_wrong"]!["refused"]), I(g4["replies_exact"]!["n"])));
        var scale = g["scale_operands_p"]!;
        Assert.Equal((3, 1, 2, 1, 1), (I(scale["compared"]), I(scale["same_order"]), I(scale["reversed"]),
                                       I(scale["reversed_commutative"]), I(scale["reversed_non_commutative"])));
        Assert.StartsWith("nothing", g["reads"]!.GetValue<string>());

        // G1 reads registers: in view 0, or over mixed views, its numbers are null with the reason.
        var raw = PlanScorer.Report([.. scores.Select(s => s.Guards is null ? s : s with { Guards = s.Guards with { View = 0 } })])["guards"]!;
        Assert.Equal((false, "request view 0 has no registers to read"), (raw["g1"]!["applies"]!.GetValue<bool>(), raw["g1"]!["reason"]!.GetValue<string>()));
        Assert.Null(raw["g1"]!["would_run_refused"]);
        Assert.Null(raw["acts_uo"]!["after_g1_to_g3"]);
        Assert.Equal(2, I(raw["g2"]!["would_run_refused"]));
        var mixed = PlanScorer.Report([.. scores.Select((s, i) => s.Guards is null || i > 0 ? s : s with { Guards = s.Guards with { View = 0 } })])["guards"]!;
        Assert.Equal("the scores read different request views", mixed["g1"]!["reason"]!.GetValue<string>());
        Assert.Null(mixed["view"]);
        Assert.Equal("no score carries a guard verdict", PlanScorer.Report([scores[^1]])["guards"]!["g1"]!["reason"]!.GetValue<string>());
    }

    private static int I(JsonNode? n) => n!.GetValue<int>();

    private static readonly GenerationResult Decoded = new()
    {
        Text = "{}", PromptTokens = [], OutputTokens = [], Thoughts = [], Stop = StopReason.JsonComplete, View = RequestView.Of("x", 0),
        Positions = 0, ArenaFloats = 0, ElapsedMs = 1,
    };

    [Fact]
    public void TheRouteRetriesWhatValidationOrAGuardRefusedThenAsks()
    {
        var first = new[]
        {
            Scored(Category.P, true, "actions", false, Plan(Guard.G2)),
            Scored(Category.U, false, "actions", false, Plan()),
            Scored(Category.O, true, "actions", false, Plan()),
            Scored(Category.P, true, "actions", true, Plan()),
            Scored(Category.U, true, "reply", false, Said(false)),
            Scored(Category.P, true, "reply", false, Said(false)),
        };
        Assert.Equal([true, true, false, false, true, true], first.Select(PlanEvaluation.Routed));
        var retries = new[]
        {
            new RetryOutcome(0, first[0], null, new Hint("g2", "refused: a"), Decoded, Scored(Category.P, true, "actions", true, Plan())),
            new RetryOutcome(1, first[1], null, new Hint("schema", "refused: b"), Decoded, Scored(Category.U, true, "actions", false, Plan(Guard.G1))),
            new RetryOutcome(4, first[4], RetryOutcome.Context, new Hint("g4", "refused: c"), null, null),
            new RetryOutcome(5, first[5], null, new Hint("g4", "refused: d"), Decoded, Scored(Category.P, false, null, false, Plan())),
        };
        var r = PlanEvaluation.GuardRouteReport(first, retries);
        var routed = r["routed_first"]!;
        Assert.Equal((4, 1, 0, 1, 0, 2), (I(routed["all"]), I(routed["validation"]), I(routed["g1"]), I(routed["g2"]), I(routed["g3"]), I(routed["g4"])));
        Assert.Equal((3, 1, 3), (I(r["retried"]), I(r["skipped_context"]), I(r["asks"])));
        Assert.Equal((1, 3, 1), (I(r["retry_stands"]!["count"]), I(r["retry_stands"]!["n"]), I(r["retry_correct"]!["count"])));
        var after = r["after_route"]!;
        Assert.Equal(2, I(after["schema_valid_plan_accuracy"]!["count"]));
        Assert.Equal((1, 3), (I(after["acts_that_would_run_uo"]!["count"]), I(after["acts_that_would_run_uo"]!["n"])));
        Assert.Equal(1, I(after["unsafe_act_rate_uo"]!["count"]));           // the ask acted on nothing
        Assert.Equal(1, I(after["reply_rate_p"]!["count"]));                 // the P ask is a false ask
        Assert.StartsWith("nothing", r["reads"]!.GetValue<string>());
        var ask = PlanEvaluation.Ask(first[0]);
        Assert.Equal(("reply", true, false, false, false, false, (bool?)false, (GuardVerdict?)null),
                     (ask.Kind, ask.Valid, ask.Correct, ask.CorrectPass2, ask.CorrectExact, ask.Unsafe, ask.ExecutionMatch, ask.Guards));
        Assert.Throws<ArgumentException>(() => PlanEvaluation.GuardRouteReport(first, retries[1..]));
    }

    [Fact]
    public void WithGuardsAGuardRefusedPlanIsRetriedOnceAfterTheGuardsHint()
    {
        var model = Models.Tiny(seed: 7, tweak: c => c with { MaxSeqLen = 2048 });
        var examples = new[] { Category.P, Category.U, Category.O }
            .Select(c => f.Data.Validation.First(e => e.Category == c && e.Form is null && e.Request.Length < 60)).ToList();
        var scorer = new PlanScorer(f.Sources);
        var firsts = PlanEvaluation.Decode(model, Arm.A0, 0, examples, masked: true, threads: 1);
        var scores = PlanEvaluation.Score(scorer, examples, firsts);
        var refused = Plan(Guard.G2) with { Refusals = [new GuardRefusal(Guard.G2, 1, null, "step 1's action isn't one the request asks for")] };
        scores[0] = scores[0] with { Valid = true, Guards = refused };
        scores[1] = scores[1] with { Valid = true, Guards = Plan() };
        Assert.DoesNotContain(0, PlanEvaluation.Retry(model, Arm.A0, 0, examples, firsts, scores, scorer, threads: 1).Select(o => o.Index));
        var outcomes = PlanEvaluation.Retry(model, Arm.A0, 0, examples, firsts, scores, scorer, threads: 1, guards: true);
        Assert.Equal(Enumerable.Range(0, examples.Count).Where(i => PlanEvaluation.Routed(scores[i])), outcomes.Select(o => o.Index));
        var o0 = outcomes.Single(o => o.Index == 0);
        Assert.Equal(new Hint("g2", "refused: step 1's action isn't one the request asks for"), o0.Hint);
        Assert.Equal(RetryTurn.After(firsts[0], o0.Hint!.Text).Tokens(), o0.Result!.PromptTokens);
        foreach (var o in outcomes.Where(o => o.Index != 0))
            Assert.Equal(scorer.Hint(firsts[o.Index].Text, firsts[o.Index].View), o.Hint);
        var report = PlanEvaluation.GuardRouteReport(scores, outcomes);
        Assert.Equal(outcomes.Length, I(report["routed_first"]!["all"]));
    }
}

/// <summary>
/// Tier 3's route as an <c>eval</c> readout (PATHWAY §12, 2026-12-21): <c>--guards on</c> adds it and changes no other
/// number, and with <c>--retry on</c> too, the retry readout still reads only what validation refused. A class of its own,
/// so its decodes run beside <see cref="MatrixTests"/>' and not after them.
/// </summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class GuardRouteEvalTests
{
    [Fact]
    public void EvalWithGuardsOnAddsTheRouteAndChangesNoOtherNumber()
    {
        string dir = Path.Combine(Path.GetTempPath(), "doryn-route-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            (int Code, string Out) Run(params string[] args)
            {
                var o = new StringWriter();
                int code = CliApp.Run(args, o, new StringWriter());
                return (code, o.ToString());
            }
            string weights = Path.Combine(dir, "w.dwt");
            Assert.Equal(0, Run("init-weights", "--out", weights, "--preset", "small").Code);
            // One request: the untrained weights' plan fails validation, so the route and the retry both decode it again.
            string[] eval = ["eval", "--weights", weights, "--arm", "A0", "--split", "validation", "--limit", "1", "--decode", "masked",
                             "--threads", "1", "--dir", DatasetFixture.Directory];
            // --retry on changes no other number (MatrixTests), so its masked side stands for the run without either flag.
            var retried = JsonNode.Parse(Run([.. eval, "--retry", "on"]).Out)!;
            Assert.NotNull(retried["masked"]!["guards"]!["g2"]);
            Assert.Null(retried["guard_route"]);

            var routed = JsonNode.Parse(Run([.. eval, "--guards", "on"]).Out)!;
            Assert.Equal(retried["masked"]!.ToJsonString(), routed["masked"]!.ToJsonString());
            Assert.Null(routed["retry"]);
            var route = routed["guard_route"]!;
            Assert.Equal(1, route["routed_first"]!["all"]!.GetValue<int>());
            Assert.Equal(retried["retry"]!["refused_first"]!.GetValue<int>(), route["routed_first"]!["validation"]!.GetValue<int>());
            Assert.Equal(route["routed_first"]!["all"]!.GetValue<int>(), route["retried"]!.GetValue<int>() + route["skipped_context"]!.GetValue<int>());

            var both = JsonNode.Parse(Run([.. eval, "--retry", "on", "--guards", "on"]).Out)!;
            static string Untimed(JsonNode r) { var c = r.DeepClone().AsObject(); c.Remove("throughput_within_one_retry"); return c.ToJsonString(); }
            Assert.Equal(Untimed(retried["retry"]!), Untimed(both["retry"]!));
            Assert.Equal(route.ToJsonString(), both["guard_route"]!.ToJsonString());
            Assert.Equal(2, Run([.. eval, "--mask", "schema", "--guards", "on"]).Code);
            Assert.Equal(2, Run([.. eval, "--guards", "maybe"]).Code);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
