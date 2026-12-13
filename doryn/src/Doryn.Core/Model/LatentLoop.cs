using Doryn.Tensors;

namespace Doryn.Model;

/// <summary>Why the latent loop stopped at a position.</summary>
public enum HaltReason : byte
{
    /// <summary>An ordinary position: it ran the config's TokenSteps, with no adaptive halting.</summary>
    TokenSteps = 0,
    /// <summary>p_halt ≥ τ_p.</summary>
    HaltHead = 1,
    /// <summary>‖h_t − h_{t−1}‖₂ ≤ τ_δ, or r_t ≤ τ_r (<see cref="Convergence"/>).</summary>
    Converged = 2,
    /// <summary>The step cap was reached.</summary>
    MaxSteps = 3,
}

/// <summary>
/// Halting rules for thought positions in one request. Defaults come from the model's config. τ_r has no per-request
/// override: the engine stops where the model was trained to (PATHWAY §12, Pass 2).
/// </summary>
public readonly record struct HaltingPolicy(int MaxSteps, int MinSteps, float HaltThreshold, float ConvergenceEpsilon,
                                            float RelativeConvergence)
{
    public static HaltingPolicy From(ModelConfig c) =>
        new(c.MaxThoughtSteps, c.MinThoughtSteps, c.HaltThreshold, c.ConvergenceEpsilon, c.RelativeConvergence);

    /// <summary>Exactly <paramref name="steps"/> iterations at every thought: every halting test disabled (benchmarks, references).</summary>
    public static HaltingPolicy Fixed(int steps) => new(steps, steps, float.PositiveInfinity, float.NegativeInfinity, 0f);

    public HaltingPolicy Validated()
    {
        if (MaxSteps < 1 || MaxSteps > 256) throw new ArgumentException("max thought steps must be in 1..256");
        if (MinSteps < 1 || MinSteps > MaxSteps) throw new ArgumentException("min thought steps must be in 1..max");
        if (float.IsNaN(HaltThreshold) || float.IsNaN(ConvergenceEpsilon)) throw new ArgumentException("halting thresholds can't be NaN");
        if (!(BitConverter.SingleToInt32Bits(RelativeConvergence) == 0 || (RelativeConvergence > 0 && RelativeConvergence < 1)))
            throw new ArgumentException("relative convergence must be 0 (off) or in (0, 1)");
        if (RelativeConvergence > 0 && ConvergenceEpsilon != 0)
            throw new ArgumentException("a relative convergence above 0 needs a convergence epsilon of 0: only one convergence rule may apply");
        return this;
    }
}

/// <summary>
/// The relative convergence rule (PATHWAY §12, Pass 2), in one place so that the engine's stop and the training target
/// (PATHWAY_NEXT §7, item 3) compute the same bits (SPEC.md §2). δ is <see cref="Kernels.L2Distance"/>(h_t, h_{t−1}) and
/// ‖h_t‖₂ is √<see cref="Lanes.Dot"/>(h_t, h_t): both reduce in the fixed 8-lane order with unfused products, and the
/// square root and the division round as IEEE 754 requires, so the bits are the same on every machine.
/// </summary>
public static class Convergence
{
    /// <summary>‖h‖₂ = √(Lanes.Dot(h, h)).</summary>
    public static float Norm(ReadOnlySpan<float> h) => MathF.Sqrt(Lanes.Dot(h, h));

    /// <summary>
    /// r_t = δ / ‖h_t‖₂. A state that didn't move gives 0, even at the zero vector; one that moved to the zero vector
    /// gives +∞. A NaN anywhere gives NaN, which no τ_r accepts.
    /// </summary>
    public static float Ratio(float delta, float norm) => delta == 0f ? 0f : norm == 0f ? float.PositiveInfinity : delta / norm;

    /// <summary>Whether the rule stops the loop at h_t, whose distance from h_{t−1} is δ. τ_r = 0 turns it off.</summary>
    public static bool Reached(float delta, ReadOnlySpan<float> h, float tau) => tau > 0f && Ratio(delta, Norm(h)) <= tau;
}

/// <summary>What the loop did at one position: iterations run, why it stopped, and the last step's p_halt and δ.</summary>
public readonly record struct ThoughtRecord(int Position, int Token, int Steps, HaltReason Reason, float PHalt, float Delta)
{
    public bool IsThought => Reason != HaltReason.TokenSteps;
}

/// <summary>One latent step seen through the Logit Lens: FinalNorm(h_t)·Embedᵀ, skipping the coda.</summary>
public sealed record LatentStep(int Position, int Step, float PHalt, float Delta, IReadOnlyList<LensToken> Top);

/// <summary>A token and its Logit-Lens probability.</summary>
public readonly record struct LensToken(int Token, float Probability)
{
    public override string ToString() => $"{ByteTokenizer.Display(Token)} {Probability:0.000}";
}

/// <summary>Receives every latent step at thought positions when --trace-latent is on. Observing must not change results.</summary>
public interface ILatentTraceSink
{
    int TopK { get; }
    void OnStep(LatentStep step);
}

/// <summary>Keeps every traced step in memory.</summary>
public sealed class LatentTraceRecorder(int topK = 5) : ILatentTraceSink
{
    private readonly List<LatentStep> _steps = [];
    public int TopK { get; } = topK;
    public IReadOnlyList<LatentStep> Steps => _steps;
    public void OnStep(LatentStep step) => _steps.Add(step);
}
