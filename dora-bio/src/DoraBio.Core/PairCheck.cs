using System.Globalization;
using DoraBio.Core.Data;

namespace DoraBio.Core;

/// <summary>
/// One method's error, estimated from two captures of the same still field without any ground truth
/// (see <see cref="PairCheck"/>).
/// </summary>
/// <param name="Method">The method's name, e.g. "raw", "bilateral" or "DORA".</param>
/// <param name="Mse">Estimated mean squared error against the noise-free field, in the images' units squared. It can come
/// out slightly negative for a method whose error is within the estimate's scatter of zero.</param>
/// <param name="StandardError">Standard error of <paramref name="Mse"/>, from 16 interleaved sub-lattices.</param>
public sealed record PairEstimate(string Method, double Mse, double StandardError)
{
    /// <summary>True when the estimate is within 2 standard errors of zero: only a lower bound on the PSNR is supported.</summary>
    public bool NearFloor => Mse - 2 * StandardError <= 0;

    /// <summary>The PSNR the estimate implies (+∞ for an estimate at or below zero).</summary>
    /// <param name="dataRange">The intensity range PSNR is quoted on.</param>
    public double Psnr(double dataRange) => Metrics.PsnrFromMse(Mse, dataRange);

    /// <summary>The PSNR the estimate is at least, at 2 standard errors: PSNR(MSE + 2 SE).</summary>
    /// <param name="dataRange">The intensity range PSNR is quoted on.</param>
    public double PsnrLowerBound(double dataRange) => Metrics.PsnrFromMse(Mse + 2 * StandardError, dataRange);
}

/// <summary>
/// Two methods compared on the same captures: the paired difference of their squared errors against the second capture.
/// For close methods the second capture's noise and the scene's structure cancel out of it, so its error bar is a fraction
/// of the two estimates' combined; for very different ones (raw against a smoother) their errors can be anti-correlated
/// and the paired bar is the wider, honest one.
/// </summary>
/// <param name="First">The first method's name.</param>
/// <param name="Second">The second method's name.</param>
/// <param name="MseDifference">MSE(first) − MSE(second): positive when the second method has the lower error.</param>
/// <param name="StandardError">Standard error of the difference, from the same 16 sub-lattices (paired).</param>
public sealed record PairDifference(string First, string Second, double MseDifference, double StandardError)
{
    /// <summary>The difference in standard errors (0 when both outputs are identical).</summary>
    public double Z => StandardError > 0 ? MseDifference / StandardError : 0;

    /// <summary>True when the ordering is clear: |z| ≥ <see cref="PairCheck.ClearZ"/>.</summary>
    public bool Clear => Math.Abs(Z) >= PairCheck.ClearZ;

    /// <summary>The method with the lower estimated error.</summary>
    public string Better => MseDifference > 0 ? Second : First;

    /// <summary>The method with the higher estimated error.</summary>
    public string Worse => MseDifference > 0 ? First : Second;
}

/// <summary>How far the second capture's content sits from the first's, in pixels (content at x in the first is at x + X in the second).</summary>
/// <param name="X">Horizontal shift in pixels (positive: to the right).</param>
/// <param name="Y">Vertical shift in pixels (positive: down).</param>
/// <param name="AtSearchEdge">True when the correlation peak sits on the edge of the search window: the true shift may be larger.</param>
public sealed record CaptureShift(double X, double Y, bool AtSearchEdge)
{
    /// <summary>The shift's length in pixels.</summary>
    public double Length => Math.Sqrt(X * X + Y * Y);
}

/// <summary>Everything <see cref="PairCheck.Check"/> found for one pair of captures.</summary>
/// <param name="Width">Image width in pixels.</param>
/// <param name="Height">Image height in pixels.</param>
/// <param name="Shift">The shift between the captures.</param>
/// <param name="BrightnessRatio">mean(second) / mean(first); NaN when the first capture's mean is not positive.</param>
/// <param name="CaptureNoiseMse">MSE(first, second) / 2: one capture's noise variance, averaged over pixels.</param>
/// <param name="Estimates">Each method's estimated error, in the order given.</param>
/// <param name="Differences">Every pair of methods, in the order given (first, second).</param>
/// <param name="Warnings">Guards that fired: shift, brightness, correlated noise.</param>
public sealed record PairCheckResult(int Width, int Height, CaptureShift Shift, double BrightnessRatio, double CaptureNoiseMse,
    IReadOnlyList<PairEstimate> Estimates, IReadOnlyList<PairDifference> Differences, IReadOnlyList<string> Warnings);

/// <summary>
/// Checks denoising results without ground truth (brick 43), from two noisy captures A and B of one still field whose
/// noise is independent between captures and equal in size.
///
/// For any method f applied to A, E[(f(A) − B)²] = E[(f(A) − s)²] + E[(B − s)²] per pixel, s the noise-free field, because
/// B's noise has mean zero given the field and is independent of A (Poisson noise included). So MSE(f(A), B) is the true
/// error plus B's noise variance, and MSE(A, B) / 2 estimates that variance: the estimate is
/// MSE(f(A), B) − MSE(A, B) / 2. Raw (f = identity) comes out at the capture noise itself.
///
/// Error bars: pixels are split into 16 interleaved sub-lattices (every 4th pixel in x and y, so each samples the whole
/// field), and the standard error is the standard deviation of the 16 sub-lattice means over 4. Contiguous blocks would
/// overstate it 2–10× on synthetic captures, because the field's structure varies from block to block. Two methods are
/// compared by the paired per-pixel difference (f₁(A) − B)² − (f₂(A) − B)² on the same sub-lattices: B's noise and the
/// field's structure cancel, so close methods can still be told apart.
///
/// Guards: a shift between the captures biases the ranking toward smoother outputs (synthetic: about 0.3 dB at 0.5 px,
/// orderings reversed from 1 px), so the shift is measured from the cross-correlation of both captures smoothed by
/// σ = 1 px over ±<see cref="ShiftSearchRadius"/> px, with a parabolic sub-pixel peak: a note from
/// <see cref="ShiftNote"/> px, a warning from <see cref="ShiftWarning"/> px, refused when the peak sits on the search's
/// edge. A brightness change (bleaching, lamp drift) breaks the shared field and is warned from
/// <see cref="BrightnessWarning"/>. The same capture twice is refused. All limits were fixed on synthetic captures before
/// the check was measured on FMD (PATHWAY.md, brick 43).
/// </summary>
public static class PairCheck
{
    /// <summary>Sub-lattice spacing: every 4th pixel in x and y, so 16 sub-lattices.</summary>
    public const int LatticeStep = 4;

    /// <summary>The shift search covers ±8 px in x and y.</summary>
    public const int ShiftSearchRadius = 8;

    /// <summary>A shift of this many pixels or more is noted.</summary>
    public const double ShiftNote = 0.2;

    /// <summary>A shift of this many pixels or more is a warning: the ranking is biased toward smoother results.</summary>
    public const double ShiftWarning = 0.5;

    /// <summary>A brightness ratio this far from 1 or more is a warning.</summary>
    public const double BrightnessWarning = 0.02;

    /// <summary>An ordering is clear at |z| of this or more.</summary>
    public const double ClearZ = 2;

    /// <summary>The smallest image the check accepts, per side.</summary>
    public const int MinimumSize = 32;

    /// <summary>The shift search uses at most this central square, per side, to stay fast on large images.</summary>
    private const int ShiftCrop = 1024;

    private const int Lattices = LatticeStep * LatticeStep;

    /// <summary>
    /// The outcome of the check's pre-registered test on FMD (brick 43, docs/RESULTS.md), printed first in every result. It
    /// failed, so, as pre-registered, the CLI says so and the app doesn't offer the check. Gate 43 keeps this line in step
    /// with the recorded verdict.
    /// </summary>
    public const string ValidationNotice =
        "NOTE: this check failed its pre-registered test on FMD (brick 43, docs/RESULTS.md): on real repeated captures that bleach or " +
        "drift it reversed 28 of 1221 orderings with a true gap of 0.2 dB or more, 11 of them by 0.5 dB or more. Treat it as a hint, " +
        "never a verdict, and heed every warning below.";

    /// <summary>
    /// What the printed result always says about the estimate's assumptions (the owner's two caveats, 2026-11-28).
    /// </summary>
    public static IReadOnlyList<string> Caveats { get; } =
    [
        "fixed-pattern noise shared by both captures (hot pixels, column offsets) counts as signal here: removing it scores as an error",
        "noise correlated between neighbouring pixels (often widefield) makes neighbouring sub-lattices less independent, so the error bars can come out too small",
    ];

    /// <summary>
    /// Runs the check: the guards, then every method's estimate and every pairwise comparison.
    /// </summary>
    /// <param name="first">Capture A, the one the methods were applied to, in its original units.</param>
    /// <param name="second">Capture B of the same field, the reference, in the same units.</param>
    /// <param name="outputs">Each method's output for <paramref name="first"/>, in the same units. Include the raw capture
    /// itself as a method to see the noise level.</param>
    /// <param name="noise">The noise check on <paramref name="first"/>, if run: correlated noise adds a warning.</param>
    /// <exception cref="ArgumentException">Sizes differ, an image is too small, or no outputs are given.</exception>
    /// <exception cref="InvalidDataException">The captures are identical, or shifted past the search's edge.</exception>
    public static PairCheckResult Check(GrayImage first, GrayImage second, IReadOnlyList<(string Method, GrayImage Output)> outputs,
        NoiseDiagnosis? noise = null)
    {
        RequireSameSize(first, second, "the second capture");
        if (first.Width < MinimumSize || first.Height < MinimumSize)
            throw new ArgumentException($"The captures are {first.Width}×{first.Height}; the two-capture check needs at least {MinimumSize}×{MinimumSize} pixels.");
        if (outputs.Count == 0) throw new ArgumentException("Give at least one method's output to check.");
        foreach (var (method, output) in outputs) RequireSameSize(first, output, $"{method}'s output");

        double noiseMse = Metrics.Mse(first.Pixels, second.Pixels) / 2;
        double meanSquare = 0;
        foreach (float v in first.Pixels) meanSquare += (double)v * v;
        meanSquare /= first.Length;
        if (noiseMse <= 1e-12 * (meanSquare + 1e-30))
            throw new InvalidDataException("The two captures are identical: the check needs two separate exposures of the same field.");

        var shift = EstimateShift(first, second);
        if (shift.AtSearchEdge)
            throw new InvalidDataException(
                $"The captures are shifted by about {ShiftSearchRadius} px or more (the search's edge): register them first " +
                "(for example with Fiji's StackReg or Correct 3D Drift), then check again.");
        double meanFirst = Mean(first);
        double ratio = meanFirst > 0 ? Mean(second) / meanFirst : double.NaN;   // undefined for background-subtracted data

        var warnings = new List<string>();
        string shiftText = FormattableString.Invariant($"{shift.Length:0.00} px (x {shift.X:+0.00;-0.00;0.00}, y {shift.Y:+0.00;-0.00;0.00})");
        if (shift.Length >= ShiftWarning)
            warnings.Add($"WARNING: the second capture is shifted by {shiftText} from the first. The ranking is biased toward " +
                         "smoother results; register the captures first.");
        else if (shift.Length >= ShiftNote)
            warnings.Add($"note: the captures are shifted by {shiftText}; rankings within a few tenths of a dB may lean toward smoother results.");
        if (!double.IsNaN(ratio) && Math.Abs(ratio - 1) >= BrightnessWarning)
            warnings.Add(FormattableString.Invariant(
                $"WARNING: the second capture is {Math.Abs(ratio - 1) * 100:0.0}% {(ratio > 1 ? "brighter" : "dimmer")} than the first (bleaching, lamp drift?): the estimate assumes both show one unchanged field."));
        if (noise is { Correlated: true })
            warnings.Add(FormattableString.Invariant(
                $"WARNING: the noise is correlated between neighbouring pixels (right {noise.Right1:0.00}, down {noise.Down1:0.00}): the error bars may be too small; trust only orderings well past |z| = {ClearZ:0}."));

        var estimates = outputs.Select(o => Estimate(o.Method, first, second, o.Output)).ToList();
        var differences = new List<PairDifference>();
        for (int i = 0; i < outputs.Count; i++)
            for (int j = i + 1; j < outputs.Count; j++)
                differences.Add(Compare(outputs[i].Method, outputs[i].Output, outputs[j].Method, outputs[j].Output, second));
        return new PairCheckResult(first.Width, first.Height, shift, ratio, noiseMse, estimates, differences, warnings);
    }

    /// <summary>One method's estimate: MSE(output, B) − MSE(A, B)/2, with its sub-lattice standard error.</summary>
    /// <param name="method">The method's name.</param>
    /// <param name="first">Capture A (what the method was applied to).</param>
    /// <param name="second">Capture B (the reference).</param>
    /// <param name="output">The method's output for A.</param>
    public static PairEstimate Estimate(string method, GrayImage first, GrayImage second, GrayImage output)
    {
        RequireSameSize(first, second, "the second capture");
        RequireSameSize(first, output, $"{method}'s output");
        var (mean, se) = LatticeMean(first.Width, first.Height, i =>
        {
            double e = output.Pixels[i] - second.Pixels[i], n = first.Pixels[i] - second.Pixels[i];
            return e * e - n * n / 2;
        });
        return new PairEstimate(method, mean, se);
    }

    /// <summary>
    /// The paired comparison of two methods: mean of (f₁(A) − B)² − (f₂(A) − B)², with its sub-lattice standard error.
    /// </summary>
    /// <param name="firstMethod">The first method's name.</param>
    /// <param name="firstOutput">The first method's output for A.</param>
    /// <param name="secondMethod">The second method's name.</param>
    /// <param name="secondOutput">The second method's output for A.</param>
    /// <param name="second">Capture B (the reference).</param>
    public static PairDifference Compare(string firstMethod, GrayImage firstOutput, string secondMethod, GrayImage secondOutput, GrayImage second)
    {
        RequireSameSize(second, firstOutput, $"{firstMethod}'s output");
        RequireSameSize(second, secondOutput, $"{secondMethod}'s output");
        var (mean, se) = LatticeMean(second.Width, second.Height, i =>
        {
            double e1 = firstOutput.Pixels[i] - second.Pixels[i], e2 = secondOutput.Pixels[i] - second.Pixels[i];
            return e1 * e1 - e2 * e2;
        });
        return new PairDifference(firstMethod, secondMethod, mean, se);
    }

    /// <summary>
    /// The shift of the second capture's content relative to the first's: the peak of the zero-mean cross-correlation of
    /// both captures smoothed by σ = 1 px (so pixel noise and hot pixels don't make the peak), searched over ±radius px
    /// in x and y, refined by a 3-point parabola per axis. Synthetic captures: within 0.14 px at 30 photons per pixel and
    /// 0.25 px at 5, for shifts up to 6 px. Large images use their central 1024 × 1024 pixels.
    /// </summary>
    /// <param name="first">Capture A.</param>
    /// <param name="second">Capture B, the same size.</param>
    /// <param name="radius">Search radius in pixels.</param>
    public static CaptureShift EstimateShift(GrayImage first, GrayImage second, int radius = ShiftSearchRadius)
    {
        RequireSameSize(first, second, "the second capture");
        if (radius < 1) throw new ArgumentOutOfRangeException(nameof(radius));
        var a = CentralCrop(first);
        var b = CentralCrop(second);
        if (a.Width <= 2 * (radius + 1) || a.Height <= 2 * (radius + 1))
            throw new ArgumentException($"A {a.Width}×{a.Height} image is too small for a ±{radius} px shift search.");
        a = Fidelity.Blur(a, 1.0);
        b = Fidelity.Blur(b, 1.0);
        float meanA = (float)Mean(a), meanB = (float)Mean(b);
        for (int i = 0; i < a.Length; i++) { a.Pixels[i] -= meanA; b.Pixels[i] -= meanB; }

        int w = a.Width, h = a.Height, span = 2 * (radius + 1) + 1;
        var c = new double[span * span];   // c[(dy + r + 1) * span + dx + r + 1]
        Parallel.For(0, span * span, k =>
        {
            int dy = k / span - radius - 1, dx = k % span - radius - 1;
            // Correlation of a(x) with b(x + d), averaged over the overlap.
            int x0 = Math.Max(0, -dx), x1 = w - Math.Max(0, dx), y0 = Math.Max(0, -dy), y1 = h - Math.Max(0, dy);
            double sum = 0;
            for (int y = y0; y < y1; y++)
            {
                var ra = a.Pixels.AsSpan(y * w, w);
                var rb = b.Pixels.AsSpan((y + dy) * w, w);
                double row = 0;
                for (int x = x0; x < x1; x++) row += ra[x] * rb[x + dx];
                sum += row;
            }
            c[k] = sum / ((double)(x1 - x0) * (y1 - y0));
        });
        double At(int dx, int dy) => c[(dy + radius + 1) * span + dx + radius + 1];
        int bx = 0, by = 0;
        for (int dy = -radius; dy <= radius; dy++)
            for (int dx = -radius; dx <= radius; dx++)
                if (At(dx, dy) > At(bx, by)) (bx, by) = (dx, dy);
        static double Parabola(double minus, double centre, double plus)
        {
            double den = minus - 2 * centre + plus;
            return den == 0 ? 0 : 0.5 * (minus - plus) / den;
        }
        double sx = bx + Parabola(At(bx - 1, by), At(bx, by), At(bx + 1, by));
        double sy = by + Parabola(At(bx, by - 1), At(bx, by), At(bx, by + 1));
        return new CaptureShift(sx, sy, Math.Abs(bx) == radius || Math.Abs(by) == radius);
    }

    /// <summary>
    /// The result as printed by <c>dora-bio pair-check</c> (and shown in the app): the guards, each method's estimate with
    /// its PSNR, every comparison with its z, then the caveats.
    /// </summary>
    /// <param name="result">The check's result.</param>
    /// <param name="dataRange">The intensity range PSNR is quoted on.</param>
    /// <param name="rangeNote">What that range is, e.g. "8-bit scale" or "the first capture's 0.1–99.9% range".</param>
    public static List<string> Describe(PairCheckResult result, double dataRange, string rangeNote)
    {
        var ic = CultureInfo.InvariantCulture;
        var lines = new List<string>
        {
            ValidationNotice,
            $"two-capture check, {result.Width}×{result.Height}: the second capture is the reference, its noise counted out (PSNR on {rangeNote})",
            string.Format(ic, "shift between the captures: {0:0.00} px (x {1:+0.00;-0.00;0.00}, y {2:+0.00;-0.00;0.00}); brightness ratio {3:0.000}",
                result.Shift.Length, result.Shift.X, result.Shift.Y, result.BrightnessRatio),
            string.Format(ic, "capture noise (MSE between the captures / 2): {0:G4}", result.CaptureNoiseMse),
        };
        lines.AddRange(result.Warnings);
        int width = Math.Max(10, result.Estimates.Max(e => e.Method.Length));
        lines.Add($"{"method".PadRight(width)}  {"est. MSE ± SE",-22}  PSNR (dB)");
        foreach (var e in result.Estimates)
        {
            string psnr = e.NearFloor
                ? string.Format(ic, "better than {0:0.00} (within 2 SE of zero error)", e.PsnrLowerBound(dataRange))
                : string.Format(ic, "{0:0.00}", e.Psnr(dataRange));
            lines.Add($"{e.Method.PadRight(width)}  {string.Format(ic, "{0:G4} ± {1:G2}", e.Mse, e.StandardError),-22}  {psnr}");
        }
        foreach (var d in result.Differences)
        {
            string verdict = d.StandardError == 0 && d.MseDifference == 0 ? "identical outputs"
                : d.Clear ? $"{d.Better} clearly lower" : "not clear";
            lines.Add(string.Format(ic, "{0} vs {1}: MSE difference {2:G3} ± {3:G2} (z = {4:+0.0;-0.0;0.0}): {5}",
                d.First, d.Second, d.MseDifference, d.StandardError, d.Z, verdict));
        }
        lines.AddRange(Caveats.Select(c => $"caveat: {c}"));
        return lines;
    }

    /// <summary>
    /// The mean of a per-pixel quantity over the whole image, and its standard error from the 16 interleaved sub-lattice
    /// means (sd / 4). Sums run in a fixed order, so results are bit-for-bit reproducible.
    /// </summary>
    private static (double Mean, double StandardError) LatticeMean(int width, int height, Func<int, double> value)
    {
        var sums = new double[Lattices];
        var counts = new int[Lattices];
        double total = 0;
        for (int y = 0; y < height; y++)
        {
            int rowLattice = (y % LatticeStep) * LatticeStep;
            for (int x = 0; x < width; x++)
            {
                double v = value(y * width + x);
                int l = rowLattice + x % LatticeStep;
                sums[l] += v;
                counts[l]++;
                total += v;
            }
        }
        double mean = total / ((double)width * height);
        var means = new double[Lattices];
        for (int l = 0; l < Lattices; l++) means[l] = sums[l] / counts[l];
        double centre = means.Average(), ss = 0;
        foreach (double m in means) ss += (m - centre) * (m - centre);
        return (mean, Math.Sqrt(ss / (Lattices - 1)) / Math.Sqrt(Lattices));
    }

    private static GrayImage CentralCrop(GrayImage image)
    {
        int w = Math.Min(image.Width, ShiftCrop), h = Math.Min(image.Height, ShiftCrop);
        return w == image.Width && h == image.Height ? image.Clone() : image.Crop((image.Width - w) / 2, (image.Height - h) / 2, w, h);
    }

    private static double Mean(GrayImage image)
    {
        double sum = 0;
        foreach (float v in image.Pixels) sum += v;
        return sum / image.Length;
    }

    private static void RequireSameSize(GrayImage reference, GrayImage other, string what)
    {
        if (other.Width != reference.Width || other.Height != reference.Height)
            throw new ArgumentException($"{char.ToUpperInvariant(what[0])}{what[1..]} is {other.Width}×{other.Height}, the first capture {reference.Width}×{reference.Height}.");
    }
}
