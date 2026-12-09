#!/usr/bin/env bash
# Brick-by-brick build for DORA v2.0-bio.
#
# Each brick sits on the ones below it. A brick is "laid" only when its own gate AND every gate
# beneath it pass. Run the gates in order; the run stops at the first red one.
#
#   ./bricks.sh             all gates, in order
#   ./bricks.sh 4           gates 0..4 (everything up to and including brick 4)
#   ./bricks.sh --only 5    just gate 5 (use while iterating on that brick; finish with a full run)
#   ./bricks.sh --list      show the bricks and what each gate checks
#   ./bricks.sh --self-test plant a known bug per gate in a scratch copy (data excluded); each must turn its gate red
#
# Gate 8 needs the Godot 4.5 .NET binary: GODOT=/path/to/Godot_v4.5.x-stable_mono_linux.x86_64 ./bricks.sh
# Without it, gate 8 is reported as SKIPPED. That's not a pass, and the summary says so.
# REQUIRE_GODOT=1 turns a missing Godot into a FAIL (CI sets it, so CI can never "pass" by skipping).
# Gates 9-10 need python3 with PyYAML (to check the CI workflow).
# Gates 11-13 check the real FMD dataset (tools/fetch_fmd.sh). Without the data their data-dependent part
# reports SKIPPED; the parts that need no data (checksum pins, loader unit tests, recorded results) still run.
# Any gate may report SKIPPED (exit code 77, Automake's convention; never used by the tools for errors), but only
# for a check it can't run here. That is never a pass. Every other non-zero exit is a FAIL.
set -uo pipefail
cd "$(dirname "$0")"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
# Gate 43's ImageJ, by absolute path, so the self-test's scratch copies (which leave data/ out) use it too.
[[ -z "${IMAGEJ_JAR:-}" && -f data/imagej/ij-1.54p.jar ]] && export IMAGEJ_JAR="$PWD/data/imagej/ij-1.54p.jar"

NAMES=(scaffold nn data io inference training cli godot-build godot-smoke ci-core ci-godot fmd-fetch fmd-loader fmd-eval
       n2v-diagnostic structured-mask vst calibration pool-upsample unet unet-tiling arch-eval
       bench blocked-conv perf-budget q1-recipe tiff-stack-write q10-routing cli-batch q13-conditioning ext-data q18-ext-bench quant-fidelity q12-n2v-recipe ext-data-2 q2-n2v-stop roofline-wide q19-routed scoreboard temporal timelapse-modes pilot-core app pair-check pre-pilot posterior-blend n2v2-pieces n2v2-ablation ema naf-blocks naf-ablation spot-curves b2-recheck pilot-io q3b-blend z-context z-vs-slice trace)
CHECKS=(
  "solution builds (warnings are errors, missing XML docs included); every test class belongs to exactly one brick"
  "ConvLayer/DenoisingNet/Adam/Simd: finite-difference gradient checks, optimizer behavior"
  "GrayImage, Normalization, Dihedral, BlindSpot, PatchSampler, Synthetic: data invariants"
  "TIFF/PNG decoders vs Pillow/ImageMagick fixtures, TIFF round-trip, weights file + CRC"
  "Metrics (PSNR/SSIM/noise σ), exact tiled inference, bilateral baseline"
  "Trainer, validation, progressive targets, journey log, online adapter, dataset loader"
  "dora-bio CLI end to end: synth → train → info → denoise → eval, plus the bundled model and sample"
  "Godot C# assembly compiles against Godot.NET.Sdk 4.5.1; every member in godot/scripts/*.cs is documented"
  "headless Godot: Main.tscn loads, sample → denoise → adapt, main thread never blocked"
  "CI workflow runs the full gate set on every dora-bio change; --self-test proves gates 0-7 can go red"
  "CI Godot job pins the SDK's Godot version, verifies its SHA-512, and makes gate 8 mandatory"
  "FMD fetch script pins every archive (Drive id, size, SHA-256); downloaded data matches the pins"
  "FMD loader unit tests (real layouts, test-FOV exclusion); with data: counts + no train/test leakage"
  "benchmark unit tests; docs/RESULTS.md exists; with data: the recorded synthetic-model evaluation and noise measurement reproduce exactly"
  "correlated-noise check from the noisy image alone; with data: agrees with the ground-truth measurement on every raw test image"
  "structured blind spots; recorded FMD results meet the bar set in advance (widefield +1 dB, others -0.2 dB at worst); with data + weights: they reproduce"
  "generalized Anscombe transform: unit variance across intensities on synthetic data, exact unbiased inverse"
  "noise model (variance = gain · intensity + intercept) from one image: synthetic gain within 10%, variance curve within 10%"
  "2×2 average pooling and nearest upsampling: finite-difference gradients, adjoint identities"
  "U-Net: whole-network finite-difference gradients; weights format 2 round-trips both architectures; format-1 files still load"
  "U-Net tiled inference equals whole-image inference for ragged sizes (tiles on the 2^depth grid)"
  "recorded FMD results for both architectures reproduce; the default follows the rule set before measuring"
  "dora-bio bench: denoise and train-step timings for both architectures, as JSON that passes the schema check"
  "register-blocked convolution: bit-identical to the reference kernels (forward, weight and input gradients, whole nets)"
  "dora-bio bench stays within the time budgets in tools/ci/perf_budget.json"
  "quality pass Q1: the recorded verdict follows the pre-registered rule; with data + weights the blocks reproduce"
  "multi-page TIFF stacks round-trip in every sample type; Pillow (an independent reader) reads a written stack exactly"
  "quality pass Q10: router unit tests; the recorded verdict follows the pre-registered rule; with data + weights the blocks reproduce"
  "stacks and folders stream one frame at a time: pages decode exactly, no frame outlives the next; CLI denoises a stack and a folder; peak memory flat in stack length"
  "quality pass Q13: FiLM gradients, untrained = plain bit for bit, exact tiling; the recorded verdict and the default follow the pre-registered rule; with data + weights the blocks reproduce"
  "external datasets: fetch_ext.sh pins every archive (record, size, sha256); pairing by name; with data: ext-check consistent"
  "quality pass Q18: CARE's scoring protocol; the recorded verdict follows the pre-registered rule; with data + runs/q18 the blocks reproduce"
  "fidelity (proportionality, ratio error, spots found/real) exact on synthetic ground truth; with data + weights the recorded blocks reproduce"
  "quality pass Q12: validation plan = the trainer's split; the selection log and the verdict follow the pre-registered rule; with data + runs/q12 the blocks reproduce"
  "dataset manifest pinned, licence policy holds, ATTRIBUTIONS.md generated from it; TIFF/BigTIFF/MRC stacks read per axis (independent fixtures); downloaded stack datasets match their published counts"
  "quality pass Q2: the selection signal decides the epoch (loss never uses ground truth), keep-last and save-last; the recorded choice, verdict and shipped Noise2Void defaults follow the pre-registered rule; with data + runs/q2 the blocks reproduce"
  "512-bit kernels bit-identical to the reference (forced on, any CPU); bench --roofline reports peaks, every kernel shape and the stack-run split; the 512-bit speedup floor is in gate 24's budget"
  "quality pass Q19 + Q20: the threshold rule and routed training; the recorded threshold decision (validation only), correlated-network choice and Q19 verdict follow the pre-registered rule, Q20's re-application (no CARE 2D floor) decides the routed Noise2Void default; with data + runs/q19 the blocks reproduce"
  "scoreboard: derived 2D sets keep a patch or cell in one validation group, FMD export + outside outputs scored with FMD's protocol; the recorded reading follows the pre-registered rule and PATHWAY.md's next brick follows it; noise-residual separates one-axis noise correlation from misalignment; with data + runs every score and the Tribolium diagnostic reproduce"
  "Noise2Noise from neighbouring frames and the 3-frame spatiotemporal blind spot: gradients, centre-frame residual, reflected (never clamped) endpoints, exact tiling, blind spots in the centre frame only, streaming window; both modes train and denoise from the CLI, and the leaks are refused"
  "Track A: skip-centre Noise2Noise never sees frame t (indices, sampler, validation, inference), neighbours'-mean residual, gradients, exact tiling, format 5, streaming; per-frame CARE scoring with dynamic/steady masks inside a standalone block; the post-hoc readouts see flashes, smears and flicker; the recorded reading follows the pre-registered rule, the shipped default follows it or a recorded veto; with data + runs/timelapse the spot check and readouts reproduce"
  "pilot readiness (41a): stacks follow their axes (neighbours along T with C and Z fixed, Z-stacks refused for time-lapse modes, unlabelled planes taken as T with a notice), every page read and an ImageJ stack over 4 GB refused, routing decided once per stack and never for a handful of images, unknown options refused; one entry point (app = CLI); LZW read, other codecs and unlabelled OME-XML stacks refused by name; outputs keep their ImageJ header and pixel size and name their DORA in Software; denoise --report writes one self-contained page"
  "the app at pilot level: stacks viewed a plane at a time on one display scale (residual on its own zero-centred one), adaptation routed by the plane's noise with a fresh optimizer per file, saves that never overwrite the input; headless (GODOT=…, else SKIPPED): open a calibrated time-lapse, step frames in place, denoise, adapt, save with the report beside it (header and pixel size kept, by Pillow), an OME-XML stack opened through the axes choice"
  "two-capture check (pre-registered, commit f9f148c): unbiased with honest sub-lattice error bars and paired differences on synthetic pairs, sub-pixel shift found, every guard fires or refuses; the recorded FMD verdict follows its own counts and the rules, the printed notice and the app follow the verdict; pair-check end to end; the Fiji macro round-trips an ImageJ hyperstack through a pinned ImageJ (tools/fetch_imagej.sh; REQUIRE_IMAGEJ=1 makes it mandatory); with FMD + runs the block reproduces"
  "pre-pilot safety (pre-registered, b96339a + amendment 1ac962c): the harm and brightness bookkeeping, the validation-only warning threshold, the two-level bootstrap with the seed-level t interval, the exam split; every recorded part A, B and D reading recomputed from its own numbers by the pre-registered rules, a failed warning never shipped; with data + runs/b44 the part A blocks and the B and D readings reproduce"
  "posterior blend (quality pass Q3, pre-registered, 0bb414b): the weight stays near 0 on pure noise and goes to 1 without noise, N1 in the input's own units, tiled inference + whole-frame blend = whole frame, the trust threshold and the bars as written; the recorded selection, guard, verdict and trust readout recomputed from their blocks; the shipped defaults follow them; with data + runs/b44 the blocks reproduce"
  "N2V2's pieces (pre-registered, 5f18f10): without the residual the output is the network's own in Predict, tiling, the denoiser, the trainer's loss and Adapt to sample, with finite-difference gradients; without the top skip e₀ feeds only the pool; format 6 round-trips and formats 2-5 are unchanged; median replacement reads only pixels no blind spot hides, from the original patch, whatever the order, and the neighbour rule draws as before; both options train from the CLI with routing on, and the misuses are refused"
  "N2V2's ablation (pre-registered, 5f18f10): the recorded selection follows the rule from its block (means, guards, the chosen arm), the test block's bars and verdict follow its numbers, B0's test means are part B's, train --mode n2v's defaults follow the verdict; init writes the network routed training starts from; with data + runs/b47 every block reproduces and spot checks rescore to the same bits"
  "EMA weights (pre-registered, de6c1bf): the bias-corrected average's identities, decay 0 = training without it bit for bit, the optimizer going on from the last step's weights, the kept weights the ones each epoch was judged on, one seed one result; --ema trains routed from the CLI and is recorded, the misuses refused; the recorded selection (means, spreads, fidelity, each arm's eligibility, the choice: E0) follows the rule from its block, the test splits stay unused, and train --mode n2v's default follows (ema=off); with data + runs/b48 the blocks reproduce and spot checks rescore to the same bits"
  "NAF blocks (pre-registered, 0a27f6b): finite-difference gradients through whole NAF U-Nets (N2V2 options, unaligned), blocked pointwise and depthwise = reference bit for bit, the box mean = a 2-D loop to rounding and its backward its adjoint, LayerNorm per pixel, tiled = whole frame bit for bit, nothing outside the receptive radius reaches a pixel, identity at the start, format 7; --naf, --steps-independent and step-time from the CLI, the misuses refused, the default blocks conv"
  "NAF blocks against the routed default (pre-registered, 0a27f6b): the step budget follows its recorded timings; the recorded selection (means, spreads, fidelity, each arm's eligibility, the choice: N0) follows the rule from its block, the test splits stay unused, and train --mode n2v keeps the convolution U-Net (blocks=conv); with data + runs/b50 the blocks reproduce, every NAF run records its budget, and spot checks rescore to the same bits"
  "spot curves (pre-registered, 6902b95): the sweep's k = 5 is brick 32's measure bit for bit, recall never rises with k, the three toroidal shifts as registered, a perfect output's chance pairs are what its density predicts, unrelated detections have net recall near 0, M2's interpolation, equal-precision rule, highest-k crossing and edge cases; fidelity --sweep from the CLI on a miniature test_mix: brick 32's table unchanged without it, the k = 5 row equal to brick 32's spots, every rate from its counts, M1 and M2 printed, the misuses refused"
  "B2 re-checked at matched precision (pre-registered, 6902b95): every M1, M2, mean, bar and step verdict recomputed from the recorded blocks (step 1 on MreB validation, step 2 blind on the pits only after step 1 passed); the verdict (adopted) and train --mode n2v's default U-Net (unet=n2v2) follow; the default is the explicit option bit for bit and --unet residual still trains the earlier U-Net; with data + runs/b52 the blocks reproduce and B2's seed-2026 MreB validation sweep rescores to the same bits"
  "pilot I/O (spec a6e2cc9), part 1: the report's Methods paragraph states only recorded facts (build, mode, each network's architecture, content hash and quoted training record, the routing decision, the tile core and margin, file names and SHA-256s), the same text in every culture and on every run, one plain paragraph without paths, links or citations; from the CLI it names the real hashes; gate 8 checks the app's paragraph equals the CLI's, gate 42 that a saved report's names the saved file. Part 2, dora-bio watch: a file is ingested once two polls see it unchanged (any-case extensions; hidden, ~ and partial names skipped), outputs are written to a hidden .dora-partial file, flushed and renamed, never overwritten; a reader polling the output folder never sees a partial output while two slow writers deliver stacks; outputs equal denoise's byte for byte; leftovers are removed; a restart skips finished files; --out inside --in exits 2"
  "Q3b (pre-registered, cbd34da): N3 divides Immerkaer by alpha = g_x g_y / 36 from the noise check's own correlations (each g clamped at 0, alpha floored at 0.05), equal to N2 bit for bit without correlation, restoring sigma^2 on synthetic AR(1) noise; N4 is N1's shape at N3's frame mean; both unit-invariant; Q3's arms unchanged; the model-free estimator guard reads its band in noise SD at raw and avg2 on each cell's median and the per-modality means strictly falling; the guard, validation and test blocks are recomputed by the pre-registered rules (the choice, tau and tau', every bar, the verdict over all four paths, the trust map, the diagnostic pooled per path and never gated); nothing of Q3b runs in the pipeline, the report or the app unless adopted (it wasn't); with data, every block reproduces"
  "2.5D context along Z (pre-registered, e8f6e01): format 8 round-trips its axis and formats 2-7 are written as before, a Z network computes exactly what a T network with the same weights computes, end slices mirrored without repeating the edge (Z = 2 allowed, Z = 1 refused), volumes stream 3 slices at a time and equal whole-volume inference bit for bit, the 2D and 2.5D plans hold out the same patches, the blind and reference z checks read a planted axial correlation; from the CLI both arms train along Z, denoise writes the check into the report, Methods and Software, format-1 weights still run per plane, the misuses exit 2; with data the Planaria subset matches its pins and counts and both overlap audits reproduce their RESULTS.md blocks"
  "z context against per slice (pre-registered, e8f6e01; owner's note of 2026-12-04): a patch is denoised as denoise denoises a volume (bit for bit, routed pairs included), every slice scored with CARE's protocol, z-flicker reads known cases, end slices and left-out patches as registered, validation the held-out patches in z order; the guard, routing, validation and test blocks recompute to their verdicts (both test readings for an adoption) and info --default-volume follows them; with data + runs/b56 the blocks reproduce, the Z0 retrain is bit-identical, every run matches its arm, z-eval equals ext-eval on Z0's slices and Z1's validation rescores to the same bits"
  "trace (owner, 2026-12-09, for the Bio-Dora probing study): every layer recomputes from the one before it, the output is Predict's, tiled inference's and denoise's bit for bit, the export holds the trace byte for byte; matched noise pairs differ in correlation only (same scene, same innovations, variance lambda, rho^|dx| rho^|dy|, rho = 0 bit for bit equal); from the CLI: synth --noise-pair, trace of the dilated and U-Net models read by an independent python reader (shapes, output rule, recomputed layers), two runs byte-identical, the misuses exit 2 writing nothing"
)
LAST=$((${#NAMES[@]} - 1))
LOG_DIR="$(mktemp -d "${TMPDIR:-/tmp}/dora-bricks.XXXXXX")"
trap 'rm -rf "$LOG_DIR"' EXIT

list() {
  for i in $(seq 0 $LAST); do printf "  %d  %-15s %s\n" "$i" "${NAMES[$i]}" "${CHECKS[$i]}"; done
}

# Runs one brick's xunit tests; fails if any test fails OR if the filter matched nothing.
test_gate() {
  local brick="$1" out
  # "|| code=$?" keeps a failing run from ending a `set -e` gate (gate 24) before its output is printed.
  local code=0
  out="$(dotnet test DoraBio.sln -c Release --filter "Brick=$brick" 2>&1)" || code=$?
  echo "$out"
  local passed
  passed="$(echo "$out" | sed -n 's/.*Passed: *\([0-9][0-9]*\).*/\1/p' | tail -1)"
  [[ $code -eq 0 && -n "$passed" && "$passed" -gt 0 ]] || { echo ">> gate needs at least one passing test and no failures"; return 1; }
  echo ">> $passed tests passed"
}

gate_0() { dotnet build DoraBio.sln -c Release && test_gate 0-scaffold; }
gate_1() { test_gate 1-nn; }
gate_2() { test_gate 2-data; }
gate_3() { test_gate 3-io; }
gate_4() { test_gate 4-inference; }
gate_5() { test_gate 5-training; }

gate_6() (   # subshell body: `set -e` aborts only this gate, never the runner
  set -e
  dotnet build tools/DoraBio.Cli -c Release
  cli="dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll" t="$LOG_DIR/cli"
  $cli synth --out "$t/data" --count 4 --size 64 --seed 5
  $cli train --data "$t/data" --out "$t/w.bin" --mode n2v --epochs 2 --steps 3 --batch 4 --patch 32 \
             --features 8 --journey "$t/journey.json" --describe "bricks.sh gate 6 smoke data"
  $cli info --weights "$t/w.bin" | grep -q "bricks.sh gate 6 smoke data"
  $cli denoise --weights "$t/w.bin" --in "$t/data/noisy/synthetic_000.tif" --out "$t/out.tif" --baseline "$t/base.tif"
  $cli eval --weights "$t/w.bin" --data "$t/data"
  test -s "$t/out.tif" && test -s "$t/base.tif"
  grep -q '"Status": "completed"' "$t/journey.json"
  # Unknown options are refused before any work (brick 41), and the list of known ones is exactly what the CLI reads.
  local code=0; $cli train --data "$t/data" --out "$t/x.bin" --epoch 1 >/dev/null 2>&1 || code=$?
  [[ $code -eq 2 ]] || { echo ">> an unknown option (--epoch) must be refused with exit 2, got $code"; return 1; }
  local read known
  # Options are read through Options (o.Int("…") …), or from the raw arguments before parsing (args.Contains("--…"):
  # --errors-to-stdout, which must also apply to a parse error).
  read="$(sed '/IReadOnlySet<string> Known = /,/^        };/d' tools/DoraBio.Cli/Program.cs | grep -oE 'o\.(Int|IntOrNull|String|StringOrNull|Has|Required|Double|DoubleOrNull)\("[a-z0-9-]+"|args\.Contains\("--[a-z0-9-]+"' | sed -E 's/.*\("(--)?([a-z0-9-]+)"/\2/' | sort -u)"
  known="$(sed -n '/IReadOnlySet<string> Known = /,/^        };/p' tools/DoraBio.Cli/Program.cs | grep -oE '"[a-z0-9-]+"' | tr -d '"' | sort -u)"
  [[ "$read" == "$known" ]] || { echo ">> Options.Known differs from the options the CLI reads:"; diff <(echo "$known") <(echo "$read"); return 1; }
  # The committed artifacts must still load and run.
  $cli info --weights godot/models/dora_bio_weights.bin | grep -q "SYNTHETIC"
  $cli denoise --weights godot/models/dora_bio_weights.bin --in godot/samples/synthetic_cells.tif --out "$t/sample.tif"
)

gate_7() {
  dotnet build godot/DoraBio.Godot.csproj || return 1
  # Our C# in godot/scripts must be fully documented. Godot's source generators emit undocumented public
  # members (EmitSignal…), so the compiler can't enforce this; filter to our files instead.
  local missing
  missing="$(dotnet build godot/DoraBio.Godot.csproj -p:GenerateDocumentationFile=true --no-incremental 2>&1 \
    | grep -E "warning CS(1591|157[0-4])" | grep "/godot/scripts/" | sort -u)"
  if [[ -n "$missing" ]]; then echo "$missing"; echo ">> undocumented members in godot/scripts"; return 1; fi
}

gate_8() {
  local godot="${GODOT:-$(command -v godot || true)}"
  if [[ -z "$godot" || ! -x "$godot" ]]; then
    echo "Godot 4.5 .NET binary not found; set GODOT=/path/to/Godot_v4.5.x-stable_mono_..."
    [[ "${REQUIRE_GODOT:-0}" == "1" ]] && { echo ">> REQUIRE_GODOT=1: a missing Godot is a failure"; return 1; }
    return 77
  fi
  gate_7 >/dev/null || return 1
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local t="$LOG_DIR/godot"
  mkdir -p "$t"
  # A small supervised folder for the app to train on (brick 41), and then the CLI with the same settings.
  dotnet "$CLI_DLL" synth --out "$t/synth" --count 4 --size 96 --seed 8 >/dev/null || return 1
  (cd godot && timeout 300 "$godot" --headless --path . --import >/dev/null 2>&1)
  local out
  out="$(cd godot && DORA_SMOKE_TRAIN="$t/synth" timeout 300 "$godot" --headless --path . res://tests/smoke_test.tscn 2>&1)"; local code=$?
  echo "$out"
  [[ $code -eq 0 ]] && echo "$out" | grep -q "SMOKE TEST PASSED" || return 1
  ! grep -qE "^(SCRIPT )?ERROR" <<< "$out" || { echo ">> Godot reported errors during the smoke test"; return 1; }
  # Brick 41: the app and the CLI are one pipeline. Its first denoise (before adapting) must equal `dora-bio denoise
  # --baseline` with the model the app loaded, byte for byte; the model it trained must equal `dora-bio train`'s.
  local model denoised baseline hash cli_hash
  model="$(sed -n 's/^APP MODEL: //p' <<< "$out")"
  denoised="$(sed -n 's/^APP DENOISED: //p' <<< "$out")"
  baseline="$(sed -n 's/^APP BASELINE: //p' <<< "$out")"
  hash="$(sed -n 's/^APP TRAINED HASH: //p' <<< "$out")"
  [[ -n "$model" && -f "$model" ]] || { echo ">> the app's model isn't a file on disk ('$model'), so the CLI can't be run on it"; return 1; }
  # The CLI writes the app's output name, so the two reports' Methods paragraphs (brick 53) must be the same text.
  dotnet "$CLI_DLL" denoise --weights "$model" --in godot/samples/synthetic_cells.tif --out "$t/dora_bio_denoised.tif" \
    --baseline "$t/cli_baseline.tif" --report "$t/cli_report.html" >/dev/null || return 1
  cmp -s "$t/dora_bio_denoised.tif" "$denoised" || { echo ">> the app's denoised TIFF differs from dora-bio denoise's"; return 1; }
  cmp -s "$t/cli_baseline.tif" "$baseline" || { echo ">> the app's baseline TIFF differs from dora-bio denoise --baseline's"; return 1; }
  dotnet "$CLI_DLL" train --data "$t/synth" --out "$t/cli_trained.bin" --epochs 1 --steps 30 --batch 8 --lr 0.001 >/dev/null || return 1
  cli_hash="$(dotnet "$CLI_DLL" info --weights "$t/cli_trained.bin" | sed -n 's/^content hash *: //p')"
  [[ -n "$hash" && "$hash" == "$cli_hash" ]] || { echo ">> the app trained a different model ($hash) than dora-bio train ($cli_hash)"; return 1; }
  local app_methods cli_methods
  app_methods="$(methods_paragraph "$(sed -n 's/^APP REPORT: //p' <<< "$out")")"
  cli_methods="$(methods_paragraph "$t/cli_report.html")"
  [[ -n "$app_methods" && "$app_methods" == "$cli_methods" ]] \
    || { echo ">> the app's Methods paragraph differs from dora-bio denoise --report's:"; diff <(echo "$app_methods") <(echo "$cli_methods"); return 1; }
  echo ">> app = CLI: denoised and baseline TIFFs byte-identical, the same Methods paragraph; trained weights $cli_hash"
}

WORKFLOW=../.github/workflows/dora-bio.yml

gate_9() {
  python3 tools/ci/check_workflow.py "$WORKFLOW" core || return 1
  self_test
}

gate_10() { python3 tools/ci/check_workflow.py "$WORKFLOW" godot; }

FMD=data/fmd
EXT=data/ext
CLI_DLL=tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll

gate_11() {   # fmd-fetch
  bash -n tools/fetch_fmd.sh || return 1
  local entries pinned
  entries="$(grep -cE '^  "[A-Za-z_]+\|' tools/fetch_fmd.sh)"
  pinned="$(grep -cE '^  "[A-Za-z_]+\|[A-Za-z0-9_-]+\|[0-9]+\|[0-9a-f]{64}"$' tools/fetch_fmd.sh)"
  [[ "$entries" -eq 13 && "$pinned" -eq 13 ]] || { echo ">> $pinned of $entries archives fully pinned (need 13 with id, size and sha256)"; return 1; }
  [[ -d "$FMD" ]] || { echo "pins OK; data check skipped (no FMD data: run tools/fetch_fmd.sh)"; return 77; }
  local missing=0 name sha want got count
  while IFS='|' read -r name _ _ sha; do
    sha="${sha%\"}"
    if [[ ! -f "$FMD/$name/.complete" ]]; then missing=$((missing + 1)); continue; fi
    got="$(cat "$FMD/$name/.complete")"
    [[ "$got" == "$sha" ]] || { echo ">> $name was extracted from an archive with sha256 $got, pinned $sha"; return 1; }
    want=$([[ "$name" == test_mix ]] && echo 288 || echo 5020)
    count="$(find "$FMD/$name" -type f -name '*.png' | wc -l)"
    [[ "$count" -eq "$want" ]] || { echo ">> $name has $count images, expected $want"; return 1; }
  done < <(grep -E '^  "[A-Za-z_]+\|' tools/fetch_fmd.sh | sed 's/^  "//')
  [[ $missing -eq 0 ]] || { echo "present archives verified; $missing not downloaded (run tools/fetch_fmd.sh)"; return 77; }
  echo ">> all 13 archives verified against their pins"
}

gate_12() {   # fmd-loader
  test_gate 12-fmd || return 1
  [[ -f "$FMD/test_mix/.complete" ]] || { echo "unit tests passed; real-data check skipped (no FMD data)"; return 77; }
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  dotnet "$CLI_DLL" fmd-check --root "$FMD"
}

gate_13() {   # fmd-eval
  test_gate 13-fmd-eval || return 1
  [[ -f docs/RESULTS.md ]] || { echo ">> docs/RESULTS.md is missing"; return 1; }
  [[ -f "$FMD/test_mix/.complete" ]] || { echo "results recorded; reproduction skipped (no FMD data)"; return 77; }
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  reproduces fmd-eval-synthetic fmd-eval --weights godot/models/dora_bio_weights.bin --root "$FMD" --levels raw || return 1
  reproduces fmd-noise fmd-noise --root "$FMD" --levels raw || return 1
}

gate_14() {   # n2v-diagnostic
  test_gate 14-n2v-diagnostic || return 1
  [[ -f "$FMD/test_mix/.complete" ]] || { echo "unit tests passed; real-data check skipped (no FMD data)"; return 77; }
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  # The blind check (noisy image only) must give the same verdict as the ground-truth measurement on every image.
  dotnet "$CLI_DLL" fmd-diagnose --root "$FMD" --levels raw
}

gate_15() {   # structured-mask
  test_gate 15-structured-mask || return 1
  # The bar was set before building (PATHWAY.md, P3) and never changed: on FMD test_mix (raw), vs one plain Noise2Void
  # network, widefield must gain at least 1 dB and confocal and two-photon lose at most 0.2 dB. The first design (one
  # network, structured blind spots on the flagged images) missed it and stays recorded as p3-n2v-shared; the bar is
  # checked on the second design, two networks routed by the noise check (p3-n2v-routed).
  local m plain routed bar
  for m in WideField Confocal TwoPhoton; do
    plain="$(recorded_block p3-n2v-plain | awk -v m="$m" '$1 == m { print $9 }')"
    routed="$(recorded_block p3-n2v-routed | awk -v m="$m" '$1 == m { print $9 }')"
    [[ -n "$plain" && -n "$routed" ]] || { echo ">> docs/RESULTS.md needs p3-n2v-plain and p3-n2v-routed fmd-eval blocks"; return 1; }
    bar=$([[ "$m" == WideField ]] && echo 1.0 || echo -0.2)
    awk -v a="$routed" -v b="$plain" -v n="$bar" 'BEGIN { exit !(a - b >= n - 1e-9) }' \
      || { echo ">> $m: routed $routed dB vs plain $plain dB misses the bar ($bar dB)"; return 1; }
    echo ">> $m: routed $routed dB vs plain $plain dB, bar $bar dB: met"
  done
  local w=runs/p3
  [[ -f "$FMD/test_mix/.complete" && -f $w/n2v_plain.bin && -f $w/n2v_struct.bin && -f $w/n2v_indep.bin && -f $w/n2v_corr.bin ]] \
    || { echo "bar met by the recorded results; reproduction skipped (needs FMD data and the weights from tools/experiments/p3_struct.sh)"; return 77; }
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  reproduces p3-n2v-plain fmd-eval --weights $w/n2v_plain.bin --root "$FMD" --levels raw || return 1
  reproduces p3-n2v-shared fmd-eval --weights $w/n2v_struct.bin --root "$FMD" --levels raw || return 1
  reproduces p3-n2v-routed fmd-eval --weights $w/n2v_indep.bin --weights-correlated $w/n2v_corr.bin --root "$FMD" --levels raw || return 1
}

gate_16() { test_gate 16-vst; }           # vst
gate_17() { test_gate 17-calibration; }   # calibration
gate_18() { test_gate 18-pool-upsample; } # pool-upsample
gate_19() { test_gate 19-unet; }          # unet
gate_20() { test_gate 20-unet-tiling; }   # unet-tiling

gate_22() (   # bench (subshell: set -e stops only this gate)
  set -e
  test_gate 22-bench
  dotnet build tools/DoraBio.Cli -c Release >/dev/null
  dotnet "$CLI_DLL" bench --quick --json "$LOG_DIR/bench.json"
  python3 tools/ci/check_bench.py "$LOG_DIR/bench.json"
)

gate_23() { test_gate 23-blocked-conv; }   # blocked-conv

gate_24() (   # perf-budget
  set -e
  test_gate 24-perf-budget
  dotnet build tools/DoraBio.Cli -c Release >/dev/null
  dotnet "$CLI_DLL" bench --json "$LOG_DIR/bench-full.json"
  python3 tools/ci/check_bench.py "$LOG_DIR/bench-full.json" --budget tools/ci/perf_budget.json
)

# levels_all: "level PSNR" pairs from the all-48 rows of a multi-level fmd-eval block on stdin.
levels_all() { awk '/^test_mix level/ { l = $3; sub(":", "", l) } $1 == "all" { print l, $9 }'; }

gate_25() {   # q1-recipe (quality pass Q1, pre-registered in PATHWAY.md before any run)
  # Rule: at raw, candidate >= baseline - 0.1 dB; mean over avg2..avg16 >= baseline mean + 0.5 dB; no lower level
  # below baseline - 0.1 dB. Adopted: supervised FMD training defaults to all noise levels. Not adopted: nothing ships.
  local base_raw expected recorded
  base_raw="$(recorded_block p4-unet-sup | awk '$1 == "all" { print $9 }')"
  [[ -n "$base_raw" && -n "$(recorded_block q1-baseline)" && -n "$(recorded_block q1-candidate)" ]] \
    || { echo ">> docs/RESULTS.md needs the p4-unet-sup, q1-baseline and q1-candidate blocks"; return 1; }
  expected="$( { echo "base raw $base_raw"; recorded_block q1-baseline | levels_all | sed 's/^/base /';
                 recorded_block q1-candidate | levels_all | sed 's/^/cand /'; } | awk '
    { v[$1 "," $2] = $3 }
    END {
      ok = v["cand,raw"] >= v["base,raw"] - 0.1 - 1e-9; split("avg2 avg4 avg8 avg16", L, " "); sum = 0
      for (i = 1; i <= 4; i++) { d = v["cand," L[i]] - v["base," L[i]]; sum += d; if (d < -0.1 - 1e-9) ok = 0 }
      if (sum / 4 < 0.5 - 1e-9) ok = 0
      printf "%s raw %+.2f, lower levels %+.2f on average\n", ok ? "adopted" : "not-adopted", v["cand,raw"] - v["base,raw"], sum / 4
    }')"
  recorded="$(sed -n 's/.*<!-- q1-verdict: \([a-z-]*\) -->.*/\1/p' docs/RESULTS.md)"
  [[ "${expected%% *}" == "$recorded" ]] || { echo ">> Q1's rule gives '${expected%% *}' ($expected), but RESULTS.md records '$recorded'"; return 1; }
  echo ">> Q1: $expected; recorded verdict agrees"
  local w=runs/q1
  [[ -f "$FMD/test_mix/.complete" && -f runs/p4/unet_sup.bin && -f $w/unet_levels60.bin && -f $w/unet_levels30.bin ]] \
    || { echo "verdict checked on the recorded results; reproduction skipped (needs FMD data and the Q1 weights)"; return 77; }
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  reproduces q1-baseline fmd-eval --weights runs/p4/unet_sup.bin --root "$FMD" --levels avg2,avg4,avg8,avg16 || return 1
  reproduces q1-candidate fmd-eval --weights $w/unet_levels60.bin --root "$FMD" --levels raw,avg2,avg4,avg8,avg16 || return 1
  reproduces q1-ablation fmd-eval --weights $w/unet_levels30.bin --root "$FMD" --levels raw,avg2,avg4,avg8,avg16 || return 1
}

gate_26() (   # tiff-stack-write (subshell: set -e stops only this gate)
  set -e
  test_gate 26-tiff-stack-write
  python3 -I -c "import PIL" 2>/dev/null || { echo "unit tests passed; independent-reader check skipped (Pillow not installed)"; exit 77; }
  dotnet build tools/DoraBio.Cli -c Release >/dev/null
  local t="$LOG_DIR/stack"
  dotnet "$CLI_DLL" synth --out "$t" --count 3 --width 37 --height 21 --seed 4 --stack "$t/stack.tif"
  python3 -I tools/ci/check_tiff_stack.py "$t/stack.tif" "$t/noisy"
)

gate_27() {   # q10-routing (quality pass Q10, pre-registered in PATHWAY.md before any of its code existed)
  test_gate 27-q10-routing || return 1
  # Rule: routed at raw >= A's raw (p4-unet-sup) - 0.1 dB, and routed mean over avg2..avg16 >= B's (q1-candidate) - 0.2 dB.
  local a_raw expected recorded
  a_raw="$(recorded_block p4-unet-sup | awk '$1 == "all" { print $9 }')"
  [[ -n "$a_raw" && -n "$(recorded_block q1-candidate)" && -n "$(recorded_block q10-routed)" ]] \
    || { echo ">> docs/RESULTS.md needs the p4-unet-sup, q1-candidate and q10-routed blocks"; return 1; }
  expected="$( { echo "a raw $a_raw"; recorded_block q1-candidate | levels_all | sed 's/^/b /';
                 recorded_block q10-routed | levels_all | sed 's/^/r /'; } | awk '
    { v[$1 "," $2] = $3 }
    END {
      split("avg2 avg4 avg8 avg16", L, " "); rb = 0; bb = 0
      for (i = 1; i <= 4; i++) { rb += v["r," L[i]] / 4; bb += v["b," L[i]] / 4 }
      ok = v["r,raw"] >= v["a,raw"] - 0.1 - 1e-9 && rb >= bb - 0.2 - 1e-9
      printf "%s raw %+.2f vs A, lower levels %+.2f vs B\n", ok ? "adopted" : "not-adopted", v["r,raw"] - v["a,raw"], rb - bb
    }')"
  recorded="$(sed -n 's/.*<!-- q10-verdict: \([a-z-]*\) -->.*/\1/p' docs/RESULTS.md)"
  [[ "${expected%% *}" == "$recorded" ]] || { echo ">> Q10's rule gives '${expected%% *}' ($expected), but RESULTS.md records '$recorded'"; return 1; }
  echo ">> Q10: $expected; recorded verdict agrees"
  local a=runs/p4/unet_sup.bin b=runs/q1/unet_levels60.bin threshold
  [[ -f "$FMD/test_mix/.complete" && -f $a && -f $b ]] \
    || { echo "verdict checked on the recorded results; reproduction skipped (needs FMD data and the P4/Q1 weights)"; return 77; }
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  reproduces q10-validation fmd-route --weights $a --weights-clean $b --root "$FMD" --seed 2026 || return 1
  threshold="$(recorded_block q10-validation | sed -n 's/^chosen noise threshold: //p')"
  reproduces q10-routed fmd-eval --weights $a --weights-clean $b --noise-threshold "$threshold" --root "$FMD" --levels raw,avg2,avg4,avg8,avg16 || return 1
}

gate_28() (   # cli-batch (subshell: set -e stops only this gate)
  set -e
  test_gate 28-cli-batch
  dotnet build tools/DoraBio.Cli -c Release >/dev/null
  local t="$LOG_DIR/batch" w=godot/models/dora_bio_weights.bin
  dotnet "$CLI_DLL" synth --out "$t/data" --count 3 --size 48 --seed 8 --stack "$t/stack.tif" >/dev/null
  dotnet "$CLI_DLL" denoise --weights $w --in "$t/stack.tif" --out "$t/stack_out.tif" --baseline "$t/stack_base.tif" | tee "$t/stack.log"
  grep -q "^✨ denoised 3 pages" "$t/stack.log"
  grep -q "^   peak memory: [0-9]* MB" "$t/stack.log"
  dotnet "$CLI_DLL" denoise --weights $w --in "$t/data/noisy" --out "$t/folder" | tee "$t/folder.log"
  grep -q "^✨ denoised 3 files, 3 pages" "$t/folder.log"
  test -s "$t/stack_base.tif" && test -s "$t/folder/synthetic_002.tif"
  # Peak memory must not grow with the stack's length: 40 pages of 512² may peak at most 160 MB above 3 pages (measured:
  # about 180 MB for 3 pages and +90 MB for 40; without the batch's periodic collection, +290 MB, and still rising).
  local p3 p40
  dotnet "$CLI_DLL" synth --out "$t/mem3" --count 3 --size 512 --seed 3 --stack "$t/mem3.tif" >/dev/null
  dotnet "$CLI_DLL" synth --out "$t/mem40" --count 40 --size 512 --seed 3 --stack "$t/mem40.tif" >/dev/null
  p3="$(dotnet "$CLI_DLL" denoise --weights $w --in "$t/mem3.tif" --out "$t/mem3_out.tif" | sed -n 's/^   peak memory: \([0-9]*\) MB$/\1/p')"
  p40="$(dotnet "$CLI_DLL" denoise --weights $w --in "$t/mem40.tif" --out "$t/mem40_out.tif" | sed -n 's/^   peak memory: \([0-9]*\) MB$/\1/p')"
  echo "peak memory: 3 pages $p3 MB, 40 pages $p40 MB"
  (( p40 - p3 <= 160 )) || { echo ">> peak memory grows with the stack's length (+$((p40 - p3)) MB for 37 more pages)"; exit 1; }
  # The stack's pages must equal the folder's files: Pillow, an independent reader, compares them when installed.
  python3 -I -c "import PIL" 2>/dev/null || { echo "page-for-file comparison skipped (Pillow not installed); unit tests cover it"; exit 0; }
  python3 -I - "$t/stack_out.tif" "$t/folder" <<'PY'
import sys
from pathlib import Path
from PIL import Image
stack = Image.open(sys.argv[1])
files = sorted(Path(sys.argv[2]).glob("*.tif"))
assert stack.n_frames == len(files) == 3, (stack.n_frames, len(files))
for page, file in enumerate(files):
    stack.seek(page)
    single = Image.open(file)
    assert stack.mode == single.mode == "F" and stack.tobytes() == single.tobytes(), f"page {page} differs from {file.name}"
print("stack pages equal the folder's files (Pillow)")
PY
)

gate_29() {   # q13-conditioning (quality pass Q13, pre-registered in PATHWAY.md, commit c14066f, before any of its code)
  test_gate 29-q13-conditioning || return 1
  # Rule (seed 2026, test_mix all 48): raw >= A's raw - 0.1 (A = p4-unet-sup); mean over avg2..avg16 >= B's mean - 0.1
  # (B = q1-candidate, the plain all-level U-Net, seed 2026); no level below B's - 0.2; and over seeds 2026-2028 the
  # conditioned recipe's mean raw >= the plain recipe's + 0.2. All met: adopted. Else raw >= B's raw + 0.2 and < A - 0.1:
  # improvement-recorded. Else: not-adopted.
  local block blocks=(p4-unet-sup q1-candidate q13-cond-2026 q13-cond-2027 q13-cond-2028 q13-plain-2027 q13-plain-2028)
  for block in "${blocks[@]}"; do
    [[ -n "$(recorded_block "$block")" ]] || { echo ">> docs/RESULTS.md needs the $block block"; return 1; }
  done
  local expected recorded
  expected="$( { echo "a raw $(recorded_block p4-unet-sup | awk '$1 == "all" { print $9 }')"
                 recorded_block q1-candidate | levels_all | sed 's/^/b /'
                 for block in "${blocks[@]:2}"; do recorded_block "$block" | levels_all | sed "s/^/${block#q13-} /"; done; } | awk '
    { v[$1 "," $2] = $3 }
    END {
      split("avg2 avg4 avg8 avg16", L, " "); cm = 0; bm = 0; low = 1
      for (i = 1; i <= 4; i++) {
        c = v["cond-2026," L[i]]; b = v["b," L[i]]; cm += c / 4; bm += b / 4
        if (c < b - 0.2 - 1e-9) low = 0
      }
      craw = v["cond-2026,raw"]
      seeds = (v["cond-2026,raw"] + v["cond-2027,raw"] + v["cond-2028,raw"]) / 3 - (v["b,raw"] + v["plain-2027,raw"] + v["plain-2028,raw"]) / 3
      met = craw >= v["a,raw"] - 0.1 - 1e-9 && cm >= bm - 0.1 - 1e-9 && low && seeds >= 0.2 - 1e-9
      verdict = met ? "adopted" : (craw >= v["b,raw"] + 0.2 - 1e-9 && craw < v["a,raw"] - 0.1 - 1e-9 ? "improvement-recorded" : "not-adopted")
      printf "%s raw %+.2f vs A, %+.2f vs B; lower levels %+.2f vs B; seed-mean raw gain over plain %+.2f\n", verdict, craw - v["a,raw"], craw - v["b,raw"], cm - bm, seeds
    }')"
  recorded="$(sed -n 's/.*<!-- q13-verdict: \([a-z-]*\) -->.*/\1/p' docs/RESULTS.md)"
  [[ "${expected%% *}" == "$recorded" ]] || { echo ">> Q13's rule gives '${expected%% *}' ($expected), but RESULTS.md records '$recorded'"; return 1; }
  echo ">> Q13: $expected; recorded verdict agrees"
  # The shipped default follows the verdict: conditioning is opt-in unless Q13 was adopted.
  local default_condition
  default_condition="$(dotnet "$CLI_DLL" info --default-condition supervised)" || return 1
  [[ ( "$recorded" == adopted && "$default_condition" == noise ) || ( "$recorded" != adopted && "$default_condition" == none ) ]] \
    || { echo ">> supervised training's default --condition is '$default_condition', but Q13 was '$recorded'"; return 1; }
  local seed name
  for name in cond_s2026 cond_s2027 cond_s2028 plain_s2027 plain_s2028; do
    [[ -f runs/q13/$name.bin ]] || { echo "verdict checked on the recorded results; reproduction skipped (needs FMD data and runs/q13 weights)"; return 77; }
  done
  [[ -f "$FMD/test_mix/.complete" ]] || { echo "verdict checked on the recorded results; reproduction skipped (needs FMD data)"; return 77; }
  for name in cond_s2026 cond_s2027 cond_s2028 plain_s2027 plain_s2028; do
    block="q13-${name/_s/-}"
    reproduces "$block" fmd-eval --weights runs/q13/$name.bin --root "$FMD" --levels raw,avg2,avg4,avg8,avg16 || return 1
  done
}

gate_30() {   # ext-data (field validation: the public paired datasets of tools/ext_manifest.json)
  bash -n tools/fetch_ext.sh || return 1
  local names=(deepbacs-mreb deepbacs-nucleoid deepbacs-bsubtilis zerocost-care2d) out present
  python3 -I tools/ext_data.py check >/dev/null || { python3 -I tools/ext_data.py check; return 1; }
  python3 -I -c '
import json, re, sys
m = {d["name"]: d for d in json.load(open("tools/ext_manifest.json"))["datasets"]}
bad = [n for n in sys.argv[1:] if n not in m or not m[n]["files"]
       or not all(re.fullmatch("[0-9a-f]{64}", f["sha256"] or "") for f in m[n]["files"])]
sys.exit(f">> not fully pinned (record, file, size, MD5 and SHA-256): {bad}" if bad else 0)' "${names[@]}" || return 1
  test_gate 30-ext-data || return 1
  out="$(python3 -I tools/ext_data.py verify-local "${names[@]}")" || { echo "$out"; return 1; }
  present="$(sed -n 's/^present \([0-9]*\) missing.*/\1/p' <<<"$out")"
  [[ "$present" -gt 0 ]] || { echo "pins and unit tests OK; data check skipped (run tools/fetch_ext.sh)"; return 77; }
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  dotnet "$CLI_DLL" ext-check --root "$EXT" || return 1
  [[ "$present" -eq ${#names[@]} ]] || { echo "present datasets verified; $((${#names[@]} - present)) not downloaded"; return 77; }
}

gate_31() {   # q18-ext-bench (quality pass Q18, pre-registered in PATHWAY.md, commit be5228b, before any of its code)
  test_gate 31-q18-ext-bench || return 1
  # Rule: averaged over the three datasets, DORA supervised >= CAREamics CARE - 0.5 dB and DORA Noise2Void >= CAREamics
  # Noise2Void - 0.5 dB (mean test PSNR after CARE's normalization): competitive. Otherwise: not-competitive.
  local d m datasets=(mreb nucleoid care2d) expected recorded
  for d in "${datasets[@]}"; do for m in dora-n2v dora-sup careamics-n2v careamics-care; do
    [[ -n "$(recorded_block "q18-$m-$d")" ]] || { echo ">> docs/RESULTS.md needs the q18-$m-$d block"; return 1; }
  done; done
  expected="$( for d in "${datasets[@]}"; do for m in dora-n2v dora-sup careamics-n2v careamics-care; do
                 recorded_block "q18-$m-$d" | awk -v k="$m" '$1 == "mean" { print k, $8 }'; done; done | awk '
    { sum[$1] += $2 / 3 }
    END {
      n2v = sum["dora-n2v"] - sum["careamics-n2v"]; sup = sum["dora-sup"] - sum["careamics-care"]
      printf "%s Noise2Void %+.2f dB, supervised %+.2f dB vs CAREamics (mean over 3 datasets)\n", \
        (n2v >= -0.5 - 1e-9 && sup >= -0.5 - 1e-9) ? "competitive" : "not-competitive", n2v, sup
    }')"
  recorded="$(sed -n 's/.*<!-- q18-verdict: \([a-z-]*\) -->.*/\1/p' docs/RESULTS.md)"
  [[ "${expected%% *}" == "$recorded" ]] || { echo ">> Q18's rule gives '${expected%% *}' ($expected), but RESULTS.md records '$recorded'"; return 1; }
  echo ">> Q18: $expected; recorded verdict agrees"
  local -A full=([mreb]=deepbacs-mreb [nucleoid]=deepbacs-nucleoid [care2d]=zerocost-care2d)
  for d in "${datasets[@]}"; do
    [[ -f "$EXT/${full[$d]}/.complete" && -f runs/q18/dora_sup_${full[$d]}.bin && -f runs/q18/careamics_care/${full[$d]}/timing.json ]] \
      || { echo "verdict checked on the recorded results; reproduction skipped (needs data/ext and runs/q18)"; return 77; }
  done
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  for d in "${datasets[@]}"; do
    local name="${full[$d]}"
    reproduces "q18-dora-n2v-$d" ext-eval --dataset "$name" --root "$EXT" --weights "runs/q18/dora_n2v_$name.bin" || return 1
    reproduces "q18-dora-sup-$d" ext-eval --dataset "$name" --root "$EXT" --weights "runs/q18/dora_sup_$name.bin" || return 1
    reproduces "q18-careamics-n2v-$d" ext-eval --dataset "$name" --root "$EXT" --predictions "runs/q18/careamics_n2v/$name" \
      --label "CAREamics 0.3.5 Noise2Void, default 2D config, 30 x 50 steps x batch 16, CPU" || return 1
    reproduces "q18-careamics-care-$d" ext-eval --dataset "$name" --root "$EXT" --predictions "runs/q18/careamics_care/$name" \
      --label "CAREamics 0.3.5 CARE, default 2D config, 60 x 50 steps x batch 16, CPU" || return 1
  done
}

gate_32() {   # quant-fidelity
  test_gate 32-quant-fidelity || return 1
  local n count=0 skipped=0
  count="$(grep -c '^<!-- fidelity-' docs/RESULTS.md)"
  [[ "$count" -eq 18 ]] || { echo ">> docs/RESULTS.md should hold 18 fidelity blocks, found $count"; return 1; }
  # The summary table: every row names its block (<!-- row: BLOCK [noisy] -->), and its four numbers must be that block's.
  # Until this check, nothing read the table, and its model rows held the blocks' provenance text instead of numbers.
  local line tag kind want have rows=0
  while IFS= read -r line; do
    tag="$(sed -n 's/.*<!-- row: \(fidelity-[a-z0-9-]*\)\( noisy\)\{0,1\} -->.*/\1/p' <<< "$line")"
    [[ -n "$tag" ]] || continue
    kind=method; [[ "$line" == *" noisy -->"* ]] && kind=noisy
    want="$(recorded_block "$tag" | awk -v k="$kind" '$1 == k { print $2 " / " $3 " / " $4 " / " $5 }')"
    have="$(awk -F'|' '{ print $3 }' <<< "$line" | sed 's/\*//g; s/^ *//; s/ *$//')"
    [[ -n "$want" && "$want" == "$have" ]] || { echo ">> fidelity table row '$tag' ($kind) says '$have'; its block says '$want'"; return 1; }
    rows=$((rows + 1))
  done < docs/RESULTS.md
  [[ $rows -eq 22 ]] || { echo ">> the fidelity table should have 22 rows tied to blocks, found $rows"; return 1; }
  echo ">> the fidelity table's 22 rows match their blocks"
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local -A fmd=([bundled]=godot/models/dora_bio_weights.bin [sup-dilated]=runs/p3/sup_plain.bin [sup-unet]=runs/p4/unet_sup.bin
                [sup-unet-levels]=runs/q1/unet_levels60.bin [n2v-dilated]=runs/p3/n2v_plain.bin [n2v-unet]=runs/p4/unet_n2v.bin)
  for n in bundled sup-dilated sup-unet sup-unet-levels n2v-dilated n2v-unet; do
    if [[ -f "$FMD/test_mix/.complete" && -f "${fmd[$n]}" ]]; then
      reproduces "fidelity-fmd-$n" fidelity --fmd "$FMD" --weights "${fmd[$n]}" || return 1
    else skipped=$((skipped + 1)); fi
  done
  local d
  for d in deepbacs-mreb deepbacs-nucleoid zerocost-care2d; do
    if [[ -f "$EXT/$d/.complete" && -f "runs/q18/dora_sup_$d.bin" && -f "runs/q18/careamics_care/$d/timing.json" ]]; then
      reproduces "fidelity-$d-dora-n2v" fidelity --dataset "$d" --root "$EXT" --weights "runs/q18/dora_n2v_$d.bin" || return 1
      reproduces "fidelity-$d-dora-sup" fidelity --dataset "$d" --root "$EXT" --weights "runs/q18/dora_sup_$d.bin" || return 1
      reproduces "fidelity-$d-careamics-n2v" fidelity --dataset "$d" --root "$EXT" --predictions "runs/q18/careamics_n2v/$d" \
        --label "CAREamics 0.3.5 Noise2Void, default 2D config, 30 x 50 steps x batch 16, CPU" || return 1
      reproduces "fidelity-$d-careamics-care" fidelity --dataset "$d" --root "$EXT" --predictions "runs/q18/careamics_care/$d" \
        --label "CAREamics 0.3.5 CARE, default 2D config, 60 x 50 steps x batch 16, CPU" || return 1
    else skipped=$((skipped + 4)); fi
  done
  [[ $skipped -eq 0 ]] || { echo "unit tests passed; $skipped of 18 fidelity blocks not re-run (their data or weights are missing)"; return 77; }
}

gate_33() {   # q12-n2v-recipe (quality pass Q12, pre-registered in PATHWAY.md, commit 1a16b2f, before any of its code)
  test_gate 33-q12-n2v-recipe || return 1
  local b
  for b in q12-selection q12-test-mreb q12-test-nucleoid q12-test-care2d q12-fidelity-mreb q12-fmd-guard q18-dora-n2v-mreb \
           q18-dora-n2v-nucleoid q18-dora-n2v-care2d fidelity-deepbacs-mreb-dora-n2v; do
    [[ -n "$(recorded_block "$b")" ]] || { echo ">> docs/RESULTS.md needs the $b block"; return 1; }
  done
  # The selection log must follow the rule from its own numbers: per step, the highest mean validation PSNR among
  # candidates with MreB slope >= 0.85 (else among all), ties within 0.05 dB to the earlier-listed (cheaper) one.
  local check
  check="$(recorded_block q12-selection | awk '
    function decide(   i, best, pass) { best = 0
      for (pass = 1; pass <= 2 && best == 0; pass++) for (i = 1; i <= n; i++)
        if ((pass == 2 || s[i] >= 0.85) && (best == 0 || p[i] > p[best] + 0.05)) best = i
      return name[best] }
    /^step/ { n = 0; next }
    /^chosen network:/ { if ($3 != decide()) bad = bad " step1:" $3 "!=" decide(); next }
    /^chosen masking:/ { w = decide(); if (($3 == "2%") != (w !~ /_m02$/)) bad = bad " step2"; next }
    NF == 3 && $2 ~ /^[0-9.]+$/ { n++; name[n] = $1; p[n] = $2; s[n] = $3 }
    END { print bad == "" ? "ok" : bad }')"
  [[ "$check" == ok ]] || { echo ">> the recorded selection doesn't follow the pre-registered rule:$check"; return 1; }
  # Rule: test mean >= 26.70 and MreB slope >= 0.90 and FMD guard >= 31.48: adopted. Else test mean >= today's default + 0.3,
  # slope not lower than the default's, guard holds: improved. Else not-adopted.
  local expected recorded
  expected="$( { for b in mreb nucleoid care2d; do recorded_block "q12-test-$b" | awk '$1 == "mean" { print "new", $8 }'
                   recorded_block "q18-dora-n2v-$b" | awk '$1 == "mean" { print "old", $8 }'; done
                 recorded_block q12-fidelity-mreb | awk '$1 == "method" { print "slope", $2 }'
                 recorded_block fidelity-deepbacs-mreb-dora-n2v | awk '$1 == "method" { print "oldslope", $2 }'
                 recorded_block q12-fmd-guard | awk '$1 == "all" { print "guard", $9 }'; } | awk '
    $1 == "new" { nm += $2 / 3 } $1 == "old" { om += $2 / 3 } $1 == "slope" { sl = $2 } $1 == "oldslope" { osl = $2 } $1 == "guard" { g = $2 }
    END {
      guard = g >= 31.48 - 1e-9
      v = (nm >= 26.70 - 1e-9 && sl >= 0.90 - 1e-9 && guard) ? "adopted" : ((nm >= om + 0.3 - 1e-9 && sl >= osl - 1e-9 && guard) ? "improved" : "not-adopted")
      printf "%s test mean %.3f (default %.3f), MreB slope %.2f, FMD guard %.2f\n", v, nm, om, sl, g
    }')"
  recorded="$(sed -n 's/.*<!-- q12-verdict: \([a-z-]*\) -->.*/\1/p' docs/RESULTS.md)"
  [[ "${expected%% *}" == "$recorded" ]] || { echo ">> Q12's rule gives '${expected%% *}' ($expected), but RESULTS.md records '$recorded'"; return 1; }
  echo ">> Q12: $expected; recorded verdict agrees"
  local d
  for d in deepbacs-mreb deepbacs-nucleoid zerocost-care2d; do
    [[ -f "$EXT/$d/.complete" && -f "runs/q12/unet16_$d.bin" ]] || { echo "verdict checked; reproduction skipped (needs data/ext and runs/q12)"; return 77; }
  done
  [[ -f "$FMD/test_mix/.complete" && -f runs/q12/fmd_guard.bin ]] || { echo "verdict checked; reproduction skipped (needs data/fmd and runs/q12)"; return 77; }
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local -A short=([deepbacs-mreb]=mreb [deepbacs-nucleoid]=nucleoid [zerocost-care2d]=care2d)
  for d in deepbacs-mreb deepbacs-nucleoid zerocost-care2d; do
    reproduces "q12-test-${short[$d]}" ext-eval --dataset "$d" --root "$EXT" --weights "runs/q12/unet16_$d.bin" || return 1
  done
  reproduces q12-fidelity-mreb fidelity --dataset deepbacs-mreb --root "$EXT" --weights runs/q12/unet16_deepbacs-mreb.bin || return 1
  reproduces q12-fmd-guard fmd-eval --weights runs/q12/fmd_guard.bin --root "$FMD" --levels raw || return 1
}

gate_34() {   # ext-data-2 (benchmark data: manifest, licences, attributions, stack readers)
  bash -n tools/fetch_ext.sh || return 1
  python3 -I tools/ext_data.py check || return 1
  python3 -I tools/ext_data.py attributions --check || return 1
  test_gate 34-ext-data-2 || return 1
  local out present
  out="$(python3 -I tools/ext_data.py verify-local)" || { echo "$out"; return 1; }
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  out="$(dotnet "$CLI_DLL" stack-check --root "$EXT")"; local code=$?
  echo "$out"
  [[ $code -eq 0 ]] || return 1
  present="$(grep -c '^[a-z0-9-]*\(\[[0-9]\]\)\? *[0-9]*/[0-9]* ' <<<"$out")"
  [[ "$present" -gt 0 ]] || { echo "manifest, attributions and readers OK; stack data check skipped (run tools/fetch_ext.sh)"; return 77; }
}

gate_35() {   # q2-n2v-stop (quality pass Q2, pre-registered in PATHWAY.md, commit 74153da, before any of its code)
  test_gate 35-q2-n2v-stop || return 1
  local sel winner chosen expected recorded defaults want
  sel="$(recorded_block q2-selection)"
  [[ -n "$sel" ]] || { echo ">> docs/RESULTS.md needs the q2-selection block"; return 1; }
  # Choice: the highest mean validation PSNR over the four sets; within 0.05 dB of it, C before B before A.
  winner="$(awk '$1 ~ /^[ABC]$/ && NF == 6 { mean[$1] = $2; if (!seen++ || $2 > best) best = $2 }
    END { n = split("C B A", o, " "); for (i = 1; i <= n; i++) if ((o[i] in mean) && mean[o[i]] >= best - 0.05 - 1e-9) { print o[i]; exit } }' <<<"$sel")"
  chosen="$(sed -n 's/^chosen: //p' <<<"$sel")"
  [[ -n "$winner" && "$winner" == "$chosen" ]] || { echo ">> Q2's validation scores choose '$winner', but the log says '$chosen'"; return 1; }
  if [[ "$winner" == A ]]; then
    expected="not-adopted"
  else
    local b net
    for net in unet dilated; do for b in mreb nucleoid care2d fmd; do
      [[ -n "$(recorded_block "q2-test-$net-$b")" ]] || { echo ">> docs/RESULTS.md needs the q2-test-$net-$b block"; return 1; }
    done; done
    [[ -n "$(recorded_block q2-fidelity-unet-mreb)" ]] || { echo ">> docs/RESULTS.md needs the q2-fidelity-unet-mreb block"; return 1; }
    # Rule (from the test blocks themselves): competitive, improved, the rule alone, or not adopted.
    expected="$( { for net in unet dilated; do
                     for b in mreb nucleoid care2d; do recorded_block "q2-test-$net-$b" | awk -v n="$net" '$1 == "mean" { print n, "set", $8 }'; done
                     recorded_block "q2-test-$net-fmd" | awk -v n="$net" '$1 == "all," { print n, "fmd", $10 }'; done   # unrounded
                   recorded_block q2-fidelity-unet-mreb | awk '$1 == "method" { print "unet slope", $2 }'; } | awk '
      $2 == "set" { m[$1] += $3 / 3 } $2 == "fmd" { f[$1] = $3 } $2 == "slope" { s = $3 }
      END {
        v = "not-adopted"
        if (m["unet"] >= 26.70 - 1e-9 && s >= 0.90 - 1e-9 && f["unet"] >= 31.48 - 1e-9) v = "adopted"
        else if (m["unet"] >= 26.58 - 1e-9 && s >= 0.75 - 1e-9 && f["unet"] >= 31.48 - 1e-9) v = "improved"
        else if (m["dilated"] >= 26.18 - 1e-9 && f["dilated"] >= 31.58 - 1e-9) v = "rule-only"
        printf "%s U-Net: public %.3f, MreB slope %.2f, FMD %.4f; dilated: public %.3f, FMD %.4f\n", v, m["unet"], s, f["unet"], m["dilated"], f["dilated"]
      }')"
  fi
  [[ "$(sed -n 's/^verdict: \([a-z-]*\).*/\1/p' <<<"$sel")" == "${expected%% *}" ]] \
    || { echo ">> Q2's rule gives '${expected%% *}', but the selection log's verdict line disagrees"; return 1; }
  recorded="$(sed -n 's/.*<!-- q2-verdict: \([a-z-]*\) -->.*/\1/p' docs/RESULTS.md)"
  [[ "${expected%% *}" == "$recorded" ]] || { echo ">> Q2's rule gives '${expected%% *}' ($expected), but RESULTS.md records '$recorded'"; return 1; }
  echo ">> Q2: winner $winner; $expected; recorded verdict agrees"
  # The shipped `train --mode n2v` defaults must follow the verdict.
  local keep=best; [[ "$winner" == C ]] && keep=last
  case "${expected%% *}" in
    adopted|improved) want="unet select=loss patience=0 keep=$keep" ;;
    rule-only) want="dilated select=loss patience=0 keep=$keep" ;;
    *) want="dilated select=auto patience=6 keep=best" ;;
  esac
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  defaults="$(dotnet "$CLI_DLL" info --default-n2v)"
  [[ "$defaults" == "$want" ]] || { echo ">> train --mode n2v defaults are '$defaults', but the verdict needs '$want'"; return 1; }
  [[ "$winner" != A ]] || { echo ">> nothing was tested (A won on validation); verdict and defaults checked"; return 0; }
  local d
  for d in deepbacs-mreb deepbacs-nucleoid zerocost-care2d; do
    [[ -f "$EXT/$d/.complete" && -f "runs/q2/unet_${winner}_$d.bin" && -f "runs/q2/dilated_${winner}_$d.bin" ]] \
      || { echo "verdict checked; reproduction skipped (needs data/ext and runs/q2)"; return 77; }
  done
  [[ -f "$FMD/test_mix/.complete" && -f "runs/q2/unet_${winner}_fmd.bin" && -f "runs/q2/dilated_${winner}_fmd.bin" ]] \
    || { echo "verdict checked; reproduction skipped (needs data/fmd and runs/q2)"; return 77; }
  local -A short=([deepbacs-mreb]=mreb [deepbacs-nucleoid]=nucleoid [zerocost-care2d]=care2d)
  for net in unet dilated; do
    for d in deepbacs-mreb deepbacs-nucleoid zerocost-care2d; do
      reproduces "q2-test-$net-${short[$d]}" ext-eval --dataset "$d" --root "$EXT" --weights "runs/q2/${net}_${winner}_$d.bin" || return 1
    done
    reproduces "q2-test-$net-fmd" fmd-eval --weights "runs/q2/${net}_${winner}_fmd.bin" --root "$FMD" --levels raw --precise || return 1
  done
  reproduces q2-fidelity-unet-mreb fidelity --dataset deepbacs-mreb --root "$EXT" --weights "runs/q2/unet_${winner}_deepbacs-mreb.bin" || return 1
}

gate_36() {   # roofline-wide (systems S1 + S2: roofline measurement, 512-bit bit-identical kernels)
  test_gate 36-roofline-wide || return 1
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local json="$LOG_DIR/roofline.json"
  dotnet "$CLI_DLL" bench --roofline --json "$json" || return 1
  python3 - "$json" <<'PY' || return 1
import json, sys
r = json.load(open(sys.argv[1]))
p = r["peaks"]
problems = []
if not p["Compute"] or any(c["OneThread"] <= 0 for c in p["Compute"]): problems.append("compute peaks missing or not positive")
if len(p["Bandwidth"]) != 4 or any(b["OneThread"] <= 0 for b in p["Bandwidth"]): problems.append("bandwidth peaks missing")
if len(r["kernels"]) < 11 or any(k["Gflops"] <= 0 or k["Seconds"] <= 0 for k in r["kernels"]): problems.append("kernel figures missing")
s = r["stack"]
share = s["InferSeconds"] / (s["DecodeSeconds"] + s["InferSeconds"] + s["OtherProcessingSeconds"] + s["EncodeWriteSeconds"])
if not 0 < share <= 1: problems.append(f"stack split is inconsistent (inference share {share})")
for m in problems: print(">>", m)
print(f">> roofline: {len(r['kernels'])} kernel shapes, inference {share:.0%} of a stack run")
sys.exit(1 if problems else 0)
PY
}

gate_37() {   # q19-routed (quality pass Q19, pre-registered in PATHWAY.md, commit 02496b1, before any of its code)
  test_gate 37-q19-routed || return 1
  local b
  for b in q19-threshold q19-selection q19-val-fmd-p3 q19-val-fmd-unet q19-test-fmd q19-test-mreb q19-test-nucleoid \
           q19-test-care2d q19-fidelity-mreb; do
    [[ -n "$(recorded_block "$b")" ]] || { echo ">> docs/RESULTS.md needs the $b block"; return 1; }
  done
  # Guard 1: the threshold decision on validation, and the shipped threshold equals it.
  local kept shipped
  kept="$(recorded_block q19-threshold | sed -n 's/^routing threshold: \([0-9.]*\).*/\1/p')"
  shipped="$(sed -n 's/.*public const double CorrelatedThreshold = \([0-9.]*\);.*/\1/p' src/DoraBio.Core/NoiseDiagnostics.cs)"
  awk -v a="$kept" -v b="$shipped" 'BEGIN { exit (a + 0 == b + 0) ? 0 : 1 }' \
    || { echo ">> validation chose a routing threshold of $kept, but NoiseDiagnostics ships $shipped"; return 1; }
  # The correlated network: widefield validation PSNR, the U-Net only if more than 0.05 dB ahead of P3's.
  local p3 unet want chosen
  p3="$(recorded_block q19-val-fmd-p3 | awk '$1 == "WideField" { print $9 }')"
  unet="$(recorded_block q19-val-fmd-unet | awk '$1 == "WideField" { print $9 }')"
  want="$(awk -v p="$p3" -v u="$unet" 'BEGIN { print (u > p + 0.05 + 1e-9) ? "unet" : "p3" }')"
  chosen="$(recorded_block q19-selection | sed -n 's/^chosen correlated network: //p')"
  [[ "$want" == "$chosen" ]] || { echo ">> widefield validation ($p3 vs $unet) chooses '$want', but the log says '$chosen'"; return 1; }
  # The rule, from the test blocks themselves.
  local expected recorded
  expected="$( { recorded_block q19-test-fmd | awk '$1 == "all," { print "fmd all", $10 } $1 ~ /^(Confocal|TwoPhoton|WideField)$/ { print "fmd", $1, $9 }'
                 for b in mreb nucleoid care2d; do recorded_block "q19-test-$b" | awk -v n="$b" '$1 == "mean" { print "set", n, $8 }'; done
                 recorded_block q19-fidelity-mreb | awk '$1 == "method" { print "slope", $2 }'; } | awk '
    $1 == "fmd" { f[$2] = $3 } $1 == "set" { s[$2] = $3; mean += $3 / 3 } $1 == "slope" { slope = $2 }
    END {
      ok = f["all"] >= 33.17 - 1e-9 && f["Confocal"] >= 33.99 - 1e-9 && f["TwoPhoton"] >= 32.36 - 1e-9 && f["WideField"] >= 31.66 - 1e-9
      ok = ok && mean >= 26.70 - 1e-9 && slope >= 0.90 - 1e-9
      ok = ok && s["mreb"] >= 25.73 - 1e-9 && s["nucleoid"] >= 33.61 - 1e-9 && s["care2d"] >= 19.20 - 1e-9
      printf "%s FMD %.4f, public %.3f (CARE 2D %.2f), MreB slope %.2f\n", ok ? "adopted" : "not-adopted", f["all"], mean, s["care2d"], slope
    }')"
  [[ "$(recorded_block q19-selection | sed -n 's/^verdict: //p')" == "${expected%% *}" ]] \
    || { echo ">> Q19's rule gives '${expected%% *}', but the selection log's verdict line disagrees"; return 1; }
  recorded="$(sed -n 's/.*<!-- q19-verdict: \([a-z-]*\) -->.*/\1/p' docs/RESULTS.md)"
  [[ "${expected%% *}" == "$recorded" ]] || { echo ">> Q19's rule gives '${expected%% *}' ($expected), but RESULTS.md records '$recorded'"; return 1; }
  echo ">> Q19: $expected; recorded verdict agrees"
  # Q20 (owner decision, after Q19, disclosed): CARE 2D stays in the tables but loses its floor; Q19's rule re-applied.
  local q20 q20_recorded route want_route
  q20="$( { recorded_block q19-test-fmd | awk '$1 == "all," { print "fmd all", $10 } $1 ~ /^(Confocal|TwoPhoton|WideField)$/ { print "fmd", $1, $9 }'
            for b in mreb nucleoid care2d; do recorded_block "q19-test-$b" | awk -v n="$b" '$1 == "mean" { print "set", n, $8 }'; done
            recorded_block q19-fidelity-mreb | awk '$1 == "method" { print "slope", $2 }'; } | awk '
    $1 == "fmd" { f[$2] = $3 } $1 == "set" { s[$2] = $3; mean += $3 / 3 } $1 == "slope" { slope = $2 }
    END {
      ok = f["all"] >= 33.17 - 1e-9 && f["Confocal"] >= 33.99 - 1e-9 && f["TwoPhoton"] >= 32.36 - 1e-9 && f["WideField"] >= 31.66 - 1e-9
      ok = ok && mean >= 26.70 - 1e-9 && slope >= 0.90 - 1e-9 && s["mreb"] >= 25.73 - 1e-9 && s["nucleoid"] >= 33.61 - 1e-9
      print ok ? "adopted" : "not-adopted"   # CARE 2D: reported in the mean, no floor of its own
    }')"
  q20_recorded="$(sed -n 's/.*<!-- q20-verdict: \([a-z-]*\) -->.*/\1/p' docs/RESULTS.md)"
  [[ "$q20" == "$q20_recorded" ]] || { echo ">> Q19's rule without CARE 2D's floor gives '$q20', but RESULTS.md records Q20 as '$q20_recorded'"; return 1; }
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  route="$(dotnet "$CLI_DLL" info --default-n2v-route)"
  want_route="off"
  [[ "$q20" == adopted ]] && want_route="auto: independent → unet16 select=loss patience=0 keep=last; correlated → dilated24 struct=diamond-2 select=auto patience=6 keep=best"
  [[ "$route" == "$want_route" ]] || { echo ">> Q20 is '$q20', so train --mode n2v should route '$want_route', not '$route'"; return 1; }
  echo ">> Q20: $q20; train --mode n2v routes: ${route%%:*}"
  # The routed default runs end to end from the CLI (a synthetic set: one kind of noise, one network).
  local t="$LOG_DIR/routed"
  dotnet "$CLI_DLL" synth --out "$t/data" --count 3 --size 96 --seed 7 >/dev/null || return 1
  dotnet "$CLI_DLL" train --data "$t/data" --out "$t/w.bin" --mode n2v --epochs 1 --steps 2 --batch 2 --patch 32 >/dev/null || return 1
  if [[ "$q20" == adopted ]]; then
    dotnet "$CLI_DLL" info --weights "$t/w.bin" | grep -q "routed (Q20)" || { echo ">> train --mode n2v didn't train the routed recipe"; return 1; }
  fi
  local d
  for d in deepbacs-mreb deepbacs-nucleoid zerocost-care2d; do
    [[ -f "$EXT/$d/.complete" ]] || { echo "verdict checked; reproduction skipped (needs data/ext)"; return 77; }
  done
  for b in runs/p3/n2v_corr.bin runs/q19/fmd_unet_indep.bin runs/q19/fmd_unet_corr.bin runs/q19/deepbacs-mreb_independent.bin \
           runs/q19/deepbacs-nucleoid_independent.bin runs/q19/zerocost-care2d_correlated.bin "$FMD/test_mix/.complete"; do
    [[ -f "$b" ]] || { echo "verdict checked; reproduction skipped (needs data/fmd, runs/p3 and runs/q19)"; return 77; }
  done
  reproduces q19-threshold fmd-diagnose --root "$FMD" --levels raw --validation-seed 2026 --choose-threshold || return 1
  reproduces q19-val-fmd-p3 fmd-eval --weights runs/q19/fmd_unet_indep.bin --weights-correlated runs/p3/n2v_corr.bin \
    --root "$FMD" --levels raw --validation-seed 2026 || return 1
  reproduces q19-val-fmd-unet fmd-eval --weights runs/q19/fmd_unet_indep.bin --weights-correlated runs/q19/fmd_unet_corr.bin \
    --root "$FMD" --levels raw --validation-seed 2026 || return 1
  reproduces q19-test-fmd fmd-eval --weights runs/q19/fmd_unet_indep.bin --weights-correlated runs/p3/n2v_corr.bin \
    --root "$FMD" --levels raw --precise || return 1
  reproduces q19-test-mreb ext-eval --dataset deepbacs-mreb --root "$EXT" --weights runs/q19/deepbacs-mreb_independent.bin || return 1
  reproduces q19-test-nucleoid ext-eval --dataset deepbacs-nucleoid --root "$EXT" --weights runs/q19/deepbacs-nucleoid_independent.bin || return 1
  reproduces q19-test-care2d ext-eval --dataset zerocost-care2d --root "$EXT" --weights runs/q19/zerocost-care2d_correlated.bin || return 1
  reproduces q19-fidelity-mreb fidelity --dataset deepbacs-mreb --root "$EXT" --weights runs/q19/deepbacs-mreb_independent.bin || return 1
}

gate_21() {   # arch-eval
  test_gate 21-arch-eval || return 1
  # The rule was set before measuring (PATHWAY.md, P4): the U-Net becomes the default only if, at the same training
  # steps, it beats the dilated CNN on all-48 test_mix PSNR (raw) for supervised AND Noise2Void training, and is at
  # most 3x slower on a 512x512 frame. The recorded blocks hold the four scores; the default must follow the rule.
  local dncnn_sup unet_sup dncnn_n2v unet_n2v
  dncnn_sup="$(recorded_block p4-dncnn-sup | awk '$1 == "all" { print $9 }')"
  unet_sup="$(recorded_block p4-unet-sup | awk '$1 == "all" { print $9 }')"
  dncnn_n2v="$(recorded_block p4-dncnn-n2v | awk '$1 == "all" { print $9 }')"
  unet_n2v="$(recorded_block p4-unet-n2v | awk '$1 == "all" { print $9 }')"
  [[ -n "$dncnn_sup" && -n "$unet_sup" && -n "$dncnn_n2v" && -n "$unet_n2v" ]] \
    || { echo ">> docs/RESULTS.md needs p4-dncnn-sup, p4-unet-sup, p4-dncnn-n2v and p4-unet-n2v fmd-eval blocks"; return 1; }
  local slowdown; slowdown="$(sed -n 's/.*<!-- p4-slowdown: \([0-9.]*\) -->.*/\1/p' docs/RESULTS.md)"
  [[ -n "$slowdown" ]] || { echo ">> docs/RESULTS.md needs a <!-- p4-slowdown: X --> marker (U-Net / dilated CNN time, 512x512)"; return 1; }
  local want=dilated
  awk -v a="$unet_sup" -v b="$dncnn_sup" -v c="$unet_n2v" -v d="$dncnn_n2v" -v s="$slowdown" \
    'BEGIN { exit !(a > b && c > d && s <= 3) }' && want=unet
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local have; have="$(dotnet "$CLI_DLL" info --default-arch)"
  [[ "$have" == "$want" ]] || { echo ">> the rule says the default should be $want, but NetConfig.Default is $have"; return 1; }
  echo ">> supervised: U-Net $unet_sup vs dilated $dncnn_sup dB; Noise2Void: U-Net $unet_n2v vs dilated $dncnn_n2v dB; slowdown ${slowdown}x: default $want"
  local w=runs/p4 d=runs/p3
  [[ -f "$FMD/test_mix/.complete" && -f $d/sup_plain.bin && -f $d/n2v_plain.bin && -f $w/unet_sup.bin && -f $w/unet_n2v.bin ]] \
    || { echo "rule checked on the recorded results; reproduction skipped (needs FMD data and the weights from tools/experiments)"; return 77; }
  reproduces p4-dncnn-sup fmd-eval --weights $d/sup_plain.bin --root "$FMD" --levels raw || return 1
  reproduces p4-unet-sup fmd-eval --weights $w/unet_sup.bin --root "$FMD" --levels raw || return 1
  reproduces p4-dncnn-n2v fmd-eval --weights $d/n2v_plain.bin --root "$FMD" --levels raw || return 1
  reproduces p4-unet-n2v fmd-eval --weights $w/unet_n2v.bin --root "$FMD" --levels raw || return 1
}

gate_38() {   # scoreboard (brick 38, pre-registered in PATHWAY.md, commit f91afa8, before any of its code)
  test_gate 38-scoreboard || return 1
  local b
  for b in sb-summary sb-reading sb-fmd-dora sb-fmd-n2v sb-fmd-n2v2; do
    [[ -n "$(recorded_block "$b")" ]] || { echo ">> docs/RESULTS.md needs the $b block"; return 1; }
  done
  # The reading, recomputed from the recorded summary with the pre-registered rule.
  local reading
  reading="$(recorded_block sb-summary | awk -f tools/experiments/scoreboard_reading.awk)"
  if [[ "$reading" != "$(recorded_block sb-reading)" ]]; then
    echo ">> the pre-registered reading of the recorded summary differs from the recorded reading:"
    diff <(recorded_block sb-reading) <(echo "$reading") | head -20; return 1
  fi
  # The summary's FMD line holds the FMD blocks' unrounded means (DORA, CAREamics Noise2Void, N2V2).
  local want have
  want="$(for b in dora n2v n2v2; do recorded_block "sb-fmd-$b" | awk '$1 == "all," { print $(NF - 1) }'; done | paste -sd' ')"
  have="$(recorded_block sb-summary | awk '$1 == "set" && $2 == "fmd" { print $5, $6, $7 }')"
  [[ -n "$have" && "$want" == "$have" ]] || { echo ">> the summary's FMD line ($have) is not the FMD blocks' means ($want)"; return 1; }
  # The order of the next bricks follows the reading, in RESULTS.md and in PATHWAY.md.
  local next pass
  next="$(sed -n 's/.*next-brick: \([a-z0-9]*\).*/\1/p' <<< "$reading")"
  pass="$(sed -n 's/.*next-pass: \([a-z0-9-]*\).*/\1/p' <<< "$reading")"
  for f in docs/RESULTS.md PATHWAY.md; do
    [[ "$(sed -n 's/.*<!-- sb-next-brick: \([a-z0-9]*\) -->.*/\1/p' "$f")" == "$next" ]] \
      || { echo ">> the reading puts '$next' next, but $f's <!-- sb-next-brick --> marker disagrees"; return 1; }
  done
  [[ "$(sed -n 's/.*<!-- sb-next-pass: \([a-z0-9-]*\) -->.*/\1/p' docs/RESULTS.md)" == "$pass" ]] \
    || { echo ">> the reading's next pass is '$pass', but RESULTS.md's <!-- sb-next-pass --> marker disagrees"; return 1; }
  echo ">> reading: next brick $next, next pass $pass; RESULTS.md and PATHWAY.md agree"
  # The CLI refuses what it can't do honestly.
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local code=0
  dotnet "$CLI_DLL" stack-export --dataset deepbacs-mreb --root "$LOG_DIR/none" >/dev/null 2>&1 || code=$?
  [[ $code -eq 2 ]] || { echo ">> stack-export on a downloaded set should fail with exit 2, got $code"; return 1; }
  code=0
  dotnet "$CLI_DLL" fmd-eval --weights x.bin --predictions "$LOG_DIR" --root "$LOG_DIR" >/dev/null 2>&1 || code=$?
  [[ $code -eq 2 ]] || { echo ">> fmd-eval with both --weights and --predictions should fail with exit 2, got $code"; return 1; }
  # noise-residual on a time-lapse and its reference (before brick 40): frames sampled, offset applied, borders cropped.
  local s="$LOG_DIR/stackpair" out
  dotnet "$CLI_DLL" synth --out "$s" --count 1 --size 48 --sequence 6 --seed 4 >/dev/null || return 1
  out="$(dotnet "$CLI_DLL" noise-residual --stack "$s/noisy/seq_000.tif" --reference "$s/clean/seq_000.tif" --frames 4 --offset 1,1,0)" || return 1
  grep -q "3 frames sampled evenly, reference offset dt 1, dx 1, dy 0, 3 pairs" <<< "$out" || { echo ">> noise-residual --stack didn't sample and offset as asked:"; echo "$out" | head -3; return 1; }
  out="$(dotnet "$CLI_DLL" noise-residual --stack "$s/noisy/seq_000.tif" --reference "$s/clean/seq_000.tif" --frames 6)" || return 1
  awk '$1 == "all" { exit !($3 > -0.1 && $3 < 0.1 && $4 > -0.1 && $4 < 0.1) }' <<< "$out" \
    || { echo ">> independent synthetic noise against its own truth should correlate near 0:"; echo "$out" | grep "^all"; return 1; }
  # With the data and the runs: every score again, from the saved weights and outputs.
  local r=runs/scoreboard
  for b in "$FMD/test_mix/.complete" "$EXT/deepbacs-mreb/.complete" "$EXT/mdc25-tribolium-2d/.complete" "$EXT/biosr-ccps-2d/.complete" \
           "$r/dora_fmd.bin" "$r/dora_biosr-ccps-2d.bin" "$r/careamics_n2v2/biosr-ccps-2d/timing.json" runs/q18/careamics_n2v/deepbacs-mreb/timing.json; do
    [[ -f "$b" ]] || { echo "reading checked; reproduction skipped (needs data/fmd, data/ext with the derived sets, runs/q18 and runs/scoreboard)"; return 77; }
  done
  dotnet "$CLI_DLL" info --weights "$r/dora_fmd.bin" | grep -q "routed (Q20)" || { echo ">> DORA's FMD row isn't the routed default"; return 1; }
  tools/experiments/scoreboard.sh --rescore "$LOG_DIR/sb" >/dev/null || return 1
  for b in dora n2v n2v2; do
    [[ "$(recorded_block "sb-fmd-$b")" == "$(cat "$LOG_DIR/sb/eval_${b}_fmd.txt")" ]] \
      || { echo ">> RESULTS.md block sb-fmd-$b differs from a fresh evaluation:"; diff <(recorded_block "sb-fmd-$b") "$LOG_DIR/sb/eval_${b}_fmd.txt" | head; return 1; }
  done
  if [[ "$(recorded_block sb-summary)" != "$(cat "$LOG_DIR/sb/summary.txt")" ]]; then
    echo ">> the recorded summary differs from a fresh evaluation of runs/scoreboard:"; diff <(recorded_block sb-summary) "$LOG_DIR/sb/summary.txt" | head -20; return 1
  fi
  echo ">> every score in the recorded summary reproduces from runs/scoreboard"
  # The post-hoc Tribolium diagnostic (after brick 38): real noise correlation per axis, and the unrouted U-Net.
  [[ -f runs/tribolium_diag/unet_unrouted.bin ]] || { echo "scoreboard reproduced; diagnostic reproduction skipped (needs runs/tribolium_diag)"; return 77; }
  reproduces diag-residual-tribolium noise-residual --dataset mdc25-tribolium-2d --root "$EXT" || return 1
  reproduces diag-residual-confocal noise-residual --fmd "$FMD" --only Confocal || return 1
  reproduces diag-residual-twophoton noise-residual --fmd "$FMD" --only TwoPhoton || return 1
  reproduces diag-residual-widefield noise-residual --fmd "$FMD" --only WideField || return 1
  local fresh
  fresh="$(dotnet "$CLI_DLL" ext-eval --dataset mdc25-tribolium-2d --root "$EXT" --weights runs/tribolium_diag/unet_unrouted.bin --precise | grep -E '^(mdc25|method:|mean)')"
  if [[ "$fresh" != "$(recorded_block diag-unet-unrouted)" ]]; then
    echo ">> RESULTS.md block 'diag-unet-unrouted' differs from a fresh run:"; diff <(recorded_block diag-unet-unrouted) <(echo "$fresh") | head; return 1
  fi
  echo ">> the Tribolium diagnostic reproduces"
  # Before brick 40: the DeepCAD-RT pairs' noise against their high-SNR movies.
  local z="$EXT/deepcad-zebrafish-ot/01_ZebrafishOT_GCaMP6s_492x492x6955" n="$EXT/deepcad-neutrophils-02/02_neutrophil_0.465umPerPixel_512x512x5706"
  [[ -f "$EXT/deepcad-zebrafish-ot/.complete" && -f "$EXT/deepcad-neutrophils-02/.complete" ]] \
    || { echo "DeepCAD-RT residual reproduction skipped (needs deepcad-zebrafish-ot and deepcad-neutrophils-02 in data/ext)"; return 77; }
  reproduces diag-residual-zebrafish noise-residual --stack "${z}_lowSNR.tif" --reference "${z}_highSNR.tif" --frames 24 || return 1
  reproduces diag-residual-neutrophils noise-residual --stack "${n}_lowSNR.tif" --reference "${n}_highSNR.tif" --frames 24 || return 1
  echo ">> the DeepCAD-RT residual blocks reproduce"
}

gate_39() {   # temporal (brick 39: Noise2Noise from neighbouring frames, the spatiotemporal blind spot)
  test_gate 39-temporal || return 1
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local t="$LOG_DIR/temporal" code
  dotnet "$CLI_DLL" synth --out "$t/seq" --count 3 --size 48 --sequence 5 --seed 2 >/dev/null || return 1
  # The spatiotemporal blind spot trains (one network, and routed by default) and denoises a stack; info shows its frames.
  dotnet "$CLI_DLL" train --data "$t/seq" --frames 3 --route off --out "$t/st.bin" --epochs 1 --steps 2 --batch 2 --patch 32 >/dev/null || return 1
  dotnet "$CLI_DLL" train --data "$t/seq" --frames 3 --out "$t/routed.bin" --epochs 1 --steps 2 --batch 2 --patch 32 >/dev/null || return 1
  for b in st routed; do
    dotnet "$CLI_DLL" info --weights "$t/$b.bin" | grep -q "3 input frames" || { echo ">> info doesn't report the 3 input frames of $b.bin"; return 1; }
  done
  dotnet "$CLI_DLL" denoise --weights "$t/st.bin" --in "$t/seq/noisy/seq_000.tif" --out "$t/st.tif" >/dev/null || return 1
  dotnet "$CLI_DLL" stack-info --in "$t/st.tif" | grep -q "(5 planes" || { echo ">> the denoised stack doesn't have the input's 5 pages"; return 1; }
  # Noise2Noise from neighbouring frames, single-frame only.
  dotnet "$CLI_DLL" train --data "$t/seq" --mode n2n --out "$t/n2n.bin" --epochs 1 --steps 2 --batch 2 --patch 32 >/dev/null || return 1
  code=0; dotnet "$CLI_DLL" train --data "$t/seq" --mode n2n --frames 3 --out "$t/x.bin" >/dev/null 2>&1 || code=$?
  [[ $code -eq 2 ]] || { echo ">> --mode n2n --frames 3 must be refused (its target would be in the input): exit 2, got $code"; return 1; }
  # A one-frame stack has no neighbour to reflect: refused, never clamped.
  dotnet "$CLI_DLL" synth --out "$t/one" --count 1 --size 48 --sequence 1 --seed 3 >/dev/null || return 1
  code=0; dotnet "$CLI_DLL" denoise --weights "$t/st.bin" --in "$t/one/noisy/seq_000.tif" --out "$t/one.tif" >/dev/null 2>&1 || code=$?
  [[ $code -eq 2 ]] || { echo ">> a 3-frame model on a 1-frame stack must be refused: exit 2, got $code"; return 1; }
  code=0; dotnet "$CLI_DLL" train --data "$t/one" --frames 3 --out "$t/y.bin" --epochs 1 --steps 1 >/dev/null 2>&1 || code=$?
  [[ $code -eq 2 ]] || { echo ">> 3-frame training on a 1-frame stack must be refused: exit 2, got $code"; return 1; }
  echo ">> 3-frame and Noise2Noise training, stack denoising and the refusals work from the CLI"
}

gate_40() {   # timelapse-modes (brick 40, Track A, pre-registered in PATHWAY.md, commit da40edd, before any of its code)
  test_gate 40-timelapse-modes || return 1
  local b
  for b in tl-summary tl-reading; do
    [[ -n "$(recorded_block "$b")" ]] || { echo ">> docs/RESULTS.md needs the $b block"; return 1; }
  done
  # The reading, recomputed from the recorded summary with the pre-registered rule.
  local reading
  reading="$(recorded_block tl-summary | awk -f tools/experiments/timelapse_reading.awk)" || { echo ">> the reading failed: $reading"; return 1; }
  if [[ "$reading" != "$(recorded_block tl-reading)" ]]; then
    echo ">> the pre-registered reading of the recorded summary differs from the recorded reading:"
    diff <(recorded_block tl-reading) <(echo "$reading") | head -20; return 1
  fi
  # The rule's verdict marker follows the reading (A2 = n2n, A3 = frames-3, A4 = skip-centre). The shipped default
  # follows it too, unless RESULTS.md records a veto (the owner's post-hoc decision, with its evidence in <!-- tl-veto -->).
  local adopted rule want
  adopted="$(sed -n 's/^adopted: \([A-Za-z0-9]*\).*/\1/p' <<< "$reading")"
  case "$adopted" in none) rule=none ;; A2) rule=n2n ;; A3) rule=frames-3 ;; A4) rule=skip-centre ;; *) echo ">> unknown verdict '$adopted'"; return 1 ;; esac
  [[ "$(sed -n 's/.*<!-- tl-adopted: \([a-z0-9-]*\) -->.*/\1/p' docs/RESULTS.md)" == "$rule" ]] \
    || { echo ">> the reading adopts '$rule', but RESULTS.md's <!-- tl-adopted --> marker disagrees"; return 1; }
  want="$(sed -n 's/.*<!-- tl-default: \([a-z0-9-]*\) -->.*/\1/p' docs/RESULTS.md)"
  [[ -n "$want" ]] || { echo ">> RESULTS.md needs a <!-- tl-default: ... --> marker (the shipped time-lapse default)"; return 1; }
  if [[ "$want" != "$rule" ]]; then
    recorded_block tl-veto | grep -q "^shipped default: $want " \
      || { echo ">> the shipped default '$want' differs from the rule's '$rule' without a <!-- tl-veto --> block saying so"; return 1; }
  fi
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  [[ "$(dotnet "$CLI_DLL" info --default-timelapse)" == "$want" ]] \
    || { echo ">> train's default time-lapse mode is '$(dotnet "$CLI_DLL" info --default-timelapse)', RESULTS.md records '$want'"; return 1; }
  echo ">> reading: the rule adopts $rule; shipped default $want; RESULTS.md and the CLI agree"
  # Skip-centre from the CLI: trains on a frame range with a validation range, reports itself, denoises a stack.
  local t="$LOG_DIR/timelapse" code
  dotnet "$CLI_DLL" synth --out "$t/seq" --count 1 --size 48 --sequence 12 --seed 5 >/dev/null || return 1
  local stack="$t/seq/noisy/seq_000.tif"
  dotnet "$CLI_DLL" train --data "$stack" --mode skip-centre --frame-range 0-6 --validation-range 8-11 --out "$t/sc.bin" \
    --epochs 1 --steps 2 --batch 2 --patch 32 >/dev/null || return 1
  dotnet "$CLI_DLL" info --weights "$t/sc.bin" | grep -q "skip-centre" || { echo ">> info doesn't report the skip-centre network"; return 1; }
  dotnet "$CLI_DLL" denoise --weights "$t/sc.bin" --in "$stack" --out "$t/sc.tif" >/dev/null || return 1
  dotnet "$CLI_DLL" stack-info --in "$t/sc.tif" | grep -q "(12 planes" || { echo ">> the denoised stack doesn't have the input's 12 pages"; return 1; }
  dotnet "$CLI_DLL" seq-eval --stack "$stack" --reference "$t/seq/clean/seq_000.tif" --frames 8-11 --weights "$t/sc.bin" \
    | grep -q "^method " || { echo ">> seq-eval didn't score the model"; return 1; }
  # And the refusals: frame t in the input, validation frames trained on, a time-lapse default the verdict didn't give.
  code=0; dotnet "$CLI_DLL" train --data "$stack" --mode skip-centre --frames 3 --out "$t/x.bin" >/dev/null 2>&1 || code=$?
  [[ $code -eq 2 ]] || { echo ">> --mode skip-centre --frames 3 must be refused: exit 2, got $code"; return 1; }
  code=0; dotnet "$CLI_DLL" train --data "$stack" --mode n2n --frame-range 0-6 --validation-range 6-9 --out "$t/x.bin" >/dev/null 2>&1 || code=$?
  [[ $code -eq 2 ]] || { echo ">> a validation range overlapping the training frames must be refused: exit 2, got $code"; return 1; }
  dotnet "$CLI_DLL" synth --out "$t/one" --count 1 --size 48 --sequence 1 --seed 3 >/dev/null || return 1
  code=0; dotnet "$CLI_DLL" denoise --weights "$t/sc.bin" --in "$t/one/noisy/seq_000.tif" --out "$t/one.tif" >/dev/null 2>&1 || code=$?
  [[ $code -eq 2 ]] || { echo ">> a skip-centre model on a 1-frame stack must be refused: exit 2, got $code"; return 1; }
  code=0; dotnet "$CLI_DLL" train --data "$stack" --out "$t/default.bin" --epochs 1 --steps 1 --batch 2 --patch 32 >/dev/null 2>&1 || code=$?
  if [[ "$want" == none ]]; then
    [[ $code -eq 2 ]] || { echo ">> with no adopted mode, a stack without --mode must be refused: exit 2, got $code"; return 1; }
  else
    [[ $code -eq 0 ]] || { echo ">> a stack without --mode should train the adopted mode ($want): exit $code"; return 1; }
  fi
  echo ">> skip-centre training, validation ranges, stack denoising, seq-eval and the refusals work from the CLI"
  # With the data and the runs: the recorded spot check (the first 5 test frames of every run) and the post-hoc
  # readouts reproduce.
  local z="$EXT/deepcad-zebrafish-ot/01_ZebrafishOT_GCaMP6s_492x492x6955" n="$EXT/deepcad-neutrophils-02/02_neutrophil_0.465umPerPixel_512x512x5706"
  [[ -f "${z}_lowSNR.tif" && -f "${n}_lowSNR.tif" && -f runs/timelapse/neutrophils_A4.bin ]] \
    || { echo "reading checked; reproduction skipped (needs deepcad-zebrafish-ot, deepcad-neutrophils-02 and runs/timelapse)"; return 77; }
  local fresh="" movie arm low
  for movie in zebrafish neutrophils; do
    low="$z"; [[ "$movie" == neutrophils ]] && low="$n"
    for arm in A1 A2 A3 A4; do
      fresh+="$movie $arm"$'\n'
      fresh+="$(dotnet "$CLI_DLL" seq-eval --stack "${low}_lowSNR.tif" --reference "${low}_highSNR.tif" --frames 1370-1374 \
        --weights "runs/timelapse/${movie}_$arm.bin" --label "$movie $arm" | sed 1d)"$'\n'
    done
  done
  if [[ "${fresh%$'\n'}" != "$(recorded_block tl-spot)" ]]; then
    echo ">> RESULTS.md block 'tl-spot' differs from a fresh run:"; diff <(recorded_block tl-spot) <(echo "${fresh%$'\n'}") | head -20; return 1
  fi
  echo ">> the spot check of every run reproduces"
  local m
  for movie in zebrafish neutrophils; do
    low="$z"; [[ "$movie" == neutrophils ]] && low="$n"
    m="runs/timelapse/$movie"
    reproduces "diag-tl-$movie" seq-diagnose --stack "${low}_lowSNR.tif" --reference "${low}_highSNR.tif" --frames 1370-1669 \
      --weights "${m}_A1.bin,${m}_A2.bin,${m}_A3.bin,${m}_A4.bin" --labels A1,A2,A3,A4 || return 1
  done
}

gate_41() {   # pilot-core (brick 41a: pilot readiness, core and CLI)
  test_gate 41-pilot-core || return 1
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local t="$LOG_DIR/pilot" out code hyper=tests/DoraBio.Core.Tests/Fixtures/imagej_tzc.tif
  # 96 px frames: one stack is one group, so the split is spatial and its validation strip must be 16 rows or more.
  dotnet "$CLI_DLL" synth --out "$t/seq" --count 1 --size 96 --sequence 5 --seed 2 >/dev/null || return 1
  # Folder training reads every plane of a stack (it used to read page 0 only): 5 images from one 5-frame stack.
  out="$(dotnet "$CLI_DLL" train --data "$t/seq/noisy" --mode n2v --route off --out "$t/w.bin" --epochs 1 --steps 1 --batch 2 --patch 32)" || return 1
  grep -q "📚 5 images" <<< "$out" || { echo ">> folder training should see the stack's 5 planes:"; grep "📚" <<< "$out"; return 1; }
  out="$(dotnet "$CLI_DLL" diagnose --in "$t/seq/noisy/seq_000.tif")" || return 1
  grep -q "5 planes of 96×96" <<< "$out" || { echo ">> diagnose should check every plane of a stack:"; echo "$out"; return 1; }
  # A 3-frame model on an unlabelled stack: frames assumed, with the notice; on an ImageJ hyperstack: page for page.
  dotnet "$CLI_DLL" train --data "$t/seq/noisy/seq_000.tif" --frames 3 --route off --out "$t/st.bin" --epochs 1 --steps 1 --batch 2 --patch 32 >/dev/null || return 1
  out="$(dotnet "$CLI_DLL" denoise --weights "$t/st.bin" --in "$t/seq/noisy/seq_000.tif" --out "$t/st.tif")" || return 1
  grep -q "axes unlabelled: planes treated as T" <<< "$out" || { echo ">> no notice for an unlabelled stack:"; echo "$out" | head -3; return 1; }
  dotnet "$CLI_DLL" denoise --weights "$t/st.bin" --in "$hyper" --out "$t/hyper.tif" >/dev/null || return 1
  dotnet "$CLI_DLL" stack-info --in "$t/hyper.tif" | grep -q "(12 planes" || { echo ">> the denoised hyperstack should keep its 12 pages"; return 1; }
  # A declaration that contradicts the file's labels, and a typo'd option, are refused (exit 2) before any work.
  code=0; dotnet "$CLI_DLL" denoise --weights "$t/st.bin" --in "$hyper" --out "$t/x.tif" --axes ZYX >/dev/null 2>&1 || code=$?
  [[ $code -eq 2 ]] || { echo ">> --axes ZYX on a TZC hyperstack must be refused: exit 2, got $code"; return 1; }
  code=0; dotnet "$CLI_DLL" denoise --weights "$t/st.bin" --in "$hyper" --out "$t/x.tif" --axis TYX >/dev/null 2>&1 || code=$?
  [[ $code -eq 2 ]] || { echo ">> a misspelt option (--axis) must be refused: exit 2, got $code"; return 1; }
  dotnet "$CLI_DLL" train --data "$t/seq/noisy" --mode n2v --route off --out "$t/w2.bin" --epochs 1 --steps 1 --batch 2 --patch 32 >/dev/null || return 1
  local h1 h2
  h1="$(dotnet "$CLI_DLL" info --weights "$t/w.bin" | sed -n 's/^content hash *: //p')"
  h2="$(dotnet "$CLI_DLL" info --weights "$t/w2.bin" | sed -n 's/^content hash *: //p')"
  [[ "$h1" =~ ^sha256:[0-9a-f]{64}$ && "$h1" == "$h2" ]] || { echo ">> one seed, one model: content hashes '$h1' and '$h2'"; return 1; }
  # Formats and metadata: an LZW input reads; an OME-XML stack is refused (exit 2) until --axes names its planes; a
  # denoised copy keeps the input's description and pixel size, checked by an independent reader.
  local fx=tests/DoraBio.Core.Tests/Fixtures
  dotnet "$CLI_DLL" denoise --weights "$t/w.bin" --in "$fx/lzw_noise_u16_pred2.tif" --out "$t/lzw.tif" >/dev/null || return 1
  code=0; dotnet "$CLI_DLL" denoise --weights "$t/w.bin" --in "$fx/ome_z4.tif" --out "$t/x.tif" >/dev/null 2>&1 || code=$?
  [[ $code -eq 2 ]] || { echo ">> an OME-XML stack without --axes must be refused: exit 2, got $code"; return 1; }
  dotnet "$CLI_DLL" denoise --weights "$t/w.bin" --in "$fx/ome_z4.tif" --out "$t/ome.tif" --axes ZYX >/dev/null || return 1
  dotnet "$CLI_DLL" stack-info --in "$t/ome.tif" | grep -q "ZYX" || { echo ">> the OME stack's copy should reopen as ZYX"; return 1; }
  dotnet "$CLI_DLL" denoise --weights "$t/w.bin" --in "$fx/imagej_calibrated_t3.tif" --out "$t/cal.tif" --baseline "$t/cal_base.tif" >/dev/null || return 1
  if python3 -I -c "import PIL" 2>/dev/null; then
    python3 -I tools/ci/check_tiff_tags.py "$fx/imagej_calibrated_t3.tif" "$t/cal.tif" || return 1
    python3 -I tools/ci/check_tiff_tags.py "$fx/ome_z4.tif" "$t/ome.tif" '{"shape":[4,4,5],"axes":"ZYX"}' || return 1
  else
    echo "independent-reader metadata check skipped (Pillow not installed; CI installs it); unit tests cover the tags"
  fi
  # denoise --report: one self-contained page (the picture embedded, nothing fetched) that names the model it used.
  dotnet "$CLI_DLL" denoise --weights "$t/w.bin" --in "$fx/imagej_calibrated_t3.tif" --out "$t/rep.tif" --report "$t/report.html" >/dev/null || return 1
  grep -q 'src="data:image/png;base64,' "$t/report.html" || { echo ">> the report should embed its picture"; return 1; }
  ! grep -qE '(src|href)="[^d#]|<script|<link' "$t/report.html" || { echo ">> the report must not fetch anything"; return 1; }
  grep -qF "$h1" "$t/report.html" || { echo ">> the report should name its model's content hash ($h1)"; return 1; }
  echo ">> stacks by their axes, every plane read, the refusals work from the CLI, a model's hash is its content, outputs keep their metadata, and --report writes one self-contained page"
}

gate_42() {   # app (brick 42: the Godot app to pilot level)
  test_gate 42-app || return 1
  local godot="${GODOT:-$(command -v godot || true)}"
  if [[ -z "$godot" || ! -x "$godot" ]]; then
    echo "core tests passed; the app test needs the Godot 4.5 .NET binary: set GODOT=/path/to/Godot_v4.5.x-stable_mono_..."
    [[ "${REQUIRE_GODOT:-0}" == "1" ]] && { echo ">> REQUIRE_GODOT=1: a missing Godot is a failure"; return 1; }
    return 77
  fi
  gate_7 >/dev/null || return 1
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  (cd godot && timeout 300 "$godot" --headless --path . --import >/dev/null 2>&1)
  local out code=0
  out="$(cd godot && timeout 300 "$godot" --headless --path . res://tests/app_test.tscn 2>&1)" || code=$?
  echo "$out"
  [[ $code -eq 0 ]] && grep -q "APP TEST PASSED" <<< "$out" || return 1
  # A GDScript runtime error (a bad format string, a missing node) can leave a passing test: none may be printed.
  ! grep -qE "^(SCRIPT )?ERROR" <<< "$out" || { echo ">> Godot reported errors during the app test"; return 1; }
  local input saved report hash
  input="$(sed -n 's/^APP INPUT: //p' <<< "$out")"
  saved="$(sed -n 's/^APP SAVED: //p' <<< "$out")"
  report="$(sed -n 's/^APP REPORT: //p' <<< "$out")"
  hash="$(sed -n 's/^APP MODEL HASH: //p' <<< "$out")"
  [[ -f "$saved" && -f "$report" ]] || { echo ">> the app's saved result or report is missing ('$saved', '$report')"; return 1; }
  # The saved result is the input's stack, keeping its ImageJ header and pixel size, read by an independent reader.
  dotnet "$CLI_DLL" stack-info --in "$saved" | grep -q "T=6" || { echo ">> the saved result should keep the input's 6 frames"; return 1; }
  if python3 -I -c "import PIL" 2>/dev/null; then
    python3 -I tools/ci/check_tiff_tags.py "$input" "$saved" || return 1
  else
    echo "independent-reader check skipped (Pillow not installed; CI installs it)"
  fi
  # Its report names the saved file and the model that made it.
  grep -qF "$hash" "$report" || { echo ">> the saved report should name the model's content hash ($hash)"; return 1; }
  grep -qF "$(basename "$saved")" "$report" || { echo ">> the saved report should name the saved file"; return 1; }
  # Its Methods paragraph (brick 53) describes the saved copy: its name and SHA-256, the input's, the model that made it.
  local para want
  para="$(methods_paragraph "$report")"
  for want in "Output $(basename "$saved"): SHA-256 $(sha256sum "$saved" | cut -d' ' -f1)." \
              "SHA-256 $(sha256sum "$input" | cut -d' ' -f1)." "content hash $hash" "(6 planes of "; do
    [[ "$para" == *"$want"* ]] || { echo ">> the saved report's Methods paragraph should state '$want': $para"; return 1; }
  done
  echo ">> the app opens a stack a plane at a time, adapts routed, saves beside the input with its report, and asks for axes when it must"
}

gate_43() {   # pair-check (brick 43: a result checked without ground truth, pre-registered in PATHWAY.md, commit f9f148c; the Fiji bridge)
  test_gate 43-pair-check || return 1
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local block; block="$(recorded_block pair-eval-fmd)"
  [[ -n "$block" ]] || { echo ">> docs/RESULTS.md needs the pair-eval-fmd block"; return 1; }
  # The verdict, recomputed from the block's own counts with the pre-registered rules (PATHWAY.md, brick 43).
  local counted inorder big clear clearrev want recorded
  counted="$(sed -n 's/^(a) .* or more: \([0-9]*\); in the true order: \([0-9]*\) .*/\1/p' <<< "$block")"
  inorder="$(sed -n 's/^(a) .* or more: \([0-9]*\); in the true order: \([0-9]*\) .*/\2/p' <<< "$block")"
  big="$(sed -n 's/^(b) .* reversed: \([0-9]*\);.*/\1/p' <<< "$block")"
  clear="$(sed -n 's/^(c) .*): \([0-9]*\); reversed: \([0-9]*\) .*/\1/p' <<< "$block")"
  clearrev="$(sed -n 's/^(c) .*): \([0-9]*\); reversed: \([0-9]*\) .*/\2/p' <<< "$block")"
  [[ -n "$counted" && -n "$inorder" && -n "$big" && -n "$clear" && -n "$clearrev" ]] || { echo ">> the pair-eval-fmd block lacks the (a), (b) or (c) counts"; return 1; }
  want="$(awk -v n="$counted" -v k="$inorder" -v b="$big" -v c="$clear" -v r="$clearrev" \
    'BEGIN { print (n > 0 && k >= 0.98 * n && b == 0 && r <= 0.02 * c) ? "passed" : "failed" }')"
  recorded="$(sed -n 's/^verdict: \([a-z]*\) .*/\1/p' <<< "$block")"
  [[ "$want" == "$recorded" ]] || { echo ">> the counts give '$want', but the block's verdict says '$recorded'"; return 1; }
  # What the verdict commits to (pre-registered): a failed check says so first in every result, with the block's numbers,
  # and the app doesn't offer it.
  local notice; notice="$(sed -n '/public const string ValidationNotice =/,/;$/p' src/DoraBio.Core/PairCheck.cs | tr -d '\n' | sed 's/" *+ *"//g')"
  if [[ "$recorded" == failed ]]; then
    grep -qF "failed its pre-registered test on FMD" <<< "$notice" || { echo ">> the check failed on FMD, but PairCheck.ValidationNotice doesn't say so"; return 1; }
    grep -qF "reversed $((counted - inorder)) of $counted orderings" <<< "$notice" && grep -qF "$big of them by 0.5 dB" <<< "$notice" \
      || { echo ">> PairCheck.ValidationNotice should quote the block: $((counted - inorder)) of $counted reversed, $big by 0.5 dB or more"; return 1; }
    ! grep -rqiE "pair.?check|second capture" godot/scenes godot/scripts \
      || { echo ">> the check failed on FMD, so the app must not offer it (pre-registered)"; return 1; }
  else
    ! grep -qF "failed" <<< "$notice" || { echo ">> the check passed on FMD, but PairCheck.ValidationNotice says it failed"; return 1; }
  fi
  echo ">> recorded FMD verdict: $recorded ($inorder of $counted in order, $big reversed by 0.5 dB or more, $clearrev of $clear clear calls reversed); notice and app agree"
  # pair-check end to end on synthetic captures: still, drifted (warned), far drifted (refused), a stack (refused).
  local work out code; work="$(mktemp -d)"
  dotnet "$CLI_DLL" synth --pair --out "$work/still" --size 128 >/dev/null || return 1
  out="$(dotnet "$CLI_DLL" pair-check --first "$work/still/first.tif" --second "$work/still/second.tif" --weights godot/models/dora_bio_weights.bin)" || return 1
  [[ "$(head -1 <<< "$out")" == NOTE:* ]] || { echo ">> pair-check should print the FMD notice first"; return 1; }
  grep -q "^raw vs DORA: .*DORA clearly lower$" <<< "$out" || { echo ">> pair-check should find DORA clearly better than raw on a synthetic pair"; echo "$out"; return 1; }
  ! grep -q "WARNING" <<< "$out" || { echo ">> a still synthetic pair should raise no warning"; echo "$out"; return 1; }
  [[ "$(grep -c '^caveat: ' <<< "$out")" -eq 2 ]] || { echo ">> pair-check should print both caveats"; return 1; }
  dotnet "$CLI_DLL" synth --pair --out "$work/drift" --size 128 --drift 0.7 >/dev/null || return 1
  dotnet "$CLI_DLL" pair-check --first "$work/drift/first.tif" --second "$work/drift/second.tif" --weights godot/models/dora_bio_weights.bin \
    | grep -q "^WARNING: the second capture is shifted by 0\.[5-9]" || { echo ">> a 0.7 px drift should be warned"; return 1; }
  dotnet "$CLI_DLL" synth --pair --out "$work/far" --size 128 --drift 12 >/dev/null || return 1
  code=0; out="$(dotnet "$CLI_DLL" pair-check --first "$work/far/first.tif" --second "$work/far/second.tif" --weights godot/models/dora_bio_weights.bin 2>&1)" || code=$?
  [[ $code -eq 2 ]] && grep -q "register them first" <<< "$out" || { echo ">> a 12 px drift should be refused (exit 2), got $code: $out"; return 1; }
  code=0; out="$(dotnet "$CLI_DLL" pair-check --first tests/DoraBio.Core.Tests/Fixtures/stack2.tif --second "$work/still/second.tif" --weights godot/models/dora_bio_weights.bin 2>&1)" || code=$?
  [[ $code -eq 2 ]] && grep -q "one plane per file" <<< "$out" || { echo ">> a stack should be refused by pair-check (exit 2), got $code: $out"; return 1; }
  echo ">> pair-check: DORA ranked on a still pair, 0.7 px drift warned, 12 px refused, a stack refused"
  # The Fiji macro through a real ImageJ 1.x (pinned; tools/fetch_imagej.sh), under a virtual display: plain ij.jar
  # can't run menu commands with java.awt.headless (it builds its menus), and a macro error would wait on a dialog, hence
  # the timeout. ImageJ writes a calibrated hyperstack; it must come back with the same dimensions and calibration.
  local jar="${IMAGEJ_JAR:-data/imagej/ij-1.54p.jar}" skipped=0
  if [[ -f "$jar" ]] && command -v java >/dev/null && command -v xvfb-run >/dev/null; then
    mkdir -p "$work/fiji"
    printf '#!/bin/sh\nexec dotnet "%s" "$@"\n' "$PWD/$CLI_DLL" > "$work/fiji/dora-bio" && chmod +x "$work/fiji/dora-bio"
    code=0
    out="$(timeout 300 xvfb-run -a java -jar "$jar" -batch tools/fiji/roundtrip_test.ijm \
      "dir=$work/fiji/ macro=$PWD/tools/fiji/DORA_Denoise.ijm dora=$work/fiji/dora-bio weights=$PWD/godot/models/dora_bio_weights.bin" 2>&1)" || code=$?
    [[ $code -eq 0 ]] || { echo "$out" | tail -20; echo ">> ImageJ exited $code (124: timed out, e.g. on a macro error dialog)"; return 1; }
    local before after
    before="$(sed -n 's/^roundtrip in:  //p' <<< "$out")"; after="$(sed -n 's/^roundtrip out: //p' <<< "$out")"
    [[ "$before" == "96x80 c2 z3 t2 pixel 0.1300 micron"*" depth 0.5000 "*"16-bit" ]] || { echo "$out" | tail -20; echo ">> ImageJ didn't write the test hyperstack ('$before')"; return 1; }
    [[ "${after% *}" == "${before% *}" && "$after" == *" 32-bit" ]] || { echo ">> the macro's result should keep '${before% *}' as 32-bit, got '$after'"; return 1; }
    grep -q "^roundtrip report: hyper_denoised_.*_report.html$" <<< "$out" || { echo ">> the macro's run should leave its report beside the result"; return 1; }
    ! ls "$work/fiji"/dora_in_* >/dev/null 2>&1 || { echo ">> the macro left its temporary input behind"; return 1; }
    # A failure reaches the user with dora-bio's own message (exec() reads only standard output: --errors-to-stdout).
    out="$(timeout 300 xvfb-run -a java -jar "$jar" -batch tools/fiji/DORA_Denoise.ijm \
      "in=$work/fiji/hyper.tif dora=$work/fiji/dora-bio weights=$work/fiji/hyper.tif out=$work/fiji/" 2>&1)" || true
    grep -q "^error: Not a DoraBio weights file" <<< "$out" || { echo "$out" | tail -10; echo ">> a failed run should show dora-bio's error in ImageJ"; return 1; }
    echo ">> Fiji macro: an ImageJ hyperstack ($before) came back as $after with its report; a bad model shows dora-bio's error"
  else
    echo "Fiji round trip skipped: needs $jar (tools/fetch_imagej.sh), java and xvfb-run"
    [[ "${REQUIRE_IMAGEJ:-0}" == "1" ]] && { echo ">> REQUIRE_IMAGEJ=1: a missing ImageJ is a failure"; return 1; }
    skipped=1
  fi
  rm -rf "$work"
  # The recorded block, reproduced from FMD and the pre-registered models.
  local m
  for m in godot/models/dora_bio_weights.bin runs/p3/sup_plain.bin runs/p4/unet_sup.bin runs/p3/n2v_plain.bin runs/q19/fmd_unet_indep.bin runs/p3/n2v_corr.bin; do
    [[ -f "$m" ]] || { echo "verdict checked; reproduction skipped (needs data/fmd and the models in PATHWAY.md's brick 43)"; return 77; }
  done
  [[ -d "$FMD/Confocal_FISH/raw/19" ]] || { echo "verdict checked; reproduction skipped (needs data/fmd)"; return 77; }
  reproduces pair-eval-fmd pair-eval --root "$FMD" --models "bundled=godot/models/dora_bio_weights.bin,sup-dilated=runs/p3/sup_plain.bin,sup-unet=runs/p4/unet_sup.bin,n2v-plain=runs/p3/n2v_plain.bin,n2v-routed=runs/q19/fmd_unet_indep.bin+runs/p3/n2v_corr.bin" --per-pair || return 1
  [[ $skipped -eq 0 ]] || return 77
}

gate_44() {   # pre-pilot (brick 44: pre-pilot safety and credibility, pre-registered in PATHWAY.md, b96339a + 1ac962c)
  test_gate 44-pre-pilot || return 1
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local b level
  for b in b44-threshold b44-harm-raw b44-harm-avg2 b44-harm-avg4 b44-harm-avg8 b44-harm-avg16; do
    [[ -n "$(recorded_block "$b")" ]] || { echo ">> docs/RESULTS.md needs the $b block"; return 1; }
  done
  # Part A, from the blocks themselves: each path's verdict per level (mean change >= -0.1 dB and at most 5 of 48 harmed),
  # the threshold the levels used = the one validation chose, then the warning's bar per failing path (>= 80% of its
  # harmed images warned, and at most 10% of the raw images).
  local tau; tau="$(recorded_block b44-threshold | sed -n 's/^chosen threshold: //p')"
  local summary; summary="$(for level in raw avg2 avg4 avg8 avg16; do recorded_block "b44-harm-$level" | awk -v l="$level" -v tau="$tau" '
    /^clean-input warning/ { if (index($0, "σ < " tau ")") == 0) print "BADTAU", l; split($6, f, "/"); if (l == "raw") print "RAWFIRES", f[1], f[2] }
    /^A[1-4] / { k = 0; for (i = 2; i <= NF; i++) if ($i ~ /^[0-9]+\/[0-9]+$/) { k = i; break }   # the harmed count: names have 2-3 words
      change = $(k - 1) + 0; split($k, h, "/"); verdict = $(k + 1); split($NF, w, "/")
      want = (change >= -0.1 - 1e-9 && h[1] <= int(h[2] * 5 / 48)) ? "yes" : "NO"
      if (want != verdict) print "BADVERDICT", l, $1, verdict, want
      print "PATH", $1, verdict, w[1], w[2] }'; done)"
  ! grep -q "^BAD" <<< "$summary" || { echo ">> part A's recorded verdicts or threshold don't follow the rule:"; grep "^BAD" <<< "$summary"; return 1; }
  local want recorded
  want="$(awk '$1 == "RAWFIRES" { rf = $2; rn = $3 } $1 == "PATH" { if ($3 == "NO") fail[$2] = 1; warned[$2] += $4; harmed[$2] += $5 }
    END { ok = rf <= int(rn * 0.10); for (p in fail) if (harmed[p] == 0 || warned[p] < 0.80 * harmed[p]) ok = 0
          print ok ? "shipped" : "not-shipped" }' <<< "$summary")"
  recorded="$(sed -n 's/.*<!-- b44-warning: \([a-z-]*\) -->.*/\1/p' docs/RESULTS.md)"
  [[ "$want" == "$recorded" ]] || { echo ">> the blocks give the warning '$want', but RESULTS.md records '$recorded'"; return 1; }
  if [[ "$recorded" == not-shipped ]]; then
    ! grep -rqiE "clean-input warning|looks clean" src/DoraBio.Core/Pipeline.cs src/DoraBio.Core/DenoiseReport.cs src/DoraBio.Core/BatchDenoising.cs godot/scripts \
      || { echo ">> the warning failed its test bar, so it must not ship (pre-registered)"; return 1; }
  fi
  echo ">> part A: verdicts follow the rule at every level; the warning is $recorded, as its bar says"
  # Parts B, C and D: each recorded reading from its own numbers.
  local bootstrap exam documented
  bootstrap="$(recorded_block b44-seeds)" documented="$(recorded_block b44-documented)" exam="$(recorded_block b44-exam)"
  for b in b44-seeds b44-documented b44-exam; do
    [[ -n "$(recorded_block "$b")" ]] || { echo ">> docs/RESULTS.md needs the $b block"; return 1; }
  done
  if [[ -n "$bootstrap" ]]; then
    awk '/^set / { set = $2 } /^bootstrap / { s = $0; sub(/.*wider [-+0-9.]* \[/, "", s); sub(/\].*/, "", s); split(s, iv, ", ")
           r = (iv[1] + 0 >= -0.3 - 1e-9) ? "competitive" : (iv[2] + 0 < -0.3) ? "behind" : "unresolved"; want[set] = r }
         /^reading: / { if ($2 != want[set]) { print "set " set ": recorded " $2 ", the interval gives " want[set]; bad = 1 } }
         END { exit bad }' <<< "$bootstrap" || { echo ">> part B's readings don't follow the rule"; return 1; }
    echo ">> part B: every set's reading follows the wider interval"
  fi
  # Part C: a run finished its 100 epochs or was stopped by the 4-hour rule (projected past 4 h, scored at the cutoff); a
  # set with a stopped run isn't read; CARE 2D is reported, not read (Q20); any other set reads competitive when
  # DORA - better documented variant >= -0.3 dB and behind below. All six sets need a reading.
  awk '/^[a-z0-9-]+ +N2V2? +[0-9]+ / { run = $1 " " $2
         if ($3 == 100) { if ($8 != "run" || $NF == "cutoff") { print "run " run ": 100 epochs but marked stopped"; bad = 1 } }
         else { stopped[$1] = 1
                if ($8 + 0 <= 4 || $9 != "h" || $NF != "cutoff") { print "run " run ": stopped at " $3 " epochs without a projection past 4 h scored at cutoff"; bad = 1 } } }
       /^set / { set = $2; sub(/:$/, "", set); gap = "" }
       /^documented .*DORA - N2V2? = / { gap = $(NF - 1) }
       /^reading: / { n++; r = substr($0, 10)
         if (set in stopped) want = (r ~ /^not run as documented \(projected .*\), not read$/) ? r : "not run as documented (...), not read"
         else if (set == "zerocost-care2d") want = "reported, not read (Q20)"
         else if (gap == "") want = "a DORA - better line"
         else want = (gap + 0 >= -0.3 - 1e-9) ? "competitive" : "behind"
         if (r != want) { print "set " set ": recorded \"" r "\", its runs and the rule give \"" want "\""; bad = 1 } }
       END { if (n != 6) { print n " readings, 6 needed"; bad = 1 } exit bad }' <<< "$documented" \
    || { echo ">> part C's readings don't follow its runs and the rule"; return 1; }
  echo ">> part C: every run is complete or stopped by the 4-hour rule, and every set's reading follows the rule"
  if [[ -n "$exam" ]]; then
    # "reading (brick 38's rule): competitive (DORA - N2V = +3.1648 dB)": the verdict is field 5, the gap the next to last.
    awk '/^reading / { gap = $(NF - 1); want = (gap + 0 >= -0.3 - 1e-9) ? "competitive" : "behind"
           if ($5 != want) { print "the exam reads " $5 " but its gap " gap " gives " want; bad = 1 } } END { exit bad }' <<< "$exam" \
      || { echo ">> part D's reading doesn't follow brick 38's rule"; return 1; }
    echo ">> part D: the sealed exam's reading follows brick 38's rule"
  fi
  # With the data and runs: part A's blocks, and the B and D readings from their score files, reproduce exactly.
  local m skipped=0
  for m in godot/models/dora_bio_weights.bin runs/q19/fmd_unet_indep.bin runs/p3/n2v_corr.bin runs/b44/own_avg16.bin; do
    [[ -f "$m" ]] || skipped=1
  done
  if [[ $skipped -eq 0 && -f "$FMD/test_mix/.complete" ]]; then
    local def=runs/q19/fmd_unet_indep.bin+runs/p3/n2v_corr.bin own
    reproduces b44-threshold harm-eval --root "$FMD" --validation-seed 2026 --default "$def" --choose-threshold || return 1
    reproduces b44-harm-raw harm-eval --root "$FMD" --level raw --bundled godot/models/dora_bio_weights.bin --default "$def" --threshold "$tau" || return 1
    for level in avg2 avg4 avg8 avg16; do
      own="runs/b44/own_$level.bin"; [[ -f "runs/b44/own_$level.correlated.bin" ]] && own="$own+runs/b44/own_$level.correlated.bin"
      reproduces "b44-harm-$level" harm-eval --root "$FMD" --level "$level" --bundled godot/models/dora_bio_weights.bin --default "$def" --own "$own" --threshold "$tau" || return 1
    done
  else
    echo "part A reproduction skipped (needs data/fmd, runs/q19, runs/p3 and runs/b44)"
  fi
  if [[ -n "$bootstrap" && -d runs/b44/seeds/scores/s2028 ]]; then
    local fresh; fresh="$(cd runs/b44/seeds && for d in fmd deepbacs-mreb deepbacs-nucleoid zerocost-care2d mdc25-tribolium-2d biosr-ccps-2d; do
      f() { echo "scores/s2026/$1_$2.tsv,scores/s2027/$1_$2.tsv,scores/s2028/$1_$2.tsv"; }
      dotnet "../../../$CLI_DLL" seed-bootstrap --set "$d" --dora "$(f dora "$d")" --n2v "$(f n2v "$d")" --n2v2 "$(f n2v2 "$d")"; done)"
    [[ "$fresh" == "$bootstrap" ]] || { echo ">> part B's recorded block differs from its score files:"; diff <(echo "$bootstrap") <(echo "$fresh") | head; return 1; }
    echo ">> part B's block reproduces from its score files"
    local spread; spread="$(recorded_block b44-seed-spread)"
    if [[ -n "$spread" ]]; then
      [[ "$(python3 -I tools/experiments/b44_seed_spread.py runs/b44/seeds/scores)" == "$spread" ]] \
        || { echo ">> part B's post-hoc seed-spread block differs from its score files"; return 1; }
      echo ">> part B's post-hoc seed-spread block reproduces from its score files"
    fi
  fi
  if [[ -n "$exam" && -f runs/b44/exam/scores_dora.tsv ]]; then
    [[ "$(python3 -I tools/experiments/b44_exam_reading.py runs/b44/exam/scores_dora.tsv runs/b44/exam/scores_n2v.tsv runs/b44/exam/scores_n2v2.tsv)" == "$exam" ]] \
      || { echo ">> part D's recorded block differs from its score files"; return 1; }
    echo ">> part D's block reproduces from its score files"
  fi
  local documented_runs=(runs/b44/documented runs/b44/seeds/scores runs/scoreboard runs/b44/seeds/s2027 runs/b44/seeds/s2028)
  if [[ -f runs/b44/documented/summary.txt && -d runs/b44/seeds/scores/s2028 ]]; then
    [[ "$(python3 -I tools/experiments/b44_documented_reading.py "${documented_runs[@]}")" == "$documented" ]] \
      || { echo ">> part C's recorded block differs from its run files"; return 1; }
    echo ">> part C's block reproduces from its run files"
  else
    skipped=1
  fi
  [[ $skipped -eq 0 ]] || return 77
}

gate_45() {   # posterior-blend (quality pass Q3: the per-pixel posterior blend, pre-registered in PATHWAY.md, 0bb414b)
  test_gate 45-posterior-blend || return 1
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local validation level; validation="$(recorded_block q3-validation)"
  [[ -n "$validation" ]] || { echo ">> docs/RESULTS.md needs the q3-validation block"; return 1; }
  for level in raw avg2 avg4 avg8 avg16; do
    [[ -n "$(recorded_block "q3-test-$level")" ]] || { echo ">> docs/RESULTS.md needs the q3-test-$level block"; return 1; }
  done
  # Validation, from its own lines: each arm's "cells passed" equals its cell line's count (bar 1 yes, bar 2 yes or n/a), the
  # guard excludes an arm that didn't fall at every step or didn't run on every frame, the chosen arm has the most cells
  # (ties: the higher mean PSNR), and tau is the largest of A1-A3's.
  local picked
  picked="$(awk '
    / falls: / && /ran on/ { arm = $2; ran = $0; sub(/.*ran on /, "", ran); split(ran, rr, "/")
      if (($0 ~ /falls: NO/ || rr[1] + 0 != rr[2] + 0) && $0 !~ /EXCLUDED/) bad = bad " guard:" arm
      if ($0 ~ /EXCLUDED/) ex[arm] = 1 }
    /^arm [^:]+: A1 / { arm = $2; sub(/:$/, "", arm); s = $0; sub(/^arm [^:]+: /, "", s); k = split(s, cells, "; "); c = 0
      for (i = 1; i <= k; i++) { m = split(cells[i], f, " "); if (f[m - 1] == "yes" && (f[m] == "yes" || f[m] == "n/a")) c++ }
      count[arm] = c }
    /^arm [^:]+: cells passed / { arm = $2; sub(/:$/, "", arm); split($5, pp, "/"); passed[arm] = pp[1] + 0; mean[arm] = $NF + 0
      if (passed[arm] != count[arm]) bad = bad " count:" arm; order[++n] = arm }
    /^chosen arm: / { recorded = $3 }
    /^trust threshold/ { s = $0; sub(/.*: tau /, "", s); tau = s; sub(/ .*/, "", tau); sub(/^[^(]*\(/, "", s); sub(/\).*$/, "", s)
      k = split(s, pt, ", "); mx = ""; for (i = 1; i <= k; i++) { split(pt[i], q, " "); if (mx == "" || q[2] + 0 > mx + 0) mx = q[2] }
      if (tau + 0 != mx + 0) bad = bad " tau" }
    END { best = ""; for (i = 1; i <= n; i++) { a = order[i]; if (ex[a]) continue
            if (best == "" || passed[a] > passed[best] || (passed[a] == passed[best] && mean[a] > mean[best])) best = a }
          if (best != recorded) bad = bad " choice:" recorded "/" best
          if (bad != "") print "BAD" bad; else print recorded, tau }' <<< "$validation")"
  [[ "$picked" != BAD* && -n "$picked" ]] || { echo ">> Q3's validation block doesn't follow the rule:${picked#BAD}"; return 1; }
  local arm="${picked% *}" tau="${picked#* }"
  echo ">> validation: the guard, the cell counts and the choice follow the rule: $arm, tau $tau"
  # Test, per level: the header names validation's arm and tau; each path's unblended mean and part A's rule equal part A's
  # recorded block for that level; bars 1 and 2 follow from the row and its networks line (values within rounding of a
  # boundary are taken as recorded); the trust map's counts are read against 80% and 10%.
  local summary="" block
  for level in raw avg2 avg4 avg8 avg16; do
    block="$(recorded_block "q3-test-$level")"
    summary+="$(PARTA="$(recorded_block "b44-harm-$level")" awk -v L="$level" -v arm="$arm" -v tau="$tau" '
      BEGIN { n = split(ENVIRON["PARTA"], pl, "\n")
              for (i = 1; i <= n; i++) if (pl[i] ~ /^A[1-4] /) { m = split(pl[i], f, " "); for (j = 2; j <= m; j++) if (f[j] ~ /^[0-9]+\/[0-9]+$/) break
                pa_mean[f[1]] = f[j - 2]; pa_rule[f[1]] = f[j + 1] } }
      function near(v, b) { return (v - b < 0.006 && b - v < 0.006) }
      NR == 1 { if (index($0, "arm " arm ", tau " tau) == 0) print "BAD header " L }
      /^A[1-4] / { p = $1; input = $(NF - 7); unb = $(NF - 6); bl = $(NF - 5); ch = $(NF - 4); split($(NF - 3), h, "/")
        bar1 = $(NF - 2); bar2 = $(NF - 1); rule = $NF
        if (unb != pa_mean[p] || rule != pa_rule[p]) print "BAD parta " L " " p " " unb "/" pa_mean[p] " " rule "/" pa_rule[p]
        want1 = (ch + 0 >= -0.1 && h[1] + 0 <= int(h[2] * 5 / 48)) ? "yes" : "NO"
        if (bar1 != want1 && !near(ch + 0, -0.1)) print "BAD bar1 " L " " p
        if (L != "raw") { want2 = rule == "NO" ? "n/a" : ((bl - unb >= -0.1) ? "yes" : "NO")
          if (bar2 != want2 && !near(bl - unb, -0.1)) print "BAD bar2 " L " " p }
        cur = p; curbar2 = bar2; ok[p] = (bar1 == "yes" && bar2 != "NO"); fails[p] = (rule == "NO"); print "CELL " p " " L " " (ok[p] ? 1 : 0) }
      /^    networks: / && L == "raw" { s = $0; sub(/^    networks: /, "", s); k = split(s, nets, "; "); want2 = (bl - unb >= -0.05) ? "yes" : "NO"
        amb = near(bl - unb, -0.05)
        for (i = 1; i <= k; i++) { split(nets[i], q, " "); d = q[5] - q[3]; if (d < -0.05) want2 = "NO"; if (near(d, -0.05)) amb = 1 }
        if (curbar2 != want2 && !amb) print "BAD bar2 raw " cur }
      /^    trust: raw tiles flagged / { split($NF, t, "/"); if (cur != "A4") print "TRUSTRAW " cur " " (t[1] <= 0.10 * t[2] ? 1 : 0) }
      /^    trust: harmed tiles flagged / { split($NF, t, "/"); if (fails[cur]) print "TRUSTCATCH " cur " " L " " (t[1] >= 0.80 * t[2] ? 1 : 0) }
    ' <<< "$block")"$'\n'
  done
  ! grep -q "^BAD" <<< "$summary" || { echo ">> Q3's test blocks don't follow the rules or part A's blocks:"; grep "^BAD" <<< "$summary" | head; return 1; }
  local verdict trust recorded_verdict recorded_trust
  verdict="$(awk '$1 == "CELL" { seen[$2] = 1; if ($4 == 0) bad[$2] = 1 } END { for (p in seen) if (bad[p]) { print "not-adopted"; exit } print "adopted" }' <<< "$summary")"
  trust="$(awk '$1 ~ /^TRUST/ && $NF == 0 { bad = 1 } END { print bad ? "not-shipped" : "shipped" }' <<< "$summary")"
  recorded_verdict="$(sed -n 's/.*<!-- q3-verdict: \([a-z-]*\) -->.*/\1/p' docs/RESULTS.md)"
  recorded_trust="$(sed -n 's/.*<!-- q3-trust: \([a-z-]*\) -->.*/\1/p' docs/RESULTS.md)"
  [[ "$verdict" == "$recorded_verdict" ]] || { echo ">> the blocks give Q3 '$verdict', RESULTS.md records '$recorded_verdict'"; return 1; }
  [[ "$trust" == "$recorded_trust" ]] || { echo ">> the blocks give the trust map '$trust', RESULTS.md records '$recorded_trust'"; return 1; }
  # The shipped defaults follow the verdicts: nothing of the blend or the trust map in the pipeline, the report or the app
  # unless its bar held.
  if [[ "$verdict" == not-adopted ]]; then
    ! grep -q "PosteriorBlend" src/DoraBio.Core/Pipeline.cs src/DoraBio.Core/BatchDenoising.cs src/DoraBio.Core/DenoiseReport.cs godot/scripts/*.cs \
      || { echo ">> Q3 wasn't adopted, so the blend must not run in the pipeline, the report or the app"; return 1; }
  fi
  if [[ "$trust" == not-shipped ]]; then
    ! grep -qiE "trust map|TileMeans" src/DoraBio.Core/DenoiseReport.cs src/DoraBio.Core/Pipeline.cs godot/scripts/*.cs \
      || { echo ">> the trust map failed its bars, so the report and the app must not show it"; return 1; }
  fi
  echo ">> test: every bar follows its row and part A's blocks; Q3 $verdict, the trust map $trust, and the defaults agree"
  # With the data and part A's models: every block reproduces (validation and the five test levels, about 30 minutes).
  local m skipped=0
  for m in godot/models/dora_bio_weights.bin runs/q19/fmd_unet_indep.bin runs/p3/n2v_corr.bin runs/b44/own_avg2.bin runs/b44/own_avg16.bin; do
    [[ -f "$m" ]] || skipped=1
  done
  if [[ $skipped -eq 0 && -f "$FMD/test_mix/.complete" ]]; then
    local common=(--root "$FMD" --bundled godot/models/dora_bio_weights.bin --default runs/q19/fmd_unet_indep.bin+runs/p3/n2v_corr.bin
                  --own-pattern "runs/b44/own_{level}.bin")
    reproduces q3-validation blend-eval "${common[@]}" --validation-seed 2026 || return 1
    for level in raw avg2 avg4 avg8 avg16; do
      reproduces "q3-test-$level" blend-eval "${common[@]}" --level "$level" --arm "$arm" --tau "$tau" || return 1
    done
    reproduces q3-noise-readout blend-eval "${common[@]}" --validation-seed 2026 --noise-readout || return 1
    echo ">> Q3's validation and test blocks and the post-hoc noise readout reproduce"
  else
    echo "Q3's reproduction skipped (needs data/fmd and part A's models)"
    return 77
  fi
}

gate_46() {   # n2v2-pieces (brick 46: N2V2's pieces, pre-registered in PATHWAY.md, 5f18f10)
  test_gate 46-n2v2-pieces || return 1
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local t="$LOG_DIR/n2v2" code log info first
  dotnet "$CLI_DLL" synth --out "$t/data" --count 4 --size 64 --seed 5 >/dev/null || return 1
  first="$(ls "$t/data/noisy/"*.tif | head -1)"
  # Both options train with routing still on (neither is a recipe option): the independent-noise network is N2V2's U-Net,
  # written as format 6, with the replacement in its provenance, and it denoises.
  log="$(dotnet "$CLI_DLL" train --data "$t/data" --mode n2v --replacement median --n2v2-unet --out "$t/n2v2.bin" \
         --epochs 1 --steps 2 --batch 2 --patch 32 2>&1)" || { echo "$log"; return 1; }
  grep -q "routed Noise2Void" <<<"$log" || { echo ">> --replacement and --n2v2-unet must leave Noise2Void's routing on"; return 1; }
  info="$(dotnet "$CLI_DLL" info --weights "$t/n2v2.bin")" || return 1
  grep -q "no residual (predicts the signal), no top skip" <<<"$info" || { echo ">> info doesn't show N2V2's U-Net:"; echo "$info"; return 1; }
  grep -q "median blind-spot replacement (N2V2)" <<<"$info" || { echo ">> the provenance doesn't name the median replacement"; return 1; }
  [[ "$(od -An -tu2 -j8 -N2 "$t/n2v2.bin" | tr -d ' ')" == 6 ]] || { echo ">> N2V2's U-Net must be written as weights format 6"; return 1; }
  dotnet "$CLI_DLL" denoise --weights "$t/n2v2.bin" --in "$first" --out "$t/n2v2.tif" >/dev/null || return 1
  # Without them, routed training follows the shipped default (gate 52's verdict: N2V2's U-Net, format 6, since brick 52),
  # never median replacement; --unet residual trains the U-Net with its residual and top skip, in format 2 as before.
  local want_format=2
  [[ "$(dotnet "$CLI_DLL" info --default-n2v-pieces | awk '{ print $1 }')" == unet=n2v2 ]] && want_format=6
  dotnet "$CLI_DLL" train --data "$t/data" --mode n2v --out "$t/plain.bin" --epochs 1 --steps 2 --batch 2 --patch 32 >/dev/null || return 1
  [[ "$(od -An -tu2 -j8 -N2 "$t/plain.bin" | tr -d ' ')" == "$want_format" ]] || { echo ">> the default routed U-Net must be weights format $want_format"; return 1; }
  ! dotnet "$CLI_DLL" info --weights "$t/plain.bin" | grep -q "median" || { echo ">> the default picked up median replacement"; return 1; }
  dotnet "$CLI_DLL" train --data "$t/data" --mode n2v --unet residual --out "$t/residual.bin" --epochs 1 --steps 2 --batch 2 --patch 32 >/dev/null || return 1
  [[ "$(od -An -tu2 -j8 -N2 "$t/residual.bin" | tr -d ' ')" == 2 ]] || { echo ">> --unet residual must train the residual U-Net, weights format 2"; return 1; }
  ! dotnet "$CLI_DLL" info --weights "$t/residual.bin" | grep -qE "no residual|no top skip|median" || { echo ">> --unet residual picked up an N2V2 option"; return 1; }
  # Refused: N2V2's U-Net on the dilated network, an unknown replacement, a replacement outside Noise2Void.
  code=0; dotnet "$CLI_DLL" train --data "$t/data" --mode n2v --route off --arch dilated --n2v2-unet --out "$t/x.bin" --epochs 1 --steps 1 >/dev/null 2>&1 || code=$?
  [[ $code -eq 2 ]] || { echo ">> --n2v2-unet on the dilated network must be refused: exit 2, got $code"; return 1; }
  code=0; dotnet "$CLI_DLL" train --data "$t/data" --mode n2v --replacement mean --out "$t/y.bin" --epochs 1 --steps 1 >/dev/null 2>&1 || code=$?
  [[ $code -eq 2 ]] || { echo ">> --replacement mean must be refused: exit 2, got $code"; return 1; }
  code=0; dotnet "$CLI_DLL" train --data "$t/data" --mode supervised --replacement median --out "$t/z.bin" --epochs 1 --steps 1 >/dev/null 2>&1 || code=$?
  [[ $code -eq 2 ]] || { echo ">> --replacement outside Noise2Void must be refused: exit 2, got $code"; return 1; }
  for args in "--unet bogus" "--unet residual --n2v2-unet"; do
    code=0; dotnet "$CLI_DLL" train --data "$t/data" --mode n2v $args --out "$t/u.bin" --epochs 1 --steps 1 >/dev/null 2>&1 || code=$?
    [[ $code -eq 2 ]] || { echo ">> train $args must be refused: exit 2, got $code"; return 1; }
  done
  echo ">> N2V2's U-Net and median replacement train from the CLI with routing on and denoise; the default U-Net is format $want_format; --unet residual gives format 2"
}

gate_47() {   # n2v2-ablation (brick 47: N2V2's pieces against the routed default, pre-registered in PATHWAY.md, 5f18f10)
  test_gate 47-n2v2-ablation || return 1
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local b chosen arm verdict recorded want
  for b in n2v2-routing n2v2-validation n2v2-untrained-residual n2v2-untrained-n2v2; do
    [[ -n "$(recorded_block "$b")" ]] || { echo ">> docs/RESULTS.md needs the $b block"; return 1; }
  done
  # The selection, recomputed from the validation block by the pre-registered rule.
  chosen="$(recorded_block n2v2-validation | awk -f tools/experiments/n2v2_check.awk 2>&1)" \
    || { echo ">> the validation block doesn't follow the rule: $chosen"; return 1; }
  if [[ "$chosen" == B0 ]]; then
    [[ -z "$(recorded_block n2v2-test)" ]] || { echo ">> validation chose B0, so the test splits must not have been used"; return 1; }
    verdict=not-adopted
  else
    [[ -n "$(recorded_block n2v2-test)" ]] || { echo ">> validation chose $chosen: docs/RESULTS.md needs the n2v2-test block"; return 1; }
    read -r arm verdict <<<"$(recorded_block n2v2-test | awk -f tools/experiments/n2v2_test_check.awk 2>&1)" \
      || { echo ">> the test block doesn't follow the bars: $arm $verdict"; return 1; }
    [[ "$arm" == "$chosen" ]] || { echo ">> the test block tests $arm, but validation chose $chosen"; return 1; }
    # B0 is part B's runs: its test means are part B's DORA means (b44-seeds, three decimals).
    local mismatch
    mismatch="$({ recorded_block b44-seeds | sed -n 's/^set \([^:]*\): .*; DORA \([0-9.]*\), .*/part \1 \2/p'
                  recorded_block n2v2-test | awk '$3 == "B0" && NF == 8 { print "b0", $1, $8 }'; } | awk '
      $1 == "part" { p[$2] = $3 } $1 == "b0" { b[$2] = $3 }
      END { for (s in b) { n++; if (!(s in p) || sprintf("%.3f", b[s]) != p[s]) print s }; if (n != 6) print "count" }')"
    [[ -z "$mismatch" ]] || { echo ">> B0's test means differ from part B's on: $mismatch"; return 1; }
  fi
  recorded="$(sed -n 's/.*<!-- n2v2-verdict: \([a-z-]*\) -->.*/\1/p' docs/RESULTS.md)"
  [[ "$verdict" == "$recorded" ]] || { echo ">> the bars give '$verdict', but RESULTS.md records '$recorded'"; return 1; }
  # train --mode n2v's defaults follow the verdict: the chosen arm's pieces if adopted, else the routed default as it was.
  want="unet=residual replacement=neighbour"
  if [[ "$verdict" == adopted ]]; then
    case "$chosen" in
      B1) want="unet=residual replacement=median" ;;
      B2) want="unet=n2v2 replacement=neighbour" ;;
      B3) want="unet=n2v2 replacement=median" ;;
    esac
  fi
  # Brick 52 re-checked B2 at matched precision (pre-registered, 6902b95). When its recorded verdict adopts B2, the U-Net
  # field is N2V2's and gate 52 is the authority on it; brick 47's own verdict and blocks stay as recorded.
  [[ "$(sed -n 's/.*<!-- b2-verdict: \([a-z-]*\) -->.*/\1/p' docs/RESULTS.md)" == adopted ]] && want="unet=n2v2 ${want#* }"
  local pieces; pieces="$(dotnet "$CLI_DLL" info --default-n2v-pieces | awk '{ print $1, $2 }')"   # brick 47's two fields
  [[ "$pieces" == "$want" ]] || { echo ">> brick 47 is '$verdict' ($chosen), so the defaults must be '$want', not '$pieces'"; return 1; }
  echo ">> validation chose $chosen; test: $verdict; defaults: $want"
  # init: the untrained network routed training starts from, N2V2's with --n2v2-unet.
  local t="$LOG_DIR/b47" h1 h2 h3
  mkdir -p "$t"
  h1="$(dotnet "$CLI_DLL" init --out "$t/r.bin" --seed 2026)" && h2="$(dotnet "$CLI_DLL" init --out "$t/r2.bin" --seed 2026)" \
    && h3="$(dotnet "$CLI_DLL" init --out "$t/r3.bin" --seed 2027)" || return 1
  [[ "${h1##* }" == "${h2##* }" && "${h1##* }" != "${h3##* }" ]] || { echo ">> init must give one network per seed"; return 1; }
  dotnet "$CLI_DLL" init --out "$t/n.bin" --seed 2026 --n2v2-unet >/dev/null || return 1
  [[ "$(od -An -tu2 -j8 -N2 "$t/r.bin" | tr -d ' ')" == 2 && "$(od -An -tu2 -j8 -N2 "$t/n.bin" | tr -d ' ')" == 6 ]] \
    || { echo ">> init writes the residual U-Net as format 2 and N2V2's as format 6"; return 1; }
  dotnet "$CLI_DLL" info --weights "$t/n.bin" | grep -q "no residual (predicts the signal), no top skip" \
    || { echo ">> init --n2v2-unet must write N2V2's U-Net"; return 1; }
  # With the data and the runs: every block reproduces, and spot checks rescore to the same bits.
  local need
  for need in "$EXT/deepbacs-mreb/.complete" runs/b47/routing.txt runs/b47/val/s2026/B2_deepbacs-mreb.tsv \
              runs/b47/s2026/B2/dora_deepbacs-mreb.bin runs/b44/seeds/scores/s2028/n2v2_deepbacs-mreb.tsv; do
    [[ -f "$need" ]] || { echo "verdict checked; reproduction skipped (needs data/ext and runs/b47)"; return 77; }
  done
  [[ "$(recorded_block n2v2-routing)" == "$(cat runs/b47/routing.txt)" ]] || { echo ">> n2v2-routing differs from runs/b47/routing.txt"; return 1; }
  [[ "$(recorded_block n2v2-validation)" == "$(python3 -I tools/experiments/n2v2_reading.py runs/b47/val)" ]] \
    || { echo ">> n2v2-validation differs from a fresh reading of runs/b47/val"; return 1; }
  if [[ "$chosen" != B0 ]]; then
    [[ "$(recorded_block n2v2-test)" == "$(python3 -I tools/experiments/n2v2_test_reading.py runs/b47/test "$chosen")" ]] \
      || { echo ">> n2v2-test differs from a fresh reading of runs/b47/test"; return 1; }
    local pb=runs/b44/seeds/scores tt=runs/b47/test
    reproduces n2v2-q28 seed-bootstrap --set deepbacs-mreb \
      --dora "$tt/s2026/${chosen}_deepbacs-mreb.tsv,$tt/s2027/${chosen}_deepbacs-mreb.tsv,$tt/s2028/${chosen}_deepbacs-mreb.tsv" \
      --n2v "$pb/s2026/n2v_deepbacs-mreb.tsv,$pb/s2027/n2v_deepbacs-mreb.tsv,$pb/s2028/n2v_deepbacs-mreb.tsv" \
      --n2v2 "$pb/s2026/n2v2_deepbacs-mreb.tsv,$pb/s2027/n2v2_deepbacs-mreb.tsv,$pb/s2028/n2v2_deepbacs-mreb.tsv" || return 1
    dotnet "$CLI_DLL" ext-eval --dataset deepbacs-mreb --weights runs/b47/s2026/B2/dora_deepbacs-mreb.bin --scores "$t/test.tsv" >/dev/null || return 1
    cmp -s "$t/test.tsv" "$tt/s2026/B2_deepbacs-mreb.tsv" || { echo ">> B2's seed-2026 MreB test scores don't rescore to the same bits"; return 1; }
    [[ "$(dotnet "$CLI_DLL" fidelity --dataset deepbacs-mreb --weights runs/b47/s2026/B2/dora_deepbacs-mreb.bin)" == "$(cat "$tt/s2026/B2_fidelity.txt")" ]] \
      || { echo ">> B2's seed-2026 MreB fidelity doesn't reproduce"; return 1; }
  fi
  dotnet "$CLI_DLL" ext-eval --dataset deepbacs-mreb --split validation --seed 2026 --weights runs/b47/s2026/B2/dora_deepbacs-mreb.bin \
    --scores "$t/val.tsv" >/dev/null || return 1
  cmp -s "$t/val.tsv" runs/b47/val/s2026/B2_deepbacs-mreb.tsv || { echo ">> B2's seed-2026 MreB validation scores don't rescore to the same bits"; return 1; }
  reproduces n2v2-untrained-residual ext-eval --dataset deepbacs-mreb --split validation --seed 2026 --weights "$t/r.bin" --precise || return 1
  reproduces n2v2-untrained-n2v2 ext-eval --dataset deepbacs-mreb --split validation --seed 2026 --weights "$t/n.bin" --precise || return 1
  echo ">> brick 47's blocks reproduce, and B2's spot checks rescore to the same bits"
}

gate_48() {   # ema (brick 48: a bias-corrected weight average, pre-registered in PATHWAY.md, de6c1bf)
  test_gate 48-ema || return 1
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local t="$LOG_DIR/ema" code info verdict want pieces
  dotnet "$CLI_DLL" synth --out "$t/data" --count 4 --size 64 --seed 6 >/dev/null || return 1
  # --ema trains with routing on, and the weights record it.
  dotnet "$CLI_DLL" train --data "$t/data" --mode n2v --ema 0.99 --out "$t/ema.bin" --epochs 2 --steps 2 --batch 2 --patch 32 >/dev/null || return 1
  info="$(dotnet "$CLI_DLL" info --weights "$t/ema.bin")" || return 1
  grep -q "routed (Q20)" <<<"$info" || { echo ">> --ema must leave Noise2Void's routing on"; return 1; }
  grep -q "weight average (EMA) decay 0.99, bias-corrected" <<<"$info" || { echo ">> the provenance doesn't record the average"; return 1; }
  for bad in 1 -0.1 abc; do
    code=0; dotnet "$CLI_DLL" train --data "$t/data" --mode n2v --ema "$bad" --out "$t/x.bin" --epochs 1 --steps 1 >/dev/null 2>&1 || code=$?
    [[ $code -eq 2 ]] || { echo ">> --ema $bad must be refused: exit 2, got $code"; return 1; }
  done
  # train --mode n2v's default follows the recorded verdict; until brick 48 is measured there is none, and the average is off.
  verdict="$(sed -n 's/.*<!-- ema-verdict: \([a-z0-9.-]*\) -->.*/\1/p' docs/RESULTS.md)"
  want="ema=off"
  [[ "$verdict" == adopted-* ]] && want="ema=${verdict#adopted-}"
  pieces="$(dotnet "$CLI_DLL" info --default-n2v-pieces | awk '{ print $3 }')"
  [[ "$pieces" == "$want" ]] || { echo ">> brick 48's verdict is '${verdict:-not recorded}', so the default must be '$want', not '$pieces'"; return 1; }
  echo ">> --ema trains routed and is recorded; the default average: $pieces (verdict: ${verdict:-not yet measured})"
  # The selection, recomputed from the validation block by the pre-registered rule; with E0 chosen, the test splits stay
  # unused and nothing changes.
  [[ -n "$(recorded_block ema-routing)" && -n "$(recorded_block ema-validation)" ]] \
    || { echo ">> docs/RESULTS.md needs the ema-routing and ema-validation blocks"; return 1; }
  local chosen
  chosen="$(recorded_block ema-validation | awk -f tools/experiments/ema_check.awk 2>&1)" \
    || { echo ">> the validation block doesn't follow the rule: $chosen"; return 1; }
  if [[ "$chosen" == E0 ]]; then
    [[ -z "$(recorded_block ema-test)" ]] || { echo ">> validation chose E0, so the test splits must not have been used"; return 1; }
    [[ "$verdict" == not-adopted ]] || { echo ">> validation chose E0, so brick 48 is not adopted, not '$verdict'"; return 1; }
  else
    echo ">> validation chose $chosen, but brick 48's test step was never built (validation chose E0 when it ran)"; return 1
  fi
  echo ">> validation chose $chosen; brick 48: $verdict"
  # With the data and the runs: the blocks reproduce, and E2@0.99's seed-2026 MreB scores and fidelity rescore to the same bits.
  local need
  for need in "$EXT/deepbacs-mreb/.complete" runs/b48/routing.txt runs/b48/val/s2026/E2_0.99_deepbacs-mreb.tsv \
              runs/b48/s2026/E2_0.99/dora_deepbacs-mreb.bin; do
    [[ -f "$need" ]] || { echo "verdict checked; reproduction skipped (needs data/ext and runs/b48)"; return 77; }
  done
  [[ "$(recorded_block ema-routing)" == "$(cat runs/b48/routing.txt)" ]] || { echo ">> ema-routing differs from runs/b48/routing.txt"; return 1; }
  [[ "$(recorded_block ema-validation)" == "$(python3 -I tools/experiments/ema_reading.py runs/b48/val)" ]] \
    || { echo ">> ema-validation differs from a fresh reading of runs/b48/val"; return 1; }
  local w=runs/b48/s2026/E2_0.99/dora_deepbacs-mreb.bin
  dotnet "$CLI_DLL" ext-eval --dataset deepbacs-mreb --split validation --seed 2026 --weights "$w" --scores "$t/val.tsv" >/dev/null || return 1
  cmp -s "$t/val.tsv" runs/b48/val/s2026/E2_0.99_deepbacs-mreb.tsv || { echo ">> E2@0.99's seed-2026 MreB validation scores don't rescore to the same bits"; return 1; }
  [[ "$(dotnet "$CLI_DLL" fidelity --dataset deepbacs-mreb --weights "$w" --split validation --seed 2026)" == "$(cat runs/b48/val/s2026/E2_0.99_fidelity.txt)" ]] \
    || { echo ">> E2@0.99's seed-2026 MreB validation fidelity doesn't reproduce"; return 1; }
  echo ">> brick 48's blocks reproduce, and E2@0.99's spot checks rescore to the same bits"
}

gate_49() {   # naf-blocks (brick 49: NAFNet-style blocks in the U-Net, pre-registered in PATHWAY.md, 0a27f6b)
  test_gate 49-naf-blocks || return 1
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local t="$LOG_DIR/naf" code info first
  dotnet "$CLI_DLL" synth --out "$t/data" --count 4 --size 64 --seed 5 >/dev/null || return 1
  first="$(ls "$t/data/noisy/"*.tif | head -1)"
  # --naf with routing: the independent-noise U-Net gets NAF blocks (format 7) and its own step count; it denoises.
  dotnet "$CLI_DLL" train --data "$t/data" --mode n2v --naf --steps-independent 3 --out "$t/naf.bin" --epochs 1 --steps 2 --batch 2 --patch 32 >/dev/null || return 1
  info="$(dotnet "$CLI_DLL" info --weights "$t/naf.bin")" || return 1
  grep -q "NAF U-Net, depth 2" <<<"$info" || { echo ">> --naf didn't give the independent-noise network NAF blocks:"; echo "$info"; return 1; }
  { grep -q "with NAF blocks" <<<"$info" && grep -q ", 3 steps per epoch" <<<"$info"; } \
    || { echo ">> the provenance doesn't record the NAF blocks and their steps"; return 1; }
  [[ "$(od -An -tu2 -j8 -N2 "$t/naf.bin" | tr -d ' ')" == 7 ]] || { echo ">> a NAF U-Net must be written as weights format 7"; return 1; }
  dotnet "$CLI_DLL" denoise --weights "$t/naf.bin" --in "$first" --out "$t/naf.tif" >/dev/null || return 1
  # The budget tool names the network it timed and reports both timings.
  dotnet "$CLI_DLL" step-time --naf --runs 1 --batch 2 --patch 32 --frame 64 | grep -qE "^NAF U-Net.*: train step [0-9.]+ ms median.*denoise 64x64 [0-9.]+ s median" \
    || { echo ">> step-time --naf doesn't report the NAF U-Net's step and denoise times"; return 1; }
  # Refused: NAF blocks on the dilated network, --steps-independent without routing or below 1.
  code=0; dotnet "$CLI_DLL" train --data "$t/data" --mode n2v --route off --arch dilated --naf --out "$t/x.bin" --epochs 1 --steps 1 >/dev/null 2>&1 || code=$?
  [[ $code -eq 2 ]] || { echo ">> --naf on the dilated network must be refused: exit 2, got $code"; return 1; }
  code=0; dotnet "$CLI_DLL" train --data "$t/data" --mode n2v --route off --arch unet --steps-independent 3 --out "$t/y.bin" --epochs 1 --steps 1 >/dev/null 2>&1 || code=$?
  [[ $code -eq 2 ]] || { echo ">> --steps-independent without routing must be refused: exit 2, got $code"; return 1; }
  code=0; dotnet "$CLI_DLL" train --data "$t/data" --mode n2v --steps-independent 0 --out "$t/z.bin" --epochs 1 --steps 1 >/dev/null 2>&1 || code=$?
  [[ $code -eq 2 ]] || { echo ">> --steps-independent 0 must be refused: exit 2, got $code"; return 1; }
  # The default U-Net keeps its convolutions (brick 50 didn't adopt the blocks; gate 50 checks this against its verdict).
  [[ "$(dotnet "$CLI_DLL" info --default-n2v-pieces | awk '{ print $4 }')" == "blocks=conv" ]] || { echo ">> the default blocks must stay conv (brick 50: not adopted)"; return 1; }
  echo ">> --naf trains routed with its own steps (format 7) and denoises; step-time reports; the misuses exit 2; default blocks conv"
}

gate_50() {   # naf-ablation (brick 50: NAF blocks against the routed default, pre-registered in PATHWAY.md, 0a27f6b)
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local t="$LOG_DIR/naf-ablation" budget want s1 s2 verdict chosen pieces
  mkdir -p "$t"
  budget="$(recorded_block naf-budget)"
  [[ -n "$budget" && -n "$(recorded_block naf-routing)" && -n "$(recorded_block naf-validation)" ]] \
    || { echo ">> docs/RESULTS.md needs the naf-budget, naf-routing and naf-validation blocks"; return 1; }
  # The budget follows its recorded timings: each NAF arm's independent-noise network trains round(50 x t_N0 / t_arm)
  # steps per epoch (at least 1), the structured network 50.
  want="$(awk '$1 ~ /^N[012]$/ { for (i = 2; i < NF; i++) if ($(i - 1) == "train" && $i == "step") t[$1] = $(i + 1) }
    END {
      if (!(("N0" in t) && ("N1" in t) && ("N2" in t))) exit 1
      s1 = int(50 * t["N0"] / t["N1"] + 0.5); s2 = int(50 * t["N0"] / t["N2"] + 0.5)
      print (s1 < 1 ? 1 : s1), (s2 < 1 ? 1 : s2)
    }' <<<"$budget")" || { echo ">> the budget block needs a training-step time for N0, N1 and N2"; return 1; }
  s1="$(sed -n 's/.*N1 \([0-9]*\) (50 x.*/\1/p' <<<"$budget")"
  s2="$(sed -n 's/.*N2 \([0-9]*\) (50 x.*/\1/p' <<<"$budget")"
  [[ "$s1 $s2" == "$want" ]] || { echo ">> the budget gives N1 and N2 '$s1 $s2' steps per epoch, but its timings give '$want'"; return 1; }
  echo ">> budget: N1 $s1 and N2 $s2 steps per epoch, round(50 x t_N0 / t_arm) of the recorded timings"
  # The selection, recomputed from the validation block by the pre-registered rule; with N0 chosen, the test splits stay
  # unused, nothing changes, and the default U-Net keeps its convolutions.
  verdict="$(sed -n 's/.*<!-- naf-verdict: \([a-z0-9-]*\) -->.*/\1/p' docs/RESULTS.md)"
  chosen="$(recorded_block naf-validation | awk -f tools/experiments/naf_check.awk 2>&1)" \
    || { echo ">> the validation block doesn't follow the rule: $chosen"; return 1; }
  if [[ "$chosen" == N0 ]]; then
    [[ -z "$(recorded_block naf-test)" ]] || { echo ">> validation chose N0, so the test splits must not have been used"; return 1; }
    [[ "$verdict" == not-adopted ]] || { echo ">> validation chose N0, so brick 50 is not adopted, not '${verdict:-not recorded}'"; return 1; }
  else
    echo ">> validation chose $chosen, but brick 50's test step was never built (validation chose N0 when it ran)"; return 1
  fi
  pieces="$(dotnet "$CLI_DLL" info --default-n2v-pieces | awk '{ print $4 }')"
  [[ "$pieces" == blocks=conv ]] || { echo ">> brick 50 is '$verdict', so the default blocks must be conv, not '$pieces'"; return 1; }
  echo ">> validation chose $chosen; brick 50: $verdict; the default: $pieces"
  # With the data and the runs: the blocks reproduce, every NAF run records its budget, and N2's seed-2026 MreB scores
  # and fidelity rescore to the same bits.
  local need w=runs/b50/s2026/N2/dora_deepbacs-mreb.bin
  for need in "$EXT/deepbacs-mreb/.complete" runs/b50/routing.txt runs/b50/val/s2026/N2_deepbacs-mreb.tsv "$w"; do
    [[ -f "$need" ]] || { echo "verdict checked; reproduction skipped (needs data/ext and runs/b50)"; return 77; }
  done
  [[ "$(recorded_block naf-routing)" == "$(cat runs/b50/routing.txt)" ]] || { echo ">> naf-routing differs from runs/b50/routing.txt"; return 1; }
  [[ "$(recorded_block naf-validation)" == "$(python3 -I tools/experiments/naf_reading.py runs/b50/val)" ]] \
    || { echo ">> naf-validation differs from a fresh reading of runs/b50/val"; return 1; }
  local seed a s f info runs=0
  for seed in 2026 2027 2028; do
    for a in N1 N2; do
      s=$s1; [[ $a == N2 ]] && s=$s2
      for f in runs/b50/s$seed/$a/dora_*.bin; do
        [[ "$f" == *.correlated.bin ]] && continue
        info="$(dotnet "$CLI_DLL" info --weights "$f")" || return 1
        grep -q "U-Net under Q2's rule C with NAF blocks" <<<"$info" && grep -q ", $s steps per epoch" <<<"$info" \
          || { echo ">> $f doesn't record NAF blocks at $s steps per epoch"; return 1; }
        runs=$((runs + 1))
      done
    done
  done
  [[ $runs -eq 24 ]] || { echo ">> expected 24 NAF runs (2 arms x 3 seeds x 4 sets), found $runs"; return 1; }
  dotnet "$CLI_DLL" ext-eval --dataset deepbacs-mreb --split validation --seed 2026 --weights "$w" --scores "$t/val.tsv" >/dev/null || return 1
  cmp -s "$t/val.tsv" runs/b50/val/s2026/N2_deepbacs-mreb.tsv || { echo ">> N2's seed-2026 MreB validation scores don't rescore to the same bits"; return 1; }
  [[ "$(dotnet "$CLI_DLL" fidelity --dataset deepbacs-mreb --weights "$w" --split validation --seed 2026)" == "$(cat runs/b50/val/s2026/N2_fidelity.txt)" ]] \
    || { echo ">> N2's seed-2026 MreB validation fidelity doesn't reproduce"; return 1; }
  echo ">> brick 50's blocks reproduce, all 24 NAF runs record their budget, and N2's spot checks rescore to the same bits"
}

gate_51() {   # spot-curves (brick 51: spot curves and a chance control, pre-registered in PATHWAY.md, 6902b95)
  test_gate 51-spot-curves || return 1
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local t="$LOG_DIR/spot-curves" w=godot/models/dora_bio_weights.bin plain sweep again code want have
  dotnet "$CLI_DLL" synth --out "$t/data" --count 3 --size 128 --seed 51 >/dev/null || return 1
  mkdir -p "$t/fmd/test_mix/raw" "$t/fmd/test_mix/gt"
  cp "$t/data/noisy/"* "$t/fmd/test_mix/raw/" && cp "$t/data/clean/"* "$t/fmd/test_mix/gt/" || return 1
  plain="$(dotnet "$CLI_DLL" fidelity --fmd "$t/fmd" --weights "$w")" || return 1
  sweep="$(dotnet "$CLI_DLL" fidelity --fmd "$t/fmd" --weights "$w" --sweep --precision-target 0.5)" || return 1
  # Without --sweep, fidelity prints brick 32's table and nothing of the curve.
  { grep -q "^method " <<<"$plain" && ! grep -q "M1 (F1" <<<"$plain"; } \
    || { echo ">> fidelity without --sweep must print brick 32's table and no curve"; return 1; }
  # The curve: 17 thresholds, 2.0 to 10.0 in steps of 0.5, every rate following its row's counts (to the printed
  # rounding), and M1 = the F1 of the k = 5 row.
  awk '
    NR == 3 { refs = $1 }
    $1 ~ /^[0-9]+\.[05]$/ && NF == 10 {
      want = 2.0 + 0.5 * rows++
      if ($1 + 0 != want) { print ">> row " rows " has k = " $1 ", expected " want; bad = 1 }
      r = $3 / refs; p = ($2 > 0) ? $3 / $2 : -1; cr = $4 / refs
      if (d($5, r) || (p >= 0 && d($6, p)) || d($8, cr) || d($10, r - cr)) { print ">> row k = " $1 " does not follow its counts"; bad = 1 }
      if (p >= 0 && d($7, (r + p > 0) ? 2 * p * r / (p + r) : 0)) { print ">> row k = " $1 ": F1 is not 2PR / (P + R)"; bad = 1 }
      if ($1 == "5.0") f1 = $7
    }
    /^M1 \(F1 at k = 5\): / { m1 = $NF }
    /^M2 \(net recall at precision 0\.500000\): / { m2 = 1 }
    function d(printed, exact) { return (printed - exact > 6e-7 || exact - printed > 6e-7) }
    END {
      if (rows != 17) { print ">> the curve has " rows " rows, expected 17"; bad = 1 }
      if (m1 == "" || m1 != f1) { print ">> M1 must be the F1 of the k = 5 row"; bad = 1 }
      if (!m2) { print ">> --precision-target must print M2"; bad = 1 }
      exit bad
    }' <<<"$sweep" || return 1
  # The k = 5 row is brick 32's measure: its counts give the spots found and real that fidelity prints without --sweep.
  want="$(awk '$1 == "method" && NF == 5 { gsub("%", ""); print $4, $5 }' <<<"$plain")"
  have="$(awk 'NR == 3 { refs = $1 } $1 == "5.0" && NF == 10 { printf "%.1f %.1f\n", $3 / refs * 100, $3 / $2 * 100 }' <<<"$sweep")"
  [[ -n "$want" && "$want" == "$have" ]] || { echo ">> the sweep's k = 5 counts give '$have', but brick 32's spots found and real are '$want'"; return 1; }
  again="$(dotnet "$CLI_DLL" fidelity --fmd "$t/fmd" --weights "$w" --sweep --precision-target 0.5)" || return 1
  [[ "$again" == "$sweep" ]] || { echo ">> fidelity --sweep must give the same curve twice"; return 1; }
  for args in "--precision-target 0.5" "--sweep --precision-target 0" "--sweep --precision-target 1.5"; do
    code=0; dotnet "$CLI_DLL" fidelity --fmd "$t/fmd" --weights "$w" $args >/dev/null 2>&1 || code=$?
    [[ $code -eq 2 ]] || { echo ">> fidelity $args must be refused: exit 2, got $code"; return 1; }
  done
  echo ">> fidelity --sweep: 17 thresholds, rates from their counts, k = 5 = brick 32's spots ($want), M1 and M2; brick 32's table unchanged"
}

gate_52() {   # b2-recheck (brick 52: B2 re-checked at matched precision, pre-registered in PATHWAY.md, 6902b95)
  test_gate 52-b2-recheck || return 1
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local s1 s2="" want verdict pieces
  local t52="$LOG_DIR/b2-scope"
  [[ -n "$(recorded_block b2-step1)" && -n "$(recorded_block b2-step1-reported)" ]] \
    || { echo ">> docs/RESULTS.md needs the b2-step1 and b2-step1-reported blocks"; return 1; }
  # Every M1, M2, mean and bar, and each step's verdict, recomputed from its block by the pre-registered rule.
  s1="$(recorded_block b2-step1 | awk -f tools/experiments/b2_check.awk 2>&1)" || { echo ">> step 1's block doesn't follow the rule: $s1"; return 1; }
  [[ "$s1" == "step 1 pass" || "$s1" == "step 1 fail" ]] || { echo ">> step 1's block reads '$s1'"; return 1; }
  if [[ "$s1" == "step 1 fail" ]]; then
    # Step 1 failed: the pits' test split stays unmeasured, and B2 stays not adopted.
    [[ -z "$(recorded_block b2-step2)" ]] || { echo ">> step 1 failed, so the pits' test split must not have been scored"; return 1; }
    want=not-adopted
  else
    [[ -n "$(recorded_block b2-step2)" && -n "$(recorded_block b2-step2-reported)" ]] \
      || { echo ">> step 1 passed, so docs/RESULTS.md needs the b2-step2 and b2-step2-reported blocks"; return 1; }
    s2="$(recorded_block b2-step2 | awk -f tools/experiments/b2_check.awk 2>&1)" || { echo ">> step 2's block doesn't follow the rule: $s2"; return 1; }
    want=not-adopted; [[ "$s2" == "step 2 pass" ]] && want=adopted
  fi
  verdict="$(sed -n 's/.*<!-- b2-verdict: \([a-z-]*\) -->.*/\1/p' docs/RESULTS.md)"
  [[ "$verdict" == "$want" ]] || { echo ">> the blocks give '$want', but RESULTS.md records '${verdict:-nothing}'"; return 1; }
  # train --mode n2v's default U-Net follows the verdict (gate 52 is its authority; gate 47 defers to it).
  pieces="$(dotnet "$CLI_DLL" info --default-n2v-pieces | awk '{ print $1 }')"
  local wanted=unet=residual; [[ "$want" == adopted ]] && wanted=unet=n2v2
  [[ "$pieces" == "$wanted" ]] || { echo ">> brick 52 is '$want', so the default U-Net must be '$wanted', not '$pieces'"; return 1; }
  # The default's scope is single-frame training: 3-frame training keeps the residual U-Net and refuses N2V2's in plain words.
  local code msg
  dotnet "$CLI_DLL" synth --out "$t52/seq" --count 2 --size 48 --sequence 5 --seed 52 >/dev/null || return 1
  dotnet "$CLI_DLL" train --data "$t52/seq" --frames 3 --out "$t52/f3.bin" --epochs 1 --steps 1 --batch 2 --patch 32 >/dev/null || return 1
  dotnet "$CLI_DLL" info --weights "$t52/f3.bin" | grep -q "no residual" && { echo ">> 3-frame training must keep the residual U-Net"; return 1; }
  for args in "--n2v2-unet" "--unet n2v2" "--route off --arch unet --n2v2-unet"; do
    code=0; msg="$(dotnet "$CLI_DLL" train --data "$t52/seq" --frames 3 $args --out "$t52/x.bin" --epochs 1 --steps 1 2>&1)" || code=$?
    [[ $code -eq 2 ]] && grep -q "is for single-frame training" <<<"$msg" \
      || { echo ">> train --frames 3 $args must be refused (exit 2) as single-frame only, got $code: $msg"; return 1; }
  done
  echo ">> $s1; ${s2:-step 2 not run}; brick 52: $verdict; the default: $pieces (single-frame); --frames 3 keeps the residual U-Net and refuses N2V2's"
  # With the data and the runs: the blocks reproduce from runs/b52, and B2's seed-2026 MreB validation sweep rescores
  # to the same bits (the fast spot check; the pits' sweeps take minutes each).
  local need w=runs/b47/s2026/B2/dora_deepbacs-mreb.bin t="$LOG_DIR/b2-recheck" target
  for need in "$EXT/deepbacs-mreb/.complete" runs/b52/step1/B0_s2026_validation.txt runs/b52/step1/B2_s2026_validation.txt "$w"; do
    [[ -f "$need" ]] || { echo "verdict checked; reproduction skipped (needs data/ext and runs/b52)"; return 77; }
  done
  [[ "$(recorded_block b2-step1)" == "$(python3 -I tools/experiments/b2_recheck_reading.py step1 runs/b52/step1)" ]] \
    || { echo ">> b2-step1 differs from a fresh reading of runs/b52/step1"; return 1; }
  [[ "$(recorded_block b2-step1-reported)" == "$(python3 -I tools/experiments/b2_recheck_reading.py step1-reported runs/b52/step1)" ]] \
    || { echo ">> b2-step1-reported differs from a fresh reading of runs/b52/step1"; return 1; }
  if [[ -n "$s2" ]]; then
    [[ "$(recorded_block b2-step2)" == "$(python3 -I tools/experiments/b2_recheck_reading.py step2 runs/b52/step2)" ]] \
      || { echo ">> b2-step2 differs from a fresh reading of runs/b52/step2"; return 1; }
    [[ "$(recorded_block b2-step2-reported)" == "$(python3 -I tools/experiments/b2_recheck_reading.py step2-reported runs/b52/step2)" ]] \
      || { echo ">> b2-step2-reported differs from a fresh reading of runs/b52/step2"; return 1; }
  fi
  mkdir -p "$t"
  target="$(awk '$1 == "5.0" && NF == 10 { print $6 }' runs/b52/step1/B0_s2026_validation.txt)"
  dotnet "$CLI_DLL" fidelity --dataset deepbacs-mreb --split validation --seed 2026 --weights "$w" --precision-target "$target" --sweep \
    > "$t/sweep.txt" || return 1
  cmp -s "$t/sweep.txt" runs/b52/step1/B2_s2026_validation.txt || { echo ">> B2's seed-2026 MreB validation sweep doesn't rescore to the same bits"; return 1; }
  echo ">> brick 52's blocks reproduce, and B2's seed-2026 MreB validation sweep rescores to the same bits"
}

gate_53() {   # pilot-io (brick 53: the report's Methods paragraph and the watch folder; spec in PATHWAY.md, a6e2cc9)
  test_gate 53-pilot-io || return 1
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local t="$LOG_DIR/pilot-io" model=godot/models/dora_bio_weights.bin in=godot/samples/synthetic_cells.tif p1 p2 hash want
  mkdir -p "$t"
  # Part 1: the Methods paragraph. Two runs, the second in another locale, give the same text.
  dotnet "$CLI_DLL" denoise --weights "$model" --in "$in" --out "$t/cells_denoised.tif" --report "$t/r1.html" >/dev/null || return 1
  LC_ALL=de_DE.UTF-8 LANG=de_DE.UTF-8 dotnet "$CLI_DLL" denoise --weights "$model" --in "$in" --out "$t/cells_denoised.tif" \
    --report "$t/r2.html" >/dev/null 2>&1 || return 1
  p1="$(methods_paragraph "$t/r1.html")"; p2="$(methods_paragraph "$t/r2.html")"
  [[ -n "$p1" ]] || { echo ">> the report has no Methods paragraph"; return 1; }
  [[ "$p1" == "$p2" ]] || { echo ">> the Methods paragraph changed between two runs:"; diff <(echo "$p1") <(echo "$p2"); return 1; }
  # It names what was recorded: the input's and the output's SHA-256, the model's content hash, the plane and the tiling.
  hash="$(dotnet "$CLI_DLL" info --weights "$model" | sed -n 's/^content hash *: //p')"
  for want in "Input synthetic_cells.tif: SHA-256 $(sha256sum "$in" | cut -d' ' -f1)." \
              "Output cells_denoised.tif: SHA-256 $(sha256sum "$t/cells_denoised.tif" | cut -d' ' -f1)." "content hash $hash;" \
              "(one plane of " "a 128 px core and a 22 px margin" "No noise check chose between networks" \
              "its training settings are not recorded in the model file"; do
    [[ "$p1" == *"$want"* ]] || { echo ">> the Methods paragraph should state '$want': $p1"; return 1; }
  done
  [[ "$p1" != *"$t"* && "$p1" != *"$PWD"* ]] || { echo ">> the Methods paragraph must name files, never paths"; return 1; }
  echo ">> part 1: the Methods paragraph is the same on every run and names the input's and output's SHA-256 and the model's hash"

  # Part 2: the watch folder. `watch` runs in the background at --poll-ms 100 while two writers deliver a 3-page ImageJ
  # stack slowly, as acquisition software does: one under a .part name, renamed when complete; one straight into an
  # upper-case .TIF in pieces closer together than the poll. A reader polling the output folder every few ms checks
  # that every output it ever sees is already a complete TIFF with all its pages.
  local w="$t/watch" stack=tests/DoraBio.Core.Tests/Fixtures/imagej_calibrated_t3.tif wpid rpid code=0 msg name k
  mkdir -p "$w/in" "$w/out"
  echo "left by a killed run" > "$w/out/.a_denoised.tif.dora-partial"
  python3 -I tools/ci/watch_check.py reader "$w/out" "$w/stop" "$w/reader.txt" a_denoised.tif=3 B_denoised.tif=3 & rpid=$!
  dotnet "$CLI_DLL" watch --in "$w/in" --out "$w/out" --weights "$model" --poll-ms 100 > "$w/watch.log" 2>&1 & wpid=$!
  python3 -I tools/ci/watch_check.py copy "$stack" "$w/in/a.tif.part" 12 0.03 && mv "$w/in/a.tif.part" "$w/in/a.tif"
  python3 -I tools/ci/watch_check.py copy "$stack" "$w/in/B.TIF" 12 0.03
  for k in $(seq 1 600); do
    [[ -f "$w/out/a_denoised.tif" && -f "$w/out/B_denoised.tif" ]] && break
    kill -0 "$wpid" 2>/dev/null || break
    sleep 0.1
  done
  touch "$w/stop"
  wait "$rpid" || code=$?
  kill -TERM "$wpid" 2>/dev/null; wait "$wpid" || true
  cat "$w/watch.log"
  [[ -f "$w/out/a_denoised.tif" && -f "$w/out/B_denoised.tif" ]] || { echo ">> watch didn't denoise both delivered files"; return 1; }
  [[ $code -eq 0 ]] || { echo ">> a reader of the output folder saw an incomplete output:"; cat "$w/reader.txt"; return 1; }
  grep -q "removed 1 unfinished output" "$w/watch.log" || { echo ">> the killed run's .dora-partial should be removed at start"; return 1; }
  [[ -z "$(find "$w/out" -name '*.dora-partial')" ]] || { echo ">> watch left a .dora-partial file"; return 1; }
  # Each output equals `dora-bio denoise`'s on the same file, byte for byte (one pipeline).
  for name in a B; do
    local src="$w/in/a.tif"; [[ "$name" == B ]] && src="$w/in/B.TIF"
    dotnet "$CLI_DLL" denoise --weights "$model" --in "$src" --out "$t/direct_$name.tif" >/dev/null || return 1
    cmp -s "$t/direct_$name.tif" "$w/out/${name}_denoised.tif" || { echo ">> watch's output for $name differs from dora-bio denoise's"; return 1; }
  done
  # --once processes what is there and exits; a restart skips finished files and changes nothing.
  local before; before="$(sha256sum "$w/out/a_denoised.tif")"
  timeout 120 dotnet "$CLI_DLL" watch --in "$w/in" --out "$w/out" --weights "$model" --poll-ms 50 --once > "$w/once.log" 2>&1 \
    || { cat "$w/once.log"; echo ">> watch --once should exit 0 by itself"; return 1; }
  grep -q "0 denoised, 2 skipped" "$w/once.log" || { cat "$w/once.log"; echo ">> a restart should skip both finished files"; return 1; }
  [[ "$(sha256sum "$w/out/a_denoised.tif")" == "$before" ]] || { echo ">> a restart changed a finished output"; return 1; }
  # Misuses exit 2: no --out; --out inside --in; --out = --in.
  for args in "" "--out $w/in/sub" "--out $w/in"; do
    code=0; msg="$(dotnet "$CLI_DLL" watch --in "$w/in" $args --weights "$model" --once 2>&1)" || code=$?
    [[ $code -eq 2 ]] || { echo ">> watch --in DIR $args must exit 2, got $code: $msg"; return 1; }
  done
  [[ ! -d "$w/in/sub" ]] || { echo ">> a refused --out must not be created"; return 1; }
  echo ">> part 2: outputs appear only when complete (the reader saw $(wc -l < "$w/reader.txt") whole), equal denoise's, a restart resumes, misuses exit 2"
}

gate_54() {   # q3b-blend (quality pass Q3b: the blend with a noise estimate that sees correlation, pre-registered in PATHWAY.md, cbd34da)
  test_gate 54-q3b-blend || return 1
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  # The guard reads FMD's validation plan only, so it asks for the seed instead of guessing one.
  local msg code
  msg="$(dotnet "$CLI_DLL" blend-eval --root "$LOG_DIR/no-such-fmd" --noise-guard 2>&1)"; code=$?
  [[ $code -eq 2 && "$msg" == *"--validation-seed"* ]] || { echo ">> blend-eval --noise-guard without --validation-seed must exit 2 and say so, got $code: $msg"; return 1; }
  # Q3b's test runs only its own arms, and only with the diagnostic's threshold from validation (both refused before any image).
  local q3b=(--q3b --root "$LOG_DIR/no-such-fmd" --bundled godot/models/dora_bio_weights.bin --default godot/models/dora_bio_weights.bin --level raw --tau 0.9)
  msg="$(dotnet "$CLI_DLL" blend-eval "${q3b[@]}" --arm N2,k9,smooth --warning-tau 0.05 2>&1)"; code=$?
  [[ $code -eq 2 && "$msg" == *"isn't one of this pass's arms"* ]] || { echo ">> blend-eval --q3b with one of Q3's arms must exit 2 and say so, got $code: $msg"; return 1; }
  msg="$(dotnet "$CLI_DLL" blend-eval "${q3b[@]}" --arm N3,k9,smooth 2>&1)"; code=$?
  [[ $code -eq 2 && "$msg" == *"--warning-tau"* ]] || { echo ">> blend-eval --q3b's test without --warning-tau must exit 2 and say so, got $code: $msg"; return 1; }
  # Q3b's test blocks are all five levels or none; before them, nothing of Q3b runs in the pipeline, the report or the app
  # (after them, unless the recorded verdict adopts it: checked with the test below).
  local tests=0 level
  for level in raw avg2 avg4 avg8 avg16; do [[ -n "$(recorded_block "q3b-test-$level")" ]] && tests=$((tests + 1)); done
  if [[ $tests -ne 0 && $tests -ne 5 ]]; then echo ">> Q3b's test blocks are all five levels or none (found $tests)"; return 1; fi
  if [[ $tests -eq 0 ]]; then
    ! grep -q -E "CorrelatedNoise|CorrelatedImmerkaer|CalibrationAtN3" src/DoraBio.Core/Pipeline.cs src/DoraBio.Core/BatchDenoising.cs \
        src/DoraBio.Core/DenoiseReport.cs src/DoraBio.Core/MethodsText.cs godot/scripts/*.cs \
      || { echo ">> Q3b's estimators must not run in the pipeline, the report or the app before a verdict"; return 1; }
  fi
  # The guard ran (2026-12-02), so its block is required.
  local guard; guard="$(recorded_block q3b-guard)"
  [[ -n "$guard" ]] || { echo ">> docs/RESULTS.md needs the q3b-guard block (the estimator guard has run)"; return 1; }
  # The guard, recomputed from its own lines (pre-registered, call 4): the band on each raw and avg2 cell's median N3/meas
  # (noise SD) within [0.67, 1.5]; each modality's five means strictly falling; the verdict is both.
  local verdict
  verdict="$(awk -v lo=0.67 -v hi=1.5 '
    $1 ~ /^(raw|avg2)$/ && NF == 8 { cells++; r = $7 + 0; if (r < lo || r > hi) out++ }
    /^band \(raw and avg2/ { s = $0; sub(/.*\]\): /, "", s); split(s, w, " "); inside = w[1] + 0; total = w[3] + 0; band = $NF }
    /^(Confocal|TwoPhoton|WideField) +N3 / { mods++; ok = "yes"; for (i = 4; i <= 7; i++) if (!($i + 0 < $(i - 1) + 0)) ok = "NO"
      if ($9 != ok) bad = bad " falls:" $1; if (ok != "yes") nofall = 1 }
    /^guard: / { recorded = $2 }
    END { want = (cells > 0 && out == 0) ? "PASS" : "FAIL"
          if (band != want || inside != cells - out || total != cells) bad = bad " band:" band "/" want
          if (mods != 3) bad = bad " modalities:" mods
          g = (want == "PASS" && !nofall) ? "PASS" : "FAIL"
          if (recorded != g) bad = bad " verdict:" recorded "/" g
          if (bad != "") print "BAD" bad; else print g }' <<< "$guard")"
  [[ "$verdict" == PASS || "$verdict" == FAIL ]] || { echo ">> the q3b-guard block doesn't follow the rule:${verdict#BAD}"; return 1; }
  echo ">> the estimator guard follows the rule from its own numbers: $verdict"
  # After a failed guard nothing is measured; after a pass, the validation block (once recorded) follows Q3's rule over Q3b's
  # two arms: an arm that didn't run on every frame is excluded, each arm's count is its cells with bar 1 yes and bar 2 yes or
  # n/a, bar 1 and (away from raw) bar 2 follow the cell's numbers, the choice has the most cells (ties: the higher mean PSNR),
  # tau is the largest of A1-A3's, and the diagnostic's tau' fires on at most 10% of the raw images.
  local validation; validation="$(recorded_block q3b-validation)"
  if [[ "$verdict" == FAIL && -n "$validation" ]]; then echo ">> the guard failed, so no blend may be measured (q3b-validation exists)"; return 1; fi
  local picked=""
  if [[ -n "$validation" ]]; then
    picked="$(awk '
      function near(v, b) { return (v - b < 0.006 && b - v < 0.006) }
      function allowed(n) { return int(n * 5 / 48) }
      / ran on / && $1 == "arm" { arm = $2; split($5, rr, "/"); arms++
        if ((rr[1] + 0 != rr[2] + 0) != ($0 ~ /EXCLUDED/)) bad = bad " exclusion:" arm
        if ($0 ~ /EXCLUDED/) ex[arm] = 1 }
      /^unblended \(path level/ { s = $0; sub(/^[^)]*\): /, "", s); k = split(s, cells, "; ")
        for (i = 1; i <= k; i++) { m = split(cells[i], f, " "); key = f[1] " " f[2]; split(f[4], h, "/"); unb[key] = f[3] + 0; rule[key] = f[5]
          want = (f[3] + 0 >= -0.1 && h[1] + 0 <= allowed(h[2])) ? "yes" : "NO"
          if (f[5] != want && !near(f[3] + 0, -0.1)) bad = bad " rule:" key }
        ucells = k }
      /^arm [^:]+: A1 / { arm = $2; sub(/:$/, "", arm); s = $0; sub(/^arm [^:]+: /, "", s); k = split(s, cells, "; "); c = 0
        if (k != ucells) bad = bad " cells:" arm
        for (i = 1; i <= k; i++) { m = split(cells[i], f, " "); key = f[1] " " f[2]; split(f[4], h, "/")
          if (f[5] == "yes" && (f[6] == "yes" || f[6] == "n/a")) c++
          want1 = (f[3] + 0 >= -0.1 && h[1] + 0 <= allowed(h[2])) ? "yes" : "NO"
          if (f[5] != want1 && !near(f[3] + 0, -0.1)) bad = bad " bar1:" arm ":" key
          if (f[2] != "raw:") { d = f[3] - unb[key]; want2 = rule[key] == "NO" ? "n/a" : (d >= -0.1 ? "yes" : "NO")
            if (f[6] != want2 && !(d + 0.1 < 0.011 && -0.1 - d < 0.011)) bad = bad " bar2:" arm ":" key } }
        count[arm] = c }
      /^arm [^:]+: cells passed / { arm = $2; sub(/:$/, "", arm); split($5, pp, "/"); passed[arm] = pp[1] + 0; mean[arm] = $NF + 0
        if (passed[arm] != count[arm]) bad = bad " count:" arm; order[++n] = arm }
      /^chosen arm: / { recorded = $3 }
      /^trust threshold/ { s = $0; sub(/.*: tau /, "", s); tau = s; sub(/ .*/, "", tau); sub(/^[^(]*\(/, "", s); sub(/\).*$/, "", s)
        k = split(s, pt, ", "); mx = ""; for (i = 1; i <= k; i++) { split(pt[i], q, " "); if (mx == "" || q[2] + 0 > mx + 0) mx = q[2] }
        if (k != 3 || tau + 0 != mx + 0) bad = bad " tau" }
      /^clean-input warning on N3/ { s = $0; sub(/.*: tau\047 /, "", s); split(s, q, " "); wt = q[1]; fr = q[4]; sub(/\)$/, "", fr); split(fr, ff, "/")
        if (ff[1] + 0 > int(0.10 * ff[2])) bad = bad " tau-prime-fires" }
      END { if (arms != 2) bad = bad " arms:" arms
            best = ""; for (i = 1; i <= n; i++) { a = order[i]; if (ex[a]) continue
              if (best == "" || passed[a] > passed[best] || (passed[a] == passed[best] && mean[a] > mean[best])) best = a }
            if (best != recorded) bad = bad " choice:" recorded "/" best
            if (wt == "") bad = bad " no-tau-prime"
            if (bad != "") print "BAD" bad; else print recorded, tau, wt }' <<< "$validation")"
    [[ "$picked" != BAD* && -n "$picked" ]] || { echo ">> Q3b's validation block doesn't follow the rule:${picked#BAD}"; return 1; }
    echo ">> validation: exclusions, cell counts, bars, the choice, tau and tau' follow the rule: $picked"
  else
    echo ">> no q3b-validation block yet (A2' and A4' not trained): the guard, the unit tests and the CLI checked"
  fi
  # Test, per level (once its five blocks exist): the header names validation's arm, tau and tau'; A1's and A3's unblended
  # mean and part A's rule equal part A's recorded block for that level (same models, same steps); bars 1 and 2 follow from
  # the row and its networks line (values within rounding of a boundary are taken as recorded); the verdict needs all four
  # paths; the trust map's counts are read against 80% and 10% as Q3's; the diagnostic's counts are pooled per path.
  if [[ $tests -eq 5 ]]; then
    [[ -n "$picked" ]] || { echo ">> Q3b's test blocks exist without a validation block"; return 1; }
    local arm tau wt; read -r arm tau wt <<< "$picked"
    local summary="" block
    for level in raw avg2 avg4 avg8 avg16; do
      block="$(recorded_block "q3b-test-$level")"
      summary+="$(PARTA="$(recorded_block "b44-harm-$level")" awk -v L="$level" -v arm="$arm" -v tau="$tau" -v wt="$wt" '
        BEGIN { n = split(ENVIRON["PARTA"], pl, "\n")
                for (i = 1; i <= n; i++) if (pl[i] ~ /^A[1-4] /) { m = split(pl[i], f, " "); for (j = 2; j <= m; j++) if (f[j] ~ /^[0-9]+\/[0-9]+$/) break
                  pa_mean[f[1]] = f[j - 2]; pa_rule[f[1]] = f[j + 1] } }
        function near(v, b) { return (v - b < 0.006 && b - v < 0.006) }
        NR == 1 { if (index($0, "arm " arm ", tau " tau ", tau\047 " wt) == 0) print "BAD header " L }
        /^A[1-4]/ { p = $1; input = $(NF - 7); unb = $(NF - 6); bl = $(NF - 5); ch = $(NF - 4); split($(NF - 3), h, "/")
          bar1 = $(NF - 2); bar2 = $(NF - 1); rule = $NF
          if ((p == "A1" || p == "A3") && (unb != pa_mean[p] || rule != pa_rule[p])) print "BAD parta " L " " p " " unb "/" pa_mean[p] " " rule "/" pa_rule[p]
          want1 = (ch + 0 >= -0.1 && h[1] + 0 <= int(h[2] * 5 / 48)) ? "yes" : "NO"
          if (bar1 != want1 && !near(ch + 0, -0.1)) print "BAD bar1 " L " " p
          if (L != "raw") { want2 = rule == "NO" ? "n/a" : ((bl - unb >= -0.1) ? "yes" : "NO")
            if (bar2 != want2 && !(bl - unb + 0.1 < 0.011 && -0.1 - (bl - unb) < 0.011)) print "BAD bar2 " L " " p }
          cur = p; curbar2 = bar2; ok = (bar1 == "yes" && bar2 != "NO"); fails[p] = (rule == "NO"); seen[p] = 1; print "CELL " p " " L " " (ok ? 1 : 0) }
        /^    networks: / && L == "raw" { s = $0; sub(/^    networks: /, "", s); k = split(s, nets, "; "); want2 = (bl - unb >= -0.05) ? "yes" : "NO"
          amb = (bl - unb + 0.05 < 0.011 && -0.05 - (bl - unb) < 0.011)
          for (i = 1; i <= k; i++) { split(nets[i], q, " "); d = q[5] - q[3]; if (d < -0.05) want2 = "NO"; if (d + 0.05 < 0.011 && -0.05 - d < 0.011) amb = 1 }
          if (curbar2 != want2 && !amb) print "BAD bar2 raw " cur }
        /^    trust: raw tiles flagged / { split($NF, t, "/"); if (cur !~ /^A4/) print "TRUSTRAW " cur " " (t[1] <= 0.10 * t[2] ? 1 : 0) }
        /^    trust: harmed tiles flagged / { split($NF, t, "/"); if (fails[cur]) print "TRUSTCATCH " cur " " L " " (t[1] >= 0.80 * t[2] ? 1 : 0) }
        /^    warning: harmed \(unblended\) / { split($4, hh, "/"); print "WARN " cur " " L " " hh[1] " " $NF }
        /^clean-input warning on N3/ { split($(NF - 4), ff, "/"); print "FIRES " L " " ff[1] " " ff[2]
          for (p in seen) print "PATHFIRES " p " " ff[1] }
      ' <<< "$block")"$'\n'
    done
    ! grep -q "^BAD" <<< "$summary" || { echo ">> Q3b's test blocks don't follow the rules or part A's blocks:"; grep "^BAD" <<< "$summary" | head; return 1; }
    local verdict3 trust diagnostic recorded_verdict recorded_trust recorded_diagnostic
    verdict3="$(awk '$1 == "CELL" { seen[$2] = 1; if ($4 == 0) bad[$2] = 1 } END { n = 0; for (p in seen) n++; if (n != 4) { print "paths:" n; exit }
      for (p in seen) if (bad[p]) { print "not-adopted"; exit } print "adopted" }' <<< "$summary")"
    trust="$(awk '$1 ~ /^TRUST/ && $NF == 0 { bad = 1 } END { print bad ? "not-shipped" : "shipped" }' <<< "$summary")"
    # The diagnostic, pooled over the levels per path: warned of harmed (recall), of the images it fired on where the path ran
    # (precision), and its firing count on the raw images. Reported only: it never enters the verdict.
    diagnostic="$(awk '$1 == "FIRES" && $2 == "raw" { raw = $3 "/" $4 } $1 == "WARN" { k[$2] += $5; h[$2] += $4 } $1 == "PATHFIRES" { f[$2] += $3 }
      END { s = "raw-fires " raw; n = split("A1 A2′ A3 A4′", order, " ")
            for (i = 1; i <= n; i++) { p = order[i]; s = s "; " p " " k[p] + 0 "/" h[p] + 0 " of " f[p] + 0 }
            print s }' <<< "$summary")"
    recorded_verdict="$(sed -n 's/.*<!-- q3b-verdict: \([a-z-]*\) -->.*/\1/p' docs/RESULTS.md)"
    recorded_trust="$(sed -n 's/.*<!-- q3b-trust: \([a-z-]*\) -->.*/\1/p' docs/RESULTS.md)"
    recorded_diagnostic="$(sed -n 's/.*<!-- q3b-diagnostic: \(.*\) -->.*/\1/p' docs/RESULTS.md)"
    [[ "$verdict3" == "$recorded_verdict" ]] || { echo ">> the blocks give Q3b '$verdict3', RESULTS.md records '$recorded_verdict'"; return 1; }
    [[ "$trust" == "$recorded_trust" ]] || { echo ">> the blocks give the trust map '$trust', RESULTS.md records '$recorded_trust'"; return 1; }
    [[ "$diagnostic" == "$recorded_diagnostic" ]] || { echo ">> the blocks give the diagnostic '$diagnostic', RESULTS.md records '$recorded_diagnostic'"; return 1; }
    if [[ "$verdict3" == not-adopted ]]; then
      ! grep -q -E "CorrelatedNoise|CorrelatedImmerkaer|CalibrationAtN3|PosteriorBlend" src/DoraBio.Core/Pipeline.cs src/DoraBio.Core/BatchDenoising.cs \
          src/DoraBio.Core/DenoiseReport.cs src/DoraBio.Core/MethodsText.cs godot/scripts/*.cs \
        || { echo ">> Q3b wasn't adopted, so the blend must not run in the pipeline, the report or the app"; return 1; }
    fi
    echo ">> test: every bar follows its row (A1 and A3 equal part A's blocks); Q3b $verdict3, the trust map $trust; diagnostic: $diagnostic"
  fi
  # With the data: the guard reproduces; with Q3b's models too, the validation block and the five test blocks.
  if [[ -f "$FMD/.complete" || -d "$FMD/Confocal_BPAE_B" ]]; then
    reproduces q3b-guard blend-eval --root "$FMD" --validation-seed 2026 --noise-guard || return 1
    if [[ -n "$validation" ]]; then
      local m own=runs/q3b
      for m in "$own/own_raw.bin" "$own/own_avg2.bin" "$own/own_avg4.bin" "$own/own_avg8.bin" "$own/own_avg16.bin"; do
        [[ -f "$m" ]] || { echo "Q3b's validation reproduction skipped (needs runs/q3b's models)"; return 77; }
      done
      local default="$own/own_raw.bin"; [[ -f "$own/own_raw.correlated.bin" ]] && default+="+$own/own_raw.correlated.bin"
      reproduces q3b-validation blend-eval --q3b --root "$FMD" --bundled godot/models/dora_bio_weights.bin --default "$default" \
        --own-pattern "$own/own_{level}.bin" --validation-seed 2026 || return 1
      if [[ $tests -eq 5 ]]; then
        for level in raw avg2 avg4 avg8 avg16; do
          reproduces "q3b-test-$level" blend-eval --q3b --root "$FMD" --bundled godot/models/dora_bio_weights.bin --default "$default" \
            --own-pattern "$own/own_{level}.bin" --level "$level" --arm "$arm" --tau "$tau" --warning-tau "$wt" || return 1
        done
      fi
      echo ">> Q3b's guard, validation and (once run) test blocks reproduce"
    fi
  else
    echo "the guard's reproduction skipped (needs data/fmd)"
    return 77
  fi
}

gate_55() {   # z-context (brick 55: 2.5D context along Z, pre-registered in PATHWAY.md, e8f6e01)
  test_gate 55-z-context || return 1
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local t="$LOG_DIR/z-context" mode info format p1 p2 code msg args want
  mkdir -p "$t"
  # Three small float32 volumes labelled Z, their noise correlated 0.3 one slice apart, so the blind z check flags them.
  dotnet "$CLI_DLL" synth --out "$t/vol" --count 3 --size 64 --volume 5 --rho-z 0.3 >/dev/null || return 1
  # Both arms train along Z (routed Noise2Void and supervised): weights format 8, the axis named, the blind z check and
  # its warning printed and quoted in the training record.
  for mode in n2v supervised; do
    dotnet "$CLI_DLL" train --data "$t/vol" --out "$t/$mode.bin" --mode "$mode" --frames 3 --along z --epochs 2 --steps 5 \
      --batch 4 --patch 32 > "$t/train_$mode.log" 2>&1 || { cat "$t/train_$mode.log"; return 1; }
    grep -q "^🧊 z context: 15 slices from 3 volumes" "$t/train_$mode.log" && grep -q "^🧭 blind z check: " "$t/train_$mode.log" \
      && grep -q "^⚠️ warning: the noise one slice apart correlates" "$t/train_$mode.log" \
      || { cat "$t/train_$mode.log"; echo ">> train --along z ($mode) must say it trains with z context and print the blind z check and its warning"; return 1; }
    format="$(od -An -tu2 -j8 -N2 "$t/$mode.bin" | tr -d ' ')"
    [[ "$format" == 8 ]] || { echo ">> a z-context network is written as weights format 8, got $format ($mode)"; return 1; }
    info="$(dotnet "$CLI_DLL" info --weights "$t/$mode.bin")" || return 1
    [[ "$info" == *"3 input slices along Z"* && "$info" == *"z context (each slice with its neighbours z ± 1), blind z check 0."*", warning: "* ]] \
      || { echo "$info"; echo ">> info must name the Z axis and the record quote the blind z check and its warning ($mode)"; return 1; }
  done
  echo ">> routed Noise2Void and supervised train along Z: format 8, the axis named, the blind z check flagged and recorded"
  # A volume denoises slice by slice with its neighbours; the report's Methods paragraph states the axis and the input's
  # blind z check (flagged), the same in another locale; the Software tag names the window.
  dotnet "$CLI_DLL" denoise --weights "$t/n2v.bin" --in "$t/vol/noisy/vol_000.tif" --out "$t/out.tif" --report "$t/r1.html" > "$t/denoise.log" 2>&1 \
    || { cat "$t/denoise.log"; return 1; }
  LC_ALL=de_DE.UTF-8 LANG=de_DE.UTF-8 dotnet "$CLI_DLL" denoise --weights "$t/n2v.bin" --in "$t/vol/noisy/vol_000.tif" --out "$t/out.tif" \
    --report "$t/r2.html" >/dev/null 2>&1 || return 1
  p1="$(methods_paragraph "$t/r1.html")"; p2="$(methods_paragraph "$t/r2.html")"
  [[ -n "$p1" && "$p1" == "$p2" ]] || { echo ">> the Methods paragraph must exist and be the same in every locale:"; diff <(echo "$p1") <(echo "$p2"); return 1; }
  for want in "(5 planes of 64 × 64 pixels, Z=5)" "with a 3-slice window along Z (each slice with its neighbours)" \
              "DORA's blind z check measured a correlation of 0." "on 4 pairs of neighbouring slices, above its 0.10 threshold" \
              "The output is still this network's."; do
    [[ "$p1" == *"$want"* ]] || { echo ">> the Methods paragraph should state '$want': $p1"; return 1; }
  done
  grep -q "^🧭 warning: the noise one slice apart" "$t/denoise.log" || { cat "$t/denoise.log"; echo ">> denoise must print the blind z check's warning"; return 1; }
  grep -a -q "3-slice window along Z" "$t/out.tif" || { echo ">> the output's Software tag must name the 3-slice window along Z"; return 1; }
  # Pre-format-8 weights still denoise a volume as single planes.
  dotnet "$CLI_DLL" denoise --weights godot/models/dora_bio_weights.bin --in "$t/vol/noisy/vol_000.tif" --out "$t/plain.tif" >/dev/null \
    || { echo ">> the bundled (format 1) model must still denoise a volume plane by plane"; return 1; }
  # Declaring a time-lapse's planes as slices is the user's call (--axes ZYX); the reference ρ_z prints brick 56's guard.
  dotnet "$CLI_DLL" denoise --weights "$t/n2v.bin" --in tests/DoraBio.Core.Tests/Fixtures/imagej_calibrated_t3.tif --axes ZYX \
    --out "$t/declared.tif" >/dev/null || { echo ">> a stack declared --axes ZYX must denoise along Z"; return 1; }
  msg="$(dotnet "$CLI_DLL" noise-residual --along z --stack "$t/vol/noisy/vol_000.tif" --reference "$t/vol/clean/vol_000.tif")" || { echo "$msg"; return 1; }
  [[ "$msg" == *"guard (background, pre-registered for brick 56): rho_z 0."*" > 0.10: fails"* ]] \
    || { echo "$msg"; echo ">> noise-residual --along z must read the planted 0.3 and fail the guard"; return 1; }
  echo ">> a volume denoises along Z with the check in the report, Methods and Software; format-1 weights still run per plane"
  # Misuses exit 2 with plain words: a z-context model on a time-lapse or a single plane; and each training refusal.
  local -a refusals=(
    "denoise --weights $t/n2v.bin --in tests/DoraBio.Core.Tests/Fixtures/imagej_calibrated_t3.tif --out $t/x.tif|labelled T (a time-lapse)"
    "denoise --weights $t/n2v.bin --in godot/samples/synthetic_cells.tif --out $t/x.tif|the image has one plane"
    "train --data $t/vol --out $t/x.bin --along z|add --frames 3"
    "train --data $t/vol --out $t/x.bin --frames 5 --along z|takes 3 slices"
    "train --data $t/vol --out $t/x.bin --frames 3 --along q|Unknown --along 'q'"
    "train --data $t/vol --out $t/x.bin --frames 3 --along z --mode n2n|are for time-lapses"
    "train --data $t/vol --out $t/x.bin --frames 3 --along z --mode skip-centre|are for time-lapses"
    "train --data $t/vol --out $t/x.bin --frames 3 --along z --naf|for single planes: a z-context network is"
    "train --data $t/vol --out $t/x.bin --frames 3 --along z --unet n2v2|for single planes: a z-context network is"
    "train --data $t/vol --out $t/x.bin --frames 3 --along z --condition noise|for single planes: a z-context network is"
    "train --data $t/vol --out $t/x.bin --frames 3 --along z --init godot/models/dora_bio_weights.bin|aren't one"
    "train --data $t/vol --out $t/x.bin --mode n2v --init $t/n2v.bin|--frames 3 --along z"
  )
  local -a extra
  for args in "${refusals[@]}"; do
    extra=(); [[ "$args" == train* ]] && extra=(--epochs 1 --steps 1)
    code=0; msg="$(dotnet "$CLI_DLL" ${args%%|*} "${extra[@]}" 2>&1)" || code=$?
    [[ $code -eq 2 && "$msg" == *"${args#*|}"* ]] || { echo ">> dora-bio ${args%%|*} must exit 2 saying '${args#*|}', got $code: $msg"; return 1; }
  done
  [[ ! -e "$t/x.bin" && ! -e "$t/x.tif" ]] || { echo ">> a refused run must write nothing"; return 1; }
  echo ">> ${#refusals[@]} misuses exit 2 in plain words, writing nothing"
  # With the data: each set's overlap audit (reported, not a gate) reproduces its RESULTS.md block, the Planaria subset
  # matches its pins and published count, and its derived set has 32,000/4,000 planes.
  if [[ -f "$EXT/mdc25-tribolium-2d/.complete" ]]; then
    reproduces overlap-tribolium overlap-audit --root "$EXT" --dataset mdc25-tribolium-2d --show all || return 1
  fi
  if [[ -f "$EXT/mdc25-planaria/.complete" ]]; then
    python3 -I tools/ext_data.py verify-local mdc25-planaria || return 1
    msg="$(dotnet "$CLI_DLL" stack-check --root "$EXT" --dataset mdc25-planaria)" || { echo "$msg"; return 1; }
    echo "$msg"
    grep -q "^mdc25-planaria *2250/2250 " <<< "$msg" || { echo ">> stack-check must find all 2,250 Planaria pairs"; return 1; }
    if [[ -f "$EXT/mdc25-planaria-2d/.complete" ]]; then
      [[ "$(cat "$EXT/mdc25-planaria-2d/.complete")" == "32000 4000" ]] || { echo ">> mdc25-planaria-2d must hold 32,000/4,000 planes"; return 1; }
      echo ">> mdc25-planaria-2d: 32,000 training and 4,000 test planes"
      reproduces overlap-planaria overlap-audit --root "$EXT" --dataset mdc25-planaria-2d --show all || return 1
    fi
  else
    echo "z context checked end to end; the Planaria data check skipped (tools/fetch_ext.sh mdc25-planaria)"
    return 77
  fi
}

gate_56() {   # z-vs-slice (brick 56: z context against per slice, pre-registered in PATHWAY.md, e8f6e01, with the note of 2026-12-04)
  test_gate 56-z-vs-slice || return 1
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local t="$LOG_DIR/z-vs-slice" short block rho blind want guard=pass routing reach val verdicts d v marker tblock tverdicts have a b
  mkdir -p "$t"
  # The guard (before any arm trained): each set's verdict line follows its background row (rho_z <= 0.10), and the blind
  # rho_z beside it, which Noise2Void's adoption also needs at most 0.10.
  for short in tribolium planaria; do
    block="$(recorded_block z-guard-$short)"
    [[ -n "$block" ]] || { echo ">> docs/RESULTS.md needs the z-guard-$short block"; return 1; }
    rho="$(awk '$1 == "background" { print $3 }' <<<"$block")"
    blind="$(sed -n 's/^blind z check (noisy volumes only): median \(-\{0,1\}[0-9.]*\) over .*/\1/p' <<<"$block")"
    want="guard (background, pre-registered for brick 56): rho_z $rho $(awk -v r="$rho" 'BEGIN { print (r <= 0.10 ? "<= 0.10: passes" : "> 0.10: fails") }')"
    grep -qxF "$want" <<<"$block" || { echo ">> z-guard-$short: the guard line doesn't follow its background row (rho_z $rho)"; return 1; }
    [[ -n "$blind" ]] || { echo ">> z-guard-$short: no blind z check"; return 1; }
    awk -v r="$rho" -v b="$blind" 'BEGIN { exit !(r <= 0.10 && b <= 0.10) }' || guard=fail
    echo ">> guard on $short: rho_z $rho, blind $blind"
  done
  # The overlap audit (brick 55): each block's counts follow its own listed pairs, and the test patches it doesn't list are
  # the non-overlapping reading's (143 on Tribolium, 242 on Planaria).
  for short in tribolium planaria; do
    block="$(recorded_block overlap-$short)"
    [[ -n "$block" ]] || { echo ">> docs/RESULTS.md needs the overlap-$short block"; return 1; }
    have="$(awk 'NR == 1 { for (i = 1; i <= NF; i++) { if ($i == "of") { n = $(i - 1); total = $(i + 1) } if ($i == "test–training") p = substr($(i - 1), 2) } next }
      /^  [^ ]+ ~ / { pairs++; seen[$1] = 1 }
      END { k = 0; for (x in seen) k++; print (n == k && p == pairs ? total - k : "inconsistent") }' <<<"$block")"
    want=143; [[ $short == planaria ]] && want=242
    [[ "$have" == "$want" ]] || { echo ">> overlap-$short: its listed pairs give '$have' non-overlapping test patches, not $want"; return 1; }
  done
  echo ">> overlap audits: 143 and 242 non-overlapping test patches, as their listed pairs give"
  # Routing, recorded before any score was read: a set's Z0r trains where its per-slice runs sent training slices to the
  # independent-noise network (fewer than all flagged), and the retrained Z0 equals part B's.
  routing="$(recorded_block z-routing)"
  [[ -n "$routing" ]] || { echo ">> docs/RESULTS.md needs the z-routing block"; return 1; }
  reach="$(awk '/noise check: / { s = $1; for (i = 1; i <= NF; i++) if ($i == "of") { if ($(i - 1) + 0 < $(i + 1) + 0) r[s] = 1; seen[s] = 1 } }
    END { out = ""; split("tribolium planaria", order, " ")
          for (k = 1; k <= 2; k++) if (order[k] in r) out = out (out == "" ? "" : " ") order[k]
          print (out == "" ? "no set" : out) }' <<<"$routing")"
  grep -qxF "Z0r trains on: $reach" <<<"$routing" || { echo ">> z-routing: its noise-check lines say Z0r trains on '$reach'"; return 1; }
  grep -q "^Z0 retrain (tribolium, seed 2027) equals part B's: content hash " <<<"$routing" || { echo ">> z-routing: the Z0 retrain must equal part B's"; return 1; }
  echo ">> routing: Z0r trains on $reach; the Z0 retrain equals part B's"
  # Validation: every mean, difference, bar and verdict recomputed; Z0r rows exactly where it trained.
  val="$(recorded_block z-validation)"
  [[ -n "$val" ]] || { echo ">> docs/RESULTS.md needs the z-validation block"; return 1; }
  verdicts="$(awk -f tools/experiments/z_check.awk <<<"$val" 2>&1)" || { echo ">> z-validation: $verdicts"; return 1; }
  for short in tribolium planaria; do
    have=no; grep -q "^$short  *Z0R " <<<"$val" && have=yes
    want=no; [[ " $reach " == *" $short "* ]] && want=yes
    [[ $have == "$want" ]] || { echo ">> z-validation: Z0R rows on $short: $have, the routing says $want"; return 1; }
  done
  # Test: only for a decision that passed validation, both readings must pass (owner, 2026-12-04); each verdict marker and
  # info's volume default follow.
  tblock="$(recorded_block z-test)"
  tverdicts=""
  if [[ -n "$tblock" ]]; then tverdicts="$(awk -f tools/experiments/z_check.awk <<<"$tblock" 2>&1)" || { echo ">> z-test: $tverdicts"; return 1; }; fi
  local -A dflt=()
  for d in noise2void supervised; do
    v="$(awk -v d="$d" '$1 == d { print $2 }' <<<"$verdicts")"
    [[ -n "$v" ]] || { echo ">> z-validation has no verdict for $d"; return 1; }
    have="$(awk -v d="$d" '$1 == d { print $2 }' <<<"$tverdicts")"
    if [[ $v == fail ]]; then
      [[ -z "$have" ]] || { echo ">> $d failed validation, so its test must not have been used"; return 1; }
      want=not-adopted
    else
      [[ -n "$have" ]] || { echo ">> $d passed validation: z-test must hold its verdict"; return 1; }
      want="$have"
    fi
    [[ $d == noise2void && $want == adopted && $guard != pass ]] && { echo ">> Noise2Void can't be adopted without both guards and blind checks"; return 1; }
    marker="$(sed -n "s/.*<!-- z-verdict-$d: \([a-z-]*\) -->.*/\1/p" docs/RESULTS.md)"
    [[ "$marker" == "$want" ]] || { echo ">> $d: RESULTS.md says '${marker:-nothing}', its blocks give '$want'"; return 1; }
    dflt[$d]=per-slice; [[ $want == adopted ]] && dflt[$d]=z-context
    echo ">> $d: validation $v, ${have:+test $have, }verdict $want"
  done
  have="$(dotnet "$CLI_DLL" info --default-volume)" || return 1
  [[ "$have" == "n2v=${dflt[noise2void]} supervised=${dflt[supervised]}" ]] \
    || { echo ">> info --default-volume says '$have'; the verdicts give n2v=${dflt[noise2void]} supervised=${dflt[supervised]}"; return 1; }
  echo ">> train on volumes: $have"
  # With the data and the runs: the blocks reproduce, Z0's retrain is bit-identical, every run is what its arm says,
  # z-eval equals ext-eval slice for slice on Z0's Tribolium validation patches (and part B's scores on test, if Z0 ran
  # there), and Z1's seed-2026 Planaria validation rescores to the same bits.
  local need s seed arm f info runs=0
  for need in "$EXT/mdc25-tribolium-2d/.complete" "$EXT/mdc25-planaria-2d/.complete" runs/b56/routing.txt runs/b56/retrain.txt \
              runs/b56/val/s2026/z1_planaria.slices.tsv; do
    [[ -f "$need" ]] || { echo "verdicts checked; reproduction skipped (needs data/ext and runs/b56)"; return 77; }
  done
  reproduces z-guard-tribolium noise-residual --root "$EXT" --along z --dataset mdc25-tribolium-2d || return 1
  reproduces z-guard-planaria noise-residual --root "$EXT" --along z --dataset mdc25-planaria-2d || return 1
  [[ "$routing" == "$(cat runs/b56/routing.txt runs/b56/retrain.txt)" ]] || { echo ">> z-routing differs from runs/b56"; return 1; }
  a="$(dotnet "$CLI_DLL" info --weights runs/b44/seeds/s2027/dora_mdc25-tribolium-2d.bin | grep '^content hash')"
  b="$(dotnet "$CLI_DLL" info --weights runs/b56/tribolium/s2027/z0_retrain.bin | grep '^content hash')"
  [[ -n "$a" && "$a" == "$b" ]] || { echo ">> the Z0 retrain's content hash differs from part B's: $a vs $b"; return 1; }
  [[ "$val" == "$(python3 -I tools/experiments/z_reading.py validation runs/b56/val)" ]] || { echo ">> z-validation differs from a fresh reading of runs/b56/val"; return 1; }
  if [[ -n "$tblock" ]]; then
    [[ "$tblock" == "$(python3 -I tools/experiments/z_reading.py test runs/b56/test docs/RESULTS.md)" ]] || { echo ">> z-test differs from a fresh reading of runs/b56/test"; return 1; }
  fi
  for short in tribolium planaria; do
    for seed in 2026 2027 2028; do
      for arm in z1 s0 s1 z0r $([[ $short == planaria ]] && echo z0); do
        f="runs/b56/$short/s$seed/$arm.bin"
        [[ $arm == z0r && " $reach " != *" $short "* ]] && { [[ ! -e "$f" ]] || { echo ">> $f exists, but Z0r doesn't train on $short"; return 1; }; continue; }
        info="$(dotnet "$CLI_DLL" info --weights "$f")" || return 1
        case $arm in
          z1|s1) [[ "$info" == *"3 input slices along Z"* ]] ;;
          *) [[ "$info" != *"along Z"* ]] ;;
        esac || { echo ">> $f: its input doesn't match arm $arm"; return 1; }
        case $arm in
          s0|s1) grep -q "^provenance *: Supervised on " <<<"$info" ;;
          *) grep -q "^provenance *: Noise2Void on " <<<"$info" ;;
        esac || { echo ">> $f: its training mode doesn't match arm $arm"; return 1; }
        runs=$((runs + 1))
      done
    done
  done
  echo ">> $runs runs match their arms"
  dotnet "$CLI_DLL" z-eval --root "$EXT" --dataset mdc25-tribolium-2d --split validation --seed 2026 --weights runs/scoreboard/dora_mdc25-tribolium-2d.bin \
    --scores "$t/z0.tsv" >/dev/null || return 1
  dotnet "$CLI_DLL" ext-eval --root "$EXT" --dataset mdc25-tribolium-2d --split validation --seed 2026 --weights runs/scoreboard/dora_mdc25-tribolium-2d.bin \
    --scores "$t/ext.tsv" >/dev/null || return 1
  [[ "$(awk -F'\t' 'NR > 1 { print $1, $4, $5 }' "$t/z0.tsv" | sort)" == "$(awk -F'\t' 'NR > 1 { print $1, $2, $4 }' "$t/ext.tsv" | sort)" ]] \
    || { echo ">> z-eval and ext-eval differ on Z0's seed-2026 Tribolium validation slices"; return 1; }
  echo ">> z-eval equals ext-eval on all of Z0's seed-2026 Tribolium validation slices"
  if [[ -f runs/b56/test/s2026/z0_tribolium.slices.tsv ]]; then
    for seed in 2026 2027 2028; do
      [[ "$(awk -F'\t' 'NR > 1 { print $1, $4, $5 }' "runs/b56/test/s$seed/z0_tribolium.slices.tsv" | sort)" \
         == "$(awk -F'\t' 'NR > 1 { print $1, $2, $4 }' "runs/b44/seeds/scores/s$seed/dora_mdc25-tribolium-2d.tsv" | sort)" ]] \
        || { echo ">> Z0's seed-$seed Tribolium test scores differ from part B's"; return 1; }
    done
    echo ">> Z0's Tribolium test scores equal part B's at all three seeds"
  fi
  dotnet "$CLI_DLL" z-eval --root "$EXT" --dataset mdc25-planaria-2d --split validation --seed 2026 --weights runs/b56/planaria/s2026/z1.bin \
    --scores "$t/z1.tsv" --patches "$t/z1p.tsv" >/dev/null || return 1
  cmp -s "$t/z1.tsv" runs/b56/val/s2026/z1_planaria.slices.tsv && cmp -s "$t/z1p.tsv" runs/b56/val/s2026/z1_planaria.patches.tsv \
    || { echo ">> Z1's seed-2026 Planaria validation doesn't rescore to the same bits"; return 1; }
  echo ">> brick 56's blocks reproduce and Z1's seed-2026 Planaria validation rescores to the same bits"
}

# methods_paragraph <report.html>: the report's Methods paragraph (brick 53) as plain text, or nothing.
gate_57() {   # trace (brick 57: every layer's output exported for the Bio-Dora probing study; owner, 2026-12-09)
  test_gate 57-trace || return 1
  dotnet build tools/DoraBio.Cli -c Release >/dev/null || return 1
  local t="$LOG_DIR/trace" f code msg args
  mkdir -p "$t"
  # Matched pairs: one scene under independent and correlated noise, float32, the truth beside them, the same names.
  dotnet "$CLI_DLL" synth --out "$t/pairs" --count 2 --size 64 --noise-pair --rho-x 0.6 --puncta 80 >/dev/null || return 1
  for f in independent correlated clean; do
    [[ -f "$t/pairs/$f/pair_001.tif" ]] || { echo ">> synth --noise-pair must write $f/pair_001.tif"; return 1; }
  done
  cmp -s "$t/pairs/independent/pair_000.tif" "$t/pairs/correlated/pair_000.tif" && { echo ">> rho 0.6 must change the noise"; return 1; }
  # The bundled model (dilated) traces a folder, one folder per image, the same bytes twice; an untrained U-Net from
  # init (N2V2's) traces one image. An independent reader checks both.
  dotnet "$CLI_DLL" trace --weights godot/models/dora_bio_weights.bin --in "$t/pairs/correlated" --out "$t/a" >/dev/null || return 1
  dotnet "$CLI_DLL" trace --weights godot/models/dora_bio_weights.bin --in "$t/pairs/correlated" --out "$t/b" >/dev/null || return 1
  diff -r "$t/a" "$t/b" >/dev/null || { echo ">> two traces of the same inputs must be byte-identical"; return 1; }
  dotnet "$CLI_DLL" init --out "$t/unet.bin" --seed 3 >/dev/null || return 1
  dotnet "$CLI_DLL" trace --weights "$t/unet.bin" --in "$t/pairs/independent/pair_000.tif" --out "$t/u" >/dev/null || return 1
  grep -q '"name": "final"' "$t/u/trace.json" || { echo ">> a U-Net's trace must name its final layer"; return 1; }
  python3 -I tools/ci/check_trace.py "$t/a/pair_000" "$t/a/pair_001" "$t/u" || return 1
  echo ">> synth --noise-pair and trace: dilated and U-Net traces read by an independent reader, two runs byte-identical"
  # Misuses exit 2 in plain words, writing nothing.
  dotnet "$CLI_DLL" synth --out "$t/odd" --count 1 --width 63 --height 64 --noise-pair --rho-x 0.3 >/dev/null || return 1
  local -a refusals=(
    "trace --weights godot/models/dora_bio_weights.bin --in $t/pairs/correlated/pair_000.tif --out $t/x --plane 1|--plane 1 is past the last"
    "trace --weights $t/unet.bin --in $t/odd/correlated/pair_000.tif --out $t/x|multiples of 4"
    "trace --weights godot/models/dora_bio_weights.bin --in $t/missing.tif --out $t/x|no such file or folder"
    "trace --in $t/pairs/correlated --out $t/x|--weights"
    "synth --out $t/x --noise-pair --rho-x 1|must lie in [0, 1)"
    "synth --out $t/x --cells -1|must be 0 or more"
  )
  for args in "${refusals[@]}"; do
    code=0; msg="$(dotnet "$CLI_DLL" ${args%%|*} 2>&1)" || code=$?
    [[ $code -eq 2 && "$msg" == *"${args#*|}"* ]] || { echo ">> dora-bio ${args%%|*} must exit 2 saying '${args#*|}', got $code: $msg"; return 1; }
  done
  [[ ! -e "$t/x" ]] || { echo ">> a refused run must write nothing"; return 1; }
  echo ">> ${#refusals[@]} misuses exit 2 in plain words, writing nothing"
}

methods_paragraph() {
  python3 -I -c 'import html, re, sys
m = re.search(r"<p id=\"methods\" class=\"methods\">([^<]*)</p>", open(sys.argv[1], encoding="utf-8").read())
print(html.unescape(m.group(1)) if m else "")' "$1"
}

# recorded_block <marker>: the contents of the ```text block between <!-- marker --> and <!-- /marker --> in RESULTS.md.
recorded_block() { sed -n "/<!-- $1 -->/,/<!-- \/$1 -->/p" docs/RESULTS.md | sed '1,2d;$d' | sed '$d'; }

# reproduces <marker> <cli args...>: the recorded block is the verbatim output of `dora-bio <cli args...>`, and a
# fresh run must print exactly the same.
reproduces() {
  local marker="$1" recorded fresh; shift
  recorded="$(recorded_block "$marker")"
  [[ -n "$recorded" ]] || { echo ">> no <!-- $marker --> block in docs/RESULTS.md"; return 1; }
  fresh="$(dotnet "$CLI_DLL" "$@")" || return 1
  if [[ "$recorded" != "$fresh" ]]; then
    echo ">> RESULTS.md block '$marker' differs from a fresh run:"; diff <(echo "$recorded") <(echo "$fresh") | head -20; return 1
  fi
  echo ">> RESULTS.md block '$marker' reproduces exactly"
}

# ---- gate self-test ---------------------------------------------------------
# A gate that can't fail proves nothing. For each gate that has code of its own, plant one known bug in a fresh scratch copy of
# this folder and check that exactly that gate turns red. Mutations are exact string replacements that must
# match once. If the code moves on and a mutation no longer applies, the self-test fails and says so.
MUTATIONS=(
  # gate | file | text to find | replacement ("<DELETE-FILE>" deletes the file)
  $'0|tests/DoraBio.Core.Tests/DataTests.cs|[Trait(Bricks.Trait, Bricks.Data)]\n|'
  $'0|src/DoraBio.Core/Data/GrayImage.cs|    /// <summary>Width in pixels (number of columns).</summary>\n|'
  '1|src/DoraBio.Core/Nn/ConvLayer.Blocked.cs|gradients[BiasOffset + oc] += Simd.Sum(gradOutput.Slice(oc * plane, plane));|gradients[BiasOffset + oc] += 1.1f * Simd.Sum(gradOutput.Slice(oc * plane, plane));'
  '2|src/DoraBio.Core/Data/Dihedral.cs|(a, b) = (b, last - a);|(a, b) = (b, a);'
  '3|src/DoraBio.Core/IO/PngDecoder.cs|3 => (a + b) >> 1,|3 => (a + b + 1) >> 1,'
  '4|src/DoraBio.Core/TiledInference.cs|margin = RoundUp(net.Config.ReceptiveRadius, align);|margin = RoundUp(net.Config.ReceptiveRadius, align) - 1;'
  '5|src/DoraBio.Core/Training/Trainer.cs|old * cfg.LearningRateDecay|old / cfg.LearningRateDecay'
  '5|src/DoraBio.Core/Training/ValidationSet.cs|        var pool = _pool!;|        var pool = new WorkspacePool(net);'
  '6|godot/samples/synthetic_cells.tif||<DELETE-FILE>'
  $'7|godot/scripts/DoraBioBridge.cs|    /// <summary>True while a denoise, adapt or training job runs. Only one job runs at a time.</summary>\n|'
  '11|tools/fetch_fmd.sh|d7a14d3be17368dbfe24a5cfe8ed0d40d403d7902d70fe914d04303e4aa8f2f6"|"'
  '12|src/DoraBio.Core/Data/FmdDataset.cs|public IReadOnlyCollection<int> ExcludedFovs { get; init; } = [FmdDataset.TestFov];|public IReadOnlyCollection<int> ExcludedFovs { get; init; } = [];'
  '13|docs/RESULTS.md||<DELETE-FILE>'
  '14|src/DoraBio.Core/NoiseDiagnostics.cs|b = r[(y + dy) * TileSize + x + dx];|b = r[(y + dy) * TileSize + x];'
  '15|src/DoraBio.Core/Data/BlindSpot.cs|do q = rng.Next(plane); while (hidden[q]);|q = rng.Next(plane);'
  '16|src/DoraBio.Core/Data/Anscombe.cs|- 11 / (8 * d * d)|- 11 / (8 * d)'
  '17|src/DoraBio.Core/NoiseCalibration.cs|double gain = sxx > 0 ? sxy / sxx : 0;|double gain = sxx > 0 ? 0.8 * sxy / sxx : 0;'
  '18|src/DoraBio.Core/Nn/Resample.cs|float v = 0.25f * g[x];|float v = 0.5f * g[x];'
  '19|src/DoraBio.Core/Nn/DenoisingNet.UNet.cs|Simd.Axpy(1f, ws.SkipGrad[l].AsSpan(0, gOut.Length), gOut);|Simd.Axpy(0f, ws.SkipGrad[l].AsSpan(0, gOut.Length), gOut);'
  $'20|src/DoraBio.Core/TiledInference.cs|        tileCore = RoundUp(tileCore, align);\n|'
  '21|src/DoraBio.Core/Nn/DenoisingNet.cs|public static NetConfig Default => new(24, [1, 2, 4, 8, 4, 2, 1]);|public static NetConfig Default => UNet();'
  '22|src/DoraBio.Core/PerformanceBench.cs|? "unet" : "dilated";|? "u-net" : "dilated";'
  '23|src/DoraBio.Core/Nn/ConvLayer.Blocked.cs|a7 += new Vector<float>(Unsafe.Add(ref weights, t + 7 * ic9)) * v;|a7 += new Vector<float>(Unsafe.Add(ref weights, t + 6 * ic9)) * v;'
  '24|src/DoraBio.Core/Nn/DenoisingNet.cs|    internal bool ReferenceKernels { get; set; }|    internal bool ReferenceKernels { get; set; } = true;'
  '25|docs/RESULTS.md|<!-- q1-verdict: not-adopted -->|<!-- q1-verdict: adopted -->'
  '26|src/DoraBio.Core/IO/TiffStack.cs|_pointerAt = ifdOffset + ifd.Length - 4;|_pointerAt = 4;'
  '27|docs/RESULTS.md|<!-- q10-verdict: not-adopted -->|<!-- q10-verdict: adopted -->'
  '28|src/DoraBio.Core/BatchDenoising.cs|var result = denoiser.Denoise(raw, null, baseline is not null, cancellation, correlated);
            output.Append(result.Output);|var result = denoiser.Denoise(raw, null, baseline is not null, cancellation, correlated);
            output.Append(raw);'
  '28|src/DoraBio.Core/BatchDenoising.cs|        GC.Collect();|'
  '29|src/DoraBio.Core/Nn/DenoisingNet.Film.cs|gradients[FilmW1 + i] += dHidden[i] * ws.Condition;|gradients[FilmW1 + i] += dHidden[i];'
  '29|docs/RESULTS.md|<!-- q13-verdict: not-adopted -->|<!-- q13-verdict: adopted -->'
  '30|src/DoraBio.Core/Data/ExtDatasets.cs|.Where(n => !clean.Contains(n)).ToList();|.Where(n => false).ToList();'
  '31|src/DoraBio.Core/ExtBenchmark.cs|double a = var > 0 ? cov / var : 0, b = mr - a * mx;|double a = 1, b = mr - a * mx;'
  '31|docs/RESULTS.md|<!-- q18-verdict: not-competitive -->|<!-- q18-verdict: competitive -->'
  '32|src/DoraBio.Core/Fidelity.cs|double logGain = mo - mr;|double logGain = 0;'
  '32|docs/RESULTS.md|1.02 / 3.9% / 58.3% / 71.5%|1.02 / 3.9% / 58.3% / 75.1%'
  '33|src/DoraBio.Core/Data/ExtDatasets.cs|public static List<FmdDataset.PlannedPair> ValidationPlan(string root, ExtDataset dataset, int seed, double fraction = 0.2)|public static List<FmdDataset.PlannedPair> ValidationPlan(string root, ExtDataset dataset, int seed, double fraction = 0.25)'
  '33|docs/RESULTS.md|<!-- q12-verdict: not-adopted -->|<!-- q12-verdict: adopted -->'
  '34|src/DoraBio.Core/IO/ImageStack.cs|return Compact("TZC", [frames, slices, channels], StackMetadata.ImageJ);|return Compact("CZT", [channels, slices, frames], StackMetadata.ImageJ);'
  '34|src/DoraBio.Core/IO/TiffCodec.cs|long field = entryAt + 4 + ValueSize;|long field = entryAt + 8;'
  '34|tools/ext_manifest.json|"licence": "CC-BY-SA-4.0", "use": "eval-only"|"licence": "CC-BY-SA-4.0", "use": "train"'
  '35|src/DoraBio.Core/Training/Trainer.cs|double primary = cfg.Selection == ValidationSignal.Loss ? -score.Loss : score.Psnr ?? -score.Loss;|double primary = score.Psnr ?? -score.Loss;'
  '35|src/DoraBio.Core/Training/Trainer.cs|if (bestEpoch > 0 && !cfg.KeepLastEpoch)|if (bestEpoch > 0)'
  '36|src/DoraBio.Core/Nn/ConvLayer.Wide.cs|int t1 = d, t2 = 2 * d, t3 = d * pw,|int t1 = 2 * d, t2 = d, t3 = d * pw,'
  '36|src/DoraBio.Core/Nn/ConvLayer.Wide.cs|        int t0 = 2 * d * gw + 2 * d, t1 = 2 * d * gw + d,|        int t0 = 2 * d * gw + d, t1 = 2 * d * gw + 2 * d,'
  '37|src/DoraBio.Core/NoiseDiagnostics.cs|double mid = 0.5 * (independent.Max() + correlated.Min());|double mid = independent.Max();'
  '37|docs/RESULTS.md|<!-- q19-verdict: not-adopted -->|<!-- q19-verdict: adopted -->'
  '37|src/DoraBio.Core/Training/RoutedNoise2Void.cs|(verdicts[i] == true ? correlated : independent)|(verdicts[i] != false ? correlated : independent)'
  '37|docs/RESULTS.md|<!-- q20-verdict: adopted -->|<!-- q20-verdict: not-adopted -->'
  '38|src/DoraBio.Core/Data/ExtDatasets.cs|int split = stem.IndexOf("__", StringComparison.Ordinal);|int split = -1;'
  '38|src/DoraBio.Core/FmdBenchmark.cs|clipped.Pixels[i] = (float)Math.Clamp(output.Pixels[i], 0, DataRange);|clipped.Pixels[i] = output.Pixels[i];'
  '38|docs/RESULTS.md|<!-- sb-next-brick: noise2noise -->|<!-- sb-next-brick: n2v2 -->'
  '39|src/DoraBio.Core/Data/Sequences.cs|            if (i < 0) i = -i;|            if (i < 0) i = 0;'
  '39|src/DoraBio.Core/Nn/DenoisingNet.cs|if (!Config.SkipsCentre) return input.Slice(Config.CenterFrame * plane, plane);|if (!Config.SkipsCentre) return input.Slice(0, plane);'
  '39|src/DoraBio.Core/BatchDenoising.cs|Func<int, GrayImage> read = window is null ? input.ReadPlane : window.Get;|var cache = new Dictionary<int, GrayImage>(); Func<int, GrayImage> read = window is not null ? window.Get : i => cache.TryGetValue(i, out var hit) ? hit : cache[i] = input.ReadPlane(i);'
  '38|src/DoraBio.Core/NoiseResidual.cs|private static readonly (int Dx, int Dy)[] Offsets = [(1, 0), (0, 1), (2, 0), (0, 2)];|private static readonly (int Dx, int Dy)[] Offsets = [(0, 1), (1, 0), (2, 0), (0, 2)];'
  '40|src/DoraBio.Core/Data/PatchSampler.cs|            // The frame is the target only: nothing of it goes into the input.|            _noisyPatch.CopyTo(input);'
  '40|src/DoraBio.Core/Nn/DenoisingNet.cs|for (int i = 0; i < plane; i++) mean[i] = 0.5f * (before[i] + after[i]);|for (int i = 0; i < plane; i++) mean[i] = after[i];'
  '40|src/DoraBio.Core/SequenceBenchmark.cs|change[i] = MathF.Abs(current[i] - 0.5f * (before[i] + after[i]));|change[i] = MathF.Abs(current[i] - before[i]);'
  '40|src/DoraBio.Core/Data/Sequences.cs|        return [window[0], window[2]];|        return [window[0], window[1]];'
  '40|docs/RESULTS.md|<!-- tl-adopted: skip-centre -->|<!-- tl-adopted: n2n -->'
  '40|docs/RESULTS.md|<!-- tl-default: none -->|<!-- tl-default: skip-centre -->'
  '41|src/DoraBio.Core/Data/TimeAxis.cs|        for (int k = layout.Axes.Length - 1; k > a; k--) stride *= layout.Shape[k];
        int n = layout.Shape[a], t = page / stride % n;|        int n = layout.Shape[a], t = page / stride % n;'
  '41|src/DoraBio.Core/Data/DatasetLoader.cs|        if (!stackFormat) return [ImageLoader.Load(file)];|        return [ImageLoader.Load(file)];'
  '41|src/DoraBio.Core/BatchDenoising.cs|        return (2 * flagged > samples, flagged, samples);|        return (flagged > 0, flagged, samples);'
  '41|src/DoraBio.Core/PipelineRequests.cs|Subset, Init, InitNet, Condition|Subset, Init, Condition'
  '41|src/DoraBio.Core/Pipeline.cs|if (r.InitNet is { } given) net = given.Clone();|if (r.InitNet is { } given) net = given;'
  '41|src/DoraBio.Core/IO/WeightsFile.cs|SHA256.HashData(Serialize(net, "", DateTime.UnixEpoch))|SHA256.HashData(Serialize(net, "", DateTime.UtcNow))'
  '41|src/DoraBio.Core/IO/ImageStack.cs|layout.Source == StackMetadata.OmeXml && layout.PlaneCount > 1 && axes is null|layout.Source == StackMetadata.OmeXml && layout.PlaneCount > 99 && axes is null'
  '41|src/DoraBio.Core/IO/Lzw.cs|if (next >= (1 << width) - 1 && width < MaxWidth)|if (next >= (1 << width) && width < MaxWidth)'
  '41|src/DoraBio.Core/IO/ImageStack.cs|            StackMetadata.ImageJ => _tiff?.Description,|            StackMetadata.ImageJ => software,'
  '41|src/DoraBio.Core/IO/ImageStack.cs|            if (root.EnumerateObject().All(p => p.Name is "shape" or "axes")) return description;|            return description;'
  '41|src/DoraBio.Core/IO/TiffStack.cs|_tags?.Resolution is { } resolution ? new TiffPageTags { Resolution = resolution } : null;|null;'
  '41|src/DoraBio.Core/IO/ImageStack.cs|axes = layout.Axes + "YX" });|axes = "I" + "YX" });'
  '41|src/DoraBio.Core/ResidualCheck.cs|= Byte(0.5 + (raw.Pixels[i] - denoised.Pixels[i]) / (2 * bound));|= Byte((raw.Pixels[i] - denoised.Pixels[i]) / (2 * bound));'
  '41|src/DoraBio.Core/ResidualCheck.cs|double bound = Math.Max(Normalization.Quantile(magnitude, 0.99), 1e-12);|double bound = Math.Max(magnitude[^1], 1e-12);'
  '41|src/DoraBio.Core/ResidualCheck.cs|public double NetChange => _raw == 0 ? 0 : _r / _raw;|public double NetChange => _raw == 0 ? 0 : -_r / _raw;'
  '42|src/DoraBio.Core/StackViewer.cs|_denoised is { } r ? Normalization.Apply(r.ReadPage(Check(plane)), Map) : null;|_denoised is { } r ? Normalization.Apply(r.ReadPage(Check(plane)), Normalization.FromPercentiles(r.ReadPage(Check(plane)).Pixels)) : null;'
  '42|src/DoraBio.Core/RoutedAdaptation.cs|bool second = correlated && _correlated is not null;|bool second = _correlated is not null;'
  '42|src/DoraBio.Core/Pipeline.cs|onProgress?.Invoke(++planesDone, total);|onProgress?.Invoke(planesDone, total);'
  '42|src/DoraBio.Core/StackViewer.cs|if (string.Equals(System.IO.Path.GetFullPath(input), System.IO.Path.GetFullPath(target), comparison))|if (string.Equals(System.IO.Path.GetFullPath(input), System.IO.Path.GetFullPath(target) + "~", comparison))'
  '43|src/DoraBio.Core/PairCheck.cs|return e * e - n * n / 2;|return e * e - n * n / 4;'
  '43|src/DoraBio.Core/PairCheck.cs|return (mean, Math.Sqrt(ss / (Lattices - 1)) / Math.Sqrt(Lattices));|return (mean, Math.Sqrt(ss / (Lattices - 1)));'
  '43|src/DoraBio.Core/PairCheck.cs|return den == 0 ? 0 : 0.5 * (minus - plus) / den;|return 0;'
  '43|src/DoraBio.Core/PairCheck.cs|"NOTE: this check failed its pre-registered test on FMD|"NOTE: this check passed its pre-registered test on FMD'
  '43|tools/fiji/DORA_Denoise.ijm|said = exec(dora, "denoise", "--errors-to-stdout", "--weights", weights, "--in"|said = exec(dora, "denoise", "--weights", weights, "--in"'
  '44|src/DoraBio.Core/HarmBenchmark.cs|public static int AllowedHarmed(int count) => count * 5 / 48;|public static int AllowedHarmed(int count) => count * 6 / 48;'
  '44|src/DoraBio.Core/SeedBootstrap.cs|[12.706, 4.303, 3.182,|[12.706, 2.920, 3.182,'
  '44|src/DoraBio.Core/SeedBootstrap.cs|new(bootstrap.Mean, Math.Min(bootstrap.Low, seedT.Low), Math.Max(bootstrap.High, seedT.High));|new(bootstrap.Mean, Math.Max(bootstrap.Low, seedT.Low), Math.Min(bootstrap.High, seedT.High));'
  '44|src/DoraBio.Core/Data/ExtDerived.cs|int test = (ordered.Count + 5) / 6;|int test = ordered.Count / 6;'
  '44|docs/RESULTS.md|<!-- b44-warning: not-shipped -->|<!-- b44-warning: shipped -->'
  '45|src/DoraBio.Core/PosteriorBlend.cs|double yOrig = yNorm.Pixels[i] * scale + map.Low;|double yOrig = yNorm.Pixels[i];'
  '45|src/DoraBio.Core/PosteriorBlend.cs|for (int i = 0; i < n; i++) prior[i] = Math.Max(0f, prior[i] - noiseVariance[i]);|for (int i = 0; i < n; i++) prior[i] = Math.Max(0f, prior[i]);'
  '45|src/DoraBio.Core/PosteriorBlend.cs|for (int d = -r; d <= r; d++) s += src[yy * w + Mirror(xx + d, w)];|for (int d = -r; d < r; d++) s += src[yy * w + Mirror(xx + d, w)];'
  '45|src/DoraBio.Core/BlendBenchmark.cs|return sorted[sorted.Length - allowed - 1];|return sorted[sorted.Length - allowed];'
  '45|docs/RESULTS.md|<!-- q3-verdict: not-adopted -->|<!-- q3-verdict: adopted -->'
  '45|docs/RESULTS.md|<!-- q3-trust: not-shipped -->|<!-- q3-trust: shipped -->'
  '46|src/DoraBio.Core/Nn/DenoisingNet.cs|            if (direct) { residual.CopyTo(output); return; }|'
  '46|src/DoraBio.Core/Nn/DenoisingNet.cs|gradResidual[i] = 2f * scale * m * diff;|gradResidual[i] = -2f * scale * m * diff;'
  '46|src/DoraBio.Core/Nn/DenoisingNet.UNet.cs|                MaskRelu(gOut, ws.Activations[Enc(l, 1)]);|                if (HasSkip(l)) MaskRelu(gOut, ws.Activations[Enc(l, 1)]);'
  '46|src/DoraBio.Core/IO/WeightsFile.cs|: UsesN2v2Format(net.Config) ? N2v2Format|: false ? N2v2Format'
  '46|src/DoraBio.Core/Data/BlindSpot.cs|if (lossMask[ny * size + nx] != 0f) continue;   // another blind spot: hidden, never a source|'
  '46|src/DoraBio.Core/Data/BlindSpot.cs|if (hidden[ny * size + nx]) continue;   // under a footprint: never a source|'
  '46|src/DoraBio.Core/Data/BlindSpot.cs|return n % 2 == 1 ? values[n / 2] : 0.5f * (values[n / 2 - 1] + values[n / 2]);|return values[n / 2];'
  '46|src/DoraBio.Core/Training/ValidationSet.cs|                replacement: config.Replacement);|                replacement: BlindSpotReplacement.Neighbour);'
  '46|src/DoraBio.Core/Training/RoutedNoise2Void.cs|return new(NoiseKind.Independent, n2v2UNet ? NetConfig.N2v2(unet) : unet,|return new(NoiseKind.Independent, unet,'
  '46|tools/DoraBio.Cli/Program.cs|if (unet is null) return o.Has("n2v2-unet") ? true : null;|if (unet is null) return null;'
  '46|tools/DoraBio.Cli/Program.cs|"residual" => false,|"residual" => true,'
  '47|docs/RESULTS.md|<!-- n2v2-verdict: not-adopted -->|<!-- n2v2-verdict: adopted -->'
  '47|src/DoraBio.Core/Recipes.cs|public static readonly string DefaultN2vUNet = "n2v2";|public static readonly string DefaultN2vUNet = "residual";'
  '47|docs/RESULTS.md|27.3362  27.2986|27.3362  27.3986'
  '47|tools/experiments/n2v2_test_check.awk|c[2] = fid[arm, 5] - fid["B0", 5] >= -2.0 - 1e-9|c[2] = fid[arm, 5] - fid["B0", 5] >= -4.0 - 1e-9'
  '47|tools/experiments/n2v2_check.awk|mean[s, arm] - mean[s, "B0"] < -0.10 - 1e-9) ok = 0|mean[s, arm] - mean[s, "B0"] < -5.0) ok = 0'
  '47|tools/DoraBio.Cli/Program.cs|        bool n2v2 = o.Has("n2v2-unet");|        bool n2v2 = false;'
  '47|src/DoraBio.Core/Training/RoutedNoise2Void.cs|var recipe = Independent(new TrainerConfig { Seed = seed }, 1, n2v2UNet, naf);|var recipe = Independent(new TrainerConfig { Seed = seed + 1 }, 1, n2v2UNet, naf);'
  '48|src/DoraBio.Core/Training/WeightAverage.cs|float scale = (float)(1.0 / (1.0 - Math.Pow(Decay, Steps)));|float scale = 1f;'
  '48|src/DoraBio.Core/Training/Trainer.cs|                average?.Update(_net.Parameters);|'
  '48|src/DoraBio.Core/Training/Trainer.cs|            if (average is not null && epoch > 1) Array.Copy(live!, _net.Parameters, live!.Length);   // back to the live weights|'
  '48|src/DoraBio.Core/Pipeline.cs|config = config with { EmaDecay = r.Ema is { } e ? (float)e : n2vMode ? Recipes.DefaultEma : null };|config = config with { EmaDecay = null };'
  '48|src/DoraBio.Core/Recipes.cs|public static readonly float? DefaultEma = null;|public static readonly float? DefaultEma = 0.99f;'
  '48|docs/RESULTS.md|<!-- ema-verdict: not-adopted -->|<!-- ema-verdict: adopted-0.99 -->'
  '48|docs/RESULTS.md|26.7684  0.7778|26.8684  0.7778'
  '48|tools/experiments/ema_check.awk|if (fid[a, 7] - fid["E0", 7] < -1e-9) ok = 0|if (fid[a, 7] - fid["E0", 7] < -2.0) ok = 0'
  '49|src/DoraBio.Core/Nn/NafKernels.cs|(Math.Min(height - 1, y + radius) - Math.Max(0, y - radius) + 1) *|(Math.Min(height - 1, y + radius) - Math.Max(0, y - radius) + 2) *'
  '49|src/DoraBio.Core/Nn/NafKernels.cs|dx[i] += rstd[i] * (dy[i] * g - meanD[i] - xh[i] * meanDx[i]);|dx[i] += rstd[i] * (dy[i] * g - xh[i] * meanDx[i]);'
  '49|src/DoraBio.Core/Nn/NafKernels.cs|acc += new Vector<float>(w[ky * 3 + kx]) * new Vector<float>(src.Slice(kx, lanes));|acc += new Vector<float>(w[kx * 3 + ky]) * new Vector<float>(src.Slice(kx, lanes));'
  '49|src/DoraBio.Core/Nn/DenoisingNet.cs|public static int NafAttentionRadius(int level) => level switch { 0 => 7, 1 => 3, _ => 2 };|public static int NafAttentionRadius(int level) => level switch { 0 => 8, 1 => 3, _ => 2 };'
  '49|src/DoraBio.Core/IO/WeightsFile.cs|: net.Config.IsNaf ? NafFormat|: false ? NafFormat'
  '49|src/DoraBio.Core/Nn/DenoisingNet.Naf.cs|            if (HasSkip(l)) Simd.Axpy(1f, gStacked[(Channels(l + 1) * plane)..], ws.Naf[l].GradOut.AsSpan(0, Channels(l) * plane));|'
  '49|tools/DoraBio.Cli/Program.cs|            Naf = o.Has("naf") ? true : null,|            Naf = null,'
  '50|docs/RESULTS.md|<!-- naf-verdict: not-adopted -->|<!-- naf-verdict: adopted -->'
  '50|docs/RESULTS.md|N1 33 (50 x 122.31 / 186.83)|N1 34 (50 x 122.31 / 186.83)'
  '50|docs/RESULTS.md|chosen arm: N0 (deepbacs-mreb mean 26.7533 dB; no eligible arm is higher)|chosen arm: N2 (deepbacs-mreb mean 26.7533 dB; no eligible arm is higher)'
  '50|tools/experiments/naf_check.awk|if (ok && mean[p, a] > mean[p, chosen]) chosen = a|if (mean[p, a] > mean[p, chosen]) chosen = a'
  '50|src/DoraBio.Core/Recipes.cs|DefaultN2vBlocks = "conv";|DefaultN2vBlocks = "naf";'
  '51|src/DoraBio.Core/Fidelity.cs|spots.Select(s => ((s.X + dx) % width, (s.Y + dy) % height, s.Response)).ToList();|spots.Select(s => (Math.Min(s.X + dx, width - 1), (s.Y + dy) % height, s.Response)).ToList();'
  '51|src/DoraBio.Core/Fidelity.cs|[(0, height / 2), (width / 2, 0), (width / 2, height / 2)];|[(0, height / 2), (width / 2, 0), (width / 3, height / 2)];'
  '51|src/DoraBio.Core/Fidelity.cs|chance[i] = shifted / (double)shifts.Length;|chance[i] = shifted / 2.0;'
  '51|src/DoraBio.Core/Fidelity.cs|public double NetRecall => Recall - ChanceRecall;|public double NetRecall => (Recall - ChanceRecall) / (1 - ChanceRecall);'
  '51|src/DoraBio.Core/Fidelity.cs|for (int i = defined.Count - 2; i >= 0; i--)|for (int i = 0; i <= defined.Count - 2; i++)'
  '51|src/DoraBio.Core/Fidelity.cs|if (defined.All(p => p.Precision > target)) return defined[0].NetRecall;|if (defined.All(p => p.Precision > target)) return defined[^1].NetRecall;'
  '51|src/DoraBio.Core/Fidelity.cs|var spots = Spots(dogOutput, Threshold(median, mad, SweepK[i]));|var spots = Spots(dogOutput, Threshold(median, mad, OperatingK));'
  '51|tools/DoraBio.Cli/Program.cs|if (o.Has("sweep")) return SpotCurveCommand(o, plan, scope, method, label);|if (o.Has("sweep") || o.Has("weights")) return SpotCurveCommand(o, plan, scope, method, label);'
  '52|docs/RESULTS.md|<!-- b2-verdict: adopted -->|<!-- b2-verdict: not-adopted -->'
  '52|docs/RESULTS.md|2028  B2      576    268931  0.745280  0.750381  0.045568  0.747822  0.684422|2028  B2      576    268931  0.745280  0.750381  0.045568  0.747822  0.694422'
  '52|tools/experiments/b2_check.awk|floor = r6(MM2["B0"] - 0.02)|floor = r6(MM2["B0"] - 0.0)'
  '52|src/DoraBio.Core/Pipeline.cs|bool n2v2Unet = r.N2v2Unet ?? (n2vMode && frames == 1 && Recipes.DefaultN2vUNet == "n2v2");|bool n2v2Unet = r.N2v2Unet ?? false;'
  '52|src/DoraBio.Core/Pipeline.cs|if (r.N2v2Unet == true && frames != 1)|if (r.N2v2Unet == true && frames > 3)'
  '53|src/DoraBio.Core/MethodsText.cs|judged {r.Flagged} of them correlated|judged {r.Sampled} of them correlated'
  '53|src/DoraBio.Core/MethodsText.cs|content hash {f.Networks[1].ContentHash}|content hash {f.Networks[0].ContentHash}'
  '53|src/DoraBio.Core/MethodsText.cs|margin = RoundUp(used.ReceptiveRadius, align);|margin = used.ReceptiveRadius;'
  '53|src/DoraBio.Core/MethodsText.cs|with the recorded settings \"{settings}\"|with the recorded settings \"{provenance}\"'
  '53|src/DoraBio.Core/MethodsText.cs|if (f.Planes == 1 && r.Sampled == 1)|if (f.Planes == 1 && r.Sampled == 0)'
  '53|src/DoraBio.Core/MethodsText.cs|string inputName = FileName(f.InputName)|string inputName = f.InputName'
  '53|src/DoraBio.Core/WatchFolder.cs|            write(temporary);|            write(finalPath); File.Move(finalPath, temporary);'
  '53|src/DoraBio.Core/WatchFolder.cs|if (o.StartsWith(i + Path.DirectorySeparatorChar, comparison)|if (o.StartsWith(i, comparison)'
  '53|src/DoraBio.Core/WatchFolder.cs|Extensions.Any(e => extension.Equals(e, StringComparison.OrdinalIgnoreCase))|Extensions.Any(e => extension.Equals(e, StringComparison.Ordinal))'
  '53|src/DoraBio.Core/WatchFolder.cs|state.Seen >= StablePolls|state.Seen >= 1'
  '53|src/DoraBio.Core/WatchFolder.cs|bool unchanged = state.Length == file.Length && state.LastWriteUtc == file.LastWriteUtc;|bool unchanged = state.Length == file.Length;'
  '53|src/DoraBio.Core/WatchFolder.cs|            file.Delete();|            _ = file.Length;'
  '54|src/DoraBio.Core/CorrelatedNoise.cs|Math.Max(0.0, 6 - 8 * rho1 + 2 * rho2)|(6 - 8 * rho1 + 2 * rho2)'
  '54|src/DoraBio.Core/CorrelatedNoise.cs|Math.Max(AlphaFloor, AxisGain|Math.Max(0.0, AxisGain'
  '54|src/DoraBio.Core/PosteriorBlend.cs|double factor = CorrelatedVariance(xNorm) / mean;|double factor = 1.0;'
  '54|src/DoraBio.Core/NoiseEstimatorGuard.cs|double n3 = MedianOf(g.Select(f => Sd(f.Corrected) / Sd(f.Measured)));|double n3 = MedianOf(g.Select(f => f.Corrected / f.Measured));'
  '54|src/DoraBio.Core/NoiseEstimatorGuard.cs|.All(i => means[i] < means[i - 1])|.All(i => means[i] <= means[i - 1])'
  '54|src/DoraBio.Core/NoiseEstimatorGuard.cs|return v.Count == 0 ? double.NaN : v.Average();|return v.Count == 0 ? double.NaN : v.Max();'
  '54|src/DoraBio.Core/NoiseEstimatorGuard.cs|BandLevels = ["raw", "avg2"];|BandLevels = ["raw", "avg2", "avg4"];'
  '54|tools/DoraBio.Cli/Program.cs|if (!o.Has("validation-seed")) throw new ArgumentException("--noise-guard reads|if (!o.Has("root")) throw new ArgumentException("--noise-guard reads'
  '54|src/DoraBio.Core/BlendBenchmark.cs|warningTau = HarmBenchmark.ChooseWarningThreshold(rawSigmas);|warningTau = rawSigmas.Max();'
  '54|src/DoraBio.Core/BlendBenchmark.cs|excluded[a] = failed > 0;|excluded[a] = false;'
  '54|tools/DoraBio.Cli/Program.cs|if (q3b && double.IsNaN(warningTau))|if (q3b && double.IsNaN(tau))'
  '55|src/DoraBio.Core/Data/Sequences.cs|if (i >= frameCount) i = 2 * (frameCount - 1) - i;|if (i >= frameCount) i = frameCount - 1;'
  '55|src/DoraBio.Core/IO/WeightsFile.cs|writer.Write(net.Config.AlongZ ? ContextFormat|writer.Write(false ? ContextFormat'
  '55|src/DoraBio.Core/BatchDenoising.cs|public void Retain(IReadOnlyCollection<int> pages) => _held.RemoveAll(h => !pages.Contains(h.Page));|public void Retain(IReadOnlyCollection<int> pages) { }'
  '55|src/DoraBio.Core/AxialNoise.cs|Select(z => (slices[z], slices[z + 1]))|Select(z => (slices[z], slices[z]))'
  '55|src/DoraBio.Core/MethodsText.cs|s.Append(a.Flagged|s.Append(false'
  '55|src/DoraBio.Core/Data/OverlapAudit.cs|if (n >= MinRuns) found.Add|if (n >= 1) found.Add'
  '55|src/DoraBio.Core/Pipeline.cs|if (net.Config.AlongZ != alongZ)|if (false)'
  '56|src/DoraBio.Core/VolumeBenchmark.cs|double sd = Math.Sqrt(residual.Sum(d => (d - mean) * (d - mean)) / n);|double sd = Math.Sqrt(residual.Sum(d => (d - mean) * (d - mean)) / (n - 1));'
  '56|src/DoraBio.Core/VolumeBenchmark.cs|double a = varX > 0 ? cov / varX : 0, b = (sy - a * sx) / count;|double a = 1, b = (sy - a * sx) / count;'
  '56|src/DoraBio.Core/VolumeBenchmark.cs|var lastZ = keptPatches.ToDictionary(p => p.Patch, p => p.Slices - 1);|var lastZ = keptPatches.ToDictionary(p => p.Patch, p => p.Slices - 2);'
  '56|src/DoraBio.Core/VolumeBenchmark.cs|Sequences.NeighbourIndices(z, slices.Count).Select(i => slices[i])|Sequences.NeighbourIndices(z, slices.Count).Reverse().Select(i => slices[i])'
  '56|src/DoraBio.Core/VolumeBenchmark.cs|outputs[z] = denoiser.Denoise(slices[z], context, false, default, correlated).Output;|outputs[z] = denoiser.Denoise(slices[z], context, false, default, null).Output;'
  '56|src/DoraBio.Core/Data/ExtDatasets.cs|GroupVolumes(ValidationPlan(root, dataset, seed));|GroupVolumes(PlanPairs(root, dataset, ExtSplit.Train));'
  '56|tools/experiments/z_check.awk|if (!(g >= 0.30 && e >= -0.10 && f <= 0.5)) failed[bars, d] = 1|if (!(g >= -1 && e >= -0.10 && f <= 0.5)) failed[bars, d] = 1'
  '56|tools/experiments/z_check.awk|(e >= -0.10 ? "ok" : "FAIL")|(e >= -0.60 ? "ok" : "FAIL")'
  '56|src/DoraBio.Core/Recipes.cs|DefaultVolume = ("per-slice", "per-slice");|DefaultVolume = ("per-slice", "z-context");'
  '56|docs/RESULTS.md|<!-- z-verdict-supervised: not-adopted -->|<!-- z-verdict-supervised: adopted -->'
  '57|src/DoraBio.Core/Nn/DenoisingNet.Trace.cs|workspace.Activations[l].AsSpan(|workspace.Activations[Math.Max(0, l - 1)].AsSpan('
  '57|src/DoraBio.Core/Data/SyntheticFluorescence.cs|keepY = Math.Sqrt(1 - rhoY * rhoY);|keepY = Math.Sqrt(1 - rhoY);'
  '57|src/DoraBio.Core/ActivationExport.cs|var input = Normalization.Apply(raw, map);|var input = Normalization.Apply(raw, map, clamp: true);'
  '57|src/DoraBio.Core/ActivationExport.cs|$"layer_{layer.Index:D2}_{layer.Name}.f32"|$"layer_{layer.Index}_{layer.Name}.f32"'
  '57|tools/DoraBio.Cli/Program.cs|o.Int("plane", 0)|Math.Min(0, o.Int("plane", 0))'
)

self_test() {
  local root failures=0 n=0
  root="$(mktemp -d "${TMPDIR:-/tmp}/dora-selftest.XXXXXX")"

  # Control: in an unmutated scratch copy, every gate that has a planted bug must be green, or SKIPPED for want
  # of data. Otherwise a "caught" result could come from a broken copy rather than from the planted bug, and the
  # self-test would prove nothing. (Gate 9 itself is never run in a copy, which would recurse.)
  mkdir -p "$root/control"
  tar --exclude=bin --exclude=obj --exclude=.godot --exclude=./data --exclude=./runs -cf - . | tar -xf - -C "$root/control"
  local -A seen=()
  local gates=() g
  for m in "${MUTATIONS[@]}"; do g="${m%%|*}"; [[ -n "${seen[$g]:-}" ]] || { seen[$g]=1; gates+=("$g"); }; done
  for g in "${gates[@]}"; do
    if (cd "$root/control" && DORA_KEEP_FAILED_LOGS=0 ./bricks.sh --only "$g" 2>&1 | grep -q "▶ brick $g .*FAIL"); then
      echo "control (no mutation): gate $g is red in a scratch copy; mutation results would be meaningless"
      rm -rf "$root"
      return 1
    fi
  done
  echo "control (no mutation): gates ${gates[*]} not red"

  for m in "${MUTATIONS[@]}"; do
    IFS='|' read -r -d '' gate file old new <<<"$m" || true
    new="${new%$'\n'}"   # here-strings append a newline
    n=$((n + 1))
    local copy="$root/m$n"
    mkdir -p "$copy"
    tar --exclude=bin --exclude=obj --exclude=.godot --exclude=./data --exclude=./runs -cf - . | tar -xf - -C "$copy"

    if [[ "$new" == "<DELETE-FILE>" ]]; then
      rm "$copy/$file" || { echo "mutation $n: $file not found"; failures=$((failures + 1)); continue; }
    elif ! OLD="$old" NEW="$new" python3 - "$copy/$file" <<'PY'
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
      failures=$((failures + 1)); continue
    fi

    local out
    out="$(cd "$copy" && DORA_KEEP_FAILED_LOGS=0 ./bricks.sh --only "$gate" 2>&1)"
    if echo "$out" | grep -q "▶ brick $gate .*FAIL"; then
      echo "mutation $n (gate $gate, $file): caught"
    else
      echo "mutation $n (gate $gate, $file): NOT CAUGHT, gate $gate stayed green"
      failures=$((failures + 1))
    fi
  done
  rm -rf "$root"
  [[ $failures -eq 0 ]] && echo ">> all $n planted bugs caught"
  return $((failures > 0))
}

# ---- argument handling ------------------------------------------------------
FIRST=0; UPTO=$LAST
case "${1:-}" in
  --list) list; exit 0 ;;
  --self-test) self_test; exit $? ;;
  --only) [[ "${2:-}" =~ ^[0-9]+$ && $2 -le $LAST ]] || { echo "usage: $0 --only N (0..$LAST)"; exit 64; }; FIRST=$2; UPTO=$2 ;;
  "") ;;
  *) [[ "$1" =~ ^[0-9]+$ && $1 -le $LAST ]] || { echo "usage: $0 [N | --only N | --list]"; exit 64; }; UPTO=$1 ;;
esac

declare -a SUMMARY=()
STATUS=0
for i in $(seq "$FIRST" "$UPTO"); do
  log="$LOG_DIR/brick$i.log"
  printf "▶ brick %d %-15s " "$i" "${NAMES[$i]}"
  start=$SECONDS
  "gate_$i" >"$log" 2>&1; code=$?
  took=$((SECONDS - start))
  if [[ $code -eq 0 ]]; then
    printf "PASS  (%ss)  %s\n" "$took" "$(grep -oE '>> ([0-9]+ tests passed|all [0-9]+ planted bugs caught)' "$log" | sed 's/>> //' || true)"
    SUMMARY+=("$i ${NAMES[$i]}: PASS")
  elif [[ $code -eq 77 ]]; then
    printf "SKIPPED  %s\n" "$(tail -1 "$log")"
    SUMMARY+=("$i ${NAMES[$i]}: SKIPPED (not verified)")
  else
    printf "FAIL  (%ss, exit %s%s)\n" "$took" "$code" "$( ((code > 128)) && echo ", killed by signal $((code - 128))" )"
    # Keep the whole log (the run's logs are deleted on exit) and name the failed tests, which a long stack trace
    # can push out of the last 40 lines: an intermittent failure must leave its evidence behind. Not in the
    # self-test's scratch copies, where failing is the point (DORA_KEEP_FAILED_LOGS=0): they'd leave one per bug.
    where=""
    if [[ "${DORA_KEEP_FAILED_LOGS:-1}" != 0 ]]; then
      kept="${TMPDIR:-/tmp}/dora-bricks-failed-$i-$(date +%Y%m%d-%H%M%S).log"
      cp "$log" "$kept" && where=" (all of it: $kept)"
    fi
    grep -E '^ +Failed [A-Za-z]' "$log" | head -20 || true
    echo "──── last 40 lines of brick $i log$where ────"
    tail -40 "$log"
    echo "───────────────────────────────────────"
    echo "Stopped at brick $i. Fix it before laying anything on top."
    STATUS=1
    break
  fi
done

echo
printf '%s\n' "${SUMMARY[@]}"
if [[ $STATUS -ne 0 ]]; then echo "RESULT: RED"; elif printf '%s\n' "${SUMMARY[@]}" | grep -q SKIPPED; then echo "RESULT: GREEN with skipped gates"; else echo "RESULT: GREEN"; fi
exit $STATUS
