using System.Text.Json.Nodes;
using Doryn.Automation;
using Doryn.Automation.Json;
using Doryn.Weights;

namespace Doryn.Cli;

/// <summary>The command table. Exit codes: 0 success, 1 the operation failed, 2 a usage mistake.</summary>
public static class Cli
{
    public const string Usage = """
        doryn: offline CPU latent-reasoning engine and declarative automation (SPEC.md)

        model
          init-weights --out F.dwt [--preset tiny|small] [--seed N] [--dtype q8_0|f32]   synthetic, UNTRAINED weights
          info F.dwt                     header, shapes, footprint
          verify F.dwt                   every checksum and layout rule
          think --weights F.dwt --prompt TEXT [--max-thought N] [--min-thought N] [--max-new N] [--plan]
                [--trace-latent] [--temperature T] [--top-k K] [--seed S] [--json] [--schema-mask]
          selfcheck                      kernel determinism probe against the pinned hash

        automation (shared options: --store DIR, --sandbox DIR, --allow-network, --weights F.dwt, --no-crystallize)
          route TEXT                     which Tier 1 rule applies (nothing runs)
          run TEXT                       Tier 1 → 2 → 3
          workflow list
          workflow validate FILE.json    all four checks, nothing moves
          workflow verify ID             draft/ → verified/
          workflow activate ID [--approve NAME]   verified/ → active/
          workflow run ID [--inputs JSON]
          registry [--json | --markdown | --check SPEC.md]   the registered actions; --check compares SPEC.md's table

        training (PATHWAY.md)
          data write|check [--dir data] [--pass 1|2]   regenerate the splits and data_manifest.json, or check the manifest;
                                         --pass 2: Pass 2's (data/pass2/, data/generated/pass2/), on top of T2b's
          baseline [--split validation|train] [--dir data] [--pass 1|2] [--out FILE] [--reply-rule pass2|exact]
                                         B0, template retrieval, scored by PATHWAY section 8
          train --arm A0|A1|A2|A2-O|A2-1 --steps N --out DIR [--seed 2026] [--exports 10] [--save-every 10] [--eval-every K]
                [--eval-sample 256] [--minutes M] [--for K] [--threads T] [--config small|tiny] [--dir data]
                [--relative-convergence TAU] [--request-view 0|1|2] [--pass 1|2] [--schedule fractional|horizon]
                                         one arm and seed; resumes from DIR's checkpoint; exports raw and averaged .dwt every N/10 steps;
                                         --relative-convergence: format 1.1's τ_r in place of τ_δ, the stop and the head's target;
                                         --request-view 1: format 1.1's argument registers, trained in register form;
                                         --request-view 2: view 1 with lists, arithmetic runs and separator names (PATHWAY 12, 2026-12-21);
                                         --schedule horizon: Tier 4's 3,900 steps, exports every 260, states kept at 1,820, 2,600, 3,120
          eval --weights F.dwt --arm A0|A1|A2|A2-O|A2-1 [--stage k] [--split validation|train] [--decode both|masked] [--halting on|off]
                [--limit n] [--threads T] [--out FILE] [--plans FILE] [--mask json|schema] [--prefill batched|stepped] [--pass 1|2]
                [--reply-rule pass2|exact] [--retry on|off] [--guards on|off]
                                         decode through the generator, scored by PATHWAY section 8, with the thought report;
                                         --mask schema is B-16's opt-in mask, with forced runs batched or one byte at a time;
                                         --reply-rule: the rule plain U and O accuracy follows (pass2 by default; both reported);
                                         --retry on: D-retry's readout; --guards on: Tier 3's route (retry, then ask) as a readout
          score --run DIR [--threads T] [--limit n] [--reply-rule pass2|exact]
                                         every export of a run on validation, at its stage (A2's last stage also with the head off)
          select --runs DIR [--matrix t2b|pass2] [--threads T] [--limit n]
                                         section 7: one checkpoint per arm and seed of the matrix on validation; seals selection.json
          dschema list|decide --runs DIR [--build-a DIR] [--build-b DIR]
                                         Pass 2's D-schema on build B: list the chosen models; decide the exam's mask once
          exam --runs DIR [--threads T]  the test split, read once: the selection's chosen models and B0, sections 8 and 9;
                                         exports the winner, or the best arm that may ship (never A2-1)
          probe-a2 --runs DIR [--threads T] [--limit n] [--out DIR]   after the exam: A2's thought on validation (section 12, report only)
                [--horizon RUN]          with Pass 2's examined runs: Tier 4's horizon A2-O run, its step-3,900 export at stage 3
          horizon-check --run DIR --pass2 DIR
                                         Tier 4: a horizon run's exports up to step 1,820 against Pass 2's run; exits 1 if any differs

        daemon and benchmarks
          serve [--port 8765] [--no-schedules] + shared options    loopback HTTP: /v1/health /v1/route /v1/handle /v1/think /v1/reload
          bench [--preset tiny|small | --weights F.dwt] [--steps 1,4,8,16,24] [--tokens 32] [--repeats 5] [--out FILE] [--store DIR]
        """;

    public static readonly string[] Commands =
        ["init-weights", "info", "verify", "think", "selfcheck", "route", "run", "workflow", "serve", "bench", "registry", "data", "baseline", "train", "eval", "score", "select", "dschema", "exam", "probe-a2", "horizon-check", "help"];

    public static int Run(IReadOnlyList<string> argv, TextWriter stdout, TextWriter stderr)
    {
        try
        {
            if (argv.Count == 0 || argv[0] is "help" or "--help" or "-h")
            {
                stdout.WriteLine(Usage);
                return argv.Count == 0 ? 2 : 0;
            }
            var args = Args.Parse(argv.Skip(1).ToList());
            return argv[0] switch
            {
                "init-weights" => ModelCommands.InitWeights(args, stdout),
                "info" => ModelCommands.Info(args, stdout),
                "verify" => ModelCommands.Verify(args, stdout),
                "think" => ModelCommands.Think(args, stdout),
                "selfcheck" => ModelCommands.SelfCheck(args, stdout),
                "route" => AutomationCommands.Route(args, stdout),
                "run" => AutomationCommands.RunRequest(args, stdout),
                "workflow" => AutomationCommands.Workflow(args, stdout),
                "serve" => Daemon.Serve(args, stdout),
                "bench" => BenchCommand.Run(args, stdout),
                "registry" => AutomationCommands.Registry(args, stdout),
                "data" => TrainingCommands.Data(args, stdout),
                "baseline" => TrainingCommands.Baseline(args, stdout),
                "train" => RunCommands.Train(args, stdout),
                "eval" => RunCommands.Eval(args, stdout),
                "score" => MatrixCommands.Score(args, stdout),
                "select" => MatrixCommands.Select(args, stdout),
                "dschema" => DSchemaCommands.Run(args, stdout),
                "exam" => MatrixCommands.Exam(args, stdout),
                "probe-a2" => ProbeCommands.ProbeA2(args, stdout),
                "horizon-check" => HorizonCommands.Check(args, stdout),
                _ => throw new UsageException($"unknown command '{argv[0]}'" + Suggest.DidYouMean(argv[0], Commands)),
            };
        }
        catch (UsageException e)
        {
            stderr.WriteLine($"doryn: {e.Message}");
            stderr.WriteLine("run 'doryn help' for usage");
            return 2;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or WeightFileException or ArgumentException
                                   or Training.DataException)
        {
            stderr.WriteLine($"doryn: {e.Message}");
            return 1;
        }
    }

    public static void WriteJson(TextWriter w, JsonNode? node) => w.WriteLine(JsonValues.ToIndented(node));
}
