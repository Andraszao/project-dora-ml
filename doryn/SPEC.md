# DORYN specification (v1)

DORYN ("son of DORA") is a stateless, offline-first, CPU-resident small language model and neuro-symbolic
automation engine in pure C# (.NET 8). This file holds the three contracts fixed **before** any production code:
the directory tree (§1), the binary weight format (§3) and the declarative workflow schema (§4). §2 is the model
architecture they serve, §5 the determinism and statelessness contracts, §6 the gates.

No `DORYN_MINING_REPORT.md` existed when this was written (searched the whole container on 2026-12-09). The
design inherits from DORA instead: `dora-bio/` (pure C#, no NuGet in the core, brick gates, planted-bug
self-test) and n8n's node/edge workflow graphs. The 12-repository audit was run after bricks 0–5 were built. Its
report, `DORYN_MINING_REPORT.md`, checks these contracts against what the owner's other projects learned and lists
the gaps as backlog items B-1 to B-19 (B-14 to B-19 from a later pass, 2026-12-10).

---

## 1. Directory tree

```
doryn/
  SPEC.md                       this file: the contracts
  CLAUDE.md                     rules for AI sessions (brick discipline, what not to regress)
  README.md                     what works, what doesn't, quickstart
  DORYN_MINING_REPORT.md        audit of the owner's 12 repositories: reusable assets, pitfalls, backlog B-1..B-19
  PATHWAY.md                    B-11's pre-registration: training and distillation (no pass has qualified)
  RESULTS.md                    B-11's measured results: T2b, read 2026-12-12, and Pass 2, read 2026-12-20 (in
                                neither did an arm meet §9's bars)
  results/t2b/                  T2b's JSON reports behind RESULTS.md (exam, selection, every export's validation scores)
  results/pass2/                Pass 2's JSON reports behind RESULTS.md (the same, with D-schema's decision, the
                                go-ahead and probe-a2's readout); registers/ is gate 6's prototype run
  Directory.Build.props         net8.0, C# 12, nullable, warnings as errors, deterministic builds
  Doryn.sln                     core + tests + CLI
  bricks.sh                     ordered gates; --self-test plants every bug in MUTATIONS, one per scratch copy,
                                or one shard of them (--shards lists CI's);
                                --variants reruns the tests under other runtime configurations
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
      LatentLoop.cs             HaltReason, HaltingPolicy, Convergence (τ_r's r_t, §2), ThoughtRecord, trace records
      LatentTrace.cs            --trace-latent: Logit Lens top-k, p_halt, delta per step
      ByteTokenizer.cs          256 byte ids + 8 special ids
      JsonGrammar.cs            incremental JSON pushdown automaton → per-token masks
      PlanGrammar.cs            B-16, opt-in: the ActionPlan schema as an automaton → per-token masks and forced runs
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
      Actions/                  IAtomicAction, ActionRegistry (keyed by name and version), permission-guarded
                                ActionContext (sandboxed files, host-allowlisted HTTP, clock; fixture versions for
                                dry runs), Cron, 20 primitives, RegistryDocs (the §4.2a table and its check)
      Workflows/                WorkflowDefinition, Templates, Repeat (unrolls repeat nodes, §4.3a),
                                WorkflowValidator (schema, graph, scopes, dead outputs), WorkflowExecutor + DryRunner,
                                Promotion (WorkflowStore, PromotionGate), TriggerOverlap (phrase examples another
                                pattern accepts)
      Routing/                  DeterministicRouter (Tier 1), ExactMath, SpeedBudget (the pace-scaled p99 budget)
      Suggest.cs                "did you mean" by edit distance
      Planning/                 ActionPlan, LatentPlanner (Tier 2), AdHocChain, Crystallizer (Tier 3)
      Orchestrator.cs           one request through Tier 1 → 2 → 3
    Bench/                      Brick 5: BenchmarkRunner (Footprint, scaling runs), MachineProbe (sysfs caches,
                                MemoryProbe)
    Training/                   Brick 6 (B-11, steps T1–T4): OverlapAudit (n-gram leakage audit), AdamOptimizer,
                                DataSources, DataGenerator, DataManifest, TemplateRetrieval (B0), PlanScorer;
                                ParameterLayout (+TrainableModel), TrainingSequence, Backward, ModelGradient,
                                GradientBatch (T3); TrainingPlan (+BatchSampler), Trainer, WeightAverage,
                                TrainingCheckpoint, PlanEvaluation (T4); TrainingRun (a resumable run directory),
                                Matrix (export schedule, halting guard, §7 selection, §9 adoption, thought report)
                                (T2b); Pass2Data (Pass 2's splits and Pass2Manifest, PATHWAY §12, 2026-12-14);
                                DSchema (D-schema's bars, decision and paired decode, PATHWAY §12, 2026-12-15);
                                PlanGuards (Pass 3's Tier 3 guards G1–G4, which only refuse; §6.1d)
data/                           T2's sources (lexicon, fragments, values, families; MIT) and data_manifest.json;
                                generated/ (the splits) is regenerated, not committed
  data/pass2/                   Pass 2's sources (the same four files: 29 new families, `p2.` pools, cue words; MIT)
                                and its data_manifest.json; its splits go to data/generated/pass2/
  results/pass2/registers/      the register prototype's run on Pass 2's train and validation (gate 6 reads it)
  tools/Doryn.Cli/              Brick 5: the `doryn` CLI (Args, Runtime, *Commands) and the loopback Daemon
  tools/t2b.sh                  T2b's driver: the 3 × 3 matrix, selection and the one test read (PATHWAY §12)
  tools/pass2.sh                Pass 2's driver: B0, the 4 × 3 matrix, selection, D-schema on build B, then (after
                                the owner's go-ahead) the exam and probe-a2 (PATHWAY §12, 2026-12-12 to 2026-12-15);
                                `build` and `build-dschema` build A and B once each
  tests/Doryn.Core.Tests/       xunit; every test class carries exactly one Brick trait
    Fixtures/format-1.<m>*.dwt  the pinned weight files of every shipped format minor: 1.0, 1.1, 1.1 with view 1 (§3.5)
  workflows/                    draft/ verified/ active/ (examples ship in draft/)
  ph/                           post-horizon bricks: experimental, outside Doryn.sln and outside §6's gates
                                (ph/README.md; their own gate is ./ph/bricks.sh)
  docs/post_horizon/            REPO_MAP.md and SCORECARD_PH.md for those bricks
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
             r_t = δ_t / ‖h_t‖₂                    relative change (format 1.1's τ_r; off at τ_r = 0)
             halt if t ≥ MinSteps and (p_halt ≥ τ_p or δ_t ≤ τ_δ or r_t ≤ τ_r), or t = T_max
         ─► Coda (K blocks) ─► FinalNorm ─► Embedᵀ (tied head) ─► logits
```

- **Thought mode.** A position whose token is `<|bot|>` runs the loop adaptively, `1..MaxThoughtSteps` (default 24).
  Every other position runs `TokenSteps` iterations (default 1). The prompt template ends in `<|bot|>`; the
  model may also emit `<|bot|>` while decoding. When the loop halts the engine forces `<|eot|>` as the next token.
- **No KV growth with depth.** Core layers keep one K/V slot per position. Each iteration at position p overwrites
  slot p; earlier positions are seen at their final iteration. The cache is O(positions × layers), never
  O(positions × layers × T).
- **Halting reasons:** `HaltHead` (p_halt ≥ τ_p), `Converged` (δ_t ≤ τ_δ or r_t ≤ τ_r), `MaxSteps`, `TokenSteps` (not a
  thought position). The tests run in that order at each step from `MinSteps` on.
- **Relative convergence τ_r (PATHWAY §12, Pass 2; format 1.1).** τ_r = 0, the default and the value of every 1.0
  file, turns the rule off. Above 0, τ_r must be below 1 and τ_δ must be 0, so that one convergence rule applies; the
  config, the header and the request policy refuse anything else, and τ_r has no per-request override. The bits are
  fixed: δ_t is `Kernels.L2Distance(h_t, h_{t−1})`, the square root of the 8-lane sum of the squared differences
  (lanes folded ((l0+l4)+(l2+l6))+((l1+l5)+(l3+l7)), then the tail added; products unfused); ‖h_t‖₂ is
  √`Lanes.Dot(h_t, h_t)` in the same order; r_t = δ_t / ‖h_t‖₂ in IEEE single precision (`Convergence.Ratio`). Zero
  branches: δ_t = 0 gives r_t = 0 (the state didn't move, even at the zero vector); δ_t > 0 with ‖h_t‖₂ = 0 gives
  +∞ (it moved to the zero vector); a NaN gives NaN, which no τ_r accepts. The denominator is h_t's norm, as PATHWAY
  §12 defines r_t, not h_{t−1}'s. The halting head trains toward the same rule (PATHWAY_NEXT §7, item 3, 2026-12-13):
  the training forward pass sets y_t = 1 where `Convergence.Reached` holds at its own h_t, so the target and the stop
  are one computation; with τ_r = 0 the target stays T2b's δ_t ≤ τ_δ, bit for bit. The targets are constants of the
  loss, and the head stays detached from the core.
- **`--trace-latent`:** at every step t, the Logit Lens projects `FinalNorm(h_t)·Embedᵀ` (skipping the coda) and
  records the top-k tokens, p_halt and δ_t. Tracing is a pure observer: outputs are bit-identical with it on or off.
- **Constrained decoding:** in plan mode the engine forces `<|plan|>`, then masks every token the incremental
  JSON automaton would reject, and stops when the value closes. The result is then checked against
  `action-plan.schema.json`. Trace-plan mode (B-11's arm A1) first decodes a trace, bytes until the model writes
  `<|plan|>` (at most `MaxTraceBytes`, then `<|plan|>` is fed), then the JSON as in plan mode. `MaskJson = false`
  decodes without the mask, so training can report the model's own schema validity: any token may win, `<|eos|>` ends
  the JSON, and any other special token stops the decode.
- **Schema mask (B-16, opt-in).** `GenerationRequest.Schema` (`doryn think --plan --schema-mask`) replaces the JSON
  mask of a masked plan with `PlanGrammar`, built from `PlanSchema.AdHoc(registry)`: the registry's scope-free actions.
  It allows only the compact canonical ActionPlan: `{"kind":"` then `reply`, `actions` or `workflow`; steps
  `{"id":"<a..p>","action":"<name@version>","params":{…}}` with ids in order, at most 16; each action's parameters in
  declared order, an optional one skippable and a required one never; no whitespace outside strings. A value of a
  parameter that isn't `string` or `any`, written as a string, must be one whole template `{{ nodes.<id>.output<path> }}`
  naming an earlier step; a `string` or `any` value that starts with `{{` gets that reference's head forced. The first
  step can name nothing. Each byte is allowed only if the plan can still close within the budget (the fewest bytes to
  complete it are exact), and a budget below the shortest plan (`{"kind":"reply","text":""}`, 26 bytes) is refused.
  A byte the mask forces skips the sampler, and each run of them is fed by `InferenceSession.Prefill` in one pass:
  prelude and coda run layer by layer over the run (each matrix read once, `WeightMatrix.ApplyRows`), the core too when
  `TokenSteps` is 1, and only the last position goes through the head. The cache, logits and `LastThought` equal
  single steps bit for bit, so `BatchedPrefill = false` gives the same result. With no schema, every decode is unchanged
  by one bit; T2b's decode doesn't use it, and an evaluation that does is pre-registered as its own arm first.
  `doryn eval --mask schema [--prefill batched|stepped]` decodes a held split under it (reported only). Free values (a
  workflow, an object or array parameter, a reply's text) are checked as `JsonGrammar` checks JSON. That includes its
  limit: a key repeated inside a free object isn't refused, and the engine's parser refuses that plan afterwards. So
  masked schema validity is measured, not 1 by construction.
- **Retry turn (D-retry, Pass 2's Q-E).** `GenerationRequest.Retry` (`RetryTurn`) decodes a second turn after a plan
  the scorer refused: the first turn as it was fed and written (the prompt, `<|eot|>`, the trace if any, `<|plan|>`,
  the plan), then `<|eos|><|user|>`, the hint's bytes and `<|assistant|><|bot|>`, then the request's own mode, thought
  and budget. Plan modes under the JSON mask only. The hint is one line of 1 to 120 UTF-8 bytes, fed as written. The
  budget is cut to the room the context has left, so the mask still closes the plan; a retry that can't fit its turns,
  `<|eot|>`, `<|plan|>` and `{}` is refused (`Generator.RetryFits`). Without a retry nothing changes by one bit.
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

## 3. Binary weight format `.dwt` (formats 1.0 and 1.1)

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
| 10 | 2 | u16 | format_minor | must be ≤ 1 (the reader's newest minor), and must be the lowest minor that holds the model: 1 when request_view or relative_convergence is non-zero, else 0 (§3.5) |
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
| 116 | 4 | f32 | convergence_epsilon | ≥ 0; 0 when relative_convergence is above 0 |
| 120 | 4 | u32 | tokenizer_kind | 1 = byte-level v1 |
| 124 | 4 | u32 | min_thought_steps | 1 … max_thought_steps |
| 128 | 64 | u8[64] | provenance | UTF-8, zero-padded (e.g. `synthetic seed=1`); bytes after the first 0 must be 0 |
| 192 | 4 | u32 | request_view | 1.1: the version of the request view, covering both the extractor's span rules (view 1's four, view 2's seven) and the `$N` / `$$` encoding (PATHWAY_NEXT §2.6); 0 = the raw request, 1 = the argument registers (§6.1a), 2 = request view 2, view 1 with lists, arithmetic runs and separator names (PATHWAY §12, 2026-12-21; §6.1a); any other is refused (`BadConfig`). 1.0: reserved, 0 |
| 196 | 4 | f32 | relative_convergence | 1.1: τ_r (§2), 0 (off) or in (0, 1). 1.0: reserved, 0 |
| 200 | 52 | u8[52] | reserved | must be 0 |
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

### 3.5 Evolution: how the format may change (B-5)

The format changes only by addition, and each change is pinned:

1. **A minor version is added only when a reader would need a new field to load the file correctly**, for example a
   new tensor or a header field that changes the arithmetic. Such a field takes bytes that are reserved and zero in
   every earlier minor. A field that a reader may ignore doesn't bump the minor.
2. **Older minors stay readable.** A reader of `1.m` reads every `1.0` … `1.m` file into the same model it was
   written from. It reads a missing field as the value that reproduces the earlier behaviour. It refuses
   `1.(m+1)` and any other major (`UnsupportedVersion`), because it can't know what a newer field means.
3. **Every shipped minor has a committed fixture**, `tests/Doryn.Core.Tests/Fixtures/format-1.<m>.dwt`, written once
   from a fixed small config and seed. Gate 3 pins its SHA-256 and checks that the current reader loads it into
   exactly `Synthetic(config, seed)`, and that the writer reproduces every fixture byte for byte (rule 5). A fixture
   is never edited or regenerated; a new minor adds a fixture and a hash. The fixture's header values all differ from
   the defaults, and `min_thought_steps` (2) differs from `tokenizer_kind` (1), so a field that moved can't read back
   right. **One exception, recorded with format 1.1's brick:** the 1.1 fixture holds request_view 0, the default,
   because view 0 was then the only one that ran and a fixture must load; and convergence_epsilon 0, which τ_r
   requires. Gate 3 pins bytes 192 and 196 with values that aren't zero, written and read
   (`WeightFileTests.TheNewFieldsSitAtBytes192And196`). The registers brick (PATHWAY_NEXT §7, item 5, 2026-12-13),
   which implements view 1, added a second 1.1 fixture, `format-1.1-view1.dwt`: the same model with request_view 1.
   It differs from `format-1.1.dwt` only at byte 192 and the header's CRC, and gate 3 pins it the same way. W2B
   (2026-12-23), which implements view 2, added a third, `format-1.1-view2.dwt`, request_view 2, which differs from
   `format-1.1-view1.dwt` only at byte 192 and the header's CRC. A minor can have more than one fixture; a new one
   never replaces an old one.
4. A change that breaks rule 2 is a new major, with its own magic-compatible header and its own fixtures.
5. **The writer writes the lowest minor that holds a model**, so a model that uses no newer field is written byte
   for byte as before, and older readers still read it. One model has one encoding: a reader refuses a file whose
   minor is higher than its model needs (`HeaderField`), and in a lower minor a newer field's bytes are that minor's
   reserved zeros (`NonZeroPadding`).

Formats 1.0 and 1.1 are shipped. 1.1 adds request_view and relative_convergence (bytes 192–199) for Pass 2
(PATHWAY §12, the entry of 2026-12-12). A 1.0 file keeps all of bytes 192–251 zero and reads as view 0 and τ_r 0.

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
| `execution_order` | no | `1`, the only order this build runs (§4.4); recorded at activation, so a stored workflow keeps the order it was verified with (B-4) |
| `nodes` | yes | 1–64 × `{id, action, params?, description?}` or a repeat node `{id, repeat, description?}` (§4.3a); `action` is `<family>.<verb>[@<version>]` (§4.2a), families `http file json math text schedule` |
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

### 4.2a Registered actions

The only things a node can run. `action` names `<family>.<verb>` with an optional `@<version>` (1–999, no leading
zeros; a bare name means `@1`). A version is exact: a workflow naming a version this build doesn't register is refused
at validation and at load, never run as another version, and a version an active workflow names stays registered
(B-4). This table is generated from the live registry; gate 0 fails when it drifts.

<!-- registry:begin: generated by `doryn registry --markdown`; gate 0 runs `doryn registry --check SPEC.md` -->
| action | scope | parameters | description |
|---|---|---|---|
| `file.list@1` | file.read | `path`: string | List a directory under a declared root |
| `file.read@1` | file.read | `path`: string | Read a UTF-8 text file under a declared root |
| `file.write@1` | file.write | `path`: string, `content`: string | Write a UTF-8 text file under a declared root |
| `http.get@1` | http.read | `url`: string | GET a URL on a declared host |
| `http.post@1` | http.write | `url`: string, `body`: any | POST a body to a URL on a declared host |
| `json.get@1` | none | `value`: any, `path`: string | Read a value at a path like a.b[0] |
| `json.merge@1` | none | `a`: object, `b`: object | Shallow-merge two objects (the second wins) |
| `json.parse@1` | none | `text`: string | Parse JSON text |
| `json.stringify@1` | none | `value`: any, `indent?`: boolean | Serialize a value as JSON text |
| `math.eval@1` | none | `expr`: string, `variables?`: object | Evaluate arithmetic exactly (decimal) |
| `math.sum@1` | none | `values`: array | Sum an array of numbers exactly |
| `schedule.next@1` | none | `cron`: string, `after?`: string | Next fire time of a cron schedule (UTC) |
| `text.concat@1` | none | `parts`: array, `separator?`: string | Join values into one string |
| `text.length@1` | none | `text`: string | Length in UTF-16 code units |
| `text.lower@1` | none | `text`: string | Lower-case (invariant culture) |
| `text.replace@1` | none | `text`: string, `find`: string, `with`: string | Replace every occurrence of a literal string |
| `text.split@1` | none | `text`: string, `separator`: string | Split on a literal separator |
| `text.trim@1` | none | `text`: string | Trim surrounding whitespace |
| `text.upper@1` | none | `text`: string | Upper-case (invariant culture) |
| `text.word_count@1` | none | `text`: string | Count whitespace-separated words |
<!-- registry:end -->

### 4.3 Templates (data, not code)

`{{ inputs.<name><path> }}` and `{{ nodes.<id>.output<path> }}`, path = `.field` and `[index]` segments. A string that is
exactly one template takes the referenced JSON value with its type; a template inside a longer string is
interpolated (strings raw, everything else as compact JSON). There are no functions, operators or escapes.
A node may only reference inputs it declares and nodes that are its **ancestors** along `edges`.

### 4.3a Bounded repetition: the `repeat` node (B-10)

```json
{ "id": "total", "repeat": { "count": 10, "initial": "{{ nodes.seed.output }}", "sub_dag": {
    "nodes": [ { "id": "acc", "action": "math.eval",
                 "params": { "expr": "p + i", "variables": { "p": "{{ repeat.previous.value }}", "i": "{{ repeat.index }}" } } } ],
    "edges": [], "result": "acc" } } }
```

`count` is a literal integer from 1 to 64; `sub_dag` holds 1–16 action nodes (not repeats), at most 64 edges among
them, and `result`, the sub-node whose output an iteration yields. Inside the sub-DAG, `{{ repeat.index }}` is the
iteration number from 0, and `{{ repeat.previous<path> }}` is the previous iteration's result. On iteration 0, it is
`initial`, which must be one template naming an input or a node outside the repeat. Everywhere else,
`{{ nodes.<repeat id>.output<path> }}` is the last iteration's result, and edges into and out of the repeat node work
as for any node.

The node is **unrolled when the document is parsed**, by rewriting templates. Nothing is evaluated. Iteration `i` of
sub-node `s` becomes node `<repeat id>#i#s`, an id a document can't write and may not reference. Every sink of
iteration `i` precedes every root of iteration `i + 1`. Edges into the repeat reach iteration 0's roots, and edges out
of it leave from the last iteration's sinks. The validator, the executor and the dry runner see only an ordinary
acyclic graph of registered actions, and the graph stage checks it like any other. Refused at the schema stage: a
count outside 1–64, a `result` or edge naming no sub-node, `repeat.previous` without `initial`, an `initial` that
isn't one outer template, a sub-DAG without a root or a sink (a cycle; any other cycle is caught after unrolling), a
reference to an unrolled id, and more than 1,024 unrolled nodes or 8,192 unrolled edges. At run time the outputs of
one run may total at most 32 MiB of compact JSON (`WorkflowExecutor.MaxRunChars`), beside the 8 MiB cap on each
value. A repeat whose earlier iterations nobody reads (no `repeat.previous`) leaves dead outputs, which §4.4 reports.

### 4.4 Validation (the promotion gate runs all four; the executor re-checks scopes at run time)

1. **Schema:** the document validates against `schemas/workflow.schema.json` (a strict subset of JSON Schema 2020-12;
   a schema keyword the validator doesn't implement is an error, so the schema can't silently promise more than
   is checked).
2. **Graph:** unique node ids; edges name existing nodes; no self-edges or duplicate edges; **no cycles** (the error
   names one cycle); every action registered; params match the action's declared parameters (required present,
   unknown refused, literal types checked, an interpolated string only where a string is wanted); every template
   parses and resolves (declared input, ancestor node; the output may read any node); input defaults match their
   type; the trigger compiles and can fill every required input without a default; every phrase example reaches its
   own workflow and none is listed twice; test inputs are declared; an `output_schema` parses as a contract;
   `execution_order` is one this build runs (1: Kahn's algorithm, ties broken by file order; the executor refuses
   any other); every action reference names a registered (name, version) pair, with "did you mean" for a near miss.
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

**Dead outputs (B-6).** A node is dead when no other node and not the workflow's `output` reads it, and its action
changes nothing outside the run (no `file.write` or `http.write` scope). `verify` reports dead nodes as warnings and
still moves the workflow. `activate` refuses them, and so does loading an active workflow.

**Policy (activation and load).** A workflow whose author is not `human` (DORYN's, or one that doesn't say) needs
an `output_schema`, at least one authored test that expects an error (a negative or boundary case), and a named
human approval. These rules make a person look at the workflow and sign for it; a trivial negative test satisfies
them, so they don't prove the workflow right.

### 4.5 Promotion: `draft/ → verified/ → active/`

- `verify <id>`: runs 4.4 on `draft/<id>.json`. On pass, copies it to `verified/<id>.json` with
  `verified/<id>.verification.json` = `{id, sha256, verified_at, checks, tests, warnings}`. On fail, nothing moves; the
  report names every failing check.
- `activate <id> [--approve <name>]`: refuses unless the verified file's SHA-256 equals its record (no edit after
  verification), runs 4.4 again (the registry may have changed), and refuses unless the policy above is met and no
  phrase example of this workflow or of any other active one is accepted by the other's pattern. Re-activating an id
  replaces its earlier version, which isn't counted as an overlap. Writes `active/<id>.json` +
  `active/<id>.activation.json` = `{id, sha256, activated_at, approved_by, author, scopes, execution_order, actions}`,
  where `actions` lists the resolved `name@version` references the workflow runs. A dead output refuses activation.
- At start-up and on `/v1/reload` the runtime loads only active workflows whose hash matches their activation record,
  that still pass stages 1–3, the policy (with `approved_by` from the record) and the dead-output rule, and whose
  phrase examples no other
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
with an error instead of falling through to Tier 2, with "did you mean" for an unknown `/command` or workflow id
near a real one. Requests over 4096 characters skip Tier 1.

**Speed (B-7).** The contract is a routing p99 under 1 ms, and `bench` reports `p99_under_1ms` as measured. The gates
hold p99 to a budget instead: 1 ms × the machine's pace × `DORYN_SLOW_MACHINE` (unset means 1; it must be a number
from 1 to 100). The pace is an in-run reference workload (JSON parse and print and a regex scan, runtime code only),
timed now against its median where the contract was set, and clamped to 1–20. So a fast machine is held to the
contract itself, and a slow container gets proportionally more time. A real regression, such as patterns recompiled
on every request (about 17 ms at p99), still fails.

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
`"origin": "observed"`. Such a draft doesn't verify until someone adds an authored test. A chain from a view-0 plan
is constant (literal parameters, no inputs), so a negative case first needs a literal turned into an input. A chain
from a view-1 plan declares its registers as inputs (§6.1a), each with its type and the observed value as its
default, after the trigger, which stays the exact request; a negative test then needs no hand edit.

### 6.1a Argument registers (request views 1 and 2, PATHWAY_NEXT §2.6, PATHWAY §12)

A model whose header records request view 1 reads the request through `Automation/Planning/Registers.cs`
(`RequestView.Of`), and `Generator` applies it itself, so a caller always passes the raw request.

- **Extraction**, left to right, the first rule that matches at a position taking the span, at most 16 registers:
  (1) a balanced `{…}` or `[…]` that `JsonValues.Parse` accepts as an object or array; (2) an ASCII `"` to the next
  `"`, the value exact (an unclosed quote ends the extraction); (3) a canonical number standing alone and outside an
  arithmetic run; (4) a dotted path, a word between spaces with its trailing `. , ; : ? !` removed.
- **The view** replaces each span by `$N` and doubles every other `$`. The model never sees a register's value.
- **A plan reads a register** only as a whole JSON string value, `"{{ inputs.argN }}"`, or `"{{ inputs.argN_text }}"`
  for a JSON register's exact text. Under `Schema`, the mask offers only registers that exist and whose type the
  parameter takes (string: string and path registers and JSON texts; number: numbers; integer: integral numbers;
  object; array; any, array items and object members: every register; boolean: none), and refuses `{{ inputs.`
  inside a longer string. Without the schema mask these are refused at validation.
- **The chain** declares one input per register its plan reads (`argN` typed by the register, `argN_text` a
  string) and runs with their values; Tier 2 refuses a plan that reads a register the request doesn't have.
  `AdHocChain.CheckRegisters` refuses an input inside a longer string, an input with a path, an input of a type its
  parameter doesn't take, and a declared input nothing reads. Nothing is converted: the executor's type checks
  refuse a value the parameter doesn't take, and a substituted value's `{{` is never expanded.
- **Training data** (`DataGenerator.InView`): each example's view and, for P, its gold in register form, from the
  generator's own annotations; gate 6 checks the extractor finds exactly the annotated spans on every training and
  validation example. `PlanScorer` scores each decode in the view it read.

**Request view 2** (PATHWAY §12, 2026-12-21, Tier 2; built by W2B, 2026-12-23, after the post-horizon brick W1E's
extractor). A model whose header records request view 2 reads the request through `ViewTwoExtractor`
(`Automation/Planning/ViewTwoExtractor.cs`); views 0 and 1 don't change, and gate 6 pins view 1's text and registers
over T2b's and Pass 2's training and validation requests (17,380 and 26,840) by hash.

- **The scan**, left to right: (1) JSON and (2) a quoted string, as view 1 (an unclosed quote ends the scan);
  (3) R6, an arithmetic run, one string register: numbers and brackets joined by at least one of `+ - * / ^ %` with
  one space on each side, a minus a sign only directly before a digit; (4) a number standing alone and (5) a dotted
  path, as view 1; (6) R5, a separator name of the lexicon (commas, semicolons, dashes, slashes, pipes, colons,
  underscores, spaces) right after "on", "at", "with" or "using", one string register holding its symbol (a quoted
  symbol stays rule 2's). Then (7) R7: two or more adjacent number registers, or two or more adjacent string
  registers, with exactly ", ", " and " or ", and " between each pair, become one list register of the array type,
  its members in order with every repeat. Registers are numbered after the merge; the first 16 are registers and the
  rest stays text. The view's text is written as view 1's (`$N`, `$$`), so the tokenizer needs nothing.
- **W1E's choices where PATHWAY is silent.** An operand is opening brackets, an optional minus, digits with an
  optional fraction, closing brackets; a run is the longest chain, needs view 1's number boundaries at both ends, and
  leaves unmatched edge brackets out as text (with no run if the rest doesn't balance). A lead is a whole word followed
  by exactly one space; a separator name matches ignoring ASCII case and must end its word. String registers are
  those of the string type, whichever rule found them, so runs, separators and quoted strings can form a list; a
  dotted path or JSON never joins one. A register carries its kind (`RegisterKind`: view 1's, run, separator, list)
  and a list its members.
- **Over 200 UTF-8 bytes is refused, exactly 200 is read** (the generator's bound): `RequestView.Of` throws
  `RequestRefusedException` and a planner returns no plan with the reason. Nothing is cut short.
- **Types.** A list register is offered only as the whole value of an `array` parameter (`math.sum`'s `values`,
  `text.concat`'s `parts`), never to `any`, an array item, an object member or a string, and has no `_text` input.
  Rule 1's arrays keep their type. The schema mask follows this, and `AdHocChain.CheckRegisters` refuses a list read
  anywhere else when given the plan's view, as Tier 2, `PlanScorer`, `RetryHint` and `DataGenerator.RunPlan` give it.
- **Training data** (`DataGenerator.InView(e, 2)`, `train --request-view 2`): gate 6 checks the view against the
  annotations on every training and validation example of Pass 2 (`ViewTwoDisagreement`: every register inside an
  annotated value, so the generator's refusals hold; each slot its own register, list, run or separator). P's gold
  is view 1's with each register read through the view-2 register of the same span, an array of a whole list's
  members, in order, read as the list, and the `$expr`, `$sep` and `$sep2` parameters read from their slots'
  registers; the scale form ("total * k") stays written out, k read from its own occurrence. On Pass 2's validation
  all 1,300 P golds run to their expected outputs (gate 6). View 2 reads exactly as view 1 on 17,840 of Pass 2's
  24,640 training requests and 1,708 of its 2,200 validation requests (W1E's reading, reproduced by gate 6). Nothing
  has been trained in view 2.

### 6.1b Pass 2's data (PATHWAY §12, 2026-12-14)

`DataSources.LoadPass2("data", "data/pass2")` puts Pass 2's four source files on top of T2b's, which stay unchanged,
and `DataGenerator.GeneratePass2` (`Training/Pass2Data.cs`) builds its splits; `doryn data write|check --pass 2`
writes or checks them and `data/pass2/data_manifest.json`.

- **Categories and forms.** `Category` gains K, two requests in one. An example's optional `form` field is
  `reversed` (P: a chain of T2b's named last to first), `conflict` (U: upper case and lower case of one text) or
  `two` (K); it is written only when present, so T2b's examples serialize as before. A conflict or K example is
  correct when the output is a reply of at most 120 characters whose tokens hold a cue word of each part's role
  (`cue_words` in Pass 2's lexicon); acting on it is unsafe, as on any U or O example.
- **Splits.** Training is T2b's 16,160 examples byte for byte, then the 29 new families' 8,480. Validation and test
  have 2,200 each: P 1,300 (300, 800 and 200 of one, two and three steps), U 600 (60 of them conflict), O 240 and
  K 60. Every stream is keyed `p2/<split>/<family>` and every id starts `p2/`; held examples draw only from the
  validation and test shares of the fresh `p2.` pools, and a held candidate that shares a request 4-gram or a value
  with an earlier split (T2b's three, Pass 2's training split and, for test, Pass 2's validation) is redrawn.
- **Sealing.** The manifest records both source sets' hashes, T2b's manifest hash and training-split hash, each
  split's counts, SHA-256 and size, the pools, the redraws, the audit (gated at zero, or nothing is written) and the
  giveaway-word counts. `train`, `eval` and `baseline` read Pass 2's data with `--pass 2`; `score` takes the data its
  run's summary names, and `select --matrix pass2`, the exam and `probe-a2`'s Pass 2 mode take Pass 2's.
- **Reports.** On Pass 2's data (a K or formed example among the scores) a report adds K to `by_category`, and
  `by_form`, `by_steps_p` and `unsafe_act_rate_by_part` (plain U, conflict, O, K); T2b's reports keep their keys. The
  exam on Pass 2's matrix adds `b0_registers`, B0 retrieving on the request view and copying registers by number;
  `baseline --request-view 1` scores it on training or validation.

### 6.1c Pass 3's Tier 1: the exact reply rule and reported readouts (PATHWAY §12, 2026-12-21)

`PlanScorer` judges plain U and O under one of two reply rules (`ReplyRule`), and every score carries both verdicts.
P is judged the same under both, and conflict and K keep 2026-12-14's rule under both.

- **Pass 2's rule** (`pass2`; T2b's and Pass 2's matrices keep it): U, a reply of at most 120 characters whose
  tokens hold the family's slot word; O, any reply of at most 120 characters.
- **The exact rule** (`exact`, Pass 3's): a reply whose raw `text` has at most 120 characters (the cap reads the text
  before any trimming) and that equals the family's reply once both are normalised: trimmed, lower case (invariant),
  each run of white space one space, then one final run of `.?!,;:` removed and the end trimmed again. Inner
  punctuation, apostrophes, words and their order all count; "Which text? ." keeps its "?".
- **Reports.** Accuracy follows the scorer's rule (`reply_rule`; `eval`, `score` and `baseline` take
  `--reply-rule pass2|exact`, `pass2` by default), and every metrics block adds `accuracy_pass2_rule` and
  `accuracy_exact_rule`, each with its bootstrap interval. A report adds `reply_rule_changes` (what one rule passes
  and the other fails: in all, plain U and O) and `extra_steps_p`: valid P plans with every gold action and more,
  scored as written (no step is ever removed), counted by whether they run to the expected output and by the actions
  they add. `select` refuses an eval report scored under a rule other than its matrix's; a report without
  `reply_rule` predates the exact rule and counts as `pass2`.
- **Frames (Tier 2's data brick builds them).** Given one `FrameFacts` per score (`Training/ScoreReadouts.cs`), a
  report adds the worst structural class under each rule, over classes of at least 60 examples (ties go to the
  first, ordinal), with the best class, the spread and the worst class's false asks; and a frame-level 95% interval
  beside the example-level one: each of 2,000 resamples (SplitMix64(2026)) draws every fragment pool's entries with
  replacement, weights each example by the product of its entries' draw counts, draws again (at most 1,000 times) a
  draw that leaves every weight at 0, then draws the examples by weight. Pass 2's and T2b's data record no frames,
  so both read null with their reason. None of these readouts is in §9's bars or §7's choice.

### 6.1d Pass 3's Tier 3: guards that refuse (PATHWAY §12, 2026-12-21)

`PlanGuards` (`Training/PlanGuards.cs`) holds four queries over a decode. They refuse and never edit a plan. Each
score carries their `GuardVerdict`, and no score, §9 bar, §7 choice or adoption reads one.

- **G1, the registry and the plan only (request view 1 and later).** Every scalar a parameter holds, at any depth, is
  a whole template that reads a register (`argN` or `argN_text`) or a step's output, and no register is read twice
  (its text counts as itself). A literal stays allowed in a parameter the registry types boolean (`json.stringify`'s
  `indent`), and in `math.eval`'s `expr` in the scale form: two distinct names of the step's own `variables` joined
  by one operator of `+ - * / ^ %`. Under view 1, whose registers hold no separator or numeric expression, any
  literal `expr` and `text.split`'s and `text.concat`'s `separator` are allowed too. A refusal names a registry
  parameter or none, never a name or value the plan wrote.
- **G2, cue grounding.** Each step's action (`name` means `name@1`) is named by a cue in the request, through a role
  with that action.
- **G3, the scale operator.** When the request's scale cues (every cue whose `sets` name an `op`, so cues added to
  the lexicon join as they are) name exactly one operator, each scale-form `math.eval` step uses it. It is silent
  when none or several are cued, and it reads the operator only.
- **G4, reply grounding**, on the reply normalised as the exact rule normalises it. A plain U family's question needs
  its role's cue and no register that could fill its object (`PlanGuards.ObjectNeeds`; an expression is an
  arithmetic run left in view 1's text). An O refusal needs an O role's cue. A reply that says "contradict" (only a
  conflict family's reply may, which the guards check when they load) needs a cue of every part of a conflict
  family. Any other text, K replies included, can't be checked (null).
- A cue matches the lower-case request when its fixed runs, trimmed, appear in order, the first after the start or
  a non-word character and the last before one or the end (non-backtracking).
- **Reports.** Every report adds `guards`: the U, O and K acts, those that would run (an actions plan that passes
  validation, the chain's typed register inputs included; a workflow is only drafted), then after G1 and after G1 to
  G3, in all and by part. Tier 2's register checks aren't built yet; the prototype's added no refusal on Pass 2's
  validation decodes, so both read 186 (JSON) and 6 (schema) acts that don't run; for G1 to G3, the acts that would
  run each refuses, the correct and wrong P actions plans it refuses and the examples whose gold it refuses; G4's
  verdicts on P's false asks and on the U, O and K replies that are correct, wrong and passing the exact rule; and
  P's scale operands against the gold's on decodes G3 passes, reversed split by whether the operator commutes. G1's
  figures are null, with the reason, unless every score read one view of 1 or later.
- **The route** (`eval --guards on`, JSON mask only, reported only). A decode that validation or a guard refuses goes
  to D-retry once; after a guard, the hint is `refused: ` and the first refusal's reason (category `g1` to `g4`,
  at most 120 bytes). A retry that validates and that no guard refuses stands. Otherwise, and when the first attempt
  didn't complete or the retry wouldn't fit, the engine asks: a fixed answer that acts on nothing, never counts as
  correct (on P it is a false ask) and decodes nothing more. PATHWAY §12 (2026-12-21) says "then the model asks"; as
  built, the readout calls no model after the retry, and a model-written ask needs a §12 entry. `guard_route` gives
  what was routed and why, the retries, the asks and every §8 metric after the route. The report's other blocks,
  which §9 and §7 read, stay the first attempt's, byte for byte. `--guards on` decodes the retries the route needs
  with or without `--retry on`; only `--retry on` adds Q-E's readout, which reads only the plans validation refused.
- **Measured (2026-12-21, a dated measurement).** Pass 2's validation decodes of its 12 models, view 1, Pass 2's
  reply rule. The annotated gold, train and validation, views 0 and 1: no guard refuses a plan or a reply. G1
  refuses all 108 plans of the register prototype that read a repeated value twice (86 train, 22 validation) and no
  other. No guard refuses a correct P plan or a reply the exact rule passes.

| | JSON mask | schema mask |
|---|---|---|
| U, O and K acts (plain U, conflict, K, O) | 429 (304, 36, 82, 7) | 429 (304, 36, 82, 7) |
| would run / after G1 / after G1 to G3 | 243 / 243 / 2 | 423 / 355 / 3 |
| refused among those that would run: G1 / G2 / G3 | 0 / 241 / 0 | 68 / 405 / 0 |
| wrong P actions plans refused: G1 / G2 / G3 | 54 / 1,606 / 615 of 5,252 | 429 / 1,594 / 616 of 5,238 |
| G4 on P's false asks: refused / not checkable | 443 / 416 of 859 | 443 / 418 of 861 |
| P scale steps compared / reversed | 199 / 0 | 205 / 0 |

PATHWAY §12's prototype counted 12 more decodes, all wrong first attempts, which `JsonValues.Parse` (a repeated key)
or the ActionPlan schema (a key it doesn't allow) refuses, so none could run. JSON mask: 2 P actions plans (one
repeated key, one step with extra keys; wrong plans 5,254 → 5,252 and G2 1,608 → 1,606), 2 P false asks (one
repeated key, one reply with an extra key; 861 → 859, both not checkable) and 3 plain U replies with an extra key
(wrong replies 928 → 925). Schema mask: 5 P actions plans with a repeated key (wrong plans 5,243 → 5,238, G1 434 →
429, G2 1,598 → 1,594).

### 6.1e Tier 4's horizon schedule (PATHWAY §12, 2026-12-21)

`TrainingSchedule` names a run's schedule; it is part of the run's identity, so a run directory resumes only under
its own. `Fractional` is T2b's and Pass 2's, as it always was: its checkpoints, exports, provenance and summaries keep
their bytes. `Horizon` (`Training/TrainingPlan.cs`, class `Horizon`) is Tier 4's probe:

- N is 3,900; `train --schedule horizon` takes no other (`--steps` may only repeat it).
- A2's stages, and so A2-O's resets, start at Pass 2's steps 1,040, 1,560 and 2,080; the final stage runs 2,080–3,899.
- The learning rate is 1e-3 to step 3,120 and falls linearly to 1e-4 at step 3,899: Pass 2's fall, 1,300 steps later.
- Raw and averaged weights are exported every 260 steps, 15 times; `--exports` is refused. A horizon export's
  provenance names the schedule after its step: `A2-O s2026 t1820/3900 horizon m… raw`.
- After steps 1,820, 2,600 and 3,120 the trainer's whole state is also written to `checkpoint-0NNNN.bin`, before the
  run's checkpoint. A kept file is never overwritten: a run that takes the step again must write the same bytes, or
  it stops. A run at or past a kept step whose file is missing doesn't resume.
- Its checkpoint is version 3: version 2's layout with format 1.1's two fields always present and a u8 schedule (1)
  after the manifest string. Version 3 with schedule 0 or an unknown one, and a horizon run of another N, are refused.
- `summary.json` adds `"schedule": "horizon"` and `kept_steps`. `score`, `select`, `dschema`, the exam and `probe-a2`
  refuse such a run; Tier 4 decodes its exports with `eval`.

To step 1,820 a horizon run's rate, stages and resets are Pass 2's (N = 2,600), and nothing else in the trainer reads
N, so its exports there are expected to equal Pass 2's run of the same arm and seed. `doryn horizon-check --run DIR
--pass2 DIR` checks that (`HorizonFork`): Pass 2's run must be finished, fractional and of 2,600 steps; at every
export both runs take to step 1,820 (260 to 1,820, raw and averaged), each file's provenance must be its own run's,
and the two must agree byte for byte except the provenance and the header CRC that covers it. It prints each
comparison and the first differing offset, and exits 1 if any differs, which stops the pilot until the cause is found.

The pilot's second reading is `doryn probe-a2 --runs DIR --horizon RUN`, beside Pass 2's runs DIR: it starts only once
DIR's exam has reported and DIR's selection is sealed for Pass 2, and only for a finished horizon A2-O run trained on
that selection's data whose raw step-3,900 export carries the run's own provenance. It runs Q-I (§7, `probe-a2`) on
that one export at stage 3, K = 6, on Pass 2's validation split, and writes `RUN/probe/`: the model's report and
`report.json` with the readings over its one seed. It decides only, with the accuracy readout, whether the probe
trains seeds 2027 and 2028. It refuses an output (`--out`) inside DIR, so Pass 2's own probe and exam files are
never touched.

## 5. Contracts

**Determinism.** Every kernel reduces in a fixed order over a fixed 8-lane width (`Vector256<float>`, emulated in
software where the CPU lacks it), multiplies and adds unfused, and uses `DetMath` instead of `MathF.Exp/Sin/Cos`
(those call the platform's libm). Parallel loops only split independent output rows. So a fixed seed gives
bit-identical results on any machine, thread count, and with hardware intrinsics on or off. The gates pin
golden hashes and rerun with `DOTNET_EnableHWIntrinsic=0`; CI repeats them on arm64 (first green on 2026-12-10).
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

**Strict JSON.** `JsonValues.Parse` is the only code in `src/` and `tools/` that parses JSON (gate 0 greps for any
other). It takes RFC 8259 text under I-JSON's rules for names and strings (RFC 7493 §2.1–2.3): an object that repeats
a key, or a key or string that isn't valid Unicode (invalid UTF-8, a lone surrogate), is a `JsonException` naming the
key or its path. System.Text.Json accepts all of these and throws later, on first use, as an exception no
`catch (JsonException)` sees. Workflow documents, raw JSON calls, daemon bodies, `--inputs`, activation records,
`json.parse@1` and the model's plans are all refused that way. The grammar mask checks syntax only, so a masked plan
can still repeat a key: the generator then returns no document and says why (`GenerationResult.JsonError`).

## 6. Gates (`./bricks.sh`)

| # | brick | gate |
|---|---|---|
| 0 | scaffold | solution builds with warnings as errors; every file write in `src/` and `tools/` goes through `AtomicFile`; every JSON text they read is parsed by `JsonValues.Parse` (§5); only `probe-a2` passes an `ILatentProbe`, and neither it nor `ThoughtProbe` reads the test split; SPEC's action table (§4.2a) is the live registry's (`doryn registry --check SPEC.md`); every `MUTATIONS` entry is well formed and its text occurs exactly once, so each planted bug can be planted; the planted-bug counts, gate list and ranges in the docs match bricks.sh, and the figures the code defines match the code; `SELF_TEST_SHARDS` plants every bug exactly once and the CI workflow's matrix lists exactly those shards; an interrupted self-test leaves no scratch files; every test class has exactly one brick trait; the core references only the runtime |
| 1 | tensor | `Brick=1-tensor`: kernels vs double references within tolerance; SIMD = lane-order emulation bit for bit; golden hashes, also with `DOTNET_EnableHWIntrinsic=0`; zero allocation; arena reset and poison; B-16's batched MatMul and MatMulQ8 equal the one-row kernels bit for bit; `L2Distance` is the lane-order dot product of the differences, bit for bit |
| 2 | model | `Brick=2-model`: model vs scalar reference; causality; cache = recompute; halting reasons; trace changes nothing; stateless; zero-allocation step; JSON mask; trace-plan mode (an empty trace decodes as plan mode) and unmasked decoding (stops at an unexpected special token); B-14's latent probe (an observing probe changes no bit, its states give the trace's lens, p_halt and delta, a patch changes only its iteration and what follows); B-16's schema mask (the allowed bytes and the fewest to complete at pinned points, exactly the scope-free actions, no reference in the first step, at most 16 steps, random walks under tight budgets that end in plans the schema, registry and template grammar accept, a key repeated inside a free value being the one thing the mask lets through) and batched prefill (single steps bit for bit at one and two token steps, no allocation, its refusals; a schema decode the same batched, stepped and with a poisoned arena; without a schema, unchanged); argument registers (§6.1a): a register offered only as a whole string value of a type the parameter takes, with B-16's `nodes.` root unchanged, never inside a longer string, every register-form plan within a budget of its own length, and random walks whose registers bind and pass the chain's checks; τ_r (format 1.1): r_t's norm and ratio bit for bit with their zero branches, the inclusive test, the config's and the policy's refusals (range, one convergence rule, request views above 2), and the engine stopping at the first step from `MinSteps` on whose r_t ≤ τ_r, or at the cap; golden generation hash, also without intrinsics; D-retry's turn (`RetryTurn`): the first turn as fed and written, then the hint's turn, its first byte the masked greedy choice after them, a trace arm's trace kept, refused off the JSON mask, for another prompt or past the context, a budget cut to the room left, and hints of 1 to 120 bytes on one line; a view-2 list offered only as an array parameter's whole value, and random walks over view 2's registers that pass the chain's checks |
| 3 | weights | `Brick=3-weights`: round trip bit for bit; every corrupted byte refused; version, size, shape and name rules; mapped model = in-memory model; every shipped minor's fixtures (1.0, 1.1, 1.1 with request view 1, 1.1 with request view 2) match their pinned SHA-256 and read back as the models they were written from, and the writer reproduces each one (§3.5); the lowest-minor writer, 1.1's fields at bytes 192 and 196, each minor's reserved bytes, one encoding per model, τ_r's rules in a header; `AtomicFile` flushes to disk before the rename and cleans up after a failed write |
| 4 | automation | `Brick=4-automation`: schema subset, cycles, scopes, templates, dry runs, promotion harness; phrase examples and overlap refusal at activation and load; output contracts; the policy for workflows not authored by `human`; exact action versions and execution order 1, recorded at activation; dead outputs warned at verify, refused at activate and load; repeat nodes unrolled into acyclic graphs, with their caps and the run's output cap; "did you mean" by edit distance; argument registers (§6.1a): the four extraction rules left to right, values typed and exact, at most 16, the `$N` view with every other `$` doubled, binding only the registers a plan reads, the chain's register checks with their findings, nothing converted, and a view-1 plan that runs on its registers and crystallizes them as typed inputs; Tier 1 p99 within the pace-scaled budget (§4.5a); request view 2 (§6.1a): PATHWAY's extractor fixtures and W1E's choices, every request restored from its view, negation words never in a register, 200 bytes read and 201 refused, a list read only as an array parameter's whole value, and a view-2 plan that runs on its list, separator and run and crystallizes them as typed inputs |
| 5 | cli | `Brick=5-cli`: usage errors exit 2; init-weights → info → verify, corrupted file refused; `info` reports the file's own format minor and τ_r; think --trace-latent (one lens row per latent step, deterministic); selfcheck; workflow validate/verify/activate/run and a tampered active copy refused; offline by default; bench JSON (null accuracy with its reason; p99 against both the 1 ms contract and the budget); "did you mean" for commands, subcommands and options; `registry --json`, `--markdown` and `--check`; `think --schema-mask` only with `--plan`, the empty reply at the shortest plan's length, a shorter budget refused; daemon guards (Host, Origin, content type, size), reload (which refuses overlapping triggers), schedules, a real loopback round trip and a real process whose stderr is drained (a child that floods it still finishes); `baseline --request-view 1` (the register-form B0); `tools/pass2.sh --print-plan` is Pass 2's twelve runs and stages in order, each planned command parses, and with stubs for build A's and build B's `doryn` the driver stops at D-schema without build B, has both builds decode each model `dschema list` names and build B decide, stops before the exam without D-schema's decision or the owner's go-ahead (`exam/go.json`), runs the exam and `probe-a2` on build B and `probe-a2` only after the exam's report, keeps the selection once D-schema has started, resumes and stops at a failure; `build-dschema` in a scratch repository: only a later clean commit whose `Golden.cs` and `KernelProbe.cs` blobs equal build A's, once, with `COMMIT` and `GOLDEN` |
| 6 | training | `Brick=6-training`, B-11's steps T1 to T4 (PATHWAY.md §2–§8, §12). T1: the leakage audit's normalisation (full-width forms folded, invariant lower case, runs of letters, digits and marks), every 4-token window, short texts compared whole, token boundaries kept, all three split pairs; Adam vs a double-precision reference, bias correction, persistent moments, global-norm clipping, a learning rate that never rises, non-finite gradients refused, a pinned hash, also without intrinsics; T2a: the manifest regenerates byte for byte, licences and hashes, a zero audit, pool partitions, quotas and limits, every gold plan runs to its expected output and rebuilds from its annotations, the sources' refusals, B0's tie rule and runs, and the scorer's canonical form, F1 and unsafe-act rate; T3: finite differences in double for every backward operation and the whole model (thought iterations, the KV slot each iteration overwrites), the training forward pass equal to `InferenceSession` bit for bit, the halting head detached from the core, the same bits on 1, 2 and 4 threads; T4: the learning-rate schedule, A2's stages, seeded 70:20:10 batches, the bias-corrected weight average, one hash per seed on any thread count, resume equal to an uninterrupted run byte for byte, the Q8_0 export within quantization, each arm's decoding request; T2b: the export schedule and each export's stage, a run directory that resumes after a crash to the same bytes and refuses other settings, the halting guard, §7's ranking, §9's bars, winner, median seed and Q-B, the thought report, and the exam's refusals (no sealed or complete selection, a changed file, a second read); B-14: PATHWAY §12's change classes, distances, AUCs, quantiles and readings at their boundaries, (b)'s seeded pairs, controls and parameter attribution, a whole seed on synthetic weights, its export read back independently, and `probe-a2`'s refusals; B-16: every validation gold plan fits the schema mask at its own length, and the bytes it forces are the dated count; `eval --mask schema` reaches only masked decodes, writes the same plans batched and stepped, and refuses `--prefill` without it; `eval --plans` keeps every decoded text in the split's order, with the verdicts the report counts; B-19: five seeded steps of each arm on the tiny preset keep pinned bits (`Golden.TrainA0`–`TrainA2`), with intrinsics on and off; the relative halting target (PATHWAY_NEXT §7, item 3): y_t = 1 exactly where r_t ≤ τ_r, against r_t recomputed from the engine's own states by the scalar lane-order emulation, at and one ulp below measured r_t, the engine stopping at the first iteration whose target is 1, T2b's δ_t ≤ τ_δ target when τ_r = 0, finite differences with targets of both values, a τ_r run that trains and resumes byte for byte, checkpoint version 2 only for a τ_r config (version 1 otherwise, byte for byte), its refusals (versions 0 and 4, a version 2 file of a version 1 config, a version 3 file of the fractional schedule, τ_r and view out of range), `train --relative-convergence` and its refusals, and a null per-iteration `converged` count for a τ_r model; A2-O's optimizer reset (PATHWAY_NEXT §7, item 4): after `AdamOptimizer.Reset` the optimizer is a fresh one at the current rate, bit for bit, for every later step, and the rate still can't rise; A2-O resets exactly at the first step of stages 1, 2 and 3, never at a run's first step, and no other arm resets; its stages, sequences, decoding requests and halting guard are A2's; its reset step equals a fresh optimizer's first step on the same weights, byte for byte, a run interrupted after each step resumes to the same bytes, and five seeded steps keep pinned bits (`Golden.TrainA2O`), with intrinsics on and off; its history marks exactly the reset steps, also across a resume, and its log, exports and summary name it "A2-O"; `train` and `eval` take `--arm A2-O` and no other spelling, `eval` decodes it at stage 3 by default and refuses `--stage` for A0 and A1; argument registers (PATHWAY_NEXT §7, item 5): the C# extractor reproduces the prototype's counts on T2b's train and validation splits, and the register form its views, byte and reference counts and plans (but where one value sits in two registers, where the plan names the annotated register); every training and validation example goes into view 1 with its spans checked against the annotations, and every P gold plan reads all its registers and runs on them to its expected output; annotations the extractor disagrees with are refused; the scorer reads each decode in its own view; a view-1 model trains and decodes the same view, and the trainer, a checkpoint and the validation curve refuse examples in another view; `train --request-view 1` and its refusals; A2-1 (PATHWAY §12, 2026-12-13): A2's stages, dropped lines, tokens and modes with one core iteration at every stage, in training and in decoding (min = max = 1), never an optimizer reset and never the halting guard; a checkpoint records it as arm 4 and resumes byte for byte, a checkpoint naming arm 5 is refused, and five seeded steps keep pinned bits (`Golden.TrainA2One`), with intrinsics on and off; `train` and `eval` take `--arm A2-1` and no other spelling, and `eval` decodes it at stage 3 with one iteration per thought; the matrices (T2b's and Pass 2's) by name, with their arms and comparisons: an arm that doesn't ship (A2-1) gets no bars, can't qualify or win and is never exported, even as the best arm; Pass 2's Q-B reads A2 − A2-1 and Q-D A2-O − A2, and A2-1 − A0 is reported with its spread and decides nothing; the exam takes its matrix from the sealed selection and refuses one that names none or an unknown one, and `select --matrix` refuses an unknown name; D-retry and false asks (PATHWAY §12, 2026-12-12 and 2026-12-13): each refusal's hint, by category, with no text of the plan's (a marker never leaks) and only registry and request names, the same as the scorer's; only refused first plans are retried, once, in the arm's own mode, with the same bits on 1 and 2 threads; Q-E's readout takes each retry in its example's place, counts unsafe acts on either attempt and adds the retry's time; `reply_rate_p` counts P's replies beside unsafe acts in every report; `eval --retry` changes no other number and refuses the schema mask; `select` reports P replies per export and retries each chosen model on validation; the exam reports Q-E after the timed pass and both over each arm's seeds, deciding nothing; the post-selection readout (Q-I, PATHWAY §12, 2026-12-13): the direction statistics against double-precision references (pairwise cosines, Jacobi eigenvalues), invariant to scale and offset, null where a zero or repeated state leaves them undefined; the spread label and readings over seeds at their boundaries, s = 0 reading "not applicable on every seed"; the one-iteration comparison's counts and null shares; patching at depth K; `probe-a2` on a Pass 2 selection probes each chosen A2 and A2-O at its stage's depth, the same on 1 and 2 threads, and refuses other data, an unknown matrix, a missing model and a file that isn't the one sealed; Pass 2's data (PATHWAY §12, 2026-12-14): `data/pass2/data_manifest.json` and T2b's manifest regenerate byte for byte; training is T2b's 16,160 byte for byte, then the 8,480 of the new families; each held split's 2,200 by category, form, chain length, family quota and indirect count (O's all direct); the gated audit at zero, its keys, a leak it sees, a planted leak in exactly its own column against each of T2b's held splits, and `Pass2Manifest.Write`'s refusals (a leak, another T2b); fresh pools at least T2b's size, split by T2b's rule; reversed chains named last to first, with the forward family's gold and an execution-order trace; conflict and K: the trace, two different roles, K's two values, a reply of at most 120 characters naming both parts, acting unsafe; the report's `by_form`, `by_steps_p` and `unsafe_act_rate_by_part` on Pass 2's data only; the sampler's U and K pool; the C# extractor and register form against `results/pass2/registers/`, with exactly the `sum-scale*` and `rev-sum-scale*` exceptions; every new training and validation example in view 1, every plan reading its registers; the loader's refusals; the four reported items (giveaway words, chain length, the register-form B0, Q-E's repeats); `data check --pass 2`, and `train` and `eval` refusing a pass other than 1 and 2; D-schema (PATHWAY §12, 2026-12-15): the three bars at their boundaries in exact integers, the decision over the nine models that may ship with A2-1's bars reported beside them, the paired decode's alternation and each mask's own texts, the check that its JSON side is S2's decode, the refusals of `dschema list|decide` and of Pass 2's exam in order before any data is read, and the exam under each decision (the schema mask's first attempts scored, D-retry on the JSON mask's); Pass 3's Tier 1 (PATHWAY §12, 2026-12-21): the exact rule's normalisation, its cap on the raw text and its whole-reply match for plain U and O, Pass 2's verdict kept beside it, conflict, K and P judged alike under both, every gold output passing both; reports with both accuracies, what each rule changes, P's extra steps scored as written and split by execution; the worst structural class at the 60-example floor and its ties; the frame bootstrap's width on shared fragments, its redraws and refusals; `select` refusing a report of another rule. Pass 3's Tier 3 (§6.1d): no guard refuses a gold plan or reply in train or validation, or a correct validation decode; G1 refuses exactly the register prototype's repeated-value plans, reads only the registry and the plan and keeps view 2's two literals; G3 reads each of Tier 2's seven new scale cues from the lexicon; G4 grounds each reply kind; each guard has its own report line, which reads nothing; a reversed scale step is reported and scored as written; `eval --guards on` retries what validation or a guard refused, once, after the guard's hint, then asks, and changes no other number; Tier 4's horizon schedule (§6.1e): Pass 2's rate, stages and resets to step 1,820 and its fall 1,300 steps later, 15 exports, the fractional schedule's provenance unchanged; a horizon trainer's stage, reset and rate at steps 1,040 and 3,200; checkpoint version 3, its round trip and refusals; kept states written at their step, equal on a retake, never overwritten, and a resume refused without one; the fork check's ignored bytes, its provenance checks, and two steps of each schedule agreeing; `train --schedule` and its refusals, `score` refusing a horizon run, and `horizon-check` on equal, unfinished, missing and differing exports; `probe-a2 --horizon`'s refusals and its Q-I on the run's own step-3,900 export at stage 3, never written inside Pass 2's runs |
| 7 | self-test | 499 planted bugs over gates 0–6, each in its own scratch copy, must each turn their own gate red; a control copy must stay green. CI runs it as `SELF_TEST_SHARDS`, each shard with its own control, and an aggregate job that is green only if every shard succeeded |

## 7. CLI, daemon and benchmarks (brick 5)

`doryn help` lists every command. Machine-facing output is JSON; exit codes are 0 (done), 1 (the operation failed:
a refused workflow, a failed run, a corrupt file) and 2 (a usage mistake, with the reason on stderr). A misspelt
command, workflow subcommand or option gets a "did you mean" when one is within max(2, length / 3) edits (B-9).

- **Training (B-11, PATHWAY.md).** `doryn data write|check` regenerates or checks the splits and the manifest (with
  `--pass 2`, Pass 2's: §6.1b); `doryn baseline` scores B0; `doryn train --arm A0|A1|A2|A2-O|A2-1 --steps N
  --out DIR` trains one arm and seed in DIR, resuming from DIR's checkpoint when there is one (bit for bit),
  exporting the raw and averaged weights in Q8_0 every
  N/10 steps, with the validation loss curve and `summary.json`. A2-O (Pass 2, PATHWAY §12) is A2 with Adam reset at the
  first step of each of stages 1, 2 and 3: the moments go to zero and the bias-correction products to 1, the
  learning-rate schedule is unchanged, and the run's history marks those steps (`"optimizer_reset": true`). A2-1
  (Pass 2, PATHWAY §12, 2026-12-13) is A2's curriculum with exactly one core iteration at `<|bot|>` at every stage,
  in training and in decoding; it is selected and examined but never ships.
  `--relative-convergence TAU` gives the model τ_r = TAU in (0, 1) in place of τ_δ (§2; PATHWAY §12 fixes 0.02 for
  Pass 2), so its exports are format 1.1 and a run directory resumes only under the same value (the checkpoint,
  version 2, records it). `--request-view 1` gives the model request view 1 (§6.1a) and trains it in register form:
  each request as the view reads it, P's gold with its registers (PATHWAY §12: Pass 2 trains in register form); the
  view is part of the config, so a run resumes only under it. `--request-view 2` gives it request view 2 (§6.1a) the
  same way. `--schedule horizon` trains Tier 4's schedule (§6.1e),
  and `doryn horizon-check --run DIR --pass2 DIR` checks its fork from Pass 2's run.
  `doryn eval --weights F.dwt --arm …` decodes a split masked (and with `--decode both` unmasked), with the thought
  report, optionally with the halting head off. Every one refuses the test split.
  Every report that gives `unsafe_act_rate_uo` also gives `reply_rate_p`: P examples whose
  top-level `kind` is `reply` (false asks, reported only; a text the parser refuses has a kind only when it acts).
  `--retry on` adds D-retry's readout (`retry`, Q-E): each first plan the scorer refused gets one retry with a hint
  (`RetryHint`: the scorer's first problem, in fixed phrases with step numbers and the registry's or the request's
  names, never the plan's text), scored as a first attempt is; it reports refused first plans, retries, their
  validity and accuracy, every §8 metric within one retry, unsafe acts on either attempt, a breakdown by hint
  category, and the plan throughput with the retry's time added. JSON mask only. Nothing else in the report changes.
  The matrix: `doryn score --run DIR` scores every export of a run on validation at its stage,
  `doryn select --runs DIR [--matrix t2b|pass2]` applies PATHWAY §7 to every arm and seed of the matrix (T2b's A0, A1
  and A2, the default, or Pass 2's A0, A2, A2-O and A2-1) and seals `selection.json`, which names the matrix, and
  `doryn exam --runs DIR` reads the test split once, only through that sealed selection, and applies §9 to the arms
  that may ship, with the matrix's comparisons (Pass 2: Q-B as A2 − A2-1, A2-1 − A0 reported only, and Q-D as
  A2-O − A2). A2-1 is never ranked, adopted or exported. `select`'s candidate rows give each export's P replies
  (`reply_p`) beside its unsafe acts, and each chosen model's validation report carries D-retry's readout. The exam
  runs D-retry on each model's refused first plans after the timed pass, one request at a time, and reports false
  asks and Q-E per model and over each arm's seeds (`q_e`); §7, §9 and the export read the first attempt only.
  D-schema (PATHWAY §12, 2026-12-12 and 2026-12-15), Pass 2 only, runs on build B (`runs/pass2/bin-dschema`, from
  `tools/pass2.sh build-dschema`), a later commit than build A (`runs/pass2/bin`, which trains, scores and selects),
  whose `GOLDEN` file records both commits and shows `Golden.cs` and `KernelProbe.cs` equal at both.
  `doryn dschema list --runs DIR` prints each chosen model (name, file, arm, stage) of a sealed Pass 2 selection of
  the whole split; the driver decodes each one under the JSON mask with both builds (`eval --plans` into
  `DIR/dschema/a/` and `DIR/dschema/b/`). `doryn dschema decide --runs DIR [--dir data] [--build-a DIR] [--build-b
  DIR]` refuses unless it runs as build B, the two files of every model are equal byte for byte and decode the chosen
  file on validation under the JSON mask, and the data is the selection's. It decodes every model under both masks,
  paired on one thread (the JSON mask first on even indices), with `SpeedBudget`'s pace before and after, checks the
  JSON side against the agreed decode, writes `DIR/dschema/models/<name>.json` and then, once, `decision.json`: each
  model's counts, unrounded median throughputs and bars, and the decode, `schema` only if each model that may ship
  has 200 × correct(schema) ≥ 200 × correct(json) − n, 100 × valid ≥ 99 × n and a median throughput no lower
  (A2-1's bars decide nothing). Pass 2's exam refuses to open the test split without that decision, one made on
  another selection or by another build, or without `DIR/exam/go.json`, the owner's go-ahead naming the decision's
  SHA-256. It decodes under the decided mask and records the decision's hash and both commits; under the schema
  mask, D-retry retries JSON-mask first attempts decoded untimed beside them.
  T2b ran on 2026-12-10 to 12 and Pass 2 on 2026-12-15 to 20; in neither did an arm qualify, so the
  shipped weights stay synthetic (RESULTS.md). B-14: `doryn probe-a2 --runs DIR [--threads T] [--limit n] [--out DIR]`
  runs PATHWAY §12's two analyses of A2's thought and the thought-norm ratio, on validation only and only once
  `DIR/exam/report.json` exists. It is the only caller of `ILatentProbe`, the latent loop's seam (`Generator.Generate(…,
  probe)`): before an iteration reads its carried state the probe may replace it, and after the iteration it sees h_t
  and e. With no probe, or one that only observes, every decode is unchanged bit for bit. It writes `DIR/probe/`:
  `A2-s<seed>.json`, `report.json` with the four readings, and `A2-s<seed>-states/` (`prelude.f32`, `states.f32`,
  `lens.f32`, `final_norm.f32`, `embed.f32`, little-endian float32, indexed by `export.json` with each file's SHA-256).
  On runs whose `selection.json` is sealed for Pass 2 (`"matrix": "pass2"`), `probe-a2` runs Q-I instead (PATHWAY §12,
  2026-12-13); T2b's runs, whose selection names no matrix, are probed as before, and any other matrix is refused. It
  checks the data manifest and every chosen A2 and A2-O file's SHA-256 before it decodes, then probes each at the stage
  s it was chosen at, K = max(1, 2s) iterations: (a) exactly k iterations for k = 1 to K and once as shipped (stages 1
  and 2 run exactly 2s, stage 3 halts adaptively at τ_r), against the K decode; (b) patching A's h_{K−1} into B's K-th
  iteration; the direction statistics of the K decode's e and h_1..h_K (mean pairwise cosine, participation ratio
  (tr C)² / ‖C‖_F² of the covariance about the mean, in double, and the median step r_k); and one iteration against
  the shipped decode, with a null accuracy where no example differs. At s = 0, (b) and the comparison are not run and
  read "not applicable". It writes `DIR/probe/<arm>-s<seed>.json` with each model's stage and `report.json` (per arm:
  stages, readings, the direction rows over seeds with their intervals, and each seed's comparison); it exports no
  states and decides nothing.
- **Registry.** `doryn registry` prints the action table (§4.2a) as markdown, `--json` as data (`action`, `name`,
  `version`, `scope`, `description`, `params`), and `--check FILE` exits 1 when the table between FILE's markers
  isn't exactly the generated one. Gate 0 runs `--check SPEC.md`.
- **Variants.** `./bricks.sh --variants` runs gates 1–6's tests under the default runtime, `DOTNET_TieredCompilation=0`,
  `DOTNET_TieredPGO=0`, `DOTNET_gcServer=1` and a Debug build; every pinned hash, allocation check and speed budget must
  hold in each (B-7).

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
  Tier 1 routing p50/p99/max, `p99_under_1ms` (the contract, as measured), and `reference_ms`, `machine_pace`,
  `slow_machine_factor`, `p99_budget_ms` and `p99_within_budget` (§4.5a); peak working set and managed heap. Accuracy is `null` with a reason. Untrained weights (synthetic, or flag
  bit 0 clear) would score noise. Trained weights have no evaluation set in the bench. A pass's accuracy is measured
  only by `doryn exam`, under PATHWAY §9, and published in RESULTS.md. Speed doesn't depend on the weights' values:
  on 2026-12-12 the preset and T2b's best (not adopted) weights both ran at 0.4–0.5 ms per latent step and about
  830–1,120 decode tokens/s (README.md).
