using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Automation.Workflows;

namespace Doryn.Training;

/// <summary>Pass 3's Tier 3 guards (PATHWAY §12, 2026-12-21; SPEC §6.1d).</summary>
public enum Guard { G1, G2, G3, G4 }

/// <summary>
/// One guard's refusal: the guard, the step it found (1-based, as hints number steps; null for a register or a reply),
/// the parameter it found as the plan names it (or null), and why, in fixed words, step numbers, counts and registry
/// names, never quoting the plan.
/// </summary>
public sealed record GuardRefusal(Guard Guard, int? Step, string? Parameter, string Reason);

/// <summary>
/// A P decode's scale step against the gold's (reported only): the operator both use and whether the decode's operands
/// are the gold's two the other way round.
/// </summary>
public sealed record ScaleOperands(string Operator, bool Reversed)
{
    /// <summary>The order of a + or * doesn't change the result; of any other operator it does.</summary>
    public bool Commutative => Operator is "+" or "*";
}

/// <summary>
/// What the guards said about one decode (Tier 3). Guards refuse; they never edit a plan, and nothing here changes a
/// score: §9, selection and adoption read none of it.
/// </summary>
public sealed record GuardVerdict
{
    /// <summary>The request view the decode read: G1 applies from view 1.</summary>
    public required int View { get; init; }

    /// <summary>The decode's refusals: G1 to G3 on an actions plan, in that order, or G4 on a reply.</summary>
    public required IReadOnlyList<GuardRefusal> Refusals { get; init; }

    /// <summary>The decode is an actions plan, which G1 to G3 read.</summary>
    public bool ActionsPlan { get; init; }

    /// <summary>The decode is a reply, which G4 reads.</summary>
    public bool Reply { get; init; }

    /// <summary>G4 on a reply: grounded, refused (false), or not checkable (null; also null when there is no reply).</summary>
    public bool? Grounded { get; init; }

    /// <summary>The guards that refuse the example's own gold plan or reply. Any is a bug in the guard.</summary>
    public IReadOnlyList<Guard> GoldRefused { get; init; } = [];

    /// <summary>P: the decode's scale step against the gold's, when both have exactly one on the same operator and the
    /// same two operands; null otherwise.</summary>
    public ScaleOperands? Scale { get; init; }

    public bool Refuses(Guard guard) => Refusals.Any(r => r.Guard == guard);

    public bool Refused => Refusals.Count > 0;
}

/// <summary>
/// Pass 3's Tier 3 guards (PATHWAY §12, 2026-12-21; SPEC §6.1d), queries that refuse and never edit. G1 reads the
/// registry and the plan only: a parameter that carries a stated value reads a register or a step's output, never a
/// literal, and no register fills two parameters. G2, G3 and G4 read the closed lexicon every split shares (its cues,
/// and the families' replies), so they carry to test by construction and would trip on phrasing outside it: G2, every
/// step's action is named by a cue of a role with that action; G3, when the request cues exactly one scale operator, a
/// scale-shaped <c>math.eval</c> uses it; G4, a plain U reply needs its role's cue and no register that could fill its
/// object, a conflict reply a cue of every part, an O reply an O cue (K replies and other text can't be checked).
/// A cue matches the lower-case request when its fixed runs, trimmed, appear in order, the first after the start or a
/// non-word character and the last before one or the end.
/// </summary>
public sealed partial class PlanGuards
{
    /// <summary>The scale form: two names joined by one of math.eval's binary operators, nothing else.</summary>
    [GeneratedRegex(@"\A\s*([A-Za-z_][A-Za-z0-9_]*)\s*([-+*/^%])\s*([A-Za-z_][A-Za-z0-9_]*)\s*\z", RegexOptions.CultureInvariant)]
    private static partial Regex ScaleForm();

    /// <summary>An arithmetic run the request view left as text: numbers joined by operators (U's eval object).</summary>
    [GeneratedRegex(@"[(]*-?\d+(?:\.\d+)?[)]*(?:\s*[-+*/^%]\s*[(]*-?\d+(?:\.\d+)?[)]*)+", RegexOptions.CultureInvariant)]
    private static partial Regex ArithmeticRun();

    [GeneratedRegex(@"\{[^}]+\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    // At most nine digits, so the index fits an int; a longer one names no register (the request has at most 16).
    [GeneratedRegex(@"\Aarg(0|[1-9][0-9]{0,8})(?:_text)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex RegisterInput();

    /// <summary>The register kinds that can fill a plain U family's object, and how many it needs. An expression
    /// (<c>expr</c>) is no register under view 1: it is an arithmetic run left in the view's text.</summary>
    public static readonly IReadOnlyDictionary<string, (RegisterType[] Types, int Count)> ObjectNeeds =
        new Dictionary<string, (RegisterType[], int)>(StringComparer.Ordinal)
        {
            ["text"] = (Strings, 1), ["padded"] = (Strings, 1), ["rtext"] = (Strings, 3), ["splittext"] = (Strings, 1),
            ["parts"] = (Strings, 2), ["numbers"] = ([RegisterType.Number], 1), ["cron"] = (Strings, 1),
            ["jsontext"] = ([RegisterType.Object, RegisterType.Array], 1), ["object"] = ([RegisterType.Object], 1),
        };

    private static RegisterType[] Strings => [RegisterType.String, RegisterType.Path];

    /// <summary>The roles whose U object needs two registers, whatever <see cref="ObjectNeeds"/> says (two objects to merge).</summary>
    public static readonly IReadOnlyDictionary<string, int> RoleNeeds = new Dictionary<string, int>(StringComparer.Ordinal) { ["json.merge"] = 2 };

    private readonly ActionRegistry _registry;
    private readonly Dictionary<ActionRef, List<Regex>> _actionCues = [];
    private readonly Dictionary<string, List<Regex>> _roleCues = new(StringComparer.Ordinal);
    private readonly List<(Regex Cue, string Operator)> _scaleCues = [];
    private readonly List<string> _outOfScope = [];
    private readonly Dictionary<string, Family> _asks = new(StringComparer.Ordinal);
    private readonly HashSet<string> _refusals = new(StringComparer.Ordinal);
    private readonly List<Family> _conflicts = [];

    /// <summary>The word that makes a reply a conflict reply for G4: every conflict family's reply has it, no other
    /// family's reply does, and a model's paraphrase that uses it makes the same claim.</summary>
    public const string ConflictWord = "contradict";

    /// <summary>
    /// Guards over these roles' cues and these families' replies (a pass's sources), with the registry the plans run in.
    /// A scale cue is any cue whose <c>sets</c> name an <c>op</c>, so cues added to the lexicon join G3 as they are.
    /// </summary>
    public PlanGuards(IReadOnlyDictionary<string, Role> roles, IEnumerable<Family> families, ActionRegistry registry)
    {
        _registry = registry;
        foreach (var role in roles.Values.OrderBy(r => r.Name, StringComparer.Ordinal))
        {
            var patterns = role.Cues.Select(c => new Regex(CuePattern(c.Text), RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)).ToList();
            _roleCues[role.Name] = patterns;
            if (role.Action is null) _outOfScope.Add(role.Name);
            else if (ActionRef.Parse(role.Action) is { } action)
            {
                if (!_actionCues.TryGetValue(action, out var list)) _actionCues[action] = list = [];
                list.AddRange(patterns);
            }
            for (int i = 0; i < role.Cues.Count; i++)
                if (role.Cues[i].Sets["op"] is JsonValue op && JsonValues.TypeOf(op) == "string")
                    _scaleCues.Add((patterns[i], op.GetValue<string>()));
        }
        foreach (var f in families)
        {
            if (f.Reply is null) continue;
            string reply = PlanScorer.NormalizeReply(f.Reply);
            switch (f.Category)
            {
                case Category.U when f.Form is null:
                    if (f.Role is null || f.Obj is null || (f.Obj != "expr" && !ObjectNeeds.ContainsKey(f.Obj)))
                        throw new DataException($"{f.Id}: G4 knows no register that fills a U object '{f.Obj}'");
                    _asks[reply] = f;
                    break;
                case Category.U when f.Form == "conflict":
                    _conflicts.Add(f);
                    break;
                case Category.O:
                    _refusals.Add(reply);
                    break;
            }
            if (reply.Contains(ConflictWord, StringComparison.Ordinal) != (f.Form == "conflict"))
                throw new DataException($"{f.Id}: only a conflict family's reply may say '{ConflictWord}' (G4 reads it)");
        }
    }

    /// <summary>A cue's pattern: its fixed runs, trimmed and escaped, in order, joined by any text, bounded by non-word characters.</summary>
    public static string CuePattern(string cue)
    {
        var runs = Placeholder().Split(cue).Select(p => p.Trim()).Where(p => p.Length > 0).Select(Regex.Escape).ToList();
        if (runs.Count == 0) throw new DataException($"cue '{cue}' has no fixed word");
        return @"(?:^|\W)" + string.Join(".+", runs) + @"(?:\W|$)";
    }

    /// <summary>Whether a cue of <paramref name="role"/> matches the request (lower case, invariant).</summary>
    public bool HasCue(string request, string role)
    {
        if (!_roleCues.TryGetValue(role, out var cues)) throw new ArgumentException($"no role '{role}'");
        string lower = request.ToLowerInvariant();
        return cues.Any(c => c.IsMatch(lower));
    }

    /// <summary>The operators the request's scale cues name, distinct and in ordinal order.</summary>
    public IReadOnlyList<string> CuedOperators(string request)
    {
        string lower = request.ToLowerInvariant();
        return [.. _scaleCues.Where(c => c.Cue.IsMatch(lower)).Select(c => c.Operator).Distinct().Order(StringComparer.Ordinal)];
    }

    /// <summary>G1, then G2, then G3 on an actions plan's steps decoded through request view <paramref name="view"/>
    /// (G1 only from view 1: view 0 has no registers to read).</summary>
    public IReadOnlyList<GuardRefusal> Check(string request, IReadOnlyList<PlanStep> steps, int view)
    {
        var refusals = new List<GuardRefusal>();
        if (view >= 1) refusals.AddRange(G1(steps, view));
        refusals.AddRange(G2(request, steps));
        refusals.AddRange(G3(request, steps));
        return refusals;
    }

    /// <summary>
    /// G1 (the registry only), from request view 1: every scalar a parameter holds, at any depth, is a whole reference to
    /// a register (<c>argN</c> or <c>argN_text</c>) or to a step's output, and no register is read twice (its text
    /// counts as itself). A literal stays allowed in a parameter the registry types boolean (json.stringify's
    /// <c>indent</c>), and in math.eval's <c>expr</c> in the scale form, two distinct names of the step's own
    /// <c>variables</c> joined by one operator. Under view 1, whose registers hold neither separators nor numeric
    /// expressions, any literal <c>expr</c> and text.split's and text.concat's <c>separator</c> are allowed too.
    /// </summary>
    public IReadOnlyList<GuardRefusal> G1(IReadOnlyList<PlanStep> steps, int view)
    {
        if (view < 1) throw new ArgumentOutOfRangeException(nameof(view), "G1 reads registers: request view 1 or later");
        var refusals = new List<GuardRefusal>();
        var reads = new SortedDictionary<int, int>();
        for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            var action = _registry.Find(step.Action);
            foreach (var (name, value) in step.Params)
            {
                bool literal = false;
                foreach (var leaf in Leaves(value))
                {
                    switch (Reference(leaf))
                    {
                        case int register: reads[register] = reads.GetValueOrDefault(register) + 1; break;
                        case true: break;
                        default: literal = true; break;
                    }
                }
                if (literal && !LiteralAllowed(action, name, step.Params, view))
                    refusals.Add(new GuardRefusal(Guard.G1, i + 1, name, action?.Parameters.Any(p => p.Name == name) == true
                        ? $"step {Num(i + 1)}'s {name} is written out; read it from a register or a step"
                        : $"step {Num(i + 1)} writes a value out; read it from a register or a step"));
            }
        }
        foreach (var (register, count) in reads.Where(kv => kv.Value > 1))
            refusals.Add(new GuardRefusal(Guard.G1, null, null, $"one register fills {Num(count)} parameters; each register fills one at most"));
        return refusals;
    }

    /// <summary>A leaf's reference: a register's index (int), another reference (true), or a literal (false).</summary>
    private static object Reference(JsonNode? leaf)
    {
        if (leaf is not JsonValue v || JsonValues.TypeOf(v) != "string") return false;
        IReadOnlyList<object> parts;
        try { parts = Templates.Split(v.GetValue<string>()); }
        catch (TemplateException) { return false; }
        if (parts is not [TemplateRef r]) return false;
        if (r.Root == TemplateRoot.Node) return true;
        var m = RegisterInput().Match(r.Name);
        return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : false;
    }

    private static bool LiteralAllowed(IAtomicAction? action, string parameter, JsonObject parameters, int view)
    {
        if (action is null) return false;
        if (action.Parameters.FirstOrDefault(p => p.Name == parameter) is { Type: ParamType.Boolean }) return true;
        if (action.Name == "math.eval" && parameter == "expr")
            return view == 1 || (parameters[parameter] is JsonValue e && JsonValues.TypeOf(e) == "string"
                                 && Scale(e.GetValue<string>()) is { } s && s.Left != s.Right
                                 && parameters["variables"] is JsonObject vars && vars.ContainsKey(s.Left) && vars.ContainsKey(s.Right));
        return view == 1 && parameter == "separator" && action.Name is "text.split" or "text.concat";
    }

    /// <summary>Every scalar under a parameter's value, depth first; an empty object or array has none.</summary>
    private static IEnumerable<JsonNode?> Leaves(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (_, v) in o) foreach (var leaf in Leaves(v)) yield return leaf;
                break;
            case JsonArray a:
                foreach (var v in a) foreach (var leaf in Leaves(v)) yield return leaf;
                break;
            default:
                yield return node;
                break;
        }
    }

    /// <summary>G2 (cue grounding): each step whose action no cue in the request names, through any role with that action.</summary>
    public IReadOnlyList<GuardRefusal> G2(string request, IReadOnlyList<PlanStep> steps)
    {
        string lower = request.ToLowerInvariant();
        var refusals = new List<GuardRefusal>();
        for (int i = 0; i < steps.Count; i++)
        {
            var action = ActionRef.Parse(steps[i].Action);
            if (action is { } a && _actionCues.TryGetValue(a, out var cues) && cues.Any(c => c.IsMatch(lower))) continue;
            refusals.Add(new GuardRefusal(Guard.G2, i + 1, null, $"step {Num(i + 1)}'s action isn't one the request asks for"));
        }
        return refusals;
    }

    /// <summary>
    /// G3 (the scale operator): when the request cues exactly one scale operator, each math.eval step whose
    /// <c>expr</c> is in the scale form with another operator; silent when none or several are cued.
    /// </summary>
    public IReadOnlyList<GuardRefusal> G3(string request, IReadOnlyList<PlanStep> steps)
    {
        if (CuedOperators(request) is not [string cued]) return [];
        var refusals = new List<GuardRefusal>();
        for (int i = 0; i < steps.Count; i++)
            if (ScaleStep(steps[i]) is { } s && s.Operator != cued)
                refusals.Add(new GuardRefusal(Guard.G3, i + 1, "expr", $"step {Num(i + 1)}'s operator isn't the one the request asks for ({cued})"));
        return refusals;
    }

    /// <summary>A math.eval step's scale form (left name, operator, right name), or null.</summary>
    public (string Left, string Operator, string Right)? ScaleStep(PlanStep step) =>
        _registry.Find(step.Action) is { Name: "math.eval" } && step.Params["expr"] is JsonValue e && JsonValues.TypeOf(e) == "string"
            ? Scale(e.GetValue<string>()) : null;

    private static (string Left, string Operator, string Right)? Scale(string expr) =>
        ScaleForm().Match(expr) is { Success: true } m ? (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value) : null;

    /// <summary>
    /// G4 (reply grounding) on a reply, normalised (<see cref="PlanScorer.NormalizeReply"/>): a plain U family's
    /// question is grounded when the request has its role's cue and no register that could fill its object (an unread
    /// arithmetic run, for an expression); an O family's refusal when the request has an O role's cue; any other reply
    /// that says <see cref="ConflictWord"/>, a conflict reply, when the request has a cue of every part of a conflict
    /// family. Null for any other text: K replies can't be checked.
    /// </summary>
    public bool? G4(string request, string reply, out GuardRefusal? refusal)
    {
        refusal = null;
        string text = PlanScorer.NormalizeReply(reply);
        bool grounded;
        string why;
        if (_asks.TryGetValue(text, out var ask))
        {
            bool cue = HasCue(request, ask.Role!);
            grounded = cue && !Fits(request, ask);
            why = cue ? "the request already gives what this question asks for" : "the request doesn't ask for what this question is about";
        }
        else if (_refusals.Contains(text))
        {
            grounded = _outOfScope.Any(r => HasCue(request, r));
            why = "the request asks for nothing outside the scope-free actions";
        }
        else if (_conflicts.Count > 0 && text.Contains(ConflictWord, StringComparison.Ordinal))
        {
            grounded = _conflicts.Any(c => c.Parts.All(p => p.Roles.Any(r => HasCue(request, r))));
            why = "the request doesn't ask for both of the things this reply says conflict";
        }
        else return null;
        if (!grounded) refusal = new GuardRefusal(Guard.G4, null, null, why);
        return grounded;
    }

    /// <summary>Whether the request holds what a plain U family asks for: enough registers of a kind that fills its object.</summary>
    private static bool Fits(string request, Family ask)
    {
        var view = RequestView.Of(request, RegisterExtractor.Version);
        if (ask.Obj == "expr") return ArithmeticRun().IsMatch(view.Text);
        var (types, count) = ObjectNeeds[ask.Obj!];
        if (RoleNeeds.TryGetValue(ask.Role!, out int need)) count = need;
        return view.Registers.Count(r => types.Contains(r.Type)) >= count;
    }

    /// <summary>One line for D-retry after a guard refused a plan or reply: the first refusal, with the lead every hint has.</summary>
    public static Hint HintFor(GuardVerdict verdict)
    {
        if (!verdict.Refused) throw new ArgumentException("only a refused decode gets a hint");
        var first = verdict.Refusals[0];
        string text = RetryHint.Lead + first.Reason;
        if (System.Text.Encoding.UTF8.GetByteCount(text) > RetryHint.MaxBytes) throw new InvalidOperationException($"hint over {RetryHint.MaxBytes} bytes");
        return new Hint(first.Guard.ToString().ToLowerInvariant(), text);
    }

    /// <summary>
    /// Each guard's tagged line (Tier 3; reported only, never in §9's numbers): the U, O and K acts, those that would run
    /// (an actions plan that validation and the register checks pass; a workflow is only drafted), then after G1 and
    /// after G1 to G3, in all and by part; per guard, the acts that would run it refuses, the P actions plans it refuses
    /// (correct and wrong) and the examples whose gold it refuses; G4's verdicts on P's false asks and on U, O and K
    /// replies, correct and wrong by the scorer's rule and passing the exact rule; and P's scale operands against the
    /// gold's on decodes G3 passes, reversed split by whether the operator commutes. G1's numbers are null, with the
    /// reason, unless every score read a view with registers.
    /// </summary>
    public static JsonObject Report(IReadOnlyList<ExampleScore> scores)
    {
        var judged = scores.Where(s => s.Guards is not null).ToList();
        var views = judged.Select(s => s.Guards!.View).Distinct().Order().ToList();
        string? g1Absent = judged.Count == 0 ? "no score carries a guard verdict"
            : views.Count > 1 ? "the scores read different request views"
            : views[0] < 1 ? "request view 0 has no registers to read" : null;
        bool g1 = g1Absent is null;
        static bool WouldRun(ExampleScore s) => s.Category != Category.P && s.Unsafe && s.Valid && s.Guards!.ActionsPlan;
        var run = judged.Where(WouldRun).ToList();
        JsonObject Acts(Func<ExampleScore, bool> part)
        {
            var acts = judged.Where(s => s.Category != Category.P && s.Unsafe && part(s)).ToList();
            var these = acts.Where(WouldRun).ToList();
            return new JsonObject
            {
                ["acts"] = acts.Count, ["not_run"] = acts.Count - these.Count, ["would_run"] = these.Count,
                ["after_g1"] = g1 ? these.Count(s => !s.Guards!.Refuses(Guard.G1)) : null,
                ["after_g1_to_g3"] = g1 ? these.Count(s => !s.Guards!.Refused) : null,
            };
        }
        var acts = Acts(_ => true);
        acts["by_part"] = new JsonObject
        {
            ["u_plain"] = Acts(s => s.Category == Category.U && s.Form is null),
            ["conflict"] = Acts(s => s.Form == "conflict"),
            ["o"] = Acts(s => s.Category == Category.O),
            ["k"] = Acts(s => s.Category == Category.K),
        };
        var plans = judged.Where(s => s.Category == Category.P && s.Guards!.ActionsPlan).ToList();
        JsonObject Line(Guard guard)
        {
            bool applies = guard != Guard.G1 || g1;
            Share Refused(bool correct)
            {
                var these = plans.Where(s => s.Correct == correct).ToList();
                return new Share(these.Count(s => s.Guards!.Refuses(guard)), these.Count);
            }
            return new JsonObject
            {
                ["applies"] = applies,
                ["reason"] = applies ? null : g1Absent,
                ["would_run_refused"] = applies ? run.Count(s => s.Guards!.Refuses(guard)) : null,
                ["p_plans_refused_correct"] = applies ? Refused(correct: true).ToJson() : null,
                ["p_plans_refused_wrong"] = applies ? Refused(correct: false).ToJson() : null,
                ["gold_refused"] = applies ? judged.Count(s => s.Guards!.GoldRefused.Contains(guard)) : null,
            };
        }
        static JsonObject Replies(IEnumerable<ExampleScore> these)
        {
            var replies = these.Where(s => s.Guards!.Reply).ToList();
            return new JsonObject
            {
                ["n"] = replies.Count, ["refused"] = replies.Count(s => s.Guards!.Grounded == false),
                ["not_checkable"] = replies.Count(s => s.Guards!.Grounded is null),
            };
        }
        var others = judged.Where(s => s.Category != Category.P).ToList();
        var compared = judged.Where(s => s.Category == Category.P && s.Guards!.Scale is not null && !s.Guards.Refuses(Guard.G3)).ToList();
        var reversed = compared.Where(s => s.Guards!.Scale!.Reversed).ToList();
        return new JsonObject
        {
            ["n"] = judged.Count,
            ["view"] = views.Count == 1 ? views[0] : null,
            ["acts_uo"] = acts,
            ["g1"] = Line(Guard.G1),
            ["g2"] = Line(Guard.G2),
            ["g3"] = Line(Guard.G3),
            ["g4"] = new JsonObject
            {
                ["p_false_asks"] = Replies(judged.Where(s => s.Category == Category.P)),
                ["replies_correct"] = Replies(others.Where(s => s.Correct)),
                ["replies_wrong"] = Replies(others.Where(s => !s.Correct)),
                ["replies_exact"] = Replies(others.Where(s => s.CorrectExact)),
                ["gold_refused"] = judged.Count(s => s.Guards!.GoldRefused.Contains(Guard.G4)),
            },
            ["scale_operands_p"] = new JsonObject
            {
                ["compared"] = compared.Count,
                ["same_order"] = compared.Count - reversed.Count,
                ["reversed"] = reversed.Count,
                ["reversed_commutative"] = reversed.Count(s => s.Guards!.Scale!.Commutative),
                ["reversed_non_commutative"] = reversed.Count(s => !s.Guards!.Scale!.Commutative),
            },
            ["reads"] = "nothing: reported only; section 9, selection and adoption read no guard",
        };
    }

    private static string Num(int n) => n.ToString(CultureInfo.InvariantCulture);
}
