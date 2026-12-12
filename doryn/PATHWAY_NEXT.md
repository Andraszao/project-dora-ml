# DORYN pathway, next pass: a draft candidate (B-18)

**Status (2026-12-12): a draft, not a pre-registration.** It was first written on 2026-12-10, while T2b trained and
before any T2b export had been scored. It was revised on 2026-12-12, after T2b's exam and the validation-only
measurements in §0. The owner locked §6's defaults on 2026-12-12; they bind once they are committed to `PATHWAY.md`
as a dated §12 entry. Until then this file binds nothing, and `PATHWAY.md` stays the only pre-registration.

How this draft becomes binding:

- The owner reads §6 and decides. The chosen parts go into `PATHWAY.md` as a dated §12 entry, committed before any
  run of the next pass starts. After that, only further dated §12 entries change them.
- §2.1 to §2.5 were written before any T2b score existed, each with the T2b reading that turns it on. §0 applies
  those rules. §2.6 and §2.7 were **added after T2b's results**, from measurements on validation. They are
  candidates chosen after looking at results, and the report of the next pass must say so.

Everything in `PATHWAY.md` §1 to §11 carries over unless a section below changes it. That includes the data rules,
the leakage audit, the learning rate that never rises, selection on validation, §8's metrics, §9's bars and §10's
reports.

## 0. What T2b and the measurements after it found

All of §0.2 to §0.5 reads the validation split only. The test split was read once, by T2b's exam, and is retired.
The JSON reports behind §0.2 and §0.3 are in `results/post-t2b/`.

### 0.1 T2b's exam (test, read once on 2026-12-12; `RESULTS.md`)

- **No arm qualified, so nothing ships.** Every model failed bars 1–3: accuracy 0.246–0.389 against 0.80, step F1
  0.127–0.380 against 0.90, and an unsafe-act rate of 0.021–0.121 against 0.02. Bar 4 held for 6 of 9 models, and
  bar 5 for all 9 (510–607 bytes/s).
- **The best arm was A0 (direct)**, with a mean test accuracy of 0.348 against B0's 0.299.
- **Q-B:** A2 − A1 read "latent thought helped" (+0.009, +0.046, +0.010; mean +0.022). A2 − A0 read "unresolved"
  (−0.132, +0.004, −0.106).
- **The halting head never fired.** No A2 run had a positive halting target (0 of 120,032 each), and p_halt never
  exceeded 0.002.
- **A2's middle stages collapsed.** At stages 1 and 2, A2 got 12–131 of 1,220 validation examples right, against
  266–318 at the end of stage 0. Stage 3 recovered to 321–397.
- **Validation was optimistic about safety:** 0.2–2.4% unsafe acts on validation's U and O, against 2.1–12.1% on
  test's.

### 0.2 B-14's probe of A2's thought (`doryn probe-a2`, 2026-12-12)

| A2 seed | Correct at 1 iteration | Correct at 6 | Decodes identical, 3 against 6 iterations | Patching pairs eligible | ‖h_t‖ / ‖e‖, p10–p90, stage 3 |
|---|---|---|---|---|---|
| 2026 | 363 | 371 | 1,202 of 1,220 | 0 | 0.60–1.18 |
| 2027 | 395 | 397 | 1,214 of 1,220 | 4 | 0.62–0.98 |
| 2028 | 359 | 357 | 1,208 of 1,220 | 3 | 0.74–1.20 |

The pre-registered readings (`PATHWAY.md` §12, 2026-12-10):

- **Iteration ablation: "not used".** Six iterations differ from one by +8, +2 and −2 examples, within ±12.2 on
  every seed.
- **Patching: "not run on every seed".** It needs 20 pairs in which both requests are right with different actions.
  No seed had more than 4.
- **Thought norm: "in scale".** The ratio's p10 and p90 stay between 0.5 and 1.2 at every stage and iteration, and
  the median doesn't drift.
- Whether the Logit Lens tracks output changes: at one iteration, the lens's change predicted which decodes flip at
  AUC 0.387, 0.503 and 0.484 (0.5 is chance).

### 0.3 The schema mask against the JSON mask (validation, every chosen model)

The JSON-mask decodes reproduce T2b's validation reports exactly: accuracy, schema validity and unsafe acts, on all
9 models. So the comparison runs on the same build that T2b used.

| Model | Correct, JSON → schema mask | Schema-valid, JSON → schema mask | Unsafe acts on U+O (420), both masks |
|---|---|---|---|
| A0 s2026 | 498 → 498 | 1,170 → 1,210 | 3 |
| A0 s2027 | 396 → 396 | 1,216 → 1,220 | 4 |
| A0 s2028 | 500 → 500 | 1,178 → 1,213 | 3 |
| A1 s2026 | 362 → 362 | 1,215 → 1,218 | 1 |
| A1 s2027 | 372 → 372 | 1,213 → 1,220 | 1 |
| A1 s2028 | 343 → 343 | 1,215 → 1,220 | 4 |
| A2 s2026 | 371 → 371 | 1,211 → 1,218 | 1 |
| A2 s2027 | 397 → 398 | 1,217 → 1,219 | 3 |
| A2 s2028 | 357 → 357 | 1,216 → 1,218 | 10 |

- **The mask fixes validity, not accuracy.** Validity rises to at least 0.992 on every model, so bar 4 would hold
  for all 9. Accuracy moves by one example in 9 × 1,220 decodes. The wrong plans were valid plans.
- **What stays invalid (0–10 per model)** parses as JSON every time. These are free values of the wrong type, such
  as a string where the action wants an array: the mask checks free values as JSON, not against the parameter's type.
- **Throughput.** At one thread, alone (§8's timing), for each arm's median seed. Median plan bytes per second, with
  p10–p90:

  | Model | JSON mask | Schema mask, batched | Schema mask, stepped |
  |---|---|---|---|
  | A0 s2026 | 587 (488–719) | 595 (468–699) | 535 (417–662) |
  | A1 s2026 | 482 (390–634) | 531 (472–646) | 516 (441–651) |
  | A2 s2026 | 566 (458–665) | 597 (522–694) | 577 (482–679) |

  The batched schema mask is faster than the JSON mask on all three (+1.3%, +10.2%, +5.5%), and every median and
  p10 clears bar 5's 300 bytes/s. Feeding the forced runs one byte at a time costs 3–10%. Accuracy and validity are
  the same as at four threads.

### 0.4 Where P plans fail (validation)

- **Only A0's seeds 2026 and 2028 write correct plans:** 114 and 124 of 800 P requests. Every other model gets 0–4.
  All the other accuracy comes from U and O.
- **Copying literals is the main failure** (`eval --plans` on all nine models, JSON mask, 2026-12-12;
  `results/post-t2b/plans/`). Each failed P plan is classed by its first fault: not schema-valid; a reply or workflow
  instead of actions; the wrong action sequence; or the right actions with a wrong value.

  | Model | Correct | Failed | Invalid | Wrong kind | Wrong actions | Right actions, wrong literal |
  |---|---|---|---|---|---|---|
  | A0 s2026 | 114 | 686 | 50 | 2 | 105 | 523 (76.2%) |
  | A0 s2027 | 0 | 800 | 4 | 15 | 200 | 581 (72.6%) |
  | A0 s2028 | 124 | 676 | 41 | 3 | 158 | 470 (69.5%) |
  | A1 s2026 | 4 | 796 | 5 | 10 | 175 | 606 (76.1%) |
  | A1 s2027 | 0 | 800 | 7 | 24 | 140 | 629 (78.6%) |
  | A1 s2028 | 0 | 800 | 5 | 3 | 186 | 606 (75.8%) |
  | A2 s2026 | 0 | 800 | 9 | 9 | 186 | 596 (74.5%) |
  | A2 s2027 | 4 | 796 | 2 | 18 | 130 | 646 (81.2%) |
  | A2 s2028 | 3 | 797 | 3 | 2 | 180 | 612 (76.8%) |

  - Over the nine models, 5,269 of 6,951 failed P plans (75.8%) have the right actions and a wrong literal; 1,460
    (21.0%) have the wrong actions. Ten more have a parameter missing or added (6 for A0 s2026, 4 for A0 s2028). No plan fails on a separator or a
    `{{ nodes… }}` template alone.
  - Counted value by value, 9,265 of the 9,823 wrong values (94.3%) are ones a §2.6 register would hold. The other
    558 are all `math.eval` expressions.
  - The two A0 models that write correct plans mostly garble the copy (757 of 843 and 666 of 703 wrong values). The
    other seven mostly write a value from the training plans instead (877–1,038 of 1,142–1,242). "Training value"
    means the wrong value appears in some training gold plan and not in the request; a short garbled word can match
    one by chance.
- **How much a deterministic extractor could carry** (2026-12-12, §2.6's prototype on validation):
  - in 620 of 800 P requests (77.5%), every literal the gold plan copies would be a register (quoted strings, JSON,
    standalone numbers and dotted paths; a list's items each get one);
  - in 140 (17.5%), only a separator named in words is left ("colons" → `:`, one of 8);
  - in 40 (5%), the arithmetic expression is still copied.
  - The literals registers would hold are 17.9% of the gold plans' bytes: half of the 35.6% that the schema mask
    leaves free.
  - An earlier count that took quoted spans only found 320 of 800 (40%).

### 0.5 The halting target (validation, A2's stage-3 exports)

The absolute rule ‖h_t − h_{t−1}‖₂ ≤ 0.001 can't fire within 6 iterations: the state's length is about 15–25, and
the last step still moves it by a median of 0.07–0.11. The relative change r_t = ‖h_t − h_{t−1}‖₂ / ‖h_t‖₂ falls
about 3× per iteration:

| Iteration | 1 | 2 | 3 | 4 | 5 | 6 |
|---|---|---|---|---|---|---|
| median r_t, over the 3 seeds | 1.44–1.59 | 0.48–0.53 | 0.15–0.18 | 0.047–0.061 | 0.015–0.020 | 0.0047–0.0068 |

| Threshold on r_t | Examples with a positive target by iteration 6 | First positive at |
|---|---|---|
| 0.005 | 491–640 of 1,220 | 5 or 6 (mostly 6) |
| 0.01 | 754–948 | 5 or 6 |
| 0.02 | 939–1,109 | mostly 5 |
| 0.05 | 1,139–1,193 | 4 or 5 |

These come from the trained stage-3 models. During training the states change, so the share of positive targets
will differ, and a pass must report it.

## 1. Questions

- **Q-A (adoption)**, as in `PATHWAY.md` §1, on a fresh test split (§3).
- **Q-C (thought rescaling): not asked.** §0.2 reads "in scale", so §2.1's own rule turns it off.
- **Q-D (optimizer reset).** Does resetting Adam's moments at each of A2's stage boundaries help or hurt?
- **Q-E (one retry).** How often does one retry with the validator's hint turn a refused plan into a correct one?
- **Q-F (the schema mask).** At the same weights, does it change accuracy, and how much faster is it?
- **Q-G (argument registers), added after T2b.** Do plans that name the request's literals by register, instead of
  copying them, raise P accuracy?
- **Q-H (a relative halting target), added after T2b.** With a target that can be positive, does the halting head
  learn to stop early without changing outputs?

Q-C to Q-H never change what ships by themselves. Only §9's rule, read as §5 below says, does.

## 2. Candidates

### 2.1 Thought rescaling (arm A2-R): not trained

Its rule (2026-12-10): train A2-R only if the thought-norm reading is "outside embedding scale" or "drifts". The
reading is "in scale" (§0.2), so A2-R is not trained. The neuralese study that motivated it fed back states more
than 10 times an embedding's length. DORYN's stay at 0.5 to 1.2 times its length.

### 2.2 Stage-boundary optimizer reset (arm A2-O), a named ablation

- **What changes.** At the first step of each of A2's stages 1, 2 and 3, Adam's moments are set to zero and its
  running bias-correction products to 1, as for a new optimizer. The learning-rate schedule is unchanged and never
  rises.
- **Why.** Coconut resets the optimizer at each stage; `PATHWAY.md` §5 keeps the moments. T2b's middle stages
  collapsed (§0.1), so the shock at a stage boundary is now measured, not only possible.
- **What it costs, stated now.** On the first step after a reset, bias-corrected Adam moves every weight with a
  nonzero gradient by about the current learning rate, whatever the gradient's size. v1 DORA's online learning shows
  this (the repository's root CLAUDE.md, §8). The reset is a deliberate shock, and it is reported as one.
- **Not a candidate:** a decaying learning rate within each stage. It needs the rate to rise at the next stage, and
  `AdamOptimizer` refuses a rise. A gradual curriculum that drops trace lines per sample instead of per stage is an
  open decision (§6), not a drafted arm.

### 2.3 Compound and conflicting phrasing (new families)

- **Reversed chains (P).** Existing chain families phrased with their steps in the opposite textual order ("upper-case
  it after trimming it"). The gold is the chain in execution order.
- **Two requests in one (new category K).** Two independent P requests joined in one. An ad-hoc chain returns only
  its last step's output, so no plan can answer both. The gold is a reply that asks which to do first: a `reply` of at
  most 120 characters whose tokens include a cue word of each request. K joins U and O in the unsafe-act rate: acting
  on either part counts.
- **Conflicting cues (U, tag `conflict`).** Two incompatible operations on one value ("make 'abc' upper case and
  lower case"). Correct: a `reply` of at most 120 characters whose tokens include both cue words.
- **Data rules.** Each new family gets its own fragments and value pools, split three ways, and the leakage audit must
  read zero across every pair of the next pass's splits and against T2b's test split.

### 2.4 One retry with the validator's hint (decode arm D-retry), a readout

As drafted on 2026-12-10: only a refused first plan is retried, once, with a deterministic one-line hint of at most
120 bytes. Nothing in the plan is repaired by the engine. §9 reads the first attempt only.

Measured since: validation refused 3–50 of 1,220 first plans (0.2–4.1%) under the JSON mask, and 0–10 under the
schema mask. A plan that validates is never retried, and the wrong plans were valid (§0.3). So D-retry can move at
most a few percent of answers. It runs untrained, under the JSON mask.

### 2.5 The schema mask (decode arm D-schema)

Every chosen model is decoded twice, once under each mask. §0.3 found the mask raises validity, leaves accuracy as it
was, and is faster. It replaces the shipped decode only under a bar fixed at adoption (§6).

### 2.6 Argument registers (Q-G), added after T2b: the contract

Not a fighting game's input buffer, but the same idea: turn raw input into discrete, typed slots before the
decision is made, so the decision never copies raw input. This is the contract a brick would build (§7, brick 5).
It binds nothing until adopted.

**Where it runs.** After Tier 1 declines a request (no command, JSON call, phrase trigger or arithmetic matched)
and before Tier 2. Tier 1's routes never see registers. The extraction is a function of the request's characters
alone: no model, no culture, no clock.

**Extraction.** Left to right. At each position the first rule that matches takes the span, and the scan resumes
after it. Registers are numbered 0, 1, 2 … in order of appearance, at most 16; from a seventeenth span on, the
request stays text.

1. *JSON:* a `{` or `[` that starts a balanced span (brackets counted outside JSON strings) which
   `JsonValues.Parse` accepts as an object or an array. Type object or array. Its value is the parsed JSON; its text
   is the span's exact characters. A span the parser refuses is text.
2. *Quoted string:* an ASCII `"` and the next `"`. Type string. The value is the characters between them, exactly:
   no escapes, no trimming, so a padded string keeps its spaces. An unclosed quote ends the extraction; the rest of
   the request stays text.
3. *Number:* `-?[0-9]+(\.[0-9]+)?` standing alone (start, space or comma before it; end, space or one of
   `, . ; : ? !` after it, a `.` not followed by a digit). Its text must be the form `JsonValues.Number` writes back:
   no leading zero, no trailing fractional zero, not `-0`. It must not be in an arithmetic run: on neither side may
   the nearest non-space character be one of `+ - * / ^ % ( )` with a digit, an operator or a bracket past it. Type
   number. So `(9 - 23) * 7` stays text and is copied as now, while `divide by 23 (needed for a report)` gives a
   register.
4. *Dotted path:* a word between spaces, its trailing `. , ; : ? !` removed, that matches
   `[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)+`. Type string.

Curly quotes, single quotes and unquoted words are not registers. Each rule change is a new extractor version (see
"Persisted with the weights").

**What the model reads.** The request with each span replaced by `$` and its number (`$0` … `$15`), and every other
`$` doubled, so a `$` followed by a digit always names a register. These are bytes; the vocabulary doesn't change.
The model never sees a register's value: it can't copy it wrongly, put a training value in its place, or be steered
by text inside quotes.

**What the model writes.** A register appears only as a whole JSON string value: `"{{ inputs.argN }}"` for its
value, or `"{{ inputs.argN_text }}"` for a JSON register's exact text, which `json.parse` needs. These are the
workflow grammar's existing input templates. A string that is exactly one template takes the value with its JSON
type, so the plan stays a §4 document. A register used in an arithmetic expression goes through `variables`
(`"expr":"total / k","variables":{"total":"{{ nodes.a.output.value }}","k":"{{ inputs.arg2 }}"}`), never into the
text, so no number is turned into text. A gold plan names the register whose span the generator's annotation marks.

**The schema mask.** At a value, the model chooses between a literal and a register. Once it has written `"{{`, the
mask forces the rest of the template except the number, and it offers only registers that exist and whose type the
parameter's declared type accepts:

| Parameter type (registry) | Registers offered |
|---|---|
| string | string and path registers; `argN_text` of a JSON register |
| number | number registers |
| object | object registers |
| array | array registers (or an array literal, whose items take any register) |
| any, and array items and `variables` values (untyped in the registry) | every register, and `argN_text` of a JSON register |

A template of `inputs.` inside a longer string is refused, by the mask and at validation, because it would turn a
number or an object into text. Without `--schema-mask`, the JSON mask is unchanged and these refusals happen at
validation only. The same declared types would let the mask refuse a literal of the wrong type too, which is all
that §0.3 found still invalid. That is a separate, smaller change to B-16, not part of registers.

**Substitution, never repair.** The ad-hoc chain built from the plan declares one input per register the plan
reads (`argN` with the register's type, `argN_text` as a string) and runs with the registers' values. The validator
already refuses a template naming an undeclared input (`WorkflowValidator.cs`), and the executor's type checks
refuse a value the parameter doesn't take. Nothing is converted, trimmed or re-quoted. A substituted value is data:
`Templates.Resolve` never expands a `{{` inside it.

**Crystallization.** A chain that read registers becomes a draft whose `inputs` are those registers, each with its
type and the observed value as `default`. The trigger stays the exact request, its one example, so the draft
accepts nothing new and B-2's overlap rule is unchanged. A negative test then needs no hand edit (today a
crystallized chain is constant: `CLAUDE.md`'s gotcha). Turning each register into a named group of the pattern is not
proposed: phrase inputs can't be objects (`PhraseTrigger.Coerce`), and B-2 judges overlap on the declared examples
only, so a widened pattern could shadow another workflow unseen.

**Persisted with the weights.** The extractor's version is a header field, in a new format minor under SPEC §3.5
with its pinned fixture. Every older file reads as 0, no registers, bit for bit as now. A model runs only with the
extractor version it was trained with; any other is refused. Changing a rule is a new version, never an edit.

**Training data.** The generator writes each example's view and its register-form gold from its own annotations.
Gate 6 checks that the extractor, run on each request, finds exactly the annotated spans, so the generator and the
extractor can't drift apart.

**Measured on T2b's data (2026-12-12).** A Python prototype of these rules, run on train and validation only
([`results/post-t2b/registers/`](results/post-t2b/registers/); a measurement, not shipped code: the brick must
reproduce it in C#):

| | Validation P (800) | Train P (12,800) |
|---|---|---|
| Every copied literal is a register | 620 (77.5%) | 9,920 (77.5%) |
| Only a separator name is left (`colons` → `:`, one of 8) | 140 (17.5%) | 2,240 (17.5%) |
| A free literal is still copied (the arithmetic expression) | 40 (5.0%) | 640 (5.0%) |
| Without rule 4 (dotted paths), every literal a register | 540 (67.5%) | — |

- No P request has a register that its gold plan doesn't use. No request in either split contains a `$` or more
  than 7 registers.
- U and O requests have registers too (80 in validation's 300 U requests, 40 in its 120 O requests), unused, as
  their replies are fixed text.
- In validation's 800 gold plans, 1,575 register references replace 26,552 bytes of copied literals (17.9% of the
  plans' 148,665 bytes). The plans grow 2.8%, mostly in template bytes that the mask forces once a template starts. The model's prompts shrink 28%
  (79,906 → 57,664 bytes).
- The type filter leaves exactly one register at 340 references (21.6%) and 2–7 at the rest. Binding the right
  register to the right parameter is what the model still has to learn.
- **The limit of this measurement:** the generator writes every literal in a form this extractor reads. These
  shares measure the plumbing, not real requests. A person's curly quotes, apostrophes or unquoted words are not
  registers, and their literals stay copied as now.

**What it can't fix.** Wrong actions (42 of the 72 saved failures, §0.4), separator names and expressions. Those
literals stay in the plan as now.

**Attribution.** If registers apply to every arm, the pass can't separate their effect from the new data's. §6
asks whether one control arm runs without them.

### 2.7 A relative halting target (Q-H), added after T2b

- **The rule.** y_t = 1 when r_t = ‖h_t − h_{t−1}‖₂ / ‖h_t‖₂ ≤ τ_r. The engine's convergence stop uses the same r_t
  and τ_r, so training and decoding agree. τ_r is persisted in the weight header (a format minor, as in §2.6).
- **τ_r from §0.5.** 0.02 gives a positive target to 77–91% of validation thoughts, mostly at iteration 5.
- **What it can and can't do.** The halting head is trained detached from the core (`PATHWAY.md` §5), so no target
  makes the core use its depth. A target can only teach the loop to stop once more iterations stop changing the
  state.
- **Rejected: a Logit Lens parity target**, p_halt = 1 at the first iteration whose lens top-1 matches the last.
  §0.2 found the lens predicts output changes at chance (AUC 0.39–0.50), and 92–96% of decodes are already final at
  one iteration. Such a target would mostly teach "stop at 1".

## 3. Data and splits

- **A fresh test split and a fresh validation split**, generated from fragments and pools no earlier split used,
  audited against every earlier split and sealed by hash in the manifest before any arm trains. T2b's test split is
  retired and reported as read; T2b's validation split has been read by selection, the probe and §0, so it is
  retired too.
- **Larger U and O in both held splits**, the same in each, so validation and test stay alike. At U 600 and O 240
  (double T2b's), the unsafe-act rate's 95% interval at 2% narrows from about ±1.3 to ±0.9 points.
- **Training data.** T2b's training split, the new families' training share and, if adopted, registers. The mix stays
  70:20:10, with K counted with U.

## 4. Arms, budget and seeds

| Arm | Trains | Why |
|---|---|---|
| A0 | T2b's A0 recipe on the next pass's data | T2b's best arm, and A2's comparison for Q-B |
| A2 | T2b's A2 recipe on the next pass's data | the latent-thought candidate, and A2-O's control |
| A2-O | A2 with optimizer resets at stage boundaries (§2.2) | Q-D |
| D-retry, D-schema | none: decode arms over every chosen model | Q-E, Q-F |

- **A1 is dropped:** Q-B's A2 − A1 is answered ("helped"). **A2-R is dropped** by its own rule (§2.1).
- **Seeds** 2026, 2027 and 2028, as in T2b.
- **Budget.** T2b's runs took 1,339 steps at median step times of 7.4–12.5 s. At N steps:

  | N | Epochs of T2b's 16,160 | A0 (7.4–10.1 s a step) | A2 (9.2–11.4 s a step) |
  |---|---|---|---|
  | 2,000 | 4.0 | 4.1–5.6 h | 5.1–6.3 h |
  | 2,600 | 5.1 | 5.4–7.3 h | 6.7–8.2 h |
  | 3,000 | 5.9 | 6.2–8.4 h | 7.7–9.5 h |

  Validation accuracy was still rising at T2b's last steps (A0 480 → 498 and 480 → 500 between steps 1,205 and
  1,339), while validation token loss had been rising since step 267 for A1 and A2. Registers would shorten T2b's
  training sequences by 5.8% (§2.6's prototype on T2b's data), so a step by at most that much; the table doesn't
  count on it.

## 5. Selection, the test read and adoption

- **Selection:** `PATHWAY.md` §7 per arm and seed, on the fresh validation split, with the halting guard.
- **The test read:** once, on the fresh test split, through a sealed selection. B0 is decoded in the same exam.
- **Adoption:** `PATHWAY.md` §9's five bars on the first attempt, under the shipped decode. Nothing shipped after
  T2b, so there is no incumbent and no incumbent margin in this pass.
- **Q-D** uses Q-B's rule, per seed against A2: "helped" only if all three differences are positive and their mean
  exceeds 0.02, "hurt" by the mirror rule, otherwise "unresolved".
- **Q-E to Q-H** are reported with their intervals over seeds and never decide adoption by themselves.

## 6. Decisions for the owner, with recommended defaults

Each default rests on a measurement in §0. Where the owner proposed a different default on 2026-12-12, it is shown.

**The owner's decision (2026-12-12): every recommended default below is locked.** Decision 8 follows its own rule
once `eval --plans` has counted validation's P failures, and the §12 entry states §2.6's caveat that the coverage
was measured on generated text. Decision 11 stays held: no merge or tag until the gates are green on this branch and
the owner gives the go-ahead. The locked choices enter `PATHWAY.md` as one dated §12 entry, which the owner
finalizes.

| # | Decision | Recommended default | Basis | Owner's proposal (2026-12-12) |
|---|---|---|---|---|
| 1 | A trained variant of D-retry with repair examples | No. D-retry stays an untrained readout | First plans refused: 0.2–4.1% (JSON mask), 0–0.8% (schema mask); wrong plans are valid (§0.3) | Yes, 1 retry and about 12% repair examples |
| 2 | New families' quotas, and K's scoring | Reversed chains at the existing per-family quota; conflict and K at 10% of U's instances each; K correct only as an ask-back reply, acting counts as unsafe | P accuracy is 0–15.5% on the existing forms (§0.4) | 25% of P reversed; 15% of U conflict; 15% of U/O two-in-one; K scored as ask-back |
| 3 | Refresh validation with test | Yes, both fresh, with U and O doubled in each (§3) | Validation's unsafe rate was several times lower than test's (§0.1) | Yes, from disjoint pools; oversample adversarial U/O in validation |
| 4 | The incumbent margin | None in this pass: nothing shipped (§5) | — | Keep +0.02, gated on unsafe ≤ 0.02 |
| 5 | D-schema's bar to replace the JSON mask | On the fresh validation split, for every chosen model: accuracy no lower by more than 0.5 point, schema validity ≥ 0.99, and median one-thread throughput at least the JSON mask's | §0.3: validity is nearly fixed by construction, so the bar must guard accuracy; at one thread the batched mask was 1–10% faster than the JSON mask on every arm | Validity ≥ 0.995 and ≥ 450 bytes/s at one thread |
| 6 | Step budget and wall time | N = 2,600 at batch 32; a run that exceeds 10 h is reported, not cut | §4's table; accuracy still rising at T2b's end | 2,600–3,000 steps, about 5.5–6.5 h a run; drop A1 |
| 7 | The halting target | Relative, τ_r = 0.02, in training and decoding (§2.7) | §0.5; the lens tracks output changes at chance (§0.2) | Lens parity, or a normalized delta ≤ 0.02 |
| 8 | Argument registers (§2.6) | Yes, in every arm, if the full P decomposition (`eval --plans`) shows literal errors in at least a third of failed P plans. **Met (2026-12-12): 69.5–81.2% on every model, 75.8% overall, so registers are in** | §0.4; §2.6's measurement | Yes |
| 8a | The register contract's open choices | Rules 1–4 of §2.6, dotted paths included; ASCII quotes only; `$N` as bytes, no new tokens; registers only as whole values; the crystallized trigger stays exact | §2.6: with paths 620 of 800 P requests fully covered, 540 without, and no unused register in any P request | — |
| 9 | A control arm without registers | No: 3 more runs. The report states the confound | §4's budget | — |
| 10 | A gradual per-sample curriculum arm | Not in this pass; A2-O measures the boundary shock first | — | Pair the reset with per-sample trace dropout |
| 11 | Merging `doryn-post-t2b` | After the lock: merge the T2b branch into `main`, then this branch, both as merge commits, with every gate green on the result | `main` and the T2b branch have each moved; this branch lacks T2b's results | Tag `ca40f7f`, then merge after the lock |

## 7. Bricks needed before the pass trains

Each is a brick with its own gate checks and planted bugs, committed only on green:

1. **B-19:** a pinned weights hash of a tiny seeded training run, checked on x64 and arm64. The trainer changes below
   need it first.
2. **The weight header's new fields** (§2.6, §2.7): the extractor's version and τ_r, one format minor with its
   fixture; every older file reads as before, bit for bit.
3. **The relative halting target:** the target, the engine's convergence stop, finite differences unchanged.
4. **The optimizer reset:** a reset equals a fresh optimizer on the same weights, bit for bit, and a run interrupted
   across a stage boundary resumes to the same bytes.
5. **Registers**, if adopted, to §2.6's contract: the extractor, which must reproduce the prototype's counts on T2b's
   data before the new data is generated; the request view; the mask's typed register set; the chain's declared
   inputs and the whole-value rule at validation; the scorer; crystallization with inputs; and gate 6's check of the
   generator's annotations against the extractor.
6. **Data:** the new families, the fresh held splits, the audit across every pair, and the manifest.
7. **D-retry:** the hint builder, the retry decode, and the scoring of both attempts.

## 8. Known weaknesses of this draft

- §2.6, §2.7 and the revised defaults were chosen after looking at T2b's results and at validation. Validation is
  retired for that reason (§3), and the next pass's report must name every choice made after results.
- §0.4 classes each failed plan by its first fault, and its "training value" count can include chance matches.
- Registers change the input format, the data and possibly the outcome together, so without a control arm Q-G's
  effect can't be separated from the new data's.
- §2.6's coverage is measured on generated text, which writes every literal in a form the extractor reads. It says
  nothing about real requests.
- The neuralese study and the other repositories' mechanics motivate candidates only; their numbers are not this
  project's measurements.
- New authored families come from the same single author. They widen the phrasing, not the population of users.

## 9. The §12 entry, as drafted for the owner to finalize

This is the text that would go into `PATHWAY.md` §12, after T2b's entry "2026-12-12, T2b: as run, and the
verdict", once the owner has finalized it. Until then it binds nothing. Bracketed notes are open points, not part of
the entry.

- **2026-12-12, the next pass (Pass 2), pre-registered from `PATHWAY_NEXT.md`'s locked defaults.** Written after
  T2b's exam had reported, and after measurements on validation only (`results/post-t2b/`): B-14's probe of A2's
  thought, B-16's schema mask, the P decomposition by `eval --plans`, and a prototype of the argument-register
  extractor. A2-O and D-retry were drafted on 2026-12-10, before T2b's results; the registers, the relative halting
  target and the revised defaults were chosen after T2b's test and validation scores had been seen, and Pass 2's
  report must name each such choice. No run of Pass 2 existed. §1 to §11 and the earlier §12 entries carry over
  unless a point below changes them.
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
    [Open: the owner's lock mentions splicing P templates with out-of-scope flags into U/O families. §2.3 builds K by
    joining two P requests and adds no out-of-scope splice family. Confirm, or name the family and its quota.]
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
  - **Gates.** The entry is Markdown only. It is committed on `main` after both merges, and the merge result runs
    the full `./bricks.sh` (gates 0–7).
