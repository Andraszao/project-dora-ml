namespace Doryn.Model;

/// <summary>Why the latent loop stopped at a position.</summary>
public enum HaltReason : byte
{
    /// <summary>An ordinary position: it ran the config's TokenSteps, with no adaptive halting.</summary>
    TokenSteps = 0,
    /// <summary>p_halt ≥ τ_p.</summary>
    HaltHead = 1,
    /// <summary>‖h_t − h_{t−1}‖₂ ≤ τ_δ.</summary>
    Converged = 2,
    /// <summary>The step cap was reached.</summary>
    MaxSteps = 3,
}

/// <summary>Halting rules for thought positions in one request. Defaults come from the model's config.</summary>
public readonly record struct HaltingPolicy(int MaxSteps, int MinSteps, float HaltThreshold, float ConvergenceEpsilon)
{
    public static HaltingPolicy From(ModelConfig c) => new(c.MaxThoughtSteps, c.MinThoughtSteps, c.HaltThreshold, c.ConvergenceEpsilon);

    /// <summary>Exactly <paramref name="steps"/> iterations at every thought: both halting tests disabled (benchmarks, references).</summary>
    public static HaltingPolicy Fixed(int steps) => new(steps, steps, float.PositiveInfinity, float.NegativeInfinity);

    public HaltingPolicy Validated()
    {
        if (MaxSteps < 1 || MaxSteps > 256) throw new ArgumentException("max thought steps must be in 1..256");
        if (MinSteps < 1 || MinSteps > MaxSteps) throw new ArgumentException("min thought steps must be in 1..max");
        if (float.IsNaN(HaltThreshold) || float.IsNaN(ConvergenceEpsilon)) throw new ArgumentException("halting thresholds can't be NaN");
        return this;
    }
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
