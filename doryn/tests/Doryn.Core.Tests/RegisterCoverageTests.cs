using System.Text.RegularExpressions;
using Doryn.Automation.Planning;
using Doryn.Training;
using Xunit;

namespace Doryn.Tests;

/// <summary>
/// PATHWAY_NEXT §7 item 5: the C# extractor reproduces the prototype's counts on T2b's data (train and validation;
/// never test), results/post-t2b/registers/*-coverage.json, before any new data is generated.
/// </summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class RegisterCoverageTests(DatasetFixture f) : IClassFixture<DatasetFixture>
{
    private static readonly HashSet<string> ListSlots = ["parts", "numbers"];
    private static readonly HashSet<string> TransformSlots = ["sep", "sep2"];

    /// <summary>extract.py's main, in C#: what each count means is the prototype's, line for line.</summary>
    internal static Dictionary<string, string> Coverage(IEnumerable<Example> examples, bool paths)
    {
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        void Add(string key, int by = 1) => counts[key] = counts.GetValueOrDefault(key) + by;
        var slots = new SortedDictionary<string, (int Covered, int All)>(StringComparer.Ordinal);
        foreach (var e in examples)
        {
            var regs = RegisterExtractor.Extract(e.Request, paths, RegisterExtractor.MaxRegisters);
            Add("category/" + e.Category);
            Add("registers/" + regs.Count);
            if (e.Request.Contains('$')) Add("requests_with_dollar");
            if (RegisterExtractor.Extract(e.Request, paths, int.MaxValue).Count > RegisterExtractor.MaxRegisters) Add("requests_over_16");
            if (e.Category != Category.P)
            {
                foreach (var r in regs) Add($"spurious/{e.Category}/{Name(r.Type)}");
                continue;
            }
            var spans = regs.Select(r => (r.Start, r.Start + r.Length)).ToHashSet();
            var used = new HashSet<(int, int)>();
            bool leftCopy = false, leftTransform = false;
            foreach (var v in e.Values)
            {
                int a = v.Start, b = v.Start + v.Length;
                var (covered, all) = slots.GetValueOrDefault(v.Slot);
                if (TransformSlots.Contains(v.Slot))
                {
                    slots[v.Slot] = (covered, all + 1);
                    leftTransform = true;
                    continue;
                }
                bool ok;
                if (ListSlots.Contains(v.Slot))
                {
                    var items = regs.Where(r => a <= r.Start && r.Start + r.Length <= b).Select(r => (r.Start, r.Start + r.Length)).ToList();
                    ok = items.Count == Regex.Split(v.Text, ", | and ").Length;
                    used.UnionWith(items);
                }
                else
                {
                    ok = spans.Contains((a, b));
                    if (ok) used.Add((a, b));
                }
                slots[v.Slot] = (covered + (ok ? 1 : 0), all + 1);
                if (!ok) leftCopy = true;
            }
            foreach (var r in regs)
                if (!used.Contains((r.Start, r.Start + r.Length))) Add($"spurious/P/{Name(r.Type)}");
            Add(!leftCopy && !leftTransform ? "P/every_literal_a_register" : !leftCopy ? "P/only_closed_set_transforms_left" : "P/a_free_copy_left");
        }
        var result = counts.ToDictionary(kv => kv.Key, kv => kv.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var (slot, (covered, all)) in slots) result["slot/" + slot] = $"{covered}/{all}";
        return result;
    }

    private static string Name(RegisterType t) => t.ToString().ToLowerInvariant();

    /// <summary>A prototype JSON file's counts (in <paramref name="directory"/>), in <see cref="Coverage"/>'s keys.</summary>
    internal static Dictionary<string, string> Prototype(string directory, string file)
    {
        var o = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(directory, file)))!.AsObject();
        var d = new Dictionary<string, string>();
        foreach (var (k, v) in o["categories"]!.AsObject()) d["category/" + k] = v!.ToJsonString();
        foreach (var (k, v) in o["P_requests"]!.AsObject()) d["P/" + k] = v!.ToJsonString();
        foreach (var (k, v) in o["slots"]!.AsObject()) d["slot/" + k] = v!.GetValue<string>();
        foreach (var (k, v) in o["registers_per_request"]!.AsObject()) d["registers/" + k] = v!.ToJsonString();
        foreach (var (k, v) in o["spurious"]!.AsObject()) d["spurious/" + k] = v!.ToJsonString();
        foreach (string k in new[] { "requests_with_dollar", "requests_over_16" })
            if (o[k]!.GetValue<int>() > 0) d[k] = o[k]!.ToJsonString();
        return d;
    }

    [Theory]
    [InlineData("train", true, "train-coverage.json")]
    [InlineData("validation", true, "validation-coverage.json")]
    [InlineData("validation", false, "validation-coverage-no-paths.json")]
    public void TheExtractorReproducesThePrototypesCountsOnT2bsData(string split, bool paths, string file)
    {
        var examples = split == "train" ? f.Data.Train : f.Data.Validation;
        var expected = Prototype(Path.Combine("results", "post-t2b", "registers"), file);
        var actual = Coverage(examples, paths);
        Assert.Equal(expected.OrderBy(kv => kv.Key, StringComparer.Ordinal), actual.OrderBy(kv => kv.Key, StringComparer.Ordinal));
    }
}
