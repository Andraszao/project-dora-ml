using DoraBio.Core.Data;
using DoraBio.Core.Nn;

namespace DoraBio.Core.Training;

/// <summary>Which half of a routed Noise2Void recipe a network serves.</summary>
public enum NoiseKind
{
    /// <summary>Images whose noise check says the noise is independent from pixel to pixel (or that are too small to judge).</summary>
    Independent,

    /// <summary>Images whose noise check says the noise is correlated between neighbouring pixels.</summary>
    Correlated,
}

/// <summary>One network of a routed recipe: its architecture, training settings and blind-spot footprint.</summary>
/// <param name="Kind">The images it serves.</param>
/// <param name="Network">Architecture.</param>
/// <param name="Trainer">Training settings.</param>
/// <param name="Footprint">Structured blind-spot footprint, or null for plain blind spots.</param>
public sealed record RoutedRecipe(NoiseKind Kind, NetConfig Network, TrainerConfig Trainer, MaskFootprint? Footprint);

/// <summary>One trained network of a routed run.</summary>
/// <param name="Kind">The images it serves.</param>
/// <param name="WeightsPath">Where its weights were written.</param>
/// <param name="Images">Training images it saw.</param>
/// <param name="Result">The trainer's result.</param>
public sealed record RoutedNetwork(NoiseKind Kind, string WeightsPath, int Images, TrainingResult Result);

/// <summary>
/// DORA's default Noise2Void recipe since Q20 (quality pass Q19's routed design, adopted once CARE 2D's floor was
/// dropped). Every training image gets the noise check (<see cref="NoiseDiagnostics"/>): images it calls independent
/// train the U-Net under Q2's rule C (16 base features, depth 2, all epochs, last epoch kept, no ground truth in the
/// choice), images it calls correlated train P3's network (the dilated stack with diamond-2 structured blind spots, today's
/// epoch rule). <c>denoise --weights-correlated</c> then routes each frame the same way. On FMD this scored 33.24 dB on
/// raw test_mix without any ground truth (docs/RESULTS.md).
/// </summary>
public static class RoutedNoise2Void
{
    /// <summary>The network for images with independent noise, built on <paramref name="baseConfig"/>'s budget and seed.</summary>
    /// <param name="baseConfig">Budget, batch, patch, learning rate, masking and seed.</param>
    /// <param name="inputFrames">1, or 3 for the spatiotemporal blind spot on a time-lapse (brick 39).</param>
    /// <param name="n2v2UNet">N2V2's U-Net (brick 46, <see cref="NetConfig.N2v2"/>): no residual, no top skip. Single-frame only.</param>
    /// <param name="naf">NAF blocks (brick 49, <see cref="NetConfig.NafUNet"/>) in place of the convolutions. Single-frame only.</param>
    /// <param name="steps">Steps per epoch for this network alone (brick 49's <c>--steps-independent</c>); null: the base config's.</param>
    /// <param name="alongZ">Brick 55: the 3 input planes are a slice and its neighbours along Z (<see cref="NetConfig.ZContext"/>),
    /// the residual U-Net; <paramref name="inputFrames"/> must be 3.</param>
    public static RoutedRecipe Independent(TrainerConfig baseConfig, int inputFrames = 1, bool n2v2UNet = false, bool naf = false, int? steps = null,
        bool alongZ = false)
    {
        if ((n2v2UNet || naf) && inputFrames != 1) throw new ArgumentException("N2V2's U-Net and NAF blocks are for single frames.", nameof(inputFrames));
        if (alongZ && inputFrames != 3) throw new ArgumentException("A z-context network takes 3 slices.", nameof(inputFrames));
        if (steps is < 1) throw new ArgumentOutOfRangeException(nameof(steps));
        var unet = naf ? NetConfig.NafUNet(16, 2)
            : alongZ ? NetConfig.ZContext(NetConfig.UNet(16, 2)) : NetConfig.UNet(16, 2) with { InputFrames = inputFrames };
        return new(NoiseKind.Independent, n2v2UNet ? NetConfig.N2v2(unet) : unet,
            baseConfig with
            {
                Mode = TrainingMode.Noise2Void, Selection = ValidationSignal.Loss, EarlyStopPatience = int.MaxValue, KeepLastEpoch = true,
                StepsPerEpoch = steps ?? baseConfig.StepsPerEpoch,
            },
            null);
    }

    /// <summary>
    /// The independent-noise U-Net exactly as <see cref="Train"/> starts it for <paramref name="seed"/>, before any step
    /// (brick 47's untrained readout): <see cref="DenoisingNet.Create"/> on <see cref="Independent"/>'s network with the
    /// training seed. Untrained, a network with the residual outputs about its input, one without it about 0.
    /// </summary>
    /// <param name="seed">The training seed (<see cref="TrainerConfig.Seed"/>).</param>
    /// <param name="n2v2UNet">N2V2's U-Net (no residual, no top skip) instead of the default.</param>
    /// <param name="naf">NAF blocks (brick 49).</param>
    public static DenoisingNet Untrained(int seed, bool n2v2UNet = false, bool naf = false)
    {
        var recipe = Independent(new TrainerConfig { Seed = seed }, 1, n2v2UNet, naf);
        return DenoisingNet.Create(recipe.Network, recipe.Trainer.Seed);
    }

    /// <summary>The network for images with correlated noise (P3's), built on <paramref name="baseConfig"/>'s budget and seed.</summary>
    /// <param name="baseConfig">Budget, batch, patch, learning rate, masking and seed.</param>
    /// <param name="inputFrames">1, or 3 for the spatiotemporal blind spot on a time-lapse (brick 39).</param>
    /// <param name="alongZ">Brick 55: the 3 input planes are a slice and its neighbours along Z; <paramref name="inputFrames"/> must be 3.
    /// The structured blind spots mask the centre slice only, as they mask the centre frame.</param>
    public static RoutedRecipe Correlated(TrainerConfig baseConfig, int inputFrames = 1, bool alongZ = false)
    {
        if (alongZ && inputFrames != 3) throw new ArgumentException("A z-context network takes 3 slices.", nameof(inputFrames));
        return new(NoiseKind.Correlated, alongZ ? NetConfig.ZContext(NetConfig.Default) : NetConfig.Default with { InputFrames = inputFrames },
            baseConfig with { Mode = TrainingMode.Noise2Void }, StructuredMasking.DefaultFootprint);
    }

    /// <summary>Splits images by their noise-check verdicts: true → correlated; false or null (too small to judge) → independent.</summary>
    /// <exception cref="ArgumentException">Not one verdict per image.</exception>
    public static (List<ImagePair> Independent, List<ImagePair> Correlated) Split(IReadOnlyList<ImagePair> images, IReadOnlyList<bool?> verdicts)
    {
        if (verdicts.Count != images.Count) throw new ArgumentException("One verdict per image is needed.", nameof(verdicts));
        var independent = new List<ImagePair>();
        var correlated = new List<ImagePair>();
        for (int i = 0; i < images.Count; i++) (verdicts[i] == true ? correlated : independent).Add(images[i]);
        return (independent, correlated);
    }

    /// <summary>Where the correlated-image network goes next to <paramref name="outPath"/>: <c>w.bin</c> → <c>w.correlated.bin</c>.</summary>
    public static string CorrelatedPath(string outPath) =>
        Path.Combine(Path.GetDirectoryName(outPath) ?? "", Path.GetFileNameWithoutExtension(outPath) + ".correlated" + Path.GetExtension(outPath));

    /// <summary>Fewest images a kind needs to get a network of its own (brick 41); see <see cref="MinimumShare"/>.</summary>
    public const int MinimumImages = 3;

    /// <summary>Smallest share of the set a kind needs to get a network of its own (brick 41).</summary>
    public const double MinimumShare = 0.05;

    /// <summary>
    /// Folds a kind with too few images into the other (brick 41): a network trained on one or two images, or on a few
    /// percent of a set, learns those images rather than their kind of noise, and one odd frame of a stack shouldn't get a
    /// network of its own. A kind needs at least <paramref name="minimumImages"/> images and <see cref="MinimumShare"/> of
    /// the set; otherwise its images join the majority, and the returned note says so (null when nothing moved).
    /// </summary>
    public static (List<ImagePair> Independent, List<ImagePair> Correlated, string? Note) Coherent(
        List<ImagePair> independent, List<ImagePair> correlated, int minimumImages = MinimumImages)
    {
        if (independent.Count == 0 || correlated.Count == 0) return (independent, correlated, null);
        int total = independent.Count + correlated.Count;
        int needed = Math.Max(minimumImages, (int)Math.Ceiling(MinimumShare * total));
        bool fewCorrelated = correlated.Count < needed && correlated.Count <= independent.Count;
        bool fewIndependent = !fewCorrelated && independent.Count < needed;
        if (fewCorrelated)
            return ([.. independent, .. correlated], [], $"{correlated.Count} of {total} images look correlated, too few for a network of their own (needs {needed}); they train with the rest");
        if (fewIndependent)
            return ([], [.. correlated, .. independent], $"{independent.Count} of {total} images look independent, too few for a network of their own (needs {needed}); they train with the rest");
        return (independent, correlated, null);
    }

    /// <summary>
    /// Trains the routed recipe: one network per kind of image present. A set of one kind gives one network at
    /// <paramref name="outPath"/>; a mixed set gives the independent-image network at <paramref name="outPath"/> and the
    /// correlated-image one at <paramref name="correlatedPath"/> (default <see cref="CorrelatedPath"/>). A kind with too
    /// few images joins the other (<see cref="Coherent"/>).
    /// </summary>
    /// <param name="images">Normalized training images.</param>
    /// <param name="baseConfig">Budget, batch, patch, learning rate, masking and seed shared by both networks.</param>
    /// <param name="outPath">Weights path.</param>
    /// <param name="description">What the data is, for the weights' provenance and the journey log.</param>
    /// <param name="journalPath">Journey log, or null.</param>
    /// <param name="onEpoch">Called after every epoch with the kind being trained.</param>
    /// <param name="correlatedPath">Path for the correlated-image network of a mixed set.</param>
    /// <param name="verdicts">Noise-check verdicts if already computed.</param>
    /// <param name="minimumImages">Fewest images a kind needs for its own network (<see cref="Coherent"/>).</param>
    /// <param name="onNotice">Optional: called when a kind is folded into the other.</param>
    /// <param name="cancellation">Stops the network in training after its current step (it keeps what it had); the other isn't started.</param>
    /// <param name="n2v2UNet">
    /// N2V2's U-Net for the independent-image network (brick 46). The correlated-image network is the dilated stack, which
    /// has no skip to remove, and keeps its residual. <paramref name="baseConfig"/>'s blind-spot replacement reaches both.
    /// </param>
    /// <param name="naf">NAF blocks in the independent-image U-Net (brick 49).</param>
    /// <param name="independentSteps">Steps per epoch for the independent-image network alone (brick 49); the correlated one keeps
    /// <paramref name="baseConfig"/>'s.</param>
    /// <param name="alongZ">Brick 55: the images are slices with their neighbours along Z (<see cref="Data.Sequences.Volume"/>), so both
    /// networks are z-context networks (each image is still routed by its centre slice).</param>
    /// <exception cref="ArgumentException">No images, or z context on images without two neighbours each.</exception>
    public static List<RoutedNetwork> Train(IReadOnlyList<ImagePair> images, TrainerConfig baseConfig, string outPath, string description,
        string? journalPath = null, Action<NoiseKind, EpochReport>? onEpoch = null, string? correlatedPath = null, IReadOnlyList<bool?>? verdicts = null,
        int minimumImages = MinimumImages, Action<string>? onNotice = null, CancellationToken cancellation = default, bool n2v2UNet = false,
        bool naf = false, int? independentSteps = null, bool alongZ = false)
    {
        if (images.Count == 0) throw new ArgumentException("No training images.", nameof(images));
        int frames = images[0].FrameCount;   // 3 for a time-lapse trained with the spatiotemporal blind spot, or a volume along Z
        verdicts ??= StructuredMasking.Diagnose(images);
        var (split, correlatedSplit) = Split(images, verdicts);
        var (independent, correlated, note) = Coherent(split, correlatedSplit, minimumImages);
        if (note is not null) onNotice?.Invoke(note);
        bool mixed = independent.Count > 0 && correlated.Count > 0;
        var trained = new List<RoutedNetwork>();
        foreach (var (recipe, part) in new[] { (Independent(baseConfig, frames, n2v2UNet, naf, independentSteps, alongZ), independent), (Correlated(baseConfig, frames, alongZ), correlated) })
        {
            if (part.Count == 0) continue;
            if (cancellation.IsCancellationRequested && trained.Count > 0) break;   // the first network kept what it had; don't start the second
            string path = recipe.Kind == NoiseKind.Correlated && mixed ? correlatedPath ?? CorrelatedPath(outPath) : outPath;
            var data = recipe.Footprint is null ? part : StructuredMasking.Assign(part, StructuredMaskMode.Always, recipe.Footprint);
            string kind = (recipe.Kind == NoiseKind.Independent
                ? "routed (Q20): images whose noise check says independent; U-Net under Q2's rule C"
                  + (recipe.Network.IsNaf ? " with NAF blocks" : "")
                  + (recipe.Network.PredictsSignal ? " (N2V2's: no residual, no top skip)" : "")
                  + (independentSteps is { } s ? $", {s} steps per epoch" : "")
                : $"routed (Q20): images whose noise check says correlated; structured blind spots ({recipe.Footprint})")
                + (recipe.Trainer.Replacement == BlindSpotReplacement.Median ? "; median blind-spot replacement (N2V2)" : "");
            var net = DenoisingNet.Create(recipe.Network, recipe.Trainer.Seed);   // for the U-Net, what Untrained gives
            var result = TrainingJob.Run(net, data, recipe.Trainer,
                new TrainingJobOptions { DatasetDescription = $"{description}; {part.Count} of {images.Count} images, {kind}", WeightsPath = path, JournalPath = journalPath },
                report => onEpoch?.Invoke(recipe.Kind, report), cancellation);
            trained.Add(new RoutedNetwork(recipe.Kind, path, part.Count, result));
        }
        return trained;
    }
}
