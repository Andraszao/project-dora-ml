using Doryn.Automation.Actions;
using Doryn.Model;
using Doryn.Training;
using Doryn.Weights;
using Xunit;
using static Doryn.PostHorizon.W2A_Route1.RouteShared;

namespace Doryn.PostHorizon.W2A_Route1;

/// <summary>
/// The wiring: pilot A0's decoder asks the generator exactly what Tier 4's evaluation asked it (arm A0, stage 0, plan
/// mode, one thought iteration, greedy, the schema mask with batched prefill; the retry under the JSON mask). With the
/// weights (<see cref="RouteShared.WeightsVariable"/>) and their readings (<see cref="RouteShared.ReadingsVariable"/>),
/// the first attempts reproduce the readings byte for byte; unset, that part passes without asserting.
/// </summary>
[Trait("Brick", "W2A_Route1")]
public class WiringTests
{
    [Fact]
    public void TheFirstAttemptAndTheRetryAskWhatTheEvaluationAsks()
    {
        var schema = PlanSchema.AdHoc(ActionRegistry.Default());
        var turn = new RetryTurn([1, 2, 3], "refused: the text isn't one complete JSON object");
        foreach (var e in new[] { Replace, Scale, PlainU, O, K })
        {
            Assert.Equal(PlanEvaluation.Request(Arm.A0, 0, e, masked: true, schema), A0Decoder.FirstRequest(e.Request, schema));
            Assert.Equal(PlanEvaluation.Request(Arm.A0, 0, e, masked: true) with { Retry = turn }, A0Decoder.RetryRequest(e.Request, turn));
        }
        var first = A0Decoder.FirstRequest(Replace.Request, schema);
        Assert.Equal((GenerationMode.Plan, 1, 1, 0f), (first.Mode, first.MinThoughtSteps, first.MaxThoughtSteps, first.Temperature));
        Assert.True(first.MaskJson && first.BatchedPrefill);
        Assert.Same(schema, first.Schema);
        Assert.Null(A0Decoder.RetryRequest(Replace.Request, turn).Schema);
    }

    [Fact]
    public void WithTheWeightsTheFirstAttemptsReproduceTheReadingsByteForByte()
    {
        string? path = Environment.GetEnvironmentVariable(WeightsVariable);
        if (string.IsNullOrEmpty(path)) return;
        string sha = Route1Measurement.Sha256Of(path);
        Assert.Equal(A0Sha256, sha);
        string readingsPath = Environment.GetEnvironmentVariable(ReadingsVariable) ?? throw new InvalidOperationException($"{ReadingsVariable} is needed with the weights");
        var readings = Route1Measurement.ReadReadings(readingsPath, sha);
        Assert.Equal(2_200, readings.Count);
        using var file = WeightFile.OpenMapped(path);
        var model = new RecurrentModel(file.Weights);
        Assert.Equal(1, model.Config.RequestView);
        var schema = PlanSchema.AdHoc(ActionRegistry.Default());
        Assert.Throws<ArgumentException>(() => new A0Decoder(model, sha.ToUpperInvariant(), schema));
        var decoder = new A0Decoder(model, sha, schema);
        foreach (var e in Data.Validation.GroupBy(e => e.Category).SelectMany(g => g.Take(3)))
            Assert.Equal(readings[e.Id], decoder.First(e.Request).Text);
        var once = decoder.First(Replace.Request);
        var retry = decoder.Retry(Replace.Request, once, "refused: step 1's action isn't one the request asks for");
        Assert.NotNull(retry);
        Assert.Equal(Replace.Request, retry!.View.Request);
    }
}
