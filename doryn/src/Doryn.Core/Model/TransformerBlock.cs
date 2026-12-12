using Doryn.Tensors;

namespace Doryn.Model;

/// <summary>Scratch one block needs, all inside the request's arena.</summary>
internal readonly ref struct BlockScratch
{
    public required Span<float> Normed { get; init; }     // d
    public required Span<float> Q { get; init; }          // heads·hd
    public required Span<float> AttnOut { get; init; }    // heads·hd
    public required Span<float> Tmp { get; init; }        // d
    public required Span<float> Gate { get; init; }       // ffn
    public required Span<float> Up { get; init; }         // ffn
    public required Span<float> Scores { get; init; }     // ≥ positions
}

/// <summary>A pre-norm transformer block for one position: x += Attn(RMSNorm(x)); x += SwiGLU(RMSNorm(x)).</summary>
internal static class TransformerBlock
{
    /// <summary>
    /// Updates the residual <paramref name="x"/> in place. Writes this position's K and V into slot <paramref name="pos"/>
    /// of the layer's cache (overwriting it, which is how core layers avoid growing with depth), then attends over
    /// slots 0..pos.
    /// </summary>
    public static void Forward(BlockWeights w, ModelConfig c, RopeTable rope, in BlockScratch s,
                               Span<float> keys, Span<float> values, int pos, Span<float> x)
    {
        int kv = c.KvWidth;
        var k = keys.Slice(pos * kv, kv);
        var v = values.Slice(pos * kv, kv);

        Kernels.RmsNorm(x, w.AttnNorm.Span, c.RmsEps, s.Normed);
        w.Wq.Apply(s.Normed, s.Q);
        w.Wk.Apply(s.Normed, k);
        w.Wv.Apply(s.Normed, v);
        rope.Apply(s.Q, pos);
        rope.Apply(k, pos);
        Kernels.AttendOne(s.Q, keys, values, pos + 1, c.Heads, c.KvHeads, c.HeadDim, s.Scores, s.AttnOut);
        w.Wo.Apply(s.AttnOut, s.Tmp);
        Lanes.Add(s.Tmp, x);

        Kernels.RmsNorm(x, w.FfnNorm.Span, c.RmsEps, s.Normed);
        w.W1.Apply(s.Normed, s.Gate);
        w.W3.Apply(s.Normed, s.Up);
        Kernels.SwiGlu(s.Gate, s.Up, s.Gate);
        w.W2.Apply(s.Gate, s.Tmp);
        Lanes.Add(s.Tmp, x);
    }
}
