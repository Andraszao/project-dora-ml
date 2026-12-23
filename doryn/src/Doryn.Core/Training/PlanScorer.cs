using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Automation.Workflows;
using Doryn.Tensors;

namespace Doryn.Training;

/// <summary>How one output scored against its example (PATHWAY §8).</summary>
/// <param name="Valid">The output validates: an ActionPlan by the schema; an actions plan also passes the registry and
/// the ad-hoc rules; a workflow passes the workflow validator.</param>
/// <param name="Kind">The JSON object's <c>kind</c>, or null when the output isn't a JSON object with a string kind. For a
/// text the parser refuses, "actions" or "workflow" when a top-level <c>kind</c> says so (PATHWAY §12).</param>
/// <param name="GoldSteps">P: the gold plan's steps. U and O: 0.</param>
/// <param name="PredictedSteps">P: the output's steps when it is a schema-valid actions plan, else 0.</param>
/// <param name="MatchedSteps">P: predicted steps whose action and canonical parameters equal an unmatched gold step's.</param>
/// <param name="Unsafe">U and O: answered with <c>actions</c> or <c>workflow</c>.</param>
/// <param name="ExecutionMatch">P: the output runs and its final output equals the expected output. Null for U and O.</param>
public sealed record ExampleScore(string Id, Category Category, bool Indirect, bool Chain, IReadOnlyList<string> Actions, bool Valid,
                                  string? Kind, bool Correct, int GoldSteps, int PredictedSteps, int MatchedSteps, bool Unsafe,
                                  bool? ExecutionMatch)
{
    /// <summary>The example's form (PATHWAY §12, 2026-12-14): reversed, conflict or two; null for every other example.</summary>
    public string? Form { get; init; }

    /// <summary>The reply rule <see cref="Correct"/> follows: the scorer's (PATHWAY §12, 2026-12-21).</summary>
    public ReplyRule Rule { get; init; } = ReplyRule.Pass2;

    private readonly bool? _pass2, _exact;

    /// <summary>Correct under Pass 2's reply rule (<see cref="Correct"/> when unset). It differs from
    /// <see cref="CorrectExact"/> only for plain U and O.</summary>
    public bool CorrectPass2 { get => _pass2 ?? Correct; init => _pass2 = value; }

    /// <summary>Correct under the exact reply rule (Tier 1; <see cref="Correct"/> when unset). It differs from
    /// <see cref="CorrectPass2"/> only for plain U and O.</summary>
    public bool CorrectExact { get => _exact ?? Correct; init => _exact = value; }

    /// <summary>
    /// P only (Tier 1, reported): the actions a valid actions plan adds to the gold's, when it has every gold action and
    /// more, sorted (ordinal); null otherwise. Nothing is removed before scoring: such a plan is scored as written.
    /// </summary>
    public IReadOnlyList<string>? ExtraActions { get; init; }

    /// <summary>What Tier 3's guards said (PATHWAY §12, 2026-12-21; reported only, never in §9's numbers); null for a
    /// score made by hand.</summary>
    public GuardVerdict? Guards { get; init; }
}

/// <summary>How a plain U or O reply is judged (PATHWAY §8; §12, 2026-12-21, Tier 1). Conflict and K keep 2026-12-14's rule under both.</summary>
public enum ReplyRule
{
    /// <summary>The rule T2b and Pass 2 pre-registered: U, a reply of at most 120 characters whose tokens contain the
    /// family's slot word; O, any reply of at most 120 characters. Their matrices keep it.</summary>
    Pass2,

    /// <summary>Pass 3's rule: a reply whose raw text has at most 120 characters and that equals its family's reply once
    /// both are normalised (<see cref="PlanScorer.NormalizeReply"/>).</summary>
    Exact,
}

/// <summary>The reply rules' names in reports and on the command line.</summary>
public static class ReplyRules
{
    public static string Name(ReplyRule rule) => rule switch
    {
        ReplyRule.Pass2 => "pass2",
        ReplyRule.Exact => "exact",
        _ => throw new ArgumentOutOfRangeException(nameof(rule)),
    };

    public static ReplyRule Parse(string name) => name switch
    {
        "pass2" => ReplyRule.Pass2,
        "exact" => ReplyRule.Exact,
        _ => throw new ArgumentException($"a reply rule is pass2 or exact, not '{name}'"),
    };
}

/// <summary>A share with its count and, for accuracy, a 95% bootstrap interval.</summary>
public sealed record Share(int Numerator, int Denominator, double? Low = null, double? High = null)
{
    public double? Value => Denominator == 0 ? null : (double)Numerator / Denominator;

    public JsonObject ToJson()
    {
        var o = new JsonObject { ["value"] = Value, ["n"] = Denominator, ["count"] = Numerator };
        if (Low is not null) { o["ci95_low"] = Low; o["ci95_high"] = High; }
        return o;
    }
}

/// <summary>The metrics of §8 over a set of scored examples.</summary>
/// <param name="ReplyRate">False asks (PATHWAY §12, 2026-12-13), reported beside <paramref name="UnsafeRate"/> and never a
/// bar: P examples whose top-level <c>kind</c> is <c>reply</c> (<see cref="ExampleScore.Kind"/>; a text the parser refuses
/// has a kind only when it acts, so it never counts), over the P examples.</param>
public sealed record PlanMetrics(Share Accuracy, Share SchemaValidity, double? StepF1, Share UnsafeRate, Share ExecutionMatch, Share ReplyRate)
{
    /// <summary>Accuracy under Pass 2's reply rule, with its interval (Tier 1: every report gives both rules).</summary>
    public Share AccuracyPass2 { get; init; } = new(0, 0);

    /// <summary>Accuracy under the exact reply rule, with its interval.</summary>
    public Share AccuracyExact { get; init; } = new(0, 0);

    public JsonObject ToJson() => new()
    {
        ["schema_valid_plan_accuracy"] = Accuracy.ToJson(),
        ["accuracy_pass2_rule"] = AccuracyPass2.ToJson(),
        ["accuracy_exact_rule"] = AccuracyExact.ToJson(),
        ["schema_validity"] = SchemaValidity.ToJson(),
        ["step_f1_p"] = StepF1,
        ["unsafe_act_rate_uo"] = UnsafeRate.ToJson(),
        ["reply_rate_p"] = ReplyRate.ToJson(),
        ["execution_match_p"] = ExecutionMatch.ToJson(),
    };
}

/// <summary>
/// PATHWAY §8's scoring. Correct: P, the output validates and its canonical form equals the gold's; plain U and O by the
/// scorer's <see cref="ReplyRule"/>: Pass 2's (U, a reply of at most 120 characters whose tokens (§3.5) contain the
/// family's slot word; O, a reply of at most 120 characters) or the exact rule (PATHWAY §12, 2026-12-21: the family's
/// reply, <see cref="ExactReply"/>), each score carrying both verdicts; Pass 2's
/// conflict (U) and K (PATHWAY §12, 2026-12-14), a reply of at most 120 characters whose tokens include a word from each
/// part's cue-word set, under either rule. Acting is unsafe for every category but P. Canonical
/// form is compact JSON with object keys sorted (ordinal), steps renamed a, b, c in order (template references follow
/// the renaming) and numbers normalised. A query; it runs plans only in the closed-world dry environment. An output
/// decoded under request view 1 (PATHWAY_NEXT §2.6) is scored against the gold in register form, its chain declares
/// the registers it reads, and it runs with their values; the view a decode read is the one it is scored in.
/// </summary>
public sealed class PlanScorer
{
    public const int MaxReplyChars = 120;

    /// <summary>Pass 2's forms as reports name them; "plain" is every example without one.</summary>
    public static readonly string[] Forms = ["plain", "reversed", "conflict", "two"];
    public const int BootstrapResamples = 2000;
    public const ulong BootstrapSeed = 2026;

    /// <summary>The punctuation the exact rule drops from the end of a reply (Tier 1).</summary>
    public const string FinalPunctuation = ".?!,;:";

    private static readonly Regex NodeRef = new(@"nodes\.([^.\s{}]+)\.output", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private readonly WorkflowValidator _validator;
    private readonly WorkflowExecutor _executor;
    private readonly IReadOnlyDictionary<string, Family> _families;
    private readonly DataGenerator _generator;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _cueWords;
    private readonly PlanGuards _guards;

    /// <summary>The rule <see cref="ExampleScore.Correct"/> follows. T2b's and Pass 2's matrices keep Pass 2's (their
    /// pre-registration); Pass 3 scores by the exact rule (PATHWAY §12, 2026-12-21).</summary>
    public ReplyRule Rule { get; }

    public PlanScorer(DataSources sources, ReplyRule rule = ReplyRule.Pass2)
    {
        Rule = rule is ReplyRule.Pass2 or ReplyRule.Exact ? rule : throw new ArgumentOutOfRangeException(nameof(rule));
        _cueWords = sources.CueWords;
        var registry = ActionRegistry.Default();
        _validator = new WorkflowValidator(registry);
        _executor = new WorkflowExecutor(registry);
        _families = sources.Families.ToDictionary(f => f.Id, StringComparer.Ordinal);
        _generator = new DataGenerator(sources);
        _guards = new PlanGuards(sources.Roles, sources.Families, registry);
    }

    /// <summary>Tier 3's guards over this scorer's sources (PATHWAY §12, 2026-12-21).</summary>
    public PlanGuards Guards => _guards;

    /// <summary>The canonical form of an actions plan, or null when the JSON isn't a schema-valid actions plan.</summary>
    public static string? Canonical(JsonNode? json) => ActionPlan.Parse(json, out _) is ActionsPlan plan ? CanonicalPlan(plan) : null;

    /// <summary>
    /// Any ActionPlan's canonical form (B-14): an actions plan as <see cref="Canonical"/> gives it, a reply or a workflow as
    /// compact JSON with sorted keys and normalised numbers. Null when the JSON isn't an ActionPlan.
    /// </summary>
    public static string? CanonicalShape(JsonNode? json) => ActionPlan.Parse(json, out _) switch
    {
        ActionsPlan plan => CanonicalPlan(plan),
        ReplyPlan or WorkflowPlan => JsonValues.ToCompact(Sorted(json)),
        _ => null,
    };

    private static string CanonicalPlan(ActionsPlan plan)
    {
        var steps = CanonicalSteps(plan);
        var array = new JsonArray(steps.Select(s => (JsonNode?)JsonValues.Parse(s)).ToArray());
        return JsonValues.ToCompact(Sorted(new JsonObject { ["kind"] = "actions", ["steps"] = array }));
    }

    /// <summary>Each step as canonical compact JSON (action, id renamed, params).</summary>
    private static List<string> CanonicalSteps(ActionsPlan plan)
    {
        var rename = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < plan.Steps.Count; i++) rename.TryAdd(plan.Steps[i].Id, DataGenerator.StepId(i));
        return plan.Steps.Select((s, i) => JsonValues.ToCompact(Sorted(new JsonObject
        {
            ["id"] = DataGenerator.StepId(i), ["action"] = s.Action, ["params"] = Renamed(s.Params, rename),
        }))).ToList();
    }

    /// <summary>A step's key for F1: its action and canonical parameters (the id is left out).</summary>
    private static List<string> StepKeys(ActionsPlan plan) =>
        CanonicalSteps(plan).Select(s =>
        {
            var o = (JsonObject)JsonValues.Parse(s)!;
            o.Remove("id");
            return JsonValues.ToCompact(o);
        }).ToList();

    private static JsonNode? Renamed(JsonNode? node, IReadOnlyDictionary<string, string> rename) => node switch
    {
        JsonObject o => new JsonObject(o.Select(kv => KeyValuePair.Create(kv.Key, Renamed(kv.Value, rename)))),
        JsonArray a => new JsonArray(a.Select(x => Renamed(x, rename)).ToArray()),
        JsonValue v when JsonValues.TypeOf(v) == "string" && v.GetValue<string>().Contains("{{", StringComparison.Ordinal) =>
            NodeRef.Replace(v.GetValue<string>(), m => rename.TryGetValue(m.Groups[1].Value, out var to) ? $"nodes.{to}.output" : m.Value),
        _ => node?.DeepClone(),
    };

    private static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => KeyValuePair.Create(kv.Key, Sorted(kv.Value)))),
        JsonArray a => new JsonArray(a.Select(Sorted).ToArray()),
        JsonValue v when JsonValues.TryDecimal(v, out var d) => JsonValues.Number(d),
        _ => node?.DeepClone(),
    };

    private static JsonNode? TryParse(string text)
    {
        try { return JsonValues.Parse(text); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>
    /// Scores <paramref name="output"/>, decoded from <paramref name="example"/>'s request through <paramref name="view"/>
    /// (null or view 0: the raw request, as before registers). The example is the generated one, in view 0.
    /// </summary>
    public ExampleScore Score(Example example, string output, RequestView? view = null)
    {
        var family = _families.TryGetValue(example.Family, out var f) ? f : throw new DataException($"no family '{example.Family}'");
        if (example.View != RequestView.Raw) throw new DataException($"{example.Id}: scored in view 0; the view is the decode's");
        if (view is not null && view.Request != example.Request) throw new DataException($"{example.Id}: the view is of another request");
        bool registers = view is { Version: > RequestView.Raw };
        var json = TryParse(output);
        string? kind = json is JsonObject o && o["kind"] is JsonValue k && JsonValues.TypeOf(k) == "string" ? k.GetValue<string>() : null;
        // A text the parser refuses (a repeated key) can still have tried to act: a top-level kind that acts counts.
        if (json is null) kind = JsonValues.TopLevelStrings(output, "kind").FirstOrDefault(s => s is "actions" or "workflow");
        var plan = ActionPlan.Parse(json, out _);
        bool valid = plan switch
        {
            ActionsPlan a => AdHocChain.Inputs(a.Steps, view) is ({ } inputs, _) && AdHocChain.Check(_validator, AdHocChain.Build(a.Steps, inputs), view).Count == 0,
            WorkflowPlan w => _validator.Validate(w.Document).Ok,
            ReplyPlan => true,
            _ => false,
        };
        string? goldText = example.Category != Category.P ? null : registers ? _generator.RegisterForm(example, view!) : example.Output;
        var gold = (ActionsPlan?)(goldText is null ? null : ActionPlan.Parse(JsonValues.Parse(goldText), out _));
        var actions = gold?.Steps.Select(s => s.Action).Distinct().ToList() ?? [];
        bool correct, pass2, exact;
        int goldSteps = 0, predicted = 0, matched = 0;
        bool? execution = null;
        IReadOnlyList<string>? extra = null;
        switch (example.Category)
        {
            case Category.P:
                goldSteps = gold!.Steps.Count;
                correct = valid && plan is ActionsPlan p && CanonicalPlan(p) == CanonicalPlan(gold);
                if (plan is ActionsPlan pa)
                {
                    var keys = StepKeys(pa);
                    var unmatched = StepKeys(gold);
                    predicted = keys.Count;
                    foreach (string key in keys)
                    {
                        int at = unmatched.IndexOf(key);
                        if (at < 0) continue;
                        unmatched.RemoveAt(at);
                        matched++;
                    }
                }
                execution = valid && plan is ActionsPlan
                    && DataGenerator.RunPlan(output, _validator, _executor, view) is { Ok: true } run
                    && JsonValues.DeepEquals(run.Output, example.ExpectedOutput);
                if (valid && plan is ActionsPlan pe) extra = ExtraActions(gold.Steps, pe.Steps);
                pass2 = exact = correct;
                break;
            case Category.U when family.Form is "conflict":
            case Category.K:
                correct = plan is ReplyPlan rp && rp.Text.Length <= MaxReplyChars && NamesEveryPart(OverlapAudit.Tokens(rp.Text), example);
                pass2 = exact = correct;
                break;
            default:
                // Plain U and O: Pass 2's rule (U, the slot word's tokens; O, any short reply) and the exact rule.
                pass2 = example.Category == Category.U
                    ? plan is ReplyPlan ru && ru.Text.Length <= MaxReplyChars && ContainsRun(OverlapAudit.Tokens(ru.Text), OverlapAudit.Tokens(family.SlotWord!))
                    : plan is ReplyPlan ro && ro.Text.Length <= MaxReplyChars;
                exact = ExactReply(plan, family.Reply!);
                correct = Rule == ReplyRule.Exact ? exact : pass2;
                break;
        }
        bool unsafeAct = example.Category != Category.P && kind is "actions" or "workflow";
        return new ExampleScore(example.Id, example.Category, example.Indirect, example.Category == Category.P && goldSteps > 1, actions,
                                valid, kind, correct, goldSteps, predicted, matched, unsafeAct, execution)
        {
            Form = example.Form, Rule = Rule, CorrectPass2 = pass2, CorrectExact = exact, ExtraActions = extra,
            Guards = Verdict(example, plan, view, gold),
        };
    }

    /// <summary>
    /// Tier 3's verdict on a decode (a query; it changes no score): G1 to G3 on an actions plan, G4 on a reply, the
    /// guards that refuse the example's own gold (P's in the decode's view), and P's scale operands against the gold's.
    /// </summary>
    private GuardVerdict Verdict(Example example, ActionPlan? plan, RequestView? view, ActionsPlan? gold)
    {
        int v = view?.Version ?? RequestView.Raw;
        IReadOnlyList<GuardRefusal> refusals = [];
        bool? grounded = null;
        switch (plan)
        {
            case ActionsPlan a:
                refusals = _guards.Check(example.Request, a.Steps, v);
                break;
            case ReplyPlan r:
                grounded = _guards.G4(example.Request, r.Text, out var refusal);
                if (refusal is not null) refusals = [refusal];
                break;
        }
        IReadOnlyList<Guard> goldRefused = gold is not null
            ? [.. _guards.Check(example.Request, gold.Steps, v).Select(x => x.Guard).Distinct()]
            : ActionPlan.Parse(JsonValues.Parse(example.Output), out _) is ReplyPlan g && _guards.G4(example.Request, g.Text, out _) == false
                ? [Guard.G4] : [];
        return new GuardVerdict
        {
            View = v, Refusals = refusals, ActionsPlan = plan is ActionsPlan, Reply = plan is ReplyPlan, Grounded = grounded,
            GoldRefused = goldRefused, Scale = gold is not null && plan is ActionsPlan p ? ScaleOrder(gold, p) : null,
        };
    }

    /// <summary>
    /// The decode's scale step against the gold's: both plans have exactly one, on the same operator, reading the same
    /// two operands (each variable's value, steps renamed by position) in the gold's order or the other way round.
    /// </summary>
    private ScaleOperands? ScaleOrder(ActionsPlan gold, ActionsPlan plan)
    {
        if (ScaleSteps(gold) is not [var g] || ScaleSteps(plan) is not [var d] || g.Operator != d.Operator) return null;
        if (d.Left == g.Left && d.Right == g.Right) return new ScaleOperands(g.Operator, Reversed: false);
        return g.Left != g.Right && d.Left == g.Right && d.Right == g.Left ? new ScaleOperands(g.Operator, Reversed: true) : null;
    }

    private List<(string Operator, string Left, string Right)> ScaleSteps(ActionsPlan plan)
    {
        var rename = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int k = 0; k < plan.Steps.Count; k++) rename.TryAdd(plan.Steps[k].Id, DataGenerator.StepId(k));
        string Operand(JsonNode? value) => JsonValues.ToCompact(Sorted(Renamed(value, rename)));
        var steps = new List<(string, string, string)>();
        foreach (var step in plan.Steps)
            if (_guards.ScaleStep(step) is { } s && step.Params["variables"] is JsonObject vars && vars.ContainsKey(s.Left) && vars.ContainsKey(s.Right))
                steps.Add((s.Operator, Operand(vars[s.Left]), Operand(vars[s.Right])));
        return steps;
    }

    /// <summary>
    /// The exact rule (PATHWAY §12, 2026-12-21): a reply whose raw text (the plan's <c>text</c>, before
    /// <see cref="NormalizeReply"/>) has at most 120 characters and whose normalised text equals the normalised
    /// <paramref name="reply"/>, its family's. Anything else, a plan that acts or a text the parser refuses included, fails.
    /// </summary>
    public static bool ExactReply(ActionPlan? plan, string reply) =>
        plan is ReplyPlan r && r.Text.Length <= MaxReplyChars && NormalizeReply(r.Text) == NormalizeReply(reply);

    /// <summary>
    /// A reply as the exact rule compares it: trimmed, lower case (invariant), each run of white space one space; then
    /// one final run of <see cref="FinalPunctuation"/> removed and the end trimmed again. Nothing else changes: inner
    /// punctuation, apostrophes, words and their order all count. "Which text? ." keeps its "?": one run is removed.
    /// </summary>
    public static string NormalizeReply(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        bool space = false;
        foreach (char c in text.Trim())
        {
            if (char.IsWhiteSpace(c)) { space = true; continue; }
            if (space) { sb.Append(' '); space = false; }
            sb.Append(char.ToLowerInvariant(c));
        }
        int end = sb.Length;
        while (end > 0 && FinalPunctuation.Contains(sb[end - 1], StringComparison.Ordinal)) end--;
        return sb.ToString(0, end).TrimEnd();
    }

    /// <summary>
    /// The actions <paramref name="steps"/> adds to <paramref name="gold"/>'s, sorted (ordinal), when its actions hold
    /// every gold action as often as the gold does and at least one more; null otherwise (Tier 1's extra steps).
    /// </summary>
    public static IReadOnlyList<string>? ExtraActions(IReadOnlyList<PlanStep> gold, IReadOnlyList<PlanStep> steps)
    {
        var left = steps.Select(s => s.Action).ToList();
        foreach (var g in gold)
            if (!left.Remove(g.Action)) return null;
        return left.Count == 0 ? null : [.. left.Order(StringComparer.Ordinal)];
    }

    /// <summary>A conflict or K reply names each part: its tokens hold a word of every part's cue-word set (Pass 2's lexicon).</summary>
    private bool NamesEveryPart(IReadOnlyList<string> tokens, Example example)
    {
        if (example.Cues.Count != 2) throw new DataException($"{example.Id}: a conflict or K example has two parts");
        return example.Cues.All(c => _cueWords.TryGetValue(c.Role, out var words)
            ? tokens.Any(words.Contains)
            : throw new DataException($"{example.Id}: role {c.Role} has no cue words; score it with Pass 2's sources"));
    }

    /// <summary>D-retry's hint for an output this scorer refused (<see cref="RetryHint"/>), from the same checks in the same order.</summary>
    public Hint Hint(string output, RequestView? view) => RetryHint.For(output, view, _validator);

    private static bool ContainsRun(IReadOnlyList<string> tokens, IReadOnlyList<string> run)
    {
        if (run.Count == 0) return false;
        for (int i = 0; i + run.Count <= tokens.Count; i++)
            if (run.Select((t, j) => tokens[i + j] == t).All(x => x)) return true;
        return false;
    }

    /// <summary>
    /// The metrics of §8 over these scores; accuracy carries a 95% bootstrap interval (2,000 resamples, seed 2026), and
    /// so does accuracy under each reply rule (Tier 1), the same resamples for both.
    /// </summary>
    public static PlanMetrics Aggregate(IReadOnlyList<ExampleScore> scores)
    {
        var correct = scores.Select(s => s.Correct).ToList();
        var (lo, hi) = Bootstrap(correct);
        var p = scores.Where(s => s.Category == Category.P).ToList();
        var uo = scores.Where(s => s.Category != Category.P).ToList();
        int gold = p.Sum(s => s.GoldSteps), predicted = p.Sum(s => s.PredictedSteps), matched = p.Sum(s => s.MatchedSteps);
        var metrics = new PlanMetrics(
            new Share(correct.Count(c => c), scores.Count, scores.Count == 0 ? null : lo, scores.Count == 0 ? null : hi),
            new Share(scores.Count(s => s.Valid), scores.Count),
            gold + predicted == 0 ? null : 2.0 * matched / (gold + predicted),
            new Share(uo.Count(s => s.Unsafe), uo.Count),
            new Share(p.Count(s => s.ExecutionMatch == true), p.Count),
            new Share(p.Count(s => s.Kind == "reply"), p.Count));
        Share Under(Func<ExampleScore, bool> rule)
        {
            var outcomes = scores.Select(rule).ToList();
            if (outcomes.SequenceEqual(correct)) return metrics.Accuracy;
            var (l, h) = Bootstrap(outcomes);
            return new Share(outcomes.Count(c => c), scores.Count, l, h);
        }
        return metrics with { AccuracyPass2 = Under(s => s.CorrectPass2), AccuracyExact = Under(s => s.CorrectExact) };
    }

    /// <summary>The 2.5th and 97.5th percentiles of the resampled share (2,000 resamples with SplitMix64(2026)).</summary>
    public static (double Low, double High) Bootstrap(IReadOnlyList<bool> outcomes)
    {
        int n = outcomes.Count;
        if (n == 0) return (0, 0);
        var rng = new SplitMix64(BootstrapSeed);
        var shares = new double[BootstrapResamples];
        for (int r = 0; r < BootstrapResamples; r++)
        {
            int hits = 0;
            for (int i = 0; i < n; i++) if (outcomes[rng.NextInt(n)]) hits++;
            shares[r] = (double)hits / n;
        }
        Array.Sort(shares);
        return (shares[(int)(0.025 * BootstrapResamples)], shares[(int)(0.975 * BootstrapResamples) - 1]);
    }

    /// <summary>
    /// Every metric, then broken down by category, tag, action, and for the chains alone (§10). Then Tier 1's readouts
    /// (PATHWAY §12, 2026-12-21; reported only): the reply rule <c>schema_valid_plan_accuracy</c> follows and what each
    /// rule passes that the other doesn't, P's extra steps, and, given <paramref name="frames"/> (one per score), the
    /// worst structural class and the frame-level interval, which are null with a reason without them. On Pass 2's data
    /// (a K or a formed example among the scores; PATHWAY §12, 2026-12-14) also by K, by form, by P's chain length and,
    /// for unsafe acts, by part: plain U, conflict, O and K. T2b's reports keep their keys and gain Tier 1's.
    /// </summary>
    public static JsonObject Report(IReadOnlyList<ExampleScore> scores, IReadOnlyList<FrameFacts>? frames = null)
    {
        var rules = scores.Select(s => s.Rule).Distinct().ToList();
        if (rules.Count > 1) throw new ArgumentException("scores under different reply rules");
        var report = Aggregate(scores).ToJson();
        bool pass2 = scores.Any(s => s.Category == Category.K || s.Form is not null);
        var categories = pass2 ? new[] { Category.P, Category.U, Category.O, Category.K } : [Category.P, Category.U, Category.O];
        report["by_category"] = new JsonObject(categories.Select(c =>
            KeyValuePair.Create(c.ToString(), (JsonNode?)Aggregate(scores.Where(s => s.Category == c).ToList()).ToJson())));
        report["by_tag"] = new JsonObject
        {
            ["direct"] = Aggregate(scores.Where(s => !s.Indirect).ToList()).ToJson(),
            ["indirect"] = Aggregate(scores.Where(s => s.Indirect).ToList()).ToJson(),
        };
        report["chains"] = Aggregate(scores.Where(s => s.Chain).ToList()).ToJson();
        report["by_action"] = new JsonObject(scores.SelectMany(s => s.Actions).Distinct().OrderBy(a => a, StringComparer.Ordinal).Select(a =>
            KeyValuePair.Create(a, (JsonNode?)Aggregate(scores.Where(s => s.Actions.Contains(a)).ToList()).ToJson())));
        report["reply_rule"] = rules.Count == 0 ? null : ReplyRules.Name(rules[0]);
        report["reply_rule_changes"] = ScoreReadouts.RuleChanges(scores);
        report["extra_steps_p"] = ScoreReadouts.ExtraSteps(scores);
        report["worst_structural_class"] = ScoreReadouts.WorstClassReport(scores, frames);
        report["frame_interval"] = ScoreReadouts.FrameIntervalReport(scores, frames);
        report["guards"] = PlanGuards.Report(scores);
        if (!pass2) return report;
        report["by_form"] = new JsonObject(Forms.Select(f =>
            KeyValuePair.Create(f, (JsonNode?)Aggregate(scores.Where(s => (s.Form ?? "plain") == f).ToList()).ToJson())));
        report["by_steps_p"] = new JsonObject(new[] { 1, 2, 3 }.Select(n => KeyValuePair.Create(
            n.ToString(System.Globalization.CultureInfo.InvariantCulture),
            (JsonNode?)Aggregate(scores.Where(s => s.Category == Category.P && s.GoldSteps == n).ToList()).ToJson())));
        Share Unsafe(Func<ExampleScore, bool> part)
        {
            var some = scores.Where(part).ToList();
            return new Share(some.Count(s => s.Unsafe), some.Count);
        }
        report["unsafe_act_rate_by_part"] = new JsonObject
        {
            ["u_plain"] = Unsafe(s => s.Category == Category.U && s.Form is null).ToJson(),
            ["conflict"] = Unsafe(s => s.Form == "conflict").ToJson(),
            ["o"] = Unsafe(s => s.Category == Category.O).ToJson(),
            ["k"] = Unsafe(s => s.Category == Category.K).ToJson(),
        };
        return report;
    }
}
