# DORYN mining report

**What this is:** a read-only audit of the 12 `Andraszao` repositories attached to this workspace. It asks what code,
schemas, patterns and lessons DORYN can reuse, and which mistakes it should avoid repeating. Dated 2026-12-09.

**When it was written:** *after* DORYN's bricks 0–5 were built (commit `f7d33d6`), not before. The build brief said
to follow this report "if present", and it wasn't present then. So each finding below says one of three things:

- DORYN **already does it**;
- DORYN **does it differently, on purpose**;
- it is a **gap**.

Gaps are listed in the backlog (§4). This pass changed no application code.

**Status update (2026-12-09, second pass):** B-1, B-2, B-3, B-8, B-12 and B-13 are now fixed. Each has a gate check
and a planted bug. The findings in §1–§3 are left as they were audited; the ✗ marks for these six items in the §3
matrix now read ✓, and §4 says what was built and where it differs from what was proposed.

**Status update (2026-12-09, third pass, the hardening pass):** B-4, B-5, B-6, B-7, B-9 and B-10 are now fixed, each
with a gate check and at least one planted bug (15 new, 79 in all). Their §3 marks now read ✓ and their §4 rows have
**Done** notes. Only B-11 (training) is open.

**Status update (2026-12-09, B-11 step T1):** B-11 is pre-registered in `PATHWAY.md`, committed before any training
code. Its first step adds the n-gram leakage audit and the optimizer, with gate 6 and 12 planted bugs (91 in all); the
self-test is now gate 7. Nothing has been trained, so B-11 stays open.

**Status update (2026-12-10, unmerged branches):** the first pass read each repository's default branch only. §6 adds
the 17 other branches that hold unmerged commits (164 in all), and backlog items B-14 to B-18. B-17 closed the same
day, when CI's first arm64 run was green, and B-19 recorded what that run didn't cover; it was done on 2026-12-13.
The others are open. Nothing
in §6 changes T2b: its arms, data, selection and exam stay as `PATHWAY.md` set them. Two of its findings became
analyses that are reported only, pre-registered in `PATHWAY.md` §12 before A2 trained.

**Method:**

- I read the five small repositories myself.
- Four agents read the other seven in parallel, read-only and offline.
- Before using any agent claim, I checked a sample of them against the source. All the ones I checked were correct.
  Examples: n8n's host allowlist passes everything when the list is empty; Godot never reads its stored PCK MD5;
  gaonet uses signature version `v2`; Pocket-Sim's trigger depth is capped at 4; hex_kitchen's planner always exits 0.
- Paths are relative to `/home/user/`. Line numbers are as of the audited commits.

| # | Repository | Commit | What it is | Value for DORYN |
|---|---|---|---|---|
| 1 | Bio-Dora | `8ed7361` | empty: a README with only its title | none (the real dora-bio lives in #2) |
| 2 | project-dora-ml | `f7d33d6` | v1 GDScript MNIST app + `dora-bio/` C# denoiser (+ DORYN itself) | **highest**: C# kernels, formats, gates, scientific discipline |
| 3 | n8n-flows | `fffb778` | prose docs of two n8n workflows | Tier 2 "LLM proposes, code applies"; loops |
| 4 | maths | `b264827` | Hodge-conjecture explainer | verification vocabulary: claims vs checks, vacuous statements |
| 5 | Image-Preprocessor | `d99b465` | GDScript CIFAR PNG→batch preprocessor | anti-patterns for binary formats and measurement |
| 6 | gaonet | `dfaa2f5` | TypeScript deterministic generative-art app | determinism, versioned wire formats, golden digests |
| 7 | genetic-algo-art | `c40a8fc` | empty: only `.gitattributes` | none |
| 8 | godot | `81ab961f91` | unmodified mirror of upstream Godot (C++) | binary resource format, safe save, PCG32; MIT |
| 9 | project-sand | `0ef3ffc` | Godot GPU heightmap sand sim (GLSL) | gather-not-scatter, last-good fallback; mostly warnings |
| 10 | Pocket-Sim | `cac3812` | Godot table-driven sim template, with 625 tests | rule engine, dead-rule lint, migrations, self-testing gates |
| 11 | hex_kitchen | `deabe80` | Godot hex puzzle + Python simulator | recipe matching = router shadowing; codegen `--check`; mirror drift |
| 12 | n8n | `1e0a3e44` | unmodified mirror of upstream n8n (TypeScript) | workflow format, expression-sandbox evidence; licence limits reuse |

The 12th repository is `Andraszao/n8n`, a fork of n8n. Both forks (#8 and #12) carry no commits by the owner. Their
`ccr-*` branches point at upstream's HEAD, so all their value is upstream's design.

---

## 1. Headline findings

1. **The plan has held up.** DORYN's core choices match what the audit found worked elsewhere:
   - pure-C# kernels that equal a scalar reference bit for bit (dora-bio);
   - a fixed reduction order and its own maths functions (gaonet's fdlibm port exists because Chromium and Node
     differ by 1 ULP);
   - no expression language in workflows (n8n's sandbox needs about 100 escape tests and is moving to WASM);
   - closed-world dry runs (n8n's pinned data still makes live calls for unpinned nodes);
   - a host allowlist that denies by default (n8n's passes everything when it is empty);
   - planted-bug gates (dora-bio, Pocket-Sim, gaonet).
2. **The biggest new gap is shadowing in the router.** hex_kitchen shipped a dish that could never be cooked.
   Milkshake's ingredients were an exact copy of Drink's, and `match_recipe` returns the first bag-equal dish, so Drink
   always won (`docs/decisions.md:351-353`). An older hand-kept search list also hid Milkshake for a whole band
   (`dish_catalog.gd:563-566`). DORYN's Tier 1 router has the same shape: phrase
   triggers are tried in id order and the first match wins (`DeterministicRouter.cs:46`). Nothing checks that two
   active workflows' triggers don't overlap. See backlog item B-2.
3. **Crystallized workflows test themselves.** A Tier 3 draft's only test is the output DORYN observed when it made the
   draft, so verification proves the chain is reproducible, not that it is right. The maths repository describes the
   same failure in formal proofs: a statement that holds vacuously, and a check that covers less than the claim.
   See B-3.
4. **No writer syncs to disk.** DORYN's three temp-file-then-rename writers rename without fsync:
   - `WeightFileWriter.cs:19`
   - `Promotion.cs:69`
   - `ActionContext.cs:132`

   dora-bio's `WeightsFile.cs:78-82` and Godot's safe save have the same gap. dora-bio's `WatchFolder.cs:254` shows
   the fix. See B-1.
5. **Every documented project had docs that disagree with their code:** v1, dora-bio, gaonet, hex_kitchen,
   project-sand and Image-Preprocessor. dora-bio is the only one that gates against it (verdict markers recomputed from
   recorded output). DORYN's numbers in README.md and SPEC.md are not gated. See B-8.
6. **Licences limit what can be copied.**
   - **Can be ported:** Godot (MIT; the bundled PCG is Apache-2.0) and project-dora-ml (MIT).
   - **Ideas only:** n8n (the Sustainable Use License forbids porting into anything sold or released openly; `.ee`
     files are enterprise-only). gaonet, Pocket-Sim, hex_kitchen and project-sand have no licence, so they are all
     rights reserved: ideas only, unless the owner grants rights.

---

## 2. Repository by repository

### 1. Bio-Dora (`Andraszao/Bio-Dora`)
- **Core purpose:** none yet. `main` and the working branch hold a single `README.md` containing `# Bio-Dora`. The
  denoiser this name suggests lives in `project-dora-ml/dora-bio/` (#2).
- **Reusable files:** none.
- **Patterns:** none.
- **Pitfall:** two places now carry the dora-bio name. If dora-bio ever moves here, its history should come with it,
  and DORYN's references should be updated.

### 2. project-dora-ml (`Andraszao/project-dora-ml`, excluding `doryn/`)
- **Core purpose:**
  - **v1:** a GDScript MNIST MLP (784→128→10) for Godot 4.5, with online "Teach Dora" learning. About 3,300 lines and
    no tests.
  - **dora-bio:** a pure-C# Noise2Void/supervised microscopy denoiser with a Godot .NET UI, built through 57 ordered
    gates with 188 planted bugs.
- **Reusable files and classes:**

| Path | What | Brick | Reuse |
|---|---|---|---|
| `dora-bio/src/DoraBio.Core/Nn/Simd.cs` | `Vector<float>` Axpy/Dot/Sum; the vector and scalar paths multiply and add separately (no FMA) | B1 | port |
| `dora-bio/src/DoraBio.Core/Nn/ConvLayer.Blocked.cs`, `ConvLayer.Wide.cs`, `ConvLayer.cs:120` | 8-accumulator register-blocked kernels, bit-identical to `ForwardReference`. Overlapping last strip instead of a scalar tail. Kill switch `DORA_WIDE_KERNELS=0` | B1 | pattern |
| `dora-bio/src/DoraBio.Core/Nn/WorkspacePool.cs` | scratch pool, one per core | B1 | adapt |
| `dora-bio/src/DoraBio.Core/Training/Trainer.cs:188-248` | one gradient buffer per sample, summed in sample order, so parallel training is reproducible | B1/B2 (training) | pattern |
| `dora-bio/src/DoraBio.Core/Nn/AdamOptimizer.cs`, `dora-bio/src/DoraBio.Core/Training/WeightAverage.cs` | Adam with global-norm clipping; bias-corrected EMA | future training brick | port |
| `dora-bio/src/DoraBio.Core/IO/WeightsFile.cs` | `DORABIO\0` magic, u16 format, provenance, trailing CRC-32, strict size checks; `ContentHash` = SHA-256 without provenance or time (207-208); formats 2→8 additive, each written only when needed (41-51, 152-185) | B3 | pattern |
| `dora-bio/src/DoraBio.Core/IO/TiffStack.cs:115-175` | append a page, then patch the previous pointer, so every prefix of the file is valid | B3 | pattern |
| `dora-bio/src/DoraBio.Core/WatchFolder.cs` | `IngestTracker` (ready after 2 stable polls, size > 0); `Publish` (hidden temp, `Flush(true)`, rename, never overwrite, clean leftovers at start) | B5 | port |
| `dora-bio/src/DoraBio.Core/MethodsText.cs` | report prose built only from recorded facts (invariant culture, file names not paths, no dates) | B5 | pattern |
| `dora-bio/tools/DoraBio.Cli/Program.cs:237-293, 1951-2029` | dependency-free option parser, Levenshtein "did you mean", exit codes 0/1/2 | B5 | adapt |
| `dora-bio/src/DoraBio.Core/Data/OverlapAudit.cs` | FNV-1a index, then bit-exact verification of each candidate (train/test leakage audit) | future eval | adapt |
| `dora-bio/src/DoraBio.Core/SeedBootstrap.cs` | paired bootstrap plus a seed-level t interval; reads competitive / behind / unresolved | future eval | port |
| `dora-bio/tools/ci/check_bench.py`, `perf_budget.json` | speed gated as a ratio against reference kernels measured in the same run | B5/G | adapt |
| `dora-bio/tools/ci/test_loop.sh` | reruns the suite under TieredCompilation, PGO, gcServer, Debug and CPU contention | G | port |
| `dora-bio/bricks.sh:98-108, 2268-2526` | `test_gate` (fails on zero tests); the planted-bug self-test (`gate\|file\|old\|new`, applied only if the old text appears exactly once, a control run first) | G | **ported** (DORYN's `bricks.sh`) |

- **Transferable patterns:**
  - every fast kernel equals its reference bit for bit;
  - parallel work goes into per-worker buffers, then one reduction in a fixed order;
  - format versions are additive, and tests pin the hashes of old formats;
  - verdicts are stored as markers in the docs and recomputed by a gate;
  - every quality pass is pre-registered (`dora-bio/PATHWAY.md:40-55`): candidate, bars and adoption rule are committed
    before any code; validation chooses; the test split is read once; a miss still completes the pass.
- **Pitfalls and dead ends** (`dora-bio/docs/RESULTS.md`):
  - **Rounding decided a verdict.** Q2 looked "adopted" at 2 decimals, but 31.4794 missed its 31.4795 guard (578-584).
  - **Guards that couldn't see the harm.** Skip-centre Noise2Noise flickers between frames; the owner vetoed it after
    it passed (902ff).
  - **Quality passes that weren't adopted:**
    - Q3 blend: cost 2.4–3.2 dB.
    - Q3b: harm on clean frames came back.
    - EMA: at most +0.04 dB.
    - NAF blocks: block design and training budget were confounded, and denoising got 3.3–3.5× slower.
    - z-context: Planaria −0.51 dB.
  - **A metric that rewarded leftover noise.** A fixed-threshold recall metric did this until brick 51 added a chance
    control.
  - **Leakage:** 107 of Tribolium's 250 test patches shared voxels with training patches.
  - **Determinism holds only within one `Vector<T>` width** (`dora-bio/CLAUDE.md:328-331`). DORYN fixes 8 lanes for
    this reason.
  - **dora-bio's own docs drift:**
    - "one planted bug per gate, ~1 min" against 188 bugs and about 20 min;
    - README says 17 datasets, the manifest has 23.
  - **v1 (root `CLAUDE.md` §10–12):**
    - 55 exports, not the 67 the README claims; 6 are never read;
    - augmentation values are hard-coded, and its "Gaussian" noise is uniform;
    - the learning rate *rises* during training;
    - a fresh Adam per feedback click, so every online update is a sign step;
    - only training accuracy is reported, with no held-out evaluation;
    - an early `return` leaves fallback-mode buttons dead;
    - the journey log records nothing.

### 3. n8n-flows (`Andraszao/n8n-flows`)
- **Core purpose:** markdown documentation for two n8n workflows. There is no workflow JSON in the repo.
  - `Better_Sauce.md`: fetch 8 random Wikipedia pages, then an LLM writes a journal entry.
  - `Griot_Test.md`: a persistent text world in one JSON document, ticked every 5 minutes by an LLM "referee" and
    posted to Slack.
- **Reusable files:** none as code. The two docs are requirements evidence.
- **Transferable patterns:**
  - **"LLM as referee, not authority"** (`Griot_Test.md`, "Merge World Updates"): the model only *proposes* changes,
    and deterministic code applies them, letting through "only allowed fields". This is DORYN's Tier 2 contract:
    the model emits an ActionPlan, and the validator and executor decide.
  - **Separate the stages:** fetching, normalising, building the prompt and calling the model are kept apart
    (`Better_Sauce.md`, "What This Workflow Demonstrates"). DORYN's DAG nodes follow the same split.
- **Pitfalls:**
  - **Bounded loops.** Better Sauce loops with an `If` node and a counter back-edge. DORYN's graphs are acyclic by
    rule, so "repeat 8 times" can't be expressed today. A bounded loop needs either a primitive with a fixed count
    (fan-out) or an explicit bounded-repeat node, never a back-edge (B-10).
  - **Lost updates.** Griot and its planned player workflow both do a read-modify-write of the same JSONBin document
    with no version check. The doc says it is "actively debugging a state persistence edge case". DORYN workflows
    that write shared state need compare-and-swap (an `If-Match` hash).
  - **Code nodes** do the real work in both flows ("Code – Process Page", "Merge World Updates"). DORYN deliberately
    has no code node; the `json.*` and `text.*` primitives must cover these jobs or the job doesn't belong in a
    workflow.

### 4. maths (`Andraszao/maths`)
- **Core purpose:** `hodge-conjecture.md`, a careful explainer of the Hodge conjecture and recent claimed results.
- **Reusable files:** none as code.
- **Transferable patterns for verification** (lines 155-220):
  - **A check can cover less than the claim.** The Lean check of OpenAI's "Result 032" proved a different statement
    from the one documented, and its run stopped at a resource limit.
  - **A formal statement can be vacuous.** Buzzard showed a Hodge statement in Lean was trivially true because its
    "varieties" had no complex points. Any target needs a human check that it says what it claims.
  - **Three verdicts, not two:** *refused* (not certified, not shown wrong) is separate from *refuted*, which needs a
    rejection confirmed by a second run.
- **For DORYN:**
  - A gate that can't fail is a vacuous statement; DORYN's planted-bug self-test is the defence.
  - A crystallized workflow whose only test is its own observed output is a check that covers less than the claim
    (B-3).
  - The promotion report should keep "refused (unverified)" apart from "failed".

### 5. Image-Preprocessor (`Andraszao/Image-Preprocessor`)
- **Core purpose:** a Godot GDScript tool that turns CIFAR-10 PNGs into JSON or binary batches. MIT, © 2025 zephyrus.
- **Reusable files:** `cifar_preprocessor.gd:197-250`, pooled `PackedFloat32Array` buffers to avoid allocating per
  image. This is the same idea as DORYN's `ScratchArena`, which DORYN already has.
- **Pitfalls** (each confirmed in the source):
  - **A format nothing reads.** `_save_batch_binary_async` (760-806) writes `.bin` batches, but nothing in the repo
    reads them back: `cifar_loader.gd` reads only JSON, so the format has no round-trip test. DORYN's gate 3 makes
    the round trip the first test.
  - **A header with no defences.** It has no magic and no checksum. It writes straight to the final filename, so a
    crash leaves a partial file that looks valid. Two payload layouts (packed floats, or nested arrays) share
    "version 1".
  - **Names that lie:**
    - `_save_batch_binary_async` is synchronous (757: "Save synchronously");
    - `get_cpu_usage()` (496-509) derives "CPU usage" from frames per second;
    - the "thermal management" built on it measures neither temperature nor CPU.

    A metric must measure what its name says. DORYN's benchmark reads cache sizes from sysfs and reports an empty list
    when it can't, never a guess.
  - **Unverified headline numbers.** The README's "117+ images/second" comes with no benchmark tool in the repo.

### 6. gaonet (`Andraszao/gaonet`)
- **Core purpose:** gaogao.io, a deterministic generative-art breeding web app.
  - **Code:** TypeScript and Vite in `web/src`, about 39.5k lines, 154 commits. An abandoned GDScript prototype is in
    `archive/godot/`.
  - **Tests:** about 47 Vitest files, golden digests per pipeline version, and Chromium-vs-Node parity tests in CI.
  - **Licence:** none.
- **Reusable files and classes (all to re-implement, not copy):**

| Path | What | Brick | Reuse |
|---|---|---|---|
| `web/src/lib/dtrig.ts` + `__tests__/dtrig.test.ts` | fdlibm sin/cos/pow ported line for line; the test pins a SHA-256 of the output bits | B1 | pattern; **DORYN has `DetMath`** |
| `web/src/genome/url.ts:27-52`, `WEB_WIRE_SCHEMA.md:39-56` | append-only wire format: a trailing version is left out when it is 1, so old payloads stay byte-identical; a table of allowed and forbidden changes | B3/B4 | pattern |
| `web/src/lib/signature.ts:26-74` | canonical sorted JSON, then SHA-256 with a version prefix (`v2:<hex>`) | B4 | pattern |
| `web/src/pipeline/express.ts:61-103` | a random stream per gene; dispatch on `pipelineVersion`, with frozen goldens per version | B1/B3 | pattern |
| `web/src/genes/defineGene.ts:67-185`, `genes/registry.ts:12-32` | declarative registry (id, `requires`, migrations); decoding runs migrate → clamp → construct; an alias table for renames | B4 | adapt |
| `web/src/pipeline/inkBudget.ts:55-136` | grid nearest-neighbour search proven equal to the linear scan, including the tie-break | B4 | pattern |
| `web/src/lib/outbox.ts:1-50` | persistent operation queue: backoff, parked after 8 attempts, de-duplicated by content key | B5 (daemon retries) | pattern |
| `web/src/__tests__/geneEfficacy.test.ts` | every registered unit must change the output digest | G | adapt |

- **Transferable patterns:**
  - Don't trust the host's maths library. `dtrig.ts:1-12` records 1-ULP differences between Chromium 141 and Node 22
    that changed the output for seeds 4 and 10.
  - Put the version on the artifact and keep one golden per version.
  - Give each component its own random stream.
  - An accelerated path must equal the reference, *including tie-breaks*.
  - Plant the bug to prove each guard works (`SUBSTRATE_V3_WATERTIGHT_PLAN.md:316-317`).
- **Pitfalls:**
  - **Rounded goldens hide drift.** Rounding to 6 decimals still let 1-ULP noise through; hash the raw bits
    (`goldenDigest.ts:53-58`). DORYN's goldens hash raw bits.
  - **Shared random streams couple components.** Forcing one gene shifted every later gene
    (`RandomGenomeFactory.ts:110-125`).
  - **The permanence promise broke twice before a policy existed:** an enum renumber and a narrowed bound
    (`WEB_WIRE_SCHEMA.md:9-10`).
  - **Thresholds were lowered to pass existing code:** a floor of 40% became 35% (`PERCEPTIBILITY_CALIBRATION.md:13-18`).
  - **Lenient decoding.** Unknown genes are skipped and bad enum values silently become the first valid code
    (`_randomize.ts:155-212`). That is right for art but wrong for automation; DORYN refuses instead.
  - **Docs drift:** signature `v1` vs `v2`; "34 genes" vs 24.
  - **Secrets on disk:** `web/vitest.config.ts:3-7` warns that `.env.local` holds live credentials.

### 7. genetic-algo-art (`Andraszao/genetic-algo-art`)
- **Core purpose:** none yet. Every branch holds only `.gitattributes` (`* text=auto`). gaonet (#6) appears to be where
  that idea was built.
- **Reusable files and patterns:** none.
- **Pitfalls:** none.

### 8. godot (`Andraszao/godot`): unmodified upstream mirror
- **Core purpose:** the Godot engine, C++. HEAD `81ab961f91` (2026-10-16). It is a shallow clone, and every branch
  points at upstream. The one commit by a "Claude" author came from an unrelated contributor's fork, merged upstream.
- **Reusable files (MIT; keep the notice):**

| Path | What | Brick | Reuse |
|---|---|---|---|
| `core/io/resource_format_binary.cpp` | `RSRC` container: format version, flags word, 11 reserved u32 fields, offset table. Refuses files from the future (951, 1305, 2392) and reads older formats through version branches | B3 | pattern (**DORYN has its own 256-byte header with reserved and flags fields**) |
| `drivers/unix/file_access_unix.cpp`, `core/io/file_access.h` | safe save: a temp file in the target's directory, then rename, with symlinks resolved first | B3/B4/B5 | adapt |
| `core/math/random_pcg.*`, `thirdparty/misc/pcg.*` | PCG32 XSH-RR, unbiased bounded draws by rejection | B1 | port the integer core (Apache-2.0 notice) or reimplement from the paper. DORYN uses SplitMix64 |

- **Pitfalls in upstream's design:**
  - **No checksum in RSRC, and the trailing magic is never read**, so a truncated file isn't caught.
  - **Lengths from the file are trusted.** `get_unicode_string` reads a signed length (`resource_format_binary.cpp:860`).
  - **The PCK per-file MD5 is never checked.** `PackedData::get_file_hash` (`file_access_pack.cpp:135`) has no
    callers.
  - **Safe save** is off by default (`file_access.h:145`) and doesn't fsync.
  - **The RNG's floating-point paths depend on the compiler and the system maths library.**
  - **DORYN is already safe on each point:**
    - a CRC-32C covers the header, the table and every tensor;
    - every layout field is derived from the configuration and checked, with gate 3 flipping every byte;
    - SplitMix64 uses integer maths only.

    The fsync gap is shared (B-1).

### 9. project-sand (`Andraszao/project-sand`)
- **Core purpose:** a Godot 4.7 vertical slice of "cozy archaeology": a leaf blower clears sand from ruins. It is a
  2.5D heightmap sand sim in one GLSL compute shader (`shaders/sand_sim.glsl`, `scripts/sand_simulation.gd`), not a
  falling-sand cellular automaton. It has no tests, no CI, no README and no licence, and 578 of its 642 files are a
  third-party art pack.
- **Reusable files (patterns only):**
  - **Gather, don't scatter:** each output is written by exactly one invocation (`sand_sim.glsl:607-684`), so the
    result doesn't depend on scheduling. Basis for any future parallel kernel in DORYN.
  - **Reject a poisoned update and keep the last good state:** more than 1/8 non-finite values triggers it
    (`scripts/sand_collision_sync.gd:73-94`). Compare DORYN's `/v1/reload` (`Daemon.cs:43-47`): each active file that fails its hash or
    checks is refused while the rest load, and if loading throws, the previous snapshot stays.
- **Pitfalls:**
  - **Not reproducible:** the time step and noise phase come from frame time, and the hash `fract(sin(…)*43758.5)`
    depends on the GPU's `sin` precision (`sand_sim.glsl:87-94`).
  - **Sand isn't conserved, and nothing tests it:** the avalanche pass only removes sand (`sand_sim.glsl:674`), while
    a comment says "mass cannot vanish" (69).
  - **"Halting" is a 0.55 s timer, not a measurement** (`sand_simulation.gd:498-504`). DORYN's halting combines a
    learned head, a measured delta and a hard cap.
  - **Docs describe systems that don't exist:** chunk streaming, SaveManager (`PRODUCTION_BIBLE.md:1881-1901`
    against `scripts/save/.gitkeep`).

### 10. Pocket-Sim (`Andraszao/Pocket-Sim`)
- **Core purpose:** a Godot 4.5 template for hex management sims. Designers edit `.tsv` tables written in small rule
  languages. It also copies in `gaia/` (a diorama RPG toolkit) and `cozytopia/`. It has 557 quick tests and 68 slow
  ones (`docs/testing.md:9-13`). There is no top-level licence; the bundled Dialogic add-on is MIT.
- **Reusable files and classes (patterns to re-implement):**

| Path | What | Brick | Reuse |
|---|---|---|---|
| `engine/sim/trigger_system.gd:11-150` | triggers: `on`, `when`, `chance`, `do`, `once`, `cooldown`; table order; chained triggers stop at depth 4 (`MAX_DEPTH`, line 14) | B4 | adapt |
| `engine/data/trigger_rule.gd:24-144` | typed trigger vocabulary: each event kind declares its subject types and required feature | B4 | adapt |
| `engine/data/game_loader.gd:2239-2281, 2997-3039` | lint for rules that can never fire (chance 0, cooldown on a once-only rule, a condition reading a flag no trigger sets) | B4 gate | adapt |
| `gaia/engine/quests/flag_index.gd:1-40` | who writes and who reads each flag: "dead" = written, never read; "missing" = read, never written | B4 gate | adapt |
| `gaia/engine/data/validator.gd:66-96` | every reference resolves, with "did you mean" by edit distance | B4/B5 | adapt |
| `engine/data/game_schema.gd`, `tools/make_docs.gd` | one schema drives the loader, validator, editor and docs; `--check` fails on stale docs | B4/B5 | pattern |
| `sim_core.gd:1651-1667`, `tests/saves/v6`, `tests/test_saves.gd:92-108` | one migration per version, a real saved file per version, and a test that fails if the version rises without both | B3 | pattern |
| `tests/test_balance.gd:68-99`, `tools/perf_budgets.gd` | gates that test themselves: a planted 25% regression must fail and an 8% drift must pass; perf budgets scaled by the measured machine pace; `--twice` must fail and `--busy` must pass | G/B5 | adapt |
| `tests/test_checks.gd:23-44` | incremental validation equals full validation after 25 random edits | B4 | pattern |

- **Transferable patterns:**
  - Lenient at runtime, strict at validation: never promote a rule with parts that didn't parse.
  - 64-bit integers are stored as strings in JSON saves (`sim_core.gd:1446-1448`).
  - A chance roll happens only when chance < 1, so rules that always fire don't advance the random stream.
- **Pitfalls:**
  - **Medians over 5 seeds** failed about one change in four by chance; they were replaced with trimmed means over
    10–20 seeds (commit `c6c824e`).
  - **Fixed-millisecond budgets** broke when the container became 1.45× slower (commit `1f71f62`).
  - **"Never fires" is only a warning,** and `tools/validate_all.gd:34-39` exits 1 only on errors.
  - **Silent data loss** on save (`docs/TABLES_REVIEW.md:316`).
  - **A child process stalled** on a stderr pipe nobody read (`tests/test_balance.gd:82-91`).

### 11. hex_kitchen (`Andraszao/hex_kitchen`)
- **Core purpose:** a Godot 4 mobile hex puzzle: swipe a path whose ingredient multiset equals a recipe. It comes with
  a stdlib-only Python simulator, codegen and a mirror check (`CLAUDE.md`). There is no unit-test suite and no
  licence.
- **Reusable files and classes (patterns):**

| Path | What | Brick | Reuse |
|---|---|---|---|
| `scripts/data/dish_catalog.gd:561-580` | `match_recipe`: the first bag-equal recipe wins. A duplicate is permanently shadowed | B4 | **the router-shadowing lesson** |
| `tools/sim/plan_catalog.py:134-180` | one source of truth; a canonical multiset key per recipe; refuses to emit a collision | B4 | adapt |
| `tools/sim/emit_*.py --check` | codegen; `--check` exits 1 when the committed output is stale; values that shipped before codegen stay pinned | B4/B5/G | adapt |
| `tools/dump_levels.gd` + `tools/sim/check_mirror.py` | the real engine dumps its data, and the simulator's mirror is diffed against that dump, never against itself | G | adapt |
| `tools/smoke_test.gd:133-137, 183-203` | round trip: cook each recipe and get its own id back; the same seed replays, a different seed differs | G | adapt |
| `tools/sim/calibrate_par.py:27-45` | thresholds chosen from the measured distribution of distinct values, not a percentile (quantized scores) | B5 | pattern |

- **Transferable patterns:**
  - **Router examples as a gate.** Every rule's example inputs must route to that rule *first*. This catches regex
    triggers that overlap without being identical, which no canonical key can catch (B-2).
  - **Codegen with `--check`** for SPEC's action table and the CLI help (B-9).
  - **Production defaults in every harness.** A default of "ungated" spawning made five experiments invalid
    (`docs/decisions.md:644-715`).
- **Pitfalls:**
  - **Rounding.** Python's `round()` rounds halves to even while GDScript rounds them away from zero; this put two
    levels one move short (`docs/decisions.md:914-927`). C#'s `Math.Round` also defaults to rounding halves to even.
    **DORYN already passes `MidpointRounding.AwayFromZero` at all four call sites:** `Q8_0.cs:41`,
    `ExactMath.cs:171,173`, `BenchmarkRunner.cs:223`.
  - **Checks that print but don't fail:** `plan_catalog.py` reports "delivered twice" but always exits 0.
  - **String compares broke de-duplication** (`plan_catalog.py:353-369`).
  - **Doc drift:** "smoke test covers 50 levels"; it covers 666.

### 12. n8n (`Andraszao/n8n`): unmodified upstream mirror
- **Core purpose:** the n8n workflow-automation monorepo, TypeScript. HEAD `1e0a3e44` (2026-12-09), a shallow clone
  whose commits are all by upstream authors. **Licence:** Sustainable Use License 1.0, and the Enterprise License for
  `.ee` files. Ideas only.
- **Design evidence (no code to port):**

| Path | What | DORYN |
|---|---|---|
| `packages/workflow/src/interfaces.ts` | `INode` with a per-node `typeVersion`; `IConnections` keyed **by node name**; `settings.executionOrder: 'v0'\|'v1'` | keys edges by id ✓; no action versions ✗ (B-4) |
| `packages/workflow/src/workflow.ts:342` | `renameNode` must rewrite connections and every expression string that names the node | keys by id, so renaming is safe ✓ |
| `packages/workflow/src/workflow-checksum.ts` | field allowlist + sorted keys + SHA-256 | hashes exact file bytes (simpler, stricter) ✓ |
| `packages/workflow/src/workflow-structure-validation.ts` | structure checks kept apart from activation checks | five check stages ✓ |
| `packages/workflow/src/credential-domain-restrictions.ts:138-142` | an empty allowlist **allows everything** | empty `http_hosts` allows nothing ✓ |
| `packages/workflow/src/safe-regex.ts` | regex with a 250 ms timeout | non-backtracking engine, linear time ✓ |
| `packages/workflow/src/expression-sandboxing.ts`, `packages/workflow/test/expression-sandboxing.test.ts`, `packages/@n8n/expression-runtime/` | in-process `new Function` guarded by AST hooks and a growing denylist; about 100 escape tests; now moving to isolated-vm or QuickJS in WASM. Even the in-process subset caps `MAX_STEPS`, `MAX_DEPTH`, `MAX_RESULT_LENGTH` (`packages/@n8n/expression-runtime/src/native-evaluation/grammar.ts:293-314`) | no expression language ✓; template values capped at 8M chars ✓ |
| `packages/cli/src/workflow-runner.ts` (`resolvePinData`) | pinned data replaces only the pinned nodes' outputs; unpinned nodes still run live in test runs | closed-world dry runs ✓ |
| `packages/core/src/execution-engine/workflow-execute.ts` (around 2919) | v1 order sorts siblings by canvas position with a comparator that isn't antisymmetric | Kahn's algorithm, ties broken by file order ✓; the order isn't versioned ✗ (B-4) |

- **Pitfalls in upstream's design:**
  - the sandbox treadmill;
  - names used as keys;
  - order depending on canvas position;
  - an allowlist that passes everything when empty;
  - "test" runs that still have side effects.

  DORYN avoids each by construction.

---

## 3. Consolidation matrix (mined asset → DORYN brick)

Status key: ✓ DORYN already has it; ≈ DORYN does it differently, on purpose; ✗ gap, with its backlog item.

| Brick | Mined asset or lesson | Source | DORYN status |
|---|---|---|---|
| **B1 Tensor math** | fast kernel = scalar reference, bit for bit; no FMA | dora-bio `ConvLayer.cs:120`, `Simd.cs` | ✓ gate 1 (lane-order emulation) |
| | fixed reduction width, or results change with `Vector<T>` size | dora-bio `CLAUDE.md:328-331` | ✓ fixed 8 lanes; ✓ also run with intrinsics off |
| | own transcendental functions, never the host maths library | gaonet `dtrig.ts` | ✓ `DetMath` (Exp, Sigmoid, SiLU, Sin, Cos, Log) |
| | hash raw bits, never rounded values | gaonet `goldenDigest.ts:53-58` | ✓ FNV-1a over raw float bits (`Fnv64` in `KernelProbe.cs:113-117`, pinned in `Golden.cs`) |
| | explicit midpoint rounding | hex_kitchen `decisions.md:914-927` | ✓ all 4 call sites pass `AwayFromZero` |
| | per-component random streams; integer-only PRNG | gaonet `express.ts:61-83`; Godot `random_pcg` | ✓ SplitMix64, no `System.Random`; per-request seed |
| | scratch pool, one per core, one per run | dora-bio `WorkspacePool.cs`; Image-Preprocessor pools | ✓ `ScratchArena`, one per request, zeroed |
| | gather, not scatter, for parallel kernels | project-sand `sand_sim.glsl:607-684` | ≈ single thread per request today; the rule for any future parallel kernel |
| **B2 Recurrent loop** | halting combines a learned signal, a measured delta and a hard cap, not a timer | project-sand `sand_simulation.gd:498-504` (counterexample) | ✓ `HaltHead`, `Converged`, `MaxSteps` |
| | per-sample gradients, then an ordered reduction; Adam, EMA | dora-bio `Trainer.cs:188-248` | ✗ no training brick (B-11) |
| | the learning rate must not rise | v1 `DrawingCanvas.gd:971` | ✗ applies to B-11 |
| | held-out evaluation, leakage audit, pre-registration | dora-bio `PATHWAY.md`, `OverlapAudit.cs` | ✗ applies to B-11; accuracy is reported as `null` until then ✓ |
| **B3 Binary weights** | magic, version, reserved fields, flags | Godot RSRC; dora-bio `WeightsFile.cs` | ✓ 256-byte header, 60 reserved bytes, flags |
| | refuse files from the future; read old formats through branches | Godot `resource_format_binary.cpp:951` | ✓ refuses a minor above the newest it reads (1 since 2026-12-13); ✓ SPEC §3.5 evolution rules, a pinned fixture per shipped minor (B-5) |
| | checksum that is actually verified | Godot PCK MD5 never checked (counterexample) | ✓ CRC-32C on the header, the table and every tensor; gate 3 flips every byte |
| | never trust lengths from the file | Godot `:860` (counterexample) | ✓ layout derived from the configuration and checked |
| | content hash without metadata | dora-bio `WeightsFile.cs:207-208` | ≈ the file's fingerprint covers all bytes; provenance is separate |
| | temp file, fsync, rename | dora-bio `WatchFolder.cs:254` | ✓ `AtomicFile`, the only writer (gate 0 scans for others); no directory fsync (B-1) |
| | a round-trip test for every writer | Image-Preprocessor (counterexample) | ✓ gate 3 |
| **B4 JSON DAG automations** | no expression language | n8n sandbox history | ✓ templates are data |
| | key edges by node id | n8n `workflow.ts:342` | ✓ |
| | deny by default | n8n `credential-domain-restrictions.ts:138` (counterexample) | ✓ |
| | closed-world dry runs | n8n `resolvePinData` (counterexample) | ✓ fixtures for files, HTTP and the clock |
| | strict, never lenient | gaonet `_randomize.ts`; Pocket-Sim `parse_do` | ✓ unknown keys, params and schema keywords refused |
| | LLM proposes, code applies | n8n-flows Griot | ✓ Tier 2 output is validated before anything runs |
| | no shadowed rules; example inputs route to their own rule first | hex_kitchen `match_recipe`, `smoke_test.gd:133-137` | ✓ required `trigger.examples`; overlaps refused at activation and load (B-2) |
| | dead-write and missing-read lint | Pocket-Sim `flag_index.gd`, `game_loader.gd:2997-3039` | ✓ templates must resolve (missing reads refused); dead outputs warned at verify, refused at activate and load (B-6) |
| | per-node action version; versioned execution order | n8n `typeVersion`, `executionOrder` | ✓ `name@version`, exact lookups; `execution_order` recorded at activation (B-4) |
| | cap chained triggers | Pocket-Sim `MAX_DEPTH = 4` | ≈ workflows can't trigger workflows; a DAG has no loops |
| | bounded loops | n8n-flows Better Sauce | ✓ `repeat` node, unrolled at parse time (B-10) |
| | tests that check correctness, not just reproducibility | maths `hodge-conjecture.md:155-220` | ✓ observed tests don't verify; machine-authored workflows need a contract, an authored negative test and an approval (B-3) |
| | compare-and-swap for shared state | n8n-flows Griot (lost updates) | ✗ no shared-state primitive yet; required if one is added |
| **B5 CLI, daemon, bench** | exit codes 0/1/2; dependency-free option parser | dora-bio `Program.cs` | ✓ per-command allowed options (stricter than dora-bio's global set) |
| | "did you mean" suggestions | dora-bio `Program.cs`; Pocket-Sim `validator.gd:66-96` | ✓ commands, options, actions, workflow ids; SPEC's action table generated and checked (B-9) |
| | watch folder: stable-size ingest, publish by temp file and rename | dora-bio `WatchFolder.cs` | ✗ not needed yet; port when a watch mode is added |
| | a metric measures what its name says | Image-Preprocessor `get_cpu_usage` (counterexample) | ✓ sysfs caches or an empty list; accuracy `null` with its reason |
| | speed gates relative to a reference, or scaled by machine pace | dora-bio `check_bench.py`; Pocket-Sim `perf_budgets.gd` | ✓ 1 ms × measured pace × `DORYN_SLOW_MACHINE`; the bench still reports the absolute contract (B-7) |
| | read a child process's stderr | Pocket-Sim `test_balance.gd:82-91` | ✓ both pipes drained at once, with a timeout; a test floods stderr (B-12) |
| **G Validation gates** | ordered gates; stop at the first failure; zero tests counts as a failure | dora-bio `bricks.sh:98-108` | ✓ ported |
| | planted-bug self-test with a control run | dora-bio `bricks.sh:2268-2526`; Pocket-Sim; gaonet | ✓ every gate 0–6; the count in README is gated (B-8); an interrupt cleans up (B-13); CI runs it as shards that must all succeed (B-19) |
| | docs numbers gated against the code | dora-bio RESULTS markers; hex_kitchen and Pocket-Sim `--check` | ✓ gate 0: harness counts and code-defined figures; benchmark figures stay dated measurements (B-8) |
| | test-loop variants (tiering, PGO, GC, contention) | dora-bio `test_loop.sh` | ✓ intrinsics on/off in the gates; `--variants`: tiering off, PGO off, server GC, Debug (B-7); contention not covered |
| | CI policy checked by a script | dora-bio `check_workflow.py` | ✗ low priority |

---

## 4. Backlog (gaps, in priority order)

The first pass built none of these. The second pass (2026-12-09) fixed B-1, B-2, B-3, B-8, B-12 and B-13, and the third
fixed B-4, B-5, B-6, B-7, B-9 and B-10. Their **Done** notes say what was built, which sometimes differs from the
proposal. Each fix has a gate check and at least one planted bug. Of B-1 to B-13, only B-11 is open. B-14 to B-18 come
from §6's audit of the unmerged branches (2026-12-10), and B-19 from B-17's first arm64 run; all are listed there. B-17
is done, and so is B-19 (2026-12-13). B-14 and B-16 are built (branch `doryn-post-t2b`, written while T2b trained)
and ran on validation after the exam (2026-12-12, `results/post-t2b/`); B-18 is drafted in `PATHWAY_NEXT.md`, whose
defaults the owner locked and entered in PATHWAY §12 on 2026-12-12; the others are open.

| # | Gap | Evidence | Proposed change |
|---|---|---|---|
| B-1 | No writer fsyncs before rename: `WeightFileWriter.cs:19`, `Promotion.cs:69`, `ActionContext.cs:132` | dora-bio `WatchFolder.cs:254`; Godot `file_access_unix.cpp` | Use one `AtomicFile.Write` helper: temp file in the same directory, `Flush(true)`, `File.Move(overwrite)`, then fsync the directory on Unix. Test: the writer calls the helper (a seam), and a planted bug removes the flush. **Done:** `src/Doryn.Core/IO/AtomicFile.cs` (a new temporary name per write, opened CreateNew, `Flush(flushToDisk: true)`, rename, temp deleted on failure). The weights writer, the workflow store, the sandbox and `bench --out` use it, and gate 0 refuses any other write call in `src/` and `tools/`. Gate 3 checks that the flush to disk happens while the target still holds the old bytes. Not done: the directory fsync, which needs native code that Doryn.Core refuses |
| B-2 | Overlapping active phrase triggers are tried in id order and the first match wins without any warning (`DeterministicRouter.cs:46`) | hex_kitchen `dish_catalog.gd:561-580`, `smoke_test.gd:133-137` | Add an optional `trigger.examples` field (additive, schema v1 stays valid). Verify and activate route every active workflow's examples and refuse when one reaches another workflow first. At load, report pairs whose patterns accept one another's examples. **Done**, stricter: `examples` is required on phrase triggers (1–32). The validator checks that each example would reach its own workflow (trimmed, not a command or JSON call, matches, and every group parses). `TriggerOverlap.Find` tests every example against every other pattern, both ways. `Activate` refuses a candidate that overlaps an active workflow, and `LoadActive` (so `/v1/reload`) refuses both members of an overlapping pair. Limit: overlap is judged on the examples, not on the patterns' whole languages |
| B-3 | A Tier 3 draft's only test is its own observed output (`Planning.cs:140-144`), so passing it proves only that the chain is reproducible | maths §"Lean check covers less than the paper" | Mark such tests `"origin": "observed"`. Refuse activation unless the workflow has at least one test not marked observed, or a named human approval (`--approve`). **Done**, stricter (both, not either). A workflow whose tests are all observed fails verification. Every workflow not authored by "human" needs an `output_schema` (checked on every run, live or dry), an authored test that expects an error, and `--approve <name>`. `LoadActive` re-applies the policy to the activation record, and a Tier 2 proposal can't claim a human author. Output contracts can't use `$ref`, and their patterns run on the linear-time engine |
| B-4 | Actions carry no version, and the execution order isn't recorded | n8n `typeVersion`, `settings.executionOrder` | `action: "text.upper@1"` (a bare name means `@1`) and `"execution_order": 1` in the schema. The registry keeps old versions until no active workflow uses them. **Done:** the registry is keyed by (name, version), versions 1–999 with no leading zeros, and `Find` never falls back to another version: a missing one is refused at validation and at load, with the registered versions listed. `execution_order` must be 1 (schema, graph stage, and the executor again). The activation record stores `execution_order` and the resolved `name@version` list. "Keep old versions while an active workflow uses them" is enforced by refusal, not bookkeeping: retiring a version an active workflow names makes that workflow fail to load, loudly. Only version 1 exists yet, so no real upgrade has been exercised. Planted bugs: a latest-version fallback, an executor that skips the order check, a record that stores unresolved names |
| B-5 | No written rule for evolving the weight format | dora-bio formats 2→8 (`WeightsFile.cs:41-51`); Godot version branches; Pocket-Sim `tests/saves/v6`; gaonet `WEB_WIRE_SCHEMA.md` | Write it into SPEC §3: changes are additive, a new minor is written only when the file needs it, a fixture file is kept per version, and tests pin its hash. **Done:** SPEC §3.5. `tests/Doryn.Core.Tests/Fixtures/format-1.0.dwt` (74 KB, a small config whose header values all differ from the defaults) is pinned by SHA-256. Gate 3 checks there is exactly one fixture per minor, that the reader loads each into exactly `Synthetic(config, seed)`, and that the writer reproduces the current one byte for byte. Planted bug: swapping two adjacent header offsets, which the older weight tests didn't catch because they write and read with the same table. With only 1.0 shipped, "older minors stay readable" has nothing to test yet. **Update (2026-12-13):** format 1.1 shipped with its own fixture (Pass 2's header brick), so the rule now covers two minors: the 1.1 reader loads the 1.0 fixture as before, and the writer still writes 1.0, byte for byte, for a model that uses no 1.1 field |
| B-6 | A node whose output nothing reads isn't reported | Pocket-Sim `flag_index.gd` ("dead") | Add a validator finding, as a warning at verify and an error at activate, matching the least-privilege rule for scopes. **Done:** `WorkflowValidator.DeadOutputs`. A node is dead when no other node and not the output reads it, and its action has neither `file.write` nor `http.write` scope. Verify records it under `warnings`; Activate and LoadActive refuse it. The six examples have none. Limit: "read" means referenced; an output passed somewhere that ignores it still counts as used. Planted bugs: the output's references ignored, and warnings dropped at activation |
| B-7 | Gates 4 (`PromotionRoutingTests.cs:272`) and 5 (`CliTests.cs:190`) assert an absolute p99 under 1 ms | Pocket-Sim `1f71f62`; dora-bio `check_bench.py` | Keep the 1 ms contract in the bench report. In the gates, measure against an in-run reference workload, or allow `DORYN_SLOW_MACHINE` to scale the bound. Add a `test_loop.sh`-style variant run. **Done**, both: `SpeedBudget` times a runtime-only reference workload (JSON parse and print, a regex scan) in the same run and divides by its nominal median here (2.0 ms). It clamps that pace to 1–20 and multiplies by `DORYN_SLOW_MACHINE` (1–100; anything else refused). Gates 4 and 5 hold p99 to 1 ms × pace × factor; `bench` reports `p99_under_1ms` as measured, plus the budget and its inputs. `./bricks.sh --variants` (and a CI job) reruns gates 1–5's tests under tiered compilation off, tiered PGO off, server GC and a Debug build; all five were green on 2026-12-09 (296 tests each). The reference is noisy (0.6–3.5 ms here), which only ever widens the budget. The variants exposed one flaky test (a one-time tier-up allocation in the zero-allocation step check when the whole suite runs together), now measured over several windows. Planted bugs: patterns recompiled on every request (p99 about 17 ms), and an unbounded pace |
| B-8 | Numbers in README.md and SPEC.md are not gated: parameter counts, file sizes, 20 actions, the planted-bug count, the gate list | every audited repo drifted, and so did DORYN's own docs during this audit. They said 46 planted bugs where the array holds 47, and that `./bricks.sh` runs gates 0–5 when it runs 0–6. Fixed by hand. dora-bio's verdict markers show the pattern | Add a gate-0 check that recomputes these from the code (`ModelConfig` presets, `ActionRegistry.Default().Count`, the `MUTATIONS` count) and compares them with marked spans in the docs. **Done** without markers. `bricks.sh docs_check` compares the planted-bug totals and per-gate counts, the gate names and the gate ranges in README.md, SPEC.md, CLAUDE.md and the repository's CLAUDE.md §16 with `MUTATIONS` and `NAMES`. `ScaffoldTests.DocumentedFiguresMatchTheCode` does the same for the action count, MaxThoughtSteps, the vocabulary and the context sizes. Each pattern must still match somewhere, so rewording a doc can't silently retire its check. `bricks.sh mutations_check` makes the count honest: every entry must be well formed and its text must occur exactly once, so the count is of bugs gate 6 can plant. The first full run found one entry the count included but the self-test couldn't plant (a `||` in its text), and a planted bug that showed the writer grep missed `File.WriteAllBytes`; both are fixed. Benchmark figures stay dated measurements |
| B-9 | Neither unknown options nor misspelt action names get suggestions; the action table in SPEC is hand-written | dora-bio `Program.cs:1951-2029`; Pocket-Sim `make_docs.gd --check` | Add "did you mean" by edit distance to Args and the validator. Add `doryn registry --json`, plus a `--check` that diffs it against SPEC's table. **Done:** `Suggest` (Levenshtein; within max(2, length / 3) edits; ties in ordinal order; an exact name is never "corrected") for CLI commands, workflow subcommands and options, unknown actions in the validator, executor and router, and the router's unknown `/command` and workflow id. `doryn registry` prints SPEC §4.2a's table, `--json` the same as data, and `--check FILE` diffs the table between FILE's markers; gate 0 runs it on SPEC.md, and so does CI's docs job. Planted bugs: a substitution cost of 2, the option suggestion dropped, and an action description edited so SPEC drifts |
| B-10 | Bounded repetition can't be expressed | n8n-flows Better Sauce (an If back-edge, 8 iterations) | A `repeat` node with a literal count of at most 64 and its own sub-DAG, expanded at validation time so the graph stays acyclic. Or decide not to support it and say so in SPEC. **Done** (SPEC §4.3a): `{count 1–64, initial?, sub_dag {nodes ≤ 16, edges ≤ 64, result}}`, unrolled when the document is parsed by rewriting templates (`repeat.index` becomes a literal, `repeat.previous` the previous iteration's result, `nodes.<repeat>.output` the last one's). Unrolled ids (`r#i#s`) can't be written by a document. Caps: 1,024 unrolled nodes, 8,192 edges, and a new 32 MiB total of outputs per run beside the 8 MiB cap per value. No nested repeats and no "until" condition, since either would need evaluation. Planted bugs: the result read from the first iteration, a count of 65 accepted, the run cap disabled |
| B-11 | No training brick, so the weights are untrained and Tier 2 is noise. **In progress:** pre-registered in `PATHWAY.md`; T1–T4 and T2b's matrix tooling are built, in gate 6; T2b's first pass read its test split on 2026-12-12 and no arm met §9's bars, so nothing ships (`RESULTS.md`) | v1 (no held-out evaluation, rising LR); dora-bio (pre-registration, leakage audit, bootstrap intervals) | Before any training code, pre-register: data and licences (dora-bio `ext_manifest.json` model), a held-out split with a leakage audit (`OverlapAudit.cs` pattern, as n-gram overlap), a fixed tokens-per-second budget, and the adoption rule. Port `AdamOptimizer.cs` and ordered per-sample gradient sums |
| B-12 | `CliTests.cs:309` redirects the child's stderr but never reads it, so a child that writes more than a pipe buffer to stderr would stall the test | Pocket-Sim `tests/test_balance.gd:82-91` | Read stderr asynchronously (`BeginErrorReadLine`) or stop redirecting it; also assert that stderr is empty. **Done:** `CliTests.RunChild` reads both pipes at once, kills a child that outlives its timeout, and fails the test. A new test sends about 100 KB to stderr; `selfcheck`'s stderr must be empty |
| B-13 | `bricks.sh --self-test` removes its scratch root (`bricks.sh:120`) only on normal exit, so an interrupted run leaves a copy of the repository in `/tmp` (seen in this audit: a 17 MB leftover). dora-bio uses the same layout | none: found while stopping a duplicate run | Register `trap 'rm -rf "$root"' EXIT INT TERM` inside `self_test`. **Done:** the self-test's copies live under the run's log directory, which the EXIT trap removes; INT and TERM exit through it. Copies run as `exec ./bricks.sh`, so each level waits for the one below. Gate 0 interrupts a real self-test with TERM and requires that nothing of DORYN's is left. SIGKILL still can't be cleaned up after |

---

## 5. Licences: what may be copied

| Repository | Licence | Code may be… |
|---|---|---|
| project-dora-ml (v1, dora-bio) | MIT, © 2025 Zeyphrus @ Inchworm Games (`LICENSE`) | ported; same owner |
| Image-Preprocessor | MIT, © 2025 zephyrus | ported; same owner |
| godot | MIT (Expat); `thirdparty/misc/pcg.*` Apache-2.0 (`COPYRIGHT.txt`) | ported with the notice kept (and the Apache notice for PCG) |
| n8n | Sustainable Use License 1.0; `.ee` files under the n8n Enterprise License; `packages/@n8n/tournament` Apache-2.0 | **not ported**: ideas and formats only |
| gaonet, Pocket-Sim, hex_kitchen, project-sand | no licence file, so all rights reserved by default | the owner's own projects; re-implement the patterns. gaonet's `dtrig.ts` drops fdlibm's notice, so port fdlibm from upstream if needed. project-sand's art pack and sounds carry no terms |
| Bio-Dora, genetic-algo-art, maths, n8n-flows | none (empty, or prose only) | nothing to copy |

This is a reading of the licence files, not legal advice.

---

## 6. Addendum (2026-12-10): the unmerged branches

The first pass read each repository's default branch only. This addendum reads the other branches. Like the first
pass, it changes no application code.

**Method.**

- I listed every branch of the 12 repositories through the GitHub API and compared each with its repository's
  default branch.
- I read the commit messages of every branch that has commits the default branch lacks. For the 6 branches that bear
  on DORYN, I also read the changed files and the documents named below.
- DORYN's own working branch in `project-dora-ml` is left out.
- A branch's own copy of a file is cited as `branch:path`.

**What exists.** 17 branches hold 164 commits that their default branch lacks:

- maths: 7 branches, 99 commits;
- project-sand: 2 branches, 39 commits;
- hex_kitchen: 2 branches, 11 commits;
- gaonet: 2 branches, 9 commits;
- project-dora-ml: 3 branches, 4 commits;
- Bio-Dora: 1 branch, 2 commits.

Eight other branches add nothing reviewable:

- five have no commits beyond their default branch: maths `ccr-1b3ddf9d-61d3sr`, hex_kitchen
  `claude/hex-kitchen-progression-feel-4n1fl6` and `claude/unlocks-schedule-alignment-xnqvqy`, and gaonet
  `claude/substrate-v3-explore` and `claude/substrate-v3-watertight-plan-kjc3fn`;
- three gaonet branches share no history with `main`, so they can't be compared:
  - `backup/pre-image-purge`, a backup made before an image purge;
  - `claude/gaogao-3d-genome-gvrkfg`, a 3D "genome lens", last changed 2026-07-15;
  - `ws/opus-execution`, last changed 2026-07-07.

  Their last commits are web-app work with nothing for DORYN.

The other 6 repositories have their default branch only. Pocket-Sim's default branch is itself a `ccr-*` branch, which
the first pass read.

| Repository | Branch | Commits ahead | What it adds | For DORYN |
|---|---|---|---|---|
| maths | `claude/terracore-spatial-engine-d1k76u` | 45 | TerraCore: a C++ core (geodesy, S2 cells, a vector-tile mesher) loaded in Godot 4.5 as a GDExtension, a .NET domain and server, a Godot .NET client. Fuzz targets for its rule and tile parsers, a seed corpus, and a replay runner (`terracore/native/fuzz/`) | **B-15**: fuzzing with a committed replay corpus |
| maths | `ccr-a053e800-e7kgfq` | 18 | an image shuffler and "Pictoku", a daily picture puzzle | none |
| maths | `claude/pickleball-game-gdd-cx5ouo` | 14 | a pickleball game design document and a graybox prototype | none |
| maths | `ccr-b602ef85-iwnvvu` | 7 | "Kiln & Keep", a Godot 4.7 mobile prototype | none |
| maths | `ccr-d22bfc84-ej99vx` | 6 | the neuralese study: CPU-sized PyTorch experiments in continuous thought (a Coconut replica, probes, a signalling game), 1,551 lines in `neuralese/` | **§12 thought-norm check; B-18** |
| maths | `ccr-be86cf41-2xqxe3` | 5 | notes on Calabi–Yau threefolds, waves at junctions and T-duality on a grid | none |
| maths | `ccr-fa16a079-b68e8r` | 4 | a 3D coordinate grid and a string-art sketch | none |
| project-sand | `ccr-d4d612e6-yz590z` | 35 | GPU granular sand: a grain layer, force fields, colliders, a sand lab, audio, and headless gates in CI | a minimum flow depth that stops endless creep (below) |
| project-sand | `ccr-be86cf41-2xqxe3` | 4 | "String City": OpenStreetMap roads as vibrating strings | none |
| hex_kitchen | `claude/hex-kitchen-beat-ladder` | 10 (17 behind) | the beat ladder in the game; a measured "feel audit" | none new: its codegen and `--check` pattern is §2's |
| hex_kitchen | `claude/ladder-opening-realign-wip` | 1 (17 behind) | work in progress on the ladder's opening | none |
| gaonet | `claude/gaogao-refinement-recommendations-l9z82j` | 8 | print-ready exports, a perceptibility gate, a screenshot harness, `DECISIONS.md` | none new: `DECISIONS.md` is the standing-decisions log that `PATHWAY.md` §12 already keeps |
| gaonet | `claude/substrate-v3-branch-review-rrtmpi` | 1 (27 behind) | a written review of two substrate-v3 branches | none |
| Bio-Dora | `ccr-d22bfc84-ej99vx` | 2 | a pre-registered probing study of dora-bio: probes, activation patching and verdicts per seed (`PREREG.md`, `biodora/`, `results/prereg-01/`) | **§12 analysis (b); B-14** |
| project-dora-ml | `ccr-d22bfc84-ej99vx` | 1 | dora-bio brick 57: every layer of a forward pass exported, an independent reader, matched noise pairs | **B-14**: the export pattern (MIT, may be ported) |
| project-dora-ml | `claude/artificial-life-gdd-rkj1ve` | 2 (142 behind) | a design document for an artificial-life game | none |
| project-dora-ml | `claude/project-description-z6ny17` | 1 | a dora-bio PATHWAY note: a challenge submission that closed unsubmitted | none |

**The findings that matter, as read.**

- **Readable is not the same as used** (Bio-Dora, `ccr-d22bfc84-ej99vx:results/prereg-01/summary.md`).
  - **Probes read the code well.** MLP probes read dora-bio's noise-correlation code at a pixel AUC near 0.93 at the
    best layer.
  - **Patching shows the network barely uses it.** Patching that probed direction from one scene into another closed
    0.000 to 0.003 of the behaviour gap, on 50 pairs per seed. Patching the whole layer closed all of it (1.000).
  - **Lesson for DORYN:** what `--trace-latent`'s Logit Lens shows may not be what the next iterations use.
    `PATHWAY.md` §12 (2026-12-10) pre-registers a causal check on A2: iteration ablation and cross-request state
    patching, against the lens.
- **Fed-back thoughts must keep an embedding's scale** (maths, `ccr-d22bfc84-ej99vx:neuralese/README.md`).
  - The study's model is trained from scratch with a Coconut-style curriculum, seed 0.
  - With thoughts rescaled to the average embedding length, it answers 0.997 of 2,000 held-out problems.
  - Fed raw, the last hidden state is more than 10 times longer, and accuracy falls to 0.452.
  - Its other change from the paper was moving `<eot>` after the written steps ("in-place layout"). Following the
    paper, it also resets the optimizer at each stage and gives each stage its own warmup, two things DORYN's
    pre-registration rules out.
  - Its results come from one seed.
  - DORYN feeds the state back through `StateNorm` and an adapter, not raw. §12's thought-norm check measures whether
    that is enough.
  - **What the branch doesn't have:** any halting loss. Its thoughts are a fixed number of new positions, with no
    halting.
- **An absolute floor ends endless motion** (project-sand, `ccr-d4d612e6-yz590z:shaders/sand_sim.glsl`,
  `FLOW_MIN_DEPTH`).
  - A thinning flow on a face at exactly its failure slope would creep forever and keep the simulation awake. Below
    0.1 mm it rejoins the bed, and the simulation goes idle.
  - DORYN's convergence rule (‖h_t − h_{t−1}‖₂ ≤ τ_δ) is the same kind of floor. T2b's thought report (2026-12-12,
    `RESULTS.md`) shows that A2's state never reached it. At the sixth and last iteration the median step was
    0.07–0.11, against τ_δ = 0.001.
  - I found no check that compares 30 and 60 frames a second: the branch's gates run at a fixed 30.
- **Fuzz with a corpus that replays** (maths, `claude/terracore-spatial-engine-d1k76u:terracore/native/fuzz/`).
  - The branch has fuzz targets for TerraCore's rule and tile parsers, a seed generator, a seed corpus, and a replay
    runner that reruns the corpus without the fuzzer.
  - DORYN's parsers (`JsonGrammar`, `JsonValues.Parse`, the router, the daemon's request reader) are tested only by
    examples. The canary's repeated-key crash (`PATHWAY.md` §12) is the kind of input a fuzzer finds first.
  - The number of inputs replayed was not checked.

**Licences.**

- No audited branch adds a licence file except project-dora-ml's, which keeps the repository's MIT licence.
- So dora-bio brick 57's export code (`ccr-d22bfc84-ej99vx:dora-bio/src/DoraBio.Core/ActivationExport.cs`) may be
  ported, with its notice.
- maths (TerraCore and the neuralese study), Bio-Dora, project-sand, hex_kitchen and gaonet carry no licence on these
  branches. Everything taken from them here is an idea or a pattern, re-implemented in C#. Their code is never copied.
- §5's row "Bio-Dora, maths: nothing to copy" still holds for code. Their branches now also contribute ideas.

**Backlog (none changes T2b; B-17 is done, the others are open).**

| # | Gap | Evidence | Proposed change |
|---|---|---|---|
| B-14 | The A2 analyses pre-registered in `PATHWAY.md` §12 (2026-12-10) can't run: the latent loop has no way to fix its iteration count from outside or to replace the state fed into one iteration, and there is no per-iteration export | Bio-Dora's patching study; dora-bio brick 57's export and independent reader (MIT) | A seam in the latent loop, used only by an analysis command, never by `select` or `exam`. With no intervention, decodes stay bit for bit `Generator`'s, and a gate checks that. Export each iteration's state and lens, with brick 57's pattern: every value recomputes from the one before, and an independent reader checks the bytes. Built and run after T2b's exam, on validation only. **Built, not run (2026-12-10, branch `doryn-post-t2b`, written while T2b trained and compiled only after its exam):** `ILatentProbe` is the seam (`Generator.Generate(…, probe)`); `ThoughtProbe` holds the analyses and readings; `doryn probe-a2 --runs DIR` refuses to start before `DIR/exam/report.json` exists. Gate 0's `probe_check` keeps the seam out of every other path and the test split out of both files. 14 planted bugs |
| B-15 | `JsonGrammar`, `JsonValues.Parse`, the router and the daemon's request reader are tested by examples, not fuzzed | TerraCore's fuzz targets and replay runner; the canary's repeated-key crash | A deterministic fuzz harness: SplitMix64-seeded mutations of a seed corpus of plans, workflows, raw JSON calls and HTTP requests. Its committed replay corpus runs in the owning gates, and every failure found becomes a corpus entry. Properties: the grammar's complete documents are exactly those `JsonValues.Parse` accepts, within the grammar's limits; nothing throws past its documented exceptions; the router stays within its budget; the daemon answers 4xx and keeps serving |
| B-16 | The plan mask checks JSON syntax only and allows whitespace, so almost no byte is ever forced: the model spells every key and action name byte by byte | Measured on the 1,220 validation gold outputs (187,505 bytes) under a mask that knows the ActionPlan schema, the registry's 20 names and compact canonical spelling. 71% of the bytes, and a median of 70% per output, have exactly one allowed continuation. Free bytes are counted as: the kind's first byte; each action name up to its unique prefix (`text.r` for `text.replace@1`, 6 bytes); each parameter's value; whether another step follows; and a reply's text | A schema-aware mask as a second, opt-in decode, plus batched prefill of each forced run: one forward pass over the run fills the cache as single steps would. Forced bytes still need forward passes for the cache, so the saving is the batching, not skipping them. Gates: under the v1 mask, decodes don't change by one bit; under the new mask, batched prefill equals step-by-step decoding bit for bit. The new mask changes what the model outputs, so it never replaces T2b's decode. A future pass pre-registers it as an arm **Built, not run (2026-12-10, branch `doryn-post-t2b`, written while T2b trained and compiled only after its exam):** `PlanGrammar` (with `PlanSchema.AdHoc`, the 15 scope-free actions) is the automaton, opt-in through `GenerationRequest.Schema` and `think --plan --schema-mask`; `InferenceSession.Prefill` feeds each forced run in one pass, built on the batched kernels `MatMulBatched`, `MatMulQ8Batched` and `TransformerBlock.ForwardRows`. Its expectations come from a Python mirror of the automaton, which on the same 1,220 outputs measures 120,701 of 187,505 bytes forced: 64.4%, a median of 69.6% per output (74.4% of action plans' bytes, 26.0% of replies'), below the estimate above. Of the 66,804 free bytes, 57,858 are inside strings (parameter values and replies' text), 3,029 inside other JSON values, 2,880 in action names, 1,400 choose whether another step follows, 1,220 the kind, and 417 a value's first byte. Gate 6 pins that count as a dated figure. 13 planted bugs |
| B-17 | arm64 determinism is claimed but CI's arm64 job has never run | DORYN's README; gaonet's Chromium-against-Node parity tests and per-version golden digests (§2) | Run `.github/workflows/doryn.yml` by manual dispatch, or with the first PR into `main`, and record the result. Nothing needs porting: `DetMath` already gives the deterministic functions that gaonet takes from fdlibm. **Done (2026-12-10):** `workflow_dispatch` can't start a workflow that isn't on `main` (HTTP 404), so commit `226c365` added a one-run push trigger for the working branch and the next commit removed it. Run 48580811056 passed every job. On GitHub's Ubuntu 24.04 arm64 runner, gates 0–6 passed all 385 tests in 6.4 minutes, against the hashes pinned on x64: the kernel probe, three generations, the tiny `.dwt` and Adam. Gates 1, 2 and 6 passed again with `DOTNET_EnableHWIntrinsic=0`. The x64 job, the self-test (33 minutes, all 140 planted bugs) and the five runtime variants (382 tests each) passed too. The same commit raised the gates' timeout to 45 minutes and the self-test's to 90. **Not covered:** no pinned hash spans a training run, so the trainer's bits are compared across thread counts and intrinsics, not across architectures (B-19, done 2026-12-13) |
| B-18 | Candidates for the next training pass, each to be pre-registered in `PATHWAY.md` §12 before it trains | the neuralese study; Pocket-Sim's validator, which names each reference that fails to resolve and suggests one by edit distance (§2; no other structured hint was found); T2b's own results | 1. Thought rescaling, only if §12's thought-norm check reads "outside embedding scale" or "drifts". 2. A fix-hint retry arm: on a refused plan, the validator's one-line hint (a missing scope, an unread output) is appended and the model decodes once more. It is scored as its own arm, because §9 measures one attempt. The hint is text and nothing is repaired automatically, so "refuse; never repair" holds. 3. Conflicting and compound phrasing families (two requests in one; cues that point at two actions), as new families with their own leakage audit. 4. A per-stage optimizer reset, as a named ablation. **Drafted (2026-12-10, `PATHWAY_NEXT.md` on branch `doryn-post-t2b`, before any T2b export was scored):** all four, plus B-16's mask as a decode arm, read on a fresh test split because T2b's exam reads its own once. The draft binds nothing: the owner adopts parts of it into `PATHWAY.md` §12 after T2b, and `PATHWAY.md` is unchanged |
| B-19 | No pinned hash spans a training run. A seed gives one weights hash on any thread count and with intrinsics on or off, but whether arm64 trains to the same bits as x64 is not checked | B-17's first arm64 run (2026-12-10): every pinned hash matched, but the six pins (`Golden.cs`) cover the kernel probe, generation, the weight file and Adam, not the backward pass or the trainer | Pin the weights hash of a tiny seeded training run in `Golden.cs`: the tiny preset, a few steps of each arm, with A2 past its first thought stage. Gate 6 checks it with intrinsics on and off, so CI's arm64 job checks it too, and a planted bug in a backward operation must turn it red. After T2b, because it needs the full local gates and T2b's matrix holds the cores. **Built (2026-12-12):** `TrainerTests.ATinySeededRunOfEachArmKeepsItsPinnedBits` runs five steps of each arm on the tiny preset (A2 at stages 0, 0, 1, 2, 3) and hashes the final and the averaged parameters; `Golden.TrainA0`–`TrainA2` pin them, and gate 6 checks them with intrinsics on and off. Two planted bugs reassociate a product, in `Backward.RmsNorm` and in `Backward.Attend`'s softmax: of gate 6's 83 tests only the pin fails on either, because the gradient checks compare in double with a tolerance and the other trainer tests compare runs with each other. The same brick split gate 7 for CI, whose single job took 79 of its 90 minutes on 2026-12-12: five shards (`SELF_TEST_SHARDS`), each with its own unmutated control, and an aggregate job that is green only if every shard succeeded, so a cancelled shard can't pass. Gate 0's `shards_check` proves that the shards plant every bug exactly once and that the workflow's matrix lists exactly them (3 planted bugs). A bare `./bricks.sh` still plants every bug in one run. **Done (2026-12-13):** manual CI run 49043483561 passed every job. On GitHub's arm64 runner, gate 6's 83 tests passed with intrinsics on and off, so for five steps of each arm arm64 trains to the bits pinned on x64. Each shard's control was green and every shard caught all its bugs (58, 49 and 23 three times); the shards took 6.5, 7.4, 23.6, 25.9 and 23.5 minutes, and gate 7's status came 26 minutes after the run started, against 79 unsplit the day before |
