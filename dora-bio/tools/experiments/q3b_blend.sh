#!/usr/bin/env bash
# Quality pass Q3b, gate 54 (pre-registered in PATHWAY.md, "Q3b pre-registration: the posterior blend with a noise estimate
# that sees correlation"), steps 4 and 5, after the estimator guard passed (tools/experiments/q3b_guard.sh, the q3b-guard
# block in docs/RESULTS.md):
#   tools/experiments/q3b_blend.sh validation   A2' and A4' (today's default retrained), then FMD's validation plan alone
#                                                picks N3 or N4 and gives the trust map's tau and the diagnostic's tau'
#   tools/experiments/q3b_blend.sh test         only once the validation block is committed and pushed: the chosen arm
#                                                once on each test_mix level
# Paths: A1 the bundled model and A3 Adapt to sample, as part A; A2' the routed default trained on FMD's raw frames and A4'
# on each level's own frames, with today's default (routed Noise2Void, N2V2's U-Net since brick 52) and part A's settings
# and seed (brick 44's b44_harm.sh without its --unet residual). Needs data/fmd; about an hour of CPU, most of it training.
# Output: runs/q3b/ (the models and their logs, validation.txt, test_<level>.txt). Each result is written to a .tmp file and
# renamed once complete, and a finished file is never rerun: the test is single-shot. The CLI runs from a private copy, so
# rebuilding the repo meanwhile can't change a run halfway.
set -euo pipefail
cd "$(dirname "$0")/../.."
stage="${1:-}"
[[ "$stage" == validation || "$stage" == test ]] || { echo "usage: $0 validation|test" >&2; exit 2; }
OUT=runs/q3b
mkdir -p "$OUT"
[[ -s "$OUT/guard.txt" && "$(tail -1 "$OUT/guard.txt")" == "guard: PASS"* ]] \
  || { echo ">> the estimator guard hasn't passed (runs/q3b/guard.txt): no path is retrained and no blend is measured" >&2; exit 1; }
BUNDLED=godot/models/dora_bio_weights.bin
[[ -f "$BUNDLED" ]] || { echo ">> missing $BUNDLED" >&2; exit 1; }

if [[ "$stage" == validation ]]; then
  dotnet build tools/DoraBio.Cli -c Release -v q >/dev/null
  rm -rf "$OUT/cli" && cp -r tools/DoraBio.Cli/bin/Release/net8.0 "$OUT/cli"
fi
[[ -f "$OUT/cli/dora-bio.dll" ]] || { echo ">> no private CLI in $OUT/cli: run the validation stage first" >&2; exit 1; }
CLI=(dotnet "$OUT/cli/dora-bio.dll")
# Part A's budget and seed, with today's default network (no --unet: N2V2's U-Net since brick 52).
BUDGET=(--epochs 30 --steps 50 --batch 16 --patch 64 --seed 2026 --mode n2v --journey "$OUT/journey.json")

pair() {   # pair <level>: the model trained on that level, or its routed pair when its training images held both noise kinds
  local w="$OUT/own_$1.bin"
  if [[ -f "$OUT/own_$1.correlated.bin" ]]; then echo "$w+$OUT/own_$1.correlated.bin"; else echo "$w"; fi
}

if [[ "$stage" == validation ]]; then
  # A2' (raw) and A4' (avg2-avg16): the routed default trained on that level's training frames (4 per FOV, FOV 19 never).
  for level in raw avg2 avg4 avg8 avg16; do
    [[ -f "$OUT/own_$level.bin" ]] && continue
    echo "=== A$([[ $level == raw ]] && echo 2 || echo 4)': the routed default trained on FMD $level"
    "${CLI[@]}" train --data data/fmd --fmd-frames 4 --fmd-levels "$level" "${BUDGET[@]}" --out "$OUT/own_$level.bin" \
      --describe "FMD $level training frames, 4 per FOV: Q3b's A2'/A4' (today's default)" > "$OUT/own_$level.train.log"
    tail -1 "$OUT/own_$level.train.log"
  done
fi
COMMON=(--q3b --root data/fmd --bundled "$BUNDLED" --default "$(pair raw)" --own-pattern "$OUT/own_{level}.bin")

if [[ "$stage" == validation ]]; then
  if [[ ! -s "$OUT/validation.txt" ]]; then
    echo "=== Q3b validation (FMD's validation plan, seed 2026, every level)"
    "${CLI[@]}" blend-eval "${COMMON[@]}" --validation-seed 2026 > "$OUT/validation.txt.tmp"
    mv "$OUT/validation.txt.tmp" "$OUT/validation.txt"
  fi
  cat "$OUT/validation.txt"
  exit 0
fi

# The test: once, after the validation block is in docs/RESULTS.md, committed and pushed.
grep -q "<!-- q3b-validation -->" docs/RESULTS.md || { echo ">> record, commit and push the q3b-validation block first" >&2; exit 1; }
arm="$(sed -n 's/^chosen arm: \([^ ]*\) .*/\1/p' "$OUT/validation.txt")"
tau="$(sed -n 's/^trust threshold.*: tau \([0-9.]*\) .*/\1/p' "$OUT/validation.txt")"
warning="$(sed -n "s/^clean-input warning on N3's sigma.*: tau' \([0-9.Ee+-]*\) (fires.*/\1/p" "$OUT/validation.txt")"
[[ -n "$arm" && -n "$tau" && -n "$warning" ]] || { echo ">> validation.txt names no arm, tau or tau'" >&2; exit 1; }
echo "chosen arm $arm, tau $tau, tau' $warning"
for level in raw avg2 avg4 avg8 avg16; do
  [[ -s "$OUT/test_$level.txt" ]] && continue
  echo "=== Q3b test, $level"
  "${CLI[@]}" blend-eval "${COMMON[@]}" --level "$level" --arm "$arm" --tau "$tau" --warning-tau "$warning" > "$OUT/test_$level.txt.tmp"
  mv "$OUT/test_$level.txt.tmp" "$OUT/test_$level.txt"
done
grep -h -E "^A[1-4]" "$OUT"/test_*.txt
