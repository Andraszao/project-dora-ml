using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Doryn.Automation;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Automation.Workflows;

namespace Doryn.Training;

/// <summary>A retry hint: its category (Q-E's breakdown) and its text, one line of at most 120 bytes.</summary>
public sealed record Hint(string Category, string Text);

/// <summary>
/// D-retry's hint (PATHWAY §12, 2026-12-12; Q-E): one deterministic line that says why the scorer refused a plan. It
/// takes the first problem in the scorer's own order (the parser, the ActionPlan schema, the request's registers, then
/// the chain's graph, scope and register checks, or the workflow validator) and describes it with fixed phrases, step
/// numbers, and names from the schema, the registry and the request's registers. It never quotes the model's output:
/// no id, key, value or text the plan wrote reaches the hint (stepmold's rule, PATHWAY_NEXT §10.3 item 8). A "did you
/// mean" names a registered action or parameter. Nothing in the plan is repaired.
/// </summary>
public static class RetryHint
{
    public const string Lead = "refused: ";
    public const int MaxBytes = Doryn.Model.RetryTurn.MaxHintBytes;

    /// <summary>Q-E's categories, in report order.</summary>
    public static readonly string[] Categories = ["json", "schema", "register", "action", "parameter", "type", "reference", "graph", "scope", "workflow", "other"];

    private static readonly Regex StepAt = new(@"^\$\.steps\[(\d+)\]", RegexOptions.CultureInvariant);
    private static readonly Regex Expected = new(@"^expected ((?:object|string|array|number|integer|boolean|null)(?: or (?:object|string|array|number|integer|boolean|null))*), found [a-z]+$", RegexOptions.CultureInvariant);
    private static readonly Regex Length = new(@"^(shorter|longer) than (\d+)$", RegexOptions.CultureInvariant);
    private static readonly Regex Items = new(@"^(fewer|more) than (\d+) items$", RegexOptions.CultureInvariant);
    private static readonly Regex Missing = new(@"^missing required property '(kind|text|steps|action|workflow)'$", RegexOptions.CultureInvariant);
    private static readonly Regex Undeclared = new(@" names undeclared input '[^']*'$", RegexOptions.CultureInvariant);

    /// <summary>
    /// The hint for <paramref name="output"/>, which <see cref="PlanScorer.Score"/> refused (Valid false) when decoded
    /// through <paramref name="view"/>. Throws when the output validates: only a refused plan gets a hint.
    /// </summary>
    public static Hint For(string output, RequestView? view, WorkflowValidator validator)
    {
        JsonNode? json;
        try { json = JsonValues.Parse(output); }
        catch (System.Text.Json.JsonException e) { return Json(e.Message); }
        var plan = ActionPlan.Parse(json, out var problems);
        switch (plan)
        {
            case null:
                return Schema(problems[0], json, validator.Registry);
            case ActionsPlan a:
                if (AdHocChain.Inputs(a.Steps, view) is not ({ } inputs, _)) return Registers(a, view!);
                var findings = AdHocChain.Check(validator, AdHocChain.Build(a.Steps, inputs), view);
                if (findings.Count == 0) throw new ArgumentException("the plan validates; only a refused plan gets a hint");
                return Chain(a, findings[0], validator.Registry);
            case WorkflowPlan w:
                var report = validator.Validate(w.Document);
                if (report.Ok) throw new ArgumentException("the plan validates; only a refused plan gets a hint");
                var stage = report.Findings.Count > 0 ? report.Findings[0].Stage : CheckStage.Schema;
                return Make("workflow", $"the workflow draft fails the {Stage(stage)} check");
            default:
                throw new ArgumentException("a reply validates; only a refused plan gets a hint");
        }
    }

    private static Hint Json(string message) => message.Contains("duplicate key", StringComparison.Ordinal)
        ? Make("json", "an object repeats a key; write each key once")
        : message.Contains("Unicode", StringComparison.Ordinal)
            ? Make("json", "a string isn't valid Unicode")
            : Make("json", "the text isn't one complete JSON object");

    /// <summary>The schema's first complaint: where (a fixed name or a step number) and what, never the plan's text.</summary>
    private static Hint Schema(string problem, JsonNode? json, ActionRegistry registry)
    {
        string where, owner, rest;
        string? written = null;
        var step = StepAt.Match(problem);
        if (step.Success)
        {
            int n = int.Parse(step.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) + 1;
            owner = $"step {n}";
            // The plan failed the schema, so nothing in it has a shape yet: a step can be a string, number, array or
            // null, and indexing one by a key throws. Look up only what is an object; else the hint names no action.
            if (json is JsonObject root && root["steps"] is JsonArray steps && n <= steps.Count
                && steps[n - 1] is JsonObject at && at["action"] is JsonValue a && JsonValues.TypeOf(a) == "string")
                written = a.GetValue<string>();
            string after = problem[step.Length..];
            string? field = new[] { "id", "action", "params" }.FirstOrDefault(f => after.StartsWith($".{f}: ", StringComparison.Ordinal));
            if (field is not null) { where = $"step {n}'s {field}"; rest = after[(field.Length + 3)..]; }
            else if (after.StartsWith(": ", StringComparison.Ordinal)) { where = owner; rest = after[2..]; }
            else { where = owner; rest = after; }
        }
        else
        {
            owner = "the plan";
            string? field = new[] { "kind", "text", "steps", "workflow" }.FirstOrDefault(f => problem.StartsWith($"$.{f}: ", StringComparison.Ordinal));
            if (field is not null)
            {
                where = field switch { "text" => "the reply's text", "workflow" => "the workflow", _ => field };
                rest = problem[(field.Length + 4)..];
            }
            else if (problem.StartsWith("$: ", StringComparison.Ordinal)) { where = owner; rest = problem[3..]; }
            else { where = owner; rest = problem; }
        }

        if (rest.EndsWith("no value is allowed here", StringComparison.Ordinal)) return Make("schema", $"{owner} has a key the schema doesn't allow");
        if (rest.StartsWith("matches ", StringComparison.Ordinal)) return Make("schema", "the plan must be a reply, actions or workflow object");
        if (Expected.Match(rest) is { Success: true } e) return Make("schema", $"{where} must be {Article(e.Groups[1].Value)}");
        if (rest.StartsWith("must equal ", StringComparison.Ordinal) || rest.StartsWith("must be one of ", StringComparison.Ordinal))
            return Make("schema", where == "kind" ? "kind must be reply, actions or workflow" : $"{where} has a value the schema doesn't allow");
        if (Length.Match(rest) is { Success: true } l) return Make("schema", $"{where} is {l.Groups[1].Value} than {l.Groups[2].Value} characters");
        if (Items.Match(rest) is { Success: true } i) return Make("schema", $"{where} has {i.Groups[1].Value} than {i.Groups[2].Value} items");
        if (Missing.Match(rest) is { Success: true } m) return Make("schema", $"{where} is missing {m.Groups[1].Value}");
        if (rest.StartsWith("doesn't match ", StringComparison.Ordinal))
            return where.EndsWith("'s id", StringComparison.Ordinal)
                ? Make("schema", $"{where} must be a lowercase letter, then lowercase letters, digits or _")
                : where.EndsWith("'s action", StringComparison.Ordinal)
                    ? Make("schema", $"{where} isn't a registered action's name"
                                     + (written is not null && Suggest.Closest(written, registry.Names) is { } near ? $" (did you mean {near}?)" : ""))
                    : Make("schema", $"{where} doesn't match its pattern");
        return Make("schema", $"{where} breaks the ActionPlan schema");
    }

    private static string Article(string types) => types.StartsWith('a') || types.StartsWith('i') || types.StartsWith('o') ? "an " + types : "a " + types;

    /// <summary>A step reads a register the request lacks: the first such step, and the registers it has.</summary>
    private static Hint Registers(ActionsPlan plan, RequestView view)
    {
        int n = 0;
        for (int i = 0; i < plan.Steps.Count && n == 0; i++)
            if (view.Bind(AdHocChain.InputsRead([plan.Steps[i]])).Problem is not null) n = i + 1;
        string who = n == 0 ? "a step" : $"step {n}";
        var names = view.Names().ToList();
        return Fit("register", $"{who} reads a register this request doesn't have",
                   names.Count == 0 ? "; it has none" : $"; it has {string.Join(", ", names)}");
    }

    /// <summary>The chain's first finding, located at a step by its id and described without the plan's text.</summary>
    private static Hint Chain(ActionsPlan plan, Finding finding, ActionRegistry registry)
    {
        string m = finding.Message;
        if (finding.Stage == CheckStage.Graph && (m.StartsWith("node id '", StringComparison.Ordinal) || m.StartsWith("edge ", StringComparison.Ordinal)
                                                  || m.StartsWith("cycle: ", StringComparison.Ordinal)))
            return Make("graph", "two steps share an id; give each step its own id");
        if (Locate(plan, m) is not ({ } step, int n, string rest))
            return finding.Stage == CheckStage.Scopes
                ? Fit("scope", "an action needs a scope", $"; a plan may use only {ScopeFree(registry)} actions")
                : Make("other", $"the plan fails the {Stage(finding.Stage)} check");
        if (finding.Stage == CheckStage.Scopes)
            return Fit("scope", $"step {n}'s action needs a scope", $"; a plan may use only {ScopeFree(registry)} actions");
        var action = registry.Find(step.Action);
        if (action is null) return Action(n, step.Action, registry);
        if (rest == " refers to its own output") return Make("reference", $"step {n} reads its own output");
        if (rest.StartsWith(".params.", StringComparison.Ordinal))
        {
            if (rest.EndsWith("; an input is read whole", StringComparison.Ordinal)
                || rest.EndsWith("; an input is read only as a whole string value", StringComparison.Ordinal))
                return Make("register", $"step {n} must read a register whole, as a parameter's entire value");
            if (rest.EndsWith("; a list is read only as a whole array parameter, never as an item or a member", StringComparison.Ordinal))
                return Make("register", $"step {n} must read a list register as an array parameter's entire value");
            var spec = action.Parameters.FirstOrDefault(p => rest.StartsWith($".params.{p.Name}: ", StringComparison.Ordinal));
            if (spec is null) return Make("other", $"step {n} fails the {Stage(finding.Stage)} check");
            string type = spec.Type.ToString().ToLowerInvariant();
            string what = rest[$".params.{spec.Name}: ".Length..];
            if (what.StartsWith("expected ", StringComparison.Ordinal)) return Make("type", $"step {n}'s {spec.Name} must be {Article(type)}");
            if (what.StartsWith("an interpolated string", StringComparison.Ordinal))
                return Make("type", $"step {n}'s {spec.Name} takes {Article(type)}, not text with a reference inside");
            if (what.StartsWith("input '", StringComparison.Ordinal)) return Make("register", $"step {n}'s {spec.Name} takes {Article(type)}; read a register of that type");
            return Make("other", $"step {n} fails the {Stage(finding.Stage)} check");
        }
        if (!rest.StartsWith(": ", StringComparison.Ordinal)) return Make("other", $"step {n} fails the {Stage(finding.Stage)} check");
        string r = rest[2..];
        if (r.StartsWith(step.Action + " has no parameter '", StringComparison.Ordinal))
        {
            string? unknown = step.Params.Select(kv => kv.Key).FirstOrDefault(k => action.Parameters.All(p => p.Name != k));
            string? near = unknown is null ? null : Suggest.Closest(unknown, action.Parameters.Select(p => p.Name));
            return Fit("parameter", $"step {n}'s {action.Name} has no such parameter" + (near is null ? "" : $" (did you mean {near}?)"),
                       $"; it takes {string.Join(", ", action.Parameters.Select(p => p.Name))}");
        }
        if (r.StartsWith("missing required parameter '", StringComparison.Ordinal)
            && action.Parameters.FirstOrDefault(p => p.Required && !step.Params.ContainsKey(p.Name)) is { } required)
            return Make("parameter", $"step {n} is missing {action.Name}'s required parameter {required.Name}");
        if (Undeclared.IsMatch(r)) return Make("register", $"step {n} reads an input this request doesn't have");
        if (r.EndsWith(" names no node", StringComparison.Ordinal)) return Make("reference", $"step {n} reads the output of a step that doesn't exist");
        if (r.EndsWith(", which is not an ancestor along edges", StringComparison.Ordinal))
            return ReadsItself(step)
                ? Make("reference", $"step {n} reads its own output")
                : Make("reference", $"step {n} reads a later step's output; a step reads only earlier steps");
        return Make("reference", $"step {n} has a malformed {{{{ }}}} reference");
    }

    private static bool ReadsItself(PlanStep step)
    {
        try { return Templates.References(step.Params).Any(r => r.Root == TemplateRoot.Node && r.Name == step.Id); }
        catch (TemplateException) { return false; }
    }

    /// <summary>The first step whose id the message names (<c>node '&lt;id&gt;'</c>; a plan's ids can't hold a quote).</summary>
    private static (PlanStep Step, int Number, string After)? Locate(ActionsPlan plan, string message)
    {
        for (int i = 0; i < plan.Steps.Count; i++)
        {
            string prefix = $"node '{plan.Steps[i].Id}'";
            if (message.StartsWith(prefix, StringComparison.Ordinal)) return (plan.Steps[i], i + 1, message[prefix.Length..]);
        }
        return null;
    }

    /// <summary>An action the registry can't find: a version it lacks, or a name it lacks with the nearest registered one.</summary>
    private static Hint Action(int n, string reference, ActionRegistry registry)
    {
        if (ActionRef.Parse(reference) is { } r)
        {
            var versions = registry.All.Where(a => a.Name == r.Name).Select(a => "@" + a.Version).ToList();
            if (versions.Count > 0) return Make("action", $"step {n}'s action has no such version; {r.Name} has {string.Join(", ", versions)}");
            if (Suggest.Closest(r.Name, registry.Names) is { } near) return Make("action", $"step {n}'s action isn't registered (did you mean {near}?)");
        }
        return Make("action", $"step {n}'s action isn't registered");
    }

    private static string ScopeFree(ActionRegistry registry) =>
        string.Join(", ", registry.All.Where(a => a.Scope == ActionScope.None).Select(a => a.Name.Split('.')[0]).Distinct().Order(StringComparer.Ordinal));

    private static string Stage(CheckStage stage) => stage.ToString().ToLowerInvariant();

    private static Hint Make(string category, string text)
    {
        string hint = Lead + text;
        if (Encoding.UTF8.GetByteCount(hint) > MaxBytes) throw new InvalidOperationException($"a {category} hint is longer than {MaxBytes} bytes");
        return new Hint(category, hint);
    }

    /// <summary>A hint with an optional tail, kept only when the whole still fits.</summary>
    private static Hint Fit(string category, string text, string tail) =>
        Encoding.UTF8.GetByteCount(Lead + text + tail) <= MaxBytes ? Make(category, text + tail) : Make(category, text);
}
