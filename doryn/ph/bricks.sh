#!/usr/bin/env bash
# The gates of the post-horizon bricks (ph/README.md). A brick is a folder ph/W<wave><letter>_<Name>/ with its code in
# src/, its tests in tests/ and its planted bugs in mutations.txt. This script finds the bricks itself, so a brick is
# added without editing this file, a project file, Doryn.sln or ../bricks.sh. The engine's own gates (../bricks.sh)
# don't run these, and these don't run them.
#
#   ./ph/bricks.sh                       the rules, the build, then every brick's tests
#   ./ph/bricks.sh BRICK                 the same, with only BRICK's tests
#   ./ph/bricks.sh --list                the bricks and how many bugs each plants
#   ./ph/bricks.sh --bricks-json         the bricks as a JSON array (CI's matrix: one planted-bug job a brick)
#   ./ph/bricks.sh --rules               only the static rules and their self-checks (no .NET needed; git for one)
#   ./ph/bricks.sh --self-test [BRICK]   plant each bug in a scratch copy: the mutant must compile, and its brick's
#                                        tests must turn red (after the unmutated copy passes)
#   ./ph/bricks.sh --owned BRICK BASE    for a branch that owns BRICK: every path changed since BASE lies in
#                                        ph/BRICK/, no commit changed or removed a file under its results/, and its
#                                        tests and planted bugs were committed before its first results file
#
# Scratch files live under one directory that an EXIT trap removes; INT and TERM exit through it.
# Requires the .NET 8 SDK and python3. Exit code 0 means green.
set -uo pipefail
cd "$(dirname "$0")/.."
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1

RULES=ph/build/rules.py
TESTS=ph/build/Doryn.PostHorizon.Tests/Doryn.PostHorizon.Tests.csproj
SCRATCH=""
on_exit() { rm -rf ${SCRATCH:+"$SCRATCH"}; }
trap on_exit EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
SCRATCH="$(mktemp -d "${TMPDIR:-/tmp}/doryn-ph.XXXXXX")"

BRICKS=()
discover() {
  local list
  list="$(python3 -I "$RULES" bricks .)" || return 1
  mapfile -t BRICKS <<<"$list"
}

known() {
  local b
  for b in "${BRICKS[@]}"; do [[ "$b" == "$1" ]] && return 0; done
  echo ">> no brick '$1' under ph/ (./ph/bricks.sh --list)"
  return 1
}

rules() { python3 -I "$RULES" selfcheck . && owned_selfcheck && python3 -I "$RULES" check .; }

# Builds the test project (and with it the library and the core) in the tree at $1.
build() {
  local log="$SCRATCH/build.log"
  if ! (cd "$1" && dotnet build "$TESTS" -c Release >"$log" 2>&1); then
    tail -25 "$log"
    return 1
  fi
}

# Runs one filter over the built tests in the tree at $1 and prints the output. $3 is a file that receives it.
run_filter() { (cd "$1" && dotnet test "$TESTS" -c Release --no-build --filter "$2" 2>&1) | tee "$3" >/dev/null; return "${PIPESTATUS[0]}"; }

passed_in() { sed -n 's/.*Passed: *\([0-9][0-9]*\).*/\1/p' "$1" | tail -1; }

# A brick's gate: at least one passing test with its trait and no failure.
brick_gate() {
  local root="$1" brick="$2" out="$SCRATCH/test-$2.log" code=0 passed
  run_filter "$root" "Brick=$brick" "$out" || code=$?
  passed="$(passed_in "$out")"
  if [[ $code -ne 0 || -z "$passed" || "$passed" -eq 0 ]]; then
    grep -E '^ +Failed [A-Za-z]|Error Message|error ' -A3 "$out" | head -40
    return 1
  fi
  echo "$passed"
}

# A test outside every brick would never run in a gate: the filter that leaves every brick out must match nothing.
stray_check() {
  local filter="" b out="$SCRATCH/stray.log"
  for b in "${BRICKS[@]}"; do filter+="${filter:+&}Brick!=$b"; done
  run_filter . "$filter" "$out"
  if grep -qE 'Passed: *[0-9]|Failed: *[0-9]|^ +(Passed|Failed) [A-Za-z]' "$out" || ! grep -q 'No test matches' "$out"; then
    echo ">> tests outside every brick (each test class needs its brick's trait):"
    grep -E '^ +(Passed|Failed) [A-Za-z]|Passed!|Failed!' "$out" | head -20
    return 1
  fi
  echo ">> every test belongs to a brick"
}

gates() {
  local only="${1:-}" b passed status=0 start
  rules || return 1
  build . || { echo ">> the post-horizon build failed"; return 1; }
  echo ">> builds with warnings as errors"
  for b in "${BRICKS[@]}"; do
    [[ -z "$only" || "$only" == "$b" ]] || continue
    start=$SECONDS
    printf "▶ %-22s " "$b"
    if passed="$(brick_gate . "$b")"; then
      printf "PASS  (%ss)  %s tests passed\n" "$((SECONDS - start))" "$passed"
    else
      printf "FAIL  (%ss)\n" "$((SECONDS - start))"; echo "$passed"; status=1
    fi
  done
  stray_check || status=1
  return $status
}

self_test() {
  local only="${1:-}" copy="$SCRATCH/copy" b n count file failures=0 planted=0 start
  rules || return 1
  mkdir -p "$copy"
  tar --exclude=bin --exclude=obj --exclude=./runs --exclude=./results --exclude=./data/generated -cf - . | tar -xf - -C "$copy"
  build "$copy" || { echo "control (no mutation): the scratch copy doesn't build"; return 1; }
  for b in "${BRICKS[@]}"; do
    [[ -z "$only" || "$only" == "$b" ]] || continue
    if ! brick_gate "$copy" "$b" >/dev/null; then
      echo "control (no mutation): $b is red in a scratch copy; mutation results would be meaningless"
      return 1
    fi
    echo "control (no mutation): $b green"
    count="$(python3 -I "$RULES" count . "$b")" || return 1
    for n in $(seq 1 "$count"); do
      start=$SECONDS planted=$((planted + 1))
      file="$(python3 -I "$RULES" file . "$b" "$n")"
      python3 -I "$RULES" plant "$copy" "$b" "$n" || { echo "$b bug $n ($file): DID NOT APPLY"; failures=$((failures + 1)); continue; }
      if ! build "$copy" >/dev/null; then
        echo "$b bug $n ($file): DID NOT COMPILE (a build error isn't a caught bug; rewrite the entry)"
        failures=$((failures + 1))
      elif brick_gate "$copy" "$b" >/dev/null; then
        echo "$b bug $n ($file): NOT CAUGHT, the tests stayed green"
        failures=$((failures + 1))
      else
        echo "$b bug $n ($file): caught ($((SECONDS - start))s)"
      fi
      cp "$file" "$copy/$file"
    done
  done
  [[ $failures -eq 0 ]] && echo ">> all $planted planted bugs caught${only:+ ($only)}"
  return $((failures > 0))
}

# The write lock of a parallel branch: it changes its own brick's folder and nothing else, and a results file, once
# committed, is never changed or removed (runs are numbered).
# The write lock of a branch that owns one brick, read from the commits between BASE and HEAD in the repository that
# holds the current directory. $3 is that directory's path from the repository's top ("doryn/"), found if left out.
owned() {
  local brick="$1" base="$2" prefix="${3:-}" fork outside changed first
  [[ -n "$prefix" ]] || prefix="$(git rev-parse --show-prefix)" || return 1
  fork="$(git merge-base "$base" HEAD)" || { echo ">> no common commit with $base"; return 1; }
  # --no-renames: a file moved out of a shared folder must show as removed there, not only as added here.
  outside="$(git diff --no-renames --name-only "$fork" HEAD | grep -v "^${prefix}ph/$brick/" || true)"
  if [[ -n "$outside" ]]; then
    echo ">> paths changed outside ${prefix}ph/$brick/ since $base (put a request for a shared file in the brick's PR_NOTES.md):"
    echo "$outside"
    return 1
  fi
  # Commit by commit, not base against head: a run that one commit adds and a later one edits or removes would
  # otherwise read as "added", or as nothing at all. -m reads a merge against each of its parents.
  changed="$(git log -m --no-renames --name-status --format= "$fork..HEAD" -- "ph/$brick/results" | grep -v '^A' | grep . | sort -u || true)"
  if [[ -n "$changed" ]]; then
    echo ">> results files changed or removed since $base (write a new numbered run instead):"
    echo "$changed"
    return 1
  fi
  # Tests before the first run: the commit before the first results file already holds the brick's tests and bugs.
  first="$(git log --reverse --format=%H "$fork..HEAD" -- "ph/$brick/results" | head -1)"
  if [[ -n "$first" && -z "$(git ls-tree -r --name-only "$fork" -- "ph/$brick/results")" ]]; then
    if ! git ls-tree -r --name-only "$first^" -- "ph/$brick/tests" | grep -q '\.cs$' \
       || ! git ls-tree -r --name-only "$first^" -- "ph/$brick/mutations.txt" | grep -q .; then
      echo ">> the first results file ($(git rev-parse --short "$first")) was committed before the brick's tests and mutations.txt:"
      echo ">> commit those first, so that what a run is read against is fixed before the run"
      return 1
    fi
  fi
  echo ">> since $base, only ${prefix}ph/$brick/ changed, no results file was changed or removed, and tests came before results"
}

# Tries the write lock on made-up histories in a scratch repository: each must read as expected, so the check above
# can't stop refusing unnoticed. Part of --rules.
owned_selfcheck() {
  local repo="$SCRATCH/owned" base bad=0 cases=0 g="git -c user.name=ph -c user.email=ph@invalid -c commit.gpgsign=false"
  rm -rf "$repo"; mkdir -p "$repo/doryn/ph/W0_Seam" "$repo/doryn/src"
  (
    cd "$repo" && git init -q . && echo seam > doryn/ph/W0_Seam/a.txt && echo engine > doryn/src/e.cs \
      && echo readme > doryn/README.md && $g add -A && $g commit -q -m base
  ) || { echo ">> the write lock's self-check couldn't make its scratch repository"; return 1; }
  base="$(git -C "$repo" rev-parse HEAD)"
  local b=doryn/ph/W9Z_Probe
  # Each case: a name, the expected exit code, and the commands that build its history on top of base.
  try_owned() {
    local name="$1" want="$2" got; shift 2
    cases=$((cases + 1))
    ( cd "$repo" && git checkout -q --detach "$base" && git clean -qfd && eval "$*" ) >/dev/null 2>&1 \
      || { echo ">> write-lock self-check: case '$name' couldn't be built"; bad=1; return; }
    ( cd "$repo/doryn" && owned W9Z_Probe "$base" "doryn/" ) >/dev/null 2>&1; got=$?
    [[ "$got" -eq "$want" ]] || { echo ">> write-lock self-check: '$name' read $got, expected $want"; bad=1; }
  }
  local c="$g add -A && $g commit -q -m x"
  local pre="mkdir -p $b/src $b/tests $b/results && echo code > $b/src/A.cs && echo t > $b/tests/T.cs && echo m > $b/mutations.txt && $c"
  try_owned "the brick alone, tests then a run" 0 "$pre && echo r1 > $b/results/a_run1.md && $c"
  try_owned "a second numbered run" 0 "$pre && echo r1 > $b/results/a_run1.md && $c && echo r2 > $b/results/a_run2.md && $c"
  try_owned "no results at all" 0 "$pre"
  try_owned "a run edited by a later commit" 1 "$pre && echo r1 > $b/results/a_run1.md && $c && echo r1b > $b/results/a_run1.md && $c"
  try_owned "a run removed by a later commit" 1 "$pre && echo r1 > $b/results/a_run1.md && echo k > $b/results/k.md && $c && git rm -q $b/results/a_run1.md && $c"
  try_owned "a run renamed" 1 "$pre && echo r1 > $b/results/a_run1.md && $c && git mv $b/results/a_run1.md $b/results/a_run2.md && $c"
  try_owned "a shared document edited" 1 "$pre && echo more >> doryn/README.md && $c"
  try_owned "an engine file edited and put back" 0 "$pre && echo x >> doryn/src/e.cs && $c && echo engine > doryn/src/e.cs && $c"
  try_owned "a seam file moved into the brick" 1 "$pre && git mv doryn/ph/W0_Seam/a.txt $b/a.txt && $c"
  try_owned "another brick's folder" 1 "$pre && mkdir -p doryn/ph/W9Y_Other && echo x > doryn/ph/W9Y_Other/x.txt && $c"
  try_owned "a folder whose name only starts like the brick's" 1 "$pre && mkdir -p ${b}2 && echo x > ${b}2/x.txt && $c"
  try_owned "a run before the tests" 1 "mkdir -p $b/src $b/results && echo code > $b/src/A.cs && echo r1 > $b/results/a_run1.md && $c && mkdir -p $b/tests && echo t > $b/tests/T.cs && echo m > $b/mutations.txt && $c"
  try_owned "a run in the same commit as the tests" 1 "mkdir -p $b/tests $b/results && echo t > $b/tests/T.cs && echo m > $b/mutations.txt && echo r1 > $b/results/a_run1.md && $c"
  try_owned "a run in the same commit as the tests, bugs earlier" 1 "mkdir -p $b/tests $b/results && echo m > $b/mutations.txt && $c && echo t > $b/tests/T.cs && echo r1 > $b/results/a_run1.md && $c"
  try_owned "a run in the same commit as the bugs, tests earlier" 1 "mkdir -p $b/tests $b/results && echo t > $b/tests/T.cs && $c && echo m > $b/mutations.txt && echo r1 > $b/results/a_run1.md && $c"
  try_owned "a run before the planted bugs" 1 "mkdir -p $b/tests $b/results && echo t > $b/tests/T.cs && $c && echo r1 > $b/results/a_run1.md && $c && echo m > $b/mutations.txt && $c"
  [[ $bad -eq 0 ]] && echo ">> the write lock can fail: $cases made-up histories read as expected"
  return $bad
}

finish() { if [[ $1 -eq 0 ]]; then echo "RESULT: GREEN"; else echo "RESULT: RED"; fi; exit "$1"; }

case "${1:-}" in
  --rules) rules; finish $? ;;
  --list)
    discover || exit 1
    for b in "${BRICKS[@]}"; do printf "  %-22s %3s planted bugs\n" "$b" "$(python3 -I "$RULES" count . "$b" 2>/dev/null || echo '?')"; done
    exit 0 ;;
  --bricks-json)
    discover >&2 || exit 1
    printf '['; sep=''
    for b in "${BRICKS[@]}"; do printf '%s"%s"' "$sep" "$b"; sep=','; done
    printf ']\n'; exit 0 ;;
  --self-test)
    discover || finish 1
    [[ -z "${2:-}" ]] || known "$2" || finish 1
    self_test "${2:-}"; finish $? ;;
  --owned)
    [[ -n "${2:-}" && -n "${3:-}" ]] || { echo "usage: $0 --owned BRICK BASE"; exit 64; }
    discover || finish 1
    known "$2" || finish 1
    owned "$2" "$3"; finish $? ;;
  -*) echo "usage: $0 [BRICK | --list | --bricks-json | --rules | --self-test [BRICK] | --owned BRICK BASE]"; exit 64 ;;
  *)
    discover || finish 1
    [[ -z "${1:-}" ]] || known "$1" || finish 1
    gates "${1:-}"; finish $? ;;
esac
