using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Doryn.Tensors;

/// <summary>
/// Fixed 8-lane SIMD. Every reduction in DORYN accumulates in eight lanes and folds them in one fixed order, so its
/// result doesn't depend on the host's vector width (SSE, AVX2, AVX-512, NEON) or on whether intrinsics are enabled.
/// </summary>
/// <remarks>
/// <see cref="Vector256{T}"/> is used on purpose instead of <see cref="System.Numerics.Vector{T}"/>, whose width varies by
/// host. On a CPU without 256-bit vectors the runtime emulates the type lane by lane, which gives the same bits.
/// Products and sums are separate operations (never fused), as IEEE rounds each one.
/// </remarks>
public static class Lanes
{
    public const int Width = 8;

    /// <summary>Folds lanes i and i+4, then i and i+2, then 0 and 1: ((l0+l4)+(l2+l6)) + ((l1+l5)+(l3+l7)).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float HorizontalSum(Vector256<float> v)
    {
        Vector128<float> a = v.GetLower() + v.GetUpper();
        float even = a.GetElement(0) + a.GetElement(2);
        float odd = a.GetElement(1) + a.GetElement(3);
        return even + odd;
    }

    /// <summary>Σ a[i]·b[i]: eight lanes over the multiple-of-8 prefix, folded, plus the tail summed left to right.</summary>
    public static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length) throw new ArgumentException("length mismatch");
        int n = a.Length, i = 0;
        ref float ra = ref MemoryMarshal.GetReference(a);
        ref float rb = ref MemoryMarshal.GetReference(b);
        var acc = Vector256<float>.Zero;
        for (; i <= n - Width; i += Width)
            acc += Vector256.LoadUnsafe(ref ra, (nuint)i) * Vector256.LoadUnsafe(ref rb, (nuint)i);
        float tail = 0f;
        for (; i < n; i++)
            tail += Unsafe.Add(ref ra, i) * Unsafe.Add(ref rb, i);
        return HorizontalSum(acc) + tail;
    }

    /// <summary>y[i] += a · x[i]. Element-wise, so lane width can't change the result.</summary>
    public static void Axpy(float a, ReadOnlySpan<float> x, Span<float> y)
    {
        if (x.Length != y.Length) throw new ArgumentException("length mismatch");
        int n = x.Length, i = 0;
        ref float rx = ref MemoryMarshal.GetReference(x);
        ref float ry = ref MemoryMarshal.GetReference(y);
        var va = Vector256.Create(a);
        for (; i <= n - Width; i += Width)
            (Vector256.LoadUnsafe(ref ry, (nuint)i) + va * Vector256.LoadUnsafe(ref rx, (nuint)i)).StoreUnsafe(ref ry, (nuint)i);
        for (; i < n; i++)
            Unsafe.Add(ref ry, i) += a * Unsafe.Add(ref rx, i);
    }

    /// <summary>y[i] += x[i].</summary>
    public static void Add(ReadOnlySpan<float> x, Span<float> y)
    {
        if (x.Length != y.Length) throw new ArgumentException("length mismatch");
        int n = x.Length, i = 0;
        ref float rx = ref MemoryMarshal.GetReference(x);
        ref float ry = ref MemoryMarshal.GetReference(y);
        for (; i <= n - Width; i += Width)
            (Vector256.LoadUnsafe(ref ry, (nuint)i) + Vector256.LoadUnsafe(ref rx, (nuint)i)).StoreUnsafe(ref ry, (nuint)i);
        for (; i < n; i++)
            Unsafe.Add(ref ry, i) += Unsafe.Add(ref rx, i);
    }
}
