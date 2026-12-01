using DoraBio.Core.Data;
using DoraBio.Core.IO;
using DoraBio.Core.Nn;
using DoraBio.Core.Training;
using Xunit;

namespace DoraBio.Core.Tests;

/// <summary>
/// Brick 49: NAFNet-style blocks in the U-Net (pre-registered in PATHWAY.md, 0a27f6b). Finite-difference gradients through
/// whole NAF U-Nets (both N2V2 options, unaligned too); the blocked pointwise and depthwise kernels equal their references
/// bit for bit; the box mean equals a plain 2-D loop to rounding and its backward is its adjoint; LayerNorm is per pixel;
/// tiled inference equals the whole frame bit for bit, tiles at the minimum margin included, and nothing outside
/// <see cref="NetConfig.ReceptiveRadius"/> reaches a pixel; an untrained network is the identity at every block; format 7.
/// </summary>
[Trait(Bricks.Trait, Bricks.NafBlocks)]
public class NafTests
{
    /// <summary>A NAF network with every parameter moved off its start, β and γ included (at 0 most gradients vanish).</summary>
    private static DenoisingNet Perturbed(NetConfig config, int seed, float spread = 0.2f)
    {
        var net = DenoisingNet.Create(config, seed);
        var rng = new Random(seed + 100);
        for (int i = 0; i < net.ParameterCount; i++) net.Parameters[i] += (rng.NextSingle() - 0.5f) * spread;
        return net;
    }

    [Theory]
    [InlineData(1, 8, 8, false)]
    [InlineData(2, 8, 8, false)]
    [InlineData(2, 7, 9, false)]   // unaligned: padded at the bottom and right
    [InlineData(2, 8, 12, true)]   // N2V2's options: no residual, no top skip
    public void GradientsMatchFiniteDifferences(int depth, int height, int width, bool n2v2)
    {
        var config = NetConfig.NafUNet(3, depth);
        if (n2v2) config = NetConfig.N2v2(config);
        var net = Perturbed(config, 11);
        int plane = height * width;
        var input = TestUtil.RandomPlane(plane, 1);
        var target = TestUtil.RandomPlane(plane, 2);
        var mask = TestUtil.RandomPlane(plane, 6).Select(v => v < 0.6f ? 1f : 0f).ToArray();
        var ws = net.CreateWorkspace();
        float scale = 1f / plane;
        var analytic = new float[net.ParameterCount];
        net.AccumulateGradients(input, target, mask, height, width, scale, analytic, ws);
        double Loss() => net.AccumulateGradients(input, target, mask, height, width, scale, new float[net.ParameterCount], ws) * scale;

        const float h = 3e-4f;
        int checkedCount = 0;
        for (int i = 0; i < net.ParameterCount; i += 3)
        {
            float original = net.Parameters[i];
            net.Parameters[i] = original + h;
            double plus = Loss();
            net.Parameters[i] = original - h;
            double minus = Loss();
            net.Parameters[i] = original;
            double numeric = (plus - minus) / (2 * h), a = analytic[i];
            Assert.True(Math.Abs(numeric - a) <= 2e-3 + 3e-2 * Math.Max(Math.Abs(numeric), Math.Abs(a)), $"param {i}: analytic {a:G6} vs numeric {numeric:G6}");
            checkedCount++;
        }
        Assert.True(checkedCount > 100);
        // Every parameter reaches the loss (with β and γ near 0 most gradients are small, but none is exactly zero).
        Assert.DoesNotContain(0f, analytic);
    }

    [Fact]
    public void LayerNormIsPerPixelAndItsGradientIsRight()
    {
        const int c = 5, plane = 7;
        var p = TestUtil.RandomPlane(2 * c, 3, 0.5f, 1.5f);
        var x = TestUtil.RandomPlane(c * plane, 4, -2f, 2f);
        float[] Forward(float[] input)
        {
            var norm = new float[c * plane]; var rstd = new float[plane]; var y = new float[c * plane];
            NafKernels.LayerNormForward(p, 0, c, input, plane, norm, rstd, y);
            return y;
        }
        var y0 = Forward(x);
        // Changing one pixel changes no other pixel's output.
        var x2 = (float[])x.Clone();
        for (int k = 0; k < c; k++) x2[k * plane + 3] += 1.7f * (k + 1);
        var y2 = Forward(x2);
        for (int k = 0; k < c; k++)
            for (int i = 0; i < plane; i++)
                if (i != 3) Assert.Equal(y0[k * plane + i], y2[k * plane + i]);
        // With gain 1 and shift 0, each pixel's outputs have mean 0 and variance ≈ 1 over the channels.
        var unit = new float[2 * c]; Array.Fill(unit, 1f, 0, c);
        var n = new float[c * plane]; var r = new float[plane]; var z = new float[c * plane];
        NafKernels.LayerNormForward(unit, 0, c, x, plane, n, r, z);
        for (int i = 0; i < plane; i++)
        {
            double m = Enumerable.Range(0, c).Average(k => z[k * plane + i]);
            double v = Enumerable.Range(0, c).Average(k => (z[k * plane + i] - m) * (z[k * plane + i] - m));
            Assert.True(Math.Abs(m) < 1e-5 && Math.Abs(v - 1) < 1e-3, $"pixel {i}: mean {m}, variance {v}");
        }
        // Gradient check of L = Σ r ⊙ LN(x) with respect to x and the parameters.
        var weights = TestUtil.RandomPlane(c * plane, 9, -1f, 1f);
        var normalized = new float[c * plane]; var rs = new float[plane]; var outp = new float[c * plane];
        NafKernels.LayerNormForward(p, 0, c, x, plane, normalized, rs, outp);
        var gradParams = new float[2 * c]; var gradX = new float[c * plane];
        NafKernels.LayerNormBackward(p, 0, c, normalized, rs, weights, plane, gradParams, gradX, new float[2 * plane]);
        double L(float[] xs, float[] ps)
        {
            var nn = new float[c * plane]; var rr = new float[plane]; var yy = new float[c * plane];
            NafKernels.LayerNormForward(ps, 0, c, xs, plane, nn, rr, yy);
            return yy.Select((v, i) => (double)v * weights[i]).Sum();
        }
        const float h = 1e-3f;
        for (int i = 0; i < c * plane; i++)
        {
            var xp = (float[])x.Clone(); xp[i] += h; var xm = (float[])x.Clone(); xm[i] -= h;
            double numeric = (L(xp, p) - L(xm, p)) / (2 * h);
            Assert.True(Math.Abs(numeric - gradX[i]) <= 2e-3 + 2e-2 * Math.Abs(numeric), $"x {i}: {gradX[i]} vs {numeric}");
        }
        for (int i = 0; i < 2 * c; i++)
        {
            var pp = (float[])p.Clone(); pp[i] += h; var pm = (float[])p.Clone(); pm[i] -= h;
            double numeric = (L(x, pp) - L(x, pm)) / (2 * h);
            Assert.True(Math.Abs(numeric - gradParams[i]) <= 2e-3 + 2e-2 * Math.Abs(numeric), $"param {i}: {gradParams[i]} vs {numeric}");
        }
    }

    [Theory]
    [InlineData(1, 9, 13, 2)]
    [InlineData(3, 20, 17, 7)]
    [InlineData(2, 5, 6, 3)]      // the window wider than the plane
    public void TheBoxMeanIsTheTwoDimensionalMeanAndItsBackwardItsAdjoint(int channels, int height, int width, int radius)
    {
        int n = channels * height * width;
        var x = TestUtil.RandomPlane(n, 5, -1f, 1f);
        var fast = new float[n]; var reference = new float[n];
        NafKernels.BoxMean(x, channels, height, width, radius, new float[n], fast);
        NafKernels.BoxMeanReference(x, channels, height, width, radius, reference);
        for (int i = 0; i < n; i++) Assert.True(Math.Abs(fast[i] - reference[i]) <= 1e-5f * Math.Max(1f, Math.Abs(reference[i])), $"{i}: {fast[i]} vs {reference[i]}");
        // ⟨box(x), y⟩ = ⟨x, boxᵀ(y)⟩.
        var y = TestUtil.RandomPlane(n, 6, -1f, 1f);
        var adjoint = new float[n];
        NafKernels.BoxMeanBackward(y, channels, height, width, radius, new float[n], new float[n], new float[n], adjoint);
        double left = fast.Select((v, i) => (double)v * y[i]).Sum(), right = x.Select((v, i) => (double)v * adjoint[i]).Sum();
        Assert.True(Math.Abs(left - right) <= 1e-4 * Math.Max(1, Math.Abs(left)), $"{left} vs {right}");
    }

    [Theory]
    [InlineData(3, 5, 4, 7)]
    [InlineData(16, 32, 9, 13)]
    [InlineData(6, 6, 1, 3)]
    public void BlockedKernelsEqualTheirReferencesBitForBit(int inChannels, int outChannels, int height, int width)
    {
        int plane = height * width;
        var p = TestUtil.RandomPlane(inChannels * outChannels + outChannels + outChannels * 9 + outChannels, 7, -1f, 1f);
        var input = TestUtil.RandomPlane(inChannels * plane, 8, -1f, 1f);
        var a = new float[outChannels * plane]; var b = new float[outChannels * plane];
        NafKernels.PointwiseForwardReference(p, 0, inChannels, outChannels, input, plane, a);
        NafKernels.PointwiseForward(p, 0, inChannels, outChannels, input, plane, b);
        Assert.Equal(a, b);

        int dwOffset = inChannels * outChannels + outChannels;
        var padded = new float[outChannels * (height + 2) * (width + 2)];
        NafKernels.Pad1(a, outChannels, height, width, padded);
        var c = new float[outChannels * plane]; var d = new float[outChannels * plane];
        NafKernels.DepthwiseForwardReference(p, dwOffset, outChannels, padded, height, width, c);
        NafKernels.DepthwiseForward(p, dwOffset, outChannels, padded, height, width, d);
        Assert.Equal(c, d);

        // And through a whole network.
        var net = Perturbed(NetConfig.NafUNet(4, 2), 3);
        var img = TestUtil.RandomPlane(24 * 20, 9);
        var blocked = new float[img.Length]; var refOut = new float[img.Length];
        net.Predict(img, 24, 20, blocked, net.CreateWorkspace());
        net.ReferenceKernels = true;
        net.Predict(img, 24, 20, refOut, net.CreateWorkspace());
        Assert.Equal(refOut, blocked);
    }

    [Theory]
    [InlineData(false, 16)]
    [InlineData(false, 32)]
    [InlineData(true, 16)]
    public void TiledEqualsWholeFrameBitForBit(bool n2v2, int tileCore)
    {
        var config = NetConfig.NafUNet(4, 2);
        if (n2v2) config = NetConfig.N2v2(config);
        var net = Perturbed(config, 5);
        const int w = 150, h = 133;
        var frame = TestUtil.RandomImage(w, h, 20);
        var whole = new float[w * h];
        net.Predict(frame.Pixels, h, w, whole, net.CreateWorkspace());
        var tiled = TiledInference.Denoise(net, frame, tileCore: tileCore);
        Assert.Equal(whole, tiled.Pixels);
    }

    [Fact]
    public void NothingOutsideTheReceptiveRadiusReachesAPixel()
    {
        var config = NetConfig.NafUNet(4, 2);
        int r = config.ReceptiveRadius;
        Assert.Equal(51, r);   // 1 + (18 + 20) + 12 for windows 15/7/5 at depth 2
        var net = Perturbed(config, 7);
        int size = 2 * r + 16;   // a multiple of 4
        var image = TestUtil.RandomPlane(size * size, 3);
        var baseline = new float[size * size];
        var ws = net.CreateWorkspace();
        net.Predict(image, size, size, baseline, ws);
        foreach (int cy in new[] { r + 2, r + 3, r + 4, r + 5 })   // every alignment on the 4-pixel grid
        {
            int cx = cy;
            foreach (var (dy, dx) in new[] { (0, r + 1), (r + 1, 0), (-(r + 1), 0), (0, -(r + 1)), (r + 1, r + 1) })
            {
                int y = cy + dy, x = cx + dx;
                if (y < 0 || y >= size || x < 0 || x >= size) continue;
                var moved = (float[])image.Clone();
                moved[y * size + x] += 5f;
                var output = new float[size * size];
                net.Predict(moved, size, size, output, ws);
                Assert.Equal(baseline[cy * size + cx], output[cy * size + cx]);
            }
        }
        // And something inside it does (the radius isn't vacuous): a pixel next door changes the centre.
        var near = (float[])image.Clone();
        near[(r + 2) * size + r + 3] += 5f;
        var nearOut = new float[size * size];
        net.Predict(near, size, size, nearOut, ws);
        Assert.NotEqual(baseline[(r + 2) * size + r + 2], nearOut[(r + 2) * size + r + 2]);
    }

    [Fact]
    public void AnUntrainedNetworkIsTheIdentityAtEveryBlock()
    {
        var net = DenoisingNet.Create(NetConfig.NafUNet(4, 2), 1);
        var ws = net.CreateWorkspace();
        const int h = 16, w = 20;
        net.Predict(TestUtil.RandomPlane(h * w, 2), h, w, new float[h * w], ws);
        Assert.Equal(5, ws.Naf.Length);
        foreach (var b in ws.Naf) Assert.Equal(b.Mapped, b.Output);
        // β and γ are the only parameters at 0 besides the biases: training moves them first.
        var config = NetConfig.NafUNet(4, 2);
        Assert.True(DenoisingNet.CountParameters(config) > DenoisingNet.CountParameters(NetConfig.UNet(4, 2)) / 4);
    }

    [Fact]
    public void FormatSevenRoundTripsAndTheConfigurationRefusesWhatItCantMean()
    {
        var stamp = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        foreach (var config in new[] { NetConfig.NafUNet(4, 2), NetConfig.N2v2(NetConfig.NafUNet(4, 2)), NetConfig.NafUNet(3, 1) with { TopSkip = false } })
        {
            var net = Perturbed(config, 2);
            var file = WeightsFile.Serialize(net, "naf", stamp);
            Assert.Equal(7, BitConverter.ToUInt16(file, 8));
            var (loaded, info) = WeightsFile.Load(file);
            Assert.Equal(config, info.Config);
            Assert.Equal(net.Parameters, loaded.Parameters);
            int blocksByte = file.Length - 4 - 4 * net.ParameterCount - 4 - 1;
            Assert.Equal((byte)NetBlocks.Naf, file[blocksByte]);
            var tampered = (byte[])file.Clone();
            tampered[blocksByte] = 0;
            BitConverter.GetBytes(Crc32.Compute(tampered.AsSpan(0, tampered.Length - 4))).CopyTo(tampered, tampered.Length - 4);
            Assert.Throws<InvalidDataException>(() => WeightsFile.Load(tampered));
        }
        Assert.Equal(2, BitConverter.ToUInt16(WeightsFile.Serialize(DenoisingNet.Create(NetConfig.UNet(4, 2), 1), "p", stamp), 8));
        Assert.StartsWith("NAF U-Net, depth 2, 16→32→64 features, one NAFNet block per level", NetConfig.NafUNet().ToString());
        Assert.NotEqual(NetConfig.UNet(16, 2), NetConfig.NafUNet(16, 2));
        Assert.Throws<ArgumentException>(() => (NetConfig.Default with { Blocks = NetBlocks.Naf }).Validate());
        Assert.Throws<ArgumentException>(() => (NetConfig.NafUNet() with { InputFrames = 3 }).Validate());
        Assert.Throws<ArgumentException>(() => (NetConfig.NafUNet() with { Conditioning = NetConditioning.NoiseLevel }).Validate());
    }

    [Fact]
    public void ANafNetworkTrainsDeterministically()
    {
        var data = SyntheticFluorescence.GenerateDataset(5, 64, 4).Select(p => p.Normalize().Pair).ToList();
        var config = new TrainerConfig { MaxEpochs = 2, StepsPerEpoch = 3, BatchSize = 2, PatchSize = 32, ValidationPatches = 4, Seed = 7 };
        float[] Run()
        {
            var net = DenoisingNet.Create(NetConfig.NafUNet(4, 2), 5);
            new Trainer(net, config).Train(data);
            return net.Parameters;
        }
        var a = Run();
        Assert.Equal(a, Run());
        Assert.NotEqual(DenoisingNet.Create(NetConfig.NafUNet(4, 2), 5).Parameters, a);
    }
}
