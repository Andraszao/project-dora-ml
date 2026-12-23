using System.Text;
using System.Text.RegularExpressions;
using Doryn.PostHorizon.W0_Seam;

namespace Doryn.PostHorizon.W1A_Hygiene;

/// <summary>A line a scan matched: the file's full path, its line number (from 1) and the line.</summary>
public sealed record ScanHit(string File, int Line, string Text);

/// <summary>What a scan read: the files, how many of their lines were not blank, and the lines that matched.</summary>
public sealed record SourceScan(IReadOnlyList<string> Files, int RealLines, IReadOnlyList<ScanHit> Hits);

/// <summary>
/// EXPERIMENTAL (ph/README.md). A source scan a test can trust: it reads only files named by explicit full paths
/// (a brick's own, found from <see cref="PhPaths.BrickDirectory"/>, never from the compiler's caller-path attribute,
/// whose path is the build machine's), and it fails unless it read at least <see cref="MinRealLines"/> lines that are
/// not blank, so a scan that read nothing, or the wrong thing, can't pass as "no match found".
/// </summary>
public static class SourceScanHelper
{
    public const int MinRealLines = 20;

    /// <summary>The C# files under a brick's <c>src/</c> or <c>tests/</c>, full paths in ordinal order. Refuses another
    /// folder and a folder with no C# file.</summary>
    public static IReadOnlyList<string> BrickFiles(string brick, string folder, string? root = null)
    {
        if (folder is not ("src" or "tests")) throw new ArgumentException("a brick's sources are in src or tests", nameof(folder));
        string dir = Path.Combine(PhPaths.BrickDirectory(brick, root), folder);
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException($"no folder {dir}");
        var files = Directory.GetFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj"))
            .Order(StringComparer.Ordinal).ToList();
        return files.Count > 0 ? files : throw new FileNotFoundException($"no C# file under {dir}");
    }

    /// <summary>
    /// Every line of the named files that <paramref name="pattern"/> matches. Refuses an empty list, a path that isn't
    /// a full path (a relative one resolves against the working directory, which moves), a repeated path and a missing
    /// file; and throws <see cref="InvalidDataException"/> when the files hold fewer than <see cref="MinRealLines"/>
    /// lines that are not blank.
    /// </summary>
    public static SourceScan Scan(IReadOnlyList<string> paths, Regex pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        if (paths.Count == 0) throw new ArgumentException("a scan names at least one file", nameof(paths));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var hits = new List<ScanHit>();
        int real = 0;
        foreach (string path in paths)
        {
            if (!Path.IsPathFullyQualified(path)) throw new ArgumentException($"'{path}' isn't a full path", nameof(paths));
            if (!seen.Add(path)) throw new ArgumentException($"'{path}' is named twice", nameof(paths));
            if (!File.Exists(path)) throw new FileNotFoundException($"no file {path}", path);
            string[] lines = File.ReadAllLines(path, new UTF8Encoding(false, true));
            for (int n = 0; n < lines.Length; n++)
            {
                if (string.IsNullOrWhiteSpace(lines[n])) continue;
                real++;
                if (pattern.IsMatch(lines[n])) hits.Add(new ScanHit(path, n + 1, lines[n]));
            }
        }
        if (real < MinRealLines)
            throw new InvalidDataException($"the scan read {real} lines that aren't blank, fewer than {MinRealLines}: it can't show that nothing matches");
        return new SourceScan([.. paths], real, hits);
    }
}
