using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Doryn.Tensors;

/// <summary>The tensor primitives. Single-threaded by design: a request is the unit of parallelism (SPEC.md §5).</summary>
public static partial class Kernels
{
    /// <summary>y[i, r] = Σ_c x[i, c] · W[r, c]. x: [n, cols], W: [rows, cols] (each output's weights contiguous), y: [n, rows].</summary>
    public static void MatMul(ReadOnlyTensorSpan x, ReadOnlyTensorSpan w, TensorSpan y)
    {
        if (x.Cols != w.Cols || y.Rows != x.Rows || y.Cols != w.Rows)
            throw new ArgumentException($"MatMul shapes: x [{x.Rows},{x.Cols}] · W [{w.Rows},{w.Cols}]ᵀ → y [{y.Rows},{y.Cols}]");
        for (int i = 0; i < x.Rows; i++)
        {
            var xi = x.Row(i);
            var yi = y.Row(i);
            for (int r = 0; r < w.Rows; r++)
                yi[r] = Lanes.Dot(xi, w.Row(r));
        }
    }

    /// <summary>
    /// y[i, r] = Σ_c x[i, c] · (scale[r, c/32] · q[r, c]) with Q8_0 weights (SPEC.md §3.3). Each 32-wide block is widened to
    /// four 8-lane float vectors, summed as (p0 + p1) + (p2 + p3), scaled and added to the row's accumulator.
    /// </summary>
    public static void MatMulQ8(ReadOnlyTensorSpan x, ReadOnlySpan<sbyte> quants, ReadOnlySpan<float> scales, int rows, int cols, TensorSpan y)
    {
        if (x.Cols != cols || y.Rows != x.Rows || y.Cols != rows || cols % Q8_0.BlockSize != 0
            || quants.Length != rows * cols || scales.Length != rows * cols / Q8_0.BlockSize)
            throw new ArgumentException($"MatMulQ8 shapes: x [{x.Rows},{x.Cols}] · Q8 [{rows},{cols}]ᵀ → y [{y.Rows},{y.Cols}]");
        int blocks = cols / Q8_0.BlockSize;
        for (int i = 0; i < x.Rows; i++)
        {
            var xi = x.Row(i);
            var yi = y.Row(i);
            for (int r = 0; r < rows; r++)
                yi[r] = DotQ8(xi, quants.Slice(r * cols, cols), scales.Slice(r * blocks, blocks));
        }
    }

    /// <summary>One Q8_0 row against floats, in the order <see cref="MatMulQ8"/> documents.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float DotQ8(ReadOnlySpan<float> x, ReadOnlySpan<sbyte> q, ReadOnlySpan<float> scales)
    {
        ref float rx = ref MemoryMarshal.GetReference(x);
        ref sbyte rq = ref MemoryMarshal.GetReference(q);
        var acc = Vector256<float>.Zero;
        for (int b = 0; b < scales.Length; b++)
        {
            nuint at = (nuint)(b * Q8_0.BlockSize);
            var (lo16, hi16) = Vector256.Widen(Vector256.LoadUnsafe(ref rq, at));
            var (i0, i1) = Vector256.Widen(lo16);
            var (i2, i3) = Vector256.Widen(hi16);
            var p0 = Vector256.ConvertToSingle(i0) * Vector256.LoadUnsafe(ref rx, at);
            var p1 = Vector256.ConvertToSingle(i1) * Vector256.LoadUnsafe(ref rx, at + 8);
            var p2 = Vector256.ConvertToSingle(i2) * Vector256.LoadUnsafe(ref rx, at + 16);
            var p3 = Vector256.ConvertToSingle(i3) * Vector256.LoadUnsafe(ref rx, at + 24);
            acc += ((p0 + p1) + (p2 + p3)) * Vector256.Create(scales[b]);
        }
        return Lanes.HorizontalSum(acc);
    }
}
