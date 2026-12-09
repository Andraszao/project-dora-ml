namespace Doryn.Tensors;

/// <summary>
/// Rotary position tables: cos and sin of pos · θ^(−2i/d) for every position and pair, built once per model with
/// <see cref="DetMath"/> (so identical everywhere) and shared read-only by every request.
/// </summary>
public sealed class RopeTable
{
    private readonly float[] _cos;
    private readonly float[] _sin;

    public RopeTable(int maxPositions, int headDim, float theta)
    {
        if (headDim <= 0 || headDim % 2 != 0) throw new ArgumentException("RoPE needs an even head dimension");
        if (theta <= 1f) throw new ArgumentException("RoPE theta must exceed 1");
        MaxPositions = maxPositions;
        HeadDim = headDim;
        int pairs = headDim / 2;
        _cos = new float[maxPositions * pairs];
        _sin = new float[maxPositions * pairs];
        double logTheta = DetMath.LogD(theta);
        for (int i = 0; i < pairs; i++)
        {
            double invFreq = DetMath.ExpD(-(2.0 * i / headDim) * logTheta);
            for (int p = 0; p < maxPositions; p++)
            {
                double angle = p * invFreq;
                _cos[p * pairs + i] = (float)DetMath.CosD(angle);
                _sin[p * pairs + i] = (float)DetMath.SinD(angle);
            }
        }
    }

    public int MaxPositions { get; }
    public int HeadDim { get; }

    public ReadOnlySpan<float> Cos(int position) => _cos.AsSpan(position * (HeadDim / 2), HeadDim / 2);
    public ReadOnlySpan<float> Sin(int position) => _sin.AsSpan(position * (HeadDim / 2), HeadDim / 2);

    /// <summary>Rotates each interleaved pair (x[2i], x[2i+1]) of every head in <paramref name="heads"/> by its angle at <paramref name="position"/>.</summary>
    public void Apply(Span<float> heads, int position)
    {
        if ((uint)position >= (uint)MaxPositions) throw new ArgumentOutOfRangeException(nameof(position));
        if (heads.Length % HeadDim != 0) throw new ArgumentException("RoPE input is not whole heads");
        var cos = Cos(position);
        var sin = Sin(position);
        for (int h = 0; h < heads.Length; h += HeadDim)
        for (int i = 0; i < HeadDim / 2; i++)
        {
            float x0 = heads[h + 2 * i], x1 = heads[h + 2 * i + 1];
            float c = cos[i], s = sin[i];
            heads[h + 2 * i] = x0 * c - x1 * s;
            heads[h + 2 * i + 1] = x0 * s + x1 * c;
        }
    }
}

public static partial class Kernels
{
    /// <summary>
    /// One query position attends causally over cache rows 0..length−1 (grouped-query: head h reads kv head
    /// h / (heads / kvHeads)). keys and values are [≥ length, kvHeads·headDim]. scores needs ≥ length floats.
    /// </summary>
    public static void AttendOne(ReadOnlySpan<float> query, ReadOnlySpan<float> keys, ReadOnlySpan<float> values, int length,
                                 int heads, int kvHeads, int headDim, Span<float> scores, Span<float> output)
    {
        int kvWidth = kvHeads * headDim;
        if (heads % kvHeads != 0 || query.Length != heads * headDim || output.Length != heads * headDim
            || keys.Length < length * kvWidth || values.Length < length * kvWidth || scores.Length < length || length < 1)
            throw new ArgumentException("AttendOne shapes");
        int group = heads / kvHeads;
        float scale = 1f / MathF.Sqrt(headDim);
        var s = scores[..length];
        for (int h = 0; h < heads; h++)
        {
            var q = query.Slice(h * headDim, headDim);
            int kvOffset = h / group * headDim;
            for (int j = 0; j < length; j++)
                s[j] = Lanes.Dot(q, keys.Slice(j * kvWidth + kvOffset, headDim)) * scale;
            Softmax(s);
            var o = output.Slice(h * headDim, headDim);
            o.Clear();
            for (int j = 0; j < length; j++)
                Lanes.Axpy(s[j], values.Slice(j * kvWidth + kvOffset, headDim), o);
        }
    }

    /// <summary>Causal self-attention over a whole sequence: query i sees positions 0..i. q: [n, heads·hd], k/v: [n, kv·hd].</summary>
    public static void CausalAttention(ReadOnlyTensorSpan q, ReadOnlyTensorSpan k, ReadOnlyTensorSpan v,
                                       int heads, int kvHeads, int headDim, Span<float> scores, TensorSpan output)
    {
        if (k.Rows != q.Rows || v.Rows != q.Rows || output.Rows != q.Rows) throw new ArgumentException("CausalAttention shapes");
        for (int i = 0; i < q.Rows; i++)
            AttendOne(q.Row(i), k.Data, v.Data, i + 1, heads, kvHeads, headDim, scores, output.Row(i));
    }
}
