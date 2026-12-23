using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Tensors;
using Doryn.Training;

namespace Doryn.PostHorizon.W1E_View2AndEval;

/// <summary>What a held split shares with a training split: held examples with a training id, a training prompt (after
/// the audit's token normalisation), a training template (the prompt with each annotated value replaced by its slot's
/// name), and a training request 4-gram (<see cref="OverlapAudit"/>), each counted once per held example.</summary>
public sealed record SplitOverlap(int Train, int Held, int Ids, int Prompts, int Templates, int Grams, int Values)
{
    public bool Clean => Ids == 0 && Prompts == 0 && Templates == 0 && Grams == 0 && Values == 0;
}

/// <summary>What renaming registers and shuffling their declaration order changed, over <see cref="Cases"/> tries.</summary>
public sealed record RenamingReport(int Cases, int Renamings, int Shuffles, int VerdictChanges, int KeyChanges, int RestoreFailures)
{
    public bool Clean => VerdictChanges == 0 && KeyChanges == 0 && RestoreFailures == 0;
}

/// <summary>Atom and compound divergence (Keysers et al. 2020) of a held split from a training split, with the counts behind them.</summary>
public sealed record Divergence(int Train, int Held, int AtomKinds, int CompoundKinds, double AtomDivergence, double CompoundDivergence,
                                int HeldCompoundKindsUnseen, int HeldExamplesWithUnseenCompound);

/// <summary>An unseen-cue audit: training requests holding a held-only cue word (must be none) and held requests holding one.</summary>
public sealed record UnseenCueReport(int HeldOnlyWords, int Train, int TrainWithHeldWord, int Held, int HeldWithHeldWord, IReadOnlyList<string> LeakedWords)
{
    public bool Clean => TrainWithHeldWord == 0 && HeldWithHeldWord == Held;
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). The checks PASS3_SPLIT_SPEC.md drafts for Pass 3's held splits, as queries over a
/// training and a held split. They read only what they are given; on Pass 2's data, training and validation through
/// <c>PhData</c>. A draft for the owner, not a decision: PATHWAY changes only by a dated §12 entry.
/// </summary>
public static partial class Pass3SplitAuditor
{
    // ---- overlap: ids, prompts, templates, 4-grams, values -----------------------------------------------------------

    /// <summary>Every overlap check of a held split against a training split.</summary>
    public static SplitOverlap Overlap(IReadOnlyList<Example> train, IReadOnlyList<Example> held)
    {
        var ids = new HashSet<string>(train.Select(e => e.Id), StringComparer.Ordinal);
        var prompts = new HashSet<string>(train.Select(e => Prompt(e.Request)), StringComparer.Ordinal);
        var templates = new HashSet<string>(train.Select(Template), StringComparer.Ordinal);
        var grams = OverlapAudit.Compare("held", [.. held.Select(e => new AuditItem(e.Id, e.Request))],
                                         "train", [.. train.Select(e => new AuditItem(e.Id, e.Request))], OverlapAudit.RequestN);
        var values = OverlapAudit.Compare("held", [.. held.SelectMany(e => e.AuditedValues.Select((v, i) => new AuditItem($"{e.Id}#{i}", v.Text)))],
                                          "train", [.. train.SelectMany(e => e.AuditedValues.Select((v, i) => new AuditItem($"{e.Id}#{i}", v.Text)))],
                                          OverlapAudit.WholeText);
        return new SplitOverlap(train.Count, held.Count,
            held.Count(e => ids.Contains(e.Id)),
            held.Count(e => prompts.Contains(Prompt(e.Request))),
            held.Count(e => templates.Contains(Template(e))),
            grams.OverlappingHeld.Count,
            values.OverlappingHeld.Select(id => id[..id.LastIndexOf('#')]).Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>A prompt as the leakage audit compares it: its normalised tokens, space-joined.</summary>
    public static string Prompt(string request) => string.Join(' ', OverlapAudit.Tokens(request));

    /// <summary>
    /// The example's template: its request with each annotated value replaced by its slot's name (between U+0001 marks, so
    /// no request can spell one), then lower case with each run of white space one space. Two requests with one template
    /// differ only in their values.
    /// </summary>
    public static string Template(Example e)
    {
        var sb = new StringBuilder();
        int at = 0;
        foreach (var v in e.Values.OrderBy(v => v.Start))
        {
            sb.Append(e.Request, at, v.Start - at).Append('\u0001').Append(v.Slot).Append('\u0001');
            at = v.Start + v.Length;
        }
        sb.Append(e.Request, at, e.Request.Length - at);
        return Spaces().Replace(sb.ToString().ToLowerInvariant(), " ").Trim();
    }

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();

    // ---- register renaming and declaration order ---------------------------------------------------------------------

    /// <summary>A permutation of 0..n−1 from <paramref name="rng"/> (Fisher–Yates).</summary>
    public static int[] Permutation(int n, SplitMix64 rng)
    {
        var p = Enumerable.Range(0, n).ToArray();
        for (int i = n - 1; i > 0; i--)
        {
            int j = rng.NextInt(i + 1);
            (p[i], p[j]) = (p[j], p[i]);
        }
        return p;
    }

    /// <summary>The view with register k renamed <c>map[k]</c> in its text and its registers (spans unchanged).</summary>
    public static View2 Rename(View2 view, IReadOnlyList<int> map)
    {
        var renamed = view.Registers.Select(r => r with { Index = map[r.Index] }).ToList();
        var sb = new StringBuilder(view.Text.Length);
        int next = 0;
        var ordered = view.Registers.OrderBy(r => r.Start).ToList();
        for (int i = 0; i < view.Text.Length; i++)
        {
            if (view.Text[i] != '$') { sb.Append(view.Text[i]); continue; }
            if (i + 1 < view.Text.Length && view.Text[i + 1] == '$') { sb.Append("$$"); i++; continue; }
            string digits = ordered[next].Index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            sb.Append('$').Append(map[ordered[next].Index].ToString(System.Globalization.CultureInfo.InvariantCulture));
            i += digits.Length;
            next++;
        }
        return view with { Registers = renamed, Text = sb.ToString() };
    }

    [GeneratedRegex(@"\{\{(\s*)inputs\.arg(0|[1-9][0-9]{0,8})(_text)?", RegexOptions.CultureInvariant)]
    private static partial Regex InputRead();

    /// <summary>The plan with every read of register k renamed to <c>map[k]</c> (its text input too). A read of a register
    /// outside the map keeps its name, so a plan that reads an undeclared register still does.</summary>
    public static string RenamePlan(string plan, IReadOnlyList<int> map)
    {
        JsonNode? Walk(JsonNode? node) => node switch
        {
            JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, Walk(p.Value)))),
            JsonArray a => new JsonArray([.. a.Select(Walk)]),
            JsonValue v when JsonValues.TypeOf(v) == "string" => JsonValue.Create(InputRead().Replace(v.GetValue<string>(), m =>
            {
                int k = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                return k < map.Count ? $"{{{{{m.Groups[1].Value}inputs.arg{map[k]}{m.Groups[3].Value}" : m.Value;
            })),
            _ => JsonValues.Clone(node),
        };
        JsonNode? json;
        try { json = JsonValues.Parse(plan); }
        catch (System.Text.Json.JsonException) { return plan; }
        return JsonValues.ToCompact(Walk(json));
    }

    /// <summary>
    /// The renaming and shuffle check: for each case (a view and a plan), <paramref name="renamings"/> random consistent
    /// renamings of its registers in the request and the plan, and as many shuffles of the order the registers are
    /// declared in. Neither may change the verifier's verdict (accepted or not, and the rules that refuse), nor the key
    /// <paramref name="key"/> gives, and every renamed view must restore its request byte for byte.
    /// </summary>
    public static RenamingReport Renaming(IEnumerable<(View2 View, string Plan)> cases, Func<View2, string> key, ActionRegistry registry,
                                          ulong seed, int renamings)
    {
        var rng = new SplitMix64(seed);
        int count = 0, renamed = 0, shuffled = 0, verdicts = 0, keys = 0, restores = 0;
        foreach (var (view, plan) in cases)
        {
            count++;
            var verdict = SMatrixPlanVerifier.Verify(plan, SMatrixPlanVerifier.Declare(view), registry);
            string baseKey = key(view);
            for (int t = 0; t < renamings; t++)
            {
                var map = Permutation(view.Registers.Count, rng);
                var v2 = Rename(view, map);
                var after = SMatrixPlanVerifier.Verify(RenamePlan(plan, map), SMatrixPlanVerifier.Declare(v2), registry);
                renamed++;
                if (after.Ok != verdict.Ok || after.Rules != verdict.Rules) verdicts++;
                if (key(v2) != baseKey) keys++;
                string restored;
                try { restored = v2.Restore(); }
                catch (InvalidDataException) { restored = "\u0000"; }
                if (restored != view.Request) restores++;

                var order = Permutation(view.Registers.Count, rng);
                var declared = SMatrixPlanVerifier.Declare(view);
                var shuffledDecls = order.Select(i => declared[i]).ToList();
                var again = SMatrixPlanVerifier.Verify(plan, shuffledDecls, registry);
                shuffled++;
                if (again.Ok != verdict.Ok || again.Rules != verdict.Rules) verdicts++;
            }
        }
        return new RenamingReport(count, renamed, shuffled, verdicts, keys, restores);
    }

    /// <summary>A key that reads only the registers' types where they stand: each <c>$N</c> becomes the kind of register N.
    /// It can't change under a consistent renaming.</summary>
    public static string TypedKey(View2 view)
    {
        var byIndex = view.Registers.ToDictionary(r => r.Index);
        var ordered = view.Registers.OrderBy(r => r.Start).ToList();
        var sb = new StringBuilder();
        int next = 0;
        for (int i = 0; i < view.Text.Length; i++)
        {
            if (view.Text[i] != '$') { sb.Append(view.Text[i]); continue; }
            if (i + 1 < view.Text.Length && view.Text[i + 1] == '$') { sb.Append("$$"); i++; continue; }
            var r = byIndex[ordered[next].Index];
            sb.Append('$').Append(r.Kind);
            i += r.Index.ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
            next++;
        }
        return sb.ToString();
    }

    // ---- atom and compound divergence (DBCA) -------------------------------------------------------------------------

    /// <summary>Keysers et al. (2020)'s weights: α = 0.5 for atoms, 0.1 for compounds.</summary>
    public const double AtomAlpha = 0.5, CompoundAlpha = 0.1;

    /// <summary>
    /// The Chernoff coefficient C_α(P‖Q) = Σ_k p_k^α q_k^(1−α) of two frequency distributions (each normalised here), in
    /// [0, 1]. P is the training split's distribution and Q the held split's, as in D(V‖W) = 1 − C_α(F(V)‖F(W)).
    /// </summary>
    public static double Chernoff(IReadOnlyDictionary<string, int> p, IReadOnlyDictionary<string, int> q, double alpha)
    {
        double np = p.Values.Sum(), nq = q.Values.Sum();
        if (np == 0 || nq == 0) return 0;
        double c = 0;
        foreach (var (k, pk) in p.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            if (q.TryGetValue(k, out int qk) && pk > 0 && qk > 0) c += Math.Pow(pk / np, alpha) * Math.Pow(qk / nq, 1 - alpha);
        return c;
    }

    /// <summary>
    /// A gold output's atoms and compounds (PASS3_SPLIT_SPEC.md §3). An actions plan's atoms are its steps' actions and
    /// each parameter's source (a register, a register's text, an earlier step, a literal, an array or object of those);
    /// its compounds are each step whole (its action with every parameter's source), each pair of consecutive steps,
    /// and the whole chain. A reply's atom is its inventory entry, and a template's two fills are atoms too; a filled
    /// template is a compound. Each is counted once per example.
    /// </summary>
    public static (IReadOnlyList<string> Atoms, IReadOnlyList<string> Compounds) Structure(string output, ReplyInventory replies)
    {
        var json = JsonValues.Parse(output) as JsonObject ?? throw new DataException("an output is a JSON object");
        var atoms = new SortedSet<string>(StringComparer.Ordinal);
        var compounds = new SortedSet<string>(StringComparer.Ordinal);
        if (json["kind"]?.GetValue<string>() == "reply")
        {
            string text = json["text"]!.GetValue<string>();
            var (entry, first, second) = replies.Decompose(text) ?? throw new DataException("a reply that isn't in the inventory");
            atoms.Add($"reply:{entry.Id}");
            if (entry.Template)
            {
                atoms.Add($"fill:{first}");
                atoms.Add($"fill:{second}");
                compounds.Add($"reply:{entry.Id}({first},{second})");
            }
            return ([.. atoms], [.. compounds]);
        }
        var steps = ((JsonArray)json["steps"]!).Select(s => (Action: s!["action"]!.GetValue<string>(), Params: (JsonObject)s["params"]!)).ToList();
        var signatures = new List<string>();
        foreach (var (action, parameters) in steps)
        {
            atoms.Add($"act:{action}");
            var sources = parameters.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={Source(p.Value)}").ToList();
            foreach (string s in sources) atoms.Add($"param:{action}.{s}");
            string signature = $"{action}({string.Join(",", sources)})";
            signatures.Add(signature);
            compounds.Add($"step:{signature}");
        }
        for (int i = 0; i + 1 < steps.Count; i++) compounds.Add($"pair:{steps[i].Action}>{steps[i + 1].Action}");
        if (steps.Count > 1) compounds.Add($"chain:{string.Join(">", signatures)}");
        return ([.. atoms], [.. compounds]);
    }

    /// <summary>Where a parameter's value comes from, without its value.</summary>
    private static string Source(JsonNode? node) => node switch
    {
        JsonArray a => "[" + string.Join(",", a.Select(Source)) + "]",
        JsonObject o => "{" + string.Join(",", o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}:{Source(p.Value)}")) + "}",
        JsonValue v when JsonValues.TypeOf(v) == "string" && v.GetValue<string>() is var s && s.StartsWith("{{", StringComparison.Ordinal) =>
            s.Contains("inputs.", StringComparison.Ordinal) ? (s.Contains("_text", StringComparison.Ordinal) ? "register_text" : "register")
            : s.Contains("nodes.", StringComparison.Ordinal) ? "step" : "literal",
        _ => "literal",
    };

    /// <summary>D_A = 1 − C_0.5 over atoms and D_C = 1 − C_0.1 over compounds, training against held.</summary>
    public static Divergence Dbca(IReadOnlyList<string> trainOutputs, IReadOnlyList<string> heldOutputs, ReplyInventory replies)
    {
        var (trainAtoms, trainCompounds) = Frequencies(trainOutputs, replies);
        var (heldAtoms, heldCompounds) = Frequencies(heldOutputs, replies);
        int unseenExamples = heldOutputs.Count(o => Structure(o, replies).Compounds.Any(c => !trainCompounds.ContainsKey(c)));
        return new Divergence(trainOutputs.Count, heldOutputs.Count, trainAtoms.Keys.Union(heldAtoms.Keys).Count(),
            trainCompounds.Keys.Union(heldCompounds.Keys).Count(),
            1 - Chernoff(trainAtoms, heldAtoms, AtomAlpha), 1 - Chernoff(trainCompounds, heldCompounds, CompoundAlpha),
            heldCompounds.Keys.Count(k => !trainCompounds.ContainsKey(k)), unseenExamples);
    }

    private static (Dictionary<string, int> Atoms, Dictionary<string, int> Compounds) Frequencies(IEnumerable<string> outputs, ReplyInventory replies)
    {
        var atoms = new Dictionary<string, int>(StringComparer.Ordinal);
        var compounds = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string output in outputs)
        {
            var (a, c) = Structure(output, replies);
            foreach (string x in a) atoms[x] = atoms.GetValueOrDefault(x) + 1;
            foreach (string x in c) compounds[x] = compounds.GetValueOrDefault(x) + 1;
        }
        return (atoms, compounds);
    }

    // ---- unseen cue words --------------------------------------------------------------------------------------------

    /// <summary>
    /// An unseen-cue split's audit: no training request may hold a held-only cue word as a token (the audit's
    /// normalisation), and every held request must hold one. <see cref="UnseenCueReport.LeakedWords"/> are the held-only
    /// words some training request holds, ordinal order.
    /// </summary>
    public static UnseenCueReport UnseenCues(IReadOnlyList<string> trainRequests, IReadOnlyList<string> heldRequests, IReadOnlyCollection<string> heldOnlyWords)
    {
        var words = new HashSet<string>(heldOnlyWords.SelectMany(OverlapAudit.Tokens), StringComparer.Ordinal);
        var leaked = new SortedSet<string>(StringComparer.Ordinal);
        int train = 0;
        foreach (string request in trainRequests)
        {
            var hits = OverlapAudit.Tokens(request).Where(words.Contains).ToList();
            if (hits.Count == 0) continue;
            train++;
            leaked.UnionWith(hits);
        }
        int held = heldRequests.Count(r => OverlapAudit.Tokens(r).Any(words.Contains));
        return new UnseenCueReport(words.Count, trainRequests.Count, train, heldRequests.Count, held, [.. leaked]);
    }

    /// <summary>The tokens of an example's frame: its request with every annotated value blanked, so a value's words
    /// (fresh in each pass's pools) don't count as cue words.</summary>
    public static IReadOnlyList<string> FrameTokens(Example e)
    {
        var chars = e.Request.ToCharArray();
        foreach (var v in e.Values)
            for (int i = v.Start; i < v.Start + v.Length; i++) chars[i] = ' ';
        return OverlapAudit.Tokens(new string(chars));
    }

    /// <summary>Each lexicon cue word (the words of a cue's fixed runs) with how many training requests hold it as a token.</summary>
    public static IReadOnlyDictionary<string, int> CueWordUse(DataSources sources, IEnumerable<string> trainRequests)
    {
        var words = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var cue in sources.Roles.Values.SelectMany(r => r.Cues))
            foreach (var piece in cue.Pieces.Where(p => !p.IsSlot))
                foreach (string w in OverlapAudit.Tokens(piece.Text)) words.TryAdd(w, 0);
        foreach (string request in trainRequests)
            foreach (string w in OverlapAudit.Tokens(request).Distinct(StringComparer.Ordinal))
                if (words.ContainsKey(w)) words[w]++;
        return words;
    }
}
