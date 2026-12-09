using System.Runtime.InteropServices;
using System.Text.Json;
using DoraBio.Core.Data;
using DoraBio.Core.IO;
using DoraBio.Core.Nn;
using Xunit;

namespace DoraBio.Core.Tests;

/// <summary>
/// Brick 57: tracing a network's layers and exporting them, and the matched noise pairs the probing study runs on.
/// A trace must be what the network computed (each layer recomputes from the one before it with the reference kernels,
/// the output is Predict's, tiled inference's and denoise's bit for bit), and the export must hold it byte for byte.
/// </summary>
[Trait(Bricks.Trait, Bricks.Trace)]
public class TraceTests
{
    private static NetConfig ConfigFor(string kind) => kind switch
    {
        "dilated" => NetConfig.Default,
        "unet" => NetConfig.UNet(8, 2),
        "n2v2" => NetConfig.N2v2(NetConfig.UNet(8, 2)),
        _ => throw new ArgumentException(kind),
    };

    [Theory]
    [InlineData("dilated")]
    [InlineData("unet")]
    [InlineData("n2v2")]
    public void TheTracesOutputIsPredictsAndTiledInferences(string kind)
    {
        var net = DenoisingNet.Create(ConfigFor(kind), seed: 3);
        const int h = 48, w = 40;
        var input = TestUtil.RandomPlane(h * w, 11);
        var ws = net.CreateWorkspace();
        var trace = net.Trace(input, h, w, ws);

        var predicted = new float[h * w];
        net.Predict(input, h, w, predicted, net.CreateWorkspace());
        Assert.Equal(predicted, trace.Output);
        Assert.Equal(TiledInference.Denoise(net, new GrayImage(w, h, (float[])input.Clone()), tileCore: 16).Pixels, trace.Output);
        Assert.Equal(input, trace.Input);

        // The trace leaves nothing behind that changes a later pass on the same workspace.
        var again = new float[h * w];
        net.Predict(input, h, w, again, ws);
        Assert.Equal(trace.Output, again);
    }

    [Fact]
    public void EveryDilatedLayerRecomputesFromTheLayerBeforeIt()
    {
        var net = DenoisingNet.Create(NetConfig.Default, seed: 5);
        const int h = 37, w = 29;   // the dilated network takes any size
        var trace = net.Trace(TestUtil.RandomPlane(h * w, 12), h, w, net.CreateWorkspace());
        Assert.Equal(7, trace.Layers.Count);

        float[] previous = trace.Input;
        for (int l = 0; l < trace.Layers.Count; l++)
        {
            var conv = net.Layers[l];
            var traced = trace.Layers[l];
            Assert.Equal((l, $"conv{l}", conv.InChannels, conv.OutChannels, h, w, 0, NetConfig.Default.Dilations[l], conv.WeightOffset, conv.BiasOffset, l < 6),
                (traced.Index, traced.Name, traced.InChannels, traced.Channels, traced.Height, traced.Width, traced.Level, traced.Dilation,
                 traced.WeightOffset, traced.BiasOffset, traced.Relu));
            var expected = Recompute(net, l, previous, h, w);
            Assert.Equal(expected, traced.Values);
            previous = expected;
        }
        // The output is the input minus the last layer, in Predict's arithmetic.
        var last = trace.Layers[^1].Values;
        for (int i = 0; i < trace.Output.Length; i++) Assert.Equal(trace.Input[i] - last[i], trace.Output[i]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UNetLayersCarryTheirLevelsAndShapes(bool topSkip)
    {
        var config = topSkip ? NetConfig.UNet(8, 2) : NetConfig.N2v2(NetConfig.UNet(8, 2));
        var net = DenoisingNet.Create(config, seed: 6);
        const int h = 32, w = 24;
        var trace = net.Trace(TestUtil.RandomPlane(h * w, 13), h, w, net.CreateWorkspace());

        string[] names = ["enc0a", "enc0b", "enc1a", "enc1b", "enc2a", "enc2b", "dec1a", "dec1b", "dec0a", "dec0b", "final"];
        int[] levels = [0, 0, 1, 1, 2, 2, 1, 1, 0, 0, 0];
        int[] channels = [8, 8, 16, 16, 32, 32, 16, 16, 8, 8, 1];
        int[] inputs = [1, 8, 8, 16, 16, 32, 32 + 16, 16, 16 + (topSkip ? 8 : 0), 8, 8];
        Assert.Equal(names, trace.Layers.Select(l => l.Name));
        Assert.Equal(levels, trace.Layers.Select(l => l.Level));
        Assert.Equal(channels, trace.Layers.Select(l => l.Channels));
        Assert.Equal(inputs, trace.Layers.Select(l => l.InChannels));
        foreach (var layer in trace.Layers)
        {
            Assert.Equal((h >> layer.Level, w >> layer.Level), (layer.Height, layer.Width));
            Assert.Equal(layer.Channels * layer.Height * layer.Width, layer.Values.Length);
            Assert.Equal(layer.Name != "final", layer.Relu);
        }
        // The first and last convolutions recompute from what the trace says they read: the input, and dec0b as it was
        // when the final layer consumed it.
        Assert.Equal(Recompute(net, 0, trace.Input, h, w), trace.Layers[0].Values);
        Assert.Equal(Recompute(net, 10, trace.Layers[9].Values, h, w), trace.Layers[10].Values);
        // And the second encoder level reads the first pooled: enc1a from AvgPool2(enc0b).
        var pooled = new float[8 * (h / 2) * (w / 2)];
        Resample.AvgPool2(trace.Layers[1].Values, 8, h, w, pooled);
        Assert.Equal(Recompute(net, 2, pooled, h / 2, w / 2), trace.Layers[2].Values);
    }

    [Fact]
    public void NetworksATraceCantDescribeAreRefusedInPlainWords()
    {
        var input = TestUtil.RandomPlane(32 * 32, 1);
        void Refused(NetConfig config, string words, int h = 32, int w = 32, float[]? plane = null)
        {
            var net = DenoisingNet.Create(config, seed: 1);
            var e = Assert.Throws<ArgumentException>(() => net.Trace(plane ?? input, h, w, net.CreateWorkspace()));
            Assert.Contains(words, e.Message);
        }
        Refused(NetConfig.NafUNet(8, 1), "A NAF U-Net can't be traced");
        Refused(NetConfig.Default with { Conditioning = NetConditioning.NoiseLevel }, "noise-conditioned (FiLM)");
        Refused(NetConfig.Default with { InputFrames = 3 }, "Only single-plane networks");
        Refused(NetConfig.ZContext(NetConfig.Default), "Only single-plane networks");
        Refused(NetConfig.UNet(8, 2), "multiples of 4; this plane is 30×32", h: 32, w: 30, plane: TestUtil.RandomPlane(32 * 30, 2));
        Refused(NetConfig.Default, "Expected a 32x32 plane", plane: TestUtil.RandomPlane(10, 3));
    }

    [Fact]
    public void TheExportHoldsTheTraceByteForByteAndDenoisesAsDenoiseDoes()
    {
        var net = DenoisingNet.Create(NetConfig.UNet(8, 1), seed: 2);
        var frame = SyntheticFluorescence.Generate(64, 48, seed: 4);
        var (trace, map) = ActivationExport.TracePlane(net, frame.Noisy);
        Assert.Equal(Normalization.FromPercentiles(frame.Noisy.Pixels), map);
        Assert.Equal(Normalization.Apply(frame.Noisy, map).Pixels, trace.Input);
        // Mapped back to the input's units, the trace's output is denoise's output bit for bit.
        Assert.Equal(new FrameDenoiser(net).Denoise(frame.Noisy).Output.Pixels, Normalization.Invert(new GrayImage(64, 48, trace.Output), map).Pixels);

        string dir = TestUtil.TempDirectory();
        var check = NoiseDiagnostics.Diagnose(frame.Noisy);
        ActivationExport.Write(dir, trace, net, new TraceSource("cells.tif", "00ff", 0, map, check));
        Assert.Equal(trace.Input, ReadFloats(Path.Combine(dir, "input.f32")));
        Assert.Equal(trace.Output, ReadFloats(Path.Combine(dir, "output.f32")));
        Assert.Equal(net.Parameters, ReadFloats(Path.Combine(dir, "parameters.f32")));

        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "trace.json")));
        var root = json.RootElement;
        Assert.Equal(ActivationExport.FormatName, root.GetProperty("format").GetString());
        Assert.Equal(ActivationExport.FormatVersion, root.GetProperty("version").GetInt32());
        var source = root.GetProperty("input");
        Assert.Equal(("cells.tif", "00ff", 0, 48, 64), (source.GetProperty("file").GetString(), source.GetProperty("sha256").GetString(),
            source.GetProperty("plane").GetInt32(), source.GetProperty("height").GetInt32(), source.GetProperty("width").GetInt32()));
        var normalization = source.GetProperty("normalization");
        Assert.Equal((map.Low, map.High), (normalization.GetProperty("low").GetSingle(), normalization.GetProperty("high").GetSingle()));
        Assert.Equal(check.Correlated, source.GetProperty("noise_check").GetProperty("correlated").GetBoolean());
        Assert.Equal(check.Right1, source.GetProperty("noise_check").GetProperty("right1").GetDouble());
        var network = root.GetProperty("network");
        Assert.Equal(WeightsFile.ContentHash(net), network.GetProperty("content_hash").GetString());
        Assert.Equal(net.ParameterCount, network.GetProperty("parameter_count").GetInt32());
        Assert.Equal("output = input - last layer", network.GetProperty("output_rule").GetString());

        var layers = root.GetProperty("layers").EnumerateArray().ToList();
        Assert.Equal(trace.Layers.Count, layers.Count);
        for (int l = 0; l < layers.Count; l++)
        {
            var traced = trace.Layers[l];
            var entry = layers[l];
            Assert.Equal((traced.Name, traced.Channels, traced.Height, traced.Width, traced.Level, traced.WeightOffset, traced.Relu),
                (entry.GetProperty("name").GetString(), entry.GetProperty("channels").GetInt32(), entry.GetProperty("height").GetInt32(),
                 entry.GetProperty("width").GetInt32(), entry.GetProperty("level").GetInt32(), entry.GetProperty("weight_offset").GetInt32(),
                 entry.GetProperty("relu").GetBoolean()));
            string file = entry.GetProperty("file").GetString()!;
            Assert.Equal($"layer_{l:D2}_{traced.Name}.f32", file);
            Assert.Equal(traced.Values, ReadFloats(Path.Combine(dir, file)));
        }
    }

    [Fact]
    public void ARunRefusesBeforeWritingAndTracesAFolderByStem()
    {
        string root = TestUtil.TempDirectory(), images = Path.Combine(root, "in"), output = Path.Combine(root, "out");
        Directory.CreateDirectory(images);
        for (int i = 0; i < 2; i++)
            File.WriteAllBytes(Path.Combine(images, $"img{i}.tif"),
                TiffCodec.Encode(SyntheticFluorescence.Generate(40, 32, seed: i).Noisy, TiffSampleType.UInt16));
        string weights = Path.Combine(root, "w.bin");
        WeightsFile.Save(weights, DenoisingNet.Create(new NetConfig(4, [1, 2, 1]), seed: 1), "test");

        Assert.Equal(2, ActivationExport.Run(weights, images, output, 0, _ => { }));
        foreach (string stem in new[] { "img0", "img1" })
        {
            Assert.True(File.Exists(Path.Combine(output, stem, "trace.json")));
            Assert.Equal(3, Directory.GetFiles(Path.Combine(output, stem), "layer_*.f32").Length);
        }

        // Refusals write nothing: a NAF network, a plane past the end.
        string naf = Path.Combine(root, "naf.bin"), refused = Path.Combine(root, "refused");
        WeightsFile.Save(naf, DenoisingNet.Create(NetConfig.NafUNet(8, 1), seed: 1), "test");
        Assert.Contains("NAF", Assert.Throws<ArgumentException>(() => ActivationExport.Run(naf, images, refused, 0, _ => { })).Message);
        Assert.Contains("--plane 1 is past the last",
            Assert.Throws<ArgumentException>(() => ActivationExport.Run(weights, Path.Combine(images, "img0.tif"), refused, 1, _ => { })).Message);
        Assert.False(Directory.Exists(refused));
    }

    [Fact]
    public void ANoisePairDiffersInCorrelationAndNothingElse()
    {
        const int size = 256;
        var pair = SyntheticFluorescence.GenerateNoisePair(size, size, seed: 9, rhoX: 0.6, rhoY: 0.6);
        Assert.Equal(pair.Independent.Clean.Pixels, pair.Correlated.Clean.Pixels);
        var lambda = pair.Independent.Clean.Pixels;
        double[] Standardized(GrayImage noisy) =>
            noisy.Pixels.Select((v, i) => (v - (double)lambda[i]) / Math.Sqrt(lambda[i])).ToArray();
        var independent = Standardized(pair.Independent.Noisy);
        var correlated = Standardized(pair.Correlated.Noisy);

        foreach (var n in new[] { independent, correlated })
        {
            Assert.InRange(n.Average(), -0.03, 0.03);
            Assert.InRange(n.Select(v => v * v).Average(), 0.95, 1.05);   // variance λ at every pixel, in both
        }
        Assert.InRange(Correlation(independent, size, 1, 0), -0.02, 0.02);
        Assert.InRange(Correlation(independent, size, 0, 1), -0.02, 0.02);
        Assert.InRange(Correlation(correlated, size, 1, 0), 0.57, 0.63);
        Assert.InRange(Correlation(correlated, size, 0, 1), 0.57, 0.63);
        Assert.InRange(Correlation(correlated, size, 1, 1), 0.33, 0.39);   // ρ_x ρ_y
        Assert.InRange(Correlation(correlated, size, 2, 0), 0.33, 0.39);   // ρ_x²

        // The same innovations: filtering the independent frame's noise gives the correlated frame's.
        double keep = Math.Sqrt(1 - 0.36);
        var refiltered = (double[])independent.Clone();
        for (int y = 0; y < size; y++)
            for (int x = 1; x < size; x++) refiltered[y * size + x] = 0.6 * refiltered[y * size + x - 1] + keep * refiltered[y * size + x];
        for (int x = 0; x < size; x++)
            for (int y = 1; y < size; y++) refiltered[y * size + x] = 0.6 * refiltered[(y - 1) * size + x] + keep * refiltered[y * size + x];
        Assert.True(refiltered.Zip(correlated).Max(p => Math.Abs(p.First - p.Second)) < 1e-3);

        // One axis only, and none: with ρ = 0 the two frames are the same bit for bit.
        var oneAxis = SyntheticFluorescence.GenerateNoisePair(size, size, seed: 9, rhoX: 0.6, rhoY: 0);
        var n1 = Standardized(oneAxis.Correlated.Noisy);
        Assert.InRange(Correlation(n1, size, 1, 0), 0.57, 0.63);
        Assert.InRange(Correlation(n1, size, 0, 1), -0.02, 0.02);
        var none = SyntheticFluorescence.GenerateNoisePair(64, 64, seed: 9, rhoX: 0, rhoY: 0);
        Assert.Equal(none.Independent.Noisy.Pixels, none.Correlated.Noisy.Pixels);

        // Reproducible per seed, different across seeds; the density knobs reach the scene.
        Assert.Equal(pair.Correlated.Noisy.Pixels, SyntheticFluorescence.GenerateNoisePair(size, size, 9, 0.6, 0.6).Correlated.Noisy.Pixels);
        Assert.NotEqual(pair.Correlated.Noisy.Pixels, SyntheticFluorescence.GenerateNoisePair(size, size, 10, 0.6, 0.6).Correlated.Noisy.Pixels);
        var dense = SyntheticFluorescence.GenerateNoisePair(size, size, 9, 0.6, 0.6, new SyntheticOptions { Cells = 24, Filaments = 40, Puncta = 160 });
        Assert.True(dense.Independent.Clean.Pixels.Average() > pair.Independent.Clean.Pixels.Average());

        // DORA's own noise check (brick 14) tells the two apart at the default density.
        Assert.True(NoiseDiagnostics.Diagnose(pair.Correlated.Noisy).Correlated);
        Assert.False(NoiseDiagnostics.Diagnose(pair.Independent.Noisy).Correlated);

        Assert.Throws<ArgumentOutOfRangeException>(() => SyntheticFluorescence.GenerateNoisePair(8, 8, 1, 1.0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SyntheticFluorescence.GenerateNoisePair(8, 8, 1, 0, -0.1));
    }

    /// <summary>Layer <paramref name="l"/> recomputed with the reference row kernel from the values it read.</summary>
    private static float[] Recompute(DenoisingNet net, int l, float[] read, int h, int w)
    {
        var conv = net.Layers[l];
        var padded = new float[conv.PaddedLength(h, w)];
        conv.Pad(read, h, w, padded);
        var output = new float[conv.OutChannels * h * w];
        conv.ForwardReference(net.Parameters, padded, h, w, output);
        if (l < net.Layers.Count - 1)
            for (int i = 0; i < output.Length; i++) if (output[i] < 0f) output[i] = 0f;
        return output;
    }

    private static float[] ReadFloats(string path) => MemoryMarshal.Cast<byte, float>(File.ReadAllBytes(path)).ToArray();

    /// <summary>Pearson correlation between n(x, y) and n(x + dx, y + dy) over a size × size field.</summary>
    private static double Correlation(double[] n, int size, int dx, int dy)
    {
        var a = new List<double>();
        var b = new List<double>();
        for (int y = 0; y + dy < size; y++)
            for (int x = 0; x + dx < size; x++)
            {
                a.Add(n[y * size + x]);
                b.Add(n[(y + dy) * size + x + dx]);
            }
        double ma = a.Average(), mb = b.Average(), sab = 0, saa = 0, sbb = 0;
        for (int i = 0; i < a.Count; i++)
        {
            sab += (a[i] - ma) * (b[i] - mb);
            saa += (a[i] - ma) * (a[i] - ma);
            sbb += (b[i] - mb) * (b[i] - mb);
        }
        return sab / Math.Sqrt(saa * sbb);
    }
}
