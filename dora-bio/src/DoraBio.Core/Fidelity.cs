using DoraBio.Core.Data;

namespace DoraBio.Core;

/// <summary>
/// Fidelity of one denoised image against its high-SNR reference, in the terms scientists measure (brick 32): are
/// regional intensities still proportional, and were spots invented or erased?
/// </summary>
/// <param name="Slope">Proportionality: k in output ∝ reference^k, fitted over the foreground tiles of both images with
/// their backgrounds subtracted. 1 means every ratio between two regions is preserved; below 1 the output compresses
/// contrast (dim regions brightened relative to bright ones), above 1 it exaggerates it. A square-root distortion gives
/// 0.5, a square 2.</param>
/// <param name="RatioError">The median, over foreground tiles, of |output / (g · reference) − 1|, where g is the overall
/// gain (the geometric mean of the tile ratios): the typical error of a regional intensity measurement, as a fraction.</param>
/// <param name="SpotsFound">Recall: the fraction of the reference's spots that the output has within 2 px. Low = erased.</param>
/// <param name="SpotsReal">Precision: the fraction of the output's spots that the reference has within 2 px. Low = invented
/// (or noise that looks like spots).</param>
/// <param name="ForegroundTiles">Tiles the intensity measures were computed over.</param>
/// <param name="ReferenceSpots">Spots detected in the reference.</param>
/// <param name="OutputSpots">Spots detected in the output.</param>
/// <param name="MatchedSpots">Output spots paired with a reference spot.</param>
public sealed record FidelityScore(double Slope, double RatioError, double SpotsFound, double SpotsReal,
    int ForegroundTiles, int ReferenceSpots, int OutputSpots, int MatchedSpots);

/// <summary>
/// One image's spot counts along brick 51's threshold sweep (<see cref="Fidelity.MeasureSpotCurve"/>): the reference's
/// spots fixed at <see cref="Fidelity.OperatingK"/>, the output's at each k of <see cref="Fidelity.SweepK"/>.
/// </summary>
/// <param name="ReferenceSpots">Spots detected in the reference.</param>
/// <param name="OutputSpots">Output spots at each k.</param>
/// <param name="Pairs">Output spots paired with a reference spot, at each k.</param>
/// <param name="ChancePairs">Pairs after each of the three toroidal shifts, averaged: what chance alone pairs, at each k.</param>
public sealed record SpotCounts(int ReferenceSpots, IReadOnlyList<int> OutputSpots, IReadOnlyList<int> Pairs, IReadOnlyList<double> ChancePairs);

/// <summary>One threshold of a pooled spot curve (<see cref="Fidelity.PoolSpotCurve"/>).</summary>
/// <param name="K">The output's threshold, in robust standard deviations of the reference's response.</param>
/// <param name="OutputSpots">Output spots, summed over images.</param>
/// <param name="Pairs">Paired output spots, summed over images.</param>
/// <param name="ChancePairs">Chance pairs (each image's mean over the three shifts), summed over images.</param>
/// <param name="Recall">Pairs / reference spots.</param>
/// <param name="Precision">Pairs / output spots (NaN without output spots).</param>
/// <param name="F1">2PR / (P + R).</param>
/// <param name="ChanceRecall">Chance pairs / reference spots.</param>
/// <param name="ChancePrecision">Chance pairs / output spots.</param>
public sealed record SpotCurvePoint(double K, int OutputSpots, int Pairs, double ChancePairs, double Recall, double Precision,
    double F1, double ChanceRecall, double ChancePrecision)
{
    /// <summary>Net recall: recall minus chance recall, the plain difference (not divided by 1 − chance recall).</summary>
    public double NetRecall => Recall - ChanceRecall;
}

/// <summary>A spot curve pooled over images (brick 51).</summary>
/// <param name="ReferenceSpots">Reference spots, summed over images.</param>
/// <param name="Points">One point per k of <see cref="Fidelity.SweepK"/>, in order.</param>
public sealed record SpotCurve(int ReferenceSpots, IReadOnlyList<SpotCurvePoint> Points)
{
    /// <summary>The point at threshold <paramref name="k"/> (one of <see cref="Fidelity.SweepK"/>).</summary>
    public SpotCurvePoint At(double k) => Points.Single(p => p.K == k);

    /// <summary>M1 of brick 51's pre-registration: F1 at the operating point k = 5, from raw counts.</summary>
    public double M1 => At(Fidelity.OperatingK).F1;
}

/// <summary>
/// Measurements of whether denoising distorts what scientists quantify.
/// <para><b>Intensities</b> are what a biologist measures with regions of interest: background-subtracted regional means,
/// compared as ratios. So both images are background-subtracted and scaled by their own 0.1st and 99.9th percentiles
/// (the same normalization as the reference in <see cref="ExtBenchmark"/>), and compared over 16 px tiles whose
/// reference mean is at least 0.1 (the foreground). A power law output ∝ reference^k is fitted to the tile means in log
/// space. A gain cancels out, so only a non-linear distortion, such as a denoiser that flattens bright structures more
/// than dim ones, moves k away from 1 or adds ratio error. (Matching by least squares with an offset, as for PSNR,
/// would hide the direction of a distortion: a square-root and a square both come out near 0.9.)</para>
/// <para><b>Spots</b> (puncta, foci, small vesicles) are blobs of 2–4 px. Here the output is matched to the reference by
/// least squares as for PSNR, so one threshold serves both. Spots are strict local maxima, in a 5×5 window, of a
/// difference of Gaussians (σ = 1 minus σ = 2), above five robust standard deviations (1.4826 × MAD) over the median of
/// the reference's response. Output spots are paired greedily, strongest first, with the nearest unpaired reference spot
/// within 2 px.</para>
/// </summary>
public static class Fidelity
{
    /// <summary>Side of the tiles intensities are measured on, in pixels.</summary>
    public const int TileSize = 16;

    /// <summary>Tiles whose reference mean (on the 0–1 reference scale) is at least this count as foreground.</summary>
    public const double ForegroundLevel = 0.1;

    /// <summary>Maximum distance, in pixels, between an output spot and the reference spot it is paired with.</summary>
    public const double MatchRadius = 2.0;

    /// <summary>Measures <paramref name="output"/> (any units) against <paramref name="clean"/> (any units).</summary>
    /// <exception cref="ArgumentException">The images differ in size.</exception>
    public static FidelityScore Measure(GrayImage output, GrayImage clean)
    {
        var reference = ExtBenchmark.NormalizeReference(clean);
        var (slope, ratio, tiles) = Intensities(ExtBenchmark.NormalizeReference(output), reference);
        var matched = ExtBenchmark.MatchToReference(output, reference);
        var dogReference = DifferenceOfGaussians(reference);
        double threshold = RobustThreshold(dogReference.Pixels);
        var refSpots = Spots(dogReference, threshold);
        var outSpots = Spots(DifferenceOfGaussians(matched), threshold);
        int pairs = Pair(outSpots, refSpots);
        return new FidelityScore(slope, ratio,
            refSpots.Count == 0 ? double.NaN : pairs / (double)refSpots.Count,
            outSpots.Count == 0 ? double.NaN : pairs / (double)outSpots.Count,
            tiles, refSpots.Count, outSpots.Count, pairs);
    }

    /// <summary>
    /// Pools per-image scores into one per dataset: spot counts and tile statistics are summed over images (so larger
    /// images weigh more, and an image with few spots doesn't swing the result), slope and ratio error averaged.
    /// </summary>
    public static FidelityScore Pool(IReadOnlyList<FidelityScore> scores)
    {
        int refs = scores.Sum(s => s.ReferenceSpots), outs = scores.Sum(s => s.OutputSpots), pairs = scores.Sum(s => s.MatchedSpots);
        static double Mean(IEnumerable<double> values) { var v = values.Where(double.IsFinite).ToList(); return v.Count == 0 ? double.NaN : v.Average(); }
        return new FidelityScore(Mean(scores.Select(s => s.Slope)), Mean(scores.Select(s => s.RatioError)),
            refs == 0 ? double.NaN : pairs / (double)refs, outs == 0 ? double.NaN : pairs / (double)outs,
            scores.Sum(s => s.ForegroundTiles), refs, outs, pairs);
    }

    private static (double Slope, double RatioError, int Tiles) Intensities(GrayImage output, GrayImage reference)
    {
        var logs = new List<(double R, double O)>();
        for (int ty = 0; ty + TileSize <= reference.Height; ty += TileSize)
            for (int tx = 0; tx + TileSize <= reference.Width; tx += TileSize)
            {
                double r = 0, o = 0;
                for (int y = ty; y < ty + TileSize; y++)
                    for (int x = tx; x < tx + TileSize; x++)
                    {
                        r += reference[x, y];
                        o += output[x, y];
                    }
                r /= TileSize * TileSize;
                o /= TileSize * TileSize;
                if (r < ForegroundLevel) continue;
                logs.Add((Math.Log(r), Math.Log(Math.Max(o, 1e-3))));
            }
        if (logs.Count < 2) return (double.NaN, double.NaN, logs.Count);
        double mr = logs.Average(p => p.R), mo = logs.Average(p => p.O), cov = 0, var = 0;
        foreach (var (r, o) in logs) { cov += (r - mr) * (o - mo); var += (r - mr) * (r - mr); }
        // Gain g = geometric mean of output/reference; the ratio error is what's left after it.
        double logGain = mo - mr;
        var errors = logs.Select(p => Math.Abs(Math.Exp(p.O - p.R - logGain) - 1)).Order().ToList();
        return (var > 0 ? cov / var : double.NaN, errors[errors.Count / 2], logs.Count);
    }

    /// <summary>Gaussian blur σ = 1 minus σ = 2: responds to blobs 2–4 px across, and not to flat regions or slow gradients.</summary>
    internal static GrayImage DifferenceOfGaussians(GrayImage image)
    {
        var fine = Blur(image, 1.0);
        var coarse = Blur(image, 2.0);
        var result = new float[image.Length];
        for (int i = 0; i < result.Length; i++) result[i] = fine.Pixels[i] - coarse.Pixels[i];
        return new GrayImage(image.Width, image.Height, result);
    }

    /// <summary>Separable Gaussian blur (radius 3σ), with edges extended by repeating the border pixel.</summary>
    internal static GrayImage Blur(GrayImage image, double sigma)
    {
        int radius = (int)Math.Ceiling(3 * sigma), w = image.Width, h = image.Height;
        var kernel = new double[2 * radius + 1];
        double total = 0;
        for (int k = -radius; k <= radius; k++) total += kernel[k + radius] = Math.Exp(-k * k / (2 * sigma * sigma));
        for (int k = 0; k < kernel.Length; k++) kernel[k] /= total;
        var rows = new float[image.Length];
        var result = new float[image.Length];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double acc = 0;
                for (int k = -radius; k <= radius; k++) acc += kernel[k + radius] * image[Math.Clamp(x + k, 0, w - 1), y];
                rows[y * w + x] = (float)acc;
            }
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double acc = 0;
                for (int k = -radius; k <= radius; k++) acc += kernel[k + radius] * rows[Math.Clamp(y + k, 0, h - 1) * w + x];
                result[y * w + x] = (float)acc;
            }
        return new GrayImage(w, h, result);
    }

    /// <summary>Median plus five robust standard deviations (1.4826 × the median absolute deviation).</summary>
    internal static double RobustThreshold(ReadOnlySpan<float> values)
    {
        var (median, mad) = RobustStatistics(values);
        return Threshold(median, mad, OperatingK);
    }

    /// <summary>The median of <paramref name="values"/> and their median absolute deviation from it.</summary>
    internal static (double Median, double Mad) RobustStatistics(ReadOnlySpan<float> values)
    {
        var sorted = values.ToArray();
        Array.Sort(sorted);
        double median = sorted[sorted.Length / 2];
        var deviations = sorted.Select(v => Math.Abs(v - median)).ToArray();
        Array.Sort(deviations);
        return (median, deviations[deviations.Length / 2]);
    }

    /// <summary>
    /// t(k) = median + k × 1.4826 × MAD: k robust standard deviations over the median. Written in the order brick 32's
    /// threshold was (k × 1.4826 first, then × MAD, then + median), so t(5) is today's threshold bit for bit.
    /// </summary>
    internal static double Threshold(double median, double mad, double k) => median + k * 1.4826 * mad;

    /// <summary>The operating point of <see cref="Measure"/>: spots above five robust standard deviations.</summary>
    public const double OperatingK = 5.0;

    /// <summary>
    /// The output's detection thresholds of a spot curve (brick 51), in robust standard deviations of the reference's
    /// response: 2.0, 2.5, …, 10.0 (17 points; exact binary fractions, so 5.0 is <see cref="OperatingK"/> exactly).
    /// </summary>
    public static IReadOnlyList<double> SweepK { get; } = Enumerable.Range(0, 17).Select(i => 2.0 + 0.5 * i).ToArray();

    /// <summary>
    /// The three toroidal shifts of the chance control (brick 51's pre-registration): (dx, dy) = (0, ⌊H/2⌋), (⌊W/2⌋, 0)
    /// and (⌊W/2⌋, ⌊H/2⌋). Moved by one of them, the output's spots keep their number and their density but lose their
    /// registration with the reference, so the pairs they still make are pairs chance alone would make.
    /// </summary>
    public static (int Dx, int Dy)[] ChanceShifts(int width, int height) =>
        [(0, height / 2), (width / 2, 0), (width / 2, height / 2)];

    /// <summary>
    /// Brick 51: one image's spot counts along the threshold sweep. The reference's spots are detected as in
    /// <see cref="Measure"/> (at <see cref="OperatingK"/>) and never change; the output, matched to the reference by least
    /// squares as there, is detected at every k of <see cref="SweepK"/> and paired by the same greedy rule. At each k the
    /// output's spots are also moved by each of <see cref="ChanceShifts"/>, with coordinates taken modulo the image size
    /// (so none falls off the border), and paired again; the mean of the three counts is the image's chance pair count.
    /// Each k calls <see cref="Spots"/> afresh rather than filtering one list: the strongest-first sort isn't stable, so a
    /// filtered list could order tied responses differently and pair differently from <see cref="Measure"/> at k = 5.
    /// </summary>
    /// <exception cref="ArgumentException">The images differ in size.</exception>
    public static SpotCounts MeasureSpotCurve(GrayImage output, GrayImage clean)
    {
        var reference = ExtBenchmark.NormalizeReference(clean);
        var matched = ExtBenchmark.MatchToReference(output, reference);
        var dogReference = DifferenceOfGaussians(reference);
        var (median, mad) = RobustStatistics(dogReference.Pixels);
        var refSpots = Spots(dogReference, Threshold(median, mad, OperatingK));
        var dogOutput = DifferenceOfGaussians(matched);
        var shifts = ChanceShifts(reference.Width, reference.Height);
        int n = SweepK.Count;
        var outputSpots = new int[n];
        var pairs = new int[n];
        var chance = new double[n];
        for (int i = 0; i < n; i++)
        {
            var spots = Spots(dogOutput, Threshold(median, mad, SweepK[i]));
            outputSpots[i] = spots.Count;
            pairs[i] = Pair(spots, refSpots);
            int shifted = 0;
            foreach (var (dx, dy) in shifts) shifted += Pair(Shift(spots, dx, dy, reference.Width, reference.Height), refSpots);
            chance[i] = shifted / (double)shifts.Length;
        }
        return new SpotCounts(refSpots.Count, outputSpots, pairs, chance);
    }

    /// <summary>
    /// Pools spot curves over images as <see cref="Pool"/> pools spot counts: every count summed over images, then the
    /// rates. Recall R = Σ pairs / Σ reference spots, precision P = Σ pairs / Σ output spots (NaN where there are no output
    /// spots), F1 = 2PR / (P + R), chance recall and chance precision from the summed chance pairs, and net recall
    /// R − chance recall (<see cref="SpotCurvePoint.NetRecall"/>). At k = 5, R and P equal <see cref="Pool"/>'s spots found
    /// and spots real bit for bit.
    /// </summary>
    public static SpotCurve PoolSpotCurve(IReadOnlyList<SpotCounts> images)
    {
        int refs = images.Sum(s => s.ReferenceSpots);
        var points = new SpotCurvePoint[SweepK.Count];
        for (int i = 0; i < points.Length; i++)
        {
            int outs = images.Sum(s => s.OutputSpots[i]), pairs = images.Sum(s => s.Pairs[i]);
            double chance = images.Sum(s => s.ChancePairs[i]);
            double recall = refs == 0 ? double.NaN : pairs / (double)refs;
            double precision = outs == 0 ? double.NaN : pairs / (double)outs;
            double f1 = double.IsNaN(recall) || double.IsNaN(precision) ? double.NaN
                : recall + precision == 0 ? 0 : 2 * precision * recall / (precision + recall);
            points[i] = new SpotCurvePoint(SweepK[i], outs, pairs, chance, recall, precision, f1,
                refs == 0 ? double.NaN : chance / refs, outs == 0 ? double.NaN : chance / outs);
        }
        return new SpotCurve(refs, points);
    }

    /// <summary>
    /// M2 of brick 51's pre-registration: a method's net recall where its precision equals <paramref name="target"/>
    /// (B0's precision at k = 5; B0's own M2 is its net recall at k = 5, read with <see cref="SpotCurve.At"/>, not here).
    /// <list type="bullet">
    /// <item>Points without a precision (no output spots) are left out.</item>
    /// <item>Two neighbouring points bracket the target when their precisions lie on either side of it, or on it. Net
    /// recall is interpolated linearly against precision between them: nr_i + (P* − P_i)(nr_(i+1) − nr_i) / (P_(i+1) − P_i);
    /// if the two have equal precision, the value at the higher k.</item>
    /// <item>When precision crosses the target more than once, the crossing with the highest k counts: the conservative
    /// one, since recall never rises with k.</item>
    /// <item>Above the target at every k (cleaner at every threshold): the net recall at the lowest k (2.0).</item>
    /// <item>Below it at every k, or no spots at all: null, and M2 fails.</item>
    /// </list>
    /// </summary>
    public static double? MatchedNetRecall(IReadOnlyList<SpotCurvePoint> points, double target)
    {
        var defined = points.Where(p => !double.IsNaN(p.Precision)).OrderBy(p => p.K).ToList();
        if (defined.Count == 0) return null;
        for (int i = defined.Count - 2; i >= 0; i--)
        {
            SpotCurvePoint a = defined[i], b = defined[i + 1];
            if ((a.Precision - target) * (b.Precision - target) > 0) continue;
            if (a.Precision == b.Precision) return b.NetRecall;
            return a.NetRecall + (target - a.Precision) * (b.NetRecall - a.NetRecall) / (b.Precision - a.Precision);
        }
        if (defined.All(p => p.Precision > target)) return defined[0].NetRecall;
        if (defined.Count == 1 && defined[0].Precision == target) return defined[0].NetRecall;
        return null;
    }

    /// <summary>Spots moved by (dx, dy) on a torus: coordinates modulo the image size, responses and order kept.</summary>
    internal static List<(int X, int Y, float Response)> Shift(List<(int X, int Y, float Response)> spots, int dx, int dy, int width, int height) =>
        spots.Select(s => ((s.X + dx) % width, (s.Y + dy) % height, s.Response)).ToList();

    /// <summary>Strict local maxima in a 5×5 window above the threshold, strongest first.</summary>
    internal static List<(int X, int Y, float Response)> Spots(GrayImage dog, double threshold)
    {
        var spots = new List<(int, int, float)>();
        for (int y = 0; y < dog.Height; y++)
            for (int x = 0; x < dog.Width; x++)
            {
                float v = dog[x, y];
                if (v <= threshold) continue;
                bool peak = true;
                for (int dy = -2; dy <= 2 && peak; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        int nx = x + dx, ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= dog.Width || ny >= dog.Height) continue;
                        if (dog[nx, ny] >= v) { peak = false; break; }
                    }
                if (peak) spots.Add((x, y, v));
            }
        spots.Sort((a, b) => b.Item3.CompareTo(a.Item3));
        return spots;
    }

    /// <summary>Greedy pairing, strongest output spot first, with the nearest unpaired reference spot within the radius.</summary>
    internal static int Pair(List<(int X, int Y, float Response)> output, List<(int X, int Y, float Response)> reference)
    {
        var used = new bool[reference.Count];
        int pairs = 0;
        foreach (var o in output)
        {
            int best = -1;
            double bestDistance = MatchRadius * MatchRadius + 1e-9;
            for (int i = 0; i < reference.Count; i++)
            {
                if (used[i]) continue;
                double dx = o.X - reference[i].X, dy = o.Y - reference[i].Y, d = dx * dx + dy * dy;
                if (d <= bestDistance) { bestDistance = d; best = i; }
            }
            if (best < 0) continue;
            used[best] = true;
            pairs++;
        }
        return pairs;
    }
}
