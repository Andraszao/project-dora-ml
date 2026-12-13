using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Workflows;
using Doryn.Cli;
using Xunit;
using CliApp = Doryn.Cli.Cli;

namespace Doryn.Tests;

/// <summary>A scratch directory for one CLI test: a workflow store, a sandbox and weight files. Deleted on dispose.</summary>
public sealed class CliScratch : IDisposable
{
    public CliScratch()
    {
        Root = Path.Combine(Path.GetTempPath(), "doryn-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(Root, "store", "draft"));
        Directory.CreateDirectory(Path.Combine(Root, "sandbox", "notes"));
        foreach (var id in Flows.Examples) System.IO.File.Copy(Flows.ExamplePath(id), Path.Combine(Root, "store", "draft", id + ".json"));
    }

    public string Root { get; }
    public string Store => Path.Combine(Root, "store");
    public string Sandbox => Path.Combine(Root, "sandbox");
    public string File(string name) => Path.Combine(Root, name);

    public (int Code, string Out, string Err) Run(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        int code = CliApp.Run(args, o, e);
        return (code, o.ToString(), e.ToString());
    }

    public JsonObject Json(params string[] args)
    {
        var (code, output, err) = Run(args);
        Assert.True(code is 0 or 1, $"exit {code}: {err}");
        return (JsonObject)JsonNode.Parse(output)!;
    }

    public void Promote(string id)
    {
        Assert.True(Json("workflow", "verify", id, "--store", Store)["ok"]!.GetValue<bool>());
        Assert.True(Json("workflow", "activate", id, "--store", Store)["ok"]!.GetValue<bool>());
    }

    public void Dispose()
    {
        if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
    }
}

/// <summary>The doryn CLI and daemon end to end (brick 5).</summary>
[Trait(Bricks.Trait, Bricks.Cli)]
public class CliTests
{
    [Fact]
    public void UsageMistakesExitTwoAndNameTheProblem()
    {
        using var s = new CliScratch();
        Assert.Equal(2, s.Run().Code);
        Assert.Equal(0, s.Run("help").Code);
        Assert.Contains("unknown command", s.Run("frobnicate").Err);
        Assert.Contains("unknown option --bogus", s.Run("route", "x", "--bogus", "1").Err);
        Assert.Contains("--out needs a value", s.Run("init-weights", "--out").Err);
        Assert.Contains("--steps must be", s.Run("bench", "--steps", "1,x").Err);
        Assert.Contains("--json takes no value", s.Run("think", "--json=yes").Err);
        Assert.Equal(2, s.Run("workflow", "explode").Code);
    }

    [Fact]
    public void MisspellingsGetASuggestionAndTheRegistryCommandChecksADocument()
    {
        using var s = new CliScratch();
        var (code, _, err) = s.Run("registyr");
        Assert.Equal(2, code);
        Assert.Contains("unknown command 'registyr' (did you mean registry?)", err);
        Assert.DoesNotContain("did you mean", s.Run("frobnicate").Err);
        Assert.Contains("unknown option --stor (did you mean --store?)", s.Run("workflow", "list", "--stor", s.Store).Err);
        Assert.Contains("unknown option --jsn (did you mean --json?)", s.Run("registry", "--jsn").Err);
        Assert.Contains("unknown workflow subcommand 'verfy' (did you mean verify?)", s.Run("workflow", "verfy", "shout").Err);
        Assert.Contains("--check needs a value", s.Run("registry", "--check").Err);
        Assert.Equal(2, s.Run("registry", "--json", "--markdown").Code);

        var registry = JsonNode.Parse(s.Run("registry", "--json").Out)!.AsArray();
        Assert.Equal(20, registry.Count);
        string table = s.Run("registry").Out;
        Assert.Equal(table, s.Run("registry", "--markdown").Out);
        string spec = s.File("spec.md");
        System.IO.File.WriteAllText(spec, $"intro\n{Doryn.Automation.Actions.RegistryDocs.Begin}\n{table}{Doryn.Automation.Actions.RegistryDocs.End}\n");
        var ok = s.Run("registry", "--check", spec);
        Assert.True(ok.Code == 0, ok.Out + ok.Err);
        Assert.Contains("matches the 20 registered actions", ok.Out);
        System.IO.File.WriteAllText(spec, System.IO.File.ReadAllText(spec).Replace("Upper-case", "Uppercase"));
        var drift = s.Run("registry", "--check", spec);
        Assert.Equal(1, drift.Code);
        Assert.Contains("registered: | `text.upper@1`", drift.Out);
        Assert.Contains("did you mean text.upper?", s.Json("route", "/action text.uper {}", "--store", s.Store)["problem"]!.GetValue<string>());
    }

    [Fact]
    public void InitWeightsInfoVerifyRoundTrip()
    {
        using var s = new CliScratch();
        string path = s.File("t.dwt");
        var made = s.Json("init-weights", "--out", path, "--preset", "tiny", "--seed", "5", "--dtype", "f32");
        Assert.False(made["trained"]!.GetValue<bool>());
        var info = s.Json("info", path);
        Assert.Equal(64, info["config"]!["d_model"]!.GetValue<int>());
        Assert.Equal("F32", info["config"]!["dtype"]!.GetValue<string>());
        Assert.Equal("synthetic seed=5 (untrained)", info["provenance"]!.GetValue<string>());
        Assert.True(info["footprint"]!["per_latent_step_bytes"]!.GetValue<long>() > 0);
        Assert.True(s.Json("verify", path)["ok"]!.GetValue<bool>());
        // `info` reports the file's own minor: a model that uses no 1.1 field is still written, and read, as 1.0.
        Assert.Equal("1.0", info["format"]!.GetValue<string>());
        Assert.Equal(0, info["config"]!["request_view"]!.GetValue<int>());
        Assert.Equal(0f, info["config"]!["relative_convergence"]!.GetValue<float>());
        string tau = s.File("tau.dwt");
        Doryn.Weights.WeightFileWriter.Write(Doryn.Model.ModelWeights.Synthetic(
            Doryn.Model.ModelConfig.Tiny with { ConvergenceEpsilon = 0f, RelativeConvergence = 0.02f }, 5), tau);
        var tauInfo = s.Json("info", tau);
        Assert.Equal("1.1", tauInfo["format"]!.GetValue<string>());
        Assert.Equal(0.02f, tauInfo["config"]!["relative_convergence"]!.GetValue<float>());
        Assert.Equal(0f, tauInfo["config"]!["convergence_epsilon"]!.GetValue<float>());
        Assert.True(s.Json("verify", tau)["ok"]!.GetValue<bool>());

        var bytes = System.IO.File.ReadAllBytes(path);
        bytes[bytes.Length / 2] ^= 0x40;
        System.IO.File.WriteAllBytes(path, bytes);
        var (code, output, _) = s.Run("verify", path);
        Assert.Equal(1, code);
        Assert.False(JsonNode.Parse(output)!["ok"]!.GetValue<bool>());
    }

    [Fact]
    public void ThinkTracesEveryLatentStepAndIsDeterministic()
    {
        using var s = new CliScratch();
        string path = s.File("t.dwt");
        s.Json("init-weights", "--out", path, "--preset", "tiny");
        string[] think = ["think", "--weights", path, "--prompt", "plan my day", "--max-thought", "6", "--max-new", "12", "--trace-latent", "--json"];
        var a = s.Json(think);
        var b = s.Json(think);
        Assert.Equal(a["fingerprint"]!.GetValue<string>(), b["fingerprint"]!.GetValue<string>());
        int thoughtSteps = a["thoughts"]!.AsArray().Sum(t => t!["steps"]!.GetValue<int>());
        Assert.Equal(thoughtSteps, a["trace"]!.AsArray().Count);
        Assert.All(a["trace"]!.AsArray(), step => Assert.Equal(5, step!["lens"]!.AsArray().Count));
        Assert.All(a["thoughts"]!.AsArray(), t => Assert.InRange(t!["steps"]!.GetValue<int>(), 1, 6));

        var human = s.Run("think", "--weights", path, "--prompt", "plan my day", "--max-thought", "3", "--max-new", "4", "--trace-latent");
        Assert.Equal(0, human.Code);
        Assert.Contains("untrained", human.Out);
        Assert.Contains("[latent] pos", human.Out);

        var plan = s.Json("think", "--weights", path, "--prompt", "x", "--plan", "--max-new", "40", "--json");
        Assert.Equal("JsonComplete", plan["stop"]!.GetValue<string>());
        Assert.NotNull(plan["json"]);
    }

    [Fact]
    public void ThinkTakesTheSchemaMaskOnlyForAPlan()
    {
        // B-16, opt-in. At the shortest plan's length every byte is forced, whatever the weights: the empty reply.
        using var s = new CliScratch();
        string path = s.File("t.dwt");
        s.Json("init-weights", "--out", path, "--preset", "tiny");
        var chat = s.Run("think", "--weights", path, "--prompt", "x", "--schema-mask");
        Assert.Equal(2, chat.Code);
        Assert.Contains("--schema-mask needs --plan", chat.Err);
        var plan = s.Json("think", "--weights", path, "--prompt", "x", "--plan", "--schema-mask", "--max-new", "26", "--json");
        Assert.Equal("""{"kind":"reply","text":""}""", plan["text"]!.GetValue<string>());
        Assert.Equal("JsonComplete", plan["stop"]!.GetValue<string>());
        var tooShort = s.Run("think", "--weights", path, "--prompt", "x", "--plan", "--schema-mask", "--max-new", "25");
        Assert.Equal(1, tooShort.Code);
        Assert.Contains("at least 26", tooShort.Err);
    }

    [Fact]
    public void SelfCheckMatchesThePinnedKernelHash()
    {
        using var s = new CliScratch();
        var r = s.Json("selfcheck");
        Assert.True(r["match"]!.GetValue<bool>());
        Assert.Equal(Golden.KernelProbe, r["kernel_probe"]!.GetValue<string>());
    }

    [Fact]
    public void WorkflowLifecycleThroughTheCli()
    {
        using var s = new CliScratch();
        var validate = s.Json("workflow", "validate", Path.Combine(s.Store, "draft", "count-words.json"), "--store", s.Store);
        Assert.True(validate["ok"]!.GetValue<bool>());
        Assert.DoesNotContain(Directory.GetFiles(s.Store, "*", SearchOption.AllDirectories), f => !f.Contains("draft"));
        s.Promote("count-words");
        var list = s.Json("workflow", "list", "--store", s.Store);
        Assert.Equal("""["count-words"]""", list["active"]!.ToJsonString());

        System.IO.File.WriteAllText(Path.Combine(s.Sandbox, "notes", "todo.txt"), "one two three four");
        var route = s.Json("route", "count words in notes/todo.txt", "--store", s.Store);
        Assert.Equal("workflow", route["kind"]!.GetValue<string>());
        var run = s.Json("run", "count words in notes/todo.txt", "--store", s.Store, "--sandbox", s.Sandbox);
        Assert.Equal(4, run["output"]!["words"]!.GetValue<int>());
        var direct = s.Json("workflow", "run", "count-words", "--inputs", """{"path":"notes/todo.txt"}""", "--store", s.Store, "--sandbox", s.Sandbox);
        Assert.True(direct["ok"]!.GetValue<bool>());

        // An edit to the active copy makes it refused, and the route disappears.
        string active = Path.Combine(s.Store, "active", "count-words.json");
        System.IO.File.AppendAllText(active, " ");
        Assert.Contains("SHA-256 mismatch", s.Json("workflow", "list", "--store", s.Store)["refused"]![0]!["reason"]!.GetValue<string>());
        Assert.Equal("none", s.Json("route", "count words in notes/todo.txt", "--store", s.Store)["kind"]!.GetValue<string>());
        Assert.Equal(1, s.Run("workflow", "run", "count-words", "--store", s.Store, "--sandbox", s.Sandbox).Code);
    }

    [Fact]
    public void LiveRunsAreOfflineUnlessAllowedAndConfinedToTheSandbox()
    {
        using var s = new CliScratch();
        s.Promote("service-status");
        var (code, output, _) = s.Run("run", "status of api", "--store", s.Store, "--sandbox", s.Sandbox);
        Assert.Equal(1, code);
        Assert.Contains("the network is off", JsonNode.Parse(output)!["error"]!.GetValue<string>());
        Assert.Equal("math", s.Json("run", "what is 6 * 7", "--store", s.Store)["route"]!.GetValue<string>());
        Assert.Contains("no Tier 2 planner", s.Json("run", "write me a poem", "--store", s.Store)["error"]!.GetValue<string>());
        Assert.False(Directory.Exists(Path.Combine(Environment.CurrentDirectory, "sandbox", "notes", "x")));
    }

    [Fact]
    public void BenchReportsScalingFootprintAndAnHonestNullAccuracy()
    {
        using var s = new CliScratch();
        string outPath = s.File("bench.json");
        var r = s.Json("bench", "--preset", "tiny", "--steps", "1,3", "--tokens", "4", "--repeats", "1", "--store", s.Store, "--out", outPath);
        Assert.Equal(r.ToJsonString(), JsonNode.Parse(System.IO.File.ReadAllText(outPath))!.ToJsonString());
        var runs = r["runs"]!.AsArray();
        Assert.Equal([1, 3], runs.Select(x => x!["max_thought_steps"]!.GetValue<int>()));
        Assert.All(runs, x =>
        {
            Assert.True(x!["thought_ms"]!.GetValue<double>() > 0);
            Assert.True(x["decode_tokens_per_second"]!.GetValue<double>() > 0);
            Assert.True(x["depth_decode_tokens_per_second"]!.GetValue<double>() > 0);
            Assert.Null(x["accuracy"]);
        });
        Assert.Null(r["accuracy"]!["value"]);
        Assert.Contains("untrained", r["accuracy"]!["reason"]!.GetValue<string>());
        Assert.True(r["footprint"]!["per_latent_step_bytes"]!.GetValue<long>() < r["footprint"]!["weight_bytes"]!.GetValue<long>());
        Assert.True(r["memory"]!["peak_working_set_bytes"]!.GetValue<long>() > 0);
        // B-7: the report keeps the absolute contract as measured; the gate holds p99 to the pace-scaled budget.
        var router = r["router"]!;
        Assert.Equal(router["p99_ms"]!.GetValue<double>() < 1.0, router["p99_under_1ms"]!.GetValue<bool>());
        Assert.True(router["p99_budget_ms"]!.GetValue<double>() >= 1.0);
        Assert.True(router["machine_pace"]!.GetValue<double>() >= 1.0);
        Assert.True(router["p99_within_budget"]!.GetValue<bool>(), router.ToJsonString());
        if (OperatingSystem.IsLinux() && Directory.Exists(Doryn.Bench.MachineProbe.SysfsCacheRoot))
            Assert.NotEmpty(r["machine"]!["caches"]!.AsArray());
    }

    [Fact]
    public void CacheSizesParseLikeSysfs()
    {
        Assert.Equal(48 * 1024, Doryn.Bench.MachineProbe.ParseSize("48K"));
        Assert.Equal(16L * 1024 * 1024, Doryn.Bench.MachineProbe.ParseSize("16M"));
        Assert.Equal(512, Doryn.Bench.MachineProbe.ParseSize("512"));
        Assert.Null(Doryn.Bench.MachineProbe.ParseSize("lots"));
        Assert.Empty(Doryn.Bench.MachineProbe.ReadCaches("/nonexistent/path"));
    }

    // ---- daemon -----------------------------------------------------------------------------------------------------------

    private static Daemon DaemonFor(CliScratch s, int port = 8765, params string[] extra) =>
        new(Runtime.From(Args.Parse(["--store", s.Store, "--sandbox", s.Sandbox, .. extra])), port);

    private static DaemonResponse Post(Daemon d, string path, string body, string host = "127.0.0.1:8765", string? origin = null,
                                       string contentType = "application/json") =>
        d.Respond("POST", path, host, origin, contentType, body);

    [Fact]
    public void DaemonRefusesForeignHostsBrowsersAndNonJsonBodies()
    {
        using var s = new CliScratch();
        var d = DaemonFor(s);
        Assert.Equal(200, d.Respond("GET", "/v1/health", "127.0.0.1:8765", null, null, "").Status);
        Assert.Equal(200, d.Respond("GET", "/v1/health", "LOCALHOST:8765", null, null, "").Status);
        Assert.Equal(403, d.Respond("GET", "/v1/health", "evil.example.com", null, null, "").Status);
        Assert.Equal(403, d.Respond("GET", "/v1/health", "127.0.0.1:9999", null, null, "").Status);
        Assert.Equal(403, d.Respond("GET", "/v1/health", null, null, null, "").Status);
        Assert.Equal(403, Post(d, "/v1/handle", """{"request":"2+2"}""", origin: "https://evil.example.com").Status);
        Assert.Equal(415, Post(d, "/v1/handle", """{"request":"2+2"}""", contentType: "text/plain").Status);
        Assert.Equal(405, d.Respond("GET", "/v1/handle", "127.0.0.1:8765", null, null, "").Status);
        Assert.Equal(405, Post(d, "/v1/health", "").Status);
        Assert.Equal(404, Post(d, "/v1/exec", "{}").Status);
        Assert.Equal(400, Post(d, "/v1/handle", "[1,2]").Status);
        Assert.Equal(400, Post(d, "/v1/handle", """{"text":"2+2"}""").Status);
        Assert.Equal(503, Post(d, "/v1/think", """{"prompt":"hi"}""").Status);
    }

    [Fact]
    public void DaemonRoutesHandlesThinksAndReloads()
    {
        using var s = new CliScratch();
        string weights = s.File("t.dwt");
        s.Json("init-weights", "--out", weights, "--preset", "tiny");
        var d = DaemonFor(s, 8765, "--weights", weights);
        var math = Post(d, "/v1/handle", """{"request":"what is 0.1 + 0.2?"}""");
        Assert.Equal(200, math.Status);
        Assert.Equal("0.3", math.Body["output"]!["value"]!.ToJsonString());
        Assert.Equal("none", Post(d, "/v1/route", """{"request":"shout hi"}""").Body["kind"]!.GetValue<string>());
        s.Promote("shout");
        Assert.Equal("none", Post(d, "/v1/route", """{"request":"shout hi"}""").Body["kind"]!.GetValue<string>());
        Assert.Equal(200, Post(d, "/v1/reload", "").Status);
        Assert.Equal("HI!", Post(d, "/v1/handle", """{"request":"shout hi"}""").Body["output"]!.GetValue<string>());
        var think = Post(d, "/v1/think", """{"prompt":"hi","max_new_tokens":4,"max_thought_steps":3,"trace_latent":true}""");
        Assert.Equal(200, think.Status);
        Assert.False(think.Body["trained"]!.GetValue<bool>());
        Assert.NotEmpty(think.Body["trace"]!.AsArray());
        Assert.Equal(400, Post(d, "/v1/think", """{"prompt":"hi","max_new_tokens":100000}""").Status);
        // A Tier 2 request with untrained weights: valid JSON comes back, it just isn't a usable plan.
        var tier2 = Post(d, "/v1/handle", """{"request":"organise my inbox"}""");
        Assert.Equal(2, tier2.Body["tier"]!.GetValue<int>());
    }

    [Fact]
    public void DaemonRunsDueSchedulesInsideTheSandbox()
    {
        using var s = new CliScratch();
        s.Promote("daily-digest");
        System.IO.File.WriteAllText(Path.Combine(s.Sandbox, "notes", "todo.txt"), "milk\nbread");
        var d = DaemonFor(s);
        var monday = new DateTimeOffset(2026, 3, 2, 8, 0, 0, TimeSpan.Zero);
        Assert.Empty(d.RunDue(monday, monday.AddMinutes(44)));
        var lines = d.RunDue(monday.AddMinutes(44), monday.AddMinutes(46));
        Assert.Contains("\"ok\":true", Assert.Single(lines));
        Assert.Equal("2 words; first item: milk", System.IO.File.ReadAllText(Path.Combine(s.Sandbox, "notes", "digest.txt")));
        var saturday = new DateTimeOffset(2026, 3, 7, 0, 0, 0, TimeSpan.Zero);
        Assert.Empty(d.RunDue(saturday, saturday.AddDays(1)));
        Assert.Equal(new DateTimeOffset(2026, 3, 9, 8, 45, 0, TimeSpan.Zero),
                     new ScheduleBook(d.Active.Loaded).Next(saturday));
    }

    [Fact]
    public async Task DaemonServesOverRealLoopbackHttp()
    {
        using var s = new CliScratch();
        int port;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        var d = DaemonFor(s, port);
        using var stop = new CancellationTokenSource();
        var log = new StringWriter();
        var serving = d.RunAsync(TextWriter.Synchronized(log), schedules: false, stop.Token);
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(10) };
        var health = await http.GetStringAsync("v1/health");
        Assert.True(JsonNode.Parse(health)!["ok"]!.GetValue<bool>());
        var reply = await http.PostAsync("v1/handle", new StringContent("""{"request":"/math 2^10"}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        Assert.Equal("1024", JsonNode.Parse(await reply.Content.ReadAsStringAsync())!["output"]!["value"]!.ToJsonString());
        var plain = await http.PostAsync("v1/handle", new StringContent("""{"request":"1+1"}""", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, plain.StatusCode);
        var big = await http.PostAsync("v1/handle", new StringContent(new string('x', Daemon.MaxBodyBytes + 10), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode);
        stop.Cancel();
        await serving.WaitAsync(TimeSpan.FromSeconds(10));
    }

    /// <summary>
    /// Runs the built CLI as a child process. Both pipes are drained at once: a child that fills its stderr pipe (64 KiB
    /// on Linux) while the parent reads only stdout blocks forever, and the parent with it (B-12). A child that outlives
    /// the timeout is killed and the test fails, so a hang is a red gate, never a stuck one.
    /// </summary>
    private static (int Code, string Out, string Err) RunChild(TimeSpan timeout, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(typeof(Program).Assembly.Location);
        foreach (var a in args) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeout))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            Assert.Fail($"the child process didn't exit within {timeout.TotalSeconds} s (a pipe nobody reads?)");
        }
        process.WaitForExit(); // after the timed wait, this one also waits for both pipes to reach end of file
        return (process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    [Fact]
    public void TheBuiltExecutableRunsAsAProcess()
    {
        var (code, output, err) = RunChild(TimeSpan.FromSeconds(60), "selfcheck");
        Assert.True(code == 0, err);
        Assert.Contains(Golden.KernelProbe, output);
        Assert.Equal("", err);
    }

    [Fact]
    public void AChildThatFillsItsErrorPipeStillFinishes()
    {
        // A usage error echoes the argument, so about 100 KB goes to stderr: more than a pipe holds.
        string huge = new('x', 100_000);
        var (code, output, err) = RunChild(TimeSpan.FromSeconds(30), "selfcheck", huge);
        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Contains("unexpected argument 'xxxx", err);
        Assert.True(err.Length > 100_000, $"stderr was {err.Length} characters");
    }

    [Fact]
    public void ReloadRefusesOverlappingPhraseTriggers()
    {
        using var s = new CliScratch();
        s.Promote("shout");
        var d = DaemonFor(s);
        Assert.Equal("shout", Post(d, "/v1/route", """{"request":"shout hi"}""").Body["target"]!.GetValue<string>());
        // A second workflow with shout's pattern, copied into active/ by hand with a matching record.
        var bytes = Encoding.UTF8.GetBytes(System.IO.File.ReadAllText(Flows.ExamplePath("shout")).Replace("\"id\": \"shout\"", "\"id\": \"aa-yell\""));
        var store = new WorkflowStore(s.Store);
        store.WriteDocument(WorkflowStage.Active, "aa-yell", bytes);
        store.WriteRecord(WorkflowStage.Active, "aa-yell", new JsonObject { ["id"] = "aa-yell", ["sha256"] = PromotionGate.Sha256Hex(bytes) });
        var health = Post(d, "/v1/reload", "");
        Assert.Equal(200, health.Status);
        Assert.Empty(health.Body["active"]!.AsArray());
        var refused = health.Body["refused"]!.AsArray().Select(r => r!.GetValue<string>()).ToList();
        Assert.Equal(2, refused.Count);
        Assert.StartsWith("aa-yell: overlapping phrase trigger", refused[0]);
        Assert.StartsWith("shout: overlapping phrase trigger", refused[1]);
        Assert.Equal("none", Post(d, "/v1/route", """{"request":"shout hi"}""").Body["kind"]!.GetValue<string>());
    }
}
