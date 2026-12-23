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
/// PATHWAY_NEXT §7 item 5's training side: each example's view and its gold in register form, written from the
/// generator's own annotations (§2.6); gate 6's check that the extractor finds exactly the annotated spans; the scorer
/// reading each decode in the view it read; and a view-1 model that trains and decodes on the same text. Train and
/// validation only, never test.
/// </summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class RegisterFormTests(DatasetFixture f) : IClassFixture<DatasetFixture>
{
    private const string Prototype = "results/post-t2b/registers";
    private const int View = RegisterExtractor.Version;
    private static readonly ModelConfig Tiny = ModelConfig.Tiny with { WeightType = WeightDType.F32 };

    private static JsonNode Load(string name) => JsonNode.Parse(File.ReadAllText(Path.Combine(Prototype, name), Encoding.UTF8))!;

    private static string Sha(IEnumerable<string> texts) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", texts)))).ToLowerInvariant();

    private static int Bytes(IEnumerable<string> texts) => texts.Sum(Encoding.UTF8.GetByteCount);

    private static int Count(string text, string of)
    {
        int n = 0;
        for (int at = text.IndexOf(of, StringComparison.Ordinal); at >= 0; at = text.IndexOf(of, at + of.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    private Example First(string family) => f.Data.Validation.First(e => e.Family == family);

    /// <summary>Examples short enough for Tiny's 256 positions as A0 sequences in view 1, a few of each category.</summary>
    private List<Example> Short(int perCategory) =>
        [.. Enum.GetValues<Category>().SelectMany(c => f.Data.Train
            .Where(e => e.Category == c && TrainingPlan.Sequence(Arm.A0, 0, f.Generator.InView(e, View)).Length <= 200)
            .Take(perCategory))];

    /// <summary>
    /// The C# register form is the prototype's (plans_hash.py, rewrite.py): every view, byte for byte, and every gold plan
    /// but those whose request holds one value in two registers. rewrite.py maps a literal to the last register holding
    /// its value, which there can name another register than the annotation marks; the C# plan names the annotation's
    /// (§2.6), and those plans read the annotated spans. The byte and reference counts, §2.6's figures, agree on all.
    /// </summary>
    [Theory]
    [InlineData("train")]
    [InlineData("validation")]
    public void TheRegisterFormIsThePrototypesPlansAndViews(string split) =>
        CheckPrototypeForm(f.Generator, split == "train" ? f.Data.Train : f.Data.Validation, Prototype, split, split == "train" ? 42 : 15, "^sum-scale");

    /// <summary>
    /// <see cref="TheRegisterFormIsThePrototypesPlansAndViews"/>'s checks on any data: the prototype's files in
    /// <paramref name="directory"/>, <paramref name="ambiguousCount"/> plans with a value in two registers, each of a
    /// family matching <paramref name="familyPattern"/>.
    /// </summary>
    internal static void CheckPrototypeForm(DataGenerator generator, IReadOnlyList<Example> examples, string directory, string split,
                                            int ambiguousCount, string familyPattern)
    {
        JsonNode Load(string name) => JsonNode.Parse(File.ReadAllText(Path.Combine(directory, name), Encoding.UTF8))!;
        var p = examples.Where(e => e.Category == Category.P).ToList();
        var viewed = p.Select(e => generator.InView(e, View)).ToList();
        var hashes = Load($"{split}-plans.json");
        var ambiguous = hashes["ambiguous"]!.AsArray().Select(x => x!.GetValue<string>()).ToHashSet();
        Assert.Equal(hashes["P"]!.GetValue<int>(), p.Count);
        Assert.Equal(hashes["views_sha256"]!.GetValue<string>(), Sha(viewed.Select(e => e.Request)));
        Assert.Equal(hashes["plans_sha256"]!.GetValue<string>(), Sha(viewed.Where(e => !ambiguous.Contains(e.Id)).Select(e => e.Output)));
        var counts = Load($"{split}-rewrite.json");
        Assert.Equal(counts["P"]!.GetValue<int>(), p.Count);
        Assert.Equal(counts["plan_bytes_before"]!.GetValue<int>(), Bytes(p.Select(e => e.Output)));
        Assert.Equal(counts["plan_bytes_after"]!.GetValue<int>(), Bytes(viewed.Select(e => e.Output)));
        Assert.Equal(counts["request_bytes"]!.GetValue<int>(), Bytes(p.Select(e => e.Request)));
        Assert.Equal(counts["view_bytes"]!.GetValue<int>(), Bytes(viewed.Select(e => e.Request)));
        Assert.Equal(counts["register_references"]!.GetValue<int>(), viewed.Sum(e => Count(e.Output, "{{ inputs.")));
        Assert.All(viewed, e => Assert.Equal(View, e.View));

        // The ambiguous plans are exactly those with a value in two registers: a sum's number that is also its divisor.
        var shared = p.Where(e => RequestView.Of(e.Request, View).Registers
            .GroupBy(r => r.Type == RegisterType.Number ? "n" + JsonValues.ToCompact(r.Value) : r.IsJson ? "j" + r.Text : "s" + r.Value.GetValue<string>())
            .Any(g => g.Count() > 1)).Select(e => e.Id).ToHashSet();
        Assert.Equal(ambiguous.Order(StringComparer.Ordinal), shared.Order(StringComparer.Ordinal));
        Assert.Equal(ambiguousCount, ambiguous.Count);
        foreach (var e in p.Where(e => ambiguous.Contains(e.Id)))
        {
            Assert.Matches(familyPattern, e.Family);
            var view = RequestView.Of(e.Request, View);
            var steps = ((ActionsPlan)ActionPlan.Parse(JsonValues.Parse(generator.InView(e, View).Output), out _)!).Steps;
            Register Read(JsonNode? template) => view.Registers.Single(r => template!.GetValue<string>() == $"{{{{ inputs.{r.Input} }}}}");
            bool In(Register r, string slot) => e.Values.Single(v => v.Slot == slot) is var v && v.Start <= r.Start && r.Start + r.Length <= v.Start + v.Length;
            Assert.All(steps[0].Params["values"]!.AsArray(), x => Assert.True(In(Read(x), "numbers"), e.Id));
            Assert.True(In(Read(steps[1].Params["variables"]!["k"]), "k"), e.Id);
        }
    }

    /// <summary>
    /// Gate 6's check of the generator's annotations against the extractor (PATHWAY §12, 2026-12-12): every example of
    /// every category goes into view 1, which refuses a register outside the annotated spans, a register slot that isn't
    /// one register, a list without one register per item and a literal slot with any. Every P gold plan in register
    /// form reads every register of its request, declares them, passes the ad-hoc checks and runs to the expected
    /// output; read without its registers, it fails.
    /// </summary>
    [Fact]
    public void EveryExampleGoesIntoViewOneAndEveryPlanRunsOnItsRegisters()
    {
        var (p, read) = RunInViewOne(f.Generator, f.Readable);
        Assert.Equal(12_800 + 800, p);
        Assert.Equal(Load("train-rewrite.json")["register_references"]!.GetValue<int>()
                     + Load("validation-rewrite.json")["register_references"]!.GetValue<int>(), read);
    }

    /// <summary>
    /// <see cref="EveryExampleGoesIntoViewOneAndEveryPlanRunsOnItsRegisters"/>'s checks on any examples: the P examples
    /// seen and the registers their plans read.
    /// </summary>
    internal static (int P, int Read) RunInViewOne(DataGenerator generator, IEnumerable<Example> examples)
    {
        var registry = ActionRegistry.Default();
        var validator = new WorkflowValidator(registry);
        var executor = new WorkflowExecutor(registry);
        int p = 0, read = 0;
        foreach (var e in examples)
        {
            var viewed = generator.InView(e, View);
            var view = RequestView.Of(e.Request, View);
            Assert.Equal((view.Text, e.Id, e.ExpectedOutput?.ToJsonString()), (viewed.Request, viewed.Id, viewed.ExpectedOutput?.ToJsonString()));
            if (e.Category != Category.P)
            {
                Assert.Equal(e.Output, viewed.Output);
                continue;
            }
            p++;
            var plan = (ActionsPlan)ActionPlan.Parse(JsonValues.Parse(viewed.Output), out _)!;
            var names = AdHocChain.InputsRead(plan.Steps);
            Assert.All(view.Registers, r => Assert.True(names.Contains(r.Input) || names.Contains(r.TextInput), $"{e.Id}: ${r.Index} unread"));
            read += names.Count;
            var run = DataGenerator.RunPlan(viewed.Output, validator, executor, view);
            Assert.True(run.Ok, $"{e.Id}: {run.Problem}");
            Assert.True(JsonValues.DeepEquals(e.ExpectedOutput, run.Output), e.Id);
            if (names.Count > 0 && e.Split == Split.Validation)
                Assert.False(DataGenerator.RunPlan(viewed.Output, validator, executor).Ok, e.Id);
        }
        return (p, read);
    }

    /// <summary>A literal stays a literal: separator names and expressions, and the request with no register at all.</summary>
    [Fact]
    public void SeparatorNamesAndExpressionsStayLiteral()
    {
        var concat = f.Generator.InView(First("concat"), View);
        Assert.Matches("^\\{\"kind\":\"actions\",\"steps\":\\[\\{\"id\":\"a\",\"action\":\"text.concat@1\",\"params\":\\{\"parts\":\\[(\"\\{\\{ inputs.arg[0-9] \\}\\}\",?)+\\],\"separator\":\"[^{]+\"\\}\\}\\]\\}$",
                       concat.Output);
        var eval = First("eval");
        Assert.Empty(RequestView.Of(eval.Request, View).Registers);
        Assert.Equal((eval.Request, eval.Output), (f.Generator.InView(eval, View).Request, f.Generator.InView(eval, View).Output));
        var scale = f.Generator.InView(First("sum-scale"), View);
        var steps = ((ActionsPlan)ActionPlan.Parse(JsonValues.Parse(scale.Output), out _)!).Steps;
        Assert.Matches("^total [-+*/] k$", steps[1].Params["expr"]!.GetValue<string>());
        Assert.Equal(["total", "k"], steps[1].Params["variables"]!.AsObject().Select(kv => kv.Key));
        Assert.Matches("^\\{\\{ inputs.arg[0-9]+ \\}\\}$", steps[1].Params["variables"]!["k"]!.GetValue<string>());
        var parse = f.Generator.InView(First("parse-get"), View);
        Assert.Contains("\"text\":\"{{ inputs.arg0_text }}\"", parse.Output);
    }

    /// <summary>Annotations the extractor doesn't find, and values a register doesn't hold, are refused, never repaired.</summary>
    [Fact]
    public void AnnotationsTheExtractorDisagreesWithAreRefused()
    {
        void Refused(Example x, string message) =>
            Assert.Contains(message, Assert.Throws<DataException>(() => f.Generator.InView(x, View)).Message);
        var replace = First("replace");
        var with = replace.Values.Single(v => v.Slot == "with");
        Refused(replace with { Values = [.. replace.Values.Where(v => v != with)] }, "isn't an annotated value");
        Refused(replace with { Values = [.. replace.Values.Select(v => v == with ? v with { Slot = "expr" } : v)] }, "is spelled in words");
        Refused(replace with { Values = [.. replace.Values.Select(v => v == with ? v with { Text = "\"not it\"" } : v)] }, "isn't slot 'with''s value");
        var concat = First("concat");
        var sep = concat.Values.Single(v => v.Slot == "sep");
        Refused(concat with { Values = [.. concat.Values.Select(v => v == sep ? v with { Slot = "text" } : v)] }, "isn't one register");
        var parts = concat.Values.Single(v => v.Slot == "parts");
        Refused(concat with { Values = [.. concat.Values.Select(v => v == parts ? v with { Text = "\"more\", " + v.Text } : v)] }, "items and");
        var parse = First("parse-get");
        var json = parse.Values.Single(v => v.Slot == "jsontext");
        Refused(parse with { Values = [.. parse.Values.Select(v => v == json ? v with { Text = "{\"other\":1}" } : v)] }, "isn't slot 'jsontext''s value");
        Refused(f.Generator.InView(replace, View), "already in request view 1");
        var u = f.Data.Validation.First(e => e.Category == Category.U);
        Assert.Contains("only a P example", Assert.Throws<DataException>(() => f.Generator.RegisterForm(u, RequestView.Of(u.Request, View))).Message);
        Assert.Contains("another request", Assert.Throws<DataException>(() => f.Generator.RegisterForm(replace, RequestView.Of(concat.Request, View))).Message);
        Assert.Same(replace, f.Generator.InView(replace, RequestView.Raw));
    }

    /// <summary>
    /// The scorer reads an output in the view its decode read: view 1's gold is the register form, whose chain declares
    /// the registers; the literal plan still runs to the expected output but isn't view 1's gold; the register form read
    /// as view 0 reads undeclared inputs. <see cref="PlanEvaluation.Score"/> passes each decode's own view.
    /// </summary>
    [Fact]
    public void TheScorerReadsEachOutputInTheViewItsDecodeRead()
    {
        var scorer = new PlanScorer(f.Sources);
        var p = f.Data.Validation.Where(e => e.Category == Category.P).Where((_, i) => i % 10 == 0).ToList();
        foreach (var e in p)
        {
            var view = RequestView.Of(e.Request, View);
            string gold = f.Generator.RegisterForm(e, view);
            var s = scorer.Score(e, gold, view);
            Assert.True(s.Valid && s.Correct && s.ExecutionMatch == true && s.MatchedSteps == s.GoldSteps, e.Id);
            var literal = scorer.Score(e, e.Output, view);
            Assert.True(literal.Valid && literal.ExecutionMatch == true, e.Id);
            Assert.Equal(view.Registers.Count == 0, literal.Correct);
            var raw = scorer.Score(e, gold, RequestView.Of(e.Request, RequestView.Raw));
            Assert.Equal(view.Registers.Count == 0, raw.Valid || raw.Correct || raw.ExecutionMatch == true);
            var before = scorer.Score(e, e.Output);
            Assert.Equal((true, true, true), (before.Valid, before.Correct, before.ExecutionMatch == true));
        }
        GenerationResult Decode(Example e, string text, int view) => new()
        {
            Text = text, PromptTokens = [], OutputTokens = [], Thoughts = [], Stop = StopReason.JsonComplete, Positions = 0, ArenaFloats = 0,
            ElapsedMs = 0, View = RequestView.Of(e.Request, view),
        };
        var scores = PlanEvaluation.Score(scorer, p, [.. p.Select(e => Decode(e, f.Generator.RegisterForm(e, RequestView.Of(e.Request, View)), View))]);
        Assert.All(scores, s => Assert.True(s.Correct, s.Id));
        scores = PlanEvaluation.Score(scorer, p, [.. p.Select(e => Decode(e, e.Output, RequestView.Raw))]);
        Assert.All(scores, s => Assert.True(s.Correct, s.Id));

        var replace = First("replace");
        Assert.Contains("the view is the decode's", Assert.Throws<DataException>(() => scorer.Score(f.Generator.InView(replace, View), "{}")).Message);
        Assert.Contains("another request", Assert.Throws<DataException>(() => scorer.Score(replace, "{}", RequestView.Of("x", View))).Message);
    }

    /// <summary>
    /// A view-1 model trains on the view's text and decodes the same text: the generator's prompt tokens are the training
    /// sequence's, and its result carries view 1 for the scorer. Examples of another view than the model's are refused by
    /// the trainer, by a checkpoint and by the validation curve; a decode takes the generated request only.
    /// </summary>
    [Fact]
    public void AViewOneModelDecodesWhatItTrainedOn()
    {
        var raw = Short(2);
        var viewed = raw.Select(e => f.Generator.InView(e, View)).ToList();
        var options = new TrainerOptions { Arm = Arm.A0, Seed = 2026, Steps = 2, BatchSize = 4, Threads = 1, Manifest = "0123456789abcdef" };
        var config = Tiny with { RequestView = View };
        var t = new Trainer(config, options, viewed);
        t.TrainStep();
        Assert.Contains("reads request view 1", Assert.Throws<ArgumentException>(() => new Trainer(config, options, raw)).Message);
        Assert.Contains("reads request view 0", Assert.Throws<ArgumentException>(() => new Trainer(Tiny, options, viewed)).Message);
        byte[] checkpoint = TrainingCheckpoint.Serialize(t);
        Assert.Equal(1, TrainingCheckpoint.Deserialize(checkpoint, viewed, 1).Step);
        Assert.Contains("reads request view 1", Assert.Throws<InvalidDataException>(() => TrainingCheckpoint.Deserialize(checkpoint, raw, 1)).Message);

        var weights = t.Model.ToWeights(WeightDType.F32, t.Provenance(averaged: false), trained: true);
        using var file = WeightFile.FromBytes(WeightFileWriter.Serialize(weights));
        Assert.Equal(View, file.Weights.Config.RequestView);
        var generator = new Generator(new RecurrentModel(file.Weights));
        var p = raw.First(e => e.Category == Category.P);
        var r = generator.Generate(PlanEvaluation.Request(Arm.A0, 0, p, masked: true) with { MaxNewTokens = 24 });
        var trained = TrainingPlan.Sequence(Arm.A0, 0, viewed[raw.IndexOf(p)]);
        Assert.Equal((View, viewed[raw.IndexOf(p)].Request), (r.View.Version, r.View.Text));
        Assert.Equal(trained.Tokens.Take(r.PromptTokens.Count), r.PromptTokens);
        Assert.Contains("the generator applies", Assert.Throws<DataException>(() => PlanEvaluation.Request(Arm.A0, 0, viewed[0], masked: true)).Message);

        string dir = Path.Combine(Path.GetTempPath(), "doryn-view-" + Guid.NewGuid().ToString("N"));
        try
        {
            var run = TrainingRun.Open(dir, config, options, viewed);
            Assert.Contains("reads request view 1", Assert.Throws<ArgumentException>(() => run.Run(raw.Take(2).ToList(), maxSteps: 1)).Message);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// <c>train --request-view 1</c> gives the run's model view 1 and trains it on the view's text; the view is part of
    /// the config, so a run directory resumes only under it; a view this build lacks is a usage error.
    /// </summary>
    [Fact]
    public void TrainTakesTheViewFromTheCommandLineAndResumesOnlyUnderIt()
    {
        string dir = Path.Combine(Path.GetTempPath(), "doryn-view-cli-" + Guid.NewGuid().ToString("N"));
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
            var options = new TrainerOptions { Arm = Arm.A0, Seed = 2026, Steps = 1, Threads = 1, Manifest = DataManifest.ShortHash(f.CommittedManifest) };
            var trainer = new Trainer(Tiny with { RequestView = View }, options, Short(2).Select(e => f.Generator.InView(e, View)).ToList());
            trainer.TrainStep();
            TrainingCheckpoint.Write(trainer, Path.Combine(dir, TrainingRun.CheckpointFile));

            string[] train = ["train", "--arm", "A0", "--steps", "1", "--out", dir, "--config", "tiny", "--threads", "1", "--dir", DatasetFixture.Directory];
            var (code, output, err) = Run([.. train, "--request-view", "1"]);
            Assert.True(code == 0, err);
            var summary = JsonNode.Parse(output[output.IndexOf('{')..])!;
            Assert.Equal((1, true), (summary["request_view"]!.GetValue<int>(), summary["finished"]!.GetValue<bool>()));

            foreach (var other in new[] { train, [.. train, "--request-view", "0"], [.. train, "--request-view", "2"] })
            {
                (code, _, err) = Run(other);
                Assert.Equal(1, code);
                Assert.Contains("reads request view 1", err);
            }
            foreach (string bad in new[] { "3", "-1", "abc" })
            {
                (code, _, err) = Run([.. train, "--request-view", bad]);
                Assert.Equal(2, code);
                Assert.Contains("--request-view", err);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
