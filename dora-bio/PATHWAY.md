# DORA v2.0-bio development pathway: P0 → P10

The plan from today's state to a released, real-data-validated tool. It extends the
[brick-by-brick workflow](CLAUDE.md#brick-by-brick-workflow-how-this-project-is-built-follow-it): **each phase is a
group of bricks, and each brick adds a gate to `bricks.sh`.** Phases are ordered so the biggest unknowns are
settled first, and so every phase builds only on phases that are already green.

## Status

| Phase | Theme | Risk it removes | Status |
|---|---|---|---|
| **P0** | Foundation | "does any of it work?" | ✅ done (`41e2c6f`): bricks 0–8 green, docs enforced |
| **P1** | Continuous gates (CI) | regressions slipping in between sessions | ✅ done: bricks 9–10, [CI run #1](https://github.com/Andraszao/project-dora-ml/actions/runs/45617118232) green |
| **P2** | Real-data truth (FMD) | performance on real microscopes is unmeasured | ✅ done: bricks 11–13, [results](docs/RESULTS.md) on 48 held-out FMD images |
| **P3** | Noise-model fidelity | Noise2Void's assumptions failing on real cameras (measured in P2 on widefield) | ✅ done: bricks 14–17, [results](docs/RESULTS.md#p3-correlated-noise-and-structured-blind-spots) |
| **P4** | Model capacity (U-Net) | the small CNN being the ceiling | ✅ done: bricks 18–21, [results](docs/RESULTS.md#p4-a-u-net-against-the-dilated-network) |
| **P5** | Performance | slowness on large frames and stacks | ✅ done: bricks 22–24 (2.1× faster denoise, bit-identical) |
| **P6** | Stacks, time-lapse, batch | **single 2-D frames only** | 🚧 in progress: 25 (quality, Q1), 26 `tiff-stack-write`, 27 (quality, Q10), 28 `cli-batch`, 29 (quality, Q13) done; next `ui-stack`, then 31 (quality, Q12) |
| **P7** | Analysis UX | can see but can't measure or export | planned |
| **P8** | Model and session management | adaptation lost on restart; no way back to a known-good model | planned |
| **P9** | Format coverage | "my file won't open" (LZW, OME-TIFF, HDF5) | planned |
| **P10** | Release | only runs from the editor or CLI | planned |
| **FV** | Field validation (alongside P6–P10) | nobody outside this repo has used DORA or compared it with their current tool | 🚧 in progress: 30 `ext-data`, 31 `ext-bench` (Q18: supervised at parity with CARE, Noise2Void 0.7 dB behind), 32 `quant-fidelity` done; the pilot waits for Q12 |
| **SOTA** | [Road to state of the art](#road-to-state-of-the-art-stages-15-agreed-2026-11-26) (stages 1–5, bricks 33–61+) | DORA trails the standard self-supervised tool and has no broad scoreboard | 🚧 in progress: 33 (Q12: not adopted, blocked only by the U-Net's early stop on FMD) 34 `ext-data-2` (benchmark data pinned, stack readers) and 35 (Q2: not adopted by 0.0006 dB on FMD; longer Noise2Void training learns correlated noise) done; 36 (S1 + S2: roofline, 512-bit kernels, 1.3–1.6×) and 37 (Q19: 33.24 dB on FMD without ground truth; not adopted on CARE 2D's floor, then adopted under Q20, so `train --mode n2v` now routes) done; 38 (scoreboard: competitive with CAREamics N2V/N2V2 on all five sets with one seed, +1.76 dB on FMD; with three seeds, brick 44, an interval on FMD and Tribolium only) done; 39 (Noise2Noise from neighbouring frames + the 3-frame spatiotemporal blind spot, built and gated) done; 40 (Track A: A4 adopted by the pre-registered rule, then vetoed post hoc for frame-to-frame flicker; no time-lapse default) done; 41 (pilot readiness, core and CLI: stacks by their axes, one entry point for the CLI and the app, LZW and metadata, `--report`, single-file builds tested on three systems, training memory 2.7 → 0.2 GB) done; 42 (the Godot app to pilot level), 43 (checking without ground truth: failed its FMD test, flagged; the Fiji bridge) and 44 (pre-pilot safety: harm on cleaner inputs and no warning that passes; three seeds; CAREamics as documented, MreB behind) done; next the blind submission and the pilot, then (owner, 2026-11-29) Q3's posterior blend and NAFNet blocks, with Track B in their place and EMA moved down: 45 (Q3's blend), 46–47 (Track B, N2V2's pieces), 48 (EMA) and 49–50 (NAFNet blocks at equal CPU time) done, none adopted; 51–52 (spot curves; B2 adopted at matched precision) and 53 (pilot I/O: the Methods paragraph, `watch`) done; 54 (Q3b: the raw cost cut to 0.28–0.78 dB, the harm on cleaner frames back; not adopted) done; 55 (the 2.5D build: z context opt-in, weights format 8, volumes streamed three slices at a time, the z checks; Planaria's subset pinned, both overlap audits recorded) done; next 56 (z context against per slice, pre-registered 2026-12-03) |
| **SYS** | [Systems track](#systems-track-speed-big-data-and-the-viewport-as-an-instrument-proposed-2026-11-26) (S1–S10, alongside stages 1–5) | CPU kernels estimated at about a tenth of peak; stacks bigger than memory can't be browsed; the viewport shows results but measures nothing | 🚧 S1 + S2 done (brick 36: compute-bound everywhere, 512-bit kernels 1.3–1.6×, bit-identical); S3–S9 with stage 5; S10 (GPU inference, forward only, Godot app) approved |

## Phase protocol (applies to every phase)

1. **Open:** add the phase's gates to `bricks.sh` first, as failing tests or explicit SKIPs with a reason, so
   "done" is defined before any code is written. Mark the phase "in progress" in the table above.
2. **Build:** one brick at a time. Iterate with `./bricks.sh --only N`, finish with `./bricks.sh N`, and commit
   `brick N (<name>): …` only when green. Docs are part of the brick (rule 6 in `CLAUDE.md`).
3. **Close:** full `./bricks.sh` green (with `GODOT=…`), README "What's verified" updated with **measured**
   numbers and the command that produced them, this table updated, then a commit `P<n> done: …`.
4. **Never start P(n+1) while P(n) is red.** Lower phases may be reopened. A reopened phase re-runs every gate above it.
5. **Alternate building and improving (from brick 25 on).** After every build brick, the next brick is a **quality
   pass**: the most valuable open item in the [quality backlog](#quality-backlog-quality-passes), an improvement to
   DORA's results or a revision of an earlier decision. So the pathway reads build, quality, build, quality, …

### Quality-pass protocol

1. **Pick** the highest-value open backlog item (re-rank first if the last brick taught something new).
2. **Pre-register before measuring:** write the candidate change, the bar and the adoption rule into the item's row,
   and commit them with the pass. The rule says what ships if the bar is met *and* if it isn't.
3. **Measure honestly:** choose settings on validation data (held-out training FOVs), score test_mix once for the
   final comparison, and say so when a design was revised after seeing test results.
4. **Record** the numbers in `docs/RESULTS.md` as verbatim blocks. The pass's gate re-runs them when the data and
   weights are present, and checks that the shipped defaults and the recorded verdict follow the rule.
5. **A miss still completes the pass** ("measured, not adopted"), so the pathway never stalls on a hypothesis that
   didn't pan out. Whatever was learned goes back into the backlog.

Brick numbers below continue from P0's 0–8. Up to brick 24 they were fixed in advance. From P6 on, build bricks are
numbered as they're laid, with quality passes between them.

---

## P0: Foundation ✅

Done. Pure-C# core, 70 tests (finite-difference gradient checks, codec fixtures from independent encoders, exact
tiling, reproducible training), CLI, Godot 4.5 .NET shell, headless smoke test, compiler-enforced docs.
**Gate:** `./bricks.sh` bricks 0–8 green. **Baseline numbers** (4 vCPU, no GPU): 512×384 denoise about 0.5 s;
training step about 0.3 s (batch 16 × 64 px); held-out *synthetic* eval: noisy 20.89 dB → bilateral 28.43 → DORA 30.21.

## P1: Continuous gates (CI)

**Why now:** every later phase changes behavior. CI turns "never build on red" from a habit into a hard rule,
and catches regressions made outside these sessions.

✅ **Done.** What was built (local gate → remote proof):

| Brick | Delivers | Gate |
|---|---|---|
| 9 `ci-core` | `.github/workflows/dora-bio.yml` job `gates`: runs the **full** `./bricks.sh` (read-only token, timeout, superseded runs cancelled) under the spend policy below. `./bricks.sh --self-test` plants one known bug per gate 0–7 in scratch copies and requires each gate to turn red, after an unmutated control copy passes | `tools/ci/check_workflow.py … core` (itself shown to reject 3 broken workflows) + self-test: all 9 planted bugs caught |
| 10 `ci-godot` | job `godot-smoke` (`needs: gates`): official Godot 4.5.1 .NET build, verified against the release's SHA-512, cached; runs gate 8 with `REQUIRE_GODOT=1` so it can never pass by skipping | `check_workflow.py … godot`: Godot version = Godot.NET.Sdk version, checksum pinned and verified, gate 8 mandatory |

**Exit, as met:** CI run #1 green on both jobs (gates job 1 min 47 s including the self-test; Godot job 39 s, including the Godot download). The plan said to prove red-ability with a
broken commit on a throwaway branch. That was replaced by the self-test, which proves on **every** CI run that
each gate can fail, without broken commits, and without pushing to branches other than the working branch.
**Spend policy (enforced by gate 9):** CI runs on PRs into `main`, pushes to `main` and manual "Run workflow",
never for docs-only changes (`*.md`), and cancels superseded runs. On working branches the local `./bricks.sh` is
the gate. **Measured cost:** run #1 used 150 s of runner time, which is 3 billable minutes on a private repo since
each job rounds up. GitHub reported **0 billable minutes** because the repo is public and standard runners are
free there.

## P2: Real-data truth (FMD)

**Why now:** this is the biggest open question. All quality numbers so far are on synthetic data, and the FMD
loader matches the published layout but has never seen the real download.

| Brick | Delivers | Gate |
|---|---|---|
| 11 `fmd-fetch` | `tools/fetch_fmd.sh` (download + checksum), or written instructions if the host blocks scripted download | script verifies checksums; SKIPPED with a reason if the data is absent |
| 12 `fmd-loader` | `DatasetLoader` run against the real FMD tree, fixed if reality differs from the docs | loader test on the real layout (SKIPPED without data) |
| 13 `fmd-eval` | `docs/RESULTS.md`: per microscope type (confocal / two-photon / widefield), noisy vs bilateral vs DORA PSNR/SSIM on **held-out FOVs**, for (a) the synthetic model, (b) N2V trained on raw only, (c) supervised with avg50 ground truth | numbers recorded with the commit hash and exact commands |

**Exit:** README limitations rewritten from measured results, good or bad.
**Needs your decision:** check FMD's license before committing any frames or FMD-trained weights. If
redistribution isn't allowed, the bundled model stays synthetic and the doc says how to train your own.

**Outcome:** done. The license is CC BY-SA 4.0, so no FMD frames or FMD-trained weights are committed and the bundled
model stays synthetic. The measured results, including tests of v1's augmentation and graded-noise ideas, are in
[`docs/RESULTS.md`](docs/RESULTS.md). Supervised DORA beats the bilateral filter on all three microscope types.
Noise2Void fails on widefield because its noise is correlated, which reshaped P3.

## P3: Noise-model fidelity

**Why:** Noise2Void assumes pixel-independent, zero-mean noise. Real cameras add gain and offset structure
(Poisson–Gaussian) and sometimes spatially correlated noise (sCMOS read-out patterns), and those break it quietly.

**P2 measured it** ([RESULTS.md](docs/RESULTS.md#why-noise2void-fails-on-widefield-the-noise-is-correlated)): FMD's
widefield noise is 0.6 correlated between neighbouring pixels, and Noise2Void trained on it scores 27.78 dB against
32.28 dB for supervised training of the same network. So the diagnostic moves first, and a fix joins the phase.
P2 also found that every model makes already-clean inputs (16-frame averages) worse, so every brick here is judged
at all five FMD noise levels, not only on raw frames.

| Brick | Delivers | Gate |
|---|---|---|
| 14 `n2v-diagnostic` | noise autocorrelation estimated from the noisy image alone (no ground truth); warn in the CLI and UI when neighbouring pixels' noise is correlated | flags correlated synthetic noise, stays quiet on i.i.d. noise; with data: same verdict as the ground-truth measurement on every raw test_mix image (`dora-bio fmd-diagnose`) |
| 15 `structured-mask` | blind spot that also hides the correlated neighbours (structured Noise2Void masking, after Broaddus et al. 2020), applied automatically to the training images brick 14 flags, with its size picked on validation data (never on test_mix) | masking tests; **bar set before building:** on FMD test_mix (raw), +1 dB or more over plain Noise2Void on widefield, and no more than 0.2 dB lost on confocal or on two-photon. Gate 15 checks the bar on the recorded results and, with data and weights, that they reproduce |
| 15 follow-up (bar set 2026-11-25, after the first design missed) | the first design (one network, structured blind spots on the flagged images) met the widefield bar (+3.41 dB) but lost 1.15 dB on confocal. Second design: **two networks routed by the noise check**: plain Noise2Void trained on the images the check calls independent, structured (diamond-2, the footprint validation chose) on the ones it calls correlated; at inference each image goes to the network its own noise check picks | **the same bar, unchanged:** vs the one plain Noise2Void network, widefield +1 dB or more, confocal and two-photon −0.2 dB at worst. Disclosed in RESULTS.md as a second look at test_mix |
| 16 `vst` | generalized Anscombe transform (Poisson–Gaussian) with exact unbiased inverse, as an optional preprocessing step | after the transform, residual variance ≈ 1 across intensity bins on synthetic data; round-trip error ≤ 1e-4 |
| 17 `calibration` | estimate the noise model from one image: variance = gain · intensity + intercept, which is all the transform needs | on synthetic frames with several camera settings: gain within 10%, and the predicted variance within 10% across the image's intensity range. *(Restated before building: one image can't separate the camera offset from read noise, since both only enter the intercept as read² − gain · offset. The original "gain, offset and read noise each within 10%" was not measurable.)* |

**Exit:** FMD eval at every noise level with and without the structured mask and the transform recorded. Each
becomes a default only if it wins on held-out data. *For the transform, "wins" was set before running it: compared
with the same Noise2Void design without it (plain, and the routed pair), the all-48 test_mix PSNR must rise at raw
and drop by no more than 0.2 dB at any lower noise level.*

**Outcome:** done. The noise check matches ground truth on every FMD test image. Structured blind spots, as two
networks routed by the check, met their bar (widefield +3.79 dB, confocal +0.32, two-photon +0.61) and bring
Noise2Void within 0.8 dB of supervised training. They stay opt-in because they lose on cleaner inputs. The
transform missed its bar (−0.25 to −0.28 dB at raw): one-image calibration works on widefield but not on dim 8-bit
confocal, so it stays opt-in too. P3 also found and fixed a validation set that covered one category only.

## P4: Model capacity (U-Net)

**Why:** the 26k-parameter dilated CNN is fast and exact to tile, but it may be the quality ceiling. U-Nets are
the standard Noise2Void backbone.

| Brick | Delivers | Gate |
|---|---|---|
| 18 `pool-upsample` | 2×2 pooling and upsampling layers with forward/backward | finite-difference gradient checks (same harness as brick 1) |
| 19 `unet` | U-Net with skip connections; architecture tag in the weights file (format v2) that still loads v1-format files | gradient check of the whole net; old weight files still load |
| 20 `unet-tiling` | margins and padding-to-multiple-of-2ᵈ rules for exact tiling | `TiledInferenceMatchesWholeImage` passes for U-Net |
| 21 `arch-eval` | DnCNN vs U-Net on held-out FMD: quality vs speed | numbers in `docs/RESULTS.md` |

**Exit:** the default architecture is whichever wins on held-out real data, with the result documented. *Rule set
before building (2026-11-25): the U-Net becomes the default only if, at the same number of training steps (P3's
budget and seed), it beats the dilated CNN on all-48 test_mix PSNR (raw) for supervised AND plain Noise2Void
training, and denoises a 512×512 frame at most 3× slower. Gate 21 checks that the default follows the rule.*

**Outcome:** done. Supervised, the U-Net is the best DORA model so far: 34.73 dB against 33.75, better on all three
microscope types, at 1.36× the inference time. With Noise2Void it lost 0.47 dB (its run stopped early at epoch 10).
By the rule, **the dilated network stays the default**; `--arch unet` is there for supervised training. A per-mode
default would be a new rule chosen after seeing the data, so it was left for a decision.

## P5: Performance

**Why:** P6 (stacks) multiplies cost by the number of frames, so speed is measured and protected before that.

| Brick | Delivers | Gate |
|---|---|---|
| 22 `bench` | `dora-bio bench`: denoise and train-step timings as JSON (both architectures, both training modes) | runs in gate 22; JSON schema validated (`tools/ci/check_bench.py`) |
| 23 `blocked-conv` | register-blocked direct convolution: 8 output channels × 8 pixels of accumulators in registers, so each input value is loaded once per tap instead of once per output channel (forward, weight gradients, input gradients). Tiles are already parallel, so this attacks the real limit: memory traffic, at about 8% of the CPU's arithmetic peak | **bit-identical** to the current kernels, kept as a test reference (same per-pixel summation order, no fused multiply-add); **bar set before building:** at least 1.5× faster on the 512² denoise and on the training step, median of `bench` on the same machine |
| 24 `perf-budget` | loose time budgets (`tools/ci/perf_budget.json`), checked locally and in CI | fails if any `bench` timing is over budget |

**Later, optional:** GPU inference via Godot compute shaders. Its gate would be numerical agreement with the CPU path.

**Outcome:** done. Baseline (`dora-bio bench`, 4-core container): 512² denoise 0.573 s (dilated) / 0.701 s (U-Net),
training step 0.20–0.24 s. The register-blocked kernels are bit-identical (every recorded FMD result from P2–P4
reproduces exactly) and met the 1.5× bar: denoise 0.27 s (2.1×) / 0.30 s (2.4×), training step 0.12–0.14 s
(1.5–1.8×). A first attempt reached only 1.45× on the denoise; replacing the scalar row tail with an overlapping
last SIMD strip got it to 2.1×. The budget check times the blocked and reference kernels interleaved, because on
this shared machine back-to-back timings drifted by up to 25% (disabling tiered compilation didn't help, so it
wasn't kept).

## P6: Stacks, time-lapse and batch

| Brick | Delivers | Gate |
|---|---|---|
| 26 `tiff-stack-write` ✅ | multi-page TIFF writer (the reader already handles pages) | round-trip 3-page stacks in every sample type; Pillow reads a written stack exactly |
| 28 `cli-batch` ✅ | `denoise` over stacks and folders, streaming one frame at a time with bounded memory | gate 28: a 3-page stack and a folder through the CLI (the stack's pages equal the folder's files); no frame outlives the next; 40 pages of 512² peak at most 160 MB above 3 (measured: 182 → 269 MB; before the fix, workspaces reallocated per frame and 160 pages peaked at 850 MB) |
| `ui-stack` | page/frame slider in the UI, denoising the current frame or the whole stack (cancellable) | smoke test loads a stack, steps pages, denoises one frame |
| `train-stream` | training data streamed as a working set of frames read from disk (seeded, so runs stay reproducible), instead of every frame in RAM (Q1's 2,280 FMD frames are 2.3 GB of noisy pixels) | peak memory flat in dataset size; a streamed run equals an in-memory run with the same seed and schedule; needed before Q12 adds data |

## P7: Analysis UX

| Brick | Delivers | Gate |
|---|---|---|
| `sync-view` | synchronized zoom and pan across the three panels | smoke test: same view transform on all panels after a zoom |
| `viewport-chunks` | denoise what's on screen first, as game engines stream textures: one cheap whole-frame pass (normalization, and the noise condition for conditioned models), then chunks on the tile grid, nearest the viewport centre first, kept in a cache that the model or settings invalidate; the rest fills in the background | chunks finished in any order stitch to exactly the whole-image result (tiling is exact); cancelling stops within one chunk; smoke test pans and sees visible chunks finish first |
| `measure` | line profile and ROI mean/σ on raw, baseline and DORA | profile values equal the image values exactly (test) |
| `export` | "Export denoised…" writes float32 TIFF in original units | the UI export is byte-identical to `dora-bio denoise` with the same model and input |
| `compare` | before/after wipe slider and colormaps (display only) | screenshot review recorded; data path untouched (gate 8) |

## P8: Model and session management

| Brick | Delivers | Gate |
|---|---|---|
| `optimizer-checkpoint` | optional Adam-state block in weights files, so adaptation survives restarts | save → load → continue adapting is **bit-identical** to never stopping |
| `model-picker` | bundled / user / history models in the UI; reset to bundled; undo last adaptation | smoke test: adapt → undo restores the exact parameters |
| `journey-view` | journey log viewer (sessions, epochs, milestones) in the UI | renders a fixture journey file; malformed files fail with a message |

## P9: Format coverage

| Brick | Delivers | Gate |
|---|---|---|
| `tiff-lzw` | LZW decode (the most common "won't open" case today) | libtiff/Pillow LZW fixtures decode exactly |
| `tiff-tiled-big` | tiled TIFF and BigTIFF, and huge single frames read strip by strip and denoised one row of tiles at a time (a 30k × 30k mosaic is 3.6 GB as floats) | fixtures from libtiff; peak memory flat in frame size |
| `ome-metadata` | OME-TIFF pixel size and channel names read, and carried into outputs | metadata round-trip test |
| `hdf5` | HDF5 reader as a **separate** optional project (`DoraBio.Hdf5`) so the core stays dependency-free | fixture test; gate 0 asserts the core still has zero `PackageReference`s |

## P10: Release

| Brick | Delivers | Gate |
|---|---|---|
| `export-presets` | Godot .NET export presets for Linux, Windows and macOS | exported Linux build runs the smoke scenario headless in CI |
| `release-ci` | tag → CI builds, attaches binaries and the CLI to a **draft** GitHub release | draft release created on a test tag |
| `user-docs` | user guide (install, first denoise, adapt, train, evaluate), changelog, data and weights license notes | docs link-checked; README quick start verified on the exported build |

**Exit:** v2.0.0 tagged. **Needs your decisions:** app signing and notarization (Apple and Windows accounts) and
the release license text.

## FV: Field validation (runs alongside P6–P10)

Whether anyone would choose DORA can only be measured outside this repo: on other people's data, against the tools
they already use, and by asking them. Two sources. **Public datasets** that come with low- and high-SNR pairs, and in
some cases with the CARE or Noise2Void models trained on them (Zenodo, CC BY 4.0, checked 2026-11-26): DeepBacs
*E. coli* MreB (record 6460867, 0.22 GB) and nucleoid (5551112), DeepBacs *B. subtilis* (5551135), the ZeroCostDL4Mic
CARE 2D example (3713330), and the AI4Life 2025 denoising challenge sets (Tribolium 15615943, Planaria 15615592).
Also the OME sample files of native vendor formats (downloads.openmicroscopy.org). **Labs**, reached through
forum.image.sc, light-microscopy core facilities (BINA, ABRF, Euro-BioImaging) and first authors of recent live-cell
preprints. They give the answer that matters: which tool they would actually use, and why.

| Brick | Delivers | Gate |
|---|---|---|
| 30 `ext-data` ✅ | `tools/fetch_ext.sh`: the Zenodo records above, pinned (record id, file, size, SHA-256, licence), into the gitignored `data/ext/`; loaders for their low/high-SNR layouts | pins verified; with data: counts and pairing checked by `ext-check`. Measured on the four sets fetched so far (MreB, nucleoid, *B. subtilis*, CARE 2D): DORA's own reader opens all 194 TIFFs, including Micro-Manager OME-TIFF stacks and big-endian 16-bit; the high-SNR partners are 3.3–10.8× brighter than their low-SNR images, so outputs must be brightness-matched before scoring |
| 31 `ext-bench` (quality pass Q18) ✅ | DORA (self-supervised on the noisy images alone, and supervised on each set's own training split) against the bilateral filter, against the CARE models those records ship, and against Noise2Void and CARE run the way a Fiji or napari user would (CAREamics, CPU, default settings) | recorded blocks reproduce; the baselines' settings and versions are recorded with their numbers |
| 32 `quant-fidelity` ✅ | what scientists measure, beyond PSNR: intensity linearity (slope and offset of denoised against reference in ROIs), mean-intensity bias, and invented or erased structure (residuals at puncta and dim filaments in the high-SNR reference) | metrics exact on synthetic ground truth; recorded for 18 model/dataset pairs ([results](docs/RESULTS.md#fidelity-what-scientists-measure-brick-32)). DORA's supervised U-Net keeps ratios on FMD (slope 1.02, 3.9% error); DORA's Noise2Void compresses contrast (MreB slope 0.75, ratio error worse than the raw frame's) |
| `vendor-corpus` | the OME sample files (.nd2, .czi, .lif, .oib, OME-TIFF) as a test corpus: every file either opens or fails with a message that names its format and the conversion route | a recorded table of every sample file and its outcome, and no crash on any of them. P9's reader order follows what this shows |
| `pilot` | the outreach kit (an image.sc post, emails to core facilities and first authors, the data spec below), 3–5 consented lab datasets, a side-by-side report for each against the lab's current tool, and their answer to "which would you use?" | recorded per lab, with consent; lab data is never committed |

**Data spec for labs.**
- **Unprocessed 16-bit raw counts.** No 8-bit exports, no auto-contrast, deconvolution or background subtraction.
- **Low-photon data.** Live-cell time-lapses or deep z-stacks taken at reduced laser power, not bright fixed slides.
- **A high-SNR reference of the same sample, where they have one.** It shows whether DORA invents puncta or erases dim filaments.
- **Their downstream measurement** (Cellpose segmentation, TrackMate tracking, or intensity quantification), because
  that, not PSNR, decides whether denoising helped.
- **Practicalities:** pixel size and exposure (and camera gain and offset if known), a download link rather than
  attachments, and consent for what may be published (aggregate numbers only, unless they say otherwise).

## Road to state of the art (stages 1–5, agreed 2026-11-26)

**The goal:** at or above the best open tools on the benchmarks the field uses, on the user's CPU, with fidelity
(brick 32) reported next to PSNR. DORA's bet is a compact model adapted to the user's own sensor and sample in minutes,
not a giant zero-shot model; GPU time, if used at all, only pretrains its starting weights (stage 4). Each stage keeps
the build/quality cadence, and each quality pass is pre-registered as usual.

**Decisions (owner, 2026-11-26).**
- **GPU training is allowed as an optional, offline step.** A PyTorch script may pretrain base weights and export them in
  DORA's format. Inference and per-sample adaptation stay pure C# on the CPU, and end users never need Python.
- **The shipped model is trained only on synthetic data and CC BY 4.0 / CC0 datasets.** `ATTRIBUTIONS.md` is generated
  from the pinned manifest (`tools/ext_manifest.json`, since brick 34). FMD (CC BY-SA) is never used for training a shipped model; it stays
  a zero-shot evaluation benchmark. This settles the FMD licence question.
- **Amended (owner, 2026-11-26, S10): an optional GPU path for forward inference in the Godot app.** Only inference,
  only in the interactive app, opt-in; training, per-sample adaptation and every `dora-bio` CLI run stay on the CPU. The
  CPU engine is the reference: the GPU path must match it (max pixel difference < 1e-4 on the normalized scale and
  PSNR within 0.01 dB) and falls back to the CPU when no Vulkan RenderingDevice exists.
  **Renderer dependency (noted 2026-11-27):** the Godot app runs the GL Compatibility renderer, which has no
  RenderingDevice and only half-precision float render targets. S10 therefore either moves the app to Forward+ or
  Mobile (smoke test and screenshot re-checked under lavapipe) or works in Compatibility fragment shaders on half-float
  targets, which would struggle to meet the 1e-4 bound; S10's design brick decides, against that bound.
- **Challenge submissions wait for stage 4 (owner, 2026-11-27).** The 2024 AI4Life leaderboards (W2S, SUPPORT, JUMP,
  Hagen et al.; late submissions reportedly open, per the owner) get a DORA container only once stage 4's pretrained
  model exists; the container may run zero-shot or adapt per stack on the CPU within the runtime limit. Submitting
  needs the owner's Grand Challenge account. **Changed 2026-11-27 (owner):** submissions move to right after brick 43
  (pilot readiness and the do-no-harm pass first), one pre-registered submission per board, MDC24 recommended first.

**Benchmark data (checked on Zenodo, 2026-11-26; all CC BY 4.0).** The 2024 AI4Life challenge subsets: W2S (10925783,
0.19 GB), SUPPORT voltage imaging (10925939, 2.1 GB) and JUMP Cell Painting (10912386, 2.4 GB); the organisers describe
it as an *unsupervised* challenge (confirmed in brick 34: models train on single noisy images; four leaderboards,
structured noise from Hagen et al. and unstructured noise from W2S and JUMP, plus SUPPORT; its references stay with
the organisers, so the challenge sets come noisy-only). The 2025 AI4Life *supervised* challenge
training sets: Tribolium (15615943, 4.5 GB) and Planaria (15615592, 16.3 GB). BioSR+ (7115540, 9.3 GB, per-structure
archives). DeepCAD-RT two-photon time-lapses: mouse brain neutrophils (6296569, 12.7 GB, motile), zebrafish brain
regions (6293696) and optic tectum neurons (6339707). Aydin examples (18686251, 4 GB). Not usable for training: the
DeepCAD-RT *demo* data (GPL-licensed), and the Convallaria / mouse actin / mouse nuclei trio until its licence is found.
Dropped in brick 34: the Aydin examples. The record says CC BY 4.0, but its own file list gives other terms for many
files (CC BY-SA 4.0 for the OpenCell volumes, "PI-confirmed redistribution" for others), and its TIFFs are
zstd-compressed, which DORA doesn't decode.

| # | Kind | Brick | Gate or bar |
|---|---|---|---|
| **Stage 1** | | **Close the self-supervised gap (CPU only)** | |
| 33 | quality | **Q12:** a Noise2Void U-Net at CAREamics' size (about 0.5M parameters) against today's 26k dilated network, 0.2% against 2% masking, a longer budget; chosen on held-out training images | within 0.3 dB of CAREamics Noise2Void on the Q18 sets **and** MreB slope ≥ 0.9 |
| 34 ✅ | build | `ext-data-2`: the benchmark data above in `tools/fetch_ext.sh` (the large archives behind `--full`), loaders for 3D and time-lapse stacks, and the attribution manifest | pins, counts and licences recorded; gates stay fast without `--full`. **Done:** `tools/ext_manifest.json` holds all 17 datasets (22 files, 58 GB; Zenodo MD5 + size for each, SHA-256 pinned for every file downloaded); `ATTRIBUTIONS.md` is generated from it and gate-checked; the licence rule (only CC BY / CC0 may train a shipped model) is checked by script and test. Reading the real files changed the plan's picture: the 2025 sets are **training patches** (Tribolium: 15,500 pairs of 16 × 64²; Planaria: 17,900 such pairs plus 45 full volumes), not whole volumes; BioSR+ is **raw SIM** (9 pattern frames per file, MRC) at 8–15 signal levels; two of the three DeepCAD-RT records are **BigTIFF**; ImageJ labels W2S's fields of view "slices" and MDC25's z-slices "channels". So DORA now reads BigTIFF and MRC, and a dataset declares its axes (checked against the file's own shape). Checked on the downloads (`stack-check`, 25 s): W2S 360 planes (S=120 × C=3); Tribolium 15,500 pairs, 248,000 planes, each partner the same shape; BioSR+ CCPs 384 pairs × 9 patterns (512 × 256); zebrafish optic tectum 6,955 frames of 492² read from a 3.4 GB BigTIFF that carries no shape metadata, so its declared TYX is what labels it. The other nine sets are pinned by Zenodo MD5 and size, with their counts taken from the published listings, and get checked when downloaded |
| 35 ✅ | quality | **Q2: when a Noise2Void U-Net should stop** (added after Q12: its early stop on FMD is the one thing between the U-Net and the new default) | [pre-registered](#q2-pre-registration-when-a-noise2void-u-net-should-stop-brick-35): Q12's bar and FMD guard, plus a rule-only branch for the dilated default. **Measured, not adopted** ([results](docs/RESULTS.md#quality-pass-q2-when-a-noise2void-u-net-should-stop)): keeping the last of 30 epochs (C) gives the U-Net 26.84 dB on the public sets and MreB slope 0.96, but 31.4794 on FMD against the 31.48 guard. Longer training gains on independent noise (confocal +0.84, two-photon +1.02) and loses on correlated widefield noise (−1.69), which the masked loss can't see |
| 36 ✅ | build | **S1 + S2 (systems track):** `perf-roofline` measures achieved GFLOP/s *and* memory bandwidth per kernel against this CPU's peaks; then the kernels are reworked for whichever bound dominates (512-bit `Vector512` width, or channel-blocked layout / cache tiling) | bit-identical to the reference kernels; speed-up measured for inference and training. **Done** ([results](docs/RESULTS.md#systems-s1--s2-brick-36-where-the-time-goes-and-512-bit-kernels)): every kernel compute-bound (34–75 FLOP/byte, 1–5% of bandwidth), inference 97% of a stack run, so width was the target, not layout; 512-bit forward and input-gradient kernels, bit-identical: 1.3–1.6× on denoise and training steps (interleaved) |
| 37 ✅ | quality | **Q19: the U-Net with routing** (added after Q2) | [pre-registered](#q19-pre-registration-the-u-net-with-routing-brick-37), with the owner's two guards: the routing threshold frozen on validation before FMD test is touched, and a per-modality floor next to the overall FMD bar (≥ 33.17 dB against P3's routed 32.97). **Measured, not adopted** ([results](docs/RESULTS.md#quality-pass-q19-the-u-net-with-routing)): FMD **33.24 dB** without ground truth (confocal 34.45, two-photon 32.86, widefield 31.76: every floor met), public mean 26.78, MreB slope 0.96; only CARE 2D's per-set floor missed (19.12 against 19.20), where the structured network replaces a near-identity output on two test images with mismatched references |
| 38 ✅ | quality | **Self-supervised scoreboard:** DORA's best self-supervised recipe against the 2024 challenge leaderboard (W2S, SUPPORT, JUMP) and against CAREamics Noise2Void and N2V2 run here on the 2025 sets | [pre-registered](#scoreboard-pre-registration-doras-self-supervised-default-against-careamics-brick-38): DORA's routed default against CAREamics N2V and N2V2 on FMD, the three public sets, MDC25 Tribolium and BioSR+ CCPs (the 2024 challenge sets need a submission; DeepCAD-RT was thought to have no aligned reference, corrected afterwards: it has); a measurement that orders the next bricks. **Done** ([results](docs/RESULTS.md#the-self-supervised-scoreboard-brick-38)): competitive (within 0.3 dB of the better CAREamics variant) on all five sets: FMD **+1.76 dB** (widefield 31.76 against 27.20/28.06), Tribolium +0.12, BioSR+ −0.13, MreB −0.24, nucleoid −0.28 (CARE 2D −0.23, reported only); no targeted pass. N2V2 beat Noise2Void by ≥ 0.3 dB only on Tribolium, so Noise2Noise goes first in 39 |
| **Stage 2** | | **Better blind spots and frame pairs** | |
| 39 ✅ | build | **Noise2Noise** from neighbouring time-lapse frames, plus a spatiotemporal blind spot, **first** (the scoreboard's reading <!-- sb-next-brick: noise2noise -->: CAREamics' N2V2 beat its Noise2Void by ≥ 0.3 dB on one of five sets); then **N2V2** (blur pooling and median replacement, which remove Noise2Void's checkerboard artifacts) | gradient checks; the checkerboard test goes away. **Gate design (2026-11-27):** (1) finite-difference gradients for a first layer that takes several frames (both architectures); (2) single-frame networks unchanged bit for bit (weights formats 2/3 written byte for byte as before, every recorded reproduction still passing); a new weights format for multi-frame networks, older files still loading, `info` reporting the frame count; (3) tiled = whole-frame inference with 3-frame input on ragged sizes, the spatial halo carried across every frame channel (inference has no blind spot); (4) endpoints: frames are reflected (frame 1 stands in for t−1 at t = 0), never clamped, since repeating frame t into a neighbour channel would hand the network the very pixel its blind spot hides; a test proves no input channel at an endpoint contains the target frame's masked pixels, and Noise2Noise pairs never use a padded frame; (5) the blind spot hides the same positions in the target frame only, neighbouring frames untouched; (6) on synthetic still sequences, both new modes beat single-frame Noise2Void against the synthetic truth, and on drifting sequences the known Noise2Noise smear is reproduced and measured (a sanity check, not a quality bar); (7) stacks still stream: a 3-frame model holds a window of three frames and writes frame t once t+1 is read (rule 14 and gate 28's weak-reference test amended from "no past frame" to "nothing older than the model's window"); CLI `train --frames 3 --mode n2n|n2v` and `denoise` on a stack end to end **Done:** `train --mode n2n` (single input frame, symmetric adjacent pairs) and `train --frames 3` (spatiotemporal blind spot, routed like single-frame Noise2Void); only 1 or 3 input frames, because the endpoint test found that reflecting a 5-frame window puts frame t back into a neighbour channel. Synthetic sanity numbers (shallow 5 × 5 network, 2,000 steps, peak 10 photons): still scene, single-frame Noise2Void 25.64 dB, 3-frame blind spot 27.30, Noise2Noise 26.76; drifting 4 px/frame, 25.68 / 25.70 / 22.67, so Noise2Noise smears with motion and the blind spot doesn't. The blind spot learns slowly (its loss sees 2% of the pixels: with a tenth of the steps it was still behind single-frame), which brick 40's budget has to allow for |
| 40 ✅ | quality | **Time-lapse modes on real data (Track A):** single-frame Noise2Void, one-sided Noise2Noise, the 3-frame spatiotemporal blind spot and skip-centre Noise2Noise (TeD-inspired, built here: input t−1, t+1, target t) on DeepCAD-RT's zebrafish (mostly still) and neutrophil pair 02 (motile), scored against their aligned high-SNR movies | [pre-registered](#brick-40-pre-registration-time-lapse-modes-on-real-data-track-a): contiguous blocks with guard gaps, matched budgets, a dynamic-pixel guard; a mode that smears moving or transient signal doesn't ship as a default **Done** ([results](docs/RESULTS.md#time-lapse-modes-on-real-data-brick-40-track-a)): by the rule **A4 (skip-centre) adopted** (test PSNR +0.71 / +1.24 dB over single-frame Noise2Void on zebrafish / neutrophils; A2 qualifies too, A3 fails on the zebrafish). **Not made the default** (owner veto, post hoc, disclosed): readouts added before locking it found the dynamic mask held no measurable real change and the per-frame slopes an artifact of the noisy reference (time-averaged, A4 is as proportional as the raw input), but A4's frame means flicker by 6.4% / 2.3% of the reference range against at most 0.4% for the other arms. A stack with no mode still asks for one; the three modes stay opt-in |
| **Pilot readiness** | | **Before anyone outside uses DORA (owner, 2026-11-27, after the independent review and the wild-data check)** | |
| 41 ✅ | build | **Core and CLI correctness** (planned as 41a). One core entry point for the whole pipeline (axes, a coherent noise check, the routed recipe, metadata, the report) that the CLI and the app both call, so they can't drift again. Stacks follow their declared axes: time-lapse modes step along T with C and Z fixed; a stack labelled Z is refused for them with a message naming `--axes` and Fiji's Stack to Hyperstack / Re-order; an unlabelled stack is accepted as T with the notice "axes unlabelled: planes treated as T (pass --axes ZYX if this is a Z-stack)", which also goes in the report. Neighbours re-read by page, so output keeps the input's page order with about 3 frames in memory. No silent truncation: folder training, `eval`, `diagnose` and the app read every page or refuse; an ImageJ stack over 4 GB is read or refused with exit 2, never one frame; unknown options are an error. Routing decided once per stack or series (majority verdict), with a minimum-images rule before a second network is trained. Output metadata: the ImageJ description passed through (ImageJ headers only; OME-XML refused unless `--axes` is given), XResolution, YResolution and ResolutionUnit copied. LZW decoding (predictor 2; a fixture from an independent writer that crosses the 9–12-bit code widths and a table reset; old-style LZW refused). zstd stays unsupported, with a message that names it and a conversion that states the axes. `denoise --report`: noise verdict, network, weights provenance (settings, seed, version, input identity), the residual as a hint, parsed dimensions, bit depth, compression, wall-clock. Self-contained single-file builds for Windows, macOS and Linux; CI smoke builds on all three; a capped-heap memory measurement; the intermittent test found (suite in a loop with saved logs) | an independent reader opens every output with the input's hyperstack dimensions and pixel size; the CLI and the app give identical weights for one input and seed; every refusal above has a test; peak memory reported **Part 1 done (gate 41, `pilot-core`):** stacks by their axes (time-lapse neighbours along T with C and Z fixed, Z-stacks refused with the Fiji and `--axes` fixes, unlabelled planes as T with the notice), every page read in folder training, `eval` and `diagnose`, an ImageJ stack over 4 GB refused everywhere, routing decided once per stack and a kind with too few images folded into the other, unknown options refused, and the writer able to keep an ImageDescription. **The one core entry point** (`Pipeline`, `DenoiseRequest` / `TrainRequest`): the CLI only maps options to requests and the app builds the same ones; gate 8 checks the app's denoised and baseline TIFFs are byte-identical to `dora-bio denoise --baseline` and its trained model has `dora-bio train`'s content hash; trained models record DORA's build, their settings and seed, and a fingerprint of their data. **Formats and metadata:** LZW decoded (predictor 2; fixtures from libtiff and imagecodecs that cross every code width and a table reset; old-style LZW refused); other codecs refused by name ("TIFF compression 50000 (Zstandard)") with a plain conversion and the `--axes` the copy needs; a multi-plane OME-TIFF refused until `--axes` names its planes, and its copy records them; a denoised copy keeps the ImageJ header verbatim and the pixel size on every page (tifffile reads them back), a tifffile header only where it can't contradict the float32 copy, and names its DORA build, model hashes, mode and routing in the Software tag (305), never in the description. **`denoise --report`:** one self-contained HTML page per run (nothing fetched): the residual check over every plane (residual vs output and between neighbours, net brightness change, flagged above 2%), raw | denoised | residual of the middle plane with the residual centred on zero and clipped at the 99th percentile, the input's hash, storage, axes and pixel size, the output's Software tag, each model's provenance and content hash. **Builds, memory, the flake:** the CLI publishes as one self-contained executable (64 MB on Linux, run end to end by `tools/ci/publish_smoke.sh`), and CI's `publish-smoke` job does the same on Linux, Windows and macOS runners; training's 2.7 GB peak on a 10 MB volume was a workspace pool made every epoch plus uncapped parallel loops, fixed to 0.2 GB with bit-identical weights; denoising's peak is collector headroom (287 MB live; 442 MB under a 512 MB cap); the intermittent test didn't reappear in 50 runs, and failing gates now keep their logs; a cancel stops training within a step and denoising within a tile. **Closed 2026-11-28:** CI run 11 green on every job, the single-file CLI on ubuntu-24.04, windows-2022 and macos-15 (GitHub cancelled the macos-14 jobs before any runner took them) |
| 42 ✅ | build | **The Godot app to pilot level** (the pilot's face; planned as 41b). Open stacks with their axes and step frames (`ui-stack`); adapt with the routed default through 41's entry point (the bridge already trains through `Pipeline`); save output with metadata, always in the input's units; Raw / Denoised / Residual views over the existing float display window; the report in the app; stack-level progress and cancellation (jobs are already off the main thread, rule 2); desktop exports for the three systems with the unsigned-binary steps (SmartScreen, Gatekeeper quarantine, Smart App Control) in the quickstart. **Agreed 2026-11-28 (owner):** "Adapt to sample" keeps Adam's moments across clicks on one image but starts them over when a new file, another model or a reset arrives, and releases its per-core workspaces after each click; a stack is shown on demand, one display texture updated as the frame slider moves, read from the input file and the denoised file on disk (a 1,000-frame movie costs what one frame does), Raw and Denoised in one shared display window and the residual on its own zero-centred scale clipped at the 99th percentile (as in the report); an axis refusal (an OME-TIFF, a Z-labelled stack meant as a time-lapse) comes with an inline axes choice (auto, TYX, ZYX) instead of a dead end; Save proposes `<stem>_denoised.tif` next to the input, refuses to overwrite the input, writes the run's HTML report beside it and offers to open it (`OS.ShellOpen`) | gate 42 (gate 8's smoke test extended): headless, load a stack with its axes, step frames, adapt routed, save; the saved file keeps dimensions and pixel size and has its report beside it; the input path is refused as a save target; an axis refusal offers the override and the override loads it; adapting after loading another file starts with fresh optimizer state. **Part 1 done (gate 42):** stacks viewed a plane at a time on one display scale (the residual on its own), the inline axes choice, routed adaptation with a fresh optimizer per file and no workspaces held between clicks, Save result beside the input with its report (raw input refused) and Open report; headless in CI's Godot job. **Part 2:** desktop exports (`export_presets.cfg`): one executable for Linux (151 MB), `DORA.exe` (Godot's template, unmodified) with `DORA.pck` beside it for Windows (92 + 77 MB, plus a console wrapper), a universal ad-hoc-signed `DORA.app` for macOS, with the sample and model packed in and DORA's own icon; `--selfcheck` denoises the bundled sample in the exported build; CI exports on Linux with the templates pinned by SHA-512 and self-checks each build on its own system; `docs/QUICKSTART.md` gives the unsigned-binary steps (SmartScreen, Smart App Control, Gatekeeper and quarantine). A progress bar shows the job starting (loading, checking the noise, routing), then planes of a denoise or epochs of training, beside the CLI's log lines; Cancel stops within a tile. **Closed 2026-11-28:** CI run 15 green on every job: the exported app self-checks on ubuntu-24.04, windows-2022 (`DORA.exe` with `DORA.pck` beside it) and macos-15 (the universal ad-hoc-signed `DORA.app` with its .NET libraries, on Apple silicon); the macOS preset's icon follows Apple's grid (`godot/icon_macos.svg`, drawn at 1024 px; brick 43) |
| 43 ✅ | build | **Checking a result without ground truth, and a Fiji bridge.** Two noisy captures of one still field: the error against the second capture is the true error plus a constant, so DORA, the bilateral filter and the raw image are ranked without a reference (`dora-bio pair-check`; also in the app). A thin optional Fiji macro around the single-file CLI | on FMD's 50 captures per FOV the pair ranking matches the ground-truth ranking; the macro round-trips a hyperstack. **Pre-registered 2026-11-28, before any pair is measured on FMD** (the estimate, its error bars and the drift limits were fixed on synthetic captures only). *Estimate:* for a method f, MSE(f(A), B) − MSE(A, B)/2, A denoised and B the second capture; its standard error from 16 interleaved sub-lattices (every 4th pixel in x and y; SE = sd/4); a difference between two methods is the paired mean of (f₁(A) − B)² − (f₂(A) − B)² on the same lattices, called clear at |z| ≥ 2; an estimate within 2 SE of zero is reported as "better than" a PSNR. *Guards:* the shift between the captures from the cross-correlation of both smoothed by σ = 1 px, ±8 px, parabolic sub-pixel peak: a note from 0.2 px, a loud warning from 0.5 px, refused when the peak sits on the ±8 px edge; the brightness ratio warned from 2%; the same capture twice refused; the printed result says that fixed-pattern noise shared by both captures counts as signal and that correlated noise can make the error bars too small. *Data:* FOV 19 (the test FOV, never trained on) of all 12 categories, raw captures in file-name order, pairs (0, 1), (2, 3) … (8, 9): 60 pairs. FMD's protocol (each image normalized by its own percentiles, mapped back to 8-bit units and clipped to 0–255; PSNR on 255). *Truth* for a pair: T, the mean of the other 48 captures; true MSE = mean((f(A) − T)²) − the mean over pixels of the 48 captures' variance / 48. *Methods* (7, so 21 orderings per pair): raw, bilateral, the bundled synthetic model, supervised dilated (`runs/p3/sup_plain.bin`), supervised U-Net (`runs/p4/unet_sup.bin`), plain Noise2Void (`runs/p3/n2v_plain.bin`), the routed Noise2Void default (`runs/q19/fmd_unet_indep.bin` with `runs/p3/n2v_corr.bin`). *Primary, all three:* (a) at least 98% of the orderings whose true gap is 0.2 dB or more come out in the true order; (b) none whose true gap is 0.5 dB or more comes out reversed; (c) at most 2% of the orderings called clear are reversed. *Secondary (reported, not a gate):* |estimate − truth| ≤ 2 SE, in MSE, for at least 90% of the 420 (pair, method) entries; every pair's shift and brightness ratio. *If the primary fails,* `pair-check` still ships, but its output and the docs say it failed this check and the app doesn't offer it. The macro's round trip runs on ImageJ 1.x (`net.imagej:ij`, public domain) pinned by SHA-512, headless. **Done locally 2026-11-28 (gate 43, all 44 gates green):** `dora-bio pair-check` (raw, bilateral, DORA and any `--compare` outputs; the guards and both caveats), `pair-eval`, `synth --pair`; on synthetic pairs the estimate is unbiased (−0.3%) with honest error bars (rms z 0.84). **On FMD the check failed its pre-registered test** (docs/RESULTS.md): (a) 97.7% of 1221 orderings in the true order (98% needed), (b) 11 reversed by 0.5 dB or more (none allowed), (c) 2.5% of clear calls reversed (2% allowed); secondary 34.5% (90% hoped for). So, as pre-registered, every result opens with a notice saying so and the app doesn't offer it. Post-hoc (no change to the verdict): every large reversal came from a pair that drifted 1.0–1.2 px (WideField_BPAE_B, all warned) or dimmed 1.2–2.9% (two-photon BPAE; four of six warned), and nine of the twelve FOV 19 series bleach by up to 17%, so the pre-registered truth (the other 48 captures' mean) is itself biased for the early captures every pair came from. **Decided 2026-11-28 (owner):** `pair-check` stays a flagged CLI hint and the redesign is parked as Q27; brick 44 comes first. The Fiji macro (`tools/fiji/DORA_Denoise.ijm`) round-trips an ImageJ hyperstack through ImageJ 1.54p under Xvfb in CI (`REQUIRE_IMAGEJ=1`); plain `ij.jar` can't run menu commands under `java.awt.headless`. **Closed:** CI green on every job with gate 43's ImageJ round trip mandatory (the run on `3d1934f`, brick 44's part C script) |
| 44 ✅ | quality | **Pre-pilot safety and credibility.** Do no harm across FMD avg2–avg16, both ways: a model trained on raw applied to cleaner frames (where P3's routed pair fell below the untouched image) and one adapted on the cleaner frames themselves; the output's net brightness change everywhere (the wild-data check found 3.2% on actin). Three seeds for the scoreboard, with paired bootstrap intervals. A CAREamics row run as its documentation says. One single-shot sealed exam on a pinned set not yet downloaded | pre-registered before anything is measured: [brick 44 pre-registration](#brick-44-pre-registration-pre-pilot-safety-and-credibility). **Done 2026-11-29** ([results](docs/RESULTS.md#pre-pilot-safety-and-credibility-brick-44)): (A) every path pilots run harms cleaner images (the bundled model, the default trained on raw frames and Adapt to sample from avg4 on, the default trained on the cleaner frames themselves from avg8); the σ warning chosen on validation caught 28–35% of each path's harmed images (80% needed), so none ships and Q3 tops the backlog. (B) three seeds: no set reads behind; the 0.3 dB claim holds as an interval on FMD (+1.45 dB) and Tribolium (+0.25); MreB (−0.27), the nucleoid set and the pits are unresolved. (C) CAREamics as documented (seed 2026): the nucleoid set competitive (−0.18 dB), MreB behind (−0.46), CARE 2D reported (−0.18); FMD, Tribolium and the pits stopped by the 4-hour rule after one epoch (projected 11.4–37.5 h), so they have no reading. (D) the sealed exam (BioSR+ microtubules): competitive, DORA +3.16 dB over CAREamics' Noise2Void; predictions 1 and 3 held, 2 failed. Gate 44 recomputes every reading from its block and, with the data and runs, reproduces every block |
| — | external | **A blind score, then the lab pilot.** One pre-registered submission per AI4Life board (MDC24 recommended first: it scores what DORA ships; CIDC25 once a temporal mode passes its guards), recipe and success bar fixed before upload, no tuning on leaderboard feedback; then pilot outreach with the 41b app | the owner uploads from their account. MDC24: [pre-registered](#blind-submission-pre-registration-ai4life-mdc24) 2026-11-29 (DORA's default, one shot per board, bar: the best published CAREamics entry − 0.3 dB SI-PSNR) |
| 45 ✅ | quality | **Q3: a per-pixel posterior blend** (do no harm on cleaner inputs; owner order 2026-11-29: first after brick 44 and the submission): the Noise2Void output leans back toward the input wherever it disagrees with it by more than noise explains, so clean and bright pixels keep their own information without a threshold; the same blend weight, per tile, is the report's trust map | [pre-registered](#q3-pre-registration-a-per-pixel-posterior-blend): chosen on FMD's validation plan; on test_mix every Part A path must pass Part A's rule at every level, at most 0.05 dB lost at raw. **Done 2026-11-29** ([results](docs/RESULTS.md#quality-pass-q3-a-per-pixel-posterior-blend-gate-45)): **not adopted**. Validation chose N2,k9,smooth (the frame's Immerkær σ², k = 9, smoothed; 9 of 19 cells). On test_mix it does no harm on any path at any level (0–1 of 48 harmed; avg16 A2 35.81 → 40.40 dB, input 39.70), but costs 2.36–3.22 dB at raw and 1.12–1.94 at avg2, so bar 2 fails on all four paths: Immerkær's σ² is too small on noisy frames, so the output keeps much of the noise; NoiseCalibration's (N1) is too large on clean ones, so it blends too little. The trust map isn't shipped either: raw false flags 1.3–8.0% (cap 10%), harmed tiles caught at most 18.9% (bar 80%) |
| **Stage 2, continued** | | **Better blind spots and frame pairs** | |
| 46 ✅ | build | **N2V2's pieces** (moved from 39 to 41 with Track B split off row 40, then behind pilot readiness, by the owner on 2026-11-27): median replacement of masked pixels (a plain blind spot: the median of the other 24 pixels of its 5 × 5 window; a structured one: the median of the 12 pixels at \|dx\| + \|dy\| = 3, just outside diamond-2; pixels outside the patch left out), and a U-Net option without the global residual and the top skip | gradient checks; median replacement never reads a hidden pixel; the option round-trips through the weights file. [Pre-registered](#bricks-4647-pre-registration-n2v2s-pieces-and-their-ablation-track-b) 2026-11-29. **Done 2026-11-29** (gate 46): `train --replacement median` and `--n2v2-unet`, neither a recipe option, so routing stays on; weights format 6; the defaults draw, fill, predict and train bit for bit as at 5f18f10 (checked against a build of that commit). Two readings, disclosed: in a structured blind spot the **centre** takes the ring median and the rest of its footprint keeps today's rule (a random pixel no footprint hides); and Adapt to sample follows the network option but fills its blind spots by the neighbour rule, whatever the training used (to revisit only if brick 47 adopts median replacement) |
| 47 ✅ | quality | **N2V2 ablation (Track B):** the routed default against (B1) median replacement (both routed networks), (B2) no global residual and no top skip (the U-Net only; the dilated structured network has no skip), (B3) both; MreB primary (spot precision and recall side by side, slope, mean offset, the untrained network's output), FMD and Tribolium as guards (Tribolium and FMD widefield feel only B1) | to be pre-registered before 45's code is measured: precision up without recall, slope or offset getting worse. [Pre-registered](#bricks-4647-pre-registration-n2v2s-pieces-and-their-ablation-track-b) 2026-11-29 ("45" there is brick 46 since the renumbering): MreB ≥ B0 + 0.10 dB with fidelity bounds, guards FMD raw, Tribolium and the BioSR+ pits. **Done 2026-11-30** ([results](docs/RESULTS.md#n2v2s-pieces-against-the-routed-default-bricks-4647)): **not adopted**. B0 reused (part B's runs retrain bit for bit). Validation chose B2, the U-Net without residual and top skip (MreB +0.59 dB, every guard ahead); median replacement broke the residual networks (B1 −2.8 to −4.0 dB where the U-Net serves; B3 lost 1.1 dB on FMD through the structured network). On test B2 gained 0.56 dB on MreB and 0.53 on FMD raw (pits +0.18), and spots real rose from 46.0% to 65.1%, but spots found fell 3.1 points (2.0 allowed) and the slope moved 0.91 → 1.01 (±0.05 allowed, toward 1.00), so bar 2 failed. Q28: B2 would read +0.29 dB ahead of CAREamics' N2V2 on MreB, competitive |
| 48 ✅ | quality | **EMA weights** (owner order 2026-11-27: first after 44, then numbered 43; **moved down by the owner on 2026-11-29**, after brick 44's part B: see the note after brick 44's amendment): an exponential moving average of the weights with a step-scaled warmup, β_t = min(β, (1 + t)/(10 + t)), kept and saved instead of the last step's; aimed at the seed spread brick 44 measures | pre-registered; three seeds; training determinism unchanged. [Pre-registered](#brick-48-pre-registration-ema-weights-quality-pass) 2026-11-30, with two arms (EMA on the shipped default, and on brick 47's B2) and decays 0.99 and 0.995. **Note, 2026-11-30 (owner):** the warmup above is replaced by bias-corrected averaging (ema_0 = 0, saved weights ema_t / (1 − d^t)): at 30 × 50 = 1,500 steps the warmup's decay would reach 0.99 only at step 890 and 0.995 never. Seed spread is reported beside the bars, not one of them: with three seeds its estimate is too noisy to decide adoption. **Done 2026-11-30** ([results](docs/RESULTS.md#ema-weights-brick-48)): **not adopted; the test splits weren't used.** No arm was eligible on validation: E1 (the default with the average) barely moved PSNR (MreB +0.02 and +0.00 dB) and lost 0.5 and 1.3 points of spots real; E2 (B2 with it) kept B2's gains (MreB +0.60, FMD +0.50) but found 3.1 and 3.4 points fewer spots (2.0 allowed). The average lowered the seed spread on four sets and raised it on FMD (reported) |
| 49 ✅ | build | **NAFNet-style blocks** (Q17): simple gates, per-pixel LayerNorm, channel attention with TLC-style local pooling whose window enters `ReceptiveRadius` so tiles stay exact; depthwise and pointwise kernels with bit-identical blocked versions | gradient checks; tiled = whole image; blocked = reference. [Pre-registered](#bricks-4950-pre-registration-nafnet-blocks-in-the-u-net) 2026-11-30: one block per level, windows 15/7/5 at levels 0/1/2 (direct separable sums, so tiles stay bit-identical), weights format 7, `--steps-independent`. **Done 2026-11-30** (gate 49): `train --naf`, `--steps-independent N`, `step-time`; receptive radius 51 px at depth 2 (the conv U-Net's: 27); the defaults unchanged bit for bit (checked against a build of 0a27f6b). A first `step-time` on 32 px patches, batch 4, put a NAF training step at about 1.8× the conv U-Net's; brick 50 fixes its budget from the pre-registered 64 px, batch-16 timing |
| 50 ✅ | quality | NAFNet blocks against the U-Net at equal CPU time, on the scoreboard sets with three seeds. FiLM (Q13 lost by 0.19 dB) is re-tested only if brick 44 finds harm on cleaner inputs, as the fix for that harm | pre-registered. [Pre-registered](#bricks-4950-pre-registration-nafnet-blocks-in-the-u-net) 2026-11-30: arms N1 (NAF blocks) and N2 (with N2V2's changes), equal measured CPU training time, brick 48's selection and bars. **Note, 2026-11-30 (owner):** brick 44 did find harm on cleaner inputs, but FiLM's re-test is its own pass, after Q3b, not part of this one. **Done 2026-12-01** ([results](docs/RESULTS.md#naf-blocks-against-the-routed-default-brick-50)): **not adopted; the test splits weren't used.** The budget, timed before any run, gave the NAF arms 33 steps per epoch to N0's 50 (a NAF step costs 1.5×; a 512² denoise 3.3–3.5×). No arm was eligible on validation: both gained on MreB (N1 +0.23, N2 +0.38 dB) and in precision (+12.0, +13.9 points) but missed the pits guard (−0.20, −0.34 dB) and the recall bound (2.9 and 4.4 points fewer spots found, 2.0 allowed). At equal time they can't be told apart from their smaller step budget |
| 51 ✅ | build | **Spot curves and a chance control** (owner, 2026-12-01, after bricks 47, 48 and 50 each gained MreB precision but missed its fixed-threshold recall bound): the output's spot threshold swept at k = 2–10 robust SDs, the chance baseline from toroidally shifted detections, F1 at today's threshold and net recall at B0's precision; `fidelity --sweep` | k = 5 equals today's counts bit for bit; [pre-registered](#bricks-5152-pre-registration-spots-at-matched-precision-and-b2-re-checked-blind-on-the-biosr-pits) 2026-12-01. **Done 2026-12-01** (gate 51): `fidelity --sweep [--precision-target P]`; brick 32's 18 recorded blocks reproduce unchanged; on synthetic ground truth a perfect output's chance pairs came to 1.004× what its density predicts, and detections unrelated to the reference reached 3.6% recall with net recall −0.001 |
| 52 ✅ | quality | **B2 re-checked at matched precision:** MreB's validation images first; only if B2 passes there, blind on the BioSR+ pits' test split (spot fidelity never measured there); adopted directly if both pass | [pre-registered](#bricks-5152-pre-registration-spots-at-matched-precision-and-b2-re-checked-blind-on-the-biosr-pits) 2026-12-01. **Done 2026-12-01** ([results](docs/RESULTS.md#b2-re-checked-at-matched-precision-bricks-5152)): **adopted.** Step 1 (MreB validation): M1 0.481 against 0.436, M2 0.378 against a floor of 0.369. Step 2 (pits, blind, once): M1 0.761 against 0.757, M2 0.688 against a floor of 0.668, precision 0.810 against 0.786; narrow and seed-dependent on the pits. Single-frame routed Noise2Void's independent-noise network is now N2V2's U-Net (`--unet residual` for the earlier one; 3-frame training keeps it, since N2V2's U-Net is single-frame) |
| 53 ✅ | build | **Pilot I/O** (owner, 2026-12-02, Option 2 after brick 52; one build brick in two parts, so the build/quality cadence holds): (1) a deterministic **Methods paragraph** in the denoise report, built only from what the run already records; (2) `dora-bio watch`, a **watch folder** that ingests only finished files and publishes each output by atomic rename | [spec](#brick-53-spec-pilot-io-the-methods-paragraph-and-the-watch-folder) agreed 2026-12-02, before any of its code: the paragraph is identical across runs and cultures and names only recorded facts; a reader polling the output folder never sees a partial file; outputs equal `dora-bio denoise`'s byte for byte. **Part 1 done 2026-12-02** (gate 53): `MethodsText.Compose`, the report's Methods section, the run's routing plan in the report's data. *Note, 2026-12-02:* the app-equals-CLI check of the paragraph sits in gate 8, not gate 42 as the spec says: gate 8's app denoises with the model it loaded, which the CLI can load too, while gate 42's app adapts its model before saving, which no CLI run can reproduce. Gate 42 checks instead that a saved report's paragraph names the saved copy, its SHA-256, the input's and the model's hash. **Part 2 done 2026-12-02** (gate 53): `dora-bio watch` (`IngestTracker`, `WatchFolder`), the spec's ingest, output, folder and leftover rules, Ctrl+C and SIGTERM. *Note, 2026-12-02 (owner, after reviewing part 2):* a report already beside a new output is stale (its output didn't exist a moment before) and is replaced in the same single rename (`File.Move` with overwrite: `rename(2)`, or `MoveFileEx` replacing); outputs themselves are still never overwritten. And the paragraph keeps only the last path component of any name it is given, with either separator. **Brick 53 done.** |
| 54 ✅ | quality | **Q3b: the posterior blend with a noise estimate that sees correlation** (owner, 2026-12-02, after brick 53; top of the backlog since Q3): Q3's blend unchanged, with σ²_n from N3 (Immerkær's estimate divided by α = g_x g_y / 36, the fraction of correlated noise it sees, from the noise check's own neighbour correlations; α floored at 0.05) or N4 (N1's per-pixel shape at N3's level); A2 and A4 retrained with today's default | [pre-registered](#q3b-pre-registration-the-posterior-blend-with-a-noise-estimate-that-sees-correlation-row-54) 2026-12-02: a validation guard on the estimate before any blend runs (σ̂ / σ_measured within [0.67, 1.5] in noise SD at raw and avg2; per-modality means falling strictly from raw to avg16); then Q3's selection, bars and all-four-paths adoption; the clean-input warning rebuilt on the corrected scalar, reported, never gated. **Part 1 built 2026-12-02** (gate 54): N3 and N4 (`CorrelatedNoise`, `BlendNoise.CorrelatedImmerkaer` / `CalibrationAtN3`), Q3b's two arms, the model-free guard (`NoiseEstimatorGuard`, `blend-eval --noise-guard`, `tools/experiments/q3b_guard.sh`). **Guard passed 2026-12-02** (RESULTS.md, `q3b-guard`: all 6 band cells inside, N3 at 0.82–0.99 of the measured noise SD at raw where N2 read 0.28 on widefield; every modality's mean falling), so both arms go on. **Part 2 built** (gate 54): `blend-eval --q3b` (A2′/A4′, the selection, τ and the diagnostic's τ′ on validation; the test readout), `tools/experiments/q3b_blend.sh`. **Validation recorded 2026-12-02** (RESULTS.md, `q3b-validation`): A2′/A4′ trained; N4 chosen (5 of 19 cells, N3 4), τ 0.6487, τ′ 0.0364; at raw N4 costs 0.40–0.86 dB where Q3's N2 cost A1 2.91, so every raw cell still fails bar 2, and at avg8–avg16 6–21 of 46 images are harmed where Q3 harmed none; pushed before the single test. **Done 2026-12-02** ([results](docs/RESULTS.md#quality-pass-q3b-the-blend-with-a-noise-estimate-that-sees-correlation-gate-54)): **not adopted** (7 of 19 cells). On test_mix the corrected estimate cut the blend's cost at raw to 0.28–0.78 dB (Q3's: 2.36–3.22; on A2′'s widefield images −0.07 dB, where Q3's lost 5.80), still above bar 2's 0.05, and brought back the harm on cleaner frames that Q3's blend had removed: bar 1 fails at avg8 for A1, A2′ and A3 (9–10 of 48 harmed) and at avg16 for every path (1.08–1.50 dB below the input). The trust map isn't shipped (A1's and A3's raw false flags 13.6% and 14.3%, cap 10%; harmed tiles caught 15–46%, bar 80%). The diagnostic, reported only: the warning on N3's σ̂ catches 52–60% of each path's harmed images (brick 44's: 28–35%) but fires on 8 of 48 raw images (16.7%). FiLM's re-test (row 50's note) no longer waits on Q3b. *Owner, 2026-12-03, after the verdict:* FiLM stays parked (Q13's row) and Q3c is parked in the backlog (row Q3c), not put on the path |
| **Stage 3** | | **Context: 3D and time** | |
| 55 ✅ | build | **2.5D context along Z** (owner, 2026-12-03: five calls and three pins locked): each slice with its neighbours z − 1 and z + 1 as input channels, stepping along Z with every other axis fixed and mirrored at the ends; the context axis stored in the network (weights format 8, formats 1–7 unchanged); `train --frames 3 --along z` for routed Noise2Void (both networks) and supervised training; the z noise checks (reference-based ρ_z, blind ρ̂_z) and what a volume above 0.10 gets; Planaria's subset streamed from its archive and pinned | [pre-registered](#bricks-5556-pre-registration-25d-context-along-z) 2026-12-03, before any of its code: tiled equals whole volume (a one-slice halo, bit for bit); a single plane and a stack without Z refused, never a plane repeated; the z checks on synthetic volumes with known correlation; Planaria's kept files match their pins. **Built 2026-12-03** (gate 55, with Planaria's subset pinned and checked; both overlap audits in RESULTS.md): `train --frames 3 --along z` for routed Noise2Void and supervised training, weights format 8 (formats 2–7 written byte for byte as before, their hashes pinned in the tests), volumes streamed three slices at a time and equal to whole-volume inference bit for bit, Z = 2 allowed and Z = 1 refused, the blind z check in the training record, the report, the Methods paragraph and the Software tag, `noise-residual --along z` (brick 56's guard), `overlap-audit`, `synth --volume`; on a slowly changing synthetic volume z-context Noise2Void beat per-slice by 0.44 dB (26.16 against 25.72); the blind check reads high on 64² slices (the note after brick 56's pre-registration) |
| 56 ✅ | quality | **2.5D against per slice on Tribolium and Planaria:** Z1 (routed Noise2Void with z ± 1) against Z0 (today's default per slice), S1 against S0 (supervised), three seeds; time-lapses not re-run (brick 40's A3 cited) | [pre-registered](#bricks-5556-pre-registration-25d-context-along-z) 2026-12-03: the guard |ρ_z| ≤ 0.10 first; on validation, then once on test: at least +0.30 dB on both sets, end slices no worse than −0.10 dB, z-flicker within 0.5 points; the Noise2Void and supervised defaults on volumes decided separately. **Done 2026-12-04, not adopted:** both decisions failed validation on Planaria (Noise2Void −0.51 dB, supervised +0.19 dB) after passing on Tribolium (+0.41, +0.80), so neither test split was used and volumes still train per slice (RESULTS.md, brick 56) |
| 57 ✅ | build | **`dora-bio trace`: every layer's output exported for probing** (owner, 2026-12-09, for the neuralese study in the separate Bio-Dora repository, which pins a dora-bio commit and keeps PyTorch out of this one): one whole-plane forward pass that keeps each convolution's output (`DenoisingNet.Trace`), written as raw little-endian float32 with a trace.json (`ActivationExport`, CLI `trace`); matched noise pairs, one scene under independent and AR(1)-correlated noise from the same innovations (`SyntheticFluorescence.GenerateNoisePair`, `synth --noise-pair`), and scene density from the CLI (`synth --cells/--filaments/--puncta`). Nothing in denoising or training changes | gate 57: the trace is what the network computed (layers recompute with the reference kernels; the output is Predict's, tiling's and denoise's bit for bit), the export holds it byte for byte and an independent reader checks it, the pair differs in correlation only. **Built 2026-12-09.** The study's question, data, probes and bars are pre-registered in Bio-Dora, not here: it measures what the network represents and changes no default |
| **Stage 4** | | **Stronger base weights (optional offline GPU)** | |
| 58 | build | **GPU training and export:** a PyTorch training script for DORA's architectures that writes DORA's weight format | the same weights give the same outputs in PyTorch and in DORA's C# inference |
| 59 | quality | **Supervised scoreboard:** NAFNet-style blocks (with TLC-style local pooling, so tiling stays exact) and wider networks, trained on the GPU, against the 2025 challenge leaderboard and CARE run here | pre-registered |
| 60 | build | `train-stream`: training data read from disk as a seeded working set. **Spec (agreed 2026-11-27):** two-level seeded sampling: the seed shuffles which shards are resident, patches are drawn within the resident window, and LRU only decides what is evicted (compact per-image descriptors, pre-allocated pixel buffers, as in the owner's Galadriel loader notes); the cache changes I/O, never the draw order. Also: a step whose gradient isn't finite is skipped, in the trainer and `OnlineAdapter` (no effect on finite gradients, so every recorded result still reproduces) | peak memory flat in dataset size; bit-identical weights to an in-memory run with the same draw order, with a cache cap small enough to force eviction; and windowed sampling costs no quality against uniform sampling (FMD within the seed spread), since it mixes images less per step |
| 61 | quality | **The shippable model:** one network pretrained on the permissive corpus (synthetic + CC BY / CC0), adapted per sample on the CPU; `ATTRIBUTIONS.md` generated. Ablation arm (agreed 2026-11-27, from v1's progressive-noise and occlusion training): a calibrated Poisson–Gaussian noise ladder (5 tiers) plus 2×2-block and streak occlusion in pretraining, testing whether it stops isolated outliers passing through the global residual and top skip (spot precision, brick 32) | beats today's bundled model on every benchmark and on FMD, which it never saw; becomes the default |
| **Stage 5** | | **State of the art as a tool** | |
| 62+ | builds | **ROI correction brush** (agreed 2026-11-27, v1's "Teach Dora" done right): "not a spot" / "real structure" strokes adapt through `OnlineAdapter` (persistent Adam, never a fresh t = 1 sign-step), one-click rollback, every stroke in the weights' provenance and the journey log. One stroke (mouse-down to mouse-up) is one logged command (ROI mask, mode, steps, learning rate, seed), never a wall-clock coalescing window, and replaying the log reproduces the adapted weights bit for bit (a gate); undo is an in-memory ring of snapshots that hold the weights *and* Adam's moments and step count (about 1.4 MB each for the 118k U-Net, 32 deep), so an undone stroke leaves no momentum behind; its quality pass is pre-registered before it ships: on MreB, do a few brushed ROIs raise held-out spot precision without lowering recall, the whole-image slope or PSNR on frames that weren't brushed (shared convolution weights make every stroke a global edit). **Track Changes**, merged into the "what was removed" view: the signed difference between any two saved states (raw, base, adapted, brush edits), computed exactly on the CPU in float32 and only coloured by a shader (sign, deadband, diverging LUT), with a per-ROI net intensity change; denoised − raw is a hint, not a verdict, since raw is noisy; gated under Xvfb + Mesa by colour classes on positive, negative and in-deadband patches (headless Godot never runs shaders). Live telemetry stays reference-free (residual whiteness, the noise check, estimated SNR gain): slope and spot precision need a reference and stay benchmark measurements. The delta-channel export waits for the OME-TIFF writer and a per-output provenance file. **Viewer requests** (with `viewport-chunks` / `ui-stack`): the bridge keeps one pending slot per request kind (latest wins) instead of refusing work while busy, and a newer request cancels a stale frame between tiles (`TiledInference` already takes a cancellation token); a cancelled frame is never shown as finished; gate: a headless test scrubs 13 → 14 → 15 → 16 during a busy job and only 16 runs, with the shown frame carrying the last request's id. Frontend only: the CLI and gates keep their deterministic pipelines. Then: uncertainty view; the fidelity report in the app; vendor formats (OME-TIFF first, then CZI/ND2, from `vendor-corpus`); `ui-stack`; `viewport-chunks`; a napari/Fiji bridge; release | per brick |

**Numbering.** The rows were renumbered on 2026-11-27 when pilot readiness (41a–43) went in ahead of Track B; brick
numbers inside earlier pre-registrations are those of their time (brick 40's "train-stream, brick 47" is now 54). They
were renumbered again on 2026-11-28 when the app brick started, so that `bricks.sh`'s integer gates and these rows stay
one to one: 41a became gate 41 and 41b gate 42, and every later row moved up by one (RESULTS.md's "brick 43's do-no-harm
pass", written before, is now 44). On 2026-11-29 Q3 went in as row 45 (owner), so N2V2's pieces and ablation became 46–47,
EMA 48, the NAFNet blocks 49–50, and every later row moved up by one; the owner decision after brick 44's part B names
the rows of its day (EMA "row 47", NAFNet "rows 48–49", Track B "rows 45–46"), and train-stream is now 55. On 2026-12-01 the spot-curve pass went in as
rows 51–52 (owner), so 2.5D context became 53–54, GPU training 55, the supervised scoreboard 56, train-stream 57, the
shippable model 58 and the ROI brush 59+. On 2026-12-02 pilot I/O went in as row 53 (owner), so 2.5D context became 54–55, GPU training 56, the supervised scoreboard 57, train-stream 58, the shippable model 59 and the ROI brush 60+. On 2026-12-02 Q3b went in as row 54 (owner), so 2.5D context became 55–56, GPU training 57, the supervised scoreboard 58, train-stream 59, the shippable model 60 and the ROI brush 61+. On 2026-12-09 `dora-bio trace` went in as row 57 (owner), so GPU training became 58, the supervised scoreboard 59, train-stream 60, the shippable model 61 and the ROI brush 62+.

**Checkpoints.** The lab pilot starts as soon as stage 1 passes (Q12), not at the end. If Q12 misses, stage 1's
scoreboard (38) still runs, to show whether the gap is general or specific to the Q18 sets.

---

## Systems track: speed, big data and the viewport as an instrument (proposed 2026-11-26)

The owner proposed a three-layer design: a C++ GDExtension for I/O, memory and SIMD; the C# core for networks and
training; Godot for display, 3D and ROI tools. Checked against the code before planning:

- **The viewport already keeps the dynamic range.** Frames reach Godot as 32-bit float textures (`Image.Format.Rf`)
  and are contrast-stretched in a shader; nothing is reduced to 8 bits on the CPU. A 16-bit texture would halve the
  memory of a big stack, which matters for 3D, but it doesn't fix a precision problem.
- **C# already has what the C++ layer was for.** .NET 8 maps files into memory (`MemoryMappedFile`), works on
  unmanaged memory through spans and pointers with no GC involvement, and has AVX-512 (`Vector512`) and ARM NEON
  (`AdvSimd`) intrinsics. A C++ layer would add a third language and a native build per platform for abilities the
  core can reach in C#. **Not planned**; it comes back only if S1 finds a hot spot C# can't reach.
- **On the denoising path, compute dominates, not copying.** A 512² frame takes about 0.27 s to denoise, while reading
  and converting a 512² uint16 page takes milliseconds. Copies matter for *scrubbing* a large stack in the viewer,
  which is S3's and S4's job.
- **The CPU kernels have headroom.** A rough estimate from the parameter count (about 26k multiply-adds per pixel for
  the dilated network) puts today's speed near 50 GFLOP/s on 4 cores. That's roughly a tenth of this CPU's AVX-512 peak,
  and DORA's kernels use 256-bit vectors (`Vector<float>`'s default width). S1 measures it properly before anything
  is changed.
- **GPU compute through Godot is real but not "milliseconds everywhere".** A rough estimate for the 118k U-Net on a
  2048² frame (about 0.4 TFLOP) is tens to a few hundred ms on a discrete GPU and around a second on integrated
  graphics, against about 13 s on this CPU today. It would live in the Godot app only: a headless run has no
  RenderingDevice, so the CLI and servers keep the CPU path. It also crosses the owner decision of 2026-11-26
  (inference stays on the CPU), so it waits for a new decision.

| # | Brick | What | Gate |
|---|---|---|---|
| S1 | `perf-roofline` | `bench` reports achieved GFLOP/s **and memory bandwidth** per kernel (forward, backward, U-Net levels) against the machine's measured peaks (FMA throughput and streaming bandwidth), and a time breakdown of a stack run (decode, normalize, infer, encode, write) | numbers recorded; decides what S2 targets: vector width, or layout and cache tiling |
| S2 | `simd-512` | 512-bit kernels where the CPU has AVX-512 (`Vector512`), NEON on ARM, or a channel-blocked layout / cache tiling if S1 shows the kernels are memory-bound (the owner expects 1.5–2× from width alone, not 2×); Winograd F(2×2, 3×3) only as an optional, tolerance-tested path | bit-identical to the reference kernels (vectorized across pixels, so the summation order doesn't change); training and inference speed-up measured. Faster kernels also make every later quality pass cheaper |
| S3 | `mmap-stacks` | uncompressed TIFF/BigTIFF/MRC planes read through a memory map (`ImageStack` backend), so a 100 GB stack opens instantly and pages in what is viewed | resident memory flat while scrubbing a multi-GB stack; values identical to the stream reader |
| S4 | `viewport-chunks` (already planned) + **foveated order** | the tile queue sorted by distance from the viewport centre; tiles under the cursor first, the rest in the background | first visible tile within a stated budget; the finished frame identical to whole-frame inference (exact tiling holds) |
| S5 | `display-16bit` | R16 textures (half the memory of today's float ones) via `Texture2DRD`, with the contrast shader unchanged | displayed values equal the source within 1/65535; texture memory halved |
| S6 | `residual-lens` (the planned "what was removed" view) | a loupe showing raw, denoised, residual and the residual's local autocorrelation (from `NoiseDiagnostics`): removed signal shows up as structure, removed noise doesn't | on synthetic data, a deliberately erased filament lights up, and the residual of pure noise doesn't |
| S7 | `roi-probe` (the planned in-app fidelity report) | draw an ROI; get block-mean slope, bias and noise reduction of denoised against raw, live as Z/T is scrubbed, plus brick 32's metrics when a reference is loaded | without a reference it is labelled a consistency check (denoised should be an unbiased estimate of the raw mean), never "fidelity" |
| S8 | `live-adapt` | Noise2Void adaptation on a background thread with the preview refreshed every few epochs | the stop signal is whatever Q2 settles (no ground truth); the UI never blocks |
| S9 | `volume-view` | a 3D texture with maximum-intensity projection, ortho slices and clipping planes, for stage 3's 2.5D results | renders a known synthetic volume correctly; memory stated |
| S11 | `godot-net10` (agreed 2026-11-27): Godot 4.7/4.8 with .NET 10 for the app and the core together (the Godot project consumes the core, so they move as one; per the owner, Godot 4.5-mono can't target .NET 10, godotengine/godot#112701, and 4.8 moves its C# builds to .NET 10) | gates 7, 8 and 10 on the new Godot (SDK version, headless smoke test, CI's pinned download and SHA-512), the in-app noise check on load, and every recorded reproduction bit-identical; bench speed recorded. With it, a CPU-tier check: inference reproductions under `DOTNET_EnableAVX2=0` / `DOTNET_EnableAVX512F=0` (its kernels put pixels in the SIMD lanes, so they should match on any tier) |
| S10 | `gpu-infer` (**approved by the owner, 2026-11-26**: forward inference only, Godot app only, opt-in) | U-Net / dilated inference as RenderingDevice compute shaders in the Godot app; the CPU path stays the reference, the default for the CLI and headless runs, and the automatic fallback when no Vulkan RenderingDevice exists | max pixel difference < 1e-4 (normalized scale) and PSNR within 0.01 dB of the CPU on every architecture; speed recorded per GPU class |

**Order.** S1 and S2 come first: they're cheap, and faster kernels speed up every later experiment (training uses
the same convolutions). S3–S7 join stage 5 with `ui-stack`. S8 waits for Q2. S9 waits for stage 3. S10 is approved (see
the decisions above) and comes after the viewport bricks it serves. S1 and S2 are laid as one build brick (36), S1's
measurement first, so the build/quality cadence holds: 36 (S1 + S2), then 37 (Q19).

---

## Quality backlog (quality passes)

Ranked by expected value. Each item names the evidence it comes from. When a pass picks an item, its candidate,
bar and adoption rule are written here **before** it is measured.

| # | Item | Evidence | Status |
|---|---|---|---|
| Q3 | **"Do no harm" on clean inputs** (top since brick 44): every path pilots run harms cleaner images, and a noise-level warning can't pick them out | brick 44 part A: the bundled model, the default trained on raw frames and Adapt to sample fail from avg4 on, the default trained on the cleaner frames themselves from avg8 (avg16: −2.85 to −4.40 dB); the σ warning chosen on validation caught only 28–35% of each path's harmed images (80% needed). Earlier: Q1's all-level U-Net is the one model above the untouched image overall (40.15 vs 39.70); Q10 found σ can't route between models | **measured 2026-11-29 as row 45, not adopted** ([Q3 pre-registration](#q3-pre-registration-a-per-pixel-posterior-blend), [results](docs/RESULTS.md#quality-pass-q3-a-per-pixel-posterior-blend-gate-45)): the blend removes the harm on cleaner frames but costs 2.4–3.2 dB at raw, because neither noise estimate falls with averaging as it should (Immerkær's too small on noisy frames, NoiseCalibration's too large on clean ones); the trust map caught at most 18.9% of harmed tiles. Still open: what blocks it is σ²_n, not the blend's form. Candidates (owner's note, 2026-11-28): **a per-pixel posterior blend** of the blind-spot prediction and the input pixel (Laine et al. 2019; PN2V), weighted by the noise variance (`NoiseCalibration`'s gain and intercept) against the prediction's local variance (a variance output or a proxy), so clean or bright pixels lean on the input and the result tends to the identity without a threshold. Why not the warning or FiLM alone: harm follows local SNR (fine structure against shot noise), not one global σ, and a blind-spot network can't recover the centre pixel's detail at any noise level (A4 trained on avg8 frames still harms avg8). Also: all-level training for Noise2Void (Q1/Q11), and a per-image check of the output against the input |
| Q1 | **Best supervised recipe**: U-Net + all five FMD noise levels + a longer budget | U-Net +0.98 dB supervised and still improving at the 30-epoch cap (P4); all-level training +0.5 to +3.0 dB on cleaner inputs for supervised models (P2) | ✅ brick 25, **measured, not adopted** ([results](docs/RESULTS.md#quality-pass-q1-the-best-supervised-recipe)). Pre-registered bar: raw within 0.1 dB of 34.73, avg2–avg16 +0.5 dB on average, no level −0.1. Result: raw **−0.47** (34.26), avg2–avg16 **+2.39** on average (avg16 40.15, the first model above the untouched image). Raw missed, so nothing shipped |
| Q10 | **Noise-level routing**: pick the raw-trained or the all-level model per image from its estimated noise level | Q1: −0.47 dB at raw, +0.1 to +4.9 dB on cleaner inputs; P3's correlation routing worked | ✅ brick 27, **measured, not adopted** ([results](docs/RESULTS.md#quality-pass-q10-routing-each-image-by-its-noise-level)). The threshold chosen on validation sends every image to B: A's raw edge there is 0.34 dB, and noise σ can't pick out the images where A wins (even level-perfect routing: +0.06 dB). test_mix raw 34.28 vs the 34.63 needed. Lesson: with unknown noise levels, the all-level model alone is the better single supervised model (−0.3 to −0.5 dB on raw, +1 to +5 dB elsewhere): **a trade for the owner to weigh (see Q4)** |
| Q18 | **DORA against CARE and Noise2Void on public data** (`ext-bench`, field validation): the same images, the same scoring (CARE's brightness-matched protocol), and the same patch budget for DORA and for CAREamics run on CPU | the viability question: nobody has compared DORA with the tools biologists already use | ✅ brick 31, **measured, not competitive** ([results](docs/RESULTS.md#quality-pass-q18-dora-against-care-and-noise2void-on-public-data)). Supervised: DORA's U-Net matches CAREamics CARE (+0.07 dB over three sets, ahead on each). Noise2Void: DORA's default (26k-parameter dilated network) is 0.72 dB behind on average and about 1 dB behind on the two sets where Noise2Void works; on CARE 2D neither works, and DORA's noise check says why (correlated noise). By the rule, Q12 moves ahead of the pilot |
| Q13 | **A noise-conditioned U-Net (FiLM)**: one all-level model that is told how noisy each image is, so it can change its response per image instead of averaging over five noise levels | Q1: the all-level model loses 0.47 dB at raw; Q10: switching between two fixed models can't win it back; FFDNet-style conditioning (FiLM modulation rather than an input noise map) adapts one model smoothly | ✅ brick 29, **measured, not adopted** ([results](docs/RESULTS.md#quality-pass-q13-telling-the-network-how-noisy-each-image-is)). Seed 2026 raw 33.92 vs the 34.63 needed; over three seeds conditioning loses 0.19 dB at raw and 0.11 on cleaner levels, though the network does use its condition (a 2× wrong σ̂ costs 1.2 dB). Lessons: seed spread is about 0.3 dB, and Q1's raw cost was partly a bad seed (three-seed mean: 0.30 below the raw-trained U-Net, not 0.47). **FiLM's re-test (row 50's note) stays parked** (owner, 2026-12-03, after Q3b): it waits for a conditioning scalar that is unbiased and well calibrated from raw to avg16, and the best single-frame scalar so far, Q3b's N3, read 1.72–3.89× the measured noise SD on structured-routed confocal frames at avg4–avg16 and 2.61× on two-photon at avg16, so a re-test now would repeat Q13 |
| Q12 | **A wider U-Net and a longer budget for all-level training** (24 or 32 base features, more epochs; optionally pretrained on synthetic Poisson–Gaussian pairs, then fine-tuned on FMD) | same; costs about 2–4× the compute. A 60-epoch run takes only about 6 minutes on this CPU, so the budget is cheap to raise. Pretraining on synthetic noise, then fine-tuning on real data, has been tried on FMD before | ✅ brick 33 (self-supervised part), **measured, not adopted** ([results](docs/RESULTS.md#quality-pass-q12-closing-the-self-supervised-gap)). The U-Net (118k) won selection and, on the public sets, closed 60% of the gap (26.70 vs 26.28; CAREamics 27.00) and fixed the contrast compression (MreB slope 0.75 → 0.93, ratio error below the raw frame's). But the FMD guard failed: under Noise2Void the U-Net stops at epoch 4 on FMD and scores 31.21 (needed 31.48). Bigger (0.47M) and 0.2% masking were worse. The supervised all-level part moves to stage 4 |
| Q2 | **U-Net Noise2Void training**: its run stopped early (best epoch 4) and lost 0.47 dB | P4; **Q12**: the same early stop is the only thing between the U-Net and the new Noise2Void default (it wins the public sets and fixes fidelity). The logs show the FMD run chose its epoch on jittery validation PSNR while its masked loss was still falling | ✅ brick 35, **measured, not adopted** ([results](docs/RESULTS.md#quality-pass-q2-when-a-noise2void-u-net-should-stop)). The chosen rule (last of 30 epochs) cleared the public bar (26.84) and slope bar (0.96) and missed the FMD guard by 0.0006 dB (31.4794). The early stop on FMD had been protecting widefield: on correlated noise the masked loss keeps falling while the network learns the noise (widefield 27.98 → 26.29). The rule-only branch failed too (dilated −0.37 dB on FMD) |
| Q20 | **CARE 2D as a gate** (added after Q19): its two test images' references don't match their inputs (brick 32: the untouched image has slope 0.75 and a 31% ratio error), every method scores 19.1–20.1 dB on it, and its per-set floor alone kept Q19's routed U-Net from adoption | Q18, brick 32, Q19 | ✅ **owner decision 2026-11-26, after Q19 (disclosed)**: CARE 2D stays in every table and mean, without a per-set floor. Q19's rule re-applied without it: **adopted** ([results](docs/RESULTS.md#q20-care-2d-reported-without-a-floor-owner-decision-after-q19)); `train --mode n2v` now routes by the noise check by default. Q19's own verdict stays "not adopted" in the record |
| Q19 | **The U-Net with routing**: Q2's U-Net (last of 30 epochs, no ground truth) for images the noise check calls independent, and a structured-blind-spot network for those it calls correlated (P3's routed design, 32.97 dB with the dilated networks) | Q2: the U-Net gains +0.84/+1.02 dB on confocal/two-photon and loses only on correlated widefield noise, which routing already handles | ✅ brick 37, **measured, not adopted** ([results](docs/RESULTS.md#quality-pass-q19-the-u-net-with-routing)): FMD 33.24 dB (all floors met), public mean 26.78, MreB slope 0.96; CARE 2D 19.12 against its 19.20 floor. Was: quality pass 37, [pre-registered](#q19-pre-registration-the-u-net-with-routing-brick-37). Guards set by the owner: the routing threshold is frozen on validation before FMD test is touched, and a per-modality floor sits next to the overall FMD guard, so a confocal/two-photon gain can't hide a widefield loss. Its validation rule also adds a per-set floor (Q2's four-set mean hid a 0.37 dB FMD validation loss) |
| Q21 | **A structured blind spot shaped to the measured correlation** (added after brick 38): Tribolium's noise correlates 0.75 one row apart and 0.30 two rows apart but 0.21 along a row ([diagnostic](docs/RESULTS.md#after-brick-38-why-the-noise-check-flags-every-tribolium-slice-post-hoc-diagnostic)), while diamond-2 hides neighbours in every direction; a footprint taller than it is wide (or one chosen from the noise check's own per-axis estimates) | brick 38's diagnostic; structured Noise2Void (Broaddus et al. 2020) masks along the correlated axis. Also seen in brick 39: the noise check called 12 of 18 synthetic 64 × 64 frames correlated although their noise is independent, so densely structured small frames can fool it (Tribolium's verdict was confirmed against its references); a small-frame false-positive check belongs here | open; chosen on validation data, guarded on FMD widefield (isotropic, where diamond-2 is right) |
| Q22 | **An SNR curriculum for per-stack adaptation** (from v1's progressive targets, learning rate decaying): adapt on the clearest patches first, unlock the rest when the residual (raw − denoised) is white enough, checkpoint at each step | owner proposal 2026-11-27; v2 already keeps the target ladder with a decaying rate | open, backlog |
| Q23 | **An auto-configured sensor profile**: the noise check's per-axis estimates and `NoiseCalibration`'s gain choose the blind-spot footprint, the learning-rate decay and the stop rule before training | owner proposal 2026-11-27 (v1 journey log / "genome" idea); Q21 would be its first component | open, backlog; settings chosen on validation data |
| Q24 | **Noise-addition training without blind spots (FM2S-style)**: median-filter estimate plus calibrated Poisson–Gaussian noise added to the noisy image, trained noisier-to-noisy, so no masked pixel is ever replaced by a neighbour | candidate against brick 38's spot-precision gap, next to brick 45's N2V2 arms (Track B) and under the same precision and recall floors. Reference supplied by the owner, verification pending: Liu et al., "FM2S: Towards Spatially-Correlated Noise Modeling in Zero-Shot Fluorescence Microscopy Image Denoising", arXiv:2412.10031 (2024; Machine Intelligence Research 23(1), 2026) | open, backlog |
| Q25 | **Why A4 flickers, and a skip-centre arm that doesn't** (added after brick 40): A4's frame means drift by 6.4% / 2.3% of the reference range from frame to frame where every other arm stays under 0.4%. Untested guess: its output is mapped back with frame t's percentile map, taken from a very noisy frame, while its input frames used their own maps (the other arms map in and out with one map, so its noise cancels). Candidates: one map shared across the window (in training and inference), or a map from the neighbours; the brick 40 readouts (`seq-diagnose`: gain jitter, flicker) are the check | a new arm, pre-registered with brick 40's floors plus a flicker floor (at most A1's + 0.5% of the reference range); brick 40's verdict isn't re-opened | open, backlog |
| Q26 | **Brick 32's proportionality on noisy references** (added after brick 40): it takes each image's background and scale from single pixels' 0.1st and 99.9th percentiles, which residual noise moves, so a noisy reference makes even the raw input read as non-proportional (DeepCAD-RT per frame: 0.18 / 0.32; a synthetic exact copy: 1.49). The tile-mean version in `SequenceDiagnostics.TileFidelity` reads 0.99–1.03 there and still catches a square-root compression | re-measure every recorded brick 32 block both ways first; change the metric only with the owner's decision, since gates 32 and 38 reproduce today's numbers | open, backlog |
| Q27 | **The two-capture check, redesigned** (parked after brick 43, owner 2026-11-28): a gain-matched estimate (capture 2 mapped to capture 1 by a fitted offset and gain before the subtraction; a pure scale is wrong with a camera offset) against a reference from neighbouring captures instead of the whole series' mean | brick 43: the estimator and drift guard held where the field held still (309 of 310 orderings right on the three series that don't bleach; all five 1 px WideField_BPAE_B pairs warned), but a 1.2–2.9% dimming between captures favours methods that shrink intensity, and up to 17% bleaching over FMD's 50 captures biased the reference itself | parked: needs a multi-capture set not yet looked at, and its own pre-registration |
| Q11 | **An all-level model that keeps raw quality**: weight raw frames more in the training mix (e.g. 4 raw frames plus 1 of each other level) | Q1/Q10: the all-level model's raw loss comes from sharing capacity across five levels | open |
| Q4 | **Per-mode default architecture and recipe** (U-Net, and possibly all noise levels, when training with ground truth) | P4 rule kept the dilated default; Q1/Q10: the all-level U-Net trades −0.3 to −0.5 dB on raw frames for +1 to +5 dB on cleaner ones; **needs the owner's decision** | waiting for a decision |
| Q5 | **Validation that can tell close models apart**: 48 patches ranked U-Net and dilated Noise2Void the wrong way round | P4 (25.56 vs 25.39 dB on validation, opposite on test) | open |
| Q6 | **Seed variance**: every comparison is one run with one seed | all phases | **partly measured in Q13**: the all-level U-Net's raw score spreads 0.29 dB over three seeds; verdicts that hinge on less (P3's, P4's) remain single-seed |
| Q7 | **Structured blind spots on clean inputs**: the routed pair loses from avg4 up | P3 | open (overlaps Q3) |
| Q8 | **A better synthetic generator for the bundled model** (correlated noise, more realistic structure), measured on FMD | the bundled model is synthetic-only by license; it scored 32.15 dB on real data and is the worst on clean inputs | open |
| Q9 | **Calibration on dim 8-bit images** (curve-based variance stabilization) | P3: variance after the transform 0.41 on confocal | open, low priority |
| Q14 | **Haar wavelet down- and upsampling in the U-Net** (as in MWCNN): keep the three detail bands that 2×2 average pooling throws away (average pooling already is the Haar low band, scaled), and invert the transform on the way up | Q12's question by other means: more detail reaches the ½ and ¼ levels without widening them. Exact tiling holds because the 2×2 blocks align with the U-Net's tile alignment of 4 | open |
| Q15 | **Structural reparameterization**: train each 3×3 convolution with parallel 1×1 and identity branches, then fold them into one 3×3 kernel | inference is unchanged (same kernels, same speed, same function class); it only helps optimization, with reported gains around 0.1–0.2 dB for small super-resolution networks; costs about 1.5× per training step | open, low priority |
| Q16 | **A detail-refinement stage for "Adapt to sample"** (Noise2Detail, MICCAI 2025) | a three-layer network trained on one noisy image, aimed at fast inference for smart microscopy. Caveat: refining against the noisy image leaks noise unless the first estimate is blind to each pixel | open, research |
| Q3b | **The posterior blend with a better uncertainty estimate** (parked after Q3, owner 2026-11-29: Track B, EMA and the NAFNet blocks first) | Q3: the blend removed the clean-input harm (avg16 A2 35.81 → 40.40 dB, input 39.70) but cost 2.4–3.2 dB at raw; the post-hoc readout (RESULTS.md, validation only) shows why: Immerkær's σ² reads 0.43–0.59 of the measured noise variance on confocal and 0.08–0.18 on widefield, NoiseCalibration's 0.58–0.87 at raw and up to 1.7–4.9× on structured-routed images at avg4–avg16. Candidates when it's picked: an estimate that sees correlated noise (residual-neighbour correlation, the noise check's own statistics), or a blind-spot network that predicts its own variance; better blind-spot predictions from rows 46–50 also shrink (x − ŷ)² | [pre-registered](#q3b-pre-registration-the-posterior-blend-with-a-noise-estimate-that-sees-correlation-row-54) 2026-12-02 as row 54 (N3/N4); **measured 2026-12-02, not adopted** ([results](docs/RESULTS.md#quality-pass-q3b-the-blend-with-a-noise-estimate-that-sees-correlation-gate-54)): the correction fixed widefield at raw (−0.07 dB where Q3's blend lost 5.80), but the blend still costs 0.28–0.78 dB at raw, and the larger σ²_n on cleaner frames brought their harm back (avg16: 1.08–1.50 dB below the input). Still open: the pre-registration names Q3c (a network that predicts its own variance) as the next candidate; it isn't on the path: the owner parked it on 2026-12-03 (row Q3c) |
| Q3c | **A network that predicts its own noise level** (a variance head; named by Q3b's pre-registration as the next candidate if Q3b failed) | Q3b (row 54): the correlation-corrected estimate was close to the truth on widefield (1.04× the measured noise SD at raw; the structured network's images lost 0.07 dB, where Q3 lost 5.80) and on two-photon (0.96×), yet the blend still cost two-photon 0.76 dB at raw, so the cost isn't only the scalar's error; and on cleaner frames N3 read high (1.72–3.89× on structured-routed confocal frames at avg4–avg16, 2.61× on two-photon and 1.30× on widefield at avg16) | **parked (owner, 2026-12-03), not on the path.** An accurate scalar already missed bar 2 on two-photon, so a third σ̂ estimator feeding Q3's 9 × 9 blend won't rescue it, and a learned noise predictor brings synthetic-to-real domain shift under the permissive training rule (synthetic, CC BY and CC0 only). If clean-input harm comes back onto the path, the pass tests a different mechanism (for example the correlation between the residual and the prediction's structure, or an end-to-end uncertainty head), not another scalar σ̂ fed into the same blend |
| Q28 | **MreB, a clean target for the U-Net** (post hoc, added after brick 44; owner, 2026-11-29): the noise check calls every MreB image independent, so the U-Net alone does the set, and it is the widest gap to CAREamics in brick 44 | brick 44: −0.27 dB behind N2V2 at DORA's budget with three seeds (part B, behind on every seed; interval [−0.47, −0.06], unresolved), −0.46 dB behind N2V2 run as documented (part C, behind) | open: a target to measure with Q3's blend and the NAFNet blocks (Q17) after the submission, not a pass of its own. Brick 47 (2026-11-30): N2V2's U-Net (B2) reads +0.29 dB ahead of N2V2 on MreB's test images (competitive) but failed the pre-registered recall bound (−3.1 points), so it isn't shipped |
| Q17 | **NAFNet-style blocks** (simple gates, channel attention) inside the U-Net | simple convolutional blocks rival transformers at a fraction of the cost. Channel attention pools over the whole image, which breaks exact tiling: pool over a fixed local window instead (the TLC fix), in training and at inference, and widen the tiling margin by half the window | open, after Q12 |


### Q13 pre-registration

Written before any of Q13's code exists. Nothing below is tuned on data; the only choice made on data is the
trainer's usual best-validation epoch.

- **Candidate.** P4's U-Net (16 → 32 → 64 features, depth 2) with FiLM modulation after each of its 10 hidden
  convolutions: z = γ(s) ⊙ conv(x) + β(s), then ReLU (the final 1-channel convolution is not modulated). The condition is
  one number per frame, s = ln(σ̂ / 0.05), where σ̂ is Immerkær's noise σ of the whole normalized input frame (the measure
  behind Q10's router). One small shared network maps s to every γ and β: 16 hidden ReLU units, γ = 1 + output,
  β = output. Its output layer starts at zero, so an untrained conditioned U-Net computes exactly the plain U-Net. That
  adds about 10.9k parameters and well under 1% of the compute.
- **Measuring σ̂.** It is measured once per frame, before tiling, so tiled output still equals whole-image output. In
  training it is measured on each full training frame (never per patch), so the network learns the estimator's errors
  as well as its signal. FiLM rather than an input noise map, because in a convolutional network a constant extra input
  channel only shifts the first layer's biases. FiLM reaches every resolution level.
- **Recipe.** Exactly Q1's candidate: supervised, all five levels (2 frames each), batch 16, 64 px patches, 50 steps ×
  up to 60 epochs, seed 2026, validation on held-out FOVs, best-validation epoch kept. The only change is the
  conditioning.
- **Mechanism check** (recorded, not part of the bar). On the 46 validation FOVs, evaluate with σ̂ doubled and halved. If
  PSNR moves less than 0.05 dB, the network has learned to ignore s, and a gain is not from conditioning.
- **Seeds.** Seed 2026 decides the bar, like for like with Q1 and Q10. Seeds 2027 and 2028 are also run, for both the
  conditioned and the plain all-level recipe. This is the first spread measured across seeds (toward Q6).
- **Bar** (test_mix, all 48, seed 2026). Raw ≥ 34.63 dB (the raw-trained U-Net's 34.73 − 0.1). The mean over avg2–avg16
  ≥ 37.56 (Q1's all-level 37.66 − 0.1). No level more than 0.2 dB below Q1's all-level model. **And robustness:**
  averaged over the three seeds, the conditioned recipe beats the plain all-level recipe at raw by at least 0.2 dB.
- **Adoption rule.**
  - **Bar met:** one model then matches the raw specialist on noisy frames and the all-level model elsewhere, which
    removes the trade Q4 is waiting on. `train --mode supervised` defaults to the conditioned U-Net (`--condition noise`)
    and, for FMD data, to all five levels, and Q4 closes for the supervised mode. Noise2Void and the bundled model keep
    the dilated network (P4's rule).
  - **Raw at least 0.2 dB above Q1's all-level model (≥ 34.46), but below 34.63:** "measured, not adopted, improvement
    recorded", and Q12 runs with conditioning on.
  - **Otherwise:** "measured, not adopted".
  - In both misses, conditioning stays an opt-in (`--condition noise`), like `--vst`.
- **Prior, stated now.** The gain may be small. Blind Gaussian denoisers trained on several noise levels come within
  about 0.1 dB of level-specific ones (DnCNN-B against DnCNN-S), so part of Q1's 0.47 dB may come from capacity (Q12)
  or from raw frames being only a fifth of the mix (Q11), not from the missing noise level.

### Q18 pre-registration: DORA against CARE and Noise2Void on public data (`ext-bench`)

Written before any of its code exists or anything is measured.

- **Datasets.** The three paired sets from `ext-data`: DeepBacs *E. coli* MreB (30 training pairs, 5 test), DeepBacs
  *E. coli* nucleoid (28, 2) and the ZeroCostDL4Mic CARE 2D example (22, 2). Only each set's own test images are
  scored, and nothing trains on them. (*B. subtilis* has no ground truth, so it isn't scored.)
- **Scoring: CARE's protocol**, because the high-SNR images are 3.3–10.8× brighter than the low-SNR ones. Each
  reference image is normalized by its 0.1st and 99.9th percentiles. Each output is then matched to it by the
  least-squares scale and offset (CSBDeep's `normalize_minmse`), and PSNR (data range 1) and SSIM are measured. Every
  method gets this treatment, the untouched noisy input included, so no method is helped or hurt by its brightness.
  A dataset's score is the mean over its test images; the headline is the mean over the three datasets.
- **Methods.** The training settings are fixed now.
  1. Noisy input and the bilateral filter.
  2. **DORA out of the box**, with no training on the dataset: the bundled synthetic model, and the FMD-trained
     supervised U-Net (`runs/p4/unet_sup.bin`; not shippable today, see the FMD licence decision).
  3. **DORA Noise2Void:** the default recipe (dilated network, 30 epochs × 50 steps, batch 16, 64 px patches, seed
     2026) on the training split's noisy images.
  4. **DORA supervised:** U-Net 16 → 64, depth 2, 60 epochs × 50 steps, batch 16, 64 px patches, seed 2026, on the
     training pairs. Each image of a pair is normalized by its own percentiles, CARE's convention.
  5. **CAREamics Noise2Void and CARE** (version pinned in `tools/experiments/requirements-careamics.txt`), their
     default 2D configurations with 64 px patches and batch 16, on CPU, trained on the same images. They get the same
     number of training patches as DORA's matching method: 24,000 for Noise2Void and 48,000 for CARE.
  Wall-clock training and inference times are recorded for every method on this machine; they're not part of the bar.
- **Bar.** DORA is **competitive** if, averaged over the three datasets, DORA supervised is within 0.5 dB of CAREamics
  CARE **and** DORA Noise2Void is within 0.5 dB of CAREamics Noise2Void.
- **Adoption rule.**
  - **Competitive:** the field-validation track goes on to the pilot with these numbers, and the README states them.
  - **Not competitive:** Q12 (capacity and training budget) moves ahead of the pilot, and the README states the gap.
  - Either way, the numbers are recorded and the README reports them.
- **Known weaknesses, stated now.** The test splits are tiny (5, 2 and 2 images), so per-image scores are reported
  too. One seed per method, and Q13 measured a seed spread of about 0.3 dB. The baselines are run here, on CPU, with
  an equal patch budget, not the GPU budgets their authors used, so their own published numbers may be higher.

### Q12 pre-registration: closing the self-supervised gap (brick 33)

Written before any of its code exists or anything is run.

- **The gap (Q18, brick 32).**
  - **PSNR:** DORA's default Noise2Void averages 26.28 dB over the three public sets, against 27.00 for CAREamics
    Noise2Void. DORA's is a 26k-parameter dilated network masking 2% of pixels for 30 × 50 steps; CAREamics' is a
    334k-parameter U-Net masking 0.2%.
  - **Fidelity:** DORA's compresses contrast on MreB (slope 0.75, against CAREamics' 0.86).
  - **Budget:** two of its three runs were still improving at the 30-epoch cap.
- **Candidates, chosen in three steps on validation images.** The validation images are the fifth of each training
  split that the trainer holds out with seed 2026, scored with CARE's protocol against their high-SNR partners. The
  test images aren't touched until the end.
  1. **Network:** the dilated stack (26k parameters, today's default), and the U-Net with 16 base features (118k) and
     with 32 (about 0.47M, CAREamics' size). All at 2% masking and 30 × 50 steps.
  2. **Masking**, for the chosen network: 2% against 0.2% of pixels.
  3. **Budget**, for the chosen network and masking: 30 against 90 epochs (× 50 steps). This step runs only if at least
     two of step 2's winning runs ended at the 30-epoch cap.
- **How each step chooses.** It keeps the candidate with the highest mean validation PSNR over the three sets among
  those whose MreB validation slope is at least 0.85; if none qualifies, the highest mean PSNR. Ties within 0.05 dB go
  to the cheaper candidate.
- **Fixed throughout:** batch 16, 64 px patches, seed 2026, Adam at 1e-3 with DORA's plateau decay and early stopping,
  dihedral augmentation, plain (unstructured) blind spots, and the noisy images of each training split only.
- **Bar** (on the test splits, after choosing): mean PSNR over the three sets ≥ 26.70 dB (CAREamics Noise2Void's 27.00
  − 0.3) **and** MreB test slope ≥ 0.90.
- **FMD guard.** The chosen recipe is also trained with P3's plain Noise2Void settings (raw frames, 4 per FOV, seed
  2026, FOV 19 excluded). It must score at least 31.48 dB on test_mix raw: P3's plain Noise2Void scored 31.68, so it may
  lose at most 0.2.
- **Adoption rule.**
  - **Bar met and the guard holds:** the chosen network, masking and budget become `train --mode n2v`'s defaults, and
    the lab pilot is unblocked.
  - **Bar missed, but better:** if the test mean still gains ≥ 0.3 dB on today's default (≥ 26.58), without lowering the
    MreB slope, and the guard holds, it becomes the default anyway ("improved, not competitive"). The pilot stays
    blocked.
  - **Otherwise:** not adopted.
  - The supervised default is untouched by this pass.
- **Known weaknesses, stated now.**
  - One seed, and Q13 measured a spread of about 0.3 dB.
  - The selection uses ground truth on held-out training images, which a user wouldn't have. But it picks one default
    for everyone, the way CAREamics' defaults were picked.
  - CARE 2D's noise is correlated, so no plain Noise2Void can do much there. It stays in the mean, as pre-registered
    for Q18.

### Q2 pre-registration: when a Noise2Void U-Net should stop (brick 35)

Written before any of its code exists or anything is run.

- **What Q12 left.** Q12's U-Net (16 base features, 118k parameters, 2% masking, 30 × 50 steps) closed 60% of the gap to
  CAREamics on the public sets (26.697 dB against the 26.70 bar) and fixed MreB's contrast (slope 0.93). The FMD guard
  then failed: 31.21 dB on test_mix raw, against the 31.48 needed.
- **What the logs show (read after Q12, before this pass).** The trainer picks its best epoch, and stops early, on
  validation **PSNR whenever the validation images have clean partners** (FMD), and on the masked Noise2Void loss
  otherwise (the public sets, which load noisy images only). On FMD the U-Net's masked validation loss fell at almost
  every epoch (0.00531 → 0.00436 over 10 epochs) and its SSIM rose (0.54 → 0.65), but its PSNR on 48 patches only
  jittered between 25.0 and 25.6 dB after epoch 2. It peaked at epoch 4, so training stopped at epoch 10 with epoch 4's
  weights. Q12's explanation (the masked loss's noise floor hides real gains) doesn't fit FMD: there the noisy signal
  was the PSNR, and the masked loss was the one still improving. On the public sets the loss did decide, and runs
  stopped at epoch 15 (nucleoid) and 28 (MreB).
  - A self-supervised recipe shouldn't choose its weights with ground truth anyway: a user training on their own
    images has none.
- **Candidates** (the Q12 network: U-Net, 16 base features, depth 2, 2% masking, at most 30 × 50 steps).
  - **A, today's rule:** best epoch and early stopping (patience 6) on validation PSNR when the validation images have
    clean partners, else on the masked loss.
  - **B, masked loss, full budget:** best epoch on the masked validation loss always, ground truth or not; no early
    stopping (all 30 epochs); the plateau learning-rate decay follows the same loss.
  - **C, last epoch:** B's run, keeping the final weights. It needs no held-out images at all.
- **Choosing, on validation only.** Mean validation PSNR over four sets: the three public sets (the fifth of each
  training split held out with seed 2026, scored with CARE's protocol, as in Q12) and FMD (the validation FOVs of a
  seed-2026 run, raw frames, `fmd-eval --validation-seed 2026`). The highest mean wins. Ties within 0.05 dB go to C,
  then B (fewer moving parts). A's runs already exist (Q12's `unet16_*` and `fmd_guard`). **If A wins, the pass ends
  there: not adopted, and the test sets aren't touched.**
- **Fixed throughout:** batch 16, 64 px patches, seed 2026, Adam at 1e-3 with DORA's plateau decay, dihedral
  augmentation, plain blind spots; public sets from their training splits' noisy images; FMD with P3's plain
  Noise2Void settings (raw frames, 4 per FOV, FOV 19 excluded).
- **Scored once, on test, for the winner:** the U-Net on the three public test splits (PSNR, and MreB's slope) and on
  FMD test_mix raw. The dilated network (today's default) is also trained and tested under the winning rule, for the
  third branch below.
- **Adoption rule.**
  - **Competitive:** public test mean ≥ 26.70 dB, MreB test slope ≥ 0.90 and FMD test_mix raw ≥ 31.48 (Q12's bar and
    guard). The U-Net and the winning rule become `train --mode n2v`'s defaults, and the lab pilot is unblocked.
    Verdict `adopted`.
  - **Improved:** public test mean ≥ 26.58 (+0.3 dB on today's 26.28), MreB slope ≥ 0.75 (not below today's) and the
    same FMD guard. Same defaults; the pilot stays blocked. Verdict `improved`.
  - **The rule alone:** otherwise, if the dilated network under the winning rule loses at most 0.10 dB against today
    on both the public test mean (≥ 26.18) and FMD test_mix raw (≥ 31.58), the rule becomes the Noise2Void default
    with the dilated network: model selection without ground truth, at no measured cost. Verdict `rule-only`.
  - **Otherwise:** not adopted. Verdict `not-adopted`.
  - Supervised training is untouched.
- **Known weaknesses, stated now.**
  - One seed; Q13 measured a spread of about 0.3 dB, which is as large as the margins here.
  - The guard needs +0.27 dB over the U-Net's 31.21, and the B/C choice uses ground truth on held-out images, as Q12
    did (it picks one default for everyone).
  - The rule changes when training stops, not what the network learns. If the U-Net under Noise2Void is simply worse
    on widefield FMD (it was level with the dilated network there: 27.98 against 27.97), longer training won't fix it.

### Q19 pre-registration: the U-Net with routing (brick 37)

Written before any of its code exists or anything is run.

- **Where it comes from.** Q2: Q12's U-Net under rule C (all 30 epochs, last epoch kept, no ground truth in the choice)
  gains where noise is independent from pixel to pixel (FMD confocal +0.84, two-photon +1.02 dB; public sets 26.84, MreB
  slope 0.96) and loses on widefield, whose noise is correlated (−1.69 dB), because the masked loss rewards it for
  learning that noise. P3: routing each image by DORA's noise check to one of two networks (plain blind spots for
  independent noise, structured diamond-2 blind spots for correlated noise) is DORA's best ground-truth-free result on
  FMD: **32.97 dB** on raw test_mix (confocal 34.09, two-photon 32.46, widefield 31.76).
- **The candidate: P3's routed pair with one network changed.** The network for images the noise check calls
  independent becomes the U-Net under Q2's rule C (16 base features, depth 2, 2% masking, `--select loss --patience 0
  --keep last`), trained only on those images, as P3's plain network was. The network for images it calls correlated
  is chosen on validation (below) between P3's own (dilated, diamond-2, `runs/p3/n2v_corr.bin`) and a U-Net with diamond-2
  blind spots under rule C, trained on the correlated images.
- **Guard 1 (owner): the routing threshold is frozen on validation.** Disclosed: the noise check's threshold of 0.4 was
  placed in brick 14 in the gap between FMD's *test* images' estimates. Before test is touched, every validation FOV
  (the FOVs a seed-2026 run holds out, raw frames) gets the noise check's estimate and the ground-truth correlation
  (noisy minus clean). If 0.4 puts every validation FOV on the side its ground truth says (truth ≥ 0.4 is correlated),
  it stays. Otherwise the threshold becomes the midpoint of the validation gap, or, with no gap, the value that
  misroutes the fewest validation FOVs (ties go to the value nearest 0.4). It is frozen before scoring test, and the same
  threshold routes training images, validation images and test images.
- **Choosing the correlated network: on validation, widefield only.** Mean validation PSNR over the validation FOVs whose
  (frozen) noise check says correlated. The higher wins; within 0.05 dB, P3's (no new network). No averaging across
  microscope types: Q2's four-set mean hid a 0.37 dB FMD validation loss.
- **Public sets, same recipe per set.** Each set's training images are routed by the frozen noise check: images called
  independent train the U-Net under rule C, images called correlated train the chosen correlated design with diamond-2
  blind spots, and each test image goes to its routed network. (If a set has images of only one kind, only that
  network is trained.) Scored with CARE's protocol as in Q18; MreB fidelity as in brick 32.
- **Fixed throughout:** batch 16, 64 px patches, seed 2026, Adam at 1e-3 with DORA's plateau decay, dihedral
  augmentation, at most 30 × 50 steps; FMD with P3's settings (raw frames, 4 per FOV, FOV 19 excluded); FMD scores
  unrounded (`fmd-eval --precise`).
- **Adoption rule (all on test, after the choices above).**
  - **FMD, against P3's routed pair:** overall ≥ 33.17 dB (32.97 + 0.2), **and** (guard 2, owner) every microscope type
    at least its P3 routed score − 0.1 dB: confocal ≥ 33.99, two-photon ≥ 32.36, widefield ≥ 31.66.
    *(Amended after the result by Q20, an owner decision: CARE 2D's per-set floor below was dropped; see the backlog.)*
  - **Public sets:** mean ≥ 26.70 dB and MreB slope ≥ 0.90 (Q12's bar), and no set more than 0.1 dB below today's
    Noise2Void default there (Q18: MreB 25.83, nucleoid 33.71, CARE 2D 19.30).
  - **All met: adopted.** `train --mode n2v` routes by the noise check: its training images that are called independent
    train the U-Net under rule C, the ones called correlated train the chosen correlated design (a mixed set yields two
    weights files, the second for `denoise --weights-correlated`), and `info --default-n2v` reports it. The lab pilot is
    unblocked.
  - **Otherwise: not adopted.** Nothing ships; the routed pair stays an opt-in recipe.
- **Known weaknesses, stated now.**
  - One seed, and the margins (0.1–0.2 dB) are within Q13's measured seed spread of about 0.3 dB.
  - FMD's test images were looked at for P3's routed pair (design 2 was devised after design 1's test results) and for
    the 0.4 threshold; this pass's baseline therefore carries that history.
  - Two networks cost twice the training of one.

### Scoreboard pre-registration: DORA's self-supervised default against CAREamics (brick 38)

Written before any of its code exists or anything is run. A measurement, not an adoption pass: nothing ships from it.
The reading below decides only the order of the next bricks.

- **What is compared.** DORA's default Noise2Void since Q20 (`train --mode n2v`, routed by the noise check) against
  CAREamics 0.3.5 Noise2Void and N2V2 (its blur-pool and median-replacement variant, `use_n2v2=True`), each with its
  default 2D configuration, plus the noisy input and the bilateral filter. Every method gets the same budget: 30 × 50
  steps, batch 16, 64 px patches, seed 2026, CPU only.
- **Sets: every benchmark DORA can score here.** Scored with CARE's protocol (reference normalized by its own 0.1/99.9
  percentiles, output matched by least squares), except FMD, which keeps its own protocol (8-bit PSNR on raw test_mix).
  - **FMD:** training on the raw training frames (4 per FOV, FOV 19 never), testing on test_mix raw.
  - **DeepBacs MreB, DeepBacs nucleoid, CARE 2D:** Q18's splits. CARE 2D is reported without a floor (Q20).
    CAREamics Noise2Void's numbers there are Q18's runs (same protocol), not re-run.
  - **MDC25 Tribolium** (3D patches of 16 × 64², used as 2D slices): training on the noisy slices of patches
    00001–02000 (32,000 slices); testing on patches 15251–15500 (4,000 slice pairs). The slices of one patch form one
    group, so DORA's validation split never separates them.
  - **BioSR+ clathrin-coated pits** (raw SIM frames, 9 per file, 512 × 256): training on the noisy frames of cells
    001–040 at all 8 signal levels (2,880 images); testing on cells 041–048 (576 pairs). One cell is one group. Scores
    are reported per signal level and overall.
- **Not scored, and why (stated now).** The 2024 challenge sets (W2S, SUPPORT, JUMP): the organisers hold the references,
  so scoring them needs a submission from the owner's account. DeepCAD-RT: its high-SNR movie is not a frame-aligned
  reference (blurred matched frames correlate 0.51–0.72 with the low-SNR ones, barely more than frames 50 apart).
  **Corrected 2026-11-27 (after the run):** that test was flawed (static anatomy correlates at any lag); compared on
  what changes in time, both DeepCAD-RT pairs here are synchronised with no spatial offset
  ([results](docs/RESULTS.md#before-brick-40-are-deepcad-rts-high-snr-movies-frame-aligned-references)).
  Planaria and the other four BioSR+ structures: not downloaded (disk); the script takes them when they are.
- **Reported:** PSNR and SSIM per set (BioSR+ also per level), MreB's fidelity (slope, ratio error, spots real), and
  wall-clock training time.
- **The reading, fixed now.**
  - DORA is **competitive** on a set when its PSNR is at least the better CAREamics variant's − 0.3 dB.
  - If CAREamics N2V2 beats CAREamics Noise2Void by ≥ 0.3 dB on at least two of the five sets with references
    (excluding CARE 2D), stage 2's N2V2 brick (39) stays next. Otherwise Noise2Noise from neighbouring frames goes first.
  - If DORA trails the better CAREamics variant by more than 0.3 dB on at least two of those five sets, the next quality
    pass targets the largest such gap.
- **Known weaknesses, stated now.** One seed (spread about 0.3 dB, as large as the margins). A CPU budget far below
  what CAREamics' authors train with, the same for everyone. Tribolium is 3D data scored in 2D (CARE's own model for it
  was 3D). BioSR+ raw SIM frames are usually reconstructed, not denoised, so they test the denoiser rather than the
  application.
- **Result (added after the run, 2026-11-27):** DORA competitive on all five sets (FMD +1.76 dB; worst MreB −0.24 and
  nucleoid −0.28); N2V2 ahead of Noise2Void by ≥ 0.3 dB on one set (Tribolium), so Noise2Noise goes first; no targeted
  pass. One deviation: Planaria and the other BioSR+ structures aren't taken by the script yet (each needs a split rule
  fixed in advance). [Results](docs/RESULTS.md#the-self-supervised-scoreboard-brick-38).

### Brick 40 pre-registration: time-lapse modes on real data (Track A)

Written before any of its code exists or anything is run, and approved by the owner on 2026-11-27 with the floors,
budget, splits and boundary rule below. The old row 40 is split: **Track A (this brick)** compares the time-lapse modes
on real time-lapses; **Track B** (the N2V2 ablation) needs N2V2's pieces built first, so it is bricks 41 (build) and 42
(its pass, pre-registered before 41's code is measured).

- **Data (fixed now).** DeepCAD-RT zebrafish optic tectum (492 × 492, 6,955 frames, mostly still, GCaMP6s calcium
  activity) and neutrophil pair 02 (512 × 512, 5,706 frames, motile cells), both two-photon, both measured synchronised
  with their high-SNR movies at offset (0, 0, 0) and with close-to-independent noise
  ([results](docs/RESULTS.md#before-brick-40-are-deepcad-rts-high-snr-movies-frame-aligned-references)), so frames are
  compared as they are, with no shift and no crop. Per movie, contiguous blocks with 10-frame guard gaps:
  - **training** frames 0–1199 (training holds its frames in memory until `train-stream`, brick 47, hence 1,200),
  - **validation** 1210–1359,
  - **test** 1370–1669: the primary block, the only one the adoption rule reads,
  - **late test** 5000–5299, neutrophil pair 02 only: **reported, never gating** (it asks whether a model trained on
    the first minutes still holds late in the movie, when cells have moved on).

  Frames outside these blocks are not used. **Every block is a standalone sequence:** training pairs and windows,
  validation patches, test inference and the test masks below all reflect at the block's own first and last frames
  (at test frame 1370, t − 1 is 1371; at 1669, t + 1 is 1668), exactly what standalone inference on a 300-frame stack
  does, and never read a frame outside the block (1369 or 1670), so no block sees the guard gap or its neighbour.
- **Arms, all on the same U-Net (16 base features, depth 2) under Q2's rule C (patience 0, last epoch kept; the
  validation loss never uses the reference), with the same budget: 60 epochs × 50 steps, batch 16, 64 px patches,
  seed 2026, CPU.** The noise check is expected to route both movies to the U-Net (it flagged 0 of 24 sampled frames of
  either); the run reports its verdict on the training frames, and any frame it would send to the correlated network is
  a deviation reported next to the scores, not a second network.
  - **A1, single-frame Noise2Void:** today's default.
  - **A2, one-sided Noise2Noise:** t → t + 1 and t + 1 → t, one input frame (brick 39's `--mode n2n`).
  - **A3, the 3-frame spatiotemporal blind spot:** input (t − 1, t, t + 1), blind spots in t only (`--frames 3`).
  - **A4, skip-centre Noise2Noise (TeD-inspired, not a replication of TeD):** input (t − 1, t + 1), target t, every
    pixel in the loss, frame t never in the input; the output is the neighbours' mean minus the network's correction.
    Built in this brick: weights format 5 with an explicit residual-base byte; training targets are the block's
    interior frames only (T ≥ 3); inference reflects at the ends ((I₁, I₁) at t = 0); T = 1 is refused.
- **Validation loss, on a fixed deterministic subset.** Per movie, 48 patches of 64 px whose frames, positions and
  blind-spot masks are drawn once with seed 2026 from the validation block's interior frames (1211–1358, so every arm's
  inputs and target lie inside the block); the same frames and positions for every arm and every epoch (each arm scores its own loss on them: blind-spot MSE for A1 and A3, MSE against the neighbouring
  frame t + 1 for A2, against frame t for A4). It decides nothing under rule C; it is the convergence record.
- **Convergence.** An arm whose validation loss at epoch 60 is more than 1% below its loss at epoch 50 is reported as
  **not converged**, next to its scores. If A3 is flagged, one longer A3 run (180 × 50 steps, otherwise identical) is a
  **post-hoc diagnostic**, recorded beside the arms and never entering the adoption rule; the comparison stays at one
  matched budget.
- **Scored per test frame against the high-SNR movie (CARE's protocol per frame, as in Q18), then averaged over the
  block's 300 frames:**
  - **PSNR and SSIM.**
  - **Dynamic-pixel PSNR (the guard metric).** The mask is chosen on the reference after a σ = 1 Gaussian blur and a
    square root, so shot noise, whose variance grows with brightness, doesn't pull bright still pixels in:
    S = √max(blurred reference, 0), on the reference's raw values. The change at frame t is
    |S_t − ½(S_{t−1} + S_{t+1})|, its deviation from the neighbours' midpoint, and the mask is that frame's top 10%.
    PSNR is computed on the **unblurred** reference pixels inside the mask, after the whole frame's CARE match. This
    isolates transient onsets, peaks and acceleration, where A4 cannot see frame t and A3 can.
  - **Steady-motion PSNR (reported only):** the same with the change |S_t − S_{t−1}| + |S_t − S_{t+1}|, which also
    catches constant-velocity drift, where A4 should beat A2.
  - **Brick 32's fidelity** on the test frames (slope, ratio error, spots found and real).
  - Wall-clock training time.
- **Adoption rule (test, once, primary blocks only).** An arm becomes what `train --data STACK` does when neither
  `--mode` nor `--frames` is given (today a stack file then isn't a training set) if, against A1, on **both** movies:
  - test PSNR ≥ A1 + 0.5 dB,
  - dynamic-pixel PSNR ≥ A1 − 0.3 dB,
  - intensity slope ≥ A1's − 0.03.

  If several qualify, the highest mean test PSNR over the two movies wins; within 0.1 dB of each other, the one with
  fewer input frames (A2, then A4, then A3). If none qualifies, nothing ships and the modes stay opt-in. Single-image
  training is untouched either way.
- **Reported regardless:** every arm on every metric and block, the late block included, and the motile-minus-still
  difference of each arm's PSNR gain over A1 (neutrophils minus zebrafish), the number the motion question is about.
- **Known weaknesses, stated now.** One seed (spread about 0.3 dB, below the 0.5 dB bar but not by much). Two movies,
  both two-photon. Only 1,670 frames of each, plus one late block of one movie. A CPU budget far below published methods'.
  The zebrafish frame rate, and so how many frames a calcium transient spans, isn't recorded with the data here. The
  neutrophils' "motile" label is the dataset's; how far cells move per frame isn't measured before the run. A top-10%
  mask always selects pixels, even in a frame where little changes; it measures where the most change is, not that
  there is any.
- **Result (added after the run, 2026-11-27):** the rule adopts A4 (test PSNR +0.71 / +1.24 dB over A1; A2 qualifies;
  A3 fails on the zebrafish, +0.05 dB). A3 tripped the convergence flag on the zebrafish; its pre-registered longer run
  (180 × 50) lowered the validation loss but not the test score. **Post-hoc veto (owner, disclosed):** two guards looked
  blind (the raw input's slopes 0.18 / 0.32; dynamic PSNR 3.5–6 dB under whole-frame PSNR for every row), so before the
  default was locked four readouts were added (`seq-diagnose`). The dynamic mask held no measurable real change, the
  per-frame slopes were an artifact of single-pixel percentiles on a noisy reference, and A4 flickers (6.4% / 2.3% of the
  reference range, against at most 0.4% for the other arms). By the veto rule set before the readouts, A4 isn't the
  default and no mode is promoted in its place. The anticipated weakness held and was worse: the "high-SNR" movies are
  too noisy at single-frame scale to measure transients, and the two movies' frame-to-frame changes are anti-correlated
  (unexplained). [Results](docs/RESULTS.md#time-lapse-modes-on-real-data-brick-40-track-a).

### Brick 44 pre-registration: pre-pilot safety and credibility

Written 2026-11-28, before any of its code exists or anything below is run. Already known, and named so it can't be
mistaken for a finding: the bundled model and older defaults at FMD's averaged levels (the P2–Q1 tables: every default
below the untouched 16-frame averages), brick 38's single-seed scoreboard, and the 3.2% darkening on wild actin. Not yet
measured: today's shipped paths at the averaged levels, the scoreboard's seed spread, CAREamics run as its documentation
says, and the exam set (not downloaded). Four parts; only part A can ship anything.

**A. Do no harm on cleaner inputs.** FMD test_mix at avg2, avg4, avg8 and avg16 (48 images each; raw for reference),
FMD's protocol (8-bit units, outputs clipped to 0–255, PSNR on 255). Four paths, the ones pilot users run:
- **A1** the bundled model (the app's Denoise);
- **A2** the routed Noise2Void default trained on raw FMD frames (`runs/q19/fmd_unet_indep.bin` with
  `runs/p3/n2v_corr.bin`), applied to the cleaner frames;
- **A3** the app's Adapt to sample on the image itself: the bundled model, one click of the app's default 20 steps
  (`RoutedAdaptation` as the app builds it: learning rate 1e-4, the adapter's seed 7) on that test image, then Denoise;
- **A4** the routed default trained on the cleaner frames themselves (`train --mode n2v` on that level's training
  frames, 4 per FOV, FOV 19 never; brick 38's budget, seed 2026), tested at the same level.

Per path, level and image: the harm, PSNR(output) − PSNR(untouched input), and the brightness error, mean(output) /
mean(truth) − 1, next to the input's own. **Rule:** a path does no harm at a level when its mean PSNR over the 48 is at
least the untouched input's − 0.1 dB **and** at most 5 of the 48 images are harmed by more than 0.5 dB.

**What follows.** If any path fails at any level, a clean-input warning is built and tested, and ships only if it
passes. The warning fires when the image's noise σ (Immerkær, on the image normalized by its own 0.1/99.9 percentiles:
what the app and the report already show) is below a threshold τ, and says the image looks clean, DORA may make it
worse, and the output should be compared with the input. τ is chosen on validation only: FMD's validation plan
(`--validation-seed 2026`, all five levels; never test_mix), labelling an image harmed when A2 lowers its PSNR by more
than 0.5 dB, as the largest τ at which the warning fires on at most 10% of the validation raw images. **Test bar:** on
test_mix it fires on at least 80% of the images each failing path harms by more than 0.5 dB, and on at most 10% of the
raw images. Pass: it ships in `denoise` (a line and the report) and in the app (the status line). Fail: no warning
ships, the limitation stays in the docs with these numbers, and Q3 goes to the top of the backlog.

**Brightness**, reported, not a gate: a path keeps brightness at a level when the brightness error is within ±2% on at
least 46 of the 48 images (raw included). A path that doesn't is named, with its worst case, in the README's limitations;
the report's existing 2% flag stays the user-facing guard.

**B. The scoreboard with three seeds.** Brick 38's sets, splits, protocols and budget (30 × 50 steps, batch 16, 64 px
patches), with seeds 2026 (brick 38's runs, reused where they exist), 2027 and 2028 for DORA's default, CAREamics
Noise2Void and N2V2. Per set and method, each test image's PSNR is averaged over the seeds; the better CAREamics variant
is the one with the higher mean. **Interval:** a two-level paired bootstrap (seeds with replacement, then test images
with replacement, one draw for both methods), 10,000 resamples, generator seed 44, the 95% percentile interval of the
mean difference DORA − better CAREamics. **Reading per set:** competitive when the interval's lower end is at least
−0.3 dB; behind when its upper end is below −0.3 dB; unresolved otherwise (expected on the two- and five-image sets).
A set read behind puts a quality pass for it ahead of the next build brick, as brick 38's rule did. CARE 2D is reported,
not read (Q20).

**C. CAREamics as its documentation says.** The documentation's multi-image 2D example
(`careamics-examples/applications/n2v/2D/BSD68_Noise2Void.ipynb`, read 2026-11-28): `create_n2v_config(patch_size=(64,
64), batch_size=64, num_epochs=100, use_n2v2=…)` with everything else at its defaults (steps per epoch from the data,
augmentation, masking), prediction with `tile_size=(128, 128), tile_overlap=(48, 48)`; Noise2Void and N2V2; CAREamics
0.3.5 on this CPU, seed 2026, part B's sets and scoring. A run whose first epoch projects past 4 hours is stopped and
reported as "not run as documented (projected N h)". Reported next to part B with training times; DORA's three-seed
mean against it per set, by part B's 0.3 dB rule without an interval. A measurement: nothing ships from it.

**D. One sealed exam: BioSR+ microtubules.** `biosr-microtubules` (Zenodo 10.5281/zenodo.7115540, `Microtubules.zip`,
2,086,204,514 bytes, MD5 f4fbbc079834dc37f8735cdce1818c2b, CC BY 4.0), not downloaded until this text and the exam's
code are committed. **Split, fixed now:** cells in file-name order, the last ⌈N/6⌉ cells test and the rest training
(the same rule gives clathrin-coated pits' 40 / 8), every signal level, raw SIM frames as 2D images, one cell one
group, as for the clathrin-coated pits. Noisy, bilateral, DORA's default and CAREamics Noise2Void and N2V2 at part B's
budget, seed 2026; CARE's protocol, per signal level and overall. **Single shot:** the committed script runs once. A
crash may be fixed and the run repeated, with the fix disclosed; once a score has been printed, nothing is rerun.
**Predictions, written now:** (1) DORA within 0.3 dB of the better CAREamics variant overall; (2) behind it at the
lowest signal level and ahead at the highest, as on the pits; (3) DORA at least 2 dB above the bilateral filter
overall. Read by brick 38's rule and recorded whatever it says.

**Gate 44:** the code's unit tests (the bootstrap on known distributions, the harm and brightness bookkeeping, the
split rule on the pits' 48 cells, the warning's threshold choice on validation only); every recorded block's reading
recomputed from its own numbers by the rules above; with the data and runs present, the blocks reproduce.

**Amendment 2026-11-28 (owner's review; written before any part B, C or D run or download, and before any of part A's
output was read: part A's measurement had already started when the review arrived, and nothing below changes a part A
rule).**
- **A, restated, not changed:** the warning's metric is the σ of the image normalized by its own 0.1/99.9 percentiles,
  so it is dimensionless and the same for 8-, 12- and 16-bit cameras and any offset; and the 80% bar applies to each
  failing path separately (the original text's "each failing path"), never to their union. Reading note for the
  results: FMD's ground truth averages 50 captures, and an avgN image averages N of them, so the untouched input shares
  part of its noise with its reference (16 of 50 captures at avg16) and scores a little higher than an independent
  capture would; a denoiser removes that shared part too. The 0.1 dB rule stays as written, a conservative bar.
- **B, a second interval:** with three seeds the bootstrap's seed level has only ten distinct draws and can read too
  narrow. So each set also gets the seed-level t interval: the three seeds' mean differences (each over every test
  image), their mean ± 4.303 × their standard deviation / √3 (t at 97.5% with 2 degrees of freedom). **The reading uses
  the wider of the two intervals** (lower end the lower of the two, upper end the higher), with the same rule. The
  three per-seed mean differences, their minimum and maximum, are printed beside it.
- **C, pinned:** both Noise2Void and N2V2, each its own run. A run stopped by the 4-hour rule is reported with its
  observed seconds per epoch, its projected wall-clock for 100 epochs, the epochs it finished, and, where CAREamics
  saved a checkpoint by then, that checkpoint's test score, labelled "at cutoff, not as documented" and not read.
- **D, pinned before the archive is downloaded:** cells are ordered by the number in their `Cell_NNN` folder, as
  integers, and the test cells are the last ⌈N/6⌉ of them in that order. Every signal level present for a cell is
  used, each `Level_NN` as found, with no level chosen or dropped; each level's raw SIM file contributes each of its
  frames as one 2D image, every frame, with no averaging or projection; each frame's reference is the matching frame of
  the cell's high-SNR file, as for the pits. A cell missing a level just lacks it, with no stand-in. Brick 34's
  manifest records this archive as 43 cells × 8 levels × 9 patterns (BioSR+, not the original BioSR's 55 × 9), so 8
  test cells; if it holds otherwise, the rule above applies to what it holds. If the pits' reader can't read the layout
  unchanged, the reader may be changed only to find the files, recorded in a dated note before any score is computed.

**Owner decision 2026-11-29 (after part B's readout; nothing above is changed):** no quality pass before the blind
submission. Part B's rule requires none (no set reads behind; MreB, the closest, is −0.27 dB on five images, unresolved),
and chasing it first would undercut the gate set in advance. Brick 44 finishes with part C, then the blind submission.
EMA weights (row 47) move down the backlog: part B's post-hoc split (docs/RESULTS.md) puts DORA's set-level seed sd at
about 0.09 dB on FMD, Tribolium, the pits and MreB, and halving it would change no reading. After brick 44 and the
submission, Q3's posterior blend (part A's harm from avg4 on) and the NAFNet blocks (Q17, rows 48–49) come first.
Track B (rows 45–46) keeps its place until the owner says otherwise.

### Blind submission pre-registration: AI4Life-MDC24

Written 2026-11-29 after brick 44 closed (`d9b31d8` on main), before any MDC24 training, container or upload; the
owner fixed the reference, the margin, the absence of predictions and where the image is built the same day, before
this was committed. Facts checked that day on the challenge's own pages (Challenge results, Data description,
Evaluation and metrics, Challenge details, Late submission at ai4life-mdc24.grand-challenge.org), the four Zenodo
records, and the example submission (`ai4life-opencalls/AI4Life-MDC24-example-submission` at `88accba`, read, not run).

- **Where the challenge stands:** submissions closed on 31/07/2024. Late submissions go through the organisers
  (ai4life@fht.org, the owner's email); they appear on the main leaderboards, not in the final standings. Only entries
  with public training and prediction code were eligible for the winner title; ours are public in this repository.
- **What is submitted:** DORA's shipped default and nothing else: `train --mode n2v` (routed, Q20) at brick 38's budget
  (30 × 50 steps, batch 16, 64 px patches), seed 2026, on each board's own noisy training file, then `denoise` with the
  routed pair. The challenge denoises its training images, so each board's model trains on the very file it then
  denoises. One model per board; no per-board tuning, no per-channel models, no temporal or 3-D modes, no ensembling, no
  test-time augmentation. Multi-channel stacks are planes, as the example container treats them.
- **Data:** Zenodo 10925855 (Hagen et al., structured noise 1), 10925939 (SUPPORT, structured noise 2: one confocal
  Penicillium volume of 1001 slices at 1024², not voltage imaging), 10912386 (JUMP, unstructured noise 1), 10925783 (W2S,
  unstructured noise 2), each one `noisy.tiff` under CC BY 4.0. Hagen's challenge record enters the manifest before it is
  downloaded (the earlier exclusion concerned the original Hagen sets). Weights trained on these are never committed
  (rule 12).
- **Container:** linux/amd64, holding the self-contained `dora-bio` executable and the weights, no Python, no network.
  It reads every `*.tif*` in `/input/images/image-stack-structured-noise/` (Hagen, SUPPORT) or
  `/input/images/image-stack-unstructured-noise/` (JUMP, W2S) and writes `/output/images/image-stack-denoised/<stem>.tif`:
  float32, the input's shape and page order, with ResolutionUnit, as the example does. It is run locally with
  `--network none` before any upload. The training script, the prediction entrypoint and the Dockerfile are committed
  before any training. The image is built in this container if a Docker daemon runs here, otherwise by the owner from
  the committed Dockerfile.
- **Single shot:** one upload per board. A container that fails to run may be fixed and resubmitted, with the fix
  disclosed; once a board shows a score, nothing is resubmitted to it, and nothing changes on leaderboard feedback.
- **Success bar, per board (owner, 2026-11-29: the reference is the best published CAREamics entry, the tool bricks 38
  and 44 compare against, and the margin is theirs):** competitive when DORA's SI-PSNR ≥ that entry − 0.3 dB.

  | Board | Best published CAREamics entry (SI-PSNR / SSIM) | Bar |
  |---|---|---|
  | Structured noise 1: Hagen et al. | N2V, mcroft, 30.8962 / 0.5534 (rank 2) | 30.5962 |
  | Structured noise 2: SUPPORT | N2V, edoardogiacomello, 28.8547 / 0.5272 (rank 3) | 28.5547 |
  | Unstructured noise 1: JUMP | N2V, mcroft, 35.4957 / 0.9413 (rank 2) | 35.1957 |
  | Unstructured noise 2: W2S | N2V2, edoardogiacomello, 35.0505 / 0.9025 (rank 2) | 34.7505 |

  Reported beside each, not read: SSIM, the gap to the rank-1 entry (COSDD on every board: 31.4847, 30.4415, 35.6282,
  35.6855), and where DORA would place, which keeps SUPPORT's non-CAREamics Noise2Void (rank 2, 29.7744) and JUMP's
  unranked entry without published code (35.6424) in view. No predictions are written (owner).
- **Order:** Hagen first (2-D, 166 MB; its structured noise exercises the correlated route and the container end to
  end), then W2S (already pinned and downloaded), JUMP (2.4 GB) and SUPPORT (2.1 GB, a volume denoised slice by slice).
- **CIDC25 (owner, 2026-11-29):** MDC24 first; then decide whether a 2-D baseline upload on CIDC25 is worth the container
  work, before Q3 and a temporal arm tested on data with real flashes.

### Q3 pre-registration: a per-pixel posterior blend

Written 2026-11-29, before any of its code exists or anything below is run; the owner fixed the margin (c = 1), the
adoption rule (all four paths), the trust map's independence and its numbering (row 45) the same day, before this was
committed. Nothing about the blend has been measured.

**Why.** Brick 44 part A: every path pilots run harms cleaner images. A1–A3 fail Part A's rule from avg4 on and A4 from
avg8 (at avg8, A2 is −0.70 dB with 19 of 48 images harmed); at avg4 A1–A3 still gain on average but harm 8–16 of 48. The
σ warning chosen on validation caught 28–35% of each path's harmed images. Harm follows local signal to noise, and a
blind-spot prediction can't recover the centre pixel's own information.

**Candidate.** Per pixel p, in the frame's normalized units (x_n = (x − Low) / Scale, `IntensityMap`), after inference
and on the whole frame:

  out(p) = ŷ(p) + w(p) · (x(p) − ŷ(p)),  w = σ²_prior / (σ²_prior + σ²_n),

x the normalized input and ŷ the network's normalized output (the denoised image: input − predicted noise).
- **σ²_prior** (how uncertain ŷ is given the neighbours) by the empirical-Bayes residual estimator:
  σ²_prior(p) = max(0, mean_k((x − ŷ)²)(p) − σ²_n(p)), mean_k the k × k box mean with reflected edges. It stays large
  where ŷ disagrees with x by more than noise explains (a clean frame, a blurred edge). The spread of ŷ alone is not a
  candidate: a network that over-smooths a structure makes it small exactly where it harmed. No margin: c = 1 (owner).
- **σ²_n**, two sources:
  - **N1**, NoiseCalibration's model fitted on the input frame in its original units (variance = gain · intensity +
    intercept), evaluated at the output in those units and mapped to normalized units:
    σ²_n(p) = (gain · ŷ_orig(p) + intercept) / Scale², with ŷ_orig = ŷ · Scale + Low;
  - **N2**, the frame's global σ̂² from Immerkær's estimator (`Metrics.EstimateNoiseSigma`) on the normalized frame,
    the measure part A's warning used.
  Both are measured once per frame and floored at 10⁻⁶.
- **Optional SVGF-style smoothing:** σ²_prior through one 3 × 3 edge-aware pass before w: binomial weights
  (1 2 1)ᵀ(1 2 1) / 16 times exp(−(ŷ(q) − ŷ(p))² / (2 σ²_n(p))), renormalized.
- **Arms:** N ∈ {N1, N2} × k ∈ {5, 9} × smoothing ∈ {off, on}: 8.
- **Where it runs:** after the network's tiled inference, on the whole frame (FrameDenoiser holds the frame anyway);
  σ²_n is a whole-frame estimate, so the blend itself is never tiled. Tiled inference already equals whole-frame
  inference (rule 5), so the blended output is the same whichever way the frame was inferred.

**Paths.** Part A's A1–A4, models and settings unchanged (A4 at avg2–avg16). In the routed paths the blend applies to
whichever network denoised the image; results are reported per network (U-Net, structured dilated) and per modality,
because on correlated noise (x − ŷ)² also carries the neighbours' shared noise and Immerkær underestimates correlated
noise, and a failure there must not hide behind a win elsewhere.

**Selection, validation only.** FMD's validation plan (seed 2026, one frame per FOV and level, 46 images per level, all
five levels; never test_mix). Guard first: an arm whose median σ²_n doesn't fall at each step from raw to avg16 is
excluded (N1 may fail on dim confocal, P3); every arm's per-level medians and their ratio to raw (about 1/N is expected
for N averaged captures) are reported. Among the rest, the arm that passes the validation versions of bars 1 and 2 in
the most (path, level) cells is chosen; ties by the higher mean PSNR over all cells.

**Test bar** (test_mix, 48 images per level, FMD's protocol, each path separately, once, with the chosen arm):
1. **Do no harm:** the blended path passes Part A's rule at every level: mean ≥ untouched input − 0.1 dB, and at most 5 of
   48 images harmed by more than 0.5 dB.
2. **Little cost where it was fine:** at raw, blended ≥ unblended − 0.05 dB, on all 48 images and on each network's
   images separately; at every other level where the unblended path passed Part A's rule, blended ≥ unblended − 0.10 dB.

**Adoption (owner: all four paths).** Only if bars 1 and 2 hold for A1, A2, A3 and A4 does the blend become the default
after Noise2Void inference (`denoise`, the app's Denoise and Adapt to sample; the Software tag and the report say so; an
option turns it off). Otherwise the blend ships as nothing, the README's limitation stays, and the numbers are recorded.
Brightness is reported as in part A, not a gate.

**Trust map (readout; ships on its own result).** Per 64 × 64 tile, the mean blend weight w̄ of the chosen arm: how
much the output would lean on the input because the network disagreed with it beyond noise.
- **τ, one global threshold, validation only:** the smallest τ at which each of A1, A2 and A3 flags (w̄ > τ) at most 10%
  of its own raw validation tiles; A4, which has no raw frames, uses the same τ. One τ, because the report can't know
  which path made the weights.
- **Test:** at avg4–avg16, for each path that fails Part A's rule without the blend, at least 80% of its harmed tiles
  (tile PSNR more than 0.5 dB below the untouched tile's, unblended) are flagged; and at most 10% of each of A1–A3's raw
  test tiles.
- **Independent of adoption (owner):** if the trust map passes, `denoise --report` and the app's report gain the tile
  map as a diagnostic, even if the blend itself isn't adopted (the map then shows where the unblended output disagreed
  with the input beyond noise); if it fails, nothing ships from it.

**Not done here:** no retraining, no new architecture (a kernel-predicting head and the NAFNet blocks come later and are
measured against this), no temporal use.

**Gate 45:** unit tests: w = 0 where the residual is pure noise at the true σ²_n (in expectation, on synthetic frames),
w → 1 as σ²_n → 0 with a residual present, N1 evaluated in original units (a frame and a rescaled copy give the same
normalized σ²_n), tiled inference with the whole-frame blend equals whole-frame inference with the whole-frame blend,
the blend switched off is bit for bit today's output; the recorded validation selection, guard, verdict and trust-map
readout follow the rules above, computed from their own blocks; the shipped defaults follow the verdict; with the data
and runs the blocks reproduce.

### Bricks 46–47 pre-registration: N2V2's pieces and their ablation (Track B)

Written 2026-11-29, before any of their code exists or anything below is run; the owner fixed the MreB bar, the fidelity
tolerances, the stop-on-B0 rule, the BioSR+ pits as a third guard, the order-independent median and the reuse of
structured-only runs the same day, before this was committed. Row 47's "to be pre-registered before 45's code is measured"
predates the 2026-11-29 renumbering: it means brick 46's code.

**Brick 46 (build): N2V2's two pieces** (Höck et al. 2022). DORA's U-Net already downsamples by 2 × 2 average pooling, a
blurred pool, so N2V2's third change (max-blur pooling instead of max pooling) has nothing to replace here.
- **Median replacement of masked pixels.** A plain blind spot's input value becomes the median of the other 24 pixels of
  its 5 × 5 window; a structured one's, the median of the 12 pixels at |dx| + |dy| = 3 (just outside diamond-2). Sources
  are read from the original, unreplaced patch, and only pixels that no blind spot in the patch hides count (pixels
  outside the patch are left out; an even count takes the mean of the two middle values), so the result doesn't depend on
  the order the blind spots are processed in, and no replacement carries a hidden pixel's value. A window with no
  eligible pixel falls back to today's rule for that pixel. Today a plain blind spot copies a random neighbour within
  radius 2, and a structured one a random pixel no footprint hides.
- **A U-Net without the global residual and without the top (level-0) skip.** Without the residual the network predicts
  the signal directly (denoised = net(x), not x − net(x)); the option lives in `NetConfig`, so inference, tiling, the
  trainer's loss and Adapt to sample all follow it from one place. An untrained network without the residual outputs about
  0 in normalized units, not about the input, so its untrained score is not comparable to the residual network's. Networks
  with the option write weights format 6; formats 1–5 load, and are written, byte for byte as before.
- **Gate 46:** finite-difference gradients for the option (unaligned shapes too); tiled = whole frame; FrameDenoiser,
  TiledInference, the trainer and OnlineAdapter give the option's output with no residual subtraction; median replacement
  never reads a pixel any footprint hides, doesn't depend on the order of blind spots, and is deterministic for a seed;
  format 6 round-trips and older formats are unchanged.

**Brick 47 (quality pass): the ablation.**
- **Arms:** B0 the routed default as shipped; B1 median replacement in both routed networks; B2 the U-Net option (the
  independent-noise network only; the structured dilated network has no skip and keeps its residual); B3 both.
- **Data and budget:** brick 44 part B's sets, splits, protocols and budget (30 × 50 steps, batch 16, 64 px), seeds 2026,
  2027 and 2028. B0 is part B's runs, reused. **MreB is primary.** **Guards:** FMD raw, Tribolium and the BioSR+ pits.
  Reported: the nucleoid set and CARE 2D. On a set whose training images all route to the structured network (Tribolium),
  B2's runs are B0's and B3's are B1's (the U-Net option can't reach them): each training log's routing line is checked,
  and one such run per set is retrained to confirm it is bit-identical.
- **Selection, validation only:** each set's validation split (the trainer's held-out images per seed; FMD's validation
  plan), three-seed means. The chosen arm has the highest MreB mean among the arms that lose no more than 0.10 dB to B0 on
  any guard. If B0 is chosen, nothing changes and the test splits are not used.
- **Test bar** (once, the chosen arm against B0, three-seed means on the test splits):
  1. MreB PSNR ≥ B0 + 0.10 dB (part B: DORA's seed sd on MreB 0.087 dB, so the three-seed mean is good to about ±0.05);
  2. MreB fidelity (brick 32's `fidelity`, three-seed means): spots real (precision) at least B0's; spots found (recall)
     at least B0's − 2.0 points; slope within ±0.05 of B0's; ratio error at most B0's + 0.5 points (row 47's "offset" read
     as the ratio error, which `fidelity` reports);
  3. Guards: FMD raw, Tribolium and the BioSR+ pits each at least B0 − 0.10 dB.
  All three hold: the arm becomes `train --mode n2v`'s default (the app's training follows through `Pipeline`).
  Otherwise nothing changes, and the numbers are recorded.
- **Q28 readout (reported, not a gate):** the chosen arm's MreB three-seed mean against CAREamics N2V2's part B mean
  (27.004 dB), with part B's interval (the wider of the two-level bootstrap and the seed-level t) and its 0.3 dB reading;
  and each arm's untrained network on MreB (seed 2026), as row 47 asks.
- **Gate 47:** the recorded selection follows the rule from its block; the test verdict follows bars 1–3 from their
  blocks; `train --mode n2v`'s default follows the verdict; with the data and runs the blocks reproduce.

### Brick 48 pre-registration: EMA weights (quality pass)

Written 2026-11-30, before any of its code exists or anything below is run. The owner fixed on the same day, before this was
committed: two arms (EMA on the shipped default, and on brick 47's B2), both decays, the fidelity bounds inside the
validation selection, the slope bound's new form, bias-corrected averaging with the saved weights judged as averaged, and
MreB as the primary set with the seed spread reported, not gated. **Disclosed:** arm E2
exists because B2 (brick 47) gained on every PSNR number but failed the recall bound on MreB's *test* images; it is
designed with that test result in view, so its selection runs on validation alone, with the same bounds the test applies.
Row 48's warmup (β_t = min(β, (1 + t)/(10 + t))) is replaced by bias correction, which has no extra setting and leaves no
trace of the random start (a dated note on row 48 records it).

**The averaging (code).** After every optimizer step t = 1, 2, …: ema_t = d · ema_{t−1} + (1 − d) · w_t, ema_0 = 0. The
weights evaluated and saved are ŵ_t = ema_t / (1 − d^t), computed only at an epoch's evaluation or at saving; a network of
constant weights w gives ŵ_t = w (to rounding) at every t. It is a training option; the arms use it in `train --mode n2v`,
on both routed networks. Validation, the best epoch, the plateau decay and patience (the dilated structured network) and
the last epoch (the U-Net, rule C) are all judged on ŵ, the weights that are saved. Training without the option is bit for
bit what it is today; with it, a seed still gives the same weights. Adapt to sample (the app's few-step `OnlineAdapter`)
doesn't average, adopted or not.

**Arms** (brick 44 part B's sets, splits, protocols, budget 30 × 50 steps, batch 16, 64 px, seeds 2026–2028):
- E0: the routed default as shipped (brick 47's B0: part B's runs, reused).
- E1(d): E0 with averaging, d ∈ {0.99, 0.995} (time constants 100 and 200 steps of the 1,500).
- E2(d): brick 47's B2 (N2V2's U-Net on the independent-noise network) with averaging, same two d. On a set whose training
  images all route to the structured network (Tribolium, CARE 2D), E2(d) is E1(d): each training log's routing line is
  checked, and one such run per set is retrained to confirm it is bit-identical.

**Selection, validation only** (each run's held-out training images; FMD's validation plan; three-seed means). An arm is
eligible if, against E0:
1. guards: FMD raw, Tribolium and the BioSR+ pits each at least E0 − 0.10 dB;
2. MreB fidelity on its validation images (`fidelity --split validation`, three-seed means of the printed values): spots
   real at least E0's; spots found at least E0's − 2.0 points; slope with |s − 1| ≤ |s_E0 − 1| + 0.05; ratio error at
   most E0's + 0.5 points.
The chosen arm has the highest MreB mean PSNR among the eligible arms and E0 (a tie goes to E0). If E0 is chosen, nothing
changes and the test splits are not used.

**Test bar** (once, the chosen arm against E0, three-seed means on the test splits; the same bar whichever arm, E1 or E2,
validation chose):
1. MreB PSNR ≥ E0 + 0.10 dB;
2. MreB fidelity: the four bounds above, on the test images;
3. guards: FMD raw, Tribolium and the BioSR+ pits each at least E0 − 0.10 dB.
All three hold: the chosen arm becomes `train --mode n2v`'s default (averaging with its d; for an E2 arm, N2V2's U-Net too;
`info --default-n2v-pieces` reports both). Otherwise nothing changes and the numbers are recorded.

**Reported, not gates:** each arm's seed spread (the standard deviation of the three seeds' means, per set, validation and
test), row 48's original aim; and, if the test runs, the chosen arm's MreB reading against CAREamics' N2V2 (part B's runs,
part B's interval and 0.3 dB reading).

**Gate 48:** the averaging's identities (constant weights; d = 0 is the last step's weights; off is today's training bit
for bit; one seed, one result); the best epoch judged on the saved weights; the recorded selection, bars and verdict follow
the rules from their blocks; the defaults follow the verdict; with the data and runs the blocks reproduce.

### Bricks 49–50 pre-registration: NAFNet blocks in the U-Net

Written 2026-11-30, before any of their code exists or anything below is run. The owner fixed on the same day, before this
was committed: one block per level, small sliding windows for the channel attention, two arms (N1 and N2), budgets
matched on measured CPU training time, and FiLM left to its own pass. **Disclosed:** arm N2 exists because brick 47's B2
gained 0.56 dB on MreB's test images and 19 points of spot precision but missed the recall bound; its selection, like
brick 48's, applies MreB's fidelity bounds on validation before any test. Brick 48 wasn't adopted, so the baseline is
still the routed default as shipped.

**Brick 49 (build): NAFNet-style blocks** (Chen et al. 2022, "Simple Baselines for Image Restoration").
- **One block per U-Net level**, encoder, bottleneck and decoder, in place of each level's two 3 × 3 convolutions; pooling,
  upsampling, the skips and the final 1-channel convolution stay. A block, on c channels:
  x → LayerNorm → 1 × 1 (c → 2c) → 3 × 3 depthwise → SimpleGate (2c → c: the two halves multiplied) → local channel
  attention → 1 × 1 (c → c) → y = x + β ⊙ (·); then y → LayerNorm → 1 × 1 (c → 2c) → SimpleGate → 1 × 1 (c → c) →
  y + γ ⊙ (·). β and γ are per-channel and start at 0, so an untrained block is the identity. No ReLU (the gate is the
  nonlinearity). Where a level's input has another channel count (the first level, a decoder's stacked input), a 1 × 1
  convolution maps it to c first.
- **LayerNorm** normalizes each pixel over its channels (NAFNet's LayerNorm2d), never over space, so it is pointwise and
  can't break tiling.
- **Local channel attention.** NAFNet pools each channel over the whole image, which would make every output pixel depend
  on the whole frame. Here the pool is a box mean over a small fixed window around each pixel, the same in training and at
  inference (no train/test mismatch, unlike TLC's switch): a = W · box(x) + b, out = x ⊙ a, the box normalized by the
  pixels of the window inside the plane. Windows: 15 × 15 at level 0, 7 × 7 at level 1, 5 × 5 at level 2 (radii 7, 3, 2
  level pixels: 7, 6 and 8 full-resolution pixels). With five blocks at depth 2 the attention adds 7 + 6 + 8 + 6 + 7 = 34
  pixels to the receptive radius; the depthwise convolutions add 1 + 2 + 4 + 2 + 1 = 10. `ReceptiveRadius` gives the
  exact bound, so `TiledInference`'s margin follows it.
- **The box mean is computed separably, each pixel's window summed directly (2w additions per pixel, in a fixed order),
  not as a running sum**: a running sum's rounding depends on where the row starts, so a tile and the whole frame would
  differ in the last bits; a direct window sum depends only on the window, so tiles stay bit-identical.
- **Kernels:** 1 × 1 pointwise, 3 × 3 depthwise, LayerNorm, SimpleGate, the box mean, the per-channel scales; each with
  finite-difference gradients, the box mean also against a direct 2-D reference loop (to float rounding: the loop adds in
  another order). Pointwise and depthwise get
  register-blocked versions bit-identical to their reference kernels (rule 4).
- `NetConfig.Blocks` (`Conv`, the default, or `Naf`), U-Net only; N2V2's options (no residual, no top skip) apply to it as
  to the convolution U-Net. Without the top skip, decoder level 0's input is the upsampled level-1 features alone (2c
  channels, where N1's stacked input has 3c), so its 1 × 1 map is narrower: that is N2V2's design, not matched. Weights
  format 7, written only for NAF networks; formats 1–6 unchanged.
- **Per-network step budget:** routed training trains both networks with one `--steps`; matching CPU time for the NAF
  U-Net alone needs a separate count for the independent-noise network (`--steps-independent`), so the structured dilated
  network keeps 30 × 50 exactly (bit-identical to N0's). The learning-rate schedule has no step horizon to rescale: it
  decays on validation plateaus, checked once per epoch, and every arm keeps 30 epochs, so each gets the same checks.
- **Gate 49:** finite differences for every new kernel and for whole NAF U-Nets (unaligned too, both N2V2 options); blocked
  = reference bit for bit; the box mean equals the 2-D reference to 1e-5 (relative); tiled = whole frame bit for bit on ragged tiles, including
  tiles at the minimum margin; `ReceptiveRadius` is an upper bound (a pixel just outside it never changes the output, at
  every alignment); an untrained NAF network is the identity at every block; format 7 round-trips;
  the default network and its training unchanged bit for bit.

**Brick 50 (quality pass): NAF blocks against the routed default.**
- **Arms:** N0 the routed default as shipped (part B's runs, reused); N1 NAF blocks in the independent-noise U-Net; N2 NAF
  blocks with N2V2's changes (no residual, no top skip). The structured dilated network is unchanged in every arm, so on
  Tribolium and CARE 2D N1 and N2 are N0 (checked as in bricks 47–48).
- **Budget: equal measured CPU training time.** Before any run: on the run machine, the median wall-clock time of one
  training step (synthetic 64 × 64 patches, batch 16, after a warm-up; 5 repetitions) for the default U-Net and for each
  NAF arm's U-Net; the NAF arm's independent-noise network then trains 30 epochs × round(50 × t_U / t_arm) steps, the
  structured network 30 × 50. The timings and step counts are recorded in a block before the runs, and each arm's step
  count and inference time per 512² frame are reported beside its scores.
- **Data, seeds, selection, bars:** as brick 48. Part B's sets and splits, seeds 2026–2028; selection on validation only:
  eligible if FMD raw, Tribolium and the BioSR+ pits are each at least N0 − 0.10 dB and MreB's validation fidelity holds
  (spots real ≥ N0's, spots found ≥ N0's − 2.0 points, |s − 1| ≤ |s_N0 − 1| + 0.05, ratio error ≤ N0's + 0.5 points); the
  chosen arm has the highest MreB mean among the eligible arms and N0 (a tie goes to N0); if N0, nothing changes and the
  test splits are not used. Test once, the chosen arm against N0: MreB ≥ N0 + 0.10 dB, the four fidelity bounds, the three
  guards; all hold, and the arm becomes `train --mode n2v`'s default (`info --default-n2v-pieces` reports the blocks).
  Seed spread reported, not gated.
- **FiLM is not part of this pass.** Row 50's re-test of noise conditioning (as the fix for brick 44's harm on cleaner
  inputs) is its own pass, on part A's protocol, after Q3b: both of DORA's noise estimates are biased (Q3b), and FiLM would
  inherit that bias.
- **Gate 50:** the recorded budget block, selection, bars and verdict follow their rules from their blocks; the default
  follows the verdict; with the data and runs the blocks reproduce.

### Bricks 51–52 pre-registration: spots at matched precision, and B2 re-checked blind on the BioSR+ pits

Written 2026-12-01, before any of its code exists and before anything below is computed. No precision–recall sweep and
no shifted control has been run for any model, and nobody has measured spot fidelity on the BioSR+ pits' test split.
The owner locked the adoption rule, the bars and the numbering on the same day, before this was committed.

**Disclosed.** The owner proposed this pass on 2026-12-01, after three candidates in a row gained PSNR and 12–19 points
of spot precision on MreB but lost 2.9–4.4 points of fixed-threshold recall against a −2.0 bound:

- brick 47's B2 on test;
- brick 50's N1 and N2 on validation;
- brick 48's E2 (B2 with EMA) the same way.

The proposal: fixed-threshold recall rewards residual noise. The recorded fidelity blocks support it. On MreB's
validation images, the unprocessed noisy input finds 52.4–54.3% of the reference's spots at 7.3–10.4% precision. That is
more than B0 finds (40.9–42.6%, at 43.7–47.2% precision).

Because the measure is being changed after those failures:

- only B2 is re-examined; B1, B3, E1, E2, N1 and N2 stay closed;
- the diagnostic is read on validation;
- the confirmation is on a test split whose spot fidelity hasn't been measured.

From brick 47's recorded test numbers, B2's F1 at today's threshold is already higher than B0's (about 0.50 against
0.45). So step 1 below is expected to pass on MreB. The blind pits step is the one that decides.

**Brick 51 (build): spot curves and a chance control** (`Fidelity.cs`, CLI `fidelity --sweep`).

- **Detection.** The reference's spots are detected as today: strict 5 × 5 local maxima of a difference of Gaussians
  (σ = 1 minus σ = 2), above t(5), where t(k) = the median of the reference's response + k × 1.4826 × its median absolute
  deviation. The output, matched to the reference by least squares as today, is detected above t(k) for k = 2.0, 2.5,
  …, 10.0 (17 thresholds; the reference's spots never change). k = 5 is today's operating point and gives today's counts
  exactly. `fidelity` without `--sweep` prints byte for byte as before, so gate 32's 18 blocks are unchanged.
- **Pairing and pooling.** Pairing is today's rule: greedy, strongest output spot first, nearest unpaired reference spot
  within 2 px. Counts are summed over images, as today.
- **Chance control.** The output's spots at each k are moved by a toroidal shift, (x, y) → ((x + dx) mod W,
  (y + dy) mod H), so no spot falls off the border. They are then paired with the reference's spots by the same rule.
  - The three shifts, fixed here: (dx, dy) = (0, ⌊H/2⌋), (⌊W/2⌋, 0) and (⌊W/2⌋, ⌊H/2⌋).
  - An image's chance pair count is the mean of its three counts.
  - Chance recall = Σ chance pairs / Σ reference spots; chance precision = Σ chance pairs / Σ output spots.
- **What the sweep reports at each k:** recall R = Σ pairs / Σ reference spots; precision P = Σ pairs / Σ output spots;
  F1 = 2PR / (P + R); chance recall; chance precision; and **net recall = R − chance recall**. Net recall is the plain
  difference, not (R − chance) / (1 − chance).
- **Two summary measures, fixed here:**
  - **M1, F1 at the operating point:** F1 at k = 5, from raw counts with no chance correction.
  - **M2, net recall at matched precision.** The target precision P\* is B0's precision at k = 5, on the same images
    and seed, so B0's own M2 is its net recall at k = 5. For another method:
    - Look for P\* between two neighbouring sweep points k_i < k_(i+1) whose precisions bracket it, with equality
      counting as bracketing. Net recall at P\* is interpolated linearly against precision between those two points:
      nr = nr_i + (P\* − P_i) × (nr_(i+1) − nr_i) / (P_(i+1) − P_i).
    - If the two points have equal precision, the value at k_(i+1) is used.
    - If precision crosses P\* more than once (it need not rise monotonically with k), the crossing with the highest k
      is used. That is the conservative one, because recall never rises with k.
    - If the method's precision is above P\* at every k, it is cleaner at every threshold: M2 is its net recall at
      k = 2.0, which counts against it.
    - If its precision is below P\* at every k, even at k = 10.0, it doesn't reach B0's precision at any threshold, and
      **M2 fails**.
- **Gate 51,** unit tests on synthetic ground truth:
  - k = 5 equals `Fidelity.Measure` bit for bit;
  - recall never rises with k;
  - each shift keeps every spot, at the coordinates the formula gives;
  - a perfect output's chance rate matches what its spot density predicts;
  - pure random detections have net recall near 0;
  - the interpolation, the equal-precision rule, the highest-k crossing and both edge cases behave as written;
  - the CLI's default output is unchanged.

**Brick 52 (quality pass): B2 re-checked.** Arms: B0 (part B's runs) and B2 (brick 47's runs, `--n2v2-unet`), seeds
2026–2028. Nothing is trained. Within each seed, counts are pooled over images; the bars compare three-seed means.

- **Step 1, the MreB validation diagnostic.** It uses each run's held-out MreB images, as brick 48's
  `fidelity --split validation` does. **B2 passes if both hold:**
  - mean M1(B2) ≥ mean M1(B0), with no tolerance;
  - mean M2(B2) ≥ mean M2(B0) − 2.0 points (brick 47's recall tolerance, now at matched precision and net of chance),
    and no seed's M2 fails.

  If B2 fails, the pass stops there. B2 stays not adopted, and the pits' spot fidelity stays unmeasured for a later
  candidate.
- **Step 2, only if step 1 passes: blind confirmation on the BioSR+ pits' test split.** These are 576 images, the same
  for each seed, computed once. **Bars:**
  - mean M1(B2) ≥ mean M1(B0);
  - mean M2(B2) ≥ mean M2(B0) − 2.0 points, and no seed's M2 fails;
  - precision at k = 5 ≥ B0's (brick 47's spots-real bound).

  The pits' slope and ratio error are reported beside M1 and M2, not bars, so any intensity drift on punctate
  structures shows.
- **Reported only, not gated:**
  - the full curves;
  - fixed-threshold recall at k = 5 (brick 47's old bar) on both sets;
  - B0 and B2 on MreB's test split, which brick 47 has already seen;
  - CAREamics N2V2 from part B's saved outputs: seed 2026 only (seeds 2027 and 2028 weren't kept), on MreB's 5 test
    images, and on the pits' test split at step 2. CAREamics isn't re-run.
- **Adoption: direct (owner, 2026-12-01).** If steps 1 and 2 pass, B2 becomes `train --mode n2v`'s default
  (`Recipes.DefaultN2vUNet = "n2v2"`; `info --default-n2v-pieces` then starts `unet=n2v2`). The rest of B2's case is
  brick 47's recorded test, which stands as measured:
  - MreB +0.56 dB (bar +0.10);
  - guards: FMD +0.53, Tribolium 0.00, pits +0.18 (each at least −0.10);
  - spots real 65.1% against 46.0% (at least B0's);
  - ratio error 7.2% against 6.8% (at most B0's + 0.5);
  - slope 1.01 against 0.91. This passes the wording in force since brick 48 (|s − 1| ≤ |s_B0 − 1| + 0.05); it failed
    brick 47's original wording.

  For this decision only, M1 and M2 replace fixed-threshold recall as the spot bar. A separate adoption brick would need
  another unseen spot set, and none would remain.
- **If B2 is adopted, the checks on the default move with it:**
  - **Gate 52 becomes the authority on the shipped `unet=` default.**
  - Gate 47 stays scoped to brick 47's recorded verdict and blocks. It accepts `unet=n2v2` exactly when brick 52's
    recorded verdict is adopted, and its planted bug on `DefaultN2vUNet` is re-pointed.
  - Gate 46's check that the default routed U-Net is weights format 2 follows the shipped default instead (format 6
    under B2).
  - The residual U-Net stays reachable by name (`train --unet residual`), and the experiment scripts of bricks 37–50
    name it, so their runs still reproduce.

  If B2 isn't adopted, none of this changes.
- **Gate 52:**
  - every M1, M2, mean, bar and the verdict are recomputed from the recorded blocks;
  - if step 1 failed, no pits spot block exists;
  - the default follows the verdict;
  - with the data and the runs, the blocks reproduce.

### Brick 53 spec: pilot I/O (the Methods paragraph and the watch folder)

Agreed 2026-12-02, before any of its code exists. The owner chose Option 2 (pilot features) after brick 52 and locked
the shape and the four calls below, plus five edge cases, the same day. A build brick: nothing is measured, so there are
no bars; the gate checks the behaviour written here. One brick in two parts, each its own green commit; gate 53 covers
both.

**Locked calls.**

- **One brick.** It has two parts. Planned rows 53 and later move down by one.
- **The poll.** By default the watch folder polls every 2 s, and a file is ready after two consecutive unchanged polls.
  The interval is a flag (`--poll-ms`, default 2000), so the gate's slow-writer tests run at 50–100 ms.
- **A separate output folder.** `--out` is required. A `--out` equal to `--in`, or inside it, is refused.
- **CLI only.** The watch folder is CLI only in this brick. The app gets part 1 through the shared report code, and gets
  no new UI.

**Part 1: the Methods paragraph.**

- **Where.** The existing report (`denoise --report`; the app writes the same report) gains a "Methods" section. It holds
  one paragraph of plain prose in an unstyled block: no markup inside, no line breaks, no bold splitting a sentence. It
  is meant to be pasted into a paper or a lab notebook.
- **Code.**
  - `MethodsText.Compose(MethodsFacts)`: a pure function, using the invariant culture.
  - `MethodsFacts.From(DenoiseReportData)`: plumbing only. The report data gains the routing plan the run already
    computed (planes sampled, planes flagged); it gains no new measurement.
- **What it states, and only from these recorded fields:**
  - **The build:** `Pipeline.Version`, which carries the git commit.
  - **The mode:** single-frame, 3 input frames, or skip-centre. It comes from the configuration of the network that
    denoised.
  - **Each network given:** its architecture from its configuration (for the U-Net: "without a global residual or top
    skip" when it is N2V2's), its content hash, and which network denoised.
  - **Training:**
    - the training record is quoted verbatim: the part of the provenance that `Pipeline.TrainingRecord` writes, from
      "trained by DORA" to the data fingerprint and image count;
    - so is a routed-training clause ("routed (Q20): …", which names structured blind spots and their footprint) when
      the provenance has one;
    - the free-text description before them is never quoted, because it can hold paths and names;
    - a model without a training record (the bundled format-1 model) gets "its training settings are not recorded in
      the model file". Nothing is inferred.
  - **Routing (edge case 1),** which never implies a noise check that didn't run:
    - **One network given:** no noise check routed the planes. The paragraph says so ("every plane was denoised by the
      same network; no routing"). This covers supervised models and explicit single-network weights.
    - **Two networks, one image or plane:** "DORA's noise check judged the noise [independent between pixels |
      correlated between neighbouring pixels], so the [X] network denoised it". Never "1 of 1".
    - **Two networks, a stack:** "DORA's noise check sampled k of the n planes and judged f of them correlated, so
      every plane was denoised by the [X] network", following the stack-level decision the run made.
  - **Tiling:**
    - the tile core (128 px by default);
    - the margin of the network that denoised: its receptive radius, rounded up to the U-Net's alignment, and clipped at
      the image edge;
    - "which gives exactly the result of whole-image inference";
    - variance stabilization, when it was used.
  - **The data:** the number of planes and the axes as DORA used them; the input's and the output's SHA-256 (full).
    File names only, never paths.
- **Never in it:** dates, wall time, memory, paths, accuracy or quality claims, and external citations ("et al.", URLs,
  DOIs).
- **Unit tests** (`Brick=53-pilot-io`):
  - golden strings for fixed fact sets: the bundled single model; routed single-frame N2V2 with structured blind spots,
    for a stack and for a single image; a 3-frame residual U-Net; a supervised model alone;
  - the same text under the invariant, de-DE and ja-JP cultures;
  - two calls give the same text;
  - no newline, `<`, `http`, `doi` or `et al.`;
  - toggling one fact changes only its own phrase;
  - the report holds the HTML-encoded paragraph, and decoding it gives `Compose`'s text.

**Part 2: the watch folder.**

- **Command:** `dora-bio watch --in DIR --out DIR --weights W [--weights-correlated W2] [--report] [--poll-ms N]
  [--once]`.
- **Core:**
  - `WatchFolder` holds the loop;
  - a pure `IngestTracker` takes snapshots in and gives ready files out, so the tests never sleep;
  - every file goes through `Pipeline.Denoise` (one entry point), with the models loaded once.
- **Ingest:**
  - **Candidates:** `.tif`, `.tiff`, `.png` and `.mrc` files directly in `--in`, matched case-insensitively (edge
    case 2: acquisition software often writes `.TIF`).
  - **Ignored:** names that start with `.` or `~`, and the suffixes `.tmp`, `.part`, `.partial`, `.crdownload`,
    `.download`, `.filepart`, `.swp`, `~` and DORA's own `.dora-partial`, also case-insensitively.
  - **Ready:**
    - two consecutive polls see the same size and last-write time;
    - the size is above 0;
    - the file opens with `FileAccess.Read, FileShare.Read` (edge case 4). On Windows that open fails while the
      acquisition software still holds the file for writing, so the file waits. On Linux and macOS locks are advisory,
      so the two-poll rule covers active writers.
  - **Decode failures:** a file that fails to decode is logged and retried only after its size or last-write time
    changes.
- **Output:**
  - **The temporary file:** `<out>/.<stem>_denoised.tif.dora-partial`, in the output folder itself so the rename stays
    on one volume. It is flushed to disk, then renamed to `<out>/<stem>_denoised.tif` (`rename(2)` on Linux and macOS,
    `MoveFileEx` on Windows). The report goes the same way, after the TIFF.
  - **Never overwrites:** an existing final name is skipped with a notice, so a restart resumes where it stopped.
  - **Inputs:** never moved or changed.
- **The folders (edge case 3).** Both paths are made canonical (`Path.GetFullPath`, trailing separators trimmed), and
  `--out` is refused if it equals `--in` or starts with `--in` plus a directory separator. So `/data/in_denoised` is
  accepted next to `/data/in`, and `/data/in/out` is refused. The comparison ignores case on Windows and macOS.
- **Leftovers (edge case 4).**
  - At start, any `.dora-partial` file in `--out` is deleted. It is the remains of a killed run, never a finished
    output.
  - A temporary file that already exists is overwritten, never renamed into place.
  - Ctrl+C cancels within a tile and deletes the current temporary file.
- **Unit tests:**
  - a growing file is never ready, and one stable over two polls is;
  - a change of last-write time alone resets the wait;
  - suffixes and extensions are matched in any case;
  - a `.part` file renamed to `.tif` then needs two stable polls;
  - the prefix check accepts `in_denoised` and refuses `in/out`, `in/` and `in` itself;
  - a write that fails midway leaves neither the final file nor the temporary one;
  - a leftover `.dora-partial` is removed at start and never treated as done;
  - a reader thread polling `--out` never sees a final name before it is a complete TIFF;
  - a restart skips finished files.
- **Gate 53:**
  - **Part 1:**
    - `denoise --report` runs twice on the bundled sample: the Methods paragraphs are identical while the reports
      differ (their timestamps);
    - the paragraph holds `sha256sum` of the input and of the output, the model hash `info` prints, the plane count and
      the tile core and margin;
    - gate 42's app test checks that the app's report carries the same paragraph as the CLI's for the same input.
  - **Part 2:**
    - `watch` runs in the background at `--poll-ms 50`;
    - one writer copies a stack in chunks under a `.part` name and renames it;
    - another writes a `.TIF` in chunks, pausing for less than the poll;
    - a reader checks that every output it ever sees is a complete TIFF with the right page count;
    - the outputs equal `dora-bio denoise`'s on the same files byte for byte;
    - `--once` processes what is there and exits;
    - the misuses (no `--out`; `--out` inside `--in`) exit 2.
  - **Planted bugs:** numbers in the current culture; the routing count dropped; the model hashes swapped; the margin
    left unrounded; the temporary file renamed before it is flushed and closed; the prefix check without the separator;
    extensions matched case-sensitively.
- **A stated limit.** Network shares (SMB, NFS) can report size and last-write time late, and a writer that pauses for
  longer than two polls can be read too early. `--poll-ms` lengthens the settle time; the docs say so.

### Q3b pre-registration: the posterior blend with a noise estimate that sees correlation (row 54)

Written 2026-12-02, before any of its code exists or anything below is run. The owner locked calls 1–5 and the numbering
the same day, before this was committed. Nothing about N3 or N4 has been measured: the only numbers below are Q3's
post-hoc readout (validation only, RESULTS.md) and arithmetic on it.

**Why.** Q3 (row 45) showed the blend's form works: on the cleaner frames it lifted every path above the input and its
own output (A2 at avg16: 35.81 → 40.40 dB, input 39.70). It failed bar 2 at raw (−2.36 to −3.22 dB) because σ²_n was
wrong. Wherever the local residual power r² exceeds σ²_n, the weight is 1 − σ²_n / r², so the blend inherits σ²_n's
bias directly. Q3's post-hoc readout measured that bias against FMD's truth:
- Immerkær (N2) reads 0.43–0.59 of the measured variance on confocal, 0.73–0.79 on two-photon up to avg8 (1.10–1.32 at
  avg16, where the measured variance holds more than noise), and 0.08–0.18 on widefield;
- NoiseCalibration (N1) reads 0.70–0.87 at raw and overestimates by 1.7–4.9× on the structured-routed images at
  avg4–avg16.

**What the readout points to (stated before anything is computed).** Immerkær's mask is the outer product of
a = [1 −2 1] with itself. Its response to white noise has variance 36 σ², and `Metrics.EstimateNoiseSigma` reads σ from
its mean absolute value with the Gaussian factor √(π/2). For noise whose correlation is separable,
R(dx, dy) = ρx(dx) ρy(dy), the response's variance becomes σ² · g_x · g_y, where for each axis

  g = Σ_ij a_i a_j ρ(|i − j|) = 6 − 8 ρ₁ + 2 ρ₂.

So Immerkær reads σ² · g_x g_y / 36:
- **Widefield** (ρ₁ ≈ 0.6, ρ₂ ≈ 0.2 in FMD's truth): 1.6² / 36 ≈ 0.07, against the 0.08 measured.
- **Confocal** (ρ₁ ≈ 0.2): ≈ 0.54, against 0.43–0.59 measured.

The noise check already estimates ρ₁ (Right1, Down1) and ρ₂ (Right2, Down2) from the noisy image alone. Its 16 px tiles
bias both low, ρ₂ most (about half the truth at two pixels on widefield, `NoiseDiagnostics`' remarks), but ρ₂'s
coefficient is a quarter of ρ₁'s. This is a hypothesis for the guard below to test, not a result.

**Candidates** (σ²_n only; everything else is Q3's chosen blend, unchanged).
- **N3, correlation-aware Immerkær:**
  - σ²_N3 = σ²_N2 / α, where α = g_x · g_y / 36 is the fraction of the variance Immerkær sees;
  - g = 6 − 8 ρ̂₁ + 2 ρ̂₂ per axis, with (ρ̂₁, ρ̂₂) = (Right1, Right2) for x and (Down1, Down2) for y, from
    `NoiseDiagnostics` on the same normalized frame Immerkær reads (correlations don't depend on the units);
  - each g is clamped at 0 first, so two negative gains can't multiply into a spurious positive α;
  - then **α is floored at 0.05 (owner, call 1): the correction multiplies the variance by at most 20×, the noise SD by
    at most √20 ≈ 4.47×.** There is no ceiling: α above 1 (negative ρ̂₁) lowers the estimate, as it should for
    anti-correlated noise, which Immerkær overestimates. Arithmetic, before anything is measured:
    - with the noise check's own published estimates on FMD widefield (ρ̂₁ ≈ 0.57, ρ̂₂ ≈ 0.10), α ≈ 0.075 (a 13.4×
      boost), unclipped, 1.5× above the floor. Applied to Q3's readout in the guard's cells (N2 reads 0.080 at raw and
      0.086 at avg2), N3 should read 1.07–1.15 of the measured variance on widefield (1.03–1.07 in σ). On confocal
      (ρ̂₁ ≈ 0.2, ρ̂₂ 0–0.05, α ≈ 0.54–0.56; N2 reads 0.589 and 0.561) it should read 1.00–1.09 (1.00–1.04 in σ);
    - where the formula is ill-conditioned, the floor engages. With ρ₁ = 0.75 on both axes (AR(1), so ρ₂ = 0.56) and ρ̂₂
      read at half, α would be 0.009 (a 114× boost) where the truth needs 28×; floored, it reads 0.70 of the truth in
      variance (0.84 in σ);
    - one-axis correlation like Tribolium's (rows 0.75) gives α ≈ 0.09, unclipped;
  - for ρ̂ = 0, α = 1 and N3 = N2 exactly;
  - a frame the noise check can't judge (too few tiles; FMD's 512 × 512 frames always have enough) keeps N2 (α = 1);
  - one value per frame, as N2.
- **N4, signal-dependent, level from N3:** N1's shape (gain · ŷ_orig + intercept, per pixel), rescaled so its mean over
  the frame equals σ²_N3. It keeps N1's dependence on brightness (Poisson noise is larger where the signal is), and
  takes its level from N3. A frame N1 can't calibrate is excluded from N4's selection, as in Q3.
- **The blend, fixed at Q3's validation choice (owner, call 2):** k = 9, one 3 × 3 edge-aware smoothing pass, the same w,
  and the same whole-frame placement after tiled inference. Only σ²_n changes, so a difference is the estimator's. Two
  arms, N3 and N4.

**Paths.** Part A's A1 (bundled) and A3 (Adapt to sample) are unchanged. A2 and A4 are retrained with today's shipped
default (routed Noise2Void, N2V2's U-Net since brick 52, otherwise part A's settings and seed) as A2′ and A4′.
Brick 44's A2/A4 models are the default of their day, and an adoption has to be about what ships (owner, call 3).
A2′'s and A4′'s unblended scores are computed on validation with the guard's readout, and on test_mix in the single test
run, and both are reported against part A's rule, so the new baseline is visible.

**Guard, validation only, before any blend runs** (FMD's validation plan, seed 2026, all five levels; `blend-eval
--noise-readout` extended to N3 and N4; test_mix untouched). The pins, so the gate has nothing to interpret:
- **What is compared.** Per frame, the estimate is a noise SD in the input's normalized units: σ̂ = √σ²_N3 for N3, and
  for N4 the square root of its per-pixel field's mean over the frame. The measured variance is a frame mean of
  squared errors, so a field is summarized by its mean, not its median (Q3's readout took N1's median; its rows are
  printed as recorded, for reference only). N4's frame mean equals σ²_N3 by construction, **so N3 and N4 have the same
  per-frame estimate and pass or fail the guard together**; their shapes differ only inside the blend, and the
  selection below decides between them. The measurement is σ_measured = √(mean over the frame of (x − t)²), x the
  input and t FMD's truth, both normalized by the input's own percentile map (`BlendBenchmark.NoiseReadout`, as in
  Q3's readout; it reads low by σ²/50 because the truth shares the input's captures: 2% at raw and 4% at avg2 in
  variance).
- **Band (owner, call 4), in noise SD.** At raw and avg2 only, every cell (level, modality, the network the noise check
  sends the frame to; a cell is any such group with at least one frame) has its **median over the cell's frames of
  σ̂ / σ_measured** within **[0.67, 1.5]**. The square root is monotone, so this is the same verdict as the median
  variance ratio within [0.4489, 2.25]: σ is the scale the bounds are written in. Raw and avg2 are the levels where the
  measured variance is closest to noise alone: per modality it falls to 0.54–0.63 of raw's at avg2 (0.49 predicted),
  and beyond that it holds ever more than noise (0.122 of raw at avg16 against 0.043 predicted; FMD's captures bleach,
  brick 43). Q3's N2 fails the band on widefield (0.28–0.29 in σ); N1 passes it at raw and avg2 (0.84–0.93), since its
  failure came at the clean levels, which the bars catch.
- **Monotonicity (owner, call 4), on aggregates, never frame by frame.** For each modality (confocal, two-photon,
  widefield; FMD's samples and channels pooled, every network), the **mean of σ̂ over that modality's validation frames**
  must fall strictly at every step: raw > avg2 > avg4 > avg8 > avg16. One number per (level, modality), 15 in all; the
  validation plan takes the same FOVs at every level, so each step compares the same fields. A single frame never
  fails the guard, but structure that inflates ρ̂ (and so σ̂) at the clean levels, in enough frames to lift the mean,
  does.
- If the guard fails, both arms are excluded and the pass stops there: not adopted, recorded with the readout, and no
  blend is measured. Q3's N1 and N2 rows are printed beside them for reference.

**Selection, validation only.** If the guard passes, the arm (N3 or N4) that passes the validation versions of bars 1
and 2 in the most (path, level) cells is chosen; ties go to the higher mean PSNR (Q3's rule). The warning's threshold
below is chosen at the same time, also on validation, and both are committed and pushed before the test.

**Test bars** (test_mix, 48 images per level, FMD's protocol, each path separately, once, with the chosen arm). These
are Q3's bars, unchanged (owner, call 5):
1. **Do no harm:** at every level, the mean is at least the untouched input − 0.1 dB, and at most 5 of 48 images are
   harmed by more than 0.5 dB.
2. **Little cost where it was fine:** at raw, blended ≥ unblended − 0.05 dB, on all 48 images and on each network's
   images separately; at every other level where the unblended path passed part A's rule, blended ≥ unblended − 0.10 dB.

**Reported, not gated.** Per network and modality, the brightness change as in part A, and each arm's σ̂ against the
measured σ on test_mix (after the verdict).

**Diagnostic (owner, call 5): the clean-input warning on the corrected scalar, reported only.** Whenever the guard
passes, brick 44's warning is rebuilt on N3's per-frame σ̂ in place of Immerkær's, and recorded in the test block beside
the blend's verdict, whether or not the blend passes its bars. N3 and N4 share the scalar, so this is one readout. It
shows whether the corrected scalar fixes brick 44's warning independently of the per-pixel blend.
- **Its rule is brick 44's:** it fires when σ̂ < τ′, on the frame normalized by its own 0.1/99.9 percentiles. τ′ is
  the largest threshold at which it fires on at most 10% of the validation raw images, chosen with the selection,
  before the test.
- **On test_mix, after the verdict, per path** (A1, A2′, A3, A4′, unblended, since that is the harm the warning was
  built for; "harmed" means the path lowers an image's PSNR by more than 0.5 dB, at any level):
  - **recall:** the fraction of the path's harmed images it fires on (brick 44's bar was 80% for each failing path);
  - **precision:** the fraction of the images it fires on that the path harmed;
  - the counts behind both, and its firing rate on the raw images (brick 44's bar: at most 10%).
- **Nothing ships from it in this pass,** and its numbers never enter the verdict. Shipping a warning would need its
  own pre-registered pass.

**Adoption (as Q3: all four paths).** If bars 1 and 2 hold for A1, A2′, A3 and A4′:
- the blend becomes the default after Noise2Void inference (`denoise`, `watch`, the app's Denoise and Adapt to sample),
  and an option turns it off;
- the Software tag, the report and its Methods paragraph say so;
- the README's clean-input limitation is rewritten to the measured result.

Otherwise nothing ships, the limitation stays, and the numbers are recorded.

**Trust map (readout; ships on its own result).** Q3's criteria with the chosen arm:
- one global τ, chosen on validation (at most 10% of A1–A3's raw tiles flagged);
- on test, at least 80% of each failing path's harmed tiles flagged at avg4–avg16, and at most 10% of raw tiles.

**Not done here.** No variance head (a network that predicts its own uncertainty needs retraining: Q3c if this fails),
no new architecture, no temporal use. FiLM's re-test still waits for this pass's verdict (owner, 2026-11-30).

**Gate 54.**
- **Unit tests:**
  - with ρ̂ = 0, α = 1 and N3 = N2 bit for bit; end to end on a synthetic white-noise frame, N3 is within 5% of N2;
  - on synthetic separable Gaussian AR(1) noise of known ρ and σ (ρ ∈ {0.3, 0.6}, isotropic, and on one axis as
    Tribolium's): N2 / σ² is within 10% of the formula's g_x g_y / 36 at the true ρ (the model N3 rests on); N3 computed
    with the true (ρ₁, ρ₂) is within 10% of σ²; and N3 computed end to end with the noise check's own estimates is
    inside the guard's band (σ̂ / σ within [0.67, 1.5]) and closer to σ² than N2 in log ratio. That last bound is the
    band, not 10%, because the noise check's tiles bias ρ̂ low: by arithmetic, at ρ = 0.6 removing each 16 px tile's
    mean alone takes about a twentieth of the variance and puts N3 about 10% under σ², before the flattest-quarter
    selection adds its own bias;
  - the clamp (each g at 0) and the floor (α at 0.05) hold, and a frame the noise check can't judge keeps N2;
  - N3 and N4 are unit-invariant: a frame and a rescaled copy give the same normalized σ²;
  - N4's frame mean equals σ²_N3 to float rounding;
  - with the blend off, the output is today's, bit for bit.
- **The gate:**
  - the recorded guard is recomputed from the readout block: each raw and avg2 cell's median σ̂ / σ_measured against
    [0.67, 1.5], and the 15 per-modality means against strict decrease;
  - the selection, τ′, the bars and the verdict, each from its block;
  - the diagnostic's recall, precision and raw firing rate from its own counts, never entering the verdict;
  - the shipped default follows the verdict;
  - with the data and the runs, the blocks reproduce.

**Order of work.**
1. Commit this pre-registration.
2. Build N3/N4 and the A2′/A4′ training script (commit, push).
3. Run the guard readout. Stop if the guard fails.
4. Run validation selection and choose τ′. Commit and push before the test.
5. Run the test once.
6. Record the verdict, the diagnostic and the gate.

*Note, 2026-12-02 (owner, after the pre-registration, before anything ran):* the guard needs no model (N3 reads the input
frame alone, N4's frame mean is N3's, and the cells follow the noise check), so it runs first, before A2′ and A4′ are
trained: if it fails, they are never trained. Their unblended validation scores therefore come with the selection (step 4),
not with the guard's readout as written above. The guard is built as `blend-eval --noise-guard` (model-free), not as an
extension of Q3's `--noise-readout`, which needs the routed models; Q3's recorded N1 and N2 rows stay in RESULTS.md
(`q3-noise-readout`) for reference. Nothing else changes.

*Note, 2026-12-03 (owner, after the verdict):* Q3c, named above as the candidate if this pass failed, is parked in the
backlog (row Q3c) and not put on the path, and FiLM's re-test stays parked (Q13's row). The reasons are recorded there.

### Bricks 55–56 pre-registration: 2.5D context along Z

Written 2026-12-03, before any of their code exists, before any pixel of the Planaria archive is read and before
anything below is run. The owner locked the five calls the same day (the context axis stored in the network as weights
format 8; Planaria streamed with a pinned subset, beside Tribolium; the supervised arms; the bars; brick 40 cited for
time-lapses instead of re-run) and set three pins (both routed networks and the U-Net variant; what |ρ_z| measures and
what happens on a volume that violates it; end slices and single planes), before this was committed. To pin the subset
by name, only the archive's central directory was read (file names, sizes and CRC-32s, 4.1 MB by HTTP range request):
17,900 patches `small_crops/{noisy,gt}/1.tif` … `17900.tif` of 265,166 bytes each, and 45 volumes
`large_crops/{noisy,gt}/1000.tif` … `1044.tif`. Row 56's earlier "and the time-lapses" is replaced by call 5. 2.5D
means here what row 55 always said: each slice with its two neighbours as input channels, not 3D convolutions.

**Brick 55 (build): z context.**
- **The context axis is part of the network.** `NetConfig` gains a context axis: none (one plane), T or Z. **Weights
  format 8** is format 4's fields plus a u8 context axis (1 = T, 2 = Z) and is written for Z networks only. T networks
  keep format 4 (3-frame) and 5 (skip-centre), byte for byte, so every recorded content hash and result still reproduces,
  and a format 8 file whose byte says T or none is refused (written as format 4 or 5), as format 6 refuses both of its
  bytes at their defaults. Earlier formats load unchanged: single-plane formats (1, 2, 3, 6, 7) as 2D networks with no
  context axis, and formats 4 and 5 as T: their networks read neighbouring planes, so they can't default to one plane,
  and T is the only axis they could be trained along. A Z network is the dilated network or the residual U-Net, plain:
  FiLM conditioning, N2V2's options and NAF blocks with z context are refused in plain words.
- **Which planes are neighbours.** A Z model steps along Z with every other axis (C, T, S) held fixed: `TimeAxis`'s
  series and neighbour logic, generalized over the axis, so in a TZCYX hyperstack a slice's neighbour is the same channel
  and frame one slice away. **End slices are mirrored without repeating the edge**, as frames are today: z = 0 sees
  (z1, z0, z1) and z = N − 1 sees (zN−2, zN−1, zN−2); N = 2 gives (z1, z0, z1) and (z0, z1, z0). Edge replication is
  ruled out: it would put the target slice in a neighbour channel, where no blind spot hides it, and Noise2Void would
  learn the identity there. One rule for training, validation, tiled inference and streaming.
- **What a Z model refuses, and what it assumes.**
  - A single plane is refused ("this model takes each slice with its neighbours along Z; the image has one plane"). It
    is never fed the same noisy plane three times.
  - A stack with T but no Z, or with channels or fields of view only, is refused with the ways to say otherwise (the
    mirror of `ZStackMessage`: `--axes ZYX`, or Fiji's Stack to Hyperstack).
  - Unlabelled planes (I) are taken as Z, with a notice printed and written into the report (the mirror of
    `UnlabelledNotice`).
  - A T model on a stack with Z and no T is still refused (`ZStackMessage`), and a single-plane model still denoises any
    stack plane by plane.
  - The axis a run steps along is always the model's stored axis, never a guess from the stack.
- **Training: `train --frames 3 --along z`.** `--along t` stays `--frames 3`'s default, so every existing command does
  what it did.
  - **Noise2Void, routed (Q20's design), with z context in both networks.** Images whose noise the check calls
    correlated train the 3-slice dilated network, with diamond-2 structured blind spots in the centre slice only (the
    neighbour slices are never masked). Images with independent noise train the 3-slice **residual** U-Net (16/2, rule C):
    N2V2's U-Net is a single-plane network, and `--unet n2v2` with `--frames 3` stays refused (brick 52). A training
    image is routed by its centre slice, as a time-lapse frame is; denoising a stack takes one decision, by its majority
    (brick 41).
  - **Supervised:** noisy z − 1, z, z + 1 in, clean z out (`ImagePair.Context`, brick 39), with supervised training's
    defaults otherwise (the dilated network, `--condition none`).
  - **Refused in plain words:** Noise2Noise and skip-centre along Z (neighbouring slices are different planes of the
    specimen, not repeated captures of one plane), and `--frames 5`.
  - **Data:** a volume set's planes are regrouped by volume (a derived set's `group__zNN` names, a stack's Z series), and
    each training image is one slice with its two neighbours from its own volume. Validation holds out whole volumes:
    `DatasetSplit` shuffles group names with the seed, so a set's 2D and 2.5D plans hold out the same patches at a seed
    (checked).
  - **Intensities:** each context plane is normalized by its own percentiles (brick 39's per-frame rule), so a slice's
    brightness is never borrowed from its neighbour.
- **Tiled equals whole volume (row 55's gate).** Denoising a volume streams its slices with a one-slice halo: z − 1, z
  and z + 1 resident, slice z written once z + 1 is read, z − 2 collectable (weak references, as gate 28 checks frames),
  and peak memory flat in the number of slices. The output equals an in-memory whole-volume reference bit for bit, with
  ragged xy tiles, on volumes of 2, 3 and 7 slices and on a ZCYX hyperstack (each channel its own series). No neighbour
  channel ever holds the target slice.
- **Two z noise checks.**
  - **Reference-based ρ_z** (brick 56's guard; it needs ground truth). Per slice, `NoiseResidual`'s residual (the
    reference matched to the noisy slice by least squares, shot noise evened out). ρ_z is the largest |correlation|
    between r(x, y, z) and r(x + dx, y + dy, z + 1) over the 13 in-plane offsets with |dx| + |dy| ≤ 2 (diamond-2: what
    the structured blind spot hides in the centre slice; nothing in a neighbour slice is hidden), pooled over every slice
    pair of the volumes it is given, per region (background, interior, edges, all). **The guard reads the background
    region**, where a reference misaligned in z can't leave structure (NoiseResidual's own reasoning); the other regions
    are reported. It is an **input-noise validity check**, the axial counterpart of the in-plane noise check, not a
    metric of any output: if the noise one slice away correlates with the noise at the centre pixel, an unmasked
    neighbour slice hands the network the very noise the blind spot hides, and Noise2Void learns to keep it.
  - **Blind ρ̂_z** (no ground truth: what a user's volume gets). The noise check's method (16 px tiles, each slice's
    best-fit plane removed per tile, the flattest quarter of tiles kept, the median), with the pixel pair one slice
    apart at the same (x, y). `diagnose` on a volume prints it, the report shows it, and a Z model's training record
    carries the value measured on its training data.
  - **On synthetic volumes with known axial correlation** (AR(1) along z at ρ = 0, 0.1 and 0.3, with and without in-plane
    correlation of 0.75 along one axis): ρ_z within 0.02 of the truth; ρ̂_z within 0.05 at 0 and 0.1, and on the right
    side of 0.10 at 0 and 0.3.
- **A volume whose blind check reads |ρ̂_z| > 0.10.**
  - **Denoising with a Z model: flagged, not switched.** The CLI prints a plain-words warning, the report shows it and
    the Methods paragraph states the measured value; the output is still the chosen model's. A Z model file holds no
    per-slice network to fall back to, and swapping models silently would change an output nobody asked to change.
  - **Training with `--frames 3 --along z` asked for:** trains as asked, with the same warning printed and written into
    the training record, so the Methods paragraph quotes it.
  - **Training by default on a volume** (only if brick 56 adopts z context as a default): the default trains per slice
    instead and says so (a notice, and the training record). This is the axial counterpart of routing, and it fails
    towards today's behaviour: a false alarm costs the gain, never safety. Until brick 56's verdict, training on a
    volume without `--frames` trains per slice, as today.
- **The axis named wherever the model is described.** The Methods paragraph reads the axis from the network's stored
  configuration, not from the run ("with a 3-slice window along Z (each slice with its neighbours)"), and the Software
  tag and the report name it. The app keeps skipping multi-frame models when it loads one, now naming the axis the
  skipped model steps along (T or Z), so volumes in the app stay per slice; the CLI and the app go through `Pipeline`
  (rule 16).
- **Planaria's subset.** The archive (Zenodo 15615592, `Archive.zip`, 16,313,314,280 bytes, MD5 `943cf6fcd0cdcc274d95e671945aa37b`
  from the record) is streamed once through MD5 and SHA-256, and only the subset is kept, since the disk holds about 6 GB:
  `small_crops/noisy/N.tif` and `small_crops/gt/N.tif` for **N = 1–2000 (training) and N = 17651–17900 (test)**, the
  numbers read as integers (the names aren't zero-padded, so ordinal order would interleave them): the first 2,000 and
  the last 250, as Tribolium's 00001–02000 and 15251–15500. Each kept entry's CRC-32 must match the central directory, and the archive's
  MD5 the record's, or nothing is kept. The manifest gets the archive's SHA-256 (pinned from this first verified
  download, rule 12) and one SHA-256 per kept file, committed before any 2.5D model trains, and gate 55 checks the kept
  files against them. The 45 large volumes (11.6 GB compressed) aren't used: the record doesn't say whether the patches
  were cut from them, so a test on them could hold training voxels. The derived set `mdc25-planaria-2d` (planes
  `N__zNN`) is exported as Tribolium's was. **Each 16-slice patch is one group**, so its slices never straddle training,
  validation and test, in both sets.
- **Overlap audit (reported, not a gate).** MDC25 records no source volume for its patches, so two patches may be crops
  of one volume and share voxels (Tribolium's caveat since brick 38, accepted in call 2). Overlapping crops share
  bit-identical noisy voxels, so a test patch counts as overlapping a training-split patch when at least two 16-voxel
  runs along x of its noisy data (runs of one repeated value don't count) occur in that patch at the same relative offset
  (dx, dy, dz). Each set's counts are recorded before any arm trains. If any test patch overlaps, brick 56's bars are
  also read on the non-overlapping test patches (reported), and the supervised readout on that set says that the
  supervised networks were trained on references of voxels in the test.
- **Gate 55:** format 8 round-trips, its axis byte is checked, and formats 1–7 are read and written byte for byte as
  before; a Z network computes exactly what a T network with the same weights computes on the same three planes (the
  axis changes which planes, never the arithmetic), so brick 39's finite-difference checks carry over; the mirrored ends;
  every refusal above; tiled = whole volume and the streaming bounds; the 2D and 2.5D plans hold out the same patches;
  the z checks on the synthetic volumes; on a synthetic volume whose structure changes slowly along z, with independent
  noise, z-context Noise2Void beats per-slice Noise2Void (the axis is wired, as brick 39's still scene showed for T); from the CLI: `train --frames 3
  --along z` on a synthetic volume, `denoise`, a report and a Methods paragraph that name Z and the z check, the
  misuses exit 2; with the data: Planaria's kept files match their pins and the derived set has 32,000 / 4,000 planes.

**Brick 56 (quality pass): z context against per slice, on Tribolium and Planaria.**
- **Arms.** Three seeds (2026, 2027, 2028), brick 44 part B's budget (30 × 50 steps, batch 16, 64 px patches) for every
  arm.
  - **Z0:** today's routed Noise2Void default, per slice. On Tribolium, part B's runs: every Tribolium slice goes to the
    structured network, which bricks 46–52 didn't change, so they are today's default (retraining reproduces them bit
    for bit, so a missing one is retrained, and one is retrained to confirm it). On Planaria, trained here.
  - **Z1:** routed Noise2Void with z ± 1 (`--frames 3 --along z`).
  - **Z0r** (a control, only on a set where the noise check sends training slices to the independent-noise network):
    the per-slice routed default with `--unet residual`, so that Z1 against Z0r isolates z context from the U-Net
    variant (Z1's U-Net is the residual one). On a set whose training slices all go to the structured network, Z0r is Z0
    and Z1's U-Net never trains, which each training log's routing line confirms. On Tribolium every slice is expected
    there (all 4,000 test slices were called correlated, brick 38); Planaria's routing is whatever the check decides,
    recorded before any score is read.
  - **S0:** supervised training's default, per slice. **S1:** supervised with z ± 1.
- **Guard first, per set, before Z1 trains:** the reference-based ρ_z over the 2,000 training-split patches (never the
  test patches), background region, must be **≤ 0.10**. Passed: Z1 (and Z0r where needed) run on that set. Failed: Z1
  doesn't run there, the result is recorded, and Z1 can't be adopted, because it needs both sets. The supervised arms
  run either way: a clean target makes correlated noise harmless to supervised training. The blind ρ̂_z (median over the
  same patches) is recorded beside it.
- **Scoring.** CARE's protocol per slice, as brick 38 scored Tribolium (the reference normalized by its own 0.1/99.9
  percentiles, the output matched by least squares), PSNR averaged over slices. **End slices** are z = 0 and z = 15 of
  each patch (2 of 16, 12.5% of the slices). **z-flicker** is brick 40's flicker along z: per patch, the standard
  deviation over its 16 slices of (matched output's slice mean − reference's slice mean), as a fraction of the patch
  reference's 1st-to-99th percentile range, averaged over patches. Validation: the trainer's held-out patches per seed,
  the same patches for every arm at a seed. Every bar reads three-seed means.
- **Bars,** for each decision separately (Noise2Void: Z1 against Z0; supervised: S1 against S0), first on validation
  and then, only if validation passes, once on test:
  1. **Gain:** at least **+0.30 dB** on each set (part B put DORA's seed sd near 0.09 dB on Tribolium, so a three-seed
     mean is good to about ±0.05);
  2. **End slices:** the mean over end slices at least the per-slice arm's on the same slices **− 0.10 dB**, on each set;
  3. **z-flicker:** at most the per-slice arm's **+ 0.5 percentage points** on each set (brick 40's vetoed arm flickered 2.3–6.4%,
     the others 0.4% or less).
  If validation fails, that decision's test isn't used. **Noise2Void:** all three bars on test on both sets, both guards
  passed, and the blind ρ̂_z ≤ 0.10 on both sets' training patches (otherwise the default's fallback would turn z context
  off on the very data that earned it): `train --mode n2v` on a volume uses z context by default, with the fallback
  above. **Supervised:** all three bars on test on both sets: `train --mode supervised` on a volume uses z context by
  default. The two decisions are independent, and only the Z arms decide Noise2Void's, so S1 can't carry a failing
  self-supervised model. Otherwise nothing changes and z context stays opt-in (`--frames 3 --along z`). Single images
  and time-lapses are untouched either way.
- **The 2 × 2 reading (reported, never a gate):** S1 − S0 says whether neighbouring slices carry signal a network can use
  on these volumes at this budget; Z1 − Z0r says whether the blind-spot setup captures it. A supervised gain without a
  self-supervised one points at the self-supervised setup, not at the volumes.
- **Time-lapses (call 5):** not re-run. Brick 40 measured the 3-frame spatiotemporal blind spot (A3) at +0.05 dB on
  zebrafish and +0.60 on neutrophils over single-frame Noise2Void (one seed), and the time-lapse defaults stay as brick 40
  left them.
- **Known weaknesses, stated now.** Patches of 16 × 64², not whole volumes, so ends are more common than in a real stack
  (2 slices of every 16); patches may share source volumes (the audit above); both sets come from one study (CARE,
  Weigert et al. 2018); a CPU budget far below what 3D networks usually train with; Tribolium's noise is correlated
  in-plane, so its z context is tested on the structured network only.
- **Cost:** 21 runs (Z1, S0 and S1 on both sets and Z0 on Planaria, three seeds each), 3 more for Z0r if needed and one
  retrain of Z0, plus scoring: about 3 h CPU, never beside timing gates 22, 24 and 36.
- **Gate 56:** the guard, audit, validation and (if run) test blocks recompute to their verdicts from their own numbers;
  `info`'s defaults follow the recorded verdicts; Z0's retrain is bit-identical; with the data and runs, the blocks
  reproduce.

**Note, 2026-12-03 (brick 55 built; the text above is unchanged).**
- **Z = 2 is allowed**, as written above: a 2-slice volume trains and denoises as (z1, z0, z1) and (z0, z1, z0), and
  Z = 1 is refused in plain words. `ZContextTests.EndSlicesAreMirroredTwoSlicesAreAllowedAndOneIsRefused` pins both, and
  gate 55's planted bug (the last slice's neighbour replicated instead of mirrored) turns it red.
- **Streaming:** a volume is read through a window of three slices (`PlaneWindow`), and after each slice only that
  slice and its neighbours stay held, so z − 2 is collectable even at the last slice (the mirrored end re-reads z − 1).
  Each slice of a plain ZYX volume is read from the file once; tiled output equals whole-volume inference bit for bit on
  2, 3 and 7 slices and a ZCYX hyperstack.
- **The blind z check reads high on small slices** (measured 2026-12-03 after the gate's checks passed, on synthetic
  still volumes of 16 slices, `synth --volume 16`, seed 5). Median of the per-volume ρ̂_z (9 volumes at 64², 5 at 128²
  and 256²): at ρ = 0, 0.100 (range 0.066–0.134) at 64², 0.025 at 128², 0.008 at 256²; at ρ = 0.1, 0.192, 0.111 and
  0.100; at ρ = 0.3 (64²), 0.365. The reference ρ_z's background region on the same 64² volumes reads 0.013, 0.100 and
  0.299. The accuracy written above (within 0.05 at 0 and 0.1) is tested on 256² × 16 volumes, where it holds; on 64²
  slices, Tribolium's and Planaria's patch size, it doesn't. The cause isn't diagnosed (a candidate: a 64² slice has 16
  tiles, so its flattest quarter still holds structure that continues from slice to slice). What it changes: nothing in
  brick 56's guard, which reads the reference ρ_z; but the blind value in brick 56's Z1 training records will probably
  read high and may carry the warning, and the readout will report it beside the reference ρ_z. The method stays as
  registered: changing it is an owner decision.
- **Planaria's file names are zero-padded.** The text above says the names aren't zero-padded (`1.tif` … `17900.tif`);
  the archive's are `small_crops/{noisy,gt}/00001.tif` … `17900.tif`. The registered selection reads the numbers as
  integers, so it keeps exactly the registered 4,500 files (N = 1–2000 and 17651–17900) either way. The manifest's
  description gives the real names.
- **Pinned** (rule 12, from the first verified download, before any 2.5D model trained): the archive's MD5 matched the
  record's and each kept entry's CRC-32 its central directory. The manifest holds the archive's SHA-256
  (`2d0fe0ffac9e766f90c403ebe4022f68bb7306ceeb14a859b7543be7373794d2`) and the 4,500 per-file SHA-256s
  (`tools/ext_pins/mdc25-planaria.sha256`, itself pinned in the manifest). Gate 55 re-hashes the kept files against them,
  finds 2,250 pairs, and checks that the derived set has 32,000 / 4,000 planes.
- **Overlap audits** (RESULTS.md, "Overlap audit of MDC25's patches"; recorded before any of brick 56's arms train):
  107 of Tribolium's 250 test patches overlap a training-split patch (151 pairs), and 8 of Planaria's 250 (8 pairs).
  Both sets have overlapping test patches, so brick 56 also reads its bars on the non-overlapping ones (143 and 242),
  reported, and its supervised readouts carry the caveat written above. Gate 55 re-runs both audits when the data is
  present and requires the recorded blocks exactly.

**Note, 2026-12-04 (owner decision and the guard, before any of brick 56's arms trained; the text above is unchanged).**
- **At test, both readings must pass** (owner, 2026-12-04). The text above decides on the full test split and reports
  the non-overlapping patches. Amended before any arm trained or any score was read: a decision is adopted only if its
  three bars pass on test on both sets twice, on all 250 patches per set and on the non-overlapping ones (143 on
  Tribolium, 242 on Planaria). This is stricter than either reading alone: nothing is adopted that the text above would
  reject, and nothing on overlapping patches alone. Validation is unchanged.
- **The guard passed on both sets** (2,000 training-split patches each, background region; RESULTS.md, brick 56):
  reference ρ_z 0.001 on Tribolium and 0.002 on Planaria, at most 0.10, so Z1 runs on both. The blind ρ̂_z reads a
  median of −0.001 and 0.000 over the same patches: on these real 64² patches the blind check doesn't read high, as it
  did on the synthetic still volumes of the note of 2026-12-03.
- **How the arms are scored**, fixed before any score is read (the text above leaves these open):
  - Each patch is denoised as `dora-bio denoise` denoises a 16-slice volume: a per-slice model slice by slice, a
    z-context model with z ± 1 mirrored at the ends, and a routed pair with one routing decision per patch (the noise
    check on 9 evenly spread slices, the majority wins, a tie stays with the main network: brick 41's rule for a stack).
    Brick 38 routed each Tribolium slice on its own; there every slice goes to the structured network, so Z0's
    Tribolium test scores must equal part B's, which gate 56 checks.
  - **z-flicker** is brick 40's computation along z: one least-squares affine match of the output to the reference per
    patch over its 16 slices (raw units), the matched output's slice mean minus the reference's, the population standard
    deviation of that over the 16 slices, divided by the 1st-to-99th percentile range of the patch reference's voxels
    (all 16 slices: the text above says "the patch reference's"; brick 40's time-lapse readout used the time-averaged
    reference's range).
  - Validation is `ExtDatasets.ValidationPlan` at each seed (the trainer's 20% held-out patches, 400 per set), the plan
    bricks 47–52 scored validation on. The non-overlapping test patches are those `overlap-audit` doesn't list.

**Note, 2026-12-04 (brick 56's result; the text above is unchanged).**
- **Neither decision passed validation, so neither test split was used, and nothing changes** (RESULTS.md, "Z context
  against per slice (brick 56)"). Three-seed means on each seed's 400 held-out patches:
  - Noise2Void, Z1 − Z0: Tribolium +0.41 dB, end slices +0.30, z-flicker +0.09 points (all three bars pass); Planaria
    −0.51 dB, end slices −0.55 (gain and end fail), z-flicker +0.28.
  - Supervised, S1 − S0: Tribolium +0.80 dB, end +0.47, z-flicker +0.44 (pass); Planaria +0.19 dB (the gain fails),
    end −0.07, z-flicker +0.08.
  - `Recipes.DefaultVolume` stays per slice for both modes (`info --default-volume`: `n2v=per-slice
    supervised=per-slice`); z context stays opt-in (`--frames 3 --along z`).
- **Why Noise2Void lost on Planaria (the 2 × 2 reading, reported only).** Every Planaria training slice routes to the
  independent-noise network. Per slice that is N2V2's U-Net (brick 52); multi-frame training refuses it, so Z1 trains the
  residual U-Net. Z0r (that residual U-Net per slice) reads 0.61 dB below Z0, and Z1 0.10 dB above Z0r: on Planaria the
  U-Net z context has to use costs more than z context gains. On Tribolium every slice routes to the structured network
  in both arms. An N2V2 U-Net with z ± 1 is not built (brick 46 made N2V2's U-Net single-frame); it would be a new build
  and a new pre-registered pass, not a re-reading of this one.
- **Gate 56's check in place of the test comparison.** The note above promised a check that Z0's Tribolium test scores
  equal part B's. The test split stays closed, so gate 56 checks the same scoring path on validation: `z-eval` and
  `ext-eval` agree bit for bit on Z0's seed-2026 Tribolium validation slices. If a later pass ever opens these test
  splits, the promised check runs there (gate 56 runs it whenever test files exist).
- **Builds.** The networks were trained by the build of 71a4199 (copied aside before training; its records carry the SDK's
  stamp `+e8f6e01…`, because it was built before 71a4199 was committed). Rebuilt from 71a4199 under that stamp, the
  assemblies differ from the copy only in five identity fields; RESULTS.md lists them.
- **Bookkeeping.** The owner's decision above (both test readings must pass) was written before training but committed
  with this brick: the training started from the working tree while it was uncommitted. Validation scoring was first run
  on a stale build that still held one of gate 56's planted bugs (the end-slice rule reading the second-to-last slice:
  MSBuild skipped a source restored with an older timestamp); it was deleted and rescored on a clean build, and the
  recorded block was the same byte for byte (only the per-run summaries' end-slice lines had differed).

## Parking lot (deliberately not on the path)

- **Web export:** not possible for C# Godot projects in 4.5. Revisit only if Godot adds it.
- **3-D (volumetric) denoising and GPU training:** large scope. Reconsider after P5 measurements.
- **Transformer or attention hybrids** (Restormer, SwinIR, Uformer): state of the art on photos, but they need GPU
  training, much more data and a large hand-written implementation. Reconsider only once a GPU path exists and Q12–Q17
  have stopped paying off.
- **A wavelet sub-band loss** (stationary wavelet transform): unweighted, it is just the pixel loss again (the
  undecimated Haar transform is a tight frame), so it only matters as a heavier weight on high frequencies. That trades
  PSNR, which is every bar here, for sharpness. It also doesn't carry over to Noise2Void, whose loss is defined only at
  the masked pixels. Revisit if a sharpness metric joins the bars.
- **v1 (repo root, MNIST):** frozen as the educational original. Its bugs are documented in the root `CLAUDE.md`, not fixed.
- **History rewrite into per-brick commits:** possible, but it needs a force-push and an explicit request.
