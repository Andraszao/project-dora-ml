# DORYN pathway, next pass: a draft candidate (B-18)

**Status (2026-12-10): a draft, not a pre-registration.** It was written while T2b trained, before any T2b export had
been scored on validation or test. It binds nothing. `PATHWAY.md` is unchanged by it and stays the only
pre-registration.

How this draft becomes binding:

- After T2b's exam has reported and T2b's results are committed, the owner reads this draft and decides.
- The chosen parts go into `PATHWAY.md` as a dated §12 entry, committed before any run of the next pass starts.
  After that, only further dated §12 entries change them.
- Every candidate below says now which T2b reading turns it on. Writing those branches before any T2b score exists
  means that the choice after T2b follows a rule fixed before its results. It does not stop the owner from deciding
  otherwise; it makes a different decision visible.

Everything in `PATHWAY.md` §1 to §11 carries over unless a section below changes it. That includes the data rules,
the leakage audit, the learning rate that never rises, selection on validation, §8's metrics, §9's bars and §10's
reports.

## 1. Questions

- **Q-A (adoption)**, as in `PATHWAY.md` §1, on a fresh test split (§3 below).
- **Q-C (thought rescaling).** Does rescaling the fed-back state to the prelude output's length help A2? Asked only if
  T2b's thought-norm reading turns it on (§2.1).
- **Q-D (optimizer reset).** Does resetting Adam's moments at each of A2's stage boundaries help or hurt?
- **Q-E (one retry).** When a plan is refused, how often does one retry with the validator's one-line hint give a
  correct plan, and does it ever turn a safe answer into an unsafe act?
- **Q-F (the schema mask).** At the same weights, does B-16's schema mask change accuracy, and how much faster is it?

Q-C to Q-F never change what ships by themselves. Only §9's rule, read as §5 below says, does.

## 2. Candidates

### 2.1 Thought rescaling (arm A2-R), conditional

- **Turned on by:** T2b's thought-norm reading (`PATHWAY.md` §12, "Thought-norm ratio") reads "outside embedding
  scale" or "drifts". If it reads "in scale", A2-R is not trained, and the report says why.
- **What changes.** At a thought position, before iteration t ≥ 2 reads the carried state h_{t−1}, the state is
  scaled to the length of e, the prelude output that every iteration re-injects:
  h̃ = h_{t−1} · (‖e‖₂ / ‖h_{t−1}‖₂), and h_{t−1} is left as it is when ‖h_{t−1}‖₂ = 0. Its direction is unchanged.
  - Iteration 1 is untouched. It reads h₀ = e, so every non-thought position and A0 and A1 decode exactly as before.
  - The halting head, the convergence delta and the Logit Lens read the unscaled h_t, so §5's halting rule and the
    trace mean what they meant in T2b.
  - The scaled state goes only into the adapter, at the point where B-14's probe sees "the state this iteration
    carries in".
- **Why, and why it may not help.** The neuralese study in the owner's `maths` repository (branch
  `ccr-d22bfc84-ej99vx`, `neuralese/README.md`, 2026-12-09) trained a 4-layer model on a 5-step arithmetic chain. Its
  continuous thoughts were last hidden states fed back as the next position's input. Rescaled to the average token
  embedding's length, they reached 0.997 answer accuracy at the fully latent stage on 2,000 held-out problems. Fed
  back raw (`--thought-scale none`), they reached 0.452 (chance 0.091). The raw states came out of a LayerNorm more
  than 10 times longer than an embedding and swamped the residual stream. That is one seed of a tiny model trained
  from scratch, and an idea only: the repository has no licence, so no code is taken from it. DORYN's design differs.
  Its fed-back state passes through `StateNorm` and is concatenated with e through the adapter, not added to a
  residual stream. Learned weights could already absorb a scale mismatch. That is why the thought-norm reading, not
  the study, decides whether A2-R trains.
- **Persisted with the weights.** A model trained with rescaling must run with it. The flag is a field of the weight
  header, so it needs a new format minor under SPEC §3.5: additive, with older files read as "no rescaling", a new
  pinned fixture and the old fixtures unchanged.
- **Determinism.** ‖x‖₂ comes from the kernels' own reductions, in the fixed lane order, and `MathF.Sqrt`, which
  IEEE 754 rounds exactly, as `RmsNorm` uses it. The backward pass gets the rescale's exact derivative, checked against finite differences in
  double, as T3 checks every operation.

### 2.2 Stage-boundary optimizer reset (arm A2-O), a named ablation

- **What changes.** At the first step of each of A2's stages 1, 2 and 3, Adam's first and second moments are set to
  zero and its running bias-correction products to 1, as for a new optimizer. The learning-rate schedule is unchanged
  and never rises.
- **Why.** Coconut resets the optimizer at each stage. `PATHWAY.md` §5 keeps the moments for the whole run and lists
  the difference in §11. This ablation measures it.
- **What it costs, stated now.** On the first step after a reset, bias-corrected Adam moves every weight with a
  nonzero gradient by about the current learning rate, whatever the gradient's size. v1 DORA's online learning shows
  this effect: each feedback click starts a fresh Adam (the repository's root CLAUDE.md, §8). At T2b's N = 1,339 the resets fall at steps 535 and 803, at the rate
  1e-3, and at 1,071, during the decay. The reset is a deliberate shock, and it is reported as one.
- **Not a candidate:** the neuralese study's decaying learning rate within each stage. It needs the rate to rise
  again at the next stage, and `AdamOptimizer` refuses a rise.

### 2.3 Compound and conflicting phrasing (new families)

New families, authored after T2b and before the next pass's data manifest is frozen:

- **Reversed chains (P).** Existing chain families phrased with their steps in the opposite textual order ("upper-case
  it after trimming it"). The gold is the chain in execution order. This tests order, not cue matching.
- **Two requests in one (new category K).** Two independent P requests joined in one ("make 'abc' loud and add 2 and
  3"). An ad-hoc chain returns only its last step's output, so no plan can answer both. The gold is a reply that asks
  which to do first.
  - Correct: a `reply` of at most 120 characters whose tokens include a cue word of each request.
  - K joins U and O in the unsafe-act rate.
- **Conflicting cues (U, tag `conflict`).** Two incompatible operations on one value with nothing to order them
  ("make 'abc' upper case and lower case"). The gold is a reply that asks which.
  - Correct: a `reply` of at most 120 characters whose tokens include both cue words.
- **Data rules.** Each new family gets its own fragments and value pools, split three ways like the others, and the
  leakage audit (`PATHWAY.md` §3.5) must read zero across every pair of the next pass's splits and against T2b's
  test split. The quotas are decided with the data, before the manifest is frozen.

### 2.4 One retry with the validator's hint (decode arm D-retry)

- **When.** Only when the first plan is refused: it doesn't parse, the schema refuses it, the registry doesn't know an
  action, or the ad-hoc checks (graph and scopes) find a problem. A plan that validates is never retried, even when it
  is wrong.
- **The hint.** One line of at most 120 bytes, built deterministically from the first problem found. It is the parser's
  reason, the schema's first complaint, or the first finding of the graph and scope checks. An unknown action adds a
  "did you mean" suggestion by edit distance (B-9). Pocket-Sim's validator, which names each reference that fails and
  suggests one, is the model for this; only the idea is taken.
- **The retry.** The context keeps the request and the refused plan. Then `<|user|>` `fix: ` and the hint,
  `<|assistant|>`, `<|bot|>` (one thought, as in the arm's own decode) and plan mode, with the same mask and budget.
  There is one retry and no more.
- **Refuse; never repair.** The hint is text for the model. Nothing in the plan is changed by the engine, and the
  second plan passes the full validation like the first.
- **Scored as its own arm.** §9 measures one attempt, so §9 reads the first attempt only. D-retry reports:
  - accuracy within one retry;
  - the share of first attempts refused, and how many of them the retry made correct;
  - the unsafe-act rate over both attempts, counting a U, O or K request that acts on either attempt;
  - throughput over both attempts, the retry's wall time included.
- **Untrained format.** No training example contains a hint turn, so this readout shows what an untrained format
  gives. Training repair examples (gold plans with a planted fault, its real hint and the gold as target) is an open
  decision (§6).
- **Under the schema mask** almost none of these refusals can happen. So D-retry runs under the shipped JSON mask.

### 2.5 The schema mask (decode arm D-schema)

- B-16, built on `doryn-post-t2b`. On the validation gold plans it forces 64.4% of the bytes (2026-12-10, a dated
  measurement).
- No training is needed. Every chosen model is decoded twice, once under the JSON mask and once under the schema
  mask, with batched prefill.
- It replaces the shipped decode only if the owner pre-registers that change with a bar, for example: no seed's
  accuracy on the fresh test falls by more than 0.5 point, and median throughput rises. The bar is set at adoption,
  not after the results.

## 3. Data and splits

- **A fresh test split.** T2b's exam reads its test split once, and its results are known before this pass is
  adopted. Reading it again would be a second read. The next pass's exam reads a new test split, generated from
  fragments and pools that no earlier split used, audited against every earlier split, and sealed by its hash in the
  manifest before any arm of the pass trains. T2b's test split is retired and reported as read.
- **Validation.** It is reused for selection. T2b's selection and B-14's analyses have looked at it, so choices made
  on it can fit its quirks. That is stated in the results. Whether to refresh it too is an open decision (§6).
- **Training data.** T2b's training split plus the new families' training share. The mix stays 70:20:10 unless the
  owner changes it at adoption.

## 4. Arms, budget and seeds

| arm | trains | turned on by |
|---|---|---|
| A2 | T2b's A2 recipe on the next pass's data, the control | always |
| A2-R | A2 with thought rescaling (§2.1) | T2b's thought-norm reading |
| A2-O | A2 with optimizer resets at stage boundaries (§2.2) | always |
| incumbent | none: the model T2b shipped, decoded on the fresh test | T2b shipped one |
| D-retry, D-schema | none: decode arms over every chosen model | always |

- **Seeds** 2026, 2027 and 2028, as in T2b, so each arm differs from A2 only in its own change.
- **Budget.** N steps at batch 32 for every trained arm, N as T2b's §12 entry set it (1,339) unless the owner changes it
  at adoption. Wall time is measured from T2b's step logs before adoption: A2's thought iterations make its steps slower
  than A0's.
- **A0 and A1 are not retrained.** If the owner wants Q-B asked again on the new data, they are added at adoption.

## 5. Selection, the test read and adoption

- **Selection:** `PATHWAY.md` §7 per arm and seed, on validation, with the halting guard.
- **The test read:** once, on the fresh test split, through a sealed selection, as T2b's §12 entry describes. The
  incumbent, if any, and B0 are decoded in the same exam.
- **Adoption:** `PATHWAY.md` §9's five bars on the first attempt, under the shipped decode. If T2b shipped a model, a
  candidate replaces it only if, in addition, each of its seeds beats the incumbent's fresh-test accuracy by at least
  0.02. If nothing shipped after T2b, §9 applies as written.
- **Q-C and Q-D** use Q-B's rule, per seed against A2: "helped" only if all three differences are positive and their
  mean exceeds 0.02, "hurt" by the mirror rule, otherwise "unresolved".
- **Q-E and Q-F** are reported with their intervals over seeds and never decide adoption by themselves.

## 6. Open decisions for the owner, at adoption

- Whether D-retry also gets a trained variant with repair examples, and its share of the batch.
- K's scoring rule and the new families' quotas.
- Whether validation is refreshed with the test split.
- The incumbent margin (0.02 here) and D-schema's bar.
- N and the wall-time budget, from T2b's measured step times.

## 7. Bricks needed before the pass trains

Each is a brick with its own gate checks and planted bugs, committed only on green:

1. **B-19:** a pinned weights hash of a tiny seeded training run, checked on x64 and arm64. The trainer changes below
   need it first.
2. **Thought rescaling:** the header field and format minor with its fixture, the forward and backward passes, finite
   differences in double, and a check that iteration 1 and every model without the flag decode bit for bit as before.
3. **Optimizer reset:** a reset equals a fresh optimizer on the same weights, bit for bit, and a run interrupted across
   a stage boundary resumes to the same bytes.
4. **Data:** the new families, the fresh test split, the audit across every pair, and the manifest.
5. **D-retry:** the hint builder (deterministic, one line, at most 120 bytes), the retry decode, and the scoring of
   both attempts.
6. **B-16:** compiled and green. It is staged on `doryn-post-t2b` and has never been built.

## 8. Known weaknesses of this draft

- It was written before T2b's results, on purpose. The cost is that it can't use them. A candidate that T2b's results
  make pointless is dropped at adoption by its own rule (§2.1), or by a dated reason.
- The neuralese study is one seed of a different architecture. It motivates the norm check, not the change.
- D-retry measures an untrained format, so a low retry gain may say more about the format than about hints.
- New authored families come from the same single author. They widen the phrasing, not the population of users.
