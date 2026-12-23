# W1C_TeachCache, run 2 (2026-12-23): the fenced code

EXPERIMENTAL (`doryn/ph/README.md`): outside `PATHWAY.md`, never examined. Nothing here is an accuracy of a model;
the shipped weights are untrained and no model was decoded. Measured on 2026-12-23 at commit `4223ba4` (run 2's first
commit), `dotnet test` on the ph test project, Release, filter `Brick=W1C_TeachCache`: 89 of 89 tests passed (run 1:
72 of 72; the 17 new ones are the fence's). Every count is deterministic (seeded `SplitMix64`, no clock) and printed by
the test named with it.

**What changed.** Run 1's negative controls were internal constructor flags, reachable from any brick's code, since
every brick compiles into one library. Since `4223ba4` the checks are a struct type argument (`IAnswerChecks`, static
members), the library holds one implementation (`SafeChecks`), the public `VersionedS3Fifo<TValue>` and
`NearIndex<TValue>` are its instantiations, and the controls are structs under `tests/` (`NoVersionCheck`,
`NoExactCheck`) that run the same compiled code with one check removed (`PR_NOTES.md`, run 2).

**The bar**, written in the tests' doc comments in `4223ba4`, before this file: every run-1 count comes back exactly.
Met: each number below is the same in both runs, and from run 2 the tests pin them, so a change now turns them red. A
pin proves reproduction only; run 1's own bars stay beside it, unchanged. Each cell reads "run 1 · run 2".

## 1. Scan poisoning: S3-FIFO against a plain LRU

`ScanPoisonTests.AScanDoesNotFlushTheHotSetAsItFlushesAnLru`, the trace of run 1 (34,000 requests, 24,000 hot; the
default 64 KiB cache, 775 answers; the tests' LRU holds as many).

| seed | policy | hot hits / 24,000 | hot misses | hot hits after warm-up / 20,000 | top-50 hot keys resident after the last burst | scan hits / 10,000 |
|---|---|---|---|---|---|---|
| 1 | S3-FIFO | 23,702 · 23,702 | 298 · 298 | 19,955 · 19,955 | 50 · 50 | 0 · 0 |
| 1 | LRU | 21,926 · 21,926 | 2,074 · 2,074 | 18,125 · 18,125 | 0 · 0 | 0 · 0 |
| 2 | S3-FIFO | 23,708 · 23,708 | 292 · 292 | 19,966 · 19,966 | 50 · 50 | 0 · 0 |
| 2 | LRU | 21,908 · 21,908 | 2,092 · 2,092 | 18,108 · 18,108 | 0 · 0 | 0 · 0 |

S3-FIFO's own counters: seed 1, promotions 145 · 145, quick demotions 10,021 · 10,021, ghost hits 54 · 54, main
evictions 0 · 0; seed 2, 141 · 141, 10,015 · 10,015, 58 · 58, 0 · 0. Run 1's bars (hot misses at most half the
LRU's, at least 45 of the top 50 kept, the LRU at most 5, no scan hit): met on both seeds, as in run 1.

## 2. Forced key collisions

`CacheGuardTests.AForcedKeyCollisionNeverServesAnotherRequestsAnswer`: 1,000 pairs of different canonical texts under
one 128-bit key.

| | misroutes / 1,000 | overwrites of a live answer / 1,000 | hits on a key equal in one half only / 2,000 |
|---|---|---|---|
| verified (the public `VersionedS3Fifo<string>`) | 0 · 0 | 0 · 0 | 0 · 0 |
| control without the exact check (run 1: `verify: false`; run 2: `NoExactCheck`) | 1,000 · 1,000 | 1,000 · 1,000 | 0 · 0 |

The near index's whole-hash SimHash collision (`NearIndexTests.ASimHashCollisionOfEveryBitDoesNotMisroute`) answers
each text with its own value verified, and the other's with the control, in both runs.

## 3. Staleness after a version bump

| trace | requests | versioned: served | versioned: stale | control without the version check: served | control: stale |
|---|---|---|---|---|---|
| cache alone: 300 keys, 19 bumps (`AVersionBumpLeavesNoStaleAnswer`) | 20,000 | 15,324 · 15,324 | 0 · 0 | 19,574 · 19,574 | 10,863 · 10,863 |
| cache in front of the teach store: 6 phrases, 19 edits (`AnEditInvalidatesTheCacheInFrontOfTheStore`) | 3,000 | 2,880 · 2,880 | 0 · 0 | 2,994 · 2,994 | 964 · 964 |

The control was run 1's `checkVersion: false` and is run 2's `NoVersionCheck`.

## 4. Near hits on Pass 2's validation split

`NearHitMeasurementTests`: Pass 2's 24,640 training requests (24,398 distinct view-1 texts) in a near index, asked
with each of the 2,200 validation requests in view 1; the same counts in both runs. The verified index (the public
`NearIndex<string>`) answers 0, from another text 0 and wrong 0 at every radius, in both runs. The control without the
verifier (run 1: `verify: false`; run 2: `NoExactCheck`, so the nearest entry answers):

| radius (bits of 128) | control answered | from another text | wrong |
|---|---|---|---|
| 0 | 0 · 0 | 0 · 0 | 0 · 0 |
| 4 | 0 · 0 | 0 · 0 | 0 · 0 |
| 8 | 0 · 0 | 0 · 0 | 0 · 0 |
| 16 | 1 · 1 | 1 · 1 | 0 · 0 |
| 24 | 108 · 108 | 108 · 108 | 59 · 59 |
| 32 | 1,310 · 1,310 | 1,310 · 1,310 | 898 · 898 |
| 48 | 2,200 · 2,200 | 2,200 · 2,200 | 1,635 · 1,635 |
| 64 | 2,200 · 2,200 | 2,200 · 2,200 | 1,635 · 1,635 |
| 128 | 2,200 · 2,200 | 2,200 · 2,200 | 1,635 · 1,635 |

Run 2 changed how `Find` picks its answer (the nearest entry that passes the exact check, where run 1 took the exact
entry, or the nearest under the flag); these counts are the check that the answers did not change. Run 1's moved bar
(section 4 of run 1) is unchanged and still disclosed there.

## 5. Allocation on the hot paths

0 bytes · 0 bytes on the test thread (`GC.GetAllocatedBytesForCurrentThread`, the fewest of up to six windows after a
warm-up), asserted equal to 0 by `TheCacheAllocatesNothingPerOperation` (the public cache, now compiled with its
checks as a struct type argument: 10,000 lookups with `TryGet`, `Put`, `Where` and 4 `Advance`s per window while
promotions, demotions, ghost hits, main evictions and stale refusals all happen) and `TheIdHotPathsAllocateNothing`.
No speed was compared with a `Dictionary` or with run 1's code, and none is claimed.

## 6. The teach store's report

The synthetic batch of `StoreTests.cs` (made-up words; the owner's external rows were not read) gives the same 15
conflicts by row and kind in both runs, as pinned since run 1: duplicate 1, contradicting_target 2, malformed 7,
unknown_role 1, not_scope_free 1, lexicon_collision 1, rereads_training 1, derived 1, with 2 clean rows; the store's
version stays 0. The store's code is unchanged in run 2; its index is the public `NearIndex<TaughtPhrase>`.

## 7. The fence (new in run 2)

- `FenceTests.NoBricksSourceCanSkipACheck`: 38 source files under `ph/*/src` in 6 folders (`W0_Seam`, `W1A_Hygiene`,
  `W1B_TurnBuffer`, `W1C_TeachCache`, `W1D_LossMask`, `W1E_View2AndEval`); each of the fence's four lines found once;
  no line names the interface elsewhere, and no constructor of the cache or the index takes a `bool`.
- `AMadeUpSourceThatCouldSkipACheckIsRefused`, the negative controls: 13 of 13 made-up sources, each put in a made-up
  brick's `src/` beside the real tree, refused there and only there: a lax implementation, an alias, a derived
  interface, a generic pass-through, a verbatim `@` name, a short and a long Unicode escape in the name, a zero-width
  space and a soft hyphen in the name, a declaration after U+2028 inside a `//` comment, a mention in a comment, and
  run 1's cache and index flag constructors (the second over two lines).
- `TheFencesOwnLinesCountOnlyOnceAndOnlyInTheirOwnFiles`: an allowed line in another file, a second copy in its own
  file, code after it on its line, and a scan without `AnswerChecks.cs` are each refused.
- `AFileIsReadInTheEncodingItsByteOrderMarkNames`: UTF-8, UTF-16 (both byte orders) and UTF-32 files with a mark are
  read as the compiler reads them; a file of invalid UTF-8 without one makes the read throw.

## 8. Planted bugs

`./ph/bricks.sh --self-test W1C_TeachCache`, run on the files committed as `4223ba4` (no file changed between the run
and the commit): 34 of 34 planted bugs caught, every mutant compiled (run 1: 27 of 27). Of the 27 from run 1, the four
whose text moved were rewritten to plant the same bug at the same place. The 7 new ones: a lax struct in a file that
had none (bug 28), the public cache bound to a lax struct (29), the public index bound to one through a derived
interface (30), a lax struct behind an alias (31), run 1's flag constructor back on the public index (32), and
`SafeChecks` weakened in its version check (33) and its exact check (34). Bugs 28, 31 and 32 change nothing any other
test reads, so the source scan is what caught them: it reads the tree it was built from, the self-test's scratch copy.
