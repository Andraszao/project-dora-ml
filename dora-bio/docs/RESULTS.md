# DORA v2-bio on real fluorescence microscopy (FMD)

First measurements of DORA on real microscope images: phase P2 of [`PATHWAY.md`](../PATHWAY.md).
Measured 2026-11-25 on a 4-vCPU cloud container (no GPU).

## Data

**FMD**: Zhang, Zhu, Nichols, Wang, Zhang, Smith, Howard, *"A Poisson-Gaussian Denoising Dataset with Real
Fluorescence Microscopy Images"*, CVPR 2019 ([arXiv:1812.10366](https://arxiv.org/abs/1812.10366)). Licensed
**CC BY-SA 4.0**. Images are not in this repo; `tools/fetch_fmd.sh` downloads them (about 9 GB) with pinned checksums.

- 12 categories over 3 microscope types: confocal (5), two-photon (4), widefield (3). Samples are BPAE cells
  (3 stains), zebrafish (FISH) and mouse brain (MICE).
- 20 fields of view (FOVs) per category, each captured 50 times. Ground truth is the average of all 50 captures.
  Each FOV also comes at 4 lower noise levels (averages of 2, 4, 8 and 16 captures). Everything is 8-bit, 512×512.
- **Test set:** `test_mix`, 48 images, 4 per category (20 confocal, 16 two-photon, 12 widefield). `dora-bio fmd-check`
  verifies that every test image is FOV 19 of its category, pixel for pixel. **FOV 19 is never used for training**
  (`FmdOptions.ExcludedFovs`, enforced by gate 12), so every number below is on held-out fields of view.

## Protocol

- **Metric:** PSNR and SSIM against the 50-frame ground truth, on the 8-bit scale (data range 255), averaged over
  images. Each noisy image is normalized exactly as at inference (its own 0.1/99.9% percentiles), denoised, mapped
  back to 8-bit units and clipped to 0–255. The classical bilateral filter (noise-adaptive) and the raw noisy input
  are scored the same way. Code: `FmdBenchmark`; command: `dora-bio fmd-eval`.
- **Training (every run):** seed 2026, at most 30 epochs × 50 Adam steps × batch 16 × 64 px patches, so every run
  gets the same budget of optimizer steps; plateau LR decay, early stopping, and best-epoch weights restored.
  Validation uses a fifth of the *training* FOVs, never FOV 19. Same 26,497-parameter network as the bundled model.
  CPU only, about 4–5 minutes per run. Raw-frame runs use 4 raw frames of each of the 228 training FOVs
  (12 categories × 19 FOVs, 912 images).
- **Reproduce:** `tools/fetch_fmd.sh && tools/experiments/p2_fmd.sh` at commit `d2be16e`. Training is
  deterministic, so the same seed gives the same weights and the same tables at that commit.
- **Known flaw in these runs, found in P3:** the 16 validation patches all came from 4 FOVs of one category
  (Confocal_BPAE_B), because they cycled through the held-out images in list order. So every training decision
  (best epoch, learning-rate decay, early stopping, progressive targets) was made on confocal data alone. The test
  numbers are unaffected in kind (test_mix was never involved), but some runs might have stopped at a better epoch
  for widefield or two-photon. Since P3 the validation patches cover every held-out FOV; P3 retrains its baselines.

## Results at FMD's hardest noise level (single raw captures)

Mean PSNR (dB) / SSIM against ground truth on the 48 held-out test_mix images. Higher is better; best per column in bold.

| Model | Trained on | Confocal (20) | Two-photon (16) | Widefield (12) | All 48 |
|---|---|---|---|---|---|
| Noisy input | | 29.13 / 0.701 | 26.32 / 0.473 | 25.23 / 0.374 | 27.22 / 0.543 |
| Bilateral filter (classical) | | 31.74 / 0.872 | 31.07 / 0.816 | 26.53 / 0.466 | 30.22 / 0.752 |
| DORA, bundled model (Noise2Void) | 10 **synthetic** frames | 32.70 / 0.846 | 31.98 / 0.815 | 31.45 / 0.775 | 32.15 / 0.818 |
| DORA, Noise2Void | FMD raw frames, no ground truth | 33.80 / 0.881 | 31.80 / 0.797 | 27.78 / 0.553 | 31.63 / 0.771 |
| DORA, supervised | FMD raw frames → ground truth | **34.26 / 0.897** | **33.37 / 0.874** | **32.28 / 0.830** | **33.47 / 0.873** |

What this shows:

- **With ground truth to learn from, DORA beats the classical filter on every microscope type:** +3.25 dB overall
  (+6.25 dB over the noisy input), and +5.75 dB on widefield, where the bilateral filter barely helps.
- **Without ground truth (Noise2Void), real data is a mixed result.** It beats the synthetic model on confocal
  (+1.10 dB) but loses 3.67 dB on widefield, so overall it lands *below* the model that never saw a real image
  (31.63 vs 32.15 dB). The next section measures why.
- **The bundled synthetic model generalizes better than expected:** +4.9 dB over noisy and +1.9 dB over bilateral
  on real data it never saw. On confocal, though, its SSIM (0.846) is below the bilateral filter's (0.872).
- **These rankings are for the noisiest input.** On FMD's cleaner levels they change, and on 16-frame averages
  every DORA model does worse than leaving the image alone ([graded noise](#2-graded-noise-progressive-noise)).

## Why Noise2Void fails on widefield: the noise is correlated

Noise2Void hides a pixel from the network and asks it to predict that pixel from its neighbours. That removes the
noise only if the neighbours carry no information about the hidden pixel's noise. If neighbouring pixels' noise is
correlated, the network learns to predict the noise as well, and keeps it. `dora-bio fmd-noise` measures this
directly on the test images: noise = noisy − ground truth, and the table gives its correlation with the pixel one to
the right, one below, and two to the right (0 = independent, as Noise2Void assumes; 0.5 = two-pixel smoothing):

<!-- fmd-noise -->
```text
test_mix level raw: correlation of the noise (noisy - ground truth) with a neighbour, mean over images
modality     n  right 1  down 1 right 2  noise SD
Confocal    20    0.093   0.039   0.034      9.73
TwoPhoton   16    0.091   0.041   0.038     12.74
WideField   12    0.615   0.603   0.198     14.04
all         48    0.223   0.180   0.077     11.81
```
<!-- /fmd-noise -->

Confocal and two-photon noise is close to independent. **Widefield noise is 0.6 correlated with both neighbours and
still 0.2 two pixels away**, the signature of an image that was smoothed or resampled somewhere between the camera
and the released file (FMD doesn't document a cause, and none is claimed here). That is exactly the failure P3's
`n2v-diagnostic` brick was planned to detect, and P2 shows that it happens on real data. Supervised training doesn't
depend on the assumption, which is why it wins most on widefield (32.28 vs 27.78 dB). The synthetic model never saw
this camera's correlated noise, so it can't have learned to reproduce it, which is the likely reason it does well
on widefield too.

## v1's ideas, measured

v1 (the GDScript digit recognizer at the repo root) trained with two data tricks, geometric augmentation and
"progressive noise". Each was tested here against v2's default, with the same network, seed and step budget.

### 1. Geometric augmentation: ±15° rotation and 0.85–1.15 scaling

v1 rotated and rescaled every training digit with nearest-neighbour sampling. v2's default is the 8 flips and
quarter turns (dihedral), which move pixels without resampling them. `--augment v1` (`V1Augment`) applies v1's
exact ranges and sampling, identically to the noisy patch and its target.

| Training | Augmentation | Confocal | Two-photon | Widefield | All 48 |
|---|---|---|---|---|---|
| Noise2Void | dihedral (v2 default) | 33.80 / 0.881 | 31.80 / 0.797 | 27.78 / 0.553 | 31.63 / 0.771 |
| Noise2Void | v1 rotate + scale | 33.52 / 0.873 | 31.53 / 0.771 | 28.04 / 0.565 | 31.49 / 0.762 |
| Supervised | dihedral (v2 default) | 34.26 / 0.897 | 33.37 / 0.874 | 32.28 / 0.830 | 33.47 / 0.873 |
| Supervised | v1 rotate + scale | 34.34 / 0.898 | 33.34 / 0.876 | 33.10 / 0.850 | 33.69 / 0.878 |

- **With Noise2Void it makes no clear difference** (−0.14 dB overall, too small for one seed to resolve). It had
  been expected to hurt, because nearest-neighbour upscaling duplicates pixels and so correlates their noise. It
  didn't, measurably.
- **With supervised training it helps a little overall (+0.22 dB) and clearly on widefield (+0.82 dB).** One
  possible reason: resampled training inputs have correlated noise, like widefield's. That is a hypothesis, not a
  measurement.
- Both v1-augmented runs were still improving when the 30-epoch cap stopped them (best epochs 27 and 28), while the
  dihedral runs had stopped early on a plateau. So the augmentation partly acts as regularization, and a longer
  budget could widen the gap.

**Verdict:** worth having as an option for supervised training. It shouldn't become the default without a
multi-seed check.

### 2. Graded noise ("progressive noise")

v1 added synthetic noise at five levels to copies of its training digits. FMD has the real version: every FOV at
5 noise levels (single captures, then averages of 2, 4, 8 and 16). The graded runs train on all 5 levels
(2 frames of each, 2,280 images) instead of 4 raw frames (912 images), with the same step budget. If graded noise
works as intended, the model should hold up on raw input and do better on the cleaner inputs.

Mean PSNR (dB) / SSIM over all 48 test images at each test noise level, from single captures (raw, hardest) to
16-frame averages (avg16, cleanest). Each model was trained once; only the test input changes.

| Model | raw (1 capture) | avg2 | avg4 | avg8 | avg16 |
|---|---|---|---|---|---|
| Noisy input | 27.22 / 0.543 | 30.08 / 0.680 | 32.86 / 0.798 | 36.03 / 0.889 | 39.70 / 0.949 |
| Bilateral filter | 30.22 / 0.752 | 32.45 / 0.830 | 34.88 / 0.894 | 37.39 / 0.935 | 40.57 / 0.964 |
| DORA, bundled synthetic model | 32.15 / 0.818 | 33.21 / 0.864 | 34.18 / 0.885 | 34.86 / 0.891 | 35.50 / 0.896 |
| DORA Noise2Void, raw frames only | 31.63 / 0.771 | 33.25 / 0.840 | 34.94 / 0.892 | 36.48 / 0.923 | 38.09 / 0.941 |
| DORA Noise2Void, all 5 levels | 31.04 / 0.737 | 32.85 / 0.819 | 34.73 / 0.880 | 36.39 / 0.918 | 38.18 / 0.942 |
| DORA supervised, raw frames only | 33.47 / 0.873 | 34.07 / 0.896 | 35.10 / 0.908 | 35.36 / 0.908 | 35.88 / 0.911 |
| DORA supervised, all 5 levels | 33.34 / 0.855 | 34.56 / 0.896 | 36.28 / 0.926 | 37.48 / 0.938 | 38.86 / 0.948 |

- **For supervised training, graded noise is a clear win.** Trained on raw frames only, the supervised model is the
  best at raw but falls apart on cleaner inputs: at avg16 it scores 35.88 dB, 3.8 dB *below the unprocessed input*,
  because it keeps smoothing as hard as single captures needed. Trained on all five levels, it gives up 0.13 dB at
  raw and gains 0.5 to 3.0 dB at every other level, which makes it the best DORA model at every level except raw.
  The cost isn't spread evenly: at raw it gains 0.58 dB on confocal and loses 1.55 dB on widefield.
- **For Noise2Void it doesn't help:** 0.2 to 0.6 dB worse from raw to avg4, and level with raw-only training at
  avg8 and avg16. Noise2Void trained on raw frames already copes better with clean inputs than raw-only supervised
  training does (38.09 vs 35.88 dB at avg16).
- **No DORA model knows when to stop.** At avg16, averaged over all 48 images, every DORA model scores below the
  noisy input it was given, while the bilateral filter still improves on it slightly. The harm comes from confocal
  and two-photon images. On widefield, the all-levels supervised model still helps at avg16 (40.61 vs 38.74 dB).
  The bundled synthetic model does the most damage on clean inputs (35.50 vs 39.70 dB at avg16). DORA is built for
  noisy images; on images that are already clean it can make things worse.

**Verdict:** keep graded noise for supervised training (`--fmd-levels raw,avg2,avg4,avg8,avg16`). There's no reason to
use it with Noise2Void.

### 3. The optimizer

Not re-measured, because v1's optimizer problems were defects rather than design choices that need a benchmark:
Adam was restarted on every feedback click (which makes the first step a fixed-size sign step), each weight's
update was clamped to ±1, and the learning rate *rose* after successes. Every run above uses v2's replacement:
persistent Adam state, one clip on the whole gradient's norm, and a learning rate that only decays on plateaus.
v1's rising-rate schedule is the one choice that could be measured the same way; that hasn't been done. What did
carry over is v1's milestone loop (progressive targets). It ran in every training here and never declared mastery
on real data (see below).

## P3: correlated noise and structured blind spots

Phase P3 of [`PATHWAY.md`](../PATHWAY.md), measured 2026-11-25 with P2's budget and seed (30 epochs × 50 steps ×
batch 16 × 64 px, seed 2026, 4 raw frames per FOV, FOV 19 never trained on) and P3's validation fix.
Reproduce: `tools/experiments/p3_struct.sh`.

### Spotting correlated noise without ground truth (brick 14)

`dora-bio diagnose --in IMAGE` estimates the noise correlation from the noisy image alone: 16 px tiles, each tile's
best-fit plane removed, the flattest quarter kept, the median correlation per offset. Noise counts as correlated at
0.4 or more one pixel away. On the 48 raw test images it agrees with the ground-truth measurement every time:
widefield estimates 0.557–0.578 (truth 0.58–0.65), confocal 0.262 at most and two-photon 0.155 at most. Gate 14
re-checks this whenever the data is present. On the 912 training images it flags exactly the 228 widefield ones.
The Godot app runs the check on every loaded image.

Limits: small tiles keep cell structure out but bias the estimate low, about half the truth at two pixels. On
cleaner inputs the check false-alarms on densely stained images: on 16-frame averages it reads 0.57 on
Confocal_BPAE_G, where even the flattest tiles contain structure. (There the ground truth isn't reliable either: the
leftover noise is so small that the difference from the 50-frame average likely includes drift between captures.)

### The validation set was one category (fixed)

P2's 16 validation patches all came from 4 FOVs of Confocal_BPAE_B, so every training decision (best epoch,
learning-rate decay, early stopping) was made on confocal data alone. They now cover all 46 held-out FOVs (48 patches).
Retrained with the fix, the same supervised recipe scores **33.75 dB** on test_mix (was 33.47), with widefield
**33.02** (was 32.28). Plain Noise2Void barely moves: 31.68 (was 31.63).

### Structured blind spots (brick 15)

A structured blind spot hides the pixel's correlated neighbours too, and fills every hidden pixel from a pixel that
no footprint hides. It only goes on the training images the noise check flags. **The bar was set before anything was
built and never changed** (PATHWAY.md): vs one plain Noise2Void network on test_mix (raw), widefield +1 dB or more,
confocal and two-photon −0.2 dB at worst.

The footprint was chosen on validation PSNR (held-out *training* FOVs), never on test_mix: square-1 26.78 dB,
**diamond-2 26.87 dB**, square-2 26.76 dB, against 25.39 dB for plain blind spots. Diamond-2 hides the 12 nearest
neighbours, which covers every offset where widefield noise is correlated by 0.17 or more.

| Noise2Void on raw test_mix | Networks | Confocal (20) | Two-photon (16) | Widefield (12) | All 48 |
|---|---|---|---|---|---|
| Plain blind spots | 1 | 33.77 / 0.881 | 31.85 / 0.800 | 27.97 / 0.563 | 31.68 / 0.774 |
| Design 1: structured blind spots on the flagged images | 1 | 32.62 / 0.855 | 31.75 / 0.812 | 31.38 / 0.792 | 32.02 / 0.825 |
| **Design 2: two networks, routed by the noise check** | 2 | **34.09 / 0.886** | **32.46 / 0.819** | **31.76 / 0.807** | **32.97 / 0.844** |
| Supervised, for reference (needs ground truth) | 1 | 34.38 / 0.898 | 33.52 / 0.878 | 33.02 / 0.852 | 33.75 / 0.880 |

- **Design 1 missed the bar.** Widefield gained 3.41 dB, but confocal lost 1.15 dB although no confocal image was
  masked differently. One network has to learn when to trust a pixel's nearest neighbours, and it can't fully tell
  the two kinds of image apart.
- **Design 2 meets it:** widefield +3.79 dB, confocal +0.32 dB, two-photon +0.61 dB. One network trains with plain
  blind spots on the images the noise check calls independent, the other with structured ones (diamond-2) on the
  images it calls correlated. Each test image goes to the network its own noise check picks (12 of 48 routed to the
  correlated one, exactly the widefield images). Confocal and two-photon gain too: their network never has to
  accommodate widefield.
- **Disclosed:** design 2 was devised after seeing design 1's test results, so test_mix was looked at twice under the
  same bar. It also costs twice the training (two networks, each with the full step budget).
- **Without any ground truth, Noise2Void is now within 0.8 dB of supervised training** (32.97 vs 33.75 dB), and the
  widefield gap shrinks from 5.05 to 1.26 dB. It beats the bilateral filter by 2.75 dB and the bundled synthetic
  model by 0.82 dB.
- Every footprint candidate was also scored on test_mix, for completeness only (not used to choose): with design 1,
  square-1 gives 31.89 dB overall (widefield 30.69), square-2 32.16 (31.42).

### At cleaner inputs, structured blind spots hurt

Mean PSNR (dB) / SSIM over all 48 test images at each test noise level:

| Model | raw (1 capture) | avg2 | avg4 | avg8 | avg16 |
|---|---|---|---|---|---|
| Noisy input | 27.22 / 0.543 | 30.08 / 0.680 | 32.86 / 0.798 | 36.03 / 0.889 | 39.70 / 0.949 |
| Bilateral filter | 30.22 / 0.752 | 32.45 / 0.830 | 34.88 / 0.894 | 37.39 / 0.935 | 40.57 / 0.964 |
| Noise2Void, plain (1 network) | 31.68 / 0.774 | 33.21 / 0.841 | 34.89 / 0.891 | 36.33 / 0.920 | 37.89 / 0.938 |
| Noise2Void, routed (2 networks) | 32.97 / 0.844 | 33.85 / 0.879 | 34.67 / 0.885 | 35.13 / 0.894 | 35.49 / 0.884 |
| Supervised, raw frames only (reference) | 33.75 / 0.880 | 34.19 / 0.895 | 35.04 / 0.903 | 35.32 / 0.903 | 35.83 / 0.904 |

The routed pair wins at raw and avg2 and loses from avg4 up, for two reasons. A structured network can't use the
nearest pixels, so it over-smooths once the noise is small: on widefield at avg16 it scores 36.13 dB, where plain
Noise2Void scores 40.10. And the noise check's false alarms grow as the noise shrinks, so more dense confocal and
two-photon images get routed to that network (16 of 48 at avg4 and avg8, 20 at avg16).

**Verdict:** structured blind spots are worth it for noisy images with correlated noise, the case Noise2Void is
for. They are opt-in rather than the default, because they lose on cleaner inputs. The CLI recommends
`--struct auto` when the noise check flags the training images, and the two-network recipe when the data is mixed.
"Adapt to sample" uses them automatically on images the check flags (one image is one microscope, so the mixing
problem doesn't arise).

### Variance stabilization and calibration (bricks 16–17)

The generalized Anscombe transform turns Poisson–Gaussian noise, whose variance grows with brightness, into noise of
unit variance, and Mäkitalo and Foi's unbiased inverse maps the denoised result back. It needs each image's noise
model, variance = gain · intensity + intercept, which `NoiseCalibration` estimates from the noisy image alone.
On synthetic frames from six camera settings it finds the gain within 5.1% and the variance curve within 6.8%.

**On real FMD images the calibration is only reliable for widefield.** Checked against ground truth on *training*
FOVs 1–3 of every category (never test_mix): the variance predicted from the noisy image alone, divided by the
variance measured against ground truth in 5 brightness bands, and the noise variance left after the transform,
which should be 1:

| | Predicted / measured variance (median, middle 80%) | Variance after the transform (mean, range) |
|---|---|---|
| Confocal | 1.09 (−0.28 to 1.52) | 0.41 (0.17–0.77) |
| Two-photon | 1.12 (0.89–1.40) | 0.71 (0.39–0.92) |
| Widefield | 0.91 (0.72–1.17) | 1.16 (0.91–1.61) |

Dim confocal images are the problem. Their measured variance curve bends at low intensity (3.5 at mean 4 on
Confocal_BPAE_B, where a line through the brighter bands is already below zero), and their bright regions are nearly
all cell structure, which steepens the fitted line. The transform then clamps much of the dark background to zero.
Trusting a lower quantile of each band's tiles (0.10 or 0.05 instead of 0.25) helps only slightly (confocal 0.52), so
the default stays. A straight Poisson–Gaussian line doesn't describe FMD's 8-bit confocal noise at low intensities.

**With the transform, Noise2Void loses.** The bar for a win was set before running it (PATHWAY.md, P3 exit): the
all-48 PSNR must rise at raw and drop by no more than 0.2 dB at any lower level, compared with the same design
without the transform. It fails for both designs:

| Raw test_mix | Confocal (20) | Two-photon (16) | Widefield (12) | All 48 |
|---|---|---|---|---|
| Plain Noise2Void | 33.77 / 0.881 | 31.85 / 0.800 | 27.97 / 0.563 | 31.68 / 0.774 |
| Plain, with the transform | 33.35 / 0.886 | 31.28 / 0.783 | 28.30 / 0.631 | 31.40 / 0.788 |
| Routed pair | 34.09 / 0.886 | 32.46 / 0.819 | 31.76 / 0.807 | 32.97 / 0.844 |
| Routed pair, with the transform | 33.60 / 0.885 | 31.99 / 0.809 | 32.23 / 0.806 | 32.72 / 0.840 |

| All 48, PSNR (dB) | raw | avg2 | avg4 | avg8 | avg16 |
|---|---|---|---|---|---|
| Plain Noise2Void | 31.68 | 33.21 | 34.89 | 36.33 | 37.89 |
| Plain, with the transform | 31.40 | 33.01 | 34.18 | 35.72 | 36.91 |
| Routed pair | 32.97 | 33.85 | 34.67 | 35.13 | 35.49 |
| Routed pair, with the transform | 32.72 | 33.68 | 34.00 | 34.81 | 35.22 |

The split follows the calibration exactly: widefield, the one modality it calibrates well, gains 0.33 dB (plain) and
0.47 dB (routed), while confocal and two-photon lose about 0.5 dB. **Verdict:** the transform stays opt-in (`--vst`,
Noise2Void only, and a model trained with it must be applied with it). What limits it here is calibrating dim 8-bit
images from one frame, not the transform. A calibrated camera (dark and flat frames) or a curve-based transform would
be the way to revisit it.

## P4: a U-Net against the dilated network

Phase P4 of [`PATHWAY.md`](../PATHWAY.md), measured 2026-11-25. The U-Net has 16 → 32 → 64 features over two pooling
levels (11 convolutions, 118,113 parameters, about the dilated network's compute per pixel); the dilated network has
26,497. Both get exactly P3's budget, seed, data and validation (30 epochs × 50 steps × batch 16 × 64 px, seed 2026,
4 raw frames per FOV); the dilated runs are P3's `sup_plain` and `n2v_plain`. Reproduce: `tools/experiments/p4_arch.sh`.

**The rule was set before measuring** (PATHWAY.md): the U-Net becomes the default only if it beats the dilated network
on all-48 test_mix PSNR (raw) for supervised *and* Noise2Void training, and is at most 3× slower.

| Raw test_mix | Confocal (20) | Two-photon (16) | Widefield (12) | All 48 |
|---|---|---|---|---|
| Supervised, dilated | 34.38 / 0.898 | 33.52 / 0.878 | 33.02 / 0.852 | 33.75 / 0.880 |
| **Supervised, U-Net** | **35.55 / 0.927** | **33.87 / 0.893** | **34.51 / 0.893** | **34.73 / 0.907** |
| Noise2Void, dilated | 33.77 / 0.881 | 31.85 / 0.800 | 27.97 / 0.563 | 31.68 / 0.774 |
| Noise2Void, U-Net | 32.99 / 0.859 | 31.40 / 0.767 | 27.98 / 0.571 | 31.21 / 0.756 |

| All 48, PSNR (dB) | raw | avg2 | avg4 | avg8 | avg16 |
|---|---|---|---|---|---|
| Supervised, dilated | 33.75 | 34.19 | 35.04 | 35.32 | 35.83 |
| Supervised, U-Net | 34.73 | 35.04 | 35.44 | 35.33 | 35.28 |
| Noise2Void, dilated | 31.68 | 33.21 | 34.89 | 36.33 | 37.89 |
| Noise2Void, U-Net | 31.21 | 32.50 | 34.29 | 35.22 | 36.27 |

Speed: a 512×512 frame takes 0.79 s with the U-Net and 0.58 s with the dilated network (median of 5 tiled runs on 4
cores), **1.36× slower** <!-- p4-slowdown: 1.36 -->. Training took 5:42 for 30 epochs against 4:40 (1.22×).

- **With ground truth, the U-Net is clearly better:** +0.98 dB overall and better on every microscope type (widefield
  +1.49, confocal +1.17, two-photon +0.35), with SSIM 0.907 against 0.880. It is the best DORA model so far (34.73 dB,
  4.5 dB above the bilateral filter), and it was still improving when the 30-epoch cap stopped it (best epoch 28).
  It also helps on cleaner inputs up to avg8, though like every model it falls below the untouched image there.
- **Without ground truth (Noise2Void), it is worse:** −0.47 dB overall. Its run stopped early at epoch 10 with its
  best epoch at 4, while the dilated run kept improving until epoch 23. That points at training (the U-Net may need a
  smaller learning rate or more care with blind spots) rather than capacity, but this wasn't tested. On the
  validation set its best score was in fact slightly higher (25.56 vs 25.39 dB), so 48 validation patches can't
  reliably tell these two apart.
- **Verdict, by the rule set in advance: the dilated network stays the default**, because the U-Net doesn't win for
  Noise2Void. `--arch unet` is available and is the better choice when ground truth exists. Making the default depend
  on the training mode would be a new rule, chosen after seeing these numbers, so it isn't adopted here.

## Quality pass Q1: the best supervised recipe

The first quality pass (brick 25), pre-registered in [`PATHWAY.md`](../PATHWAY.md) before any run and measured
2026-11-25. Reproduce: `tools/experiments/q1_supervised.sh`.

**Candidate:** the U-Net (16 → 64 features, depth 2) trained supervised on all five FMD noise levels (2 frames of
each, 2,280 images) for up to 60 epochs. **Ablation:** the same at 30 epochs. **Baseline:** P4's U-Net trained on raw
frames only for 30 epochs, the best supervised model so far. **Bar:** at raw, all-48 PSNR no more than 0.1 dB lower; the
mean over avg2–avg16 at least 0.5 dB higher; no lower level more than 0.1 dB worse.

| All 48, PSNR (dB) | raw | avg2 | avg4 | avg8 | avg16 |
|---|---|---|---|---|---|
| Noisy input | 27.22 | 30.08 | 32.86 | 36.03 | 39.70 |
| Bilateral filter | 30.22 | 32.45 | 34.88 | 37.39 | 40.57 |
| Baseline: U-Net, raw frames, 30 epochs | **34.73** | 35.04 | 35.44 | 35.33 | 35.28 |
| Candidate: U-Net, all levels, 60 epochs (best epoch 46) | 34.26 | **35.16** | **37.02** | **38.32** | **40.15** |
| Ablation: U-Net, all levels, 30 epochs | 34.03 | 35.05 | 36.84 | 38.28 | 40.15 |

- **The bar is missed at raw:** the candidate is 0.47 dB below the baseline there, against a tolerance of 0.1. The other
  two conditions hold easily (mean +2.39 dB over avg2–avg16, every level better). **By the rule, nothing ships**:
  supervised FMD training keeps defaulting to raw frames. <!-- q1-verdict: not-adopted -->
- **But it's the first DORA model that doesn't damage clean images.** Averaged over all 48, every model before it
  scored below the untouched 16-frame averages (35.28 dB for the baseline against 39.70). This one scores 40.15, above
  the untouched image though still below the bilateral filter (40.57). It also beats the bilateral filter from avg2 to
  avg8, by up to 2.7 dB.
- **What the extra epochs bought:** +0.23 dB at raw and almost nothing elsewhere (the ablation). The all-level training
  is what costs the 0.47 dB at raw: the network shares its capacity across five noise levels.
- **What it suggests (backlog, not adopted here):** choose the model per image from its estimated noise level, the
  raw-trained model for noisy images and the all-level model for clean ones, the way P3 routed by noise correlation.
  If the noise estimate is good enough, that could keep 34.73 at raw and gain the 2–5 dB on clean inputs.

## Quality pass Q10: routing each image by its noise level

The second quality pass (brick 27), pre-registered in `PATHWAY.md` (commit `9361f10`) before any of its code existed.
Reproduce: `tools/experiments/q10_routing.sh`. **Idea:** keep Q1's gains on clean inputs without its cost on noisy ones,
by sending noisy images to A (P4's U-Net trained on raw frames) and clean ones to B (Q1's all-level U-Net). The router is
Immerkær's noise σ of the normalized image. **Its threshold was chosen on the 46 validation FOVs both models held out**
(all five levels, 230 images), never on test_mix. **Bar:** at raw ≥ A − 0.1 dB (34.63); over avg2–avg16 ≥ B − 0.2 dB (37.46).

| Validation, PSNR (dB) | raw | avg2 | avg4 | avg8 | avg16 | all 230 |
|---|---|---|---|---|---|---|
| A: raw-trained U-Net | **35.31** | 35.93 | 36.05 | 36.14 | 36.27 | 35.94 |
| B: all-level U-Net | 34.97 | **36.30** | **37.63** | **39.02** | **40.86** | **37.76** |

- **The best threshold on validation sends every image to B.** A is better only on raw frames there, by 0.34 dB, and
  σ can't pick those images out, because how noisy an image looks depends on the sample as much as on the averaging.
  Even a router that knew each image's true noise level would gain only 0.06 dB over "always B" on validation.
- **On test_mix, routing scores 34.28 dB at raw** (8 of the 48 raw images went to A), against the 34.63 needed; the
  lower levels match B (37.68 on average). **The bar is missed, so nothing ships:** `dora-bio denoise` doesn't get the
  routing option; the evaluation tooling (`fmd-route`, `fmd-eval --weights-clean`) stays. <!-- q10-verdict: not-adopted -->
- **What it teaches:** when the noise level of the data isn't known in advance, the all-level model alone is the better
  single supervised model: it costs 0.3–0.5 dB on the noisiest frames and gains 1–5 dB on everything cleaner. Whether
  that trade is worth taking is a choice about what DORA's users image, not something these bars can settle.

## Quality pass Q13: telling the network how noisy each image is

The third quality pass (brick 29), pre-registered in [`PATHWAY.md`](../PATHWAY.md#q13-pre-registration) (commit
`c14066f`) before any of its code existed. Reproduce: `tools/experiments/q13_conditioning.sh`. **Idea:** Q1's
all-level U-Net loses at raw because one network must serve five noise levels. Give it each frame's noise level and
let it adapt: FiLM modulation (a per-channel scale and shift) of every hidden convolution, driven by
s = ln(σ̂ / 0.05) of the whole frame through a 16-unit generator that starts at zero, so an untrained conditioned
U-Net is the plain one bit for bit. **Recipe:** exactly Q1's (all five levels, 2 frames each, up to 60 epochs), with
seeds 2026, 2027 and 2028 for both the conditioned and the plain recipe. **Bar** (seed 2026, all 48): raw ≥ 34.63,
avg2–avg16 mean ≥ 37.56, no level more than 0.2 below Q1's all-level model, and a three-seed mean raw gain over the
plain recipe of at least 0.2 dB.

| test_mix, all 48, PSNR (dB) | raw | avg2 | avg4 | avg8 | avg16 | avg2–avg16 mean |
|---|---|---|---|---|---|---|
| Plain all-level U-Net, seed 2026 (Q1's candidate) | 34.26 | 35.16 | 37.02 | 38.32 | 40.15 | 37.66 |
| Plain, seed 2027 | 34.55 | 35.44 | 37.14 | 38.51 | 40.51 | 37.90 |
| Plain, seed 2028 | 34.48 | 35.34 | 37.14 | 38.38 | 40.37 | 37.81 |
| **Conditioned, seed 2026** (decides the bar; stopped early at epoch 33, best 27) | 33.92 | 35.03 | 36.82 | 38.27 | 40.24 | 37.59 |
| Conditioned, seed 2027 | 34.44 | 35.29 | 37.04 | 38.34 | 40.25 | 37.73 |
| Conditioned, seed 2028 | 34.36 | 35.23 | 37.03 | 38.31 | 40.36 | 37.73 |
| Three-seed means: plain / conditioned | 34.43 / 34.24 | | | | | 37.79 / 37.68 |

- **The bar is missed, by a wide margin.** Seed 2026 scores 33.92 at raw against the 34.63 needed, 0.34 below the plain
  model with the same seed. Over three seeds, conditioning *loses* 0.19 dB at raw (the bar wanted +0.2), and 0.11 dB
  on the cleaner levels. It is behind the plain recipe for every seed, on test_mix and on each seed's own validation
  FOVs (by 0.12 to 0.51 dB). **By the rule, nothing ships:** `--condition noise` stays opt-in and supervised training's
  default stays `none`. <!-- q13-verdict: not-adopted -->
- **The network does use its condition.** On the seed-2026 model's validation FOVs (all five levels, 46 images each),
  telling it twice or half the measured noise costs up to 2.0 dB, mostly on the noisiest frames:

  | Validation, condition from | raw | avg2 | avg4 | avg8 | avg16 |
  |---|---|---|---|---|---|
  | 1× the measured σ (honest) | **34.40** | **35.89** | **37.32** | **38.81** | **40.77** |
  | 2× | 33.17 | 34.94 | 36.68 | 38.36 | 40.42 |
  | 0.5× | 32.45 | 34.44 | 36.39 | 38.34 | 40.74 |

  So the failure is not that the network ignores s. It learned to lean on it, but s most likely carries nothing the plain
  U-Net can't already read from the pixels within its 55 px view, and it brings the estimator's errors with it: as Q10 found, an
  image's σ̂ depends on its structure as much as on its noise, and a factor-2 error costs a dB.
- **What it teaches.** (1) **Seed spread is about 0.3 dB.** The plain all-level recipe ranges 34.26–34.55 at raw over
  three seeds, so single-run differences of a few tenths of a dB (several earlier verdicts rest on one seed) are within
  run-to-run noise. (2) **Q1's raw cost was partly bad luck.** Its seed-2026 run was the worst of the three: the
  three-seed mean puts the all-level recipe 0.30 dB below the raw-trained U-Net's single run (34.73), not 0.47.
  (3) Early stopping on 48 validation patches can cut a run off at epoch 33 that would have improved to 60 (Q5).

## Quality pass Q18: DORA against CARE and Noise2Void on public data

The first comparison with the tools biologists already use (brick 31, field validation), pre-registered in
[`PATHWAY.md`](../PATHWAY.md#q18-pre-registration-dora-against-care-and-noise2void-on-public-data-ext-bench) (commit
`be5228b`) before any of its code existed. Reproduce: `tools/fetch_ext.sh`, then install
`tools/experiments/requirements-careamics.txt` into a virtualenv and run
`CAREAMICS_PYTHON=VENV/bin/python tools/experiments/q18_ext.sh`.

**Data:** three public paired sets (CC BY 4.0). DeepBacs *E. coli* MreB (16-bit, 30 training pairs, 5 test) and
nucleoid (8-bit, 28 and 2), from Spahn et al., *Communications Biology* 2022. The ZeroCostDL4Mic CARE 2D example (float32,
22 and 2), from von Chamier et al., *Nature Communications* 2021. **Scoring:** CARE's protocol (Weigert et al., *Nature
Methods* 2018): the high-SNR reference normalized by its own 0.1st and 99.9th percentiles, every output matched to it
by least-squares scale and offset, and PSNR and SSIM after that, the noisy input included. **Baselines:** CAREamics 0.3.5
(the library behind the napari Noise2Void and CARE plugins), default 2D configurations, 64 px patches, batch 16, the
same step budget as DORA's matching recipe, on the same 4-core CPU.

| Test PSNR (dB) / SSIM, mean over each test split | MreB (5) | Nucleoid (2) | CARE 2D (2) | Mean |
|---|---|---|---|---|
| Noisy input | 21.67 / 0.368 | 27.39 / 0.808 | 19.28 / 0.461 | 22.78 |
| Bilateral filter | 21.75 / 0.381 | 27.53 / 0.823 | 19.30 / 0.469 | 22.86 |
| DORA out of the box: bundled synthetic model | 23.59 / 0.513 | 32.34 / 0.952 | 19.23 / 0.436 | 25.05 |
| DORA out of the box: FMD-trained U-Net (P4) | 26.10 / 0.758 | 33.50 / 0.971 | 18.91 / 0.385 | 26.17 |
| **DORA Noise2Void** (dilated, 26k parameters) | 25.83 / 0.697 | 33.71 / 0.961 | 19.30 / 0.467 | **26.28** |
| **CAREamics Noise2Void** (U-Net, 334k parameters) | **27.01** / 0.814 | **34.70** / 0.979 | 19.29 / 0.466 | **27.00** |
| **DORA supervised** (U-Net, 118k parameters) | **27.37** / 0.827 | **35.45** / 0.982 | **20.13** / 0.539 | **27.65** |
| **CAREamics CARE** (U-Net, 334k parameters) | 27.35 / 0.818 | 35.30 / 0.981 | 20.08 / 0.520 | **27.58** |

- **The bar is missed, on Noise2Void.** Averaged over the three sets, DORA supervised is **+0.07 dB** against CARE (the
  bar allowed −0.5) and DORA Noise2Void is **−0.72 dB** against CAREamics Noise2Void (also −0.5 allowed). **By the rule:
  not competitive.** Q12 (capacity and training budget) moves ahead of the lab pilot, and the README states the gap.
  <!-- q18-verdict: not-competitive -->
- **With ground truth, DORA matches CARE.** DORA's supervised U-Net is ahead on all three sets (by 0.02, 0.15 and
  0.05 dB, and on SSIM by 0.001–0.019), on the same CPU and budget, with a network a third the size. That's within
  noise, so the fair reading is parity, not a win. CARE stopped early under its default early stopping, after 9–13
  epochs; DORA's supervised runs stopped at 28–39.
- **Without ground truth, DORA's default is about 1 dB behind where Noise2Void works.** On the two DeepBacs sets,
  whose noise DORA's check finds independent between pixels (correlation −0.02 and −0.01), CAREamics Noise2Void is ahead
  by 1.18 and 0.99 dB. The likeliest cause is network size: DORA's default Noise2Void network is the 26k-parameter
  dilated stack, 12.6× smaller than CAREamics' U-Net. Other defaults differ too: masking 2% of pixels against 0.2%,
  holding out 20% of the training images against 8 patches, and predicting with the best checkpoint against the last.
  Which of these matters is untested (on FMD, a U-Net trained by Noise2Void lost at a 30-epoch budget: P4, Q2).
- **Where Noise2Void can't work, DORA says so.** On CARE 2D neither Noise2Void does anything (19.30 and 19.29 against
  19.28 untouched), while supervised training gains 0.8 dB. DORA's noise check finds its noise correlated between
  neighbouring pixels (0.58), from the noisy image alone, and tells the user to prefer supervised training or structured
  masking. CAREamics gives no such warning. (Structured blind spots weren't part of this pass.)
- **Out of the box, without training on these sets,** the FMD-trained U-Net beats DORA's own Noise2Void on MreB (26.10)
  and comes within 0.2 dB on nucleoid. But it falls below the untouched image on CARE 2D. The synthetic bundled model
  gains 1.9 and 5.0 dB on the DeepBacs sets.
- **Speed on this CPU** (not part of the bar):
  - **Training, Noise2Void:** DORA 2:33–2:56, CAREamics 187–230 s.
  - **Training, supervised:** DORA 2:49–4:04, CARE 76–92 s (it stops much earlier).
  - **Inference:** DORA about 0.27 s per 512² frame (`bench`), CAREamics about 0.5 s per 512² image in these runs.
- **What it doesn't show.** Three small test splits (5, 2 and 2 images, every image listed in the blocks below) and
  one seed per method; the Q13 seed spread was about 0.3 dB. Both tools ran their CPU defaults with an equal step
  budget, not the longer GPU training their authors used, so either could score higher with more training.

## Quality pass Q12: closing the self-supervised gap

Brick 33, the first pass of the road to state of the art, pre-registered in
[`PATHWAY.md`](../PATHWAY.md#q12-pre-registration-closing-the-self-supervised-gap-brick-33) (commit `1a16b2f`) before any
of its code existed. Reproduce: `tools/experiments/q12_n2v.sh`. **Question:** can DORA's Noise2Void close Q18's gap
(26.28 against CAREamics' 27.00 dB) and brick 32's contrast compression (MreB slope 0.75) with a bigger network, other
masking or a longer budget? **Selection** happened on validation images: the fifth of each training split a seed-2026
run holds out, scored with CARE's protocol. The pre-registered rule picked from the scores below automatically
(`tools/experiments/q12_n2v.sh`), and the test splits were scored once, at the end.

<!-- q12-selection -->
```text
step 1: network (mean validation PSNR over 3 sets, MreB validation slope)
dilated 26.777 0.74
unet16 27.177 0.92
unet32 27.070 0.91
chosen network: unet16
step 2: masking
unet16 27.177 0.92
unet16_m02 26.453 0.87
chosen masking: 2%
step 3: budget (1 of 3 winning runs ended at the 30-epoch cap)
budget step skipped (fewer than two runs at the cap)
final recipe: unet16
final arguments: --arch unet --features 16 --depth 2 --epochs 30
```
<!-- /q12-selection -->

| Test (PSNR dB; MreB slope / ratio error / spots real) | MreB | Nucleoid | CARE 2D | Mean | MreB fidelity |
|---|---|---|---|---|---|
| Today's default: dilated, 26k parameters (Q18) | 25.83 | 33.71 | 19.30 | 26.28 | 0.75 / 8.9% / 34% |
| **Q12's recipe: U-Net 16 → 64, 118k parameters, 2% masking, 30 × 50 steps** | **26.65** | **34.14** | 19.30 | **26.697** | **0.93 / 6.6%** / 41% |
| CAREamics Noise2Void (Q18) | 27.01 | 34.70 | 19.29 | 27.00 | 0.86 / 7.4% / 56% |
| **FMD guard** (test_mix raw; needs ≥ 31.48) | | | | | U-Net **31.21** (the default: 31.68) |

- **Not adopted, and the FMD guard decides it.** On FMD's raw frames the chosen U-Net stops early (best epoch 4 of 10)
  and scores 31.21 dB, 0.47 below the default. That is the same run as P4's U-Net Noise2Void, the problem Q2 already
  recorded. The bar itself is missed by 0.003 dB (26.697 against 26.70), which is inside run-to-run noise but still a
  miss. The "improved anyway" branch would have applied (+0.42 dB, slope up), but it too requires the guard. **By the
  rule, nothing ships:** `train --mode n2v` keeps the dilated network. <!-- q12-verdict: not-adopted -->
- **What the U-Net fixes, on the public sets.**
  - **The gap:** it closes about 60% of it (+0.42 of the 0.72 dB).
  - **Fidelity:** the slope goes from 0.75 to 0.93 (CAREamics: 0.86), and the ratio error from 8.9% to 6.6%, now lower
    than the raw frame's 7.1% and CAREamics' 7.4%.
  - **Spots:** 41% of its spots are real, up from 34% but short of CAREamics' 56%.
  - So intensities measured on it are trustworthy where the default's weren't.
- **What didn't help.**
  - **The 0.47M U-Net**, CAREamics' size, was slightly worse on validation (27.07 against 27.18). It stopped early
    (best epoch 9) on two of the three sets.
  - **CAREamics' 0.2% masking** was 0.7 dB worse in DORA's setup (26.45 against 27.18).
  - **The budget step** was skipped: only one of the three winning runs reached the 30-epoch cap.
- **What blocks the U-Net is its early stop under Noise2Void.** It stopped at epoch 9 on nucleoid, and at epoch 4 on
  FMD, where it then loses to the small network. Noise2Void validates on masked pixels against noisy values, a loss
  whose floor is the noise itself. Small real gains hide under it, so early stopping fires long before the denoising
  stops improving (P4, Q2, Q5). That is the next pass's target: how a U-Net trained by Noise2Void should decide when to
  stop.
  *Corrected by Q2 (below): on FMD the epoch was chosen by validation PSNR against clean images, not by the masked loss,
  and stopping early protected widefield; training longer on the loss gains on independent noise and loses on
  correlated noise.*

## Quality pass Q2: when a Noise2Void U-Net should stop

Brick 35, pre-registered in
[`PATHWAY.md`](../PATHWAY.md#q2-pre-registration-when-a-noise2void-u-net-should-stop-brick-35) (commit `74153da`) before
any of its code existed. Reproduce: `tools/experiments/q2_stop.sh` (after Q12's script). **Question:** Q12's U-Net lost
on FMD because, on FMD, training chose its epoch by validation PSNR against clean images, which jittered on 48 patches
and peaked at epoch 4. Does choosing by the masked Noise2Void loss over the full budget (B), or simply keeping the last
epoch (C), fix that without using ground truth?

| Validation PSNR (U-Net; choice) | MreB | Nucleoid | CARE 2D | FMD | Mean of 4 |
|---|---|---|---|---|---|
| A: today's rule (Q12's runs) | 26.79 | 34.73 | 20.01 | **31.66** | 28.297 |
| B: masked loss, all 30 epochs, best epoch | 26.79 | 34.91 | 20.01 | 31.51 | **28.305** |
| **C: B's run, last epoch** (chosen: within 0.05 dB, so the pre-registered tie-break) | **26.95** | **34.91** | 20.01 | 31.29 | 28.290 |

| Test (PSNR dB) | MreB | Nucleoid | CARE 2D | Public mean | MreB slope / ratio err / spots real | FMD raw (unrounded) | Confocal | Two-photon | Widefield |
|---|---|---|---|---|---|---|---|---|---|
| Today's default: dilated, rule A | 25.83 | 33.71 | 19.30 | 26.28 | 0.75 / 8.9% / 34% | 31.68 (31.6795) | 33.77 | 31.85 | 27.97 |
| Q12's U-Net, rule A | 26.65 | 34.14 | 19.30 | 26.697 | 0.93 / 6.6% / 41% | 31.21 | 32.99 | 31.40 | **27.98** |
| **U-Net, rule C** | **26.80** | **34.42** | 19.30 | **26.840** | **0.96 / 6.5% / 44%** | 31.48 (**31.4794**) | **33.83** | **32.42** | 26.29 |
| Dilated, rule C | 26.03 | 34.15 | 19.30 | 26.493 | 0.79 / 8.3% / 32% | 31.31 (31.3073) | 33.38 | 31.39 | 27.74 |
| CAREamics Noise2Void (Q18) | 27.01 | 34.70 | 19.29 | 27.00 | 0.86 / 7.4% / 56% | | | | |

- **Not adopted, by 0.0006 dB.** The U-Net under rule C clears the public bar (26.84 against 26.70) and the slope bar
  (0.96 against 0.90), but scores 31.4794 dB on FMD's raw test_mix, under the 31.48 guard (the default's unrounded
  31.6795 − 0.2 is 31.4795). The 2-decimal table shows 31.48, so the first run of the script declared "adopted";
  `fmd-eval --precise` was added after that, and the rule was applied to the unrounded value, as Q12 compared its
  26.697 to 26.70. The rule-only branch fails too: the dilated network under rule C gains 0.21 dB on the public sets
  but loses 0.37 dB on FMD. **Nothing ships:** `train --mode n2v` keeps the dilated network, rule A and patience 6.
  <!-- q2-verdict: not-adopted -->
- **Q12's diagnosis was wrong, and this is the finding of the pass.** Training longer on the masked loss helps where
  the noise is independent from pixel to pixel and hurts where it isn't:
  - **Independent noise:** confocal +0.84 dB and two-photon +1.02 for the U-Net, and +0.14 on the public sets.
    MreB's slope rises to 0.96 (CAREamics: 0.86), the most faithful self-supervised result DORA has. The U-Net is now
    0.16 dB behind CAREamics' Noise2Void.
  - **Widefield, whose noise is correlated (0.58, P2):** the U-Net drops from 27.98 to 26.29 dB, below the bilateral
    filter (26.53). The dilated network drops too (27.97 to 27.74).
  - On FMD the masked loss kept falling to the end (0.00475 at epoch 4, 0.00407 at 30) while validation PSNR fell
    from 25.56 to 24.42. With correlated noise the blind spot doesn't hide the noise: a pixel's neighbours predict it,
    so a longer run learns to reproduce it, and the loss counts that as progress. So epoch 4 wasn't a symptom of a
    noisy stopping signal; it was ground truth stopping the network before it learned widefield's noise.
- **What fixes widefield is routing, not stopping.** DORA already has the tool: the noise check flags correlated
  images (P3), and routing them to a structured-blind-spot network took plain Noise2Void from 31.68 to 32.97 dB. The
  next pass (Q19) pre-registers the U-Net under rule C with that routing.
- **Disclosed after the verdict.** While checking the near-tie, B's FMD test score was also computed: 31.60. Its public
  scores follow from the runs (MreB is Q12's epoch-22 weights, 26.65; nucleoid and CARE 2D are C's, since their best
  epoch was the last), mean 26.79 and slope 0.93. So B would have passed all three. It lost the pre-registered
  tie-break to C by 0.015 dB on validation, and that is final; the number changes nothing here. It does show a
  weakness of the rule: averaging four sets let C's 0.37 dB validation loss on FMD hide behind small public-set gains.
  Q19's rule adds a per-set floor on validation.

## Quality pass Q19: the U-Net with routing

Brick 37, pre-registered in
[`PATHWAY.md`](../PATHWAY.md#q19-pre-registration-the-u-net-with-routing-brick-37) (commit `02496b1`) before any of its
code existed. Reproduce: `tools/experiments/q19_routed.sh` (after P3's script). **Question:** Q2 found the U-Net
under rule C better on independent noise and worse on widefield's correlated noise. Does routing each image by DORA's
noise check (P3's design 2) keep the gains and avoid the loss?

- **Guard 1 held on validation.** The noise check routes all 46 validation FOVs by their ground truth (widefield
  0.559–0.574, confocal and two-photon 0.266 at most), so the threshold stays at 0.4, frozen before test.
- **The correlated network stayed P3's.** Widefield validation PSNR: P3's dilated diamond-2 network 32.17 dB, the U-Net
  with diamond-2 32.19, inside the 0.05 dB margin, so the pre-registered tie-break kept P3's. Routing sent exactly the
  17 widefield validation FOVs and the 12 widefield test images to it.

| Test | FMD all (unrounded) | Confocal | Two-photon | Widefield | MreB | Nucleoid | CARE 2D | Public mean | MreB slope |
|---|---|---|---|---|---|---|---|---|---|
| Bar | ≥ 33.17 | ≥ 33.99 | ≥ 32.36 | ≥ 31.66 | ≥ 25.73 | ≥ 33.61 | ≥ 19.20 | ≥ 26.70 | ≥ 0.90 |
| P3's routed pair (dilated + dilated) | 32.97 | 34.09 | 32.46 | 31.76 | | | | | |
| Today's Noise2Void default (Q18) | 31.68 | 33.77 | 31.85 | 27.97 | 25.83 | 33.71 | 19.30 | 26.28 | 0.75 |
| **Q19: U-Net (rule C) + P3's correlated network, routed** | **33.2439** | **34.45** | **32.86** | 31.76 | **26.80** | **34.42** | 19.12 | **26.780** | **0.96** |

- **Not adopted, by one floor.** Every bar is met except CARE 2D's: 19.12 dB against the 19.20 floor (today's 19.30 −
  0.1). <!-- q19-verdict: not-adopted --> By Q19's own rule nothing shipped. **Amended by Q20 (below):** the owner
  dropped CARE 2D's floor after seeing this result, and the routed design became the Noise2Void default.
- **Why CARE 2D fails, and how much that means.** All 22 of its training images and both test images are flagged as
  correlated (0.58), so CARE 2D is scored entirely by the structured-blind-spot network. Today's plain network leaves
  those images almost untouched (19.30 against 19.28 for the noisy input), while the structured one changes them and
  lands 0.16 dB below the noisy input. Two test images, and references that don't match their inputs (brick 32: the
  untouched image already has slope 0.75 and a 31% ratio error against its reference), make this a weak set to decide
  on; but the floor was pre-registered, so the verdict stands. The U-Net itself isn't involved there.
- **What the pass shows.** On FMD, routing keeps every U-Net gain and none of its loss: **33.24 dB without any ground
  truth, the best self-supervised result DORA has**, 0.27 dB above P3's routed pair and 0.51 dB below supervised
  training (33.75). Confocal +0.36 and two-photon +0.40 over P3's pair; widefield unchanged (the same network). On the
  public sets the U-Net's numbers are Q2's (no image there is called correlated except CARE 2D's), 0.22 dB behind
  CAREamics' Noise2Void on average, with the most faithful intensities of any self-supervised result (MreB slope 0.96).

## Q20: CARE 2D reported without a floor (owner decision, after Q19)

- **Decided by the owner on 2026-11-26, after Q19's results were known.** This is a post-hoc change to a gate, and it
  is recorded as one: Q19's verdict above stays "not adopted" under its pre-registered rule.
- **The decision:** CARE 2D stays in every table and in the public-set mean, but no longer has a per-set floor of its
  own. **The reason**, from evidence recorded before Q19: its two test images' references don't match their inputs
  (brick 32: the untouched image already has slope 0.75 and a 31% ratio error against its reference), and every method
  scores 19.1–20.1 dB there (noisy input 19.28, bilateral filter 19.30, today's default 19.30). A 0.08 dB miss on
  that set can't tell methods apart.
- **Q19's rule, re-applied without that floor:** FMD 33.2439 ≥ 33.17 with every microscope type above its floor, public
  mean 26.78 ≥ 26.70 (CARE 2D's 19.12 included), MreB slope 0.96 ≥ 0.90, MreB and nucleoid above theirs.
  **Adopted.** <!-- q20-verdict: adopted -->
- **What ships, as Q19 pre-registered it:** `train --mode n2v` routes by the noise check by default
  (`RoutedNoise2Void`). Images it calls independent train the U-Net under Q2's rule C; images it calls correlated train
  P3's dilated network with diamond-2 blind spots. A set of one kind gives one weights file; a mixed set gives two
  (`w.bin` and `w.correlated.bin`), the second for `denoise --weights-correlated`. `--route off`, or any explicit recipe
  option (`--arch`, `--select`, `--struct`, `--subset`, …), trains one network with Q2's single-network defaults, so
  earlier experiment scripts mean what they meant. Gate 37 checks the default against this verdict.
- **Not changed:** the Godot app's in-app adaptation still adapts the one loaded network; supervised training is
  untouched. By Q19's pre-registration the lab pilot is now unblocked.

## The self-supervised scoreboard (brick 38)

Pre-registered in
[`PATHWAY.md`](../PATHWAY.md#scoreboard-pre-registration-doras-self-supervised-default-against-careamics-brick-38)
(commit `f91afa8`) before any of its code existed. A measurement, not an adoption pass: nothing ships from it, and its
reading only orders the next bricks. Reproduce: `tools/experiments/scoreboard.sh` (needs `tools/fetch_ext.sh
mdc25-tribolium biosr-ccps` and a CAREamics venv). **Question:** with every method given the same CPU budget (30 × 50
steps, batch 16, 64 px patches, seed 2026), how does DORA's shipped Noise2Void default (`train --mode n2v`, routed by the
noise check since Q20) compare with CAREamics 0.3.5 Noise2Void and N2V2 on every benchmark DORA can score here?

| Set (test images) | Noisy | Bilateral | **DORA default** | CAREamics N2V | CAREamics N2V2 | DORA − better | Reading |
|---|---|---|---|---|---|---|---|
| FMD raw test_mix (48) | 27.22 | 30.22 | **33.24** | 31.48 | 31.44 | **+1.76** | competitive |
| DeepBacs MreB (5) | 21.67 | 21.75 | 26.80 | 27.01 | 27.04 | −0.24 | competitive |
| DeepBacs nucleoid (2) | 27.39 | 27.53 | 34.42 | 34.70 | 34.58 | −0.28 | competitive |
| MDC25 Tribolium, 2D slices (4,000) | 17.78 | 17.82 | **18.38** | 17.77 | 18.26 | **+0.12** | competitive |
| BioSR+ CCPs, raw SIM frames (576) | 22.52 | 25.28 | 28.82 | 28.89 | 28.95 | −0.13 | competitive |
| CARE 2D (2), reported only (Q20) | 19.28 | 19.30 | 19.12 | 19.29 | 19.35 | −0.23 | competitive |

PSNR in dB, unrounded in the summary block below. FMD keeps its own protocol (8-bit, raw test_mix); the others use CARE's
(reference normalized by its percentiles, output matched by least squares). CAREamics Noise2Void on MreB, nucleoid and
CARE 2D is Q18's run (same script and protocol); everything else was run for this brick.

- **The pre-registered reading.** DORA is within 0.3 dB of the better CAREamics variant on all five sets with
  references (and on CARE 2D), so no targeted quality pass is triggered. <!-- sb-next-pass: none --> CAREamics' N2V2
  beats its Noise2Void by 0.3 dB or more on one of the five (Tribolium, +0.49), not two, so **Noise2Noise from
  neighbouring frames goes first in brick 39**, ahead of N2V2. <!-- sb-next-brick: noise2noise -->
- **Later (brick 44, added after its runs; this reading stands as recorded):** with three seeds (part B) the 0.3 dB
  claim holds as an interval on FMD (+1.45 dB) and Tribolium only; MreB, the nucleoid set and the pits are unresolved,
  and none reads behind. With CAREamics run as its documentation says (part C, seed 2026), MreB reads behind
  (−0.46 dB) and the nucleoid set competitive (−0.18); FMD, Tribolium and the pits couldn't be run that way within
  4 hours on this CPU. See [brick 44](#pre-pilot-safety-and-credibility-brick-44).
- **FMD: DORA leads by 1.76 dB at this budget.** Most of it is widefield (31.76 against 27.20 and 28.06), whose
  correlated noise a plain blind spot can't remove; DORA routes those 12 images to its structured-blind-spot network.
  DORA is also ahead on confocal (+0.99) and two-photon (+0.63, both against N2V). This is a comparison at equal, small
  CPU budgets with one seed, not against CAREamics trained as its authors would on a GPU.
- **The fresh default runs reproduce Q19 exactly** (FMD 33.2439, MreB 26.80, nucleoid 34.42, CARE 2D 19.12): `train
  --mode n2v` trains what Q19 measured.
- **Tribolium: DORA's noise check calls all 32,000 training slices correlated**, so the routed default trains only the
  structured-blind-spot network there. That network scores best of the three (18.38); CAREamics' plain Noise2Void doesn't
  improve on the noisy input at all (17.77 against 17.78), as on FMD's widefield and CARE 2D, while N2V2 gains 0.47 dB. That
  is consistent with noise that really is correlated between neighbouring pixels, not proof of it: a post-hoc diagnostic
  (the unrouted U-Net, and the reference-based noise correlation along each axis, background and nuclei separately) follows,
  outside this pre-registered reading.
- **BioSR+: behind at low signal, ahead at high.** DORA trails N2V2 by 0.75 dB at signal level 1 and by 0.33 at level 2,
  is within 0.06 dB at level 4, and is ahead from level 5 on (0.13 dB at level 8) (per-level lines in the summary). The noise check calls all
  2,880 training frames independent, so DORA's U-Net does this set on its own.
- **Fidelity on MreB:** DORA keeps intensities most faithfully (slope 0.96 against 0.86 and 0.93), but fewer of the spots
  it shows are real (43.9% against 56.2% and 64.3%); N2V2 finds the fewest reference spots (35.5%).
- **Training time:** DORA 146–321 s per set, CAREamics 187–326 s, on the same 4-core CPU. DORA's longest is FMD (two
  networks), and it overlapped a test build on this shared machine, so it is if anything overstated.
- **Not scored, as stated in advance:** the 2024 challenge sets (the organisers hold the references) and DeepCAD-RT (no
  frame-aligned reference; **corrected after the run**: that reason was wrong, see
  [the alignment check](#before-brick-40-are-deepcad-rts-high-snr-movies-frame-aligned-references), and both DeepCAD-RT pairs
  here are aligned references). **One deviation:** the pre-registration said the script would take Planaria and the other four
  BioSR+ structures once downloaded; it doesn't yet, because each needs a split rule like Tribolium's and BioSR+ CCPs',
  which would have to be fixed in advance too. The first run's reading step failed on an awk syntax error (fixed in
  `tools/experiments/scoreboard_reading.awk`, which gate 38 also uses); no score was computed differently.

## After brick 38: why the noise check flags every Tribolium slice (post-hoc diagnostic)

Added after brick 38 was recorded, outside its pre-registered reading, to answer one question: does DORA's noise check
flag all 32,000 Tribolium training slices because their noise really is correlated, or because 64 × 64 slices are too
small to judge? Two measurements, both reproduced by gate 38:

- **The real noise correlation, from the references** (`dora-bio noise-residual`): per pair, the reference is matched to
  the noisy image by least squares and the residual (noisy − matched reference) / √reference is correlated with its
  neighbours, separately in background, bright interiors and edges. FMD's microscope types are the known references.

| Test pairs | Right 1 | Down 1 | Right 2 | Down 2 | Blind check (noisy image only) |
|---|---|---|---|---|---|
| FMD confocal (20) | 0.060 | 0.009 | 0.008 | 0.005 | 0 of 20 correlated |
| FMD two-photon (16) | 0.054 | 0.002 | 0.002 | 0.001 | 0 of 16 correlated |
| FMD widefield (12) | 0.618 | 0.604 | 0.199 | 0.171 | 12 of 12 correlated |
| **MDC25 Tribolium (4,000)** | **0.175** | **0.749** | −0.040 | **0.300** | **4,000 of 4,000 correlated** (median estimates 0.198 right, 0.728 down) |

- **Tribolium's noise is correlated, along one axis.** Neighbours one row apart correlate at 0.75 and two rows apart at
  0.30; along a row it is 0.21 and then nothing. The same holds in background, nuclear interiors and edges (0.75–0.76
  down everywhere), so it is not a noisy image misaligned with its reference, which would show up mainly at edges and
  along both axes. Widefield's correlation, by contrast, is the same along both axes.
- **The blind check measured it correctly.** Its own estimates from the noisy slices alone (0.73 down, 0.20 right)
  agree with the reference-based values, so the routing is not a small-patch false trigger. Which physical scan axis
  the image's vertical axis was in the original acquisition isn't recorded with the data here (the Zenodo record defers
  to the CARE paper and the original Edmond dataset), so this table says only that the correlation runs along the
  stored images' columns. The owner quotes Weigert et al. 2018 and its Supplementary Information: acquisition "on a
  Zeiss LSM 710 NLO Multiphoton Laser Scanning Microscope". That couldn't be checked from this environment (the paper and
  the Edmond record are blocked here), and downstream mirrors disagree (one calls the set confocal, another light-sheet),
  so the cause of the correlation (for example the detector's response along the fast scan axis) stays unconfirmed.
- **The unrouted U-Net confirms it.** Q20's independent-noise recipe (U-Net 16/2, rule C) trained on every slice with
  `--route off` scores **17.80 dB**, no better than the noisy input (17.78) and level with CAREamics' plain Noise2Void
  (17.77). The routed default's structured network scores 18.38 and CAREamics N2V2 18.26.

| Tribolium test (4,000 slices) | PSNR (dB) | Gain over noisy |
|---|---|---|
| Noisy input | 17.78 | |
| CAREamics Noise2Void | 17.77 | −0.01 |
| DORA U-Net, unrouted (this diagnostic) | 17.80 | +0.01 |
| CAREamics N2V2 | 18.26 | +0.47 |
| **DORA default, routed to the structured network** | **18.38** | **+0.60** |

- **What follows.** No size guard or stack pooling is needed for this set: the router chose the right network. Because
  the correlation is anisotropic and DORA's diamond-2 footprint hides neighbours in every direction, a footprint shaped
  to the measured correlation (taller than it is wide) is a candidate quality pass, to be chosen on validation data.
  Every method gains less than 1 dB here: single 64 × 64 slices of very low-exposure 3D data are hard without context,
  which stage 3's neighbouring-slice input is meant to add.

## Before brick 40: are DeepCAD-RT's high-SNR movies frame-aligned references?

Measured before brick 40's pre-registration, to decide whether its motile time-lapses can be scored against a reference.
**This corrects an earlier statement.** Brick 34's notes and brick 38's pre-registration said DeepCAD-RT's high-SNR movie
"is not a frame-aligned reference", because blurred matched frames correlated barely more than frames 50 apart. That test
was flawed: in these movies most of the signal is static anatomy, which correlates at any time lag, so it can't tell an
aligned pair from a misaligned one.

- **The sweep** (`tools/experiments/align_sweep.py`, run with the CAREamics venv's Python; not gate-reproduced, it takes
  minutes per movie): blur both movies, then correlate low-SNR frames t with high-SNR frames t + Δt moved by (Δx, Δy), for
  Δt ∈ −2…2 and Δx, Δy ∈ −5…5 px, on the shared interior only, in an early, a middle and a late block of 32 frames. With
  `--dynamic 64` each pixel's mean over about 64 frames is subtracted first, so only what changes in time is compared.
- **Both pairs are synchronised with no spatial offset.** On the time-varying signal, (Δt, Δx, Δy) = (0, 0, 0) is the best
  or tied-best offset in every block, frames 50 apart correlate at about zero or below, and the best neighbouring
  whole-pixel shift scores lower, so no sub-pixel offset is hiding. The raw test's Δt = −1 for the neutrophils is a tie
  at the third decimal with Δt = 0, from the static background.

<!-- align-zebrafish -->
```text
 block  best (dt,dx,dy)   corr   zero   t+50   2nd best shift   corr
dynamic: each pixel's mean over ~64 frames around the block subtracted from both movies
   100        (0, 0, 0)  0.248  0.248 -0.071        (0, 0, 1)  0.245
  3477       (0, 2, -1)  0.026  0.025  0.001       (0, 1, -1)  0.026
  6823        (0, 0, 0)  0.062  0.062 -0.001        (0, 1, 0)  0.062
```
<!-- /align-zebrafish -->

<!-- align-neutrophils -->
```text
02_neutrophil_0.465umPerPixel_512x512x5706_lowSNR.tif: 5706 frames of 512x512, 8 frames per block, blur sigma 2.0
 block  best (dt,dx,dy)   corr   zero   t+50   2nd best shift   corr
   100       (-1, 0, 0)  0.919  0.919  0.871      (-1, -1, 0)  0.907
  2853       (-1, 0, 0)  0.894  0.894  0.846      (-1, -1, 0)  0.882
  5598        (0, 0, 0)  0.884  0.884  0.846       (0, -1, 0)  0.874
 block  best (dt,dx,dy)   corr   zero   t+50   2nd best shift   corr
dynamic: each pixel's mean over ~64 frames around the block subtracted from both movies
   100        (0, 0, 0)  0.264  0.264 -0.070       (0, -1, 0)  0.254
  2853        (0, 0, 0)  0.119  0.119 -0.061       (0, -1, 0)  0.114
  5574        (0, 0, 0)  0.106  0.106 -0.030        (0, 0, 1)  0.101
```
<!-- /align-neutrophils -->

- **Their noise is close to independent**, per the reference residual (blocks `diag-residual-zebrafish` and
  `diag-residual-neutrophils` below, gate-reproduced with the data): about 0 along both axes in background, interiors and
  edges, and the blind check calls none of 24 sampled frames correlated (both show a slight negative horizontal
  correlation, −0.12 to −0.13 in the blind estimate, probably from the readout). So DORA's router will send these frames
  to the U-Net, and the residual has no edge structure, as misalignment would leave.
- **What this changes.** DeepCAD-RT can be scored against its high-SNR movies, pixel for pixel. Brick 38's reading is
  unaffected (it counted the five sets it scored), but its "not scored" reason for DeepCAD-RT was wrong, and brick 40
  can use both pairs as reference-scored time-lapses: the zebrafish (calcium transients, mostly still) and the neutrophils
  (motile). Pair 02 of the neutrophil record was fetched as its own manifest entry (`deepcad-neutrophils-02`, 5.6 GiB,
  SHA-256 pinned) to fit the disk.

## Time-lapse modes on real data (brick 40, Track A)

Pre-registered in PATHWAY.md (commit `da40edd`) before any of its code existed; run by `tools/experiments/timelapse.sh`.
Four arms on the same U-Net (16 base features, depth 2) under Q2's rule C, one matched budget (60 × 50 steps, batch 16,
64 px patches, seed 2026, CPU), on two DeepCAD-RT two-photon movies scored frame by frame against their aligned
high-SNR movies (CARE's protocol per frame). Training frames 0–1199, validation 1210–1359 (one patch source per
interior frame, the same 48 frames and positions for every arm), test 1370–1669; on the neutrophils also a late block
5000–5299, reported only. Every block is a standalone sequence, reflected at its own ends.

- **A1** single-frame Noise2Void (today's default network and rule); **A2** one-sided Noise2Noise (t → t + 1 and back);
  **A3** the 3-frame spatiotemporal blind spot; **A4** skip-centre Noise2Noise, built in this brick (input t − 1 and
  t + 1, never t; output their mean minus a correction; weights format 5).
- **Routing parity:** the noise check called 0 of 1,200 training frames correlated on both movies (A1's and A3's logs),
  so every Noise2Void arm is the U-Net the routed default would have trained; no deviation.

**Test block 1370–1669 (the only block the rule reads)** and the neutrophils' late block. PSNR and SSIM are means over
the block's frames; "dynamic" and "steady" are PSNR over each frame's top 10% of change (PATHWAY.md); slope and ratio
error are brick 32's, per frame; the gain over A1 is in brackets.

| Movie, block | Arm | PSNR | SSIM | Dynamic | Steady | Slope | Converged | Train min |
|---|---|---|---|---|---|---|---|---|
| Zebrafish, test | noisy input | 16.81 | 0.068 | 13.32 | 13.27 | 0.18 | | |
| | A1 | 16.85 | 0.068 | 13.36 | 13.31 | 0.44 | yes | 7.1 |
| | A2 | 17.46 (+0.61) | 0.091 | 13.88 (+0.53) | 13.88 | 2.34 | yes | 6.9 |
| | A3 | 16.90 (+0.05) | 0.069 | 13.40 (+0.04) | 13.35 | 0.58 | **no** (1.27%) | 7.1 |
| | A4 | **17.57 (+0.71)** | 0.097 | 13.95 (+0.60) | 13.95 | 2.45 | yes | 7.0 |
| | A3, 180 epochs (post-hoc diagnostic) | 16.89 | 0.069 | 13.39 | 13.34 | 0.57 | yes | 20.3 |
| Neutrophils, test | noisy input | 19.61 | 0.236 | 13.65 | 13.23 | 0.32 | | |
| | A1 | 20.66 | 0.236 | 15.04 | 14.72 | 1.06 | yes | 6.8 |
| | A2 | 21.64 (+0.98) | 0.315 | 15.71 (+0.67) | 15.43 | 1.75 | yes | 6.7 |
| | A3 | 21.26 (+0.60) | 0.269 | 15.60 (+0.56) | 15.32 | 1.18 | yes | 6.6 |
| | A4 | **21.90 (+1.24)** | 0.327 | 15.96 (+0.93) | 15.71 | 1.80 | yes | 6.8 |
| Neutrophils, late (reported only) | noisy input | 19.46 | 0.215 | 13.52 | 13.12 | 0.29 | | |
| | A1 | 20.33 | 0.217 | 14.71 | 14.41 | 1.10 | | |
| | A2 | 21.17 (+0.84) | 0.276 | 15.32 | 15.08 | 1.88 | | |
| | A3 | 20.80 (+0.47) | 0.237 | 15.18 | 14.94 | 1.21 | | |
| | A4 | 21.40 (+1.07) | 0.287 | 15.55 | 15.32 | 1.98 | | |

The summary the rule reads (`timelapse.sh`, 4 decimals; `run <movie> <block> <arm> <PSNR> <SSIM> <dynamic> <steady>
<slope> <ratio-err> <found> <real> <converged> <train-min>`) and the pre-registered reading of it
(`tools/experiments/timelapse_reading.awk`; gate 40 recomputes it):

<!-- tl-summary -->
```text
noisy zebrafish test 16.8128 0.0677 13.3206 13.2669 0.176 0.078 0.000 NaN
run zebrafish test A1 16.8517 0.0680 13.3571 13.3070 0.444 0.058 0.000 NaN 1 7.1
run zebrafish test A2 17.4634 0.0907 13.8845 13.8790 2.341 0.147 0.000 0.000 1 6.9
run zebrafish test A3 16.8992 0.0689 13.3998 13.3539 0.583 0.048 0.000 0.000 0 7.1
run zebrafish test A4 17.5654 0.0969 13.9538 13.9528 2.451 0.145 0.000 0.000 1 7.0
run zebrafish test A3_long 16.8885 0.0686 13.3883 13.3414 0.566 0.050 0.000 0.000 1 20.3
noisy neutrophils test 19.6117 0.2363 13.6505 13.2316 0.323 0.161 0.041 0.690
run neutrophils test A1 20.6615 0.2363 15.0372 14.7191 1.055 0.083 0.091 0.374 1 6.8
run neutrophils test A2 21.6412 0.3147 15.7054 15.4285 1.745 0.210 0.129 0.666 1 6.7
run neutrophils test A3 21.2606 0.2686 15.5962 15.3236 1.183 0.079 0.169 0.520 1 6.6
run neutrophils test A4 21.9035 0.3266 15.9623 15.7089 1.803 0.210 0.177 0.712 1 6.8
noisy neutrophils late 19.4603 0.2150 13.5155 13.1236 0.294 0.169 0.011 0.740
run neutrophils late A1 20.3296 0.2173 14.7072 14.4142 1.100 0.089 0.066 0.368 1 6.8
run neutrophils late A2 21.1716 0.2757 15.3217 15.0761 1.883 0.247 0.101 0.638 1 6.7
run neutrophils late A3 20.7994 0.2372 15.1838 14.9364 1.209 0.086 0.130 0.498 1 6.6
run neutrophils late A4 21.4000 0.2865 15.5495 15.3249 1.981 0.257 0.142 0.690 1 6.8
```
<!-- /tl-summary -->

<!-- tl-reading -->
```text
arm A2: qualifies (mean test PSNR 19.5523)
arm A3: fails: zebrafish PSNR +0.0475 < +0.5; (mean test PSNR 19.0799)
arm A4: qualifies (mean test PSNR 19.7345)
adopted: A4
```
<!-- /tl-reading -->

**The pre-registered reading: A4 adopted** <!-- tl-adopted: skip-centre -->. A2 also qualifies; A3 fails on the
zebrafish (+0.05 dB against the +0.5 dB bar; +0.60 on the neutrophils). Every arm gains more on the motile movie than
on the mostly still one (A2 +0.37, A3 +0.55, A4 +0.53 dB more), and the late block keeps the order. A3 tripped the
pre-registered non-convergence flag on the zebrafish; the pre-registered post-hoc run at three times the budget lowered
its validation loss (0.01013 → 0.00988) but not its test score (16.90 → 16.89), so undertraining is not why it fails.
(The first summary marked that long run "not converged" because the script compared epochs 50 and 60 of its log; it
now compares a run's own last ten epochs. Only that row changed.)

### After the run: could the guards see what they guard? (post hoc; the owner's veto)

Two of the three guards looked uninformative on this data: the raw noisy input, proportional to the truth by
construction, scored slopes of 0.18 and 0.32, and every row's dynamic-pixel PSNR sat 3.5–6 dB below its whole-frame
PSNR. So before the default was locked, the owner asked for four readouts (`dora-bio seq-diagnose`,
`SequenceDiagnostics.cs`; not part of the pre-registered reading, added after it was known). They use the one property
of this data that doesn't depend on trusting the noisy reference pixel by pixel: the two movies' noises are
independent.

<!-- diag-tl-zebrafish -->
```text
🔬 frames 1370-1669 of 01_ZebrafishOT_GCaMP6s_492x492x6955_lowSNR.tif against 01_ZebrafishOT_GCaMP6s_492x492x6955_highSNR.tif (post hoc, after brick 40)
mask audit, low- vs high-SNR signed change: dynamic -0.020 in its mask, -0.012 over all pixels; first difference -0.019 in its mask, -0.012 over all pixels
shared change, noisy input vs reference, raw units, all pixels: midpoint -0.0412 ± 0.0002, first difference -0.0411 ± 0.0002 (jackknife over 10 frame chunks)
          change  mean-slope  mean-ratio-err  tile-slope  tile-ratio-err  transients-kept (se)  motion-kept (se)  gain-jitter-dB  flicker  trace-corr
noisy     0.0000       0.855           0.032       0.992           0.018         1.000 (0.000)     1.000 (0.000)           0.000    0.002       0.074
A1        0.0964       0.772           0.052       0.952           0.059         0.219 (0.003)     0.218 (0.002)           0.000    0.002       0.080
A2        0.1029       0.918           0.035       0.977           0.058        -0.001 (0.000)    -0.002 (0.000)           0.000    0.004       0.092
A3        0.0984       0.755           0.054       0.932           0.047         0.125 (0.002)     0.124 (0.001)           0.001    0.004       0.086
A4        0.1038       0.951           0.023       1.002           0.038        -0.000 (0.000)    -0.001 (0.000)           0.105    0.064       0.061
```
<!-- /diag-tl-zebrafish -->

<!-- diag-tl-neutrophils -->
```text
🔬 frames 1370-1669 of 02_neutrophil_0.465umPerPixel_512x512x5706_lowSNR.tif against 02_neutrophil_0.465umPerPixel_512x512x5706_highSNR.tif (post hoc, after brick 40)
mask audit, low- vs high-SNR signed change: dynamic 0.007 in its mask, 0.001 over all pixels; first difference 0.011 in its mask, 0.003 over all pixels
shared change, noisy input vs reference, raw units, all pixels: midpoint -0.0237 ± 0.0003, first difference -0.0232 ± 0.0005 (jackknife over 10 frame chunks)
          change  mean-slope  mean-ratio-err  tile-slope  tile-ratio-err  transients-kept (se)  motion-kept (se)  gain-jitter-dB  flicker  trace-corr
noisy     0.0000       0.962           0.023       1.031           0.024         1.000 (0.000)     1.000 (0.000)           0.000    0.001       0.529
A1        0.0852       0.973           0.059       0.997           0.096         0.197 (0.006)     0.196 (0.007)           0.001    0.004       0.525
A2        0.0829       1.104           0.036       1.052           0.045        -0.002 (0.006)    -0.009 (0.010)           0.001    0.001       0.542
A3        0.0859       1.015           0.050       1.018           0.079         0.144 (0.002)     0.142 (0.003)           0.017    0.015       0.586
A4        0.0865       1.090           0.031       1.037           0.032        -0.000 (0.004)    -0.006 (0.004)           0.044    0.023       0.556
```
<!-- /diag-tl-neutrophils -->

1. **The dynamic mask held essentially no real change.** Inside it, the low- and high-SNR movies' signed changes
   correlate at −0.020 (zebrafish) and 0.007 (neutrophils): at the scale of single frames both movies' changes are
   almost all noise, so the dynamic guard was scoring reference noise.
2. **Proportionality: the per-frame slopes were an artifact, and A4 is as proportional as the raw input.** On the
   block's time averages, brick 32's slope moves the raw input from 0.18 / 0.32 to 0.86 / 0.96. Brick 32 takes each
   image's background and scale from single pixels' 0.1st and 99.9th percentiles, which residual noise moves; with
   them taken from 16 px tile means instead (`tile-slope`), raw reads 0.99 / 1.03 and A4 1.00 / 1.04, with the lowest
   tile ratio error of the four arms (3.8% / 3.2%). A synthetic test reproduces the artifact (the exact truth reads 1.49
   by pixel percentiles, 1.00 by tiles, and a square-root compression still reads well below 1). This weakness applies
   to every brick 32 slope measured against a noisy reference; parked as Q26.
3. **A4 flickers; no other arm does.** One least-squares match for the whole block fits A4 0.105 / 0.044 dB worse than
   one per frame (A1 and A2: at most 0.001); its frame means drift by 6.4% / 2.3% of the reference's 1st–99th
   percentile range from frame to frame (A1 and A2: at most 0.4%; the raw input 0.2% / 0.1%), and its tile traces
   correlate least with the reference's on the zebrafish. A 6% frame-to-frame gain error would corrupt calcium ΔF/F
   traces. Untested guess at the mechanism: A4's output is mapped back with frame t's percentile map, taken from a very
   noisy frame, while its input frames used their own maps; the other arms map in and out with the same map, so that
   map's noise cancels. Parked as Q25.
4. **What the arms keep of frame-specific change: not interpretable on this data.** The retention ratios divide by the
   change the noisy input shares with the reference, and that shared change is **negative on both movies**: −0.0412 ±
   0.0002 (zebrafish) and −0.0237 ± 0.0003 (neutrophils) for midpoint changes in raw units, jackknife over 10 frame
   chunks, although near zero in the √-blurred domain (readout 1). So the two movies' frame-to-frame changes are
   anti-correlated, which real transients can't produce. A timing offset of about a frame between the movies, or an
   interleaved acquisition, would give that sign; it is unexplained. The ratios (A2 and A4 about 0, A1 about 0.2, A3
   about 0.13, all with small standard errors) say only what share of that anti-correlated component each arm carries,
   not how much real transient signal it keeps. Every arm changes the image by about the same amount (RMS 8–10% of the
   frame's range), so A1 did denoise; the zebrafish reference is noisy enough to cap every arm near 17.5 dB.

**Owner decision (2026-11-27, post hoc, disclosed): A4 is not made the default.** By the veto rule set before the
readouts were seen, A4 would ship only if (a) its time-averaged proportionality held, (b) it showed no frame-to-frame
gain flicker and (c) it smeared no verified motion against A1. (a) holds; (b) fails; (c) can't be checked: no
verified-motion mask exists on this data, and readout 4 is uninterpretable. The veto rests on (b). A2 isn't promoted in
its place: it doesn't flicker, but whether it smears can't be checked either, and choosing it now would be a new decision
rather than the rule's. So `train --data STACK` with neither `--mode` nor `--frames` still refuses and
asks for a mode <!-- tl-default: none -->; `--mode skip-centre`, `--mode n2n` and `--frames 3` stay opt-in.

<!-- tl-veto -->
```text
pre-registered reading: adopted A4 (skip-centre)
post-hoc readouts: (a) time-averaged tile slope 1.00 / 1.04, ratio error 3.8% / 3.2%: holds
                   (b) gain jitter 0.105 / 0.044 dB, flicker 6.4% / 2.3% (A1, A2 <= 0.4%): fails
                   (c) no verified-motion mask exists; shared change anti-correlated on both movies: not checkable
shipped default: none (owner decision 2026-11-27)
```
<!-- /tl-veto -->

**Known weaknesses.** One seed (spread about 0.3 dB; A4's lead over A2 is 0.18 dB). Two movies, both two-photon. The
"high-SNR" movies are themselves noisy at the scale of single frames, which made the dynamic guard blind and the
per-frame slopes misleading; a time-lapse benchmark needs a reference averaged over repeats, or synthetic ground truth,
to measure transients. Gate 40 re-runs the readouts and a spot check of every run (the first five test frames) with the
data; the full summary is re-scored by `timelapse.sh --rescore DIR` (about 40 minutes), not by the gate. Before the
commit, the spot check's frames 1370–1373 were compared with the original run's per-frame output for all eight runs
(noisy input and model, 64 rows): identical, so nothing changed after the run touches its training or scoring path.

<!-- tl-spot -->
```text
zebrafish A1
method: zebrafish A1
         PSNR      SSIM    dynamic   steady   slope   ratio-err  spots-found  spots-real
noisy    17.0111   0.0708   13.6216  13.5826   0.193     0.074       0.000         NaN
method   17.0475   0.0710   13.6610  13.6241   0.440     0.057       0.000         NaN
zebrafish A2
method: zebrafish A2
         PSNR      SSIM    dynamic   steady   slope   ratio-err  spots-found  spots-real
noisy    17.0111   0.0708   13.6216  13.5826   0.193     0.074       0.000         NaN
method   17.6910   0.0938   14.2850  14.2802   2.420     0.148       0.000       0.000
zebrafish A3
method: zebrafish A3
         PSNR      SSIM    dynamic   steady   slope   ratio-err  spots-found  spots-real
noisy    17.0111   0.0708   13.6216  13.5826   0.193     0.074       0.000         NaN
method   17.0979   0.0722   13.7129  13.6790   0.572     0.046       0.000         NaN
zebrafish A4
method: zebrafish A4
         PSNR      SSIM    dynamic   steady   slope   ratio-err  spots-found  spots-real
noisy    17.0111   0.0708   13.6216  13.5826   0.193     0.074       0.000         NaN
method   17.7404   0.0977   14.2992  14.2982   2.365     0.140       0.000         NaN
neutrophils A1
method: neutrophils A1
         PSNR      SSIM    dynamic   steady   slope   ratio-err  spots-found  spots-real
noisy    19.6632   0.2396   13.7857  13.5346   0.325     0.153       0.044       0.670
method   20.7452   0.2410   15.2133  15.0298   1.045     0.085       0.094       0.378
neutrophils A2
method: neutrophils A2
         PSNR      SSIM    dynamic   steady   slope   ratio-err  spots-found  spots-real
noisy    19.6632   0.2396   13.7857  13.5346   0.325     0.153       0.044       0.670
method   21.7355   0.3200   15.8952  15.7419   1.723     0.200       0.134       0.672
neutrophils A3
method: neutrophils A3
         PSNR      SSIM    dynamic   steady   slope   ratio-err  spots-found  spots-real
noisy    19.6632   0.2396   13.7857  13.5346   0.325     0.153       0.044       0.670
method   21.3117   0.2738   15.7417  15.5860   1.157     0.076       0.169       0.506
neutrophils A4
method: neutrophils A4
         PSNR      SSIM    dynamic   steady   slope   ratio-err  spots-found  spots-real
noisy    19.6632   0.2396   13.7857  13.5346   0.325     0.153       0.044       0.670
method   21.8550   0.3279   16.0425  15.8936   1.665     0.179       0.183       0.609
```
<!-- /tl-spot -->

## Before brick 41: DORA on wild data (no ground truth)

A reality check on uncurated public stacks, run before brick 41's spec is written, so its surprises land in it. Not a
benchmark and not gated: there is no reference to score against, and the numbers depend on one training run each. The
data is in the manifest as `eval-only` (`aydin-egg-chamber`, `zerocost-n2v-3d`, `bbbc039`; each file's own licence
checked: CC BY 4.0, CC BY 4.0, CC0). The Aydin record's `fixed_pattern_noise.tif` was left out: its terms are "PI-confirmed
redistribution", not an open licence (owner's decision pending). The canonical BBBC039 host is blocked here, so its copy in
CellBinDB was used; it nests the original `images.zip` (77.9 MB, as published), which the fetcher now unpacks too.
DORA's routed default was adapted on each set itself (`train --mode n2v`, 30 × 50 steps, seed 2026), then each set was
denoised (`runs/wild/run.sh`); the residual (raw − denoised) was audited with `tools/experiments/wild_residual.py`.

The predictions, written before the router or any training ran (the I/O results were already seen):

<!-- wild-predictions -->
```text
Wild-data check before brick 41: predictions, written before the router or any training ran on these files
(the I/O results for the three files were already seen: egg chamber refused as zstd; ZeroCostDL4Mic ImageJ ZYX 13 x 512^2;
BBBC039 single planes 696 x 520, 12-bit in 16-bit).

1. Egg chamber, once decoded outside DORA (tifffile + imagecodecs, axes kept): 164 confocal slices of 128 x 128.
   Router: some slices flagged correlated although point-scanning noise should be close to independent (the Q21
   small-dense-frame false positive): more than 10% of slices flagged.
2. ZeroCostDL4Mic actin and fibronectin (spinning disk, camera noise): router calls almost every slice independent
   (at most 10% flagged).
3. BBBC039 (widefield nuclei, 12-bit): router calls almost every image independent (at most 10% flagged); nuclei are
   bright, so DORA changes the images little.
4. Folder training on the ZeroCostDL4Mic stacks trains on page 0 of each file only (the review's item 5), so its
   image count equals the file count, not the plane count.
5. Residual audit (raw - denoised, routed default, adapted on the data itself): the signed correlation between the
   residual and the output is positive for the thin actin filaments (bright structure shrunk, > 0.05) and close to 0
   for BBBC039 (|r| < 0.05). The residual's lag-1 correlation stays near 0 (|r| < 0.1) where the router says
   independent.
6. Peak memory stays under 2 GB and adaptation under 10 minutes per set at the default budget.
written 2026-11-27T20:42:54Z
```
<!-- /wild-predictions -->

<!-- wild-residual -->
```text
egg chamber (confocal): 164 planes; corr(residual, output) +0.010; residual lag-1 x -0.091, y -0.235; net change -0.0013 of the mean; RMS change 0.098 of the range
actin (spinning disk): 26 planes; corr(residual, output) +0.015; residual lag-1 x -0.004, y +0.010; net change +0.0318 of the mean; RMS change 0.081 of the range
BBBC039 (widefield): 200 planes; corr(residual, output) +0.008; residual lag-1 x -0.014, y -0.020; net change +0.0041 of the mean; RMS change 0.010 of the range
```
<!-- /wild-residual -->

<!-- wild-timing -->
```text
egg_train: exit 0, 183 s, peak RSS 2428 MB
egg_denoise: exit 0, 5 s, peak RSS 108 MB
actin_train: exit 0, 187 s, peak RSS 3087 MB
actin_denoise_Position_2_11-1: exit 0, 4 s, peak RSS 275 MB
actin_denoise_Position_2_11-29: exit 0, 4 s, peak RSS 281 MB
bbbc_train: exit 0, 177 s, peak RSS 2858 MB
bbbc_denoise: exit 0, 76 s, peak RSS 1459 MB
```
<!-- /wild-timing -->

**What held and what didn't.**

| # | Prediction | Outcome |
|---|---|---|
| — | The egg chamber is refused (zstd) | **Held**, but the message names the compression code (50000), not zstd, and gives no way out |
| 1 | Some egg-chamber slices falsely flagged (> 10%) | **Failed:** 0 of 164. Q21's small-frame false positive didn't show on real 128 × 128 confocal slices |
| 2 | Actin: at most 10% flagged | Held: 0 of 48 (but see 4) |
| 3 | BBBC039: at most 10% flagged, little change | Held: 0 of 200; RMS change 1.0% of the range |
| 4 | Folder training reads page 0 of each stack only | **Held:** 48 training images from 48 files of 13 planes (624 planes); no warning |
| 5 | Residual vs output > 0.05 on actin, about 0 on BBBC039; residual lag-1 within ±0.1 | Actin **failed** (+0.015); BBBC039 held (+0.008); lag-1 held for actin and BBBC039, **failed** for the egg chamber along y (−0.235, x −0.091) |
| 6 | Peak memory under 2 GB, adaptation under 10 min | Time held (about 3 min each); memory **failed**: training peaked at 2.4–3.1 GB resident (denoising 0.1–1.5 GB) |

**Found along the way.**
- **The conversion tip has to name the axes.** The egg chamber carries no axis labels (tifffile reads them as `QYX`), so
  the planned `tifffile.imwrite(..., imagej=True, metadata={'axes': source_axes})` fails; only an explicit
  `metadata={'axes': 'ZYX'}` works. Many files will be like this.
- **The residuals show more than their numbers.** By eye, the actin residual holds a faint outline of the long protrusion
  and some structure in the bright ruffle; BBBC039's holds nucleus-shaped texture and faint rims at nucleus edges (part of
  that is shot noise, stronger inside bright nuclei; part may be chromatin texture). A signed correlation can't see
  zero-mean texture or edge loss, so the report a user gets (brick 41) should show the residual image, not only numbers.
- **A brightness bias on actin:** the output is 3.2% darker than the input on average (BBBC039 +0.4%, the egg chamber
  −0.1%). Unexplained; a denoiser that removes zero-mean noise shouldn't move the mean. Brick 43's do-no-harm pass
  should measure it everywhere.
- **The egg chamber's residual is anti-correlated between rows** (−0.235): unexplained (anisotropic scanning, or
  resampling in the source data, are guesses).
- **Training memory:** 2.4–3.1 GB resident even for a 10 MB volume. Part of it is probably the .NET collector using a
  15 GB machine freely; how much is real needs a run with a capped heap (`DOTNET_GCHeapHardLimit`) before a pilot laptop
  meets it.
- **One unidentified intermittent test failure** during this work (1 of 11 suite runs, right after a rebuild; not
  reproduced in 10 reruns, 4 of them under load); its output wasn't kept. Brick 41 runs the suite in a loop with saved
  logs to find it.

*Note added 2026-11-28 (brick 41, after this check; the predictions and outcomes above are unchanged):* the egg chamber is
still refused, now with "TIFF compression 50000 (Zstandard) is not supported", the plain tifffile conversion and the
`--axes` its copy needs (`ExtStacks` pins that text, so `stack-check` fails if the refusal changes). LZW is decoded. A
denoised copy keeps an ImageJ header and the pixel size, and says in its Software tag which DORA build and model made it.

*Note added 2026-11-28 (brick 41): the memory and intermittent-test follow-ups.* Measured on the same 4-core container,
peak resident memory (VmHWM) sampled every 0.5 s as above, plus the collector's own figures at the end of each run.

- **Training memory, reproduced and fixed.** The egg chamber's exact command (the stack file with `--frame-range 0-163`;
  today with `--axes TYX`, since brick 41 no longer takes Z planes as frames) peaked at **2656 MB**, with 3160 MB committed
  by the collector at the end. The same 164 planes read as a folder peaked at 708 MB (780 MB with Server GC, so idle
  collector headroom wasn't the cause). The cause: `ValidationSet.Evaluate` made a new workspace pool every epoch, and
  neither it nor the training step capped its parallel loop, so the thread pool added workers that each rented another
  workspace. With 64 px validation patches (whole held-out frames, the stack path) every epoch's workspaces were
  large-object garbage. Fixed: one pool per run and at most one worker per core (`WorkspacePool.OnePerCore`); a brick 5
  test bounds the workspaces and a planted bug proves it. After the fix: **193 MB** (stack path) and **183 MB** (folder),
  the same 3 minutes, and bit-identical weights. Before it, a 512 MB heap cap (`DOTNET_GCHeapHardLimit`) had already run
  the folder path to the same weights at 463 MB, and 256 MB ran out of memory in the U-Net's workspaces.
- **Denoising memory is collector headroom.** BBBC039's 200-image folder peaked at 1080 MB, but only 287 MB survived a
  full collection at the end, the same 287 MB as after 20 images (one U-Net inference workspace per core): not a leak.
  Under a 512 MB cap it peaked at 442 MB, in the same time, with byte-identical outputs. A laptop that needs less can set
  `DOTNET_GCHeapHardLimit`; DORA's defaults are unchanged. Every run that prints a peak now prints the managed heap too.
- **The intermittent test wasn't reproduced:** 50 full-suite runs, none failed (15 plain, then 35 cycling through tiered
  compilation off, quick JIT for loops off, PGO off, Server GC, a Debug build, and every core busy). The two weak-reference
  tests already track frames through a non-inlined helper and collect from the caller. A failing gate now keeps its whole
  log and names the failed tests, and `tools/ci/test_loop.sh` repeats the hunt with TRX logs kept.

## Checking a result without ground truth (brick 43)

`dora-bio pair-check` ranks DORA, the bilateral filter, the raw image and any other tool's output from two noisy
captures of one still field: the error against the second capture is the true error plus that capture's noise, which
half the difference between the captures measures (`PairCheck`; error bars from 16 interleaved sub-lattices, method
differences paired on the same lattices, shift and brightness guards). The estimate, its error bars and its limits were
fixed on synthetic captures only, and the test below was pre-registered in PATHWAY.md (brick 43, commit f9f148c) before
any pair was measured: FOV 19 (never trained on) of all 12 FMD categories, raw captures paired (0, 1) … (8, 9), truth
from the other 48 captures with their own noise removed, seven methods, three rules on the orderings.
`dora-bio pair-eval --root data/fmd --models "bundled=godot/models/dora_bio_weights.bin,sup-dilated=runs/p3/sup_plain.bin,sup-unet=runs/p4/unet_sup.bin,n2v-plain=runs/p3/n2v_plain.bin,n2v-routed=runs/q19/fmd_unet_indep.bin+runs/p3/n2v_corr.bin" --per-pair`
(gate 43 re-runs it when the data and models are present; each pair line gives a method's estimated / true PSNR):

<!-- pair-eval-fmd -->
```text
pair-eval: FMD FOV 19, raw captures paired (0, 1) … (8, 9) in 12 categories (60 pairs), 7 methods, 8-bit scale
PSNR (dB) of the mean MSE over pairs, estimated from the second capture and true from the other captures' mean
method       est. PSNR true PSNR  within 2 SE
raw              26.13     25.83        19/60
bilateral        29.20     28.73        18/60
bundled          32.18     31.50        26/60
sup-dilated      33.94     33.39        20/60
sup-unet         35.22     34.02        20/60
n2v-plain        30.92     30.34        24/60
n2v-routed       33.35     32.68        18/60
(a) orderings with a true gap of 0.2 dB or more: 1221; in the true order: 1193 (97.7%); needs 98%: FAIL
(b) orderings with a true gap of 0.5 dB or more reversed: 11; needs none: FAIL
(c) orderings called clear (|z| ≥ 2): 1252; reversed: 31 (2.5%); needs 2% or fewer: FAIL
secondary: |estimate − truth| ≤ 2 SE for 145 of 420 entries (34.5%; Confocal 42.3%, TwoPhoton 8.6%, WideField 56.2%); 90% hoped for
shift between the captures: largest 1.20 px (WideField_BPAE_B (4, 5)); pairs at 0.2 px or more: 5; at 0.5 px or more: 5
brightness ratio: 0.971–1.008; pairs off by 2% or more: 8
n2v-routed: 15 of 60 first captures routed to the correlated-noise network
verdict: failed (pre-registered in PATHWAY.md, brick 43)
  Confocal_BPAE_B   (0, 1) shift 0.01 px, ratio 1.001: raw 32.18/31.67  bilateral 33.93/33.24  bundled 35.97/35.70  sup-dilated 37.53/37.15  sup-unet 39.32/37.88  n2v-plain 36.85/36.06  n2v-routed 38.24/37.17
  Confocal_BPAE_B   (2, 3) shift 0.02 px, ratio 1.000: raw 32.24/31.66  bilateral 34.03/33.23  bundled 35.92/35.70  sup-dilated 37.49/37.11  sup-unet 39.26/37.89  n2v-plain 36.70/36.02  n2v-routed 38.16/37.14
  Confocal_BPAE_B   (4, 5) shift 0.01 px, ratio 1.000: raw 32.17/31.66  bilateral 33.92/33.22  bundled 36.07/35.79  sup-dilated 37.73/37.28  sup-unet 39.54/38.00  n2v-plain 36.93/36.06  n2v-routed 38.42/37.24
  Confocal_BPAE_B   (6, 7) shift 0.05 px, ratio 0.998: raw 32.23/31.78  bilateral 34.02/33.38  bundled 35.89/35.90  sup-dilated 37.46/37.45  sup-unet 39.26/38.33  n2v-plain 36.81/36.25  n2v-routed 38.15/37.48
  Confocal_BPAE_B   (8, 9) shift 0.04 px, ratio 0.997: raw 32.21/31.85  bilateral 33.97/33.48  bundled 36.15/35.95  sup-dilated 37.83/37.62  sup-unet 39.49/38.51  n2v-plain 36.91/36.39  n2v-routed 38.37/37.58
  Confocal_BPAE_G   (0, 1) shift 0.00 px, ratio 1.001: raw 28.70/27.88  bilateral 32.32/31.14  bundled 30.97/30.58  sup-dilated 31.29/31.12  sup-unet 33.66/32.58  n2v-plain 31.99/31.42  n2v-routed 32.16/31.55
  Confocal_BPAE_G   (2, 3) shift 0.03 px, ratio 1.004: raw 28.64/27.86  bilateral 32.17/31.14  bundled 30.88/30.64  sup-dilated 31.19/31.18  sup-unet 33.41/32.57  n2v-plain 31.87/31.46  n2v-routed 32.07/31.61
  Confocal_BPAE_G   (4, 5) shift 0.01 px, ratio 1.001: raw 28.67/27.97  bilateral 32.23/31.39  bundled 30.75/30.71  sup-dilated 31.09/31.35  sup-unet 33.36/32.82  n2v-plain 31.74/31.61  n2v-routed 31.92/31.74
  Confocal_BPAE_G   (6, 7) shift 0.03 px, ratio 0.995: raw 28.66/27.97  bilateral 32.30/31.42  bundled 30.90/30.74  sup-dilated 31.25/31.41  sup-unet 33.57/32.90  n2v-plain 31.93/31.64  n2v-routed 32.10/31.78
  Confocal_BPAE_G   (8, 9) shift 0.03 px, ratio 1.000: raw 28.68/28.19  bilateral 32.22/31.74  bundled 30.89/30.98  sup-dilated 31.23/31.62  sup-unet 33.61/33.37  n2v-plain 31.89/31.90  n2v-routed 32.10/32.07
  Confocal_BPAE_R   (0, 1) shift 0.02 px, ratio 0.999: raw 33.16/32.08  bilateral 35.12/33.90  bundled 34.32/34.34  sup-dilated 35.72/35.98  sup-unet 37.50/37.02  n2v-plain 36.17/36.01  n2v-routed 35.62/35.66
  Confocal_BPAE_R   (2, 3) shift 0.02 px, ratio 0.994: raw 33.14/32.06  bilateral 35.17/33.89  bundled 34.36/34.33  sup-dilated 35.85/36.04  sup-unet 37.65/37.08  n2v-plain 36.31/36.05  n2v-routed 35.76/35.70
  Confocal_BPAE_R   (4, 5) shift 0.02 px, ratio 0.997: raw 33.23/32.31  bilateral 35.23/34.19  bundled 34.49/34.57  sup-dilated 35.86/36.24  sup-unet 37.60/37.38  n2v-plain 36.32/36.31  n2v-routed 35.77/35.95
  Confocal_BPAE_R   (6, 7) shift 0.03 px, ratio 0.998: raw 33.24/32.44  bilateral 35.22/34.36  bundled 34.47/34.69  sup-dilated 35.86/36.43  sup-unet 37.65/37.67  n2v-plain 36.38/36.53  n2v-routed 35.78/36.13
  Confocal_BPAE_R   (8, 9) shift 0.05 px, ratio 1.000: raw 33.27/32.67  bilateral 35.27/34.67  bundled 34.56/34.92  sup-dilated 35.86/36.67  sup-unet 37.56/38.02  n2v-plain 36.32/36.79  n2v-routed 35.76/36.36
  Confocal_FISH     (0, 1) shift 0.04 px, ratio 1.000: raw 22.69/22.61  bilateral 25.89/25.79  bundled 28.81/28.72  sup-dilated 31.64/31.51  sup-unet 32.30/32.17  n2v-plain 30.02/29.87  n2v-routed 31.29/31.13
  Confocal_FISH     (2, 3) shift 0.04 px, ratio 1.002: raw 22.69/22.63  bilateral 25.93/25.85  bundled 28.93/28.74  sup-dilated 31.84/31.52  sup-unet 32.55/32.17  n2v-plain 30.15/29.88  n2v-routed 31.52/31.15
  Confocal_FISH     (4, 5) shift 0.07 px, ratio 1.001: raw 22.69/22.65  bilateral 25.93/25.86  bundled 28.95/28.75  sup-dilated 31.79/31.56  sup-unet 32.52/32.20  n2v-plain 30.13/29.93  n2v-routed 31.45/31.19
  Confocal_FISH     (6, 7) shift 0.01 px, ratio 1.001: raw 22.73/22.69  bilateral 25.98/25.91  bundled 28.92/28.83  sup-dilated 31.84/31.65  sup-unet 32.46/32.29  n2v-plain 30.08/29.97  n2v-routed 31.41/31.29
  Confocal_FISH     (8, 9) shift 0.02 px, ratio 0.998: raw 22.75/22.69  bilateral 25.99/25.92  bundled 28.91/28.86  sup-dilated 31.71/31.61  sup-unet 32.36/32.25  n2v-plain 30.09/29.96  n2v-routed 31.31/31.25
  Confocal_MICE     (0, 1) shift 0.04 px, ratio 0.999: raw 29.34/29.28  bilateral 32.93/32.82  bundled 34.37/34.24  sup-dilated 36.81/36.63  sup-unet 38.24/37.92  n2v-plain 35.68/35.59  n2v-routed 37.24/37.10
  Confocal_MICE     (2, 3) shift 0.02 px, ratio 1.000: raw 29.22/29.23  bilateral 32.75/32.74  bundled 34.60/34.22  sup-dilated 37.05/36.60  sup-unet 38.36/37.84  n2v-plain 35.86/35.53  n2v-routed 37.55/37.04
  Confocal_MICE     (4, 5) shift 0.03 px, ratio 1.001: raw 29.33/29.29  bilateral 32.91/32.84  bundled 34.34/34.30  sup-dilated 36.65/36.64  sup-unet 38.14/37.98  n2v-plain 35.62/35.64  n2v-routed 37.18/37.17
  Confocal_MICE     (6, 7) shift 0.02 px, ratio 1.001: raw 29.30/29.29  bilateral 32.84/32.82  bundled 34.33/34.30  sup-dilated 36.68/36.55  sup-unet 38.05/37.82  n2v-plain 35.58/35.55  n2v-routed 37.14/37.03
  Confocal_MICE     (8, 9) shift 0.00 px, ratio 1.003: raw 29.32/29.32  bilateral 32.78/32.82  bundled 34.19/34.37  sup-dilated 36.48/36.63  sup-unet 37.75/37.92  n2v-plain 35.51/35.60  n2v-routed 36.93/37.13
  TwoPhoton_BPAE_B  (0, 1) shift 0.02 px, ratio 0.988: raw 24.18/22.77  bilateral 28.43/25.51  bundled 32.05/27.31  sup-dilated 34.08/28.69  sup-unet 34.56/27.79  n2v-plain 30.49/26.59  n2v-routed 32.89/27.13
  TwoPhoton_BPAE_B  (2, 3) shift 0.01 px, ratio 0.973: raw 24.34/23.45  bilateral 28.64/26.70  bundled 32.52/29.15  sup-dilated 34.95/30.86  sup-unet 35.21/29.90  n2v-plain 30.98/28.13  n2v-routed 33.39/29.04
  TwoPhoton_BPAE_B  (4, 5) shift 0.06 px, ratio 0.982: raw 24.42/24.13  bilateral 28.67/28.00  bundled 32.99/31.51  sup-dilated 35.62/33.79  sup-unet 35.64/32.99  n2v-plain 31.09/30.02  n2v-routed 33.78/31.69
  TwoPhoton_BPAE_B  (6, 7) shift 0.03 px, ratio 0.986: raw 24.58/24.50  bilateral 28.96/28.80  bundled 33.06/32.88  sup-dilated 35.32/34.97  sup-unet 35.49/35.03  n2v-plain 31.11/31.08  n2v-routed 33.63/33.49
  TwoPhoton_BPAE_B  (8, 9) shift 0.03 px, ratio 0.978: raw 24.76/24.69  bilateral 29.26/29.02  bundled 33.74/32.83  sup-dilated 36.43/33.91  sup-unet 36.37/34.89  n2v-plain 31.76/31.22  n2v-routed 34.49/33.76
  TwoPhoton_BPAE_G  (0, 1) shift 0.04 px, ratio 0.978: raw 24.32/22.95  bilateral 30.11/27.16  bundled 30.16/27.20  sup-dilated 31.40/28.59  sup-unet 32.09/27.96  n2v-plain 29.93/26.82  n2v-routed 30.99/27.30
  TwoPhoton_BPAE_G  (2, 3) shift 0.02 px, ratio 0.971: raw 24.59/23.74  bilateral 30.55/28.66  bundled 30.54/28.73  sup-dilated 31.91/30.32  sup-unet 32.48/29.77  n2v-plain 30.24/28.29  n2v-routed 31.35/28.95
  TwoPhoton_BPAE_G  (4, 5) shift 0.02 px, ratio 0.974: raw 24.86/24.47  bilateral 30.93/30.17  bundled 31.10/30.31  sup-dilated 32.51/32.05  sup-unet 32.99/31.75  n2v-plain 30.76/29.81  n2v-routed 31.93/30.77
  TwoPhoton_BPAE_G  (6, 7) shift 0.02 px, ratio 0.972: raw 25.17/25.02  bilateral 31.48/31.09  bundled 31.69/31.30  sup-dilated 33.25/32.81  sup-unet 33.61/32.97  n2v-plain 31.17/30.82  n2v-routed 32.49/31.99
  TwoPhoton_BPAE_G  (8, 9) shift 0.00 px, ratio 0.971: raw 25.43/25.32  bilateral 31.78/31.18  bundled 32.02/31.52  sup-dilated 33.72/32.60  sup-unet 33.97/33.10  n2v-plain 31.48/31.09  n2v-routed 32.82/32.34
  TwoPhoton_BPAE_R  (0, 1) shift 0.05 px, ratio 0.983: raw 30.04/29.39  bilateral 35.02/34.04  bundled 35.46/34.27  sup-dilated 37.68/36.75  sup-unet 38.16/36.48  n2v-plain 36.46/34.93  n2v-routed 36.99/35.35
  TwoPhoton_BPAE_R  (2, 3) shift 0.01 px, ratio 0.980: raw 30.32/29.87  bilateral 35.45/34.82  bundled 35.82/35.12  sup-dilated 38.24/37.75  sup-unet 38.72/37.65  n2v-plain 36.89/35.91  n2v-routed 37.49/36.44
  TwoPhoton_BPAE_R  (4, 5) shift 0.02 px, ratio 0.981: raw 30.57/30.35  bilateral 35.76/35.49  bundled 36.34/35.89  sup-dilated 38.76/38.59  sup-unet 39.25/38.68  n2v-plain 37.37/36.82  n2v-routed 38.05/37.46
  TwoPhoton_BPAE_R  (6, 7) shift 0.01 px, ratio 0.983: raw 30.83/30.75  bilateral 36.07/35.95  bundled 36.48/36.36  sup-dilated 38.91/38.78  sup-unet 39.29/39.08  n2v-plain 37.45/37.32  n2v-routed 38.16/38.04
  TwoPhoton_BPAE_R  (8, 9) shift 0.03 px, ratio 0.981: raw 31.09/30.97  bilateral 36.45/35.96  bundled 36.78/36.49  sup-dilated 39.38/38.51  sup-unet 39.87/38.98  n2v-plain 37.90/37.45  n2v-routed 38.64/38.20
  TwoPhoton_MICE    (0, 1) shift 0.01 px, ratio 0.990: raw 24.70/24.30  bilateral 30.60/29.42  bundled 31.97/30.75  sup-dilated 34.43/32.79  sup-unet 35.63/32.91  n2v-plain 31.84/30.48  n2v-routed 33.56/31.43
  TwoPhoton_MICE    (2, 3) shift 0.01 px, ratio 0.973: raw 24.98/24.78  bilateral 30.97/30.34  bundled 32.30/31.97  sup-dilated 35.22/34.41  sup-unet 36.27/35.09  n2v-plain 32.35/31.72  n2v-routed 34.05/33.23
  TwoPhoton_MICE    (4, 5) shift 0.00 px, ratio 1.002: raw 25.10/25.05  bilateral 30.92/30.75  bundled 32.24/32.29  sup-dilated 34.66/34.54  sup-unet 35.89/35.66  n2v-plain 32.15/32.09  n2v-routed 33.92/33.85
  TwoPhoton_MICE    (6, 7) shift 0.01 px, ratio 0.994: raw 25.09/25.03  bilateral 31.11/30.83  bundled 32.83/32.32  sup-dilated 35.38/34.46  sup-unet 36.54/35.64  n2v-plain 32.45/32.14  n2v-routed 34.41/33.96
  TwoPhoton_MICE    (8, 9) shift 0.02 px, ratio 0.991: raw 25.18/25.09  bilateral 31.33/30.89  bundled 32.95/32.09  sup-dilated 35.55/33.89  sup-unet 36.65/35.10  n2v-plain 32.58/31.96  n2v-routed 34.51/33.70
  WideField_BPAE_B  (0, 1) shift 1.03 px, ratio 0.993: raw 25.51/24.86  bilateral 26.72/25.89  bundled 32.62/30.20  sup-dilated 34.27/33.43  sup-unet 36.81/34.35  n2v-plain 28.51/27.39  n2v-routed 31.81/32.22
  WideField_BPAE_B  (2, 3) shift 1.08 px, ratio 1.000: raw 25.50/24.94  bilateral 26.71/25.99  bundled 32.53/30.38  sup-dilated 34.08/33.49  sup-unet 36.60/34.52  n2v-plain 28.53/27.54  n2v-routed 31.55/32.22
  WideField_BPAE_B  (4, 5) shift 1.20 px, ratio 1.003: raw 25.59/25.19  bilateral 26.81/26.30  bundled 32.63/31.10  sup-dilated 34.03/34.40  sup-unet 36.49/35.87  n2v-plain 28.60/27.93  n2v-routed 31.45/32.52
  WideField_BPAE_B  (6, 7) shift 1.10 px, ratio 0.999: raw 25.59/25.29  bilateral 26.81/26.42  bundled 32.80/31.64  sup-dilated 34.34/34.95  sup-unet 36.89/36.87  n2v-plain 28.67/28.14  n2v-routed 31.74/32.75
  WideField_BPAE_B  (8, 9) shift 1.09 px, ratio 0.997: raw 25.57/25.34  bilateral 26.79/26.48  bundled 32.88/31.77  sup-dilated 34.45/34.99  sup-unet 37.01/36.98  n2v-plain 28.64/28.22  n2v-routed 31.87/32.73
  WideField_BPAE_G  (0, 1) shift 0.10 px, ratio 0.994: raw 23.73/23.72  bilateral 25.34/25.32  bundled 30.68/30.69  sup-dilated 32.13/32.56  sup-unet 33.11/33.47  n2v-plain 26.52/26.52  n2v-routed 31.24/31.89
  WideField_BPAE_G  (2, 3) shift 0.15 px, ratio 0.991: raw 23.78/23.69  bilateral 25.40/25.29  bundled 30.80/30.61  sup-dilated 32.32/32.53  sup-unet 33.19/33.35  n2v-plain 26.62/26.49  n2v-routed 31.36/31.91
  WideField_BPAE_G  (4, 5) shift 0.03 px, ratio 0.982: raw 23.77/23.73  bilateral 25.39/25.33  bundled 30.70/30.64  sup-dilated 32.41/32.52  sup-unet 33.29/33.33  n2v-plain 26.59/26.53  n2v-routed 31.58/31.83
  WideField_BPAE_G  (6, 7) shift 0.08 px, ratio 1.000: raw 23.83/23.81  bilateral 25.43/25.42  bundled 30.70/30.81  sup-dilated 32.20/32.50  sup-unet 33.24/33.59  n2v-plain 26.63/26.64  n2v-routed 31.23/31.60
  WideField_BPAE_G  (8, 9) shift 0.07 px, ratio 1.008: raw 23.80/23.80  bilateral 25.41/25.41  bundled 30.71/30.79  sup-dilated 32.00/32.42  sup-unet 32.96/33.44  n2v-plain 26.61/26.63  n2v-routed 30.91/31.51
  WideField_BPAE_R  (0, 1) shift 0.15 px, ratio 1.006: raw 26.11/26.11  bilateral 27.20/27.20  bundled 31.72/31.69  sup-dilated 33.29/33.34  sup-unet 35.50/35.44  n2v-plain 28.62/28.60  n2v-routed 32.91/33.04
  WideField_BPAE_R  (2, 3) shift 0.07 px, ratio 0.998: raw 26.14/26.11  bilateral 27.24/27.20  bundled 31.60/31.59  sup-dilated 33.19/33.22  sup-unet 35.29/35.35  n2v-plain 28.61/28.57  n2v-routed 32.83/32.92
  WideField_BPAE_R  (4, 5) shift 0.05 px, ratio 1.006: raw 26.13/26.15  bilateral 27.23/27.27  bundled 31.62/31.82  sup-dilated 33.12/33.52  sup-unet 35.14/35.65  n2v-plain 28.64/28.69  n2v-routed 32.66/33.18
  WideField_BPAE_R  (6, 7) shift 0.15 px, ratio 1.007: raw 26.14/26.14  bilateral 27.25/27.25  bundled 31.67/31.67  sup-dilated 33.15/33.26  sup-unet 35.18/35.31  n2v-plain 28.64/28.65  n2v-routed 32.69/32.85
  WideField_BPAE_R  (8, 9) shift 0.04 px, ratio 0.999: raw 26.16/26.14  bilateral 27.28/27.25  bundled 31.70/31.68  sup-dilated 33.21/33.27  sup-unet 35.28/35.44  n2v-plain 28.66/28.63  n2v-routed 32.95/32.96
```
<!-- /pair-eval-fmd -->

**Verdict: failed**, on all three rules: 97.7% of the orderings with a true gap of 0.2 dB or more came out in the true
order (98% needed), 11 with a gap of 0.5 dB or more came out reversed (none allowed), and 2.5% of the orderings called
clear were reversed (2% allowed). The secondary readout missed too: 34.5% of the estimates within 2 standard errors of
the truth (90% hoped for). As pre-registered, `pair-check` ships, but every result it prints starts with a notice that it
failed this test, and the app doesn't offer it.

**Post-hoc readouts (2026-11-28, after the verdict; they explain it and change nothing):**

1. **Every large reversal came from a pair that breaks the estimate's assumption** that both captures show one
   unchanged field. Five are WideField_BPAE_B, where every pair is shifted by 1.03–1.20 px from one capture to the
   next, and each of those pairs got the loud drift warning. Six are TwoPhoton_BPAE_B and _G pairs that dim by 1.2–2.9%
   from one capture to the next: four of them above the 2% brightness warning, two below it (1.2% and 1.8%).
2. **FMD's 50 captures aren't a still field, so the pre-registered truth is biased for early captures.** Over each FOV
   19 series the mean brightness falls by 7.7, 9.5 and 16.8% (Confocal BPAE B, G, R), 8.4, 9.9 and 7.0% (two-photon BPAE B,
   G, R), 8.1, 3.7 and 1.7% (widefield BPAE B, G, R); Confocal_FISH, Confocal_MICE and TwoPhoton_MICE change by under 1%.
   Every pair came from captures 0–9, which are brighter than the mean of the other 48 that serves as truth. The gap
   between estimate and truth shrinks along the series as the bleaching predicts, even for the raw image, whose
   estimate is simply half the difference between its two captures: on TwoPhoton_BPAE_B, raw reads 24.18 / 22.77 dB
   for pair (0, 1) and 24.76 / 24.69 dB for pair (8, 9), the supervised U-Net 34.56 / 27.79 and 36.37 / 34.89 dB.
3. **On the three categories whose series doesn't dim** (Confocal_FISH, Confocal_MICE, TwoPhoton_MICE; picked after
   seeing the data), 309 of 310 orderings with a true gap of 0.2 dB or more come out in the true order and none with a
   gap of 0.5 dB or more is reversed; the estimate still reads 0.32 dB above the truth on average (from the pair lines'
   rounded values).

What this does and doesn't show: on real repeated captures the check's ranking can be wrong where the sample bleaches
or drifts between the two captures, and its guards caught most, not all, of the damaging cases (a dimming under 2% got
through). It doesn't show whether the check ranks correctly on a truly still field: the reference used here suffers
from the same bleaching. A redesign (a bleaching-tolerant estimate and a reference taken from neighbouring captures)
would need its own pre-registration and data not yet looked at; that is the owner's call (PATHWAY.md, brick 43).

**The Fiji bridge** (`tools/fiji/DORA_Denoise.ijm`): gate 43 runs it through a real ImageJ 1.54p (`net.imagej:ij`, public
domain, pinned by SHA-512, `tools/fetch_imagej.sh`) on a hyperstack ImageJ itself writes (16-bit, 2 channels × 3 slices ×
2 frames, 0.13 µm pixels, 0.5 µm slices); the result comes back 32-bit with the same dimensions and calibration and its
report beside it, and a failed run shows dora-bio's own error message in ImageJ. Plain `ij.jar` can't run menu
commands under `java.awt.headless` (it builds its menus on first use), so the gate runs it under a virtual display.

## Pre-pilot safety and credibility (brick 44)

Pre-registered in PATHWAY.md (commit b96339a, amended in 1ac962c after the owner's review) before any of it was built
or run; the code was committed (7aad762) before the exam's archive was downloaded. Four parts, of which only A could
ship anything. Reproduce: `tools/experiments/b44_harm.sh` (A), `b44_seeds.sh` (B), `b44_documented.sh` (C),
`b44_exam.sh` (D, runs once).

### A. Does DORA make cleaner images worse?

FMD test_mix at every noise level (48 images each), FMD's protocol, four paths: **A1** the bundled model, **A2** the
routed default trained on raw frames (Q19's pair), **A3** the app's Adapt to sample (20 steps from the bundled model on
each image), **A4** the routed default trained on that level's own training frames (brick 38's budget). A path does no
harm at a level when its mean is at least the input's − 0.1 dB and at most 5 of the 48 images lose more than 0.5 dB.
The clean-input warning's threshold was chosen first, on FMD's validation plan only:

<!-- b44-threshold -->
```text
clean-input warning threshold, validation only (seed 2026, FMD's validation plan, one frame per FOV and level): σ < 0.01507
level  images  fires  A2 harmed  warned
raw        46      4          0       0
avg2       46      5          0       0
avg4       46      8          3       0
avg8       46     15         10       0
avg16      46     28         35      20
chosen threshold: 0.01507
```
<!-- /b44-threshold -->

<!-- b44-harm-raw -->
```text
level raw: 48 images, FMD protocol (8-bit, outputs clipped to 0–255); untouched input 27.22 dB, brightness within ±2% on 23/48
path                     PSNR   change    harmed  no harm    brightness     warned/harmed
A1 bundled              32.15    +4.93      0/48  yes        24/48 off      0/0
    worst brightness error +11.0% (test_mix/raw/TwoPhoton_BPAE_B_3.png)
A2 default (raw)        33.24    +6.03      0/48  yes        12/48 off      0/0
    worst brightness error +10.8% (test_mix/raw/TwoPhoton_BPAE_B_3.png)
A3 adapt (app)          32.62    +5.40      0/48  yes        20/48 off      0/0
    worst brightness error -11.0% (test_mix/raw/Confocal_BPAE_R_3.png)
clean-input warning (σ < 0.01507): fires on 0/48 images at this level
```
<!-- /b44-harm-raw -->

<!-- b44-harm-avg2 -->
```text
level avg2: 48 images, FMD protocol (8-bit, outputs clipped to 0–255); untouched input 30.08 dB, brightness within ±2% on 22/48
path                     PSNR   change    harmed  no harm    brightness     warned/harmed
A1 bundled              33.21    +3.13      2/48  yes        19/48 off      0/2
    worst brightness error -19.4% (test_mix/avg2/TwoPhoton_BPAE_G_2.png)
A2 default (raw)        34.13    +4.05      0/48  yes        13/48 off      0/0
    worst brightness error -19.1% (test_mix/avg2/TwoPhoton_BPAE_G_2.png)
A3 adapt (app)          33.51    +3.43      0/48  yes        18/48 off      0/0
    worst brightness error -20.3% (test_mix/avg2/TwoPhoton_BPAE_G_2.png)
A4 default (avg2)       34.27    +4.20      0/48  yes        11/48 off      0/0
    worst brightness error +19.6% (test_mix/avg2/TwoPhoton_BPAE_B_2.png)
clean-input warning (σ < 0.01507): fires on 4/48 images at this level
```
<!-- /b44-harm-avg2 -->

<!-- b44-harm-avg4 -->
```text
level avg4: 48 images, FMD protocol (8-bit, outputs clipped to 0–255); untouched input 32.86 dB, brightness within ±2% on 25/48
path                     PSNR   change    harmed  no harm    brightness     warned/harmed
A1 bundled              34.18    +1.32     16/48  NO         17/48 off      4/16
    worst brightness error +19.2% (test_mix/avg4/TwoPhoton_BPAE_G_1.png)
A2 default (raw)        34.77    +1.91      8/48  NO         13/48 off      0/8
    worst brightness error +19.7% (test_mix/avg4/TwoPhoton_BPAE_G_1.png)
A3 adapt (app)          34.28    +1.42      9/48  NO         24/48 off      1/9
    worst brightness error +19.2% (test_mix/avg4/TwoPhoton_BPAE_G_1.png)
A4 default (avg4)       35.14    +2.28      4/48  yes        19/48 off      0/4
    worst brightness error +19.8% (test_mix/avg4/TwoPhoton_BPAE_G_1.png)
clean-input warning (σ < 0.01507): fires on 8/48 images at this level
```
<!-- /b44-harm-avg4 -->

<!-- b44-harm-avg8 -->
```text
level avg8: 48 images, FMD protocol (8-bit, outputs clipped to 0–255); untouched input 36.03 dB, brightness within ±2% on 25/48
path                     PSNR   change    harmed  no harm    brightness     warned/harmed
A1 bundled              34.86    -1.17     27/48  NO         24/48 off      8/27
    worst brightness error -16.0% (test_mix/avg8/TwoPhoton_BPAE_G_1.png)
A2 default (raw)        35.33    -0.70     19/48  NO         12/48 off      6/19
    worst brightness error -15.7% (test_mix/avg8/TwoPhoton_BPAE_G_1.png)
A3 adapt (app)          34.81    -1.22     28/48  NO         19/48 off      9/28
    worst brightness error -16.4% (test_mix/avg8/TwoPhoton_BPAE_G_1.png)
A4 default (avg8)       36.16    +0.14     11/48  NO         11/48 off      3/11
    worst brightness error -15.1% (test_mix/avg8/TwoPhoton_BPAE_G_1.png)
clean-input warning (σ < 0.01507): fires on 12/48 images at this level
```
<!-- /b44-harm-avg8 -->

<!-- b44-harm-avg16 -->
```text
level avg16: 48 images, FMD protocol (8-bit, outputs clipped to 0–255); untouched input 39.70 dB, brightness within ±2% on 32/48
path                     PSNR   change    harmed  no harm    brightness     warned/harmed
A1 bundled              35.50    -4.20     40/48  NO         32/48 off      12/40
    worst brightness error -9.7% (test_mix/avg16/TwoPhoton_BPAE_G_1.png)
A2 default (raw)        35.81    -3.89     47/48  NO         19/48 off      20/47
    worst brightness error -13.4% (test_mix/avg16/TwoPhoton_BPAE_G_1.png)
A3 adapt (app)          35.30    -4.40     48/48  NO         20/48 off      20/48
    worst brightness error -11.2% (test_mix/avg16/TwoPhoton_BPAE_G_1.png)
A4 default (avg16)      36.85    -2.85     40/48  NO         19/48 off      16/40
    worst brightness error -13.3% (test_mix/avg16/TwoPhoton_BPAE_G_1.png)
clean-input warning (σ < 0.01507): fires on 20/48 images at this level
```
<!-- /b44-harm-avg16 -->

**Verdict, by the pre-registered rules.** <!-- b44-warning: not-shipped -->
- **Every path harms cleaner images.** A1, A2 and A3 fail the rule from avg4 on (16, 8 and 9 of 48 images harmed
  there; at avg16 the default trained on raw frames harms 47 of 48, by 3.89 dB on average). A4, trained on the cleaner
  frames themselves, holds at avg2 and avg4 and fails from avg8 (avg16: −2.85 dB, 40 of 48 harmed). Training on clean
  data helps but doesn't make Noise2Void safe on it.
- **The clean-input warning fails its test bar, so none ships.** It fires on no raw image (0 of 48, the bar allows 4),
  but over avg2–avg16 it catches only 24 of A1's 85 harmed images (28%), 26 of A2's 74 (35%), 30 of A3's 85 (35%) and
  19 of A4's 55 (35%), each against 80% needed. A noise level read from one image can't tell a clean image from a
  noisy one well enough, as Q10 found for routing. As pre-registered: the limitation stays in the docs with these
  numbers, and Q3 ("do no harm") goes to the top of the quality backlog.
- **Brightness can't be judged against FMD's truth.** No path keeps its brightness within ±2% of the truth on 46 of
  48 images at any level, but neither does the untouched input (23, 22, 25, 25 and 32 of 48 from raw to avg16): FMD's
  ground truth averages 50 captures of a sample that bleaches by up to 17% over them (brick 43), so a single capture's
  mean sits up to about 20% from it. As pre-registered, the README names the paths and their worst cases; the report's
  2% flag (output against input, not truth) stays the user-facing guard.
- **Reading note (the owner's, in the amendment):** an avgN input averages N of the 50 captures that make the truth, so
  untouched it shares part of its noise with its reference (16 of 50 at avg16) and scores a little higher than an
  independent capture would. The 0.1 dB bar stays as written; at avg16 the harm is large enough not to hinge on it.

### B. The scoreboard with three seeds

Brick 38's sets, splits, protocols and budget (30 × 50 steps, batch 16, 64 px patches) for DORA's default and CAREamics
0.3.5 Noise2Void and N2V2. Seed 2026 is brick 38's own runs (and Q18's Noise2Void on MreB, nucleoid and CARE 2D);
`tools/experiments/b44_seeds.sh` trained every run again with seeds 2027 and 2028 and wrote each run's per-image PSNRs
unrounded (`--scores`). All 54 score files (3 seeds × 3 methods × 6 sets) were checked complete before reading: a
header, exactly the set's test count (48, 5, 2, 2, 4,000, 576), four finite numbers per row, and the same images for
every method and seed. Per set, `dora-bio seed-bootstrap` gives the two-level paired bootstrap (seeds, then images, with
replacement; 10,000 resamples, generator seed 44) and the amendment's seed-level t interval (2 degrees of freedom); the
reading uses the wider of the two: competitive when its lower end is at least −0.3 dB, behind when its upper end is
below −0.3 dB, unresolved otherwise.

<!-- b44-seeds -->
```text
set fmd: 48 test images, 3 seeds; DORA 33.340, CAREamics N2V 31.552, N2V2 31.886 dB (means over seeds and images); better: N2V2
per-seed DORA − N2V2: +1.806 +1.096 +1.459 (min +1.096, max +1.806)
bootstrap +1.453 [+0.919, +2.038]; seed t +1.453 [+0.571, +2.336]; wider +1.453 [+0.571, +2.336]
reading: competitive
set deepbacs-mreb: 5 test images, 3 seeds; DORA 26.738, CAREamics N2V 26.894, N2V2 27.004 dB (means over seeds and images); better: N2V2
per-seed DORA − N2V2: -0.245 -0.197 -0.355 (min -0.355, max -0.197)
bootstrap -0.266 [-0.355, -0.190]; seed t -0.266 [-0.467, -0.064]; wider -0.266 [-0.467, -0.064]
reading: unresolved
set deepbacs-nucleoid: 2 test images, 3 seeds; DORA 34.593, CAREamics N2V 34.473, N2V2 34.533 dB (means over seeds and images); better: N2V2
per-seed DORA − N2V2: -0.161 +0.091 +0.249 (min -0.161, max +0.249)
bootstrap +0.060 [-0.161, +0.369]; seed t +0.060 [-0.454, +0.574]; wider +0.060 [-0.454, +0.574]
reading: unresolved
set zerocost-care2d: 2 test images, 3 seeds; DORA 19.130, CAREamics N2V 19.263, N2V2 19.348 dB (means over seeds and images); better: N2V2
per-seed DORA − N2V2: -0.231 -0.227 -0.197 (min -0.231, max -0.197)
bootstrap -0.218 [-0.244, -0.197]; seed t -0.218 [-0.264, -0.172]; wider -0.218 [-0.264, -0.172]
reading: competitive
set mdc25-tribolium-2d: 4000 test images, 3 seeds; DORA 18.484, CAREamics N2V 17.784, N2V2 18.233 dB (means over seeds and images); better: N2V2
per-seed DORA − N2V2: +0.123 +0.230 +0.402 (min +0.123, max +0.402)
bootstrap +0.252 [+0.127, +0.399]; seed t +0.252 [-0.098, +0.602]; wider +0.252 [-0.098, +0.602]
reading: competitive
set biosr-ccps-2d: 576 test images, 3 seeds; DORA 28.724, CAREamics N2V 28.555, N2V2 27.720 dB (means over seeds and images); better: N2V
per-seed DORA − N2V: -0.064 +0.476 +0.096 (min -0.064, max +0.476)
bootstrap +0.169 [-0.056, +0.473]; seed t +0.169 [-0.518, +0.857]; wider +0.169 [-0.518, +0.857]
reading: unresolved
```
<!-- /b44-seeds -->

**Reading, by the pre-registered rule.**
- **No set reads behind, so the rule puts no quality pass ahead of the next build brick.** FMD reads competitive with
  room to spare (DORA − N2V2 +1.45 dB, wider interval [+0.57, +2.34]), and so does Tribolium (+0.25 [−0.10, +0.60]).
  CARE 2D reads competitive too, but is reported, not read (Q20): DORA trails N2V2 there by 0.22 dB on every seed, on
  two images.
- **Three sets are unresolved.** The five-image MreB set and the two-image nucleoid set were expected to be. The
  576-image BioSR+ pits set wasn't: on the bootstrap alone it would read competitive ([−0.06, +0.47]), but its per-seed
  differences run from −0.06 to +0.48 dB, so the seed t interval (the amendment's) widens it to [−0.52, +0.86].
- **MreB is the closest to the line.** DORA is behind N2V2 there on every seed (−0.245, −0.197 and −0.355 dB for seeds
  2026–2028; mean −0.27), and the upper end of its interval (−0.06) is below zero. It is shown neither competitive nor behind.
- **Against brick 38's single seed:** brick 38 read all five scorable sets competitive with seed 2026 alone, and FMD's
  lead was +1.76 dB; on three seeds FMD's lead is +1.45 dB, and the 0.3 dB claim holds as an interval on FMD and
  Tribolium only (and on CARE 2D, which isn't read).
- **Disclosed: two interruptions, nothing rerun that had a score.** A container restart stopped seed 2027's N2V2 run on
  Tribolium while it trained. Its partial outputs were deleted, and it ran again from the start with the full budget
  (30 × 50 steps, 390 s). Later the scoring step hit a 2-hour background time limit before it had written seed 2027's
  N2V2 pits file. The committed script was run again unchanged; it skips only finished files. Before that rerun, the
  score writer was made atomic: it writes `FILE.tsv.tmp` beside the target and renames it over the target once
  complete, so a stopped run can't leave a partial file under the final name. The 35 files written before the change
  were checked like the rest. The new seeds' prediction TIFFs were deleted once every score file existed; seed 2026's
  stay, because gate 38 re-scores them. Gate 44 re-derives the block above from the 54 score files.

**Post hoc (the owner's question, asked before the runs finished): whose seeds widen the intervals?**
`tools/experiments/b44_seed_spread.py` gives each method's mean per seed from the same score files, then (the
owner's follow-up) splits each set's standard error of DORA − better CAREamics into its image part (the
seed-averaged per-image differences, sd / √n) and its seed part (the three per-seed mean differences, sd / √3):

<!-- b44-seed-spread -->
```text
post-hoc: each method's mean PSNR per seed (2026 / 2027 / 2028), its spread and sd over the seeds (dB)
set                  method     2026     2027     2028  spread     sd
fmd                  DORA     33.244   33.348   33.427   0.183  0.092
fmd                  N2V      31.482   31.604   31.570   0.122  0.063
fmd                  N2V2     31.438   32.252   31.969   0.814  0.413
deepbacs-mreb        DORA     26.797   26.639   26.780   0.158  0.087
deepbacs-mreb        N2V      27.007   26.590   27.086   0.495  0.266
deepbacs-mreb        N2V2     27.041   26.836   27.135   0.299  0.153
deepbacs-nucleoid    DORA     34.420   34.828   34.532   0.408  0.211
deepbacs-nucleoid    N2V      34.695   34.614   34.111   0.584  0.316
deepbacs-nucleoid    N2V2     34.581   34.737   34.283   0.453  0.230
zerocost-care2d      DORA     19.121   19.147   19.123   0.026  0.015
zerocost-care2d      N2V      19.290   19.237   19.263   0.053  0.026
zerocost-care2d      N2V2     19.352   19.374   19.320   0.054  0.027
mdc25-tribolium-2d   DORA     18.381   18.540   18.532   0.159  0.089
mdc25-tribolium-2d   N2V      17.772   17.805   17.776   0.033  0.018
mdc25-tribolium-2d   N2V2     18.259   18.310   18.130   0.180  0.093
biosr-ccps-2d        DORA     28.824   28.693   28.655   0.169  0.089
biosr-ccps-2d        N2V      28.888   28.218   28.559   0.670  0.335
biosr-ccps-2d        N2V2     28.955   25.959   28.246   2.995  1.565

post-hoc: DORA - better CAREamics, its standard error from the images and from the seeds; DORA's seed sd for
the set's mean and for a single image (averaged over images) (dB)
set                      n better SE images SE seeds seeds/img DORA sd set DORA sd image
fmd                     48   N2V2     0.231    0.205      0.89       0.092         0.300
deepbacs-mreb            5   N2V2     0.022    0.047      2.13       0.087         0.087
deepbacs-nucleoid        2   N2V2     0.116    0.119      1.03       0.211         0.211
zerocost-care2d          2   N2V2     0.005    0.011      2.26       0.015         0.015
mdc25-tribolium-2d    4000   N2V2     0.009    0.081      8.69       0.089         0.127
biosr-ccps-2d          576    N2V     0.009    0.160     17.43       0.089         0.093
```
<!-- /b44-seed-spread -->

- **DORA's seeds are the steadier side.** On all six sets, DORA's seed sd is at most the better CAREamics variant's
  (0.015–0.211 dB). On FMD it is 0.09 dB against N2V2's 0.41. On Tribolium (0.09 against 0.09) and the nucleoid set
  (0.21 against 0.23) the two are about equal. An sd from three seeds is itself uncertain by a factor of several, so
  read the ordering, not the values.
- **On the pits, one CAREamics run sets the interval.** N2V2's seed-2027 run scored 25.96 dB against 28.96 and
  28.25 for its other seeds. It is more than 1 dB below seed 2028 on 475 of the 576 test images, so the whole run is
  low, not a few images. It trained its full budget normally (30 × 50 steps, 283 s, no errors in its log), after the
  restart, not during it. Noise2Void's seed 2027 was its lowest too (28.22 dB). N2V2's low mean makes Noise2Void the
  comparison there, and Noise2Void's own 0.67 dB spread sets the t interval. Seeds are part of the pre-registration, so
  nothing was rerun.
- **Where the width comes from.** On the two large sets, the seeds set it: the image part of the standard error is
  0.009 dB on Tribolium and on the pits, its seed part 9 and 17 times that. On FMD the two are about equal (0.23 and
  0.21). On the two large sets DORA's seed effect moves the whole set together: its sd is 0.09 dB for the set's mean
  on both, against 0.09 (the pits) and 0.13 (Tribolium) for a single image. On FMD single images move 0.30 dB between
  seeds and average out to 0.09 over 48 images. On the two-image sets the image part is small too, but it is an sd from one degree of
  freedom: those intervals describe those two images, not other images of their kind.
- **What this says about variance reduction on DORA's side (an exponential moving average of the weights, row 47):
  little room.** DORA's set-level seed sd is at most 0.21 dB, and about 0.09 on FMD, Tribolium, the pits and MreB.
  Halving it would move the seed part of the standard error from 0.16 to about 0.15 dB on the pits, where CAREamics'
  Noise2Void seeds spread 0.67 dB, and from 0.08 to about 0.06 on Tribolium, and would change no reading. (That takes
  DORA's and CAREamics' seed effects as independent: the same seed number drives unrelated generators in the two
  tools, so the covariance three seeds show is chance.) The intervals
  are wide because of the t multiplier at 2 degrees of freedom (4.303) and CAREamics' seed spread; more seeds would
  narrow them, a steadier DORA hardly would.
- **Owner decision (2026-11-29, after this readout): no quality pass before the blind submission.** By part B's rule
  none is required (no set reads behind), and chasing MreB's −0.27 dB on five images first would undercut the gate set
  in advance. Brick 44 finishes with part C, then the blind submission; EMA moves down the backlog (PATHWAY.md).

### C. CAREamics as its documentation says

Part B gave CAREamics DORA's budget. Part C runs it the way its documentation's multi-image 2D example does
(`create_n2v_config(patch_size=(64, 64), batch_size=64, num_epochs=100)`, everything else at its defaults, so the
steps per epoch come from the data; prediction tiled 128 with overlap 48), Noise2Void and N2V2 each its own run,
CAREamics 0.3.5 on this 4-thread CPU, seed 2026 only, part B's sets and scoring. A run whose first epoch projected
100 epochs past 4 hours stopped after it; its test score is the model's at that point, at cutoff and not read. Each
set's reading is DORA's three-seed mean from part B minus the better documented variant, by part B's 0.3 dB rule
without an interval. A measurement: nothing ships from it. `tools/experiments/b44_documented.sh` ran it;
`tools/experiments/b44_documented_reading.py` wrote this block from its timing and score files, part B's score files
and DORA's training logs:

<!-- b44-documented -->
```text
part C: CAREamics 0.3.5 as documented (BSD68 example: patch 64, batch 64, 100 epochs, steps per epoch from the
data; prediction tiled 128, overlap 48), seed 2026, this CPU; a run whose first epoch projects 100 epochs past
4 h stops after it, and its score is at cutoff, not as documented, and not read
set                  run   epochs  train s epoch 1 s median 2+  ratio 100 epochs  PSNR dB
deepbacs-nucleoid    N2V      100   2074.0      28.2      20.4   1.38        run  34.5958
deepbacs-nucleoid    N2V2     100   1906.8      23.8      18.9   1.26        run  34.7720
deepbacs-mreb        N2V      100   2509.6      28.2      25.0   1.13        run  27.1488
deepbacs-mreb        N2V2     100   2177.8      24.1      21.7   1.11        run  27.2031
zerocost-care2d      N2V      100   6175.7      86.9      60.8   1.43        run  19.2936
zerocost-care2d      N2V2     100   7268.5      81.8      71.7   1.14        run  19.3135
fmd                  N2V        1    766.4     754.2         -      -     21.0 h  31.1699 at cutoff
fmd                  N2V2       1    827.6     815.8         -      -     22.7 h  29.9976 at cutoff
biosr-ccps-2d        N2V        1   1371.5    1350.4         -      -     37.5 h  28.8596 at cutoff
biosr-ccps-2d        N2V2       1   1319.1    1298.2         -      -     36.1 h  29.1077 at cutoff
mdc25-tribolium-2d   N2V        1    572.1     439.5         -      -     12.2 h  17.7788 at cutoff
mdc25-tribolium-2d   N2V2       1    543.7     411.6         -      -     11.4 h  18.1412 at cutoff

per set: DORA's three-seed mean (part B's score files) - the better documented variant; competitive at -0.3 dB
or more, behind below, no interval
set deepbacs-nucleoid: 2 test images; DORA 34.5933 (seed 2026: 34.4197)
training: DORA 173 s (three-seed mean); documented N2V 2074 s (12.0x), N2V2 1907 s (11.0x)
documented N2V 34.5958, N2V2 34.7720; better: N2V2; DORA - N2V2 = -0.1787 dB
reading: competitive
set deepbacs-mreb: 5 test images; DORA 26.7384 (seed 2026: 26.7967)
training: DORA 176 s (three-seed mean); documented N2V 2510 s (14.2x), N2V2 2178 s (12.4x)
documented N2V 27.1488, N2V2 27.2031; better: N2V2; DORA - N2V2 = -0.4647 dB
reading: behind
set zerocost-care2d: 2 test images; DORA 19.1302 (seed 2026: 19.1208)
training: DORA 155 s (three-seed mean); documented N2V 6176 s (39.9x), N2V2 7268 s (47.0x)
documented N2V 19.2936, N2V2 19.3135; better: N2V2; DORA - N2V2 = -0.1833 dB
reading: reported, not read (Q20)
set fmd: 48 test images; DORA 33.3396 (seed 2026: 33.2439)
training: DORA 334 s (three-seed mean); documented N2V 766 s (stopped after 1 epoch), N2V2 828 s (stopped after 1 epoch)
documented N2V 31.1699 (at cutoff, 1 of 100 epochs), N2V2 29.9976 (at cutoff, 1 of 100 epochs)
reading: not run as documented (projected N2V 21.0 h, N2V2 22.7 h), not read
set biosr-ccps-2d: 576 test images; DORA 28.7243 (seed 2026: 28.8241)
training: DORA 174 s (three-seed mean); documented N2V 1372 s (stopped after 1 epoch), N2V2 1319 s (stopped after 1 epoch)
documented N2V 28.8596 (at cutoff, 1 of 100 epochs), N2V2 29.1077 (at cutoff, 1 of 100 epochs)
reading: not run as documented (projected N2V 37.5 h, N2V2 36.1 h), not read
set mdc25-tribolium-2d: 4000 test images; DORA 18.4844 (seed 2026: 18.3813)
training: DORA 157 s (three-seed mean); documented N2V 572 s (stopped after 1 epoch), N2V2 544 s (stopped after 1 epoch)
documented N2V 17.7788 (at cutoff, 1 of 100 epochs), N2V2 18.1412 (at cutoff, 1 of 100 epochs)
reading: not run as documented (projected N2V 12.2 h, N2V2 11.4 h), not read
```
<!-- /b44-documented -->

**Reading, by the pre-registered rule.**
- **Two sets are read: the nucleoid set competitive (−0.18 dB), MreB behind (−0.46 dB).** Run as documented, N2V2 is
  the better CAREamics variant on both, and on both it took 11–12 times DORA's training time (Noise2Void 12–14 times).
- **MreB is behind under part C and unresolved under part B.** Part B, at DORA's budget with three seeds, put DORA
  −0.27 dB behind N2V2 with the interval [−0.47, −0.06]. Here N2V2 run as documented scores 27.20 dB, +0.16 dB over
  its own seed-2026 run at part B's budget (Noise2Void +0.14). CAREamics' N2V2 seeds spread 0.30 dB on MreB in part B
  (sd 0.15), so one documented run's shift is within its seed spread. Whatever the shift is, it comes from the whole
  documented recipe (batch 64, steps per epoch from the data, 100 epochs, tiled prediction), not from the longer
  budget alone; part C changes them together. Both readings stand side by side; per the owner's decision (part B) no
  quality pass comes before the blind submission, and part C ships nothing.
- **The nucleoid set:** N2V2 as documented scores +0.19 dB over its part B seed-2026 run, Noise2Void −0.10 (part B's
  N2V2 seed spread there: 0.45 dB).
- **CARE 2D, reported, not read (Q20):** DORA − N2V2 = −0.18 dB. Neither variant does more than the noisy input
  (19.28 dB): Noise2Void +0.015, N2V2 +0.035. Against part B's seed 2026, Noise2Void moved +0.004 dB and N2V2 −0.04.
  These two runs took 40 and 47 times DORA's training time.
- **FMD, the pits and Tribolium have no part C reading.** On all six of their runs the first epoch alone took
  412–1,350 s, projecting 11.4–37.5 hours for 100 epochs, so each stopped after it. Their scores at the cutoff are
  in the block and aren't read in either direction.
- **Training times, as context.** DORA's are part B's and brick 38's runs (146–193 s per set, FMD 321–348 s), made in
  other sessions of this kind of 4-thread container, so the ratios are approximate. For the completed runs, epoch 1
  took 1.11–1.43 times the median of epochs 2–100 (warm-up included in epoch 1). Between the variants: N2V2 trained
  8% and 13% faster than Noise2Void on the two DeepBacs sets and 18% slower on CARE 2D; its first epoch was 8% slower
  on FMD and 4% and 6% faster on the pits and Tribolium. One run each, measured, with no cause claimed.
- **Disclosed: two runs restarted from scratch, none rerun that had a score.** The first runner was tied to a 2-hour
  background task limit, which would have cut the longer runs, so once nucleoid Noise2Void was scored it was stopped
  and the committed script relaunched as a detached process; the nucleoid N2V2 run it had begun seconds before started
  again from the beginning. Later a container restart killed CARE 2D's Noise2Void run about 40 minutes into training;
  the script (which reruns any run without a timing file from the start) was relaunched unchanged. The four finished
  runs were untouched. Each recorded time covers one uninterrupted run. After the runs, the script's eval label was
  changed to mark a run the 4-hour rule stopped (the six stopped runs' eval files in `runs/b44/documented/` carry the
  old label; their `summary.txt` lines and this block always marked them).

### D. The sealed exam: BioSR+ microtubules

A set this project had never downloaded, fixed with its split, its scoring and three predictions before the download
(the split: cells in numeric `Cell_NNN` order, the last ⌈N/6⌉ test, every level and raw SIM frame as found).
`tools/experiments/b44_exam.sh` downloaded `Microtubules.zip` (Zenodo MD5 and size verified; its SHA-256 is now pinned in
the manifest), found the published 43 cells × 8 levels × 9 frames, exported 2,520 training and 576 test planes (cells
036–043 test), trained DORA's default and CAREamics Noise2Void and N2V2 once each at brick 38's budget (seed 2026), and
scored them once with CARE's protocol:

<!-- b44-exam -->
```text
sealed exam: BioSR+ microtubules, 576 test images (8 signal levels), CARE's protocol, PSNR (dB)
level       n   noisy bilateral    DORA     N2V    N2V2  DORA - better
L01       72   18.60     23.46   27.99   24.42   22.98  +3.57
L02       72   21.58     26.61   30.39   26.18   25.47  +4.21
L03       72   23.38     28.32   31.73   27.79   26.46  +3.95
L04       72   24.54     29.25   32.36   28.93   27.23  +3.43
L05       72   25.29     29.81   32.70   29.67   27.91  +3.02
L06       72   25.87     30.24   32.92   30.25   28.50  +2.68
L07       72   26.47     30.67   33.20   30.81   29.14  +2.38
L08       72   26.96     31.01   33.35   31.27   29.64  +2.08
all       576   24.08     28.67   31.83   28.67   27.17  +3.16
unrounded: DORA 31.8314, N2V 28.6665, N2V2 27.1662, bilateral 28.6731; better CAREamics variant: N2V
reading (brick 38's rule): competitive (DORA - N2V = +3.1648 dB)
prediction 1 (within 0.3 dB of N2V overall): held
prediction 2 (behind at L01, ahead at L08): failed (+3.57 and +2.08 dB)
prediction 3 (at least 2 dB above bilateral overall): held (+3.16 dB)
```
<!-- /b44-exam -->

- **Reading (brick 38's rule): competitive, by a wide margin.** DORA's default scores 31.83 dB against 28.67 for
  CAREamics' Noise2Void (the better variant here) and 27.17 for N2V2, and is ahead at every signal level, most at the
  dimmest (+3.57 and +4.21 dB at levels 1 and 2). The noise check called all 2,520 training frames independent, so
  DORA's U-Net did the set alone, as on the pits. Both CAREamics variants got exactly DORA's budget (30 × 50 steps of
  16 patches, 270 and 290 s); CAREamics trained as its documentation says is part C's question, not this one's.
- **The predictions:** (1) as written, "DORA within 0.3 dB of the better CAREamics variant overall", and as the
  committed script scores it (at least that variant − 0.3 dB, brick 38's competitive rule), it held. Read as the
  near-parity I expected from the pits (−0.13 dB there), it failed: DORA is 3.16 dB ahead. (2) "Behind at the lowest
  level and ahead at the highest" failed: ahead everywhere, by the most at the lowest. (3) "At least 2 dB above the
  bilateral filter" held (+3.16 dB). Why the margin is so much larger than on the pits isn't known; nothing in this
  single run separates the explanations (the frames' size, how each tool normalizes eight signal levels, the structure
  itself), and none is claimed.
- **Post-hoc reading note (owner's question, after the score): the exam doesn't reach part A's clean end.** At the
  brightest level DORA still gains 6.39 dB over the raw frame (26.96 → 33.35 dB) and harms nothing, but that level is
  far noisier than the FMD levels where part A's harm starts (untouched input around 33–36 dB at avg4–avg8, on FMD's
  8-bit scale; the two scales aren't directly comparable). So BioSR+ shows the noisy end is safe; it can't say whether
  FMD's shared-capture reference made part A look harsher than clean raw microscopy would.
- **Disclosed: the first run crashed, before any score.** The 2D export filled the disk (these frames are 512 × 512,
  twice the pits', which the space estimate had missed). The fix was operational only: the raw Tribolium download was
  deleted (no gate reads it; its 2D export, which the scoreboard uses, stays, and `tools/fetch_ext.sh mdc25-tribolium`
  restores it against its pins), and the committed script ran again unchanged. Its first run's logs are kept in
  `runs/b44/exam/` (`run1_fetch.log`, `run1_crash.log`). After scoring, the raw microtubules files were deleted too;
  the 2D export and the score files stay, and gate 44 re-derives this block from them.

## The AI4Life-MDC24 blind submission

Pre-registered in PATHWAY.md (`cbd0f5e`) before any MDC24 data was downloaded; the scripts and the container
(`tools/mdc24/`, `9aa1ec1`) were committed and pushed before any board was trained. One upload per board, the owner's;
the bar per board is the best published CAREamics entry − 0.3 dB SI-PSNR. Each board's record below is written before
its score exists; the score is added once the leaderboard shows it.

**Structured noise 1: Hagen et al.** (Zenodo 10925855, 79 uint16 images of 1024², pinned as `mdc24-hagen`; bar
**30.5962**)
- **Trained** 2026-11-29 by `tools/mdc24/train.sh hagen` in 331 s on this 4-thread CPU. The noise check called 4 of
  the 79 training images correlated, so the routed default trained both networks: the U-Net (content hash
  `sha256:c356e79b850cbf5c91b2e3a5bfbbdda56ec538fef965fd0b60cb4690c4e835fa`) and the structured-blind-spot dilated
  network (`sha256:9f5c4676a5dc6e5b1fea21032b52aaef76e058b3b8d4cb9ef8fc6e5cd31ab7fa`). The challenge calls this board
  structured noise; DORA's check sees mostly independent noise, and, as shipped, decides routing once per stack: on the
  denoised stack it found 0 of 9 sampled planes correlated, so every plane went through the U-Net (the output's
  Software tag records it). A post-hoc note, not a change: the recipe is fixed.
- **Container:** `tools/mdc24/build.sh hagen` at `9aa1ec1`: image `sha256:f3fe3a979c559b74311be50dc92be443c9d278b656e9772aadd862f1be4ff216`
  (279 MB), archive `dora-mdc24-hagen.tar.gz` (77,968,363 bytes, SHA-256
  `fe2ca5860b946b87b07df51c3dec504ef1d9926271a6a02b6f5a128aeda177ab`). `tools/mdc24/test_run.sh hagen` passed: with no
  network, a read-only input and a `/tmp` volume, it wrote `image-stack-denoised/noisy.tif` (IYX, 79 planes of 1024²,
  float32, the input's resolution tags: ResolutionUnit 1, as the challenge's inputs carry), byte-identical to the
  same executable run outside the container. 0.69 s per plane on this CPU, about 300 MB peak memory.
- **Score:** none. *Closed 2026-12-06 (owner), not submitted:* late entries go through the organisers
  (ai4life@fht.org), who had not replied by the parking date, so nothing was uploaded to any board (PATHWAY.md's
  note). The record above stands as written; the challenge never ran this container.

## Quality pass Q3: a per-pixel posterior blend (gate 45)

Pre-registered in PATHWAY.md (`0bb414b`) before any of its code existed; the code (`7207df3`) was committed before
anything was measured and pushed before the test ran. Reproduce: `tools/experiments/q3_blend.sh`. **Question:** brick 44
part A found that every path pilots run harms cleaner images. Does leaning the Noise2Void output back toward the input,
wherever it disagrees with the input by more than noise explains, remove that harm without costing the noisy images?
**Candidate:** out = ŷ + w (x − ŷ), w = σ²_prior / (σ²_prior + σ²_n), σ²_prior = max(0, mean_k((x − ŷ)²) − σ²_n), on the
whole frame after inference; eight arms (σ²_n from NoiseCalibration, N1, or the frame's Immerkær σ², N2; k = 5 or 9;
with or without one 3 × 3 edge-aware pass). **Bars, per path, on test_mix:** (1) part A's rule at every level; (2) at most
0.05 dB lost at raw (all 48 images and each network's), at most 0.10 dB elsewhere where the path already passed part A's
rule. Adopted only if all four paths pass both. The trust map (per 64 × 64 tile, the mean weight w̄ above one global τ)
ships on its own: at least 80% of each failing path's harmed tiles flagged at avg4–avg16, at most 10% of A1–A3's raw tiles.

**Validation** (FMD's validation plan, seed 2026, 46 images per level; never test_mix): the guard, every arm's cells
(path level: blended − input, harmed of 46, bar 1, bar 2), the choice by the rule, and τ with the chosen arm:

<!-- q3-validation -->
```text
Q3 validation (seed 2026, FMD's validation plan, one frame per FOV and level): 8 arms, FMD's protocol
guard: each arm's median noise variance over every image and path per level (raw, avg2, avg4, avg8, avg16), ratio to raw
arm N1,k5,plain    3.431e-03 2.710e-03 1.827e-03 1.189e-03 9.284e-04  ratios 1.000 0.790 0.533 0.346 0.271  falls: yes  ran on 874/874
arm N1,k5,smooth   3.431e-03 2.710e-03 1.827e-03 1.189e-03 9.284e-04  ratios 1.000 0.790 0.533 0.346 0.271  falls: yes  ran on 874/874
arm N1,k9,plain    3.431e-03 2.710e-03 1.827e-03 1.189e-03 9.284e-04  ratios 1.000 0.790 0.533 0.346 0.271  falls: yes  ran on 874/874
arm N1,k9,smooth   3.431e-03 2.710e-03 1.827e-03 1.189e-03 9.284e-04  ratios 1.000 0.790 0.533 0.346 0.271  falls: yes  ran on 874/874
arm N2,k5,plain    1.551e-03 9.306e-04 5.471e-04 3.251e-04 2.012e-04  ratios 1.000 0.600 0.353 0.210 0.130  falls: yes  ran on 874/874
arm N2,k5,smooth   1.551e-03 9.306e-04 5.471e-04 3.251e-04 2.012e-04  ratios 1.000 0.600 0.353 0.210 0.130  falls: yes  ran on 874/874
arm N2,k9,plain    1.551e-03 9.306e-04 5.471e-04 3.251e-04 2.012e-04  ratios 1.000 0.600 0.353 0.210 0.130  falls: yes  ran on 874/874
arm N2,k9,smooth   1.551e-03 9.306e-04 5.471e-04 3.251e-04 2.012e-04  ratios 1.000 0.600 0.353 0.210 0.130  falls: yes  ran on 874/874
cells (path level: blended - input, harmed, bar 1, bar 2): per arm
arm N1,k5,plain: A1 raw: +4.68 0/46 yes NO; A2 raw: +5.51 0/46 yes NO; A3 raw: +5.06 0/46 yes NO; A1 avg2: +3.68 1/46 yes NO; A2 avg2: +4.40 0/46 yes NO; A3 avg2: +3.92 0/46 yes NO; A4 avg2: +4.35 0/46 yes NO; A1 avg4: +2.13 9/46 NO n/a; A2 avg4: +2.84 3/46 yes yes; A3 avg4: +2.29 4/46 yes yes; A4 avg4: +2.80 3/46 yes yes; A1 avg8: +0.22 18/46 NO n/a; A2 avg8: +1.08 9/46 NO n/a; A3 avg8: +0.41 14/46 NO n/a; A4 avg8: +1.19 5/46 NO n/a; A1 avg16: -2.33 34/46 NO n/a; A2 avg16: -1.23 30/46 NO n/a; A3 avg16: -2.05 36/46 NO n/a; A4 avg16: -0.85 22/46 NO n/a
arm N1,k5,plain: cells passed 3/19, mean PSNR 35.5831
arm N1,k5,smooth: A1 raw: +4.84 0/46 yes NO; A2 raw: +5.67 0/46 yes NO; A3 raw: +5.20 0/46 yes NO; A1 avg2: +3.79 1/46 yes yes; A2 avg2: +4.52 0/46 yes NO; A3 avg2: +4.02 0/46 yes yes; A4 avg2: +4.46 0/46 yes NO; A1 avg4: +2.20 9/46 NO n/a; A2 avg4: +2.92 3/46 yes yes; A3 avg4: +2.37 4/46 yes yes; A4 avg4: +2.87 3/46 yes yes; A1 avg8: +0.27 18/46 NO n/a; A2 avg8: +1.14 8/46 NO n/a; A3 avg8: +0.49 14/46 NO n/a; A4 avg8: +1.24 5/46 NO n/a; A1 avg16: -2.29 34/46 NO n/a; A2 avg16: -1.16 30/46 NO n/a; A3 avg16: -1.98 36/46 NO n/a; A4 avg16: -0.79 21/46 NO n/a
arm N1,k5,smooth: cells passed 5/19, mean PSNR 35.6699
arm N1,k9,plain: A1 raw: +4.78 0/46 yes NO; A2 raw: +5.81 0/46 yes NO; A3 raw: +5.25 0/46 yes NO; A1 avg2: +3.72 1/46 yes yes; A2 avg2: +4.57 0/46 yes NO; A3 avg2: +4.02 0/46 yes yes; A4 avg2: +4.51 0/46 yes yes; A1 avg4: +2.11 9/46 NO n/a; A2 avg4: +2.86 3/46 yes yes; A3 avg4: +2.28 4/46 yes yes; A4 avg4: +2.83 3/46 yes yes; A1 avg8: +0.13 18/46 NO n/a; A2 avg8: +0.98 9/46 NO n/a; A3 avg8: +0.30 14/46 NO n/a; A4 avg8: +1.13 5/46 NO n/a; A1 avg16: -2.46 34/46 NO n/a; A2 avg16: -1.42 32/46 NO n/a; A3 avg16: -2.27 37/46 NO n/a; A4 avg16: -0.97 24/46 NO n/a
arm N1,k9,plain: cells passed 6/19, mean PSNR 35.5843
arm N1,k9,smooth: A1 raw: +4.90 0/46 yes NO; A2 raw: +5.93 0/46 yes NO; A3 raw: +5.35 0/46 yes NO; A1 avg2: +3.80 1/46 yes yes; A2 avg2: +4.65 0/46 yes yes; A3 avg2: +4.10 0/46 yes yes; A4 avg2: +4.58 0/46 yes yes; A1 avg4: +2.15 9/46 NO n/a; A2 avg4: +2.91 3/46 yes yes; A3 avg4: +2.33 4/46 yes yes; A4 avg4: +2.86 3/46 yes yes; A1 avg8: +0.16 18/46 NO n/a; A2 avg8: +1.02 8/46 NO n/a; A3 avg8: +0.34 14/46 NO n/a; A4 avg8: +1.16 5/46 NO n/a; A1 avg16: -2.43 34/46 NO n/a; A2 avg16: -1.39 31/46 NO n/a; A3 avg16: -2.23 37/46 NO n/a; A4 avg16: -0.95 24/46 NO n/a
arm N1,k9,smooth: cells passed 7/19, mean PSNR 35.6432
arm N2,k5,plain: A1 raw: +2.03 0/46 yes NO; A2 raw: +2.18 0/46 yes NO; A3 raw: +2.06 0/46 yes NO; A1 avg2: +1.71 0/46 yes NO; A2 avg2: +1.86 0/46 yes NO; A3 avg2: +1.75 0/46 yes NO; A4 avg2: +1.82 0/46 yes NO; A1 avg4: +1.35 0/46 yes n/a; A2 avg4: +1.46 0/46 yes NO; A3 avg4: +1.37 0/46 yes NO; A4 avg4: +1.49 0/46 yes NO; A1 avg8: +0.99 0/46 yes n/a; A2 avg8: +1.08 0/46 yes n/a; A3 avg8: +1.00 0/46 yes n/a; A4 avg8: +1.11 0/46 yes n/a; A1 avg16: +0.64 0/46 yes n/a; A2 avg16: +0.71 1/46 yes n/a; A3 avg16: +0.65 0/46 yes n/a; A4 avg16: +0.73 1/46 yes n/a
arm N2,k5,plain: cells passed 9/19, mean PSNR 34.9443
arm N2,k5,smooth: A1 raw: +2.04 0/46 yes NO; A2 raw: +2.18 0/46 yes NO; A3 raw: +2.06 0/46 yes NO; A1 avg2: +1.71 0/46 yes NO; A2 avg2: +1.86 0/46 yes NO; A3 avg2: +1.75 0/46 yes NO; A4 avg2: +1.82 0/46 yes NO; A1 avg4: +1.36 0/46 yes n/a; A2 avg4: +1.46 0/46 yes NO; A3 avg4: +1.38 0/46 yes NO; A4 avg4: +1.49 0/46 yes NO; A1 avg8: +1.00 0/46 yes n/a; A2 avg8: +1.09 0/46 yes n/a; A3 avg8: +1.00 0/46 yes n/a; A4 avg8: +1.11 0/46 yes n/a; A1 avg16: +0.65 0/46 yes n/a; A2 avg16: +0.72 1/46 yes n/a; A3 avg16: +0.66 0/46 yes n/a; A4 avg16: +0.74 1/46 yes n/a
arm N2,k5,smooth: cells passed 9/19, mean PSNR 34.9502
arm N2,k9,plain: A1 raw: +2.13 0/46 yes NO; A2 raw: +2.29 0/46 yes NO; A3 raw: +2.15 0/46 yes NO; A1 avg2: +1.77 0/46 yes NO; A2 avg2: +1.94 0/46 yes NO; A3 avg2: +1.82 0/46 yes NO; A4 avg2: +1.90 0/46 yes NO; A1 avg4: +1.40 0/46 yes n/a; A2 avg4: +1.51 0/46 yes NO; A3 avg4: +1.41 0/46 yes NO; A4 avg4: +1.54 0/46 yes NO; A1 avg8: +1.01 0/46 yes n/a; A2 avg8: +1.10 0/46 yes n/a; A3 avg8: +1.02 0/46 yes n/a; A4 avg8: +1.13 0/46 yes n/a; A1 avg16: +0.65 0/46 yes n/a; A2 avg16: +0.72 1/46 yes n/a; A3 avg16: +0.66 0/46 yes n/a; A4 avg16: +0.74 1/46 yes n/a
arm N2,k9,plain: cells passed 9/19, mean PSNR 34.9921
arm N2,k9,smooth: A1 raw: +2.13 0/46 yes NO; A2 raw: +2.29 0/46 yes NO; A3 raw: +2.16 0/46 yes NO; A1 avg2: +1.78 0/46 yes NO; A2 avg2: +1.94 0/46 yes NO; A3 avg2: +1.82 0/46 yes NO; A4 avg2: +1.90 0/46 yes NO; A1 avg4: +1.40 0/46 yes n/a; A2 avg4: +1.51 0/46 yes NO; A3 avg4: +1.42 0/46 yes NO; A4 avg4: +1.54 0/46 yes NO; A1 avg8: +1.01 0/46 yes n/a; A2 avg8: +1.11 0/46 yes n/a; A3 avg8: +1.02 0/46 yes n/a; A4 avg8: +1.13 0/46 yes n/a; A1 avg16: +0.65 0/46 yes n/a; A2 avg16: +0.72 1/46 yes n/a; A3 avg16: +0.66 0/46 yes n/a; A4 avg16: +0.75 1/46 yes n/a
arm N2,k9,smooth: cells passed 9/19, mean PSNR 34.9946
chosen arm: N2,k9,smooth (9/19 cells, mean PSNR 34.9946)
trust threshold (chosen arm; the smallest tau flagging at most 10% of each of A1-A3's raw validation tiles): tau 0.9050 (A1 0.8769, A2 0.9023, A3 0.9050)
```
<!-- /q3-validation -->

**Test** (test_mix, 48 images per level, the chosen arm once; per path the means, harmed images, bars 1 and 2 and part A's
rule without the blend, then the networks', modalities' and the trust map's lines):

<!-- q3-test-raw -->
```text
Q3 test level raw (test_mix, FMD's protocol), arm N2,k9,smooth, tau 0.9050
path                   input unblended  blended  change  harmed  bar1 bar2 rule unblended
A1 bundled             27.22     32.15    29.79   +2.57    0/48  yes  NO   yes
    networks: single 48: 32.15 -> 29.79
    modalities: Confocal 20: 32.70 -> 31.29; TwoPhoton 16: 31.98 -> 30.68; WideField 12: 31.45 -> 26.08
    trust: raw tiles flagged 39/3072
A2 default (raw)       27.22     33.24    30.02   +2.80    0/48  yes  NO   yes
    networks: U-Net 36: 33.74 -> 31.37; structured 12: 31.76 -> 25.96
    modalities: Confocal 20: 34.45 -> 31.64; TwoPhoton 16: 32.86 -> 31.04; WideField 12: 31.76 -> 25.96
    trust: raw tiles flagged 195/3072
A3 adapt (app)         27.22     32.62    29.85   +2.63    0/48  yes  NO   yes
    networks: single 48: 32.62 -> 29.85
    modalities: Confocal 20: 33.30 -> 31.42; TwoPhoton 16: 32.26 -> 30.79; WideField 12: 31.96 -> 25.97
    trust: raw tiles flagged 245/3072
```
<!-- /q3-test-raw -->

<!-- q3-test-avg2 -->
```text
Q3 test level avg2 (test_mix, FMD's protocol), arm N2,k9,smooth, tau 0.9050
path                   input unblended  blended  change  harmed  bar1 bar2 rule unblended
A1 bundled             30.08     33.21    32.09   +2.01    0/48  yes  NO   yes
    networks: single 48: 33.21 -> 32.09
    modalities: Confocal 20: 33.66 -> 33.97; TwoPhoton 16: 32.20 -> 32.05; WideField 12: 33.81 -> 29.00
A2 default (raw)       30.08     34.13    32.31   +2.23    0/48  yes  NO   yes
    networks: U-Net 36: 34.44 -> 33.45; structured 12: 33.19 -> 28.90
    modalities: Confocal 20: 35.57 -> 34.36; TwoPhoton 16: 33.04 -> 32.32; WideField 12: 33.19 -> 28.90
A3 adapt (app)         30.08     33.51    32.14   +2.07    0/48  yes  NO   yes
    networks: single 48: 33.51 -> 32.14
    modalities: Confocal 20: 34.49 -> 34.15; TwoPhoton 16: 32.41 -> 32.09; WideField 12: 33.35 -> 28.87
A4 default (avg2)      30.08     34.27    32.33   +2.25    0/48  yes  NO   yes
    networks: U-Net 36: 34.52 -> 33.46; structured 12: 33.53 -> 28.92
    modalities: Confocal 20: 35.60 -> 34.34; TwoPhoton 16: 33.18 -> 32.36; WideField 12: 33.53 -> 28.92
```
<!-- /q3-test-avg2 -->

<!-- q3-test-avg4 -->
```text
Q3 test level avg4 (test_mix, FMD's protocol), arm N2,k9,smooth, tau 0.9050
path                   input unblended  blended  change  harmed  bar1 bar2 rule unblended
A1 bundled             32.86     34.18    34.49   +1.63    0/48  yes  n/a  NO
    networks: single 48: 34.18 -> 34.49
    modalities: Confocal 20: 34.19 -> 36.26; TwoPhoton 16: 33.11 -> 34.14; WideField 12: 35.59 -> 32.02
    trust: harmed tiles flagged 0/702
A2 default (raw)       32.86     34.77    34.66   +1.80    0/48  yes  n/a  NO
    networks: U-Net 32: 35.75 -> 35.71; structured 16: 32.82 -> 32.57
    modalities: Confocal 20: 35.28 -> 36.48; TwoPhoton 16: 34.28 -> 34.46; WideField 12: 34.58 -> 31.91
    trust: harmed tiles flagged 27/424
A3 adapt (app)         32.86     34.28    34.53   +1.66    0/48  yes  n/a  NO
    networks: single 48: 34.28 -> 34.53
    modalities: Confocal 20: 34.75 -> 36.35; TwoPhoton 16: 33.52 -> 34.23; WideField 12: 34.52 -> 31.88
    trust: harmed tiles flagged 18/516
A4 default (avg4)      32.86     35.14    34.72   +1.86    0/48  yes  NO   yes
    networks: U-Net 32: 36.13 -> 35.79; structured 16: 33.14 -> 32.60
    modalities: Confocal 20: 35.80 -> 36.57; TwoPhoton 16: 34.59 -> 34.52; WideField 12: 34.77 -> 31.92
    trust: harmed tiles flagged 0/285
```
<!-- /q3-test-avg4 -->

<!-- q3-test-avg8 -->
```text
Q3 test level avg8 (test_mix, FMD's protocol), arm N2,k9,smooth, tau 0.9050
path                   input unblended  blended  change  harmed  bar1 bar2 rule unblended
A1 bundled             36.03     34.86    37.07   +1.04    0/48  yes  n/a  NO
    networks: single 48: 34.86 -> 37.07
    modalities: Confocal 20: 34.46 -> 38.92; TwoPhoton 16: 33.44 -> 35.85; WideField 12: 37.41 -> 35.60
    trust: harmed tiles flagged 1/1468
A2 default (raw)       36.03     35.33    37.25   +1.23    0/48  yes  n/a  NO
    networks: U-Net 32: 36.32 -> 37.91; structured 16: 33.36 -> 35.94
    modalities: Confocal 20: 35.78 -> 39.20; TwoPhoton 16: 34.85 -> 36.16; WideField 12: 35.23 -> 35.46
    trust: harmed tiles flagged 114/963
A3 adapt (app)         36.03     34.81    37.10   +1.07    0/48  yes  n/a  NO
    networks: single 48: 34.81 -> 37.10
    modalities: Confocal 20: 35.19 -> 39.04; TwoPhoton 16: 34.11 -> 35.93; WideField 12: 35.11 -> 35.43
    trust: harmed tiles flagged 182/1415
A4 default (avg8)      36.03     36.16    37.36   +1.33    0/48  yes  n/a  NO
    networks: U-Net 32: 37.03 -> 38.04; structured 16: 34.44 -> 36.00
    modalities: Confocal 20: 36.52 -> 39.27; TwoPhoton 16: 35.53 -> 36.35; WideField 12: 36.40 -> 35.52
    trust: harmed tiles flagged 31/586
```
<!-- /q3-test-avg8 -->

<!-- q3-test-avg16 -->
```text
Q3 test level avg16 (test_mix, FMD's protocol), arm N2,k9,smooth, tau 0.9050
path                   input unblended  blended  change  harmed  bar1 bar2 rule unblended
A1 bundled             39.70     35.50    40.26   +0.56    0/48  yes  n/a  NO
    networks: single 48: 35.50 -> 40.26
    modalities: Confocal 20: 34.52 -> 41.40; TwoPhoton 16: 34.49 -> 39.35; WideField 12: 38.49 -> 39.59
    trust: harmed tiles flagged 52/2198
A2 default (raw)       39.70     35.81    40.40   +0.69    1/48  yes  n/a  NO
    networks: U-Net 28: 37.70 -> 41.21; structured 20: 33.17 -> 39.26
    modalities: Confocal 20: 35.92 -> 41.67; TwoPhoton 16: 35.44 -> 39.53; WideField 12: 36.13 -> 39.42
    trust: harmed tiles flagged 293/2157
A3 adapt (app)         39.70     35.30    40.29   +0.59    0/48  yes  n/a  NO
    networks: single 48: 35.30 -> 40.29
    modalities: Confocal 20: 35.37 -> 41.54; TwoPhoton 16: 34.82 -> 39.39; WideField 12: 35.81 -> 39.39
    trust: harmed tiles flagged 432/2286
A4 default (avg16)     39.70     36.85    40.48   +0.78    1/48  yes  n/a  NO
    networks: U-Net 28: 38.95 -> 41.37; structured 20: 33.91 -> 39.24
    modalities: Confocal 20: 37.17 -> 41.79; TwoPhoton 16: 36.44 -> 39.64; WideField 12: 36.85 -> 39.42
    trust: harmed tiles flagged 247/2038
```
<!-- /q3-test-avg16 -->

**Reading, by the pre-registered rules.**
- **Not adopted** <!-- q3-verdict: not-adopted -->: bar 1 holds for every path at every level (0 or 1 of 48 images
  harmed, the blended mean above the untouched input everywhere), but bar 2 fails for all four: at raw the blend costs
  2.36 to 3.22 dB (A2 33.24 → 30.02), at avg2 1.12 to 1.94 dB, and A4 loses 0.42 dB at avg4. The safety comes from
  retreating toward the input. Nothing ships; the README's limitation stays.
- **Where it helps:** on the cleaner frames it lifts every path above both the input and its own unblended output: at
  avg16 A2 goes from 35.81 to 40.40 dB (input 39.70), at avg8 from 35.33 to 37.25 (input 36.03). That is the harm part A
  found, removed, at the price of raw.
- **Why the chosen arm retreats.** Validation picked N2,k9,smooth by the rule (every N2 arm passes 9 of 19 cells, the
  higher mean PSNR breaks the tie; N1's arms pass 3 to 7). Wherever the local residual power r² exceeds σ²_n, the weight
  is 1 − σ²_n / r², so the blend follows σ²_n's bias directly. N2's Immerkær σ² is the smaller (median 1.55e-3 at raw,
  N1 3.43e-3): on noisy frames the residual exceeds it even where ŷ is right, w stays high, and the output keeps much of
  the noise. N1 kept the denoising but overestimates the noise on clean frames (its median falls only to 0.271 of raw by
  avg16, N2 to 0.130, where averaging 16 captures predicts 0.0625), so it blends too little where the harm is (its best arm
  fails bar 1 at avg8 and avg16 in validation, 24 to 37 of 46 images harmed at avg16). Neither source falls as averaging
  predicts.
- **Per network** (test, A2 at raw): the U-Net's images go from 33.74 to 31.37 dB (−2.37), the structured network's (the
  12 widefield images) from 31.76 to 25.96 (−5.80). The correlated-noise images lose most, consistent with Immerkær
  underestimating correlated noise; σ²_n wasn't recorded per network, so that remains an explanation, not a measurement.
- **Trust map: not shipped** <!-- q3-trust: not-shipped -->. τ = 0.905 kept the raw false flags inside the cap (39, 195
  and 245 of 3,072 tiles for A1–A3: 1.3%, 6.3%, 8.0%), but it caught at most 18.9% of a failing path's harmed tiles (A3 at
  avg16, 432 of 2,286; A1 at avg4, 0 of 702), far from 80%. N2's weight is already high on raw tiles, so their 90th
  percentile leaves no room above it to tell harmed tiles apart.
- **After the verdict (post hoc, the owner's request; validation only, test_mix untouched; nothing ships from it):** per level,
  modality and the network the routed default picks, the noise variance measured against FMD's truth and N1's and N2's
  estimates of it (`blend-eval --validation-seed 2026 --noise-readout`):

<!-- q3-noise-readout -->
```text
Q3b, post hoc after Q3's verdict (validation only, seed 2026): noise variance measured against FMD's truth (normalized units;
an avgN input shares N of the truth's 50 captures, so this is sigma^2 (1/N - 1/50)) and N1's and N2's estimates over it (medians)
level  modality   network    images     measured   N1/meas   N2/meas
raw    Confocal   U-Net          22    3.256e-03     0.701     0.589
raw    TwoPhoton  U-Net           7    4.058e-03     0.754     0.785
raw    WideField  structured     17    1.094e-02     0.871     0.080
avg2   Confocal   U-Net          22    2.055e-03     0.712     0.561
avg2   TwoPhoton  U-Net           7    2.283e-03     0.785     0.756
avg2   WideField  structured     17    5.932e-03     0.841     0.086
avg4   Confocal   U-Net          18    1.057e-03     0.630     0.529
avg4   Confocal   structured      4    1.474e-03     1.744     0.595
avg4   TwoPhoton  U-Net           7    1.336e-03     0.831     0.734
avg4   WideField  structured     17    3.196e-03     0.970     0.098
avg8   Confocal   U-Net          16    4.688e-04     0.673     0.442
avg8   Confocal   structured      6    1.177e-03     2.281     0.526
avg8   TwoPhoton  U-Net           7    9.461e-04     0.775     0.777
avg8   WideField  structured     17    1.623e-03     1.131     0.122
avg16  Confocal   U-Net          16    2.516e-04     0.580     0.427
avg16  Confocal   structured      6    6.719e-04     3.647     0.570
avg16  TwoPhoton  U-Net           5    2.175e-04     1.158     1.102
avg16  TwoPhoton  structured      2    5.224e-04     4.909     1.317
avg16  WideField  structured     17    7.102e-04     1.531     0.182
measured variance against raw's (medians; averaging N captures with this truth predicts (1/N - 1/50) / (1 - 1/50)): raw 1.000 (predicted 1.000), avg2 0.685 (predicted 0.490), avg4 0.431 (predicted 0.235), avg8 0.264 (predicted 0.107), avg16 0.122 (predicted 0.043)
```
<!-- /q3-noise-readout -->

  Immerkær (N2) reads low everywhere: about half the measured variance on confocal, three quarters on two-photon, and
  0.08–0.18 on widefield, whose correlated noise its 3 × 3 Laplacian barely sees. NoiseCalibration (N1) reads low at raw
  (0.70–0.87) and climbs with averaging, overestimating 1.7–4.9× on the images routed to the structured network at
  avg4–avg16. The measured variance itself falls only to 0.122 of raw by avg16, where 16 of 50 shared captures predict
  0.043, so at the clean levels it holds more than noise (FMD's captures bleach, brick 43) and its ratios there are upper
  bounds on the estimators' bias. This goes to the backlog as Q3b; no estimator is built from it.
- **Disclosed:** the pre-registration was silent on a frame N1 can't calibrate; the code excludes such an arm from
  selection (the conservative reading, stated in `7207df3` before the run). It never applied: N1 calibrated all 874
  validation frame-path pairs. Validation ran on its own first; then the full gate set ran and the code was pushed; then
  the test ran once. Gate 45 recomputes the selection, the bars, the verdict and the trust readout from these blocks,
  checks each path's unblended mean and rule against part A's recorded blocks (they match), and, with the data and part A's
  models, reproduces every block.

## N2V2's pieces against the routed default (bricks 46–47)

Pre-registered in PATHWAY.md (`5f18f10`) before any of brick 46's code existed; brick 46's code (`4fe17fd`) and brick 47's
validation harness (`745ec05`) were pushed before anything was trained. Reproduce: `tools/experiments/n2v2_ablation.sh`.
**Question:** do N2V2's two changes (Höck et al. 2022) improve DORA's routed Noise2Void default, above all on MreB, where
brick 44 found DORA 0.27 dB behind CAREamics' N2V2 at the same budget (Q28)? **Arms:** B0 the routed default as shipped,
B1 median replacement of blind spots (both routed networks), B2 the U-Net without the global residual and the top skip
(the independent-noise network only), B3 both; brick 44 part B's sets, splits, budget and seeds (2026–2028).

- **B0 is part B's runs, reused.** Before anything else, today's build retrained two of them (seed 2026): the default on
  MreB (the U-Net path) and B2 on Tribolium (the dilated path), and both match part B's files bit for bit
  (`sha256:50daed2a…` and `sha256:fc24ae95…`). Every new training log's noise check matches B0's.
- **Where the U-Net option can't reach:** on Tribolium and CARE 2D every training image routes to the structured
  network, so B2 is B0 and B3 is B1 there, each confirmed by one retrained run:

<!-- n2v2-routing -->
```text
fmd: B0's noise check, every seed: 228 of 912 training images correlated (mixed)
deepbacs-mreb: B0's noise check, every seed: 0 of 30 training images correlated (independent only)
deepbacs-nucleoid: B0's noise check, every seed: 0 of 28 training images correlated (independent only)
zerocost-care2d: B0's noise check, every seed: 22 of 22 training images correlated (structured only)
mdc25-tribolium-2d: B0's noise check, every seed: 32000 of 32000 training images correlated (structured only)
biosr-ccps-2d: B0's noise check, every seed: 0 of 2880 training images correlated (independent only)
zerocost-care2d: B2 retrained with --n2v2-unet, seed 2026, equals B0 bit for bit (sha256:9c01b421d184b3966618536d33e2d11efee110475d960840be73d05d8346d6ea); B2 = B0 and B3 = B1 on every seed
mdc25-tribolium-2d: B2 retrained with --n2v2-unet, seed 2026, equals B0 bit for bit (sha256:fc24ae957cf1ca2a48648a13a2e02a70b1bc3175db55e8d03f96d46d8dc4e580); B2 = B0 and B3 = B1 on every seed
```
<!-- /n2v2-routing -->

**Selection, validation only** (each run's held-out training images; FMD: the validation plan of the run's seed, raw):

<!-- n2v2-validation -->
```text
brick 47 validation: mean PSNR (dB) on each training run's held-out images (FMD: its validation plan, raw)
set                 role     arm images            s2026    s2027    s2028     mean    vs B0
deepbacs-mreb       primary  B0  6/6/6           26.9546  25.8407  27.4646  26.7533
deepbacs-mreb       primary  B1  6/6/6           24.1508  23.2922  24.3560  23.9330  -2.8203
deepbacs-mreb       primary  B2  6/6/6           27.4332  26.5292  28.0563  27.3396  +0.5863
deepbacs-mreb       primary  B3  6/6/6           27.3725  26.5467  28.0028  27.3073  +0.5540
fmd                 guard    B0  46/46/46        33.8948  34.1575  34.0679  34.0401
fmd                 guard    B1  46/46/46        30.1696  30.2887  29.5310  29.9964  -4.0437
fmd                 guard    B2  46/46/46        34.3386  34.6138  34.6448  34.5324  +0.4923
fmd                 guard    B3  46/46/46        32.5715  33.4558  32.6879  32.9051  -1.1350
mdc25-tribolium-2d  guard    B0  6400/6400/6400  18.3304  18.6452  18.4982  18.4913
mdc25-tribolium-2d  guard    B1  6400/6400/6400  17.6950  17.8251  17.7991  17.7731  -0.7182
mdc25-tribolium-2d  guard    B2  6400/6400/6400  18.3304  18.6452  18.4982  18.4913  +0.0000
mdc25-tribolium-2d  guard    B3  6400/6400/6400  17.6950  17.8251  17.7991  17.7731  -0.7182
biosr-ccps-2d       guard    B0  576/576/576     28.1984  27.1631  28.3285  27.8967
biosr-ccps-2d       guard    B1  576/576/576     24.4448  23.1259  25.1533  24.2413  -3.6554
biosr-ccps-2d       guard    B2  576/576/576     28.2674  27.5931  28.6783  28.1796  +0.2829
biosr-ccps-2d       guard    B3  576/576/576     28.2073  27.3450  28.7291  28.0938  +0.1971
deepbacs-nucleoid   reported B0  6/6/6           34.9118  35.4661  35.0102  35.1294
deepbacs-nucleoid   reported B1  6/6/6           32.0387  32.5501  31.9110  32.1666  -2.9628
deepbacs-nucleoid   reported B2  6/6/6           35.2144  35.9545  35.2944  35.4877  +0.3583
deepbacs-nucleoid   reported B3  6/6/6           35.4818  35.7047  35.6651  35.6172  +0.4878
zerocost-care2d     reported B0  4/4/4           19.8972  19.4446  20.3931  19.9116
zerocost-care2d     reported B1  4/4/4           20.0295  19.5733  20.5916  20.0648  +0.1532
zerocost-care2d     reported B2  4/4/4           19.8972  19.4446  20.3931  19.9116  +0.0000
zerocost-care2d     reported B3  4/4/4           20.0295  19.5733  20.5916  20.0648  +0.1532
guards B1: fmd -4.0437, mdc25-tribolium-2d -0.7182, biosr-ccps-2d -3.6554: beyond 0.10 dB of B0 on some guard
guards B2: fmd +0.4923, mdc25-tribolium-2d +0.0000, biosr-ccps-2d +0.2829: within 0.10 dB of B0 on every guard
guards B3: fmd -1.1350, mdc25-tribolium-2d -0.7182, biosr-ccps-2d +0.1971: beyond 0.10 dB of B0 on some guard
chosen arm: B2 (deepbacs-mreb mean 27.3396 dB, +0.5863 vs B0; the highest of B0, B2, the arms within the guards): tested once against B0
```
<!-- /n2v2-validation -->

- **Chosen: B2**, +0.59 dB on MreB's validation images, and ahead of B0 on every guard (FMD raw +0.49, the BioSR+ pits
  +0.28; Tribolium unchanged, B2 being B0 there). B1 and B3 fall outside the guards. B2 is tested once against B0.
- **Post hoc, not part of the rule:** median replacement breaks the residual networks. B1 loses 2.8–4.0 dB on every set the
  U-Net serves, its gain over the noisy input falling from about +6.3 to about +2.5 dB, and 0.72 dB on Tribolium through the
  structured network. A likely reason: a blind spot filled with its neighbourhood's median already holds a good estimate of
  the signal, so a network that outputs its input minus a correction learns to keep the centre pixel; at inference that
  pixel is the raw noisy value, so the noise stays. Without the residual (B3) the U-Net sets recover, close to B2, but FMD
  still loses 1.1 dB through its structured network, which keeps its residual. Gate 46's tests show the median reads only
  unhidden pixels, as specified, so as far as they can tell this is how the networks respond to it, not a masking bug.

**Test, once** (`tools/experiments/n2v2_test.sh`, run after the validation result and the test step were pushed in
`334b133`): B2 against B0, each seed's models on part B's test splits. B0's scores are part B's own, and MreB's and FMD's
rescore exactly as part B recorded them; on Tribolium and CARE 2D B2's model is B0's, so its scores are too.

<!-- n2v2-test -->
```text
brick 47 test: B2 against B0 on brick 44 part B's test splits (FMD: test_mix raw), mean PSNR (dB)
set                 role     arm images            s2026    s2027    s2028     mean    vs B0
deepbacs-mreb       primary  B0  5/5/5           26.7967  26.6388  26.7796  26.7384
deepbacs-mreb       primary  B2  5/5/5           27.2666  27.2929  27.3362  27.2986  +0.5602
fmd                 guard    B0  48/48/48        33.2439  33.3478  33.4271  33.3396
fmd                 guard    B2  48/48/48        33.7437  33.8814  33.9714  33.8655  +0.5259
mdc25-tribolium-2d  guard    B0  4000/4000/4000  18.3813  18.5402  18.5319  18.4844
mdc25-tribolium-2d  guard    B2  4000/4000/4000  18.3813  18.5402  18.5319  18.4844  +0.0000
biosr-ccps-2d       guard    B0  576/576/576     28.8241  28.6934  28.6552  28.7243
biosr-ccps-2d       guard    B2  576/576/576     28.8136  28.9685  28.9242  28.9021  +0.1778
deepbacs-nucleoid   reported B0  2/2/2           34.4197  34.8277  34.5325  34.5933
deepbacs-nucleoid   reported B2  2/2/2           34.7171  35.3524  34.8211  34.9635  +0.3702
zerocost-care2d     reported B0  2/2/2           19.1208  19.1471  19.1226  19.1302
zerocost-care2d     reported B2  2/2/2           19.1208  19.1471  19.1226  19.1302  +0.0000
deepbacs-mreb fidelity (brick 32's `fidelity`, as printed)
arm seed   slope  ratio err  spots found  spots real
B0  2026    0.96       6.5%        43.4%       43.9%
B0  2027    0.92       6.7%        42.7%       47.1%
B0  2028    0.84       7.3%        44.0%       47.1%
B0  mean  0.9067    6.8333%     43.3667%    46.0333%
B2  2026    0.99       7.1%        40.6%       63.8%
B2  2027    1.02       7.4%        39.7%       64.7%
B2  2028    1.02       7.1%        40.6%       66.9%
B2  mean  1.0100    7.2000%     40.3000%    65.1333%
bar 1: deepbacs-mreb +0.5602 dB vs B0 (at least +0.10): pass
bar 2: spots real 65.1333% vs B0 46.0333% (at least B0's): pass; spots found 40.3000% vs B0 43.3667% (at least B0's - 2.0): FAIL; slope 1.0100 vs B0 0.9067 (within 0.05): FAIL; ratio error 7.2000% vs B0 6.8333% (at most B0's + 0.5): pass: FAIL
bar 3: fmd +0.5259, mdc25-tribolium-2d +0.0000, biosr-ccps-2d +0.1778 (each at least -0.10): pass
verdict: not adopted (nothing changes; the numbers are recorded)
```
<!-- /n2v2-test -->

<!-- n2v2-verdict: not-adopted -->
- **Not adopted.** Bar 1 holds: MreB +0.56 dB, +0.47 to +0.65 on each seed. Bar 3 holds: FMD raw +0.53, the BioSR+ pits
  +0.18, Tribolium unchanged. Bar 2 fails on two of its four bounds: spots found fall 3.1 points (43.4% to 40.3%; 2.0
  allowed), and the slope moves by 0.10 (0.91 to 1.01; ±0.05 allowed). Spots real rise from 46.0% to 65.1%, and the
  ratio error rises 0.37 points (0.5 allowed). Nothing changes: `train --mode n2v` keeps the U-Net with its residual and top
  skip, and the neighbour rule (`dora-bio info --default-n2v-pieces`: `unet=residual replacement=neighbour`).
- **Read with care (post hoc, not part of the bars):** the slope bound is two-sided around B0's, as written, and B2's
  slope is nearer the ideal 1.00 than B0's, so that failure is a move toward proportionality, not away from it. The recall
  bound fails on its own, so the verdict doesn't rest on the slope. B2 trades about 3 points of spots found for 19 points
  of spots real: far fewer invented spots and a few more missed, the trade the recall bound was set to catch.
- **Q28 readout** (reported, not a gate): B2's MreB test scores against CAREamics' part B runs, read as part B read
  them (the wider of the two-level bootstrap and the seed-level t interval, 0.3 dB):

<!-- n2v2-q28 -->
```text
set deepbacs-mreb: 5 test images, 3 seeds; DORA 27.299, CAREamics N2V 26.894, N2V2 27.004 dB (means over seeds and images); better: N2V2
per-seed DORA − N2V2: +0.225 +0.457 +0.201 (min +0.201, max +0.457)
bootstrap +0.294 [+0.194, +0.446]; seed t +0.294 [-0.057, +0.646]; wider +0.294 [-0.057, +0.646]
reading: competitive
```
<!-- /n2v2-q28 -->

  B2 would close MreB's gap: +0.29 dB ahead of N2V2, competitive, where the shipped default reads −0.27, unresolved (part
  B). It isn't adopted, so DORA's shipped MreB reading stays part B's.
- **Untrained networks** (reported, as row 47 asks; MreB's validation images, seed 2026). B0 and B1 start from the same
  network, as do B2 and B3: the replacement acts only in training. `dora-bio init` writes exactly the U-Net routed training
  starts from (gate 47 checks it):

<!-- n2v2-untrained-residual -->
```text
deepbacs-mreb validation (seed 2026), 6 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: untrained: the routed independent-noise U-Net as training starts it, seed 2026; brick 47's untrained readout, not a denoiser
image        noisy           bilateral       method         
m14.tif       22.59 / 0.432   22.59 / 0.433   23.15 / 0.501
m22.tif       21.31 / 0.316   21.33 / 0.319   21.85 / 0.377
m25.tif       22.26 / 0.404   22.29 / 0.410   22.82 / 0.481
m28.tif       20.07 / 0.238   20.54 / 0.295   20.59 / 0.279
m7.tif        22.49 / 0.424   22.50 / 0.426   23.09 / 0.501
m8.tif        21.74 / 0.363   21.74 / 0.363   22.26 / 0.427
mean          21.74 / 0.363   21.83 / 0.374   22.29 / 0.428
mean, unrounded: noisy 21.7400 dB, bilateral 21.8318 dB, method 22.2930 dB
```
<!-- /n2v2-untrained-residual -->

<!-- n2v2-untrained-n2v2 -->
```text
deepbacs-mreb validation (seed 2026), 6 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: untrained: the routed independent-noise U-Net (N2V2's: no residual, no top skip) as training starts it, seed 2026; brick 47's untrained readout, not a denoiser
image        noisy           bilateral       method         
m14.tif       22.59 / 0.432   22.59 / 0.433   21.48 / 0.375
m22.tif       21.31 / 0.316   21.33 / 0.319   20.18 / 0.250
m25.tif       22.26 / 0.404   22.29 / 0.410   20.72 / 0.313
m28.tif       20.07 / 0.238   20.54 / 0.295   18.69 / 0.166
m7.tif        22.49 / 0.424   22.50 / 0.426   20.95 / 0.334
m8.tif        21.74 / 0.363   21.74 / 0.363   20.67 / 0.303
mean          21.74 / 0.363   21.83 / 0.374   20.45 / 0.290
mean, unrounded: noisy 21.7400 dB, bilateral 21.8318 dB, method 20.4485 dB
```
<!-- /n2v2-untrained-n2v2 -->

  The residual U-Net starts 0.55 dB above the noisy input (its input minus a small correction); N2V2's starts at
  20.45 dB, an output near 0 scored after CARE's brightness match. As the pre-registration said, the two starting scores
  aren't comparable.
- **Disclosed:** B0's test scores are part B's per-image scores (the same models, reused as the pre-registration reuses
  the runs), after MreB and FMD rescored to the same bits. Gate 47 recomputes the
  selection, the bars and the verdict from these blocks, checks that B0's test means are part B's, and, with the data and
  runs, reproduces every block.

## EMA weights (brick 48)

Pre-registered in PATHWAY.md (`de6c1bf`) before any of its code existed; the code (`5a05e09`, after a full green run)
and the harness (`6bd2c05`) were pushed before anything was trained. Reproduce: `tools/experiments/ema_ablation.sh`.
**Question:** does a bias-corrected moving average of the weights (ema_0 = 0, saved weights ema_t / (1 − d^t), every epoch
judged on them) improve the routed Noise2Void default, or brick 47's B2, whose recall missed its bound? **Arms:** E0 the
shipped default (part B's runs), E1@d the default with the average, E2@d B2 with it, d = 0.99 and 0.995; part B's sets,
budget and seeds. **Disclosed in advance:** E2 exists because B2 failed the recall bound on MreB's test images, so this
time MreB's fidelity bounds were applied on validation, before the test.

- On Tribolium and CARE 2D every image routes to the structured network, so E2@d is E1@d there, each confirmed by one
  retrained run; every training log's noise check matches B0's:

<!-- ema-routing -->
```text
zerocost-care2d: every image routes to the structured network (brick 47); E2@0.99 retrained, seed 2026, equals E1@0.99 bit for bit (sha256:27ef54dbc99f1da3b8f0b887aa1ef0cd63e219656bcec454215bd72e8a57ad95); E2@d = E1@d on every seed
mdc25-tribolium-2d: every image routes to the structured network (brick 47); E2@0.99 retrained, seed 2026, equals E1@0.99 bit for bit (sha256:ecac296748693680aeba55ee10ae70faf19f760d411a56255a8e6b6b706e8312); E2@d = E1@d on every seed
```
<!-- /ema-routing -->

**Selection, validation only** (each run's held-out training images; FMD: the validation plan of the run's seed, raw;
MreB's fidelity on its held-out images):

<!-- ema-validation -->
```text
brick 48 validation: mean PSNR (dB) on each training run's held-out images (FMD: its validation plan, raw);
sd = the three seeds' standard deviation (reported, not a bar)
set                 role     arm      images            s2026    s2027    s2028     mean      sd    vs E0
deepbacs-mreb       primary  E0       6/6/6           26.9546  25.8407  27.4646  26.7533  0.8305        -
deepbacs-mreb       primary  E1@0.99  6/6/6           26.8534  25.9516  27.5003  26.7684  0.7778  +0.0151
deepbacs-mreb       primary  E1@0.995 6/6/6           26.8352  25.9490  27.4778  26.7540  0.7676  +0.0007
deepbacs-mreb       primary  E2@0.99  6/6/6           27.4696  26.5466  28.0342  27.3501  0.7510  +0.5968
deepbacs-mreb       primary  E2@0.995 6/6/6           27.4518  26.5442  28.0330  27.3430  0.7503  +0.5897
fmd                 guard    E0       46/46/46        33.8948  34.1575  34.0679  34.0401  0.1336        -
fmd                 guard    E1@0.99  46/46/46        33.9013  34.2720  33.9181  34.0305  0.2093  -0.0096
fmd                 guard    E1@0.995 46/46/46        33.8655  34.2706  33.8851  34.0071  0.2284  -0.0330
fmd                 guard    E2@0.99  46/46/46        34.3018  34.7876  34.5413  34.5436  0.2429  +0.5035
fmd                 guard    E2@0.995 46/46/46        34.2941  34.7923  34.5768  34.5544  0.2499  +0.5143
mdc25-tribolium-2d  guard    E0       6400/6400/6400  18.3304  18.6452  18.4982  18.4913  0.1575        -
mdc25-tribolium-2d  guard    E1@0.99  6400/6400/6400  18.4582  18.5978  18.6236  18.5599  0.0890  +0.0686
mdc25-tribolium-2d  guard    E1@0.995 6400/6400/6400  18.4750  18.5828  18.6234  18.5604  0.0767  +0.0691
mdc25-tribolium-2d  guard    E2@0.99  6400/6400/6400  18.4582  18.5978  18.6236  18.5599  0.0890  +0.0686
mdc25-tribolium-2d  guard    E2@0.995 6400/6400/6400  18.4750  18.5828  18.6234  18.5604  0.0767  +0.0691
biosr-ccps-2d       guard    E0       576/576/576     28.1984  27.1631  28.3285  27.8967  0.6386        -
biosr-ccps-2d       guard    E1@0.99  576/576/576     28.1512  27.3544  28.5484  28.0180  0.6080  +0.1213
biosr-ccps-2d       guard    E1@0.995 576/576/576     28.1266  27.3491  28.5250  28.0002  0.5981  +0.1035
biosr-ccps-2d       guard    E2@0.99  576/576/576     28.3075  27.6254  28.7209  28.2179  0.5532  +0.3212
biosr-ccps-2d       guard    E2@0.995 576/576/576     28.2856  27.5862  28.6860  28.1859  0.5566  +0.2892
deepbacs-nucleoid   reported E0       6/6/6           34.9118  35.4661  35.0102  35.1294  0.2958        -
deepbacs-nucleoid   reported E1@0.99  6/6/6           35.0890  35.3508  35.0236  35.1545  0.1732  +0.0251
deepbacs-nucleoid   reported E1@0.995 6/6/6           35.0714  35.3151  35.0799  35.1555  0.1383  +0.0261
deepbacs-nucleoid   reported E2@0.99  6/6/6           35.5250  35.8333  35.5822  35.6468  0.1640  +0.5174
deepbacs-nucleoid   reported E2@0.995 6/6/6           35.5773  35.8429  35.5872  35.6691  0.1506  +0.5397
zerocost-care2d     reported E0       4/4/4           19.8972  19.4446  20.3931  19.9116  0.4744        -
zerocost-care2d     reported E1@0.99  4/4/4           19.9110  19.4332  20.3892  19.9112  0.4780  -0.0004
zerocost-care2d     reported E1@0.995 4/4/4           19.9202  19.4370  20.3903  19.9158  0.4767  +0.0042
zerocost-care2d     reported E2@0.99  4/4/4           19.9110  19.4332  20.3892  19.9112  0.4780  -0.0004
zerocost-care2d     reported E2@0.995 4/4/4           19.9202  19.4370  20.3903  19.9158  0.4767  +0.0042
deepbacs-mreb validation fidelity (brick 32's `fidelity --split validation`, as printed)
fid arm      seed   slope  ratio%  found%   real%
fid E0       2026    0.95     6.5    41.8    43.7
fid E0       2027    0.92     6.7    42.6    47.2
fid E0       2028    0.84     7.4    40.9    46.2
fid E0       mean  0.9033  6.8667 41.7667 45.7000
fid E1@0.99  2026    0.94     6.5    42.1    42.1
fid E1@0.99  2027    0.96     6.8    42.5    47.3
fid E1@0.99  2028    0.89     6.9    41.2    46.1
fid E1@0.99  mean  0.9300  6.7333 41.9333 45.1667
fid E1@0.995 2026    0.94     6.6    41.7    41.3
fid E1@0.995 2027    0.97     7.0    43.0    46.6
fid E1@0.995 2028    0.90     6.8    41.1    45.4
fid E1@0.995 mean  0.9367  6.8000 41.9333 44.4333
fid E2@0.99  2026    0.97     7.0    38.7    64.6
fid E2@0.99  2027    1.02     7.4    40.2    61.3
fid E2@0.99  2028    1.00     7.7    37.1    64.5
fid E2@0.99  mean  0.9967  7.3667 38.6667 63.4667
fid E2@0.995 2026    0.96     6.9    38.8    65.2
fid E2@0.995 2027    1.01     7.5    39.5    60.5
fid E2@0.995 2028    0.99     7.7    36.8    64.4
fid E2@0.995 mean  0.9867  7.3667 38.3667 63.3667
eligible E1@0.99: fmd -0.0096, mdc25-tribolium-2d +0.0686, biosr-ccps-2d +0.1213; spots real -0.5333, spots found +0.1666, |s-1| 0.0700 vs 0.1467, ratio error -0.1334: no (spots real)
eligible E1@0.995: fmd -0.0330, mdc25-tribolium-2d +0.0691, biosr-ccps-2d +0.1035; spots real -1.2667, spots found +0.1666, |s-1| 0.0633 vs 0.1467, ratio error -0.0667: no (spots real)
eligible E2@0.99: fmd +0.5035, mdc25-tribolium-2d +0.0686, biosr-ccps-2d +0.3212; spots real +17.7667, spots found -3.1000, |s-1| 0.0033 vs 0.1467, ratio error +0.5000: no (spots found)
eligible E2@0.995: fmd +0.5143, mdc25-tribolium-2d +0.0691, biosr-ccps-2d +0.2892; spots real +17.6667, spots found -3.4000, |s-1| 0.0133 vs 0.1467, ratio error +0.5000: no (spots found)
chosen arm: E0 (deepbacs-mreb mean 26.7533 dB; no eligible arm is higher): nothing changes, and the test splits are not used
```
<!-- /ema-validation -->

<!-- ema-verdict: not-adopted -->
- **Chosen: E0. Not adopted, and the test splits are not used.** No arm passes every bound. Both E1 arms fail the
  precision bound (spots real 0.5 and 1.3 points below E0's, where at least E0's is required); their PSNR barely moves
  (MreB +0.02 and +0.00 dB, the pits +0.12 and +0.10, FMD −0.01 and −0.03). Both E2 arms fail the recall bound (spots
  found 3.1 and 3.4 points below E0's, 2.0 allowed), the same miss B2 made on test (−3.07), caught here before the test.
  Their ratio error sits exactly on its bound (+0.50, allowed). `train --mode n2v` keeps no average
  (`info --default-n2v-pieces`: `… ema=off`).
- **What the average adds to B2** (reported; same validation images as brick 47's): MreB +0.5968 and +0.5897 dB against B2's
  +0.5863, FMD +0.5035 and +0.5143 against +0.4923, the pits +0.3212 and +0.2892 against +0.2829: at most 0.04 dB. Brick 47
  didn't measure fidelity on validation, so whether the average moved B2's recall can't be read on the same images.
- **Seed spread** (reported, row 48's original aim): the average lowers the three seeds' standard deviation on MreB
  (0.83 to 0.78 and 0.77 dB), Tribolium (0.158 to 0.089 and 0.077), the pits (0.64 to 0.61 and 0.60) and nucleoid (0.30 to
  0.17 and 0.14), raises it on FMD (0.134 to 0.209 and 0.228) and leaves CARE 2D as it was. From three seeds a standard
  deviation is itself uncertain (its 95% interval runs from about half to six times the estimate), so no conclusion is
  drawn from these, as the pre-registration set out.
- Gate 48 recomputes every mean, spread and fidelity mean, each arm's eligibility and the choice from this block, checks
  the default follows it, and, with the data and runs, reproduces the block and rescores E2@0.99's seed-2026 MreB
  validation scores and fidelity to the same bits.

## NAF blocks against the routed default (brick 50)

Pre-registered in PATHWAY.md (`0a27f6b`) before brick 49's code existed; the blocks (`98270c5`, after a full green run),
and this harness and budget, were pushed before anything was trained. Reproduce: `tools/experiments/naf_budget.sh`, then
`tools/experiments/naf_ablation.sh`. **Question:** do NAFNet-style blocks in the independent-noise U-Net (N1), or with
N2V2's changes as well (N2), improve the routed Noise2Void default (N0, part B's runs) at equal measured CPU training
time? **Disclosed in advance:** N2 exists because brick 47's B2 gained 0.56 dB on MreB's test images but missed the
recall bound; as in brick 48, MreB's fidelity bounds apply on validation, before any test. Brick 48 wasn't adopted, so N0
is the default as shipped.

- **Budget, fixed before any run** (this machine, idle; `dora-bio step-time`: one warm-up, then the median of 5 training
  steps on synthetic 64 px patches, batch 16, and a 512 × 512 denoise). Each NAF arm's independent-noise network trains
  30 epochs × round(50 × t_N0 / t_arm) steps; the structured dilated network keeps 30 × 50 in every arm:

<!-- naf-budget -->
```text
brick 50 budget: one Noise2Void training step (64 px, batch 16, median of 5) and one 512x512 denoise, this machine
N0 U-Net, depth 2, 16→32→64 features, 11 conv layers, receptive field up to 55px: train step 122.31 ms median (min 116.32, 5 runs, batch 16 @ 64px); denoise 512x512 0.211 s median (2 runs)
N1 NAF U-Net, depth 2, 16→32→64 features, one NAFNet block per level, receptive field up to 103px: train step 186.83 ms median (min 169.29, 5 runs, batch 16 @ 64px); denoise 512x512 0.729 s median (2 runs)
N2 NAF U-Net, depth 2, 16→32→64 features, one NAFNet block per level, receptive field up to 103px, no residual (predicts the signal), no top skip: train step 184.42 ms median (min 178.20, 5 runs, batch 16 @ 64px); denoise 512x512 0.691 s median (2 runs)
steps per epoch, independent-noise network: N0 50, N1 33 (50 x 122.31 / 186.83), N2 33 (50 x 122.31 / 184.42); the structured network 50 in every arm
```
<!-- /naf-budget -->

- A NAF U-Net step costs about 1.5× the convolution U-Net's, so N1 and N2 train 33 steps per epoch (990 in all) where N0
  trains 50 (1,500). Denoising slows more than training does: 0.73 and 0.69 s per 512² frame against 0.21 s (3.3–3.5×; not
  profiled, so where that time goes isn't known). Inference time is reported beside the scores, not a bar.
- On Tribolium and CARE 2D every image routes to the structured network, so N1 and N2 are N0 there, each confirmed by one
  retrained run; on FMD every NAF run's structured network equals N0's, and every training log's noise check matches B0's:

<!-- naf-routing -->
```text
zerocost-care2d: every image routes to the structured network (brick 47); N1 retrained, seed 2026, equals N0 bit for bit (sha256:9c01b421d184b3966618536d33e2d11efee110475d960840be73d05d8346d6ea); N1 = N2 = N0 on every seed
mdc25-tribolium-2d: every image routes to the structured network (brick 47); N1 retrained, seed 2026, equals N0 bit for bit (sha256:fc24ae957cf1ca2a48648a13a2e02a70b1bc3175db55e8d03f96d46d8dc4e580); N1 = N2 = N0 on every seed
fmd, seed 2026: N1's and N2's structured networks equal N0's bit for bit (sha256:042d7cd774cc2bc9ad4af706c6872e53bf26bf242eb868c8a078a402e7046c5c)
fmd, seed 2027: N1's and N2's structured networks equal N0's bit for bit (sha256:f9e5c7678bc6d4450f608ae04772b4cb5db7a746ed0cc5394dd7ef1742dcad2f)
fmd, seed 2028: N1's and N2's structured networks equal N0's bit for bit (sha256:afdbabf4b3ac23308004934da094ebb178607a43fae85bbccf97e1550c8e81d0)
```
<!-- /naf-routing -->

**Selection, validation only** (each run's held-out training images; FMD: the validation plan of the run's seed, raw;
MreB's fidelity on its held-out images). N0's rows are brick 48's E0 rows (the same models and images):

<!-- naf-validation -->
```text
brick 50 validation: mean PSNR (dB) on each training run's held-out images (FMD: its validation plan, raw);
sd = the three seeds' standard deviation (reported, not a bar)
set                 role     arm      images            s2026    s2027    s2028     mean      sd    vs N0
deepbacs-mreb       primary  N0       6/6/6           26.9546  25.8407  27.4646  26.7533  0.8305        -
deepbacs-mreb       primary  N1       6/6/6           27.1007  26.0774  27.7756  26.9846  0.8550  +0.2313
deepbacs-mreb       primary  N2       6/6/6           27.2342  26.3264  27.8415  27.1341  0.7625  +0.3808
fmd                 guard    N0       46/46/46        33.8948  34.1575  34.0679  34.0401  0.1336        -
fmd                 guard    N1       46/46/46        33.9646  34.1827  34.1085  34.0853  0.1109  +0.0452
fmd                 guard    N2       46/46/46        33.9773  34.4500  34.2787  34.2353  0.2393  +0.1952
mdc25-tribolium-2d  guard    N0       6400/6400/6400  18.3304  18.6452  18.4982  18.4913  0.1575        -
mdc25-tribolium-2d  guard    N1       6400/6400/6400  18.3304  18.6452  18.4982  18.4913  0.1575  +0.0000
mdc25-tribolium-2d  guard    N2       6400/6400/6400  18.3304  18.6452  18.4982  18.4913  0.1575  +0.0000
biosr-ccps-2d       guard    N0       576/576/576     28.1984  27.1631  28.3285  27.8967  0.6386        -
biosr-ccps-2d       guard    N1       576/576/576     27.7536  27.0522  28.2784  27.6947  0.6152  -0.2020
biosr-ccps-2d       guard    N2       576/576/576     27.6482  26.7742  28.2490  27.5571  0.7416  -0.3396
deepbacs-nucleoid   reported N0       6/6/6           34.9118  35.4661  35.0102  35.1294  0.2958        -
deepbacs-nucleoid   reported N1       6/6/6           34.9870  35.2098  35.1514  35.1161  0.1155  -0.0133
deepbacs-nucleoid   reported N2       6/6/6           35.3405  35.4635  35.2854  35.3631  0.0912  +0.2337
zerocost-care2d     reported N0       4/4/4           19.8972  19.4446  20.3931  19.9116  0.4744        -
zerocost-care2d     reported N1       4/4/4           19.8972  19.4446  20.3931  19.9116  0.4744  +0.0000
zerocost-care2d     reported N2       4/4/4           19.8972  19.4446  20.3931  19.9116  0.4744  +0.0000
deepbacs-mreb validation fidelity (brick 32's `fidelity --split validation`, as printed)
fid arm      seed   slope  ratio%  found%   real%
fid N0       2026    0.95     6.5    41.8    43.7
fid N0       2027    0.92     6.7    42.6    47.2
fid N0       2028    0.84     7.4    40.9    46.2
fid N0       mean  0.9033  6.8667 41.7667 45.7000
fid N1       2026    0.93     6.9    38.8    55.5
fid N1       2027    0.97     6.8    40.1    59.1
fid N1       2028    0.92     6.9    37.8    58.6
fid N1       mean  0.9400  6.8667 38.9000 57.7333
fid N2       2026    0.99     7.0    36.6    58.8
fid N2       2027    1.03     7.2    39.0    58.8
fid N2       2028    0.94     7.2    36.6    61.2
fid N2       mean  0.9867  7.1333 37.4000 59.6000
eligible N1: fmd +0.0452, mdc25-tribolium-2d +0.0000, biosr-ccps-2d -0.2020; spots real +12.0333, spots found -2.8667, |s-1| 0.0600 vs 0.1467, ratio error +0.0000: no (guards, spots found)
eligible N2: fmd +0.1952, mdc25-tribolium-2d +0.0000, biosr-ccps-2d -0.3396; spots real +13.9000, spots found -4.3667, |s-1| 0.0133 vs 0.1467, ratio error +0.2666: no (guards, spots found)
chosen arm: N0 (deepbacs-mreb mean 26.7533 dB; no eligible arm is higher): nothing changes, and the test splits are not used
```
<!-- /naf-validation -->

<!-- naf-verdict: not-adopted -->
- **Chosen: N0. Not adopted, and the test splits are not used.** Neither arm passes. Both miss the BioSR+ pits guard
  (−0.20 and −0.34 dB, where −0.10 is allowed) and MreB's recall bound (spots found 2.9 and 4.4 points below N0's, 2.0
  allowed). Their precision rises by 12.0 and 13.9 points, their slopes come nearer 1 (0.94 and 0.99 against 0.90) and
  their ratio errors stay within bounds: the same trade brick 47's B2 made, fewer spots found but more of them real.
  `train --mode n2v` keeps its convolution U-Net (`info --default-n2v-pieces`: `… blocks=conv`).
- **At equal CPU time the NAF arms trained 990 steps against N0's 1,500**, so these results can't separate the blocks
  from their budget: whether NAF blocks would win at equal steps isn't measured here. Equal time was the pre-registered
  comparison because time is what a user spends. Denoising with them is also 3.3–3.5× slower (the budget block).
- **Against B2** (reported, not part of the rule; the same validation images, B2's arms at 1,500 steps): N2 gains
  less than B2 did on MreB (+0.38 against +0.59 dB) and FMD (+0.20 against +0.49), and loses on the pits where B2 gained
  (−0.34 against +0.28). At this budget, N2V2's changes on the convolution U-Net did better than with NAF blocks.
- **Seed spread** (reported): N1's and N2's standard deviations are within about 0.1 dB of N0's on every set except
  nucleoid (0.30 to 0.12 and 0.09).
- Gate 50 recomputes the step counts from the budget block's timings, and every mean, spread and fidelity mean, each
  arm's eligibility and the choice from the validation block; it checks the default follows the verdict and, with the
  data and runs, reproduces the routing and validation blocks, finds each arm's step count in its weights' provenance,
  and rescores N2's seed-2026 MreB validation scores and fidelity to the same bits.

## B2 re-checked at matched precision (bricks 51–52)

Pre-registered in PATHWAY.md (`6902b95`) before any of its code existed; brick 51's spot curves (`3965277`, after a full
green run) and brick 52's harness (`6597826`) were pushed before anything was measured. Reproduce:
`tools/experiments/b2_recheck.sh step1`, then `step2`. **Question:** brick 47's B2 (`--n2v2-unet`), and N1, N2 and E2 after
it, gained PSNR and spot precision on MreB but missed the fixed-threshold recall bound. Is that recall loss real, or the
fixed threshold rewarding the noise B0 leaves behind? On MreB's validation images, the unprocessed noisy input finds
52–54% of the spots at 7–10% precision, more than B0's 41–43%. **Measures** (brick 51): M1 is F1 at today's threshold;
M2 is recall net of chance (detections moved on a torus) at B0's own precision. **Disclosed in advance:** the measure
changed after those failures, so only B2 is re-examined, step 1 is read on validation, and step 2 is a blind test on
the BioSR+ pits, whose spot fidelity hadn't been measured. B2 is adopted directly if both steps pass (owner,
2026-12-01).

**Step 1, MreB validation** (each run's held-out images; the bars):

<!-- b2-step1 -->
```text
brick 52 step 1: MreB validation (each run's held-out images), spot curves from `fidelity --sweep` (brick 51)
P = precision, NR = net recall (recall minus chance recall) at each threshold k; the reference's spots fixed at k = 5
    k   B0/2026 P  B0/2026 NR   B2/2026 P  B2/2026 NR   B0/2027 P  B0/2027 NR   B2/2027 P  B2/2027 NR   B0/2028 P  B0/2028 NR   B2/2028 P  B2/2028 NR
  2.0    0.155196    0.367948    0.605830    0.388435    0.297250    0.395793    0.586808    0.385994    0.156846    0.370319    0.629822    0.359373
  2.5    0.211606    0.382581    0.612785    0.385710    0.350561    0.398263    0.593019    0.382091    0.229236    0.382878    0.633295    0.357414
  3.0    0.276168    0.389141    0.618470    0.381270    0.391434    0.401131    0.600994    0.380975    0.298635    0.384491    0.637059    0.355917
  3.5    0.324238    0.389949    0.624113    0.379453    0.415185    0.399458    0.606257    0.379382    0.358959    0.386680    0.642815    0.354188
  4.0    0.371262    0.391462    0.627629    0.377334    0.440575    0.398901    0.609898    0.377470    0.402402    0.386565    0.645858    0.353612
  4.5    0.410272    0.390150    0.631528    0.375719    0.458641    0.398423    0.611397    0.374522    0.434719    0.384376    0.650091    0.352460
  5.0    0.437164    0.389141    0.635122    0.374609    0.472303    0.394598    0.617647    0.374203    0.462441    0.382072    0.654835    0.352230
  5.5    0.458125    0.388637    0.638602    0.373499    0.483279    0.391332    0.618584    0.372291    0.485845    0.378269    0.655343    0.349234
  6.0    0.478581    0.386618    0.642644    0.372389    0.493631    0.387588    0.621734    0.370379    0.500432    0.376195    0.655687    0.347505
  6.5    0.497061    0.384297    0.646439    0.371380    0.502616    0.384481    0.625718    0.368866    0.510638    0.374352    0.658506    0.345547
  7.0    0.507356    0.382077    0.649443    0.369462    0.510131    0.381373    0.628858    0.367830    0.522176    0.371587    0.662445    0.344625
  7.5    0.518634    0.380159    0.649974    0.366535    0.517410    0.377629    0.631333    0.365599    0.532394    0.369858    0.665176    0.343012
  8.0    0.525000    0.376728    0.652935    0.365425    0.525445    0.375797    0.633675    0.363050    0.537170    0.365826    0.667095    0.341975
  8.5    0.536049    0.375315    0.656120    0.364719    0.530385    0.372690    0.636436    0.361536    0.543808    0.363175    0.670123    0.340592
  9.0    0.541667    0.371077    0.659162    0.363104    0.536417    0.365758    0.638520    0.358827    0.548144    0.357414    0.672763    0.339440
  9.5    0.548593    0.367545    0.660686    0.361288    0.543231    0.362890    0.640065    0.355003    0.554192    0.354880    0.674556    0.338403
 10.0    0.552460    0.362499    0.662227    0.358866    0.546416    0.358907    0.643034    0.352135    0.558577    0.349925    0.675083    0.334946
seed  arm  images ref spots  recall@5    prec@5 chanceR@5        M1        M2
2026  B0        6      3303  0.418105  0.437164  0.028964  0.427422  0.389141
2026  B2        6      3303  0.394187  0.635122  0.019578  0.486456  0.388435
2027  B0        6      4184  0.425908  0.472303  0.031310  0.447907  0.394598
2027  B2        6      4184  0.396511  0.617647  0.022307  0.482970  0.385994
2028  B0        6      2893  0.408572  0.462441  0.026501  0.433841  0.382072
2028  B2        6      2893  0.369858  0.654835  0.017629  0.472719  0.359373
mean B0: M1 0.436390  M2 0.388604
mean B2: M1 0.480715  M2 0.377934
bar M1: B2 0.480715 at least B0's 0.436390: pass
bar M2: B2 0.377934 at least B0's 0.388604 - 0.020000 = 0.368604, no seed failing: pass
step 1: pass: the pits' test split is scored once (step 2)
```
<!-- /b2-step1 -->

- **Step 1 passes.** M1: B2 0.4807 against B0's 0.4364. M2: B2 0.3779 against a floor of 0.3686 (B0's 0.3886 − 0.02);
  B2 is 1.1 points below B0 there, inside the tolerance.
- **M2 fell back to k = 2.** B2's precision is above B0's operating precision at every threshold (0.59–0.68 against
  0.44–0.47), so its M2 is its net recall at k = 2, the conservative edge case. B2 was never compared at a precision as
  low as B0's, so its matched-precision recall wasn't read.
- **Chance pairs are a small part of the recall here:** 2.6–3.1 points for B0 and 1.8–2.2 for B2 at k = 5. Most of the
  recall gap at today's threshold (2.4–3.9 points) is in the real pairs.
- Every M2 the reading computed agrees with the CLI's (`Fidelity.MatchedNetRecall`) to 1e-5.

**Reported only** (MreB's test split, already seen in brick 47, and CAREamics N2V2's saved seed-2026 outputs; P\* is B0's
test precision, same seed):

<!-- b2-step1-reported -->
```text
brick 52, reported only: MreB's test split (seen in brick 47) and CAREamics N2V2's saved seed-2026 outputs; P* = B0's test precision at k = 5, same seed
what                               images  recall@5    prec@5 chanceR@5        M1 M2 at B0 P*
B0 seed 2026                            5  0.434096  0.438596  0.025388  0.436334    0.408708
B2 seed 2026                            5  0.405683  0.637717  0.015785  0.495900    0.399369
CAREamics N2V2 seed 2026 (saved)        5  0.354775  0.643062  0.013154  0.457274    0.355696
B0 seed 2027                            5  0.426993  0.470844  0.023283  0.447848    0.403710
B2 seed 2027                            5  0.397001  0.647362  0.015654  0.492172    0.392002
B0 seed 2028                            5  0.440016  0.470663  0.024730  0.454824    0.415285
B2 seed 2028                            5  0.405683  0.668835  0.015654  0.505036    0.406077
```
<!-- /b2-step1-reported -->

- On MreB's test images B2's F1 is higher than B0's on every seed (0.492–0.505 against 0.436–0.455), and its M2 is 0.9–1.2
  points lower. CAREamics N2V2 shows the same profile, high precision (0.643) and low fixed-threshold recall (0.355).
  Its M1 is 0.457 and its M2 0.356, below both B0 and B2.
- Step 1's record was pushed (`9c59453`) before the pits' test split was touched.

**Step 2, the BioSR+ pits' test split** (576 images, the same for each seed, scored once; the bars):

<!-- b2-step2 -->
```text
brick 52 step 2: the BioSR+ pits' test split (576 images, scored once), spot curves from `fidelity --sweep` (brick 51)
P = precision, NR = net recall (recall minus chance recall) at each threshold k; the reference's spots fixed at k = 5
    k   B0/2026 P  B0/2026 NR   B2/2026 P  B2/2026 NR   B0/2027 P  B0/2027 NR   B2/2027 P  B2/2027 NR   B0/2028 P  B0/2028 NR   B2/2028 P  B2/2028 NR
  2.0    0.465356    0.723156    0.535555    0.719579    0.451510    0.721645    0.614626    0.722179    0.469116    0.722081    0.475136    0.730208
  2.5    0.543611    0.723726    0.606291    0.715436    0.522721    0.723120    0.684548    0.716734    0.544476    0.722134    0.538879    0.730797
  3.0    0.611204    0.719968    0.665037    0.708263    0.586955    0.720351    0.739198    0.708344    0.610377    0.718264    0.594532    0.728125
  3.5    0.668372    0.713588    0.713776    0.699164    0.644411    0.715021    0.782551    0.699365    0.667872    0.712410    0.642664    0.722872
  4.0    0.716005    0.706056    0.753699    0.689161    0.695796    0.708142    0.816919    0.689866    0.716092    0.704300    0.684272    0.716388
  4.5    0.755012    0.696743    0.787503    0.678367    0.740350    0.700323    0.843778    0.679617    0.756719    0.695451    0.720100    0.708510
  5.0    0.787232    0.686870    0.814457    0.667408    0.778350    0.691534    0.864887    0.668682    0.791102    0.685527    0.750381    0.699712
  5.5    0.813958    0.676861    0.836941    0.656274    0.810871    0.681946    0.881798    0.657812    0.819353    0.675699    0.776703    0.690503
  6.0    0.835657    0.666176    0.855364    0.644416    0.837951    0.672184    0.895942    0.647073    0.842890    0.664785    0.798874    0.681140
  6.5    0.853706    0.655821    0.871754    0.633109    0.859381    0.661812    0.906676    0.635964    0.862443    0.654348    0.818370    0.671103
  7.0    0.868816    0.645022    0.885010    0.621813    0.877565    0.651375    0.915284    0.624709    0.878770    0.643673    0.835337    0.660937
  7.5    0.881402    0.634226    0.896298    0.610952    0.892363    0.641384    0.922550    0.613736    0.892190    0.632910    0.849436    0.649980
  8.0    0.891903    0.623276    0.905821    0.599904    0.903595    0.630322    0.928629    0.602580    0.903017    0.622288    0.862129    0.639254
  8.5    0.901267    0.612245    0.913829    0.588881    0.913089    0.619536    0.933955    0.591582    0.912181    0.611027    0.873176    0.628336
  9.0    0.908930    0.601367    0.920606    0.578159    0.921372    0.608747    0.938389    0.580747    0.920256    0.600168    0.882610    0.617880
  9.5    0.915366    0.590485    0.926262    0.567313    0.927922    0.597966    0.942419    0.570191    0.927044    0.589213    0.890776    0.607171
 10.0    0.921159    0.579770    0.931407    0.556398    0.933213    0.586988    0.945403    0.559569    0.932910    0.578530    0.897802    0.596417
seed  arm  images ref spots  recall@5    prec@5 chanceR@5        M1        M2
2026  B0      576    268931  0.729670  0.787232  0.042800  0.757359  0.686870
2026  B2      576    268931  0.707590  0.814457  0.040183  0.757272  0.678454
2027  B0      576    268931  0.734835  0.778350  0.043301  0.755967  0.691534
2027  B2      576    268931  0.706386  0.864887  0.037704  0.777642  0.700235
2028  B0      576    268931  0.728016  0.791102  0.042489  0.758249  0.685527
2028  B2      576    268931  0.745280  0.750381  0.045568  0.747822  0.684422
mean B0: M1 0.757192  M2 0.687977  precision@5 0.785561
mean B2: M1 0.760912  M2 0.687704  precision@5 0.809908
bar M1: B2 0.760912 at least B0's 0.757192: pass
bar M2: B2 0.687704 at least B0's 0.687977 - 0.020000 = 0.667977, no seed failing: pass
bar precision@5: B2 0.809908 at least B0's 0.785561: pass
step 2: pass: B2 is adopted (direct adoption, owner 2026-12-01)
```
<!-- /b2-step2 -->

<!-- b2-verdict: adopted -->
- **Step 2 passes, so B2 is adopted (direct adoption, owner 2026-12-01).** M1: B2 0.7609 against B0 0.7572. M2: B2 0.6877
  against a floor of 0.6680 (B0 0.6880). Precision at k = 5: B2 0.8099 against B0 0.7856. Routed Noise2Void's
  independent-noise network is now N2V2's U-Net, with no residual and no top skip (`info --default-n2v-pieces`:
  `unet=n2v2 …`); `train --unet residual` trains the earlier one by name. The default reaches single-frame training
  only, where B2 was measured: N2V2's U-Net is a single-frame network, so 3-frame training (`--frames 3`) keeps the
  residual U-Net.
- **On the pits the pass is narrow, and the seeds disagree.** It is a "not worse" result here, not a clear win:
  - M1: a tie on seed 2026 (−0.0001), +0.022 on 2027, −0.010 on 2028.
  - M2 is effectively equal to B0's (−0.03 points on the mean).
  - Precision is up on two seeds and down on 2028 (0.750 against 0.791), where B2 is the noisier of the two.
  - The bars compare three-seed means, as pre-registered, and those pass.
  - B2's case for adoption also rests on brick 47's recorded test: MreB +0.56 dB, FMD +0.53, the pits +0.18, Tribolium
    tied, and spot precision on MreB 65.1% against 46.0%.
- Unlike step 1, B2's precision on the pits crosses B0's within the sweep on every seed, so M2 is read at a true match.

**Reported only** (slope and ratio error on the pits; CAREamics N2V2's saved seed-2026 outputs):

<!-- b2-step2-reported -->
```text
slope and ratio error on the pits' test split (brick 32's `fidelity`, reported, not bars)
what            slope ratio err
B0 seed 2026     0.88      8.2%
B0 seed 2027     0.89      8.3%
B0 seed 2028     0.88      8.2%
B0 mean        0.8833   8.2333%
B2 seed 2026     0.92      8.5%
B2 seed 2027     0.92      8.5%
B2 seed 2028     0.92      8.2%
B2 mean        0.9200   8.4000%
brick 52, reported only: CAREamics N2V2's saved seed-2026 pits outputs beside B0 and B2
what                               images  recall@5    prec@5 chanceR@5        M1 M2 at B0 P*
B0 seed 2026                          576  0.729670  0.787232  0.042800  0.757359    0.686870
B2 seed 2026                          576  0.707590  0.814457  0.040183  0.757272    0.678454
CAREamics N2V2 seed 2026 (saved)      576  0.705601  0.908476  0.035708  0.794289    0.713422
B0 seed 2027                          576  0.734835  0.778350  0.043301  0.755967    0.691534
B2 seed 2027                          576  0.706386  0.864887  0.037704  0.777642    0.700235
B0 seed 2028                          576  0.728016  0.791102  0.042489  0.758249    0.685527
B2 seed 2028                          576  0.745280  0.750381  0.045568  0.747822    0.684422
```
<!-- /b2-step2-reported -->

- B2's slope on the pits is closer to 1 (0.92 against 0.88); its ratio error is 0.17 points higher (8.4% against 8.2%).
- CAREamics N2V2's saved outputs do better on the pits' spots than either arm: F1 0.794, M2 0.713 and precision 0.908,
  at similar recall.
- Gate 52 recomputes every M1, M2, mean, bar and step verdict from these blocks, and checks the verdict and the default
  U-Net. With the data and the runs, it reproduces the blocks and rescores B2's seed-2026 MreB validation sweep to the
  same bits.

## Quality pass Q3b: the blend with a noise estimate that sees correlation (gate 54)

Pre-registered in PATHWAY.md (`cbd34da`) before any of its code existed; the estimator and its guard (`c5e919c`) were
committed and pushed before anything was measured. Reproduce: `tools/experiments/q3b_guard.sh`, then
`tools/experiments/q3b_blend.sh validation` and, once the validation block is pushed, `tools/experiments/q3b_blend.sh test`.
**Question:** Q3's blend removed the harm on cleaner frames but cost 2.4–3.2 dB at raw, because σ²_n was wrong: Immerkær
(N2) reads low, most of all on widefield's correlated noise. With σ²_n from N3 (Immerkær divided by α = g_x g_y / 36, the
share of correlated noise it sees, g = 6 − 8ρ̂₁ + 2ρ̂₂ per axis from the noise check, α floored at 0.05) or N4 (N1's
per-pixel shape at N3's level), does the same blend pass Q3's bars on all four paths, with A2 and A4 retrained on today's
default (A2′, A4′)? **Order** (the owner's note, before anything ran): the guard needs no model, so it runs first, and A2′
and A4′ are trained only if it passes.

**The estimator guard** (FMD's validation plan, seed 2026, every level; no model; test_mix never read). Per level,
modality and the network the noise check routes to: N3's noise SD over the measured SD (medians), N2's for reference, and
α. The band is read at raw and avg2 (each cell's median within [0.67, 1.5]); each modality's mean σ̂ must fall strictly
from raw to avg16. N3 and N4 share the frame estimate, so they pass or fail together:

<!-- q3b-guard -->
```text
Q3b estimator guard (validation only, seed 2026; FMD's validation plan, one frame per FOV and level; no model):
noise SD in the input's normalized units; sigma_meas = sqrt(mean (x - truth)^2), low by sigma^2/50 in variance; medians per cell
level  modality   network    frames   sigma_meas   N2/meas   N3/meas   alpha
raw    Confocal   U-Net          22    5.706e-02    0.7674    0.8171  0.9429
raw    TwoPhoton  U-Net           7    6.370e-02    0.8862    0.9272  0.9424
raw    WideField  structured     17    1.046e-01    0.2836    0.9901  0.0813
avg2   Confocal   U-Net          22    4.527e-02    0.7491    0.8364  0.9203
avg2   TwoPhoton  U-Net           7    4.778e-02    0.8693    0.9205  0.9449
avg2   WideField  structured     17    7.702e-02    0.2933    0.9869  0.0834
avg4   Confocal   U-Net          18    3.241e-02    0.7272    0.7676  0.9225
avg4   Confocal   structured      4    3.814e-02    0.7713    1.5429  0.2539
avg4   TwoPhoton  U-Net           7    3.655e-02    0.8566    0.9223  0.9443
avg4   WideField  structured     17    5.653e-02    0.3125    1.0248  0.0868
avg8   Confocal   U-Net          16    2.164e-02    0.6650    0.7510  0.9200
avg8   Confocal   structured      6    3.430e-02    0.7253    1.6906  0.1603
avg8   TwoPhoton  U-Net           7    3.076e-02    0.8817    0.9109  0.9246
avg8   WideField  structured     17    4.028e-02    0.3491    1.0980  0.0926
avg16  Confocal   U-Net          16    1.586e-02    0.6533    0.8101  0.9032
avg16  Confocal   structured      6    2.592e-02    0.7551    2.3526  0.0928
avg16  TwoPhoton  U-Net           5    1.475e-02    1.0500    1.0843  0.9367
avg16  TwoPhoton  structured      2    2.282e-02    1.1478    2.4950  0.2161
avg16  WideField  structured     17    2.665e-02    0.4261    1.2848  0.0969
band (raw and avg2; each cell's median N3 sigma / sigma_meas within [0.67, 1.50]): 6 of 6 cells inside: PASS
monotonicity (per modality, the mean of N3's sigma over its validation frames, every network; strictly falling raw > avg2 > avg4 > avg8 > avg16):
Confocal   N3 5.015414e-02 4.117079e-02 3.443061e-02 2.996145e-02 2.772664e-02  falls: yes   (N2 for reference: 4.486490e-02 3.456600e-02 2.621487e-02 1.984088e-02 1.524825e-02)
TwoPhoton  N3 6.541220e-02 5.180271e-02 4.111671e-02 3.440375e-02 2.913689e-02  falls: yes   (N2 for reference: 6.041491e-02 4.604279e-02 3.474002e-02 2.664533e-02 1.993910e-02)
WideField  N3 1.026540e-01 7.942224e-02 6.344325e-02 5.177056e-02 4.241967e-02  falls: yes   (N2 for reference: 2.871741e-02 2.225259e-02 1.757798e-02 1.403004e-02 1.138418e-02)
guard: PASS (N3 and N4 share the frame estimate, so both arms go on to the selection)
```
<!-- /q3b-guard -->

- **Passed: both arms go on to the selection.** At raw N3 reads 0.82 (confocal), 0.93 (two-photon) and 0.99 (widefield)
  of the measured noise SD, where Immerkær read 0.77, 0.89 and 0.28; avg2 gives the same picture (0.84, 0.92, 0.99). On
  widefield the median α is 0.081 at raw, near the pre-registered arithmetic's 0.075 and 1.6× above the floor. Every
  modality's mean σ̂ falls at every step.
- **Short of the arithmetic on confocal.** The pre-registration expected N3 to read 1.00–1.04 of the measured SD on
  confocal; it reads 0.82–0.84. The noise check sees little correlation there (median α 0.92–0.94, against the 0.54–0.56
  the arithmetic assumed), so most of Immerkær's shortfall on confocal isn't something N3 corrects. It stays inside the
  band.
- **Read, not judged** (outside the band's levels): the confocal and two-photon frames the noise check routes to the
  structured network at avg4–avg16 (2–6 per cell) have median α 0.09–0.25 and read 1.5–2.5× the measured SD. On these
  cleaner frames, image structure correlates neighbouring pixels, the noise check reads it as correlated noise, and N3's
  correction inflates the estimate; their median α stays above the floor (lowest 0.093). Widefield rises from 0.99 at raw
  to 1.28 at avg16 for the same reason, on a smaller scale. At these levels the measured SD is uncertain in both
  directions (FMD's captures bleach, which inflates it; at avg16 the truth shares 16 of its 50 captures with the input,
  which lowers it by about 18% in SD), so these ratios are a readout, not a bias measurement. Q3's bars judge the blend at
  every level and decide whether this matters.

**Validation** (FMD's validation plan, seed 2026, 46 images per level; never test_mix). The guard passed, so A2′ and A4′
were trained (today's default: routed Noise2Void with N2V2's U-Net, part A's settings and seed, 4 frames per FOV; every
level's training frames held both noise kinds, so each is a routed pair). Per arm, every (path, level) cell (blended −
input, harmed of 46, bar 1, bar 2), the unblended baseline against part A's rule, the choice by Q3's rule, τ with the
chosen arm, and the diagnostic's τ′:

<!-- q3b-validation -->
```text
Q3b validation (seed 2026, FMD's validation plan, one frame per FOV and level): Q3's blend (k9, smooth) with N3 or N4; paths A1, A2′, A3, A4′ (A2 and A4 retrained on today's default); FMD's protocol
the estimator guard ran first (q3b-guard); an arm with a frame N1 can't calibrate is excluded (N4), as in Q3
arm N3,k9,smooth   ran on 874/874
arm N4,k9,smooth   ran on 874/874
unblended (path level: unblended - input, harmed, part A's rule): A1 raw: +5.04 0/46 yes; A2′ raw: +6.70 0/46 yes; A3 raw: +5.56 0/46 yes; A1 avg2: +3.79 1/46 yes; A2′ avg2: +5.00 0/46 yes; A3 avg2: +4.12 0/46 yes; A4′ avg2: +5.08 0/46 yes; A1 avg4: +2.07 9/46 NO; A2′ avg4: +2.73 3/46 yes; A3 avg4: +2.11 4/46 yes; A4′ avg4: +2.48 3/46 yes; A1 avg8: -0.02 19/46 NO; A2′ avg8: +0.35 10/46 NO; A3 avg8: -0.14 17/46 NO; A4′ avg8: +0.51 10/46 NO; A1 avg16: -2.74 36/46 NO; A2′ avg16: -2.62 36/46 NO; A3 avg16: -3.01 40/46 NO; A4′ avg16: -1.78 26/46 NO
cells (path level: blended - input, harmed, bar 1, bar 2): per arm
arm N3,k9,smooth: A1 raw: +4.07 0/46 yes NO; A2′ raw: +4.81 0/46 yes NO; A3 raw: +4.41 0/46 yes NO; A1 avg2: +3.52 0/46 yes NO; A2′ avg2: +3.96 0/46 yes NO; A3 avg2: +3.65 0/46 yes NO; A4′ avg2: +4.06 0/46 yes NO; A1 avg4: +2.57 2/46 yes n/a; A2′ avg4: +2.78 3/46 yes yes; A3 avg4: +2.55 3/46 yes yes; A4′ avg4: +2.65 3/46 yes yes; A1 avg8: +1.36 6/46 NO n/a; A2′ avg8: +1.45 6/46 NO n/a; A3 avg8: +1.27 6/46 NO n/a; A4′ avg8: +1.44 5/46 NO n/a; A1 avg16: -0.23 11/46 NO n/a; A2′ avg16: -0.19 11/46 NO n/a; A3 avg16: -0.35 13/46 NO n/a; A4′ avg16: -0.20 12/46 NO n/a
arm N3,k9,smooth: cells passed 4/19, mean PSNR 35.8695
arm N4,k9,smooth: A1 raw: +4.64 0/46 yes NO; A2′ raw: +5.84 0/46 yes NO; A3 raw: +5.07 0/46 yes NO; A1 avg2: +3.81 0/46 yes yes; A2′ avg2: +4.56 0/46 yes NO; A3 avg2: +3.96 0/46 yes NO; A4′ avg2: +4.58 0/46 yes NO; A1 avg4: +2.54 3/46 yes n/a; A2′ avg4: +2.88 3/46 yes yes; A3 avg4: +2.43 3/46 yes yes; A4′ avg4: +2.54 3/46 yes yes; A1 avg8: +1.09 6/46 NO n/a; A2′ avg8: +1.23 6/46 NO n/a; A3 avg8: +0.87 7/46 NO n/a; A4′ avg8: +1.06 6/46 NO n/a; A1 avg16: -0.65 14/46 NO n/a; A2′ avg16: -0.70 20/46 NO n/a; A3 avg16: -0.99 21/46 NO n/a; A4′ avg16: -0.69 15/46 NO n/a
arm N4,k9,smooth: cells passed 5/19, mean PSNR 35.8963
chosen arm: N4,k9,smooth (5/19 cells, mean PSNR 35.8963)
trust threshold (chosen arm; the smallest tau flagging at most 10% of each of A1-A3's raw validation tiles): tau 0.6487 (A1 0.6437, A2′ 0.5103, A3 0.6487)
clean-input warning on N3's sigma (diagnostic, reported only; the largest tau' firing on at most 10% of the validation raw images): tau' 0.036436019072229486 (fires on 4/46)
```
<!-- /q3b-validation -->

- **Chosen: N4** (5 of 19 cells, N3 4). The extra cell is A1 at avg2, where N4's blend stays within 0.1 dB of the
  unblended path (+3.81 against +3.79). τ = 0.6487 (A3's), and the diagnostic's τ′ = 0.0364 on N3's σ̂, firing on 4 of
  the 46 raw validation images. Both were committed and pushed before the test.
- **At raw, most of Q3's cost is gone, not all.** On the same validation frames Q3's choice (N2) cost A1 2.91 dB at raw
  (+2.13 against +5.04 unblended); N4 costs A1 0.40, A2′ 0.86 and A3 0.49 dB, and N3 0.97, 1.89 and 1.15. Bar 2 at raw
  allows 0.05, so every raw cell still fails it, for both arms.
- **On the cleaner frames, Q3's protection is gone.** Q3's blend harmed no A1 or A3 validation image at avg8 or avg16.
  With N4, 6–7 of 46 are harmed at avg8 and 14–21 at avg16, where the means are 0.65–0.99 dB below the input; N3 does
  better (5–6 and 11–13 harmed, 0.19–0.35 dB below) and still fails bar 1. This follows from the blend's form: w falls as
  σ²_n rises, so a larger noise estimate leans the output further toward the network's. Q3's protection on clean frames
  came with N2 reading low; N3 and N4 read higher (the guard: 1.5–2.5× the measured SD on the frames routed to the
  structured network at avg4–avg16), and the network's own harm on those frames comes back.
- **The new baseline.** Unblended, A2′ passes part A's rule at raw, avg2 and avg4, and A4′ at avg2 and avg4; both fail
  it at avg8 (10 of 46 harmed) and avg16 (2.62 and 1.78 dB below the input), as brick 44's A2 and A4 did on test (A2 at
  avg4 too): today's default, retrained, still harms FMD's cleaner averaged frames.
- **What the test is for.** No arm passes bar 2 at raw on any path in validation, so adoption is unlikely. The
  pre-registration still runs the chosen arm once on test_mix: the verdict is decided there, and the diagnostic is read
  from the test blocks.

**Test** (test_mix, 48 images per level, the chosen arm once, run after the validation block was pushed; per path the
means, harmed images, bars 1 and 2 and part A's rule without the blend, then the networks', modalities', brightness and
the trust map's lines and the warning's counts; per level the warning's firing count and N3's σ̂ against the measured σ,
reported only):

<!-- q3b-test-raw -->
```text
Q3b test level raw (test_mix, FMD's protocol), arm N4,k9,smooth, tau 0.6487, tau' 0.036436019072229486
path                   input unblended  blended  change  harmed  bar1 bar2 rule unblended
A1 bundled             27.22     32.15    31.87   +4.65    0/48  yes  NO   yes
    networks: single 48: 32.15 -> 31.87
    modalities: Confocal 20: 32.70 -> 32.43; TwoPhoton 16: 31.98 -> 31.50; WideField 12: 31.45 -> 31.42
    brightness: all +1.21% -> +1.61% (within 2%: 24 -> 18); single 48: +1.21% -> +1.61% (within 2%: 24 -> 18); Confocal 20: +1.46% -> +2.12% (within 2%: 9 -> 3); TwoPhoton 16: +1.40% -> +1.80% (within 2%: 4 -> 4); WideField 12: +0.54% -> +0.51% (within 2%: 11 -> 11)
    trust: raw tiles flagged 418/3072
    warning: harmed (unblended) 0/48, warned 0
A2′ default (raw)      27.22     33.74    32.96   +5.74    0/48  yes  NO   yes
    networks: U-Net 36: 34.41 -> 33.38; structured 12: 31.76 -> 31.69
    modalities: Confocal 20: 35.00 -> 33.77; TwoPhoton 16: 33.66 -> 32.90; WideField 12: 31.76 -> 31.69
    brightness: all -1.17% -> -1.72% (within 2%: 16 -> 11); U-Net 36: +0.02% -> -0.79% (within 2%: 16 -> 11); structured 12: -4.75% -> -4.52% (within 2%: 0 -> 0); Confocal 20: +0.57% -> -0.64% (within 2%: 9 -> 5); TwoPhoton 16: -0.67% -> -0.97% (within 2%: 7 -> 6); WideField 12: -4.75% -> -4.52% (within 2%: 0 -> 0)
    trust: raw tiles flagged 80/3072
    warning: harmed (unblended) 0/48, warned 0
A3 adapt (app)         27.22     32.62    32.20   +4.99    0/48  yes  NO   yes
    networks: single 48: 32.62 -> 32.20
    modalities: Confocal 20: 33.30 -> 32.76; TwoPhoton 16: 32.26 -> 31.74; WideField 12: 31.96 -> 31.89
    brightness: all -0.65% -> +0.02% (within 2%: 20 -> 19); single 48: -0.65% -> +0.02% (within 2%: 20 -> 19); Confocal 20: -0.91% -> +0.44% (within 2%: 8 -> 7); TwoPhoton 16: +0.83% -> +1.01% (within 2%: 6 -> 6); WideField 12: -2.17% -> -2.00% (within 2%: 6 -> 6)
    trust: raw tiles flagged 439/3072
    warning: harmed (unblended) 0/48, warned 0
clean-input warning on N3's sigma (sigma < tau'; reported, never gated): fires on 8/48 images at this level
noise estimate on test_mix (reported, never gated): N3's sigma (N4 shares it) over the measured sigma, median per modality and network
    Confocal   U-Net       20 0.7925
    TwoPhoton  U-Net       16 0.9552
    WideField  structured  12 1.0435
```
<!-- /q3b-test-raw -->

<!-- q3b-test-avg2 -->
```text
Q3b test level avg2 (test_mix, FMD's protocol), arm N4,k9,smooth, tau 0.6487, tau' 0.036436019072229486
path                   input unblended  blended  change  harmed  bar1 bar2 rule unblended
A1 bundled             30.08     33.21    33.57   +3.50    0/48  yes  yes  yes
    networks: single 48: 33.21 -> 33.57
    modalities: Confocal 20: 33.66 -> 34.55; TwoPhoton 16: 32.20 -> 32.19; WideField 12: 33.81 -> 33.80
    brightness: all +0.49% -> +0.37% (within 2%: 19 -> 16); single 48: +0.49% -> +0.37% (within 2%: 19 -> 16); Confocal 20: +2.95% -> +2.70% (within 2%: 10 -> 6); TwoPhoton 16: -2.67% -> -2.69% (within 2%: 2 -> 3); WideField 12: +0.60% -> +0.56% (within 2%: 7 -> 7)
    warning: harmed (unblended) 2/48, warned 0
A2′ default (raw)      30.08     34.36    34.10   +4.02    0/48  yes  NO   yes
    networks: U-Net 36: 34.75 -> 34.37; structured 12: 33.19 -> 33.28
    modalities: Confocal 20: 35.86 -> 35.54; TwoPhoton 16: 33.35 -> 32.90; WideField 12: 33.19 -> 33.28
    brightness: all -1.42% -> -1.92% (within 2%: 14 -> 18); U-Net 36: -0.50% -> -1.24% (within 2%: 13 -> 17); structured 12: -4.19% -> -3.94% (within 2%: 1 -> 1); Confocal 20: +2.51% -> +1.29% (within 2%: 10 -> 14); TwoPhoton 16: -4.26% -> -4.41% (within 2%: 3 -> 3); WideField 12: -4.19% -> -3.94% (within 2%: 1 -> 1)
    warning: harmed (unblended) 0/48, warned 0
A3 adapt (app)         30.08     33.51    33.65   +3.57    0/48  yes  yes  yes
    networks: single 48: 33.51 -> 33.65
    modalities: Confocal 20: 34.49 -> 34.84; TwoPhoton 16: 32.41 -> 32.30; WideField 12: 33.35 -> 33.47
    brightness: all -1.42% -> -0.86% (within 2%: 18 -> 23); single 48: -1.42% -> -0.86% (within 2%: 18 -> 23); Confocal 20: -0.04% -> +1.20% (within 2%: 7 -> 12); TwoPhoton 16: -2.89% -> -2.99% (within 2%: 3 -> 3); WideField 12: -1.76% -> -1.47% (within 2%: 8 -> 8)
    warning: harmed (unblended) 0/48, warned 0
A4′ default (avg2)     30.08     34.34    34.01   +3.93    0/48  yes  NO   yes
    networks: U-Net 36: 34.61 -> 34.14; structured 12: 33.53 -> 33.61
    modalities: Confocal 20: 35.87 -> 35.41; TwoPhoton 16: 33.03 -> 32.56; WideField 12: 33.53 -> 33.61
    brightness: all -4.45% -> -3.83% (within 2%: 13 -> 12); U-Net 36: -5.12% -> -4.34% (within 2%: 7 -> 4); structured 12: -2.44% -> -2.31% (within 2%: 6 -> 8); Confocal 20: -3.23% -> -2.07% (within 2%: 4 -> 2); TwoPhoton 16: -7.48% -> -7.18% (within 2%: 3 -> 2); WideField 12: -2.44% -> -2.31% (within 2%: 6 -> 8)
    warning: harmed (unblended) 0/48, warned 0
clean-input warning on N3's sigma (sigma < tau'; reported, never gated): fires on 9/48 images at this level
noise estimate on test_mix (reported, never gated): N3's sigma (N4 shares it) over the measured sigma, median per modality and network
    Confocal   U-Net       20 0.8446
    TwoPhoton  U-Net       16 0.9025
    WideField  structured  12 0.9941
```
<!-- /q3b-test-avg2 -->

<!-- q3b-test-avg4 -->
```text
Q3b test level avg4 (test_mix, FMD's protocol), arm N4,k9,smooth, tau 0.6487, tau' 0.036436019072229486
path                   input unblended  blended  change  harmed  bar1 bar2 rule unblended
A1 bundled             32.86     34.18    35.22   +2.36    4/48  yes  n/a  NO
    networks: single 48: 34.18 -> 35.22
    modalities: Confocal 20: 34.19 -> 36.24; TwoPhoton 16: 33.11 -> 33.64; WideField 12: 35.59 -> 35.63
    brightness: all +2.42% -> +1.96% (within 2%: 17 -> 23); single 48: +2.42% -> +1.96% (within 2%: 17 -> 23); Confocal 20: +3.11% -> +2.28% (within 2%: 4 -> 10); TwoPhoton 16: +2.74% -> +2.44% (within 2%: 3 -> 3); WideField 12: +0.84% -> +0.79% (within 2%: 10 -> 10)
    trust: harmed tiles flagged 325/702
    warning: harmed (unblended) 16/48, warned 12
A2′ default (raw)      32.86     34.92    35.40   +2.54    4/48  yes  yes  yes
    networks: U-Net 32: 35.97 -> 36.07; structured 16: 32.82 -> 34.05
    modalities: Confocal 20: 35.40 -> 36.60; TwoPhoton 16: 34.57 -> 34.26; WideField 12: 34.58 -> 34.91
    brightness: all +0.28% -> -0.01% (within 2%: 14 -> 14); U-Net 32: +2.68% -> +1.89% (within 2%: 12 -> 12); structured 16: -4.53% -> -3.80% (within 2%: 2 -> 2); Confocal 20: +1.58% -> +0.72% (within 2%: 8 -> 8); TwoPhoton 16: +1.46% -> +1.40% (within 2%: 4 -> 4); WideField 12: -3.47% -> -3.09% (within 2%: 2 -> 2)
    trust: harmed tiles flagged 93/422
    warning: harmed (unblended) 5/48, warned 1
A3 adapt (app)         32.86     34.28    35.08   +2.22    4/48  yes  n/a  NO
    networks: single 48: 34.28 -> 35.08
    modalities: Confocal 20: 34.75 -> 36.21; TwoPhoton 16: 33.52 -> 33.75; WideField 12: 34.52 -> 34.95
    brightness: all +0.77% -> +1.12% (within 2%: 24 -> 22); single 48: +0.77% -> +1.12% (within 2%: 24 -> 22); Confocal 20: +0.92% -> +1.56% (within 2%: 15 -> 11); TwoPhoton 16: +2.22% -> +2.18% (within 2%: 3 -> 3); WideField 12: -1.42% -> -1.01% (within 2%: 6 -> 8)
    trust: harmed tiles flagged 186/516
    warning: harmed (unblended) 9/48, warned 5
A4′ default (avg4)     32.86     34.92    35.28   +2.42    4/48  yes  n/a  NO
    networks: U-Net 32: 35.81 -> 35.84; structured 16: 33.14 -> 34.17
    modalities: Confocal 20: 35.28 -> 36.23; TwoPhoton 16: 34.58 -> 34.26; WideField 12: 34.77 -> 35.06
    brightness: all +3.44% -> +2.51% (within 2%: 12 -> 13); U-Net 32: +6.10% -> +4.54% (within 2%: 4 -> 4); structured 16: -1.89% -> -1.53% (within 2%: 8 -> 9); Confocal 20: +4.81% -> +2.98% (within 2%: 1 -> 1); TwoPhoton 16: +5.01% -> +4.39% (within 2%: 4 -> 4); WideField 12: -0.93% -> -0.76% (within 2%: 7 -> 8)
    trust: harmed tiles flagged 121/455
    warning: harmed (unblended) 8/48, warned 4
clean-input warning on N3's sigma (sigma < tau'; reported, never gated): fires on 24/48 images at this level
noise estimate on test_mix (reported, never gated): N3's sigma (N4 shares it) over the measured sigma, median per modality and network
    Confocal   U-Net       16 0.8484
    Confocal   structured   4 1.7159
    TwoPhoton  U-Net       16 1.0098
    WideField  structured  12 1.0228
```
<!-- /q3b-test-avg4 -->

<!-- q3b-test-avg8 -->
```text
Q3b test level avg8 (test_mix, FMD's protocol), arm N4,k9,smooth, tau 0.6487, tau' 0.036436019072229486
path                   input unblended  blended  change  harmed  bar1 bar2 rule unblended
A1 bundled             36.03     34.86    36.79   +0.76   10/48  NO   n/a  NO
    networks: single 48: 34.86 -> 36.79
    modalities: Confocal 20: 34.46 -> 38.09; TwoPhoton 16: 33.44 -> 34.57; WideField 12: 37.41 -> 37.58
    brightness: all +0.39% -> -0.17% (within 2%: 24 -> 27); single 48: +0.39% -> -0.17% (within 2%: 24 -> 27); Confocal 20: +2.70% -> +1.72% (within 2%: 9 -> 13); TwoPhoton 16: -2.18% -> -2.61% (within 2%: 3 -> 2); WideField 12: -0.03% -> -0.07% (within 2%: 12 -> 12)
    trust: harmed tiles flagged 516/1468
    warning: harmed (unblended) 27/48, warned 15
A2′ default (raw)      36.03     35.32    36.61   +0.59    9/48  NO   n/a  NO
    networks: U-Net 32: 36.30 -> 37.35; structured 16: 33.36 -> 35.14
    modalities: Confocal 20: 35.76 -> 38.21; TwoPhoton 16: 34.83 -> 35.00; WideField 12: 35.23 -> 36.11
    brightness: all -1.38% -> -1.65% (within 2%: 15 -> 14); U-Net 32: +0.07% -> -0.75% (within 2%: 14 -> 11); structured 16: -4.26% -> -3.45% (within 2%: 1 -> 3); Confocal 20: +1.24% -> +0.52% (within 2%: 10 -> 10); TwoPhoton 16: -2.72% -> -3.01% (within 2%: 4 -> 2); WideField 12: -3.94% -> -3.45% (within 2%: 1 -> 2)
    trust: harmed tiles flagged 201/1018
    warning: harmed (unblended) 20/48, warned 10
A3 adapt (app)         36.03     34.81    36.49   +0.46   10/48  NO   n/a  NO
    networks: single 48: 34.81 -> 36.49
    modalities: Confocal 20: 35.19 -> 38.00; TwoPhoton 16: 34.11 -> 34.80; WideField 12: 35.11 -> 36.22
    brightness: all -1.12% -> -0.97% (within 2%: 19 -> 22); single 48: -1.12% -> -0.97% (within 2%: 19 -> 22); Confocal 20: +0.88% -> +1.13% (within 2%: 14 -> 14); TwoPhoton 16: -2.47% -> -2.75% (within 2%: 2 -> 2); WideField 12: -2.67% -> -2.11% (within 2%: 3 -> 6)
    trust: harmed tiles flagged 400/1415
    warning: harmed (unblended) 28/48, warned 14
A4′ default (avg8)     36.03     36.00    36.96   +0.94    4/48  yes  n/a  NO
    networks: U-Net 32: 36.78 -> 37.57; structured 16: 34.44 -> 35.75
    modalities: Confocal 20: 35.89 -> 37.86; TwoPhoton 16: 35.82 -> 35.86; WideField 12: 36.40 -> 36.93
    brightness: all +1.78% -> +0.74% (within 2%: 10 -> 14); U-Net 32: +3.67% -> +1.95% (within 2%: 4 -> 6); structured 16: -2.01% -> -1.68% (within 2%: 6 -> 8); Confocal 20: +4.75% -> +2.88% (within 2%: 1 -> 3); TwoPhoton 16: +0.84% -> -0.05% (within 2%: 4 -> 4); WideField 12: -1.92% -> -1.76% (within 2%: 5 -> 7)
    trust: harmed tiles flagged 167/767
    warning: harmed (unblended) 14/48, warned 10
clean-input warning on N3's sigma (sigma < tau'; reported, never gated): fires on 28/48 images at this level
noise estimate on test_mix (reported, never gated): N3's sigma (N4 shares it) over the measured sigma, median per modality and network
    Confocal   U-Net       16 0.9058
    Confocal   structured   4 2.4979
    TwoPhoton  U-Net       16 0.9344
    WideField  structured  12 1.1382
```
<!-- /q3b-test-avg8 -->

<!-- q3b-test-avg16 -->
```text
Q3b test level avg16 (test_mix, FMD's protocol), arm N4,k9,smooth, tau 0.6487, tau' 0.036436019072229486
path                   input unblended  blended  change  harmed  bar1 bar2 rule unblended
A1 bundled             39.70     35.50    38.62   -1.08   20/48  NO   n/a  NO
    networks: single 48: 35.50 -> 38.62
    modalities: Confocal 20: 34.52 -> 39.66; TwoPhoton 16: 34.49 -> 37.11; WideField 12: 38.49 -> 38.92
    brightness: all +0.24% -> -0.37% (within 2%: 32 -> 33); single 48: +0.24% -> -0.37% (within 2%: 32 -> 33); Confocal 20: +1.08% -> +0.05% (within 2%: 15 -> 16); TwoPhoton 16: -0.83% -> -1.33% (within 2%: 5 -> 5); WideField 12: +0.26% -> +0.21% (within 2%: 12 -> 12)
    trust: harmed tiles flagged 803/2198
    warning: harmed (unblended) 40/48, warned 24
A2′ default (raw)      39.70     35.75    38.22   -1.48   26/48  NO   n/a  NO
    networks: U-Net 28: 37.59 -> 40.12; structured 20: 33.17 -> 35.55
    modalities: Confocal 20: 35.80 -> 39.41; TwoPhoton 16: 35.39 -> 36.94; WideField 12: 36.13 -> 37.94
    brightness: all -1.65% -> -1.88% (within 2%: 19 -> 18); U-Net 28: +0.24% -> -0.81% (within 2%: 16 -> 15); structured 20: -4.28% -> -3.39% (within 2%: 3 -> 3); Confocal 20: -0.21% -> -1.02% (within 2%: 12 -> 11); TwoPhoton 16: -2.10% -> -2.38% (within 2%: 6 -> 6); WideField 12: -3.44% -> -2.66% (within 2%: 1 -> 1)
    trust: harmed tiles flagged 445/2279
    warning: harmed (unblended) 46/48, warned 26
A3 adapt (app)         39.70     35.30    38.20   -1.50   21/48  NO   n/a  NO
    networks: single 48: 35.30 -> 38.20
    modalities: Confocal 20: 35.37 -> 39.42; TwoPhoton 16: 34.82 -> 36.82; WideField 12: 35.81 -> 38.01
    brightness: all -1.31% -> -1.16% (within 2%: 20 -> 27); single 48: -1.31% -> -1.16% (within 2%: 20 -> 27); Confocal 20: -0.62% -> -0.43% (within 2%: 14 -> 13); TwoPhoton 16: -1.34% -> -1.72% (within 2%: 4 -> 5); WideField 12: -2.42% -> -1.63% (within 2%: 2 -> 9)
    trust: harmed tiles flagged 640/2286
    warning: harmed (unblended) 48/48, warned 28
A4′ default (avg16)    39.70     37.00    38.43   -1.28   25/48  NO   n/a  NO
    networks: U-Net 28: 39.21 -> 40.38; structured 20: 33.91 -> 35.69
    modalities: Confocal 20: 37.33 -> 39.37; TwoPhoton 16: 36.71 -> 37.38; WideField 12: 36.85 -> 38.26
    brightness: all -1.57% -> -1.51% (within 2%: 20 -> 22); U-Net 28: +0.05% -> -0.44% (within 2%: 16 -> 16); structured 20: -3.84% -> -3.00% (within 2%: 4 -> 6); Confocal 20: -0.43% -> -0.67% (within 2%: 11 -> 11); TwoPhoton 16: -2.05% -> -2.05% (within 2%: 7 -> 7); WideField 12: -2.84% -> -2.19% (within 2%: 2 -> 4)
    trust: harmed tiles flagged 286/1869
    warning: harmed (unblended) 37/48, warned 17
clean-input warning on N3's sigma (sigma < tau'; reported, never gated): fires on 28/48 images at this level
noise estimate on test_mix (reported, never gated): N3's sigma (N4 shares it) over the measured sigma, median per modality and network
    Confocal   U-Net       16 1.0276
    Confocal   structured   4 3.8926
    TwoPhoton  U-Net       12 1.0428
    TwoPhoton  structured   4 2.6123
    WideField  structured  12 1.3001
```
<!-- /q3b-test-avg16 -->

**Reading, by the pre-registered rules.**
- **Not adopted** <!-- q3b-verdict: not-adopted -->: 7 of 19 cells pass both bars, and no path passes at every level.
  - **At raw, bar 2 fails on all three paths that run there:** the blend costs A1 0.28 dB, A2′ 0.78 and A3 0.42, against
    0.05 allowed.
  - **At avg2,** A1 and A3 gain from it (+0.36 and +0.14 dB), while A2′ and A4′ lose 0.26 and 0.33.
  - **On the cleaner frames, bar 1 fails where Q3's held.** At avg8, A1, A2′ and A3 harm 9–10 of 48 images (5 allowed; A4′
    harms 4). At avg16 every path ends 1.08–1.50 dB below the untouched input, with 20–26 of 48 images harmed. On the
    same test, Q3's blend harmed at most 1 of 48 at avg8 and avg16, and at avg16 ended 0.56–0.78 dB above the input.
  - Nothing ships, and the README's limitation stays.
- **What the corrected estimate fixed.** For A1 and A3 (the same models as Q3), the cost at raw fell from 2.36 and 2.77 dB
  to 0.28 and 0.42. On the 12 widefield images that A2′ sends to the structured network, the blend now costs 0.07 dB
  (31.76 → 31.69), where Q3's took A2 from 31.76 to 25.96. N3 reads 1.04 of the measured σ on those images. Immerkær read
  0.28 in the guard.
- **What it didn't fix.** At raw, A2′'s U-Net images still lose 1.03 dB (34.41 → 33.38).
  - **Confocal loses 1.23 dB.** N3 reads 0.79 of the measured σ there (0.63 in variance), so σ²_n is too small and w
    stays high.
  - **Two-photon loses 0.76 dB,** although N3 reads 0.96 of the measured σ. An accurate frame-level σ²_n wasn't enough
    there.
  - This pass doesn't separate what else sets the cost: N4's per-pixel shape, the 9 × 9 residual window, or the
    network's own errors.
- **Why the cleaner frames are harmed again.** The cause is the one validation showed. w falls as σ²_n rises, and N3
  reads high on the cleaner frames that the noise check routes to the structured network. On test_mix those read
  1.72–3.89× the measured σ on confocal at avg4–avg16 and 2.61× on two-photon at avg16; widefield rises from 1.04 at raw
  to 1.30 at avg16. The output therefore leans toward the network on exactly the frames where the network harms.
  The blend still lifts every path well above its own unblended output there (+1.43 to +3.12 dB at avg16). It doesn't
  lift them above the input.
- **The new baseline (unblended, reported).** A2′ scores 33.74 dB at raw, against 33.24 for brick 44's A2. It passes part
  A's rule at raw, avg2 and avg4. A4′ passes at avg2 only (at avg4, 8 of 48 images are harmed; it passed there in
  validation). Both fail at avg8 and avg16: at avg16 A2′ scores 35.75 and A4′ 37.00 against an input of 39.70. Today's
  default, retrained, still harms FMD's cleaner averaged frames, as brick 44 found.
- **Trust map: not shipped** <!-- q3b-trust: not-shipped -->. τ = 0.6487 flagged 13.6% and 14.3% of A1's and A3's raw
  test tiles, above the 10% cap (A2′ 2.6%; validation had held all three inside it). It caught 15–46% of each failing
  path's harmed tiles at avg4–avg16, against 80% needed. The best was A1 at avg4, 325 of 702; Q3's map caught at most
  18.9%.
- **The diagnostic (reported only; it never enters the verdict).** Brick 44's clean-input warning was rebuilt on N3's σ̂,
  with τ′ = 0.0364 from validation.
  <!-- q3b-diagnostic: raw-fires 8/48; A1 51/85 of 97; A2′ 37/71 of 97; A3 47/85 of 97; A4′ 31/59 of 89 -->
  - **Raw firing:** it fires on 8 of 48 raw test images (16.7%). It fired on 4 of 46 in validation, and brick 44's bar
    (10%) allowed 4 of 48.
  - **Recall, pooled over the levels per path (unblended harm):** 51 of A1's 85 harmed images (60%), 37 of A2′'s 71
    (52%), 47 of A3's 85 (55%) and 31 of A4′'s 59 (53%). Brick 44's Immerkær warning caught 28–35%, and its bar was 80%.
  - **Precision:** of the 97 firings over the levels where each path ran, 51, 37 and 47 were on images A1, A2′ and A3
    harmed (53%, 38%, 48%). For A4′, which doesn't run at raw, it was 31 of 89 (35%).
  - The correction moves the warning along its trade-off rather than past it: 1.5–2.1× brick 44's recall, at more than
    its raw false-alarm budget. Nothing ships from it; a warning would need its own pre-registered pass.
- **N3's estimate on test_mix (reported).** At raw and avg2, N3 reads 0.79–1.04 of the measured σ in every cell, inside the
  guard's band (validation: 0.82–0.99). Confocal still reads lowest (0.79 at raw), as in the guard.

## Overlap audit of MDC25's patches (brick 55)

MDC25 doesn't record which source volume each 64 × 64 × 16 patch was cropped from, so two patches may be crops of one
volume and share voxels. Brick 55's pre-registration asks for each set's counts before any of brick 56's arms train
(reported, not a gate). A test patch counts as overlapping a training-split patch when at least two 16-voxel runs along x
of its noisy data occur in that training patch at the same offset (dx, dy, dz). Runs of one repeated value don't count.
Overlapping crops share bit-identical noisy voxels, and independent noise doesn't repeat 16 values. The audit reads
noisy data only, and only the splits brick 56 uses: 2,000 training-split patches and 250 test patches per set. A patch
has 16 × 64 × 49 = 50,176 runs. Each block is the verbatim output of
`dora-bio overlap-audit --dataset <set> --show all`, and gate 55 re-runs it when the data is present.

- **Tribolium: 107 of 250 test patches overlap** a training-split patch, in 151 pairs. 77 of them overlap one training
  patch, 22 overlap two, 3 overlap three, 4 overlap four and 1 overlaps five. The shared runs per pair range from 12 to
  32,430, median 4,512 (9% of a patch; the largest is 65%).
- **Planaria: 8 of 250 test patches overlap**, each with one training patch, sharing 330 to 23,424 runs.
- **What brick 56 does with this** (as pre-registered). Both sets have overlapping test patches, so its bars are also
  read on the non-overlapping ones (143 on Tribolium, 242 on Planaria; reported). Its supervised readout on each set says
  that the supervised networks were trained on references of voxels in the test.
- Bricks 38 and 44 scored Tribolium on all 250 test patches. This audit is reported beside those scores and doesn't
  re-read them.

<!-- overlap-tribolium -->
```text
mdc25-tribolium-2d: 107 of 250 test patches share voxels with a training-split patch (151 test–training pairs; at least 2 shared 16-voxel runs along x at one offset; 2000 training-split patches, 12,544,000 test runs indexed)
  mdc25-tribolium-2d/15252 ~ mdc25-tribolium-2d/01859: offset (-12, -35, 7), 9657 runs
  mdc25-tribolium-2d/15253 ~ mdc25-tribolium-2d/00221: offset (46, 35, -5), 957 runs
  mdc25-tribolium-2d/15255 ~ mdc25-tribolium-2d/01906: offset (45, 37, -7), 972 runs
  mdc25-tribolium-2d/15256 ~ mdc25-tribolium-2d/01516: offset (-42, -54, 6), 700 runs
  mdc25-tribolium-2d/15258 ~ mdc25-tribolium-2d/00728: offset (-23, 4, 5), 17160 runs
  mdc25-tribolium-2d/15259 ~ mdc25-tribolium-2d/00265: offset (-25, 55, 5), 2376 runs
  mdc25-tribolium-2d/15264 ~ mdc25-tribolium-2d/01954: offset (-33, 12, -13), 2496 runs
  mdc25-tribolium-2d/15265 ~ mdc25-tribolium-2d/00911: offset (26, -53, -11), 1265 runs
  mdc25-tribolium-2d/15266 ~ mdc25-tribolium-2d/00908: offset (-22, 9, 10), 8910 runs
  mdc25-tribolium-2d/15268 ~ mdc25-tribolium-2d/00618: offset (35, -34, -13), 1260 runs
  mdc25-tribolium-2d/15268 ~ mdc25-tribolium-2d/00662: offset (41, -63, -9), 56 runs
  mdc25-tribolium-2d/15268 ~ mdc25-tribolium-2d/00940: offset (41, 10, 4), 5184 runs
  mdc25-tribolium-2d/15268 ~ mdc25-tribolium-2d/01413: offset (-38, -2, 6), 6820 runs
  mdc25-tribolium-2d/15269 ~ mdc25-tribolium-2d/01616: offset (-16, -1, -9), 14553 runs
  mdc25-tribolium-2d/15271 ~ mdc25-tribolium-2d/00367: offset (23, -54, -1), 3900 runs
  mdc25-tribolium-2d/15271 ~ mdc25-tribolium-2d/00837: offset (-3, -17, 1), 32430 runs
  mdc25-tribolium-2d/15272 ~ mdc25-tribolium-2d/00869: offset (36, 9, -2), 10010 runs
  mdc25-tribolium-2d/15275 ~ mdc25-tribolium-2d/01339: offset (-37, 13, 9), 4284 runs
  mdc25-tribolium-2d/15277 ~ mdc25-tribolium-2d/01817: offset (3, -54, -11), 2300 runs
  mdc25-tribolium-2d/15278 ~ mdc25-tribolium-2d/01636: offset (13, 61, 7), 972 runs
  mdc25-tribolium-2d/15279 ~ mdc25-tribolium-2d/00134: offset (-1, 29, 14), 3360 runs
  mdc25-tribolium-2d/15279 ~ mdc25-tribolium-2d/00517: offset (0, -33, 2), 21266 runs
  mdc25-tribolium-2d/15284 ~ mdc25-tribolium-2d/00198: offset (-11, 43, 0), 12768 runs
  mdc25-tribolium-2d/15284 ~ mdc25-tribolium-2d/00274: offset (-2, -21, 6), 20210 runs
  mdc25-tribolium-2d/15285 ~ mdc25-tribolium-2d/00574: offset (35, 26, 6), 5320 runs
  mdc25-tribolium-2d/15285 ~ mdc25-tribolium-2d/00878: offset (2, -39, 3), 15275 runs
  mdc25-tribolium-2d/15285 ~ mdc25-tribolium-2d/01058: offset (38, 59, 1), 825 runs
  mdc25-tribolium-2d/15289 ~ mdc25-tribolium-2d/01064: offset (25, 17, -12), 4512 runs
  mdc25-tribolium-2d/15292 ~ mdc25-tribolium-2d/01925: offset (10, -28, -11), 7020 runs
  mdc25-tribolium-2d/15296 ~ mdc25-tribolium-2d/01758: offset (-40, 23, 8), 2952 runs
  mdc25-tribolium-2d/15303 ~ mdc25-tribolium-2d/00775: offset (30, 27, 3), 9139 runs
  mdc25-tribolium-2d/15309 ~ mdc25-tribolium-2d/00104: offset (9, -61, 3), 1560 runs
  mdc25-tribolium-2d/15309 ~ mdc25-tribolium-2d/00656: offset (38, -26, -7), 3762 runs
  mdc25-tribolium-2d/15310 ~ mdc25-tribolium-2d/00113: offset (-29, -42, -9), 3080 runs
  mdc25-tribolium-2d/15310 ~ mdc25-tribolium-2d/01038: offset (22, 22, 2), 15876 runs
  mdc25-tribolium-2d/15312 ~ mdc25-tribolium-2d/00143: offset (22, -49, -15), 405 runs
  mdc25-tribolium-2d/15316 ~ mdc25-tribolium-2d/01750: offset (5, -22, 1), 27720 runs
  mdc25-tribolium-2d/15320 ~ mdc25-tribolium-2d/00446: offset (-26, 48, 0), 5888 runs
  mdc25-tribolium-2d/15324 ~ mdc25-tribolium-2d/00487: offset (-26, 13, 1), 17595 runs
  mdc25-tribolium-2d/15325 ~ mdc25-tribolium-2d/00504: offset (27, -26, -4), 10032 runs
  mdc25-tribolium-2d/15325 ~ mdc25-tribolium-2d/01182: offset (39, -33, 1), 4650 runs
  mdc25-tribolium-2d/15327 ~ mdc25-tribolium-2d/01492: offset (13, -39, -6), 9000 runs
  mdc25-tribolium-2d/15329 ~ mdc25-tribolium-2d/01887: offset (28, 53, 12), 924 runs
  mdc25-tribolium-2d/15330 ~ mdc25-tribolium-2d/01708: offset (33, 24, -10), 3840 runs
  mdc25-tribolium-2d/15333 ~ mdc25-tribolium-2d/01617: offset (-30, -1, 2), 16758 runs
  mdc25-tribolium-2d/15334 ~ mdc25-tribolium-2d/00726: offset (23, -44, -14), 1040 runs
  mdc25-tribolium-2d/15334 ~ mdc25-tribolium-2d/00861: offset (15, 6, -2), 27608 runs
  mdc25-tribolium-2d/15336 ~ mdc25-tribolium-2d/01928: offset (-40, 43, 4), 2268 runs
  mdc25-tribolium-2d/15340 ~ mdc25-tribolium-2d/00710: offset (-47, -61, 14), 12 runs
  mdc25-tribolium-2d/15340 ~ mdc25-tribolium-2d/01445: offset (20, 18, 6), 13340 runs
  mdc25-tribolium-2d/15342 ~ mdc25-tribolium-2d/01190: offset (21, 62, -7), 504 runs
  mdc25-tribolium-2d/15345 ~ mdc25-tribolium-2d/01653: offset (-18, -14, -7), 13950 runs
  mdc25-tribolium-2d/15346 ~ mdc25-tribolium-2d/00406: offset (26, -13, 14), 2346 runs
  mdc25-tribolium-2d/15346 ~ mdc25-tribolium-2d/00522: offset (3, 18, -13), 6348 runs
  mdc25-tribolium-2d/15346 ~ mdc25-tribolium-2d/00691: offset (-30, 61, 13), 171 runs
  mdc25-tribolium-2d/15346 ~ mdc25-tribolium-2d/00742: offset (-23, -34, -9), 5460 runs
  mdc25-tribolium-2d/15346 ~ mdc25-tribolium-2d/01551: offset (6, -53, -7), 4257 runs
  mdc25-tribolium-2d/15347 ~ mdc25-tribolium-2d/01322: offset (-19, -17, 7), 12690 runs
  mdc25-tribolium-2d/15348 ~ mdc25-tribolium-2d/01456: offset (-19, -37, -4), 9720 runs
  mdc25-tribolium-2d/15349 ~ mdc25-tribolium-2d/01630: offset (-14, 27, -5), 14245 runs
  mdc25-tribolium-2d/15350 ~ mdc25-tribolium-2d/01087: offset (5, 51, -12), 2288 runs
  mdc25-tribolium-2d/15354 ~ mdc25-tribolium-2d/00472: offset (20, 50, -1), 6090 runs
  mdc25-tribolium-2d/15356 ~ mdc25-tribolium-2d/01137: offset (44, 46, 10), 540 runs
  mdc25-tribolium-2d/15359 ~ mdc25-tribolium-2d/00321: offset (-7, -25, -15), 1638 runs
  mdc25-tribolium-2d/15361 ~ mdc25-tribolium-2d/00453: offset (25, -23, 6), 9840 runs
  mdc25-tribolium-2d/15363 ~ mdc25-tribolium-2d/00099: offset (18, 17, 5), 16027 runs
  mdc25-tribolium-2d/15365 ~ mdc25-tribolium-2d/00435: offset (-17, 13, 3), 21216 runs
  mdc25-tribolium-2d/15368 ~ mdc25-tribolium-2d/00961: offset (48, 23, 6), 410 runs
  mdc25-tribolium-2d/15369 ~ mdc25-tribolium-2d/00611: offset (1, -46, 10), 5184 runs
  mdc25-tribolium-2d/15369 ~ mdc25-tribolium-2d/00871: offset (-31, -57, 6), 1260 runs
  mdc25-tribolium-2d/15369 ~ mdc25-tribolium-2d/00997: offset (-30, -13, 1), 14535 runs
  mdc25-tribolium-2d/15370 ~ mdc25-tribolium-2d/00698: offset (22, -6, -13), 4698 runs
  mdc25-tribolium-2d/15370 ~ mdc25-tribolium-2d/00729: offset (-9, -54, -4), 4800 runs
  mdc25-tribolium-2d/15371 ~ mdc25-tribolium-2d/00034: offset (13, -61, -11), 540 runs
  mdc25-tribolium-2d/15372 ~ mdc25-tribolium-2d/00186: offset (-33, 51, -6), 2080 runs
  mdc25-tribolium-2d/15372 ~ mdc25-tribolium-2d/01255: offset (6, 43, -11), 4515 runs
  mdc25-tribolium-2d/15373 ~ mdc25-tribolium-2d/01170: offset (39, -49, -4), 1800 runs
  mdc25-tribolium-2d/15373 ~ mdc25-tribolium-2d/01629: offset (-16, 48, -6), 5280 runs
  mdc25-tribolium-2d/15374 ~ mdc25-tribolium-2d/00834: offset (47, 16, -4), 1152 runs
  mdc25-tribolium-2d/15374 ~ mdc25-tribolium-2d/01960: offset (11, 62, 3), 988 runs
  mdc25-tribolium-2d/15375 ~ mdc25-tribolium-2d/00829: offset (-1, -41, -10), 6624 runs
  mdc25-tribolium-2d/15379 ~ mdc25-tribolium-2d/00003: offset (19, 19, -9), 9450 runs
  mdc25-tribolium-2d/15379 ~ mdc25-tribolium-2d/00766: offset (10, 17, -7), 16497 runs
  mdc25-tribolium-2d/15379 ~ mdc25-tribolium-2d/00770: offset (46, -29, -5), 1155 runs
  mdc25-tribolium-2d/15379 ~ mdc25-tribolium-2d/01477: offset (48, -23, 10), 246 runs
  mdc25-tribolium-2d/15390 ~ mdc25-tribolium-2d/00200: offset (32, 56, 0), 2176 runs
  mdc25-tribolium-2d/15392 ~ mdc25-tribolium-2d/01915: offset (-45, -23, 13), 492 runs
  mdc25-tribolium-2d/15398 ~ mdc25-tribolium-2d/00699: offset (-22, 27, 11), 4995 runs
  mdc25-tribolium-2d/15398 ~ mdc25-tribolium-2d/01575: offset (-42, -37, 15), 189 runs
  mdc25-tribolium-2d/15401 ~ mdc25-tribolium-2d/00583: offset (44, -44, -6), 1000 runs
  mdc25-tribolium-2d/15402 ~ mdc25-tribolium-2d/00151: offset (-26, 50, -15), 322 runs
  mdc25-tribolium-2d/15403 ~ mdc25-tribolium-2d/00027: offset (35, 14, 0), 11200 runs
  mdc25-tribolium-2d/15404 ~ mdc25-tribolium-2d/01384: offset (-46, 14, -6), 1500 runs
  mdc25-tribolium-2d/15404 ~ mdc25-tribolium-2d/01403: offset (-9, 63, -1), 600 runs
  mdc25-tribolium-2d/15406 ~ mdc25-tribolium-2d/00488: offset (-33, 29, 9), 3920 runs
  mdc25-tribolium-2d/15406 ~ mdc25-tribolium-2d/00731: offset (-3, 48, -7), 6624 runs
  mdc25-tribolium-2d/15406 ~ mdc25-tribolium-2d/01673: offset (31, -48, -10), 1728 runs
  mdc25-tribolium-2d/15406 ~ mdc25-tribolium-2d/01893: offset (48, -60, -10), 24 runs
  mdc25-tribolium-2d/15408 ~ mdc25-tribolium-2d/01022: offset (32, 26, 5), 7106 runs
  mdc25-tribolium-2d/15409 ~ mdc25-tribolium-2d/01064: offset (5, 49, -12), 2640 runs
  mdc25-tribolium-2d/15412 ~ mdc25-tribolium-2d/00372: offset (-44, 5, 11), 1475 runs
  mdc25-tribolium-2d/15415 ~ mdc25-tribolium-2d/01856: offset (29, 55, -14), 360 runs
  mdc25-tribolium-2d/15416 ~ mdc25-tribolium-2d/01662: offset (-18, 34, 8), 7440 runs
  mdc25-tribolium-2d/15418 ~ mdc25-tribolium-2d/00797: offset (-39, -36, 11), 1400 runs
  mdc25-tribolium-2d/15419 ~ mdc25-tribolium-2d/01874: offset (-9, 28, 2), 20160 runs
  mdc25-tribolium-2d/15421 ~ mdc25-tribolium-2d/00071: offset (-28, -11, -13), 3339 runs
  mdc25-tribolium-2d/15422 ~ mdc25-tribolium-2d/00534: offset (-22, 7, 10), 9234 runs
  mdc25-tribolium-2d/15422 ~ mdc25-tribolium-2d/00607: offset (31, 9, 15), 990 runs
  mdc25-tribolium-2d/15422 ~ mdc25-tribolium-2d/01953: offset (42, -57, 1), 735 runs
  mdc25-tribolium-2d/15425 ~ mdc25-tribolium-2d/01372: offset (-1, -25, -3), 24336 runs
  mdc25-tribolium-2d/15428 ~ mdc25-tribolium-2d/00614: offset (36, -40, -7), 2808 runs
  mdc25-tribolium-2d/15429 ~ mdc25-tribolium-2d/00203: offset (36, 40, -4), 3744 runs
  mdc25-tribolium-2d/15429 ~ mdc25-tribolium-2d/00659: offset (-27, 20, -7), 8712 runs
  mdc25-tribolium-2d/15432 ~ mdc25-tribolium-2d/00924: offset (8, -6, 12), 9512 runs
  mdc25-tribolium-2d/15439 ~ mdc25-tribolium-2d/01875: offset (-43, -58, 8), 288 runs
  mdc25-tribolium-2d/15441 ~ mdc25-tribolium-2d/00466: offset (-21, 51, 11), 1820 runs
  mdc25-tribolium-2d/15441 ~ mdc25-tribolium-2d/01863: offset (-9, 49, 5), 6600 runs
  mdc25-tribolium-2d/15443 ~ mdc25-tribolium-2d/00591: offset (17, 9, 8), 14080 runs
  mdc25-tribolium-2d/15445 ~ mdc25-tribolium-2d/00402: offset (20, 55, -4), 3132 runs
  mdc25-tribolium-2d/15447 ~ mdc25-tribolium-2d/00262: offset (-4, -23, 10), 11070 runs
  mdc25-tribolium-2d/15449 ~ mdc25-tribolium-2d/00974: offset (37, -53, 11), 660 runs
  mdc25-tribolium-2d/15451 ~ mdc25-tribolium-2d/00149: offset (2, -11, -5), 27401 runs
  mdc25-tribolium-2d/15451 ~ mdc25-tribolium-2d/01066: offset (30, -11, 12), 4028 runs
  mdc25-tribolium-2d/15453 ~ mdc25-tribolium-2d/00415: offset (15, -25, 1), 19890 runs
  mdc25-tribolium-2d/15456 ~ mdc25-tribolium-2d/01985: offset (-25, 36, 4), 8064 runs
  mdc25-tribolium-2d/15460 ~ mdc25-tribolium-2d/00235: offset (-33, 54, -5), 1760 runs
  mdc25-tribolium-2d/15462 ~ mdc25-tribolium-2d/00796: offset (-38, 28, 8), 3168 runs
  mdc25-tribolium-2d/15462 ~ mdc25-tribolium-2d/01559: offset (-13, 13, -4), 22032 runs
  mdc25-tribolium-2d/15466 ~ mdc25-tribolium-2d/01215: offset (-19, 41, -13), 2070 runs
  mdc25-tribolium-2d/15468 ~ mdc25-tribolium-2d/01153: offset (-21, -52, 9), 2352 runs
  mdc25-tribolium-2d/15468 ~ mdc25-tribolium-2d/01681: offset (6, -14, -5), 23650 runs
  mdc25-tribolium-2d/15472 ~ mdc25-tribolium-2d/00050: offset (12, -61, -4), 1332 runs
  mdc25-tribolium-2d/15473 ~ mdc25-tribolium-2d/01314: offset (1, 16, -14), 4608 runs
  mdc25-tribolium-2d/15474 ~ mdc25-tribolium-2d/01533: offset (-3, -63, -3), 598 runs
  mdc25-tribolium-2d/15479 ~ mdc25-tribolium-2d/01303: offset (-34, -22, -11), 3150 runs
  mdc25-tribolium-2d/15481 ~ mdc25-tribolium-2d/01243: offset (-13, -50, -5), 5544 runs
  mdc25-tribolium-2d/15482 ~ mdc25-tribolium-2d/00513: offset (14, -9, -10), 11550 runs
  mdc25-tribolium-2d/15482 ~ mdc25-tribolium-2d/00555: offset (-38, -34, 2), 4620 runs
  mdc25-tribolium-2d/15483 ~ mdc25-tribolium-2d/01965: offset (13, -38, 4), 11232 runs
  mdc25-tribolium-2d/15485 ~ mdc25-tribolium-2d/01983: offset (-24, 60, -15), 100 runs
  mdc25-tribolium-2d/15487 ~ mdc25-tribolium-2d/01841: offset (-28, -25, -7), 7371 runs
  mdc25-tribolium-2d/15490 ~ mdc25-tribolium-2d/01152: offset (27, -46, 2), 5544 runs
  mdc25-tribolium-2d/15496 ~ mdc25-tribolium-2d/01154: offset (23, -59, -5), 1430 runs
  mdc25-tribolium-2d/15497 ~ mdc25-tribolium-2d/01060: offset (-32, -32, 8), 4352 runs
  mdc25-tribolium-2d/15497 ~ mdc25-tribolium-2d/01424: offset (-6, 15, -11), 10535 runs
  mdc25-tribolium-2d/15498 ~ mdc25-tribolium-2d/01313: offset (31, 20, 7), 7128 runs
  mdc25-tribolium-2d/15498 ~ mdc25-tribolium-2d/01937: offset (-11, -43, 4), 9576 runs
  mdc25-tribolium-2d/15500 ~ mdc25-tribolium-2d/00232: offset (-16, -35, -11), 4785 runs
  mdc25-tribolium-2d/15500 ~ mdc25-tribolium-2d/01109: offset (30, -19, 3), 11115 runs
  mdc25-tribolium-2d/15500 ~ mdc25-tribolium-2d/01326: offset (6, 61, 4), 1548 runs
  mdc25-tribolium-2d/15500 ~ mdc25-tribolium-2d/01868: offset (13, -26, 12), 5472 runs
```
<!-- /overlap-tribolium -->

<!-- overlap-planaria -->
```text
mdc25-planaria-2d: 8 of 250 test patches share voxels with a training-split patch (8 test–training pairs; at least 2 shared 16-voxel runs along x at one offset; 2000 training-split patches, 12,544,000 test runs indexed)
  mdc25-planaria-2d/17745 ~ mdc25-planaria-2d/00583: offset (1, -3, 8), 23424 runs
  mdc25-planaria-2d/17785 ~ mdc25-planaria-2d/01903: offset (-48, -15, 3), 637 runs
  mdc25-planaria-2d/17787 ~ mdc25-planaria-2d/01248: offset (-44, 53, 10), 330 runs
  mdc25-planaria-2d/17793 ~ mdc25-planaria-2d/01071: offset (-5, -50, -5), 6776 runs
  mdc25-planaria-2d/17805 ~ mdc25-planaria-2d/00730: offset (-26, -39, -4), 6900 runs
  mdc25-planaria-2d/17808 ~ mdc25-planaria-2d/00611: offset (42, -36, 7), 1764 runs
  mdc25-planaria-2d/17882 ~ mdc25-planaria-2d/00302: offset (-9, 34, -11), 6000 runs
  mdc25-planaria-2d/17894 ~ mdc25-planaria-2d/00496: offset (29, 35, -3), 7540 runs
```
<!-- /overlap-planaria -->

## Z context against per slice (brick 56)

Pre-registered in PATHWAY.md (bricks 55–56, e8f6e01, with the notes of 2026-12-03 and 2026-12-04). Two decisions, each
taken on its own: **Noise2Void** (Z1, routed Noise2Void with z ± 1, against Z0, today's per-slice default) and
**supervised** (S1, supervised with z ± 1, against S0, supervised per slice). Each must pass three bars on each set:
gain at least +0.30 dB, end slices (z = 0 and z = 15) at least the per-slice arm's − 0.10 dB, z-flicker at most the
per-slice arm's + 0.5 percentage points. Validation comes first; the test split is used once, only for a decision that
passed validation, and must pass on all 250 patches per set and on the ones the overlap audit above doesn't list (owner,
2026-12-04). Three seeds (2026–2028), brick 44 part B's budget (30 × 50 steps, batch 16, 64 px patches) for every arm.
Z0 on Tribolium is part B's runs. Z0r (per slice with Z1's residual U-Net) is a control for the 2 × 2 reading, trained
only on a set whose training slices reach the independent-noise network.

### The guard (before any arm trained)

The reference-based ρ_z over each set's 2,000 training-split patches, background region, at most 0.10 (never the test
patches). Both pass, so Z1 trains on both sets. The blind ρ̂_z, recorded beside it, reads about 0 on these real 64²
patches, unlike the synthetic still volumes of PATHWAY's note of 2026-12-03 (0.100 at 64²). Noise2Void's adoption also
needs it at most 0.10 on both sets: it is. Each block is the verbatim output of
`dora-bio noise-residual --along z --dataset <set>`, and gate 56 re-runs it when the data is present.

<!-- z-guard-tribolium -->
```text
mdc25-tribolium-2d train split, 2000 volumes: correlation of the noise residual (noisy − matched reference) / √reference one slice apart, the largest |value| over the 13 in-plane offsets |dx| + |dy| ≤ 2
region           pixels   rho_z       at  same px
background     46527901   0.001     -1,1   +0.001
interior       13885189   0.010     -1,0   +0.008
edges          24600004   0.002      2,0   +0.002
all           122880000   0.002     -1,0   +0.001
guard (background, pre-registered for brick 56): rho_z 0.001 <= 0.10: passes
blind z check (noisy volumes only): median -0.001 over 2000 volumes (0 too small to judge), threshold 0.10
```
<!-- /z-guard-tribolium -->

<!-- z-guard-planaria -->
```text
mdc25-planaria-2d train split, 2000 volumes: correlation of the noise residual (noisy − matched reference) / √reference one slice apart, the largest |value| over the 13 in-plane offsets |dx| + |dy| ≤ 2
region           pixels   rho_z       at  same px
background     43679256   0.002      0,1   +0.001
interior       19035310   0.003     0,-1   +0.003
edges          24600000   0.003      2,0   +0.002
all           122880000   0.001      0,1   +0.001
guard (background, pre-registered for brick 56): rho_z 0.002 <= 0.10: passes
blind z check (noisy volumes only): median 0.000 over 2000 volumes (0 too small to judge), threshold 0.10
```
<!-- /z-guard-planaria -->

### Routing and the Z0 retrain (before any score was read)

Each per-slice routed run's noise check, read from its training log before any arm was scored: every Tribolium training
slice goes to the structured network and every Planaria slice to the independent-noise network, so Z0r trains on
Planaria only, and Z1's U-Net trains only there. Part B's Tribolium runs are today's default: seed 2027, retrained with
today's default, has part B's content hash. The block is `runs/b56/routing.txt` and `runs/b56/retrain.txt`, written by
`tools/experiments/z_context.sh train`.

<!-- z-routing -->
```text
tribolium s2026 z0 (part B): 🔎 noise check: 32000 of 32000 training images have noise correlated between pixels
planaria s2026 z0: 🔎 noise check: 0 of 32000 training images have noise correlated between pixels
tribolium s2027 z0 (part B): 🔎 noise check: 32000 of 32000 training images have noise correlated between pixels
planaria s2027 z0: 🔎 noise check: 0 of 32000 training images have noise correlated between pixels
tribolium s2028 z0 (part B): 🔎 noise check: 32000 of 32000 training images have noise correlated between pixels
planaria s2028 z0: 🔎 noise check: 0 of 32000 training images have noise correlated between pixels
Z0r trains on: planaria
Z0 retrain (tribolium, seed 2027) equals part B's: content hash  : sha256:2d93614e25f3dc00be5285be45fb3e73336f875048db6d967a525436c5df5058
```
<!-- /z-routing -->

### Validation

Every arm at every seed on the 400 patches that seed's training runs held out (`ExtDatasets.ValidationPlan`, the same
patches for every arm at a seed), each patch denoised as `dora-bio denoise` denoises a 16-slice volume and every slice
scored with CARE's protocol (`dora-bio z-eval --split validation --seed S`). Every run saved one network (the routing
above), so no patch was routed. The block is the verbatim output of
`python3 -I tools/experiments/z_reading.py validation runs/b56/val`; gate 56 recomputes every mean, difference, bar
and verdict from it, and with the runs re-reads it.

<!-- z-validation -->
```text
brick 56 validation: three-seed means (seeds 2026-2028), the patches each seed's training runs held out (400 per seed on tribolium, 400 per seed on planaria), CARE's protocol per slice
set        arm    patches  all (dB)  end (dB) z-flicker (%)   all slices per seed (dB)
tribolium  noisy      400   17.7244   17.7077             -
tribolium  Z0         400   18.4913   18.4694        3.5216   18.3304 18.6452 18.4982
tribolium  Z1         400   18.9031   18.7715        3.6143   18.9139 18.9330 18.8625
tribolium  S0         400   19.6913   19.6374        3.5237   19.7716 19.7979 19.5044
tribolium  S1         400   20.4914   20.1028        3.9677   20.5385 20.5741 20.3618
planaria   noisy      400   16.4772   16.4604             -
planaria   Z0         400   18.4616   18.3937        3.1565   18.4296 18.3998 18.5554
planaria   Z1         400   17.9489   17.8460        3.4327   17.8023 17.9726 18.0717
planaria   Z0R        400   17.8523   17.8020        3.3749   17.8369 17.7797 17.9404
planaria   S0         400   18.3898   18.3248        6.1440   18.3876 18.3104 18.4714
planaria   S1         400   18.5844   18.2561        6.2224   18.6233 18.5022 18.6278
bars (validation): gain >= +0.30 dB, end slices >= -0.10 dB, z-flicker <= +0.5 pp, against the per-slice arm
  noise2void Z1 - Z0  tribolium  gain +0.4119 dB, end +0.3021 dB, z-flicker +0.0927 pp: gain ok, end ok, flicker ok
  noise2void Z1 - Z0  planaria   gain -0.5128 dB, end -0.5477 dB, z-flicker +0.2762 pp: gain FAIL, end FAIL, flicker ok
  supervised S1 - S0  tribolium  gain +0.8002 dB, end +0.4654 dB, z-flicker +0.4440 pp: gain ok, end ok, flicker ok
  supervised S1 - S0  planaria   gain +0.1946 dB, end -0.0687 dB, z-flicker +0.0783 pp: gain FAIL, end ok, flicker ok
2 x 2 reading (reported, never a gate; Z0r stands for Z0 where it trained):
  tribolium  S1 - S0 +0.8002 dB, Z1 - Z0 +0.4119 dB
  planaria   S1 - S0 +0.1946 dB, Z1 - Z0R +0.0965 dB
validation noise2void: fail: its test is not used
validation supervised: fail: its test is not used
```
<!-- /z-validation -->

**Neither decision passes validation, so neither test split was used, and nothing changes.** z context stays opt-in
(`--frames 3 --along z`) for both modes, and `train` on a volume still trains per slice (`info --default-volume`:
`n2v=per-slice supervised=per-slice`).
<!-- z-verdict-noise2void: not-adopted -->
<!-- z-verdict-supervised: not-adopted -->

- **Noise2Void.** On Tribolium, Z1 (the structured network with z ± 1) passes all three bars: +0.41 dB, end slices
  +0.30 dB, z-flicker +0.09 points. On Planaria it loses 0.51 dB (end slices −0.55 dB). There, today's per-slice
  default trains N2V2's U-Net (adopted in brick 52), which multi-frame training refuses, so Z1's U-Net is the residual
  one. Z0r, that same U-Net per slice, is 0.61 dB below Z0, and Z1 is 0.10 dB above Z0r: on its own U-Net, z context
  gains 0.10 dB on Planaria, short of the bar, and the U-Net it has to use costs 0.61.
- **Supervised.** +0.80 dB on Tribolium (all three bars pass) and +0.19 dB on Planaria (the gain fails; end slices
  −0.07 dB and z-flicker +0.08 points pass).
- **The 2 × 2 reading (reported, never a gate).** On Tribolium, S1 − S0 is +0.80 dB and Z1 − Z0 +0.41 dB: neighbouring
  slices carry signal a network can use there, and the blind-spot setup gets about half of the supervised gain. On
  Planaria, S1 − S0 is +0.19 dB and Z1 − Z0r +0.10 dB.
- **z-flicker reads 3.2–6.2% for every arm here, the per-slice arms included** (S0 on Planaria 6.1%), where brick 40's
  time-lapse arms read 0.4% or less, except its vetoed one. On these 64² × 16 patches something other than z context
  dominates the measure (not diagnosed). The bar compares each z arm with its own per-slice arm, so it still reads what
  z context adds: +0.08 to +0.44 points, all within 0.5.
- **Seeds.** Each seed scores its own 400 held-out patches, so seed and patch differences mix: Z0 on Tribolium reads
  18.33–18.65 dB over seeds, wider than part B's seed spread on one fixed test split (sd about 0.09 dB).
- **Supervised per slice scores below Noise2Void per slice on Planaria** (S0 18.39 dB, Z0 18.46 dB). S0 is supervised
  training's default network, the dilated one, and Z0's is N2V2's U-Net. Reported, not read further.
- **What gate 56 checks in place of the test.** The note of 2026-12-04 said gate 56 would check that Z0's Tribolium
  test scores equal part B's. That needs the test split, which only a passing Noise2Void validation would have opened.
  Gate 56 checks the same scoring path on validation instead: `z-eval` and `ext-eval` agree bit for bit on all 6,400 of
  Z0's seed-2026 Tribolium validation slices.
- **Builds.** The 25 networks were trained by the build of 71a4199, copied aside before training. Their records say
  `2.0.0-bio+e8f6e01…`: the SDK stamps the commit checked out at build time, and this build was made during 71a4199's
  full gate run, before that commit existed. Rebuilt from 71a4199 under the same stamp, its two assemblies differ from
  the copy only in five identity fields (the PE timestamp, the module ID, and the debug directory's timestamp, PDB ID
  and PDB checksum); every byte of code, metadata and strings is the same. The guard blocks above came from the same
  copy. Scoring used this brick's build (`z-eval` is new here).
- **Cost.** Training took 63 minutes (25 runs, 2026-12-04 03:33–04:36 UTC), validation scoring 5 minutes (27 runs),
  on the shared 4-vCPU container.

## Systems S1 + S2 (brick 36): where the time goes, and 512-bit kernels

Measured with `dora-bio bench --roofline` (and `dora-bio bench` for whole-model timings) on the 4-vCPU cloud container
(Intel Xeon @ 2.1 GHz with AVX-512, 2 MB L2 per core). This machine is shared and noisy: all-thread figures moved by up
to 60% between runs, and the one-thread mul+add peak by 20% (47–59 GFLOP/s at 256 bits). So one-thread figures and
interleaved comparisons are what the conclusions rest on. These numbers are a measurement record, not a gated block:
another machine gives other numbers.

| Peak, one thread | 256-bit | 512-bit |
|---|---|---|
| Separate multiply and add (what DORA's kernels do) | 47–59 GFLOP/s | 79 GFLOP/s |
| Fused multiply-add (not allowed: it would change every result) | 90 GFLOP/s | 166 GFLOP/s |
| Read bandwidth: L1 / L2 / L3 / DRAM | 71 / 49 / 26 / 11 GB/s | |

| Kernel, one thread | Shape | 256-bit | 512-bit | FLOP per byte |
|---|---|---|---|---|
| Forward (dilated, inference tile) | 24→24, d2 and d8, 172² | 32–33 GFLOP/s | **61 GFLOP/s** | 49–53 |
| Forward (U-Net levels, training patch) | 16→16 @ 64², 32→32 @ 32², 64→64 @ 16² | 34–36 | 48–52 | 34–64 |
| Forward, first and last layer | 1→24, 24→1 | 13–23 | 21–38 | 4 |
| Backward (weight + input gradients) | dilated and U-Net shapes | 17–26 | (input gradients only) | 45–75 |

- **Every kernel is compute-bound.** At 34–75 FLOPs per byte, the main kernels use 1–5% of the bandwidth of the cache
  level their data sits in, and a stack run spends **97% of its time in inference** (per 512² page: decode 5 ms,
  inference 237 ms, encode and write 2 ms). Copying data is not the problem on the denoising path; a channel-blocked
  memory layout or cache tiling would buy nothing here.
- **`Vector<T>` stays 256-bit in .NET 8,** whatever `DOTNET_PreferredVectorBitWidth` says, so an early "512-bit makes no
  difference" test had measured nothing. The new kernels use `Vector512` explicitly (`ConvLayer.Wide.cs`): the forward
  kernel and the input-gradient kernel, whose SIMD lanes are pixels, so a lane does exactly what the scalar reference
  does and the results are **bit-identical** (brick 36's tests force them on and compare 200 shapes with the reference;
  every recorded FMD block still reproduces). The weight-gradient kernel sums across pixels, so its lane width is part of
  its rounding; it stays at 256 bits.
- **Speed-up, interleaved runs (A, B, A, B) in one process, three runs:** dilated 512² denoise **1.38–1.64×**, dilated
  Noise2Void step 1.44–1.62×, U-Net 512² denoise 1.30–1.53×. A 512² frame now denoises in about 0.21–0.30 s (dilated) and
  0.28–0.36 s (U-Net) on this machine. `DORA_WIDE_KERNELS=0` turns the 512-bit kernels off; nothing changes but speed.
- **Unrolling the 9 taps** (offsets precomputed) helped the 256-bit kernel only on the U-Net shapes (31 → 35 GFLOP/s);
  it is kept, since most laptops have no AVX-512 (recent Intel consumer chips dropped it, and Apple silicon has 128-bit
  NEON).
- **What is left, and what it would cost.** The 512-bit forward kernel runs at about 77% of the separate-multiply-add
  peak. The next factor of up to 2 is the fused multiply-add, which rule 4 forbids because it changes the last bit of
  every result and so every recorded reproduction; that would be a deliberate decision to re-record, not an
  optimization. Backward runs at 36–54% of its peak, and all-core scaling on this container is only about 2.5–3× on 4
  vCPUs, which looks like the host rather than the code (the peak microbenchmark scales the same way).

## Fidelity: what scientists measure (brick 32)

PSNR rewards being close on average. A biologist measures specific things: the brightness of a region relative to
another (after subtracting background), and whether a punctum is really there. `dora-bio fidelity` measures both against
the high-SNR reference (`Fidelity.cs`; reproduce: `tools/experiments/fidelity.sh`).

- **Slope** (1.00 is perfect): k in output ∝ reference^k over the foreground tiles (16 px, reference mean ≥ 0.1), with
  both images background-subtracted and scaled by their own percentiles. Below 1, the output compresses contrast: bright
  regions are dimmed relative to dim ones, so a measured ratio between two cells comes out too small.
- **Ratio error** (0% is perfect): the typical error of one tile's intensity once the overall gain is taken out.
- **Spots found / real** (100% is perfect): blobs of 2–4 px detected in both images by the same detector and threshold
  (set on the reference), paired within 2 px. "Found" is the share of the reference's spots the output keeps; "real" is
  the share of the output's spots that the reference has.

| Slope / ratio error / spots found / spots real | |
|---|---|
| **FMD test_mix, raw (48 images)** | |
| Noisy input <!-- row: fidelity-fmd-bundled noisy --> | 0.83 / 7.5% / 65.4% / 14.3% |
| Bundled synthetic model <!-- row: fidelity-fmd-bundled --> | 0.86 / 5.6% / 51.0% / 44.2% |
| Supervised, dilated (P3) <!-- row: fidelity-fmd-sup-dilated --> | 0.97 / 4.5% / 51.2% / 65.7% |
| Supervised, U-Net (P4) <!-- row: fidelity-fmd-sup-unet --> | 1.02 / 3.9% / 58.3% / 71.5% |
| Supervised, all-level U-Net (Q1) <!-- row: fidelity-fmd-sup-unet-levels --> | 1.00 / 3.9% / 59.4% / 63.5% |
| Noise2Void, dilated (P3) <!-- row: fidelity-fmd-n2v-dilated --> | 0.88 / 5.7% / 64.8% / 27.4% |
| Noise2Void, U-Net (P4) <!-- row: fidelity-fmd-n2v-unet --> | 0.86 / 6.1% / 64.0% / 23.3% |
| **DeepBacs MreB (5 images)** | |
| Noisy input <!-- row: fidelity-deepbacs-mreb-dora-n2v noisy --> | 1.00 / 7.1% / 55.2% / 7.1% |
| DORA Noise2Void <!-- row: fidelity-deepbacs-mreb-dora-n2v --> | 0.75 / 8.9% / 45.6% / 34.2% |
| CAREamics Noise2Void <!-- row: fidelity-deepbacs-mreb-careamics-n2v --> | 0.86 / 7.4% / 43.8% / 56.2% |
| DORA supervised <!-- row: fidelity-deepbacs-mreb-dora-sup --> | 0.94 / 6.7% / 38.5% / 67.2% |
| CAREamics CARE <!-- row: fidelity-deepbacs-mreb-careamics-care --> | 1.03 / 7.4% / 41.4% / 66.2% |
| **DeepBacs nucleoid (2 images)** | |
| Noisy input <!-- row: fidelity-deepbacs-nucleoid-dora-n2v noisy --> | 1.00 / 3.0% / 21.2% / 14.2% |
| DORA Noise2Void <!-- row: fidelity-deepbacs-nucleoid-dora-n2v --> | 0.93 / 3.6% / 34.5% / 11.5% |
| CAREamics Noise2Void <!-- row: fidelity-deepbacs-nucleoid-careamics-n2v --> | 0.97 / 3.1% / 22.2% / 12.8% |
| DORA supervised <!-- row: fidelity-deepbacs-nucleoid-dora-sup --> | 0.98 / 2.8% / 21.2% / 11.9% |
| CAREamics CARE <!-- row: fidelity-deepbacs-nucleoid-careamics-care --> | 0.99 / 3.0% / 17.8% / 14.9% |
| **CARE 2D (2 images)** | |
| Noisy input <!-- row: fidelity-zerocost-care2d-dora-n2v noisy --> | 0.75 / 31.0% / 4.2% / 35.3% |
| DORA Noise2Void <!-- row: fidelity-zerocost-care2d-dora-n2v --> | 0.75 / 31.1% / 4.3% / 35.0% |
| CAREamics Noise2Void <!-- row: fidelity-zerocost-care2d-careamics-n2v --> | 0.80 / 33.0% / 5.5% / 31.9% |
| DORA supervised <!-- row: fidelity-zerocost-care2d-dora-sup --> | 0.67 / 22.8% / 6.4% / 41.4% |
| CAREamics CARE <!-- row: fidelity-zerocost-care2d-careamics-care --> | 0.95 / 22.3% / 1.5% / 46.0% |

- **DORA's supervised U-Net keeps measurements honest on FMD.** On FMD's raw frames: slope 1.02, the lowest ratio error
  (3.9%), and 72% of its spots are real (the noisy input: 14%). On MreB it compresses contrast slightly (0.94) where CARE
  slightly exaggerates it (1.03), with a lower ratio error than CARE (6.7% against 7.4%).
- **DORA's Noise2Void distorts intensities.** On MreB its slope is 0.75 and its ratio error (8.9%) is *worse than the
  untouched image's* (7.1%), so a ratio measured on its output is less accurate than one measured on the raw frame.
  CAREamics' Noise2Void distorts less (0.86, 7.4%), and far more of its spots are real (56% against 34%). On FMD
  both of DORA's Noise2Void networks compress contrast (0.86–0.88) and leave most noise peaks in place (23–27% of spots
  real). This is a second target for Q12, next to the 1 dB PSNR gap: a better self-supervised model has to keep the
  slope near 1, not just raise the PSNR.
- **What these numbers can't show.**
  - The high-SNR references are not noise-free, so even a perfect denoiser would show some ratio error, and some of the
    reference's "spots" are noise peaks, which keeps "found" well below 100% for every method.
  - A noisy output has many peaks (on MreB about 13 per real spot), so some pair with reference spots by chance; its
    "found" is inflated.
  - Nucleoids are not punctate, so the spot columns say little there.
  - On CARE 2D even the untouched image is far from its reference (slope 0.75, ratio error 31%), so the pairs differ by
    more than noise (acquisition or registration). A supervised model learns that difference; CARE learns it with less
    distortion (0.95) than DORA (0.67).

## What these results do and don't show

- **Mostly one seed per configuration.** Q13 ran the all-level U-Net recipe with three seeds: its raw score spread
  over 0.29 dB (34.26–34.55). Treat single-run differences under about 0.3 dB as run-to-run variation, not effects.
- **Short CPU training of a small network.** These are not attempts at the FMD state of the art. Published FMD
  baselines use larger networks trained much longer on GPUs. The comparisons here are *within* DORA: same network,
  same budget, one thing changed at a time.
- **8-bit data.** FMD was quantized before release; real 16-bit camera data may behave differently.
- **A fixed step budget, and some runs were still improving.** Two runs stopped early on a validation plateau;
  the four with v1 augmentation or graded noise ran to the 30-epoch cap with their best epoch at 27 or 28. Those
  four might gain from longer training, so their comparisons here are at equal cost, not at convergence.
- **Progressive targets on real data:** no run reached "mastery" (holding the final 8 dB target). The supervised
  runs got as far as the 6 or 8 dB target; Noise2Void stalled at 4 or 6 dB. (The targets use validation patches on
  the normalized scale, so their dB values aren't comparable with the test tables.)
- **Weights trained on FMD are not published** (CC BY-SA terms for derived models are a separate decision). The
  bundled model stays the synthetic one.

## Reproducibility checks (gates 13, 15, 21, 25, 27, 29, 31, 32, 33, 35, 37, 38, 40 and 43)

The blocks marked `fmd-noise` above and the blocks below are verbatim program output. `bricks.sh` gate 13 re-runs
the first two whenever the data is present and requires an exact match. The block below is
`dora-bio fmd-eval --weights godot/models/dora_bio_weights.bin --root data/fmd --levels raw` for the bundled
synthetic model:

<!-- fmd-eval-synthetic -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   32.70 / 0.846
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   31.98 / 0.815
WideField   12   25.23 / 0.374   26.53 / 0.466   31.45 / 0.775
all         48   27.22 / 0.543   30.22 / 0.752   32.15 / 0.818
```
<!-- /fmd-eval-synthetic -->

Gate 15 checks the bar on the last two blocks, and re-runs all three when the P3 weights are present (they come
from `tools/experiments/p3_struct.sh` and stay in the gitignored `runs/p3/`). Plain Noise2Void,
`fmd-eval --weights runs/p3/n2v_plain.bin`:

<!-- p3-n2v-plain -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   33.77 / 0.881
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   31.85 / 0.800
WideField   12   25.23 / 0.374   26.53 / 0.466   27.97 / 0.563
all         48   27.22 / 0.543   30.22 / 0.752   31.68 / 0.774
```
<!-- /p3-n2v-plain -->

Design 1, one network with structured blind spots on the flagged images, `fmd-eval --weights runs/p3/n2v_struct.bin`:

<!-- p3-n2v-shared -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   32.62 / 0.855
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   31.75 / 0.812
WideField   12   25.23 / 0.374   26.53 / 0.466   31.38 / 0.792
all         48   27.22 / 0.543   30.22 / 0.752   32.02 / 0.825
```
<!-- /p3-n2v-shared -->

Design 2, two networks routed by the noise check,
`fmd-eval --weights runs/p3/n2v_indep.bin --weights-correlated runs/p3/n2v_corr.bin`:

<!-- p3-n2v-routed -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   34.09 / 0.886
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   32.46 / 0.819
WideField   12   25.23 / 0.374   26.53 / 0.466   31.76 / 0.807
all         48   27.22 / 0.543   30.22 / 0.752   32.97 / 0.844
routed by the noise check: 12 of 48 images to the correlated-noise model
```
<!-- /p3-n2v-routed -->

Gate 21 applies the P4 rule to the four blocks below (and the slowdown marker above), checks that `NetConfig.Default`
follows it, and re-runs the blocks when the weights are present (`runs/p3/` for the dilated network, `runs/p4/` for
the U-Net, from `tools/experiments/p4_arch.sh`).

<!-- p4-dncnn-sup -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   34.38 / 0.898
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   33.52 / 0.878
WideField   12   25.23 / 0.374   26.53 / 0.466   33.02 / 0.852
all         48   27.22 / 0.543   30.22 / 0.752   33.75 / 0.880
```
<!-- /p4-dncnn-sup -->

<!-- p4-unet-sup -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   35.55 / 0.927
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   33.87 / 0.893
WideField   12   25.23 / 0.374   26.53 / 0.466   34.51 / 0.893
all         48   27.22 / 0.543   30.22 / 0.752   34.73 / 0.907
```
<!-- /p4-unet-sup -->

<!-- p4-dncnn-n2v -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   33.77 / 0.881
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   31.85 / 0.800
WideField   12   25.23 / 0.374   26.53 / 0.466   27.97 / 0.563
all         48   27.22 / 0.543   30.22 / 0.752   31.68 / 0.774
```
<!-- /p4-dncnn-n2v -->

<!-- p4-unet-n2v -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   32.99 / 0.859
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   31.40 / 0.767
WideField   12   25.23 / 0.374   26.53 / 0.466   27.98 / 0.571
all         48   27.22 / 0.543   30.22 / 0.752   31.21 / 0.756
```
<!-- /p4-unet-n2v -->

Gate 25 applies Q1's pre-registered rule to the blocks below (and the baseline's raw row in `p4-unet-sup`), checks that
the verdict recorded above matches it, and re-runs the blocks when the weights are present (`runs/p4/unet_sup.bin`,
`runs/q1/`, from `tools/experiments/q1_supervised.sh`). Baseline at the lower levels:

<!-- q1-baseline -->
```text
test_mix level avg2: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   32.11 / 0.805   34.43 / 0.919   35.95 / 0.913
TwoPhoton   16   28.95 / 0.627   32.22 / 0.868   33.73 / 0.902
WideField   12   28.19 / 0.540   29.46 / 0.631   35.25 / 0.910
all         48   30.08 / 0.680   32.45 / 0.830   35.04 / 0.909
test_mix level avg4: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   34.86 / 0.882   36.66 / 0.947   35.68 / 0.904
TwoPhoton   16   31.58 / 0.764   34.46 / 0.917   34.59 / 0.905
WideField   12   31.23 / 0.702   32.45 / 0.773   36.20 / 0.918
all         48   32.86 / 0.798   34.88 / 0.894   35.44 / 0.908
test_mix level avg8: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   37.97 / 0.937   39.28 / 0.967   35.41 / 0.900
TwoPhoton   16   34.53 / 0.871   36.06 / 0.938   34.00 / 0.876
WideField   12   34.79 / 0.833   36.01 / 0.878   36.98 / 0.922
all         48   36.03 / 0.889   37.39 / 0.935   35.33 / 0.898
test_mix level avg16: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   41.08 / 0.970   41.66 / 0.979   34.64 / 0.890
TwoPhoton   16   38.70 / 0.941   39.70 / 0.962   34.20 / 0.867
WideField   12   38.74 / 0.923   39.91 / 0.944   37.77 / 0.924
all         48   39.70 / 0.949   40.57 / 0.964   35.28 / 0.891
```
<!-- /q1-baseline -->

Candidate (all levels, 60 epochs):

<!-- q1-candidate -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   35.31 / 0.924
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   33.73 / 0.886
WideField   12   25.23 / 0.374   26.53 / 0.466   33.21 / 0.861
all         48   27.22 / 0.543   30.22 / 0.752   34.26 / 0.895
test_mix level avg2: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   32.11 / 0.805   34.43 / 0.919   37.00 / 0.945
TwoPhoton   16   28.95 / 0.627   32.22 / 0.868   33.44 / 0.898
WideField   12   28.19 / 0.540   29.46 / 0.631   34.36 / 0.890
all         48   30.08 / 0.680   32.45 / 0.830   35.16 / 0.916
test_mix level avg4: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   34.86 / 0.882   36.66 / 0.947   38.59 / 0.958
TwoPhoton   16   31.58 / 0.764   34.46 / 0.917   35.67 / 0.932
WideField   12   31.23 / 0.702   32.45 / 0.773   36.19 / 0.918
all         48   32.86 / 0.798   34.88 / 0.894   37.02 / 0.939
test_mix level avg8: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   37.97 / 0.937   39.28 / 0.967   40.14 / 0.969
TwoPhoton   16   34.53 / 0.871   36.06 / 0.938   36.24 / 0.941
WideField   12   34.79 / 0.833   36.01 / 0.878   38.06 / 0.940
all         48   36.03 / 0.889   37.39 / 0.935   38.32 / 0.952
test_mix level avg16: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   41.08 / 0.970   41.66 / 0.979   40.97 / 0.975
TwoPhoton   16   38.70 / 0.941   39.70 / 0.962   39.04 / 0.957
WideField   12   38.74 / 0.923   39.91 / 0.944   40.27 / 0.957
all         48   39.70 / 0.949   40.57 / 0.964   40.15 / 0.965
```
<!-- /q1-candidate -->

Ablation (all levels, 30 epochs):

<!-- q1-ablation -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   35.15 / 0.918
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   33.58 / 0.879
WideField   12   25.23 / 0.374   26.53 / 0.466   32.78 / 0.841
all         48   27.22 / 0.543   30.22 / 0.752   34.03 / 0.886
test_mix level avg2: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   32.11 / 0.805   34.43 / 0.919   36.76 / 0.938
TwoPhoton   16   28.95 / 0.627   32.22 / 0.868   33.43 / 0.894
WideField   12   28.19 / 0.540   29.46 / 0.631   34.36 / 0.884
all         48   30.08 / 0.680   32.45 / 0.830   35.05 / 0.910
test_mix level avg4: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   34.86 / 0.882   36.66 / 0.947   38.34 / 0.952
TwoPhoton   16   31.58 / 0.764   34.46 / 0.917   35.44 / 0.922
WideField   12   31.23 / 0.702   32.45 / 0.773   36.21 / 0.915
all         48   32.86 / 0.798   34.88 / 0.894   36.84 / 0.933
test_mix level avg8: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   37.97 / 0.937   39.28 / 0.967   39.85 / 0.964
TwoPhoton   16   34.53 / 0.871   36.06 / 0.938   36.14 / 0.930
WideField   12   34.79 / 0.833   36.01 / 0.878   38.50 / 0.938
all         48   36.03 / 0.889   37.39 / 0.935   38.28 / 0.946
test_mix level avg16: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   41.08 / 0.970   41.66 / 0.979   40.70 / 0.971
TwoPhoton   16   38.70 / 0.941   39.70 / 0.962   38.89 / 0.951
WideField   12   38.74 / 0.923   39.91 / 0.944   40.93 / 0.956
all         48   39.70 / 0.949   40.57 / 0.964   40.15 / 0.961
```
<!-- /q1-ablation -->

Gate 27 applies Q10's rule to the routed block below (A's raw score from `p4-unet-sup`, B's lower levels from
`q1-candidate`), checks the recorded verdict, and re-runs both blocks when the weights are present. Threshold choice on
the validation FOVs, `fmd-route --weights runs/p4/unet_sup.bin --weights-clean runs/q1/unet_levels60.bin`:

<!-- q10-validation -->
```text
validation FOVs held out by seed 2026: 46 FOVs × 5 levels = 230 images
level    n  sigma median   PSNR A  PSNR B  routed  to B
raw     46       0.03951    35.31   34.97   34.97    46
avg2    46       0.03072    35.93   36.30   36.30    46
avg4    46       0.02342    36.05   37.63   37.63    46
avg8    46       0.01827    36.14   39.02   39.02    46
avg16   46       0.01430    36.27   40.86   40.86    46
all    230                  35.94   37.76   37.76   230
chosen noise threshold: 0.07627
```
<!-- /q10-validation -->

Routed on test_mix with that threshold:

<!-- q10-routed -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   35.31 / 0.924
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   33.79 / 0.889
WideField   12   25.23 / 0.374   26.53 / 0.466   33.21 / 0.861
all         48   27.22 / 0.543   30.22 / 0.752   34.28 / 0.896
routed by noise level (σ ≤ 0.07627): 40 of 48 images to the clean-input model
test_mix level avg2: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   32.11 / 0.805   34.43 / 0.919   37.00 / 0.945
TwoPhoton   16   28.95 / 0.627   32.22 / 0.868   33.66 / 0.902
WideField   12   28.19 / 0.540   29.46 / 0.631   34.36 / 0.890
all         48   30.08 / 0.680   32.45 / 0.830   35.23 / 0.917
routed by noise level (σ ≤ 0.07627): 41 of 48 images to the clean-input model
test_mix level avg4: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   34.86 / 0.882   36.66 / 0.947   38.59 / 0.958
TwoPhoton   16   31.58 / 0.764   34.46 / 0.917   35.67 / 0.932
WideField   12   31.23 / 0.702   32.45 / 0.773   36.19 / 0.918
all         48   32.86 / 0.798   34.88 / 0.894   37.02 / 0.939
routed by noise level (σ ≤ 0.07627): 48 of 48 images to the clean-input model
test_mix level avg8: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   37.97 / 0.937   39.28 / 0.967   40.14 / 0.969
TwoPhoton   16   34.53 / 0.871   36.06 / 0.938   36.24 / 0.941
WideField   12   34.79 / 0.833   36.01 / 0.878   38.06 / 0.940
all         48   36.03 / 0.889   37.39 / 0.935   38.32 / 0.952
routed by noise level (σ ≤ 0.07627): 48 of 48 images to the clean-input model
test_mix level avg16: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   41.08 / 0.970   41.66 / 0.979   40.97 / 0.975
TwoPhoton   16   38.70 / 0.941   39.70 / 0.962   39.04 / 0.957
WideField   12   38.74 / 0.923   39.91 / 0.944   40.27 / 0.957
all         48   39.70 / 0.949   40.57 / 0.964   40.15 / 0.965
routed by noise level (σ ≤ 0.07627): 48 of 48 images to the clean-input model
```
<!-- /q10-routed -->

Quality pass Q13 (gate 29 checks the verdict from these blocks and Q1's, and re-runs all five when `runs/q13/` is
present). Each is `fmd-eval --weights runs/q13/<name>.bin --root data/fmd --levels raw,avg2,avg4,avg8,avg16`; the
seed-2026 plain run is Q1's `q1-candidate` above. The validation table in the Q13 section comes from the same command
with `--validation-seed 2026 --sigma-scale 1|2|0.5` (`runs/q13/mechanism_x*.txt`; not part of the bar, so not re-run).

Conditioned, seed 2026:

<!-- q13-cond-2026 -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   34.92 / 0.919
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   33.69 / 0.889
WideField   12   25.23 / 0.374   26.53 / 0.466   32.55 / 0.834
all         48   27.22 / 0.543   30.22 / 0.752   33.92 / 0.888
test_mix level avg2: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   32.11 / 0.805   34.43 / 0.919   36.72 / 0.942
TwoPhoton   16   28.95 / 0.627   32.22 / 0.868   33.49 / 0.895
WideField   12   28.19 / 0.540   29.46 / 0.631   34.25 / 0.883
all         48   30.08 / 0.680   32.45 / 0.830   35.03 / 0.912
test_mix level avg4: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   34.86 / 0.882   36.66 / 0.947   38.30 / 0.953
TwoPhoton   16   31.58 / 0.764   34.46 / 0.917   35.52 / 0.928
WideField   12   31.23 / 0.702   32.45 / 0.773   36.10 / 0.914
all         48   32.86 / 0.798   34.88 / 0.894   36.82 / 0.935
test_mix level avg8: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   37.97 / 0.937   39.28 / 0.967   40.02 / 0.964
TwoPhoton   16   34.53 / 0.871   36.06 / 0.938   36.24 / 0.938
WideField   12   34.79 / 0.833   36.01 / 0.878   38.07 / 0.938
all         48   36.03 / 0.889   37.39 / 0.935   38.27 / 0.949
test_mix level avg16: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   41.08 / 0.970   41.66 / 0.979   41.19 / 0.970
TwoPhoton   16   38.70 / 0.941   39.70 / 0.962   39.01 / 0.954
WideField   12   38.74 / 0.923   39.91 / 0.944   40.31 / 0.957
all         48   39.70 / 0.949   40.57 / 0.964   40.24 / 0.961
```
<!-- /q13-cond-2026 -->

Conditioned, seed 2027:

<!-- q13-cond-2027 -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   35.37 / 0.925
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   33.88 / 0.890
WideField   12   25.23 / 0.374   26.53 / 0.466   33.64 / 0.872
all         48   27.22 / 0.543   30.22 / 0.752   34.44 / 0.900
test_mix level avg2: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   32.11 / 0.805   34.43 / 0.919   37.01 / 0.945
TwoPhoton   16   28.95 / 0.627   32.22 / 0.868   33.56 / 0.898
WideField   12   28.19 / 0.540   29.46 / 0.631   34.73 / 0.899
all         48   30.08 / 0.680   32.45 / 0.830   35.29 / 0.918
test_mix level avg4: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   34.86 / 0.882   36.66 / 0.947   38.59 / 0.957
TwoPhoton   16   31.58 / 0.764   34.46 / 0.917   35.60 / 0.930
WideField   12   31.23 / 0.702   32.45 / 0.773   36.38 / 0.921
all         48   32.86 / 0.798   34.88 / 0.894   37.04 / 0.939
test_mix level avg8: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   37.97 / 0.937   39.28 / 0.967   40.26 / 0.968
TwoPhoton   16   34.53 / 0.871   36.06 / 0.938   36.30 / 0.940
WideField   12   34.79 / 0.833   36.01 / 0.878   37.84 / 0.941
all         48   36.03 / 0.889   37.39 / 0.935   38.34 / 0.952
test_mix level avg16: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   41.08 / 0.970   41.66 / 0.979   41.51 / 0.975
TwoPhoton   16   38.70 / 0.941   39.70 / 0.962   39.00 / 0.955
WideField   12   38.74 / 0.923   39.91 / 0.944   39.83 / 0.958
all         48   39.70 / 0.949   40.57 / 0.964   40.25 / 0.964
```
<!-- /q13-cond-2027 -->

Conditioned, seed 2028:

<!-- q13-cond-2028 -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   35.28 / 0.926
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   33.85 / 0.890
WideField   12   25.23 / 0.374   26.53 / 0.466   33.50 / 0.872
all         48   27.22 / 0.543   30.22 / 0.752   34.36 / 0.900
test_mix level avg2: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   32.11 / 0.805   34.43 / 0.919   37.05 / 0.946
TwoPhoton   16   28.95 / 0.627   32.22 / 0.868   33.51 / 0.895
WideField   12   28.19 / 0.540   29.46 / 0.631   34.50 / 0.898
all         48   30.08 / 0.680   32.45 / 0.830   35.23 / 0.917
test_mix level avg4: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   34.86 / 0.882   36.66 / 0.947   38.67 / 0.959
TwoPhoton   16   31.58 / 0.764   34.46 / 0.917   35.58 / 0.929
WideField   12   31.23 / 0.702   32.45 / 0.773   36.23 / 0.921
all         48   32.86 / 0.798   34.88 / 0.894   37.03 / 0.940
test_mix level avg8: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   37.97 / 0.937   39.28 / 0.967   40.53 / 0.972
TwoPhoton   16   34.53 / 0.871   36.06 / 0.938   36.35 / 0.941
WideField   12   34.79 / 0.833   36.01 / 0.878   37.22 / 0.941
all         48   36.03 / 0.889   37.39 / 0.935   38.31 / 0.954
test_mix level avg16: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   41.08 / 0.970   41.66 / 0.979   41.92 / 0.979
TwoPhoton   16   38.70 / 0.941   39.70 / 0.962   39.43 / 0.961
WideField   12   38.74 / 0.923   39.91 / 0.944   39.02 / 0.958
all         48   39.70 / 0.949   40.57 / 0.964   40.36 / 0.968
```
<!-- /q13-cond-2028 -->

Plain, seed 2027:

<!-- q13-plain-2027 -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   35.58 / 0.927
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   33.83 / 0.889
WideField   12   25.23 / 0.374   26.53 / 0.466   33.77 / 0.877
all         48   27.22 / 0.543   30.22 / 0.752   34.55 / 0.902
test_mix level avg2: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   32.11 / 0.805   34.43 / 0.919   37.24 / 0.947
TwoPhoton   16   28.95 / 0.627   32.22 / 0.868   33.69 / 0.902
WideField   12   28.19 / 0.540   29.46 / 0.631   34.77 / 0.900
all         48   30.08 / 0.680   32.45 / 0.830   35.44 / 0.920
test_mix level avg4: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   34.86 / 0.882   36.66 / 0.947   38.80 / 0.960
TwoPhoton   16   31.58 / 0.764   34.46 / 0.917   35.64 / 0.933
WideField   12   31.23 / 0.702   32.45 / 0.773   36.37 / 0.920
all         48   32.86 / 0.798   34.88 / 0.894   37.14 / 0.941
test_mix level avg8: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   37.97 / 0.937   39.28 / 0.967   40.43 / 0.971
TwoPhoton   16   34.53 / 0.871   36.06 / 0.938   36.52 / 0.944
WideField   12   34.79 / 0.833   36.01 / 0.878   37.99 / 0.938
all         48   36.03 / 0.889   37.39 / 0.935   38.51 / 0.954
test_mix level avg16: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   41.08 / 0.970   41.66 / 0.979   41.51 / 0.978
TwoPhoton   16   38.70 / 0.941   39.70 / 0.962   39.46 / 0.960
WideField   12   38.74 / 0.923   39.91 / 0.944   40.22 / 0.956
all         48   39.70 / 0.949   40.57 / 0.964   40.51 / 0.966
```
<!-- /q13-plain-2027 -->

Plain, seed 2028:

<!-- q13-plain-2028 -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   35.55 / 0.926
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   33.88 / 0.888
WideField   12   25.23 / 0.374   26.53 / 0.466   33.51 / 0.878
all         48   27.22 / 0.543   30.22 / 0.752   34.48 / 0.902
test_mix level avg2: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   32.11 / 0.805   34.43 / 0.919   37.23 / 0.948
TwoPhoton   16   28.95 / 0.627   32.22 / 0.868   33.57 / 0.900
WideField   12   28.19 / 0.540   29.46 / 0.631   34.55 / 0.902
all         48   30.08 / 0.680   32.45 / 0.830   35.34 / 0.920
test_mix level avg4: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   34.86 / 0.882   36.66 / 0.947   38.84 / 0.961
TwoPhoton   16   31.58 / 0.764   34.46 / 0.917   35.67 / 0.933
WideField   12   31.23 / 0.702   32.45 / 0.773   36.25 / 0.922
all         48   32.86 / 0.798   34.88 / 0.894   37.14 / 0.942
test_mix level avg8: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   37.97 / 0.937   39.28 / 0.967   40.49 / 0.972
TwoPhoton   16   34.53 / 0.871   36.06 / 0.938   36.44 / 0.943
WideField   12   34.79 / 0.833   36.01 / 0.878   37.43 / 0.940
all         48   36.03 / 0.889   37.39 / 0.935   38.38 / 0.954
test_mix level avg16: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   41.08 / 0.970   41.66 / 0.979   41.61 / 0.979
TwoPhoton   16   38.70 / 0.941   39.70 / 0.962   39.50 / 0.961
WideField   12   38.74 / 0.923   39.91 / 0.944   39.47 / 0.956
all         48   39.70 / 0.949   40.57 / 0.964   40.37 / 0.967
```
<!-- /q13-plain-2028 -->

Quality pass Q18 (gate 31 checks the verdict from these blocks and re-runs all twelve when `data/ext` and `runs/q18/`
are present). DORA's are `ext-eval --dataset <set> --weights runs/q18/dora_<n2v|sup>_<set>.bin`. CAREamics' are
`ext-eval --dataset <set> --predictions runs/q18/careamics_<n2v|care>/<set> --label …`, which re-scores its saved outputs
(re-training CAREamics needs the virtualenv). The out-of-the-box rows come from the same command (`runs/q18/eval_*`).

DORA Noise2Void, deepbacs-mreb:

<!-- q18-dora-n2v-mreb -->
```text
deepbacs-mreb test, 5 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: Noise2Void on deepbacs-mreb training split, noisy images only: DORA Noise2Void, default recipe; best epoch 28; val loss 0.007466
image        noisy           bilateral       method         
m31.tif       21.19 / 0.328   21.30 / 0.346   25.39 / 0.682
m32.tif       20.48 / 0.282   20.72 / 0.319   24.59 / 0.654
m33.tif       22.40 / 0.423   22.41 / 0.424   26.62 / 0.733
m34.tif       21.81 / 0.359   21.84 / 0.365   25.90 / 0.698
m35.tif       22.48 / 0.449   22.48 / 0.449   26.65 / 0.719
mean          21.67 / 0.368   21.75 / 0.381   25.83 / 0.697
```
<!-- /q18-dora-n2v-mreb -->

CAREamics Noise2Void, deepbacs-mreb:

<!-- q18-careamics-n2v-mreb -->
```text
deepbacs-mreb test, 5 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: CAREamics 0.3.5 Noise2Void, default 2D config, 30 x 50 steps x batch 16, CPU
image        noisy           bilateral       method         
m31.tif       21.19 / 0.328   21.30 / 0.346   26.59 / 0.813
m32.tif       20.48 / 0.282   20.72 / 0.319   25.75 / 0.791
m33.tif       22.40 / 0.423   22.41 / 0.424   27.75 / 0.827
m34.tif       21.81 / 0.359   21.84 / 0.365   27.04 / 0.818
m35.tif       22.48 / 0.449   22.48 / 0.449   27.91 / 0.821
mean          21.67 / 0.368   21.75 / 0.381   27.01 / 0.814
```
<!-- /q18-careamics-n2v-mreb -->

DORA supervised, deepbacs-mreb:

<!-- q18-dora-sup-mreb -->
```text
deepbacs-mreb test, 5 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: Supervised on deepbacs-mreb training pairs: DORA supervised U-Net; best epoch 31; val loss 0.002245; val PSNR 26.49 dB (+6.43 dB over noisy)
image        noisy           bilateral       method         
m31.tif       21.19 / 0.328   21.30 / 0.346   26.92 / 0.824
m32.tif       20.48 / 0.282   20.72 / 0.319   26.12 / 0.812
m33.tif       22.40 / 0.423   22.41 / 0.424   28.04 / 0.841
m34.tif       21.81 / 0.359   21.84 / 0.365   27.41 / 0.831
m35.tif       22.48 / 0.449   22.48 / 0.449   28.34 / 0.828
mean          21.67 / 0.368   21.75 / 0.381   27.37 / 0.827
```
<!-- /q18-dora-sup-mreb -->

CAREamics CARE, deepbacs-mreb:

<!-- q18-careamics-care-mreb -->
```text
deepbacs-mreb test, 5 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: CAREamics 0.3.5 CARE, default 2D config, 60 x 50 steps x batch 16, CPU
image        noisy           bilateral       method         
m31.tif       21.19 / 0.328   21.30 / 0.346   26.88 / 0.809
m32.tif       20.48 / 0.282   20.72 / 0.319   26.18 / 0.801
m33.tif       22.40 / 0.423   22.41 / 0.424   28.08 / 0.837
m34.tif       21.81 / 0.359   21.84 / 0.365   27.36 / 0.817
m35.tif       22.48 / 0.449   22.48 / 0.449   28.24 / 0.824
mean          21.67 / 0.368   21.75 / 0.381   27.35 / 0.818
```
<!-- /q18-careamics-care-mreb -->

DORA Noise2Void, deepbacs-nucleoid:

<!-- q18-dora-n2v-nucleoid -->
```text
deepbacs-nucleoid test, 2 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: Noise2Void on deepbacs-nucleoid training split, noisy images only: DORA Noise2Void, default recipe; best epoch 21; val loss 0.001445
image        noisy           bilateral       method         
m29.tif       26.76 / 0.762   26.95 / 0.782   33.15 / 0.955
m30.tif       28.01 / 0.854   28.11 / 0.865   34.26 / 0.968
mean          27.39 / 0.808   27.53 / 0.823   33.71 / 0.961
```
<!-- /q18-dora-n2v-nucleoid -->

CAREamics Noise2Void, deepbacs-nucleoid:

<!-- q18-careamics-n2v-nucleoid -->
```text
deepbacs-nucleoid test, 2 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: CAREamics 0.3.5 Noise2Void, default 2D config, 30 x 50 steps x batch 16, CPU
image        noisy           bilateral       method         
m29.tif       26.76 / 0.762   26.95 / 0.782   34.14 / 0.976
m30.tif       28.01 / 0.854   28.11 / 0.865   35.25 / 0.982
mean          27.39 / 0.808   27.53 / 0.823   34.70 / 0.979
```
<!-- /q18-careamics-n2v-nucleoid -->

DORA supervised, deepbacs-nucleoid:

<!-- q18-dora-sup-nucleoid -->
```text
deepbacs-nucleoid test, 2 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: Supervised on deepbacs-nucleoid training pairs: DORA supervised U-Net; best epoch 22; val loss 0.0003181; val PSNR 34.97 dB (+7.18 dB over noisy)
image        noisy           bilateral       method         
m29.tif       26.76 / 0.762   26.95 / 0.782   34.88 / 0.979
m30.tif       28.01 / 0.854   28.11 / 0.865   36.03 / 0.985
mean          27.39 / 0.808   27.53 / 0.823   35.45 / 0.982
```
<!-- /q18-dora-sup-nucleoid -->

CAREamics CARE, deepbacs-nucleoid:

<!-- q18-careamics-care-nucleoid -->
```text
deepbacs-nucleoid test, 2 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: CAREamics 0.3.5 CARE, default 2D config, 60 x 50 steps x batch 16, CPU
image        noisy           bilateral       method         
m29.tif       26.76 / 0.762   26.95 / 0.782   34.76 / 0.977
m30.tif       28.01 / 0.854   28.11 / 0.865   35.84 / 0.985
mean          27.39 / 0.808   27.53 / 0.823   35.30 / 0.981
```
<!-- /q18-careamics-care-nucleoid -->

DORA Noise2Void, zerocost-care2d:

<!-- q18-dora-n2v-care2d -->
```text
zerocost-care2d test, 2 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: Noise2Void on zerocost-care2d training split, noisy images only: DORA Noise2Void, default recipe; best epoch 28; val loss 0.0003379
image        noisy           bilateral       method         
23.tif        18.76 / 0.457   18.78 / 0.465   18.78 / 0.463
24.tif        19.80 / 0.465   19.83 / 0.473   19.83 / 0.471
mean          19.28 / 0.461   19.30 / 0.469   19.30 / 0.467
```
<!-- /q18-dora-n2v-care2d -->

CAREamics Noise2Void, zerocost-care2d:

<!-- q18-careamics-n2v-care2d -->
```text
zerocost-care2d test, 2 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: CAREamics 0.3.5 Noise2Void, default 2D config, 30 x 50 steps x batch 16, CPU
image        noisy           bilateral       method         
23.tif        18.76 / 0.457   18.78 / 0.465   18.77 / 0.462
24.tif        19.80 / 0.465   19.83 / 0.473   19.81 / 0.470
mean          19.28 / 0.461   19.30 / 0.469   19.29 / 0.466
```
<!-- /q18-careamics-n2v-care2d -->

DORA supervised, zerocost-care2d:

<!-- q18-dora-sup-care2d -->
```text
zerocost-care2d test, 2 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: Supervised on zerocost-care2d training pairs: DORA supervised U-Net; best epoch 33; val loss 0.01024; val PSNR 19.90 dB (+1.61 dB over noisy)
image        noisy           bilateral       method         
23.tif        18.76 / 0.457   18.78 / 0.465   19.71 / 0.540
24.tif        19.80 / 0.465   19.83 / 0.473   20.55 / 0.538
mean          19.28 / 0.461   19.30 / 0.469   20.13 / 0.539
```
<!-- /q18-dora-sup-care2d -->

CAREamics CARE, zerocost-care2d:

<!-- q18-careamics-care-care2d -->
```text
zerocost-care2d test, 2 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: CAREamics 0.3.5 CARE, default 2D config, 60 x 50 steps x batch 16, CPU
image        noisy           bilateral       method         
23.tif        18.76 / 0.457   18.78 / 0.465   19.82 / 0.522
24.tif        19.80 / 0.465   19.83 / 0.473   20.35 / 0.517
mean          19.28 / 0.461   19.30 / 0.469   20.08 / 0.520
```
<!-- /q18-careamics-care-care2d -->

Fidelity (gate 32 re-runs these when their data and weights are present). Each is `dora-bio fidelity` with the arguments
in `tools/experiments/fidelity.sh`:

<!-- fidelity-fmd-bundled -->
```text
FMD test_mix level raw, 48 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: Noise2Void on 10 SYNTHETIC 256px fluorescence-like frames (dora-bio synth --seed 1); clean images used only to score validation; best epoch 25; val loss 0.01039; val PSNR 28.67 dB (+8.11 dB over noisy)
            slope ratio err spots found spots real
noisy        0.83      7.5%       65.4%      14.3%
bilateral    0.93      6.0%       64.9%      26.1%
method       0.86      5.6%       51.0%      44.2%
over 23096 foreground tiles and 34412 reference spots
```
<!-- /fidelity-fmd-bundled -->

<!-- fidelity-fmd-sup-dilated -->
```text
FMD test_mix level raw, 48 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: Supervised on FMD (12 categories, FOV 19 excluded): supervised raw -> ground truth; best epoch 30; val loss 0.001538; val PSNR 28.13 dB (+6.10 dB over noisy)
            slope ratio err spots found spots real
noisy        0.83      7.5%       65.4%      14.3%
bilateral    0.93      6.0%       64.9%      26.1%
method       0.97      4.5%       51.2%      65.7%
over 23096 foreground tiles and 34412 reference spots
```
<!-- /fidelity-fmd-sup-dilated -->

<!-- fidelity-fmd-sup-unet -->
```text
FMD test_mix level raw, 48 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: Supervised on FMD (12 categories, FOV 19 excluded): U-Net, supervised raw -> ground truth; best epoch 28; val loss 0.001168; val PSNR 29.33 dB (+7.30 dB over noisy)
            slope ratio err spots found spots real
noisy        0.83      7.5%       65.4%      14.3%
bilateral    0.93      6.0%       64.9%      26.1%
method       1.02      3.9%       58.3%      71.5%
over 23096 foreground tiles and 34412 reference spots
```
<!-- /fidelity-fmd-sup-unet -->

<!-- fidelity-fmd-sup-unet-levels -->
```text
FMD test_mix level raw, 48 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: Supervised on FMD (12 categories, FOV 19 excluded): U-Net, supervised, all 5 noise levels, 60 epochs; best epoch 46; val loss 0.0009593; val PSNR 30.18 dB (+5.38 dB over noisy)
            slope ratio err spots found spots real
noisy        0.83      7.5%       65.4%      14.3%
bilateral    0.93      6.0%       64.9%      26.1%
method       1.00      3.9%       59.4%      63.5%
over 23096 foreground tiles and 34412 reference spots
```
<!-- /fidelity-fmd-sup-unet-levels -->

<!-- fidelity-fmd-n2v-dilated -->
```text
FMD test_mix level raw, 48 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: Noise2Void on FMD (12 categories, FOV 19 excluded): Noise2Void, raw frames, plain blind spots; best epoch 23; val loss 0.004518; val PSNR 25.39 dB (+3.36 dB over noisy)
            slope ratio err spots found spots real
noisy        0.83      7.5%       65.4%      14.3%
bilateral    0.93      6.0%       64.9%      26.1%
method       0.88      5.7%       64.8%      27.4%
over 23096 foreground tiles and 34412 reference spots
```
<!-- /fidelity-fmd-n2v-dilated -->

<!-- fidelity-fmd-n2v-unet -->
```text
FMD test_mix level raw, 48 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: Noise2Void on FMD (12 categories, FOV 19 excluded): U-Net, Noise2Void, raw frames, plain blind spots; best epoch 4; val loss 0.004745; val PSNR 25.56 dB (+3.53 dB over noisy)
            slope ratio err spots found spots real
noisy        0.83      7.5%       65.4%      14.3%
bilateral    0.93      6.0%       64.9%      26.1%
method       0.86      6.1%       64.0%      23.3%
over 23096 foreground tiles and 34412 reference spots
```
<!-- /fidelity-fmd-n2v-unet -->

<!-- fidelity-deepbacs-mreb-dora-n2v -->
```text
deepbacs-mreb test, 5 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: Noise2Void on deepbacs-mreb training split, noisy images only: DORA Noise2Void, default recipe; best epoch 28; val loss 0.007466
            slope ratio err spots found spots real
noisy        1.00      7.1%       55.2%       7.1%
bilateral    1.01      7.3%       54.6%       8.1%
method       0.75      8.9%       45.6%      34.2%
over 711 foreground tiles and 2534 reference spots
```
<!-- /fidelity-deepbacs-mreb-dora-n2v -->

<!-- fidelity-deepbacs-mreb-dora-sup -->
```text
deepbacs-mreb test, 5 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: Supervised on deepbacs-mreb training pairs: DORA supervised U-Net; best epoch 31; val loss 0.002245; val PSNR 26.49 dB (+6.43 dB over noisy)
            slope ratio err spots found spots real
noisy        1.00      7.1%       55.2%       7.1%
bilateral    1.01      7.3%       54.6%       8.1%
method       0.94      6.7%       38.5%      67.2%
over 711 foreground tiles and 2534 reference spots
```
<!-- /fidelity-deepbacs-mreb-dora-sup -->

<!-- fidelity-deepbacs-mreb-careamics-n2v -->
```text
deepbacs-mreb test, 5 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: CAREamics 0.3.5 Noise2Void, default 2D config, 30 x 50 steps x batch 16, CPU
            slope ratio err spots found spots real
noisy        1.00      7.1%       55.2%       7.1%
bilateral    1.01      7.3%       54.6%       8.1%
method       0.86      7.4%       43.8%      56.2%
over 711 foreground tiles and 2534 reference spots
```
<!-- /fidelity-deepbacs-mreb-careamics-n2v -->

<!-- fidelity-deepbacs-mreb-careamics-care -->
```text
deepbacs-mreb test, 5 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: CAREamics 0.3.5 CARE, default 2D config, 60 x 50 steps x batch 16, CPU
            slope ratio err spots found spots real
noisy        1.00      7.1%       55.2%       7.1%
bilateral    1.01      7.3%       54.6%       8.1%
method       1.03      7.4%       41.4%      66.2%
over 711 foreground tiles and 2534 reference spots
```
<!-- /fidelity-deepbacs-mreb-careamics-care -->

<!-- fidelity-deepbacs-nucleoid-dora-n2v -->
```text
deepbacs-nucleoid test, 2 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: Noise2Void on deepbacs-nucleoid training split, noisy images only: DORA Noise2Void, default recipe; best epoch 21; val loss 0.001445
            slope ratio err spots found spots real
noisy        1.00      3.0%       21.2%      14.2%
bilateral    1.01      3.1%       19.6%      14.0%
method       0.93      3.6%       34.5%      11.5%
over 262 foreground tiles and 3738 reference spots
```
<!-- /fidelity-deepbacs-nucleoid-dora-n2v -->

<!-- fidelity-deepbacs-nucleoid-dora-sup -->
```text
deepbacs-nucleoid test, 2 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: Supervised on deepbacs-nucleoid training pairs: DORA supervised U-Net; best epoch 22; val loss 0.0003181; val PSNR 34.97 dB (+7.18 dB over noisy)
            slope ratio err spots found spots real
noisy        1.00      3.0%       21.2%      14.2%
bilateral    1.01      3.1%       19.6%      14.0%
method       0.98      2.8%       21.2%      11.9%
over 262 foreground tiles and 3738 reference spots
```
<!-- /fidelity-deepbacs-nucleoid-dora-sup -->

<!-- fidelity-deepbacs-nucleoid-careamics-n2v -->
```text
deepbacs-nucleoid test, 2 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: CAREamics 0.3.5 Noise2Void, default 2D config, 30 x 50 steps x batch 16, CPU
            slope ratio err spots found spots real
noisy        1.00      3.0%       21.2%      14.2%
bilateral    1.01      3.1%       19.6%      14.0%
method       0.97      3.1%       22.2%      12.8%
over 262 foreground tiles and 3738 reference spots
```
<!-- /fidelity-deepbacs-nucleoid-careamics-n2v -->

<!-- fidelity-deepbacs-nucleoid-careamics-care -->
```text
deepbacs-nucleoid test, 2 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: CAREamics 0.3.5 CARE, default 2D config, 60 x 50 steps x batch 16, CPU
            slope ratio err spots found spots real
noisy        1.00      3.0%       21.2%      14.2%
bilateral    1.01      3.1%       19.6%      14.0%
method       0.99      3.0%       17.8%      14.9%
over 262 foreground tiles and 3738 reference spots
```
<!-- /fidelity-deepbacs-nucleoid-careamics-care -->

<!-- fidelity-zerocost-care2d-dora-n2v -->
```text
zerocost-care2d test, 2 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: Noise2Void on zerocost-care2d training split, noisy images only: DORA Noise2Void, default recipe; best epoch 28; val loss 0.0003379
            slope ratio err spots found spots real
noisy        0.75     31.0%        4.2%      35.3%
bilateral    0.76     31.3%        4.3%      34.4%
method       0.75     31.1%        4.3%      35.0%
over 7297 foreground tiles and 2584 reference spots
```
<!-- /fidelity-zerocost-care2d-dora-n2v -->

<!-- fidelity-zerocost-care2d-dora-sup -->
```text
zerocost-care2d test, 2 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: Supervised on zerocost-care2d training pairs: DORA supervised U-Net; best epoch 33; val loss 0.01024; val PSNR 19.90 dB (+1.61 dB over noisy)
            slope ratio err spots found spots real
noisy        0.75     31.0%        4.2%      35.3%
bilateral    0.76     31.3%        4.3%      34.4%
method       0.67     22.8%        6.4%      41.4%
over 7297 foreground tiles and 2584 reference spots
```
<!-- /fidelity-zerocost-care2d-dora-sup -->

<!-- fidelity-zerocost-care2d-careamics-n2v -->
```text
zerocost-care2d test, 2 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: CAREamics 0.3.5 Noise2Void, default 2D config, 30 x 50 steps x batch 16, CPU
            slope ratio err spots found spots real
noisy        0.75     31.0%        4.2%      35.3%
bilateral    0.76     31.3%        4.3%      34.4%
method       0.80     33.0%        5.5%      31.9%
over 7297 foreground tiles and 2584 reference spots
```
<!-- /fidelity-zerocost-care2d-careamics-n2v -->

<!-- fidelity-zerocost-care2d-careamics-care -->
```text
zerocost-care2d test, 2 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: CAREamics 0.3.5 CARE, default 2D config, 60 x 50 steps x batch 16, CPU
            slope ratio err spots found spots real
noisy        0.75     31.0%        4.2%      35.3%
bilateral    0.76     31.3%        4.3%      34.4%
method       0.95     22.3%        1.5%      46.0%
over 7297 foreground tiles and 2584 reference spots
```
<!-- /fidelity-zerocost-care2d-careamics-care -->

Quality pass Q12 (gate 33 checks the verdict and the selection log against the pre-registered rule, and re-runs these
when `data/ext`, `data/fmd` and `runs/q12/` are present). Test splits: `ext-eval --dataset <set> --weights
runs/q12/unet16_<set>.bin`; MreB fidelity: `fidelity --dataset deepbacs-mreb --weights runs/q12/unet16_deepbacs-mreb.bin`;
FMD guard: `fmd-eval --weights runs/q12/fmd_guard.bin --root data/fmd --levels raw`.

<!-- q12-test-mreb -->
```text
deepbacs-mreb test, 5 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: Noise2Void on deepbacs-mreb training split, noisy images only: Q12 candidate unet16 (--arch unet --features 16 --depth 2); best epoch 22; val loss 0.007226
image        noisy           bilateral       method         
m31.tif       21.19 / 0.328   21.30 / 0.346   26.22 / 0.754
m32.tif       20.48 / 0.282   20.72 / 0.319   25.41 / 0.744
m33.tif       22.40 / 0.423   22.41 / 0.424   27.39 / 0.767
m34.tif       21.81 / 0.359   21.84 / 0.365   26.68 / 0.758
m35.tif       22.48 / 0.449   22.48 / 0.449   27.54 / 0.753
mean          21.67 / 0.368   21.75 / 0.381   26.65 / 0.755
```
<!-- /q12-test-mreb -->

<!-- q12-test-nucleoid -->
```text
deepbacs-nucleoid test, 2 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: Noise2Void on deepbacs-nucleoid training split, noisy images only: Q12 candidate unet16 (--arch unet --features 16 --depth 2); best epoch 9; val loss 0.001382
image        noisy           bilateral       method         
m29.tif       26.76 / 0.762   26.95 / 0.782   33.55 / 0.962
m30.tif       28.01 / 0.854   28.11 / 0.865   34.73 / 0.974
mean          27.39 / 0.808   27.53 / 0.823   34.14 / 0.968
```
<!-- /q12-test-nucleoid -->

<!-- q12-test-care2d -->
```text
zerocost-care2d test, 2 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: Noise2Void on zerocost-care2d training split, noisy images only: Q12 candidate unet16 (--arch unet --features 16 --depth 2); best epoch 30; val loss 0.00032
image        noisy           bilateral       method         
23.tif        18.76 / 0.457   18.78 / 0.465   18.77 / 0.464
24.tif        19.80 / 0.465   19.83 / 0.473   19.83 / 0.472
mean          19.28 / 0.461   19.30 / 0.469   19.30 / 0.468
```
<!-- /q12-test-care2d -->

<!-- q12-fidelity-mreb -->
```text
deepbacs-mreb test, 5 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: Noise2Void on deepbacs-mreb training split, noisy images only: Q12 candidate unet16 (--arch unet --features 16 --depth 2); best epoch 22; val loss 0.007226
            slope ratio err spots found spots real
noisy        1.00      7.1%       55.2%       7.1%
bilateral    1.01      7.3%       54.6%       8.1%
method       0.93      6.6%       43.8%      41.2%
over 711 foreground tiles and 2534 reference spots
```
<!-- /q12-fidelity-mreb -->

<!-- q12-fmd-guard -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   32.99 / 0.859
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   31.40 / 0.767
WideField   12   25.23 / 0.374   26.53 / 0.466   27.98 / 0.571
all         48   27.22 / 0.543   30.22 / 0.752   31.21 / 0.756
```
<!-- /q12-fmd-guard -->

Quality pass Q2 (gate 35 recomputes the choice and the verdict from these blocks, checks `train --mode n2v`'s defaults
against the verdict, and re-runs the test blocks when `data/ext`, `data/fmd` and `runs/q2/` are present). Selection log:
`runs/q2/selection.txt`. Test splits: `ext-eval --dataset <set> --weights runs/q2/<net>_C_<set>.bin`; MreB fidelity:
`fidelity --dataset deepbacs-mreb --weights runs/q2/unet_C_deepbacs-mreb.bin`; FMD: `fmd-eval --weights
runs/q2/<net>_C_fmd.bin --root data/fmd --levels raw --precise`.

<!-- q2-selection -->
```text
validation (U-Net): mean of 4, then MreB, nucleoid, CARE 2D, FMD
A 28.297 26.79 34.73 20.01 31.66
B 28.305 26.79 34.91 20.01 31.51
C 28.290 26.95 34.91 20.01 31.29
chosen: C
test unet: public mean 26.840 (MreB 26.80, nucleoid 34.42, CARE 2D 19.30), MreB slope 0.96, FMD raw 31.4794
test dilated: public mean 26.493 (MreB 26.03, nucleoid 34.15, CARE 2D 19.30), MreB slope 0.79, FMD raw 31.3073
verdict: not-adopted
```
<!-- /q2-selection -->

<!-- q2-test-unet-mreb -->
```text
deepbacs-mreb test, 5 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: Noise2Void on deepbacs-mreb training split, noisy images only: Q2 unet, masked-loss selection, full budget; last epoch 30; val loss 0.007303
image        noisy           bilateral       method         
m31.tif       21.19 / 0.328   21.30 / 0.346   26.36 / 0.762
m32.tif       20.48 / 0.282   20.72 / 0.319   25.57 / 0.752
m33.tif       22.40 / 0.423   22.41 / 0.424   27.53 / 0.775
m34.tif       21.81 / 0.359   21.84 / 0.365   26.84 / 0.766
m35.tif       22.48 / 0.449   22.48 / 0.449   27.68 / 0.761
mean          21.67 / 0.368   21.75 / 0.381   26.80 / 0.763
```
<!-- /q2-test-unet-mreb -->

<!-- q2-test-unet-nucleoid -->
```text
deepbacs-nucleoid test, 2 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: Noise2Void on deepbacs-nucleoid training split, noisy images only: Q2 unet, masked-loss selection, full budget; last epoch 30; val loss 0.001354
image        noisy           bilateral       method         
m29.tif       26.76 / 0.762   26.95 / 0.782   33.82 / 0.968
m30.tif       28.01 / 0.854   28.11 / 0.865   35.02 / 0.979
mean          27.39 / 0.808   27.53 / 0.823   34.42 / 0.973
```
<!-- /q2-test-unet-nucleoid -->

<!-- q2-test-unet-care2d -->
```text
zerocost-care2d test, 2 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: Noise2Void on zerocost-care2d training split, noisy images only: Q2 unet, masked-loss selection, full budget; last epoch 30; val loss 0.00032
image        noisy           bilateral       method         
23.tif        18.76 / 0.457   18.78 / 0.465   18.77 / 0.464
24.tif        19.80 / 0.465   19.83 / 0.473   19.83 / 0.472
mean          19.28 / 0.461   19.30 / 0.469   19.30 / 0.468
```
<!-- /q2-test-unet-care2d -->

<!-- q2-test-unet-fmd -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   33.83 / 0.896
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   32.42 / 0.844
WideField   12   25.23 / 0.374   26.53 / 0.466   26.29 / 0.447
all         48   27.22 / 0.543   30.22 / 0.752   31.48 / 0.767
all, unrounded: noisy 27.2168 dB, bilateral 30.2157 dB, DORA 31.4794 dB
```
<!-- /q2-test-unet-fmd -->

<!-- q2-test-dilated-mreb -->
```text
deepbacs-mreb test, 5 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: Noise2Void on deepbacs-mreb training split, noisy images only: Q2 dilated, masked-loss selection, full budget; last epoch 30; val loss 0.007652
image        noisy           bilateral       method         
m31.tif       21.19 / 0.328   21.30 / 0.346   25.61 / 0.685
m32.tif       20.48 / 0.282   20.72 / 0.319   24.82 / 0.661
m33.tif       22.40 / 0.423   22.41 / 0.424   26.80 / 0.731
m34.tif       21.81 / 0.359   21.84 / 0.365   26.12 / 0.702
m35.tif       22.48 / 0.449   22.48 / 0.449   26.79 / 0.720
mean          21.67 / 0.368   21.75 / 0.381   26.03 / 0.700
```
<!-- /q2-test-dilated-mreb -->

<!-- q2-test-dilated-nucleoid -->
```text
deepbacs-nucleoid test, 2 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: Noise2Void on deepbacs-nucleoid training split, noisy images only: Q2 dilated, masked-loss selection, full budget; last epoch 30; val loss 0.001466
image        noisy           bilateral       method         
m29.tif       26.76 / 0.762   26.95 / 0.782   33.61 / 0.965
m30.tif       28.01 / 0.854   28.11 / 0.865   34.68 / 0.974
mean          27.39 / 0.808   27.53 / 0.823   34.15 / 0.969
```
<!-- /q2-test-dilated-nucleoid -->

<!-- q2-test-dilated-care2d -->
```text
zerocost-care2d test, 2 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: Noise2Void on zerocost-care2d training split, noisy images only: Q2 dilated, masked-loss selection, full budget; last epoch 30; val loss 0.0003397
image        noisy           bilateral       method         
23.tif        18.76 / 0.457   18.78 / 0.465   18.77 / 0.463
24.tif        19.80 / 0.465   19.83 / 0.473   19.83 / 0.471
mean          19.28 / 0.461   19.30 / 0.469   19.30 / 0.467
```
<!-- /q2-test-dilated-care2d -->

<!-- q2-test-dilated-fmd -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   33.38 / 0.878
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   31.39 / 0.780
WideField   12   25.23 / 0.374   26.53 / 0.466   27.74 / 0.557
all         48   27.22 / 0.543   30.22 / 0.752   31.31 / 0.765
all, unrounded: noisy 27.2168 dB, bilateral 30.2157 dB, DORA 31.3073 dB
```
<!-- /q2-test-dilated-fmd -->

<!-- q2-fidelity-unet-mreb -->
```text
deepbacs-mreb test, 5 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: Noise2Void on deepbacs-mreb training split, noisy images only: Q2 unet, masked-loss selection, full budget; last epoch 30; val loss 0.007303
            slope ratio err spots found spots real
noisy        1.00      7.1%       55.2%       7.1%
bilateral    1.01      7.3%       54.6%       8.1%
method       0.96      6.5%       43.4%      43.9%
over 711 foreground tiles and 2534 reference spots
```
<!-- /q2-fidelity-unet-mreb -->

Quality pass Q19 (gate 37 recomputes the threshold decision, the correlated-network choice and the verdict from these
blocks, checks `train --mode n2v`'s defaults, and re-runs the blocks when `data/fmd`, `data/ext`, `runs/p3/` and
`runs/q19/` are present). Threshold: `fmd-diagnose --root data/fmd --levels raw --validation-seed 2026 --choose-threshold`.
Validation: `fmd-eval --weights runs/q19/fmd_unet_indep.bin --weights-correlated <runs/p3/n2v_corr.bin |
runs/q19/fmd_unet_corr.bin> --root data/fmd --levels raw --validation-seed 2026`. Test: the same with P3's network and
`--precise`; public sets `ext-eval --dataset <set> --weights runs/q19/<set>_independent.bin` (CARE 2D:
`<set>_correlated.bin`); MreB fidelity likewise.

<!-- q19-threshold -->
```text
validation (seed 2026) level raw: correlated-noise verdicts, blind (noisy image only) vs ground truth
modality     n  truth blind  blind estimate min-max
Confocal    22      0     0             0.001-0.266
TwoPhoton    7      0     0             0.036-0.163
WideField   17     17    17             0.559-0.574
✓ every verdict agrees with the ground truth
routing threshold: 0.400 (kept 0.400: it routes all 46 images by their ground truth)
```
<!-- /q19-threshold -->

<!-- q19-selection -->
```text
guard 1: routing threshold: 0.400 (kept 0.400: it routes all 46 images by their ground truth)
correlated network, widefield validation PSNR (routed / widefield images):
p3 32.17 17/17
unet 32.19 17/17
chosen correlated network: p3
test: FMD 33.2439 (confocal 34.45, two-photon 32.86, widefield 31.76); public mean 26.780 (MreB 26.80, nucleoid 34.42, CARE 2D 19.12), MreB slope 0.96
verdict: not-adopted
```
<!-- /q19-selection -->

<!-- q19-val-fmd-p3 -->
```text
validation (seed 2026) level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    22   29.86 / 0.709   32.67 / 0.871   35.50 / 0.905
TwoPhoton    7   26.18 / 0.464   30.97 / 0.819   33.03 / 0.862
WideField   17   25.36 / 0.383   26.62 / 0.475   32.17 / 0.810
all         46   27.64 / 0.551   30.17 / 0.717   33.89 / 0.863
routed by the noise check: 17 of 46 images to the correlated-noise model
```
<!-- /q19-val-fmd-p3 -->

<!-- q19-val-fmd-unet -->
```text
validation (seed 2026) level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    22   29.86 / 0.709   32.67 / 0.871   35.50 / 0.905
TwoPhoton    7   26.18 / 0.464   30.97 / 0.819   33.03 / 0.862
WideField   17   25.36 / 0.383   26.62 / 0.475   32.19 / 0.804
all         46   27.64 / 0.551   30.17 / 0.717   33.90 / 0.861
routed by the noise check: 17 of 46 images to the correlated-noise model
```
<!-- /q19-val-fmd-unet -->

<!-- q19-test-fmd -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   34.45 / 0.903
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   32.86 / 0.852
WideField   12   25.23 / 0.374   26.53 / 0.466   31.76 / 0.807
all         48   27.22 / 0.543   30.22 / 0.752   33.24 / 0.862
routed by the noise check: 12 of 48 images to the correlated-noise model
all, unrounded: noisy 27.2168 dB, bilateral 30.2157 dB, DORA 33.2439 dB
```
<!-- /q19-test-fmd -->

<!-- q19-test-mreb -->
```text
deepbacs-mreb test, 5 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: Noise2Void on deepbacs-mreb training split, noisy images only, those the noise check calls independent: Q19; only the 30 images whose noise check says independent; last epoch 30; val loss 0.007303
image        noisy           bilateral       method         
m31.tif       21.19 / 0.328   21.30 / 0.346   26.36 / 0.762
m32.tif       20.48 / 0.282   20.72 / 0.319   25.57 / 0.752
m33.tif       22.40 / 0.423   22.41 / 0.424   27.53 / 0.775
m34.tif       21.81 / 0.359   21.84 / 0.365   26.84 / 0.766
m35.tif       22.48 / 0.449   22.48 / 0.449   27.68 / 0.761
mean          21.67 / 0.368   21.75 / 0.381   26.80 / 0.763
```
<!-- /q19-test-mreb -->

<!-- q19-test-nucleoid -->
```text
deepbacs-nucleoid test, 2 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: Noise2Void on deepbacs-nucleoid training split, noisy images only, those the noise check calls independent: Q19; only the 28 images whose noise check says independent; last epoch 30; val loss 0.001354
image        noisy           bilateral       method         
m29.tif       26.76 / 0.762   26.95 / 0.782   33.82 / 0.968
m30.tif       28.01 / 0.854   28.11 / 0.865   35.02 / 0.979
mean          27.39 / 0.808   27.53 / 0.823   34.42 / 0.973
```
<!-- /q19-test-nucleoid -->

<!-- q19-test-care2d -->
```text
zerocost-care2d test, 2 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: Noise2Void on zerocost-care2d training split, noisy images only, those the noise check calls correlated: Q19; only the 22 images whose noise check says correlated; structured blind spots (diamond-2) on 22 of 22 images; best epoch 27; val loss 0.005942
image        noisy           bilateral       method         
23.tif        18.76 / 0.457   18.78 / 0.465   18.58 / 0.421
24.tif        19.80 / 0.465   19.83 / 0.473   19.66 / 0.437
mean          19.28 / 0.461   19.30 / 0.469   19.12 / 0.429
```
<!-- /q19-test-care2d -->

<!-- q19-fidelity-mreb -->
```text
deepbacs-mreb test, 5 images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)
method: Noise2Void on deepbacs-mreb training split, noisy images only, those the noise check calls independent: Q19; only the 30 images whose noise check says independent; last epoch 30; val loss 0.007303
            slope ratio err spots found spots real
noisy        1.00      7.1%       55.2%       7.1%
bilateral    1.01      7.3%       54.6%       8.1%
method       0.96      6.5%       43.4%      43.9%
over 711 foreground tiles and 2534 reference spots
```
<!-- /q19-fidelity-mreb -->


Brick 38's scoreboard: `tools/experiments/scoreboard.sh` writes the summary (one `set` line per benchmark: unrounded
PSNR of noisy, bilateral, DORA, CAREamics Noise2Void, N2V2, then the five SSIMs; BioSR+ per signal level; MreB fidelity;
training seconds) and its pre-registered reading (`scoreboard_reading.awk`). Gate 38 recomputes the reading from the
recorded summary, and with the data and `runs/scoreboard` rescores everything (`scoreboard.sh --rescore`) and requires
these blocks exactly. The three FMD blocks are `fmd-eval` for DORA's routed pair and for CAREamics' outputs (`--predictions`).

<!-- sb-summary -->
```text
set fmd 27.2168 30.2157 33.2439 31.4817 31.4382 0.543 0.752 0.862 0.780 0.821
fmd-modality Confocal 34.45 33.46 32.96
fmd-modality TwoPhoton 32.86 32.23 32.07
fmd-modality WideField 31.76 27.20 28.06
set deepbacs-mreb 21.6715 21.7508 26.7967 27.0074 27.0414 0.368 0.381 0.763 0.814 0.826
set deepbacs-nucleoid 27.3897 27.5297 34.4197 34.6953 34.5805 0.808 0.823 0.973 0.979 0.971
set zerocost-care2d 19.2785 19.3022 19.1208 19.2902 19.3518 0.461 0.469 0.429 0.466 0.484
set mdc25-tribolium-2d 17.7844 17.8196 18.3813 17.7719 18.2585 0.333 0.342 0.330 0.333 0.342
set biosr-ccps-2d 22.5208 25.2773 28.8241 28.8877 28.9546 0.389 0.636 0.782 0.828 0.837
biosr-level 1 19.58 21.15 24.51 25.11 25.26
biosr-level 2 20.82 23.54 27.52 27.75 27.85
biosr-level 3 21.88 24.91 28.81 28.91 28.98
biosr-level 4 22.44 25.51 29.28 29.29 29.34
biosr-level 5 23.16 26.18 29.76 29.70 29.75
biosr-level 6 23.70 26.65 30.04 29.94 30.00
biosr-level 7 24.07 26.95 30.20 30.08 30.12
biosr-level 8 24.53 27.33 30.47 30.32 30.34
mreb-fidelity dora 0.96 6.5% 43.4% 43.9%
mreb-fidelity n2v 0.86 7.4% 43.8% 56.2%
mreb-fidelity n2v2 0.93 7.7% 35.5% 64.3%
train-seconds fmd 321 205.0 222.6
train-seconds deepbacs-mreb 167 230.2 208.0
train-seconds deepbacs-nucleoid 163 211.6 210.9
train-seconds zerocost-care2d 146 186.8 215.4
train-seconds mdc25-tribolium-2d 148 323.0 325.8
train-seconds biosr-ccps-2d 163 230.3 230.4
```
<!-- /sb-summary -->

<!-- sb-reading -->
```text
set fmd: DORA 33.24, better CAREamics 31.48 (N2V), DORA +1.76 dB: competitive
set deepbacs-mreb: DORA 26.80, better CAREamics 27.04 (N2V2), DORA -0.24 dB: competitive
set deepbacs-nucleoid: DORA 34.42, better CAREamics 34.70 (N2V), DORA -0.28 dB: competitive
set zerocost-care2d: DORA 19.12, better CAREamics 19.35 (N2V2), DORA -0.23 dB: competitive (reported only, Q20)
set mdc25-tribolium-2d: DORA 18.38, better CAREamics 18.26 (N2V2), DORA +0.12 dB: competitive
set biosr-ccps-2d: DORA 28.82, better CAREamics 28.95 (N2V2), DORA -0.13 dB: competitive
sets counted: 5
N2V2 beats Noise2Void by >= 0.3 dB on 1 of 5: next-brick: noise2noise (goes first)
DORA trails the better CAREamics variant by > 0.3 dB on 0 of 5: next-pass: none (no targeted pass)
```
<!-- /sb-reading -->

<!-- sb-fmd-dora -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
modality     n  noisy           bilateral       DORA           
Confocal    20   29.13 / 0.701   31.74 / 0.872   34.45 / 0.903
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   32.86 / 0.852
WideField   12   25.23 / 0.374   26.53 / 0.466   31.76 / 0.807
all         48   27.22 / 0.543   30.22 / 0.752   33.24 / 0.862
routed by the noise check: 12 of 48 images to the correlated-noise model
all, unrounded: noisy 27.2168 dB, bilateral 30.2157 dB, DORA 33.2439 dB
```
<!-- /sb-fmd-dora -->

<!-- sb-fmd-n2v -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
method: CAREamics 0.3.5 Noise2Void, default 2D config, 30 x 50 steps x batch 16, CPU
modality     n  noisy           bilateral       method         
Confocal    20   29.13 / 0.701   31.74 / 0.872   33.46 / 0.892
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   32.23 / 0.823
WideField   12   25.23 / 0.374   26.53 / 0.466   27.20 / 0.536
all         48   27.22 / 0.543   30.22 / 0.752   31.48 / 0.780
all, unrounded: noisy 27.2168 dB, bilateral 30.2157 dB, method 31.4817 dB
```
<!-- /sb-fmd-n2v -->

<!-- sb-fmd-n2v2 -->
```text
test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale
method: CAREamics 0.3.5 N2V2, default 2D config, 30 x 50 steps x batch 16, CPU
modality     n  noisy           bilateral       method         
Confocal    20   29.13 / 0.701   31.74 / 0.872   32.96 / 0.895
TwoPhoton   16   26.32 / 0.473   31.07 / 0.816   32.07 / 0.853
WideField   12   25.23 / 0.374   26.53 / 0.466   28.06 / 0.653
all         48   27.22 / 0.543   30.22 / 0.752   31.44 / 0.821
all, unrounded: noisy 27.2168 dB, bilateral 30.2157 dB, method 31.4382 dB
```
<!-- /sb-fmd-n2v2 -->


The Tribolium diagnostic: `dora-bio noise-residual --dataset mdc25-tribolium-2d`, `noise-residual --fmd data/fmd --only
Confocal` (and `TwoPhoton`, `WideField`), and the summary lines (`mdc25…`, `method:`, `mean…`) of `dora-bio ext-eval --dataset
mdc25-tribolium-2d --weights runs/tribolium_diag/unet_unrouted.bin --precise`. Gate 38 re-runs them when the data and
`runs/tribolium_diag` are present.

<!-- diag-residual-tribolium -->
```text
mdc25-tribolium-2d test, 4000 pairs: correlation of the noise residual (noisy − matched reference) / √reference with a neighbour
region          pixels  right 1  down 1 right 2  down 2
background     6153344    0.208   0.749  -0.059   0.298
interior       1929675    0.169   0.757  -0.023   0.310
edges          3280000    0.143   0.753  -0.020   0.305
all           16384000    0.175   0.749  -0.040   0.300
blind check (noisy image only, threshold 0.40): 4000 of 4000 judged images called correlated (0 too small to judge); median estimate right 1 0.198, down 1 0.728
```
<!-- /diag-residual-tribolium -->

<!-- diag-residual-confocal -->
```text
FMD test_mix raw (Confocal*), 20 pairs: correlation of the noise residual (noisy − matched reference) / √reference with a neighbour
region          pixels  right 1  down 1 right 2  down 2
background     2375651    0.052   0.001   0.002   0.002
interior        538055    0.065   0.020   0.019   0.018
edges          1066837    0.075   0.017   0.015   0.004
all            5242880    0.060   0.009   0.008   0.005
blind check (noisy image only, threshold 0.40): 0 of 20 judged images called correlated (0 too small to judge); median estimate right 1 0.041, down 1 -0.002
```
<!-- /diag-residual-confocal -->

<!-- diag-residual-twophoton -->
```text
FMD test_mix raw (TwoPhoton*), 16 pairs: correlation of the noise residual (noisy − matched reference) / √reference with a neighbour
region          pixels  right 1  down 1 right 2  down 2
background     1804923    0.053  -0.000   0.002  -0.000
interior        609501    0.058   0.000   0.001  -0.002
edges           844633    0.060   0.009   0.004   0.004
all            4194304    0.054   0.002   0.002   0.001
blind check (noisy image only, threshold 0.40): 0 of 16 judged images called correlated (0 too small to judge); median estimate right 1 0.060, down 1 0.016
```
<!-- /diag-residual-twophoton -->

<!-- diag-residual-widefield -->
```text
FMD test_mix raw (WideField*), 12 pairs: correlation of the noise residual (noisy − matched reference) / √reference with a neighbour
region          pixels  right 1  down 1 right 2  down 2
background     1225702    0.618   0.601   0.200   0.167
interior        416620    0.613   0.605   0.179   0.165
edges           633343    0.608   0.597   0.198   0.171
all            3145728    0.618   0.604   0.199   0.171
blind check (noisy image only, threshold 0.40): 12 of 12 judged images called correlated (0 too small to judge); median estimate right 1 0.565, down 1 0.561
```
<!-- /diag-residual-widefield -->

<!-- diag-unet-unrouted -->
```text
mdc25-tribolium-2d test, 4000 images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization
method: Noise2Void on mdc25-tribolium-2d training split, noisy images only: post-hoc diagnostic after brick 38, Q20's independent-noise U-Net forced on every slice (--route off); last epoch 30; val loss 0.001185
mean          17.78 / 0.333   17.82 / 0.342   17.80 / 0.332
mean, unrounded: noisy 17.7844 dB, bilateral 17.8196 dB, method 17.7958 dB
```
<!-- /diag-unet-unrouted -->

Before brick 40: `dora-bio noise-residual --stack LOW.tif --reference HIGH.tif --frames 24` for the DeepCAD-RT zebrafish
pair and neutrophil pair 02. Gate 38 re-runs them when the data is present.

<!-- diag-residual-zebrafish -->
```text
01_ZebrafishOT_GCaMP6s_492x492x6955_lowSNR.tif, 24 frames sampled evenly, reference offset dt 0, dx 0, dy 0, 24 pairs: correlation of the noise residual (noisy − matched reference) / √reference with a neighbour
region          pixels  right 1  down 1 right 2  down 2
background     2033881   -0.071   0.029  -0.060   0.023
interior        982315   -0.038   0.031  -0.045   0.017
edges          1161936   -0.030   0.038  -0.075   0.016
all            5809536   -0.060   0.024  -0.071   0.012
blind check (noisy image only, threshold 0.40): 0 of 24 judged images called correlated (0 too small to judge); median estimate right 1 -0.119, down 1 -0.005
```
<!-- /diag-residual-zebrafish -->

<!-- diag-residual-neutrophils -->
```text
02_neutrophil_0.465umPerPixel_512x512x5706_lowSNR.tif, 24 frames sampled evenly, reference offset dt 0, dx 0, dy 0, 24 pairs: correlation of the noise residual (noisy − matched reference) / √reference with a neighbour
region          pixels  right 1  down 1 right 2  down 2
background     2233553   -0.061   0.009   0.016   0.011
interior        943097   -0.020   0.027   0.048   0.042
edges          1258320    0.013   0.060   0.051   0.047
all            6291456   -0.038   0.029   0.021   0.023
blind check (noisy image only, threshold 0.40): 0 of 24 judged images called correlated (0 too small to judge); median estimate right 1 -0.133, down 1 -0.013
```
<!-- /diag-residual-neutrophils -->
