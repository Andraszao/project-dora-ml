using Doryn.Model;

namespace Doryn.Training;

/// <summary>One example decoded twice: with the JSON grammar mask, as shipped, and without it.</summary>
/// <param name="Masked">The masked decode, scored by §8.</param>
/// <param name="Unmasked">The unmasked decode, scored by §8: its schema validity is the model's own calibration.</param>
/// <param name="MaskedText">The masked decode's JSON text.</param>
/// <param name="UnmaskedText">The unmasked decode's text (the part after &lt;|plan|&gt;).</param>
/// <param name="MaskedTrace">The trace the masked decode wrote (A1), else empty.</param>
/// <param name="MaskedStop">Why the masked decode stopped.</param>
/// <param name="UnmaskedStop">Why the unmasked decode stopped.</param>
/// <param name="Tokens">Tokens the two decodes produced together, for throughput.</param>
public sealed record DecodedExample(ExampleScore Masked, ExampleScore Unmasked, string MaskedText, string UnmaskedText, string MaskedTrace,
                                    StopReason MaskedStop, StopReason UnmaskedStop, int Tokens);

/// <summary>
/// Scores a model the way PATHWAY.md §5 says every §8 score is measured: through <see cref="Generator"/>, greedy, on
/// the weights it is given (the exported Q8_0 file in T4 and T5). Each example is decoded twice: grammar-masked (the
/// shipped plan mode, whose §8 scores count) and unmasked (any token; the JSON ends at &lt;|eos|&gt;), so the model's
/// own schema validity can be told apart from the decoder's (§12, 2026-12-10). The mask enforces JSON syntax only, so
/// masked schema validity is measured too, not assumed to be 1.
/// </summary>
public static class PlanEvaluation
{
    /// <summary>The longest JSON a decode may write: the generator's own limit on outputs (§3.3).</summary>
    public const int MaxJsonTokens = DataGenerator.MaxOutputBytes;

    /// <summary>The request an arm decodes at a stage (§6): A0 and A2's last stage in plan mode, A1 and A2's other stages
    /// with a trace first. The thought runs the stage's iterations; A2's last stage runs the shipped loop (cap 6, min 1).</summary>
    public static GenerationRequest Request(Arm arm, int stage, Example example, bool masked)
    {
        bool trace = arm == Arm.A1 || (arm == Arm.A2 && stage < 3);
        int cap = arm == Arm.A2 ? (stage == 3 ? 6 : TrainingPlan.ThoughtSteps(stage)) : 1;
        return new GenerationRequest
        {
            Prompt = example.Request,
            Mode = trace ? GenerationMode.TracePlan : GenerationMode.Plan,
            MaskJson = masked,
            MaxNewTokens = MaxJsonTokens,
            MaxTraceBytes = DataGenerator.MaxTraceBytes,
            MaxThoughtSteps = cap,
            MinThoughtSteps = arm == Arm.A2 && stage == 3 ? 1 : cap,
            Temperature = 0,
        };
    }

    /// <summary>
    /// Decodes and scores every example. Decoding runs <paramref name="threads"/> requests at once (each request is
    /// stateless and greedy, so the order changes nothing); scoring then runs in example order.
    /// </summary>
    public static IReadOnlyList<DecodedExample> Run(RecurrentModel model, Arm arm, int stage, IReadOnlyList<Example> examples, PlanScorer scorer,
                                                    int threads, Action<int>? progress = null)
    {
        var generator = new Generator(model);
        var masked = new GenerationResult[examples.Count];
        var unmasked = new GenerationResult[examples.Count];
        int done = 0;
        Parallel.For(0, examples.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) }, i =>
        {
            masked[i] = generator.Generate(Request(arm, stage, examples[i], masked: true));
            unmasked[i] = generator.Generate(Request(arm, stage, examples[i], masked: false));
            int n = Interlocked.Increment(ref done);
            progress?.Invoke(n);
        });
        var results = new DecodedExample[examples.Count];
        for (int i = 0; i < examples.Count; i++)
        {
            var m = masked[i];
            var u = unmasked[i];
            results[i] = new DecodedExample(scorer.Score(examples[i], m.Text), scorer.Score(examples[i], u.Text), m.Text, u.Text,
                                            m.TraceText ?? "", m.Stop, u.Stop,
                                            m.OutputTokens.Count + u.OutputTokens.Count + (m.TraceTokens?.Count ?? 0) + (u.TraceTokens?.Count ?? 0));
        }
        return results;
    }
}
