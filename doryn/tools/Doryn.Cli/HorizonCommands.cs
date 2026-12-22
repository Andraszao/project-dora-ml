using System.Text.Json.Nodes;
using Doryn.Training;

namespace Doryn.Cli;

/// <summary>Tier 4's horizon probe (PATHWAY §12, 2026-12-21): the fork check between a horizon run and Pass 2's run.</summary>
public static class HorizonCommands
{
    /// <summary>
    /// <c>horizon-check --run DIR --pass2 DIR</c>: compares a horizon run's exports with Pass 2's run of the same arm and
    /// seed at every export both take up to step 1,820 (<see cref="HorizonFork"/>), raw and averaged. Pass 2's run must
    /// be finished, fractional and of N = 2,600; the horizon run must have reached step 1,820. Each file's provenance must
    /// be its own run's, from Pass 2's summary (arm, seed, manifest). Prints the comparison; exits 1 when any export
    /// differs, so the pilot stops until the cause is found.
    /// </summary>
    public static int Check(Args args, TextWriter o)
    {
        args.Expect(0, 0, "run", "pass2");
        string run = args.Option("run") ?? throw new UsageException("horizon-check needs --run DIR (the horizon run)");
        string pass2 = args.Option("pass2") ?? throw new UsageException("horizon-check needs --pass2 DIR (Pass 2's run of the same arm and seed)");
        var (arm, seed, steps, finished) = MatrixCommands.RunInfo(pass2);
        if (!finished || steps != Horizon.Pass2Steps)
            throw new DataException($"{pass2}: needs a finished run of Pass 2's {Horizon.Pass2Steps} steps; it is {steps}, {(finished ? "finished" : "not finished")}");
        string manifest = MatrixCommands.ReadJson(Path.Combine(pass2, Training.TrainingRun.SummaryFile))["data_manifest"]!.GetValue<string>();
        var pass2Run = new TrainerOptions { Arm = arm, Seed = seed, Steps = Horizon.Pass2Steps, Manifest = manifest };
        var horizonRun = pass2Run with { Steps = Horizon.Steps, Schedule = TrainingSchedule.Horizon };

        var compared = new JsonArray();
        bool equal = true;
        foreach (long step in HorizonFork.Steps)
            foreach (bool averaged in new[] { false, true })
            {
                string name = CheckpointSchedule.Name(step, averaged) + ".dwt";
                string mine = Path.Combine(run, name), theirs = Path.Combine(pass2, name);
                if (!File.Exists(mine)) throw new DataException($"{mine}: missing; the horizon run must reach step {Horizon.ForkStep} first");
                if (!File.Exists(theirs)) throw new DataException($"{theirs}: missing");
                var c = HorizonFork.Compare(File.ReadAllBytes(mine), File.ReadAllBytes(theirs), horizonRun, pass2Run, step, averaged);
                equal &= c.Equal;
                compared.Add(new JsonObject
                {
                    ["step"] = step, ["weights"] = averaged ? "avg" : "raw", ["equal"] = c.Equal, ["first_difference"] = c.FirstDifference,
                });
            }
        Cli.WriteJson(o, new JsonObject
        {
            ["arm"] = TrainingPlan.Name(arm),
            ["seed"] = seed,
            ["fork_step"] = Horizon.ForkStep,
            ["data_manifest"] = manifest,
            ["compared"] = compared,
            ["equal"] = equal,
        });
        return equal ? 0 : 1;
    }
}
