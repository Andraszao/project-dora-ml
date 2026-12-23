#!/usr/bin/env bash
# DORYN's brick gates. Each brick depends only on the bricks below it, and its gate must pass before anything is
# built on top. Runs the gates in order and stops at the first failure.
#
#   ./bricks.sh              run every gate
#   ./bricks.sh N            run gates 0..N
#   ./bricks.sh --only N     run gate N alone
#   ./bricks.sh --list       list the gates
#   ./bricks.sh --self-test [SHARD]  plant known bugs in scratch copies; each must turn its gate red. SHARD plants a
#                            part: N (gate N's bugs), A-B (gates A to B's), and either with :K/M (every M-th of
#                            those, from the K-th). CI runs SELF_TEST_SHARDS, one job each
#   ./bricks.sh --shards     list SELF_TEST_SHARDS and how many bugs each plants
#   ./bricks.sh --docs       only the MUTATIONS, docs and shard checks (no .NET needed; CI runs them on docs-only
#                            changes)
#   ./bricks.sh --variants   gates 1-6's tests under each runtime configuration in VARIANTS (B-7)
#
# Scratch files (logs, self-test copies) live under one directory that an EXIT trap removes; INT and TERM exit through
# it too, so an interrupted run leaves nothing behind (gate 0 checks this). Only SIGKILL can't be cleaned up after.
#
# Requires the .NET 8 SDK. Exit code 0 means every gate that ran is green.
set -uo pipefail
cd "$(dirname "$0")"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1

NAMES=(scaffold tensor model weights automation cli training self-test)
CHECKS=(
  "solution builds with warnings as errors; every file write goes through AtomicFile; every JSON text is parsed by JsonValues.Parse; only probe-a2 passes a latent probe, and it never reads test; every planted bug can be planted; docs match the harness and the code; the self-test's shards plant every bug once, as CI's matrix lists them; an interrupted self-test cleans up; one brick trait per test class; the core references nothing outside the runtime"
  "kernels vs double references; SIMD = lane-order emulation bit for bit; pinned kernel hash, again with DOTNET_EnableHWIntrinsic=0; arena reset, poison, zero allocation"
  "recurrent model vs scalar reference; causality; cache = recompute; halting reasons; trace is a pure observer; a latent probe that only observes changes nothing, and a patch replaces only the state its iteration carries in; stateless requests; zero-allocation step; JSON mask; pinned generation hash, again without intrinsics"
  "weights round-trip bit for bit; every corrupted byte refused; version, size, name and shape rules; mapped model = in-memory model; AtomicFile flushes to disk before the rename"
  "schema subset, cycles, scopes, templates, dry runs, promotion harness; phrase examples and overlap refusal; output contracts; machine-authored policy; Tier 1 router latency"
  "CLI end to end: init-weights, verify, info, think --trace-latent, route, workflow verify/activate/run, run, serve (reload refuses overlaps), bench JSON; child pipes drained; Pass 2's driver: its plan, its guards and resumes with a stub doryn, and the register-form B0"
  "B-11 step T1 (PATHWAY.md): the leakage audit folds case and full-width forms, checks every window, compares short texts whole, keeps token boundaries and audits all three split pairs; Adam vs a double reference, bias correction, persistent moments, global-norm clipping, a learning rate that never rises, non-finite gradients refused, pinned bits; a tiny seeded run of each arm keeps pinned bits (B-19); all again without intrinsics"
  "every planted bug in MUTATIONS (gates 0-6) turns its own gate red; an unmutated control copy stays green"
)
LAST=$((${#NAMES[@]} - 1))
LOG_DIR="" NESTED_GROUP=""
on_exit() {
  [[ -z "$NESTED_GROUP" ]] || kill -KILL -- "-$NESTED_GROUP" 2>/dev/null
  rm -rf ${LOG_DIR:+"$LOG_DIR"}
}
trap on_exit EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
LOG_DIR="$(mktemp -d "${TMPDIR:-/tmp}/doryn-bricks.XXXXXX")"

list() {
  for i in $(seq 0 $LAST); do printf "  %d  %-11s %s\n" "$i" "${NAMES[$i]}" "${CHECKS[$i]}"; done
}

# Runs one brick's xunit tests; fails if any test fails OR if the filter matched nothing.
test_gate() {
  local brick="$1" out code=0
  out="$(dotnet test Doryn.sln -c Release --filter "Brick=$brick" 2>&1)" || code=$?
  echo "$out"
  local passed
  passed="$(echo "$out" | sed -n 's/.*Passed: *\([0-9][0-9]*\).*/\1/p' | tail -1)"
  [[ $code -eq 0 && -n "$passed" && "$passed" -gt 0 ]] || { echo ">> gate needs at least one passing test and no failures"; return 1; }
  echo ">> $passed tests passed"
}

# The same brick with hardware intrinsics off: Vector256 then runs as plain scalar code, so the pinned hashes prove the
# results don't depend on the instruction set.
no_intrinsics_gate() {
  local brick="$1" out code=0
  out="$(DOTNET_EnableHWIntrinsic=0 dotnet test Doryn.sln -c Release --no-build --filter "Brick=$brick" 2>&1)" || code=$?
  echo "$out"
  [[ $code -eq 0 ]] || { echo ">> brick $brick is red with DOTNET_EnableHWIntrinsic=0"; return 1; }
  echo ">> brick $brick also green without hardware intrinsics"
}

# Mined rule "Durable writes" (B-1): every call in src/ and tools/ that creates, replaces or appends a file is inside
# AtomicFile, which flushes to the device before it renames. Reads (FileMode.Open, ReadAll*) are not matched.
single_writer_check() {
  local hits
  # WriteAll\w*, not WriteAll\b: there is no word boundary inside "WriteAllBytes" (planted bug 8 found that).
  hits="$(grep -rnE '\bFile\.(WriteAll\w*|AppendAll\w*|AppendText|Copy|Move|Replace|Create\w*|OpenWrite)\b|FileMode\.(Create|CreateNew|Append|OpenOrCreate|Truncate)\b|\bnew StreamWriter\(' \
          src tools --include='*.cs' --exclude-dir=bin --exclude-dir=obj | grep -v '^src/Doryn.Core/IO/AtomicFile.cs:' || true)"
  if [[ -n "$hits" ]]; then
    echo ">> file writes outside src/Doryn.Core/IO/AtomicFile.cs (route them through AtomicFile):"
    echo "$hits"
    return 1
  fi
  echo ">> every file write goes through AtomicFile"
}

# Mined rule "Refuse; never repair": every JSON text src/ and tools/ read goes through JsonValues.Parse, which refuses a
# repeated key or a string that isn't Unicode. System.Text.Json accepts both and throws on first use instead, past any
# catch (JsonException); the canary's raw export found that (PATHWAY §12, 2026-12-10).
single_parser_check() {
  local hits
  hits="$(grep -rnE '\bJson(Node|Document|Element)\.Parse\w*|\bJsonSerializer\.Deserialize\w*|\bUtf8JsonReader\b' \
          src tools --include='*.cs' --exclude-dir=bin --exclude-dir=obj | grep -v '^src/Doryn.Core/Automation/Json/JsonValues.cs:' || true)"
  if [[ -n "$hits" ]]; then
    echo ">> JSON parsed outside src/Doryn.Core/Automation/Json/JsonValues.cs (use JsonValues.Parse):"
    echo "$hits"
    return 1
  fi
  echo ">> every JSON text is parsed by JsonValues.Parse"
}

# B-14: the latent probe belongs to the analysis command alone (PATHWAY §12, 2026-12-10). No request path, select or
# exam may pass one, and neither the probe's library nor its command reads the test split.
probe_check() {
  local hits
  hits="$(grep -rnE '\b(ILatentProbe|LatentStateRecorder|ThoughtProbe)\b' src tools --include='*.cs' --exclude-dir=bin --exclude-dir=obj \
          | grep -vE '^(src/Doryn.Core/Model/(LatentProbe|RecurrentModel|Generator)|src/Doryn.Core/Training/ThoughtProbe|tools/Doryn.Cli/ProbeCommands)\.cs:' || true)"
  hits+="$(grep -nE '\.Test\b|"test"' src/Doryn.Core/Training/ThoughtProbe.cs tools/Doryn.Cli/ProbeCommands.cs || true)"
  if [[ -n "$hits" ]]; then
    echo ">> the latent probe used outside probe-a2, or the probe reading the test split:"
    echo "$hits"
    return 1
  fi
  echo ">> only probe-a2 passes a latent probe, and it never reads the test split"
}

# Every entry in MUTATIONS can be planted: exactly 3 '|', a gate that has tests, a file that exists, and text found
# exactly once (the self-test's own rule). Otherwise the docs would count a bug that gate 7 can't plant, and gate 7
# would only say so ten minutes in. A behaviour-preserving edit to the code can disarm a planted bug; this catches that.
mutations_check() {
  printf '%s\0' "${MUTATIONS[@]}" | python3 -c '
import os, sys
last, bad = int(sys.argv[1]), []
for n, m in enumerate(sys.stdin.buffer.read().decode("utf-8").split("\0")[:-1], 1):
    parts = m.split("|")
    if len(parts) != 4:
        bad.append(f"mutation {n}: needs exactly 3 | separators, has {len(parts) - 1}"); continue
    gate, path, old, new = parts
    if not (gate.isdigit() and int(gate) < last):
        bad.append(f"mutation {n}: gate {gate!r} is not one with tests (0-{last - 1})")
    elif not os.path.isfile(path):
        bad.append(f"mutation {n}: no file {path}")
    elif old == new:
        bad.append(f"mutation {n} ({path}): replacement equals the text")
    elif (count := open(path, encoding="utf-8").read().count(old)) != 1:
        bad.append(f"mutation {n} ({path}): text found {count} times (need exactly 1)")
for line in bad: print(">> " + line)
if bad: sys.exit(1)
print(f">> all {n} planted bugs can be planted")
' "$LAST"
}

# Mined rule "Docs are code" (B-8): the planted-bug counts, the gate list and the gate ranges that README.md, SPEC.md,
# CLAUDE.md and the repository's CLAUDE.md (section 16) state are the ones this file defines. Figures the code defines
# (actions, vocabulary, context, thought steps) are checked by ScaffoldTests.DocumentedFiguresMatchTheCode.
docs_check() {
  local per=() i m
  for i in $(seq 0 $LAST); do per[$i]=0; done
  for m in "${MUTATIONS[@]}"; do i="${m%%|*}"; per[$i]=$((per[$i] + 1)); done
  TOTAL="${#MUTATIONS[@]}" PER="${per[*]}" GATE_NAMES="${NAMES[*]}" python3 - <<'PY'
import os, re, sys
total, per, names = int(os.environ["TOTAL"]), [int(x) for x in os.environ["PER"].split()], os.environ["GATE_NAMES"].split()
last = len(names) - 1
docs, problems = {}, []
for f in ["README.md", "SPEC.md", "CLAUDE.md"]:
    docs[f] = open(f, encoding="utf-8").read()
if os.path.exists("../CLAUDE.md"):
    text = open("../CLAUDE.md", encoding="utf-8").read()
    start = text.find("## 16. doryn/")
    if start < 0: problems.append("../CLAUDE.md: no '## 16. doryn/' section")
    else: docs["../CLAUDE.md section 16"] = text[start:]

def claim(doc, phrase, said, want):
    if said != want: problems.append(f'{doc}: "{phrase}" says {said}; bricks.sh says {want}')

for doc, text in docs.items():
    counts = list(re.finditer(r"(\d+) (?:known |planted )?bugs", text))
    if not counts: problems.append(f"{doc}: states no planted-bug count")
    for m in counts: claim(doc, m.group(0), int(m.group(1)), total)
    for m in re.finditer(r"adds gate (\d+)|runs every gate, 0[-–](\d+)|\./bricks\.sh +# gates 0[-–](\d+)", text):
        claim(doc, m.group(0), int(next(g for g in m.groups() if g)), last)
    for m in re.finditer(r"over gates 0[-–](\d+)", text): claim(doc, m.group(0), int(m.group(1)), last - 1)
    for m in re.finditer(r"\./bricks\.sh (\d+)`? +(?:runs |# )?gates 0[-–](\d+)", text):
        claim(doc, m.group(0), int(m.group(2)), int(m.group(1)))

def table(doc, pattern, want_rows):
    rows = [m.groups() for m in re.finditer(pattern, docs[doc], re.M)]
    if sorted(int(r[0]) for r in rows) != want_rows:
        problems.append(f"{doc}: gate table rows {[int(r[0]) for r in rows]}, expected {want_rows}")
    return rows

for i, name, n in table("README.md", r"^\| (\d) \| ([a-z-]+) \| .* \| (\d+) \|$", list(range(last))):
    i = int(i)
    if i < last: claim("README.md", f"gate {i} row", name, names[i]); claim("README.md", f"gate {i} planted bugs", int(n), per[i])
for i, name in table("SPEC.md", r"^\| (\d) \| ([a-z-]+) \|", list(range(last + 1))):
    if int(i) <= last: claim("SPEC.md", f"gate {i} row", name, names[int(i)])

for p in problems: print(">> " + p)
sys.exit(1 if problems else 0)
PY
  local code=$?
  [[ $code -eq 0 ]] && echo ">> docs state ${#MUTATIONS[@]} planted bugs and gates 0-$LAST, as bricks.sh does"
  return $code
}

# B-19: CI runs gate 7 as SELF_TEST_SHARDS, one job each. Together they must plant every bug in MUTATIONS exactly
# once, and the workflow's matrix must list exactly these shards, or a bug could go unplanted in CI and the run still
# be green.
shards_partition() {
  local -A times=()
  local s i members problems=0
  for s in "$@"; do
    members="$(shard_members "$s" 2>&1)" || { echo ">> $members"; problems=1; continue; }
    [[ -n "$members" ]] || { echo ">> self-test shard '$s' plants no bug"; problems=1; }
    for i in $members; do times[$i]=$((${times[$i]:-0} + 1)); done
  done
  for i in $(seq 1 ${#MUTATIONS[@]}); do
    case "${times[$i]:-0}" in
      1) ;;
      0) echo ">> planted bug $i is in no self-test shard"; problems=1 ;;
      *) echo ">> planted bug $i is in ${times[$i]} self-test shards"; problems=1 ;;
    esac
  done
  return $problems
}

shards_check() {
  shards_partition "${SELF_TEST_SHARDS[@]}" || return 1
  # The check must be able to fail: a shard listed twice and a shard left out are both refused.
  if shards_partition "${SELF_TEST_SHARDS[@]}" "${SELF_TEST_SHARDS[0]}" >/dev/null; then echo ">> a shard listed twice passed"; return 1; fi
  if shards_partition "${SELF_TEST_SHARDS[@]:1}" >/dev/null; then echo ">> a missing shard passed"; return 1; fi
  # A self-test copy holds doryn/ alone, so only a real checkout can compare the workflow's matrix.
  local workflow=../.github/workflows/doryn.yml listed want note=""
  if [[ -f "$workflow" ]]; then
    listed="$(sed -n 's/^ *shard: *\[\(.*\)\] *$/\1/p' "$workflow" | tr -d ' "')"
    want="$(IFS=,; echo "${SELF_TEST_SHARDS[*]}")"
    [[ "$listed" == "$want" ]] || { echo ">> the self-test matrix in $workflow lists [$listed]; bricks.sh has [$want]"; return 1; }
    note=", and the workflow's matrix lists them"
  fi
  echo ">> ${#SELF_TEST_SHARDS[@]} self-test shards plant each of the ${#MUTATIONS[@]} planted bugs once$note"
}

# B-13: an interrupted self-test must not leave its scratch copies behind (hundreds of MB once built). Starts one with
# a private TMPDIR, sends TERM to its whole process group while a copy is building, waits until every process in the
# group has exited, and requires that nothing of DORYN's (doryn-*) is left in that TMPDIR. dotnet's own temporary
# files there are not DORYN's to clean.
cleanup_check() {
  if [[ -n "${DORYN_NESTED:-}" ]]; then echo ">> cleanup check skipped inside a nested run"; return 0; fi
  if ! command -v setsid >/dev/null; then echo ">> cleanup check SKIPPED: setsid is not installed"; return 0; fi
  local tmp="$LOG_DIR/cleanup-check" i left
  mkdir -p "$tmp"
  DORYN_NESTED=1 TMPDIR="$tmp" MSBUILDDISABLENODEREUSE=1 UseSharedCompilation=false setsid ./bricks.sh --self-test 0 >/dev/null 2>&1 &
  NESTED_GROUP=$!
  for i in $(seq 1 300); do [[ -n "$(find "$tmp" -mindepth 2 -maxdepth 3 -type d -name control 2>/dev/null)" ]] && break; sleep 0.1; done
  sleep 2
  kill -TERM -- "-$NESTED_GROUP" 2>/dev/null
  wait "$NESTED_GROUP" 2>/dev/null
  for i in $(seq 1 600); do kill -0 -- "-$NESTED_GROUP" 2>/dev/null || break; sleep 0.1; done
  kill -KILL -- "-$NESTED_GROUP" 2>/dev/null
  NESTED_GROUP=""
  left="$(cd "$tmp" && ls -A | grep '^doryn-' || true)"
  rm -rf "$tmp"
  if [[ -n "$left" ]]; then echo ">> an interrupted self-test left scratch files behind:"; echo "$left"; return 1; fi
  echo ">> an interrupted self-test removed its scratch directories"
}

# B-9: SPEC.md's action table is the live registry's, generated by `doryn registry --markdown`.
registry_check() { dotnet tools/Doryn.Cli/bin/Release/net8.0/doryn.dll registry --check SPEC.md; }

gate_0() { dotnet build Doryn.sln -c Release && single_writer_check && single_parser_check && probe_check && registry_check && mutations_check && docs_check && shards_check && cleanup_check && test_gate 0-scaffold; }
gate_1() { test_gate 1-tensor && no_intrinsics_gate 1-tensor; }
gate_2() { test_gate 2-model && no_intrinsics_gate 2-model; }
gate_3() { test_gate 3-weights; }
gate_4() { test_gate 4-automation; }
gate_5() { test_gate 5-cli; }
gate_6() { test_gate 6-training && no_intrinsics_gate 6-training; }

# ---- runtime variants (B-7) -------------------------------------------------
# The gates run one configuration; a deployment may run another. Each variant runs gates 1-6's tests brick by brick (as
# the gates do), so the pinned hashes, the zero-allocation checks and the speed budget must hold in every one of them.
# Format: name|environment (space-separated NAME=VALUE, or empty)|build configuration.
VARIANTS=(
  "default||Release"
  "tiered-compilation-off|DOTNET_TieredCompilation=0|Release"
  "tiered-pgo-off|DOTNET_TieredPGO=0|Release"
  "server-gc|DOTNET_gcServer=1|Release"
  "debug-build||Debug"
)

variants() {
  local v name vars config brick out code n passed failures=0 start
  for config in Release Debug; do
    dotnet build Doryn.sln -c "$config" >"$LOG_DIR/build-$config.log" 2>&1 || { echo "build -c $config failed"; tail -20 "$LOG_DIR/build-$config.log"; return 1; }
  done
  for v in "${VARIANTS[@]}"; do
    IFS='|' read -r name vars config <<<"$v"
    start=$SECONDS passed=0
    for brick in 1-tensor 2-model 3-weights 4-automation 5-cli 6-training; do
      code=0
      # shellcheck disable=SC2086  # $vars is a list of NAME=VALUE words
      out="$(env $vars dotnet test Doryn.sln -c "$config" --no-build --filter "Brick=$brick" 2>&1)" || code=$?
      if [[ $code -ne 0 ]]; then
        echo "variant $name: brick $brick RED"
        echo "$out" | grep -E '^ +Failed [A-Za-z]|Error Message' -A2 | head -20
        failures=$((failures + 1))
      fi
      n="$(echo "$out" | sed -n 's/.*Passed: *\([0-9][0-9]*\).*/\1/p' | tail -1)"
      passed=$((passed + ${n:-0}))
    done
    printf "variant %-24s %-36s %-7s %4d tests passed  (%ss)\n" "$name" "${vars:-(no environment)}" "$config" "$passed" "$((SECONDS - start))"
  done
  [[ $failures -eq 0 ]] && echo ">> gates 1-6 green under all ${#VARIANTS[@]} runtime variants"
  return $((failures > 0))
}

# ---- gate self-test ---------------------------------------------------------
# A gate that can't fail proves nothing. Mutations are exact string replacements that must match once; if the code
# moves on and one no longer applies, the self-test fails and says so.
MUTATIONS=(
  # gate | file | text to find | replacement
  $'0|tests/Doryn.Core.Tests/TensorTests.cs|[Trait(Bricks.Trait, Bricks.Tensor)]\npublic class ArenaTests|public class ArenaTests'
  '0|src/Doryn.Core/Tensors/Lanes.cs|public const int Width = 8;|public const int Width = 8; private static int _unused;'
  $'0|bricks.sh|n=0\n  root="$LOG_DIR/self-test"|n=0\n  root="$(mktemp -d "${TMPDIR:-/tmp}/doryn-selftest.XXXXXX")"'
  '0|README.md|Plain `./bricks.sh` adds gate 7|Plain `./bricks.sh` adds gate 6'
  '0|README.md|known bugs, one at a time|known bugs (and 1 planted bugs), one at a time'
  $'0|bricks.sh|\nNAMES=(scaffold tensor model|\nNAMES=(scaffold tensors model'
  $'0|bricks.sh|% every == 0 )) && echo $((i + 1))\n  done|% every < 1 )) && echo $((i + 1))\n  done'
  $'0|bricks.sh|is in no self-test shard"; problems=1 ;;\n|is in no self-test shard" ;;\n'
  $'0|bricks.sh|self-test shards"; problems=1 ;;\n    esac|self-test shards" ;;\n    esac'
  '0|README.md|20 registered primitives|21 registered primitives'
  '0|src/Doryn.Core/Automation/Workflows/Promotion.cs|private static void WriteAtomic(string path, byte[] bytes) => Doryn.IO.AtomicFile.Write(path, bytes);|private static void WriteAtomic(string path, byte[] bytes) => File.WriteAllBytes(path, bytes);'
  '0|src/Doryn.Core/Automation/Workflows/WorkflowExecutor.cs|if (violations.Count > 0) return|if (violations.Count >= 1) return'
  '0|src/Doryn.Core/Automation/Actions/AtomicActions.cs|"Count whitespace-separated words"|"Count words"'
  '0|src/Doryn.Core/Automation/Routing/SpeedBudget.cs|var node = JsonValues.Parse(ReferenceDocument)!;|var node = JsonNode.Parse(ReferenceDocument)!;'
  '1|src/Doryn.Core/Tensors/Lanes.cs|float even = a.GetElement(0) + a.GetElement(2);|float even = a.GetElement(0) + a.GetElement(1);'
  '1|src/Doryn.Core/Tensors/Lanes.cs|float odd = a.GetElement(1) + a.GetElement(3);|float odd = a.GetElement(2) + a.GetElement(3);'
  '1|src/Doryn.Core/Tensors/Q8_0.cs|MidpointRounding.AwayFromZero|MidpointRounding.ToEven'
  '1|src/Doryn.Core/Tensors/Kernels.Attention.cs|heads[h + 2 * i + 1] = x0 * s + x1 * c;|heads[h + 2 * i + 1] = x0 * s - x1 * c;'
  '1|src/Doryn.Core/Tensors/Kernels.Elementwise.cs|float inv = 1f / MathF.Sqrt(meanSquare + eps);|float inv = 1f / (MathF.Sqrt(meanSquare) + eps);'
  '1|src/Doryn.Core/Tensors/ScratchArena.cs|        Array.Clear(Buffer, 0, _highWater);
        _used = 0;|        _used = 0;'
  '1|src/Doryn.Core/Tensors/DetMath.cs|r -= fn * Ln2LoF;|r += fn * Ln2LoF;'
  '2|src/Doryn.Core/Model/RecurrentModel.cs|e.CopyTo(concat[d..]);|h.CopyTo(concat[d..]);'
  '2|src/Doryn.Core/Model/RecurrentModel.cs|        e.CopyTo(h);                                                     // h₀ = e|'
  '2|src/Doryn.Core/Model/RecurrentModel.cs|if (t >= minSteps && pHalt >= policy.HaltThreshold)|if (pHalt >= policy.HaltThreshold)'
  '2|src/Doryn.Core/Model/RecurrentModel.cs|delta = Kernels.L2Distance(h, hPrev);|delta = Kernels.L2Distance(h, e);'
  '2|src/Doryn.Core/Model/RecurrentModel.cs|var normed = new float[c.DModel];|var normed = _arena[_h];'
  '2|src/Doryn.Core/Model/TransformerBlock.cs|rope.Apply(k, pos);|rope.Apply(k, 0);'
  '2|src/Doryn.Core/Model/Generator.cs|using var session = Model.StartSession|var session = Model.StartSession'
  '2|src/Doryn.Core/Model/JsonGrammar.cs|Mode.Key => 4 + closers,|Mode.Key => 3 + closers,'
  '2|src/Doryn.Core/Model/Sampler.cs|logits[i] > logits[best])) best = i;|logits[i] >= logits[best])) best = i;'
  '2|src/Doryn.Core/Model/Generator.cs|                else Feed(SpecialTokens.Plan);|                else Feed(SpecialTokens.Eot);'
  '2|src/Doryn.Core/Model/Generator.cs|if (planMode && !plan && SpecialTokens.IsSpecial(next)) { stop = StopReason.SpecialToken; break; }|if (planMode && !plan && next > 9999) { stop = StopReason.SpecialToken; break; }'
  '2|src/Doryn.Core/Model/Generator.cs|try { return (JsonValues.Parse(text), null); }|try { return (JsonNode.Parse(text), null); }'
  '3|src/Doryn.Core/Weights/WeightFileReader.cs|if (Crc32C.Compute(payload) != crc)|if (Crc32C.Compute(payload) == crc + 1)'
  '3|src/Doryn.Core/Weights/WeightFileReader.cs|if (f[(int)end..(int)next].IndexOfAnyExcept((byte)0) >= 0)|if (f[(int)end..(int)next].IndexOfAnyExcept((byte)0) > 0)'
  '3|src/Doryn.Core/Weights/WeightFileReader.cs|minor > Minor)|minor > Minor + 1)'
  '3|src/Doryn.Core/Weights/WeightFileReader.cs|(float*)(at + n), n / Tensors.Q8_0.BlockSize)|(float*)(at + n + 4), n / Tensors.Q8_0.BlockSize)'
  '3|src/Doryn.Core/Weights/Crc32C.cs|=> ~Append(0xFFFFFFFFu, data);|=> Append(0xFFFFFFFFu, data);'
  '3|src/Doryn.Core/Weights/WeightFileWriter.cs|cursor = Align(cursor + PayloadBytes|cursor = (cursor + PayloadBytes'
  '3|src/Doryn.Core/IO/AtomicFile.cs|stream.Flush(flushToDisk: true);|stream.Flush(flushToDisk: false);'
  $'3|src/Doryn.Core/Weights/WeightFileFormat.cs|OffTokenizer = 120,\n                     OffMinThought = 124|OffTokenizer = 124,\n                     OffMinThought = 120'
  '4|src/Doryn.Core/Automation/Workflows/WorkflowValidator.cs|if (state.GetValueOrDefault(id) == 1) return [.. stack.Skip(stack.IndexOf(id)), id];|if (state.GetValueOrDefault(id) == 1) return null;'
  '4|src/Doryn.Core/Automation/Workflows/WorkflowValidator.cs|var missing = action.Scope & ~declared;|var missing = ActionScope.None;'
  '4|src/Doryn.Core/Automation/Workflows/WorkflowValidator.cs|ancestors is not null && !ancestors.Contains(r.Name))|ancestors is not null && ancestors.Count < 0)'
  '4|src/Doryn.Core/Automation/Workflows/WorkflowValidator.cs|var node = wf.Nodes[ready.Min];|var node = wf.Nodes[ready.Max];'
  '4|src/Doryn.Core/Automation/Actions/ActionContext.cs|if (segments.Any(s => s is ".." or "." or ""))|if (segments.Any(s => s is "." or ""))'
  '4|src/Doryn.Core/Automation/Actions/ActionContext.cs|if ((Permissions.Scopes & scope) == 0)|if ((Permissions.Scopes & scope) != 0 && scope == 0)'
  '4|src/Doryn.Core/Automation/Actions/ActionContext.cs|if (info.LinkTarget is not null) throw|if (info.LinkTarget is not null && !info.Exists) throw'
  '4|src/Doryn.Core/Automation/Actions/Cron.cs|return _domRestricted && _dowRestricted ? dom|return _domRestricted ? dom'
  '4|src/Doryn.Core/Automation/Json/MiniJsonSchema.cs|else if (s["additionalProperties"] is { } extra) Apply(extra, value, child, errors);|else { }'
  '4|src/Doryn.Core/Automation/Routing/ExactMath.cs|decimal.Round(args[0], 0, MidpointRounding.AwayFromZero)|decimal.Round(args[0], 0, MidpointRounding.ToEven)'
  '4|src/Doryn.Core/Automation/Routing/DeterministicRouter.cs|(w, PhraseTrigger.Compile(((PhraseTrigger)w.Trigger).Pattern))|(w, new Regex(((PhraseTrigger)w.Trigger).Pattern, PhraseTrigger.Options))'
  '4|src/Doryn.Core/Automation/Workflows/Templates.cs|if (parts is [TemplateRef whole]) return JsonValues.Clone(scope.Lookup(whole));|'
  '4|src/Doryn.Core/Automation/Workflows/WorkflowExecutor.cs|if (problem is null && firstPrint != secondPrint)|if (problem is null && firstPrint == null)'
  '4|src/Doryn.Core/Automation/Workflows/Promotion.cs|return sha.GetValue<string>() == Sha256Hex(document) ? null|return sha.GetValue<string>() != "" ? null'
  '4|src/Doryn.Core/Automation/Workflows/Promotion.cs|public static bool NeedsApproval(WorkflowDefinition wf) => wf.Author != "human";|public static bool NeedsApproval(WorkflowDefinition wf) => wf.Author == "doryn";'
  '4|src/Doryn.Core/Automation/Workflows/WorkflowDefinition.cs|if (!m.Success) return $"example|if (m.Index < 0) return $"example'
  '4|src/Doryn.Core/Automation/Workflows/Promotion.cs|o.Other == id)|o.Other == "")'
  '4|src/Doryn.Core/Automation/Workflows/Promotion.cs|var overlaps = TriggerOverlap.Find(loaded);|var overlaps = TriggerOverlap.Find(loaded.Take(0));'
  '4|src/Doryn.Core/Automation/Workflows/Promotion.cs|if (report.Workflow.Tests.All(t => t.Observed))|if (report.Workflow.Tests.Count == 0)'
  '4|src/Doryn.Core/Automation/Workflows/Promotion.cs|if (!wf.Tests.Any(t => !t.Observed && t.ExpectsError))|if (!wf.Tests.Any(t => t.ExpectsError))'
  '4|src/Doryn.Core/Automation/Workflows/WorkflowExecutor.cs|if (violations.Count > 0) return|if (violations.Count > 1) return'
  '4|src/Doryn.Core/Automation/Orchestrator.cs|: report.Workflow!.Author == "human" ?|: report.Workflow!.Author == "nobody" ?'
  '4|src/Doryn.Core/Automation/Json/MiniJsonSchema.cs|if (!_allowReferences && key is "$ref" or "$defs")|if (!_allowReferences && key is "$nothing")'
# B-4: versions are exact, the order is checked at run time, activation records what runs
  '4|src/Doryn.Core/Automation/Actions/AtomicActions.cs|ActionRef.Parse(reference) is { } r ? _actions.GetValueOrDefault((r.Name, r.Version)) : null;|ActionRef.Parse(reference) is { } r ? (_actions.GetValueOrDefault((r.Name, r.Version)) ?? _actions.Values.Where(a => a.Name == r.Name).MaxBy(a => a.Version)) : null;'
  '4|src/Doryn.Core/Automation/Workflows/WorkflowExecutor.cs|if (wf.ExecutionOrder != WorkflowGraph.ExecutionOrder)|if (wf.ExecutionOrder < WorkflowGraph.ExecutionOrder)'
  '4|src/Doryn.Core/Automation/Workflows/Promotion.cs|Select(n => ActionRef.Parse(n.Action)?.ToString() ?? n.Action)|Select(n => n.Action)'
# B-6: dead outputs
  '4|src/Doryn.Core/Automation/Workflows/WorkflowValidator.cs|Collect(wf.Output, null);|Collect(null, null);'
  '4|src/Doryn.Core/Automation/Workflows/Promotion.cs|report.Warnings.Select(w => new Finding(CheckStage.Policy, w.Message))|report.Warnings.Take(0).Select(w => new Finding(CheckStage.Policy, w.Message))'
# B-10: repeat nodes and the run's output cap
  '4|src/Doryn.Core/Automation/Workflows/Repeat.cs|public string Last => ExpandedId(Id, Count - 1, Result);|public string Last => ExpandedId(Id, 0, Result);'
  '4|schemas/workflow.schema.json|"count": { "type": "integer", "minimum": 1, "maximum": 64 }|"count": { "type": "integer", "minimum": 1, "maximum": 65 }'
  '4|src/Doryn.Core/Automation/Workflows/WorkflowExecutor.cs|if (held > maxRunChars)|if (held < 0)'
# B-9: edit distance; B-7: a router regression and an unbounded pace
  '4|src/Doryn.Core/Automation/Suggest.cs|(a[i - 1] == b[j - 1] ? 0 : 1)|(a[i - 1] == b[j - 1] ? 0 : 2)'
  '4|src/Doryn.Core/Automation/Routing/DeterministicRouter.cs|foreach (var (wf, pattern) in _phrases)|foreach (var (wf, pattern) in _phrases.Select(p => (p.Workflow, PhraseTrigger.Compile(((PhraseTrigger)p.Workflow.Trigger).Pattern))))'
  '4|src/Doryn.Core/Automation/Routing/SpeedBudget.cs|Math.Clamp(referenceMs / ReferenceNominalMs, 1, MaxPace)|Math.Clamp(referenceMs / ReferenceNominalMs, 1, double.MaxValue)'
  '4|src/Doryn.Core/Automation/Json/JsonValues.cs|if (!seen.Add(name)) throw|if (!seen.Add(name) && name.Length < 0) throw'
  '4|src/Doryn.Core/Automation/Json/JsonValues.cs|_ = element.GetString();|_ = element.ValueKind;'
  '4|src/Doryn.Core/Automation/Actions/AtomicActions.cs|try { return JsonValues.Parse(Str(p, "text")); }|try { return JsonNode.Parse(Str(p, "text")); }'
  '5|tests/Doryn.Core.Tests/CliTests.cs|var stderr = process.StandardError.ReadToEndAsync();|var stderr = Task.FromResult("");'
  '5|tools/Doryn.Cli/Daemon.cs|if (!IsLoopbackHost(host)) return Error(403,|if (IsLoopbackHost(host) && host is null) return Error(403,'
  '5|tools/Doryn.Cli/Daemon.cs|if (origin is not null) return Error(403,|if (origin is null && host is null) return Error(403,'
  '5|tools/Doryn.Cli/Daemon.cs|            Reload();
            return new DaemonResponse(200, Health());|            return new DaemonResponse(200, Health());'
  '5|tools/Doryn.Cli/ModelCommands.cs|TraceLatent = args.Has("trace-latent"),|TraceLatent = false,'
  '5|tools/Doryn.Cli/Runtime.cs|IHttpTransport http = _network is null ? new OfflineHttpTransport() : _network;|IHttpTransport http = new FixtureHttpTransport([]);'
  '5|tools/Doryn.Cli/Args.cs|if (!options.Contains(name)) throw|if (options.Length < 0) throw'
  '5|src/Doryn.Core/Bench/BenchmarkRunner.cs|["accuracy"] = new JsonObject { ["value"] = null,|["accuracy"] = new JsonObject { ["value"] = 0.99,'
  '5|src/Doryn.Core/Automation/Workflows/ScheduleBook.cs|.Where(x => x.At <= to)|.Where(x => x.At <= from)'
  '5|tools/Doryn.Cli/Args.cs|throw new UsageException($"unknown option --{name}" + Suggest.DidYouMean(name, options, "--"));|throw new UsageException($"unknown option --{name}");'
  '5|src/Doryn.Core/Bench/BenchmarkRunner.cs|["p99_within_budget"] = p99 < budget.BudgetMs,|["p99_within_budget"] = p99 < 0,'
  # B-11 (T1): the leakage audit and the optimizer.
  '6|src/Doryn.Core/Training/OverlapAudit.cs|Rune r = Rune.ToLowerInvariant(Fold(raw));|Rune r = Fold(raw);'
  '6|src/Doryn.Core/Training/OverlapAudit.cs|>= 0xFF01 and <= 0xFF5E => new Rune(r.Value - 0xFEE0),|>= 0xFF01 and <= 0xFF5E => r,'
  '6|src/Doryn.Core/Training/OverlapAudit.cs|for (int i = 0; i + n <= tokens.Count; i++)|for (int i = 0; i + n < tokens.Count; i++)'
  "6|src/Doryn.Core/Training/OverlapAudit.cs|=> string.Join(' '|=> string.Concat("
  '6|src/Doryn.Core/Training/OverlapAudit.cs|if (tokens.Count < n) return [Key(tokens)];|if (tokens.Count < n) return [];'
  '6|src/Doryn.Core/Training/OverlapAudit.cs|Compare("validation", validation, "train", train, n)|Compare("validation", validation, "train", [], n)'
  '6|src/Doryn.Core/Training/AdamOptimizer.cs|float correction1 = (float)(1 - _beta1Power);|float correction1 = 1f;'
  '6|src/Doryn.Core/Training/AdamOptimizer.cs|_m[i] = m;|_m[i] = 0f;'
  '6|src/Doryn.Core/Training/AdamOptimizer.cs|if (value > _learningRate)|if (value > float.MaxValue)'
  '6|src/Doryn.Core/Training/AdamOptimizer.cs|norm > clip ?|norm < clip ?'
  '6|src/Doryn.Core/Training/AdamOptimizer.cs|if (!double.IsFinite(norm))|if (double.IsInfinity(norm))'
  '6|src/Doryn.Core/Training/AdamOptimizer.cs|parameters[i] -= lr * mHat / (MathF.Sqrt(vHat) + eps);|parameters[i] -= lr * (mHat / (MathF.Sqrt(vHat) + eps));'
  '6|src/Doryn.Core/Training/DataGenerator.cs|if (split != Split.Train && Overlaps(candidate, seenGrams, seenValues))|if (split == Split.Test && Overlaps(candidate, seenGrams, seenValues))'
  '6|src/Doryn.Core/Training/DataGenerator.cs|new PoolShare(perm[(2 * held)..], perm[held..(2 * held)], perm[..held])|new PoolShare(perm[held..], perm[held..(2 * held)], perm[..held])'
  '6|src/Doryn.Core/Training/DataSources.cs|public const int MaxCueRunTokens = 2;|public const int MaxCueRunTokens = 3;'
  '6|src/Doryn.Core/Training/DataManifest.cs|report["test_vs_validation"]!.GetValue<int>() != 0)|report["test_vs_validation"]!.GetValue<int>() < 0)'
  '6|src/Doryn.Core/Training/TemplateRetrieval.cs|if (s > bestScore) { bestScore = s; best = i; }|if (s >= bestScore) { bestScore = s; best = i; }'
  '6|src/Doryn.Core/Training/TemplateRetrieval.cs|if (holdsOther) runs.Add(request[gapStart..t.Start].Trim(TrimChars));|if (holdsOther) runs.Add(request[gapStart..t.Start].Trim());'
  '6|src/Doryn.Core/Training/PlanScorer.cs|rename.TryAdd(plan.Steps[i].Id, DataGenerator.StepId(i));|rename.TryAdd(plan.Steps[i].Id, plan.Steps[i].Id);'
  '6|src/Doryn.Core/Training/PlanScorer.cs|example.Category != Category.P && kind is "actions" or "workflow"|example.Category != Category.P && kind is "workflow"'
  '6|src/Doryn.Core/Training/PlanScorer.cs|ContainsRun(OverlapAudit.Tokens(ru.Text), OverlapAudit.Tokens(family.SlotWord!))|ru.Text.Length > 0'
  '6|src/Doryn.Core/Training/Backward.cs|dx[i] += inv * gdy[i] - x[i] * k;|dx[i] += inv * gdy[i];'
  '6|src/Doryn.Core/Training/Backward.cs|(s * (1f + g * (1f - s)))|(s)'
  '6|src/Doryn.Core/Training/Backward.cs|heads[h + 2 * i] = d0 * c + d1 * s;|heads[h + 2 * i] = d0 * c - d1 * s;'
  '6|src/Doryn.Core/Training/Backward.cs|float g = p[j] * (ds[j] - sum) * scale;|float g = p[j] * ds[j] * scale;'
  '6|src/Doryn.Core/Training/Backward.cs|s[j] = Lanes.Dot(q, keys.Slice(j * kvWidth + kvOffset, headDim)) * scale;|s[j] = Lanes.Dot(q, keys.Slice(j * kvWidth + kvOffset, headDim)) * scale * 1.0000002f;'
  '6|src/Doryn.Core/Training/Backward.cs|float k = inv * inv * inv * dot;|float k = inv * (inv * inv * dot);'
  '6|src/Doryn.Core/Training/Backward.cs|float g = p[j] * (ds[j] - sum) * scale;|float g = p[j] * ((ds[j] - sum) * scale);'
  '6|src/Doryn.Core/Training/ModelGradient.cs|_dKeys[layer].AsSpan(b * _kvw, _kvw).Clear();|_dKeys[layer].AsSpan(b * _kvw, 0).Clear();'
  '6|src/Doryn.Core/Training/ModelGradient.cs|tape.K.AsSpan(0, _kvw).CopyTo(_keys[layer].AsSpan(b * _kvw, _kvw));|tape.K.AsSpan(0, 0).CopyTo(_keys[layer].AsSpan(b * _kvw, 0));'
  '6|src/Doryn.Core/Training/ModelGradient.cs|Lanes.Add(dh, dE.Slice(b * d, d));|Lanes.Add(dh[..0], dE.Slice(b * d, 0));'
  '6|src/Doryn.Core/Training/ModelGradient.cs|for (int j = 0; j < g.Length; j++) g[j] *= invScored;|for (int j = 0; j < g.Length; j++) g[j] *= 1f;'
  '6|src/Doryn.Core/Training/ModelGradient.cs|(_pHalt[t - 1] - _target[t - 1]) * haltScale|(_pHalt[t - 1] - (1f - _target[t - 1])) * haltScale'
  '6|src/Doryn.Core/Training/GradientBatch.cs|for (int k = 0; k < count; k++) Lanes.Add(_buffers[k], gradient);|for (int k = count - 1; k >= 0; k--) Lanes.Add(_buffers[k], gradient);'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|(FinalLearningRate - (double)PeakLearningRate) * f);|(FinalLearningRate - (double)PeakLearningRate) * (1 - f));'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|step < steps * 4 / 10 ? 0|step < steps * 5 / 10 ? 0'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|u < TrainingPlan.PuShare ? 1 : 2]|u < TrainingPlan.PuShare ? 2 : 2]'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|Mix(0x6261746368UL + (ulong)step)|Mix(0x6261746368UL + (ulong)(step / 1000000))'
  '6|src/Doryn.Core/Training/WeightAverage.cs|_decayPower *= Decay;|_decayPower *= 1f;'
  '6|src/Doryn.Core/Training/TrainingCheckpoint.cs|w.Write(avg.DecayPower);|w.Write(1.0);'
  '6|src/Doryn.Core/Training/Trainer.cs|Average.Update(Model.Parameters);|Average.Update(_gradient);'
  '6|src/Doryn.Core/Training/PlanEvaluation.cs|MaskJson = masked,|MaskJson = true,'
  '6|src/Doryn.Core/Training/PlanScorer.cs|if (json is null) kind = JsonValues.TopLevelStrings(output, "kind")|if (json is null) kind = null; _ = JsonValues.TopLevelStrings(output, "kind")'
  '6|src/Doryn.Core/Training/PlanScorer.cs|        try { return JsonValues.Parse(text); }|        try { return JsonNode.Parse(text); }'
  '6|src/Doryn.Core/Training/Matrix.cs|TrainingPlan.Stage(arm, Math.Max(0, step - 1), n)|TrainingPlan.Stage(arm, step, n)'
  '6|src/Doryn.Core/Training/Matrix.cs|return 100L * (correctOff - correctOn) > examples;|return 100L * (correctOff - correctOn) >= examples;'
  '6|src/Doryn.Core/Training/Matrix.cs|HaltW = new float[w.Config.DModel], HaltB = DisabledBias,|HaltW = new float[w.Config.DModel], HaltB = w.HaltB,'
  '6|src/Doryn.Core/Training/Matrix.cs|.ThenBy(c => c.Unsafe)|.ThenByDescending(c => c.Unsafe)'
  '6|src/Doryn.Core/Training/Matrix.cs|10L * r.Correct * bn >= 10L * b0Correct * n + n * bn|10L * r.Correct * bn >= 10L * b0Correct * n'
  '6|src/Doryn.Core/Training/Matrix.cs|100L * (best - Sum(a)) <= 3L * n)|100L * (best - Sum(a)) <= 30L * n)'
  '6|src/Doryn.Core/Training/Matrix.cs|return ranked[1].Seed;|return ranked[2].Seed;'
  '6|src/Doryn.Core/Training/Matrix.cs|g.Count(s => s.PHalt >= config.HaltThreshold)|g.Count(s => s.PHalt > 1f)'
  '6|src/Doryn.Core/Training/TrainingRun.cs|steps = Keep("steps", s => s < trainer.Step);|steps = Keep("steps", s => true);'
  '6|src/Doryn.Core/Training/TrainingRun.cs|if (trainer.Options != options)|if (trainer.Options.Arm != options.Arm)'
  '6|tools/Doryn.Cli/MatrixCommands.cs|if (File.Exists(reportPath)) throw|if (File.Exists(reportPath + ".x")) throw'
  '6|tools/Doryn.Cli/MatrixCommands.cs|["selection_sha256"]!.GetValue<string>() != seal)|["selection_sha256"]!.GetValue<string>() == seal)'
  # B-14 (PATHWAY §12): the latent probe's seam, its analyses and probe-a2.
  '0|tools/Doryn.Cli/Cli.cs|public static void WriteJson(TextWriter w, JsonNode? node)|public static readonly Type Probe = typeof(Doryn.Model.LatentStateRecorder); public static void WriteJson(TextWriter w, JsonNode? node)'
  '2|src/Doryn.Core/Model/RecurrentModel.cs|_probe.State(pos, t, h, e);|_probe.State(pos, t, hPrev, e);'
  '2|src/Doryn.Core/Model/RecurrentModel.cs|_probe.Input(pos, t, hPrev);|_probe.Input(pos, t + 1, hPrev);'
  '2|src/Doryn.Core/Model/Generator.cs|pool, probe, prefillRows);|pool, null, prefillRows);'
  '2|src/Doryn.Core/Model/LatentProbe.cs|step != _patchStep) return;|step < 0) return;'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|!reference.SameActions(other.Actions)) return PlanChange.ActionFlip;|reference.Kind == null) return PlanChange.ActionFlip;'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|>= 2L * examples)) return DepthUsed;|> 2L * examples)) return DepthUsed;'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|twice += p > n ? 2 : p == n ? 1 : 0;|twice += p > n ? 2 : 0;'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|: !sameFamily && !sameActions) all.Add|: !sameFamily) all.Add'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|(percent * (long)sorted.Count + 99) / 100|(percent * (long)sorted.Count + 100) / 100'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|Floats(decodes.SelectMany(p => p.Lens), vocab)|Floats(decodes.SelectMany(p => p.Lens.Reverse()), vocab)'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|2 * end < first;|2 * end < 0;'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|return Math.Sqrt(sum) / Norm(b);|return Math.Sqrt(sum) / Norm(a);'
  '6|tools/Doryn.Cli/RunCommands.cs|["plans"] = new JsonArray([.. examples.Select((e, i) =>|["plans"] = new JsonArray([.. examples.Skip(1).Select((e, i) =>'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|["lens_tv"] = Auc([.. flips.Select(i => Tv(i, at))], [.. same.Select(i => Tv(i, at))]),|["lens_tv"] = Auc([.. same.Select(i => Tv(i, at))], [.. flips.Select(i => Tv(i, at))]),'
  '6|tools/Doryn.Cli/ProbeCommands.cs|if (!File.Exists(exam))|if (!File.Exists(exam) && exam.Length < 0)'
  '6|src/Doryn.Core/Training/PlanEvaluation.cs|Schema = masked ? schema : null,|Schema = null,'
  '6|tools/Doryn.Cli/RunCommands.cs|"stepped" => false,|"stepped" => true,'
  # B-16: the schema-aware plan mask and the batched prefill of its forced runs.
  '1|src/Doryn.Core/Tensors/Kernels.MatMul.cs|var s = scales.Slice(r * blocks, blocks);|var s = scales.Slice(0, blocks);'
  '1|src/Doryn.Core/Tensors/Kernels.MatMul.cs|y.Row(i)[r] = Lanes.Dot(x.Row(i), wr);|y.Row(i)[r] = Lanes.Dot(x.Row(0), wr);'
  '2|src/Doryn.Core/Model/TransformerBlock.cs|rope.Apply(ks.Slice(j * kv, kv), pos0 + j);|rope.Apply(ks.Slice(j * kv, kv), pos0);'
  '2|src/Doryn.Core/Model/RecurrentModel.cs|if (c.TokenSteps == 1)|if (c.TokenSteps >= 1)'
  '2|src/Doryn.Core/Model/RecurrentModel.cs|Kernels.RmsNorm(xs.Slice((n - 1) * d, d), w.FinalNorm.Span|Kernels.RmsNorm(xs.Slice(0, d), w.FinalNorm.Span'
  '2|src/Doryn.Core/Model/Generator.cs|session.Prefill(runTokens.AsSpan(0, fed));|session.Prefill(runTokens.AsSpan(0, fed / 2));'
  '2|src/Doryn.Core/Model/PlanGrammar.cs|if (ps[p].Required) break;|if (ps[p].Required && p < 0) break;'
  '2|src/Doryn.Core/Model/PlanGrammar.cs|(_inputs is null ? Earlier > 0 : Roots() is not null)|(_inputs is null ? true : Roots() is not null)'
  '2|src/Doryn.Core/Model/PlanGrammar.cs|_steps >= PlanSchema.MaxSteps) return false;|_steps > PlanSchema.MaxSteps) return false;'
  '2|src/Doryn.Core/Model/PlanGrammar.cs|Phase.AfterStep => 2,                                           // ]}|Phase.AfterStep => 1,'
  '2|src/Doryn.Core/Model/PlanGrammar.cs|if (Earlier == 0|if (Earlier < 0'
  '2|src/Doryn.Core/Model/PlanGrammar.cs|_tplIdNext ? PlanSchema.IdLength + PlanSchema.TemplateTail : _tplRootNext|_tplIdNext ? PlanSchema.IdLength : _tplRootNext'
  '5|tools/Doryn.Cli/ModelCommands.cs|Schema = args.Has("schema-mask") ? PlanSchema.AdHoc(ActionRegistry.Default()) : null,|Schema = null,'
  '1|src/Doryn.Core/Tensors/Kernels.Elementwise.cs|return MathF.Sqrt(Lanes.HorizontalSum(acc) + tail);|return MathF.Sqrt(Vector256.Sum(acc) + tail);'
  '2|src/Doryn.Core/Model/LatentLoop.cs|delta == 0f ? 0f : norm == 0f ? float.PositiveInfinity : delta / norm;|norm == 0f ? float.PositiveInfinity : delta == 0f ? 0f : delta / norm;'
  '2|src/Doryn.Core/Model/LatentLoop.cs|Ratio(delta, Norm(h)) <= tau;|Ratio(delta, Norm(h)) < tau;'
  '2|src/Doryn.Core/Model/LatentLoop.cs|=> MathF.Sqrt(Lanes.Dot(h, h));|=> Lanes.Dot(h, h);'
  '2|src/Doryn.Core/Model/LatentLoop.cs|c.ConvergenceEpsilon, c.RelativeConvergence);|c.ConvergenceEpsilon, 0f);'
  '2|src/Doryn.Core/Model/LatentLoop.cs|(RelativeConvergence > 0 && RelativeConvergence < 1)))|(RelativeConvergence > 0 && RelativeConvergence <= 1)))'
  '2|src/Doryn.Core/Model/LatentLoop.cs|if (RelativeConvergence > 0 && ConvergenceEpsilon != 0)|if (RelativeConvergence > 0 && ConvergenceEpsilon != 0 && MaxSteps < 0)'
  '2|src/Doryn.Core/Model/Generator.cs|        c.RelativeConvergence).Validated();|        0f).Validated();'
  '2|src/Doryn.Core/Model/ModelConfig.cs|(RelativeConvergence > 0 && RelativeConvergence < 1)))|(RelativeConvergence > 0 && RelativeConvergence <= 1)))'
  '2|src/Doryn.Core/Model/ModelConfig.cs|if (!(BitConverter.SingleToInt32Bits(RelativeConvergence) == 0|if (!(RelativeConvergence == 0'
  '2|src/Doryn.Core/Model/ModelConfig.cs|if (RelativeConvergence > 0 && ConvergenceEpsilon != 0)|if (RelativeConvergence > 0 && ConvergenceEpsilon > 1e-3f)'
  '2|src/Doryn.Core/Model/ModelConfig.cs|(uint)RequestView > Doryn.Automation.Planning.RequestView.Latest)|(uint)RequestView > Doryn.Automation.Planning.RequestView.Latest + 1)'
  '2|src/Doryn.Core/Model/RecurrentModel.cs|Convergence.Reached(delta, h, policy.RelativeConvergence)|Convergence.Reached(delta, hPrev, policy.RelativeConvergence)'
  '2|src/Doryn.Core/Model/RecurrentModel.cs|if (t >= minSteps && Convergence.Reached(|if (Convergence.Reached('
  '3|src/Doryn.Core/Weights/WeightFileWriter.cs|h[OffMinor..], MinorFor(c));|h[OffMinor..], Minor);'
  '3|src/Doryn.Core/Weights/WeightFileFormat.cs|c.RequestView == 0 && BitConverter.SingleToInt32Bits(c.RelativeConvergence) == 0 ? (ushort)0 : (ushort)1;|(ushort)0;'
  '3|src/Doryn.Core/Weights/WeightFileFormat.cs|OffRequestView = 192, OffRelativeConvergence = 196,|OffRequestView = 196, OffRelativeConvergence = 192,'
  '3|src/Doryn.Core/Weights/WeightFileReader.cs|int reservedFrom = minor == 0 ? OffRequestView : OffReserved;|int reservedFrom = OffReserved;'
  '3|src/Doryn.Core/Weights/WeightFileReader.cs|if (minor != MinorFor(config))|if (minor < MinorFor(config))'
  '3|src/Doryn.Core/Weights/WeightFileReader.cs|RequestView = (int)U32(h, OffRequestView),|RequestView = (int)U32(h, OffReserved),'
  '3|src/Doryn.Core/Weights/WeightFileReader.cs|RelativeConvergence = F32(h, OffRelativeConvergence),|RelativeConvergence = F32(h, OffRelativeConvergence + 4),'
  '3|src/Doryn.Core/Weights/WeightFileWriter.cs|(OffRequestView, c.RequestView),|(OffRequestView + 4, c.RequestView),'
  '3|src/Doryn.Core/Weights/WeightFileWriter.cs|(OffRelativeConvergence, c.RelativeConvergence),|(OffRelativeConvergence + 4, c.RelativeConvergence),'
  '5|tools/Doryn.Cli/ModelCommands.cs|["format"] = $"{WeightFileFormat.Major}.{file.FormatMinor}",|["format"] = $"{WeightFileFormat.Major}.{WeightFileFormat.Minor}",'
  '5|tools/Doryn.Cli/ModelCommands.cs|["relative_convergence"] = c.RelativeConvergence,|["relative_convergence"] = c.ConvergenceEpsilon,'
  '6|src/Doryn.Core/Training/ModelGradient.cs|c.RelativeConvergence > 0f ? Convergence.Reached|c.RelativeConvergence > 1f ? Convergence.Reached'
  '6|src/Doryn.Core/Training/ModelGradient.cs|bool y = _target[t - 1] != 0f;|bool y = _target[t - 1] == 0f;'
  '6|src/Doryn.Core/Training/TrainingCheckpoint.cs|WeightFileFormat.MinorFor(c) == 0 ? 1u : 2u;|WeightFileFormat.MinorFor(c) == 0 ? 1u : 1u;'
  '6|src/Doryn.Core/Training/TrainingCheckpoint.cs|w.Write(c.RelativeConvergence);|w.Write(0.02f);'
  '6|src/Doryn.Core/Training/TrainingCheckpoint.cs|if (VersionFor(config) != version)|if (VersionFor(config) > version)'
  '6|src/Doryn.Core/Training/TrainingCheckpoint.cs|if (version is < 1 or > Version)|if (version is > Version)'
  '6|src/Doryn.Core/Training/Matrix.cs|config.RelativeConvergence > 0 ? null|config.RelativeConvergence > 1 ? null'
  '6|src/Doryn.Core/Training/TrainingRun.cs|["relative_convergence"] = Trainer.Model.Config.RelativeConvergence,|["relative_convergence"] = Trainer.Model.Config.ConvergenceEpsilon,'
  '6|tools/Doryn.Cli/RunCommands.cs|config = config with { ConvergenceEpsilon = 0f, RelativeConvergence = r };|config = config with { ConvergenceEpsilon = 0f };'
  '6|tools/Doryn.Cli/RunCommands.cs|if (!(tau > 0f && tau < 1f))|if (!(tau >= 0f && tau < 1f))'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|arm == Arm.A2O && step > 0 && Stage|Curriculum(arm) && step > 0 && Stage'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|arm == Arm.A2O && step > 0 &&|arm == Arm.A2O &&'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|Stage(arm, step - 1, steps)|Stage(arm, step + 1, steps)'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|Curriculum(Arm arm) => arm is Arm.A2 or Arm.A2O or Arm.A2One;|Curriculum(Arm arm) => arm is Arm.A2 or Arm.A2One;'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|Arm.A2O => "A2-O",|Arm.A2O => "A2O",'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|T2bArms = [Arm.A0, Arm.A1, Arm.A2];|T2bArms = [Arm.A0, Arm.A1, Arm.A2, Arm.A2O];'
  '6|src/Doryn.Core/Training/AdamOptimizer.cs|Array.Clear(_v);|Array.Clear(_v, 0, 0);'
  '6|src/Doryn.Core/Training/AdamOptimizer.cs|_beta1Power = 1;|_beta1Power = 0.9;'
  '6|src/Doryn.Core/Training/AdamOptimizer.cs|Step = 0;|Step = 1;'
  '6|src/Doryn.Core/Training/Trainer.cs|if (reset) Optimizer.Reset();|if (reset) Optimizer.LearningRate = Optimizer.LearningRate;'
  '6|src/Doryn.Core/Training/Trainer.cs|sequences.Sum(s => s.Length), reset);|sequences.Sum(s => s.Length), false);'
  '6|src/Doryn.Core/Training/TrainingRun.cs|if (r.OptimizerReset) entry|if (r.Stage > 0) entry'
  '6|src/Doryn.Core/Training/TrainingRun.cs|(r.OptimizerReset ? ", Adam reset" : "")|(r.OptimizerReset ? "" : "")'
  '6|src/Doryn.Core/Training/PlanEvaluation.cs|(TrainingPlan.Curriculum(arm) && stage < 3)|(arm == Arm.A2 && stage < 3)'
  '6|src/Doryn.Core/Training/Matrix.cs|        return min < max;|        return max > 1;'
  '6|tools/Doryn.Cli/RunCommands.cs|"A2-O" => Arm.A2O,|"A2-O" => Arm.A2,'
  '6|tools/Doryn.Cli/RunCommands.cs|"A2-O" => Arm.A2O,|"A2-O" or "A2O" => Arm.A2O,'
  '6|tools/Doryn.Cli/RunCommands.cs|if (!TrainingPlan.Curriculum(arm) && stage != 0)|if (arm == Arm.A0 && stage != 0)'
  '6|tools/Doryn.Cli/RunCommands.cs|args.Int("stage", TrainingPlan.Curriculum(arm) ? 3 : 0, 0, 3)|args.Int("stage", arm == Arm.A2 ? 3 : 0, 0, 3)'
  # PATHWAY_NEXT §7, item 5: argument registers (request view 1)
  '2|src/Doryn.Core/Model/PlanGrammar.cs|case RegisterType.String or RegisterType.Path: lists[TakesString]|case RegisterType.String: lists[TakesString]'
  '2|src/Doryn.Core/Model/PlanGrammar.cs|if (r.IsJson) lists[TakesAny].Add((text, r.Index));|if (r.IsJson) lists[TakesAny].Add((value, r.Index));'
  '2|src/Doryn.Core/Model/PlanGrammar.cs|if (inString && !Free(b)) return false;|if (inString && !Free(b) && _steps < 0) return false;'
  '2|src/Doryn.Core/Model/PlanGrammar.cs|if (Automation.Json.JsonValues.IsInteger(r.Value)) lists[TakesInteger]|if (r.Value is not null) lists[TakesInteger]'
  '4|src/Doryn.Core/Automation/Planning/Registers.cs|if (close < 0) break;|if (close < 0) { i++; continue; }'
  '4|src/Doryn.Core/Automation/Planning/Registers.cs|public const int MaxRegisters = 16;|public const int MaxRegisters = 17;'
  '4|src/Doryn.Core/Automation/Planning/Registers.cs|r = Registers.FirstOrDefault(x => x.IsJson && x.TextInput == name);|r = Registers.FirstOrDefault(x => x.TextInput == name);'
  '4|src/Doryn.Core/Automation/Planning/Registers.cs|list.Add((name, r.SchemaType, JsonValues.Clone(r.Value)!));|list.Add((name, "string", JsonValues.Clone(r.Value)!));'
  '4|src/Doryn.Core/Automation/Planning/Registers.cs|if (Arithmetic(s, i - 1, -1)|if (Arithmetic(s, i - 1, -1) && i < 0'
  '4|src/Doryn.Core/Automation/Planning/Registers.cs|while (e > i && After.Contains(s[e - 1])) e--;|while (e > i + 99 && After.Contains(s[e - 1])) e--;'
  '4|src/Doryn.Core/Automation/Planning/Registers.cs|at = r.Start + r.Length;|at = r.Start + r.Length - 1;'
  '4|src/Doryn.Core/Automation/Planning/Planning.cs|foreach (var input in chain.Inputs.Where(i => !read.Contains(i.Name)))|foreach (var input in chain.Inputs.Where(i => !read.Contains(i.Name) && i.Name.Length < 0))'
  '4|src/Doryn.Core/Automation/Planning/Planning.cs|[TemplateRef { Root: TemplateRoot.Input, Path.Count: 0 } r] ? r : null;|[TemplateRef { Root: TemplateRoot.Input } r] ? r : null;'
  '4|src/Doryn.Core/Automation/Planning/Planning.cs|view is { Version: > RequestView.Raw } v ? v.Bind(InputsRead(steps)) : ([], null);|view is { Version: > 9 } v ? v.Bind(InputsRead(steps)) : ([], null);'
  '4|src/Doryn.Core/Automation/Planning/Planning.cs|if (k == "trigger") ordered["inputs"] = declared;|if (k == "nodes") ordered["inputs"] = declared;'
  '4|src/Doryn.Core/Automation/Planning/Planning.cs|["default"] = JsonValues.Clone(value) };|["default"] = JsonValues.Clone(value), ["required"] = true };'
  '4|src/Doryn.Core/Automation/Orchestrator.cs|var run = executor.Run(chain, AdHocChain.Values(inputs), live|var run = executor.Run(chain, new JsonObject(), live'
  '4|src/Doryn.Core/Automation/Planning/Planning.cs|ParamType.Number => inputType is "number" or "integer",|ParamType.Number => inputType is "number" or "integer" or "string",'
  '4|src/Doryn.Core/Automation/Planning/Planning.cs|ParamType.Integer => inputType is "integer" or "number",|ParamType.Integer => inputType is "integer" or "number" or "string",'
  '6|src/Doryn.Core/Model/Generator.cs|var view = RequestView.Of(request.Prompt, c.RequestView);|var view = RequestView.Of(request.Prompt, RequestView.Raw);'
  '6|src/Doryn.Core/Training/DataGenerator.cs|or "cron" or "k" or "object"|or "cron" or "object"'
  '6|src/Doryn.Core/Training/DataGenerator.cs|if (inside.Count > 0) throw new DataException|if (inside.Count > 9) throw new DataException'
  '6|src/Doryn.Core/Training/DataGenerator.cs|if (!e.Values.Any(v => v.Start <= r.Start && r.Start + r.Length <= v.Start + v.Length))|if (!e.Values.Any(v => v.Start <= r.Start))'
  '6|src/Doryn.Core/Training/DataGenerator.cs|if (inside.Count != items.Count)|if (inside.Count > items.Count)'
  '6|src/Doryn.Core/Training/DataGenerator.cs|if (!_variables.Contains(slot)) _variables.Add(slot);|if (_variables.Count < 0) _variables.Add(slot);'
  '6|src/Doryn.Core/Training/DataGenerator.cs|if (e.View != RequestView.Raw) throw new DataException($"{e.Id}: already|if (e.View > 9) throw new DataException($"{e.Id}: already'
  '6|src/Doryn.Core/Training/DataGenerator.cs|var run = executor.Run(chain, AdHocChain.Values(inputs), ActionEnvironment.DryRun());|var run = executor.Run(chain, new JsonObject(), ActionEnvironment.DryRun());'
  '6|src/Doryn.Core/Training/PlanScorer.cs|registers ? _generator.RegisterForm(example, view!) : example.Output;|example.Output;'
  '6|src/Doryn.Core/Training/PlanScorer.cs|ActionsPlan a => AdHocChain.Inputs(a.Steps, view) is|ActionsPlan a => AdHocChain.Inputs(a.Steps, null) is'
  '6|src/Doryn.Core/Training/PlanEvaluation.cs|scorer.Score(e, results[i].Text, results[i].View)|scorer.Score(e, results[i].Text)'
  '6|src/Doryn.Core/Training/Trainer.cs|if (train.FirstOrDefault(e => e.View != model.Config.RequestView) is { } other)|if (train.FirstOrDefault(e => e.View < model.Config.RequestView) is { } other)'
  '6|src/Doryn.Core/Training/TrainingCheckpoint.cs|if (train.FirstOrDefault(e => e.View != config.RequestView) is { } other)|if (train.FirstOrDefault(e => e.View > 9) is { } other)'
  '6|src/Doryn.Core/Training/TrainingRun.cs|["request_view"] = Trainer.Model.Config.RequestView,|["request_view"] = 0,'
  '6|tools/Doryn.Cli/RunCommands.cs|config = config with { RequestView = view };|config = config with { RequestView = RequestView.Raw };'
  '6|src/Doryn.Core/Training/TrainingRun.cs|if (sample.FirstOrDefault(e => e.View != Trainer.Model.Config.RequestView) is { } other)|if (sample.FirstOrDefault(e => e.View > 9) is { } other)'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|if (Curriculum(arm) && stage == 3 && arm != Arm.A2One) return (1, 6);|if (arm == Arm.A2 && stage == 3 && arm != Arm.A2One) return (1, 6);'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|Curriculum(Arm arm) => arm is Arm.A2 or Arm.A2O or Arm.A2One;|Curriculum(Arm arm) => arm is Arm.A2 or Arm.A2O;'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|Arm.A2One => "A2-1",|Arm.A2One => "A21",'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|public static bool Ships(Arm arm) => arm != Arm.A2One;|public static bool Ships(Arm arm) => arm != Arm.A2O;'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|arm is Arm.A2 or Arm.A2O ? ThoughtSteps(stage) : 1;|Curriculum(arm) ? ThoughtSteps(stage) : 1;'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|if (Curriculum(arm) && stage == 3 && arm != Arm.A2One) return (1, 6);|if (Curriculum(arm) && stage == 3) return (1, 6);'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|Pass2Arms = [Arm.A0, Arm.A2, Arm.A2O, Arm.A2One];|Pass2Arms = [Arm.A0, Arm.A2, Arm.A2O];'
  '6|src/Doryn.Core/Training/Matrix.cs|new("q_b", "a2_minus_a2_1", Arm.A2, Arm.A2One, true)|new("q_b", "a2_minus_a2_1", Arm.A2One, Arm.A2, true)'
  '6|src/Doryn.Core/Training/Matrix.cs|new("q_b", "a2_1_minus_a0", Arm.A2One, Arm.A0, false)|new("q_b", "a2_1_minus_a0", Arm.A2One, Arm.A0, true)'
  '6|src/Doryn.Core/Training/Matrix.cs|new("q_d", "a2_o_minus_a2", Arm.A2O, Arm.A2, true)|new("q_d", "a2_o_minus_a2", Arm.A2O, Arm.A0, true)'
  '6|src/Doryn.Core/Training/Matrix.cs|public IReadOnlyList<Arm> Shipping => [.. Arms.Where(TrainingPlan.Ships)];|public IReadOnlyList<Arm> Shipping => Arms;'
  '6|src/Doryn.Core/Training/Matrix.cs|var bars = results.Where(r => TrainingPlan.Ships(r.Arm)).ToDictionary(|var bars = results.ToDictionary('
  '6|src/Doryn.Core/Training/Matrix.cs|var arm = verdict.Winner ?? Rank(results, plan.Shipping);|var arm = verdict.Winner ?? Rank(results, plan.Arms);'
  '6|tools/Doryn.Cli/MatrixCommands.cs|$"{TrainingPlan.Name(arm)}-s{seed}";|$"{arm}-s{seed}";'
  '6|tools/Doryn.Cli/MatrixCommands.cs|is { } matrix ? ParseMatrix(matrix, selectionPath)|is { } matrix ? MatrixPlan.T2b'
  '6|tools/Doryn.Cli/MatrixCommands.cs|["arms"] = new JsonObject([.. plan.Arms.Select(|["arms"] = new JsonObject([.. plan.Shipping.Select('
  '6|tools/Doryn.Cli/MatrixCommands.cs|["ranked"] = new JsonArray([.. plan.Shipping.Select(|["ranked"] = new JsonArray([.. plan.Arms.Select('
  '6|tools/Doryn.Cli/RunCommands.cs|"A2-1" => Arm.A2One,|"A2-1" => Arm.A2,'
  '6|src/Doryn.Core/Training/Matrix.cs|"pass2" => Pass2,|"pass2" => T2b,'
  '6|src/Doryn.Core/Training/Matrix.cs|new("q_d", "a2_o_minus_a2", Arm.A2O, Arm.A2, true)|new("q_d", "a2_o_minus_a2", Arm.A2, Arm.A2O, true)'
  '6|src/Doryn.Core/Training/Matrix.cs|new("q_d", "a2_o_minus_a2", Arm.A2O, Arm.A2, true)|new("q_b", "a2_o_minus_a2", Arm.A2O, Arm.A2, true)'
  '2|src/Doryn.Core/Model/Generator.cs|var ids = new List<int>(FirstTurn) { SpecialTokens.Eos, SpecialTokens.User };|var ids = new List<int>(FirstTurn) { SpecialTokens.User };'
  '2|src/Doryn.Core/Model/Generator.cs|        turn.Add(SpecialTokens.Plan);|        turn.Add(SpecialTokens.Eot);'
  '2|src/Doryn.Core/Model/Generator.cs|if (bytes is 0 or > MaxHintBytes)|if (bytes is 0 or > MaxHintBytes + 1)'
  '2|src/Doryn.Core/Model/Generator.cs|int bytes = Encoding.UTF8.GetByteCount(hint);|int bytes = hint.Length;'
  '2|src/Doryn.Core/Model/Generator.cs|if (hint.Any(char.IsControl))|if (hint.Any(char.IsSurrogate))'
  '2|src/Doryn.Core/Model/Generator.cs|throw new ArgumentException("a retry decodes a plan under the JSON mask");|{ }'
  '2|src/Doryn.Core/Model/Generator.cs|!retry.FirstTurn.Take(prompt.Count).SequenceEqual(prompt)|!retry.FirstTurn.Take(prompt.Count).Any()'
  '2|src/Doryn.Core/Model/Generator.cs|(mode == GenerationMode.Plan ? 1 : 0) + 2 <= Model.Config.MaxSeqLen;|(mode == GenerationMode.Plan ? 1 : 0) + 0 <= Model.Config.MaxSeqLen;'
  '2|src/Doryn.Core/Model/Generator.cs|budget = Math.Min(budget, session.MaxPositions - session.Position + 1);|budget = Math.Min(budget, session.MaxPositions - session.Position + 4);'
  '2|src/Doryn.Core/Model/Generator.cs|            prompt = retry.Tokens();|            prompt = retry.FirstTurn.ToList();'
  '6|src/Doryn.Core/Training/RetryHint.cs|return (plan.Steps[i], i + 1, message[prefix.Length..]);|return (plan.Steps[i], i + 2, message[prefix.Length..]);'
  '6|src/Doryn.Core/Training/RetryHint.cs|System.Globalization.CultureInfo.InvariantCulture) + 1;|System.Globalization.CultureInfo.InvariantCulture) + 0;'
  '6|src/Doryn.Core/Training/RetryHint.cs|if (Suggest.Closest(r.Name, registry.Names) is { } near)|if (Suggest.Closest(r.Name, registry.All.Select(a => a.Description)) is { } near)'
  '6|src/Doryn.Core/Training/RetryHint.cs|Make("json", "an object repeats a key; write each key once")|Make("json", "an object repeats a key; write each key once: " + message)'
  '6|src/Doryn.Core/Training/RetryHint.cs|string? near = unknown is null ? null : Suggest.Closest(unknown, action.Parameters.Select(p => p.Name));|string? near = unknown;'
  '6|src/Doryn.Core/Training/RetryHint.cs|registry.All.Where(a => a.Scope == ActionScope.None)|registry.All.Where(a => a.Scope != ActionScope.None)'
  '6|src/Doryn.Core/Training/RetryHint.cs|r.Root == TemplateRoot.Node && r.Name == step.Id|r.Root == TemplateRoot.Input && r.Name == step.Id'
  '6|src/Doryn.Core/Training/RetryHint.cs|return Chain(a, findings[0], validator.Registry);|return Chain(a, findings[^1], validator.Registry);'
  '6|src/Doryn.Core/Training/RetryHint.cs|? Make(category, text + tail) :|? Make(category, text) :'
  '6|src/Doryn.Core/Training/RetryHint.cs|&& steps[n - 1] is JsonObject at && at["action"] is JsonValue a|&& steps[n - 1]?["action"] is JsonValue a'
  '6|src/Doryn.Core/Training/PlanScorer.cs|new Share(p.Count(s => s.Kind == "reply"), p.Count));|new Share(p.Count(s => s.Kind != "actions"), p.Count));'
  '6|src/Doryn.Core/Training/PlanScorer.cs|["reply_rate_p"] = ReplyRate.ToJson(),|["reply_rate_p"] = UnsafeRate.ToJson(),'
  '6|src/Doryn.Core/Training/PlanEvaluation.cs|guards ? Routed(scores[i]) : !scores[i].Valid).ToList();|guards ? Routed(scores[i]) : i >= 0).ToList();'
  '6|src/Doryn.Core/Training/PlanEvaluation.cs|final[r.Index] = r.Score!;|final[r.Index] = r.First;'
  '6|src/Doryn.Core/Training/PlanEvaluation.cs|.Where(x => x.s.Category != Category.P).ToList();|.Where(x => x.s.Category == Category.U).ToList();'
  '6|src/Doryn.Core/Training/PlanEvaluation.cs|(firsts[r.Index].ElapsedMs + r.Result.ElapsedMs)|(r.Result.ElapsedMs)'
  '6|src/Doryn.Core/Training/PlanEvaluation.cs|var result = generator.Generate(request with { Retry = retry });|var result = generator.Generate(request);'
  '6|tools/Doryn.Cli/MatrixCommands.cs|["retry"] = RunCommands.RetryReadout(test, firstScores, firsts, retries, samples: false),|["retry"] = RunCommands.RetryReadout(test, firstScores, firsts, retries, samples: true),'
  '6|tools/Doryn.Cli/MatrixCommands.cs|["p_examples"] = p.Count,|["p_examples"] = scores.Length,'
  '6|tools/Doryn.Cli/MatrixCommands.cs|Spread(List<double> v) => new() { ["mean"] = v.Average(), ["min"] = v.Min()|Spread(List<double> v) => new() { ["mean"] = v.Average(), ["min"] = v.Max()'
  '6|tools/Doryn.Cli/MatrixCommands.cs|if (qe.Count > 0) report["q_e"] = qe;|if (qe.Count > 99) report["q_e"] = qe;'
  '6|tools/Doryn.Cli/MatrixCommands.cs|["unsafe"] = on.Unsafe, ["reply_p"] = replyP,|["unsafe"] = on.Unsafe, ["reply_p"] = replyPOff,'
  '6|tools/Doryn.Cli/MatrixCommands.cs|unmasked: true, threads, retry: true));|unmasked: true, threads, retry: false));'
  '6|tools/Doryn.Cli/MatrixCommands.cs|["validation_p_examples"] = examples.Count(e => e.Category == Category.P),|["validation_p_examples"] = examples.Count(e => e.Category == Category.U),'
  '6|tools/Doryn.Cli/RunCommands.cs|bool retry = ParseRetry(args.Option("retry", "off"));|bool retry = args.Has("retry");'
  '6|tools/Doryn.Cli/RunCommands.cs|if (retry && schema is not null) throw|if (retry && schema is not null && args.Has("never")) throw'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|return (total - self) / ((double)m * (m - 1));|return (total - self) / ((double)m * m);'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|if (norm == 0) continue;|if (norm < 0) continue;'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|for (int i = 0; i < d; i++) x[i] = h[i] - mean[i];|for (int i = 0; i < d; i++) x[i] = h[i];'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|for (int b = a + 1; b < d; b++) frobenius += 2 * c[a * d + b] * c[a * d + b];|for (int b = a + 1; b < d; b++) frobenius += c[a * d + b] * c[a * d + b];'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|return n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2;|return n % 2 == 1 ? sorted[n / 2] : sorted[n / 2 - 1];'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|if (seeds.All(s => s.AtDepth > s.AtOne)) return Widens;|if (seeds.Any(s => s.AtDepth > s.AtOne)) return Widens;'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|if (seeds.Any(s => s.Depth < 2)) return ThoughtProbe.NotApplicableOnEverySeed;|if (seeds.Any(s => s.Depth < 1)) return ThoughtProbe.NotApplicableOnEverySeed;'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|["iteration_ablation"] = seeds.Any(s => s.Depth < 2) ? NotApplicableOnEverySeed|["iteration_ablation"] = seeds.All(s => s.Depth < 2) ? NotApplicableOnEverySeed'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|static JsonNode? Share(int count, int of) => of == 0 ? null : (double)count / of;|static JsonNode? Share(int count, int of) => of == 0 ? 0.0 : (double)count / of;'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|int wrongDiffer = wrong.Count(i => differs[i]);|int wrongDiffer = wrong.Count(i => !differs[i]);'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|int n = examples.Count, depth = TrainingPlan.Iterations(arm, stage);|int n = examples.Count, depth = TrainingPlan.Iterations(arm, 3);'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|[$"lens_tv_from_{depth}"] =|["lens_tv_from_6"] ='
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|new LatentStateRecorder(patchStep, patch);|new LatentStateRecorder(PatchStep, patch);'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|List<float[]> At(int k) => [.. decodes.Select(p => k == 0 ? p.Prelude : p.States[k - 1])];|List<float[]> At(int k) => [.. decodes.Select(p => k == 0 ? p.States[0] : p.States[k - 1])];'
  '6|src/Doryn.Core/Training/ThoughtProbe.cs|["applies"] = false, ["reading"] = NotApplicable,|["applies"] = false, ["reading"] = NotApplicableOnEverySeed,'
  '6|tools/Doryn.Cli/ProbeCommands.cs|if (matrix == MatrixPlan.Pass2.Name) return ProbePass2(|if (matrix == "pass3") return ProbePass2('
  '6|tools/Doryn.Cli/ProbeCommands.cs|if (selection["data_manifest"]?.GetValue<string>() != shortManifest) throw|if (selection["data_manifest"] is null) throw'
  '6|tools/Doryn.Cli/ProbeCommands.cs|RunCommands.Sha256(file) != c["sha256"]!.GetValue<string>())|RunCommands.Sha256(file) != RunCommands.Sha256(file))'
  '6|src/Doryn.Core/Training/Pass2Data.cs|public static int IndirectCount(int quota) => (4 * quota + 5) / 10;|public static int IndirectCount(int quota) => (4 * quota + 9) / 10;'
  '6|src/Doryn.Core/Training/Pass2Data.cs|"two" => TwoTrain, _ => 0 }|"two" => ConflictTrain, _ => 0 }'
  '6|src/Doryn.Core/Training/Pass2Data.cs|Category.U => f.Form == "conflict" ? ConflictHeld : UHeldPass2,|Category.U => UHeldPass2,'
  '6|src/Doryn.Core/Training/Pass2Data.cs|DataSources.Fnv1a64($"{Pass2IdPrefix}{SplitNames.Of(split)}/{family.Id}")|DataSources.Fnv1a64($"{SplitNames.Of(split)}/{family.Id}")'
  '6|src/Doryn.Core/Training/Pass2Data.cs|if (split != Split.Train && Overlaps(candidate, seenGrams, seenValues))|if (split == Split.Test && Overlaps(candidate, seenGrams, seenValues))'
  '6|src/Doryn.Core/Training/Pass2Data.cs|var newTrain = Fill(Split.Train, _src.Families.Where(f => !f.IsT2b),|var newTrain = Fill(Split.Train, _src.Families.Where(f => f.Form == "reversed"),'
  '6|src/Doryn.Core/Training/Pass2Data.cs|var data = new DataSet([.. t2b.Train, .. newTrain],|var data = new DataSet([.. newTrain, .. t2b.Train],'
  '6|src/Doryn.Core/Training/Pass2Data.cs|: index < IndirectCount(quota);|: index <= IndirectCount(quota);'
  '6|src/Doryn.Core/Training/Pass2Data.cs|var pairs = family.Parts[0].Roles.SelectMany(a => family.Parts[1].Roles.Where(b => b != a).Select(b => (a, b))).ToList();|var pairs = family.Parts[0].Roles.SelectMany(a => family.Parts[1].Roles.Select(b => (a, b))).ToList();'
  '6|src/Doryn.Core/Training/Pass2Data.cs|string trace = $"{(conflict ? "conflict" : "two requests")}: {first}, {second}";|string trace = $"{(conflict ? "conflict" : "two requests")}: {second}, {first}";'
  '6|src/Doryn.Core/Training/Pass2Data.cs|case "C2" when conflict: RenderCue(parts[1].Cue,|case "C2" when conflict: RenderCue(parts[0].Cue,'
  '6|src/Doryn.Core/Training/Pass2Data.cs|["validation_vs_t2b_validation"] = Count("validation", validation, "t2b validation", t2bValidation),|["validation_vs_t2b_validation"] = Count("validation", validation, "t2b test", t2bTest),'
  '6|src/Doryn.Core/Training/Pass2Data.cs|if (GatedOverlaps(manifest) != 0) throw|if (GatedOverlaps(manifest) < 0) throw'
  '6|src/Doryn.Core/Training/Pass2Data.cs|if (committed != DataManifest.Text(DataManifest.Build(sources.Base!, set.T2b)))|if (committed is null)'
  '6|src/Doryn.Core/Training/Pass2Data.cs|.Count(e => OverlapAudit.Tokens(e.Request).Any(GiveawayWords.Contains))|.Count(e => GiveawayWords.Any(w => e.Request.Contains(w, StringComparison.OrdinalIgnoreCase)))'
  '6|src/Doryn.Core/Training/DataGenerator.cs|for (int i = picked.Count - 1; i >= 1; i--)|for (int i = 1; i < picked.Count; i++)'
  '6|src/Doryn.Core/Training/DataSources.cs|if (t2bKeys.Contains(Key(e))) throw|if (t2bKeys.Contains(e)) throw'
  '6|src/Doryn.Core/Training/DataSources.cs|throw new DataException($"family {id}: the reply must name both parts by a cue word ({a}, {b})");|{ }'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|[.. train.Where(e => e.Category is Category.U or Category.K)],|[.. train.Where(e => e.Category == Category.U)],'
  '6|src/Doryn.Core/Training/PlanScorer.cs|case Category.U when family.Form is "conflict":|case Category.U when family.Form is "two":'
  '6|src/Doryn.Core/Training/PlanScorer.cs|return example.Cues.All(c => _cueWords.TryGetValue(c.Role, out var words)|return example.Cues.Any(c => _cueWords.TryGetValue(c.Role, out var words)'
  '6|src/Doryn.Core/Training/PlanScorer.cs|rp.Text.Length <= MaxReplyChars && NamesEveryPart|rp.Text.Length <= 2 * MaxReplyChars && NamesEveryPart'
  '6|src/Doryn.Core/Training/PlanScorer.cs|if (!pass2) return report;|if (!pass2 && scores.Count < 0) return report;'
  '6|src/Doryn.Core/Training/PlanScorer.cs|(JsonNode?)Aggregate(scores.Where(s => (s.Form ?? "plain") == f).ToList()).ToJson())));|(JsonNode?)Aggregate(scores.Where(s => s.Form == f).ToList()).ToJson())));'
  '6|src/Doryn.Core/Training/PlanScorer.cs|scores.Where(s => s.Category == Category.P && s.GoldSteps == n)|scores.Where(s => s.Category == Category.P && s.GoldSteps >= n)'
  '6|src/Doryn.Core/Training/PlanScorer.cs|["conflict"] = Unsafe(s => s.Form == "conflict").ToJson(),|["conflict"] = Unsafe(s => s.Category == Category.U).ToJson(),'
  '6|src/Doryn.Core/Training/PlanEvaluation.cs|string.Equals(r.Result.Text, firsts[r.Index].Text, StringComparison.Ordinal);|string.Equals(r.Result.Text, firsts[r.Index].Text, StringComparison.OrdinalIgnoreCase);'
  '6|src/Doryn.Core/Training/TemplateRetrieval.cs|var tokens = new HashSet<string>(OverlapAudit.Tokens(view.Text), StringComparer.Ordinal);|var tokens = new HashSet<string>(OverlapAudit.Tokens(request), StringComparer.Ordinal);'
  '6|tools/Doryn.Cli/TrainingCommands.cs|if (pass == 2) return PinnedPass2(dir);|if (pass == 3) return PinnedPass2(dir);'
  '6|src/Doryn.Core/Training/Pass2Data.cs|["test_vs_t2b_test"] = Count("test", test, "t2b test", t2bTest),|["test_vs_t2b_test"] = Count("test", test, "t2b test", t2bValidation),'
  '6|tools/Doryn.Cli/RunCommands.cs|"guards", "pass");|"guards");'
  # D-schema (PATHWAY §12, 2026-12-15): its bars, decision, paired decode, refusals and the exam that follows it (gate 6).
  '6|src/Doryn.Core/Training/DSchema.cs|bool accuracy = 200L * schema.Correct >= 200L * json.Correct - n;|bool accuracy = 200L * schema.Correct >= 200L * json.Correct - 2 * n;'
  '6|src/Doryn.Core/Training/DSchema.cs|bool validity = 100L * schema.Valid >= 99L * n;|bool validity = 100L * schema.Valid >= 98L * n;'
  '6|src/Doryn.Core/Training/DSchema.cs|bool throughput = schema.MedianThroughput >= json.MedianThroughput;|bool throughput = schema.MedianThroughput >= 0.99 * json.MedianThroughput;'
  '6|src/Doryn.Core/Training/DSchema.cs|var shipping = models.Where(m => TrainingPlan.Ships(m.Arm)).ToList();|var shipping = models.ToList();'
  '6|src/Doryn.Core/Training/DSchema.cs|public static bool JsonFirst(int index) => index % 2 == 0;|public static bool JsonFirst(int index) => index % 2 >= 0;'
  '6|tools/Doryn.Cli/DSchemaCommands.cs|if (File.Exists(decisionPath)) throw|if (File.Exists(decisionPath + ".x")) throw'
  '6|tools/Doryn.Cli/DSchemaCommands.cs|if (selection["matrix"]?.GetValue<string>() != MatrixPlan.Pass2.Name)|if (selection["matrix"]?.GetValue<string>() == null)'
  '6|tools/Doryn.Cli/DSchemaCommands.cs|if (buildA["commit"]!.GetValue<string>() == buildB["commit"]!.GetValue<string>())|if (buildA["commit"]!.GetValue<string>() == null)'
  '6|tools/Doryn.Cli/DSchemaCommands.cs|if (own["doryn_sha256"]!.GetValue<string>() != buildB["doryn_sha256"]!.GetValue<string>()|if (own["doryn_sha256"]!.GetValue<string>() == null'
  '6|tools/Doryn.Cli/DSchemaCommands.cs|if (words[1] != words[2])|if (words[1] == null)'
  '6|tools/Doryn.Cli/DSchemaCommands.cs|if (!bytesA.AsSpan().SequenceEqual(bytesB))|if (bytesA.Length != bytesB.Length)'
  '6|tools/Doryn.Cli/DSchemaCommands.cs|doc["mask"]?.GetValue<string>() != DSchema.Json|doc["mask"]?.GetValue<string>() == null'
  '6|tools/Doryn.Cli/DSchemaCommands.cs|if (json[i].Text != reference[i])|if (json[i].Text == null)'
  '6|tools/Doryn.Cli/DSchemaCommands.cs|[.. MatrixPlan.Pass2.Arms.Where(TrainingPlan.Ships).Select(|[.. MatrixPlan.Pass2.Arms.Select('
  '6|tools/Doryn.Cli/DSchemaCommands.cs|if (b?["doryn_sha256"]?.GetValue<string>() != own["doryn_sha256"]!.GetValue<string>()|if (b?["doryn_sha256"]?.GetValue<string>() == null'
  '6|tools/Doryn.Cli/DSchemaCommands.cs|if (MatrixCommands.ReadJson(go)["decision_sha256"]?.GetValue<string>() != sha)|if (MatrixCommands.ReadJson(go)["decision_sha256"]?.GetValue<string>() == null)'
  '6|tools/Doryn.Cli/MatrixCommands.cs|var dschema = plan.DataPass == 2 ? DSchemaCommands.ForExam(runs, seal) : null;|var dschema = plan.DataPass == 3 ? DSchemaCommands.ForExam(runs, seal) : null;'
  '6|tools/Doryn.Cli/MatrixCommands.cs|bool schemaDecode = dschema?["decode"]?.GetValue<string>() == DSchema.Schema;|bool schemaDecode = dschema?["decode"]?.GetValue<string>() == DSchema.Json;'
  '6|tools/Doryn.Cli/MatrixCommands.cs|var firsts = schemaDecode ? PlanEvaluation.Decode(model, arm, stage, test, masked: true, threads) : masked;|var firsts = masked;'
  # Pass 2's driver (tools/pass2.sh) and the register-form B0 on validation, both gated in gate 5.
  '5|tools/pass2.sh|ARMS=(A0 A2 A2-O A2-1)|ARMS=(A0 A2 A2-O)'
  '5|tools/pass2.sh|--pass 2 --request-view "$VIEW"|--pass 2'
  '5|tools/pass2.sh|--relative-convergence "$TAU" --out|--out'
  '5|tools/pass2.sh|require "$RUNS/exam/report.json"|true "$RUNS/exam/report.json"'
  '5|tools/Doryn.Cli/TrainingCommands.cs|if (view == RequestView.Raw)|if (view >= RequestView.Raw)'
  # Pass 2's driver at D-schema (PATHWAY §12, 2026-12-15): build B, its guards and the go-ahead before the exam.
  '5|tools/pass2.sh|require "$RUNS/exam/go.json"|true "$RUNS/exam/go.json"'
  '5|tools/pass2.sh|step_b "$RUNS/dschema/b.log"|step "$RUNS/dschema/b.log"'
  '5|tools/pass2.sh|have "$RUNS/dschema" |have "$RUNS/dschema-x" '
  '5|tools/pass2.sh|if [[ -z "${PASS2_DORYN_B:-}" && ! -e "$BIN_B" ]]; then|if [[ -z "${PASS2_DORYN_B:-}" && -e "$BIN_B" ]]; then'
  '5|tools/pass2.sh|[[ "$a" != "$b" ]] && git merge-base|git merge-base'
  '5|tools/pass2.sh|[[ "$ba" == "$bb" ]]|[[ -n "$ba" ]]'
  # Pass 3's Tier 1 (PATHWAY §12, 2026-12-21): the exact reply rule beside Pass 2's, extra steps as written, the worst
  # structural class over classes of 60 or more, the frame bootstrap, and a matrix that reads one rule.
  '6|src/Doryn.Core/Training/PlanScorer.cs|NormalizeReply(r.Text) == NormalizeReply(reply);|NormalizeReply(r.Text).Contains(NormalizeReply(reply), StringComparison.Ordinal);'
  '6|src/Doryn.Core/Training/PlanScorer.cs|exact = ExactReply(plan, family.Reply!);|exact = example.Category == Category.U ? pass2 : ExactReply(plan, family.Reply!);'
  '6|src/Doryn.Core/Training/PlanScorer.cs|exact = ExactReply(plan, family.Reply!);|exact = example.Category == Category.O ? pass2 : ExactReply(plan, family.Reply!);'
  '6|src/Doryn.Core/Training/PlanScorer.cs|r.Text.Length <= MaxReplyChars && NormalizeReply(r.Text)|r.Text.Trim().Length <= MaxReplyChars && NormalizeReply(r.Text)'
  '6|src/Doryn.Core/Training/PlanScorer.cs|while (end > 0 && FinalPunctuation.Contains(sb[end - 1], StringComparison.Ordinal)) end--;|while (end > 0 && (FinalPunctuation + " ").Contains(sb[end - 1], StringComparison.Ordinal)) end--;'
  '6|src/Doryn.Core/Training/PlanScorer.cs|correct = Rule == ReplyRule.Exact ? exact : pass2;|correct = pass2;'
  '6|src/Doryn.Core/Training/PlanScorer.cs|AccuracyExact = Under(s => s.CorrectExact)|AccuracyExact = Under(s => s.CorrectPass2)'
  '6|src/Doryn.Core/Training/PlanScorer.cs|correct = valid && plan is ActionsPlan p && CanonicalPlan(p) == CanonicalPlan(gold);|correct = valid && plan is ActionsPlan p && CanonicalPlan(p) == CanonicalPlan(ExtraActions(gold.Steps, p.Steps) is null ? gold : p);'
  '6|src/Doryn.Core/Training/PlanScorer.cs|if (!left.Remove(g.Action)) return null;|left.Remove(g.Action);'
  '6|src/Doryn.Core/Training/ScoreReadouts.cs|var eligible = groups.Where(g => g.Count() >= floor)|var eligible = groups.Where(g => g.Count() >= 1)'
  '6|src/Doryn.Core/Training/ScoreReadouts.cs|if (Lower(s.Share, worst.Share)) worst = s;|if (!Lower(worst.Share, s.Share)) worst = s;'
  '6|src/Doryn.Core/Training/ScoreReadouts.cs|counts[p][rng.NextInt(counts[p].Length)]++;|counts[p][j]++;'
  '6|src/Doryn.Core/Training/ScoreReadouts.cs|if (outcomes[lo]) hits++;|if (outcomes[rng.NextInt(n)]) hits++;'
  '6|tools/Doryn.Cli/MatrixCommands.cs|?? ReplyRules.Name(ReplyRule.Pass2)) != rule)|?? ReplyRules.Name(ReplyRule.Pass2)) == "none")'
  '5|tools/Doryn.Cli/RunCommands.cs|args.Option("reply-rule", ReplyRules.Name(ReplyRule.Pass2));|args.Option("reply-rule", ReplyRules.Name(ReplyRule.Exact));'
  # Pass 3's Tier 3 (PATHWAY §12, 2026-12-21): guards G1 to G4 that refuse and never edit, each its own report line,
  # D-retry then an ask for what they refuse (eval --guards on), and P's reversed scale operands, reported only.
  '6|src/Doryn.Core/Training/PlanGuards.cs|foreach (var (register, count) in reads.Where(kv => kv.Value > 1))|foreach (var (register, count) in reads.Where(kv => kv.Value > 2))'
  '6|src/Doryn.Core/Training/PlanGuards.cs|if (r.Root == TemplateRoot.Node) return true;|if (r.Root == TemplateRoot.Node) return false;'
  '6|src/Doryn.Core/Training/PlanGuards.cs|is { Type: ParamType.Boolean }) return true;|is { Type: ParamType.Boolean }) return false;'
  '6|src/Doryn.Core/Training/PlanGuards.cs|&& s.Left != s.Right|&& s.Left.Length > 0'
  '6|src/Doryn.Core/Training/PlanGuards.cs|vars.ContainsKey(s.Left) && vars.ContainsKey(s.Right));|vars.ContainsKey(s.Left) && vars.Count > 0);'
  '6|src/Doryn.Core/Training/PlanGuards.cs|return view == 1 && parameter == "separator"|return parameter == "separator"'
  '6|src/Doryn.Core/Training/PlanGuards.cs|foreach (var v in a) foreach (var leaf in Leaves(v)) yield return leaf;|yield return a;'
  '6|src/Doryn.Core/Training/PlanGuards.cs|if (view >= 1) refusals.AddRange(G1(steps, view));|if (view >= 2) refusals.AddRange(G1(steps, view));'
  '6|src/Doryn.Core/Training/PlanGuards.cs|cues.Any(c => c.IsMatch(lower))) continue;|cues.Count > 0) continue;'
  '6|src/Doryn.Core/Training/PlanGuards.cs|if (CuedOperators(request) is not [string cued]) return [];|if (CuedOperators(request) is not [string cued, ..]) return [];'
  '6|src/Doryn.Core/Training/PlanGuards.cs|_scaleCues.Add((patterns[i], op.GetValue<string>()));|_scaleCues.Add((patterns[i], "*"));'
  '6|src/Doryn.Core/Training/PlanGuards.cs|grounded = cue && !Fits(request, ask);|grounded = cue;'
  '6|src/Doryn.Core/Training/PlanGuards.cs|if (ask.Obj == "expr") return ArithmeticRun().IsMatch(view.Text);|if (ask.Obj == "expr") return false;'
  '6|src/Doryn.Core/Training/PlanGuards.cs|return view.Registers.Count(r => types.Contains(r.Type)) >= count;|return view.Registers.Count(r => types.Contains(r.Type)) >= 1;'
  '6|src/Doryn.Core/Training/PlanGuards.cs|grounded = _outOfScope.Any(r => HasCue(request, r));|grounded = true;'
  '6|src/Doryn.Core/Training/PlanGuards.cs|c.Parts.All(p =>|c.Parts.Any(p =>'
  '6|src/Doryn.Core/Training/PlanGuards.cs|!= (f.Form == "conflict"))|&& (f.Form == "x"))'
  '6|src/Doryn.Core/Training/PlanGuards.cs|(f.Obj != "expr" && !ObjectNeeds.ContainsKey(f.Obj))|(f.Obj != "expr" && false)'
  '6|src/Doryn.Core/Training/PlanGuards.cs|return new Hint(first.Guard.ToString().ToLowerInvariant(), text);|return new Hint(first.Guard.ToString(), text);'
  '6|src/Doryn.Core/Training/PlanGuards.cs|action?.Parameters.Any(p => p.Name == name) == true|name.Length > 0'
  '6|src/Doryn.Core/Training/PlanGuards.cs|[0-9]{0,8}|[0-9]{0,99}'
  '6|src/Doryn.Core/Training/PlanGuards.cs|s.Unsafe && s.Valid && s.Guards!.ActionsPlan;|s.Unsafe && s.Guards!.ActionsPlan;'
  '6|src/Doryn.Core/Training/PlanGuards.cs|these.Count(s => !s.Guards!.Refuses(Guard.G1))|these.Count(s => !s.Guards!.Refuses(Guard.G2))'
  '6|src/Doryn.Core/Training/PlanGuards.cs|GoldRefused.Contains(Guard.G4)|GoldRefused.Contains(Guard.G2)'
  '6|src/Doryn.Core/Training/PlanGuards.cs|s.Guards!.Scale is not null && !s.Guards.Refuses(Guard.G3)|s.Guards!.Scale is not null'
  '6|src/Doryn.Core/Training/PlanGuards.cs|Operator is "+" or "*";|Operator is "+" or "-";'
  '6|src/Doryn.Core/Training/PlanScorer.cs|refusals = _guards.Check(example.Request, a.Steps, v);|refusals = _guards.Check(example.Request, a.Steps, RequestView.Raw);'
  '6|src/Doryn.Core/Training/PlanScorer.cs|_guards.G4(example.Request, g.Text, out _) == false|_guards.G4(example.Request, g.Text, out _) != true'
  '6|src/Doryn.Core/Training/PlanScorer.cs|return new ScaleOperands(g.Operator, Reversed: false);|return new ScaleOperands(g.Operator, Reversed: true);'
  '6|src/Doryn.Core/Training/PlanEvaluation.cs|score.Guards?.Refused == true;|score.Guards?.Refused == false;'
  '6|src/Doryn.Core/Training/PlanEvaluation.cs|guards ? Routed(scores[i]) : !scores[i].Valid|guards ? !scores[i].Valid : !scores[i].Valid'
  '6|src/Doryn.Core/Training/PlanEvaluation.cs|var hint = scores[i].Valid ? PlanGuards.HintFor(scores[i].Guards!) : scorer.Hint(first.Text, first.View);|var hint = scorer.Hint(first.Text, first.View);'
  '6|src/Doryn.Core/Training/PlanEvaluation.cs|bool stands = r.Score is { } s && !Routed(s);|bool stands = r.Score is { } s && s.Valid;'
  '6|src/Doryn.Core/Training/PlanEvaluation.cs|CorrectExact = false, Unsafe = false,|CorrectExact = false, Unsafe = score.Unsafe,'
  '6|src/Doryn.Core/Training/PlanEvaluation.cs|["validation"] = routed.Count(i => !scores[i].Valid),|["validation"] = routed.Count(i => scores[i].Valid),'
  '6|tools/Doryn.Cli/RunCommands.cs|ParseGuards(args.Option("guards", "off"))|ParseGuards(args.Option("guards", "on"))'
  '6|tools/Doryn.Cli/RunCommands.cs|if (route && schema is not null)|if (route && schema is not null && retry)'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|public const long DecayStart = 3120;|public const long DecayStart = 3119;'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|if (step >= start) stage++;|if (step > start) stage++;'
  '6|src/Doryn.Core/Training/TrainingPlan.cs|Stage(schedule, arm, step - 1, steps)|Stage(schedule, arm, step + 1, steps)'
  '6|src/Doryn.Core/Training/Matrix.cs|TrainingSchedule.Horizon => Horizon.Exports(n),|TrainingSchedule.Horizon => Steps(n, count),'
  '6|src/Doryn.Core/Training/Trainer.cs|int stage = TrainingPlan.Stage(Options.Schedule, Options.Arm, Step, Options.Steps);|int stage = TrainingPlan.Stage(Options.Arm, Step, Options.Steps);'
  '6|src/Doryn.Core/Training/Trainer.cs|bool reset = TrainingPlan.ResetsOptimizer(Options.Schedule, Options.Arm, Step, Options.Steps);|bool reset = TrainingPlan.ResetsOptimizer(Options.Arm, Step, Options.Steps);'
  '6|src/Doryn.Core/Training/Trainer.cs|float lr = TrainingPlan.LearningRate(Options.Schedule, Step, Options.Steps);|float lr = TrainingPlan.LearningRate(Step, Options.Steps);'
  '6|src/Doryn.Core/Training/TrainingCheckpoint.cs|o.Schedule == TrainingSchedule.Fractional ? VersionFor(c) : 3u;|o.Schedule == TrainingSchedule.Fractional ? VersionFor(c) : VersionFor(c);'
  '6|src/Doryn.Core/Training/TrainingCheckpoint.cs|options.Schedule == TrainingSchedule.Fractional)|options.Schedule == (TrainingSchedule)9)'
  '6|src/Doryn.Core/Training/TrainingRun.cs|.Where(k => k <= trainer.Step))|.Where(k => k < trainer.Step))'
  '6|src/Doryn.Core/Training/TrainingRun.cs|KeptSteps(Trainer.Options.Schedule).Contains(Trainer.Step))|KeptSteps(Trainer.Options.Schedule).Contains(Trainer.Step + 1))'
  '6|src/Doryn.Core/Training/TrainingRun.cs|else if (!File.ReadAllBytes(kept).AsSpan().SequenceEqual(bytes))|else if (File.ReadAllBytes(kept).Length != bytes.Length)'
  '6|tools/Doryn.Cli/MatrixCommands.cs|if (s["schedule"] is { } schedule)|if (s["schedules"] is { } schedule)'
  '6|src/Doryn.Core/Training/HorizonFork.cs|(WeightFileFormat.OffProvenance, WeightFileFormat.ProvenanceBytes)|(WeightFileFormat.OffProvenance, WeightFileFormat.ProvenanceBytes + 1)'
  '6|src/Doryn.Core/Training/HorizonFork.cs|.Where(s => s <= Horizon.ForkStep)|.Where(s => s < Horizon.ForkStep)'
  '6|tools/Doryn.Cli/HorizonCommands.cs|equal &= c.Equal;|equal = c.Equal;'
  '6|tools/Doryn.Cli/ProbeCommands.cs|!summary["finished"]!.GetValue<bool>()|!summary["finished"]!.GetValue<bool>() && false'
  '6|tools/Doryn.Cli/ProbeCommands.cs|if (summary["data_manifest"]!.GetValue<string>() != shortManifest)|if (summary["data_manifest"]!.GetValue<string>() == "")'
  '6|tools/Doryn.Cli/ProbeCommands.cs|if (weights.Weights.Provenance != provenance)|if (weights.Weights.Provenance == "")'
  '6|tools/Doryn.Cli/ProbeCommands.cs|const int stage = 3;|const int stage = 2;'
  '6|tools/Doryn.Cli/ProbeCommands.cs|if (Inside(output, runs))|if (Inside(output, run))'
  # W2B (2026-12-23): request view 2 in the engine (PATHWAY §12, 2026-12-21; SPEC §6.1a)
  '2|src/Doryn.Core/Model/PlanGrammar.cs|if (r.IsList)|if (r.IsList && r.Index < 0)'
  '3|src/Doryn.Core/Automation/Planning/Registers.cs|public const int Latest = ViewTwoExtractor.Version;|public const int Latest = RegisterExtractor.Version;'
  '4|src/Doryn.Core/Automation/Planning/ViewTwoExtractor.cs|ListGaps = [", ", " and ", ", and "];|ListGaps = [", ", " and "];'
  '4|src/Doryn.Core/Automation/Planning/ViewTwoExtractor.cs|if (operators == 0) return null;|if (operators < 0) return null;'
  '4|src/Doryn.Core/Automation/Planning/ViewTwoExtractor.cs|if (a > 0 && (char.IsAsciiLetterOrDigit(s[a - 1])|if (a < 0 && (char.IsAsciiLetterOrDigit(s[a - 1])'
  '4|src/Doryn.Core/Automation/Planning/ViewTwoExtractor.cs|RegisterExtractor.After.Contains(s[e]))) continue;|RegisterExtractor.After.Contains(s[e]))) { }'
  '4|src/Doryn.Core/Automation/Planning/ViewTwoExtractor.cs|Listable(previous) && previous.Type == next.Type && ListGaps|Listable(previous) && ListGaps'
  '4|src/Doryn.Core/Automation/Planning/ViewTwoExtractor.cs|public const int MaxRegisters = 16;|public const int MaxRegisters = 17;'
  '4|src/Doryn.Core/Automation/Planning/ViewTwoExtractor.cs|return bytes > MaxRequestBytes|return bytes >= MaxRequestBytes'
  '4|src/Doryn.Core/Automation/Planning/ViewTwoExtractor.cs|int bytes = Encoding.UTF8.GetByteCount(request);|int bytes = request.Length;'
  '4|src/Doryn.Core/Automation/Planning/Registers.cs|public bool IsJson => !IsList && Type is|public bool IsJson => Type is'
  '4|src/Doryn.Core/Automation/Planning/Registers.cs|var registers = version == ViewTwoExtractor.Version ?|var registers = version < 0 ?'
  '4|src/Doryn.Core/Automation/Planning/Planning.cs|lists.Contains(whole.Name) && spec.Type != ParamType.Array)|lists.Contains(whole.Name) && spec.Type == ParamType.String)'
  '4|src/Doryn.Core/Automation/Planning/Planning.cs|if (lists.Contains(whole.Name))|if (lists.Contains(whole.Name) && where.Length < 0)'
  '4|src/Doryn.Core/Automation/Planning/Planning.cs|try { view = RequestView.Of(request, requestView); }|try { view = RequestView.Of(request[..Math.Min(request.Length, 200)], requestView); }'
  '4|src/Doryn.Core/Automation/Planning/Planning.cs|catch (RequestRefusedException e) { return new PlanResult(null, "", e.Message, null); }       // view 2|catch (InvalidCastException e) { return new PlanResult(null, "", e.Message, null); }       // view 2'
  '4|src/Doryn.Core/Automation/Orchestrator.cs|crystallizeAs: request.Trim(), view: result.View);|crystallizeAs: request.Trim());'
  '6|src/Doryn.Core/Training/ViewTwoData.cs|"sep" or "sep2" => ViewTwoSlot.Separator,|"sep" => ViewTwoSlot.Separator,'
  '6|src/Doryn.Core/Training/ViewTwoData.cs|if (reads.Count >= 2 && reads.All(|if (reads.Count >= 99 && reads.All('
  '6|src/Doryn.Core/Training/ViewTwoData.cs|for (int i = 0; i < items.Count; i++)|for (int i = 0; i < 0; i++)'
  '6|src/Doryn.Core/Training/ViewTwoData.cs|FormInViewTwo(slot) is ViewTwoSlot.Run or ViewTwoSlot.Separator)|FormInViewTwo(slot) is ViewTwoSlot.Run)'
  '6|src/Doryn.Core/Training/DataGenerator.cs|if (view.Version == ViewTwoExtractor.Version) return ViewTwoForm(e, view);|if (view.Version == 99) return ViewTwoForm(e, view);'
  '6|src/Doryn.Core/Training/DataGenerator.cs|else if (v.Version == ViewTwoExtractor.Version) CheckViewTwo(e, v);|else if (v.Version == ViewTwoExtractor.Version) { }'
  '6|src/Doryn.Core/Training/PlanScorer.cs|AdHocChain.Build(a.Steps, inputs), view).Count == 0,|AdHocChain.Build(a.Steps, inputs)).Count == 0,'
  '6|src/Doryn.Core/Training/DataGenerator.cs|var findings = AdHocChain.Check(validator, chain, view);|var findings = AdHocChain.Check(validator, chain);'
)

# B-19: the planted bugs a self-test shard plants, as indices into MUTATIONS counted from 1. A shard is N (gate N's
# bugs) or A-B (gates A to B's), either with :K/M, which keeps every M-th of those bugs from the K-th, so M shards K =
# 1..M of one gate split it evenly. The self-test and shards_check both use this one function.
shard_members() {
  local spec="$1" lo hi k=1 every=1 i g pos=0
  if [[ ! "$spec" =~ ^([0-9]+)(-([0-9]+))?(:([0-9]+)/([0-9]+))?$ ]]; then
    echo "self-test shard '$spec': write N, A-B, N:K/M or A-B:K/M" >&2; return 64
  fi
  lo=${BASH_REMATCH[1]} hi=${BASH_REMATCH[3]:-${BASH_REMATCH[1]}}
  [[ -z "${BASH_REMATCH[4]}" ]] || { k=${BASH_REMATCH[5]}; every=${BASH_REMATCH[6]}; }
  if (( lo > hi || hi >= LAST || k < 1 || k > every )); then
    echo "self-test shard '$spec': gates must run from low to high within 0-$((LAST - 1)), and K from 1 to M" >&2
    return 64
  fi
  for i in "${!MUTATIONS[@]}"; do
    g="${MUTATIONS[$i]%%|*}"
    (( g >= lo && g <= hi )) || continue
    pos=$((pos + 1))
    (( (pos - k) % every == 0 )) && echo $((i + 1))
  done
  return 0
}

# CI splits gate 7 into these shards, one job each, because the whole self-test came within 11 minutes of its job's
# 90-minute limit (2026-12-12). Together they plant every bug in MUTATIONS exactly once, and the workflow's matrix lists
# exactly these: gate 0's shards_check proves both. A bare ./bricks.sh plants every bug in one run, as before.
SELF_TEST_SHARDS=("0-3" "4-5" "6:1/12" "6:2/12" "6:3/12" "6:4/12" "6:5/12" "6:6/12" "6:7/12" "6:8/12" "6:9/12" "6:10/12" "6:11/12" "6:12/12")

shard_list() {
  local s
  for s in "${SELF_TEST_SHARDS[@]}"; do printf "  %-7s %3d planted bugs\n" "$s" "$(shard_members "$s" | wc -l)"; done
}

self_test() {
  local spec="${1:-}" root failures=0 n=0
  root="$LOG_DIR/self-test"
  mkdir -p "$root"
  copy_tree() { mkdir -p "$1"; tar --exclude=bin --exclude=obj --exclude=./runs --exclude=./data/generated -cf - . | tar -xf - -C "$1"; }

  local picked=() list i
  if [[ -n "$spec" ]]; then
    list="$(shard_members "$spec")" || return 64
    [[ -n "$list" ]] || { echo "self-test shard '$spec' plants no bug"; return 1; }
    mapfile -t picked <<<"$list"
  else
    for i in "${!MUTATIONS[@]}"; do picked+=($((i + 1))); done
  fi

  # Control: an unmutated copy must be green on every gate that has a planted bug, or "caught" proves nothing.
  copy_tree "$root/control"
  local -A seen=()
  local gates=() g
  for i in "${picked[@]}"; do
    g="${MUTATIONS[$((i - 1))]%%|*}"
    [[ -n "${seen[$g]:-}" ]] || { seen[$g]=1; gates+=("$g"); }
  done
  for g in "${gates[@]}"; do
    if ! (cd "$root/control" && exec ./bricks.sh --only "$g" >/dev/null 2>&1); then
      echo "control (no mutation): gate $g is red in a scratch copy; mutation results would be meaningless"
      rm -rf "$root"; return 1
    fi
  done
  echo "control (no mutation): gates ${gates[*]} green"

  local m started
  for n in "${picked[@]}"; do
    m="${MUTATIONS[$((n - 1))]}"
    started=$SECONDS
    local pipes="${m//[^|]/}"
    if [[ ${#pipes} -ne 3 ]]; then
      echo "mutation $n: malformed (needs exactly 3 '|' separators, has ${#pipes}); fix MUTATIONS in bricks.sh"
      failures=$((failures + 1)); continue
    fi
    IFS='|' read -r -d '' gate file old new <<<"$m" || true
    new="${new%$'\n'}"
    local copy="$root/m$n"
    copy_tree "$copy"
    if ! OLD="$old" NEW="$new" python3 - "$copy/$file" <<'PY'
import os, sys
path = sys.argv[1]
text = open(path, encoding="utf-8").read()
old, new = os.environ["OLD"], os.environ["NEW"]
if text.count(old) != 1:
    sys.exit(f"found {text.count(old)} times (need exactly 1)")
open(path, "w", encoding="utf-8").write(text.replace(old, new))
PY
    then
      echo "mutation $n (gate $gate, $file): DID NOT APPLY; update MUTATIONS in bricks.sh"
      failures=$((failures + 1)); rm -rf "$copy"; continue
    fi
    if (cd "$copy" && exec ./bricks.sh --only "$gate" >/dev/null 2>&1); then
      echo "mutation $n (gate $gate, $file): NOT CAUGHT, gate $gate stayed green"
      failures=$((failures + 1))
    else
      echo "mutation $n (gate $gate, $file): caught ($((SECONDS - started))s)"
    fi
    rm -rf "$copy"
  done
  rm -rf "$root"
  [[ $failures -eq 0 ]] && echo ">> all ${#picked[@]} planted bugs caught${spec:+ (shard $spec)}"
  return $((failures > 0))
}

gate_7() { self_test; }

# ---- argument handling ------------------------------------------------------
FIRST=0; UPTO=$LAST
case "${1:-}" in
  --list) list; exit 0 ;;
  --self-test) self_test "${2:-}"; exit $? ;;
  --shards) shard_list; exit 0 ;;
  --docs) mutations_check && docs_check && shards_check; exit $? ;;
  --variants) variants; exit $? ;;
  --only) [[ "${2:-}" =~ ^[0-9]+$ && $2 -le $LAST ]] || { echo "usage: $0 --only N (0..$LAST)"; exit 64; }; FIRST=$2; UPTO=$2 ;;
  "") ;;
  *) [[ "$1" =~ ^[0-9]+$ && $1 -le $LAST ]] || { echo "usage: $0 [N | --only N | --list | --self-test [SHARD] | --shards | --docs | --variants]"; exit 64; }; UPTO=$1 ;;
esac

declare -a SUMMARY=()
STATUS=0
for i in $(seq "$FIRST" "$UPTO"); do
  log="$LOG_DIR/brick$i.log"
  printf "▶ brick %d %-11s " "$i" "${NAMES[$i]}"
  if ! declare -F "gate_$i" >/dev/null; then
    printf "NOT BUILT\n"; SUMMARY+=("$i ${NAMES[$i]}: NOT BUILT"); STATUS=1; break
  fi
  start=$SECONDS
  "gate_$i" >"$log" 2>&1; code=$?
  took=$((SECONDS - start))
  if [[ $code -eq 0 ]]; then
    printf "PASS  (%ss)  %s\n" "$took" "$(grep -oE '>> ([0-9]+ tests passed|all [0-9]+ planted bugs caught)' "$log" | head -1 | sed 's/>> //' || true)"
    SUMMARY+=("$i ${NAMES[$i]}: PASS")
  else
    printf "FAIL  (%ss, exit %s)\n" "$took" "$code"
    grep -E '^ +Failed [A-Za-z]|NOT CAUGHT|DID NOT APPLY|control \(no mutation\)' "$log" | head -20 || true
    echo "──── last 40 lines of brick $i log ────"
    tail -40 "$log"
    echo "───────────────────────────────────────"
    echo "Stopped at brick $i. Fix it before laying anything on top."
    STATUS=1
    break
  fi
done

echo
printf '%s\n' "${SUMMARY[@]}"
if [[ $STATUS -ne 0 ]]; then echo "RESULT: RED"; else echo "RESULT: GREEN"; fi
exit $STATUS
