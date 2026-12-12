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

/// <summary>B-16: the scratch <see cref="TransformerBlock.ForwardRows"/> needs for n positions, all inside the request's arena.</summary>
internal readonly ref struct RowScratch
{
    public required Span<float> Normed { get; init; }     // n·d
    public required Span<float> Q { get; init; }          // n·heads·hd
    public required Span<float> AttnOut { get; init; }    // n·heads·hd
    public required Span<float> Tmp { get; init; }        // n·d
    public required Span<float> Gate { get; init; }       // n·ffn
    public required Span<float> Up { get; init; }         // n·ffn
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

    /// <summary>
    /// B-16: <see cref="Forward"/> for <paramref name="n"/> consecutive positions from <paramref name="pos0"/>
    /// (<paramref name="x"/>: [n, d]), bit for bit what n calls in order give. Each row is normed, roped and attended as
    /// one position is; each matrix is read once for all n rows (<see cref="WeightMatrix.ApplyRows"/>). Row j attends over
    /// slots 0..pos0+j: the run's later K/V rows are already written but never read by it.
    /// </summary>
    public static void ForwardRows(BlockWeights w, ModelConfig c, RopeTable rope, in RowScratch s,
                                   Span<float> keys, Span<float> values, int pos0, int n, Span<float> x)
    {
        int d = c.DModel, kv = c.KvWidth, aw = c.AttnWidth, ffn = c.FfnDim;
        var ks = keys.Slice(pos0 * kv, n * kv);
        var vs = values.Slice(pos0 * kv, n * kv);

        for (int j = 0; j < n; j++) Kernels.RmsNorm(x.Slice(j * d, d), w.AttnNorm.Span, c.RmsEps, s.Normed.Slice(j * d, d));
        w.Wq.ApplyRows(s.Normed, s.Q, n);
        w.Wk.ApplyRows(s.Normed, ks, n);
        w.Wv.ApplyRows(s.Normed, vs, n);
        for (int j = 0; j < n; j++)
        {
            var q = s.Q.Slice(j * aw, aw);
            rope.Apply(q, pos0 + j);
            rope.Apply(ks.Slice(j * kv, kv), pos0 + j);
            Kernels.AttendOne(q, keys, values, pos0 + j + 1, c.Heads, c.KvHeads, c.HeadDim, s.Scores, s.AttnOut.Slice(j * aw, aw));
        }
        w.Wo.ApplyRows(s.AttnOut, s.Tmp, n);
        for (int j = 0; j < n; j++) Lanes.Add(s.Tmp.Slice(j * d, d), x.Slice(j * d, d));

        for (int j = 0; j < n; j++) Kernels.RmsNorm(x.Slice(j * d, d), w.FfnNorm.Span, c.RmsEps, s.Normed.Slice(j * d, d));
        w.W1.ApplyRows(s.Normed, s.Gate, n);
        w.W3.ApplyRows(s.Normed, s.Up, n);
        for (int j = 0; j < n; j++)
        {
            var gate = s.Gate.Slice(j * ffn, ffn);
            Kernels.SwiGlu(gate, s.Up.Slice(j * ffn, ffn), gate);
        }
        w.W2.ApplyRows(s.Gate, s.Tmp, n);
        for (int j = 0; j < n; j++) Lanes.Add(s.Tmp.Slice(j * d, d), x.Slice(j * d, d));
    }
}
