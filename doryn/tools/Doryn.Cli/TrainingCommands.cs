using System.Text;
using System.Text.Json.Nodes;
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

    /// <summary><c>baseline</c>: B0, template retrieval (PATHWAY §6), scored by §8's rules on one split.</summary>
    public static int Baseline(Args args, TextWriter o)
    {
        args.Expect(0, 0, "dir", "split", "out", "pass");
        string dir = args.Option("dir", "data");
        var split = HeldSplit(args);
        var (sources, data, manifest) = PinnedData(dir, Pass(args));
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
