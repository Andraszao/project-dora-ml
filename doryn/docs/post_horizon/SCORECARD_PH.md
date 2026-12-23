# Post-horizon scorecard

One row a branch of the owner's "Playbook #2", filled in as each lands. `REPO_MAP.md` beside this file maps the
playbook onto the repository; `ph/README.md` has the bricks' rules. A row's two commits are the brick's tests,
planted bugs and thresholds as first committed ("pre-registered"), and the commit that holds its first results. A
verdict is one of QUEUED, PARKED, GATED, PASS, PARTIAL, KILL, INVALID. A failing gate is never weakened: the branch
is reverted, or its row says KILL, PARTIAL or INVALID.

Nothing in this table is a result of `PATHWAY.md`. No row is examined on a held-out split before Wave 3, and Wave 3
needs a dated §12 entry first.

| Wave / branch | What | Pre-registered | Results | Key reading against its control | Allocation / cap | Tests / bugs caught | Verdict | Notes |
|---|---|---|---|---|---|---|---|---|
| W0 anchor | repository map, backups, the `ph/` seam, the lookup ported | this commit | this commit | lookup on validation: sure 1,506 of 2,200, right 1,505 (the scratch harness's numbers) | n/a | 26 / 17 of 17 | PASS, awaiting the owner's sign-off | hold entry quoted in `REPO_MAP.md` section 5; .NET 8 kept |
| W1A hygiene | the 18 wrong sure rows; Rule 3 under three definitions; cap, stale-state and scan helpers | _ | _ | _ | _ | _ / _ | QUEUED | read Rule 3 on plans and on replies apart |
| W1B turn buffer | ring buffer, active-only commit, protected entries, quarantine | _ | _ | _ | _ | _ / _ | QUEUED | needs the EnergyArena design; state stays outside the engine |
| W1C teach store | ids, similarity with an exact check, versioned cache, taught cues, CSV conflict report | _ | _ | _ | _ | _ / _ | QUEUED | JSON through `JsonValues.Parse`; cache in front of the model only |
| W1D loss mask | mask of schema-forced bytes, default off | _ | _ | _ | n/a | _ / _ | QUEUED | smoke and gradient check only; the default stays bit for bit |
| W1E view 2 and evaluation | standalone R5, R6, R7; plan verifier; Pass 3 split specification | _ | _ | _ | _ | _ / _ | QUEUED | follows PATHWAY §12's Tier 2 text; valid re-reads allowed |
| W2A Route 1 | table, then pilot A0 (seed 2026) under the guards, with the log line | _ | _ | _ | _ | _ / _ | PARKED | experimental, scope-free actions only; starts from the parked patch |
| W2B view 2 wired | request view 2 as an option, view 1 unchanged | _ | _ | _ | _ | _ / _ | PARKED | PATHWAY's Tier 2 brick: a new pinned weight fixture |
| W3A Pass 3 model | compact output and reply head, register renaming, split seeds, weight decay | _ | _ | _ | learning rate never rises | _ / _ | GATED | needs a dated §12 entry and fresh splits |
| W3B Pass 3 controls | parser, lookup with view 2, linear ceiling, un-augmented control | _ | _ | _ | n/a | _ / _ | GATED | the same fresh splits as W3A |
