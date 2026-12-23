# W1E_View2AndEval: notes for the merge and for later waves

EXPERIMENTAL (`ph/README.md`): outside PATHWAY.md's matrix, never examined or shipped. Request view 2 (PATHWAY §12,
2026-12-21, R5, R6 and R7) built standalone, a verifier for plans against their registers, the checks Pass 3's held
splits would need (`PASS3_SPLIT_SPEC.md`, a draft for the owner), and the reply head's inventory. The engine's
extractor, tokenizer and model are unchanged; nothing here trains or decodes.

## Readings fixed before any run (2026-12-23)

Written before this brick's code read Pass 2's data. Each is what PATHWAY §12 (2026-12-21, "Tier 2, the data and request
view 2") or the generator's construction implies; the results files read their measurements against these.

1. R6: every validation P request whose gold `math.eval` reads the `expr` slot (the eval, eval-prefix and
   rev-eval-prefix families, 3 × 20 = 60) has that expression captured whole as one R6 register (60 of 60), from
   "Every numeric expression (1,020 gold plans) becomes an R6 register". No R6 register outside an `expr` slot.
2. R5: a request has a separator register exactly when it has a `sep` or `sep2` slot, one register a slot.
3. R7: a request has a list register exactly when it has a `parts` or `numbers` slot; one list a slot, with the slot's
   items in order.
4. The view-2 analogue of gate 6's check (the extractor's spans against the generator's annotations) holds on every
   training and validation example (24,640 and 2,200).
5. `SMatrixPlanVerifier` accepts every validation gold plan in views 0, 1 and 2 (1,300 each) and refuses every
   synthetic violation, each for the rule it plants.
6. Register renaming and declaration-order shuffles change no verdict and no lookup key (0 changes).
7. Pass 2 training against validation: 0 shared ids, 0 shared prompts, 0 shared 4-gram requests (Pass 2's generator
   redrew against them, PATHWAY §12, 2026-12-14). Templates are reported, with no threshold.
8. The reply inventory is 25 texts: 22 fixed and 3 templates with two slots (REPO_MAP §4).

All eight hold and are tests in commit 1. Disclosure: while writing the code I printed the reports' text to a scratch
console (outside the worktree) before commit 1; no reading above was changed after that, and the results files were
written only after commit 1.

## Public API (namespace `Doryn.PostHorizon.W1E_View2AndEval`)

- `View2Extractor.Of(string) → View2` (throws `View2RefusedException` over 200 UTF-8 bytes), `TryOf`, `Restore(text,
  registers)`, `Encode`, `TypeOf(kind, value)`, `Separators`, `SeparatorLeads`, `ListGaps`, `MaxRegisters` (16),
  `MaxRequestBytes` (200), `Version` (2). `View2(Request, Registers, Text)` with `Restore()` and `Describe()`;
  `V2Register(Index, Kind, Start, Length, Text, Value, Members)` with `Input`, `TextInput`, `IsJson`, `IsList`,
  `Type`; `V2Kind { Json, Quoted, Run, Number, Path, Separator, List }`.
- `View2Data`: `FormOf(slot) → Slot2`, `Disagreement(example, view, separators)` (the view-2 gate-6 check),
  `Gold(example, family, view1Output, view1, view2)` and `GoldOf(data, example)` (gold in view 2 from view 1's gold and
  the annotations), `Run(plan, view, validator, executor)` (runs a view-2 plan as Tier 2 would, dry).
- `SMatrixPlanVerifier.Verify(planText | steps, registers, registry) → PlanVerdict(IsActions, Findings, Reads, ReReads)`,
  `Declare(RequestView | View2)`, `RegisterInput(name)`; `RegisterDecl(Index, Type, IsList, Integral)`;
  `PlanRule { Parse, Register, Input, Whole, Type, Arity, Step }`. `Reads` is the S-matrix: one row a step, one column a
  declared register, each cell a count of reads.
- `Violations.Plant(gold, registers, registry)`, `ReRead(gold)`, `Refusals(data, examples)`.
- `Pass3SplitAuditor`: `Overlap(train, held) → SplitOverlap`, `Prompt`, `Template`, `Renaming(cases, key, registry,
  seed, renamings) → RenamingReport`, `Rename`, `RenamePlan`, `TypedKey`, `Permutation`, `Chernoff`, `Structure`,
  `Dbca(trainOutputs, heldOutputs, replies) → Divergence`, `UnseenCues`, `FrameTokens`, `CueWordUse`.
- `View2Lookup.Read(reader, guards, request, view)` (a W0_Seam `Reading` with view-2 keys), `Floor(data, train, held,
  gold2)`.
- `ReplyInventory.Of(sources)`, `Entries`, `Decompose(text)`, `Write(id, first, second)`, `Fixed`, `Templates`,
  `FilledCount`, `SlotNames`.
- `Reports.View2Run(data)`, `SplitAudit(data)`, `WriteNew(data, directory)` (new files only, through `AtomicFile`).

## What W2B needs to wire view 2 behind `--request-view 2`, view 1 unchanged bit for bit

Each item is a change to a shared file, so it is W2B's to make; none is made here.

1. `src/Doryn.Core/Automation/Planning/Registers.cs`: `RequestView.Of(request, version)` gains version 2, dispatched
   to a new extractor class beside `RegisterExtractor` (a port of `View2Extractor`'s `Scan`, `RunAt`, `SeparatorAt`
   and `Merge`), so `RegisterExtractor` and version 1's path are untouched. `RegisterExtractor.Version` stays 1.
2. `Register` needs to carry view 2's facts without changing view 1's: a `Kind` (or `IsList`, `IsRun`,
   `IsSeparator`) and, for a list, its `Members`. Types stay the five `RegisterType`s: a run and a separator are
   `String`, a list is `Array` with `IsList`. `Register.IsJson` must be false for a list (no `_text` input).
3. SPEC §6.1a's offering, everywhere it is computed (`AdHocChain.CheckRegisters`, the JSON mask's and B-16's schema
   mask's register offers): a list register only as the whole value of an `array` parameter, never to `any`, array
   items or object members (PATHWAY: "rule 1's arrays keep their type"). `SMatrixPlanVerifier.Takes` is the rule as
   built here; the tests in `tests/DataTests.cs` (`TypesFollowTheMask`) are its cases.
4. `DataGenerator.InView(example, 2)`: gold from the annotations as `View2Data.Gold` does it (each view-1 register to
   the view-2 register with its span; an array of a whole list's members in order to the list; `"$expr"`, `"$sep"`,
   `"$sep2"` parameters to the register at the slot's span; the scale form stays written out under G1). On Pass 2's
   validation this gold runs to the expected output on 1,300 of 1,300.
5. Gate 6: extend the annotation check to view 2 with `View2Data.Disagreement`'s rules. It also enforces PATHWAY's
   generator refusals, since any register outside an annotated value is a disagreement.
6. Weights format 1.1: `request_view` = 2 in the header, a new pinned fixture (`format-1.1-view2.dwt`), checkpoint
   and `doryn train --request-view 2`; a model with view 1 or 0 is written byte for byte as now.
7. The 200-byte guard: W1A builds the shared one. When it lands, `View2Extractor.Refusal` (private) should call it and
   be deleted; until then the two must agree on "over 200 UTF-8 bytes is refused, exactly 200 is read".
8. A pin that view 1 is unchanged: before and after the wiring, hash `RequestView.Of(r, 1).Text` and every register's
   (start, length, type, compact value) over all training and validation requests; the hashes must be equal.
   `Reports.SameAsView1` reads view 2 as view 1 on 17,840 of 24,640 training and 1,708 of 2,200 validation requests,
   exactly those where no R5, R6 or R7 register occurs.
9. The tokenizer needs nothing: view 2's text uses view 1's `$N` and `$$`.

## What Pass 3 needs

- `PASS3_SPLIT_SPEC.md`, for the owner's dated §12 entry: the five overlap checks with templates added, the renaming
  and shuffle check, D_A and D_C with DORYN's atoms and compounds, an unseen-cue held split, a held-frame count read
  from a measured spread, the anti-vacuity floor scored first, and a structured reply head.
- `data write|check --pass 3` would call `Pass3SplitAuditor.Overlap`, `Renaming` and `Dbca` (or their ports) and record
  their counts in the manifest, as Pass 2's audit does.
- The reply head's targets: `ReplyInventory.Decompose` for every reply; `Write` for decoding.
- `Example` records no layout (frame) id, and templates vary with objects and fillers (P: 1,283 distinct of 1,300 on
  validation), so held frames can't be counted from the data files. Pass 3's generator should write a layout id per
  example (a new field in the data files, a shared-file change for that pass) so the redraw spread can be measured per
  frame (`PASS3_SPLIT_SPEC.md` §4).

## Requests for shared files

None is needed to merge this brick: it adds only `ph/W1E_View2AndEval/`, and the harness finds it by its folder.

## Choices where PATHWAY is silent (each tested, `tests/View2ExtractorTests.cs` unless named)

1. R6's operand is `(* -?digits(.digits)? )*`; the run is the longest chain of operands joined by exactly
   " op "; it needs view 1's number boundaries (start, a space or a comma before; end, a space or `, . ; : ? !` after,
   never a dot before a digit). Unmatched edge brackets are left out as text; if the rest doesn't balance there is no
   run (`ARunIsNumbersAndBracketsJoinedBySpacedOperators`, `WithoutOneSpaceEachSideOrABoundaryThereIsNoRun`,
   `AnUnclosedBracketLeavesTheRunWithoutIt`).
2. R5's lead is a whole word (nothing alphanumeric or `_` before it) followed by exactly one space; the name matches
   ignoring ASCII case and must end its word; "comma" is not a name (`ASeparatorNameAfterALeadIsOneRegisterHoldingItsSymbol`,
   `ANameWithoutItsLeadOrBoundaryStaysText`).
3. R7's "string registers" are those of the engine's `String` type: quoted strings, runs and separators. So adjacent
   runs form a list; paths and JSON never join (`RunsAreStringRegistersSoAdjacentRunsFormAList`,
   `ListsNeverMixTypesOrTakePathsOrJson`). No Pass 2 request has adjacent runs or separators joined by a list gap
   (the annotation check reads 0 disagreements).
4. The whole request is scanned; the cap keeps the first 16 merged spans and leaves the rest as text
   (`TheCapAppliesAfterTheMerge`). An unclosed quote ends the scan, as in view 1 (`AnUnclosedQuoteEndsTheScanAsInView1`).
5. "Never absorbed" is read as: a negation word (`don't`, `don’t`, `not`, `never`, as a whitespace word with trailing
   `, . ; : ? !` stripped) outside a quoted string or JSON is never inside a register's span. A quoted value is the
   user's literal and is kept whole, as in view 1 (`NegationWordsAreNeverAbsorbedIntoARegister`,
   `NegationWordsInsertedAnywhereStayText`).
6. A request of exactly 200 UTF-8 bytes is read; 201 is refused whole (`ARequestOver200BytesIsRefusedNotTruncated`).
7. `Restore` places the k-th `$N` as the k-th register by position and refuses any mismatch, so a dropped register is
   an error, never silent (`RestoreRefusesADroppedOrMisnamedRegister`).
8. The verifier: `argN_text` only for JSON registers; `boolean` takes no register; `integer` only an integral number;
   `any`, array items and object members every register but a list (`TypesFollowTheMask`, in `tests/DataTests.cs`).

## Departures from the card, and why

1. **Re-reads.** The card says gold plans read a register more than once. On Pass 2 none does: 0 of 20,800 training
   and 0 of 1,300 validation gold P plans, in view 1 and in view 2 (2026-12-23); the generator's annotated gold reads
   each occurrence once (PATHWAY: the prototype's re-reads were its disagreements). The verifier has no one-to-one
   rule all the same, and its re-read cases are synthetic: each validation gold with its first register-reading step
   repeated (1,300 of 1,300 accepted) and hand-written plans. PATHWAY's guard G1 (not shipped without the owner's
   approval) says "no register fills two parameters"; the verifier checks well-formedness, not G1, so it doesn't
   enforce that either, and on Pass 2's gold G1's rule would never fire.
2. **"math.eval requests."** 140 validation P requests have a `math.eval` step; 80 of them are the scale form, whose
   expression ("total * k") is not in the request, so no register can capture it. The R6 reading is over the 60 whose
   expression is in the request.
3. **The lookup key** in the renaming check is the anti-vacuity floor's three view-2 keys (W0_Seam's key layout with
   view 2's register kinds).
4. **DBCA** counts each atom and compound once per example and leaves out Keysers et al.'s down-weighting of compounds
   that occur mostly inside a larger one.
5. **The results files** are composed by `Reports` and were written once by `Reports.WriteNew`, called from a scratch
   driver outside the worktree (the brick has no command line and may start no process). The test
   `AResultsFileWhenPresentIsWhatTheCodeComputes` recomputes each file and must match it byte for byte.
6. **The roadmap's ≥ 14× held frames** is checked in `PASS3_SPLIT_SPEC.md` §4: its 5.7–9.3-point spreads are not in this
   repository; under its own model 14× suffices only at the low end, and this draft states the count as a function of
   a measured spread.

## Not done

- Nothing is wired into the engine (W2B's), and no Pass 3 split is generated (the owner's §12 entry comes first).
- The unseen-cue split and a compositional split are specified and their checks built, not generated.
- The external rows were not read (W1A's).
