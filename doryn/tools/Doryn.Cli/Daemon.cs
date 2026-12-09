using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Doryn.Automation;
using Doryn.Automation.Json;
using Doryn.Automation.Workflows;
using Doryn.Model;

namespace Doryn.Cli;

public sealed record DaemonResponse(int Status, JsonNode Body);

/// <summary>
/// <c>doryn serve</c>: a loopback-only HTTP daemon over the same orchestrator as the CLI. Each request is independent:
/// the daemon holds the loaded weights, the active workflow set and nothing a request computed. It refuses requests
/// whose Host isn't this loopback address (DNS rebinding) and any request that carries an Origin header (browsers),
/// and POSTs must be <c>application/json</c>, so a web page can't drive it. Schedule-triggered active workflows run at
/// their cron times unless <c>--no-schedules</c>.
/// </summary>
public sealed class Daemon
{
    public const int MaxBodyBytes = 64 * 1024;
    public const int MaxThinkTokens = 512;

    private sealed record Snapshot(Orchestrator Orchestrator, ActiveSet Active, ScheduleBook Schedules);

    private readonly Runtime _rt;
    private volatile Snapshot _snapshot = null!;

    public Daemon(Runtime runtime, int port)
    {
        _rt = runtime;
        Port = port;
        Reload();
    }

    public int Port { get; }

    public ActiveSet Active => _snapshot.Active;

    /// <summary>Re-reads active/ and swaps the whole set at once; requests in flight finish on the old one.</summary>
    public void Reload()
    {
        var (orchestrator, active) = _rt.Orchestrate();
        _snapshot = new Snapshot(orchestrator, active, new ScheduleBook(active.Loaded));
    }

    public static int Serve(Args args, TextWriter o)
    {
        args.Expect(0, 0, [.. Runtime.Options, "port", "no-schedules"]);
        int port = args.Int("port", 8765, 1024, 65535);
        using var rt = Runtime.From(args);
        var daemon = new Daemon(rt, port);
        var log = TextWriter.Synchronized(o);
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.Cancel();
        log.WriteLine(JsonValues.ToCompact(daemon.Health()));
        daemon.RunAsync(log, schedules: !args.Has("no-schedules"), stop.Token).GetAwaiter().GetResult();
        return 0;
    }

    /// <summary>Serves until <paramref name="cancel"/> fires.</summary>
    public async Task RunAsync(TextWriter log, bool schedules, CancellationToken cancel)
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        listener.Start();
        using var registration = cancel.Register(listener.Stop);
        var scheduler = schedules ? Task.Run(() => ScheduleLoop(log, cancel), CancellationToken.None) : Task.CompletedTask;
        log.WriteLine($"listening on http://127.0.0.1:{Port}/ (loopback only)");
        while (!cancel.IsCancellationRequested)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { break; }
            _ = Task.Run(() => Serve(context, log), CancellationToken.None);
        }
        await scheduler;
    }

    private void Serve(HttpListenerContext context, TextWriter log)
    {
        var req = context.Request;
        DaemonResponse response;
        try
        {
            response = req.ContentLength64 > MaxBodyBytes
                ? Error(413, $"bodies are limited to {MaxBodyBytes} bytes")
                : ReadBody(req.InputStream) is { } body
                    ? Respond(req.HttpMethod, req.Url?.AbsolutePath ?? "", req.Headers["Host"], req.Headers["Origin"], req.ContentType, body)
                    : Error(413, $"bodies are limited to {MaxBodyBytes} bytes");
        }
        catch (Exception e)
        {
            response = Error(500, $"internal error: {e.GetType().Name}");
            log.WriteLine($"error: {e}");
        }
        byte[] bytes = Encoding.UTF8.GetBytes(JsonValues.ToCompact(response.Body) + "\n");
        context.Response.StatusCode = response.Status;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.ContentLength64 = bytes.Length;
        try
        {
            context.Response.OutputStream.Write(bytes);
            context.Response.Close();
        }
        catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException) { }
    }

    private static string? ReadBody(Stream input)
    {
        var buffer = new byte[MaxBodyBytes + 1];
        int total = 0, read;
        while (total < buffer.Length && (read = input.Read(buffer, total, buffer.Length - total)) > 0) total += read;
        return total > MaxBodyBytes ? null : Encoding.UTF8.GetString(buffer, 0, total);
    }

    /// <summary>The whole request → response mapping, without sockets (so the guards are testable).</summary>
    public DaemonResponse Respond(string method, string path, string? host, string? origin, string? contentType, string body)
    {
        if (!IsLoopbackHost(host)) return Error(403, "the Host header must name this loopback address");
        if (origin is not null) return Error(403, "requests from browsers (with an Origin header) are refused");
        if (path == "/v1/health") return method == "GET" ? new DaemonResponse(200, Health()) : Error(405, "use GET");
        if (path is not ("/v1/route" or "/v1/handle" or "/v1/think" or "/v1/reload")) return Error(404, $"no endpoint {path}");
        if (method != "POST") return Error(405, "use POST");
        if (contentType is null || !contentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
            return Error(415, "POST bodies must be application/json");
        if (path == "/v1/reload")
        {
            Reload();
            return new DaemonResponse(200, Health());
        }
        JsonObject request;
        try
        {
            request = JsonNode.Parse(body.Length == 0 ? "{}" : body, documentOptions: new JsonDocumentOptions { MaxDepth = 32 }) as JsonObject
                      ?? throw new JsonException("expected an object");
        }
        catch (JsonException e) { return Error(400, $"body is not a JSON object: {e.Message}"); }
        return path == "/v1/think" ? Think(request) : Text(request, path);
    }

    private DaemonResponse Text(JsonObject request, string path)
    {
        if (request["request"] is not JsonValue v || v.GetValueKind() != JsonValueKind.String)
            return Error(400, "the body needs a \"request\" string");
        var snapshot = _snapshot;
        string text = v.GetValue<string>();
        return path == "/v1/route"
            ? new DaemonResponse(200, AutomationCommands.DecisionJson(snapshot.Orchestrator.Router.Route(text), snapshot.Active))
            : new DaemonResponse(200, snapshot.Orchestrator.Handle(text).ToJson());
    }

    private DaemonResponse Think(JsonObject request)
    {
        if (_rt.Model is null) return Error(503, "no weights loaded (start with --weights FILE.dwt)");
        if (request["prompt"] is not JsonValue p || p.GetValueKind() != JsonValueKind.String) return Error(400, "the body needs a \"prompt\" string");
        int maxNew = request["max_new_tokens"] is JsonValue n && JsonValues.IsInteger(n) ? n.GetValue<int>() : 64;
        int maxThought = request["max_thought_steps"] is JsonValue t && JsonValues.IsInteger(t) ? t.GetValue<int>() : _rt.Model.Config.MaxThoughtSteps;
        if (maxNew is < 0 or > MaxThinkTokens) return Error(400, $"max_new_tokens must be in 0..{MaxThinkTokens}");
        if (maxThought is < 1 or > 256) return Error(400, "max_thought_steps must be in 1..256");
        bool plan = request["plan"] is JsonValue pl && pl.GetValueKind() == JsonValueKind.True;
        bool trace = request["trace_latent"] is JsonValue tr && tr.GetValueKind() == JsonValueKind.True;
        GenerationResult result;
        try
        {
            result = new Generator(_rt.Model).Generate(new GenerationRequest
            {
                Prompt = p.GetValue<string>(), MaxNewTokens = maxNew, MaxThoughtSteps = maxThought, TraceLatent = trace,
                Mode = plan ? GenerationMode.Plan : GenerationMode.Chat,
            });
        }
        catch (ArgumentException e) { return Error(400, e.Message); }
        return new DaemonResponse(200, new JsonObject
        {
            ["text"] = result.Text, ["stop"] = result.Stop.ToString(), ["json"] = result.Json?.DeepClone(), ["trained"] = _rt.Model.Weights.Trained,
            ["thought_steps"] = new JsonArray(result.Thoughts.Select(x => (JsonNode?)x.Steps).ToArray()),
            ["trace"] = result.Trace is null ? null : new JsonArray(result.Trace.Select(s => (JsonNode?)new JsonObject
            {
                ["step"] = s.Step, ["p_halt"] = s.PHalt, ["delta"] = s.Delta,
                ["lens"] = new JsonArray(s.Top.Select(x => (JsonNode?)ByteTokenizer.Display(x.Token)).ToArray()),
            }).ToArray()),
            ["elapsed_ms"] = Math.Round(result.ElapsedMs, 3), ["fingerprint"] = result.Fingerprint(),
        });
    }

    public JsonObject Health()
    {
        var snapshot = _snapshot;
        return new JsonObject
        {
            ["ok"] = true,
            ["port"] = Port,
            ["active"] = new JsonArray(snapshot.Active.Loaded.Select(w => (JsonNode?)w.Id).ToArray()),
            ["refused"] = new JsonArray(snapshot.Active.Refused.Select(r => (JsonNode?)$"{r.Id}: {r.Reason}").ToArray()),
            ["schedules"] = snapshot.Schedules.Count,
            ["planner"] = _rt.Model is null ? "none (Tier 2 off)" : _rt.Model.Weights.Trained ? "latent" : "latent (untrained weights)",
            ["network"] = _rt.NetworkAllowed ? "allowed for declared hosts" : "off",
            ["sandbox"] = _rt.SandboxRoot,
        };
    }

    /// <summary>Runs every schedule-triggered workflow due in (from, to]; returns one log line each.</summary>
    public IReadOnlyList<string> RunDue(DateTimeOffset from, DateTimeOffset to)
    {
        var snapshot = _snapshot;
        var lines = new List<string>();
        foreach (var (wf, at) in snapshot.Schedules.Due(from, to))
        {
            var run = _rt.Executor.Run(wf, new JsonObject(), _rt.Live);
            lines.Add(JsonValues.ToCompact(new JsonObject
            {
                ["schedule"] = wf.Id, ["at"] = PromotionGate.Timestamp(at), ["ok"] = run.Ok, ["error"] = run.Error,
            }));
        }
        return lines;
    }

    private async Task ScheduleLoop(TextWriter log, CancellationToken cancel)
    {
        var last = DateTimeOffset.UtcNow;
        while (!cancel.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(1), cancel); }
            catch (OperationCanceledException) { break; }
            var now = DateTimeOffset.UtcNow;
            foreach (var line in RunDue(last, now)) log.WriteLine(line);
            last = now;
        }
    }

    private bool IsLoopbackHost(string? host) =>
        host is not null && (host.Equals($"127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase)
                             || host.Equals($"localhost:{Port}", StringComparison.OrdinalIgnoreCase));

    private static DaemonResponse Error(int status, string message) => new(status, new JsonObject { ["ok"] = false, ["error"] = message });
}
