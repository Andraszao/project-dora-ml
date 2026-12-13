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
/// </summary>
public static class ProbeCommands
{
    public const string ProbeDirectory = "probe";
    public const string ReportFile = "report.json";

    public static int ProbeA2(Args args, TextWriter o)
    {
        args.Expect(0, 0, "runs", "dir", "threads", "limit", "out");
        string runs = args.Option("runs") ?? throw new UsageException("probe-a2 needs --runs DIR");
        string exam = Path.Combine(runs, MatrixCommands.ExamDirectory, MatrixCommands.ExamReport);
        if (!File.Exists(exam))
            throw new DataException($"{exam} doesn't exist: probe-a2 runs only after the exam has reported (PATHWAY §12)");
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
