#!/usr/bin/env bash
# Brick 44, part A (pre-registered in PATHWAY.md, "Brick 44 pre-registration"): does DORA make cleaner images worse?
# FMD test_mix at raw, avg2, avg4, avg8 and avg16, four paths:
#   A1 the bundled model; A2 the routed default trained on raw FMD frames (Q19's pair, what `train --mode n2v` makes);
#   A3 the app's Adapt to sample (20 steps from the bundled model on each image); A4 the routed default trained on that
#   level's own training frames (brick 38's budget, seed 2026; 4 frames per FOV, FOV 19 never).
# The clean-input warning's threshold is chosen first, on FMD's validation plan only, then every test level is scored.
#   tools/experiments/b44_harm.sh        (needs data/fmd, runs/q19 and runs/p3; ~30 min CPU, most of it A4's training)
# Output: runs/b44/ (threshold.txt, harm_<level>.txt, the A4 models and their logs). The CLI runs from a private copy,
# so rebuilding the repo meanwhile can't change a run halfway.
set -euo pipefail
cd "$(dirname "$0")/../.."
OUT=runs/b44
mkdir -p "$OUT"
dotnet build tools/DoraBio.Cli -c Release -v q >/dev/null
rm -rf "$OUT/cli" && cp -r tools/DoraBio.Cli/bin/Release/net8.0 "$OUT/cli"
CLI=(dotnet "$OUT/cli/dora-bio.dll")
# --unet residual: this run's U-Net, routed Noise2Void's default until brick 52 made N2V2's the default; named so it reproduces.
BUDGET=(--epochs 30 --steps 50 --batch 16 --patch 64 --seed 2026 --mode n2v --unet residual --journey "$OUT/journey.json")
BUNDLED=godot/models/dora_bio_weights.bin
DEFAULT=runs/q19/fmd_unet_indep.bin+runs/p3/n2v_corr.bin
for f in "$BUNDLED" runs/q19/fmd_unet_indep.bin runs/p3/n2v_corr.bin; do [[ -f "$f" ]] || { echo ">> missing $f"; exit 1; }; done

own() {   # own <level>: A4's model, or its routed pair when that level's training images held both noise kinds
  local w="$OUT/own_$1.bin"
  if [[ -f "$OUT/own_$1.correlated.bin" ]]; then echo "$w+$OUT/own_$1.correlated.bin"; else echo "$w"; fi
}

# A4: the default trained on the cleaner frames themselves.
for level in avg2 avg4 avg8 avg16; do
  [[ -f "$OUT/own_$level.bin" ]] && continue
  echo "=== A4: the routed default trained on FMD $level"
  "${CLI[@]}" train --data data/fmd --fmd-frames 4 --fmd-levels "$level" "${BUDGET[@]}" --out "$OUT/own_$level.bin" \
    --describe "FMD $level training frames, 4 per FOV: brick 44 part A" > "$OUT/own_$level.train.log"
  tail -1 "$OUT/own_$level.train.log"
done

# The warning's threshold, from validation only (never test_mix).
"${CLI[@]}" harm-eval --root data/fmd --validation-seed 2026 --default "$DEFAULT" --choose-threshold | tee "$OUT/threshold.txt"
tau="$(sed -n 's/^chosen threshold: //p' "$OUT/threshold.txt")"
[[ -n "$tau" ]] || { echo ">> no threshold chosen"; exit 1; }

# Every test_mix level (no A4 at raw: there it is A2).
"${CLI[@]}" harm-eval --root data/fmd --level raw --bundled "$BUNDLED" --default "$DEFAULT" --threshold "$tau" | tee "$OUT/harm_raw.txt"
for level in avg2 avg4 avg8 avg16; do
  "${CLI[@]}" harm-eval --root data/fmd --level "$level" --bundled "$BUNDLED" --default "$DEFAULT" --own "$(own "$level")" \
    --threshold "$tau" | tee "$OUT/harm_$level.txt"
done
echo "=== part A done: $OUT"
