using System.Text.Json.Nodes;
using Doryn.Training;
using Doryn.Weights;

namespace Doryn.Cli;

/// <summary>
/// <c>probe-a2 --runs DIR</c> (B-14): PATHWAY.md §12's two analyses of A2's thought, (a) the iteration ablation and
/// (b) cross-request state patching, and the thought-norm ratio. Report only, on the validation split. It refuses to
/// start before the exam has reported, so the selection is sealed and nothing it does can reach §5–§9 or the exam's
/// timing. Results go to <c>DIR/probe/</c>: one report per A2 seed as it finishes, the k = 6 decodes' states and lens
/// (<see cref="ThoughtProbe.Export"/>), and <c>report.json</c> with the readings.
/// A selection sealed for Pass 2's matrix (<c>"matrix": "pass2"</c>) runs Q-I instead (PATHWAY §12, 2026-12-13): the
/// same analyses, the direction statistics and the one-iteration comparison, on each chosen A2 and A2-O checkpoint at
/// its own stage. T2b's runs, whose selection names no matrix, are probed as before.
/// <c>--horizon RUN</c> with Pass 2's examined runs probes Tier 4's horizon run instead (PATHWAY §12, 2026-12-21):
/// Q-I on A2-O's raw step-3,900 export at stage 3, the pilot's second reading.
/// </summary>
public static class ProbeCommands
{
    public const string ProbeDirectory = "probe";
    public const string ReportFile = "report.json";

    public static int ProbeA2(Args args, TextWriter o)
    {
        args.Expect(0, 0, "runs", "dir", "threads", "limit", "out", "horizon");
        string runs = args.Option("runs") ?? throw new UsageException("probe-a2 needs --runs DIR");
        string exam = Path.Combine(runs, MatrixCommands.ExamDirectory, MatrixCommands.ExamReport);
        if (!File.Exists(exam))
            throw new DataException($"{exam} doesn't exist: probe-a2 runs only after the exam has reported (PATHWAY §12)");
        string selectionPath = Path.Combine(runs, MatrixCommands.SelectionFile);
        var selection = File.Exists(selectionPath) ? MatrixCommands.ReadJson(selectionPath) : null;
        string? matrix = selection?["matrix"]?.GetValue<string>();
        if (args.Option("horizon") is { } horizon)
            return matrix == MatrixPlan.Pass2.Name ? ProbeHorizon(args, o, runs, horizon, selectionPath, selection!)
                : throw new DataException($"{selectionPath}: --horizon reads beside Pass 2's examined runs, and this selection isn't sealed for pass2");
        if (matrix == MatrixPlan.Pass2.Name) return ProbePass2(args, o, runs, selectionPath, selection!);
        if (matrix is not null && matrix != MatrixPlan.T2b.Name)
            throw new DataException($"{selectionPath}: sealed for matrix '{matrix}'; probe-a2 reads T2b's runs or Pass 2's chosen checkpoints");
        int threads = args.Int("threads", Environment.ProcessorCount, 1, 256);
        string output = args.Option("out", Path.Combine(runs, ProbeDirectory));
        var (sources, data, manifest) = TrainingCommands.PinnedData(args.Option("dir", "data"));
        var validation = data.Validation;
        var examples = args.Has("limit")
            ? RunCommands.ValidationSample(validation, args.Int("limit", validation.Count, 1, validation.Count))
            : validation;
        var scorer = new PlanScorer(sources);
        string shortManifest = DataManifest.ShortHash(manifest);
        Directory.CreateDirectory(output);

        var seeds = new List<SeedProbe>();
        var perSeed = new JsonObject();
        var baselines = new JsonObject();
        foreach (ulong seed in TrainingPlan.Seeds)
        {
            string name = MatrixCommands.RunName(Arm.A2, seed);
            string run = Path.Combine(runs, name);
            var info = MatrixCommands.RunInfo(run);
            if (info.Arm != Arm.A2 || info.Seed != seed) throw new DataException($"{run}: holds {TrainingPlan.Name(info.Arm)} seed {info.Seed}");
            if (!info.Finished) throw new DataException($"{run}: not finished");
            long n = info.Steps;
            var steps = StageExports(n);
            bool off = ShippedHaltingOff(run, n, validation.Count, shortManifest);
            var paths = steps.Select(step => MatrixCommands.WeightsPath(run, step, averaged: false)).ToList();
            var opened = new List<WeightFile>();
            try
            {
                foreach (string path in paths) opened.Add(WeightFile.OpenMapped(path));
                var probe = ThoughtProbe.RunSeed([.. opened.Select(f => f.Weights)], off, scorer, examples, threads);
                var export = ThoughtProbe.Export(Path.Combine(output, name + "-states"), opened[3].Weights, examples, probe.Six);
                var report = new JsonObject
                {
                    ["arm"] = "A2",
                    ["seed"] = seed,
                    ["models"] = new JsonArray([.. steps.Select((step, s) => (JsonNode)new JsonObject
                    {
                        ["stage"] = s, ["step"] = step, ["weights"] = Path.GetRelativePath(runs, paths[s]), ["sha256"] = RunCommands.Sha256(paths[s]),
                    })]),
                    ["shipped_halting"] = off ? "off" : "on",
                    ["examples"] = examples.Count,
                    ["export"] = new JsonObject { ["directory"] = name + "-states", ["files"] = export["files"]!.DeepClone() },
                };
                foreach (var (key, value) in probe.Report.ToList()) report[key] = value?.DeepClone();
                RunCommands.WriteJson(Path.Combine(output, name + ".json"), report);
                perSeed[name] = report;
                seeds.Add(probe);
                o.WriteLine($"{name}: correct at 1 iteration {probe.CorrectAt1}, at 6 {probe.CorrectAt6} of {examples.Count}");
            }
            finally
            {
                foreach (var file in opened) file.Dispose();
            }

            foreach (var arm in new[] { Arm.A0, Arm.A1 })
            {
                string other = Path.Combine(runs, MatrixCommands.RunName(arm, seed));
                var otherInfo = MatrixCommands.RunInfo(other);
                if (otherInfo.Arm != arm || otherInfo.Seed != seed || !otherInfo.Finished || otherInfo.Steps != n)
                    throw new DataException($"{other}: not a finished {arm} seed {seed} run of {n} steps");
                string path = MatrixCommands.WeightsPath(other, n, averaged: false);
                using var file = WeightFile.OpenMapped(path);
                var norms = ThoughtProbe.BaselineNorms(file.Weights, arm, scorer, examples, threads);
                norms["weights"] = Path.GetRelativePath(runs, path);
                norms["sha256"] = RunCommands.Sha256(path);
                baselines[MatrixCommands.RunName(arm, seed)] = norms;
            }
        }

        var all = new JsonObject
        {
            ["pre_registration"] = "PATHWAY.md §12, 2026-12-10: two analyses of A2's thought, reported only",
            ["split"] = "validation",
            ["data_manifest"] = shortManifest,
            ["examples"] = examples.Count,
            ["limit"] = examples.Count == validation.Count ? null : examples.Count,
            ["smoke_test"] = examples.Count != validation.Count,
            ["readings"] = ThoughtProbe.Readings(seeds, examples.Count),
            ["seeds"] = perSeed.DeepClone(),
            ["a0_a1_norms"] = baselines,
            ["tooling_choices"] = new JsonArray(
                "(a): each flip AUC compares flips (slot or action) with identical outputs; outputs invalid in either decode are left out and counted",
                "(b): a transfer's parameter equal to both golds is counted as 'both', apart from A's and B's",
                "(b): the controls are drawn by their own SplitMix64(2026), after the pairs",
                "a reading over every seed is 'not run on every seed' when (b) didn't run, or drew no pairs, on one seed",
                "the norm reading reads A2's seeds; A0 and A1 are reported beside them"),
        };
        RunCommands.WriteJson(Path.Combine(output, ReportFile), all);
        o.WriteLine($"wrote {Path.Combine(output, ReportFile)}");
        return 0;
    }

    /// <summary>
    /// Q-I (PATHWAY §12, 2026-12-13): for each chosen A2 and A2-O checkpoint, the file the selection sealed, at the stage
    /// it was chosen at. One report per model as it finishes, then <c>report.json</c> with each arm's readings over its
    /// seeds, its direction statistics over seeds and its seeds' one-iteration comparisons.
    /// </summary>
    private static int ProbePass2(Args args, TextWriter o, string runs, string selectionPath, JsonObject selection)
    {
        int threads = args.Int("threads", Environment.ProcessorCount, 1, 256);
        string output = args.Option("out", Path.Combine(runs, ProbeDirectory));
        string dir = args.Option("dir", "data");
        // The selection is checked against the committed manifest and its seal before the data is regenerated (the
        // slow part); PinnedData then confirms that the sources give that manifest, byte for byte, or nothing runs.
        string committed = Path.Combine(dir, Pass2Manifest.Directory, DataManifest.FileName);
        if (!File.Exists(committed)) TrainingCommands.PinnedData(dir, MatrixPlan.Pass2.DataPass);
        string shortManifest = DataManifest.ShortHash(File.ReadAllText(committed, System.Text.Encoding.UTF8));
        if (selection["data_manifest"]?.GetValue<string>() != shortManifest) throw new DataException($"{selectionPath}: chosen on other data");
        var chosen = selection["chosen"]!.AsArray().Select(c => c!.AsObject()).ToList();

        // Every model is checked against the seal before any decodes.
        Arm[] probed = [Arm.A2, Arm.A2O];
        var sealedModels = new Dictionary<(Arm, ulong), (JsonObject Chosen, string File, int Stage)>();
        foreach (var arm in probed)
            foreach (ulong seed in TrainingPlan.Seeds)
            {
                string name = MatrixCommands.RunName(arm, seed);
                var c = chosen.SingleOrDefault(x => x["arm"]!.GetValue<string>() == TrainingPlan.Name(arm) && x["seed"]!.GetValue<ulong>() == seed)
                        ?? throw new DataException($"{selectionPath}: chooses no {TrainingPlan.Name(arm)} model for seed {seed}");
                string file = Path.Combine(runs, c["file"]!.GetValue<string>());
                if (!File.Exists(file) || RunCommands.Sha256(file) != c["sha256"]!.GetValue<string>())
                    throw new DataException($"{file}: not the file the selection sealed");
                int stage = c["stage"]!.GetValue<int>();
                if (stage is < 0 or > 3) throw new DataException($"{selectionPath}: {name} was chosen at stage {stage}; stages run 0 to 3");
                sealedModels[(arm, seed)] = (c, file, stage);
            }

        var (sources, data, manifest) = TrainingCommands.PinnedData(dir, MatrixPlan.Pass2.DataPass);
        if (DataManifest.ShortHash(manifest) != shortManifest) throw new DataException($"{committed}: changed while probe-a2 read it");
        var validation = data.Validation;
        var examples = args.Has("limit")
            ? RunCommands.ValidationSample(validation, args.Int("limit", validation.Count, 1, validation.Count))
            : validation;
        var scorer = new PlanScorer(sources);
        Directory.CreateDirectory(output);

        var models = new JsonObject();
        var arms = new JsonObject();
        foreach (var arm in probed)
        {
            var probes = new List<ModelProbe>();
            var comparisons = new JsonArray();
            foreach (ulong seed in TrainingPlan.Seeds)
            {
                string name = MatrixCommands.RunName(arm, seed);
                var (c, file, stage) = sealedModels[(arm, seed)];
                ModelProbe probe;
                using (var weights = WeightFile.OpenMapped(file))
                    probe = ThoughtProbe.ProbeModel(weights.Weights, arm, stage, scorer, examples, threads);
                var report = new JsonObject
                {
                    ["arm"] = TrainingPlan.Name(arm),
                    ["seed"] = seed,
                    ["step"] = c["step"]!.DeepClone(),
                    ["weights"] = c["weights"]!.DeepClone(),
                    ["halting"] = c["halting"]!.DeepClone(),
                    ["file"] = c["file"]!.DeepClone(),
                    ["sha256"] = c["sha256"]!.DeepClone(),
                    ["examples"] = examples.Count,
                };
                foreach (var (key, value) in probe.Report.ToList()) report[key] = value?.DeepClone();
                RunCommands.WriteJson(Path.Combine(output, name + ".json"), report);
                models[name] = report;
                probes.Add(probe);
                comparisons.Add(new JsonObject
                {
                    ["seed"] = seed, ["stage"] = stage, ["shipped_iterations"] = report["ablation"]!["shipped"]!["iterations"]!.DeepClone(),
                    ["one_iteration"] = report["one_iteration"]!.DeepClone(),
                });
                o.WriteLine($"{name}: stage {stage}, correct at 1 iteration {probe.CorrectAtOne}, at {probe.Depth} {probe.CorrectAtDepth} of {examples.Count}");
            }
            arms[TrainingPlan.Name(arm)] = new JsonObject
            {
                ["stages"] = new JsonArray([.. probes.Select(p => (JsonNode)p.Stage)]),
                ["readings"] = ThoughtProbe.ArmReadings(probes, examples.Count),
                ["direction_over_seeds"] = ThoughtDirection.OverSeeds(probes),
                ["one_iteration"] = comparisons,
            };
        }

        var all = new JsonObject
        {
            ["pre_registration"] = "PATHWAY.md §12, 2026-12-13: Q-I, the post-selection thought readout, and its direction statistics; reported only",
            ["matrix"] = MatrixPlan.Pass2.Name,
            ["split"] = "validation",
            ["data_manifest"] = shortManifest,
            ["examples"] = examples.Count,
            ["limit"] = examples.Count == validation.Count ? null : examples.Count,
            ["smoke_test"] = examples.Count != validation.Count,
            ["decides"] = "nothing",
            ["arms"] = arms,
            ["models"] = models,
            ["tooling_choices"] = new JsonArray(
                "each model is the file the selection sealed (with §7's guard), probed at the stage it was chosen at: K = max(1, 2s)",
                "(a) and (b) are T2b's tooling with K in place of 6: (a) against the K decode, (b) patching the K-th iteration with A's h at K - 1",
                "a reading over an arm's seeds is 'not applicable on every seed' ((a), the spread label) or 'not run on every seed' ((b)) when a seed was chosen at s = 0",
                "the direction statistics read the K decode's e and h_1..h_K; a zero state is left out of the mean cosine and of r_k; identical states give a null participation ratio",
                "the participation ratio is (tr C)^2 / ||C||_F^2 of the covariance about the mean, which equals (sum of eigenvalues)^2 / (sum of their squares)",
                "the spread label compares the participation ratio at k = K with k = 1; a null ratio meets neither direction",
                "one iteration against the shipped decode: two decodes differ when their plan texts differ byte for byte (a trace isn't compared); a share of no examples is null"),
        };
        RunCommands.WriteJson(Path.Combine(output, ReportFile), all);
        o.WriteLine($"wrote {Path.Combine(output, ReportFile)}");
        return 0;
    }

    /// <summary>
    /// Tier 4's horizon probe (PATHWAY §12, 2026-12-21): Q-I on a finished horizon A2-O run's raw step-3,900 export at
    /// stage 3, K = 6, on Pass 2's validation split. It starts only beside Pass 2's runs once their exam has reported, and
    /// only on the data their selection was sealed on. The export's provenance must be the run's own. Reported beside the
    /// pilot's accuracy readout; nothing here reaches a selection or an exam. Writes <c>RUN/probe/</c> by default, and
    /// refuses an output inside Pass 2's runs, so their probe and exam files are never touched.
    /// </summary>
    private static int ProbeHorizon(Args args, TextWriter o, string runs, string run, string selectionPath, JsonObject selection)
    {
        int threads = args.Int("threads", Environment.ProcessorCount, 1, 256);
        string output = args.Option("out", Path.Combine(run, ProbeDirectory));
        if (Inside(output, runs))
            throw new DataException($"{output}: inside Pass 2's runs {runs}; --horizon writes beside its own run, never into Pass 2's");
        string dir = args.Option("dir", "data");
        string summaryPath = Path.Combine(run, TrainingRun.SummaryFile);
        if (!File.Exists(summaryPath)) throw new DataException($"{run}: no {TrainingRun.SummaryFile}; train it first");
        var summary = MatrixCommands.ReadJson(summaryPath);
        string shortManifest = selection["data_manifest"]!.GetValue<string>();
        if (summary["schedule"]?.GetValue<string>() != TrainingPlan.Name(TrainingSchedule.Horizon)
            || summary["arm"]!.GetValue<string>() != TrainingPlan.Name(Arm.A2O) || !summary["finished"]!.GetValue<bool>()
            || summary["planned_steps"]!.GetValue<long>() != Horizon.Steps)
            throw new DataException($"{run}: not a finished A2-O run of the horizon schedule");
        if (summary["data_manifest"]!.GetValue<string>() != shortManifest) throw new DataException($"{run}: trained on other data than {selectionPath}");
        ulong seed = summary["seed"]!.GetValue<ulong>();
        var options = new TrainerOptions
        {
            Arm = Arm.A2O, Seed = seed, Steps = Horizon.Steps, Manifest = shortManifest, Schedule = TrainingSchedule.Horizon,
        };
        string file = MatrixCommands.WeightsPath(run, Horizon.Steps, averaged: false);
        const int stage = 3;

        var (sources, data, manifest) = TrainingCommands.PinnedData(dir, MatrixPlan.Pass2.DataPass);
        if (DataManifest.ShortHash(manifest) != shortManifest) throw new DataException($"{dir}: not the data {selectionPath} was sealed on");
        var validation = data.Validation;
        var examples = args.Has("limit")
            ? RunCommands.ValidationSample(validation, args.Int("limit", validation.Count, 1, validation.Count))
            : validation;
        var scorer = new PlanScorer(sources);
        Directory.CreateDirectory(output);

        ModelProbe probe;
        using (var weights = WeightFile.OpenMapped(file))
        {
            string provenance = Trainer.ProvenanceOf(options, Horizon.Steps, averaged: false);
            if (weights.Weights.Provenance != provenance)
                throw new DataException($"{file}: provenance '{weights.Weights.Provenance}', not the run's '{provenance}'");
            probe = ThoughtProbe.ProbeModel(weights.Weights, Arm.A2O, stage, scorer, examples, threads);
        }
        string name = MatrixCommands.RunName(Arm.A2O, seed);
        var report = new JsonObject
        {
            ["arm"] = TrainingPlan.Name(Arm.A2O),
            ["seed"] = seed,
            ["schedule"] = TrainingPlan.Name(TrainingSchedule.Horizon),
            ["step"] = Horizon.Steps,
            ["weights"] = "raw",
            ["halting"] = "on",
            ["file"] = Path.GetFileName(file),
            ["sha256"] = RunCommands.Sha256(file),
            ["examples"] = examples.Count,
        };
        foreach (var (key, value) in probe.Report.ToList()) report[key] = value?.DeepClone();
        RunCommands.WriteJson(Path.Combine(output, name + ".json"), report);
        o.WriteLine($"{name} (horizon): stage {stage}, correct at 1 iteration {probe.CorrectAtOne}, at {probe.Depth} {probe.CorrectAtDepth} of {examples.Count}");

        var all = new JsonObject
        {
            ["pre_registration"] = "PATHWAY.md §12, 2026-12-21: Tier 4's horizon probe; Q-I on A2-O's raw step-3,900 export, reported beside the accuracy readout",
            ["schedule"] = TrainingPlan.Name(TrainingSchedule.Horizon),
            ["split"] = "validation",
            ["data_manifest"] = shortManifest,
            ["examples"] = examples.Count,
            ["limit"] = examples.Count == validation.Count ? null : examples.Count,
            ["smoke_test"] = examples.Count != validation.Count,
            ["decides"] = "with the accuracy readout, only whether the probe trains seeds 2027 and 2028 (PATHWAY §12)",
            ["arms"] = new JsonObject
            {
                [TrainingPlan.Name(Arm.A2O)] = new JsonObject
                {
                    ["stages"] = new JsonArray(stage),
                    ["readings"] = ThoughtProbe.ArmReadings([probe], examples.Count),
                    ["direction_over_seeds"] = ThoughtDirection.OverSeeds([probe]),
                    ["one_iteration"] = new JsonArray(new JsonObject
                    {
                        ["seed"] = seed, ["stage"] = stage, ["shipped_iterations"] = report["ablation"]!["shipped"]!["iterations"]!.DeepClone(),
                        ["one_iteration"] = report["one_iteration"]!.DeepClone(),
                    }),
                },
            },
            ["models"] = new JsonObject { [name] = report.DeepClone() },
            ["tooling_choices"] = new JsonArray(
                "the model is the horizon run's raw export at step 3,900 with its halting head as trained, probed at stage 3: K = 6",
                "the readings are Q-I's over one seed; the pilot reads iteration_ablation against Pass 2's 'not used'",
                "everything else is Q-I's tooling, as in Pass 2's probe"),
        };
        RunCommands.WriteJson(Path.Combine(output, ReportFile), all);
        o.WriteLine($"wrote {Path.Combine(output, ReportFile)}");
        return 0;
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="root"/> or below it, by full path.</summary>
    private static bool Inside(string path, string root)
    {
        string p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return p == r || p.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    /// <summary>The last export of each of A2's stages (0 to 3): with N = 1,339, steps 535, 803, 1,071 and 1,339.</summary>
    internal static long[] StageExports(long n)
    {
        var steps = CheckpointSchedule.Steps(n);
        var last = new long[4];
        for (int s = 0; s < 4; s++)
        {
            int stage = s;
            var at = steps.Where(step => CheckpointSchedule.Stage(Arm.A2, step, n) == stage).ToList();
            if (at.Count == 0) throw new DataException($"N = {n} has no export at A2's stage {stage}");
            last[s] = at.Max();
        }
        return last;
    }

    /// <summary>
    /// §7's guard for the run's last export, as <c>score</c> recorded it: both reports must name that file by SHA-256 and
    /// the data by its manifest, decoded at stage 3 on the whole validation split.
    /// </summary>
    private static bool ShippedHaltingOff(string run, long n, int examples, string shortManifest)
    {
        if (!CheckpointSchedule.Guarded(Arm.A2, n, n)) return false;
        string weights = MatrixCommands.WeightsPath(run, n, averaged: false);
        string sha = RunCommands.Sha256(weights);
        CandidateScore Read(bool off)
        {
            string path = MatrixCommands.EvalPath(run, n, averaged: false, off);
            if (!File.Exists(path)) throw new DataException($"{path}: missing; run 'doryn score --run {run}'");
            var r = MatrixCommands.ReadJson(path);
            if (r["arm"]!.GetValue<string>() != "A2" || r["stage"]!.GetValue<int>() != 3 || r["split"]!.GetValue<string>() != "validation"
                || r["halting"]!.GetValue<string>() != (off ? "off" : "on") || r["examples"]!.GetValue<int>() != examples
                || r["data_manifest"]!.GetValue<string>() != shortManifest || r["weights_sha256"]!.GetValue<string>() != sha)
                throw new DataException($"{path}: doesn't describe {weights} decoded with the head {(off ? "off" : "on")} on all {examples} validation examples");
            var accuracy = r["masked"]!["schema_valid_plan_accuracy"]!;
            return new CandidateScore(n, false, off, accuracy["count"]!.GetValue<int>(), accuracy["n"]!.GetValue<int>(), 0, 0);
        }
        return Selection.Guarded(Read(off: false), Read(off: true)).HaltingOff;
    }
}
