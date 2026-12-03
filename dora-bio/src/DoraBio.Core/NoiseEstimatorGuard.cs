using System.Globalization;
using DoraBio.Core.Data;

namespace DoraBio.Core;

/// <summary>One validation frame in Q3b's estimator guard, all variances in the input's normalized units.</summary>
/// <param name="Level">"raw", "avg2", … "avg16".</param>
/// <param name="Modality">"Confocal", "TwoPhoton" or "WideField".</param>
/// <param name="Network">The network the noise check sends the frame to: "U-Net" (independent) or "structured" (correlated).</param>
/// <param name="Measured">The measured noise variance: the mean over the frame of (x − truth)².</param>
/// <param name="Immerkaer">N2's σ²_n (Immerkær), for reference.</param>
/// <param name="Corrected">N3's σ²_n: the frame-level estimate N3 blends with and N4 is scaled to.</param>
/// <param name="Alpha">The attenuation N3 divided by.</param>
public sealed record GuardFrame(string Level, string Modality, string Network, double Measured, double Immerkaer, double Corrected, double Alpha);

/// <summary>
/// Q3b's estimator guard (pre-registered in PATHWAY.md, row 54; owner, call 4), on FMD's validation plan only and before any
/// blend runs. It needs no model: N3 comes from the input frame alone, N4's frame mean is N3's by construction (so the two arms
/// pass or fail together), and the cells are grouped by the noise check's routing.
/// <list type="bullet">
/// <item><b>Band, in noise SD:</b> at raw and avg2, every (level, modality, network) cell's median over its frames of
/// σ̂ / σ_measured (σ̂ = √σ²_N3, σ_measured = √(mean (x − truth)²)) lies within [<see cref="BandLow"/>,
/// <see cref="BandHigh"/>]. The square root is monotone, so this is the same verdict as the median variance ratio within
/// [0.4489, 2.25].</item>
/// <item><b>Monotonicity, on aggregates:</b> for each modality, the mean of σ̂ over its validation frames (FMD's samples and
/// channels pooled, every network) falls strictly from raw to avg2, avg4, avg8 and avg16: 15 numbers, never frame by
/// frame.</item>
/// </list>
/// </summary>
public static class NoiseEstimatorGuard
{
    /// <summary>The band's lower bound on the median σ̂ / σ_measured (noise SD).</summary>
    public const double BandLow = 0.67;

    /// <summary>The band's upper bound on the median σ̂ / σ_measured (noise SD).</summary>
    public const double BandHigh = 1.5;

    /// <summary>The levels the band is read at, where the measured variance is closest to noise alone.</summary>
    public static readonly string[] BandLevels = ["raw", "avg2"];

    /// <summary>FMD's three modalities, in the order the guard lists them.</summary>
    public static readonly string[] Modalities = ["Confocal", "TwoPhoton", "WideField"];

    /// <summary>
    /// Measures one frame: normalizes the input and FMD's truth by the input's own percentiles (as
    /// <see cref="BlendBenchmark.NoiseReadout"/> does), then the measured variance, N2, N3 and the noise check's routing.
    /// The measured variance reads low by σ²/50, because FMD's truth averages 50 captures and shares the input's.
    /// </summary>
    /// <param name="level">The frame's level.</param>
    /// <param name="modality">Its modality.</param>
    /// <param name="noisy">The input, original units.</param>
    /// <param name="clean">FMD's truth for it.</param>
    /// <exception cref="ArgumentException">The frames differ in size.</exception>
    public static GuardFrame Measure(string level, string modality, GrayImage noisy, GrayImage clean)
    {
        if (noisy.Width != clean.Width || noisy.Height != clean.Height) throw new ArgumentException("The input and its truth differ in size.");
        var map = Normalization.FromPercentiles(noisy.Pixels);
        var x = Normalization.Apply(noisy, map);
        var truth = Normalization.Apply(clean, map);
        double ss = 0;
        for (int i = 0; i < x.Length; i++) ss += (x.Pixels[i] - truth.Pixels[i]) * (double)(x.Pixels[i] - truth.Pixels[i]);
        var estimate = CorrelatedNoise.Estimate(x);
        double immerkaer = Math.Max(PosteriorBlend.NoiseFloor, estimate.ImmerkaerVariance);
        string network = FrameDenoiser.LooksCorrelated(noisy) ? "structured" : "U-Net";
        return new GuardFrame(level, modality, network, ss / x.Length, immerkaer, PosteriorBlend.CorrelatedVariance(x), estimate.Alpha);
    }

    /// <summary>
    /// The guard's block, as recorded in RESULTS.md and re-checked by gate 54: every cell's medians (all levels, for the
    /// readout), the band at raw and avg2, the per-modality means, and the verdict.
    /// </summary>
    /// <param name="seed">The validation seed (for the header).</param>
    /// <param name="frames">Every validation frame at every level.</param>
    /// <param name="passed">True when both the band and the monotonicity hold.</param>
    public static List<string> Describe(int seed, IReadOnlyList<GuardFrame> frames, out bool passed)
    {
        var ic = CultureInfo.InvariantCulture;
        var levels = FmdDataset.Levels;
        int LevelIndex(string l) => levels.ToList().IndexOf(l);
        static double Sd(double variance) => Math.Sqrt(variance);
        var lines = new List<string>
        {
            string.Format(ic, "Q3b estimator guard (validation only, seed {0}; FMD's validation plan, one frame per FOV and level; no model):", seed),
            "noise SD in the input's normalized units; sigma_meas = sqrt(mean (x - truth)^2), low by sigma^2/50 in variance; medians per cell",
            string.Format(ic, "{0,-6} {1,-10} {2,-10} {3,6} {4,12} {5,9} {6,9} {7,7}", "level", "modality", "network", "frames", "sigma_meas", "N2/meas", "N3/meas", "alpha"),
        };
        var cells = frames.GroupBy(f => (f.Level, f.Modality, f.Network))
            .OrderBy(g => LevelIndex(g.Key.Level)).ThenBy(g => g.Key.Modality, StringComparer.Ordinal).ThenBy(g => g.Key.Network, StringComparer.Ordinal)
            .ToList();
        var outside = new List<string>();
        int bandCells = 0;
        foreach (var g in cells)
        {
            double n2 = MedianOf(g.Select(f => Sd(f.Immerkaer) / Sd(f.Measured)));
            double n3 = MedianOf(g.Select(f => Sd(f.Corrected) / Sd(f.Measured)));
            lines.Add(string.Format(ic, "{0,-6} {1,-10} {2,-10} {3,6} {4,12} {5,9:0.0000} {6,9:0.0000} {7,7:0.0000}", g.Key.Level, g.Key.Modality,
                g.Key.Network, g.Count(), MedianOf(g.Select(f => Sd(f.Measured))).ToString("0.000e+00", ic), n2, n3, MedianOf(g.Select(f => f.Alpha))));
            if (!BandLevels.Contains(g.Key.Level)) continue;
            bandCells++;
            if (!(n3 >= BandLow && n3 <= BandHigh)) outside.Add(string.Format(ic, "{0} {1} {2} {3:0.0000}", g.Key.Level, g.Key.Modality, g.Key.Network, n3));
        }
        bool band = bandCells > 0 && outside.Count == 0;
        lines.Add(string.Format(ic, "band (raw and avg2; each cell's median N3 sigma / sigma_meas within [{0:0.00}, {1:0.00}]): {2} of {3} cells inside{4}: {5}",
            BandLow, BandHigh, bandCells - outside.Count, bandCells, outside.Count == 0 ? "" : " (outside: " + string.Join("; ", outside) + ")", band ? "PASS" : "FAIL"));
        lines.Add("monotonicity (per modality, the mean of N3's sigma over its validation frames, every network; strictly falling raw > avg2 > avg4 > avg8 > avg16):");
        bool falls = true;
        foreach (string modality in Modalities)
        {
            var means = levels.Select(l => MeanOrNaN(frames.Where(f => f.Level == l && f.Modality == modality).Select(f => Sd(f.Corrected)))).ToArray();
            var reference = levels.Select(l => MeanOrNaN(frames.Where(f => f.Level == l && f.Modality == modality).Select(f => Sd(f.Immerkaer)))).ToArray();
            // A missing level can't be judged, so it fails: the guard never passes vacuously.
            bool ok = means.All(m => !double.IsNaN(m)) && Enumerable.Range(1, means.Length - 1).All(i => means[i] < means[i - 1]);
            falls &= ok;
            lines.Add(string.Format(ic, "{0,-10} N3 {1}  falls: {2}   (N2 for reference: {3})", modality,
                string.Join(" ", means.Select(m => m.ToString("0.000000e+00", ic))), ok ? "yes" : "NO",
                string.Join(" ", reference.Select(m => m.ToString("0.000000e+00", ic)))));
        }
        passed = band && falls;
        lines.Add(passed
            ? "guard: PASS (N3 and N4 share the frame estimate, so both arms go on to the selection)"
            : "guard: FAIL (N3 and N4 share the frame estimate, so both arms are excluded: not adopted, and no blend is measured)");
        return lines;
    }

    /// <summary>The mean of the values, or NaN when there are none (a level the guard can't judge).</summary>
    private static double MeanOrNaN(IEnumerable<double> values)
    {
        var v = values.ToList();
        return v.Count == 0 ? double.NaN : v.Average();
    }

    private static double MedianOf(IEnumerable<double> values)
    {
        var v = values.OrderBy(x => x).ToArray();
        if (v.Length == 0) return double.NaN;
        return v.Length % 2 == 1 ? v[v.Length / 2] : 0.5 * (v[v.Length / 2 - 1] + v[v.Length / 2]);
    }
}
