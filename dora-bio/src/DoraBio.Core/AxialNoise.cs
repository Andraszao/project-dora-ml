using DoraBio.Core.Data;
using DoraBio.Core.IO;

namespace DoraBio.Core;

/// <summary>The blind axial noise check of one volume or a set of them (brick 55).</summary>
/// <param name="Rho">ρ̂_z: the median, over the flattest quarter of tiles, of the correlation between a slice's noise and the
/// next slice's at the same pixel (see <see cref="AxialNoise.Blind(IEnumerable{ValueTuple{GrayImage, GrayImage}})"/>).</param>
/// <param name="SlicePairs">Pairs of neighbouring slices the estimate read.</param>
/// <param name="TilesUsed">Tiles the median is over.</param>
/// <param name="Volumes">Volumes it is the median over (<see cref="AxialNoise.BlindMedian"/>; 1 for one volume or stack).</param>
public sealed record AxialEstimate(double Rho, int SlicePairs, int TilesUsed, int Volumes = 1)
{
    /// <summary>True when |ρ̂_z| exceeds <see cref="AxialNoise.Threshold"/>.</summary>
    public bool Flagged => Math.Abs(Rho) > AxialNoise.Threshold;
}

/// <summary>
/// Is a volume's noise independent between neighbouring slices? Brick 55's axial counterpart of the in-plane noise check
/// (<see cref="NoiseDiagnostics"/>), from the noisy volume alone. A z-context network sees slices z − 1 and z + 1 unmasked
/// beside slice z's blind spot; if their noise correlates with the noise at the hidden pixel, they hand the network the very
/// noise the blind spot hides, and Noise2Void learns to keep it. Pre-registered 2026-12-03 (PATHWAY.md, bricks 55–56).
/// <para>Method: the noise check's (16 px tiles, each slice's best-fit plane a + b·x + c·y removed per tile, the flattest
/// quarter of tiles kept, the median), with the pixel pair one slice apart at the same (x, y). A tile's flatness is the mean
/// of its two slices' residual variances, so it is background in both. Structure that continues from slice to slice
/// correlates too, which is why only the flattest tiles count: in background what's left is noise.</para>
/// </summary>
public static class AxialNoise
{
    /// <summary>|ρ̂_z| above this flags a volume (pre-registered: the same bar as brick 56's reference-based guard).</summary>
    public const double Threshold = 0.10;

    /// <summary>Most pairs of neighbouring slices a stack's check reads, evenly spread over its series (memory stays flat).</summary>
    public const int MaxSlicePairs = 32;

    /// <summary>ρ̂_z pooled over the given pairs of neighbouring slices (each pair: a slice and the next one along Z).</summary>
    /// <exception cref="ArgumentException">A pair's slices differ in size, or fewer than <see cref="NoiseDiagnostics.MinTiles"/> usable tiles.</exception>
    public static AxialEstimate Blind(IEnumerable<(GrayImage Slice, GrayImage Next)> pairs)
    {
        const int T = NoiseDiagnostics.TileSize;
        var tiles = new List<(double Variance, int Index, double Correlation)>();
        int pairCount = 0;
        foreach (var (a, b) in pairs)
        {
            if (a.Width != b.Width || a.Height != b.Height) throw new ArgumentException("Neighbouring slices differ in size.");
            pairCount++;
            for (int ty = 0; ty < a.Height / T; ty++)
                for (int tx = 0; tx < a.Width / T; tx++)
                {
                    var ra = NoiseDiagnostics.PlaneResidual(a, tx * T, ty * T);
                    var rb = NoiseDiagnostics.PlaneResidual(b, tx * T, ty * T);
                    double va = 0, vb = 0, ab = 0;
                    for (int i = 0; i < ra.Length; i++) { va += ra[i] * ra[i]; vb += rb[i] * rb[i]; ab += ra[i] * rb[i]; }
                    if (va / ra.Length <= 1e-12 || vb / rb.Length <= 1e-12) continue;   // a constant (clipped) tile in either slice
                    tiles.Add((0.5 * (va + vb) / ra.Length, tiles.Count, ab / Math.Sqrt(va * vb)));
                }
        }
        if (tiles.Count < NoiseDiagnostics.MinTiles)
            throw new ArgumentException($"Need at least {NoiseDiagnostics.MinTiles} non-constant {T}×{T} tiles in neighbouring slices to " +
                                        $"judge the noise along Z; these {pairCount} slice pairs have {tiles.Count}.");
        // Flattest quarter, ties broken by position, as the in-plane check does.
        var flat = tiles.OrderBy(t => t.Variance).ThenBy(t => t.Index).Take(Math.Max(NoiseDiagnostics.MinTiles, tiles.Count / 4))
            .Select(t => t.Correlation).ToList();
        return new AxialEstimate(Median(flat), pairCount, flat.Count);
    }

    /// <summary>ρ̂_z of one volume given as its slices in z order (every neighbouring pair).</summary>
    public static AxialEstimate Blind(IReadOnlyList<GrayImage> slices)
    {
        if (slices.Count < 2) throw new ArgumentException($"{TimeAxis.SinglePlaneZMessage}.");
        return Blind(Enumerable.Range(0, slices.Count - 1).Select(z => (slices[z], slices[z + 1])));
    }

    /// <summary>
    /// ρ̂_z of a set of volumes, as a z-context network's training record and brick 56's readout report it: each volume's
    /// own estimate, then the median over volumes (so a set of small patches isn't pooled into one big one).
    /// </summary>
    /// <param name="volumes">Each volume's slices in z order.</param>
    /// <returns>The median ρ̂_z, with the slice pairs and tiles summed over volumes.</returns>
    public static AxialEstimate BlindMedian(IEnumerable<IReadOnlyList<GrayImage>> volumes)
    {
        var each = volumes.Select(Blind).ToList();
        if (each.Count == 0) throw new ArgumentException("No volumes.", nameof(volumes));
        return new AxialEstimate(Median(each.Select(e => e.Rho).ToList()), each.Sum(e => e.SlicePairs), each.Sum(e => e.TilesUsed), each.Count);
    }

    /// <summary>
    /// ρ̂_z of a z-context network's training images (<see cref="Sequences.Volume"/> or <see cref="Sequences.Regroup"/>):
    /// the images regrouped by volume (their group) in slice order (<c>group__zNN</c>), then <see cref="BlindMedian"/>.
    /// </summary>
    public static AxialEstimate BlindOfTraining(IReadOnlyList<ImagePair> images) =>
        BlindMedian(images.GroupBy(i => i.GroupId).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (IReadOnlyList<GrayImage>)g.OrderBy(i => Sequences.PlaneOf(i.Name)).Select(i => i.Noisy).ToList()));

    /// <summary>
    /// ρ̂_z of a stack along <paramref name="axis"/> (Z, or I for unlabelled planes taken as slices): up to
    /// <see cref="MaxSlicePairs"/> pairs of neighbouring slices, evenly spread over every series (one per channel and frame),
    /// read two planes at a time, so memory doesn't grow with the stack.
    /// </summary>
    public static AxialEstimate Blind(ImageStack stack, char axis)
    {
        var pairs = TimeAxis.Series(stack.Layout, axis)
            .SelectMany(s => Enumerable.Range(0, s.Pages.Length - 1).Select(z => (s.Pages[z], s.Pages[z + 1]))).ToList();
        if (pairs.Count == 0) throw new ArgumentException($"{TimeAxis.SinglePlaneZMessage}.");
        int take = Math.Min(MaxSlicePairs, pairs.Count);
        var chosen = Enumerable.Range(0, take).Select(k => pairs[take == 1 ? 0 : (int)((long)k * (pairs.Count - 1) / (take - 1))]);
        return Blind(chosen.Select(p => (stack.ReadPlane(p.Item1), stack.ReadPlane(p.Item2))));
    }

    /// <summary>
    /// What a z-context network's training record says about z context and its data's blind z check (brick 55), quoted by
    /// the Methods paragraph: the value, the volumes it is the median over, and the warning when flagged; or that the check
    /// couldn't judge (null). No " images)" inside, so it never ends the record early.
    /// </summary>
    public static string TrainingClause(AxialEstimate? estimate)
    {
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        const string context = "z context (each slice with its neighbours z ± 1)";
        if (estimate is null) return $"{context}, blind z check could not judge the training volumes";
        string clause = string.Create(ci, $"{context}, blind z check {estimate.Rho:0.00} (median over {estimate.Volumes} volume{(estimate.Volumes == 1 ? "" : "s")}, threshold {Threshold:0.00})");
        return estimate.Flagged ? $"{clause}, warning: {Warning(estimate)}" : clause;
    }

    /// <summary>The plain-words warning for a flagged volume (CLI, report, training record); the value to two decimals.</summary>
    public static string Warning(AxialEstimate estimate) =>
        $"the noise one slice apart correlates {estimate.Rho.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} at the same " +
        $"pixel (blind z check, above {Threshold.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}): a z-context network " +
        "sees part of the noise its blind spot hides in the neighbouring slices, so Noise2Void may keep it; per-slice training is the safe choice here";

    private static double Median(List<double> values)
    {
        values.Sort();
        int n = values.Count;
        return n % 2 == 1 ? values[n / 2] : 0.5 * (values[n / 2 - 1] + values[n / 2]);
    }
}
