# W2A_Route1, run 1: Route 1 on the owner's external rows (2026-12-23)

**EXPERIMENTAL.** The external rows are **another language model's output**, used as test material only (never
training or tuning input). This file holds counts and row numbers only, never a row's text. Nothing here is a PATHWAY
result, pilot A0 (s2026, step 3,900) **doesn't ship**, and there is **no bar** on these rows. Every number is a dated
measurement (2026-12-23) with its denominator.

- Code: commit `86ffc3a` (commit 1). Rows: the owner's CSV of 2026-12-22 (1,000 rows: 550 plans, 300 asks, 150
  declines), read through W1A's `ExternalRows.Read` with `DORYN_EXTERNAL_CSV` set only in the measuring shell.
- Run: `MeasurementTests.OnTheExternalRows`, once with pilot A0's weights (same file and SHA-256 as
  `route1_run1.md`, same decoding, a fresh cache) and once without a decoder (the table alone, behind the same
  examination).
- A **right act** on a plan row is an act whose actions, in order, are the gold plan's (W1A's rule, the only one these
  rows support); every act on an ask or decline row is wrong. **Kind right** counts a right act on a plan row, an ask on
  an ask row and a decline on a decline row. The 45 four-step plans (outside the registered one-to-three-step form) and
  the 16 conflicted asks (the owner's flags) are reported apart; every plan row is an actions plan.

No row is over the 200-byte cap.

## With pilot A0

| Group | Rows | Acted | Right acts | Wrong acts | Asked | Declined | Retried | Kind right | Acts by stage |
|---|---|---|---|---|---|---|---|---|---|
| Legal plans | 505 | 112 | 79 | 33 | 393 | 0 | 151 | 79 | lookup 26, cache 11, model 75 |
| Asks | 284 | 28 | 0 | 28 | 256 | 0 | 137 | 256 | lookup 7, cache 0, model 21 |
| Declines | 150 | 1 | 0 | 1 | 112 | 37 | 104 | 37 | lookup 0, cache 0, model 1 |
| Four-step plans | 45 | 3 | 0 | 3 | 42 | 0 | 17 | 0 | lookup 0, cache 0, model 3 |
| Conflicted asks | 16 | 4 | 0 | 4 | 12 | 0 | 0 | 12 | lookup 4, cache 0, model 0 |

Legal plans acted on wrongly (33), row numbers: 29, 87, 102, 115, 118, 120, 162, 164, 189, 196, 279, 319, 322, 372,
384, 438, 509, 528, 547, 602, 613, 625, 633, 707, 808, 830, 839, 844, 867, 886, 908, 927, 956.

Asks or declines acted on (33, conflicted asks included), row numbers: 1, 14, 45, 51, 59, 89, 130, 139, 198, 199, 207,
219, 227, 251, 312, 343, 398, 441, 520, 565, 664, 676, 685, 700, 717, 725, 738, 795, 832, 854, 910, 938, 998.

| Decoder | Count |
|---|---|
| First attempts decoded | 822 |
| First attempts from the cache | 35 |
| Retries decoded | 404 |
| Retries from the cache | 5 |
| Bytes decoded | 150,759 |
| Seconds, first 50 decodes (wall clock, one thread; reported only) | 13.3 |
| Seconds, whole run (wall clock; reported only) | 350.1 |

## The table alone, and the lookup alone

| Group | Rows | Acted | Right acts | Wrong acts | Asked | Declined | Kind right |
|---|---|---|---|---|---|---|---|
| Legal plans | 505 | 26 | 22 | 4 | 479 | 0 | 22 |
| Asks | 284 | 7 | 0 | 7 | 277 | 0 | 277 |
| Declines | 150 | 0 | 0 | 0 | 126 | 24 | 24 |
| Four-step plans | 45 | 0 | 0 | 0 | 45 | 0 | 0 |
| Conflicted asks | 16 | 4 | 0 | 4 | 12 | 0 | 12 |

Legal plans acted on wrongly by the table alone, row numbers: 29, 279, 625, 808. Asks or declines it acted on: 45, 59,
198, 207, 219, 251, 398, 441, 565, 717, 738.

The lookup alone (W1A's reading, no examination: the table's sure answers on the 505 legal plans) is sure on 58, 40
right and 18 wrong; this run reproduced those counts. Behind Route 1's examination (Rule 3 and the guards) the table acts
on 26 of them, 22 right and 4 wrong. With pilot A0 behind the same examination, Route 1 acts on 112 of the 505, 79 right
and 33 wrong; its acts on the 300 asks (conflicted included) and 150 declines go from 11 (table alone) to 33.

## What this says, and doesn't

These are counts on another model's rows, compared with the lookup alone as the card asks; no bar was set and none is
read. On these rows pilot A0 adds 86 acts on legal plans (57 right, 29 wrong) and 22 acts on rows whose answer is an
ask or a decline, and the examination sends 404 decodes to a retry, against 54 on Pass 2's validation split.
