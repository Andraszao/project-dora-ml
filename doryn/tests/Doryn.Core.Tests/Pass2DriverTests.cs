using System.Diagnostics;
using System.Text.Json.Nodes;
using Doryn.Cli;
using Doryn.Training;
using Xunit;
using CliApp = Doryn.Cli.Cli;

namespace Doryn.Tests;

/// <summary>
/// <c>tools/pass2.sh</c>, Pass 2's driver (PATHWAY §12, 2026-12-12 to 2026-12-14): its plan, that every command in it
/// parses, its guards (D-schema before the exam, the exam's report before probe-a2) and its resumes, run against a
/// stub in place of doryn, so nothing trains. And <c>baseline --request-view 1</c>, the register-form B0 that the
/// driver scores on validation beside B0.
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
    /// Every line the plan prints, in order. PATHWAY §12, 2026-12-12: N = 2,600 steps at batch 32 (fixed by
    /// <see cref="TrainingPlan.BatchSize"/>, so no option), τ_r = 0.02 and argument registers (request view 1) in
    /// every arm; Pass 2's arms and seeds as <c>select --matrix pass2</c> reads them.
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
            $"require {r}/dschema/decision.json",
            $"doryn exam --runs {r}",
            $"require {r}/exam/report.json",
            $"doryn probe-a2 --runs {r}",
        ]);
        return plan;
    }

    /// <summary>The planned doryn calls, as the stub records them (without "doryn ").</summary>
    private List<string> PlannedCalls() => [.. ExpectedPlan().Where(l => l.StartsWith("doryn ", StringComparison.Ordinal)).Select(l => l[6..])];

    /// <summary>Runs bash with both pipes drained, PASS2_RUNS set and PASS2_DORYN set only when given.</summary>
    private (int Code, string Out, string Err) Bash(string? doryn, IReadOnlyDictionary<string, string>? env, params string[] args)
    {
        var start = new ProcessStartInfo("bash") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) start.ArgumentList.Add(a);
        start.Environment.Remove("PASS2_DORYN");
        start.Environment["PASS2_RUNS"] = Runs;
        if (doryn is not null) start.Environment["PASS2_DORYN"] = doryn;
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
    /// A stand-in for doryn that records each call. It exits 1 on a call that starts with STUB_FAIL, and its exam
    /// writes the report only when STUB_EXAM is "report".
    /// </summary>
    private string Stub()
    {
        string path = Path.Combine(_dir, "doryn-stub");
        File.WriteAllText(path, """
            #!/usr/bin/env bash
            echo "$*" >>"$STUB_CALLS"
            if [[ -n "${STUB_FAIL:-}" && "$*" == "$STUB_FAIL"* ]]; then exit 1; fi
            if [[ "$1" == exam && "${STUB_EXAM:-}" == report ]]; then mkdir -p "$PASS2_RUNS/exam"; echo '{}' >"$PASS2_RUNS/exam/report.json"; fi
            exit 0
            """.Replace("\r\n", "\n") + "\n");
        if (!OperatingSystem.IsWindows()) // the driver is bash, run on Linux
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private (int Code, string Out, List<string> Calls) RunStubbed(string? exam = null, string? fail = null)
    {
        var env = new Dictionary<string, string> { ["STUB_CALLS"] = Calls, ["STUB_EXAM"] = exam ?? "", ["STUB_FAIL"] = fail ?? "" };
        var (code, output, err) = Bash(Stub(), env, Script);
        Assert.Equal("", err);
        return (code, output, File.Exists(Calls) ? [.. File.ReadAllLines(Calls)] : []);
    }

    private void Touch(string relative)
    {
        string path = Path.Combine(Runs, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{}\n");
    }

    [Fact]
    public void TheDriverIsValidBash()
    {
        var (code, _, err) = Bash(null, null, "-n", Script);
        Assert.True(code == 0, err);
    }

    [Fact]
    public void ThePlanIsPass2sMatrixInOrderAndRunsNothing()
    {
        var (code, output, err) = Bash(null, null, Script, "--print-plan");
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
        // With a data folder that doesn't exist, a command whose options all parse fails on the data (1), never on
        // usage (2). The batch size has no option: train refuses one. Every call here names the missing folder, so a
        // CLI that stopped refusing unknown options fails fast on the data instead of training 2,600 steps in-process.
        string missing = Path.Combine(_dir, "no-data");
        foreach (string call in PlannedCalls())
        {
            var o = new StringWriter();
            var e = new StringWriter();
            int code = CliApp.Run([.. call.Split(' '), "--dir", missing], o, e);
            Assert.True(code == 1, $"doryn {call}: exit {code}, {e}");
            Assert.DoesNotContain("unknown option", e.ToString(), StringComparison.Ordinal);
        }
        var err = new StringWriter();
        Assert.Equal(2, CliApp.Run([.. PlannedCalls().First(c => c.StartsWith("train ", StringComparison.Ordinal)).Split(' '),
                                    "--batch-size", "32", "--dir", missing], new StringWriter(), err));
        Assert.Contains("unknown option --batch-size", err.ToString(), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Runs));
    }

    [Fact]
    public void WithoutDSchemasDecisionTheDriverStopsAfterTheSelection()
    {
        var (code, output, calls) = RunStubbed(exam: "report");
        Assert.Equal(3, code);
        var planned = PlannedCalls();
        int select = planned.FindIndex(c => c.StartsWith("select ", StringComparison.Ordinal));
        Assert.Equal(planned.Take(select + 1), calls);
        Assert.Contains("D-schema", output, StringComparison.Ordinal);
    }

    [Fact]
    public void TheExamFollowsDSchemaAndProbeA2FollowsTheExamsReport()
    {
        Touch("dschema/decision.json");
        var (code, output, calls) = RunStubbed(exam: "report");
        Assert.True(code == 0, output);
        Assert.Equal(PlannedCalls(), calls);
        Assert.StartsWith("exam ", calls[^2], StringComparison.Ordinal);
        Assert.StartsWith("probe-a2 ", calls[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void ProbeA2NeverRunsWithoutTheExamsReport()
    {
        Touch("dschema/decision.json");
        var (code, output, calls) = RunStubbed(exam: "none");
        Assert.Equal(3, code);
        Assert.StartsWith("exam ", calls[^1], StringComparison.Ordinal);
        Assert.DoesNotContain(calls, c => c.StartsWith("probe-a2", StringComparison.Ordinal));
        Assert.Contains("probe-a2 runs only after the exam has reported", output, StringComparison.Ordinal);
    }

    [Fact]
    public void AResumeSkipsWhatIsDone()
    {
        // B0's reports, the exam's seal and report exist: train and score resume themselves, select and the exam are
        // skipped, and probe-a2 runs. With its report too, nothing after the matrix runs.
        foreach (string f in new[] { "b0/validation.json", "b0/validation-registers.json", "dschema/decision.json", "exam/seal.json", "exam/report.json" })
            Touch(f);
        var matrix = PlannedCalls().Where(c => c.StartsWith("train ", StringComparison.Ordinal) || c.StartsWith("score ", StringComparison.Ordinal)).ToList();
        var (code, output, calls) = RunStubbed();
        Assert.True(code == 0, output);
        List<string> resumed = [PlannedCalls()[0], .. matrix, PlannedCalls()[^1]];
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
        Assert.StartsWith("train --arm A2 --seed 2027 ", calls[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void TheRegisterFormB0RetrievesOnRequestViewOne()
    {
        // The same fixed sample of Pass 2's validation in both views: B0 copies literals it retrieved, so it fails P
        // where the literals differ; the register-form B0 copies registers by number (PATHWAY §12, 2026-12-14).
        string data = Path.Combine(ScaffoldTests.DorynRoot(), "data");
        JsonNode Report(int view)
        {
            var o = new StringWriter();
            var e = new StringWriter();
            int code = CliApp.Run(["baseline", "--pass", "2", "--split", "validation", "--request-view", $"{view}", "--limit", "40",
                                   "--dir", data], o, e);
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
    }
}
