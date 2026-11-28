#!/usr/bin/env bash
# Runs an exported DORA app's self-check headless (brick 42): the bundled sample through the bundled model, in the
# exported build's own C# pipeline. Exit 0 only on "DORA SELFCHECK PASSED" with no Godot ERROR line.
#   tools/ci/app_selfcheck.sh PATH/TO/DORA.x86_64 | DORA.console.exe | DORA.app/Contents/MacOS/DORA
set -uo pipefail
exe="${1:?usage: tools/ci/app_selfcheck.sh EXECUTABLE}"
[[ -f "$exe" ]] || { echo ">> no executable at $exe"; exit 1; }
# A 300 s limit on every system: GNU timeout where there is one, else perl's alarm, which survives exec (macOS ships
# perl but no timeout). Never an empty array: macOS's bash 3.2 calls "${limit[@]}" of one unbound under set -u.
if command -v timeout >/dev/null; then limit=(timeout 300)
elif command -v gtimeout >/dev/null; then limit=(gtimeout 300)
else limit=(perl -e 'alarm shift; exec @ARGV or die "cannot run $ARGV[0]: $!\n"' 300)
fi
# tr: Windows prints \r\n, which would break the anchored patterns below.
out="$("${limit[@]}" "$exe" --headless -- --selfcheck 2>&1 | tr -d '\r')"; code=${PIPESTATUS[0]}
echo "$out" | tail -15
[[ $code -eq 0 ]] || { echo ">> the self-check exited $code"; exit 1; }
grep -q "^DORA SELFCHECK PASSED" <<< "$out" || { echo ">> no 'DORA SELFCHECK PASSED' line"; exit 1; }
! grep -qE "^(SCRIPT )?ERROR" <<< "$out" || { echo ">> the app reported errors"; exit 1; }
echo ">> $(basename "$exe") runs: the packaged model and sample denoise end to end"
