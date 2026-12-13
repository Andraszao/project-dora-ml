using System.Buffers;
using System.Text;
using System.Text.Json;
using Doryn.Model;
using Doryn.Tensors;
using Xunit;

namespace Doryn.Tests;

internal static class Models
{
    public static RecurrentModel Tiny(WeightDType dtype = WeightDType.Q8_0, ulong seed = 1, Func<ModelConfig, ModelConfig>? tweak = null,
                                      Action<string, float[]>? edit = null)
    {
        var config = ModelConfig.Tiny with { WeightType = dtype };
        if (tweak is not null) config = tweak(config);
        return new RecurrentModel(ModelWeights.Synthetic(config, seed, edit));
    }

    public static List<float[]> RunEngine(RecurrentModel m, IReadOnlyList<int> tokens, HaltingPolicy policy, List<ThoughtRecord>? records = null)
    {
        using var s = m.StartSession(tokens.Count);
        var all = new List<float[]>();
        foreach (int t in tokens)
        {
            s.Step(t, t == SpecialTokens.Bot, policy);
            all.Add(s.Logits.ToArray());
            records?.Add(s.LastThought);
        }
        return all;
    }

    public static void AssertClose(IReadOnlyList<float[]> got, IReadOnlyList<double[]> want, double tol)
    {
        Assert.Equal(want.Count, got.Count);
        for (int p = 0; p < got.Count; p++)
        {
            double scale = 1 + want[p].Max(Math.Abs);
            for (int i = 0; i < got[p].Length; i++)
                Assert.True(Math.Abs(got[p][i] - want[p][i]) <= tol * scale,
                            $"position {p}, logit {i}: {got[p][i]} vs {want[p][i]:G9} (tolerance {tol * scale:e2})");
        }
    }

    public static readonly int[] Sentence = ByteTokenizer.PromptTemplate("2+3=?").ToArray();
}

[Trait(Bricks.Trait, Bricks.Model)]
public class ModelShapeTests
{
    [Fact]
    public void PresetsAreValidAndBadConfigsAreRefused()
    {
        Assert.Null(ModelConfig.Tiny.Problem());
        Assert.Null(ModelConfig.Small.Problem());
        Assert.NotNull((ModelConfig.Tiny with { DModel = 48 }).Problem());
        Assert.NotNull((ModelConfig.Tiny with { Heads = 3 }).Problem());
        Assert.NotNull((ModelConfig.Tiny with { KvHeads = 3 }).Problem());
        Assert.NotNull((ModelConfig.Tiny with { FfnDim = 100 }).Problem());
        Assert.NotNull((ModelConfig.Tiny with { CoreLayers = 0 }).Problem());
        Assert.NotNull((ModelConfig.Tiny with { TokenSteps = 30 }).Problem());
        Assert.NotNull((ModelConfig.Tiny with { HaltThreshold = 0f }).Problem());
        Assert.Throws<ArgumentException>(() => ModelWeights.Synthetic(ModelConfig.Tiny with { HeadDim = 3 }, 1));
    }

    [Fact]
    public void CanonicalTensorsAndSizes()
    {
        var specs = ModelWeights.Specs(ModelConfig.Small);
        Assert.Equal("embed", specs[0].Name);
        Assert.Equal("final_norm", specs[^1].Name);
        Assert.Equal(1 + 9 * 8 + 1 + 3 + 1, specs.Count);
        Assert.Equal(specs.Count, specs.Select(s => s.Name).Distinct().Count());
        Assert.All(specs, s => Assert.True(s.Name.Length <= 40));
        long small = ModelWeights.ParameterCount(ModelConfig.Small);
        Assert.InRange(small, 6_000_000, 6_200_000);
        long tiny = ModelWeights.ParameterCount(ModelConfig.Tiny);
        Assert.InRange(tiny, 200_000, 240_000);
    }
}

[Trait(Bricks.Trait, Bricks.Model)]
public class ModelReferenceTests
{
    [Theory]
    [InlineData(WeightDType.F32)]
    [InlineData(WeightDType.Q8_0)]
    public void EngineMatchesPerPositionReferenceWithAThought(WeightDType dtype)
    {
        var model = Models.Tiny(dtype);
        var tokens = Models.Sentence.Concat([SpecialTokens.Eot, (int)'5']).ToArray();
        var got = Models.RunEngine(model, tokens, HaltingPolicy.Fixed(3));
        var want = new ReferenceModel(model.Weights).RunPerPosition(tokens, t => t == SpecialTokens.Bot, 3);
        Models.AssertClose(got, want, 2e-4);
    }

    [Fact]
    public void EngineMatchesReferenceWithSeveralTokenSteps()
    {
        var model = Models.Tiny(WeightDType.F32, tweak: c => c with { TokenSteps = 2 });
        var tokens = Models.Sentence;
        var got = Models.RunEngine(model, tokens, HaltingPolicy.Fixed(2));
        var want = new ReferenceModel(model.Weights).RunPerPosition(tokens, t => t == SpecialTokens.Bot, 2);
        Models.AssertClose(got, want, 2e-4);
    }

    [Fact]
    public void IncrementalCacheEqualsLayerByLayerRecompute()
    {
        // No thoughts and one step per token: processing position by position with the KV cache must equal computing
        // each layer over the whole sequence at once. Bot is excluded so every position is ordinary.
        var model = Models.Tiny(WeightDType.F32);
        var tokens = ByteTokenizer.Encode("the cat sat on the mat").Prepend(SpecialTokens.Bos).ToArray();
        var got = Models.RunEngine(model, tokens, HaltingPolicy.Fixed(1));
        var want = new ReferenceModel(model.Weights).RunLayerByLayer(tokens);
        Models.AssertClose(got, want, 2e-4);
    }

    [Fact]
    public void EarlierLogitsDontDependOnLaterTokens()
    {
        var model = Models.Tiny();
        var a = Models.RunEngine(model, ByteTokenizer.Encode("abcdefXY"), HaltingPolicy.Fixed(1));
        var b = Models.RunEngine(model, ByteTokenizer.Encode("abcdefZW"), HaltingPolicy.Fixed(1));
        for (int p = 0; p < 6; p++) Assert.Equal(a[p], b[p]);
        Assert.NotEqual(a[7], b[7]);
    }
}

[Trait(Bricks.Trait, Bricks.Model)]
public class LatentLoopTests
{
    private static ThoughtRecord ThinkOnce(RecurrentModel model, HaltingPolicy policy)
    {
        var records = new List<ThoughtRecord>();
        Models.RunEngine(model, Models.Sentence, policy, records);
        Assert.All(records.Take(records.Count - 1), r => Assert.Equal(HaltReason.TokenSteps, r.Reason));
        Assert.All(records.Take(records.Count - 1), r => Assert.Equal(model.Config.TokenSteps, r.Steps));
        return records[^1];
    }

    [Fact]
    public void HaltHeadStopsAtTheMinimum()
    {
        var r = ThinkOnce(Models.Tiny(), new HaltingPolicy(24, 3, 1e-9f, float.NegativeInfinity, 0f));
        Assert.Equal(HaltReason.HaltHead, r.Reason);
        Assert.Equal(3, r.Steps);
        r = ThinkOnce(Models.Tiny(), new HaltingPolicy(24, 1, 1e-9f, float.NegativeInfinity, 0f));
        Assert.Equal(1, r.Steps);
    }

    [Fact]
    public void DisabledTestsRunToTheCap()
    {
        var r = ThinkOnce(Models.Tiny(), HaltingPolicy.Fixed(7));
        Assert.Equal(HaltReason.MaxSteps, r.Reason);
        Assert.Equal(7, r.Steps);
    }

    [Fact]
    public void AFixedPointConvergesOnTheSecondStep()
    {
        // Zero the adapter's h-half: the core's input then depends on e alone, so h_t is the same for every t ≥ 1 and
        // δ₂ = 0 exactly, while δ₁ = ‖h₁ − e‖ > 0.
        int d = ModelConfig.Tiny.DModel;
        var model = Models.Tiny(edit: (name, v) =>
        {
            if (name != "core.adapter") return;
            for (int r = 0; r < d; r++) v.AsSpan(r * 2 * d, d).Clear();
        });
        var r = ThinkOnce(model, new HaltingPolicy(24, 1, float.PositiveInfinity, 0f, 0f));
        Assert.Equal(HaltReason.Converged, r.Reason);
        Assert.Equal(2, r.Steps);
        Assert.Equal(0f, r.Delta);
    }

    [Fact]
    public void ThePHaltMatchesTheReference()
    {
        var model = Models.Tiny(WeightDType.F32);
        var records = new List<ThoughtRecord>();
        Models.RunEngine(model, Models.Sentence, HaltingPolicy.Fixed(4), records);
        var pHalts = new List<double>();
        new ReferenceModel(model.Weights).RunPerPosition(Models.Sentence, t => t == SpecialTokens.Bot, 4, pHalts);
        for (int i = 0; i < records.Count; i++) Assert.Equal(pHalts[i], records[i].PHalt, 1e-4);
    }

    [Fact]
    public void DeeperThoughtsUseNoMoreMemory()
    {
        var model = Models.Tiny();
        var g = new Generator(model);
        var shallow = g.Generate(new GenerationRequest { Prompt = "hi", MaxNewTokens = 8, MaxThoughtSteps = 1, MinThoughtSteps = 1 });
        var deep = g.Generate(new GenerationRequest { Prompt = "hi", MaxNewTokens = 8, MaxThoughtSteps = 24, HaltThreshold = 2f, ConvergenceEpsilon = -1f });
        Assert.Equal(shallow.ArenaFloats, deep.ArenaFloats);
        Assert.Equal(24, deep.Thoughts[0].Steps);
        Assert.Equal(1, shallow.Thoughts[0].Steps);
    }

    [Fact]
    public void TheArenaPlanIsExact()
    {
        var model = Models.Tiny();
        using var s = model.StartSession(40);
        Assert.Equal(InferenceSession.PlannedFloats(model.Config, 40), s.Arena.Capacity);
        Assert.Equal(s.Arena.Capacity, s.Arena.HighWater);
    }

    [Fact]
    public void ContextFullStopsCleanly()
    {
        var model = Models.Tiny(tweak: c => c with { MaxSeqLen = 32 });
        var r = new Generator(model).Generate(new GenerationRequest { Prompt = "0123456789", MaxNewTokens = 100 });
        Assert.True(r.Stop is StopReason.ContextFull or StopReason.EndOfSequence);
        Assert.True(r.Positions <= 32);
        Assert.Throws<ArgumentException>(() => new Generator(model).Generate(new GenerationRequest { Prompt = new string('x', 40) }));
    }
}

[Trait(Bricks.Trait, Bricks.Model)]
public class StatelessTests
{
    private sealed class RecordingPool : ArrayPool<float>
    {
        public int Rented, Returned;
        public bool AllReturnedClean = true;
        public override float[] Rent(int minimumLength) { Interlocked.Increment(ref Rented); return new float[minimumLength]; }
        public override void Return(float[] array, bool clearArray = false)
        {
            Interlocked.Increment(ref Returned);
            if (clearArray) Array.Clear(array);
            if (array.Any(v => v != 0f)) AllReturnedClean = false;
        }
    }

    private static readonly GenerationRequest A = new() { Prompt = "count to three", MaxNewTokens = 24 };
    private static readonly GenerationRequest B = new() { Prompt = "{\"x\": 1}", MaxNewTokens = 24, Mode = GenerationMode.Plan };

    [Fact]
    public void IdenticalRequestsGiveIdenticalResults()
    {
        var g = new Generator(Models.Tiny());
        Assert.Equal(g.Generate(A).Fingerprint(), g.Generate(A).Fingerprint());
    }

    [Fact]
    public void AnEarlierRequestLeavesNoTrace()
    {
        var used = new Generator(Models.Tiny());
        used.Generate(A);
        used.Generate(A with { Prompt = "something else entirely", Temperature = 0.9f, Seed = 7 });
        var fresh = new Generator(Models.Tiny());
        Assert.Equal(fresh.Generate(B).Fingerprint(), used.Generate(B).Fingerprint());
    }

    [Fact]
    public void ConcurrentRequestsMatchSequentialOnes()
    {
        var g = new Generator(Models.Tiny());
        var requests = Enumerable.Range(0, 8).Select(i => A with { Prompt = $"request {i}", Seed = (ulong)i, Temperature = i % 2 * 0.8f }).ToArray();
        var sequential = requests.Select(r => g.Generate(r).Fingerprint()).ToArray();
        var parallel = new string[requests.Length];
        Parallel.For(0, requests.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => parallel[i] = g.Generate(requests[i]).Fingerprint());
        Assert.Equal(sequential, parallel);
    }

    [Fact]
    public void EveryRequestReturnsItsArenaZeroed()
    {
        var pool = new RecordingPool();
        var g = new Generator(Models.Tiny());
        g.Generate(A, pool: pool);
        g.Generate(B, pool: pool);
        Assert.Equal(2, pool.Rented);
        Assert.Equal(2, pool.Returned);
        Assert.True(pool.AllReturnedClean);
    }

    [Fact]
    public void NoKernelReadsScratchBeforeWritingIt()
    {
        // Poison mode fills every fresh slice with NaN: one read-before-write anywhere would reach the logits.
        var g = new Generator(Models.Tiny());
        Assert.Equal(g.Generate(A).Fingerprint(), g.Generate(A, poisonArena: true).Fingerprint());
        Assert.Equal(g.Generate(B).Fingerprint(), g.Generate(B, poisonArena: true).Fingerprint());
    }

    [Fact]
    public void AModelStepAllocatesNothing()
    {
        var model = Models.Tiny();
        using var s = model.StartSession(128);
        var policy = HaltingPolicy.Fixed(4);
        for (int i = 0; i < 4; i++) s.Step('a' + i, false, policy);
        s.Step(SpecialTokens.Bot, true, policy);
        // The runtime's tier-up (call counting, on-stack replacement) can allocate once on this thread, at a moment the
        // rest of the test run decides. A step that allocates does so in every window, so one clean window is the test.
        long fewest = long.MaxValue;
        for (int window = 0; window < 5 && fewest != 0; window++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 20; i++) s.Step(i % 2 == 0 ? 'x' : SpecialTokens.Bot, i % 2 == 1, policy);
            fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        Assert.Equal(0, fewest);
    }

    [Fact]
    public void TracingIsAPureObserver()
    {
        var g = new Generator(Models.Tiny());
        var plain = g.Generate(A);
        var traced = g.Generate(A with { TraceLatent = true });
        Assert.Equal(plain.Fingerprint(), traced.Fingerprint());
        Assert.Null(plain.Trace);
        Assert.Equal(traced.Thoughts.Sum(t => t.Steps), traced.Trace!.Count);
        foreach (var step in traced.Trace)
        {
            Assert.Equal(5, step.Top.Count);
            Assert.True(step.Top.Zip(step.Top.Skip(1)).All(p => p.First.Probability >= p.Second.Probability));
            Assert.InRange(step.Top.Sum(t => t.Probability), 0f, 1.0001f);
            Assert.InRange(step.PHalt, 0f, 1f);
        }
        var first = traced.Thoughts[0];
        var last = traced.Trace.Last(s => s.Position == first.Position);
        Assert.Equal(first.Steps, last.Step);
        Assert.Equal(first.PHalt, last.PHalt);
        Assert.Equal(first.Delta, last.Delta);
    }

    [Fact]
    public void GenerationHashesArePinned()
    {
        // Every bit of a chat and a plan request on the tiny synthetic model. Holds on every machine and with
        // DOTNET_EnableHWIntrinsic=0 (bricks.sh). Change only together with a deliberate change to the model's arithmetic.
        var g = new Generator(Models.Tiny());
        Assert.Equal(Golden.TinyChat, g.Generate(new GenerationRequest { Prompt = "What is 17 * 23?", MaxNewTokens = 24 }).Fingerprint());
        Assert.Equal(Golden.TinyPlan, g.Generate(new GenerationRequest { Prompt = "add 2 and 3", MaxNewTokens = 32, Mode = GenerationMode.Plan }).Fingerprint());
        Assert.Equal(Golden.TinySampled, g.Generate(new GenerationRequest { Prompt = "hello", MaxNewTokens = 24, Temperature = 0.8f, TopK = 20, Seed = 42 }).Fingerprint());
    }
}

[Trait(Bricks.Trait, Bricks.Model)]
public class JsonGrammarTests
{
    private static int RejectedAt(string text, bool rootObject = true)
    {
        var g = new JsonGrammar(rootObject);
        var bytes = Encoding.ASCII.GetBytes(text);
        for (int i = 0; i < bytes.Length; i++)
            if (!g.TryAccept(bytes[i])) return i;
        return g.IsComplete ? -1 : bytes.Length;
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"a\":1}")]
    [InlineData("{ \"a\" : [ ] }")]
    [InlineData("{\"a\":[1,2,{\"b\":null}],\"c\":\"x\\n\\u00e9\\\"\",\"d\":-0.5e+10,\"e\":true,\"f\":false,\"g\":0,\"h\":1E3}")]
    public void AcceptsValidObjects(string json)
    {
        Assert.Equal(-1, RejectedAt(json));
        JsonDocument.Parse(json).Dispose();
    }

    [Theory]
    [InlineData("[1,2]")]
    [InlineData("\"s\"")]
    [InlineData("12")]
    [InlineData("-0")]
    [InlineData("null")]
    public void AcceptsAnyValueWhenTheRootNeedNotBeAnObject(string json) => Assert.Equal(-1, RejectedAt(json, rootObject: false));

    [Theory]
    [InlineData("{,}", 1)]
    [InlineData("{\"a\"}", 4)]
    [InlineData("[1]", 0)]
    [InlineData("{\"a\":[1,]}", 8)]
    [InlineData("{\"a\":01}", 6)]
    [InlineData("{\"a\":tru}", 8)]
    [InlineData("{\"a\":[1 2]}", 8)]
    [InlineData("{\"a\":\"\\x\"}", 7)]
    [InlineData("{   }", 3)]
    [InlineData("{\"a\":\"\u0001\"}", 6)]
    [InlineData("{\"a\":1}}", 7)]
    [InlineData("{\"a\":-}", 6)]
    [InlineData("{\"a\":1.}", 7)]
    public void RejectsAtTheFirstBadByte(string json, int at) => Assert.Equal(at, RejectedAt(json));

    [Fact]
    public void DepthAndLengthLimitsHold()
    {
        Assert.Equal(5 + JsonGrammar.MaxDepth - 1, RejectedAt("{\"a\":" + new string('[', JsonGrammar.MaxDepth)));   // the root object is level 1
        var longString = "{\"a\":\"" + new string('x', JsonGrammar.MaxStringLength + 1);
        Assert.Equal(6 + JsonGrammar.MaxStringLength, RejectedAt(longString));
    }

    [Fact]
    public void TheClosingWalkTakesExactlyMinBytesToComplete()
    {
        var rng = new SplitMix64(5);
        const string alphabet = "{}[],:\"0123456789-.eE+tfnrua \\";
        for (int trial = 0; trial < 300; trial++)
        {
            var g = new JsonGrammar(true);
            int prefix = rng.NextInt(30);
            for (int i = 0; i < prefix && !g.IsComplete; i++)
            {
                var options = alphabet.Where(ch => g.CanAccept((byte)ch)).ToArray();
                if (options.Length == 0) break;
                g.Accept((byte)options[rng.NextInt(options.Length)]);
            }
            int predicted = g.MinBytesToComplete(), taken = 0;
            while (!g.IsComplete)
            {
                int best = -1, bestAfter = int.MaxValue;
                for (int b = 0; b < 128; b++)
                {
                    int after = g.MinBytesToCompleteAfter((byte)b);
                    if (after >= 0 && after < bestAfter) { best = b; bestAfter = after; }
                }
                Assert.True(best >= 0 && bestAfter < g.MinBytesToComplete(), "no byte brings the document closer to complete");
                g.Accept((byte)best);
                taken++;
            }
            Assert.Equal(predicted, taken);
        }
    }

    [Fact]
    public void MaskedDecodingAlwaysEndsWithValidJsonWithinBudget()
    {
        var rng = new SplitMix64(9);
        var logits = new float[ByteTokenizer.VocabSize];
        var mask = new bool[ByteTokenizer.VocabSize];
        var work = new float[ByteTokenizer.VocabSize];
        var sampler = new Sampler(1f, 0, 3);
        for (int trial = 0; trial < 400; trial++)
        {
            int budget = 2 + trial % 80;
            var g = new JsonGrammar(true);
            var bytes = new List<byte>();
            for (int n = 0; n < budget && !g.IsComplete; n++)
            {
                for (int i = 0; i < logits.Length; i++) logits[i] = rng.NextSigned() * 2f + ("{}[],:\"0123456789tfn-".Contains((char)i) ? 4f : 0f);
                Generator.FillJsonMask(g, budget - n, mask);
                int next = sampler.Next(logits, mask, work);
                g.Accept((byte)next);
                bytes.Add((byte)next);
            }
            Assert.True(g.IsComplete, $"budget {budget}: {Encoding.ASCII.GetString(bytes.ToArray())}");
            Assert.True(bytes.Count <= budget);
            using var doc = JsonDocument.Parse(bytes.ToArray());
            Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
        }
    }

    [Fact]
    public void PlanModeOnTheTinyModelEndsWithAJsonObject()
    {
        var g = new Generator(Models.Tiny());
        foreach (int budget in new[] { 2, 5, 17, 40 })
        {
            var r = g.Generate(new GenerationRequest { Prompt = "plan something", Mode = GenerationMode.Plan, MaxNewTokens = budget });
            Assert.Equal(StopReason.JsonComplete, r.Stop);
            Assert.NotNull(r.Json);
            Assert.True(r.OutputTokens.Count <= budget);
        }
    }
}

[Trait(Bricks.Trait, Bricks.Model)]
public class SamplerTests
{
    [Fact]
    public void GreedyTakesTheLowestIndexAmongTiesAndHonoursTheMask()
    {
        var s = new Sampler(0, 0, 1);
        float[] logits = [1f, 3f, 3f, 2f];
        var work = new float[4];
        Assert.Equal(1, s.Next(logits, default, work));
        Assert.Equal(3, s.Next(logits, new[] { true, false, false, true }, work));
        Assert.Throws<InvalidOperationException>(() => s.Next(logits, new bool[4], work));
    }

    [Fact]
    public void TemperatureSamplingIsSeededAndFollowsTheSoftmax()
    {
        float[] logits = [0f, MathF.Log(2f), MathF.Log(3f), -100f];
        var work = new float[4];
        int[] Draw(ulong seed, int n)
        {
            var s = new Sampler(1f, 0, seed);
            return Enumerable.Range(0, n).Select(_ => s.Next(logits, default, work)).ToArray();
        }
        Assert.Equal(Draw(5, 50), Draw(5, 50));
        Assert.NotEqual(Draw(5, 50), Draw(6, 50));
        var counts = Draw(11, 6000).GroupBy(x => x).ToDictionary(x => x.Key, x => x.Count());
        Assert.InRange(counts[0], 900, 1100);
        Assert.InRange(counts[1], 1850, 2150);
        Assert.InRange(counts[2], 2800, 3200);
        Assert.False(counts.ContainsKey(3) && counts[3] > 2);
        var topOne = new Sampler(1f, 1, 2);
        Assert.All(Enumerable.Range(0, 30), _ => Assert.Equal(2, topOne.Next(logits, default, work)));
    }
}

/// <summary>The trace-first plan mode (PATHWAY §4, arm A1) and unmasked decoding (§12, 2026-12-10).</summary>
[Trait(Bricks.Trait, Bricks.Model)]
public class TracePlanTests
{
    [Fact]
    public void AnEmptyTraceDecodesExactlyAsPlanMode()
    {
        // With no room for a trace, <|plan|> is fed right after <|eot|>: the same inputs as plan mode, so the same JSON.
        var g = new Generator(Models.Tiny());
        var plan = g.Generate(new GenerationRequest { Prompt = "add 2 and 3", MaxNewTokens = 32, Mode = GenerationMode.Plan });
        var trace = g.Generate(new GenerationRequest { Prompt = "add 2 and 3", MaxNewTokens = 32, Mode = GenerationMode.TracePlan, MaxTraceBytes = 0 });
        Assert.Equal(plan.OutputTokens, trace.OutputTokens);
        Assert.Equal(plan.Stop, trace.Stop);
        Assert.Empty(trace.TraceTokens!);
        Assert.Equal("", trace.TraceText);
        Assert.Null(plan.TraceTokens);
    }

    [Fact]
    public void AMaskedTraceIsBytesWithinItsBudgetAndTheJsonCompletes()
    {
        var g = new Generator(Models.Tiny());
        foreach (int room in new[] { 1, 7, 40 })
        {
            var r = g.Generate(new GenerationRequest { Prompt = "shout hello", MaxNewTokens = 24, Mode = GenerationMode.TracePlan, MaxTraceBytes = room });
            Assert.InRange(r.TraceTokens!.Count, 0, room);
            Assert.All(r.TraceTokens!, t => Assert.False(SpecialTokens.IsSpecial(t)));
            Assert.Equal(StopReason.JsonComplete, r.Stop);
            Assert.NotNull(r.Json);
            // The trace's bytes, <|plan|> and the JSON all took positions: the prompt, <|eot|>, trace, <|plan|>, JSON − its last byte.
            Assert.Equal(ByteTokenizer.PromptTemplate("shout hello").Count + 2 + r.TraceTokens!.Count + r.OutputTokens.Count - 1, r.Positions);
        }
    }

    [Fact]
    public void AnUnmaskedDecodeHoldsNoSpecialTokenAndSaysWhyItStopped()
    {
        var g = new Generator(Models.Tiny());
        foreach (var mode in new[] { GenerationMode.Plan, GenerationMode.TracePlan })
        foreach (string prompt in new[] { "add 2 and 3", "make it loud", "x" })
        {
            var request = new GenerationRequest { Prompt = prompt, MaxNewTokens = 40, Mode = mode, MaskJson = false, MaxTraceBytes = 16 };
            var r = g.Generate(request);
            Assert.All(r.OutputTokens, t => Assert.False(SpecialTokens.IsSpecial(t)));
            Assert.Contains(r.Stop, new[] { StopReason.EndOfSequence, StopReason.SpecialToken, StopReason.TokenBudget, StopReason.ContextFull });
            Assert.Equal(r.Fingerprint(), g.Generate(request).Fingerprint());
            if (r.Json is not null) Assert.Equal(StopReason.EndOfSequence, r.Stop);
        }
    }

    [Fact]
    public void AnUnmaskedDecodeStopsAtAnUnexpectedSpecialToken()
    {
        // Logits read one dimension only (final_norm keeps dim 0), and <|user|> and <|assistant|> sit at ±1000 there:
        // whatever the sign of the hidden state, one of them wins every unmasked argmax.
        var model = Models.Tiny(WeightDType.F32, edit: (name, v) =>
        {
            int d = ModelConfig.Tiny.DModel;
            if (name == "final_norm") { v.AsSpan().Clear(); v[0] = 1f; }
            if (name == "embed") { v[SpecialTokens.User * d] = 1000f; v[SpecialTokens.Assistant * d] = -1000f; }
        });
        var g = new Generator(model);
        foreach (var mode in new[] { GenerationMode.Plan, GenerationMode.TracePlan })
        {
            var free = g.Generate(new GenerationRequest { Prompt = "add 2 and 3", MaxNewTokens = 16, Mode = mode, MaskJson = false, MaxTraceBytes = 8 });
            Assert.Equal(StopReason.SpecialToken, free.Stop);
            Assert.Empty(free.OutputTokens);
            Assert.Null(free.Json);
            var masked = g.Generate(new GenerationRequest { Prompt = "add 2 and 3", MaxNewTokens = 16, Mode = mode, MaxTraceBytes = 8 });
            Assert.Equal(StopReason.JsonComplete, masked.Stop);
        }
    }

    [Fact]
    public void AnUnmaskedDecodeCanFailWhereTheMaskCannot()
    {
        // A synthetic model's argmax is noise: unmasked, it doesn't write a JSON object; masked, it always does.
        var g = new Generator(Models.Tiny());
        int unmaskedJson = 0;
        foreach (string prompt in new[] { "add 2 and 3", "make it loud", "count the words", "what time is it" })
        {
            Assert.NotNull(g.Generate(new GenerationRequest { Prompt = prompt, MaxNewTokens = 40, Mode = GenerationMode.Plan }).Json);
            if (g.Generate(new GenerationRequest { Prompt = prompt, MaxNewTokens = 40, Mode = GenerationMode.Plan, MaskJson = false }).Json is not null)
                unmaskedJson++;
        }
        Assert.Equal(0, unmaskedJson);
    }

    [Fact]
    public void AFinishedTextThatRepeatsAKeyHasNoDocumentAndSaysWhy()
    {
        // The grammar mask checks syntax only: a masked decode can complete {"kind":…,"kind":…} (the canary's raw export did).
        const string repeated = """{"kind":"reply","kind":"actions"}""";
        var (json, error) = Generator.FinishJson(repeated, StopReason.JsonComplete, planMode: true, masked: true);
        Assert.Null(json);
        Assert.Contains("duplicate key \"kind\" in the object at $", error);
        Assert.Contains("duplicate key", Generator.FinishJson(repeated, StopReason.EndOfSequence, planMode: true, masked: false).Error);
        var ok = Generator.FinishJson("""{"kind":"reply","text":"hi"}""", StopReason.JsonComplete, planMode: true, masked: true);
        Assert.Equal(("reply", null), (ok.Json!["kind"]!.GetValue<string>(), ok.Error));
        Assert.Equal((null, null), Generator.FinishJson(repeated, StopReason.TokenBudget, planMode: true, masked: true));
        Assert.Equal((null, null), Generator.FinishJson(repeated, StopReason.EndOfSequence, planMode: true, masked: true));
        Assert.Equal((null, null), Generator.FinishJson(repeated, StopReason.EndOfSequence, planMode: false, masked: false));
    }
}
