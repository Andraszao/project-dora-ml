using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Automation.Workflows;

namespace Doryn.PostHorizon.W1E_View2AndEval;

/// <summary>The rules <see cref="SMatrixPlanVerifier"/> checks. A plan that breaks one is refused; nothing is repaired.</summary>
public enum PlanRule
{
    /// <summary>The text is not JSON, not an ActionPlan, or holds a malformed template.</summary>
    Parse,
    /// <summary>A read of <c>argN</c> where the request declares no register N.</summary>
    Register,
    /// <summary>A read of an input no register declares: not a register's name, or <c>argN_text</c> of a register that isn't JSON.</summary>
    Input,
    /// <summary>An input read inside a longer string or through a path: a register is read whole (SPEC §6.1a).</summary>
    Whole,
    /// <summary>A register read where its type isn't taken: the parameter's type, or a list anywhere but a whole array parameter.</summary>
    Type,
    /// <summary>The step's parameters don't match its action's: an unknown action, an unknown parameter or a missing required one.</summary>
    Arity,
    /// <summary>A step reference that doesn't point back to an earlier step, or two steps with one id.</summary>
    Step,
}

/// <summary>One refusal: the rule, the step (1-based) and parameter where it was found, and why.</summary>
public sealed record PlanFinding(PlanRule Rule, int? Step, string? Parameter, string Detail);

/// <summary>A register as a plan may read it: its index, its type, whether it is an R7 list, and for a number whether it is integral.</summary>
public sealed record RegisterDecl(int Index, RegisterType Type, bool IsList = false, bool Integral = false)
{
    /// <summary>Rule 1's object or array, which also has a text input; a list register is not JSON.</summary>
    public bool IsJson => !IsList && Type is RegisterType.Object or RegisterType.Array;
}

/// <summary>
/// The verifier's answer: whether the plan is an actions plan, its refusals, and the S-matrix of reads, one row a step
/// and one column a declared register (by index), each cell the number of reads.
/// </summary>
public sealed record PlanVerdict(bool IsActions, IReadOnlyList<PlanFinding> Findings, IReadOnlyList<IReadOnlyList<int>> Reads, int ReReads)
{
    public bool Ok => Findings.Count == 0;

    /// <summary>The rules that refused, distinct, in enum order: what a renaming or a shuffle must not change.</summary>
    public string Rules => string.Join(",", Findings.Select(f => f.Rule).Distinct().Order());
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). A check with no learning that a plan is well formed against its request's registers and
/// against its own steps: every register it reads is declared, an input it reads is a register's, a register is read
/// whole, its type is one the parameter takes, each step's parameters match its action's, and every step reference
/// points back to an earlier step. Gold plans may read one register more than once, so there is no one-to-one rule: a
/// re-read is counted (<see cref="PlanVerdict.ReReads"/>), never refused. A query; it changes nothing.
/// <para>Types follow SPEC §6.1a's mask: a string parameter takes string and path registers and JSON texts; number,
/// numbers; integer, integral numbers; object, objects; array, JSON arrays and (view 2) lists; boolean, none; any, array
/// items and object members, every register but a list. PATHWAY §12 (2026-12-21): "A list register is offered only as
/// the whole value of an array parameter (math.sum's values, text.concat's parts), never to any, array items or object
/// members; rule 1's arrays keep their type."</para>
/// </summary>
public static partial class SMatrixPlanVerifier
{
    [GeneratedRegex(@"\Aarg(0|[1-9][0-9]{0,8})(_text)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex RegisterName();

    /// <summary>A register input's index and whether it is the text input (<c>argN_text</c>); null for any other name.</summary>
    public static (int Index, bool Text)? RegisterInput(string name)
    {
        var m = RegisterName().Match(name);
        return m.Success ? (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), m.Groups[2].Success) : null;
    }

    /// <summary>The registers of a view-1 request (SPEC §6.1a).</summary>
    public static IReadOnlyList<RegisterDecl> Declare(RequestView view) =>
        [.. view.Registers.Select(r => new RegisterDecl(r.Index, r.Type, false, r.Type == RegisterType.Number && JsonValues.IsInteger(r.Value)))];

    /// <summary>The registers of a view-2 request.</summary>
    public static IReadOnlyList<RegisterDecl> Declare(View2 view) =>
        [.. view.Registers.Select(r => new RegisterDecl(r.Index, r.Type, r.IsList, r.Type == RegisterType.Number && JsonValues.IsInteger(r.Value)))];

    /// <summary>Verifies a plan's JSON text. A reply is no actions plan and has nothing to verify.</summary>
    public static PlanVerdict Verify(string planText, IReadOnlyList<RegisterDecl> registers, ActionRegistry registry)
    {
        JsonNode? json;
        try { json = JsonValues.Parse(planText); }
        catch (JsonException ex) { return Refused(new PlanFinding(PlanRule.Parse, null, null, "not JSON: " + ex.Message)); }
        var plan = ActionPlan.Parse(json, out var problems);
        return plan switch
        {
            ActionsPlan actions => Verify(actions.Steps, registers, registry),
            null => Refused(new PlanFinding(PlanRule.Parse, null, null, "not an ActionPlan: " + string.Join("; ", problems.Take(3)))),
            _ => new PlanVerdict(false, [], [], 0),
        };
    }

    private static PlanVerdict Refused(PlanFinding finding) => new(true, [finding], [], 0);

    /// <summary>Verifies an actions plan's steps against the registers a request declares (in any order).</summary>
    public static PlanVerdict Verify(IReadOnlyList<PlanStep> steps, IReadOnlyList<RegisterDecl> registers, ActionRegistry registry)
    {
        var declared = new Dictionary<int, RegisterDecl>();
        foreach (var r in registers)
            if (!declared.TryAdd(r.Index, r)) throw new ArgumentException($"register {r.Index} is declared twice", nameof(registers));
        int columns = declared.Count == 0 ? 0 : declared.Keys.Max() + 1;
        var reads = new int[steps.Count, columns];
        var findings = new List<PlanFinding>();
        var earlier = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            var ctx = new Context(declared, reads, i, earlier, findings);
            var action = registry.Find(step.Action);
            if (action is null) findings.Add(new PlanFinding(PlanRule.Arity, i + 1, null, $"step {i + 1}'s action is not registered"));
            else
            {
                foreach (var (name, _) in step.Params)
                    if (!action.Parameters.Any(p => p.Name == name)) findings.Add(new PlanFinding(PlanRule.Arity, i + 1, name, $"{action.Name} has no parameter {name}"));
                foreach (var spec in action.Parameters.Where(p => p.Required && !step.Params.ContainsKey(p.Name)))
                    findings.Add(new PlanFinding(PlanRule.Arity, i + 1, spec.Name, $"{action.Name} needs {spec.Name}"));
            }
            foreach (var (name, value) in step.Params)
            {
                var spec = action?.Parameters.FirstOrDefault(p => p.Name == name);
                Value(ctx, name, value, spec?.Type, whole: true);
            }
            if (!earlier.Add(step.Id)) findings.Add(new PlanFinding(PlanRule.Step, i + 1, null, $"step {i + 1} has the id of an earlier step"));
        }
        var matrix = new List<IReadOnlyList<int>>();
        int rereads = 0;
        for (int i = 0; i < steps.Count; i++) matrix.Add([.. Enumerable.Range(0, columns).Select(c => reads[i, c])]);
        for (int c = 0; c < columns; c++)
        {
            int total = 0;
            for (int i = 0; i < steps.Count; i++) total += reads[i, c];
            if (total > 1) rereads++;
        }
        return new PlanVerdict(true, findings, matrix, rereads);
    }

    private sealed record Context(Dictionary<int, RegisterDecl> Declared, int[,] Reads, int Step, HashSet<string> Earlier, List<PlanFinding> Findings)
    {
        public void Add(PlanRule rule, string parameter, string detail) => Findings.Add(new PlanFinding(rule, Step + 1, parameter, detail));
    }

    /// <summary>One value under a parameter: <paramref name="type"/> is the parameter's type for its whole value, and
    /// null for an array item or object member (untyped, as SPEC §6.1a says) or a parameter the action lacks.</summary>
    private static void Value(Context ctx, string parameter, JsonNode? node, ParamType? type, bool whole)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (_, v) in o) Value(ctx, parameter, v, null, whole: false);
                break;
            case JsonArray a:
                foreach (var v in a) Value(ctx, parameter, v, null, whole: false);
                break;
            case JsonValue v when JsonValues.TypeOf(v) == "string":
                Text(ctx, parameter, v.GetValue<string>(), type, whole);
                break;
        }
    }

    private static void Text(Context ctx, string parameter, string text, ParamType? type, bool whole)
    {
        IReadOnlyList<object> parts;
        try { parts = Templates.Split(text); }
        catch (TemplateException) { ctx.Add(PlanRule.Parse, parameter, "a malformed template"); return; }
        foreach (var r in parts.OfType<TemplateRef>())
        {
            if (r.Root == TemplateRoot.Node)
            {
                if (!ctx.Earlier.Contains(r.Name)) ctx.Add(PlanRule.Step, parameter, $"step {ctx.Step + 1} reads a step that isn't an earlier one");
                continue;
            }
            if (RegisterInput(r.Name) is not { } input)
            {
                ctx.Add(PlanRule.Input, parameter, "an input that no register declares");
                continue;
            }
            if (!ctx.Declared.TryGetValue(input.Index, out var register))
            {
                ctx.Add(PlanRule.Register, parameter, "a register the request doesn't declare");
                continue;
            }
            if (input.Text && !register.IsJson)
            {
                ctx.Add(PlanRule.Input, parameter, "the text input of a register that isn't JSON");
                continue;
            }
            ctx.Reads[ctx.Step, input.Index]++;
            if (parts.Count != 1 || r.Path.Count > 0)
            {
                ctx.Add(PlanRule.Whole, parameter, parts.Count != 1 ? "a register read inside a longer string" : "a register read through a path");
                continue;
            }
            if (!Takes(type, register, input.Text, whole)) ctx.Add(PlanRule.Type, parameter, $"a {(register.IsList ? "list" : register.Type.ToString().ToLowerInvariant())} register where it isn't taken");
        }
    }

    /// <summary>Whether a whole read of <paramref name="register"/> (its text input when <paramref name="text"/>) fits.</summary>
    private static bool Takes(ParamType? type, RegisterDecl register, bool text, bool whole)
    {
        if (register.IsList && !text) return whole && type == ParamType.Array;
        if (!whole || type is null or ParamType.Any) return true;
        if (text) return type == ParamType.String;
        return type switch
        {
            ParamType.String => register.Type is RegisterType.String or RegisterType.Path,
            ParamType.Number => register.Type == RegisterType.Number,
            ParamType.Integer => register.Type == RegisterType.Number && register.Integral,
            ParamType.Object => register.Type == RegisterType.Object,
            ParamType.Array => register.Type == RegisterType.Array,
            _ => false,
        };
    }
}
