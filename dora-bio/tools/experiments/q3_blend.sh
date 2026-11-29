#!/usr/bin/env bash
# Quality pass Q3, gate 45 (pre-registered in PATHWAY.md, "Q3 pre-registration: a per-pixel posterior blend"): brick 44
# part A's four paths with the posterior blend. First FMD's validation plan alone picks one of the eight arms (the guard,
# the cells, the chosen arm) and the trust map's τ; then the chosen arm runs once on each test_mix level.
#   tools/experiments/q3_blend.sh        needs data/fmd and part A's models (runs/q19, runs/p3, runs/b44/own_*.bin)
# Output: runs/q3/validation.txt and runs/q3/test_<level>.txt, each written to a .tmp file and renamed once complete; a
# finished file is never rerun (the test is single-shot: delete nothing to "try again").
set -euo pipefail
cd "$(dirname "$0")/../.."
OUT=runs/q3
mkdir -p "$OUT"
dotnet build tools/DoraBio.Cli -c Release -v q >/dev/null
CLI=(dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll)
COMMON=(--root data/fmd --bundled godot/models/dora_bio_weights.bin --default runs/q19/fmd_unet_indep.bin+runs/p3/n2v_corr.bin
        --own-pattern "runs/b44/own_{level}.bin")

if [[ ! -s "$OUT/validation.txt" ]]; then
  echo "=== Q3 validation (FMD's validation plan, seed 2026, every level)"
  "${CLI[@]}" blend-eval "${COMMON[@]}" --validation-seed 2026 > "$OUT/validation.txt.tmp"
  mv "$OUT/validation.txt.tmp" "$OUT/validation.txt"
fi
arm="$(sed -n 's/^chosen arm: \([^ ]*\) .*/\1/p' "$OUT/validation.txt")"
tau="$(sed -n 's/^trust threshold.*: tau \([0-9.]*\) .*/\1/p' "$OUT/validation.txt")"
[[ -n "$arm" && -n "$tau" ]] || { echo "validation.txt names no arm or tau" >&2; exit 1; }
echo "chosen arm $arm, tau $tau"

for level in raw avg2 avg4 avg8 avg16; do
  [[ -s "$OUT/test_$level.txt" ]] && continue
  echo "=== Q3 test, $level"
  "${CLI[@]}" blend-eval "${COMMON[@]}" --level "$level" --arm "$arm" --tau "$tau" > "$OUT/test_$level.txt.tmp"
  mv "$OUT/test_$level.txt.tmp" "$OUT/test_$level.txt"
done
grep -h -E "^A[1-4] " "$OUT"/test_*.txt
