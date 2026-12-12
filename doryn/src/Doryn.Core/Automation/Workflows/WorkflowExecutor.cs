using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;

namespace Doryn.Automation.Workflows;

public sealed record NodeRun(string Id, string Action, JsonNode? Output, string? Error);

public sealed record RunResult(JsonNode? Output, string? Error, string? FailedNode, IReadOnlyList<NodeRun> Trace)
{
    public bool Ok => Error is null;

    public static RunResult Failed(string error, IReadOnlyList<NodeRun> trace, string? node = null) => new(null, error, node, trace);
}

/// <summary>
/// Runs a workflow's DAG: binds inputs, orders nodes (Kahn, ties by file order), resolves templates, and calls each
/// registered action through a context that enforces the workflow's permissions. Runs nothing but registered actions,
/// re-checks scopes and parameter types at run time, stops at the first failing node, and fails a run whose output
/// breaks the workflow's output_schema (live runs and dry runs alike).
/// </summary>
public sealed class WorkflowExecutor(ActionRegistry registry, long maxRunChars = WorkflowExecutor.MaxRunChars)
{
    /// <summary>Largest value (compact JSON characters) a node may produce.</summary>
    public const int MaxValueChars = 8 * 1024 * 1024;

    /// <summary>Largest total of every node's output in one run (B-10: up to 1024 unrolled nodes, each up to MaxValueChars).</summary>
    public const long MaxRunChars = 32L * 1024 * 1024;

    public ActionRegistry Registry => registry;

    public RunResult Run(WorkflowDefinition wf, JsonObject inputs, ActionEnvironment environment)
    {
        var trace = new List<NodeRun>();
        if (wf.ExecutionOrder != WorkflowGraph.ExecutionOrder)
            return RunResult.Failed($"execution_order {wf.ExecutionOrder} is not supported (this build runs {WorkflowGraph.ExecutionOrder})", trace);
        if (BindInputs(wf, inputs, out var bound) is { } bindError) return RunResult.Failed(bindError, trace);
        var order = WorkflowGraph.Order(wf);
        if (order is null) return RunResult.Failed("the graph has a cycle", trace);
        var context = new ActionContext(environment, wf.Permissions);
        var outputs = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        var scope = new TemplateScope(bound, outputs);
        long held = 0;
        foreach (var node in order)
        {
            var (output, error, chars) = RunNode(wf, node, scope, context);
            trace.Add(new NodeRun(node.Id, node.Action, JsonValues.Clone(output), error));
            if (error is not null) return RunResult.Failed($"node '{node.Id}' ({node.Action}): {error}", trace, node.Id);
            held += chars;
            if (held > maxRunChars)
                return RunResult.Failed($"node '{node.Id}' ({node.Action}): the run's outputs total more than {maxRunChars} characters", trace, node.Id);
            outputs[node.Id] = output;
        }
        JsonNode? result;
        try { result = Templates.Resolve(wf.Output, scope); }
        catch (Exception e) when (e is ActionException or TemplateException) { return RunResult.Failed($"output: {e.Message}", trace); }
        if (wf.OutputSchema is { } contract)
        {
            var violations = contract.Validate(result);
            if (violations.Count > 0) return RunResult.Failed($"output contract (output_schema): {string.Join("; ", violations.Take(3))}", trace);
        }
        return new RunResult(result, null, null, trace);
    }

    private (JsonNode? Output, string? Error, long Chars) RunNode(WorkflowDefinition wf, WorkflowNode node, TemplateScope scope, ActionContext context)
    {
        var action = registry.Find(node.Action);
        if (action is null) return (null, registry.Problem(node.Action), 0);
        var missing = action.Scope & ~wf.Permissions.Scopes;
        if (missing != ActionScope.None) return (null, $"needs {Scopes.Describe(missing)}, which this workflow wasn't granted", 0);
        JsonObject parameters;
        try { parameters = (JsonObject)Templates.Resolve(node.Params, scope)!; }
        catch (Exception e) when (e is ActionException or TemplateException) { return (null, e.Message, 0); }
        if (CheckParameters(action, parameters) is { } paramError) return (null, paramError, 0);
        try
        {
            var output = action.Execute(parameters, context);
            int chars = JsonValues.ToCompact(output).Length;
            return chars > MaxValueChars ? (null, $"output is larger than {MaxValueChars} characters", 0) : (output, null, chars);
        }
        catch (ActionException e) { return (null, e.Message, 0); }
        catch (Exception e) when (e is not OutOfMemoryException) { return (null, $"internal error ({e.GetType().Name}): {e.Message}", 0); }
    }

    /// <summary>Resolved parameters against the action's declaration: required present, nothing unknown, types right.</summary>
    public static string? CheckParameters(IAtomicAction action, JsonObject parameters)
    {
        foreach (var (name, value) in parameters)
        {
            var spec = action.Parameters.FirstOrDefault(p => p.Name == name);
            if (spec is null) return $"unknown parameter '{name}'";
            if (!ParamTypes.Matches(spec.Type, value))
                return $"parameter '{name}' must be {spec.Type.ToString().ToLowerInvariant()}, got {JsonValues.TypeOf(value)}";
        }
        var absent = action.Parameters.FirstOrDefault(p => p.Required && !parameters.ContainsKey(p.Name));
        return absent is null ? null : $"missing required parameter '{absent.Name}'";
    }

    /// <summary>Given inputs → bound inputs: unknown names refused, types checked, defaults filled, absent optional = null.</summary>
    public static string? BindInputs(WorkflowDefinition wf, JsonObject given, out JsonObject bound)
    {
        bound = new JsonObject();
        foreach (var (name, _) in given)
            if (wf.FindInput(name) is null) return $"unknown input '{name}'";
        foreach (var spec in wf.Inputs)
        {
            if (given.TryGetPropertyValue(spec.Name, out var value))
            {
                if (!InputTypes.Matches(spec.Type, value)) return $"input '{spec.Name}' must be {spec.Type}, got {JsonValues.TypeOf(value)}";
                bound[spec.Name] = JsonValues.Clone(value);
            }
            else if (spec.HasDefault) bound[spec.Name] = JsonValues.Clone(spec.Default);
            else if (spec.Required) return $"missing required input '{spec.Name}'";
            else bound[spec.Name] = null;
        }
        return null;
    }
}

public sealed record TestOutcome(string Name, bool Passed, string? Problem, RunResult Run);

/// <summary>
/// Stage 4: each test runs twice in a sealed environment (fixture files and HTTP, fixed clock). Both runs must meet the
/// expectation and agree with each other, including the files they leave behind.
/// </summary>
public sealed class DryRunner(WorkflowExecutor executor)
{
    public IReadOnlyList<TestOutcome> RunAll(WorkflowDefinition wf) => wf.Tests.Select(t => Run(wf, t)).ToList();

    public TestOutcome Run(WorkflowDefinition wf, WorkflowTest test)
    {
        var (first, firstPrint) = Once(wf, test);
        var (second, secondPrint) = Once(wf, test);
        string? problem = Expectation(test, first);
        if (problem is null && firstPrint != secondPrint) problem = "two runs of the same test differ (nondeterministic)";
        return new TestOutcome(test.Name, problem is null, problem, first);
    }

    private (RunResult Run, string Fingerprint) Once(WorkflowDefinition wf, WorkflowTest test)
    {
        var environment = test.Fixtures.Environment();
        var run = executor.Run(wf, (JsonObject)test.Inputs.DeepClone(), environment);
        var sb = new StringBuilder();
        sb.Append(JsonValues.ToCompact(run.Output)).Append('\u0001').Append(run.Error).Append('\u0001');
        foreach (var (path, content) in ((FixtureFileStore)environment.Files).Files.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            sb.Append(path).Append('\u0002').Append(content).Append('\u0001');
        return (run, sb.ToString());
    }

    private static string? Expectation(WorkflowTest test, RunResult run)
    {
        if (test.ExpectsError)
        {
            if (run.Ok) return $"expected an error containing \"{test.ExpectError}\", but the run succeeded";
            return run.Error!.Contains(test.ExpectError!, StringComparison.Ordinal)
                ? null : $"expected an error containing \"{test.ExpectError}\", got \"{run.Error}\"";
        }
        if (!run.Ok) return $"run failed: {run.Error}";
        return JsonValues.DeepEquals(run.Output, test.ExpectOutput)
            ? null : $"output {JsonValues.ToCompact(run.Output)} != expected {JsonValues.ToCompact(test.ExpectOutput)}";
    }
}
