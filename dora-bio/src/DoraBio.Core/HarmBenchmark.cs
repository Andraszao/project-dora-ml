using System.Globalization;
using DoraBio.Core.Data;
using DoraBio.Core.IO;

namespace DoraBio.Core;

/// <summary>A way of denoising that pilot users run (<see cref="HarmBenchmark"/>): a raw-unit image in, a raw-unit image out.</summary>
/// <param name="Name">The path's name in the table, e.g. "A1 bundled".</param>
/// <param name="Denoise">Denoises one image; the protocol clips the result to the 8-bit range.</param>
public sealed record HarmPath(string Name, Func<GrayImage, GrayImage> Denoise);

/// <summary>One image through one path.</summary>
/// <param name="Path">The path's name.</param>
/// <param name="Image">The image's name, e.g. "test_mix/avg8/Confocal_FISH_1.png".</param>
/// <param name="Modality">"Confocal", "TwoPhoton" or "WideField".</param>
/// <param name="InputPsnr">PSNR of the untouched input against ground truth (8-bit scale).</param>
/// <param name="OutputPsnr">PSNR of the path's output against ground truth.</param>
/// <param name="InputBrightness">mean(input) / mean(truth) − 1.</param>
/// <param name="OutputBrightness">mean(output) / mean(truth) − 1.</param>
/// <param name="Sigma">The input's noise σ as the app and report show it (<see cref="HarmBenchmark.NoiseSigma"/>).</param>
public sealed record HarmEntry(string Path, string Image, string Modality, double InputPsnr, double OutputPsnr,
    double InputBrightness, double OutputBrightness, double Sigma)
{
    /// <summary>PSNR(output) − PSNR(input): negative when the path made the image worse.</summary>
    public double Change => OutputPsnr - InputPsnr;
}

/// <summary>
/// Brick 44, part A (pre-registered in PATHWAY.md): does DORA make cleaner images worse? Each path denoises FMD images at
/// one noise level with FMD's protocol (8-bit units, outputs clipped to 0–255, PSNR on 255), and each image's change
/// against the untouched input and its brightness error against the truth are recorded. A path does no harm at a level
/// when its mean PSNR is at least the input's − <see cref="MeanTolerance"/> dB and at most 5 of every 48 images are harmed
/// by more than <see cref="HarmedBy"/> dB. The clean-input warning fires below a noise σ chosen on validation only
/// (<see cref="ChooseWarningThreshold"/>).
/// </summary>
public static class HarmBenchmark
{
    /// <summary>A path's mean may fall at most this far below the untouched input's (dB).</summary>
    public const double MeanTolerance = 0.1;

    /// <summary>An image counts as harmed when the path lowers its PSNR by more than this (dB).</summary>
    public const double HarmedBy = 0.5;

    /// <summary>The brightness rule's tolerance: |mean(output) / mean(truth) − 1| at most this.</summary>
    public const double BrightnessTolerance = 0.02;

    /// <summary>The warning may fire on at most this share of validation raw images (where denoising helps).</summary>
    public const double WarningMaxFireRate = 0.10;

    /// <summary>The warning must catch at least this share of the images a failing path harms (test bar).</summary>
    public const double WarningMinRecall = 0.80;

    /// <summary>How many harmed images the rule allows among <paramref name="count"/>: 5 of every 48, rounded down.</summary>
    public static int AllowedHarmed(int count) => count * 5 / 48;

    /// <summary>How many images must keep their brightness among <paramref name="count"/>: 46 of every 48, rounded up.</summary>
    public static int RequiredWithinBrightness(int count) => (count * 46 + 47) / 48;

    /// <summary>
    /// The noise σ the app and the report show: Immerkær's estimate on the image normalized by its own 0.1/99.9 percentiles.
    /// </summary>
    /// <param name="raw">The image in its original units.</param>
    public static double NoiseSigma(GrayImage raw) => Metrics.EstimateNoiseSigma(Normalization.Apply(raw, Normalization.FromPercentiles(raw.Pixels)));

    /// <summary>Runs every path on every image of the plan.</summary>
    /// <param name="plan">FMD pairs (noisy, ground truth), e.g. one test_mix level.</param>
    /// <param name="paths">The paths, in table order.</param>
    public static List<HarmEntry> Evaluate(IReadOnlyList<FmdDataset.PlannedPair> plan, IReadOnlyList<HarmPath> paths)
    {
        var entries = new List<HarmEntry>();
        foreach (var p in plan)
        {
            var noisy = ImageLoader.Load(p.NoisyPath);
            var clean = ImageLoader.Load(p.CleanPath);
            if (noisy.Width != clean.Width || noisy.Height != clean.Height)
                throw new InvalidDataException($"{p.Name}: the image and its ground truth differ in size.");
            double truthMean = Mean(clean.Pixels);
            double inputPsnr = Metrics.Psnr(noisy.Pixels, clean.Pixels, FmdBenchmark.DataRange);
            double inputBrightness = Mean(noisy.Pixels) / truthMean - 1;
            double sigma = NoiseSigma(noisy);
            string modality = FmdBenchmark.ModalityOf(p.GroupId.Split('/')[0]);
            foreach (var path in paths)
            {
                var output = path.Denoise(noisy);
                if (output.Width != noisy.Width || output.Height != noisy.Height)
                    throw new InvalidDataException($"{path.Name} changed the size of {p.Name}.");
                var clipped = new float[output.Length];
                for (int i = 0; i < clipped.Length; i++) clipped[i] = (float)Math.Clamp(output.Pixels[i], 0, FmdBenchmark.DataRange);
                entries.Add(new HarmEntry(path.Name, p.Name, modality, inputPsnr, Metrics.Psnr(clipped, clean.Pixels, FmdBenchmark.DataRange),
                    inputBrightness, Mean(clipped) / truthMean - 1, sigma));
            }
        }
        return entries;
    }

    /// <summary>
    /// The warning's threshold, from validation only: the largest τ at which "σ &lt; τ" holds for at most
    /// <see cref="WarningMaxFireRate"/> of the raw images (on raw images denoising helps, so a warning there is a false alarm).
    /// </summary>
    /// <param name="rawSigmas">The noise σ of every validation raw image.</param>
    /// <exception cref="ArgumentException">No images.</exception>
    public static double ChooseWarningThreshold(IReadOnlyList<double> rawSigmas)
    {
        if (rawSigmas.Count == 0) throw new ArgumentException("No validation raw images to choose the threshold on.");
        var sorted = rawSigmas.Order().ToArray();
        int allowed = (int)Math.Floor(WarningMaxFireRate * sorted.Length);
        // "σ < τ" fires on the images below τ: τ = the (allowed+1)-th smallest σ fires on exactly `allowed` of them
        // (ties included in the count, so a tie never lets more through).
        double tau = sorted[allowed];
        while (sorted.Count(s => s < tau) > allowed) tau = sorted.Where(s => s < tau).Max();
        return tau;
    }

    /// <summary>Whether the clean-input warning fires on an image of noise σ <paramref name="sigma"/> at threshold τ.</summary>
    /// <param name="sigma">The image's noise σ (<see cref="NoiseSigma"/>).</param>
    /// <param name="threshold">τ.</param>
    public static bool WarningFires(double sigma, double threshold) => sigma < threshold;

    /// <summary>
    /// One level's table: per path, the mean PSNR against the input's, the harmed images, the rule's verdict, the brightness
    /// rule, and (with a threshold) how many of the harmed images the warning catches; then the warning's fire rate.
    /// </summary>
    /// <param name="level">The noise level, e.g. "avg8".</param>
    /// <param name="entries">What <see cref="Evaluate"/> returned for that level.</param>
    /// <param name="threshold">The warning's τ, or null before one is chosen.</param>
    public static List<string> Describe(string level, IReadOnlyList<HarmEntry> entries, double? threshold)
    {
        var ic = CultureInfo.InvariantCulture;
        var paths = entries.Select(e => e.Path).Distinct().ToList();
        var images = entries.Where(e => e.Path == paths[0]).ToList();
        int n = images.Count;
        var lines = new List<string>
        {
            string.Format(ic, "level {0}: {1} images, FMD protocol (8-bit, outputs clipped to 0–255); untouched input {2:0.00} dB, brightness within ±2% on {3}/{1}",
                level, n, images.Average(e => e.InputPsnr), images.Count(e => Math.Abs(e.InputBrightness) <= BrightnessTolerance)),
            string.Format(ic, "{0,-20} {1,8} {2,8} {3,9}  {4,-10} {5,-14} {6}", "path", "PSNR", "change", "harmed", "no harm", "brightness", threshold is null ? "" : "warned/harmed"),
        };
        foreach (string path in paths)
        {
            var mine = entries.Where(e => e.Path == path).ToList();
            double mean = mine.Average(e => e.OutputPsnr), change = mean - mine.Average(e => e.InputPsnr);
            var harmed = mine.Where(e => e.Change < -HarmedBy).ToList();
            bool noHarm = change >= -MeanTolerance && harmed.Count <= AllowedHarmed(n);
            int within = mine.Count(e => Math.Abs(e.OutputBrightness) <= BrightnessTolerance);
            bool keeps = within >= RequiredWithinBrightness(n);
            var worst = mine.MaxBy(e => Math.Abs(e.OutputBrightness))!;
            string warned = threshold is { } t ? $"{harmed.Count(e => WarningFires(e.Sigma, t))}/{harmed.Count}" : "";
            lines.Add(string.Format(ic, "{0,-20} {1,8:0.00} {2,8:+0.00;-0.00;0.00} {3,9}  {4,-10} {5,-14} {6}", path, mean, change,
                $"{harmed.Count}/{n}", noHarm ? "yes" : "NO", $"{within}/{n} {(keeps ? "ok" : "off")}", warned));
            lines.Add(string.Format(ic, "    worst brightness error {0:+0.0;-0.0;0.0}% ({1})", 100 * worst.OutputBrightness, worst.Image));
        }
        if (threshold is { } tau)
            lines.Add(string.Format(ic, "clean-input warning (σ < {0:0.00000}): fires on {1}/{2} images at this level", tau,
                images.Count(e => WarningFires(e.Sigma, tau)), n));
        return lines;
    }

    private static double Mean(ReadOnlySpan<float> values)
    {
        double sum = 0;
        foreach (float v in values) sum += v;
        return sum / values.Length;
    }
}
