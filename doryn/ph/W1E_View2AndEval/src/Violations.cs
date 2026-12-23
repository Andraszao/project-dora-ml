using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.PostHorizon.W0_Seam;
using Doryn.Training;

namespace Doryn.PostHorizon.W1E_View2AndEval;

/// <summary>One planted violation: the rule it breaks, the plan and the registers it is checked against.</summary>
public sealed record Planted(PlanRule Rule, string Plan, IReadOnlyList<RegisterDecl> Registers);

/// <summary>How many plans had a rule planted, and how many of them the verifier refused for that rule alone.</summary>
public sealed record ViolationCount(PlanRule Rule, int Planted, int Refused);

/// <summary>
/// EXPERIMENTAL (ph/README.md). Synthetic violations of <see cref="SMatrixPlanVerifier"/>'s rules, one rule planted in a
/// copy of a gold plan at a time, so each tests one rule: the plan cut short (Parse), a read of a register one past the
/// last (Register), a read of an input that no register declares (Input), a read inside a longer string (Whole), a read
/// whose register is declared with a type its parameter doesn't take (Type), a required parameter removed (Arity), and
/// step 1's first parameter pointed at the last step (Step: a self reference in a one-step plan, a forward one otherwise).
/// </summary>
public static class Violations
{
    /// <summary>Every violation that can be planted in <paramref name="gold"/> read against <paramref name="registers"/>.</summary>
    public static IReadOnlyList<Planted> Plant(string gold, IReadOnlyList<RegisterDecl> registers, ActionRegistry registry)
    {
        var plants = new List<Planted> { new(PlanRule.Parse, gold[..^1], registers) };
        var reads = Reads(gold, registry);
        if (reads.FirstOrDefault() is { } first)
        {
            int past = registers.Count == 0 ? 0 : registers.Max(r => r.Index) + 1;
            plants.Add(new(PlanRule.Register, Edit(gold, first, $"{{{{ inputs.arg{past} }}}}"), registers));
            plants.Add(new(PlanRule.Input, Edit(gold, first, "{{ inputs.request }}"), registers));
            plants.Add(new(PlanRule.Whole, Edit(gold, first, $"x {first.Value}"), registers));
        }
        if (reads.FirstOrDefault(r => !r.Text) is { } typed && registers.FirstOrDefault(d => d.Index == typed.Index) is { } decl)
        {
            var wrong = typed.Type switch
            {
                ParamType.String => decl with { Type = RegisterType.Number, IsList = false },
                ParamType.Number or ParamType.Integer => decl with { Type = RegisterType.Object, IsList = false },
                ParamType.Array => decl with { Type = RegisterType.String, IsList = false },
                ParamType.Object => decl with { Type = RegisterType.Number, IsList = false },
                _ => decl with { Type = RegisterType.Array, IsList = true },
            };
            plants.Add(new(PlanRule.Type, gold, [.. registers.Select(d => d.Index == decl.Index ? wrong : d)]));
        }
        var plan = (JsonObject)JsonValues.Parse(gold)!;
        var steps = (JsonArray)plan["steps"]!;
        var step = (JsonObject)steps[0]!;
        var action = registry.Find(step["action"]!.GetValue<string>());
        if (action?.Parameters.FirstOrDefault(p => p.Required) is { } required)
        {
            var cut = (JsonObject)plan.DeepClone();
            ((JsonObject)((JsonArray)cut["steps"]!)[0]!["params"]!).Remove(required.Name);
            plants.Add(new(PlanRule.Arity, JsonValues.ToCompact(cut), registers));
        }
        var forward = (JsonObject)plan.DeepClone();
        var p0 = (JsonObject)((JsonArray)forward["steps"]!)[0]!["params"]!;
        if (p0.Count > 0)
        {
            string last = steps[^1]!["id"]!.GetValue<string>();
            p0[p0.First().Key] = JsonValue.Create($"{{{{ nodes.{last}.output }}}}");
            plants.Add(new(PlanRule.Step, JsonValues.ToCompact(forward), registers));
        }
        return plants;
    }

    /// <summary>A whole register read in a plan: the step, the parameter, the read's text, its register and whether it
    /// is the text input, and the type of the parameter's whole value (null inside an array or object).</summary>
    private sealed record Read(int Step, string Parameter, int? Item, string Value, int Index, bool Text, ParamType? Type);

    private static List<Read> Reads(string gold, ActionRegistry registry)
    {
        var reads = new List<Read>();
        var steps = (JsonArray)((JsonObject)JsonValues.Parse(gold)!)["steps"]!;
        for (int i = 0; i < steps.Count; i++)
        {
            var action = registry.Find(steps[i]!["action"]!.GetValue<string>());
            foreach (var (name, value) in (JsonObject)steps[i]!["params"]!)
            {
                var type = action?.Parameters.FirstOrDefault(p => p.Name == name)?.Type;
                if (value is JsonArray items)
                {
                    for (int k = 0; k < items.Count; k++)
                        if (Whole(items[k]) is { } item) reads.Add(new Read(i, name, k, item.Value, item.Index, item.Text, null));
                }
                else if (Whole(value) is { } whole) reads.Add(new Read(i, name, null, whole.Value, whole.Index, whole.Text, type));
            }
        }
        return reads;
    }

    private static (string Value, int Index, bool Text)? Whole(JsonNode? node)
    {
        if (node is not JsonValue v || JsonValues.TypeOf(v) != "string") return null;
        string s = v.GetValue<string>();
        if (!s.StartsWith("{{ inputs.", StringComparison.Ordinal) || !s.EndsWith(" }}", StringComparison.Ordinal)) return null;
        return SMatrixPlanVerifier.RegisterInput(s["{{ inputs.".Length..^" }}".Length]) is { } r ? (s, r.Index, r.Text) : null;
    }

    private static string Edit(string gold, Read read, string replacement)
    {
        var plan = (JsonObject)JsonValues.Parse(gold)!;
        var parameters = (JsonObject)((JsonArray)plan["steps"]!)[read.Step]!["params"]!;
        if (read.Item is int k) ((JsonArray)parameters[read.Parameter]!)[k] = JsonValue.Create(replacement);
        else parameters[read.Parameter] = JsonValue.Create(replacement);
        return JsonValues.ToCompact(plan);
    }

    /// <summary>
    /// A valid re-read: <paramref name="gold"/> with its first step that reads a register repeated as a new last step, so
    /// every register that step reads is read again, by a step whose references all point back. Null when no step reads
    /// a register. Pass 2's gold never re-reads one, so these are the verifier's re-read cases.
    /// </summary>
    public static string? ReRead(string gold)
    {
        var plan = (JsonObject)JsonValues.Parse(gold)!;
        var steps = (JsonArray)plan["steps"]!;
        var reading = steps.FirstOrDefault(s => JsonValues.ToCompact(s!["params"]).Contains("{{ inputs.", StringComparison.Ordinal));
        if (reading is null) return null;
        var again = (JsonObject)reading.DeepClone();
        again["id"] = "again";
        steps.Add(again);
        return JsonValues.ToCompact(plan);
    }

    /// <summary>Plants every violation in each P example's view-2 gold and counts, per rule, the plans refused for exactly that rule.</summary>
    public static IReadOnlyList<ViolationCount> Refusals(PhData data, IEnumerable<Example> examples)
    {
        var registry = ActionRegistry.Default();
        var planted = new Dictionary<PlanRule, int>();
        var refused = new Dictionary<PlanRule, int>();
        foreach (var e in examples.Where(e => e.Category == Category.P))
        {
            var view = View2Extractor.Of(e.Request);
            foreach (var p in Plant(View2Data.GoldOf(data, e), SMatrixPlanVerifier.Declare(view), registry))
            {
                planted[p.Rule] = planted.GetValueOrDefault(p.Rule) + 1;
                if (SMatrixPlanVerifier.Verify(p.Plan, p.Registers, registry).Rules == p.Rule.ToString())
                    refused[p.Rule] = refused.GetValueOrDefault(p.Rule) + 1;
            }
        }
        return [.. Enum.GetValues<PlanRule>().Select(r => new ViolationCount(r, planted.GetValueOrDefault(r), refused.GetValueOrDefault(r)))];
    }
}
