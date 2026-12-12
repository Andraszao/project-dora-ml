using Doryn.Tensors;
using Xunit;

namespace Doryn.Tests;

/// <summary>
/// B-16's batched kernels: the loops of <see cref="Kernels.MatMul"/> and <see cref="Kernels.MatMulQ8"/> swapped so each
/// weight row is read once for every input row. Each output is the same dot product of the same two rows, so the result
/// must equal the one-row kernels' bit for bit, whatever the number of rows.
/// </summary>
[Trait(Bricks.Trait, Bricks.Tensor)]
public class BatchedKernelTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(8)]
    public void BatchedMatMulsEqualTheirOneRowKernelsBitForBit(int n)
    {
        const int rows = 40, cols = 64;
        float[] w = Fill(11, rows * cols), x = Fill(12, n * cols);
        var want = new float[n * rows];
        var got = new float[n * rows];

        Kernels.MatMul(new ReadOnlyTensorSpan(x, n, cols), new ReadOnlyTensorSpan(w, rows, cols), new TensorSpan(want, n, rows));
        Kernels.MatMulBatched(new ReadOnlyTensorSpan(x, n, cols), new ReadOnlyTensorSpan(w, rows, cols), new TensorSpan(got, n, rows));
        Assert.Equal(Bits(want), Bits(got));

        var q = new sbyte[rows * cols];
        var s = new float[rows * cols / Q8_0.BlockSize];
        Q8_0.Quantize(w, rows, cols, q, s);
        Array.Clear(got);
        Kernels.MatMulQ8(new ReadOnlyTensorSpan(x, n, cols), q, s, rows, cols, new TensorSpan(want, n, rows));
        Kernels.MatMulQ8Batched(new ReadOnlyTensorSpan(x, n, cols), q, s, rows, cols, new TensorSpan(got, n, rows));
        Assert.Equal(Bits(want), Bits(got));
    }

    [Fact]
    public void BatchedMatMulsRefuseShapesThatDontMatch()
    {
        var x = new float[3 * 64];
        var w = new float[40 * 64];
        Assert.Throws<ArgumentException>(() => Kernels.MatMulBatched(new ReadOnlyTensorSpan(x, 3, 64), new ReadOnlyTensorSpan(w, 40, 64),
                                                                     new TensorSpan(new float[2 * 40], 2, 40)));
        Assert.Throws<ArgumentException>(() => Kernels.MatMulQ8Batched(new ReadOnlyTensorSpan(x, 3, 64), new sbyte[40 * 64], new float[40 * 2],
                                                                       40, 64, new TensorSpan(new float[3 * 39], 3, 39)));
    }

    internal static float[] Fill(ulong seed, int count)
    {
        var rng = new SplitMix64(seed);
        var values = new float[count];
        for (int i = 0; i < count; i++) values[i] = rng.NextSigned();
        return values;
    }

    internal static uint[] Bits(ReadOnlySpan<float> values)
    {
        var bits = new uint[values.Length];
        for (int i = 0; i < values.Length; i++) bits[i] = BitConverter.SingleToUInt32Bits(values[i]);
        return bits;
    }
}
