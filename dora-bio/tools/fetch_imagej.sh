#!/usr/bin/env bash
# Downloads ImageJ 1.x (net.imagej:ij, public domain) from Maven Central into data/imagej/ (gitignored), for gate 43's
# round trip of tools/fiji/DORA_Denoise.ijm through a real ImageJ.
#
#   tools/fetch_imagej.sh
#
# Pinned by SHA-512, computed on 2026-11-28 from a download whose SHA-1 matched the one Maven Central publishes beside
# the jar (ij-1.54p.jar.sha1: 5a677e50910599433e65f4b5bb390e5cd1f794dd). Maven Central answers a rate-limited client with a
# short text page and HTTP 200, so the hash decides, never the status; up to 4 tries with backoff. Nothing is run
# unless the hash matches, and then only by `java -jar` in gate 43.
set -euo pipefail
cd "$(dirname "$0")/.."
VERSION=1.54p
SHA512=a5a92898c88b0c1081e66e4676efe015cb4265b9c7152032bede11f85e36fd4a5f1be9ccf2c04d5254392c543752a9c87a43d02ff782626878e54a8df898a6cf
URL="https://repo1.maven.org/maven2/net/imagej/ij/$VERSION/ij-$VERSION.jar"
DEST=data/imagej
JAR="$DEST/ij-$VERSION.jar"

if [[ -f "$JAR" ]] && echo "$SHA512  $JAR" | sha512sum -c --status -; then
  echo "ImageJ $VERSION already at $JAR (SHA-512 verified)"
  exit 0
fi
mkdir -p "$DEST"
tmp="$(mktemp "$DEST/.ij-download.XXXXXX")"
trap 'rm -f "$tmp"' EXIT
for try in 1 2 3 4; do
  if curl -fsSL --max-time 120 -o "$tmp" "$URL" && echo "$SHA512  $tmp" | sha512sum -c --status -; then
    mv "$tmp" "$JAR"
    trap - EXIT
    echo "ImageJ $VERSION -> $JAR (SHA-512 verified)"
    exit 0
  fi
  echo "try $try: the download is missing or not the pinned file (rate-limited?); retrying" >&2
  sleep $((10 * try))
done
echo ">> could not fetch ImageJ $VERSION with the pinned SHA-512 from $URL" >&2
exit 1
