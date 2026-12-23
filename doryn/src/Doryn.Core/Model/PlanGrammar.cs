using System.Text;
using Doryn.Automation.Actions;
using Doryn.Automation.Planning;

namespace Doryn.Model;

/// <summary>
/// B-16: the ActionPlan schema (schemas/action-plan.schema.json) compiled for <see cref="PlanGrammar"/>, in compact
/// canonical spelling: keys in the schema's order, step ids <c>a</c>, <c>b</c>, … in order, each action as one of the
/// given <c>name@version</c> literals, its parameters in declared order (optional ones may be left out), and no
/// whitespace outside strings. It also holds, for every point of a plan, the fewest bytes that complete it. Immutable;
/// build one and share it.
/// </summary>
public sealed class PlanSchema
{
    /// <summary>action-plan.schema.json: steps.maxItems.</summary>
    public const int MaxSteps = 16;

    internal const int Reply = 0, Actions = 1, Workflow = 2;

    /// <summary>Bytes of an id choice inside a template: one letter and <c>.output</c>.</summary>
    internal const int IdLength = 8;

    /// <summary>The fewest bytes that close a template from its path: a space, <c>}}</c> and the string's quote.</summary>
    internal const int TemplateTail = 4;

    internal static readonly byte[] Start = Ascii("{\"kind\":\"");
    internal static readonly byte[] ReplyHead = Ascii(",\"text\":");
    internal static readonly byte[] WorkflowHead = Ascii(",\"workflow\":");
    internal static readonly byte[] ParamsHead = Ascii(",\"params\":{");
    internal static readonly byte[] Brace = Ascii("}");
    internal static readonly byte[] TemplateWhole = Ascii("{{ nodes.");
    internal static readonly byte[] TemplateRest = Ascii(" nodes.");
    internal static readonly byte[] TemplateCloseWhole = Ascii("}}\"");
    internal static readonly byte[] TemplateClose = Ascii("}}");

    /// <summary>Registers (PATHWAY_NEXT §2.6): a template's opening before its root, whole or after a string's <c>{{</c>.</summary>
    internal static readonly byte[] TemplateOpenWhole = Ascii("{{ ");
    internal static readonly byte[] TemplateOpenRest = Ascii(" ");

    internal const int RootNodes = 0, RootInputs = 1;

    /// <summary>A template's root: a node's output, a register, or either.</summary>
    internal static readonly Choices NodesRoot = new([("nodes.", RootNodes)]);
    internal static readonly Choices InputsRoot = new([("inputs.", RootInputs)]);
    internal static readonly Choices EitherRoot = new([("nodes.", RootNodes), ("inputs.", RootInputs)]);

    /// <summary>The input choices' categories, by where a template stands (<see cref="PlanGrammar"/>).</summary>
    internal const int TakesString = 0, TakesNumber = 1, TakesInteger = 2, TakesObject = 3, TakesArray = 4, TakesAny = 5, Categories = 6;

    /// <summary>The category of a parameter typed <paramref name="type"/>; −1 for one no register fits (boolean).</summary>
    internal static int Category(ParamType type) => type switch
    {
        ParamType.String => TakesString,
        ParamType.Number => TakesNumber,
        ParamType.Integer => TakesInteger,
        ParamType.Object => TakesObject,
        ParamType.Array => TakesArray,
        ParamType.Any => TakesAny,
        _ => -1,
    };

    /// <summary>
    /// PATHWAY_NEXT §2.6's type filter: for each category, the register inputs offered, each spelled to the end of its
    /// template and the string's closing quote (<c>argN }}"</c>, <c>argN_text }}"</c>), since a register is only ever a
    /// whole string value. Null where none fits.
    /// </summary>
    internal static Choices?[] InputChoices(IReadOnlyList<Register> registers)
    {
        var lists = new List<(string, int)>[Categories];
        for (int c = 0; c < Categories; c++) lists[c] = [];
        foreach (var r in registers)
        {
            string value = r.Input + " }}\"", text = r.TextInput + " }}\"";
            if (r.IsList)
            {
                lists[TakesArray].Add((value, r.Index));                    // view 2: a list only as an array parameter's whole value
                continue;
            }
            lists[TakesAny].Add((value, r.Index));
            if (r.IsJson) lists[TakesAny].Add((text, r.Index));
            switch (r.Type)
            {
                case RegisterType.String or RegisterType.Path: lists[TakesString].Add((value, r.Index)); break;
                case RegisterType.Number:
                    lists[TakesNumber].Add((value, r.Index));
                    if (Automation.Json.JsonValues.IsInteger(r.Value)) lists[TakesInteger].Add((value, r.Index));
                    break;
                case RegisterType.Object: lists[TakesObject].Add((value, r.Index)); lists[TakesString].Add((text, r.Index)); break;
                case RegisterType.Array: lists[TakesArray].Add((value, r.Index)); lists[TakesString].Add((text, r.Index)); break;
            }
        }
        return [.. lists.Select(l => l.Count == 0 ? null : new Choices(l))];
    }

    /// <summary>Step i's head: <c>{"id":"&lt;letter i&gt;","action":"</c>.</summary>
    internal static readonly byte[][] StepHeads =
        [.. Enumerable.Range(0, MaxSteps).Select(i => Ascii("{\"id\":\"" + (char)('a' + i) + "\",\"action\":\""))];

    /// <summary>What follows the kind <c>actions</c>: the steps array and the first step's head.</summary>
    internal static readonly byte[] ActionsHead = [.. Ascii(",\"steps\":["), .. StepHeads[0]];

    /// <summary>The actions an <c>actions</c> plan may name, as a schema: the scope-free ones (CLAUDE.md: ad-hoc chains are scope-free only).</summary>
    public static PlanSchema AdHoc(ActionRegistry registry) => new(registry.All.Where(a => a.Scope == ActionScope.None));

    public PlanSchema(IEnumerable<IAtomicAction> actions)
    {
        var list = actions.OrderBy(a => a.Name, StringComparer.Ordinal).ThenBy(a => a.Version).ToList();
        if (list.Count == 0) throw new ArgumentException("a plan schema needs at least one action");
        References = [.. list.Select(a => $"{a.Name}@{a.Version}")];
        Params = [.. list.Select(a => a.Parameters.ToArray())];
        foreach (var name in References.Concat(Params.SelectMany(ps => ps.Select(p => p.Name))))
            if (name.Length == 0 || name.Any(ch => ch is < '!' or > '~' or '"' or '\\'))
                throw new ArgumentException($"'{name}' can't be spelled by the plan mask (printable ASCII without quotes or backslashes)");

        Kinds = new Choices([("reply\"", Reply), ("actions\"", Actions), ("workflow\"", Workflow)]);
        ActionChoices = new Choices(References.Select((r, a) => (r + "\"", a)));
        Ids = [null, .. Enumerable.Range(1, MaxSteps - 1).Select(k => new Choices(Enumerable.Range(0, k).Select(i => ((char)('a' + i) + ".output", i))))];

        int n = list.Count;
        KeysFrom = new Choices[n][];
        TailFrom = new int[n][];
        OpenMin = new int[n];
        for (int a = 0; a < n; a++)
        {
            var ps = Params[a];
            KeysFrom[a] = new Choices[ps.Length + 1];
            TailFrom[a] = new int[ps.Length + 1];
            for (int i = 0; i <= ps.Length; i++)
            {
                var keys = new List<(string, int)>();
                for (int p = i; p < ps.Length; p++)
                {
                    keys.Add(("\"" + ps[p].Name + "\":", p));
                    if (ps[p].Required) break;                   // a required parameter can't be skipped
                }
                KeysFrom[a][i] = new Choices(keys);
                TailFrom[a][i] = ps.Skip(i).Where(p => p.Required).Sum(p => 1 + p.Name.Length + 3 + MinValue(p.Type)) + 4;
            }
            var required = ps.Where(p => p.Required).ToList();
            OpenMin[a] = required.Count == 0 ? 4 : required.Sum(p => p.Name.Length + 3 + MinValue(p.Type)) + (required.Count - 1) + 4;
        }
        ActionMin = Enumerable.Range(0, n).Min(a => References[a].Length + 1 + ParamsHead.Length + OpenMin[a]);
        KindTail = [ReplyHead.Length + 2 + 1, ActionsHead.Length + ActionMin, WorkflowHead.Length + 2 + 1];
        KindMin = Enumerable.Range(0, Kinds.Count).Min(i => Kinds.Items[i].Length + KindTail[Kinds.Tags[i]]);
    }

    /// <summary>The <c>name@version</c> literals an action step may name, ordinal order.</summary>
    public IReadOnlyList<string> References { get; }

    /// <summary>The shortest plan the schema allows, in bytes: a plan-mode budget below it can't hold any plan.</summary>
    public int MinPlanBytes => Start.Length + KindMin;

    internal ParamSpec[][] Params { get; }
    internal Choices Kinds { get; }
    internal Choices ActionChoices { get; }

    /// <summary>[k]: the ids of the k steps before this one, each followed by <c>.output</c>; [0] is null.</summary>
    internal Choices?[] Ids { get; }

    /// <summary>[action][i]: the keys that may come next when parameter i is the first not yet written.</summary>
    internal Choices[][] KeysFrom { get; }

    /// <summary>[action][i]: the fewest bytes from just after a value, with parameter i next, to the end of the plan.</summary>
    internal int[][] TailFrom { get; }

    /// <summary>[action]: the fewest bytes from just after the params' <c>{</c> to the end of the plan.</summary>
    internal int[] OpenMin { get; }

    /// <summary>The fewest bytes from the first byte of an action literal to the end of the plan.</summary>
    internal int ActionMin { get; }

    /// <summary>[kind]: the fewest bytes after the kind's literal (its closing quote included) to the end.</summary>
    internal int[] KindTail { get; }

    internal int KindMin { get; }

    /// <summary>The shortest complete value of a type: <c>""</c>, <c>0</c>, <c>true</c>, <c>{}</c>, <c>[]</c>.</summary>
    internal static int MinValue(ParamType type) => type switch
    {
        ParamType.String => 2,
        ParamType.Number or ParamType.Integer or ParamType.Any => 1,
        ParamType.Boolean => 4,
        ParamType.Object or ParamType.Array => 2,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>Whether a value of <paramref name="type"/> may start with <paramref name="b"/> (its own JSON type; a template is extra).</summary>
    internal static bool Native(ParamType type, byte b) => type switch
    {
        ParamType.String => b == (byte)'"',
        ParamType.Number or ParamType.Integer => b == (byte)'-' || b is >= (byte)'0' and <= (byte)'9',
        ParamType.Boolean => b is (byte)'t' or (byte)'f',
        ParamType.Object => b == (byte)'{',
        ParamType.Array => b == (byte)'[',
        ParamType.Any => b is (byte)'{' or (byte)'[' or (byte)'"' or (byte)'-' or (>= (byte)'0' and <= (byte)'9') or (byte)'t' or (byte)'f' or (byte)'n',
        _ => false,
    };

    private static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);

    /// <summary>
    /// Candidate byte strings in ordinal order, each with a tag. None is a prefix of another (each ends with a byte its
    /// names can't hold), so a typed prefix narrows them to a contiguous range and a complete one is the only one left.
    /// </summary>
    internal sealed class Choices
    {
        public Choices(IEnumerable<(string Text, int Tag)> items)
        {
            var sorted = items.OrderBy(i => i.Text, StringComparer.Ordinal).ToList();
            Items = [.. sorted.Select(i => Ascii(i.Text))];
            Tags = [.. sorted.Select(i => i.Tag)];
            for (int i = 0; i < Items.Length; i++)
                for (int j = 0; j < Items.Length; j++)
                    if (i != j && Items[j].AsSpan().StartsWith(Items[i]))
                        throw new ArgumentException($"'{sorted[i].Text}' is a prefix of '{sorted[j].Text}'");
        }

        public byte[][] Items { get; }
        public int[] Tags { get; }
        public int Count => Items.Length;
    }
}

/// <summary>
/// B-16: a byte automaton for one ActionPlan under a <see cref="PlanSchema"/>: the kind, the keys, each step's id and
/// <c>name@version</c>, each parameter's key and JSON type, and template references, so most of a plan's bytes have
/// exactly one allowed continuation. A value type like <see cref="JsonGrammar"/>: <see cref="CanAccept"/> tries a byte on a
/// copy (a query), <see cref="Accept"/> commits it (a command). Opt-in through <see cref="GenerationRequest.Schema"/>:
/// it changes what a model can write, so it never replaces the JSON-syntax mask an evaluation was registered with.
/// </summary>
/// <remarks>
/// A value of a parameter typed other than string may be a string only if it is one whole template,
/// <c>"{{ nodes.&lt;id&gt;.output&lt;path&gt; }}"</c>, naming a step before this one; a string parameter whose text starts with
/// <c>{{</c> starts with such a reference, and can't in the first step. For a view-0 model, ad-hoc plans have no inputs,
/// so <c>inputs.</c> never appears. Strings that don't start a reference, values nested inside objects and arrays, and
/// a reply's text are free (strict JSON, as <see cref="JsonGrammar"/>). What the mask can't see is still checked after
/// decoding: an action's own value rules, and a key repeated inside a free value (a workflow, or an object parameter),
/// which <see cref="JsonGrammar"/> doesn't track and the engine's parser refuses. So masked schema validity is
/// measured, never assumed to be 1.
/// <para>
/// With a view-1 request's registers (PATHWAY_NEXT §2.6), a template's root is <c>nodes.</c> or <c>inputs.</c>, and a
/// register is offered only as a whole string value, <c>"{{ inputs.argN }}"</c> or <c>"{{ inputs.argN_text }}"</c>, and
/// only where its type fits: a parameter's declared type by §2.6's table, or any register in a string nested inside a
/// parameter's object or array (untyped in the registry), where templates are tracked too. Writing <c>{{ inputs.</c>
/// inside a longer string is refused; spelled with escapes it passes the mask and the chain's checks refuse it.
/// </para>
/// </remarks>
public struct PlanGrammar
{
    private enum Phase : byte { Pending, Kind, Action, Key, ParamOpen, AfterParam, AfterStep, Value, Done, Failed }
    private enum Tpl : byte { None, Lit, Id, Path, Start, Open, Root, Input }

    private readonly PlanSchema _schema;
    private Phase _phase;
    private Phase _then;              // after the pending literal
    private byte[]? _lit;             // the pending literal (a schema array, never written)
    private int _at;
    private PlanSchema.Choices? _choices;
    private int _lo, _hi, _typed;     // the candidates still matching, and the bytes typed
    private int _action, _param, _steps;
    private JsonGrammar _value;
    private ParamType _type;
    private bool _templates;          // a parameter value (not a reply's text or a workflow)
    private bool _rootValue;          // the reply's text or the workflow: a '}' closes the plan after it
    private bool _started;
    private Tpl _tpl;
    private byte[]? _tplLit;
    private int _tplAt;
    private bool _tplIdNext;
    private bool _whole;              // the template is the whole string
    private readonly PlanSchema.Choices?[]? _inputs;   // view 1's register choices by category; null for view 0
    private bool _tplRootNext;        // the pending template literal is followed by the root's choice
    private bool _nested;             // the template is in a string nested inside a parameter's object or array
    private int _tplOuter;            // nested: the value's fewest bytes to complete when the string opened
    private int _category;            // which register inputs fit here (PlanSchema.Takes*)
    private byte _free;               // in a free value string: progress through "{{", spaces, "inputs."

    public PlanGrammar(PlanSchema schema) : this(schema, null) { }

    /// <summary>
    /// A plan's automaton. <paramref name="registers"/> are a view-1 request's (PATHWAY_NEXT §2.6), possibly none; null,
    /// for a view-0 model, keeps the mask exactly as B-16 built it.
    /// </summary>
    public PlanGrammar(PlanSchema schema, IReadOnlyList<Register>? registers)
    {
        _schema = schema ?? throw new ArgumentNullException(nameof(schema));
        _inputs = registers is null ? null : PlanSchema.InputChoices(registers);
        Push(PlanSchema.Start, Phase.Kind);
    }

    /// <summary>The plan is complete: nothing more may follow.</summary>
    public readonly bool IsComplete => _phase == Phase.Done;

    public readonly bool IsFailed => _phase == Phase.Failed;

    /// <summary>Whether <paramref name="b"/> may come next.</summary>
    public readonly bool CanAccept(byte b)
    {
        var copy = this;
        return copy.TryAccept(b);
    }

    /// <summary>The fewest bytes that would complete the plan if <paramref name="b"/> came next, or −1 if it can't.</summary>
    public readonly int MinBytesToCompleteAfter(byte b)
    {
        var copy = this;
        return copy.TryAccept(b) ? copy.MinBytesToComplete() : -1;
    }

    /// <summary>Appends <paramref name="b"/>; throws if the schema forbids it.</summary>
    public void Accept(byte b)
    {
        if (!TryAccept(b)) throw new InvalidOperationException($"byte 0x{b:X2} doesn't fit the plan schema here");
    }

    /// <summary>Appends <paramref name="b"/> if allowed. On refusal the automaton is left failed.</summary>
    public bool TryAccept(byte b)
    {
        bool ok = Step(b);
        if (!ok) _phase = Phase.Failed;
        return ok;
    }

    /// <summary>Bytes the schema accepts AND that still leave room to complete the plan within <paramref name="remaining"/>.</summary>
    public readonly void FillMask(int remaining, Span<bool> mask)
    {
        mask.Clear();
        for (int b = 0; b < 256; b++)
        {
            int after = MinBytesToCompleteAfter((byte)b);
            mask[b] = after >= 0 && after <= remaining - 1;
        }
    }

    /// <summary>The one byte <see cref="FillMask"/> would allow, or −1 when it allows more than one (or none).</summary>
    public readonly int Only(int remaining)
    {
        int only = -1;
        for (int b = 0; b < 256; b++)
        {
            int after = MinBytesToCompleteAfter((byte)b);
            if (after < 0 || after > remaining - 1) continue;
            if (only >= 0) return -1;
            only = b;
        }
        return only;
    }

    /// <summary>
    /// The run of forced bytes from here (each <see cref="Only"/> as the budget shrinks), at most
    /// <paramref name="run"/>'s length, ending early at the plan's last byte. A query: this automaton doesn't move.
    /// </summary>
    public readonly int ForcedRun(int remaining, Span<byte> run)
    {
        var copy = this;
        int n = 0;
        while (n < run.Length && remaining - n > 0)
        {
            int only = copy.Only(remaining - n);
            if (only < 0) break;
            run[n++] = (byte)only;
            copy.Accept((byte)only);
            if (copy.IsComplete) break;
        }
        return n;
    }

    /// <summary>The fewest bytes that complete the plan from here (0 when complete).</summary>
    public readonly int MinBytesToComplete() => _phase switch
    {
        Phase.Done => 0,
        Phase.Pending => _lit!.Length - _at + RestAfter(_then),
        Phase.Kind or Phase.Action or Phase.Key => MatchMin(),
        Phase.ParamOpen => _schema.OpenMin[_action],
        Phase.AfterParam => _schema.TailFrom[_action][_param],
        Phase.AfterStep => 2,                                           // ]}
        Phase.Value => (_started ? TemplateMin() : PlanSchema.MinValue(_type)) + AfterValueMin,
        _ => int.MaxValue,
    };

    private readonly int AfterValueMin => _rootValue ? 1 : _schema.TailFrom[_action][_param];

    /// <summary>Steps written before the current one: the ids a template may name.</summary>
    private readonly int Earlier => _templates ? _steps - 1 : 0;

    private readonly int RestAfter(Phase then) => then switch
    {
        Phase.Kind => _schema.KindMin,
        Phase.Action => _schema.ActionMin,
        Phase.ParamOpen => _schema.OpenMin[_action],
        Phase.Value => PlanSchema.MinValue(_type) + AfterValueMin,
        Phase.AfterStep => 2,
        Phase.Done => 0,
        _ => int.MaxValue,
    };

    private readonly int MatchMin()
    {
        int best = int.MaxValue;
        for (int i = _lo; i < _hi; i++)
            best = Math.Min(best, _choices!.Items[i].Length - _typed + AfterChoice(_choices.Tags[i]));
        return best;
    }

    private readonly int AfterChoice(int tag) => _phase switch
    {
        Phase.Kind => _schema.KindTail[tag],
        Phase.Action => PlanSchema.ParamsHead.Length + _schema.OpenMin[tag],
        _ => PlanSchema.MinValue(_schema.Params[_action][tag].Type) + _schema.TailFrom[_action][tag + 1],
    };

    private readonly int TemplateMin()
    {
        int outer = _nested ? _tplOuter - 1 : 0;                       // a nested string's container still needs closing
        switch (_tpl)
        {
            case Tpl.Lit:
                return _tplLit!.Length - _tplAt + outer
                    + (_tplIdNext ? PlanSchema.IdLength + PlanSchema.TemplateTail : _tplRootNext ? RootMin(Roots()) : _whole ? 0 : 1);
            case Tpl.Id:
                int best = int.MaxValue;
                for (int i = _lo; i < _hi; i++) best = Math.Min(best, _choices!.Items[i].Length - _typed);
                return best + PlanSchema.TemplateTail + outer;
            case Tpl.Root:
                int root = int.MaxValue;
                for (int i = _lo; i < _hi; i++) root = Math.Min(root, _choices!.Items[i].Length - _typed + AfterRoot(_choices.Tags[i]));
                return root + outer;
            case Tpl.Input:
                int input = int.MaxValue;
                for (int i = _lo; i < _hi; i++) input = Math.Min(input, _choices!.Items[i].Length - _typed);
                return input + outer;
            case Tpl.Path:
                return PlanSchema.TemplateTail + outer;
            default:
                return _value.MinBytesToComplete();
        }
    }

    /// <summary>The roots a template here may take, or null when none (view 0 never asks).</summary>
    private readonly PlanSchema.Choices? Roots()
    {
        bool nodes = Earlier > 0, inputs = _category >= 0 && _inputs![_category] is not null;
        return nodes && inputs ? PlanSchema.EitherRoot : nodes ? PlanSchema.NodesRoot : inputs ? PlanSchema.InputsRoot : null;
    }

    private readonly int RootMin(PlanSchema.Choices? roots)
    {
        int best = int.MaxValue;
        for (int i = 0; i < roots!.Count; i++) best = Math.Min(best, roots.Items[i].Length + AfterRoot(roots.Tags[i]));
        return best;
    }

    /// <summary>The fewest bytes after a root's choice: an id and a template's tail, or the shortest register input.</summary>
    private readonly int AfterRoot(int tag)
    {
        if (tag == PlanSchema.RootNodes) return PlanSchema.IdLength + PlanSchema.TemplateTail;
        var inputs = _inputs![_category]!;
        int best = int.MaxValue;
        for (int i = 0; i < inputs.Count; i++) best = Math.Min(best, inputs.Items[i].Length);
        return best;
    }

    private bool Step(byte b)
    {
        switch (_phase)
        {
            case Phase.Pending:
                if (b != _lit![_at]) return false;
                if (++_at == _lit.Length) Enter(_then);
                return true;

            case Phase.Kind:
            case Phase.Action:
            case Phase.Key:
                if (!Narrow(b)) return false;
                if (_hi - _lo == 1 && _choices!.Items[_lo].Length == _typed) Chosen(_choices.Tags[_lo]);
                return true;

            case Phase.ParamOpen:
                if (b == (byte)'}') return CloseParams(0);
                if (_schema.KeysFrom[_action][0].Count == 0) return false;
                StartMatch(_schema.KeysFrom[_action][0], Phase.Key);
                return Step(b);

            case Phase.AfterParam:
                if (b == (byte)'}') return CloseParams(_param);
                if (b != (byte)',' || _schema.KeysFrom[_action][_param].Count == 0) return false;
                StartMatch(_schema.KeysFrom[_action][_param], Phase.Key);
                return true;

            case Phase.AfterStep:
                if (b == (byte)']') { Push(PlanSchema.Brace, Phase.Done); return true; }
                if (b != (byte)',' || _steps >= PlanSchema.MaxSteps) return false;
                Push(PlanSchema.StepHeads[_steps], Phase.Action);
                _steps++;
                return true;

            case Phase.Value:
                return ValueStep(b);

            default:
                return false;
        }
    }

    private void Push(byte[] literal, Phase then)
    {
        _lit = literal;
        _at = 0;
        _then = then;
        _phase = Phase.Pending;
    }

    private void Enter(Phase next)
    {
        _phase = next;
        if (next == Phase.Kind) StartMatch(_schema.Kinds, Phase.Kind);
        else if (next == Phase.Action) StartMatch(_schema.ActionChoices, Phase.Action);
        else if (next == Phase.Value)
        {
            _value = new JsonGrammar(rootMustBeObject: false);
            _started = false;
            _tpl = Tpl.None;
        }
    }

    private void StartMatch(PlanSchema.Choices choices, Phase phase)
    {
        _choices = choices;
        _lo = 0;
        _hi = choices.Count;
        _typed = 0;
        _phase = phase;
    }

    /// <summary>Keeps the candidates whose next byte is <paramref name="b"/>; false when none is.</summary>
    private bool Narrow(byte b)
    {
        var items = _choices!.Items;
        int lo = -1, hi = -1;
        for (int i = _lo; i < _hi; i++)
        {
            var item = items[i];
            if (item.Length > _typed && item[_typed] == b)
            {
                if (lo < 0) lo = i;
                hi = i + 1;
            }
        }
        if (lo < 0) return false;
        _lo = lo;
        _hi = hi;
        _typed++;
        return true;
    }

    private void Chosen(int tag)
    {
        switch (_phase)
        {
            case Phase.Kind:
                if (tag == PlanSchema.Actions)
                {
                    _steps = 1;
                    Push(PlanSchema.ActionsHead, Phase.Action);
                }
                else
                {
                    _type = tag == PlanSchema.Reply ? ParamType.String : ParamType.Object;
                    _templates = false;
                    _rootValue = true;
                    Push(tag == PlanSchema.Reply ? PlanSchema.ReplyHead : PlanSchema.WorkflowHead, Phase.Value);
                }
                break;
            case Phase.Action:
                _action = tag;
                _param = 0;
                Push(PlanSchema.ParamsHead, Phase.ParamOpen);
                break;
            default:
                _type = _schema.Params[_action][tag].Type;
                _templates = true;
                _rootValue = false;
                _param = tag + 1;
                Enter(Phase.Value);
                break;
        }
    }

    private bool CloseParams(int from)
    {
        var ps = _schema.Params[_action];
        for (int i = from; i < ps.Length; i++)
            if (ps[i].Required) return false;
        Push(PlanSchema.Brace, Phase.AfterStep);                        // the step's own '}' follows the params'
        return true;
    }

    private bool ValueStep(byte b)
    {
        if (!_started)
        {
            bool native = PlanSchema.Native(_type, b);
            bool whole = b == (byte)'"' && !native;
            _nested = false;
            _free = 0;
            _category = _inputs is null ? -1 : PlanSchema.Category(_type);
            if (!native && !(whole && _templates && (_inputs is null ? Earlier > 0 : Roots() is not null))) return false;
            if (!_value.TryAccept(b)) return false;
            _started = true;
            if (whole)
            {
                _whole = true;
                if (_inputs is null) StartTemplateLiteral(PlanSchema.TemplateWhole, idNext: true);
                else StartTemplateLiteral(PlanSchema.TemplateOpenWhole, idNext: false, rootNext: true);
            }
            else if (b == (byte)'"' && _templates)
            {
                _whole = false;
                _tpl = Tpl.Start;
            }
            return true;
        }

        switch (_tpl)
        {
            case Tpl.Lit:
                if (b != _tplLit![_tplAt] || !_value.TryAccept(b)) return false;
                if (++_tplAt == _tplLit.Length)
                {
                    if (_tplIdNext)
                    {
                        StartMatch(_schema.Ids[Earlier]!, Phase.Value);
                        _tpl = Tpl.Id;
                    }
                    else if (_tplRootNext)
                    {
                        StartMatch(Roots()!, Phase.Value);
                        _tpl = Tpl.Root;
                    }
                    else
                    {
                        _tpl = Tpl.None;
                        _free = 0;
                    }
                }
                return true;

            case Tpl.Root:
                if (!Narrow(b) || !_value.TryAccept(b)) return false;
                if (_hi - _lo == 1 && _choices!.Items[_lo].Length == _typed)
                {
                    if (_choices.Tags[_lo] == PlanSchema.RootNodes)
                    {
                        StartMatch(_schema.Ids[Earlier]!, Phase.Value);
                        _tpl = Tpl.Id;
                    }
                    else
                    {
                        StartMatch(_inputs![_category]!, Phase.Value);
                        _tpl = Tpl.Input;
                    }
                }
                return true;

            case Tpl.Input:                                             // a register, to the string's closing quote
                if (!Narrow(b) || !_value.TryAccept(b)) return false;
                if (_hi - _lo == 1 && _choices!.Items[_lo].Length == _typed) _tpl = Tpl.None;
                return true;

            case Tpl.Id:
                if (!Narrow(b) || !_value.TryAccept(b)) return false;
                if (_hi - _lo == 1 && _choices!.Items[_lo].Length == _typed) _tpl = Tpl.Path;
                return true;

            case Tpl.Path:
                if (b == (byte)' ')
                {
                    if (!_value.TryAccept(b)) return false;
                    StartTemplateLiteral(_whole ? PlanSchema.TemplateCloseWhole : PlanSchema.TemplateClose, idNext: false);
                    return true;
                }
                return b is >= 0x21 and <= 0x7E and not ((byte)'"' or (byte)'\\' or (byte)'{' or (byte)'}') && _value.TryAccept(b);

            case Tpl.Start:                                             // a string parameter's first byte
                if (!_value.TryAccept(b)) return false;
                _tpl = b == (byte)'{' ? Tpl.Open : Tpl.None;
                _free = 0;
                return true;

            case Tpl.Open:                                              // after its first '{': a second one opens a reference
                if (b == (byte)'{')
                {
                    if (_inputs is null)
                    {
                        if (Earlier == 0 || !_value.TryAccept(b)) return false;    // the first step has nothing to name
                        StartTemplateLiteral(PlanSchema.TemplateRest, idNext: true);
                        return true;
                    }
                    if (Roots() is null || !_value.TryAccept(b)) return false;     // nothing to name here
                    StartTemplateLiteral(PlanSchema.TemplateOpenRest, idNext: false, rootNext: true);
                    return true;
                }
                if (!_value.TryAccept(b)) return false;
                _tpl = Tpl.None;
                _free = 0;
                return true;
        }

        bool whitespace = b is (byte)' ' or (byte)'\n' or (byte)'\t' or (byte)'\r';
        if (!(whitespace && !_value.InString) && _value.CanAccept(b))
        {
            if (_inputs is null || !_templates)
            {
                _value.Accept(b);
                return true;
            }
            bool inString = _value.InValueString;
            if (inString && !Free(b)) return false;                     // "{{ inputs." inside a longer string
            _value.Accept(b);
            if (!inString && _value.InValueString)                      // a string value opens inside an object or array
            {
                _nested = true;
                _tplOuter = _value.MinBytesToComplete();
                _category = PlanSchema.TakesAny;
                _tpl = Tpl.Start;
                _free = 0;
            }
            return true;
        }
        if (!_value.IsComplete) return false;
        if (_rootValue) Push(PlanSchema.Brace, Phase.Done);             // the byte belongs to what follows the value
        else _phase = Phase.AfterParam;
        return Step(b);
    }

    private void StartTemplateLiteral(byte[] literal, bool idNext, bool rootNext = false)
    {
        _tpl = Tpl.Lit;
        _tplLit = literal;
        _tplAt = 0;
        _tplIdNext = idNext;
        _tplRootNext = rootNext;
    }

    private static readonly byte[] InputsWord = Encoding.ASCII.GetBytes("inputs.");

    /// <summary>
    /// A free value string's next byte: false when it completes <c>{{</c>, spaces, <c>inputs.</c> (a register inside a
    /// longer string). Escapes reset the match; an escaped spelling is refused by the chain's checks instead.
    /// </summary>
    private bool Free(byte b)
    {
        const int Braces = 2;                                           // states: 0 none, 1 '{', 2 "{{" and spaces, 3.. "inputs."
        if (_free >= Braces + 1 || (_free == Braces && b == InputsWord[0]))
        {
            int at = _free - Braces;
            if (b == InputsWord[at])
            {
                if (at + 1 == InputsWord.Length) return false;
                _free = (byte)(_free + 1);
                return true;
            }
            _free = (byte)(b == (byte)'{' ? 1 : 0);
            return true;
        }
        _free = b switch
        {
            (byte)'{' => (byte)(_free >= 1 ? Braces : 1),
            (byte)' ' when _free == Braces => Braces,
            _ => 0,
        };
        return true;
    }
}
