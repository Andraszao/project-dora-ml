using Doryn.Weights;

namespace Doryn.Training;

/// <summary>One export compared between a horizon run and Pass 2's run of the same arm and seed.</summary>
/// <param name="Step">Steps taken before the export.</param>
/// <param name="Averaged">The averaged weights (else the raw ones).</param>
/// <param name="FirstDifference">The first byte offset where the files differ outside their provenance and header
/// CRC, or null when they don't.</param>
public readonly record struct ForkComparison(long Step, bool Averaged, long? FirstDifference)
{
    /// <summary>Whether the two exports hold the same weights and header.</summary>
    public bool Equal => FirstDifference is null;
}

/// <summary>
/// Tier 4's fork check (PATHWAY §12, 2026-12-21). Up to step 1,820 a horizon run's data, seed, rate and stages are Pass
/// 2's, so its exports there are expected to equal Pass 2's run of the same arm and seed; if they don't, the pilot stops
/// until the cause is found. Two exports are compared byte for byte except the two header fields that must differ:
/// the provenance (it names N and the schedule) and the header's CRC, which covers it. The tensor table, with each
/// tensor's CRC, and every payload byte must agree. This is a query: it reads two files' bytes and changes nothing.
/// </summary>
public static class HorizonFork
{
    /// <summary>The steps compared: the exports both runs take, up to <see cref="Horizon.ForkStep"/>.</summary>
    public static long[] Steps =>
        [.. CheckpointSchedule.Steps(Horizon.Pass2Steps).Intersect(Horizon.Exports(Horizon.Steps)).Where(s => s <= Horizon.ForkStep).Order()];

    /// <summary>
    /// The first byte offset where two .dwt files differ outside the header's provenance and CRC fields, or null when
    /// they don't. Files of different lengths differ at the shorter one's length, or earlier.
    /// </summary>
    public static long? FirstDifference(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        int n = Math.Min(a.Length, b.Length);
        int from = 0;
        foreach (var (start, end) in Ignored(n).Append((n, n)))
        {
            int common = a[from..start].CommonPrefixLength(b[from..start]);
            if (common < start - from) return from + common;
            from = end;
        }
        return a.Length == b.Length ? null : n;
    }

    /// <summary>The header's provenance and CRC fields, as [start, end) ranges within the first <paramref name="n"/> bytes.</summary>
    private static IEnumerable<(int Start, int End)> Ignored(int n)
    {
        foreach (var (start, length) in new[] { (WeightFileFormat.OffProvenance, WeightFileFormat.ProvenanceBytes), (WeightFileFormat.OffHeaderCrc, 4) })
            if (start < n) yield return (start, Math.Min(n, start + length));
    }

    /// <summary>
    /// Compares one export: both files must be valid .dwt files whose provenance is the one each run writes
    /// (<see cref="Trainer.ProvenanceOf"/>), so neither can be another run's.
    /// </summary>
    /// <exception cref="DataException">A file's provenance isn't its run's.</exception>
    public static ForkComparison Compare(byte[] horizon, byte[] pass2, TrainerOptions horizonRun, TrainerOptions pass2Run, long step, bool averaged)
    {
        foreach (var (bytes, run) in new[] { (horizon, horizonRun), (pass2, pass2Run) })
        {
            using var file = WeightFile.FromBytes(bytes);
            string expected = Trainer.ProvenanceOf(run, step, averaged);
            if (file.Weights.Provenance != expected)
                throw new DataException($"an export of step {step} has provenance '{file.Weights.Provenance}', not '{expected}'");
        }
        return new ForkComparison(step, averaged, FirstDifference(horizon, pass2));
    }
}
