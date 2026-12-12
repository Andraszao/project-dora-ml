using Doryn.Model;
using Doryn.Tensors;

namespace Doryn.Training;

/// <summary>Where one transformer block's tensors start in the flat parameter vector.</summary>
public readonly record struct BlockOffsets(int AttnNorm, int Wq, int Wk, int Wv, int Wo, int FfnNorm, int W1, int W3, int W2);

/// <summary>
/// Every canonical tensor of a config (<see cref="ModelWeights.Specs"/>, file order) at an offset in one flat float
/// vector: what the trainer updates, what a gradient buffer mirrors and what <see cref="AdamOptimizer"/> sees.
/// </summary>
public sealed class ParameterLayout
{
    public ParameterLayout(ModelConfig config)
    {
        Config = config.Validated();
        Specs = ModelWeights.Specs(Config);
        Offsets = new int[Specs.Count];
        long at = 0;
        for (int i = 0; i < Specs.Count; i++)
        {
            Offsets[i] = checked((int)at);
            at += Specs[i].Elements;
        }
        Count = checked((int)at);
        int Of(string name) => Offsets[Specs.ToList().FindIndex(s => s.Name == name)];
        BlockOffsets Block(string p) => new(Of($"{p}.attn_norm"), Of($"{p}.wq"), Of($"{p}.wk"), Of($"{p}.wv"), Of($"{p}.wo"),
                                            Of($"{p}.ffn_norm"), Of($"{p}.w1"), Of($"{p}.w3"), Of($"{p}.w2"));
        Embed = Of("embed");
        Prelude = Enumerable.Range(0, Config.PreludeLayers).Select(i => Block($"prelude.{i}")).ToArray();
        Adapter = Of("core.adapter");
        Core = Enumerable.Range(0, Config.CoreLayers).Select(i => Block($"core.{i}")).ToArray();
        StateNorm = Of("core.state_norm");
        HaltW = Of("halt.w");
        HaltB = Of("halt.b");
        Coda = Enumerable.Range(0, Config.CodaLayers).Select(i => Block($"coda.{i}")).ToArray();
        FinalNorm = Of("final_norm");
    }

    public ModelConfig Config { get; }
    public IReadOnlyList<TensorSpec> Specs { get; }
    public int[] Offsets { get; }

    /// <summary>Parameters in all.</summary>
    public int Count { get; }

    public int Embed { get; }
    public BlockOffsets[] Prelude { get; }
    public int Adapter { get; }
    public BlockOffsets[] Core { get; }
    public int StateNorm { get; }
    public int HaltW { get; }
    public int HaltB { get; }
    public BlockOffsets[] Coda { get; }
    public int FinalNorm { get; }

    /// <summary>The tensor that holds parameter <paramref name="index"/>.</summary>
    public TensorSpec SpecOf(int index)
    {
        int i = Array.BinarySearch(Offsets, index);
        return Specs[i >= 0 ? i : ~i - 1];
    }
}

/// <summary>
/// The model as the trainer holds it: F32 parameters in one flat vector (<see cref="ParameterLayout"/>), and the RoPE
/// tables the engine builds from the same config. <see cref="ToWeights"/> gives the engine's <see cref="ModelWeights"/>.
/// </summary>
public sealed class TrainableModel
{
    public TrainableModel(ParameterLayout layout, float[] parameters)
    {
        if (parameters.Length != layout.Count) throw new ArgumentException($"{parameters.Length} parameters for a layout of {layout.Count}");
        if (layout.Config.TokenSteps != 1) throw new ArgumentException("the trainer needs token_steps = 1 (PATHWAY §4)");
        Layout = layout;
        Parameters = parameters;
        Rope = new RopeTable(layout.Config.MaxSeqLen, layout.Config.HeadDim, layout.Config.RopeTheta);
    }

    public ParameterLayout Layout { get; }
    public ModelConfig Config => Layout.Config;
    public float[] Parameters { get; }
    public RopeTable Rope { get; }

    /// <summary>The parameters of <paramref name="weights"/> in layout order (Q8_0 matrices dequantized).</summary>
    public static TrainableModel FromWeights(ModelWeights weights)
    {
        var layout = new ParameterLayout(weights.Config with { WeightType = WeightDType.F32 });
        var p = new float[layout.Count];
        int i = 0;
        foreach (var (spec, payload) in weights.Tensors())
        {
            float[] values = payload.DType == WeightDType.F32
                ? payload.F32.ToArray()
                : WeightMatrix.FromQ8(payload.Quants, payload.Scales, spec.Rows, spec.Cols).ToFloats();
            values.CopyTo(p, layout.Offsets[i++]);
        }
        return new TrainableModel(layout, p);
    }

    /// <summary>The shipped synthetic initialiser (PATHWAY §5), in F32.</summary>
    public static TrainableModel Synthetic(ModelConfig config, ulong seed) =>
        FromWeights(ModelWeights.Synthetic(config with { WeightType = WeightDType.F32 }, seed));

    /// <summary>The engine's weights, with matrices stored as <paramref name="dtype"/> (quantized for Q8_0).</summary>
    public ModelWeights ToWeights(WeightDType dtype, string provenance, bool trained)
    {
        var config = Config with { WeightType = dtype };
        int next = 0;
        return ModelWeights.FromTensors(config, spec =>
        {
            int at = Layout.Offsets[next++];
            var v = Parameters.AsSpan(at, (int)spec.Elements).ToArray();
            if (!spec.IsWeightMatrix || dtype == WeightDType.F32) return TensorPayload.Floats(v);
            var q = new sbyte[v.Length];
            var s = new float[v.Length / Q8_0.BlockSize];
            Q8_0.Quantize(v, spec.Rows, spec.Cols, q, s);
            return new TensorPayload(WeightDType.Q8_0, default, q, s);
        }, provenance, trained);
    }
}
