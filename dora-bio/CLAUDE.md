# dora-bio/: DORA v2.0-bio (context and rules for AI sessions)

This folder is a **separate rebuild** of Project DORA as a fluorescence-microscopy denoiser. The v1 digit
recognizer at the repo root (GDScript, MNIST) is untouched and unrelated at runtime. `dora-bio/.gdignore`
keeps v1's Godot project from importing anything in here.

## What it is

A self-supervised image denoiser: a small dilated residual CNN (DnCNN-style, 7 layers × 24 features,
45 px receptive field, 26,497 parameters), trained with **Noise2Void** (noisy images only) or supervised
(noisy → clean pairs). All math is hand-written C# with SIMD row kernels and no ML framework.
A Godot 4.5 .NET app shows raw, classical (bilateral) and DORA output side by side. It can adapt to the
loaded sample in-app, or train on synthetic data or on a folder.

## Layout

```
DoraBio.sln                    core + tests + CLI (no Godot)
src/DoraBio.Core/              ALL ML/IO code. net8.0. No Godot, no NuGet dependencies.
  Nn/        ConvLayer (3×3 dilated conv fwd/bwd; .Blocked.cs register-blocked, .Wide.cs 512-bit), DenoisingNet (+ .UNet.cs: the U-Net graph; .Film.cs: noise conditioning; .Naf.cs: the NAF U-Net; .Trace.cs: every layer's output, brick 57), NafKernels (brick 49), Resample (2×2 pool,
             upsample), AdamOptimizer, Simd, WorkspacePool
  Data/      GrayImage, Normalization, Anscombe (variance stabilization), Dihedral, V1Augment, BlindSpot (+MaskFootprint, BlindSpotReplacement),
             PatchSampler, ImagePair/DatasetSplit,
             DatasetLoader, FmdDataset (real FMD layouts + test-FOV exclusion), ExtDatasets (the public paired sets in data/ext),
             ExtStacks (the benchmark stack datasets: patterns, partners, published counts), ExtDerived (2D sets
             exported from stack sets with the scoreboard's splits; `group__plane` names), FmdExport (FMD for other tools),
             OverlapAudit (brick 55: test patches sharing bit-identical noisy voxels with training patches),
             Sequences (time-lapses, brick 39: reflected frame windows, spatiotemporal and Noise2Noise training images;
             brick 40: skip-centre training images, frame ranges (FrameRange), per-frame validation blocks;
             brick 55: volumes, each slice with z ± 1 mirrored at the ends: Volume, Regroup, LoadVolumes),
             SyntheticFluorescence (+ GenerateSequence: still or drifting time-lapses; GenerateNoisePair, brick 57: one scene
             under independent and AR(1)-correlated noise from the same innovations)
  IO/        TiffCodec (classic TIFF + BigTIFF), Lzw (TIFF's LZW), TiffTags (pixel size, the tags an output page carries),
             TiffStack (page-by-page reader and writer), ImageStack (+StackLayout: planes by axis from ImageJ/tifffile
             metadata; OME-XML recognized, not read; OutputTags: what a denoised copy keeps), MrcReader, PngDecoder,
             ImageLoader, WeightsFile, Crc32
  Training/  Trainer (+BatchStepper), WeightAverage (brick 48), ValidationSet, ProgressiveTargets, TrainingJob, JourneyLog,
             OnlineAdapter, TrainerConfig, StructuredMasking, RoutedNoise2Void (the default Noise2Void recipe since Q20)
  Metrics.cs, TiledInference.cs, BilateralBaseline.cs, FmdBenchmark.cs (held-out FMD scores, noise correlation),
  Pipeline.cs (brick 41: THE orchestration entry point, Pipeline.Denoise / Pipeline.Train, used by the CLI and the app),
  PipelineRequests.cs (DenoiseRequest, TrainRequest, LoadedModel, TrainedModel), Recipes.cs (training defaults the
  quality passes chose; `info --default-…` prints them),
  BatchDenoising.cs (FrameDenoiser: the one per-frame pipeline; stacks and folders streamed frame by frame),
  ResidualCheck.cs (what was removed, without ground truth: residual statistics and the report's picture),
  DenoiseReport.cs (`denoise --report`: one self-contained HTML page per run), MethodsText.cs (brick 53: the report's Methods
  paragraph, composed only from recorded facts; `RoutingDecision`), WatchFolder.cs (brick 53: `dora-bio watch`; `IngestTracker`
  decides when a file is finished, `Publish` writes a temporary file and renames it),
  StackViewer.cs (brick 42: the app's viewer, one plane at a time on one display scale; SaveTargets: <stem>_denoised.tif,
  never the input), RoutedAdaptation.cs (brick 42: "Adapt to sample" on the network the plane's noise routes to),
  NoiseDiagnostics.cs (is the noise pixel-independent? from the noisy image alone),
  AxialNoise.cs (brick 55: is a volume's noise independent between neighbouring slices? the blind z check ρ̂_z, from the noisy volume
  alone; its warning and the training record's clause),
  NoiseResidual.cs (the real noise correlation per axis and region, from high-SNR references; post-hoc, after brick 38),
  NoiseCalibration.cs (variance = gain · intensity + intercept, from the noisy image alone),
  CorrelatedNoise.cs (Q3b's N3: Immerkær's σ̂² divided by the share α of correlated noise it sees, from the noise check's own
  correlations), NoiseEstimatorGuard.cs (Q3b's model-free guard: N3's noise SD against FMD's truth, per cell and modality),
  NoiseConditioning.cs (the per-frame condition a noise-conditioned network gets: ln(σ̂ / 0.05) of the whole frame),
  ExtBenchmark.cs (CARE's scoring protocol), Fidelity.cs (proportionality, ratio error, spots found and real; brick 51: spot curves over thresholds, chance
  from toroidal shifts, M1 and M2),
  SequenceBenchmark.cs (brick 40: a time-lapse block scored frame by frame against its high-SNR movie, dynamic and steady masks),
  VolumeBenchmark.cs (brick 56: volumes denoised as `denoise` denoises them and scored slice by slice; z-flicker; end slices),
  SequenceDiagnostics.cs (post hoc, after brick 40: mask audit, retention, time-averaged and tile fidelity, gain jitter, flicker),
  PerformanceBench.cs (timings for gates 22/24) and Roofline.cs (measured peaks, per-kernel GFLOP/s, stack-run split),
  ActivationExport.cs (brick 57: `dora-bio trace`, every layer's output as raw float32 + trace.json, for the Bio-Dora
  probing study)
tests/DoraBio.Core.Tests/      xunit. Fixtures/ written by Pillow/ImageMagick (make_fixtures.py) and tifffile/mrcfile (make_stack_fixtures.py)
tools/DoraBio.Cli/             `dora-bio` CLI: synth | train | denoise | eval | info | bench | diagnose | ext-check | ext-eval | fidelity |
                               stack-check | stack-info | stack-export | fmd-check | fmd-eval | fmd-export |
                               fmd-noise | fmd-diagnose | fmd-route | noise-residual | seq-eval | seq-diagnose | pair-check | pair-eval |
                               harm-eval | seed-bootstrap | z-eval | trace   (train --frames 3 / --mode n2n and
                               synth --sequence for time-lapses, brick 39; --mode skip-centre, --frame-range, --validation-range
                               and seq-eval, brick 40)
tools/fetch_fmd.sh             downloads + verifies the real FMD dataset into data/fmd/ (gitignored)
tools/ext_manifest.json        EVERY external dataset: Zenodo record, files, sizes, MD5s, SHA-256 pins, licence, use (train /
                               eval-only), credit. The single source for fetching, gates 30/34 and ATTRIBUTIONS.md
tools/ext_data.py              the manifest's checks (`check`, `verify-local`), fetcher (`fetch [--full]`), `attributions`
tools/fetch_ext.sh             wrapper: `tools/fetch_ext.sh` = core tier (~0.9 GB), `--full` = everything (~58 GB), or names;
                               into data/ext/ (gitignored); tools/extract_zip.py checks every zip entry
ATTRIBUTIONS.md                GENERATED from the manifest (`python3 -I tools/ext_data.py attributions`); gate 34 checks it
tools/experiments/p2_fmd.sh    every P2 training run and evaluation behind docs/RESULTS.md
tools/experiments/scoreboard.sh  brick 38: DORA's default vs CAREamics N2V/N2V2 on every scorable set; the pre-registered
                               reading lives in scoreboard_reading.awk (gate 38 applies it to the recorded summary)
tools/experiments/timelapse.sh   brick 40: the four time-lapse arms on DeepCAD-RT's two movies; the adoption rule lives in
                               timelapse_reading.awk (gate 40 applies it to the recorded summary)
tools/experiments/b44_*.sh       brick 44: harm (A, `HarmBenchmark.cs`, CLI `harm-eval`), seeds (B, `SeedBootstrap.cs`, CLI
                               `seed-bootstrap`), documented (C, CAREamics as its docs say), exam (D, single shot); the
                               `b44_*.py` readers write the recorded blocks gate 44 checks and reproduces
tools/mdc24/                   the AI4Life-MDC24 blind submission (pre-registered in PATHWAY.md): train.sh (DORA's default on a
                               board's noisy file), predict.sh (the container's entrypoint), Dockerfile, build.sh (image and
                               archive), test_run.sh (the container without network, byte-identical to the executable outside it)
docs/RESULTS.md                measured results on real microscope data (FMD), with reproducible blocks
godot/                         Godot 4.5 .NET project (open THIS folder in Godot)
  DoraBio.Godot.csproj         Godot.NET.Sdk/4.5.1, ProjectReference → src/DoraBio.Core
  scripts/DoraBioBridge.cs     the ONLY Godot↔core boundary ([GlobalClass] Node); denoises and trains through Pipeline
  scripts/MicroscopyViewport.gd  UI wiring only (plane slider, Baseline / Residual view, axes row, Save result…, Open report)
  scenes/Main.tscn, shaders/contrast_stretch.gdshader
  samples/synthetic_cells.tif  SYNTHETIC demo frame (uint16)
  models/dora_bio_weights.bin  bundled weights, trained on SYNTHETIC data only
  tests/smoke_test.tscn        headless end-to-end check (gate 8 also compares its outputs with the CLI's)
  tests/app_test.tscn          headless pilot-level check (gate 42): stack, frames, denoise, adapt, save, axes choice;
                               tests/fixtures/ written by tifffile (make_app_fixtures.py)
```

## Development pathway

Work follows [`PATHWAY.md`](PATHWAY.md): phases **P0 → P10**, each a group of bricks with gates. P0 (bricks 0–8),
P1 (bricks 9–10, CI), P2 (bricks 11–13, real FMD data), P3 (bricks 14–17, noise-model fidelity), P4 (bricks 18–21,
U-Net) and P5 (bricks 22–24, performance) are done. **The current phase is P6 (stacks, time-lapse and batch)**:
bricks 25–32 are done (30–32 opened the field-validation track, FV: DORA matches CARE supervised, trails
CAREamics' Noise2Void by about 1 dB and distorts intensities more). From brick 33 on, work follows the **road to state
of the art** in `PATHWAY.md` (stages 1–5). Brick 33 (Q12) found the U-Net the better Noise2Void network on the
public sets (and faithful: slope 0.93) but not adopted, because it stops too early on FMD. Brick 34 (`ext-data-2`) pinned
the benchmark data (manifest + `ATTRIBUTIONS.md`) and added BigTIFF, MRC and per-axis stack reading; next is
35 (Q2). Q2 was measured and not adopted (the U-Net missed the FMD guard by 0.0006 dB), and it found that longer Noise2Void
training learns pixel-correlated noise, which the masked loss can't see; next are S1/S2 (systems track) and Q19 (the U-Net
with routing). Brick 36 (S1 + S2) measured the roofline (every kernel compute-bound; inference 97% of a stack run) and
added bit-identical 512-bit kernels (1.3–1.6× on AVX-512 CPUs). Brick 37 (Q19) routed images by the noise check to the
U-Net (independent noise) or P3's structured network (correlated): 33.24 dB on FMD without ground truth, every FMD floor
met, but not adopted because CARE 2D's per-set floor missed by 0.08 dB. Q20 (owner decision, after Q19, disclosed)
dropped that floor and adopted the design: `train --mode n2v` now routes by default (`RoutedNoise2Void`). Next is 38
(the self-supervised scoreboard), done: DORA within 0.3 dB of CAREamics Noise2Void/N2V2 on all five scorable sets with one seed (with
three seeds, brick 44, that holds as an interval on FMD and Tribolium only; the rest are unresolved, none behind), +1.76 dB on
FMD; by its reading brick 39 starts with Noise2Noise. A post-hoc diagnostic confirmed Tribolium's noise is correlated along one
axis (so its routing is right). Brick 39 built Noise2Noise from neighbouring frames (single-frame input only) and the 3-frame
spatiotemporal blind spot (`train --frames 3`). Brick 40 (Track A) compared them and a skip-centre Noise2Noise (built in it) on
DeepCAD-RT's zebrafish and neutrophil movies: the pre-registered rule adopted skip-centre, but post-hoc readouts found it
flickers frame to frame, so no time-lapse mode is a default (owner veto, disclosed; `seq-diagnose`). A wild-data check on
uncurated public stacks followed (RESULTS.md, "Before brick 41"). Brick 41 (pilot readiness, core and CLI) is done:
stacks by their axes, one entry point for the CLI and the app, LZW and metadata kept, `--report`, single-file builds
tested on three systems, training memory 2.7 → 0.2 GB. Then, in the owner's order: 42 the Godot app as the pilot's face
(done), 43 checking a result without ground truth plus a Fiji bridge (done; the check failed its FMD test and is flagged),
44 pre-pilot safety (done: every path harms cleaner images and no warning passed its bar; three seeds; CAREamics as its
documentation says, where MreB reads behind and FMD, Tribolium and the pits can't run within 4 hours). Next: the blind
submission and the pilot, then (owner, 2026-11-29) Q3's posterior blend (gate 45: measured, not adopted; it removed the
harm on cleaner frames but cost 2.4–3.2 dB at raw, because neither noise estimate is right at both ends) and NAFNet blocks
(49–50), Track B (N2V2, 46–47) in its place, EMA (48) moved down. Track B, EMA and the NAFNet blocks are done, none
adopted: each gained PSNR on MreB somewhere but missed a guard or MreB's recall bound on validation (NAF blocks at equal
CPU time trained a third fewer steps and lost on the BioSR+ pits). Bricks 51–52 re-checked B2 at matched precision (spot curves with a chance control) and adopted it: single-frame routed Noise2Void's independent-noise network is N2V2's U-Net. Brick 53 (pilot I/O, owner 2026-12-02, spec in PATHWAY.md) is done: the report's Methods paragraph and `dora-bio watch`. Q3b (row 54, pre-registered 2026-12-02: Q3's blend with a noise estimate corrected for correlated noise) is done, not adopted: its model-free guard passed on FMD validation (N3 0.82–0.99 of the measured noise SD at raw, widefield included), validation chose N4, and on test_mix the blend's cost at raw fell to 0.28–0.78 dB (Q3: 2.36–3.22; widefield's structured-network images −0.07 dB, where Q3 lost 5.80) but stayed above bar 2's 0.05, while the larger noise estimate brought back the harm on cleaner frames (avg16: every path 1.08–1.50 dB below the input); nothing ships. Next: 2.5D context along Z (55–56), pre-registered in PATHWAY.md on 2026-12-03 before any of its code: each slice with its neighbours z ± 1 as input channels (mirrored at the ends), the axis stored in the network (weights format 8), routed Noise2Void and supervised arms against per-slice on Tribolium and a pinned Planaria subset, three seeds, an axial noise guard first. Brick 55 (the build) is done: `train --frames 3 --along z`, weights format 8, volumes streamed three slices at a time, the blind z check in the training record, the report and the Methods paragraph, Planaria's subset pinned, and the overlap audit, recorded in RESULTS.md before brick 56 trains anything: 107 of Tribolium's 250 test patches and 8 of Planaria's share voxels with a training-split patch, so brick 56 also reads its bars on the rest. Planaria's file names are zero-padded (00001–17900), which the pre-registration said they weren't; the patch numbers are read as integers, so the registered files are kept either way. On small slices the blind z check reads high (on synthetic 64² × 16 volumes it reads about 0.10 where the truth is 0; 0.02 high at 128², none at 256²), which brick 56's guard avoids by reading the reference-based ρ_z. Brick 56 (quality pass) is done, not adopted: the guard passed on both sets (reference ρ_z 0.001 and 0.002; the blind check read about 0 on the real patches too), and both decisions passed validation on Tribolium (Noise2Void +0.41 dB, supervised +0.80) but failed on Planaria (Noise2Void −0.51 dB, because multi-frame training must use the residual U-Net where per slice trains N2V2's; supervised +0.19 dB, short of +0.30), so neither test split was used, volumes still train per slice and z context stays opt-in (`info --default-volume`). Next, in the owner's queue (2026-12-04): the white-paper refresh after brick 56's verdict (with the overlap disclosure on S0/S1); the MDC24 submission stays parked until 2026-12-06. Brick 57 (owner, 2026-12-09) is done: `dora-bio trace` exports every layer's output on a plane (raw float32 plus trace.json) and `synth --noise-pair` writes matched pairs (one scene, independent and AR(1)-correlated noise from the same innovations), for the neuralese probing study in the separate Bio-Dora repository, which pins a dora-bio commit; it changes no default, and the GPU training row and those after it moved down by one. (PATHWAY.md's rows were renumbered on 2026-11-28 so they match `bricks.sh`'s gates one to one.) Owner decisions there: GPU training is
an optional offline step, GPU inference is approved only as an opt-in forward path in the Godot app (S10; the CPU
engine stays the reference and the CLI's engine), and the shipped model is trained only on synthetic and
CC BY / CC0 data, with FMD kept for evaluation.
Pick up the next unfinished brick of the current phase, follow the phase protocol there, and update its status table when a phase closes. Read `docs/RESULTS.md` before
changing training or the model: it records what actually works on real data.

## Brick-by-brick workflow (how this project is built: follow it)

The build is a stack of bricks. **Each brick depends only on the bricks below it, and has a gate that must pass
before anything is built on top.** `./bricks.sh` runs the gates in order and stops at the first failure.

| # | Brick | Source | Gate |
|---|---|---|---|
| 0 | scaffold | `*.sln`, `*.csproj`, `Directory.Build.props` | solution builds with warnings as errors; every test class has exactly one brick trait |
| 1 | nn | `Nn/` | `Brick=1-nn`: finite-difference gradient checks, Adam behavior |
| 2 | data | `Data/` (except `DatasetLoader`) | `Brick=2-data`: dihedral, blind-spot, normalization, sampler, synthetic noise statistics |
| 3 | io | `IO/` | `Brick=3-io`: decoders vs Pillow/ImageMagick/libtiff fixtures, weights round-trip and CRC |
| 4 | inference | `Metrics.cs`, `TiledInference.cs`, `BilateralBaseline.cs` | `Brick=4-inference`: tiled == whole image, PSNR/SSIM/noise σ |
| 5 | training | `Training/`, `Data/DatasetLoader.cs` (needs IO) | `Brick=5-training`: learns on synthetic data, reproducible, journey lifecycle, at most one workspace per core over a run |
| 6 | cli | `tools/DoraBio.Cli` | synth → train → info → denoise → eval end to end; bundled model and sample still work |
| 7 | godot-build | `godot/*.csproj`, `scripts/*.cs` | Godot C# assembly compiles against Godot.NET.Sdk 4.5.1; every member in `godot/scripts/*.cs` is documented |
| 8 | godot-smoke | `godot/scenes`, `scripts/*.gd`, `shaders` | headless Godot smoke test (needs `GODOT=…`, otherwise **SKIPPED**, which is not a pass; `REQUIRE_GODOT=1` makes it a FAIL); no Godot `ERROR` lines |
| 9 | ci-core | `.github/workflows/dora-bio.yml` (jobs `gates` and, since brick 41, `publish-smoke`), `tools/ci/`, `bricks.sh --self-test` | workflow structure check + self-test: one planted bug per gate 0–7, each must turn its gate red; `publish-smoke` builds the single-file CLI on Linux, Windows and macOS runners and runs it there (`tools/ci/publish_smoke.sh`). A failing gate keeps its whole log and names the failed tests |
| 10 | ci-godot | workflow jobs `godot-smoke`, `app-export`, `app-selfcheck` | CI's Godot version = Godot.NET.Sdk version; downloads (Godot, and since brick 42 the export templates) SHA-512 pinned and verified; gates 8 and 42 mandatory in CI; the desktop app exported for Linux, Windows and macOS and self-checked on each system |
| 11 | fmd-fetch | `tools/fetch_fmd.sh` | all 13 FMD archives pinned (Drive id, size, SHA-256); with data: every archive's digest and image count match |
| 12 | fmd-loader | `Data/FmdDataset.cs` | `Brick=12-fmd` (miniature real-layout tree); with data: `dora-bio fmd-check` (structure + test_mix = FOV 19 pixel for pixel, FOV 19 never in training) |
| 13 | fmd-eval | `FmdBenchmark.cs`, `tools/experiments/`, `docs/RESULTS.md` | `Brick=13-fmd-eval`; RESULTS.md exists; with data: its recorded synthetic-model evaluation and noise-correlation blocks reproduce exactly |
| 14 | n2v-diagnostic | `NoiseDiagnostics.cs`, CLI `diagnose` / `fmd-diagnose`, the bridge's noise check on load | `Brick=14-n2v-diagnostic` (independent vs smoothed synthetic noise); with data: the blind verdict matches the ground-truth verdict on all 48 raw test images |
| 15 | structured-mask | `Data/BlindSpot.cs` (`MaskFootprint`), `ImagePair.Footprint`, `Training/StructuredMasking.cs`, CLI `--struct` / `--subset` / `--weights-correlated` | `Brick=15-structured-mask`; the recorded routed two-network results meet the bar set in advance (widefield ≥ +1 dB, confocal and two-photon ≥ −0.2 dB vs plain Noise2Void); with data + P3 weights: all three recorded blocks reproduce |
| 16 | vst | `Data/Anscombe.cs` (`NoiseModel`, generalized Anscombe transform, Mäkitalo–Foi unbiased inverse) | `Brick=16-vst`: variance 0.98–1.05 after the transform at 5–200 photons, exact round trip, the unbiased inverse recovers the mean where the algebraic one is biased |
| 17 | calibration | `NoiseCalibration.cs` | `Brick=17-calibration`: from one synthetic frame, gain within 10% and the predicted noise variance within 10% across its intensity range, for 6 camera settings |
| 18 | pool-upsample | `Nn/Resample.cs` | `Brick=18-pool-upsample`: hand-checked values, adjoint identities, finite-difference gradients |
| 19 | unet | `Nn/DenoisingNet.UNet.cs`, `NetConfig.UNet`, `IO/WeightsFile.cs` (format 2) | `Brick=19-unet`: whole-network finite-difference gradients (4 shapes, incl. unaligned), unaligned = hand-padded bit for bit, format 2 round-trips both architectures, format 1 loads, learns through the trainer |
| 20 | unet-tiling | `TiledInference.cs` | `Brick=20-unet-tiling`: tiled U-Net inference equals whole-image inference for ragged sizes |
| 21 | arch-eval | `tools/experiments/p4_arch.sh`, `docs/RESULTS.md` | `Brick=21-arch-eval`; the default architecture follows the rule set before measuring; with data + weights: the recorded blocks reproduce |
| 22 | bench | `PerformanceBench.cs`, CLI `bench`, `tools/ci/check_bench.py` | `Brick=22-bench`; `dora-bio bench --quick --json` passes the schema-1 check |
| 23 | blocked-conv | `Nn/ConvLayer.cs` (register-blocked kernels) | `Brick=23-blocked-conv`: bit-identical to the reference row kernels; bar set before building: ≥ 1.5× faster on the 512² denoise and the training step |
| 24 | perf-budget | `tools/ci/perf_budget.json` | `Brick=24-perf-budget`; a full `bench` stays within the budgets |
| 25 | q1-recipe (quality pass) | `tools/experiments/q1_supervised.sh`, `docs/RESULTS.md` | Q1's recorded verdict follows its pre-registered rule (`<!-- q1-verdict -->`); with data + weights the blocks reproduce |
| 26 | tiff-stack-write | `IO/TiffCodec.cs` (`EncodeStack`), CLI `synth --stack`, `tools/ci/check_tiff_stack.py` | `Brick=26-tiff-stack-write` (3-page round trips, every sample type, ±Deflate); Pillow reads a written stack exactly (SKIPPED without Pillow; CI installs it) |
| 27 | q10-routing (quality pass) | `NoiseLevelRouter.cs`, `FmdBenchmark.ValidationPlan`, CLI `fmd-route` / `fmd-eval --weights-clean`, `tools/experiments/q10_routing.sh` | `Brick=27-q10-routing`; Q10's recorded verdict follows its pre-registered rule; with data + weights the blocks reproduce |
| 28 | cli-batch | `BatchDenoising.cs` (`FrameDenoiser`, `BatchDenoising`), `IO/TiffStack.cs` (`TiffStackReader`/`TiffStackWriter`), CLI `denoise` on stacks and folders | `Brick=28-cli-batch`: streamed pages decode exactly; every prefix of a written stack is a valid TIFF; a stack page equals the frame on its own; no frame outlives the next (weak references); the CLI denoises a 3-page stack and a folder (pages = files, by Pillow), and 40 pages peak ≤ 160 MB above 3 |
| 29 | q13-conditioning (quality pass) | `Nn/DenoisingNet.Film.cs` (FiLM generator, effective parameters), `NoiseConditioning.cs`, `NetConfig.Conditioning`, weights format 3, CLI `train --condition`, `fmd-eval --validation-seed / --sigma-scale`, `tools/experiments/q13_conditioning.sh` | `Brick=29-q13-conditioning`: whole-network and tight chain-rule finite differences, untrained = plain bit for bit, exact tiling with the whole frame's condition; Q13's recorded verdict and supervised training's default `--condition` follow the pre-registered rule; with data + weights the blocks reproduce |
| 30 | ext-data (field validation) | `tools/fetch_ext.sh`, `tools/extract_zip.py`, `Data/ExtDatasets.cs`, CLI `ext-check` | `Brick=30-ext-data` (pairs match by name, never by position); every archive pinned (record, size, SHA-256); with data: every `.complete` matches its pin and `ext-check` finds the published counts, partners of equal size, and files that decode |
| 31 | q18-ext-bench (quality pass, field validation) | `ExtBenchmark.cs` (CARE's scoring protocol), `ExtDatasets.LoadTraining`, CLI `train --ext`, `ext-eval`, `tools/experiments/q18_ext.sh`, `ext_careamics.py`, `requirements-careamics.txt` | `Brick=31-q18-ext-bench`: the least-squares match removes scale and offset exactly, scores don't depend on brightness, each image of a pair normalized by its own percentiles; Q18's recorded verdict follows its pre-registered rule; with data + runs/q18 the twelve blocks reproduce |
| 32 | quant-fidelity (field validation) | `Fidelity.cs`, CLI `fidelity`, `tools/experiments/fidelity.sh` | `Brick=32-quant-fidelity`: on synthetic ground truth a perfect output scores perfectly at any brightness, a square root and a square move the slope down and up, invented and erased spots are counted exactly; with data + weights the 18 recorded blocks reproduce |
| 33 | q12-n2v-recipe (quality pass, SOTA stage 1) | `ExtDatasets.ValidationPlan`, CLI `ext-eval`/`fidelity --split validation`, `train --mask-ratio`, `tools/experiments/q12_n2v.sh` | `Brick=33-q12-n2v-recipe`: the validation plan is exactly the trainer's split; the recorded selection log and Q12's verdict follow the pre-registered rule; with data + runs/q12 the blocks reproduce |
| 34 | ext-data-2 (SOTA stage 1) | `tools/ext_manifest.json`, `tools/ext_data.py`, `ATTRIBUTIONS.md`, BigTIFF in `IO/TiffCodec.cs`, `IO/MrcReader.cs`, `IO/ImageStack.cs` (`StackLayout`), `Data/ExtStacks.cs`, CLI `stack-check`, `stack-info` | `ext_data.py check` (schema, pins, licence policy) and `attributions --check`; `Brick=34-ext-data-2`: ImageJ/tifffile/BigTIFF/MRC fixtures from independent writers read plane by plane at the right position; contradictory metadata is an error; pairs by pattern + substitution; registries = manifest; with data: every download matches its pins and `stack-check` finds the published counts |
| 35 | q2-n2v-stop (quality pass, SOTA stage 1) | `TrainerConfig.Selection` (`ValidationSignal`), `KeepLastEpoch`, `TrainingResult.LastParameters`, `TrainingJobOptions.LastWeightsPath`, CLI `train --select/--patience/--keep/--save-last`, `info --default-n2v`, `fmd-eval --precise`, `tools/experiments/q2_stop.sh` | `Brick=35-q2-n2v-stop`: the loss signal picks the lowest-loss epoch where PSNR would pick another; patience 0 runs the whole budget; best or last weights kept and the last always reported; the recorded choice, verdict (on unrounded FMD scores) and `train --mode n2v` defaults follow the pre-registered rule; with data + runs/q2 the blocks reproduce |
| 36 | roofline-wide (systems S1 + S2) | `Roofline.cs`, CLI `bench --roofline`, `Nn/ConvLayer.Wide.cs` (512-bit forward and input-gradient kernels, `DORA_WIDE_KERNELS=0` turns them off), unrolled taps in `ConvLayer.Blocked.cs`, `PerformanceBench` (interleaved `blocked-256` timings), `tools/ci/perf_budget.json` (`wide_speedups`) | `Brick=36-roofline-wide`: the 512-bit kernels, forced on (any CPU), equal the reference on 200 shapes and whole networks; `bench --roofline` reports peaks, kernels and the stack split; gate 24 checks the 512-bit speedup floor on AVX-512 machines |
| 37 | q19-routed (quality pass, SOTA stage 1; + Q20) | `NoiseDiagnostics.ChooseThreshold`, CLI `fmd-diagnose --validation-seed/--choose-threshold`, `ext-eval`/`fidelity --weights-correlated`, `tools/experiments/q19_routed.sh`; Q20: `Training/RoutedNoise2Void.cs`, CLI `train --route auto|off --out-correlated`, `info --default-n2v-route` | `Brick=37-q19-routed`: the threshold rule; routed training splits by verdict and trains one network per kind; the recorded threshold decision (validation only) equals the shipped threshold, the correlated-network choice and Q19's verdict follow the pre-registered rule, and Q20's re-application (no CARE 2D floor) decides `train --mode n2v`'s routed default, which runs end to end from the CLI; with data + runs/q19 the blocks reproduce |
| 38 | scoreboard (SOTA stage 1, a measurement) | `Data/ExtDerived.cs`, `ExtDataset.Source`/`ExtDatasets.Derived`/`GroupOf`, `Data/FmdExport.cs`, `FmdBenchmark.EvaluatePredictions`, CLI `stack-export`, `fmd-export`, `fmd-eval --predictions`, `ext-eval --precise`, `tools/experiments/scoreboard.sh`, `scoreboard_reading.awk`, `ext_careamics.py --n2v2`; after it, `NoiseResidual.cs` and CLI `noise-residual` (the Tribolium diagnostic; `--stack/--reference/--offset` for time-lapses), `tools/experiments/align_sweep.py`, manifest entry `deepcad-neutrophils-02` | `Brick=38-scoreboard`: derived sets follow the pre-registered splits and keep a patch or cell in one validation group, planes keep their raw values, FMD export = DORA's training plan (never FOV 19), outside outputs scored and clipped like DORA's; the recorded reading follows the pre-registered rule, RESULTS.md and PATHWAY.md name the next brick it gives; the residual measure finds one-axis noise correlation and tells it from misalignment; with data + runs/scoreboard every score reproduces (`scoreboard.sh --rescore`), and with runs/tribolium_diag the diagnostic's blocks |
| 39 | temporal (SOTA stage 2) | `NetConfig.InputFrames` (1 or 3; residual from the centre frame), weights format 4, `ImagePair.Context`, `TrainingMode.Noise2Noise`, `Data/Sequences.cs`, multi-frame `PatchSampler`/`ValidationSet`/`TiledInference`/`FrameDenoiser`, windowed `BatchDenoising`, `SyntheticFluorescence.GenerateSequence`, CLI `train --frames 3 / --mode n2n / --frame-block`, `synth --sequence --drift` | `Brick=39-temporal`: finite differences for a 3-frame first layer (both architectures, unaligned too); single-frame networks unchanged (format 2); the residual comes from the centre frame; endpoints reflected, never clamped, and no neighbour channel ever holds the target frame (5 frames refused for that reason); tiled = whole frame across frame channels; blind spots in the centre frame only; Noise2Noise never sees its target; stacks stream with a 3-frame window (T = 2 included, T = 1 refused); on synthetic still scenes both modes beat single-frame Noise2Void and Noise2Noise's lead turns into a loss with drift; CLI trains and denoises both, and refuses `--mode n2n --frames 3` and 1-frame stacks |
| 40 | timelapse-modes (quality pass, SOTA stage 2, Track A; + its skip-centre build) | `NetConfig.ResidualBase`/`SkipCentre`/`WindowFrames` (skip-centre: input t−1, t+1, output their mean minus a correction), weights format 5, `TrainingMode.SkipCentre`, `Sequences.SkipCentre`/`NeighbourIndices`/`ValidationFrames`/`FrameRange`, `Trainer.Train(train, validation)`, `TrainingJobOptions.Validation`, `SequenceBenchmark.cs`, `SequenceDiagnostics.cs` (post hoc), CLI `train --mode skip-centre --frame-range --validation-range`, `seq-eval`, `seq-diagnose`, `info --default-timelapse`, `tools/experiments/timelapse.sh`, `timelapse_reading.awk` | `Brick=40-timelapse-modes`: no input index, sampler plane, validation patch or inference input ever holds frame t (a shuffled frame t leaves the output bit for bit unchanged); the residual base is the neighbours' mean; finite differences (both architectures, unaligned too); tiled = whole frame; format 5 round-trips and a centre-frame base byte is refused; streaming with a 3-frame window (T = 2 included, T = 1 refused); per-frame validation blocks give every arm the same frames and positions; the masks follow their formulas and a block never reads outside itself; the post-hoc readouts see synthetic flashes, smears and flicker; the recorded reading follows the pre-registered rule, and `train --data STACK`'s default follows it or a recorded veto (it is a veto: none); with data + runs/timelapse the spot check and the readouts reproduce |
| 41 | pilot-core (pilot readiness, core and CLI) | `Data/TimeAxis.cs` (time axis, neighbours along T with every other axis fixed, series), `ImageStack.FromTiff`, axes-aware `BatchDenoising.DenoiseStack(ImageStack)` / `DenoiseFile(axes)` (page order kept, neighbours re-read), `Sequences.Load/ReadSeries(axes)` (one sequence per channel and slice), `DatasetLoader.Planes` (every page), `RoutedNoise2Void.Coherent` (minimum images), one routing decision per stack, `TiffStackWriter`/`EncodeStack` ImageDescription, CLI `--axes`, `diagnose` on stacks, unknown options refused (`Options.Known`); `Pipeline` (`DenoiseRequest`, `TrainRequest`, `Recipes`), `WeightsFile.ContentHash`, training records in provenance, the bridge on `Pipeline`; `IO/Lzw.cs`, `IO/TiffTags.cs` (`TiffResolution`, `TiffPageTags`), `StackMetadata.OmeXml`, `ImageStack.OutputTags`, the Software tag (`BatchDenoising.Software`), named codec refusals; `ResidualCheck.cs`, `DenoiseReport.cs`, `IO/PngEncoder.cs`, `DenoiseRequest.Report`, CLI `denoise --report` | `Brick=41-pilot-core`: on an independent ImageJ hyperstack every neighbour is the same channel and slice one frame away and the output keeps the page order; a stack labelled as slices is refused for time-lapse modes (and accepted with `--axes TYX`), unlabelled planes are frames with a notice, a contradictory declaration is an error; every page is read and an ImageJ stack over 4 GB is refused everywhere; a kind with too few images joins the other, and a stack is routed by its majority; the writer keeps a description and is otherwise byte for byte unchanged; from the CLI: folder training sees every plane, a typo'd option exits 2; fine-tuning the app's model trains a copy as one network, not the routed pair, and its provenance names the build, settings, seed and data; one seed gives one content hash (gate 8: the app's outputs and trained model equal the CLI's); LZW from two independent encoders decodes exactly through every code width and a table reset (old-style refused); other codecs are refused by name with a conversion; a multi-plane OME-TIFF is refused until its axes are declared, and its copy records them; a denoised copy keeps the ImageJ header verbatim and the pixel size on every page, names its DORA build, model and mode in Software, and keeps a tifffile header only where it can't contradict the float32 copy; the residual check tells removed noise (about 0 correlation with the output and between neighbours) from removed structure, the report's residual picture is centred on mid-gray and clipped at the 99th percentile of its size, and a report is one page that fetches nothing, names the input's hash, storage, axes, pixel size, the output's Software tag and the model's content hash (folders refused); a cancel stops training within a step and denoising within a tile, and a cancel during loading stops before training (the app's quit waits for its job) |
| 42 | app (the Godot app to pilot level) | `StackViewer.cs` (+`SaveTargets`), `RoutedAdaptation.cs`, `WorkspacePool.Clear`/`OnlineAdapter` releasing its workspaces, `DenoiseOutcome.Report` (model hashes fixed at run time), the bridge (`LoadImageWithAxes`, `ShowPlane`, `SaveResult`; signals `PlaneShown`, `AxesNeeded`, `ResultSaved`), `MicroscopyViewport.gd`/`Main.tscn` (plane slider, Baseline / Residual view, axes row, Save result…, Open report, progress bar; `Pipeline.Denoise`'s `onProgress`), `godot/tests/app_test.tscn` and its tifffile fixtures; CI job `godot-smoke` runs it; `godot/export_presets.cfg`, `--selfcheck`, `tools/ci/export_app.sh`, `tools/ci/app_selfcheck.sh`, CI jobs `app-export`/`app-selfcheck`, `docs/QUICKSTART.md` | `Brick=42-app`: one plane read at a time, every panel on the first plane's scale, the residual's bound the 99th percentile of its size, outputs of another stack refused; saving never overwrites the input and puts the report beside the output; adaptation goes to the network the plane's noise routes to, each with its own optimizer, nothing held between clicks; a report keeps the model hash it was made with; headless (`GODOT=…`, else SKIPPED; `REQUIRE_GODOT=1` fails): open a calibrated ImageJ time-lapse, step frames with the textures updated in place, denoise, view the residual, adapt (routed), refuse a save over the input, save beside it with the report (6 frames, ImageJ header and pixel size kept by Pillow, the model hash in the report), a new file starts a fresh optimizer, an OME-XML stack opens through the axes choice; progress comes plane by plane (file by file for a folder) and the bar shows the job starting; no Godot `ERROR` lines |
| 43 | pair-check (a result checked without ground truth; the Fiji bridge) | `PairCheck.cs` (estimate MSE(f(A), B) − MSE(A, B)/2, 16 interleaved sub-lattices for the error bars, paired method differences, `EstimateShift`, brightness ratio, `ValidationNotice`, `Caveats`), `PairBenchmark.cs` (FMD FOV 19 pairs, truth from the other captures), `SyntheticFluorescence.GeneratePair` (sub-pixel shifted scenes), CLI `pair-check`, `pair-eval`, `synth --pair`, `--errors-to-stdout`; `tools/fiji/DORA_Denoise.ijm` (+`roundtrip_test.ijm`), `tools/fetch_imagej.sh` (ImageJ 1.54p pinned by SHA-512), the CI step that fetches it (`REQUIRE_IMAGEJ=1`), `godot/icon_macos.svg` (macOS preset only) | `Brick=43-pair-check`: on synthetic pairs the estimate is unbiased, its error bars honest (rms z near 1) and no ordering with a 0.2 dB gap reversed; raw reads the capture noise; a close pair's paired error bar is a fraction of the unpaired one; the shift is found within 0.15 px (0.25 at 5 photons); 0.5 px warns, 0.2 px notes, past 8 px and the same capture twice are refused; dimming and correlated noise warn; both caveats always print; the FMD protocol's truth matches a known field on a miniature tree. Gate: the recorded verdict follows its own counts and the pre-registered rules, the notice quotes them and the app doesn't offer a failed check; `pair-check` end to end; the macro round-trips an ImageJ hyperstack through a real ImageJ under Xvfb and shows dora-bio's error on failure; with FMD + the models the block reproduces |
| 44 | pre-pilot (pre-pilot safety and credibility; a measurement, except part A's warning) | `HarmBenchmark.cs`, `SeedBootstrap.cs`, `ExtDerived` (the exam's split), CLI `harm-eval` (`--choose-threshold`), `seed-bootstrap`, `ext_careamics.py --documented` (the 4-hour first-epoch rule), `tools/experiments/b44_harm.sh`, `b44_seeds.sh`, `b44_documented.sh`, `b44_exam.sh`, `b44_seed_spread.py`, `b44_documented_reading.py`, `b44_exam_reading.py` | `Brick=44-pre-pilot`: the bootstrap on known distributions, the harm and brightness bookkeeping, the split rule on the pits' 48 cells, the warning's threshold chosen on validation only. Gate: part A's verdicts per path and level follow the rule and the threshold is validation's, and the warning ships only if its bar holds (it didn't: no warning text in the pipeline, the report or the app); part B's readings follow the wider interval; part C's runs are complete or stopped by the 4-hour rule, a set with a stopped run isn't read, CARE 2D is reported only, and the others follow the 0.3 dB rule; part D's reading follows brick 38's rule; with the data, models and runs every block reproduces |
| 45 | posterior-blend (quality pass Q3) | `PosteriorBlend.cs` (the blend: N1/N2 noise variance, the box residual estimator, the 3 × 3 edge-aware pass, per-tile weights), `BlendBenchmark.cs` (part A's paths with the eight arms, the cells, the guard, the selection, τ, the test readout), CLI `blend-eval`, `tools/experiments/q3_blend.sh` | `Brick=45-posterior-blend`: the weight stays near 0 where the residual is pure noise and goes to 1 without noise, N1 in the input's own units (positive variance, unit-invariant), tiled inference + whole-frame blend = whole frame, the mirrored box, τ never flags more than 10%, the bars as written. Gate: the validation block's cell counts, guard, choice and τ follow the rule; each test row's bars follow its numbers and its unblended mean and rule equal part A's block; the verdict (not adopted) and the trust readout (not shipped) follow, and neither the blend nor the trust map runs in the pipeline, the report or the app; with FMD and part A's models every block reproduces |
| 46 | n2v2-pieces (N2V2's pieces, Track B's build) | `NetResidualBase.None` / `NetConfig.PredictsSignal` (denoised = net(x)), `NetConfig.TopSkip` (U-Net: e₀ feeds only the pool), `NetConfig.N2v2`, weights format 6, `BlindSpotReplacement` (`BlindSpot.Apply(…, replacement:)`, median of the 5 × 5 window or of the \|dx\| + \|dy\| = 3 ring), `TrainerConfig.Replacement`, `RoutedNoise2Void.Train(…, n2v2UNet:)`, `TrainRequest.Replacement` / `N2v2Unet`, CLI `train --replacement neighbour\|median --n2v2-unet` | `Brick=46-n2v2-pieces`: without the residual the output is the network's own (all-zero parameters give 0; with the same parameters, the residual output and it add up to the input), in Predict, tiling, FrameDenoiser, the trainer's first loss and Adapt to sample; finite differences for every variant (unaligned too); without the top skip the net equals a plain U-Net whose Dec(0,0) weights on e₀ are zero; format 6 round-trips, its bytes are checked (both at their defaults refused) and formats 2–5 are written as before; the median equals a reference that sees only the original patch and the set of blind spots, sentinels planted in every hidden pixel change nothing, even counts take the mean of the middle two, an empty window falls back to the neighbour rule, and the neighbour rule's masks hash as at 5f18f10; the sampler and the validation loss follow `TrainerConfig.Replacement`; routing gives the U-Net option to the independent-noise network only and neither option turns routing off. Gate: both options train from the CLI with routing on, the U-Net is written as format 6 with the replacement in its provenance and denoises; without them the routed U-Net follows the shipped default (format 6 since brick 52) and `--unet residual` gives format 2; the misuses exit 2 |
| 47 | n2v2-ablation (quality pass, Track B: N2V2's pieces against the routed default) | `tools/experiments/n2v2_ablation.sh` (B1–B3 × seeds 2026–2028 on part B's sets, B0 = part B's runs; the structured-only shortcut and its bit-identity retrains; validation scores), `n2v2_reading.py` (the selection), `n2v2_test.sh` + `n2v2_test_reading.py` (the single test, the Q28 readout), `n2v2_check.awk` / `n2v2_test_check.awk` (gate 47's recomputations), `RoutedNoise2Void.Untrained`, CLI `init`, `Recipes.DefaultN2vUNet` / `DefaultReplacement`, `info --default-n2v-pieces` | `Brick=47-n2v2-ablation`: `init`'s network is exactly the one routed training starts from, per seed and variant. Gate: the validation block's means, guard lines and chosen arm follow the rule (B2); the test block's means, fidelity means, each of bar 2's bounds, bars 1 and 3 and the verdict (not adopted) follow its numbers; B0's test means are part B's; `info --default-n2v-pieces` starts `unet=residual replacement=neighbour`, or `unet=n2v2` once brick 52's recorded verdict adopts B2 (gate 52 is then the authority); `init` gives one network per seed, formats 2 and 6; with data/ext and runs/b47 every block reproduces and B2's seed-2026 MreB validation and test scores and fidelity rescore to the same bits |
| 48 | ema (quality pass: a bias-corrected weight average) | `Training/WeightAverage.cs` (ema_t = d · ema_{t−1} + (1 − d) · w_t from 0, ŵ_t = ema_t / (1 − d^t)), `TrainerConfig.EmaDecay` (each epoch validated, checkpointed and kept on ŵ, the optimizer going on from the live weights), `TrainRequest.Ema`, CLI `train --ema D`, `Recipes.DefaultEma` (`info --default-n2v-pieces`' third field), `tools/experiments/ema_ablation.sh` (E1/E2 at d = 0.99 and 0.995, three seeds, validation PSNR and MreB validation fidelity), `ema_reading.py`, `ema_check.awk` | `Brick=48-ema`: constant weights average to themselves, d = 0 is the last step exactly, the formula step by step; d = 0 trains exactly as without the average (both architectures, best and last); with no schedule change the live steps are training's without it; the kept and the last weights score exactly as the epochs that judged them; one seed, one result; the option reaches both routed networks, isn't a recipe option, and is recorded in provenance. Gate: `--ema` trains routed from the CLI and is recorded, out-of-range values exit 2, and the default average follows the recorded verdict; the validation block's means, seed spreads, fidelity means, each arm's eligibility and the choice (E0: no arm eligible, so not adopted and the test splits unused) follow the rule; with data/ext and runs/b48 the blocks reproduce and E2@0.99's seed-2026 MreB validation scores and fidelity rescore to the same bits |
| 49 | naf-blocks (NAFNet-style blocks in the U-Net) | `Nn/NafKernels.cs` (1 × 1 pointwise and 3 × 3 depthwise, each with a register-blocked forward bit-identical to its reference; channel LayerNorm; SimpleGate; the box mean as direct separable window sums, never running sums), `Nn/DenoisingNet.Naf.cs` (one block per level: LN, 1 × 1, depthwise, gate, local channel attention, 1 × 1, × β; LN, 1 × 1, gate, 1 × 1, × γ; β = γ = 0 at the start), `NetConfig.Blocks` / `NafUNet` / `NafAttentionRadius` (windows 15/7/5 at levels 0/1/2; `ReceptiveRadius` counts them: 51 px at depth 2), weights format 7, `RoutedNoise2Void.Train(…, naf:, independentSteps:)`, `TrainRequest.Naf` / `StepsIndependent`, CLI `train --naf --steps-independent N`, `step-time`, `Recipes.DefaultN2vBlocks` (`info --default-n2v-pieces`' fourth field) | `Brick=49-naf-blocks`: finite differences through whole NAF U-Nets (depth 1 and 2, unaligned, N2V2's options; no gradient exactly zero); blocked = reference bit for bit, kernels and whole network; the box mean equals a 2-D loop to 1e-5 and its backward is its adjoint; LayerNorm is per pixel and its gradient right; tiled = whole frame bit for bit (tiles of 16 and 32, both N2V2 options); a pixel just outside the radius never changes the output at any alignment; every block the identity at the start; format 7 round-trips and a wrong blocks byte is refused; training is deterministic. Gate: `--naf` trains routed with its own steps (format 7, recorded) and denoises, `step-time` reports, the misuses exit 2, the default blocks stay conv |
| 50 | naf-ablation (quality pass: NAF blocks against the routed default at equal CPU time) | `tools/experiments/naf_budget.sh` (`step-time` for N0, N1, N2 before any run: 33 steps per epoch for the NAF arms' independent-noise network), `naf_ablation.sh` (N1 `--naf`, N2 `--naf --n2v2-unet`, three seeds, part B's sets; N0 = part B's runs, brick 48's E0 validation scores), `naf_reading.py`, `naf_check.awk` | no unit tests (like gate 25). Gate: the budget's step counts follow its recorded timings; the validation block's means, spreads, fidelity means, each arm's eligibility and the choice (N0: neither arm eligible, so not adopted and the test splits unused) follow the rule; the default blocks stay conv; with data/ext and runs/b50 the routing and validation blocks reproduce, all 24 NAF runs record their budget, and N2's seed-2026 MreB validation scores and fidelity rescore to the same bits |
| 51 | spot-curves (spot detection along a threshold sweep, with a chance control) | `Fidelity.MeasureSpotCurve` / `PoolSpotCurve` / `MatchedNetRecall` / `ChanceShifts` / `SweepK` (the output's spots at k = 2.0–10.0 robust SDs, the reference's fixed at k = 5; chance pairs from three toroidal shifts, (0, H/2), (W/2, 0), (W/2, H/2), averaged per image; net recall = recall − chance recall; M1 = F1 at k = 5; M2 = net recall at a target precision, interpolated against precision at the highest-k crossing, k = 2 if cleaner at every k, a failure if it never reaches it), `SpotCounts`, `SpotCurve`, CLI `fidelity --sweep [--precision-target P]` | `Brick=51-spot-curves`: k = 5 is brick 32's `Measure` bit for bit; recall never rises with k; the registered shifts move every spot on the torus; a perfect output's chance pairs are what its density predicts (13 × density per spot); unrelated detections have net recall near 0; M2's interpolation, equal-precision rule, highest-k crossing and both edge cases. Gate: on a miniature test_mix (`synth` + the bundled model) brick 32's table prints unchanged without `--sweep`, the curve has 17 rows whose rates follow their counts, its k = 5 counts give brick 32's spots found and real, M1 and M2 print, two runs agree, misuses exit 2 |
| 52 | b2-recheck (quality pass: B2 re-checked at matched precision; adopted) | `tools/experiments/b2_recheck.sh` (step1: B0 and B2 on MreB validation, three seeds, plus MreB test and CAREamics reported; step2 only after a recorded pass: the BioSR+ pits' test split, once), `b2_recheck_reading.py` (the blocks; its M2 must match the CLI's), `b2_check.awk` (gate 52's recomputation); on adoption `Recipes.DefaultN2vUNet = "n2v2"`, CLI `train --unet residual|n2v2`, and the experiment scripts of bricks 38–50 and `tools/mdc24/train.sh` name `--unet residual` | `Brick=52-b2-recheck`: routed Noise2Void trains N2V2's U-Net by default, bit for bit the explicit option; `N2v2Unet = false` trains the residual U-Net in format 2; single-network training is untouched. Gate: 3-frame training keeps the residual U-Net and `--frames 3` with N2V2's U-Net is refused in plain words ("is for single-frame training"); every M1, M2, mean, bar and step verdict recomputed from the b2-step1 and b2-step2 blocks (step 2 exists only after step 1 passed); the verdict (adopted) and the default (`unet=n2v2`) follow; with data/ext and runs/b52 the blocks reproduce and B2's seed-2026 MreB validation sweep rescores to the same bits |
| 53 | pilot-io (build: the report's Methods paragraph and the watch folder; spec a6e2cc9) | part 1: `MethodsText.cs` (`MethodsFacts`, `MethodsNetwork`, `RoutingDecision`, `Compose`, `TrainingRecord`, `RoutedClause`), `DenoiseReportData.Routing` / `WindowAxis` (the run's `StackPlan`, through an internal `BatchDenoising.DenoiseFile` overload), the report's Methods section; `godot/tests/smoke_test.gd` keeps its first report; part 2: `WatchFolder.cs` (`IngestTracker`, `WatchFolder.Refusal` / `Publish` / `RemoveLeftovers` / `Run`, `WatchRequest`), CLI `watch --in --out --weights [--weights-correlated] [--report] [--poll-ms 2000] [--once]` (Ctrl+C and SIGTERM stop it), `tools/ci/watch_check.py` (slow writer, output reader) | `Brick=53-pilot-io`: golden paragraphs (the bundled model alone; a routed stack; a routed single image, never "1 of 1"; a 3-frame U-Net; skip-centre; a supervised model alone), the same text in five cultures and on every call, no newline, `<`, link, DOI, "et al." or date, one changed fact changes only its sentence, only file names reach the text whatever paths are passed, the training record found only when complete and the one `Pipeline.TrainingRecord` writes, the report's paragraph is the encoded `Compose` of the run's facts. Gate: from the CLI, two runs (one in de_DE) give the same paragraph, which names the input's and output's SHA-256, the model's content hash, the plane and the tiling, and no path; gate 8: the app's paragraph equals the CLI's; gate 42: a saved report's names the saved copy and its SHA-256. Part 2 tests: a growing file is never ready and a stable one is after two polls, a last-write change alone resets it, empty files never, any-case extensions and ignored suffixes, `.part` renamed needs two more polls, done and failed files wait for a change, the output folder judged on whole path components after canonicalizing (case ignored except on Linux), a published file appears only complete to a reader thread, a failed write leaves nothing, an output is never overwritten (a stale report beside a new one is replaced in one rename) and a leftover temporary file is overwritten, leftovers removed at start (only hidden `.dora-partial`), a run equals `denoise` byte for byte and a restart skips, a stop mid-file leaves nothing. Gate (part 2): `watch` in the background at `--poll-ms 100` with two slow writers (a `.part` renamed, a `.TIF` in pieces) and a reader of `--out` that must never see an incomplete TIFF; outputs equal `denoise`'s; the leftover is removed; `--once` restarts skip both; misuses exit 2 |
| 54 | q3b-blend (quality pass Q3b, pre-registered cbd34da) | `CorrelatedNoise.cs` (N3 = N2 / α, α = g_x g_y / 36, g = 6 − 8ρ̂₁ + 2ρ̂₂ per axis from the noise check, each g clamped at 0, α floored at 0.05), `BlendNoise.CorrelatedImmerkaer` / `CalibrationAtN3` (N4: N1's per-pixel shape rescaled to N3's frame mean), `BlendArm.Q3b` (N3 and N4 at Q3's k9,smooth), `PosteriorBlend.CorrelatedVariance`, `NoiseEstimatorGuard.cs` (`GuardFrame`, `Measure`, `Describe`), CLI `blend-eval --noise-guard`, `tools/experiments/q3b_guard.sh`; part 2: `BlendBenchmark.DescribeValidationQ3b` / `DescribeTestQ3b` / `WarningSigma` (Q3b's two arms, A2′/A4′, τ′ on N3's σ̂), CLI `blend-eval --q3b [--warning-tau]`, `tools/experiments/q3b_blend.sh validation\|test` | `Brick=54-q3b-blend`: α is exactly 1 without correlation (N3 = N2 bit for bit) and N3 stays within 5% of N2 end to end on white noise; on synthetic separable AR(1) noise (ρ 0.3 and 0.6, isotropic and one-axis) Immerkær reads the formula's share within 10%, N3 with the true ρ restores σ² within 10%, and N3 end to end lands in the guard's band and closer to σ² than N2; the clamp and the floor; a frame the noise check can't judge keeps N2; N3 and N4 unit-invariant; N4's frame mean is N3's and its shape N1's; Q3's eight arms unchanged; the guard reads its band in noise SD on each raw and avg2 cell's median and the per-modality means strictly falling, never frame by frame. Part 2: Q3's rule over the two arms (most cells, ties by mean PSNR, an arm with a frame N1 can't calibrate excluded), τ as Q3's, τ′ the largest threshold firing on at most 10% of the validation raw images (round-trip exact), the test block Q3's table plus the warning's counts. Gate: `--noise-guard` without a seed exits 2, `--q3b` with one of Q3's arms or without `--warning-tau` exits 2; nothing of Q3b in the pipeline, the report or the app; the q3b-guard block (required since it ran: PASS) is recomputed from its own numbers; no q3b-validation block after a failed guard, and once recorded its exclusions, counts, bars, choice, τ and τ′ follow the rule; the test blocks are all five levels or none, carry validation's arm, τ and τ′, A1 and A3 equal part A's blocks, the bars follow their rows, and the verdict (all four paths), trust map and diagnostic (pooled per path, never gated) match RESULTS.md's markers; with data/fmd (and runs/q3b) the blocks reproduce |
| 55 | z-context (build: 2.5D context along Z, pre-registered e8f6e01) | `NetContextAxis` (None/T/Z), `NetConfig.ContextAxis` / `AlongZ` / `ZContext`, weights format 8, `Sequences.Volume` / `Regroup` / `LoadVolumes` / `PlaneOf`, `TimeAxis.Resolve(layout, axis)` / `ResolveDepth` (unlabelled planes taken as Z with a notice; T-only stacks and single planes refused), `BatchDenoising.PlaneWindow` (3 slices, `Retain`), `AxialNoise.cs` (blind ρ̂_z, `TrainingClause`, `Warning`), `NoiseResidual.MeasureAxial` (reference ρ_z), `Data/OverlapAudit.cs`, `RoutedNoise2Void.Train(…, alongZ:)`, `TrainRequest.Along`, `DenoiseReportData.Axial` / `MethodsFacts.Axial`, `mdc25-planaria` / `mdc25-planaria-2d` (`ExtStacks`, `ExtDatasets.PlanVolumes`, `ExtDerived.PatchOf`), `tools/ext_data.py` subset streaming (`unpack: subset`, `pins_sha256`), CLI `train --frames 3 --along z`, `synth --volume N --rho-z --rho-x`, `diagnose` on volumes, `noise-residual --along z`, `overlap-audit` | `Brick=55-z-context`: format 8 round-trips its axis and its byte is checked (T or none refused, an unknown axis refused), formats 2–7 are written byte for byte as at e8f6e01 (pinned SHA-256s) and load with no axis or T (formats 4 and 5), the bundled model with none; a Z network computes exactly what a T network with the same weights computes (Predict and gradients, both architectures); the ends mirrored without repeating the edge ((1, 0, 1) and (N − 2, N − 1, N − 2); Z = 2 allowed as (1, 0, 1) and (0, 1, 0); Z = 1 refused); every refusal in plain words; volumes of 2, 3 and 7 slices and a ZCYX hyperstack stream 3 slices at a time and equal whole-volume inference bit for bit with ragged tiles, each slice read once and z − 2 collectable even at the last slice; the 2D and 2.5D plans hold out the same patches; on 256² × 16 volumes ρ_z within 0.02 and ρ̂_z within 0.05 of a planted AR(1) correlation (in-plane 0.75 too), flagged at 0.3 and not at 0; the flag in the training record, the report, Methods (culture-invariant, no paths or markup) and Software; z-context Noise2Void beats per slice by ≥ 0.2 dB on a slowly changing volume; the overlap audit finds a shifted crop exactly and nothing from one shared run, a flat run or an unrelated patch. Gate: both arms train along Z from the CLI (format 8, the record quoting the check and its warning), `denoise` names Z and the check in the report, Methods (the same in de_DE) and Software, format-1 weights still run per plane, `--axes ZYX` declares slices, `noise-residual --along z` fails a planted 0.3, 12 misuses exit 2 writing nothing; with data: Planaria's kept files match their pins, 2,250 pairs, the derived set 32,000/4,000 planes, and both sets' overlap audits reproduce their RESULTS.md blocks (`overlap-tribolium`, `overlap-planaria`) |
| 56 | z-vs-slice (quality pass: 2.5D against per slice, pre-registered e8f6e01 + the notes of 2026-12-03 and 2026-12-04) | `VolumeBenchmark.cs` (`Evaluate`: each patch denoised as `denoise` denoises a volume, one routing decision per patch, every slice scored with CARE's protocol; `Flicker`: brick 40's z-flicker along z; `Summarize`: all and end slices, patches left out), `BatchDenoising.Verdict` (the stack routing rule, public), `ExtDatasets.ValidationVolumes`, `Recipes.DefaultVolume`, CLI `z-eval` (`--split test|validation --seed`, `--scores`, `--patches`), `info --default-volume`, `tools/experiments/z_context.sh train|validation|test` (Z0, Z1, Z0r, S0, S1 × seeds 2026–2028; Z0 on Tribolium is part B's runs, seed 2027 retrained to its content hash), `z_reading.py` (the blocks), `z_check.awk` (gate 56's recomputation) | `Brick=56-z-vs-slice`: a per-slice, a z-context and a routed z-context model denoise each patch exactly as the stream path does (bit for bit, one routing verdict per patch), slices score as `ExtBenchmark`, a T model is refused; z-flicker reads 0 for an affine copy and a·sd(c)/range for per-slice offsets c, scale-invariant; the summary's end slices and left-out patches; the validation volumes are the trainer's held-out patches in Z order. Gate: both guard blocks pass (blind ρ̂_z at most 0.10); the overlap blocks give 143 / 242; Z0r trains exactly where routing sends slices to the U-Net; every mean, difference, mark and verdict recomputed from the validation block (and the test blocks, if any: all patches and non-overlapping must both pass), the verdict markers and `info --default-volume` follow them (not adopted: per slice); with data/ext and runs/b56 the guard blocks reproduce, the routing block and the retrain's hash match the runs, every run is the arm it claims, the validation block equals a fresh reading, `z-eval` equals `ext-eval` on Z0's seed-2026 Tribolium validation slices, and Z1's seed-2026 Planaria validation rescores to the same bits |
| 57 | trace (build: every layer's output exported for probing; owner 2026-12-09, for the Bio-Dora study) | `Nn/DenoisingNet.Trace.cs` (`Trace`, `EnsureTraceable`, `NetTrace`, `TracedLayer`), `ActivationExport.cs` (`TracePlane`, `Write`, `Run`, `TraceSource`), `SyntheticFluorescence.GenerateNoisePair`, CLI `trace --weights --in --out [--plane]`, `synth --noise-pair --rho-x [--rho-y]`, `synth --cells/--filaments/--puncta`, `tools/ci/check_trace.py` | `Brick=57-trace`: every dilated layer recomputes from the one before it with the reference kernels and a U-Net's layers carry their levels, shapes and inputs (enc1a from the pooled enc0b; final from dec0b), the output equals Predict's, tiled inference's and (in the input's units) denoise's bit for bit, a trace leaves the workspace as it found it; NAF, FiLM, multi-frame and unaligned U-Net inputs refused in plain words; the export holds the trace byte for byte (input, layers, output, parameters, trace.json's shapes, offsets, normalization, noise check and content hash), a run refuses before writing and traces a folder by stem; a noise pair has one truth, variance λ in both frames, correlation ρ_x^\|dx\| ρ_y^\|dy\| in one and 0 in the other from the same innovations, ρ = 0 equal bit for bit, and brick 14's check tells the two apart at the default density. Gate: `synth --noise-pair` writes both folders and the truth; the bundled model traces a folder and an untrained U-Net (`init`) an image, read by an independent stdlib reader (`check_trace.py`: shapes, the output rule on every pixel, the dilated network's first and last layers recomputed, the noise check), two runs byte-identical; 6 misuses exit 2 writing nothing |
Gates 11–15 and 21 need the dataset (the reproductions in gates 15 and 21 also need the weights from `tools/experiments/`) (`tools/fetch_fmd.sh`, about 9 GB into the gitignored `data/fmd/`). Without it, their
data-dependent part reports SKIPPED (exit code 77) while the pins, unit tests and RESULTS.md checks still run. CI has
no data and must not download it.

Rules:
1. **Work on one brick at a time.** Put new code in the lowest brick it belongs to, and give it tests tagged
   `[Trait(Bricks.Trait, Bricks.X)]`. Iterate with `./bricks.sh --only N`.
2. **A brick is done when `./bricks.sh N` is green**, meaning gate N and every gate below it. Then commit
   (`brick N (<name>): …`) before starting the next brick. Never build on a red gate.
3. **Dependencies only point down.** A change to a lower brick re-opens every brick above it, so run the full
   `./bricks.sh` before pushing.
4. **To add a brick:** add a constant to `tests/DoraBio.Core.Tests/Bricks.cs` (and its `Known` set), add a `gate_N`
   with `NAMES`/`CHECKS` entries in `bricks.sh`, add a planted bug for it to `MUTATIONS` in `bricks.sh` (so the
   self-test proves the new gate can fail), and add a row to this table.
5. A gate must never pass vacuously. Test gates fail if they match zero tests, gate 0 fails on an untagged
   test class, and `./bricks.sh --self-test` (part of gate 9, so it runs in every full run and in CI) plants
   one bug per gate 0–7 and requires each to turn red. If code moves on and a planted bug no longer applies,
   the self-test fails and says so: update `MUTATIONS`.
6. **Documentation is part of the brick.** Every public member needs XML docs (`/// <summary>`, plus `<param>`
   for record parameters). The compiler enforces this for the core and CLI (gate 0) and `bricks.sh` enforces it
   for `godot/scripts/*.cs` (gate 7). Beyond the tags, comment the *why* and the math: formulas for numeric
   code, file-format primers for codecs, invariants (exact tiling, reproducible gradient sums) where they're
   relied on. GDScript uses `##` doc comments on exports and functions.
7. **Alternate building and improving.** From brick 25 on, every other brick is a quality pass: the top item of the
   quality backlog in `PATHWAY.md`, pre-registered there (candidate, bar, adoption rule) before anything is measured,
   chosen on validation data, recorded in `docs/RESULTS.md`, and gated so the shipped defaults follow the evidence.
   A missed bar still completes the pass; record it and move on.
8. **CI is the shared gate, and it's spent thoughtfully.** The full gate set (Godot gate 8 mandatory) runs on
   GitHub Actions for PRs into `main`, pushes to `main` and manual "Run workflow", never for docs-only changes.
   Gate 9 enforces that policy. On working branches the local `./bricks.sh` is the gate, so run it (with
   `GODOT=…`) before every push and never push red. Don't trigger CI runs that a local run already answers.
   If CI goes red, fixing it comes before anything else.

## Commands (all verified in a Linux container without a GPU)

```bash
cd dora-bio
./bricks.sh                                               # all gates in order (~2 min incl. self-test; GODOT=… for gate 8)
./bricks.sh --only 3                                      # iterate on one brick
./bricks.sh --self-test                                   # plant one bug per gate; each must turn red (~1 min)
tools/fetch_fmd.sh                                        # FMD dataset, ~9 GB, into data/fmd/ (needs drive.usercontent.google.com)
tools/fetch_ext.sh                                        # core tier (DeepBacs, CARE 2D, W2S), ~0.9 GB, into data/ext/ (needs zenodo.org)
tools/fetch_ext.sh mdc25-tribolium                        # one benchmark set by name; --full = all of them (~58 GB)
tools/fetch_ext.sh deepcad-neutrophils-02                 # brick 40's motile time-lapse: pair 02 of the neutrophil record (5.6 GiB)
dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll stack-info --in STACK.tif   # axes, shape, format of any stack
dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll fmd-eval --weights W.bin --root data/fmd   # held-out test_mix
tools/experiments/p2_fmd.sh                               # retrain + evaluate every P2 model (~45 min CPU)
tools/experiments/p3_struct.sh                            # P3: plain vs structured blind spots (~50 min CPU)
tools/experiments/p3_vst.sh                               # P3: with and without variance stabilization (~16 min CPU)
tools/experiments/p4_arch.sh                              # P4: U-Net vs dilated network (~21 min CPU)
CAREAMICS_PYTHON=VENV/bin/python tools/experiments/scoreboard.sh   # brick 38 scoreboard (~2 h CPU; --rescore DIR re-scores only)
tools/experiments/timelapse.sh                            # brick 40: 4 time-lapse arms x 2 DeepCAD-RT movies (~1 h training + 40 min scoring)
tools/experiments/b44_harm.sh                             # brick 44 A: four paths at every FMD level, the warning's threshold
tools/experiments/b44_seeds.sh                            # brick 44 B: seeds 2027 and 2028 for DORA, N2V and N2V2 (CAREAMICS_PYTHON=…)
CAREAMICS_PYTHON=VENV/bin/python tools/experiments/b44_documented.sh   # brick 44 C: CAREamics as documented (~20 h CPU; resumable)
python3 -I tools/experiments/b44_documented_reading.py runs/b44/documented runs/b44/seeds/scores runs/scoreboard \
  runs/b44/seeds/s2027 runs/b44/seeds/s2028                # part C's recorded block from its run files
tools/experiments/n2v2_ablation.sh                        # brick 47: B1-B3 x 3 seeds, validation selection (~3 h CPU)
tools/experiments/n2v2_test.sh                            # brick 47: the single test, only if validation chose B1-B3
tools/experiments/ema_ablation.sh                         # brick 48: E1/E2 x 2 decays x 3 seeds, validation selection (~4 h CPU)
dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll step-time --naf   # brick 49: one training step and one 512² denoise, timed
dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll fidelity --dataset deepbacs-mreb --split validation --seed 2026 \
  --weights W.bin --sweep --precision-target 0.46   # brick 51: the spot curve, M1 and M2
tools/experiments/naf_budget.sh && tools/experiments/naf_ablation.sh      # brick 50: the equal-time budget, then N1/N2 x 3 seeds (~3 h CPU)
tools/experiments/b2_recheck.sh step1 && tools/experiments/b2_recheck.sh step2   # brick 52: B2 at matched precision
dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll watch --weights W.bin --in IN/ --out OUT/ --report   # brick 53: a watch folder (minutes)
dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll blend-eval --root data/fmd --validation-seed 2026 --noise-guard   # Q3b: the estimator guard (no model)
tools/experiments/q3b_guard.sh && tools/experiments/q3b_blend.sh validation   # Q3b: the guard, then A2'/A4' + selection (~1 h CPU)
tools/experiments/q3b_blend.sh test                       # Q3b: the single test, only after the validation block is pushed
tools/fetch_ext.sh mdc25-planaria                         # brick 55: Planaria's pinned subset, streamed from its 16 GB archive (keeps 1.2 GB)
dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll train --data VOLUMES/ --out runs/z.bin --mode n2v --frames 3 --along z   # z context
dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll noise-residual --along z --dataset mdc25-planaria-2d   # brick 56's guard: rho_z per region
dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll overlap-audit --dataset mdc25-planaria-2d   # test patches sharing voxels with training
tools/experiments/z_context.sh train && tools/experiments/z_context.sh validation   # brick 56: 25 runs (~1 h CPU), then the validation block
python3 -I tools/experiments/z_reading.py validation runs/b56/val   # brick 56's recorded validation block
tools/fetch_ext.sh mdc24-hagen && tools/mdc24/train.sh hagen   # MDC24: DORA's default on one board (weights in runs/, never committed)
tools/mdc24/build.sh hagen && tools/mdc24/test_run.sh hagen    # its container (needs a Docker daemon) and the offline check
dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll seq-eval --stack LOW.tif --reference HIGH.tif --frames 1370-1669 --weights W.bin
dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll fmd-noise --root data/fmd   # is the real noise pixel-independent?
dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll diagnose --in IMAGE          # the same question, without ground truth
dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll synth --out PAIRS --count 8 --noise-pair --rho-x 0.6   # brick 57: matched pairs
dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll trace --weights W.bin --in PAIRS/correlated --out TRACES   # every layer, raw float32
dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll bench --json bench.json   # timings (~1 min; --quick: seconds)
dotnet test DoraBio.sln                                   # all tests at once, ~5 s
tools/ci/test_loop.sh 5 /tmp/loop                         # the suite 35 times under JIT/GC variations, TRX logs kept (~15 min)
tools/ci/publish_smoke.sh linux-x64                       # one self-contained executable (win-x64, osx-arm64 in CI), run end to end
GODOT=… tools/ci/export_app.sh                            # the desktop app for Linux, Windows, macOS into bin/app/ (needs the .NET
                                                          # export templates); self-checks the Linux build (--headless -- --selfcheck)
dotnet run --project tools/DoraBio.Cli -c Release -- synth --out data/synth --count 10 --size 256
dotnet run --project tools/DoraBio.Cli -c Release -- train --data data/synth --out runs/w.bin --mode n2v
cd godot && dotnet build && godot --headless --path . --import \
  && godot --headless --path . res://tests/smoke_test.tscn  # exit code 0 = pass
```

`godot` must be the **.NET** build of Godot 4.5.x. `data/` and `runs/` are gitignored.

Scripts in `tools/ci/` also run on the Windows (Git Bash) and macOS runners, so a local Linux run doesn't prove them:
macOS has bash 3.2 (an empty array is unbound under `set -u`; no `mapfile`, no `${x,,}`) and no GNU `timeout` (use
perl's `alarm`, as `app_selfcheck.sh` does); Windows prints `\r\n`. Brick 42's first macOS self-check failed on an
empty `"${limit[@]}"` before the app ever started.
ImageJ macros (`tools/fiji/`): plain `ij.jar` throws `HeadlessException` on any `run("…")` under `java.awt.headless`
(it builds its menus on first use), so gate 43 runs it under `xvfb-run`; a macro error opens a modal dialog that waits
forever, hence `timeout`; the macro language can't assign a comparison (`b = s != "";` is a syntax error); `exec()`
returns standard output only (the macro passes `--errors-to-stdout`); calling a function for its side effect prints its
return value in batch mode (`deleted = File.delete(…)`). `tools/fetch_imagej.sh`: Maven Central answers rate-limited
clients with a text page and HTTP 200, so only the SHA-512 decides.

## Rules: don't regress these

1. **Core stays pure.** No `using Godot` and no NuGet packages in `src/DoraBio.Core`. Anything Godot-specific
   (FileAccess, res:// and user:// paths, Image, signals, threading) belongs in `DoraBioBridge.cs`.
2. **Never block Godot's main thread.** Denoise, adapt and train go through `DoraBioBridge.RunJob`
   (thread pool, one job at a time). Results return via `CallDeferred`. The bridge becomes idle *before* the
   continuation emits result signals, so handlers may start the next job.
3. **No 8-bit anywhere in the data path.** Images are `float` end to end. Display uses `Image.Format.Rf`
   textures with a shared min/max window in `contrast_stretch.gdshader` and `KeepAspectCentered`.
   Never use `Image.LoadFromFile` for microscopy data, and never clamp normalized intensities in training
   or inference (clamping the noise tails biases a denoiser).
4. **Gradients are tested.** Any change to `ConvLayer`, `DenoisingNet` or the loss must keep
   `GradientTests` (finite differences) passing. Mutation-checked: a mirrored-tap bug fails all 3 cases.
   The register-blocked kernels (`ConvLayer.Blocked.cs`) must stay **bit-identical** to the reference row kernels
   (`ForwardReference`/`BackwardReference`): same terms, same order per output value, separate multiply and add.
   Never use a fused multiply-add there; it would change results and break the recorded FMD reproductions.
   The 512-bit kernels (`ConvLayer.Wide.cs`) follow the same rule, and only where SIMD lanes are pixels (forward, input
   gradients). The weight-gradient kernel sums across pixels, so its lane width is part of its rounding: it stays on
   `Vector<float>` (256 bits on AVX2/AVX-512 machines; .NET 8 never makes `Vector<T>` wider). So training is bit-identical
   only between machines with the same `Vector<T>` width (128 bits on an SSE-only CPU rounds the weight-gradient sums
   differently); inference, whose kernels put pixels in the lanes, should reproduce on any tier (S11 checks it).
5. **Tiled inference must equal whole-image inference** (`TiledInference` margin = receptive radius,
   clipped at image edges). Covered by `TiledInferenceMatchesWholeImage`.
6. **Optimizer state persists** across online adaptation (`OnlineAdapter`). A fresh Adam at t = 1 is a sign-step
   (v1's bug). Adaptation never saves implicitly. The user clicks Save, and the UI shows "unsaved changes".
7. **Learning rate only decays** (×0.85 after `PlateauPatience` epochs without a new best). The best weights
   are snapshotted and restored at the end, and checkpointed to disk at each new best.
8. **Validation is held out by FOV** (`ImagePair.GroupId`). Frames of one field of view never straddle the split. In
   a derived set, `group__plane.tif` files share their group (`ExtDatasets.GroupOf`): one Tribolium patch, one BioSR+ cell.
9. **Journey log lifecycle:** a session opens only when training starts. Every epoch is appended and saved.
   The session ends as `completed` or `failed: …`. Inference-only launches write nothing.
10. **Noise2Void routes by default since Q20** (`RoutedNoise2Void`): the noise check sends images with independent noise
    to the U-Net under rule C and images with correlated noise to the dilated network with diamond-2 structured blind
    spots. That is the only place structured blind spots are on by default; gate 37 checks it against the recorded
    verdicts. Since brick 52 the independent-noise U-Net of single-frame training is N2V2's (no residual, no top skip;
    gate 52 checks it against the recorded verdict; `--unet residual` trains the earlier one, and the experiment scripts
    of bricks 38–50 name it). 3-frame training keeps the residual U-Net: N2V2's is a single-frame network.
    `--route off` or any explicit recipe option trains one network with Q2's defaults (gate 35).
    **In single-network training, structured blind spots and variance stabilization are opt-in** (`--struct auto`, `--vst`): on FMD the first
    wins on noisy input and loses on clean input (and one network trained on mixed data loses on the independent
    images), and the second lost overall (docs/RESULTS.md, P3). Don't make either a default without new held-out
    evidence. Choose footprints and other settings on validation data, never on test_mix. Noise conditioning
    (`--condition noise`, Q13) is opt-in for the same reason: it lost to the plain U-Net on every seed.
    The same goes for the architecture: by P4's rule the dilated network is the default (the U-Net won supervised,
    +0.98 dB, but lost Noise2Void); gate 21 fails if `NetConfig.Default` disagrees with the recorded results.
    **Time-lapse modes are opt-in** (brick 40): `train --data STACK` with neither `--mode` nor `--frames` refuses and asks
    for one (`info --default-timelapse` = none). Skip-centre won the pre-registered comparison but flickers frame to
    frame; gate 40 checks the default against the recorded verdict and the recorded veto.
    **Z context is opt-in** (brick 55): `train --frames 3 --along z` trains each slice with its neighbours (routed Noise2Void,
    both networks, or supervised); without it a volume trains per slice. Brick 56 kept per slice as the default for both modes (`Recipes.DefaultVolume`; gate 56 checks it against the recorded verdicts).
11. **Never train on FMD's test FOV (19).** `FmdOptions.ExcludedFovs` defaults to it, the CLI doesn't expose it, and
    gate 12 proves test_mix is FOV 19 and absent from the training plan. Report results on test_mix only.
12. **Don't commit FMD or external data, or weights trained on them, without a license decision.** The data is CC BY-SA 4.0;
    data/ and runs/ are gitignored. Credit Zhang et al., CVPR 2019 wherever FMD numbers appear.
    **A model DORA ships trains only on synthetic data and manifest datasets marked `train`** (CC BY 4.0 / CC0; owner
    decision 2026-11-26). FMD is `eval-only`. A new dataset goes into `tools/ext_manifest.json` first (Zenodo MD5 and
    size; the SHA-256 is pinned from the first verified download), then `ATTRIBUTIONS.md` is regenerated; check a
    record's per-file terms, not just its licence field (Aydin's CC BY 4.0 record holds CC BY-SA and unlicensed files).
13. **Label synthetic things as synthetic.** The bundled sample and weights come from `SyntheticFluorescence`.
    Don't describe them as real microscope data, and don't claim real-data accuracy that hasn't been measured.
14. **Stacks stream; nothing older than the model's window is held.** For a single-frame model that window is the
    page itself; for a 3-frame model (brick 39) it is t−1, t, t+1, so page t is written once t+1 is read and page t−2 is
    then collectable (`TemporalTests`). A skip-centre model (brick 40) streams with the same window
    (`NetConfig.WindowFrames` = 3), but its input is only t−1 and t+1: frame t sets the intensity map and the noise check,
    never a network input plane (`SkipCentreTests`). Since brick 41 the neighbours are the same channel and slice one frame
    away along the stack's time axis (`TimeAxis`), re-read from the file for each page, so a hyperstack keeps its page order
    and nothing beyond a page and its two neighbours is held, whatever lies between consecutive frames. `BatchDenoising` reads a page, denoises it, writes it, and lets it
    go; `FrameDenoiser` keeps the inference workspaces for its lifetime instead of reallocating them per frame. Gate 28
    checks both (weak references, and peak memory flat in stack length). Every frame, stack page or single image, goes
    through `FrameDenoiser.Denoise`, so they can't drift apart. Every parallel loop that rents from a `WorkspacePool`
    passes `WorkspacePool.OnePerCore()`, and a pool lives as long as its run (`ValidationSet` keeps one): a pool per epoch
    plus uncapped loops is how training on a 10 MB volume reached 2.7 GB resident (brick 41; now 0.2 GB).
    A z-context model (brick 55) streams the same way along Z: slice z with z − 1 and z + 1 (mirrored at the ends, never the
    edge repeated), each slice read from the file once (`PlaneWindow`, 3 slices, `Retain`), so z − 2 is collectable even at
    the last slice, and the output equals whole-volume inference bit for bit (`ZContextTests`).
15. **A noise-conditioned network's condition is per frame, never per tile or patch.** `TiledInference` measures it once
    on the whole normalized frame and gives every tile the same value; training measures each training image once. A
    per-tile value would differ between tiles and break exact tiling (the same goes for anything global: percentile
    normalization, or channel attention that pools over the image). FiLM is folded into the convolution weights
    (`DenoisingNet.Film.cs`), so the kernels and their bit-identical blocked versions are untouched.
16. **One entry point.** `dora-bio denoise` and `dora-bio train` only map options to a `DenoiseRequest` or
    `TrainRequest`, and the app builds the same records: `Pipeline` decides mode, recipe, routing, axes and what is
    written. A decision made in `Program.cs` or `DoraBioBridge.cs` instead drifts the app away from the CLI. Gate 8
    checks the app's denoised and baseline TIFFs are byte-identical to the CLI's and that a model it trains has the
    CLI's content hash (`WeightsFile.ContentHash`: architecture and weights, not provenance or save time).

## Godot ⇄ C# gotchas

- From GDScript, C# members keep **PascalCase**: `bridge.StartDenoise()`, `bridge.DenoiseFinished.connect(f)`.
  Signal names drop the `EventHandler` suffix (`DenoiseFinishedEventHandler` → `DenoiseFinished`).
- A C# signal named `X` generates an event `X`, so no other member may be called `X` (that's why it's `WriteLog`).
- `Godot.Environment` shadows `System.Environment` in bridge code; qualify it.
- Children are `_Ready` before parents. The UI calls `bridge.DescribeModel()` after connecting signals,
  because `ModelChanged` was already emitted during the bridge's `_Ready`.
- C# Godot projects **cannot export to the web** (Godot 4.5). Desktop and mobile only.
- GDScript's `%` formatting has no `%g`: `"%.3g" % x` prints an `ERROR: String formatting error` and leaves the text
  unformatted (it broke the epoch log in brick 41 and a caption in brick 42). Use `%.4f`. Gates 8 and 42 fail on any
  `ERROR` line Godot prints, so such a slip can't hide behind a passing test.
- Headless Godot's dummy renderer doesn't give texture contents back (`ImageTexture.get_image()` keeps the first
  image after `update`): check what a panel shows on the image the bridge emitted, not on the texture.
- Save paths: user weights `user://dora_bio_weights.bin` (and its `.correlated` companion after routed training),
  journey `user://dora_bio_journey.json`, each denoise's outputs `user://dora_bio_denoised.tif` and
  `user://dora_bio_baseline.tif` and its report `user://dora_bio_report.html` (Save result copies the TIFF and writes the
  report beside it); a res:// image is copied to `user://inputs/` first, so the pipeline opens a real file. The bundled
  model at `res://models/` is a read-only fallback.

## File formats

- **Weights** (`WeightsFile`): `"DORABIO\0"`, u16 format = 2 (3 for a noise-conditioned network), model version
  `"2.0.0-bio"`, provenance string, saved-UTC ticks, architecture byte (0 dilated, 1 U-Net), then features + layer
  count + dilations[] (dilated) or features + depth (U-Net), format 3 only: conditioning byte + u16 generator hidden
  units (16), format 4 only (a 3-frame network, brick 39): u8 input frames, format 5 only (a skip-centre network, brick 40):
  u8 input frames (2) + u8 residual base (1 = the neighbours' mean), format 6 only (brick 46: no residual or no top skip):
  u8 residual base (0 = the frame, 2 = none) + u8 top skip (0 removed, 1 kept; not both at their defaults), format 7 only
  (brick 49: a NAF U-Net): u8 residual base + u8 top skip + u8 blocks (1 = NAF), format 8 only (brick 55: a z-context network):
  u8 input frames (3) + u8 context axis (2 = Z; a file saying T or none is refused), then parameter count, float32 LE[], CRC-32.
  Formats 4 and 5 load as T networks (they read neighbouring frames); every other earlier format as a single-plane network.
  Plain networks still write format 2, byte for byte as before. Format 1 (no architecture byte, always dilated:
  the bundled model) still loads. v1 JSON `.dat` files are rejected with a clear message.
- **Images out:** TIFF, uint8/uint16/float32, uncompressed or Deflate, single pages or multi-page stacks
  (`TiffCodec.EncodeStack`, or `TiffStackWriter` page by page: the file is a valid TIFF after every page), optionally with
  `TiffPageTags` (brick 41; without them, byte for byte as before): ImageDescription (270) and Software (305) on the
  first page, XResolution/YResolution/ResolutionUnit (282/283/296) on every page. A denoised copy
  (`ImageStack.OutputTags`) keeps an ImageJ header verbatim, a tifffile header only where it can't contradict the float32
  copy (shape and axes, never a dtype; dropped for RGB), never OME-XML (it records the input's pixel type), and, when
  axes were declared on a file without a header, writes them as a tifffile header; plus the input's pixel size. DORA's
  provenance goes in Software, never the description: `DORA <version>; denoised <mode>; model sha256:…[; correlated-noise
  model … used/not used (noise check …)][; variance-stabilized]` (the baseline's says it isn't DORA's output).
- **Reports out** (`denoise --report FILE.html`, brick 41; one image or stack): one self-contained HTML page (styles
  inline, the picture as a PNG data URI, nothing fetched): the residual check pooled over every plane (residual vs
  output and neighbour correlations, net brightness change, RMS change), raw | denoised | residual of the middle plane
  (residual centred on mid-gray, clipped at the 99th percentile of |residual|, never min–max), the input's SHA-256,
  storage, axes and pixel size, the output's SHA-256 and Software tag, each model's provenance and content hash; since
  brick 53 a Methods paragraph (`MethodsText.Compose`): one plain paragraph from recorded facts only (the build, the mode,
  each network's architecture, content hash and its training record quoted verbatim, never the free-text description; the
  routing decision, saying so when no noise check ran; the tile core and margin; file names and SHA-256s, never paths),
  invariant culture, no dates, quality claims or citations; `<p id="methods">`, which gates 8, 42 and 53 read.
- **Images in:** TIFF and BigTIFF (8/16/32-bit int/float; none/LZW/Deflate/PackBits; predictor 2; LE/BE; strips;
  multi-page) and PNG (8/16-bit gray/RGB(A), all filters). LZW (`Lzw`, brick 41) is TIFF 6.0's: checked against libtiff's
  and imagecodecs' encoders through 12-bit codes and table resets. Not supported, each with a clear error: old-style
  (pre-6.0) LZW, other codecs (named, e.g. "TIFF compression 50000 (Zstandard)", with a plain tifffile conversion and
  the `--axes` to give the copy), tiled TIFF, palettes, interlaced PNG, **HDF5**. A multi-plane OME-TIFF is refused until
  `--axes` names its planes (DORA doesn't read OME-XML, and won't guess frames).
- **Stacks** (`ImageStack`): TIFF/BigTIFF stacks, with the shape from ImageJ's description (pages in CZT order:
  channels fastest, then slices, then frames) or tifffile's JSON (`{"shape": …, "axes": …}`), else one plane per page;
  and MRC (modes 0/1/2/6/12, either byte order). Axes: T time, Z depth, C channel, S separate fields of view, P raw SIM
  patterns, I unlabelled. A dataset declares its axes (`ExtStacks`), because files mislabel them (ImageJ calls W2S's
  fields of view "slices", and MDC25 stores 16-slice patches as "channels"); a declaration must fit the file's shape.
- **Datasets** (`DatasetLoader`): `noisy/`+`clean/`; FMD (`FmdDataset`: the dataset root, one category, or
  `test_mix`, checked against the real download by `dora-bio fmd-check`); or a flat folder (Noise2Void only).
