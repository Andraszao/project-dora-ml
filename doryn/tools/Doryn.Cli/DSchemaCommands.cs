using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Routing;
using Doryn.Model;
using Doryn.Training;
using Doryn.Weights;

namespace Doryn.Cli;

/// <summary>
/// D-schema (PATHWAY.md §12, the entries of 2026-12-12 and 2026-12-15), run by build B after Pass 2's selection and
/// before the exam. <c>dschema list</c> names the chosen models for the driver, which decodes each one under the JSON
/// mask with build A and with build B (<c>eval --plans</c>, S2). <c>dschema decide</c> requires the two plan files to
/// be equal byte for byte, decodes every chosen model under both masks, paired, on one thread (S3), applies the three
/// bars over the models that may ship (S4; A2-1 is measured as information, S7 struck), and writes
/// <c>dschema/decision.json</c> once, last (S5). The exam reads the decision through <see cref="ForExam"/> (S6, S9).
/// </summary>
public static class DSchemaCommands
{
    public const string Folder = "dschema";
    public const string DecisionFile = "decision.json";
    /// <summary>The owner's go-ahead for the test read (S9), in the exam's folder, naming the decision by SHA-256.</summary>
    public const string GoFile = "go.json";
    /// <summary>Written by <c>tools/pass2.sh build-dschema</c> into build B's folder: each of S2's files at A and B.</summary>
    public const string GoldenFile = "GOLDEN";
    /// <summary>The files S2 requires equal at A and B: B-19's pinned hashes and the kernels' expected digests.</summary>
    public static readonly string[] GoldenPaths = ["tests/Doryn.Core.Tests/Golden.cs", "src/Doryn.Core/Tensors/KernelProbe.cs"];
    public const string Rule = "PATHWAY.md section 12: 2026-12-12 (D-schema) and 2026-12-15 (as built; S7 struck)";

    public static int Run(Args args, TextWriter o)
    {
        string mode = args.Positional.Count > 0 ? args.Positional[0] : throw new UsageException("dschema takes 'list' or 'decide'");
        switch (mode)
        {
            case "list":
                args.Expect(1, 1, "runs");
                return List(Runs(args), o);
            case "decide":
                args.Expect(1, 1, "runs", "dir", "build-a", "build-b");
                return Decide(args, Runs(args), o);
            default:
                throw new UsageException($"dschema takes 'list' or 'decide', not '{mode}'");
        }
    }

    private static string Runs(Args args) => args.Option("runs") ?? throw new UsageException("dschema needs --runs DIR");

    internal static string Name(JsonObject chosen) =>
        MatrixCommands.RunName(RunCommands.ParseArm(chosen["arm"]!.GetValue<string>()), chosen["seed"]!.GetValue<ulong>());

    /// <summary>Pass 2's sealed choice: the selection must name the pass2 matrix and cover the whole validation split.</summary>
    internal static (JsonObject Selection, string Sha256, List<JsonObject> Chosen) Selection(string runs)
    {
        string path = Path.Combine(runs, MatrixCommands.SelectionFile);
        if (!File.Exists(path)) throw new DataException($"{path}: missing; D-schema decides over a selection ('doryn select --matrix pass2')");
        string sha = RunCommands.Sha256(path);
        var selection = MatrixCommands.ReadJson(path);
        if (selection["matrix"]?.GetValue<string>() != MatrixPlan.Pass2.Name)
            throw new DataException($"{path}: D-schema is Pass 2's (PATHWAY section 12, 2026-12-12); this selection isn't the pass2 matrix's");
        if (selection["limit"] is not null) throw new DataException($"{path}: chosen on a sample of validation (--limit); D-schema needs the whole split");
        return (selection, sha, MatrixCommands.CheckedChoice(runs, path, selection, MatrixPlan.Pass2));
    }

    /// <summary><c>dschema list --runs DIR</c>: one line per chosen model, in order: name, weights file, arm, stage.</summary>
    private static int List(string runs, TextWriter o)
    {
        var (_, _, chosen) = Selection(runs);
        foreach (var c in chosen)
        {
            string file = Path.Combine(runs, c["file"]!.GetValue<string>());
            if (file.Any(char.IsWhiteSpace)) throw new DataException($"{file}: the driver reads this list by words; use a runs path without spaces");
            o.WriteLine($"{Name(c)} {file} {c["arm"]!.GetValue<string>()} {c["stage"]!.GetValue<int>()}");
        }
        return 0;
    }

    /// <summary><c>dschema decide --runs DIR [--dir data] [--build-a DIR] [--build-b DIR]</c>: S2 to S5, once.</summary>
    private static int Decide(Args args, string runs, TextWriter o)
    {
        string folder = Path.Combine(runs, Folder);
        string decisionPath = Path.Combine(folder, DecisionFile);
        if (File.Exists(decisionPath)) throw new DataException($"{decisionPath}: D-schema has decided, and it decides once");
        var (selection, selectionSha, chosen) = Selection(runs);
        var builds = Builds(args.Option("build-a", Path.Combine(runs, "bin")), args.Option("build-b", Path.Combine(runs, "bin-dschema")));
        var plans = chosen.ToDictionary(Name, c => SameDecodes(folder, Name(c), c["sha256"]!.GetValue<string>()));

        var (sources, data, manifest) = TrainingCommands.PinnedData(args.Option("dir", "data"), MatrixPlan.Pass2.DataPass);
        if (selection["data_manifest"]!.GetValue<string>() != DataManifest.ShortHash(manifest))
            throw new DataException($"{Path.Combine(runs, MatrixCommands.SelectionFile)}: chosen on other data");
        var validation = data.Validation;
        foreach (var (name, plan) in plans) CheckPlans(Path.Combine(folder, "a", name + ".json"), plan.Texts, plan.Ids, validation);

        var scorer = new PlanScorer(sources);
        var schema = PlanSchema.AdHoc(ActionRegistry.Default());
        string own = builds["b"]!["doryn_sha256"]!.GetValue<string>();
        var docs = new List<JsonObject>();
        foreach (var c in chosen)
        {
            string name = Name(c);
            string path = Path.Combine(folder, "models", name + ".json");
            if (!File.Exists(path) || MatrixCommands.ReadJson(path) is var done && (done["selection_sha256"]?.GetValue<string>() != selectionSha
                                                                                  || done["plans_sha256"]?.GetValue<string>() != plans[name].Sha256
                                                                                  || done["build_b_doryn_sha256"]?.GetValue<string>() != own))
            {
                o.WriteLine($"{name}: validation under both masks, paired, on one thread");
                var doc = MeasureModel(scorer, validation, Path.Combine(runs, c["file"]!.GetValue<string>()), RunCommands.ParseArm(c["arm"]!.GetValue<string>()),
                                       c["stage"]!.GetValue<int>(), schema, plans[name].Texts);
                doc["chosen"] = c.DeepClone();
                doc["selection_sha256"] = selectionSha;
                doc["plans_sha256"] = plans[name].Sha256;
                doc["build_b_doryn_sha256"] = own;
                RunCommands.WriteJson(path, doc);
            }
            docs.Add(MatrixCommands.ReadJson(path));
        }

        var decision = Assemble(docs, builds, selectionSha, DataManifest.ShortHash(manifest));
        RunCommands.WriteJson(decisionPath, decision);
        o.WriteLine($"D-schema decided: {decision["decode"]!.GetValue<string>()} ({decisionPath})");
        return 0;
    }

    /// <summary>
    /// S1: both builds by commit and by the SHA-256 of <c>doryn.dll</c> and <c>Doryn.Core.dll</c>. Build B must be the
    /// build running this command, at another commit than A, and its <c>GOLDEN</c> file must show S2's files equal at
    /// A and B.
    /// </summary>
    internal static JsonObject Builds(string a, string b)
    {
        var buildA = Build(a);
        var buildB = Build(b);
        if (buildA["commit"]!.GetValue<string>() == buildB["commit"]!.GetValue<string>())
            throw new DataException($"{b}: build B is build A's commit; D-schema runs on the later build that holds it (S1)");
        var own = Build(AppContext.BaseDirectory, commit: false);
        if (own["doryn_sha256"]!.GetValue<string>() != buildB["doryn_sha256"]!.GetValue<string>()
            || own["core_sha256"]!.GetValue<string>() != buildB["core_sha256"]!.GetValue<string>())
            throw new DataException($"{b}: not the build running this command; D-schema runs on build B (S1)");
        buildB["golden"] = Golden(Path.Combine(b, GoldenFile), buildA["commit"]!.GetValue<string>(), buildB["commit"]!.GetValue<string>());
        return new JsonObject { ["a"] = buildA, ["b"] = buildB };
    }

    private static JsonObject Build(string dir, bool commit = true)
    {
        var build = new JsonObject();
        if (commit)
        {
            string path = Path.Combine(dir, "COMMIT");
            if (!File.Exists(path)) throw new DataException($"{path}: missing; each build records its commit ('tools/pass2.sh build', 'build-dschema')");
            string hash = File.ReadAllText(path, Encoding.UTF8).Trim();
            if (hash.Length != 40 || !hash.All(Uri.IsHexDigit)) throw new DataException($"{path}: not a commit hash");
            build["commit"] = hash;
        }
        foreach (var (key, file) in new[] { ("doryn_sha256", "doryn.dll"), ("core_sha256", "Doryn.Core.dll") })
        {
            string path = Path.Combine(dir, file);
            if (!File.Exists(path)) throw new DataException($"{path}: missing");
            build[key] = RunCommands.Sha256(path);
        }
        return build;
    }

    /// <summary>S2's files at A and B, one line each (path, blob at A, blob at B), in <see cref="GoldenPaths"/>' order.</summary>
    internal static JsonObject Golden(string path, string commitA, string commitB)
    {
        if (!File.Exists(path)) throw new DataException($"{path}: missing; 'tools/pass2.sh build-dschema' records S2's files at A and B");
        var lines = File.ReadAllText(path, Encoding.UTF8).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var header = $"A {commitA} B {commitB}";
        if (lines.Length != GoldenPaths.Length + 1 || lines[0] != header)
            throw new DataException($"{path}: must name build A's and build B's commits, then {string.Join(" and ", GoldenPaths)}");
        var golden = new JsonObject();
        for (int i = 0; i < GoldenPaths.Length; i++)
        {
            var words = lines[i + 1].Split(' ');
            if (words.Length != 3 || words[0] != GoldenPaths[i]) throw new DataException($"{path}: line {i + 2} must give {GoldenPaths[i]}'s two blobs");
            if (words[1] != words[2])
                throw new DataException($"{path}: {GoldenPaths[i]} differs between A and B; D-schema needs B to decode as A (S2)");
            golden[GoldenPaths[i]] = words[1];
        }
        return golden;
    }

    /// <summary>
    /// S2: build A's and build B's JSON-mask decodes of one chosen model (<c>dschema/a</c> and <c>dschema/b</c>, written
    /// by <c>eval --plans</c>) must be equal byte for byte, and must decode the chosen file under the JSON mask on
    /// validation. Gives the files' SHA-256 and the decoded texts and ids, in order.
    /// </summary>
    internal static (string Sha256, List<string> Texts, List<string> Ids) SameDecodes(string folder, string name, string weightsSha)
    {
        string a = Path.Combine(folder, "a", name + ".json"), b = Path.Combine(folder, "b", name + ".json");
        foreach (var p in new[] { a, b })
            if (!File.Exists(p)) throw new DataException($"{p}: missing; S2 decodes every chosen model with build A and build B ('eval --plans')");
        byte[] bytesA = File.ReadAllBytes(a), bytesB = File.ReadAllBytes(b);
        if (!bytesA.AsSpan().SequenceEqual(bytesB))
            throw new DataException($"{b}: differs from {a}; build B doesn't decode as build A (S2)");
        var doc = JsonValues.Parse(Encoding.UTF8.GetString(bytesA))!.AsObject();
        if (doc["weights_sha256"]?.GetValue<string>() != weightsSha || doc["mask"]?.GetValue<string>() != DSchema.Json
            || doc["split"]?.GetValue<string>() != SplitNames.Of(Split.Validation))
            throw new DataException($"{a}: isn't the chosen file decoded under the JSON mask on validation");
        var plans = doc["plans"]!.AsArray().Select(p => p!.AsObject()).ToList();
        return (Convert.ToHexString(SHA256.HashData(bytesA)).ToLowerInvariant(),
                [.. plans.Select(p => p["masked"]!.GetValue<string>())], [.. plans.Select(p => p["id"]!.GetValue<string>())]);
    }

    /// <summary>S2's plans cover the whole validation split, in its order.</summary>
    internal static void CheckPlans(string path, IReadOnlyList<string> texts, IReadOnlyList<string> ids, IReadOnlyList<Example> validation)
    {
        if (texts.Count != validation.Count || !ids.SequenceEqual(validation.Select(e => e.Id)))
            throw new DataException($"{path}: doesn't decode the whole validation split in its order");
    }

    /// <summary>
    /// S3 and S4 for one chosen model: both masks, paired, on one thread, the machine's pace before and after, and each
    /// mask's counts and throughput. The JSON-mask texts must be <paramref name="reference"/>'s (S2's plans), so the
    /// timed decode is the decode both builds agreed on.
    /// </summary>
    public static JsonObject MeasureModel(PlanScorer scorer, IReadOnlyList<Example> examples, string path, Arm arm, int stage, PlanSchema schema,
                                            IReadOnlyList<string> reference)
    {
        if (reference.Count != examples.Count) throw new ArgumentException("one reference text per example");
        using var file = WeightFile.OpenMapped(path);
        var model = new RecurrentModel(file.Weights);
        var before = SpeedBudget.Measure();
        var (json, masked, order) = DSchema.PairedDecode(model, arm, stage, examples, schema);
        var after = SpeedBudget.Measure();
        for (int i = 0; i < examples.Count; i++)
            if (json[i].Text != reference[i])
                throw new DataException($"{path}: the paired JSON-mask decode of {examples[i].Id} isn't S2's; the timed decode must be the checked one");
        static JsonObject Pace((double ReferenceMs, double Pace, double SlowFactor, double BudgetMs) p) =>
            new() { ["reference_ms"] = p.ReferenceMs, ["pace"] = p.Pace };
        return new JsonObject
        {
            ["arm"] = TrainingPlan.Name(arm),
            ["stage"] = stage,
            ["ships"] = TrainingPlan.Ships(arm),
            ["weights_sha256"] = RunCommands.Sha256(path),
            ["examples"] = examples.Count,
            ["json_first"] = order.Count(x => x),
            ["schema_first"] = order.Count(x => !x),
            ["pace_before"] = Pace(before),
            ["pace_after"] = Pace(after),
            [DSchema.Json] = Side(scorer, examples, json),
            [DSchema.Schema] = Side(scorer, examples, masked),
        };
    }

    private static JsonObject Side(PlanScorer scorer, IReadOnlyList<Example> examples, IReadOnlyList<GenerationResult> results)
    {
        var scores = PlanEvaluation.Score(scorer, examples, results);
        var throughput = results.Select(PlanEvaluation.Throughput).Order().ToList();
        return new JsonObject
        {
            ["correct"] = scores.Count(s => s.Correct),
            ["valid"] = scores.Count(s => s.Valid),
            ["examples"] = scores.Length,
            // unrounded: the throughput bar compares the medians as measured
            ["throughput"] = new JsonObject
            {
                ["median"] = RunCommands.Median(throughput), ["p10"] = MatrixCommands.Nearest(throughput, 0.1),
                ["p90"] = MatrixCommands.Nearest(throughput, 0.9),
            },
        };
    }

    private static DSchema.Measure MeasureOf(JsonNode side) => new(side["correct"]!.GetValue<int>(), side["valid"]!.GetValue<int>(),
                                                                   side["examples"]!.GetValue<int>(), side["throughput"]!["median"]!.GetValue<double>());

    /// <summary>
    /// S4 and S5: each model's bars, recomputed from its counts, and the decode: the schema mask only if every model that
    /// may ship meets all three. A2-1's bars are reported beside them and decide nothing.
    /// </summary>
    public static JsonObject Assemble(IReadOnlyList<JsonObject> docs, JsonObject builds, string selectionSha, string manifest)
    {
        var models = new JsonObject();
        var decide = new List<(Arm, DSchema.Bars)>();
        foreach (var d in docs)
        {
            var arm = RunCommands.ParseArm(d["arm"]!.GetValue<string>());
            var bars = DSchema.Check(MeasureOf(d[DSchema.Json]!), MeasureOf(d[DSchema.Schema]!));
            decide.Add((arm, bars));
            models[Name(d["chosen"]!.AsObject())] = new JsonObject
            {
                ["arm"] = TrainingPlan.Name(arm),
                ["decides"] = TrainingPlan.Ships(arm),
                ["bars"] = new JsonObject
                {
                    ["accuracy"] = bars.Accuracy, ["validity"] = bars.Validity, ["throughput"] = bars.Throughput, ["all"] = bars.All,
                },
                ["weights_sha256"] = d["weights_sha256"]!.DeepClone(),
                ["plans_sha256"] = d["plans_sha256"]!.DeepClone(),
                ["json_first"] = d["json_first"]!.DeepClone(),
                ["schema_first"] = d["schema_first"]!.DeepClone(),
                ["pace_before"] = d["pace_before"]!.DeepClone(),
                ["pace_after"] = d["pace_after"]!.DeepClone(),
                [DSchema.Json] = d[DSchema.Json]!.DeepClone(),
                [DSchema.Schema] = d[DSchema.Schema]!.DeepClone(),
            };
        }
        return new JsonObject
        {
            ["rule"] = Rule,
            ["decode"] = DSchema.Decide(decide),
            ["decided_by"] = new JsonArray([.. MatrixPlan.Pass2.Arms.Where(TrainingPlan.Ships).Select(a => (JsonNode)TrainingPlan.Name(a))]),
            ["selection_sha256"] = selectionSha,
            ["data_manifest"] = manifest,
            ["builds"] = builds.DeepClone(),
            ["models"] = models,
        };
    }

    /// <summary>
    /// What Pass 2's exam needs from D-schema (S6, S9): the decision, made on the selection the exam seals and by the
    /// build the exam runs on, and the owner's go-ahead naming that decision by SHA-256. Gives the decode, the
    /// decision's SHA-256 and both commits, which the exam records.
    /// </summary>
    internal static JsonObject ForExam(string runs, string seal)
    {
        string path = Path.Combine(runs, Folder, DecisionFile);
        if (!File.Exists(path))
            throw new DataException($"{path}: missing; D-schema decides the exam's decode before the test split is read (PATHWAY section 12, 2026-12-15)");
        string sha = RunCommands.Sha256(path);
        var decision = MatrixCommands.ReadJson(path);
        if (decision["selection_sha256"]?.GetValue<string>() != seal) throw new DataException($"{path}: decided on another selection");
        var own = Build(AppContext.BaseDirectory, commit: false);
        var b = decision["builds"]?["b"];
        if (b?["doryn_sha256"]?.GetValue<string>() != own["doryn_sha256"]!.GetValue<string>()
            || b?["core_sha256"]?.GetValue<string>() != own["core_sha256"]!.GetValue<string>())
            throw new DataException($"{path}: decided by another build; the exam runs on build B, which D-schema ran on (S6)");
        string decode = decision["decode"]?.GetValue<string>() ?? "";
        if (decode is not (DSchema.Json or DSchema.Schema)) throw new DataException($"{path}: decides no decode");
        string go = Path.Combine(runs, MatrixCommands.ExamDirectory, GoFile);
        if (!File.Exists(go))
            throw new DataException($"{go}: missing; the exam reads the test split only after the owner's go-ahead names the decision (S9)");
        if (MatrixCommands.ReadJson(go)["decision_sha256"]?.GetValue<string>() != sha)
            throw new DataException($"{go}: names another decision than {path}");
        return new JsonObject
        {
            ["decode"] = decode,
            ["decision_sha256"] = sha,
            ["build_a_commit"] = decision["builds"]!["a"]!["commit"]!.DeepClone(),
            ["build_b_commit"] = b!["commit"]!.DeepClone(),
        };
    }
}
