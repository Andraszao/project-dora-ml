using System.Text;
using Doryn.Automation.Planning;
using Doryn.Model;
using Doryn.PostHorizon.W0_Seam;
using Doryn.Training;
using Xunit;

namespace Doryn.PostHorizon.W1D_LossMask;

/// <summary>Pass 2's data and the measurement over its validation split in views 1 and 0, computed once for this brick's tests.</summary>
public static class LossMaskShared
{
    public const string Brick = "W1D_LossMask";

    /// <summary>Names a file to write the measurement's tables to (outside the repository); unset, nothing is written.</summary>
    public const string ResultsVariable = "W1D_LOSSMASK_RESULTS";

    public static readonly int[] Views = [1, 0];

    private static readonly Lazy<PhData> LoadedData = new(() => PhData.Load());
    private static readonly Lazy<LossMaskMeasurement> Measured = new(() => LossMaskMeasurement.Of(Data, Views));

    public static PhData Data => LoadedData.Value;
    public static LossMaskMeasurement Measurement => Measured.Value;

    /// <summary>The output with each forced byte shown as '.', every free byte as itself.</summary>
    public static string Shown(string output, IReadOnlyList<bool> forced)
    {
        var bytes = Encoding.UTF8.GetBytes(output);
        Assert.Equal(bytes.Length, forced.Count);
        return Encoding.ASCII.GetString(bytes.Select((b, i) => forced[i] ? (byte)'.' : b).ToArray());
    }

    public static Example First(Category category) => Data.Validation.First(e => e.Category == category);

    /// <summary>One sequence per category, the shortest in view 1 (so each fits the tiny model's context).</summary>
    public static IEnumerable<MaskedSequence> Shortest(Arm arm = Arm.A0, int stage = 0, bool on = true) =>
        LossMaskMeasurement.Categories.Select(c => Data.Validation.Where(e => e.Category == c)
            .Select(e => SchemaForcedMaskBuilder.For(Data, e, 1, arm, stage, on)).MinBy(m => m.Built.Length)!);
}

/// <summary>
/// The builder on hand-made outputs, against patterns worked out from the schema (PlanGrammar's remarks, B-16): the
/// fixed text is forced, and the kind's first byte, an action name up to the byte that makes it unique, each value, a
/// register choice among two or more, whether another step follows and a reply's text are free.
/// </summary>
[Trait("Brick", "W1D_LossMask")]
public class BuilderTests
{
    private const string Reply = "{\"kind\":\"reply\",\"text\":\"ok\"}";
    private const string Plan = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.upper@1\",\"params\":{\"text\":\"hi\"}}]}";
    private const string PlanArg0 = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.upper@1\",\"params\":{\"text\":\"{{ inputs.arg0 }}\"}}]}";
    private const string PlanArg1 = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.upper@1\",\"params\":{\"text\":\"{{ inputs.arg1 }}\"}}]}";

    private static RequestView View0(string request = "x") => RequestView.Of(request, RequestView.Raw);

    [Fact]
    public void AReplyLosesItsSkeletonAndKeepsItsKindByteAndEveryByteOfItsText()
    {
        // {"kind":" forced; r free (reply, actions or workflow); eply" ,"text":" forced; the text and its closing quote free; } forced.
        Assert.Equal(".........r..............ok\".", LossMaskShared.Shown(Reply, SchemaForcedMaskBuilder.ForcedBytes(Reply, View0())));
    }

    [Fact]
    public void AnActionNameIsFreeOnlyUpToTheByteThatMakesItUnique()
    {
        // 't' chooses among the text.* actions, "ext." is forced, 'u' picks upper, "pper@1"" is forced; the value's opening
        // quote is forced (a string parameter), its text and closing quote free; ']' or ',' decides another step.
        Assert.Equal(".........a.....................................t....u..........................hi\"..].",
                     LossMaskShared.Shown(Plan, SchemaForcedMaskBuilder.ForcedBytes(Plan, View0())));
    }

    [Fact]
    public void ARegisterIsForcedOnlyWhenItIsTheOnlyOneThatFits()
    {
        var one = RequestView.Of("upper \"hi\"", 1);
        Assert.Equal([RegisterType.String], one.Registers.Select(r => r.Type));
        Assert.Equal(".........a.....................................t....u..........................{{..................].",
                     LossMaskShared.Shown(PlanArg0, SchemaForcedMaskBuilder.ForcedBytes(PlanArg0, one)));
        var two = RequestView.Of("upper \"hi\" or \"yo\"", 1);
        Assert.Equal([RegisterType.String, RegisterType.String], two.Registers.Select(r => r.Type));
        // Two string registers: the digit is the argument's choice and stays scored.
        Assert.Equal(".........a.....................................t....u..........................{{...........1......].",
                     LossMaskShared.Shown(PlanArg1, SchemaForcedMaskBuilder.ForcedBytes(PlanArg1, two)));
    }

    [Fact]
    public void TheBudgetIsTheDecodersAndATightOneForcesMore()
    {
        int length = Encoding.UTF8.GetByteCount(Reply);
        var free = SchemaForcedMaskBuilder.ForcedBytes(Reply, View0());
        Assert.Equal(free, SchemaForcedMaskBuilder.ForcedBytes(Reply, View0(), int.MaxValue));
        Assert.Equal(512, SchemaForcedMaskBuilder.DecoderBudget);
        // With exactly its own length left, only "reply" fits the kind, and the text's closing quote is the only byte that still fits.
        Assert.Equal("........................ok..", LossMaskShared.Shown(Reply, SchemaForcedMaskBuilder.ForcedBytes(Reply, View0(), length)));
        Assert.Throws<InvalidDataException>(() => SchemaForcedMaskBuilder.ForcedBytes(Reply, View0(), length - 1));
    }

    [Theory]
    [InlineData("{\"kind\":\"reply\",\"text\":\"ok\"} ")]                  // a byte after the plan
    [InlineData("{ \"kind\":\"reply\",\"text\":\"ok\"}")]                  // whitespace the canonical spelling doesn't have
    [InlineData("{\"kind\":\"reply\",\"text\":\"ok\"")]                    // a plan that isn't finished
    [InlineData("{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"file.read@1\",\"params\":{\"path\":\"a\"}}]}")]   // a scoped action
    public void AnOutputTheDecoderCantWriteIsRefused(string output)
    {
        Assert.Throws<InvalidDataException>(() => SchemaForcedMaskBuilder.ForcedBytes(output, View0()));
        Assert.Throws<InvalidDataException>(() => DecoderReplay.Forced(output, View0(), SchemaForcedMaskBuilder.DecoderBudget));
    }

    [Fact]
    public void ARegisterFormPlanNeedsTheViewsRegisters()
    {
        Assert.Throws<InvalidDataException>(() => SchemaForcedMaskBuilder.ForcedBytes(PlanArg0, View0("upper \"hi\"")));
        Assert.Throws<InvalidDataException>(() => SchemaForcedMaskBuilder.ForcedBytes(PlanArg1, RequestView.Of("upper \"hi\"", 1)));
    }

    [Fact]
    public void TheReplayOfTheDecodersLoopMarksTheSameBytes()
    {
        Assert.Equal(SchemaForcedMaskBuilder.ForcedBytes(Reply, View0()), DecoderReplay.Forced(Reply, View0(), 512));
        Assert.Equal(SchemaForcedMaskBuilder.ForcedBytes(Reply, View0(), 28), DecoderReplay.Forced(Reply, View0(), 28));
        var two = RequestView.Of("upper \"hi\" or \"yo\"", 1);
        Assert.Equal(SchemaForcedMaskBuilder.ForcedBytes(PlanArg1, two), DecoderReplay.Forced(PlanArg1, two, 512));
    }
}

/// <summary>The mask is aligned to <see cref="TrainingSequence.Build"/>'s tokens: position i predicts token i + 1.</summary>
[Trait("Brick", "W1D_LossMask")]
public class AlignmentTests
{
    /// <summary>What the mask must be, worked out from the tokens alone: Build's, less each position whose next token is a forced output byte.</summary>
    private static bool[] Expected(MaskedSequence m)
    {
        var tokens = m.Built.Tokens;
        var bytes = Encoding.UTF8.GetBytes(m.Example.Output);
        int plan = Array.LastIndexOf(tokens, SpecialTokens.Plan);
        Assert.Equal(tokens.Length - 2 - bytes.Length, plan);
        var expected = (bool[])m.Built.Scored.Clone();
        for (int j = 0; j < bytes.Length; j++)
        {
            Assert.Equal(bytes[j], tokens[plan + 1 + j]);                   // position plan + j predicts output byte j
            if (m.Forced[j]) expected[plan + j] = false;
        }
        return expected;
    }

    public static TheoryData<int, int> Arms => new() { { (int)Arm.A0, 0 }, { (int)Arm.A1, 0 }, { (int)Arm.A2, 1 }, { (int)Arm.A2, 3 } };

    [Theory]
    [MemberData(nameof(Arms))]
    public void TheMaskDropsExactlyTheForcedOutputBytesPredictionsAndNothingElse(int arm, int stage)
    {
        foreach (var category in LossMaskMeasurement.Categories)
            foreach (int view in LossMaskShared.Views)
            {
                var m = SchemaForcedMaskBuilder.For(LossMaskShared.Data, LossMaskShared.First(category), view, (Arm)arm, stage);
                Assert.Equal(Expected(m), m.Masked.Scored);
                Assert.Same(m.Built.Tokens, m.Masked.Tokens);
                Assert.Equal((m.Built.ThoughtPosition, m.Built.ThoughtSteps), (m.Masked.ThoughtPosition, m.Masked.ThoughtSteps));
                Assert.True(m.Masked.Scored[^2]);                           // the last output byte predicts <|eos|>: kept
                int plan = Array.LastIndexOf(m.Built.Tokens, SpecialTokens.Plan);
                for (int p = 0; p < plan; p++) Assert.Equal(m.Built.Scored[p], m.Masked.Scored[p]);   // the trace and <|plan|> stay as Build has them
            }
    }

    [Fact]
    public void ASequenceThatDoesntEndInTheOutputIsRefused()
    {
        var m = SchemaForcedMaskBuilder.For(LossMaskShared.Data, LossMaskShared.First(Category.U), 1);
        Assert.Throws<ArgumentException>(() => SchemaForcedMaskBuilder.Scored(m.Built, [.. m.Forced, true, true]));
        Assert.Throws<ArgumentException>(() => SchemaForcedMaskBuilder.For(LossMaskShared.Data, LossMaskShared.Data.InView(LossMaskShared.First(Category.P), 1), 1));
    }

    /// <summary>Every validation output in both views: the kind byte is free, and a reply loses only its 24 skeleton bytes.</summary>
    [Fact]
    public void EveryReplyKeepsItsWholeTextAndEveryOutputItsKindByte()
    {
        int[] skeleton = [.. Enumerable.Range(0, 9), .. Enumerable.Range(10, 14)];    // {"kind":" , eply","text":"
        foreach (int view in LossMaskShared.Views)
            foreach (var e in LossMaskShared.Data.Validation)
            {
                var m = SchemaForcedMaskBuilder.For(LossMaskShared.Data, e, view);
                var bytes = Encoding.UTF8.GetBytes(m.Example.Output);
                Assert.True(bytes[9] == (byte)(e.Category == Category.P ? 'a' : 'r') && !m.Forced[9], $"{e.Id}: the kind byte");
                if (e.Category == Category.P) continue;
                int[] forced = [.. Enumerable.Range(0, bytes.Length).Where(i => m.Forced[i])];
                Assert.Equal([.. skeleton, bytes.Length - 1], forced);
            }
    }
}

/// <summary>
/// The safety invariant, checked against the decoder's own loop: a mask that drops a reply-or-actions byte, an
/// argument, a K reply's slot, the end of the sequence or a trace byte, or that scores what Build leaves out, is refused.
/// </summary>
[Trait("Brick", "W1D_LossMask")]
public class IntegrityTests
{
    private static bool[] Dropping(MaskedSequence m, int outputByte)
    {
        var scored = (bool[])m.Masked.Scored.Clone();
        scored[Array.LastIndexOf(m.Built.Tokens, SpecialTokens.Plan) + outputByte] = false;   // <|plan|>'s position predicts byte 0
        return scored;
    }

    private static void Refused(MaskedSequence m, bool[] scored, string why)
    {
        var problems = LossMaskIntegrity.Problems(m.Built, scored, m.Example.Output, m.View);
        Assert.True(problems.Count > 0, why);
        Assert.Throws<InvalidDataException>(() => LossMaskIntegrity.Check(m.Built, scored, m.Example.Output, m.View));
    }

    /// <summary>The same drop given as forced flags to <see cref="SchemaForcedMaskBuilder.Apply"/>, which must refuse them.</summary>
    private static void ApplyRefuses(MaskedSequence m, int outputByte)
    {
        var flags = (bool[])m.Forced.Clone();
        flags[outputByte] = true;
        Assert.Throws<InvalidDataException>(() => SchemaForcedMaskBuilder.Apply(m.Built, flags, m.Example.Output, m.View));
    }

    [Fact]
    public void TheBuildersMasksAreAccepted()
    {
        foreach (var m in LossMaskShared.Shortest().Concat(LossMaskShared.Shortest(Arm.A1)).Concat(LossMaskShared.Shortest(Arm.A2, 1)))
        {
            Assert.Empty(LossMaskIntegrity.Problems(m.Built, m.Masked.Scored, m.Example.Output, m.View));
            Assert.Equal(m.Masked.Scored, SchemaForcedMaskBuilder.Apply(m.Built, m.Forced, m.Example.Output, m.View));
            Assert.Empty(LossMaskIntegrity.Problems(m.Built, m.Built.Scored, m.Example.Output, m.View));    // the flag off is safe too
        }
    }

    [Theory]
    [InlineData(Category.P)]
    [InlineData(Category.U)]
    [InlineData(Category.K)]
    public void DroppingTheReplyOrActionsByteIsRefused(Category category)
    {
        foreach (int view in LossMaskShared.Views)
        {
            var m = SchemaForcedMaskBuilder.For(LossMaskShared.Data, LossMaskShared.First(category), view);
            Refused(m, Dropping(m, 9), $"{m.Example.Id} v{view}: the kind byte");
            ApplyRefuses(m, 9);
        }
    }

    [Fact]
    public void DroppingAnArgumentByteIsRefused()
    {
        // View 0: the first byte of a literal value.
        var plain = SchemaForcedMaskBuilder.For(LossMaskShared.Data, LossMaskShared.First(Category.P), 0);
        int value = plain.Example.Output.IndexOf("\"params\":{\"text\":\"", StringComparison.Ordinal) + "\"params\":{\"text\":\"".Length;
        Assert.False(plain.Forced[value]);
        Refused(plain, Dropping(plain, value), "a literal value's first byte");
        ApplyRefuses(plain, value);

        // View 1: the register digit, where two registers fit.
        var raw = LossMaskShared.First(Category.P) with { Request = "upper \"hi\" or \"yo\"" };
        var view = RequestView.Of(raw.Request, 1);
        string output = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.upper@1\",\"params\":{\"text\":\"{{ inputs.arg1 }}\"}}]}";
        var built = TrainingSequence.Build(view.Text, "", output, 1);
        var forced = SchemaForcedMaskBuilder.ForcedBytes(output, view);
        var m = new MaskedSequence(raw with { Request = view.Text, Output = output, View = 1 }, view, built, forced,
                                   built with { Scored = SchemaForcedMaskBuilder.Apply(built, forced, output, view) });
        int digit = output.IndexOf("arg1", StringComparison.Ordinal) + 3;
        Assert.False(forced[digit]);
        Refused(m, Dropping(m, digit), "the register's digit");
        ApplyRefuses(m, digit);
    }

    [Fact]
    public void DroppingAByteOfEitherKSlotIsRefused()
    {
        var data = LossMaskShared.Data;
        foreach (var e in data.Validation.Where(e => e.Category == Category.K).GroupBy(e => e.Family).Select(g => g.First()))
        {
            string template = data.Sources.Families.Single(f => f.Id == e.Family).Reply!;
            var m = SchemaForcedMaskBuilder.For(data, e, 1);
            const string head = "{\"kind\":\"reply\",\"text\":\"";
            Assert.StartsWith(head, m.Example.Output, StringComparison.Ordinal);
            string text = m.Example.Output[head.Length..^2];
            Assert.DoesNotContain('\\', text);                                     // offsets in the text are offsets in the output
            // The slots' unambiguous ends: {1}'s first character and {2}'s last (the templates name {1} before {2}).
            int one = template.IndexOf("{1}", StringComparison.Ordinal), two = template.IndexOf("{2}", StringComparison.Ordinal);
            string suffix = template[(two + 3)..];
            Assert.True(one >= 0 && two > one, template);
            Assert.Equal(template[..one], text[..one]);
            Assert.EndsWith(suffix, text, StringComparison.Ordinal);
            int firstSlot = one, secondSlotEnd = text.Length - suffix.Length - 1;
            Assert.True(secondSlotEnd > firstSlot + template[(one + 3)..two].Length, $"{e.Id}: both slots are filled");
            foreach (int slot in new[] { firstSlot, secondSlotEnd })
            {
                int at = Encoding.UTF8.GetByteCount(head + text[..slot]);
                Assert.False(m.Forced[at]);
                Refused(m, Dropping(m, at), $"{e.Id}: a slot's first byte");
                ApplyRefuses(m, at);
            }
        }
    }

    [Fact]
    public void DroppingTheEndATraceByteOrPlanOrScoringWhatBuildLeavesOutIsRefused()
    {
        var a0 = SchemaForcedMaskBuilder.For(LossMaskShared.Data, LossMaskShared.First(Category.P), 1);
        var end = (bool[])a0.Masked.Scored.Clone();
        end[^2] = false;                                                    // the prediction of <|eos|>
        Refused(a0, end, "the end of the sequence");
        var fed = (bool[])a0.Masked.Scored.Clone();
        fed[Array.IndexOf(a0.Built.Tokens, SpecialTokens.Eot)] = true;    // <|eot|> → <|plan|>, which A0 feeds
        Refused(a0, fed, "a position Build leaves out");
        Refused(a0, a0.Masked.Scored[..^1], "a mask of another length");
        var other = SchemaForcedMaskBuilder.For(LossMaskShared.Data, LossMaskShared.First(Category.U), 1);
        Assert.NotEmpty(LossMaskIntegrity.Problems(a0.Built, a0.Masked.Scored, other.Example.Output, a0.View));

        var a1 = SchemaForcedMaskBuilder.For(LossMaskShared.Data, LossMaskShared.First(Category.P), 1, Arm.A1);
        int eot = Array.IndexOf(a1.Built.Tokens, SpecialTokens.Eot), plan = Array.LastIndexOf(a1.Built.Tokens, SpecialTokens.Plan);
        Assert.True(plan > eot + 2, "A1's sequence has a trace");
        foreach (int p in new[] { eot, eot + 1, plan - 1 })                 // the trace's first bytes, and the prediction of <|plan|>
        {
            var trace = (bool[])a1.Masked.Scored.Clone();
            Assert.True(trace[p]);
            trace[p] = false;
            Refused(a1, trace, $"trace position {p}");
        }
    }
}

/// <summary>
/// Pass 2's whole validation split in views 1 and 0: the builder's forced bytes agree with the decoder's loop on every
/// byte, no mask is refused, and with the flag off the mask is Build's. The measurement's tables are written to
/// <see cref="LossMaskShared.ResultsVariable"/>'s file when it names one.
/// </summary>
[Trait("Brick", "W1D_LossMask")]
public class ValidationTests
{
    [Fact]
    public void TheBuilderAgreesWithTheDecodersGrammarOnEveryValidationByteAndNoMaskIsRefused()
    {
        var measured = LossMaskShared.Measurement;
        foreach (int view in LossMaskShared.Views)
        {
            Assert.Equal([1_300, 600, 240, 60], LossMaskMeasurement.Categories.Select(c => measured.Counts[(view, c)].Outputs));
            var total = measured.Total(view);
            Assert.Equal(2_200, total.Outputs);
            Assert.Equal(total.OutputBytes, total.Agree);
            Assert.Equal(2_200, total.OutputsAgreeing);
            Assert.Equal(0, total.Unsafe);
            Assert.Equal(total.OutputBytes + total.Outputs, total.ScoredPositions);          // A0: every output byte and <|eos|>
            Assert.Equal(total.ScoredPositions - total.Masked, total.MaskedPositions);
            Assert.InRange(total.Masked, 1, total.OutputBytes - 1);
        }
        string markdown = measured.ToMarkdown("2026-12-23");
        string? path = Environment.GetEnvironmentVariable(LossMaskShared.ResultsVariable);
        if (!string.IsNullOrEmpty(path)) LossMaskMeasurement.Write(path, markdown);
        string scratch = Path.Combine(Directory.CreateTempSubdirectory("doryn-w1d-").FullName, "tables.md");
        try
        {
            LossMaskMeasurement.Write(scratch, markdown);
            Assert.Equal(markdown, File.ReadAllText(scratch));
        }
        finally { Directory.Delete(Path.GetDirectoryName(scratch)!, true); }
    }

    [Fact]
    public void WithTheFlagOffEveryValidationMaskIsBuildsOwn()
    {
        foreach (int view in LossMaskShared.Views)
            foreach (var e in LossMaskShared.Data.Validation)
            {
                var m = SchemaForcedMaskBuilder.For(LossMaskShared.Data, e, view, on: false);
                Assert.Equal(m.Built.Scored, m.Masked.Scored);
                Assert.NotSame(m.Built.Scored, m.Masked.Scored);
                Assert.Equal(m.Built.Scored, SchemaForcedMaskBuilder.Scored(m.Built, new bool[m.Forced.Length]));   // nothing forced: all scored
                Assert.Equal(m.Forced, SchemaForcedMaskBuilder.For(LossMaskShared.Data, e, view).Forced);
            }
    }
}

/// <summary>
/// The loss through the engine's own gradient (<see cref="ModelGradient.Run"/>, and the trainer's
/// <see cref="GradientBatch"/>) on the tiny F32 model gate 6's gradient tests use (<c>ModelConfig.Tiny</c>, F32, seeded):
/// with the flag off it is Build's bit for bit; with it on, it is finite and repeats bit for bit.
/// </summary>
[Trait("Brick", "W1D_LossMask")]
public class GradientTests
{
    private static readonly ModelConfig TinyF32 = ModelConfig.Tiny with { WeightType = WeightDType.F32 };

    private static (SampleLoss Loss, float[] Gradient) Run(TrainableModel model, TrainingSequence s)
    {
        var gradient = new float[model.Layout.Count];
        var loss = new ModelGradient(model, TrainingPlan.HaltLambda).Run(s, gradient);
        return (loss, gradient);
    }

    private static int[] Bits(float[] v) => [.. v.Select(BitConverter.SingleToInt32Bits)];

    private static long Bits(double d) => BitConverter.DoubleToInt64Bits(d);

    private static void SameBits(SampleLoss a, SampleLoss b)
    {
        Assert.Equal((Bits(a.TokenLoss), Bits(a.HaltLoss), Bits(a.Total)), (Bits(b.TokenLoss), Bits(b.HaltLoss), Bits(b.Total)));
        Assert.Equal((a.ScoredTokens, a.CorrectTokens, a.HaltTargets, a.HaltPositives), (b.ScoredTokens, b.CorrectTokens, b.HaltTargets, b.HaltPositives));
    }

    public static TheoryData<int, int> Arms => new() { { (int)Arm.A0, 0 }, { (int)Arm.A1, 0 }, { (int)Arm.A2, 1 } };

    [Theory]
    [MemberData(nameof(Arms))]
    public void WithTheFlagOffTheLossAndGradientAreBuildsBitForBit(int arm, int stage)
    {
        var model = TrainableModel.Synthetic(TinyF32, 2026);
        foreach (var m in LossMaskShared.Shortest((Arm)arm, stage, on: false))
        {
            Assert.True(m.Built.Length <= TinyF32.MaxSeqLen, $"{m.Example.Id} fits the tiny context");
            var (builtLoss, builtGradient) = Run(model, m.Built);
            var (offLoss, offGradient) = Run(model, m.Masked);
            SameBits(builtLoss, offLoss);
            Assert.Equal(Bits(builtGradient), Bits(offGradient));
        }
    }

    [Theory]
    [MemberData(nameof(Arms))]
    public void WithTheFlagOnTheLossIsFiniteAndRepeatsBitForBit(int arm, int stage)
    {
        var model = TrainableModel.Synthetic(TinyF32, 2026);
        var masked = LossMaskShared.Shortest((Arm)arm, stage).ToList();
        foreach (var m in masked)
        {
            var (first, gradient) = Run(model, m.Masked);
            var (again, gradientAgain) = Run(model, m.Masked);
            Assert.True(double.IsFinite(first.TokenLoss) && double.IsFinite(first.Total) && first.TokenLoss > 0, m.Example.Id);
            Assert.All(gradient, g => Assert.True(float.IsFinite(g)));
            Assert.Contains(gradient, g => g != 0f);
            SameBits(first, again);
            Assert.Equal(Bits(gradient), Bits(gradientAgain));
            Assert.Equal(m.Masked.ScoredCount, first.ScoredTokens);
            Assert.True(first.ScoredTokens < m.Built.ScoredCount, $"{m.Example.Id}: the mask drops positions");
            Assert.NotEqual(Bits(Run(model, m.Built).Loss.TokenLoss), Bits(first.TokenLoss));
        }

        // The trainer's path: per-sample gradients summed in sample order give one result on one thread and on two.
        var sequences = masked.Select(m => m.Masked).ToList();
        var one = new float[model.Layout.Count];
        var two = new float[model.Layout.Count];
        var lossOne = new GradientBatch(model, 1, TrainingPlan.HaltLambda).Compute(sequences, one);
        var lossTwo = new GradientBatch(model, 2, TrainingPlan.HaltLambda).Compute(sequences, two);
        Assert.True(double.IsFinite(lossOne.Total));
        Assert.All(one, g => Assert.True(float.IsFinite(g)));
        Assert.Equal((Bits(lossOne.Total), lossOne.ScoredTokens), (Bits(lossTwo.Total), lossTwo.ScoredTokens));
        Assert.Equal(Bits(one), Bits(two));
        Assert.Equal(sequences.Sum(s => s.ScoredCount), lossOne.ScoredTokens);
    }
}
