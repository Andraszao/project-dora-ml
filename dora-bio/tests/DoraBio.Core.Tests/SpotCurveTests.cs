using DoraBio.Core.Data;
using Xunit;

namespace DoraBio.Core.Tests;

/// <summary>
/// Brick 51: spot curves and their chance control, as pre-registered in PATHWAY.md ("Bricks 51–52 pre-registration").
/// The sweep's operating point k = 5 is brick 32's <see cref="Fidelity.Measure"/> bit for bit; recall never rises with the
/// threshold; the three toroidal shifts move every spot where the formula says; a perfect output's chance pairs are what
/// its spot density predicts; detections unrelated to the reference have net recall near 0; and M2 follows each written
/// rule (interpolation, equal precision, the highest-k crossing, both edge cases).
/// </summary>
[Trait(Bricks.Trait, Bricks.SpotCurves)]
public class SpotCurveTests
{
    private const int Size = 384;
    private const int SpotsPerImage = 400;

    /// <summary>
    /// <paramref name="count"/> spot centres at least <paramref name="separation"/> px apart and 4 px inside the border,
    /// drawn uniformly with a seeded generator (rejection sampling).
    /// </summary>
    private static List<(int X, int Y)> Layout(int seed, int count = SpotsPerImage, int separation = 6)
    {
        var rng = new Random(seed);
        var spots = new List<(int X, int Y)>();
        while (spots.Count < count)
        {
            int x = rng.Next(4, Size - 4), y = rng.Next(4, Size - 4);
            if (spots.All(s => (s.X - x) * (s.X - x) + (s.Y - y) * (s.Y - y) >= separation * separation)) spots.Add((x, y));
        }
        return spots;
    }

    /// <summary>
    /// Gaussian spots (σ = 1.2 px, height 1) at <paramref name="layout"/> on the background 1 + cos(πx / (W − 1)), plus
    /// Gaussian noise of σ = 0.01. Images that share no spots still share the background, so the least-squares match to
    /// the reference keeps their spots instead of flattening them; the background's slope is zero at both borders, so the
    /// blurs' edge clamping adds no response there, and it is too slow to answer the difference of Gaussians.
    /// </summary>
    private static GrayImage Render(List<(int X, int Y)> layout, int noiseSeed)
    {
        var rng = new Random(noiseSeed);
        var pixels = new float[Size * Size];
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
                pixels[y * Size + x] = (float)(1 + Math.Cos(Math.PI * x / (Size - 1)) + 0.01 * Gaussian(rng));
        foreach (var (cx, cy) in layout)
            for (int y = cy - 5; y <= cy + 5; y++)
                for (int x = cx - 5; x <= cx + 5; x++)
                    if (x >= 0 && y >= 0 && x < Size && y < Size)
                        pixels[y * Size + x] += (float)Math.Exp(-((x - cx) * (x - cx) + (y - cy) * (y - cy)) / (2 * 1.2 * 1.2));
        return new GrayImage(Size, Size, pixels);
    }

    private static double Gaussian(Random rng) =>
        Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(2 * Math.PI * rng.NextDouble());

    private static GrayImage AddNoise(GrayImage image, double sigma, int seed)
    {
        var rng = new Random(seed);
        return new GrayImage(image.Width, image.Height, image.Pixels.ToArray().Select(v => (float)(v + sigma * Gaussian(rng))).ToArray());
    }

    private static readonly int Five = Fidelity.SweepK.ToList().IndexOf(Fidelity.OperatingK);

    [Fact]
    public void TheSweepIsTheRegisteredGrid()
    {
        Assert.Equal(17, Fidelity.SweepK.Count);
        for (int i = 0; i < 17; i++) Assert.Equal(2.0 + 0.5 * i, Fidelity.SweepK[i]);
        Assert.Equal(6, Five);
    }

    [Fact]
    public void TheOperatingPointIsBrick32sMeasureBitForBit()
    {
        var cases = new List<(GrayImage Output, GrayImage Clean)>();
        for (int i = 0; i < 4; i++)
        {
            var layout = Layout(100 + i);
            var clean = Render(layout, 200 + i);
            cases.Add((clean, clean));                                        // perfect
            cases.Add((AddNoise(clean, 0.05 * (i + 1), 300 + i), clean));     // noisier: spots lost and invented
            cases.Add((Render(layout.Take(250).Concat(Layout(400 + i, 100)).ToList(), 500 + i), clean));   // some moved
        }
        var scores = new List<FidelityScore>();
        var counts = new List<SpotCounts>();
        foreach (var (output, clean) in cases)
        {
            var score = Fidelity.Measure(output, clean);
            var curve = Fidelity.MeasureSpotCurve(output, clean);
            Assert.Equal(score.ReferenceSpots, curve.ReferenceSpots);
            Assert.Equal(score.OutputSpots, curve.OutputSpots[Five]);
            Assert.Equal(score.MatchedSpots, curve.Pairs[Five]);
            scores.Add(score);
            counts.Add(curve);
        }
        var pooled = Fidelity.Pool(scores);
        var point = Fidelity.PoolSpotCurve(counts).At(Fidelity.OperatingK);
        Assert.Equal(pooled.SpotsFound, point.Recall);       // exact: the same integers divided the same way
        Assert.Equal(pooled.SpotsReal, point.Precision);
        Assert.True(pooled.SpotsReal < 1 && pooled.SpotsFound < 1);   // the cases do lose and invent spots
    }

    [Fact]
    public void RecallNeverRisesWithTheThreshold()
    {
        var counts = new List<SpotCounts>();
        for (int i = 0; i < 3; i++)
        {
            var clean = Render(Layout(600 + i), 700 + i);
            var curve = Fidelity.MeasureSpotCurve(AddNoise(clean, 0.15, 800 + i), clean);
            for (int k = 1; k < Fidelity.SweepK.Count; k++)
            {
                Assert.True(curve.Pairs[k] <= curve.Pairs[k - 1]);
                Assert.True(curve.OutputSpots[k] <= curve.OutputSpots[k - 1]);
            }
            counts.Add(curve);
        }
        var points = Fidelity.PoolSpotCurve(counts).Points;
        for (int k = 1; k < points.Count; k++) Assert.True(points[k].Recall <= points[k - 1].Recall);
        Assert.True(points[0].OutputSpots > points[^1].OutputSpots);   // the sweep does move
    }

    [Fact]
    public void TheShiftsAreTheRegisteredOnesAndMoveEverySpotOnTheTorus()
    {
        Assert.Equal([(0, 32), (50, 0), (50, 32)], Fidelity.ChanceShifts(101, 65));   // ⌊W/2⌋ and ⌊H/2⌋
        var spots = new List<(int X, int Y, float Response)> { (0, 0, 9f), (100, 64, 8f), (60, 40, 8f), (3, 50, 1f) };
        foreach (var (dx, dy) in Fidelity.ChanceShifts(101, 65))
        {
            var moved = Fidelity.Shift(spots, dx, dy, 101, 65);
            Assert.Equal(spots.Count, moved.Count);
            for (int i = 0; i < spots.Count; i++)
                Assert.Equal(((spots[i].X + dx) % 101, (spots[i].Y + dy) % 65, spots[i].Response), moved[i]);
        }
    }

    [Fact]
    public void APerfectOutputsChancePairsAreWhatItsSpotDensityPredicts()
    {
        // With spots at least 6 px apart, a disc of radius 2 (13 pixels) around a point holds at most one spot, so a
        // spot moved away from its own position meets a reference spot with probability 13 × density: about
        // N × 13 N / (W H) chance pairs per image and shift.
        double chance = 0, predicted = 0;
        var counts = new List<SpotCounts>();
        for (int i = 0; i < 16; i++)
        {
            var clean = Render(Layout(1000 + i), 1100 + i);
            var curve = Fidelity.MeasureSpotCurve(clean, clean);
            Assert.Equal(curve.ReferenceSpots, curve.Pairs[Five]);   // perfect: every reference spot found
            chance += curve.ChancePairs[Five];
            predicted += 13.0 * curve.ReferenceSpots * curve.ReferenceSpots / ((double)Size * Size);
            counts.Add(curve);
        }
        Assert.InRange(chance / predicted, 0.8, 1.2);
        var point = Fidelity.PoolSpotCurve(counts).At(Fidelity.OperatingK);
        Assert.Equal(1.0, point.Recall);
        Assert.Equal(1.0 - point.ChanceRecall, point.NetRecall);
    }

    [Fact]
    public void DetectionsUnrelatedToTheReferenceHaveNetRecallNearZero()
    {
        var counts = new List<SpotCounts>();
        for (int i = 0; i < 16; i++)
            counts.Add(Fidelity.MeasureSpotCurve(Render(Layout(2000 + i), 2100 + i), Render(Layout(3000 + i), 3100 + i)));
        var point = Fidelity.PoolSpotCurve(counts).At(Fidelity.OperatingK);
        Assert.InRange(point.Recall, 0.015, 0.08);              // chance alone does pair a few percent
        Assert.InRange(point.NetRecall, -0.015, 0.015);         // and the shifted control takes it back out
    }

    [Fact]
    public void PoolingSumsTheCountsBeforeDividing()
    {
        var n = Fidelity.SweepK.Count;
        int[] Fill(int v) => Enumerable.Repeat(v, n).ToArray();
        double[] FillD(double v) => Enumerable.Repeat(v, n).ToArray();
        var a = new SpotCounts(100, Fill(80), Fill(40), FillD(2.0 / 3));
        var b = new SpotCounts(50, Fill(0), Fill(0), FillD(0));
        var p = Fidelity.PoolSpotCurve([a, b]).At(5.0);
        Assert.Equal(150, Fidelity.PoolSpotCurve([a, b]).ReferenceSpots);
        Assert.Equal(40 / 150.0, p.Recall);
        Assert.Equal(40 / 80.0, p.Precision);
        Assert.Equal(2 * (40 / 80.0) * (40 / 150.0) / (40 / 80.0 + 40 / 150.0), p.F1);
        Assert.Equal(2.0 / 3 / 150, p.ChanceRecall);
        Assert.Equal(2.0 / 3 / 80, p.ChancePrecision);
        Assert.Equal(p.Recall - p.ChanceRecall, p.NetRecall);
        var empty = Fidelity.PoolSpotCurve([b]).At(5.0);
        Assert.True(double.IsNaN(empty.Precision) && double.IsNaN(empty.F1) && double.IsNaN(empty.ChancePrecision));
    }

    /// <summary>A curve point with only what M2 reads: k, precision and net recall (recall here, chance 0).</summary>
    private static SpotCurvePoint P(double k, double precision, double netRecall) =>
        new(k, 1, 1, 0, netRecall, precision, 0, 0, 0);

    [Fact]
    public void M2InterpolatesNetRecallAgainstPrecisionBetweenTheBracketingPoints()
    {
        var curve = new[] { P(2.0, 0.3, 0.6), P(2.5, 0.4, 0.5), P(3.0, 0.5, 0.4), P(3.5, 0.6, 0.3) };
        Assert.Equal(0.5 + (0.45 - 0.4) * (0.4 - 0.5) / (0.5 - 0.4), Fidelity.MatchedNetRecall(curve, 0.45));
        Assert.Equal(0.4, Fidelity.MatchedNetRecall(curve, 0.5));   // on a sweep point: that point's value
    }

    [Fact]
    public void M2TakesTheHigherKWhereTheBracketingPointsHaveEqualPrecision()
    {
        var curve = new[] { P(2.0, 0.4, 0.6), P(2.5, 0.5, 0.5), P(3.0, 0.5, 0.4) };
        Assert.Equal(0.4, Fidelity.MatchedNetRecall(curve, 0.5));
    }

    [Fact]
    public void M2UsesTheHighestKCrossingWhenPrecisionCrossesMoreThanOnce()
    {
        var curve = new[] { P(2.0, 0.30, 0.70), P(2.5, 0.50, 0.60), P(3.0, 0.35, 0.50), P(3.5, 0.55, 0.40), P(4.0, 0.60, 0.30) };
        Assert.Equal(0.50 + (0.45 - 0.35) * (0.40 - 0.50) / (0.55 - 0.35), Fidelity.MatchedNetRecall(curve, 0.45));
    }

    [Fact]
    public void M2IsTheNetRecallAtK2ForAMethodCleanerAtEveryThreshold()
    {
        var curve = new[] { P(2.0, 0.6, 0.55), P(2.5, 0.7, 0.5), P(3.0, 0.8, 0.45), P(9.5, double.NaN, 0), P(10.0, double.NaN, 0) };
        Assert.Equal(0.55, Fidelity.MatchedNetRecall(curve, 0.5));
    }

    [Fact]
    public void M2FailsForAMethodThatNeverReachesTheTargetPrecision()
    {
        var curve = new[] { P(2.0, 0.1, 0.9), P(2.5, 0.2, 0.8), P(10.0, 0.45, 0.2) };
        Assert.Null(Fidelity.MatchedNetRecall(curve, 0.5));
        Assert.Null(Fidelity.MatchedNetRecall([P(2.0, double.NaN, 0), P(2.5, double.NaN, 0)], 0.5));   // no spots at all
    }
}
