using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace DoraBio.Core.Data;

/// <summary>A test patch that shares voxels with a training-split patch (<see cref="OverlapAudit"/>).</summary>
/// <param name="Test">The test patch's name.</param>
/// <param name="Train">The training-split patch's name.</param>
/// <param name="Dx">Where the shared voxels sit in the training patch relative to the test patch, along x …</param>
/// <param name="Dy">… along y …</param>
/// <param name="Dz">… and along z (training position minus test position).</param>
/// <param name="Runs">Shared 16-voxel runs at that offset.</param>
public sealed record PatchOverlap(string Test, string Train, int Dx, int Dy, int Dz, int Runs);

/// <summary>What <see cref="OverlapAudit.Run"/> found.</summary>
/// <param name="TestPatches">Test patches audited.</param>
/// <param name="TrainPatches">Training-split patches they were compared with.</param>
/// <param name="TestRuns">Non-constant 16-voxel runs indexed in the test patches.</param>
/// <param name="Overlaps">Every (test patch, training patch, offset) with at least <see cref="OverlapAudit.MinRuns"/> shared runs,
/// ordered by test name, then training name, then offset.</param>
public sealed record OverlapReport(int TestPatches, int TrainPatches, long TestRuns, IReadOnlyList<PatchOverlap> Overlaps)
{
    /// <summary>Test patches that overlap at least one training-split patch.</summary>
    public IReadOnlyList<string> OverlappingTest => Overlaps.Select(o => o.Test).Distinct().Order(StringComparer.Ordinal).ToList();
}

/// <summary>
/// Brick 55's overlap audit (pre-registered 2026-12-03; reported, not a gate). MDC25 records no source volume for its
/// patches, so two patches may be crops of one volume and share voxels. Overlapping crops share bit-identical noisy voxels,
/// so a test patch counts as overlapping a training-split patch when at least <see cref="MinRuns"/> runs of
/// <see cref="RunLength"/> voxels along x of its noisy data occur in that patch at the same relative offset (dx, dy, dz).
/// Runs of one repeated value (clipped or padded areas) don't count. Exact: every run of every patch is compared, a
/// 64-bit hash only finds candidates, and each candidate is compared bit for bit.
/// </summary>
public static class OverlapAudit
{
    /// <summary>Voxels in a run along x.</summary>
    public const int RunLength = 16;

    /// <summary>Shared runs at one offset that make two patches overlap.</summary>
    public const int MinRuns = 2;

    /// <summary>Audits <paramref name="test"/> against <paramref name="train"/> (each patch its slices in z order).</summary>
    /// <param name="test">The test patches, held in memory (their runs are indexed).</param>
    /// <param name="train">The training-split patches, each loaded when compared, in parallel.</param>
    /// <exception cref="ArgumentException">More than 65,535 test patches, or a patch beyond 255 slices or 65,535 pixels a side.</exception>
    public static OverlapReport Run(IReadOnlyList<(string Name, IReadOnlyList<GrayImage> Slices)> test,
        IReadOnlyList<(string Name, Func<IReadOnlyList<GrayImage>> Load)> train)
    {
        if (test.Count > ushort.MaxValue) throw new ArgumentException("At most 65,535 test patches.", nameof(test));
        // Index: every non-constant run of every test patch, as (hash, packed location), sorted by hash.
        var keys = new List<ulong>();
        var locations = new List<ulong>();
        for (int p = 0; p < test.Count; p++)
            ForEachRun(test[p].Slices, (z, y, x, hash) => { keys.Add(hash); locations.Add(Pack(p, z, y, x)); });
        var keyArray = keys.ToArray();
        var locationArray = locations.ToArray();
        Array.Sort(keyArray, locationArray);

        var found = new ConcurrentBag<PatchOverlap>();
        Parallel.For(0, train.Count, q =>
        {
            var slices = train[q].Load();
            var counts = new Dictionary<(int P, int Dx, int Dy, int Dz), int>();
            ForEachRun(slices, (z, y, x, hash) =>
            {
                int at = Array.BinarySearch(keyArray, hash);
                if (at < 0) return;
                while (at > 0 && keyArray[at - 1] == hash) at--;
                var run = Voxels(slices[z], y, x);
                for (; at < keyArray.Length && keyArray[at] == hash; at++)
                {
                    var (p, tz, ty, tx) = Unpack(locationArray[at]);
                    if (!run.SequenceEqual(Voxels(test[p].Slices[tz], ty, tx))) continue;   // a hash collision, not shared voxels
                    var key = (p, x - tx, y - ty, z - tz);
                    counts[key] = counts.GetValueOrDefault(key) + 1;
                }
            });
            foreach (var ((p, dx, dy, dz), n) in counts)
                if (n >= MinRuns) found.Add(new PatchOverlap(test[p].Name, train[q].Name, dx, dy, dz, n));
        });
        var ordered = found.OrderBy(o => o.Test, StringComparer.Ordinal).ThenBy(o => o.Train, StringComparer.Ordinal)
            .ThenBy(o => o.Dz).ThenBy(o => o.Dy).ThenBy(o => o.Dx).ToList();
        return new OverlapReport(test.Count, train.Count, keyArray.LongLength, ordered);
    }

    /// <summary>The run's voxels as their bit patterns.</summary>
    private static ReadOnlySpan<uint> Voxels(GrayImage slice, int y, int x) =>
        MemoryMarshal.Cast<float, uint>(slice.Pixels.AsSpan(y * slice.Width + x, RunLength));

    /// <summary>Calls <paramref name="visit"/> with (z, y, x, hash) for every run of <see cref="RunLength"/> voxels along x that
    /// holds more than one value.</summary>
    private static void ForEachRun(IReadOnlyList<GrayImage> slices, Action<int, int, int, ulong> visit)
    {
        if (slices.Count > byte.MaxValue) throw new ArgumentException("A patch of at most 255 slices.");
        for (int z = 0; z < slices.Count; z++)
        {
            var s = slices[z];
            if (s.Width > ushort.MaxValue || s.Height > ushort.MaxValue) throw new ArgumentException("Slices of at most 65,535 pixels a side.");
            for (int y = 0; y < s.Height; y++)
                for (int x = 0; x + RunLength <= s.Width; x++)
                {
                    var run = Voxels(s, y, x);
                    if (!run.ContainsAnyExcept(run[0])) continue;   // one repeated value: doesn't count
                    ulong h = 14695981039346656037UL;
                    foreach (uint v in run) h = (h ^ v) * 1099511628211UL;
                    h ^= h >> 31;   // spread the FNV-1a hash's high bits before sorting
                    visit(z, y, x, h * 0x9E3779B97F4A7C15UL);
                }
        }
    }

    private static ulong Pack(int p, int z, int y, int x) => ((ulong)(uint)p << 48) | ((ulong)(uint)z << 40) | ((ulong)(uint)y << 20) | (uint)x;

    private static (int P, int Z, int Y, int X) Unpack(ulong v) =>
        ((int)(v >> 48), (int)((v >> 40) & 0xFF), (int)((v >> 20) & 0xFFFFF), (int)(v & 0xFFFFF));
}
