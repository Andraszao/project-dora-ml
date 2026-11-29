using DoraBio.Core.Data;
using Xunit;
using Xunit.Abstractions;

namespace DoraBio.Core.Tests;

/// <summary>Brick 44, part A: the do-no-harm bookkeeping and the clean-input warning's threshold.</summary>
[Trait(Bricks.Trait, Bricks.PrePilot)]
public class HarmBenchmarkTests(ITestOutputHelper output)
{
    [Fact]
    public void TheRuleCountsScaleFrom48Images()
    {
        Assert.Equal((5, 46), (HarmBenchmark.AllowedHarmed(48), HarmBenchmark.RequiredWithinBrightness(48)));
        Assert.Equal((0, 4), (HarmBenchmark.AllowedHarmed(4), HarmBenchmark.RequiredWithinBrightness(4)));
        Assert.Equal((10, 92), (HarmBenchmark.AllowedHarmed(96), HarmBenchmark.RequiredWithinBrightness(96)));
    }

    [Fact]
    public void TheWarningThresholdFiresOnAtMostTenPercentOfRawImagesTiesIncluded()
    {
        var spread = Enumerable.Range(1, 10).Select(i => i / 10.0).ToList();   // 0.1 … 1.0
        double tau = HarmBenchmark.ChooseWarningThreshold(spread);
        Assert.Equal(0.2, tau, 12);
        Assert.Equal(1, spread.Count(s => HarmBenchmark.WarningFires(s, tau)));
        // A tie at the cut can't let a second image through: the threshold drops below the tie.
        var tied = new List<double> { 0.1, 0.1, 0.3, 0.4, 0.5, 0.6, 0.7, 0.8, 0.9, 1.0 };
        tau = HarmBenchmark.ChooseWarningThreshold(tied);
        Assert.True(tied.Count(s => HarmBenchmark.WarningFires(s, tau)) <= 1, $"τ {tau} fires on more than 1 of 10");
        // 48 raw images: at most 4 may be warned (10%, rounded down).
        var many = Enumerable.Range(0, 48).Select(i => 0.01 + i * 0.002).Reverse().ToList();
        tau = HarmBenchmark.ChooseWarningThreshold(many);
        Assert.Equal(4, many.Count(s => HarmBenchmark.WarningFires(s, tau)));
        Assert.Throws<ArgumentException>(() => HarmBenchmark.ChooseWarningThreshold([]));
    }

    [Fact]
    public void EachImageIsComparedWithItsUntouchedSelfAndItsTruth()
    {
        string root = Path.Combine(Path.GetTempPath(), $"dora-harm-{Guid.NewGuid():N}");
        try
        {
            FmdTestTree.Build(root);
            var plan = FmdDataset.PlanTestMix(Path.Combine(root, "test_mix"), "avg16");
            var paths = new List<HarmPath>
            {
                new("identity", raw => raw.Clone()),
                new("darker", raw => { var d = raw.Clone(); for (int i = 0; i < d.Length; i++) d.Pixels[i] *= 0.9f; return d; }),
                new("overflow", raw => { var d = raw.Clone(); for (int i = 0; i < d.Length; i++) d.Pixels[i] = 1000; return d; }),
            };
            var entries = HarmBenchmark.Evaluate(plan, paths);
            Assert.Equal(plan.Count * paths.Count, entries.Count);
            foreach (var e in entries.Where(e => e.Path == "identity"))
            {
                Assert.Equal(e.InputPsnr, e.OutputPsnr, 9);              // untouched: no change
                Assert.Equal(e.InputBrightness, e.OutputBrightness, 9);
                Assert.Equal(e.Image.Contains("Confocal_FISH", StringComparison.Ordinal) ? "Confocal" : "WideField", e.Modality);
            }
            // Darkening by 10% shows as a brightness error of about −10% against the truth.
            foreach (var e in entries.Where(e => e.Path == "darker"))
                Assert.InRange(e.OutputBrightness, (1 + e.InputBrightness) * 0.9 - 1 - 1e-6, (1 + e.InputBrightness) * 0.9 - 1 + 1e-6);
            // Outputs are clipped to the 8-bit range before scoring (FMD's protocol).
            foreach (var e in entries.Where(e => e.Path == "overflow"))
                Assert.Equal(255.0 / MeanTruth(plan, e.Image) - 1, e.OutputBrightness, 6);

            var lines = HarmBenchmark.Describe("avg16", entries, threshold: 1.0);
            output.WriteLine(string.Join("\n", lines));
            Assert.StartsWith("level avg16: 4 images, FMD protocol", lines[0]);
            Assert.Contains(lines, l => l.StartsWith("identity ", StringComparison.Ordinal) && l.Contains(" yes ") && l.Contains("0/4") && l.Contains("4/4 ok"));
            Assert.Contains(lines, l => l.StartsWith("darker ", StringComparison.Ordinal) && l.Contains("off"));
            Assert.Contains(lines, l => l.StartsWith("overflow ", StringComparison.Ordinal) && l.Contains(" NO ") && l.EndsWith("4/4"));
            Assert.Contains("clean-input warning (σ < 1.00000): fires on 4/4 images at this level", lines);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    private static double MeanTruth(IReadOnlyList<FmdDataset.PlannedPair> plan, string image) =>
        DoraBio.Core.IO.ImageLoader.Load(plan.Single(q => q.Name == image).CleanPath).Pixels.Average(v => (double)v);
}

/// <summary>Brick 44, part B: the two-level paired bootstrap behind the three-seed scoreboard.</summary>
[Trait(Bricks.Trait, Bricks.PrePilot)]
public class SeedBootstrapTests(ITestOutputHelper output)
{
    private static List<IReadOnlyList<double>> Grid(int seeds, int images, Func<int, int, double> value) =>
        Enumerable.Range(0, seeds).Select(s => (IReadOnlyList<double>)Enumerable.Range(0, images).Select(i => value(s, i)).ToList()).ToList();

    [Fact]
    public void AConstantDifferenceHasAZeroWidthIntervalAndTheReadingFollowsTheMargin()
    {
        var zero = Grid(3, 20, (_, _) => 30.0);
        foreach (var (shift, reading) in new[] { (0.1, "competitive"), (-0.29, "competitive"), (-0.31, "behind"), (-1.0, "behind") })
        {
            var interval = SeedBootstrap.Difference(Grid(3, 20, (_, _) => 30.0 + shift), zero);
            Assert.Equal(shift, interval.Mean, 9);
            Assert.Equal(shift, interval.Low, 9);
            Assert.Equal(shift, interval.High, 9);
            Assert.Equal(reading, interval.Reading);
        }
        // Straddling −0.3: unresolved.
        Assert.Equal("unresolved", new SeedBootstrap.Interval(-0.3, -0.5, -0.1).Reading);
    }

    [Fact]
    public void TheIntervalIsPairedReproducibleAndAboutAsWideAsTheScatterSays()
    {
        // Images differ a lot in difficulty (shared by both methods: pairing removes it); the per-image difference has
        // sd 0.4 dB around −0.1, and the seeds shift DORA by ±0.05.
        var rng = new Random(5);
        var difficulty = Enumerable.Range(0, 200).Select(_ => 20 + 10 * rng.NextDouble()).ToArray();
        var noise = Enumerable.Range(0, 200).Select(_ => 0.4 * SyntheticNormal(rng)).ToArray();
        var other = Grid(3, 200, (_, i) => difficulty[i]);
        var dora = Grid(3, 200, (s, i) => difficulty[i] - 0.1 + noise[i] + 0.05 * (s - 1));
        var a = SeedBootstrap.Difference(dora, other);
        var b = SeedBootstrap.Difference(dora, other);
        output.WriteLine($"interval {a}, reading {a.Reading}");
        Assert.Equal(a, b);                                         // same generator seed, same interval
        Assert.InRange(a.Mean, -0.2, 0.0);
        Assert.True(a.Low < a.Mean && a.Mean < a.High);
        double width = a.High - a.Low;
        Assert.InRange(width, 0.06, 0.4);                           // ~ 2·1.96·0.4/√200 = 0.11, plus the coarse seed level
        Assert.Equal("competitive", a.Reading);
        // Without pairing (each method's difficulty drawn separately) the same data would be hopeless; with it, it isn't.
        Assert.True(width < 1.0);
    }

    [Fact]
    public void TheSeedLevelTIntervalWidensTheReadingWhenSeedsDisagree()
    {
        // Three seeds whose mean differences are −0.1, −0.2 and −0.6: t(0.975, 2) = 4.303.
        var perSeed = new[] { -0.1, -0.2, -0.6 };
        var t = SeedBootstrap.SeedT(perSeed);
        double mean = perSeed.Average(), sd = Math.Sqrt(perSeed.Sum(d => (d - mean) * (d - mean)) / 2);
        Assert.Equal(mean, t.Mean, 12);
        Assert.Equal(mean - 4.303 * sd / Math.Sqrt(3), t.Low, 12);
        Assert.Equal(mean + 4.303 * sd / Math.Sqrt(3), t.High, 12);
        // The same differences as image grids: every image of seed s differs by perSeed[s].
        var other = Grid(3, 50, (_, i) => 20.0 + i % 7);
        var dora = Grid(3, 50, (s, i) => 20.0 + i % 7 + perSeed[s]);
        Assert.Equal(perSeed, SeedBootstrap.PerSeedDifferences(dora, other).Select(d => Math.Round(d, 12)).ToArray());
        var boot = SeedBootstrap.Difference(dora, other);
        var combined = SeedBootstrap.Combined(boot, SeedBootstrap.SeedT(SeedBootstrap.PerSeedDifferences(dora, other)));
        output.WriteLine($"bootstrap {boot} ({boot.Reading}), seed t {t}, combined {combined} ({combined.Reading})");
        Assert.True(combined.Low <= boot.Low && combined.Low <= t.Low && combined.High >= boot.High && combined.High >= t.High);
        Assert.Equal("unresolved", combined.Reading);              // three disagreeing seeds can't settle it
        Assert.Throws<ArgumentException>(() => SeedBootstrap.SeedT([0.1]));
    }

    [Fact]
    public void MismatchedSeedsOrImagesAreRefused()
    {
        Assert.Throws<ArgumentException>(() => SeedBootstrap.Difference(Grid(3, 5, (_, _) => 1), Grid(2, 5, (_, _) => 1)));
        Assert.Throws<ArgumentException>(() => SeedBootstrap.Difference(Grid(3, 5, (_, _) => 1), Grid(3, 4, (_, _) => 1)));
        Assert.Throws<ArgumentException>(() => SeedBootstrap.Difference(Grid(0, 5, (_, _) => 1), Grid(0, 5, (_, _) => 1)));
    }

    private static double SyntheticNormal(Random rng) =>
        Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());
}

/// <summary>Brick 44, part D: the sealed exam's split, fixed before its archive was downloaded.</summary>
[Trait(Bricks.Trait, Bricks.PrePilot)]
public class ExamSplitTests
{
    [Fact]
    public void TheLastSixthOfTheCellsByNumberAreTest()
    {
        // The pits' 48 cells: the rule gives the scoreboard's split, 041–048.
        Assert.Equal(Enumerable.Range(41, 8).ToHashSet(), ExtDerived.LastSixthTestCells(Enumerable.Range(1, 48)));
        // The microtubules archive as the manifest publishes it (43 cells): 8 test cells, 036–043.
        Assert.Equal(Enumerable.Range(36, 8).ToHashSet(), ExtDerived.LastSixthTestCells(Enumerable.Range(1, 43)));
        // The original BioSR's 55 cells would give 10, and repeats (levels, frames) don't count twice.
        Assert.Equal(10, ExtDerived.LastSixthTestCells(Enumerable.Range(1, 55).SelectMany(c => new[] { c, c, c })).Count);
        // Numeric, not textual: cell 100 comes after cell 99 (as text, "100" < "99").
        Assert.Contains(100, ExtDerived.LastSixthTestCells(Enumerable.Range(95, 6)));
        Assert.DoesNotContain(99, ExtDerived.LastSixthTestCells(Enumerable.Range(95, 6)));
        // The exam set is registered, derived from the microtubules archive, with the counts the rule gives on 43 × 8 × 9.
        var exam = ExtDatasets.Get("biosr-microtubules-2d");
        Assert.Equal(("biosr-microtubules", 2520, 576), (exam.Source, exam.TrainCount, exam.TestCount));
    }
}
