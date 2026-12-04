# DORA v2.0-bio

**Self-supervised fluorescence-microscopy denoising, built from scratch in C# and shown in Godot 4.5.**

This folder is a ground-up rebuild of Project DORA (the v1 MNIST digit app at the repo root, which is
left untouched). DORA v2 learns to remove photon shot noise and camera noise from microscope images.
With **Noise2Void** it learns from the noisy images alone, with no clean ground truth, and it can keep
adapting to the sample on screen. Like v1, every line of the ML is readable code with no ML framework.

![DORA v2 UI: raw, bilateral baseline and DORA output on a synthetic sample](docs/screenshot.png)

*Real render of the Godot app (Xvfb + Mesa). The sample image is **synthetic**: see the honesty notes below.*

## What's verified

All numbers come from this repo, run on a 4-core cloud VM with no GPU.

| Check | Result |
|---|---|
| Core unit tests (`dotnet test`) | 699 passing in ~20 s, including finite-difference gradient checks for both architectures (mutation-tested) |
| Brick gates (`./bricks.sh`) | all 57 green (gates 11–15, 21, 25, 27, 29, 30–35, 37, 38, 40, 43, 44, 45, 47, 48, 50, 52, 54, 55 and 56 with the FMD data, benchmark downloads and experiment weights present); documentation of every public member is enforced by the build |
| Gates can fail (`./bricks.sh --self-test`) | one planted bug per gate 0–7 and 11–56 (two for gates 0, 5, 28, 29, 31, 32, 33, 35 and 36, three for 34 and 39, four for 37, 38 and 42, five for 43, 44, 50 and 52, six for 40 and 45, seven for 47, 49 and 55, eight for 48 and 51, ten for 56, eleven for 46 and 54, twelve for 53, fifteen for 41), all 188 caught (after a clean control copy passes) |
| CI (GitHub Actions) | all gates incl. headless Godot, on PRs into `main`, pushes to `main` and manual runs (docs-only changes skipped): [run #1](https://github.com/Andraszao/project-dora-ml/actions/runs/45617118232) green in 150 s of runner time, 0 billable minutes (public repo) |
| Codecs vs. independent encoders | TIFF/PNG fixtures written by Pillow, ImageMagick and libtiff decode exactly |
| Tiled vs. whole-image inference | identical (≤1e-5) for ragged tiles, tiles smaller than the receptive field, etc. |
| Training reproducibility | two runs with the same seed produce bit-identical weights |
| Bundled model training | Noise2Void on 10 synthetic 256 px frames, reached the 8 dB "mastery" target at epoch 25 in 5 min |
| Held-out evaluation (4 unseen synthetic FOVs) | noisy **20.89 dB / SSIM 0.223** → bilateral **28.43 / 0.677** → DORA **30.21 / 0.809** |
| **Real microscope data** (FMD, 48 held-out images, raw noise level; [details](docs/RESULTS.md)) | noisy **27.22 dB / 0.543** → bilateral **30.22 / 0.752** → DORA supervised **33.75 / 0.880**, or **34.73 / 0.907** with `--arch unet`. Without ground truth: the Noise2Void default, routed by the noise check since Q20, **33.24 / 0.862** (P3's routed pair 32.97 / 0.844, plain Noise2Void 31.68 / 0.774); the bundled synthetic model 32.15 / 0.818 |
| Checking a result without ground truth (`dora-bio pair-check`, two captures of one field) | **failed** its pre-registered FMD test: 97.7% of orderings with a true gap ≥ 0.2 dB right (98% needed), 11 reversed by ≥ 0.5 dB (none allowed). FMD's repeated captures bleach (up to 17% over 50) and one set drifts 1 px between captures; the drift warning fired on every such pair. Every result says so first ([details](docs/RESULTS.md#checking-a-result-without-ground-truth-brick-43)) |
| Fiji bridge (`tools/fiji/DORA_Denoise.ijm`) | a hyperstack ImageJ writes (2 channels × 3 slices × 2 frames, calibrated) comes back from DORA with the same dimensions and calibration, through a real ImageJ 1.54p in CI |
| U-Net vs dilated network (same budget) | supervised +0.98 dB, Noise2Void −0.47 dB, 1.36× slower; the dilated network stays the default by the rule set before measuring |
| Tiled vs. whole-image U-Net inference | identical (≤1e-5), with tiles on the 2^depth grid |
| Correlated-noise check (no ground truth) | same verdict as the ground-truth measurement on all 48 FMD test images; flags exactly the 228 widefield images among 912 training images |
| Noise-model calibration (one image) | synthetic: gain within 5.1%, variance curve within 6.8%; real FMD: reliable on widefield only ([details](docs/RESULTS.md#variance-stabilization-and-calibration-bricks-1617)) |
| Train/test leakage on FMD | `dora-bio fmd-check`: every test image is FOV 19 pixel for pixel, and FOV 19 never enters training |
| Godot 4.5.1 .NET smoke test (headless) | loads model and sample, denoises off-thread, adapts, stays responsive; exit code 0 |
| Speed (`dora-bio bench`, 4 cores, no GPU) | 512×512 frame in about **0.21–0.30 s** (dilated) / 0.28–0.36 s (U-Net) on a noisy shared machine; one training step (batch 16 at 64 px) 0.11–0.15 s. The register-blocked kernels are 2.1–2.5× (denoise) and 1.5–2.2× (training) faster than the original ones, and bit-identical to them. On AVX-512 CPUs, 512-bit kernels add 1.3–1.6× (brick 36), still bit-identical |
| Where the time goes (`dora-bio bench --roofline`) | inference is 97% of a stack run; every convolution is compute-bound (34–75 FLOPs per byte, 1–5% of cache bandwidth); the 512-bit forward kernel runs at about 77% of this CPU's peak for separate multiply and add ([details](docs/RESULTS.md#systems-s1--s2-brick-36-where-the-time-goes-and-512-bit-kernels)) |
| Noise-conditioned U-Net (quality pass Q13, three seeds) | measured, not adopted: 0.19 dB worse at raw on average than the plain all-level U-Net, though it does use its noise input. The first seed spread: 0.29 dB at raw, so single-run differences under ~0.3 dB are noise ([details](docs/RESULTS.md#quality-pass-q13-telling-the-network-how-noisy-each-image-is)) |
| **Self-supervised scoreboard** (brick 38; DORA's routed Noise2Void default against CAREamics 0.3.5 Noise2Void and N2V2, same CPU budget; [details](docs/RESULTS.md#the-self-supervised-scoreboard-brick-38)) | within 0.3 dB of the better CAREamics variant on all five sets with references: **FMD 33.24 vs 31.48 dB** (widefield 31.76 vs 27.20), MDC25 Tribolium 18.38 vs 18.26, BioSR+ CCPs 28.82 vs 28.95, MreB 26.80 vs 27.04, nucleoid 34.42 vs 34.70; one seed, so the small gaps are within run-to-run spread. On Tribolium the noise check routes every slice to the structured network, and `noise-residual` shows why: the noise correlates 0.75 between neighbouring rows ([diagnostic](docs/RESULTS.md#after-brick-38-why-the-noise-check-flags-every-tribolium-slice-post-hoc-diagnostic)); the unrouted U-Net scores no better than the noisy input |
| **Three seeds, and CAREamics as its documentation says** (brick 44, parts B and C; [details](docs/RESULTS.md#pre-pilot-safety-and-credibility-brick-44)) | at brick 38's budget with three seeds, no set reads behind, and DORA's lead holds as an interval on FMD (+1.45 dB, [+0.57, +2.34]) and Tribolium (+0.25); MreB (−0.27), nucleoid and the BioSR+ pits are unresolved. Run as its documentation's 2D example says (100 epochs at batch 64, one seed), CAREamics' N2V2 is ahead by 0.18 dB on nucleoid with 11× DORA's training time (within 0.3: competitive) and by **0.46 dB on MreB (behind)** with 12×; on FMD, Tribolium and the pits its first epoch alone projected 11–38 hours for 100 epochs on 4 CPU threads, so those runs stopped there and aren't read |
| N2V2's pieces (bricks 46–47; [details](docs/RESULTS.md#n2v2s-pieces-against-the-routed-default-bricks-4647)) | measured with three seeds, **not adopted**: N2V2's U-Net (no residual, no top skip, for independent noise) gained 0.56 dB on MreB (+0.29 over CAREamics' N2V2) and 0.53 on FMD raw on test, with far fewer invented spots (spots real 46% → 65%), but it found 3.1 points fewer spots than the pre-registered bound allows (2.0). Median replacement of blind spots broke the residual networks (−2.8 to −4.0 dB on validation) and stays available as `--replacement median`. **Brick 52 then adopted N2V2's U-Net** (below) |
| **N2V2's U-Net, re-checked at matched precision** (bricks 51–52; [details](docs/RESULTS.md#b2-re-checked-at-matched-precision-bricks-5152)) | **adopted: single-frame routed Noise2Void's independent-noise network is N2V2's U-Net since brick 52** (3-frame training keeps the residual one). Fixed-threshold recall rewards the noise a denoiser leaves (on MreB the raw input finds more spots than the default), so brick 51 added spot curves with a chance control. Pre-registered, with B2 the only arm re-examined: <br>• On MreB's validation images, B2's F1 was 0.481 against 0.436, and its net recall at the default's precision was 1.1 points lower (2.0 allowed). <br>• Blind, on the BioSR+ pits' 576 test images: F1 0.761 against 0.757, net recall equal, precision 81.0% against 78.6%. <br>On the pits that is a narrow, seed-dependent pass ("not worse"), and CAREamics N2V2's saved outputs score higher there. `train --unet residual` trains the earlier U-Net |
| Weight averaging (brick 48; [details](docs/RESULTS.md#ema-weights-brick-48)) | measured with three seeds, **not adopted**: a bias-corrected moving average of the weights (`train --ema 0.99`) barely moved the default's validation PSNR (MreB +0.02 dB) and cost it some spot precision; on N2V2's U-Net it added at most 0.04 dB and didn't bring back the missing spots, so no arm passed every bound on validation and the test splits weren't used. It stays available as `--ema` |
| NAFNet-style blocks (bricks 49–50; [details](docs/RESULTS.md#naf-blocks-against-the-routed-default-brick-50)) | built (`train --naf`: gated blocks, local channel attention, tiles still bit-identical) and measured with three seeds at equal CPU training time, **not adopted**: a NAF step costs 1.5× a convolution U-Net's, so they trained 990 steps to 1,500. They gained on MreB (+0.23 and +0.38 dB) and in spot precision but lost on the BioSR+ pits (−0.20 and −0.34 dB) and found fewer spots than the bound allows, so the test splits weren't used. Denoising with them is 3.3–3.5× slower |
| Sealed exam (brick 44, part D: BioSR+ microtubules, downloaded only after its split, scoring and predictions were committed; run once) | DORA **31.83 dB** against CAREamics' Noise2Void 28.67 and N2V2 27.17 at the same budget, ahead at all 8 signal levels (+2.1 to +4.2 dB); the prediction that it would be behind at the lowest level failed |
| Time-lapses (bricks 39–40; [details](docs/RESULTS.md#time-lapse-modes-on-real-data-brick-40-track-a)) | three opt-in modes: `train --mode n2n` (Noise2Noise from neighbouring frames), `--frames 3` (spatiotemporal blind spot) and `--mode skip-centre` (input t−1, t+1, never t). On two real two-photon movies (DeepCAD-RT, scored frame by frame against their high-SNR movies), skip-centre won the pre-registered comparison (+0.71 / +1.24 dB over single-frame Noise2Void) but is **not the default**: its frame means flicker by 2–6% of the reference range, where the other modes stay under 0.4%. A stack given without a mode still asks for one |
| Volumes, 2.5D (brick 55, built; brick 56 measured it on real volumes: not adopted) | opt-in `train --frames 3 --along z`: each slice with its neighbours z ± 1 as input channels (mirrored at the ends, never the edge slice repeated), for routed Noise2Void or supervised training. A volume denoises three slices at a time, bit for bit what whole-volume inference gives. Measured so far on synthetic volumes only: +0.44 dB over per-slice Noise2Void on one whose structure changes slowly. On real volumes (brick 56, validation, three seeds) it gained on Tribolium (routed Noise2Void +0.41 dB, supervised +0.80) but not on Planaria (Noise2Void −0.51 dB, supervised +0.19), so per slice stays the default and the test splits weren't used. A blind z check warns, in the CLI, the report and its Methods paragraph, when a volume's noise one slice apart correlates above 0.10 (Noise2Void with z context can then keep part of the noise) |
| **Against CARE and Noise2Void** (CAREamics 0.3.5, the library behind the napari plugins; three public DeepBacs and ZeroCostDL4Mic sets; same CPU, same budget, CARE's scoring; [details](docs/RESULTS.md#quality-pass-q18-dora-against-care-and-noise2void-on-public-data)) | **with ground truth, DORA's U-Net matches CARE** (27.65 vs 27.58 dB mean, ahead on each set); **without it, DORA's default Noise2Void is behind** (26.28 vs 27.00, about 1 dB on the two sets where Noise2Void works). On the third set, neither Noise2Void helps, and DORA's noise check flags the correlated noise that explains it |
| Self-supervised recipe (quality pass Q12; [details](docs/RESULTS.md#quality-pass-q12-closing-the-self-supervised-gap)) | chosen on validation images: a 118k-parameter U-Net trained by Noise2Void closes 60% of the gap to CAREamics on the public sets (26.70 vs 26.28 dB; CAREamics 27.00) and keeps intensity ratios (MreB slope 0.93 vs 0.75). Not the default yet: on FMD it loses 0.47 dB (`--arch unet --mode n2v` to try it) |
| When Noise2Void should stop (quality pass Q2; [details](docs/RESULTS.md#quality-pass-q2-when-a-noise2void-u-net-should-stop)) | keeping the last of 30 epochs, with no ground truth in the choice, takes the U-Net to 26.84 dB on the public sets (CAREamics 27.00) and MreB slope 0.96 (CAREamics 0.86). Not adopted: on FMD it missed the pre-registered guard by 0.0006 dB, because longer training also learns widefield's pixel-correlated noise (widefield 27.98 → 26.29 dB); routing those images to a structured-blind-spot model is the next pass (`--arch unet --mode n2v --select loss --patience 0 --keep last` to try it) |
| The U-Net with routing (quality pass Q19 + Q20; [details](docs/RESULTS.md#quality-pass-q19-the-u-net-with-routing)) | images the noise check calls independent go to the U-Net (Q2's rule, no ground truth), correlated ones to P3's structured-blind-spot network: **33.24 dB on FMD without any ground truth**, DORA's best self-supervised result (supervised: 33.75), with every microscope type at or above P3's routed pair. Missed only CARE 2D's floor (19.12 against 19.20); the owner then dropped that floor, disclosed as a post-hoc decision (Q20), and **`train --mode n2v` now routes by default** (a mixed set gives `w.bin` and `w.correlated.bin`; denoise with `--weights-correlated`). `--route off` trains one network |
| **Fidelity: what scientists measure** (`dora-bio fidelity`; [details](docs/RESULTS.md#fidelity-what-scientists-measure-brick-32)) | whether intensity ratios between regions survive denoising (slope 1.00) and whether spots are invented or erased. DORA's supervised U-Net keeps ratios on FMD (slope 1.02, 3.9% error) and 72% of its spots are real (raw frames: 14%); DORA's Noise2Void compresses contrast (slope 0.75 on MreB, against CAREamics' 0.86). Since brick 51, `fidelity --sweep` also gives the spot curve over detection thresholds with a chance control (spots moved on a torus), F1 and recall at a matched precision |
| Public paired datasets (`tools/fetch_ext.sh`, `dora-bio ext-check`) | DeepBacs (*E. coli* MreB, nucleoid; *B. subtilis*) and the ZeroCostDL4Mic CARE 2D example, pinned by SHA-256; DORA's reader opens all 194 TIFFs, including Micro-Manager OME-TIFF stacks |
| Benchmark data (`tools/ext_manifest.json`, `dora-bio stack-check`) | 17 datasets in one manifest (2024/2025 AI4Life challenge sets, BioSR+, DeepCAD-RT, plus the above; 58 GB), each with its Zenodo size and MD5, a SHA-256 pinned from the first verified download, its licence and whether it may train a shipped model; [`ATTRIBUTIONS.md`](ATTRIBUTIONS.md) is generated from it. Stacks are read plane by plane by axis (time, z, channel, field of view): ImageJ and tifffile metadata, **BigTIFF** and **MRC**, checked against files written by tifffile and mrcfile. The downloaded sets match their published counts (see PATHWAY.md, brick 34) |
| Stacks and folders (`dora-bio denoise --in STACK.tif` or a folder) | streamed one frame at a time: every page comes out bit for bit as the same frame denoised alone, and peak memory stays flat in the stack's length (512² frames: 182 MB for 3 pages, 265 MB for 160, at 0.22 s per page) |
| Performance guard (gate 24) | budgets in `tools/ci/perf_budget.json`, plus a check that the blocked kernels stay ≥ 1.5× (denoise) and ≥ 1.25× (training step) faster than the reference kernels, timed interleaved in the same run so it holds on any machine |

## Quick start

**Run the app.** Pilot users: download the build for your system and follow [`docs/QUICKSTART.md`](docs/QUICKSTART.md)
(nothing to install; the builds aren't code-signed yet, and it says how to open them). From source, it needs the
**.NET build** of Godot 4.5.x and the .NET 8 SDK.

```bash
cd dora-bio/godot
dotnet build            # or press Build in the Godot editor
godot --path .          # or open dora-bio/godot/project.godot in the editor and press F5
```

Click **Load sample**, then **Denoise**. **Adapt to sample** runs self-supervised fine-tuning on the image on
screen. **Train (synthetic)** generates data in memory and keeps training. **Train on folder…** trains on your
own data. **Save weights** writes `user://dora_bio_weights.bin`. **Open image…** takes a TIFF stack too: the plane slider
steps through it one plane at a time, the middle panel switches between the bilateral baseline and the residual
(raw − DORA, gray = 0), and an OME-TIFF asks what its planes are (T, Z or C). **Save result…** writes
`<stem>_denoised.tif` beside the input (never over it), keeping its ImageJ header and pixel size, with the run's report
beside it; **Open report** shows it.

**Build brick by brick.** The project is a stack of 11 bricks (scaffold → nn → data → io → inference → training →
cli → godot-build → godot-smoke → ci-core → ci-godot). Each has a gate that must pass before the next is trusted,
and CI runs them all on PRs into `main`:

```bash
cd dora-bio
./bricks.sh --list       # what each gate checks
./bricks.sh              # run every gate in order, stop at the first red one
./bricks.sh --only 5     # iterate on a single brick
./bricks.sh --self-test  # prove the gates can fail: one planted bug per gate, each must turn red
```

**Headless (CLI).** Works anywhere .NET 8 runs, with no Godot needed:

```bash
cd dora-bio
dotnet test DoraBio.sln
alias dora-bio="dotnet run --project tools/DoraBio.Cli -c Release --"
dora-bio synth   --out data/synth --count 10 --size 256
dora-bio train   --data data/synth --out runs/w.bin --mode n2v --journey runs/journey.json
dora-bio eval    --weights runs/w.bin --data data/heldout
dora-bio denoise --weights godot/models/dora_bio_weights.bin --in my_image.tif --out clean.tif --baseline bilateral.tif
dora-bio denoise --weights godot/models/dora_bio_weights.bin --in my_stack.tif --out clean_stack.tif   # every page
dora-bio denoise --weights godot/models/dora_bio_weights.bin --in my_folder/ --out denoised/          # every image
dora-bio denoise --weights godot/models/dora_bio_weights.bin --in my_image.tif --out clean.tif --report report.html
dora-bio watch   --weights godot/models/dora_bio_weights.bin --in acquisition/ --out denoised/ --report   # a watch folder
dora-bio train   --data my_volumes/ --out runs/z.bin --mode n2v --frames 3 --along z   # 2.5D: each slice with its neighbours
```

`--report` writes one self-contained HTML page per run: the residual (raw − denoised) to look at before measuring,
its statistics, the input's hash, storage and pixel size, and the model's provenance and content hash. It ends with a
**Methods paragraph** to paste into a paper or a lab notebook (brick 53): the DORA build, each network's architecture,
content hash and recorded training settings, the routing decision, the tiling, and the input's and output's SHA-256,
built only from what the run recorded, with no paths, dates or citations, and the same text whenever the same files are
denoised the same way. A model without a training record (the bundled one) is said to have none.

`watch` (brick 53) is a watch folder for an acquisition PC: it denoises each image that appears in `--in` (`.tif`,
`.tiff`, `.png` or `.mrc`, in any case; hidden, `~` and partial files such as `.part`, `.tmp` or `.crdownload` are
skipped) once two polls, 2 s apart by default (`--poll-ms`), see the same size and time, and the file opens for shared
reading (on Windows that waits for the writer to close it). Each output is written to a hidden `.dora-partial` file in
`--out`, flushed to disk and renamed to `<stem>_denoised.tif` in one step, so a script reading `--out` never sees half a
stack. It never overwrites an output (a restart resumes where it stopped; a stale report beside a new output is replaced), never moves or changes an input, and refuses an
`--out` inside `--in`. The models load once, and each output equals `dora-bio denoise`'s byte for byte. `--once` processes
what is there and exits; otherwise Ctrl+C stops it. A writer that pauses for longer than two polls, or a network share
that reports sizes late, can be read too early: lengthen `--poll-ms` there. A denoised
TIFF keeps the input's ImageJ header and pixel size, and its Software tag names the DORA build and model that made it.

**Without .NET installed.** `tools/ci/publish_smoke.sh linux-x64` (or `win-x64`, `osx-arm64`) publishes the CLI as
one self-contained executable, about 64 MB, and runs it end to end; CI does this on all three systems.

**Your own data.** Use TIFF (8/16/32-bit) or PNG. A training folder can be:
- `noisy/` with optional `clean/`, matched by file name. Supervised training if every image has a clean match, otherwise Noise2Void.
- The [FMD dataset](docs/RESULTS.md#data) (`tools/fetch_fmd.sh` downloads it): the dataset root, one category, or `test_mix`. FMD's test FOV (19) is never used for training.
- A flat folder of noisy images (Noise2Void only).

**Real microscope data (FMD).** About 9 GB, downloaded and checksum-verified into the gitignored `data/fmd/`:

```bash
tools/fetch_fmd.sh                                   # needs drive.usercontent.google.com
dora-bio fmd-check --root data/fmd                   # structure, and no train/test leakage
dora-bio train     --data data/fmd --out runs/fmd.bin --mode supervised --seed 2026
dora-bio fmd-eval  --weights runs/fmd.bin --root data/fmd    # held-out test_mix, per microscope type
tools/experiments/p2_fmd.sh                          # every run in docs/RESULTS.md (~45 min CPU)
```

## How it works

A two-page architecture sheet (the system, and the routed Noise2Void default with both networks) is in
[`docs/architecture.pdf`](docs/architecture.pdf). `tools/docs/make_arch.py` draws it with its numbers read from
`dora-bio info` and stamps the commit it was generated from.

```
Godot (UI, main thread)                          DoraBio.Core (pure net8.0, no Godot, no NuGet)
┌───────────────────────────────┐   calls      ┌───────────────────────────────────────────────┐
│ Main.tscn + MicroscopyViewport│ ───────────▶ │ ImageLoader (TIFF/PNG) → Normalization (float) │
│   .gd (widgets only)          │              │ DenoisingNet: 7× dilated 3×3 conv, residual    │
│ contrast_stretch.gdshader     │              │ TiledInference (parallel, exact)               │
│   (Rf float textures, shared  │   signals    │ Trainer: mini-batch Adam, N2V blind spots,     │
│    window, keep-aspect)       │ ◀─────────── │   FOV-held-out validation, PSNR/SSIM, LR decay │
│ DoraBioBridge.cs ─ Task.Run ─▶│ (CallDeferred│ OnlineAdapter (persistent Adam), JourneyLog    │
└───────────────────────────────┘  to main)    └───────────────────────────────────────────────┘
```

- **Model:** a DnCNN-style residual CNN. It predicts the noise, and the output is `input − noise`. Dilations
  1-2-4-8-4-2-1 give a 45 px receptive field with 26,497 parameters, stored in a 106 KB binary file with a CRC.
- **Noise2Void:** about 2% of pixels per patch are swapped for a random neighbor's value, and the loss is computed
  only at those pixels. The network can't copy a pixel's own noise, so it learns the signal.
- **Progressive targets (DORA's milestone loop):** targets are PSNR *gains* over the noisy input (+2, +4, +6,
  +8 dB). Two hits in a row raise the target, and holding the last one is mastery. Unlike v1, plateaus
  *lower* the learning rate (×0.85), and the best weights are kept.
- **Journey log:** `user://dora_bio_journey.json` gets one session per training run, with every epoch recorded.

## v1 problems fixed in v2

| v1 (GDScript, `02dd999`) | v2 |
|---|---|
| "Batch size" only changed logging; updates were per sample | real mini-batches, with per-sample gradients summed in a fixed order |
| Hidden-layer backprop used already-updated output weights | full backward pass before one optimizer step; verified with finite differences |
| Fresh Adam on every feedback click, so updates were `lr·sign(g)` | `OnlineAdapter` keeps Adam state for as long as the model is loaded |
| Learning rate *multiplied up* on success | learning rate only decays on plateaus; best weights restored and checkpointed |
| 98% max target was unreachable | the maximum is the last target, and holding it is mastery |
| Training accuracy reported as if it were validation | validation held out by field of view; PSNR/SSIM against clean data |
| Dataset loaded and augmented on every launch | only weights load at startup; data loads when training starts |
| Journey log: empty epochs, duplicate sessions | session opens only when training starts, every epoch saved, ends `completed` or `failed` |
| 8-bit RGBA canvas, non-square panel squash | float32 end to end, `Image.Format.Rf`, keep-aspect display |
| Synchronous training froze the window | every heavy job runs on the thread pool, with cancel |
| Fallback path skipped signal wiring; `get_node("../…")` paths | `@export` node references; one bridge class |

## Changes from the original v2 proposal

The plan this rebuild started from had a few errors. Where the build differs from it:

- **No HDF5 / PureHDF.** The FMD dataset ships as PNG, not `.h5`, and the core takes no dependencies.
  HDF5 input gets a clear "not supported" error. Export frames to TIFF, or add a reader later in a separate project.
- **Signal names from GDScript are PascalCase** (`bridge.DenoiseFinished`), not `inference_finished`.
- **Starter-code bugs fixed:** `SubtractResidual` clamped only its scalar tail (outputs are now never clamped).
  The blind-spot mask used a fixed seed, so every step got the same mask (now a fresh mask each step).
  `Conv2D` had no backward pass (now forward and backward, gradient-checked).
- **Residual dilated CNN instead of a U-Net** for this first version: much less code to verify, an exact tiling
  guarantee, and a 45 px receptive field. A U-Net is a reasonable next step.
- **Progressive targets on PSNR gain**, not fixed 24/26/28/30 dB, because absolute PSNR depends mostly on the
  noise level, so fixed targets wouldn't carry over between datasets.

## Roadmap

[`PATHWAY.md`](PATHWAY.md) lays out phases P0–P10: the foundation (P0), CI (P1), validation on real FMD data (P2),
noise-model fidelity (P3: correlated-noise check, structured blind spots, variance stabilization), a U-Net (P4) and
performance (P5: benchmarks, faster bit-identical kernels, time budgets) are done. Stacks and batch (P6) are under way
(multi-page TIFF writing and streamed stack/folder denoising are in), alternating with pre-registered quality passes. Then
analysis tools, model management, more formats, and a release. Each phase is a set of gated bricks.

## Honesty notes and limitations

- **Everything shipped here is synthetic.** `godot/samples/synthetic_cells.tif` and the bundled weights come from
  `SyntheticFluorescence` (procedural cells, filaments and puncta with Poisson–Gaussian noise). Weights trained on
  FMD aren't shipped (the data is CC BY-SA 4.0); `tools/experiments/p2_fmd.sh` retrains them.
- **Real-data performance is measured on one public dataset (FMD), with one seed per configuration and a small
  CPU-trained network** ([RESULTS.md](docs/RESULTS.md)). It is not a claim about your microscope: check with
  `dora-bio eval` on held-out FOVs that have ground truth.
- **Plain Noise2Void fails on correlated noise, and real cameras produce it.** On FMD's widefield images
  neighbouring pixels' noise is 0.6 correlated, and plain Noise2Void scores 27.97 dB there against 33.02 for
  supervised training. DORA now detects this from the image alone (`dora-bio diagnose`, and on every image the app
  loads). Structured blind spots (`--struct auto`) recover most of the gap on noisy input (31.76 dB), but they are
  opt-in: they lose on clean input, and mixed data needs two networks
  ([RESULTS.md](docs/RESULTS.md#p3-correlated-noise-and-structured-blind-spots)). **Adapt to sample** uses them
  automatically on flagged images. If you have averaged frames as ground truth, supervised training is still best.
- **Variance stabilization (`--vst`) is opt-in and lost on FMD.** It works when the noise model is right, but
  estimating that model from one dim 8-bit confocal frame isn't reliable, and overall Noise2Void scored 0.25–0.28 dB
  lower with it. A model trained with `--vst` must also be applied with `--vst`.
- **DORA can make clean images worse, and can't yet tell you when** (brick 44, [details](docs/RESULTS.md#pre-pilot-safety-and-credibility-brick-44)). On FMD's averages of 4 or more captures, the bundled model, the Noise2Void default trained on raw frames and the app's Adapt to sample all score below the untouched input (at 16 captures by 3.9–4.4 dB), and even a default trained on clean frames does from 8 captures on. A warning based on the image's noise level caught only about a third of the harmed images (one built on a noise level corrected for correlated noise, Q3b, caught about half but also fired on 1 in 6 of the noisiest images), so none ships. A per-pixel blend back toward the input (quality pass Q3) removed the harm but cost 2.4–3.2 dB on the noisiest images ([details](docs/RESULTS.md#quality-pass-q3-a-per-pixel-posterior-blend-gate-45)); with the corrected noise level (Q3b) it cost 0.3–0.8 dB there but left clean images below the untouched input again ([details](docs/RESULTS.md#quality-pass-q3b-the-blend-with-a-noise-estimate-that-sees-correlation-gate-54)). Neither ships. If your images are already clean, compare DORA's output with the input before using it. A supervised U-Net trained on all noise levels (`--arch unet --fmd-levels raw,avg2,avg4,avg8,avg16`) is the one model slightly above the untouched image overall, at a cost of 0.47 dB on the noisiest input ([quality pass Q1](docs/RESULTS.md#quality-pass-q1-the-best-supervised-recipe)). Brightness against FMD's truth shifts by up to 20% for every path (worst: the default trained on raw frames, −19.1% on one avg2 image), but so does the untouched input, because FMD's samples bleach; the report's 2% net-brightness flag (output against input) is the check to use.
- **Against the standard tool, it depends on the budget** (brick 44, [details](docs/RESULTS.md#pre-pilot-safety-and-credibility-brick-44)).
  *At the same short CPU budget* (part B, three seeds), no set reads behind CAREamics' Noise2Void or N2V2: DORA leads
  on FMD (+1.45 dB) and Tribolium (+0.25), and MreB (−0.27), nucleoid (+0.06) and the BioSR+ pits (+0.17) are
  unresolved, their intervals too wide to call. On the sealed microtubules exam (part D, one shot, same budget) DORA led
  by 3.16 dB. *Against CAREamics trained as its documentation says* (part C: 100 epochs at batch 64, one seed), DORA is
  within 0.3 dB on nucleoid (−0.18, in 11× less training time) and behind on MreB (−0.46, in 12× less). On FMD,
  Tribolium and the pits that recipe projected 11–38 hours on 4 CPU threads and was stopped after its first epoch, so
  those sets have no reading: it isn't practical on a CPU at that size, and how it would compare there isn't known. On
  MreB the routed default keeps intensity ratios closest to the reference (slope 0.96, CAREamics 0.86 and 0.93), but
  fewer of the spots it shows are real (44% against 56% and 64%, brick 38), so check spot counts against your raw data.
  (The 1 dB gap of Q18 was the older 26k-parameter default, before Q19/Q20.) On Tribolium, 107 of the 250 test patches
  share voxels with the 2,000 training patches every method trained on
  ([brick 55's audit](docs/RESULTS.md#overlap-audit-of-mdc25s-patches-brick-55)), so its scores there are partly read on
  noisy data the methods trained on.
- **`pair-check` failed its own test.** It ranks methods from two captures of one still field, but on FMD's real
  repeated captures, which bleach and drift, it put 28 of 1221 clear-cut orderings the wrong way round. Its guards
  warn about drift from 0.5 px and brightness changes from 2%, but a dimming under 2% gets through, and correlated
  noise can make its error bars too small. Read it as a hint; the app doesn't offer it.
- The "estimated noise σ" in the UI is Immerkær's white-noise estimate: a rough image-wide figure, not calibrated.
- C# Godot projects **cannot export to the web** (Godot 4.5), so v2 targets desktop and mobile only.
- CPU only. That's fine for 512² frames and small models: a stack takes about 0.22 s per 512² page, in bounded memory.
  Volumes are denoised slice by slice, or with z context (each slice with its two neighbours as inputs, opt-in,
  brick 55); full 3D convolution would need GPU work.
- **The blind z check reads high on small slices.** On synthetic 64² × 16 volumes whose noise is independent between
  slices it reads about 0.10 (0.02 at 128², about 0 at 256² and up), so on small patches it can warn when nothing is
  wrong. Brick 56's guard therefore reads the noise against ground truth (`noise-residual --along z`) instead; on the
  real 64² patches of Tribolium and Planaria the blind check read about 0, as the reference did.

## Layout

See [`CLAUDE.md`](CLAUDE.md) for the file map, the architecture rules, and the Godot⇄C# gotchas, written for
AI coding sessions but useful for humans too.
