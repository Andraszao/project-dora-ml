#!/usr/bin/env bash
# Brick 50 (pre-registered in PATHWAY.md, "Bricks 49–50 pre-registration", 0a27f6b, before brick 49's code): NAF blocks
# against the routed Noise2Void default, on brick 44 part B's sets and seeds (2026-2028), at equal measured CPU training time
# (runs/b50/budget.txt, from tools/experiments/naf_budget.sh, fixed before any run).
#   N0   the routed default as shipped: part B's runs, reused (its validation scores and MreB fidelity are brick 48's E0's)
#   N1   --naf --steps-independent S1               (NAF blocks in the independent-noise U-Net)
#   N2   --naf --n2v2-unet --steps-independent S2   (with N2V2's changes)
# The structured network is the same in every arm (30 x 50 steps): on a set where every image routes to it (Tribolium,
# CARE 2D) N1 and N2 are N0, confirmed by retraining N1 (seed 2026) on each such set, and on FMD every NAF run's structured
# network must equal N0's bit for bit. Every log's noise check must match B0's.
#   tools/experiments/naf_ablation.sh      needs data/fmd, data/ext, part B's runs, runs/b47, runs/b48, runs/b50/budget.txt
# Output: runs/b50/ (s<seed>/<arm>/, confirm/, val/, routing.txt, validation.txt). Validation only.
set -euo pipefail
cd "$(dirname "$0")/../.."
OUT=runs/b50 B48=runs/b48 B47=runs/b47
[[ -s "$OUT/budget.txt" ]] || { echo "runs/b50/budget.txt is missing: run tools/experiments/naf_budget.sh first" >&2; exit 1; }
S1="$(sed -n 's/.*N1 \([0-9]*\) (50 x.*/\1/p' "$OUT/budget.txt")"
S2="$(sed -n 's/.*N2 \([0-9]*\) (50 x.*/\1/p' "$OUT/budget.txt")"
[[ -n "$S1" && -n "$S2" ]] || { echo "runs/b50/budget.txt names no step counts" >&2; exit 1; }
dotnet build tools/DoraBio.Cli -c Release -v q >/dev/null
CLI=(dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll)
SETS=(fmd deepbacs-mreb deepbacs-nucleoid zerocost-care2d mdc25-tribolium-2d biosr-ccps-2d)
SEEDS=(2026 2027 2028)
# --unet residual: this run's U-Net, routed Noise2Void's default until brick 52 made N2V2's the default; named so it reproduces.
declare -A FLAGS=([N1]="--unet residual --naf --steps-independent $S1" [N2]="--naf --n2v2-unet --steps-independent $S2")

b0_dir() { [[ "$1" == 2026 ]] && echo runs/scoreboard || echo "runs/b44/seeds/s$1"; }
noise_line() { sed -n 's/.*noise check: \([0-9]* of [0-9]*\) training images.*/\1/p' "$1"; }
declare -A STRUCTURED=()
while read -r d; do STRUCTURED[$d]=1; done < <(sed -n 's/^\([^:]*\): B0.s noise check.*(structured only)$/\1/p' "$B47/routing.txt")
(( ${#STRUCTURED[@]} > 0 )) || { echo "runs/b47/routing.txt names no structured-only set" >&2; exit 1; }
model_dir() {   # model_dir <arm> <seed> <set>
  if [[ "$1" == N0 || -n "${STRUCTURED[$3]:-}" ]]; then b0_dir "$2"; else echo "$OUT/s$2/$1"; fi
}
weights_args() {
  local args=(--weights "$1/dora_$2.bin")
  [[ -f "$1/dora_$2.correlated.bin" ]] && args+=(--weights-correlated "$1/dora_$2.correlated.bin")
  echo "${args[@]}"
}
hash_of() { "${CLI[@]}" info --weights "$1" | sed -n 's/^content hash *: //p'; }
train() {   # train <out.bin> <seed> <label> <set> <flags...>
  local out="$1" seed="$2" label="$3" d="$4"; shift 4
  [[ -f "$out" ]] && return 0
  local data=(--ext "$d" --data data/ext) what="$d training split, noisy images only"
  [[ "$d" == fmd ]] && { data=(--data data/fmd --fmd-frames 4 --fmd-levels raw); what="FMD raw training frames, 4 per FOV"; }
  echo "=== $label on $d, seed $seed"
  "${CLI[@]}" train "${data[@]}" --epochs 30 --steps 50 --batch 16 --patch 64 --seed "$seed" --mode n2v "$@" \
    --out "$out" --describe "$what: brick 50 $label seed $seed" > "${out%.bin}.train.log"
  tail -1 "${out%.bin}.train.log"
}

# 1. N1 and N2 where the independent-noise U-Net is trained; logs checked against B0's; FMD's structured network = N0's.
for seed in "${SEEDS[@]}"; do
  for a in N1 N2; do
    for d in "${SETS[@]}"; do
      [[ -n "${STRUCTURED[$d]:-}" ]] && continue
      dir="$OUT/s$seed/$a"; mkdir -p "$dir"
      read -ra f <<<"${FLAGS[$a]}"
      train "$dir/dora_$d.bin" "$seed" "$a" "$d" "${f[@]}"
      [[ "$(noise_line "$dir/dora_$d.train.log")" == "$(noise_line "$(b0_dir "$seed")/dora_$d.train.log")" ]] \
        || { echo "$a seed $seed on $d: the noise check differs from B0's" >&2; exit 1; }
      if [[ -f "$(b0_dir "$seed")/dora_$d.correlated.bin" ]]; then
        [[ "$(hash_of "$dir/dora_$d.correlated.bin")" == "$(hash_of "$(b0_dir "$seed")/dora_$d.correlated.bin")" ]] \
          || { echo "$a seed $seed on $d: the structured network differs from N0's" >&2; exit 1; }
      fi
    done
  done
done

# 2. The shortcut's check: on each structured-only set, N1 retrained (seed 2026) equals N0 bit for bit.
mkdir -p "$OUT/confirm"
: > "$OUT/routing.txt.tmp"
for d in "${SETS[@]}"; do
  [[ -n "${STRUCTURED[$d]:-}" ]] || continue
  read -ra f <<<"${FLAGS[N1]}"
  train "$OUT/confirm/dora_$d.bin" 2026 N1 "$d" "${f[@]}"
  a="$(hash_of "runs/scoreboard/dora_$d.bin")" b="$(hash_of "$OUT/confirm/dora_$d.bin")"
  [[ "$a" == "$b" ]] || { echo "N1 retrained on $d ($b) differs from N0 ($a): the shortcut doesn't hold" >&2; exit 1; }
  echo "$d: every image routes to the structured network (brick 47); N1 retrained, seed 2026, equals N0 bit for bit ($a); N1 = N2 = N0 on every seed" >> "$OUT/routing.txt.tmp"
done
for seed in "${SEEDS[@]}"; do
  echo "fmd, seed $seed: N1's and N2's structured networks equal N0's bit for bit ($(hash_of "$(b0_dir "$seed")/dora_fmd.correlated.bin"))" >> "$OUT/routing.txt.tmp"
done
mv "$OUT/routing.txt.tmp" "$OUT/routing.txt"

# 3. Validation: N0's scores and MreB fidelity are brick 48's E0's (the same models and images); N1 and N2 scored here.
for seed in "${SEEDS[@]}"; do
  v="$OUT/val/s$seed"; mkdir -p "$v"
  for d in "${SETS[@]}"; do cp "$B48/val/s$seed/E0_$d.tsv" "$v/N0_$d.tsv"; done
  cp "$B48/val/s$seed/E0_fidelity.txt" "$v/N0_fidelity.txt"
  for a in N1 N2; do
    for d in "${SETS[@]}"; do
      tsv="$v/${a}_$d.tsv"
      [[ -s "$tsv" ]] && continue
      if [[ -n "${STRUCTURED[$d]:-}" ]]; then cp "$v/N0_$d.tsv" "$tsv"; continue; fi   # the same model
      read -ra w <<<"$(weights_args "$(model_dir "$a" "$seed" "$d")" "$d")"
      if [[ "$d" == fmd ]]; then
        "${CLI[@]}" fmd-eval "${w[@]}" --root data/fmd --levels raw --validation-seed "$seed" --scores "$tsv" >/dev/null
      else
        "${CLI[@]}" ext-eval --dataset "$d" "${w[@]}" --split validation --seed "$seed" --scores "$tsv" >/dev/null
      fi
    done
    fid="$v/${a}_fidelity.txt"
    if [[ ! -s "$fid" ]]; then
      read -ra w <<<"$(weights_args "$(model_dir "$a" "$seed" deepbacs-mreb)" deepbacs-mreb)"
      "${CLI[@]}" fidelity --dataset deepbacs-mreb "${w[@]}" --split validation --seed "$seed" > "$fid.tmp"
      mv "$fid.tmp" "$fid"
    fi
  done
done

# 4. The selection, by the pre-registered rule.
python3 -I tools/experiments/naf_reading.py "$OUT/val" > "$OUT/validation.txt.tmp"
mv "$OUT/validation.txt.tmp" "$OUT/validation.txt"
cat "$OUT/budget.txt" "$OUT/routing.txt" "$OUT/validation.txt"
