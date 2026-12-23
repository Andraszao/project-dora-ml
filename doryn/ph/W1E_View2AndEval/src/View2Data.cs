using System.Text.Json;
using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Automation.Workflows;
using Doryn.PostHorizon.W0_Seam;
using Doryn.Training;

namespace Doryn.PostHorizon.W1E_View2AndEval;

/// <summary>How a generated slot's value reaches a plan written against request view 2.</summary>
public enum Slot2
{
    /// <summary>Spelled in the plan, as in view 1 (an out-of-scope request's file, folder, page or topic).</summary>
    Literal,
    /// <summary>One register with the slot's span, as in view 1.</summary>
    Register,
    /// <summary>R7: one list register with the slot's span and one member per item.</summary>
    List,
    /// <summary>R6: one arithmetic run with the slot's span.</summary>
    Run,
    /// <summary>R5: one separator register with the separator name's span.</summary>
    Separator,
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). Pass 2's data read through request view 2: the extractor's spans checked against the
/// generator's annotations (the view-2 analogue of gate 6's check, which PATHWAY §12 asks of Pass 3's data), and a P
/// example's gold plan in view-2 register form, built from its view-1 gold and the annotations. PATHWAY: "Gold comes
/// only from the generator's annotations of which occurrence fills which slot."
/// </summary>
public static class View2Data
{
    /// <summary>A slot's form under view 2: view 1's, except that expressions become R6 runs, separators R5 registers
    /// and lists one R7 register.</summary>
    public static Slot2 FormOf(string slot) => slot switch
    {
        "expr" => Slot2.Run,
        "sep" or "sep2" => Slot2.Separator,
        _ => DataGenerator.FormOf(slot) switch
        {
            DataGenerator.SlotForm.List => Slot2.List,
            DataGenerator.SlotForm.Register => Slot2.Register,
            _ => Slot2.Literal,
        },
    };

    /// <summary>
    /// Null when view 2's registers are exactly the annotated spans, else the first disagreement: every register lies in
    /// one annotated value; a register slot holds one register with its exact span and value; a list slot one list
    /// register with its span and one member per item, in order; an expression slot one run with its span; a separator
    /// slot one separator register holding its symbol; a literal slot none.
    /// </summary>
    public static string? Disagreement(Example e, View2 view, IReadOnlyList<Separator> separators)
    {
        foreach (var r in view.Registers)
            if (!e.Values.Any(v => v.Start <= r.Start && r.End <= v.Start + v.Length))
                return $"register ${r.Index} ({r.Kind}) isn't an annotated value";
        foreach (var v in e.Values)
        {
            var inside = view.Registers.Where(r => v.Start <= r.Start && r.End <= v.Start + v.Length).ToList();
            var form = FormOf(v.Slot);
            if (form == Slot2.Literal)
            {
                if (inside.Count > 0) return $"slot '{v.Slot}' is spelled in words, and the view has a register in it";
                continue;
            }
            if (inside is not [var r] || r.Start != v.Start || r.Length != v.Length)
                return $"slot '{v.Slot}' isn't one register with its span ({inside.Count} inside)";
            var (_, json) = DataGenerator.ParseSlot(v.Slot, v.Text, separators) ?? throw new DataException($"{e.Id}: slot '{v.Slot}' doesn't parse");
            switch (form)
            {
                case Slot2.Register:
                    bool text = r.IsJson && json is JsonValue jv && JsonValues.TypeOf(jv) == "string";
                    if (r.IsList || r.Kind is V2Kind.Run or V2Kind.Separator) return $"slot '{v.Slot}' is read as a {r.Kind}";
                    if (text ? r.Text != json!.GetValue<string>() : !JsonValues.DeepEquals(r.Value, json))
                        return $"register ${r.Index} isn't slot '{v.Slot}''s value";
                    break;
                case Slot2.List:
                    var items = (JsonArray)json!;
                    if (items.Count == 1)
                    {
                        if (r.IsList || !JsonValues.DeepEquals(r.Value, items[0])) return $"slot '{v.Slot}' has one item and isn't its register";
                        break;
                    }
                    if (!r.IsList || r.Members.Count != items.Count) return $"slot '{v.Slot}' has {items.Count} items and isn't one list of them";
                    for (int i = 0; i < items.Count; i++)
                        if (!JsonValues.DeepEquals(r.Members[i].Value, items[i])) return $"slot '{v.Slot}''s item {i} isn't the list's member {i}";
                    break;
                case Slot2.Run:
                    if (r.Kind != V2Kind.Run || r.Value.GetValue<string>() != v.Text) return $"slot '{v.Slot}' isn't one arithmetic run";
                    break;
                case Slot2.Separator:
                    if (r.Kind != V2Kind.Separator || !JsonValues.DeepEquals(r.Value, json)) return $"slot '{v.Slot}' isn't one separator register";
                    break;
            }
        }
        return null;
    }

    /// <summary>
    /// A P example's gold plan in view 2, from its view-1 gold (<paramref name="view1Output"/>, read through
    /// <paramref name="view1"/>) and the annotations: each view-1 register maps to the view-2 register with its span; an
    /// array that reads every member of one list, in order, becomes that list register; and a parameter whose family
    /// template is a run or separator slot (<c>"$expr"</c>, <c>"$sep"</c>, <c>"$sep2"</c>), written out in view 1, reads
    /// the register at that slot's annotated span, whose value must be the one view 1 wrote. The scale form
    /// ("total * k") stays written out, as G1 allows under view 2. Throws when the annotations disagree.
    /// </summary>
    public static string Gold(Example e, Family family, string view1Output, RequestView view1, View2 view)
    {
        if (e.Category != Category.P || family.Id != e.Family) throw new DataException($"{e.Id}: only a P example of its own family has a plan");
        if (view1.Request != e.Request || view.Request != e.Request) throw new DataException($"{e.Id}: a view of another request");
        var scalar = new Dictionary<int, V2Register>();
        var member = new Dictionary<int, (V2Register List, int Position)>();
        foreach (var r1 in view1.Registers)
        {
            if (view.Registers.FirstOrDefault(r => r.Start == r1.Start && r.Length == r1.Length) is { } same) { scalar[r1.Index] = same; continue; }
            var owner = view.Registers.Select(r => (List: r, Position: r.Members.ToList().FindIndex(m => m.Start == r1.Start && m.Length == r1.Length)))
                .FirstOrDefault(x => x.List.IsList && x.Position >= 0);
            if (owner.List is null) throw new DataException($"{e.Id}: view 1's register ${r1.Index} has no view-2 register");
            member[r1.Index] = owner;
        }
        var plan = (JsonObject)JsonValues.Parse(view1Output)!;
        var steps = (JsonArray)plan["steps"]!;
        if (steps.Count != family.Steps.Count) throw new DataException($"{e.Id}: {steps.Count} steps for the family's {family.Steps.Count}");
        for (int i = 0; i < steps.Count; i++)
        {
            var parameters = (JsonObject)steps[i]!["params"]!;
            foreach (string key in parameters.Select(p => p.Key).ToList())
            {
                if (family.Steps[i].Params[key] is JsonValue t && JsonValues.TypeOf(t) == "string" && t.GetValue<string>() is ['$', .. var slot]
                    && !slot.StartsWith('{') && FormOf(slot) is Slot2.Run or Slot2.Separator)
                {
                    var register = SlotRegister(e, view, slot);
                    var written = parameters[key];
                    if (written is not JsonValue w || JsonValues.TypeOf(w) != "string" || w.GetValue<string>() != register.Value.GetValue<string>())
                        throw new DataException($"{e.Id}: view 1 writes {key} as something other than slot '{slot}''s register");
                    parameters[key] = Read(register.Input);
                    continue;
                }
                parameters[key] = Map(e, parameters[key], scalar, member);
            }
        }
        return JsonValues.ToCompact(plan);
    }

    /// <summary>An example's gold output in view 2: a P plan through <see cref="Gold"/>, a reply as it is.</summary>
    public static string GoldOf(PhData data, Example e)
    {
        if (e.Category != Category.P) return e.Output;
        var family = data.Sources.Families.FirstOrDefault(f => f.Id == e.Family) ?? throw new DataException($"{e.Id}: no family {e.Family}");
        return Gold(e, family, data.InView(e, 1).Output, RequestView.Of(e.Request, 1), View2Extractor.Of(e.Request));
    }

    /// <summary>The one view-2 register at the annotated span of <paramref name="slot"/>.</summary>
    private static V2Register SlotRegister(Example e, View2 view, string slot)
    {
        if (e.Values.Where(v => v.Slot == slot).ToList() is not [var value]) throw new DataException($"{e.Id}: slot '{slot}' isn't annotated once");
        return view.Registers.FirstOrDefault(r => r.Start == value.Start && r.Length == value.Length)
               ?? throw new DataException($"{e.Id}: no register at slot '{slot}''s span");
    }

    private static JsonNode Read(string input) => JsonValue.Create($"{{{{ inputs.{input} }}}}")!;

    private static JsonNode? Map(Example e, JsonNode? node, Dictionary<int, V2Register> scalar, Dictionary<int, (V2Register List, int Position)> member)
    {
        switch (node)
        {
            case JsonArray a:
                var reads = a.Select(WholeInput).ToList();
                if (reads.Count >= 2 && reads.All(r => r is { Text: false } && member.ContainsKey(r.Value.Index)))
                {
                    var owners = reads.Select(r => member[r!.Value.Index]).ToList();
                    var list = owners[0].List;
                    if (owners.All(o => o.List.Index == list.Index) && owners.Select(o => o.Position).SequenceEqual(Enumerable.Range(0, list.Members.Count)))
                        return Read(list.Input);
                }
                return new JsonArray([.. a.Select(x => Map(e, x, scalar, member))]);
            case JsonObject o:
                return new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, Map(e, p.Value, scalar, member))));
            case JsonValue v when JsonValues.TypeOf(v) == "string":
                if (WholeInput(v) is not { } whole)
                {
                    if (v.GetValue<string>().Contains("{{ inputs.", StringComparison.Ordinal))
                        throw new DataException($"{e.Id}: view 1's gold reads an input inside a longer string");
                    return v.DeepClone();
                }
                if (scalar.TryGetValue(whole.Index, out var r)) return Read(whole.Text ? r.TextInput : r.Input);
                throw new DataException($"{e.Id}: view 1's register ${whole.Index} is a list member read on its own");
            default:
                return JsonValues.Clone(node);
        }
    }

    /// <summary>A string that is exactly <c>{{ inputs.argN }}</c> or <c>{{ inputs.argN_text }}</c>, as its index and kind.</summary>
    private static (int Index, bool Text)? WholeInput(JsonNode? node)
    {
        if (node is not JsonValue v || JsonValues.TypeOf(v) != "string") return null;
        IReadOnlyList<object> parts;
        try { parts = Templates.Split(v.GetValue<string>()); }
        catch (TemplateException) { return null; }
        if (parts is not [TemplateRef { Root: TemplateRoot.Input, Path.Count: 0 } r]) return null;
        return SMatrixPlanVerifier.RegisterInput(r.Name) is { } input ? input : null;
    }

    /// <summary>
    /// Runs a view-2 plan as Tier 2 would: the chain declares the registers it reads, typed (a list as an array), and
    /// runs with their values in a dry environment. The same validator and executor as the generator's teacher.
    /// </summary>
    public static (bool Ok, string? Problem, JsonNode? Output) Run(string planText, View2 view, WorkflowValidator validator, WorkflowExecutor executor)
    {
        JsonNode? json;
        try { json = JsonValues.Parse(planText); }
        catch (JsonException ex) { return (false, ex.Message, null); }
        if (ActionPlan.Parse(json, out var problems) is not ActionsPlan plan) return (false, string.Join("; ", problems.DefaultIfEmpty("not an actions plan")), null);
        var inputs = new List<(string Name, string Type, JsonNode Value)>();
        foreach (string name in AdHocChain.InputsRead(plan.Steps))
        {
            var r = SMatrixPlanVerifier.RegisterInput(name) is { } at && at.Index < view.Registers.Count ? view.Registers[at.Index] : null;
            if (r is null || (SMatrixPlanVerifier.RegisterInput(name)!.Value.Text && !r.IsJson)) return (false, $"no register input '{name}'", null);
            inputs.Add(SMatrixPlanVerifier.RegisterInput(name)!.Value.Text
                ? (name, "string", JsonValue.Create(r.Text))
                : (name, SchemaType(r.Type), JsonValues.Clone(r.Value)!));
        }
        var chain = AdHocChain.Build(plan.Steps, inputs);
        var findings = AdHocChain.Check(validator, chain);
        if (findings.Count > 0) return (false, string.Join("; ", findings), null);
        var run = executor.Run(chain, AdHocChain.Values(inputs), ActionEnvironment.DryRun());
        return run.Ok ? (true, null, run.Output) : (false, run.Error, null);
    }

    /// <summary>The JSON type a chain declares for a register of this type.</summary>
    public static string SchemaType(RegisterType type) => type switch
    {
        RegisterType.Number => "number",
        RegisterType.Object => "object",
        RegisterType.Array => "array",
        _ => "string",
    };
}
