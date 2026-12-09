using Xunit;

namespace DoraBio.Core.Tests;

/// <summary>
/// Test-gate names for the brick-by-brick build (see ../../bricks.sh and dora-bio/CLAUDE.md).
/// Every test class carries exactly one brick trait. A brick's gate runs only its own tests;
/// bricks.sh runs the gates in order, so lower bricks are proven before higher ones are trusted.
/// </summary>
internal static class Bricks
{
    public const string Trait = "Brick";

    public const string Scaffold = "0-scaffold";   // project wiring: every test class belongs to a brick

    public const string Nn = "1-nn";               // ConvLayer, DenoisingNet, AdamOptimizer, Simd
    public const string Data = "2-data";           // GrayImage, Normalization, Dihedral, BlindSpot, PatchSampler, Synthetic
    public const string IO = "3-io";               // TiffCodec, PngDecoder, ImageLoader, WeightsFile
    public const string Inference = "4-inference"; // Metrics, TiledInference, BilateralBaseline
    public const string Training = "5-training";   // Trainer, ValidationSet, ProgressiveTargets, JourneyLog, OnlineAdapter, DatasetLoader
    public const string Fmd = "12-fmd";            // FmdDataset: real FMD layouts, test-FOV exclusion, leakage guard
    public const string FmdEval = "13-fmd-eval";   // FmdBenchmark: test_mix protocol (8-bit scale, per-modality summary)
    public const string NoiseDiagnostic = "14-n2v-diagnostic";   // NoiseDiagnostics: correlated noise, from the noisy image alone
    public const string StructuredMask = "15-structured-mask";   // structured blind spots for correlated noise
    public const string Vst = "16-vst";                          // generalized Anscombe transform and its inverse
    public const string Calibration = "17-calibration";          // gain, offset and read noise from the image
    public const string PoolUpsample = "18-pool-upsample";       // 2×2 average pooling and nearest upsampling
    public const string UNet = "19-unet";                        // U-Net architecture, weights format 2
    public const string UNetTiling = "20-unet-tiling";           // exact tiled inference for the U-Net
    public const string ArchEval = "21-arch-eval";               // dilated CNN vs U-Net on FMD
    public const string Bench = "22-bench";                      // timings for denoise and training steps
    public const string BlockedConv = "23-blocked-conv";         // register-blocked convolution kernels
    public const string PerfBudget = "24-perf-budget";           // time budgets that fail on regressions
    public const string TiffStackWrite = "26-tiff-stack-write";  // multi-page TIFF writer
    public const string NoiseRouting = "27-q10-routing";         // quality pass Q10: route by noise level
    public const string CliBatch = "28-cli-batch";               // streamed stack and folder denoising
    public const string NoiseConditioning = "29-q13-conditioning"; // quality pass Q13: FiLM noise conditioning
    public const string ExtData = "30-ext-data";                 // public paired datasets (field validation)
    public const string ExtBench = "31-q18-ext-bench";           // quality pass Q18: DORA vs CARE and Noise2Void
    public const string QuantFidelity = "32-quant-fidelity";     // proportionality, bias, invented/erased spots
    public const string SelfSupervisedRecipe = "33-q12-n2v-recipe"; // quality pass Q12: the Noise2Void recipe
    public const string ExtData2 = "34-ext-data-2";            // benchmark data: stacks (TIFF/BigTIFF/MRC), manifest, licences
    public const string NoiseStop = "35-q2-n2v-stop";          // quality pass Q2: what chooses a Noise2Void run's weights
    public const string WideKernels = "36-roofline-wide";      // systems S1 + S2: roofline, 512-bit bit-identical kernels
    public const string Routing = "37-q19-routed";             // quality pass Q19: the U-Net with routing
    public const string Scoreboard = "38-scoreboard";          // the self-supervised scoreboard: DORA vs CAREamics N2V/N2V2
    public const string Temporal = "39-temporal";              // Noise2Noise from neighbouring frames, spatiotemporal blind spot
    public const string TimeLapseModes = "40-timelapse-modes";  // Track A: skip-centre Noise2Noise, the time-lapse modes on real data
    public const string PilotCore = "41-pilot-core";           // pilot readiness: stacks by their axes, nothing silently dropped
    public const string App = "42-app";                        // the Godot app to pilot level: the core pieces it shows and saves with
    public const string PairCheck = "43-pair-check";           // checking a result without ground truth from two captures; the Fiji bridge
    public const string PrePilot = "44-pre-pilot";             // pre-pilot safety and credibility: do no harm, seeds, CAREamics as documented, the exam
    public const string PosteriorBlend = "45-posterior-blend"; // quality pass Q3: the per-pixel posterior blend and its trust map
    public const string N2v2Pieces = "46-n2v2-pieces";         // N2V2's pieces: median replacement, the U-Net without residual and top skip
    public const string N2v2Ablation = "47-n2v2-ablation";     // quality pass: N2V2's pieces against the routed default, three seeds
    public const string Ema = "48-ema";                         // quality pass: a bias-corrected weight average (EMA), three seeds
    public const string NafBlocks = "49-naf-blocks";           // NAFNet-style blocks in the U-Net: kernels, graph, exact tiling, format 7
    public const string PilotIo = "53-pilot-io";               // build: the report's Methods paragraph and the watch folder
    public const string Q3bBlend = "54-q3b-blend";             // quality pass Q3b: the blend with a noise estimate that sees correlation
    public const string B2Recheck = "52-b2-recheck";           // quality pass: B2 re-checked at matched precision; adopted, so routed Noise2Void defaults to N2V2's U-Net
    public const string SpotCurves = "51-spot-curves";         // spot detection swept over thresholds, chance from toroidal shifts, M1 and M2
    public const string ZContext = "55-z-context";             // build: each slice with its neighbours along Z, weights format 8, the z noise checks
    public const string ZVsSlice = "56-z-vs-slice";            // quality pass: z context against per slice on Tribolium and Planaria, three seeds
    public const string Trace = "57-trace";                    // build: every layer's output exported for probing, and matched noise pairs
}

[Trait(Bricks.Trait, Bricks.Scaffold)]
public class BrickWiringTests
{
    private static readonly HashSet<string> Known =
        [Bricks.Scaffold, Bricks.Nn, Bricks.Data, Bricks.IO, Bricks.Inference, Bricks.Training, Bricks.Fmd, Bricks.FmdEval,
         Bricks.NoiseDiagnostic, Bricks.StructuredMask, Bricks.Vst, Bricks.Calibration,
         Bricks.PoolUpsample, Bricks.UNet, Bricks.UNetTiling, Bricks.ArchEval,
         Bricks.Bench, Bricks.BlockedConv, Bricks.PerfBudget, Bricks.TiffStackWrite, Bricks.NoiseRouting, Bricks.CliBatch, Bricks.NoiseConditioning, Bricks.ExtData, Bricks.ExtBench, Bricks.QuantFidelity, Bricks.SelfSupervisedRecipe, Bricks.ExtData2, Bricks.NoiseStop, Bricks.WideKernels, Bricks.Routing, Bricks.Scoreboard, Bricks.Temporal, Bricks.TimeLapseModes, Bricks.PilotCore, Bricks.App, Bricks.PairCheck, Bricks.PrePilot, Bricks.PosteriorBlend, Bricks.N2v2Pieces, Bricks.N2v2Ablation, Bricks.Ema, Bricks.NafBlocks, Bricks.SpotCurves, Bricks.B2Recheck, Bricks.PilotIo, Bricks.Q3bBlend, Bricks.ZContext, Bricks.ZVsSlice, Bricks.Trace];

    /// <summary>An untagged test would silently run in no gate, so treat a missing or unknown brick as a build error.</summary>
    [Xunit.Fact]
    public void EveryTestClassBelongsToExactlyOneKnownBrick()
    {
        var testClasses = typeof(BrickWiringTests).Assembly.GetTypes()
            .Where(t => t.GetMethods().Any(m => m.GetCustomAttributes(typeof(Xunit.FactAttribute), inherit: true).Length > 0))
            .ToList();
        Xunit.Assert.NotEmpty(testClasses);

        foreach (var type in testClasses)
        {
            var bricks = type.GetCustomAttributesData()
                .Where(a => a.AttributeType == typeof(Xunit.TraitAttribute) && (string?)a.ConstructorArguments[0].Value == Bricks.Trait)
                .Select(a => (string?)a.ConstructorArguments[1].Value)
                .ToList();
            Xunit.Assert.True(bricks.Count == 1, $"{type.Name} must have exactly one [Trait(Bricks.Trait, ...)], found {bricks.Count}.");
            Xunit.Assert.True(Known.Contains(bricks[0]!), $"{type.Name} uses unknown brick '{bricks[0]}'.");
        }
    }
}

