#!/usr/bin/env bash
# Brick 48 (pre-registered in PATHWAY.md, "Brick 48 pre-registration: EMA weights", de6c1bf, before any of its code): a
# bias-corrected weight average on the routed Noise2Void default, on brick 44 part B's sets, budget (30 x 50 steps,
# batch 16, 64 px patches) and seeds (2026-2028).
#   E0         the routed default as shipped: part B's runs, reused (brick 47's B0; its validation scores are brick 47's)
#   E1@d       --ema d                (both routed networks), d = 0.99 and 0.995
#   E2@d       --n2v2-unet --ema d    (brick 47's B2 with the average)
# On a set where every training image routes to the structured network (runs/b47/routing.txt; every new log must agree),
# N2V2's U-Net can't reach anything: E2@d is E1@d there, and one E2@0.99 run per such set (seed 2026) is retrained and must
# equal E1@0.99's bit for bit (content hash).
#   tools/experiments/ema_ablation.sh      needs data/fmd, data/ext, part B's runs and runs/b47
# Output: runs/b48/ (s<seed>/<arm>/ models and logs, confirm/, val/ per-image scores and MreB fidelity, routing.txt,
# validation.txt = the selection, written to .tmp files and renamed once complete). Validation only: the test splits are
# used by a later step, once, and only if validation chose an arm other than E0.
set -euo pipefail
cd "$(dirname "$0")/../.."
OUT=runs/b48 B47=runs/b47
mkdir -p "$OUT"
dotnet build tools/DoraBio.Cli -c Release -v q >/dev/null
CLI=(dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll)
SETS=(fmd deepbacs-mreb deepbacs-nucleoid zerocost-care2d mdc25-tribolium-2d biosr-ccps-2d)
SEEDS=(2026 2027 2028)
ARMS=(E1@0.99 E1@0.995 E2@0.99 E2@0.995)
# --unet residual: this run's U-Net, routed Noise2Void's default until brick 52 made N2V2's the default; named so it reproduces.
flags() { local a="$1" d="${1#*@}"; [[ "$a" == E2@* ]] && echo "--n2v2-unet --ema $d" || echo "--unet residual --ema $d"; }
dir_name() { echo "${1/@/_}"; }   # E1@0.99 -> E1_0.99

b0_dir() { [[ "$1" == 2026 ]] && echo runs/scoreboard || echo "runs/b44/seeds/s$1"; }
noise_line() { sed -n 's/.*noise check: \([0-9]* of [0-9]*\) training images.*/\1/p' "$1"; }
declare -A STRUCTURED=()
while read -r d; do STRUCTURED[$d]=1; done < <(sed -n 's/^\([^:]*\): B0.s noise check.*(structured only)$/\1/p' "$B47/routing.txt")
(( ${#STRUCTURED[@]} > 0 )) || { echo "runs/b47/routing.txt names no structured-only set" >&2; exit 1; }

model_dir() {   # model_dir <arm> <seed> <set>
  local a="$1" seed="$2" d="$3"
  [[ "$a" == E0 ]] && { b0_dir "$seed"; return; }
  [[ -n "${STRUCTURED[$d]:-}" && "$a" == E2@* ]] && a="E1@${a#*@}"
  echo "$OUT/s$seed/$(dir_name "$a")"
}
weights_args() {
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
    --out "$out" --describe "$what: brick 48 $label seed $seed" > "${out%.bin}.train.log"
  tail -1 "${out%.bin}.train.log"
}

# 1. The arms (E2 only where N2V2's U-Net is trained). Every new log's noise check must say what B0's did.
for seed in "${SEEDS[@]}"; do
  for a in "${ARMS[@]}"; do
    for d in "${SETS[@]}"; do
      [[ -n "${STRUCTURED[$d]:-}" && "$a" == E2@* ]] && continue
      dir="$OUT/s$seed/$(dir_name "$a")"; mkdir -p "$dir"
      read -ra f <<<"$(flags "$a")"
      train "$dir/dora_$d.bin" "$seed" "$a" "$d" "${f[@]}"
      [[ "$(noise_line "$dir/dora_$d.train.log")" == "$(noise_line "$(b0_dir "$seed")/dora_$d.train.log")" ]] \
        || { echo "$a seed $seed on $d: the noise check differs from B0's" >&2; exit 1; }
    done
  done
done

# 2. The shortcut's check: on each structured-only set, E2@0.99 retrained (seed 2026) equals E1@0.99 bit for bit.
hash_of() { "${CLI[@]}" info --weights "$1" | sed -n 's/^content hash *: //p'; }
mkdir -p "$OUT/confirm"
: > "$OUT/routing.txt.tmp"
for d in "${SETS[@]}"; do
  [[ -n "${STRUCTURED[$d]:-}" ]] || continue
  train "$OUT/confirm/dora_$d.bin" 2026 E2@0.99 "$d" --n2v2-unet --ema 0.99
  [[ "$(noise_line "$OUT/confirm/dora_$d.train.log")" == "$(noise_line "runs/scoreboard/dora_$d.train.log")" ]] \
    || { echo "E2's confirmation run on $d routed differently from B0" >&2; exit 1; }
  a="$(hash_of "$OUT/s2026/E1_0.99/dora_$d.bin")" b="$(hash_of "$OUT/confirm/dora_$d.bin")"
  [[ "$a" == "$b" ]] || { echo "E2@0.99 retrained on $d ($b) differs from E1@0.99 ($a): the shortcut doesn't hold" >&2; exit 1; }
  echo "$d: every image routes to the structured network (brick 47); E2@0.99 retrained, seed 2026, equals E1@0.99 bit for bit ($a); E2@d = E1@d on every seed" >> "$OUT/routing.txt.tmp"
done
mv "$OUT/routing.txt.tmp" "$OUT/routing.txt"

# 3. Every arm on every seed's validation images, and MreB's validation fidelity. E0's PSNR scores are brick 47's B0's
#    (the same models and images).
for seed in "${SEEDS[@]}"; do
  v="$OUT/val/s$seed"; mkdir -p "$v"
  for d in "${SETS[@]}"; do cp "$B47/val/s$seed/B0_$d.tsv" "$v/E0_$d.tsv"; done
  for a in E0 "${ARMS[@]}"; do
    n="$(dir_name "$a")"
    for d in "${SETS[@]}"; do
      tsv="$v/${n}_$d.tsv"
      [[ -s "$tsv" ]] && continue
      if [[ -n "${STRUCTURED[$d]:-}" && "$a" == E2@* ]]; then cp "$v/E1_${a#*@}_$d.tsv" "$tsv"; continue; fi   # the same model
      read -ra w <<<"$(weights_args "$(model_dir "$a" "$seed" "$d")" "$d")"
      if [[ "$d" == fmd ]]; then
        "${CLI[@]}" fmd-eval "${w[@]}" --root data/fmd --levels raw --validation-seed "$seed" --scores "$tsv" >/dev/null
      else
        "${CLI[@]}" ext-eval --dataset "$d" "${w[@]}" --split validation --seed "$seed" --scores "$tsv" >/dev/null
      fi
    done
    fid="$v/${n}_fidelity.txt"
    if [[ ! -s "$fid" ]]; then
      read -ra w <<<"$(weights_args "$(model_dir "$a" "$seed" deepbacs-mreb)" deepbacs-mreb)"
      "${CLI[@]}" fidelity --dataset deepbacs-mreb "${w[@]}" --split validation --seed "$seed" > "$fid.tmp"
      mv "$fid.tmp" "$fid"
    fi
  done
done

# 4. The selection, by the pre-registered rule.
python3 -I tools/experiments/ema_reading.py "$OUT/val" > "$OUT/validation.txt.tmp"
mv "$OUT/validation.txt.tmp" "$OUT/validation.txt"
cat "$OUT/routing.txt" "$OUT/validation.txt"
