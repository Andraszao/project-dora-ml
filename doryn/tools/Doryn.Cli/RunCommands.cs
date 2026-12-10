using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Json;
using Doryn.IO;
using Doryn.Model;
using Doryn.Tensors;
using Doryn.Training;
using Doryn.Weights;

namespace Doryn.Cli;

/// <summary>B-11's training and scoring commands (PATHWAY.md §5–§8): <c>train</c> and <c>eval</c>.</summary>
public static class RunCommands
{
    /// <summary>
    /// <c>train</c>: one arm and seed on the training split. Every <c>--eval-every</c> steps (and at the end) it
    /// writes a checkpoint and measures the F32 loss on a fixed sample of the validation split; <c>--minutes</c> stops
    /// it early (training time only). At the end it exports the raw and averaged weights as Q8_0 <c>.dwt</c> files and
    /// writes <c>summary.json</c>: the loss curve, the median step time t and the N = ⌊14400 / t⌋ it would give (§5).
    /// </summary>
    public static int Train(Args args, TextWriter o)
    {
        args.Expect(0, 0, "dir", "arm", "seed", "steps", "out", "config", "threads", "minutes", "eval-every", "eval-sample", "resume");
        string dir = args.Option("dir", "data");
        string outDir = args.Option("out") ?? throw new UsageException("train needs --out DIR");
        var arm = ParseArm(args.Option("arm") ?? throw new UsageException("train needs --arm A0|A1|A2"));
        int threads = args.Int("threads", Environment.ProcessorCount, 1, 256);
        int evalEvery = args.Int("eval-every", 0, 0, 1_000_000);
        int evalSample = args.Int("eval-sample", 256, 1, 100_000);
        double minutes = args.Float("minutes", 0, 0, 1e6f);
        var (_, data, manifest) = TrainingCommands.PinnedData(dir);
        Directory.CreateDirectory(outDir);
        string checkpointPath = Path.Combine(outDir, "checkpoint.bin");

        Trainer trainer;
        if (args.Option("resume") is { } resume)
        {
            trainer = TrainingCheckpoint.Read(resume, data.Train, threads);
            if (trainer.Options.Arm != arm) throw new UsageException($"the checkpoint is arm {trainer.Options.Arm}, not {arm}");
            if (trainer.Options.Manifest != DataManifest.ShortHash(manifest)) throw new UsageException("the checkpoint was trained on other data");
        }
        else
        {
            var config = ModelConfig.Preset(args.Option("config", "small")) with { WeightType = WeightDType.F32 };
            trainer = new Trainer(config, new TrainerOptions
            {
                Arm = arm,
                Seed = args.ULong("seed", 2026),
                Steps = args.Int("steps", 2000, 1, 10_000_000),
                Threads = threads,
                Manifest = DataManifest.ShortHash(manifest),
            }, data.Train);
        }

        var sample = ValidationSample(data.Validation, evalSample);
        var curve = new JsonArray();
        var steps = new JsonArray();
        var times = new List<double>();
        double trained = 0;
        long tokens = 0;
        void Checkpoint()
        {
            int stage = TrainingPlan.Stage(arm, Math.Max(0, trainer.Step - 1), trainer.Options.Steps);
            var batch = new GradientBatch(trainer.Model, threads, trainer.Options.HaltLambda);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var loss = batch.Evaluate([.. sample.Select(e => TrainingPlan.Sequence(arm, stage, e))]);
            var point = new JsonObject
            {
                ["step"] = trainer.Step,
                ["train_seconds"] = Round(trained),
                ["validation_token_loss"] = Round(loss.TokenLoss, 5),
                ["validation_halt_loss"] = Round(loss.HaltLoss, 5),
                ["validation_token_accuracy"] = Round((double)loss.CorrectTokens / Math.Max(1, loss.ScoredTokens), 5),
                ["eval_seconds"] = Round(clock.Elapsed.TotalSeconds),
            };
            curve.Add(point);
            TrainingCheckpoint.Write(trainer, checkpointPath);
            WriteJson(Path.Combine(outDir, "steps.json"), steps);
            o.WriteLine($"step {trainer.Step}: validation loss {loss.TokenLoss:F4}, token accuracy {point["validation_token_accuracy"]}, {trained:F0} s trained");
        }

        if (trainer.Step == 0) Checkpoint();
        while (!trainer.Finished && (minutes == 0 || trained < minutes * 60))
        {
            var r = trainer.TrainStep();
            trained += r.Seconds;
            tokens += r.Tokens;
            times.Add(r.Seconds);
            steps.Add(new JsonObject
            {
                ["step"] = r.Step, ["stage"] = r.Stage, ["lr"] = r.LearningRate, ["token_loss"] = Round(r.Loss.TokenLoss, 5),
                ["halt_loss"] = Round(r.Loss.HaltLoss, 5), ["halt_positives"] = r.Loss.HaltPositives, ["halt_targets"] = r.Loss.HaltTargets,
                ["grad_norm"] = Round(r.GradientNorm, 4), ["seconds"] = Round(r.Seconds, 3), ["tokens"] = r.Tokens,
            });
            if (evalEvery > 0 && trainer.Step % evalEvery == 0) Checkpoint();
        }
        if (evalEvery == 0 || trainer.Step % evalEvery != 0) Checkpoint();

        foreach (bool averaged in new[] { false, true })
        {
            var model = averaged ? trainer.AveragedModel() : trainer.Model;
            var weights = model.ToWeights(WeightDType.Q8_0, trainer.Provenance(averaged), trained: true);
            WeightFileWriter.Write(weights, Path.Combine(outDir, averaged ? "avg.dwt" : "raw.dwt"));
        }
        double median = Median(times);
        var summary = new JsonObject
        {
            ["arm"] = arm.ToString(),
            ["seed"] = trainer.Options.Seed,
            ["planned_steps"] = trainer.Options.Steps,
            ["steps_taken"] = trainer.Step,
            ["threads"] = threads,
            ["batch"] = trainer.Options.BatchSize,
            ["data_manifest"] = trainer.Options.Manifest,
            ["parameters"] = trainer.Model.Layout.Count,
            ["weights_sha256"] = Trainer.Hash(trainer.Model.Parameters),
            ["train_seconds"] = Round(trained),
            ["median_step_seconds"] = Round(median, 3),
            ["tokens_per_second"] = Round(tokens / Math.Max(trained, 1e-9), 1),
            ["n_for_4_hours"] = median > 0 ? (long)Math.Floor(14400 / median) : null,
            ["validation_sample"] = sample.Count,
            ["curve"] = curve,
        };
        WriteJson(Path.Combine(outDir, "summary.json"), summary);
        Cli.WriteJson(o, summary);
        return 0;
    }

    /// <summary>
    /// <c>eval</c>: decodes a split (never test) with a <c>.dwt</c> through <see cref="Generator"/>, masked and unmasked
    /// (<see cref="PlanEvaluation"/>), and scores both by §8's rules.
    /// </summary>
    public static int Eval(Args args, TextWriter o)
    {
        args.Expect(0, 0, "dir", "weights", "arm", "stage", "split", "limit", "threads", "out");
        string dir = args.Option("dir", "data");
        string path = args.Option("weights") ?? throw new UsageException("eval needs --weights FILE.dwt");
        var arm = ParseArm(args.Option("arm") ?? throw new UsageException("eval needs --arm A0|A1|A2"));
        int stage = args.Int("stage", arm == Arm.A2 ? 3 : 0, 0, 3);
        if (arm != Arm.A2 && stage != 0) throw new UsageException("--stage is A2's");
        var split = TrainingCommands.HeldSplit(args);
        int threads = args.Int("threads", Environment.ProcessorCount, 1, 256);
        var (sources, data, manifest) = TrainingCommands.PinnedData(dir);
        var examples = data.Of(split);
        if (args.Has("limit")) examples = ValidationSample(examples, args.Int("limit", examples.Count, 1, examples.Count));
        using var file = WeightFile.OpenMapped(path);
        var model = new RecurrentModel(file.Weights);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var decoded = PlanEvaluation.Run(model, arm, stage, examples, new PlanScorer(sources), threads);
        double seconds = clock.Elapsed.TotalSeconds;
        int produced = decoded.Sum(d => d.Tokens);
        var report = new JsonObject
        {
            ["arm"] = arm.ToString(),
            ["stage"] = stage,
            ["split"] = SplitNames.Of(split),
            ["weights"] = Path.GetFileName(path),
            ["provenance"] = file.Weights.Provenance,
            ["data_manifest"] = DataManifest.ShortHash(manifest),
            ["examples"] = decoded.Count,
            ["threads"] = threads,
            ["seconds"] = Round(seconds),
            ["generated_tokens_per_second"] = Round(produced / Math.Max(seconds, 1e-9), 1),
            ["masked"] = Side(decoded.Select(d => d.Masked).ToList(), decoded.Select(d => d.MaskedStop), decoded.Select(d => d.MaskedText)),
            ["unmasked"] = Side(decoded.Select(d => d.Unmasked).ToList(), decoded.Select(d => d.UnmaskedStop), decoded.Select(d => d.UnmaskedText)),
            ["samples"] = new JsonArray([.. decoded.Take(8).Select(d => (JsonNode)new JsonObject
            {
                ["id"] = d.Masked.Id, ["trace"] = d.MaskedTrace, ["masked"] = d.MaskedText, ["unmasked"] = d.UnmaskedText,
            })]),
        };
        if (args.Option("out") is { } outPath) WriteJson(outPath, report);
        Cli.WriteJson(o, report);
        return 0;

        // JSON validity: the text parses as JSON at all (any value), before the schema is asked (PATHWAY §12).
        static JsonObject Side(IReadOnlyList<ExampleScore> scores, IEnumerable<StopReason> stops, IEnumerable<string> texts)
        {
            var side = PlanScorer.Report(scores);
            var parses = texts.Select(ParsesAsJson).ToList();
            side["json_validity"] = new Share(parses.Count(x => x), parses.Count).ToJson();
            side["stops"] = new JsonObject([.. stops.GroupBy(s => s).OrderBy(g => g.Key)
                .Select(g => KeyValuePair.Create(g.Key.ToString(), (JsonNode?)g.Count()))]);
            return side;
        }
    }

    private static bool ParsesAsJson(string text)
    {
        try { return JsonValues.Parse(text) is not null || text.Trim() == "null"; }
        catch (System.Text.Json.JsonException) { return false; }
    }

    private static Arm ParseArm(string name) => name switch
    {
        "A0" => Arm.A0,
        "A1" => Arm.A1,
        "A2" => Arm.A2,
        _ => throw new UsageException($"--arm takes A0, A1 or A2, not '{name}' (B0 is 'doryn baseline')"),
    };

    /// <summary>A fixed sample of a split: the first <paramref name="count"/> of a Fisher–Yates shuffle seeded 2026, in split order.</summary>
    public static IReadOnlyList<Example> ValidationSample(IReadOnlyList<Example> examples, int count)
    {
        if (count >= examples.Count) return examples;
        var order = Enumerable.Range(0, examples.Count).ToArray();
        var rng = new SplitMix64(2026);
        for (int i = order.Length - 1; i > 0; i--)
        {
            int j = rng.NextInt(i + 1);
            (order[i], order[j]) = (order[j], order[i]);
        }
        return [.. order.Take(count).Order().Select(i => examples[i])];
    }

    private static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.Order().ToList();
        int n = sorted.Count;
        return n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2;
    }

    private static double Round(double value, int digits = 2) => Math.Round(value, digits, MidpointRounding.AwayFromZero);

    private static void WriteJson(string path, JsonNode node) => AtomicFile.Write(path, Encoding.UTF8.GetBytes(JsonValues.ToIndented(node) + "\n"));
}
