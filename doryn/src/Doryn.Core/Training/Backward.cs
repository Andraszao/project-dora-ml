using Doryn.Tensors;

namespace Doryn.Training;

/// <summary>
/// Reverse-mode gradients of the model's operations (PATHWAY §2, T3), in F32 with the determinism contract's rules:
/// fixed 8-lane reductions (<see cref="Lanes"/>), element-wise updates, unfused products and sums, <see cref="DetMath"/>,
/// and every accumulation in a fixed order. Each method adds into its gradient outputs (+=), so a parameter used in
/// several places sums its gradients in the order the caller visits them.
/// </summary>
public static class Backward
{
    /// <summary>
    /// y[i] = W·x[i] for rows i &lt; m (W: [rows, cols]). Given dy [m, rows]: dW += Σᵢ dy[i]⊗x[i] (rows of W in order, i
    /// ascending) and dx[i] += Wᵀ·dy[i] (r ascending).
    /// </summary>
    public static void MatMul(ReadOnlySpan<float> x, ReadOnlySpan<float> w, ReadOnlySpan<float> dy, Span<float> dx, Span<float> dw,
                              int m, int rows, int cols)
    {
        if (x.Length < m * cols || w.Length != rows * cols || dy.Length < m * rows || dx.Length < m * cols || dw.Length != rows * cols)
            throw new ArgumentException("MatMul backward shapes");
        for (int r = 0; r < rows; r++)
        {
            var dwr = dw.Slice(r * cols, cols);
            for (int i = 0; i < m; i++) Lanes.Axpy(dy[i * rows + r], x.Slice(i * cols, cols), dwr);
        }
        for (int i = 0; i < m; i++)
        {
            var dxi = dx.Slice(i * cols, cols);
            var dyi = dy.Slice(i * rows, rows);
            for (int r = 0; r < rows; r++) Lanes.Axpy(dyi[r], w.Slice(r * cols, cols), dxi);
        }
    }

    /// <summary>
    /// y = x·inv·g with inv = 1/√(mean(x²) + ε), recomputed exactly as <see cref="Kernels.RmsNorm"/> does. dg += dy⊙x·inv;
    /// dx += inv·(g⊙dy) − x·inv³·Σ(g⊙dy⊙x)/n.
    /// </summary>
    public static void RmsNorm(ReadOnlySpan<float> x, ReadOnlySpan<float> gain, float eps, ReadOnlySpan<float> dy, Span<float> dx, Span<float> dgain)
    {
        int n = x.Length;
        if (gain.Length != n || dy.Length != n || dx.Length != n || dgain.Length != n) throw new ArgumentException("RmsNorm backward shapes");
        float meanSquare = Lanes.Dot(x, x) / n;
        float inv = 1f / MathF.Sqrt(meanSquare + eps);
        Span<float> gdy = n <= 1024 ? stackalloc float[n] : new float[n];
        for (int i = 0; i < n; i++)
        {
            gdy[i] = gain[i] * dy[i];
            dgain[i] += dy[i] * (x[i] * inv);
        }
        float dot = Lanes.Dot(gdy, x) / n;
        float k = inv * inv * inv * dot;
        for (int i = 0; i < n; i++) dx[i] += inv * gdy[i] - x[i] * k;
    }

    /// <summary>out = SiLU(g)·u. dg += dout·u·σ(g)(1 + g(1 − σ(g))); du += dout·SiLU(g).</summary>
    public static void SwiGlu(ReadOnlySpan<float> gate, ReadOnlySpan<float> up, ReadOnlySpan<float> dout, Span<float> dgate, Span<float> dup)
    {
        for (int i = 0; i < gate.Length; i++)
        {
            float g = gate[i];
            float s = DetMath.Sigmoid(g);
            dgate[i] += dout[i] * up[i] * (s * (1f + g * (1f - s)));
            dup[i] += dout[i] * DetMath.SiLU(g);
        }
    }

    /// <summary>The transpose of <see cref="RopeTable.Apply"/>: rotates each pair back by its angle, in place.</summary>
    public static void Rope(RopeTable rope, Span<float> heads, int position)
    {
        var cos = rope.Cos(position);
        var sin = rope.Sin(position);
        int hd = rope.HeadDim;
        for (int h = 0; h < heads.Length; h += hd)
        for (int i = 0; i < hd / 2; i++)
        {
            float d0 = heads[h + 2 * i], d1 = heads[h + 2 * i + 1];
            float c = cos[i], s = sin[i];
            heads[h + 2 * i] = d0 * c + d1 * s;
            heads[h + 2 * i + 1] = d1 * c - d0 * s;
        }
    }

    /// <summary>
    /// One query row's causal attention, forward, exactly as <see cref="Kernels.AttendOne"/> computes it, but keeping
    /// each head's probabilities (<paramref name="probs"/>: heads × length) for the backward pass.
    /// </summary>
    public static void AttendForward(ReadOnlySpan<float> query, ReadOnlySpan<float> keys, ReadOnlySpan<float> values, int length,
                                     int heads, int kvHeads, int headDim, Span<float> probs, Span<float> output)
    {
        int kvWidth = kvHeads * headDim, group = heads / kvHeads;
        float scale = 1f / MathF.Sqrt(headDim);
        for (int h = 0; h < heads; h++)
        {
            var q = query.Slice(h * headDim, headDim);
            int kvOffset = h / group * headDim;
            var s = probs.Slice(h * length, length);
            for (int j = 0; j < length; j++) s[j] = Lanes.Dot(q, keys.Slice(j * kvWidth + kvOffset, headDim)) * scale;
            Kernels.Softmax(s);
            var o = output.Slice(h * headDim, headDim);
            o.Clear();
            for (int j = 0; j < length; j++) Lanes.Axpy(s[j], values.Slice(j * kvWidth + kvOffset, headDim), o);
        }
    }

    /// <summary>
    /// The backward pass of <see cref="AttendForward"/> for one query row: dq += ..., and for every cache row j &lt; length,
    /// dK[j] += ..., dV[j] += ... (heads in order, j ascending). dsⱼ = pⱼ(dpⱼ − Σₖ pₖdpₖ) with dpⱼ = do·vⱼ.
    /// </summary>
    public static void Attend(ReadOnlySpan<float> query, ReadOnlySpan<float> keys, ReadOnlySpan<float> values, int length,
                              int heads, int kvHeads, int headDim, ReadOnlySpan<float> probs, ReadOnlySpan<float> dOutput,
                              Span<float> dQuery, Span<float> dKeys, Span<float> dValues, Span<float> work)
    {
        int kvWidth = kvHeads * headDim, group = heads / kvHeads;
        float scale = 1f / MathF.Sqrt(headDim);
        var ds = work[..length];
        for (int h = 0; h < heads; h++)
        {
            var q = query.Slice(h * headDim, headDim);
            var dO = dOutput.Slice(h * headDim, headDim);
            var dq = dQuery.Slice(h * headDim, headDim);
            var p = probs.Slice(h * length, length);
            int kvOffset = h / group * headDim;
            float sum = 0f;
            for (int j = 0; j < length; j++)
            {
                ds[j] = Lanes.Dot(dO, values.Slice(j * kvWidth + kvOffset, headDim));
                sum += p[j] * ds[j];
            }
            for (int j = 0; j < length; j++)
            {
                float g = p[j] * (ds[j] - sum) * scale;
                Lanes.Axpy(g, keys.Slice(j * kvWidth + kvOffset, headDim), dq);
                Lanes.Axpy(g, q, dKeys.Slice(j * kvWidth + kvOffset, headDim));
                Lanes.Axpy(p[j], dO, dValues.Slice(j * kvWidth + kvOffset, headDim));
            }
        }
    }
}
