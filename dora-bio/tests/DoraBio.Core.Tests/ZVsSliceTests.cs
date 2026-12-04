using DoraBio.Core.Data;
using DoraBio.Core.IO;
using DoraBio.Core.Nn;
using Xunit;

namespace DoraBio.Core.Tests;

/// <summary>
/// Brick 56 (pre-registered in PATHWAY.md, with the note of 2026-12-04): the scoring of z context against per slice. Each
/// patch is denoised exactly as <c>dora-bio denoise</c> denoises a volume (bit for bit, routed pairs included), every slice
/// is scored with CARE's protocol, z-flicker reads known cases, the summary's end slices and left-out patches are what
/// the pre-registration names, and validation reads the patches the trainer held out, in z order.
/// </summary>
[Trait(Bricks.Trait, Bricks.ZVsSlice)]
public class ZVsSliceTests
{
    [Fact]
    public void EachPatchIsDenoisedAsDenoiseDenoisesTheVolumeAndScoredSliceBySlice()
    {
        string dir = TestUtil.TempDirectory();
        try
        {
            const int slices = 5;
            // Slices 1 and 3 have noise correlated between pixels: the noise check flags them alone, but the patch's majority
            // (brick 41's rule) says independent, so routing per slice would send them elsewhere.
            var noisy = Enumerable.Range(0, slices).Select(z => z % 2 == 1 ? Blurred(TestUtil.RandomImage(64, 64, 300 + z)) : TestUtil.RandomImage(64, 64, 300 + z)).ToList();
            var clean = Enumerable.Range(0, slices).Select(z => TestUtil.RandomImage(64, 64, 400 + z)).ToList();
            Assert.Equal([false, true, false, true, false], noisy.Select(FrameDenoiser.LooksCorrelated));
            var planes = new List<FmdDataset.PlannedPair>();
            for (int z = 0; z < slices; z++)
            {
                string n = Path.Combine(dir, $"n_{z}.tif"), c = Path.Combine(dir, $"c_{z}.tif");
                File.WriteAllBytes(n, TiffCodec.Encode(noisy[z], TiffSampleType.Float32));
                File.WriteAllBytes(c, TiffCodec.Encode(clean[z], TiffSampleType.Float32));
                planes.Add(new FmdDataset.PlannedPair(n, c, "set/7", $"set/00007__z{z:00}.tif"));
            }
            foreach (var denoiser in Denoisers())
            {
                // The streaming stack path (what denoise runs on a volume) against the benchmark's own.
                using var stack = ImageStack.FromTiff(new TiffStackReader(new MemoryStream(TiffCodec.EncodeStack(noisy, TiffSampleType.Float32,
                    tags: new TiffPageTags { Description = $"ImageJ=1.54f\nimages={slices}\nslices={slices}\n" }))));
                var streamed = Stream(denoiser, stack);
                var outputs = VolumeBenchmark.Denoise(noisy, denoiser, out bool? correlated);
                for (int z = 0; z < slices; z++) Assert.Equal(streamed[z], outputs[z].Pixels);
                Assert.Equal(denoiser.CorrelatedNet is null ? null : false, correlated);

                var (scores, patches) = VolumeBenchmark.Evaluate([("set/7", planes)], denoiser);
                Assert.Equal(Enumerable.Range(0, slices), scores.Select(s => s.Z));
                for (int z = 0; z < slices; z++)
                {
                    var reference = ExtBenchmark.NormalizeReference(clean[z]);
                    Assert.Equal(ExtBenchmark.Score(outputs[z], reference).Psnr, scores[z].MethodPsnr);
                    Assert.Equal(ExtBenchmark.Score(noisy[z], reference).Psnr, scores[z].NoisyPsnr);
                    Assert.Equal($"n_{z}.tif", scores[z].Image);
                }
                Assert.Equal(VolumeBenchmark.Flicker(outputs, clean), Assert.Single(patches).Flicker);
                Assert.Equal(correlated, patches[0].Correlated);
            }

            // A T model steps along time, not Z: refused rather than scored as if it were a z-context model.
            var t = new FrameDenoiser(DenoisingNet.Create(new NetConfig(4, [1, 2, 1]) with { InputFrames = 3 }, 1));
            Assert.Contains("time", Assert.Throws<ArgumentException>(() => VolumeBenchmark.Evaluate([("set/7", planes)], t)).Message);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void ZFlickerReadsKnownCases()
    {
        const int slices = 6, w = 20, h = 10;
        var pattern = Enumerable.Range(0, w * h).Select(i => (float)(i % 37) + 3f).ToArray();
        var references = Enumerable.Range(0, slices).Select(_ => new GrayImage(w, h, (float[])pattern.Clone())).ToList();

        // An affine copy of the reference doesn't flicker, at any gain and offset.
        var affine = references.Select(r => new GrayImage(w, h, r.Pixels.Select(v => 2.5f * v - 7f).ToArray())).ToList();
        Assert.True(VolumeBenchmark.Flicker(affine, references) < 1e-9);

        // An offset per slice, zero on average: the fit's gain is var(P) / (var(P) + var(c)), the residual a·c_z, and the
        // flicker a·sd(c) over the reference's 1st-to-99th percentile range.
        double[] c = [1.5, -1.5, 0.75, -0.75, 2, -2];
        var shifted = references.Select((r, z) => new GrayImage(w, h, r.Pixels.Select(v => v + (float)c[z]).ToArray())).ToList();
        double meanP = pattern.Average(v => (double)v), varP = pattern.Average(v => (v - meanP) * (v - meanP));
        double varC = c.Average(v => v * v), a = varP / (varP + varC);
        var sorted = references.SelectMany(r => r.Pixels).OrderBy(v => v).ToArray();
        double range = sorted[(int)(0.99 * (sorted.Length - 1))] - sorted[(int)(0.01 * (sorted.Length - 1))];
        double expected = a * Math.Sqrt(varC) / range;
        Assert.Equal(expected, VolumeBenchmark.Flicker(shifted, references), 9);

        // The match removes the output's units: scaling the flickering output changes nothing.
        var scaled = shifted.Select(s => new GrayImage(w, h, s.Pixels.Select(v => 4f * v + 100f).ToArray())).ToList();
        Assert.Equal(VolumeBenchmark.Flicker(shifted, references), VolumeBenchmark.Flicker(scaled, references), 6);

        Assert.Throws<ArgumentException>(() => VolumeBenchmark.Flicker(shifted.Take(5).ToList(), references));
    }

    [Fact]
    public void TheSummaryReadsEndSlicesAndLeavesPatchesOut()
    {
        // Two patches of 4 slices: method PSNR = 10·patch + z, noisy = method − 1; flicker 0.01 and 0.03.
        var slices = new List<SliceScore>();
        for (int p = 1; p <= 2; p++)
            for (int z = 0; z < 4; z++) slices.Add(new SliceScore($"{p}_{z}.tif", $"set/{p}", z, 10 * p + z - 1, 10 * p + z));
        var patches = new List<PatchScore> { new("set/1", 4, null, 0.01), new("set/2", 4, null, 0.03) };

        var all = VolumeBenchmark.Summarize(slices, patches);
        Assert.Equal((2, 8), (all.Patches, all.Slices));
        Assert.Equal(16.5, all.Method, 12);            // (10 + 11 + 12 + 13 + 20 + 21 + 22 + 23) / 8
        Assert.Equal(16.5, all.End, 12);               // (10 + 13 + 20 + 23) / 4: only z = 0 and z = 3
        Assert.Equal(15.5, all.NoisyEnd, 12);
        Assert.Equal(0.02, all.Flicker, 12);

        var kept = VolumeBenchmark.Summarize(slices, patches, new HashSet<string> { "set/2" });
        Assert.Equal((1, 4), (kept.Patches, kept.Slices));
        Assert.Equal(11.5, kept.Method, 12);
        Assert.Equal(11.5, kept.End, 12);
        Assert.Equal(0.01, kept.Flicker, 12);

        // A patch whose end slices score lower than its middle ones: the end-slice mean reads them only.
        slices[0] = slices[0] with { MethodPsnr = 0 };
        Assert.Equal((0 + 13 + 20 + 23) / 4.0, VolumeBenchmark.Summarize(slices, patches).End, 12);
        Assert.Throws<ArgumentException>(() => VolumeBenchmark.Summarize(slices, patches, new HashSet<string> { "set/1", "set/2" }));
    }

    [Fact]
    public void ValidationVolumesAreTheHeldOutPatchesInZOrder()
    {
        var dataset = ExtDatasets.Get("mdc25-tribolium-2d");
        string root = TestUtil.TempDirectory();
        try
        {
            var tiny = TiffCodec.Encode(TestUtil.RandomImage(4, 4, 1), TiffSampleType.Float32);
            foreach (string folder in new[] { dataset.TrainNoisy, dataset.TrainClean! })
            {
                string d = Path.Combine(root, dataset.Name, folder);
                Directory.CreateDirectory(d);
                for (int g = 1; g <= 20; g++)
                    for (int z = 0; z < 3; z++) File.WriteAllBytes(Path.Combine(d, $"{g:00000}__z{z:00}.tif"), tiny);
            }
            foreach (int seed in new[] { 2026, 2027, 2028 })
            {
                var plan = ExtDatasets.ValidationPlan(root, dataset, seed);
                var volumes = ExtDatasets.ValidationVolumes(root, dataset, seed);
                Assert.Equal(4, volumes.Count);                                       // 20% of 20 patches
                Assert.Equal(plan.Select(p => p.GroupId).Distinct().Order(StringComparer.Ordinal), volumes.Select(v => v.Group));
                foreach (var (group, planes) in volumes)
                {
                    Assert.Equal(["__z00", "__z01", "__z02"], planes.Select(p => Path.GetFileNameWithoutExtension(p.NoisyPath)[^5..]));
                    Assert.Single(planes.Select(p => Path.GetFileName(p.NoisyPath)[..5]).Distinct());
                    Assert.All(planes, p => Assert.Equal(group, p.GroupId));
                    Assert.All(planes, p => Assert.Equal(Path.GetFileName(p.NoisyPath), Path.GetFileName(p.CleanPath)));
                }
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>A 2 × 2 box mean (wrapping at the edges): neighbouring pixels share noise.</summary>
    private static GrayImage Blurred(GrayImage image)
    {
        int w = image.Width, h = image.Height;
        var p = image.Pixels;
        var output = new float[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                output[y * w + x] = (p[y * w + x] + p[y * w + (x + 1) % w] + p[(y + 1) % h * w + x] + p[(y + 1) % h * w + (x + 1) % w]) / 4;
        return new GrayImage(w, h, output);
    }

    /// <summary>A per-slice model, a z-context model and a routed z-context pair, each with perturbed weights.</summary>
    private static IEnumerable<FrameDenoiser> Denoisers()
    {
        static DenoisingNet Net(NetConfig config, int seed)
        {
            var net = DenoisingNet.Create(config, seed);
            var rng = new Random(seed);
            for (int i = 0; i < net.ParameterCount; i++) net.Parameters[i] += (rng.NextSingle() - 0.5f) * 0.1f;
            return net;
        }
        yield return new FrameDenoiser(Net(new NetConfig(4, [1, 2, 1]), 1), tileCore: 16);
        yield return new FrameDenoiser(Net(NetConfig.ZContext(new NetConfig(4, [1, 2, 1])), 2), tileCore: 16);
        yield return new FrameDenoiser(Net(NetConfig.ZContext(NetConfig.UNet(4, 2)), 3), Net(NetConfig.ZContext(new NetConfig(4, [1, 2, 1])), 4), tileCore: 16);
    }

    private static List<float[]> Stream(FrameDenoiser denoiser, ImageStack input)
    {
        using var stream = new MemoryStream();
        using (var output = new TiffStackWriter(stream, TiffSampleType.Float32, leaveOpen: true))
            Assert.Equal(input.PlaneCount, BatchDenoising.DenoiseStack(denoiser, input, output));
        using var written = new TiffStackReader(new MemoryStream(stream.ToArray()));
        return Enumerable.Range(0, written.PageCount).Select(p => written.ReadPage(p).Pixels).ToList();
    }
}
