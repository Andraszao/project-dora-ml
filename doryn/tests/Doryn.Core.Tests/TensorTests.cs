using System.Buffers;
using Doryn.Tensors;
using Xunit;

namespace Doryn.Tests;

[Trait(Bricks.Trait, Bricks.Tensor)]
public class DetMathTests
{
    [Fact]
    public void ExpMatchesLibmWithinTwoUlpOverTheWholeRange()
    {
        for (float x = -87f; x <= 88f; x += 0.01234f)
        {
            double want = Math.Exp(x);
            float got = DetMath.Exp(x);
            double rel = Math.Abs(got - want) / want;
            Assert.True(rel <= 2.4e-7, $"Exp({x}) = {got}, want {want} (rel {rel:e2})");
        }
    }

    [Fact]
    public void ExpEdgeCases()
    {
        Assert.Equal(1f, DetMath.Exp(0f));
        Assert.Equal(0f, DetMath.Exp(-200f));
        Assert.Equal(float.PositiveInfinity, DetMath.Exp(200f));
        Assert.True(float.IsNaN(DetMath.Exp(float.NaN)));
        float sub = DetMath.Exp(-95f);                            // subnormal result
        Assert.True(sub > 0f && sub < 1.2e-38f);
        Assert.InRange(sub / Math.Exp(-95.0), 0.999, 1.001);
        Assert.Equal(0f, DetMath.Sigmoid(-200f));
        Assert.Equal(1f, DetMath.Sigmoid(200f));
        Assert.Equal(0f, DetMath.SiLU(-200f), 0f);
    }

    [Fact]
    public void DoubleFunctionsMatchLibm()
    {
        for (double x = -700; x <= 700; x += 0.731)
            Assert.True(Math.Abs(DetMath.ExpD(x) / Math.Exp(x) - 1) < 1e-14, $"ExpD({x})");
        for (double x = 1e-300; x < 1e300; x *= 7.77)
            Assert.True(Math.Abs(DetMath.LogD(x) - Math.Log(x)) <= 1e-14 * Math.Max(1, Math.Abs(Math.Log(x))), $"LogD({x})");
        for (double x = -70000; x <= 70000; x += 3.17)
        {
            Assert.True(Math.Abs(DetMath.SinD(x) - Math.Sin(x)) < 1e-14, $"SinD({x})");
            Assert.True(Math.Abs(DetMath.CosD(x) - Math.Cos(x)) < 1e-14, $"CosD({x})");
        }
    }
}

[Trait(Bricks.Trait, Bricks.Tensor)]
public class LaneOrderTests
{
    [Fact]
    public void DotEqualsTheLaneOrderEmulationBitForBit()
    {
        var rng = new SplitMix64(1);
        for (int n = 0; n <= 133; n++)
        {
            var a = new float[n];
            var b = new float[n];
            for (int i = 0; i < n; i++)
            {
                // Mixed magnitudes, so that any change of summation order changes the bits.
                a[i] = rng.NextSigned() * MathF.Pow(10f, rng.NextInt(7) - 3);
                b[i] = rng.NextSigned();
            }
            Assert.Equal(BitConverter.SingleToInt32Bits(Reference.LaneDot(a, b)), BitConverter.SingleToInt32Bits(Lanes.Dot(a, b)));
        }
    }

    [Fact]
    public void L2DistanceIsTheLaneOrderDotOfTheDifferences()
    {
        // δ and τ_r's r_t (SPEC.md §2) rest on this: √ of the lane-order sum of the squared differences, products unfused.
        var rng = new SplitMix64(2);
        for (int n = 0; n <= 133; n++)
        {
            var a = new float[n];
            var b = new float[n];
            var d = new float[n];
            for (int i = 0; i < n; i++)
            {
                a[i] = rng.NextSigned() * MathF.Pow(10f, rng.NextInt(7) - 3);
                b[i] = rng.NextSigned();
                d[i] = a[i] - b[i];
            }
            Assert.Equal(BitConverter.SingleToInt32Bits(MathF.Sqrt(Reference.LaneDot(d, d))),
                         BitConverter.SingleToInt32Bits(Kernels.L2Distance(a, b)));
        }
    }

    [Fact]
    public void HorizontalSumFoldsInTheDocumentedOrder()
    {
        // ((l0+l4)+(l2+l6)) + ((l1+l5)+(l3+l7)) = ((1e8 + -1e8) + (1 + 1)) + ((1 + 1) + (1 + 1)) = 6.
        // Folding in lane order 0..7 instead would absorb the 1s into 1e8 and give a different value.
        var v = System.Runtime.Intrinsics.Vector256.Create(1e8f, 1f, 1f, 1f, -1e8f, 1f, 1f, 1f);
        Assert.Equal(6f, Lanes.HorizontalSum(v));
        Span<float> lanes = [1e8f, 1f, 1f, 1f, -1e8f, 1f, 1f, 1f];
        Assert.Equal(6f, Reference.LaneFold(lanes));
    }

    [Fact]
    public void KernelProbeHashIsPinned()
    {
        // The hash of every primitive's output on fixed inputs. It must be the same on every machine, with hardware
        // intrinsics on or off (bricks.sh reruns this with DOTNET_EnableHWIntrinsic=0; CI runs it on x64 and arm64).
        // Change it only together with a deliberate, documented change to a kernel's arithmetic.
        Assert.Equal(Golden.KernelProbe, KernelProbe.Hash());
        Assert.Equal(Golden.KernelProbe, KernelProbe.Expected); // what `doryn selfcheck` compares against
    }
}

[Trait(Bricks.Trait, Bricks.Tensor)]
public class MatMulTests
{
    [Theory]
    [InlineData(1, 64, 64)]
    [InlineData(3, 67, 29)]
    [InlineData(7, 8, 1)]
    [InlineData(2, 5, 3)]
    public void F32MatchesDoubleReferenceAndLaneOrder(int n, int cols, int rows)
    {
        var rng = new SplitMix64(42);
        var x = Fill(rng, n * cols, 1f);
        var w = Fill(rng, rows * cols, 0.5f);
        var y = new float[n * rows];
        Kernels.MatMul(new ReadOnlyTensorSpan(x, n, cols), new ReadOnlyTensorSpan(w, rows, cols), new TensorSpan(y, n, rows));
        var want = Reference.MatMulD(x, n, w, rows, cols);
        for (int i = 0; i < n; i++)
        for (int r = 0; r < rows; r++)
        {
            double mass = 0;
            for (int c = 0; c < cols; c++) mass += Math.Abs((double)x[i * cols + c] * w[r * cols + c]);
            Assert.True(Math.Abs(y[i * rows + r] - want[i * rows + r]) <= 1e-6 * mass + 1e-12, $"[{i},{r}]");
            float lane = Reference.LaneDot(x.AsSpan(i * cols, cols), w.AsSpan(r * cols, cols));
            Assert.Equal(BitConverter.SingleToInt32Bits(lane), BitConverter.SingleToInt32Bits(y[i * rows + r]));
        }
    }

    [Fact]
    public void ShapeMismatchIsRefused()
    {
        var x = new float[6];
        var w = new float[6];
        var y = new float[4];
        Assert.Throws<ArgumentException>(() =>
            Kernels.MatMul(new ReadOnlyTensorSpan(x, 2, 3), new ReadOnlyTensorSpan(w, 3, 2), new TensorSpan(y, 2, 2)));
    }

    [Fact]
    public void Q8QuantizationErrorIsAtMostHalfAStep()
    {
        var rng = new SplitMix64(7);
        var w = Fill(rng, 9 * 128, 0.8f);
        var q = new sbyte[w.Length];
        var s = new float[w.Length / 32];
        Q8_0.Quantize(w, 9, 128, q, s);
        var back = new float[w.Length];
        Q8_0.Dequantize(q, s, 9, 128, back);
        for (int i = 0; i < w.Length; i++)
        {
            float scale = s[i / 32];
            Assert.True(Math.Abs(back[i] - w[i]) <= 0.5f * scale * 1.0001f, $"element {i}");
            Assert.InRange(q[i], (sbyte)-127, (sbyte)127);
        }
    }

    [Fact]
    public void Q8RoundsHalfAwayFromZeroAndKeepsZeroBlocks()
    {
        // max |w| = 127 → scale exactly 1, so w/scale = w: the halves test the rounding rule directly.
        var w = new float[64];
        w[0] = 127f; w[1] = 2.5f; w[2] = -2.5f; w[3] = 3.5f; w[4] = 0.5f; w[5] = -0.5f;
        var q = new sbyte[64];
        var s = new float[2];
        Q8_0.Quantize(w, 1, 64, q, s);
        Assert.Equal(1f, s[0]);
        Assert.Equal(new sbyte[] { 127, 3, -3, 4, 1, -1 }, q[..6]);
        Assert.Equal(0f, s[1]);                                   // the second block is all zero
        Assert.All(q[32..], v => Assert.Equal(0, v));
        Assert.Throws<ArgumentException>(() => Q8_0.Quantize(new float[48], 1, 48, new sbyte[48], new float[1]));
    }

    [Theory]
    [InlineData(1, 32, 5)]
    [InlineData(4, 96, 7)]
    [InlineData(2, 256, 64)]
    public void Q8MatchesDequantizedReferenceAndLaneOrder(int n, int cols, int rows)
    {
        var rng = new SplitMix64(99);
        var x = Fill(rng, n * cols, 1f);
        var w = Fill(rng, rows * cols, 0.3f);
        var q = new sbyte[rows * cols];
        var s = new float[rows * cols / 32];
        Q8_0.Quantize(w, rows, cols, q, s);
        var deq = new float[w.Length];
        Q8_0.Dequantize(q, s, rows, cols, deq);
        var y = new float[n * rows];
        Kernels.MatMulQ8(new ReadOnlyTensorSpan(x, n, cols), q, s, rows, cols, new TensorSpan(y, n, rows));
        var want = Reference.MatMulD(x, n, deq, rows, cols);
        for (int i = 0; i < n; i++)
        for (int r = 0; r < rows; r++)
        {
            double mass = 0;
            for (int c = 0; c < cols; c++) mass += Math.Abs((double)x[i * cols + c] * deq[r * cols + c]);
            Assert.True(Math.Abs(y[i * rows + r] - want[i * rows + r]) <= 1e-6 * mass + 1e-12, $"[{i},{r}]");
            float lane = Reference.LaneDotQ8(x.AsSpan(i * cols, cols), q.AsSpan(r * cols, cols), s.AsSpan(r * cols / 32, cols / 32));
            Assert.Equal(BitConverter.SingleToInt32Bits(lane), BitConverter.SingleToInt32Bits(y[i * rows + r]));
        }
    }

    internal static float[] Fill(SplitMix64 rng, int n, float scale)
    {
        var a = new float[n];
        rng.Fill(a, scale);
        return a;
    }
}

[Trait(Bricks.Trait, Bricks.Tensor)]
public class ElementwiseTests
{
    [Fact]
    public void RmsNormMatchesReferenceInAndOutOfPlace()
    {
        var rng = new SplitMix64(3);
        foreach (int n in new[] { 1, 8, 13, 64, 257 })
        {
            var x = MatMulTests.Fill(rng, n, 4f);
            var g = MatMulTests.Fill(rng, n, 1.5f);
            var y = new float[n];
            Kernels.RmsNorm(x, g, 1e-5f, y);
            var want = Reference.RmsNormD(x, g, 1e-5);
            for (int i = 0; i < n; i++) Assert.True(Math.Abs(y[i] - want[i]) <= 1e-6 * (Math.Abs(want[i]) + 1e-3), $"n={n} i={i}");
            var inPlace = (float[])x.Clone();
            Kernels.RmsNorm(inPlace, g, 1e-5f, inPlace);
            Assert.Equal(y, inPlace);
        }
    }

    [Fact]
    public void RmsNormEpsilonGuardsTheZeroVector()
    {
        var x = new float[16];
        var g = Enumerable.Repeat(1f, 16).ToArray();
        var y = new float[16];
        Kernels.RmsNorm(x, g, 1e-5f, y);
        Assert.All(y, v => Assert.Equal(0f, v));
        // eps sits inside the root: a tiny vector is scaled by 1/√(ms + eps), not blown up to unit RMS.
        x[0] = 1e-4f;
        Kernels.RmsNorm(x, g, 1e-2f, y);
        Assert.Equal(1e-4 / Math.Sqrt(1e-8 / 16 + 1e-2), y[0], 1e-7);
    }

    [Fact]
    public void SwiGluAndSoftmaxMatchReferences()
    {
        var rng = new SplitMix64(4);
        var gate = MatMulTests.Fill(rng, 100, 8f);
        var up = MatMulTests.Fill(rng, 100, 2f);
        var o = new float[100];
        Kernels.SwiGlu(gate, up, o);
        for (int i = 0; i < 100; i++)
            Assert.True(Math.Abs(o[i] - Reference.SiLUD(gate[i]) * up[i]) <= 2e-6 * (Math.Abs(o[i]) + 1e-6), $"i={i}");

        var logits = MatMulTests.Fill(rng, 40, 30f);
        var want = Reference.SoftmaxD(logits.Select(v => (double)v).ToArray());
        Kernels.Softmax(logits);
        double sum = 0;
        for (int i = 0; i < 40; i++)
        {
            Assert.True(Math.Abs(logits[i] - want[i]) <= 1e-6 * want[i] + 1e-12, $"i={i}");
            sum += logits[i];
        }
        Assert.Equal(1.0, sum, 1e-6);

        float[] extreme = [1e30f, -1e30f, 0f];
        Kernels.Softmax(extreme);
        Assert.Equal([1f, 0f, 0f], extreme);
    }

    [Fact]
    public void RopeMatchesDefinitionAndPreservesPairNorms()
    {
        var table = new RopeTable(2048, 32, 10000f);
        var rng = new SplitMix64(5);
        foreach (int pos in new[] { 0, 1, 7, 100, 2047 })
        {
            var x = MatMulTests.Fill(rng, 96, 1f);
            var want = Reference.RopeD(x.Select(v => (double)v).ToArray(), 32, pos, 10000.0);
            var y = (float[])x.Clone();
            table.Apply(y, pos);
            for (int i = 0; i < 96; i++) Assert.True(Math.Abs(y[i] - want[i]) <= 2e-6, $"pos={pos} i={i}: {y[i]} vs {want[i]}");
            for (int i = 0; i < 96; i += 2)
                Assert.Equal(Math.Sqrt(x[i] * x[i] + x[i + 1] * x[i + 1]), Math.Sqrt(y[i] * y[i] + y[i + 1] * y[i + 1]), 1e-5);
            if (pos == 0) Assert.Equal(x, y);
        }
    }

    [Fact]
    public void RopeRotatesRelativePositions()
    {
        // q·k after RoPE depends only on the distance between their positions.
        var table = new RopeTable(512, 16, 10000f);
        var rng = new SplitMix64(6);
        var q = MatMulTests.Fill(rng, 16, 1f);
        var k = MatMulTests.Fill(rng, 16, 1f);
        float Score(int pq, int pk)
        {
            var a = (float[])q.Clone();
            var b = (float[])k.Clone();
            table.Apply(a, pq);
            table.Apply(b, pk);
            return Lanes.Dot(a, b);
        }
        Assert.Equal(Score(10, 3), Score(110, 103), 4);
        Assert.Equal(Score(50, 50), Score(0, 0), 4);
    }
}

[Trait(Bricks.Trait, Bricks.Tensor)]
public class AttentionTests
{
    [Theory]
    [InlineData(1, 2, 2, 8)]
    [InlineData(9, 4, 2, 8)]
    [InlineData(17, 4, 1, 16)]
    public void CausalAttentionMatchesReference(int n, int heads, int kvHeads, int hd)
    {
        var rng = new SplitMix64(11);
        var q = MatMulTests.Fill(rng, n * heads * hd, 1.5f);
        var k = MatMulTests.Fill(rng, n * kvHeads * hd, 1.5f);
        var v = MatMulTests.Fill(rng, n * kvHeads * hd, 1f);
        var o = new float[n * heads * hd];
        Kernels.CausalAttention(new ReadOnlyTensorSpan(q, n, heads * hd), new ReadOnlyTensorSpan(k, n, kvHeads * hd),
                                new ReadOnlyTensorSpan(v, n, kvHeads * hd), heads, kvHeads, hd, new float[n], new TensorSpan(o, n, heads * hd));
        static double[] D(float[] a) => a.Select(x => (double)x).ToArray();
        var want = Reference.CausalAttentionD(D(q), D(k), D(v), n, heads, kvHeads, hd);
        for (int i = 0; i < o.Length; i++) Assert.True(Math.Abs(o[i] - want[i]) <= 2e-6, $"i={i}: {o[i]} vs {want[i]}");
    }

    [Fact]
    public void FuturePositionsCannotChangeThePast()
    {
        const int n = 12, heads = 4, kvHeads = 2, hd = 8;
        var rng = new SplitMix64(12);
        var q = MatMulTests.Fill(rng, n * heads * hd, 1f);
        var k = MatMulTests.Fill(rng, n * kvHeads * hd, 1f);
        var v = MatMulTests.Fill(rng, n * kvHeads * hd, 1f);
        float[] Run(float[] kk, float[] vv)
        {
            var o = new float[n * heads * hd];
            Kernels.CausalAttention(new ReadOnlyTensorSpan(q, n, heads * hd), new ReadOnlyTensorSpan(kk, n, kvHeads * hd),
                                    new ReadOnlyTensorSpan(vv, n, kvHeads * hd), heads, kvHeads, hd, new float[n], new TensorSpan(o, n, heads * hd));
            return o;
        }
        var before = Run(k, v);
        int cut = 5;
        var k2 = (float[])k.Clone();
        var v2 = (float[])v.Clone();
        for (int i = (cut + 1) * kvHeads * hd; i < k2.Length; i++) { k2[i] += 3f; v2[i] -= 2f; }
        var after = Run(k2, v2);
        Assert.Equal(before.AsSpan(0, (cut + 1) * heads * hd).ToArray(), after.AsSpan(0, (cut + 1) * heads * hd).ToArray());
        Assert.NotEqual(before.AsSpan((cut + 1) * heads * hd).ToArray(), after.AsSpan((cut + 1) * heads * hd).ToArray());
    }
}

[Trait(Bricks.Trait, Bricks.Tensor)]
public class ArenaTests
{
    private sealed class DirtyPool : ArrayPool<float>
    {
        public override float[] Rent(int minimumLength) => Enumerable.Repeat(123f, minimumLength + 5).ToArray();
        public override void Return(float[] array, bool clearArray = false) { if (clearArray) Array.Clear(array); Returned = array; }
        public float[]? Returned;
    }

    [Fact]
    public void SlicesAreAlignedZeroedAndBounded()
    {
        using var arena = new ScratchArena(100);
        Assert.Equal(112, arena.Capacity);                       // rounded up to 16 floats
        var a = arena.Allocate(3);
        var b = arena.Allocate(20);
        Assert.Equal(0, a.Offset);
        Assert.Equal(16, b.Offset);
        Assert.Equal(48, arena.Used);
        Assert.All(arena[b].ToArray(), v => Assert.Equal(0f, v));
        Assert.Throws<InvalidOperationException>(() => arena.Allocate(65));
        var last = arena.Allocate(64);                           // exactly fills the capacity
        Assert.Equal(112, last.Offset + last.Length);
    }

    [Fact]
    public void ResetZeroesEverythingHandedOut()
    {
        using var arena = new ScratchArena(256);
        var a = arena.Allocate(50);
        var b = arena.Allocate(70);
        arena[a].Fill(7f);
        arena[b].Fill(-1f);
        Assert.False(arena.IsClean());
        arena.Reset();
        Assert.True(arena.IsClean());
        Assert.Equal(0, arena.Used);
        Assert.Equal(64 + 80, arena.HighWater);
        var c = arena.Allocate(120);
        Assert.All(arena[c].ToArray(), v => Assert.Equal(0f, v));
    }

    [Fact]
    public void ADirtyPooledArrayIsClearedBeforeUseAndAfterReturn()
    {
        var pool = new DirtyPool();
        var arena = new ScratchArena(40, pool: pool);
        var s = arena.Allocate(40);
        Assert.All(arena[s].ToArray(), v => Assert.Equal(0f, v));
        arena[s].Fill(9f);
        arena.Dispose();
        Assert.True(arena.IsDisposed);
        Assert.All(pool.Returned!, v => Assert.Equal(0f, v));
        Assert.Throws<ObjectDisposedException>(() => arena.Allocate(1));
    }

    [Fact]
    public void PoisonModeFillsFreshSlicesWithNaN()
    {
        using var arena = new ScratchArena(64, poison: true);
        var s = arena.Allocate(10);
        Assert.All(arena[s].ToArray(), v => Assert.True(float.IsNaN(v)));
        // A kernel that reads before writing propagates the poison.
        var y = arena.Allocate(10);
        var g = arena.Allocate(10);
        arena[g].Fill(1f);
        Kernels.RmsNorm(arena[s], arena[g], 1e-5f, arena[y]);
        Assert.True(float.IsNaN(arena[y][0]));
    }

    [Fact]
    public void KernelsOnArenaSlicesAllocateNothing()
    {
        using var arena = new ScratchArena(8192);
        var rope = new RopeTable(64, 16, 10000f);
        var weights = new float[64 * 64];
        new SplitMix64(1).Fill(weights, 0.1f);
        var q8 = new sbyte[64 * 64];
        var scales = new float[64 * 2];
        Q8_0.Quantize(weights, 64, 64, q8, scales);
        var gain = Enumerable.Repeat(1f, 64).ToArray();

        void Step()
        {
            arena.Reset();
            var x = arena.Allocate(64);
            var y = arena.Allocate(64);
            var z = arena.Allocate(64);
            var scores = arena.Allocate(8);
            var kv = arena.Allocate(8 * 32);
            arena[x].Fill(0.5f);
            arena[kv].Fill(0.25f);
            Kernels.RmsNorm(arena[x], gain, 1e-5f, arena[y]);
            Kernels.MatMul(ReadOnlyTensorSpan.Vector(arena[y]), new ReadOnlyTensorSpan(weights, 64, 64), TensorSpan.Vector(arena[z]));
            Kernels.MatMulQ8(ReadOnlyTensorSpan.Vector(arena[z]), q8, scales, 64, 64, TensorSpan.Vector(arena[y]));
            rope.Apply(arena[y], 5);
            Kernels.SwiGlu(arena[y], arena[z], arena[x]);
            Kernels.AttendOne(arena[x][..32], arena[kv], arena[kv], 8, 2, 1, 16, arena[scores], arena[y][..32]);
            Kernels.Softmax(arena[z]);
        }

        Step();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 50; i++) Step();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
