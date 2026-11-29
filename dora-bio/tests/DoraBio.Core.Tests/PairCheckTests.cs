using DoraBio.Core.Data;
using Xunit;
using Xunit.Abstractions;

namespace DoraBio.Core.Tests;

/// <summary>Brick 43: checking a result without ground truth, from two captures of one still field.</summary>
[Trait(Bricks.Trait, Bricks.PairCheck)]
public class PairCheckTests(ITestOutputHelper output)
{
    private static readonly SyntheticOptions Dim = new() { PeakPhotons = 30 };

    private static double TrueMse(GrayImage a, GrayImage b) => Metrics.Mse(a.Pixels, b.Pixels);

    /// <summary>Raw, two blurs and the bilateral filter: methods from "no smoothing" to "too much".</summary>
    private static List<(string Method, GrayImage Output)> Methods(GrayImage noisy)
    {
        var map = Normalization.FromPercentiles(noisy.Pixels);
        return
        [
            ("raw", noisy),
            ("blur 0.7", Fidelity.Blur(noisy, 0.7)),
            ("blur 1.5", Fidelity.Blur(noisy, 1.5)),
            ("bilateral", Normalization.Invert(BilateralBaseline.FilterAuto(Normalization.Apply(noisy, map)), map)),
        ];
    }

    [Fact]
    public void TheEstimateIsUnbiasedAndItsErrorBarsHonestOnSyntheticPairs()
    {
        // 16 still pairs, 4 methods: est − true should scatter around 0 by about one standard error.
        int pairs = 16, within2 = 0, entries = 0, reversed = 0, orderings = 0;
        double sumRelative = 0, sumZ2 = 0;
        for (int s = 0; s < pairs; s++)
        {
            var (a, b) = SyntheticFluorescence.GeneratePair(128, 128, 4300 + s, options: Dim);
            var methods = Methods(a.Noisy);
            var result = PairCheck.Check(a.Noisy, b.Noisy, methods);
            Assert.Empty(result.Warnings);
            var truth = methods.Select(m => TrueMse(m.Output, a.Clean)).ToList();
            for (int m = 0; m < methods.Count; m++)
            {
                var e = result.Estimates[m];
                double z = (e.Mse - truth[m]) / e.StandardError;
                sumZ2 += z * z;
                sumRelative += (e.Mse - truth[m]) / truth[m];
                within2 += Math.Abs(z) <= 2 ? 1 : 0;
                entries++;
            }
            int k = 0;
            for (int i = 0; i < methods.Count; i++)
                for (int j = i + 1; j < methods.Count; j++, k++)
                {
                    double trueGap = 10 * Math.Log10(truth[i] / truth[j]);
                    if (Math.Abs(trueGap) < 0.2) continue;
                    orderings++;
                    if (Math.Sign(result.Differences[k].MseDifference) != Math.Sign(truth[i] - truth[j])) reversed++;
                }
        }
        double meanRelative = sumRelative / entries, rmsZ = Math.Sqrt(sumZ2 / entries);
        output.WriteLine($"mean relative error {meanRelative:+0.0000;-0.0000}, rms z {rmsZ:0.00}, within 2 SE {within2}/{entries}, reversed {reversed}/{orderings}");
        Assert.InRange(meanRelative, -0.02, 0.02);   // unbiased within 2% over 64 entries
        Assert.InRange(rmsZ, 0.6, 1.6);              // the error bars are neither much too wide nor much too narrow
        Assert.True(within2 >= 0.85 * entries, $"only {within2}/{entries} within 2 SE");
        Assert.True(orderings > 40);
        Assert.Equal(0, reversed);
    }

    [Fact]
    public void RawComesOutAtTheCaptureNoiseAndPairedDifferencesAreTighter()
    {
        var (a, b) = SyntheticFluorescence.GeneratePair(160, 128, 4317, options: Dim);
        var methods = Methods(a.Noisy);
        var result = PairCheck.Check(a.Noisy, b.Noisy, methods);
        // Raw's estimate is MSE(A, B) / 2 exactly: the capture noise.
        Assert.Equal(result.CaptureNoiseMse, result.Estimates[0].Mse, 6);
        Assert.InRange(result.Estimates[0].Mse / TrueMse(a.Noisy, a.Clean), 0.95, 1.05);
        // Six comparisons in order (raw, blur 0.7), (raw, blur 1.5), … each the difference of the two estimates.
        Assert.Equal(6, result.Differences.Count);
        Assert.Equal(("raw", "blur 0.7"), (result.Differences[0].First, result.Differences[0].Second));
        double Unpaired(PairDifference d)
        {
            var e1 = result.Estimates.Single(e => e.Method == d.First);
            var e2 = result.Estimates.Single(e => e.Method == d.Second);
            Assert.Equal(e1.Mse - e2.Mse, d.MseDifference, 6);
            return Math.Sqrt(e1.StandardError * e1.StandardError + e2.StandardError * e2.StandardError);
        }
        foreach (var d in result.Differences)
            output.WriteLine($"{d.First} vs {d.Second}: paired SE {d.StandardError:G3}, unpaired {Unpaired(d):G3}, z {d.Z:0.0}");
        // Smoothing beats raw by a mile here.
        Assert.True(result.Differences[0].Clear);
        Assert.Equal("blur 0.7", result.Differences[0].Better);
        // Two close blurs: B's noise and the scene cancel in the paired difference, so its error bar is a fraction of
        // the two estimates' combined, and it still orders them as the truth does. (For very different methods, such as
        // raw against a smoother, the estimates' errors can be anti-correlated and pairing is wider: the honest bar.)
        var blur7 = Fidelity.Blur(a.Noisy, 0.7);
        var blur8 = Fidelity.Blur(a.Noisy, 0.8);
        var close = PairCheck.Compare("blur 0.7", blur7, "blur 0.8", blur8, b.Noisy);
        double unpaired = Math.Sqrt(Math.Pow(PairCheck.Estimate("", a.Noisy, b.Noisy, blur7).StandardError, 2) +
                                    Math.Pow(PairCheck.Estimate("", a.Noisy, b.Noisy, blur8).StandardError, 2));
        output.WriteLine($"blur 0.7 vs 0.8: paired SE {close.StandardError:G3}, unpaired {unpaired:G3}, z {close.Z:0.0}");
        Assert.True(close.StandardError < 0.5 * unpaired, $"paired {close.StandardError} vs unpaired {unpaired}");
        // Its estimate sits within its own error bars of the true difference; a reversed sign is never called clear.
        double trueGap = TrueMse(blur7, a.Clean) - TrueMse(blur8, a.Clean);
        output.WriteLine($"true difference {trueGap:G3}, estimated {close.MseDifference:G3} ± {close.StandardError:G2}");
        Assert.InRange((close.MseDifference - trueGap) / close.StandardError, -3, 3);
        if (Math.Sign(trueGap) != Math.Sign(close.MseDifference)) Assert.False(close.Clear);
        // Identical outputs: zero difference, z 0, not clear.
        var same = PairCheck.Compare("x", a.Noisy, "y", a.Noisy, b.Noisy);
        Assert.Equal((0.0, 0.0, false), (same.MseDifference, same.Z, same.Clear));
    }

    [Fact]
    public void TheShiftIsFoundToASubPixelAndTheGuardsFire()
    {
        foreach (var (sx, sy, photons) in new[] { (0.0, 0.0, 30.0), (0.6, -0.3, 30.0), (2.6, 1.4, 30.0), (-6.3, 4.1, 30.0), (0.5, 0.25, 5.0) })
        {
            var (a, b) = SyntheticFluorescence.GeneratePair(192, 160, 4321, sx, sy, new SyntheticOptions { PeakPhotons = photons });
            var shift = PairCheck.EstimateShift(a.Noisy, b.Noisy);
            double error = Math.Sqrt((shift.X - sx) * (shift.X - sx) + (shift.Y - sy) * (shift.Y - sy));
            output.WriteLine($"true ({sx}, {sy}) at {photons} photons: found ({shift.X:0.000}, {shift.Y:0.000}), error {error:0.000} px");
            Assert.True(error <= (photons < 10 ? 0.25 : 0.15), $"shift ({sx}, {sy}): error {error:0.000} px");
            Assert.False(shift.AtSearchEdge);
        }

        var (c, d) = SyntheticFluorescence.GeneratePair(128, 128, 4322, 0.6, -0.3, Dim);
        var warned = PairCheck.Check(c.Noisy, d.Noisy, [("raw", c.Noisy)]);
        Assert.Contains(warned.Warnings, w => w.StartsWith("WARNING: the second capture is shifted by 0.", StringComparison.Ordinal)
                                              && w.Contains("register the captures first"));
        var (e, f) = SyntheticFluorescence.GeneratePair(192, 160, 4321, 0.35, 0, Dim);
        var noted = PairCheck.Check(e.Noisy, f.Noisy, [("raw", e.Noisy)]);
        output.WriteLine($"0.35 px: found {noted.Shift.Length:0.000} px");
        Assert.Single(noted.Warnings);
        Assert.StartsWith("note: the captures are shifted by 0.", noted.Warnings[0]);

        // Past the search's edge: refused, never a silently biased ranking.
        var (g, h) = SyntheticFluorescence.GeneratePair(128, 128, 4322, 11, 0, Dim);
        var far = Assert.Throws<InvalidDataException>(() => PairCheck.Check(g.Noisy, h.Noisy, [("raw", g.Noisy)]));
        Assert.Contains("register them first", far.Message);
        // The same capture twice, wrong sizes, too small, nothing to check: refused.
        Assert.Throws<InvalidDataException>(() => PairCheck.Check(c.Noisy, c.Noisy.Clone(), [("raw", c.Noisy)]));
        Assert.Throws<ArgumentException>(() => PairCheck.Check(c.Noisy, c.Noisy.Crop(0, 0, 100, 128), [("raw", c.Noisy)]));
        Assert.Throws<ArgumentException>(() => PairCheck.Check(c.Noisy, d.Noisy, [("raw", c.Noisy.Crop(0, 0, 64, 64))]));
        Assert.Throws<ArgumentException>(() => PairCheck.Check(c.Noisy.Crop(0, 0, 24, 24), d.Noisy.Crop(0, 0, 24, 24), [("raw", c.Noisy.Crop(0, 0, 24, 24))]));
        Assert.Throws<ArgumentException>(() => PairCheck.Check(c.Noisy, d.Noisy, []));
    }

    [Fact]
    public void BrightnessChangeAndCorrelatedNoiseAreWarnedAndTheCaveatsAlwaysPrint()
    {
        var (a, b) = SyntheticFluorescence.GeneratePair(128, 128, 4330, options: Dim);
        var dimmer = b.Noisy.Clone();
        for (int i = 0; i < dimmer.Length; i++) dimmer.Pixels[i] *= 0.96f;
        var faded = PairCheck.Check(a.Noisy, dimmer, [("raw", a.Noisy)]);
        Assert.Contains(faded.Warnings, w => w.StartsWith("WARNING: the second capture is 4.0% dimmer", StringComparison.Ordinal));

        var correlated = new NoiseDiagnosis(0.45, 0.30, 0.2, 0.1, 0.05, 40, true);
        var flagged = PairCheck.Check(a.Noisy, b.Noisy, [("raw", a.Noisy)], correlated);
        Assert.Contains(flagged.Warnings, w => w.Contains("correlated between neighbouring pixels (right 0.45, down 0.30)"));

        // An output equal to the noise-free field sits within its error bars of zero error: only a lower bound is printed.
        var result = PairCheck.Check(a.Noisy, b.Noisy, [("raw", a.Noisy), ("oracle", a.Clean)]);
        Assert.True(result.Estimates[1].NearFloor);
        var lines = PairCheck.Describe(result, 1000, "a 1000-unit range");
        output.WriteLine(string.Join("\n", lines));
        Assert.Equal(PairCheck.ValidationNotice, lines[0]);   // the FMD verdict comes first (pre-registered consequence)
        Assert.StartsWith("two-capture check, 128×128: the second capture is the reference", lines[1]);
        Assert.Contains(lines, l => l.StartsWith("oracle", StringComparison.Ordinal) && l.Contains("better than"));
        Assert.Contains(lines, l => l.StartsWith("raw vs oracle: MSE difference", StringComparison.Ordinal) && l.EndsWith("oracle clearly lower"));
        Assert.Equal(PairCheck.Caveats.Count, lines.Count(l => l.StartsWith("caveat: ", StringComparison.Ordinal)));
        Assert.Contains(lines, l => l.Contains("fixed-pattern noise shared by both captures"));
        Assert.Contains(lines, l => l.Contains("error bars can come out too small"));
    }

    [Fact]
    public void ShiftedPairsShowOneSceneMovedExactly()
    {
        var plain = SyntheticFluorescence.Generate(96, 80, 7);
        var (first, second) = SyntheticFluorescence.GeneratePair(96, 80, 7);
        Assert.Equal(first.Clean.Pixels, second.Clean.Pixels);         // no shift: one scene, two noise draws
        Assert.NotEqual(first.Noisy.Pixels, second.Noisy.Pixels);
        Assert.Equal(plain.Clean.Pixels, first.Clean.Pixels);          // the same scene Generate renders for the seed

        var (a, b) = SyntheticFluorescence.GeneratePair(96, 80, 7, 3, -2);
        double worst = 0;
        for (int y = 12; y < 68; y++)
            for (int x = 12; x < 84; x++)
                worst = Math.Max(worst, Math.Abs(b.Clean[x + 3, y - 2] - a.Clean[x, y]));
        Assert.True(worst < 1e-3, $"content at x is not at x + shift in the second capture (worst {worst})");
    }
}

/// <summary>Brick 43: the FMD protocol behind <c>pair-eval</c>, on a miniature tree whose noise-free field is known.</summary>
[Trait(Bricks.Trait, Bricks.PairCheck)]
public class PairBenchmarkTests(ITestOutputHelper output)
{
    [Fact]
    public void TheTruthFromTheOtherCapturesMatchesTheKnownFieldAndTheRulesAreCounted()
    {
        string root = Path.Combine(Path.GetTempPath(), $"dora-pair-{Guid.NewGuid():N}");
        try
        {
            // Two categories, FOV 19 only: 16 still captures each (8-bit), and the noise-free field kept aside.
            var options = new SyntheticOptions { PeakPhotons = 40, CameraOffsetAdu = 10, GainAduPerPhoton = 3, ReadNoiseAdu = 1.5 };
            var fields = new Dictionary<string, GrayImage>();
            foreach (var (category, seed) in new[] { ("Confocal_TEST", 11), ("WideField_TEST", 12) })
            {
                var frames = SyntheticFluorescence.GenerateSequence(96, 80, 16, seed, 0, options);
                fields[category] = frames[0].Clean;
                for (int t = 0; t < frames.Count; t++)
                {
                    var f = frames[t].Noisy;
                    Assert.True(f.Range().Max <= 255);
                    TestUtil.WritePng(Path.Combine(root, category, "raw", "19", $"cap{t:D4}.png"), f.Width, f.Height, (x, y) => (byte)f[x, y]);
                }
                TestUtil.WritePng(Path.Combine(root, category, "gt", "19", "avg50.png"), 96, 80, (x, y) => (byte)fields[category][x, y]);
            }
            PairMethod Blur(double sigma) => new($"blur {sigma}", raw => Fidelity.Blur(raw, sigma));
            var methods = new List<PairMethod> { new("raw", raw => raw), Blur(0.6), Blur(1.2), Blur(2.5), new("routed", raw => raw, _ => true) };
            var pairs = PairBenchmark.Run(root, methods);

            Assert.Equal(10, pairs.Count);   // 5 pairs × 2 categories, (0, 1) … (8, 9), categories in name order
            Assert.Equal(("Confocal_TEST", 0, 1), (pairs[0].Category, pairs[0].First, pairs[0].Second));
            Assert.Equal(("WideField_TEST", 8, 9), (pairs[9].Category, pairs[9].First, pairs[9].Second));
            foreach (var p in pairs)
            {
                Assert.Equal(methods.Count, p.Estimates.Count);
                Assert.Equal(methods.Count * (methods.Count - 1) / 2, p.Differences.Count);
                Assert.Equal(["routed"], p.Routed);
                // The truth from the other 14 captures (their own noise removed) matches the error against the real field.
                var a = ImageLoaderOf(root, p.Category, p.First);
                for (int m = 0; m < methods.Count; m++)
                {
                    var clipped = methods[m].Apply(a);
                    for (int i = 0; i < clipped.Length; i++) clipped.Pixels[i] = Math.Clamp(clipped.Pixels[i], 0, 255);
                    double real = Metrics.Mse(clipped.Pixels, fields[p.Category].Pixels);
                    Assert.True(Math.Abs(p.TrueMse[m] - real) <= 0.05 * real + 0.05,
                        $"{p.Category} ({p.First}, {p.Second}) {methods[m].Name}: truth {p.TrueMse[m]:0.000} vs real {real:0.000}");
                }
            }
            var lines = PairBenchmark.Describe(pairs);
            output.WriteLine(string.Join("\n", lines));
            Assert.StartsWith("pair-eval: FMD FOV 19, raw captures paired (0, 1) … (8, 9) in 2 categories (10 pairs), 5 methods", lines[0]);
            Assert.Contains(lines, l => l.StartsWith("(a) orderings with a true gap of 0.2 dB or more: ", StringComparison.Ordinal) && l.EndsWith("pass"));
            Assert.Contains(lines, l => l.StartsWith("(b) ", StringComparison.Ordinal) && l.EndsWith("pass"));
            Assert.Contains(lines, l => l.StartsWith("(c) ", StringComparison.Ordinal) && l.EndsWith("pass"));
            Assert.Contains(lines, l => l.StartsWith("secondary: |estimate − truth| ≤ 2 SE for ", StringComparison.Ordinal) && l.Contains("Confocal") && l.Contains("WideField"));
            Assert.Contains("routed: 10 of 10 first captures routed to the correlated-noise network", lines);
            Assert.Equal("verdict: passed (pre-registered in PATHWAY.md, brick 43)", lines[^1]);
            Assert.Equal(10, PairBenchmark.DescribePairs(pairs).Count());

            // Too few captures for five pairs: refused, never fewer pairs silently.
            foreach (string f in Directory.GetFiles(Path.Combine(root, "Confocal_TEST", "raw", "19")).Order().Skip(12)) File.Delete(f);
            Assert.Throws<InvalidDataException>(() => PairBenchmark.Run(root, methods));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    private static GrayImage ImageLoaderOf(string root, string category, int index) =>
        DoraBio.Core.IO.ImageLoader.Load(Path.Combine(root, category, "raw", "19", $"cap{index:D4}.png"));
}
