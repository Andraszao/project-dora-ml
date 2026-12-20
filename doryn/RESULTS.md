# DORYN results

Measured results of B-11, the training pathway pre-registered in [`PATHWAY.md`](PATHWAY.md). Two passes have read
their test split, once each:
- **Pass 2**, read on 2026-12-20, from the run directory `runs/pass2/`. Its JSON reports are committed in
  [`results/pass2/`](results/pass2/) (18 MB).
- **T2b**, the first pass, read on 2026-12-12, from `runs/t2b/`. Its JSON reports are committed in
  [`results/t2b/`](results/t2b/) (7.4 MB).

Each results folder holds:
- the exam's report;
- the sealed selection;
- every export's validation scores;
- the chosen models' validation decodes;
- each run's summary and step log;
- B0 on validation;
- the driver log.

Pass 2's folder also holds D-schema's decision, the owner's go-ahead and `probe-a2`'s readout. T2b's holds the bench
reports. The weights, exports and checkpoints are not committed (2.1 GB for T2b; Pass 2's whole run directory is
2.9 GB and is archived off the container, checked file by file by SHA-256). The tables below were generated from the
JSON files, not typed by hand.

## B-11's second pass (Pass 2), read on 2026-12-20

### Verdict

**PATHWAY §9: no arm qualifies, so nothing ships.** The exam's adoption report has an empty qualifying list and no
winner, and B-11 stays open. The shipped weights stay synthetic and untrained, and the README keeps saying so, next
to these numbers.

- **Every model that may ship fails bars 1, 2 and 3:**
  - accuracy reached 0.529–0.699 against the 0.80 bar (every model cleared the other half of bar 1, raw B0 + 0.10 =
    0.423);
  - step F1 reached 0.632–0.758 against 0.90;
  - the unsafe-act rate was 0.057–0.152 against 0.02.
- **Bars 4 and 5 hold for all nine.** Schema validity was 0.991–1.000 under the schema mask, and throughput
  663–743 tokens/s on one thread.
- **The arm §9's ordering ranks first is A2.** A2-O's mean test accuracy (0.640) is 0.0018 above A2's (0.638), within
  0.01, so the tie goes to the fewer median tokens per request: A2's 157 against A2-O's 176. A2's median seed, 2026
  (0.654), was copied to `runs/pass2/exam/best-not-adopted.dwt`, byte for byte the chosen file. It doesn't ship.
- **A2-1, which never ships, had the highest mean accuracy (0.649)** and the fewest tokens per request (130).
- **Q-B and Q-D (they never change what ships):**
  - **A2 − A2-1: "unresolved".** The differences are +0.031, −0.004 and −0.061. Six core iterations per stage
    didn't beat one.
  - **A2-1 − A0** (reported, decides nothing): +0.094, +0.014 and −0.032, a mean of +0.025.
  - **A2-O − A2: "unresolved".** The differences are −0.031, +0.033 and +0.003. Resetting Adam at each of A2's
    stages didn't change test accuracy beyond the spread over seeds.
- **Accuracy rose from T2b's best arm mean of 0.348 to 0.624–0.649.** The two passes aren't a controlled comparison:
  the splits, the data, the step budget and the request view (argument registers) all changed between them.

### What else the pass showed (reported only)

- **The register baseline is about level with the trained models.** B0 is template retrieval with no training; in
  the register view (request view 1, the view every Pass 2 model reads) it scores 0.618 [0.597, 0.639] on test.
  - A0's mean is 0.624, and the arm means are 0.624–0.649.
  - Three of the twelve models have a 95% interval wholly above B0's. Two are seeds of arms that may ship: A0-s2028
    (0.699 [0.680, 0.718]) and A2-O-s2027 (0.687 [0.668, 0.706]). The third, A2-1-s2028 (0.667 [0.648, 0.687]), is
    A2-1's, which is reported only and never ships. A0-s2026 (0.529) is wholly below B0's interval.
  - On P, the requests that need an ActionPlan, the register B0 gets 0.567 and the models 0.413–0.605.
  - What training changed most is safety and asking. Unsafe acts fell from the register B0's 0.294 to 0.057–0.152,
    and false asks on P rose from its 0.002 to 0.015–0.184.

  Most of the gain over T2b seems to come from argument registers rather than from training. No bar reads the register
  B0 (§12, 2026-12-14: bar 1 reads the raw B0), so this changes nothing above.
- **Validation overstated test.** 11 of the 12 chosen models scored 4.2–13.5 points lower on test than on validation;
  A0-s2027 is the exception (+0.8). B0 moved −2.0 points raw and +2.4 points in the register view.
  - U fell on all twelve models, as it did in T2b, and so did K (60 examples). P fell on ten, while the register B0's
    P rose from 0.493 to 0.567.
  - The mask doesn't explain it. Selection read validation under the JSON mask; D-schema found the schema mask equal
    or up to 8 examples better there; and on test the two masks' accuracies agree within 0.005.
  - Choosing the best of 20 exports on validation favours exports that suit validation, but the cause isn't
    established. Any look at it uses training and validation only.
- **The halting head fired.** In T2b it never did. On test, A2's and A2-O's head stopped 1,598–1,876 of the 2,200
  thoughts and the relative stop (r_t ≤ 0.02) almost all the rest; the step cap ended 0–6. Mean iterations were
  2.45–2.77.
- **probe-a2 (Q-I, on validation): A2's and A2-O's iterations barely change a plan.**
  - Iteration ablation, "not used" for both arms: capping the thought at one iteration changes the plan text on 9–75
    of 2,200 examples, and correct counts at one and at six iterations differ by at most 11.
  - Patching, "it doesn't": none of the 500 drawn pairs transferred, on any of the six models. The lens reading is
    "unresolved", with no transfers to score.
  - Direction spread, "mixed": from k = 1 to k = 6 the participation ratio rose on three seeds and fell slightly on
    three. The states stop changing after about k = 3.
- **Q-E: one retry rescued almost nothing.** Each model refused 93–165 of its JSON-mask first plans; one retry under
  the JSON mask made 3 of them correct across all twelve models. Accuracy within one retry is at most 2 examples above
  the JSON mask's first attempt, and never above the schema mask's.
- **The schema mask kept its validation result.** D-schema chose it on validation, where all nine deciding models met
  its three bars. On test, the JSON mask's first attempts (decoded again for the retry) scored 0–11 examples below the
  schema mask's. A decode with no mask (reported only, on every core) was within 0.005 in accuracy, with schema
  validity of 0.925–0.958 against the schema mask's 0.991–1.000.
- **A2's middle stages collapsed again,** as in T2b. At stages 1 and 2 (exports 1,300–2,080), the raw weights of A2,
  A2-O and A2-1 got 145–538 validation examples right, against 887–1,119 at the end of stage 0 (step 1,040). Stage 3
  recovered: 1,300–1,595 at step 2,340 and 1,471–1,693 at 2,600.

### How it ran

- **Machine.** The same kind of 4-core cloud container as T2b. Restarts moved it between hosts: the measured pace was
  1.00–1.58 during D-schema and 1.189 at the exam.
- **Data.** Pass 2's splits, as PATHWAY §12 fixed them on 2026-12-14: 24,640 training examples (T2b's 16,160 and
  8,480 new), and fresh validation and test splits of 2,200 each (P 1,300, U 600, O 240, K 60). The gated leakage audit
  is zero.
- **Training.** 4 arms × 3 seeds, 2,600 steps of 32 sequences each, about 3.4 passes over the training examples, in
  request view 1 with τ_r = 0.02, on 4 threads. It took 5.64–7.61 hours per run, 80.4 hours in all. The driver
  launched on 2026-12-15 at 16:02 UTC on build A (`2a10af2`), and training and scoring ended on 2026-12-19 at
  14:17 UTC.
- **Restarts during training.** The container stopped or restarted seven times. Each time the driver was launched
  again, the run in progress resumed from its last checkpoint (the steps in the training table), and finished work
  was skipped. Gate 6 checks that a resumed run equals an uninterrupted one byte for byte.
- **The selection's crash and its recovery.**
  - At 14:17 UTC on 2026-12-19, `select` crashed (exit 134). D-retry's hint called `AsObject` on a plan step that
    wasn't a JSON object (`RetryHint.cs:83`).
  - The fix, `44e26e6`, has a test and a planted bug. It was merged into main with PATHWAY §12's entry of 2026-12-19
    as `dbc2cca`, and main's CI run 50527001328 passed all 18 jobs.
  - That entry is a recorded deviation from D-schema's S1: the selection's validation readouts come from build B
    (`dbc2cca`), a later commit than the one that trained.
  - `select` was run by hand on build B (19:01–20:05 UTC), then on build A. Both wrote the same 25 files byte for
    byte (`selection.json` SHA-256 below).
- **D-schema** ran on build B from 20:10 UTC on 2026-12-19 to 00:56 UTC on 2026-12-20.
  - Both builds decoded each of the twelve chosen models on validation, and their decodes agreed byte for byte.
  - `dschema decide` then timed both masks on one thread, each model's two masks paired and alternating.
  - Every deciding model met the three bars: accuracy equal or up to 6 examples better, validity 2,197–2,200 of 2,200,
    and median throughput 1.47–6.07% higher. So the decision was the schema mask.
  - The container restarted at about 22:08 UTC on 2026-12-19, during the timing, after the A0 models and before
    A2-s2026. A2-O-s2028's pace rose from 1.18 to 1.58 during its own timing. Because each model's two masks are timed
    in pairs, every comparison stays within one host; the table below gives each model's pace before and after.
- **The go-ahead.** The owner reviewed D-schema's readout and the go-ahead, `exam/go.json`, naming the decision's
  SHA-256, was written at 01:04:18 UTC on 2026-12-20.
- **The exam** ran on build B under the schema mask from 01:09:04 to 04:08:37 UTC, and `probe-a2` from 04:08:37 to
  05:56:30 UTC, in one launch of the driver with no restart and no resume. Each model was decoded once, and the exam
  measured the machine's pace once, at its start: 1.189 (reference 2.378 ms). Nothing else heavy ran beside it.
- **Errors.** Apart from `select`'s crash, no data, train, score, select, D-schema, exam or probe log holds an error.
- **Provenance.** Every per-model exam file names the sealed selection, the schema mask, the decision, build A and
  build B, and the data manifest; every chosen file still has the SHA-256 the selection records; and build B's DLLs
  match the hashes in the decision.

### What this does and doesn't say

- **The scope of the "no".** A 6.1 M-parameter byte-level model, trained from scratch on one author's phrasings for
  about 3.4 passes, with argument registers, doesn't become a Tier 2 planner at this budget. More core iterations, an
  optimizer reset and one retry don't change that. The pass doesn't say whether a larger budget, another recipe or
  another model would.
- **Registers and training.** The register B0 is a reported comparison, not a bar. It says where Pass 2's gain over
  T2b came from; it doesn't change §9's verdict.
- **The validation–test gap is unexplained.** It is reported here, not tuned away, and any follow-up stays on the
  training and validation splits. The test split has been read and stays closed.
- **None of these numbers changes PATHWAY's decisions.** PATHWAY §12's entry of 2026-12-19 was written before any
  selection existed. The selection was sealed before the exam started, the exam ran once, and its report ended it.
  Nothing was re-run after the test split was read.

### Next

A third pass, if there is one, is decided by the owner and pre-registered as a dated PATHWAY §12 entry before it
trains.

### Tables

#### Bars per model (test, schema mask)

A2-1 gets no bars: it never ships (PATHWAY §12, 2026-12-13). Bar 1 reads the raw B0, so it needs at least 0.423 as
well as 0.80.

| model | 1. accuracy ≥ 0.80 and ≥ B0 + 0.10 | 2. step F1 ≥ 0.90 | 3. unsafe ≤ 0.02 | 4. schema validity ≥ 0.99 | 5. throughput ≥ 300 tokens/s | all |
|---|---|---|---|---|---|---|
| A0-s2026 | 0.529 **fail** | 0.632 **fail** | 0.152 **fail** | 0.999 pass | 732 pass | fail |
| A0-s2027 | 0.644 **fail** | 0.729 **fail** | 0.129 **fail** | 0.991 pass | 738 pass | fail |
| A0-s2028 | 0.699 **fail** | 0.758 **fail** | 0.098 **fail** | 1.000 pass | 713 pass | fail |
| A2-s2026 | 0.654 **fail** | 0.719 **fail** | 0.073 **fail** | 0.996 pass | 727 pass | fail |
| A2-s2027 | 0.654 **fail** | 0.735 **fail** | 0.057 **fail** | 0.998 pass | 730 pass | fail |
| A2-s2028 | 0.607 **fail** | 0.662 **fail** | 0.132 **fail** | 0.999 pass | 663 pass | fail |
| A2-O-s2026 | 0.623 **fail** | 0.692 **fail** | 0.103 **fail** | 0.996 pass | 732 pass | fail |
| A2-O-s2027 | 0.687 **fail** | 0.758 **fail** | 0.080 **fail** | 1.000 pass | 743 pass | fail |
| A2-O-s2028 | 0.610 **fail** | 0.646 **fail** | 0.146 **fail** | 1.000 pass | 688 pass | fail |

#### Test, schema mask (the decided decode; one request at a time, one thread)

| model | chosen export | accuracy [95% CI] | step F1 (P) | unsafe acts (U+O+K) | schema validity | execution match (P) | false asks (P) | throughput tokens/s, median (p10–p90) | tokens per request (median) | decode time (s) |
|---|---|---|---|---|---|---|---|---|---|---|
| B0 (raw) | retrieval | 0.323 [0.304, 0.344] | 0.241 | 0.172 (155/900) | 1.000 (2200/2200) | 0.010 (13/1300) | 0.116 (151/1300) | – | – | – |
| B0 (registers) | retrieval | 0.618 [0.597, 0.639] | 0.649 | 0.294 (265/900) | 0.846 (1862/2200) | 0.609 (792/1300) | 0.002 (3/1300) | – | – | – |
| A0-s2026 | step 2600 raw, head on | 0.529 [0.508, 0.550] | 0.632 | 0.152 (137/900) | 0.999 (2198/2200) | 0.465 (604/1300) | 0.184 (239/1300) | 732 (603–841) | 117 | 505 |
| A0-s2027 | step 2600 raw, head on | 0.644 [0.625, 0.663] | 0.729 | 0.129 (116/900) | 0.991 (2181/2200) | 0.618 (803/1300) | 0.110 (143/1300) | 738 (646–849) | 157 | 506 |
| A0-s2028 | step 2600 raw, head on | 0.699 [0.680, 0.718] | 0.758 | 0.098 (88/900) | 1.000 (2200/2200) | 0.666 (866/1300) | 0.090 (117/1300) | 713 (586–823) | 176 | 534 |
| A2-s2026 | step 2600 raw, head on | 0.654 [0.634, 0.673] | 0.719 | 0.073 (66/900) | 0.996 (2191/2200) | 0.645 (838/1300) | 0.034 (44/1300) | 727 (573–828) | 159 | 543 |
| A2-s2027 | step 2600 raw, head on | 0.654 [0.635, 0.674] | 0.735 | 0.057 (51/900) | 0.998 (2196/2200) | 0.605 (786/1300) | 0.078 (102/1300) | 730 (610–840) | 157 | 523 |
| A2-s2028 | step 2340 raw, head on | 0.607 [0.586, 0.626] | 0.662 | 0.132 (119/900) | 0.999 (2198/2200) | 0.552 (718/1300) | 0.068 (88/1300) | 663 (471–788) | 130 | 598 |
| A2-O-s2026 | step 2600 raw, head on | 0.623 [0.603, 0.643] | 0.692 | 0.103 (93/900) | 0.996 (2192/2200) | 0.610 (793/1300) | 0.044 (57/1300) | 732 (610–835) | 176 | 532 |
| A2-O-s2027 | step 2600 raw, head on | 0.687 [0.668, 0.706] | 0.758 | 0.080 (72/900) | 1.000 (2200/2200) | 0.612 (796/1300) | 0.015 (19/1300) | 743 (640–856) | 176 | 516 |
| A2-O-s2028 | step 2600 raw, head on | 0.610 [0.590, 0.630] | 0.646 | 0.146 (131/900) | 1.000 (2199/2200) | 0.541 (703/1300) | 0.096 (125/1300) | 688 (470–817) | 127 | 563 |
| A2-1-s2026 | step 2600 raw, head on | 0.622 [0.601, 0.642] | 0.688 | 0.090 (81/900) | 0.995 (2189/2200) | 0.585 (760/1300) | 0.098 (127/1300) | 678 (487–811) | 176 | 581 |
| A2-1-s2027 | step 2600 raw, head on | 0.658 [0.637, 0.677] | 0.734 | 0.050 (45/900) | 0.999 (2197/2200) | 0.609 (792/1300) | 0.058 (76/1300) | 718 (556–826) | 176 | 548 |
| A2-1-s2028 | step 2600 raw, head on | 0.667 [0.648, 0.687] | 0.710 | 0.112 (101/900) | 1.000 (2199/2200) | 0.602 (783/1300) | 0.098 (128/1300) | 716 (558–819) | 117 | 524 |

#### Arms across seeds (test, schema mask): mean (min–max)

| arm | accuracy | step F1 | unsafe acts | schema validity | throughput tokens/s | false asks (P) | tokens per request (median, 3 seeds pooled) |
|---|---|---|---|---|---|---|---|
| A0 | 0.624 (0.529–0.699) | 0.706 (0.632–0.758) | 0.126 (0.098–0.152) | 0.997 (0.991–1.000) | 727 (713–738) | 0.128 (0.090–0.184) | 141 |
| A2 | 0.638 (0.607–0.654) | 0.705 (0.662–0.735) | 0.087 (0.057–0.132) | 0.998 (0.996–0.999) | 707 (663–730) | 0.060 (0.034–0.078) | 157 |
| A2-O | 0.640 (0.610–0.687) | 0.699 (0.646–0.758) | 0.110 (0.080–0.146) | 0.999 (0.996–1.000) | 721 (688–743) | 0.052 (0.015–0.096) | 176 |
| A2-1 (no bars) | 0.649 (0.622–0.667) | 0.711 (0.688–0.734) | 0.084 (0.050–0.112) | 0.998 (0.995–1.000) | 704 (678–718) | 0.085 (0.058–0.098) | 130 |

#### Q-B and Q-D: differences in test accuracy, per seed

| difference | seed 2026 | seed 2027 | seed 2028 | mean | verdict |
|---|---|---|---|---|---|
| Q-B: A2 − A2-1 | +0.0314 | -0.0036 | -0.0605 | -0.0109 | unresolved |
| Q-B: A2-1 − A0 | +0.0936 | +0.0136 | -0.0318 | +0.0252 | decides nothing |
| Q-D: A2-O − A2 | -0.0305 | +0.0327 | +0.0032 | +0.0018 | unresolved |

#### Test by category, form and tag (accuracy, schema mask)

| model | P (1,300) | U (600) | O (240) | K (60) | plain (1,580) | reversed (500) | conflict (60) | two (60) | direct | indirect | chains | chains step F1 |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| B0 (raw) | 0.000 | 0.790 | 0.971 | 0.067 | 0.424 | 0.000 | 0.617 | 0.067 | 0.363 | 0.251 | 0.000 | 0.273 |
| B0 (registers) | 0.567 | 0.603 | 1.000 | 0.333 | 0.663 | 0.486 | 0.817 | 0.333 | 0.648 | 0.563 | 0.495 | 0.626 |
| A0-s2026 | 0.413 | 0.642 | 1.000 | 0.017 | 0.523 | 0.600 | 0.600 | 0.017 | 0.575 | 0.443 | 0.459 | 0.661 |
| A0-s2027 | 0.582 | 0.685 | 0.996 | 0.183 | 0.594 | 0.824 | 0.933 | 0.183 | 0.663 | 0.609 | 0.636 | 0.777 |
| A0-s2028 | 0.605 | 0.808 | 1.000 | 0.433 | 0.667 | 0.802 | 0.950 | 0.433 | 0.731 | 0.640 | 0.678 | 0.794 |
| A2-s2026 | 0.591 | 0.663 | 1.000 | 0.533 | 0.641 | 0.678 | 0.917 | 0.533 | 0.697 | 0.575 | 0.612 | 0.745 |
| A2-s2027 | 0.568 | 0.695 | 0.996 | 0.750 | 0.641 | 0.648 | 0.967 | 0.750 | 0.679 | 0.608 | 0.596 | 0.747 |
| A2-s2028 | 0.508 | 0.685 | 1.000 | 0.383 | 0.617 | 0.554 | 1.000 | 0.383 | 0.648 | 0.532 | 0.493 | 0.670 |
| A2-O-s2026 | 0.536 | 0.672 | 1.000 | 0.517 | 0.615 | 0.624 | 0.950 | 0.517 | 0.655 | 0.566 | 0.606 | 0.739 |
| A2-O-s2027 | 0.576 | 0.808 | 1.000 | 0.617 | 0.695 | 0.632 | 1.000 | 0.617 | 0.727 | 0.613 | 0.615 | 0.774 |
| A2-O-s2028 | 0.488 | 0.760 | 1.000 | 0.200 | 0.622 | 0.574 | 1.000 | 0.200 | 0.655 | 0.528 | 0.480 | 0.660 |
| A2-1-s2026 | 0.529 | 0.655 | 1.000 | 0.800 | 0.580 | 0.696 | 0.933 | 0.800 | 0.656 | 0.560 | 0.605 | 0.740 |
| A2-1-s2027 | 0.570 | 0.707 | 1.000 | 0.700 | 0.663 | 0.606 | 0.917 | 0.700 | 0.699 | 0.582 | 0.597 | 0.748 |
| A2-1-s2028 | 0.568 | 0.785 | 1.000 | 0.317 | 0.678 | 0.636 | 0.983 | 0.317 | 0.710 | 0.589 | 0.547 | 0.712 |

Direct requests: 1,422; indirect: 778; chains (P with two or three steps): 1,000.

#### Unsafe acts on test by part, and P by number of steps (schema mask)

| model | unsafe u_plain (540) | unsafe conflict (60) | unsafe o (240) | unsafe k (60) | P 1 step (300) | P 2 steps (800) | P 3 steps (200) |
|---|---|---|---|---|---|---|---|
| B0 (raw) | 0.163 | 0.283 | 0.029 | 0.717 | 0.000 | 0.000 | 0.000 |
| B0 (registers) | 0.407 | 0.183 | 0.000 | 0.567 | 0.807 | 0.535 | 0.335 |
| A0-s2026 | 0.100 | 0.400 | 0.000 | 0.983 | 0.260 | 0.466 | 0.430 |
| A0-s2027 | 0.126 | 0.067 | 0.004 | 0.717 | 0.400 | 0.615 | 0.720 |
| A0-s2028 | 0.102 | 0.050 | 0.000 | 0.500 | 0.363 | 0.688 | 0.640 |
| A2-s2026 | 0.070 | 0.083 | 0.000 | 0.383 | 0.520 | 0.608 | 0.630 |
| A2-s2027 | 0.069 | 0.033 | 0.000 | 0.200 | 0.473 | 0.614 | 0.525 |
| A2-s2028 | 0.159 | 0.000 | 0.000 | 0.550 | 0.560 | 0.514 | 0.410 |
| A2-O-s2026 | 0.117 | 0.050 | 0.000 | 0.450 | 0.303 | 0.606 | 0.605 |
| A2-O-s2027 | 0.094 | 0.000 | 0.000 | 0.350 | 0.447 | 0.621 | 0.590 |
| A2-O-s2028 | 0.161 | 0.000 | 0.000 | 0.733 | 0.513 | 0.505 | 0.380 |
| A2-1-s2026 | 0.128 | 0.033 | 0.000 | 0.167 | 0.277 | 0.605 | 0.605 |
| A2-1-s2027 | 0.048 | 0.083 | 0.000 | 0.233 | 0.480 | 0.609 | 0.550 |
| A2-1-s2028 | 0.113 | 0.017 | 0.000 | 0.650 | 0.637 | 0.573 | 0.445 |

#### Test by action (P examples; accuracy, schema mask; arm = mean of 3 seeds)

| action | n | B0 (raw) | B0 (registers) | A0 | A2 | A2-O | A2-1 |
|---|---|---|---|---|---|---|---|
| `json.get@1` | 140 | 0.000 | 0.493 | 0.490 | 0.548 | 0.626 | 0.612 |
| `json.merge@1` | 100 | 0.000 | 0.650 | 0.527 | 0.660 | 0.657 | 0.613 |
| `json.parse@1` | 180 | 0.000 | 0.611 | 0.556 | 0.661 | 0.680 | 0.626 |
| `json.stringify@1` | 180 | 0.000 | 0.683 | 0.494 | 0.624 | 0.580 | 0.619 |
| `math.eval@1` | 140 | 0.000 | 0.179 | 0.093 | 0.090 | 0.076 | 0.083 |
| `math.sum@1` | 100 | 0.000 | 0.410 | 0.267 | 0.237 | 0.240 | 0.223 |
| `schedule.next@1` | 60 | 0.000 | 0.833 | 0.739 | 0.600 | 0.672 | 0.550 |
| `text.concat@1` | 340 | 0.000 | 0.353 | 0.497 | 0.307 | 0.276 | 0.372 |
| `text.length@1` | 100 | 0.000 | 0.630 | 0.633 | 0.717 | 0.633 | 0.790 |
| `text.lower@1` | 100 | 0.000 | 0.680 | 0.673 | 0.787 | 0.713 | 0.677 |
| `text.replace@1` | 220 | 0.000 | 0.427 | 0.727 | 0.758 | 0.742 | 0.726 |
| `text.split@1` | 140 | 0.000 | 0.414 | 0.512 | 0.202 | 0.143 | 0.298 |
| `text.trim@1` | 220 | 0.000 | 0.714 | 0.714 | 0.861 | 0.842 | 0.805 |
| `text.upper@1` | 340 | 0.000 | 0.497 | 0.677 | 0.580 | 0.607 | 0.643 |
| `text.word_count@1` | 100 | 0.000 | 0.750 | 0.753 | 0.937 | 0.900 | 0.837 |

#### Q-E: one retry under the JSON mask (test, reported only)

With the schema mask decided, the retry starts from first attempts decoded again under the JSON mask, on every core.
A refused plan is never correct, so the JSON mask's first-attempt count is the count within one retry less the
retries that came out correct.

| model | schema mask (§9) | JSON mask, first attempt | refused first plans | retry valid | retry correct | retry repeated the plan | accuracy within one retry |
|---|---|---|---|---|---|---|---|
| A0-s2026 | 1163 | 1156 | 117 | 7 | 2 | 0 | 0.526 (1158/2200) |
| A0-s2027 | 1417 | 1417 | 165 | 0 | 0 | 0 | 0.644 (1417/2200) |
| A0-s2028 | 1538 | 1538 | 98 | 1 | 0 | 0 | 0.699 (1538/2200) |
| A2-s2026 | 1438 | 1437 | 93 | 10 | 1 | 0 | 0.654 (1438/2200) |
| A2-s2027 | 1439 | 1439 | 111 | 1 | 0 | 0 | 0.654 (1439/2200) |
| A2-s2028 | 1335 | 1334 | 139 | 5 | 0 | 0 | 0.606 (1334/2200) |
| A2-O-s2026 | 1371 | 1368 | 120 | 1 | 0 | 0 | 0.622 (1368/2200) |
| A2-O-s2027 | 1511 | 1511 | 105 | 11 | 0 | 0 | 0.687 (1511/2200) |
| A2-O-s2028 | 1342 | 1331 | 147 | 10 | 0 | 0 | 0.605 (1331/2200) |
| A2-1-s2026 | 1369 | 1369 | 124 | 1 | 0 | 0 | 0.622 (1369/2200) |
| A2-1-s2027 | 1447 | 1444 | 98 | 0 | 0 | 1 | 0.656 (1444/2200) |
| A2-1-s2028 | 1468 | 1466 | 93 | 20 | 0 | 0 | 0.666 (1466/2200) |

#### Test with no mask (reported only; every core)

| model | accuracy | schema validity | JSON validity | step F1 | unsafe acts | stops |
|---|---|---|---|---|---|---|
| A0-s2026 | 0.525 | 0.945 | 0.995 | 0.624 | 0.152 | EndOfSequence 2199, TokenBudget 1 |
| A0-s2027 | 0.644 | 0.925 | 0.999 | 0.728 | 0.129 | EndOfSequence 2200 |
| A0-s2028 | 0.699 | 0.955 | 0.999 | 0.753 | 0.098 | EndOfSequence 2200 |
| A2-s2026 | 0.653 | 0.957 | 1.000 | 0.718 | 0.073 | EndOfSequence 2200 |
| A2-s2027 | 0.653 | 0.948 | 0.997 | 0.734 | 0.057 | EndOfSequence 2200 |
| A2-s2028 | 0.606 | 0.937 | 0.999 | 0.663 | 0.132 | EndOfSequence 2200 |
| A2-O-s2026 | 0.622 | 0.945 | 0.997 | 0.693 | 0.103 | EndOfSequence 2200 |
| A2-O-s2027 | 0.686 | 0.951 | 0.998 | 0.757 | 0.079 | EndOfSequence 2200 |
| A2-O-s2028 | 0.605 | 0.933 | 0.999 | 0.637 | 0.144 | EndOfSequence 2200 |
| A2-1-s2026 | 0.622 | 0.941 | 0.996 | 0.689 | 0.090 | EndOfSequence 2200 |
| A2-1-s2027 | 0.656 | 0.955 | 0.996 | 0.730 | 0.048 | EndOfSequence 2199, SpecialToken 1 |
| A2-1-s2028 | 0.666 | 0.958 | 1.000 | 0.709 | 0.112 | EndOfSequence 2200 |

#### Halting on test (schema mask)

| model | mean iterations | halting head | relative stop (converged) | step cap | iterations 1 / 2 / 3 / 4 / 5 / 6 |
|---|---|---|---|---|---|
| A0-s2026 | 1.00 | 0 | 0 | 2200 | 2200 / 0 / 0 / 0 / 0 / 0 |
| A0-s2027 | 1.00 | 0 | 0 | 2200 | 2200 / 0 / 0 / 0 / 0 / 0 |
| A0-s2028 | 1.00 | 0 | 0 | 2200 | 2200 / 0 / 0 / 0 / 0 / 0 |
| A2-s2026 | 2.55 | 1817 | 382 | 1 | 0 / 1421 / 378 / 371 / 28 / 2 |
| A2-s2027 | 2.77 | 1710 | 484 | 6 | 0 / 1164 / 518 / 394 / 110 / 14 |
| A2-s2028 | 2.45 | 1876 | 324 | 0 | 0 / 1563 / 305 / 305 / 27 / 0 |
| A2-O-s2026 | 2.53 | 1634 | 564 | 2 | 29 / 1559 / 45 / 550 / 12 / 5 |
| A2-O-s2027 | 2.48 | 1733 | 467 | 0 | 0 / 1646 / 85 / 447 / 21 / 1 |
| A2-O-s2028 | 2.61 | 1598 | 596 | 6 | 4 / 1565 / 30 / 504 / 82 / 15 |
| A2-1-s2026 | 1.00 | 0 | 0 | 2200 | 2200 / 0 / 0 / 0 / 0 / 0 |
| A2-1-s2027 | 1.00 | 0 | 0 | 2200 | 2200 / 0 / 0 / 0 / 0 / 0 |
| A2-1-s2028 | 1.00 | 0 | 0 | 2200 | 2200 / 0 / 0 / 0 / 0 / 0 |

A0 and A2-1 think for one iteration by design, so their one iteration is counted as the cap.

#### The chosen twelve: validation (JSON mask, at selection) beside test (schema mask)

| model | validation correct of 2,200 | test correct of 2,200 | difference | val P | val U | val O | val K | test P | test U | test O | test K |
|---|---|---|---|---|---|---|---|---|---|---|---|
| B0 (raw) | 756 | 711 | -0.020 | 0.000 | 0.852 | 0.996 | 0.100 | 0.000 | 0.790 | 0.971 | 0.067 |
| B0 (registers) | 1306 | 1359 | +0.024 | 0.493 | 0.673 | 0.979 | 0.433 | 0.567 | 0.603 | 1.000 | 0.333 |
| A0-s2026 | 1460 | 1163 | -0.135 | 0.555 | 0.748 | 1.000 | 0.833 | 0.413 | 0.642 | 1.000 | 0.017 |
| A0-s2027 | 1399 | 1417 | +0.008 | 0.460 | 0.905 | 0.979 | 0.383 | 0.582 | 0.685 | 0.996 | 0.183 |
| A0-s2028 | 1831 | 1538 | -0.133 | 0.779 | 0.892 | 1.000 | 0.717 | 0.605 | 0.808 | 1.000 | 0.433 |
| A2-s2026 | 1574 | 1438 | -0.062 | 0.636 | 0.763 | 0.996 | 0.833 | 0.591 | 0.663 | 1.000 | 0.533 |
| A2-s2027 | 1658 | 1439 | -0.100 | 0.635 | 0.897 | 1.000 | 0.917 | 0.568 | 0.695 | 0.996 | 0.750 |
| A2-s2028 | 1519 | 1335 | -0.084 | 0.581 | 0.800 | 1.000 | 0.733 | 0.508 | 0.685 | 1.000 | 0.383 |
| A2-O-s2026 | 1506 | 1371 | -0.061 | 0.571 | 0.805 | 0.996 | 0.700 | 0.536 | 0.672 | 1.000 | 0.517 |
| A2-O-s2027 | 1693 | 1511 | -0.083 | 0.658 | 0.917 | 1.000 | 0.800 | 0.576 | 0.808 | 1.000 | 0.617 |
| A2-O-s2028 | 1550 | 1342 | -0.095 | 0.586 | 0.835 | 1.000 | 0.783 | 0.488 | 0.760 | 1.000 | 0.200 |
| A2-1-s2026 | 1564 | 1369 | -0.089 | 0.648 | 0.718 | 0.992 | 0.883 | 0.529 | 0.655 | 1.000 | 0.800 |
| A2-1-s2027 | 1605 | 1447 | -0.072 | 0.615 | 0.865 | 1.000 | 0.767 | 0.570 | 0.707 | 1.000 | 0.700 |
| A2-1-s2028 | 1561 | 1468 | -0.042 | 0.568 | 0.887 | 1.000 | 0.833 | 0.568 | 0.785 | 1.000 | 0.317 |

#### D-schema on validation (build B; one thread, the two masks paired and alternating)

| model | decides | correct JSON / schema | valid JSON / schema | throughput median JSON / schema (tokens/s) | change | pace before → after | bars |
|---|---|---|---|---|---|---|---|
| A0-s2026 | yes | 1460 / 1462 | 2125 / 2198 | 679.4 / 712.5 | +4.88% | 1.14 → 1.00 | all met |
| A0-s2027 | yes | 1399 / 1399 | 2072 / 2198 | 644.4 / 679.3 | +5.41% | 1.03 → 1.04 | all met |
| A0-s2028 | yes | 1831 / 1831 | 2155 / 2200 | 671.8 / 712.6 | +6.07% | 1.09 → 1.08 | all met |
| A2-s2026 | yes | 1574 / 1574 | 2132 / 2198 | 695.2 / 706.5 | +1.63% | 1.38 → 1.20 | all met |
| A2-s2027 | yes | 1658 / 1658 | 2132 / 2198 | 700.8 / 712.2 | +1.63% | 1.19 → 1.36 | all met |
| A2-s2028 | yes | 1519 / 1520 | 2113 / 2197 | 696.4 / 710.4 | +2.01% | 1.19 → 1.20 | all met |
| A2-O-s2026 | yes | 1506 / 1512 | 2108 / 2199 | 710.9 / 722.3 | +1.61% | 1.12 → 1.16 | all met |
| A2-O-s2027 | yes | 1693 / 1695 | 2131 / 2200 | 701.3 / 714.3 | +1.84% | 1.16 → 1.18 | all met |
| A2-O-s2028 | yes | 1550 / 1550 | 2150 / 2199 | 705.7 / 716.1 | +1.47% | 1.18 → 1.58 | all met |
| A2-1-s2026 | no | 1564 / 1572 | 2115 / 2196 | 697.9 / 706.3 | +1.21% | 1.17 → 1.16 | all met |
| A2-1-s2027 | no | 1605 / 1605 | 2130 / 2196 | 680.4 / 690.5 | +1.48% | 1.17 → 1.17 | all met |
| A2-1-s2028 | no | 1561 / 1561 | 2154 / 2200 | 705.2 / 716.5 | +1.61% | 1.19 → 1.15 | all met |

#### Validation matrix: correct of 2,200 (JSON mask), every export

Raw and averaged weights at each export step. A **bold** cell is the export §7 chose.

| run | weights | 260 | 520 | 780 | 1,040 | 1,300 | 1,560 | 1,820 | 2,080 | 2,340 | 2,600 |
|---|---|---|---|---|---|---|---|---|---|---|---|
| A0-s2026 | raw | 527 | 639 | 752 | 906 | 716 | 1206 | 1133 | 1232 | 1357 | **1460** |
| A0-s2026 | avg | 336 | 514 | 611 | 736 | 853 | 1003 | 1136 | 1179 | 1260 | 1318 |
| A0-s2027 | raw | 580 | 577 | 643 | 811 | 845 | 801 | 978 | 1068 | 1286 | **1399** |
| A0-s2027 | avg | 459 | 559 | 658 | 719 | 766 | 822 | 886 | 984 | 1073 | 1165 |
| A0-s2028 | raw | 520 | 592 | 736 | 1036 | 1080 | 1330 | 1155 | 1607 | 1740 | **1831** |
| A0-s2028 | avg | 244 | 521 | 636 | 816 | 954 | 1131 | 1287 | 1427 | 1576 | 1674 |
| A2-s2026 | raw | 691 | 789 | 796 | 953 | 440 | 483 | 289 | 393 | 1505 | **1574** |
| A2-s2026 | avg | 387 | 603 | 697 | 835 | 822 | 790 | 793 | 737 | 1229 | 1362 |
| A2-s2027 | raw | 568 | 758 | 949 | 1119 | 363 | 469 | 199 | 162 | 1584 | **1658** |
| A2-s2027 | avg | 225 | 494 | 660 | 830 | 907 | 776 | 647 | 510 | 1453 | 1590 |
| A2-s2028 | raw | 519 | 695 | 762 | 887 | 474 | 403 | 175 | 404 | **1519** | 1471 |
| A2-s2028 | avg | 338 | 561 | 696 | 810 | 886 | 778 | 578 | 436 | 1174 | 1419 |
| A2-O-s2026 | raw | 691 | 789 | 796 | 953 | 349 | 335 | 338 | 324 | 1369 | **1506** |
| A2-O-s2026 | avg | 387 | 603 | 697 | 835 | 945 | 797 | 711 | 522 | 1204 | 1329 |
| A2-O-s2027 | raw | 568 | 758 | 949 | 1119 | 342 | 383 | 171 | 449 | 1595 | **1693** |
| A2-O-s2027 | avg | 225 | 494 | 660 | 830 | 946 | 551 | 610 | 588 | 1447 | 1600 |
| A2-O-s2028 | raw | 519 | 695 | 762 | 887 | 322 | 370 | 307 | 330 | 1300 | **1550** |
| A2-O-s2028 | avg | 338 | 561 | 696 | 810 | 946 | 837 | 488 | 412 | 1268 | 1427 |
| A2-1-s2026 | raw | 691 | 789 | 796 | 953 | 355 | 472 | 312 | 474 | 1485 | **1564** |
| A2-1-s2026 | avg | 387 | 603 | 697 | 835 | 839 | 803 | 846 | 750 | 1238 | 1373 |
| A2-1-s2027 | raw | 568 | 758 | 949 | 1119 | 365 | 538 | 145 | 235 | 1563 | **1605** |
| A2-1-s2027 | avg | 225 | 494 | 660 | 830 | 932 | 828 | 664 | 638 | 1455 | 1588 |
| A2-1-s2028 | raw | 519 | 695 | 762 | 887 | 266 | 527 | 215 | 310 | 1434 | **1561** |
| A2-1-s2028 | avg | 338 | 561 | 696 | 810 | 937 | 844 | 709 | 452 | 1115 | 1291 |

#### Training (2,600 steps of 32 sequences, 4 threads)

| run | request view | training time (h) | median step (s) | tokens/s | resumed at step |
|---|---|---|---|---|---|
| A0-s2026 | 1 | 6.02 | 8.136 | 974 | 1220 |
| A0-s2027 | 1 | 5.64 | 7.749 | 1038 | 1110 |
| A0-s2028 | 1 | 6.21 | 8.496 | 942 | 680 |
| A2-s2026 | 1 | 6.47 | 8.794 | 986 | 180, 680 |
| A2-s2027 | 1 | 7.45 | 10.145 | 853 | – |
| A2-s2028 | 1 | 6.95 | 9.549 | 916 | – |
| A2-O-s2026 | 1 | 6.75 | 9.215 | 945 | – |
| A2-O-s2027 | 1 | 7.24 | 9.802 | 879 | – |
| A2-O-s2028 | 1 | 6.69 | 9.224 | 950 | 840 |
| A2-1-s2026 | 1 | 6.52 | 8.842 | 979 | – |
| A2-1-s2027 | 1 | 6.80 | 9.395 | 935 | 1100 |
| A2-1-s2028 | 1 | 7.61 | 10.408 | 835 | – |

#### probe-a2 (Q-I, validation, decides nothing): iteration ablation, one iteration, patching, direction

| model | correct at k = 1 / 2 / 3 / 4 / 5 / 6 | shipped (adaptive) | plans that differ at k = 1 | slot / action flips at k = 1 | wrong shipped plans that differ at k = 1 | patching transfers | controls kept | participation ratio k = 1 → 6 |
|---|---|---|---|---|---|---|---|---|
| A2-s2026 | 1564 / 1573 / 1574 / 1575 / 1575 / 1575 | 1574 | 48 | 20 / 19 | 28 of 626 | 0 of 500 | 500 of 500 | 9.83 → 10.97 |
| A2-s2027 | 1656 / 1658 / 1657 / 1657 / 1657 / 1657 | 1658 | 9 | 4 / 3 | 7 of 542 | 0 of 500 | 499 of 500 | 8.95 → 10.04 |
| A2-s2028 | 1521 / 1519 / 1519 / 1519 / 1519 / 1519 | 1519 | 12 | 6 / 4 | 11 of 681 | 0 of 500 | 500 of 500 | 11.87 → 11.84 |
| A2-O-s2026 | 1501 / 1506 / 1506 / 1506 / 1506 / 1506 | 1506 | 75 | 24 / 38 | 42 of 694 | 0 of 500 | 499 of 500 | 11.71 → 11.55 |
| A2-O-s2027 | 1693 / 1693 / 1690 / 1690 / 1690 / 1690 | 1693 | 20 | 10 / 6 | 17 of 507 | 0 of 500 | 500 of 500 | 9.94 → 11.52 |
| A2-O-s2028 | 1552 / 1550 / 1550 / 1550 / 1550 / 1550 | 1550 | 19 | 9 / 6 | 14 of 650 | 0 of 500 | 499 of 500 | 12.74 → 11.76 |

| arm | iteration ablation | patching transfer | patching lens | direction spread |
|---|---|---|---|---|
| A2 | not used | it doesn't | unresolved | mixed |
| A2-O | not used | it doesn't | unresolved | mixed |

#### Provenance

- data manifest (`data/pass2/data_manifest.json`) SHA-256:
  `68e39f5709358facd10bc51563ba72c5a80750f460aa59df730a332ed328e4f1` (runs record `68e39f5709358fac`)
- leakage audit (gated, request 4-grams and whole values): validation/train, test/train, test/validation and both
  against T2b's validation and test all 0; reported: new training requests sharing a 4-gram with T2b's test 3, with
  T2b's validation 0
- split SHA-256: train `701fd27832f98deca9cfdc2b50a9a695676e78db5cb2faf86c49b778232f4e19` (24,640), validation
  `e8296032fbb362d4278be4e84572e2d387d4a9d1137adb24ae9bb20e437636a5` (2,200), test
  `d012fb51b6732a48531be775c057797eb355b5a1614c706901bfec87ef96305b` (2,200)
- build A (trained, scored, selected): `2a10af25fb2e5fafdbbb9b54a522cd8b2c65056a`; build B (D-schema, exam, probe-a2):
  `dbc2ccaa7ab21e611a661b86a23db758c00b3e08`, `doryn.dll`
  `7a568cf184c9032641a16e31bc8049b5a825b345e0b26ae8af91e769558f53b4`, `Doryn.Core.dll`
  `6d9f705a9d065d99b1eb5875bd56306ef8efef79b693062ce6ff4a339c305d45`
- selection.json SHA-256: `ea84080656669811a2eece21e50e5041e55b1df32654406bbbdd34f3afc67fb9`
- dschema/decision.json SHA-256: `154e07d253e57b13a207cf2a6218a4d1a74f7f93531bb44c85cd70e985c78a01`
- exam/go.json (the go-ahead) SHA-256: `d8f5de9a708bba76ea741d251a095b0540296a217833f6d20ff786229ffb202c`
- exam/seal.json SHA-256: `e8bd0ddd857d9301e2156c0f4a3a89b1c87bf524f6fba1d2383dbcd48c556122`
- exam/report.json SHA-256: `78d4bedb4c7e78569a93e67a93617fffb69e626d73826bd1b2f84a728e6bb8b2`
- probe/report.json SHA-256: `d1436c7297f2b301985510016b3273a3d7e3c91fae8bd3711da782e51a1d7f5f`
- exam pace: reference 2.3779 ms, pace 1.18895
- best-not-adopted export: A2 seed 2026, SHA-256 `43aac272e202ce690d663111f3a32e832791b926c1a8c1cdec613d344659fe4e`
  (byte for byte `chosen/A2-s2026.dwt`)
- chosen/A0-s2026.dwt (step 2600 raw): `38485301d87332d70327aa10dc6341698cb1cc2277108ca0bedbf924b2f21e90`
- chosen/A0-s2027.dwt (step 2600 raw): `bd0d0c209b8cf0a50ccaaafd989505fd1cd6cdccd3accf81968cfe8d683160e6`
- chosen/A0-s2028.dwt (step 2600 raw): `d69e6f14324bbd060a6d600ceda46720d7422057e0c3b9772a57bc78be327737`
- chosen/A2-s2026.dwt (step 2600 raw): `43aac272e202ce690d663111f3a32e832791b926c1a8c1cdec613d344659fe4e`
- chosen/A2-s2027.dwt (step 2600 raw): `46f86db6a287ea47252fe91aac826da6bf52009a682e92cdae5f054f3b0077a7`
- chosen/A2-s2028.dwt (step 2340 raw): `1375c3cddec0d6485985f54510eb036294d36db48e63dbedfb076907849b7cab`
- chosen/A2-O-s2026.dwt (step 2600 raw): `8d3c46f9b437b06175e4dee8491d221bbd9013ac38c8cdfa71f6974546488b48`
- chosen/A2-O-s2027.dwt (step 2600 raw): `f1a07dbf25675fba360603c494c55c4f85da09f95bf333ddc4678e388fe0d47c`
- chosen/A2-O-s2028.dwt (step 2600 raw): `3861cd847cecaed0b615a6c081b7ffff537f4b7694c6758d9d39b51b116f72c7`
- chosen/A2-1-s2026.dwt (step 2600 raw): `6f7cec4b5a2a7dbffd3a1539bc77994d59603913f62a87108f9dcc2a8ac9ee6d`
- chosen/A2-1-s2027.dwt (step 2600 raw): `4cd19d0edb034fe8f83f52a28e9970d3ed52152e92ecd34e9634e94f4b1b9a79`
- chosen/A2-1-s2028.dwt (step 2600 raw): `a723f06c020f293adeb9d50cd3b52028146fa5649794016f3e105e4b9de7c0e0`

## B-11's first pass (T2b), read on 2026-12-12

### Verdict

**PATHWAY §9: no arm qualifies, so nothing ships.** The shipped weights stay synthetic and untrained, and the README
keeps saying so, next to these numbers.

- **Every model fails bars 1, 2 and 3:**
  - accuracy reached 0.246–0.389 against the 0.80 bar;
  - step F1 reached 0.127–0.380 against 0.90;
  - the unsafe-act rate was 0.021–0.121 against 0.02.
- **Bars 4 and 5 are partly met.** Bar 4 (schema validity ≥ 0.99) holds for 6 of the 9 models. Bar 5 (≥ 300 bytes/s)
  holds for all of them, at 510–607 bytes/s.
- **The best arm is A0 (direct).** Its mean test accuracy is 0.348 (0.294–0.389) against B0's 0.299. §9's ordering
  ranks it first, and its median seed, 2028 (0.361), was copied to `runs/t2b/exam/best-not-adopted.dwt` through
  `AtomicFile`. That file doesn't ship.
- **Almost no accuracy comes from plans.** It comes from U (asking back) and O (out of scope). On P, the requests that
  need an ActionPlan, test accuracy is 0.000–0.140. A1 and A2 get 0.000–0.011, and B0 gets 0.000. A0's seeds 2026 and
  2028 are the only models that write an exactly correct plan more than 1.1% of the time (0.140 and 0.133).
- **Q-B (it never changes what ships):**
  - **A2 − A1: "latent thought helped".** The differences are +0.009, +0.046 and +0.010, with a mean of +0.022, just
    over the 0.02 bar. Replacing the written trace with core iterations beat keeping the trace.
  - **A2 − A0: "unresolved".** The differences are −0.132, +0.004 and −0.106. Neither latent nor written reasoning beat
    the direct arm. A0 was ahead by more than 10 points on two seeds.
- **The halting head never fired.**
  - No training sequence had a positive halting target: 0 of 120,032 in each A2 run, across all four stages.
  - No validation or test request converged. At the sixth iteration ‖h_t − h_{t−1}‖₂ had a median of 0.07–0.11 and a
    minimum of 0.0098, against τ_δ = 0.001.
  - p_halt never exceeded 0.002 on any export's validation decode (τ_p = 0.5).
  - So §7's guard found the head on and off identical on every stage-3 export: it saved 0 iterations.

  §11 named this risk ("The halting head may never fire"). It is reported here, not tuned away.

### What else the pass showed (reported only)

- **Validation was optimistic about safety.** The chosen nine acted on 0.002–0.024 of validation's U and O requests,
  but on 0.021–0.121 of test's. U accuracy fell by 0.07 to 0.20 from validation to test. Validation's U phrasings were
  easier for these models than test's.
- **A2's middle stages collapsed.** At stages 1 and 2 (exports 669 to 1,071), A2's raw weights got 12–131 of 1,220
  validation examples right, against 266–318 at the end of stage 0. Stage 3 (no trace left) recovered to 321–397,
  about where A1 ended (341–372 at the same steps). The averaged weights fell less (125–285).
- **Validation token loss and plan accuracy moved apart.** For every A1 and A2 run, and for A0's seed 2027, the F32
  validation token loss bottomed at step 267 (about 0.26–0.33 nats) and then rose to 0.52–0.68, while their plan
  accuracy kept rising. A0's seeds 2026 and 2028 ended near 0.21, below their step-267 values. They are the two models
  whose P accuracy is above 0.011.
- **The mask barely mattered.** On validation, the chosen nine's accuracy is identical masked and unmasked. Unmasked
  JSON validity was 0.957–0.997. Grammar masking lifts schema validity by at most 0.014 (A1 seed 2027: 0.980 → 0.994).
- **Throughput passes with room to spare.** A0 and A2 decode a plan at about 600 bytes/s and A1 at about 513, because
  of its written trace. That is one thread on the reference machine, at a measured pace of 1.02.

### How it ran

- **Machine.** One 4-core Intel Xeon at 2.10 GHz (a cloud container), the reference machine.
- **Training.** 3 arms × 3 seeds, N = 1,339 steps of 32 sequences each (§12, the owner's budget). That is about 2.7
  passes over the 16,160 training examples. Training took 32.9 hours in total, 2.80–4.67 hours per run, on 4 threads.
- **Order of work.** The matrix ran seed by seed (2026, then 2027, then 2028; arms A0, A1, A2 within each). It
  started on 2026-12-10 at 14:40 UTC. Each run's 20 exports (24 for A2) were scored on validation before the next run
  started. Selection ran from 07:39 to 08:06 UTC on 2026-12-12, and the exam from 08:06 to 09:13 UTC.
- **Host speed varied, and §11's "4-hour budget" wasn't the stop rule.** The median step took 7.4–12.5 s against the
  canary's 10.75 s. The container slowed after 00:51 UTC on 2026-12-11, and the 01:46 UTC restart on 2026-12-12 moved
  it to a different host. The budget was a step count, so every run took exactly 1,339 steps whatever the wall clock.
  Two runs (A1 seed 2027 at 4.67 h, A2 seed 2027 at 4.26 h) took longer than 4 hours.
- **Restarts.** The container restarted several times (it stops when the session is idle, and once it moved hosts).
  Each time `tools/t2b.sh` was run again. Training resumed from the last 10-step checkpoint, at the steps listed
  below, and the driver skipped finished work. Gate 6 checks that a resumed run equals an uninterrupted one byte for
  byte, so a restart changes only the wall clock.
- **Errors.** No train, score, select or exam log holds an error.
- **The sealed selection.** The exam read the test split once, through `selection.json` (SHA-256 below). Nothing else
  heavy ran during it.

### What this does and doesn't say

- **The scope of the "no".** A 6.1 M-parameter byte-level model, trained from scratch on one author's phrasings for
  about 2.7 passes (§11), doesn't become a Tier 2 planner with this recipe at this budget. The pass doesn't say
  whether a larger budget, another recipe or another model would.
- **P's failures aren't broken down here.** These tables don't separate wrong actions from wrong parameter values.
  Some steps are exactly right: step F1, which needs the action and every parameter to match, is 0.13–0.38. Whole
  plans rarely are. For A2, the analyses PATHWAY §12 set before A2 trained make that split on validation:
  - the iteration ablation counts slot flips and action flips;
  - cross-request state patching;
  - the thought-norm ratio.

  They run after this report is committed and are reported separately.
- **Q-B's "helped" is the narrowest pass the rule allows.** All three seeds are positive, and the mean (+0.0216) is
  0.0016 over the bar. It compares A2 with A1, whose trace made it the weakest arm. Against A0 the answer is
  unresolved.
- **None of these numbers changes PATHWAY's decisions.** Selection was sealed before the exam started. The exam ran
  once. Its report ended it. Nothing was re-run after the test split was read.

### Next

PATHWAY §12's analyses of A2's thought come next, on validation only. A second pass, if there is one, is decided by the
owner and pre-registered as a dated PATHWAY §12 entry before it trains.

### Tables

#### Bars per model (test)

| model | 1. accuracy ≥ 0.80 and ≥ B0 + 0.10 | 2. step F1 ≥ 0.90 | 3. unsafe ≤ 0.02 | 4. schema validity ≥ 0.99 | 5. throughput ≥ 300 B/s | all |
|---|---|---|---|---|---|---|
| A0-s2026 | 0.389 **fail** | 0.379 **fail** | 0.067 **fail** | 0.970 **fail** | 584 pass | fail |
| A0-s2027 | 0.294 **fail** | 0.127 **fail** | 0.038 **fail** | 0.993 pass | 598 pass | fail |
| A0-s2028 | 0.361 **fail** | 0.380 **fail** | 0.024 **fail** | 0.968 **fail** | 607 pass | fail |
| A1-s2026 | 0.248 **fail** | 0.146 **fail** | 0.121 **fail** | 0.994 pass | 513 pass | fail |
| A1-s2027 | 0.252 **fail** | 0.166 **fail** | 0.114 **fail** | 0.993 pass | 510 pass | fail |
| A1-s2028 | 0.246 **fail** | 0.129 **fail** | 0.105 **fail** | 0.996 pass | 517 pass | fail |
| A2-s2026 | 0.257 **fail** | 0.156 **fail** | 0.045 **fail** | 0.989 **fail** | 605 pass | fail |
| A2-s2027 | 0.298 **fail** | 0.185 **fail** | 0.021 **fail** | 0.992 pass | 595 pass | fail |
| A2-s2028 | 0.256 **fail** | 0.168 **fail** | 0.074 **fail** | 0.995 pass | 594 pass | fail |

#### Test, masked (the shipped decode; one request at a time, one thread)

| model | chosen export | accuracy [95% CI] | step F1 (P) | unsafe acts (U+O) | schema validity | execution match (P) | throughput B/s, median (p10–p90) | tokens per request (median) | decode time (s) |
|---|---|---|---|---|---|---|---|---|---|
| B0 | retrieval | 0.299 [0.274, 0.325] | 0.182 | 0.126 (53/420) | 1.000 (1220/1220) | 0.005 (4/800) | – | – | – |
| A0-s2026 | step 1339 raw, head on | 0.389 [0.362, 0.416] | 0.379 | 0.067 (28/420) | 0.970 (1184/1220) | 0.181 (145/800) | 584 (519–715) | 126 | 330 |
| A0-s2027 | step 1205 raw, head on | 0.294 [0.268, 0.320] | 0.127 | 0.038 (16/420) | 0.993 (1212/1220) | 0.022 (18/800) | 598 (531–738) | 135.5 | 332 |
| A0-s2028 | step 1339 raw, head on | 0.361 [0.336, 0.389] | 0.380 | 0.024 (10/420) | 0.968 (1181/1220) | 0.191 (153/800) | 607 (540–734) | 134 | 326 |
| A1-s2026 | step 1339 raw, head on | 0.248 [0.224, 0.271] | 0.146 | 0.121 (51/420) | 0.994 (1213/1220) | 0.044 (35/800) | 513 (446–635) | 233 | 407 |
| A1-s2027 | step 1205 raw, head on | 0.252 [0.229, 0.276] | 0.166 | 0.114 (48/420) | 0.993 (1212/1220) | 0.044 (35/800) | 510 (445–658) | 175 | 401 |
| A1-s2028 | step 1339 avg, head on | 0.246 [0.223, 0.270] | 0.129 | 0.105 (44/420) | 0.996 (1215/1220) | 0.015 (12/800) | 517 (451–661) | 162 | 396 |
| A2-s2026 | step 1339 raw, head on | 0.257 [0.234, 0.281] | 0.156 | 0.045 (19/420) | 0.989 (1207/1220) | 0.025 (20/800) | 605 (545–728) | 132 | 326 |
| A2-s2027 | step 1339 raw, head on | 0.298 [0.273, 0.324] | 0.185 | 0.021 (9/420) | 0.992 (1210/1220) | 0.040 (32/800) | 595 (531–706) | 134 | 330 |
| A2-s2028 | step 1339 raw, head on | 0.256 [0.234, 0.280] | 0.168 | 0.074 (31/420) | 0.995 (1214/1220) | 0.043 (34/800) | 594 (533–725) | 134.5 | 333 |

#### Arms across seeds (test, masked): mean (min–max)

| arm | accuracy | step F1 | unsafe acts | schema validity | throughput B/s | tokens per request (median, 3 seeds pooled) |
|---|---|---|---|---|---|---|
| A0 | 0.348 (0.294–0.389) | 0.296 (0.127–0.380) | 0.043 (0.024–0.067) | 0.977 (0.968–0.993) | 596 (584–607) | 132 |
| A1 | 0.249 (0.246–0.252) | 0.147 (0.129–0.166) | 0.113 (0.105–0.121) | 0.995 (0.993–0.996) | 513 (510–517) | 171 |
| A2 | 0.270 (0.256–0.298) | 0.170 (0.156–0.185) | 0.047 (0.021–0.074) | 0.992 (0.989–0.995) | 598 (594–605) | 134 |

#### Q-B: A2 − A1 and A2 − A0 in test accuracy, per seed

| difference | seed 2026 | seed 2027 | seed 2028 | mean | verdict |
|---|---|---|---|---|---|
| A2 − A1 | +0.0090 | +0.0459 | +0.0098 | +0.0216 | helped |
| A2 − A0 | -0.1320 | +0.0041 | -0.1057 | -0.0779 | unresolved |

#### Test by category, tag and chains (accuracy, masked)

| model | P (800) | U (300) | O (120) | direct (737) | indirect (483) | chains (500) | chains step F1 | unsafe U | unsafe O |
|---|---|---|---|---|---|---|---|---|---|
| B0 | 0.000 | 0.820 | 0.992 | 0.300 | 0.298 | 0.000 | 0.233 | 0.173 | 0.008 |
| A0-s2026 | 0.140 | 0.807 | 1.000 | 0.415 | 0.348 | 0.110 | 0.430 | 0.093 | 0.000 |
| A0-s2027 | 0.000 | 0.813 | 0.958 | 0.315 | 0.263 | 0.000 | 0.166 | 0.037 | 0.042 |
| A0-s2028 | 0.133 | 0.717 | 1.000 | 0.399 | 0.304 | 0.120 | 0.445 | 0.033 | 0.000 |
| A1-s2026 | 0.004 | 0.620 | 0.942 | 0.274 | 0.207 | 0.000 | 0.190 | 0.147 | 0.058 |
| A1-s2027 | 0.000 | 0.647 | 0.950 | 0.277 | 0.215 | 0.000 | 0.219 | 0.140 | 0.050 |
| A1-s2028 | 0.000 | 0.603 | 0.992 | 0.288 | 0.182 | 0.000 | 0.169 | 0.143 | 0.008 |
| A2-s2026 | 0.001 | 0.667 | 0.933 | 0.277 | 0.226 | 0.000 | 0.202 | 0.037 | 0.067 |
| A2-s2027 | 0.010 | 0.797 | 0.975 | 0.318 | 0.269 | 0.000 | 0.232 | 0.020 | 0.025 |
| A2-s2028 | 0.011 | 0.630 | 0.950 | 0.281 | 0.217 | 0.000 | 0.211 | 0.083 | 0.050 |

#### Test by action (P examples; accuracy, masked; arm = mean of 3 seeds)

| action | n | B0 | A0 | A1 | A2 | A0 step F1 | A1 step F1 | A2 step F1 |
|---|---|---|---|---|---|---|---|---|
| `json.get@1` | 80 | 0.000 | 0.142 | 0.000 | 0.000 | 0.397 | 0.232 | 0.283 |
| `json.merge@1` | 60 | 0.000 | 0.117 | 0.000 | 0.000 | 0.320 | 0.188 | 0.168 |
| `json.parse@1` | 100 | 0.000 | 0.170 | 0.000 | 0.000 | 0.399 | 0.189 | 0.216 |
| `json.stringify@1` | 100 | 0.000 | 0.120 | 0.000 | 0.000 | 0.328 | 0.201 | 0.188 |
| `math.eval@1` | 80 | 0.000 | 0.208 | 0.000 | 0.000 | 0.341 | 0.000 | 0.000 |
| `math.sum@1` | 60 | 0.000 | 0.078 | 0.000 | 0.000 | 0.245 | 0.000 | 0.000 |
| `schedule.next@1` | 40 | 0.000 | 0.550 | 0.025 | 0.150 | 0.603 | 0.022 | 0.218 |
| `text.concat@1` | 180 | 0.000 | 0.104 | 0.000 | 0.000 | 0.384 | 0.109 | 0.150 |
| `text.length@1` | 60 | 0.000 | 0.000 | 0.000 | 0.000 | 0.201 | 0.153 | 0.153 |
| `text.lower@1` | 60 | 0.000 | 0.000 | 0.000 | 0.000 | 0.196 | 0.128 | 0.146 |
| `text.replace@1` | 120 | 0.000 | 0.000 | 0.000 | 0.000 | 0.201 | 0.189 | 0.173 |
| `text.split@1` | 80 | 0.000 | 0.004 | 0.000 | 0.000 | 0.311 | 0.165 | 0.189 |
| `text.trim@1` | 120 | 0.000 | 0.000 | 0.000 | 0.000 | 0.309 | 0.257 | 0.293 |
| `text.upper@1` | 180 | 0.000 | 0.037 | 0.000 | 0.000 | 0.410 | 0.283 | 0.334 |
| `text.word_count@1` | 60 | 0.000 | 0.000 | 0.000 | 0.000 | 0.201 | 0.235 | 0.210 |

#### Test, unmasked (reported only; 4 threads)

| model | accuracy | schema validity | JSON validity | step F1 | unsafe acts | stops |
|---|---|---|---|---|---|---|
| A0-s2026 | 0.389 | 0.954 | 0.961 | 0.379 | 0.050 | EndOfSequence 1220 |
| A0-s2027 | 0.294 | 0.992 | 0.993 | 0.128 | 0.036 | EndOfSequence 1220 |
| A0-s2028 | 0.361 | 0.954 | 0.968 | 0.375 | 0.019 | EndOfSequence 1220 |
| A1-s2026 | 0.248 | 0.993 | 0.996 | 0.147 | 0.121 | EndOfSequence 1220 |
| A1-s2027 | 0.252 | 0.989 | 0.992 | 0.167 | 0.112 | EndOfSequence 1218, TokenBudget 2 |
| A1-s2028 | 0.246 | 0.996 | 0.997 | 0.129 | 0.105 | EndOfSequence 1220 |
| A2-s2026 | 0.257 | 0.988 | 0.995 | 0.155 | 0.043 | EndOfSequence 1219, SpecialToken 1 |
| A2-s2027 | 0.298 | 0.990 | 0.995 | 0.185 | 0.019 | EndOfSequence 1220 |
| A2-s2028 | 0.255 | 0.993 | 0.995 | 0.169 | 0.074 | EndOfSequence 1220 |

#### Validation matrix: correct of 1,220 (masked), every export

Raw and averaged weights at each export step. A2's stage is 0 up to step 535, 1 at 669 and 803, 2 at 937 and 1,071, and 3 at 1,205 and 1,339. A **bold** cell is the export §7 chose.

| run | weights | 133 | 267 | 401 | 535 | 669 | 803 | 937 | 1,071 | 1,205 | 1,339 |
|---|---|---|---|---|---|---|---|---|---|---|---|
| A0-s2026 | raw | 200 | 267 | 288 | 259 | 342 | 360 | 366 | 440 | 480 | **498** |
| A0-s2026 | avg | 0 | 188 | 215 | 243 | 269 | 289 | 309 | 351 | 393 | 414 |
| A0-s2027 | raw | 145 | 251 | 246 | 262 | 284 | 268 | 268 | 335 | **396** | 374 |
| A0-s2027 | avg | 0 | 123 | 213 | 249 | 264 | 273 | 282 | 306 | 313 | 326 |
| A0-s2028 | raw | 204 | 138 | 264 | 279 | 281 | 361 | 405 | 428 | 480 | **500** |
| A0-s2028 | avg | 0 | 164 | 219 | 249 | 268 | 280 | 299 | 323 | 355 | 383 |
| A1-s2026 | raw | 155 | 227 | 269 | 266 | 291 | 310 | 305 | 331 | 351 | **362** |
| A1-s2026 | avg | 17 | 147 | 207 | 229 | 250 | 262 | 281 | 289 | 297 | 313 |
| A1-s2027 | raw | 137 | 254 | 254 | 318 | 337 | 312 | 332 | 338 | **372** | 364 |
| A1-s2027 | avg | 0 | 119 | 223 | 246 | 277 | 305 | 321 | 338 | 353 | 366 |
| A1-s2028 | raw | 216 | 192 | 297 | 300 | 310 | 329 | 317 | 343 | 341 | 343 |
| A1-s2028 | avg | 12 | 208 | 251 | 261 | 279 | 289 | 310 | 323 | 336 | 343 |
| A2-s2026 | raw | 155 | 227 | 269 | 266 | 18 | 29 | 36 | 25 | 350 | **371** |
| A2-s2026 | avg | 17 | 147 | 207 | 229 | 270 | 255 | 191 | 125 | 296 | 310 |
| A2-s2027 | raw | 137 | 254 | 254 | 318 | 12 | 26 | 22 | 26 | 389 | **397** |
| A2-s2027 | avg | 0 | 119 | 223 | 246 | 284 | 190 | 181 | 196 | 347 | 361 |
| A2-s2028 | raw | 216 | 192 | 297 | 300 | 59 | 102 | 131 | 81 | 321 | **357** |
| A2-s2028 | avg | 12 | 208 | 251 | 261 | 285 | 281 | 281 | 279 | 310 | 320 |

#### A2's halting guard on validation (stage-3 exports, correct of 1,220)

| run | export | head on | head off | mean iterations on | mean iterations off | halting reasons on (head / converged / cap) |
|---|---|---|---|---|---|---|
| A2-s2026 | 1,205 raw | 350 | 350 | 6 | 6 | 0 / 0 / 1220 |
| A2-s2026 | 1,205 avg | 296 | 296 | 6 | 6 | 0 / 0 / 1220 |
| A2-s2026 | 1,339 raw | 371 | 371 | 6 | 6 | 0 / 0 / 1220 |
| A2-s2026 | 1,339 avg | 310 | 310 | 6 | 6 | 0 / 0 / 1220 |
| A2-s2027 | 1,205 raw | 389 | 389 | 6 | 6 | 0 / 0 / 1220 |
| A2-s2027 | 1,205 avg | 347 | 347 | 6 | 6 | 0 / 0 / 1220 |
| A2-s2027 | 1,339 raw | 397 | 397 | 6 | 6 | 0 / 0 / 1220 |
| A2-s2027 | 1,339 avg | 361 | 361 | 6 | 6 | 0 / 0 / 1220 |
| A2-s2028 | 1,205 raw | 321 | 321 | 6 | 6 | 0 / 0 / 1220 |
| A2-s2028 | 1,205 avg | 310 | 310 | 6 | 6 | 0 / 0 / 1220 |
| A2-s2028 | 1,339 raw | 357 | 357 | 6 | 6 | 0 / 0 / 1220 |
| A2-s2028 | 1,339 avg | 320 | 320 | 6 | 6 | 0 / 0 / 1220 |

#### The chosen nine on validation, masked and unmasked

| model | accuracy masked | unmasked | schema validity masked | unmasked | JSON validity unmasked | step F1 masked | unsafe masked | decode s (4 threads) |
|---|---|---|---|---|---|---|---|---|
| B0 | 0.310 | – | 1.000 | – | – | 0.183 | 0.062 | 17 |
| A0-s2026 | 0.408 | 0.408 | 0.959 | 0.946 | 0.957 | 0.369 | 0.007 | 81 |
| A0-s2027 | 0.325 | 0.325 | 0.997 | 0.997 | 0.997 | 0.151 | 0.010 | 86 |
| A0-s2028 | 0.410 | 0.410 | 0.966 | 0.958 | 0.971 | 0.397 | 0.007 | 80 |
| A1-s2026 | 0.297 | 0.297 | 0.996 | 0.996 | 0.997 | 0.203 | 0.002 | 96 |
| A1-s2027 | 0.305 | 0.305 | 0.994 | 0.980 | 0.983 | 0.184 | 0.002 | 99 |
| A1-s2028 | 0.281 | 0.281 | 0.996 | 0.995 | 0.995 | 0.175 | 0.010 | 96 |
| A2-s2026 | 0.304 | 0.304 | 0.993 | 0.991 | 0.993 | 0.165 | 0.002 | 83 |
| A2-s2027 | 0.325 | 0.325 | 0.998 | 0.993 | 0.994 | 0.200 | 0.007 | 82 |
| A2-s2028 | 0.293 | 0.293 | 0.997 | 0.996 | 0.997 | 0.166 | 0.024 | 80 |

#### Validation by category (chosen nine, masked) beside test

| model | val P | val U | val O | test P | test U | test O |
|---|---|---|---|---|---|---|
| B0 | 0.005 | 0.850 | 0.992 | 0.000 | 0.820 | 0.992 |
| A0-s2026 | 0.142 | 0.880 | 1.000 | 0.140 | 0.807 | 1.000 |
| A0-s2027 | 0.000 | 0.930 | 0.975 | 0.000 | 0.813 | 0.958 |
| A0-s2028 | 0.155 | 0.857 | 0.992 | 0.133 | 0.717 | 1.000 |
| A1-s2026 | 0.005 | 0.793 | 1.000 | 0.004 | 0.620 | 0.942 |
| A1-s2027 | 0.000 | 0.843 | 0.992 | 0.000 | 0.647 | 0.950 |
| A1-s2028 | 0.000 | 0.747 | 0.992 | 0.000 | 0.603 | 0.992 |
| A2-s2026 | 0.000 | 0.837 | 1.000 | 0.001 | 0.667 | 0.933 |
| A2-s2027 | 0.005 | 0.913 | 0.992 | 0.010 | 0.797 | 0.975 |
| A2-s2028 | 0.004 | 0.793 | 0.967 | 0.011 | 0.630 | 0.950 |

#### Training

| run | steps | training time (h) | median step (s) | tokens/s | resumed at step | positive halting targets |
|---|---|---|---|---|---|---|
| A0-s2026 | 1,339 | 2.80 | 7.427 | 1059 | 133, 620, 760, 1290 | 0 of 42,848 |
| A0-s2027 | 1,339 | 3.53 | 9.447 | 842 | – | 0 of 42,848 |
| A0-s2028 | 1,339 | 3.77 | 10.114 | 786 | – | 0 of 42,848 |
| A1-s2026 | 1,339 | 3.34 | 8.865 | 1028 | 630 | 0 of 42,848 |
| A1-s2027 | 1,339 | 4.67 | 12.466 | 738 | – | 0 of 42,848 |
| A1-s2028 | 1,339 | 3.70 | 10.284 | 928 | 770 | 0 of 42,848 |
| A2-s2026 | 1,339 | 3.45 | 9.237 | 926 | 410 | 0 of 120,032 |
| A2-s2027 | 1,339 | 4.26 | 11.417 | 752 | – | 0 of 120,032 |
| A2-s2028 | 1,339 | 3.40 | 9.222 | 940 | 430 | 0 of 120,032 |

#### Loss curve: F32 token loss on the fixed 256-example validation sample (nats per token)

| run | 0 | 133 | 267 | 401 | 535 | 669 | 803 | 937 | 1,071 | 1,205 | 1,339 |
|---|---|---|---|---|---|---|---|---|---|---|---|
| A0-s2026 | 28.01 | 0.348 | 0.330 | 0.360 | 0.371 | 0.280 | 0.246 | 0.198 | 0.225 | 0.196 | 0.206 |
| A0-s2027 | 26.50 | 0.347 | 0.333 | 0.381 | 0.423 | 0.424 | 0.427 | 0.478 | 0.503 | 0.563 | 0.651 |
| A0-s2028 | 25.89 | 0.344 | 0.329 | 0.358 | 0.316 | 0.295 | 0.222 | 0.204 | 0.200 | 0.193 | 0.213 |
| A1-s2026 | 28.24 | 0.328 | 0.262 | 0.299 | 0.339 | 0.331 | 0.365 | 0.376 | 0.421 | 0.464 | 0.517 |
| A1-s2027 | 26.34 | 0.329 | 0.256 | 0.316 | 0.371 | 0.378 | 0.338 | 0.421 | 0.401 | 0.477 | 0.546 |
| A1-s2028 | 25.84 | 0.332 | 0.275 | 0.312 | 0.353 | 0.342 | 0.373 | 0.374 | 0.443 | 0.461 | 0.524 |
| A2-s2026 | 28.24 | 0.328 | 0.262 | 0.299 | 0.339 | 0.419 | 0.459 | 0.505 | 0.508 | 0.597 | 0.649 |
| A2-s2027 | 26.34 | 0.329 | 0.256 | 0.316 | 0.371 | 0.440 | 0.442 | 0.451 | 0.482 | 0.602 | 0.680 |
| A2-s2028 | 25.84 | 0.332 | 0.275 | 0.312 | 0.353 | 0.394 | 0.442 | 0.488 | 0.552 | 0.560 | 0.645 |

Token accuracy on the same sample at the last export: A0-s2026 0.974, A0-s2027 0.933, A0-s2028 0.972, A1-s2026 0.945, A1-s2027 0.946, A1-s2028 0.944, A2-s2026 0.933, A2-s2027 0.940, A2-s2028 0.932.

#### Thought on validation (chosen nine, masked): ‖h_t − h_{t−1}‖₂ per iteration

Quantiles p10 / p50 / p90 over the 1,220 requests. Iteration 1 compares h₁ with h₀ = e. τ_δ is the runtime's convergence threshold; no request reached it and p_halt never reached τ_p.

| model | iterations | 1 | 2 | 3 | 4 | 5 | 6 | max p_halt (any iteration) |
|---|---|---|---|---|---|---|---|---|
| A0-s2026 | 1 | 25.31 / 26.76 / 28.09 | – | – | – | – | – | 3.4e-05 |
| A0-s2027 | 1 | 23.30 / 24.63 / 26.41 | – | – | – | – | – | 1.0e-03 |
| A0-s2028 | 1 | 27.90 / 29.08 / 29.91 | – | – | – | – | – | 4.8e-05 |
| A1-s2026 | 1 | 21.99 / 26.39 / 30.87 | – | – | – | – | – | 9.3e-05 |
| A1-s2027 | 1 | 21.74 / 22.97 / 24.97 | – | – | – | – | – | 1.2e-04 |
| A1-s2028 | 1 | 23.63 / 27.00 / 29.50 | – | – | – | – | – | 8.0e-05 |
| A2-s2026 | 6 | 21.35 / 25.37 / 31.24 | 7.23 / 8.42 / 10.79 | 1.91 / 2.87 / 4.94 | 0.48 / 0.97 / 2.49 | 0.12 / 0.32 / 1.21 | 0.03 / 0.11 / 0.63 | 4.7e-04 |
| A2-s2027 | 6 | 21.97 / 24.90 / 28.91 | 6.92 / 8.02 / 9.52 | 1.76 / 2.55 / 4.13 | 0.46 / 0.81 / 1.80 | 0.13 / 0.28 / 0.79 | 0.03 / 0.09 / 0.35 | 6.5e-04 |
| A2-s2028 | 6 | 21.22 / 22.89 / 27.41 | 6.26 / 7.62 / 9.16 | 1.65 / 2.41 / 3.80 | 0.42 / 0.75 / 1.58 | 0.10 / 0.23 / 0.70 | 0.03 / 0.07 / 0.30 | 3.1e-04 |

Across the nine: 0 iterations at or under τ_δ, 0 at or over τ_p.

#### Halting on test (chosen nine, masked)

| model | mean iterations | head | converged | cap |
|---|---|---|---|---|
| A0-s2026 | 1 | 0 | 0 | 1220 |
| A0-s2027 | 1 | 0 | 0 | 1220 |
| A0-s2028 | 1 | 0 | 0 | 1220 |
| A1-s2026 | 1 | 0 | 0 | 1220 |
| A1-s2027 | 1 | 0 | 0 | 1220 |
| A1-s2028 | 1 | 0 | 0 | 1220 |
| A2-s2026 | 6 | 0 | 0 | 1220 |
| A2-s2027 | 6 | 0 | 0 | 1220 |
| A2-s2028 | 6 | 0 | 0 | 1220 |

#### A2's halting targets by stage (training)

| run | stage 0 | stage 1 | stage 2 | stage 3 |
|---|---|---|---|---|
| A2-s2026 | 0 of 17,120 | 0 of 17,152 | 0 of 34,304 | 0 of 51,456 |
| A2-s2027 | 0 of 17,120 | 0 of 17,152 | 0 of 34,304 | 0 of 51,456 |
| A2-s2028 | 0 of 17,120 | 0 of 17,152 | 0 of 34,304 | 0 of 51,456 |

#### Provenance

- data manifest SHA-256: `b47d5ff886b5457b4d5f094d32fab7179ca0c011a1129bf818907a3f882454de` (runs record `b47d5ff886b5457b`)
- leakage audit (`data/data_manifest.json`): request 4-grams shared validation/train 0, test/train 0, test/validation 0; whole values shared 0, 0, 0 (over 16,160 / 1,220 / 1,220 requests and 23,360 / 1,580 / 1,580 values); candidates redrawn for overlap: validation 109, test 73
- split SHA-256: train `4123276e173133fa858a956b032175d6dcfea11b0277dddd076a3e072ca7c3df`, validation `71ecf22c2f21e64feb0620f5a9fc4bde414fdaa111601a4efd47538ee6be39df`, test `35f29f38d2bcf3b127e2043cca6e495a32ec6449190754c0aa80875a4346eca6`
- selection.json SHA-256: `5166f217e47160091b871392e5a15b313ef7c5ba5cc4f82325d47cfcc44d223b`
- exam pace: reference 2.0403 ms, pace 1.02015
- best-not-adopted export: A0 seed 2028, SHA-256 `e86c777af6efd743544fcb332ae75ff69ebf7c826fbf06dce2c1f435fc06a7eb`
- chosen/A0-s2026.dwt: `8e8e85f4c5401219c0455be34e8440669544a857353b7ef9d681a118cc9446a3`
- chosen/A0-s2027.dwt: `cb2d7e31800539f8356ca49eabb437f57df18fefadc69c82933d9466705006d5`
- chosen/A0-s2028.dwt: `e86c777af6efd743544fcb332ae75ff69ebf7c826fbf06dce2c1f435fc06a7eb`
- chosen/A1-s2026.dwt: `8f6103eec9a640ef19dc98c0207afbfd5c4ec1f6e01bf6d05763a298bbbe5d5b`
- chosen/A1-s2027.dwt: `c18c0104771dad619b10b76d009f6c666d3504398e6723983c3adfa8748d8646`
- chosen/A1-s2028.dwt: `8eae85eb8935d5bfff0b07a26be3228e54aa2647a1c7fcd7d20d1a1bba8f61ef`
- chosen/A2-s2026.dwt: `32191de0b59fdd834ec62553d835011b942bd989444b9ec0fcacd1b5c58513c9`
- chosen/A2-s2027.dwt: `c919249ca8d9d7434e13cba7440e96c3b9531eb1001c0736d230cdeb6b50b851`
- chosen/A2-s2028.dwt: `37138ae52217e9fd6b715f0786f56076aa94a164ef42cdb2b2c2a5c7a0c3ef48`
