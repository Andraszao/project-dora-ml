#!/usr/bin/env bash
# Brick 44, part C (pre-registered in PATHWAY.md with its amendment): CAREamics Noise2Void and N2V2 run as the
# documentation's multi-image 2D example says (ext_careamics.py --documented: patch 64, batch 64, 100 epochs, defaults
# otherwise; prediction tiled 128 / overlap 48), seed 2026, on brick 38's sets. A run whose first epoch projects past
# 4 hours stops there; its timing.json records seconds per epoch, projected time and epochs done, and its scores are the
# model's at the cutoff ("at cutoff, not as documented"). A measurement: nothing ships from it.
#   CAREAMICS_PYTHON=VENV/bin/python tools/experiments/b44_documented.sh   (hours of CPU: small sets run all 100 epochs)
# Output: runs/b44/documented/ (careamics_<variant>/<set>/timing.json, eval_<variant>_<set>.txt, scores_<variant>_<set>.tsv,
# summary.txt).
set -euo pipefail
cd "$(dirname "$0")/../.."
OUT=runs/b44/documented
PY="${CAREAMICS_PYTHON:?set CAREAMICS_PYTHON to a python with tools/experiments/requirements-careamics.txt installed}"
mkdir -p "$OUT"
dotnet build tools/DoraBio.Cli -c Release -v q >/dev/null
CLI=(dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll)
SETS=(deepbacs-nucleoid deepbacs-mreb zerocost-care2d fmd-raw biosr-ccps-2d mdc25-tribolium-2d)   # smallest first

# Each run is trained, scored and cleared before the next starts (disk: the 100-epoch runs on Tribolium and the pits
# write thousands of float32 predictions). A run without timing.json was stopped before it finished predicting: its
# folder is removed and it runs again from the start. Each eval file is written to <file>.tmp and renamed once complete,
# and each run's per-image scores (--scores) are written the same way, so a stopped run never leaves a partial file
# under its final name for a resumed run to skip. The predictions go once both exist; checkpoints go inside
# ext_careamics.py (--drop-checkpoints) as soon as the predictions are written.
for d in "${SETS[@]}"; do
  for v in n2v n2v2; do
    run="$OUT/careamics_$v/$d" f="$OUT/eval_${v}_$d.txt" scores="$OUT/scores_${v}_$d.tsv"
    if [[ ! -f "$run/timing.json" ]]; then
      rm -rf "$run"
      flag=(); [[ "$v" == n2v2 ]] && flag=(--n2v2)
      echo "=== CAREamics $v as documented on $d"
      "$PY" tools/experiments/ext_careamics.py --algorithm n2v "${flag[@]}" --drop-checkpoints --documented --seed 2026 --dataset "$d" \
        --root data/ext --out "$OUT" > "$OUT/careamics_${v}_$d.log" 2>&1
      tail -1 "$OUT/careamics_${v}_$d.log"
    fi
    if [[ ! -s "$f" || ! -s "$scores" ]]; then
      label="CAREamics 0.3.5 $v as documented (BSD68 example: patch 64, batch 64, 100 epochs), CPU, seed 2026"
      # A run the 4-hour rule stopped is scored at the cutoff, and its eval file says so (added after part C's runs,
      # whose six stopped runs' eval files carry the label above; summary.txt and the recorded block always said it).
      if python3 -I -c 'import json, sys; sys.exit(0 if json.load(open(sys.argv[1]))["stopped_at_cap"] else 1)' "$run/timing.json"; then
        label="$label; STOPPED by the 4-hour rule: at cutoff, not as documented"
      fi
      if [[ "$d" == fmd-raw ]]; then
        "${CLI[@]}" fmd-eval --predictions "$run" --label "$label" --root data/fmd --precise --scores "$scores" > "$f.tmp"
      else
        "${CLI[@]}" ext-eval --dataset "$d" --predictions "$run" --label "$label" --precise --scores "$scores" > "$f.tmp"
      fi
      mv "$f.tmp" "$f"
    fi
    find "$run" -maxdepth 1 -name "*.tif" -delete
  done
done

# One line per run: set, variant, unrounded mean PSNR, training seconds, epochs done, and whether the 4-hour rule stopped it.
for d in "${SETS[@]}"; do
  for v in n2v n2v2; do
    psnr="$(sed -n 's/.*method \([0-9.]*\) dB.*/\1/p' "$OUT/eval_${v}_$d.txt")"
    python3 -I -c 'import json, sys
t = json.load(open(sys.argv[1]))
if t["stopped_at_cap"]:
    stop = "STOPPED at the 4-hour rule (at cutoff, not as documented): %.0f s per epoch, projected %.1f h" % (t["seconds_per_epoch"], t["projected_seconds"] / 3600)
else:
    stop = "as documented"
print("documented %s %s %s dB, trained %.0f s, %d epochs, %s" % (sys.argv[2], sys.argv[3], sys.argv[4], t["train_seconds"], t["epochs_done"], stop))' \
      "$OUT/careamics_$v/$d/timing.json" "$d" "$v" "$psnr"
  done
done | tee "$OUT/summary.txt"
