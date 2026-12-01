#!/usr/bin/env bash
# Runs one board's MDC24 container the way Grand Challenge does, before any upload (pre-registered in PATHWAY.md):
# no network, the board's noisy file mounted under the challenge's input folder, a scratch volume on /tmp, as the
# image's non-root user. Then checks the output against the same weights run by the CLI outside the container.
#   tools/mdc24/test_run.sh BOARD     after tools/mdc24/build.sh BOARD
# Passes when the container writes exactly one <stem>.tif per input, with the input's plane count and size, and the
# file is byte-identical to `dora-bio denoise` run here with the same weights (same build, same deterministic kernels).
set -euo pipefail
cd "$(dirname "$0")/../.."
board="${1:?usage: tools/mdc24/test_run.sh hagen|support|jump|w2s}"
case "$board" in
  hagen|support) interface=image-stack-structured-noise ;;
  jump|w2s) interface=image-stack-unstructured-noise ;;
  *) echo "unknown board: $board" >&2; exit 2 ;;
esac
run="$PWD/runs/mdc24/$board" tag="dora-mdc24-$board"
test="$run/test"
rm -rf "$test" && mkdir -p "$test/input/images/$interface" "$test/output" "$test/reference"
ln "data/ext/mdc24-$board/noisy.tiff" "$test/input/images/$interface/noisy.tiff" 2>/dev/null \
  || cp "data/ext/mdc24-$board/noisy.tiff" "$test/input/images/$interface/noisy.tiff"
chmod -R o+rwx "$test/output"
docker volume create "$tag-tmp" >/dev/null
docker run --rm --platform=linux/amd64 --network none \
  --volume "$test/input":/input:ro --volume "$test/output":/output --volume "$tag-tmp":/tmp "$tag"
docker volume rm "$tag-tmp" >/dev/null

shopt -s nullglob
outs=("$test/output/images/image-stack-denoised"/*)
[[ ${#outs[@]} -eq 1 && "$(basename "${outs[0]}")" == noisy.tif ]] \
  || { echo ">> expected exactly image-stack-denoised/noisy.tif, found: ${outs[*]:-nothing}" >&2; exit 1; }
cli=(dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll)
dotnet build tools/DoraBio.Cli -c Release -v q >/dev/null
# "noisy.tiff: TIFF, IYX, I=79 (79 planes of 1024×1024; shape from Tifffile)" -> "TIFF, IYX, I=79 (79 planes of 1024×1024"
shape() { "${cli[@]}" stack-info --in "$1" | sed -n '1{s/^[^:]*: //;s/;.*//;p}'; }
in_shape="$(shape "data/ext/mdc24-$board/noisy.tiff")" out_shape="$(shape "${outs[0]}")"
echo "input:  $in_shape"; echo "output: $out_shape"
[[ -n "$in_shape" && "$in_shape" == "$out_shape" ]] || { echo ">> the output's axes, planes or size differ from the input's" >&2; exit 1; }
weights=(--weights "$run/w.bin")
[[ -f "$run/w.correlated.bin" ]] && weights+=(--weights-correlated "$run/w.correlated.bin")
"$run/context/dora-bio" denoise --in "data/ext/mdc24-$board/noisy.tiff" "${weights[@]}" --out "$test/reference/noisy.tif" >/dev/null
cmp "${outs[0]}" "$test/reference/noisy.tif" \
  || { echo ">> the container's output differs from the same executable run outside it" >&2; exit 1; }
echo ">> $board: the container ran without network, wrote noisy.tif with the input's shape, byte-identical to the executable run here"
