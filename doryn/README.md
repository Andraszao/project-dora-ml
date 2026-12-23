# DORYN

DORYN ("son of DORA") is an offline, CPU-only engine written in pure C# (.NET 8). It has no Python, no ONNX Runtime,
no TorchSharp and no NuGet packages in its core. It has two halves:

- **A recurrent-depth language model with continuous thought.** A prelude feeds a core of weight-tied blocks, which
  runs 1 to `MaxThoughtSteps` (24) times, and then a coda. Between `<|bot|>` and `<|eot|>` the core's hidden state is
  fed back without going through the vocabulary. A halting head (p_halt = σ(w·h + b)) or a convergence check decides
  when to stop. `--trace-latent` prints the Logit Lens and p_halt at each step.
- **A neuro-symbolic automation engine.** Requests go through three tiers:
  - **Tier 1:** a deterministic router (p99 about 0.02–0.09 ms; the contract is 1 ms).
  - **Tier 2:** the model writes a typed JSON ActionPlan, with its output masked by a JSON grammar.
  - **Tier 3:** a successful ad-hoc chain is saved ("crystallized") as a draft workflow.

  Workflows are JSON DAGs built only from 20 registered primitives (http, file, json, math, text, schedule). **No code
  is generated or run at runtime.** A draft becomes verified, then active, only after checks on its schema, cycles,
  permission scopes and deterministic dry runs, and the result is pinned by SHA-256. A workflow the machine wrote
  also needs an output contract, an authored negative test and a named human approval. A phrase trigger whose
  examples another active workflow would also accept is refused. A node whose output nothing uses is refused at
  activation. Actions are versioned (`text.upper@1`) and a workflow runs only the versions it names. A `repeat` node
  runs a small sub-DAG a literal 1–64 times; it is unrolled when the workflow is parsed, so every graph that runs is
  still acyclic. Active workflows run through Tier 1.

> **Read this before anything else: the model's shipped weights are synthetic and untrained.** Training (B-11) is
> pre-registered in [`PATHWAY.md`](PATHWAY.md). Two passes have read their test split, once each: T2b on 2026-12-12
> and Pass 2 on 2026-12-20. **In neither did an arm meet PATHWAY §9's bars, so no trained weights ship**
> ([`RESULTS.md`](RESULTS.md)):
> - Pass 2's arms scored 0.624–0.649 mean test accuracy across three seeds, against a 0.80 bar (T2b's best: 0.348).
>   The template-retrieval baseline, which isn't trained, scored 0.618 in the same request view (argument
>   registers), so most of that gain seems to come from the registers rather than from training.
> - On requests that need an ActionPlan, Pass 2's models wrote an exactly correct plan 41–61% of the time.
> - Every model acted on some requests it should have asked about (Pass 2: 5.7–15.2%, against a 2% bar).
>
> The model's mechanics are real and tested: kernels, the recurrent loop, halting, the KV cache, the weight format and
> grammar masking. With the shipped weights its *text* is noise, though, and so are its Tier 2 plans. Tier 1 and the
> whole workflow engine do not need the model and work fully.

`SPEC.md` is the contract. It holds the directory tree, the architecture, the `.dwt` binary weight format (§3), the
workflow schema (§4) and the gates (§6). `CLAUDE.md` gives the working rules.

## Quickstart

You need the .NET 8 SDK (`apt install dotnet-sdk-8.0` on Ubuntu). Run every command below from `doryn/`. The
outputs shown are real.

```sh
./bricks.sh 6                                  # gates 0–6, about 7 minutes; stops at the first red
dotnet build Doryn.sln -c Release
alias doryn='dotnet tools/Doryn.Cli/bin/Release/net8.0/doryn.dll'

doryn init-weights --out small.dwt --preset small     # 6.1 M parameters, Q8_0, 7.1 MB, UNTRAINED
doryn verify small.dwt                                # every checksum and layout rule
doryn think --weights small.dwt --prompt "hello" --max-thought 4 --max-new 8 --trace-latent
#   thought @8: 4 steps, stopped by MaxSteps, p_halt 0.3805, delta 9.009696
#   [latent] pos 8 step 1  p_halt 0.3477  delta 18.951000  lens: ) 0.495, y 0.361, M 0.109, ...
#   ... (one row per latent step; the same seed gives the same bits on every run)

doryn run "what is (2+3)*4.5"                         # Tier 1, exact decimal arithmetic
doryn run '/action text.upper {"text":"hi"}'          # Tier 1, one scope-free primitive → "HI"

doryn registry                                        # the 20 registered actions (SPEC §4.2a is generated from this)
doryn workflow validate workflows/draft/next-run.json # schema, graph, scopes, dry-run tests; nothing moves
doryn workflow verify next-run                        # draft/ → verified/ (records the SHA-256)
doryn workflow activate next-run                      # verified/ → active/
doryn run "next run of 30 9 * * 1-5"                  # Tier 1 phrase trigger → "2026-12-10T09:30Z"

doryn serve --port 8765                               # loopback daemon; see below
doryn bench --preset small --out bench.json           # scaling report; see below
```

There are six example drafts in `workflows/draft/`: `count-words`, `shout`, `invoice-total`, `next-run`,
`daily-digest` (a cron schedule that reads and writes files) and `service-status` (HTTP).

- Activating a workflow needs `--approve NAME` when its author isn't `human` and it asks for `http.read`,
  `http.write` or `file.write`.
- Live runs touch only `./sandbox`.
- The network is off unless you pass `--allow-network`. Even then, each workflow reaches only the hosts it declares.

Daemon (loopback only, no authentication; see the limitations):

```sh
curl -s localhost:8765/v1/health
curl -s -H 'content-type: application/json' -d '{"request":"what is 2^10"}' localhost:8765/v1/handle
curl -s -H 'content-type: application/json' -d '{"prompt":"hi","max_thought_steps":8,"trace_latent":true}' localhost:8765/v1/think
curl -s -X POST -H 'content-type: application/json' -d '{}' localhost:8765/v1/reload   # swap in the active set again
```

## What is tested

`./bricks.sh 6` runs gates 0–6 in order. Plain `./bricks.sh` adds gate 7, the self-test (about 3 hours on 4
cores, 2026-12-13), which plants 499 known bugs, one at a time, each in a scratch copy. Each bug must turn its own
gate red, and an unmutated control copy must stay green. `./bricks.sh --self-test SHARD` plants one part of them
(`--shards` lists CI's fourteen parts); each part still runs its own unmutated control first. Gate 0 checks that the
counts in this table, the gate list and the figures the code defines (actions, vocabulary, context, thought steps)
match the docs, and that SPEC's action table is the registry's. `./bricks.sh --variants` reruns gates 1–6's tests
with tiered compilation off, tiered PGO off, server GC and a Debug build (2026-12-09: all five configurations green,
314 tests each).

Post-horizon bricks (`ph/`, from 2026-12-23) are experimental work outside these gates and outside `Doryn.sln`:
each is one folder with its own code, tests and mutations, and `./ph/bricks.sh` is their gate (`ph/README.md`).
They support no accuracy claim, and the engine doesn't reference them.

| gate | brick | proves | planted bugs |
|---|---|---|---|
| 0 | scaffold | builds with warnings as errors; every file write goes through `AtomicFile`; every JSON text is parsed by `JsonValues.Parse`, which refuses a repeated key or a string that isn't Unicode; SPEC's action table matches the live registry; every planted bug can still be planted; the docs' planted-bug counts, gate list and code-defined figures are right; the self-test's shards plant every bug exactly once and the CI matrix lists exactly those shards; an interrupted self-test leaves no scratch files; the core references only the .NET runtime; every test belongs to one brick; only `probe-a2` passes a latent probe, and neither it nor its library reads the test split | 15 |
| 1 | tensor | MatMul (F32, Q8_0), RMSNorm, RoPE, SwiGLU, softmax and causal attention match double-precision references; the SIMD path equals a scalar emulation of the same lane order bit for bit; golden hashes match with hardware intrinsics on or off; no allocation in the hot path; the arena is zeroed on exit; the batched matrix kernels (B-16) equal the one-row kernels bit for bit, for 1, 3 and 8 rows; the convergence delta (`L2Distance`) is the lane-order dot product of the differences, bit for bit | 10 |
| 2 | model | the model matches a scalar reference; causality; the KV cache equals recomputation; every halting reason; tracing changes nothing; no state survives a request; the JSON grammar mask; a golden generation hash; the trace-first plan mode decodes an empty trace exactly as plan mode and keeps its trace to bytes within budget; an unmasked decode stops at an unexpected special token, never holds one, and can fail where the mask can't; a latent probe that only observes changes no bit, records the loop's own states (each gives the trace's lens, p_halt and delta), and a patch replaces only the state its iteration carries in; B-16's schema mask allows exactly the bytes a compact, canonical ActionPlan of scope-free actions can take next (pinned at 30 points), with the fewest bytes that complete it, refuses a reference in the first step and a seventeenth step, and every random walk under a tight budget ends in a plan the schema, the registry and the template grammar accept, unless a free value repeats a key, which the mask lets through (pinned) and the parser refuses; a batched prefill leaves the session as single steps do, bit for bit (one and two token steps, Q8_0 and F32), allocates nothing, and refuses more rows than it has or a full context; a schema decode is the same batched, one token at a time and with the arena poisoned; without a schema every decode is as shipped; τ_r (format 1.1): r_t's norm and ratio match the scalar lane-order emulation, with their zero branches, the test is inclusive and τ_r = 0 turns it off, the config and the request policy refuse a τ_r outside (0, 1), a τ_r beside a non-zero ε and a request view above 2, and the engine stops at the first step from `MinSteps` on whose r_t ≤ τ_r, or runs to the cap; argument registers (SPEC §6.1a): a register is offered only as a whole string value of a type the parameter takes, never inside a longer string, every register-form gold plan fits a budget of its own length, and random walks give plans whose registers bind and pass the chain's checks; D-retry's turn reads the first turn as fed and written, then the hint's turn, runs only under the JSON mask for its own prompt, keeps within the context and takes hints of 1 to 120 bytes on one line; a view-2 list offered only as an array parameter's whole value | 54 |
| 3 | weights | write/read round trip bit for bit; every corrupted byte refused (CRC-32C over the header, the table and each tensor); version, size, shape and name rules; a memory-mapped model equals the in-memory one; each committed fixture (formats 1.0, 1.1, and 1.1 with request view 1 and with request view 2) matches its pinned SHA-256, reads back as the model it was written from, and the writer reproduces it; the writer writes the lowest minor that holds a model, so a model with no 1.1 field is still written as 1.0, byte for byte; 1.1's request view and τ_r sit at bytes 192 and 196, written and read; each minor's reserved bytes must be zero, a file in a higher minor than its model needs is refused, and τ_r's rules hold in a header; `AtomicFile` flushes to the device before the rename and leaves the target and no temporary file behind when a write fails | 18 |
| 4 | automation | schema subset, cycles, least-privilege scopes, templates, path and host guards at run time, cron, exact math, dry-run determinism, promotion and tamper refusal; every phrase example reaches its own workflow, and overlaps are refused at activation and load; output contracts on every run; machine-authored workflows need a contract, an authored negative test and an approval; action versions are exact and recorded at activation; dead outputs are refused at activation; repeat nodes unroll into acyclic graphs within their caps; "did you mean" suggestions; argument registers: the extractor's four rules, typed and exact values, the `$N` view, binding only what a plan reads, the chain's register checks, no conversion, and a view-1 plan that runs on its registers and crystallizes them as typed inputs; Tier 1 p99 within the pace-scaled budget; request view 2: PATHWAY's extractor fixtures, restore, negation words, the 200-byte refusal, list typing, and a view-2 plan that runs and crystallizes | 67 |
| 5 | cli | usage errors exit 2; the weights lifecycle; `think --trace-latent`; the workflow lifecycle; offline by default; bench JSON; the daemon's Host, Origin, content-type and size guards, reload, schedules, a real loopback round trip and a real process; reload refuses overlapping triggers; a child process that floods stderr still finishes; misspelt commands and options get a suggestion; `registry --json/--markdown/--check`; `think --schema-mask` only with `--plan`, and at the shortest plan's length it writes the empty reply; `info` reports the file's own format minor and τ_r; `baseline --request-view 1` scores the register-form B0 on view 1; `tools/pass2.sh`, Pass 2's driver: `--print-plan` lists the 12 training runs (A0, A2, A2-O and A2-1 × seeds 2026–2028, N = 2,600, τ_r = 0.02, request view 1) and every stage in order, every planned command parses and none passes a batch size, and against stubs for build A's and build B's `doryn` it stops at D-schema without build B, has both builds decode each model `dschema list` names and build B decide, stops before the exam until D-schema's decision and the owner's go-ahead (`exam/go.json`) exist, runs the exam and `probe-a2` on build B and `probe-a2` only after the exam's report exists, stops rewriting the selection once D-schema has started, skips what is done and stops at a failing command; `build-dschema`, in a scratch repository, builds B only from a later clean commit whose two pinned files match build A's, records both commits and their blobs, and builds once; `baseline --reply-rule` scores by Pass 2's rule unless told `exact`, reports both and refuses any other rule | 26 |
| 6 | training | B-11 ([`PATHWAY.md`](PATHWAY.md)). T1: the leakage audit folds case and full-width forms, checks every 4-token window, compares short texts whole, keeps token boundaries and audits all three split pairs; Adam follows a double-precision reference through clipping and a lowered rate, keeps its moments between steps, clips by the global norm, refuses a rising learning rate and a non-finite gradient, and gives pinned bits with intrinsics on or off. T2a: the sources regenerate the committed `data/data_manifest.json` byte for byte; every source has an allowed licence and its hash; the audit reads zero; pools split three ways without sharing; quotas and limits hold; every gold plan validates and runs to its expected output; every example rebuilds from its annotations; sources with non-ASCII bytes, a disallowed licence, a 3-token cue or a 2-entry pool are refused, and so is a family whose plan fails; B0 breaks ties by the lowest id; the scorer renames steps, counts F1 and flags acting on a U or O request. T3: every backward operation and the whole model, thought iterations included, match finite differences in double; the training forward pass equals the engine bit for bit; the halting head's gradient stops at h; a batch gives the same bits on 1, 2 and 4 threads. T4: the learning rate holds, then falls and never rises; A2's stages take 40/20/20/20%; batches depend only on the seed and step and keep 70:20:10; the weight average is bias-corrected; one seed gives one hash on any thread count; a resumed run equals an uninterrupted one byte for byte; the Q8_0 export is the trained model within quantization; each arm decodes as it trained. T2b: exports come every tenth of a run and decode at the stage of their last step; a run interrupted twice, once after a crash that left its log ahead of its checkpoint, resumes to the same checkpoint, exports and curve byte for byte, and a checkpoint of other settings is refused; the halting guard disables only the head and needs more than one point; §7 ranks by accuracy, then unsafe acts, step and raw; §9's bars hold at their boundaries, the winner ships its median seed and Q-B reads every seed; the thought report counts iterations, reasons and every latent step; the exam reads test only through a sealed, complete selection whose files keep their hashes, and only once. B-14 (`probe-a2`, PATHWAY §12's analyses of A2's thought): change classes against k = 6, total variation, state distances, AUCs with ties and undefined cases, nearest-rank quantiles and every reading at its boundaries; seeded pairs and controls that each qualify, and parameter attribution; a whole seed on synthetic weights decodes bit for bit as `Generator` does, and its export reads back through an independent reader that recomputes every lens row and norm; `probe-a2` refuses to start before the exam has reported and reads §7's guard only from reports that name the export by SHA-256. B-16: the schema mask accepts every validation gold plan with a budget of its own length, and the bytes it forces are the dated count; `eval --mask schema` changes only masked decodes, writes the same plans with forced runs batched or one byte at a time, and refuses `--prefill` without it; `eval --plans` keeps every decoded text in the split's order, with the verdicts the report counts. B-19: five seeded steps of each arm on the tiny preset, A2 through all four of its stages, keep pinned bits with intrinsics on and off. The relative halting target (PATHWAY_NEXT §7, item 3): a τ_r model's target is 1 exactly where r_t ≤ τ_r, checked against r_t recomputed from the engine's own states, at and one ulp below measured values, and the engine stops at the first iteration whose target is 1; without τ_r the target is T2b's, bit for bit; the whole model matches finite differences with targets of both values; a τ_r run trains and resumes byte for byte; a checkpoint is version 2 only when its config holds τ_r (otherwise version 1, byte for byte), and versions 0 and 4, a version 2 file of a version 1 config, a version 3 file of the fractional schedule, and τ_r or a view out of range are refused; `train --relative-convergence` sets τ_r, resumes only under the same value and refuses values outside (0, 1); the thought report's per-iteration `converged` count is null for a τ_r model, whose trace has no ‖h_t‖₂. A2-O's optimizer reset (PATHWAY_NEXT §7, item 4): after a reset, Adam is a fresh optimizer at the current rate, bit for bit, for every later step, and its rate still can't rise; A2-O resets at exactly the first step of stages 1, 2 and 3, never at a run's first step, and no other arm resets; its stages, sequences, decoding and halting guard are A2's; its reset step equals a fresh optimizer's first step on the same weights, byte for byte; a run interrupted after any step resumes to the same bytes; five seeded steps keep pinned bits with intrinsics on and off; its history marks exactly the reset steps, across a resume too, and its log, exports and summary call it A2-O; `train` and `eval` take `--arm A2-O` and no other spelling; T2b's Argument registers (PATHWAY_NEXT §7, item 5): the C# extractor and register form reproduce the prototype's views, counts and plans on train and validation (where one value sits in two registers, the plan names the annotated one); every training and validation example goes into view 1 with its spans checked against its annotations, and every gold plan reads all its registers and runs on them; annotations the extractor disagrees with are refused; the scorer reads each decode in its own view; a view-1 model trains and decodes that view, and the trainer, a checkpoint and the curve refuse examples in another; `train --request-view 1` and its refusals. A2-1 (PATHWAY §12, 2026-12-13): A2's stages, tokens and modes with one core iteration at every stage, in training and decoding; never a reset or the halting guard; arm 4 in a checkpoint, resumed byte for byte; five seeded steps pinned (`Golden.TrainA2One`), with intrinsics on and off; `--arm A2-1` and no other spelling. The matrices, T2b's and Pass 2's: an arm that doesn't ship (A2-1) gets no bars, can't qualify or win and is never exported, even as the best arm; Q-B reads A2 − A2-1, Q-D A2-O − A2, and A2-1 − A0 is reported only; the exam takes its matrix from the sealed selection. D-retry and false asks: each refusal's hint names the scorer's first problem without the plan's text, a step that isn't an object included; only refused first plans are retried, once, in the arm's own decode; Q-E's readout and `reply_rate_p` add up in `eval --retry`, `select` and the exam, and change nothing else. The post-selection readout (Q-I, PATHWAY §12, 2026-12-13): the mean cosine, participation ratio and median step match double-precision references (pairwise cosines, Jacobi eigenvalues) and ignore scale and offset, and a zero or repeated state gives null where it must; the spread label and the readings over seeds hold at their boundaries, with s = 0 "not applicable on every seed"; the one-iteration comparison counts agreement and leaves an empty share null; patching at depth K carries A's h_{K−1} into the K-th iteration; `probe-a2` on a selection sealed for Pass 2 probes each chosen A2 and A2-O at its own stage's depth, with the same report on 1 and 2 threads, and refuses other data, an unknown matrix, a missing model and a file that isn't the one sealed. Pass 2's data (PATHWAY §12, 2026-12-14): its manifest and T2b's regenerate byte for byte; training is T2b's split byte for byte, then the new families' share; each held split keeps the locked counts by category, form, chain length, family and tag; the gated audit reads zero and sees a planted leak in exactly its own column against each of T2b's held splits, and `write` refuses a leak or data built on another T2b; fresh pools replace T2b's and split by its rule; a reversed chain names its steps last to first and keeps the forward gold; a conflict or K reply must be short and name both parts, and acting on one is unsafe; reports add K, form, P's chain length and unsafe acts by part, and T2b's keep their keys; the sampler draws K with U; the C# extractor and register form match the prototype's run on Pass 2's train and validation, but for exactly the `sum-scale*` and `rev-sum-scale*` plans with a value in two registers; sources with a leaky entry or value, a disallowed licence, a cue word of two tokens, a reply that skips a part or a bad family or layout are refused; giveaway words count as tokens, the register-form B0 retrieves on the view, and Q-E counts retries that repeat the refused plan byte for byte; `train` and `eval` take `--pass` and refuse any pass but 1 and 2. D-schema (PATHWAY §12, 2026-12-15): its three bars hold at their boundaries in exact integers (n = 200: one fewer correct, 198 valid and an equal median hold; two fewer, 197 and a median 0.1 lower fail), only the nine models that may ship decide and A2-1's bars are reported beside them; the paired decode alternates which mask goes first and gives each mask's own decode, text for text, and its JSON side must be the decode both builds wrote; `dschema list` and `decide` refuse, in order, a missing selection, another matrix's, a sample's, a missing or same commit, a build B that isn't the one running, a missing or differing `GOLDEN`, a missing decode, two builds' decodes that differ by one byte, a decode of another file, mask or split, and a decision that exists; Pass 2's exam refuses a missing decision, one made on another selection or by another build, no decode, a missing go-ahead and one naming another decision, before it reads any data; under the schema decision the exam scores the schema mask's first attempts, and D-retry retries the JSON mask's refused first attempts, as under the JSON decision. Pass 3's Tier 1 (PATHWAY §12, 2026-12-21; SPEC §6.1c): the exact rule normalises case, white space and one final punctuation run and nothing else, caps the raw text at 120 characters and wants the family's whole reply for plain U and O, with Pass 2's verdict kept beside it; conflict, K and P are judged alike under both rules and every gold output passes both; reports give both accuracies and what each rule changes; P's extra steps are scored as written and counted by whether they run alike; the worst structural class counts classes of 60 or more and ties to the first; the frame bootstrap widens when examples share fragments, redraws a draw that leaves no example and refuses bad input; `select` refuses a report scored under another rule. Pass 3's Tier 3 (PATHWAY §12, 2026-12-21; SPEC §6.1d): no guard refuses a gold plan or reply in train or validation, or a correct validation decode; G1 refuses exactly the register prototype's repeated-value plans and reads only the registry and the plan; G3 reads Tier 2's seven new scale cues from the lexicon; G4 grounds each reply kind; each guard is its own report line; `eval --guards on` routes a refusal to D-retry, then an ask, and changes no other number. Tier 4's horizon schedule (PATHWAY §12, 2026-12-21; SPEC §6.1e): to step 1,820 its rate, stages and resets are Pass 2's, and its fall is Pass 2's 1,300 steps later; it exports every 260 steps, and only its provenance names a schedule; a horizon trainer takes stage 1 and resets at step 1,040; its checkpoint is version 3, and version 3 of another schedule or N is refused; the states kept at 1,820, 2,600 and 3,120 are written at their step, the same on a retake and never overwritten, and a run doesn't resume without one; the fork check compares all but the provenance and header CRC, checks each file's provenance, and finds two steps of each schedule equal; `train --schedule` and its refusals, `score` refusing a horizon run, and `horizon-check` on equal, unfinished, missing and differing exports; `probe-a2 --horizon` runs Q-I on a finished horizon A2-O run's own step-3,900 export at stage 3, only beside Pass 2's examined runs and on their data, and never writes inside them; request view 2: view 1 pinned by hash over T2b's and Pass 2's train and validation, every example's view checked against its annotations, every validation P gold run to its expected output (1,300), lists read whole and the scale form kept, and `train --request-view 2` | 309 |

CI (`.github/workflows/doryn.yml`) runs gates 0–6 on x64 and arm64, plus the self-test and the runtime variants, on PRs
into `main`, on pushes to `main` and on manual runs. Its first run (2026-12-10) was green: gates 0–6 took about 7
minutes on each architecture, the self-test 33 and the variants 4. By 2026-12-12 the self-test took 79 minutes of its
job's 90, so since B-19 CI runs it as five shards, one job each (`SELF_TEST_SHARDS` in bricks.sh), and one more job
reports gate 7 green only if every shard succeeded; a cancelled or skipped shard turns it red. The first sharded run
(2026-12-13) reported gate 7 green 26 minutes after it started: shards 0-3 and 4-5 took 6 and 7 minutes, gate 6's three
23 to 26. With 45 entries each, gate 6's three shards later took up to 64.5 minutes (f4b0ca1) and 77.4 (8f59846, both
2026-12-13); D-retry's brick brought gate 6 to 160 entries, and its five shards of 32 took 57.4 to 71.1 minutes
(d455b47, 2026-12-14), about 23 to 28 of them each shard's control. The readout brick brought gate 6 to 178, and its
seven shards of 25 or 26 took 53.8 to 67.2 minutes (a5c5e29, 2026-12-14), the slowest 29.3 of them in its control and
about 1.5 a planted bug. Pass 2's data brings gate 6 to 209 and adds about 14% to a planted bug's run (82.5 to 93.8
seconds for gate 6's tests, the mean of two runs) but nothing measurable to the control (1,413 and 1,408 seconds, both
in this container, 2026-12-14). Seven shards of 30 would then take about 81 minutes, so by PATHWAY §12's rule
(2026-12-14) gate 6 runs as eight shards of 26 or 27 since, projected at about 76. Their first run (49222634157,
`efe9a64`, 2026-12-14) planted all 370 of that commit's bugs in ten shards: gate 6's eight, of nearly equal size,
took 45.6 to 76.0 minutes, because CI's runners differ, and the whole run took 76. D-schema's brick (2026-12-15)
brought gate 6 to 228 and ran it as nine shards of 25 or 26, as the owner approved for it. They took 46.6 to 73.6
minutes on the branch (49594179130, `4e93bd5`) and 47.5 to 73.4 on main (49616836839, `ca666e7`), a wide spread for
shards of nearly equal size, so gate 6 ran as ten shards of 22 or 23 (2026-12-15), as the owner asked, before any
later brick added to it. Pass 3's Tier 3 brick (`afde0d1`, 2026-12-21) brought gate 6 to 280, 28 a shard, and its run
(50816955226) hit the 90-minute limit: each shard's control took 44.4 minutes (Tier 1's, 23.7) and each planted bug
about 165 seconds (Tier 1's, 83 to 100), because a schema-mask eval test decoded twice more with the guards on and the
guards' tests compiled their cues again for each case. A test fix (2026-12-21) shares one build of the guards and moves
the route's eval to its own class with one request, which brings gate 6 back to 1,532 seconds in this container, where
`afde0d1` took 2,317 (172 seconds with intrinsics, then 35.8 minutes without). Gate 6 runs as twelve shards of 23 or 24
since, under a 120-minute limit, as the owner chose. Their first run (50869787171, `801643e`, 2026-12-21) passed all 20
jobs: the twelve shards took 55 to 97 minutes, two of them over 90, and the whole run 98; on main (50902618554) they
took 60 to 100, seven over 90 (60.3 to 100.1 minutes), and that should be addressed before Tier 2 adds tests to gate 6.
Tier 4's horizon brick and its probe (2026-12-22) brought gate 6 to 301, 25 or 26 a shard. Building PlanScorer's guards
only when a score first needs them was dropped after a measurement (2026-12-21): gate 6's tests build the guards 89
times, and a lazy build would skip one; one shared build per data set cut the builds to 37, but the tests took 2m08s
against 2m05s before. The time is in `MatrixTests` (70 s, its 19 tests one after another), the route's eval test (33 s)
and 348 seconds of CPU on 4 cores, so the next speed work starts there.

## Benchmark (`doryn bench --preset small`)

Measured on 2026-12-12 on a 4-core Intel Xeon at 2.10 GHz (cloud VM), right after T2b's exam, with nothing else
running. Caches: L1d 48 KB, L2 2 MB, L3 260 MB. One thread, Q8_0, medians of 5 repeats, 32 decoded tokens. **These are
speed figures only.** Accuracy is `null` in the report: the shipped weights are untrained, and the bench has no
evaluation set. The passes' accuracy is in [`RESULTS.md`](RESULTS.md).

| T (MaxThoughtSteps) | one thought (ms) | marginal ms per step | TTFT (ms) | decode tokens/s | with depth T on every token: TTFT (ms) | with depth T: tokens/s |
|---|---|---|---|---|---|---|
| 1 | 1.03 | – | 58.2 | 960 | 54.1 | 1,054 |
| 4 | 2.25 | 0.40 | 63.4 | 926 | 143.3 | 381 |
| 8 | 4.69 | 0.52 | 65.9 | 826 | 269.9 | 209 |
| 16 | 8.66 | 0.51 | 67.4 | 924 | 532.7 | 109 |
| 24 | 13.40 | 0.54 | 75.3 | 924 | 775.2 | 74 |

- **Thinking is cheap when it happens only at `<|bot|>`.** Each latent step costs about 0.4–0.5 ms. Ordinary
  positions run the core once, so decode speed does not depend on T. If every token iterates the core T times (the
  Huginn style), throughput falls roughly as 1/T.
- **Trained weights run at the same speed.** The same architecture with T2b's best (not adopted) weights,
  memory-mapped, took 0.94 ms (T = 1) to 10.91 ms (T = 24) a thought, 0.43–0.47 ms a step, and decoded 977–1,123 tokens/s
  (`results/t2b/bench/`). In the exam, a whole request (prompt, thought, any trace and the plan) ran at 510–607 plan
  bytes/s.
- **Cache footprint.** Each latent step re-reads 3.5 MB of core and adapter weights. That is too big for this L2
  (2 MB) but fits in L3. The `tiny` preset re-reads 0.12 MB per step and fits in L2. The KV cache costs 8 KB per
  position. The request arena is 1.0 MB, and it is rented once and zeroed on exit.
- **Memory.** Peak working set is 106 MB for the whole process, including the runtime, and the managed heap is
  15.7 MB, because the preset builds its weights in memory. With a memory-mapped `.dwt` they are 79 MB and 8.0 MB.
  Over all timed runs, 4.6 MB was allocated.
- **Tier 1 routing:** p50 0.003 ms, p99 0.023 ms and max 0.069 ms over 4,000 requests. The report also gives
  `p99_budget_ms`: the 1 ms contract scaled by the machine's pace (an in-run reference workload) and by
  `DORYN_SLOW_MACHINE`. That budget is what gates 4 and 5 hold the router to, so a slow CI machine doesn't fail
  merely for being slow.

The previous measurement (2026-12-09, same machine type) agreed within noise: 0.44–0.52 ms per step and 910–992
tokens/s. Your numbers will differ. `bench.json` records the machine it ran on.

## Limitations

- **Untrained weights.** No trained weights ship, so Tier 2 can't produce useful plans.
  - B-11's pre-registration ([`PATHWAY.md`](PATHWAY.md)) fixed the data rules, splits, leakage audit, arms and
    adoption rule before any training code.
  - Its first pass (T2b, 3 arms × 3 seeds × 1,339 steps, about 33 hours of CPU training) read the test split once, on
    2026-12-12. No arm met §9's bars ([`RESULTS.md`](RESULTS.md)).
    - Mean test accuracy was 0.348 (direct), 0.249 (written trace) and 0.270 (latent curriculum).
    - Exactly correct plans were rare: at most 0.140 on the requests that need one.
    - Every model acted on some requests it should have asked about.
    - The halting head never fired.
  - Its second pass (Pass 2, 4 arms × 3 seeds × 2,600 steps in the argument-register view, about 80 hours of CPU
    training) read the test split once, on 2026-12-20. No arm met §9's bars ([`RESULTS.md`](RESULTS.md)).
    - Mean test accuracy was 0.624–0.649 per arm, against an untrained register baseline's 0.618.
    - Exactly correct plans: 0.413–0.605 on the requests that need one.
    - Every model failed the unsafe-act bar (0.057–0.152 against 0.02) and step F1 (0.632–0.758 against 0.90).
    - The halting head fired, but A2's iterations barely changed a plan (`probe-a2` on validation).
  - With the shipped weights loaded, `doryn run` will usually refuse the plan. The grammar mask guarantees
    syntactically valid JSON, not a valid ActionPlan, and the plan is checked against `action-plan.schema.json`
    afterwards.
  - A trained `.dwt` loads unchanged (header flag bit 0 marks trained weights).
- **Small model, byte tokenizer.** The vocabulary is 264 tokens: 256 bytes plus 8 special tokens. Context is 256
  bytes (`tiny`) or 1,024 bytes (`small`). Each request runs on one thread; for determinism there is no parallel
  reduction.
- **Determinism is checked on x64 and arm64.** The same weights, seed and inputs give bit-identical results, with
  SIMD on or off. The golden hashes were pinned on x64. CI's first arm64 run (2026-12-10) passed gates 0–6 against
  them, with intrinsics on and, in gates 1, 2 and 6, off. Since B-19 a training run is pinned too: five seeded steps
  of each arm on the tiny preset, so CI's arm64 job checks that arm64 trains to x64's bits. Its first run with the
  pin (2026-12-13) passed on arm64, with intrinsics on and off. Longer runs and the small preset are compared across
  thread counts and intrinsics only.
  A change to kernel arithmetic changes the golden hashes on purpose.
- **Crystallization is literal, and so is its test.** A crystallized draft's trigger is the exact request text,
  escaped, and its one test was recorded from the run that produced it (`"origin": "observed"`). Such a draft
  doesn't verify until someone adds an authored test, and doesn't activate without an `output_schema`, an authored
  test that expects an error, and `--approve <name>`. Its chain is constant (literal parameters, no inputs), so a
  negative case first means turning a literal into an input. These rules make a person look and sign. They don't
  prove the workflow right: a trivial negative test satisfies them. Phrase patterns use .NET's non-backtracking
  regex engine, which refuses lookarounds, backreferences and large counted repeats.
- **The daemon has no authentication.** It accepts only loopback connections and blocks browsers and DNS rebinding.
  Any local user or process can still use it, so don't run it on a shared machine with powerful workflows active.
- **The primitives are deliberately few.** HTTP GET and POST, files inside the sandbox, JSON, exact math, text and
  cron. There is no shell, no code evaluation and no way to read files outside `--sandbox`.
- **The mining audit came after the build.** The brief asked to align with `DORYN_MINING_REPORT.md`, but none existed
  when bricks 0–5 were built. The 12-repository audit was run afterwards: [`DORYN_MINING_REPORT.md`](DORYN_MINING_REPORT.md).
  It found the core choices sound and lists 13 gaps (B-1 to B-13). All but B-11 are fixed:
  - **B-1:** every write is flushed to the device before its rename. The directory itself is not synced, because
    .NET can't open a directory without native code, so a crash just after a write can still bring back the old file.
  - **B-2:** phrase triggers declare `examples`, and overlaps are refused. Overlap is judged on the examples, not on
    the patterns' whole languages: two patterns that share only requests no example covers are not caught.
  - **B-3:** see "Crystallization" above.
  - **B-4:** actions are versioned and a workflow's execution order is recorded. Only version 1 of each action and
    execution order 1 exist so far, so the machinery has guarded no real upgrade yet. Nothing stops a developer from
    retiring a version an active workflow still names, except that loading that workflow then fails loudly.
  - **B-5:** SPEC §3.5 gives the format's evolution rules, and gate 3 pins a fixture per shipped minor: 1.0 and 1.1.
    The first 1.1 fixture holds request view 0; the registers brick added a second, `format-1.1-view1.dwt`, with
    view 1 (SPEC §3.5, rule 3's exception).
  - **B-6:** dead outputs are judged by reference. A node whose output is read only to be thrown away (for example,
    passed to a parameter that ignores it) still counts as used.
  - **B-7:** the speed budget is relative to a reference workload, and that reference is noisy: one container read it
    anywhere from 0.6 to 3.5 ms. Noise can only raise the budget above the 1 ms contract, never lower it, so a fast
    machine is held to the contract. A slow machine with a noisy reference gets slack, up to 20×.
  - **B-8, B-12, B-13:** the docs' numbers are gated, child-process tests drain both pipes, and an interrupted
    `bricks.sh` cleans up (except after SIGKILL).
  - **B-9:** suggestions are only text in an error message. Nothing ever runs under a suggested name.
  - **B-10:** a repeat's count is a literal. There is no "until" condition and no repeat inside a repeat.

  Still open: B-11 (training). It is pre-registered in [`PATHWAY.md`](PATHWAY.md). Step T1 (the leakage audit and the
  optimizer), T2a's data (`doryn data write|check`), B0 baseline (`doryn baseline`) and scorer, T3's gradients and T4's
  trainer (`doryn train`, `doryn eval`) are built, in gate 6, and so is T2b's matrix tooling (`doryn score`, `select`,
  `exam` and `tools/t2b.sh`). T2a's 20-minute canary set the step budget, and T2b's matrix trained and was examined
  on 2026-12-12: no arm qualified, so nothing ships ([`RESULTS.md`](RESULTS.md); PATHWAY §12 records how it ran).
  Pass 2 (`tools/pass2.sh`) was examined on 2026-12-20, and again no arm qualified. B-11 stays open until a pass
  qualifies.

  A later pass (2026-12-10) read the 17 branches that hold unmerged commits and added B-14 to B-18, all for after T2b
  (§6 of the report). B-17, a first arm64 CI run, is done, and so is B-19, which pins a tiny training run so that arm64
  checks the trainer too. The others are open. Two of the pass's findings are analyses of A2's thought, pre-registered
  in PATHWAY §12 before A2 trained and reported only: they change no training run, selection or exam. B-14's tooling for
  them is built: `doryn probe-a2 --runs DIR` refuses to start until `DIR/exam/report.json` exists, reads only the
  validation split, and writes `DIR/probe/` (a report per A2 seed, the readings, and each seed's k = 6 states and lens
  as raw float32 with an index). It ran once, on 2026-12-12 ([`results/post-t2b/probe/`](results/post-t2b/probe/)): the
  iteration ablation reads "not used" (six iterations differ from one by +8, +2 and −2 of 1,220), patching "not run on
  every seed" (no seed had the 20 eligible pairs it needs), and the thought norm "in scale".

  B-16 is built too, opt-in: `think --plan --schema-mask` decodes with a mask that knows the ActionPlan schema, the 15
  scope-free actions' `name@version` literals and their parameters in declared order, in compact canonical spelling
  (no whitespace outside strings, step ids `a`, `b`, …, a value that isn't a string written as a string only as one
  template naming an earlier step). A byte it forces skips the sampler, and each run of them is fed in one batched pass
  that reads every matrix once and leaves the cache bit for bit as single steps would. Measured on the 1,220 validation
  gold plans by a mirror of the automaton (2026-12-10), it forces 120,701 of their 187,505 bytes (64.4%; median 69.6%
  per plan; 74.4% of the bytes of action plans and 26.0% of replies). Without `--schema-mask` nothing changes by one
  bit, and T2b doesn't use it: the mask changes what a model can write, so a future pass pre-registers it as an arm.
  `doryn eval --mask schema` decodes a held split under it, with forced runs batched or (`--prefill stepped`) one
  byte at a time. Inside a free value (a workflow, an object parameter) it checks syntax as the JSON mask does, so a
  repeated key there gets through the mask and is refused by the parser afterwards: its schema validity is measured.
  Measured on validation for T2b's nine chosen models (2026-12-12, [`results/post-t2b/schema-mask/`](results/post-t2b/schema-mask/)):
  schema validity rises to 0.992–1 and accuracy moves by one example in 10,980 decodes, so the wrong plans were valid
  ones. `doryn eval --plans FILE` keeps every decoded text with its verdict, for counting where plans fail.
  Both B-14 and B-16 were written while T2b trained, on the branch `doryn-post-t2b`, and compiled only after its exam.
  B-18's candidates for the next pass are drafted in [`PATHWAY_NEXT.md`](PATHWAY_NEXT.md): an optimizer reset at A2's
  stage boundaries, compound and conflicting phrasing families, one retry with the validator's hint, the schema mask
  as a decode arm, a relative halting target, and argument registers, read on a fresh test split. Thought rescaling
  is not trained: T2b's thought norm reads "in scale". Over the nine chosen models, 75.8% of failed P plans had the
  right actions and a wrong literal (`results/post-t2b/plans/`). The owner locked the draft's defaults on 2026-12-12,
  and they were entered in PATHWAY §12 the same day: they bind the next pass, which hasn't run. A second entry
  (2026-12-13) adds A2-1 and a post-selection readout of A2's thought; a third (2026-12-13) adds direction
  statistics, a one-iteration disagreement count and false asks beside unsafe acts, reported only. Nine of its
  bricks are built. B-19 pins a training run.
  Weight format 1.1 (2026-12-13; PATHWAY_NEXT §7, item 2) records the request view and τ_r, and the engine stops at
  r_t ≤ τ_r (SPEC §2). A model that uses neither field is still written as 1.0, byte for byte. The relative halting
  target (2026-12-13, item 3) trains the head toward the same r_t ≤ τ_r that stops the engine; `doryn train
  --relative-convergence 0.02` gives a run Pass 2's τ_r. A2-O's optimizer reset (2026-12-13, item 4) zeroes Adam's
  moments and resets its bias corrections at the first step of each of A2's stages 1, 2 and 3; the step after a reset is
  a fresh optimizer's first step on the same weights, bit for bit, and `doryn train --arm A2-O` runs the arm. Argument
  registers (2026-12-13, item 5) are request view 1 (SPEC §6.1a): the engine replaces each quoted value, JSON value,
  number and dotted path in a request by `$N`, and a plan reads one only as `{{ inputs.argN }}`, so the model never
  copies a literal. The chain declares the registers it reads as typed inputs and nothing is converted. `doryn train
  --request-view 1` trains in register form, with gold plans built from the generator's own annotations. Request view
  2 (W2B, 2026-12-23; PATHWAY §12, 2026-12-21; SPEC §6.1a) adds three registers to view 1's: a prose list ("3, 5 and
  7") is one array register, an arithmetic run ("(2 + 3) * 4") one string that `math.eval` reads whole, and a
  separator name after "on", "at", "with" or "using" one string holding its symbol. A list is read only as an array
  parameter's whole value, a request over 200 UTF-8 bytes is refused, and `doryn train --request-view 2` trains in it;
  views 0 and 1 are unchanged, byte for byte, and nothing has been trained in view 2. A2-1
  (2026-12-13) trains A2's curriculum at one core iteration per stage, as Q-B's comparator: `doryn select --matrix
  pass2` chooses it and the exam decodes it, but it is never ranked, adopted or exported. D-retry (2026-12-13, item 7)
  gives a first plan the scorer refused one more turn under the JSON mask, after a hint of at most 120 bytes that
  names the problem without quoting the plan; `doryn eval --retry on`, `select` and the exam report it as Q-E, and
  every report gives `reply_rate_p`, P's replies, beside unsafe acts. Neither changes what §7 or §9 read. The readout
  brick (2026-12-14, Q-I) generalizes `doryn probe-a2`: on runs whose selection is sealed for Pass 2, it probes each
  chosen A2 and A2-O checkpoint at the depth of the stage it was chosen at, K = max(1, 2s), with T2b's two analyses,
  the direction statistics (mean cosine, participation ratio and median step of e and h_1..h_K) and one iteration
  against the shipped decode. At s = 0 the comparisons read "not applicable". It reads validation only, after the exam,
  and decides nothing; T2b's runs are probed as before, byte for byte. The data brick (2026-12-14, item 6) builds Pass
  2's data as PATHWAY §12's entry of that date fixes it: T2b's 16,160 training examples byte for byte, 8,480 more from
  29 new families (25 reversed chains, `conflict-case`, and three K families of two requests in one, a new category),
  and fresh validation and test splits of 2,200 each, drawn from fresh `p2.` pools. `doryn data write|check --pass 2`
  writes or checks `data/generated/pass2/` and `data/pass2/data_manifest.json`, whose gated audit reads zero; `train`,
  `eval` and `baseline` take `--pass 2`, and `score`, `select`, the exam and `probe-a2` take the data the run or the
  matrix names. The unchanged register prototype, run once on Pass 2's train and validation
  ([`results/pass2/registers/`](results/pass2/registers/)), agrees with the C# extractor on every count and view, and
  on every plan but the 86 and 22 `sum-scale*` and `rev-sum-scale*` ones whose summed number equals k. Reports on Pass
  2's data add K, the `form` field, P's chain length and unsafe acts by part; the exam adds a register-form B0, and
  Q-E counts the retries that repeat the refused plan. Nothing has been trained with any of these. Pass 2's driver,
  `tools/pass2.sh` (gate 5, 2026-12-15), checks the data, scores B0 on validation in both views (`baseline
  --request-view 1` is the register-form B0), trains and scores the twelve runs, selects, examines and runs
  `probe-a2`, in that order, skipping or resuming what is done. D-schema (PATHWAY §12, 2026-12-12 and 2026-12-15)
  decides the exam's decode on validation before the test split is read. It runs on build B, a later commit built
  once by `tools/pass2.sh build-dschema`, which refuses unless `Golden.cs` and `KernelProbe.cs` are the same at A and
  B. Build A and build B each decode every chosen model under the JSON mask (`eval --plans`), and `dschema decide`
  requires the two files to be equal byte for byte. It then decodes each model under both masks, paired, on one
  thread, with the machine's pace measured before and after, and writes `dschema/decision.json` once: the schema mask
  only if each of the nine models that may ship meets three bars (accuracy at most 0.5 point lower, validity at
  least 0.99, a median throughput no lower). The driver then stops until the owner's go-ahead, `exam/go.json`,
  names the decision by its SHA-256. The exam runs on build B, refuses another decision or build, and records both
  commits. Under the schema mask, D-retry retries the JSON mask's refused first attempts.
