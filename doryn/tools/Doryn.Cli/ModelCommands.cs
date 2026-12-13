using System.Globalization;
using System.Runtime.Intrinsics;
using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Bench;
using Doryn.Model;
using Doryn.Tensors;
using Doryn.Weights;

namespace Doryn.Cli;

/// <summary>Weights and the latent model: init-weights, info, verify, think, selfcheck.</summary>
public static class ModelCommands
{
    public static int InitWeights(Args args, TextWriter o)
    {
        args.Expect(0, 0, "out", "preset", "seed", "dtype");
        string path = args.Option("out") ?? throw new UsageException("init-weights needs --out FILE.dwt");
        var dtype = args.Option("dtype", "q8_0") switch
        {
            "q8_0" => WeightDType.Q8_0,
            "f32" => WeightDType.F32,
            var d => throw new UsageException($"--dtype must be q8_0 or f32, not '{d}'"),
        };
        var config = Preset(args.Option("preset", "small")) with { WeightType = dtype };
        var weights = ModelWeights.Synthetic(config, args.ULong("seed", 1));
        WeightFileWriter.Write(weights, path);
        Cli.WriteJson(o, new JsonObject
        {
            ["path"] = path, ["bytes"] = new FileInfo(path).Length, ["parameters"] = ModelWeights.ParameterCount(config),
            ["dtype"] = dtype.ToString(), ["trained"] = false, ["provenance"] = weights.Provenance,
        });
        return 0;
    }

    public static int Info(Args args, TextWriter o)
    {
        args.Expect(1, 1);
        using var file = WeightFile.OpenMapped(args.Positional[0]);
        var w = file.Weights;
        var c = w.Config;
        var fp = Footprint.Of(w, c.MaxSeqLen);
        Cli.WriteJson(o, new JsonObject
        {
            ["path"] = args.Positional[0], ["bytes"] = file.FileSize, ["format"] = $"{WeightFileFormat.Major}.{file.FormatMinor}",
            ["trained"] = w.Trained, ["provenance"] = w.Provenance, ["tensors"] = file.Entries.Count,
            ["parameters"] = ModelWeights.ParameterCount(c),
            ["config"] = new JsonObject
            {
                ["dtype"] = c.WeightType.ToString(), ["vocab"] = c.VocabSize, ["d_model"] = c.DModel, ["heads"] = c.Heads,
                ["kv_heads"] = c.KvHeads, ["head_dim"] = c.HeadDim, ["ffn"] = c.FfnDim, ["prelude"] = c.PreludeLayers,
                ["core"] = c.CoreLayers, ["coda"] = c.CodaLayers, ["max_seq_len"] = c.MaxSeqLen, ["max_thought_steps"] = c.MaxThoughtSteps,
                ["min_thought_steps"] = c.MinThoughtSteps, ["token_steps"] = c.TokenSteps, ["halt_threshold"] = c.HaltThreshold,
                ["convergence_epsilon"] = c.ConvergenceEpsilon, ["relative_convergence"] = c.RelativeConvergence,
                ["request_view"] = c.RequestView, ["rms_eps"] = c.RmsEps, ["rope_theta"] = c.RopeTheta,
            },
            ["footprint"] = new JsonObject
            {
                ["per_latent_step_bytes"] = fp.PerLatentStepBytes, ["per_position_bytes"] = fp.PerPositionBytes,
                ["kv_bytes_per_position"] = fp.KvBytesPerPosition, ["arena_bytes_at_max_seq_len"] = fp.ArenaBytes,
            },
        });
        return 0;
    }

    public static int Verify(Args args, TextWriter o)
    {
        args.Expect(1, 1);
        try
        {
            using var file = WeightFile.OpenMapped(args.Positional[0]);
            Cli.WriteJson(o, new JsonObject
            {
                ["ok"] = true, ["path"] = args.Positional[0], ["tensors"] = file.Entries.Count, ["trained"] = file.Weights.Trained,
            });
            return 0;
        }
        catch (WeightFileException e)
        {
            Cli.WriteJson(o, new JsonObject { ["ok"] = false, ["path"] = args.Positional[0], ["error"] = e.Error.ToString(), ["detail"] = e.Message });
            return 1;
        }
    }

    public static int Think(Args args, TextWriter o)
    {
        args.Expect(0, 0, "weights", "prompt", "max-thought", "min-thought", "max-new", "plan", "trace-latent", "temperature",
                    "top-k", "seed", "json", "schema-mask");
        if (args.Has("schema-mask") && !args.Has("plan")) throw new UsageException("--schema-mask needs --plan");
        using var file = WeightFile.OpenMapped(args.Option("weights") ?? throw new UsageException("think needs --weights FILE.dwt"));
        var c = file.Weights.Config;
        int maxThought = args.Int("max-thought", c.MaxThoughtSteps, 1, 256);
        var request = new GenerationRequest
        {
            Prompt = args.Option("prompt") ?? throw new UsageException("think needs --prompt TEXT"),
            Mode = args.Has("plan") ? GenerationMode.Plan : GenerationMode.Chat,
            MaxNewTokens = args.Int("max-new", 64, 0, 4096),
            MaxThoughtSteps = maxThought,
            MinThoughtSteps = args.Has("min-thought") ? args.Int("min-thought", 1, 1, maxThought) : null,
            Temperature = args.Float("temperature", 0f, 0f, 10f),
            TopK = args.Int("top-k", 0, 0, c.VocabSize),
            Seed = args.ULong("seed", 0),
            TraceLatent = args.Has("trace-latent"),
            Schema = args.Has("schema-mask") ? PlanSchema.AdHoc(ActionRegistry.Default()) : null,       // B-16, opt-in
        };
        var result = new Generator(new RecurrentModel(file.Weights)).Generate(request);
        if (args.Has("json")) Cli.WriteJson(o, ToJson(result, file.Weights));
        else WriteHuman(o, result, file.Weights);
        return 0;
    }

    public static int SelfCheck(Args args, TextWriter o)
    {
        args.Expect(0, 0);
        string hash = KernelProbe.Hash();
        bool match = hash == KernelProbe.Expected;
        Cli.WriteJson(o, new JsonObject
        {
            ["kernel_probe"] = hash, ["expected"] = KernelProbe.Expected, ["match"] = match,
            ["vector256_hardware"] = Vector256.IsHardwareAccelerated, ["arch"] = MachineProbe.Describe().Arch,
        });
        return match ? 0 : 1;
    }

    public static ModelConfig Preset(string name)
    {
        try { return ModelConfig.Preset(name); }
        catch (ArgumentException e) { throw new UsageException(e.Message); }
    }

    private static JsonObject ToJson(GenerationResult r, ModelWeights w) => new()
    {
        ["text"] = r.Text,
        ["stop"] = r.Stop.ToString(),
        ["json"] = r.Json?.DeepClone(),
        ["json_error"] = r.JsonError,
        ["trained"] = w.Trained,
        ["fingerprint"] = r.Fingerprint(),
        ["elapsed_ms"] = Math.Round(r.ElapsedMs, 3),
        ["positions"] = r.Positions,
        ["arena_bytes"] = 4L * r.ArenaFloats,
        ["thoughts"] = new JsonArray(r.Thoughts.Select(t => (JsonNode?)new JsonObject
        {
            ["position"] = t.Position, ["steps"] = t.Steps, ["reason"] = t.Reason.ToString(), ["p_halt"] = t.PHalt, ["delta"] = t.Delta,
        }).ToArray()),
        ["trace"] = r.Trace is null ? null : new JsonArray(r.Trace.Select(s => (JsonNode?)new JsonObject
        {
            ["position"] = s.Position, ["step"] = s.Step, ["p_halt"] = s.PHalt, ["delta"] = s.Delta,
            ["lens"] = new JsonArray(s.Top.Select(t => (JsonNode?)new JsonObject
            {
                ["token"] = ByteTokenizer.Display(t.Token), ["p"] = t.Probability,
            }).ToArray()),
        }).ToArray()),
    };

    private static void WriteHuman(TextWriter o, GenerationResult r, ModelWeights w)
    {
        if (!w.Trained) o.WriteLine("note: these weights are untrained; the text below is noise, the mechanics are real");
        foreach (var t in r.Thoughts)
            o.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"thought @{t.Position}: {t.Steps} steps, stopped by {t.Reason}, p_halt {t.PHalt:0.0000}, delta {t.Delta:0.000000}"));
        if (r.Trace is not null)
            foreach (var s in r.Trace)
                o.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"  [latent] pos {s.Position} step {s.Step,3}  p_halt {s.PHalt:0.0000}  delta {s.Delta:0.000000}  lens: {string.Join(", ", s.Top)}"));
        o.WriteLine($"text: {r.Text}");
        o.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"stop: {r.Stop}, {r.OutputTokens.Count} tokens, {r.ElapsedMs:0.0} ms, fingerprint {r.Fingerprint()}"));
    }
}
