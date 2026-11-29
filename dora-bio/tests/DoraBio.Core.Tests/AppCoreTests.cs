using DoraBio.Core.Data;
using DoraBio.Core.IO;
using DoraBio.Core.Nn;
using DoraBio.Core.Training;
using Xunit;

namespace DoraBio.Core.Tests;

/// <summary>Brick 42: the core pieces the app shows and saves with (the app itself is tested headless by gate 42).</summary>
[Trait(Bricks.Trait, Bricks.App)]
public class AppCoreTests
{
    [Fact]
    public void TheViewerReadsOnePlaneAtATimeOnOneSharedScale()
    {
        // imagej_tzc.tif (tifffile): T=2, Z=3, C=2 planes of 5 × 4; pixel (0, 0) of the plane at (t, z, c) is 1000t + 100z + 10c + 1.
        using var viewer = StackViewer.Open(TestUtil.Fixture("imagej_tzc.tif"));
        Assert.Equal((12, 5, 4), (viewer.PlaneCount, viewer.Width, viewer.Height));
        Assert.Equal("T 1/2 · Z 1/3 · C 1/2", viewer.PlaneLabel(0));
        Assert.Equal("T 2/2 · Z 3/3 · C 2/2", viewer.PlaneLabel(11));
        Assert.Equal("T 1/2 · Z 2/3 · C 1/2", viewer.PlaneLabel(2));   // channels fastest, then slices
        Assert.Equal(1000 + 200 + 10 + 1, viewer.RawUnits(11).Pixels[0]);
        // One map for every plane, so brighter planes look brighter rather than being normalized away.
        var map = viewer.Map;
        Assert.Equal(Normalization.Apply(viewer.RawUnits(7), map).Pixels, viewer.Raw(7).Pixels);
        Assert.True(viewer.Raw(11).Pixels[0] > viewer.Raw(0).Pixels[0] + 1);
        Assert.False(viewer.HasOutputs);
        Assert.Null(viewer.Denoised(0));
        Assert.Null(viewer.Residual(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => viewer.Raw(12));
        Assert.Contains("T=2 × Z=3 × C=2", viewer.Describe());

        // A single image has no axes to label.
        using var single = StackViewer.Open(TestUtil.Fixture("gray16.tif"));
        Assert.Equal((1, ""), (single.PlaneCount, single.PlaneLabel(0)));
        // An OME-XML stack needs its axes, as everywhere else; given them, it opens.
        Assert.Throws<NotSupportedException>(() => StackViewer.Open(TestUtil.Fixture("ome_z4.tif")));
        using var volume = StackViewer.Open(TestUtil.Fixture("ome_z4.tif"), "ZYX");
        Assert.Equal(("Z 4/4", "ZYX"), (volume.PlaneLabel(3), volume.Axes));
    }

    [Fact]
    public void OutputsAndTheResidualShareTheInputsScaleAndOrder()
    {
        string dir = TestUtil.TempDirectory();
        try
        {
            string input = Path.Combine(dir, "movie.tif"), output = Path.Combine(dir, "out.tif"), baseline = Path.Combine(dir, "base.tif");
            var frames = SyntheticFluorescence.GenerateSequence(48, 40, 4, seed: 3).Select(f => f.Noisy).ToList();
            File.WriteAllBytes(input, TiffCodec.EncodeStack(frames, TiffSampleType.UInt16));
            var denoiser = new FrameDenoiser(DenoisingNet.Create(new NetConfig(4, [1, 1]), 3), tileCore: 32);
            BatchDenoising.DenoiseFile(denoiser, input, output, baseline);

            using var viewer = StackViewer.Open(input);
            viewer.AttachOutputs(output, baseline);
            Assert.True(viewer.HasOutputs);
            using var written = TiffStackReader.Open(output);
            for (int p = 0; p < 4; p++)
            {
                Assert.Equal(Normalization.Apply(written.ReadPage(p), viewer.Map).Pixels, viewer.Denoised(p)!.Pixels);
                var (residual, bound) = viewer.Residual(p)!.Value;
                var raw = viewer.Raw(p);
                var denoised = viewer.Denoised(p)!;
                for (int i = 0; i < raw.Length; i += 97) Assert.Equal(raw.Pixels[i] - denoised.Pixels[i], residual.Pixels[i]);
                // The bound is the 99th percentile of |residual|: about 1% of pixels lie beyond it.
                int beyond = residual.Pixels.Count(v => Math.Abs(v) > bound);
                Assert.InRange(beyond, 1, (int)(0.02 * residual.Length));
            }
            Assert.NotNull(viewer.Baseline(2));
            viewer.DetachOutputs();
            Assert.False(viewer.HasOutputs);
            // Outputs of another stack (wrong page count) are refused, not shown against the wrong planes.
            string other = Path.Combine(dir, "other.tif");
            File.WriteAllBytes(other, TiffCodec.EncodeStack(frames.Take(3).ToList(), TiffSampleType.Float32));
            Assert.Throws<InvalidDataException>(() => viewer.AttachOutputs(other, null));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SavingNeverOverwritesTheInputAndTheReportGoesBesideTheOutput()
    {
        string input = Path.Combine(TestUtil.TempDirectory(), "WT_GFP&RFP #2.tif");
        string output = SaveTargets.DefaultOutput(input);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(input)!, "WT_GFP&RFP #2_denoised.tif"), output);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(input)!, "WT_GFP&RFP #2_denoised_report.html"), SaveTargets.ReportFor(output));
        Assert.Null(SaveTargets.Refusal(input, output));
        Assert.Contains("overwrite the raw data", SaveTargets.Refusal(input, input));
        Assert.Contains("overwrite the raw data", SaveTargets.Refusal(input, Path.Combine(Path.GetDirectoryName(input)!, ".", "WT_GFP&RFP #2.tif")));
        Assert.Contains(".tif", SaveTargets.Refusal(input, Path.ChangeExtension(output, ".png")));
        Assert.Null(SaveTargets.Refusal(input, Path.ChangeExtension(output, ".TIFF")));
    }

    [Fact]
    public void AdaptationGoesToTheNetworkTheNoiseRoutesToAndKeepsEachOnesOptimizer()
    {
        var image = Normalization.Apply(SyntheticFluorescence.Generate(64, 64, seed: 2).Noisy,
            Normalization.FromPercentiles(SyntheticFluorescence.Generate(64, 64, seed: 2).Noisy.Pixels));
        var main = DenoisingNet.Create(new NetConfig(4, [1, 2, 1]), seed: 1);
        var correlated = DenoisingNet.Create(new NetConfig(4, [1, 2, 1]), seed: 2);
        var mainBefore = (float[])main.Parameters.Clone();
        var correlatedBefore = (float[])correlated.Parameters.Clone();

        var pair = new RoutedAdaptation(main, correlated);
        var first = pair.Adapt(image, correlatedNoise: false, steps: 2);
        Assert.Equal((NoiseKind.Independent, false, 2), (first.Network, first.StructuredBlindSpots, first.Losses.Count));
        Assert.NotEqual(mainBefore, main.Parameters);
        Assert.Equal(correlatedBefore, correlated.Parameters);
        var second = pair.Adapt(image, correlatedNoise: true, steps: 3);
        Assert.Equal((NoiseKind.Correlated, true), (second.Network, second.StructuredBlindSpots));
        Assert.NotEqual(correlatedBefore, correlated.Parameters);
        pair.Adapt(image, correlatedNoise: false, steps: 1);
        // Each network's Adam carries on from its own last step (rule 6), and nothing is held between clicks.
        Assert.Equal((3L, 3L), (pair.StepsOf(NoiseKind.Independent), pair.StepsOf(NoiseKind.Correlated)));
        Assert.Equal(0, pair.WorkspacesHeld);

        // Without a second network, correlated noise adapts the main one with structured blind spots.
        var single = new RoutedAdaptation(main, null);
        var alone = single.Adapt(image, correlatedNoise: true, steps: 1);
        Assert.Equal((NoiseKind.Independent, true), (alone.Network, alone.StructuredBlindSpots));
        // A new sample or model gets a new object: its optimizer starts at step 0.
        Assert.Equal(1L, single.StepsOf(NoiseKind.Independent));
        Assert.Throws<ArgumentException>(() => single.Adapt(new GrayImage(12, 12), false, 1));
    }

    [Fact]
    public void TheReportNamesTheModelThatMadeTheOutputEvenAfterItIsAdapted()
    {
        // The app keeps a run's report data and writes it again beside a saved copy: a model adapted in between must not
        // change the hash the report gives for this output.
        string dir = TestUtil.TempDirectory();
        try
        {
            string input = Path.Combine(dir, "in.tif"), output = Path.Combine(dir, "out.tif");
            File.WriteAllBytes(input, TiffCodec.Encode(TestUtil.RandomImage(40, 32, 5), TiffSampleType.Float32));
            var net = DenoisingNet.Create(new NetConfig(4, [1, 1]), seed: 3);
            string hash = WeightsFile.ContentHash(net);
            var outcome = Pipeline.Denoise(new DenoiseRequest
            {
                Input = input, Output = output, TileCore = 16, Report = Path.Combine(dir, "r.html"),
                Model = new LoadedModel(net, new ModelInfo(net.Config, "2.0.0-bio", "test", DateTime.UnixEpoch)),
            });
            var data = Assert.IsType<DenoiseReportData>(outcome.Report);
            net.Parameters[0] += 1;   // adapted afterwards
            string copy = Path.Combine(dir, "saved.tif");
            File.Copy(output, copy);
            string html = DenoiseReport.Render(data with { Output = copy });
            Assert.Contains(hash, html);
            Assert.DoesNotContain(WeightsFile.ContentHash(net), html);
            Assert.Contains(System.Net.WebUtility.HtmlEncode(Path.GetFullPath(copy)), html);
            Assert.Null(Pipeline.Denoise(new DenoiseRequest
            {
                Input = input, Output = output, TileCore = 16, Model = new LoadedModel(net, data.Model.Info),
            }).Report);   // no report asked for, none gathered
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ProgressComesPlaneByPlaneForAFileAndFileByFileForAFolder()
    {
        // The app's progress bar (brick 42) counts what the pipeline has finished: planes of one file, files of a folder.
        string dir = TestUtil.TempDirectory();
        try
        {
            var frames = SyntheticFluorescence.GenerateSequence(32, 32, 4, seed: 2).Select(f => f.Noisy).ToList();
            string stack = Path.Combine(dir, "stack.tif");
            File.WriteAllBytes(stack, TiffCodec.EncodeStack(frames, TiffSampleType.UInt16));
            var net = DenoisingNet.Create(new NetConfig(4, [1, 1]), seed: 3);
            var model = new LoadedModel(net, new ModelInfo(net.Config, "2.0.0-bio", "test", DateTime.UnixEpoch));
            var seen = new List<(int Done, int Total)>();
            Pipeline.Denoise(new DenoiseRequest { Input = stack, Output = Path.Combine(dir, "out.tif"), Model = model, TileCore = 16 },
                onProgress: (done, total) => seen.Add((done, total)));
            Assert.Equal([(1, 4), (2, 4), (3, 4), (4, 4)], seen);

            string folder = Path.Combine(dir, "folder");
            Directory.CreateDirectory(folder);
            for (int i = 0; i < 3; i++) File.WriteAllBytes(Path.Combine(folder, $"f{i}.tif"), TiffCodec.Encode(frames[i], TiffSampleType.UInt16));
            seen.Clear();
            Pipeline.Denoise(new DenoiseRequest { Input = folder, Output = Path.Combine(dir, "folder_out"), Model = model, TileCore = 16 },
                onProgress: (done, total) => seen.Add((done, total)));
            Assert.Equal([(1, 3), (2, 3), (3, 3)], seen);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
