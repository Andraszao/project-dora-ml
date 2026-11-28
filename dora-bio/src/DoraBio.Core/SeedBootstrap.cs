using System.Globalization;

namespace DoraBio.Core;

/// <summary>
/// Brick 44, part B (pre-registered in PATHWAY.md): how sure is a scoreboard difference, given three training seeds and a
/// finite test set? A two-level paired bootstrap: seeds are drawn with replacement, then test images are drawn with
/// replacement (one draw shared by both methods and by every drawn seed, so each comparison stays paired), and the
/// statistic is the mean per-image PSNR difference over the drawn seeds and images. The 95% interval is the 2.5th and
/// 97.5th percentiles of 10,000 such draws from a generator seeded with 44. With three seeds the bootstrap's seed level
/// has only ten distinct draws and can read too narrow, so (the owner's amendment, 2026-11-28) each set also gets the
/// seed-level t interval of the per-seed mean differences, and the reading uses the wider of the two
/// (<see cref="Combined"/>).
/// </summary>
public static class SeedBootstrap
{
    /// <summary>Bootstrap draws.</summary>
    public const int Resamples = 10_000;

    /// <summary>The generator's seed, fixed in the pre-registration.</summary>
    public const int GeneratorSeed = 44;

    /// <summary>The scoreboard's margin (dB): within it, DORA counts as competitive.</summary>
    public const double Margin = 0.3;

    /// <summary>A mean difference and its 95% bootstrap interval, in dB.</summary>
    /// <param name="Mean">The mean per-image difference over all seeds and images.</param>
    /// <param name="Low">The interval's lower end (2.5th percentile).</param>
    /// <param name="High">The interval's upper end (97.5th percentile).</param>
    public sealed record Interval(double Mean, double Low, double High)
    {
        /// <summary>
        /// The pre-registered reading: competitive when the lower end is at least −<see cref="Margin"/>, behind when the upper
        /// end is below −<see cref="Margin"/>, unresolved otherwise.
        /// </summary>
        public string Reading => Low >= -Margin ? "competitive" : High < -Margin ? "behind" : "unresolved";

        /// <inheritdoc />
        public override string ToString() => string.Format(CultureInfo.InvariantCulture, "{0:+0.000;-0.000;0.000} [{1:+0.000;-0.000;0.000}, {2:+0.000;-0.000;0.000}]", Mean, Low, High);
    }

    /// <summary>
    /// The interval of mean(<paramref name="first"/> − <paramref name="second"/>), paired by seed index and image index.
    /// </summary>
    /// <param name="first">Per seed, per test image: the first method's PSNR (e.g. DORA's).</param>
    /// <param name="second">The same for the second method (e.g. the better CAREamics variant), same seeds and image order.</param>
    /// <param name="resamples">Bootstrap draws.</param>
    /// <param name="seed">The generator's seed.</param>
    /// <exception cref="ArgumentException">Empty, or the two methods' seeds or images don't line up.</exception>
    public static Interval Difference(IReadOnlyList<IReadOnlyList<double>> first, IReadOnlyList<IReadOnlyList<double>> second,
        int resamples = Resamples, int seed = GeneratorSeed)
    {
        int seeds = first.Count;
        if (seeds == 0 || second.Count != seeds) throw new ArgumentException($"Both methods need the same seeds ({first.Count} and {second.Count} given).");
        int images = first[0].Count;
        if (images == 0) throw new ArgumentException("No test images.");
        for (int s = 0; s < seeds; s++)
            if (first[s].Count != images || second[s].Count != images)
                throw new ArgumentException($"Seed {s + 1}: {first[s].Count} and {second[s].Count} images, expected {images} for both.");
        if (resamples < 100) throw new ArgumentOutOfRangeException(nameof(resamples), "At least 100 draws.");

        var diff = new double[seeds, images];
        double total = 0;
        for (int s = 0; s < seeds; s++)
            for (int i = 0; i < images; i++)
                total += diff[s, i] = first[s][i] - second[s][i];

        var rng = new Random(seed);
        var stats = new double[resamples];
        var pickedSeeds = new int[seeds];
        var pickedImages = new int[images];
        for (int r = 0; r < resamples; r++)
        {
            for (int s = 0; s < seeds; s++) pickedSeeds[s] = rng.Next(seeds);
            for (int i = 0; i < images; i++) pickedImages[i] = rng.Next(images);
            double sum = 0;
            foreach (int s in pickedSeeds)
                foreach (int i in pickedImages)
                    sum += diff[s, i];
            stats[r] = sum / ((double)seeds * images);
        }
        Array.Sort(stats);
        return new Interval(total / ((double)seeds * images), Percentile(stats, 0.025), Percentile(stats, 0.975));
    }

    /// <summary>Each seed's mean difference over every test image: first[s][i] − second[s][i], averaged over i.</summary>
    /// <param name="first">Per seed, per test image: the first method's PSNR.</param>
    /// <param name="second">The same for the second method.</param>
    public static double[] PerSeedDifferences(IReadOnlyList<IReadOnlyList<double>> first, IReadOnlyList<IReadOnlyList<double>> second)
    {
        if (first.Count == 0 || second.Count != first.Count) throw new ArgumentException("Both methods need the same seeds.");
        return first.Select((row, s) =>
        {
            if (row.Count == 0 || second[s].Count != row.Count) throw new ArgumentException($"Seed {s + 1}: the image counts differ.");
            return row.Select((v, i) => v - second[s][i]).Average();
        }).ToArray();
    }

    /// <summary>
    /// The seed-level t interval: the per-seed mean differences' mean ± t(0.975, S − 1) × sd / √S (4.303 for three seeds).
    /// </summary>
    /// <param name="perSeed">Each seed's mean difference (<see cref="PerSeedDifferences"/>); at least two.</param>
    /// <exception cref="ArgumentException">Fewer than two seeds, or more than eleven (no t value tabled).</exception>
    public static Interval SeedT(IReadOnlyList<double> perSeed)
    {
        int n = perSeed.Count;
        if (n < 2 || n > TTable.Length + 1) throw new ArgumentException($"The seed-level t interval needs 2 to {TTable.Length + 1} seeds, got {n}.");
        double mean = perSeed.Average();
        double sd = Math.Sqrt(perSeed.Sum(d => (d - mean) * (d - mean)) / (n - 1));
        double half = TTable[n - 2] * sd / Math.Sqrt(n);
        return new Interval(mean, mean - half, mean + half);
    }

    /// <summary>The wider of the two intervals (the lower of the lower ends, the higher of the upper ends): what the reading uses.</summary>
    /// <param name="bootstrap">The two-level bootstrap interval (<see cref="Difference"/>).</param>
    /// <param name="seedT">The seed-level t interval (<see cref="SeedT"/>).</param>
    public static Interval Combined(Interval bootstrap, Interval seedT) =>
        new(bootstrap.Mean, Math.Min(bootstrap.Low, seedT.Low), Math.Max(bootstrap.High, seedT.High));

    /// <summary>t at 97.5% for 1 to 10 degrees of freedom.</summary>
    private static readonly double[] TTable = [12.706, 4.303, 3.182, 2.776, 2.571, 2.447, 2.365, 2.306, 2.262, 2.228];

    /// <summary>The p-th quantile of sorted values, linearly interpolated between neighbouring ranks.</summary>
    private static double Percentile(double[] sorted, double p)
    {
        double rank = p * (sorted.Length - 1);
        int lo = (int)Math.Floor(rank), hi = Math.Min(lo + 1, sorted.Length - 1);
        return sorted[lo] + (rank - lo) * (sorted[hi] - sorted[lo]);
    }
}
