using DoraBio.Core.Data;
using DoraBio.Core.IO;
using DoraBio.Core.Nn;

namespace DoraBio.Core;

/// <summary>One slice's scores (brick 56): CARE's protocol on the slice as its own image.</summary>
/// <param name="Image">The slice's file name (as <c>ext-eval</c> names it, so the two can be joined).</param>
/// <param name="Patch">The patch (volume) the slice belongs to.</param>
/// <param name="Z">The slice's index in its patch, 0 … N − 1.</param>
/// <param name="NoisyPsnr">PSNR (dB) of the brightness-matched noisy slice against its normalized reference.</param>
/// <param name="MethodPsnr">PSNR (dB) of the brightness-matched output.</param>
public sealed record SliceScore(string Image, string Patch, int Z, double NoisyPsnr, double MethodPsnr);

/// <summary>One patch's readout (brick 56).</summary>
/// <param name="Patch">The patch (volume) name.</param>
/// <param name="Slices">Its number of slices.</param>
/// <param name="Correlated">The routing decision for the patch (null without a second model).</param>
/// <param name="Flicker">z-flicker: the population standard deviation over the slices of (matched output's slice mean −
/// reference's slice mean), one least-squares affine match per patch in raw units, as a fraction of the 1st-to-99th
/// percentile range of the patch reference's voxels.</param>
public sealed record PatchScore(string Patch, int Slices, bool? Correlated, double Flicker);

/// <summary>
/// Brick 56's scoring of a model on 3D patches (pre-registered in PATHWAY.md, e8f6e01, with the note of 2026-12-04):
/// each patch denoised as <c>dora-bio denoise</c> denoises that volume, then every slice scored with CARE's protocol
/// (<see cref="ExtBenchmark.Score"/>, as brick 38 scored Tribolium's slices), and each patch's z-flicker measured as brick
/// 40 measured flicker along time.
/// <list type="bullet">
/// <item><b>As <c>denoise</c> would:</b> a per-slice model takes each slice alone; a z-context model takes slice z with
/// z ± 1 mirrored at the ends (<see cref="Sequences.NeighbourIndices"/>, the same planes the streaming path reads); a routed
/// pair gets one routing decision per patch, brick 41's rule for a stack (<see cref="BatchDenoising.Verdict"/>).</item>
/// <item><b>z-flicker:</b> a model whose output brightness drifts from slice to slice where the reference's doesn't shows
/// it here; a per-slice match (CARE's protocol) would remove exactly that, since a least-squares match with an offset
/// equalizes the means, so the match is one affine fit over the whole patch.</item>
/// </list>
/// Deterministic: patches are scored in parallel, but each slice's result depends only on its own planes.
/// </summary>
public static class VolumeBenchmark
{
    /// <summary>Scores <paramref name="denoiser"/> on every patch.</summary>
    /// <param name="volumes">Patches, each with its planes in z order (noisy and clean paths).</param>
    /// <param name="denoiser">A per-slice or z-context model, optionally a routed pair.</param>
    /// <exception cref="ArgumentException">A T model (it steps along time, not Z), or a patch without references.</exception>
    public static (List<SliceScore> Slices, List<PatchScore> Patches) Evaluate(
        IReadOnlyList<(string Group, List<FmdDataset.PlannedPair> Planes)> volumes, FrameDenoiser denoiser)
    {
        var config = denoiser.Net.Config;
        if (config.WindowFrames > 1 && !config.AlongZ)
            throw new ArgumentException("This model steps along time (T): brick 56 scores per-slice and z-context models.");
        var slices = new List<SliceScore>[volumes.Count];
        var patches = new PatchScore[volumes.Count];
        Parallel.For(0, volumes.Count, WorkspacePool.OnePerCore(), v =>
        {
            var (group, planes) = volumes[v];
            if (planes.Any(p => p.CleanPath.Length == 0)) throw new ArgumentException($"Patch '{group}' has no references.");
            var noisy = planes.Select(p => ImageLoader.Load(p.NoisyPath)).ToArray();
            var clean = planes.Select(p => ImageLoader.Load(p.CleanPath)).ToArray();
            var outputs = Denoise(noisy, denoiser, out bool? correlated);
            var scores = new List<SliceScore>(noisy.Length);
            for (int z = 0; z < noisy.Length; z++)
            {
                var reference = ExtBenchmark.NormalizeReference(clean[z]);
                scores.Add(new SliceScore(Path.GetFileName(planes[z].NoisyPath), group, z, ExtBenchmark.Score(noisy[z], reference).Psnr, ExtBenchmark.Score(outputs[z], reference).Psnr));
            }
            slices[v] = scores;
            patches[v] = new PatchScore(group, noisy.Length, correlated, Flicker(outputs, clean));
        });
        return (slices.SelectMany(s => s).ToList(), patches.ToList());
    }

    /// <summary>
    /// A patch denoised as <c>dora-bio denoise</c> denoises a volume of these slices: one routing decision for the patch,
    /// then each slice alone (per-slice model) or with z ± 1 mirrored at the ends (z-context model).
    /// </summary>
    /// <param name="slices">The patch's noisy slices in z order, raw units.</param>
    /// <param name="denoiser">The model (or routed pair).</param>
    /// <param name="correlated">The routing decision (null without a second model).</param>
    public static GrayImage[] Denoise(IReadOnlyList<GrayImage> slices, FrameDenoiser denoiser, out bool? correlated)
    {
        correlated = BatchDenoising.Verdict(denoiser, slices.Count, z => slices[z]).Correlated;
        var outputs = new GrayImage[slices.Count];
        for (int z = 0; z < slices.Count; z++)
        {
            GrayImage[]? context = denoiser.Net.Config.AlongZ ? Sequences.NeighbourIndices(z, slices.Count).Select(i => slices[i]).ToArray() : null;
            outputs[z] = denoiser.Denoise(slices[z], context, false, default, correlated).Output;
        }
        return outputs;
    }

    /// <summary>
    /// z-flicker of one patch: fit a·output + b to the reference over every voxel (least squares, raw units), then the
    /// population standard deviation over slices of a·mean(output_z) + b − mean(reference_z), divided by the reference
    /// voxels' 1st-to-99th percentile range (the index rule of brick 40's readout: sorted[⌊q·(n − 1)⌋]).
    /// </summary>
    /// <param name="outputs">The output slices, any units.</param>
    /// <param name="references">The reference slices, raw units.</param>
    /// <exception cref="ArgumentException">Different slice counts or sizes.</exception>
    public static double Flicker(IReadOnlyList<GrayImage> outputs, IReadOnlyList<GrayImage> references)
    {
        if (outputs.Count != references.Count || outputs.Count == 0) throw new ArgumentException("One output per reference slice.");
        int n = outputs.Count, plane = references[0].Length;
        double sx = 0, sy = 0, sxx = 0, sxy = 0;
        var meanOut = new double[n];
        var meanRef = new double[n];
        var voxels = new float[n * plane];
        for (int z = 0; z < n; z++)
        {
            float[] o = outputs[z].Pixels, r = references[z].Pixels;
            if (o.Length != plane || r.Length != plane) throw new ArgumentException("Every slice must have the same size.");
            double so = 0, sr = 0;
            for (int i = 0; i < plane; i++)
            {
                double x = o[i], y = r[i];
                so += x; sr += y;
                sxx += x * x; sxy += x * y;
            }
            sx += so; sy += sr;
            meanOut[z] = so / plane;
            meanRef[z] = sr / plane;
            Array.Copy(r, 0, voxels, z * plane, plane);
        }
        double count = (double)n * plane;
        double varX = sxx / count - sx / count * (sx / count), cov = sxy / count - sx / count * (sy / count);
        double a = varX > 0 ? cov / varX : 0, b = (sy - a * sx) / count;
        var residual = new double[n];
        for (int z = 0; z < n; z++) residual[z] = a * meanOut[z] + b - meanRef[z];
        double mean = residual.Average();
        double sd = Math.Sqrt(residual.Sum(d => (d - mean) * (d - mean)) / n);
        Array.Sort(voxels);
        double range = voxels[(int)(0.99 * (voxels.Length - 1))] - voxels[(int)(0.01 * (voxels.Length - 1))];
        return sd / Math.Max(1e-30, range);
    }

    /// <summary>
    /// The pre-registered readout of one arm on a set of patches: mean PSNR over every slice and over the end slices (z = 0
    /// and z = N − 1), for the noisy input and the method, and the method's mean z-flicker over patches, optionally leaving
    /// some patches out.
    /// </summary>
    /// <param name="slices">Every slice's scores.</param>
    /// <param name="patches">Every patch's readout.</param>
    /// <param name="leaveOut">Patches to leave out (e.g. the test patches the overlap audit lists), or null.</param>
    /// <exception cref="ArgumentException">No patch is left.</exception>
    public static (int Patches, int Slices, double Noisy, double NoisyEnd, double Method, double End, double Flicker) Summarize(
        IReadOnlyList<SliceScore> slices, IReadOnlyList<PatchScore> patches, IReadOnlySet<string>? leaveOut = null)
    {
        var keptPatches = patches.Where(p => leaveOut is null || !leaveOut.Contains(p.Patch)).ToList();
        var lastZ = keptPatches.ToDictionary(p => p.Patch, p => p.Slices - 1);
        var kept = slices.Where(s => lastZ.ContainsKey(s.Patch)).ToList();
        var ends = kept.Where(s => s.Z == 0 || s.Z == lastZ[s.Patch]).ToList();
        if (kept.Count == 0) throw new ArgumentException("No slices left to summarize.");
        return (keptPatches.Count, kept.Count, kept.Average(s => s.NoisyPsnr), ends.Average(s => s.NoisyPsnr),
            kept.Average(s => s.MethodPsnr), ends.Average(s => s.MethodPsnr), keptPatches.Average(p => p.Flicker));
    }
}
