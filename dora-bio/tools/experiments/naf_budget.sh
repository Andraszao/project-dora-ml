#!/usr/bin/env bash
# Brick 50, step 1 (pre-registered in PATHWAY.md, "Bricks 49–50 pre-registration", 0a27f6b): the equal-CPU-time budget,
# fixed before any training run. On this machine, `dora-bio step-time` times one Noise2Void training step (synthetic
# 64 px patches, batch 16, one warm-up, median of 5) and one 512 x 512 denoise for the routed default's U-Net (N0), NAF
# blocks (N1) and NAF blocks with N2V2's changes (N2); each NAF arm's independent-noise network then trains 30 epochs x
# round(50 x t_N0 / t_arm) steps, the structured network 30 x 50.
#   tools/experiments/naf_budget.sh        writes runs/b50/budget.txt (never overwritten: delete it to re-time)
set -euo pipefail
cd "$(dirname "$0")/../.."
OUT=runs/b50
mkdir -p "$OUT"
[[ -s "$OUT/budget.txt" ]] && { cat "$OUT/budget.txt"; exit 0; }
dotnet build tools/DoraBio.Cli -c Release -v q >/dev/null
CLI=(dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll)
t0="$("${CLI[@]}" step-time --runs 5 --batch 16 --patch 64 --frame 512)"
t1="$("${CLI[@]}" step-time --naf --runs 5 --batch 16 --patch 64 --frame 512)"
t2="$("${CLI[@]}" step-time --naf --n2v2-unet --runs 5 --batch 16 --patch 64 --frame 512)"
ms() { sed -n 's/.*: train step \([0-9.]*\) ms median.*/\1/p' <<<"$1"; }
{
  echo "brick 50 budget: one Noise2Void training step (64 px, batch 16, median of 5) and one 512x512 denoise, this machine"
  echo "N0 $t0"
  echo "N1 $t1"
  echo "N2 $t2"
  awk -v a="$(ms "$t0")" -v b="$(ms "$t1")" -v c="$(ms "$t2")" 'BEGIN {
    s1 = int(50 * a / b + 0.5); s2 = int(50 * a / c + 0.5); if (s1 < 1) s1 = 1; if (s2 < 1) s2 = 1
    printf "steps per epoch, independent-noise network: N0 50, N1 %d (50 x %.2f / %.2f), N2 %d (50 x %.2f / %.2f); the structured network 50 in every arm\n", s1, a, b, s2, a, c
  }'
} > "$OUT/budget.txt.tmp"
mv "$OUT/budget.txt.tmp" "$OUT/budget.txt"
cat "$OUT/budget.txt"
