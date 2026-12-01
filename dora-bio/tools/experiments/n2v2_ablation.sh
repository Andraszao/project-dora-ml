#!/usr/bin/env bash
# Brick 47 (pre-registered in PATHWAY.md, "Bricks 46–47 pre-registration", 5f18f10, before brick 46's code existed):
# N2V2's pieces against the routed Noise2Void default, on brick 44 part B's sets, budget (30 x 50 steps, batch 16,
# 64 px patches) and seeds (2026-2028).
#   B0  the routed default as shipped: part B's runs, reused (runs/scoreboard for seed 2026, runs/b44/seeds/s2027, s2028)
#   B1  --replacement median   (both routed networks)
#   B2  --n2v2-unet            (the independent-noise U-Net only)
#   B3  both
# On a set where every training image routes to the structured network (all three of B0's logs say so, and every new
# log must agree), the U-Net option can't reach anything: B2's runs are B0's and B3's are B1's, and one B2 run per such
# set (seed 2026) is retrained and must equal B0's bit for bit (content hash).
#   tools/experiments/n2v2_ablation.sh      needs data/fmd, data/ext and part B's runs (brick 44)
# Output: runs/b47/ (s<seed>/<arm>/ models and logs, confirm/, val/ per-image validation scores, routing.txt,
# validation.txt = the selection, written to .tmp files and renamed once complete). Validation only: the test splits are
# scored by a later step, once, and only if validation chose an arm other than B0.
set -euo pipefail
cd "$(dirname "$0")/../.."
OUT=runs/b47
mkdir -p "$OUT"
dotnet build tools/DoraBio.Cli -c Release -v q >/dev/null
CLI=(dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll)
SETS=(fmd deepbacs-mreb deepbacs-nucleoid zerocost-care2d mdc25-tribolium-2d biosr-ccps-2d)
SEEDS=(2026 2027 2028)
# --unet residual: this run's U-Net, routed Noise2Void's default until brick 52 made N2V2's the default; named so it reproduces.
declare -A FLAGS=([B1]="--unet residual --replacement median" [B2]="--n2v2-unet" [B3]="--replacement median --n2v2-unet")

b0_dir() { [[ "$1" == 2026 ]] && echo runs/scoreboard || echo "runs/b44/seeds/s$1"; }
noise_line() { sed -n 's/.*noise check: \([0-9]* of [0-9]*\) training images.*/\1/p' "$1"; }

# 1. Routing, from B0's three logs: which sets route every training image to the structured network.
declare -A STRUCTURED=()
{
  for d in "${SETS[@]}"; do
    lines=()
    for seed in "${SEEDS[@]}"; do lines+=("$(noise_line "$(b0_dir "$seed")/dora_$d.train.log")"); done
    [[ -n "${lines[0]}" && "${lines[0]}" == "${lines[1]}" && "${lines[1]}" == "${lines[2]}" ]] \
      || { echo "B0's noise-check lines differ or are missing on $d: ${lines[*]}" >&2; exit 1; }
    read -r flagged _ total <<<"${lines[0]}"
    kind="mixed"; (( flagged == 0 )) && kind="independent only"; (( flagged == total )) && { kind="structured only"; STRUCTURED[$d]=1; }
    echo "$d: B0's noise check, every seed: $flagged of $total training images correlated ($kind)"
  done
} > "$OUT/routing.txt.tmp"

model_dir() {   # model_dir <arm> <seed> <set>
  local arm="$1" seed="$2" d="$3"
  if [[ -n "${STRUCTURED[$d]:-}" && "$arm" == B2 ]]; then arm=B0; fi
  if [[ -n "${STRUCTURED[$d]:-}" && "$arm" == B3 ]]; then arm=B1; fi
  [[ "$arm" == B0 ]] && b0_dir "$seed" || echo "$OUT/s$seed/$arm"
}
weights_args() {   # weights_args <dir> <set>
  local args=(--weights "$1/dora_$2.bin")
  [[ -f "$1/dora_$2.correlated.bin" ]] && args+=(--weights-correlated "$1/dora_$2.correlated.bin")
  echo "${args[@]}"
}
train() {   # train <out.bin> <seed> <label> <set> <flags...>
  local out="$1" seed="$2" label="$3" d="$4"; shift 4
  [[ -f "$out" ]] && return 0
  local data=(--ext "$d" --data data/ext) what="$d training split, noisy images only"
  [[ "$d" == fmd ]] && { data=(--data data/fmd --fmd-frames 4 --fmd-levels raw); what="FMD raw training frames, 4 per FOV"; }
  echo "=== $label on $d, seed $seed"
  "${CLI[@]}" train "${data[@]}" --epochs 30 --steps 50 --batch 16 --patch 64 --seed "$seed" --mode n2v "$@" \
    --out "$out" --describe "$what: brick 47 $label seed $seed" > "${out%.bin}.train.log"
  tail -1 "${out%.bin}.train.log"
}

# 2. B1-B3 (B2 and B3 only where the U-Net is trained). Every new log's noise check must say what B0's did.
for seed in "${SEEDS[@]}"; do
  for arm in B1 B2 B3; do
    for d in "${SETS[@]}"; do
      [[ -n "${STRUCTURED[$d]:-}" && "$arm" != B1 ]] && continue
      dir="$OUT/s$seed/$arm"; mkdir -p "$dir"
      read -ra flags <<<"${FLAGS[$arm]}"
      train "$dir/dora_$d.bin" "$seed" "$arm" "$d" "${flags[@]}"
      [[ "$(noise_line "$dir/dora_$d.train.log")" == "$(noise_line "$(b0_dir "$seed")/dora_$d.train.log")" ]] \
        || { echo "$arm seed $seed on $d: the noise check differs from B0's" >&2; exit 1; }
    done
  done
done

# 3. The shortcut's check: on each structured-only set, B2 retrained (seed 2026) equals B0 bit for bit.
hash_of() { "${CLI[@]}" info --weights "$1" | sed -n 's/^content hash *: //p'; }
mkdir -p "$OUT/confirm"
for d in "${SETS[@]}"; do
  [[ -n "${STRUCTURED[$d]:-}" ]] || continue
  train "$OUT/confirm/dora_$d.bin" 2026 B2 "$d" --n2v2-unet
  [[ "$(noise_line "$OUT/confirm/dora_$d.train.log")" == "$(noise_line "runs/scoreboard/dora_$d.train.log")" ]] \
    || { echo "B2's confirmation run on $d routed differently from B0" >&2; exit 1; }
  [[ ! -f "$OUT/confirm/dora_$d.correlated.bin" ]] || { echo "B2's confirmation run on $d trained a second network" >&2; exit 1; }
  a="$(hash_of "runs/scoreboard/dora_$d.bin")" b="$(hash_of "$OUT/confirm/dora_$d.bin")"
  [[ "$a" == "$b" ]] || { echo "B2 retrained on $d ($b) differs from B0 ($a): the shortcut doesn't hold" >&2; exit 1; }
  echo "$d: B2 retrained with --n2v2-unet, seed 2026, equals B0 bit for bit ($a); B2 = B0 and B3 = B1 on every seed" >> "$OUT/routing.txt.tmp"
done
mv "$OUT/routing.txt.tmp" "$OUT/routing.txt"

# 4. Every arm on every seed's validation images: each run's held-out training images (FMD: its validation plan, raw).
for seed in "${SEEDS[@]}"; do
  v="$OUT/val/s$seed"; mkdir -p "$v"
  for arm in B0 B1 B2 B3; do
    for d in "${SETS[@]}"; do
      tsv="$v/${arm}_$d.tsv"
      [[ -s "$tsv" ]] && continue
      if [[ -n "${STRUCTURED[$d]:-}" && "$arm" == B2 ]]; then cp "$v/B0_$d.tsv" "$tsv"; continue; fi   # the same model
      if [[ -n "${STRUCTURED[$d]:-}" && "$arm" == B3 ]]; then cp "$v/B1_$d.tsv" "$tsv"; continue; fi
      read -ra w <<<"$(weights_args "$(model_dir "$arm" "$seed" "$d")" "$d")"
      if [[ "$d" == fmd ]]; then
        "${CLI[@]}" fmd-eval "${w[@]}" --root data/fmd --levels raw --validation-seed "$seed" --scores "$tsv" >/dev/null
      else
        "${CLI[@]}" ext-eval --dataset "$d" "${w[@]}" --split validation --seed "$seed" --scores "$tsv" >/dev/null
      fi
    done
  done
done

# 5. The selection, by the pre-registered rule.
python3 -I tools/experiments/n2v2_reading.py "$OUT/val" > "$OUT/validation.txt.tmp"
mv "$OUT/validation.txt.tmp" "$OUT/validation.txt"
cat "$OUT/routing.txt" "$OUT/validation.txt"
