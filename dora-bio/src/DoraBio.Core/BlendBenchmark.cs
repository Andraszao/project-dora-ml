using System.Globalization;
using DoraBio.Core.Data;
using DoraBio.Core.IO;

namespace DoraBio.Core;

/// <summary>A path of brick 44's part A, as Q3 runs it: the frame result tells which network denoised the image.</summary>
/// <param name="Name">The path's name, e.g. "A2 default (raw)".</param>
/// <param name="Denoise">Denoises one raw-unit image (the output unclipped, in the input's units).</param>
/// <param name="Routed">True for a routed pair (A2, A4): results are then also read per network.</param>
public sealed record BlendPath(string Name, Func<GrayImage, FrameResult> Denoise, bool Routed);

/// <summary>One image through one path, unblended and with every arm.</summary>
/// <param name="Path">The path's name.</param>
/// <param name="Image">The image's name.</param>
/// <param name="Modality">"Confocal", "TwoPhoton" or "WideField".</param>
/// <param name="Network">Which network denoised it: "U-Net"/"structured" for a routed pair, "single" otherwise.</param>
/// <param name="InputPsnr">PSNR of the untouched input against the truth (FMD's 8-bit protocol).</param>
/// <param name="UnblendedPsnr">PSNR of the path's output.</param>
/// <param name="ArmPsnr">PSNR with each arm, in <see cref="BlendArm.All"/> order (NaN where N1 couldn't calibrate the frame).</param>
/// <param name="ArmMedianNoise">Each arm's median σ²_n on this frame (NaN where it couldn't run).</param>
/// <param name="InputTilePsnr">Per trust-map tile, the untouched input's PSNR.</param>
/// <param name="UnblendedTilePsnr">Per tile, the unblended output's PSNR.</param>
/// <param name="ArmTileWeight">Per arm and tile, the mean blend weight w̄ (empty where the arm couldn't run).</param>
public sealed record BlendEntry(string Path, string Image, string Modality, string Network, double InputPsnr, double UnblendedPsnr,
    double[] ArmPsnr, double[] ArmMedianNoise, double[] InputTilePsnr, double[] UnblendedTilePsnr, double[][] ArmTileWeight);

/// <summary>
/// Q3 (pre-registered in PATHWAY.md, gate 45): the posterior blend on brick 44's four paths. Validation picks one of the
/// eight arms (<see cref="DescribeValidation"/>), test_mix applies it once per level (<see cref="DescribeTest"/>), and the
/// verdict and the trust map's readout follow from the test blocks. Scores use FMD's protocol, as part A did: outputs
/// mapped back to 8-bit units, clipped to 0–255, PSNR on 255.
/// </summary>
public static class BlendBenchmark
{
    /// <summary>Bar 2: at raw the blend may cost at most this (dB), on all images and on each network's.</summary>
    public const double RawCost = 0.05;

    /// <summary>Bar 2 elsewhere, where the unblended path already passed part A's rule (dB).</summary>
    public const double OtherCost = 0.10;

    /// <summary>The trust map may flag at most this share of each of A1–A3's raw tiles.</summary>
    public const double TrustMaxRawFlags = 0.10;

    /// <summary>The trust map must flag at least this share of each failing path's harmed tiles.</summary>
    public const double TrustMinCatch = 0.80;

    /// <summary>A tile is harmed when the unblended output's PSNR is more than this below the input's (dB).</summary>
    public const double TileHarmedBy = 0.5;

    /// <summary>The levels the trust map's catch rate is read at.</summary>
    public static readonly string[] TrustLevels = ["avg4", "avg8", "avg16"];

    /// <summary>Runs every path, unblended and with every arm, on every image of the plan.</summary>
    /// <param name="plan">FMD pairs (noisy, truth).</param>
    /// <param name="paths">The paths.</param>
    public static List<BlendEntry> Evaluate(IReadOnlyList<FmdDataset.PlannedPair> plan, IReadOnlyList<BlendPath> paths)
    {
        var arms = BlendArm.All;
        var entries = new List<BlendEntry>();
        foreach (var p in plan)
        {
            var noisy = ImageLoader.Load(p.NoisyPath);
            var clean = ImageLoader.Load(p.CleanPath);
            if (noisy.Width != clean.Width || noisy.Height != clean.Height)
                throw new InvalidDataException($"{p.Name}: the image and its ground truth differ in size.");
            string modality = FmdBenchmark.ModalityOf(p.GroupId.Split('/')[0]);
            double inputPsnr = Metrics.Psnr(noisy.Pixels, clean.Pixels, FmdBenchmark.DataRange);
            var inputTiles = TilePsnr(noisy.Pixels, clean, clip: false);
            foreach (var path in paths)
            {
                var result = path.Denoise(noisy);
                var output = result.Output;
                if (output.Width != noisy.Width || output.Height != noisy.Height) throw new InvalidDataException($"{path.Name} changed the size of {p.Name}.");
                string network = path.Routed ? (result.UsedCorrelatedModel ? "structured" : "U-Net") : "single";
                var armPsnr = new double[arms.Count];
                var armNoise = new double[arms.Count];
                var armTiles = new double[arms.Count][];
                for (int a = 0; a < arms.Count; a++)
                {
                    try
                    {
                        var (blended, blend) = PosteriorBlend.BlendFrame(noisy, output, arms[a]);
                        armPsnr[a] = Psnr(blended.Pixels, clean);
                        armNoise[a] = blend.MedianNoiseVariance;
                        armTiles[a] = PosteriorBlend.TileMeans(blend.Weight, noisy.Width, noisy.Height);
                    }
                    catch (ArgumentException) when (arms[a].Noise == BlendNoise.Calibration)
                    {
                        (armPsnr[a], armNoise[a], armTiles[a]) = (double.NaN, double.NaN, []);
                    }
                }
                entries.Add(new BlendEntry(path.Name, p.Name, modality, network, inputPsnr, Psnr(output.Pixels, clean), armPsnr, armNoise,
                    inputTiles, TilePsnr(output.Pixels, clean, clip: true), armTiles));
            }
        }
        return entries;
    }

    /// <summary>
    /// One (path, level) cell with one arm: bar 1 (part A's rule on the blended output) and bar 2 (its cost against the
    /// unblended output: at raw at most <see cref="RawCost"/> on all images and on each network's; elsewhere at most
    /// <see cref="OtherCost"/> where the unblended path passed part A's rule, and nothing to check where it didn't).
    /// </summary>
    /// <param name="level">"raw", "avg2", …</param>
    /// <param name="cell">The cell's entries (one path, one level).</param>
    /// <param name="arm">The arm's index in <see cref="BlendArm.All"/>.</param>
    public static CellReading Read(string level, IReadOnlyList<BlendEntry> cell, int arm)
    {
        int n = cell.Count;
        double input = cell.Average(e => e.InputPsnr), unblended = cell.Average(e => e.UnblendedPsnr), blended = cell.Average(e => e.ArmPsnr[arm]);
        int harmed = cell.Count(e => e.ArmPsnr[arm] - e.InputPsnr < -HarmBenchmark.HarmedBy);
        int unblendedHarmed = cell.Count(e => e.UnblendedPsnr - e.InputPsnr < -HarmBenchmark.HarmedBy);
        bool bar1 = blended - input >= -HarmBenchmark.MeanTolerance - 1e-9 && harmed <= HarmBenchmark.AllowedHarmed(n);
        bool unblendedRule = unblended - input >= -HarmBenchmark.MeanTolerance - 1e-9 && unblendedHarmed <= HarmBenchmark.AllowedHarmed(n);
        bool? bar2;
        if (level == "raw")
            bar2 = blended >= unblended - RawCost - 1e-9
                && cell.GroupBy(e => e.Network).All(g => g.Average(e => e.ArmPsnr[arm]) >= g.Average(e => e.UnblendedPsnr) - RawCost - 1e-9);
        else
            bar2 = unblendedRule ? blended >= unblended - OtherCost - 1e-9 : null;
        return new CellReading(n, input, unblended, blended, harmed, unblendedHarmed, bar1, unblendedRule, bar2);
    }

    /// <summary>
    /// The validation readout and the selection, from validation entries per level: the guard (each arm's median σ²_n per
    /// level must fall at every step from raw to avg16, and N1 must calibrate every frame), every arm's cells, the chosen arm
    /// (most cells passing bars 1 and 2, ties by the higher mean PSNR over the cells), and the trust map's τ with that arm.
    /// </summary>
    /// <param name="seed">The validation seed (for the header).</param>
    /// <param name="perLevel">Validation entries by level, in <see cref="FmdDataset.Levels"/> order.</param>
    /// <param name="chosen">The chosen arm's index.</param>
    /// <param name="tau">The trust map's threshold.</param>
    public static List<string> DescribeValidation(int seed, IReadOnlyList<(string Level, List<BlendEntry> Entries)> perLevel, out int chosen, out double tau)
    {
        var ic = CultureInfo.InvariantCulture;
        var arms = BlendArm.All;
        var lines = new List<string>
        {
            string.Format(ic, "Q3 validation (seed {0}, FMD's validation plan, one frame per FOV and level): 8 arms, FMD's protocol", seed),
            "guard: each arm's median noise variance over every image and path per level (raw, avg2, avg4, avg8, avg16), ratio to raw",
        };
        var excluded = new bool[arms.Count];
        for (int a = 0; a < arms.Count; a++)
        {
            int failed = perLevel.Sum(l => l.Entries.Count(e => double.IsNaN(e.ArmPsnr[a])));
            int total = perLevel.Sum(l => l.Entries.Count);
            var medians = perLevel.Select(l => MedianOf(l.Entries.Where(e => !double.IsNaN(e.ArmMedianNoise[a])).Select(e => e.ArmMedianNoise[a]))).ToArray();
            bool falls = Enumerable.Range(1, medians.Length - 1).All(i => medians[i] < medians[i - 1]);
            excluded[a] = failed > 0 || !falls;
            lines.Add(string.Format(ic, "arm {0,-14} {1}  ratios {2}  falls: {3}  ran on {4}/{5}{6}", arms[a],
                string.Join(" ", medians.Select(m => m.ToString("0.000e+00", ic))), string.Join(" ", medians.Select(m => (m / medians[0]).ToString("0.000", ic))),
                falls ? "yes" : "NO", total - failed, total, excluded[a] ? "  EXCLUDED" : ""));
        }
        lines.Add("cells (path level: blended - input, harmed, bar 1, bar 2): per arm");
        var passed = new int[arms.Count];
        var meanPsnr = new double[arms.Count];
        int cellCount = 0;
        for (int a = 0; a < arms.Count; a++)
        {
            if (excluded[a]) { lines.Add(string.Format(ic, "arm {0}: excluded by the guard", arms[a])); continue; }
            var cellMeans = new List<double>();
            var parts = new List<string>();
            foreach (var (level, entries) in perLevel)
                foreach (var g in entries.GroupBy(e => e.Path))
                {
                    var r = Read(level, g.ToList(), a);
                    bool ok = r.Bar1 && r.Bar2 != false;
                    if (ok) passed[a]++;
                    cellMeans.Add(r.Blended);
                    parts.Add(string.Format(ic, "{0} {1}: {2:+0.00;-0.00;0.00} {3}/{4} {5} {6}", g.Key.Split(' ')[0], level, r.Blended - r.Input,
                        r.Harmed, r.Count, r.Bar1 ? "yes" : "NO", r.Bar2 is { } b2 ? (b2 ? "yes" : "NO") : "n/a"));
                }
            cellCount = cellMeans.Count;
            meanPsnr[a] = cellMeans.Average();
            lines.Add(string.Format(ic, "arm {0}: {1}", arms[a], string.Join("; ", parts)));
            lines.Add(string.Format(ic, "arm {0}: cells passed {1}/{2}, mean PSNR {3:0.0000}", arms[a], passed[a], cellCount, meanPsnr[a]));
        }
        var candidates = Enumerable.Range(0, arms.Count).Where(a => !excluded[a]).ToList();
        if (candidates.Count == 0) throw new InvalidOperationException("The guard excluded every arm.");
        chosen = candidates.OrderByDescending(a => passed[a]).ThenByDescending(a => meanPsnr[a]).First();
        lines.Add(string.Format(ic, "chosen arm: {0} ({1}/{2} cells, mean PSNR {3:0.0000})", arms[chosen], passed[chosen], cellCount, meanPsnr[chosen]));
        var raw = perLevel.Single(l => l.Level == "raw").Entries;
        var perPath = new List<string>();
        tau = double.NegativeInfinity;
        foreach (var g in raw.Where(e => !e.Path.StartsWith("A4", StringComparison.Ordinal)).GroupBy(e => e.Path))
        {
            int arm = chosen;
            double t = TauFor(g.SelectMany(e => e.ArmTileWeight[arm]).ToList());
            perPath.Add(string.Format(ic, "{0} {1:0.0000}", g.Key.Split(' ')[0], t));
            tau = Math.Max(tau, t);
        }
        lines.Add(string.Format(ic, "trust threshold (chosen arm; the smallest tau flagging at most 10% of each of A1-A3's raw validation tiles): tau {0:0.0000} ({1})",
            tau, string.Join(", ", perPath)));
        return lines;
    }

    /// <summary>
    /// The smallest τ at which "w̄ &gt; τ" holds for at most <see cref="TrustMaxRawFlags"/> of the tiles: the
    /// (allowed + 1)-th largest score, so ties never let more through.
    /// </summary>
    /// <param name="scores">The tiles' w̄.</param>
    /// <exception cref="ArgumentException">No tiles.</exception>
    public static double TauFor(IReadOnlyList<double> scores)
    {
        if (scores.Count == 0) throw new ArgumentException("No tiles to choose τ on.");
        var sorted = scores.Order().ToArray();
        int allowed = (int)Math.Floor(TrustMaxRawFlags * sorted.Length);
        return sorted[sorted.Length - allowed - 1];
    }

    /// <summary>
    /// One test level with the chosen arm: per path the means, harmed images, bars 1 and 2, part A's rule without the blend,
    /// the networks' and modalities' means, and the trust map's counts (harmed tiles flagged, at avg4–avg16; tiles flagged,
    /// at raw).
    /// </summary>
    /// <param name="level">The level.</param>
    /// <param name="entries">Its test_mix entries.</param>
    /// <param name="arm">The chosen arm's index.</param>
    /// <param name="tau">The trust map's τ.</param>
    public static List<string> DescribeTest(string level, IReadOnlyList<BlendEntry> entries, int arm, double tau)
    {
        var ic = CultureInfo.InvariantCulture;
        var lines = new List<string>
        {
            string.Format(ic, "Q3 test level {0} (test_mix, FMD's protocol), arm {1}, tau {2:0.0000}", level, BlendArm.All[arm], tau),
            string.Format(ic, "{0,-20} {1,7} {2,9} {3,8} {4,7} {5,7}  {6,-4} {7,-4} {8}", "path", "input", "unblended", "blended", "change", "harmed", "bar1", "bar2", "rule unblended"),
        };
        foreach (var g in entries.GroupBy(e => e.Path))
        {
            var cell = g.ToList();
            var r = Read(level, cell, arm);
            lines.Add(string.Format(ic, "{0,-20} {1,7:0.00} {2,9:0.00} {3,8:0.00} {4,7:+0.00;-0.00;0.00} {5,7}  {6,-4} {7,-4} {8}", g.Key, r.Input, r.Unblended,
                r.Blended, r.Blended - r.Input, $"{r.Harmed}/{r.Count}", r.Bar1 ? "yes" : "NO", r.Bar2 is { } b ? (b ? "yes" : "NO") : "n/a", r.UnblendedRule ? "yes" : "NO"));
            lines.Add("    networks: " + string.Join("; ", cell.GroupBy(e => e.Network).OrderBy(n => n.Key, StringComparer.Ordinal).Select(n =>
                string.Format(ic, "{0} {1}: {2:0.00} -> {3:0.00}", n.Key, n.Count(), n.Average(e => e.UnblendedPsnr), n.Average(e => e.ArmPsnr[arm])))));
            lines.Add("    modalities: " + string.Join("; ", cell.GroupBy(e => e.Modality).OrderBy(n => n.Key, StringComparer.Ordinal).Select(n =>
                string.Format(ic, "{0} {1}: {2:0.00} -> {3:0.00}", n.Key, n.Count(), n.Average(e => e.UnblendedPsnr), n.Average(e => e.ArmPsnr[arm])))));
            if (level == "raw")
            {
                int tiles = cell.Sum(e => e.ArmTileWeight[arm].Length), flagged = cell.Sum(e => e.ArmTileWeight[arm].Count(w => w > tau));
                lines.Add(string.Format(ic, "    trust: raw tiles flagged {0}/{1}", flagged, tiles));
            }
            else if (TrustLevels.Contains(level))
            {
                int harmedTiles = 0, caught = 0;
                foreach (var e in cell)
                    for (int t = 0; t < e.InputTilePsnr.Length; t++)
                        if (e.UnblendedTilePsnr[t] - e.InputTilePsnr[t] < -TileHarmedBy)
                        {
                            harmedTiles++;
                            if (e.ArmTileWeight[arm][t] > tau) caught++;
                        }
                lines.Add(string.Format(ic, "    trust: harmed tiles flagged {0}/{1}", caught, harmedTiles));
            }
        }
        return lines;
    }

    /// <summary>
    /// Post hoc, after Q3's verdict, on validation only (the Q3b note): for one image, the noise variance measured against FMD's
    /// truth and N1's and N2's estimates of it, all in the input's normalized units, and the network the routed default sends
    /// the image to. The truth averages 50 captures and an avgN input shares N of them, so the measured variance is
    /// σ²(1/N − 1/50), not σ²/N: it reads low by σ²/50 at every level.
    /// </summary>
    /// <param name="noisy">The input, original units.</param>
    /// <param name="clean">FMD's truth for it.</param>
    /// <param name="routed">The routed default's result on the input (its output for N1, its routing for the network).</param>
    public static (double Measured, double N1, double N2, string Network) NoiseReadout(GrayImage noisy, GrayImage clean, FrameResult routed)
    {
        var map = Normalization.FromPercentiles(noisy.Pixels);
        var x = Normalization.Apply(noisy, map);
        var truth = Normalization.Apply(clean, map);
        var y = Normalization.Apply(routed.Output, map);
        double ss = 0;
        for (int i = 0; i < x.Length; i++) ss += (x.Pixels[i] - truth.Pixels[i]) * (double)(x.Pixels[i] - truth.Pixels[i]);
        double n1;
        try { n1 = MedianOf(PosteriorBlend.NoiseVariance(noisy, map, x, y, BlendNoise.Calibration).Select(v => (double)v)); }
        catch (ArgumentException) { n1 = double.NaN; }
        double n2 = PosteriorBlend.NoiseVariance(noisy, map, x, y, BlendNoise.Immerkaer)[0];
        return (ss / x.Length, n1, n2, routed.UsedCorrelatedModel ? "structured" : "U-Net");
    }

    /// <summary>
    /// The post-hoc readout's table (Q3b): per level, modality and network, the images, the median measured variance, and the
    /// median ratio of N1's and N2's estimates to it; then each level's median measured variance against raw's.
    /// </summary>
    /// <param name="seed">The validation seed.</param>
    /// <param name="rows">Per image: level, modality and <see cref="NoiseReadout"/>'s values.</param>
    public static List<string> DescribeNoiseReadout(int seed, IReadOnlyList<(string Level, string Modality, double Measured, double N1, double N2, string Network)> rows)
    {
        var ic = CultureInfo.InvariantCulture;
        var lines = new List<string>
        {
            string.Format(ic, "Q3b, post hoc after Q3's verdict (validation only, seed {0}): noise variance measured against FMD's truth (normalized units;", seed),
            "an avgN input shares N of the truth's 50 captures, so this is sigma^2 (1/N - 1/50)) and N1's and N2's estimates over it (medians)",
            string.Format(ic, "{0,-6} {1,-10} {2,-10} {3,6} {4,12} {5,9} {6,9}", "level", "modality", "network", "images", "measured", "N1/meas", "N2/meas"),
        };
        foreach (var level in rows.Select(r => r.Level).Distinct())
            foreach (var g in rows.Where(r => r.Level == level).GroupBy(r => (r.Modality, r.Network)).OrderBy(g => g.Key.Modality, StringComparer.Ordinal).ThenBy(g => g.Key.Network, StringComparer.Ordinal))
                lines.Add(string.Format(ic, "{0,-6} {1,-10} {2,-10} {3,6} {4,12:0.000e+00} {5,9:0.000} {6,9:0.000}", level, g.Key.Modality, g.Key.Network, g.Count(),
                    MedianOf(g.Select(r => r.Measured)), MedianOf(g.Where(r => !double.IsNaN(r.N1)).Select(r => r.N1 / r.Measured)), MedianOf(g.Select(r => r.N2 / r.Measured))));
        double raw = MedianOf(rows.Where(r => r.Level == "raw").Select(r => r.Measured));
        lines.Add("measured variance against raw's (medians; averaging N captures with this truth predicts (1/N - 1/50) / (1 - 1/50)): " +
            string.Join(", ", rows.Select(r => r.Level).Distinct().Select(l =>
            {
                int n = l == "raw" ? 1 : int.Parse(l[3..], ic);
                return string.Format(ic, "{0} {1:0.000} (predicted {2:0.000})", l, MedianOf(rows.Where(r => r.Level == l).Select(r => r.Measured)) / raw, (1.0 / n - 1.0 / 50) / (1 - 1.0 / 50));
            })));
        return lines;
    }

    private static double Psnr(float[] output, GrayImage clean)
    {
        var clipped = new float[output.Length];
        for (int i = 0; i < clipped.Length; i++) clipped[i] = (float)Math.Clamp(output[i], 0, FmdBenchmark.DataRange);
        return Metrics.Psnr(clipped, clean.Pixels, FmdBenchmark.DataRange);
    }

    private static double[] TilePsnr(float[] image, GrayImage clean, bool clip)
    {
        var result = new List<double>();
        int w = clean.Width;
        foreach (var (x0, y0, tw, th) in PosteriorBlend.Tiles(clean.Width, clean.Height))
        {
            var a = new float[tw * th];
            var b = new float[tw * th];
            for (int yy = 0; yy < th; yy++)
                for (int xx = 0; xx < tw; xx++)
                {
                    float v = image[(y0 + yy) * w + x0 + xx];
                    a[yy * tw + xx] = clip ? Math.Clamp(v, 0, (float)FmdBenchmark.DataRange) : v;
                    b[yy * tw + xx] = clean.Pixels[(y0 + yy) * w + x0 + xx];
                }
            result.Add(Metrics.Psnr(a, b, FmdBenchmark.DataRange));
        }
        return result.ToArray();
    }

    private static double MedianOf(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length == 0) return double.NaN;
        int m = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[m] : 0.5 * (sorted[m - 1] + sorted[m]);
    }
}

/// <summary>One (path, level) cell with one arm (<see cref="BlendBenchmark.Read"/>).</summary>
/// <param name="Count">Images.</param>
/// <param name="Input">Mean PSNR of the untouched inputs.</param>
/// <param name="Unblended">Mean PSNR of the path's outputs.</param>
/// <param name="Blended">Mean PSNR with the arm.</param>
/// <param name="Harmed">Images the blended output harms by more than 0.5 dB.</param>
/// <param name="UnblendedHarmed">Images the unblended output harms by more than 0.5 dB.</param>
/// <param name="Bar1">Part A's rule holds for the blended output.</param>
/// <param name="UnblendedRule">Part A's rule holds for the unblended output.</param>
/// <param name="Bar2">The cost bar (null where it doesn't apply: a level other than raw where the unblended path failed).</param>
public sealed record CellReading(int Count, double Input, double Unblended, double Blended, int Harmed, int UnblendedHarmed,
    bool Bar1, bool UnblendedRule, bool? Bar2);
