using System.Text;
using System.Text.Json.Nodes;
using Doryn.Training;

namespace Doryn.Cli;

/// <summary>B-11's commands (PATHWAY.md): the T2 data and its manifest.</summary>
public static class TrainingCommands
{
    /// <summary><c>data write</c> regenerates the splits and the manifest; <c>data check</c> compares, writing nothing.</summary>
    public static int Data(Args args, TextWriter o)
    {
        args.Expect(1, 1, "dir");
        string dir = args.Option("dir", "data");
        string mode = args.Positional[0];
        if (mode is not ("write" or "check")) throw new UsageException($"data takes 'write' or 'check', not '{mode}'");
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

    /// <summary>
    /// The data as the committed manifest pins it: regenerated from the sources, and refused unless the manifest they
    /// give equals <c>data_manifest.json</c> byte for byte.
    /// </summary>
    public static (DataSources Sources, DataSet Data, string ManifestText) PinnedData(string dir)
    {
        var sources = DataSources.Load(dir);
        var data = new DataGenerator(sources).Generate();
        string expected = DataManifest.Text(DataManifest.Build(sources, data));
        string path = Path.Combine(dir, DataManifest.FileName);
        if (!File.Exists(path) || File.ReadAllText(path, Encoding.UTF8) != expected)
            throw new DataException($"{path} doesn't match what the sources regenerate; run 'doryn data check'");
        return (sources, data, expected);
    }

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

    /// <summary><c>baseline</c>: B0, template retrieval (PATHWAY §6), scored by §8's rules on one split.</summary>
    public static int Baseline(Args args, TextWriter o)
    {
        args.Expect(0, 0, "dir", "split", "out");
        string dir = args.Option("dir", "data");
        var split = HeldSplit(args);
        var (sources, data, manifest) = PinnedData(dir);
        var generator = new DataGenerator(sources);
        var b0 = new TemplateRetrieval(generator, data.Train);
        var scorer = new PlanScorer(sources);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var scores = data.Of(split).Select(e => scorer.Score(e, b0.Answer(e.Request).Output)).ToList();
        var report = new JsonObject
        {
            ["arm"] = "B0",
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
}
