using Doryn.Tensors;

namespace Doryn.Model;

/// <summary>
/// An immutable [Rows, Cols] weight matrix in F32 or Q8_0. The memory is either managed arrays (synthetic init) or a
/// read-only view of a memory-mapped .dwt file (brick 3); the kernels can't tell the difference.
/// </summary>
public sealed class WeightMatrix
{
    private WeightMatrix(int rows, int cols, WeightDType dtype, ReadOnlyMemory<float> f32, ReadOnlyMemory<sbyte> quants, ReadOnlyMemory<float> scales)
    {
        Rows = rows;
        Cols = cols;
        DType = dtype;
        F32 = f32;
        Quants = quants;
        Scales = scales;
    }

    public int Rows { get; }
    public int Cols { get; }
    public WeightDType DType { get; }
    public ReadOnlyMemory<float> F32 { get; }
    public ReadOnlyMemory<sbyte> Quants { get; }
    public ReadOnlyMemory<float> Scales { get; }

    /// <summary>Bytes of this matrix's payload as stored.</summary>
    public long PayloadBytes => DType == WeightDType.F32 ? 4L * Rows * Cols : Q8_0.PayloadBytes(Rows, Cols);

    public static WeightMatrix FromF32(ReadOnlyMemory<float> values, int rows, int cols)
    {
        if (values.Length != rows * cols) throw new ArgumentException($"{values.Length} floats for [{rows}, {cols}]");
        return new WeightMatrix(rows, cols, WeightDType.F32, values, default, default);
    }

    public static WeightMatrix FromQ8(ReadOnlyMemory<sbyte> quants, ReadOnlyMemory<float> scales, int rows, int cols)
    {
        if (cols % Q8_0.BlockSize != 0 || quants.Length != rows * cols || scales.Length != rows * cols / Q8_0.BlockSize)
            throw new ArgumentException($"Q8_0 buffers don't match [{rows}, {cols}]");
        return new WeightMatrix(rows, cols, WeightDType.Q8_0, default, quants, scales);
    }

    /// <summary>Stores <paramref name="values"/> as <paramref name="dtype"/>, quantizing if asked.</summary>
    public static WeightMatrix Create(float[] values, int rows, int cols, WeightDType dtype)
    {
        if (dtype == WeightDType.F32) return FromF32(values, rows, cols);
        var q = new sbyte[rows * cols];
        var s = new float[rows * cols / Q8_0.BlockSize];
        Q8_0.Quantize(values, rows, cols, q, s);
        return FromQ8(q, s, rows, cols);
    }

    /// <summary>y = W·x for one vector (x: Cols floats, y: Rows floats).</summary>
    public void Apply(ReadOnlySpan<float> x, Span<float> y)
    {
        if (DType == WeightDType.F32)
            Kernels.MatMul(ReadOnlyTensorSpan.Vector(x), new ReadOnlyTensorSpan(F32.Span, Rows, Cols), TensorSpan.Vector(y));
        else
            Kernels.MatMulQ8(ReadOnlyTensorSpan.Vector(x), Quants.Span, Scales.Span, Rows, Cols, TensorSpan.Vector(y));
    }

    /// <summary>
    /// B-16: y = W·x for <paramref name="n"/> vectors at once (x: [n, Cols] then anything, y: [n, Rows] then anything),
    /// each output exactly as <see cref="Apply"/> computes it, with the matrix read once for all n.
    /// </summary>
    public void ApplyRows(ReadOnlySpan<float> x, Span<float> y, int n)
    {
        var xs = new ReadOnlyTensorSpan(x[..(n * Cols)], n, Cols);
        var ys = new TensorSpan(y[..(n * Rows)], n, Rows);
        if (DType == WeightDType.F32)
            Kernels.MatMulBatched(xs, new ReadOnlyTensorSpan(F32.Span, Rows, Cols), ys);
        else
            Kernels.MatMulQ8Batched(xs, Quants.Span, Scales.Span, Rows, Cols, ys);
    }

    /// <summary>The weights as floats (dequantized for Q8_0). For references and tests.</summary>
    public float[] ToFloats()
    {
        if (DType == WeightDType.F32) return F32.ToArray();
        var w = new float[Rows * Cols];
        Q8_0.Dequantize(Quants.Span, Scales.Span, Rows, Cols, w);
        return w;
    }
}
