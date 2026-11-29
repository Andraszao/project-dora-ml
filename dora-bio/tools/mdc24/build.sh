#!/usr/bin/env bash
# Builds one board's MDC24 prediction container and the archive the owner uploads (pre-registered in PATHWAY.md).
#   tools/mdc24/build.sh BOARD        after tools/mdc24/train.sh BOARD; needs a running Docker daemon
# The context is assembled in runs/mdc24/BOARD/context from the self-contained linux-x64 executable (the same publish
# flags as tools/ci/publish_smoke.sh), predict.sh and the board's weights, so the weights never enter the repository.
# Output: the image dora-mdc24-BOARD and runs/mdc24/BOARD/dora-mdc24-BOARD.tar.gz (docker save | gzip, as the example
# submission does).
set -euo pipefail
cd "$(dirname "$0")/../.."
board="${1:?usage: tools/mdc24/build.sh hagen|support|jump|w2s}"
case "$board" in
  hagen|support) interface=image-stack-structured-noise ;;
  jump|w2s) interface=image-stack-unstructured-noise ;;
  *) echo "unknown board: $board" >&2; exit 2 ;;
esac
run="runs/mdc24/$board"
[[ -f "$run/w.bin" ]] || { echo "no $run/w.bin: run tools/mdc24/train.sh $board first" >&2; exit 1; }
ctx="$run/context"
rm -rf "$ctx" && mkdir -p "$ctx/model"
dotnet publish tools/DoraBio.Cli -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:PublishDocumentationFile=false \
  -p:PublishReferencesDocumentationFiles=false -o "$ctx/publish" >/dev/null
mv "$ctx/publish/dora-bio" "$ctx/dora-bio" && rm -rf "$ctx/publish"
cp tools/mdc24/predict.sh tools/mdc24/Dockerfile "$ctx/"
cp "$run/w.bin" "$ctx/model/"
[[ -f "$run/w.correlated.bin" ]] && cp "$run/w.correlated.bin" "$ctx/model/"
chmod 0755 "$ctx/dora-bio" "$ctx/predict.sh"
tag="dora-mdc24-$board"
docker build --platform linux/amd64 --build-arg "INPUT_INTERFACE=$interface" --tag "$tag" "$ctx"
docker save "$tag" | gzip -c > "$run/$tag.tar.gz"
ls -la "$run/$tag.tar.gz"
docker image inspect "$tag" --format 'image {{.Id}} ({{.Size}} bytes)'
