namespace DoraBio.Core;

/// <summary>
/// What training does when a setting is left out: the defaults the quality passes decided. They live in the core
/// (brick 41) so the CLI and the app train the same recipe from the same request; <c>dora-bio info --default-…</c>
/// prints them, which is how gates 29, 35, 37 and 40 check them against the recorded verdicts.
/// </summary>
public static class Recipes
{
    /// <summary>
    /// Supervised training's default <c>--condition</c>. Quality pass Q13 decides it (gate 29 checks that it follows the
    /// recorded verdict): "noise" only if the conditioned U-Net met its pre-registered bar.
    /// </summary>
    public const string DefaultCondition = "none";

    /// <summary>
    /// <c>train --mode n2v</c>'s defaults: network, what picks the epoch, early-stop patience and which weights are kept.
    /// Quality pass Q2 decides them (gate 35 checks that they follow the recorded verdict).
    /// </summary>
    public static readonly (string Arch, string Select, int Patience, string Keep) DefaultN2v = ("dilated", "auto", 6, "best");

    /// <summary>
    /// <c>train --mode n2v</c>'s default <c>--route</c> when no recipe option is given: "auto" (route each training image by
    /// the noise check, <see cref="Training.RoutedNoise2Void"/>) since Q20 adopted Q19's routed design; "off" trains one
    /// network with <see cref="DefaultN2v"/>. Gate 37 checks that it follows the recorded Q20 verdict.
    /// </summary>
    public const string DefaultN2vRoute = "auto";

    /// <summary>
    /// <c>train --mode n2v</c>'s default for N2V2's U-Net: "residual", the U-Net with its global residual and top skip, or
    /// "n2v2", without them (<see cref="Nn.NetConfig.N2v2"/>). "n2v2" since brick 52 (gate 52 checks it follows the recorded
    /// verdict): brick 47 tested B2 and missed only its fixed-threshold recall bound; brick 52 re-checked it at matched
    /// precision, on MreB's validation images and then blind on the BioSR+ pits' test split, and both steps passed, so it was
    /// adopted directly, as pre-registered. It applies to single-frame routed Noise2Void's independent-noise network only:
    /// a single network takes N2V2's U-Net only when asked, and 3-frame training keeps the residual U-Net (N2V2's is a
    /// single-frame network). <c>--unet residual</c> trains the earlier default by name.
    /// </summary>
    public static readonly string DefaultN2vUNet = "n2v2";   // readonly, not const, as DefaultTimeLapse

    /// <summary>
    /// <c>train --mode n2v</c>'s default <c>--replacement</c> (brick 47; gate 47 checks it follows the recorded verdict):
    /// "neighbour" or N2V2's "median".
    /// </summary>
    public static readonly string DefaultReplacement = "neighbour";

    /// <summary>
    /// <c>train --mode n2v</c>'s default <c>--ema</c> (brick 48; gate 48 checks it follows the recorded verdict): null, no
    /// weight average, or the decay of the bias-corrected average (<see cref="Training.WeightAverage"/>).
    /// </summary>
    public static readonly float? DefaultEma = null;

    /// <summary>
    /// <c>train --mode n2v</c>'s default blocks in the independent-noise U-Net (brick 50 decides; gate 50 checks it): "conv",
    /// two 3 × 3 convolutions per level, or "naf", one NAF block per level (brick 49).
    /// </summary>
    public static readonly string DefaultN2vBlocks = "conv";

    /// <summary>
    /// Bricks 47, 48 and 50's defaults, as <c>info --default-n2v-pieces</c> prints them: "unet=… replacement=… ema=… blocks=…"
    /// (ema "off" or the decay).
    /// </summary>
    public static string DescribeN2vPieces() =>
        $"unet={DefaultN2vUNet} replacement={DefaultReplacement} ema={(DefaultEma is { } d ? d.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) : "off")} blocks={DefaultN2vBlocks}";

    /// <summary>What <see cref="DefaultN2vRoute"/> trains, as <c>info --default-n2v-route</c> prints it.</summary>
    public static string DescribeN2vRoute() => DefaultN2vRoute == "auto"
        ? "auto: independent → unet16 select=loss patience=0 keep=last; correlated → dilated24 struct=diamond-2 select=auto patience=6 keep=best"
        : "off";

    /// <summary>
    /// What training on a stack file does with neither a mode nor a frame count (brick 40's adoption rule,
    /// pre-registered in PATHWAY.md; gate 40 checks it against the recorded verdict): "none" refuses and asks for a mode,
    /// "n2n" is one-sided Noise2Noise (A2), "frames-3" the 3-frame spatiotemporal blind spot (A3), "skip-centre"
    /// skip-centre Noise2Noise (A4).
    /// </summary>
    public static readonly string DefaultTimeLapse = "none";   // readonly, not const: a const would make the other branches unreachable

    /// <summary>
    /// What <c>train</c> does on volumes by default (brick 56; gate 56 checks each follows its recorded verdict), for
    /// Noise2Void and for supervised training: "per-slice", or "z-context" (each slice with z ± 1, what
    /// <c>--frames 3 --along z</c> asks for). Brick 56 adopted it for neither (both failed validation on Planaria), so
    /// z context stays opt-in.
    /// </summary>
    public static readonly (string N2v, string Supervised) DefaultVolume = ("per-slice", "per-slice");

    /// <summary>
    /// Options that choose a recipe by hand. When one is given, Noise2Void trains the one network it describes instead of
    /// the routed default (<see cref="DefaultN2vRoute"/>).
    /// </summary>
    public static readonly IReadOnlyList<string> RecipeOptions =
        ["arch", "features", "depth", "select", "patience", "keep", "struct", "footprint", "subset", "init", "condition", "save-last", "vst"];
}
