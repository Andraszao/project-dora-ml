using System.Globalization;
using DoraBio.Core.Data;

namespace DoraBio.Core;

/// <summary>Where the posterior blend takes the noise variance from (Q3 and Q3b, pre-registered in PATHWAY.md).</summary>
public enum BlendNoise
{
    /// <summary>N1: <see cref="NoiseCalibration"/>'s model of the input frame, evaluated at the output, per pixel.</summary>
    Calibration,

    /// <summary>N2: the frame's global Immerkær σ² (<see cref="Metrics.EstimateNoiseSigma"/>) on the normalized frame.</summary>
    Immerkaer,

    /// <summary>N3 (Q3b): N2 divided by the share of correlated noise Immerkær sees (<see cref="CorrelatedNoise"/>), one value per frame.</summary>
    CorrelatedImmerkaer,

    /// <summary>N4 (Q3b): N1's per-pixel shape, rescaled so its mean over the frame equals N3.</summary>
    CalibrationAtN3,
}

/// <summary>One of Q3's pre-registered arms: a noise source, the residual window and the optional 3 × 3 smoothing.</summary>
/// <param name="Noise">Where σ²_n comes from.</param>
/// <param name="Window">k: the side of the box over which the squared residual is averaged (odd).</param>
/// <param name="Smooth">Whether σ²_prior goes through the 3 × 3 edge-aware pass before the weight is formed.</param>
public sealed record BlendArm(BlendNoise Noise, int Window, bool Smooth)
{
    /// <summary>The eight arms, in the order the selection log lists them.</summary>
    public static IReadOnlyList<BlendArm> All { get; } =
    [
        new(BlendNoise.Calibration, 5, false), new(BlendNoise.Calibration, 5, true),
        new(BlendNoise.Calibration, 9, false), new(BlendNoise.Calibration, 9, true),
        new(BlendNoise.Immerkaer, 5, false), new(BlendNoise.Immerkaer, 5, true),
        new(BlendNoise.Immerkaer, 9, false), new(BlendNoise.Immerkaer, 9, true),
    ];

    /// <summary>
    /// Q3b's two arms (row 54): Q3's validation choice (k = 9, one edge-aware pass) with N3 or N4 in place of its noise
    /// source, so a difference between them and Q3's choice is the estimator's.
    /// </summary>
    public static IReadOnlyList<BlendArm> Q3b { get; } =
    [
        new(BlendNoise.CorrelatedImmerkaer, 9, true), new(BlendNoise.CalibrationAtN3, 9, true),
    ];

    /// <summary>"N1,k5,plain", "N2,k9,smooth", "N3,k9,smooth": the name the logs print and <see cref="Parse"/> reads back.</summary>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Label(Noise)},k{Window},{(Smooth ? "smooth" : "plain")}");

    /// <summary>The noise source's short name: N1, N2, N3 or N4.</summary>
    /// <param name="noise">The source.</param>
    public static string Label(BlendNoise noise) => noise switch
    {
        BlendNoise.Calibration => "N1",
        BlendNoise.Immerkaer => "N2",
        BlendNoise.CorrelatedImmerkaer => "N3",
        BlendNoise.CalibrationAtN3 => "N4",
        _ => throw new ArgumentOutOfRangeException(nameof(noise)),
    };

    /// <summary>Reads an arm's name (<see cref="ToString"/>): one of Q3's eight or Q3b's two.</summary>
    /// <param name="name">For example "N2,k9,smooth".</param>
    /// <exception cref="ArgumentException">Not one of the pre-registered arms.</exception>
    public static BlendArm Parse(string name) =>
        All.Concat(Q3b).FirstOrDefault(a => a.ToString() == name.Trim()) ?? throw new ArgumentException(
            $"'{name}' is not one of Q3's or Q3b's arms: {string.Join(", ", All.Concat(Q3b))}.", nameof(name));
}

/// <summary>A blended frame.</summary>
/// <param name="Output">The blended frame, in the input's normalized units.</param>
/// <param name="Weight">w per pixel: how far the output leans back toward the input (0 = the network's output, 1 = the input).</param>
/// <param name="MedianNoiseVariance">The median of σ²_n over the frame (normalized units), for the guard.</param>
public sealed record BlendResult(GrayImage Output, float[] Weight, double MedianNoiseVariance);

/// <summary>
/// Q3's per-pixel posterior blend (pre-registered in PATHWAY.md): a blind-spot network can't use the centre pixel's own
/// information, so where its output ŷ disagrees with the input x by more than noise explains, the output leans back toward
/// the input:
/// <code>out = ŷ + w · (x − ŷ),   w = σ²_prior / (σ²_prior + σ²_n),   σ²_prior = max(0, mean_k((x − ŷ)²) − σ²_n)</code>
/// σ²_prior is the empirical-Bayes estimate of how uncertain ŷ is given its neighbours: where ŷ is right, the squared
/// residual averages to the noise variance and the weight falls to 0; where ŷ smoothed real structure away (or the frame is
/// already clean, σ²_n small), the residual exceeds the noise and w rises toward 1. Everything runs on the whole frame in its
/// normalized units, after inference, so tiling is untouched; σ²_n is a whole-frame estimate (N1 or N2).
/// </summary>
/// <remarks>
/// The weight is invariant to any affine change of units (σ²_prior and σ²_n both scale by Scale²), so blending in normalized
/// units equals blending in the input's units; normalized units fix the meaning of the floor <see cref="NoiseFloor"/>.
/// </remarks>
public static class PosteriorBlend
{
    /// <summary>σ²_n never goes below this (normalized units; σ = 0.001), so the weight is always defined.</summary>
    public const float NoiseFloor = 1e-6f;

    /// <summary>The trust map's tile side (pixels).</summary>
    public const int TileSize = 64;

    /// <summary>
    /// σ²_n per pixel in normalized units. N1: NoiseCalibration fits variance = gain · intensity + intercept on the input in
    /// its original units, which is evaluated at the output in those units, ŷ_orig = ŷ · Scale + Low, and divided by Scale²;
    /// N2: the global σ̂² of the normalized input; N3 (Q3b): <see cref="CorrelatedVariance"/>, N2 divided by the share of
    /// correlated noise Immerkær sees; N4 (Q3b): N1's field times one factor, so its mean over the frame is N3's value.
    /// N1, N2 and N3 are floored at <see cref="NoiseFloor"/>; N4 is N1's floored field times a positive factor, so it stays
    /// positive, and its frame mean equals N3 to float rounding.
    /// </summary>
    /// <param name="raw">The input frame in its original units.</param>
    /// <param name="map">Its normalization (the one the network saw).</param>
    /// <param name="xNorm">The input, normalized by <paramref name="map"/>.</param>
    /// <param name="yNorm">The network's output, in the same normalized units.</param>
    /// <param name="source">N1, N2, N3 or N4.</param>
    /// <exception cref="ArgumentException">N1 or N4, and the calibration can't fit this frame (too few usable tiles).</exception>
    public static float[] NoiseVariance(GrayImage raw, IntensityMap map, GrayImage xNorm, GrayImage yNorm, BlendNoise source)
    {
        var v = new float[xNorm.Length];
        if (source == BlendNoise.CorrelatedImmerkaer)
        {
            Array.Fill(v, (float)CorrelatedVariance(xNorm));
            return v;
        }
        if (source == BlendNoise.CalibrationAtN3)
        {
            // N1's shape at N3's level: one factor for the whole frame, so brightness still sets the relative noise.
            var shape = NoiseVariance(raw, map, xNorm, yNorm, BlendNoise.Calibration);
            double mean = 0;
            foreach (float s in shape) mean += s;
            mean /= shape.Length;
            double factor = CorrelatedVariance(xNorm) / mean;
            for (int i = 0; i < v.Length; i++) v[i] = (float)(shape[i] * factor);
            return v;
        }
        if (source == BlendNoise.Calibration)
        {
            var model = NoiseCalibration.Estimate(raw);
            double scale = map.Scale, scale2 = scale * scale;
            for (int i = 0; i < v.Length; i++)
            {
                double yOrig = yNorm.Pixels[i] * scale + map.Low;
                v[i] = (float)Math.Max(NoiseFloor, (model.Gain * yOrig + model.Intercept) / scale2);
            }
        }
        else
        {
            double sigma = Metrics.EstimateNoiseSigma(xNorm);
            Array.Fill(v, (float)Math.Max(NoiseFloor, sigma * sigma));
        }
        return v;
    }

    /// <summary>
    /// N3's σ²_n for a normalized frame (<see cref="CorrelatedNoise.Estimate"/>), floored at <see cref="NoiseFloor"/>: the
    /// frame-level value N3 blends with, N4 is scaled to and Q3b's guard compares with the measured variance.
    /// </summary>
    /// <param name="xNorm">The input, normalized by its own percentiles.</param>
    public static double CorrelatedVariance(GrayImage xNorm) => Math.Max(NoiseFloor, CorrelatedNoise.Estimate(xNorm).Variance);

    /// <summary>Blends one frame: normalizes the input by its own percentiles, measures σ²_n and applies the arm.</summary>
    /// <param name="raw">The input frame in its original units.</param>
    /// <param name="output">The network's output for it, in the same original units (unclipped).</param>
    /// <param name="arm">The arm.</param>
    /// <returns>The blended frame mapped back to the original units, and the blend's weights and median σ²_n.</returns>
    /// <exception cref="ArgumentException">The frames differ in size, or N1 can't calibrate the frame.</exception>
    public static (GrayImage Output, BlendResult Blend) BlendFrame(GrayImage raw, GrayImage output, BlendArm arm)
    {
        if (raw.Width != output.Width || raw.Height != output.Height) throw new ArgumentException("The input and the output differ in size.");
        var map = Normalization.FromPercentiles(raw.Pixels);
        var x = Normalization.Apply(raw, map);
        var y = Normalization.Apply(output, map);
        var result = Apply(x, y, NoiseVariance(raw, map, x, y, arm.Noise), arm);
        var back = new float[raw.Length];
        for (int i = 0; i < back.Length; i++) back[i] = map.Invert(result.Output.Pixels[i]);
        return (new GrayImage(raw.Width, raw.Height, back), result);
    }

    /// <summary>The blend itself, on frames already in one set of normalized units.</summary>
    /// <param name="x">The input.</param>
    /// <param name="y">The network's output.</param>
    /// <param name="noiseVariance">σ²_n per pixel (<see cref="NoiseVariance"/>).</param>
    /// <param name="arm">The window and whether to smooth (its noise source only labels it here).</param>
    /// <exception cref="ArgumentException">The frames or the variance differ in size, or the window isn't odd and at least 3.</exception>
    public static BlendResult Apply(GrayImage x, GrayImage y, float[] noiseVariance, BlendArm arm)
    {
        int w = x.Width, h = x.Height, n = x.Length;
        if (y.Width != w || y.Height != h || noiseVariance.Length != n) throw new ArgumentException("The input, the output and σ²_n differ in size.");
        if (arm.Window < 3 || arm.Window % 2 == 0) throw new ArgumentException("The window must be odd and at least 3.");
        var r2 = new float[n];
        for (int i = 0; i < n; i++)
        {
            float d = x.Pixels[i] - y.Pixels[i];
            r2[i] = d * d;
        }
        var prior = BoxMean(r2, w, h, arm.Window);
        for (int i = 0; i < n; i++) prior[i] = Math.Max(0f, prior[i] - noiseVariance[i]);
        if (arm.Smooth) prior = EdgeAwareSmooth(prior, y.Pixels, noiseVariance, w, h);
        var weight = new float[n];
        var output = new float[n];
        for (int i = 0; i < n; i++)
        {
            float wt = prior[i] / (prior[i] + noiseVariance[i]);
            weight[i] = wt;
            output[i] = y.Pixels[i] + wt * (x.Pixels[i] - y.Pixels[i]);
        }
        return new BlendResult(new GrayImage(w, h, output), weight, Median(noiseVariance));
    }

    /// <summary>
    /// The k × k box mean with mirrored edges (… 2 1 | 0 1 2 …, the edge pixel not repeated), as two separable passes.
    /// Each output sums its k inputs in one fixed order, so the result doesn't depend on threads or tiling.
    /// </summary>
    /// <param name="src">The values, row by row.</param>
    /// <param name="w">Width.</param>
    /// <param name="h">Height.</param>
    /// <param name="k">The box side (odd).</param>
    public static float[] BoxMean(float[] src, int w, int h, int k)
    {
        int r = k / 2;
        var rows = new float[src.Length];
        for (int yy = 0; yy < h; yy++)
            for (int xx = 0; xx < w; xx++)
            {
                double s = 0;
                for (int d = -r; d <= r; d++) s += src[yy * w + Mirror(xx + d, w)];
                rows[yy * w + xx] = (float)(s / k);
            }
        var result = new float[src.Length];
        for (int yy = 0; yy < h; yy++)
            for (int xx = 0; xx < w; xx++)
            {
                double s = 0;
                for (int d = -r; d <= r; d++) s += rows[Mirror(yy + d, h) * w + xx];
                result[yy * w + xx] = (float)(s / k);
            }
        return result;
    }

    /// <summary>
    /// One 3 × 3 edge-aware pass (SVGF-style) over σ²_prior: binomial weights (1 2 1)ᵀ(1 2 1) / 16 times
    /// exp(−(ŷ(q) − ŷ(p))² / (2 σ²_n(p))), renormalized over the neighbours inside the frame, so the map stops jittering on
    /// flat ground without bleeding across edges of the denoised image.
    /// </summary>
    /// <param name="prior">σ²_prior per pixel.</param>
    /// <param name="guide">ŷ, the network's output.</param>
    /// <param name="noiseVariance">σ²_n per pixel.</param>
    /// <param name="w">Width.</param>
    /// <param name="h">Height.</param>
    public static float[] EdgeAwareSmooth(float[] prior, float[] guide, float[] noiseVariance, int w, int h)
    {
        ReadOnlySpan<float> binomial = [1, 2, 1, 2, 4, 2, 1, 2, 1];
        var result = new float[prior.Length];
        for (int yy = 0; yy < h; yy++)
            for (int xx = 0; xx < w; xx++)
            {
                int p = yy * w + xx;
                double sum = 0, weights = 0, twoVar = 2.0 * noiseVariance[p];
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int qy = yy + dy, qx = xx + dx;
                        if (qy < 0 || qy >= h || qx < 0 || qx >= w) continue;
                        int q = qy * w + qx;
                        double diff = guide[q] - guide[p];
                        double wt = binomial[(dy + 1) * 3 + dx + 1] / 16.0 * Math.Exp(-diff * diff / twoVar);
                        sum += wt * prior[q];
                        weights += wt;
                    }
                result[p] = (float)(sum / weights);
            }
        return result;
    }

    /// <summary>
    /// Per tile of up to <see cref="TileSize"/> × <see cref="TileSize"/> pixels (row-major, edge tiles smaller), the mean of
    /// <paramref name="values"/>: with the blend's weights, the trust map's score w̄.
    /// </summary>
    /// <param name="values">Per-pixel values, row by row.</param>
    /// <param name="w">Width.</param>
    /// <param name="h">Height.</param>
    public static double[] TileMeans(float[] values, int w, int h)
    {
        var tiles = new List<double>();
        foreach (var (x0, y0, tw, th) in Tiles(w, h))
        {
            double s = 0;
            for (int yy = y0; yy < y0 + th; yy++)
                for (int xx = x0; xx < x0 + tw; xx++) s += values[yy * w + xx];
            tiles.Add(s / (tw * th));
        }
        return tiles.ToArray();
    }

    /// <summary>The trust map's tiles, row-major: origin and size of each (edge tiles smaller).</summary>
    /// <param name="w">Width.</param>
    /// <param name="h">Height.</param>
    public static IEnumerable<(int X, int Y, int Width, int Height)> Tiles(int w, int h)
    {
        for (int y0 = 0; y0 < h; y0 += TileSize)
            for (int x0 = 0; x0 < w; x0 += TileSize)
                yield return (x0, y0, Math.Min(TileSize, w - x0), Math.Min(TileSize, h - y0));
    }

    private static int Mirror(int i, int n)
    {
        if (n == 1) return 0;
        while (i < 0 || i >= n) i = i < 0 ? -i : 2 * n - 2 - i;
        return i;
    }

    private static double Median(float[] values)
    {
        var sorted = (float[])values.Clone();
        Array.Sort(sorted);
        int m = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[m] : 0.5 * (sorted[m - 1] + sorted[m]);
    }
}
