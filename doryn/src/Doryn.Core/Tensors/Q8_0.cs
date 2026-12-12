namespace Doryn.Tensors;

/// <summary>
/// Q8_0 block quantization: each run of 32 consecutive weights in a row is stored as 32 signed bytes and one f32 scale,
/// <c>w ≈ scale · q</c>. A [rows, cols] matrix keeps all quants first (rows·cols bytes, row-major) and then all scales
/// (rows·cols/32 floats, row-major), so the quants of a row are contiguous for the kernels (SPEC.md §3.3).
/// </summary>
public static class Q8_0
{
    public const int BlockSize = 32;

    /// <summary>Bytes of a quantized [rows, cols] payload: quants, then scales.</summary>
    public static long PayloadBytes(int rows, int cols) => (long)rows * cols + 4L * rows * (cols / BlockSize);

    /// <summary>Quantizes a row-major [rows, cols] matrix. cols must be a multiple of 32.</summary>
    public static void Quantize(ReadOnlySpan<float> weights, int rows, int cols, Span<sbyte> quants, Span<float> scales)
    {
        CheckShape(weights.Length, rows, cols, quants.Length, scales.Length);
        int blocksPerRow = cols / BlockSize;
        for (int r = 0; r < rows; r++)
        for (int b = 0; b < blocksPerRow; b++)
        {
            int start = r * cols + b * BlockSize;
            var block = weights.Slice(start, BlockSize);
            float maxAbs = 0f;
            foreach (float w in block)
            {
                if (!float.IsFinite(w)) throw new ArgumentException($"non-finite weight at row {r}, column {b * BlockSize}");
                maxAbs = Math.Max(maxAbs, Math.Abs(w));
            }
            float scale = maxAbs / 127f;
            scales[r * blocksPerRow + b] = scale;
            for (int i = 0; i < BlockSize; i++)
                quants[start + i] = scale == 0f ? (sbyte)0 : QuantizeOne(block[i], scale);
        }
    }

    /// <summary>round-half-away(w / scale), clamped to ±127.</summary>
    public static sbyte QuantizeOne(float w, float scale)
    {
        float q = MathF.Round(w / scale, MidpointRounding.AwayFromZero);
        return (sbyte)Math.Clamp(q, -127f, 127f);
    }

    /// <summary>Expands a quantized matrix back to floats.</summary>
    public static void Dequantize(ReadOnlySpan<sbyte> quants, ReadOnlySpan<float> scales, int rows, int cols, Span<float> weights)
    {
        CheckShape(weights.Length, rows, cols, quants.Length, scales.Length);
        int blocksPerRow = cols / BlockSize;
        for (int r = 0; r < rows; r++)
        for (int c = 0; c < cols; c++)
            weights[r * cols + c] = scales[r * blocksPerRow + c / BlockSize] * quants[r * cols + c];
    }

    private static void CheckShape(int weights, int rows, int cols, int quants, int scales)
    {
        if (cols % BlockSize != 0) throw new ArgumentException($"Q8_0 needs cols % {BlockSize} == 0 (cols = {cols})");
        long n = (long)rows * cols;
        if (weights != n || quants != n || scales != n / BlockSize)
            throw new ArgumentException($"Q8_0 buffers don't match [{rows}, {cols}]");
    }
}
