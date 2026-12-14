using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Json;
using Doryn.IO;
using Doryn.Tensors;

namespace Doryn.Training;

/// <summary>Pass 2's three splits (<see cref="Data"/>), T2b's in memory (<see cref="T2b"/>), and the new families' training share.</summary>
public sealed record Pass2Set(DataSet Data, DataSet T2b, IReadOnlyList<Example> NewTrain);

/// <summary>
/// Pass 2's data (PATHWAY §12, 2026-12-14): T2b's training split byte for byte, the 29 new families' training share, and
/// fresh validation and test splits of all 90 families, drawn from the <c>p2.</c> pools with streams keyed
/// <c>p2/&lt;split&gt;/&lt;family&gt;</c>, so that no stream repeats one of T2b's.
/// </summary>
public sealed partial class DataGenerator
{
    /// <summary>Pass 2's generator version: T2b's (<see cref="Version"/>) with the entry of 2026-12-14.</summary>
    public const int Pass2Version = 2;

    /// <summary>Pass 2's example ids start with it, so none equals one of T2b's.</summary>
    public const string Pass2IdPrefix = "p2/";

    /// <summary>The new families' training quotas: a reversed chain as a P family, conflict 240 (10% of T2b's 2,400 U), K 3 × 80.</summary>
    public const int ConflictTrain = 240, TwoTrain = 80;

    /// <summary>Pass 2's held quotas: P and K 20, plain U 36 (with conflict's 60, U's 600), O 40.</summary>
    public const int UHeldPass2 = 36, ConflictHeld = 60, OHeldPass2 = 40;

    /// <summary>⌊0.4 q + 0.5⌋ of a held family's q instances are indirect (8 of 20, 14 of 36, 24 of 60).</summary>
    public static int IndirectCount(int quota) => (4 * quota + 5) / 10;

    /// <summary>A family's Pass 2 quota: training is the new families' share only (T2b's training split is kept).</summary>
    public static int Pass2Quota(Family f, Split s) => s == Split.Train
        ? f.Form switch { "reversed" => PTrain, "conflict" => ConflictTrain, "two" => TwoTrain, _ => 0 }
        : f.Category switch
        {
            Category.P or Category.K => Held,
            Category.U => f.Form == "conflict" ? ConflictHeld : UHeldPass2,
            _ => OHeldPass2,
        };

    /// <summary>
    /// Pass 2's splits. Training is T2b's training split, unchanged, then the new families' share. Validation and test
    /// draw every family from the <c>p2.</c> pools' held shares, and a held candidate that shares a request 4-gram or a
    /// value with an earlier split (T2b's three, Pass 2's training split, and for test Pass 2's validation) is redrawn.
    /// </summary>
    public Pass2Set GeneratePass2()
    {
        if (!_src.IsPass2) throw new DataException("Pass 2's data needs Pass 2's sources (DataSources.LoadPass2)");
        var t2b = Generate();
        static bool Fresh(string pool) => pool.StartsWith(DataSources.Pass2Prefix, StringComparison.Ordinal);
        var pools = _src.Fragments.Where(kv => Fresh(kv.Key)).Select(kv => (kv.Key, kv.Value.Count))
                        .Concat(_src.Values.Where(kv => Fresh(kv.Key)).Select(kv => (kv.Key, kv.Value.Count)));
        var shares = Partition(pools, Seed);
        var seenGrams = new HashSet<string>(StringComparer.Ordinal);
        var seenValues = new HashSet<string>(StringComparer.Ordinal);
        void See(IEnumerable<Example> examples)
        {
            foreach (var e in examples)
            {
                seenGrams.UnionWith(OverlapAudit.Grams(e.Request, OverlapAudit.RequestN));
                foreach (var v in e.AuditedValues) seenValues.Add(ValueKey(v.Text));
            }
        }
        See(t2b.Train);
        See(t2b.Validation);
        See(t2b.Test);

        var redrawnOverlap = new Dictionary<Split, int>();
        var redrawnOther = new Dictionary<Split, int>();
        List<Example> Fill(Split split, IEnumerable<Family> families, HashSet<string> requests)
        {
            var examples = new List<Example>();
            int overlap = 0, other = 0;
            foreach (var family in families)
            {
                var rng = new SplitMix64(Seed ^ DataSources.Fnv1a64($"{Pass2IdPrefix}{SplitNames.Of(split)}/{family.Id}"));
                int quota = Pass2Quota(family, split);
                for (int i = 0; i < quota; i++)
                {
                    Example? accepted = null;
                    int tooLong = 0, repeated = 0, overlapping = 0;
                    for (int attempt = 0; attempt < MaxDraws && accepted is null; attempt++)
                    {
                        var candidate = Draw(family, split, i, rng, shares, pass2: true, quota);
                        if (candidate is null || !requests.Add(candidate.Request))
                        {
                            if (candidate is null) tooLong++; else repeated++;
                            other++;
                            continue;
                        }
                        if (split != Split.Train && Overlaps(candidate, seenGrams, seenValues))
                        {
                            requests.Remove(candidate.Request);
                            overlap++;
                            overlapping++;
                            continue;
                        }
                        accepted = candidate;
                    }
                    if (accepted is null)
                        throw new DataException($"family {family.Id}: Pass 2 {SplitNames.Of(split)} instance {i} not filled in {MaxDraws} draws " +
                                                $"({tooLong} over a size cap, {repeated} repeated, {overlapping} overlapping an earlier split)");
                    examples.Add(Teach(accepted, family));
                }
            }
            redrawnOverlap[split] = overlap;
            redrawnOther[split] = other;
            return examples;
        }

        var newTrain = Fill(Split.Train, _src.Families.Where(f => !f.IsT2b), new HashSet<string>(t2b.Train.Select(e => e.Request), StringComparer.Ordinal));
        See(newTrain);
        var validation = Fill(Split.Validation, _src.Families, new HashSet<string>(StringComparer.Ordinal));
        See(validation);
        var test = Fill(Split.Test, _src.Families, new HashSet<string>(StringComparer.Ordinal));
        var data = new DataSet([.. t2b.Train, .. newTrain], validation, test, shares, redrawnOverlap, redrawnOther);
        return new Pass2Set(data, t2b, newTrain);
    }

    /// <summary>A conflict (U) or K candidate: two parts, each a role and a cue; the gold is the family's reply.</summary>
    private Example? DrawParts(Family family, Split split, int index, SplitMix64 rng, IReadOnlyDictionary<string, PoolShare> shares, int quota)
    {
        var d = new Drawer(_src, shares, split, rng, DataSources.Pass2Prefix);
        var rb = new RequestBuilder();
        bool conflict = family.Form == "conflict";
        bool indirect = split == Split.Train ? rng.NextFloat() < TrainIndirect : index < IndirectCount(quota);
        int chosen = indirect ? rng.NextInt(family.Parts.Count) : -1;
        var pairs = family.Parts[0].Roles.SelectMany(a => family.Parts[1].Roles.Where(b => b != a).Select(b => (a, b))).ToList();
        var (first, second) = pairs[rng.NextInt(pairs.Count)];
        var picked = new[] { first, second }.Select((name, i) =>
        {
            var role = _src.Roles[name];
            var pool = role.Cues.Select((c, k) => (c, k)).Where(x => x.c.Indirect == (i == chosen)).ToList();
            var (cue, k) = pool[rng.NextInt(pool.Count)];
            return (Role: role, Part: family.Parts[i], Cue: cue, Index: k);
        }).ToList();
        string layout = d.Fragment(conflict ? "layouts.conflict" : "layouts.two");
        RenderParts(layout, rb, d, picked.Select(p => (p.Part, p.Cue)).ToList(), conflict);
        var cues = picked.Select(p => new StepCue(p.Role.Name, p.Index, p.Cue.TracePhrase)).ToList();
        string trace = $"{(conflict ? "conflict" : "two requests")}: {first}, {second}";
        string reply = conflict ? family.Reply! : DataSources.FillReply(family.Reply!, _src.PartNames[first], _src.PartNames[second]);
        string output = JsonValues.ToCompact(new JsonObject { ["kind"] = "reply", ["text"] = reply });

        string request = rb.Text;
        if (Encoding.UTF8.GetByteCount(request) > MaxRequestBytes) return null;
        DataSources.CheckAscii($"family {family.Id}", request);
        if (trace.Length > MaxTraceLineBytes) throw new DataException($"family {family.Id}: the trace is longer than {MaxTraceLineBytes} bytes");
        if (output.Length >= MaxOutputBytes) return null;
        if (SequenceTokens(request, trace, output) > MaxSequenceTokens) return null;
        return new Example
        {
            Id = $"{Pass2IdPrefix}{SplitNames.Of(split)}/{family.Id}/{index + 1:D4}", Split = split, Category = family.Category, Family = family.Id,
            Indirect = indirect, Request = request, Trace = trace, Output = output, Values = rb.Spans.ToList(), Cues = cues, Form = family.Form,
        };
    }

    /// <summary>
    /// A conflict layout ({C1:full|bare|ana}, {JOIN}, {C2}: the second cue's object is an anaphor of the one value) or a
    /// K layout ({K1:full|bare}, {JOIN}, {K2:full|bare}: each part writes its own object and value). {open}, {close},
    /// {objp} and {val} as in <see cref="RenderLayout"/>.
    /// </summary>
    private static void RenderParts(string layout, RequestBuilder rb, Drawer d, IReadOnlyList<(FamilyPart Part, Cue Cue)> parts, bool conflict)
    {
        string obj = parts[0].Part.Obj;
        string objp = conflict ? d.Fragment(ObjPhrasePool[obj]) : "";
        int at = 0;
        while (at < layout.Length)
        {
            int open = layout.IndexOf('{', at);
            if (open < 0) { rb.Lit(layout[at..]); break; }
            if (open > at) rb.Lit(layout[at..open]);
            int close = layout.IndexOf('}', open);
            string marker = layout[(open + 1)..close];
            at = close + 1;
            switch (marker)
            {
                case "open":
                    if (d.Chance(OpenerChance)) rb.Lit(d.Fragment("openers") + " ");
                    break;
                case "close":
                    if (d.Chance(CloserChance)) rb.Lit(d.Fragment("closers"));
                    break;
                case "objp" when conflict: rb.Lit(objp); break;
                case "val" when conflict: d.Write(rb, obj); break;
                case "JOIN": rb.Lit(d.Fragment(conflict ? "joiners.conflict" : "joiners.two")); break;
                case "C1:full" when conflict: RenderCue(parts[0].Cue, Empty, rb, d, () => { rb.Lit(objp + " "); d.Write(rb, obj); }); break;
                case "C1:bare" when conflict: RenderCue(parts[0].Cue, Empty, rb, d, () => d.Write(rb, obj)); break;
                case "C1:ana" when conflict: RenderCue(parts[0].Cue, Empty, rb, d, () => rb.Lit(d.Fragment("anaphors.value"))); break;
                case "C2" when conflict: RenderCue(parts[1].Cue, Empty, rb, d, () => rb.Lit(d.Fragment("anaphors.value"))); break;
                case "K1:full" or "K1:bare" or "K2:full" or "K2:bare" when !conflict:
                {
                    var (part, cue) = parts[marker[1] - '1'];
                    bool full = marker.EndsWith(":full", StringComparison.Ordinal);
                    RenderCue(cue, Empty, rb, d, () =>
                    {
                        if (full) rb.Lit(d.Fragment(ObjPhrasePool[part.Obj]) + " ");
                        d.Write(rb, part.Obj);
                    });
                    break;
                }
                default: throw new DataException($"layout '{layout}': unknown marker {{{marker}}}");
            }
        }
    }
}

/// <summary>
/// <c>data/pass2/data_manifest.json</c> (PATHWAY §12, 2026-12-14): the generator's version and seed, T2b's manifest it
/// builds on, Pass 2's sources, each split's counts (by category, form, indirect tag and P's steps), SHA-256 and size,
/// the pool shares, what generation redrew, the audit and the giveaway-word counts. Counts only: no gram, id or text of
/// any split is written, so nothing of T2b's or Pass 2's test split is read through it.
/// </summary>
public static class Pass2Manifest
{
    public const string Directory = "pass2";

    /// <summary>The single-word giveaways counted per U, conflict, K and O family (PATHWAY §12, 2026-12-14, a report).</summary>
    public static readonly string[] GiveawayWords = ["or", "which", "maybe"];

    public static string SplitPath(Split s) => $"data/{DataManifest.GeneratedDirectory}/{Directory}/{SplitNames.Of(s)}.jsonl";

    /// <summary>
    /// The audit: gated, each Pass 2 held split against Pass 2's training split (which holds T2b's), test against
    /// validation, and each held split against T2b's validation and test; reported, the new families' training share
    /// against T2b's retired held splits.
    /// </summary>
    public static JsonObject Audit(Pass2Set set)
    {
        static List<AuditItem> Requests(IEnumerable<Example> s) => s.Select(e => new AuditItem(e.Id, e.Request)).ToList();
        static List<AuditItem> Values(IEnumerable<Example> s) =>
            s.SelectMany(e => e.AuditedValues.Select((v, i) => new AuditItem($"{e.Id}#{i}", v.Text))).ToList();
        JsonObject Report(Func<IEnumerable<Example>, List<AuditItem>> items, int n)
        {
            var (train, validation, test) = (items(set.Data.Train), items(set.Data.Validation), items(set.Data.Test));
            var (t2bValidation, t2bTest, newTrain) = (items(set.T2b.Validation), items(set.T2b.Test), items(set.NewTrain));
            int Count(string a, List<AuditItem> held, string b, List<AuditItem> seen) => OverlapAudit.Compare(a, held, b, seen, n).Overlaps.Count;
            return new JsonObject
            {
                ["n"] = n == OverlapAudit.WholeText ? "whole" : n.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["gated"] = new JsonObject
                {
                    ["validation_vs_train"] = Count("validation", validation, "train", train),
                    ["test_vs_train"] = Count("test", test, "train", train),
                    ["test_vs_validation"] = Count("test", test, "validation", validation),
                    ["validation_vs_t2b_validation"] = Count("validation", validation, "t2b validation", t2bValidation),
                    ["validation_vs_t2b_test"] = Count("validation", validation, "t2b test", t2bTest),
                    ["test_vs_t2b_validation"] = Count("test", test, "t2b validation", t2bValidation),
                    ["test_vs_t2b_test"] = Count("test", test, "t2b test", t2bTest),
                },
                ["reported"] = new JsonObject
                {
                    ["new_train_vs_t2b_validation"] = Count("t2b validation", t2bValidation, "new train", newTrain),
                    ["new_train_vs_t2b_test"] = Count("t2b test", t2bTest, "new train", newTrain),
                },
            };
        }
        return new JsonObject { ["requests"] = Report(Requests, OverlapAudit.RequestN), ["values"] = Report(Values, OverlapAudit.WholeText) };
    }

    /// <summary>Per U, conflict, K and O family, the requests holding one of <see cref="GiveawayWords"/> as a token.</summary>
    public static JsonObject Giveaways(IEnumerable<Example> examples) =>
        new(examples.Where(e => e.Category != Category.P).GroupBy(e => e.Family).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => KeyValuePair.Create(g.Key, (JsonNode?)g.Count(e => OverlapAudit.Tokens(e.Request).Any(GiveawayWords.Contains)))));

    private static JsonObject Counts(IReadOnlyList<Example> examples, Func<Example, string> key, IEnumerable<string> keys) =>
        new(keys.Select(k => KeyValuePair.Create(k, (JsonNode?)examples.Count(e => key(e) == k))));

    public static JsonObject Build(DataSources sources, Pass2Set set)
    {
        if (!sources.IsPass2) throw new DataException("Pass 2's manifest needs Pass 2's sources");
        string t2bManifest = DataManifest.Text(DataManifest.Build(sources.Base!, set.T2b));
        byte[] t2bTrain = DataSet.Serialize(set.T2b.Train);
        var categories = Enum.GetValues<Category>().Select(c => c.ToString()).ToList();
        var splits = new JsonObject();
        foreach (var split in SplitNames.All)
        {
            var examples = set.Data.Of(split);
            byte[] bytes = DataSet.Serialize(examples);
            var p = examples.Where(e => e.Category == Category.P).ToList();
            splits[SplitNames.Of(split)] = new JsonObject
            {
                ["path"] = SplitPath(split),
                ["examples"] = examples.Count,
                ["from_t2b"] = split == Split.Train ? set.T2b.Train.Count : 0,
                ["categories"] = Counts(examples, e => e.Category.ToString(), categories),
                ["forms"] = Counts(examples, e => e.Form ?? "plain", ["plain", "reversed", "conflict", "two"]),
                ["indirect"] = Counts(examples.Where(e => e.Indirect).ToList(), e => e.Category.ToString(), categories),
                ["p_steps"] = Counts(p, e => e.Cues.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), ["1", "2", "3"]),
                ["redrawn_for_overlap"] = set.Data.RedrawnForOverlap[split],
                ["redrawn_other"] = set.Data.RedrawnOther[split],
                ["sha256"] = DataManifest.Sha256(bytes),
                ["bytes"] = bytes.Length,
            };
        }
        return new JsonObject
        {
            ["format"] = 1,
            ["pre_registration"] = "PATHWAY.md section 12, the entry of 2026-12-14",
            ["generator"] = new JsonObject
            {
                ["version"] = DataGenerator.Pass2Version, ["seed"] = DataGenerator.Seed, ["streams"] = "p2/<split>/<family>",
            },
            ["base"] = new JsonObject
            {
                ["manifest"] = $"data/{DataManifest.FileName}", ["sha256"] = DataManifest.Sha256(Encoding.UTF8.GetBytes(t2bManifest)),
                ["train_examples"] = set.T2b.Train.Count, ["train_sha256"] = DataManifest.Sha256(t2bTrain),
            },
            ["sources"] = new JsonArray(sources.Files.Select(f => (JsonNode?)new JsonObject
            {
                ["path"] = f.Path, ["licence"] = f.Licence, ["may_train_shipped_model"] = DataSources.AllowedLicences.Contains(f.Licence),
                ["sha256"] = f.Sha256, ["bytes"] = f.Bytes.Length,
            }).ToArray()),
            ["splits"] = splits,
            ["pools"] = new JsonObject(set.Data.Pools.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv =>
                KeyValuePair.Create(kv.Key, (JsonNode?)new JsonObject
                {
                    ["train"] = kv.Value.Train.Length, ["validation"] = kv.Value.Validation.Length, ["test"] = kv.Value.Test.Length,
                }))),
            ["audit"] = Audit(set),
            ["giveaway_words"] = new JsonObject
            {
                ["words"] = new JsonArray(GiveawayWords.Select(w => (JsonNode?)w).ToArray()),
                ["train"] = Giveaways(set.Data.Train), ["validation"] = Giveaways(set.Data.Validation), ["test"] = Giveaways(set.Data.Test),
            },
        };
    }

    /// <summary>The gated audit's total: zero, or nothing is written.</summary>
    public static int GatedOverlaps(JsonObject manifest) =>
        new[] { "requests", "values" }.Sum(k => ((JsonObject)manifest["audit"]![k]!["gated"]!).Sum(kv => kv.Value!.GetValue<int>()));

    /// <summary>
    /// Writes Pass 2's three splits and its manifest through <see cref="AtomicFile"/>. Refuses data whose gated audit
    /// isn't zero, and a T2b manifest the regenerated T2b data doesn't give byte for byte.
    /// </summary>
    public static JsonObject Write(string dataDirectory, DataSources sources, Pass2Set set)
    {
        string committed = File.ReadAllText(Path.Combine(dataDirectory, DataManifest.FileName), Encoding.UTF8);
        if (committed != DataManifest.Text(DataManifest.Build(sources.Base!, set.T2b)))
            throw new DataException($"{dataDirectory}/{DataManifest.FileName}: T2b's sources don't regenerate it; nothing was written");
        var manifest = Build(sources, set);
        if (GatedOverlaps(manifest) != 0) throw new DataException("Pass 2's gated leakage audit is not zero; nothing was written");
        foreach (var split in SplitNames.All)
            AtomicFile.Write(Path.Combine(dataDirectory, DataManifest.GeneratedDirectory, Directory, SplitNames.Of(split) + ".jsonl"),
                             DataSet.Serialize(set.Data.Of(split)));
        AtomicFile.Write(Path.Combine(dataDirectory, Directory, DataManifest.FileName), Encoding.UTF8.GetBytes(DataManifest.Text(manifest)));
        return manifest;
    }
}
