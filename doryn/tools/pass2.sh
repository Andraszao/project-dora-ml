#!/usr/bin/env bash
# Pass 2 (PATHWAY.md section 12, the entries of 2026-12-12 to 2026-12-15): the data check, B0 on validation in both
# request views, the 4 x 3 matrix, every export scored on validation, the choice of section 7, D-schema, the one read
# of the test split (section 9), and after it Q-I's readout of the chosen A2 and A2-O checkpoints.
#
#   tools/pass2.sh build          build A: copy the Release build to runs/pass2/bin (once, from a clean tree); it
#                                 trains, scores and selects, and nothing rebuilds it
#   tools/pass2.sh build-dschema  build B (section 12, 2026-12-15, S1): a later clean commit, built once into
#                                 runs/pass2/bin-dschema, for D-schema, the exam and probe-a2; it records both
#                                 commits' blobs of the files S2 requires equal (GOLDEN) and refuses if they differ
#   tools/pass2.sh                run every stage in order, skipping or resuming what is done
#   tools/pass2.sh --print-plan   print every command in order and run nothing (gate 5 checks this plan)
#
# Every stage resumes or skips what is done, so after a restart this script is run again and continues: train resumes
# from the run's checkpoint, score skips exports that have a report, select rewrites the same choice until the exam
# seals it, and the exam continues the models it has not decoded (and refuses to run once it has reported).
# D-schema (section 12, 2026-12-12 and 2026-12-15) runs on build B after the selection: build A and build B decode
# every chosen model under the JSON mask (eval --plans, S2), then 'dschema decide' checks the two agree, times both
# masks and writes dschema/decision.json once. Once D-schema has started, the selection isn't rewritten. Guards stop
# the script with exit code 3: without build B at D-schema; without exam/go.json, the owner's go-ahead for the one
# read of the test split (S9), at the exam; and without the exam's report, at probe-a2.
#
# PASS2_RUNS moves the runs directory. PASS2_DORYN and PASS2_DORYN_B name programs that stand in for build A's and
# build B's doryn: gate 5's tests use stubs, so the stages' order and guards are tested without training anything.
set -euo pipefail
cd "$(dirname "$0")/.."
RUNS="${PASS2_RUNS:-runs/pass2}"
BIN="$RUNS/bin/doryn.dll"            # build A
BIN_B="$RUNS/bin-dschema/doryn.dll"  # build B
GOLDEN=(tests/Doryn.Core.Tests/Golden.cs src/Doryn.Core/Tensors/KernelProbe.cs)  # DSchemaCommands.GoldenPaths
ARMS=(A0 A2 A2-O A2-1)       # TrainingPlan.Pass2Arms: A2-1 is selected and examined, never shipped
SEEDS=(2026 2027 2028)       # TrainingPlan.Seeds
N=2600                       # section 12, 2026-12-12: N = 2,600 steps (batch 32 is TrainingPlan.BatchSize)
TAU=0.02                     # section 12, 2026-12-12: the relative halting target and stop
VIEW=1                       # section 12, 2026-12-12: argument registers in every arm (request view 1)

PLAN=0
case "${1:-}" in
  build)
    [[ $# -eq 1 ]] || { echo "usage: $0 [build|--print-plan]"; exit 64; }
    [[ -e "$BIN" ]] && { echo "$BIN exists: the matrix runs on one build"; exit 1; }
    [[ -z "$(git status --porcelain)" ]] || { echo "the tree has changes: Pass 2 runs from a clean commit"; exit 1; }
    dotnet build Doryn.sln -c Release >/dev/null
    mkdir -p "$RUNS/bin"
    cp -a tools/Doryn.Cli/bin/Release/net8.0/. "$RUNS/bin/"
    git rev-parse HEAD >"$RUNS/bin/COMMIT"
    echo "built $(cat "$RUNS/bin/COMMIT")"
    exit 0 ;;
  build-dschema)
    [[ $# -eq 1 ]] || { echo "usage: $0 [build|build-dschema|--print-plan]"; exit 64; }
    [[ -e "$RUNS/bin/COMMIT" ]] || { echo "no $RUNS/bin/COMMIT: build A trains the matrix first ('$0 build')"; exit 1; }
    [[ -e "$BIN_B" ]] && { echo "$BIN_B exists: D-schema, the exam and probe-a2 run on one build"; exit 1; }
    [[ -z "$(git status --porcelain)" ]] || { echo "the tree has changes: build B is built from a clean commit"; exit 1; }
    a=$(cat "$RUNS/bin/COMMIT")
    b=$(git rev-parse HEAD)
    [[ "$a" != "$b" ]] && git merge-base --is-ancestor "$a" "$b" ||
      { echo "build B must be a later commit than build A ($a)"; exit 1; }
    golden="A $a B $b"
    for f in "${GOLDEN[@]}"; do
      ba=$(git rev-parse "$a:./$f")
      bb=$(git rev-parse "$b:./$f")
      [[ "$ba" == "$bb" ]] || { echo "$f differs between build A and build B: D-schema needs B to decode as A"; exit 1; }
      golden+=$'\n'"$f $ba $bb"
    done
    dotnet build Doryn.sln -c Release >/dev/null
    mkdir -p "$RUNS/bin-dschema"
    cp -a tools/Doryn.Cli/bin/Release/net8.0/. "$RUNS/bin-dschema/"
    echo "$b" >"$RUNS/bin-dschema/COMMIT"
    printf '%s\n' "$golden" >"$RUNS/bin-dschema/GOLDEN"
    echo "built B $b (A $a)"
    exit 0 ;;
  --print-plan) [[ $# -eq 1 ]] || { echo "usage: $0 [build|build-dschema|--print-plan]"; exit 64; }; PLAN=1 ;;
  "") ;;
  *) echo "usage: $0 [build|build-dschema|--print-plan]"; exit 64 ;;
esac

if (( ! PLAN )); then
  if [[ -n "${PASS2_DORYN:-}" ]]; then
    doryn() { "$PASS2_DORYN" "$@"; }
  else
    [[ -e "$BIN" ]] || { echo "no $BIN: run '$0 build' first"; exit 1; }
    doryn() { dotnet "$BIN" "$@"; }
  fi
  if [[ -n "${PASS2_DORYN_B:-}" ]]; then
    doryn_b() { "$PASS2_DORYN_B" "$@"; }
  else
    doryn_b() { dotnet "$BIN_B" "$@"; }
  fi
  mkdir -p "$RUNS"
fi

# step LOG ARGS...: print the command (--print-plan) or run it, its output appended to LOG.
step() {
  local log=$1; shift
  if (( PLAN )); then echo "doryn $*"; return 0; fi
  echo "$(date -u +%FT%TZ) $*"
  mkdir -p "$(dirname "$log")"
  doryn "$@" >>"$log" 2>&1
}
# step_b LOG ARGS...: the same with build B.
step_b() {
  local log=$1; shift
  if (( PLAN )); then echo "doryn-b $*"; return 0; fi
  echo "$(date -u +%FT%TZ) B: $*"
  mkdir -p "$(dirname "$log")"
  doryn_b "$@" >>"$log" 2>&1
}
# have FILE: true when FILE exists, so its stage is done (never while printing the plan, which prints every stage).
have() { (( ! PLAN )) && [[ -e "$1" ]]; }
# require FILE WHY: stop with exit code 3 unless FILE exists.
require() {
  if (( PLAN )); then echo "require $1"; return 0; fi
  [[ -e "$1" ]] || { echo "stopped: $1 doesn't exist. $2"; exit 3; }
}

step "$RUNS/data.log" data check --pass 2
have "$RUNS/b0/validation.json" ||
  step "$RUNS/b0.log" baseline --pass 2 --split validation --out "$RUNS/b0/validation.json"
have "$RUNS/b0/validation-registers.json" ||
  step "$RUNS/b0.log" baseline --pass 2 --split validation --request-view "$VIEW" --out "$RUNS/b0/validation-registers.json"
for seed in "${SEEDS[@]}"; do
  for arm in "${ARMS[@]}"; do
    run="$RUNS/$arm-s$seed"
    step "$run/train.log" train --arm "$arm" --seed "$seed" --steps "$N" --pass 2 --request-view "$VIEW" \
      --relative-convergence "$TAU" --out "$run"
    step "$run/score.log" score --run "$run"
  done
done
have "$RUNS/exam/seal.json" || have "$RUNS/dschema" || step "$RUNS/select.log" select --runs "$RUNS" --matrix pass2
if ! have "$RUNS/dschema/decision.json"; then
  if (( PLAN )); then
    echo "doryn-b dschema list --runs $RUNS"
    chosen=("{name} {weights} {arm} {stage}")
  else
    if [[ -z "${PASS2_DORYN_B:-}" && ! -e "$BIN_B" ]]; then
      echo "stopped: $BIN_B doesn't exist. D-schema runs on build B ('$0 build-dschema' from the commit that holds it);"
      echo "training and selection are done."
      exit 3
    fi
    mkdir -p "$RUNS/dschema"
    list=$(doryn_b dschema list --runs "$RUNS")
    chosen=()
    [[ -z "$list" ]] || mapfile -t chosen <<<"$list"
  fi
  for line in "${chosen[@]}"; do
    read -r name weights arm stage <<<"$line"
    decode=(eval --pass 2 --split validation --decode masked --weights "$weights" --arm "$arm" --stage "$stage")
    have "$RUNS/dschema/a/$name.json" || step "$RUNS/dschema/a.log" "${decode[@]}" --plans "$RUNS/dschema/a/$name.json"
    have "$RUNS/dschema/b/$name.json" || step_b "$RUNS/dschema/b.log" "${decode[@]}" --plans "$RUNS/dschema/b/$name.json"
  done
  step_b "$RUNS/dschema.log" dschema decide --runs "$RUNS"
fi
require "$RUNS/dschema/decision.json" "D-schema (PATHWAY section 12, 2026-12-15) decides the exam's decode, and it hasn't."
require "$RUNS/exam/go.json" "The exam reads the test split once, only after the owner's go-ahead (PATHWAY \
section 12, 2026-12-15, S9): report dschema/decision.json; the go-ahead writes exam/go.json with its SHA-256."
have "$RUNS/exam/report.json" || step_b "$RUNS/exam.log" exam --runs "$RUNS"
require "$RUNS/exam/report.json" "probe-a2 runs only after the exam has reported."
have "$RUNS/probe/report.json" || step_b "$RUNS/probe.log" probe-a2 --runs "$RUNS"
(( PLAN )) || echo "$(date -u +%FT%TZ) done"
