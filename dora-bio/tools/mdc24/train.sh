#!/usr/bin/env bash
# AI4Life-MDC24 blind submission (pre-registered in PATHWAY.md, "Blind submission pre-registration: AI4Life-MDC24"):
# trains DORA's shipped default, and nothing else, on one board's own noisy training file.
#   tools/mdc24/train.sh BOARD        BOARD = hagen | support | jump | w2s
# The recipe is `train --mode n2v` (routed since Q20) at brick 38's budget, seed 2026, exactly as
# tools/experiments/scoreboard.sh trains it. The challenge denoises its own training images, so the model trains on the
# very file the container later denoises. The data comes from tools/fetch_ext.sh mdc24-BOARD (pinned in
# tools/ext_manifest.json, CC BY 4.0). Output: runs/mdc24/BOARD/w.bin (plus w.correlated.bin when the noise check
# routes images to both networks), the training log and the journey. Weights trained on challenge data are never
# committed (rule 12).
set -euo pipefail
cd "$(dirname "$0")/../.."
board="${1:?usage: tools/mdc24/train.sh hagen|support|jump|w2s}"
case "$board" in hagen|support|jump|w2s) ;; *) echo "unknown board: $board" >&2; exit 2 ;; esac
data="data/ext/mdc24-$board"
[[ -f "$data/.complete" ]] || { echo "missing $data: run tools/fetch_ext.sh mdc24-$board first" >&2; exit 1; }
out="runs/mdc24/$board"
[[ ! -e "$out/w.bin" ]] || { echo "$out/w.bin exists; the submission trains once (move it away to train again)" >&2; exit 1; }
mkdir -p "$out"
dotnet build tools/DoraBio.Cli -c Release -v q >/dev/null
# --unet residual: the U-Net of the submitted model, routed Noise2Void's default when it was built (brick 52 later made
# N2V2's the default); named so a rerun trains the same network.
dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll train --data "$data" \
  --epochs 30 --steps 50 --batch 16 --patch 64 --seed 2026 --mode n2v --unet residual --journey "$out/journey.json" \
  --describe "AI4Life-MDC24 $board: the board's noisy training file, DORA's default (pre-registered)" \
  --out "$out/w.bin" > "$out/train.log"
tail -1 "$out/train.log"
ls -la "$out"
