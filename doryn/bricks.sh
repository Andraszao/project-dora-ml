#!/usr/bin/env bash
# DORYN's brick gates. Each brick depends only on the bricks below it, and its gate must pass before anything is
# built on top. Runs the gates in order and stops at the first failure.
#
#   ./bricks.sh              run every gate
#   ./bricks.sh N            run gates 0..N
#   ./bricks.sh --only N     run gate N alone
#   ./bricks.sh --list       list the gates
#   ./bricks.sh --self-test [N]  plant known bugs (gate N's only, with N) in scratch copies; each must turn its gate red
#
# Requires the .NET 8 SDK. Exit code 0 means every gate that ran is green.
set -uo pipefail
cd "$(dirname "$0")"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1

NAMES=(scaffold tensor model weights automation cli self-test)
CHECKS=(
  "solution builds with warnings as errors; every test class has exactly one brick trait; the core references nothing outside the runtime"
  "kernels vs double references; SIMD = lane-order emulation bit for bit; pinned kernel hash, again with DOTNET_EnableHWIntrinsic=0; arena reset, poison, zero allocation"
  "recurrent model vs scalar reference; causality; cache = recompute; halting reasons; trace is a pure observer; stateless requests; zero-allocation step; JSON mask; pinned generation hash, again without intrinsics"
  "weights round-trip bit for bit; every corrupted byte refused; version, size, name and shape rules; mapped model = in-memory model"
  "schema subset, cycles, scopes, templates, dry runs, promotion harness, Tier 1 router latency"
  "CLI end to end: init-weights, verify, info, think --trace-latent, route, workflow verify/activate/run, run, serve, bench JSON"
  "one planted bug per gate 0-5 turns its gate red; an unmutated control copy stays green"
)
LAST=$((${#NAMES[@]} - 1))
LOG_DIR="$(mktemp -d "${TMPDIR:-/tmp}/doryn-bricks.XXXXXX")"
trap 'rm -rf "$LOG_DIR"' EXIT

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

gate_0() { dotnet build Doryn.sln -c Release && test_gate 0-scaffold; }
gate_1() { test_gate 1-tensor && no_intrinsics_gate 1-tensor; }
gate_2() { test_gate 2-model && no_intrinsics_gate 2-model; }
gate_3() { test_gate 3-weights; }
gate_4() { test_gate 4-automation; }
gate_5() { test_gate 5-cli; }

# ---- gate self-test ---------------------------------------------------------
# A gate that can't fail proves nothing. Mutations are exact string replacements that must match once; if the code
# moves on and one no longer applies, the self-test fails and says so.
MUTATIONS=(
  # gate | file | text to find | replacement
  $'0|tests/Doryn.Core.Tests/TensorTests.cs|[Trait(Bricks.Trait, Bricks.Tensor)]\npublic class ArenaTests|public class ArenaTests'
  '0|src/Doryn.Core/Tensors/Lanes.cs|public const int Width = 8;|public const int Width = 8; private static int _unused;'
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
  '3|src/Doryn.Core/Weights/WeightFileReader.cs|if (Crc32C.Compute(payload) != crc)|if (Crc32C.Compute(payload) == crc + 1)'
  '3|src/Doryn.Core/Weights/WeightFileReader.cs|if (f[(int)end..(int)next].IndexOfAnyExcept((byte)0) >= 0)|if (f[(int)end..(int)next].IndexOfAnyExcept((byte)0) > 0)'
  '3|src/Doryn.Core/Weights/WeightFileReader.cs|minor > Minor)|minor > Minor + 1)'
  '3|src/Doryn.Core/Weights/WeightFileReader.cs|(float*)(at + n), n / Tensors.Q8_0.BlockSize)|(float*)(at + n + 4), n / Tensors.Q8_0.BlockSize)'
  '3|src/Doryn.Core/Weights/Crc32C.cs|=> ~Append(0xFFFFFFFFu, data);|=> Append(0xFFFFFFFFu, data);'
  '3|src/Doryn.Core/Weights/WeightFileWriter.cs|cursor = Align(cursor + PayloadBytes|cursor = (cursor + PayloadBytes'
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
  '4|src/Doryn.Core/Automation/Workflows/Promotion.cs|wf.Author != "human" && (wf.Permissions.Scopes|wf.Author == "doryn" && (wf.Permissions.Scopes'
  '5|tools/Doryn.Cli/Daemon.cs|if (!IsLoopbackHost(host)) return Error(403,|if (IsLoopbackHost(host) && host is null) return Error(403,'
  '5|tools/Doryn.Cli/Daemon.cs|if (origin is not null) return Error(403,|if (origin is null && host is null) return Error(403,'
  '5|tools/Doryn.Cli/Daemon.cs|            Reload();
            return new DaemonResponse(200, Health());|            return new DaemonResponse(200, Health());'
  '5|tools/Doryn.Cli/ModelCommands.cs|TraceLatent = args.Has("trace-latent"),|TraceLatent = false,'
  '5|tools/Doryn.Cli/Runtime.cs|IHttpTransport http = _network is null ? new OfflineHttpTransport() : _network;|IHttpTransport http = new FixtureHttpTransport([]);'
  '5|tools/Doryn.Cli/Args.cs|if (!options.Contains(name)) throw|if (options.Length < 0) throw'
  '5|src/Doryn.Core/Bench/BenchmarkRunner.cs|["accuracy"] = new JsonObject { ["value"] = null,|["accuracy"] = new JsonObject { ["value"] = 0.99,'
  '5|src/Doryn.Core/Automation/Workflows/ScheduleBook.cs|.Where(x => x.At <= to)|.Where(x => x.At <= from)'
)

self_test() {
  local only="${1:-}" root failures=0 n=0
  root="$(mktemp -d "${TMPDIR:-/tmp}/doryn-selftest.XXXXXX")"
  copy_tree() { mkdir -p "$1"; tar --exclude=bin --exclude=obj --exclude=./runs -cf - . | tar -xf - -C "$1"; }

  # Control: an unmutated copy must be green on every gate that has a planted bug, or "caught" proves nothing.
  copy_tree "$root/control"
  local -A seen=()
  local gates=() g
  for m in "${MUTATIONS[@]}"; do
    g="${m%%|*}"
    [[ -n "$only" && "$g" != "$only" ]] && continue
    [[ -n "${seen[$g]:-}" ]] || { seen[$g]=1; gates+=("$g"); }
  done
  for g in "${gates[@]}"; do
    if ! (cd "$root/control" && ./bricks.sh --only "$g" >/dev/null 2>&1); then
      echo "control (no mutation): gate $g is red in a scratch copy; mutation results would be meaningless"
      rm -rf "$root"; return 1
    fi
  done
  echo "control (no mutation): gates ${gates[*]} green"

  for m in "${MUTATIONS[@]}"; do
    [[ -n "$only" && "${m%%|*}" != "$only" ]] && continue
    n=$((n + 1))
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
    if (cd "$copy" && ./bricks.sh --only "$gate" >/dev/null 2>&1); then
      echo "mutation $n (gate $gate, $file): NOT CAUGHT, gate $gate stayed green"
      failures=$((failures + 1))
    else
      echo "mutation $n (gate $gate, $file): caught"
    fi
    rm -rf "$copy"
  done
  rm -rf "$root"
  [[ $failures -eq 0 ]] && echo ">> all $n planted bugs caught"
  return $((failures > 0))
}

gate_6() { self_test; }

# ---- argument handling ------------------------------------------------------
FIRST=0; UPTO=$LAST
case "${1:-}" in
  --list) list; exit 0 ;;
  --self-test) self_test "${2:-}"; exit $? ;;
  --only) [[ "${2:-}" =~ ^[0-9]+$ && $2 -le $LAST ]] || { echo "usage: $0 --only N (0..$LAST)"; exit 64; }; FIRST=$2; UPTO=$2 ;;
  "") ;;
  *) [[ "$1" =~ ^[0-9]+$ && $1 -le $LAST ]] || { echo "usage: $0 [N | --only N | --list | --self-test]"; exit 64; }; UPTO=$1 ;;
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
