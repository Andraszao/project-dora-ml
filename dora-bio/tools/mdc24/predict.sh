#!/usr/bin/env bash
# The MDC24 container's entrypoint (pre-registered in PATHWAY.md): denoises every TIFF the challenge mounts and writes
# each one, same name stem, as /output/images/image-stack-denoised/<stem>.tif. It runs `dora-bio denoise` with the
# board's trained weights, exactly as the CLI does anywhere else: float32, the input's shape and page order, the
# input's resolution tags and shape header kept, DORA's provenance in the Software tag. No network, no Python.
# DORA_INPUT (set in the image) is /input/images/image-stack-structured-noise or .../image-stack-unstructured-noise.
set -euo pipefail
in="${DORA_INPUT:?DORA_INPUT must name the input folder}"
out=/output/images/image-stack-denoised
model=/opt/dora/model
mkdir -p "$out"
weights=(--weights "$model/w.bin")
[[ -f "$model/w.correlated.bin" ]] && weights+=(--weights-correlated "$model/w.correlated.bin")
shopt -s nullglob nocaseglob
files=("$in"/*.tif "$in"/*.tiff)
(( ${#files[@]} )) || { echo "no TIFF in $in" >&2; ls -la "$in" >&2 || true; exit 1; }
for f in "${files[@]}"; do
  name="$(basename "$f")"
  echo "denoising $name"
  /opt/dora/dora-bio denoise --in "$f" "${weights[@]}" --out "$out/${name%.*}.tif"
done
ls -la "$out"
