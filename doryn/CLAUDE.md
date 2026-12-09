# doryn/: DORYN (context and rules for AI sessions)

DORYN ("son of DORA") is a **separate project** in this repo: a stateless, offline-first, CPU-only engine in pure C#
(.NET 8) with two halves. Neither the v1 GDScript app at the repo root nor `dora-bio/` is used at runtime.
`doryn/.gdignore` keeps v1's Godot project from importing this folder.

1. **A latent-reasoning language model.** A weight-tied recurrent-depth transformer (Huginn-style prelude → core
   iterated T times → coda) with continuous thought: at `<|bot|>` the core's hidden state is fed back without passing
   through the vocabulary, until a halting head (p_halt = σ(w·h + b)), convergence (‖h_t − h_{t−1}‖₂) or the step cap
   stops it. `--trace-latent` shows the Logit Lens and p_halt per step. **The shipped weights are synthetic and
   untrained** (there is no training brick); the mechanics are real and gated, the text is noise.
2. **Neuro-symbolic automation.** Tier 1: a deterministic router (commands, raw JSON calls, phrase triggers of active
   workflows, exact decimal arithmetic), p99 well under 1 ms. Tier 2: the model in plan mode emits a grammar-masked
   JSON ActionPlan. Tier 3: a successful ad-hoc chain becomes a draft workflow. Workflows are JSON DAGs of 20
   registered primitives (http, file, json, math, text, schedule); **no code is generated or executed at runtime**.
   Promotion draft → verified → active runs schema, graph, scope and dry-run checks, pinned by SHA-256.

`SPEC.md` is the contract: directory tree, architecture, the `.dwt` header (§3), the workflow schema and validation
stages (§4), the router (§4.5a), contracts (§5), gates (§6), CLI/daemon/bench (§7). Where this file and SPEC.md
disagree, SPEC.md wins, and where SPEC.md and the code disagree, the code wins and SPEC.md needs fixing.

## Layout

```
SPEC.md  README.md  bricks.sh  Doryn.sln  Directory.Build.props (net8.0, C# 12, warnings as errors, deterministic)
schemas/                 workflow.schema.json, action-plan.schema.json (embedded into Doryn.Core; the validator uses THESE)
src/Doryn.Core/          all engine code; no NuGet, no native code (gate 0 checks the references)
  Tensors/   Brick 1: ScratchArena, TensorSpan, Lanes (fixed 8-lane SIMD), DetMath, Q8_0, Kernels.*, Reference, KernelProbe
  Model/     Brick 2: ModelConfig, ModelWeights, WeightMatrix, TransformerBlock, RecurrentModel (+InferenceSession),
             LatentLoop (HaltingPolicy, traces), ByteTokenizer, JsonGrammar, Sampler, Generator
  Weights/   Brick 3: Crc32C, WeightFileFormat, WeightFileWriter, WeightFileReader (mapped, zero-copy)
  Automation/ Brick 4: Json/ (MiniJsonSchema, JsonValues), Actions/ (context, guards, Cron, 20 primitives),
             Workflows/ (definition, templates, validator, executor + dry runner, promotion, ScheduleBook),
             Routing/ (DeterministicRouter, ExactMath), Planning/ (ActionPlan, LatentPlanner, AdHocChain, Crystallizer),
             Orchestrator.cs
  Bench/     Brick 5: BenchmarkRunner (Footprint), MachineProbe (sysfs caches), MemoryProbe
tools/Doryn.Cli/         Brick 5: `doryn` (Args, Runtime, ModelCommands, AutomationCommands, BenchCommand, Daemon)
tests/Doryn.Core.Tests/  xunit; every test class has exactly ONE Brick trait (gate 0 enforces it)
workflows/draft/         six example workflows (the tests load them; keep their dry runs green)
```

## Rules

- **Brick discipline.** `./bricks.sh` runs gates 0–5 in order and stops at the first red; `./bricks.sh --self-test [N]`
  plants each bug in `MUTATIONS` in a scratch copy and requires that exactly its gate turns red (after an unmutated
  control copy passes). Commit only on green. A new behaviour gets a test in the brick that owns it, and a gate that
  can't fail gets a planted bug. Mutation entries are `gate|file|old|new`: exactly 3 pipes, no `|` or backslash inside
  the texts, `old` found exactly once, and the mutant must **compile** (a build error would be "caught" for the wrong
  reason; gate 0 is the only gate where that is the point).
- **Determinism is a contract, not a hope.** Kernels reduce over a fixed 8-lane width in a fixed order, multiply and
  add unfused, and use `DetMath` (never `MathF.Exp/Sin/Cos`). Don't add `System.Numerics.Tensors`, `Parallel.For` over
  a reduction, FMA, or a libm call to a kernel. Golden hashes live in `tests/Doryn.Core.Tests/Golden.cs`; change one
  only with a deliberate, explained change to the arithmetic (and `KernelProbe.Expected` with it).
- **Stateless requests.** All per-request memory lives in one `ScratchArena`, zeroed on exit. Nothing a request
  computes may reach the next one: no static caches of activations, no mutable fields on `RecurrentModel`.
- **CQS.** Validators, the router, `PromotionGate.Check`, `ScheduleBook.Due`, `Crystallizer.Draft` are queries;
  `Verify`/`Activate`/`Write`/executors are commands. Keep it that way.
- **Automation safety.** Only registered `IAtomicAction`s run. Every file and HTTP call goes through
  `ActionContext`'s guards (scope, path under `file_roots` with no `.`/`..`, no links, host allowlist), whatever the
  static checks said. Ad-hoc chains (Tier 1 action calls, Tier 2 `actions` plans) are scope-free only. Phrase
  triggers use the non-backtracking regex engine and match the whole request. Live runs are offline unless
  `--allow-network`. Don't add an action that runs a process, evaluates code or reads outside the sandbox.
- **Honesty about the model.** Weights are untrained, so never report an accuracy, quality or "it understands"
  claim; the bench reports accuracy as `null` with its reason. If a training brick is ever added, it needs a held-out
  evaluation set before any number is published.

## Running

```
cd doryn
./bricks.sh                 # gates 0-5 (about 2 minutes)
./bricks.sh --self-test     # gate 6: every planted bug (about 10 minutes)
dotnet build Doryn.sln -c Release
dotnet tools/Doryn.Cli/bin/Release/net8.0/doryn.dll help
```

The .NET 8 SDK comes from `apt install dotnet-sdk-8.0` in the cloud container. CI (`.github/workflows/doryn.yml`)
runs gates 0–5 on x64 and arm64 and the self-test, on PRs into main, pushes to main and manual runs.

## Gotchas

- Inside `namespace Doryn.Tests`, `Cli` names the namespace `Doryn.Cli`; tests alias the class (`CliApp`).
- `RegexOptions.NonBacktracking` refuses lookarounds/backreferences and large counted repeats (`.{1,200}` exceeds its
  automaton limit): write `.+` and rely on the router's 4096-character request cap.
- Cron follows Vixie: a day field that starts with `*` (even `*/2`) counts as unrestricted, so the day fields AND.
- `JsonValues.ToCompact` uses relaxed escaping (quotes as `\"`, non-ASCII as itself); SHA-256 records hash the exact
  file bytes, so re-serialising a workflow changes its hash.
- The CLI disables tiered JIT (`TieredCompilation=false`) so benchmark numbers don't depend on tier-up timing.
