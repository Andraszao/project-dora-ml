#!/usr/bin/env bash
# Quality pass Q3b, gate 54 (pre-registered in PATHWAY.md, "Q3b pre-registration: the posterior blend with a noise estimate
# that sees correlation"), step 3: the estimator guard on FMD's validation plan, before any path is retrained or any blend
# runs. It needs no model: N3 reads the input frame alone, N4's frame mean is N3's, and the cells follow the noise check.
#   tools/experiments/q3b_guard.sh        needs data/fmd (validation only; test_mix is never read)
# Output: runs/q3b/guard.txt, written to a .tmp file and renamed once complete; a finished file is never rerun.
# If its last line is "guard: FAIL", the pass stops there (no retraining, no blend measured).
set -euo pipefail
cd "$(dirname "$0")/../.."
OUT=runs/q3b
mkdir -p "$OUT"
dotnet build tools/DoraBio.Cli -c Release -v q >/dev/null
CLI=(dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll)

if [[ ! -s "$OUT/guard.txt" ]]; then
  echo "=== Q3b estimator guard (FMD's validation plan, seed 2026, every level; no model)"
  "${CLI[@]}" blend-eval --root data/fmd --validation-seed 2026 --noise-guard > "$OUT/guard.txt.tmp"
  mv "$OUT/guard.txt.tmp" "$OUT/guard.txt"
fi
cat "$OUT/guard.txt"
