# W1C_TeachCache, run 1 (2026-12-23)

EXPERIMENTAL (`doryn/ph/README.md`): outside `PATHWAY.md`, never examined. Nothing here is an accuracy of a model;
the shipped weights are untrained and no model was decoded. Measured on 2026-12-23 at commit `c16d853` (this brick's
first commit), `dotnet test` on the ph test project, Release, filter `Brick=W1C_TeachCache`: 72 of 72 tests passed.
Every count below is deterministic (seeded `SplitMix64`, no clock) and printed by the test named with it. The bars
were written in the tests' doc comments before this file existed; one bar was moved after a first look (section 4).

## 1. Scan poisoning: S3-FIFO against a plain LRU

`ScanPoisonTests.AScanDoesNotFlushTheHotSetAsItFlushesAnLru`. Trace: a hot set of 200 keys drawn Zipf(1) (integer
weights 2^32 / rank), 4,000 warm-up requests, then 10 rounds of a burst of 1,000 keys requested once each (10,000
scan keys in all, all distinct) followed by 2,000 hot requests: 34,000 requests, 24,000 of them hot. The cache is the
default 64 KiB `VersionedS3Fifo` (775 answers: 78 small, 697 main; 697 ghosts); the LRU (test code only) holds the
same 775 answers.

| seed | policy | hot hits / hot requests | hot misses | hot hits after warm-up / 20,000 | top-50 hot keys resident after the last burst | scan hits / 10,000 |
|---|---|---|---|---|---|---|
| 1 | S3-FIFO | 23,702 / 24,000 | 298 | 19,955 | 50 / 50 | 0 |
| 1 | LRU | 21,926 / 24,000 | 2,074 | 18,125 | 0 / 50 | 0 |
| 2 | S3-FIFO | 23,708 / 24,000 | 292 | 19,966 | 50 / 50 | 0 |
| 2 | LRU | 21,908 / 24,000 | 2,092 | 18,108 | 0 / 50 | 0 |

S3-FIFO's own counters: seed 1, 145 promotions from small to main, 10,021 quick demotions to the ghost list, 54
ghost hits, 0 main evictions; seed 2, 141, 10,015, 58 and 0. At least 200 hot misses on either policy are the first
request of each hot key.

Bars (set before the run): S3-FIFO's hot misses at most half the LRU's (298 vs 2,074 and 292 vs 2,092: met), at least
45 of the top 50 kept (50 and 50: met), the LRU at most 5 (0 and 0: met), no scan hit (met). Two runs with seed 1 give
the same digest of counts and residences (`TwoRunsWithOneSeedGiveTheSameResult`).

## 2. Forced key collisions

`CacheGuardTests.AForcedKeyCollisionNeverServesAnotherRequestsAnswer`: 1,000 pairs of different canonical texts put
under one 128-bit key (both 64-bit halves equal).

| | misroutes (the other text's answer served) | overwrites of a live answer | hits on a key equal in one half only (2,000 asked) |
|---|---|---|---|
| verified (the shipped constructor) | 0 / 1,000 | 0 / 1,000 | 0 |
| control, verifier off | 1,000 / 1,000 | 1,000 / 1,000 | 0 |

The near index has the same guard: a genuine SimHash collision of all 128 bits (two texts with the same words in
another order, bigrams) answers each text with its own value verified, and the other's with the control
(`NearIndexTests.ASimHashCollisionOfEveryBitDoesNotMisroute`).

## 3. Staleness after a version bump

| trace | requests | versioned: served, stale | control, version check off: served, stale |
|---|---|---|---|
| cache alone: 300 keys, 19 bumps, 30 answers changed at each (`AVersionBumpLeavesNoStaleAnswer`) | 20,000 | 15,324 served, 0 stale | 19,574 served, 10,863 stale |
| cache in front of the teach store: 6 phrases, an edit every 150 lookups, 19 edits (`AnEditInvalidatesTheCacheInFrontOfTheStore`) | 3,000 | 2,880 served, 0 stale | 2,994 served, 964 stale |

## 4. Near hits on Pass 2's validation split

`NearHitMeasurementTests`: Pass 2's 24,640 training requests (24,398 distinct view-1 texts) in a `NearIndex`, each
with its gold output in register form, asked with each of the 2,200 validation requests (view 1). "Answered from
another text" means the answer came from an entry whose text isn't the asked one; "wrong" means its output isn't the
asked request's gold output.

| radius (bits of 128) | verified: answered / from another text / wrong | control (nearest entry): answered / from another text / wrong |
|---|---|---|
| 0 | 0 / 0 / 0 | 0 / 0 / 0 |
| 4 | 0 / 0 / 0 | 0 / 0 / 0 |
| 8 | 0 / 0 / 0 | 0 / 0 / 0 |
| 16 | 0 / 0 / 0 | 1 / 1 / 0 |
| 24 | 0 / 0 / 0 | 108 / 108 / 59 |
| 32 | 0 / 0 / 0 | 1,310 / 1,310 / 898 |
| 48 | 0 / 0 / 0 | 2,200 / 2,200 / 1,635 |
| 64 | 0 / 0 / 0 | 2,200 / 2,200 / 1,635 |
| 128 | 0 / 0 / 0 | 2,200 / 2,200 / 1,635 |

No validation request's view-1 text occurs in training, so the verified index answers none of them, and never from
another text (its bar, unchanged: met). Without the verifier, a near hit within 48 bits answers every request from
another text, and 1,635 of 2,200 (74.3%) of those answers are another request's output.

**A moved bar, disclosed.** The control's bar was first "misroutes within 16 bits". The first look (2026-12-23) found
1 near hit within 16 bits, with the right output, so the test failed on its control; the bar was moved to the nearest
entry at any distance (128 bits, wrong outputs > 0) and the radii widened, before commit `c16d853`. The verified
index's bar was not moved.

## 5. Allocation on the hot paths

0 bytes allocated on the test thread (`GC.GetAllocatedBytesForCurrentThread`, the fewest of up to six windows after a
warm-up, stopping at a clean one) for:

- the cache: 10,000 lookups (each a `TryGet`, a `Put` on a miss and a `Where`) over 2,000 keys, with 4 version
  advances per window, during which promotions, demotions, ghost hits, main evictions and stale refusals all happened
  (`TheCacheAllocatesNothingPerOperation`);
- the ids: 4,000 iterations of `Uuid7Builder.Next`, `Hash128.Of`, two `SimHash128.Of`, `Distance`, `CompareTo`,
  `==`, `Admits` and `GetHashCode` (`TheIdHotPathsAllocateNothing`).

No speed was compared with a `Dictionary`, and none is claimed.

## 6. The teach store's report

The synthetic batch in `StoreTests.cs` (made-up words; the owner's external rows were not read) has 17 records:
2 clean rows and 15 conflicts, reported row by row as duplicate 1, contradicting_target 2, malformed 7 (a capital,
a quote inside a field, 2 fields, derived "yes", an empty line, a phrase over 200 bytes, a quote never closed),
unknown_role 1, not_scope_free 1, lexicon_collision 1, rereads_training 1, derived 1. The batch teaches nothing and
the store's version stays 0; the same batch gives the same report byte for byte.

## 7. Planted bugs

`./ph/bricks.sh --self-test W1C_TeachCache`: 27 of 27 planted bugs caught (`mutations.txt`), on the code of
`c16d853`.
