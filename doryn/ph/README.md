# Post-horizon bricks (`ph/`)

Work that follows Pass 3's Tier 4 pilot (PATHWAY §12, 2026-12-21 and 2026-12-22), built as bricks in their own
folders so that several branches can work at once without touching a shared file. The owner's plan for it is
"Playbook #2" (2026-12-23); `docs/post_horizon/REPO_MAP.md` maps that plan onto this repository as it really is.

**Everything under `ph/` is experimental.** It is outside `PATHWAY.md`: not pre-registered, never examined, never
shipped, and it supports no accuracy claim. It is not in `Doryn.sln`, so the engine's build and its gates
(`../bricks.sh`) don't see it, and nothing in the engine or the CLI references it. A brick trains no model, and it
changes neither `PATHWAY.md` nor `RESULTS.md`.

## A brick

A brick is one folder, `ph/W<wave><letter>_<Name>/` (`W1A_Hygiene`), and it owns every file in it:

```
ph/W1A_Hygiene/
  src/            its code: namespace Doryn.PostHorizon.W1A_Hygiene (or below it)
  tests/          its tests: xunit, each test class marked [Trait("Brick", "W1A_Hygiene")]
  mutations.txt   its planted bugs, one a line: file|text|replacement (the file under its own src/)
  results/        its measurements, as numbered runs (name_run1.md, name_run2.md); a committed run never changes
  PR_NOTES.md     what it asks of a shared file or of another brick, and its public API for later waves
```

Adding the folder is all it takes. `ph/build/Doryn.PostHorizon` compiles every `ph/*/src/**/*.cs` into one library
(it references `Doryn.Core` and no package), `ph/build/Doryn.PostHorizon.Tests` compiles every `ph/*/tests/**/*.cs`,
and `ph/bricks.sh` finds the bricks by their folders. A brick never edits a project file, `Doryn.sln`, `../bricks.sh`,
the CI workflow or a doc outside its folder.

A planted bug is a text found exactly once in its file and a replacement that compiles. The self-test plants each one
in a scratch copy, and the brick's tests must turn red. A build error does not count as caught. The texts hold no `|`
and no backslash, as in `../bricks.sh`.

## The harness

```
./ph/bricks.sh                       the rules, the build, then every brick's tests
./ph/bricks.sh W1A_Hygiene           the same, with only that brick's tests
./ph/bricks.sh --list                the bricks and how many bugs each plants
./ph/bricks.sh --bricks-json         the bricks as a JSON array, for CI's matrix
./ph/bricks.sh --rules               only the static rules and their self-checks (no .NET needed)
./ph/bricks.sh --self-test [BRICK]   plant every bug, or one brick's
./ph/bricks.sh --owned BRICK BASE    the write lock of a branch that owns BRICK, against the commit it started from
```

In the cloud container (2026-12-23, `W0_Seam` alone) the first takes 16 seconds and the self-test about 12 seconds
a bug. In `.github/workflows/doryn.yml`, the job "Post-horizon bricks" runs the first and lists the bricks with
`--bricks-json`; one job a brick, "Post-horizon bugs BRICK", plants that brick's bugs; and "Post-horizon planted
bugs" is green only if every one of them is. A new brick gets its job without an edit to the workflow. All 118 bugs
of Wave 1 in one job took 27 minutes (2026-12-23); keep each brick's own self-test well under the job's 45 minutes.
A change under `ph/` alone, or a manual run with `scope: ph`, runs these jobs without the engine's gates and
self-test shards, which take up to two hours and which nothing under `ph/` can change.

## The rules

`ph/build/rules.py` reads every brick's source. Like `../bricks.sh`'s own greps it reads lines, comments included.
Each rule has a fixture in `W0_Seam/rule-fixtures/` that it must trip, and the structural rules are tried on made-up
trees, so a rule can't stop working unnoticed.

| Rule | Where | What it refuses |
|---|---|---|
| `namespace` | src, tests | a file outside `Doryn.PostHorizon.<its brick>`, so two bricks can't define one type |
| `trait` | tests | a Brick trait that isn't the literal name of the file's own brick; a test file without one |
| `file-write` | src | a file write that doesn't go through `Doryn.IO.AtomicFile` |
| `json-parse` | src | JSON parsed by anything but `JsonValues.Parse` (System.Text.Json's parsers and serializer) |
| `closed-split` | src, tests | naming the held-out split, its file or Pass 2's exam outputs |
| `random` | src, tests | `System.Random`: use `SplitMix64` with an explicit seed |
| `clock` | src | the clock or a random id deciding a result |
| `rounding` | src, tests | a `Round` call without a `MidpointRounding` on its line |
| `pragma` | src, tests | a suppressed warning |
| `native` | src, tests | native code |
| `reflection` | src | reflection |
| `process` | src | starting a process |
| `network` | src | network types |

Beside these: a folder under `ph/` that is neither a brick nor `build` is refused; a brick needs tests and at least
one planted bug that can be planted; the library takes no package; and a test class outside every brick fails the
run, because no gate would ever run it.

## Parallel branches: the write lock

A branch of a parallel wave owns one brick and changes nothing else. `./ph/bricks.sh --owned BRICK BASE` checks it
from the branch's commits since `BASE`: every path changed lies in `ph/BRICK/`; no commit changed, renamed or removed
a file under its `results/`; and the brick's tests and `mutations.txt` were committed before its first results file.
Whoever merges runs it for each branch first. The check has its own self-check, made-up histories that must each
read as expected, which runs with the rules.

- **A shared file is asked for, not edited.** `PATHWAY.md`, `RESULTS.md`, `SPEC.md`, `README.md`, `CLAUDE.md`,
  `Doryn.sln`, the project files, `../bricks.sh`, the CI workflow, `ph/build/`, `ph/bricks.sh`, `W0_Seam/`, the
  engine's `src/`, `tools/` and `tests/`: a branch writes the exact change it wants into its `PR_NOTES.md`, and the
  change is made once, between waves.
- **Tests before the first run.** A brick commits its tests, its planted bugs and any threshold it will read a
  measurement against in an earlier commit than its first results file. The scorecard records both commits.
- **Runs are numbered and kept.** A second run is `_run2`, never an edit of `_run1`. The check reads the branch's
  own commits, so it runs before the merge; a squash merge keeps none of them.
- **Training, validation and nothing else.** A brick reads Pass 2's data through `W0_Seam`'s `PhData`. Pass 2's
  held-out split was read once, by its exam, and stays closed.
- **The owner's external rows stay outside.** They are another language model's output (PATHWAY §3.1), so they are
  test material only, they are never in this repository, and a brick finds them through `DORYN_EXTERNAL_CSV` or
  reports the check as skipped. Nothing that quotes a row is committed here: row numbers and counts only.
- **No weights here.** A check that needs trained weights reads them from a path it is given and reports itself
  skipped without one. Trained weights are never committed (`*.dwt` is ignored outside the pinned fixtures).

## The shared seam: `W0_Seam`

What every later brick may read, and none may edit:

- `PhPaths`: the `doryn/` folder found upward from the binaries (never from a caller's source path), the data
  folder, a brick's folder, and the external rows' path.
- `PhData`: Pass 2's training split (24,640 examples) and validation split (2,200), generated in memory from the
  committed sources, and each example in request view 0 or 1.
- `CueReader` and `CueTable`: the lookup of the zero-model checks, ported from the scratch harness. The reader blanks
  a request's registers and names the roles whose cues match; the table answers a request only when training gave
  its key exactly one output, and never guesses a majority. Rule 3 is `CueTable.Unexplained`: a leading cue word
  that no matched cue explains.

Measured on Pass 2's validation split (2026-12-23, pinned in `W0_Seam`'s tests): the table is sure of 1,506 of 2,200
requests and 1,505 of those are the gold output, as the scratch harness read. By category (requests, sure, right):
P 1,300, 643, 642; U 600, 564, 564; O 240, 240, 240; K 60, 59, 59. Rule 3 fires on none of the 642 plans the table
gets right and on 23 of the 564 questions it gets right, so applied to a reply it would swap a correct question for
a vaguer one: a route should apply it to plans only. These figures describe a lookup on a closed set of cues. They
are not a model's accuracy, and they say nothing about phrasings outside the lexicon.
