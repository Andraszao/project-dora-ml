using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Doryn.Automation.Actions;
using Doryn.Model;
using Xunit;

namespace Doryn.Tests;

/// <summary>The brick traits. bricks.sh runs each gate with <c>--filter Brick=…</c>.</summary>
public static class Bricks
{
    public const string Trait = "Brick";
    public const string Scaffold = "0-scaffold";
    public const string Tensor = "1-tensor";
    public const string Model = "2-model";
    public const string Weights = "3-weights";
    public const string Automation = "4-automation";
    public const string Cli = "5-cli";
    public const string Training = "6-training";

    public static readonly string[] All = [Scaffold, Tensor, Model, Weights, Automation, Cli, Training];
}

[Trait(Bricks.Trait, Bricks.Scaffold)]
public class ScaffoldTests
{
    /// <summary>A test outside every gate would never run in bricks.sh; a test in two gates would blur which brick broke.</summary>
    [Fact]
    public void EveryTestClassHasExactlyOneBrickTrait()
    {
        var testClasses = typeof(ScaffoldTests).Assembly.GetTypes()
            .Where(t => t.GetMethods().Any(m => m.GetCustomAttributes<FactAttribute>(inherit: true).Any()))
            .ToList();
        Assert.NotEmpty(testClasses);
        foreach (var type in testClasses)
        {
            var bricks = type.CustomAttributes
                .Where(a => a.AttributeType == typeof(TraitAttribute) && (string?)a.ConstructorArguments[0].Value == Bricks.Trait)
                .Select(a => (string?)a.ConstructorArguments[1].Value)
                .ToList();
            Assert.True(bricks.Count == 1, $"{type.Name} has {bricks.Count} brick traits");
            Assert.Contains(bricks[0], Bricks.All);
        }
    }

    [Fact]
    public void CoreHasNoPackageOrNativeDependencies()
    {
        var core = typeof(Doryn.Tensors.Kernels).Assembly;
        var allowed = new[] { "System", "Microsoft.Win32", "netstandard", "mscorlib" };
        foreach (var reference in core.GetReferencedAssemblies())
            Assert.True(allowed.Any(p => reference.Name!.StartsWith(p, StringComparison.Ordinal)),
                        $"Doryn.Core references {reference.Name}, which isn't part of the .NET runtime");
    }
    /// <summary>The doryn/ folder: the nearest ancestor of the test binaries that holds bricks.sh and Doryn.sln.</summary>
    public static string DorynRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "bricks.sh")) && File.Exists(Path.Combine(dir.FullName, "Doryn.sln"))) return dir.FullName;
        throw new InvalidOperationException("no doryn/ folder above " + AppContext.BaseDirectory);
    }

    /// <summary>
    /// Mined rule "Docs are code" (B-8): figures in the docs that the code defines are recomputed here. bricks.sh's
    /// docs_check does the harness's own (planted bugs, gates). Benchmark figures are measurements and carry their date.
    /// Every pattern must be found at least once, so rewording a doc can't silently retire its check.
    /// </summary>
    [Fact]
    public void DocumentedFiguresMatchTheCode()
    {
        string root = DorynRoot();
        var docs = new Dictionary<string, string>();
        foreach (var f in new[] { "README.md", "SPEC.md", "CLAUDE.md" }) docs[f] = File.ReadAllText(Path.Combine(root, f));
        string repo = Path.Combine(root, "..", "CLAUDE.md");
        if (File.Exists(repo))
        {
            string text = File.ReadAllText(repo);
            int start = text.IndexOf("## 16. doryn/", StringComparison.Ordinal);
            Assert.True(start >= 0, "../CLAUDE.md has no section 16 for doryn/");
            docs["../CLAUDE.md section 16"] = text[start..];
        }
        var figures = new (string Pattern, int Value)[]
        {
            (@"(\d+) (?:registered )?primitives", ActionRegistry.Default().All.Count()),
            (@"MaxThoughtSteps`? \((?:default )?(\d+)\)", new ModelConfig().MaxThoughtSteps),
            (@"[Vv]ocabulary (?:is )?(\d+)", ByteTokenizer.VocabSize),
            (@"(\d[\d,]*)\s+bytes\s+\(`tiny`\)", ModelConfig.Tiny.MaxSeqLen),
            (@"(\d[\d,]*)\s+bytes\s+\(`small`\)", ModelConfig.Small.MaxSeqLen),
        };
        var problems = new List<string>();
        foreach (var (pattern, value) in figures)
        {
            int found = 0;
            foreach (var (doc, text) in docs)
                foreach (Match m in Regex.Matches(text, pattern))
                {
                    found++;
                    int said = int.Parse(m.Groups[1].Value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture);
                    if (said != value) problems.Add($"{doc}: \"{m.Value}\" says {said}; the code says {value}");
                }
            if (found == 0) problems.Add($"no doc states /{pattern}/ any more; reword the check with the doc");
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }
}
