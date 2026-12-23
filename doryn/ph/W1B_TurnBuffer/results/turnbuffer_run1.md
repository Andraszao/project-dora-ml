# W1B_TurnBuffer, run 1: preview work in Serial and Speculative mode

Measured on 2026-12-23 (UTC) at commit `fde1b82`, by `Run1Tests.TheMeasurementStreamCommitsAlikeInBothModes`
with `DORYN_PH_W1B_REPORT` set. Experimental (`ph/`): no model, no training, nothing examined or shipped. Pass 2's held-out
split was not read; the recognizer's counts read training and validation only, through `PhData`.

## 1. The stream

`SyntheticTurns(seed 20261223, 10,000 turns, cancel window 4 frames, Hitstop 3 frames)`, through
`TurnRingBuffer` with `SyntheticPreview` (1 to 4 units of work a preview, by command id) and `CountingEffects`.
Command ids 1 to 48, scopes 0 to 3. Each turn is one case, drawn with the shares below; a perturbation inside
the window lands 1 to 3 frames after the command; turns are separated by 1 to 4 idle frames after the last
one settles, so they don't interact. 100,271 frames in all.

| Case | Share drawn from | Turns drawn | Commits a correct buffer makes |
|---|---|---|---|
| Plain | 30% | 3,007 | 1 |
| Correction | 20% | 2,041 | 1 (the correction) |
| Negation | 10% | 1,000 | 0 |
| Cancel | 5% | 495 | 0 |
| GuardFail | 5% | 470 | 0 |
| Supersede | 5% | 538 | 1 (the second) |
| EscalateApproved | 7% | 652 | 1, after the approval |
| EscalateCancelled | 3% | 291 | 0 |
| DuplicateInHitstop | 10% | 1,022 | 1 |
| DuplicateInStartup | 5% | 484 | 1 |

## 2. Preview work by mode

Discarded work is the preview units thrown away when a rollback (a correction, a cancel, a negation, a guard
failure or a superseding command after a preview) or a drop discarded a preview; the share is discarded units over
all preview units. Commit-frame units are preview units run in the frame that commits (on the commit's own path).

| | Serial | Speculative |
|---|---|---|
| Commits (expected) | 7,744 (7,744) | 7,744 (7,744) |
| Side effects outside Active | 0 | 0 |
| Previews run | 8,035 | 12,579 |
| Preview units | 19,974 | 31,336 |
| Discarded units | 721 | 12,083 |
| **Discarded share** | **3.6%** (721 of 19,974) | **38.6%** (12,083 of 31,336) |
| Rollbacks (events re-simulated) | 291 (582) | 4,835 (9,670) |
| Commit-frame units | 17,684 of 19,974 | 0 of 31,336 |
| Commit checksum | `b73c80deada0cbf6` | `b73c80deada0cbf6` |

Both modes commit the same commands, with the same previews, in the same frames (the test asserts it). The
shares are properties of this synthetic stream, whose perturbation rates were chosen, not observed: they say how
the two modes trade work for latency on it, not what a conversation would cost. The earlier prototype's
48-58% is its own number, not a target here.

## 3. Time (PROXY_WALL_CPU)

Wall-clock milliseconds for the whole stream, measured with `Stopwatch` in the xunit process on a shared 4-core
container where other agents' builds may have been running: a proxy for CPU cost, three repetitions interleaved Serial, Speculative, after
one unreported warm-up of each. Not asserted anywhere.

| Mode | Rep 1 | Rep 2 | Rep 3 |
|---|---|---|---|
| Serial | 10.00 ms | 11.24 ms | 10.67 ms |
| Speculative | 12.87 ms | 10.75 ms | 11.33 ms |

## 4. The default recognizer on Pass 2's requests

`WordListRecognizer.Default` over every request of Pass 2's training and validation splits, in request view 0
(the raw request), through `PhData`. Each request is a single turn with nothing pending, so a primary Negation,
Cancel or Correction is a false drop (a host that pushed it would drop a valid request), and a primary Escalation
a false hold (it would ask for an approval: safe, but a question too many). PR_NOTES.md registered the reading
before this run: W2A may use the default lists unchanged only if false drops are 0 on both splits.

| Split | Category | Requests | Negation | Correction | Cancel | Escalation | None |
|---|---|---|---|---|---|---|---|
| training | P | 20,800 | 0 | 2 | 0 | 0 | 20,798 |
| training | U | 2,640 | 0 | 0 | 0 | 0 | 2,640 |
| training | O | 960 | 0 | 0 | 0 | 0 | 960 |
| training | K | 240 | 0 | 0 | 0 | 0 | 240 |
| validation | P | 1,300 | 0 | 0 | 0 | 0 | 1,300 |
| validation | U | 600 | 0 | 0 | 0 | 0 | 600 |
| validation | O | 240 | 0 | 0 | 0 | 0 | 240 |
| validation | K | 60 | 0 | 0 | 0 | 0 | 60 |

False drops on both splits together: **2** of 26,840 requests.
The registered bar (0) is not met: W2A may not use `TurnLexicon.Default` unchanged.
The false drops by example id: `train/lower/0105` (training, Correction), `train/lower/0235` (training, Correction).
These counts describe word lists over a generated, closed set of phrasings; they say nothing about phrasings
outside Pass 2's lexicon and fragments.

## 5. The arena on a seeded operation stream

`ArenaStream.Run(seed 20261223, 200,000 operations)`, once on keys 0 to 95 (more keys than the 64 slots: under
pressure) and once on keys 0 to 15 (the load never reaches 80%). 55% writes (5% of them protected, 10% derived,
10% filler), 20% reads, 8% restores in Startup (half of them of the last key superseded), 5% seals, 5% promotions,
2% idle flags, 5% releases (protected or not: the host's explicit act), and a poll after each.

| | 96 keys | 16 keys |
|---|---|---|
| Protected entries lost without a release | 0 | 0 |
| Trigger wakes (of 200,000 polls) | 53,575 (26.8%) | 26,626 (13.3%) |
| Inserted / hits / superseded | 51,613 / 14,667 / 15,174 | 9,138 / 25,193 / 47,124 |
| Evicted / refused as protected / refused full | 46,438 / 28,178 / 0 | 0 / 28,177 / 0 |
| Restored / purged / dropped from the quarantine ring | 3,536 / 11,468 / 5 | 6,618 / 36,145 / 2,119 |
| Promotions accepted / refused | 5,120 / 253 | 8,527 / 672 |
| Releases | 5,412 | 9,238 |

A wake digests: it evicts unprotected entries until the load is below 80%, so under pressure the trigger wakes
again once the load climbs back to 52 (or for two superseded keys, or the idle flag). On 16 keys the load never
reaches 52, so every wake there is for superseded keys or the idle flag.

## 6. What this does not show

- Nothing about a model: the buffer and the arena run no model, and no request here reached the engine.
- The discarded share is a function of the synthetic stream's chosen rates; another stream gives another share.
- The times are wall time on a shared machine (PROXY_WALL_CPU), three repetitions; they rank nothing.
- The recognizer's counts cover Pass 2's generated phrasings only; real turns will hold idioms the lists miss.
