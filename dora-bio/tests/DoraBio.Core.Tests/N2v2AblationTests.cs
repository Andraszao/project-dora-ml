using DoraBio.Core.Nn;
using DoraBio.Core.Training;
using Xunit;

namespace DoraBio.Core.Tests;

/// <summary>
/// Brick 47: N2V2's ablation (pre-registered in PATHWAY.md, 5f18f10). Its selection and verdict are recomputed from
/// docs/RESULTS.md by gate 47; the code it adds is the untrained readout's network, which must be exactly the network
/// routed training starts from.
/// </summary>
[Trait(Bricks.Trait, Bricks.N2v2Ablation)]
public class N2v2AblationTests
{
    [Fact]
    public void TheUntrainedNetworkIsWhereRoutedTrainingStarts()
    {
        foreach (bool n2v2 in new[] { false, true })
        {
            var untrained = RoutedNoise2Void.Untrained(2026, n2v2);
            var recipe = RoutedNoise2Void.Independent(new TrainerConfig { Seed = 2026 }, n2v2UNet: n2v2);
            Assert.Equal(recipe.Network, untrained.Config);
            Assert.Equal(n2v2 ? NetConfig.N2v2(NetConfig.UNet(16, 2)) : NetConfig.UNet(16, 2), untrained.Config);
            Assert.Equal(DenoisingNet.Create(recipe.Network, 2026).Parameters, untrained.Parameters);
            Assert.NotEqual(untrained.Parameters, RoutedNoise2Void.Untrained(2027, n2v2).Parameters);
        }
    }

    [Fact]
    public void UntrainedTheResidualNetworkStaysNearItsInputAndTheOtherNearZero()
    {
        const int size = 32;
        var input = TestUtil.RandomPlane(size * size, 5);
        float MeanDistanceToInput(DenoisingNet net)
        {
            var output = new float[size * size];
            net.Predict(input, size, size, output, net.CreateWorkspace());
            return output.Select((v, i) => MathF.Abs(v - input[i])).Average();
        }
        float residual = MeanDistanceToInput(RoutedNoise2Void.Untrained(2026));
        float direct = MeanDistanceToInput(RoutedNoise2Void.Untrained(2026, n2v2UNet: true));
        Assert.True(residual < 0.5f * direct, $"untrained: residual network {residual:G3} from its input, N2V2's {direct:G3}");
    }
}
