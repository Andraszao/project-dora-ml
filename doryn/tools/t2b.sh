#!/usr/bin/env bash
# T2b (PATHWAY.md sections 5-9, and section 12's T2b entry): the 3 x 3 matrix, every export scored on validation, the
# choice of section 7, and the one read of the test split (section 9).
#
#   tools/t2b.sh build   copy the Release build to runs/t2b/bin (once, before the first run; the matrix uses one build)
#   tools/t2b.sh         train and score each run, then select, then the exam
#
# Every step resumes or skips what is done, so after a restart this script is run again and continues: train resumes
# from the run's checkpoint, score skips exports that have a report, select rewrites the same choice until the exam
# seals it, and the exam continues the models it has not decoded (and refuses to run once it has reported).
set -euo pipefail
cd "$(dirname "$0")/.."
RUNS=runs/t2b
N=1339                       # PATHWAY.md section 12, the owner's budget
BIN="$RUNS/bin/doryn.dll"

if [[ "${1:-}" == build ]]; then
  [[ -e "$BIN" ]] && { echo "$BIN exists: the matrix runs on one build"; exit 1; }
  dotnet build Doryn.sln -c Release >/dev/null
  mkdir -p "$RUNS/bin"
  cp -a tools/Doryn.Cli/bin/Release/net8.0/. "$RUNS/bin/"
  git rev-parse HEAD >"$RUNS/bin/COMMIT"
  echo "built $(cat "$RUNS/bin/COMMIT")"
  exit 0
fi
[[ $# -eq 0 ]] || { echo "usage: $0 [build]"; exit 64; }
[[ -e "$BIN" ]] || { echo "no $BIN: run '$0 build' first"; exit 1; }

doryn() { dotnet "$BIN" "$@"; }
stamp() { echo "$(date -u +%FT%TZ) $*"; }

for seed in 2026 2027 2028; do
  for arm in A0 A1 A2; do
    run="$RUNS/$arm-s$seed"
    mkdir -p "$run"
    stamp "train $arm-s$seed"
    doryn train --arm "$arm" --seed "$seed" --steps "$N" --out "$run" >>"$run/train.log" 2>&1
    stamp "score $arm-s$seed"
    doryn score --run "$run" >>"$run/score.log" 2>&1
  done
done
if [[ ! -e "$RUNS/exam/seal.json" ]]; then
  stamp "select"
  doryn select --runs "$RUNS" >>"$RUNS/select.log" 2>&1
fi
if [[ ! -e "$RUNS/exam/report.json" ]]; then
  stamp "exam"
  doryn exam --runs "$RUNS" >>"$RUNS/exam.log" 2>&1
fi
stamp "done"
