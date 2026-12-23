using System.Text.RegularExpressions;

namespace Doryn.PostHorizon.W0_Seam;

/// <summary>
/// Where a post-horizon brick finds the repository's files (ph/README.md). Every path is resolved upward from the
/// binaries' folder and checked, never taken from a caller's source path, so a scan can't silently read nothing.
/// </summary>
public static partial class PhPaths
{
    /// <summary>The environment variable that names the owner's external rows. They are never in this repository.</summary>
    public const string ExternalCsvVariable = "DORYN_EXTERNAL_CSV";

    [GeneratedRegex("^W[0-9]+[A-Z]?_[A-Za-z0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex BrickName();

    /// <summary>The doryn/ folder: the nearest ancestor of <paramref name="start"/> (default: the binaries) that holds bricks.sh and Doryn.sln.</summary>
    public static string DorynRoot(string? start = null)
    {
        string from = start ?? AppContext.BaseDirectory;
        for (var dir = new DirectoryInfo(from); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "bricks.sh")) && File.Exists(Path.Combine(dir.FullName, "Doryn.sln"))) return dir.FullName;
        throw new DirectoryNotFoundException($"no doryn/ folder (bricks.sh and Doryn.sln) at or above {from}");
    }

    /// <summary>The folder of the data sources: data/ under the doryn/ folder.</summary>
    public static string DataDirectory(string? root = null) => Path.Combine(root ?? DorynRoot(), "data");

    /// <summary>Whether a name is a brick's: W, the wave's number, an optional letter, an underscore and a name (W1A_Hygiene).</summary>
    public static bool IsBrick(string name) => BrickName().IsMatch(name);

    /// <summary>A brick's own folder, ph/&lt;brick&gt;. Refuses a name that isn't a brick's and a folder that doesn't exist.</summary>
    public static string BrickDirectory(string brick, string? root = null)
    {
        if (!IsBrick(brick)) throw new ArgumentException($"'{brick}' is not a brick's name (W<wave><letter>_<Name>)", nameof(brick));
        string dir = Path.Combine(root ?? DorynRoot(), "ph", brick);
        return Directory.Exists(dir) ? dir : throw new DirectoryNotFoundException($"no brick folder {dir}");
    }

    /// <summary>
    /// The owner's external rows, where <see cref="ExternalCsvVariable"/> names them: null when it is unset or empty (a
    /// check that needs them then reports that it was skipped), and an error when it names a file that isn't there.
    /// The rows were written by another language model (PATHWAY §3.1), so they are read-only test material: nothing
    /// that quotes them is written into this repository, only row numbers and counts.
    /// </summary>
    public static string? ExternalCsv() => ExternalCsvAt(Environment.GetEnvironmentVariable(ExternalCsvVariable));

    public static string? ExternalCsvAt(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        string path = Path.GetFullPath(value);
        return File.Exists(path) ? path : throw new FileNotFoundException($"{ExternalCsvVariable} names {path}, which doesn't exist", path);
    }
}
