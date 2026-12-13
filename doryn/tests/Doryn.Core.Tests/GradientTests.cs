using Doryn.Model;
using Doryn.Tensors;
using Doryn.Training;
using Xunit;

namespace Doryn.Tests;

/// <summary>
/// T3 (PATHWAY §2): the training forward pass equals the engine's bits; every operation's gradient and the whole
/// model's match finite differences in double; per-sample gradients summed in sample order give one result on 1, 2
/// and 4 threads; the halting head's gradient stops at h. Pass 2 (PATHWAY_NEXT §7, item 3): the halting target is the
/// model's own convergence rule, r_t ≤ τ_r with format 1.1's τ_r, and the engine stops where it first reads 1.
/// </summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class GradientTests
{
    private static readonly ModelConfig TinyF32 = ModelConfig.Tiny with { WeightType = WeightDType.F32 };

    private static TrainingSequence Sequence(string request = "make \"abc\" loud", string trace = "1: text.upper@1 <- \"loud\"",
                                             string output = "{\"kind\":\"reply\",\"text\":\"ok\"}", int steps = 3) =>
        TrainingSequence.Build(request, trace, output, steps);

    // ---- the forward pass is the engine's ---------------------------------------------------------------------------

    public static TheoryData<string, int, bool> ForwardCases => new() { { "tiny", 3, true }, { "tiny", 1, false }, { "small", 2, true } };

    [Theory]
    [MemberData(nameof(ForwardCases))]
    public void TheTrainingForwardPassGivesTheEnginesBits(string preset, int steps, bool trace)
    {
        var config = ModelConfig.Preset(preset) with { WeightType = WeightDType.F32 };
        var model = TrainableModel.Synthetic(config, 11);
        var engine = new RecurrentModel(model.ToWeights(WeightDType.F32, "test", trained: false));
        var s = Sequence(trace: trace ? "1: text.upper@1 <- \"loud\"\n2: x" : "", steps: steps);
        var mg = new ModelGradient(model, 0.1f);
        mg.Run(s, Span<float>.Empty);

        using var session = engine.StartSession(s.Length);
        var policy = HaltingPolicy.Fixed(steps);
        int k = 0;
        var logits = mg.LastLogits.ToArray();
        for (int p = 0; p < s.Length; p++)
        {
            session.Step(s.Tokens[p], thought: p == s.ThoughtPosition, policy);
            if (p == s.ThoughtPosition)
            {
                Assert.Equal(BitConverter.SingleToInt32Bits(session.LastThought.PHalt), BitConverter.SingleToInt32Bits(mg.LastPHalt[steps - 1]));
                Assert.Equal(BitConverter.SingleToInt32Bits(session.LastThought.Delta), BitConverter.SingleToInt32Bits(mg.LastDelta[steps - 1]));
            }
            if (!s.Scored[p]) continue;
            var row = logits.AsSpan(k++ * config.VocabSize, config.VocabSize);
            for (int v = 0; v < config.VocabSize; v++)
                Assert.True(BitConverter.SingleToInt32Bits(row[v]) == BitConverter.SingleToInt32Bits(session.Logits[v]), $"position {p}, token {v}");
        }
        Assert.Equal(s.ScoredCount, k);
    }

    [Fact]
    public void TheLayoutRoundTripsTheEnginesWeights()
    {
        var model = TrainableModel.Synthetic(TinyF32, 5);
        Assert.Equal(ModelWeights.ParameterCount(TinyF32), model.Layout.Count);
        var again = TrainableModel.FromWeights(model.ToWeights(WeightDType.F32, "x", trained: false));
        Assert.Equal(model.Parameters, again.Parameters);
        Assert.Equal("core.adapter", model.Layout.SpecOf(model.Layout.Adapter + 5).Name);
        Assert.Equal("halt.b", model.Layout.SpecOf(model.Layout.HaltB).Name);
        var q8 = TrainableModel.FromWeights(model.ToWeights(WeightDType.Q8_0, "x", trained: false));
        Assert.Equal(model.Parameters[model.Layout.Embed], q8.Parameters[model.Layout.Embed]);
    }

    [Fact]
    public void ASequenceScoresEverythingAfterEotAndFeedsAPlanThatNoTracePrecedes()
    {
        var withTrace = TrainingSequence.Build("hi", "ab", "{}", 1);
        var tokens = withTrace.Tokens;
        int eot = Array.IndexOf(tokens, SpecialTokens.Eot);
        Assert.Equal(withTrace.ThoughtPosition + 1, eot);
        Assert.Equal(SpecialTokens.Bot, tokens[withTrace.ThoughtPosition]);
        Assert.Equal(SpecialTokens.Eos, tokens[^1]);
        Assert.Equal(Enumerable.Range(0, tokens.Length).Select(i => i >= eot && i < tokens.Length - 1), withTrace.Scored);
        var direct = TrainingSequence.Build("hi", "", "{}", 1);
        Assert.False(direct.Scored[eot]);                                   // <|eot|> → <|plan|> is fed
        Assert.True(direct.Scored[eot + 1]);                                // <|plan|> → '{' is predicted
        Assert.Equal(3, direct.ScoredCount);
        Assert.Equal("2\n3", TrainingSequence.DropLines("1\n2\n3", 1));
        Assert.Equal("", TrainingSequence.DropLines("1\n2", 2));
    }

    // ---- each operation against finite differences in double -------------------------------------------------------

    private static float[] Random(int n, ulong seed, float scale = 1f)
    {
        var v = new float[n];
        new SplitMix64(seed).Fill(v, scale);
        return v;
    }

    /// <summary>Central difference of f at x[i] in double.</summary>
    private static double Fd(Func<double[], double> f, double[] x, int i, double eps = 1e-5)
    {
        double keep = x[i];
        x[i] = keep + eps;
        double up = f(x);
        x[i] = keep - eps;
        double down = f(x);
        x[i] = keep;
        return (up - down) / (2 * eps);
    }

    private static void Close(double expected, double actual, string what, double rel = 2e-3, double abs = 2e-6) =>
        Assert.True(Math.Abs(expected - actual) <= rel * Math.Max(Math.Abs(expected), Math.Abs(actual)) + abs,
                    $"{what}: finite difference {expected:R}, analytic {actual:R}");

    private static double[] D(float[] a) => a.Select(v => (double)v).ToArray();

    [Fact]
    public void MatMulBackwardMatchesFiniteDifferences()
    {
        int m = 3, rows = 5, cols = 11;
        float[] x = Random(m * cols, 1), w = Random(rows * cols, 2), r = Random(m * rows, 3);
        var dx = new float[m * cols];
        var dw = new float[rows * cols];
        Backward.MatMul(x, w, r, dx, dw, m, rows, cols);
        double Loss(double[] xs, double[] ws)
        {
            double sum = 0;
            for (int i = 0; i < m; i++)
            for (int k = 0; k < rows; k++)
            {
                double y = 0;
                for (int c = 0; c < cols; c++) y += xs[i * cols + c] * ws[k * cols + c];
                sum += r[i * rows + k] * y;
            }
            return sum;
        }
        double[] xd = D(x), wd = D(w);
        for (int i = 0; i < xd.Length; i++) Close(Fd(v => Loss(v, wd), xd, i), dx[i], $"dx[{i}]");
        for (int i = 0; i < wd.Length; i++) Close(Fd(v => Loss(xd, v), wd, i), dw[i], $"dw[{i}]");
    }

    [Fact]
    public void RmsNormBackwardMatchesFiniteDifferences()
    {
        int n = 19;
        float[] x = Random(n, 4, 2f), g = Random(n, 5), r = Random(n, 6);
        var dx = new float[n];
        var dg = new float[n];
        Backward.RmsNorm(x, g, 1e-5f, r, dx, dg);
        double Loss(double[] xs, double[] gs)
        {
            double inv = 1 / Math.Sqrt(xs.Sum(v => v * v) / n + 1e-5);
            return Enumerable.Range(0, n).Sum(i => r[i] * xs[i] * inv * gs[i]);
        }
        double[] xd = D(x), gd = D(g);
        for (int i = 0; i < n; i++) Close(Fd(v => Loss(v, gd), xd, i), dx[i], $"dx[{i}]");
        for (int i = 0; i < n; i++) Close(Fd(v => Loss(xd, v), gd, i), dg[i], $"dg[{i}]");
    }

    [Fact]
    public void SwiGluBackwardMatchesFiniteDifferences()
    {
        int n = 13;
        float[] g = Random(n, 7, 4f), u = Random(n, 8), r = Random(n, 9);
        var dg = new float[n];
        var du = new float[n];
        Backward.SwiGlu(g, u, r, dg, du);
        double Loss(double[] gs, double[] us) => Enumerable.Range(0, n).Sum(i => r[i] * gs[i] / (1 + Math.Exp(-gs[i])) * us[i]);
        double[] gd = D(g), ud = D(u);
        for (int i = 0; i < n; i++) Close(Fd(v => Loss(v, ud), gd, i), dg[i], $"dg[{i}]");
        for (int i = 0; i < n; i++) Close(Fd(v => Loss(gd, v), ud, i), du[i], $"du[{i}]");
    }

    [Fact]
    public void RopeBackwardIsTheTransposeRotation()
    {
        var rope = new RopeTable(16, 8, 10000f);
        float[] x = Random(16, 10), r = Random(16, 11);
        var dx = (float[])r.Clone();
        Backward.Rope(rope, dx, 7);
        double Loss(double[] xs)
        {
            var y = Reference.RopeD(xs, 8, 7, 10000.0);
            return y.Select((v, i) => v * r[i]).Sum();
        }
        var xd = D(x);
        for (int i = 0; i < x.Length; i++) Close(Fd(Loss, xd, i), dx[i], $"dx[{i}]", abs: 1e-5);
    }

    [Fact]
    public void AttentionBackwardMatchesFiniteDifferences()
    {
        int heads = 4, kvHeads = 2, hd = 8, length = 6, kvw = kvHeads * hd;
        float[] q = Random(heads * hd, 12), k = Random(length * kvw, 13), v = Random(length * kvw, 14), r = Random(heads * hd, 15);
        var probs = new float[heads * length];
        var o = new float[heads * hd];
        Backward.AttendForward(q, k, v, length, heads, kvHeads, hd, probs, o);
        var engine = new float[heads * hd];
        Kernels.AttendOne(q, k, v, length, heads, kvHeads, hd, new float[length], engine);
        Assert.Equal(engine, o);
        float[] dq = new float[q.Length], dk = new float[k.Length], dv = new float[v.Length];
        Backward.Attend(q, k, v, length, heads, kvHeads, hd, probs, r, dq, dk, dv, new float[length]);
        double Loss(double[] qs, double[] ks, double[] vs)
        {
            double total = 0;
            int group = heads / kvHeads;
            for (int h = 0; h < heads; h++)
            {
                var s = new double[length];
                for (int j = 0; j < length; j++)
                    s[j] = Enumerable.Range(0, hd).Sum(c => qs[h * hd + c] * ks[j * kvw + h / group * hd + c]) / Math.Sqrt(hd);
                double max = s.Max(), sum = s.Sum(z => Math.Exp(z - max));
                for (int c = 0; c < hd; c++)
                {
                    double oc = 0;
                    for (int j = 0; j < length; j++) oc += Math.Exp(s[j] - max) / sum * vs[j * kvw + h / group * hd + c];
                    total += r[h * hd + c] * oc;
                }
            }
            return total;
        }
        double[] qd = D(q), kd = D(k), vd = D(v);
        for (int i = 0; i < qd.Length; i++) Close(Fd(x => Loss(x, kd, vd), qd, i), dq[i], $"dq[{i}]");
        for (int i = 0; i < kd.Length; i++) Close(Fd(x => Loss(qd, x, vd), kd, i), dk[i], $"dk[{i}]");
        for (int i = 0; i < vd.Length; i++) Close(Fd(x => Loss(qd, kd, x), vd, i), dv[i], $"dv[{i}]");
    }

    // ---- the halting target ----------------------------------------------------------------------------------------

    /// <summary>
    /// δ_t and r_t at each iteration of s's thought (index t − 1): the engine's own states (B-14's recorder) under a
    /// fixed iteration count, with δ and the norm recomputed by the scalar lane-order emulation, not by the code under test.
    /// </summary>
    private static (float[] Delta, float[] Ratio) Thought(TrainableModel model, TrainingSequence s)
    {
        var engine = new RecurrentModel(model.ToWeights(WeightDType.F32, "test", trained: false));
        var probe = new LatentStateRecorder();
        using var session = engine.StartSession(s.Length, probe: probe);
        var policy = HaltingPolicy.Fixed(s.ThoughtSteps);
        for (int p = 0; p <= s.ThoughtPosition; p++) session.Step(s.Tokens[p], thought: p == s.ThoughtPosition, policy);
        Assert.Equal(s.ThoughtSteps, probe.States.Count);
        var (deltas, r) = (new float[s.ThoughtSteps], new float[s.ThoughtSteps]);
        for (int t = 1; t <= r.Length; t++)
        {
            float[] h = probe.States[t - 1], previous = t == 1 ? probe.Prelude! : probe.States[t - 2];
            var d = h.Zip(previous, (x, y) => x - y).ToArray();
            float delta = MathF.Sqrt(Reference.LaneDot(d, d)), norm = MathF.Sqrt(Reference.LaneDot(h, h));
            Assert.True(delta > 0 && norm > 0);
            (deltas[t - 1], r[t - 1]) = (delta, delta / norm);
        }
        return (deltas, r);
    }

    private static TrainableModel WithConfig(TrainableModel model, ModelConfig config) => new(new ParameterLayout(config), model.Parameters);

    private static ModelConfig Tau(float tau) => TinyF32 with { ConvergenceEpsilon = 0f, RelativeConvergence = tau };

    [Fact]
    public void TheHaltingTargetIsTheModelsOwnConvergenceRule()
    {
        const int Steps = 6;
        var s = Sequence(steps: Steps);
        var plain = TrainableModel.Synthetic(TinyF32, 13);
        var (deltas, r) = Thought(plain, s);
        (float[] Targets, SampleLoss Loss) Run(ModelConfig config)
        {
            var mg = new ModelGradient(WithConfig(plain, config), 0.1f);
            var loss = mg.Run(s, Span<float>.Empty);
            return (mg.LastTarget.ToArray(), loss);
        }

        // τ_r: y_t = 1 exactly where r_t ≤ τ_r, at and one ulp below measured r_t. Whatever the order of the r_t, the
        // sweep gives some iterations both targets.
        var under = r.Where(x => x < 1f).Distinct().Order().ToArray();
        Assert.True(under.Length >= 3, string.Join(" ", r));
        float middle = under[under.Length / 2];
        var mixed = 0;
        foreach (float tau in new[] { middle, MathF.BitDecrement(middle), under[0], MathF.BitDecrement(under[0]), under[^1] })
        {
            var (targets, loss) = Run(Tau(tau));
            Assert.Equal(r.Select(x => x <= tau ? 1f : 0f), targets);
            Assert.Equal((Steps, targets.Count(y => y == 1f)), (loss.HaltTargets, loss.HaltPositives));
            if (targets.Contains(0f) && targets.Contains(1f)) mixed++;

            // The engine stops at the first iteration whose target is 1, by the same rule: PATHWAY §12's "same r_t and τ_r".
            var engine = new RecurrentModel(WithConfig(plain, Tau(tau)).ToWeights(WeightDType.F32, "test", trained: false));
            using var session = engine.StartSession(s.Length);
            var policy = new HaltingPolicy(Steps, 1, float.PositiveInfinity, 0f, tau).Validated();
            for (int p = 0; p <= s.ThoughtPosition; p++) session.Step(s.Tokens[p], thought: p == s.ThoughtPosition, policy);
            int first = Array.IndexOf(targets, 1f) + 1;
            Assert.Equal(first == 0 ? (Steps, HaltReason.MaxSteps) : (first, HaltReason.Converged),
                         (session.LastThought.Steps, session.LastThought.Reason));
        }
        Assert.True(mixed >= 3, $"{mixed} of the τ_r values gave both targets");

        // τ_r = 0: T2b's target, y_t = 1 where δ_t ≤ τ_δ, unchanged (B-19's pins hold it bit for bit), at a measured δ_t.
        float eps = deltas.Order().ElementAt(Steps / 2);
        Assert.Equal(deltas.Select(x => x <= eps ? 1f : 0f), Run(TinyF32 with { ConvergenceEpsilon = eps }).Targets);
        Assert.Equal(new float[Steps], Run(TinyF32 with { ConvergenceEpsilon = 0f }).Targets);
    }

    // ---- the whole model against finite differences in double -------------------------------------------------------

    /// <summary>With T2b's target (all 0 on these weights) and with a τ_r that gives both targets.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheWholeModelsGradientMatchesFiniteDifferencesInDouble(bool relative)
    {
        var model = TrainableModel.Synthetic(TinyF32, 21);
        var s = Sequence(steps: 3);
        if (relative)
        {
            var r = Thought(model, s).Ratio.Where(x => x < 1f).Order().ToArray();
            Assert.NotEmpty(r);
            model = WithConfig(model, Tau(r[0]));
        }
        var mg = new ModelGradient(model, 0.1f);
        var grad = new float[model.Layout.Count];
        var loss = mg.Run(s, grad);
        var targets = mg.LastTarget.ToArray();
        Assert.Equal(relative, targets.Contains(1f));
        Assert.Contains(0f, targets);
        var reference = new TrainingLossD(model.Layout, s, targets);
        var theta = D(model.Parameters);
        Assert.Equal(loss.TokenLoss, reference.TokenLoss(theta), 4);
        Assert.Equal(loss.HaltLoss, reference.HaltLoss(theta), 4);

        var rng = new SplitMix64(2026);
        int checkedCount = 0;
        for (int t = 0; t < model.Layout.Specs.Count; t++)
        {
            var spec = model.Layout.Specs[t];
            int start = model.Layout.Offsets[t], count = (int)spec.Elements;
            int largest = start;
            for (int i = start; i < start + count; i++) if (Math.Abs(grad[i]) > Math.Abs(grad[largest])) largest = i;
            bool halt = spec.Name is "halt.w" or "halt.b";
            foreach (int i in new[] { largest, start + rng.NextInt(count), start + rng.NextInt(count) }.Distinct())
            {
                double fd = halt ? 0.1 * Fd(reference.HaltLoss, theta, i) : Fd(reference.TokenLoss, theta, i);
                Close(fd, grad[i], $"{spec.Name}[{i - start}]", rel: 5e-3, abs: 1e-6);
                checkedCount++;
            }
        }
        Assert.True(checkedCount > 2 * model.Layout.Specs.Count);
    }

    [Fact]
    public void TheHaltingHeadsGradientStopsAtH()
    {
        var model = TrainableModel.Synthetic(TinyF32, 3);
        var s = Sequence(steps: 4);
        var with = new float[model.Layout.Count];
        var without = new float[model.Layout.Count];
        new ModelGradient(model, 0.1f).Run(s, with);
        new ModelGradient(model, 0f).Run(s, without);
        int haltW = model.Layout.HaltW, d = model.Config.DModel;
        for (int i = 0; i < with.Length; i++)
        {
            bool head = (i >= haltW && i < haltW + d) || i == model.Layout.HaltB;
            if (head) Assert.Equal(0f, without[i]);
            else Assert.True(BitConverter.SingleToInt32Bits(with[i]) == BitConverter.SingleToInt32Bits(without[i]), $"parameter {i} ({model.Layout.SpecOf(i).Name})");
        }
        Assert.NotEqual(0f, with[model.Layout.HaltB]);
    }

    // ---- per-sample gradients in sample order -----------------------------------------------------------------------

    [Fact]
    public void ABatchGivesTheSameBitsOnOneTwoAndFourThreads()
    {
        var model = TrainableModel.Synthetic(TinyF32, 9);
        var batch = new List<TrainingSequence>
        {
            Sequence(), Sequence(request: "x", trace: "", steps: 1), Sequence(request: "count words: \"a b\"", steps: 2),
            Sequence(output: "{\"kind\":\"actions\",\"steps\":[]}"), Sequence(request: "hello there", trace: "missing: text", steps: 1),
            Sequence(request: "q", trace: "1: a\n2: b", steps: 2), Sequence(request: "zz", steps: 1),
        };
        string? first = null;
        BatchLoss? firstLoss = null;
        foreach (int threads in new[] { 1, 2, 4 })
        {
            var gradient = new float[model.Layout.Count];
            var loss = new GradientBatch(model, threads, 0.1f).Compute(batch, gradient);
            var h = new Fnv64();
            foreach (float g in gradient) h.Add(g);
            first ??= h.Hex;
            firstLoss ??= loss;
            Assert.Equal(first, h.Hex);
            Assert.Equal(firstLoss, loss);
        }
        Assert.True(firstLoss!.Value.TokenLoss > 1);
    }
}

/// <summary>
/// The training loss in double, from flat parameters in layout order, written for clarity: position by position like
/// the engine, Math.* functions, no SIMD, no tape. The halting targets are the F32 run's (they are piecewise constant,
/// constants of the loss); <c>TheHaltingTargetIsTheModelsOwnConvergenceRule</c> checks how that run sets them.
/// </summary>
internal sealed class TrainingLossD(ParameterLayout layout, TrainingSequence s, float[] f32Targets)
{
    private readonly ModelConfig _c = layout.Config;

    private (double[] HaltZ, double TokenLoss) Run(double[] p)
    {
        var c = _c;
        int d = c.DModel, hd = c.HeadDim, kvw = c.KvWidth, aw = c.AttnWidth, f = c.FfnDim, n = s.Length;
        var keys = new double[c.TotalLayers][][];
        var values = new double[c.TotalLayers][][];
        for (int l = 0; l < c.TotalLayers; l++) { keys[l] = new double[n][]; values[l] = new double[n][]; }

        double[] Vec(int at, int len) => p.AsSpan(at, len).ToArray();
        double[] MatVec(int at, int rows, int cols, double[] x)
        {
            var y = new double[rows];
            for (int r = 0; r < rows; r++)
            {
                double sum = 0;
                for (int k = 0; k < cols; k++) sum += p[at + r * cols + k] * x[k];
                y[r] = sum;
            }
            return y;
        }
        double[] Rms(double[] x, int gain)
        {
            double inv = 1 / Math.Sqrt(x.Sum(v => v * v) / x.Length + c.RmsEps);
            return x.Select((v, i) => v * inv * p[gain + i]).ToArray();
        }
        double[] Block(BlockOffsets o, int layer, int pos, double[] x)
        {
            var nx = Rms(x, o.AttnNorm);
            var q = Reference.RopeD(MatVec(o.Wq, aw, d, nx), hd, pos, c.RopeTheta);
            keys[layer][pos] = Reference.RopeD(MatVec(o.Wk, kvw, d, nx), hd, pos, c.RopeTheta);
            values[layer][pos] = MatVec(o.Wv, kvw, d, nx);
            var attn = new double[aw];
            int group = c.Heads / c.KvHeads;
            for (int h = 0; h < c.Heads; h++)
            {
                int kvo = h / group * hd;
                var sc = new double[pos + 1];
                for (int j = 0; j <= pos; j++)
                {
                    double dot = 0;
                    for (int k = 0; k < hd; k++) dot += q[h * hd + k] * keys[layer][j][kvo + k];
                    sc[j] = dot / Math.Sqrt(hd);
                }
                double max = sc.Max(), sum = sc.Sum(z => Math.Exp(z - max));
                for (int j = 0; j <= pos; j++)
                {
                    double w = Math.Exp(sc[j] - max) / sum;
                    for (int k = 0; k < hd; k++) attn[h * hd + k] += w * values[layer][j][kvo + k];
                }
            }
            var x1 = x.Zip(MatVec(o.Wo, d, aw, attn), (a, b) => a + b).ToArray();
            var n2 = Rms(x1, o.FfnNorm);
            var g = MatVec(o.W1, f, d, n2);
            var u = MatVec(o.W3, f, d, n2);
            var act = g.Select((v, i) => v / (1 + Math.Exp(-v)) * u[i]).ToArray();
            return x1.Zip(MatVec(o.W2, d, f, act), (a, b) => a + b).ToArray();
        }

        var haltZ = new List<double>();
        double tokenLoss = 0;
        int scored = 0;
        for (int pos = 0; pos < n; pos++)
        {
            var x = Vec(layout.Embed + s.Tokens[pos] * d, d);
            for (int l = 0; l < c.PreludeLayers; l++) x = Block(layout.Prelude[l], l, pos, x);
            var e = x;
            var h = e;
            int steps = pos == s.ThoughtPosition ? s.ThoughtSteps : 1;
            for (int t = 0; t < steps; t++)
            {
                x = MatVec(layout.Adapter, d, 2 * d, [.. h, .. e]);
                for (int l = 0; l < c.CoreLayers; l++) x = Block(layout.Core[l], c.PreludeLayers + l, pos, x);
                h = Rms(x, layout.StateNorm);
                if (pos == s.ThoughtPosition)
                    haltZ.Add(Enumerable.Range(0, d).Sum(i => p[layout.HaltW + i] * h[i]) + p[layout.HaltB]);
            }
            x = h;
            for (int l = 0; l < c.CodaLayers; l++) x = Block(layout.Coda[l], c.PreludeLayers + c.CoreLayers + l, pos, x);
            if (!s.Scored[pos]) continue;
            var normed = Rms(x, layout.FinalNorm);
            var logits = MatVec(layout.Embed, c.VocabSize, d, normed);
            double max = logits.Max();
            tokenLoss += Math.Log(logits.Sum(z => Math.Exp(z - max))) - (logits[s.Tokens[pos + 1]] - max);
            scored++;
        }
        return ([.. haltZ], tokenLoss / scored);
    }

    public double TokenLoss(double[] p) => Run(p).TokenLoss;

    public double HaltLoss(double[] p)
    {
        var z = Run(p).HaltZ;
        double total = 0;
        for (int t = 0; t < z.Length; t++)
        {
            double y = f32Targets[t];
            total += Math.Max(z[t], 0) + Math.Log(1 + Math.Exp(-Math.Abs(z[t]))) - y * z[t];
        }
        return total / z.Length;
    }
}
