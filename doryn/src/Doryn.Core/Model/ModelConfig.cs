namespace Doryn.Model;

/// <summary>How the weight matrices are stored. Embedding, norms and the halting head are always F32.</summary>
public enum WeightDType : byte
{
    F32 = 0,
    Q8_0 = 1,
}

/// <summary>Every dimension and default of a DORYN model. Immutable; mirrored field for field in the .dwt header (SPEC.md §3.2).</summary>
public sealed record ModelConfig
{
    public int VocabSize { get; init; } = ByteTokenizer.VocabSize;
    public int DModel { get; init; }
    public int Heads { get; init; }
    public int KvHeads { get; init; }
    public int HeadDim { get; init; }
    public int FfnDim { get; init; }
    public int PreludeLayers { get; init; }
    public int CoreLayers { get; init; }
    public int CodaLayers { get; init; }
    public int MaxSeqLen { get; init; }

    /// <summary>Default cap on latent iterations at a thought position (<c>&lt;|bot|&gt;</c>).</summary>
    public int MaxThoughtSteps { get; init; } = 24;

    /// <summary>Iterations at an ordinary position (no adaptive halting there).</summary>
    public int TokenSteps { get; init; } = 1;

    /// <summary>A thought may not halt before this many iterations.</summary>
    public int MinThoughtSteps { get; init; } = 1;

    public float RmsEps { get; init; } = 1e-5f;
    public float RopeTheta { get; init; } = 10000f;

    /// <summary>τ_p: halt when p_halt ≥ this.</summary>
    public float HaltThreshold { get; init; } = 0.5f;

    /// <summary>τ_δ: halt when ‖h_t − h_{t−1}‖₂ ≤ this.</summary>
    public float ConvergenceEpsilon { get; init; } = 1e-3f;

    public WeightDType WeightType { get; init; } = WeightDType.Q8_0;

    public int KvWidth => KvHeads * HeadDim;
    public int AttnWidth => Heads * HeadDim;
    public int TotalLayers => PreludeLayers + CoreLayers + CodaLayers;

    /// <summary>Test-sized: fast enough to run thousands of steps in a gate.</summary>
    public static ModelConfig Tiny => new()
    {
        DModel = 64, Heads = 2, KvHeads = 1, HeadDim = 32, FfnDim = 192,
        PreludeLayers = 1, CoreLayers = 2, CodaLayers = 1, MaxSeqLen = 256,
    };

    /// <summary>The default: ~6 M parameters, the re-read core about 3.5 MB in Q8_0 (L3-resident).</summary>
    public static ModelConfig Small => new()
    {
        DModel = 256, Heads = 4, KvHeads = 2, HeadDim = 64, FfnDim = 704,
        PreludeLayers = 2, CoreLayers = 4, CodaLayers = 2, MaxSeqLen = 1024,
    };

    public static ModelConfig Preset(string name) => name switch
    {
        "tiny" => Tiny,
        "small" => Small,
        _ => throw new ArgumentException($"unknown preset '{name}' (tiny, small)"),
    };

    /// <summary>Every rule of SPEC.md §3.2. Returns the first violation, or null.</summary>
    public string? Problem()
    {
        if (VocabSize != ByteTokenizer.VocabSize) return $"vocab_size must be {ByteTokenizer.VocabSize} (byte tokenizer v1)";
        if (DModel <= 0 || DModel % 32 != 0) return "d_model must be a positive multiple of 32";
        if (Heads <= 0 || KvHeads <= 0 || Heads % KvHeads != 0) return "n_kv_heads must divide n_heads";
        if (HeadDim <= 0 || HeadDim % 2 != 0) return "head_dim must be positive and even";
        if (Heads * HeadDim != DModel) return "n_heads × head_dim must equal d_model";
        if (FfnDim <= 0 || FfnDim % 32 != 0) return "ffn_dim must be a positive multiple of 32";
        if (PreludeLayers < 1 || CoreLayers < 1 || CodaLayers < 1) return "every stage needs at least one layer";
        if (PreludeLayers > 64 || CoreLayers > 64 || CodaLayers > 64) return "at most 64 layers per stage";
        if (MaxSeqLen < 16 || MaxSeqLen > 65536) return "max_seq_len must be in 16..65536";
        if (MaxThoughtSteps < 1 || MaxThoughtSteps > 256) return "max_thought_steps must be in 1..256";
        if (TokenSteps < 1 || TokenSteps > MaxThoughtSteps) return "token_steps must be in 1..max_thought_steps";
        if (MinThoughtSteps < 1 || MinThoughtSteps > MaxThoughtSteps) return "min_thought_steps must be in 1..max_thought_steps";
        if (!(RmsEps > 0) || !float.IsFinite(RmsEps)) return "rms_eps must be positive";
        if (!(RopeTheta > 1) || !float.IsFinite(RopeTheta)) return "rope_theta must exceed 1";
        if (!(HaltThreshold > 0 && HaltThreshold <= 1)) return "halt_threshold must be in (0, 1]";
        if (!(ConvergenceEpsilon >= 0) || !float.IsFinite(ConvergenceEpsilon)) return "convergence_epsilon must be ≥ 0";
        if (!Enum.IsDefined(WeightType)) return "unknown weight dtype";
        return null;
    }

    public ModelConfig Validated() => Problem() is { } p ? throw new ArgumentException($"invalid model config: {p}") : this;
}
