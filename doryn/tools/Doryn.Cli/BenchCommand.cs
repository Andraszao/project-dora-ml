using Doryn.Automation.Actions;
using Doryn.Automation.Routing;
using Doryn.Automation.Workflows;
using Doryn.Bench;
using Doryn.Model;
using Doryn.Weights;

namespace Doryn.Cli;

/// <summary><c>doryn bench</c>: the brick 5 scaling report as JSON.</summary>
public static class BenchCommand
{
    public static int Run(Args args, TextWriter o)
    {
        args.Expect(0, 0, "preset", "weights", "seed", "steps", "tokens", "repeats", "out", "store");
        if (args.Has("preset") && args.Has("weights")) throw new UsageException("give --preset or --weights, not both");
        var options = new BenchOptions
        {
            Steps = args.IntList("steps", [1, 4, 8, 16, 24], 1, 256),
            Tokens = args.Int("tokens", 32, 1, 1024),
            Repeats = args.Int("repeats", 5, 1, 100),
        };
        WeightFile? file = null;
        try
        {
            ModelWeights weights;
            string source;
            if (args.Option("weights") is { } path)
            {
                file = WeightFile.OpenMapped(path);
                weights = file.Weights;
                source = $"{path} (memory-mapped): {weights.Provenance}";
            }
            else
            {
                string preset = args.Option("preset", "small");
                weights = ModelWeights.Synthetic(ModelCommands.Preset(preset), args.ULong("seed", 1));
                source = $"preset {preset}, {weights.Provenance}";
            }
            var registry = ActionRegistry.Default();
            var validator = new WorkflowValidator(registry);
            var store = new WorkflowStore(args.Option("store", "workflows"));
            var gate = new PromotionGate(validator, new DryRunner(new WorkflowExecutor(registry)), store, new SystemClock());
            var active = gate.LoadActive().Loaded;
            var report = BenchmarkRunner.Report(weights, source, options, new DeterministicRouter(registry, active), active.Count);
            if (args.Option("out") is { } outPath) IO.AtomicFile.WriteText(outPath, Automation.Json.JsonValues.ToIndented(report) + "\n");
            Cli.WriteJson(o, report);
            return 0;
        }
        finally
        {
            file?.Dispose();
        }
    }
}
