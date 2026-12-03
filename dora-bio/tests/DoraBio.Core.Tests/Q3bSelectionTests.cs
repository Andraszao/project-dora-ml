using System.Globalization;
using DoraBio.Core;
using DoraBio.Core.Data;
using Xunit;

namespace DoraBio.Core.Tests;

/// <summary>
/// Q3b's selection and test readout (gate 54, pre-registered in PATHWAY.md, row 54): Q3's rule over its two arms (most cells
/// passing bars 1 and 2, ties by the higher mean PSNR, an arm with a frame N1 can't calibrate excluded), the trust map's τ as
/// Q3's, the diagnostic warning's τ′ (the largest threshold firing on at most 10% of the validation raw images, on N3's σ̂),
/// and the test block: Q3's table unchanged, the warning's counts per path, reported only.
/// </summary>
[Trait(Bricks.Trait, Bricks.Q3bBlend)]
public class Q3bSelectionTests
{
    private static readonly string[] Levels = ["raw", "avg2", "avg4", "avg8", "avg16"];

    /// <summary>One image through one path, 30 dB in, with the two arms' PSNRs, raw tile weights and the warning's σ̂.</summary>
    private static BlendEntry Entry(string path, string image, double unblended, double n3, double n4, double sigma = 0.05,
        string network = "U-Net", string modality = "Confocal") =>
        new(path, image, modality, network, 30, unblended, [n3, n4], [1e-3, 1e-3], [30, 30], [30, 30],
            [[0.1, 0.2], [0.3, 0.4]], 0.0, 0.01, [0.005, 0.004], sigma);

    /// <summary>Validation entries at every level for A1, A2′, A3 and A4′ (no A4′ at raw), two images each.</summary>
    private static List<(string Level, List<BlendEntry> Entries)> Validation(Func<string, string, int, (double N3, double N4)> arms,
        Func<string, int, double>? sigma = null, int images = 2)
    {
        var result = new List<(string, List<BlendEntry>)>();
        foreach (string level in Levels)
        {
            var entries = new List<BlendEntry>();
            for (int i = 0; i < images; i++)
                foreach (string path in level == "raw"
                    ? new[] { "A1 bundled", "A2′ default (raw)", "A3 adapt (app)" }
                    : ["A1 bundled", "A2′ default (raw)", "A3 adapt (app)", $"A4′ default ({level})"])
                {
                    var (n3, n4) = arms(level, path, i);
                    entries.Add(Entry(path, $"{level}/img{i}", 30.5, n3, n4, sigma?.Invoke(level, i) ?? 0.05));
                }
            result.Add((level, entries));
        }
        return result;
    }

    [Fact]
    public void TheArmWithMoreCellsIsChosen()
    {
        // N4 harms raw A1's first image (29 dB against 30): bar 1 fails there, so N3 has one more cell.
        var perLevel = Validation((level, path, i) => (30.5, level == "raw" && path == "A1 bundled" && i == 0 ? 29.0 : 30.6));
        var lines = BlendBenchmark.DescribeValidationQ3b(2026, perLevel, out int chosen, out _, out _);
        Assert.Equal(0, chosen);
        Assert.Contains("chosen arm: N3,k9,smooth (19/19 cells, mean PSNR 30.5000)", lines);
        Assert.Contains(lines, l => l.StartsWith("arm N4,k9,smooth: cells passed 18/19", StringComparison.Ordinal));
    }

    [Fact]
    public void ATieGoesToTheHigherMeanPsnr()
    {
        var perLevel = Validation((_, _, _) => (30.5, 30.6));
        BlendBenchmark.DescribeValidationQ3b(2026, perLevel, out int chosen, out _, out _);
        Assert.Equal(1, chosen);
    }

    [Fact]
    public void AnArmWithAFrameN1CantCalibrateIsExcluded()
    {
        // N4 is better everywhere but couldn't run on one frame, so it isn't a candidate (as in Q3).
        var perLevel = Validation((level, path, i) => (30.5, level == "avg8" && path == "A3 adapt (app)" && i == 1 ? double.NaN : 31.0));
        var lines = BlendBenchmark.DescribeValidationQ3b(2026, perLevel, out int chosen, out _, out _);
        Assert.Equal(0, chosen);
        Assert.Contains("arm N4,k9,smooth   ran on 37/38  EXCLUDED", lines);
        Assert.Contains("arm N3,k9,smooth   ran on 38/38", lines);
        Assert.Contains("arm N4,k9,smooth: excluded (a frame N1 can't calibrate)", lines);
    }

    [Fact]
    public void TheUnblendedCellsShowTheNewBaselineAgainstPartAsRule()
    {
        var lines = BlendBenchmark.DescribeValidationQ3b(2026, Validation((_, _, _) => (30.5, 30.5)), out _, out _, out _);
        string unblended = lines.Single(l => l.StartsWith("unblended (path level", StringComparison.Ordinal));
        Assert.Contains("A2′ raw: +0.50 0/2 yes", unblended);
        Assert.Contains("A4′ avg16: +0.50 0/2 yes", unblended);
        Assert.DoesNotContain("A4′ raw", unblended);
    }

    [Fact]
    public void TauPrimeIsTheLargestThresholdFiringOnAtMostTenPercentOfRawImages()
    {
        // 20 raw images with N3's σ̂ = 0.01 … 0.20: at most 2 may fire, so τ′ = 0.03 (σ̂ < τ′ fires on 0.01 and 0.02). The
        // σ̂ of the other levels never counts, and each image counts once whatever the paths.
        var perLevel = Validation((_, _, _) => (30.5, 30.5), (level, i) => level == "raw" ? 0.01 * (i + 1) : 0.001, images: 20);
        var lines = BlendBenchmark.DescribeValidationQ3b(2026, perLevel, out _, out _, out double warningTau);
        Assert.Equal(0.03, warningTau, 12);
        Assert.Equal(HarmBenchmark.ChooseWarningThreshold(Enumerable.Range(1, 20).Select(i => 0.01 * i).ToList()), warningTau);
        string line = lines.Single(l => l.StartsWith("clean-input warning on N3's sigma", StringComparison.Ordinal));
        Assert.EndsWith($"tau' {warningTau.ToString("R", CultureInfo.InvariantCulture)} (fires on 2/20)", line);
        // Round-trip exact, so the test reads back the very threshold validation chose.
        Assert.Equal(warningTau, double.Parse(line[(line.LastIndexOf("tau' ", StringComparison.Ordinal) + 5)..].Split(' ')[0], CultureInfo.InvariantCulture));
    }

    [Fact]
    public void TheTrustThresholdIsQ3sWithTheChosenArm()
    {
        var perLevel = Validation((_, _, _) => (30.5, 30.6));
        BlendBenchmark.DescribeValidationQ3b(2026, perLevel, out int chosen, out double tau, out _);
        Assert.Equal(1, chosen);
        // Each raw entry's chosen-arm tiles are 0.3 and 0.4; at most 10% of A1-A3's raw tiles may be flagged.
        var tiles = perLevel[0].Entries.Where(e => e.Path == "A1 bundled").SelectMany(e => e.ArmTileWeight[chosen]).ToList();
        Assert.Equal(BlendBenchmark.TauFor(tiles), tau);
    }

    [Fact]
    public void TheTestBlockIsQ3sTableWithTheWarningsCountsAdded()
    {
        // Six raw images through two paths: A1 harms images 0-2 (by 1 dB), A2′ none; the warning fires on images 0, 1 and 4.
        double[] sigmas = [0.01, 0.02, 0.09, 0.08, 0.015, 0.07];
        var entries = new List<BlendEntry>();
        for (int i = 0; i < 6; i++)
        {
            entries.Add(Entry("A1 bundled", $"img{i}", i < 3 ? 29.0 : 30.5, 30.2, 30.1, sigmas[i]));
            entries.Add(Entry("A2′ default (raw)", $"img{i}", 31.0, 31.0, 30.9, sigmas[i], network: i % 2 == 0 ? "U-Net" : "structured"));
        }
        var noise = new List<GuardFrame>
        {
            new("raw", "Confocal", "U-Net", 4e-4, 2e-4, 3.6e-4, 0.9),
            new("raw", "Confocal", "U-Net", 4e-4, 2e-4, 2.5e-4, 0.9),
            new("raw", "WideField", "structured", 1e-2, 1e-3, 1e-2, 0.08),
        };
        var q3b = BlendBenchmark.DescribeTestQ3b("raw", entries, 0, 0.9, 0.03, noise);
        var q3 = BlendBenchmark.DescribeTest("raw", entries, 0, 0.9);
        Assert.Equal("Q3b test level raw (test_mix, FMD's protocol), arm N3,k9,smooth, tau 0.9000, tau' 0.03", q3b[0]);
        // Every line of Q3's table is there, in order: Q3b only adds lines.
        int at = 0;
        foreach (string line in q3.Skip(1))
        {
            int found = q3b.FindIndex(at, l => l == line);
            Assert.True(found >= at, $"missing or out of order: {line}");
            at = found + 1;
        }
        Assert.Contains("    warning: harmed (unblended) 3/6, warned 2", q3b);
        Assert.Contains("    warning: harmed (unblended) 0/6, warned 0", q3b);
        Assert.Contains("clean-input warning on N3's sigma (sigma < tau'; reported, never gated): fires on 3/6 images at this level", q3b);
        // N3's σ̂ over the measured σ, median per modality and network (√0.9 = 0.9487 and √0.625 = 0.7906; median 0.8696).
        Assert.Contains("    Confocal   U-Net        2 0.8696", q3b);
        Assert.Contains("    WideField  structured   1 1.0000", q3b);
        // Part A's brightness bookkeeping per path, then by network and modality (unblended -> the chosen arm's).
        Assert.Contains("    brightness: all +1.00% -> +0.50% (within 2%: 6 -> 6); U-Net 6: +1.00% -> +0.50% (within 2%: 6 -> 6); "
            + "Confocal 6: +1.00% -> +0.50% (within 2%: 6 -> 6)", q3b);
        Assert.Contains(q3b, l => l.StartsWith("    brightness: all +1.00% -> +0.50% (within 2%: 6 -> 6); U-Net 3: ", StringComparison.Ordinal)
            && l.Contains("; structured 3: ", StringComparison.Ordinal));
    }

    [Fact]
    public void TheWarningsSigmaIsN3sOnTheFramesOwnNormalization()
    {
        var rng = new Random(7);
        var pixels = new float[96 * 96];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = 0.4f + 0.2f * (i % 96) / 96f + (float)(0.05 * (rng.NextDouble() - 0.5));
        var frame = new GrayImage(96, 96, pixels);
        double sigma = BlendBenchmark.WarningSigma(frame);
        var normalized = Normalization.Apply(frame, Normalization.FromPercentiles(frame.Pixels));
        Assert.Equal(Math.Sqrt(PosteriorBlend.CorrelatedVariance(normalized)), sigma);
        // Unit-invariant, as the warning has to be: a rescaled copy reads the same σ̂.
        var scaled = new GrayImage(96, 96, pixels.Select(v => 300 * v + 100).ToArray());
        Assert.Equal(sigma, BlendBenchmark.WarningSigma(scaled), 4);
    }
}
