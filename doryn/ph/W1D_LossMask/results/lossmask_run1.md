# W1D_LossMask, run 1: how much of the loss the schema-forced mask drops (2026-12-23)

EXPERIMENTAL (`ph/README.md`). A dated measurement of Pass 2's **validation gold outputs**, not of any model: nothing
was trained, no model was decoded, and no accuracy is claimed. Pass 2's held-out split was not read.

- **Code.** Commit `b93e491` (branch `ph-w1d`), `LossMaskMeasurement.Of(PhData.Load(), [1, 0])`, run by
  `ValidationTests.TheBuilderAgreesWithTheDecodersGrammarOnEveryValidationByteAndNoMaskIsRefused` with
  `W1D_LOSSMASK_RESULTS` naming a scratch file outside the repository; the tables below are that file, verbatim. The
  test's bars, committed in `b93e491` before this run, held: every byte agrees with the decoder's replay, and no mask
  is refused.
- **Data.** Pass 2's validation split, 2,200 examples (P 1,300, U 600, O 240, K 60), generated in memory by `PhData`.
- **Sequences.** A0's (`TrainingPlan.Sequence(A0, 0, …)`: no trace), so Build scores every output byte and `<|eos|>`.
- **Forced.** The decoder's schema mask (`PlanGrammar` over `PlanSchema.AdHoc` of the default registry; the request's
  registers in view 1, none in view 0) allows exactly that byte, with 512 bytes (`PlanEvaluation.MaxJsonTokens`) less
  the bytes before it left. "Forced, no budget" is the same with an unlimited budget, B-16's definition.
- **Request view 1** is the view Pass 2's arms and the pilot trained in: `tools/pass2.sh` sets `VIEW=1` ("argument
  registers in every arm"), PATHWAY §12's Tier 4 entry says "request view 1", the pilot's driver passes
  `--request-view 1`, and the pilot A0 run's `summary.json` records `"request_view": 1`.

### Request view 1 (2026-12-23, Pass 2 validation, A0's sequences)

| Category | Outputs | Scored output bytes | Masked out | Share | Median per output | Forced, no budget | Agree with the decoder's replay | Integrity refusals | A0 scored positions: Build → mask |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|
| P | 1,300 | 269,845 | 239,413 | 88.7% | 90.9% | 239,413 (88.7%) | 269,845 of 269,845 bytes, 1,300 of 1,300 outputs | 0 | 271,145 → 31,732 (88.3% dropped) |
| U | 600 | 52,500 | 14,400 | 27.4% | 27.6% | 14,400 (27.4%) | 52,500 of 52,500 bytes, 600 of 600 outputs | 0 | 53,100 → 38,700 (27.1% dropped) |
| O | 240 | 26,680 | 5,760 | 21.6% | 21.6% | 5,760 (21.6%) | 26,680 of 26,680 bytes, 240 of 240 outputs | 0 | 26,920 → 21,160 (21.4% dropped) |
| K | 60 | 7,096 | 1,440 | 20.3% | 21.0% | 1,440 (20.3%) | 7,096 of 7,096 bytes, 60 of 60 outputs | 0 | 7,156 → 5,716 (20.1% dropped) |
| Total | 2,200 | 356,121 | 261,013 | 73.3% | 85.6% | 261,013 (73.3%) | 356,121 of 356,121 bytes, 2,200 of 2,200 outputs | 0 | 358,321 → 97,308 (72.8% dropped) |

### Request view 0 (2026-12-23, Pass 2 validation, A0's sequences)

| Category | Outputs | Scored output bytes | Masked out | Share | Median per output | Forced, no budget | Agree with the decoder's replay | Integrity refusals | A0 scored positions: Build → mask |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|
| P | 1,300 | 262,467 | 195,728 | 74.6% | 75.4% | 195,728 (74.6%) | 262,467 of 262,467 bytes, 1,300 of 1,300 outputs | 0 | 263,767 → 68,039 (74.2% dropped) |
| U | 600 | 52,500 | 14,400 | 27.4% | 27.6% | 14,400 (27.4%) | 52,500 of 52,500 bytes, 600 of 600 outputs | 0 | 53,100 → 38,700 (27.1% dropped) |
| O | 240 | 26,680 | 5,760 | 21.6% | 21.6% | 5,760 (21.6%) | 26,680 of 26,680 bytes, 240 of 240 outputs | 0 | 26,920 → 21,160 (21.4% dropped) |
| K | 60 | 7,096 | 1,440 | 20.3% | 21.0% | 1,440 (20.3%) | 7,096 of 7,096 bytes, 60 of 60 outputs | 0 | 7,156 → 5,716 (20.1% dropped) |
| Total | 2,200 | 348,743 | 217,328 | 62.3% | 67.2% | 217,328 (62.3%) | 348,743 of 348,743 bytes, 2,200 of 2,200 outputs | 0 | 350,943 → 133,615 (61.9% dropped) |

## What it shows

- **View 1.** The mask drops 261,013 of the 356,121 scored output bytes (73.3%): 239,413 of 269,845 in plans (88.7%,
  median 90.9% per plan). A0's scored positions fall from 358,321 to 97,308; a plan keeps 24.4 of its 208.6 on
  average, so under the per-sequence mean each remaining position of a plan weighs about 8.5 times what it weighs now.
- **View 0.** 217,328 of 348,743 (62.3%); plans 195,728 of 262,467 (74.6%). View 1 drops more of a plan because a
  register value, `"{{ inputs.argN }}"`, is forced after its two opening braces wherever only one register fits,
  while a literal value in view 0 is free byte by byte.
- **Replies.** In both views each U, O and K reply loses exactly its 24 skeleton bytes (U 600 × 24 = 14,400, O 240 ×
  24 = 5,760, K 60 × 24 = 1,440): `{"kind":"`, `eply"`, `,"text":`, the text's opening quote and the final `}`. Every
  byte of the text stays scored, K's fixed words and both filled slots included (a test checks this per output).
- **The budget** forces nothing beyond what the schema forces on its own: "Masked out" equals "Forced, no budget" in
  every row of both views.
- **Agreement and integrity.** The builder's forced bytes equal the decoder replay's on every byte (356,121 and
  348,743) of every output (2,200 and 2,200), and `LossMaskIntegrity` refuses no mask, in either view.

## Beside B-16 (other data, not compared)

B-16 measured 64.4% of the bytes forced (120,701 of 187,505) on T2b's 1,220 validation gold outputs, in view 0, with
no budget: 74.4% of action plans' bytes and 26.0% of replies' (`README.md` and B-16's row of
`DORYN_MINING_REPORT.md`: a Python mirror of the automaton, dated 2026-12-10; REPO_MAP and this brick's card date it
2026-12-12; `PlanGrammarTests` pins the count). On Pass 2's validation in view 0, the same definition gives 62.3% of
all output bytes, 74.6% of plans' and 25.0% of replies' (21,600 of 86,276).
The sets differ (Pass 2 adds K, reversed chains and the conflict family, and has its own pools), so the figures sit
side by side; neither checks the other.
