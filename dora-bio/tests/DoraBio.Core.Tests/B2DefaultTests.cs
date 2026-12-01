using DoraBio.Core.Data;
using DoraBio.Core.IO;
using Xunit;

namespace DoraBio.Core.Tests;

/// <summary>
/// Brick 52: B2 (brick 47's `--n2v2-unet`) passed both pre-registered steps, so routed Noise2Void's independent-noise network
/// is N2V2's U-Net by default. The default is exactly the explicit option, bit for bit; `--unet residual` (N2v2Unet = false)
/// still trains the U-Net with its residual and top skip, in format 2 as before; single-network training is untouched.
/// The default reaches single-frame training only (N2V2's U-Net is single-frame): gate 39 trains a routed 3-frame network
/// with the defaults, end to end from the CLI.
/// </summary>
[Trait(Bricks.Trait, Bricks.B2Recheck)]
public class B2DefaultTests
{
    private static int Format(string path)
    {
        using var file = File.OpenRead(path);
        var bytes = new byte[10];
        file.ReadExactly(bytes);
        return BitConverter.ToUInt16(bytes, 8);
    }

    [Fact]
    public void RoutedNoise2VoidTrainsN2v2sUNetByDefaultAndTheResidualOneByName()
    {
        Assert.Equal("n2v2", Recipes.DefaultN2vUNet);
        Assert.StartsWith("unet=n2v2 replacement=neighbour ", Recipes.DescribeN2vPieces());

        var images = SyntheticFluorescence.GenerateDataset(5, 64, 4).Select(p => new ImagePair(p.Normalize().Pair.Noisy, null, p.GroupId, p.Name)).ToList();
        string dir = TestUtil.TempDirectory();
        TrainRequest Request(string name) => new()
        {
            Dataset = images, DatasetName = "synthetic", Out = Path.Combine(dir, name), Epochs = 1, Steps = 2, Batch = 2, Patch = 32, Seed = 5,
        };

        string byDefault = Assert.Single(Pipeline.Train(Request("default.bin"))).WeightsPath;
        var (net, info) = WeightsFile.Load(byDefault);
        Assert.True(net.Config.PredictsSignal);
        Assert.False(net.Config.TopSkip);
        Assert.Contains("routed (Q20)", info.Provenance);
        Assert.Contains("(N2V2's: no residual, no top skip)", info.Provenance);
        Assert.Equal(6, Format(byDefault));

        // The default is the explicit option, bit for bit.
        string asked = Assert.Single(Pipeline.Train(Request("asked.bin") with { N2v2Unet = true })).WeightsPath;
        Assert.Equal(WeightsFile.ContentHash(net), WeightsFile.ContentHash(WeightsFile.Load(asked).Net));

        // --unet residual: the earlier default, in format 2 as before, routing still on.
        string residual = Assert.Single(Pipeline.Train(Request("residual.bin") with { N2v2Unet = false })).WeightsPath;
        var (old, oldInfo) = WeightsFile.Load(residual);
        Assert.False(old.Config.PredictsSignal);
        Assert.True(old.Config.TopSkip);
        Assert.Contains("routed (Q20)", oldInfo.Provenance);
        Assert.DoesNotContain("N2V2's", oldInfo.Provenance);
        Assert.Equal(2, Format(residual));

        // A single network (routing off) takes N2V2's U-Net only when asked: the default leaves it as it was.
        var (single, _) = WeightsFile.Load(Assert.Single(Pipeline.Train(Request("single.bin") with { Route = "off" })).WeightsPath);
        Assert.False(single.Config.PredictsSignal);
    }
}
