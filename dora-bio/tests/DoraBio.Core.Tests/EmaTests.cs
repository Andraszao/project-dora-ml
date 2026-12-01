using DoraBio.Core.Data;
using DoraBio.Core.IO;
using DoraBio.Core.Nn;
using DoraBio.Core.Training;
using Xunit;

namespace DoraBio.Core.Tests;

/// <summary>
/// Brick 48: the bias-corrected weight average (pre-registered in PATHWAY.md). ŵ_t = ema_t / (1 − d^t) from ema_0 = 0:
/// constant weights average to themselves, d = 0 is the last step exactly, and the formula holds step by step. In
/// training, d = 0 is training without the average bit for bit (so the plumbing that swaps the averaged weights in for
/// each epoch's evaluation changes nothing by itself); with an average, the weights kept and saved are the ones each
/// epoch was judged on; one seed gives one result; and the option reaches both routed networks without turning routing off.
/// </summary>
[Trait(Bricks.Trait, Bricks.Ema)]
public class EmaTests
{
    [Fact]
    public void ConstantWeightsAverageToThemselves()
    {
        var w = TestUtil.RandomPlane(257, 3, -2f, 2f);
        foreach (float d in new[] { 0.9f, 0.99f, 0.995f })
        {
            var average = new WeightAverage(w.Length, d);
            var into = new float[w.Length];
            for (int t = 1; t <= 1500; t++)
            {
                average.Update(w);
                if (t is 1 or 7 or 50 or 1500)
                {
                    average.Average(into);
                    for (int i = 0; i < w.Length; i++)
                        Assert.True(MathF.Abs(into[i] - w[i]) <= 2e-5f * MathF.Max(1f, MathF.Abs(w[i])), $"d {d}, t {t}, i {i}: {into[i]} vs {w[i]}");
                }
            }
            Assert.Equal(1500, average.Steps);
        }
    }

    [Fact]
    public void DecayZeroIsTheLastStepExactly()
    {
        var average = new WeightAverage(64, 0f);
        var into = new float[64];
        for (int t = 1; t <= 5; t++)
        {
            var w = TestUtil.RandomPlane(64, t, -1f, 1f);
            average.Update(w);
            average.Average(into);
            Assert.Equal(w, into);
        }
    }

    [Fact]
    public void TheAverageFollowsItsFormula()
    {
        // ŵ_t = Σ_k (1 − d) d^{t−k} w_k / (1 − d^t), computed here in double from the sequence itself.
        const int n = 16, steps = 40;
        const float d = 0.9f;
        var sequence = Enumerable.Range(1, steps).Select(t => TestUtil.RandomPlane(n, 100 + t, -1f, 1f)).ToList();
        var average = new WeightAverage(n, d);
        var into = new float[n];
        for (int t = 1; t <= steps; t++)
        {
            average.Update(sequence[t - 1]);
            average.Average(into);
            for (int i = 0; i < n; i++)
            {
                double sum = 0;
                for (int k = 1; k <= t; k++) sum += (1 - (double)d) * Math.Pow(d, t - k) * sequence[k - 1][i];
                double expected = sum / (1 - Math.Pow(d, t));
                Assert.True(Math.Abs(into[i] - expected) <= 1e-5, $"t {t}, i {i}: {into[i]} vs {expected}");
            }
        }
    }

    [Fact]
    public void BadSettingsAreRefused()
    {
        foreach (float d in new[] { -0.1f, 1f, 1.5f, float.NaN })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new WeightAverage(4, d));
            Assert.Throws<ArgumentOutOfRangeException>(() => new TrainerConfig { EmaDecay = d }.Validate());
        }
        Assert.Throws<InvalidOperationException>(() => new WeightAverage(4, 0.9f).Average(new float[4]));
        Assert.Throws<ArgumentException>(() => new WeightAverage(4, 0.9f).Update(new float[5]));
    }

    private static List<ImagePair> Dataset() => SyntheticFluorescence.GenerateDataset(6, 64, 4).Select(p => p.Normalize().Pair).ToList();

    private static TrainerConfig Config(bool keepLast, float? ema) => new()
    {
        MaxEpochs = 4, StepsPerEpoch = 3, BatchSize = 2, PatchSize = 32, ValidationPatches = 4, Seed = 7,
        PlateauPatience = 1, KeepLastEpoch = keepLast, EmaDecay = ema,
    };

    private static (DenoisingNet Net, TrainingResult Result) Train(NetConfig arch, TrainerConfig config)
    {
        var net = DenoisingNet.Create(arch, 5);
        var result = new Trainer(net, config).Train(Dataset());
        return (net, result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DecayZeroTrainsExactlyAsWithoutTheAverage(bool keepLast)
    {
        foreach (var arch in new[] { NetConfig.Default, NetConfig.UNet(8, 2) })
        {
            var (plain, plainResult) = Train(arch, Config(keepLast, null));
            var (zero, zeroResult) = Train(arch, Config(keepLast, 0f));
            Assert.Equal(plain.Parameters, zero.Parameters);
            Assert.Equal(plainResult.LastParameters, zeroResult.LastParameters);
            Assert.Equal(plainResult.History.Select(h => (h.TrainLoss, h.ValLoss, h.LearningRate, h.IsBest)),
                         zeroResult.History.Select(h => (h.TrainLoss, h.ValLoss, h.LearningRate, h.IsBest)));
            Assert.Equal(plainResult.BestEpoch, zeroResult.BestEpoch);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheKeptWeightsAreTheOnesEachEpochWasJudgedOn(bool keepLast)
    {
        var config = Config(keepLast, 0.9f);
        var (net, result) = Train(NetConfig.Default, config);
        // Score the kept network on the same validation patches the trainer built (the same split and seed).
        var (_, valImages) = DatasetSplit.Split(Dataset(), config.ValidationFraction, config.Seed);
        var kept = new ValidationSet(valImages, config).Evaluate(net);
        Assert.Equal(keepLast ? result.Last!.ValLoss : result.Best!.ValLoss, kept.Loss);
        // The last parameters reported are the last epoch's averaged weights, and they score as the last epoch did.
        var last = DenoisingNet.FromParameters(net.Config, result.LastParameters!);
        Assert.Equal(result.Last!.ValLoss, new ValidationSet(valImages, config).Evaluate(last).Loss);
        // And averaging changes the result (with d = 0.9 over 12 steps it isn't the last step's weights).
        var (plain, _) = Train(NetConfig.Default, Config(keepLast, null));
        Assert.NotEqual(plain.Parameters, net.Parameters);
    }

    [Fact]
    public void TheOptimizerGoesOnFromTheLastStepsWeights()
    {
        // With no plateau decay and no early stop, the average can't change the schedule, so the steps themselves (their
        // training loss, on the live weights) must be exactly those of training without it: the average only watches.
        var steady = Config(true, null) with { PlateauPatience = 100, EarlyStopPatience = 100, EnableProgressiveTargets = false };
        var (plain, plainResult) = Train(NetConfig.UNet(8, 2), steady);
        var (averaged, averagedResult) = Train(NetConfig.UNet(8, 2), steady with { EmaDecay = 0.9f });
        Assert.Equal(plainResult.History.Select(h => h.TrainLoss), averagedResult.History.Select(h => h.TrainLoss));
        Assert.NotEqual(plain.Parameters, averaged.Parameters);
    }

    [Fact]
    public void OneSeedGivesOneResult()
    {
        var (a, ra) = Train(NetConfig.UNet(8, 2), Config(true, 0.99f));
        var (b, rb) = Train(NetConfig.UNet(8, 2), Config(true, 0.99f));
        Assert.Equal(a.Parameters, b.Parameters);
        Assert.Equal(ra.History.Select(h => h.ValLoss), rb.History.Select(h => h.ValLoss));
    }

    [Fact]
    public void TheOptionReachesBothRoutedNetworksAndLeavesRoutingOn()
    {
        var baseConfig = new TrainerConfig { EmaDecay = 0.99f, Seed = 2026 };
        Assert.Equal(0.99f, RoutedNoise2Void.Independent(baseConfig).Trainer.EmaDecay);
        Assert.Equal(0.99f, RoutedNoise2Void.Correlated(baseConfig).Trainer.EmaDecay);
        Assert.Null(RoutedNoise2Void.Independent(new TrainerConfig()).Trainer.EmaDecay);
        Assert.False(new TrainRequest { Out = "w.bin", Ema = 0.99 }.ChoosesRecipe);
        Assert.DoesNotContain("ema", Recipes.RecipeOptions);
        Assert.Null(Recipes.DefaultEma);
        Assert.Equal("ema=off", Recipes.DescribeN2vPieces().Split(' ')[2]);   // the third field; brick 49 added a fourth

        var images = SyntheticFluorescence.GenerateDataset(5, 64, 4).Select(p => new ImagePair(p.Normalize().Pair.Noisy, null, p.GroupId, p.Name)).ToList();
        string dir = TestUtil.TempDirectory();
        TrainRequest Request(string name) => new()
        {
            Dataset = images, DatasetName = "synthetic", Out = Path.Combine(dir, name), Epochs = 1, Steps = 2, Batch = 2, Patch = 32, Seed = 3,
        };
        var routed = Pipeline.Train(Request("ema.bin") with { Ema = 0.99 });
        var (_, info) = WeightsFile.Load(Assert.Single(routed).WeightsPath);
        Assert.Contains("routed (Q20)", info.Provenance);
        Assert.Contains("weight average (EMA) decay 0.99, bias-corrected", info.Provenance);
        var (_, plainInfo) = WeightsFile.Load(Assert.Single(Pipeline.Train(Request("plain.bin"))).WeightsPath);
        Assert.DoesNotContain("EMA", plainInfo.Provenance);
        foreach (double bad in new[] { -0.5, 1.0, 2.0 })
            Assert.Throws<ArgumentException>(() => Pipeline.Train(Request("x.bin") with { Ema = bad }));
    }
}
