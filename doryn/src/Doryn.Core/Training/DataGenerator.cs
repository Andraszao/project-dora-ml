using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Automation.Workflows;
using Doryn.Model;
using Doryn.Tensors;

namespace Doryn.Training;

public enum Split { Train, Validation, Test }

public static class SplitNames
{
    public static string Of(Split s) => s switch { Split.Train => "train", Split.Validation => "validation", _ => "test" };
    public static readonly Split[] All = [Split.Train, Split.Validation, Split.Test];
}

/// <summary>A value as the request spells it (quotes included), and where.</summary>
public sealed record SlotValue(string Slot, string Text, int Start, int Length);

/// <summary>The cue chosen for one step (or for a U/O request): its role, index in the role's list and trace phrase.</summary>
public sealed record StepCue(string Role, int Cue, string Phrase);

/// <summary>
/// One generated example (PATHWAY §3.2, §4): the request, the explicit trace, the gold output (an ActionPlan as compact
/// JSON) and, for P, the teacher's dry-run output. <see cref="Values"/> and <see cref="Cues"/> are the annotations B0 reads.
/// </summary>
public sealed record Example
{
    public required string Id { get; init; }
    public required Split Split { get; init; }
    public required Category Category { get; init; }
    public required string Family { get; init; }
    public required bool Indirect { get; init; }
    public required string Request { get; init; }
    public required string Trace { get; init; }
    public required string Output { get; init; }
    public JsonNode? ExpectedOutput { get; init; }
    public required IReadOnlyList<SlotValue> Values { get; init; }
    public required IReadOnlyList<StepCue> Cues { get; init; }

    /// <summary>Pass 2's form (PATHWAY §12, 2026-12-14): reversed, conflict or two; null for every other example.</summary>
    public string? Form { get; init; }

    /// <summary>
    /// The request view this example is written in (PATHWAY_NEXT §2.6): 0, the generated example, or the view a model
    /// trains on, from <see cref="DataGenerator.InView"/>. Never serialized: the data files hold view 0 only.
    /// </summary>
    public int View { get; init; }

    /// <summary>Slots named in the closed lexicon (separators): spelled in words, not values (PATHWAY §12).</summary>
    public static bool IsClosed(string slot) => slot is "sep" or "sep2";

    /// <summary>The values the audit compares: every slot but the closed ones, in request order.</summary>
    public IEnumerable<SlotValue> AuditedValues => Values.Where(v => !IsClosed(v.Slot));

    public JsonObject ToJson() => new JsonObject
    {
        ["id"] = Id, ["split"] = SplitNames.Of(Split), ["category"] = Category.ToString(), ["family"] = Family,
        ["tag"] = Indirect ? "indirect" : "direct", ["request"] = Request, ["trace"] = Trace, ["output"] = Output,
        ["expected_output"] = JsonValues.Clone(ExpectedOutput),
        ["values"] = new JsonArray(Values.Select(v => (JsonNode?)new JsonObject
        {
            ["slot"] = v.Slot, ["text"] = v.Text, ["start"] = v.Start, ["length"] = v.Length,
        }).ToArray()),
        ["cues"] = new JsonArray(Cues.Select(c => (JsonNode?)new JsonObject { ["role"] = c.Role, ["cue"] = c.Cue, ["phrase"] = c.Phrase }).ToArray()),
    }.WithForm(Form);

    public static Example FromJson(JsonObject o) => new()
    {
        Id = o["id"]!.GetValue<string>(),
        Split = o["split"]!.GetValue<string>() switch { "train" => Split.Train, "validation" => Split.Validation, _ => Split.Test },
        Category = Enum.Parse<Category>(o["category"]!.GetValue<string>()),
        Family = o["family"]!.GetValue<string>(),
        Indirect = o["tag"]!.GetValue<string>() == "indirect",
        Request = o["request"]!.GetValue<string>(),
        Trace = o["trace"]!.GetValue<string>(),
        Output = o["output"]!.GetValue<string>(),
        ExpectedOutput = JsonValues.Clone(o["expected_output"]),
        Values = ((JsonArray)o["values"]!).Select(v => new SlotValue(v!["slot"]!.GetValue<string>(), v["text"]!.GetValue<string>(),
                                                                       v["start"]!.GetValue<int>(), v["length"]!.GetValue<int>())).ToList(),
        Cues = ((JsonArray)o["cues"]!).Select(c => new StepCue(c!["role"]!.GetValue<string>(), c["cue"]!.GetValue<int>(),
                                                                 c["phrase"]!.GetValue<string>())).ToList(),
        Form = o["form"]?.GetValue<string>(),
    };
}

internal static class ExampleJson
{
    /// <summary>Adds <c>form</c> last, and only when there is one, so T2b's examples keep their bytes.</summary>
    public static JsonObject WithForm(this JsonObject o, string? form)
    {
        if (form is not null) o["form"] = form;
        return o;
    }
}

/// <summary>How many entries of a pool each split owns.</summary>
public sealed record PoolShare(int[] Train, int[] Validation, int[] Test)
{
    public int[] Of(Split s) => s switch { Split.Train => Train, Split.Validation => Validation, _ => Test };
}

/// <summary>The three splits, with what generation redrew.</summary>
public sealed record DataSet(IReadOnlyList<Example> Train, IReadOnlyList<Example> Validation, IReadOnlyList<Example> Test,
                             IReadOnlyDictionary<string, PoolShare> Pools, IReadOnlyDictionary<Split, int> RedrawnForOverlap,
                             IReadOnlyDictionary<Split, int> RedrawnOther)
{
    public IReadOnlyList<Example> Of(Split s) => s switch { Split.Train => Train, Split.Validation => Validation, _ => Test };

    /// <summary>A split as JSON Lines: one compact object per example, in generation order. These bytes are hashed.</summary>
    public static byte[] Serialize(IEnumerable<Example> examples)
    {
        var sb = new StringBuilder();
        foreach (var e in examples) sb.Append(JsonValues.ToCompact(e.ToJson())).Append('\n');
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    public static List<Example> Parse(string jsonLines) =>
        jsonLines.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => Example.FromJson((JsonObject)JsonValues.Parse(l)!)).ToList();
}

/// <summary>
/// The T2 generator (PATHWAY §3, §4, §12): compositional requests from <see cref="DataSources"/>, gold plans checked by
/// DORYN's own validator and run by its executor in a dry environment, explicit traces, and splits whose request
/// 4-grams and values don't overlap. Deterministic: SplitMix64 from <see cref="Seed"/>, pools and families in file order.
/// </summary>
public sealed partial class DataGenerator
{
    public const int Version = 1;
    public const ulong Seed = 2026;
    public const int PTrain = 320, UOTrain = 160, Held = 20, HeldIndirect = 8, MaxDraws = 200;
    public const float TrainIndirect = 0.4f, OpenerChance = 0.5f, CloserChance = 0.5f;
    public const int MaxRequestBytes = 200, MaxTraceLineBytes = 80, MaxTraceBytes = 256, MaxOutputBytes = 512, MaxSequenceTokens = 768;

    private static readonly Dictionary<string, string> ObjPhrasePool = new(StringComparer.Ordinal)
    {
        ["text"] = "objp.text", ["padded"] = "objp.text", ["rtext"] = "objp.text", ["rpadded"] = "objp.text",
        ["splittext"] = "objp.text", ["content"] = "objp.text", ["parts"] = "objp.parts", ["numbers"] = "objp.numbers",
        ["expr"] = "objp.expr", ["cron"] = "objp.cron", ["jsontext"] = "objp.json", ["object"] = "objp.object", ["text2"] = "objp.text",
        ["fpath"] = "objp.file", ["folder"] = "objp.folder", ["url"] = "objp.url", ["topic"] = "objp.topic",
    };

    private readonly DataSources _src;
    private readonly WorkflowValidator _validator;
    private readonly WorkflowExecutor _executor;

    public DataGenerator(DataSources sources)
    {
        _src = sources;
        var registry = ActionRegistry.Default();
        _validator = new WorkflowValidator(registry);
        _executor = new WorkflowExecutor(registry);
        foreach (var pool in ObjPhrasePool.Values.Distinct())
            if (!_src.Fragments.ContainsKey(pool)) throw new DataException($"fragments: no pool '{pool}'");
        foreach (var f in _src.Families.Where(f => f.Obj is not null))
            if (!ObjPhrasePool.ContainsKey(f.Obj!)) throw new DataException($"family {f.Id}: object slot '{f.Obj}' has no object phrases");
        foreach (var f in _src.Families.Where(f => f.Category == Category.P))
            if (!ObjPhrasePool.ContainsKey(f.Steps[0].Obj!)) throw new DataException($"family {f.Id}: object slot '{f.Steps[0].Obj}' has no object phrases");
    }

    public IReadOnlyList<Separator> Separators => _src.Separators;

    public static int Quota(Family f, Split s) => s != Split.Train ? Held : f.Category == Category.P ? PTrain : UOTrain;

    /// <summary>Each pool shuffled with SplitMix64(seed XOR FNV-1a 64 of its id); test, then validation, take max(1, round(0.15 n)).</summary>
    public static Dictionary<string, PoolShare> Partition(IEnumerable<(string Name, int Count)> pools, ulong seed)
    {
        var shares = new Dictionary<string, PoolShare>(StringComparer.Ordinal);
        foreach (var (name, n) in pools)
        {
            if (n < DataSources.MinFragmentPool) throw new DataException($"pool {name}: {n} entries can't be split three ways");
            var perm = Enumerable.Range(0, n).ToArray();
            var rng = new SplitMix64(seed ^ DataSources.Fnv1a64(name));
            for (int i = n - 1; i > 0; i--)
            {
                int j = rng.NextInt(i + 1);
                (perm[i], perm[j]) = (perm[j], perm[i]);
            }
            int held = Math.Max(1, (int)Math.Round(0.15 * n, MidpointRounding.AwayFromZero));
            shares.Add(name, new PoolShare(perm[(2 * held)..], perm[held..(2 * held)], perm[..held]));
        }
        return shares;
    }

    /// <summary>T2b's three splits. On Pass 2's sources it reads T2b's families and pools only, so its bytes don't change.</summary>
    public DataSet Generate()
    {
        static bool T2b(string pool) => !pool.StartsWith(DataSources.Pass2Prefix, StringComparison.Ordinal);
        var pools = _src.Fragments.Where(kv => T2b(kv.Key)).Select(kv => (kv.Key, kv.Value.Count))
                        .Concat(_src.Values.Where(kv => T2b(kv.Key)).Select(kv => (kv.Key, kv.Value.Count)));
        var shares = Partition(pools, Seed);
        var splits = new Dictionary<Split, List<Example>>();
        var redrawnOverlap = new Dictionary<Split, int>();
        var redrawnOther = new Dictionary<Split, int>();
        var seenGrams = new HashSet<string>(StringComparer.Ordinal);
        var seenValues = new HashSet<string>(StringComparer.Ordinal);
        foreach (var split in SplitNames.All)
        {
            var examples = new List<Example>();
            var requests = new HashSet<string>(StringComparer.Ordinal);
            int overlap = 0, other = 0;
            foreach (var family in _src.Families.Where(f => f.IsT2b))
            {
                var rng = new SplitMix64(Seed ^ DataSources.Fnv1a64($"{SplitNames.Of(split)}/{family.Id}"));
                int quota = Quota(family, split);
                for (int i = 0; i < quota; i++)
                {
                    Example? accepted = null;
                    for (int attempt = 0; attempt < MaxDraws && accepted is null; attempt++)
                    {
                        var candidate = Draw(family, split, i, rng, shares);
                        if (candidate is null || !requests.Add(candidate.Request)) { other++; continue; }
                        if (split != Split.Train && Overlaps(candidate, seenGrams, seenValues))
                        {
                            requests.Remove(candidate.Request);
                            overlap++;
                            continue;
                        }
                        accepted = candidate;
                    }
                    if (accepted is null)
                        throw new DataException($"family {family.Id}: {SplitNames.Of(split)} instance {i} not filled in {MaxDraws} draws");
                    examples.Add(Teach(accepted, family));
                }
            }
            foreach (var e in examples)
            {
                seenGrams.UnionWith(OverlapAudit.Grams(e.Request, OverlapAudit.RequestN));
                foreach (var v in e.AuditedValues) seenValues.Add(ValueKey(v.Text));
            }
            splits[split] = examples;
            redrawnOverlap[split] = overlap;
            redrawnOther[split] = other;
        }
        return new DataSet(splits[Split.Train], splits[Split.Validation], splits[Split.Test], shares, redrawnOverlap, redrawnOther);
    }

    public static string ValueKey(string text) => OverlapAudit.Grams(text, OverlapAudit.WholeText)[0];

    private static bool Overlaps(Example e, HashSet<string> grams, HashSet<string> values) =>
        OverlapAudit.Grams(e.Request, OverlapAudit.RequestN).Any(grams.Contains) || e.AuditedValues.Any(v => values.Contains(ValueKey(v.Text)));

    // ---- one candidate ------------------------------------------------------------------------------------------------

    /// <param name="pass2">Pass 2's draw (PATHWAY §12, 2026-12-14): pools prefixed <c>p2.</c>, ids prefixed <c>p2/</c>,
    /// the new forms, and a held family's indirect count fixed at ⌊0.4 q + 0.5⌋ wherever its roles have indirect cues.</param>
    /// <param name="quota">The family's quota in this split (Pass 2's held indirect count reads it).</param>
    private Example? Draw(Family family, Split split, int index, SplitMix64 rng, IReadOnlyDictionary<string, PoolShare> shares,
                          bool pass2 = false, int quota = 0)
    {
        if (family.Form is "conflict" or "two") return DrawParts(family, split, index, rng, shares, quota);
        var d = new Drawer(_src, shares, split, rng, pass2 ? DataSources.Pass2Prefix : "");
        var rb = new RequestBuilder();
        var cues = new List<StepCue>();
        bool indirect;
        string trace, output;
        if (family.Category == Category.P)
        {
            indirect = split == Split.Train ? rng.NextFloat() < TrainIndirect : index < (pass2 ? IndirectCount(quota) : HeldIndirect);
            int chosen = indirect ? rng.NextInt(family.Steps.Count) : -1;
            var picked = family.Steps.Select((s, i) =>
            {
                var role = _src.Roles[s.Role];
                var pool = role.Cues.Select((c, k) => (c, k)).Where(x => x.c.Indirect == (i == chosen)).ToList();
                var (cue, k) = pool[rng.NextInt(pool.Count)];
                return (Step: s, Role: role, Cue: cue, Index: k);
            }).ToList();
            bool reversed = family.Form == "reversed";
            string layout = d.Fragment(reversed ? "layouts.rev" : "layouts");
            string objSlot = family.Steps[0].Obj!;
            RenderLayout(layout, rb, d, objSlot, reversed
                ? () =>
                {
                    // Pass 2's reversed chains name the later steps last to first, each before a reversing connector.
                    for (int i = picked.Count - 1; i >= 1; i--)
                    {
                        RenderCue(picked[i].Cue, picked[i].Step.Bind, rb, d, () => rb.Lit(d.Fragment("anaphors.result")));
                        rb.Lit(d.Fragment("connectors.rev"));
                    }
                }
                : () =>
                {
                    for (int i = 1; i < picked.Count; i++)
                    {
                        rb.Lit(d.Fragment("connectors"));
                        RenderCue(picked[i].Cue, picked[i].Step.Bind, rb, d, () => rb.Lit(d.Fragment("anaphors.result")));
                    }
                }, (form, writeObj) => RenderCue(picked[0].Cue, picked[0].Step.Bind, rb, d, writeObj));
            cues.AddRange(picked.Select(p => new StepCue(p.Role.Name, p.Index, p.Cue.TracePhrase)));
            trace = string.Join("\n", picked.Select((p, i) => $"{i + 1}: {p.Role.Action} <- \"{p.Cue.TracePhrase}\""));
            var used = new HashSet<string>(StringComparer.Ordinal);
            output = BuildPlan(family, picked.Select(p => (p.Role, p.Cue)).ToList(), d, used);
            // A plan may only use values the request states (or that its cues name).
            foreach (string slot in used)
                if (!rb.Spans.Any(v => v.Slot == slot)) throw new DataException($"family {family.Id}: slot '{slot}' is in the plan but not in the request");
        }
        else
        {
            var role = _src.Roles[family.Role!];
            int k;
            if (pass2 && split != Split.Train && role.Cues.Any(c => c.Indirect) && role.Cues.Any(c => !c.Indirect))
            {
                // Pass 2's held U: the indirect count is fixed, as P's; O's roles have no indirect cue and draw as T2b's.
                bool wantIndirect = index < IndirectCount(quota);
                var pool = role.Cues.Select((c, i) => (c, i)).Where(x => x.c.Indirect == wantIndirect).ToList();
                k = pool[rng.NextInt(pool.Count)].i;
            }
            else k = rng.NextInt(role.Cues.Count);
            var cue = role.Cues[k];
            indirect = cue.Indirect;
            if (family.Category == Category.U)
            {
                string layout = d.Fragment("layouts.u");
                RenderLayout(layout, rb, d, family.Obj!, () => { }, (form, writeObj) => RenderCue(cue, Empty, rb, d, writeObj));
                trace = $"missing: {family.SlotWord}";
            }
            else
            {
                string layout = d.Fragment("layouts");
                RenderLayout(layout, rb, d, family.Obj!, () => { }, (form, writeObj) => RenderCue(cue, Empty, rb, d, writeObj));
                trace = $"scope: {family.Scope}";
            }
            cues.Add(new StepCue(role.Name, k, cue.TracePhrase));
            output = JsonValues.ToCompact(new JsonObject { ["kind"] = "reply", ["text"] = family.Reply });
        }

        string request = rb.Text;
        if (Encoding.UTF8.GetByteCount(request) > MaxRequestBytes) return null;
        DataSources.CheckAscii($"family {family.Id}", request);
        if (trace.Split('\n').Any(l => l.Length > MaxTraceLineBytes) || trace.Length > MaxTraceBytes)
            throw new DataException($"family {family.Id}: a trace line is longer than {MaxTraceLineBytes} bytes, or the trace than {MaxTraceBytes}");
        if (output.Length >= MaxOutputBytes) return null;
        if (SequenceTokens(request, trace, output) > MaxSequenceTokens) return null;
        return new Example
        {
            Id = $"{(pass2 ? Pass2IdPrefix : "")}{SplitNames.Of(split)}/{family.Id}/{index + 1:D4}", Split = split, Category = family.Category,
            Family = family.Id, Indirect = indirect, Request = request, Trace = trace, Output = output, Values = rb.Spans.ToList(), Cues = cues,
            Form = family.Form,
        };
    }

    /// <summary>A P family's plan, as compact JSON, from the chosen cues and the slot values (<paramref name="used"/> collects the slots read).</summary>
    private static string BuildPlan(Family family, IReadOnlyList<(Role Role, Cue Cue)> picked, ISlotSource slots, HashSet<string> used)
    {
        var steps = new JsonArray();
        for (int i = 0; i < picked.Count; i++)
        {
            var ctx = new BuildContext(slots, picked[i].Cue.Sets, i == 0 ? null : StepId(i - 1), used);
            var built = (JsonObject)Build(family.Steps[i].Params, ctx)!;
            slots.EndStep(built);
            steps.Add(new JsonObject
            {
                ["id"] = StepId(i), ["action"] = picked[i].Role.Action, ["params"] = built,
            });
        }
        return JsonValues.ToCompact(new JsonObject { ["kind"] = "actions", ["steps"] = steps });
    }

    /// <summary>
    /// The gold output a family gives with these cue choices and slot texts (each as a request spells it): what B0
    /// (PATHWAY §6) copies and refills. A U or O family's reply doesn't depend on either. Null when a slot the plan reads
    /// is missing or its text doesn't parse as that slot's kind.
    /// </summary>
    public string? Rebuild(string familyId, IReadOnlyList<StepCue> cues, IReadOnlyDictionary<string, string> slotTexts)
    {
        var family = _src.Families.FirstOrDefault(f => f.Id == familyId) ?? throw new DataException($"no family '{familyId}'");
        // K's reply names its parts (PATHWAY §12, 2026-12-14): the template filled from the cues' roles.
        if (family.Category == Category.K)
            return cues.Count == 2
                ? JsonValues.ToCompact(new JsonObject
                {
                    ["kind"] = "reply", ["text"] = DataSources.FillReply(family.Reply!, _src.PartNames[cues[0].Role], _src.PartNames[cues[1].Role]),
                })
                : throw new DataException($"family {familyId}: a K example has two cues");
        if (family.Category != Category.P) return JsonValues.ToCompact(new JsonObject { ["kind"] = "reply", ["text"] = family.Reply });
        if (cues.Count != family.Steps.Count) throw new DataException($"family {familyId}: {cues.Count} cues for {family.Steps.Count} steps");
        var picked = family.Steps.Select((s, i) =>
        {
            if (cues[i].Role != s.Role) throw new DataException($"family {familyId}: step {i + 1} is role {s.Role}, not {cues[i].Role}");
            var role = _src.Roles[s.Role];
            return (role, role.Cues[cues[i].Cue]);
        }).ToList();
        var parsed = new Dictionary<string, (string, JsonNode?)>(StringComparer.Ordinal);
        foreach (var (slot, text) in slotTexts)
        {
            if (ParseSlot(slot, text, _src.Separators) is not { } value) return null;
            parsed[slot] = value;
        }
        try { return BuildPlan(family, picked, new FixedSlots(parsed), new HashSet<string>(StringComparer.Ordinal)); }
        catch (MissingSlotException) { return null; }
    }

    /// <summary>
    /// A slot's text as a request spells it, read back into the generator's form: the text as the plan interpolates it
    /// (strings re-quoted) and its JSON value. Quoted kinds accept the text with or without one pair of surrounding
    /// quotes. Null when the text isn't that kind of value. The inverse of what the generator writes, so every example's
    /// own annotations rebuild its gold output (gate 6).
    /// </summary>
    public static (string Text, JsonNode? Json)? ParseSlot(string slot, string text, IReadOnlyList<Separator> separators)
    {
        static string Unquote(string t) => t.Length >= 2 && t[0] == '"' && t[^1] == '"' ? t[1..^1] : t;
        static JsonNode? ParseJson(string t)
        {
            try { return JsonValues.Parse(t); }
            catch (System.Text.Json.JsonException) { return null; }
        }
        static IReadOnlyList<string> ListItems(string t)
        {
            int and = t.LastIndexOf(" and ", StringComparison.Ordinal);
            if (and < 0) return [t];
            return [.. t[..and].Split(", "), t[(and + 5)..]];
        }
        switch (slot)
        {
            case "text" or "text2" or "content" or "prefix" or "padded" or "rtext" or "rpadded" or "find" or "find2" or "with" or "with2"
                or "splittext" or "cron":
            {
                string s = Unquote(text);
                return s.Contains('"') ? null : (Drawer.Quote(s), s);
            }
            case "parts":
            {
                var items = ListItems(text).Select(Unquote).ToList();
                if (items.Any(i => i.Length == 0 || i.Contains('"'))) return null;
                return (text, new JsonArray(items.Select(i => (JsonNode?)i).ToArray()));
            }
            case "numbers":
            {
                var items = ListItems(text);
                var nums = new JsonArray();
                foreach (string i in items)
                    if (Drawer.TryNumber(i) is { } n) nums.Add(n);
                    else return null;
                return (text, nums);
            }
            case "k":
                return Drawer.TryNumber(text) is { } k ? (text, k) : null;
            case "sep" or "sep2":
                return separators.FirstOrDefault(s => s.Name == text) is { } sep ? (sep.Name, sep.Symbol) : null;
            case "expr" or "fpath" or "folder" or "url" or "topic" or "jsontext" or "path":
                return text.Length == 0 ? null : (text, text);
            case "object":
                return ParseJson(text) is JsonObject o ? (text, o) : null;
            case "b" or "body":
                return ParseJson(text) is JsonObject p ? (text, p) : null;
            default:
                return null;
        }
    }

    /// <summary>Tokens of a training sequence with its trace (PATHWAY §4): prompt template, &lt;|eot|&gt;, trace, &lt;|plan|&gt;, output, &lt;|eos|&gt;.</summary>
    public static int SequenceTokens(string request, string trace, string output) =>
        ByteTokenizer.PromptTemplate(request).Count + 1 + Encoding.UTF8.GetByteCount(trace) + 1 + Encoding.UTF8.GetByteCount(output) + 1;

    public static string StepId(int i) => ((char)('a' + i)).ToString();

    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();

    /// <summary>The symbolic teacher (PATHWAY §4): a P plan must parse, pass the ad-hoc checks and run in a dry environment.</summary>
    private Example Teach(Example e, Family family)
    {
        if (!JsonAccepted(e.Output)) throw new DataException($"{e.Id}: the JSON grammar refuses the gold output");
        if (family.Category != Category.P) return e;
        var (ok, problem, output) = RunPlan(e.Output, _validator, _executor);
        if (!ok) throw new DataException($"{e.Id}: the gold plan fails: {problem}");
        return e with { ExpectedOutput = output };
    }

    /// <summary>
    /// Validates an actions plan as Tier 2 would (schema, registry, ad-hoc rules) and dry-runs it. Under a view above 0,
    /// the chain declares the registers the plan reads and runs with their values (PATHWAY_NEXT §2.6).
    /// </summary>
    public static (bool Ok, string? Problem, JsonNode? Output) RunPlan(string planText, WorkflowValidator validator, WorkflowExecutor executor,
                                                                      RequestView? view = null)
    {
        JsonNode? json;
        try { json = JsonValues.Parse(planText); }
        catch (System.Text.Json.JsonException ex) { return (false, ex.Message, null); }
        if (ActionPlan.Parse(json, out var problems) is not ActionsPlan plan) return (false, string.Join("; ", problems.DefaultIfEmpty("not an actions plan")), null);
        var (inputs, problem) = AdHocChain.Inputs(plan.Steps, view);
        if (inputs is null) return (false, problem, null);
        var chain = AdHocChain.Build(plan.Steps, inputs);
        var findings = AdHocChain.Check(validator, chain, view);
        if (findings.Count > 0) return (false, string.Join("; ", findings), null);
        var run = executor.Run(chain, AdHocChain.Values(inputs), ActionEnvironment.DryRun());
        return run.Ok ? (true, null, run.Output) : (false, run.Error, null);
    }

    // ---- registers (PATHWAY_NEXT §2.6) --------------------------------------------------------------------------------

    /// <summary>How a slot's value reaches a plan written against request view 1.</summary>
    public enum SlotForm
    {
        /// <summary>Spelled in the plan: a separator's name, an arithmetic expression, an object no plan reads.</summary>
        Literal,
        /// <summary>One register whose span is the slot's.</summary>
        Register,
        /// <summary>One register per item, in order (a list the request spells "a, b and c").</summary>
        List,
    }

    public static SlotForm FormOf(string slot) => slot switch
    {
        "parts" or "numbers" => SlotForm.List,
        "text" or "text2" or "content" or "prefix" or "padded" or "rtext" or "rpadded" or "find" or "find2" or "with" or "with2"
            or "splittext" or "cron" or "k" or "object" or "b" or "body" or "jsontext" or "path" => SlotForm.Register,
        _ => SlotForm.Literal,
    };

    /// <summary>
    /// The example as a model that reads request view <paramref name="view"/> trains on it (PATHWAY §12, 2026-12-12: all
    /// training in register form). View 0 is the example itself. View 1's and view 2's request is the view's text, and a
    /// P example's gold is <see cref="RegisterForm"/>'s; U, O and K replies don't change. Every view's spans are checked
    /// against the annotations, whatever the category (view 2: <see cref="ViewTwoDisagreement"/>).
    /// </summary>
    public Example InView(Example e, int view)
    {
        if (e.View != RequestView.Raw) throw new DataException($"{e.Id}: already in request view {e.View}");
        if (view == RequestView.Raw) return e;
        var v = RequestView.Of(e.Request, view);
        string output = e.Output;
        if (e.Category == Category.P) output = RegisterForm(e, v);
        else if (v.Version == ViewTwoExtractor.Version) CheckViewTwo(e, v);
        else Templates(e, v);                                           // checks the spans; a reply reads no register
        return e with { Request = v.Text, Output = output, View = view };
    }

    /// <summary>
    /// A P example's gold plan in register form (PATHWAY_NEXT §2.6), built from the generator's own annotations: a
    /// register slot's value becomes <c>"{{ inputs.argN }}"</c> (<c>argN_text</c> where the plan reads a JSON value's
    /// text), a list becomes an array of item registers, and a register interpolated into an expression is passed
    /// through <c>variables</c> under the slot's name. Separator names and expressions stay literal. Throws when the
    /// view's registers aren't exactly the annotated spans, or a register's value isn't the slot's. Under view 2 the gold
    /// is <see cref="ViewTwoForm"/>'s, built from view 1's.
    /// </summary>
    public string RegisterForm(Example e, RequestView view)
    {
        if (e.Category != Category.P) throw new DataException($"{e.Id}: only a P example has a plan");
        if (view.Request != e.Request) throw new DataException($"{e.Id}: the view is of another request");
        if (view.Version == ViewTwoExtractor.Version) return ViewTwoForm(e, view);
        var templates = Templates(e, view);
        var literals = new Dictionary<string, (string, JsonNode?)>(StringComparer.Ordinal);
        foreach (var v in e.Values.Where(v => FormOf(v.Slot) == SlotForm.Literal))
            literals[v.Slot] = ParseSlot(v.Slot, v.Text, _src.Separators) ?? throw new DataException($"{e.Id}: slot '{v.Slot}' doesn't parse");
        var family = _src.Families.FirstOrDefault(f => f.Id == e.Family) ?? throw new DataException($"no family '{e.Family}'");
        if (e.Cues.Count != family.Steps.Count) throw new DataException($"{e.Id}: {e.Cues.Count} cues for {family.Steps.Count} steps");
        var picked = family.Steps.Select((s, i) =>
        {
            var role = _src.Roles[s.Role];
            return (role, role.Cues[e.Cues[i].Cue]);
        }).ToList();
        try { return BuildPlan(family, picked, new RegisterSlots(templates, literals), new HashSet<string>(StringComparer.Ordinal)); }
        catch (MissingSlotException ex) { throw new DataException($"{e.Id}: {ex.Message}"); }
    }

    /// <summary>
    /// Each register slot's template under <paramref name="view"/>, after checking the extractor against the annotations
    /// (gate 6): every register lies in one annotated span; a register slot holds one register with its exact span and
    /// value; a list slot holds one register per item, each with the item's value; a literal slot holds none.
    /// </summary>
    private Dictionary<string, JsonNode> Templates(Example e, RequestView view)
    {
        foreach (var r in view.Registers)
            if (!e.Values.Any(v => v.Start <= r.Start && r.Start + r.Length <= v.Start + v.Length))
                throw new DataException($"{e.Id}: register ${r.Index} ({r.Text}) isn't an annotated value");
        var templates = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        foreach (var v in e.Values)
        {
            var inside = view.Registers.Where(r => v.Start <= r.Start && r.Start + r.Length <= v.Start + v.Length).ToList();
            var form = FormOf(v.Slot);
            if (form == SlotForm.Literal)
            {
                if (inside.Count > 0) throw new DataException($"{e.Id}: slot '{v.Slot}' is spelled in words, and the view has a register in it");
                continue;
            }
            var (_, json) = ParseSlot(v.Slot, v.Text, _src.Separators) ?? throw new DataException($"{e.Id}: slot '{v.Slot}' doesn't parse");
            if (form == SlotForm.Register)
            {
                if (inside is not [var r] || r.Start != v.Start || r.Length != v.Length)
                    throw new DataException($"{e.Id}: slot '{v.Slot}' ({v.Text}) isn't one register");
                templates[v.Slot] = Template(e, v.Slot, r, json);
                continue;
            }
            var items = (JsonArray)json!;
            if (inside.Count != items.Count) throw new DataException($"{e.Id}: slot '{v.Slot}' has {items.Count} items and {inside.Count} registers");
            templates[v.Slot] = new JsonArray([.. inside.Select((r, i) => Template(e, v.Slot, r, items[i]))]);
        }
        return templates;
    }

    /// <summary>The template that reads <paramref name="r"/> where a plan uses <paramref name="value"/>: its value, or a JSON register's text.</summary>
    private static JsonNode Template(Example e, string slot, Register r, JsonNode? value)
    {
        bool text = r.IsJson && value is JsonValue v && JsonValues.TypeOf(v) == "string";
        if (text ? r.Text != value!.GetValue<string>() : !JsonValues.DeepEquals(r.Value, value))
            throw new DataException($"{e.Id}: register ${r.Index} ({r.Text}) isn't slot '{slot}''s value");
        return JsonValue.Create($"{{{{ inputs.{(text ? r.TextInput : r.Input)} }}}}")!;
    }

    /// <summary>The shipped plan mode's grammar accepts the whole output and is complete at its end.</summary>
    public static bool JsonAccepted(string output)
    {
        var g = new JsonGrammar(rootMustBeObject: true);
        foreach (byte b in Encoding.UTF8.GetBytes(output))
            if (!g.TryAccept(b)) return false;
        return g.IsComplete;
    }

    // ---- rendering ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Renders a layout. Markers: {open} and {close} (optional fragments), {S1:form} (the first step's cue, its object
    /// written as full = object phrase + value, bare = value, ana = an anaphor, objp = the object phrase alone), {objp}
    /// and {val} (the object phrase and value outside the cue), {REST} (the later steps).
    /// </summary>
    private static void RenderLayout(string layout, RequestBuilder rb, Drawer d, string objSlot, Action rest,
                                     Action<string, Action> first)
    {
        string objp = d.Fragment(ObjPhrasePool[objSlot]);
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
                case "objp": rb.Lit(objp); break;
                case "val": d.Write(rb, objSlot); break;
                case "REST": rest(); break;
                case "S1:full": first("full", () => { rb.Lit(objp + " "); d.Write(rb, objSlot); }); break;
                case "S1:bare": first("bare", () => d.Write(rb, objSlot)); break;
                case "S1:ana": first("ana", () => rb.Lit(d.Fragment("anaphors.value"))); break;
                case "S1:objp": first("objp", () => rb.Lit(objp)); break;
                default: throw new DataException($"layout '{layout}': unknown marker {{{marker}}}");
            }
        }
    }

    private static void RenderCue(Cue cue, IReadOnlyDictionary<string, string> bind, RequestBuilder rb, Drawer d, Action writeObj)
    {
        foreach (var p in cue.Pieces)
        {
            if (!p.IsSlot) rb.Lit(p.Text);
            else if (p.Text == "obj") writeObj();
            else d.Write(rb, bind.GetValueOrDefault(p.Text, p.Text));
        }
    }

    // ---- plan templates -----------------------------------------------------------------------------------------------

    private sealed record BuildContext(ISlotSource Drawer, JsonObject Sets, string? Previous, HashSet<string> Used);

    /// <summary>Where a plan template's slots come from: the drawer while generating, fixed texts when rebuilding.</summary>
    private interface ISlotSource
    {
        string Text(string slot);
        JsonNode? Json(string slot);

        /// <summary>Called with each step's built parameters.</summary>
        void EndStep(JsonObject stepParams) { }
    }

    private sealed class MissingSlotException(string slot) : Exception($"no slot '{slot}'");

    private sealed class FixedSlots(IReadOnlyDictionary<string, (string Text, JsonNode? Json)> slots) : ISlotSource
    {
        public string Text(string slot) => slots.TryGetValue(slot, out var v) ? v.Text : throw new MissingSlotException(slot);
        public JsonNode? Json(string slot) => slots.TryGetValue(slot, out var v) ? v.Json?.DeepClone() : throw new MissingSlotException(slot);
    }

    /// <summary>
    /// View 1's slots (PATHWAY_NEXT §2.6): a register slot gives its template; interpolated into a string, it gives its
    /// name and joins the step's <c>variables</c> (after the template's own), so no number is turned into text.
    /// </summary>
    private sealed class RegisterSlots(IReadOnlyDictionary<string, JsonNode> templates, IReadOnlyDictionary<string, (string Text, JsonNode? Json)> literals)
        : ISlotSource
    {
        private readonly List<string> _variables = [];

        public string Text(string slot)
        {
            if (!templates.ContainsKey(slot)) return literals.TryGetValue(slot, out var v) ? v.Text : throw new MissingSlotException(slot);
            if (!_variables.Contains(slot)) _variables.Add(slot);
            return slot;
        }

        public JsonNode? Json(string slot) =>
            templates.TryGetValue(slot, out var t) ? t.DeepClone()
            : literals.TryGetValue(slot, out var v) ? v.Json?.DeepClone() : throw new MissingSlotException(slot);

        public void EndStep(JsonObject stepParams)
        {
            if (_variables.Count == 0) return;
            if (stepParams["variables"] is not JsonObject vars) stepParams["variables"] = vars = new JsonObject();
            foreach (string slot in _variables)
            {
                if (vars.ContainsKey(slot)) throw new DataException($"variables already has '{slot}'");
                vars[slot] = templates[slot].DeepClone();
            }
            _variables.Clear();
        }
    }

    private static readonly JsonNode Omit = JsonValue.Create("\u0000omit")!;

    /// <summary>
    /// A params template: "$slot" is the slot's JSON value; "@prev[.path]" reads the previous step's output; "%set" is a
    /// value the step's cue fixes ("%set?" is left out when the cue doesn't); "${name}" inside a string interpolates a cue
    /// value or a slot's text.
    /// </summary>
    private static JsonNode? Build(JsonNode? template, BuildContext ctx)
    {
        switch (template)
        {
            case JsonObject o:
                var obj = new JsonObject();
                foreach (var (k, v) in o)
                {
                    var built = Build(v, ctx);
                    if (!ReferenceEquals(built, Omit)) obj[k] = built;
                }
                return obj;
            case JsonArray a:
                return new JsonArray(a.Select(x => Build(x, ctx)).ToArray());
            case JsonValue v when JsonValues.TypeOf(v) == "string":
                string s = v.GetValue<string>();
                if (s.StartsWith('$') && !s.StartsWith("${", StringComparison.Ordinal))
                {
                    ctx.Used.Add(s[1..]);
                    return ctx.Drawer.Json(s[1..]);
                }
                if (s == "@prev" || s.StartsWith("@prev.", StringComparison.Ordinal))
                    return $"{{{{ nodes.{ctx.Previous ?? throw new DataException("@prev in a first step")}.output{s[5..]} }}}}";
                if (s.StartsWith('%'))
                {
                    bool optional = s.EndsWith('?');
                    string name = s[1..].TrimEnd('?');
                    if (ctx.Sets[name] is { } set) return set.DeepClone();
                    return optional ? Omit : throw new DataException($"cue sets no '{name}'");
                }
                if (s.Contains("${", StringComparison.Ordinal))
                {
                    var sb = new StringBuilder();
                    int at = 0;
                    while (at < s.Length)
                    {
                        int open = s.IndexOf("${", at, StringComparison.Ordinal);
                        if (open < 0) { sb.Append(s[at..]); break; }
                        sb.Append(s[at..open]);
                        int close = s.IndexOf('}', open);
                        string name = s[(open + 2)..close];
                        if (ctx.Sets[name] is { } set) sb.Append(JsonValues.Interpolate(set));
                        else
                        {
                            ctx.Used.Add(name);
                            sb.Append(ctx.Drawer.Text(name));
                        }
                        at = close + 1;
                    }
                    return sb.ToString();
                }
                return s;
            default:
                return template?.DeepClone();
        }
    }

    // ---- the request and its values -----------------------------------------------------------------------------------

    private sealed class RequestBuilder
    {
        private readonly StringBuilder _sb = new();
        public List<SlotValue> Spans { get; } = [];
        public string Text => _sb.ToString();
        public void Lit(string text) => _sb.Append(text);

        public void Slot(string slot, string text)
        {
            if (Spans.Any(s => s.Slot == slot)) throw new DataException($"slot '{slot}' written twice in one request");
            Spans.Add(new SlotValue(slot, text, _sb.Length, text.Length));
            _sb.Append(text);
        }
    }

    /// <summary>Draws fragments and values from one split's share; a slot is drawn once per candidate.</summary>
    private sealed class Drawer(DataSources src, IReadOnlyDictionary<string, PoolShare> shares, Split split, SplitMix64 rng, string prefix = "")
        : ISlotSource
    {
        private readonly Dictionary<string, (string Text, JsonNode? Json)> _slots = new(StringComparer.Ordinal);
        private JsonObject? _json, _replace;

        public bool Chance(float p) => rng.NextFloat() < p;

        private int PickIndex(string pool)
        {
            var share = shares[pool].Of(split);
            return share[rng.NextInt(share.Length)];
        }

        public string Fragment(string pool) => src.Fragments[prefix + pool][PickIndex(prefix + pool)];

        private JsonNode Value(string pool) => src.Values[prefix + pool][PickIndex(prefix + pool)];

        private string Str(string pool) => Value(pool).GetValue<string>();

        private List<string> Distinct(string pool, int count)
        {
            var picked = new List<string>();
            while (picked.Count < count)
            {
                string s = Str(pool);
                if (!picked.Contains(s)) picked.Add(s);
            }
            return picked;
        }

        public void Write(RequestBuilder rb, string slot) => rb.Slot(slot, Text(slot));

        public string Text(string slot) => Get(slot).Text;

        public JsonNode? Json(string slot) => Get(slot).Json?.DeepClone();

        private (string Text, JsonNode? Json) Get(string slot)
        {
            if (_slots.TryGetValue(slot, out var v)) return v;
            v = Make(slot);
            _slots[slot] = v;
            return v;
        }

        public static string Quote(string s) => "\"" + s + "\"";

        private static string List(IReadOnlyList<string> items) =>
            items.Count == 1 ? items[0] : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1];

        private string Pad(string s) => new string(' ', 1 + rng.NextInt(3)) + s + new string(' ', 1 + rng.NextInt(3));

        private (string, JsonNode?) Make(string slot)
        {
            switch (slot)
            {
                case "text" or "content" or "prefix":
                {
                    string s = Str(slot == "prefix" ? "prefix" : "text");
                    return (Quote(s), s);
                }
                case "text2":
                {
                    // Pass 2's K: a second text, never the first.
                    string other = Text("text");
                    string s;
                    do s = Str("text"); while (Quote(s) == other);
                    return (Quote(s), s);
                }
                case "padded":
                {
                    string s = Pad(Str("text"));
                    return (Quote(s), s);
                }
                case "rtext" or "rpadded" or "find" or "find2":
                {
                    _replace ??= (JsonObject)Value("replace");
                    string s = slot switch
                    {
                        "rtext" => _replace["text"]!.GetValue<string>(),
                        "rpadded" => Pad(_replace["text"]!.GetValue<string>()),
                        "find" => _replace["finds"]![0]!.GetValue<string>(),
                        _ => _replace["finds"]![1]!.GetValue<string>(),
                    };
                    return (Quote(s), s);
                }
                case "with" or "with2":
                {
                    string other = slot == "with2" ? Text("with") : "";
                    string s;
                    do s = Str("word"); while (Quote(s) == other);
                    return (Quote(s), s);
                }
                case "parts":
                {
                    var words = Distinct("word", 2 + rng.NextInt(3));
                    return (List(words.Select(Quote).ToList()), new JsonArray(words.Select(w => (JsonNode?)w).ToArray()));
                }
                case "sep" or "sep2":
                {
                    string other = slot == "sep2" ? Text("sep") : "";
                    Separator s;
                    do s = src.Separators[rng.NextInt(src.Separators.Count)]; while (s.Name == other);
                    return (s.Name, s.Symbol);
                }
                case "splittext":
                {
                    string symbol = Json("sep")!.GetValue<string>();
                    string s = string.Join(symbol, Distinct("word", 3 + rng.NextInt(2)));
                    return (Quote(s), s);
                }
                case "numbers":
                {
                    var nums = Distinct("number", 2 + rng.NextInt(4));
                    return (List(nums), new JsonArray(nums.Select(n => (JsonNode?)Number(n)).ToArray()));
                }
                case "k":
                {
                    string n = Str("number");
                    return (n, Number(n));
                }
                case "expr" or "fpath" or "folder" or "url" or "topic":
                {
                    string s = Str(slot);
                    return (s, s);
                }
                case "cron":
                {
                    string s = Str("cron");
                    return (Quote(s), s);
                }
                case "jsontext" or "object" or "path":
                {
                    _json ??= (JsonObject)Value("json");
                    string compact = DataSources.Compact(_json["value"]);
                    return slot switch
                    {
                        "jsontext" => (compact, compact),
                        "object" => (compact, _json["value"]!.DeepClone()),
                        _ => (_json["path"]!.GetValue<string>(), _json["path"]!.GetValue<string>()),
                    };
                }
                case "b" or "body":
                {
                    var p = Value("patch");
                    return (DataSources.Compact(p), p.DeepClone());
                }
                default:
                    throw new DataException($"unknown slot '{slot}'");
            }
        }

        private static JsonNode Number(string s) => JsonValues.Number(decimal.Parse(s, NumberStyles.Number, CultureInfo.InvariantCulture));

        public static JsonNode? TryNumber(string s) =>
            decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? JsonValues.Number(d) : null;
    }
}
