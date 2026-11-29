using System.Globalization;
using DoraBio.Core.Data;
using DoraBio.Core.IO;

namespace DoraBio.Core;

/// <summary>A method <see cref="PairBenchmark"/> scores: raw-unit capture in, raw-unit output out (the protocol clips it).</summary>
/// <param name="Name">The method's name in the table.</param>
/// <param name="Apply">Denoises one capture.</param>
/// <param name="Routes">For a routed pair of networks: true when this capture goes to the correlated-noise network.</param>
public sealed record PairMethod(string Name, Func<GrayImage, GrayImage> Apply, Func<GrayImage, bool>? Routes = null);

/// <summary>One pair of captures: where it came from and what the guards measured.</summary>
/// <param name="Category">FMD category, e.g. "Confocal_FISH".</param>
/// <param name="First">Index of capture A in file-name order.</param>
/// <param name="Second">Index of capture B.</param>
/// <param name="Shift">The shift between A and B.</param>
/// <param name="BrightnessRatio">mean(B) / mean(A).</param>
/// <param name="Estimates">Each method's two-capture estimate, in method order.</param>
/// <param name="TrueMse">Each method's error against the other captures' mean, its own noise removed, in method order.</param>
/// <param name="Differences">Every pair of methods (i &lt; j), in order.</param>
/// <param name="Routed">Methods whose routing sent A to the correlated-noise network.</param>
public sealed record PairEvalPair(string Category, int First, int Second, CaptureShift Shift, double BrightnessRatio,
    IReadOnlyList<PairEstimate> Estimates, IReadOnlyList<double> TrueMse, IReadOnlyList<PairDifference> Differences,
    IReadOnlyList<string> Routed);

/// <summary>
/// The two-capture check against ground truth on FMD (brick 43, pre-registered in PATHWAY.md): FOV 19 (the test FOV,
/// never trained on) of each category, raw captures in file-name order, paired (0, 1), (2, 3) … For each pair the truth
/// is the mean T of the other captures (48 of FMD's 50), and a method's true MSE is mean((f(A) − T)²) minus T's own noise,
/// the mean over pixels of the other captures' variance divided by their number. FMD's protocol throughout: methods see
/// each capture in its original 8-bit units (normalizing by its own percentiles inside), outputs are clipped to 0–255,
/// PSNR is on 255. Deterministic, so a recorded result can be re-checked exactly (bricks.sh gate 43).
/// </summary>
public static class PairBenchmark
{
    /// <summary>Pairs per category: (0, 1) … (8, 9).</summary>
    public const int DefaultPairs = 5;

    /// <summary>Orderings whose true gap is at least this (dB) count for rule (a).</summary>
    public const double GapCounted = 0.2;

    /// <summary>No ordering whose true gap is at least this (dB) may come out reversed: rule (b).</summary>
    public const double GapNeverReversed = 0.5;

    /// <summary>Rule (a): at least this share of the counted orderings in the true order.</summary>
    public const double MinimumInOrder = 0.98;

    /// <summary>Rule (c): at most this share of the orderings called clear may be reversed.</summary>
    public const double MaximumClearReversed = 0.02;

    /// <summary>Scores every method on every pair of every category's FOV 19 raw captures.</summary>
    /// <param name="root">The FMD root (holding the category folders).</param>
    /// <param name="methods">The methods, in table order (the first is usually raw).</param>
    /// <param name="pairs">Pairs per category.</param>
    /// <exception cref="InvalidDataException">No category, or a FOV with too few captures.</exception>
    public static List<PairEvalPair> Run(string root, IReadOnlyList<PairMethod> methods, int pairs = DefaultPairs)
    {
        var categories = Directory.Exists(root)
            ? Directory.GetDirectories(root).Where(FmdDataset.IsCategory).OrderBy(d => Path.GetFileName(d), StringComparer.Ordinal).ToList()
            : [];
        if (categories.Count == 0) throw new InvalidDataException($"No FMD category folders under {root}.");
        var result = new List<PairEvalPair>();
        foreach (string category in categories)
        {
            string fov = Path.Combine(category, "raw", FmdDataset.TestFov.ToString(CultureInfo.InvariantCulture));
            var files = Directory.Exists(fov)
                ? Directory.GetFiles(fov).Where(ImageLoader.IsSupported).OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal).ToList()
                : [];
            if (files.Count < 2 * pairs + 3)
                throw new InvalidDataException($"{fov}: {files.Count} captures; {pairs} pairs need at least {2 * pairs + 3}.");
            var captures = files.Select(ImageLoader.Load).ToList();
            int n = captures.Count, length = captures[0].Length;
            var sum = new double[length];
            var sumSquares = new double[length];
            foreach (var c in captures)
            {
                if (c.Width != captures[0].Width || c.Height != captures[0].Height)
                    throw new InvalidDataException($"{fov}: captures differ in size.");
                for (int i = 0; i < length; i++) { sum[i] += c.Pixels[i]; sumSquares[i] += (double)c.Pixels[i] * c.Pixels[i]; }
            }
            for (int k = 0; k < pairs; k++)
            {
                var a = captures[2 * k];
                var b = captures[2 * k + 1];
                // The truth: the other n − 2 captures' mean, and its own noise (their per-pixel variance / (n − 2)).
                int others = n - 2;
                var truth = new double[length];
                double truthNoise = 0;
                for (int i = 0; i < length; i++)
                {
                    double s = sum[i] - a.Pixels[i] - b.Pixels[i];
                    double ss = sumSquares[i] - (double)a.Pixels[i] * a.Pixels[i] - (double)b.Pixels[i] * b.Pixels[i];
                    double mean = s / others;
                    truth[i] = mean;
                    truthNoise += Math.Max(0, (ss - others * mean * mean) / (others - 1));
                }
                truthNoise /= (double)length * others;

                var outputs = methods.Select(m => (m.Name, Clip(m.Apply(a)))).ToList();
                var check = PairCheck.Check(a, b, outputs);
                var trueMse = outputs.Select(o =>
                {
                    double acc = 0;
                    for (int i = 0; i < length; i++) { double e = o.Item2.Pixels[i] - truth[i]; acc += e * e; }
                    return acc / length - truthNoise;
                }).ToList();
                var routed = methods.Where(m => m.Routes?.Invoke(a) == true).Select(m => m.Name).ToList();
                result.Add(new PairEvalPair(Path.GetFileName(category), 2 * k, 2 * k + 1, check.Shift, check.BrightnessRatio,
                    check.Estimates, trueMse, check.Differences, routed));
            }
        }
        return result;
    }

    /// <summary>
    /// The recorded table: each method's PSNR from the estimate and from the truth (of the mean MSE over pairs), the three
    /// pre-registered rules with their counts, the secondary coverage by modality, the guards' readings, and the verdict.
    /// </summary>
    /// <param name="pairs">What <see cref="Run"/> returned.</param>
    public static List<string> Describe(IReadOnlyList<PairEvalPair> pairs)
    {
        var ic = CultureInfo.InvariantCulture;
        var names = pairs[0].Estimates.Select(e => e.Method).ToList();
        int categories = pairs.Select(p => p.Category).Distinct().Count();
        int perCategory = pairs.Count / categories;
        var lines = new List<string>
        {
            $"pair-eval: FMD FOV {FmdDataset.TestFov}, raw captures paired (0, 1) … ({2 * perCategory - 2}, {2 * perCategory - 1}) in {categories} categories ({pairs.Count} pairs), {names.Count} methods, 8-bit scale",
            "PSNR (dB) of the mean MSE over pairs, estimated from the second capture and true from the other captures' mean",
            $"{"method",-12} {"est. PSNR",9} {"true PSNR",9}  {"within 2 SE",11}",
        };
        for (int m = 0; m < names.Count; m++)
        {
            double est = pairs.Average(p => p.Estimates[m].Mse), truth = pairs.Average(p => p.TrueMse[m]);
            int within = pairs.Count(p => Math.Abs(p.Estimates[m].Mse - p.TrueMse[m]) <= 2 * p.Estimates[m].StandardError);
            lines.Add(string.Format(ic, "{0,-12} {1,9:0.00} {2,9:0.00}  {3,11}", names[m],
                Metrics.PsnrFromMse(est, FmdBenchmark.DataRange), Metrics.PsnrFromMse(truth, FmdBenchmark.DataRange), $"{within}/{pairs.Count}"));
        }

        int counted = 0, inOrder = 0, bigReversed = 0, clear = 0, clearReversed = 0;
        foreach (var p in pairs)
            foreach (var d in p.Differences)
            {
                int i = names.IndexOf(d.First), j = names.IndexOf(d.Second);
                double ti = p.TrueMse[i], tj = p.TrueMse[j];
                double gap = Math.Abs(10 * Math.Log10(Math.Max(ti, 1e-12) / Math.Max(tj, 1e-12)));
                bool reversed = Math.Sign(d.MseDifference) != Math.Sign(ti - tj);
                if (gap >= GapCounted) { counted++; if (!reversed) inOrder++; }
                if (gap >= GapNeverReversed && reversed) bigReversed++;
                if (d.Clear) { clear++; if (reversed) clearReversed++; }
            }
        bool a = counted > 0 && inOrder >= MinimumInOrder * counted, b = bigReversed == 0, c = clearReversed <= MaximumClearReversed * clear;
        lines.Add(string.Format(ic, "(a) orderings with a true gap of {0} dB or more: {1}; in the true order: {2} ({3:0.0}%); needs {4:0}%: {5}",
            GapCounted, counted, inOrder, 100.0 * inOrder / Math.Max(1, counted), 100 * MinimumInOrder, a ? "pass" : "FAIL"));
        lines.Add(string.Format(ic, "(b) orderings with a true gap of {0} dB or more reversed: {1}; needs none: {2}",
            GapNeverReversed, bigReversed, b ? "pass" : "FAIL"));
        lines.Add(string.Format(ic, "(c) orderings called clear (|z| ≥ {0}): {1}; reversed: {2} ({3:0.0}%); needs {4:0}% or fewer: {5}",
            PairCheck.ClearZ, clear, clearReversed, 100.0 * clearReversed / Math.Max(1, clear), 100 * MaximumClearReversed, c ? "pass" : "FAIL"));

        int entries = 0, covered = 0;
        var byModality = new List<string>();
        foreach (var group in pairs.GroupBy(p => FmdBenchmark.ModalityOf(p.Category)))
        {
            int e = 0, w = 0;
            foreach (var p in group)
                for (int m = 0; m < names.Count; m++, e++)
                    if (Math.Abs(p.Estimates[m].Mse - p.TrueMse[m]) <= 2 * p.Estimates[m].StandardError) w++;
            entries += e; covered += w;
            byModality.Add(string.Format(ic, "{0} {1:0.0}%", group.Key, 100.0 * w / e));
        }
        lines.Add(string.Format(ic, "secondary: |estimate − truth| ≤ 2 SE for {0} of {1} entries ({2:0.0}%; {3}); 90% hoped for",
            covered, entries, 100.0 * covered / entries, string.Join(", ", byModality)));
        var worst = pairs.MaxBy(p => p.Shift.Length)!;
        lines.Add(string.Format(ic, "shift between the captures: largest {0:0.00} px ({1} ({2}, {3})); pairs at {4} px or more: {5}; at {6} px or more: {7}",
            worst.Shift.Length, worst.Category, worst.First, worst.Second, PairCheck.ShiftNote, pairs.Count(p => p.Shift.Length >= PairCheck.ShiftNote),
            PairCheck.ShiftWarning, pairs.Count(p => p.Shift.Length >= PairCheck.ShiftWarning)));
        lines.Add(string.Format(ic, "brightness ratio: {0:0.000}–{1:0.000}; pairs off by {2:0}% or more: {3}",
            pairs.Min(p => p.BrightnessRatio), pairs.Max(p => p.BrightnessRatio), 100 * PairCheck.BrightnessWarning,
            pairs.Count(p => Math.Abs(p.BrightnessRatio - 1) >= PairCheck.BrightnessWarning)));
        foreach (string routed in names.Where(n => pairs.Any(p => p.Routed.Contains(n))))
            lines.Add($"{routed}: {pairs.Count(p => p.Routed.Contains(routed))} of {pairs.Count} first captures routed to the correlated-noise network");
        lines.Add($"verdict: {(a && b && c ? "passed" : "failed")} (pre-registered in PATHWAY.md, brick 43)");
        return lines;
    }

    /// <summary>One line per pair: shift, brightness ratio, then each method's estimated and true PSNR.</summary>
    /// <param name="pairs">What <see cref="Run"/> returned.</param>
    public static IEnumerable<string> DescribePairs(IReadOnlyList<PairEvalPair> pairs) => pairs.Select(p =>
        string.Format(CultureInfo.InvariantCulture, "  {0,-17} ({1}, {2}) shift {3:0.00} px, ratio {4:0.000}: {5}", p.Category, p.First, p.Second,
            p.Shift.Length, p.BrightnessRatio, string.Join("  ", p.Estimates.Select((e, m) => string.Format(CultureInfo.InvariantCulture,
                "{0} {1:0.00}/{2:0.00}", e.Method, Metrics.PsnrFromMse(e.Mse, FmdBenchmark.DataRange), Metrics.PsnrFromMse(p.TrueMse[m], FmdBenchmark.DataRange))))));

    private static GrayImage Clip(GrayImage output)
    {
        var clipped = new GrayImage(output.Width, output.Height);
        for (int i = 0; i < clipped.Length; i++) clipped.Pixels[i] = (float)Math.Clamp(output.Pixels[i], 0, FmdBenchmark.DataRange);
        return clipped;
    }
}
