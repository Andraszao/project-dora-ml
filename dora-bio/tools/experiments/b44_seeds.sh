#!/usr/bin/env bash
# Brick 44, part B (pre-registered in PATHWAY.md with its amendment): brick 38's scoreboard with three seeds. Seed 2026
# is brick 38's own runs (runs/scoreboard, and Q18's CAREamics Noise2Void on MreB, nucleoid and CARE 2D); seeds 2027 and
# 2028 repeat every training run of DORA's default and CAREamics Noise2Void and N2V2 at the same budget (30 x 50 steps,
# batch 16, 64 px patches). Every run's per-image scores are written unrounded (--scores), and `dora-bio seed-bootstrap`
# gives each set's reading on the wider of the two-level paired bootstrap and the seed-level t interval.
#   CAREAMICS_PYTHON=VENV/bin/python tools/experiments/b44_seeds.sh   (~2.5 h CPU; needs brick 38's data and runs)
# Output: runs/b44/seeds/ (s2027/, s2028/, scores/, bootstrap.txt).
set -euo pipefail
cd "$(dirname "$0")/../.."
OUT=runs/b44/seeds SB=runs/scoreboard Q18=runs/q18
PY="${CAREAMICS_PYTHON:?set CAREAMICS_PYTHON to a python with tools/experiments/requirements-careamics.txt installed}"
mkdir -p "$OUT/scores"
dotnet build tools/DoraBio.Cli -c Release -v q >/dev/null
CLI=(dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll)
EXT=(deepbacs-mreb deepbacs-nucleoid zerocost-care2d mdc25-tribolium-2d biosr-ccps-2d)
Q18_SETS=" deepbacs-mreb deepbacs-nucleoid zerocost-care2d "

# 1. Seeds 2027 and 2028: every scoreboard training run again.
for seed in 2027 2028; do
  dir="$OUT/s$seed"; mkdir -p "$dir"
  # --unet residual: this run's U-Net, routed Noise2Void's default until brick 52 made N2V2's the default; named so it reproduces.
  budget=(--epochs 30 --steps 50 --batch 16 --patch 64 --seed "$seed" --mode n2v --unet residual --journey "$dir/journey.json")
  if [[ ! -f "$dir/dora_fmd.bin" ]]; then
    echo "=== seed $seed: DORA default on fmd"
    "${CLI[@]}" train --data data/fmd --fmd-frames 4 --fmd-levels raw "${budget[@]}" --out "$dir/dora_fmd.bin" \
      --describe "FMD raw training frames, 4 per FOV: brick 44 seed $seed" > "$dir/dora_fmd.train.log"
  fi
  for d in "${EXT[@]}"; do
    [[ -f "$dir/dora_$d.bin" ]] && continue
    echo "=== seed $seed: DORA default on $d"
    "${CLI[@]}" train --ext "$d" --data data/ext "${budget[@]}" --out "$dir/dora_$d.bin" \
      --describe "$d training split, noisy images only: brick 44 seed $seed" > "$dir/dora_$d.train.log"
  done
  for d in fmd-raw "${EXT[@]}"; do
    for v in n2v n2v2; do
      [[ -f "$dir/careamics_$v/$d/timing.json" ]] && continue
      flag=(); [[ "$v" == n2v2 ]] && flag=(--n2v2)
      echo "=== seed $seed: CAREamics $v on $d"
      "$PY" tools/experiments/ext_careamics.py --algorithm n2v "${flag[@]}" --drop-checkpoints --seed "$seed" --dataset "$d" --root data/ext \
        --out "$dir" > "$dir/careamics_${v}_$d.log" 2>&1
    done
  done
done

# 2. Per-image scores, unrounded, for all three seeds.
dora_args() {   # dora_args <dir> <set>
  local args=(--weights "$1/dora_$2.bin")
  [[ -f "$1/dora_$2.correlated.bin" ]] && args+=(--weights-correlated "$1/dora_$2.correlated.bin")
  echo "${args[@]}"
}
careamics_dir() {   # careamics_dir <seed> <variant> <set>: where that run's predictions are
  local seed="$1" v="$2" d="$3"
  if [[ "$seed" != 2026 ]]; then echo "$OUT/s$seed/careamics_$v/$d"
  elif [[ "$v" == n2v && "$Q18_SETS" == *" $d "* ]]; then echo "$Q18/careamics_n2v/$d"
  else echo "$SB/careamics_$v/$d"; fi
}
for seed in 2026 2027 2028; do
  dir="$SB"; [[ "$seed" != 2026 ]] && dir="$OUT/s$seed"
  s="$OUT/scores/s$seed"; mkdir -p "$s"
  [[ -f "$s/dora_fmd.tsv" ]] || "${CLI[@]}" fmd-eval $(dora_args "$dir" fmd) --root data/fmd --levels raw --scores "$s/dora_fmd.tsv" >/dev/null
  for v in n2v n2v2; do
    [[ -f "$s/${v}_fmd.tsv" ]] || "${CLI[@]}" fmd-eval --predictions "$(careamics_dir "$seed" "$v" fmd-raw)" --root data/fmd --scores "$s/${v}_fmd.tsv" >/dev/null
  done
  for d in "${EXT[@]}"; do
    [[ -f "$s/dora_$d.tsv" ]] || "${CLI[@]}" ext-eval --dataset "$d" $(dora_args "$dir" "$d") --scores "$s/dora_$d.tsv" >/dev/null
    for v in n2v n2v2; do
      [[ -f "$s/${v}_$d.tsv" ]] || "${CLI[@]}" ext-eval --dataset "$d" --predictions "$(careamics_dir "$seed" "$v" "$d")" --scores "$s/${v}_$d.tsv" >/dev/null
    done
  done
done

# Disk: once every score file exists, the new seeds' prediction TIFFs go (the unrounded scores are the record; seed
# 2026's stay, as gate 38 reproduces them).
all_scored=1
for seed in 2026 2027 2028; do for m in dora n2v n2v2; do for d in fmd "${EXT[@]}"; do
  [[ -s "$OUT/scores/s$seed/${m}_$d.tsv" ]] || all_scored=0
done; done; done
(( all_scored )) && find "$OUT/s2027" "$OUT/s2028" -path "*/careamics_*" -name "*.tif" -delete

# 3. Each set's reading (CARE 2D is reported, not read: Q20).
files() { echo "$OUT/scores/s2026/$1_$2.tsv,$OUT/scores/s2027/$1_$2.tsv,$OUT/scores/s2028/$1_$2.tsv"; }
for d in fmd "${EXT[@]}"; do
  "${CLI[@]}" seed-bootstrap --set "$d" --dora "$(files dora "$d")" --n2v "$(files n2v "$d")" --n2v2 "$(files n2v2 "$d")"
done | tee "$OUT/bootstrap.txt"
