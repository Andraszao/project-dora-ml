using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Json;
using Doryn.IO;

namespace Doryn.Training;

/// <summary>
/// <c>data/data_manifest.json</c> (PATHWAY §3.1): the generator's version and seed, each source's licence, SHA-256 and
/// size, each split's counts, SHA-256 and size, the pool shares, what generation redrew, and the audit's counts. Gate 6
/// regenerates everything from the sources and requires the same text, byte for byte.
/// </summary>
public static class DataManifest
{
    public const string FileName = "data_manifest.json";
    public const string GeneratedDirectory = "generated";

    public static string Sha256(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>The audit of §3.5 on finished splits: requests at n = 4, values whole.</summary>
    public static (SplitAudit Requests, SplitAudit Values) Audit(DataSet data)
    {
        static List<AuditItem> Requests(IEnumerable<Example> s) => s.Select(e => new AuditItem(e.Id, e.Request)).ToList();
        static List<AuditItem> Values(IEnumerable<Example> s) =>
            s.SelectMany(e => e.AuditedValues.Select((v, i) => new AuditItem($"{e.Id}#{i}", v.Text))).ToList();
        return (OverlapAudit.Splits(Requests(data.Train), Requests(data.Validation), Requests(data.Test), OverlapAudit.RequestN),
                OverlapAudit.Splits(Values(data.Train), Values(data.Validation), Values(data.Test), OverlapAudit.WholeText));
    }

    public static JsonObject Build(DataSources sources, DataSet data)
    {
        var (requests, values) = Audit(data);
        var splits = new JsonObject();
        foreach (var split in SplitNames.All)
        {
            var examples = data.Of(split);
            byte[] bytes = DataSet.Serialize(examples);
            splits[SplitNames.Of(split)] = new JsonObject
            {
                ["path"] = $"data/{GeneratedDirectory}/{SplitNames.Of(split)}.jsonl",
                ["examples"] = examples.Count,
                ["categories"] = new JsonObject
                {
                    ["P"] = examples.Count(e => e.Category == Category.P),
                    ["U"] = examples.Count(e => e.Category == Category.U),
                    ["O"] = examples.Count(e => e.Category == Category.O),
                },
                ["indirect_p"] = examples.Count(e => e.Category == Category.P && e.Indirect),
                ["chains"] = examples.Count(e => e.Category == Category.P && e.Cues.Count > 1),
                ["redrawn_for_overlap"] = data.RedrawnForOverlap[split],
                ["redrawn_other"] = data.RedrawnOther[split],
                ["sha256"] = Sha256(bytes),
                ["bytes"] = bytes.Length,
            };
        }
        JsonObject Report(SplitAudit a, string n) => new()
        {
            ["n"] = n,
            ["validation_vs_train"] = a.ValidationVsTrain.Overlaps.Count,
            ["test_vs_train"] = a.TestVsTrain.Overlaps.Count,
            ["test_vs_validation"] = a.TestVsValidation.Overlaps.Count,
            ["items"] = new JsonObject
            {
                ["train"] = a.ValidationVsTrain.SeenItems, ["validation"] = a.ValidationVsTrain.HeldItems, ["test"] = a.TestVsTrain.HeldItems,
            },
        };
        return new JsonObject
        {
            ["format"] = 1,
            ["pre_registration"] = "PATHWAY.md sections 3, 4 and 12",
            ["generator"] = new JsonObject { ["version"] = DataGenerator.Version, ["seed"] = DataGenerator.Seed },
            ["sources"] = new JsonArray(sources.Files.Select(f => (JsonNode?)new JsonObject
            {
                ["path"] = f.Path, ["licence"] = f.Licence, ["may_train_shipped_model"] = DataSources.AllowedLicences.Contains(f.Licence),
                ["sha256"] = f.Sha256, ["bytes"] = f.Bytes.Length,
            }).ToArray()),
            ["splits"] = splits,
            ["pools"] = new JsonObject(data.Pools.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv =>
                KeyValuePair.Create(kv.Key, (JsonNode?)new JsonObject
                {
                    ["train"] = kv.Value.Train.Length, ["validation"] = kv.Value.Validation.Length, ["test"] = kv.Value.Test.Length,
                }))),
            ["audit"] = new JsonObject { ["requests"] = Report(requests, "4"), ["values"] = Report(values, "whole") },
        };
    }

    public static string Text(JsonObject manifest) => JsonValues.ToIndented(manifest) + "\n";

    /// <summary>Writes the three splits and the manifest through <see cref="AtomicFile"/>. Refuses data whose audit isn't zero.</summary>
    public static JsonObject Write(string dataDirectory, DataSources sources, DataSet data)
    {
        var manifest = Build(sources, data);
        var audit = (JsonObject)manifest["audit"]!;
        foreach (var report in new[] { (JsonObject)audit["requests"]!, (JsonObject)audit["values"]! })
            if (report["validation_vs_train"]!.GetValue<int>() + report["test_vs_train"]!.GetValue<int>() + report["test_vs_validation"]!.GetValue<int>() != 0)
                throw new DataException("the leakage audit is not zero; nothing was written");
        foreach (var split in SplitNames.All)
            AtomicFile.Write(Path.Combine(dataDirectory, GeneratedDirectory, SplitNames.Of(split) + ".jsonl"), DataSet.Serialize(data.Of(split)));
        AtomicFile.Write(Path.Combine(dataDirectory, FileName), Encoding.UTF8.GetBytes(Text(manifest)));
        return manifest;
    }

    /// <summary>The first 16 hex digits of the manifest's SHA-256: what a trained model's provenance records (§5).</summary>
    public static string ShortHash(string manifestText) => Sha256(Encoding.UTF8.GetBytes(manifestText))[..16];
}
