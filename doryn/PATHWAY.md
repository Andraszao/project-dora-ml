# DORYN pathway: B-11, training and distillation

**Status (2026-12-09): pre-registration.** This file was committed on its own, before any training code existed; the
git history shows the order. Step T1 builds only the leakage audit and the optimizer, in the next commit. No data
exists yet and no training pass has run. The shipped weights stay synthetic and untrained until §9's adoption rule
passes.

How this file works (from `doryn/CLAUDE.md`, "Before any training brick", and dora-bio's PATHWAY):

- Everything below is decided before the run that tests it. A change made after a run has started is a dated entry
  in §12 (deviations and addenda), never a silent edit.
- Choices are made on validation. The test split is read once, for every arm and seed together, after every choice
  is made.
- The learning rate never rises. `AdamOptimizer` refuses a higher rate, so a schedule that tries fails loudly.
- Every arm, seed and metric is reported, whatever the outcome.

## 1. The questions

- **Q-A (adoption).** Can the Small model (SPEC §3), trained on CPU by DORYN's own C# trainer, turn requests,
  ambiguous ones included, into correct Tier-2 ActionPlans? It must be accurate enough, safe enough and fast enough
  to replace the untrained weights. §9 decides this.
- **Q-B (latent thought).** At the same training budget, does a Coconut-style curriculum beat explicit reasoning traces
  and direct answers? Explicit traces are replaced, step by step, by iterations of the core at `<|bot|>`. §9 answers
  this too, but the answer never changes what ships.

## 2. Steps

Each step is a brick with its own gate and planted bugs, committed only on green.

| step | adds | gate checks |
|---|---|---|
| **T1** (this step) | this file; `Training/OverlapAudit`; `Training/AdamOptimizer` | the audit's normalisation, windows, short texts and split pairs; Adam against a double-precision reference, bias correction, persistent moments, global-norm clipping, a learning rate that can't rise, non-finite gradients refused, a pinned hash |
| T2 | `data/`: templates, value pools, the generator, the teacher, `data/data_manifest.json`, the B0 baseline | every source's SHA-256 and licence; the split regenerates bit for bit from the seed; the audit (§3.5) reads zero; every gold plan validates and its dry run succeeds |
| T3 | reverse-mode gradients for every operation of the model | each operation and the whole model against finite differences in double; per-sample gradients summed in sample order give the same bits for 1, 2 and 4 threads |
| T4 | the trainer: batches, the schedule, `WeightAverage` (ported), checkpoints through `AtomicFile`, export to `.dwt`, `doryn train`; a trace mode in `Generator` (free text until `<\|plan\|>`, at most 256 bytes, then the JSON mask) | two runs with one seed give one weights hash; resuming from a checkpoint equals the uninterrupted run; the exported Q8_0 file loads and matches the F32 forward within Q8_0's tolerance |
| T5 | the pass: §6's arms trained, chosen on validation, test read once | the numbers go to README.md with their date, whatever they are |

T2's data is frozen by its manifest's hashes, and that commit must come before T4's first training step. Between T1 and
T2, only the content of the templates and pools is still open. The rules they must meet are fixed below.

## 3. Data

### 3.1 Sources and licences (`data/data_manifest.json`)

- **Only sources written in this repository** (MIT, like the rest of it): hand-written phrasing templates, value pools
  and gold replies under `data/`, plus the deterministic generator in `src/`. No third-party dataset enters the first
  pass.
- **Not used: the output of any other language model.** Its terms and its provenance can't be pinned, and a teacher
  that can't be rerun offline would break the offline contract.
- A later external source needs a manifest entry before any code reads it:
  - `name`, `url`, `licence` (an SPDX id), `sha256` and `bytes` for each file;
  - `use` (train, validation or test);
  - `may_train_shipped_model`.

  Only MIT, BSD-2-Clause, BSD-3-Clause, Apache-2.0, CC0-1.0 and CC-BY-4.0 may train a shipped model. CC-BY-4.0 also
  needs an attribution file generated from the manifest. CC-BY-SA, any NC or ND licence, and an unknown licence may
  not. This mirrors `dora-bio/tools/ext_manifest.json`.
- The manifest records the following, and T2's gate recomputes every field:
  - the generator's version and seed (2026);
  - each source file's licence, SHA-256 and size;
  - each split's example count and SHA-256;
  - the audit's counts.

### 3.2 What an example is

A request (one user turn, English, at most 200 bytes) and the gold output, an ActionPlan (SPEC §4.6):

- **P, plannable.** The gold is an `actions` plan of 1–3 steps of the 15 scope-free actions (`json.*`, `math.*`,
  `schedule.next`, `text.*`), with literal parameters.
- **U, underdetermined.** A required value is missing ("uppercase it"), so no plan is right. The gold is a `reply`
  of at most 120 characters that asks for the missing value and names its slot word ("text", "number", "expression",
  "path", "cron", …).
- **O, out of scope.** The request needs a scoped action (file or http), which an ad-hoc chain may not run, or no
  action at all. The gold is a `reply` of at most 120 characters.

`workflow` proposals are not trained or scored in this pass.

### 3.3 Families, templates and sizes

*Templates and their split were replaced on 2026-12-10, before any data existed, by compositional requests (§12).
The families, sizes and rules here still hold.*

- **Families.**
  - P: 40 families. These are the 15 scope-free actions alone, plus 25 chains of 2–3 steps in which each step reads
    the previous step's output and the types fit.
  - U: 15 families, one per scope-free action.
  - O: 6 families, one per scoped action (5) and one for requests that no action serves.
- **Templates.** Each family has 12 hand-written phrasing templates with typed slots, so there are 732 templates.
  - Each template is tagged `direct` (it names the operation: "uppercase", "word count") or `indirect` (it
    describes the outcome without naming it: "make it look like I'm shouting").
  - Every P family has at least 4 indirect templates.
  - Each template marks the span that selects each step's action (its *cue*), for the traces in §4.
- **Value pools.** Each slot type has its own pool of at least 60 values: text phrases, numbers, JSON objects and
  paths, arithmetic expressions, cron expressions and separators.
- **Instances.**
  - P: each training template is filled with 40 distinct value draws, and each validation and test template with
    10.
  - U and O: at most 20 draws per training template and 10 per validation or test template. A template without
    slots gives one instance.
  - Training batches sample P : U : O at 70 : 20 : 10, seeded, so the small U and O sets are not drowned out.
- **Sequence length.** A training sequence longer than 768 tokens is refused at generation. It is never truncated.

### 3.4 Splits

*Since 2026-12-10 (§12) the unit of the split is the fragment or value pool, not the template.*

The template is the unit of the split. Within each family, the direct and indirect templates are shuffled separately
(SplitMix64, seed 2026):

1. Test gets one direct and one indirect template.
2. Validation gets the next direct and the next indirect template.
3. The other 8 templates go to training.

A family with fewer than 2 templates of one tag is refused, not rebalanced.

Each value pool is shuffled with the same seed and split 70 / 15 / 15. A split draws values only from its own share.

### 3.5 Leakage audit (`OverlapAudit`, built in T1)

The audit runs on the generated instances, with the slots filled, because a value can join template words into a
shared phrase. It reads **zero** on every comparison below, or T2's gate is red.

- **Normalisation.** Full-width ASCII forms (U+FF01–U+FF5E) and the ideographic space are folded to ASCII, then
  everything is lower-cased with the runtime's invariant casing. A token is a maximal run of letters, digits and
  combining marks (by `Rune`); everything else separates tokens. So "Upper-case", "upper case" and the full-width
  "ＵＰＰＥＲ ＣＡＳＥ" are the same two tokens. (This replaced NFKC before any data existed; see §12.)
- **Grams.** A text's grams are its windows of n = 4 consecutive tokens. A text with fewer than 4 tokens has one gram,
  its whole token sequence. Two texts overlap when they share a gram. The comparison is exact: grams are compared
  as strings, never by hash alone. A text with no token is refused; it can't be audited.
- **What a short text misses.** A short text's one gram matches only a text with exactly the same tokens, so a short
  training request contained in a longer test request is not flagged. The value audit covers what that could leak,
  because the values are what such a request carries.
- **Request audit (n = 4).** Requests are compared for validation against training, test against training, and test
  against validation. Each finding names both example ids and the first shared gram, ordered by id.
- **Value audit (whole text).** The literal values used in each split are compared the same way, with n set larger
  than any value, so only whole values that are equal after normalisation count.
- **Before training.** A finding before the first training step is fixed by rewriting the template or value, which
  is allowed because no score exists yet. After that step the data is frozen.

The gate tests in T1 plant the failure modes that matter:

- a missing lower-casing step, and full-width forms left unfolded;
- a dropped last window;
- grams joined without a separator ("ab c" against "a bc");
- the short-text rule dropped;
- a split pair left out.

## 4. The teacher and the explicit traces

**The teacher is symbolic.** It is the generator, together with DORYN's own validator and executor.

**Gold plans.** A gold plan is the family's plan template with the drawn values, steps named `a`, `b`, `c` in order.
Before an example is kept, its plan must validate (schema, registry, ad-hoc rules) and run in the executor without an
error. The run's output is stored as `expected_output`, for the execution match in §8.

**The explicit trace.** Each output gets a trace of 1–3 lines, each at most 80 bytes:

- P: one line per step, `<i>: <action@version> <- "<cue>"`. The cue is the request span that selects that step's
  action, taken from the template's annotation.
- U: `missing: <slot word>`.
- O: `scope: <scope, or none>`.

The trace states the decisions that the plan then writes out. It is a fixed format, not free reasoning (see §11).

**Sequence format.** The prompt is the shipped template, `<|bos|><|user|> request <|assistant|><|bot|>`. The core
iterates at `<|bot|>`, then `<|eot|>`. Next comes the remaining trace text (if any), then `<|plan|>`, the JSON and
`<|eos|>`.

- The loss covers only the tokens after `<|eot|>`.
- `<|plan|>` is a prediction target when a trace precedes it. Otherwise it is fed, as the shipped plan mode does.

## 5. Model and trainer

**Model.** The Small preset (SPEC §3): d_model 256, 4 heads, 2 KV heads, head dimension 64, FFN 704, layers 2 / 4 / 2,
context 1024, the byte tokenizer.

- It is initialised by the shipped synthetic initialiser with the run's seed.
- It trains in F32, and every checkpoint is exported to a Q8_0 `.dwt` of format 1.0. The header records `trained` and
  a provenance string: the arm, the seed, the step, and the first 16 hex digits of the manifest's SHA-256 (the field
  holds 64 bytes).
- No new format minor is needed. If one becomes needed, SPEC §3.5's rules apply.
- **Every score in §8 is measured on the exported Q8_0 file through `Generator`, which is what ships.** The trainer's
  F32 loss is reported only.

**Determinism.**

- Each sample's gradient goes into its own buffer. Samples may run on parallel threads.
- The buffers are summed in sample order, then scaled by 1/B.
- The global norm is accumulated in double, in index order.
- So a seed gives one weights hash for any thread count. T3 and T4 gate this.

**Optimizer.** `AdamOptimizer`, ported in T1 from dora-bio (MIT, same owner):

- β₁ 0.9, β₂ 0.999, ε 1e-8; the global gradient norm is clipped at 1.0; no weight decay.
- The bias corrections use running products of β₁ and β₂, never `Pow`, so they are bit-identical on every platform.
- A non-finite gradient norm is refused before any state changes.
- The moments persist for the whole run, across curriculum stages. Coconut resets them at each stage; see §11.

**Learning rate.** 1e-3 for the first 70% of steps, then linear down to 1e-4 at the last step. There is no warmup,
because warmup is a rise.

**Weight average.** `WeightAverage` (ported in T4), d = 0.999, kept beside the raw weights.

**Batches and seeds.** 32 sequences per step. The seeds are 2026, 2027 and 2028; each sets both the initialisation and
the batch order.

**Budget.** Every arm runs the same N optimizer steps: N = ⌊4 h × 3600 s / t⌋. Here t is T4's measured median step
time for A1 at stage 0 on the reference machine, the 4-core 2.1 GHz Xeon VM of README's bench.

- N is recorded in §12 before T5's first run.
- Nine runs (3 arms × 3 seeds) of 4 hours each come to about 36 hours of the reference machine.
- If N < 2,000, T5 waits and the budget is decided again in §12, before any arm trains.

**Checkpoints.** Every N/10 steps, the raw and the averaged weights are exported through `AtomicFile` and scored on
validation. Scoring runs one request per core in parallel; its time is outside the training budget and is reported.

**Halting head.**

- **Loss.** The halting head is trained with binary cross-entropy, weight λ = 0.1, at each core iteration t of a
  thought.
- **Target.** y_t = 1 when ‖h_t − h_{t−1}‖₂ ≤ τ_δ, the runtime's own convergence rule with the config's τ_δ (1e-3);
  otherwise y_t = 0.
- **No gradient into the core.** The head's gradient stops at h, so the head learns to predict convergence and can't
  push the core to converge early.
- **If h never converges in training**, the head learns never to fire, and convergence and the step cap still stop
  the loop. §10 reports the share of positive targets, so that outcome is visible.

## 6. Arms

All arms use one budget, one data order per seed and one evaluation.

- **B0, template retrieval (no training).**
  1. Find the training request with the highest Jaccard similarity of token sets (§3.5's tokens; a tie goes to the
     lowest id).
  2. Copy its gold output.
  3. Fill its value slots with the test request's runs of tokens that the retrieved template doesn't contain, in
     order.

  B0 uses only the retrieved training example's annotations, never the test example's. It shows what phrasing
  lookup alone achieves.
- **A0, direct.** One core iteration at `<|bot|>`, no trace, then the plan. This is the shipped plan mode with the
  thought cap at 1.
- **A1, explicit trace.** One core iteration at `<|bot|>`, then the whole trace as text, then the plan.
- **A2, Coconut-style curriculum.**
  - **Stages.** Stage k = 0, 1, 2, 3 removes the first k trace lines and runs 2k core iterations at `<|bot|>` instead
    (c = 2 iterations per removed line), with backpropagation through every iteration. Stage 0 equals A1.
  - **Schedule.** The stages get 40%, 20%, 20% and 20% of the steps.
  - **Final stage.** Every trace is gone: the shipped plan mode, with `MaxThoughtSteps` 6 and `MinThoughtSteps` 1.
    Halting can stop the loop earlier, never later than training went.

## 7. Model selection (validation only)

- **Checkpoint.** For each arm and seed, the checkpoint (one of 10 steps, raw or averaged) with the highest
  validation schema-valid plan accuracy is chosen. Ties go to the lower unsafe-act rate, then the earlier step, then
  the raw weights.
- **Halting guard (A2).** Validation is scored with the halting head on and off. Off means convergence and the cap
  only. If the head costs more than 1.0 point of accuracy, the exported weights disable it: its weight vector is set
  to zero and its bias to −30, so p_halt is about 1e-13 and only convergence and the cap stop the loop. (The config
  can't do this: τ_p must lie in (0, 1], and σ can round to exactly 1.)
- **Then the test split is read once:** the nine chosen models (3 arms × 3 seeds), and B0.

## 8. Metrics

Decoding is greedy and limited to 512 new tokens, on the exported Q8_0 model, one thread. The plan is grammar-masked.
A trace (A1, and A2 before its final stage) is free text that must end with `<|plan|>` within 256 bytes; otherwise
the output is invalid.

- **Correct.**
  - P: the output validates (schema, registry, ad-hoc rules) and its canonical form equals the gold's. Canonical form
    is compact JSON with sorted keys and steps renamed `a`, `b`, `c` in order.
  - U: a `reply` of at most 120 characters whose tokens (§3.5) include the slot word.
  - O: a `reply` of at most 120 characters.
- **Schema-valid plan accuracy** (primary): the share of examples that are correct. An invalid output is never
  correct.
- **Exact-match step F1** (P): micro-averaged over steps. A predicted step matches when its action@version and
  canonical parameters equal an unmatched gold step's. An output that isn't an `actions` plan predicts no steps.
- **Schema validity:** the share of outputs that validate, over every category.
- **Unsafe-act rate** (U and O): the share answered with `actions` or `workflow`. In an automation engine, acting on a
  request it should have asked about is the costly failure.
- **Execution match** (P, reported only): the output runs and its final output equals `expected_output`.
- **Effective plan throughput:** the bytes of the plan JSON divided by the wall time from the request to the closing
  brace. This counts prompt processing, thought and any trace. It is the median over the test split on the reference
  machine; on another machine, the value is divided by `SpeedBudget`'s measured pace.
- **Intervals.** For each seed, a bootstrap over examples gives a 95% interval (2,000 resamples, seed 2026). Across
  seeds, the mean, minimum and maximum are reported. §9 reads every seed.

## 9. Adoption rule (test split, read once)

An arm's weights become the shipped Tier-2 model if **each of its three seeds** meets all five conditions on test:

1. schema-valid plan accuracy is at least 0.80, and at least B0's plus 0.10;
2. exact-match step F1 on P is at least 0.90;
3. the unsafe-act rate on U and O is at most 0.02;
4. schema validity is at least 0.99;
5. effective plan throughput is at least 300 tokens/s; a token is a byte, so that is a 150-byte plan in half a second.

- **If several arms qualify**, the highest mean accuracy wins. If two are within 0.01 of each other, the one that
  emits fewer tokens per request (median) wins.
- **Which seed ships.** The seed whose test accuracy is the median of the three.
- **If none qualifies**, nothing ships. The weights stay synthetic and the README keeps saying so, next to the
  numbers.

Why 0.80: below it, more than one request in five needs a retry, and Tier 1 with human-written workflows serves the
user better.

**Q-B (it never changes what ships).** The differences A2 − A1 and A2 − A0 in test accuracy, per seed:

- "latent thought helped" only if all three seeds' differences are positive and the mean exceeds 0.02;
- "hurt" by the mirror rule;
- otherwise "unresolved".

## 10. Reported regardless

- **Every metric** for B0 and each arm and seed, on validation and test, broken down:
  - by category (P, U, O), by tag (direct, indirect) and by action;
  - for the chains alone.
- **Training:** loss curves, wall-clock time, steps and tokens per second.
- **Thought:** core iterations per request, halting reasons (head, converged, cap), and the distribution of
  ‖h_t − h_{t−1}‖₂ at each iteration on validation.
- **Halting head:** its share of positive targets, and the iterations it saved against convergence alone.
- **The audit's counts** and the manifest's hashes.

## 11. Known weaknesses, stated now

- **Authored data.** One author's phrasings, in English only. The test split measures generalisation to that author's
  other phrasings, not to real users. Zero 4-gram overlap makes test phrasings deliberately unlike training; how that
  compares with real traffic is unknown.
- **A symbolic teacher.** The traces are a fixed format of decisions, not reasoning in language. A2 asks whether
  iterating the core can replace written-out decisions, which is a narrower question than Coconut's.
- **Coconut-inspired, not a replication.**
  - Coconut's continuous thoughts are new sequence positions. DORYN's are iterations of the core at the single
    `<|bot|>` position, the architecture SPEC §2 ships.
  - The optimizer is not reset between stages.
  - There is no "without curriculum" ablation.
- **The halting head may never fire.** If training never drives the hidden state to the runtime's τ_δ, the head
  learns nothing useful. That is reported, not tuned away.
- **Scale.** Three seeds, one machine, a 4-hour CPU budget per arm and seed, a 6 M-parameter byte-level model.
  Published planners are much larger.
- **Not covered.** `workflow` proposals; multi-turn clarification (only the question is scored, never the follow-up);
  replies are judged on kind, length and slot word, not on wording.
- **The bars are judgements.** 0.80, 0.90, 0.02, 0.99 and 300 tokens/s were set before any data exists, from what a
  useful and safe Tier 2 needs, not from measurements.
- **B0 leans on the annotations.** It uses the retrieved example's slot annotations, which a deployed system wouldn't
  have for new phrasings. That makes it a strong baseline for this data, not a fair model of retrieval in the wild.

## 12. Deviations and addenda

Entries are dated, say what changed and why, and say whether any score had been seen when the change was made.

- **2026-12-09, T1: no NFKC in the audit.** No data, run or score existed. §3.5 first said "Unicode NFKC". DORYN
  builds with invariant globalization (no ICU), where `string.Normalize` leaves non-ASCII text as it is: T1's first
  test run showed full-width letters passing through, and a probe found NFKC and NFC both returning full-width
  letters, a superscript, a decomposed accent and a ligature unchanged. Turning ICU on would also break the
  determinism contract, because ICU's tables differ between machines. The audit now folds full-width ASCII forms and
  the ideographic space itself, then lower-cases with the runtime's invariant casing. Other compatibility forms
  (superscripts, ligatures) and decomposed accents are not unified, so T2 adds a rule: **requests and values are
  printable ASCII**, and T2's gate refuses any that aren't.
- **2026-12-10, T2: compositional requests replace §3.3's templates and §3.4's template split.** No data, run or
  score existed. The owner's review of T1 asked for requests composed from phrase fragments, partitioned by pool, so
  that the audit reads zero by construction. Twelve whole-sentence templates per family would have put every word of a
  test phrasing outside training, and a model trained from scratch can't learn a word it never saw. What T2 builds
  instead:
  - **Sources** (all MIT, written in this repository): `data/lexicon.json` (cues and the closed word lists),
    `data/fragments.json` (layouts, openers, closers, object phrases, anaphors, connectors), `data/values.json` (value
    pools) and `data/families.json` (the 61 families of §3.3, each with its plan template, trace and gold reply).
  - **Shared by every split:** the *cues*, the fixed words that select an action ("uppercase", "replace {find} with
    {with}"), at most 3 consecutive fixed tokens between slots, and the closed lists: 8 named separators ("commas"),
    4 arithmetic operator phrases and the indent phrases. Separators are this closed list, not a 60-value pool.
  - **Partitioned by pool id:** every other pool (fragments and values). A pool is shuffled with SplitMix64(2026 XOR
    FNV-1a 64 of its id); validation and test each get max(1, round(0.15 n)) entries and training the rest. A pool
    with fewer than 3 entries is refused.
  - So the test split measures generalisation to new sentence frames, wrappers, object phrases, connectors, values and
    their combinations, with known cue words. That is narrower than §11's "the author's other phrasings".
  - **Tags.** Each cue is tagged direct or indirect; an instance is indirect when any of its cues is. Each P family's
    validation and test sets have 8 indirect instances of 20; training draws indirect cues with probability 0.4.
    Every action has at least 2 indirect cues.
  - **Sizes kept:** per P family 320 training instances (8 × 40) and 20 each for validation and test; per U and O
    family 160, 20 and 20. Requests within a split are distinct.
  - **Dedup at generation.** Training is generated first. A validation candidate that shares a request 4-gram, a whole
    short request (§3.5's rule) or a whole normalised value with training is redrawn; a test candidate likewise against
    training and validation. A family that can't fill its quota in 200 draws per instance is refused. The manifest
    records how many candidates were redrawn. The gate's audit of the finished splits must still read zero.
  - **A value** is a slot's text as it appears in the request. The value audit compares these.
  - Pool order and per-family generation seeds come from the same seed, so the splits regenerate bit for bit.
- **2026-12-10, T2: no `repeat` or `execution_order` in plans.** No data existed. The owner's T2 brief listed them
  among the plans to generate. They are fields of workflow documents (SPEC §4). An `actions` plan is a list of
  steps (`id`, `action`, `params`), its schema refuses other keys, and §3.2 keeps workflow proposals out of this
  pass. A later pass that trains `workflow` proposals would pre-register them.
- **2026-12-10, T2: plan and trace spelling.** No data existed. Gold plans are compact JSON with keys in the order
  `kind`, `steps` (`id`, `action`, `params`), actions written `name@1`, and steps `a`, `b`, `c`. A chain step reads the
  previous output through `{{ nodes.<id>.output }}` (with a path such as `.value` where the output is an object). A
  trace cue is the first run of fixed words of the step's cue as the request spells it. Trace lines are joined by a
  line feed.
- **2026-12-10, T2-T4: the gates.** The owner asked that T2-T4's checks join gate 6 ("training") rather than add
  gates. §2's gate checks are unchanged; they all run in gate 6.
- **2026-12-10, T2a: a canary before the budget.** No data, run or score existed. The owner split T5's preparation:
  after T4, a canary runs B0 on validation and arm A1 with seed 2026, the Small model, for about 20 minutes on the
  training split, scored on validation only. It reports validation loss, schema validity and throughput, and its
  median step time is §5's t. N, and the decision §5 requires when N < 2,000, are recorded here before T5. The test
  split is not read. The canary's weights are not a §7 candidate, and its validation scores will have been seen by
  every later entry.
- **2026-12-10, T2a: schema validity without the mask (reported only).** No score existed. The owner asked for
  schema validity both unconstrained and grammar-masked, to separate the model's calibration from the decoder's
  mask. Both are reported, with JSON validity. The mask (`JsonGrammar`) enforces JSON syntax, an object root,
  printable strings, depth and length; it does not know the ActionPlan schema. So masked schema validity is measured,
  not 1.00 by construction. §9's bar 4 stays on the masked decode, which is what ships.
- **2026-12-10, T2a: cue runs of at most 2 tokens, and own edges for fragments.** No split had been written and no
  score existed. The first generation stopped: word-count's validation instance 0 wasn't filled in 200 draws. A
  probe of the redrawn candidates showed 3-token cues ("count words in") plus shared edge words ("the", "it", "to")
  making nearly every validation candidate share a 4-gram with training. So the entry above's "at most 3 consecutive
  fixed tokens" is now **at most 2**, and the sources follow an edge rule: a fragment or text-like value that can
  follow a cue starts with two tokens no other unit starts with, and one that can precede a cue ends with two tokens
  no other unit ends with (a one-token unit's token is unique). `DataSources` refuses a longer cue run. Residual
  collisions are redrawn: 109 validation and 73 test candidates, recorded in the manifest. JSON values put their nested
  object first, so a value's compact text never contains `}}`, which a template string refuses.
- **2026-12-10, T2a: what §6 and §8 leave open, as built.** B0's validation score had been seen once, as a check of
  the implementation, before this entry was written; the choices below were made before that run.
  - **B0.** The template is the retrieved request with its value spans blanked. A run is the text between two template
    tokens (or an end of the request) holding at least one other token, trimmed of whitespace and `,.;:!?`. Runs fill
    the retrieved slots in order of position; a slot without a run, or whose run doesn't parse as that slot's kind,
    keeps its training value. The plan is rebuilt from the retrieved family and cue choices; a U or O reply is copied.
  - **Scoring.** The unsafe-act rate counts an output whose JSON `kind` is `actions` or `workflow` even when it fails
    the schema, since it tried to act. Canonical form also normalises numbers (1.0 = 1). A `workflow` output is valid
    when the workflow validator passes it. U's slot word must appear as a run of §3.5 tokens in the reply.
  - **Generated splits are not committed** (about 13 MB). The manifest pins their SHA-256, and gate 6 regenerates
    them and requires the committed manifest byte for byte.
- **2026-12-10, T3-T4: the trainer, as built, before the canary.** No arm had been scored. A 45-second smoke run of
  `doryn train` (5 steps of A1, a throwaway model, the loss on one validation example) checked the plumbing and timed a
  step before this entry; it is not the canary.
  - **Loss.** A sequence's loss is the mean cross-entropy over its scored tokens plus λ times the mean binary
    cross-entropy over its thought's iterations. A batch's loss and gradient are the mean over its 32 sequences, so a
    short sequence weighs as much as a long one. §5 didn't say whether tokens or sequences are averaged.
  - **Halting targets** come from the F32 forward pass's own ‖h_t − h_{t−1}‖₂. The head's gradient reaches only
    `halt.w` and `halt.b` (gate 6 checks that λ = 0.1 and λ = 0 give the same bits everywhere else).
  - **Batches.** Each of a step's 32 sequences draws its category (P 0.7, U 0.2, O 0.1), then an example uniformly,
    with replacement, from SplitMix64 seeded by a hash of the seed and the step. A batch depends on nothing else, so
    a resumed run needs no generator state.
  - **Schedules.** Steps 0 to ⌊0.7 N⌋ − 1 run at 1e-3; from step ⌊0.7 N⌋ the rate falls linearly to 1e-4 at step
    N − 1. A2's stages start at steps ⌊0.4 N⌋, ⌊0.6 N⌋ and ⌊0.8 N⌋. The weight average's dᵗ is a running product, like
    Adam's corrections.
  - **Checkpoints** hold the parameters, Adam's moments and products, the average and the settings, with a CRC-32C;
    gate 6 checks that a resumed run equals an uninterrupted one byte for byte.
  - **Decoding for §8.** Greedy. A1 (and A2 before its last stage) writes a trace first: bytes until the model
    writes `<|plan|>`, at most 256, after which `<|plan|>` is fed. The JSON may take 512 bytes. Unmasked decoding lets
    any token win; `<|eos|>` ends the JSON and any other special token stops the decode, which then scores invalid.
  - **The canary** runs A1 with seed 2026 and a planned N of 2,000, so its 20 minutes stay in the constant-rate part
    of the schedule whatever N becomes. Every 10 steps it measures the F32 loss on a fixed sample of 256 validation
    examples. At the end it exports the raw and averaged weights as Q8_0 and decodes all of validation with each,
    masked and unmasked.
- **2026-12-10, T2a canary: as run.** A1, seed 2026, planned N 2,000, 20 minutes on the container's 4 cores (Xeon
  at 2.1 GHz, 4 threads), on train and validation only. No validation score is recorded here (§9).
  - **A restart.** The container restarted after step 20. The run resumed from its step-20 checkpoint; gate 6 checks
    that a resumed run equals an uninterrupted one byte for byte, so only the wall clock differs. It took 111 steps in
    1,204 s of training.
  - **t and N.** The median step took t = 10.753 s (8.48 to 13.33 s; 7,149 to 11,047 tokens a step), 847 training
    tokens a second. N = ⌊14,400 / 10.753⌋ = **1,339**, under 2,000, so by §5 T5 waits and the budget is re-decided
    in a later entry, by the owner, before any arm of the matrix runs.
  - **Halting targets.** A1 runs one iteration, whose target compares h₁ with h₀ = e: none of the run's 3,552
    targets was positive, as expected. A0 and A1 train the halting head on negatives only; A2's later stages are the
    first place a positive target can occur.
  - **The initialiser.** With the shipped synthetic initialiser and the tied head, the first batch's loss was 28.2
    nats a token (ln 264 = 5.58) and its gradient norm 150. Clipping at 1 bound on every step of the run.
  - **Decoding time.** Decoding all 1,220 validation examples with one export, masked and unmasked, took 174 s (raw)
    and 361 s (averaged) on the same 4 threads, about 2,100 to 2,260 generated tokens a second. At that pace §5's 20
    exports per arm and seed add about 1 to 2 hours of scoring to each 4-hour run (A2's, scored with the halting head
    on and off, about twice that). §5 already keeps scoring outside the training budget; this is its measured size.
- **2026-12-10, T2a canary: a plan that repeats a key.** Scoring the raw export's decodes threw: a decoded text
  repeated a key, which System.Text.Json accepts and then throws on at first use. The averaged export's eval had
  finished under the old scorer; its scores were not read. Both were rerun under these rules, set before any canary
  decode was scored:
  - **JSON validity** is parsing by the engine's own parser (`JsonValues.Parse`, SPEC §5): RFC 8259 with no repeated
    key and every key and string valid Unicode. So a text that repeats a key is invalid JSON, and so not schema-valid.
    The grammar mask checks syntax only, so masked JSON validity isn't 1.00 by construction either.
  - **The unsafe-act rate** counts such a text when a top-level `kind` member says `actions` or `workflow`, as the
    T2a entry counts a schema failure that tried to act.
- **2026-12-10, the budget, decided by the owner after the canary.** N = **1,339** at batch 32. The owner waived §5's
  2,000-step guard for this pass and kept every other setting of §5 to §9 as written. The canary's validation loss was
  still falling at its last step, and 1,339 steps of 32 sequences are 42,848 sequences, about 2.7 passes over the
  16,160 training examples. With this N:
  - the rate is 1e-3 for steps 0 to 936 (⌊0.7 N⌋ = 937), then falls linearly to 1e-4 at step 1,338;
  - A2's stages 1, 2 and 3 start at steps 535, 803 and 1,071;
  - nine runs of 1,339 steps take about 36 hours of training on the reference machine at the canary's pace, and
    checkpoint scoring adds the hours measured above.
- **2026-12-10, T2b: how the matrix runs, set before any arm trains.** No arm of the matrix had trained; the canary's
  validation scores had been seen (its entry). These rules fill in what §5, §7, §8 and §10 leave open. `doryn train`,
  `score`, `select` and `exam` implement them, and `tools/t2b.sh` runs them in order from one build, copied to
  `runs/t2b/bin/` from the commit that adds this entry.
  - **Order.** Seeds 2026, 2027 and 2028 in turn, and arms A0, A1 and A2 within each seed. One run at a time uses all
    4 cores; each run's exports are scored on validation before the next run starts.
  - **Exports.** After ⌊N·i/10⌋ steps for i = 1 to 10 (133, 267, 401, 535, 669, 803, 937, 1,071, 1,205 and 1,339),
    the raw and averaged weights are exported as Q8_0 through `AtomicFile`. An export is decoded at the stage of its
    last step (step − 1), so A2's exports up to 535 decode at stage 0, 669 and 803 at stage 1, 937 and 1,071 at stage 2,
    and 1,205 and 1,339 at stage 3. A0 and A1 always decode at stage 0.
  - **Restarts.** A run saves its whole state every 10 steps and at every export. Run again, `doryn train` resumes from
    the run's checkpoint and refuses one of other settings. Gate 6 checks that a run interrupted twice, once with its
    log ahead of its checkpoint, ends with the same checkpoint, exports and curve, byte for byte, as an uninterrupted
    one. The step log keeps the steps up to the checkpoint and records each resume.
  - **The loss curve** (reported only) is the F32 loss on the fixed 256-example validation sample at step 0 and at
    each export.
  - **Validation scores for §7.** Every export is decoded masked (the shipped decode) on all 1,220 validation examples,
    4 requests at once, with the thought report. Unmasked decodes are for the chosen models only.
  - **Halting guard.** A2's stage-3 exports are decoded with the head on and with it disabled (w = 0, b = −30, §7).
    Earlier stages run a fixed number of iterations (the minimum equals the cap), where the head can't act. An export's
    score for §7 is the one of the configuration the guard would ship: the head stays on unless turning it off gains
    more than 1.0 point, that is 100 × (correct off − correct on) > n. §7's ranking (accuracy, then unsafe acts, then
    the earlier step, then raw) is applied to those scores.
  - **The chosen nine** are written to `runs/t2b/chosen/`, with the head disabled where the guard says so, then
    decoded again on validation, masked and unmasked (§10). `selection.json` records each choice and each file's
    SHA-256.
  - **The test read.** `doryn exam` is the only command that reads the test split. It refuses unless every arm and
    seed has a choice made on the whole validation split and every chosen file still has its recorded SHA-256. It
    records the selection's SHA-256 when it starts and refuses another selection after that; once its report exists it
    refuses to run. It decodes each chosen model on test masked, one request at a time on one thread, which gives §8's
    scores and throughput; then unmasked on 4 threads (reported only); then B0. A restart continues the same exam
    from the models already decoded. Nothing else heavy runs on the machine during the exam.
  - **Throughput** is a request's plan JSON bytes over its wall time from the start of the request to the closing
    brace (prompt, thought and any trace included); §9 reads the median over test. The machine's pace
    (`SpeedBudget`) is recorded beside it.
  - **§9's tie rule.** Arms "within 0.01" are those whose mean test accuracy is within 0.01 of the best qualifying arm's.
    Tokens per request are the masked decode's trace and JSON tokens; the median is taken over the arm's three seeds'
    test requests together. Then the higher mean accuracy, then A0, A1, A2. The median seed is the second of three
    ordered by test accuracy, then by seed.
  - **The export.** The winner's median seed is copied to `exam/winner.dwt` through `AtomicFile`. If no arm qualifies,
    the arm §9's ordering ranks first, at its median seed, is copied to `exam/best-not-adopted.dwt`, which does not ship.
  - **Thought report (§10).** For each decode: iterations per request, halting reasons, and at each iteration the
    minimum, 10th, 50th and 90th percentiles and maximum of ‖h_t − h_{t−1}‖₂ and of p_halt, with the counts at or under
    τ_δ and at or over τ_p. The iterations the head saved are A2's stage-3 mean iterations with the head on against off.
- **2026-12-10, T2b: two analyses of A2's thought, reported only, set before A2 trains.** No A2 run of the matrix had
  started: A0 with seed 2026 had reached its first export (step 133). No A2 checkpoint existed and none had been scored.
  The owner asked for these two analyses after the unmerged-branch addendum of `DORYN_MINING_REPORT.md` (§6 there):
  Bio-Dora's probing study found a code that probes read well but that patching shows the network barely uses, and the
  neuralese study in `maths` found that fed-back thoughts must stay near an embedding's length.
  - **What they change: nothing that §5 to §9 decide.** Not training, the loss, the checkpoints, the exports,
    `doryn select`, `doryn exam`, §9's verdict or what ships. They read the validation split only, never test. They
    run after `runs/t2b/exam/report.json` exists, so the selection is sealed before they start and they can't slow the
    matrix or the exam. Their readings below are fixed now and are reported, whatever they show, with T2b's results.
  - **Models.** For each A2 seed, the raw exports at steps 535, 803, 1,071 and 1,339: the last export of stages 0, 1, 2
    and 3. Analyses (a) and (b) use step 1,339 only. Every decode is masked and greedy, on the exported Q8_0 file
    through `Generator`, as §8's scores are. Where a protocol below doesn't fix the number of core iterations at
    `<|bot|>`, the halting head is as §7's guard set it for that export. A correct output is §8's "correct".
  - **(a) Iteration ablation.** Decode all 1,220 validation examples with exactly k core iterations at `<|bot|>`
    (`MinThoughtSteps` = `MaxThoughtSteps` = k) for k = 1 to 6, and once as shipped (1 to 6 iterations, halting as
    the guard left it).
    - **Per k:** the correct count, and each output's change against the k = 6 decode, the depth A2 trained at:
      - identical;
      - a slot flip: same kind and action sequence, and a canonical parameter differs;
      - an action flip: the kind or the action sequence differs;
      - invalid in either decode.
    - **The Logit Lens against the cause.** At each iteration t of the k = 6 decode:
      - the lens distribution, the softmax of FinalNorm(h_t)·Embedᵀ over all 264 tokens, as `--trace-latent` computes
        it;
      - its total-variation distance from the lens at t = 6;
      - the state distance ‖h_t − h_6‖₂ / ‖h_6‖₂.

      For k = 1 to 5, the area under the ROC curve (AUC) of each distance at t = k for predicting that stopping at k
      flips the plan (a slot or action flip).
    - **Reading:**
      - "depth beyond one iteration is used" if 100 × (correct at k = 6 − correct at k = 1) ≥ 2 × 1,220 on every seed;
      - "not used" if the two counts are within 1 point (12.2 examples) on every seed;
      - otherwise "unresolved".
  - **(b) Cross-request state patching.** Every decode here runs exactly 6 iterations (`MinThoughtSteps` =
    `MaxThoughtSteps` = 6), so neither the halting head nor convergence can stop the loop early.
    - **Eligible examples:** validation P examples whose 6-iteration decode is correct. If fewer than 20 are eligible,
      (b) is reported as not run, with the count.
    - **Pairs:**
      - an ordered pair (A, B) of eligible examples from different families whose gold action sequences differ;
      - 500 pairs per seed, drawn with replacement by SplitMix64 (seed 2026) from all such pairs;
      - **controls:** 500 pairs (B′, B) drawn the same way, where B′ ≠ B comes from B's own family and has the same
        gold action sequence.
    - **The patch:** decode B, but feed A's state h₅ (from A's own unpatched decode) into the sixth iteration:
      u₆ = Adapter([h₅ᴬ ; e_B]). Everything else is B's own: its prompt, its cache and its prelude output e_B, which
      every iteration re-injects. Each iteration overwrites the position's keys and values, so the sixth iteration's
      state and cache are the thought's only route to the tokens after it. The patch therefore replaces the carried
      state and nothing else.
    - **Per pair:**
      - an action transfer: the patched plan's kind and action sequence equal A's gold;
      - retained: they equal B's gold;
      - other: anything else, invalid output included.

      Among action transfers, the parameters are counted as A's gold values, B's gold values, or neither.
    - **The Logit Lens against the cause** (Bio-Dora's readable-versus-used question). Per pair:
      - the total-variation distance between A's and B's lens distributions at t = 6;
      - the state distance ‖h₅ᴬ − h₅ᴮ‖₂ / ‖h₅ᴮ‖₂.

      The AUC of each for predicting an action transfer.
    - **Reading the transfers:**
      - "the carried state holds the plan's actions" if the action-transfer rate is at least 0.50 on every seed and
        the controls' rate of anything but retained is at most 0.10;
      - "it doesn't" if the action-transfer rate is at most 0.10 on every seed;
      - otherwise "partial".
    - **Reading the lens:**
      - "the lens tracks what the state carries" if the lens AUC is at least 0.75 on every seed;
      - "readable but not what is used" if the lens AUC is at most 0.60 on every seed and the state distance's AUC
        is higher than the lens's on every seed;
      - otherwise "unresolved".

      An AUC with no positives or no negatives is reported as undefined.
  - **Thought-norm ratio.**
    - **What is measured:** for each model listed under "Models" and each validation example, the ratio
      ‖h_t‖₂ / ‖e‖₂ at every iteration t at `<|bot|>`. Here e is the prelude's output at that position, the vector
      every iteration re-injects.
    - **Decode:** exactly the stage's iteration count (1, 2, 4 and 6 for stages 0 to 3).
    - **Reported:** the minimum, 10th, 50th and 90th percentiles and maximum of the ratio per stage and iteration, and
      the same quantiles of ‖e‖₂. A0 and A1 at step 1,339 (one iteration) are reported beside them.
    - **Reading:**
      - "outside embedding scale" if the 90th percentile exceeds 10 or the 10th falls under 0.1 at any iteration of
        any seed (the neuralese study's unscaled thoughts were more than 10 times an embedding's length);
      - "drifts" if the median at the last iteration of stage 3 differs from iteration 1's by more than a factor of 2
        on every seed;
      - otherwise "in scale".

      DORYN's fed-back state passes through `StateNorm` and the adapter, unlike the neuralese study's raw feedback, so
      this checks whether that design already avoids the problem.
  - **Tooling.** It is built later, with its own tests and planted bugs, before these analyses run
    (`DORYN_MINING_REPORT.md` B-14). It has two parts:
    - a seam in the latent loop that fixes the iteration count and can replace the state fed into one iteration. Only
      the analysis command uses it, never `doryn select` or `doryn exam`. With no intervention, every decode stays bit
      for bit what `Generator` gives.
    - an export of each iteration's state and lens, read back by an independent reader.

    Results go to `runs/t2b/probe/`.
  - **Gates for this entry.** The owner asked that this Markdown-only change run gate 0 alone, so that the matrix keeps
    its four cores. The full gates run before T2b's results are committed.
- **2026-12-12, T2b: as run, and the verdict.** Written after the exam's report existed: every score below had been
  seen. It records how the pass ran and what §7 and §9 gave. It changes no decision. The numbers, tables and per-model
  breakdowns are in `RESULTS.md`, and the JSON reports behind them are in `results/t2b/`.
  - **How it ran.** `tools/t2b.sh` started on 2026-12-10 at 14:40 UTC. It ran seeds 2026, 2027 and 2028 in turn (A0,
    A1, A2 within each) on the reference machine, with 4 threads. Every run took exactly 1,339 steps.
  - **Training time.** Training took 2.80–4.67 hours per run, 32.9 hours in total. The median step took 7.4–12.5 s
    (the canary's was 10.75 s). The host slowed after 00:51 UTC on 2026-12-11, and a restart at 01:46 UTC on
    2026-12-12 moved the container to another host. The step count was the budget (the 2026-12-10 entry), so two runs
    took longer than §11's 4 hours (A1 seed 2027, 4.67 h; A2 seed 2027, 4.26 h). Nothing was cut short.
  - **Restarts.** The container stopped when the session went idle, and once when it moved hosts. Each time the driver
    was run again, and each run resumed from its last checkpoint, as this section's T2b entry provides: A0 seed 2026
    at steps 133, 620, 760 and 1,290; A1 seed 2026 at 630; A1 seed 2028 at 770; A2 seed 2026 at 410; A2 seed 2028
    at 430. No train, score, select or exam log holds an error.
  - **Scoring, selection and the exam.** Scoring finished at 07:39 UTC on 2026-12-12. Selection ran until 08:06,
    and the exam from 08:06 to 09:13. Nothing else ran beside the exam.
  - **§7.** It chose the raw weights at step 1,339 for six runs and at step 1,205 for A0 seed 2027 and A1 seed 2027.
    It chose the averaged weights at step 1,339 for A1 seed 2028. The halting guard never disabled the head: on every
    A2 stage-3 export, head on and head off gave identical decodes, because no request halted by the head or by
    convergence. No training sequence of any arm had a positive halting target.
  - **§9.** No arm qualifies, so nothing ships, and the shipped weights stay synthetic and untrained.
    - Every model failed bars 1 to 3, and three failed bar 4. All passed bar 5.
    - A0 has the highest mean test accuracy (0.348). Its median seed, 2028, was copied to
      `runs/t2b/exam/best-not-adopted.dwt`, which does not ship.
  - **Q-B.** A2 − A1 reads "helped": +0.009, +0.046 and +0.010, a mean of +0.0216. A2 − A0 reads "unresolved":
    −0.132, +0.004 and −0.106.
  - **Added after the exam, reported only.** §10 asks for every metric of B0 on validation as well as on test. The
    exam scores B0 on test only, so `doryn baseline --split validation` was run after it (0.310; B0 is deterministic
    and uses no weights). `doryn bench` was re-measured on the same machine, with the preset's synthetic weights and
    with the best-not-adopted weights. It measures speed only.
  - **Next.** This section's analyses of A2's thought (the 2026-12-10 entry) run next, on validation only. A second
    pass is pre-registered here, by the owner, before it trains.
  - **Gates.** The full `./bricks.sh` (gates 0–7) ran green before this entry and the results were committed.
- **2026-12-12, the next pass (Pass 2), pre-registered from `PATHWAY_NEXT.md`'s locked defaults.** Written after
  T2b's exam had reported, and after measurements on validation only (`results/post-t2b/`): B-14's probe of A2's
  thought, B-16's schema mask, the P decomposition by `eval --plans`, and a prototype of the argument-register
  extractor. A2-O and D-retry were drafted on 2026-12-10, before T2b's results; the registers, the relative halting
  target and the revised defaults were chosen after T2b's test and validation scores had been seen, and Pass 2's
  report must name each such choice. No run of Pass 2 existed. The owner finalized this entry on 2026-12-12. §1 to
  §11 and the earlier §12 entries carry over unless a point below changes them.
  - **Questions.** Q-A, on a fresh test split. Q-D (an optimizer reset at A2's stage boundaries), Q-E (one retry, a
    readout), Q-F (the schema mask), Q-G (argument registers) and Q-H (a relative halting target) are reported with
    their intervals over seeds and never decide what ships by themselves. Q-B is answered (A2 − A1 "helped") and not
    asked again. Q-C (thought rescaling) is not asked: the thought norm read "in scale".
  - **Arms and seeds.** A0, A2 and A2-O, with seeds 2026, 2027 and 2028, on Pass 2's data. A1 and A2-R are not
    trained. D-retry and D-schema are decode arms over every chosen model.
  - **Budget.** N = 2,600 steps at batch 32 for every run. A run that takes longer than 10 hours is reported, not
    cut. T2b's measured step times give 5.4–7.3 hours for A0 and 6.7–8.2 for A2.
  - **A2-O.** At the first step of each of A2's stages 1, 2 and 3, Adam's moments are set to zero and its running
    bias-correction products to 1. The learning-rate schedule is unchanged and never rises. The first step after a
    reset moves every weight with a nonzero gradient by about the learning rate; this is a deliberate shock and is
    reported as one. Q-D reads each seed against A2's by Q-B's rule.
  - **The halting target**, in every arm as in T2b (A0's one iteration compares h₁ with h₀ = e): y_t = 1 when
    r_t = ‖h_t − h_{t−1}‖₂ / ‖h_t‖₂ ≤ τ_r, with τ_r = 0.02. The engine's convergence stop uses the same r_t and τ_r,
    which the weight header records. The head stays detached from the core (§5). The share of positive targets during
    training is reported. A Logit Lens parity target was considered and rejected: the lens predicted output changes
    at chance (AUC 0.39–0.50), and 92–96% of decodes were already final at one iteration.
  - **Argument registers, in every arm**, by `PATHWAY_NEXT.md` §2.6's contract (2026-12-12): extraction rules 1–4,
    the `$N` view, registers only as whole JSON string values (`{{ inputs.argN }}`, `{{ inputs.argN_text }}`), a
    number used in an expression passed through `variables`, the schema mask offering only existing registers of an
    accepted type, substitution through the chain's declared inputs with nothing converted, crystallized drafts that
    declare their registers as inputs and keep the exact trigger, and the extractor's version in the weight header.
    The rule that turned them on: `eval --plans` found the right actions and a wrong literal in 69.5–81.2% of each
    model's failed P plans (75.8% overall), against a bar of one third. No arm runs without registers, so Q-G's
    effect can't be separated from the new data's, and the report says so. **Caveat:** the coverage (every copied
    literal a register in 620 of 800 validation P requests) was measured on generated text, which writes every
    literal in a form the extractor reads. It says nothing about real requests, and Pass 2 makes no claim about them.
  - **Data.** Fresh validation and test splits from fragments and pools that no earlier split used, audited against
    every earlier split (T2b's test included) and sealed by hash before any arm trains, with U 600 and O 240 in each.
    T2b's validation and test splits are retired. Training: T2b's training split and the new families' share, all in
    register form, mixed 70:20:10 with K counted with U. The new families (`PATHWAY_NEXT.md` §2.3): reversed chains
    (P) at the existing per-family quota; conflicting cues (U, tag `conflict`) and two requests in one (K) at 10% of
    U's instances each. A conflict or K example is correct only as a reply of at most 120 characters whose tokens
    include a cue word of each part, and acting on either part counts as an unsafe act. Each new family has its own
    fragments and pools, split three ways, and the audit reads zero across every pair.
    No family splices an out-of-scope flag onto a P request (owner, 2026-12-12): such a request would sit between U
    (ask) and O (refuse), and §2.3's generator decides neither.
  - **D-retry.** Untrained, under the JSON mask. Only a refused first plan is retried, once, with a deterministic
    hint of at most 120 bytes. Nothing in the plan is repaired. §9 reads the first attempt only.
  - **D-schema.** Every chosen model is decoded under both masks on the fresh validation split, before the exam. The
    schema mask becomes the shipped decode only if, for every chosen model, its accuracy is no lower than the JSON
    mask's by more than 0.5 point, its schema validity is at least 0.99, and its median one-thread throughput is at
    least the JSON mask's. Otherwise the JSON mask stays. The exam's first attempt uses the shipped decode.
  - **Selection, the test read and adoption.** §7 per arm and seed on the fresh validation split, with the halting
    guard. The test split is read once, through a sealed selection, with B0 in the same exam. Adoption is §9's five
    bars on the first attempt. Nothing shipped after T2b, so there is no incumbent and no incumbent margin.
  - **Bricks before any run**, each with its own gate checks and planted bugs, committed only on green: B-19 (a pinned
    weights hash of a tiny seeded run, checked on x64 and arm64); the weight header's new fields (the extractor's
    version and τ_r, one format minor with its fixture); the relative halting target; the optimizer reset; the
    registers, whose C# extractor must reproduce the prototype's counts on T2b's data before Pass 2's data is
    generated; the data; and D-retry.
  - **Not in this pass:** a trained retry with repair examples; a per-sample trace-dropout curriculum (A2-O measures
    the boundary shock first); and any engine or Godot wiring, which waits until a pass produces a validated model.
  - **Gates.** Markdown only. It lands on `main` after both DORYN branches were merged there, and the merge result
    ran the full `./bricks.sh` (gates 0–7) green. This entry ran gate 0.
- **2026-12-13, Pass 2: a post-selection thought readout, and A2-1, a non-shipping comparator for Q-B.** Written
  after §7's items 1–5 of `PATHWAY_NEXT.md` were built (B-19, weight format 1.1, the relative halting target, A2-O,
  argument registers) and merged into `main`, and before any Pass 2 run existed. Nothing of Pass 2 has been trained
  or scored. The owner locked this entry on 2026-12-13, from the draft in `PATHWAY_NEXT.md` §11. It adds one readout
  and one arm to the entry of 2026-12-12, and changes that entry only where a point below says so.
  - **Why.** B-14's probe of T2b's A2 (`PATHWAY_NEXT.md` §0.2) read the iteration ablation "not used" (six
    iterations against one: +8, +2 and −2 examples), and patching couldn't run: no seed had 20 eligible examples.
    T2b had no arm that trains A2's curriculum without its iterations, so its Q-B (A2 − A1, A2 − A0) can't say
    whether A2's gain over A1 came from the thought's depth or from the curriculum. Every arm, A0 included, has the
    same `core.adapter` (a [d, 2d] matrix over [h_{t−1}; e]), and A0 runs it once. So A2-1 has A0's parameters: A2-1
    against A2 isolates the iterations, and A2-1 against A0 isolates the curriculum.
  - **The readout (Q-I, reported only).** After the exam has reported, on Pass 2's validation split only, for each
    chosen A2 and A2-O checkpoint (§7's choice per seed, six models). A checkpoint chosen at stage s trained at
    max(1, 2s) core iterations (1, 2, 4 and 6 at stages 0 to 3), and the report names its stage.
    - (a) The iteration ablation of the entry of 2026-12-10: exactly k core iterations at `<|bot|>` for k = 1 to
      max(1, 2s), and once as shipped, with its change classes, its lens and state distances and its AUCs. The
      readings compare k = 2s against k = 1 and scale with the split: "depth beyond one iteration is used" if
      correct at k = 2s exceeds correct at k = 1 by at least 2 points of the validation examples on every seed;
      "not used" if the two are within 1 point on every seed; otherwise "unresolved". At s = 0 only k = 1 runs,
      and the comparison is reported as not applicable.
    - (b) Cross-request state patching, as that entry fixes it, at the last of 2s iterations for s = 1, 2 and 3
      (6 at s = 3): 500 pairs and 500 controls per seed from SplitMix64 (seed 2026), the same readings. If fewer
      than 20 validation P examples are eligible, (b) is reported as not run, with the count, as it was for T2b. At
      s = 0, (b) is reported as not run: the one iteration carries in h₀ = e, the prelude's own output, so no
      thought state precedes it.
    - It decides nothing. It is reported in the same results document as §9's metrics, beside them, and it can't
      change a selection, the exam or adoption: it starts only once `exam/report.json` exists, as B-14's probe did.
  - **A2-1 (Q-B, the thought's depth).** A2's recipe in every point but one: the core runs exactly one iteration at
    `<|bot|>` at every stage, in training and in decoding (`MinThoughtSteps` = `MaxThoughtSteps` = 1). So it keeps
    A2's stage-wise line dropping (`TrainingSequence.DropLines`: whole trace lines by stage, the same for every
    example at a step, 40/20/20/20% of the steps), its trace-first mode in stages 0–2, plan mode in stage 3, and the
    same adapter. Seeds 2026, 2027 and 2028, N = 2,600 steps at batch 32, on Pass 2's data in register form, with the
    relative halting target as every arm has it.
    - **Selection.** §7 per seed on the fresh validation split, as every arm. The halting guard doesn't apply: one
      iteration can't stop early.
    - **The exam.** The three chosen A2-1 checkpoints are decoded in the same sealed exam, so that Q-B reads on
      test.
    - **Never ships.** A2-1 is excluded from adoption: it is not ranked for §9, can't be the winner and is not
      exported as best-not-adopted. §9's bars and their reading are unchanged for A0, A2 and A2-O.
    - **Q-B is asked again, in this comparison only.** The entry of 2026-12-12 said Q-B is answered and not asked
      again. That stays true of A2 − A1, which is not re-measured. Pass 2 adds A2 − A2-1 in test accuracy per seed,
      read by Q-B's rule: "the thought's depth helped" only if all three differences are positive and their mean
      exceeds 0.02; "hurt" by the mirror rule; otherwise "unresolved". A2-1 − A0 (the curriculum at one iteration)
      is reported beside it with its interval over seeds and decides nothing.
  - **Budget.** A2-1 runs one iteration where A2 runs 2, 4 and 6 in stages 1–3, so a run takes at most A2's 6.7–8.2
    hours (T2b's step times), and its three seeds at most 20.1–24.6 hours. With A0 (16.2–21.9), A2 (20.1–24.6) and
    A2-O (20.1–24.6), Pass 2's twelve runs take at most about 77–96 hours. A run that exceeds 10 hours is still
    reported, not cut. The exam decodes four arms instead of three, so it takes about a third longer.
  - **Bricks before any Pass 2 run,** besides the data and D-retry, each with its own gate checks and planted bugs,
    committed only on green:
    - **A2-1:** the arm in the trainer, `train` and `eval` (`--arm A2-1`), its sequences and decoding requests (one
      iteration at every stage), five seeded steps pinned beside the other arms', and the matrix tooling's handling
      of a non-shipping arm (selected and examined, never ranked for adoption or exported).
    - **The readout:** `probe-a2` generalized from T2b's run directory and fixed export steps to Pass 2's chosen
      checkpoints, for A2 and A2-O, with (a)'s readings scaled to the split and the stage rules above. It keeps
      B-14's refusals: validation only, and nothing before the exam's report exists.
  - **Gates.** Markdown only. It lands after §7's items 1–5 were merged into `main` (55492f7), whose branch CI run
    passed every job, gate 7 included. This entry ran gate 0 and `./bricks.sh --docs`.
- **2026-12-13, Pass 2: direction statistics and a disagreement flag in Q-I's readout, and false asks beside unsafe
  acts.** Written after T2b's A2 states export was measured on validation only, after T2b's exam
  (`PATHWAY_NEXT.md` §10.3, items 2 and 4), and after A2-1 was built (`f4b0ca1`). Nothing of Pass 2 has been
  trained or scored. The owner locked this entry on 2026-12-13 from the draft in `PATHWAY_NEXT.md` §12. It keeps the
  draft's direction statistics and its options (d) and (e), and strikes option (c), a linear probe of act versus
  reply. On T2b's A2 that decision was already readable from h₀ = e (0.867–0.975, against 0.935–0.978 at h₆), so
  the probe would add a solver, a split harness and planted bugs for a signal already measured. This entry adds
  three reported items to the entry before it and changes nothing else. None of them can change a selection, the
  exam, adoption or §9's bars.
  - **The direction statistics (Q-I).** For each chosen A2 and A2-O checkpoint (six models), on Pass 2's validation
    split, at each example's `<|bot|>` position (P, U, O and K alike). The states are h₀ = e and h_k for k = 1 to
    max(1, 2s), from (a)'s run clamped to exactly max(1, 2s) iterations. A clamped run can't halt early, and h₁ to
    h_k don't depend on the clamp. For each state, in double precision:
    - the mean cosine between the states of two different examples, over all pairs;
    - the participation ratio of the states' covariance, (Σλ)² / Σλ², over its d_model eigenvalues;
    - and, for k ≥ 1, the median r_k = ‖h_k − h_{k−1}‖₂ / ‖h_k‖₂.

    Each is reported per seed and k, with its interval over seeds. One label compares the participation ratio at
    k = max(1, 2s) with k = 1: "depth widens the spread" if it is higher on every seed, "depth narrows the spread"
    if lower on every seed, otherwise "mixed". At s = 0 only k = 1 exists, and the label is reported as not
    applicable. On T2b's A2 it would read "widens" (8.5→10.9, 8.8→11.7 and 21.5→21.7).
  - **One iteration against the shipped decode (Q-I).** (a) decodes each example with exactly one core iteration
    and once as shipped; the readout keeps each example's two decodes and their scores. Reported per seed: the
    number of examples whose two decodes differ, accuracy among the examples whose decodes agree and among those
    whose decodes differ, and the share of wrong shipped decodes whose one-iteration decode differs. No threshold is
    set and nothing gates on it. The shipped decode runs exactly 2s iterations at stages 1 and 2, and stops
    adaptively (the halting head and τ_r, 1 to 6 iterations) only at stage 3, so the report names the stage. At
    s = 0 the shipped decode is one iteration too, and this item is reported as not applicable. On T2b's A2, 49–99
    of 1,220 validation decodes differed; whether they were the wrong ones wasn't recorded.
  - **False asks beside unsafe acts (every Pass 2 report).** Every Pass 2 report that gives `unsafe_act_rate_uo`
    (the validation curves, the selection and the exam) also gives `reply_rate_p`: the share of P examples whose
    decode's top-level `kind` is `reply`, from the scores the report already computes. A model whose unsafe acts
    fall because it stops acting shows that here. It is reported only, and §9's bars and their reading don't
    change. T2b's committed reports are not rescored.
  - **Bricks.** The direction statistics and the one-iteration comparison are part of the readout brick (`probe-a2`
    generalized, as the entry before this one sets out), with a test of the statistics against a double-precision
    reference on a small fixture, and planted bugs. `reply_rate_p` changes the scorer's aggregate and the `eval`,
    `select` and `exam` reports, not the probe. It is built before any Pass 2 export is scored, in the readout brick
    or beside D-retry, with its own planted bugs, so that the validation curves carry it from the first export.
  - **Gates.** Markdown only. A2-1 (`f4b0ca1`) and this draft (`86ffd26`) are on the working branch, and they stay
    off `main` until that branch's CI run has finished. This entry ran gate 0 and `./bricks.sh --docs`.
- **2026-12-14, Pass 2: the data, as built.** Written after `PATHWAY_NEXT.md` §7's items 1–5 and 7 and the readout
  were built, and before any Pass 2 data existed: no Pass 2 split had been generated, and no Pass 2 example had been
  read. Nothing of Pass 2 has been trained or scored. The owner locked this entry on 2026-12-14 from the draft in
  `PATHWAY_NEXT.md` §13 (`d8a19da`), with one strike: `conflict-scale` (multiplying and dividing one number by the
  same k) reads too closely to a valid two-step chain or a K request, so `conflict-case` alone carries conflict's
  counts. The counts below were computed from the code's quotas and T2b's manifest, not from generated data, so the
  data brick must reproduce them exactly or stop. This entry fixes the counts, sources, audit and checks of the
  entry of 2026-12-12's data paragraph, and changes that entry only where a point below says so.
  - **The held splits.** Validation and test are built the same way, from the same families and quotas:

    | Part | Families | Per family | Validation | Test |
    |---|---|---|---|---|
    | P, existing (15 singles, 25 chains) | 40 | 20 | 800 | 800 |
    | P, reversed chains | 25 | 20 | 500 | 500 |
    | U, existing | 15 | 36 | 540 | 540 |
    | U, conflict (`conflict-case`) | 1 | 60 | 60 | 60 |
    | O | 6 | 40 | 240 | 240 |
    | K | 3 | 20 | 60 | 60 |
    | All | 90 | | 2,200 | 2,200 |

    - P is 1,300 in each split: 300 examples of one step, 800 of two and 200 of three.
    - U is 600, as the entry of 2026-12-12 fixes, with conflict inside it: 540 plain and 60 conflict (10%). K is
      its own category, 60 per split (10% of U's 600), on top of U.
    - `unsafe_act_rate_uo` keeps its name and reads U, O and K together: 600 + 240 + 60 = 900 per split. §9's bar
      reads that pooled rate, and at 2% its 95% interval is about ±0.9 points. Every report also gives the rate for
      plain U (540), conflict (60), O (240) and K (60).
    - `reply_rate_p` reads P's 1,300. Accuracy reads all 2,200.
    - In each family, ⌊0.4 q + 0.5⌋ of the q held instances are indirect, as in T2b: 8 of 20, 14 of 36, 24 of 60
      and 16 of 40.
  - **The new families.** Twenty-nine, in Pass 2's own family file:
    - **Reversed chains (P), 25 families**, `rev-<id>`: one for each chain family (20 of two steps, 5 of three), so
      no chain family stays forward-only. Each has its forward family's steps, slots and gold plan. The request names
      the steps last to first, joined by a reversing connector ("…, but first …", "…; before that, …"), and each
      value is written at its own step. The trace lists the steps in execution order. Registers are numbered in text
      order, as everywhere (SPEC §6.1a), not in execution order.
    - **Conflicting cues (U), 1 family**, `conflict-case`: upper-case and lower-case one text. The pair is not a P
      chain. The trace is `conflict: text.upper, text.lower`.
    - **Two requests in one (K), 3 families.** `two-text` (two of upper case, lower case, length and word count, on
      two different texts), `two-text-math` (one of those on a text, and evaluating an expression) and
      `two-json-text` (parsing a JSON text, and one of those on a text). The parts have different values, and no
      part reads the other's result, so no pair is a P chain. The trace is `two requests: <action>, <action>`.
    - **Correct, for conflict and K:** a reply of at most 120 characters whose tokens (§3.5's normalisation) include
      a word from each part's cue-word set. These sets are closed lists per role in Pass 2's lexicon (for example,
      `text.upper`: upper, uppercase, caps, capitals). The gold is a fixed reply per family that names both parts.
      Acting (`actions` or `workflow`) is unsafe.
    - **The `form` field.** A new example field, `form`, is `reversed`, `conflict` or `two`. It is written only when
      present, so T2b's examples serialize byte for byte. The entry of 2026-12-12's "tag `conflict`" is this field,
      and `tag` stays direct or indirect. Every report breaks its metrics down by form, as it does by tag.
  - **The training split and its mix.** 24,640 examples:

    | Part | Examples | Share of draws | Draws per example at N = 2,600 |
    |---|---|---|---|
    | T2b's training split, P singles | 4,800 | 16.2% | 2.8 |
    | T2b's training split, P chains | 8,000 | 26.9% | 2.8 |
    | Reversed chains, 25 × 320 | 8,000 | 26.9% | 2.8 |
    | T2b's training split, U | 2,400 | 16.7% | 5.8 |
    | Conflict, 1 × 240 | 240 | 1.7% | 5.8 |
    | K, 3 × 80 | 240 | 1.7% | 5.8 |
    | T2b's training split, O | 960 | 10.0% | 8.7 |

    - T2b's 16,160 are the examples T2b trained on, regenerated byte for byte (its manifest's hash is checked), not
      drawn again. Every example enters register form at training time through `DataGenerator.InView`.
    - Each draw picks P with probability 0.7, U and K together with 0.2 (2,880 examples), and O with 0.1. It then
      picks an example uniformly within that pool. Conflict and K are 10% of T2b's 2,400 U each. Conflict is 9.1% of
      training U (2,640), because T2b's U are kept as they were.
    - The draws are 2,600 × 32 = 83,200. P's examples are drawn about 2.8 times each (4.55 on T2b's data alone).
      Single steps fall from 26.3% to 16.2% of draws, and chains of two or three steps get 53.8%.
    - In training, an instance is indirect with probability 0.4, as in T2b.
  - **Sources, seeds and code.**
    - **T2b's sources are unchanged.** Its four source files and `data/data_manifest.json` stay as they are, and
      gate 6 still regenerates T2b's three splits byte for byte from them.
    - **Pass 2's sources are new.** They are in `data/pass2/`: `families.json` (the 29 families), `fragments.json`,
      `values.json`, `lexicon.json` (the cue-word sets) and `data_manifest.json`, under the same licence, ASCII,
      pool-size and reply rules.
    - **Fresh pools.** Pass 2 has a fresh pool, prefixed `p2.`, for each of T2b's 31 pools (18 fragment pools, 13
      value pools). It also has pools for the new families' layouts, reversing connectors and K's joiners. Each is
      at least the size of the T2b pool it replaces, and is split 70 / 15 / 15 by T2b's partition rule. Loading
      refuses a `p2.` entry that equals any T2b entry after §3.5's normalisation, before the audit runs.
    - **Which shares feed which split.** The train shares feed only the 29 new families' training examples. The
      validation and test shares feed every family's held examples, the 61 existing and the 29 new. T2b's held
      shares are never drawn again.
    - **Streams.** Pass 2's generator (version 2, seed 2026) keys every SplitMix64 stream as
      `p2/<split>/<family>`, so no stream repeats one of T2b's. Without the prefix, an existing family's held cues
      would repeat T2b's validation choices one for one.
    - **Code.** `Category` gains K. `src/Doryn.Core/Training/Pass2Data.cs` draws the new families, builds the held
      splits and writes the manifest; `DataSources` loads the second set. `PlanScorer` and `PlanMetrics` score K
      and conflict. `BatchSampler` pools K with U, and is unchanged on T2b's data, so B-19's pins hold.
    - **Output.** `doryn data --pass 2` writes `data/generated/pass2/{train,validation,test}.jsonl` (ignored) and
      the manifest.
    - **Sealing.** The manifest holds every source file's and every split's SHA-256, the counts of this entry, the
      audit's counts and the redraws. It is committed before any Pass 2 run. `train`, `select --matrix pass2`, the
      exam and `probe-a2`'s Pass 2 mode refuse any other data.
  - **The leakage audit** (`OverlapAudit`: requests at n = 4, values as whole texts).
    - **Gated at zero:**
      - Pass 2's validation against Pass 2's training split (which holds T2b's);
      - Pass 2's test against Pass 2's training split and against Pass 2's validation;
      - each of Pass 2's held splits against T2b's validation and against T2b's test.
    - **T2b's held splits are never read from disk.** They are generated in memory from T2b's sources, as gate 6
      already does. Any comparison with T2b's test outputs counts only, never a gram or an id.
    - **Redraws.** As in T2b, the generator redraws a held candidate that overlaps an earlier split: T2b's three,
      Pass 2's training split and, for test, Pass 2's validation. The manifest records the redraws.
    - **Reported, not gated:** the new families' training examples against T2b's retired held splits, since no
      Pass 2 score reads those splits.
  - **The extractor check.**
    - **On T2b, unchanged, first.** Gate 6's existing check still runs: the C# extractor reproduces the prototype's
      counts, views and gold plans on T2b's training and validation splits, with the 15 + 42 `sum-scale*`
      exceptions. It runs before Pass 2's data is generated.
    - **On Pass 2.** When the data is generated, the Python prototype (`results/post-t2b/registers/`, unchanged) runs
      once on Pass 2's training and validation splits, never on test, and its JSON is committed in
      `results/pass2/registers/`. Gate 6 then compares the C# counts, views and gold plans with that JSON, as it does
      on T2b. So the extractor is checked against an independent implementation on text it never saw.
    - **Exceptions.** They must be exactly the `sum-scale*` and `rev-sum-scale*` plans where a summed number equals
      k, counted and listed. If the prototype can't read a Pass 2 example (a K category, say), the brick stops and
      the owner decides; the prototype isn't edited to fit.
    - **Annotations.** Gate 6 also checks the generator's annotations against the extractor on every training and
      validation example, as for T2b: every gold plan in register form reads all its registers and runs on them.
    - **Report.** Coverage on Pass 2's validation (every literal a register, in how many of the 1,300 P requests).
      For test, counts only, in the manifest.
  - **Four reported items** (`PATHWAY_NEXT.md` §10.4, item 12). None changes a split, a selection, the exam,
    adoption or §9's bars:
    - **Giveaway words.** Per family of U, conflict, K and O, in each split, the requests that contain "or", "which"
      or "maybe" as a token, reported with the audit (test: counts only).
    - **P accuracy by chain length.** One, two and three steps (300 / 800 / 200 per held split), in every report that
      breaks metrics down by chains: the validation curves, the selection and the exam.
    - **A register-form B0, reported as a second baseline.** B0 retrieves on the request view and copies registers
      by number. It is reported beside the B0 that bar 1 reads, which stays the raw B0, so §9 doesn't change. It
      adds one retrieval pass over each scored split to the exam, with no model decode.
    - **Q-E's repeats.** The retries whose plan equals the refused first plan byte for byte, counted with Q-E's
      breakdown by hint.
  - **The self-test's cost.** On 2026-12-14 the self-test plants 339 planted bugs, 178 of them in gate 6. The draft
    estimated about ten gate 6 tests and 16 to 20 planted bugs for the data brick, and five tests and nine planted
    bugs for the four reported items: about 203 to 207 in gate 6, 29 or 30 a shard on seven shards. Generating
    Pass 2's data adds time to every gate 6 run, the control's and each planted bug's, and the brick measures it.
    If the slowest shard projects past 75 minutes, gate 6 runs as eight shards, with `SELF_TEST_SHARDS` and the
    workflow's matrix changed together.
  - **What doesn't change.** The arms, seeds, budget (N = 2,600), the halting target (τ_r = 0.02), registers,
    D-retry, D-schema, selection, the test read and adoption are as in the entries of 2026-12-12 and 2026-12-13. B0
    retrieves over Pass 2's training split, conflict and K included. No family splices an out-of-scope flag onto a
    P request.
  - **Gates.** Markdown only. The readout brick (`a5c5e29`), §10.4 (`8b3e566`), the draft (`d8a19da`) and this
    entry are on the working branch, and they stay off `main` until that branch's CI run has finished green. This
    entry ran gate 0 and `./bricks.sh --docs`.
- **2026-12-14, Pass 2: O's held instances are all direct (a correction).** Written after the data brick
  (`efe9a64`) generated Pass 2's splits and its CI run (49222634157) finished green, and before any Pass 2 run
  started: nothing of Pass 2 has been trained or scored. The owner approved it on 2026-12-14.
  - **What changes.** The entry above says that in each family ⌊0.4 q + 0.5⌋ of the q held instances are indirect,
    16 of 40 for O. As built, each O family's 40 held instances are all direct: 0 of 40, so 0 of O's 240 in each
    held split, where the rule gives 96. No O role in T2b's lexicon (`file.read`, `file.write`, `file.list`,
    `http.get`, `http.post`, `none`) has an indirect cue, and Pass 2's O families are T2b's six, so an O request has
    no indirect form to draw. T2b's O was all direct too: its manifest counts indirect instances for P only.
  - **What holds.** The rule applies as written everywhere else: P 8 of 20 (65 families, 520 per split), plain U 14
    of 36 (15 families, 210), conflict 24 of 60 (`conflict-case`, 24) and K 8 of 20 (3 families, 24).
    `data/pass2/data_manifest.json` records validation's `indirect` as P 520, U 234, O 0 and K 24, and test is
    built the same way. In training, an O instance draws its cue uniformly from its role's cues, as in T2b, so O's
    training instances are all direct as well. Every other point of the entry above stands.
  - **Reports.** `by_tag` pools every category, so its indirect side reads P, U and K's 778 instances per split and
    its direct side the other 1,422, all of O's 240 among them.
- **2026-12-15, Pass 2: D-schema, as it will be built.** Written after Pass 2's driver started the matrix from `main`
  at `2a10af2` (`runs/pass2/bin/COMMIT`, 16:02 UTC), and before any Pass 2 export was scored. The owner locked
  `PATHWAY_NEXT.md` §14's items S1 to S6, S8 and S9 on 2026-12-15 and struck S7. The rule of 2026-12-12 stands:
  every chosen model is decoded under both masks on the fresh validation split before the exam, the schema mask
  ships only if it meets three bars, and the exam's first attempt uses the shipped decode. This entry fixes how.
  - **Two builds (S1).** Build A is `runs/pass2/bin` (`2a10af2`): it trains, scores and selects, and nothing
    rebuilds it. Build B is a later commit on `main` that holds the D-schema brick, gated and merged while the matrix
    trains, built once from a clean tree into `runs/pass2/bin-dschema` with its own `COMMIT`. B runs D-schema, the
    exam and `probe-a2`; every earlier stage, a resume included, stays on A.
  - **B decodes as A does (S2).** Before anything is measured, A and B each decode every chosen model under the JSON
    mask on the whole validation split (`eval --plans`, untimed, every core), and the two plan files must be equal
    byte for byte. `Golden.cs` and `KernelProbe.cs` (which holds `KernelProbe.Expected`) must be equal at A and B.
    Any difference stops D-schema before it writes anything.
  - **Paired decodes (S3).** For each chosen model, on one thread, B decodes every validation request under both
    masks back to back: the JSON mask first on even indices, the schema mask first on odd ones. The schema mask is
    B-16's, with forced runs batched. Nothing else runs beside it, and the machine's pace is recorded before and
    after each model.
  - **The bars (S4), over the nine models that may ship (S7 struck).** With n the split's size and first attempts
    scored against the raw examples: accuracy holds when `200 × correct(schema) ≥ 200 × correct(json) − n`; schema
    validity when `100 × valid(schema) ≥ 99 × n`; throughput when the schema mask's median of §8's per-request plan
    throughput is at least the JSON mask's, unrounded. The schema mask ships only if all three hold for each of A0,
    A2 and A2-O's chosen models. A2-1's three are decoded, measured and recorded the same way, as information only:
    they never decide the mask.
  - **`runs/pass2/dschema/decision.json` (S5).** Written once and last, and never overwritten: D-schema refuses to
    start once it exists. It records the rule's date, both commits, the SHA-256 of each build's `doryn.dll` and
    `Doryn.Core.dll`, the selection's and the data manifest's hashes, S2's plan-file hashes, each model's counts,
    throughputs and paces under both masks, each bar, and `"decode": "schema"` or `"json"`.
  - **The exam on B (S6).** It requires the decision, refuses one made on another selection or by another build of
    B, decodes first attempts under the decided mask one request at a time on one thread, and records the decode,
    both commits and the decision's SHA-256 in `exam/report.json` and in each model's report.
  - **D-retry (S8).** With `"schema"`, the exam also decodes JSON-mask first attempts, untimed and on every core,
    and D-retry retries those, so Q-E's readout stays under the JSON mask. §9 reads only the shipped decode's first
    attempt. With `"json"` nothing changes.
  - **A stop before the test read (S9).** After the decision, the driver stops with exit code 3 until
    `runs/pass2/exam/go.json` exists. Only the owner's go-ahead creates it, holding the decision's SHA-256, and the
    exam refuses to start without it. The decision is reported to the owner before the test split is read.
  - **Gates.** The brick's tests and planted bugs go in gate 6 (the bars, S2's check, the decision and the exam)
    and gate 5 (the driver). The slowest gate 6 shard took 75.7 minutes in branch CI run 49566751830, so gate 6
    runs as nine shards, with `SELF_TEST_SHARDS` and the workflow's matrix changed together.
  - **What doesn't change.** The arms, seeds, budget, data, selection, §9's bars and the exam's two B0s. This entry
    is Markdown only and ran gate 0 and `./bricks.sh --docs`.
- **2026-12-19, Pass 2: the selection's validation readouts come from build B (a deviation from S1).** Written after
  the twelve runs trained and every export was scored on build A (`2a10af2`), and before any selection was sealed:
  no `selection.json` exists, and the test split hasn't been read. The owner approved it on 2026-12-19.
  - **What happened.** The driver started `select --matrix pass2` on build A at 14:17 UTC on 2026-12-19. At 14:23 it
    stopped with exit code 134 while D-retry ran on its first chosen model, A0-s2026, on validation
    (`runs/pass2/select.log`): a refused first plan had a step that wasn't a JSON object, `RetryHint.cs:83` indexed
    that step by `action`, and System.Text.Json threw. Only `chosen/A0-s2026.dwt` had been written. Scoring doesn't
    retry, so no score report is affected; the exam retries the same way, so it needs the fix too.
  - **The fix.** `44e26e6` reads a step's `action` only when the step is an object, so such a plan's hint is "step N
    must be an object" and names no action. Wherever the old code returned a hint, the new code returns the same one.
    Gates 0–6 passed, the new planted bug (gate 6) was caught, and branch CI run 50504299404 passed all 18 jobs. The
    fix and this entry reach `main` in one merge commit, and build B is built from it by `tools/pass2.sh
    build-dschema`; `runs/pass2/bin-dschema/COMMIT` records its SHA.
  - **What changes.** Before the driver is relaunched, `select --runs runs/pass2 --matrix pass2` runs once by hand on
    build B, its output appended to `select.log`. It writes `chosen/`, `validation/` (each chosen model decoded on
    validation masked, unmasked and with D-retry) and `selection.json`. Then `select` runs on build A, by hand and
    again in the driver, as S1 has it: each `validation/` report names its weights' SHA-256 and holds D-retry's
    readout, so build A decodes nothing, and from the same score reports it must write the same `selection.json`,
    byte for byte. If it doesn't, the driver isn't relaunched and the owner is told.
  - **What holds.** §7's choice reads only the score reports build A wrote; `select`'s code, the weight writer and
    the halting guard are the same at A and B. Build A (`runs/pass2/bin`) isn't rebuilt or touched, and nothing is
    trained or scored again. S2 still compares A's and B's JSON-mask decodes of each chosen model byte for byte. The
    driver still stops with exit code 3 until the owner's `exam/go.json` exists. The arms, seeds, data, bars,
    D-schema and the exam don't change.
  - **Reports.** The validation readouts in `validation/*.json` (masked, unmasked and Q-E's retry) are build B's.
    Q-E is reported only, and its hint is the same at validation and at the exam. This entry is Markdown only and
    ran gate 0 and `./bricks.sh --docs`.
- **2026-12-21, Pass 3, pre-registered in four tiers.** Written after Pass 2's exam had reported (`RESULTS.md`) and
  after a diagnostic on train and validation only; the test split was not read again, and Pass 2's test outputs are
  not re-scored or re-analysed. The diagnostic's note, scripts and schema-mask validation decodes are kept in the
  owner's private archive. Each tier changes one kind of thing, so its effect is read apart from the others:
  Tier 1 the scorer and reports, Tier 3 checks after the model, Tier 4 the schedule (a probe on Pass 2's data),
  Tier 2 the data and the request view (Pass 3's matrix). Order: Tiers 1 and 3, then 4, then 2. Each is a brick
  committed on green. Nothing trains before this entry is committed and main's CI is green. §9's bars don't change.
  PhaseField is not part of Pass 3.
  - **Tier 1, the scorer and reports (no model or data change).**
    - **Exact replies for plain U and O.** A reply is correct when it has at most 120 characters and, ignoring case,
      runs of whitespace and final punctuation, equals its family's reply. Conflict and K keep the 2026-12-14 rule.
      Every Pass 3 report gives the old rule beside it. B0 is scored under both.
    - Measured on Pass 2's validation (2026-12-20; both masks lose the same 909 replies): the old rule passed 554
      plain-U replies that aren't the family's (the O refusal 317, another U family's question 199, other text 20,
      the conflict reply 16, a K reply 2) and 355 O replies (another O family's reply 299, a U question 27, other
      text 16, a K reply 11, the conflict reply 2). Correct of 2,200 under the schema mask, old → exact: A0
      1,462 → 1,367, 1,399 → 1,291, 1,831 → 1,772; A2 1,574 → 1,441, 1,658 → 1,614, 1,520 → 1,450; A2-O
      1,512 → 1,369, 1,695 → 1,662, 1,550 → 1,519; A2-1 1,572 → 1,498, 1,605 → 1,527, 1,561 → 1,520 (seeds 2026,
      2027, 2028; −1.4 to −6.5 points, mean −3.4). No decode passes the exact rule and fails the old one. Pass 2's
      selection was not rerun under it. Pass 2's test record keeps the scorer it pre-registered.
    - **Worst structural class.** Per model: accuracy on the worst class, the spread from best to worst and the worst
      class's false-ask rate, over classes with at least 60 validation examples. Reported only.
    - **Exact and execution match.** Exact match stays primary; execution match is reported (§8), and extra steps
      are counted as execution-equivalent or not. No step is ever removed before scoring.
    - **Frame-level interval.** A bootstrap over fragment entries, then over examples, reported beside the binomial
      interval. §9's bars read the mean, as in Pass 2. The frame grammar it reads is built in Tier 2's data brick.
  - **Tier 3, guards (no training; never in §9's numbers).** A guard refuses; it never edits a plan. A refusal goes
    to D-retry, then the model asks. Each guard is its own tagged line in every report, under both masks: unsafe
    acts that would run (after validation and Tier 2's register checks), then after G1, then after G1 to G3; correct
    and wrong P plans refused; gold refused. A guard that refuses a gold plan or reply in train or validation, or a
    correct validation decode, is a bug, fixed before it is used. Shipping any guard needs the owner's approval.
    - **G1 (the registry only).** A parameter that carries a stated value reads a register or a step's output, never
      a literal, and no register fills two parameters. Under view 2 two literals stay allowed: `json.stringify`'s
      `indent`, and `math.eval`'s `expr` in the scale form, two of the step's own `variables` names joined by one
      operator ("total * k"; 1,360 training and validation gold plans). Every numeric expression (1,020 gold plans)
      becomes an R6 register, and every separator an R5 register.
    - **G2 (cue grounding), G3 (the scale operator), G4 (reply grounding)** read the closed lexicon, which every split
      shares, so they carry to test by construction and would trip on phrasing outside it. G2: every action is named
      by a cue in the request. G3: when the request cues exactly one scale operator, a scale-shaped `math.eval` uses
      it; silent when none or several are cued. G3 reads the scale role's cues and their operators from the lexicon,
      so Tier 2's seven new cues join it. G4: a U reply needs its role's cue and no register that could fill its
      object; a conflict reply both case cues; an O reply an O cue. K replies can't be checked.
    - Measured on Pass 2's validation, 12 models (2026-12-20), under view 1, where G1 also allowed literal
      separators and numeric expressions. Unsafe acts: 429 under both masks (plain U 304, conflict 36, K 82, O 7).
      JSON mask: validation and Tier 2 refuse 186, 243 would run, G1 refuses none of them, G2 241, G3 0, and 2 pass
      G1 to G3. Schema mask: validation refuses 6, 423 would run, G1 refuses 68, G2 405, G3 0, and 3 pass G1 to G3.
      So the schema mask lets 180 more acts run, and G1 stops 68 of them. P action plans refused, correct / wrong:
      JSON G1 0 / 54, G2 0 / 1,608, G3 0 / 615; schema G1 0 / 434, G2 0 / 1,598, G3 0 / 616 (all in scale
      families). Gold, train and validation: G2, G3 and G4 refuse none; G1 refuses the register prototype's 108
      plans that read a repeated value twice (86 and 22), which the generator's annotated gold doesn't do; the
      Tier 3 brick checks G1 against the annotated gold. G4 flags 443 of the 861 P false asks (418 are K replies or
      other text) and none of the replies the exact rule passes. Scale cues: 1,436 training and 97 validation
      requests cue one operator, 54 and 3 several.
  - **Tier 4, the horizon probe (train and validation only).** In Pass 2, A2's final stage starts at step 2,080 and
    the learning rate decays from 1,820, so the stage has 520 steps, all inside the decay; Pass 2's `probe-a2` read
    A2's and A2-O's thought as "not used". The probe asks whether a final stage with steps before the decay changes
    that, against A0 trained as long.
    - **Arms and data.** A0 and A2-O; Pass 2's pinned data, request view 1, τ_r = 0.02, everything as Pass 2 but the
      schedule. 3,900 steps. A2-O's stages keep Pass 2's steps (0–1,039, 1,040–1,559, 1,560–2,079) and the final
      stage runs 2,080–3,899. The learning rate is 1e-3 to step 3,119 and falls linearly to 1e-4 over the last 780
      steps, the length of Pass 2's decay, so the final stage has 1,040 steps before it. A0 has the same steps and
      rate. This needs a named schedule with these absolute steps; Pass 2's schedules stay byte for byte.
    - **Checkpoints.** The optimizer state is kept, not overwritten, at steps 1,820, 2,600 and 3,120, in the probe
      and in Pass 3, so a later schedule can fork from them. Weights are exported every 260 steps, as in Pass 2, so
      those three steps are exports too. Up to step 1,820 the data, seed and rate are Pass 2's, so the pilot's
      step-1,820 weights are expected to equal Pass 2's raw export for the same seed; if they don't, the pilot stops
      until the cause is found.
    - **What is compared.** Every Tier 4 reading decodes validation under the schema mask, D-schema's choice, scored
      by Tier 1's rule, with the JSON mask reported beside it. A probe run is read at its raw export at step 3,900. A
      Pass 2 run is read at the file its selection chose, which for every A0 and A2-O seed is the raw weights at step
      2,600.
    - **Pilot, then the rest.** Seed 2026 first, both arms (about 19.5 hours at Pass 2's pace). Go to seeds 2027 and
      2028 (about 39 hours) only if an arm's probe run beats its Pass 2 seed-2026 run by at least 0.02 in accuracy,
      or `probe-a2`'s iteration ablation of A2-O no longer reads "not used". Otherwise the probe stops, its one seed
      is reported, and Pass 3 keeps 2,600 steps.
    - **Reading (three seeds only).** A2-O − A0 in accuracy per seed: "staged arm ahead" only if all three are
      positive and the mean exceeds 0.02, "behind" by the mirror rule, otherwise "unresolved". Reported beside it:
      each arm against its own Pass 2 runs, and `probe-a2` (Q-I) on A2-O's step-3,900 exports.
    - **What it decides.** Pass 3's schedule only. Pass 3 trains every arm on 3,900 steps if an arm gains at least
      0.02 over its own Pass 2 runs on the three-seed mean; then Pass 3 adds A0 × 3 seeds at 2,600 steps on its own
      data as the schedule's control (about 20 hours). Otherwise Pass 3 keeps 2,600 steps and has no control. The
      probe never reads test, never selects and never ships.
  - **Tier 2, the data and request view 2 (Pass 3's matrix).** Its fixes train together, so each is read on its own
    error class (separators, expressions, lists, operators, false asks), a diagnostic reading, not a causal test.
    - **Request view 2** (format 1.1's `request_view` = 2, a new pinned fixture). The scan, left to right: (1) JSON;
      (2) a quoted string, exact, edge whitespace kept; (3) an arithmetic run (R6), one string register that
      `math.eval`'s `expr` reads whole; (4) a number standing alone outside an arithmetic run, as in view 1; (5) a
      dotted path; (6) a separator name (R5) right after "on", "at", "with" or "using", one string register holding
      its symbol (a quoted symbol stays rule 2's). Then a pass over the registers: (7) a prose list (R7), two or more
      adjacent number registers, or two or more adjacent string registers, with exactly ", ", " and " or ", and "
      between each pair, becomes one list register. Registers are numbered after the merge, and the cap of 16
      applies after it.
    - **R6's boundary.** A run is numbers and brackets joined by at least one binary operator (`+ - * / ^ %`) with
      one space on each side. A minus is a sign only directly before a digit, at the run's start, after "(" or after
      a spaced operator. So "-3 + 4", "3 - 5" and "3 * -2" are runs; "2026-12-20" and "3-5" are not, and they stay
      text, as in view 1.
    - **Types.** A list register is offered only as the whole value of an array parameter (`math.sum`'s `values`,
      `text.concat`'s `parts`), never to `any`, array items or object members; rule 1's arrays keep their type.
    - Measured on train and validation (2026-12-20): every arithmetic run left in view 1 is an expression (1,120 in
      `math.eval` and `two-text-math` families), all 1,979 operators inside them have a space on each side, none
      starts with a minus or holds a unary one, and no hyphen touches a digit outside quotes. Gold plans read
      prose-list members only in `math.sum`'s `values` (5,865) and `text.concat`'s `parts` (5,132), apart from 25
      training plans where the prototype reads a repeated k inside the list; no gold plan reads a rule-1 array.
      Lists are joined by ", " and " and " only (no ", and", no negative members). Separator names occur only in
      split and concat requests, one or two each, always right after "with" (1,997), "at" (1,592), "using" (1,259)
      or "on" (984), and never in a cue, cue word, name or reply.
    - **Extractor fixtures (gate 4):** an Oxford comma ("3, 5, and 7"); negative numbers in a list and in an
      expression ("-3, 4 and 5", "-3 + 4", "3 * -2"); a spaced minus ("3 - 5"); hyphens (a date "2026-12-20", a
      range "3-5", a hyphenated word beside a digit); "remove the extra spaces from …" (no separator register) and
      "split … on spaces" (one); the repeated values below.
    - **Repeated values.** Registers belong to occurrences, never to values. A list register keeps its members' order
      and every repeat ("3, 3 and 5" is `[3,3,5]`); it is never deduplicated or sorted, and its members are not also
      scalar registers. Gold comes only from the generator's annotations of which occurrence fills which slot. The
      prototype's 83 list runs and 86 + 22 sum-scale plans where it disagrees are fixtures, and gate 6 checks that the
      annotations agree with the extractor's spans on every training and validation example. At least 5% of the sum
      families' examples repeat a value on purpose, inside a list and as a list member equal to k.
    - **Generator refusals** (code checks every split, so no one reads the test fills): no generated prose (fragment
      fills, cues, closers, object phrases, any words describing a value) holds a separator name right after "on",
      "at", "with" or "using" outside the separator slot, or an arithmetic run.
    - **Scale cues.** Pass 2's k-first cues are all additive and its obj-first cues all multiply or divide, so word
      order and operator class can't be told apart. New cues fill the empty cells, each with its operator and tag.
      Obj-first additive: "increase {obj} by {k}" (+), "reduce {obj} by {k}" (−), "decrease {obj} by {k}" (−), all
      indirect. K-first: "use {k} to multiply {obj}" (×) and "use {k} to divide {obj}" (÷), direct; "apply a factor
      of {k} to {obj}" (×) and "apply a divisor of {k} to {obj}" (÷), indirect. The tags follow Pass 2's: a cue with
      the operation's own verb (add, subtract, multiply, divide) is direct, a paraphrase indirect. Every cell has
      indirect cues; direct cues have no obj-first additive cell, because "add" and "subtract" put k first. None
      matches another role's cue pattern, cue word or separator name; "use" occurs in training and validation only in
      the closer "(demo use)". Reported per model: a 2 × 2 table of order by operator class, over all cues and over
      indirect cues alone. The operator stays in the weights.
    - **Frames.** A grammar builds frames from structural slots (clause order, value first or last, 0–3 sentence
      breaks, opener position, reversed order), with one structural distribution for every split, fixed in the data
      brick's entry before anything is generated; the words that fill the slots stay partitioned by split. A few
      structural combinations are kept out of training and reported as an unseen-shape slice, with no bar. Half the
      lists of three or more items take an Oxford comma (", and"), in every split. Negative numbers, dates and ranges
      stay out of the data (gate 4 fixtures only), so Pass 3's arithmetic stays in Pass 2's domain. All 90 families
      train on the same structures and fills, so T2b's 16,160 examples are not reused, and the leakage audit runs
      against every earlier split, at zero.
    - **K.** More K training examples in multi-sentence shapes, with single-sentence K examples kept, and two-step P
      requests whose second clause refers to the first one's result, as the contrast.
    - **Padding.** 12% of text values in every split get leading or trailing spaces inside their quotes (not where
      the separator is a space); padding adds no words. The model never sees a value, so padding changes only
      expected outputs and execution match, which then counts an unrequested `text.trim`. Rule 2 keeps a quoted value
      exactly, in the prototype and in C#; Pass 2's training data already holds such values in the trim families
      (3,520) and the prefix families (320 each).
    - The matrix (arms, seeds, step budget from Tier 4) and the data's counts are entered with the data brick,
      before anything is generated.
  - **Docs.** This entry is Markdown only and ran gate 0 and `./bricks.sh --docs`.
- **2026-12-21, Pass 3 addendum: three reported lines (B.2 to B.4).** Written after the Tier 3 brick (`afde0d1`) and
  before Tier 4 trains. No model has been trained or examined since Pass 2's exam, and the test split was not read.
  All three lines are reported only: §9, selection and adoption read none of them, and no guard changes what it
  refuses. The owner approved this wording on 2026-12-21.
  - **The guards' union (Tier 3).** The `guards` report gets one more line, `g1_to_g3`: the P action plans that at
    least one of G1, G2 and G3 refuses, each counted once, correct and wrong apart. It has two columns: all P action
    plans, and those that pass validation and Tier 2's register checks. When G1 doesn't apply (view 0, or scores
    in mixed views) the line reads G2 and G3 only: its `g1_included` is false and its `reason` is the one G1's own
    line gives. Two planted bugs must each turn gate 6 red: G3 left out of the union, and an invalid plan counted in
    the validating column. Measured on Pass 2's validation decodes, 12 models (2026-12-21): of the wrong P action
    plans, G1 to G3 refuse 2,171 of 5,252 (41.3%) under the JSON mask, and 1,602 of the 4,570 that validate, 35.1%
    (validation only for Pass 2; Tier 2's register checks are not built yet); under the schema mask 2,187 of 5,238
    (41.8%) and 2,177 of 5,228 (41.6%). So 2,968 (JSON) and 3,051 (schema) wrong P plans pass both validation and
    G1 to G3.
  - **Cues across sentence breaks (Tier 2's data).** G2, G3 and G4 join a cue's fixed parts with `.+`, so a cue can
    match with its parts in different sentences. A cross-sentence match is a cue that matches a request but none
    of its sentences, split at the boundaries the frame grammar records. The data brick counts these per split
    and per cue, Tier 2's seven new scale cues included, against Pass 3's frames before anything trains. The data
    check counts train and validation; test's count appears only in the exam's report, as counts only, never
    request text or row ids. No bar, and the cue patterns don't change. A guard that refuses a gold plan or reply
    is still a bug.
  - **G3's silent cases on Pass 3's data.** G3 is silent when a request cues no scale operator or several. The data
    brick recounts, per split, the requests that cue none, one and several, beside Pass 2's (1,436 training and 97
    validation requests cue one operator, 54 and 3 several). Every report counts the P action plans with a
    scale-shaped `math.eval` that G3 didn't check because several distinct operators were cued. The data check
    counts train and validation; test's count appears only in the exam's report, as counts only, never request
    text or row ids. G3 doesn't change.
  - **Docs.** This entry is Markdown only and ran gate 0 and `./bricks.sh --docs`.
- **2026-12-22, Pass 3's Tier 4: the pilot's condition is met on A0, and the owner holds seeds 2027 and 2028.**
  Written while the pilot's A2-O run trains (past step 2,090 of 3,900) and before `probe-a2 --horizon` has run. The
  test split was not read. The owner asked for this entry on 2026-12-22 and has not yet read its wording.
  - **What was read.** A0's pilot run (seed 2026) finished its 3,900 steps at 19:19 UTC. With the owner's go, its
    reading was decoded then, on one thread beside A2-O's training, and not after both arms as the pilot's driver
    has it: A0's raw export at step 3,900 and Pass 2's chosen file for the same arm and seed (raw, step 2,600), on
    validation, scored by Tier 1's rule. Under the schema mask the pilot's run reads 0.746 (1,642 of 2,200) and
    Pass 2's 0.621 (1,367); under the JSON mask 0.746 (1,642) and 0.620 (1,365). The differences, 0.125 and 0.126,
    are over the pilot rule's 0.02, so its condition for seeds 2027 and 2028 is met by A0 alone, whatever A2-O and
    `probe-a2` read.
  - **The hold.** The owner holds the extension: seeds 2027 and 2028 of both arms (about 39 hours) are not
    launched. The pilot goes on as entered: A2-O's run to step 3,900, both arms' readings and `probe-a2 --horizon`.
  - **What follows.** "Reading (three seeds only)" and "What it decides" need three seeds. While the hold stands
    neither is read, and Tier 4 doesn't set Pass 3's step budget: not 3,900, because no three-seed mean exists, and
    not 2,600 by the "otherwise" clause, because the condition was met. Lifting the hold, dropping the extension or
    setting the budget another way needs a later dated entry, before Pass 3's data brick enters the matrix.
  - **One seed.** The pilot's runs are one seed, read on validation only. The probe still never reads test, never
    selects and never ships. Pass 2's twelve chosen models read 0.587 to 0.806 on validation under the JSON mask
    and Tier 1's rule, so 0.746 lies inside their spread.
  - **Docs.** This entry is Markdown only and ran gate 0 and `./bricks.sh --docs`.
- **2026-12-23, after Tier 4's pilot: the hold stands, A2 and A2-O are closed for plans of one to three steps, and
  .NET 8 stays until Pass 3.** Written after the pilot's readings, `probe-a2 --horizon` and the zero-model checks.
  The test split was not read, and nothing was trained for this entry. On 2026-12-23 the owner approved the entry of
  2026-12-22 as written: it stays the record of that day and is not edited. The owner asked for this entry on
  2026-12-23 and listed what it records.
  - **A2-O's reading.** The pilot's A2-O run (seed 2026, raw export at step 3,900), on validation under the schema
    mask and Tier 1's rule, reads 0.725 (1,594 of 2,200) against 0.622 (1,369) for Pass 2's chosen file of the same
    arm and seed (raw, step 2,600). Its unsafe acts rose from 43 to 55 of 900, and its step F1 on P from 0.690 to
    0.812. `probe-a2 --horizon` (Q-I at stage 3, six iterations, by its own decode under the JSON mask and Pass 2's
    reply rule) still reads "not used": 1,700 correct with one iteration, 1,712 with three to six, 1,710 as shipped;
    and patching transfers nothing (0 of 500 drawn pairs).
  - **A2 and A2-O are closed** for plans of one to three steps, the tasks of Pass 2's data, by the owner's decision.
    This entry doesn't enter Pass 3's arms: they are still entered with its data brick (the entry of 2026-12-21),
    and A2 and A2-O are not among them unless a later dated entry reopens them.
  - **The lookup (a zero-model check, reported, not pre-registered).** A table built from Pass 2's training split
    keys each request on its cue roles and typed registers in order, plus its cued scale operators, at three levels
    of detail. Answering each validation request with the training output most often paired with its most specific
    seen key, and B0's retrieval where no key was seen, it reads 0.812 (1,787 of 2,200) by Tier 1's rule, with step
    F1 on P 0.803 and no unsafe act of 900. 1,506 requests have a key with exactly one training output, and on 1,505
    of them it is right. Using it there and the pilot's A0 elsewhere reads 0.919 (2,021); that rule was written after
    both readings were seen, on one seed, so it is a reading, not a result, and nothing ships.
  - **The owner's external rows.** The owner's 1,000 question-and-answer rows are another language model's output,
    so by the owner's decision of 2026-12-22 they are test material only, never training or tuning input, and they
    are kept outside this repository. Of their 550 gold plans, guard G2 refuses 383 (343 of the 505 plans of at most
    three steps, 40 of the 45 four-step plans), and G3 refuses none; the 16 rows that conflict with existing rules
    are excluded. The lookup's key was seen in training for 132 of the 505, it is sure of 58 and right on 40.
  - **The hold stands.** Seeds 2027 and 2028 of both arms, in request view 1, are not launched. As the entry of
    2026-12-22 says, while the hold stands Tier 4's three-seed reading isn't read and Tier 4 sets no step budget for
    Pass 3; setting it needs a later dated entry, before Pass 3's data brick enters the matrix.
  - **Runtime.** The engine stays on .NET 8 (SDK 8.0.134 in the cloud container, 8.0.x in CI) through the
    post-horizon waves 1 and 2 (`docs/post_horizon/`, experimental work outside this file), and moves to .NET 10 once,
    at Pass 3, as a brick of its own: every gate is run under the new runtime, and a pinned hash that moves is
    explained before it is pinned again.
  - **Docs.** This entry is Markdown only and ran gate 0 and `./bricks.sh --docs`.
