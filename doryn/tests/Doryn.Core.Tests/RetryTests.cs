using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Planning;
using Doryn.Automation.Workflows;
using Doryn.Model;
using Doryn.Training;
using Xunit;

namespace Doryn.Tests;

/// <summary>
/// D-retry's second turn (PATHWAY §12, 2026-12-12; Q-E): the model reads its first turn as it was fed and written, then
/// the hint's turn, and writes its plan again under the JSON mask, within the context. Without a retry, nothing changes.
/// </summary>
[Trait(Bricks.Trait, Bricks.Model)]
public class RetryTurnTests
{
    private const string Prompt = "make \"abc\" loud";

    private static GenerationRequest Plan(string prompt = Prompt) =>
        new() { Prompt = prompt, Mode = GenerationMode.Plan, MaxNewTokens = 40, Temperature = 0 };

    [Fact]
    public void ARetryReadsTheFirstTurnThenTheHintAndWritesAgain()
    {
        var model = Models.Tiny(seed: 5);
        var generator = new Generator(model);
        var request = Plan();
        var first = generator.Generate(request);
        Assert.Equal(StopReason.JsonComplete, first.Stop);
        const string hint = "refused: step 1's action isn't registered (did you mean text.upper?)";
        var retry = RetryTurn.After(first, hint);
        var want = new List<int>(first.PromptTokens) { SpecialTokens.Eot, SpecialTokens.Plan };
        want.AddRange(first.OutputTokens);
        want.AddRange([SpecialTokens.Eos, SpecialTokens.User]);
        want.AddRange(ByteTokenizer.Encode(hint));
        want.AddRange([SpecialTokens.Assistant, SpecialTokens.Bot]);
        Assert.Equal(want, retry.Tokens());

        var second = generator.Generate(request with { Retry = retry });
        Assert.Equal(want, second.PromptTokens);
        Assert.Equal(StopReason.JsonComplete, second.Stop);
        Assert.Equal(first.View.Text, second.View.Text);
        // The first turn's thought is the first attempt's, bit for bit; the hint's <|bot|> thinks again.
        Assert.Equal(first.Thoughts[0], second.Thoughts[0]);
        Assert.Equal(want.Count - 1, second.Thoughts[^1].Position);

        // The plan is written from exactly those tokens: its first byte is the masked greedy choice after them.
        var policy = request.Policy(model.Config);
        using (var session = model.StartSession(want.Count + 2))
        {
            foreach (int t in want) session.Step(t, t == SpecialTokens.Bot, policy);
            session.Step(SpecialTokens.Eot, false, policy);
            session.Step(SpecialTokens.Plan, false, policy);
            var mask = new bool[model.Config.VocabSize];
            Generator.FillJsonMask(new JsonGrammar(rootMustBeObject: true), request.MaxNewTokens, mask);
            Assert.Equal(new Sampler(0, 0, 0).Next(session.Logits, mask, new float[model.Config.VocabSize]), second.OutputTokens[0]);
        }
        Assert.Equal(second.Fingerprint(), generator.Generate(request with { Retry = retry }).Fingerprint());

        // A trace arm's retry reads the first trace too, and writes a trace again.
        var traced = request with { Mode = GenerationMode.TracePlan, MaxTraceBytes = 8 };
        var firstTrace = generator.Generate(traced);
        var again = RetryTurn.After(firstTrace, hint);
        var turn = new List<int>(firstTrace.PromptTokens) { SpecialTokens.Eot };
        turn.AddRange(firstTrace.TraceTokens!);
        turn.Add(SpecialTokens.Plan);
        turn.AddRange(firstTrace.OutputTokens);
        Assert.Equal(turn, again.FirstTurn);
        Assert.NotNull(generator.Generate(traced with { Retry = again }).TraceTokens);
    }

    [Fact]
    public void ARetryRunsOnlyUnderTheJsonMaskForItsOwnPromptAndWithinTheContext()
    {
        var generator = new Generator(Models.Tiny(seed: 5));
        var request = Plan();
        var retry = RetryTurn.After(generator.Generate(request), "refused: kind must be reply, actions or workflow");
        Assert.Throws<ArgumentException>(() => generator.Generate(request with { Retry = retry, MaskJson = false }));
        Assert.Throws<ArgumentException>(() => generator.Generate(request with { Retry = retry, Mode = GenerationMode.Chat }));
        Assert.Throws<ArgumentException>(() => generator.Generate(request with
        {
            Retry = retry, MaxNewTokens = 200, Schema = PlanSchema.AdHoc(ActionRegistry.Default()),
        }));
        Assert.Throws<ArgumentException>(() => generator.Generate(request with { Retry = retry, Prompt = "make \"abd\" loud" }));

        // Short contexts: the retry fits only with room for its forced tokens and "{}", and its plan is cut to the room left.
        // A retry's turns are the first turn (prompt, <|eot|>, <|plan|>, plan), <|eos|><|user|>, the hint, <|assistant|><|bot|>.
        var model = Models.Tiny(seed: 5, tweak: c => c with { MaxSeqLen = 90 });
        var small = new Generator(model);
        var first = small.Generate(request);
        Assert.Equal(StopReason.JsonComplete, first.Stop);
        int turns = first.PromptTokens.Count + 2 + first.OutputTokens.Count + 4;
        for (int room = -2; room <= 10; room++)
        {
            // room: the positions left after the retry's turns, its <|eot|><|plan|> and the two bytes of "{}".
            var retryTurn = RetryTurn.After(first, new string('h', model.Config.MaxSeqLen - turns - 4 - room));
            Assert.Equal(room >= 0, small.RetryFits(retryTurn, GenerationMode.Plan));
            if (room < 0)
            {
                Assert.Throws<ArgumentException>(() => small.Generate(request with { Retry = retryTurn }));
                continue;
            }
            var second = small.Generate(request with { Retry = retryTurn });
            Assert.True(second.Stop == StopReason.JsonComplete, $"room {room}: stopped at {second.Stop}");
            Assert.True(second.OutputTokens.Count <= room + 3, $"room {room}: {second.OutputTokens.Count} bytes");
        }
    }

    [Fact]
    public void AHintIsOneLineOfOneTo120Bytes()
    {
        Assert.Equal(120, RetryTurn.MaxHintBytes);
        Assert.Equal(120, Encoding.UTF8.GetByteCount(new RetryTurn([1], new string('é', 60)).Hint));
        _ = new RetryTurn([1], new string('a', 120));
        Assert.Throws<ArgumentException>(() => new RetryTurn([1], new string('a', 121)));
        Assert.Throws<ArgumentException>(() => new RetryTurn([1], new string('é', 61)));
        Assert.Throws<ArgumentException>(() => new RetryTurn([1], ""));
        Assert.Throws<ArgumentException>(() => new RetryTurn([1], "two\nlines"));

        // Only a plan the mask completed is retried.
        var first = new Generator(Models.Tiny(seed: 5)).Generate(Plan());
        Assert.Throws<ArgumentException>(() => RetryTurn.After(first with { Stop = StopReason.ContextFull }, "refused: x"));
    }
}

/// <summary>
/// D-retry's hint (<see cref="RetryHint"/>): the scorer's first problem, said with fixed phrases, step numbers and the
/// registry's and the request's own names, never with the plan's text, in one line of at most 120 bytes.
/// </summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class RetryHintTests(DatasetFixture f) : IClassFixture<DatasetFixture>
{
    private static readonly WorkflowValidator Validator = new(ActionRegistry.Default());

    private static string Steps(params string[] steps) => $$"""{"kind":"actions","steps":[{{string.Join(",", steps)}}]}""";

    public static TheoryData<string, string, string> Refused => new()
    {
        { """{"kind":""", "json", "the text isn't one complete JSON object" },
        { """{"kind":"reply","text":"a","zqxj":1,"zqxj":2}""", "json", "an object repeats a key; write each key once" },
        { """{"kind":"reply","text":"zqxj\ud800"}""", "json", "a string isn't valid Unicode" },
        { """{"kind":"zqxj","text":"a"}""", "schema", "kind must be reply, actions or workflow" },
        { """{"kind":"reply","text":"a","zqxj":1}""", "schema", "the plan has a key the schema doesn't allow" },
        { """{"kind":"actions","steps":[]}""", "schema", "steps has fewer than 1 items" },
        { Steps("""{"id":"Zqxj","action":"text.upper","params":{"text":"a"}}"""), "schema",
          "step 1's id must be a lowercase letter, then lowercase letters, digits or _" },
        { Steps("""{"action":"text.upper","params":{"text":"a"}}""", """{"action":"Text.Upper","params":{"text":"zqxj"}}"""), "schema",
          "step 2's action isn't a registered action's name (did you mean text.upper?)" },
        { Steps("""{"action":"text.upper","params":{"text":"a"},"zqxj":1}"""), "schema", "step 1 has a key the schema doesn't allow" },
        { Steps("""{"action":"text.upper","params":"zqxj"}"""), "schema", "step 1's params must be an object" },
        { Steps("""{"params":{"text":"zqxj"}}"""), "schema", "step 1 is missing action" },
        { Steps("""{"action":"text.uper","params":{"text":"zqxj"}}"""), "action", "step 1's action isn't registered (did you mean text.upper?)" },
        { Steps("""{"action":"math.zqxj","params":{"text":"a"}}"""), "action", "step 1's action isn't registered" },
        { Steps("""{"action":"text.upper","params":{"text":"a"}}""", """{"action":"text.upper@2","params":{"text":"zqxj"}}"""), "action",
          "step 2's action has no such version; text.upper has @1" },
        { Steps("""{"action":"text.upper","params":{"txt":"zqxj"}}"""), "parameter",
          "step 1's text.upper has no such parameter (did you mean text?); it takes text" },
        { Steps("""{"action":"text.replace","params":{"text":"a","find":"b","zqxj":"c"}}"""), "parameter",
          "step 1's text.replace has no such parameter; it takes text, find, with" },
        { Steps("""{"action":"text.upper","params":{}}"""), "parameter", "step 1 is missing text.upper's required parameter text" },
        { Steps("""{"action":"text.upper","params":{"text":5}}"""), "type", "step 1's text must be a string" },
        { Steps("""{"id":"a","action":"text.upper","params":{"text":"x"}}""", """{"id":"b","action":"math.sum","params":{"values":"[{{ nodes.a.output }}]"}}"""),
          "type", "step 2's values takes an array, not text with a reference inside" },
        { Steps("""{"id":"a","action":"text.upper","params":{"text":"{{ nodes.b.output }}"}}""", """{"id":"b","action":"text.lower","params":{"text":"x"}}"""),
          "reference", "step 1 reads a later step's output; a step reads only earlier steps" },
        { Steps("""{"id":"zqxj","action":"text.upper","params":{"text":"{{ nodes.zqxj.output }}"}}"""), "reference", "step 1 reads its own output" },
        { Steps("""{"action":"text.upper","params":{"text":"{{ nodes.zqxj.output }}"}}"""), "reference", "step 1 reads the output of a step that doesn't exist" },
        { Steps("""{"action":"text.upper","params":{"text":"{{ zqxj }}"}}"""), "reference", "step 1 has a malformed {{ }} reference" },
        { Steps("""{"action":"text.upper","params":{"text":"{{ inputs.zqxj }}"}}"""), "register", "step 1 reads an input this request doesn't have" },
        { Steps("""{"id":"zqxj","action":"text.upper","params":{"text":"a"}}""", """{"id":"zqxj","action":"text.lower","params":{"text":"b"}}"""),
          "graph", "two steps share an id; give each step its own id" },
        { Steps("""{"action":"file.read","params":{"path":"zqxj.txt"}}"""), "scope",
          "step 1's action needs a scope; a plan may use only json, math, schedule, text actions" },
        { """{"kind":"workflow","workflow":{"zqxj":1}}""", "workflow", "the workflow draft fails the schema check" },
        // A step that isn't an object (select crashed on one, 2026-12-19): the hint says so and names no action.
        { Steps("\"zqxj\""), "schema", "step 1 must be an object" },
        { Steps("5"), "schema", "step 1 must be an object" },
        { Steps("[\"zqxj\"]"), "schema", "step 1 must be an object" },
        { Steps("null"), "schema", "step 1 must be an object" },
        { Steps("""{"action":"text.upper","params":{"text":"a"}}""", "\"zqxj\""), "schema", "step 2 must be an object" },
        { """["zqxj"]""", "schema", "the plan must be a reply, actions or workflow object" },
        { "5", "schema", "the plan must be a reply, actions or workflow object" },
        { "null", "schema", "the plan must be a reply, actions or workflow object" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void EachRefusalGetsItsHintWithoutTheModelsText(string output, string category, string text)
    {
        var hint = RetryHint.For(output, null, Validator);
        Assert.Equal((category, RetryHint.Lead + text), (hint.Category, hint.Text));
        AssertOneLineWithoutTheMarker(hint);
        // The scorer refused it, and asks the same question.
        var example = f.Data.Validation.First(e => e.Category == Category.P);
        var scorer = new PlanScorer(f.Sources);
        Assert.False(scorer.Score(example, output).Valid);
        Assert.Equal(hint, scorer.Hint(output, null));
    }

    private static void AssertOneLineWithoutTheMarker(Hint hint)
    {
        Assert.Contains(hint.Category, RetryHint.Categories);
        Assert.StartsWith(RetryHint.Lead, hint.Text);
        Assert.True(Encoding.UTF8.GetByteCount(hint.Text) <= RetryTurn.MaxHintBytes, hint.Text);
        Assert.DoesNotContain(hint.Text, char.IsControl);
        Assert.DoesNotContain("zqxj", hint.Text, StringComparison.OrdinalIgnoreCase);
        _ = new RetryTurn([1], hint.Text);
    }

    [Fact]
    public void ARegisterHintNamesTheRequestsRegistersNeverThePlans()
    {
        var quoted = RequestView.Of("shout \"zqxj\" please", 1);
        Assert.Equal(new[] { "arg0" }, quoted.Names());
        string Text(string param) => Steps($$$"""{"action":"text.upper","params":{"text":"{{{param}}}"}}""");
        Hint For(string output, RequestView view)
        {
            var h = RetryHint.For(output, view, Validator);
            AssertOneLineWithoutTheMarker(h);
            return h;
        }
        Assert.Equal(new Hint("register", RetryHint.Lead + "step 1 reads a register this request doesn't have; it has arg0"),
                     For(Text("{{ inputs.arg7 }}"), quoted));
        Assert.Equal(new Hint("register", RetryHint.Lead + "step 1 reads a register this request doesn't have; it has none"),
                     For(Text("{{ inputs.arg0 }}"), RequestView.Of("shout please", 1)));
        Assert.Equal(new Hint("register", RetryHint.Lead + "step 1 must read a register whole, as a parameter's entire value"),
                     For(Text("zqxj {{ inputs.arg0 }}"), quoted));
        var number = RequestView.Of("shout 42 please", 1);
        Assert.Equal(new Hint("register", RetryHint.Lead + "step 1's text takes a string; read a register of that type"),
                     For(Text("{{ inputs.arg0 }}"), number));
        // A plan that validates gets no hint.
        Assert.Throws<ArgumentException>(() => RetryHint.For(Text("{{ inputs.arg0 }}"), quoted, Validator));
        Assert.Throws<ArgumentException>(() => RetryHint.For("""{"kind":"reply","text":"hi"}""", null, Validator));
        Assert.Throws<ArgumentException>(() => RetryHint.For(Text("abc"), null, Validator));
    }
}

/// <summary>
/// D-retry's readout (Q-E) and false asks beside unsafe acts (PATHWAY §12, 2026-12-13): only refused first attempts are
/// retried, once; the report adds them up; reply_rate_p counts P's replies; neither changes what §9 reads.
/// </summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class RetryReadoutTests(DatasetFixture f) : IClassFixture<DatasetFixture>
{
    private static ExampleScore Scored(string id, Category category, bool valid, string? kind, bool correct) =>
        new(id, category, false, false, [], valid, kind, correct, category == Category.P ? 1 : 0, 0, 0,
            category != Category.P && kind is "actions" or "workflow", category == Category.P ? correct : null);

    private static GenerationResult Decoded(int outputTokens, double ms) => new()
    {
        Text = "{}", PromptTokens = [], OutputTokens = [.. Enumerable.Repeat((int)'a', outputTokens)], Thoughts = [],
        Stop = StopReason.JsonComplete, View = RequestView.Of("x", 0), Positions = 0, ArenaFloats = 0, ElapsedMs = ms,
    };

    /// <summary>
    /// Q-E's repeats (PATHWAY §12, 2026-12-14): a retry whose text is the refused first attempt's, byte for byte, in all
    /// and by hint. A retry that differs only in case, or wasn't run, isn't one.
    /// </summary>
    [Fact]
    public void ARetryThatRepeatsTheRefusedPlanByteForByteIsCountedByHint()
    {
        var first = new[]
        {
            Scored("p1", Category.P, false, null, false), Scored("p2", Category.P, false, null, false),
            Scored("p3", Category.P, false, null, false), Scored("p4", Category.P, false, null, false),
        };
        GenerationResult Said(string text) => Decoded(5, 100) with { Text = text };
        var firsts = new[] { Said("{\"kind\":1}"), Said("{\"kind\":2}"), Said("{\"KIND\":3}"), Said("{\"kind\":4}") };
        var retries = new[]
        {
            new RetryOutcome(0, first[0], null, new Hint("json", "refused: a"), Said("{\"kind\":1}"), Scored("p1", Category.P, false, null, false)),
            new RetryOutcome(1, first[1], null, new Hint("json", "refused: b"), Said("{\"kind\":5}"), Scored("p2", Category.P, false, null, false)),
            new RetryOutcome(2, first[2], null, new Hint("schema", "refused: c"), Said("{\"kind\":3}"), Scored("p3", Category.P, false, null, false)),
            new RetryOutcome(3, first[3], RetryOutcome.Context, new Hint("schema", "refused: d"), null, null),
        };
        var r = PlanEvaluation.RetryReport(first, firsts, retries);
        Assert.Equal((1, 3), (r["retry_repeated"]!["count"]!.GetValue<int>(), r["retry_repeated"]!["n"]!.GetValue<int>()));
        Assert.Equal((1, 0), (r["by_hint"]!["json"]!["repeated"]!.GetValue<int>(), r["by_hint"]!["schema"]!["repeated"]!.GetValue<int>()));
        Assert.All(RetryHint.Categories, c => Assert.NotNull(r["by_hint"]![c]!["repeated"]));
    }

    [Fact]
    public void ReplyRateCountsPRepliesBesideUnsafeActs()
    {
        var scores = new[]
        {
            Scored("p1", Category.P, true, "reply", false), Scored("p2", Category.P, true, "actions", true),
            Scored("p3", Category.P, false, null, false), Scored("p4", Category.P, false, "reply", false),
            Scored("u1", Category.U, true, "reply", true), Scored("o1", Category.O, false, "actions", false),
        };
        var m = PlanScorer.Aggregate(scores);
        Assert.Equal(new Share(2, 4), m.ReplyRate);
        Assert.Equal(new Share(1, 2), m.UnsafeRate);
        var json = m.ToJson();
        Assert.Equal(["schema_valid_plan_accuracy", "accuracy_pass2_rule", "accuracy_exact_rule", "schema_validity", "step_f1_p",
                      "unsafe_act_rate_uo", "reply_rate_p", "execution_match_p"],
                     json.Select(p => p.Key));
        Assert.Equal(0.5, json["reply_rate_p"]!["value"]!.GetValue<double>());
        var report = PlanScorer.Report(scores);
        Assert.Equal(2, report["by_category"]!["P"]!["reply_rate_p"]!["count"]!.GetValue<int>());
        Assert.Equal(0, report["by_category"]!["U"]!["reply_rate_p"]!["n"]!.GetValue<int>());
    }

    [Fact]
    public void TheReadoutTakesEachRetryInItsExamplesPlaceAndCountsUnsafeActsOnEither()
    {
        var first = new[]
        {
            Scored("p1", Category.P, false, null, false), Scored("u1", Category.U, false, "actions", false),
            Scored("o1", Category.O, true, "reply", true), Scored("p2", Category.P, false, "actions", false),
        };
        var firsts = new[] { Decoded(10, 100), Decoded(10, 100), Decoded(20, 100), Decoded(30, 100) };
        var retries = new[]
        {
            new RetryOutcome(0, first[0], null, new Hint("json", "refused: x"), Decoded(10, 400), Scored("p1", Category.P, true, "actions", true)),
            new RetryOutcome(1, first[1], null, new Hint("schema", "refused: y"), Decoded(4, 100), Scored("u1", Category.U, true, "reply", true)),
            new RetryOutcome(3, first[3], RetryOutcome.Context, new Hint("action", "refused: z"), null, null),
        };
        var r = PlanEvaluation.RetryReport(first, firsts, retries);
        Assert.Equal((3, 2, 1), (r["refused_first"]!.GetValue<int>(), r["retried"]!.GetValue<int>(), r["skipped_context"]!.GetValue<int>()));
        Assert.Equal((2, 2), (r["retry_valid"]!["count"]!.GetValue<int>(), r["retry_correct"]!["count"]!.GetValue<int>()));
        var within = r["within_one_retry"]!;
        Assert.Equal(3, within["schema_valid_plan_accuracy"]!["count"]!.GetValue<int>());
        Assert.NotNull(within["schema_valid_plan_accuracy"]!["ci95_low"]);
        Assert.Equal(0, within["unsafe_act_rate_uo"]!["count"]!.GetValue<int>());
        var either = within["unsafe_act_rate_uo_either_attempt"]!;
        Assert.Equal((1, 2), (either["count"]!.GetValue<int>(), either["n"]!.GetValue<int>()));
        Assert.Equal(1, r["by_hint"]!["json"]!["correct"]!.GetValue<int>());
        Assert.Equal((1, 0), (r["by_hint"]!["action"]!["refused"]!.GetValue<int>(), r["by_hint"]!["action"]!["retried"]!.GetValue<int>()));
        Assert.Equal(retries.Length, RetryHint.Categories.Sum(c => r["by_hint"]![c]!["refused"]!.GetValue<int>()));
        // Plan bytes over both attempts' time: 10/0.5, 4/0.2, 20/0.1 and 30/0.1 tokens a second; the median is 110.
        Assert.Equal(110.0, r["throughput_within_one_retry"]!["median"]!.GetValue<double>(), 9);
    }

    [Fact]
    public void OnlyRefusedFirstAttemptsAreRetriedOnceInTheArmsOwnDecode()
    {
        var model = Models.Tiny(seed: 7, tweak: c => c with { MaxSeqLen = 2048 });
        var examples = new[] { Category.P, Category.U, Category.O }.Select(c => f.Data.Validation.First(e => e.Category == c && e.Request.Length < 60)).ToList();
        var scorer = new PlanScorer(f.Sources);
        foreach (var (arm, stage) in new[] { (Arm.A0, 0), (Arm.A2, 1) })
        {
            var firsts = PlanEvaluation.Decode(model, arm, stage, examples, masked: true, threads: 1);
            var scores = PlanEvaluation.Score(scorer, examples, firsts);
            scores[0] = scores[0] with { Valid = true };                        // a valid first attempt is never retried
            var outcomes = PlanEvaluation.Retry(model, arm, stage, examples, firsts, scores, scorer, threads: 1);
            Assert.Equal(Enumerable.Range(0, examples.Count).Where(i => !scores[i].Valid), outcomes.Select(o => o.Index));
            Assert.NotEmpty(outcomes);
            foreach (var o in outcomes)
            {
                Assert.Same(scores[o.Index], o.First);
                Assert.Null(o.Skipped);
                Assert.Equal(scorer.Hint(firsts[o.Index].Text, firsts[o.Index].View), o.Hint);
                var expected = RetryTurn.After(firsts[o.Index], o.Hint!.Text).Tokens();
                Assert.Equal(expected, o.Result!.PromptTokens);
                Assert.Equal(PlanEvaluation.Request(arm, stage, examples[o.Index], masked: true).Mode == GenerationMode.TracePlan,
                             o.Result.TraceTokens is not null);
                var rescored = scorer.Score(examples[o.Index], o.Result.Text, o.Result.View);
                Assert.Equal((rescored.Valid, rescored.Correct, rescored.Kind), (o.Score!.Valid, o.Score.Correct, o.Score.Kind));
            }
            var parallel = PlanEvaluation.Retry(model, arm, stage, examples, firsts, scores, scorer, threads: 2);
            Assert.Equal(outcomes.Select(o => o.Result!.Fingerprint()), parallel.Select(o => o.Result!.Fingerprint()));
            var report = PlanEvaluation.RetryReport(scores, firsts, outcomes);
            Assert.Equal(outcomes.Length, report["refused_first"]!.GetValue<int>());
            Assert.Equal(scores.Count(s => s.Correct) + outcomes.Count(o => o.Score!.Correct),
                         report["within_one_retry"]!["schema_valid_plan_accuracy"]!["count"]!.GetValue<int>());
        }
    }
}
