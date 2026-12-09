using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Doryn.Tensors;

public static partial class Kernels
{
    /// <summary>y = x / √(mean(x²) + ε) ⊙ gain. y may be x.</summary>
    public static void RmsNorm(ReadOnlySpan<float> x, ReadOnlySpan<float> gain, float eps, Span<float> y)
    {
        if (gain.Length != x.Length || y.Length != x.Length) throw new ArgumentException("RmsNorm length mismatch");
        float meanSquare = Lanes.Dot(x, x) / x.Length;
        float inv = 1f / MathF.Sqrt(meanSquare + eps);
        int n = x.Length, i = 0;
        ref float rx = ref MemoryMarshal.GetReference(x);
        ref float rg = ref MemoryMarshal.GetReference(gain);
        ref float ry = ref MemoryMarshal.GetReference(y);
        var vInv = Vector256.Create(inv);
        for (; i <= n - Lanes.Width; i += Lanes.Width)
            (Vector256.LoadUnsafe(ref rx, (nuint)i) * vInv * Vector256.LoadUnsafe(ref rg, (nuint)i)).StoreUnsafe(ref ry, (nuint)i);
        for (; i < n; i++)
            y[i] = x[i] * inv * gain[i];
    }

    /// <summary>out[i] = SiLU(gate[i]) · up[i]: SwiGLU's element-wise half. out may be gate or up.</summary>
    public static void SwiGlu(ReadOnlySpan<float> gate, ReadOnlySpan<float> up, Span<float> output)
    {
        if (up.Length != gate.Length || output.Length != gate.Length) throw new ArgumentException("SwiGlu length mismatch");
        for (int i = 0; i < gate.Length; i++)
            output[i] = DetMath.SiLU(gate[i]) * up[i];
    }

    /// <summary>In-place softmax: subtract the max, exponentiate, divide by the left-to-right sum.</summary>
    public static void Softmax(Span<float> x)
    {
        if (x.IsEmpty) return;
        float max = x[0];
        for (int i = 1; i < x.Length; i++) if (x[i] > max) max = x[i];
        float sum = 0f;
        for (int i = 0; i < x.Length; i++)
        {
            float e = DetMath.Exp(x[i] - max);
            x[i] = e;
            sum += e;
        }
        for (int i = 0; i < x.Length; i++) x[i] /= sum;
    }

    /// <summary>Index of the largest value; the lowest index wins a tie.</summary>
    public static int ArgMax(ReadOnlySpan<float> x)
    {
        int best = 0;
        for (int i = 1; i < x.Length; i++) if (x[i] > x[best]) best = i;
        return best;
    }

    /// <summary>‖a − b‖₂, accumulated in the fixed 8-lane order.</summary>
    public static float L2Distance(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length) throw new ArgumentException("length mismatch");
        int n = a.Length, i = 0;
        ref float ra = ref MemoryMarshal.GetReference(a);
        ref float rb = ref MemoryMarshal.GetReference(b);
        var acc = Vector256<float>.Zero;
        for (; i <= n - Lanes.Width; i += Lanes.Width)
        {
            var d = Vector256.LoadUnsafe(ref ra, (nuint)i) - Vector256.LoadUnsafe(ref rb, (nuint)i);
            acc += d * d;
        }
        float tail = 0f;
        for (; i < n; i++)
        {
            float d = a[i] - b[i];
            tail += d * d;
        }
        return MathF.Sqrt(Lanes.HorizontalSum(acc) + tail);
    }
}
