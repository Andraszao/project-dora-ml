using DoraBio.Core;
using DoraBio.Core.Data;
using Xunit;

namespace DoraBio.Core.Tests;

/// <summary>
/// Q3b (gate 54, pre-registered in PATHWAY.md, row 54): N3, Immerkær corrected for correlated noise; N4, N1's shape at N3's
/// level; Q3b's arms; and the model-free estimator guard (the band in noise SD, the per-modality means falling strictly).
/// </summary>
[Trait(Bricks.Trait, Bricks.Q3bBlend)]
public class CorrelatedNoiseTests
{
    private const double Sigma = 0.05;

    /// <summary>
    /// Separable Gaussian AR(1) noise of SD <paramref name="sigma"/> around 0.5: white noise filtered along x, then along y,
    /// each from its stationary start, so the correlation is exactly ρx^|dx| · ρy^|dy| and ρ₂ = ρ₁² on each axis.
    /// </summary>
    private static GrayImage Ar1(int w, int h, double sigma, double rhoX, double rhoY, int seed)
    {
        var rng = new Random(seed);
        double Gaussian()
        {
            double u1 = 1 - rng.NextDouble(), u2 = rng.NextDouble();
            return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
        }
        var a = new double[w * h];
        double cx = Math.Sqrt(1 - rhoX * rhoX), cy = Math.Sqrt(1 - rhoY * rhoY);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                a[y * w + x] = x == 0 ? Gaussian() : rhoX * a[y * w + x - 1] + cx * Gaussian();
        var b = new double[w * h];
        for (int x = 0; x < w; x++)
            for (int y = 0; y < h; y++)
                b[y * w + x] = y == 0 ? a[x] : rhoY * b[(y - 1) * w + x] + cy * a[y * w + x];
        return new GrayImage(w, h, b.Select(v => (float)(0.5 + sigma * v)).ToArray());
    }

    private static double Immerkaer(GrayImage frame)
    {
        double s = Metrics.EstimateNoiseSigma(frame);
        return s * s;
    }

    [Fact]
    public void WithoutCorrelationNothingChanges()
    {
        // ρ̂ = 0 gives g = 6 on both axes and α = 36 / 36 = 1 exactly, so N3 = N2 bit for bit.
        Assert.Equal(1.0, CorrelatedNoise.Attenuation(0, 0, 0, 0));
        var white = Ar1(512, 512, Sigma, 0, 0, seed: 3);
        double n2 = Immerkaer(white);
        Assert.Equal(n2, n2 / CorrelatedNoise.Attenuation(0, 0, 0, 0));
        // End to end the noise check reads white noise as nearly uncorrelated (its tile planes take a few hundredths), so N3
        // stays within 5% of N2.
        var e = CorrelatedNoise.Estimate(white);
        Assert.Equal(n2, e.ImmerkaerVariance);
        Assert.True(Math.Abs(e.Variance / n2 - 1) < 0.05, $"N3 / N2 = {e.Variance / n2:0.000} on white noise (alpha {e.Alpha:0.000})");
    }

    [Theory]
    [InlineData(0.3, false)]
    [InlineData(0.6, false)]
    [InlineData(0.3, true)]
    [InlineData(0.6, true)]
    public void ImmerkaerSeesTheFormulasShareAndN3RestoresIt(double rho, bool oneAxis)
    {
        // Isotropic, or along y only (rows correlated, as Tribolium's): the formula's share at the true correlations.
        double rhoX = oneAxis ? 0 : rho, rhoY = rho;
        var frame = Ar1(512, 512, Sigma, rhoX, rhoY, seed: oneAxis ? 21 : 17);
        double truth = Sigma * Sigma;
        double alphaTrue = CorrelatedNoise.Attenuation(rhoX, rhoX * rhoX, rhoY, rhoY * rhoY);
        double n2 = Immerkaer(frame);
        // The model N3 rests on: Immerkær reads σ² · g_x g_y / 36.
        Assert.True(Math.Abs(n2 / truth / alphaTrue - 1) < 0.10, $"N2 / sigma^2 = {n2 / truth:0.0000}, formula {alphaTrue:0.0000}");
        // With the true correlations the correction restores σ².
        double n3True = n2 / alphaTrue;
        Assert.True(Math.Abs(n3True / truth - 1) < 0.10, $"N3 (true rho) / sigma^2 = {n3True / truth:0.000}");
        // End to end, with the noise check's own (tile-biased) estimates: inside the guard's band in noise SD, and closer to
        // σ² than N2 in log ratio.
        var e = CorrelatedNoise.Estimate(frame);
        double sdRatio = Math.Sqrt(e.Variance / truth);
        Assert.InRange(sdRatio, NoiseEstimatorGuard.BandLow, NoiseEstimatorGuard.BandHigh);
        Assert.True(Math.Abs(Math.Log(e.Variance / truth)) < Math.Abs(Math.Log(n2 / truth)),
            $"N3 / sigma^2 = {e.Variance / truth:0.000} is no closer than N2's {n2 / truth:0.000}");
    }

    [Fact]
    public void TheClampAndTheFloorHold()
    {
        // ρ₁ = 1, ρ₂ = 0 gives g = −2 on each axis: unclamped, the product would be a spurious α = 4/36 = 0.111.
        Assert.Equal(0.0, CorrelatedNoise.AxisGain(1, 0));
        Assert.Equal(CorrelatedNoise.AlphaFloor, CorrelatedNoise.Attenuation(1, 0, 1, 0));
        // ρ₁ = 0.75 with ρ₂ read at half (0.28125) gives α ≈ 0.0088 (a 114× boost): floored at 0.05, at most 20×.
        Assert.Equal(CorrelatedNoise.AlphaFloor, CorrelatedNoise.Attenuation(0.75, 0.28125, 0.75, 0.28125));
        // Above the floor α is the formula itself, and there is no ceiling: anti-correlated noise lowers the estimate.
        Assert.Equal(1.6 * 1.6 / 36, CorrelatedNoise.Attenuation(0.6, 0.2, 0.6, 0.2), 12);
        Assert.True(CorrelatedNoise.Attenuation(-0.1, 0, 0, 0) > 1);
    }

    [Fact]
    public void AFrameTheNoiseCheckCantJudgeKeepsImmerkaer()
    {
        // 30 × 30 holds one tile of 16 px; the noise check needs NoiseDiagnostics.MinTiles (4).
        var small = Ar1(30, 30, Sigma, 0.6, 0.6, seed: 5);
        var e = CorrelatedNoise.Estimate(small);
        Assert.Null(e.Diagnosis);
        Assert.Equal(1.0, e.Alpha);
        Assert.Equal(e.ImmerkaerVariance, e.Variance);
    }

    private static float[] Variance(GrayImage raw, GrayImage output, BlendNoise source)
    {
        var map = Normalization.FromPercentiles(raw.Pixels);
        return PosteriorBlend.NoiseVariance(raw, map, Normalization.Apply(raw, map), Normalization.Apply(output, map), source);
    }

    [Theory]
    [InlineData(BlendNoise.CorrelatedImmerkaer)]
    [InlineData(BlendNoise.CalibrationAtN3)]
    public void N3AndN4AreUnitInvariant(BlendNoise source)
    {
        // A change of camera units (3 · v + 100) gives the same normalized σ²_n.
        var frame = SyntheticFluorescence.Generate(192, 192, seed: 4);
        static GrayImage Affine(GrayImage g) => new(g.Width, g.Height, g.Pixels.Select(v => 3 * v + 100).ToArray());
        var a = Variance(frame.Noisy, frame.Clean, source);
        var b = Variance(Affine(frame.Noisy), Affine(frame.Clean), source);
        double worst = 0;
        for (int i = 0; i < a.Length; i++) worst = Math.Max(worst, Math.Abs(a[i] - b[i]) / Math.Max(a[i], b[i]));
        Assert.True(worst < 1e-3, $"relative difference {worst:0.0e0}");
        Assert.All(a, v => Assert.True(v > 0));
    }

    [Fact]
    public void N4IsN1sShapeAtN3sLevel()
    {
        var frame = SyntheticFluorescence.Generate(192, 192, seed: 6);
        var map = Normalization.FromPercentiles(frame.Noisy.Pixels);
        var x = Normalization.Apply(frame.Noisy, map);
        var n1 = Variance(frame.Noisy, frame.Clean, BlendNoise.Calibration);
        var n3 = Variance(frame.Noisy, frame.Clean, BlendNoise.CorrelatedImmerkaer);
        var n4 = Variance(frame.Noisy, frame.Clean, BlendNoise.CalibrationAtN3);
        // N3 is one value per frame, the one the guard reads.
        Assert.All(n3, v => Assert.Equal(n3[0], v));
        Assert.Equal((float)PosteriorBlend.CorrelatedVariance(x), n3[0]);
        // N4's frame mean is N3's value, to float rounding: so the guard can't tell the two arms apart.
        double mean = n4.Average(v => (double)v);
        Assert.True(Math.Abs(mean / n3[0] - 1) < 1e-5, $"N4's mean / N3 = {mean / n3[0]:0.0000000}");
        // And its shape is N1's: one factor for the whole frame.
        var ratios = n4.Zip(n1, (p, q) => (double)p / q).ToArray();
        Assert.True(ratios.Max() / ratios.Min() - 1 < 1e-5, $"N4 / N1 spans {ratios.Min():0.000000}..{ratios.Max():0.000000}");
    }

    [Fact]
    public void Q3bsArmsAreQ3sChoiceWithTheNewEstimators()
    {
        Assert.Equal(["N3,k9,smooth", "N4,k9,smooth"], BlendArm.Q3b.Select(a => a.ToString()).ToArray());
        foreach (var arm in BlendArm.Q3b) Assert.Equal(arm, BlendArm.Parse(arm.ToString()));
        // Q3's eight arms keep their names and order, so gate 45's recorded blocks still read.
        Assert.Equal(["N1,k5,plain", "N1,k5,smooth", "N1,k9,plain", "N1,k9,smooth", "N2,k5,plain", "N2,k5,smooth", "N2,k9,plain", "N2,k9,smooth"],
            BlendArm.All.Select(a => a.ToString()).ToArray());
    }

    /// <summary>
    /// Synthetic guard frames: four per modality and level (three routed to the U-Net, one to the structured network), the
    /// noise SD falling with averaging and
    /// N3's variance <paramref name="ratio"/> times the measured variance unless <paramref name="tweak"/> says otherwise.
    /// </summary>
    private static List<GuardFrame> Frames(double ratio, Func<GuardFrame, GuardFrame>? tweak = null)
    {
        var frames = new List<GuardFrame>();
        string[] levels = ["raw", "avg2", "avg4", "avg8", "avg16"];
        for (int l = 0; l < levels.Length; l++)
            foreach (string m in NoiseEstimatorGuard.Modalities)
                for (int k = 0; k < 4; k++)
                {
                    double measured = 1e-3 / Math.Pow(2, l) * (1 + 0.1 * k);
                    var f = new GuardFrame(levels[l], m, k == 3 ? "structured" : "U-Net", measured, 0.5 * measured, ratio * measured, 0.5);
                    frames.Add(tweak is null ? f : tweak(f));
                }
        return frames;
    }

    private static bool Passes(List<GuardFrame> frames)
    {
        NoiseEstimatorGuard.Describe(2026, frames, out bool passed);
        return passed;
    }

    /// <summary>The band's own verdict, read from its line (so a test of the band can't pass on monotonicity).</summary>
    private static bool BandPasses(List<GuardFrame> frames) =>
        NoiseEstimatorGuard.Describe(2026, frames, out _).Single(l => l.StartsWith("band (", StringComparison.Ordinal)).EndsWith(": PASS", StringComparison.Ordinal);

    /// <summary>The structured network's single frame of one modality at one level.</summary>
    private static bool Structured(GuardFrame f, string level, string modality) => f.Level == level && f.Modality == modality && f.Network == "structured";

    [Fact]
    public void TheGuardsBandIsInNoiseSd()
    {
        Assert.True(Passes(Frames(1.0)));
        // Variance ratios 0.6 and 2.0 are SD ratios 0.775 and 1.414: inside [0.67, 1.5]. A band read on variance would fail them.
        Assert.True(Passes(Frames(0.6)));
        Assert.True(Passes(Frames(2.0)));
        // Variance ratios 0.4489 and 2.25 are the band's edges in SD; just beyond them each fails.
        Assert.False(Passes(Frames(0.44)));
        Assert.False(Passes(Frames(2.30)));
        // Only raw and avg2 are read: a cell far outside at avg4 (a single structured frame at 0.32 in SD, so the modality's
        // mean still falls) passes the whole guard; the same cell at avg2 fails the band.
        Assert.True(Passes(Frames(1.0, f => Structured(f, "avg4", "WideField") ? f with { Corrected = 0.1 * f.Measured } : f)));
        var atAvg2 = Frames(1.0, f => Structured(f, "avg2", "TwoPhoton") ? f with { Corrected = 0.1 * f.Measured } : f);
        Assert.False(BandPasses(atAvg2));
        Assert.False(Passes(atAvg2));
    }

    [Fact]
    public void TheBandReadsEachCellsMedian()
    {
        // One frame of the cell's three far outside: its median is still inside.
        static bool Second(GuardFrame f) => f.Level == "raw" && f.Modality == "Confocal" && f.Measured > 1.05e-3 && f.Measured < 1.15e-3;
        Assert.True(Passes(Frames(1.0, f => Second(f) ? f with { Corrected = 25 * f.Measured } : f)));
    }

    [Fact]
    public void MonotonicityIsOnPerModalityMeansStrictly()
    {
        // One frame rising at avg16 while the modality's mean still falls: no failure (never frame by frame).
        Assert.True(Passes(Frames(1.0, f => f.Level == "avg16" && f.Modality == "Confocal" && f.Network == "structured"
            ? f with { Corrected = 2.0e-4 } : f)));
        // Structure lifting a modality's mean at avg16 above avg8's fails the guard.
        Assert.False(Passes(Frames(1.0, f => f.Level == "avg16" && f.Modality == "WideField" ? f with { Corrected = 4 * f.Measured } : f)));
        // Equal means fail too: the fall is strict.
        var flat = Frames(1.0, f => f.Level == "avg16" ? f with { Corrected = f.Measured * 2 } : f);
        Assert.False(Passes(flat));
        // A modality missing at a level can't be judged, so it fails.
        Assert.False(Passes(Frames(1.0).Where(f => !(f.Level == "avg8" && f.Modality == "TwoPhoton")).ToList()));
    }

    [Fact]
    public void TheGuardsBlockNamesItsVerdict()
    {
        var lines = NoiseEstimatorGuard.Describe(2026, Frames(1.0), out bool passed);
        Assert.True(passed);
        Assert.StartsWith("guard: PASS", lines[^1]);
        Assert.Contains(lines, l => l.StartsWith("band (raw and avg2", StringComparison.Ordinal) && l.EndsWith(": PASS", StringComparison.Ordinal));
        Assert.Equal(3, lines.Count(l => l.Contains("falls: yes", StringComparison.Ordinal)));
        var failing = NoiseEstimatorGuard.Describe(2026, Frames(0.2), out bool failed);
        Assert.False(failed);
        Assert.StartsWith("guard: FAIL", failing[^1]);
    }
}
