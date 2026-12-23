using System.Globalization;
using System.Text.Json.Nodes;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Automation.Workflows;

namespace Doryn.Training;

/// <summary>How a generated slot's value reaches a plan written against request view 2.</summary>
public enum ViewTwoSlot
{
    /// <summary>Spelled in the plan, as in view 1 (an out-of-scope request's file, folder, page or topic).</summary>
    Literal,
    /// <summary>One register with the slot's span, as in view 1.</summary>
    Register,
    /// <summary>R7: one list register with the slot's span and one member per item (one item: that item's register).</summary>
    List,
    /// <summary>R6: one arithmetic run with the slot's span.</summary>
    Run,
    /// <summary>R5: one separator register with the separator name's span.</summary>
    Separator,
}

/// <summary>
/// Request view 2 on the generator's data (PATHWAY §12, 2026-12-21, Tier 2), ported from W1E's <c>View2Data</c>: the
/// extractor's spans checked against the annotations (gate 6), and a P example's gold in view 2, built from its view-1
/// gold and the annotations. PATHWAY: "Gold comes only from the generator's annotations of which occurrence fills which
/// slot."
/// </summary>
public sealed partial class DataGenerator
{
    /// <summary>A slot's form under view 2: view 1's, except that expressions are R6 runs, separators R5 registers and
    /// lists one R7 register.</summary>
    public static ViewTwoSlot FormInViewTwo(string slot) => slot switch
    {
        "expr" => ViewTwoSlot.Run,
        "sep" or "sep2" => ViewTwoSlot.Separator,
        _ => FormOf(slot) switch
        {
            SlotForm.List => ViewTwoSlot.List,
            SlotForm.Register => ViewTwoSlot.Register,
            _ => ViewTwoSlot.Literal,
        },
    };

    /// <summary>
    /// Null when view 2's registers are exactly the annotated spans, else the first disagreement: every register lies in
    /// one annotated value (so the generator's refusals hold: no separator name after a lead and no arithmetic run
    /// outside its slot); a register slot holds one register with its exact span and value; a list slot one list register
    /// with its span and one member per item, in order (one item: that item's register); an expression slot one run with
    /// its span; a separator slot one separator register holding its symbol; a literal slot none.
    /// </summary>
    internal string? ViewTwoDisagreement(Example e, RequestView view)
    {
        if (view.Version != ViewTwoExtractor.Version || view.Request != e.Request) throw new DataException($"{e.Id}: not this request's view 2");
        foreach (var r in view.Registers)
            if (!e.Values.Any(v => Holds(v, r)))
                return $"register ${r.Index} ({r.Text}) isn't an annotated value";
        foreach (var v in e.Values)
        {
            var within = view.Registers.Where(r => Holds(v, r)).ToList();
            var form = FormInViewTwo(v.Slot);
            if (form == ViewTwoSlot.Literal)
            {
                if (within.Count != 0) return $"slot '{v.Slot}' is spelled in words, and the view has a register in it";
                continue;
            }
            if (within is not [var r] || r.Start != v.Start || r.Length != v.Length)
                return $"slot '{v.Slot}' ({v.Text}) isn't one register with its span ({within.Count} inside)";
            var (_, json) = ParseSlot(v.Slot, v.Text, _src.Separators) ?? throw new DataException($"{e.Id}: slot '{v.Slot}' doesn't parse");
            switch (form)
            {
                case ViewTwoSlot.Register:
                    if (r.Kind != RegisterKind.ViewOne) return $"slot '{v.Slot}' is read as a {r.Kind}";
                    bool text = r.IsJson && json is JsonValue jv && JsonValues.TypeOf(jv) == "string";
                    if (text ? r.Text != json!.GetValue<string>() : !JsonValues.DeepEquals(r.Value, json))
                        return $"register ${r.Index} ({r.Text}) isn't slot '{v.Slot}''s value";
                    break;
                case ViewTwoSlot.List:
                    var items = (JsonArray)json!;
                    if (items.Count == 1)
                    {
                        if (r.Kind != RegisterKind.ViewOne || !JsonValues.DeepEquals(r.Value, items[0])) return $"slot '{v.Slot}' has one item and isn't its register";
                        break;
                    }
                    if (!r.IsList || r.Members.Count != items.Count) return $"slot '{v.Slot}' has {items.Count} items and isn't one list of them";
                    for (int i = 0; i < items.Count; i++)
                        if (!JsonValues.DeepEquals(r.Members[i].Value, items[i])) return $"slot '{v.Slot}''s item {i} isn't the list's member {i}";
                    break;
                case ViewTwoSlot.Run:
                    if (r.Kind != RegisterKind.Run || r.Value.GetValue<string>() != v.Text) return $"slot '{v.Slot}' isn't one arithmetic run";
                    break;
                case ViewTwoSlot.Separator:
                    if (r.Kind != RegisterKind.Separator || !JsonValues.DeepEquals(r.Value, json)) return $"slot '{v.Slot}' isn't one separator register";
                    break;
            }
        }
        return null;
    }

    /// <summary>Whether annotated value <paramref name="v"/>'s span holds register <paramref name="r"/>'s.</summary>
    private static bool Holds(SlotValue v, Register r) => v.Start <= r.Start && r.Start + r.Length <= v.Start + v.Length;

    /// <summary>Gate 6's check of view 2 against the annotations: throws with the first disagreement.</summary>
    private void CheckViewTwo(Example e, RequestView view)
    {
        if (ViewTwoDisagreement(e, view) is { } problem) throw new DataException($"{e.Id}: {problem}");
    }

    /// <summary>
    /// A P example's gold in view 2 (W1E's <c>View2Data.Gold</c>), from its view-1 gold (<see cref="RegisterForm"/>) and
    /// the annotations, after <see cref="ViewTwoDisagreement"/>: each view-1 register maps to the view-2 register with
    /// its span; an array that reads every member of one list, in order, becomes that list register; and a parameter whose
    /// family template is a run or separator slot (<c>"$expr"</c>, <c>"$sep"</c>, <c>"$sep2"</c>), written out in view 1,
    /// reads the register at that slot's span, whose value must be the one view 1 wrote. The scale form ("total * k")
    /// stays written out, as G1 allows under view 2. Throws when the annotations disagree.
    /// </summary>
    private string ViewTwoForm(Example e, RequestView view)
    {
        CheckViewTwo(e, view);
        var family = _src.Families.FirstOrDefault(f => f.Id == e.Family) ?? throw new DataException($"no family '{e.Family}'");
        var one = RequestView.Of(e.Request, RegisterExtractor.Version);
        var scalar = new Dictionary<int, Register>();
        var member = new Dictionary<int, (Register List, int Position)>();
        foreach (var r1 in one.Registers)
        {
            if (view.Registers.FirstOrDefault(r => r.Start == r1.Start && r.Length == r1.Length) is { } same) { scalar[r1.Index] = same; continue; }
            var owner = view.Registers.Where(r => r.IsList)
                .Select(r => (List: r, Position: r.Members.ToList().FindIndex(m => m.Start == r1.Start && m.Length == r1.Length)))
                .FirstOrDefault(x => x.Position >= 0);
            if (owner.List is null) throw new DataException($"{e.Id}: view 1's register ${r1.Index} has no view-2 register");
            member[r1.Index] = owner;
        }
        var plan = (JsonObject)JsonValues.Parse(RegisterForm(e, one))!;
        var steps = (JsonArray)plan["steps"]!;
        if (steps.Count != family.Steps.Count) throw new DataException($"{e.Id}: {steps.Count} steps for the family's {family.Steps.Count}");
        for (int i = 0; i < steps.Count; i++)
        {
            var parameters = (JsonObject)steps[i]!["params"]!;
            foreach (string key in parameters.Select(p => p.Key).ToList())
            {
                if (family.Steps[i].Params[key] is JsonValue t && JsonValues.TypeOf(t) == "string" && t.GetValue<string>() is ['$', .. var slot]
                    && !slot.StartsWith('{') && FormInViewTwo(slot) is ViewTwoSlot.Run or ViewTwoSlot.Separator)
                {
                    var register = SlotRegister(e, view, slot);
                    if (parameters[key] is not JsonValue w || JsonValues.TypeOf(w) != "string" || w.GetValue<string>() != register.Value.GetValue<string>())
                        throw new DataException($"{e.Id}: view 1 writes {key} as something other than slot '{slot}''s register");
                    parameters[key] = InputRead(register.Input);
                    continue;
                }
                parameters[key] = InViewTwo(e, parameters[key], scalar, member);
            }
        }
        return JsonValues.ToCompact(plan);
    }

    /// <summary>The one view-2 register at the annotated span of <paramref name="slot"/>.</summary>
    private static Register SlotRegister(Example e, RequestView view, string slot)
    {
        if (e.Values.Where(v => v.Slot == slot).ToList() is not [var value]) throw new DataException($"{e.Id}: slot '{slot}' isn't annotated once");
        return view.Registers.FirstOrDefault(r => r.Start == value.Start && r.Length == value.Length)
               ?? throw new DataException($"{e.Id}: no register at slot '{slot}''s span");
    }

    private static JsonNode InputRead(string input) => JsonValue.Create($"{{{{ inputs.{input} }}}}")!;

    /// <summary>A view-1 gold value in view 2: register reads renumbered, and a whole list's members, in order, as the list.</summary>
    private static JsonNode? InViewTwo(Example e, JsonNode? node, Dictionary<int, Register> scalar, Dictionary<int, (Register List, int Position)> member)
    {
        switch (node)
        {
            case JsonArray a:
                var reads = a.Select(WholeRegisterRead).ToList();
                if (reads.Count >= 2 && reads.All(r => r is { Text: false } && member.ContainsKey(r.Value.Index)))
                {
                    var owners = reads.Select(r => member[r!.Value.Index]).ToList();
                    var list = owners[0].List;
                    if (owners.All(o => o.List.Index == list.Index) && owners.Select(o => o.Position).SequenceEqual(Enumerable.Range(0, list.Members.Count)))
                        return InputRead(list.Input);
                }
                return new JsonArray([.. a.Select(x => InViewTwo(e, x, scalar, member))]);
            case JsonObject o:
                return new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, InViewTwo(e, p.Value, scalar, member))));
            case JsonValue v when JsonValues.TypeOf(v) == "string":
                if (WholeRegisterRead(v) is not { } whole)
                {
                    if (v.GetValue<string>().Contains("{{ inputs.", StringComparison.Ordinal))
                        throw new DataException($"{e.Id}: view 1's gold reads an input inside a longer string");
                    return v.DeepClone();
                }
                if (scalar.TryGetValue(whole.Index, out var r)) return InputRead(whole.Text ? r.TextInput : r.Input);
                throw new DataException($"{e.Id}: view 1's register ${whole.Index} is a list member read on its own");
            default:
                return JsonValues.Clone(node);
        }
    }

    /// <summary>A string that is exactly <c>{{ inputs.argN }}</c> or <c>{{ inputs.argN_text }}</c>, as its index and kind.</summary>
    private static (int Index, bool Text)? WholeRegisterRead(JsonNode? node)
    {
        if (node is not JsonValue v || JsonValues.TypeOf(v) != "string") return null;
        IReadOnlyList<object> parts;
        try { parts = Automation.Workflows.Templates.Split(v.GetValue<string>()); }
        catch (TemplateException) { return null; }
        if (parts is not [TemplateRef { Root: TemplateRoot.Input, Path.Count: 0 } r]) return null;
        string name = r.Name;
        bool text = name.EndsWith(Register.TextSuffix, StringComparison.Ordinal);
        if (text) name = name[..^Register.TextSuffix.Length];
        if (!name.StartsWith("arg", StringComparison.Ordinal) || name.Length is < 4 or > 12) return null;
        string digits = name[3..];
        if (!digits.All(char.IsAsciiDigit) || (digits.Length > 1 && digits[0] == '0')) return null;
        return (int.Parse(digits, CultureInfo.InvariantCulture), text);
    }
}
