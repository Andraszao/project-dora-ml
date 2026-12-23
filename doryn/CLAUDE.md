# doryn/: DORYN (context and rules for AI sessions)

DORYN ("son of DORA") is a **separate project** in this repo: a stateless, offline-first, CPU-only engine in pure C#
(.NET 8) with two halves. Neither the v1 GDScript app at the repo root nor `dora-bio/` is used at runtime.
`doryn/.gdignore` keeps v1's Godot project from importing this folder.

1. **A latent-reasoning language model.** A weight-tied recurrent-depth transformer (Huginn-style prelude → core
   iterated T times → coda) with continuous thought: at `<|bot|>` the core's hidden state is fed back without passing
   through the vocabulary, until a halting head (p_halt = σ(w·h + b)), convergence (‖h_t − h_{t−1}‖₂, or since format
   1.1 the relative r_t = ‖h_t − h_{t−1}‖₂ / ‖h_t‖₂ ≤ τ_r, SPEC §2) or the step cap stops it. `--trace-latent` shows the
   Logit Lens and p_halt per step. **The shipped weights are synthetic and untrained**: B-11 (training) is
   pre-registered in `PATHWAY.md`; steps T1, T2a's data and baseline, T3's gradients, T4's trainer and T2b's matrix
   tooling exist. T2b's first pass was examined on 2026-12-12 and Pass 2 on 2026-12-20; in neither did an arm meet §9's
   bars (`RESULTS.md`), so nothing ships. The mechanics are real and gated; the text is noise.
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
SPEC.md  README.md  DORYN_MINING_REPORT.md (12-repo audit, backlog B-1..B-19)  PATHWAY.md (B-11)  bricks.sh  Doryn.sln
RESULTS.md               B-11's measured results (Pass 2, 2026-12-20; T2b, 2026-12-12); results/pass2/ and
                         results/t2b/ hold the JSON reports behind them
PATHWAY_NEXT.md          B-18: the next pass's draft; its locked defaults are PATHWAY §12's entries of 2026-12-12,
                         2026-12-13 (A2-1, the post-selection thought readout, and its direction statistics,
                         one-iteration disagreement and false asks) and 2026-12-14 (Pass 2's data, as built)
Directory.Build.props    net8.0, C# 12, warnings as errors, deterministic
schemas/                 workflow.schema.json, action-plan.schema.json (embedded into Doryn.Core; the validator uses THESE)
src/Doryn.Core/          all engine code; no NuGet, no native code (gate 0 checks the references)
  Tensors/   Brick 1: ScratchArena, TensorSpan, Lanes (fixed 8-lane SIMD), DetMath, Q8_0, Kernels.*, Reference, KernelProbe
  Model/     Brick 2: ModelConfig, ModelWeights, WeightMatrix, TransformerBlock, RecurrentModel (+InferenceSession),
             LatentLoop (HaltingPolicy, Convergence: τ_r's r_t, traces), LatentProbe (B-14's seam: ILatentProbe,
             LatentStateRecorder), ByteTokenizer, JsonGrammar, PlanGrammar (B-16: PlanSchema, the opt-in schema mask),
             Sampler, Generator
  Weights/   Brick 3: Crc32C, WeightFileFormat, WeightFileWriter, WeightFileReader (mapped, zero-copy)
  IO/        Brick 3: AtomicFile, the only code that writes files (temp, flush to disk, rename; gate 0 enforces it)
  Automation/ Brick 4: Json/ (MiniJsonSchema, JsonValues), Actions/ (context, guards, Cron, 20 primitives, registry
             keyed by name@version, RegistryDocs), Workflows/ (definition, templates, Repeat unrolling, validator with
             dead outputs, executor + dry runner, promotion, TriggerOverlap, ScheduleBook), Routing/ (DeterministicRouter,
             ExactMath, SpeedBudget), Planning/ (ActionPlan, LatentPlanner, AdHocChain, Crystallizer,
             Registers and ViewTwoExtractor: request views 1 and 2), Suggest.cs, Orchestrator.cs
  Bench/     Brick 5: BenchmarkRunner (Footprint), MachineProbe (sysfs caches), MemoryProbe
  Training/  Brick 6 (B-11): OverlapAudit (exact n-gram leakage audit), AdamOptimizer (ported from dora-bio, MIT) (T1);
             DataSources, DataGenerator (SplitMix64, symbolic teacher), DataManifest, TemplateRetrieval (B0),
             PlanScorer (PATHWAY §8) (T2a); ParameterLayout, TrainingSequence, Backward, ModelGradient, GradientBatch
             (T3: reverse mode, per-sample buffers summed in sample order); TrainingPlan (+BatchSampler), Trainer,
             WeightAverage (ported from dora-bio, MIT), TrainingCheckpoint, PlanEvaluation (T4); TrainingRun (a run
             directory that resumes), Matrix (export schedule, HaltingGuard, Selection, MatrixPlan: T2b's and Pass 2's
             arms and comparisons, Adoption, ThoughtStats) (T2b);
             ThoughtProbe (B-14: PATHWAY §12's analyses of A2's thought, their readings and the states export;
             ProbeModel and ThoughtDirection: Q-I's readout of a chosen A2 or A2-O checkpoint at its stage);
             RetryHint (D-retry's hint, Q-E; PlanEvaluation.Retry and RetryReport decode and report the retry);
             Pass2Data (PATHWAY §12, 2026-12-14: Pass 2's splits on top of T2b's, and Pass2Manifest);
             DSchema (PATHWAY §12, 2026-12-15: D-schema's bars, decision and paired decode);
             PlanScorer's ReplyRule and ScoreReadouts (Pass 3's Tier 1, PATHWAY §12, 2026-12-21: the exact reply
             rule, extra steps, the worst structural class and the frame bootstrap; SPEC §6.1c);
             PlanGuards (Pass 3's Tier 3: guards G1–G4 that only refuse, reported beside every score; SPEC §6.1d);
             TrainingPlan's TrainingSchedule and Horizon, and HorizonFork (Tier 4's horizon schedule, its kept
             states and the fork check against Pass 2's runs; SPEC §6.1e);
             ViewTwoData (request view 2 on the data: the annotation check and P's gold in view 2; SPEC §6.1a)
data/                    T2's sources and data_manifest.json (committed); generated/ holds the splits (regenerated, ignored)
  pass2/                 Pass 2's four sources (29 new families, `p2.` pools, cue words) and its data_manifest.json;
                         its splits go to generated/pass2/. `doryn data write|check --pass 2`
results/                 T2b's reports (t2b/), the post-T2b measurements (post-t2b/), and Pass 2's reports (pass2/);
                         pass2/registers/ is the unchanged register prototype's run on Pass 2's train and
                         validation, which gate 6 reads
tools/Doryn.Cli/         Brick 5: `doryn` (Args, Runtime, ModelCommands, AutomationCommands incl. `registry`, BenchCommand, Daemon;
                         TrainingCommands, RunCommands and MatrixCommands: data, baseline, train, eval, score, select, exam;
                         ProbeCommands: probe-a2, after the exam; DSchemaCommands: dschema list|decide, Pass 2's
                         exam's check of the decision and the go-ahead; HorizonCommands: horizon-check, Tier 4's fork)
tools/t2b.sh             T2b's driver (PATHWAY §12): train and score 3 arms × 3 seeds in runs/t2b/, select, the one exam
tools/pass2.sh           Pass 2's driver: B0 in both views, train and score 4 arms × 3 seeds in runs/pass2/, select
                         (build A, `build`); D-schema on build B (`build-dschema`), then the exam and probe-a2 on B once
                         exam/go.json, the owner's go-ahead, exists. Gate 5 tests it with stubs for both builds
tests/Doryn.Core.Tests/  xunit; every test class has exactly ONE Brick trait (gate 0 enforces it)
  Fixtures/              format-1.<m>*.dwt, the pinned files of each shipped weight-format minor (1.1 has two, view 0
                         and view 1); gate 3 pins each SHA-256. Never edit one
workflows/draft/         six example workflows (the tests load them; keep their dry runs green and their examples apart)
ph/                      post-horizon bricks (2026-12-23): experimental, outside PATHWAY.md and Doryn.sln. One folder a
                         brick (src/, tests/, mutations.txt), found by ph/bricks.sh; build/ holds the two projects and
                         rules.py; W0_Seam is the shared seam (PhPaths, PhData: train and validation only, and the
                         zero-model checks' lookup, CueReader and CueTable). Rules: ph/README.md
docs/post_horizon/       REPO_MAP.md (the owner's post-horizon playbook mapped onto this repository) and
                         SCORECARD_PH.md
```

## Rules

- **Brick discipline.** `./bricks.sh` runs every gate, 0–7, in order and stops at the first red. `./bricks.sh N` stops
  after gate N; `./bricks.sh --self-test [SHARD]`
  plants each bug in `MUTATIONS` in a scratch copy and requires that exactly its gate turns red (after an unmutated
  control copy passes). Commit only on green. A new behaviour gets a test in the brick that owns it, and a gate that
  can't fail gets a planted bug. Mutation entries are `gate|file|old|new`: exactly 3 pipes, no `|` or backslash inside
  the texts, `old` found exactly once, and the mutant must **compile** (a build error would be "caught" for the wrong
  reason; gate 0 is the only gate where that is the point). Gate 0's `mutations_check` refuses an entry that breaks
  these rules, or whose text a refactor removed, so the count the docs state is the count the self-test plants.
- **Determinism is a contract, not a hope.** Kernels reduce over a fixed 8-lane width in a fixed order, multiply and
  add unfused, and use `DetMath` (never `MathF.Exp/Sin/Cos`). Don't add `System.Numerics.Tensors`, `Parallel.For` over
  a reduction, FMA, or a libm call to a kernel. Golden hashes live in `tests/Doryn.Core.Tests/Golden.cs`; change one
  only with a deliberate, explained change to the arithmetic (and `KernelProbe.Expected` with it). A batched kernel
  (B-16's `MatMulBatched`, `MatMulQ8Batched`, `TransformerBlock.ForwardRows`, `InferenceSession.Prefill`) swaps loops
  and reuses the one-row dot product, so it gives single steps' bits; never reorder a reduction to batch it.
- **Stateless requests.** All per-request memory lives in one `ScratchArena`, zeroed on exit. Nothing a request
  computes may reach the next one: no static caches of activations, no mutable fields on `RecurrentModel`.
- **CQS.** Validators, the router, `PromotionGate.Check`, `ScheduleBook.Due`, `Crystallizer.Draft` are queries;
  `Verify`/`Activate`/`Write`/executors are commands. Keep it that way.
- **Automation safety.** Only registered `IAtomicAction`s run. Every file and HTTP call goes through
  `ActionContext`'s guards (scope, path under `file_roots` with no `.`/`..`, no links, host allowlist), whatever the
  static checks said. Ad-hoc chains (Tier 1 action calls, Tier 2 `actions` plans) are scope-free only. Phrase
  triggers use the non-backtracking regex engine and match the whole request. Live runs are offline unless
  `--allow-network`. Don't add an action that runs a process, evaluates code or reads outside the sandbox.
- **Promotion policy.** A phrase trigger lists `examples`; each must reach its own workflow, and no other active
  pattern may accept one (Activate and LoadActive refuse overlaps). A node whose output nothing reads and whose action
  changes nothing outside the run is a dead output: a warning at verify, refused at activate and load. A workflow
  whose tests are all `"origin": "observed"` doesn't verify. Every author but `"human"` needs an `output_schema`, an
  authored test that expects an error, and `--approve <name>`. Don't weaken any of these to make a crystallized draft
  pass; edit the draft instead.
- **Actions and the registry.** A behaviour change a stored workflow could notice is a new action version registered
  beside the old one (`public override int Version => 2`), never an edit of version 1. Lookups are exact: never fall
  back to another version. SPEC §4.2a's table is generated (`doryn registry --markdown`); gate 0 fails when it drifts,
  so regenerate it after changing an action's name, version, scope, parameters or description.
- **Repeat nodes are unrolled, not looped.** `RepeatExpansion.Expand` rewrites templates at parse time; the executor
  never sees a repeat. Keep the count literal (1–64), the sub-DAG flat (no nested repeats) and the caps (1,024 nodes,
  8,192 edges, 32 MiB of outputs per run). Never add an "until" condition: that needs evaluation.
- **Writing files.** Only `Doryn.IO.AtomicFile` writes files in `src/` and `tools/` (gate 0 greps for `File.Write*`,
  `File.Move`, `FileMode.Create` and the like). Tests may write directly.
- **Parsing JSON.** Only `JsonValues.Parse` parses JSON in `src/` and `tools/` (gate 0 greps for `JsonNode.Parse`,
  `JsonDocument.Parse`, `JsonSerializer.Deserialize` and `Utf8JsonReader`). It refuses a repeated key and a key or
  string that isn't Unicode, which System.Text.Json accepts and then throws on at first use (past any
  `catch (JsonException)`). Tests may parse directly.
- **Honesty about the model.** The shipped weights are untrained, so never report an accuracy, quality or "it
  understands" claim for them; the bench reports accuracy as `null` with its reason. Training (B-11) follows
  `PATHWAY.md`, the pre-registration: no number is published before its test split is read, once, under §9's rule.
  T2b's and Pass 2's numbers (`RESULTS.md`) are the only published ones, and they describe weights that don't ship.
- **Training (B-11).** Change `PATHWAY.md` only by a dated entry in its §12, never by editing a decision after a run
  has started. `AdamOptimizer` refuses a higher learning rate, and so a schedule with warmup: keep it that way. Its
  bias corrections are running products, not `Pow`. The trainer (T3, T4) must sum per-sample gradients in sample
  order, so that a seed gives one weights hash on any machine and thread count. `OverlapAudit` compares grams as
  strings, never by hash alone. Only `doryn exam` reads the test split: through a sealed, complete `selection.json`
  whose files keep their SHA-256, and once (its `report.json` ends it). Don't add another reader, and don't run
  anything heavy beside the exam: it times §8's throughput. Only `doryn probe-a2` passes an `ILatentProbe` (B-14), it
  reads validation only, and it refuses to start before its runs' `exam/report.json` exists (gate 0's `probe_check`).
  It takes its mode from the sealed selection: `"matrix": "pass2"` runs Q-I on the chosen A2 and A2-O files at their
  stages, and a selection with no matrix (T2b's) runs B-14's T2b mode, whose output must stay byte for byte.
  `--horizon RUN` (Tier 4) needs a Pass 2 selection beside it and probes only that finished horizon A2-O run's own
  step-3,900 export at stage 3; it writes into `RUN/probe/` and refuses `--out` inside Pass 2's runs. Horizon runs
  are never scored, selected or examined (`RunInfo` refuses a summary with a schedule).
  An arm that `TrainingPlan.Ships` refuses (A2-1, Q-B's comparator) is selected and examined like any other, but
  `Adoption` gives it no bars and never ranks, adopts or exports it: keep every new arm's shipping status explicit,
  and keep the matrix a named `MatrixPlan` that the sealed selection records.

- **Post-horizon bricks (`ph/`).** Their gate is `./ph/bricks.sh`, not `./bricks.sh`, and their rules are in
  `ph/README.md`. A brick owns its folder and edits nothing outside it; a change it needs in a shared file goes into
  its `PR_NOTES.md`. Nothing under `src/`, `tools/` or `tests/` may reference `ph/`: it is experimental, it supports
  no accuracy claim, and moving a piece of it into the engine is a brick of its own under the rules above. Its code
  reads Pass 2's training and validation splits only (`PhData`), never the owner's external rows from this
  repository, and it commits no weights.

## Mined rules (from `DORYN_MINING_REPORT.md`)

These come from the audit of the owner's 12 repositories. Each rule names where it was learned. Rules marked
**open** are not met yet: fix the backlog item before relying on the rule.

- **Rounding.** Every `Math.Round`, `MathF.Round` and `decimal.Round` call passes a `MidpointRounding` (C#'s default
  rounds halves to even). Learned in hex_kitchen, where Python and GDScript rounding differed. Met today.
- **The PRNG.** Use `SplitMix64` with an explicit seed; never `System.Random`, and never the clock. Learned in gaonet's
  prototype (269 unseeded calls) and project-sand. Met today.
- **Fingerprints.** Hash raw float bits, never rounded values. Learned in gaonet. Met today.
- **No expressions.** Templates are data. Don't add operators, functions, filters or "just one" code node. Learned in
  n8n, whose sandbox needs about 100 escape tests and is moving out of process. Met today.
- **Refuse; never repair.** Unknown keys, unknown actions, values that don't parse and dropped parts are errors
  at validation. Never clamp, skip or remap them. Learned in gaonet (`_randomize.ts`) and Pocket-Sim (`parse_do`).
  Met today, and since T2a's canary for JSON itself: a document that repeats a key or holds a string that isn't
  Unicode is refused at parse (`JsonValues.Parse`). Before that, System.Text.Json took such a document and threw on
  first use, which crashed `workflow validate`, raw JSON calls, `json.parse` in a workflow and the scorer.
- **Deny by default.** An empty `http_hosts`, `file_roots` or `scopes` grants nothing. Learned in n8n, whose empty
  allowlist passes everything. Met today.
- **Closed-world dry runs.** Every effect is answered by a fixture or the run fails; a dry run never touches the
  network or the real disk. Learned in n8n, where pinned data still lets unpinned nodes run live. Met today.
- **Durable writes.** Write a temp file in the same directory, call `Flush(true)`, rename, then fsync the directory.
  Learned in dora-bio's `WatchFolder` and Godot's safe save. **Met (B-1)** through `AtomicFile`, except the directory
  fsync, which needs native code: a crash just after a write can still bring back the old file, never a torn one.
- **No shadowed routes.** Every active trigger's examples must route to that trigger first. Learned in hex_kitchen's
  `match_recipe`. **Met (B-2)**, judged on the declared examples, not on the patterns' whole languages.
- **Tests that test.** A test whose expectation was recorded from the run it checks proves only reproducibility. Don't
  count it as verification. Learned in the maths repository (vacuous statements; a check that covers less than the
  claim). **Met (B-3):** observed tests don't verify, and machine-authored workflows need a contract, an authored
  negative test and a named approval. These rules force a human review; they don't prove a workflow right.
- **Version what persists.** Every persisted format and every behaviour a stored file depends on carries a version:
  the weight format, action versions and the execution order. Changes are additive, and one fixture per version is
  pinned by hash. Learned in dora-bio formats 2→8, gaonet's pipelines, Pocket-Sim's saves and n8n's `typeVersion`.
  **Met (B-4, B-5):** actions carry `@version` and lookups are exact; the activation record stores `execution_order`
  and the resolved `name@version` list; SPEC §3.5 states the weight format's evolution rules, and gate 3 pins
  `Fixtures/format-1.0.dwt`, `format-1.1.dwt`, `format-1.1-view1.dwt` and `format-1.1-view2.dwt` by SHA-256. A new
  minor adds a fixture and a hash; it never edits an old one. The writer writes the lowest minor that holds a model,
  so a model with no newer field keeps its old bytes.
- **Docs are code.** Numbers in README.md and SPEC.md must be recomputed by a gate. Every audited repository's docs
  drifted. **Met (B-8)** for the planted-bug counts, the gate list and ranges, and the figures the code defines
  (`mutations_check` and `docs_check` in bricks.sh, `ScaffoldTests.DocumentedFiguresMatchTheCode`). A new number in a
  doc needs a pattern in one of these, or it must be a dated measurement.
- **Drain every pipe you redirect.** Read a child's stdout and stderr at once, with a timeout that kills it. Learned in
  Pocket-Sim's `test_balance.gd`. **Met (B-12):** `CliTests.RunChild`.
- **Clean up on interrupt.** Every scratch file lives under the one directory the EXIT trap removes; INT and TERM
  exit through it, and nested runs `exec` so each level waits for the one below. Found when a stopped self-test left
  a copy in `/tmp`. **Met (B-13)**, except after SIGKILL.
- **Speed gates are relative.** Gate speed against an in-run reference or a measured machine pace, not a fixed number
  of milliseconds. Learned in Pocket-Sim (`1f71f62`) and dora-bio (`check_bench.py`). **Met (B-7):** gates 4 and 5
  hold the router's p99 to `SpeedBudget`: the 1 ms contract × the machine's measured pace (an in-run reference,
  clamped to 1–20) × `DORYN_SLOW_MACHINE`. `bench` still reports `p99_under_1ms` as measured. `./bricks.sh --variants`
  reruns gates 1–6 under tiered compilation off, PGO off, server GC and Debug.
- **Suggest, never substitute.** An unknown command, option, action or workflow id gets "did you mean" by edit
  distance; nothing ever runs under the suggested name. Learned in dora-bio's `Program.cs` and Pocket-Sim's
  validator. **Met (B-9).**
- **Measure what the name says.** A metric that can't be measured is reported as absent (`null` plus a reason), never
  as a proxy. Learned in Image-Preprocessor, whose "CPU usage" is really FPS. Met today.
- **Before any training brick (B-11):**
  - pre-register the candidate, its bars and the adoption rule;
  - choose on validation and read the test split once;
  - audit leakage;
  - keep the learning rate from rising;
  - report intervals over seeds.

  Learned from dora-bio's PATHWAY and RESULTS, and from v1's mistakes. **Partly met (T1):** `PATHWAY.md` pre-registers
  all five, `OverlapAudit` and `AdamOptimizer`'s refusal of a rising rate are gated, and nothing has been trained. The
  rest is met only when T2–T5 follow it.
- **Copying code.** Port only MIT code from the owner's repositories (project-dora-ml, Image-Preprocessor) or from
  Godot (MIT, keep the notice). Take ideas only from n8n (Sustainable Use License) and from gaonet, Pocket-Sim,
  hex_kitchen and project-sand (no licence).

## Running

```
cd doryn
./bricks.sh 6               # gates 0-6 (about 7 minutes; gates 2 and 6 rerun without intrinsics)
./bricks.sh                 # gates 0-7: adds the self-test, 499 planted bugs (about 3 hours on 4 cores)
./bricks.sh --self-test 4   # only gate 4's planted bugs (also A-B, and N:K/M for every M-th from the K-th)
./bricks.sh --shards        # the self-test shards CI runs, one job each, and their sizes
./bricks.sh --variants      # gates 1-6's tests under 5 runtime configurations (about 4 minutes in CI, 2026-12-10)
./ph/bricks.sh              # the post-horizon bricks: rules, build, tests (--self-test plants their mutations)
dotnet build Doryn.sln -c Release
dotnet tools/Doryn.Cli/bin/Release/net8.0/doryn.dll help
```

The .NET 8 SDK comes from `apt install dotnet-sdk-8.0` in the cloud container. CI (`.github/workflows/doryn.yml`)
runs gates 0–6 on x64 and arm64, the self-test and the runtime variants, on PRs into main, pushes to main and manual
runs. The self-test runs as `SELF_TEST_SHARDS` (B-19), one job each, and the job named "Gate 7" is green only if
every shard succeeded. Change the shards and the workflow's `shard:` matrix together; gate 0 refuses them apart.

## Gotchas

- Inside `namespace Doryn.Tests`, `Cli` names the namespace `Doryn.Cli`; tests alias the class (`CliApp`).
- `RegexOptions.NonBacktracking` refuses lookarounds/backreferences and large counted repeats (`.{1,200}` exceeds its
  automaton limit): write `.+` and rely on the router's 4096-character request cap.
- Cron follows Vixie: a day field that starts with `*` (even `*/2`) counts as unrestricted, so the day fields AND.
- `JsonValues.ToCompact` uses relaxed escaping (quotes as `\"`, non-ASCII as itself); SHA-256 records hash the exact
  file bytes, so re-serialising a workflow changes its hash.
- The CLI disables tiered JIT (`TieredCompilation=false`) so benchmark numbers don't depend on tier-up timing.
- A mutation of `bricks.sh` itself must not match its own entry in `MUTATIONS`: anchor it on a real newline
  (`$'…\n…'`), which the entry's source text spells as backslash-n.
- Gate 0 runs a nested `./bricks.sh --self-test 0` and interrupts it (about 4 s). `DORYN_NESTED=1` stops the nested
  run from doing the same; don't set it yourself.
- A crystallized chain from a view-0 plan is constant (literal parameters, no inputs), so it can't fail. To give it a
  negative test, turn a literal into an input with the observed value as its default. A view-1 plan's chain already
  declares its registers as typed inputs (SPEC §6.1a).
- A request-view-1 or -2 model reads `RequestView.Of(request).Text`, never the raw request; `Generator` applies the
  view itself. View 2 refuses a request over 200 UTF-8 bytes (`RequestRefusedException`, an `ArgumentException`), and
  its list registers are typed by the view, not the chain: pass the plan's view to `AdHocChain.Check`. Training
  examples go into the view through `DataGenerator.InView` (P's gold in register form), and the trainer, a
  checkpoint, the curve and the scorer refuse examples or decodes in another view. Score a decode in the
  view it read (`GenerationResult.View`), against the raw example.
- `MiniJsonSchema`'s `oneOf` reports the errors of the one branch that is clearly closest (fewest errors), so a node
  with a bad `action` still says `$.nodes[0].action: …`, not "matches none of 2 shapes".
- Unrolled repeat ids contain `#` (`total#3#acc`). The template grammar accepts them so the graph stage can check the
  unrolled graph, but a document that writes one is refused.
- `SpeedBudget.ReferenceNominalMs` is a dated measurement (2026-12-09, this container). Re-measure it only with a
  reason; the budget is never below the 1 ms contract whatever it says.
- `OverlapAudit` doesn't use `string.Normalize`: under `InvariantGlobalization` it leaves non-ASCII text as it is. The
  audit folds full-width forms itself (PATHWAY.md §12), so other compatibility forms are not unified.
- The zero-allocation step test measures several windows and needs one clean one: the runtime's tier-up can allocate
  once on the test thread when the whole suite runs together.
