using Doryn.Tensors;

namespace Doryn.Model;

/// <summary>One canonical tensor (SPEC.md §3.4). <see cref="IsWeightMatrix"/> tensors take the file's weight dtype; the rest are F32.</summary>
public readonly record struct TensorSpec(string Name, int Rank, int Rows, int Cols, bool IsWeightMatrix)
{
    public long Elements => (long)Rows * Cols;
}

/// <summary>A tensor's stored values: floats, or Q8_0 quants and scales.</summary>
public sealed record TensorPayload(WeightDType DType, ReadOnlyMemory<float> F32, ReadOnlyMemory<sbyte> Quants, ReadOnlyMemory<float> Scales)
{
    public static TensorPayload Floats(ReadOnlyMemory<float> values) => new(WeightDType.F32, values, default, default);
}

/// <summary>The weights of one pre-norm transformer block.</summary>
public sealed class BlockWeights
{
    public required ReadOnlyMemory<float> AttnNorm { get; init; }
    public required WeightMatrix Wq { get; init; }
    public required WeightMatrix Wk { get; init; }
    public required WeightMatrix Wv { get; init; }
    public required WeightMatrix Wo { get; init; }
    public required ReadOnlyMemory<float> FfnNorm { get; init; }
    public required WeightMatrix W1 { get; init; }   // SwiGLU gate
    public required WeightMatrix W3 { get; init; }   // SwiGLU up
    public required WeightMatrix W2 { get; init; }   // SwiGLU down
}

/// <summary>Every tensor of a DORYN model, immutable after construction and shared by all requests.</summary>
public sealed class ModelWeights
{
    public required ModelConfig Config { get; init; }
    public required ReadOnlyMemory<float> Embed { get; init; }      // [vocab, d]; also the tied LM head
    public required BlockWeights[] Prelude { get; init; }
    public required WeightMatrix Adapter { get; init; }             // [d, 2d], input [h_{t-1}; e]
    public required BlockWeights[] Core { get; init; }
    public required ReadOnlyMemory<float> StateNorm { get; init; }
    public required ReadOnlyMemory<float> HaltW { get; init; }
    public required float HaltB { get; init; }
    public required BlockWeights[] Coda { get; init; }
    public required ReadOnlyMemory<float> FinalNorm { get; init; }
    public string Provenance { get; init; } = "";
    public bool Trained { get; init; }

    /// <summary>The canonical tensors of a config, in file order.</summary>
    public static IReadOnlyList<TensorSpec> Specs(ModelConfig c)
    {
        int d = c.DModel;
        var specs = new List<TensorSpec> { new("embed", 2, c.VocabSize, d, false) };
        void Block(string prefix)
        {
            specs.Add(new($"{prefix}.attn_norm", 1, d, 1, false));
            specs.Add(new($"{prefix}.wq", 2, c.AttnWidth, d, true));
            specs.Add(new($"{prefix}.wk", 2, c.KvWidth, d, true));
            specs.Add(new($"{prefix}.wv", 2, c.KvWidth, d, true));
            specs.Add(new($"{prefix}.wo", 2, d, c.AttnWidth, true));
            specs.Add(new($"{prefix}.ffn_norm", 1, d, 1, false));
            specs.Add(new($"{prefix}.w1", 2, c.FfnDim, d, true));
            specs.Add(new($"{prefix}.w3", 2, c.FfnDim, d, true));
            specs.Add(new($"{prefix}.w2", 2, d, c.FfnDim, true));
        }
        for (int i = 0; i < c.PreludeLayers; i++) Block($"prelude.{i}");
        specs.Add(new("core.adapter", 2, d, 2 * d, true));
        for (int i = 0; i < c.CoreLayers; i++) Block($"core.{i}");
        specs.Add(new("core.state_norm", 1, d, 1, false));
        specs.Add(new("halt.w", 1, d, 1, false));
        specs.Add(new("halt.b", 1, 1, 1, false));
        for (int i = 0; i < c.CodaLayers; i++) Block($"coda.{i}");
        specs.Add(new("final_norm", 1, d, 1, false));
        return specs;
    }

    /// <summary>Total parameters of a config.</summary>
    public static long ParameterCount(ModelConfig c) => Specs(c).Sum(s => s.Elements);

    /// <summary>Builds the model from one payload per canonical tensor, requested in file order.</summary>
    public static ModelWeights FromTensors(ModelConfig config, Func<TensorSpec, TensorPayload> payloadOf, string provenance, bool trained)
    {
        config.Validated();
        var specs = Specs(config);
        int next = 0;
        TensorPayload Take(string name)
        {
            var spec = specs[next++];
            if (spec.Name != name) throw new InvalidOperationException($"tensor order: expected {spec.Name}, asked for {name}");
            var p = payloadOf(spec);
            var want = spec.IsWeightMatrix ? config.WeightType : WeightDType.F32;
            if (p.DType != want) throw new InvalidDataException($"{name}: dtype {p.DType}, expected {want}");
            return p;
        }
        ReadOnlyMemory<float> Vec(string name)
        {
            var p = Take(name);
            var spec = specs[next - 1];
            if (p.F32.Length != spec.Elements) throw new InvalidDataException($"{name}: {p.F32.Length} floats, expected {spec.Elements}");
            return p.F32;
        }
        WeightMatrix Mat(string name)
        {
            var p = Take(name);
            var spec = specs[next - 1];
            return p.DType == WeightDType.F32
                ? WeightMatrix.FromF32(p.F32, spec.Rows, spec.Cols)
                : WeightMatrix.FromQ8(p.Quants, p.Scales, spec.Rows, spec.Cols);
        }
        BlockWeights Block(string prefix) => new()
        {
            AttnNorm = Vec($"{prefix}.attn_norm"), Wq = Mat($"{prefix}.wq"), Wk = Mat($"{prefix}.wk"), Wv = Mat($"{prefix}.wv"),
            Wo = Mat($"{prefix}.wo"), FfnNorm = Vec($"{prefix}.ffn_norm"), W1 = Mat($"{prefix}.w1"), W3 = Mat($"{prefix}.w3"),
            W2 = Mat($"{prefix}.w2"),
        };

        var embed = Vec("embed");
        var prelude = Enumerable.Range(0, config.PreludeLayers).Select(i => Block($"prelude.{i}")).ToArray();
        var adapter = Mat("core.adapter");
        var core = Enumerable.Range(0, config.CoreLayers).Select(i => Block($"core.{i}")).ToArray();
        var stateNorm = Vec("core.state_norm");
        var haltW = Vec("halt.w");
        float haltB = Vec("halt.b").Span[0];
        var coda = Enumerable.Range(0, config.CodaLayers).Select(i => Block($"coda.{i}")).ToArray();
        var finalNorm = Vec("final_norm");
        if (next != specs.Count) throw new InvalidOperationException("not every tensor was read");
        return new ModelWeights
        {
            Config = config, Embed = embed, Prelude = prelude, Adapter = adapter, Core = core, StateNorm = stateNorm,
            HaltW = haltW, HaltB = haltB, Coda = coda, FinalNorm = finalNorm, Provenance = provenance, Trained = trained,
        };
    }

    /// <summary>Every tensor with its stored payload, in file order (what the .dwt writer serializes).</summary>
    public IEnumerable<(TensorSpec Spec, TensorPayload Payload)> Tensors()
    {
        var specs = Specs(Config);
        var payloads = new List<TensorPayload> { TensorPayload.Floats(Embed) };
        void Block(BlockWeights b)
        {
            payloads.Add(TensorPayload.Floats(b.AttnNorm));
            payloads.AddRange([Of(b.Wq), Of(b.Wk), Of(b.Wv), Of(b.Wo)]);
            payloads.Add(TensorPayload.Floats(b.FfnNorm));
            payloads.AddRange([Of(b.W1), Of(b.W3), Of(b.W2)]);
        }
        foreach (var b in Prelude) Block(b);
        payloads.Add(Of(Adapter));
        foreach (var b in Core) Block(b);
        payloads.Add(TensorPayload.Floats(StateNorm));
        payloads.Add(TensorPayload.Floats(HaltW));
        payloads.Add(TensorPayload.Floats(new[] { HaltB }));
        foreach (var b in Coda) Block(b);
        payloads.Add(TensorPayload.Floats(FinalNorm));
        return specs.Zip(payloads);
    }

    private static TensorPayload Of(WeightMatrix m) => new(m.DType, m.F32, m.Quants, m.Scales);

    /// <summary>
    /// Seeded synthetic weights: <b>untrained</b>. Matrices uniform in ±1/√cols, embedding in ±1, norm gains 1, the halting
    /// bias −1. <paramref name="edit"/> may change any tensor's floats (by name) before quantization; tests use it to build
    /// models with known behaviour.
    /// </summary>
    public static ModelWeights Synthetic(ModelConfig config, ulong seed, Action<string, float[]>? edit = null)
    {
        config.Validated();
        var rng = new SplitMix64(seed);
        var floats = new Dictionary<string, float[]>();
        foreach (var spec in Specs(config))
        {
            var v = new float[spec.Elements];
            if (spec.Name == "embed") rng.Fill(v, 1f);
            else if (spec.Name == "halt.b") v[0] = -1f;
            else if (spec.Name == "halt.w") rng.Fill(v, 1f / MathF.Sqrt(config.DModel));
            else if (spec.IsWeightMatrix) rng.Fill(v, 1f / MathF.Sqrt(spec.Cols));
            else v.AsSpan().Fill(1f);
            edit?.Invoke(spec.Name, v);
            floats[spec.Name] = v;
        }
        return FromTensors(config, spec =>
        {
            var v = floats[spec.Name];
            if (!spec.IsWeightMatrix || config.WeightType == WeightDType.F32) return TensorPayload.Floats(v);
            var q = new sbyte[v.Length];
            var s = new float[v.Length / Q8_0.BlockSize];
            Q8_0.Quantize(v, spec.Rows, spec.Cols, q, s);
            return new TensorPayload(WeightDType.Q8_0, default, q, s);
        }, $"synthetic seed={seed} (untrained)", trained: false);
    }
}
