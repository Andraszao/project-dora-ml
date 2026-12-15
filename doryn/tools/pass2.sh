#!/usr/bin/env bash
# Pass 2 (PATHWAY.md section 12, the entries of 2026-12-12 to 2026-12-14): the data check, B0 on validation in both
# request views, the 4 x 3 matrix, every export scored on validation, the choice of section 7, D-schema, the one read
# of the test split (section 9), and after it Q-I's readout of the chosen A2 and A2-O checkpoints.
#
#   tools/pass2.sh build        copy the Release build to runs/pass2/bin (once, from a clean tree; one build for all)
#   tools/pass2.sh              run every stage in order, skipping or resuming what is done
#   tools/pass2.sh --print-plan print every command in order and run nothing (gate 5 checks this plan)
#
# Every stage resumes or skips what is done, so after a restart this script is run again and continues: train resumes
# from the run's checkpoint, score skips exports that have a report, select rewrites the same choice until the exam
# seals it, and the exam continues the models it has not decoded (and refuses to run once it has reported).
# Two guards stop the script with exit code 3. D-schema (2026-12-12) decides the exam's decode on validation, and
# it isn't built: no command writes dschema/decision.json yet, so the script stops after the selection. probe-a2
# runs only once the exam's report exists.
#
# PASS2_RUNS moves the runs directory. PASS2_DORYN names a program that stands in for doryn: gate 5's tests use a
# stub, so the stages' order and guards are tested without training anything.
set -euo pipefail
cd "$(dirname "$0")/.."
RUNS="${PASS2_RUNS:-runs/pass2}"
BIN="$RUNS/bin/doryn.dll"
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
  --print-plan) [[ $# -eq 1 ]] || { echo "usage: $0 [build|--print-plan]"; exit 64; }; PLAN=1 ;;
  "") ;;
  *) echo "usage: $0 [build|--print-plan]"; exit 64 ;;
esac

if (( ! PLAN )); then
  if [[ -n "${PASS2_DORYN:-}" ]]; then
    doryn() { "$PASS2_DORYN" "$@"; }
  else
    [[ -e "$BIN" ]] || { echo "no $BIN: run '$0 build' first"; exit 1; }
    doryn() { dotnet "$BIN" "$@"; }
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
have "$RUNS/exam/seal.json" || step "$RUNS/select.log" select --runs "$RUNS" --matrix pass2
require "$RUNS/dschema/decision.json" "D-schema (PATHWAY section 12, 2026-12-12) decides the exam's decode on \
validation, and no command writes its decision yet. Training and selection are done; the exam waits for it."
have "$RUNS/exam/report.json" || step "$RUNS/exam.log" exam --runs "$RUNS"
require "$RUNS/exam/report.json" "probe-a2 runs only after the exam has reported."
have "$RUNS/probe/report.json" || step "$RUNS/probe.log" probe-a2 --runs "$RUNS"
(( PLAN )) || echo "$(date -u +%FT%TZ) done"
