using Doryn.Model;
using Doryn.Tensors;
using Xunit;

namespace Doryn.Tests;

/// <summary>
/// τ_r (PATHWAY §12, Pass 2; SPEC.md §2): r_t = ‖h_t − h_{t−1}‖₂ / ‖h_t‖₂ in the fixed lane order, with its zero branches;
/// the config's and the policy's range and one-rule checks; and the engine stopping exactly where r_t first reaches τ_r.
/// </summary>
[Trait(Bricks.Trait, Bricks.Model)]
public class RelativeConvergenceTests
{
    private static int Bits(float x) => BitConverter.SingleToInt32Bits(x);

    [Fact]
    public void TheRatioTheNormAndTheZeroBranches()
    {
        Assert.Equal(0f, Convergence.Ratio(0f, 0f));                          // didn't move, even at the zero vector
        Assert.Equal(0f, Convergence.Ratio(0f, 3f));
        Assert.Equal(float.PositiveInfinity, Convergence.Ratio(2f, 0f));      // moved to the zero vector
        Assert.Equal(0.75f, Convergence.Ratio(3f, 4f));
        Assert.True(float.IsNaN(Convergence.Ratio(float.NaN, 4f)));
        Assert.True(float.IsNaN(Convergence.Ratio(1f, float.NaN)));
        Assert.Equal(5f, Convergence.Norm([3f, 4f]));
        Assert.Equal(0f, Convergence.Norm([]));
        var rng = new SplitMix64(5);
        for (int n = 0; n <= 70; n++)
        {
            var h = new float[n];
            for (int i = 0; i < n; i++) h[i] = rng.NextSigned() * MathF.Pow(10f, rng.NextInt(5) - 2);
            Assert.Equal(Bits(MathF.Sqrt(Reference.LaneDot(h, h))), Bits(Convergence.Norm(h)));
        }
    }

    [Fact]
    public void ReachedIsInclusiveAndZeroTurnsItOff()
    {
        float[] h = [3f, 4f];                                                 // ‖h‖₂ = 5
        Assert.True(Convergence.Reached(1f, h, 0.2f));                        // r = 1/5 rounds to 0.2f: ≤ is inclusive
        Assert.False(Convergence.Reached(1f, h, MathF.BitDecrement(0.2f)));
        Assert.False(Convergence.Reached(0f, h, 0f));                         // τ_r = 0 is off, even at r = 0
        Assert.True(Convergence.Reached(0f, h, 0.02f));
        Assert.True(Convergence.Reached(0f, [0f, 0f], 0.02f));
        Assert.False(Convergence.Reached(1f, [0f, 0f], MathF.BitDecrement(1f)));
        Assert.False(Convergence.Reached(float.NaN, h, MathF.BitDecrement(1f)));
    }

    [Fact]
    public void TheConfigAllowsOneConvergenceRuleAndTheViewsThisBuildImplements()
    {
        var tau = ModelConfig.Tiny with { ConvergenceEpsilon = 0f, RelativeConvergence = 0.02f };
        Assert.Null(tau.Problem());
        Assert.Null((tau with { RelativeConvergence = MathF.BitDecrement(1f) }).Problem());
        Assert.Null((tau with { RelativeConvergence = float.Epsilon }).Problem());
        Assert.Null((ModelConfig.Tiny with { ConvergenceEpsilon = 0f }).Problem());
        Assert.Equal(0f, ModelConfig.Tiny.RelativeConvergence);
        Assert.Equal(0, ModelConfig.Tiny.RequestView);
        foreach (float bad in new[] { 1f, 1.5f, -0f, -float.Epsilon, -0.5f, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            Assert.StartsWith("relative_convergence must be 0 (off) or in (0, 1)", (tau with { RelativeConvergence = bad }).Problem());
        Assert.Contains("only one convergence rule", (tau with { ConvergenceEpsilon = 1e-3f }).Problem());
        Assert.Contains("only one convergence rule", (tau with { ConvergenceEpsilon = float.Epsilon }).Problem());
        Assert.Null((ModelConfig.Tiny with { RequestView = 1 }).Problem());
        Assert.Null((ModelConfig.Tiny with { RequestView = 2 }).Problem());
        Assert.StartsWith("request_view 3 isn't implemented: this build reads views 0 (the raw request) to 2", (ModelConfig.Tiny with { RequestView = 3 }).Problem());
        Assert.StartsWith("request_view 4294967295 isn't implemented", (ModelConfig.Tiny with { RequestView = -1 }).Problem());
        Assert.Throws<ArgumentException>(() => ModelWeights.Synthetic(ModelConfig.Tiny with { RelativeConvergence = 0.02f }, 1));
    }

    [Fact]
    public void ThePolicyCarriesTauAndRefusesWhatTheConfigRefuses()
    {
        var c = ModelConfig.Tiny with { ConvergenceEpsilon = 0f, RelativeConvergence = 0.02f };
        Assert.Equal(0.02f, HaltingPolicy.From(c).RelativeConvergence);
        Assert.Equal(0.02f, new GenerationRequest { Prompt = "x" }.Policy(c).RelativeConvergence);
        Assert.Equal(0f, HaltingPolicy.Fixed(4).RelativeConvergence);
        Assert.Equal(0f, new GenerationRequest { Prompt = "x" }.Policy(ModelConfig.Tiny).RelativeConvergence);
        // τ_r has no per-request override, and an ε override would add the absolute rule to a τ_r model.
        Assert.Throws<ArgumentException>(() => new GenerationRequest { Prompt = "x", ConvergenceEpsilon = 1e-3f }.Policy(c));
        Assert.Equal(0.02f, new GenerationRequest { Prompt = "x", ConvergenceEpsilon = 0f }.Policy(c).RelativeConvergence);
        var p = HaltingPolicy.From(c);
        Assert.Equal(p, p.Validated());
        foreach (float bad in new[] { 1f, -0f, -0.5f, float.NaN, float.PositiveInfinity })
            Assert.Throws<ArgumentException>(() => (p with { RelativeConvergence = bad }).Validated());
        Assert.Throws<ArgumentException>(() => (p with { ConvergenceEpsilon = 1e-3f }).Validated());
    }

    /// <summary>State-norm gains that differ per channel, so ‖h_t‖₂ differs from ‖h_{t−1}‖₂ by more than rounding.</summary>
    private static void UnevenGains(string name, float[] v)
    {
        if (name == "core.state_norm")
            for (int i = 0; i < v.Length; i++) v[i] = 0.25f + 1.5f * i / v.Length;
    }

    private static RecurrentModel Tau(float tau) =>
        Models.Tiny(tweak: c => c with { ConvergenceEpsilon = 0f, RelativeConvergence = tau }, edit: UnevenGains);

    [Fact]
    public void TheEngineStopsWhereRtFirstReachesTau()
    {
        const int Max = 24;
        var request = new GenerationRequest
        {
            Prompt = "add 2 and 3", MaxNewTokens = 32, Mode = GenerationMode.Plan,
            MinThoughtSteps = 2, MaxThoughtSteps = Max, HaltThreshold = 2f,      // the halting head never fires
        };
        // The states of a run no rule stops, and r_t recomputed from them with the scalar lane-order emulation.
        var probe = new LatentStateRecorder();
        var free = new Generator(Tau(0f)).Generate(request with { MinThoughtSteps = Max }, probe: probe);
        Assert.Equal(Max, free.Thoughts.Single().Steps);
        Assert.Equal(Max, probe.States.Count);
        var r = new float[Max + 1];
        for (int t = 1; t <= Max; t++)
        {
            float[] h = probe.States[t - 1], previous = t == 1 ? probe.Prelude! : probe.States[t - 2];
            var d = h.Zip(previous, (x, y) => x - y).ToArray();
            float delta = MathF.Sqrt(Reference.LaneDot(d, d)), norm = MathF.Sqrt(Reference.LaneDot(h, h));
            Assert.True(delta > 0 && norm > 0);
            r[t] = delta / norm;
        }
        // Each τ_r stops at the first step from min_thought_steps on whose r_t ≤ τ_r, or runs to the cap. The τ values
        // sit at and one ulp below measured r_t, where a non-monotone stretch makes "first" differ from "nearest".
        int Expected(float tau, int min)
        {
            for (int t = min; t <= Max; t++) if (r[t] <= tau) return t;
            return -1;
        }
        float lowest = r[2..].Min();
        float[] taus = [r[3], MathF.BitDecrement(r[3]), r[15], MathF.BitDecrement(r[13]), r[Max], MathF.BitDecrement(lowest)];
        var outcomes = new HashSet<(int, HaltReason)>();
        foreach (float tau in taus)
        {
            Assert.True(tau > 0 && tau < 1, $"τ_r {tau} is outside (0, 1)");
            foreach (int min in new[] { 2, 4 })
            {
                var got = new Generator(Tau(tau)).Generate(request with { MinThoughtSteps = min }).Thoughts.Single();
                int want = Expected(tau, min);
                var expected = want < 0 ? (Max, HaltReason.MaxSteps) : (want, HaltReason.Converged);
                Assert.Equal(expected, (got.Steps, got.Reason));
                outcomes.Add(expected);
            }
        }
        // The sweep reaches early stops, a stop that min_thought_steps delays, and the cap.
        Assert.Contains((Max, HaltReason.MaxSteps), outcomes);
        Assert.True(outcomes.Count >= 6, string.Join(" ", outcomes));
        Assert.NotEqual(Expected(r[3], 2), Expected(r[3], 4));
    }
}
