using Doryn.Model;

namespace Doryn.Training;

/// <summary>
/// D-schema (PATHWAY.md §12, the entries of 2026-12-12 and 2026-12-15): before the exam, every chosen model is decoded
/// on the fresh validation split under the JSON mask and under B-16's schema mask, request by request on one thread,
/// and the schema mask becomes the exam's decode only if every chosen model that may ship meets three bars. A2-1 (which
/// never ships) is measured the same way and never decides (S7 struck). This class holds the bars, the decision and the
/// paired decode; the CLI's <c>dschema</c> command reads the runs and writes the decision.
/// </summary>
public static class DSchema
{
    /// <summary>The decision's two decodes, as <c>decision.json</c> and the exam spell them.</summary>
    public const string Json = "json";
    public const string Schema = "schema";

    /// <summary>One model's first attempts under one mask: §8's counts over the whole split, and the median of §8's
    /// per-request plan throughput on one thread (<see cref="PlanEvaluation.Throughput"/>).</summary>
    public sealed record Measure(int Correct, int Valid, int Examples, double MedianThroughput);

    /// <summary>The three bars of one model (S4).</summary>
    public readonly record struct Bars(bool Accuracy, bool Validity, bool Throughput)
    {
        public bool All => Accuracy && Validity && Throughput;
    }

    /// <summary>
    /// S4, in exact integers so the boundaries are never a rounding question: accuracy holds when the schema mask's is no
    /// lower than the JSON mask's by more than 0.5 point (200 × correct(schema) ≥ 200 × correct(json) − n), schema
    /// validity when it is at least 0.99 (100 × valid ≥ 99 × n), and throughput when the schema mask's median is at least
    /// the JSON mask's, unrounded.
    /// </summary>
    public static Bars Check(Measure json, Measure schema)
    {
        if (json.Examples != schema.Examples || json.Examples <= 0)
            throw new ArgumentException("both masks are measured on the same split, which isn't empty");
        long n = schema.Examples;
        bool accuracy = 200L * schema.Correct >= 200L * json.Correct - n;
        bool validity = 100L * schema.Valid >= 99L * n;
        bool throughput = schema.MedianThroughput >= json.MedianThroughput;
        return new Bars(accuracy, validity, throughput);
    }

    /// <summary>
    /// The decode the exam uses: the schema mask when every model that may ship (<see cref="TrainingPlan.Ships"/>) meets
    /// all three bars, the JSON mask otherwise. Models that never ship (A2-1) are measured and reported, and never decide.
    /// </summary>
    public static string Decide(IReadOnlyList<(Arm Arm, Bars Bars)> models)
    {
        var shipping = models.Where(m => TrainingPlan.Ships(m.Arm)).ToList();
        if (shipping.Count == 0) throw new ArgumentException("D-schema decides over the models that may ship, and there are none");
        return shipping.All(m => m.Bars.All) ? Schema : Json;
    }

    /// <summary>Which mask decodes a request first in the paired decode: the JSON mask on even indices (S3).</summary>
    public static bool JsonFirst(int index) => index % 2 == 0;

    /// <summary>
    /// S3: every request decoded under both masks back to back on this thread, the JSON mask first on even indices and
    /// the schema mask first on odd ones, so drift between two passes can't favour either. The schema mask feeds its
    /// forced runs in one pass (B-16's default). <c>JsonFirst</c> records the order each request ran in.
    /// </summary>
    public static (GenerationResult[] Json, GenerationResult[] Schema, bool[] JsonFirst) PairedDecode(
        RecurrentModel model, Arm arm, int stage, IReadOnlyList<Example> examples, PlanSchema schema)
    {
        var generator = new Generator(model);
        var json = new GenerationResult[examples.Count];
        var masked = new GenerationResult[examples.Count];
        var order = new bool[examples.Count];
        for (int i = 0; i < examples.Count; i++)
        {
            var jsonRequest = PlanEvaluation.Request(arm, stage, examples[i], masked: true);
            var schemaRequest = PlanEvaluation.Request(arm, stage, examples[i], masked: true, schema, batchedPrefill: true);
            order[i] = JsonFirst(i);
            if (order[i])
            {
                json[i] = generator.Generate(jsonRequest);
                masked[i] = generator.Generate(schemaRequest);
            }
            else
            {
                masked[i] = generator.Generate(schemaRequest);
                json[i] = generator.Generate(jsonRequest);
            }
        }
        return (json, masked, order);
    }
}
