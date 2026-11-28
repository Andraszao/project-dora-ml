#!/usr/bin/env bash
# Brick 44, part C (pre-registered in PATHWAY.md with its amendment): CAREamics Noise2Void and N2V2 run as the
# documentation's multi-image 2D example says (ext_careamics.py --documented: patch 64, batch 64, 100 epochs, defaults
# otherwise; prediction tiled 128 / overlap 48), seed 2026, on brick 38's sets. A run whose first epoch projects past
# 4 hours stops there; its timing.json records seconds per epoch, projected time and epochs done, and its scores are the
# model's at the cutoff ("at cutoff, not as documented"). A measurement: nothing ships from it.
#   CAREAMICS_PYTHON=VENV/bin/python tools/experiments/b44_documented.sh   (hours of CPU: small sets run all 100 epochs)
# Output: runs/b44/documented/ (careamics_<variant>/<set>/, eval_<variant>_<set>.txt, summary.txt).
set -euo pipefail
cd "$(dirname "$0")/../.."
OUT=runs/b44/documented
PY="${CAREAMICS_PYTHON:?set CAREAMICS_PYTHON to a python with tools/experiments/requirements-careamics.txt installed}"
mkdir -p "$OUT"
dotnet build tools/DoraBio.Cli -c Release -v q >/dev/null
CLI=(dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll)
SETS=(deepbacs-nucleoid deepbacs-mreb zerocost-care2d fmd-raw biosr-ccps-2d mdc25-tribolium-2d)   # smallest first

for d in "${SETS[@]}"; do
  for v in n2v n2v2; do
    [[ -f "$OUT/careamics_$v/$d/timing.json" ]] && continue
    flag=(); [[ "$v" == n2v2 ]] && flag=(--n2v2)
    echo "=== CAREamics $v as documented on $d"
    "$PY" tools/experiments/ext_careamics.py --algorithm n2v "${flag[@]}" --drop-checkpoints --documented --seed 2026 --dataset "$d" \
      --root data/ext --out "$OUT" > "$OUT/careamics_${v}_$d.log" 2>&1
    tail -1 "$OUT/careamics_${v}_$d.log"
  done
done

for d in "${SETS[@]}"; do
  for v in n2v n2v2; do
    f="$OUT/eval_${v}_$d.txt"
    [[ -f "$f" ]] && continue
    label="CAREamics 0.3.5 $v as documented (BSD68 example: patch 64, batch 64, 100 epochs), CPU, seed 2026"
    if [[ "$d" == fmd-raw ]]; then
      "${CLI[@]}" fmd-eval --predictions "$OUT/careamics_$v/$d" --label "$label" --root data/fmd --precise > "$f"
    else
      "${CLI[@]}" ext-eval --dataset "$d" --predictions "$OUT/careamics_$v/$d" --label "$label" --precise > "$f"
    fi
  done
done

# Disk: the predictions go once their scores are written (each eval file keeps the per-image table).
for d in "${SETS[@]}"; do for v in n2v n2v2; do
  [[ -s "$OUT/eval_${v}_$d.txt" ]] && find "$OUT/careamics_$v/$d" -maxdepth 1 -name "*.tif" -delete
done; done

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
