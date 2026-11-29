using DoraBio.Core;
using DoraBio.Core.Data;
using DoraBio.Core.Nn;
using Xunit;

namespace DoraBio.Core.Tests;

/// <summary>Q3's posterior blend (gate 45, pre-registered in PATHWAY.md): the weight's behaviour, units, tiling and bookkeeping.</summary>
[Trait(Bricks.Trait, Bricks.PosteriorBlend)]
public class PosteriorBlendTests
{
    /// <summary>A smooth scene in [0.2, 0.8] (normalized units): a gradient and two soft blobs.</summary>
    private static GrayImage Scene(int w, int h)
    {
        var p = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double b1 = Math.Exp(-((x - 0.3 * w) * (x - 0.3 * w) + (y - 0.4 * h) * (y - 0.4 * h)) / (0.02 * w * w));
                double b2 = Math.Exp(-((x - 0.7 * w) * (x - 0.7 * w) + (y - 0.6 * h) * (y - 0.6 * h)) / (0.01 * w * w));
                p[y * w + x] = (float)(0.2 + 0.2 * x / w + 0.25 * b1 + 0.15 * b2);
            }
        return new GrayImage(w, h, p);
    }

    private static GrayImage AddNoise(GrayImage s, double sigma, int seed)
    {
        var rng = new Random(seed);
        var p = new float[s.Length];
        for (int i = 0; i < p.Length; i++)
        {
            double u1 = 1 - rng.NextDouble(), u2 = rng.NextDouble();
            p[i] = s.Pixels[i] + (float)(sigma * Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2));
        }
        return new GrayImage(s.Width, s.Height, p);
    }

    private static double Mse(GrayImage a, GrayImage b)
    {
        double s = 0;
        for (int i = 0; i < a.Length; i++) s += (a.Pixels[i] - b.Pixels[i]) * (double)(a.Pixels[i] - b.Pixels[i]);
        return s / a.Length;
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(5, true)]
    [InlineData(9, false)]
    [InlineData(9, true)]
    public void WhereTheResidualIsPureNoiseTheWeightStaysNearZero(int window, bool smooth)
    {
        // ŷ is the true scene and σ²_n the true noise variance: the squared residual averages to σ²_n, so σ²_prior is 0 in
        // expectation and the output keeps almost all of the denoising (only the box's chance excess leaks back).
        const double sigma = 0.05;
        var scene = Scene(128, 128);
        var x = AddNoise(scene, sigma, seed: 11);
        var nv = Enumerable.Repeat((float)(sigma * sigma), x.Length).ToArray();
        var r = PosteriorBlend.Apply(x, scene, nv, new BlendArm(BlendNoise.Immerkaer, window, smooth));
        double meanWeight = r.Weight.Average(v => (double)v);
        Assert.True(meanWeight < (window == 5 ? 0.15 : 0.10), $"mean weight {meanWeight:0.000}");
        Assert.True(Mse(r.Output, scene) < 0.05 * Mse(x, scene), $"blended MSE {Mse(r.Output, scene):0.0e0} vs input {Mse(x, scene):0.0e0}");
    }

    [Fact]
    public void WithoutNoiseADisagreementSendsTheOutputBackToTheInput()
    {
        // σ²_n at the floor and ŷ visibly off (a smoothed copy): the residual far exceeds the noise, w → 1, output → input.
        var x = AddNoise(Scene(96, 96), 0.05, seed: 5);
        var y = new GrayImage(96, 96, PosteriorBlend.BoxMean(x.Pixels, 96, 96, 7));
        var nv = Enumerable.Repeat(PosteriorBlend.NoiseFloor, x.Length).ToArray();
        var r = PosteriorBlend.Apply(x, y, nv, new BlendArm(BlendNoise.Immerkaer, 5, false));
        Assert.True(r.Weight.Average(v => (double)v) > 0.97);
        Assert.True(Mse(r.Output, x) < 0.01 * Mse(y, x));
    }

    [Fact]
    public void WhenTheOutputEqualsTheInputTheBlendReturnsItUnchanged()
    {
        var x = AddNoise(Scene(64, 64), 0.05, seed: 2);
        var nv = Enumerable.Repeat(0.0025f, x.Length).ToArray();
        foreach (var arm in BlendArm.All)
        {
            var r = PosteriorBlend.Apply(x, x.Clone(), nv, arm);
            Assert.Equal(x.Pixels, r.Output.Pixels);
            Assert.All(r.Weight, w => Assert.Equal(0f, w));
        }
    }

    [Fact]
    public void CalibrationNoiseIsEvaluatedInTheInputsOwnUnits()
    {
        // N1 fits variance = gain · intensity + intercept in original units and evaluates it at ŷ_orig = ŷ · Scale + Low.
        // An affine change of camera units (3 · v + 100) must give the same normalized σ²_n: evaluating the fitted line at the
        // normalized ŷ instead would not.
        var frame = SyntheticFluorescence.Generate(192, 192, seed: 4);
        var raw = frame.Noisy;
        var scaled = new GrayImage(raw.Width, raw.Height, raw.Pixels.Select(v => 3 * v + 100).ToArray());
        var y = frame.Clean;
        var yScaled = new GrayImage(y.Width, y.Height, y.Pixels.Select(v => 3 * v + 100).ToArray());
        float[] Variance(GrayImage r, GrayImage output)
        {
            var map = Normalization.FromPercentiles(r.Pixels);
            return PosteriorBlend.NoiseVariance(r, map, Normalization.Apply(r, map), Normalization.Apply(output, map), BlendNoise.Calibration);
        }
        var a = Variance(raw, y);
        var b = Variance(scaled, yScaled);
        // A camera's noise variance is positive at every real intensity: the floor may catch a few dark pixels, no more.
        int aboveFloor = a.Count(v => v > 10 * PosteriorBlend.NoiseFloor);
        Assert.True(aboveFloor > 0.9 * a.Length, $"only {aboveFloor} of {a.Length} pixels above the floor");
        double worst = 0;
        for (int i = 0; i < a.Length; i++)
            worst = Math.Max(worst, Math.Abs(a[i] - b[i]) / Math.Max(Math.Max(a[i], b[i]), 10 * PosteriorBlend.NoiseFloor));
        Assert.True(worst < 1e-3, $"relative difference {worst:0.0e0}");
    }

    [Fact]
    public void TiledInferenceThenTheWholeFrameBlendEqualsTheWholeFrame()
    {
        // The blend runs on the whole frame after inference; tiled inference equals whole-frame inference (rule 5), so the
        // blended output is the same whichever way the frame was inferred.
        var net = DenoisingNet.Create(new NetConfig(4, [1, 2, 1]), seed: 3);
        var raw = SyntheticFluorescence.Generate(100, 76, seed: 9).Noisy;
        var tiled = new FrameDenoiser(net, tileCore: 16).Denoise(raw).Output;
        var whole = new FrameDenoiser(net, tileCore: 4096).Denoise(raw).Output;
        Assert.Equal(whole.Pixels, tiled.Pixels);
        foreach (var arm in BlendArm.All.Where(a => a.Noise == BlendNoise.Immerkaer))
            Assert.Equal(PosteriorBlend.BlendFrame(raw, whole, arm).Output.Pixels, PosteriorBlend.BlendFrame(raw, tiled, arm).Output.Pixels);
    }

    [Fact]
    public void TheNoiseReadoutMeasuresAPlantedNoiseAgainstTheTruth()
    {
        // A smooth scene in sensor units with white noise of known σ: the variance measured against the truth equals σ²
        // in the input's normalized units, and Immerkær (N2) reads it within 15% on a smooth scene.
        var truth = Scene(160, 160);
        var clean = new GrayImage(160, 160, truth.Pixels.Select(v => 1000 * v + 100).ToArray());
        var noisy = AddNoise(clean, 20, seed: 8);
        var map = Normalization.FromPercentiles(noisy.Pixels);
        var (measured, _, n2, network) = BlendBenchmark.NoiseReadout(noisy, clean, new FrameResult(clean, null, false, null, 0, 0, null));
        double planted = 20.0 * 20.0 / (map.Scale * (double)map.Scale);
        Assert.InRange(measured / planted, 0.97, 1.03);
        Assert.InRange(n2 / measured, 0.85, 1.15);
        Assert.Equal("U-Net", network);
    }

    [Fact]
    public void TheBoxMeanMirrorsItsEdges()
    {
        var rng = new Random(1);
        int w = 7, h = 5;
        var v = Enumerable.Range(0, w * h).Select(_ => (float)rng.NextDouble()).ToArray();
        var box = PosteriorBlend.BoxMean(v, w, h, 5);
        int Mirror(int i, int n) => i < 0 ? -i : i >= n ? 2 * n - 2 - i : i;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double s = 0;
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++) s += v[Mirror(y + dy, h) * w + Mirror(x + dx, w)];
                Assert.Equal(s / 25, box[y * w + x], 5);
            }
    }

    [Fact]
    public void TheTrustThresholdNeverFlagsMoreThanTenPercent()
    {
        Assert.Equal(89, BlendBenchmark.TauFor(Enumerable.Range(0, 100).Select(i => (double)i).ToList()));
        // Ties at the boundary: τ is the tied value itself, so none of the tie is flagged ("w̄ > τ").
        var tied = Enumerable.Repeat(0.0, 85).Concat(Enumerable.Repeat(0.5, 10)).Concat(Enumerable.Repeat(1.0, 5)).Select(v => v).ToList();
        double tau = BlendBenchmark.TauFor(tied);
        Assert.True(tied.Count(v => v > tau) <= 10);
        Assert.Equal(0.5, tau);
    }

    [Fact]
    public void TheBarsFollowThePreRegisteredRules()
    {
        // 48 images; arm 0 only. Inputs at 30 dB.
        static BlendEntry E(string network, double unblended, double blended) =>
            new("A2 default (raw)", "img", "Confocal", network, 30, unblended, [blended, 0, 0, 0, 0, 0, 0, 0], new double[8], [], [], new double[8][]);
        // Raw: blended 0.04 dB below unblended overall passes, but one network losing 0.08 fails bar 2.
        var raw = Enumerable.Range(0, 24).Select(_ => E("U-Net", 35, 34.96)).Concat(Enumerable.Range(0, 24).Select(_ => E("structured", 35, 34.96))).ToList();
        Assert.True(BlendBenchmark.Read("raw", raw, 0).Bar2);
        var rawBad = Enumerable.Range(0, 24).Select(_ => E("U-Net", 35, 35.0)).Concat(Enumerable.Range(0, 24).Select(_ => E("structured", 35, 34.92))).ToList();
        Assert.False(BlendBenchmark.Read("raw", rawBad, 0).Bar2);
        // Elsewhere: where the unblended path fails part A's rule (6 of 48 harmed), bar 2 doesn't apply; bar 1 needs at most 5.
        var avg8 = Enumerable.Range(0, 42).Select(_ => E("U-Net", 31, 31)).Concat(Enumerable.Range(0, 6).Select(_ => E("U-Net", 29, 29.6))).ToList();
        var r = BlendBenchmark.Read("avg8", avg8, 0);
        Assert.False(r.UnblendedRule);
        Assert.Null(r.Bar2);
        Assert.Equal(6, r.UnblendedHarmed);
        Assert.Equal(0, r.Harmed);   // 29.6 is 0.4 dB below the input: not harmed by more than 0.5
        Assert.True(r.Bar1);
    }
}
