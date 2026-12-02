#!/usr/bin/env bash
# Brick 52 (pre-registered in PATHWAY.md, "Bricks 51–52 pre-registration", 6902b95): B2 re-checked at matched precision.
# Arms: B0 (part B's runs: runs/scoreboard for seed 2026, runs/b44/seeds/s2027|s2028) and B2 (brick 47's runs,
# runs/b47/s<seed>/B2, --n2v2-unet). Nothing is trained; every number comes from `fidelity --sweep` (brick 51).
#   tools/experiments/b2_recheck.sh step1   MreB validation (the bars), plus MreB's test split and CAREamics N2V2's saved
#                                           seed-2026 MreB outputs (reported only) -> runs/b52/step1/, runs/b52/step1.txt
#   tools/experiments/b2_recheck.sh step2   only if runs/b52/step1.txt says step 1 passed: the BioSR+ pits' test split,
#                                           once (bars), plus slope and ratio error and CAREamics' seed-2026 pits outputs
#                                           (reported) -> runs/b52/step2/, runs/b52/step2.txt
# Both MreB and the pits route every image to the independent-noise U-Net (brick 47's routing record), so no correlated
# network is involved.
set -euo pipefail
cd "$(dirname "$0")/../.."
OUT=runs/b52
SEEDS=(2026 2027 2028)
dotnet build tools/DoraBio.Cli -c Release -v q >/dev/null
CLI=(dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll)
model_dir() {   # model_dir <arm> <seed>
  if [[ "$1" == B2 ]]; then echo "runs/b47/s$2/B2"; elif [[ "$2" == 2026 ]]; then echo runs/scoreboard; else echo "runs/b44/seeds/s$2"; fi
}
for s in "${SEEDS[@]}"; do
  for f in "$(model_dir B0 "$s")/dora_deepbacs-mreb.bin" "$(model_dir B2 "$s")/dora_deepbacs-mreb.bin" \
           "$(model_dir B0 "$s")/dora_biosr-ccps-2d.bin" "$(model_dir B2 "$s")/dora_biosr-ccps-2d.bin"; do
    [[ -f "$f" ]] || { echo "missing $f" >&2; exit 1; }
    [[ ! -f "${f%.bin}.correlated.bin" ]] || { echo "$f has a correlated network; brick 52 expects none on MreB and the pits" >&2; exit 1; }
  done
done
target() { awk '$1 == "5.0" && NF == 10 { print $6 }' "$1"; }   # B0's precision at k = 5, as printed
sweep() {   # sweep <out> <fidelity args...>: written once, never overwritten
  local out="$1"; shift
  [[ -s "$out" ]] && return 0
  "${CLI[@]}" fidelity "$@" --sweep > "$out.tmp"
  mv "$out.tmp" "$out"
}

case "${1:-}" in
  step1)
    mkdir -p "$OUT/step1"
    for s in "${SEEDS[@]}"; do
      for arm in B0 B2; do   # B0 first: B2's sweeps also print the C# M2 at B0's precision, which the reading checks
        w="$(model_dir "$arm" "$s")/dora_deepbacs-mreb.bin"
        pv=() pt=()
        [[ $arm == B2 ]] && pv=(--precision-target "$(target "$OUT/step1/B0_s${s}_validation.txt")") \
                         && pt=(--precision-target "$(target "$OUT/step1/B0_s${s}_test.txt")")
        sweep "$OUT/step1/${arm}_s${s}_validation.txt" --dataset deepbacs-mreb --split validation --seed "$s" --weights "$w" "${pv[@]}"
        sweep "$OUT/step1/${arm}_s${s}_test.txt" --dataset deepbacs-mreb --weights "$w" "${pt[@]}"   # reported: seen in brick 47
      done
    done
    sweep "$OUT/step1/careamics_n2v2_s2026_test.txt" --dataset deepbacs-mreb \
      --predictions runs/scoreboard/careamics_n2v2/deepbacs-mreb --label "CAREamics N2V2, brick 38's saved outputs (seed 2026)"
    python3 -I tools/experiments/b2_recheck_reading.py step1-reported "$OUT/step1" > "$OUT/step1_reported.txt.tmp"
    mv "$OUT/step1_reported.txt.tmp" "$OUT/step1_reported.txt"
    python3 -I tools/experiments/b2_recheck_reading.py step1 "$OUT/step1" > "$OUT/step1.txt.tmp"
    mv "$OUT/step1.txt.tmp" "$OUT/step1.txt"
    cat "$OUT/step1.txt" "$OUT/step1_reported.txt"
    ;;
  step2)
    [[ -s "$OUT/step1.txt" ]] || { echo "run step1 first" >&2; exit 1; }
    grep -q '^step 1: pass' "$OUT/step1.txt" \
      || { echo "step 1 did not pass: by the pre-registration the pits' test split stays unmeasured" >&2; exit 1; }
    mkdir -p "$OUT/step2"
    for s in "${SEEDS[@]}"; do
      for arm in B0 B2; do
        w="$(model_dir "$arm" "$s")/dora_biosr-ccps-2d.bin"
        pt=()
        [[ $arm == B2 ]] && pt=(--precision-target "$(target "$OUT/step2/B0_s${s}_test.txt")")
        sweep "$OUT/step2/${arm}_s${s}_test.txt" --dataset biosr-ccps-2d --weights "$w" "${pt[@]}"
        f="$OUT/step2/${arm}_s${s}_fidelity.txt"     # reported: slope and ratio error on punctate structures
        [[ -s "$f" ]] || { "${CLI[@]}" fidelity --dataset biosr-ccps-2d --weights "$w" > "$f.tmp"; mv "$f.tmp" "$f"; }
      done
    done
    sweep "$OUT/step2/careamics_n2v2_s2026_test.txt" --dataset biosr-ccps-2d \
      --predictions runs/scoreboard/careamics_n2v2/biosr-ccps-2d --label "CAREamics N2V2, brick 38's saved outputs (seed 2026)"
    python3 -I tools/experiments/b2_recheck_reading.py step2-reported "$OUT/step2" > "$OUT/step2_reported.txt.tmp"
    mv "$OUT/step2_reported.txt.tmp" "$OUT/step2_reported.txt"
    python3 -I tools/experiments/b2_recheck_reading.py step2 "$OUT/step2" > "$OUT/step2.txt.tmp"
    mv "$OUT/step2.txt.tmp" "$OUT/step2.txt"
    cat "$OUT/step2.txt" "$OUT/step2_reported.txt"
    ;;
  *) echo "usage: $0 step1|step2" >&2; exit 64 ;;
esac
