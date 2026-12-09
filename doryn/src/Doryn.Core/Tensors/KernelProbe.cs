namespace Doryn.Tensors;

/// <summary>
/// Runs every primitive on fixed seeded inputs and hashes the output bits (FNV-1a 64). The gates pin this hash, so
/// any machine, any instruction set and any future change that alters one bit of one kernel's output is caught.
/// <c>doryn selfcheck</c> prints it for a new machine.
/// </summary>
public static class KernelProbe
{
    /// <summary>
    /// The hash every conforming machine produces (pinned by the tensor gate on x64 and arm64, with and without hardware
    /// intrinsics). <c>doryn selfcheck</c> compares against it.
    /// </summary>
    public const string Expected = "8f54f50c0c556ffb";

    public static string Hash()
    {
        var rng = new SplitMix64(20261209);
        var h = new Fnv64();

        // Dot products of every length 0..40, which exercises the 8-lane body and the scalar tail.
        for (int n = 0; n <= 40; n++)
        {
            var a = Random(rng, n, 2f);
            var b = Random(rng, n, 2f);
            h.Add(Lanes.Dot(a, b));
        }

        // F32 MatMul [13, 67] · [29, 67]ᵀ (ragged on purpose).
        var x = Random(rng, 13 * 67, 1f);
        var w = Random(rng, 29 * 67, 0.5f);
        var y = new float[13 * 29];
        Kernels.MatMul(new ReadOnlyTensorSpan(x, 13, 67), new ReadOnlyTensorSpan(w, 29, 67), new TensorSpan(y, 13, 29));
        h.Add(y);

        // Q8_0 MatMul [5, 96] · [7, 96]ᵀ.
        var xq = Random(rng, 5 * 96, 1f);
        var wq = Random(rng, 7 * 96, 0.3f);
        var quants = new sbyte[7 * 96];
        var scales = new float[7 * 3];
        Q8_0.Quantize(wq, 7, 96, quants, scales);
        var yq = new float[5 * 7];
        Kernels.MatMulQ8(new ReadOnlyTensorSpan(xq, 5, 96), quants, scales, 7, 96, new TensorSpan(yq, 5, 7));
        h.Add(yq);
        h.Add(scales);
        foreach (sbyte b in quants) h.Add(b);

        // RMSNorm, SwiGLU, softmax.
        var v = Random(rng, 77, 3f);
        var g = Random(rng, 77, 1f);
        var nv = new float[77];
        Kernels.RmsNorm(v, g, 1e-5f, nv);
        h.Add(nv);
        var up = Random(rng, 77, 2f);
        var sw = new float[77];
        Kernels.SwiGlu(v, up, sw);
        h.Add(sw);
        var sm = Random(rng, 50, 20f);
        Kernels.Softmax(sm);
        h.Add(sm);

        // RoPE at several positions, θ = 10000, head dim 16, three heads.
        var rope = new RopeTable(1024, 16, 10000f);
        foreach (int pos in new[] { 0, 1, 37, 1023 })
        {
            var r = Random(rng, 48, 1f);
            rope.Apply(r, pos);
            h.Add(r);
        }

        // Causal grouped-query attention: 9 positions, 4 heads over 2 kv heads, head dim 8.
        var q = Random(rng, 9 * 32, 1f);
        var k = Random(rng, 9 * 16, 1f);
        var vv = Random(rng, 9 * 16, 1f);
        var o = new float[9 * 32];
        var scores = new float[9];
        Kernels.CausalAttention(new ReadOnlyTensorSpan(q, 9, 32), new ReadOnlyTensorSpan(k, 9, 16), new ReadOnlyTensorSpan(vv, 9, 16),
                                4, 2, 8, scores, new TensorSpan(o, 9, 32));
        h.Add(o);

        // DetMath over its range.
        for (int i = -1100; i <= 900; i++) h.Add(DetMath.Exp(i * 0.1f + 0.0137f));
        for (int i = 0; i < 200; i++) h.Add(BitConverter.DoubleToInt64Bits(DetMath.SinD(i * 97.3)));

        return h.Hex;
    }

    private static float[] Random(SplitMix64 rng, int n, float scale)
    {
        var a = new float[n];
        rng.Fill(a, scale);
        return a;
    }
}

/// <summary>FNV-1a 64 over raw bits.</summary>
public sealed class Fnv64
{
    private ulong _h = 14695981039346656037UL;

    public void Add(byte b)
    {
        _h ^= b;
        _h *= 1099511628211UL;
    }

    public void Add(sbyte b) => Add(unchecked((byte)b));

    public void Add(long bits)
    {
        for (int i = 0; i < 8; i++) Add((byte)(bits >> (8 * i)));
    }

    public void Add(float f)
    {
        int bits = BitConverter.SingleToInt32Bits(f);
        for (int i = 0; i < 4; i++) Add((byte)(bits >> (8 * i)));
    }

    public void Add(ReadOnlySpan<float> values)
    {
        foreach (float f in values) Add(f);
    }

    public void Add(int value)
    {
        for (int i = 0; i < 4; i++) Add((byte)(value >> (8 * i)));
    }

    public ulong Value => _h;
    public string Hex => _h.ToString("x16");
}
