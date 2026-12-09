namespace Doryn.Tensors;

/// <summary>
/// Scalar references the gates compare the kernels against. Two kinds:
/// <list type="bullet">
/// <item>Double-precision math (…D methods), written for clarity, not speed: the kernels must agree within tolerance.</item>
/// <item>Lane-order emulations (Lane… methods): plain scalar float code that performs exactly the operations of the
/// 8-lane kernels in the same order. The kernels must agree with these bit for bit, which proves their result doesn't
/// depend on how (or whether) the host vectorizes.</item>
/// </list>
/// </summary>
public static class Reference
{
    // ---- lane-order emulations (bit-exact) ------------------------------------------------------------------------

    public static float LaneFold(ReadOnlySpan<float> acc8) =>
        ((acc8[0] + acc8[4]) + (acc8[2] + acc8[6])) + ((acc8[1] + acc8[5]) + (acc8[3] + acc8[7]));

    public static float LaneDot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        Span<float> acc = stackalloc float[8];
        int i = 0;
        for (; i <= a.Length - 8; i += 8)
            for (int l = 0; l < 8; l++)
            {
                float p = a[i + l] * b[i + l];
                acc[l] = acc[l] + p;
            }
        float tail = 0f;
        for (; i < a.Length; i++) tail += a[i] * b[i];
        return LaneFold(acc) + tail;
    }

    public static float LaneDotQ8(ReadOnlySpan<float> x, ReadOnlySpan<sbyte> q, ReadOnlySpan<float> scales)
    {
        Span<float> acc = stackalloc float[8];
        for (int b = 0; b < scales.Length; b++)
        {
            int at = b * 32;
            for (int l = 0; l < 8; l++)
            {
                float p0 = q[at + l] * x[at + l];
                float p1 = q[at + 8 + l] * x[at + 8 + l];
                float p2 = q[at + 16 + l] * x[at + 16 + l];
                float p3 = q[at + 24 + l] * x[at + 24 + l];
                float block = (p0 + p1) + (p2 + p3);
                acc[l] = acc[l] + block * scales[b];
            }
        }
        return LaneFold(acc);
    }

    // ---- double-precision math (tolerance) -------------------------------------------------------------------------

    public static double[] MatMulD(ReadOnlySpan<float> x, int n, ReadOnlySpan<float> w, int rows, int cols)
    {
        var y = new double[n * rows];
        for (int i = 0; i < n; i++)
        for (int r = 0; r < rows; r++)
        {
            double s = 0;
            for (int c = 0; c < cols; c++) s += (double)x[i * cols + c] * w[r * cols + c];
            y[i * rows + r] = s;
        }
        return y;
    }

    public static double[] RmsNormD(ReadOnlySpan<float> x, ReadOnlySpan<float> gain, double eps)
    {
        double ms = 0;
        foreach (float v in x) ms += (double)v * v;
        ms /= x.Length;
        double inv = 1.0 / Math.Sqrt(ms + eps);
        var y = new double[x.Length];
        for (int i = 0; i < x.Length; i++) y[i] = x[i] * inv * gain[i];
        return y;
    }

    public static double SiLUD(double x) => x / (1.0 + Math.Exp(-x));

    public static double[] SoftmaxD(ReadOnlySpan<double> x)
    {
        double max = double.NegativeInfinity;
        foreach (double v in x) max = Math.Max(max, v);
        var e = new double[x.Length];
        double sum = 0;
        for (int i = 0; i < x.Length; i++) { e[i] = Math.Exp(x[i] - max); sum += e[i]; }
        for (int i = 0; i < x.Length; i++) e[i] /= sum;
        return e;
    }

    /// <summary>RoPE with interleaved pairs, from the definition (Math.Pow, Math.Cos, Math.Sin).</summary>
    public static double[] RopeD(ReadOnlySpan<double> heads, int headDim, int position, double theta)
    {
        var y = heads.ToArray();
        for (int h = 0; h < heads.Length; h += headDim)
        for (int i = 0; i < headDim / 2; i++)
        {
            double angle = position * Math.Pow(theta, -2.0 * i / headDim);
            double x0 = heads[h + 2 * i], x1 = heads[h + 2 * i + 1];
            y[h + 2 * i] = x0 * Math.Cos(angle) - x1 * Math.Sin(angle);
            y[h + 2 * i + 1] = x0 * Math.Sin(angle) + x1 * Math.Cos(angle);
        }
        return y;
    }

    /// <summary>Causal grouped-query attention for all n positions, in double.</summary>
    public static double[] CausalAttentionD(ReadOnlySpan<double> q, ReadOnlySpan<double> k, ReadOnlySpan<double> v, int n,
                                            int heads, int kvHeads, int headDim)
    {
        int width = heads * headDim, kvWidth = kvHeads * headDim, group = heads / kvHeads;
        var o = new double[n * width];
        var s = new double[n];
        for (int i = 0; i < n; i++)
        for (int h = 0; h < heads; h++)
        {
            int kvo = h / group * headDim;
            for (int j = 0; j <= i; j++)
            {
                double dot = 0;
                for (int d = 0; d < headDim; d++) dot += q[i * width + h * headDim + d] * k[j * kvWidth + kvo + d];
                s[j] = dot / Math.Sqrt(headDim);
            }
            var p = SoftmaxD(s.AsSpan(0, i + 1));
            for (int d = 0; d < headDim; d++)
            {
                double acc = 0;
                for (int j = 0; j <= i; j++) acc += p[j] * v[j * kvWidth + kvo + d];
                o[i * width + h * headDim + d] = acc;
            }
        }
        return o;
    }
}
