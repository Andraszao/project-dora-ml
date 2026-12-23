# W1E_View2AndEval: Pass 3 split audit, run 1

Dated measurement, 2026-12-23: `PASS3_SPLIT_SPEC.md`'s checks demonstrated on Pass 2's training split (held
role: none) against its validation split, read through W0_Seam's `PhData`. Pass 2's held-out split is not read.

## 1. Overlap, validation against training

Validation examples (of 2,200) sharing with training (of 24,640):

- an example id: 0
- a prompt (the leakage audit's tokens): 0
- a template (prompt with each annotated value replaced by its slot): 0
- a request 4-gram (core `OverlapAudit`, n = 4): 0
- an audited value, whole text: 0

## 2. Register renaming and declaration order

Validation P, view 2: 1,300 requests with their gold, 5,200 consistent renamings and 5,200
declaration-order shuffles (SplitMix64, seed 20261223). Verdict changes: 0. Lookup-key changes (the floor's
three view-2 keys): 0. Renamed views that failed to restore their request: 0. Control: a key that is the
view's raw text changes under 2,290 of 5,200 renamings (it must not be used as a lookup key).

## 3. Atom and compound divergence

D_A = 1 − C_0.5, D_C = 1 − C_0.1 (Keysers et al. 2020), training (P) against validation (Q),
over gold outputs; atoms and compounds as `PASS3_SPLIT_SPEC.md` §3 defines them.

| outputs | training | validation | atom kinds | compound kinds | D_A | D_C | validation compound kinds unseen | validation examples with one |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| view 1, all | 24,640 | 2,200 | 84 | 114 | 0.0164 | 0.0010 | 0 | 0 |
| view 1, P | 20,800 | 1,300 | 53 | 94 | 0.0000 | 0.0001 | 0 | 0 |
| view 2, all | 24,640 | 2,200 | 80 | 99 | 0.0164 | 0.0009 | 0 | 0 |
| view 2, P | 20,800 | 1,300 | 49 | 79 | 0.0000 | 0.0000 | 0 | 0 |

## 4. Cue words

- lexicon cue words (words of cues' fixed runs): 131; held by no training request: 0.
- words of validation frames (requests with annotated values blanked) that no training frame holds: 54;
  validation requests holding one: 2,200 of 2,200. Read as an unseen-cue split (those requests
  held, those words held-only), the audit finds 742 of 24,640 training requests holding one anywhere,
  values included (8 of the words). Pass 2's validation is not an unseen-cue split;
  `PASS3_SPLIT_SPEC.md` §4 says how to build one.

## 5. Reply inventory

- distinct gold reply texts in the families: 25 = 22 fixed + 3 templates with two slots.
- filled templates the parts allow: 20; distinct ones in training 20, in validation 18.
- every reply of training (3,840) and validation (900) decomposes into an entry (and two fills).

## 6. Held frames

Distinct templates (`Pass3SplitAuditor.Template`: the request with each annotated value replaced by its slot) per
category, and the sampling SD of a score near 0.5 over the category's validation requests, 100·√(0.25/N) points, which
more frames alone can't lower (`PASS3_SPLIT_SPEC.md` §4).

| category | validation requests | validation templates | training requests | training templates | sampling SD (points) |
|---|---:|---:|---:|---:|---:|
| P | 1,300 | 1,283 | 20,800 | 20,535 | 1.39 |
| U | 600 | 583 | 2,640 | 2,578 | 2.04 |
| O | 240 | 209 | 960 | 925 | 3.23 |
| K | 60 | 60 | 240 | 240 | 6.45 |
