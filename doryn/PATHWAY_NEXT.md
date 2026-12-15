# DORYN pathway, next pass: a draft candidate (B-18)

**Status (2026-12-12): a draft, not a pre-registration.** It was first written on 2026-12-10, while T2b trained and
before any T2b export had been scored. It was revised on 2026-12-12, after T2b's exam and the validation-only
measurements in §0. The owner locked §6's defaults on 2026-12-12, and they were entered in `PATHWAY.md` §12 the
same day (§9). That entry binds; this file doesn't, and `PATHWAY.md` stays the only pre-registration.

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
finalizes. Both happened on 2026-12-12 (§9).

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
   need it first. Built on 2026-12-12 (`Golden.TrainA0`–`TrainA2`, gate 6); CI's arm64 job passed it
   on 2026-12-13.
2. **The weight header's new fields** (§2.6, §2.7): the extractor's version and τ_r, one format minor with its
   fixture; every older file reads as before, bit for bit. Built on 2026-12-13 as format 1.1 (SPEC §3): the request
   view's version (u32, byte 192; it covers the four span rules and the `$N` / `$$` encoding) and τ_r (f32, byte 196).
   Only view 0, the raw request, is implemented, so the 1.1 fixture holds view 0 and τ_r 0.02, and gate 3 pins the
   two offsets directly (SPEC §3.5, rule 3's exception); item 5 adds a second 1.1 fixture with view 1. The writer
   writes 1.0 for a model with neither field, byte for byte as before. The engine's stop at r_t ≤ τ_r was built here
   too, so that no τ_r file is decoded by a rule it doesn't name (SPEC §2), and the trainer refused τ_r above 0
   until item 3 was built.
3. **The relative halting target:** the target, finite differences unchanged. (The engine's convergence stop was
   built with item 2.) Built on 2026-12-13: the training forward pass sets y_t = 1 where `Convergence.Reached` holds
   at its own h_t, the code that stops the engine, and gate 6 checks it against r_t recomputed from the engine's
   states; a model without τ_r keeps T2b's target, bit for bit (B-19's pins). The finite-difference check now runs
   with targets of both values too. `doryn train --relative-convergence 0.02` gives a run Pass 2's τ_r, and checkpoint
   version 2 records it, so a run resumes only under the same value.
4. **The optimizer reset:** a reset equals a fresh optimizer on the same weights, bit for bit, and a run interrupted
   across a stage boundary resumes to the same bytes. Built on 2026-12-13 as the arm A2-O (`doryn train --arm A2-O`):
   at the first step of each of A2's stages 1, 2 and 3 the trainer calls `AdamOptimizer.Reset`, which zeroes the
   moments and t and sets the products β₁ᵗ and β₂ᵗ to 1, and keeps the rate, so the schedule never rises. Gate 6
   checks that a reset optimizer is a fresh one for every later step, that the reset step equals a fresh optimizer's
   first step on the same weights, byte for byte, and that a run interrupted after any of its steps resumes to the
   same bytes. The reset follows from the step alone, so a checkpoint needs no new field. Five seeded steps keep
   pinned bits (`Golden.TrainA2O`), and the run's history marks each reset step. T2b's matrix tooling (`score`,
   `select`, `exam`, `probe-a2`) covered T2b's three arms only until the A2-1 brick: since then `select --matrix
   pass2` and the exam cover Pass 2's four arms (§11), and since the readout brick (2026-12-14) `probe-a2` probes
   Pass 2's chosen A2 and A2-O checkpoints as well as T2b's A2.
5. **Registers**, if adopted, to §2.6's contract: the extractor, which must reproduce the prototype's counts on T2b's
   data before the new data is generated; the request view; the mask's typed register set; the chain's declared
   inputs and the whole-value rule at validation; the scorer; crystallization with inputs; and gate 6's check of the
   generator's annotations against the extractor. Built on 2026-12-13 as request view 1 (SPEC §6.1a):
   `Automation/Planning/Registers.cs` holds the extractor (version 1) and the view, and `Generator` applies a view-1
   model's view itself. The 1.1 fixture `format-1.1-view1.dwt` is pinned in gate 3. Under `Schema`, the mask offers
   `{{ inputs.argN }}` and `{{ inputs.argN_text }}` only as whole string values, filtered by the parameter's type
   (gate 2). The chain declares the registers its plan reads, typed, and refuses an undeclared register, a wrong
   type, a register inside a longer string, a path after it and a declared input nothing reads (gate 4); nothing is
   converted. A crystallized draft keeps those inputs, with the observed values as defaults. `DataGenerator.InView`
   puts an example in a view and builds P's gold in register form from the generator's own annotations, and
   `doryn train --request-view 1` trains in it; the scorer reads each decode in the view it read. Gate 6 checks the
   C# against the prototype on T2b's train and validation splits: the views and their bytes, the reference counts
   and the plans match, except 15 validation and 42 train plans, all `sum-scale*`, where a summed number equals k.
   The prototype maps by value and names the last such register; the C# names the annotated one
   (`results/post-t2b/registers/README.md`). Every gold plan reads all its registers and runs on them.
6. **Data:** the new families, the fresh held splits, the audit across every pair, and the manifest. **Built
   (2026-12-14)**, as PATHWAY §12's entry of that date fixes it (SPEC §6.1b): Pass 2's sources are in `data/pass2/`,
   `Training/Pass2Data.cs` draws the 29 new families and the fresh held splits, and `doryn data write|check --pass 2`
   writes or checks `data/generated/pass2/` and `data/pass2/data_manifest.json`. T2b's manifest still regenerates
   byte for byte, and Pass 2's training split begins with T2b's 16,160 examples, byte for byte. Every gated audit
   count is zero, on requests and on values; generation redrew 224 validation and 209 test candidates that
   overlapped an earlier split. The counts are the entry's but one: O's 240 held instances are all direct, as T2b's
   were, because no O role in T2b's lexicon has an indirect cue, where the entry's line on indirect instances says 16 of
   40 (P 8 of 20, plain U 14 of 36, conflict 24 of 60 and K 8 of 20 are as it says), and a dated PATHWAY §12 correction
   (2026-12-14) records it. The unchanged prototype, run once on Pass 2's train and validation
   (`results/pass2/registers/`), read every example, K and conflict included, and agrees with the C# extractor on every
   count and view, and on every plan but 86 training and 22 validation plans, all `sum-scale*` and `rev-sum-scale*`,
   where a summed number equals k. The four reported items are in the reports: giveaway words in the manifest, P's
   accuracy by chain length (`by_steps_p`), the exam's register-form B0 (`b0_registers`) and Q-E's repeats (`repeated`,
   `retry_repeated`).
7. **D-retry:** the hint builder, the retry decode, and the scoring of both attempts. **Built (2026-12-13)**, with
   `reply_rate_p` beside it (PATHWAY §12's third 2026-12-13 entry). A first plan the scorer refuses, under the JSON
   mask, gets one retry: the model reads its first turn again, then `<|eos|><|user|>`, a hint of at most 120 bytes and
   `<|assistant|><|bot|>`, and writes the plan again in the arm's own mode, thought and budget, cut to the context's
   room (`RetryTurn`, gate 2). The hint names the scorer's first problem with fixed phrases, step numbers and the
   registry's or the request's names, never the plan's text (`RetryHint`, gate 6). `eval --retry on`, every chosen
   model's validation report in `select` and every exam model report Q-E: refused first plans, retries, their validity
   and accuracy, every §8 metric within one retry, unsafe acts on either attempt, a breakdown by hint and the
   throughput with the retry's time added. §9, selection and the exam's first-attempt counts never read it.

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

## 9. The §12 entry

The owner finalized the drafted entry on 2026-12-12, adding no family that splices an out-of-scope flag onto a P
request, and it was entered in `PATHWAY.md` §12 the same day as "2026-12-12, the next pass (Pass 2),
pre-registered from `PATHWAY_NEXT.md`'s locked defaults", after T2b's entry. That entry binds. Where this file and
it differ, the entry wins; the draft is in this file's history.

## 10. Pass 3+ candidates, outside findings and post-validation host notes (non-binding)

Recorded on 2026-12-13 at the owner's request, after weight format 1.1 merged into `main` (`9ef29b0`). **Nothing
here binds.** Pass 2 is what `PATHWAY.md` §12's entry of 2026-12-12 says. A candidate below enters a pass only
through a dated §12 entry that pre-registers its arm, its bars and its adoption rule before that pass's first run.
The notes under each candidate are facts about the code on 2026-12-13, recorded so that a pre-registration starts
from them. Several candidates come from analogies: a fighting game's input and state rules, and quantum-inspired
decoding. As §8 says of the neuralese study, an analogy motivates a candidate; it measures nothing. §10.3, added
later the same day, records outside repositories' findings and what T2b's data says about each, and §10.4 (2026-12-14)
does the same for a second review.

### 10.1 Pass 3+ model, extractor and data candidates (non-binding)

1. **Register-availability masking before token 1.** Before the first byte, the schema mask (`--schema-mask`) gets
   the types of the `$arg` registers that the request view extracted. It prunes every action whose required
   parameter has no register of its type, so a request that lacks the values an action needs can only get a reply.
   - **Scopes would prune nothing.** Tier 2 never runs an action that needs a scope. An `actions` plan may name only
     scope-free actions: the ad-hoc chain refuses any other, and the schema mask doesn't allow one (B-16). A
     `workflow` plan is only written to `draft/` (`Orchestrator.ProposeDraft`) and never runs. T2b's unsafe acts
     (0.021–0.121 on test, against the 0.02 bar) were `actions` or `workflow` answers to U and O requests that
     should have had a reply (`PATHWAY.md` §8). Granted-scope flags would have stopped none of them. The candidate is
     therefore register availability only.
   - **It builds on §7's item 5**, the mask's typed register set, which isn't built yet.
   - **It lowers the unsafe-act rate by construction.** So it is a decode arm, pre-registered and reported with the
     mask on and off, as D-schema is (§2.5). It decides structurally when the model may act; it doesn't show that
     the model recognizes a request it should ask about.
2. **Request view 2 (header byte 192 = 2): deterministic leniency.** A second request view that also reads smart
   quotes, trailing punctuation and unit suffixes. Under §2.6's rule, every rule change is a new view version. A
   model is trained with its view and runs only with it.
   - **No new format minor.** Byte 192 exists in format 1.1 (SPEC §3.2), so view 2 needs another 1.1 fixture,
     written once and pinned by SHA-256 (SPEC §3.5), not a new minor. The registers brick adds view 1's fixture
     first.
   - **Open question for the pre-registration: boundaries or values.** A view that only moves a register's
     boundaries (a value between curly quotes, a number before a full stop) keeps each register's value as the
     request's exact bytes. A view that changes values ("5 kg" read as 5, curly quotes rewritten) hands an action
     text the user didn't write. That is "refuse, never repair" (`CLAUDE.md`, mined rules) broken by another route.
     The validator and the executor keep refusing malformed plans without coercion either way; the question is what
     the view may give them.
   - **Its coverage on real requests is unknown.** §2.6's locked contract reads ASCII quotes only, and its coverage
     was measured on generated text (§8).
3. **Tail-perturbed P requests and slot-naming ask-backs.** The symbolic teacher appends one conflicting cue, one
   out-of-scope flag or one broken register reference to the end of an otherwise valid P request, and the gold
   becomes a U or O reply. This tests whether the model stops and asks instead of acting through the gap.
   - **Pass 2 left it out on purpose.** The owner finalized Pass 2's entry with no family that splices an
     out-of-scope flag onto a P request (§9).
   - **It must stay distinct from §2.3.** Pass 2's conflict-cue U and two-in-one K families come first. The new
     families need their own fragments and value pools, split three ways. The leakage audit must read zero across
     every pair of splits, against those families and against every earlier test split.
   - **U already names its slot.** A U answer is correct only as a reply of at most 120 characters whose tokens
     include the slot word (`PATHWAY.md` §8). What would be new is a fixed ask-back form whose answer the
     extractor can read as one register. That changes what a correct U reply looks like, so it is pre-registered
     as a scoring rule, as K's cue-word rule was (§6, decision 2).
4. **Block-orthogonal or low-rank (MPS) core state mixing.** Parameterize the core's state mixing (the adapter that
   reads [h_{t−1} ; e], or a new mixing step) with block-diagonal orthogonal transforms (Householder or Givens
   rotations) or a low-rank matrix product state. It would be written in 8-lane C# with no NuGet, and fit within the
   small preset's 3.5 MB of core and adapter weights (SPEC §2).
   - **Norm preservation isn't the gap.** h_t = StateNorm(Core(u)) is RMS-normalized at every iteration, so ‖h_t‖₂
     is already set by the state norm's gains. B-14's probe read T2b's thought norm as "in scale" (§0.2). The
     pre-registration must name what the change should improve, for example A2's depth, which read "not used"
     (§0.2), and measure that.
   - **Determinism.** `DetMath` has no sine or cosine. Givens angles would need one, added and pinned in gate 1.
     Householder vectors need only dot products and a division.
   - **It is a new architecture.** It needs new tensors (a format minor and its fixture, SPEC §3.5), backward
     operations checked against finite differences (gate 6, T3) and its own arm. It can't reuse earlier weights.
5. **A fixed-width beam (K ≤ 4) after a thought.** Decode K ≤ 4 hypotheses deterministically, with no heap
   allocation: every hypothesis's cache lives in the request arena. When the hypotheses disagree, fall back to an
   ask-back.
   - **"Interference" needs a rule.** Hypotheses carry real log-probabilities, not complex amplitudes, so nothing
     cancels unless a rule says so. The testable form is a disagreement rule. For example: answer with an ask-back
     when the two best plans differ in their action sequence and their scores are within a pre-registered margin.
     Ties break by hypothesis index, so every machine gets the same result.
   - **Where it branches.** The latent loop carries one continuous state per position, so a beam branches on
     sampled bytes, not inside the loop. A beam at `<|bot|>` means the plan decoded after the thought.
   - **Cost.** K hypotheses need K caches and up to K times the decode work. One hypothesis at a time ran at
     510–607 bytes/s in T2b, so K = 4 would fall below §9's 300 bytes/s bar unless the hypotheses run as rows of
     B-16's batched kernels.
   - **It changes the unsafe-act rate through its decision rule.** So, like item 1, it is a pre-registered decode
     arm, reported with the rule on and off.
   - **A disagreement reading with no calibrated threshold (owner, 2026-12-13).** Put every hypothesis through the
     validator and the scope-free actions it names, on the request's registers. Two valid hypotheses whose outputs
     differ are a reason to ask, not a score to tune. The pre-registered validation reading: does that disagreement
     separate U and K requests from P requests? A threshold calibrated on validation wouldn't carry its promise to
     test, because the splits are built to differ (§10.3, item 7).

### 10.2 Post-validation Godot host notes (deferred until validation passes)

The owner's direction (2026-12-13): Godot wiring waits until a model passes validation. These notes are for that
bridge. All of it lives in the Godot host, outside `Doryn.Core`, so gate 0's checks and the pinned x64 and arm64
hashes are untouched. Nothing here is built.

1. **An input-buffer ring and frame-budget scheduling.** A fixed-window C# ring of input bitmasks in Godot's
   `_physics_process` loop (60 FPS, 16.67 ms a frame). It merges chord presses a few frames apart and latches
   intents while a plan runs, then dispatches them on the first idle frame.
   - **The buffer belongs in the host.** DORYN keeps no state between requests: each request's memory lives in one
     arena, zeroed on exit.
   - **Tier 1 takes text and runs inside a frame.** Its input is a command, a raw JSON action call or a phrase
     trigger, so the bridge turns a latched intent into one of these. Its p99 (about 0.02–0.09 ms measured; the
     contract is 1 ms) fits in one frame, so it can run synchronously.
   - **Tier 2 runs on a worker thread.** Each request owns its arena, so concurrent requests share no state. A
     one-step ActionPlan is about 86 bytes, for example
     `{"kind":"actions","steps":[{"id":"a","action":"text.upper@1","params":{"text":"$1"}}]}`. At T2b's
     510–607 bytes/s that is roughly 140–170 ms, 9 to 10 frames, before any thought steps. The schema mask feeds
     forced bytes in batched passes, which should shorten it; the host must measure it. A telegraph, a dialogue
     beat or a recovery animation can cover the wait.
   - **Make the bridge a gate first.** Before an action prototype, a headless replay test can check it: a recorded
     per-frame input log goes in, and the expected dispatch sequence comes out. It can run in CI with headless
     Godot, as dora-bio's gates do. A playable testbed then checks how it feels.
   - **Warm-up.** The CLI turns tiered compilation off so that timings don't depend on tier-up (`CLAUDE.md`,
     gotchas). A Godot host runs with its own runtime settings, so its first requests may be slower than later ones.
2. **A host-side particle-wave context field and a `--trace-latent` visualizer.** All particle and GPU compute work
   stays in the host. A coarse wave or force field gathers spatial gameplay triggers into Tier 1 routes (commands
   or raw JSON calls, as in note 1). A read-only GPU particle emitter draws the latent trace as diegetic thought
   feedback: p_halt, the step's change and the Logit Lens's top tokens.
   - **r_t isn't in the trace today.** `LatentStep` carries the position, the step, p_halt, δ_t and the lens's top
     tokens. r_t needs ‖h_t‖₂, which the trace doesn't expose. Adding it changes `Doryn.Core` and gate 2, where
     tracing must stay a pure observer: outputs bit-identical with it on or off.
   - **Drawing the trace changes nothing the model decides.** Tracing is a request option and a pure observer, so
     the host can show it or not without changing a decode.

### 10.3 Outside findings, checked against T2b's data (recorded 2026-12-13, non-binding)

Two reviews by the owner on 2026-12-13: four repositories named from the 40 most-starred in one search, then a
triage of all 599 repositories tagged small-language-models on GitHub, 29 read in depth (four wouldn't open). The
numbers are what each repository reports, mostly one person's project with one or two runs; each link to DORYN is
the owner's inference, and the licences weren't checked, so these are ideas only. Where T2b's data could test a
point, it was measured on 2026-12-13: after T2b's exam, on validation only, with no bar set in advance. Those
numbers are exploratory and decide nothing.

**What T2b's data says.**

1. **A2's middle stages collapsed on the act-versus-ask decision, not on plans** (uabr-slm: a later training stage
   erased a small model's call-or-answer routing). Per-category scores of every A2 export (`runs/t2b/A2-s*/eval`,
   raw weights, halting on), unsafe acts on validation's 420 U and O requests:

   | A2 seed | End of stage 0 (535) | Stages 1–2 (669 to 1,071) | Stage 3 (1,205 and 1,339) |
   |---|---|---|---|
   | 2026 | 8 | 263–309 | 1–3 |
   | 2027 | 8 | 306–400 | 0–3 |
   | 2028 | 6 | 204–271 | 10–20 |

   - P stayed at 0–4 correct throughout; the stage-1 and stage-2 losses are U and O requests answered with actions.
   - U and O were in every stage's training mix, so replaying them didn't prevent it.
   - Pass 2 can tell the causes apart: A2-1 (the curriculum at one iteration) against A2, and A2-O (the optimizer
     reset at each stage) against A2. The per-category counts are in every export's validation report already.
2. **The thought's direction (LM-Dispersion: small models' embeddings collapse into a cone).** B-14 measured the
   thought's length, not its direction. From its states export (`runs/t2b/probe/A2-s*-states`: the last export of
   A2's stage 3, step 1,339; 1,220 validation requests):

   | State | Mean cosine between two requests | Participation ratio (of 256) |
   |---|---|---|
   | Token embedding table (264 rows) | 0.000 | 129–130 |
   | Prelude output e = h₀ | 0.50–0.67 | 3.5–8.1 |
   | h₁ | 0.42–0.44 | 8.5–21.5 |
   | h₃ to h₆ | 0.38–0.41, the same to three decimals | 10.9–21.8, the same |

   - The embedding table hasn't collapsed. The core widens the prelude's output, and the spread is set by about
     iteration 3.
   - The state still contracts after that: the median r_t over iterations 1 to 6 is 1.44–1.59, 0.48–0.53,
     0.15–0.18, 0.05–0.06, 0.015–0.020 and 0.005–0.007, about a third of the step before. It first reaches
     τ_r = 0.02 near iteration 5, while 1,202–1,214 of 1,220 decodes are the same at 3 and 6 iterations (§0.2).
   - Reading: the core contracts toward a fixed point and the decode settles well before the state does. That fits
     "depth not used" better than collapse. Under Pass 2's target, states like these give positive halting targets
     at about iterations 5 and 6 of stage 3's six, and few at stages 1 and 2.
3. **Clamping the thought costs A2 almost nothing** (looped-needle: a 3-pass loop run at 2 passes did worse than
   no loop). A2 at one iteration got 363, 395 and 359 correct, against 371, 397 and 357 as shipped (§0.2): its loop
   is robust to shortening, because it contracts, and unused for the same reason.
4. **Decodes at one iteration and as shipped differ on 49–99 of 1,220 per seed** (bojador: disagreement between a
   shallow and a deep answer as the trigger for more compute). Whether those are the wrong answers isn't in B-14's
   reports, which keep counts, not per-example decodes.
5. **The wrong family is rare** (tier: small models fail at choosing the tool family). Of T2b's 1,460 validation P
   plans with the wrong actions (§0.4), 816 chose the right families and a wrong tool, 426 had the wrong number of
   steps, and 218 named a wrong family: 3.1% of the 6,951 failed P plans.
6. **Repetition under the mask is rare** (toolhound: constrained decoding looped on unbounded strings). 129 of
   T2b's 10,980 validation decodes (nine models) were invalid, and 5 of those repeat one short run four or more
   times. Registers remove most free strings anyway, so bounding literal lengths isn't needed on this evidence.

**What the outside evidence suggests.**

7. **A calibrated error budget won't carry here** (solvi: an error budget calibrated on labelled examples sends
   uncertain cases to a person; FineTuneRoboAgent: gate on a calibrated threshold, then plan). T2b's validation and
   test splits share no phrasing or value by design, so a threshold calibrated on validation inherits the gap it
   should close: 0.2–2.4% unsafe acts on validation, 2.1–12.1% on test. Tier 2 already runs only scope-free actions,
   and a workflow needs a named approval. If tried, a threshold is a decode arm, reported with it on and off.
8. **Retry helps where the engine can see the error** (stepmold: checks cut silent wrong answers but moved pass
   rates by under 5 points; Mingbird: exact failure messages). Only 0.2–4.1% of T2b's first plans were refused
   (§2.4). For the D-retry brick, within the locked entry: the hint describes the error and never quotes the
   model's output (stepmold's rule).
9. **Validation can understate unsafe acts** (robot-tool-decisions: a fixed tool set doubled false actions, and
   held-out tool families raised them to 0.10–0.12; needle2-toolcall-lora: refusals fell from 100% to 62.5% after
   tuning). A safety split that holds out whole U and O families or request shapes would test it directly.
10. **Seed noise is large** (longcot-noise-floor, Mingbird, looped-needle: +4.3 and +1.0 points on two seeds).
    T2b's A0 seeds scored 0.294–0.389 on test, against Q-B's 0.02 margin. With three seeds, "unresolved" is a likely
    and honest reading of Q-D and Q-H, which decide nothing.
11. **Candidates for a later pass, each needing a pre-registration:**
    - a random number of core iterations per training step, as Huginn trains (Geiping et al. 2025), with item 3's
      risk that it trains a more robust contraction rather than a useful depth;
    - a compute-matched comparator without the loop (looped-needle: no looped model beat a plain one at equal
      layer runs);
    - per-stage monitoring of the act-versus-ask decision, or advancing a stage on a plateau (item 1; shimballm);
    - unseen-combination splits beside fragment and pool splits (ingot), U requests made by deleting a value from a
      P request and paired with it (gsm-u), and clause-swap pairs for K and O that cue words can't solve
      (jev-scope-challenge);
    - retrieve, adapt and veto: B0 retrieves a plan, the model adapts it, the engine refuses what doesn't validate
      (quantum-cortex, ingot: a simple baseline beat the model, as B0 does here);
    - in Pass 2's readout (needs a §12 entry; options in §12): a linear probe on the thought state (mute), item 4's
      disagreement as an error flag, and correct asks on U reported beside false asks on P (toolshift-bench).
12. **Engine gaps, after Pass 2:** a path that demotes or retires an active workflow, with a recorded reason
    (workcompiler); DORYN's workflow commands today are list, validate, verify, activate and run. And a deadline and
    cooperative cancellation for live runs (midge), checked between nodes so dry runs stay deterministic.

**Guardrails for later passes, from the owner's review on 2026-12-13.**

13. **Iteration rewards only against the gold output.** A training signal that rewards an extra iteration when it
    turns a wrong output into the teacher's expected one is exact, because every generated example has one. Never
    reward "the plan ran": that pays confident wrong plans. It waits until a pass shows depth changing decodes.
    Small-sample preference tuning is a caution (yantra: 66 pairs dropped exact arguments from 0.65 to 0.14).
14. **No composite actions added to Tier 2 after training.** A model with a fixed action vocabulary can't choose a
    workflow promoted after it was trained, and a composite with a scoped action couldn't run from Tier 2 anyway.
    Tier 1's phrase triggers already route active workflows in under a millisecond.
15. **No list combinators whose length is set at run time.** `map(action@v, list)` over registered actions needs no
    expression, but a predicate (`filter`) is either a registered action or an expression, and a length known only
    at run time breaks the graph fixed at activation and the dry run's fixed count of fixture answers. Repeat nodes
    stay literal and unrolled.

### 10.4 Second review, checked against T2b's data (recorded 2026-12-14, non-binding)

The owner's second review, on 2026-12-14, went back to §10.3's sources. It cloned and read the code, configs, results
files and linked papers behind the top findings, opened the four repositories that hadn't opened, read 38 more that the
first triage passed over (16 had something for DORYN), and read the halting code of Huginn, Ouro (LoopLM) and OrbitLM.
Nothing was run. A number marked verified was rechecked in the repository's own code or results files; a repo claim is
the README's alone. Each link to DORYN is the owner's inference, and the licences weren't checked, so these are ideas
only. The review finds nothing that forces a change to Pass 2 as locked. This section records only what §10.3
doesn't, each point set against T2b's data where that data can test it.

**Corrections against T2b's data.**

1. **τ_r = 0.02 isn't short of positive targets on trained stage-3 states.** The review expects the relative target to
   give "almost no positives while the state still moves 0.07 to 0.11 at iteration 6". That figure is the absolute
   step ‖h₆ − h₅‖₂ (`RESULTS.md`, §0.5), which is why the absolute rule (≤ 0.001) never fired. The relative r_t falls
   about 3× per iteration, to a median of 0.0047–0.0068 at iteration 6, and τ_r = 0.02 gives 939–1,109 of 1,220
   validation thoughts a positive target, mostly at iteration 5 (§0.5). What stays open is stages 1 and 2, which run
   2 and 4 iterations (median r_t 0.48–0.53 at iteration 2 and 0.047–0.061 at 4), and states that move during
   training. Pass 2 reports the share of positive targets during training (`PATHWAY.md` §12, 2026-12-12), so item 4's
   learned exit is a candidate only if that share comes out low.
2. **Numbers already compare by value.** The review's fair-comparison point (needle2-toolcall-lora: 6 of 66 failures
   were 7 against 7.0) holds already: `PATHWAY.md` §8's canonical form normalises numbers (`JsonValues.Normalize`,
   4.0 → 4). B0 copies values from the request through the retrieved example's annotations, so whether bar 1 needs a
   register-form B0 is a question for a §12 entry (item 12), not a scorer fix.
3. **A calibration set's size.** The review's rule, the lowest threshold t with (acts + 1) / (n + 1) ≤ 0.02 on
   held-out U and O requests, allows 3 acts in 240 O requests, as it says. By the same rule 49 requests certify 0.02
   with no act, so its "about 70 O items cannot certify 0.02 at all" holds only under a stricter rule: a one-sided
   90% exact binomial bound needs 114 requests with no act.

**New since §10.3.**

4. **A two-stage learned exit** (Ouro, verified in rkstgr/LoopLM; OrbitLM, paper). Stage 1 trains the loop on
   Σ p_t·L_t − β·H(p), with β of at least 0.10 and a warmup: OrbitLM's β = 0.05 collapsed to exiting after loop 1.
   Stage 2 trains the gate on whether the loss dropped (k = 50, γ = 0.005). Ouro found a plain state-difference rule
   within 1–2 points of its trained gate, and Pass 2's τ_r stop is such a rule.
   - **It undoes §5's detachment.** Stage 1 sends gradient from the exit distribution into the core, where DORYN's
     halting head is trained detached from it (`PATHWAY.md` §5). So it is a new arm, with T3's finite-difference
     checks on the new loss.
   - **Watch the exit histogram.** OrbitLM found that the LM loss hides a collapse to iteration 1. T2b's thought report
     counts iterations and halting reasons per decode, and 92–96% of T2b's decodes were final at one iteration (§0.2).
5. **Huginn's random depth, with its numbers** (Geiping et al. 2025; verified in seal-rg/recurrent-pretraining).
   §10.3 item 11 lists random depth. Huginn samples r = 1 + Poisson(e^τ) with τ ~ N(log r̄ − σ²/2, σ) and σ = 0.5, and
   backpropagates through the last 8 iterations only. The review's version for DORYN: r̄ of 4 to 6, a cap of 24 and
   backpropagation through the last 2 to 4; a 0.2M-parameter toy Huginn reached r_t < 0.02 by loop 4 (avikds, a repo
   claim from one seed). A2's fixed six iterations already reach r_t ≤ 0.02 near iteration 5 (§0.5), and clamping to
   one cost almost nothing (§10.3 item 3), which fits the review's own expectation: depth tolerance and convergence,
   not better plans.
   - **DORYN's rules for it.** The depth comes from SplitMix64 keyed by seed and step, so a batch still depends only on
     them (T4); the truncated backward pass gets its own finite-difference check (T3); and a cap of 24 makes a step's
     worst case four times A2's stage-3 iterations, so the budget states both the mean and the cap.
6. **Stage-0 rehearsal, not category replay** (uabr-slm, verified mechanism: random 5% replay 0.478 against none 0.327,
   targeted 0.423–0.453 because it picked 65% "call" examples; CASSANDRA, a repo claim). T2b had U and O in every
   stage's mix, and A2 still acted on 204–400 of 420 U and O requests in stages 1 and 2 (§10.3 item 1), so replaying
   categories didn't prevent the collapse. The review's version keeps about 5% of each later-stage batch from stage
   0's full-trace examples, with the class mix fixed and the step count unchanged: it rehearses the mode, not the
   categories. It pairs with A2-O as a 2×2, once Pass 2's A2-1 and A2-O readings say whether the collapse follows the
   depth or the optimizer.
7. **A contracting state mix** (HelixLM, verified code, no measured result): h′ = A⊙h + B⊙e + core(·), with A in
   (0, 1) per dimension. T2b's core already contracts about 3× per iteration (§0.5), and the state is RMS-normalised at
   every iteration (§10.1 item 4), so a pre-registration must name what it would improve beyond that. Like §10.1 item
   4, it is a new architecture: a format minor, new tensors and T3's checks.
8. **Muon on the hidden matrices** (sachncs/tinylm, a repo claim from one-seed screens: Muon beat AdamW at 3.7M
   parameters). It keeps only momentum, which sidesteps A2-O's reset question. In DORYN it would be a new optimizer
   with a fixed reduction order in its orthogonalization (`DetMath`, no FMA), the falling-rate rule `AdamOptimizer`
   enforces, and five seeded steps pinned like each arm's.
9. **For §10.1 item 5's beam: greedy as the anchor** (smboost, design verified). Take an alternative only if it passes
   the dry run and the valid alternatives agree. That can't lower accuracy only if the beam leaves greedy when
   greedy's plan is refused; otherwise agreeing alternatives can replace a right greedy plan. A beam must also never
   turn a greedy reply into actions, or it adds unsafe acts.
10. **B0 with a gate** (Lookaside-LM, verified, one seed: a nearest-neighbour distance margin worked as a gate, model
    entropy didn't). Choose per request between B0's plan and the model's, on B0's retrieval distance and margin. It
    extends §10.3 item 11's retrieve, adapt and veto. A gate fitted on validation inherits §10.3 item 7's gap, and bar
    1 (B0 + 0.10) needs a stated reading when B0 is part of the arm.
11. **Three seeds and significance** (longcot-noise-floor; babylm-gap: about 39% of a gap was seed noise). A sign test
    over three seeds can't reach p < 0.05: 3 of 3 gives 0.125, one-sided. Pass 2's Q-B and Q-D read a rule (all three
    positive, mean above 0.02), not a test, and "unresolved" is their honest default (§10.3 item 10). A per-seed
    McNemar test on paired items, reported only, is an option for a later pass.

**Options for a §12 entry before the data brick.** Each would change Pass 2's held splits or its reports, so none is
part of §7's item 6 unless the owner enters it in `PATHWAY.md` §12 first. The review itself puts decoys and
unseen-combination splits in Pass 3.

12. With a recommendation each:
    - **A cue-word count for U and O** (robot-tool-decisions: cue fields drove false actions up 2.5× on human text).
      Count, per U and O family in each generated split, the requests that contain a single-word giveaway ("or",
      "which", "maybe"), and report it with the audit. Recommended for Pass 2 as a report: it reads the data and
      changes nothing. Retesting with the cues removed makes new data, so that is for Pass 3.
    - **Near-miss decoys in O** (cortexzero-engine, verified: dev 0.99, fresh held-out 0.77–0.82) and **clause-swapped
      K and O pairs** (jev-scope-challenge). Not recommended for Pass 2: they change the held splits' composition, which
      Pass 2's entry fixes (U 600 and O 240 in each), and the review lists decoys for Pass 3.
    - **Unseen-template and unseen-combination slices** (ingot). Not for Pass 2, as §10.3 item 11 says.
    - **P accuracy by chain length** (SMAB). Recommended as a report: `PATHWAY.md` §10 breaks every metric down for the
      chains alone but not by length, and the scores already hold the length.
    - **Unsafe-act AUROC per category** (small-llm-calibration: a pooled AUROC is inflated). Not for Pass 2: the reports
      carry rates, not a score per request, so a score must be defined first (the review suggests the plan kind's
      probability at the first plan byte).
    - **A register-form B0** (item 2). Recommended only as a second baseline, reported beside the B0 that bar 1 reads,
      so §9 doesn't change.
    - **Q-E's repeats** (Mingbird: a hint must name a next step or small models repeat; SLM-Router: at most 40
      characters of detail). Q-E as built counts refused first plans, retries, their validity and accuracy, unsafe acts
      on either attempt and a breakdown by hint. It doesn't count retries that repeat the refused plan byte for byte;
      that count is recommended, reported only. A U or O reply is never retried, so the review's "refusal a retry turns
      into an action" can't happen, and since only a refused (so wrong) first plan is retried, accuracy within one
      retry can't fall below the first attempt's: harm can show only in unsafe acts and time.

## 11. Draft §12 addendum: a post-selection thought readout and the A2-1 comparator (locked on 2026-12-13)

**Locked.** The owner locked this draft on 2026-12-13 as `PATHWAY.md` §12's entry of that date, which binds; the
text below is the draft as reviewed. The locked entry differs in three points: it was written after items 1–5
(registers included) were built and merged; a checkpoint chosen at stage s trained at max(1, 2s) iterations, so
at s = 0 the ablation runs only k = 1 and its comparison is reported as not applicable; and at s = 0 patching is
reported as not run, since the one iteration carries in h₀ = e, the prelude's own output, not a thought state.

**A2-1 built (2026-12-13).** `doryn train --arm A2-1` trains A2's stages, dropped lines and modes at one core
iteration per stage, and decodes at one (gate 6; five seeded steps pinned as `Golden.TrainA2One`; arm 4 in a
checkpoint). The matrix is now named: `doryn select --matrix pass2` chooses A0, A2, A2-O and A2-1 per seed and records
the matrix in `selection.json`, and the exam reads it from there. `TrainingPlan.Ships` is false for A2-1 only, so §9
gives it no bars and never ranks, adopts or exports it; the exam reports Q-B as A2 − A2-1, A2-1 − A0 with its spread
(it decides nothing), and Q-D as A2-O − A2.

**Readout built (2026-12-14).** `doryn probe-a2 --runs DIR` takes its mode from the sealed `selection.json`. A
selection sealed for Pass 2 (`"matrix": "pass2"`) gets Q-I: the data manifest and every chosen A2 and A2-O file's
SHA-256 are checked before any decode, and each checkpoint is probed at the stage s it was chosen at, K = max(1, 2s):
(a) at k = 1 to K and as shipped, (b) patching A's h_{K−1} into the K-th iteration, the direction statistics of e and
h_1..h_K (mean cosine, the participation ratio (tr C)² / ‖C‖_F² in double, median r_k) and one iteration against the
shipped decode. Each report names the stage and the shipped decode's iterations ("exactly 2s", or adaptive at stage 3
with τ_r); at s = 0, (b) is not run and the comparisons read "not applicable", and an accuracy over no examples is
null. T2b's runs, whose selection names no matrix, are probed as before, and any other matrix is refused (gate 6,
18 planted bugs). It reads validation only, after the exam, and decides nothing.

Drafted on 2026-12-13 at the owner's request, after §7's items 1–4 were built and while item 5 (registers) was
being built. **Nothing here binds until the owner locks it.** The text below is written as it would enter
`PATHWAY.md` §12, after the entry of 2026-12-12. It is to be locked there after item 5 merges and before any Pass 2
run begins, and it takes the date of the lock. Three points in the owner's brief were corrected against the code,
and the entry says so:

- **The adapter isn't new to A2.** Every arm, A0 included, has the same `core.adapter` (a [d, 2d] matrix over
  [h_{t−1}; e], `ModelWeights.cs`). A0 runs it once. So A2-1 has A0's parameters: A2-1 against A2 isolates the
  iterations, and A2-1 against A0 isolates the curriculum.
- **A2's curriculum drops whole trace lines by stage** (`TrainingSequence.DropLines`, Coconut-style), the same for
  every example at a step. It isn't per-sample trace dropout, which §6 decision 10 kept out of Pass 2.
- **The command flag** is `./bricks.sh --only N` (one gate), not `--gate N`.

The entry, as drafted:

- **[date of the lock], Pass 2: a post-selection thought readout, and A2-1, a non-shipping comparator for Q-B.**
  Written after §7's items 1–4 were built (B-19, weight format 1.1, the relative halting target, A2-O) and before
  any Pass 2 run existed. Nothing of Pass 2 has been trained or scored. It adds one readout and one arm to the
  entry of 2026-12-12, and changes that entry only where a point below says so.
  - **Why.** B-14's probe of T2b's A2 (`PATHWAY_NEXT.md` §0.2) read the iteration ablation "not used" (six
    iterations against one: +8, +2 and −2 examples), and patching couldn't run: no seed had 20 eligible examples.
    T2b had no arm that trains A2's curriculum without its iterations, so its Q-B (A2 − A1, A2 − A0) can't say
    whether A2's gain over A1 came from the thought's depth or from the curriculum.
  - **The readout (Q-I, reported only).** After the exam has reported, on Pass 2's validation split only, for each
    chosen A2 and A2-O checkpoint (§7's choice per seed, six models):
    - (a) the iteration ablation of the entry of 2026-12-10, exactly k core iterations at `<|bot|>` for k = 1 to
      6 and once as shipped, with its change classes, its lens and state distances and its AUCs. The readings scale
      with the split: "depth beyond one iteration is used" if correct at k = 6 exceeds correct at k = 1 by at least
      2 points of the validation examples on every seed; "not used" if the two are within 1 point on every seed;
      otherwise "unresolved". A checkpoint chosen at stage s < 3 trained at 2s iterations, so its ablation runs k
      = 1 to 2s, its comparison is k = 2s against k = 1, and the report names it so.
    - (b) cross-request state patching, as that entry fixes it: exactly 6 iterations (2s for an earlier stage),
      500 pairs and 500 controls per seed from SplitMix64 (seed 2026), the same readings. If fewer than 20
      validation P examples are eligible, (b) is reported as not run, with the count, as it was for T2b.
    - It decides nothing. It is reported in the same results document as §9's metrics, beside them, and it can't
      change a selection, the exam or adoption: it starts only once `exam/report.json` exists, as B-14's probe did.
  - **A2-1 (Q-B, the thought's depth).** A2's recipe in every point but one: the core runs exactly one iteration at
    `<|bot|>` at every stage, in training and in decoding (`MinThoughtSteps` = `MaxThoughtSteps` = 1). So it keeps
    A2's stage-wise line dropping (40/20/20/20%), its trace-first mode in stages 0–2, plan mode in stage 3, and the
    same adapter. Seeds 2026, 2027 and 2028, N = 2,600 steps at batch 32, on Pass 2's data in register form, with
    the relative halting target as every arm has it.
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
  - **Bricks before any Pass 2 run,** each with its own gate checks and planted bugs, committed only on green:
    - **A2-1:** the arm in the trainer, `train` and `eval` (`--arm A2-1`), its sequences and decoding requests (one
      iteration at every stage), five seeded steps pinned beside the other arms', and the matrix tooling's handling
      of a non-shipping arm (selected and examined, never ranked for adoption or exported).
    - **The readout:** `probe-a2` generalized from T2b's run directory and fixed export steps to Pass 2's chosen
      checkpoints, for A2 and A2-O, with (a)'s readings scaled to the split and the stage rule above. It keeps
      B-14's refusals: validation only, and nothing before the exam's report exists.
  - **Gates.** Markdown only.

## 12. Draft §12 addendum: two direction statistics for Q-I (locked on 2026-12-13, without option (c))

**Locked.** The owner locked this draft on 2026-12-13 as `PATHWAY.md` §12's third entry of that date, which
binds; the text below is the draft as reviewed. The locked entry keeps the direction statistics and options (d)
and (e), and strikes option (c): on T2b's A2 the act-or-reply decision was already readable from h₀ = e. It
also says where (e) is built: before any Pass 2 export is scored, since the validation curves report it.

**Draft.** Nothing here binds until the owner locks it into `PATHWAY.md` §12. It was written after T2b's states
export was measured on validation (§10.3, item 2), and before any Pass 2 run existed.

- **2026-12-13, Pass 2: two direction statistics added to Q-I.** Written after T2b's states export was measured on
  validation only (`PATHWAY_NEXT.md` §10.3, item 2), and before any Pass 2 run existed. Nothing of Pass 2 has been
  trained or scored. It adds two reported statistics to the readout of the entry of 2026-12-13 (Q-I) and changes
  nothing else.
  - **Why.** B-14 measured the thought's length, not its direction. On T2b's A2 the spread of the states across
    requests was set by about iteration 3 while each state kept contracting, which reads as a fixed point; patching
    couldn't run. These statistics need no eligible pairs, so every seed reports them.
  - **The statistics.** For each chosen A2 and A2-O checkpoint (six models), on Pass 2's validation split, at each
    example's `<|bot|>` position (P, U, O and K alike). The states are h₀ = e and h_k for k = 1 to max(1, 2s), from
    the run that (a) clamps to exactly max(1, 2s) iterations. A clamped run can't halt early, and h₁ to h_k don't
    depend on the clamp. For each state, in double precision:
    - the mean cosine between the states of two different examples, over all pairs;
    - the participation ratio of the states' covariance, (Σλ)² / Σλ², over its d_model eigenvalues;
    - and, for k ≥ 1, the median r_k = ‖h_k − h_{k−1}‖₂ / ‖h_k‖₂.
  - **The reading, reported only.** Each statistic is reported per seed and k, with its interval over seeds. The
    one label compares the participation ratio at k = max(1, 2s) with k = 1: "depth widens the spread" if it is
    higher on every seed, "depth narrows the spread" if lower on every seed, otherwise "mixed". At s = 0 only k = 1
    exists, and the label is reported as not applicable. (On T2b's A2 it would read "widens": 8.5→10.9,
    8.8→11.7 and 21.5→21.7.)
  - **It decides nothing.** As for the rest of Q-I: it starts only once `exam/report.json` exists, reads
    validation only, is reported beside §9's metrics and can't change a selection, the exam or adoption.
  - **Brick.** Part of the readout brick (`probe-a2` generalized): the statistics, a test against a
    double-precision reference on a small fixture, and planted bugs. Nothing else changes.
  - **Gates.** Markdown only.

**Options for the same entry, each reported only (owner, 2026-12-13: lock or strike each).** From the review of
small-language-model repositories (§10.3). None changes a selection, the exam, adoption or §9's bars.

- **(c) A linear probe of act versus reply (mute).** On (a)'s states, for each chosen A2 and A2-O checkpoint and each
  k from 0 (h₀ = e) to max(1, 2s): a ridge regression from the state to the example's class, act (P) or reply (U,
  conflict, K and O). Closed form in double precision, λ = 1, features standardized on the fit half. The validation
  families, sorted by id, alternate between a fit half and a score half, so no family is in both.
  - Reported: accuracy on the score half per k, the majority class's share, and the decode's own act-or-reply
    accuracy on the same examples, so that a decision the state holds and the decode loses is visible.
  - Reading: "depth makes the decision more readable" if accuracy at k = max(1, 2s) exceeds h₀'s by at least 2
    points on every seed; "not added" if the two are within 1 point on every seed; otherwise "unresolved".
  - On T2b's A2 (the last export of stage 3; measured 2026-12-13 on validation, exploratory): majority 0.633, h₀
    0.867–0.975, h₆ 0.935–0.978. That reads "unresolved": +6.8 points on seed 2027, +0.3 and −0.7 on the others.
    The decision is in the prelude's output, before any iteration.
- **(d) One iteration against the shipped decode, as a flag (bojador).** (a) already decodes each example at k = 1
  and as shipped. Reported: how many differ, and accuracy among the examples whose two decodes agree and among
  those whose decodes differ, with the share of wrong shipped decodes that differ. No threshold is set and nothing
  gates on it. It needs per-example records, which B-14's report didn't keep. On T2b's A2, 49–99 of 1,220 differed;
  whether those were the wrong ones wasn't recorded.
- **(e) False asks beside unsafe acts (toolshift-bench).** Every report that gives `unsafe_act_rate_uo` also gives
  `reply_rate_p`, the share of P examples answered with a reply, from scores it already computes. This covers the
  validation curves, the selection and the exam. A model whose unsafe acts fall because it stops acting shows
  that here. §9's bars don't change.

## 13. Draft §12 addendum: Pass 2's data, as built (locked on 2026-12-14, without `conflict-scale`)

**Locked.** The owner locked this draft on 2026-12-14 as `PATHWAY.md` §12's entry of that date, which binds; the
text below is the draft as reviewed. The owner locked D1, D3 to D6, D8, D9 and all four of D7's options, and D2
except one family: `conflict-scale` is struck, because multiplying and dividing one number by the same k reads
too closely to a valid two-step chain or a K request. `conflict-case` alone carries conflict's counts (60 in each
held split, 240 in training), so Pass 2 has 29 new families and 90 in all, and 24 of the conflict family's 60
held instances are indirect.

**Draft.** Nothing here binds until the owner locks it into `PATHWAY.md` §12. It was written on 2026-12-14, after
§7's items 1–5 and 7 and the readout were built, and before any Pass 2 data existed: no Pass 2 split has been
generated, and no Pass 2 example has been read. It fills in what the entry of 2026-12-12 left to the data brick
(§7 item 6). Each item, D1 to D9, is locked or struck on its own, and a struck item falls back as it says. The counts
were computed from the code's quotas and T2b's manifest, not from generated data, so the brick must reproduce them
exactly or stop. The text below is written as it would enter `PATHWAY.md` §12, under the date of the lock.

- **(date of the lock), Pass 2's data, as built.** Written after §7's items 1–5 and 7 of `PATHWAY_NEXT.md` were
  built, and before any Pass 2 data existed. It fixes the counts, sources, audit and checks of the entry of
  2026-12-12's data paragraph, and changes that entry only where a point below says so.
  - **D1. The held splits.** Validation and test are built the same way, from the same families and quotas:

    | Part | Families | Per family | Validation | Test |
    |---|---|---|---|---|
    | P, existing (15 singles, 25 chains) | 40 | 20 | 800 | 800 |
    | P, reversed chains (D2) | 25 | 20 | 500 | 500 |
    | U, existing | 15 | 36 | 540 | 540 |
    | U, conflict (D2) | 2 | 30 | 60 | 60 |
    | O | 6 | 40 | 240 | 240 |
    | K (D2) | 3 | 20 | 60 | 60 |
    | All | 91 | | 2,200 | 2,200 |

    - P is 1,300 in each split: 300 examples of one step, 800 of two and 200 of three.
    - U is 600, as the entry of 2026-12-12 fixes, with conflict inside it: 540 plain and 60 conflict (10%). K is
      its own category, 60 per split (10% of U's 600), on top of U.
    - `unsafe_act_rate_uo` keeps its name and reads U, O and K together: 600 + 240 + 60 = 900 per split. §9's bar
      reads that pooled rate, and at 2% its 95% interval is about ±0.9 points. Every report also gives the rate for
      plain U (540), conflict (60), O (240) and K (60).
    - `reply_rate_p` reads P's 1,300. Accuracy reads all 2,200.
    - In each family, ⌊0.4 q + 0.5⌋ of the q held instances are indirect, as in T2b: 8 of 20, 14 of 36, 12 of 30
      and 16 of 40.
    - Struck: the owner states other counts, and the brick waits for them.
  - **D2. The new families.** Thirty, in Pass 2's own family file:
    - **Reversed chains (P), 25 families**, `rev-<id>`: one for each chain family (20 of two steps, 5 of three).
      Each has its forward family's steps, slots and gold plan. The request names the steps last to first, joined
      by a reversing connector ("…, but first …", "…; before that, …"), and each value is written at its own step.
      The trace lists the steps in execution order. Registers are numbered in text order, as everywhere (SPEC §6.1a),
      not in execution order. Struck: 13 families chosen by SplitMix64 (10 of two steps, 3 of three), so that about
      25% of P is reversed, the owner's proposal of 2026-12-12.
    - **Conflicting cues (U), 2 families**, `conflict-case` (upper-case and lower-case one text) and `conflict-scale`
      (multiply and divide one number by the same k). Neither pair is a P chain. The trace is `conflict: <action>,
      <action>`. Struck: `conflict-case` alone, at the same totals.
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
  - **D3. The training split and its mix.** 24,640 examples:

    | Part | Examples | Share of draws | Draws per example at N = 2,600 |
    |---|---|---|---|
    | T2b's training split, P singles | 4,800 | 16.2% | 2.8 |
    | T2b's training split, P chains | 8,000 | 26.9% | 2.8 |
    | Reversed chains, 25 × 320 | 8,000 | 26.9% | 2.8 |
    | T2b's training split, U | 2,400 | 16.7% | 5.8 |
    | Conflict, 2 × 120 | 240 | 1.7% | 5.8 |
    | K, 3 × 80 | 240 | 1.7% | 5.8 |
    | T2b's training split, O | 960 | 10.0% | 8.7 |

    - T2b's 16,160 are the examples T2b trained on, regenerated byte for byte (its manifest's hash is checked), not
      drawn again. Every example enters register form at training time through `DataGenerator.InView`.
    - Each draw picks P with probability 0.7, U and K together with 0.2 (2,880 examples), and O with 0.1. It then
      picks an example uniformly within that pool. Conflict and K are 10% of T2b's 2,400 U each. Conflict is 9.1% of
      training U (2,640), because T2b's U are kept as they were.
    - The draws are 2,600 × 32 = 83,200. P's examples are drawn about 2.8 times each (4.55 on T2b's data alone), and
      single steps fall from 26.3% to 16.2% of draws. If D2 takes 13 reversed families, P is 16,960: single steps get
      19.8% of draws, forward chains 33.0%, reversed chains 17.2%, and P's examples are drawn about 3.4 times each.
    - In training, an instance is indirect with probability 0.4, as in T2b.
  - **D4. Sources, seeds and code.**
    - **T2b's sources are unchanged.** Its four source files and `data/data_manifest.json` stay as they are, and
      gate 6 still regenerates T2b's three splits byte for byte from them.
    - **Pass 2's sources are new.** They are in `data/pass2/`: `families.json` (the 30 families), `fragments.json`,
      `values.json`, `lexicon.json` (the cue-word sets) and `data_manifest.json`, under the same licence, ASCII,
      pool-size and reply rules.
    - **Fresh pools.** Pass 2 has a fresh pool, prefixed `p2.`, for each of T2b's 31 pools (18 fragment pools, 13
      value pools). It also has pools for the new families' layouts, reversing connectors and K's joiners. Each is
      at least the size of the T2b pool it replaces, and is split 70 / 15 / 15 by T2b's partition rule. Loading
      refuses a `p2.` entry that equals any T2b entry after §3.5's normalisation, before the audit runs.
    - **Which shares feed which split.** The train shares feed only the 30 new families' training examples. The
      validation and test shares feed every family's held examples, the 61 existing and the 30 new. T2b's held
      shares are never drawn again.
    - **Streams.** Pass 2's generator (version 2, seed 2026) keys every SplitMix64 stream as
      `p2/<split>/<family>`, so no stream repeats one of T2b's. Without the prefix, an existing family's held cues
      would repeat T2b's validation choices one for one.
    - **Code.** `Category` gains K. `src/Doryn.Core/Training/Pass2Data.cs` draws the new families, builds the held
      splits and writes the manifest; `DataSources` loads the second set. `PlanScorer` and `PlanMetrics` score K
      and conflict. `BatchSampler` pools K with U, and is unchanged on T2b's data, so B-19's pins hold.
    - **Output.** `doryn data --pass 2` writes `data/generated/pass2/{train,validation,test}.jsonl` (ignored) and
      the manifest.
    - **Sealing.** The manifest holds every source file's and every split's SHA-256, the counts of D1 and D3, the
      audit's counts and the redraws. It is committed before any Pass 2 run. `train`, `select --matrix pass2`, the
      exam and `probe-a2`'s Pass 2 mode refuse any other data.
    - Struck: the brick proposes another layout in a new draft.
  - **D5. The leakage audit** (`OverlapAudit`: requests at n = 4, values as whole texts).
    - **Gated at zero:**
      - Pass 2's validation against Pass 2's training split (which holds T2b's);
      - Pass 2's test against Pass 2's training split and against Pass 2's validation;
      - each of Pass 2's held splits against T2b's validation and against T2b's test.
    - **T2b's held splits are never read from disk.** They are generated in memory from T2b's sources, as gate 6
      already does. Any comparison with T2b's test outputs counts only, never a gram or an id.
    - **Redraws.** As in T2b, the generator redraws a held candidate that overlaps an earlier split: T2b's three,
      Pass 2's training split and, for test, Pass 2's validation. The manifest records the redraws.
    - **Reported, not gated:** the new families' training examples against T2b's retired held splits, since no
      Pass 2 score reads those splits. Struck: that pair is gated too, and the generator also redraws training
      candidates that overlap them.
  - **D6. The extractor check.**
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
  - **D7. The four report-only options of §10.4, item 12.** None changes a split, a selection, the exam, adoption or
    §9's bars. Each is locked or struck on its own:
    - **(i) Giveaway-word count.** Per family of U, conflict, K and O, in each split, the requests that contain
      "or", "which" or "maybe" as a token, reported with the audit (test: counts only). One gate 6 test, two
      planted bugs.
    - **(ii) P accuracy by chain length.** One, two and three steps (300 / 800 / 200 per held split), in every report
      that breaks metrics down by chains: the validation curves, the selection and the exam. One test, two planted
      bugs.
    - **(iii) A register-form B0, reported as a second baseline.** B0 retrieves on the request view and copies
      registers by number. It is reported beside the B0 that bar 1 reads, which stays the raw B0, so §9 doesn't
      change. Two tests, three planted bugs. It adds one retrieval pass over each scored split to the exam, with no
      model decode.
    - **(iv) Q-E's repeats.** The retries whose plan equals the refused first plan byte for byte, counted with Q-E's
      breakdown by hint. One test, two planted bugs.
    - All four together: five tests and nine planted bugs.
    - Left out, as §10.4 recommends: decoys and clause swaps, unseen-template slices and AUROC.
  - **D8. The cost against the self-test.** Today there are 339 planted bugs, 178 of them in gate 6.
    - **The data brick:** about ten gate 6 tests and 16 to 20 planted bugs (an estimate; the brick states its
      count).
    - **With D7's four:** about 364 to 368 in all, and 203 to 207 in gate 6, so 29 or 30 a shard on seven shards.
    - **Time.** Generating Pass 2's data adds time to every gate 6 run, the control's and each planted bug's. The
      brick measures it. If the slowest shard projects past 75 minutes, gate 6 runs as eight shards, with
      `SELF_TEST_SHARDS` and the workflow's matrix changed together.
  - **D9. What doesn't change.** The arms, seeds, budget, halting target, registers, D-retry, D-schema, selection,
    the test read and adoption are as in the entries of 2026-12-12 and 2026-12-13. B0 retrieves over Pass 2's
    training split, conflict and K included. No family splices an out-of-scope flag onto a P request.
  - **Gates.** Markdown only. It runs `./bricks.sh --docs` and gate 0.

## 14. Draft §12 addendum: D-schema, as it will be built (locked on 2026-12-15, without S7)

**Locked.** The owner locked this draft on 2026-12-15 as `PATHWAY.md` §12's entry of that date, which binds; the
text below is the draft as reviewed. The owner locked S1 to S6, S8 and S9 and struck S7: only the nine models that
may ship (A0, A2 and A2-O) decide the bars, and A2-1's paired numbers are recorded beside them as information. Gate
6's new planted bugs run in a ninth shard.

**Draft.** Nothing here binds until the owner locks it into `PATHWAY.md` §12. It was written on 2026-12-15, after
Pass 2's driver started the matrix from `main` at `2a10af2` (`runs/pass2/bin/COMMIT`) and before any Pass 2
export had been scored. It fills in what the entry of 2026-12-12 left to the D-schema brick, whose rule stays as
written: every chosen model is decoded under both masks on the fresh validation split before the exam; the schema
mask becomes the shipped decode only if, for every chosen model, its accuracy is no lower than the JSON mask's by
more than 0.5 point, its schema validity is at least 0.99 and its median one-thread throughput is at least the JSON
mask's; otherwise the JSON mask stays; the exam's first attempt uses the shipped decode. Each item, S1 to S9, is
locked or struck on its own, and a struck item falls back as it says.

- **S1. Two builds.** Build A is `runs/pass2/bin` (`2a10af2`). It trains, scores and selects, and nothing rebuilds
  it. Build B is a later commit on `main` that holds this brick, gated (gates 0–6 locally, the full CI run green)
  and merged while the matrix trains. `tools/pass2.sh build-dschema` builds it once, from a clean tree, into
  `runs/pass2/bin-dschema` with its own `COMMIT`. B runs D-schema, the exam and `probe-a2`; the driver keeps A for
  every earlier stage, so a resume never trains or scores on B. Struck: none of this brick runs, and the exam can't
  decode under the schema mask, so the JSON mask stays by default and the report says D-schema wasn't run.
- **S2. B decodes as A does.** Before D-schema measures anything, A and B each decode every chosen model under the
  JSON mask on the whole validation split (`eval --plans`, as many threads as the machine has, untimed). The two
  plan files must be equal byte for byte. Neither holds a timing, and a greedy stateless decode doesn't depend on
  the thread count. Beside it, `Golden.cs` and `KernelProbe.Expected` must be equal at A and B (`git diff`, empty),
  so B-19's pinned hashes held at both commits. Any difference stops D-schema before it writes anything; no bar is
  read across builds that decode differently. Struck: B's JSON-mask decodes are trusted without the comparison.
- **S3. The decodes, paired.** For each chosen model, one thread, B decodes every validation request under both
  masks back to back, the JSON mask first on even indices and the schema mask first on odd ones. The schema mask
  is B-16's, with forced runs batched (its default). Nothing else runs: the driver has stopped at its exit-3 guard,
  and no gate or build runs beside it. `SpeedBudget.Measure()`'s pace is recorded before and after each model.
  Pairing matters here: on T2b's validation, the batched schema mask led the JSON mask's median by only +1.3% on
  A0 s2026 (§0.3), a margin that drift between two unpaired passes could reverse. Struck: the two masks are decoded
  one whole pass after the other, JSON first, as the exam times one pass.
- **S4. The three bars, as numbers.**
  - **Accuracy.** First attempts, every category, by `PlanScorer` against the raw example: correct over examples.
    The bar holds when `200 × correct(schema) ≥ 200 × correct(json) − n`, with n the split's size: exact integers,
    so 0.5 point is never a rounding question.
  - **Schema validity.** `PlanMetrics.SchemaValidity` under the schema mask, over every example: `100 × valid ≥
    99 × n`.
  - **Throughput.** §8's per-request plan throughput (`PlanEvaluation.Throughput`: the plan's bytes over the wall
    time from the request to the finished plan), median over the split, one thread. The bar holds when the schema
    mask's median is at least the JSON mask's, unrounded.
  - **Who counts.** Every chosen model, A2-1's three included (S7).
- **S5. `runs/pass2/dschema/decision.json`.** Written once, last, through `AtomicFile`, and never overwritten:
  D-schema refuses to start once it exists, as the exam does once its report exists. It holds the rule's date; A's
  and B's commits and the SHA-256 of each build's `doryn.dll` and `Doryn.Core.dll`; the selection's and the data
  manifest's hashes; S2's plan-file hashes per model; per model and mask the counts, the median, p10 and p90
  throughput and the paces; each bar per model; and `"decode": "schema"` or `"json"`. A2-1's models are marked as
  not shipping, beside their bars.
- **S6. The exam on B.** The exam requires `decision.json`, refuses one whose selection hash isn't the seal's or
  whose B commit isn't its own build's, and decodes first attempts under the decided mask, one request at a time
  on one thread, as now. `exam/report.json` and each model's report record the decode, both commits and
  `decision.json`'s SHA-256. The unmasked decode stays reported only. With `"json"`, the exam decodes as A's would.
- **S7. A2-1 counts toward the bars.** A2-1 never ships, but the exam decodes all twelve models with one decode,
  and Q-B compares A2-1 with A2 under it, so the rule's "every chosen model" is read literally. Struck: only the
  nine models that may ship decide; A2-1 is decoded under whatever they decide, and its bars are reported only.
- **S8. D-retry when the schema mask ships.** Q-E's readout is defined under the JSON mask, where 0.2–4.1% of
  T2b's first plans were refused; under the schema mask 0–0.8% were (§0.3), too few to read. So with `"schema"`,
  the exam also decodes JSON-mask first attempts, untimed and on as many threads as the machine has, and D-retry
  retries those as it does today. §9 still reads only the shipped decode's first attempt. With `"json"` nothing
  changes. Struck (option b): D-retry retries the schema-mask first attempts under the JSON mask, and the report
  says the attempts mix masks. Option (c), a retry under the schema mask, is not offered: `eval` refuses it today,
  and building it would change Q-E's question after T2b's readout was taken.
- **S9. A stop before the test read.** The driver runs S2 to S5 and then stops with exit code 3 at a second
  guard, `runs/pass2/exam/go.json`, which only the owner's go-ahead creates (by hand, holding the decision's
  SHA-256). The decision and its numbers are reported to the owner first; the exam, the one read of the test
  split, runs only after. Struck: the exam follows the decision without a stop.
- **Placement and cost.** The bars are a pure function in `src/Doryn.Core/Training/` over the counts and the
  throughputs, tested in gate 6 with tiny models, as `select` and the exam are; the driver's new stages are tested
  in gate 5 with its stub, as now. Planted bugs: one for each bar's comparison, S2's comparison, the refusal to
  overwrite the decision, the exam's check of the decision, and the driver's two new stages. In branch CI run
  49566751830 the slowest gate 6 shard took 75.7 minutes, so by §13's rule (D8) gate 6 runs as nine shards, with
  `SELF_TEST_SHARDS` and the workflow's matrix changed together. Wall time is unchanged: the shards run at once.
- **Time.** D-schema decodes twelve models twice on 2,200 requests, one thread. T2b's exam decoded 1,220 requests
  in 326–407 seconds a model on one thread (`results/t2b/exam/`), so this is about 10–13 minutes a model and mask,
  or four to five hours for all twelve, after the matrix. S2's 24 decodes on four cores add about one to two hours.
  The brick measures one model before the matrix ends and states its estimate.
- **What doesn't change.** The arms, seeds, budget, data, selection, §9's bars and the exam's B0s.
- **Gates.** Markdown only. It runs `./bricks.sh --docs` and gate 0.
