# Repository map for the post-horizon waves (Wave 0)

Written on 2026-12-23 from the repository itself, at branch `ccr-13b955ba-qfdvi8` on top of `9b7f5d6` (main is
`bf6e6c0`). It answers Wave 0 of the owner's "Playbook #2": where things really are, where the playbook's
assumptions don't hold here, and what each parallel branch may write. Paths are relative to `doryn/` unless they
start with `/` or name another repository. Line numbers are as of this commit and will drift; the symbol names won't.

Nothing was trained for this map, no model was decoded, and Pass 2's held-out split was not read.

## 1. Backups (checked 2026-12-23)

The private backup repository's main and its remote are at `344a0b2`. Its checksum lists were checked again today.

| What | Where in the private backup | Check |
|---|---|---|
| Pass 2's run folder (12 runs, chosen files, D-schema, exam, probe, validation scores) | `runs/pass2/`, 677 files | 661 files outside `exam/` match `SHA256SUMS`; the 16 files in `exam/` are present and were not opened |
| Pilot A0, seed 2026, step 3,900 | `tier4/run/A0-s2026/` (`step-03900-raw.dwt`, SHA-256 `40b12a2f…cab87`) | `tier4/SHA256SUMS` matches |
| Pilot A2-O, seed 2026, step 3,900 | `tier4/run/A2-O-s2026/` (`step-03900-raw.dwt`, SHA-256 `e5eba95f…0ddb`) | `tier4/SHA256SUMS` matches |
| `probe-a2 --horizon` output | `tier4/run/A2-O-s2026/probe/report.json`, `tier4/after/probe-horizon.log` | `tier4/SHA256SUMS` matches |
| The lookup's scratch harness and results | `tier4/after/zero/` (`Program.cs`, `agg_parser.py`, `parser.json`) | `tier4/SHA256SUMS` matches |
| Rule 3's measurement | `tier4/after/rule3/` | added today |
| The owner's external rows, audits, guard and lookup answers | `external/csv-2026-12-22/` | its `SHA256SUMS` matches |
| Route 1's parked work in progress (section 7) | `tier4/after/route1-wip/` | added today |

Pass 2's run folder is not in this checkout (`runs/` is ignored and holds only `t2b`). In the cloud container it is
`/home/user/pass2-run/doryn/runs/pass2`, and the pilot's is `/home/user/tier4-run/doryn/runs/tier4`. Both go when
the container is reclaimed; the backup is the copy that lasts.

## 2. Layout and build

| Project | Path | In `Doryn.sln` | Notes |
|---|---|---|---|
| `Doryn.Core` | `src/Doryn.Core/Doryn.Core.csproj` | yes | the engine; no package, no native code (gate 0 checks) |
| `doryn` | `tools/Doryn.Cli/Doryn.Cli.csproj` | yes | the CLI; references the core |
| `Doryn.Core.Tests` | `tests/Doryn.Core.Tests/Doryn.Core.Tests.csproj` | yes | xunit 2.9.2; one `Brick` trait per test class |
| `Doryn.PostHorizon` | `ph/build/Doryn.PostHorizon/Doryn.PostHorizon.csproj` | no | compiles `ph/*/src/**/*.cs` (new in Wave 0) |
| `Doryn.PostHorizon.Tests` | `ph/build/Doryn.PostHorizon.Tests/Doryn.PostHorizon.Tests.csproj` | no | compiles `ph/*/tests/**/*.cs` (new in Wave 0) |

- **Globbing.** Every project is SDK-style, so a new `.cs` file under a project's folder compiles with no project or
  solution edit. That part of the playbook's worry doesn't arise.
- **Shared settings.** `Directory.Build.props`: `net8.0`, C# 12, nullable on, warnings as errors, deterministic
  builds, invariant globalization. It applies to `ph/` too.
- **SDK.** Installed: .NET SDK 8.0.134 (`apt install dotnet-sdk-8.0`), runtime 8.0.34, and nothing else. Ubuntu's
  archive offers `dotnet-sdk-10.0` (10.0.115); it is not installed. CI uses `actions/setup-dotnet@v4` with `8.0.x`.
- **Recommendation on .NET 10: not now, once, at Pass 3, as its own brick.** Gates 1, 2, 3 and 6 pin results bit
  for bit (`tests/Doryn.Core.Tests/Golden.cs`, `KernelProbe.Expected`, five seeded training steps per arm on x64 and
  arm64, the weight fixtures' SHA-256). A new runtime can change generated code. So the move is: run every gate
  under `net10.0` on a branch, explain any hash that moves before re-pinning it, and change `Directory.Build.props`,
  the CI workflow and the docs together. Doing it during Waves 1 and 2 would mix a runtime change into five
  branches. The support dates in the playbook were not checked for this map.

## 3. Gates and planted bugs: how they really work

The playbook assumes `gates/gate_*.sh` and `mutations/gate_*.json` files that `bricks.sh` discovers. There are none,
and `bricks.sh` discovers nothing:

- `bricks.sh` holds the gates as functions (`gate_0` to `gate_7`, lines 260 to 266 and 907) and runs the tests of one
  gate with `dotnet test Doryn.sln --filter "Brick=<trait>"`. The traits are in `tests/Doryn.Core.Tests/Bricks.cs`.
- The planted bugs are one array, `MUTATIONS`, inside `bricks.sh` (from line 309), as `gate|file|text|replacement`.
- Gate 0 recomputes the planted-bug count and the gate list and compares them with `README.md`, `SPEC.md`,
  `CLAUDE.md` and the repository's `CLAUDE.md` section 16 (`docs_check`), and requires that CI's self-test shards
  plant every bug exactly once and that the workflow's matrix lists exactly those shards (`shards_check`).

So in the engine's own layout a new brick edits `bricks.sh`, four documents and often the CI workflow. Five branches
doing that at once would conflict on every one of them. **That is the seam Wave 0 adds**, in place of the playbook's
`.sln` and `.csproj` seam, which isn't needed: `ph/`, with its own two projects and its own small harness,
`ph/bricks.sh`, which finds each brick by its folder. `ph/README.md` has the rules. The engine's gates and their
count of planted bugs are unchanged, and nothing in the engine references `ph/`.

What Wave 0 changed outside `ph/` and `docs/post_horizon/`: the CI workflow got the job "Post-horizon bricks" and a
manual-run scope `ph` that runs it alone; `SPEC.md`, `README.md`, `CLAUDE.md` and the repository's `CLAUDE.md` name
the new folders. No file under `src/`, `tools/` or `tests/` changed, and neither did `bricks.sh`, `Doryn.sln`,
`PATHWAY.md` or `RESULTS.md`.

## 4. Where the things the playbook names really are

| The playbook asks for | Where it is |
|---|---|
| The trainer's loss-mask flag | There is no flag. The per-position mask is `TrainingSequence.Scored` (`src/Doryn.Core/Training/TrainingSequence.cs`, set in `Build`, lines 24 to 40: every token after the end-of-thought token). `ModelGradient.Run` reads it (`ModelGradient.cs:115`) and averages over the scored positions (`:174`). `doryn train` has no option for it |
| The schema mask's forced bytes | `PlanGrammar.Only(remaining)`, `ForcedRun(remaining, run)` and `FillMask` (`src/Doryn.Core/Model/PlanGrammar.cs:321` to `:349`), over `PlanSchema.AdHoc(registry)` (`:99`). B-16 measured 64.4% of the validation gold plans' bytes as forced (2026-12-12) |
| The request preprocessor | `RequestView.Of` and `RegisterExtractor` in `src/Doryn.Core/Automation/Planning/Registers.cs` (`:46`, `:119`). A model's view is in its weights' header (format 1.1, byte 192), and `Generator` applies it. `doryn train --request-view 0\|1` trains in a view (`tools/Doryn.Cli/RunCommands.cs:53`) |
| Request view 2 (R5, R6, R7) | Not built. It is already pre-registered: `PATHWAY.md` §12, 2026-12-21, "Tier 2, the data and request view 2" (lines 1124 to 1160), with the scan order, R6's boundary, the types, the fixtures and the rule for repeated values |
| Guards G1 to G3 (and G4) | `src/Doryn.Core/Training/PlanGuards.cs` (`PlanGuards`, `:75`; `Check`, `G4`, `HintFor`, `CuePattern`); `SPEC.md` §6.1d; tests in `tests/Doryn.Core.Tests/GuardTests.cs` |
| The planner and the tiers | `IPlanner` and `LatentPlanner` in `src/Doryn.Core/Automation/Planning/Planning.cs` (`:44`, `:53`); `Orchestrator.cs` beside `Planning/`; the router in `Automation/Routing/DeterministicRouter.cs` |
| How arm A0 decodes | plan mode, one thought iteration, greedy: `TrainingPlan.DecodeIterations` (`src/Doryn.Core/Training/TrainingPlan.cs:236`), `PlanEvaluation` |
| The scorer and the exact reply rule | `src/Doryn.Core/Training/PlanScorer.cs` (`ReplyRule`, `:53`); `SPEC.md` §6.1c |
| Pilot A0 (seed 2026) | Not in this repository: weights are never committed. Container: `/home/user/tier4-run/doryn/runs/tier4/A0-s2026/step-03900-raw.dwt`. Backup: section 1 |
| The lookup's code | `ph/W0_Seam/src/CueTable.cs` (`CueReader`, `CueTable`), ported in Wave 0 and checked against the scratch harness's numbers. The scratch originals are in the backup (section 1) |
| The external 550-plan rows | Never in this repository. Backup: `external/csv-2026-12-22/doryn_training_data_1000.csv` (1,000 rows, 550 of them plans: 505 legal, 45 four-step; 16 conflict with existing rules). A brick reads them through `DORYN_EXTERNAL_CSV` (`PhPaths.ExternalCsv`) or reports the check as skipped |
| The host's 200-byte cap | **There is none.** `DataGenerator.MaxRequestBytes = 200` (`src/Doryn.Core/Training/DataGenerator.cs:137`) bounds the requests the generator writes: a longer draw is dropped (`:332`, `Pass2Data.cs:148`). The host's limits are others: the router ignores a request over 4,096 characters (`DeterministicRouter.MaxRequestChars`, `:38`), `Generator` refuses a prompt that doesn't fit the context (`Generator.cs:223`; 1,024 tokens for `small`), a plan has at most 512 bytes (`MaxOutputBytes`), a retry hint at most 120 (`RetryHint.MaxBytes`) |
| The 25 gold replies | The `reply` of the U, O and K families in `data/families.json` and `data/pass2/families.json`: 25 distinct texts. 15 are U questions, 1 the conflict reply, 6 the O refusals, and 3 are K templates with two slots, `{1}` and `{2}`, which `DataSources.FillReply` (`DataSources.cs:587`) fills with the two parts' names: 20 distinct filled K replies in training, 18 in validation |
| The held-out split | `data/generated/test.jsonl` and `data/generated/pass2/test.jsonl` (regenerated, ignored) and, in memory, the third list of `DataSet`. Only `doryn exam` reads it. `ph/` code may not name it (`ph/README.md`) |

## 5. The open hold entry, word for word

`PATHWAY.md` §12, lines 1217 to 1236, committed as `9b7f5d6` on this branch only (main doesn't have it). The owner
asked for the entry on 2026-12-22 and has not yet signed off its wording:

```
- **2026-12-22, Pass 3's Tier 4: the pilot's condition is met on A0, and the owner holds seeds 2027 and 2028.**
  Written while the pilot's A2-O run trains (past step 2,090 of 3,900) and before `probe-a2 --horizon` has run. The
  test split was not read. The owner asked for this entry on 2026-12-22 and has not yet read its wording.
  - **What was read.** A0's pilot run (seed 2026) finished its 3,900 steps at 19:19 UTC. With the owner's go, its
    reading was decoded then, on one thread beside A2-O's training, and not after both arms as the pilot's driver
    has it: A0's raw export at step 3,900 and Pass 2's chosen file for the same arm and seed (raw, step 2,600), on
    validation, scored by Tier 1's rule. Under the schema mask the pilot's run reads 0.746 (1,642 of 2,200) and
    Pass 2's 0.621 (1,367); under the JSON mask 0.746 (1,642) and 0.620 (1,365). The differences, 0.125 and 0.126,
    are over the pilot rule's 0.02, so its condition for seeds 2027 and 2028 is met by A0 alone, whatever A2-O and
    `probe-a2` read.
  - **The hold.** The owner holds the extension: seeds 2027 and 2028 of both arms (about 39 hours) are not
    launched. The pilot goes on as entered: A2-O's run to step 3,900, both arms' readings and `probe-a2 --horizon`.
  - **What follows.** "Reading (three seeds only)" and "What it decides" need three seeds. While the hold stands
    neither is read, and Tier 4 doesn't set Pass 3's step budget: not 3,900, because no three-seed mean exists, and
    not 2,600 by the "otherwise" clause, because the condition was met. Lifting the hold, dropping the extension or
    setting the budget another way needs a later dated entry, before Pass 3's data brick enters the matrix.
  - **One seed.** The pilot's runs are one seed, read on validation only. The probe still never reads test, never
    selects and never ships. Pass 2's twelve chosen models read 0.587 to 0.806 on validation under the JSON mask
    and Tier 1's rule, so 0.746 lies inside their spread.
  - **Docs.** This entry is Markdown only and ran gate 0 and `./bricks.sh --docs`.
```

What the entry does not say, because it was written before they existed: A2-O's reading (0.622 → 0.725 under the
schema mask, unsafe acts 43 → 55 of 900), `probe-a2 --horizon`'s reading ("not used": 1,700 correct at one
iteration, 1,712 at six), the lookup's baseline (0.812, no unsafe act) and the owner's decision of 2026-12-23 to
keep holding the seeds. Those need a later dated entry, with the owner's wording.

## 6. Where the playbook and this repository differ

1. **Branches and merges.** The playbook names `integration/post-horizon`, one `claude/*` branch a card, pull
   requests and squash merges. The session that wrote this map may push only `ccr-13b955ba-qfdvi8`, opens a pull
   request only when asked, and by the owner's standing rule merges by merge commit or fast-forward, never by
   squash. Wave 0 is therefore on `ccr-13b955ba-qfdvi8`. How Wave 1's branches are cut and merged is the owner's
   call; `./ph/bricks.sh --owned BRICK BASE` checks a branch's write lock whichever way it goes.
2. **Gate and mutation files.** Section 3. A branch's gate is its brick's tests, and its planted bugs are its
   `mutations.txt`; there is no `gates/` or `mutations/` folder.
3. **Owned paths.** One folder a branch, results included (`ph/W1A_Hygiene/results/`), not `results/ph_w1a/`: the
   top-level `results/` holds the engine's published reports, and gate 6 reads part of it.
4. **JSON.** The playbook's teach store uses source-generated `System.Text.Json`. Here only `JsonValues.Parse`
   parses JSON in `src/`, `tools/` and a brick's `src/`: it refuses a repeated key and text that isn't Unicode,
   which `System.Text.Json` accepts and then throws on later.
5. **Pure-ASCII source** is not a rule here: 105 of the 125 C# files under `src/`, `tools/` and `tests/` hold non-ASCII
   characters, in comments (§, →, τ). `ph/` doesn't enforce it.
6. **The 200-byte cap** is the generator's bound, not the host's (section 4). A `HostCapGuard` would be a new
   policy: "a request longer than any the models were trained on is asked about, not planned".
7. **`DetMath` and `System.Math`.** The determinism rule covers the kernels (`src/Doryn.Core/Tensors/`), not all
   code. `ph/` enforces the mined rules that apply everywhere: no `System.Random`, a `MidpointRounding` on every
   `Round`, no clock in a result.
8. **The loss mask** has no flag (section 4). W1D's hook is a `Scored` array built another way; its bar is that the
   default stays bit for bit, which gate 6's pinned training steps already check.
9. **View 2 is already specified** (section 4). W1E's standalone extractor has to implement PATHWAY's text, not a
   new reading of R5, R6 and R7. The playbook's "math.eval 60/60" is a target of its own; PATHWAY states none.
10. **`--request-view=2`** (W2B) is more than a flag: a model's view is recorded in its weights, the trainer and
    the scorer refuse examples in another view, and PATHWAY asks for "a new pinned fixture" (gate 3). It is Tier 2
    of the pre-registration, so it lands as that brick.
11. **The external rows are private and this repository is public.** W1A's card prints the 18 wrong "sure" rows with
    their raw requests. That table can't be committed here; it goes to the private backup, and the brick's results
    hold row numbers, classes and counts. The 18 were listed and classified in the owner's chat on 2026-12-23
    already (rows 17, 29, 40, 81, 93, 209, 213, 279, 514, 625, 641, 652, 710, 786, 796, 808, 965, 983).
12. **Rule 3 on replies.** Measured for this map (`ph/README.md`): the leading-cue-word rule fires on none of the
    642 validation plans the lookup gets right, and on 23 of the 564 questions it gets right. W1A's three
    definitions should each be read on plans and on replies apart.
13. **The 26-way reply head.** Three of the 25 replies are templates with two slots (section 4), so a head that
    picks one of 25 fixed texts can't emit a K reply whole.
14. **EnergyArena is not attached to this session**, so the designs W1B and W1C port from it (the ring buffer, the
    protected arena, the ids, the cache) could not be read for this map, and neither could its licence. The engine
    copies code only from MIT sources; from anything else it takes ideas. A session that builds W1B or W1C needs
    that repository attached, or its card must carry the design.
15. **State.** The engine is stateless per request by rule (`CLAUDE.md`, "Stateless requests"). W1B's turn buffer
    and W1C's cache are new state between requests. They belong in a host layer outside the engine's request path,
    and a cached plan must be keyed on everything the plan depends on (the request view, the weights' hash, the
    taught cues), or a stale answer is an unsafe act.
16. **Dropping A2 and A2-O, and holding A0's seeds.** The hold is the entry in section 5. Pass 3's arms are not
    entered yet (PATHWAY §12: "The matrix (arms, seeds, step budget from Tier 4) and the data's counts are entered
    with the data brick"), so leaving recurrence out of Pass 3 is decided in that dated entry, not in a branch.
17. **Names from another project** (`Doryn.Canonicalizer` and the like) don't exist here. Section 2 has every
    project there is.

## 7. Parked work: Route 1

Before Playbook #2 arrived, Route 1 was being built on this branch under the owner's go-ahead of 2026-12-23. It was
uncommitted, compiled without warnings, and had no tests. It is parked as a patch against `9b7f5d6` in the private
backup (section 1), and none of it is in this commit except the lookup, which moved into `ph/W0_Seam` with tests
and planted bugs. Where the rest belongs under the playbook:

| Parked part | What it does | Belongs to |
|---|---|---|
| `CueTable.cs` | the cue reader, the table, Rule 3 | done: `ph/W0_Seam` |
| `Teaching.cs` | a taught cue's checks (at most 200 bytes, well formed, no conflict with the lexicon or with a training request) and a strict two-column CSV reader with a conflict report | W1C, as its starting material |
| `ExperimentalPack.cs` | one JSON file with the taught cues, the table and the sources' hashes; refuses another format, version or source set | W1C or W2A |
| `ExperimentalPlanner.cs` | table where sure, then the model as A0 under the schema mask, every answer checked (chain, Rule 3, G1 to G4), one retry, else a question; the log line with `refused_by` | W2A |
| CLI and daemon changes | `doryn experimental build\|teach\|import\|forget`, `run --experimental PACK`, the log line | W2A |

## 8. Wave 1's write locks, with real paths

Each branch owns one folder under `doryn/ph/` and nothing else (`ph/README.md`, "Parallel branches").

| Branch | Owns | Reads | Notes from the real repository |
|---|---|---|---|
| W1A | `ph/W1A_Hygiene/` | `W0_Seam`, `PlanGuards`, the external rows through `DORYN_EXTERNAL_CSV` | Items 6, 11 and 12 of section 6. Rule 3's third definition is `CueTable.Unexplained` |
| W1B | `ph/W1B_TurnBuffer/` | nothing in the engine | Items 14 and 15. Standalone; no engine file changes |
| W1C | `ph/W1C_TeachCache/` | `W0_Seam`'s `CueReader.Rereading`, `AtomicFile`, `JsonValues` | Items 4, 14 and 15; the parked `Teaching.cs` |
| W1D | `ph/W1D_LossMask/` | `TrainingSequence`, `PlanGrammar`, `PhData` | Item 8. The trainer's change is a patch in `PR_NOTES.md`, applied between waves |
| W1E | `ph/W1E_View2AndEval/` | `Registers.cs`, `PhData`, PATHWAY §12's Tier 2 text | Items 9, 10 and 13. Its split specification is a draft for a dated §12 entry, not a decision |

Before a branch's first commit: `./ph/bricks.sh` green on the base. Before it is merged: `./ph/bricks.sh`,
`./ph/bricks.sh --self-test BRICK` and `./ph/bricks.sh --owned BRICK BASE`, all green.
