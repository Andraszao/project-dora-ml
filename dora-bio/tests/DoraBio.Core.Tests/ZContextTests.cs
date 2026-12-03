using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using DoraBio.Core.Data;
using DoraBio.Core.IO;
using DoraBio.Core.Nn;
using DoraBio.Core.Training;
using Xunit;

namespace DoraBio.Core.Tests;

/// <summary>
/// Brick 55 (pre-registered 2026-12-03, PATHWAY.md): z context. A z-context network is a 3-frame network whose planes are
/// a slice and its neighbours along Z: the axis changes which planes it reads, never its arithmetic. Weights format 8 stores
/// the axis and every earlier format is written byte for byte as before; end slices are mirrored without repeating the
/// edge; volumes stream three slices at a time and equal whole-volume inference bit for bit; the two z noise checks read
/// known correlations; and z context learns from the neighbouring slices.
/// </summary>
[Trait(Bricks.Trait, Bricks.ZContext)]
public class ZContextTests
{
    private static readonly DateTime Stamp = new(2026, 11, 27, 0, 0, 0, DateTimeKind.Utc);

    private static NetConfig Dilated3 => new NetConfig(4, [1, 2, 1]) with { InputFrames = 3 };

    [Fact]
    public void Format8RoundTripsItsAxisAndEveryEarlierFormatIsWrittenAsBefore()
    {
        // Formats 2–7, written by the build before brick 55 (e8f6e01) from these networks: SHA-256 of the whole file.
        var before = new (NetConfig Config, int Format, string Sha256, NetContextAxis Axis)[]
        {
            (NetConfig.Default, 2, "5f188eed5eddf645486acd08583fcd4e61aca3e64042bb157f3978546b8cc355", NetContextAxis.None),
            (NetConfig.UNet(4, 1), 2, "eec25185389e43d1d94b86c96ff4e8b7b6f62bf8a1f72d4f3a89eb0d33be8cb4", NetContextAxis.None),
            (NetConfig.UNet(4, 1) with { Conditioning = NetConditioning.NoiseLevel }, 3, "24a79103aec424d0521da783dade86339ae153a8391856c4ec9b81f57114b621", NetContextAxis.None),
            (Dilated3, 4, "f3079e67db3fa98476170a46b4e59cedff043fff7869ee6ef8201d89a754326f", NetContextAxis.T),
            (NetConfig.UNet(4, 1) with { InputFrames = 3 }, 4, "1be0b54dc434780c8518342f5fccff22f4a3d91b479cb4d77181d810fc88f97f", NetContextAxis.T),
            (NetConfig.SkipCentre(new NetConfig(4, [1, 2, 1])), 5, "5d69a8bec7fb217ff29d9328987e35552ffb7b5918d3a3d0c7ea38c180fcdff4", NetContextAxis.T),
            (NetConfig.N2v2(NetConfig.UNet(4, 1)), 6, "d33ef908582a5a9a7a56a74521ae325bebfe757df2213a06a353295e72577fb6", NetContextAxis.None),
            (NetConfig.NafUNet(4, 1), 7, "58ac425878e57a3e154cc7c3ab965c80982c0daa67a8ce408e9543040bc47814", NetContextAxis.None),
        };
        foreach (var (config, format, sha, axis) in before)
        {
            var bytes = WeightsFile.Serialize(DenoisingNet.Create(config, 42), "fixed provenance", Stamp);
            Assert.Equal(format, BitConverter.ToUInt16(bytes, 8));
            Assert.Equal(sha, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
            // Earlier files load as before: single-plane formats as 2D networks, formats 4 and 5 as T (never Z).
            var (loaded, info) = WeightsFile.Load(bytes);
            Assert.Equal(axis, loaded.Config.ContextAxis);
            Assert.False(info.Config.AlongZ);
        }
        // The bundled model (format 2) is a 2D network.
        var bundled = WeightsFile.Load(Path.Combine(ProjectRoot(), "godot", "models", "dora_bio_weights.bin")).Net;
        Assert.Equal(NetContextAxis.None, bundled.Config.ContextAxis);

        // Z networks: the dilated network and the residual U-Net, written as format 8 with the axis byte after the frames.
        foreach (var config in new[] { NetConfig.ZContext(new NetConfig(4, [1, 2, 1])), NetConfig.ZContext(NetConfig.UNet(4, 1)) })
        {
            var net = DenoisingNet.Create(config, 7);
            var file = WeightsFile.Serialize(net, "z", Stamp);
            Assert.Equal(8, BitConverter.ToUInt16(file, 8));
            var (loaded, info) = WeightsFile.Load(file);
            Assert.Equal(config, info.Config);
            Assert.Equal((NetContextAxis.Z, 3), (loaded.Config.ContextAxis, loaded.Config.InputFrames));
            Assert.Equal(net.Parameters, loaded.Parameters);
            Assert.Contains("3 input slices along Z", info.Config.ToString());
            // The same network along T is format 4 and differs from format 8 only in the format number and the axis byte.
            var asT = WeightsFile.Serialize(DenoisingNet.Create(config with { AlongZ = false }, 7), "z", Stamp);
            Assert.Equal(4, BitConverter.ToUInt16(asT, 8));
            Assert.Equal(asT.Length + 1, file.Length);
            int axisAt = AxisByte(file, asT);
            Assert.Equal((byte)NetContextAxis.Z, file[axisAt]);
            foreach (var (value, says) in new[] { (NetContextAxis.T, "format 4 or 5"), (NetContextAxis.None, "format 4 or 5"), ((NetContextAxis)7, "unknown") })
            {
                var tampered = (byte[])file.Clone();
                tampered[axisAt] = (byte)value;
                Rechecksum(tampered);
                var error = Assert.Throws<InvalidDataException>(() => WeightsFile.Load(tampered));
                Assert.Contains(says, error.Message, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    /// <summary>Where format 8 has its axis byte: the first byte where it and the same network's format 4 differ after the format number.</summary>
    private static int AxisByte(byte[] z, byte[] t)
    {
        for (int i = 10; i < t.Length; i++)
            if (z[i] != t[i]) return i;
        throw new InvalidOperationException("No difference.");
    }

    private static void Rechecksum(byte[] file) =>
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(file.Length - 4), Crc32.Compute(file.AsSpan(0, file.Length - 4)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AZNetworkComputesExactlyWhatATNetworkWithTheSameWeightsComputes(bool unet)
    {
        var t = unet ? NetConfig.UNet(4, 2) with { InputFrames = 3 } : Dilated3;
        var z = NetConfig.ZContext(t with { InputFrames = 1 });
        var tNet = DenoisingNet.Create(t, 5);
        var zNet = DenoisingNet.Create(z, 5);
        Assert.Equal(tNet.Parameters, zNet.Parameters);   // the same initialization: only the axis differs
        var rng = new Random(3);
        for (int i = 0; i < tNet.ParameterCount; i++) tNet.Parameters[i] = zNet.Parameters[i] = (rng.NextSingle() - 0.5f) * 0.3f;
        const int w = 37, h = 29;
        var input = TestUtil.RandomPlane(3 * w * h, 4);
        var a = new float[w * h];
        var b = new float[w * h];
        tNet.Predict(input, h, w, a, tNet.CreateWorkspace());
        zNet.Predict(input, h, w, b, zNet.CreateWorkspace());
        Assert.Equal(a, b);
        // And the gradients: brick 39's finite-difference checks of the 3-frame network carry over.
        var target = TestUtil.RandomPlane(w * h, 6);
        var mask = TestUtil.RandomPlane(w * h, 7).Select(v => v > 0.7f ? 1f : 0f).ToArray();
        var ga = new float[tNet.ParameterCount];
        var gb = new float[zNet.ParameterCount];
        tNet.AccumulateGradients(input, target, mask, h, w, 0.01f, ga, tNet.CreateWorkspace());
        zNet.AccumulateGradients(input, target, mask, h, w, 0.01f, gb, zNet.CreateWorkspace());
        Assert.Equal(ga, gb);
    }

    [Fact]
    public void EndSlicesAreMirroredTwoSlicesAreAllowedAndOneIsRefused()
    {
        // Z = 2 is allowed (pinned 2026-12-03): (z1, z0, z1) and (z0, z1, z0), no channel but the centre holds its slice.
        var two = Slices(2, 1);
        var images = Sequences.Volume(two, "v");
        Assert.Equal(["v__z00", "v__z01"], images.Select(i => i.Name));
        Assert.Equal(Normalized(two[1]), images[0].Context![0].Pixels);   // each plane normalized by its own percentiles
        Assert.Equal(Normalized(two[1]), images[0].Context![1].Pixels);
        Assert.Equal(Normalized(two[0]), images[1].Context![0].Pixels);
        Assert.Equal(Normalized(two[0]), images[1].Context![1].Pixels);
        Assert.Equal(images[1].Noisy.Pixels, images[0].Context![0].Pixels);   // the very slice, never a copy of slice 0
        // Longer volumes: z = 0 sees (z1, z0, z1), z = N − 1 sees (zN−2, zN−1, zN−2); never its own slice in a neighbour channel.
        foreach (int n in new[] { 2, 3, 7 })
        {
            var slices = Slices(n, n);
            var volume = Sequences.Volume(slices, "v");
            for (int z = 0; z < n; z++)
            {
                var indices = Sequences.FrameIndices(z, n, 3);
                Assert.Equal(Normalized(slices[indices[0]]), volume[z].Context![0].Pixels);
                Assert.Equal(Normalized(slices[indices[2]]), volume[z].Context![1].Pixels);
                Assert.All(volume[z].Context!, c => Assert.NotEqual(volume[z].Noisy.Pixels, c.Pixels));
            }
            Assert.Equal([1, 0, 1], Sequences.FrameIndices(0, n, 3));
            Assert.Equal([n - 2, n - 1, n - 2], Sequences.FrameIndices(n - 1, n, 3));
            // Regrouping already-normalized planes gives the same neighbours, whatever order the planes come in.
            var regrouped = Sequences.Regroup(volume.Select(i => i with { Context = null }).Reverse().ToList());
            Assert.Equal(volume.Select(i => i.Context!.Select(c => c.Pixels)), regrouped.Select(i => i.Context!.Select(c => c.Pixels)));
        }
        // Z = 1 is refused cleanly, everywhere a single slice can arrive: the plane is never fed three times.
        var one = Assert.Throws<ArgumentException>(() => Sequences.Volume(Slices(1, 2), "v"));
        Assert.Contains(TimeAxis.SinglePlaneZMessage, one.Message);
        Assert.Contains(TimeAxis.SinglePlaneZMessage, Assert.Throws<ArgumentException>(() =>
            Sequences.Regroup([new ImagePair(TestUtil.RandomImage(8, 8, 1), null, "v", "v__z00")])).Message);
        Assert.Throws<ArgumentException>(() => Sequences.Regroup([new ImagePair(TestUtil.RandomImage(8, 8, 1), null, "v", "v__z00"),
            new ImagePair(TestUtil.RandomImage(8, 8, 2), null, "v", "v__z02")]));   // a missing slice
        Assert.Throws<ArgumentException>(() => Sequences.Regroup([new ImagePair(TestUtil.RandomImage(8, 8, 1), null, "v", "v_plane0")]));
        Assert.Contains(TimeAxis.SinglePlaneZMessage, Assert.Throws<ArgumentException>(() => TimeAxis.Resolve(StackLayout.FromTiff(null, 1), NetContextAxis.Z)).Message);
        var denoiser = new FrameDenoiser(DenoisingNet.Create(NetConfig.ZContext(new NetConfig(4, [1, 2, 1])), 1), tileCore: 16);
        Assert.Contains("slices along Z", Assert.Throws<ArgumentException>(() => denoiser.Denoise(TestUtil.RandomImage(16, 16, 1))).Message);
        using var single = Stack([TestUtil.RandomImage(24, 24, 1)], "ImageJ=1.54f\nimages=1\n");
        using var nowhere = new TiffStackWriter(new MemoryStream(), TiffSampleType.Float32);
        Assert.Contains(TimeAxis.SinglePlaneZMessage, Assert.Throws<ArgumentException>(() => BatchDenoising.DenoiseStack(denoiser, single, nowhere)).Message);
    }

    [Fact]
    public void EveryRefusalIsInPlainWords()
    {
        // The network: a Z network is the dilated network or the residual U-Net, plain, with 3 slices.
        Assert.Throws<ArgumentException>(() => (NetConfig.UNet(4, 1) with { InputFrames = 3, AlongZ = true, Conditioning = NetConditioning.NoiseLevel }).Validate());
        Assert.Throws<ArgumentException>(() => NetConfig.N2v2(NetConfig.ZContext(NetConfig.UNet(4, 1))).Validate());
        Assert.Throws<ArgumentException>(() => (NetConfig.ZContext(NetConfig.UNet(4, 1)) with { Blocks = NetBlocks.Naf }).Validate());
        Assert.ThrowsAny<ArgumentException>(() => (NetConfig.Default with { InputFrames = 5, AlongZ = true }).Validate());
        Assert.ThrowsAny<ArgumentException>(() => NetConfig.SkipCentre(NetConfig.ZContext(NetConfig.Default)).Validate());
        Assert.ThrowsAny<ArgumentException>(() => (NetConfig.Default with { AlongZ = true }).Validate());
        Assert.ThrowsAny<ArgumentException>(() => RoutedNoise2Void.Independent(new TrainerConfig(), 1, alongZ: true));

        // The stack: a Z model steps along Z with every other axis fixed; a time-lapse, channels or fields of view alone
        // are refused; unlabelled planes are taken as Z, with a notice. A T model still refuses a Z-stack.
        Assert.Equal('Z', TimeAxis.Resolve(StackLayout.FromTiff("ImageJ=1.54f\nimages=6\nchannels=2\nslices=3\n", 6), NetContextAxis.Z).Axis);
        var unlabelled = TimeAxis.Resolve(StackLayout.FromTiff(null, 4), NetContextAxis.Z);
        Assert.Equal(('I', TimeAxis.UnlabelledZNotice), (unlabelled.Axis, unlabelled.Notice));
        var timeLapse = Assert.Throws<ArgumentException>(() => TimeAxis.Resolve(StackLayout.FromTiff("ImageJ=1.54f\nimages=5\nframes=5\n", 5), NetContextAxis.Z));
        Assert.Contains("--axes ZYX", timeLapse.Message);
        Assert.Throws<ArgumentException>(() => TimeAxis.Resolve(StackLayout.FromTiff("ImageJ=1.54f\nimages=3\nchannels=3\n", 3), NetContextAxis.Z));
        Assert.Throws<ArgumentException>(() => TimeAxis.Resolve(StackLayout.FromTiff("ImageJ=1.54f\nimages=5\nslices=5\n", 5), NetContextAxis.T));

        // Training (Pipeline, as the CLI and the app call it): every misuse along Z, before any data is read.
        var volume = Sequences.Volume(Slices(3, 3), "v");
        void Refused(TrainRequest r, string says) =>
            Assert.Contains(says, Assert.Throws<ArgumentException>(() => Pipeline.Train(r with { Dataset = volume, Out = "never.bin" })).Message);
        var z = new TrainRequest { Out = "never.bin", Frames = 3, Along = "z" };
        Refused(z with { Frames = null }, "add --frames 3");
        Refused(z with { Frames = 5 }, "not 5");
        Refused(z with { Mode = "n2n" }, "different planes of the specimen");
        Refused(z with { Mode = "skip-centre", Frames = null }, "different planes of the specimen");
        Refused(z with { Along = "x" }, "Unknown --along");
        Refused(z with { Condition = "noise" }, "FiLM");
        Refused(z with { N2v2Unet = true }, "N2V2's U-Net");
        Refused(z with { Replacement = "median" }, "median replacement");
        Refused(z with { Naf = true }, "NAF blocks");
        Refused(z with { FrameBlock = 8 }, "for time-lapses");
        Refused(z with { InitNet = DenoisingNet.Create(Dilated3, 1), Route = "off" }, "aren't one");
        Refused(new TrainRequest { Out = "never.bin", InitNet = DenoisingNet.Create(NetConfig.ZContext(NetConfig.Default), 1), Route = "off" }, "--along z");
    }

    [Fact]
    public void VolumesStreamThreeSlicesAtATimeAndEqualWholeVolumeInferenceBitForBit()
    {
        foreach (bool unet in new[] { false, true })
        {
            var net = DenoisingNet.Create(NetConfig.ZContext(unet ? NetConfig.UNet(4, 2) : new NetConfig(4, [1, 2, 4, 2, 1])), 3);
            var rng = new Random(9);
            for (int i = 0; i < net.ParameterCount; i++) net.Parameters[i] += (rng.NextSingle() - 0.5f) * 0.1f;
            var tiled = new FrameDenoiser(net, tileCore: 16);          // ragged tiles on a 70 × 53 slice
            var whole = new FrameDenoiser(net, tileCore: 4096);        // one tile: whole-slice inference
            foreach (int slices in new[] { 2, 3, 7 })
            {
                var planes = Slices(slices, 100 + slices, 70, 53);
                using var input = Stack(planes, $"ImageJ=1.54f\nimages={slices}\nslices={slices}\n");
                var written = Run(tiled, input);
                for (int z = 0; z < slices; z++)
                {
                    var indices = Sequences.FrameIndices(z, slices, 3);
                    Assert.Equal(whole.Denoise(planes[z], [planes[indices[0]], planes[indices[2]]]).Output.Pixels, written[z]);
                }
            }
            // A ZCYX hyperstack (ImageJ order: channels fastest): each channel is its own series along Z.
            const int channels = 2, depth = 4;
            var hyper = Slices(channels * depth, 55, 40, 33);
            using var hyperInput = Stack(hyper, $"ImageJ=1.54f\nimages={channels * depth}\nchannels={channels}\nslices={depth}\n");
            var hyperOut = Run(tiled, hyperInput);
            for (int c = 0; c < channels; c++)
                for (int z = 0; z < depth; z++)
                {
                    var indices = Sequences.FrameIndices(z, depth, 3);
                    var expected = whole.Denoise(hyper[c + channels * z], [hyper[c + channels * indices[0]], hyper[c + channels * indices[2]]]).Output;
                    Assert.Equal(expected.Pixels, hyperOut[c + channels * z]);
                }
        }
    }

    [Fact]
    public void TheWindowHoldsThreeSlicesAndReadsEachSliceOfAVolumeOnce()
    {
        const int slices = 9;
        using var input = Stack(Slices(slices, 1), $"ImageJ=1.54f\nimages={slices}\nslices={slices}\n");
        var window = new BatchDenoising.PlaneWindow(input, 3);
        for (int p = 0; p < slices; p++)
        {
            window.Get(p);
            foreach (int n in TimeAxis.NeighbourPages(input.Layout, 'Z', p)) window.Get(n);
            window.Retain([p, .. TimeAxis.NeighbourPages(input.Layout, 'Z', p)]);
            Assert.True(window.Held.Count <= 3);
            Assert.Equal(Enumerable.Range(Math.Max(0, p - 1), Math.Min(slices, p + 2) - Math.Max(0, p - 1)).ToHashSet(), window.Held.ToHashSet());
        }
        Assert.Equal(slices, window.Reads);

        // Nothing older than the window survives: once slice z + 1 has been read, slice z − 2 can be collected, so memory
        // stays flat in the number of slices.
        const int count = 8;
        var denoiser = new FrameDenoiser(DenoisingNet.Create(NetConfig.ZContext(new NetConfig(4, [1, 2, 1])), 2), tileCore: 16);
        using var reader = Stack(Slices(count, 4, 48, 40), $"ImageJ=1.54f\nimages={count}\nslices={count}\n");
        var tracked = new List<WeakReference>[count];
        var leaked = new List<int>();
        using (var sink = new TiffStackWriter(new MemoryStream(), TiffSampleType.Float32))
            BatchDenoising.DenoiseStack(denoiser, reader, sink, onPage: (page, raw, result) =>
            {
                tracked[page] = Track(raw, result);
                FullCollection();
                for (int earlier = 0; earlier <= page - 2; earlier++)
                    if (tracked[earlier].Any(w => w.IsAlive)) leaked.Add(earlier);
            });
        Assert.Empty(leaked);
    }

    [Fact]
    public void The2DAnd25DPlansHoldOutTheSamePatches()
    {
        // A derived set's planes (group__zNN) split per slice and regrouped into volumes: the trainer's split shuffles group
        // names with the seed, so at a seed both hold out the same patches.
        var planes = new List<ImagePair>();
        for (int g = 1; g <= 30; g++)
            for (int z = 0; z < 4; z++)
                planes.Add(new ImagePair(TestUtil.RandomImage(8, 8, g * 10 + z), null, $"set/{g}", $"set/{g}__z{z:00}.tif"));
        var volumes = Sequences.Regroup(planes);
        foreach (int seed in new[] { 2026, 2027, 2028 })
        {
            var (_, flat) = DatasetSplit.Split(planes, 0.2, seed);
            var (_, deep) = DatasetSplit.Split(volumes, 0.2, seed);
            Assert.Equal(flat.Select(p => p.GroupId).ToHashSet(), deep.Select(p => p.GroupId).ToHashSet());
            Assert.NotEmpty(flat);
        }
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(0.1, 0.0)]
    [InlineData(0.3, 0.0)]
    [InlineData(0.0, 0.75)]
    [InlineData(0.1, 0.75)]
    [InlineData(0.3, 0.75)]
    public void TheZChecksReadAKnownAxialCorrelation(double rhoZ, double rhoX)
    {
        // Two 256² × 16 volumes of a still scene, noise AR(1) along z at rhoZ and along x at rhoX (both unit variance).
        var volumes = Enumerable.Range(0, 2).Select(s => SyntheticFluorescence.GenerateAxialVolume(256, 256, 16, 40 + s, rhoZ, rhoX)).ToList();
        var reference = NoiseResidual.MeasureAxial(volumes.Select(v =>
            ((IReadOnlyList<GrayImage>)v.Select(f => f.Noisy).ToList(), (IReadOnlyList<GrayImage>)v.Select(f => f.Clean).ToList())));
        foreach (var region in reference)
            Assert.True(Math.Abs(region.RhoZ - rhoZ) <= 0.02, $"{region.Region}: rho_z {region.RhoZ:0.000} for a true {rhoZ}");
        if (rhoZ > 0) Assert.Equal((0, 0), (reference.Single(r => r.Region == "all").Dx, reference.Single(r => r.Region == "all").Dy));

        var blind = AxialNoise.BlindMedian(volumes.Select(v => (IReadOnlyList<GrayImage>)v.Select(f => f.Noisy).ToList()));
        Assert.Equal(2, blind.Volumes);
        if (rhoZ <= 0.1) Assert.True(Math.Abs(blind.Rho - rhoZ) <= 0.05, $"blind {blind.Rho:0.000} for a true {rhoZ}");
        if (rhoZ == 0.0) Assert.False(blind.Flagged, $"blind {blind.Rho:0.000} flags independent noise");
        if (rhoZ == 0.3) Assert.True(blind.Flagged, $"blind {blind.Rho:0.000} misses 0.3");
    }

    [Fact]
    public void TheZCheckIsFlaggedNamedAndQuotedWherePeopleLook()
    {
        string dir = TestUtil.TempDirectory();
        var volume = SyntheticFluorescence.GenerateAxialVolume(96, 96, 5, 3, 0.4);
        // Training through Pipeline on in-memory volumes: the record carries the z clause and the warning.
        var log = new List<string>();
        string weights = Path.Combine(dir, "z.bin");
        Pipeline.Train(new TrainRequest
        {
            Dataset = Sequences.Volume(volume.Select(f => f.Noisy).ToList(), "vol"), Out = weights, Frames = 3, Along = "z",
            Mode = "n2v", Epochs = 1, Steps = 2, Batch = 2, Patch = 32,
        }, log.Add);
        Assert.Contains(log, l => l.StartsWith("⚠️ warning: the noise one slice apart correlates", StringComparison.Ordinal));
        var (net, info) = WeightsFile.Load(weights);
        Assert.Equal(NetContextAxis.Z, net.Config.ContextAxis);
        var (_, settings) = MethodsText.TrainingRecord(info.Provenance)!.Value;
        Assert.Contains("z context (each slice with its neighbours z ± 1), blind z check 0.", settings);
        Assert.Contains("warning: the noise one slice apart correlates", settings);

        // Denoising a flagged volume: printed, in the report and in the Methods paragraph; the output is still this model's.
        string input = Path.Combine(dir, "vol.tif");
        File.WriteAllBytes(input, TiffCodec.EncodeStack(volume.Select(f => f.Noisy).ToList(), TiffSampleType.Float32,
            tags: new TiffPageTags { Description = "ImageJ=1.54f\nimages=5\nslices=5\n" }));
        var notices = new List<string>();
        var outcome = Pipeline.Denoise(new DenoiseRequest { Input = input, Output = Path.Combine(dir, "out.tif"), Weights = weights, Report = Path.Combine(dir, "r.html") }, notices.Add);
        Assert.Contains(outcome.Notices, n => n.StartsWith("warning: the noise one slice apart", StringComparison.Ordinal));
        var report = outcome.Report!;
        Assert.True(report.Axial!.Flagged);
        string methods = MethodsText.Compose(MethodsFacts.From(report, new string('a', 64), new string('b', 64)));
        Assert.Contains("with a 3-slice window along Z (each slice with its neighbours).", methods);
        Assert.Contains("DORA's blind z check measured a correlation of 0.", methods);
        Assert.Contains("above its 0.10 threshold", methods);
        Assert.Contains("blind z check 0.", methods);   // the training record's, quoted
        string html = File.ReadAllText(Path.Combine(dir, "r.html"));
        Assert.Contains("<th>Noise one slice apart</th>", html);
        Assert.Contains("<strong>flagged</strong>", html);
        using (var written = TiffStackReader.Open(Path.Combine(dir, "out.tif")))
            Assert.Contains("3-slice window along Z", written.Software);

        // The paragraph's invariants hold for z context too: the same text in every culture, no markup, file names only.
        var culture = CultureInfo.CurrentCulture;
        try
        {
            var facts = MethodsFacts.From(report, new string('a', 64), new string('b', 64)) with { InputName = "/srv/lab/project/vol.tif" };
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            string expected = MethodsText.Compose(facts);
            foreach (string name in new[] { "de-DE", "ar-SA", "fr-CH" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(name);
                Assert.Equal(expected, MethodsText.Compose(facts));
            }
            Assert.DoesNotContain("/srv/lab", expected);
            Assert.DoesNotContain('<', expected);
            Assert.Contains(" the input's unlabelled planes taken as slices along Z", MethodsText.Compose(facts with { WindowAxis = 'I' }));
            Assert.Contains("could not judge", MethodsText.Compose(facts with { Axial = null }));
            Assert.Contains("at or below its 0.10 threshold", MethodsText.Compose(facts with { Axial = new AxialEstimate(0.03, 4, 40) }));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public void ZContextNoise2VoidBeatsPerSliceOnAVolumeThatChangesSlowly()
    {
        // A scene that moves one pixel per slice (structure changing slowly along z), independent noise, and a shallow
        // network (5 × 5 receptive field) so spatial smoothing can't do the neighbouring slices' job: the axis is wired.
        var options = new SyntheticOptions { PeakPhotons = 10 };
        List<GrayImage> Volume(int seed, out List<GrayImage> clean)
        {
            var frames = SyntheticFluorescence.GenerateSequence(64, 64, 8, seed, 1, options);
            clean = frames.Select(f => f.Clean).ToList();
            return frames.Select(f => f.Noisy).ToList();
        }
        double Score(bool alongZ)
        {
            var train = Enumerable.Range(0, 4).SelectMany(s =>
            {
                var slices = Volume(100 + s, out _);
                return alongZ ? Sequences.Volume(slices, $"v{s}") : Sequences.Spatiotemporal(slices, 1, $"v{s}");
            }).ToList();
            var config = alongZ ? NetConfig.ZContext(new NetConfig(8, [1, 1])) : new NetConfig(8, [1, 1]);
            var net = DenoisingNet.Create(config, 9);
            new Trainer(net, new TrainerConfig
            {
                Mode = TrainingMode.Noise2Void, MaxEpochs = 100, StepsPerEpoch = 20, BatchSize = 8, PatchSize = 32, Seed = 3, ValidationPatches = 4,
                EarlyStopPatience = int.MaxValue, KeepLastEpoch = true, Selection = ValidationSignal.Loss, EnableProgressiveTargets = false,
            }).Train(train);
            var test = Volume(999, out var truth);
            var denoiser = new FrameDenoiser(net, tileCore: 32);
            double mse = 0;
            for (int z = 0; z < test.Count; z++)
            {
                var indices = Sequences.FrameIndices(z, test.Count, 3);
                var output = denoiser.Denoise(test[z], alongZ ? [test[indices[0]], test[indices[2]]] : null).Output;
                var map = Normalization.FromPercentiles(test[z].Pixels);
                mse += Metrics.Mse(Normalization.Apply(output, map).Pixels, Normalization.Apply(truth[z], map).Pixels);
            }
            return Metrics.PsnrFromMse(mse / test.Count);
        }
        double perSlice = Score(false), zContext = Score(true);
        Assert.True(zContext > perSlice + 0.2, $"z context {zContext:0.00} dB vs per slice {perSlice:0.00} dB");
    }

    [Fact]
    public void TheOverlapAuditFindsSharedCropsExactly()
    {
        // Training patches cut from random volumes; one test patch is a crop of training patch 1 at an offset, one shares
        // a single run only, one is constant where it matches, and one is unrelated.
        var source = Enumerable.Range(0, 3).Select(s => Slices(6, 70 + s, 24, 20)).ToList();
        var shifted = Enumerable.Range(0, 4).Select(z => source[1][z + 2].Crop(3, 5, 16, 12)).ToList();   // offset (3, 5, 2)
        var single = Slices(4, 90, 16, 12);
        Array.Copy(source[2][0].Pixels, 0, single[1].Pixels, 0, 16);   // one shared 16-voxel run only: below the bar
        var flat = Enumerable.Range(0, 4).Select(_ => new GrayImage(16, 12, Enumerable.Repeat(0.25f, 16 * 12).ToArray())).ToList();
        var test = new List<(string, IReadOnlyList<GrayImage>)> { ("crop", shifted), ("one-run", single), ("flat", flat), ("other", Slices(4, 91, 16, 12)) };
        var train = source.Select((v, i) => ($"train{i}", (Func<IReadOnlyList<GrayImage>>)(() => v))).ToList();
        // The flat test patch's runs are one repeated value: they don't count even where training has them.
        Array.Fill(source[0][0].Pixels, 0.25f);
        var report = OverlapAudit.Run(test, train);
        var match = Assert.Single(report.Overlaps);
        Assert.Equal(("crop", "train1", 3, 5, 2), (match.Test, match.Train, match.Dx, match.Dy, match.Dz));
        Assert.Equal(4 * 12 * 1, match.Runs);   // every 16-voxel run of the crop: one per row
        Assert.Equal(["crop"], report.OverlappingTest);
    }

    /// <summary>dora-bio/, found upward from the test binaries (the folder with bricks.sh).</summary>
    private static string ProjectRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "bricks.sh"))) return dir.FullName;
        throw new DirectoryNotFoundException("bricks.sh not found above the test binaries.");
    }

    private static List<GrayImage> Slices(int count, int seed, int width = 32, int height = 24) =>
        Enumerable.Range(0, count).Select(z => TestUtil.RandomImage(width, height, seed * 31 + z)).ToList();

    private static float[] Normalized(GrayImage image) => Normalization.Apply(image, Normalization.FromPercentiles(image.Pixels)).Pixels;

    private static ImageStack Stack(IReadOnlyList<GrayImage> planes, string description) =>
        ImageStack.FromTiff(new TiffStackReader(new MemoryStream(TiffCodec.EncodeStack(planes, TiffSampleType.Float32,
            tags: new TiffPageTags { Description = description }))));

    private static List<float[]> Run(FrameDenoiser denoiser, ImageStack input)
    {
        using var stream = new MemoryStream();
        using (var output = new TiffStackWriter(stream, TiffSampleType.Float32, leaveOpen: true))
            Assert.Equal(input.PlaneCount, BatchDenoising.DenoiseStack(denoiser, input, output));
        using var written = new TiffStackReader(new MemoryStream(stream.ToArray()));
        return Enumerable.Range(0, written.PageCount).Select(p => written.ReadPage(p).Pixels).ToList();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference> Track(GrayImage raw, FrameResult result) => [new(raw), new(raw.Pixels), new(result), new(result.Output.Pixels)];

    private static void FullCollection()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}
