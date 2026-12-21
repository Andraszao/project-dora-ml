using System.Diagnostics;
using System.Text.Json.Nodes;
using Doryn.Cli;
using Doryn.Training;
using Xunit;
using CliApp = Doryn.Cli.Cli;

namespace Doryn.Tests;

/// <summary>
/// <c>tools/pass2.sh</c>, Pass 2's driver (PATHWAY §12, 2026-12-12 to 2026-12-15): its plan, that every command in it
/// parses, its guards (build B at D-schema, the owner's go-ahead before the exam, the exam's report before probe-a2),
/// its resumes and which build runs what, against two stubs in place of build A's and build B's doryn, so nothing
/// trains; <c>build-dschema</c> in a scratch git repository; and <c>baseline --request-view 1</c>, the register-form B0
/// that the driver scores on validation beside B0.
/// </summary>
[Trait(Bricks.Trait, Bricks.Cli)]
public sealed class Pass2DriverTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("doryn-pass2-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Runs => Path.Combine(_dir, "runs");
    private string Calls => Path.Combine(_dir, "calls.txt");
    private static string Script => Path.Combine(ScaffoldTests.DorynRoot(), "tools", "pass2.sh");

    /// <summary>
    /// Every line the plan prints, in order ("doryn" is build A, "doryn-b" build B). PATHWAY §12, 2026-12-12: N = 2,600
    /// steps at batch 32 (fixed by <see cref="TrainingPlan.BatchSize"/>, so no option), τ_r = 0.02 and argument
    /// registers (request view 1) in every arm; Pass 2's arms and seeds as <c>select --matrix pass2</c> reads them.
    /// 2026-12-15: D-schema on build B after both builds decode each chosen model, then the go-ahead, then the exam.
    /// </summary>
    private List<string> ExpectedPlan()
    {
        string r = Runs;
        var plan = new List<string>
        {
            "doryn data check --pass 2",
            $"doryn baseline --pass 2 --split validation --out {r}/b0/validation.json",
            $"doryn baseline --pass 2 --split validation --request-view 1 --out {r}/b0/validation-registers.json",
        };
        foreach (ulong seed in TrainingPlan.Seeds)
            foreach (var arm in MatrixPlan.Pass2.Arms)
            {
                string run = $"{r}/{MatrixCommands.RunName(arm, seed)}";
                plan.Add($"doryn train --arm {TrainingPlan.Name(arm)} --seed {seed} --steps 2600 --pass 2 --request-view 1 "
                         + $"--relative-convergence 0.02 --out {run}");
                plan.Add($"doryn score --run {run}");
            }
        plan.AddRange([
            $"doryn select --runs {r} --matrix {MatrixPlan.Pass2.Name}",
            $"doryn-b dschema list --runs {r}",
            $"doryn {Eval("{weights}", "{arm}", "{stage}")} --plans {r}/dschema/a/{{name}}.json",
            $"doryn-b {Eval("{weights}", "{arm}", "{stage}")} --plans {r}/dschema/b/{{name}}.json",
            $"doryn-b dschema decide --runs {r}",
            $"require {r}/dschema/decision.json",
            $"require {r}/exam/go.json",
            $"doryn-b exam --runs {r}",
            $"require {r}/exam/report.json",
            $"doryn-b probe-a2 --runs {r}",
        ]);
        return plan;
    }

    private static string Eval(string weights, string arm, string stage) =>
        $"eval --pass 2 --split validation --decode masked --weights {weights} --arm {arm} --stage {stage}";

    /// <summary>
    /// The calls the stubs record ("A ..." or "B ..."), with D-schema's two evals once per chosen model, in order.
    /// </summary>
    private List<string> PlannedCalls(params string[] chosen)
    {
        var calls = new List<string>();
        foreach (var line in ExpectedPlan())
        {
            string call = line.StartsWith("doryn-b ", StringComparison.Ordinal) ? "B " + line[8..]
                        : line.StartsWith("doryn ", StringComparison.Ordinal) ? "A " + line[6..] : "";
            if (call == "") continue;
            if (!call.Contains("{name}", StringComparison.Ordinal)) { calls.Add(call); continue; }
            if (call.StartsWith("B ", StringComparison.Ordinal)) continue; // the A line expands both, model by model
            foreach (var c in chosen)
            {
                var w = c.Split(' ');
                calls.Add($"A {Eval(w[1], w[2], w[3])} --plans {Runs}/dschema/a/{w[0]}.json");
                calls.Add($"B {Eval(w[1], w[2], w[3])} --plans {Runs}/dschema/b/{w[0]}.json");
            }
        }
        return calls;
    }

    /// <summary>Runs bash with both pipes drained, PASS2_RUNS set and each stub set only when given.</summary>
    private (int Code, string Out, string Err) Bash(string? doryn, string? dorynB, IReadOnlyDictionary<string, string>? env,
                                                    params string[] args)
    {
        var start = new ProcessStartInfo("bash") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) start.ArgumentList.Add(a);
        start.Environment.Remove("PASS2_DORYN");
        start.Environment.Remove("PASS2_DORYN_B");
        start.Environment["PASS2_RUNS"] = Runs;
        if (doryn is not null) start.Environment["PASS2_DORYN"] = doryn;
        if (dorynB is not null) start.Environment["PASS2_DORYN_B"] = dorynB;
        foreach (var (k, v) in env ?? new Dictionary<string, string>()) start.Environment[k] = v;
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromSeconds(60)))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            Assert.Fail("bash didn't exit within 60 s");
        }
        process.WaitForExit();
        return (process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    /// <summary>
    /// A stand-in for one build's doryn that records each call, tagged A or B. It exits 1 on a call that starts with
    /// STUB_FAIL; its <c>dschema list</c> prints STUB_LIST; its <c>dschema decide</c> writes the decision only when
    /// STUB_DECIDE is "write"; its exam writes the report only when STUB_EXAM is "report".
    /// </summary>
    private string Stub(string tag)
    {
        string path = Path.Combine(_dir, "doryn-stub-" + tag);
        File.WriteAllText(path, """
            #!/usr/bin/env bash
            echo "TAG $*" >>"$STUB_CALLS"
            if [[ -n "${STUB_FAIL:-}" && "$*" == "$STUB_FAIL"* ]]; then exit 1; fi
            if [[ "$1 $2" == "dschema list" && -n "${STUB_LIST:-}" ]]; then printf '%s\n' "$STUB_LIST"; fi
            if [[ "$1 $2" == "dschema decide" && "${STUB_DECIDE:-}" == write ]]; then echo '{}' >"$PASS2_RUNS/dschema/decision.json"; fi
            if [[ "$1" == exam && "${STUB_EXAM:-}" == report ]]; then mkdir -p "$PASS2_RUNS/exam"; echo '{}' >"$PASS2_RUNS/exam/report.json"; fi
            exit 0
            """.Replace("TAG", tag).Replace("\r\n", "\n") + "\n");
        if (!OperatingSystem.IsWindows()) // the driver is bash, run on Linux
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private (int Code, string Out, List<string> Calls) RunStubbed(string? exam = null, string? fail = null, bool buildB = true,
                                                                  string[]? chosen = null, bool decide = false)
    {
        var env = new Dictionary<string, string>
        {
            ["STUB_CALLS"] = Calls, ["STUB_EXAM"] = exam ?? "", ["STUB_FAIL"] = fail ?? "",
            ["STUB_LIST"] = string.Join("\n", chosen ?? []), ["STUB_DECIDE"] = decide ? "write" : "",
        };
        var (code, output, err) = Bash(Stub("A"), buildB ? Stub("B") : null, env, Script);
        Assert.Equal("", err);
        return (code, output, File.Exists(Calls) ? [.. File.ReadAllLines(Calls)] : []);
    }

    private void Touch(string relative)
    {
        string path = Path.Combine(Runs, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{}\n");
    }

    private List<string> Matrix() =>
        [.. PlannedCalls().Where(c => c.StartsWith("A train ", StringComparison.Ordinal) || c.StartsWith("A score ", StringComparison.Ordinal))];

    [Fact]
    public void TheDriverIsValidBash()
    {
        var (code, _, err) = Bash(null, null, null, "-n", Script);
        Assert.True(code == 0, err);
    }

    [Fact]
    public void ThePlanIsPass2sMatrixInOrderAndRunsNothing()
    {
        var (code, output, err) = Bash(null, null, null, Script, "--print-plan");
        Assert.True(code == 0, err);
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        Assert.Equal(ExpectedPlan(), lines);
        Assert.Equal(12, lines.Count(l => l.StartsWith("doryn train ", StringComparison.Ordinal)));
        Assert.DoesNotContain(lines, l => l.Contains("--batch-size", StringComparison.Ordinal));
        Assert.False(Directory.Exists(Runs), "--print-plan must create nothing");
    }

    [Fact]
    public void EveryPlannedCommandParses()
    {
        // With a data folder that doesn't exist, a command whose options all parse fails on the data or the missing
        // runs (1), never on usage (2). 'dschema list' takes no data folder. The batch size has no option: train refuses
        // one. Every call here names the missing folder, so a CLI that stopped refusing unknown options fails fast on
        // the data instead of training 2,600 steps in-process.
        string missing = Path.Combine(_dir, "no-data");
        foreach (string call in PlannedCalls($"A0-s2026 {Path.Combine(_dir, "x.dwt")} A0 0"))
        {
            var o = new StringWriter();
            var e = new StringWriter();
            string[] args = call[2..].Split(' ');
            if (!call.StartsWith("B dschema list ", StringComparison.Ordinal)) args = [.. args, "--dir", missing];
            int code = CliApp.Run(args, o, e);
            Assert.True(code == 1, $"doryn {call}: exit {code}, {e}");
            Assert.DoesNotContain("unknown option", e.ToString(), StringComparison.Ordinal);
        }
        var err = new StringWriter();
        Assert.Equal(2, CliApp.Run([.. PlannedCalls().First(c => c.StartsWith("A train ", StringComparison.Ordinal))[2..].Split(' '),
                                    "--batch-size", "32", "--dir", missing], new StringWriter(), err));
        Assert.Contains("unknown option --batch-size", err.ToString(), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Runs));
    }

    [Fact]
    public void WithoutBuildBTheDriverStopsAfterTheSelection()
    {
        var (code, output, calls) = RunStubbed(exam: "report", buildB: false);
        Assert.Equal(3, code);
        var planned = PlannedCalls();
        int select = planned.FindIndex(c => c.StartsWith("A select ", StringComparison.Ordinal));
        Assert.Equal(planned.Take(select + 1), calls);
        Assert.Contains("build-dschema", output, StringComparison.Ordinal);
    }

    [Fact]
    public void DSchemaRunsOnBuildBAfterBothBuildsDecodeAndTheExamWaitsForTheGoAhead()
    {
        string[] chosen = [$"A0-s2026 {Runs}/chosen/A0-s2026.dwt A0 0", $"A2-s2026 {Runs}/chosen/A2-s2026.dwt A2 3"];
        var (code, output, calls) = RunStubbed(exam: "report", chosen: chosen, decide: true);
        Assert.Equal(3, code);
        var planned = PlannedCalls(chosen);
        int decide = planned.FindIndex(c => c.StartsWith("B dschema decide ", StringComparison.Ordinal));
        Assert.Equal(planned.Take(decide + 1), calls);
        Assert.Equal(2, calls.Count(c => c.StartsWith("A eval ", StringComparison.Ordinal)));
        Assert.Equal(2, calls.Count(c => c.StartsWith("B eval ", StringComparison.Ordinal)));
        Assert.DoesNotContain(calls, c => c.StartsWith("B exam ", StringComparison.Ordinal));
        Assert.Contains("go-ahead", output, StringComparison.Ordinal);

        // Without a decision from 'dschema decide', the driver stops there too.
        File.Delete(Calls);
        File.Delete(Path.Combine(Runs, "dschema", "decision.json"));
        (code, output, calls) = RunStubbed(chosen: chosen);
        Assert.Equal(3, code);
        Assert.StartsWith("B dschema decide ", calls[^1], StringComparison.Ordinal);
        Assert.Contains("hasn't", output, StringComparison.Ordinal);
    }

    [Fact]
    public void OnceDSchemaHasStartedTheSelectionIsntRewritten()
    {
        string[] chosen = [$"A0-s2026 {Runs}/chosen/A0-s2026.dwt A0 0"];
        Touch("dschema/a/A0-s2026.json");
        var (code, _, calls) = RunStubbed(chosen: chosen);
        Assert.Equal(3, code);
        Assert.DoesNotContain(calls, c => c.StartsWith("A select ", StringComparison.Ordinal));
        Assert.DoesNotContain(calls, c => c.StartsWith("A eval ", StringComparison.Ordinal));
        Assert.Equal([$"B dschema list --runs {Runs}", PlannedCalls(chosen).Single(c => c.StartsWith("B eval ", StringComparison.Ordinal)),
                      $"B dschema decide --runs {Runs}"], calls.Skip(3 + Matrix().Count));
    }

    [Fact]
    public void TheExamFollowsTheGoAheadOnBuildBAndProbeA2FollowsTheExamsReport()
    {
        Touch("dschema/decision.json");
        Touch("exam/go.json");
        var (code, output, calls) = RunStubbed(exam: "report");
        Assert.True(code == 0, output);
        List<string> expected = [.. PlannedCalls().Take(3), .. Matrix(), $"B exam --runs {Runs}", $"B probe-a2 --runs {Runs}"];
        Assert.Equal(expected, calls);
    }

    [Fact]
    public void ProbeA2NeverRunsWithoutTheExamsReport()
    {
        Touch("dschema/decision.json");
        Touch("exam/go.json");
        var (code, output, calls) = RunStubbed(exam: "none");
        Assert.Equal(3, code);
        Assert.StartsWith("B exam ", calls[^1], StringComparison.Ordinal);
        Assert.DoesNotContain(calls, c => c.StartsWith("B probe-a2", StringComparison.Ordinal));
        Assert.Contains("probe-a2 runs only after the exam has reported", output, StringComparison.Ordinal);
    }

    [Fact]
    public void AResumeSkipsWhatIsDone()
    {
        // B0's reports, the decision, the go-ahead, the exam's seal and report exist: train and score resume
        // themselves, select, D-schema and the exam are skipped, and probe-a2 runs. With its report too, nothing after
        // the matrix runs.
        foreach (string f in new[] { "b0/validation.json", "b0/validation-registers.json", "dschema/decision.json", "exam/go.json",
                                     "exam/seal.json", "exam/report.json" })
            Touch(f);
        var (code, output, calls) = RunStubbed();
        Assert.True(code == 0, output);
        List<string> resumed = [PlannedCalls()[0], .. Matrix(), PlannedCalls()[^1]];
        Assert.Equal(resumed, calls);

        File.Delete(Calls);
        Touch("probe/report.json");
        (code, output, calls) = RunStubbed();
        Assert.True(code == 0, output);
        Assert.Equal(resumed[..^1], calls);
    }

    [Fact]
    public void AFailingCommandStopsTheDriver()
    {
        var (code, _, calls) = RunStubbed(fail: "train --arm A2 --seed 2027");
        Assert.Equal(1, code);
        Assert.StartsWith("A train --arm A2 --seed 2027 ", calls[^1], StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>build-dschema</c> in a scratch repository, with a stand-in for dotnet: build B is a later clean commit, its
    /// GOLDEN names both commits and the two files' blobs, and it refuses when either file differs between A and B,
    /// when B is A, and when build B exists.
    /// </summary>
    [Fact]
    public void BuildBIsALaterCleanCommitWhoseGoldenFilesMatchBuildAs()
    {
        string repo = Path.Combine(_dir, "repo");
        string doryn = Path.Combine(repo, "doryn");
        Directory.CreateDirectory(Path.Combine(doryn, "tools"));
        File.Copy(Script, Path.Combine(doryn, "tools", "pass2.sh"));
        string bin = Path.Combine(_dir, "path");
        Directory.CreateDirectory(bin);
        File.WriteAllText(Path.Combine(bin, "dotnet"), """
            #!/usr/bin/env bash
            mkdir -p tools/Doryn.Cli/bin/Release/net8.0 && echo built >tools/Doryn.Cli/bin/Release/net8.0/doryn.dll
            """.Replace("\r\n", "\n") + "\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Path.Combine(bin, "dotnet"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        void Put(string relative, string text)
        {
            string path = Path.Combine(doryn, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        string Git(params string[] args)
        {
            var (code, output, err) = Bash(null, null, null, ["-c", "cd \"$0\" && git -c user.name=t -c user.email=t@example.invalid "
                                           + "-c commit.gpgsign=false \"$@\"", repo, .. args]);
            Assert.True(code == 0, err);
            return output.Trim();
        }
        (int Code, string Out) Build()
        {
            var env = new Dictionary<string, string> { ["PATH"] = bin + ":" + Environment.GetEnvironmentVariable("PATH") };
            var (code, output, err) = Bash(null, null, env, Path.Combine(doryn, "tools", "pass2.sh"), "build-dschema");
            return (code, output + err);
        }
        foreach (var f in DSchemaCommands.GoldenPaths) Put(f, "same\n");
        Put(".gitignore", "tools/Doryn.Cli/bin/\n");
        Git("init", "-q");
        Git("add", "-A");
        Git("commit", "-qm", "A");
        string a = Git("rev-parse", "HEAD");
        Directory.CreateDirectory(Path.Combine(Runs, "bin"));
        File.WriteAllText(Path.Combine(Runs, "bin", "COMMIT"), a + "\n");

        Assert.Contains("later commit", Build().Out, StringComparison.Ordinal);
        Put(DSchemaCommands.GoldenPaths[0], "changed\n");
        Git("commit", "-qam", "B changes Golden.cs");
        var (code, output) = Build();
        Assert.Equal(1, code);
        Assert.Contains($"{DSchemaCommands.GoldenPaths[0]} differs between build A and build B", output, StringComparison.Ordinal);

        Put(DSchemaCommands.GoldenPaths[0], "same\n");
        Put("README", "B\n");
        Git("add", "-A");
        Git("commit", "-qm", "B");
        string b = Git("rev-parse", "HEAD");
        (code, output) = Build();
        Assert.True(code == 0, output);
        string blob = Git("rev-parse", $"{a}:doryn/{DSchemaCommands.GoldenPaths[1]}");
        var golden = File.ReadAllLines(Path.Combine(Runs, "bin-dschema", DSchemaCommands.GoldenFile));
        Assert.Equal($"A {a} B {b}", golden[0]);
        Assert.Equal($"{DSchemaCommands.GoldenPaths[1]} {blob} {blob}", golden[2]);
        Assert.Equal(b, File.ReadAllText(Path.Combine(Runs, "bin-dschema", "COMMIT")).Trim());
        Assert.Equal(1, Build().Code);
    }

    [Fact]
    public void TheRegisterFormB0RetrievesOnRequestViewOne()
    {
        // The same fixed sample of Pass 2's validation in both views: B0 copies literals it retrieved, so it fails P
        // where the literals differ; the register-form B0 copies registers by number (PATHWAY §12, 2026-12-14).
        string data = Path.Combine(ScaffoldTests.DorynRoot(), "data");
        JsonNode Report(int view, string? rule = null)
        {
            var o = new StringWriter();
            var e = new StringWriter();
            int code = CliApp.Run(["baseline", "--pass", "2", "--split", "validation", "--request-view", $"{view}", "--limit", "40",
                                   .. rule is null ? Array.Empty<string>() : ["--reply-rule", rule], "--dir", data], o, e);
            Assert.True(code == 0, e.ToString());
            return JsonNode.Parse(o.ToString())!;
        }
        int PCorrect(JsonNode r) => r["metrics"]!["by_category"]!["P"]!["schema_valid_plan_accuracy"]!["count"]!.GetValue<int>();
        var raw = Report(0);
        var registers = Report(1);
        Assert.Equal("B0", raw["arm"]!.GetValue<string>());
        Assert.Equal("B0-registers", registers["arm"]!.GetValue<string>());
        Assert.Equal(1, registers["request_view"]!.GetValue<int>());
        Assert.Equal(40, registers["examples"]!.GetValue<int>());
        Assert.Equal(raw["metrics"]!["by_category"]!["P"]!["schema_valid_plan_accuracy"]!["n"]!.GetValue<int>(),
                     registers["metrics"]!["by_category"]!["P"]!["schema_valid_plan_accuracy"]!["n"]!.GetValue<int>());
        Assert.True(PCorrect(registers) > PCorrect(raw), $"P correct: registers {PCorrect(registers)}, raw {PCorrect(raw)}");

        var err = new StringWriter();
        Assert.Equal(2, CliApp.Run(["baseline", "--pass", "2", "--split", "validation", "--request-view", "2", "--dir", data], new StringWriter(), err));

        // B0 scored under each reply rule (Tier 1): Pass 2's unless told otherwise; the report names its rule and gives both.
        Assert.Equal("pass2", registers["metrics"]!["reply_rule"]!.GetValue<string>());
        var exact = Report(1, "exact");
        Assert.Equal("exact", exact["metrics"]!["reply_rule"]!.GetValue<string>());
        int Count(JsonNode r, string key) => r["metrics"]![key]!["count"]!.GetValue<int>();
        Assert.Equal(Count(registers, "accuracy_exact_rule"), Count(exact, "schema_valid_plan_accuracy"));
        Assert.Equal(Count(exact, "accuracy_pass2_rule"), Count(registers, "schema_valid_plan_accuracy"));
        var bad = new StringWriter();
        Assert.Equal(2, CliApp.Run(["baseline", "--pass", "2", "--split", "validation", "--reply-rule", "loose", "--dir", data], new StringWriter(), bad));
        Assert.Contains("--reply-rule takes pass2 or exact, not 'loose'", bad.ToString());
    }
}
