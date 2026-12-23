# W1B_TurnBuffer: PR notes

A host-layer turn buffer and turn memory for DORYN, built 2026-12-23 for post-horizon Wave 1 from the card's inline
spec (EnergyArena's P3 and P9 were not attached; nothing was ported, only the behaviour the card describes).
Experimental (`ph/`): no model, no training, nothing pre-registered in PATHWAY, examined or shipped.

The engine stays stateless per request (`doryn/CLAUDE.md`, "Stateless requests"). Both structures here are state
*between* requests, so they belong in a host in front of the engine (W2A's experimental route). Nothing in the engine
references them, and they reference no engine type except `Doryn.Tensors.SplitMix64` (in the synthetic stream only).

## Shared-file requests

None. The brick needs no change outside `ph/W1B_TurnBuffer/`.

## Public API (namespace `Doryn.PostHorizon.W1B_TurnBuffer`)

### `TurnRingBuffer` (the frame state machine and its ring)

| Member | What it does |
|---|---|
| `new TurnRingBuffer(TurnBufferOptions, ITurnPreview, ITurnEffects)` | Options are refused (never clamped) out of range: window 1 to 1,024 frames, Hitstop 0 to 1,024 |
| `long Push(in TurnEvent e)` | Records an event for the coming tick; returns its sequence number. Past 16 unprocessed events the oldest are overwritten, nothing thrown, nothing allocated. Throws only if called from inside a tick (a preview or a commit pushing back) |
| `void Tick()` | One frame: applies the pushed events in order, then lets the pending command commit (window closed, no hold) or Hitstop end |
| `void Reset()` | Forgets the ring, the state, the snapshot, the counters and the frame: call it between sessions |
| `Phase`, `Frame`, `HasPending`, `Pending`, `HoldOpen` | The state now |
| `Counters` | `TurnCounters`: commits, cancels by kind, duplicates, suppressed, superseded, ring losses, holds, rollbacks, replayed events, previews, preview units, discarded units, commit-frame units |
| `Capture()`, `LastSnapshot` | The pure state now, and the snapshot taken before the pending command started (before its preview) |
| `Ring` | A copy of the 16-slot `EventRing` |

Timing contract: a command pushed for frame t commits at the end of frame t + W - 1 (W = `CancelWindow`) unless an
event in frames t .. t + W - 1 cancels, corrects or holds it; an event in frame t + W is too late, and a side effect
that ran is never undone. After a commit in frame c, the same canonical command (same id and scope) in frames
c + 1 .. c + H (H = `Hitstop`) is suppressed; with H = 0 nothing is.

Events (`TurnEvent.Cmd`, `Correct`, `Of(kind)`): `Command`, `Correction`, `Cancel`, `Negation`, `GuardFail`,
`Escalate`, `Approve`; flag `NeedsApproval` on a command or correction. A different command while one is pending
supersedes it; the same command is absorbed; a correction with nothing pending is a new command.

The host supplies two interfaces:

- `ITurnPreview.Preview(in TurnCommand, out PreviewState) -> int units`: a dry run. **It must be pure.** It runs in
  Startup and may be thrown away; a preview that acts is exactly the leak the 1,000-fault control shows.
- `ITurnEffects.Commit(in TurnCommand, in PreviewState, TurnPhase)`: the only side effect. The buffer calls it once
  per committed command, only in `Active`, and passes the phase. It must not push into the buffer.

`PreviewMode.Speculative` previews on arrival from a snapshot; a correction, cancel, negation, guard failure or
superseding command restores the snapshot and re-simulates the ring's events from the pending command's start.
`PreviewMode.Serial` previews when the window closes. Both modes commit the same commands with the same previews in
the same frames (tested on seeded streams); only preview work differs.

### The recognizer

| Member | What it does |
|---|---|
| `ITurnRecognizer.Recognize(ReadOnlySpan<char>) -> Recognition` | `All` intents found, the `Primary` one, and `Rest`, where the corrected request starts (-1 without a correction). Allocates nothing |
| `WordListRecognizer(TurnLexicon)`, `WordListRecognizer.Default` | The default implementation |
| `TurnEvents.TryFromTurn(in Recognition, int? command, int scope, out TurnEvent)` | The event a turn makes. A negation or cancel drops; a correction without a command is a cancel; an escalation adds `NeedsApproval` (or, without a command, holds the pending one); false when there is nothing to push |

Precedence: Negation > Correction > Cancel > Escalation (a correction is a cancel plus a new command). Matching is
whole-word and case-insensitive, typographic apostrophes read as `'`, and text between a pair of double quotes
(`"..."`, `\u201C...\u201D`) is a value and never a cue.

Default lists (`TurnLexicon.Default`): Correction "actually", "make that" (lead); Cancel "wait no" (lead), "cancel"
(alone); Negation "don't", "do not", "never" (anywhere); Escalation "every", "everyone", "everything" (anywhere).
Masked (never read as cues): "if you don't mind" and "ahead of everything" (fragments of Pass 2's requests) and
"change every" (text.replace's own cue). Fillers before a lead or alone phrase: oh, um, uh, hmm, ok, okay, sorry, no,
wait, hey, please. Objects after an alone phrase: that, it, this, please, now.

**Extending the word lists** (W2A): the lexicon is immutable; each call returns a new one, and the default is unchanged.

```csharp
var lexicon = TurnLexicon.Default
    .With(new CuePhrase(TurnIntents.Correction, "scratch that", PhraseAnchor.Lead),
          new CuePhrase(TurnIntents.Cancel, "hold on", PhraseAnchor.Lead),
          new CuePhrase(TurnIntents.Negation, "dont", PhraseAnchor.Anywhere),
          new CuePhrase(TurnIntents.Escalation, "all files", PhraseAnchor.Anywhere),
          CuePhrase.Mask("never been better"))          // an idiom that is not a negation
    .WithFillers("yo")
    .WithObjects("everything");
ITurnRecognizer recognizer = new WordListRecognizer(lexicon);
```

A phrase is lower-case words of letters, digits and ASCII apostrophes, one space apart; one intent a phrase; a mask is
anchored `Anywhere`. Anything else, and any phrase or word listed twice, is refused with `ArgumentException`, never
repaired. A host with other needs implements `ITurnRecognizer` itself.

### `ProtectedArena` (64 slots, 16-slot quarantine ring)

| Member | What it does |
|---|---|
| `PutResult Put(int key, int value, EntryFlags flags)` | `Inserted`, `InsertedAfterEviction`, `Hit`, `Superseded` (old value to quarantine at once), `RefusedProtected`, `RefusedFull` |
| `bool TryGet(int key, out int value)`, `TryPeek(key, out ArenaEntry)` | Live reads only; a superseded value is never read here |
| `RestoreResult TryRestore(int key, TurnPhase phase)` | Only in `Startup` and only until `Seal`: brings back the key's value from before the turn (its oldest restorable value) and drops the turn's later ones |
| `void Seal()` | The turn went Active: its overwrites can't be restored, and a digest may purge them |
| `bool Release(int key)` | The host's explicit removal (a `$N` register resolved, a negation lifted). The only way a protected entry leaves |
| `PromoteResult Promote(int key, out ArenaEntry)`, `Offer(in ArenaEntry)`, `static Judge(in ArenaEntry)` | Ground-truth promotion: refused when `Derived == 1` (or `Superseded == 1`) |
| `void SetIdle(bool)`, `bool Poll()`, `PressureSignal` | The trigger: one integer compare while asleep; wakes at load >= 52 of 64, at 2 superseded keys since the last digest, or on the idle flag; a wake purges sealed quarantine, evicts unprotected entries below 52, ages survivors |
| `CopyLive(Span<ArenaEntry>)`, `LiveCount`, `QuarantineCount`, `Counters`, `Reset()` | Inspection and reset |

Header (`EntryHeader`): `Age` (digests survived), `LastHit` (a logical operation clock, no wall clock), `HitCount`,
and the bytes `Superseded`, `Filler`, `ProtectedBit`, `Derived`. Eviction order: never protected (checked first),
fillers first, then fewest hits, then oldest last hit, then lowest slot.

### Measurement helpers

`SyntheticTurns` (a seeded turn stream that also counts the commits a correct buffer must make), `SyntheticPreview`,
`CountingEffects`, `SyntheticDriver.Run` / `Drive`. W2A can reuse them for its own Serial vs Speculative readout.

### How W2A would wire it (a sketch, not built here)

```text
for each incoming turn:   r = recognizer.Recognize(text)
                          cmd = the host's canonical command id for text[r.Rest..] (or text), or null
                          if TurnEvents.TryFromTurn(r, cmd, scope, out e): buffer.Push(e)
                          if r.Has(Negation): arena.Put(negationKey, id, EntryFlags.Protected)
for each frame:           buffer.Tick(); arena.SetIdle(buffer.Phase is Idle or Hitstop); arena.Poll()
ITurnPreview.Preview:     plan and dry-run (closed-world), no effect
ITurnEffects.Commit:      arena.Seal(); run the plan (the only side effect); log it
on a cancel in Startup:   arena.TryRestore(key, TurnPhase.Startup) for each key the dropped turn overwrote
```

What a frame is stays the host's choice (one tick per logical clock step the caller supplies); a wall clock must not
decide a result. A cached plan keyed into either structure must carry everything it depends on (REPO_MAP section 6,
item 15).

## Readings registered before run 1

Committed with the code and tests, before any results file:

1. **Serial vs Speculative.** Stream: `SyntheticTurns(seed 20261223, 10,000 turns, window 4, Hitstop 3)`. The run
   counts only if both modes make the same commits (count, order, previews, frames), as many as the stream says, and
   none outside Active: `Run1Tests` asserts it. The discarded share (discarded / all preview units) of each mode is
   reported, not judged: there is no threshold, and the prototype's 48-58% is not a target.
2. **Time.** Wall time of the whole stream, three repetitions interleaved Serial, Speculative, after one warm-up
   each, labelled `PROXY_WALL_CPU`, never asserted.
3. **The default recognizer on Pass 2's requests** (training and validation, request view 0, through `PhData`). A
   primary Negation, Cancel or Correction on a single-turn request is a false drop; a primary Escalation a false hold.
   Bar: W2A may use `TurnLexicon.Default` unchanged only if false drops are **0** on both splits. False holds are
   reported only (a hold asks; it never acts).
4. **The arena.** Seeded operation streams on 96 and 16 keys: protected entries lost without a release must be **0**
   (also asserted in the tests); the rest is reported.

The report is written by `Run1Tests.TheMeasurementStreamCommitsAlikeInBothModes` when `DORYN_PH_W1B_REPORT` names a
path (`DORYN_PH_W1B_COMMIT` names the commit in it). Without the variable the test checks reading 1's conditions only.

## Departures from the card, and why

1. **Window semantics made exact.** The card's "one frame before the cancel window closes" is read as the window's
   last frame, t + W - 1: the latest a cancel can arrive and still count. The 1,000-fault test puts every late
   "don't" there, and a boundary test checks t + W - 1 cancels and t + W doesn't, for W = 1, 2, 4, 7.
2. **Negative controls live in the tests, not as switches in the library.** Every brick compiles into one library, so
   even an `internal` "commit in Startup" or "ignore protection" switch would be callable by W2A. The commit-wall
   control is an impure preview (`LeakyPreview`) that acts in Startup (it leaks in 1,000 of 1,000 trials); the arena
   control is the same flood without the protected bit (it loses entries); the derived control offers the same entries
   with the bit at 0. "The guard removed" is covered by the planted bugs instead (25, every one caught).
3. **The control runs in Speculative mode.** In Serial mode a preview that acts would leak only on the 500 corrected
   commands: the 500 negated ones are cancelled before any preview runs. The guarded test runs in both modes.
4. **Fail closed on ring loss.** A rollback re-simulates from the ring, so a pending command whose starting event was
   overwritten (more than 15 events after it before a tick) is dropped, in both modes, and counted (`RingLost`). Cost:
   16 events between two ticks drop a pending command even when none of them cancels it (tested).
5. **Recognizer additions.** "do not" joins the negations (safety). Phrases have anchors, so "cancel" counts only
   alone ("cancel the gym class" is a value in Pass 2's pools, not a cancel) and "actually" only at the start. Three
   masks come from Pass 2's own sources (fragments and text.replace's cue), found by reading `data/` before any run.
   Double-quoted text is skipped because the engine reads it as a value. The precedence is the one above.
6. **Header fields the card names without defining.** `filler` is read as a flag (a low-information entry, evicted
   first); `age` counts digests survived; `lastHit` is a logical operation clock.
7. **Restore** brings back the value from before the turn (the oldest restorable one), not the turn's latest
   overwrite, and refuses when the key's live entry is protected. Nothing but `Release` removes a protected entry.
8. **The trigger under protected pressure.** When 52 or more live entries are all protected, the load signal stays
   set, so every poll digests and evicts nothing. Reported, not hidden.
9. **Serial mode's discard is not zero.** A command that needs an approval is previewed when its window closes (the
   approval is asked about that preview); a cancel during the hold discards it.
10. **A cancelled command that had started inside a Hitstop falls back into it**, so a duplicate of the last commit is
    still suppressed for the rest of that Hitstop.
11. **Timing and the report live in the tests.** `src/` may not read a clock; the tests use `Stopwatch` for the
    report only and assert nothing about time.
12. **Names.** `TurnRingBuffer` is the state machine that holds the ring; the ring itself is the struct `EventRing`
    (an inline array, so it has no heap array behind it).
