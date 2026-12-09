# DORYN

DORYN ("son of DORA") is an offline, CPU-only engine written in pure C# (.NET 8). It has no Python, no ONNX Runtime,
no TorchSharp and no NuGet packages in its core. It has two halves:

- **A recurrent-depth language model with continuous thought.** A prelude feeds a core of weight-tied blocks, which
  runs 1 to `MaxThoughtSteps` (24) times, and then a coda. Between `<|bot|>` and `<|eot|>` the core's hidden state is
  fed back without going through the vocabulary. A halting head (p_halt = σ(w·h + b)) or a convergence check decides
  when to stop. `--trace-latent` prints the Logit Lens and p_halt at each step.
- **A neuro-symbolic automation engine.** Requests go through three tiers:
  - **Tier 1:** a deterministic router (p99 about 0.03 ms).
  - **Tier 2:** the model writes a typed JSON ActionPlan, with its output masked by a JSON grammar.
  - **Tier 3:** a successful ad-hoc chain is saved ("crystallized") as a draft workflow.

  Workflows are JSON DAGs built only from 20 registered primitives (http, file, json, math, text, schedule). **No code
  is generated or run at runtime.** A draft becomes verified, then active, only after checks on its schema, cycles,
  permission scopes and deterministic dry runs, and the result is pinned by SHA-256. Active workflows run through
  Tier 1.

> **Read this before anything else: the model's weights are synthetic and untrained.** This project has no training
> brick. The model's mechanics are real and tested: kernels, the recurrent loop, halting, the KV cache, the weight
> format and grammar masking. Its *text* is noise, though, and so are its Tier 2 plans. Tier 1 and the whole workflow
> engine do not need the model and work fully.

`SPEC.md` is the contract. It holds the directory tree, the architecture, the `.dwt` binary weight format (§3), the
workflow schema (§4) and the gates (§6). `CLAUDE.md` gives the working rules.

## Quickstart

You need the .NET 8 SDK (`apt install dotnet-sdk-8.0` on Ubuntu). Run every command below from `doryn/`. The
outputs shown are real.

```sh
./bricks.sh 5                                  # gates 0–5, about 1 minute; stops at the first red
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

`./bricks.sh 5` runs gates 0–5 in order. Plain `./bricks.sh` adds gate 6, the self-test (about 13 minutes), which
plants 47 known bugs, one at a time, each in a scratch copy. Each bug must turn its own gate red, and an unmutated control copy must stay green.

| gate | brick | proves | planted bugs |
|---|---|---|---|
| 0 | scaffold | builds with warnings as errors; the core references only the .NET runtime; every test belongs to one brick | 2 |
| 1 | tensor | MatMul (F32, Q8_0), RMSNorm, RoPE, SwiGLU, softmax and causal attention match double-precision references; the SIMD path equals a scalar emulation of the same lane order bit for bit; golden hashes match with hardware intrinsics on or off; no allocation in the hot path; the arena is zeroed on exit | 7 |
| 2 | model | the model matches a scalar reference; causality; the KV cache equals recomputation; every halting reason; tracing changes nothing; no state survives a request; the JSON grammar mask; a golden generation hash | 9 |
| 3 | weights | write/read round trip bit for bit; every corrupted byte refused (CRC-32C over the header, the table and each tensor); version, size, shape and name rules; a memory-mapped model equals the in-memory one | 6 |
| 4 | automation | schema subset, cycles, least-privilege scopes, templates, path and host guards at run time, cron, exact math, dry-run determinism, promotion and tamper refusal, Tier 1 p99 under 1 ms | 15 |
| 5 | cli | usage errors exit 2; the weights lifecycle; `think --trace-latent`; the workflow lifecycle; offline by default; bench JSON; the daemon's Host, Origin, content-type and size guards, reload, schedules, a real loopback round trip and a real process | 8 |

CI (`.github/workflows/doryn.yml`) runs gates 0–5 on x64 and arm64, plus the self-test, on PRs into `main`, on
pushes to `main` and on manual runs.

## Benchmark (`doryn bench --preset small`)

Measured on 2026-12-09 on a 4-core Intel Xeon at 2.10 GHz (cloud VM). Caches: L1d 48 KB, L2 2 MB, L3 260 MB. One
thread, Q8_0, medians of 5 repeats, 32 decoded tokens. **These are speed figures only.** Accuracy is `null`, because
the weights are untrained and no evaluation set ships.

| T (MaxThoughtSteps) | one thought (ms) | marginal ms per step | TTFT (ms) | decode tokens/s | with depth T on every token: TTFT (ms) | with depth T: tokens/s |
|---|---|---|---|---|---|---|
| 1 | 0.97 | – | 57.7 | 950 | 63.1 | 919 |
| 4 | 2.52 | 0.52 | 60.4 | 929 | 153.3 | 368 |
| 8 | 4.54 | 0.51 | 63.5 | 946 | 253.9 | 225 |
| 16 | 7.61 | 0.44 | 70.9 | 910 | 521.3 | 111 |
| 24 | 12.05 | 0.48 | 73.9 | 992 | 828.1 | 73 |

- **Thinking is cheap when it happens only at `<|bot|>`.** Each latent step costs about 0.5 ms. Ordinary positions
  run the core once, so decode speed does not depend on T. If every token iterates the core T times (the Huginn
  style), throughput falls roughly as 1/T.
- **Cache footprint.** Each latent step re-reads 3.5 MB of core and adapter weights. That is too big for this L2
  (2 MB) but fits in L3. The `tiny` preset re-reads 0.12 MB per step and fits in L2. The KV cache costs 8 KB per
  position. The request arena is 1.0 MB, and it is rented once and zeroed on exit.
- **Memory.** Peak working set is 89 MB for the whole process, including the runtime. The managed heap is 15.7 MB.
  Over all timed runs, 4.6 MB was allocated.
- **Tier 1 routing:** p50 0.003 ms, p99 0.033 ms and max 0.32 ms over 4,000 requests.

Your numbers will differ. `bench.json` records the machine it ran on.

## Limitations

- **Untrained weights.** There is no training code, so the model can't learn anything here, and Tier 2 can't produce
  useful plans. With weights loaded, `doryn run` will usually refuse the plan. The grammar mask guarantees
  syntactically valid JSON, not a valid ActionPlan, and the plan is checked against `action-plan.schema.json`
  afterwards. A trained `.dwt` would load unchanged, if one existed (header flag bit 0 marks trained weights). Any
  accuracy figure would also need a held-out evaluation set, and none exists yet.
- **Small model, byte tokenizer.** The vocabulary is 264 tokens: 256 bytes plus 8 special tokens. Context is 256
  bytes (`tiny`) or 1,024 bytes (`small`). Each request runs on one thread; for determinism there is no parallel
  reduction.
- **Determinism is checked on x64 only so far.** The same weights, seed and inputs give bit-identical results, with
  SIMD on or off. The golden hashes were pinned on x64. The CI job on arm64 checks the same hashes, but it has not
  run yet. A change to kernel arithmetic changes the golden hashes on purpose.
- **Crystallization is literal.** A crystallized draft's trigger is the exact request text, escaped. It does not
  generalize over arguments; a human edits the pattern before promotion. Phrase patterns use .NET's non-backtracking
  regex engine, which refuses lookarounds, backreferences and large counted repeats.
- **The daemon has no authentication.** It accepts only loopback connections and blocks browsers and DNS rebinding.
  Any local user or process can still use it, so don't run it on a shared machine with powerful workflows active.
- **The primitives are deliberately few.** HTTP GET and POST, files inside the sandbox, JSON, exact math, text and
  cron. There is no shell, no code evaluation and no way to read files outside `--sandbox`.
- **The mining audit came after the build.** The brief asked to align with `DORYN_MINING_REPORT.md`, but none existed
  when bricks 0–5 were built. The 12-repository audit was run afterwards: [`DORYN_MINING_REPORT.md`](DORYN_MINING_REPORT.md).
  It found the core choices sound and lists 13 gaps (B-1 to B-13). The main ones:
  - **B-1:** writers rename without fsync.
  - **B-2:** overlapping phrase triggers can shadow each other silently.
  - **B-3:** a crystallized workflow's only test is its own observed output.
  - **B-7:** gates 4 and 5 assert an absolute time budget.
  - **B-8:** the numbers in these docs aren't gated.
