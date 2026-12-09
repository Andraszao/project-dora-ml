# DORYN specification (v1)

DORYN ("son of DORA") is a stateless, offline-first, CPU-resident small language model and neuro-symbolic
automation engine in pure C# (.NET 8). This file holds the three contracts fixed **before** any production code:
the directory tree (§1), the binary weight format (§3) and the declarative workflow schema (§4). §2 is the model
architecture they serve, §5 the determinism and statelessness contracts, §6 the gates.

No `DORYN_MINING_REPORT.md` existed when this was written (searched the whole container on 2026-12-09). The
design inherits from DORA instead: `dora-bio/` (pure C#, no NuGet in the core, brick gates, planted-bug
self-test) and n8n's node/edge workflow graphs. The 12-repository audit was run after bricks 0–5 were built. Its
report, `DORYN_MINING_REPORT.md`, checks these contracts against what the owner's other projects learned and lists
the gaps as backlog items B-1 to B-13.

---

## 1. Directory tree

```
doryn/
  SPEC.md                       this file: the contracts
  CLAUDE.md                     rules for AI sessions (brick discipline, what not to regress)
  README.md                     what works, what doesn't, quickstart
  DORYN_MINING_REPORT.md        audit of the owner's 12 repositories: reusable assets, pitfalls, backlog B-1..B-13
  Directory.Build.props         net8.0, C# 12, nullable, warnings as errors, deterministic builds
  Doryn.sln                     core + tests + CLI
  bricks.sh                     ordered gates; --self-test plants every bug in MUTATIONS, one per scratch copy
  .gdignore                     keeps the v1 Godot project at the repo root from importing this folder
  schemas/
    workflow.schema.json        §4: declarative workflow DAG (the promotion gate validates against THIS file)
    action-plan.schema.json     §4.6: Tier 2's typed output
  src/Doryn.Core/               ALL engine code. net8.0, no NuGet, no native code
    Tensors/                    Brick 1
      ScratchArena.cs           per-request bump allocator over one ArrayPool<float> rental; zeroed on exit
      TensorSpan.cs             shape-carrying view over Span<float> (ref struct)
      Lanes.cs                  fixed 8-lane SIMD (Vector256<float>) and the fixed horizontal-sum order
      DetMath.cs                Exp, Sigmoid, SiLU, Sin, Cos, Log from IEEE + - * / only (bit-reproducible)
      Q8_0.cs                   block quantization: 32 int8 + one f32 scale per block
      Kernels.*.cs              MatMul (F32, Q8_0), RMSNorm, RoPE, SwiGLU, Softmax, CausalAttention
      Reference.cs              scalar double-precision references (the tolerance gates read these)
    Model/                      Brick 2
      ModelConfig.cs            dimensions, layer counts, MaxThoughtSteps, halting thresholds, presets
      WeightMatrix.cs           F32 | Q8_0 matrix, immutable
      ModelWeights.cs           every tensor of §3.4, immutable after construction; seeded synthetic init
      TransformerBlock.cs       pre-norm block: RMSNorm → RoPE causal attention → + ; RMSNorm → SwiGLU → +
      KvCache.cs                per-request, inside the arena; core layers keep ONE slot per position
      RecurrentModel.cs         prelude → latent loop → coda for one position
      LatentLoop.cs             adapter, state norm, halting head, convergence delta, HaltReason
      LatentTrace.cs            --trace-latent: Logit Lens top-k, p_halt, delta per step
      ByteTokenizer.cs          256 byte ids + 8 special ids
      JsonGrammar.cs            incremental JSON pushdown automaton → per-token masks
      Sampler.cs                greedy / seeded temperature + top-k (SplitMix64)
      Generator.cs              one request: prompt → thought → decode (optionally JSON-constrained)
    Weights/                    Brick 3
      Crc32C.cs                 CRC-32C (Castagnoli) over BitOperations.Crc32C
      WeightFileFormat.cs       header + tensor table layout (§3), canonical tensor list
      WeightFileWriter.cs       writes §3 files
      WeightFileReader.cs       strict validation + memory-mapped, zero-copy tensor views
    IO/AtomicFile.cs            Brick 3: the only file writer (temp file, flush to disk, rename; §5)
    Automation/                 Brick 4
      Json/MiniJsonSchema.cs    the JSON Schema subset the schemas use; unknown keywords are refused
      Json/JsonValues.cs        deterministic JSON helpers (value equality, exact decimals)
      Actions/                  IAtomicAction, ActionRegistry, permission-guarded ActionContext (sandboxed files,
                                host-allowlisted HTTP, clock; fixture versions for dry runs), Cron, 20 primitives
      Workflows/                WorkflowDefinition, Templates, WorkflowValidator (schema, graph, scopes),
                                WorkflowExecutor + DryRunner, Promotion (WorkflowStore, PromotionGate),
                                TriggerOverlap (phrase examples another pattern accepts)
      Routing/                  DeterministicRouter (Tier 1), ExactMath
      Planning/                 ActionPlan, LatentPlanner (Tier 2), AdHocChain, Crystallizer (Tier 3)
      Orchestrator.cs           one request through Tier 1 → 2 → 3
    Bench/                      Brick 5: BenchmarkRunner (Footprint, scaling runs), MachineProbe (sysfs caches,
                                MemoryProbe)
  tools/Doryn.Cli/              Brick 5: the `doryn` CLI (Args, Runtime, *Commands) and the loopback Daemon
  tests/Doryn.Core.Tests/       xunit; every test class carries exactly one Brick trait
  workflows/                    draft/ verified/ active/ (examples ship in draft/)
```

## 2. Model architecture

Recurrent depth (Geiping et al. 2025, "Huginn") with continuous thought in the sense of Coconut (Hao et al. 2024):
the latent state fed back between iterations never passes through the vocabulary.

```
token ─► Embed ─► Prelude (P blocks) ─► e
                                         │
         h₀ = e                          │  (e is re-injected every step)
         for t = 1..T:                   ▼
             u   = Adapter([h_{t-1} ; e])          W_adapt : [d, 2d]
             h_t = StateNorm(Core(u))              Core = C weight-tied blocks, the SAME weights every t
             p_halt = σ(w_h · h_t + b_h)           halting head
             δ_t = ‖h_t − h_{t-1}‖₂                convergence delta
             halt if t ≥ MinSteps and (p_halt ≥ τ_p or δ_t ≤ τ_δ), or t = T_max
         ─► Coda (K blocks) ─► FinalNorm ─► Embedᵀ (tied head) ─► logits
```

- **Thought mode.** A position whose token is `<|bot|>` runs the loop adaptively, `1..MaxThoughtSteps` (default 24).
  Every other position runs `TokenSteps` iterations (default 1). The prompt template ends in `<|bot|>`; the
  model may also emit `<|bot|>` while decoding. When the loop halts the engine forces `<|eot|>` as the next token.
- **No KV growth with depth.** Core layers keep one K/V slot per position. Each iteration at position p overwrites
  slot p; earlier positions are seen at their final iteration. The cache is O(positions × layers), never
  O(positions × layers × T).
- **Halting reasons:** `HaltHead` (p_halt ≥ τ_p), `Converged` (δ_t ≤ τ_δ), `MaxSteps`, `TokenSteps` (not a thought position).
- **`--trace-latent`:** at every step t, the Logit Lens projects `FinalNorm(h_t)·Embedᵀ` (skipping the coda) and
  records the top-k tokens, p_halt and δ_t. Tracing is a pure observer: outputs are bit-identical with it on or off.
- **Constrained decoding:** in plan mode the engine forces `<|plan|>`, then masks every token the incremental
  JSON automaton would reject, and stops when the value closes. The result is then checked against
  `action-plan.schema.json`.
- **Tokenizer (v1):** byte-level. Ids 0–255 are bytes; 256 `<|pad|>`, 257 `<|bos|>`, 258 `<|eos|>`, 259 `<|bot|>`,
  260 `<|eot|>`, 261 `<|user|>`, 262 `<|assistant|>`, 263 `<|plan|>`. Vocabulary 264.
- **Block:** pre-norm LLaMA-style. RMSNorm → Q,K,V (grouped-query) → RoPE (interleaved pairs) → causal softmax
  attention → W_o → residual; RMSNorm → SwiGLU (W₁ gate, W₃ up, W₂ down) → residual.

Presets (`ModelConfig`):

| preset | d | heads / kv | head dim | ffn | prelude / core / coda | params | Q8_0 bytes | core + adapter (re-read every step) |
|---|---|---|---|---|---|---|---|---|
| `tiny` | 64 | 2 / 1 | 32 | 192 | 1 / 2 / 1 | 222,401 | 0.30 MB file | 0.12 MB (fits L2) |
| `small` | 256 | 4 / 2 | 64 | 704 | 2 / 4 / 2 | 6,101,761 | 7.1 MB file | 3.5 MB (L3; L2 on few CPUs) |

(Measured by `doryn init-weights` and `doryn info`. In F32 the same files are 0.89 MB and 24.4 MB, and the per-step
set grows to 0.43 MB and 12.3 MB.)

Embedding, norms and the halting head stay F32. Every other matrix is F32 or Q8_0 (one dtype per file).

## 3. Binary weight format `.dwt` (format 1.0)

Little-endian throughout. Big-endian hosts are refused. Every byte of a valid file is covered by a checksum or a
must-be-zero rule, so any single corrupted byte is detected (the gate flips bytes to prove it).

### 3.1 Layout

```
[ header: 256 bytes ][ tensor table: 64 bytes × tensor_count ][ zero padding to 64 ]
[ tensor 0 payload ][ zero padding to 64 ] … [ tensor N-1 payload ][ zero padding to 64 ]   = file_size
```

### 3.2 Header (256 bytes)

| offset | size | type | field | rule |
|---|---|---|---|---|
| 0 | 8 | u8[8] | magic | `44 4F 52 59 4E 57 54 00` ("DORYNWT\0") |
| 8 | 2 | u16 | format_major | must equal 1 |
| 10 | 2 | u16 | format_minor | must be ≤ 0 (the reader's minor) |
| 12 | 4 | u32 | header_size | must equal 256 |
| 16 | 8 | u64 | file_size | must equal the file's length |
| 24 | 4 | u32 | flags | bit 0 `trained` (0 = synthetic init); other bits must be 0 |
| 28 | 4 | u32 | tensor_count | must equal the canonical count for the config |
| 32 | 8 | u64 | table_offset | must equal 256 |
| 40 | 8 | u64 | data_offset | = round64(256 + 64 × tensor_count) |
| 48 | 4 | u32 | table_crc32c | CRC-32C of the tensor table bytes |
| 52 | 4 | u32 | weight_dtype | 0 = F32, 1 = Q8_0 (the dtype of every matrix; vectors are F32) |
| 56 | 4 | u32 | vocab_size | must equal the tokenizer's (264 for tokenizer 1) |
| 60 | 4 | u32 | d_model | multiple of 32 |
| 64 | 4 | u32 | n_heads | n_heads × head_dim = d_model |
| 68 | 4 | u32 | n_kv_heads | divides n_heads |
| 72 | 4 | u32 | head_dim | even |
| 76 | 4 | u32 | ffn_dim | multiple of 32 |
| 80 | 4 | u32 | prelude_layers | ≥ 1 |
| 84 | 4 | u32 | core_layers | ≥ 1 |
| 88 | 4 | u32 | coda_layers | ≥ 1 |
| 92 | 4 | u32 | max_seq_len | 16 … 65536 |
| 96 | 4 | u32 | max_thought_steps | 1 … 256 (the default for requests) |
| 100 | 4 | u32 | token_steps | 1 … max_thought_steps |
| 104 | 4 | f32 | rms_eps | > 0 |
| 108 | 4 | f32 | rope_theta | > 1 |
| 112 | 4 | f32 | halt_threshold | (0, 1] |
| 116 | 4 | f32 | convergence_epsilon | ≥ 0 |
| 120 | 4 | u32 | tokenizer_kind | 1 = byte-level v1 |
| 124 | 4 | u32 | min_thought_steps | 1 … max_thought_steps |
| 128 | 64 | u8[64] | provenance | UTF-8, zero-padded (e.g. `synthetic seed=1`); bytes after the first 0 must be 0 |
| 192 | 60 | u8[60] | reserved | must be 0 |
| 252 | 4 | u32 | header_crc32c | CRC-32C of bytes 0–251 |

### 3.3 Tensor table entry (64 bytes)

| offset | size | type | field | rule |
|---|---|---|---|---|
| 0 | 40 | u8[40] | name | UTF-8, zero-padded; must equal the canonical name at this index |
| 40 | 1 | u8 | dtype | 0 = F32, 1 = Q8_0 |
| 41 | 1 | u8 | rank | 1 or 2 |
| 42 | 2 | u16 | reserved | 0 |
| 44 | 4 | u32 | rows | = dim 0 |
| 48 | 4 | u32 | cols | = dim 1 (1 for rank 1) |
| 52 | 4 | u32 | payload_crc32c | CRC-32C of the payload bytes |
| 56 | 8 | u64 | offset | absolute; 64-aligned; = previous payload end rounded up to 64 (data_offset for the first) |

Payload length: F32 = 4·rows·cols. Q8_0 = rows·cols int8 quants (row-major), then rows·cols/32 f32 scales
(row-major); cols must be a multiple of 32. Block j of row r covers columns 32j…32j+31 and dequantizes as
`scale[r, j] × q[r, 32j + i]`. Quantization: `scale = max|w| / 127`, `q = clamp(round_half_away(w / scale), −127, 127)`;
an all-zero block has scale 0.

CRC-32C: Castagnoli, reflected polynomial `0x82F63B78`, init `0xFFFFFFFF`, final xor `0xFFFFFFFF`
(check value `"123456789"` → `0xE3069283`).

### 3.4 Canonical tensors, in file order

```
embed                         F32   [vocab, d]          token embedding; also the tied LM head
prelude.{i}.attn_norm         F32   [d]                 i = 0 … prelude_layers-1, each block in this order:
prelude.{i}.wq                W     [heads·hd, d]
prelude.{i}.wk                W     [kv_heads·hd, d]
prelude.{i}.wv                W     [kv_heads·hd, d]
prelude.{i}.wo                W     [d, heads·hd]
prelude.{i}.ffn_norm          F32   [d]
prelude.{i}.w1                W     [ffn, d]            SwiGLU gate
prelude.{i}.w3                W     [ffn, d]            SwiGLU up
prelude.{i}.w2                W     [d, ffn]            SwiGLU down
core.adapter                  W     [d, 2d]             input = [h_{t-1} ; e]
core.{i}.*                    as a block                i = 0 … core_layers-1
core.state_norm               F32   [d]
halt.w                        F32   [d]
halt.b                        F32   [1]
coda.{i}.*                    as a block                i = 0 … coda_layers-1
final_norm                    F32   [d]
```

`W` is the header's weight_dtype. A missing, extra, reordered or mis-shaped tensor is refused. The reader maps
the file once (`MemoryMappedFile`, read-only) and serves Q8_0 and F32 payloads as zero-copy spans; the mapping
is shared and immutable across requests.

## 4. Declarative workflows (`schemas/workflow.schema.json`)

A workflow is a JSON DAG of registered `IAtomicAction` primitives, shaped after n8n's nodes and connections but
with explicit edges and no code nodes. DORYN never generates or executes C# at runtime.

### 4.1 Example

```json
{
  "schema_version": 1,
  "id": "count-words",
  "name": "Count the words in a file",
  "trigger": { "type": "phrase", "pattern": "count words in (?<path>[A-Za-z0-9_./-]+)",
               "examples": [ "count words in notes/a.txt" ] },
  "inputs": { "path": { "type": "string", "required": true } },
  "permissions": { "scopes": ["file.read"], "file_roots": ["notes/"] },
  "nodes": [
    { "id": "read",  "action": "file.read",       "params": { "path": "{{ inputs.path }}" } },
    { "id": "count", "action": "text.word_count", "params": { "text": "{{ nodes.read.output.content }}" } }
  ],
  "edges": [ { "from": "read", "to": "count" } ],
  "output": { "file": "{{ inputs.path }}", "words": "{{ nodes.count.output.count }}" },
  "output_schema": { "type": "object", "required": ["file", "words"],
                     "properties": { "words": { "type": "integer", "minimum": 0 } } },
  "tests": [
    { "name": "two words",
      "inputs": { "path": "notes/a.txt" },
      "fixtures": { "files": { "notes/a.txt": "hello world" } },
      "expect": { "output": { "file": "notes/a.txt", "words": 2 } } }
  ],
  "provenance": { "author": "human" }
}
```

### 4.2 Fields

| field | required | meaning |
|---|---|---|
| `schema_version` | yes | `1` |
| `id` | yes | `^[a-z][a-z0-9-]{1,62}$`; the file name in every stage directory |
| `name`, `description` | name | human text |
| `trigger` | yes | `{"type":"phrase","pattern":<.NET regex, named groups → inputs>,"examples":[1–32 requests]}`, `{"type":"schedule","cron":<5 fields, UTC>}` or `{"type":"manual"}` |
| `inputs` | no | name → `{type, required?, default?, description?}` |
| `permissions` | yes | `scopes` ⊆ `http.read http.write file.read file.write schedule`; `http_hosts` (exact hosts); `file_roots` (relative prefixes) |
| `nodes` | yes | 1–64 × `{id, action, params?, description?}`; `action` is `<family>.<verb>`, families `http file json math text schedule` |
| `edges` | yes | `{from, to}` node ids; the graph must be acyclic |
| `output` | yes | any JSON; strings may hold templates |
| `output_schema` | no (yes to activate a workflow not authored by `human`) | the output contract: a schema in MiniJsonSchema's subset with a root `type`, without `$ref`/`$defs`; every run's output, live or dry, must satisfy it or the run fails |
| `tests` | yes (≥ 1) | dry-run cases: `inputs`, `fixtures` (`files`, `http`, `now`), `expect` (`output` or `error`), `origin` (`authored`, the default, or `observed`: recorded from the run it checks) |
| `provenance` | no | `{author: human|doryn, created?, source?}`; a missing author counts as not human |

**Phrase triggers** must match the **whole** trimmed request (the pattern is wrapped as `^(?:…)\z`), and compile with
.NET's non-backtracking engine, so matching time is linear in the request's length whatever the pattern says.
Constructs that engine lacks (lookarounds, backreferences) and patterns whose automaton would exceed its size limit
(large counted repeats such as `.{1,200}`) are refused at validation. Named groups fill inputs, parsed to the input's
type (`string`, `integer`, `number`, `boolean`); a captured value that doesn't parse makes the route invalid. Each of
the trigger's **examples** must reach its own workflow as Tier 1 would see it: trimmed, not starting with `/` or `{`,
matched by the pattern, and with every group it fills parsing as its input's type. No other active workflow's
pattern may accept one of them (§4.5): this is how DORYN keeps one trigger from silently shadowing another. It is
judged on the examples, not on the patterns' whole languages.
**Schedule triggers** follow Vixie cron: `*`, numbers, lists, ranges and steps; day-of-week 0 and 7 are Sunday; when
both day fields are restricted (neither starts with `*`) a day matching either fires, otherwise both must match. A
schedule that can never fire (`0 0 30 2 *`) is refused.

### 4.3 Templates (data, not code)

`{{ inputs.<name><path> }}` and `{{ nodes.<id>.output<path> }}`, path = `.field` and `[index]` segments. A string that is
exactly one template takes the referenced JSON value with its type; a template inside a longer string is
interpolated (strings raw, everything else as compact JSON). There are no functions, operators or escapes.
A node may only reference inputs it declares and nodes that are its **ancestors** along `edges`.

### 4.4 Validation (the promotion gate runs all four; the executor re-checks scopes at run time)

1. **Schema:** the document validates against `schemas/workflow.schema.json` (a strict subset of JSON Schema 2020-12;
   a schema keyword the validator doesn't implement is an error, so the schema can't silently promise more than
   is checked).
2. **Graph:** unique node ids; edges name existing nodes; no self-edges or duplicate edges; **no cycles** (the error
   names one cycle); every action registered; params match the action's declared parameters (required present,
   unknown refused, literal types checked, an interpolated string only where a string is wanted); every template
   parses and resolves (declared input, ancestor node; the output may read any node); input defaults match their
   type; the trigger compiles and can fill every required input without a default; every phrase example reaches its
   own workflow and none is listed twice; test inputs are declared; an `output_schema` parses as a contract.
3. **Static permission scopes:** the union of the actions' scopes ⊆ `permissions.scopes`, and nothing more is declared
   (least privilege: an unused scope, `file_roots` without a file action, or `http_hosts` without an http action is
   refused); literal file paths lie under a `file_roots` prefix with no `.`/`..`/empty segments; literal URLs are
   http(s), without credentials, on a host in `http_hosts`; a schedule trigger needs the `schedule` scope. Paths and
   URLs built from templates are checked by the same rules at run time, where every file and HTTP call goes through
   the permission guard.
4. **Dry run:** each test runs twice in a sealed context (in-memory files from `fixtures.files`, HTTP answered only
   from `fixtures.http`, the clock fixed at `fixtures.now`); both runs must match `expect` and each other. At least
   one test must be authored: a workflow whose every test is `"origin": "observed"` fails this stage, because a
   recorded output proves only that the chain reproduces.

**Policy (activation and load).** A workflow whose author is not `human` (DORYN's, or one that doesn't say) needs
an `output_schema`, at least one authored test that expects an error (a negative or boundary case), and a named
human approval. These rules make a person look at the workflow and sign for it; a trivial negative test satisfies
them, so they don't prove the workflow right.

### 4.5 Promotion: `draft/ → verified/ → active/`

- `verify <id>`: runs 4.4 on `draft/<id>.json`. On pass, copies it to `verified/<id>.json` with
  `verified/<id>.verification.json` = `{id, sha256, verified_at, checks, tests}`. On fail, nothing moves; the report
  names every failing check.
- `activate <id> [--approve <name>]`: refuses unless the verified file's SHA-256 equals its record (no edit after
  verification), runs 4.4 again (the registry may have changed), and refuses unless the policy above is met and no
  phrase example of this workflow or of any other active one is accepted by the other's pattern. Re-activating an id
  replaces its earlier version, which isn't counted as an overlap. Writes `active/<id>.json` +
  `active/<id>.activation.json` = `{id, sha256, activated_at, approved_by, author, scopes}`.
- At start-up and on `/v1/reload` the runtime loads only active workflows whose hash matches their activation record,
  that still pass stages 1–3 and the policy (with `approved_by` from the record), and whose phrase examples no other
  loaded workflow accepts; both members of an overlapping pair are refused and reported. Active phrase triggers
  become Tier 1 routes. The hashes catch edits and stale copies; they are not a defence against someone who can
  rewrite the records as well.
- Every stage file and record is written through `AtomicFile` (§5).

### 4.5a Tier 1: the deterministic router

Rules, in order; the first that applies decides, and nothing runs until the orchestrator acts on the decision:

1. `/help`, `/math <expr>`, `/action <name> {params}`, `/run <workflow> {inputs}`.
2. A raw JSON request: `{"action": <name>, "params": {…}}` or `{"workflow": <id>, "inputs": {…}}`.
3. Active phrase triggers, in ordinal order of workflow id. Loading refuses overlaps that examples witness, so the
   order only matters for requests no example covers, and even then it resolves the same way every time.
4. Arithmetic in plain words (`what is 2 + 2?`, `calculate max(3, 7) ^ 2`, `12 * 12 =`), evaluated by ExactMath on
   `decimal`: exact for terminating decimals (0.1 + 0.2 = 0.3), 28 significant digits otherwise, integer exponents,
   `round` half away from zero.

Ad-hoc action calls (rules 1–2) are limited to scope-free actions; anything that touches files, the network or a
schedule must be a promoted workflow. A rule that applies to a malformed request (unknown workflow, bad JSON) answers
with an error instead of falling through to Tier 2. Requests over 4096 characters skip Tier 1. The gate measures
routing p99 under 1 ms over a mixed set of requests.

### 4.6 Tier 2 output: `schemas/action-plan.schema.json`

```json
{ "kind": "reply",    "text": "…" }
{ "kind": "actions",  "steps": [ { "id": "a", "action": "math.eval", "params": { "expr": "2+2" } } ] }
{ "kind": "workflow", "workflow": { … a §4 document … } }
```

`actions` runs immediately as an ad-hoc chain (step i → i+1) through the same validator and executor, limited to
scope-free actions (json, math, text, pure schedule). `workflow` is written to `draft/` and never runs until promoted;
a proposal whose `provenance.author` is `human` is refused, since the policy trusts that field.
Tier 3 (crystallization) can also turn a successful `actions` run into a draft authored by `doryn`: trigger = the
exact request (also its one example), and one dry-run test recorded from the observed run, marked
`"origin": "observed"`. Such a draft doesn't verify until someone adds an authored test. Its chain is constant
(literal parameters, no inputs), so a negative case first needs a literal turned into an input.

## 5. Contracts

**Determinism.** Every kernel reduces in a fixed order over a fixed 8-lane width (`Vector256<float>`, emulated in
software where the CPU lacks it), multiplies and adds unfused, and uses `DetMath` instead of `MathF.Exp/Sin/Cos`
(those call the platform's libm). Parallel loops only split independent output rows. So a fixed seed gives
bit-identical results on any machine, thread count, and with hardware intrinsics on or off. The gates pin
golden hashes and rerun with `DOTNET_EnableHWIntrinsic=0`; CI repeats them on arm64.
`System.Numerics.Tensors` (a NuGet package on .NET 8) is not used: its reductions depend on the host's vector width.

**Statelessness.** The engine holds only immutable weights and tables. Each request rents one `ScratchArena`
(sized up front from the config and request limits), keeps every activation and the KV cache in it, and zeroes
and returns it on exit, success or failure. Nothing a request computes is visible to the next one. In poison mode
the arena fills fresh memory with NaN, so a kernel that reads before it writes turns the output NaN.

**Zero allocation.** After the first step, one model step allocates no managed memory (gated).

**Durable writes.** `Doryn.IO.AtomicFile` is the only code in `src/` and `tools/` that writes a file (gate 0 greps for
any other). It writes a new temporary file beside the target (opened create-new), flushes it through the OS cache to
the device, renames it over the target, and deletes it if anything fails. After a crash the target is the complete
old or the complete new file, never a torn one. The directory isn't fsynced (that needs native code), so a crash
just after a write can still bring back the old file.

## 6. Gates (`./bricks.sh`)

| # | brick | gate |
|---|---|---|
| 0 | scaffold | solution builds with warnings as errors; every file write in `src/` and `tools/` goes through `AtomicFile`; every `MUTATIONS` entry is well formed and its text occurs exactly once, so each planted bug can be planted; the planted-bug counts, gate list and ranges in the docs match bricks.sh, and the figures the code defines match the code; an interrupted self-test leaves no scratch files; every test class has exactly one brick trait; the core references only the runtime |
| 1 | tensor | `Brick=1-tensor`: kernels vs double references within tolerance; SIMD = lane-order emulation bit for bit; golden hashes, also with `DOTNET_EnableHWIntrinsic=0`; zero allocation; arena reset and poison |
| 2 | model | `Brick=2-model`: model vs scalar reference; causality; cache = recompute; halting reasons; trace changes nothing; stateless; zero-allocation step; JSON mask; golden generation hash, also without intrinsics |
| 3 | weights | `Brick=3-weights`: round trip bit for bit; every corrupted byte refused; version, size, shape and name rules; mapped model = in-memory model; `AtomicFile` flushes to disk before the rename and cleans up after a failed write |
| 4 | automation | `Brick=4-automation`: schema subset, cycles, scopes, templates, dry runs, promotion harness; phrase examples and overlap refusal at activation and load; output contracts; the policy for workflows not authored by `human`; Tier 1 under 1 ms p99 |
| 5 | cli | `Brick=5-cli`: usage errors exit 2; init-weights → info → verify, corrupted file refused; think --trace-latent (one lens row per latent step, deterministic); selfcheck; workflow validate/verify/activate/run and a tampered active copy refused; offline by default; bench JSON (null accuracy with its reason); daemon guards (Host, Origin, content type, size), reload (which refuses overlapping triggers), schedules, a real loopback round trip and a real process whose stderr is drained (a child that floods it still finishes) |
| 6 | self-test | 64 planted bugs over gates 0–5, each in its own scratch copy, must each turn their own gate red; a control copy must stay green |

## 7. CLI, daemon and benchmarks (brick 5)

`doryn help` lists every command. Machine-facing output is JSON; exit codes are 0 (done), 1 (the operation failed:
a refused workflow, a failed run, a corrupt file) and 2 (a usage mistake, with the reason on stderr).

- **Offline first.** Live runs read and write only inside `--sandbox` (default `./sandbox`, created on first write),
  and the network is off unless `--allow-network` is given; even then each workflow reaches only its declared
  `http_hosts`, with no redirects, a 15 s timeout and a 1 MB response cap.
- **Daemon.** `doryn serve` listens on `127.0.0.1` only. `GET /v1/health`; `POST /v1/route`, `/v1/handle`
  (`{"request": …}`), `/v1/think` (`{"prompt", "max_new_tokens" ≤ 512, "max_thought_steps", "plan", "trace_latent"}`),
  `/v1/reload`. It refuses a Host header that isn't its own loopback address (DNS rebinding), any request with an
  `Origin` header (browsers), POSTs that aren't `application/json`, and bodies over 64 KB. Requests share nothing but the
  loaded weights and the active set, which `/v1/reload` swaps atomically. Schedule-triggered active workflows run at
  their cron times (UTC) unless `--no-schedules`. There is no authentication: anything that can open a loopback
  connection as any local user can drive it.
- **Bench.** `doryn bench` writes one JSON report: the machine (OS, arch, cores, vector hardware, cache sizes from
  Linux sysfs; empty elsewhere, never guessed), the model, the footprint (bytes re-read per latent step, per position,
  KV per position, arena), and for each T in `--steps` (default 1, 4, 8, 16, 24) with exactly T latent steps:
  thought time and marginal cost per step, time to first token, decode tokens/s, and the same with per-token depth T;
  Tier 1 routing p50/p99/max; peak working set and managed heap. Accuracy is `null` with a reason: the weights are
  synthetic and untrained, and no evaluation set ships, so any accuracy figure would be invented.
