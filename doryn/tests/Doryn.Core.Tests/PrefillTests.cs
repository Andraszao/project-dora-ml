using Doryn.Automation.Planning;
using Doryn.Model;
using Xunit;

namespace Doryn.Tests;

/// <summary>
/// B-16's batched prefill (<see cref="InferenceSession.Prefill"/>): a run of ordinary positions fed in one pass leaves the
/// session exactly as feeding them one at a time does, so the schema mask's forced bytes can skip the per-token loop without
/// changing one bit of a decode. And with no schema, nothing a request did before B-16 changes.
/// </summary>
[Trait(Bricks.Trait, Bricks.Model)]
public class PrefillTests
{
    private static readonly HaltingPolicy Policy = new HaltingPolicy(4, 1, 0.5f, 1e-3f, 0f).Validated();

    private static void AssertSame(InferenceSession want, InferenceSession got, string where)
    {
        Assert.True(want.Position == got.Position, $"{where}: position {got.Position}, want {want.Position}");
        Assert.True(BatchedKernelTests.Bits(want.Logits).SequenceEqual(BatchedKernelTests.Bits(got.Logits)), $"{where}: logits differ");
        Assert.Equal(want.LastThought, got.LastThought);
        Assert.Equal(BitConverter.SingleToInt32Bits(want.LastThought.PHalt), BitConverter.SingleToInt32Bits(got.LastThought.PHalt));
        Assert.Equal(BitConverter.SingleToInt32Bits(want.LastThought.Delta), BitConverter.SingleToInt32Bits(got.LastThought.Delta));
    }

    [Theory]
    [InlineData(WeightDType.Q8_0, 1)]
    [InlineData(WeightDType.F32, 1)]
    [InlineData(WeightDType.Q8_0, 2)]
    public void APrefillEqualsSteppingBitForBit(WeightDType dtype, int tokenSteps)
    {
        // A thought before the runs (the template's <|bot|>) and after them, so the cache a run wrote is read both by the
        // run's own later rows and by the positions that follow it.
        var model = Models.Tiny(dtype, seed: 3, tweak: c => c with { TokenSteps = tokenSteps });
        var head = ByteTokenizer.PromptTemplate("make \"abc\" loud");
        head.Add(SpecialTokens.Eot);
        head.Add(SpecialTokens.Plan);
        var body = ByteTokenizer.Encode("{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.upper@1\",\"params\":{\"text\":\"abc\"}}]}").ToArray();
        int[] chunks = [1, 5, 16, 16, 16, 16];
        Assert.True(body.Length >= chunks.Sum());
        int[] tail = [SpecialTokens.Bot, SpecialTokens.Eot, 'x', '}'];

        using var stepped = model.StartSession(200);
        using var batched = model.StartSession(200, prefillRows: 16);
        Assert.Equal(16, batched.PrefillRows);
        foreach (int t in head)
        {
            stepped.Step(t, t == SpecialTokens.Bot, Policy);
            batched.Step(t, t == SpecialTokens.Bot, Policy);
        }
        AssertSame(stepped, batched, "after the prompt");

        int at = 0;
        foreach (int n in chunks)
        {
            for (int i = 0; i < n; i++) stepped.Step(body[at + i], false, Policy);
            batched.Prefill(body.AsSpan(at, n));
            at += n;
            AssertSame(stepped, batched, $"after a run of {n} ending at {at}");
        }
        foreach (int t in tail)
        {
            stepped.Step(t, t == SpecialTokens.Bot, Policy);
            batched.Step(t, t == SpecialTokens.Bot, Policy);
            AssertSame(stepped, batched, $"after token {t}");
        }
        Assert.True(stepped.LastThought.Position == batched.LastThought.Position && batched.Position == head.Count + at + tail.Length);
    }

    [Theory]
    [InlineData(WeightDType.F32)]
    [InlineData(WeightDType.Q8_0)]
    public void ApplyRowsEqualsApplyOneRowAtATimeAndWritesOnlyItsRows(WeightDType dtype)
    {
        var w = Models.Tiny(dtype, seed: 3).Weights;
        foreach (var m in new[] { w.Adapter, w.Core[0].W1, w.Core[1].W2, w.Coda[0].Wk })
        {
            const int n = 5;
            var x = BatchedKernelTests.Fill(7, (n + 1) * m.Cols);
            var y = new float[(n + 1) * m.Rows];
            Array.Fill(y, float.NaN);
            m.ApplyRows(x, y, n);
            var one = new float[m.Rows];
            for (int i = 0; i < n; i++)
            {
                m.Apply(x.AsSpan(i * m.Cols, m.Cols), one);
                Assert.Equal(BatchedKernelTests.Bits(one), BatchedKernelTests.Bits(y.AsSpan(i * m.Rows, m.Rows)));
            }
            Assert.All(y.Skip(n * m.Rows), v => Assert.True(float.IsNaN(v)));
        }
    }

    [Fact]
    public void APrefillRefusesMoreRowsThanItHasAndWhatStepWouldRefuse()
    {
        var model = Models.Tiny(seed: 3);
        Assert.Throws<ArgumentOutOfRangeException>(() => model.StartSession(8, prefillRows: 9));
        Assert.Throws<ArgumentOutOfRangeException>(() => model.StartSession(8, prefillRows: -1));
        using (var none = model.StartSession(8))
        {
            Assert.Equal(0, none.PrefillRows);
            Assert.Throws<ArgumentException>(() => none.Prefill(new int[] { 'a' }));
            none.Prefill(ReadOnlySpan<int>.Empty);                       // nothing to feed is not an error
            Assert.Equal(0, none.Position);
        }

        using var s = model.StartSession(8, prefillRows: 8);
        Assert.Throws<ArgumentOutOfRangeException>(() => s.Prefill(new int[] { 'a', model.Config.VocabSize }));
        Assert.Equal(0, s.Position);                                    // a refused run moves nothing
        s.Prefill(new int[] { 'a', 'b', 'c', 'd', 'e', 'f' });
        Assert.Equal(6, s.Position);
        Assert.Throws<InvalidOperationException>(() => s.Prefill(new int[] { 'g', 'h', 'i' }));
        Assert.Equal(6, s.Position);
        s.Prefill(new int[] { 'g', 'h' });
        Assert.Equal(8, s.Position);
        Assert.Throws<InvalidOperationException>(() => s.Step('i', false, Policy));
    }

    [Fact]
    public void APrefillAllocatesNothing()
    {
        var model = Models.Tiny();
        using var s = model.StartSession(256, prefillRows: 16);
        int[] run = [.. "abcdefgh".Select(ch => (int)ch)];
        s.Prefill(run);
        // As AModelStepAllocatesNothing: one clean window of several is the test, since tier-up can allocate once.
        long fewest = long.MaxValue;
        for (int window = 0; window < 5 && fewest != 0; window++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 4; i++) s.Prefill(run);
            fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        Assert.Equal(0, fewest);
    }

    [Theory]
    [InlineData("make \"abc\" loud", GenerationMode.Plan, 200, 0f)]
    [InlineData("make \"abc\" loud", GenerationMode.Plan, 200, 0.9f)]
    [InlineData("add 2 and 3", GenerationMode.Plan, 26, 0f)]
    [InlineData("add 2 and 3", GenerationMode.Plan, 60, 0.9f)]
    [InlineData("trim the notes", GenerationMode.TracePlan, 120, 0f)]
    [InlineData("trim the notes", GenerationMode.TracePlan, 60, 0.9f)]
    public void ASchemaDecodeIsTheSameBatchedAndOneByOne(string prompt, GenerationMode mode, int budget, float temperature)
    {
        var g = new Generator(Models.Tiny());
        var schema = PlanGrammarTests.Schema;
        var request = new GenerationRequest
        {
            Prompt = prompt, Mode = mode, MaxNewTokens = budget, Temperature = temperature, TopK = temperature > 0 ? 40 : 0,
            Seed = 11, MaxTraceBytes = 24, Schema = schema,
        };
        var batched = g.Generate(request);
        var stepped = g.Generate(request with { BatchedPrefill = false });
        Assert.Equal(stepped.Fingerprint(), batched.Fingerprint());
        Assert.Equal(stepped.Text, batched.Text);
        Assert.Equal(stepped.Positions, batched.Positions);
        Assert.Equal(stepped.ArenaFloats, batched.ArenaFloats);
        Assert.Equal(batched.Fingerprint(), g.Generate(request, poisonArena: true).Fingerprint());

        // What the mask promises: a complete plan within the budget, in the canonical spelling.
        Assert.Equal(StopReason.JsonComplete, batched.Stop);
        Assert.InRange(batched.OutputTokens.Count, schema.MinPlanBytes, budget);
        Assert.StartsWith("{\"kind\":\"", batched.Text, StringComparison.Ordinal);
        if (batched.Json is not null)
        {
            Assert.NotNull(ActionPlan.Parse(batched.Json, out var problems));
            Assert.Empty(problems);
        }
        else Assert.NotNull(batched.JsonError);                        // a string that isn't Unicode: refused at parse
        if (budget == schema.MinPlanBytes) Assert.Equal("{\"kind\":\"reply\",\"text\":\"\"}", batched.Text);
    }

    [Fact]
    public void WithoutASchemaEveryDecodeIsAsShipped()
    {
        var g = new Generator(Models.Tiny());
        var schema = PlanGrammarTests.Schema;
        var pinned = new GenerationRequest { Prompt = "add 2 and 3", MaxNewTokens = 32, Mode = GenerationMode.Plan };
        Assert.Equal(Golden.TinyPlan, g.Generate(pinned).Fingerprint());
        Assert.Equal(Golden.TinyPlan, g.Generate(pinned with { BatchedPrefill = false }).Fingerprint());

        // The schema replaces the mask of masked plans only: an unmasked plan and a chat ignore it, arena included.
        var unmasked = pinned with { MaskJson = false };
        var plain = g.Generate(unmasked);
        var withSchema = g.Generate(unmasked with { Schema = schema });
        Assert.Equal(plain.Fingerprint(), withSchema.Fingerprint());
        Assert.Equal(plain.ArenaFloats, withSchema.ArenaFloats);
        Assert.Equal(Golden.TinyChat, g.Generate(new GenerationRequest { Prompt = "What is 17 * 23?", MaxNewTokens = 24, Schema = schema }).Fingerprint());

        // A masked plan with a schema gets the prefill rows, and a budget below the shortest plan is refused up front.
        Assert.True(g.Generate(pinned with { Schema = schema }).ArenaFloats > g.Generate(pinned).ArenaFloats);
        Assert.Throws<ArgumentException>(() => g.Generate(pinned with { MaxNewTokens = schema.MinPlanBytes - 1, Schema = schema }));
    }
}
