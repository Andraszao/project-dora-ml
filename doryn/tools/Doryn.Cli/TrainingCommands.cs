using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Planning;
using Doryn.Training;

namespace Doryn.Cli;

/// <summary>B-11's commands (PATHWAY.md): the T2 data and its manifest.</summary>
public static class TrainingCommands
{
    /// <summary>
    /// <c>data write</c> regenerates the splits and the manifest; <c>data check</c> compares, writing nothing. With
    /// <c>--pass 2</c>, Pass 2's (PATHWAY §12, 2026-12-14): <c>data/pass2/</c>'s sources on top of T2b's.
    /// </summary>
    public static int Data(Args args, TextWriter o)
    {
        args.Expect(1, 1, "dir", "pass");
        string dir = args.Option("dir", "data");
        string mode = args.Positional[0];
        if (mode is not ("write" or "check")) throw new UsageException($"data takes 'write' or 'check', not '{mode}'");
        if (Pass(args) == 2) return DataPass2(dir, mode, o);
        var sources = DataSources.Load(dir);
        var data = new DataGenerator(sources).Generate();
        if (mode == "write")
        {
            var manifest = DataManifest.Write(dir, sources, data);
            Cli.WriteJson(o, manifest["splits"]);
            return 0;
        }
        string expected = DataManifest.Text(DataManifest.Build(sources, data));
        string path = Path.Combine(dir, DataManifest.FileName);
        string actual = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : "";
        if (actual != expected)
        {
            o.WriteLine($"{path}: differs from what the sources regenerate; run 'doryn data write' if the change is meant");
            return 1;
        }
        o.WriteLine($"{path}: the sources regenerate it byte for byte");
        return 0;
    }

    private static int DataPass2(string dir, string mode, TextWriter o)
    {
        var sources = DataSources.LoadPass2(dir, Path.Combine(dir, Pass2Manifest.Directory));
        var set = new DataGenerator(sources).GeneratePass2();
        if (mode == "write")
        {
            var manifest = Pass2Manifest.Write(dir, sources, set);
            Cli.WriteJson(o, manifest["splits"]);
            return 0;
        }
        string expected = DataManifest.Text(Pass2Manifest.Build(sources, set));
        string path = Path.Combine(dir, Pass2Manifest.Directory, DataManifest.FileName);
        string actual = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : "";
        if (actual != expected)
        {
            o.WriteLine($"{path}: differs from what the sources regenerate; run 'doryn data write --pass 2' if the change is meant");
            return 1;
        }
        o.WriteLine($"{path}: the sources regenerate it byte for byte");
        return 0;
    }

    /// <summary>
    /// The data as the committed manifest pins it: regenerated from the sources, and refused unless the manifest they
    /// give equals <c>data_manifest.json</c> byte for byte.
    /// </summary>
    public static (DataSources Sources, DataSet Data, string ManifestText) PinnedData(string dir, int pass = 1)
    {
        if (pass == 2) return PinnedPass2(dir);
        var sources = DataSources.Load(dir);
        var data = new DataGenerator(sources).Generate();
        string expected = DataManifest.Text(DataManifest.Build(sources, data));
        string path = Path.Combine(dir, DataManifest.FileName);
        if (!File.Exists(path) || File.ReadAllText(path, Encoding.UTF8) != expected)
            throw new DataException($"{path} doesn't match what the sources regenerate; run 'doryn data check'");
        return (sources, data, expected);
    }

    /// <summary>
    /// Pass 2's data (PATHWAY §12, 2026-12-14) as <c>data/pass2/data_manifest.json</c> pins it: T2b's and Pass 2's sources
    /// regenerate it byte for byte, or nothing runs. The manifest holds T2b's manifest's hash, so T2b's is checked too.
    /// </summary>
    private static (DataSources Sources, DataSet Data, string ManifestText) PinnedPass2(string dir)
    {
        var sources = DataSources.LoadPass2(dir, Path.Combine(dir, Pass2Manifest.Directory));
        var set = new DataGenerator(sources).GeneratePass2();
        string expected = DataManifest.Text(Pass2Manifest.Build(sources, set));
        string path = Path.Combine(dir, Pass2Manifest.Directory, DataManifest.FileName);
        if (!File.Exists(path) || File.ReadAllText(path, Encoding.UTF8) != expected)
            throw new DataException($"{path} doesn't match what the sources regenerate; run 'doryn data check --pass 2'");
        return (sources, set.Data, expected);
    }

    /// <summary><c>--pass 1|2</c>: T2b's data (the default) or Pass 2's.</summary>
    public static int Pass(Args args) => args.Option("pass", "1") switch
    {
        "1" => 1,
        "2" => 2,
        var p => throw new UsageException($"--pass takes 1 (T2b's data) or 2 (Pass 2's), not '{p}'"),
    };

    /// <summary>
    /// Parses <c>--split</c>. The test split is read once, by T2b's evaluation (PATHWAY §7), so nothing here reads it.
    /// </summary>
    public static Split HeldSplit(Args args)
    {
        string name = args.Option("split", "validation");
        return name switch
        {
            "train" => Split.Train,
            "validation" => Split.Validation,
            "test" => throw new UsageException("the test split is read once, by T2b's evaluation (PATHWAY.md section 7); use train or validation"),
            _ => throw new UsageException($"--split takes train or validation, not '{name}'"),
        };
    }

    /// <summary>
    /// <c>baseline</c>: B0, template retrieval (PATHWAY §6), scored by §8's rules on one split, accuracy by
    /// <c>--reply-rule</c> (Pass 2's by default; the report gives both rules). With
    /// <c>--request-view 1</c>, the register-form B0 (PATHWAY §12, 2026-12-14), which the exam reports beside B0 on
    /// test. <c>--limit n</c> scores a fixed sample (a smoke test; B0 on the whole split takes about a minute).
    /// </summary>
    public static int Baseline(Args args, TextWriter o)
    {
        args.Expect(0, 0, "dir", "split", "out", "pass", "request-view", "limit", "reply-rule");
        string dir = args.Option("dir", "data");
        var split = HeldSplit(args);
        var rule = RunCommands.ParseReplyRule(args);
        int view = args.Int("request-view", RequestView.Raw, RequestView.Raw, RegisterRetrieval.View);
        var (sources, data, manifest) = PinnedData(dir, Pass(args));
        var examples = data.Of(split);
        if (args.Has("limit")) examples = RunCommands.ValidationSample(examples, args.Int("limit", examples.Count, 1, examples.Count));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var scores = B0Scores(sources, data.Train, new PlanScorer(sources, rule), examples, view);
        var report = new JsonObject
        {
            ["arm"] = view == RequestView.Raw ? "B0" : "B0-registers",
            ["request_view"] = view,
            ["split"] = SplitNames.Of(split),
            ["data_manifest"] = DataManifest.ShortHash(manifest),
            ["examples"] = scores.Count,
            ["seconds"] = Math.Round(clock.Elapsed.TotalSeconds, 2, MidpointRounding.AwayFromZero),
            ["metrics"] = PlanScorer.Report(scores),
        };
        string? outPath = args.Option("out");
        if (outPath is not null) Doryn.IO.AtomicFile.Write(outPath, Encoding.UTF8.GetBytes(Doryn.Automation.Json.JsonValues.ToIndented(report) + "\n"));
        Cli.WriteJson(o, report);
        return 0;
    }

    /// <summary>
    /// B0's score on each example, retrieving over <paramref name="train"/>: in request view 0, B0 (PATHWAY §6), which
    /// bar 1 reads; in view 1, the register-form B0 (PATHWAY §12, 2026-12-14), each answer scored in the view it read.
    /// <c>baseline</c> and the exam both score B0 here.
    /// </summary>
    internal static List<ExampleScore> B0Scores(DataSources sources, IReadOnlyList<Example> train, PlanScorer scorer,
                                                IReadOnlyList<Example> examples, int view)
    {
        var generator = new DataGenerator(sources);
        if (view == RequestView.Raw)
        {
            var b0 = new TemplateRetrieval(generator, train);
            return [.. examples.Select(e => scorer.Score(e, b0.Answer(e.Request).Output))];
        }
        if (view != RegisterRetrieval.View) throw new UsageException($"B0 retrieves in request view 0 or {RegisterRetrieval.View}, not {view}");
        var registers = new RegisterRetrieval(generator, train);
        return [.. examples.Select(e =>
        {
            var (_, output, read) = registers.Answer(e.Request);
            return scorer.Score(e, output, read);
        })];
    }
}
