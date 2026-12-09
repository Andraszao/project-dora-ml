using System.Diagnostics;
using System.Globalization;
using DoraBio.Core;
using DoraBio.Core.Data;
using DoraBio.Core.IO;
using DoraBio.Core.Nn;
using DoraBio.Core.Training;

namespace DoraBio.Cli;

/// <summary>
/// Headless front end to DoraBio.Core: everything the Godot app does, minus the UI.
/// Run with no arguments for usage.
/// </summary>
public static class Program
{
    private const string Usage = """
        dora-bio: DORA v2 fluorescence denoiser (headless)

        Commands:
          synth    --out DIR [--count 8] [--size 256 | --width W --height H] [--seed 1] [--peak 25] [--stack FILE.tif]
                   (--stack also writes the noisy frames as one multi-page uint16 TIFF)
                   [--pair [--drift D]]  (instead: DIR/first.tif and DIR/second.tif, two captures of one scene, the second's
                    moved D px right (any real value), and DIR/clean.tif, the first's truth; for pair-check)
                   [--sequence N [--drift D]]  (instead: COUNT time-lapses of N frames, one scene each, moving D px right
                    per frame, as DIR/noisy/seq_000.tif stacks with DIR/clean/ truth; for train --frames / --mode n2n)
                   [--volume N [--rho-z R] [--rho-x R]]  (instead: COUNT volumes of N slices of one still scene, float32
                    DIR/noisy/vol_000.tif labelled Z, with DIR/clean/ truth; the noise correlated R along Z (AR(1)) and
                    along x; for train --frames 3 --along z, brick 55)
                   [--noise-pair --rho-x R [--rho-y R]]  (instead, brick 57: COUNT scenes, each under two noise draws
                    from the same innovations, float32 DIR/independent/pair_000.tif (pixel-independent) and
                    DIR/correlated/pair_000.tif (AR(1) along x and y: R one pixel apart; --rho-y defaults to --rho-x),
                    with DIR/clean/ truth; variance = the expected value at every pixel in both)
                   [--cells 6] [--filaments 10] [--puncta 40]  (scene density, every kind of synth output)
                   Write a synthetic dataset: DIR/noisy/*.tif (uint16) and DIR/clean/*.tif (float32).
          train    --data DIR --out WEIGHTS.bin [--mode n2v|supervised|n2n] [--epochs 30] [--steps 50]
                   [--batch 16] [--patch 64] [--lr 0.001] [--journey FILE.json] [--seed 1234]
                   [--arch dilated|unet] [--features 24 (dilated) / 16 (unet)] [--depth 2 (unet)]
                   [--condition none|noise]  (noise: tell the network each frame's noise level, FiLM; quality pass Q13)
                   [--init WEIGHTS.bin]   (fine-tune existing weights instead of starting fresh)
                   [--mask-ratio 0.02]    (Noise2Void: fraction of pixels hidden per patch)
                   [--replacement neighbour|median]  (Noise2Void: what fills a blind spot; median is N2V2's, brick 46)
                   [--unet residual|n2v2 | --n2v2-unet]  (N2V2's U-Net: no residual, no top skip; with routing, the
                    independent-noise network only. The default for single-frame routed Noise2Void since brick 52;
                    3-frame training keeps the residual U-Net and refuses n2v2. --unet residual trains the earlier
                    U-Net. Neither option turns routing off)
                   [--naf] [--steps-independent N]  (NAF blocks in the U-Net, brick 49; with routing the independent-noise
                    network only, and N sets its steps per epoch while the correlated one keeps --steps; routing stays on)
                   [--ema 0.99]           (keep a bias-corrected moving average of the weights, brick 48: every epoch is
                    validated, checkpointed and saved on the average; both routed networks; routing stays on)
                   [--route auto|off] [--out-correlated FILE.bin]  (Noise2Void default since Q20: route each image by the noise
                    check to a U-Net (independent noise) or a structured-blind-spot network (correlated); a mixed set writes
                    two files, the second for denoise --weights-correlated. Any recipe option below means --route off)
                   [--select auto|loss] [--patience 6] [--keep best|last] [--save-last FILE.bin]
                    (what picks the epoch: auto = validation PSNR when clean images exist, else the loss; loss = always the
                     validation loss, so Noise2Void never uses ground truth; patience 0 = never stop early; quality pass Q2)
                   [--describe TEXT]      (what the data is; stored in the weights' provenance)
                   [--augment dihedral|v1] (v1 = v1's ±15° rotation + 0.85-1.15 scale, nearest neighbour; for comparison)
                   [--struct off|auto|always] [--footprint diamond-2]  (Noise2Void: structured blind spots for
                    correlated noise; auto = only on images whose noise check flags them)
                   [--subset correlated|independent]  (train only on the images whose noise check says so)
                   [--vst]  (Noise2Void in the variance-stabilized domain; apply the model with --vst too)
                   Time-lapses (brick 39; --data is a stack file or a folder of stacks, every plane a frame):
                    [--frames 3]  (Noise2Void with the spatiotemporal blind spot: input t-1, t, t+1, blind spots in t only)
                    [--mode n2n]  (Noise2Noise from neighbouring frames: t -> t+1 and t+1 -> t; one input frame only)
                    [--mode skip-centre]  (skip-centre Noise2Noise, brick 40: input t-1, t+1, target t, never t itself;
                     the output is their mean minus the network's correction)
                    [--frame-block 32]  (frames per validation group, so one long time-lapse still splits by time)
                    [--frame-range A-B]  (train on frames A..B of one stack, a standalone sequence; also for single frames)
                    [--axes TYX|TZCYX…]  (the stack's axes if its metadata is missing or wrong: each channel and slice is
                     its own time series, a Z-stack is refused, and unlabelled planes are taken as frames)
                    [--validation-range C-D]  (validate on frames C..D of the same stack instead of splitting by blocks:
                     one patch source per interior frame, the same frames and positions for every mode; with Noise2Void
                     it needs --route off)
                   Volumes (brick 55; --data is a volume, a folder of volumes or noisy/ and clean/ folders of them, or --ext
                    a derived set such as mdc25-planaria-2d, whose group__zNN planes are regrouped into their patches):
                    [--frames 3 --along z]  (z context: each slice with its neighbours z-1 and z+1 as input channels,
                     mirrored at the ends (z=0 sees z1, z0, z1); Noise2Void (routed, both networks, the residual U-Net) or
                     supervised; a volume is one validation group. The blind z check on the training volumes is printed and
                     written into the training record, with a warning above 0.10. Refused along Z: n2n, skip-centre,
                     --frames other than 3, FiLM, N2V2's U-Net and NAF blocks. Without --along z a volume trains per slice)
                   FMD folders: [--fmd-frames 4] [--fmd-levels raw,avg2,avg4,avg8,avg16] [--fmd-categories A,B]
                   External sets: --ext NAME [--data data/ext]  (its training split from tools/fetch_ext.sh; supervised
                    pairs are normalized each by their own percentiles; --mode n2v uses the noisy images alone)
                   (FOV 19, FMD's test FOV, is always excluded from training)
          denoise  --weights WEIGHTS.bin --in IMAGE --out OUT.tif [--baseline BASELINE.tif] [--tile 128]
                   (IMAGE may be a multi-page TIFF stack: OUT.tif is then a stack with the same pages; or a folder:
                    --out and --baseline are then folders, and every image in it is denoised. Frames stream one at a time)
                   [--weights-correlated W2.bin]  (used instead if the image's noise check says correlated)
                   [--vst]  (for models trained with --vst)
                   [--axes TYX|ZYX|TZCYX…]  (the stack's axes when its metadata is missing or wrong; a time-lapse model
                    steps along T with every other axis fixed, refuses a Z-stack, and takes unlabelled planes as T; a
                    z-context model steps along Z, refuses a time-lapse and a single plane, takes unlabelled planes as Z,
                    streams 3 slices at a time and runs the blind z check, warning above 0.10)
                   [--report REPORT.html]  (one self-contained page: input, model, settings, and the residual to look at
                    before measuring; one image or stack, not a folder)
                   Output is float32 TIFF in the input's original intensity units, one page per input page, in order.
          watch    --in FOLDER --out FOLDER --weights WEIGHTS.bin [--weights-correlated W2.bin] [--report]
                   [--poll-ms 2000] [--once]
                   (denoises each image that appears directly in FOLDER (.tif, .tiff, .png, .mrc, in any case) once two
                    polls see the same size and time, skipping hidden, ~ and partial files (.part, .tmp, .crdownload, ...);
                    each output is written to a hidden .dora-partial file in --out and renamed to <stem>_denoised.tif when
                    complete, never over an existing one; --out must be a folder outside FOLDER; --report puts
                    <stem>_denoised_report.html beside each output; --once processes what is there and exits, otherwise
                    Ctrl+C stops it. A writer pausing for longer than two polls, or a network share that reports sizes
                    late, can be read too early: lengthen --poll-ms)
          eval     --weights WEIGHTS.bin --data DIR
                   Per-image PSNR/SSIM of noisy, bilateral and DORA against clean (needs clean images).
          info     --weights WEIGHTS.bin   |   info --default-arch   (prints dilated or unet)
          trace    --weights WEIGHTS.bin --in IMAGE|FOLDER --out DIR [--plane 0]
                   Brick 57: what the network computes, layer by layer, on a plane normalized as denoise normalizes it:
                   DIR/trace.json (input, normalization, noise check, network, every layer's shape) and raw little-endian
                   float32 files (input.f32, layer_NN_NAME.f32 [C, H, W], output.f32, parameters.f32). A folder gives
                   DIR/<file stem>/ per image. Single-plane, unconditioned networks: the dilated one or a convolution U-Net
                   (sides a multiple of 2^depth); NAF, FiLM and multi-frame networks are refused.
          step-time [--naf] [--n2v2-unet] [--runs 5] [--batch 16] [--patch 64] [--frame 512]
                   (median time of one Noise2Void training step of the routed default's U-Net, or its NAF/N2V2 variant, on
                    synthetic patches, and of denoising one frame: brick 50's equal-CPU-time budget)
          init     --out WEIGHTS.bin [--seed 1234] [--n2v2-unet]
                   (the untrained independent-noise U-Net exactly as routed Noise2Void training starts it for that seed;
                    for brick 47's untrained readout: it doesn't denoise)
                   |   info --default-condition   (supervised training's default --condition: none or noise)
                   |   info --default-timelapse   (train --data STACK with no --mode/--frames: none, n2n, frames-3 or skip-centre)
                   |   info --default-volume   (brick 56: train on volumes, per mode: per-slice, or z-context as --frames 3 --along z)
                   |   info --default-n2v-pieces   (bricks 47-52's defaults: unet=residual|n2v2 (for single-frame training; --frames 3
                                  keeps the residual U-Net) replacement=neighbour|median ema=off|D blocks=conv|naf)
          bench    [--quick] [--json OUT.json]
                   Timings: denoise a frame and one training step, for both architectures (see PerformanceBench).
          bench --roofline [--json OUT.json]
                   This CPU's measured peaks (mul+add and FMA at 256/512 bits, read bandwidth per cache level), each
                   convolution kernel's GFLOP/s and bytes against them, and where a stack run's time goes (~1 min).
          (any command) [--errors-to-stdout]  (error messages on standard output, for callers that read only that, such
                   as Fiji's exec(); tools/fiji/DORA_Denoise.ijm passes it)
          diagnose --in IMAGE [--axes ZYX…]
                   Does the image's noise look independent between pixels, as Noise2Void assumes? (no ground truth needed)
                   On a volume (Z, or unlabelled planes) also the blind z check: the noise one slice apart at the same pixel.
          pair-check --first A.tif --second B.tif --weights WEIGHTS.bin [--weights-correlated W2.bin] [--vst]
                   [--compare X.tif,Y.tif]  (other tools' outputs for A, e.g. a Fiji or napari result, ranked too)
                   Is DORA's result better than the bilateral filter's and the raw image's, without ground truth? Needs two
                   captures of the same still field (A is denoised, B is the reference, its noise counted out). Prints
                   each method's estimated error with error bars, which orderings are clear, the shift and brightness
                   change between the captures (warned from 0.5 px and 2%; refused past 8 px), and the caveats.
          stack-check [--root data/ext] [--dataset NAME]
                   Check every downloaded stack dataset (3D, time-lapse, multichannel, raw SIM) against its published
                   counts and declared axes, and that each clean partner matches its noisy file. Exit 1 on any disagreement.
          stack-info --in FILE.tif|FILE.mrc [--axes TZCYX]
                   What a stack holds: format (TIFF, BigTIFF, MRC), axes, shape and plane size, from its metadata.
          stack-export --dataset mdc25-tribolium-2d|mdc25-planaria-2d|biosr-ccps-2d|biosr-microtubules-2d [--root data/ext]
                   Write a derived 2D set from its downloaded stack set (the scoreboard's splits, brick 38); then train
                   --ext and ext-eval take it like a downloaded set.
          noise-residual (--dataset NAME [--root data/ext] | --fmd data/fmd | --stack LOW.tif --reference HIGH.tif
                    [--frames 24] [--offset dt,dx,dy]) [--only PREFIX]
                   The real noise correlation of a set's test pairs, per axis and region (background, interiors, edges),
                   from (noisy - matched reference) / sqrt(reference); next to the blind check's verdicts on the same images.
          noise-residual --along z (--dataset NAME [--root data/ext] [--split train|test] | --stack LOW.tif --reference
                    HIGH.tif [--axes ZYX]) [--only PREFIX]
                   Brick 55: the reference-based rho_z of volumes (the largest |correlation| between a slice's residual and
                   the next slice's over the 13 offsets |dx|+|dy| <= 2), per region; brick 56's guard reads the background
                   region of the training split against 0.10. The blind z check's median over the same volumes beside it.
          overlap-audit --dataset NAME [--root data/ext] [--show 20|all]
                   Brick 55: which test patches of a derived set share voxels with its training-split patches (at least two
                   bit-identical 16-voxel runs along x at one offset, runs of one value excluded).
          seq-eval --stack LOW.tif --reference HIGH.tif --frames A-B [--weights W.bin [--label TEXT]] [--per-frame FILE.tsv]
                   A time-lapse block against its frame-aligned high-SNR movie (brick 40), frame by frame with CARE's
                   protocol, the block a standalone sequence (reflected at its ends): PSNR, SSIM, PSNR on the pixels that
                   change most (dynamic: |S_t - (S_t-1 + S_t+1)/2|; steady: |S_t - S_t-1| + |S_t - S_t+1|; top 10%,
                   S = sqrt(max(blurred reference, 0))) and brick 32's fidelity, for the noisy input and the model.
          seq-diagnose --stack LOW.tif --reference HIGH.tif --frames A-B --weights W1.bin,W2.bin,... --labels L1,L2,...
                   Post-hoc checks of brick 40's guards (not part of its reading): how much real change its masks hold
                   (low- vs high-SNR signed changes), the share of real transients and motion each model keeps relative
                   to the raw frames, time-averaged fidelity, gain jitter and flicker over the block, tile-trace correlation.
          fmd-export --root data/fmd --out DIR
                   FMD for other tools: DORA's default training frames (4 raw per FOV, never FOV 19) to DIR/train/low_SNR,
                   test_mix raw to DIR/test/low_SNR, float32 TIFF; score their outputs with fmd-eval --predictions.
          ext-check [--root data/ext]
                   Verify the public paired datasets from tools/fetch_ext.sh: counts, pairing, decoding, brightness.
          fidelity (--dataset NAME [--root data/ext] | --fmd data/fmd [--level raw]) (--weights W.bin | --predictions DIR [--label TEXT])
                   [--sweep [--precision-target P]]   (brick 51: the spot curve at k = 2-10, chance from toroidal shifts, M1, M2)
                   What scientists measure, vs the high-SNR reference: are regional intensities still proportional
                   (slope 1.00) and how far off (ratio error), and are spots kept (found) and not invented (real)?
          ext-eval --dataset NAME (--weights WEIGHTS.bin | --predictions DIR [--label TEXT]) [--root data/ext] [--precise]
                   [--split test|validation --seed S]  (validation: the training images a run with seed S held out)
                   Score a model, or another tool's outputs (DIR/<test file name>), on an external set's test images with
                   CARE's protocol: reference normalized by its 0.1-99.9 percentiles, outputs matched by least squares.
          z-eval --dataset NAME --weights W.bin [--weights-correlated C.bin] [--root data/ext] [--split test|validation --seed S]
                   [--scores SLICES.tsv] [--patches PATCHES.tsv]
                   Brick 56: score a per-slice or z-context model on a derived set's 3D patches, each denoised as denoise
                   denoises a volume; every slice with CARE's protocol, the end slices (z = 0 and the last) and z-flicker.
          fmd-check --root data/fmd
                   Verify a downloaded FMD dataset: structure, test_mix, and no train/test leakage.
          harm-eval --root data/fmd --level avg8 --bundled B.bin --default W1.bin[+W2.bin] [--own W1.bin[+W2.bin]]
                   [--adapt-steps 20] [--threshold T]
                   Does DORA make cleaner images worse? (brick 44, pre-registered) Four paths on one test_mix level: A1 the
                   bundled model, A2 the routed default, A3 the app's Adapt to sample on each image (from the bundled
                   model), A4 a default trained on that level (--own); each image's change against the untouched input,
                   harmed images, the no-harm rule, brightness against the truth; with --threshold, the clean-input warning.
          harm-eval --root data/fmd --validation-seed 2026 --default W1.bin[+W2.bin] --choose-threshold
                   The warning's threshold, from FMD's validation plan only (never test_mix): fires on at most 10% of raw images.
          blend-eval --root data/fmd --validation-seed 2026 --bundled B.bin --default W1.bin[+W2.bin]
                   --own-pattern runs/b44/own_{level}.bin [--adapt-steps 20]
                   Q3 (gate 45, pre-registered): part A's four paths with the posterior blend's eight arms on FMD's
                   validation plan at every level (never test_mix): the guard, every arm's cells, the chosen arm, and the
                   trust map's threshold. ({level} becomes avg2..avg16; a .correlated.bin beside it joins as the pair.)
                   With --noise-readout instead (post hoc, the Q3b note): the noise variance against FMD's truth and
                   N1's and N2's estimates of it, per level, modality and the network the routed default picks.
          blend-eval --root data/fmd --validation-seed 2026 --noise-guard
                   Q3b's estimator guard (gate 54, pre-registered; no model): N3's noise SD against FMD's truth per level,
                   modality and the noise check's network; the band at raw and avg2, the per-modality means, the verdict.
          blend-eval --root data/fmd --level avg8 --bundled B.bin --default W1.bin[+W2.bin] [--own-pattern P]
                   --arm N2,k9,smooth --tau T
                   The chosen arm on one test_mix level: bars 1 and 2 per path, networks and modalities, the trust map.
          blend-eval --q3b ... (as above, --default and --own-pattern naming A2' and A4', today's default retrained)
                   Q3b (gate 54, pre-registered): its two arms (N3,k9,smooth and N4,k9,smooth). With --validation-seed: the
                   selection, tau and the diagnostic warning's tau'; with --level --arm --tau --warning-tau: one test_mix
                   level, plus brightness, the warning's counts and N3's noise SD against the measured, all reported only.
          seed-bootstrap --set NAME --dora S1.tsv,S2.tsv,S3.tsv --n2v ... --n2v2 ...
                   The three-seed scoreboard's reading for one set (brick 44, pre-registered): per-image scores from
                   fmd-eval/ext-eval --scores, one file per seed; DORA against the better CAREamics variant, the two-level
                   paired bootstrap and the seed-level t interval, the reading on the wider of the two.
          pair-eval --root data/fmd --models NAME=W.bin[+W2.bin],... [--per-pair]
                   The two-capture check against ground truth on FMD's FOV 19 raw captures (brick 43, pre-registered):
                   pairs (0, 1) … (8, 9) per category, truth from the other 48 captures; raw and bilateral always, then
                   each model (W2: a routed pair's correlated-noise network). Prints the three rules and the verdict.
          fmd-eval  --weights WEIGHTS.bin --root data/fmd [--levels raw,avg2,...] [--per-image] [--precise]
                   [--predictions DIR [--label TEXT]]  (instead of --weights: score another tool's outputs on test_mix raw,
                    DIR/<test image name>.tif in 8-bit units, clipped to 0-255 like DORA's)
                   [--validation-seed S]  (score the FOVs a training run with --seed S held out, one frame each, not test_mix)
                   [--sigma-scale K]  (noise-conditioned models: tell them K × each image's measured noise σ)
                   [--weights-correlated W2.bin]  (images whose noise check says correlated go to W2 instead)
                   [--weights-clean W2.bin --noise-threshold S]  (images with noise σ ≤ S go to W2 instead)
          fmd-route --weights A.bin --weights-clean B.bin --root data/fmd [--seed 2026]
                   Chooses the noise threshold for --weights-clean on the validation FOVs of a training run (never test_mix).
                   [--vst]  (for models trained with --vst)
                   PSNR/SSIM (8-bit scale) on FMD's held-out test_mix: noisy vs bilateral vs DORA, per microscope type.
          fmd-noise --root data/fmd [--levels raw,avg2,...]
                   How correlated test_mix's real noise is between neighbouring pixels (Noise2Void assumes 0).
          fmd-diagnose --root data/fmd [--levels raw] [--validation-seed S] [--choose-threshold]
                   Checks `diagnose` (noisy image only) against fmd-noise's ground truth; exit 1 on any disagreement.
        """;

    /// <summary>Entry point: <c>dora-bio &lt;command&gt; [--option value]…</c>.</summary>
    /// <returns>0 on success, 1 for usage (no arguments), 2 for a user-facing error (bad option, missing or unsupported file).</returns>
    /// <remarks>
    /// Expected failures (bad input) print one "error: …" line instead of a stack trace. Anything else is a bug and
    /// is allowed to crash loudly. Numbers are parsed and printed with the invariant culture, so a German-locale
    /// machine still reads "0.001" correctly.
    /// </remarks>
    public static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 1 : 0;
        }

        // --errors-to-stdout: for callers that read only standard output, such as Fiji's exec() (tools/fiji/DORA_Denoise.ijm).
        bool errorsToStdout = args.Contains("--errors-to-stdout");
        try
        {
            var options = Options.Parse(args.Skip(1));
            options.RejectUnknown();
            return args[0] switch
            {
                "synth" => Synth(options),
                "train" => Train(options),
                "denoise" => Denoise(options),
                "watch" => Watch(options),
                "eval" => Eval(options),
                "info" => Info(options),
                "trace" => TraceCommand(options),
                "init" => Init(options),
                "step-time" => StepTime(options),
                "fmd-check" => FmdCheck(options),
                "ext-check" => ExtCheck(options),
                "stack-check" => StackCheck(options),
                "stack-info" => StackInfo(options),
                "stack-export" => StackExport(options),
                "fmd-export" => FmdExportCommand(options),
                "noise-residual" => NoiseResidualCommand(options),
                "overlap-audit" => OverlapAuditCommand(options),
                "seq-eval" => SeqEval(options),
                "seq-diagnose" => SeqDiagnose(options),
                "ext-eval" => ExtEval(options),
                "z-eval" => ZEval(options),
                "fidelity" => FidelityCommand(options),
                "fmd-eval" => FmdEval(options),
                "fmd-noise" => FmdNoise(options),
                "fmd-diagnose" => FmdDiagnose(options),
                "fmd-route" => FmdRoute(options),
                "diagnose" => Diagnose(options),
                "pair-check" => PairCheckCommand(options),
                "pair-eval" => PairEvalCommand(options),
                "harm-eval" => HarmEvalCommand(options),
                "blend-eval" => BlendEvalCommand(options),
                "seed-bootstrap" => SeedBootstrapCommand(options),
                "bench" => Bench(options),
                _ => throw new ArgumentException($"Unknown command '{args[0]}'."),
            };
        }
        catch (Exception e) when (e is ArgumentException or FileNotFoundException or DirectoryNotFoundException
                                       or InvalidDataException or NotSupportedException or FormatException)
        {
            (errorsToStdout ? Console.Out : Console.Error).WriteLine($"error: {e.Message}");
            return 2;
        }
    }

    /// <summary>
    /// <c>synth</c>: writes noisy (uint16) and clean (float32) TIFF pairs in the noisy/ + clean/ layout that
    /// <see cref="DatasetLoader"/> reads. Each frame uses seed + 7919·i, so frames differ but the set is reproducible.
    /// </summary>
    private static int Synth(Options o)
    {
        string outDir = o.Required("out");
        int count = o.Int("count", 8), size = o.Int("size", 256), seed = o.Int("seed", 1);
        int width = o.Int("width", size), height = o.Int("height", size);
        var synthOptions = new SyntheticOptions
        {
            PeakPhotons = o.Double("peak", 25),
            Cells = o.Int("cells", 6),
            Filaments = o.Int("filaments", 10),
            Puncta = o.Int("puncta", 40),
        };
        if (synthOptions.Cells < 0 || synthOptions.Filaments < 0 || synthOptions.Puncta < 0)
            throw new ArgumentException("--cells, --filaments and --puncta must be 0 or more.");
        if (o.Has("pair"))
        {
            // Two captures of one still scene (brick 43's pair-check); --drift moves the second capture's scene right by
            // that many pixels, any real value, rendered at the moved positions (stage drift).
            double shift = o.Double("drift", 0);
            var (first, second) = SyntheticFluorescence.GeneratePair(width, height, seed, shift, 0, synthOptions);
            Directory.CreateDirectory(outDir);
            File.WriteAllBytes(Path.Combine(outDir, "first.tif"), TiffCodec.Encode(first.Noisy, TiffSampleType.UInt16));
            File.WriteAllBytes(Path.Combine(outDir, "second.tif"), TiffCodec.Encode(second.Noisy, TiffSampleType.UInt16));
            File.WriteAllBytes(Path.Combine(outDir, "clean.tif"), TiffCodec.Encode(first.Clean, TiffSampleType.Float32));
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"📷 wrote two captures of one {width}×{height} scene (the second's moved {shift:0.###} px right) and the first's truth to {outDir}"));
            return 0;
        }
        if (o.Has("noise-pair"))
        {
            // Matched pairs (brick 57): one scene, the same innovations, independent and AR(1)-correlated noise.
            double rhoX = o.Double("rho-x", 0), rhoY = o.Double("rho-y", rhoX);
            if (!(rhoX >= 0 && rhoX < 1) || !(rhoY >= 0 && rhoY < 1)) throw new ArgumentException("--rho-x and --rho-y must lie in [0, 1).");
            foreach (var folder in new[] { "independent", "correlated", "clean" }) Directory.CreateDirectory(Path.Combine(outDir, folder));
            for (int i = 0; i < count; i++)
            {
                var pair = SyntheticFluorescence.GenerateNoisePair(width, height, seed + 7919 * i, rhoX, rhoY, synthOptions);
                string name = $"pair_{i:D3}.tif";
                File.WriteAllBytes(Path.Combine(outDir, "independent", name), TiffCodec.Encode(pair.Independent.Noisy, TiffSampleType.Float32));
                File.WriteAllBytes(Path.Combine(outDir, "correlated", name), TiffCodec.Encode(pair.Correlated.Noisy, TiffSampleType.Float32));
                File.WriteAllBytes(Path.Combine(outDir, "clean", name), TiffCodec.Encode(pair.Independent.Clean, TiffSampleType.Float32));
            }
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"🧪 wrote {count} synthetic {width}×{height} scene(s), each with independent and correlated noise (rho {rhoX:0.###} along x, {rhoY:0.###} along y), to {outDir}"));
            return 0;
        }
        Directory.CreateDirectory(Path.Combine(outDir, "noisy"));
        Directory.CreateDirectory(Path.Combine(outDir, "clean"));
        if (o.Has("volume"))
        {
            // Volumes (brick 55): a still scene, every slice with its own Poisson-like noise, correlated along Z by --rho-z
            // (AR(1)) and along x by --rho-x; float32, labelled Z in an ImageJ header.
            int slices = o.Int("volume", 16);
            double rhoZ = o.Double("rho-z", 0), rhoX = o.Double("rho-x", 0);
            if (slices < 1) throw new ArgumentException("--volume must be at least 1.");
            if (!(Math.Abs(rhoZ) < 1) || !(Math.Abs(rhoX) < 1)) throw new ArgumentException("--rho-z and --rho-x must lie strictly between -1 and 1.");
            var tags = new TiffPageTags { Description = $"ImageJ=1.54f\nimages={slices}\nslices={slices}\n" };
            for (int i = 0; i < count; i++)
            {
                var volume = SyntheticFluorescence.GenerateAxialVolume(width, height, slices, seed + 7919 * i, rhoZ, rhoX, synthOptions);
                string name = $"vol_{i:D3}.tif";
                File.WriteAllBytes(Path.Combine(outDir, "noisy", name), TiffCodec.EncodeStack(volume.Select(f => f.Noisy).ToList(), TiffSampleType.Float32, tags: tags));
                File.WriteAllBytes(Path.Combine(outDir, "clean", name), TiffCodec.EncodeStack(volume.Select(f => f.Clean).ToList(), TiffSampleType.Float32, tags: tags));
            }
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"🧊 wrote {count} synthetic volume(s) of {slices} {width}×{height} slices (noise correlated {rhoZ:0.###} along Z and {rhoX:0.###} along x) to {outDir}"));
            return 0;
        }
        if (o.Has("sequence"))
        {
            // Time-lapses (brick 39): one scene per sequence, every frame with its own noise, the scene drifting right.
            int frames = o.Int("sequence", 8), drift = o.Int("drift", 0);
            if (frames < 1) throw new ArgumentException("--sequence must be at least 1.");
            if (drift < 0) throw new ArgumentException("--drift must be 0 or more.");
            for (int i = 0; i < count; i++)
            {
                var sequence = SyntheticFluorescence.GenerateSequence(width, height, frames, seed + 7919 * i, drift, synthOptions);
                string name = $"seq_{i:D3}.tif";
                File.WriteAllBytes(Path.Combine(outDir, "noisy", name), TiffCodec.EncodeStack(sequence.Select(f => f.Noisy).ToList(), TiffSampleType.UInt16));
                File.WriteAllBytes(Path.Combine(outDir, "clean", name), TiffCodec.EncodeStack(sequence.Select(f => f.Clean).ToList(), TiffSampleType.Float32));
            }
            Console.WriteLine($"🎞 wrote {count} synthetic time-lapse(s) of {frames} {width}×{height} frames (drift {drift} px/frame, peak {synthOptions.PeakPhotons} photons) to {outDir}");
            return 0;
        }

        var noisyFrames = new List<GrayImage>();
        for (int i = 0; i < count; i++)
        {
            var frame = SyntheticFluorescence.Generate(width, height, seed + 7919 * i, synthOptions);
            string name = $"synthetic_{i:D3}.tif";
            File.WriteAllBytes(Path.Combine(outDir, "noisy", name), TiffCodec.Encode(frame.Noisy, TiffSampleType.UInt16));
            File.WriteAllBytes(Path.Combine(outDir, "clean", name), TiffCodec.Encode(frame.Clean, TiffSampleType.Float32));
            noisyFrames.Add(frame.Noisy);
        }
        if (o.StringOrNull("stack") is { } stackPath)
        {
            File.WriteAllBytes(stackPath, TiffCodec.EncodeStack(noisyFrames, TiffSampleType.UInt16));
            Console.WriteLine($"🗂 wrote the {count} noisy frames as one {count}-page stack: {stackPath}");
        }
        Console.WriteLine($"🧪 wrote {count} synthetic {width}×{height} frames (peak {synthOptions.PeakPhotons} photons) to {outDir}");
        return 0;
    }

    /// <summary>
    /// <c>train</c>: loads a dataset folder and trains through <see cref="TrainingJob"/>, which handles journaling and
    /// best-weight checkpointing. Mode defaults to supervised only when every image has a clean partner.
    /// <c>--init</c> fine-tunes existing weights instead of starting from a fresh network.
    /// </summary>
    private static int Train(Options o)
    {
        // The recipe, routing and mode decisions live in Pipeline.Train (brick 41), which the Godot app calls too; an
        // option left out is null here, which takes the same default as before.
        Pipeline.Train(new TrainRequest
        {
            Data = o.StringOrNull("data"),
            Ext = o.StringOrNull("ext"),
            Out = o.Required("out"),
            OutCorrelated = o.StringOrNull("out-correlated"),
            Journey = o.StringOrNull("journey"),
            Describe = o.StringOrNull("describe"),
            SaveLast = o.StringOrNull("save-last"),
            Mode = o.StringOrNull("mode"),
            Frames = o.IntOrNull("frames"),
            Along = o.StringOrNull("along"),
            FrameRange = o.StringOrNull("frame-range") is { } fr ? FrameRange.Parse(fr) : null,
            ValidationRange = o.StringOrNull("validation-range") is { } vr ? FrameRange.Parse(vr) : null,
            FrameBlock = o.IntOrNull("frame-block"),
            Axes = o.StringOrNull("axes"),
            Vst = o.Has("vst"),
            FmdFrames = o.IntOrNull("fmd-frames"),
            FmdLevels = o.StringOrNull("fmd-levels"),
            FmdCategories = o.StringOrNull("fmd-categories"),
            Epochs = o.IntOrNull("epochs"),
            Steps = o.IntOrNull("steps"),
            Batch = o.IntOrNull("batch"),
            Augment = o.StringOrNull("augment"),
            Patch = o.IntOrNull("patch"),
            MaskRatio = o.DoubleOrNull("mask-ratio"),
            Replacement = o.StringOrNull("replacement"),
            Ema = o.DoubleOrNull("ema"),
            N2v2Unet = UNetChoice(o),
            Naf = o.Has("naf") ? true : null,
            StepsIndependent = o.IntOrNull("steps-independent"),
            LearningRate = o.DoubleOrNull("lr"),
            Seed = o.IntOrNull("seed"),
            Patience = o.IntOrNull("patience"),
            Select = o.StringOrNull("select"),
            Keep = o.StringOrNull("keep"),
            Route = o.StringOrNull("route"),
            Init = o.StringOrNull("init"),
            Arch = o.StringOrNull("arch"),
            Features = o.IntOrNull("features"),
            Depth = o.IntOrNull("depth"),
            Condition = o.StringOrNull("condition"),
            Struct = o.StringOrNull("struct"),
            Footprint = o.StringOrNull("footprint"),
            Subset = o.StringOrNull("subset"),
        }, Console.WriteLine);
        return 0;
    }

    /// <summary>
    /// <c>denoise</c>: normalize, denoise with tiled inference, then map back to the input's own intensity units and
    /// write float32 TIFF. Writing float rather than 16-bit keeps sub-count precision, which downstream intensity
    /// measurements need. <c>--baseline</c> also writes the bilateral result for comparison.
    /// <para>
    /// The input can be one image, a multi-page TIFF stack (the output is a stack with the same pages), or a folder
    /// (every image in it, written to the <c>--out</c> folder under the same names). Stacks and folders stream one frame
    /// at a time through <see cref="BatchDenoising"/>, so memory stays at one frame's worth whatever their length; every
    /// frame goes through the same <see cref="FrameDenoiser"/> as a single image, so it comes out identical.
    /// </para>
    /// </summary>
    private static int Denoise(Options o)
    {
        Pipeline.Denoise(new DenoiseRequest
        {
            Input = o.Required("in"),
            Output = o.Required("out"),
            Weights = o.Required("weights"),
            CorrelatedWeights = o.StringOrNull("weights-correlated"),
            Baseline = o.StringOrNull("baseline"),
            Axes = o.StringOrNull("axes"),
            Vst = o.Has("vst"),
            TileCore = o.Int("tile", TiledInference.DefaultTileCore),
            Report = o.StringOrNull("report"),
        }, Console.WriteLine);
        return 0;
    }

    /// <summary>
    /// <c>watch</c> (brick 53): a watch folder. The models load once; every finished file goes through the same pipeline
    /// as <c>denoise</c>; Ctrl+C or SIGTERM stops it within a tile, leaving no partial output.
    /// </summary>
    private static int Watch(Options o)
    {
        string input = o.Required("in"), output = o.Required("out");
        if (WatchFolder.Refusal(input, output) is { } refusal) throw new ArgumentException(refusal);
        var model = LoadedModel.Load(o.Required("weights"));
        var correlated = o.StringOrNull("weights-correlated") is { } c ? LoadedModel.Load(c) : null;
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        using var onTerm = TryRegisterSigterm(stop);
        try
        {
            WatchFolder.Run(new WatchRequest
            {
                Input = input, Output = output, Model = model, CorrelatedModel = correlated, Report = o.Has("report"),
                PollMilliseconds = o.Int("poll-ms", WatchFolder.DefaultPollMilliseconds), Once = o.Has("once"),
            }, Console.WriteLine, stop.Token);
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
        return 0;
    }

    /// <summary>SIGTERM (a service manager's stop) cancels like Ctrl+C, where the platform lets a process handle it.</summary>
    private static IDisposable? TryRegisterSigterm(CancellationTokenSource stop)
    {
        try
        {
            return System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, ctx =>
            {
                ctx.Cancel = true;
                stop.Cancel();
            });
        }
        catch (PlatformNotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// <c>eval</c>: per-image PSNR/SSIM of noisy, bilateral and DORA against clean. Run it on FOVs the model never
    /// trained on; images from the training set score optimistically.
    /// </summary>
    private static int Eval(Options o)
    {
        var (net, info) = WeightsFile.Load(o.Required("weights"));
        var dataset = DatasetLoader.LoadDirectory(o.Required("data")).Where(d => d.HasClean).ToList();
        if (dataset.Count == 0) throw new ArgumentException("eval needs clean images (a clean/ or gt/ folder).");

        Console.WriteLine($"🧬 model: {info.Provenance}");
        Console.WriteLine($"{"image",-28} {"noisy",14} {"bilateral",14} {"DORA",14}   (PSNR dB / SSIM)");
        double[] totals = new double[6];
        foreach (var pair in dataset)
        {
            var clean = pair.Clean!;
            var bilateral = BilateralBaseline.FilterAuto(pair.Noisy);
            var dora = TiledInference.Denoise(net, pair.Noisy);
            double[] row =
            [
                Metrics.Psnr(pair.Noisy.Pixels, clean.Pixels), Metrics.Ssim(pair.Noisy, clean),
                Metrics.Psnr(bilateral.Pixels, clean.Pixels), Metrics.Ssim(bilateral, clean),
                Metrics.Psnr(dora.Pixels, clean.Pixels), Metrics.Ssim(dora, clean),
            ];
            for (int i = 0; i < 6; i++) totals[i] += row[i];
            Console.WriteLine($"{Truncate(pair.Name, 28),-28} {row[0],6:0.00}/{row[1],-6:0.000} {row[2],6:0.00}/{row[3],-6:0.000} {row[4],6:0.00}/{row[5],-6:0.000}");
        }
        var m = totals.Select(t => t / dataset.Count).ToArray();
        Console.WriteLine($"{"mean",-28} {m[0],6:0.00}/{m[1],-6:0.000} {m[2],6:0.00}/{m[3],-6:0.000} {m[4],6:0.00}/{m[5],-6:0.000}");
        Console.WriteLine("Note: images in the training set score optimistically; evaluate on held-out FOVs.");
        return 0;
    }

    /// <summary>
    /// FMD loading options from <c>--fmd-frames</c>, <c>--fmd-levels</c> and <c>--fmd-categories</c>. The test FOV
    /// exclusion is deliberately not exposed: the CLI never trains on FMD's test FOV.
    /// </summary>
    private static FmdOptions FmdOptionsFrom(Options o) => new()
    {
        FramesPerFov = o.Int("fmd-frames", 4),
        NoiseLevels = o.String("fmd-levels", "raw").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        Categories = o.StringOrNull("fmd-categories")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
    };

    /// <summary>
    /// <c>fmd-eval</c>: deterministic benchmark on test_mix (see <see cref="FmdBenchmark"/>). The output is designed to be
    /// pasted verbatim into docs/RESULTS.md, where gate 13 re-runs it and requires an exact match.
    /// </summary>
    private static int FmdEval(Options o)
    {
        if (o.StringOrNull("predictions") is { } predictions) return FmdEvalPredictions(o, predictions);
        var (net, _) = WeightsFile.Load(o.Required("weights"));
        // --weights-correlated: a second model for the images whose noise check says correlated (P3's routed design).
        // --weights-clean + --noise-threshold: a second model for images whose noise σ is at or below the threshold (Q10).
        var correlatedNet = o.StringOrNull("weights-correlated") is { } c ? WeightsFile.Load(c).Net : null;
        var cleanNet = o.StringOrNull("weights-clean") is { } q ? WeightsFile.Load(q).Net : null;
        if (correlatedNet is not null && cleanNet is not null)
            throw new ArgumentException("Use either --weights-correlated or --weights-clean, not both.");
        double noiseThreshold = cleanNet is null ? 0 : o.Double("noise-threshold", double.NaN);
        if (cleanNet is not null && double.IsNaN(noiseThreshold))
            throw new ArgumentException("--weights-clean needs --noise-threshold (dora-bio fmd-route chooses one on validation data).");
        int routed = 0;
        DenoisingNet Pick(GrayImage noisy)
        {
            var second = correlatedNet ?? cleanNet;
            bool useSecond = correlatedNet is not null ? FrameDenoiser.LooksCorrelated(noisy) : cleanNet is not null && NoiseLevelRouter.Sigma(noisy) <= noiseThreshold;
            if (!useSecond) return net;
            routed++;
            return second!;
        }
        string testMix = Path.Combine(o.Required("root"), "test_mix");
        var levels = o.String("levels", "raw").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (o.Has("scores") && levels.Length != 1) throw new ArgumentException("--scores writes one level's per-image scores: give one --levels value.");
        double sigmaScale = o.Double("sigma-scale", 1);
        if (!(sigmaScale > 0)) throw new ArgumentException("--sigma-scale must be positive.");
        int? validationSeed = o.Has("validation-seed") ? o.Int("validation-seed", 0) : null;
        string scope = validationSeed is { } vs ? $"validation (seed {vs})" : "test_mix";
        string scaled = sigmaScale == 1 ? "" : $", condition from {sigmaScale:0.###}× the measured noise σ";
        foreach (string level in levels)
        {
            routed = 0;
            var scores = validationSeed is { } seed
                ? FmdBenchmark.EvaluatePlan(Pick, FmdBenchmark.ValidationPlan(o.Required("root"), seed, [level]), stabilize: o.Has("vst"), sigmaScale: sigmaScale)
                : FmdBenchmark.Evaluate(Pick, testMix, level, stabilize: o.Has("vst"), sigmaScale: sigmaScale);
            Console.WriteLine($"{scope} level {level}: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale{scaled}");
            Console.WriteLine($"{"modality",-10} {"n",3}  {"noisy",-15} {"bilateral",-15} {"DORA",-15}");
            foreach (var (group, count, m) in FmdBenchmark.Summarize(scores))
                Console.WriteLine($"{group,-10} {count,3}  {m.NoisyPsnr,6:0.00} / {m.NoisySsim:0.000}  {m.BilateralPsnr,6:0.00} / {m.BilateralSsim:0.000}  {m.DoraPsnr,6:0.00} / {m.DoraSsim:0.000}");
            if (correlatedNet is not null)
                Console.WriteLine($"routed by the noise check: {routed} of {scores.Count} images to the correlated-noise model");
            if (cleanNet is not null)
                Console.WriteLine($"routed by noise level (σ ≤ {noiseThreshold:0.00000}): {routed} of {scores.Count} images to the clean-input model");
            if (o.Has("per-image"))
                foreach (var s in scores)
                    Console.WriteLine($"  {s.Name,-40} {s.NoisyPsnr,6:0.00} {s.BilateralPsnr,6:0.00} {s.DoraPsnr,6:0.00}");
            if (o.Has("precise"))   // for a bar that sits within rounding of the 2-decimal table (Q2's FMD guard)
            {
                var all = FmdBenchmark.Summarize(scores)[^1].Mean;
                Console.WriteLine($"all, unrounded: noisy {all.NoisyPsnr:0.0000} dB, bilateral {all.BilateralPsnr:0.0000} dB, DORA {all.DoraPsnr:0.0000} dB");
            }
            if (o.StringOrNull("scores") is { } tsv) WriteScores(tsv, scores.Select(s => (s.Name, s.NoisyPsnr, s.BilateralPsnr, s.DoraPsnr)));
        }
        return 0;
    }

    /// <summary>
    /// <c>fmd-eval --predictions DIR</c>: another tool's outputs for test_mix raw (named by <see cref="FmdExport.PredictionName"/>),
    /// scored with FMD's protocol and printed in fmd-eval's table (brick 38's scoreboard).
    /// </summary>
    private static int FmdEvalPredictions(Options o, string dir)
    {
        if (o.Has("weights")) throw new ArgumentException("Use either --weights or --predictions, not both.");
        if (o.String("levels", "raw") != "raw") throw new ArgumentException("--predictions scores test_mix raw only.");
        var plan = FmdDataset.PlanTestMix(Path.Combine(o.Required("root"), "test_mix"), "raw");
        var scores = FmdBenchmark.EvaluatePredictions(p => ImageLoader.Load(Path.Combine(dir, FmdExport.PredictionName(p))), plan);
        Console.WriteLine("test_mix level raw: mean PSNR (dB) / SSIM vs ground truth, 8-bit scale");
        Console.WriteLine($"method: {o.String("label", "outputs in " + Path.GetFileName(Path.TrimEndingDirectorySeparator(dir)))}");
        Console.WriteLine($"{"modality",-10} {"n",3}  {"noisy",-15} {"bilateral",-15} {"method",-15}");
        foreach (var (group, count, m) in FmdBenchmark.Summarize(scores))
            Console.WriteLine($"{group,-10} {count,3}  {m.NoisyPsnr,6:0.00} / {m.NoisySsim:0.000}  {m.BilateralPsnr,6:0.00} / {m.BilateralSsim:0.000}  {m.DoraPsnr,6:0.00} / {m.DoraSsim:0.000}");
        if (o.Has("per-image"))
            foreach (var s in scores)
                Console.WriteLine($"  {s.Name,-40} {s.NoisyPsnr,6:0.00} {s.BilateralPsnr,6:0.00} {s.DoraPsnr,6:0.00}");
        if (o.Has("precise"))
        {
            var all = FmdBenchmark.Summarize(scores)[^1].Mean;
            Console.WriteLine($"all, unrounded: noisy {all.NoisyPsnr:0.0000} dB, bilateral {all.BilateralPsnr:0.0000} dB, method {all.DoraPsnr:0.0000} dB");
        }
        if (o.StringOrNull("scores") is { } tsv) WriteScores(tsv, scores.Select(s => (s.Name, s.NoisyPsnr, s.BilateralPsnr, s.DoraPsnr)));
        return 0;
    }

    /// <summary>
    /// <c>noise-residual</c>: the real noise correlation of a set's test pairs per axis and region, from its references
    /// (<see cref="NoiseResidual"/>), next to what the blind check says about the same noisy images. Added after brick 38 for
    /// its Tribolium question; deterministic, so docs/RESULTS.md records it verbatim and gate 38 re-runs it.
    /// </summary>
    private static int NoiseResidualCommand(Options o)
    {
        if (o.StringOrNull("along") is { } along)
        {
            if (along != "z") throw new ArgumentException($"noise-residual --along takes z (the noise one slice apart), not '{along}'.");
            return NoiseResidualAlongZ(o);
        }
        // Each entry loads one (noisy, reference) pair when measured, so only one pair is in memory at a time.
        List<(string Name, Func<(GrayImage Noisy, GrayImage Reference)> Load)> plan;
        string scope;
        if (o.StringOrNull("fmd") is { } fmdRoot)
        {
            plan = FmdDataset.PlanTestMix(Path.Combine(fmdRoot, "test_mix"), "raw")
                .Select(p => (Path.GetFileName(p.NoisyPath), (Func<(GrayImage, GrayImage)>)(() => (ImageLoader.Load(p.NoisyPath), ImageLoader.Load(p.CleanPath))))).ToList();
            scope = "FMD test_mix raw";
        }
        else if (o.StringOrNull("stack") is { } stackPath)
        {
            // A time-lapse and its high-SNR movie (before brick 40): frames sampled evenly over the movie; --offset dt,dx,dy
            // pairs noisy frame t with reference frame t + dt moved by (dx, dy), both cropped to their shared interior.
            string referencePath = o.Required("reference");
            var offset = o.String("offset", "0,0,0").Split(',').Select(v => int.Parse(v.Trim(), CultureInfo.InvariantCulture)).ToArray();
            if (offset.Length != 3) throw new ArgumentException("--offset is dt,dx,dy (three integers).");
            int dt = offset[0], dx = offset[1], dy = offset[2];
            using var probe = ImageStack.Open(stackPath);
            int frames = probe.PlaneCount, samples = Math.Min(o.Int("frames", 24), frames);
            using (var reference = ImageStack.Open(referencePath))
                if (reference.PlaneCount != frames || reference.Width != probe.Width || reference.Height != probe.Height)
                    throw new ArgumentException("The stack and its reference must have the same frames and size.");
            int width = probe.Width - Math.Abs(dx), height = probe.Height - Math.Abs(dy);
            var indices = Enumerable.Range(0, samples).Select(k => (int)((long)k * (frames - 1) / Math.Max(1, samples - 1)))
                .Where(t => t + dt >= 0 && t + dt < frames).Distinct().ToList();
            plan = indices.Select(t => ($"t{t}", (Func<(GrayImage, GrayImage)>)(() =>
            {
                using var noisyStack = ImageStack.Open(stackPath);
                using var referenceStack = ImageStack.Open(referencePath);
                // Reference pixel (x + dx, y + dy) pairs with noisy pixel (x, y); the shared interior drops |dx|, |dy| edges.
                var noisy = noisyStack.ReadPlane(t).Crop(Math.Max(0, -dx), Math.Max(0, -dy), width, height);
                var matched = referenceStack.ReadPlane(t + dt).Crop(Math.Max(0, dx), Math.Max(0, dy), width, height);
                return (noisy, matched);
            }))).ToList();
            scope = $"{Path.GetFileName(stackPath)}, {indices.Count} frames sampled evenly, reference offset dt {dt}, dx {dx}, dy {dy}";
        }
        else
        {
            var dataset = ExtDatasets.Get(o.Required("dataset"));
            plan = ExtDatasets.PlanPairs(o.String("root", "data/ext"), dataset, ExtSplit.Test)
                .Select(p => (Path.GetFileName(p.NoisyPath), (Func<(GrayImage, GrayImage)>)(() => (ImageLoader.Load(p.NoisyPath), ImageLoader.Load(p.CleanPath))))).ToList();
            scope = $"{dataset.Name} test";
        }
        if (o.StringOrNull("only") is { } prefix)
        {
            plan = plan.Where(p => p.Name.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            scope += $" ({prefix}*)";
        }
        if (plan.Count == 0) throw new ArgumentException("No pairs to measure.");
        int called = 0, judged = 0;
        var right = new List<double>();
        var down = new List<double>();
        IEnumerable<(GrayImage, GrayImage)> Pairs()
        {
            foreach (var p in plan)
            {
                var (noisy, referenceImage) = p.Load();
                try
                {
                    var d = NoiseDiagnostics.Diagnose(noisy);
                    judged++;
                    if (d.Correlated) called++;
                    right.Add(d.Right1);
                    down.Add(d.Down1);
                }
                catch (ArgumentException) { }   // too few flat tiles to judge
                yield return (noisy, referenceImage);
            }
        }
        var rows = NoiseResidual.Measure(Pairs());
        Console.WriteLine($"{scope}, {plan.Count} pairs: correlation of the noise residual (noisy − matched reference) / √reference with a neighbour");
        Console.WriteLine($"{"region",-11} {"pixels",10}  {"right 1",7} {"down 1",7} {"right 2",7} {"down 2",7}");
        foreach (var r in rows)
            Console.WriteLine($"{r.Region,-11} {r.Pixels,10}  {r.Right1,7:0.000} {r.Down1,7:0.000} {r.Right2,7:0.000} {r.Down2,7:0.000}");
        static double Median(List<double> v) { if (v.Count == 0) return double.NaN; v.Sort(); return v[v.Count / 2]; }
        Console.WriteLine($"blind check (noisy image only, threshold {NoiseDiagnostics.CorrelatedThreshold:0.00}): {called} of {judged} judged images called correlated " +
                          $"({plan.Count - judged} too small to judge); median estimate right 1 {Median(right):0.000}, down 1 {Median(down):0.000}");
        return 0;
    }

    /// <summary><c>fmd-export</c>: FMD's training frames and test_mix raw in the external sets' layout (<see cref="FmdExport"/>).</summary>
    private static int FmdExportCommand(Options o)
    {
        string outDir = o.Required("out");
        var (train, test) = FmdExport.Export(o.Required("root"), outDir);
        Console.WriteLine($"FMD exported to {outDir}: {train} training frames (train/low_SNR), {test} test images (test/low_SNR)");
        return 0;
    }

    /// <summary><c>stack-export</c>: a derived 2D set from its stack set (<see cref="ExtDerived"/>).</summary>
    private static int StackExport(Options o)
    {
        string root = o.String("root", "data/ext");
        var dataset = ExtDatasets.Get(o.Required("dataset"));
        var (train, test) = ExtDerived.Export(root, dataset);
        Console.WriteLine($"{dataset.Name} (from {dataset.Source}): {train} training and {test} test planes in {Path.Combine(root, dataset.Name)}");
        return 0;
    }

    /// <summary>
    /// <c>fmd-noise</c>: correlation of test_mix's real noise between neighbouring pixels, per microscope type (see
    /// <see cref="FmdBenchmark.NoiseCorrelation"/>). Like fmd-eval, the output is recorded verbatim in docs/RESULTS.md
    /// and re-checked by gate 13.
    /// </summary>
    private static int FmdNoise(Options o)
    {
        string testMix = Path.Combine(o.Required("root"), "test_mix");
        var levels = o.String("levels", "raw").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string level in levels)
        {
            Console.WriteLine($"test_mix level {level}: correlation of the noise (noisy - ground truth) with a neighbour, mean over images");
            Console.WriteLine($"{"modality",-10} {"n",3}  {"right 1",7} {"down 1",7} {"right 2",7}  {"noise SD",8}");
            foreach (var (group, count, m) in FmdBenchmark.SummarizeNoise(FmdBenchmark.MeasureNoise(testMix, level)))
                Console.WriteLine($"{group,-10} {count,3}  {m.Right1,7:0.000} {m.Down1,7:0.000} {m.Right2,7:0.000}  {m.NoiseSd,8:0.00}");
        }
        return 0;
    }

    /// <summary>
    /// <c>fmd-check</c>: structure of every category and of test_mix, plus the leakage guard. Every test_mix
    /// ground truth must equal its category's FOV 19 ground truth pixel for pixel, and the default training plan
    /// must contain no FOV 19 file. Exit 1 on any problem (used by bricks.sh gate 12).
    /// </summary>
    private static int FmdCheck(Options o)
    {
        var (problems, summary) = FmdDataset.Verify(o.Required("root"));
        foreach (string p in problems) Console.WriteLine($"✗ {p}");
        if (problems.Count > 0) return 1;
        Console.WriteLine($"✓ {summary}");
        return 0;
    }

    /// <summary>
    /// <c>bench</c>: <see cref="PerformanceBench.Run"/>, printed as a table and optionally written as JSON
    /// (schema 2, checked by tools/ci/check_bench.py; gate 24 compares it with tools/ci/perf_budget.json).
    /// </summary>
    private static int Bench(Options o)
    {
        if (o.Has("roofline")) return BenchRoofline(o);
        bool quick = o.Has("quick");
        var timings = PerformanceBench.Run(quick);
        Console.WriteLine($"{"operation",-22} {"architecture",-12} {"kernels",-10} {"detail",-20} {"median s",9} {"min s",9}");
        foreach (var t in timings)
            Console.WriteLine($"{t.Name,-22} {t.Architecture,-12} {t.Kernels,-10} {t.Detail,-20} {t.MedianSeconds,9:0.0000} {t.MinSeconds,9:0.0000}");

        if (o.StringOrNull("json") is { } path)
        {
            var report = new Dictionary<string, object>
            {
                ["schema"] = 2,
                ["model_version"] = WeightsFile.ModelVersion,
                ["quick"] = quick,
                ["machine"] = new Dictionary<string, object>
                {
                    ["cores"] = Environment.ProcessorCount,
                    ["simd_floats"] = System.Numerics.Vector<float>.Count,
                    ["simd_accelerated"] = System.Numerics.Vector.IsHardwareAccelerated,
                    ["os"] = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                    ["dotnet"] = Environment.Version.ToString(),
                },
                ["timings"] = timings.Select(t => new Dictionary<string, object>
                {
                    ["name"] = t.Name, ["architecture"] = t.Architecture, ["detail"] = t.Detail,
                    ["median_seconds"] = t.MedianSeconds, ["min_seconds"] = t.MinSeconds, ["runs"] = t.Runs, ["kernels"] = t.Kernels,
                }).ToList(),
            };
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(report, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"📝 {path}");
        }
        return 0;
    }

    /// <summary><c>diagnose</c>: the noise check for one image, from the noisy image alone.</summary>
    /// <summary>
    /// <c>pair-check</c> (brick 43): ranks raw, the bilateral filter, DORA and any <c>--compare</c> outputs on two captures
    /// of one still field, without ground truth (<see cref="PairCheck"/>). DORA runs exactly as <c>denoise</c> does
    /// (routing, <c>--vst</c>); PSNR is quoted on the first capture's 0.1–99.9% percentile range.
    /// </summary>
    private static int PairCheckCommand(Options o)
    {
        var first = SinglePlane(o.Required("first"));
        var second = SinglePlane(o.Required("second"));
        var (net, _) = WeightsFile.Load(o.Required("weights"));
        var correlated = o.StringOrNull("weights-correlated") is { } c ? WeightsFile.Load(c).Net : null;
        var frame = new FrameDenoiser(net, correlated, o.Has("vst")).Denoise(first, withBaseline: true);
        var outputs = new List<(string Method, GrayImage Output)> { ("raw", first), ("bilateral", frame.Baseline!), ("DORA", frame.Output) };
        foreach (string path in (o.StringOrNull("compare") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            outputs.Add((Path.GetFileNameWithoutExtension(path), SinglePlane(path)));
        NoiseDiagnosis? noise = null;
        try { noise = NoiseDiagnostics.Diagnose(first); } catch (ArgumentException) { }   // too few flat tiles to judge
        var result = PairCheck.Check(first, second, outputs, noise);
        var map = Normalization.FromPercentiles(first.Pixels);
        foreach (string line in PairCheck.Describe(result, map.Scale,
                     string.Create(CultureInfo.InvariantCulture, $"the first capture's 0.1–99.9% range, {map.Low:G5}–{map.High:G5}")))
            Console.WriteLine(line);
        if (frame.UsedCorrelatedModel) Console.WriteLine("DORA: the noise check routed the first capture to the correlated-noise network");
        return 0;
    }

    /// <summary>One image for <c>pair-check</c>: a stack is refused (no silent first page; brick 41's rule).</summary>
    private static GrayImage SinglePlane(string path)
    {
        var planes = DatasetLoader.Planes(path);
        if (planes.Count != 1)
            throw new ArgumentException($"{Path.GetFileName(path)} has {planes.Count} planes; pair-check takes one plane per file " +
                                        "(save each capture on its own, e.g. Fiji's Image › Duplicate… of one frame).");
        return planes[0];
    }

    /// <summary>
    /// <c>pair-eval</c> (brick 43): <see cref="PairBenchmark"/> on FMD with raw, bilateral and the <c>--models</c> list
    /// (<c>name=weights.bin</c>, or <c>name=independent.bin+correlated.bin</c> for a routed pair). The output is recorded
    /// verbatim in docs/RESULTS.md and re-checked by gate 43.
    /// </summary>
    private static int PairEvalCommand(Options o)
    {
        var methods = new List<PairMethod>
        {
            new("raw", raw => raw),
            new("bilateral", raw =>
            {
                var map = Normalization.FromPercentiles(raw.Pixels);
                return Normalization.Invert(BilateralBaseline.FilterAuto(Normalization.Apply(raw, map)), map);
            }),
        };
        foreach (string spec in o.Required("models").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = spec.IndexOf('=');
            if (eq <= 0 || eq == spec.Length - 1) throw new ArgumentException($"--models entry '{spec}' should be NAME=WEIGHTS.bin or NAME=W1.bin+W2.bin.");
            string name = spec[..eq];
            var files = spec[(eq + 1)..].Split('+');
            if (files.Length > 2) throw new ArgumentException($"--models entry '{spec}': at most two weights files (independent+correlated).");
            var denoiser = new FrameDenoiser(WeightsFile.Load(files[0]).Net, files.Length == 2 ? WeightsFile.Load(files[1]).Net : null);
            methods.Add(new PairMethod(name, raw => denoiser.Denoise(raw).Output,
                files.Length == 2 ? FrameDenoiser.LooksCorrelated : null));
        }
        if (methods.Select(m => m.Name).Distinct().Count() != methods.Count) throw new ArgumentException("--models names must differ (raw and bilateral are taken).");
        var pairs = PairBenchmark.Run(o.Required("root"), methods);
        foreach (string line in PairBenchmark.Describe(pairs)) Console.WriteLine(line);
        if (o.Has("per-pair")) foreach (string line in PairBenchmark.DescribePairs(pairs)) Console.WriteLine(line);
        return 0;
    }

    /// <summary>
    /// <c>harm-eval</c> (brick 44, part A): <see cref="HarmBenchmark"/> on one FMD test_mix level for the four paths pilots run,
    /// or, with <c>--validation-seed</c> and <c>--choose-threshold</c>, the clean-input warning's threshold from FMD's
    /// validation plan alone. The output is recorded verbatim in docs/RESULTS.md and re-checked by gate 44.
    /// </summary>
    private static int HarmEvalCommand(Options o)
    {
        string root = o.Required("root");
        var routed = LoadPair(o.Required("default"));
        if (o.Has("choose-threshold"))
        {
            if (!o.Has("validation-seed")) throw new ArgumentException("--choose-threshold works on validation only: give --validation-seed (never test_mix).");
            int seed = o.Int("validation-seed", 0);
            var path = new HarmPath("A2 default (raw)", raw => routed.Denoise(raw).Output);
            var perLevel = FmdDataset.Levels.Select(l => (Level: l, Entries: HarmBenchmark.Evaluate(FmdBenchmark.ValidationPlan(root, seed, [l]), [path]))).ToList();
            double tau = HarmBenchmark.ChooseWarningThreshold(perLevel.Single(l => l.Level == "raw").Entries.Select(e => e.Sigma).ToList());
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"clean-input warning threshold, validation only (seed {seed}, FMD's validation plan, one frame per FOV and level): σ < {tau:0.00000}"));
            Console.WriteLine($"{"level",-6} {"images",6} {"fires",6} {"A2 harmed",10} {"warned",7}");
            foreach (var (validationLevel, entries) in perLevel)
            {
                var harmed = entries.Where(e => e.Change < -HarmBenchmark.HarmedBy).ToList();
                Console.WriteLine($"{validationLevel,-6} {entries.Count,6} {entries.Count(e => HarmBenchmark.WarningFires(e.Sigma, tau)),6} {harmed.Count,10} {harmed.Count(e => HarmBenchmark.WarningFires(e.Sigma, tau)),7}");
            }
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"chosen threshold: {tau:0.00000}"));
            return 0;
        }
        string level = o.Required("level");
        string bundledPath = o.Required("bundled");
        byte[] bundledBytes = File.ReadAllBytes(bundledPath);
        var bundled = new FrameDenoiser(WeightsFile.Load(bundledBytes).Net);
        int adaptSteps = o.Int("adapt-steps", 20);
        if (adaptSteps < 1) throw new ArgumentException("--adapt-steps must be at least 1.");
        var paths = new List<HarmPath>
        {
            new("A1 bundled", raw => bundled.Denoise(raw).Output),
            new("A2 default (raw)", raw => routed.Denoise(raw).Output),
            new("A3 adapt (app)", raw =>
            {
                // The app's Adapt to sample, one click on this image, from a fresh copy of the bundled model: the plane normalized
                // by its own percentiles, the noise check's verdict, RoutedAdaptation at the app's learning rate (1e-4).
                var net = WeightsFile.Load(bundledBytes).Net;
                var normalized = Normalization.Apply(raw, Normalization.FromPercentiles(raw.Pixels));
                bool? correlated = null;
                try { correlated = NoiseDiagnostics.Diagnose(normalized).Correlated; } catch (ArgumentException) { }
                new RoutedAdaptation(net, null, 1e-4f).Adapt(normalized, correlated, adaptSteps);
                return new FrameDenoiser(net).Denoise(raw).Output;
            }),
        };
        if (o.StringOrNull("own") is { } own)
        {
            var ownPair = LoadPair(own);
            paths.Add(new HarmPath($"A4 default ({level})", raw => ownPair.Denoise(raw).Output));
        }
        double? threshold = o.Has("threshold") ? o.Double("threshold", double.NaN) : null;
        var entriesForLevel = HarmBenchmark.Evaluate(FmdDataset.PlanTestMix(Path.Combine(root, "test_mix"), level), paths);
        foreach (string line in HarmBenchmark.Describe(level, entriesForLevel, threshold)) Console.WriteLine(line);
        return 0;
    }

    /// <summary>
    /// <c>blend-eval</c> (Q3, gate 45): <see cref="BlendBenchmark"/> on part A's four paths, built exactly as
    /// <c>harm-eval</c> builds them. With <c>--validation-seed</c>, every level of FMD's validation plan and the selection;
    /// with <c>--level</c>, <c>--arm</c> and <c>--tau</c>, one test_mix level with the chosen arm. The output is recorded
    /// verbatim in docs/RESULTS.md and re-checked by gate 45. With <c>--q3b</c> (row 54, gate 54) the same with Q3b's two arms
    /// and A2′/A4′; <c>--noise-guard</c> is Q3b's model-free estimator guard.
    /// </summary>
    private static int BlendEvalCommand(Options o)
    {
        string root = o.Required("root");
        if (o.Has("noise-guard"))
        {
            // Q3b's estimator guard: model-free (N3 reads the input alone, N4's frame mean is N3's), so it runs before any
            // path is trained. Validation only; never test_mix.
            if (!o.Has("validation-seed")) throw new ArgumentException("--noise-guard reads FMD's validation plan: give --validation-seed.");
            int guardSeed = o.Int("validation-seed", 0);
            var frames = new List<GuardFrame>();
            foreach (string l in FmdDataset.Levels)
                foreach (var pair in FmdBenchmark.ValidationPlan(root, guardSeed, [l]))
                    frames.Add(NoiseEstimatorGuard.Measure(l, FmdBenchmark.ModalityOf(pair.GroupId.Split('/')[0]),
                        ImageLoader.Load(pair.NoisyPath), ImageLoader.Load(pair.CleanPath)));
            foreach (string line in NoiseEstimatorGuard.Describe(guardSeed, frames, out _)) Console.WriteLine(line);
            return 0;
        }
        var routed = LoadPair(o.Required("default"));
        byte[] bundledBytes = File.ReadAllBytes(o.Required("bundled"));
        var bundled = new FrameDenoiser(WeightsFile.Load(bundledBytes).Net);
        int adaptSteps = o.Int("adapt-steps", 20);
        if (adaptSteps < 1) throw new ArgumentException("--adapt-steps must be at least 1.");
        string? ownPattern = o.StringOrNull("own-pattern");
        // Q3b (row 54): its two arms, and A2 and A4 retrained on today's default (A2′, A4′: --default and --own-pattern name them).
        bool q3b = o.Has("q3b");
        var armSet = q3b ? BlendArm.Q3b : BlendArm.All;
        string prime = q3b ? "′" : "";
        List<BlendPath> PathsFor(string level)
        {
            var paths = new List<BlendPath>
            {
                new("A1 bundled", raw => bundled.Denoise(raw), Routed: false),
                new($"A2{prime} default (raw)", raw => routed.Denoise(raw), Routed: true),
                new("A3 adapt (app)", raw =>
                {
                    // As harm-eval's A3: one click of the app's Adapt to sample on this image, from a fresh bundled model.
                    var net = WeightsFile.Load(bundledBytes).Net;
                    var normalized = Normalization.Apply(raw, Normalization.FromPercentiles(raw.Pixels));
                    bool? correlated = null;
                    try { correlated = NoiseDiagnostics.Diagnose(normalized).Correlated; } catch (ArgumentException) { }
                    new RoutedAdaptation(net, null, 1e-4f).Adapt(normalized, correlated, adaptSteps);
                    return new FrameDenoiser(net).Denoise(raw);
                }, Routed: false),
            };
            if (ownPattern is not null && level != "raw")
            {
                string own = ownPattern.Replace("{level}", level, StringComparison.Ordinal);
                string correlated = Path.ChangeExtension(own, null) + ".correlated.bin";
                var ownPair = LoadPair(File.Exists(correlated) ? own + "+" + correlated : own);
                paths.Add(new BlendPath($"A4{prime} default ({level})", raw => ownPair.Denoise(raw), Routed: true));
            }
            return paths;
        }
        if (o.Has("validation-seed") && o.Has("noise-readout"))
        {
            if (q3b) throw new ArgumentException("--noise-readout is Q3's post-hoc readout; Q3b's is --noise-guard.");
            // Post hoc, after Q3's verdict (the Q3b note): the noise variance against FMD's truth and N1's and N2's estimates.
            int seed = o.Int("validation-seed", 0);
            var rows = new List<(string, string, double, double, double, string)>();
            foreach (string l in FmdDataset.Levels)
                foreach (var pair in FmdBenchmark.ValidationPlan(root, seed, [l]))
                {
                    var noisy = ImageLoader.Load(pair.NoisyPath);
                    var (measured, n1, n2, network) = BlendBenchmark.NoiseReadout(noisy, ImageLoader.Load(pair.CleanPath), routed.Denoise(noisy));
                    rows.Add((l, FmdBenchmark.ModalityOf(pair.GroupId.Split('/')[0]), measured, n1, n2, network));
                }
            foreach (string line in BlendBenchmark.DescribeNoiseReadout(seed, rows)) Console.WriteLine(line);
            return 0;
        }
        if (o.Has("validation-seed"))
        {
            int seed = o.Int("validation-seed", 0);
            var perLevel = FmdDataset.Levels.Select(l => (l, BlendBenchmark.Evaluate(FmdBenchmark.ValidationPlan(root, seed, [l]), PathsFor(l), armSet))).ToList();
            var described = q3b ? BlendBenchmark.DescribeValidationQ3b(seed, perLevel, out _, out _, out _) : BlendBenchmark.DescribeValidation(seed, perLevel, out _, out _);
            foreach (string line in described) Console.WriteLine(line);
            return 0;
        }
        string level = o.Required("level");
        var parsed = BlendArm.Parse(o.Required("arm"));
        int arm = armSet.ToList().IndexOf(parsed);
        if (arm < 0) throw new ArgumentException($"--arm {parsed} isn't one of this pass's arms ({string.Join(", ", armSet)}).");
        double tau = o.Double("tau", double.NaN);
        if (double.IsNaN(tau)) throw new ArgumentException("--tau is the threshold validation chose.");
        double warningTau = o.Double("warning-tau", double.NaN);
        if (q3b && double.IsNaN(warningTau)) throw new ArgumentException("--warning-tau is the diagnostic's threshold validation chose (tau').");
        if (!q3b && o.Has("warning-tau")) throw new ArgumentException("--warning-tau is Q3b's diagnostic: give --q3b.");
        var plan = FmdDataset.PlanTestMix(Path.Combine(root, "test_mix"), level);
        var entries = BlendBenchmark.Evaluate(plan, PathsFor(level), armSet);
        if (!q3b)
        {
            foreach (string line in BlendBenchmark.DescribeTest(level, entries, arm, tau)) Console.WriteLine(line);
            return 0;
        }
        var noise = plan.Select(p => NoiseEstimatorGuard.Measure(level, FmdBenchmark.ModalityOf(p.GroupId.Split('/')[0]),
            ImageLoader.Load(p.NoisyPath), ImageLoader.Load(p.CleanPath))).ToList();
        foreach (string line in BlendBenchmark.DescribeTestQ3b(level, entries, arm, tau, warningTau, noise)) Console.WriteLine(line);
        return 0;
    }

    /// <summary>
    /// <c>seed-bootstrap</c> (brick 44, part B): one set's three-seed reading from per-image score files (one per seed and
    /// method, as <c>--scores</c> writes them). The better CAREamics variant is the one with the higher mean over seeds and
    /// images; the reading uses the wider of the bootstrap and seed-level t intervals (<see cref="SeedBootstrap"/>).
    /// </summary>
    private static int SeedBootstrapCommand(Options o)
    {
        string set = o.Required("set");
        List<IReadOnlyList<double>> Load(string spec)
        {
            var files = spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var rows = files.Select(f => File.ReadLines(f).Skip(1).Select(l => l.Split('\t'))
                .Select(c => (Image: c[0], Psnr: double.Parse(c[3], CultureInfo.InvariantCulture))).ToList()).ToList();
            var names = rows[0].Select(r => r.Image).ToList();
            for (int i = 1; i < rows.Count; i++)
                if (!rows[i].Select(r => r.Image).SequenceEqual(names)) throw new InvalidDataException($"{files[i]}: not the same images, in the same order, as {files[0]}.");
            return rows.Select(r => (IReadOnlyList<double>)r.Select(x => x.Psnr).ToList()).ToList();
        }
        var dora = Load(o.Required("dora"));
        var n2v = Load(o.Required("n2v"));
        var n2v2 = Load(o.Required("n2v2"));
        if (n2v[0].Count != dora[0].Count || n2v2[0].Count != dora[0].Count) throw new InvalidDataException("The methods' score files hold different numbers of images.");
        double Mean(List<IReadOnlyList<double>> m) => m.SelectMany(x => x).Average();
        var (betterName, better) = Mean(n2v2) > Mean(n2v) ? ("N2V2", n2v2) : ("N2V", n2v);
        var perSeed = SeedBootstrap.PerSeedDifferences(dora, better);
        var boot = SeedBootstrap.Difference(dora, better);
        var t = SeedBootstrap.SeedT(perSeed);
        var combined = SeedBootstrap.Combined(boot, t);
        var ic = CultureInfo.InvariantCulture;
        Console.WriteLine(string.Format(ic, "set {0}: {1} test images, {2} seeds; DORA {3:0.000}, CAREamics N2V {4:0.000}, N2V2 {5:0.000} dB (means over seeds and images); better: {6}",
            set, dora[0].Count, dora.Count, Mean(dora), Mean(n2v), Mean(n2v2), betterName));
        Console.WriteLine(string.Format(ic, "per-seed DORA − {0}: {1} (min {2:+0.000;-0.000;0.000}, max {3:+0.000;-0.000;0.000})", betterName,
            string.Join(" ", perSeed.Select(d => d.ToString("+0.000;-0.000;0.000", ic))), perSeed.Min(), perSeed.Max()));
        Console.WriteLine($"bootstrap {boot}; seed t {t}; wider {combined}");
        Console.WriteLine($"reading: {combined.Reading}");
        return 0;
    }

    /// <summary>A model or a routed pair, <c>W.bin</c> or <c>W1.bin+W2.bin</c> (the second for correlated noise), as one denoiser.</summary>
    private static FrameDenoiser LoadPair(string spec)
    {
        var files = spec.Split('+');
        if (files.Length > 2) throw new ArgumentException($"'{spec}': at most two weights files (independent+correlated).");
        return new FrameDenoiser(WeightsFile.Load(files[0]).Net, files.Length == 2 ? WeightsFile.Load(files[1]).Net : null);
    }

    /// <summary>
    /// <c>noise-residual --along z</c> (brick 55; brick 56's guard): the reference-based ρ_z of a set's volumes (the largest
    /// |correlation| between a slice's noise residual and the next slice's over the 13 in-plane offsets |dx| + |dy| ≤ 2), per
    /// region, the background region's against the pre-registered 0.10, with the blind ρ̂_z (median over the same volumes)
    /// beside it. A derived set's training split by default (the guard never reads test patches), or a volume and its
    /// reference. One volume is in memory at a time.
    /// </summary>
    private static int NoiseResidualAlongZ(Options o)
    {
        List<(string Name, Func<(IReadOnlyList<GrayImage> Noisy, IReadOnlyList<GrayImage> Reference)> Load)> plan;
        string scope;
        if (o.StringOrNull("stack") is { } stackPath)
        {
            string referencePath = o.Required("reference");
            string? axes = o.StringOrNull("axes");
            plan = Sequences.ReadSeries(stackPath, referencePath, axes, null, notice => Console.WriteLine($"🧭 {notice}"), NetContextAxis.Z)
                .Select(series => (series.Label.Length == 0 ? Path.GetFileName(stackPath) : $"{Path.GetFileName(stackPath)}[{series.Label}]",
                    (Func<(IReadOnlyList<GrayImage>, IReadOnlyList<GrayImage>)>)(() => (series.Frames, series.Truth ?? throw new ArgumentException($"{referencePath}: no reference planes."))))).ToList();
            scope = Path.GetFileName(stackPath);
        }
        else
        {
            var dataset = ExtDatasets.Get(o.Required("dataset"));
            var split = o.String("split", "train") switch
            {
                "train" => ExtSplit.Train,
                "test" => ExtSplit.Test,
                var x => throw new ArgumentException($"Unknown --split '{x}' (use train or test)."),
            };
            if (!dataset.HasGroundTruth) throw new ArgumentException($"{dataset.Name} has no references: the reference-based check needs them (diagnose gives the blind one).");
            plan = ExtDatasets.PlanVolumes(o.String("root", "data/ext"), dataset, split)
                .Select(v => (v.Group, (Func<(IReadOnlyList<GrayImage>, IReadOnlyList<GrayImage>)>)(() =>
                    ((IReadOnlyList<GrayImage>)v.Planes.Select(p => ImageLoader.Load(p.NoisyPath)).ToList(),
                     (IReadOnlyList<GrayImage>)v.Planes.Select(p => ImageLoader.Load(p.CleanPath)).ToList())))).ToList();
            scope = $"{dataset.Name} {split.ToString().ToLowerInvariant()} split";
        }
        if (o.StringOrNull("only") is { } prefix) plan = plan.Where(p => p.Name.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        if (plan.Count == 0) throw new ArgumentException("No volumes to measure.");
        var blind = new List<double>();
        int unjudged = 0;
        IEnumerable<(IReadOnlyList<GrayImage>, IReadOnlyList<GrayImage>)> Volumes()
        {
            foreach (var p in plan)
            {
                var (noisy, reference) = p.Load();
                try { blind.Add(AxialNoise.Blind(noisy).Rho); }
                catch (ArgumentException) { unjudged++; }   // too few non-constant tiles
                yield return (noisy, reference);
            }
        }
        var rows = NoiseResidual.MeasureAxial(Volumes());
        var ci = CultureInfo.InvariantCulture;
        Console.WriteLine($"{scope}, {plan.Count} volumes: correlation of the noise residual (noisy − matched reference) / √reference one slice apart, " +
                          "the largest |value| over the 13 in-plane offsets |dx| + |dy| ≤ 2");
        Console.WriteLine($"{"region",-11} {"pixels",11}  {"rho_z",6}  {"at",7}  {"same px",7}");
        foreach (var r in rows)
            Console.WriteLine(string.Create(ci, $"{r.Region,-11} {r.Pixels,11}  {r.RhoZ,6:0.000}  {$"{r.Dx},{r.Dy}",7}  {r.Correlations[0],7:+0.000;-0.000}"));
        var background = rows.Single(r => r.Region == "background");
        string bar = AxialNoise.Threshold.ToString("0.00", ci);
        Console.WriteLine(string.Create(ci, $"guard (background, pre-registered for brick 56): rho_z {background.RhoZ:0.000} ") +
                          (background.RhoZ <= AxialNoise.Threshold ? $"<= {bar}: passes" : $"> {bar}: fails"));
        blind.Sort();
        double median = blind.Count == 0 ? double.NaN : blind.Count % 2 == 1 ? blind[blind.Count / 2] : 0.5 * (blind[blind.Count / 2 - 1] + blind[blind.Count / 2]);
        Console.WriteLine(string.Create(ci, $"blind z check (noisy volumes only): median {median:0.000} over {blind.Count} volumes ({unjudged} too small to judge), " +
                                            $"threshold {AxialNoise.Threshold:0.00}"));
        return 0;
    }

    /// <summary>
    /// <c>overlap-audit --dataset NAME</c> (brick 55, reported before brick 56 trains): which test patches of a derived set
    /// share voxels with its training-split patches (<see cref="OverlapAudit"/>: at least two shared 16-voxel runs along x at
    /// one offset). Noisy data only.
    /// </summary>
    private static int OverlapAuditCommand(Options o)
    {
        var dataset = ExtDatasets.Get(o.Required("dataset"));
        string root = o.String("root", "data/ext");
        static IReadOnlyList<GrayImage> Load(List<FmdDataset.PlannedPair> planes) => planes.Select(p => ImageLoader.Load(p.NoisyPath)).ToList();
        var test = ExtDatasets.PlanVolumes(root, dataset, ExtSplit.Test).Select(v => (v.Group, Load(v.Planes))).ToList();
        var train = ExtDatasets.PlanVolumes(root, dataset, ExtSplit.Train)
            .Select(v => (v.Group, (Func<IReadOnlyList<GrayImage>>)(() => Load(v.Planes)))).ToList();
        // --show all lists every pair (the recorded block brick 56 reads); the time goes to stderr, so the output reproduces.
        int show = o.String("show", "20") == "all" ? int.MaxValue : o.Int("show", 20);
        var clock = Stopwatch.StartNew();
        var report = OverlapAudit.Run(test, train);
        var overlapping = report.OverlappingTest;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{dataset.Name}: {overlapping.Count} of {report.TestPatches} test patches share voxels with a training-split patch " +
            $"({report.Overlaps.Count} test–training pairs; at least {OverlapAudit.MinRuns} shared {OverlapAudit.RunLength}-voxel runs along x at one offset; " +
            $"{report.TrainPatches} training-split patches, {report.TestRuns:N0} test runs indexed)"));
        foreach (var m in report.Overlaps.Take(show))
            Console.WriteLine($"  {m.Test} ~ {m.Train}: offset ({m.Dx}, {m.Dy}, {m.Dz}), {m.Runs} runs");
        if (report.Overlaps.Count > show) Console.WriteLine($"  … and {report.Overlaps.Count - show} more pairs (--show all lists them)");
        Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"overlap audit: {clock.Elapsed.TotalSeconds:0} s"));
        return 0;
    }

    private static int Diagnose(Options o)
    {
        var planes = DatasetLoader.Planes(o.Required("in"));
        if (planes.Count > 1)
        {
            // A volume (brick 55): the blind z check too, when the stack has a Z axis or unlabelled planes taken as Z.
            using (var stack = ImageStack.Open(o.Required("in"), o.StringOrNull("axes")))
            {
                TimeAxisChoice? depth = null;
                try { depth = TimeAxis.Resolve(stack.Layout, NetContextAxis.Z); }
                catch (ArgumentException) { }   // no Z axis: the in-plane check only
                if (depth is { } z)
                {
                    if (z.Notice is { } notice) Console.WriteLine($"🧭 {notice}");
                    try
                    {
                        var axial = AxialNoise.Blind(stack, z.Axis);
                        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                            $"blind z check: the noise one slice apart correlates {axial.Rho:0.000} at the same pixel " +
                            $"(median over {axial.TilesUsed} flat {NoiseDiagnostics.TileSize}px tiles in {axial.SlicePairs} slice pairs; threshold {AxialNoise.Threshold:0.00})"));
                        Console.WriteLine(axial.Flagged ? $"⚠️ {AxialNoise.Warning(axial)}" : "✓ independent enough between slices for a z-context network");
                    }
                    catch (ArgumentException e) { Console.WriteLine($"blind z check: could not judge ({e.Message})"); }
                }
            }
            // A stack: every plane is checked (brick 41; page 0 alone used to stand in for the whole file).
            var flagged = new List<int>();
            int judged = 0;
            for (int k = 0; k < planes.Count; k++)
            {
                try { if (NoiseDiagnostics.Diagnose(planes[k]).Correlated) flagged.Add(k); judged++; }
                catch (ArgumentException) { }   // too few flat tiles to judge
            }
            Console.WriteLine($"{Path.GetFileName(o.Required("in"))}: {planes.Count} planes of {planes[0].Width}×{planes[0].Height}; " +
                              $"{judged} judged, {flagged.Count} with noise correlated between pixels" +
                              (flagged.Count == 0 ? "" : $" (planes {string.Join(", ", flagged.Take(20))}{(flagged.Count > 20 ? ", …" : "")})"));
            return 0;
        }
        var image = planes[0];
        var d = NoiseDiagnostics.Diagnose(image);
        Console.WriteLine($"{Path.GetFileName(o.Required("in"))}: {image.Width}×{image.Height}, median over {d.TilesUsed} flat {NoiseDiagnostics.TileSize}px tiles");
        Console.WriteLine($"noise correlation: right 1 {d.Right1:0.000}  down 1 {d.Down1:0.000}  diagonal {d.Diagonal1:0.000}  right 2 {d.Right2:0.000}  down 2 {d.Down2:0.000}");
        Console.WriteLine((d.Correlated ? "⚠️ " : "✓ ") + d);
        return 0;
    }

    /// <summary>
    /// <c>fmd-diagnose</c>: on every test_mix image, the blind check (noisy image only) must reach the same verdict as
    /// the ground-truth measurement, using the same threshold on the true one-pixel correlation. Exit 1 if any image
    /// disagrees (bricks.sh gate 14).
    /// </summary>
    private static int FmdDiagnose(Options o)
    {
        string testMix = Path.Combine(o.Required("root"), "test_mix");
        int? validationSeed = o.Has("validation-seed") ? o.Int("validation-seed", 0) : null;
        string scope = validationSeed is { } vs ? $"validation (seed {vs})" : "test_mix";
        int disagreements = 0;
        var samples = new List<(double Estimate, bool Correlated)>();
        foreach (string level in o.String("levels", "raw").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var plan = validationSeed is { } seed
                ? FmdBenchmark.ValidationPlan(o.Required("root"), seed, [level])
                : FmdDataset.PlanTestMix(testMix, level);
            var truth = FmdBenchmark.MeasureNoise(plan).ToDictionary(s => s.Name);
            var rows = new List<(string Modality, bool Truth, bool Blind, double Estimate)>();
            foreach (var p in plan)
            {
                var d = NoiseDiagnostics.Diagnose(ImageLoader.Load(p.NoisyPath));
                var t = truth[p.Name];
                bool truthCorrelated = Math.Max(t.Right1, t.Down1) >= NoiseDiagnostics.CorrelatedThreshold;
                rows.Add((FmdBenchmark.ModalityOf(p.GroupId), truthCorrelated, d.Correlated, Math.Max(d.Right1, d.Down1)));
                samples.Add((Math.Max(d.Right1, d.Down1), truthCorrelated));
                if (truthCorrelated != d.Correlated)
                {
                    disagreements++;
                    Console.WriteLine($"✗ {p.Name}: blind estimate {Math.Max(d.Right1, d.Down1):0.000}, truth {Math.Max(t.Right1, t.Down1):0.000}");
                }
            }
            Console.WriteLine($"{scope} level {level}: correlated-noise verdicts, blind (noisy image only) vs ground truth");
            Console.WriteLine($"{"modality",-10} {"n",3}  {"truth",5} {"blind",5}  {"blind estimate min-max",22}");
            foreach (var g in rows.GroupBy(r => r.Modality).OrderBy(g => g.Key, StringComparer.Ordinal))
                Console.WriteLine($"{g.Key,-10} {g.Count(),3}  {g.Count(r => r.Truth),5} {g.Count(r => r.Blind),5}  {$"{g.Min(r => r.Estimate):0.000}-{g.Max(r => r.Estimate):0.000}",22}");
        }
        Console.WriteLine(disagreements == 0 ? "✓ every verdict agrees with the ground truth" : $"✗ {disagreements} verdicts disagree");
        if (o.Has("choose-threshold"))   // Q19's guard: the routing threshold these images support (validation only)
        {
            var (threshold, reason) = NoiseDiagnostics.ChooseThreshold(samples);
            Console.WriteLine($"routing threshold: {threshold:0.000} ({reason})");
            return 0;
        }
        return disagreements == 0 ? 0 : 1;
    }

    /// <summary>
    /// <c>fmd-route</c>: on the FOVs a training run with <c>--seed</c> held out for validation (all five noise levels, one
    /// frame each), scores model A and model B on every image, measures its noise σ, and chooses the threshold that
    /// maximizes the mean PSNR of routing (σ above → A, otherwise → B). test_mix is never touched. Deterministic, so the
    /// output can be recorded and re-checked (quality pass Q10, gate 27).
    /// </summary>
    private static int FmdRoute(Options o)
    {
        var a = WeightsFile.Load(o.Required("weights")).Net;
        var b = WeightsFile.Load(o.Required("weights-clean")).Net;
        var plan = FmdBenchmark.ValidationPlan(o.Required("root"), o.Int("seed", 2026), FmdDataset.Levels);
        var sigmas = plan.Select(p => NoiseLevelRouter.Sigma(ImageLoader.Load(p.NoisyPath))).ToList();
        var scoresA = FmdBenchmark.EvaluatePlan(_ => a, plan);
        var scoresB = FmdBenchmark.EvaluatePlan(_ => b, plan);
        var images = plan.Select((_, i) => (sigmas[i], scoresA[i].DoraPsnr, scoresB[i].DoraPsnr)).ToList();
        var (threshold, mean) = NoiseLevelRouter.ChooseThreshold(images);

        Console.WriteLine($"validation FOVs held out by seed {o.Int("seed", 2026)}: {plan.Select(p => p.GroupId).Distinct().Count()} FOVs × 5 levels = {plan.Count} images");
        Console.WriteLine($"{"level",-6} {"n",3}  {"sigma median",12}  {"PSNR A",7} {"PSNR B",7} {"routed",7}  {"to B",4}");
        foreach (string level in FmdDataset.Levels)
        {
            var idx = plan.Select((p, i) => (p, i)).Where(t => t.p.Name.Split('/')[1] == level).Select(t => t.i).ToList();
            var s = idx.Select(i => sigmas[i]).OrderBy(v => v).ToList();
            double routedMean = idx.Average(i => sigmas[i] > threshold ? scoresA[i].DoraPsnr : scoresB[i].DoraPsnr);
            Console.WriteLine($"{level,-6} {idx.Count,3}  {s[s.Count / 2],12:0.00000}  {idx.Average(i => scoresA[i].DoraPsnr),7:0.00} {idx.Average(i => scoresB[i].DoraPsnr),7:0.00} {routedMean,7:0.00}  {idx.Count(i => sigmas[i] <= threshold),4}");
        }
        Console.WriteLine($"all    {plan.Count,3}  {"",12}  {scoresA.Average(x => x.DoraPsnr),7:0.00} {scoresB.Average(x => x.DoraPsnr),7:0.00} {mean,7:0.00}  {images.Count(i => i.Item1 <= threshold),4}");
        Console.WriteLine($"chosen noise threshold: {threshold:0.00000}");
        return 0;
    }

    /// <summary>
    /// <c>ext-eval</c>: scores a DORA model, or the saved outputs of another tool (CAREamics, a vendor's denoiser), on an
    /// external dataset's test images with CARE's protocol (<see cref="ExtBenchmark"/>), next to the noisy input and the
    /// bilateral filter. Every test image is listed, since the published test splits hold only 2–5 images. The output is
    /// deterministic, so docs/RESULTS.md records it verbatim and gate 31 re-runs it.
    /// </summary>
    private static int ExtEval(Options o)
    {
        string root = o.String("root", "data/ext");
        var dataset = ExtDatasets.Get(o.Required("dataset"));
        if (!dataset.HasGroundTruth) throw new ArgumentException($"{dataset.Name} has no ground truth to score against.");
        Func<string, GrayImage, GrayImage> method;
        string label;
        if (o.StringOrNull("weights") is { } weights)
        {
            var (net, info) = WeightsFile.Load(weights);
            // --weights-correlated: images the noise check calls correlated go to a second network (P3's routing, Q19).
            var correlated = o.StringOrNull("weights-correlated") is { } c ? WeightsFile.Load(c) : default;
            var denoiser = new FrameDenoiser(net, correlated.Net);
            method = (_, noisy) => denoiser.Denoise(noisy).Output;
            label = correlated.Net is null ? info.Provenance : $"{info.Provenance} | correlated images: {correlated.Info.Provenance}";
        }
        else if (o.StringOrNull("predictions") is { } dir)
        {
            method = (name, _) => ImageLoader.Load(Path.Combine(dir, name));
            label = o.String("label", "outputs in " + Path.GetFileName(Path.TrimEndingDirectorySeparator(dir)));
        }
        else throw new ArgumentException("ext-eval needs --weights or --predictions.");

        var (plan, scope) = ExtPlan(o, root, dataset);
        var scores = ExtBenchmark.Evaluate(plan, method);
        Console.WriteLine($"{dataset.Name} {scope}, {scores.Count} images: PSNR (dB) / SSIM vs the high-SNR reference, CARE's normalization");
        Console.WriteLine($"method: {label}");
        Console.WriteLine($"{"image",-12} {"noisy",-15} {"bilateral",-15} {"method",-15}");
        foreach (var s in scores)
            Console.WriteLine($"{s.Name,-12} {s.NoisyPsnr,6:0.00} / {s.NoisySsim:0.000}  {s.BilateralPsnr,6:0.00} / {s.BilateralSsim:0.000}  {s.MethodPsnr,6:0.00} / {s.MethodSsim:0.000}");
        Console.WriteLine($"{"mean",-12} {scores.Average(s => s.NoisyPsnr),6:0.00} / {scores.Average(s => s.NoisySsim):0.000}  " +
                          $"{scores.Average(s => s.BilateralPsnr),6:0.00} / {scores.Average(s => s.BilateralSsim):0.000}  " +
                          $"{scores.Average(s => s.MethodPsnr),6:0.00} / {scores.Average(s => s.MethodSsim):0.000}");
        if (o.Has("precise"))   // for margins that could sit within rounding of the 2-decimal mean (brick 38's reading)
            Console.WriteLine($"mean, unrounded: noisy {scores.Average(s => s.NoisyPsnr):0.0000} dB, bilateral {scores.Average(s => s.BilateralPsnr):0.0000} dB, " +
                              $"method {scores.Average(s => s.MethodPsnr):0.0000} dB");
        if (o.StringOrNull("scores") is { } tsv)
            WriteScores(tsv, scores.Select(s => (s.Name, s.NoisyPsnr, s.BilateralPsnr, s.MethodPsnr)));
        return 0;
    }

    /// <summary>
    /// <c>--scores FILE.tsv</c> (brick 44): every test image's PSNR, unrounded (round-trip digits), for the seed bootstrap;
    /// one header line, then image, noisy, bilateral, method, tab-separated, in the evaluation's image order.
    /// Written to <c>FILE.tsv.tmp</c> beside the target and renamed over it once complete (added during brick 44, part B,
    /// after a time limit stopped a scoring run): the rename stays in one directory, so on one file system, where it is
    /// atomic, and a run stopped mid-write leaves no partial file under the final name for a resumed run to skip.
    /// </summary>
    private static void WriteScores(string path, IEnumerable<(string Image, double Noisy, double Bilateral, double Method)> rows)
    {
        string temporary = path + ".tmp";
        using (var w = new StreamWriter(temporary))
        {
            w.WriteLine("image\tnoisy\tbilateral\tmethod");
            foreach (var r in rows)
                w.WriteLine(string.Join('\t', r.Image, r.Noisy.ToString("R", CultureInfo.InvariantCulture),
                    r.Bilateral.ToString("R", CultureInfo.InvariantCulture), r.Method.ToString("R", CultureInfo.InvariantCulture)));
        }
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>
    /// The pairs <c>ext-eval</c> and <c>fidelity</c> score: the test split by default, or with <c>--split validation
    /// --seed S</c> the training images a run with that seed held out (quality passes choose settings there).
    /// </summary>
    private static (List<FmdDataset.PlannedPair> Plan, string Scope) ExtPlan(Options o, string root, ExtDataset dataset) =>
        o.String("split", "test") switch
        {
            "test" => (ExtDatasets.PlanPairs(root, dataset, ExtSplit.Test), "test"),
            "validation" => (ExtDatasets.ValidationPlan(root, dataset, o.Int("seed", 2026)), $"validation (seed {o.Int("seed", 2026)})"),
            var other => throw new ArgumentException($"Unknown --split '{other}' (use test or validation)."),
        };

    /// <summary>
    /// <c>z-eval</c> (brick 56): a model on a derived set's 16-slice patches (<see cref="VolumeBenchmark"/>), the test split
    /// or, with <c>--split validation --seed S</c>, the patches a training run with seed S held out. Each patch is denoised
    /// as <c>dora-bio denoise</c> denoises that volume; every slice is scored with CARE's protocol. The summary is
    /// deterministic (to 4 decimals); <c>--scores</c> and <c>--patches</c> write every slice's PSNR and every patch's
    /// z-flicker unrounded, which brick 56's reading combines over seeds and over the non-overlapping test patches.
    /// </summary>
    private static int ZEval(Options o)
    {
        string root = o.String("root", "data/ext");
        var dataset = ExtDatasets.Get(o.Required("dataset"));
        if (!dataset.HasGroundTruth) throw new ArgumentException($"{dataset.Name} has no ground truth to score against.");
        var (net, info) = WeightsFile.Load(o.Required("weights"));
        var correlated = o.StringOrNull("weights-correlated") is { } c ? WeightsFile.Load(c) : default;
        var denoiser = new FrameDenoiser(net, correlated.Net);
        var (volumes, scope) = o.String("split", "test") switch
        {
            "test" => (ExtDatasets.PlanVolumes(root, dataset, ExtSplit.Test), "test"),
            "validation" => (ExtDatasets.ValidationVolumes(root, dataset, o.Int("seed", 2026)), $"validation (seed {o.Int("seed", 2026)})"),
            var other => throw new ArgumentException($"Unknown --split '{other}' (use test or validation)."),
        };
        var (slices, patches) = VolumeBenchmark.Evaluate(volumes, denoiser);
        var s = VolumeBenchmark.Summarize(slices, patches);
        int routed = patches.Count(p => p.Correlated == true);
        Console.WriteLine($"{dataset.Name} {scope}, {s.Patches} patches, {s.Slices} slices: PSNR (dB) per slice vs the high-SNR reference, CARE's normalization");
        Console.WriteLine($"method: {info.Provenance}" + (correlated.Net is null ? "" : $" | correlated patches: {correlated.Info.Provenance}"));
        Console.WriteLine(correlated.Net is null
            ? $"input: {(net.Config.AlongZ ? "each slice with z ± 1, mirrored at the ends" : "each slice alone")}; one network, no routing"
            : $"input: {(net.Config.AlongZ ? "each slice with z ± 1, mirrored at the ends" : "each slice alone")}; routing per patch (brick 41): {routed} of {s.Patches} correlated");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"noisy: all slices {s.Noisy:0.0000} dB, end slices {s.NoisyEnd:0.0000} dB"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"method: all slices {s.Method:0.0000} dB, end slices {s.End:0.0000} dB, z-flicker {100 * s.Flicker:0.0000}%"));
        if (o.StringOrNull("scores") is { } tsv)
            WriteRows(tsv, "image\tpatch\tz\tnoisy\tmethod",
                slices.Select(x => string.Join('\t', x.Image, x.Patch, x.Z.ToString(CultureInfo.InvariantCulture),
                    x.NoisyPsnr.ToString("R", CultureInfo.InvariantCulture), x.MethodPsnr.ToString("R", CultureInfo.InvariantCulture))));
        if (o.StringOrNull("patches") is { } patchTsv)
            WriteRows(patchTsv, "patch\tslices\tcorrelated\tflicker",
                patches.Select(p => string.Join('\t', p.Patch, p.Slices.ToString(CultureInfo.InvariantCulture),
                    p.Correlated switch { null => "-", true => "yes", false => "no" }, p.Flicker.ToString("R", CultureInfo.InvariantCulture))));
        return 0;
    }

    /// <summary>Writes a header and rows to <c>FILE.tmp</c>, then renames it over <paramref name="path"/> (as <see cref="WriteScores"/> does).</summary>
    private static void WriteRows(string path, string header, IEnumerable<string> rows)
    {
        string temporary = path + ".tmp";
        using (var w = new StreamWriter(temporary))
        {
            w.WriteLine(header);
            foreach (var row in rows) w.WriteLine(row);
        }
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>
    /// <c>seq-eval</c>: scores a block of a time-lapse against its high-SNR movie (<see cref="SequenceBenchmark"/>), for the
    /// noisy input and, with <c>--weights</c>, a model applied as a standalone stack of that block would be: each frame with
    /// its neighbours reflected at the block's ends, never read from outside it. Deterministic, so brick 40's recorded
    /// blocks are re-run by gate 40.
    /// </summary>
    private static int SeqEval(Options o)
    {
        string stackPath = o.Required("stack"), referencePath = o.Required("reference");
        var block = FrameRange.Parse(o.Required("frames"));
        using var noisy = ImageStack.Open(stackPath);
        using var reference = ImageStack.Open(referencePath);
        var methods = new List<Func<GrayImage, GrayImage[], GrayImage>> { (raw, _) => raw };
        var names = new List<string> { "noisy" };
        string label = "";
        if (o.StringOrNull("weights") is { } weights)
        {
            var (net, info) = WeightsFile.Load(weights);
            var denoiser = new FrameDenoiser(net);
            methods.Add(net.Config.WindowFrames == 1
                ? (raw, _) => denoiser.Denoise(raw).Output
                : (raw, neighbours) => denoiser.Denoise(raw, neighbours).Output);
            names.Add("method");
            label = o.String("label", info.Provenance);
        }
        StreamWriter? perFrame = o.StringOrNull("per-frame") is { } tsv ? new StreamWriter(tsv) : null;
        perFrame?.WriteLine("method\tframe\tpsnr\tssim\tdynamic_psnr\tsteady_psnr\tslope");
        var scores = SequenceBenchmark.Evaluate(noisy, reference, block, methods, (m, s) =>
            perFrame?.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{names[m]}\t{s.Frame}\t{s.Psnr:0.0000}\t{s.Ssim:0.0000}\t{s.DynamicPsnr:0.0000}\t{s.SteadyPsnr:0.0000}\t{s.Fidelity.Slope:0.0000}")));
        perFrame?.Dispose();

        Console.WriteLine($"🎞 frames {block} of {Path.GetFileName(stackPath)} against {Path.GetFileName(referencePath)}: {block.Count} frames, " +
                          "CARE's protocol per frame, the block a standalone sequence");
        if (label.Length > 0) Console.WriteLine($"method: {label}");
        Console.WriteLine("         PSNR      SSIM    dynamic   steady   slope   ratio-err  spots-found  spots-real");
        for (int m = 0; m < scores.Count; m++)
        {
            var s = scores[m];
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{names[m],-7} {s.Psnr,8:0.0000} {s.Ssim,8:0.0000} {s.DynamicPsnr,9:0.0000} {s.SteadyPsnr,8:0.0000} {s.Fidelity.Slope,7:0.000} {s.Fidelity.RatioError,9:0.000} {s.Fidelity.SpotsFound,11:0.000} {s.Fidelity.SpotsReal,11:0.000}"));
        }
        return 0;
    }

    /// <summary>
    /// <c>seq-diagnose</c>: brick 40's post-hoc diagnostics (<see cref="SequenceDiagnostics"/>) for the noisy input and every
    /// model given, in one pass over the block. Deterministic, so docs/RESULTS.md records it verbatim.
    /// </summary>
    private static int SeqDiagnose(Options o)
    {
        string stackPath = o.Required("stack"), referencePath = o.Required("reference");
        var block = FrameRange.Parse(o.Required("frames"));
        var weights = o.Required("weights").Split(',');
        var labels = o.String("labels", string.Join(",", weights.Select(Path.GetFileNameWithoutExtension))).Split(',');
        if (labels.Length != weights.Length) throw new ArgumentException("--labels needs one label per --weights file.");
        using var noisy = ImageStack.Open(stackPath);
        using var reference = ImageStack.Open(referencePath);
        var methods = new List<Func<GrayImage, GrayImage[], GrayImage>> { (raw, _) => raw };
        foreach (var path in weights)
        {
            var denoiser = new FrameDenoiser(WeightsFile.Load(path).Net);
            methods.Add(denoiser.Net.Config.WindowFrames == 1
                ? (raw, _) => denoiser.Denoise(raw).Output
                : (raw, neighbours) => denoiser.Denoise(raw, neighbours).Output);
        }
        var (audit, readouts) = SequenceDiagnostics.Run(noisy, reference, block, methods);
        Console.WriteLine($"🔬 frames {block} of {Path.GetFileName(stackPath)} against {Path.GetFileName(referencePath)} (post hoc, after brick 40)");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"mask audit, low- vs high-SNR signed change: dynamic {audit.DynamicInMask:0.000} in its mask, {audit.DynamicAll:0.000} over all pixels; " +
            $"first difference {audit.SteadyInMask:0.000} in its mask, {audit.SteadyAll:0.000} over all pixels"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"shared change, noisy input vs reference, raw units, all pixels: midpoint {audit.RawDynamic:0.0000} ± {audit.RawDynamicSe:0.0000}, " +
            $"first difference {audit.RawSteady:0.0000} ± {audit.RawSteadySe:0.0000} (jackknife over {SequenceDiagnostics.Chunks} frame chunks)"));
        Console.WriteLine("          change  mean-slope  mean-ratio-err  tile-slope  tile-ratio-err  transients-kept (se)  motion-kept (se)  gain-jitter-dB  flicker  trace-corr");
        string[] names = ["noisy", .. labels];
        for (int j = 0; j < readouts.Count; j++)
        {
            var r = readouts[j];
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{names[j],-8} {r.Change,7:0.0000} {r.MeanFidelity.Slope,11:0.000} {r.MeanFidelity.RatioError,15:0.000} {r.TileSlope,11:0.000} {r.TileRatioError,15:0.000} {r.TransientKept,13:0.000} ({r.TransientKeptSe:0.000}) {r.MotionKept,9:0.000} ({r.MotionKeptSe:0.000}) {r.GainJitterDb,15:0.000} {r.Flicker,8:0.000} {r.TraceCorrelation,11:0.000}"));
        }
        return 0;
    }

    /// <summary>
    /// <c>fidelity</c>: the measurements of brick 32 (<see cref="Fidelity"/>) for the noisy input, the bilateral filter and a
    /// model or another tool's saved outputs, pooled over an external set's test images or FMD's test_mix at one noise
    /// level. Deterministic, so docs/RESULTS.md records it verbatim and gate 32 re-runs it.
    /// </summary>
    private static int FidelityCommand(Options o)
    {
        List<(string Name, string NoisyPath, string CleanPath)> plan;
        string scope;
        if (o.StringOrNull("fmd") is { } fmdRoot)
        {
            string level = o.String("level", "raw");
            plan = FmdDataset.PlanTestMix(Path.Combine(fmdRoot, "test_mix"), level).Select(p => (p.Name, p.NoisyPath, p.CleanPath)).ToList();
            scope = $"FMD test_mix level {level}";
        }
        else
        {
            var dataset = ExtDatasets.Get(o.Required("dataset"));
            var (pairs, split) = ExtPlan(o, o.String("root", "data/ext"), dataset);
            plan = pairs.Select(p => (Path.GetFileName(p.NoisyPath), p.NoisyPath, p.CleanPath)).ToList();
            scope = $"{dataset.Name} {split}";
        }

        Func<string, GrayImage, GrayImage> method;
        string label;
        if (o.StringOrNull("weights") is { } weights)
        {
            var (net, info) = WeightsFile.Load(weights);
            // --weights-correlated: images the noise check calls correlated go to a second network (P3's routing, Q19).
            var correlated = o.StringOrNull("weights-correlated") is { } c ? WeightsFile.Load(c) : default;
            var denoiser = new FrameDenoiser(net, correlated.Net);
            method = (_, noisy) => denoiser.Denoise(noisy).Output;
            label = correlated.Net is null ? info.Provenance : $"{info.Provenance} | correlated images: {correlated.Info.Provenance}";
        }
        else if (o.StringOrNull("predictions") is { } dir)
        {
            method = (name, _) => ImageLoader.Load(Path.Combine(dir, name));
            label = o.String("label", "outputs in " + Path.GetFileName(Path.TrimEndingDirectorySeparator(dir)));
        }
        else throw new ArgumentException("fidelity needs --weights or --predictions.");

        if (o.Has("sweep")) return SpotCurveCommand(o, plan, scope, method, label);
        if (o.Has("precision-target")) throw new ArgumentException("--precision-target goes with --sweep.");

        var rows = new List<FidelityScore>[3];
        for (int r = 0; r < 3; r++) rows[r] = [];
        foreach (var (name, noisyPath, cleanPath) in plan)
        {
            var noisy = ImageLoader.Load(noisyPath);
            var clean = ImageLoader.Load(cleanPath);
            var input = Normalization.Apply(noisy, Normalization.FromPercentiles(noisy.Pixels));
            rows[0].Add(Fidelity.Measure(noisy, clean));
            rows[1].Add(Fidelity.Measure(BilateralBaseline.FilterAuto(input), clean));
            rows[2].Add(Fidelity.Measure(method(name, noisy), clean));
        }
        var pooled = rows.Select(Fidelity.Pool).ToArray();
        Console.WriteLine($"{scope}, {plan.Count} images: fidelity vs the high-SNR reference (1.00 / 0% / 100% / 100% is perfect)");
        Console.WriteLine($"method: {label}");
        Console.WriteLine($"{"",-10} {"slope",6} {"ratio err",9} {"spots found",11} {"spots real",10}");
        string[] names = ["noisy", "bilateral", "method"];
        for (int r = 0; r < 3; r++)
        {
            var p = pooled[r];
            Console.WriteLine($"{names[r],-10} {p.Slope,6:0.00} {p.RatioError * 100,8:0.0}% {p.SpotsFound * 100,10:0.0}% {p.SpotsReal * 100,9:0.0}%");
        }
        Console.WriteLine($"over {pooled[2].ForegroundTiles} foreground tiles and {pooled[2].ReferenceSpots} reference spots");
        return 0;
    }

    /// <summary>
    /// <c>train</c>'s U-Net choice: <c>--unet residual</c> (the U-Net with its global residual and top skip, the default
    /// until brick 52) or <c>--unet n2v2</c> / <c>--n2v2-unet</c> (N2V2's, without them; the routed default since brick
    /// 52); null when neither is given, so <see cref="Pipeline"/> applies <see cref="Recipes.DefaultN2vUNet"/>.
    /// </summary>
    private static bool? UNetChoice(Options o)
    {
        string? unet = o.StringOrNull("unet");
        if (unet is null) return o.Has("n2v2-unet") ? true : null;
        bool n2v2 = unet switch
        {
            "residual" => false,
            "n2v2" => true,
            _ => throw new ArgumentException($"Unknown --unet '{unet}' (use residual or n2v2)."),
        };
        if (o.Has("n2v2-unet") && !n2v2) throw new ArgumentException("--n2v2-unet contradicts --unet residual.");
        return n2v2;
    }

    /// <summary>
    /// <c>fidelity --sweep</c> (brick 51): the method's spot curve, pooled over the plan's images
    /// (<see cref="Fidelity.MeasureSpotCurve"/>, <see cref="Fidelity.PoolSpotCurve"/>): at each output threshold k the
    /// counts, recall, precision, F1, chance recall and precision from the three toroidal shifts, and net recall; then M1
    /// (F1 at k = 5) and, with <c>--precision-target P</c>, M2 (net recall where precision equals P). Counts are printed
    /// alongside the rates so brick 52's gate can recompute every rate from the recorded block.
    /// </summary>
    private static int SpotCurveCommand(Options o, List<(string Name, string NoisyPath, string CleanPath)> plan, string scope,
        Func<string, GrayImage, GrayImage> method, string label)
    {
        double? target = o.DoubleOrNull("precision-target");
        if (target is { } t && !(t > 0 && t <= 1)) throw new ArgumentException("--precision-target must be a precision in (0, 1].");
        var counts = new List<SpotCounts>();
        foreach (var (name, noisyPath, cleanPath) in plan)
            counts.Add(Fidelity.MeasureSpotCurve(method(name, ImageLoader.Load(noisyPath)), ImageLoader.Load(cleanPath)));
        var curve = Fidelity.PoolSpotCurve(counts);
        static string F(double v) => double.IsNaN(v) ? "-" : v.ToString("0.000000", CultureInfo.InvariantCulture);
        Console.WriteLine($"{scope}, {plan.Count} images: spot curve vs the high-SNR reference (reference spots at k = 5; output spots at k = 2-10)");
        Console.WriteLine($"method: {label}");
        Console.WriteLine($"{curve.ReferenceSpots} reference spots; chance pairs: each image's mean over the toroidal shifts (0, H/2), (W/2, 0), (W/2, H/2)");
        Console.WriteLine($"{"k",5} {"out spots",9} {"pairs",8} {"chance",11} {"recall",9} {"precision",9} {"F1",9} {"chance R",9} {"chance P",9} {"net recall",10}");
        foreach (var p in curve.Points)
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{p.K,5:0.0} {p.OutputSpots,9} {p.Pairs,8} {p.ChancePairs,11:0.0000} {F(p.Recall),9} {F(p.Precision),9} {F(p.F1),9} {F(p.ChanceRecall),9} {F(p.ChancePrecision),9} {F(p.NetRecall),10}"));
        Console.WriteLine($"M1 (F1 at k = 5): {F(curve.M1)}");
        if (target is { } p0)
        {
            double? m2 = Fidelity.MatchedNetRecall(curve.Points, p0);
            Console.WriteLine(m2 is { } v
                ? $"M2 (net recall at precision {F(p0)}): {F(v)}"
                : $"M2 (net recall at precision {F(p0)}): fails (precision below {F(p0)} at every k, or no spots)");
        }
        return 0;
    }

    /// <summary>
    /// <c>ext-check</c>: for every external dataset that <c>tools/fetch_ext.sh</c> has downloaded, checks that the train
    /// and test splits hold the published numbers of images, that every noisy image has a clean partner of the same size,
    /// and that every file decodes. Also reports each set's brightness ratio, clean over noisy: the high-SNR images were
    /// taken with more light, so they are brighter, which is why the benchmark scores outputs after a least-squares
    /// brightness match. Exit 1 on any inconsistency; datasets not downloaded are listed, not failed.
    /// </summary>
    private static int ExtCheck(Options o)
    {
        string root = o.String("root", "data/ext");
        int problems = 0, missing = 0;
        Console.WriteLine($"external datasets in {root}");
        Console.WriteLine($"{"name",-20} {"train",7} {"test",7}  {"size",-11} {"noisy max",9}  clean/noisy brightness");
        foreach (var d in ExtDatasets.All)
        {
            if (!ExtDatasets.IsPresent(root, d))
            {
                Console.WriteLine($"{d.Name,-20} not downloaded (tools/fetch_ext.sh {d.Name})");
                missing++;
                continue;
            }
            var train = ExtDatasets.PlanNoisy(root, d, ExtSplit.Train);
            var test = ExtDatasets.PlanNoisy(root, d, ExtSplit.Test);
            var sizes = new SortedSet<string>(StringComparer.Ordinal);
            var ratios = new List<double>();
            double noisyMax = 0;
            void Note(string problem) { Console.WriteLine($"  ✗ {d.Name}: {problem}"); problems++; }
            if (train.Count != d.TrainCount) Note($"{train.Count} training images, expected {d.TrainCount}");
            if (test.Count != d.TestCount) Note($"{test.Count} test images, expected {d.TestCount}");
            if (d.HasGroundTruth)
            {
                foreach (var split in new[] { ExtSplit.Train, ExtSplit.Test })
                    foreach (var p in ExtDatasets.PlanPairs(root, d, split))
                    {
                        var noisy = ImageLoader.Load(p.NoisyPath);
                        var clean = ImageLoader.Load(p.CleanPath);
                        if ((noisy.Width, noisy.Height) != (clean.Width, clean.Height)) Note($"{p.Name}: noisy and clean differ in size");
                        sizes.Add($"{noisy.Width}×{noisy.Height}");
                        noisyMax = Math.Max(noisyMax, noisy.Pixels.Max());
                        double noisyMean = noisy.Pixels.Average(v => (double)v);
                        if (noisyMean > 0) ratios.Add(clean.Pixels.Average(v => (double)v) / noisyMean);
                    }
            }
            else
                foreach (var path in train.Concat(test))
                {
                    var noisy = ImageLoader.Load(path);
                    sizes.Add($"{noisy.Width}×{noisy.Height}");
                    noisyMax = Math.Max(noisyMax, noisy.Pixels.Max());
                }
            ratios.Sort();
            string brightness = ratios.Count == 0 ? "(no ground truth)" : $"{ratios[ratios.Count / 2]:0.00}× (median over {ratios.Count} pairs)";
            Console.WriteLine($"{d.Name,-20} {$"{train.Count}/{d.TrainCount}",7} {$"{test.Count}/{d.TestCount}",7}  {string.Join(",", sizes),-11} {noisyMax,9:0.##}  {brightness}");
        }
        if (problems > 0) { Console.WriteLine($"✗ {problems} problem(s)"); return 1; }
        Console.WriteLine(missing == 0 ? $"✓ all {ExtDatasets.All.Count} datasets present and consistent"
                                       : $"✓ the {ExtDatasets.All.Count - missing} present datasets are consistent; {missing} not downloaded");
        return 0;
    }

    /// <summary>
    /// <c>stack-check</c>: for every stack dataset that is downloaded, opens every file's header and checks it against
    /// the published counts and declared axes (<see cref="ExtStacks"/>), checks each clean partner has the same layout,
    /// and decodes the first and last plane of the first file. Exit 1 on any disagreement; datasets not downloaded are
    /// listed, not failed.
    /// </summary>
    private static int StackCheck(Options o)
    {
        string root = o.String("root", "data/ext");
        string? only = o.StringOrNull("dataset");
        var datasets = only is null ? ExtStacks.All : [ExtStacks.Get(only)];
        int problems = 0, missing = 0;
        Console.WriteLine($"stack datasets in {root}");
        Console.WriteLine($"{"name",-26} {"files",11} {"planes",15}  {"axes",-5} {"plane size",-12} {"format",-8} first plane (min / mean / max)");
        foreach (var d in datasets)
        {
            if (!ExtStacks.IsPresent(root, d))
            {
                Console.WriteLine($"{d.Name,-26} not downloaded (tools/fetch_ext.sh {d.Name})");
                missing++;
                continue;
            }
            try
            {
                var summaries = ExtStacks.Inspect(root, d);
                var first = ExtStacks.Plan(root, d)[0];
                for (int g = 0; g < d.Groups.Count; g++)
                {
                    var (group, sum) = (d.Groups[g], summaries[g]);
                    string stats = "";
                    if (g == 0)
                    {
                        using var stack = ImageStack.Open(first.Noisy, group.Axes);
                        var plane = stack.ReadPlane(0);
                        stack.ReadPlane(stack.PlaneCount - 1);
                        if (first.Clean is not null)
                        {
                            using var clean = ImageStack.Open(first.Clean, group.Axes);
                            clean.ReadPlane(0);
                            clean.ReadPlane(clean.PlaneCount - 1);
                        }
                        stats = $"{plane.Pixels.Min():0.##} / {plane.Pixels.Average(v => (double)v):0.##} / {plane.Pixels.Max():0.##}";
                    }
                    string planes = group.Planes is long p ? $"{sum.Planes}/{p}" : $"{sum.Planes}";
                    string label = d.Groups.Count == 1 ? d.Name : $"{d.Name}[{g}]";
                    string sampled = sum.HeadersOpened < sum.Files ? $"  (headers of {sum.HeadersOpened} spread-out files; all {sum.Files} the same size)" : "";
                    Console.WriteLine($"{label,-26} {$"{sum.Files}/{group.Files}",11} {planes,15}  {group.Axes,-5} {string.Join(",", sum.PlaneSizes),-12} " +
                                      $"{string.Join(",", sum.Formats),-8} {stats}{sampled}");
                    if (sum.Files != group.Files) { Console.WriteLine($"  ✗ {label}: {sum.Files} files, expected {group.Files}"); problems++; }
                    if (group.Planes is long expected && sum.Planes != expected)
                    {
                        Console.WriteLine($"  ✗ {label}: {sum.Planes} planes, expected {expected}");
                        problems++;
                    }
                }
            }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException or IOException)
            {
                if (d.RefusedWith is { } expected && e.Message.Contains(expected, StringComparison.Ordinal))
                {
                    Console.WriteLine($"{d.Name,-26} refused, as recorded: {e.Message}");
                    continue;
                }
                Console.WriteLine($"  ✗ {d.Name}: {e.Message}");
                problems++;
                continue;
            }
            if (d.RefusedWith is { } refusal)
            {
                Console.WriteLine($"  ✗ {d.Name}: read without error, but it is recorded as refused ('{refusal}')");
                problems++;
            }
        }
        if (problems > 0) { Console.WriteLine($"✗ {problems} problem(s)"); return 1; }
        int present = datasets.Count - missing;
        Console.WriteLine(missing == 0 ? $"✓ all {datasets.Count} stack datasets present and consistent"
                                       : $"✓ the {present} present stack dataset(s) are consistent; {missing} not downloaded");
        return 0;
    }

    /// <summary>
    /// <c>stack-info</c>: what a TIFF or MRC stack holds, from its header and metadata: format, axes, shape, plane size
    /// and where the shape came from, plus the first plane's range. <c>--axes</c> checks a declaration against the file.
    /// </summary>
    private static int StackInfo(Options o)
    {
        string path = o.Required("in");
        using var stack = ImageStack.Open(path, o.StringOrNull("axes"));
        var plane = stack.ReadPlane(0);
        Console.WriteLine($"{Path.GetFileName(path)}: {stack.Format}, {stack.Layout.FullAxes}, {stack.Layout} " +
                          $"({stack.PlaneCount} planes of {stack.Width}×{stack.Height}; shape from {stack.Layout.Source})");
        Console.WriteLine($"first plane: min {plane.Pixels.Min():0.###}, mean {plane.Pixels.Average(v => (double)v):0.###}, max {plane.Pixels.Max():0.###}");
        return 0;
    }

    /// <summary>
    /// <c>bench --roofline</c> (systems brick S1): the machine's measured peaks, every convolution kernel shape DORA runs
    /// set against them, and a stack run's time per stage, so speed work targets the real limit.
    /// </summary>
    private static int BenchRoofline(Options o)
    {
        var peaks = Roofline.MeasurePeaks();
        Console.WriteLine($"machine: {peaks.Cores} threads, Vector<float> = {peaks.VectorBits} bits, AVX-512 {(System.Runtime.Intrinsics.Vector512.IsHardwareAccelerated ? "yes" : "no")}");
        Console.WriteLine($"{"peak",-22} {"1 thread",10} {"all threads",12}");
        foreach (var c in peaks.Compute) Console.WriteLine($"{c.Name,-22} {c.OneThread,7:0.0} GF {c.AllThreads,9:0.0} GF");
        foreach (var b in peaks.Bandwidth) Console.WriteLine($"{b.Name,-22} {b.OneThread,7:0.0} GB {b.AllThreads,9:0.0} GB");
        var kernels = Roofline.MeasureKernels(peaks);
        Console.WriteLine($"{"kernel",-9} {"shape",-20} {"GFLOP/s",8} {"ms",8} {"MB",7} {"flop/B",7} {"of compute",10} {"of bandwidth",12}  bound");
        foreach (var k in kernels)
            Console.WriteLine($"{k.Kernel,-9} {k.Shape,-20} {k.Gflops,8:0.0} {k.Seconds * 1e3,8:0.00} {k.Megabytes,7:0.00} {k.Intensity,7:0.0} {k.ComputeShare,10:P0} {k.BandwidthShare,12:P0}  {k.Bound}");
        var stack = Roofline.MeasureStack(DenoisingNet.Create(NetConfig.Default, seed: 5));
        Console.WriteLine($"stack run, per 512² page ({stack.Pages} pages): decode {stack.DecodeSeconds * 1e3:0.0} ms, inference {stack.InferSeconds * 1e3:0.0} ms, " +
                          $"normalize + map back {stack.OtherProcessingSeconds * 1e3:0.0} ms, encode + write {stack.EncodeWriteSeconds * 1e3:0.0} ms " +
                          $"(inference {stack.InferSeconds / stack.TotalSeconds:P0})");
        if (o.StringOrNull("json") is { } path)
        {
            var report = new { schema = 1, peaks, kernels = kernels.Select(k => new { k.Kernel, k.Shape, k.Gflop, k.Seconds, k.Gflops, k.Megabytes, k.Intensity, k.ComputeShare, k.BandwidthShare, k.Bound }), stack };
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(report, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"📝 {path}");
        }
        return 0;
    }

    /// <summary>
    /// <c>trace</c> (brick 57): every layer's output on a plane, normalized as <c>denoise</c> normalizes it, written for
    /// analysis outside DORA (<see cref="ActivationExport"/>).
    /// </summary>
    private static int TraceCommand(Options o)
    {
        ActivationExport.Run(o.Required("weights"), o.Required("in"), o.Required("out"), o.Int("plane", 0), Console.WriteLine);
        return 0;
    }

    /// <summary><c>info</c>: prints a weights file's version, architecture, size, save time and provenance.</summary>
    private static int Info(Options o)
    {
        if (o.Has("default-condition"))
        {
            Console.WriteLine(Recipes.DefaultCondition);
            return 0;
        }
        if (o.Has("default-n2v-pieces"))
        {
            Console.WriteLine(Recipes.DescribeN2vPieces());
            return 0;
        }
        if (o.Has("default-n2v-route"))
        {
            Console.WriteLine(Recipes.DescribeN2vRoute());
            return 0;
        }
        if (o.Has("default-timelapse"))
        {
            Console.WriteLine(Recipes.DefaultTimeLapse);
            return 0;
        }
        if (o.Has("default-volume"))
        {
            Console.WriteLine($"n2v={Recipes.DefaultVolume.N2v} supervised={Recipes.DefaultVolume.Supervised}");
            return 0;
        }
        if (o.Has("default-n2v"))
        {
            var n2v = Recipes.DefaultN2v;
            Console.WriteLine($"{n2v.Arch} select={n2v.Select} patience={n2v.Patience} keep={n2v.Keep}");
            return 0;
        }
        if (o.Has("default-arch"))
        {
            Console.WriteLine(NetConfig.Default.Architecture == NetArchitecture.UNet ? "unet" : "dilated");
            return 0;
        }
        var (net, info) = WeightsFile.Load(o.Required("weights"));
        Console.WriteLine($"model version : {info.ModelVersion}");
        Console.WriteLine($"architecture  : {info.Config}");
        Console.WriteLine($"parameters    : {net.ParameterCount:N0}");
        Console.WriteLine($"saved (UTC)   : {info.SavedUtc:yyyy-MM-dd HH:mm:ss}");
        Console.WriteLine($"provenance    : {info.Provenance}");
        Console.WriteLine($"content hash  : {WeightsFile.ContentHash(net)}");
        return 0;
    }

    /// <summary>
    /// <c>init</c> (brick 47): writes <see cref="RoutedNoise2Void.Untrained"/>, the independent-noise U-Net as routed
    /// training starts it for <c>--seed</c>, with N2V2's changes under <c>--n2v2-unet</c>, so <c>ext-eval</c> can score
    /// an arm's untrained network. Its provenance says it is untrained.
    /// </summary>
    private static int Init(Options o)
    {
        int seed = o.Int("seed", 1234);
        bool n2v2 = o.Has("n2v2-unet");
        var net = RoutedNoise2Void.Untrained(seed, n2v2);
        WeightsFile.Save(o.Required("out"), net,
            $"untrained: the routed independent-noise U-Net{(n2v2 ? " (N2V2's: no residual, no top skip)" : "")} as training starts it, " +
            $"seed {seed}; brick 47's untrained readout, not a denoiser");
        Console.WriteLine($"untrained {net.Config}, seed {seed}: {WeightsFile.ContentHash(net)}");
        return 0;
    }

    /// <summary>
    /// <c>step-time</c> (brick 49): the median wall time of one Noise2Void training step of the independent-noise U-Net as
    /// routed training builds it (with <c>--naf</c> / <c>--n2v2-unet</c> as given), via <see cref="PerformanceBench.TrainStep"/>,
    /// and of denoising one synthetic frame. Brick 50 fixes its step budgets from these before any run.
    /// </summary>
    private static int StepTime(Options o)
    {
        int runs = o.Int("runs", 5), batch = o.Int("batch", 16), patch = o.Int("patch", 64), frame = o.Int("frame", 512);
        if (runs < 1 || batch < 1 || patch < 16 || frame < 16) throw new ArgumentException("--runs, --batch, --patch and --frame must be positive (patch and frame at least 16).");
        var net = RoutedNoise2Void.Untrained(1, o.Has("n2v2-unet"), o.Has("naf"));
        var step = PerformanceBench.TrainStep(net, TrainingMode.Noise2Void, batch, patch, runs);
        var denoise = PerformanceBench.Denoise(net, frame, Math.Max(1, runs / 2));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{net.Config}: train step {step.MedianSeconds * 1000:F2} ms median (min {step.MinSeconds * 1000:F2}, {runs} runs, batch {batch} @ {patch}px); " +
            $"denoise {frame}x{frame} {denoise.MedianSeconds:F3} s median ({denoise.Runs} runs)"));
        return 0;
    }

    /// <summary>Shortens <paramref name="s"/> to <paramref name="n"/> characters, keeping the end (file names differ at the end).</summary>
    private static string Truncate(string s, int n) => s.Length <= n ? s : "…" + s[^(n - 1)..];

    /// <summary>
    /// Minimal "--key value" parser with no dependencies. Every option takes one value, or none when it is a flag
    /// (the next token is another option, or there is none). Unknown keys are refused (<see cref="RejectUnknown"/>).
    /// </summary>
    private sealed class Options
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

        public static Options Parse(IEnumerable<string> args)
        {
            // "--key value", or a bare "--flag" when the next token is another option or there is none (--vst, --per-image).
            var o = new Options();
            var tokens = args.ToList();
            for (int i = 0; i < tokens.Count; i++)
            {
                if (!tokens[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"Unexpected argument '{tokens[i]}'.");
                string key = tokens[i][2..];
                bool hasValue = i + 1 < tokens.Count && !tokens[i + 1].StartsWith("--", StringComparison.Ordinal);
                o._values[key] = hasValue ? tokens[++i] : "true";
            }
            return o;
        }

        /// <summary>
        /// Every option some command reads (brick 41): anything else is refused before any work starts, so a typo such as
        /// <c>--epoch 60</c> can't silently run with the default instead. Gate 6 checks the list against the names this
        /// file actually reads.
        /// </summary>
        public static readonly IReadOnlySet<string> Known = new HashSet<string>(StringComparer.Ordinal)
        {
        "adapt-steps", "along", "arch", "arm", "augment", "axes", "baseline", "batch", "bundled", "choose-threshold", "compare", "condition", "count", "data",
        "dataset", "default", "default-arch", "default-condition", "default-n2v", "default-n2v-pieces", "default-n2v-route", "default-timelapse", "default-volume",
        "depth", "describe", "dora", "drift", "ema", "epochs", "errors-to-stdout", "ext", "features", "first", "fmd", "fmd-categories", "fmd-frames",
        "cells", "filaments", "fmd-levels", "footprint", "frame", "frame-block", "frame-range", "frames", "height", "in", "init", "journey",
        "json", "keep", "label", "labels", "level", "levels", "lr", "mask-ratio", "mode", "models", "n2v", "n2v2", "n2v2-unet", "naf", "noise-guard", "noise-pair", "noise-readout", "noise-threshold",
        "offset", "once", "only", "out", "out-correlated", "own", "own-pattern", "pair", "patch", "patches", "patience", "peak", "per-frame", "per-image", "per-pair", "plane", "poll-ms",
        "precise", "precision-target", "predictions", "puncta", "q3b", "quick", "reference", "replacement", "report", "rho-x", "rho-y", "rho-z", "roofline", "root", "route", "runs", "save-last", "scores", "second", "seed",
        "select", "sequence", "set", "show", "sigma-scale", "size", "split", "stack", "steps", "steps-independent", "sweep", "struct", "subset", "tau", "threshold", "tile", "unet",
        "validation-range", "validation-seed", "volume", "vst", "warning-tau", "weights", "weights-clean", "weights-correlated", "width",
        };

        /// <summary>Throws if an option isn't one any command reads, naming the closest known one.</summary>
        public void RejectUnknown()
        {
            foreach (string key in _values.Keys)
            {
                if (Known.Contains(key)) continue;
                string? closest = Known.MinBy(k => Distance(k, key));
                string hint = closest is not null && Distance(closest, key) <= 2 ? $" Did you mean --{closest}?" : "";
                throw new ArgumentException($"Unknown option --{key}.{hint} (dora-bio help lists them.)");
            }
        }

        /// <summary>Levenshtein distance, for the "did you mean" hint.</summary>
        private static int Distance(string a, string b)
        {
            var d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) d[0, j] = j;
            for (int i = 1; i <= a.Length; i++)
                for (int j = 1; j <= b.Length; j++)
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            return d[a.Length, b.Length];
        }

        public bool Has(string key) => _values.ContainsKey(key);
        public string Required(string key) => _values.TryGetValue(key, out var v) ? v : throw new ArgumentException($"--{key} is required.");
        public string? StringOrNull(string key) => _values.GetValueOrDefault(key);
        public string String(string key, string fallback) => _values.GetValueOrDefault(key, fallback);

        public int Int(string key, int fallback) =>
            _values.TryGetValue(key, out var v) ? int.Parse(v, CultureInfo.InvariantCulture) : fallback;

        public double Double(string key, double fallback) =>
            _values.TryGetValue(key, out var v) ? double.Parse(v, CultureInfo.InvariantCulture) : fallback;

        /// <summary>The option's integer value, or null when it wasn't given (so the pipeline's default applies).</summary>
        public int? IntOrNull(string key) => _values.TryGetValue(key, out var v) ? int.Parse(v, CultureInfo.InvariantCulture) : null;

        /// <summary>The option's numeric value, or null when it wasn't given.</summary>
        public double? DoubleOrNull(string key) =>
            _values.TryGetValue(key, out var v) ? double.Parse(v, CultureInfo.InvariantCulture) : null;
    }
}
