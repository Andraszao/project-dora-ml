using System.Diagnostics;
using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Planning;
using Doryn.Automation.Workflows;
using Doryn.PostHorizon.W1C_TeachCache;
using Doryn.Training;

namespace Doryn.PostHorizon.W2A_Route1;

/// <summary>What runs a plan the route accepted. The host calls it only for an answer whose outcome is
/// <see cref="Route1.Acted"/>, once, with the plan exactly as accepted and the request's view (its registers' values).</summary>
public interface IPlanExecutor
{
    /// <summary>Runs the plan; returns its output, or an error.</summary>
    (JsonNode? Output, string? Error) Run(ActionsPlan plan, RequestView view);
}

/// <summary>Runs a plan as Tier 2 would, in the closed-world dry environment (no file, no network, a fixed clock): the
/// chain is built with the registers it reads and checked again before it runs.</summary>
public sealed class DryRunExecutor(ActionRegistry registry) : IPlanExecutor
{
    private readonly WorkflowValidator _validator = new(registry);
    private readonly WorkflowExecutor _executor = new(registry);

    public (JsonNode? Output, string? Error) Run(ActionsPlan plan, RequestView view)
    {
        var (inputs, problem) = AdHocChain.Inputs(plan.Steps, view);
        if (inputs is null) return (null, problem);
        var chain = AdHocChain.Build(plan.Steps, inputs);
        var findings = AdHocChain.Check(_validator, chain);
        if (findings.Count > 0) return (null, string.Join("; ", findings));
        var run = _executor.Run(chain, AdHocChain.Values(inputs), ActionEnvironment.DryRun());
        return run.Ok ? (run.Output, null) : (null, run.Error);
    }
}

/// <summary>One handled request: its id, the route's answer, its log line, and what the executor gave (null when nothing ran).</summary>
public sealed record HostReply(Uuid128 Id, RouteAnswer Answer, JsonObject Log, (JsonNode? Output, string? Error)? Run);

/// <summary>
/// EXPERIMENTAL (ph/README.md). The log line of one request. It holds no text of the request or of any answer:
/// <list type="bullet">
/// <item><c>id</c>: a UUIDv7-style id (W1C's <see cref="Uuid7Builder"/>) whose tick is the logical tick W1C's ids use,
/// the teach store's version, never a clock; its counter counts the requests at that version.</item>
/// <item><c>outcome</c>: <c>acted</c>, <c>asked</c> or <c>declined</c>; <c>retried</c>: whether a retry was decoded (it
/// ends in one of the three).</item>
/// <item><c>stage</c>: what gave the last answer examined: <c>cap</c>, <c>lookup</c>, <c>cache</c> or <c>model</c>.</item>
/// <item><c>refused_by</c>: who refused the first answer (guard names, <c>rule3</c>, a hint category, <c>unsure</c>,
/// <c>host_cap</c>, <c>workflow</c>); <c>retry_refused_by</c>: who refused the retry, or null.</item>
/// <item><c>cache_ver</c>: the cache's version (the store's); <c>latency_us</c>: the handling's wall time in
/// microseconds, measured for the reader. Nothing asserts it and nothing decides by it.</item>
/// </list>
/// </summary>
public static class RouteLog
{
    public static readonly string[] Fields = ["id", "outcome", "stage", "retried", "refused_by", "retry_refused_by", "cache_ver", "latency_us"];

    public static JsonObject Line(Uuid128 id, RouteAnswer answer, long latencyMicroseconds) => new()
    {
        ["id"] = id.ToString(),
        ["outcome"] = answer.Outcome,
        ["stage"] = answer.Stage,
        ["retried"] = answer.Retried,
        ["refused_by"] = Names(answer.RefusedBy),
        ["retry_refused_by"] = answer.RetryRefusedBy is { } again ? Names(again) : null,
        ["cache_ver"] = answer.CacheVersion,
        ["latency_us"] = latencyMicroseconds,
    };

    private static JsonArray Names(IReadOnlyList<string> names) => new([.. names.Select(n => (JsonNode)n)]);
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). The host in front of Route 1: it asks the route, runs the answer's plan through the
/// executor when, and only when, the outcome is <see cref="Route1.Acted"/>, and writes the log line. A refused plan never
/// reaches the executor: the route gives none for it.
/// </summary>
public sealed class RouteHost(Route1 route, IPlanExecutor? executor, ulong logSeed)
{
    private readonly Uuid7Builder _ids = new(logSeed);

    public Route1 Route => route;

    public HostReply Handle(string? request)
    {
        long start = Stopwatch.GetTimestamp();
        var answer = route.Answer(request);
        (JsonNode?, string?)? run = null;
        if (answer.Outcome == Route1.Acted && executor is not null) run = executor.Run(answer.Plan!, answer.View!);
        long micros = (long)Stopwatch.GetElapsedTime(start).TotalMicroseconds;
        var id = _ids.Next(answer.CacheVersion);
        return new HostReply(id, answer, RouteLog.Line(id, answer, micros), run);
    }
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). Route 1 as the engine's Tier 2 planner, for the CLI wiring PR_NOTES.md describes (not
/// applied): an act is the plan exactly as accepted, any other outcome is the reply the route gave (its own question, the
/// cap's, or a reply it accepted), never a refused plan. The engine's orchestrator then runs the plan as it runs any
/// Tier 2 plan. Requests are answered one at a time (the route's cache and its state rebuild are not thread-safe, and
/// the daemon serves requests in parallel). Each request's log line goes to <see cref="OnLog"/>, and the last one stays
/// in <see cref="LastLog"/>; neither decides anything.
/// </summary>
public sealed class Route1Planner(Route1 route, ulong logSeed) : IPlanner
{
    private readonly RouteHost _host = new(route, null, logSeed);
    private readonly object _gate = new();

    /// <summary>The log line of the last request planned (null before the first).</summary>
    public JsonObject? LastLog { get; private set; }

    /// <summary>Called with each request's log line, inside the planner's lock (so lines come out in request order).</summary>
    public Action<JsonObject>? OnLog { get; set; }

    public PlanResult Plan(string request)
    {
        lock (_gate)
        {
            var reply = _host.Handle(request);
            LastLog = reply.Log;
            OnLog?.Invoke(reply.Log);
            var answer = reply.Answer;
            ActionPlan plan = answer.Plan is { } acts ? acts
                : ActionPlan.Parse(Doryn.Automation.Json.JsonValues.Parse(answer.Text), out _) as ReplyPlan
                  ?? throw new InvalidOperationException("an answer that doesn't act is a reply");
            var generation = answer.Attempts.Count > 0 ? answer.Attempts[^1].Decode?.Generation : null;
            return new PlanResult(plan, answer.Text, null, generation, answer.View);
        }
    }
}
