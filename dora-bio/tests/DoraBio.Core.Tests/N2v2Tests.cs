using System.Runtime.InteropServices;
using System.Security.Cryptography;
using DoraBio.Core.Data;
using DoraBio.Core.IO;
using DoraBio.Core.Nn;
using DoraBio.Core.Training;
using Xunit;

namespace DoraBio.Core.Tests;

/// <summary>
/// Brick 46: N2V2's pieces (Höck et al. 2022), as pre-registered in PATHWAY.md. A network without the global residual
/// predicts the signal itself (denoised = net(x)) in Predict, tiling, the denoiser, the trainer's loss and Adapt to
/// sample; a U-Net without the top skip feeds e₀ only to the pool; both write weights format 6, and every older format is
/// written byte for byte as before. Median replacement fills a blind spot from pixels that no blind spot hides, read from
/// the original patch, so the result doesn't depend on the order of the blind spots; the neighbour rule is unchanged.
/// </summary>
[Trait(Bricks.Trait, Bricks.N2v2Pieces)]
public class N2v2Tests
{
    private static NetConfig N2v2UNet(int features = 4, int depth = 2) => NetConfig.N2v2(NetConfig.UNet(features, depth));

    private static NetConfig Variant(string kind) => kind switch
    {
        "n2v2" => N2v2UNet(3, 2),
        "no-top-skip" => NetConfig.UNet(3, 2) with { TopSkip = false },
        "no-residual" => NetConfig.UNet(3, 2) with { ResidualBase = NetResidualBase.None },
        "dilated" => new NetConfig(4, [1, 2, 1]) with { ResidualBase = NetResidualBase.None },
        _ => throw new ArgumentException(kind),
    };

    private static string Hash(ReadOnlySpan<float> values) => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(values)))[..16];

    private static float ReferenceMedian(List<float> values)
    {
        values.Sort();
        int n = values.Count;
        return n % 2 == 1 ? values[n / 2] : 0.5f * (values[n / 2 - 1] + values[n / 2]);
    }

    // ---- The network without the residual and without the top skip ------------------------------------------------

    [Theory]
    [InlineData("n2v2", 16, 16)]
    [InlineData("n2v2", 13, 17)]       // unaligned: padded and cropped, still no residual
    [InlineData("no-residual", 13, 17)]
    [InlineData("dilated", 13, 17)]
    public void WithoutTheResidualTheOutputIsTheNetworksOwn(string kind, int height, int width)
    {
        var config = Variant(kind);
        var net = DenoisingNet.Create(config, 3);
        int plane = height * width;
        var input = TestUtil.RandomPlane(plane, 4);
        var output = new float[plane];

        // All-zero parameters: the network outputs 0, so the denoised plane is 0 everywhere, not the input.
        var zero = DenoisingNet.FromParameters(config, new float[net.ParameterCount]);
        zero.Predict(input, height, width, output, zero.CreateWorkspace());
        Assert.All(output, v => Assert.Equal(0f, v));

        // The same parameters with the residual give input − r, so the two outputs add up to the input.
        var withResidual = DenoisingNet.FromParameters(config with { ResidualBase = NetResidualBase.CentreFrame }, (float[])net.Parameters.Clone());
        var residualOutput = new float[plane];
        net.Predict(input, height, width, output, net.CreateWorkspace());
        withResidual.Predict(input, height, width, residualOutput, withResidual.CreateWorkspace());
        for (int i = 0; i < plane; i++)
            Assert.True(Math.Abs(output[i] + residualOutput[i] - input[i]) <= 1e-5f, $"pixel {i}: {output[i]} + {residualOutput[i]} vs {input[i]}");
        // Untrained, it outputs about 0 in normalized units, not about its input (so its untrained score isn't comparable).
        Assert.True(output.Average(MathF.Abs) < 0.5 * input.Average(MathF.Abs), $"untrained output averages {output.Average(MathF.Abs):G3}");
    }

    [Theory]
    [InlineData("n2v2", 8, 8)]
    [InlineData("n2v2", 7, 9)]          // unaligned: padded pixels carry no loss
    [InlineData("no-top-skip", 8, 8)]
    [InlineData("no-residual", 7, 9)]
    [InlineData("dilated", 8, 9)]
    public void GradientsMatchFiniteDifferences(string kind, int height, int width)
    {
        var net = DenoisingNet.Create(Variant(kind), seed: 11);
        var rng = new Random(5);
        for (int i = 0; i < net.ParameterCount; i++) net.Parameters[i] += (rng.NextSingle() - 0.5f) * 0.2f;
        int plane = height * width;
        var input = TestUtil.RandomPlane(plane, 1);
        var target = TestUtil.RandomPlane(plane, 2);
        var mask = TestUtil.RandomPlane(plane, 6).Select(v => v < 0.5f ? 1f : 0f).ToArray();   // blind spots: part of the plane
        var ws = net.CreateWorkspace();
        float scale = 1f / plane;
        var analytic = new float[net.ParameterCount];
        net.AccumulateGradients(input, target, mask, height, width, scale, analytic, ws);
        double Loss() => net.AccumulateGradients(input, target, mask, height, width, scale, new float[net.ParameterCount], ws) * scale;

        int firstWeights = net.Layers[0].WeightCount;
        var indices = Enumerable.Range(0, net.ParameterCount).Where(i => i < firstWeights || i % 5 == 0).ToList();
        const float h = 3e-4f;   // at 1e-3 a few differences straddle a ReLU kink of this small net; 3e-4 and 1e-4 agree with backprop
        foreach (int i in indices)
        {
            float original = net.Parameters[i];
            net.Parameters[i] = original + h;
            double plus = Loss();
            net.Parameters[i] = original - h;
            double minus = Loss();
            net.Parameters[i] = original;
            double numeric = (plus - minus) / (2 * h), a = analytic[i];
            Assert.True(Math.Abs(numeric - a) <= 2e-3 + 2e-2 * Math.Max(Math.Abs(numeric), Math.Abs(a)), $"param {i}: analytic {a:G6} vs numeric {numeric:G6}");
        }
        Assert.Contains(analytic, g => Math.Abs(g) > 1e-4f);

        // The loss it returns is Σ mask·(output − target)² of what Predict gives, with no residual subtracted.
        var output = new float[plane];
        net.Predict(input, height, width, output, ws);
        double expected = 0;
        for (int i = 0; i < plane; i++) expected += mask[i] * (output[i] - target[i]) * (double)(output[i] - target[i]);
        Assert.True(Math.Abs(expected - Loss() / scale) <= 1e-4 * Math.Max(1, expected), $"loss {Loss() / scale:G8} vs {expected:G8}");
    }

    [Fact]
    public void WithoutTheTopSkipTheLastDecoderLevelSeesOnlyTheUpsampledFeatures()
    {
        var plain = DenoisingNet.Create(NetConfig.UNet(4, 2), 1);
        var noSkip = DenoisingNet.Create(NetConfig.UNet(4, 2) with { TopSkip = false }, 2);
        const int dec1 = 2 * (2 + 1), dec0 = dec1 + 2;   // Dec(1, 0) and Dec(0, 0) at depth 2
        Assert.Equal(8 + 4, plain.Layers[dec0].InChannels);
        Assert.Equal(8, noSkip.Layers[dec0].InChannels);
        Assert.Equal(16 + 8, plain.Layers[dec1].InChannels);   // the deeper skip stays
        Assert.Equal(16 + 8, noSkip.Layers[dec1].InChannels);
        Assert.Equal(plain.ParameterCount - 4 * 4 * 9, noSkip.ParameterCount);
        Assert.Equal(plain.ParameterCount - 4 * 4 * 9, DenoisingNet.CountParameters(N2v2UNet(4, 2)));

        // e₀ reaches nothing but the pool: the network equals a plain U-Net whose Dec(0, 0) weights on e₀ are zero.
        var rng = new Random(8);
        for (int i = 0; i < noSkip.ParameterCount; i++) noSkip.Parameters[i] += (rng.NextSingle() - 0.5f) * 0.2f;
        var equivalent = new float[plain.ParameterCount];
        for (int l = 0; l < noSkip.Layers.Count; l++)
        {
            var from = noSkip.Layers[l];
            var to = plain.Layers[l];
            for (int oc = 0; oc < to.OutChannels; oc++)
            {
                for (int ic = 0; ic < from.InChannels; ic++)   // the upsampled channels come first in the stacked input
                    for (int t = 0; t < 9; t++)
                        equivalent[to.WeightOffset + (oc * to.InChannels + ic) * 9 + t] = noSkip.Parameters[from.WeightOffset + (oc * from.InChannels + ic) * 9 + t];
                equivalent[to.BiasOffset + oc] = noSkip.Parameters[from.BiasOffset + oc];
            }
        }
        var zeroedSkip = DenoisingNet.FromParameters(NetConfig.UNet(4, 2), equivalent);
        foreach (var (h, w) in new[] { (16, 16), (13, 18) })
        {
            var input = TestUtil.RandomPlane(h * w, 3);
            var a = new float[h * w];
            var b = new float[h * w];
            noSkip.Predict(input, h, w, a, noSkip.CreateWorkspace());
            zeroedSkip.Predict(input, h, w, b, zeroedSkip.CreateWorkspace());
            for (int i = 0; i < a.Length; i++) Assert.True(Math.Abs(a[i] - b[i]) <= 1e-6f, $"{h}x{w} pixel {i}: {a[i]} vs {b[i]}");
        }
    }

    [Fact]
    public void TiledEqualsWholeFrameAndTheDenoiserAddsNoResidual()
    {
        var net = DenoisingNet.Create(N2v2UNet(4, 2), 5);
        const int w = 70, h = 53;
        var frame = TestUtil.RandomImage(w, h, 20);
        var whole = new float[w * h];
        net.Predict(frame.Pixels, h, w, whole, net.CreateWorkspace());
        var tiled = TiledInference.Denoise(net, frame, tileCore: 16);
        for (int i = 0; i < whole.Length; i++) Assert.True(Math.Abs(whole[i] - tiled.Pixels[i]) <= 1e-5f, $"pixel {i}: {whole[i]} vs {tiled.Pixels[i]}");

        // FrameDenoiser with all-zero parameters: the normalized output is 0, so every pixel comes back as the frame's
        // low percentile, the value 0 maps to. A residual network would give the frame back instead.
        var raw = SyntheticFluorescence.Generate(64, 48, 2).Noisy;
        var zero = DenoisingNet.FromParameters(net.Config, new float[net.ParameterCount]);
        var low = Normalization.FromPercentiles(raw.Pixels).Low;
        Assert.All(new FrameDenoiser(zero, tileCore: 16).Denoise(raw).Output.Pixels, v => Assert.Equal(low, v));
        var residualZero = DenoisingNet.FromParameters(NetConfig.UNet(4, 2) with { TopSkip = false }, new float[net.ParameterCount]);
        var passedThrough = new FrameDenoiser(residualZero, tileCore: 16).Denoise(raw).Output.Pixels;
        for (int i = 0; i < raw.Length; i++) Assert.True(Math.Abs(passedThrough[i] - raw.Pixels[i]) <= 1e-3f * Math.Max(1f, Math.Abs(raw.Pixels[i])));

        // A routed pair may mix a network without the residual with one that has it: both take the frame alone.
        var routed = new FrameDenoiser(net, DenoisingNet.Create(NetConfig.Default, 1), tileCore: 16);
        Assert.Equal(raw.Length, routed.Denoise(raw).Output.Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheTrainerAndAdaptToSampleScoreTheOutputItself(bool direct)
    {
        // Constant images of value c and all-zero parameters: without the residual the output is 0, so the first step's
        // loss is c²; with the residual the output is the blind-spot-filled input, c everywhere, so the loss is 0.
        const float c = 0.5f;
        var config = direct ? N2v2UNet(4, 2) : NetConfig.UNet(4, 2) with { TopSkip = false };
        int count = DenoisingNet.CountParameters(config);
        float expected = direct ? c * c : 0f;
        GrayImage Constant(int side) => new(side, side, Enumerable.Repeat(c, side * side).ToArray());

        var images = Enumerable.Range(0, 5).Select(i => new ImagePair(Constant(40), null, $"g{i}", $"n{i}")).ToList();
        var trainerNet = DenoisingNet.FromParameters(config, new float[count]);
        var result = new Trainer(trainerNet, new TrainerConfig { MaxEpochs = 1, StepsPerEpoch = 1, BatchSize = 2, PatchSize = 32, ValidationPatches = 2, Seed = 1 })
            .Train(images);
        Assert.True(Math.Abs(expected - result.History[0].TrainLoss) <= 1e-6, $"train loss {result.History[0].TrainLoss:G8}, expected {expected}");

        var adapterNet = DenoisingNet.FromParameters(config, new float[count]);
        var losses = new OnlineAdapter(adapterNet, patchSize: 32, batchSize: 2).Adapt(Constant(48), 1);
        Assert.True(Math.Abs(expected - losses[0]) <= 1e-6, $"adapt loss {losses[0]:G8}, expected {expected}");
    }

    // ---- Median replacement --------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0.02f, 1)]
    [InlineData(0.1f, 2)]    // cell 3: windows hold several other blind spots
    [InlineData(0.25f, 3)]   // cell 2
    public void PlainMedianReadsOnlyPixelsNoBlindSpotHides(float ratio, int seed)
    {
        const int size = 32;
        var original = TestUtil.RandomPlane(size * size, 40 + seed);
        var masked = new float[size * size];
        var loss = new float[size * size];
        int n = BlindSpot.Apply(original, masked, loss, size, ratio, new Random(seed), replacement: BlindSpotReplacement.Median);
        Assert.Equal(n, loss.Count(m => m == 1f));
        int evenWindows = 0;
        for (int i = 0; i < size * size; i++)
        {
            if (loss[i] == 0f) { Assert.Equal(original[i], masked[i]); continue; }
            int y = i / size, x = i % size;
            var sources = new List<float>();
            for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++)
                {
                    int ny = y + dy, nx = x + dx;
                    if ((dx != 0 || dy != 0) && ny >= 0 && ny < size && nx >= 0 && nx < size && loss[ny * size + nx] == 0f)
                        sources.Add(original[ny * size + nx]);
                }
            if (sources.Count % 2 == 0) evenWindows++;
            // Depends only on the original patch and the set of blind spots: the same whichever was filled first.
            Assert.Equal(ReferenceMedian(sources), masked[i]);
        }
        Assert.True(evenWindows > 0, "no window had an even count");
        AssertHiddenPixelsAreNeverRead(original, masked, loss, size, ratio, seed, null);
    }

    [Theory]
    [InlineData("diamond-2", 0.02f, 1)]
    [InlineData("diamond-2", 0.05f, 2)]   // footprints reach into each other's rings
    [InlineData("square-1", 0.02f, 3)]
    public void StructuredMedianFillsEachCentreFromItsRing(string footprintText, float ratio, int seed)
    {
        const int size = 48;
        var footprint = MaskFootprint.Parse(footprintText);
        var original = TestUtil.RandomPlane(size * size, 60 + seed);
        var masked = new float[size * size];
        var loss = new float[size * size];
        BlindSpot.Apply(original, masked, loss, size, ratio, new Random(seed), footprint: footprint, replacement: BlindSpotReplacement.Median);

        var hidden = new bool[size * size];
        for (int i = 0; i < size * size; i++)
        {
            if (loss[i] == 0f) continue;
            hidden[i] = true;
            foreach (var (dx, dy) in footprint.Offsets())
            {
                int ny = i / size + dy, nx = i % size + dx;
                if (ny >= 0 && ny < size && nx >= 0 && nx < size) hidden[ny * size + nx] = true;
            }
        }
        var unhiddenValues = original.Where((_, q) => !hidden[q]).ToHashSet();
        int shortRings = 0;
        for (int i = 0; i < size * size; i++)
        {
            if (!hidden[i]) { Assert.Equal(original[i], masked[i]); continue; }
            if (loss[i] == 0f) { Assert.Contains(masked[i], unhiddenValues); continue; }   // the rest of a footprint: the neighbour rule
            var ring = new List<float>();
            foreach (var (dx, dy) in BlindSpot.RingOffsets)
            {
                int ny = i / size + dy, nx = i % size + dx;
                if (ny >= 0 && ny < size && nx >= 0 && nx < size && !hidden[ny * size + nx]) ring.Add(original[ny * size + nx]);
            }
            if (ring.Count < 12) shortRings++;
            if (ring.Count == 0) Assert.Contains(masked[i], unhiddenValues);
            else Assert.Equal(ReferenceMedian(ring), masked[i]);
        }
        Assert.True(shortRings > 0, "no ring lost a pixel to the patch edge or another footprint");
        AssertHiddenPixelsAreNeverRead(original, masked, loss, size, ratio, seed, footprint);
    }

    /// <summary>
    /// Plants a sentinel in every hidden pixel of the original and masks again with the same seed: the blind spots fall in
    /// the same places (their draws don't depend on the values), so if no hidden pixel is ever a source, every filled value
    /// is exactly what it was.
    /// </summary>
    private static void AssertHiddenPixelsAreNeverRead(float[] original, float[] masked, float[] loss, int size, float ratio, int seed,
        MaskFootprint? footprint)
    {
        var hidden = new bool[size * size];
        for (int i = 0; i < hidden.Length; i++)
        {
            if (loss[i] == 0f) continue;
            hidden[i] = true;
            if (footprint is null) continue;
            foreach (var (dx, dy) in footprint.Offsets())
            {
                int ny = i / size + dy, nx = i % size + dx;
                if (ny >= 0 && ny < size && nx >= 0 && nx < size) hidden[ny * size + nx] = true;
            }
        }
        var planted = original.Select((v, i) => hidden[i] ? 1e6f + i : v).ToArray();
        var again = new float[size * size];
        var lossAgain = new float[size * size];
        BlindSpot.Apply(planted, again, lossAgain, size, ratio, new Random(seed), footprint: footprint, replacement: BlindSpotReplacement.Median);
        Assert.Equal(loss, lossAgain);
        for (int i = 0; i < hidden.Length; i++)
            if (hidden[i]) Assert.Equal(masked[i], again[i]);
    }

    [Fact]
    public void MedianReplacementIsDeterministicForASeed()
    {
        foreach (var footprint in new MaskFootprint?[] { null, StructuredMasking.DefaultFootprint })
        {
            var original = TestUtil.RandomPlane(64 * 64, 7);
            (float[] Masked, float[] Loss) Run(int seed)
            {
                var masked = new float[64 * 64];
                var loss = new float[64 * 64];
                BlindSpot.Apply(original, masked, loss, 64, 0.02f, new Random(seed), footprint: footprint, replacement: BlindSpotReplacement.Median);
                return (masked, loss);
            }
            var (a, la) = Run(5);
            var (b, lb) = Run(5);
            Assert.Equal(a, b);
            Assert.Equal(la, lb);
            Assert.NotEqual(la, Run(6).Loss);
        }
    }

    [Fact]
    public void AWindowWithNothingEligibleFallsBackToTheNeighbourRule()
    {
        // A mask ratio of 0.5 rounds to one blind spot per pixel: every pixel is hidden, so no window has a source, and
        // each pixel copies a random neighbour within radius 2 as before brick 46.
        const int size = 8;
        var original = TestUtil.RandomPlane(size * size, 3);
        var masked = new float[size * size];
        var loss = new float[size * size];
        Assert.Equal(size * size, BlindSpot.Apply(original, masked, loss, size, 0.5f, new Random(2), replacement: BlindSpotReplacement.Median));
        for (int i = 0; i < size * size; i++)
        {
            int y = i / size, x = i % size;
            var window = new List<float>();
            for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++)
                {
                    int ny = Math.Clamp(y + dy, 0, size - 1), nx = Math.Clamp(x + dx, 0, size - 1);
                    if (ny != y || nx != x) window.Add(original[ny * size + nx]);
                }
            Assert.Contains(masked[i], window);
        }
    }

    [Fact]
    public void TheMedianAndTheRing()
    {
        Assert.Equal(2f, BlindSpot.Median(new float[] { 3, 1, 2 }));
        Assert.Equal(2.5f, BlindSpot.Median(new float[] { 4, 1, 3, 2 }));   // even: the mean of the two middle values
        Assert.Equal(7f, BlindSpot.Median(new float[] { 7 }));
        Assert.Throws<ArgumentException>(() => BlindSpot.Median(Array.Empty<float>()));
        Assert.Equal(12, BlindSpot.RingOffsets.Length);
        Assert.All(BlindSpot.RingOffsets, o => Assert.Equal(3, Math.Abs(o.Dx) + Math.Abs(o.Dy)));
        Assert.Equal(12, BlindSpot.RingOffsets.Distinct().Count());
        // Just outside diamond-2: no ring pixel is in the default footprint.
        Assert.Empty(BlindSpot.RingOffsets.Intersect(StructuredMasking.DefaultFootprint.Offsets()));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BlindSpot.Apply(new float[64], new float[64], new float[64], 8, 0.02f, new Random(1), replacement: (BlindSpotReplacement)7));
    }

    [Theory]
    [InlineData(null, 0, "E48D6B81FD6408EA", "B8D33933A522E18D")]
    [InlineData(null, 2, "B369E47457F516E9", "D2AAE76BF9A38F2C")]
    [InlineData("diamond-2", 0, "1ADFF7FCC23DAA68", "D93A5F044558EA79")]
    [InlineData("square-1", 2, "B014B2B869B8FE00", "448FBC23CC6BFCB9")]
    public void TheNeighbourRuleIsUnchanged(string? footprintText, int seed, string maskedHash, string lossHash)
    {
        // Pinned from 5f18f10, before brick 46: brick 47 reuses brick 44 part B's runs as its B0, which needs the default
        // masking to draw and fill exactly as it did. Four masks in a row from one generator, as training draws them.
        var footprint = footprintText is null ? null : MaskFootprint.Parse(footprintText);
        foreach (var replacement in new BlindSpotReplacement?[] { null, BlindSpotReplacement.Neighbour })
        {
            var original = TestUtil.RandomPlane(64 * 64, 10 + seed);
            var masked = new float[64 * 64];
            var loss = new float[64 * 64];
            var rng = new Random(seed);
            for (int k = 0; k < 4; k++)
            {
                if (replacement is { } r) BlindSpot.Apply(original, masked, loss, 64, 0.02f, rng, footprint: footprint, replacement: r);
                else BlindSpot.Apply(original, masked, loss, 64, 0.02f, rng, footprint: footprint);
            }
            Assert.Equal((maskedHash, lossHash), (Hash(masked), Hash(loss)));
        }
    }

    [Fact]
    public void TheSamplerAndTheValidationLossUseTheReplacement()
    {
        // Independent noise around a flat level: a copied neighbour misses the hidden pixel by about 2σ² in squared error,
        // a 24-pixel median by about σ² (plus the median's own small variance), so median replacement roughly halves the
        // validation loss of a network that changes nothing. Training batches follow the same rule.
        var noise = TestUtil.RandomImage(96, 96, 12);
        var images = Enumerable.Range(0, 5).Select(i => new ImagePair(noise.Crop(i * 8, i * 4, 64, 64), null, $"g{i}", $"n{i}")).ToList();
        var identity = DenoisingNet.FromParameters(NetConfig.Default, new float[DenoisingNet.CountParameters(NetConfig.Default)]);
        double ValidationLoss(BlindSpotReplacement replacement) =>
            new ValidationSet(images, new TrainerConfig { PatchSize = 32, ValidationPatches = 24, Seed = 4, Replacement = replacement }).Evaluate(identity).Loss;
        double neighbour = ValidationLoss(BlindSpotReplacement.Neighbour), median = ValidationLoss(BlindSpotReplacement.Median);
        Assert.True(median < 0.75 * neighbour, $"median {median:G4} vs neighbour {neighbour:G4}");

        var sampler = new PatchSampler(images, 32, TrainingMode.Noise2Void, 0.02f, new Random(3), replacement: BlindSpotReplacement.Median);
        Assert.Equal(BlindSpotReplacement.Median, sampler.Replacement);
        var batch = new TrainingBatch(4, 32);
        sampler.Fill(batch);
        for (int s = 0; s < batch.Count; s++)
        {
            Span<float> input = batch.Input(s), target = batch.Target(s), mask = batch.Mask(s);
            for (int i = 0; i < 32 * 32; i++)
            {
                if (mask[i] == 0f) { Assert.Equal(target[i], input[i]); continue; }
                var sources = new List<float>();
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        int ny = i / 32 + dy, nx = i % 32 + dx;
                        if ((dx != 0 || dy != 0) && ny >= 0 && ny < 32 && nx >= 0 && nx < 32 && mask[ny * 32 + nx] == 0f) sources.Add(target[ny * 32 + nx]);
                    }
                Assert.Equal(ReferenceMedian(sources), input[i]);
            }
        }
    }

    // ---- Weights format 6, the configuration and routing ----------------------------------------------------------

    [Fact]
    public void TheOptionsWriteFormatSixAndOlderFormatsAreUnchanged()
    {
        var stamp = new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc);
        ushort Format(NetConfig config) => BitConverter.ToUInt16(WeightsFile.Serialize(DenoisingNet.Create(config, 1), "p", stamp), 8);
        Assert.Equal(2, Format(NetConfig.Default));
        Assert.Equal(2, Format(NetConfig.UNet(4, 1)));
        Assert.Equal(3, Format(NetConfig.UNet(4, 1) with { Conditioning = NetConditioning.NoiseLevel }));
        Assert.Equal(4, Format(NetConfig.UNet(4, 1) with { InputFrames = 3 }));
        Assert.Equal(5, Format(NetConfig.SkipCentre(NetConfig.UNet(4, 1))));

        foreach (var config in new[] { N2v2UNet(4, 2), NetConfig.UNet(4, 2) with { TopSkip = false },
                     NetConfig.UNet(4, 2) with { ResidualBase = NetResidualBase.None }, Variant("dilated") })
        {
            var net = DenoisingNet.Create(config, 7);
            var file = WeightsFile.Serialize(net, "n2v2", stamp);
            Assert.Equal(6, BitConverter.ToUInt16(file, 8));
            var (loaded, info) = WeightsFile.Load(file);
            Assert.Equal(config, info.Config);
            Assert.Equal((config.PredictsSignal, config.TopSkip), (loaded.Config.PredictsSignal, loaded.Config.TopSkip));
            Assert.Equal(net.Parameters, loaded.Parameters);

            int baseByte = file.Length - 4 - 4 * net.ParameterCount - 4 - 2, skipByte = baseByte + 1;
            Assert.Equal(((byte)config.ResidualBase, (byte)(config.TopSkip ? 1 : 0)), (file[baseByte], file[skipByte]));
            foreach (var (at, value) in new[] { (baseByte, (byte)NetResidualBase.NeighbourMean), (baseByte, (byte)3), (skipByte, (byte)2) })
                Assert.Throws<InvalidDataException>(() => WeightsFile.Load(Tampered(file, (at, value))));
            // Both bytes at their defaults: format 6 must change something, so this is refused rather than read as plain.
            Assert.Throws<InvalidDataException>(() => WeightsFile.Load(Tampered(file, (baseByte, (byte)0), (skipByte, (byte)1))));
        }
        Assert.Contains("no residual", N2v2UNet().ToString());
        Assert.Contains("no top skip", N2v2UNet().ToString());
        Assert.Equal(NetConfig.UNet(4, 2).ToString() + ", no residual (predicts the signal), no top skip", N2v2UNet().ToString());
    }

    private static byte[] Tampered(byte[] file, params (int At, byte Value)[] changes)
    {
        var copy = (byte[])file.Clone();
        foreach (var (at, value) in changes) copy[at] = value;
        BitConverter.GetBytes(Crc32.Compute(copy.AsSpan(0, copy.Length - 4))).CopyTo(copy, copy.Length - 4);
        return copy;
    }

    [Fact]
    public void TheConfigurationRefusesWhatItCantMean()
    {
        Assert.NotEqual(NetConfig.UNet(4, 2), N2v2UNet());
        Assert.NotEqual(NetConfig.UNet(4, 2), NetConfig.UNet(4, 2) with { TopSkip = false });   // the top skip is part of equality
        Assert.Equal(N2v2UNet(), NetConfig.UNet(4, 2) with { ResidualBase = NetResidualBase.None, TopSkip = false });
        Assert.Throws<ArgumentException>(() => NetConfig.N2v2(NetConfig.Default));
        Assert.Throws<ArgumentException>(() => (NetConfig.Default with { TopSkip = false }).Validate());
        Assert.Throws<ArgumentException>(() => (N2v2UNet() with { InputFrames = 3 }).Validate());
        Assert.Throws<ArgumentException>(() => (N2v2UNet() with { Conditioning = NetConditioning.NoiseLevel }).Validate());
        Assert.Throws<ArgumentException>(() => new FrameDenoiser(DenoisingNet.Create(N2v2UNet(), 1),
            DenoisingNet.Create(NetConfig.SkipCentre(NetConfig.UNet(4, 1)), 1)));   // a routed pair still takes the same frames
    }

    [Fact]
    public void RoutingGivesTheUNetOptionToTheIndependentNetworkOnly()
    {
        var baseConfig = new TrainerConfig { Replacement = BlindSpotReplacement.Median, Seed = 2026 };
        var independent = RoutedNoise2Void.Independent(baseConfig, n2v2UNet: true);
        Assert.Equal(NetConfig.N2v2(NetConfig.UNet(16, 2)), independent.Network);
        Assert.Equal(NetConfig.UNet(16, 2), RoutedNoise2Void.Independent(baseConfig).Network);
        var correlated = RoutedNoise2Void.Correlated(baseConfig);
        Assert.Equal(NetConfig.Default, correlated.Network);
        Assert.All(new[] { independent, correlated }, r => Assert.Equal(BlindSpotReplacement.Median, r.Trainer.Replacement));
        Assert.Throws<ArgumentException>(() => RoutedNoise2Void.Independent(baseConfig, 3, n2v2UNet: true));

        // Neither option is a recipe option, so neither turns Noise2Void's routing off.
        Assert.False(new TrainRequest { Out = "w.bin", Replacement = "median", N2v2Unet = true }.ChoosesRecipe);
        Assert.DoesNotContain("replacement", Recipes.RecipeOptions);
        Assert.DoesNotContain("n2v2-unet", Recipes.RecipeOptions);

        // A mixed set: the U-Net predicts the signal without the top skip; the dilated network keeps both, and both
        // trained with median replacement, which their provenance says.
        var frame = NoiseDiagnosticsTests.Frame;
        var correlatedImage = NoiseDiagnosticsTests.SmoothedNoise(alongY: true);
        var images = new List<ImagePair>
        {
            new(frame.Noisy, null, "a", "independent-a"), new(frame.Noisy.Crop(0, 0, 192, 192), null, "b", "independent-b"),
            new(correlatedImage, null, "c", "correlated-c"), new(correlatedImage.Crop(32, 32, 192, 192), null, "d", "correlated-d"),
        }.Select(p => p.Normalize().Pair).ToList();
        string dir = TestUtil.TempDirectory(), outPath = Path.Combine(dir, "w.bin");
        var config = new TrainerConfig { MaxEpochs = 1, StepsPerEpoch = 1, BatchSize = 2, PatchSize = 32, ValidationPatches = 2, Seed = 3,
            Replacement = BlindSpotReplacement.Median };
        var trained = RoutedNoise2Void.Train(images, config, outPath, "test data", minimumImages: 1, n2v2UNet: true);
        Assert.Equal([NoiseKind.Independent, NoiseKind.Correlated], trained.Select(t => t.Kind));
        var (unet, unetInfo) = WeightsFile.Load(outPath);
        var (dilated, dilatedInfo) = WeightsFile.Load(RoutedNoise2Void.CorrelatedPath(outPath));
        Assert.Equal(NetConfig.N2v2(NetConfig.UNet(16, 2)), unet.Config);
        Assert.Equal(NetConfig.Default, dilated.Config);
        Assert.Contains("N2V2's: no residual, no top skip", unetInfo.Provenance);
        Assert.DoesNotContain("N2V2's: no residual", dilatedInfo.Provenance);
        Assert.All(new[] { unetInfo, dilatedInfo }, i => Assert.Contains("median blind-spot replacement (N2V2)", i.Provenance));
    }

    [Fact]
    public void ThePipelineMapsTheOptions()
    {
        var images = SyntheticFluorescence.GenerateDataset(5, 64, 4).Select(p => new ImagePair(p.Normalize().Pair.Noisy, null, p.GroupId, p.Name)).ToList();
        string dir = TestUtil.TempDirectory();
        TrainRequest Request(string name) => new()
        {
            Dataset = images, DatasetName = "synthetic", Out = Path.Combine(dir, name), Epochs = 1, Steps = 1, Batch = 2, Patch = 32, Seed = 3,
        };
        // Routing off (a recipe option): the chosen U-Net takes N2V2's changes, and the record names the replacement.
        var models = Pipeline.Train(Request("off.bin") with { Arch = "unet", Features = 4, Replacement = "median", N2v2Unet = true });
        var (net, info) = WeightsFile.Load(Assert.Single(models).WeightsPath);
        Assert.Equal(N2v2UNet(4, 2), net.Config);
        Assert.Contains("median blind-spot replacement (N2V2)", info.Provenance);
        // Routed (no recipe option): the independent-noise network is N2V2's U-Net.
        var routed = Pipeline.Train(Request("routed.bin") with { N2v2Unet = true });
        Assert.All(routed, m => Assert.Equal(NoiseKind.Independent, m.Kind));
        Assert.Equal(NetConfig.N2v2(NetConfig.UNet(16, 2)), WeightsFile.Load(routed[0].WeightsPath).Net.Config);
        // Refused: N2V2's U-Net on the dilated network, an unknown replacement, a replacement outside Noise2Void.
        Assert.Throws<ArgumentException>(() => Pipeline.Train(Request("x.bin") with { Arch = "dilated", N2v2Unet = true }));
        Assert.Throws<ArgumentException>(() => Pipeline.Train(Request("y.bin") with { Replacement = "mean" }));
        var paired = SyntheticFluorescence.GenerateDataset(3, 64, 5).Select(p => p.Normalize().Pair).ToList();
        Assert.Throws<ArgumentException>(() => Pipeline.Train(Request("z.bin") with { Dataset = paired, Mode = "supervised", Replacement = "median" }));
    }
}
