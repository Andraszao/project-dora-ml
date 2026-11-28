using DoraBio.Core.Data;
using DoraBio.Core.IO;

namespace DoraBio.Core;

/// <summary>
/// The app's stack viewer (brick 42): one plane at a time, read from the input file and, after a denoise, from the files
/// the pipeline wrote, so a 1,000-frame movie costs what one frame does. Nothing but the plane asked for is decoded; the
/// readers keep only page offsets.
/// <para>Every panel is on one display scale: the intensity map of the plane shown when the stack was opened, applied
/// to every plane of the input, the denoised output and the bilateral baseline alike, so a brightness change between
/// frames, or between raw and denoised, stays visible instead of being normalized away. The residual (raw − denoised)
/// has its own zero-centred scale, clipped at the 99th percentile of its size, as in the report
/// (<see cref="ResidualCheck.Picture"/>).</para>
/// </summary>
public sealed class StackViewer : IDisposable
{
    private readonly ImageStack _input;
    private TiffStackReader? _denoised, _baseline;

    private StackViewer(ImageStack input, string path, string? axes)
    {
        _input = input;
        Path = path;
        Axes = axes;
        var first = input.ReadPlane(0);
        Map = Normalization.FromPercentiles(first.Pixels);
        var sorted = Normalization.Apply(first, Map).Pixels;
        Array.Sort(sorted);
        Window = (Normalization.Quantile(sorted, 0.005), Normalization.Quantile(sorted, 0.995));
    }

    /// <summary>Opens an image or stack (TIFF, BigTIFF, MRC or PNG) with its axes, as the pipeline will read it.</summary>
    /// <param name="path">The file.</param>
    /// <param name="axes">Declared axes ending in YX, or null for the file's own (an OME-XML stack needs them).</param>
    /// <exception cref="NotSupportedException">An OME-XML stack without axes, an unsupported codec, …</exception>
    /// <exception cref="InvalidDataException">The axes contradict the file, or the file is damaged.</exception>
    /// <exception cref="ArgumentException">Malformed axes.</exception>
    public static StackViewer Open(string path, string? axes = null) => new(BatchDenoising.OpenAsStack(path, axes), path, axes);

    /// <summary>The file shown.</summary>
    public string Path { get; }

    /// <summary>The axes it was opened with (null: the file's own).</summary>
    public string? Axes { get; }

    /// <summary>Its planes by axis.</summary>
    public StackLayout Layout => _input.Layout;

    /// <summary>Number of planes.</summary>
    public int PlaneCount => _input.PlaneCount;

    /// <summary>Plane width.</summary>
    public int Width => _input.Width;

    /// <summary>Plane height.</summary>
    public int Height => _input.Height;

    /// <summary>The input's pixel size in words, or null.</summary>
    public string? PixelSize => _input.PixelSize;

    /// <summary>The display scale every panel shares: the first plane's percentile map (raw units → about 0..1).</summary>
    public IntensityMap Map { get; }

    /// <summary>The suggested display window on that scale: the first plane's 0.5 and 99.5 percentiles.</summary>
    public (float Low, float High) Window { get; }

    /// <summary>True once <see cref="AttachOutputs"/> has given it a denoised file.</summary>
    public bool HasOutputs => _denoised is not null;

    /// <summary>Plane <paramref name="plane"/> of the input, on the shared display scale.</summary>
    /// <exception cref="ArgumentOutOfRangeException">No such plane.</exception>
    public GrayImage Raw(int plane) => Normalization.Apply(_input.ReadPlane(Check(plane)), Map);

    /// <summary>The raw values of plane <paramref name="plane"/>, in the input's units.</summary>
    /// <exception cref="ArgumentOutOfRangeException">No such plane.</exception>
    public GrayImage RawUnits(int plane) => _input.ReadPlane(Check(plane));

    /// <summary>
    /// Shows the pipeline's outputs beside the input from now on: the denoised file (one page per input plane, in the
    /// input's order) and optionally the bilateral baseline.
    /// </summary>
    /// <exception cref="InvalidDataException">A file's pages don't match the input's.</exception>
    public void AttachOutputs(string denoisedPath, string? baselinePath)
    {
        DetachOutputs();
        _denoised = OpenMatching(denoisedPath);
        if (baselinePath is not null) _baseline = OpenMatching(baselinePath);
    }

    /// <summary>Closes the output files (before the pipeline overwrites them).</summary>
    public void DetachOutputs()
    {
        _denoised?.Dispose();
        _baseline?.Dispose();
        _denoised = _baseline = null;
    }

    /// <summary>Plane <paramref name="plane"/> of the denoised output on the shared scale, or null before a denoise.</summary>
    public GrayImage? Denoised(int plane) => _denoised is { } r ? Normalization.Apply(r.ReadPage(Check(plane)), Map) : null;

    /// <summary>Plane <paramref name="plane"/> of the bilateral baseline on the shared scale, or null.</summary>
    public GrayImage? Baseline(int plane) => _baseline is { } r ? Normalization.Apply(r.ReadPage(Check(plane)), Map) : null;

    /// <summary>
    /// Raw − denoised for plane <paramref name="plane"/> on the shared scale, with the bound its display window is
    /// symmetric about (±bound: mid-gray is 0): the 99th percentile of |residual|. Null before a denoise.
    /// </summary>
    public (GrayImage Residual, float Bound)? Residual(int plane)
    {
        if (Denoised(plane) is not { } denoised) return null;
        var raw = Raw(plane);
        var residual = new GrayImage(raw.Width, raw.Height);
        var magnitude = new float[raw.Length];
        for (int i = 0; i < raw.Length; i++)
        {
            residual.Pixels[i] = raw.Pixels[i] - denoised.Pixels[i];
            magnitude[i] = Math.Abs(residual.Pixels[i]);
        }
        Array.Sort(magnitude);
        return (residual, Math.Max(Normalization.Quantile(magnitude, 0.99), 1e-6f));
    }

    /// <summary>
    /// Where plane <paramref name="plane"/> sits on each axis, 1-based, e.g. "T 3/40" or "Z 2/5 · C 1/2"; empty for a
    /// single image. Pages are row-major over the layout's shape (the last axis fastest), as ImageJ and tifffile store them.
    /// </summary>
    public string PlaneLabel(int plane)
    {
        Check(plane);
        var layout = Layout;
        if (layout.Axes.Length == 0) return "";
        var position = new int[layout.Axes.Length];
        int rest = plane;
        for (int k = layout.Axes.Length - 1; k >= 0; k--)
        {
            position[k] = rest % layout.Shape[k];
            rest /= layout.Shape[k];
        }
        return string.Join(" · ", layout.Axes.Select((axis, k) => $"{axis} {position[k] + 1}/{layout.Shape[k]}"));
    }

    /// <summary>One line for the UI: file name, plane size, layout and pixel size.</summary>
    public string Describe() =>
        $"{System.IO.Path.GetFileName(Path)} · {Width}×{Height}" + (PlaneCount > 1 ? $" · {Layout}" : "") +
        (PixelSize is { } size ? $" · {size}" : "");

    private int Check(int plane) =>
        (uint)plane < (uint)PlaneCount ? plane : throw new ArgumentOutOfRangeException(nameof(plane), $"The stack has {PlaneCount} planes.");

    private TiffStackReader OpenMatching(string path)
    {
        var reader = TiffStackReader.Open(path);
        if (reader.PageCount != PlaneCount || reader.PageSize(0) != (Width, Height))
        {
            reader.Dispose();
            throw new InvalidDataException($"{path} doesn't match the input ({PlaneCount} planes of {Width}×{Height}).");
        }
        return reader;
    }

    /// <summary>Closes the input and output files.</summary>
    public void Dispose()
    {
        DetachOutputs();
        _input.Dispose();
    }
}

/// <summary>
/// Where the app saves a result (brick 42): next to the input as <c>&lt;stem&gt;_denoised.tif</c>, with the run's report
/// beside it, and never over the input itself (raw lab data).
/// </summary>
public static class SaveTargets
{
    /// <summary>The proposed output for <paramref name="input"/>: <c>&lt;stem&gt;_denoised.tif</c> in the same folder.</summary>
    public static string DefaultOutput(string input) =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(input)) ?? "",
            System.IO.Path.GetFileNameWithoutExtension(input) + "_denoised.tif");

    /// <summary>The report written beside an output: <c>&lt;output stem&gt;_report.html</c>.</summary>
    public static string ReportFor(string output) =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(output)) ?? "",
            System.IO.Path.GetFileNameWithoutExtension(output) + "_report.html");

    /// <summary>
    /// Why <paramref name="target"/> can't receive the result of denoising <paramref name="input"/>, or null if it can:
    /// it is the input (compared as full paths, ignoring case except on Linux, whose file systems are case-sensitive),
    /// or it isn't a .tif/.tiff file (the output is a float32 TIFF).
    /// </summary>
    public static string? Refusal(string input, string target)
    {
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (string.Equals(System.IO.Path.GetFullPath(input), System.IO.Path.GetFullPath(target), comparison))
            return "That is the input file: saving there would overwrite the raw data. Choose another name.";
        string extension = System.IO.Path.GetExtension(target);
        if (!extension.Equals(".tif", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase))
            return "DORA saves float32 TIFF: give the file a .tif name.";
        return null;
    }
}
