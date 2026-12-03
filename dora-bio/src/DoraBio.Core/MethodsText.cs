using System.Globalization;
using System.Text;
using DoraBio.Core.IO;
using DoraBio.Core.Nn;

namespace DoraBio.Core;

/// <summary>
/// The routing decision a run made (brick 41's one decision per stack, or a single image's own check): the noise check
/// on <paramref name="Sampled"/> planes, <paramref name="Flagged"/> of them correlated, and whether the correlated-noise
/// network was used. Only exists when a second network was given; without one no noise check chooses anything.
/// </summary>
/// <param name="Correlated">True if every plane went to the correlated-noise network.</param>
/// <param name="Flagged">Sampled planes whose noise check said correlated.</param>
/// <param name="Sampled">Planes the noise check sampled.</param>
public sealed record RoutingDecision(bool Correlated, int Flagged, int Sampled);

/// <summary>One network a run was given, as the Methods paragraph describes it.</summary>
/// <param name="Config">Its architecture.</param>
/// <param name="ContentHash">Its content hash (<see cref="WeightsFile.ContentHash"/>), taken when the output was made.</param>
/// <param name="Provenance">Its weights file's provenance text, from which only the training record is quoted.</param>
public sealed record MethodsNetwork(NetConfig Config, string ContentHash, string Provenance);

/// <summary>
/// Everything the Methods paragraph states, and nothing else (brick 53). Every field is something the run already
/// recorded: no clock, no path, no measurement made for the paragraph.
/// </summary>
public sealed record MethodsFacts
{
    /// <summary>DORA's build (<see cref="Pipeline.Version"/>, which carries the git commit).</summary>
    public required string Version { get; init; }

    /// <summary>The input's file name (never its path).</summary>
    public required string InputName { get; init; }

    /// <summary>The input file's SHA-256, lowercase hex.</summary>
    public required string InputSha256 { get; init; }

    /// <summary>The output's file name (never its path).</summary>
    public required string OutputName { get; init; }

    /// <summary>The output file's SHA-256, lowercase hex.</summary>
    public required string OutputSha256 { get; init; }

    /// <summary>Planes denoised.</summary>
    public required int Planes { get; init; }

    /// <summary>Plane width, pixels.</summary>
    public required int Width { get; init; }

    /// <summary>Plane height, pixels.</summary>
    public required int Height { get; init; }

    /// <summary>The planes' layout as DORA used it (<see cref="StackLayout.ToString"/>, e.g. "T=40").</summary>
    public required string Layout { get; init; }

    /// <summary>The axis a multi-frame network took its neighbours along, or null for single-frame denoising.</summary>
    public char? WindowAxis { get; init; }

    /// <summary>The networks given: the main one first, then the correlated-noise one if any.</summary>
    public required IReadOnlyList<MethodsNetwork> Networks { get; init; }

    /// <summary>The routing decision, or null when one network was given (no noise check chose anything).</summary>
    public RoutingDecision? Routing { get; init; }

    /// <summary>The requested tile core, pixels (the run rounds it up to the network's alignment, and so does the text).</summary>
    public required int TileCore { get; init; }

    /// <summary>Whether the networks were applied to variance-stabilized intensities.</summary>
    public bool Vst { get; init; }

    /// <summary>A z-context network's blind z check on the input (brick 55), or null when it couldn't judge or the network isn't one.</summary>
    public AxialEstimate? Axial { get; init; }

    /// <summary>The facts of a report's run; the two hashes are the ones the report itself states.</summary>
    /// <param name="d">The report's data.</param>
    /// <param name="inputSha256">The input file's SHA-256.</param>
    /// <param name="outputSha256">The output file's SHA-256.</param>
    public static MethodsFacts From(DenoiseReportData d, string inputSha256, string outputSha256)
    {
        var networks = new List<MethodsNetwork> { new(d.Model.Net.Config, d.ModelHash, d.Model.Info.Provenance) };
        if (d.CorrelatedModel is { } c) networks.Add(new MethodsNetwork(c.Net.Config, d.CorrelatedModelHash!, c.Info.Provenance));
        return new MethodsFacts
        {
            Version = Pipeline.Version, InputName = Path.GetFileName(d.Input), InputSha256 = inputSha256,
            OutputName = Path.GetFileName(d.Output), OutputSha256 = outputSha256,
            Planes = d.Planes, Width = d.Size.Width, Height = d.Size.Height, Layout = d.Layout.ToString(),
            WindowAxis = d.WindowAxis, Networks = networks, Routing = d.CorrelatedModel is null ? null : d.Routing,
            TileCore = d.TileCore, Vst = d.Vst, Axial = d.Axial,
        };
    }
}

/// <summary>
/// The report's Methods paragraph (brick 53): one paragraph of plain prose a user can paste into a paper or a lab notebook,
/// composed only from <see cref="MethodsFacts"/>. It is deterministic (the same facts give the same text in any culture),
/// names files but never paths, quotes a model's training settings only from the record <c>Pipeline.TrainingRecord</c>
/// wrote into its weights file (never the free-text description before it, which can hold paths and names), and makes no
/// claim about quality and cites nothing.
/// </summary>
public static class MethodsText
{
    /// <summary>Where a training record starts in a weights file's provenance.</summary>
    private const string RecordStart = "trained by DORA ";

    /// <summary>Where a training record ends: its data fingerprint's image count.</summary>
    private const string RecordEnd = " images)";

    /// <summary>The clause routed training adds to each network's provenance.</summary>
    private const string RoutedStart = "routed (Q20): ";

    /// <summary>The paragraph for <paramref name="f"/>.</summary>
    public static string Compose(MethodsFacts f)
    {
        if (f.Networks.Count is < 1 or > 2) throw new ArgumentException("A run has one network, or two with routing.", nameof(f));
        if (f.Routing is not null && f.Networks.Count != 2) throw new ArgumentException("Routing needs two networks.", nameof(f));
        var ci = CultureInfo.InvariantCulture;
        var s = new StringBuilder();
        // File names only, whatever the caller passed: a lab's folder names never reach a paper.
        string inputName = FileName(f.InputName), outputName = FileName(f.OutputName);

        string planes = f.Planes == 1
            ? string.Create(ci, $"one plane of {f.Width} × {f.Height} pixels")
            : string.Create(ci, $"{f.Planes} planes of {f.Width} × {f.Height} pixels, {f.Layout}");
        s.Append(ci, $"The input {inputName} ({planes}) was denoised with DORA {f.Version}, {ModePhrase(f)}.");

        if (f.Networks.Count == 1)
        {
            var n = f.Networks[0];
            s.Append(ci, $" One network was given: {Architecture(n.Config)}, content hash {n.ContentHash}; {Training(n.Provenance)}.");
            s.Append(" No noise check chose between networks: every plane was denoised by this one.");
        }
        else
        {
            s.Append(" Two networks were given.");
            s.Append(ci, $" For planes whose noise DORA's noise check judges independent between pixels: {Architecture(f.Networks[0].Config)}, " +
                         $"content hash {f.Networks[0].ContentHash}; {Training(f.Networks[0].Provenance)}.");
            s.Append(ci, $" For planes whose noise it judges correlated between neighbouring pixels: {Architecture(f.Networks[1].Config)}, " +
                         $"content hash {f.Networks[1].ContentHash}; {Training(f.Networks[1].Provenance)}.");
            if (f.Routing is { } r)
            {
                string which = r.Correlated ? "second" : "first";
                if (f.Planes == 1 && r.Sampled == 1)
                    s.Append(ci, $" DORA's noise check judged this image's noise " +
                                 $"{(r.Flagged == 1 ? "correlated between neighbouring pixels" : "independent between pixels")}, " +
                                 $"so the {which} network denoised it.");
                else
                    s.Append(ci, $" DORA's noise check sampled {r.Sampled} of the {f.Planes} planes and judged {r.Flagged} of them correlated, " +
                                 $"so every plane was denoised by the {which} network.");
            }
        }

        var used = f.Networks[f.Routing?.Correlated == true ? 1 : 0].Config;
        if (used.ContextAxis == NetContextAxis.Z)
        {
            // Brick 55: the input's blind z check, flagged above its threshold (the output is still the chosen network's).
            if (f.Axial is { } a)
            {
                s.Append(string.Create(ci, $" DORA's blind z check measured a correlation of {a.Rho:0.00} between the input's noise in neighbouring slices " +
                                           $"at the same pixel, on {a.SlicePairs} pairs of neighbouring slices"));
                string threshold = AxialNoise.Threshold.ToString("0.00", ci);
                s.Append(a.Flagged
                    ? $", above its {threshold} threshold: a z-context network sees part of the noise its blind spot hides in the " +
                      "neighbouring slices, so Noise2Void may keep it. The output is still this network's."
                    : $" (at or below its {threshold} threshold).");
            }
            else s.Append(" DORA's blind z check could not judge the input's noise between slices.");
        }
        int align = used.TileAlignment, core = RoundUp(f.TileCore, align), margin = RoundUp(used.ReceptiveRadius, align);
        string why = align == 1 ? "the receptive radius of the network used"
            : string.Create(ci, $"the receptive radius of the network used, rounded up to a multiple of {align}");
        s.Append(ci, $" Inference ran in tiles with a {core} px core and a {margin} px margin ({why}, clipped at the image edge), which gives exactly the result of whole-image inference");
        s.Append(f.Vst ? ", and the networks were applied to variance-stabilized intensities." : ".");
        s.Append(ci, $" Input {inputName}: SHA-256 {f.InputSha256}. Output {outputName}: SHA-256 {f.OutputSha256}.");
        return s.ToString();
    }

    /// <summary>How the frames were fed to the network that denoised.</summary>
    private static string ModePhrase(MethodsFacts f)
    {
        var used = f.Networks[f.Routing?.Correlated == true ? 1 : 0].Config;
        // A z-context network (brick 55): the axis is read from its stored configuration, never from the run.
        if (used.ContextAxis == NetContextAxis.Z)
            return string.Create(CultureInfo.InvariantCulture, $"with a {used.WindowFrames}-slice window along Z (each slice with its neighbours)") +
                   (f.WindowAxis == 'I' ? ", the input's unlabelled planes taken as slices along Z" : "");
        if (f.WindowAxis is not { } axis || used.WindowFrames == 1) return "one plane at a time";
        return used.SkipsCentre
            ? $"from each plane's two neighbours along {axis} (skip-centre: the plane itself is not a network input)"
            : string.Create(CultureInfo.InvariantCulture, $"with a {used.WindowFrames}-frame window along {axis} (each plane with its neighbours)");
    }

    /// <summary>The architecture in words, from the configuration only.</summary>
    public static string Architecture(NetConfig c)
    {
        var ci = CultureInfo.InvariantCulture;
        int field = 2 * c.ReceptiveRadius + 1;
        string text;
        if (c.Architecture == NetArchitecture.UNet)
        {
            string features = string.Join("→", Enumerable.Range(0, c.Depth + 1).Select(l => (c.Features << l).ToString(ci)));
            text = string.Create(ci, $"a U-Net{(c.IsNaf ? " with one NAFNet-style block per level" : "")} (depth {c.Depth}, " +
                                     $"{features} features, receptive field up to {field} px)");
        }
        else
            text = string.Create(ci, $"a dilated CNN ({c.LayerCount} layers × {c.Features} features, dilations " +
                                     $"{string.Join("-", c.Dilations.Select(d => d.ToString(ci)))}, receptive field {field} px)");
        var traits = new List<string>();
        traits.Add(c.PredictsSignal ? "without a global residual"
            : c.SkipsCentre ? "with the neighbours' mean as its residual base" : "with a global residual");
        if (c.Architecture == NetArchitecture.UNet && !c.TopSkip) traits.Add("without a top skip");
        if (c.IsConditioned) traits.Add("noise-conditioned (FiLM)");
        string joined = traits.Count == 1 ? traits[0] : string.Join(", ", traits.Take(traits.Count - 1)) + " and " + traits[^1];
        return $"{text}, {joined}";
    }

    /// <summary>
    /// The training part of a network's description: the record <c>Pipeline.TrainingRecord</c> wrote (from "trained by
    /// DORA" to the data fingerprint's image count) and, after routed training, its routing clause, both quoted verbatim;
    /// or a plain statement that the file records none. Nothing is inferred.
    /// </summary>
    public static string Training(string provenance)
    {
        if (TrainingRecord(provenance) is not var (version, settings)) return "its training settings are not recorded in the model file";
        string text = $"it was trained by DORA {version} with the recorded settings \"{settings}\"";
        return RoutedClause(provenance) is { } routed ? $"{text} and the recorded routing \"{routed}\"" : text;
    }

    /// <summary>The training record's build and settings, or null if the provenance holds no complete record.</summary>
    public static (string Version, string Settings)? TrainingRecord(string provenance)
    {
        int start = provenance.IndexOf(RecordStart, StringComparison.Ordinal);
        if (start < 0) return null;
        string after = provenance[(start + RecordStart.Length)..];
        int colon = after.IndexOf(": ", StringComparison.Ordinal);
        if (colon <= 0) return null;
        string rest = after[(colon + 2)..];
        int end = rest.IndexOf(RecordEnd, StringComparison.Ordinal);
        return end < 0 ? null : (after[..colon], rest[..(end + RecordEnd.Length)]);
    }

    /// <summary>
    /// The routed-training clause: "routed (Q20): …" and the structured blind-spot segment that follows it for the
    /// correlated-noise network, or null. Other segments (the stopping rule, the epoch kept) are not part of it.
    /// </summary>
    public static string? RoutedClause(string provenance)
    {
        int start = provenance.IndexOf(RoutedStart, StringComparison.Ordinal);
        if (start < 0) return null;
        var segments = provenance[start..].Split("; ");
        var kept = new List<string> { segments[0] };
        kept.AddRange(segments.Skip(1).TakeWhile(x => x.StartsWith("structured blind spots", StringComparison.Ordinal)));
        return string.Join("; ", kept);
    }

    /// <summary>
    /// The last component of a path written with either separator (a Windows path reaches a Linux machine in a report's
    /// data too), so the paragraph never names a folder.
    /// </summary>
    public static string FileName(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];

    private static int RoundUp(int value, int multiple) => (value + multiple - 1) / multiple * multiple;
}
