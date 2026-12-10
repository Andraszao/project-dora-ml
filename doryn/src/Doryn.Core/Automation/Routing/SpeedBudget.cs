using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Doryn.Automation.Json;

namespace Doryn.Automation.Routing;

/// <summary>
/// B-7: speed gates relative to the machine. The contract stays absolute (Tier 1 routes at p99 under
/// <see cref="ContractMs"/>, and <c>bench</c> reports <c>p99_under_1ms</c> as measured), but a gate compares p99 with
/// a budget scaled by the machine's pace: an in-run reference workload timed against what it took where the contract
/// was set, times an optional <c>DORYN_SLOW_MACHINE</c> factor. A fast machine is held to the contract itself; a slow
/// CI container gets proportionally more, so it doesn't fail for being slow, while a real regression still does.
/// </summary>
public static partial class SpeedBudget
{
    public const double ContractMs = 1.0;

    /// <summary>
    /// The reference's median where the 1 ms contract was set: a 4-core 2.1 GHz Xeon cloud container, 2026-12-09, where it
    /// read 0.6–3.5 ms across runs (the router's p99 there: 0.03–0.09 ms). Noise only moves the budget up from the contract.
    /// </summary>
    public const double ReferenceNominalMs = 2.0;

    /// <summary>A pace beyond this means the reference itself was disturbed; the gate refuses to stretch further.</summary>
    public const double MaxPace = 20;

    public const string SlowMachineVariable = "DORYN_SLOW_MACHINE";

    /// <summary>A fixed request-shaped job using only the runtime (JSON parse and print, a regex scan), never DORYN code:
    /// a regression in DORYN can't slow the reference down with it.</summary>
    private const string ReferenceDocument = """
        {"workflow":"daily-digest","inputs":{"path":"notes/2026-12-09.txt","max":12,"tags":["a","bb","ccc"],
         "nested":{"x":[1,2,3,4,5,6,7,8],"y":{"z":"some text with words in it, and more words after"}}}}
        """;

    [GeneratedRegex(@"\b[a-z]{3,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    /// <summary>Median milliseconds of <paramref name="rounds"/> timings of 200 reference jobs, after a warm-up.</summary>
    public static double ReferenceMs(int rounds = 21)
    {
        static int Job()
        {
            var node = JsonValues.Parse(ReferenceDocument)!;
            string text = node.ToJsonString();
            return text.Length + Words().Count(text);
        }
        int sink = 0;
        for (int i = 0; i < 400; i++) sink += Job();
        var ms = new double[rounds];
        for (int r = 0; r < rounds; r++)
        {
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < 200; i++) sink += Job();
            ms[r] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        GC.KeepAlive(sink);
        Array.Sort(ms);
        return ms[rounds / 2];
    }

    /// <summary>How much slower this machine is than the nominal one: at least 1, at most <see cref="MaxPace"/>.</summary>
    public static double Pace(double referenceMs) => Math.Clamp(referenceMs / ReferenceNominalMs, 1, MaxPace);

    /// <summary>The <c>DORYN_SLOW_MACHINE</c> factor: unset means 1; anything but a number from 1 to 100 is refused.</summary>
    public static double SlowFactor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 1;
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double f) && f >= 1 && f <= 100) return f;
        throw new ArgumentException($"{SlowMachineVariable} must be a number from 1 to 100, not '{value}'");
    }

    public static double BudgetMs(double pace, double slowFactor) => ContractMs * pace * slowFactor;

    /// <summary>The budget for this process: measures the reference now and reads the environment.</summary>
    public static (double ReferenceMs, double Pace, double SlowFactor, double BudgetMs) Measure()
    {
        double reference = ReferenceMs();
        double pace = Pace(reference), slow = SlowFactor(Environment.GetEnvironmentVariable(SlowMachineVariable));
        return (reference, pace, slow, BudgetMs(pace, slow));
    }
}
