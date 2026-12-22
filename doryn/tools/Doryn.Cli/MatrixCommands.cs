using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Automation.Routing;
using Doryn.Model;
using Doryn.Training;
using Doryn.Weights;

namespace Doryn.Cli;

/// <summary>
/// A training matrix (PATHWAY.md §5–§10 and §12; <see cref="MatrixPlan"/>: T2b's, or Pass 2's with A2-1): <c>score</c>
/// decodes every export of a run on validation, <c>select</c> chooses one checkpoint per arm and seed on validation (§7)
/// and seals the choice, and <c>exam</c> reads the test split once for every chosen model and B0 (§9). Each is
/// idempotent until its last file is written: run it again after a restart and it continues. A run lives in
/// <c>RUNS/&lt;arm&gt;-s&lt;seed&gt;/</c>, the arm by its PATHWAY name (<c>A2-1-s2026</c>).
/// </summary>
public static class MatrixCommands
{
    public const string SelectionFile = "selection.json";
    public const string ExamDirectory = "exam";
    public const string ExamReport = "report.json";
    public const string SealFile = "seal.json";

    public static string RunName(Arm arm, ulong seed) => $"{TrainingPlan.Name(arm)}-s{seed}";

    internal static string EvalPath(string run, long step, bool averaged, bool haltingOff) =>
        Path.Combine(run, "eval", CheckpointSchedule.Name(step, averaged) + (haltingOff ? "-off" : "") + ".json");

    internal static string WeightsPath(string run, long step, bool averaged) => Path.Combine(run, CheckpointSchedule.Name(step, averaged) + ".dwt");

    internal static JsonObject ReadJson(string path) => JsonValues.Parse(File.ReadAllText(path, Encoding.UTF8))!.AsObject();

    /// <summary>The run's arm and N, from the summary <c>train</c> writes.</summary>
    internal static (Arm Arm, ulong Seed, long Steps, bool Finished) RunInfo(string run)
    {
        string path = Path.Combine(run, TrainingRun.SummaryFile);
        if (!File.Exists(path)) throw new DataException($"{run}: no {TrainingRun.SummaryFile}; train it first");
        var s = ReadJson(path);
        // Tier 4's horizon runs (PATHWAY §12, 2026-12-21) are read by eval and horizon-check, never scored or selected.
        if (s["schedule"] is { } schedule)
            throw new DataException($"{run}: trained on the {schedule.GetValue<string>()} schedule; score, select, the exam and probe-a2 read fractional runs only");
        return (RunCommands.ParseArm(s["arm"]!.GetValue<string>()), s["seed"]!.GetValue<ulong>(), s["planned_steps"]!.GetValue<long>(),
                s["finished"]!.GetValue<bool>());
    }

    /// <summary>
    /// The data a run trained on, pinned: T2b's when its summary records T2b's manifest, Pass 2's when it records Pass
    /// 2's (PATHWAY §12, 2026-12-14). A run trained on any other data isn't scored.
    /// </summary>
    internal static (DataSources Sources, DataSet Data, string ManifestText) RunData(string run, string dir)
    {
        string recorded = ReadJson(Path.Combine(run, TrainingRun.SummaryFile))["data_manifest"]!.GetValue<string>();
        foreach (int pass in new[] { 1, 2 })
        {
            if (pass == 2 && !File.Exists(Path.Combine(dir, Pass2Manifest.Directory, DataManifest.FileName))) break;
            var pinned = TrainingCommands.PinnedData(dir, pass);
            if (DataManifest.ShortHash(pinned.ManifestText) == recorded) return pinned;
        }
        throw new DataException($"{run}: trained on data manifest {recorded}, which neither T2b's nor Pass 2's data gives");
    }

    /// <summary>
    /// <c>score --run DIR</c>: every export of the run decoded masked on the whole validation split, at the stage of its
    /// last step; A2's last-stage exports also with the halting head off (§7's guard). Exports that already have a
    /// report are skipped. <c>--reply-rule</c> names the rule the reports' accuracy follows (Pass 2's by default), which
    /// <c>select</c> checks against its matrix's.
    /// </summary>
    public static int Score(Args args, TextWriter o)
    {
        args.Expect(0, 0, "run", "dir", "threads", "limit", "reply-rule");
        string run = args.Option("run") ?? throw new UsageException("score needs --run DIR");
        int threads = args.Int("threads", Environment.ProcessorCount, 1, 256);
        var rule = RunCommands.ParseReplyRule(args);
        var (arm, _, n, _) = RunInfo(run);
        var (sources, data, manifest) = RunData(run, args.Option("dir", "data"));
        var examples = Subset(args, data.Validation);
        var scorer = new PlanScorer(sources, rule);
        int scored = 0;
        foreach (long step in CheckpointSchedule.Steps(n))
            foreach (bool averaged in new[] { false, true })
            {
                string weights = WeightsPath(run, step, averaged);
                if (!File.Exists(weights)) continue;
                foreach (bool off in CheckpointSchedule.Guarded(arm, step, n) ? new[] { false, true } : [false])
                {
                    string report = EvalPath(run, step, averaged, off);
                    if (File.Exists(report)) continue;
                    var r = Evaluate(scorer, examples, Split.Validation, manifest, weights, arm, CheckpointSchedule.Stage(arm, step, n),
                                     off, unmasked: false, threads);
                    Directory.CreateDirectory(Path.GetDirectoryName(report)!);
                    RunCommands.WriteJson(report, r);
                    scored++;
                    o.WriteLine($"{report}: {r["masked_seconds"]} s");
                }
            }
        o.WriteLine($"scored {scored} exports");
        return 0;
    }

    /// <summary>
    /// The validation examples a command scores: all of them, or with <c>--limit n</c> a fixed sample (a smoke test of
    /// the tooling; the exam refuses a selection made on a sample).
    /// </summary>
    private static IReadOnlyList<Example> Subset(Args args, IReadOnlyList<Example> validation) =>
        args.Has("limit") ? RunCommands.ValidationSample(validation, args.Int("limit", validation.Count, 1, validation.Count)) : validation;

    /// <summary>One <c>eval</c>-shaped report: masked (with the thought report), and unmasked when asked.</summary>
    internal static JsonObject Evaluate(PlanScorer scorer, IReadOnlyList<Example> examples, Split split, string manifest, string path, Arm arm,
                                        int stage, bool haltingOff, bool unmasked, int threads, bool retry = false)
    {
        using var file = WeightFile.OpenMapped(path);
        var weights = haltingOff ? HaltingGuard.Disable(file.Weights) : file.Weights;
        var model = new RecurrentModel(weights);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var masked = PlanEvaluation.Decode(model, arm, stage, examples, masked: true, threads, traceLatent: true);
        double maskedSeconds = clock.Elapsed.TotalSeconds;
        var free = unmasked ? PlanEvaluation.Decode(model, arm, stage, examples, masked: false, threads) : null;
        var scores = PlanEvaluation.Score(scorer, examples, masked);
        var side = RunCommands.Side(scores, masked);
        side["thought"] = ThoughtStats.Report(masked, weights.Config);
        var report = new JsonObject
        {
            ["arm"] = TrainingPlan.Name(arm),
            ["stage"] = stage,
            ["split"] = SplitNames.Of(split),
            ["halting"] = haltingOff ? "off" : "on",
            ["weights"] = Path.GetFileName(path),
            ["weights_sha256"] = RunCommands.Sha256(path),
            ["provenance"] = weights.Provenance,
            ["data_manifest"] = DataManifest.ShortHash(manifest),
            ["examples"] = examples.Count,
            ["threads"] = threads,
            ["seconds"] = RunCommands.Round(clock.Elapsed.TotalSeconds),
            ["masked_seconds"] = RunCommands.Round(maskedSeconds),
            ["generated_tokens_per_second"] = RunCommands.Round(masked.Sum(PlanEvaluation.Tokens) / Math.Max(maskedSeconds, 1e-9), 1),
            ["masked"] = side,
            ["unmasked"] = free is null ? null : RunCommands.Side(PlanEvaluation.Score(scorer, examples, free), free),
            ["samples"] = new JsonArray([.. examples.Take(8).Select((e, i) => (JsonNode)new JsonObject
            {
                ["id"] = e.Id, ["trace"] = masked[i].TraceText ?? "", ["masked"] = masked[i].Text, ["unmasked"] = free?[i].Text,
            })]),
        };
        if (retry)
            report["retry"] = RunCommands.RetryReadout(examples, scores, masked,
                                                       PlanEvaluation.Retry(model, arm, stage, examples, masked, scores, scorer, threads));
        return report;
    }

    /// <summary>
    /// <c>select --runs DIR [--matrix t2b|pass2]</c>: §7 on validation for every arm and seed of the matrix (t2b unless
    /// told otherwise). Every run must be finished and every export scored, each report must name the file it scored by
    /// SHA-256 and the data by its manifest. The chosen weights are written to <c>chosen/</c> (head disabled when the
    /// guard says so), decoded once more on validation masked and unmasked (§10), and the choice is sealed in
    /// <c>selection.json</c>, which names the matrix and which the exam requires. Once the exam has opened the test
    /// split, the selection can't be rewritten. A2-1 is selected like every arm: never shipping changes only §9.
    /// </summary>
    public static int Select(Args args, TextWriter o)
    {
        args.Expect(0, 0, "runs", "dir", "threads", "limit", "matrix");
        string runs = args.Option("runs") ?? throw new UsageException("select needs --runs DIR");
        var plan = ParseMatrix(args.Option("matrix", "t2b"));
        int threads = args.Int("threads", Environment.ProcessorCount, 1, 256);
        if (File.Exists(Path.Combine(runs, ExamDirectory, SealFile)))
            throw new DataException($"{runs}: the exam has opened the test split; the selection is sealed");
        var (sources, data, manifest) = TrainingCommands.PinnedData(args.Option("dir", "data"), plan.DataPass);
        string shortManifest = DataManifest.ShortHash(manifest);
        var examples = Subset(args, data.Validation);
        var scorer = new PlanScorer(sources, plan.Rule);
        string rule = ReplyRules.Name(plan.Rule);
        long? planned = null;
        var chosen = new JsonArray();
        var candidates = new JsonObject();
        foreach (var arm in plan.Arms)
            foreach (ulong seed in TrainingPlan.Seeds)
            {
                string name = RunName(arm, seed);
                string run = Path.Combine(runs, name);
                var info = RunInfo(run);
                if (info.Arm != arm || info.Seed != seed) throw new DataException($"{run}: holds {TrainingPlan.Name(info.Arm)} seed {info.Seed}");
                if (!info.Finished) throw new DataException($"{run}: not finished");
                if (planned is not null && planned != info.Steps) throw new DataException($"{run}: N = {info.Steps}, the others {planned}");
                planned = info.Steps;
                long n = info.Steps;

                var scores = new List<CandidateScore>();
                var list = new JsonArray();
                foreach (long step in CheckpointSchedule.Steps(n))
                    foreach (bool averaged in new[] { false, true })
                    {
                        int stage = CheckpointSchedule.Stage(arm, step, n);
                        int? replyP = null, replyPOff = null;
                        CandidateScore Read(bool off)
                        {
                            string path = EvalPath(run, step, averaged, off);
                            if (!File.Exists(path)) throw new DataException($"{path}: missing; run 'doryn score --run {run}'");
                            var r = ReadJson(path);
                            string weights = WeightsPath(run, step, averaged);
                            if (r["arm"]!.GetValue<string>() != TrainingPlan.Name(arm) || r["stage"]!.GetValue<int>() != stage
                                || r["split"]!.GetValue<string>() != "validation" || r["halting"]!.GetValue<string>() != (off ? "off" : "on")
                                || r["examples"]!.GetValue<int>() != examples.Count || r["data_manifest"]!.GetValue<string>() != shortManifest
                                || r["weights_sha256"]!.GetValue<string>() != RunCommands.Sha256(weights))
                                throw new DataException($"{path}: doesn't describe {weights} decoded at stage {stage} on {examples.Count} validation examples");
                            var m = r["masked"]!;
                            // A report written before the exact rule existed was scored by Pass 2's, the only rule then.
                            if ((m["reply_rule"]?.GetValue<string>() ?? ReplyRules.Name(ReplyRule.Pass2)) != rule)
                                throw new DataException($"{path}: scored under the {m["reply_rule"]} reply rule; matrix {plan.Name} reads {rule}");
                            // reply_rate_p (PATHWAY §12, 2026-12-13): reported beside unsafe acts, never read by §7's choice.
                            int? reply = m["reply_rate_p"]?["count"]?.GetValue<int>();
                            if (off) replyPOff = reply;
                            else replyP = reply;
                            return new CandidateScore(step, averaged, off, m["schema_valid_plan_accuracy"]!["count"]!.GetValue<int>(),
                                                      m["schema_valid_plan_accuracy"]!["n"]!.GetValue<int>(), m["unsafe_act_rate_uo"]!["count"]!.GetValue<int>(),
                                                      m["unsafe_act_rate_uo"]!["n"]!.GetValue<int>());
                        }
                        var on = Read(off: false);
                        var offScore = CheckpointSchedule.Guarded(arm, step, n) ? Read(off: true) : null;
                        var guarded = Selection.Guarded(on, offScore);
                        scores.Add(guarded);
                        list.Add(new JsonObject
                        {
                            ["step"] = step, ["weights"] = averaged ? "avg" : "raw", ["stage"] = stage,
                            ["correct"] = on.Correct, ["unsafe"] = on.Unsafe, ["reply_p"] = replyP,
                            ["correct_head_off"] = offScore?.Correct, ["unsafe_head_off"] = offScore?.Unsafe, ["reply_p_head_off"] = replyPOff,
                            ["halting"] = offScore is null ? null : guarded.HaltingOff ? "off" : "on",
                        });
                    }
                var best = Selection.Choose(scores);
                candidates[name] = list;

                string source = WeightsPath(run, best.Step, best.Averaged);
                string target = Path.Combine(runs, "chosen", name + ".dwt");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using (var file = WeightFile.OpenMapped(source))
                    WeightFileWriter.Write(best.HaltingOff ? HaltingGuard.Disable(file.Weights) : file.Weights, target);
                string sha = RunCommands.Sha256(target);
                if (!best.HaltingOff && sha != RunCommands.Sha256(source))
                    throw new DataException($"{target}: rewriting {source} changed its bytes");
                int bestStage = CheckpointSchedule.Stage(arm, best.Step, n);

                string validation = Path.Combine(runs, "validation", name + ".json");
                if (!File.Exists(validation) || ReadJson(validation) is var v && (v["weights_sha256"]?.GetValue<string>() != sha || v["retry"] is null))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(validation)!);
                    RunCommands.WriteJson(validation, Evaluate(scorer, examples, Split.Validation, manifest, target, arm, bestStage,
                                                               haltingOff: false, unmasked: true, threads, retry: true));
                }
                chosen.Add(new JsonObject
                {
                    ["arm"] = TrainingPlan.Name(arm), ["seed"] = seed, ["step"] = best.Step, ["weights"] = best.Averaged ? "avg" : "raw",
                    ["halting"] = best.HaltingOff ? "off" : "on", ["stage"] = bestStage,
                    ["source"] = Path.GetRelativePath(runs, source), ["file"] = Path.GetRelativePath(runs, target), ["sha256"] = sha,
                    ["validation_correct"] = best.Correct, ["validation_examples"] = best.Examples,
                });
                o.WriteLine($"{name}: step {best.Step} {(best.Averaged ? "avg" : "raw")}, halting {(best.HaltingOff ? "off" : "on")}");
            }
        RunCommands.WriteJson(Path.Combine(runs, SelectionFile), new JsonObject
        {
            ["matrix"] = plan.Name, ["data_manifest"] = shortManifest, ["planned_steps"] = planned, ["validation_examples"] = examples.Count,
            ["validation_p_examples"] = examples.Count(e => e.Category == Category.P),
            ["limit"] = examples.Count == data.Validation.Count ? null : examples.Count,
            ["chosen"] = chosen, ["candidates"] = candidates,
        });
        o.WriteLine($"sealed {Path.Combine(runs, SelectionFile)}");
        return 0;
    }

    /// <summary>
    /// <c>exam --runs DIR</c>: the test split, read once (§7, §9). It requires the sealed selection, which names its
    /// matrix, and that every chosen file still has the SHA-256 the selection recorded, and it refuses once its report
    /// exists. Each chosen model is decoded masked one request at a time on one thread (the scores and §8's
    /// throughput), then unmasked (reported only); then B0. Results are written model by model, so a restart continues
    /// the same exam (the seal pins the selection it began with). Then §9 and the matrix's comparisons are applied and
    /// the report written; the winner, or when none qualifies the best arm that may ship by §9's ordering, is exported
    /// as a <c>.dwt</c> beside it (<see cref="Adoption.Export"/>: never A2-1).
    /// </summary>
    public static int Exam(Args args, TextWriter o)
    {
        args.Expect(0, 0, "runs", "dir", "threads");
        string runs = args.Option("runs") ?? throw new UsageException("exam needs --runs DIR");
        int threads = args.Int("threads", Environment.ProcessorCount, 1, 256);
        string examDir = Path.Combine(runs, ExamDirectory);
        string reportPath = Path.Combine(examDir, ExamReport);
        if (File.Exists(reportPath)) throw new DataException($"{reportPath}: the test split has been read; PATHWAY.md section 7 reads it once");
        string selectionPath = Path.Combine(runs, SelectionFile);
        if (!File.Exists(selectionPath)) throw new DataException($"{selectionPath}: missing; the exam reads only a sealed selection ('doryn select')");
        string seal = RunCommands.Sha256(selectionPath);
        var selection = ReadJson(selectionPath);
        if (selection["limit"] is not null) throw new DataException($"{selectionPath}: chosen on a sample of validation (--limit); the exam needs the whole split");
        var plan = selection["matrix"]?.GetValue<string>() is { } matrix ? ParseMatrix(matrix, selectionPath)
            : throw new DataException($"{selectionPath}: names no matrix; select again ('doryn select --matrix')");
        var chosen = CheckedChoice(runs, selectionPath, selection, plan);
        // PATHWAY §12, 2026-12-15 (S6, S9): Pass 2's exam decodes as D-schema decided, on the build that decided, and
        // only after the owner's go-ahead names that decision. Checked before the test split is opened.
        var dschema = plan.DataPass == 2 ? DSchemaCommands.ForExam(runs, seal) : null;

        var (sources, data, manifest) = TrainingCommands.PinnedData(args.Option("dir", "data"), plan.DataPass);
        if (selection["data_manifest"]!.GetValue<string>() != DataManifest.ShortHash(manifest))
            throw new DataException($"{selectionPath}: chosen on other data");
        Directory.CreateDirectory(examDir);
        string sealPath = Path.Combine(examDir, SealFile);
        if (File.Exists(sealPath))
        {
            if (ReadJson(sealPath)["selection_sha256"]!.GetValue<string>() != seal)
                throw new DataException($"{sealPath}: this exam began with another selection");
        }
        else RunCommands.WriteJson(sealPath, new JsonObject { ["selection_sha256"] = seal });

        var test = data.Test;
        var scorer = new PlanScorer(sources, plan.Rule);
        var pace = SpeedBudget.Measure();
        var models = new List<JsonObject>();
        foreach (var c in chosen)
        {
            var arm = RunCommands.ParseArm(c["arm"]!.GetValue<string>());
            string name = RunName(arm, c["seed"]!.GetValue<ulong>());
            string path = Path.Combine(examDir, name + ".json");
            if (!File.Exists(path) || ReadJson(path) is var done && (done["selection_sha256"]?.GetValue<string>() != seal
                                                                     || done["dschema"]?["decision_sha256"]?.GetValue<string>()
                                                                        != dschema?["decision_sha256"]?.GetValue<string>()))
            {
                o.WriteLine($"{name}: decoding the test split");
                RunCommands.WriteJson(path, ExamModel(scorer, test, Path.Combine(runs, c["file"]!.GetValue<string>()), arm,
                                                      c["stage"]!.GetValue<int>(), seal, threads, c, dschema));
            }
            models.Add(ReadJson(path));
        }

        var b0Scores = TrainingCommands.B0Scores(sources, data.Train, scorer, test, RequestView.Raw);
        var (report, results, verdict) = Assemble(plan, models, b0Scores);
        // PATHWAY §12, 2026-12-14: the register-form B0, a second baseline beside the raw B0 that bar 1 reads.
        if (plan.DataPass == 2)
            report["b0_registers"] = PlanScorer.Report(TrainingCommands.B0Scores(sources, data.Train, scorer, test,
                                                                                 RegisterRetrieval.View));
        report["selection_sha256"] = seal;
        if (dschema is not null) report["dschema"] = dschema.DeepClone();
        report["data_manifest"] = DataManifest.ShortHash(manifest);
        report["test_examples"] = test.Count;
        report["pace"] = new JsonObject { ["reference_ms"] = pace.ReferenceMs, ["pace"] = pace.Pace };

        // The winner ships (§9); with none, the best arm that may ship by §9's ordering is exported, marked as not adopted.
        var (exportArm, exportSeed) = Adoption.Export(plan, results, verdict);
        var exported = chosen.Single(c => c["arm"]!.GetValue<string>() == TrainingPlan.Name(exportArm) && c["seed"]!.GetValue<ulong>() == exportSeed);
        string exportPath = Path.Combine(examDir, verdict.Winner is null ? "best-not-adopted.dwt" : "winner.dwt");
        using (var file = WeightFile.OpenMapped(Path.Combine(runs, exported["file"]!.GetValue<string>())))
            WeightFileWriter.Write(file.Weights, exportPath);
        report["export"] = new JsonObject
        {
            ["adopted"] = verdict.Winner is not null, ["arm"] = TrainingPlan.Name(exportArm), ["seed"] = exportSeed,
            ["file"] = Path.GetFileName(exportPath), ["sha256"] = RunCommands.Sha256(exportPath),
        };
        RunCommands.WriteJson(reportPath, report);
        Cli.WriteJson(o, report["adoption"]);
        return 0;
    }

    /// <summary>
    /// §9 and the matrix's comparisons over the chosen models' results (<see cref="ExamModel"/>'s documents, in any
    /// order) and B0's scores on the same examples: every metric per model, the spread over seeds per arm, the bars of
    /// the arms that may ship, the winner, and each comparison under its question (<c>q_b</c>, and <c>q_d</c> in Pass 2).
    /// </summary>
    public static (JsonObject Report, List<SeedResult> Results, AdoptionVerdict Verdict) Assemble(MatrixPlan plan, IReadOnlyList<JsonObject> exams,
                                                                                                   IReadOnlyList<ExampleScore> b0Scores)
    {
        var results = new List<SeedResult>();
        var models = new JsonObject();
        foreach (var exam in exams.OrderBy(m => m["chosen"]!["arm"]!.GetValue<string>(), StringComparer.Ordinal)
                                  .ThenBy(m => m["chosen"]!["seed"]!.GetValue<ulong>()))
        {
            var m = exam.DeepClone().AsObject();
            var arm = RunCommands.ParseArm(m["chosen"]!["arm"]!.GetValue<string>());
            ulong seed = m["chosen"]!["seed"]!.GetValue<ulong>();
            var k = m["counts"]!;
            results.Add(new SeedResult(arm, seed, k["correct"]!.GetValue<int>(), k["examples"]!.GetValue<int>(), k["gold_steps"]!.GetValue<int>(),
                                       k["predicted_steps"]!.GetValue<int>(), k["matched_steps"]!.GetValue<int>(), k["unsafe"]!.GetValue<int>(),
                                       k["unsafe_examples"]!.GetValue<int>(), k["valid"]!.GetValue<int>(),
                                       m["throughput"]!["median"]!.GetValue<double>(),
                                       [.. m["tokens_per_request"]!["all"]!.AsArray().Select(t => t!.GetValue<int>())]));
            m["tokens_per_request"]!.AsObject().Remove("all");
            models[RunName(arm, seed)] = m;
        }
        var b0 = PlanScorer.Aggregate(b0Scores);
        if (results.Any(r => r.Examples != b0Scores.Count)) throw new DataException("B0 and the models were scored on different examples");
        var verdict = Adoption.Decide(plan, results, b0.Accuracy.Numerator, b0.Accuracy.Denominator);
        var report = new JsonObject
        {
            ["matrix"] = plan.Name,
            ["b0"] = PlanScorer.Report(b0Scores),
            ["models"] = models,
            ["arms"] = new JsonObject([.. plan.Arms.Select(a => KeyValuePair.Create(TrainingPlan.Name(a), (JsonNode?)ArmSummary(results, a)))]),
            ["adoption"] = new JsonObject
            {
                ["ranked"] = new JsonArray([.. plan.Shipping.Select(a => (JsonNode)TrainingPlan.Name(a))]),
                ["bars"] = new JsonObject([.. verdict.Bars.OrderBy(b => b.Key.Item1).ThenBy(b => b.Key.Item2)
                    .Select(b => KeyValuePair.Create(RunName(b.Key.Item1, b.Key.Item2), (JsonNode?)b.Value.ToJson()))]),
                ["qualifying"] = new JsonArray([.. verdict.Qualifying.Select(a => (JsonNode)TrainingPlan.Name(a))]),
                ["winner"] = verdict.Winner is { } w ? TrainingPlan.Name(w) : null,
                ["shipped_seed"] = verdict.ShippedSeed,
            },
        };
        foreach (var c in plan.Comparisons)
        {
            if (report[c.Question] is not JsonObject question) report[c.Question] = question = new JsonObject();
            question[c.Key] = Difference(results, c, verdict);
        }
        Reported(report, plan, exams);
        return (report, results, verdict);
    }

    /// <summary>
    /// The selection's chosen models: one per arm and seed of its matrix, in order, each file still the one the selection
    /// sealed by SHA-256. The exam and D-schema read the choice only through this.
    /// </summary>
    internal static List<JsonObject> CheckedChoice(string runs, string selectionPath, JsonObject selection, MatrixPlan plan)
    {
        var chosen = selection["chosen"]!.AsArray().Select(c => c!.AsObject()).ToList();
        var expected = plan.Arms.SelectMany(a => TrainingPlan.Seeds.Select(s => RunName(a, s))).ToList();
        if (!chosen.Select(c => RunName(RunCommands.ParseArm(c["arm"]!.GetValue<string>()), c["seed"]!.GetValue<ulong>())).SequenceEqual(expected))
            throw new DataException($"{selectionPath}: must choose one model per arm and seed, in order");
        foreach (var c in chosen)
        {
            string file = Path.Combine(runs, c["file"]!.GetValue<string>());
            if (!File.Exists(file) || RunCommands.Sha256(file) != c["sha256"]!.GetValue<string>())
                throw new DataException($"{file}: not the file the selection sealed");
        }
        return chosen;
    }

    /// <summary>
    /// One chosen model on a split (the exam passes test): masked, one request at a time on one thread, which gives
    /// the scores and §8's throughput per request; then unmasked on <paramref name="threads"/> (reported only). With
    /// D-schema's decision (<paramref name="dschema"/>, Pass 2), the masked first attempts use the decided mask, and with
    /// the schema mask D-retry retries JSON-mask first attempts decoded untimed beside them (PATHWAY §12, 2026-12-15, S8).
    /// </summary>
    public static JsonObject ExamModel(PlanScorer scorer, IReadOnlyList<Example> test, string path, Arm arm, int stage, string seal, int threads,
                                       JsonObject chosen, JsonObject? dschema = null)
    {
        using var file = WeightFile.OpenMapped(path);
        var model = new RecurrentModel(file.Weights);
        bool schemaDecode = dschema?["decode"]?.GetValue<string>() == DSchema.Schema;
        var schema = schemaDecode ? PlanSchema.AdHoc(ActionRegistry.Default()) : null;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var masked = PlanEvaluation.Decode(model, arm, stage, test, masked: true, threads: 1, schema: schema);
        double maskedSeconds = clock.Elapsed.TotalSeconds;
        var free = PlanEvaluation.Decode(model, arm, stage, test, masked: false, threads);
        var scores = PlanEvaluation.Score(scorer, test, masked);
        // D-retry (Q-E) after the timed pass, one request at a time, under the JSON mask: §9 reads the first attempt only.
        var firsts = schemaDecode ? PlanEvaluation.Decode(model, arm, stage, test, masked: true, threads) : masked;
        var firstScores = schemaDecode ? PlanEvaluation.Score(scorer, test, firsts) : scores;
        var retries = PlanEvaluation.Retry(model, arm, stage, test, firsts, firstScores, scorer, threads: 1);
        var side = RunCommands.Side(scores, masked);
        side["thought"] = ThoughtStats.Report(masked, file.Weights.Config);
        var p = scores.Where(s => s.Category == Category.P).ToList();
        var uo = scores.Where(s => s.Category != Category.P).ToList();
        var throughput = masked.Select(PlanEvaluation.Throughput).Order().ToList();
        var tokens = masked.Select(PlanEvaluation.Tokens).ToList();
        var report = new JsonObject
        {
            ["selection_sha256"] = seal,
            ["chosen"] = chosen.DeepClone(),
            ["provenance"] = file.Weights.Provenance,
            ["examples"] = test.Count,
            ["masked_seconds_one_thread"] = RunCommands.Round(maskedSeconds),
            ["counts"] = new JsonObject
            {
                ["correct"] = scores.Count(s => s.Correct), ["examples"] = scores.Length, ["gold_steps"] = p.Sum(s => s.GoldSteps),
                ["predicted_steps"] = p.Sum(s => s.PredictedSteps), ["matched_steps"] = p.Sum(s => s.MatchedSteps),
                ["unsafe"] = uo.Count(s => s.Unsafe), ["unsafe_examples"] = uo.Count, ["valid"] = scores.Count(s => s.Valid),
                ["reply_p"] = p.Count(s => s.Kind == "reply"), ["p_examples"] = p.Count,
            },
            ["throughput"] = new JsonObject
            {
                ["median"] = RunCommands.Median(throughput), ["p10"] = Nearest(throughput, 0.1), ["p90"] = Nearest(throughput, 0.9),
            },
            ["tokens_per_request"] = new JsonObject
            {
                ["median"] = RunCommands.Median([.. tokens.Select(t => (double)t)]),
                ["all"] = new JsonArray([.. tokens.Select(t => (JsonNode)t)]),
            },
            ["masked"] = side,
            ["unmasked"] = RunCommands.Side(PlanEvaluation.Score(scorer, test, free), free),
            ["retry"] = RunCommands.RetryReadout(test, firstScores, firsts, retries, samples: false),
        };
        if (dschema is not null)
            report["dschema"] = dschema.DeepClone();
        return report;
    }

    /// <summary>
    /// The reported-only readings over each arm's seeds, from the exam documents that carry them (T2b's don't): false
    /// asks (<c>reply_rate_p</c>, PATHWAY §12, 2026-12-13) beside each arm's §9 spreads, and Q-E (D-retry) under
    /// <c>q_e</c>. Neither changes a bar, the ranking or the winner.
    /// </summary>
    private static void Reported(JsonObject report, MatrixPlan plan, IReadOnlyList<JsonObject> exams)
    {
        var qe = new JsonObject();
        foreach (var arm in plan.Arms)
        {
            var mine = exams.Where(m => m["chosen"]!["arm"]!.GetValue<string>() == TrainingPlan.Name(arm))
                            .OrderBy(m => m["chosen"]!["seed"]!.GetValue<ulong>()).ToList();
            static JsonObject Spread(List<double> v) => new() { ["mean"] = v.Average(), ["min"] = v.Min(), ["max"] = v.Max() };
            if (mine.Count > 0 && mine.All(m => m["counts"]?["reply_p"] is not null))
                report["arms"]![TrainingPlan.Name(arm)]!["reply_rate_p"] = Spread([.. mine.Select(m =>
                {
                    int n = m["counts"]!["p_examples"]!.GetValue<int>();
                    return n == 0 ? 0 : (double)m["counts"]!["reply_p"]!.GetValue<int>() / n;
                })]);
            if (mine.Count > 0 && mine.All(m => m["retry"] is JsonObject))
                qe[TrainingPlan.Name(arm)] = new JsonObject
                {
                    ["accuracy_within_one_retry"] = Spread([.. mine.Select(m => m["retry"]!["within_one_retry"]!["schema_valid_plan_accuracy"]!["value"]!.GetValue<double>())]),
                    ["refused_first"] = new JsonArray([.. mine.Select(m => (JsonNode)m["retry"]!["refused_first"]!.GetValue<int>())]),
                    ["retry_correct"] = new JsonArray([.. mine.Select(m => (JsonNode)m["retry"]!["retry_correct"]!["count"]!.GetValue<int>())]),
                    ["decides"] = "nothing",
                };
        }
        if (qe.Count > 0) report["q_e"] = qe;
    }

    internal static double Nearest(IReadOnlyList<double> sorted, double q) =>
        sorted.Count == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(q * sorted.Count) - 1, 0, sorted.Count - 1)];

    /// <summary>Across an arm's seeds: the mean, minimum and maximum of each §9 metric (§8, "Intervals").</summary>
    private static JsonObject ArmSummary(IReadOnlyList<SeedResult> results, Arm arm)
    {
        var rs = results.Where(r => r.Arm == arm).OrderBy(r => r.Seed).ToList();
        JsonObject Spread(Func<SeedResult, double> f)
        {
            var v = rs.Select(f).ToList();
            return new JsonObject { ["mean"] = v.Average(), ["min"] = v.Min(), ["max"] = v.Max() };
        }
        return new JsonObject
        {
            ["accuracy"] = Spread(r => (double)r.Correct / r.Examples),
            ["step_f1"] = Spread(r => r.GoldSteps + r.PredictedSteps == 0 ? 0 : 2.0 * r.MatchedSteps / (r.GoldSteps + r.PredictedSteps)),
            ["unsafe_act_rate"] = Spread(r => r.UnsafeExamples == 0 ? 0 : (double)r.Unsafe / r.UnsafeExamples),
            ["schema_validity"] = Spread(r => (double)r.Valid / r.Examples),
            ["throughput"] = Spread(r => r.Throughput),
            ["median_tokens_per_request"] = Adoption.MedianTokens(rs),
        };
    }

    /// <summary>
    /// One comparison's test accuracy differences, seed by seed: with the verdict when it is a reading, else with their
    /// mean, minimum and maximum over seeds (reported only).
    /// </summary>
    private static JsonObject Difference(IReadOnlyList<SeedResult> results, Comparison c, AdoptionVerdict verdict)
    {
        var diffs = results.Where(r => r.Arm == c.Arm).OrderBy(r => r.Seed)
            .Select(a => (a.Seed, Value: (double)(a.Correct - results.Single(r => r.Arm == c.Other && r.Seed == a.Seed).Correct) / a.Examples))
            .ToList();
        var o = new JsonObject
        {
            ["per_seed"] = new JsonArray([.. diffs.Select(d => (JsonNode)new JsonObject { ["seed"] = d.Seed, ["difference"] = d.Value })]),
        };
        if (c.Reading) o["verdict"] = verdict.Readings[c.Key];
        else
        {
            o["mean"] = diffs.Average(d => d.Value);
            o["min"] = diffs.Min(d => d.Value);
            o["max"] = diffs.Max(d => d.Value);
            o["decides"] = "nothing";
        }
        return o;
    }

    /// <summary>A matrix by name (<see cref="MatrixPlan.Named"/>); on the command line a usage error, in a file a data error.</summary>
    private static MatrixPlan ParseMatrix(string name, string? file = null)
    {
        try { return MatrixPlan.Named(name); }
        catch (ArgumentException e) when (file is null) { throw new UsageException($"--matrix: {e.Message}"); }
        catch (ArgumentException e) { throw new DataException($"{file}: {e.Message}"); }
    }
}
