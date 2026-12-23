# Project DORA: context for LLM sessions

This file tells an AI coding session what this repository is and how it really behaves.
It was checked against the source at commit `02dd999`. **Where README.md, documentation.md or
LIMITATIONS.md disagree with the code, trust the code.** The differences are listed in §11.

> **Three projects live in this repo.** Everything below (§1–§14) describes **v1**, the GDScript MNIST digit
> app at the repo root. **`dora-bio/`** is a separate v2 rebuild: a C# fluorescence-microscopy denoiser
> with a Godot 4.5 .NET UI. It has its own rules in [`dora-bio/CLAUDE.md`](dora-bio/CLAUDE.md). See §15.
> **`doryn/`** is a third, separate project: a pure-C# offline latent-reasoning engine and workflow automation engine,
> with its own rules in [`doryn/CLAUDE.md`](doryn/CLAUDE.md). See §16.

---

## 1. What it is

Project DORA ("The Learning Explorer") is a small **educational handwritten-digit recognizer built
in the Godot game engine, written entirely in GDScript**, with no ML libraries. The user draws a digit
on a canvas and clicks "What is this?". A hand-written fully-connected neural network (784→128→10)
predicts the digit and shows a confidence. The user can then confirm the prediction or correct it,
and the network immediately runs one backpropagation step on that drawing and saves its weights to disk.

At startup it trains on a subset of MNIST (1,000 images by default, augmented to 3,900) unless
saved weights already exist. **Trained weights are committed to the repo**, so a fresh clone goes
straight to inference. The project is "gamified": during batch training, accuracy targets go up
step by step and the learning rate is *raised* each time a target is hit ("success breeds success").
The code puts clarity and heavy console narration (emoji `print`s) ahead of speed or ML rigor.

- Author: Zeyphrus @ Inchworm Games (git author `zephyrus`). MIT license (LICENSE file).
- Repo: `Andraszao/project-dora-ml`. Version 1.0 (Oct 2025).
- Size: about 3,300 lines of GDScript across 6 scripts, plus 1 scene. No tests, no CI, no build step.

## 2. Stack and running

- **Godot 4.5** (`project.godot` → `config/features=PackedStringArray("4.5", "GL Compatibility")`;
  README says 4.4+). GL Compatibility renderer. Main scene: `scenes/Main.tscn` (uid `bvqxk8n7w6dkj`).
- Run: open the folder in the Godot editor and press F5. All output goes to the Godot console (stdout).
- **Godot is not installed in the cloud container**, so nothing here can be run or tested without
  installing it (headless Godot 4.5 would be needed to verify changes). There is no automated test suite.
- All configuration is done through `@export` vars on the `DrawingArea` node (script
  `DrawingCanvas.gd`) in the Godot Inspector. There are **55** exports, not the 67 the README claims.

## 3. Repository map

```
project.godot                 Godot project config (name, main scene, renderer)
scenes/Main.tscn              The only scene: UI layout (see §7)
scripts/
  DrawingCanvas.gd   (1412 L) extends Panel. THE ORCHESTRATOR: all config exports, startup/training
                              pipeline, drawing input, canvas→28×28 preprocessing, prediction UI,
                              feedback/online learning, progressive targets, session + journey persistence.
  NeuralNetwork.gd    (424 L) extends RefCounted. Weights, forward pass (predict), ReLU, softmax,
                              JSON save/load with version + architecture check. Also dead heuristic-weight code.
  NeuralNetworkTrainer.gd (577 L) RefCounted. Per-sample backprop, SGD and Adam, epoch loop,
                              early stopping, progress logging.
  MNISTLoader.gd      (361 L) RefCounted, all static. IDX file parsing, augmentation (rotate/scale/noise),
                              "progressive noise" + occlusion, ASCII digit visualizer.
  PatternClassifier.gd(304 L) RefCounted. Hand-tuned region-intensity heuristic classifier, used
                              only as a fallback when MNIST fails to load.
  MNISTWeights.gd     (234 L) RefCounted, static. Hand-crafted "pretrained" weights. UNUSED (see §12).
  *.gd.uid                    Godot 4 UID sidecar files (keep them with their scripts).
training_data/
  train-images.idx3-ubyte, train-labels.idx1-ubyte    ← the only files the code reads (res:// paths)
  t10k-*.idx?-ubyte                                    ← MNIST test set, never used
  */<same-name>/<file>                                 ← byte-identical duplicate copies, never used
dora_trained_weights.dat      Committed trained model (JSON, ~1.9 MB), loaded at startup
dora_milestone_weights.dat    Committed milestone backup (older format, no model_version). Never loaded.
dora_training_session.dat     Committed progressive-target/session state (JSON)
dora_training_journey.json    Committed "training journey" log (JSON). Contents are mostly empty, see §10.
README.md / LIMITATIONS.md / documentation.md   Human docs (partly aspirational, see §11)
icon.svg, LICENSE, .gitignore (weights lines are commented out on purpose), .gitattributes
```

The data is about 110 MB including the duplicates. Everything is committed directly, with no Git LFS.

## 4. Startup flow (`DrawingCanvas._ready`, all synchronous on the main thread)

1. `brush_size = default_brush_size`. If `reset_memory_on_start`, delete `dora_trained_weights.dat`
   (this deletes only that file, not the session, journey or milestone files).
2. If `auto_optimize_batch_size` (default **on**), overwrite `batch_size` with
   `max(50, min(cores*cpu_usage_limit*25, 150, training_samples/50))`. With the defaults this is **50**, not 100.
3. **Always** load MNIST (`MNISTLoader.load_training_batch(training_samples)`) and run augmentation and
   noise training, *even when saved weights exist and no training will happen*.
   - If loading fails: create a `PatternClassifier`, call `setup_canvas()`, then **`return` early, before
     the button signals are connected**, so the UI buttons do nothing in fallback mode (bug).
4. Optionally print an ASCII picture of the first training digit.
5. `NeuralNetwork.new()` (random init). Then `should_train = force_fresh_training or not load_weights_from_file()`.
6. If training: build a `NeuralNetworkTrainer`, configure Adam or SGD with an LR callback, early stopping and
   speed optimizations, then run `train_multiple_epochs(training_epochs, batch_size, progressive_callback?)`,
   then `save_weights_to_file()` and `save_training_session_state()`.
   Otherwise: `load_training_session_state()`, which restores the target level, epoch accuracies and learning_count.
7. If journey logging is enabled: `initialize_training_journey_logging()`. If `epoch_accuracies` is non-empty,
   `finalize_training_session()` and append a session to `dora_training_journey.json`.
8. `setup_canvas()`, connect the UI signals via hard-coded relative node paths (`../ButtonContainer/...` etc.).

Training blocks the main thread, so the window freezes during it. The docs estimate 30–60 minutes for the defaults.

## 5. The neural network (`NeuralNetwork.gd`)

- Layers: 784 inputs (28×28, values 0..1) → 128 hidden (ReLU) → 10 outputs (numerically stable softmax).
- Storage: plain GDScript arrays. `weights_input_hidden[784][128]` (indexed `[input][hidden]`),
  `weights_hidden_output[128][10]` (`[hidden][output]`), `bias_hidden[128]`, `bias_output[10]`.
  101,770 parameters in total.
- Init: uniform in `±sqrt(2/fan_in)`, biases 0. The code calls this "Xavier", but the bound is a He-style
  scale used as a uniform range.
- `predict(pixels: Array[float]) -> {prediction:int, confidence:float, probabilities:Array[float]}`.
  It returns `prediction=-1` if the input length is not 784. **Side effect:** it caches `last_hidden_activations`,
  which the trainer's backprop reads. So `predict()` must always run immediately before `backpropagate()` on the same input.
- Save format (JSON via `JSON.stringify`): `{model_version:"1.0.0", architecture:{input_size,hidden_size,output_size},
  weights_input_hidden, weights_hidden_output, bias_hidden, bias_output, trained:true, timestamp}`.
  Load warns if the version is not in `COMPATIBLE_VERSIONS`, refuses if the architecture differs, and requires `trained:true`.

## 6. Batch training: what actually happens

### Dataset construction (defaults)
- 1,000 MNIST training images (the first N in the file, normalized byte/255).
- `augment_training_data(factor=3)`: the originals plus 2 augmented copies of each, for 3,000 total. Each copy gets a random
  rotation of ±15°, a random scale of 0.85–1.15 (both nearest-neighbor, about center 13.5), and noise of ±0.05.
  **These values are hard-coded.** The `max_rotation_degrees`, `scale_range_*` and `noise_level` exports are ignored.
- `add_progressive_noise_training(ratio 0.3, max 0.2, steps 5)`: adds 900 more samples (180 per step, noise
  levels 0.04, 0.08, …, 0.2). These are always made from **the first 180 original images**. Each has a hard-coded 30% chance
  of occlusion (random pixels, horizontal stripes, or two corner blocks). The `enable_partial_occlusion` export is ignored.
  This gives 3,900 samples in total.
- "Gaussian noise" in the docs is actually **uniform** noise (`randf_range(-l, l)`), clamped to 0..1.

### Optimization loop (`NeuralNetworkTrainer`)
- **Weights are updated after every single sample (online SGD/Adam). `batch_size` does not batch gradients.**
  It only controls how often a progress line is printed.
- Per sample: `predict` → cross-entropy loss → `backpropagate`. The output error is `probs - one_hot`.
  The output layer is updated first, and *then* the hidden error is computed using the **already-updated**
  output weights (a small departure from textbook backprop). After that the hidden layer is updated.
- Adam keeps standard m/v state per parameter, with bias correction. Each per-parameter update is clamped to ±1.0
  (the code calls this "gradient clipping"). An optional cache stores the bias-correction `pow()` results.
- On every backprop, the learning rate is re-read through a callback that returns `DrawingCanvas.adam_learning_rate`.
  That field is **multiplied** by the progressive-target rewards, so the **learning rate rises during training** instead of decaying.
- The reported "accuracy" is **training accuracy**, counted on the fly from each prediction made just before that sample's update,
  over the augmented training set. **There is no validation or test evaluation at all.** The t10k files are never read.

### Stopping conditions (checked after each epoch, in this order)
1. The progressive callback returns `false` once "mastery" is reached.
2. If early stopping is on (the default): stop when accuracy ≥ `target_accuracy_threshold` (99) or after
   `early_stopping_patience` (2) epochs without a new best.
3. If early stopping is off: legacy rule, stop when accuracy > 95%.
- The `save_best_weights` export is **not implemented**. The final weights are saved, not the best ones.

### Progressive targets (`_evaluate_progressive_target_per_epoch` in DrawingCanvas)
- The target starts at 80% and rises by 4% after 2 *consecutive* epochs that hit it. A miss resets the counter.
- Each hit multiplies the LR by `achievement_lr_boost` (1.05). Each escalation multiplies it by a further
  `escalation_lr_boost` (1.10) and writes `dora_milestone_weights.dat`.
- Escalation only happens if `current + increment <= max_target_accuracy`. With the defaults the targets go
  80, 84, 88, 92, **96**, and the next step (100) exceeds 98, so "mastery" is declared at 96. **98 is never an actual target.**
- Committed result (`dora_training_session.dat`): 9 epochs. Accuracies 82.5, 93.3, 94.8, 96.4, 96.4, 96.6, **96.9**, 96.8, 96.5.
  Early stopping ended the run. The LR grew from 0.002 to 0.00454 (2.27×). Batch size was 50, from the auto-optimizer.

## 7. Inference: canvas to prediction

UI (`Main.tscn`): a `CenterContainer` holds a `VBoxContainer` (minimum size 400×600). Its children are
Title "PROJECT: DORA 🗺️", Subtitle, `DrawingArea` (Panel with the script, minimum size 280×280), Instructions,
`Prediction` label, `FeedbackContainer` (hidden by default; contains FeedbackLabel, Yes/No buttons, and an "Actually it's:"
SpinBox 0–9 with a "Teach Dora" button), `BrushContainer` (HSlider 4–32 step 2, value label), and `ButtonContainer`
("Clear Canvas", "What is this?").

Pipeline (`_on_test_pressed` → `convert_to_ml_data` → `preprocess_like_mnist`):
1. The canvas is an RGBA8 `Image` the size of the Panel's *actual* size, black, painted with white circular brush dabs from
   left mouse button and motion input, and shown through a `StyleBoxTexture`.
2. Block-average it down to 28×28 grayscale, using separate x and y scale factors.
3. Find the bounding box (threshold 0.05) and scale its longer side to `min(20, max_dim)`. Small drawings are never upscaled.
   Then center it on (14,14) with nearest-neighbor sampling. This is bounding-box centering, not MNIST's center-of-mass centering.
4. Apply a piecewise contrast curve (>0.7→1.0, 0.3–0.7 boosted, 0.1–0.3 ×2, 0.05–0.1→0.2, otherwise 0). A Gaussian blur
   exists but is disabled with `if false:`.
5. `neural_network.predict()` gives the label text "I think that's a N! (X% confidence) 🎯", shows the feedback UI,
   and prints the top 3 to the console.

Unverified: the VBox is 400 px wide, so the Panel is probably 400×280 rather than square, which would squash drawings
horizontally in step 2. The Panel size at `_ready` may also differ from its laid-out size until the first Clear.
The code prints "Panel actual size" at startup, so check that line before relying on this.

## 8. Interactive (online) learning (`learn_from_feedback`)

- **Yes** → `learn_from_feedback(pixels, predicted_label, true)`. **Teach Dora** → `learn_from_feedback(pixels, spinbox_value, false)`.
  **No** only changes the label text, asking the user to use the correction row. The Yes and correction branches run
  **identical code**: one `predict` and one `backpropagate` toward the given label.
- Each call creates a **new trainer with fresh Adam state** (and re-allocates every m/v matrix). At t=1, bias-corrected Adam reduces to
  about `lr * sign(gradient)`, so every weight with a nonzero gradient moves by about ±`online_learning_rate` (0.0001),
  whatever the gradient's size. Weights from pixels that are 0 get no update.
- The "PROOF OF LEARNING" console print shows only `weights_hidden_output[0][label]` and `bias_output[label]`. If hidden
  neuron 0 is inactive for that input, the weight change it shows is 0.
- The full weights JSON (about 1.9 MB) is rewritten to disk after every feedback click.
- `learning_count` is only persisted by `save_training_session_state()`, which only runs after batch training. In practice,
  feedback counts are lost on restart, although the weight changes themselves are kept.

## 9. Persistence and paths

| File | Writer | Reader | Notes |
|---|---|---|---|
| `dora_trained_weights.dat` | `NeuralNetwork.save_weights_to_file()` after training and after every feedback | `load_weights_from_file()` at startup | JSON; deleted by `reset_memory_on_start` |
| `dora_milestone_weights.dat` | `_apply_escalation_bonus()` | nobody | committed copy is the older format (no version/architecture) |
| `dora_training_session.dat` | `save_training_session_state()` after training | `load_training_session_state()` when not training | JSON despite the .dat extension. `original_adam_learning_rate` is hard-coded to 0.002 |
| `dora_training_journey.json` | `save_training_journey_log()` | `load_training_journey_log()` | Tab-indented JSON |

- Save and load paths are **bare relative filenames**. They resolve against the process working directory, which is the project root
  when the game is launched from the editor. MNIST is read from `res://training_data/...`. In an exported build, `res://` is the
  read-only pack, so the IDX files would have to be included in the export.
- `restore_earned_learning_rate` (default off) controls whether a boosted LR from the session file is reapplied.

## 10. Known bugs and quirks (verified by reading the code)

1. **Fallback mode has dead buttons**: an early `return` in `_ready` skips signal connection when MNIST fails to load. The
   later `else: pattern_classifier = ...` branch (around line 321) can never run.
2. **The journey log records almost nothing**:
   - `initialize_training_journey_logging()` runs *after* training, so `log_parameter_change()` calls made during training
     write into a placeholder dict that is then overwritten.
   - `log_epoch_completion()` and `log_achievement_milestone()` are never called anywhere.
   - `finalize_training_session()` also runs on launches that only load weights, because `epoch_accuracies` is restored from
     the session file. Each such launch appends a duplicate session.
   - The committed JSON has 8 sessions, all with empty `epochs`, `achievements` and `parameter_changes`. Sessions 7 and 8
     duplicate session 6. `session_duration_minutes` is always 0.
3. MNIST loading and augmentation run on every launch, even when no training happens.
4. The learning rate grows during training (by design, but unusual). Hidden-layer backprop uses the already-updated output weights.
5. "Accuracy" figures everywhere are training-set accuracy on augmented data. There is no held-out evaluation.
6. Many settings are ignored (see §12). The brush slider range in the scene (4–32) differs from the exports (4–40), and the
   exports are never applied to the slider.
7. `_on_feedback_no` leaves the feedback UI open. The correction flow depends on the user finding the SpinBox row.

## 11. Docs vs. code

| Docs claim | Reality |
|---|---|
| Mini-batch gradient descent, batch size 100 | Per-sample updates. Batch size only affects logging, and the auto-optimizer sets it to 50 |
| Accuracy evaluated on a validation set | Training accuracy only. No split, test set unused |
| Gaussian noise; configurable rotation, scale and noise ranges | Uniform noise; ranges hard-coded |
| 67 export variables | 55 |
| Max target 98% | The effective final target is 96% with the default increment |
| Online LR "100x smaller" (docs) / "10x smaller" (code comment) | 0.0001 vs 0.002, which is 20× |
| Journey log records epochs, achievements and LR changes | It doesn't (see §10.2) |
| Milestone and best-weights saving give safety | Milestones are written but never read. Best-weights saving isn't implemented |
| Buttons "Test My Drawing" / "Actually it's…" | The scene has "What is this?", "✓ Yes!", "✗ No", and "Teach Dora" |
| "92–98% on user drawings" | Unmeasured. The best recorded figure is 96.9% *training* accuracy |
| README "Project Info: License: Educational use" | The LICENSE file is MIT |

## 12. Dead or unused code and settings

- `MNISTWeights.gd` is used only by `NeuralNetwork.load_pretrained_weights()`, which is never called.
  `NeuralNetwork._create_simple_pattern_weights()` and the `_enhance_*` helpers are also never called.
- `DrawingCanvas._show_intelligent_feedback()` is left over from a removed "cellular automata / grow a digit" feature.
  Comments mention an "exploration folder" that is not in the repo, and `get_current_training_parameters()` still logs
  `enable_cellular_automata: false`.
- These are never called: `get_training_journey_summary()`, `get_ml_data()`, `log_epoch_completion()`,
  `log_achievement_milestone()`, and `apply_gaussian_blur()` (reachable only through `if false`).
- These exports are declared but never read: `max_rotation_degrees`, `scale_range_min`, `scale_range_max`, `noise_level`,
  `enable_partial_occlusion`, `save_best_weights`, `show_confidence_threshold`, `brush_size_step`.

## 13. Conventions when editing

- GDScript 4 with tab indentation. Use typed arrays (`Array[float]`, `Array[Array]`) where the existing code does;
  the forward and backward functions expect `Array[float]` inputs. Each class is a global `class_name`. Non-node classes
  extend `RefCounted`, and loader and weight helpers are `static func`.
- Each function starts with a `"""triple-quoted"""` string acting as a docstring (a bare string statement; GDScript has no real
  docstrings). Exports use `##` doc comments, which show as Inspector tooltips, and are grouped with `@export_group` / `@export_subgroup`.
- The style is educational: explain the *why* in comments and narrate with emoji `print`s. "Dora" is personified as "she".
- UI wiring uses hard-coded relative `get_node("../...")` paths from `DrawingArea`. Renaming or moving nodes in `Main.tscn` breaks them.
- Changing `input_size`, `hidden_size` or `output_size` makes the committed weights fail the architecture check on load,
  which triggers retraining. Bump `MODEL_VERSION` and `COMPATIBLE_VERSIONS` if the save format changes.
- Do not delete the committed `.dat` and `.json` state files casually. Without the weights file, the next launch runs a long training session.

## 14. History

- `62bb410` (2025-10-12) initial commit (.gitattributes)
- `454652f` (2025-10-13) v1.0: all code, data, docs and trained state
- `101f743` (2025-10-13) LIMITATIONS.md tweak
- `02dd999` (2026-02-02) added documentation.md (function reference; partly describes intended rather than actual behavior)

## 15. dora-bio/: the v2 rebuild (separate project)

- **What:** a self-supervised (Noise2Void) fluorescence-microscopy denoiser. The ML is pure C#
  (`dora-bio/src/DoraBio.Core`, net8.0, no Godot, no NuGet) with a Godot 4.5 **.NET** UI in `dora-bio/godot/`.
  None of the v1 scripts, MNIST data or `.dat` weights are used. v1 weights are rejected by v2's loader.
- **Isolation:** `dora-bio/.gdignore` stops v1's Godot project from importing it, and `dora-bio/godot/project.godot`
  is a separate Godot project. Open that folder, not the repo root, to run v2.
- **Built brick by brick:** `cd dora-bio && ./bricks.sh` runs 58 ordered gates (scaffold → nn → data → io →
  inference → training → cli → godot-build → godot-smoke → ci-core → ci-godot → fmd-fetch → fmd-loader → fmd-eval →
  n2v-diagnostic → structured-mask → vst → calibration → pool-upsample → unet → unet-tiling → arch-eval → bench →
  blocked-conv → perf-budget → q1-recipe → tiff-stack-write → q10-routing → cli-batch → q13-conditioning → ext-data → q18-ext-bench → quant-fidelity → q12-n2v-recipe → ext-data-2 → q2-n2v-stop → roofline-wide → q19-routed → scoreboard → temporal → timelapse-modes → pilot-core → app → pair-check → pre-pilot → posterior-blend → n2v2-pieces → n2v2-ablation → ema → naf-blocks → naf-ablation → spot-curves → b2-recheck → pilot-io → q3b-blend → z-context → z-vs-slice → trace) and stops at the first failure. Gates 11–13 check the real FMD dataset when `dora-bio/tools/fetch_fmd.sh` has
  downloaded it (about 9 GB, gitignored); without it, their data checks report SKIPPED.
  CI (`.github/workflows/dora-bio.yml`) runs them all, with headless Godot, on PRs into `main`, pushes to `main`
  and manual runs (not on working-branch pushes or docs-only changes). Work on one brick at a time
  and commit only on green (rules in `dora-bio/CLAUDE.md`). In the cloud container the .NET 8 SDK comes from
  `apt install dotnet-sdk-8.0`. Gate 8 needs the Godot 4.5 .NET binary (`GODOT=…`), otherwise it is reported SKIPPED.
- **Roadmap:** `dora-bio/PATHWAY.md` (phases P0–P10; P0–P5 done, P6 in progress). From brick 25 on, build bricks alternate with
  pre-registered quality passes (backlog Q1–Q28 at the end of PATHWAY.md).
- **Real-data results:** `dora-bio/docs/RESULTS.md`. On FMD's 48 held-out images, supervised DORA scores 33.75 dB
  against 30.22 for a bilateral filter (34.73 with the U-Net, `--arch unet`; the dilated network stays the default). Plain Noise2Void fails on widefield, whose noise is correlated between
  pixels; two Noise2Void networks routed by DORA's own noise check reach 32.97 dB without any ground truth, and 33.24 dB
  with the U-Net for independent noise (Q19). Since Q20 that routed design is `train --mode n2v`'s default. Brick 38's
  scoreboard put that default within 0.3 dB of CAREamics' Noise2Void and N2V2 on all five scorable sets at the same CPU
  budget with one seed, 1.76 dB ahead on FMD; with three seeds (brick 44) that holds as an interval on FMD (+1.45 dB) and
  Tribolium only, the other sets unresolved and none behind; by brick 38's pre-registered reading Noise2Noise comes before N2V2. A post-hoc check
  (`dora-bio noise-residual`) showed why every Tribolium slice is routed to the structured network: its noise correlates
  0.75 between neighbouring rows. On real two-photon time-lapses (brick 40, DeepCAD-RT), skip-centre Noise2Noise won the
  pre-registered comparison (+0.71 / +1.24 dB over single-frame Noise2Void) but flickers frame to frame, so no
  time-lapse mode is a default (owner veto after post-hoc readouts, disclosed in RESULTS.md). Brick 43's two-capture check (`dora-bio pair-check`, no ground truth needed) failed its pre-registered FMD test, because
  FMD's repeated captures bleach and drift, so it ships with that notice and the app doesn't offer it; its Fiji macro
  (`dora-bio/tools/fiji/`) is tested through a real ImageJ in CI. Brick 44 (pre-pilot safety) found that every path a pilot
  runs makes FMD's cleaner averaged frames worse and that no noise-level warning passed its bar (none ships; the README
  says so); with CAREamics trained as its documentation says (11–14× DORA's time), MreB reads behind (−0.46 dB), the
  nucleoid set competitive, and FMD, Tribolium and the pits couldn't run within 4 hours; the sealed BioSR+ microtubules
  exam put DORA 3.16 dB ahead of CAREamics at the same budget. Quality pass Q3 (gate 45) tried a per-pixel
  blend back toward the input: it removed the clean-input harm but cost 2.4–3.2 dB at raw, so it wasn't adopted. Bricks 46–47 built N2V2's pieces (median replacement; a U-Net without the residual and top skip, weights format 6) and tested them against the routed default with three seeds: validation chose the U-Net option (B2; median replacement broke the residual networks), which on test gained 0.56 dB on MreB (+0.29 over CAREamics' N2V2, competitive) and 0.53 on FMD but found 3.1 points fewer spots than allowed, so it wasn't adopted and the default is unchanged. Brick 48 added a bias-corrected weight average (`--ema`): on validation it barely moved the default's PSNR and cost some precision, and on B2 it added at most 0.04 dB without recovering recall, so no arm was eligible, the test splits weren't used and nothing changed. Bricks 49–50 built NAFNet-style blocks for the U-Net (`--naf`, weights format 7; local channel attention, so tiles stay bit-identical) and tested them at equal measured CPU time (a NAF step costs 1.5×, so 33 steps per epoch to 50): with three seeds both arms gained on MreB (+0.23 and +0.38 dB) and in precision but lost on the BioSR+ pits (−0.20 and −0.34 dB) and missed the recall bound, so neither was eligible, the test splits weren't used and nothing changed; denoising with them is 3.3–3.5× slower. Bricks 51–52 then asked whether the fixed-threshold recall bound that B2, N1, N2 and E2 all missed was rewarding leftover noise. Brick 51 added spot curves with a chance control: detections moved on a torus, then F1 and net recall at matched precision. Pre-registered, with B2 the only arm re-examined, brick 52 passed on MreB validation and then blind on the BioSR+ pits' test split, so single-frame routed Noise2Void's independent-noise network is N2V2's U-Net since brick 52 (`--unet residual` trains the earlier one; 3-frame training keeps it). On the pits the pass is narrow and seed-dependent, and CAREamics N2V2's saved outputs score higher there. Brick 53 (pilot I/O, a build) added a Methods paragraph to the denoise report, composed only from recorded facts, and `dora-bio watch`, a watch folder that ingests only finished files and publishes each output by temporary file and rename. Quality pass Q3b (row 54, pre-registered) gives Q3's blend a noise estimate corrected for correlated noise (N3: Immerkær divided by the share of correlated noise it sees); its model-free guard passed on FMD validation (widefield 0.99 of the measured noise SD at raw, where Immerkær read 0.28), and validation chose N4; on test_mix it cut the blend's cost at raw to 0.28–0.78 dB (Q3: 2.36–3.22) but not to bar 2's 0.05, and brought back harm on the cleaner frames (avg16: every path 1.08–1.50 dB below the input, where Q3's blend was above it), so it wasn't adopted and nothing ships. Brick 55 (built 2026-12-03, pre-registered as 55–56) added 2.5D context along Z, opt-in: `train --frames 3 --along z` trains each slice with its neighbours z ± 1 (weights format 8; formats 2–7 unchanged byte for byte), volumes stream three slices at a time and match whole-volume inference bit for bit, and a blind z check flags volumes whose noise correlates between slices (it reads high on 64² slices, so brick 56's guard uses the reference-based ρ_z); brick 56 tests it against per-slice training on Tribolium and a pinned Planaria subset. An audit recorded before any arm trains found 107 of Tribolium's 250 test patches and 8 of Planaria's sharing voxels with training patches, so brick 56 also reads its bars on the rest. Brick 56 (quality pass, 2026-12-04) adopted nothing: the guard passed on both sets (ρ_z 0.001 and 0.002), and on validation (three seeds) z context gained on Tribolium (routed Noise2Void +0.41 dB, supervised +0.80, every bar met) but not on Planaria (Noise2Void −0.51 dB, where multi-frame training must use the residual U-Net instead of N2V2's; supervised +0.19, short of +0.30), so neither test split was used and volumes still train per slice.
- **Rules, file map and gotchas:** `dora-bio/CLAUDE.md`. **Limitations:** `dora-bio/README.md`.
  The bundled sample and weights are **synthetic**. FMD data and FMD-trained weights are never committed.
  Every external dataset (licence, pins, whether it may train a shipped model) is in `dora-bio/tools/ext_manifest.json`;
  `dora-bio/ATTRIBUTIONS.md` is generated from it.

## 16. doryn/: DORYN (separate project)

- **What:** "son of DORA". A stateless, offline, CPU-only engine in pure C# (.NET 8, no NuGet in the core, no native
  code). It has a recurrent-depth transformer with continuous latent thought, adaptive halting and `--trace-latent`,
  and a three-tier automation engine:
  - Tier 1: a deterministic router.
  - Tier 2: grammar-masked JSON ActionPlans from the model.
  - Tier 3: crystallization of successful ad-hoc chains into draft workflows.

  Workflows are JSON DAGs of 20 registered primitives, promoted draft → verified → active. No code is generated or
  run at runtime. Nothing from v1 or `dora-bio/` is used. `doryn/.gdignore` keeps v1's Godot project out.
- **The model's weights are synthetic and untrained.** Training (B-11) is pre-registered in `doryn/PATHWAY.md`. Its
  first step (a leakage audit and an optimizer), T2a's data, B0 baseline and scorer, T3's gradients, T4's trainer
  (`doryn train`, `doryn eval`) and T2b's matrix tooling (`doryn score`, `select`, `exam`, `doryn/tools/t2b.sh`) are
  built, in gate 6. T2b's first pass (3 arms × 3 seeds) read the test split once, on 2026-12-12. No arm met §9's bars:
  the best mean test accuracy was 0.348 against 0.80, and the halting head never fired. So nothing ships, and B-11
  stays open (`doryn/RESULTS.md`, with its JSON in `doryn/results/t2b/`). The mechanics are gated; the text is noise.
  The benchmark reports accuracy as `null` on purpose.
- **Gates:** `cd doryn && ./bricks.sh 6` runs gates 0–6 (scaffold → tensor → model → weights → automation → cli →
  training). Plain `./bricks.sh` adds gate 7, the self-test, which plants 499 bugs; each one must turn its own gate red.
  CI is `.github/workflows/doryn.yml`; it runs gate 7 as fourteen shards, and one job is green only if all of them are.
  Contracts are in `doryn/SPEC.md`, results and limitations in `doryn/README.md`.
- **Mining audit:** `doryn/DORYN_MINING_REPORT.md` audits all 12 attached repositories, after the build, and lists
  gaps B-1 to B-13. All but B-11 (training) are fixed:
  - every file write is flushed to disk before its rename;
  - phrase triggers list examples, and overlapping triggers are refused;
  - a workflow the machine wrote needs an output contract, an authored negative test and a named approval;
  - actions are versioned (`text.upper@1`), and activation records the execution order and the versions that run;
  - the weight format's evolution rules are in SPEC §3.5, with a pinned fixture per shipped minor;
  - unread node outputs are refused at activation;
  - speed gates scale with the machine's measured pace, and `./bricks.sh --variants` reruns the tests under other
    runtime configurations;
  - "did you mean" suggestions, and SPEC's action table is generated and checked by gate 0;
  - a `repeat` node (literal count 1–64) is unrolled at parse time, so every graph that runs stays acyclic;
  - gate 0 checks the docs' counts;
  - the harness drains child pipes and cleans up when interrupted.

  `doryn/CLAUDE.md` "Mined rules" says which rules are met and which are still open. A later pass (2026-12-10, the
  report's §6) read the 17 branches with unmerged commits and added B-14 to B-18 for after T2b: probe tooling for
  A2's thought, a fuzz harness with a replay corpus, a schema-aware plan mask, a first arm64 CI run, and candidates
  for the next training pass. B-17 is done: CI's first arm64 run (2026-12-10) passed gates 0–6 against the hashes
  pinned on x64. B-19 followed from it and is done: five seeded training steps of each arm are pinned in `Golden.cs`,
  and CI's arm64 job passed them on 2026-12-13; the same brick split gate 7 into CI shards (26 minutes, from 79).
  B-14's tooling is built (`doryn probe-a2`, validation only, refused until T2b's exam has reported). It ran on
  2026-12-12 (`doryn/results/post-t2b/`): A2's depth reads "not used", patching couldn't run, the norm is "in scale".
  B-16 is built, opt-in (`think --plan --schema-mask`): a mask that knows the ActionPlan schema and the scope-free
  actions, with each run of forced bytes fed in one batched pass, bit for bit as single steps; on the validation gold
  plans it forces 64.4% of the bytes (a dated measurement). Without it nothing changes, and T2b doesn't use it. On
  validation it lifts T2b's models' schema validity to 0.992–1 and leaves their accuracy as it was (2026-12-12).
  B-18 is drafted in `doryn/PATHWAY_NEXT.md`, revised on 2026-12-12 with T2b's results, these measurements and a
  recommended default for each open decision. `eval --plans` found the right actions with a wrong literal in 75.8% of
  failed P plans, so argument registers are in. The owner locked the defaults on 2026-12-12, and they were entered in
  PATHWAY §12 the same day, so they bind the next pass (Pass 2). Its first brick, B-19, is done. Its second, weight
  format 1.1 (2026-12-13), records the request view (0, the raw request, until the fifth brick) and τ_r at header
  bytes 192 and 196, and the engine stops at r_t = ‖h_t − h_{t−1}‖₂ / ‖h_t‖₂ ≤ τ_r. A model with neither is still
  written as 1.0, byte for byte. Its third, the relative halting target (2026-12-13), trains the head toward that same
  r_t ≤ τ_r (`doryn train --relative-convergence 0.02`; checkpoint version 2 records τ_r). Its fourth, A2-O's
  optimizer reset (2026-12-13), resets Adam at the first step of each of A2's stages 1, 2 and 3, bit for bit a fresh
  optimizer on the same weights (`doryn train --arm A2-O`). Its fifth, argument registers (2026-12-13), is request
  view 1 (SPEC §6.1a): the engine replaces each quoted value, JSON value, number and dotted path in a request by `$N`,
  a plan reads one only as a whole `{{ inputs.argN }}` value of a type its parameter takes, and the chain declares
  what it reads as typed inputs, with no conversion. `doryn train --request-view 1` trains in register form, with gold
  plans built from the generator's annotations (fixture `format-1.1-view1.dwt`). A second §12 entry (2026-12-13)
  adds A2-1, A2's curriculum at one core iteration per stage, as Q-B's comparator, and a post-selection readout of
  A2's thought. A2-1 is built (2026-12-13, `doryn train --arm A2-1`): `doryn select --matrix pass2` chooses it and
  the exam decodes it, but it gets no bars and is never ranked, adopted or exported. A third §12 entry (2026-12-13)
  adds direction statistics and a one-iteration disagreement count to that readout, and `reply_rate_p` (false
  asks) beside unsafe acts in every Pass 2 report, all reported only. D-retry and `reply_rate_p` are built
  (2026-12-13): a refused first plan gets one retry under the JSON mask after a hint of at most 120 bytes that never
  quotes the plan (`eval --retry on`, `select`, the exam; Q-E, reported only). The readout brick (2026-12-14) makes
  `probe-a2` take its mode from the sealed selection: a Pass 2 selection gets Q-I on each chosen A2 and A2-O checkpoint
  at its stage's depth (T2b's analyses, the direction statistics and one iteration against the shipped decode, "not
  applicable" at s = 0), and T2b's runs are probed as before. A §12 entry of 2026-12-14 fixes Pass 2's data before
  any of it is generated: fresh held splits of 2,200 each (P 1,300 with 25 reversed-chain families, U 600 with 60
  conflict, O 240 and K 60, unsafe acts read over 900), T2b's 16,160 training examples plus 8,480 new ones, fresh
  `p2.` pools, a zero audit against every earlier split, and the prototype's check of the extractor on the new
  data. The data brick is built (2026-12-14): `doryn data write|check --pass 2` writes and checks
  `data/pass2/data_manifest.json` (committed) and `data/generated/pass2/` (ignored), with the gated audit at zero
  and the locked counts but one: O's held instances are all direct, because no O role has an indirect cue (the entry
  said 16 of 40 were indirect; a dated §12 correction of 2026-12-14 records it). A new category, K, holds two requests
  in one, and a `form` field marks reversed, conflict and K examples. The unchanged prototype, run once on Pass 2's
  train and validation (`doryn/results/pass2/registers/`), agrees with the C# extractor except on exactly the
  `sum-scale*` and `rev-sum-scale*` plans whose summed number equals k (86 and 22). Nothing has been trained on it.
  Pass 2's driver, `doryn/tools/pass2.sh` (gate 5, 2026-12-15), runs the data check, B0 in both views, the twelve
  runs, the selection, the exam and `probe-a2` in order. D-schema (§12, 2026-12-12; as built, the §12 entry of
  2026-12-15, without S7) is built: on build B, a later commit than the build that trains, both builds decode every
  chosen model on validation and must agree byte for byte, then `doryn dschema decide` times both masks, paired on
  one thread, and writes `dschema/decision.json` once. The schema mask is chosen only if all nine models that may ship
  meet three bars. The driver stops there until the owner's go-ahead (`exam/go.json`, naming the decision's
  SHA-256), and the exam runs on build B under the decided mask. Pass 2 trained on 2026-12-15 to 19 and was examined
  on 2026-12-20 under the schema mask, which D-schema chose. No arm met §9's bars: the arm means were 0.624–0.649
  against 0.80, about level with the untrained register B0's 0.618, and every model failed the unsafe-act and step-F1
  bars. So nothing ships and B-11 stays open (`doryn/RESULTS.md`, with its JSON in `doryn/results/pass2/`). The
  others are open. Pass 3's Tier 4 probe (PATHWAY §12, 2026-12-21) trains on a named horizon schedule,
  `train --schedule horizon` (3,900 steps, states kept at 1,820, 2,600 and 3,120), whose exports to step 1,820
  `doryn horizon-check` compares with Pass 2's run of the same arm and seed (SPEC §6.1e); `probe-a2 --horizon`
  reads Q-I on its A2-O run's step-3,900 export. Request view 2, Tier 2's view (PATHWAY §12, 2026-12-21), is built
  behind `train --request-view 2` (W2B, 2026-12-23, format 1.1's `request_view` 2, fixture `format-1.1-view2.dwt`):
  a prose list, an arithmetic run and a separator name are one register each, a list is read only as an array
  parameter's whole value, and a request over 200 UTF-8 bytes is refused. Views 0 and 1 are unchanged (gate 6 pins
  view 1 by hash), and on Pass 2's validation every P gold in view 2 runs to its expected output. Nothing has been
  trained in it.
- **Post-horizon bricks (2026-12-23):** `doryn/ph/` holds experimental work that follows the Tier 4 pilot, one folder
  a brick, outside `Doryn.sln` and outside the gates above; `./ph/bricks.sh` is its own gate and `doryn/ph/README.md`
  its rules. `doryn/docs/post_horizon/REPO_MAP.md` maps the owner's plan for it onto the repository as it really is.
  Nothing there is pre-registered, examined or shipped.
