# W1B_TurnBuffer, run 2: the recognizer's false drops

Measured on 2026-12-23 (UTC) at commit `2b84065`, by `Run2Tests.TheRun2Report` with `DORYN_PH_W1B_REPORT2` set.
Experimental (`ph/`): no model, no training, nothing examined or shipped. Pass 2's held-out split was not read: the
requests are training and validation only, through `PhData`, and the masks come from the source files (lexicon and
fragments), never from a generated example.

## The rule, and what is post hoc

Run 1 missed its bar: `TurnLexicon.Default` read 2 of 26,840 requests as corrections (`train/lower/0105`,
`train/lower/0235`, text.lower's cue `make {obj} quiet` with the anaphor `that`). Run 2's rule: every run of fixed
words that Pass 2's request lexicon can write and that holds a turn cue becomes a mask (`SourceMasks`), and a mask at
a turn's lead ends the lead. A host reads turns with `TurnLexicon.Default.WithSourceMasks(sources)`; `Default` itself
is unchanged. **The rule was designed after seeing the two drops, so bar (a) is met post hoc. (b) and (c) are the
checks it was not designed on.**

The derivation read 85,777 source phrases (123,202 runs): every role's cue templates with the object
slot filled every way the generator fills it, and every fragment split at its markers. Conflicts (a run with a cue
and no word of its own): 0. From the default lists without their masks it finds 6 masks:

| Mask | Cue it hides | In Default since run 1 | First source |
|---|---|---|---|
| `ahead of everything` | `everything` | yes (typed by hand) | fragment p2.connectors.rev[10] |
| `change every` | `every` | yes (typed by hand) | role text.replace, cue 'change every {find} to {with} in {obj}' with find = a value, with = a value, obj = a value |
| `if you don't mind` | `don't` | yes (typed by hand) | fragment closers[9] |
| `make that all caps` | `make that` | no (new) | role text.upper, cue 'make {obj} all caps' with obj = 'that' |
| `make that loud` | `make that` | no (new) | role text.upper, cue 'make {obj} loud' with obj = 'that' |
| `make that quiet` | `make that` | no (new) | role text.lower, cue 'make {obj} quiet' with obj = 'that' |

Run 1's three hand-typed masks are found by the derivation, and nothing else besides the three `make that ...` runs.

## (a) Pass 2's training and validation requests

Request view 0, through `PhData`. A primary Negation, Correction or Cancel on a single-turn request is a false drop;
a primary Escalation a false hold (reported only).

| Split | Category | Requests | Default: drops | Default: holds | Masked: drops | Masked: holds |
|---|---|---|---|---|---|---|
| training | P | 20,800 | 2 | 0 | 0 | 0 |
| training | U | 2,640 | 0 | 0 | 0 | 0 |
| training | O | 960 | 0 | 0 | 0 | 0 |
| training | K | 240 | 0 | 0 | 0 | 0 |
| validation | P | 1,300 | 0 | 0 | 0 | 0 |
| validation | U | 600 | 0 | 0 | 0 | 0 |
| validation | O | 240 | 0 | 0 | 0 | 0 |
| validation | K | 60 | 0 | 0 | 0 | 0 |

**Bar (a): false drops with the source masks: 0 of 26,840** (bar: 0, met, post hoc).
With `Default`: 2 of 26,840 (`train/lower/0105`, `train/lower/0235`), as in run 1.
Requests the two lexicons read differently: 2 (`train/lower/0105`, `train/lower/0235`).
`Default`'s readings hash as 2b9c969's code read them: training `dc92a16ed9201381`, validation `67984e1501850a66`
(the same), so the new lead rule changed none of `Default`'s readings here.

## (b) Run 1's synthetic turn stream, written as text

`SyntheticTurns(seed, 10,000 turns, window 4, Hitstop 3)`, each event with a text written by `SyntheticTurnText`
(run 1's recognizer-test phrasings with fillers, case and punctuation varied; a command names itself by a quoted tag),
read by the recognizer and pushed by `TurnTextHost`; GuardFail and Approve are the host's own events. Seed 20261223 is
run 1's; 20261230 was fixed before the change. "Old" is `Default` with 2b9c969's recognizer, computed before the
change and pinned in `Run2Tests.OldLexicon`.

| Seed | Mode | Lexicon | Text turns | Corrections | Cancels | Negations | Escalations | Plain | Misread | Events changed | Commits (expected) | Commit checksum | Readings hash |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 20261223 | both | old (pinned) | 15,871 | 2,041 | 786 | 1,000 | 943 | 11,101 | 0 | 0 | 7,744 (7,744) | `b73c80deada0cbf6` | `18d30c0bf7de11ee` |
| 20261223 | Serial | Default | 15,871 | 2,041 | 786 | 1,000 | 943 | 11,101 | 0 | 0 | 7,744 (7,744) | `b73c80deada0cbf6` | `18d30c0bf7de11ee` |
| 20261223 | Serial | masked | 15,871 | 2,041 | 786 | 1,000 | 943 | 11,101 | 0 | 0 | 7,744 (7,744) | `b73c80deada0cbf6` | `18d30c0bf7de11ee` |
| 20261223 | Speculative | Default | 15,871 | 2,041 | 786 | 1,000 | 943 | 11,101 | 0 | 0 | 7,744 (7,744) | `b73c80deada0cbf6` | `18d30c0bf7de11ee` |
| 20261223 | Speculative | masked | 15,871 | 2,041 | 786 | 1,000 | 943 | 11,101 | 0 | 0 | 7,744 (7,744) | `b73c80deada0cbf6` | `18d30c0bf7de11ee` |
| 20261230 | both | old (pinned) | 15,764 | 1,962 | 802 | 978 | 1,025 | 10,997 | 0 | 0 | 7,730 (7,730) | `5bbbb12209f5c523` | `1989650f9b55119a` |
| 20261230 | Serial | Default | 15,764 | 1,962 | 802 | 978 | 1,025 | 10,997 | 0 | 0 | 7,730 (7,730) | `5bbbb12209f5c523` | `1989650f9b55119a` |
| 20261230 | Serial | masked | 15,764 | 1,962 | 802 | 978 | 1,025 | 10,997 | 0 | 0 | 7,730 (7,730) | `5bbbb12209f5c523` | `1989650f9b55119a` |
| 20261230 | Speculative | Default | 15,764 | 1,962 | 802 | 978 | 1,025 | 10,997 | 0 | 0 | 7,730 (7,730) | `5bbbb12209f5c523` | `1989650f9b55119a` |
| 20261230 | Speculative | masked | 15,764 | 1,962 | 802 | 978 | 1,025 | 10,997 | 0 | 0 | 7,730 (7,730) | `5bbbb12209f5c523` | `1989650f9b55119a` |

**Bar (b): met**: every row equals the old lexicon's, counts and hashes.

## (c) The external rows

The owner's 1,000 external rows (another language model's output, read from `DORYN_EXTERNAL_CSV` as test material;
counts only, no text). Each request read as a single turn. No bar.

| Lexicon | Negation | Correction | Cancel | False drops | Escalation (holds) | None |
|---|---|---|---|---|---|---|
| Default | 0 | 0 | 0 | 0 | 2 | 998 |
| masked | 0 | 0 | 0 | **0** | 2 | 998 |

Requests the two lexicons read differently: 0 of 1,000.

## What this does not show

- The masks cover the request lexicon's own phrasings. A phrasing outside it that starts with a cue ("make that bold:
  ...") is still read as a cue; a cue formed across two source phrases, or inside a value, is not masked.
- A masked run is never a cue: a person who says exactly "make that quiet" to correct a pending command is read as
  giving a new command, which supersedes the pending one in the buffer, so it does not commit either way.
- (b)'s phrasings were written for this check; another set of phrasings could read differently.
- Nothing about a model: no request here reached the engine.
