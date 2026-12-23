using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.IO;
using Doryn.Model;
using Doryn.Tensors;
using Doryn.Training;
using Doryn.Weights;

namespace Doryn.Cli;

/// <summary>B-11's training and scoring commands (PATHWAY.md §5–§8): <c>train</c> and <c>eval</c>; T2b's <c>select</c> and <c>exam</c> are in <see cref="MatrixCommands"/>.</summary>
public static class RunCommands
{
    /// <summary>
    /// <c>train</c>: one arm and seed on the training split, in <c>--out DIR</c> (<see cref="TrainingRun"/>). When the
    /// directory holds a checkpoint the run resumes from it, so a run stopped by a restart is continued by running the
    /// same command again; a checkpoint of other settings is refused. The raw and averaged weights are exported as Q8_0
    /// <c>.dwt</c> files every N/10 steps, where the F32 validation loss is measured on a fixed sample; the state is saved
    /// every <c>--save-every</c> steps. <c>--minutes</c> and <c>--for</c> stop this invocation early (training time, steps).
    /// <c>--relative-convergence TAU</c> gives the model format 1.1's τ_r in place of τ_δ (which becomes 0): its thought
    /// stops at r_t ≤ TAU, and the halting head trains toward the same rule (PATHWAY §12's entry of 2026-12-12: 0.02).
    /// It is part of the model's config, so a run directory resumes only with the same value. <c>--request-view 1</c>
    /// gives the model format 1.1's request view 1, the argument registers (PATHWAY_NEXT §2.6): it trains on each request
    /// as that view reads it, with P's gold in register form (PATHWAY §12, 2026-12-12), and decodes the same way.
    /// <c>--request-view 2</c> is view 2 (PATHWAY §12, 2026-12-21): view 1's registers with a prose list, an arithmetic
    /// run and a separator name each one register, P's gold read through them.
    /// <c>--schedule horizon</c> is Tier 4's schedule (PATHWAY §12, 2026-12-21, <see cref="Horizon"/>): N is 3,900, so
    /// <c>--steps</c> may only repeat it, and it exports every 260 steps, so <c>--exports</c> is refused.
    /// </summary>
    public static int Train(Args args, TextWriter o)
    {
        args.Expect(0, 0, "dir", "arm", "seed", "steps", "out", "config", "threads", "minutes", "eval-every", "eval-sample", "exports",
                    "save-every", "for", "relative-convergence", "request-view", "pass", "schedule");
        string dir = args.Option("dir", "data");
        string outDir = args.Option("out") ?? throw new UsageException("train needs --out DIR");
        var arm = ParseArm(args.Option("arm") ?? throw new UsageException("train needs --arm A0|A1|A2|A2-O|A2-1"));
        var schedule = ParseSchedule(args.Option("schedule", TrainingPlan.Name(TrainingSchedule.Fractional)));
        if (schedule == TrainingSchedule.Horizon)
        {
            if (args.Has("steps") && args.Int("steps", 0, 1, 10_000_000) != Horizon.Steps)
                throw new UsageException($"--schedule horizon has {Horizon.Steps} steps; drop --steps or give {Horizon.Steps}");
            if (args.Has("exports")) throw new UsageException($"--schedule horizon exports every {Horizon.ExportEvery} steps; drop --exports");
        }
        else if (!args.Has("steps")) throw new UsageException("train needs --steps N (PATHWAY.md section 12 records N)");
        int threads = args.Int("threads", Environment.ProcessorCount, 1, 256);
        float? tau = null;
        if (args.Has("relative-convergence"))
        {
            tau = args.Float("relative-convergence", 0f, 0f, 1f);
            if (!(tau > 0f && tau < 1f)) throw new UsageException("--relative-convergence must be above 0 and below 1");
        }
        int view = args.Int("request-view", RequestView.Raw, RequestView.Raw, RequestView.Latest);
        var (sources, data, manifest) = TrainingCommands.PinnedData(dir, TrainingCommands.Pass(args));
        var generator = new DataGenerator(sources);
        var options = new TrainerOptions
        {
            Arm = arm,
            Seed = args.ULong("seed", 2026),
            Steps = schedule == TrainingSchedule.Horizon ? Horizon.Steps : args.Int("steps", 0, 1, 10_000_000),
            Schedule = schedule,
            Threads = threads,
            Manifest = DataManifest.ShortHash(manifest),
        };
        var config = ModelConfig.Preset(args.Option("config", "small"));
        if (tau is { } r) config = config with { ConvergenceEpsilon = 0f, RelativeConvergence = r };
        config = config with { RequestView = view };
        var train = view == RequestView.Raw ? data.Train : [.. data.Train.Select(e => generator.InView(e, view))];
        TrainingRun run;
        try { run = TrainingRun.Open(outDir, config, options, train); }
        catch (InvalidDataException e) { throw new DataException(e.Message); }
        if (run.Trainer.Step > 0) o.WriteLine($"resuming {outDir} at step {run.Trainer.Step} of {options.Steps}");
        var sample = ValidationSample(data.Validation, args.Int("eval-sample", 256, 1, 100_000));
        if (view != RequestView.Raw) sample = [.. sample.Select(e => generator.InView(e, view))];
        run.Run(sample,
                exports: args.Int("exports", CheckpointSchedule.Exports, 1, 1000),
                saveEvery: args.Int("save-every", 10, 1, 1_000_000),
                evalEvery: args.Int("eval-every", 0, 0, 1_000_000),
                maxSteps: args.Int("for", int.MaxValue, 1, int.MaxValue),
                maxSeconds: args.Float("minutes", 0, 0, 1e6f) * 60.0,
                log: o);
        var summary = run.Summary(sample.Count);
        summary.Remove("curve");
        Cli.WriteJson(o, summary);
        return 0;
    }

    /// <summary>
    /// <c>eval</c>: decodes a split (never test) with a <c>.dwt</c> through <see cref="Generator"/> and scores it by §8's
    /// rules: masked (with §10's thought report), and with <c>--decode both</c> unmasked too. <c>--halting off</c>
    /// decodes the same file with the halting head disabled (<see cref="HaltingGuard"/>, §7). <c>--mask schema</c> decodes
    /// the masked side under B-16's schema mask instead of the JSON mask (opt-in, never §8's registered decode), with
    /// each forced run fed in one pass, or one byte at a time with <c>--prefill stepped</c>; the texts are the same and
    /// only the time differs. The report gives each request's plan throughput (§8's definition) over the masked side:
    /// with <c>--threads 1</c> that is how §8 times it. <c>--plans FILE</c> also writes every request's decoded texts, in
    /// the split's order (the report keeps 8), with the masked text's verdict (valid, correct, execution match), for
    /// analyses of validation's failures. <c>--retry on</c> adds D-retry's readout (Q-E, <see cref="PlanEvaluation.Retry"/>):
    /// each refused masked plan decoded once more after its hint; JSON mask only, and it changes no other number.
    /// <c>--reply-rule exact</c> scores plain U and O by the exact rule (PATHWAY §12, 2026-12-21); both rules are reported.
    /// Every side reports Tier 3's guard lines (<see cref="PlanGuards.Report"/>). <c>--guards on</c> adds Tier 3's route
    /// as a readout (<see cref="PlanEvaluation.GuardRouteReport"/>): each masked plan that validation or a guard refused
    /// decoded once more after its hint, then an ask; JSON mask only, and it changes no other number. With
    /// <c>--retry on</c> too, D-retry's readout reads the same retries of the plans validation refused.
    /// </summary>
    public static int Eval(Args args, TextWriter o)
    {
        args.Expect(0, 0, "dir", "weights", "arm", "stage", "split", "limit", "threads", "out", "decode", "halting", "mask", "prefill", "plans",
                    "reply-rule", "retry", "guards", "pass");
        var schema = args.Option("mask", "json") switch
        {
            "json" => null,
            "schema" => PlanSchema.AdHoc(ActionRegistry.Default()),
            var m => throw new UsageException($"--mask takes json or schema, not '{m}'"),
        };
        bool batched = args.Option("prefill", "batched") switch
        {
            "batched" => true,
            "stepped" => false,
            var p => throw new UsageException($"--prefill takes batched or stepped, not '{p}'"),
        };
        if (args.Has("prefill") && schema is null) throw new UsageException("--prefill needs --mask schema");
        bool retry = ParseRetry(args.Option("retry", "off"));
        bool route = ParseGuards(args.Option("guards", "off"));
        var rule = ParseReplyRule(args);
        if (retry && schema is not null) throw new UsageException("--retry on runs under the JSON mask; drop --mask schema");
        if (route && schema is not null) throw new UsageException("--guards on retries under the JSON mask; drop --mask schema");
        string dir = args.Option("dir", "data");
        string path = args.Option("weights") ?? throw new UsageException("eval needs --weights FILE.dwt");
        var arm = ParseArm(args.Option("arm") ?? throw new UsageException("eval needs --arm A0|A1|A2|A2-O|A2-1"));
        int stage = args.Int("stage", TrainingPlan.Curriculum(arm) ? 3 : 0, 0, 3);
        if (!TrainingPlan.Curriculum(arm) && stage != 0) throw new UsageException("--stage is A2's, A2-O's and A2-1's");
        bool both = args.Option("decode", "both") switch
        {
            "both" => true,
            "masked" => false,
            var d => throw new UsageException($"--decode takes masked or both, not '{d}'"),
        };
        bool haltingOff = ParseHalting(args.Option("halting", "on"));
        var split = TrainingCommands.HeldSplit(args);
        int threads = args.Int("threads", Environment.ProcessorCount, 1, 256);
        var (sources, data, manifest) = TrainingCommands.PinnedData(dir, TrainingCommands.Pass(args));
        var examples = data.Of(split);
        if (args.Has("limit")) examples = ValidationSample(examples, args.Int("limit", examples.Count, 1, examples.Count));
        using var file = WeightFile.OpenMapped(path);
        var weights = haltingOff ? HaltingGuard.Disable(file.Weights) : file.Weights;
        var model = new RecurrentModel(weights);
        var scorer = new PlanScorer(sources, rule);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var masked = PlanEvaluation.Decode(model, arm, stage, examples, masked: true, threads, traceLatent: true, schema, batched);
        double maskedSeconds = clock.Elapsed.TotalSeconds;
        var throughput = masked.Select(PlanEvaluation.Throughput).Order().ToList();
        var unmasked = both ? PlanEvaluation.Decode(model, arm, stage, examples, masked: false, threads) : null;
        double seconds = clock.Elapsed.TotalSeconds;
        var maskedScores = PlanEvaluation.Score(scorer, examples, masked);
        var maskedSide = Side(maskedScores, masked);
        maskedSide["thought"] = ThoughtStats.Report(masked, weights.Config);
        var retries = retry || route ? PlanEvaluation.Retry(model, arm, stage, examples, masked, maskedScores, scorer, threads, guards: route) : null;
        var report = new JsonObject
        {
            ["arm"] = TrainingPlan.Name(arm),
            ["stage"] = stage,
            ["split"] = SplitNames.Of(split),
            ["halting"] = haltingOff ? "off" : "on",
            ["mask"] = schema is null ? "json" : "schema",
            ["prefill"] = schema is null ? null : batched ? "batched" : "stepped",
            ["weights"] = Path.GetFileName(path),
            ["weights_sha256"] = Sha256(path),
            ["provenance"] = weights.Provenance,
            ["data_manifest"] = DataManifest.ShortHash(manifest),
            ["examples"] = examples.Count,
            ["threads"] = threads,
            ["seconds"] = Round(seconds),
            ["masked_seconds"] = Round(maskedSeconds),
            ["generated_tokens_per_second"] = Round(masked.Sum(PlanEvaluation.Tokens) / Math.Max(maskedSeconds, 1e-9), 1),
            ["throughput"] = new JsonObject
            {
                ["median"] = Round(Median(throughput), 1), ["p10"] = Round(MatrixCommands.Nearest(throughput, 0.1), 1),
                ["p90"] = Round(MatrixCommands.Nearest(throughput, 0.9), 1),
            },
            ["masked"] = maskedSide,
            ["unmasked"] = unmasked is null ? null : Side(PlanEvaluation.Score(scorer, examples, unmasked), unmasked),
            ["samples"] = new JsonArray([.. examples.Take(8).Select((e, i) => (JsonNode)new JsonObject
            {
                ["id"] = e.Id, ["trace"] = masked[i].TraceText ?? "", ["masked"] = masked[i].Text, ["unmasked"] = unmasked?[i].Text,
            })]),
        };
        if (retry) report["retry"] = RetryReadout(examples, maskedScores, masked, route ? [.. retries!.Where(r => !r.First.Valid)] : retries!);
        if (route) report["guard_route"] = PlanEvaluation.GuardRouteReport(maskedScores, retries!);
        if (args.Option("out") is { } outPath) WriteJson(outPath, report);
        if (args.Option("plans") is { } plansPath)
            WriteJson(plansPath, new JsonObject
            {
                ["split"] = SplitNames.Of(split),
                ["weights_sha256"] = report["weights_sha256"]!.DeepClone(),
                ["mask"] = report["mask"]!.DeepClone(),
                ["plans"] = new JsonArray([.. examples.Select((e, i) => (JsonNode)new JsonObject
                {
                    ["id"] = e.Id, ["trace"] = masked[i].TraceText ?? "", ["masked"] = masked[i].Text, ["unmasked"] = unmasked?[i].Text,
                    ["valid"] = maskedScores[i].Valid, ["correct"] = maskedScores[i].Correct,
                    ["execution_match"] = maskedScores[i].ExecutionMatch,
                })]),
            });
        Cli.WriteJson(o, report);
        return 0;
    }

    /// <summary>
    /// One decode's §8 report, plus JSON validity (the text parses by the engine's parser, any value, before the schema
    /// is asked: PATHWAY §12) and why each decode stopped.
    /// </summary>
    internal static JsonObject Side(IReadOnlyList<ExampleScore> scores, IReadOnlyList<GenerationResult> results)
    {
        var side = PlanScorer.Report(scores);
        var parses = results.Select(r => ParsesAsJson(r.Text)).ToList();
        side["json_validity"] = new Share(parses.Count(x => x), parses.Count).ToJson();
        side["stops"] = new JsonObject([.. results.GroupBy(r => r.Stop).OrderBy(g => g.Key)
            .Select(g => KeyValuePair.Create(g.Key.ToString(), (JsonNode?)g.Count()))]);
        return side;
    }

    /// <summary>Q-E's readout (<see cref="PlanEvaluation.RetryReport"/>) and, for validation's reports, the first 8 retries' hints and texts.</summary>
    internal static JsonObject RetryReadout(IReadOnlyList<Example> examples, IReadOnlyList<ExampleScore> scores, IReadOnlyList<GenerationResult> firsts,
                                            IReadOnlyList<RetryOutcome> retries, bool samples = true)
    {
        var readout = PlanEvaluation.RetryReport(scores, firsts, retries);
        if (samples)
            readout["samples"] = new JsonArray([.. retries.Take(8).Select(r => (JsonNode)new JsonObject
            {
                ["id"] = examples[r.Index].Id, ["category"] = r.Hint?.Category, ["hint"] = r.Hint?.Text, ["skipped"] = r.Skipped,
                ["first"] = firsts[r.Index].Text, ["retry"] = r.Result?.Text, ["valid"] = r.Score?.Valid, ["correct"] = r.Score?.Correct,
            })]);
        return readout;
    }

    /// <summary>
    /// <c>--reply-rule pass2|exact</c> (PATHWAY §12, 2026-12-21): the rule the report's accuracy follows for plain U and
    /// O. Pass 2's by default, which T2b's and Pass 2's records and drivers use; every report gives both rules either way.
    /// </summary>
    internal static ReplyRule ParseReplyRule(Args args)
    {
        string name = args.Option("reply-rule", ReplyRules.Name(ReplyRule.Pass2));
        try { return ReplyRules.Parse(name); }
        catch (ArgumentException) { throw new UsageException($"--reply-rule takes pass2 or exact, not '{name}'"); }
    }

    internal static bool ParseRetry(string value) => value switch
    {
        "on" => true,
        "off" => false,
        _ => throw new UsageException($"--retry takes on or off, not '{value}'"),
    };

    /// <summary><c>--guards on|off</c>: Tier 3's route readout (PATHWAY §12, 2026-12-21). Off by default.</summary>
    internal static bool ParseGuards(string value) => value switch
    {
        "on" => true,
        "off" => false,
        _ => throw new UsageException($"--guards takes on or off, not '{value}'"),
    };

    internal static bool ParseHalting(string value) => value switch
    {
        "on" => false,
        "off" => true,
        _ => throw new UsageException($"--halting takes on or off, not '{value}'"),
    };

    /// <summary>SHA-256 of a file's bytes, lower-case hex.</summary>
    internal static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static bool ParsesAsJson(string text)
    {
        try { return JsonValues.Parse(text) is not null || text.Trim() == "null"; }
        catch (System.Text.Json.JsonException) { return false; }
    }

    /// <summary>A schedule by its name: fractional (T2b's and Pass 2's) or horizon (Tier 4's).</summary>
    internal static TrainingSchedule ParseSchedule(string name) => name switch
    {
        "fractional" => TrainingSchedule.Fractional,
        "horizon" => TrainingSchedule.Horizon,
        _ => throw new UsageException($"--schedule takes fractional or horizon, not '{name}'"),
    };

    internal static Arm ParseArm(string name) => name switch
    {
        "A0" => Arm.A0,
        "A1" => Arm.A1,
        "A2" => Arm.A2,
        "A2-O" => Arm.A2O,
        "A2-1" => Arm.A2One,
        _ => throw new UsageException($"--arm takes A0, A1, A2, A2-O or A2-1, not '{name}' (B0 is 'doryn baseline')"),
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

    internal static double Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.Order().ToList();
        int n = sorted.Count;
        return n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2;
    }

    internal static double Round(double value, int digits = 2) => Math.Round(value, digits, MidpointRounding.AwayFromZero);

    internal static void WriteJson(string path, JsonNode node) => AtomicFile.Write(path, Encoding.UTF8.GetBytes(JsonValues.ToIndented(node) + "\n"));
}
