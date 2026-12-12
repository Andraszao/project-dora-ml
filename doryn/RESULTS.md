# DORYN results

Measured results of B-11, the training pathway pre-registered in [`PATHWAY.md`](PATHWAY.md). Every number here was
read from the run directory `runs/t2b/`. Its JSON reports are committed in [`results/t2b/`](results/t2b/) (7.4 MB):
- the exam's report;
- the sealed selection;
- every export's validation scores;
- the chosen nine's validation decodes;
- each run's summary and step log;
- B0 on validation;
- the driver log;
- the bench reports.

The weights, exports and checkpoints (2.1 GB) are not committed. The tables below were generated from the JSON files,
not typed by hand.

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
