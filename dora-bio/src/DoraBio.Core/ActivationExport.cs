using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using DoraBio.Core.Data;
using DoraBio.Core.IO;
using DoraBio.Core.Nn;

namespace DoraBio.Core;

/// <summary>What an exported trace records about the plane it came from (brick 57).</summary>
/// <param name="FileName">The input's file name (never its path).</param>
/// <param name="Sha256">SHA-256 of the input file's bytes, lowercase hex.</param>
/// <param name="Plane">The plane traced, by storage index (0 for a single image).</param>
/// <param name="Map">The percentile map that normalized the plane, as <c>denoise</c> normalizes it.</param>
/// <param name="NoiseCheck">DORA's noise check on the raw plane (brick 14), or null where the plane is too small for it.</param>
public sealed record TraceSource(string FileName, string Sha256, int Plane, IntensityMap Map, NoiseDiagnosis? NoiseCheck);

/// <summary>
/// Brick 57: exports what a network computes on a plane, layer by layer, for analysis outside DORA (the Bio-Dora probing
/// study reads it with numpy alone). One folder per traced plane:
/// <code>
/// trace.json          what everything is: format, DORA build, the input (name, SHA-256, plane, normalization, noise
///                     check), the network (description, content hash, parameter count) and every layer's shape and offsets
/// input.f32           the normalized plane the network was given, [H, W]
/// layer_NN_NAME.f32   each convolution's output, [C, H_l, W_l], after ReLU except the last
/// output.f32          the denoised plane in the normalized domain, [H, W] (bit for bit what denoise computes there)
/// parameters.f32      the network's parameters in DORA's order (each layer: weights [out][in][3][3], then biases)
/// </code>
/// Every .f32 file is raw little-endian float32, channel-major then row-major, with no header: its shape is in trace.json.
/// The normalization is <c>denoise</c>'s (the plane's own 0.1 and 99.9 percentiles), so the layers hold what the network
/// computes when DORA denoises that plane; the trace runs on the whole plane at once, which exact tiling makes the same.
/// </summary>
public static class ActivationExport
{
    /// <summary>The <c>format</c> field of trace.json.</summary>
    public const string FormatName = "dora-bio-trace";

    /// <summary>The <c>version</c> field of trace.json; raised on any change a reader would need to know about.</summary>
    public const int FormatVersion = 1;

    /// <summary>
    /// Traces one raw plane as <c>denoise</c> sees it: normalized by its own percentiles, then one whole-plane forward pass.
    /// </summary>
    /// <param name="net">A traceable network (<see cref="DenoisingNet.EnsureTraceable"/>).</param>
    /// <param name="raw">The plane in its original units.</param>
    /// <returns>The trace and the map that normalized the plane.</returns>
    public static (NetTrace Trace, IntensityMap Map) TracePlane(DenoisingNet net, GrayImage raw)
    {
        var map = Normalization.FromPercentiles(raw.Pixels);
        var input = Normalization.Apply(raw, map);
        return (net.Trace(input.Pixels, raw.Height, raw.Width, net.CreateWorkspace()), map);
    }

    /// <summary>Writes one trace into <paramref name="directory"/> (created if needed; files of the same names are replaced).</summary>
    /// <param name="directory">The plane's folder.</param>
    /// <param name="trace">From <see cref="TracePlane"/> or <see cref="DenoisingNet.Trace"/>.</param>
    /// <param name="net">The network that made it (its parameters are written too).</param>
    /// <param name="source">What the plane was.</param>
    /// <exception cref="NotSupportedException">A big-endian machine: the files are defined as little-endian.</exception>
    public static void Write(string directory, NetTrace trace, DenoisingNet net, TraceSource source)
    {
        if (!BitConverter.IsLittleEndian) throw new NotSupportedException("trace writes little-endian float32 and this machine is big-endian.");
        Directory.CreateDirectory(directory);
        WriteFloats(Path.Combine(directory, "input.f32"), trace.Input);
        WriteFloats(Path.Combine(directory, "output.f32"), trace.Output);
        WriteFloats(Path.Combine(directory, "parameters.f32"), net.Parameters);
        foreach (var layer in trace.Layers) WriteFloats(Path.Combine(directory, LayerFile(layer)), layer.Values);

        using var stream = File.Create(Path.Combine(directory, "trace.json"));
        using var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        json.WriteStartObject();
        json.WriteString("format", FormatName);
        json.WriteNumber("version", FormatVersion);
        json.WriteString("dora_bio", Pipeline.Version);
        json.WriteStartObject("input");
        json.WriteString("file", source.FileName);
        json.WriteString("sha256", source.Sha256);
        json.WriteNumber("plane", source.Plane);
        json.WriteNumber("height", trace.Height);
        json.WriteNumber("width", trace.Width);
        json.WriteStartObject("normalization");
        json.WriteString("rule", "(raw - low) / (high - low), low and high the plane's 0.1 and 99.9 percentiles, as denoise");
        json.WriteNumber("low", source.Map.Low);
        json.WriteNumber("high", source.Map.High);
        json.WriteEndObject();
        if (source.NoiseCheck is { } check)
        {
            json.WriteStartObject("noise_check");
            json.WriteNumber("right1", check.Right1);
            json.WriteNumber("down1", check.Down1);
            json.WriteNumber("diagonal1", check.Diagonal1);
            json.WriteNumber("right2", check.Right2);
            json.WriteNumber("down2", check.Down2);
            json.WriteNumber("tiles_used", check.TilesUsed);
            json.WriteNumber("threshold", NoiseDiagnostics.CorrelatedThreshold);
            json.WriteBoolean("correlated", check.Correlated);
            json.WriteEndObject();
        }
        else json.WriteNull("noise_check");
        json.WriteString("file_normalized", "input.f32");
        json.WriteEndObject();

        var config = net.Config;
        json.WriteStartObject("network");
        json.WriteString("description", config.ToString());
        json.WriteString("architecture", config.Architecture == NetArchitecture.UNet ? "unet" : "dilated");
        json.WriteNumber("features", config.Features);
        json.WriteNumber("depth", config.Depth);
        json.WriteBoolean("top_skip", config.TopSkip);
        json.WriteString("output_rule", config.PredictsSignal ? "output = last layer" : "output = input - last layer");
        json.WriteString("content_hash", WeightsFile.ContentHash(net));
        json.WriteNumber("parameter_count", net.ParameterCount);
        json.WriteString("parameters_file", "parameters.f32");
        json.WriteEndObject();

        json.WriteStartArray("layers");
        foreach (var layer in trace.Layers)
        {
            json.WriteStartObject();
            json.WriteNumber("index", layer.Index);
            json.WriteString("name", layer.Name);
            json.WriteString("file", LayerFile(layer));
            json.WriteNumber("in_channels", layer.InChannels);
            json.WriteNumber("channels", layer.Channels);
            json.WriteNumber("height", layer.Height);
            json.WriteNumber("width", layer.Width);
            json.WriteNumber("level", layer.Level);
            json.WriteNumber("dilation", layer.Dilation);
            json.WriteNumber("weight_offset", layer.WeightOffset);
            json.WriteNumber("bias_offset", layer.BiasOffset);
            json.WriteBoolean("relu", layer.Relu);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteString("output_file", "output.f32");
        json.WriteEndObject();
    }

    /// <summary>A layer's file name: layer_NN_NAME.f32, NN its index with two digits, so a listing sorts in layer order.</summary>
    /// <param name="layer">The traced layer.</param>
    public static string LayerFile(TracedLayer layer) => $"layer_{layer.Index:D2}_{layer.Name}.f32";

    /// <summary>
    /// <c>dora-bio trace</c>: traces one image (into <paramref name="output"/> itself) or every supported image directly in
    /// a folder (each into <c>output/&lt;file stem&gt;/</c>, in ordinal name order). The network is checked before anything
    /// is read, and a plane is written only after its trace succeeded.
    /// </summary>
    /// <param name="weights">A weights file.</param>
    /// <param name="input">An image or stack (.tif, .tiff, .mrc, .png), or a folder of .tif, .tiff and .png files.</param>
    /// <param name="output">The folder to write into.</param>
    /// <param name="plane">The plane of each stack to trace, by storage index (0: the first; a PNG has only plane 0).</param>
    /// <param name="log">Receives one line per traced plane and a summary.</param>
    /// <returns>The number of planes traced.</returns>
    /// <exception cref="ArgumentException">An untraceable network, a plane past the end, an empty folder, or two inputs
    /// whose stems would share a folder.</exception>
    public static int Run(string weights, string input, string output, int plane, Action<string> log)
    {
        if (plane < 0) throw new ArgumentException("--plane counts from 0.");
        var (net, _) = WeightsFile.Load(weights);
        DenoisingNet.EnsureTraceable(net.Config);

        List<(string File, string Directory)> jobs;
        if (Directory.Exists(input))
        {
            var files = Directory.GetFiles(input).Where(ImageLoader.IsSupported).Order(StringComparer.Ordinal).ToList();
            if (files.Count == 0) throw new ArgumentException($"{input} holds no .tif, .tiff or .png images.");
            var clash = files.GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
            if (clash is not null)
                throw new ArgumentException($"{string.Join(" and ", clash.Select(Path.GetFileName))} would share the folder '{clash.Key}': rename one.");
            jobs = files.Select(f => (f, Path.Combine(output, Path.GetFileNameWithoutExtension(f)))).ToList();
        }
        else if (File.Exists(input)) jobs = [(input, output)];
        else throw new FileNotFoundException($"{input}: no such file or folder.");

        foreach (var (file, directory) in jobs)
        {
            var raw = ReadPlane(file, plane);
            var (trace, map) = TracePlane(net, raw);
            NoiseDiagnosis? check;
            try { check = NoiseDiagnostics.Diagnose(raw); }
            catch (ArgumentException) { check = null; }   // too small for the noise check
            string sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();
            Write(directory, trace, net, new TraceSource(Path.GetFileName(file), sha, plane, map, check));
            log($"🔬 traced {Path.GetFileName(file)} (plane {plane}, {raw.Width}×{raw.Height}, {trace.Layers.Count} layers) into {directory}");
        }
        log($"🔬 {jobs.Count} plane(s) traced with {net.Config} ({WeightsFile.ContentHash(net)})");
        return jobs.Count;
    }

    /// <summary>One plane of an image or stack: a PNG is one plane; TIFF and MRC go through <see cref="ImageStack"/>.</summary>
    private static GrayImage ReadPlane(string path, int plane)
    {
        string name = Path.GetFileName(path);
        if (string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
        {
            if (plane != 0) throw new ArgumentException($"{name} is a PNG, one plane: --plane {plane} is past it.");
            return ImageLoader.Load(path);
        }
        using var stack = ImageStack.Open(path);
        if (plane >= stack.PlaneCount)
            throw new ArgumentException($"{name} has {stack.PlaneCount} plane(s): --plane {plane} is past the last (planes count from 0).");
        return stack.ReadPlane(plane);
    }

    private static void WriteFloats(string path, float[] values)
    {
        using var file = File.Create(path);
        file.Write(MemoryMarshal.AsBytes(values.AsSpan()));
    }
}
