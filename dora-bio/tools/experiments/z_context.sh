#!/usr/bin/env bash
# Brick 56 (pre-registered in PATHWAY.md, "Bricks 55–56 pre-registration", e8f6e01, with the owner's note of 2026-12-04):
# z context against per slice on MDC25 Tribolium and Planaria (16-slice patches of 64²), three seeds (2026-2028), brick
# 44 part B's budget (30 x 50 steps, batch 16, 64 px patches) for every arm.
#   Z0   today's routed Noise2Void default, per slice. On Tribolium, part B's runs (runs/scoreboard for seed 2026,
#        runs/b44/seeds/s2027 and s2028): every slice routes to the structured network there, so they are today's
#        default; seed 2027 is retrained with today's default and must equal part B's bit for bit (content hash).
#   Z1   routed Noise2Void with z ± 1 (--frames 3 --along z)
#   Z0r  per slice with --unet residual, only on a set whose training slices reach the independent-noise network
#        (the Z0 logs' routing lines decide, before any score is read): Z1's U-Net is the residual one
#   S0   supervised, per slice;   S1   supervised with z ± 1
# The guard (noise-residual --along z on each set's 2,000 training-split patches) ran before any of these and passed on
# both sets (RESULTS.md, brick 56).
#   tools/experiments/z_context.sh train          every training run (~1.5 h CPU), resumable
#   tools/experiments/z_context.sh validation     each arm on each seed's held-out patches (z-eval --split validation)
#   tools/experiments/z_context.sh test           the single test, only once the validation block is recorded
# DORA_CLI=PATH.dll runs a fixed build instead of building the working tree (the runs behind RESULTS.md used the build
# of 71a4199, copied aside, so later edits to the tree couldn't reach a running job).
# Output: runs/b56/<set>/s<seed>/<arm>.bin (+ .correlated.bin) and <arm>.train.log, routing.txt, scores/.
set -euo pipefail
cd "$(dirname "$0")/../.."
OUT=runs/b56
if [[ -n "${DORA_CLI:-}" ]]; then CLI=(dotnet "$DORA_CLI")
else dotnet build tools/DoraBio.Cli -c Release -v q >/dev/null; CLI=(dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll); fi
declare -A SET=([tribolium]=mdc25-tribolium-2d [planaria]=mdc25-planaria-2d)
SEEDS=(2026 2027 2028)
STEP="${1:?usage: z_context.sh train|validation|test}"

# Part B's Z0 runs on Tribolium.
partb() { [[ "$1" == 2026 ]] && echo runs/scoreboard/dora_mdc25-tribolium-2d.bin || echo "runs/b44/seeds/s$1/dora_mdc25-tribolium-2d.bin"; }

train() {   # train <short set> <seed> <arm> <flags...>
  local short="$1" seed="$2" arm="$3"; shift 3
  local dir="$OUT/$short/s$seed"; mkdir -p "$dir"
  [[ -f "$dir/$arm.bin" ]] && return 0
  echo "=== $short seed $seed: $arm $*"
  "${CLI[@]}" train --ext "${SET[$short]}" --data data/ext --epochs 30 --steps 50 --batch 16 --patch 64 --seed "$seed" \
    --journey "$dir/journey.json" --out "$dir/$arm.tmp.bin" "$@" \
    --describe "${SET[$short]} training split: brick 56 $arm seed $seed" > "$dir/$arm.train.log" 2>&1
  # Renamed once complete, so a stopped run leaves no file under the final name for a resumed run to skip.
  [[ -f "$dir/$arm.tmp.correlated.bin" ]] && mv "$dir/$arm.tmp.correlated.bin" "$dir/$arm.correlated.bin"
  mv "$dir/$arm.tmp.bin" "$dir/$arm.bin"
}

# Whether a set's per-slice routed runs sent training slices to the independent-noise network.
reaches_unet() { grep -q "^💾 independent noise:" "$@"; }

if [[ "$STEP" == train ]]; then
  for seed in "${SEEDS[@]}"; do train planaria "$seed" z0 --mode n2v; done
  # Z0r where needed (the routing lines, recorded before any score is read).
  for seed in "${SEEDS[@]}"; do
    log="$(partb "$seed")"
    echo "tribolium s$seed z0 (part B): $(grep -m1 '^🔎 noise check' "${log%.bin}.train.log")"
    echo "planaria s$seed z0: $(grep -m1 '^🔎 noise check' "$OUT/planaria/s$seed/z0.train.log")"
  done > "$OUT/routing.txt"
  z0r=()
  reaches_unet runs/scoreboard/dora_mdc25-tribolium-2d.train.log runs/b44/seeds/s202[78]/dora_mdc25-tribolium-2d.train.log && z0r+=(tribolium)
  reaches_unet "$OUT"/planaria/s*/z0.train.log && z0r+=(planaria)
  echo "Z0r trains on: ${z0r[*]:-no set}" >> "$OUT/routing.txt"
  for seed in "${SEEDS[@]}"; do
    for short in tribolium planaria; do
      train "$short" "$seed" z1 --mode n2v --frames 3 --along z
      train "$short" "$seed" s0 --mode supervised
      train "$short" "$seed" s1 --mode supervised --frames 3 --along z
    done
    for short in "${z0r[@]}"; do train "$short" "$seed" z0r --mode n2v --unet residual; done
  done
  # Part B's Tribolium runs are today's default: one retrained (seed 2027) must equal part B's bit for bit.
  train tribolium 2027 z0_retrain --mode n2v
  a="$("${CLI[@]}" info --weights "$(partb 2027)" | grep '^content hash')"
  b="$("${CLI[@]}" info --weights "$OUT/tribolium/s2027/z0_retrain.bin" | grep '^content hash')"
  if [[ "$a" == "$b" ]]; then echo "Z0 retrain (tribolium, seed 2027) equals part B's: $a" > "$OUT/retrain.txt"
  else echo "Z0 retrain (tribolium, seed 2027) differs from part B's: $a vs $b" > "$OUT/retrain.txt"; fi
  cat "$OUT/routing.txt" "$OUT/retrain.txt"
  exit 0
fi

# The arms each set scores: Z0r only where the routing record says it trained.
arms() {
  local a=(z0 z1)
  grep -q "^Z0r trains on: .*\b$1\b" "$OUT/routing.txt" && a+=(z0r)
  echo "${a[@]}" s0 s1
}

score() {   # score <split dir> <short> <seed> <arm> <z-eval split flags...>
  local d="$1" short="$2" seed="$3" arm="$4"; shift 4
  local out="$d/s$seed" w c=()
  mkdir -p "$out"
  [[ -f "$out/${arm}_$short.txt" ]] && return 0
  if [[ $short == tribolium && $arm == z0 ]]; then w="$(partb "$seed")"; else w="$OUT/$short/s$seed/$arm.bin"; fi
  [[ -f "$w" ]] || { echo "missing $w (run the train step first)" >&2; exit 1; }
  [[ -f "${w%.bin}.correlated.bin" ]] && c=(--weights-correlated "${w%.bin}.correlated.bin")
  echo "=== $short seed $seed: $arm ($*)"
  "${CLI[@]}" z-eval --dataset "${SET[$short]}" --root data/ext --weights "$w" "${c[@]}" "$@" \
    --scores "$out/${arm}_$short.slices.tsv" --patches "$out/${arm}_$short.patches.tsv" > "$out/${arm}_$short.txt.tmp"
  mv "$out/${arm}_$short.txt.tmp" "$out/${arm}_$short.txt"
}

if [[ "$STEP" == validation ]]; then
  [[ -f "$OUT/retrain.txt" ]] || { echo "the train step hasn't finished" >&2; exit 1; }
  for seed in "${SEEDS[@]}"; do
    for short in tribolium planaria; do
      for arm in $(arms "$short"); do score "$OUT/val" "$short" "$seed" "$arm" --split validation --seed "$seed"; done
    done
  done
  python3 -I tools/experiments/z_reading.py validation "$OUT/val" > "$OUT/validation.txt"
  cat "$OUT/validation.txt"
  exit 0
fi

if [[ "$STEP" == test ]]; then
  # Single-shot: only the arms of a decision whose validation passed, and only once the validation block is recorded.
  [[ -f "$OUT/validation.txt" ]] || { echo "run the validation step first" >&2; exit 1; }
  grep -q '<!-- z-validation -->' docs/RESULTS.md || { echo "record the validation block in docs/RESULTS.md first" >&2; exit 1; }
  passed=()
  grep -q '^validation noise2void: pass' "$OUT/validation.txt" && passed+=(z1 z0)
  grep -q '^validation supervised: pass' "$OUT/validation.txt" && passed+=(s1 s0)
  [[ ${#passed[@]} -gt 0 ]] || { echo "no decision passed validation: the test splits stay unused" >&2; exit 1; }
  for seed in "${SEEDS[@]}"; do
    for short in tribolium planaria; do
      for arm in "${passed[@]}"; do score "$OUT/test" "$short" "$seed" "$arm" --split test; done
    done
  done
  python3 -I tools/experiments/z_reading.py test "$OUT/test" docs/RESULTS.md > "$OUT/test.txt"
  cat "$OUT/test.txt"
  exit 0
fi

echo "unknown step '$STEP' (train, validation or test)" >&2
exit 2
