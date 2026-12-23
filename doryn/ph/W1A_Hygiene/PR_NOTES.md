# W1A_Hygiene: notes for the merge and for later waves

Experimental (ph/README.md): nothing here is pre-registered, examined or shipped, and nothing in the engine calls it.
The reading rule below was written on 2026-12-23 before definitions (i) to (iii) were first measured, and is committed
before any results file.

## How Rule 3's measurements will be read (fixed before they were run)

Rule 3 is measured here, never enforced. A definition is read against two bars, set before its numbers existed:

- **Bar V (validation, plans-only):** it fires on at most 1% of the plans the lookup answers correctly on Pass 2's
  validation split (at most 6 of W0's 642). A definition that misses bar V is "too broad for plans-only use".
- **Bar E (external rows, only when `DORYN_EXTERNAL_CSV` is set):** on the 505 legal plans it catches at least 9 of
  the 18 wrong sure rows and fires on at most 10 of the 40 right ones. A definition that meets bar V and misses bar E
  is "safe but weak".
- A definition that meets both is "a candidate for a later wave's plans-only route". Nothing here adopts it.
- Replies are reported beside plans and carry no bar (plans-only is the expected policy).

What was known when the bars were set: W0's pinned figures for definition 0 on validation (0 of 642 right plans, 23 of
564 right questions), and the scratch harness's figures for a variant of definition 0 that used every cue word rather
than leading ones (13 of the 18 wrong external rows, 18 of the 40 right). Definitions (i) to (iii) had not been run.

The bars are code: `Rule3Bars` in `src/HygieneMeasurement.cs` (`MaxRightPlanFiresPercent = 1`, `MinWrongCaught = 9`,
`MaxRightFired = 10`).

## Rule 3's definitions, as built (`src/Rule3.cs`, `src/Rule3Lexicon.cs`, `src/WordVariants.cs`)

Words are lower-case runs of `[a-z0-9]` with an optional `'` ending. Training means Pass 2's training split read
through `PhData` (24,640 requests); validation is Pass 2's validation split (2,200). Nothing else of Pass 2 is read.

- **Clauses.** A request's masked text (W0's `CueReader`, view 1) is cut at every register, at `, ; : . ! ? ( )` and
  at a dash with a space on each side. A clause is *matched* when a word in it starts inside a span that some cue's
  pattern (`PlanGuards.CuePattern`) matches.
- **Frame words**: words of training that stand in an unmatched clause. **Cue words**: the fixed words of every cue
  plus `DataSources.CueWords`. **Operation words**: cue words that are never frame words (108 of 138).
- **(0)** `CueTable.Unexplained` (W0), unchanged.
- **(i)** any word of the raw request, values included, that no training request holds.
- **(i′)**, added: as (i), outside the registers only. (i) fires on every validation request because the values are
  fresh; (i′) separates the words from the values.
- **(ii)** an unseen word outside the registers that is not filler: it stands in a matched clause or in a clause that
  holds an operation word. Filler is any word in a frame clause (one no cue reaches and with no operation word).
- **(iii-a)** an unmatched clause that holds an operation word. **(iii-b)** a candidate unknown verb: an unseen word
  outside the registers that is a misspelling (optimal string alignment distance 1, both words of 4 letters or more)
  or an inflection (`-s -es -d -ed -ing`, `y → ies/ied`, a dropped final `e`, a doubled final consonant) of a cue
  word. **(iii)** is (iii-a) or (iii-b); both halves are reported.
- `Rule3Policy.ShouldAsk(finding, definition, scope, answer)` applies a definition to plans only
  (`Rule3Scope.PlansOnly`, an answer whose `kind` is `actions`) or to replies as well. The results report both scopes.

## The 18 wrong sure rows: labels (`src/Misroutes.cs`)

Checked in this order, the first that holds wins:

1. `negation`: a negation word (not, no, never, don't, dont, without, except, skip) with a cue word within the next
   three words of its clause.
2. `spurious_cue`: a cued role whose action is absent from the gold plan (or that has no action).
3. `misspelled_cue_word`: a gold action no cue reached, and an unseen word of the request that is a misspelling of one
   of that role's cue words.
4. `inflected_cue_word`: as 3, with an inflection of the first word of one of that role's cues.
5. `unknown_cue_synonym`: a gold action no cue reached, with neither of the above.
6. `other`: no gold action was missed and no cue was spurious.

## Public API (namespace `Doryn.PostHorizon.W1A_Hygiene`)

- `HostCapGuard`: `MaxRequestBytes` (= `DataGenerator.MaxRequestBytes`, 200), `Check(string?) → CapVerdict`
  (`Proceed`/`Ask`), `Within(string)`, `Utf8Bytes(ReadOnlySpan<char>, int stopAbove)`, `AskText`, `AskReply`,
  `Answer(string?, Func<string,string>)`. Over the cap it asks; it never throws and never cuts a request. The check
  allocates nothing (tested over five windows).
- `StaleStateHarness.Run(call, valid, traps, same)` → `StaleStateReport` (`Sequences`, `Leaks`, `Clean`), with
  `CallOutcome<T>` (a throw is an outcome) and `ByText` for fingerprint comparison. Controls: `LeakingNormalizer`
  (negative) and `ResettingNormalizer` (positive).
- `SourceScanHelper`: `BrickFiles(brick, "src"|"tests", root?)` through `PhPaths.BrickDirectory`, and
  `Scan(paths, regex)`, which takes only fully qualified, existing, distinct paths and throws
  `InvalidDataException` when fewer than `MinRealLines` (20) non-blank lines were read.
- `ExternalRows.Read(path)` / `Parse(text)`: strict RFC 4180, strict UTF-8, ids 1..N, errors that name record numbers
  and never text. `PlanActions.Of(json)` reads an ActionPlan's action list with `JsonValues.Parse`.
- `Rule3Lexicon`, `Rule3Detector`, `Rule3Finding`, `Rule3Policy`, `WordVariants`, `Misroutes`, and
  `HygieneContext.Load(dataDir?)` / `HygieneMeasurement` (the readings and the markdown the results files hold).

## Shared-file requests

None. Nothing outside `ph/W1A_Hygiene/` was edited or needs to be.

## External rows

The external checks run only when `DORYN_EXTERNAL_CSV` names the owner's CSV. Without it,
`TheExternalRowsReproduceTheScratchHarnessWhenTheyAreNamed` checks that the variable is unset and asserts no external
number, so CI (which has no CSV) passes it without reading external rows. With it, the test pins the counts, the 18
row numbers, the labels and each definition's fires, and checks that no report quotes a row's request or answer.
Committed files carry row numbers, labels and counts only; the full table of the 18 is kept outside the repository.

## Departures from the card, and why

1. **Labels.** The card offered `unknown_second_verb`, `unknown_cue_synonym`, `negation`, `other` "or a better label
   if the rows demand it". `unknown_second_verb` is split into `misspelled_cue_word` and `inflected_cue_word`, because
   the unknown word is not always a verb (a misspelled noun names an operation too) and the two need different fixes.
   `spurious_cue` is added because one of the 18 (its lookup answer is a reply) went wrong through a cue the gold plan
   doesn't use, not through a missed one. The label definitions were written after the 18 rows had been read, so they
   describe those rows; they were not set in advance.
2. **(ii) and (iii) were designed after the 18 external rows had been read** (classifying them needed that), and
   the draft's external figures were seen before this commit. They were not revised after that: the definitions
   measured are the first ones built. Their external catch counts are therefore optimistic, and bar E is a weaker
   test for them than for (0). Revisions explored on validation only (cue heads as operation words; variants only in
   unmatched clauses) are not built and not reported as results; a later wave that wants one should pre-register it.
3. **(i′) added** beside (i), and (iii) reported as (iii-a), (iii-b) and their union, as above.
4. **The 16 conflicted rows** are pinned from the owner's flags (`ExternalRows.ConflictedAsks`), not re-derived; the
   test checks they are all asks and none is a legal plan. The 45 four-step plans are re-derived and checked against
   the flags' list.
5. **Results** are written as `ph/W1A_Hygiene/results/<name>_run1.md` (commit 2), as BRIEF_COMMON says.
