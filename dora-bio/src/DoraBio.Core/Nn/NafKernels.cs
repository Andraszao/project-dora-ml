using System.Numerics;
using System.Runtime.InteropServices;

namespace DoraBio.Core.Nn;

/// <summary>
/// The kernels of a NAFNet-style block (brick 49; Chen et al. 2022), one sample at a time, planar channel-major layout
/// (index = (c · height + y) · width + x), as <see cref="ConvLayer"/>.
/// <list type="bullet">
/// <item><b>Pointwise</b> (1 × 1): out[o] = b[o] + Σ_i W[o,i] · in[i], weights [out][in] then [out] biases.</item>
/// <item><b>Depthwise 3 × 3</b>, zero padding 1: out[c](y,x) = b[c] + Σ_ky,kx W[c,ky,kx] · P[c](y+ky, x+kx), P the input
/// padded by one pixel; weights [c][3][3] then [c] biases.</item>
/// <item><b>Channel LayerNorm</b>: each pixel normalized over its channels (never over space, so it can't break tiling),
/// x̂ = (x − μ) / √(σ² + ε), out = g[c] · x̂ + b[c].</item>
/// <item><b>SimpleGate</b>: 2C channels in, C out, out[c] = in[c] · in[c + C].</item>
/// <item><b>Box mean</b>: each pixel's mean over a (2r+1)² window, counting only pixels inside the plane. Computed in two
/// separable passes in which every pixel's window is summed directly, in ascending order, never as a running sum: a running
/// sum's rounding would depend on where its row or column starts, so a tile and the whole frame would differ in the last
/// bits. A direct sum depends only on the window, which a tile's core shares with the whole frame.</item>
/// </list>
/// Every kernel that has a register-blocked version (<see cref="PointwiseForward"/>, <see cref="DepthwiseForward"/>) adds
/// the same terms in the same order per output value as its reference (<see cref="PointwiseForwardReference"/>,
/// <see cref="DepthwiseForwardReference"/>), with separate multiplies and adds, so the two are bit-identical (rule 4).
/// Backward kernels add into their gradient buffers; callers clear what must start from zero.
/// </summary>
internal static class NafKernels
{
    /// <summary>LayerNorm's ε, NAFNet's value.</summary>
    public const float LayerNormEpsilon = 1e-6f;

    // ---- Pointwise (1 × 1) ----------------------------------------------------------------------------------------

    /// <summary>Reference: one plane-long axpy per weight, in input-channel order after the bias.</summary>
    public static void PointwiseForwardReference(ReadOnlySpan<float> p, int weightOffset, int inChannels, int outChannels,
        ReadOnlySpan<float> input, int plane, Span<float> output)
    {
        int biasOffset = weightOffset + inChannels * outChannels;
        for (int o = 0; o < outChannels; o++)
        {
            var dst = output.Slice(o * plane, plane);
            dst.Fill(p[biasOffset + o]);
            for (int i = 0; i < inChannels; i++)
                Simd.Axpy(p[weightOffset + o * inChannels + i], input.Slice(i * plane, plane), dst);
        }
    }

    /// <summary>
    /// Register-blocked: for each strip of pixels, four output channels accumulate in registers, the input loaded once per
    /// channel; the same bias-then-ascending-input order per output value as the reference, so bit-identical.
    /// </summary>
    public static void PointwiseForward(ReadOnlySpan<float> p, int weightOffset, int inChannels, int outChannels,
        ReadOnlySpan<float> input, int plane, Span<float> output)
    {
        int lanes = Vector<float>.Count, biasOffset = weightOffset + inChannels * outChannels;
        int strips = Vector.IsHardwareAccelerated ? plane / lanes : 0, vectorEnd = strips * lanes;
        int o = 0;
        for (; o + 4 <= outChannels; o += 4)
        {
            float b0 = p[biasOffset + o], b1 = p[biasOffset + o + 1], b2 = p[biasOffset + o + 2], b3 = p[biasOffset + o + 3];
            int w0 = weightOffset + o * inChannels, w1 = w0 + inChannels, w2 = w1 + inChannels, w3 = w2 + inChannels;
            var out0 = MemoryMarshal.Cast<float, Vector<float>>(output.Slice(o * plane, vectorEnd));
            var out1 = MemoryMarshal.Cast<float, Vector<float>>(output.Slice((o + 1) * plane, vectorEnd));
            var out2 = MemoryMarshal.Cast<float, Vector<float>>(output.Slice((o + 2) * plane, vectorEnd));
            var out3 = MemoryMarshal.Cast<float, Vector<float>>(output.Slice((o + 3) * plane, vectorEnd));
            for (int s = 0; s < strips; s++)
            {
                Vector<float> a0 = new(b0), a1 = new(b1), a2 = new(b2), a3 = new(b3);
                for (int i = 0; i < inChannels; i++)
                {
                    var x = MemoryMarshal.Cast<float, Vector<float>>(input.Slice(i * plane, vectorEnd))[s];
                    a0 += new Vector<float>(p[w0 + i]) * x;
                    a1 += new Vector<float>(p[w1 + i]) * x;
                    a2 += new Vector<float>(p[w2 + i]) * x;
                    a3 += new Vector<float>(p[w3 + i]) * x;
                }
                out0[s] = a0; out1[s] = a1; out2[s] = a2; out3[s] = a3;
            }
            for (int k = 0; k < 4; k++)
            {
                int wk = weightOffset + (o + k) * inChannels;
                for (int x = vectorEnd; x < plane; x++)
                {
                    float acc = p[biasOffset + o + k];
                    for (int i = 0; i < inChannels; i++) acc += p[wk + i] * input[i * plane + x];
                    output[(o + k) * plane + x] = acc;
                }
            }
        }
        for (; o < outChannels; o++)
        {
            int wo = weightOffset + o * inChannels;
            var dst = MemoryMarshal.Cast<float, Vector<float>>(output.Slice(o * plane, vectorEnd));
            for (int s = 0; s < strips; s++)
            {
                Vector<float> a = new(p[biasOffset + o]);
                for (int i = 0; i < inChannels; i++)
                    a += new Vector<float>(p[wo + i]) * MemoryMarshal.Cast<float, Vector<float>>(input.Slice(i * plane, vectorEnd))[s];
                dst[s] = a;
            }
            for (int x = vectorEnd; x < plane; x++)
            {
                float acc = p[biasOffset + o];
                for (int i = 0; i < inChannels; i++) acc += p[wo + i] * input[i * plane + x];
                output[o * plane + x] = acc;
            }
        }
    }

    /// <summary>
    /// Backward: ∂b[o] += Σ G[o]; ∂W[o,i] += Σ G[o] · in[i]; and, when <paramref name="gradInput"/> isn't empty,
    /// ∂in[i] += Σ_o W[o,i] · G[o].
    /// </summary>
    public static void PointwiseBackward(ReadOnlySpan<float> p, int weightOffset, int inChannels, int outChannels,
        ReadOnlySpan<float> input, ReadOnlySpan<float> gradOutput, int plane, Span<float> gradients, Span<float> gradInput)
    {
        int biasOffset = weightOffset + inChannels * outChannels;
        for (int o = 0; o < outChannels; o++)
        {
            var g = gradOutput.Slice(o * plane, plane);
            gradients[biasOffset + o] += Simd.Sum(g);
            for (int i = 0; i < inChannels; i++)
                gradients[weightOffset + o * inChannels + i] += Simd.Dot(g, input.Slice(i * plane, plane));
        }
        if (gradInput.IsEmpty) return;
        for (int i = 0; i < inChannels; i++)
        {
            var gi = gradInput.Slice(i * plane, plane);
            for (int o = 0; o < outChannels; o++) Simd.Axpy(p[weightOffset + o * inChannels + i], gradOutput.Slice(o * plane, plane), gi);
        }
    }

    // ---- Depthwise 3 × 3 ------------------------------------------------------------------------------------------

    /// <summary>Copies each of <paramref name="channels"/> planes into the middle of a zeroed (h+2) × (w+2) plane.</summary>
    public static void Pad1(ReadOnlySpan<float> input, int channels, int height, int width, Span<float> padded)
    {
        int pw = width + 2, pp = (height + 2) * pw;
        padded[..(channels * pp)].Clear();
        for (int c = 0; c < channels; c++)
            for (int y = 0; y < height; y++)
                input.Slice((c * height + y) * width, width).CopyTo(padded.Slice(c * pp + (y + 1) * pw + 1, width));
    }

    /// <summary>Adds the interior of padded gradients (dropping the border) into <paramref name="gradInput"/>.</summary>
    public static void Unpad1Add(ReadOnlySpan<float> gradPadded, int channels, int height, int width, Span<float> gradInput)
    {
        int pw = width + 2, pp = (height + 2) * pw;
        for (int c = 0; c < channels; c++)
            for (int y = 0; y < height; y++)
            {
                var src = gradPadded.Slice(c * pp + (y + 1) * pw + 1, width);
                var dst = gradInput.Slice((c * height + y) * width, width);
                for (int x = 0; x < width; x++) dst[x] += src[x];
            }
    }

    /// <summary>Reference: per channel, the bias then one row axpy per tap (ky, then kx), as <see cref="ConvLayer"/>'s.</summary>
    public static void DepthwiseForwardReference(ReadOnlySpan<float> p, int weightOffset, int channels,
        ReadOnlySpan<float> padded, int height, int width, Span<float> output)
    {
        int pw = width + 2, pp = (height + 2) * pw, biasOffset = weightOffset + channels * 9;
        for (int c = 0; c < channels; c++)
        {
            var dst = output.Slice(c * height * width, height * width);
            dst.Fill(p[biasOffset + c]);
            for (int y = 0; y < height; y++)
            {
                var row = dst.Slice(y * width, width);
                for (int ky = 0; ky < 3; ky++)
                    for (int kx = 0; kx < 3; kx++)
                        Simd.Axpy(p[weightOffset + c * 9 + ky * 3 + kx], padded.Slice(c * pp + (y + ky) * pw + kx, width), row);
            }
        }
    }

    /// <summary>Register-blocked: per strip of pixels the nine taps accumulate in one register, in the reference's order.</summary>
    public static void DepthwiseForward(ReadOnlySpan<float> p, int weightOffset, int channels,
        ReadOnlySpan<float> padded, int height, int width, Span<float> output)
    {
        int pw = width + 2, pp = (height + 2) * pw, biasOffset = weightOffset + channels * 9;
        int lanes = Vector<float>.Count, strips = Vector.IsHardwareAccelerated ? width / lanes : 0, vectorEnd = strips * lanes;
        Span<float> w = stackalloc float[9];
        for (int c = 0; c < channels; c++)
        {
            p.Slice(weightOffset + c * 9, 9).CopyTo(w);
            float bias = p[biasOffset + c];
            for (int y = 0; y < height; y++)
            {
                var dstRow = output.Slice((c * height + y) * width, width);
                var dst = MemoryMarshal.Cast<float, Vector<float>>(dstRow[..vectorEnd]);
                for (int s = 0; s < strips; s++)
                {
                    var acc = new Vector<float>(bias);
                    for (int ky = 0; ky < 3; ky++)
                    {
                        var src = padded.Slice(c * pp + (y + ky) * pw + s * lanes);
                        for (int kx = 0; kx < 3; kx++)
                            acc += new Vector<float>(w[ky * 3 + kx]) * new Vector<float>(src.Slice(kx, lanes));
                    }
                    dst[s] = acc;
                }
                for (int x = vectorEnd; x < width; x++)
                {
                    float acc = bias;
                    for (int ky = 0; ky < 3; ky++)
                        for (int kx = 0; kx < 3; kx++)
                            acc += w[ky * 3 + kx] * padded[c * pp + (y + ky) * pw + x + kx];
                    dstRow[x] = acc;
                }
            }
        }
    }

    /// <summary>
    /// Backward: ∂b[c] += Σ G[c]; ∂W[c,ky,kx] += Σ_y G[c](y,·) · P[c](y+ky, kx…); and ∂P[c](y+ky, x+kx) += W · G[c](y,x) into
    /// <paramref name="gradPadded"/> (cleared here), from which <see cref="Unpad1Add"/> takes the interior.
    /// </summary>
    public static void DepthwiseBackward(ReadOnlySpan<float> p, int weightOffset, int channels, ReadOnlySpan<float> padded,
        ReadOnlySpan<float> gradOutput, int height, int width, Span<float> gradients, Span<float> gradPadded)
    {
        int pw = width + 2, pp = (height + 2) * pw, biasOffset = weightOffset + channels * 9;
        gradPadded[..(channels * pp)].Clear();
        for (int c = 0; c < channels; c++)
        {
            var g = gradOutput.Slice(c * height * width, height * width);
            gradients[biasOffset + c] += Simd.Sum(g);
            for (int ky = 0; ky < 3; ky++)
                for (int kx = 0; kx < 3; kx++)
                {
                    float sum = 0f;
                    float wt = p[weightOffset + c * 9 + ky * 3 + kx];
                    for (int y = 0; y < height; y++)
                    {
                        var gRow = g.Slice(y * width, width);
                        sum += Simd.Dot(gRow, padded.Slice(c * pp + (y + ky) * pw + kx, width));
                        Simd.Axpy(wt, gRow, gradPadded.Slice(c * pp + (y + ky) * pw + kx, width));
                    }
                    gradients[weightOffset + c * 9 + ky * 3 + kx] += sum;
                }
        }
    }

    // ---- Channel LayerNorm ----------------------------------------------------------------------------------------

    /// <summary>
    /// Forward: per pixel, μ and σ² over the channels (summed in channel order), x̂ = (x − μ)·rstd with rstd = 1/√(σ² + ε),
    /// out = g[c]·x̂ + b[c]. Keeps x̂ and rstd for the backward pass. Parameters: [channels] g then [channels] b.
    /// </summary>
    public static void LayerNormForward(ReadOnlySpan<float> p, int offset, int channels, ReadOnlySpan<float> input, int plane,
        Span<float> normalized, Span<float> rstd, Span<float> output)
    {
        float inv = 1f / channels;
        var mean = rstd[..plane];   // reused: holds μ until rstd is computed
        mean.Clear();
        for (int c = 0; c < channels; c++)
        {
            var x = input.Slice(c * plane, plane);
            for (int i = 0; i < plane; i++) mean[i] += x[i];
        }
        for (int i = 0; i < plane; i++) mean[i] *= inv;
        var variance = output[..plane];   // scratch until the output is written
        variance.Clear();
        for (int c = 0; c < channels; c++)
        {
            var x = input.Slice(c * plane, plane);
            var xh = normalized.Slice(c * plane, plane);
            for (int i = 0; i < plane; i++) { float d = x[i] - mean[i]; xh[i] = d; variance[i] += d * d; }
        }
        for (int i = 0; i < plane; i++) rstd[i] = 1f / MathF.Sqrt(variance[i] * inv + LayerNormEpsilon);
        for (int c = 0; c < channels; c++)
        {
            var xh = normalized.Slice(c * plane, plane);
            for (int i = 0; i < plane; i++) xh[i] *= rstd[i];
        }
        for (int c = channels - 1; c >= 0; c--)   // channel 0's output plane held the variance: write it last
        {
            float g = p[offset + c], b = p[offset + channels + c];
            var xh = normalized.Slice(c * plane, plane);
            var y = output.Slice(c * plane, plane);
            for (int i = 0; i < plane; i++) y[i] = g * xh[i] + b;
        }
    }

    /// <summary>
    /// Backward: ∂g[c] += Σ dy·x̂, ∂b[c] += Σ dy; with d = dy·g[c], ∂x += rstd · (d − mean_c(d) − x̂ · mean_c(d·x̂)).
    /// <paramref name="scratch"/> needs 2 × plane values.
    /// </summary>
    public static void LayerNormBackward(ReadOnlySpan<float> p, int offset, int channels, ReadOnlySpan<float> normalized,
        ReadOnlySpan<float> rstd, ReadOnlySpan<float> gradOutput, int plane, Span<float> gradients, Span<float> gradInput,
        Span<float> scratch)
    {
        float inv = 1f / channels;
        var meanD = scratch[..plane];
        var meanDx = scratch.Slice(plane, plane);
        meanD.Clear();
        meanDx.Clear();
        for (int c = 0; c < channels; c++)
        {
            float g = p[offset + c];
            var dy = gradOutput.Slice(c * plane, plane);
            var xh = normalized.Slice(c * plane, plane);
            gradients[offset + c] += Simd.Dot(dy, xh);
            gradients[offset + channels + c] += Simd.Sum(dy);
            for (int i = 0; i < plane; i++) { float d = dy[i] * g; meanD[i] += d; meanDx[i] += d * xh[i]; }
        }
        for (int i = 0; i < plane; i++) { meanD[i] *= inv; meanDx[i] *= inv; }
        for (int c = 0; c < channels; c++)
        {
            float g = p[offset + c];
            var dy = gradOutput.Slice(c * plane, plane);
            var xh = normalized.Slice(c * plane, plane);
            var dx = gradInput.Slice(c * plane, plane);
            for (int i = 0; i < plane; i++) dx[i] += rstd[i] * (dy[i] * g - meanD[i] - xh[i] * meanDx[i]);
        }
    }

    // ---- SimpleGate -----------------------------------------------------------------------------------------------

    /// <summary>out[c] = in[c] · in[c + C], C = <paramref name="channels"/> (the input has 2C).</summary>
    public static void GateForward(ReadOnlySpan<float> input, int channels, int plane, Span<float> output)
    {
        int n = channels * plane;
        for (int i = 0; i < n; i++) output[i] = input[i] * input[n + i];
    }

    /// <summary>∂in[c] += G[c] · in[c + C]; ∂in[c + C] += G[c] · in[c].</summary>
    public static void GateBackward(ReadOnlySpan<float> input, ReadOnlySpan<float> gradOutput, int channels, int plane, Span<float> gradInput)
    {
        int n = channels * plane;
        for (int i = 0; i < n; i++)
        {
            gradInput[i] += gradOutput[i] * input[n + i];
            gradInput[n + i] += gradOutput[i] * input[i];
        }
    }

    // ---- Box mean -------------------------------------------------------------------------------------------------

    /// <summary>
    /// Each pixel's sum over the window |dy| ≤ r, |dx| ≤ r inside the plane, per channel, in two separable passes: the
    /// horizontal pass adds x − r … x + r in ascending order, the vertical one y − r … y + r. Both are written as shifted row
    /// additions in ascending offset order, which adds each pixel's terms in exactly that order (never a running sum).
    /// <paramref name="rows"/> holds the horizontal sums (channels × plane).
    /// </summary>
    public static void BoxSum(ReadOnlySpan<float> input, int channels, int height, int width, int radius, Span<float> rows, Span<float> output)
    {
        int plane = height * width;
        rows[..(channels * plane)].Clear();
        output[..(channels * plane)].Clear();
        for (int c = 0; c < channels; c++)
            for (int y = 0; y < height; y++)
            {
                var src = input.Slice((c * height + y) * width, width);
                var dst = rows.Slice((c * height + y) * width, width);
                for (int d = -radius; d <= radius; d++)
                {
                    int from = Math.Max(0, -d), to = Math.Min(width, width - d);   // x with 0 ≤ x + d < width
                    if (to <= from) continue;
                    var s = src.Slice(from + d, to - from);
                    var t = dst.Slice(from, to - from);
                    for (int x = 0; x < s.Length; x++) t[x] += s[x];
                }
            }
        for (int c = 0; c < channels; c++)
            for (int y = 0; y < height; y++)
            {
                var dst = output.Slice((c * height + y) * width, width);
                for (int d = -radius; d <= radius; d++)
                {
                    int yy = y + d;
                    if (yy < 0 || yy >= height) continue;
                    var s = rows.Slice((c * height + yy) * width, width);
                    for (int x = 0; x < width; x++) dst[x] += s[x];
                }
            }
    }

    /// <summary>How many pixels of the (2r+1)² window around (y, x) lie inside an h × w plane.</summary>
    public static int WindowCount(int y, int x, int height, int width, int radius) =>
        (Math.Min(height - 1, y + radius) - Math.Max(0, y - radius) + 1) * (Math.Min(width - 1, x + radius) - Math.Max(0, x - radius) + 1);

    /// <summary>The box mean: <see cref="BoxSum"/> divided by each pixel's <see cref="WindowCount"/>.</summary>
    public static void BoxMean(ReadOnlySpan<float> input, int channels, int height, int width, int radius, Span<float> rows, Span<float> output)
    {
        BoxSum(input, channels, height, width, radius, rows, output);
        int plane = height * width;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                float n = WindowCount(y, x, height, width, radius);
                for (int c = 0; c < channels; c++) output[c * plane + y * width + x] /= n;
            }
    }

    /// <summary>
    /// The box mean's adjoint: ∂in(q) += Σ_{p : q in W(p)} G(p) / n(p). The windows are symmetric (q is in p's window exactly
    /// when p is in q's), so this is the box sum of G / n. <paramref name="scaled"/> and <paramref name="rows"/> are scratch
    /// (channels × plane each); the result goes to <paramref name="sum"/> and is added into <paramref name="gradInput"/>.
    /// </summary>
    public static void BoxMeanBackward(ReadOnlySpan<float> gradOutput, int channels, int height, int width, int radius,
        Span<float> scaled, Span<float> rows, Span<float> sum, Span<float> gradInput)
    {
        int plane = height * width;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                float n = WindowCount(y, x, height, width, radius);
                for (int c = 0; c < channels; c++) scaled[c * plane + y * width + x] = gradOutput[c * plane + y * width + x] / n;
            }
        BoxSum(scaled, channels, height, width, radius, rows, sum);
        for (int i = 0; i < channels * plane; i++) gradInput[i] += sum[i];
    }

    /// <summary>
    /// The box mean as a plain 2-D loop (rows outer, columns inner) that counts its own window, for tests: equal to
    /// <see cref="BoxMean"/> to rounding, and independent of <see cref="WindowCount"/>.
    /// </summary>
    public static void BoxMeanReference(ReadOnlySpan<float> input, int channels, int height, int width, int radius, Span<float> output)
    {
        for (int c = 0; c < channels; c++)
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    float s = 0f;
                    int n = 0;
                    for (int yy = y - radius; yy <= y + radius; yy++)
                        for (int xx = x - radius; xx <= x + radius; xx++)
                        {
                            if (yy < 0 || yy >= height || xx < 0 || xx >= width) continue;
                            s += input[(c * height + yy) * width + xx];
                            n++;
                        }
                    output[(c * height + y) * width + x] = s / n;
                }
    }
}
