# W1E_View2AndEval: request view 2, run 1

Dated measurement, 2026-12-23, on Pass 2's validation split (and its training split where named), read through
W0_Seam's `PhData`. Nothing here is an accuracy of a model: no model was trained or decoded. The readings fixed
before the run are in `PR_NOTES.md`.

## What R5, R6 and R7 each change

A rule changes a request when view 2 holds at least one register of its kind. "Changed" counts requests whose
view-2 text differs from view 1's; "as view 1" counts requests whose text and registers (span, type, value) are view 1's.

| set | requests | R5 (separator) | R6 (run) | R7 (list) | changed | as view 1 | restored byte for byte | registers v1 → v2 | over the cap before it |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| validation P | 1,300 | 240 | 60 | 200 | 400 | 900 | 1,300 | 2,687 → 2,620 | 0 |
| validation U | 600 | 72 | 0 | 0 | 72 | 528 | 600 | 204 → 276 | 0 |
| validation O | 240 | 0 | 0 | 0 | 0 | 240 | 240 | 80 → 80 | 0 |
| validation K | 60 | 0 | 20 | 0 | 20 | 40 | 60 | 100 → 120 | 0 |
| validation, all | 2,200 | 312 | 80 | 200 | 492 | 1,708 | 2,200 | 3,071 → 3,096 | 0 |
| training, all | 24,640 | 4,160 | 1,040 | 3,200 | 6,800 | 17,840 | 24,640 | 44,673 → 43,920 | 0 |

## math.eval

- validation P requests whose gold plan has a math.eval step: **140** of 1,300.
- of those, the gold expression is in the request (an `expr` slot): 60; captured whole as one R6
  register, which the view-2 gold's `expr` reads whole: **60 of 60**.
- the other 80 are the scale form ("total * k"): the expression is not in the request, only k is, so
  no register can capture it; G1 lets the gold write it out under view 2 as under view 1.

## Gold in view 2, and the verifier

- view 2's registers agree with the generator's annotations (the view-2 analogue of gate 6's check): training
  24,640 of 24,640, validation 2,200 of 2,200.
- validation P gold plans built in view 2 from view 1's gold and the annotations: 1,300; run by the
  executor on view 2's register values to the example's expected output: 1,300 of 1,300.
- `SMatrixPlanVerifier` accepts validation P gold plans: view 0 1,300, view 1 1,300, view 2 1,300, each of 1,300.
- gold plans that read a register more than once: view 1 0, view 2 0, each of 1,300. With
  their first register-reading step repeated (a valid re-read): 1,300 of 1,300 accepted.
- synthetic violations, one rule planted in each: 9,040 planted; refused for the planted rule:
  Parse 1,300 of 1,300;
  Register 1,300 of 1,300;
  Input 1,300 of 1,300;
  Whole 1,300 of 1,300;
  Type 1,240 of 1,240;
  Arity 1,300 of 1,300;
  Step 1,300 of 1,300;

## The anti-vacuity floor on validation

W0_Seam's cue table built from the training split, keyed in view 1 (as W0_Seam pinned it) and in view 2 (the view-2
register kinds where they stand), each answering in its own view. "Right" is the gold output exactly.

| category | requests | view 1: sure | view 1: right | view 2: sure | view 2: right |
|---|---:|---:|---:|---:|---:|
| K | 60 | 59 | 59 | 59 | 59 |
| O | 240 | 240 | 240 | 240 | 240 |
| P | 1,300 | 643 | 642 | 903 | 902 |
| U | 600 | 564 | 564 | 600 | 600 |
| all | 2,200 | 1,506 | 1,505 | 1,802 | 1,801 |
