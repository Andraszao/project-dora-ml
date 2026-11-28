#!/usr/bin/env bash
# Exports the Godot app for Linux, Windows and macOS (brick 42) with export_presets.cfg and the Godot 4.5.1 .NET export
# templates, then runs the Linux build's self-check here (`DORA --headless -- --selfcheck`: the bundled sample through
# the bundled model). CI exports on Linux and runs the Windows and macOS builds' self-checks on their own systems.
#   GODOT=/path/to/Godot_v4.5.1-stable_mono_linux.x86_64 tools/ci/export_app.sh [Linux] [Windows] [macOS]
# The templates must be installed (~/.local/share/godot/export_templates/4.5.1.stable.mono). Output: bin/app/<system>/
# (gitignored): DORA.x86_64 (one file); DORA.exe (the unmodified Godot template, so no data is appended to a signed-able
# binary) + DORA.pck + DORA.console.exe; DORA.zip holding DORA.app (universal, ad-hoc signed).
set -euo pipefail
cd "$(dirname "$0")/../.."
godot="${GODOT:?set GODOT to the Godot 4.5 .NET editor binary}"
presets=("$@")
[[ ${#presets[@]} -gt 0 ]] || presets=(Linux Windows macOS)
(cd godot && timeout 300 "$godot" --headless --path . --import >/dev/null 2>&1) || true
for preset in "${presets[@]}"; do
  case "$preset" in
    Linux) out=bin/app/linux/DORA.x86_64 ;;
    Windows) out=bin/app/windows/DORA.exe ;;
    macOS) out=bin/app/macos/DORA.zip ;;
    *) echo ">> unknown preset '$preset' (Linux, Windows or macOS)"; exit 2 ;;
  esac
  rm -rf "$(dirname "$out")" && mkdir -p "$(dirname "$out")"
  log="$(cd godot && timeout 900 "$godot" --headless --path . --export-release "$preset" "../$out" 2>&1)" || { echo "$log" | tail -30; exit 1; }
  if grep -qE "^(SCRIPT )?ERROR" <<< "$log"; then echo ">> the $preset export reported errors:"; grep -E -A3 "^(SCRIPT )?ERROR" <<< "$log"; exit 1; fi
  [[ -s "$out" ]] || { echo ">> the $preset export wrote nothing at $out"; exit 1; }
  echo "exported $preset: $out ($(( $(wc -c < "$out") / 1048576 )) MB)"
done
if [[ " ${presets[*]} " == *" Linux "* && "$(uname -s)" == Linux ]]; then
  tools/ci/app_selfcheck.sh bin/app/linux/DORA.x86_64
fi
