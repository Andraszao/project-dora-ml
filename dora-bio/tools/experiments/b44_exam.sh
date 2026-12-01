#!/usr/bin/env bash
# Brick 44, part D (pre-registered in PATHWAY.md with its amendment): ONE sealed exam on BioSR+ microtubules, a set this
# project had never downloaded. This script, the split rule (ExtDerived.LastSixthTestCells) and the derived set's
# registration were committed before the download. It runs once: after it has printed a score it refuses to run again
# (runs/b44/exam/.scored), so nothing is rerun after a score exists. A crash before that may be fixed and the script run
# again, with the fix disclosed in RESULTS.md.
#   CAREAMICS_PYTHON=VENV/bin/python tools/experiments/b44_exam.sh   (~2 GB download, ~2 h CPU)
# Steps: fetch and verify (Zenodo MD5 and size; the SHA-256 is printed for pinning), check the published counts, export
# the 2D raw SIM frames with the pre-registered split, train DORA's default and CAREamics Noise2Void and N2V2 at brick
# 38's budget (seed 2026), score all with CARE's protocol (overall and per signal level), print the reading.
set -euo pipefail
cd "$(dirname "$0")/../.."
OUT=runs/b44/exam SET=biosr-microtubules-2d
if [[ -f "$OUT/.scored" ]]; then
  echo ">> the sealed exam has already been scored ($(cat "$OUT/.scored")); it runs once (PATHWAY.md, brick 44, part D)"; exit 1
fi
PY="${CAREAMICS_PYTHON:?set CAREAMICS_PYTHON to a python with tools/experiments/requirements-careamics.txt installed}"
mkdir -p "$OUT"
dotnet build tools/DoraBio.Cli -c Release -v q >/dev/null
CLI=(dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll)
# --unet residual: this run's U-Net, routed Noise2Void's default until brick 52 made N2V2's the default; named so it reproduces.
BUDGET=(--epochs 30 --steps 50 --batch 16 --patch 64 --seed 2026 --mode n2v --unet residual --journey "$OUT/journey.json")

# 1. The archive: downloaded only now, verified against Zenodo's MD5 and size, unpacked entry by entry.
tools/fetch_ext.sh biosr-microtubules | tee "$OUT/fetch.log"
# 2. Its published counts (43 cells x 8 levels x 9 frames in the manifest), then the 2D planes with the exam's split.
"${CLI[@]}" stack-check --dataset biosr-microtubules | tee "$OUT/stack-check.txt"
"${CLI[@]}" stack-export --dataset "$SET" | tee "$OUT/export.txt"

# 3. The three methods, each once, brick 38's budget.
if [[ ! -f "$OUT/dora_$SET.bin" ]]; then
  "${CLI[@]}" train --ext "$SET" --data data/ext "${BUDGET[@]}" --out "$OUT/dora_$SET.bin" \
    --describe "$SET training split, noisy images only: brick 44 sealed exam" > "$OUT/dora_$SET.train.log"
fi
tail -1 "$OUT/dora_$SET.train.log"
for v in n2v n2v2; do
  flag=(); [[ "$v" == n2v2 ]] && flag=(--n2v2)
  [[ -f "$OUT/careamics_$v/$SET/timing.json" ]] || \
    "$PY" tools/experiments/ext_careamics.py --algorithm n2v "${flag[@]}" --drop-checkpoints --dataset "$SET" --root data/ext --out "$OUT" > "$OUT/careamics_${v}_$SET.log" 2>&1
  tail -1 "$OUT/careamics_${v}_$SET.log"
done

# 4. Scores (CARE's protocol), once. From here on the exam counts as scored.
dora=(--weights "$OUT/dora_$SET.bin")
[[ -f "$OUT/dora_$SET.correlated.bin" ]] && dora+=(--weights-correlated "$OUT/dora_$SET.correlated.bin")
date -u +%Y-%m-%dT%H:%M:%SZ > "$OUT/.scored"
"${CLI[@]}" ext-eval --dataset "$SET" "${dora[@]}" --precise --scores "$OUT/scores_dora.tsv" > "$OUT/eval_dora.txt"
"${CLI[@]}" ext-eval --dataset "$SET" --predictions "$OUT/careamics_n2v/$SET" --label "CAREamics 0.3.5 Noise2Void, 30 x 50 x 16, CPU" \
  --precise --scores "$OUT/scores_n2v.tsv" > "$OUT/eval_n2v.txt"
"${CLI[@]}" ext-eval --dataset "$SET" --predictions "$OUT/careamics_n2v2/$SET" --label "CAREamics 0.3.5 N2V2, 30 x 50 x 16, CPU" \
  --precise --scores "$OUT/scores_n2v2.tsv" > "$OUT/eval_n2v2.txt"

# 5. The summary and the pre-registered reading (brick 38's rule) with the three predictions.
python3 -I tools/experiments/b44_exam_reading.py "$OUT/scores_dora.tsv" "$OUT/scores_n2v.tsv" "$OUT/scores_n2v2.tsv" | tee "$OUT/reading.txt"
