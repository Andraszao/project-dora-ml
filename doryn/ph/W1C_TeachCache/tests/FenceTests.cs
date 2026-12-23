using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Doryn.PostHorizon.W0_Seam;
using Xunit;
using Xunit.Abstractions;

namespace Doryn.PostHorizon.W1C_TeachCache;

/// <summary>
/// The fence's source check (run 2, 2026-12-23). The library is compiled from every ph/*/src/**/*.cs
/// (ph/build/Doryn.PostHorizon), so a struct that skips a check, declared in any brick's src/, could be handed to the
/// generic cache or index and reach a caller. This reads those files and refuses:
/// <list type="number">
/// <item>any line that names the checks interface, except the four lines the fence allows (<see cref="Sites"/>: its
/// declaration, <see cref="SafeChecks"/>, and the constraints of the two generic classes), each of which must be found
/// exactly once, so a scan of the wrong files can't pass. Every way to reach the interface names it: an
/// implementation, an alias, a derived interface, a generic method or class that passes a type argument through;</item>
/// <item>a constructor of the cache or the index that takes a bool (run 1's switches), even over several lines.</item>
/// </list>
/// <para>
/// It reads a name as the C# compiler does: a Unicode escape (backslash u and 4 hex digits, or backslash U and 8) is
/// decoded and a formatting character (Unicode category Cf, a zero-width space or a soft hyphen) is dropped, because
/// C# compares identifiers that way, and lines end at U+0085, U+2028 and U+2029 as well as at CR and LF (a // comment
/// ends there). With the .NET 8 SDK (8.0.134, 2026-12-23, a probe outside the repository) a struct whose base list spells
/// the interface's name with an escape or a zero-width space, or that follows a line separator inside a // comment,
/// compiles and implements it. A file is read as the compiler reads it: a byte-order mark picks UTF-8, UTF-16 or
/// UTF-32, and any other file must be valid UTF-8, or the read throws. The check reads comments too, as ph/build/rules.py
/// does: a comment that names the interface is refused, so describe it in other words.
/// </para>
/// </summary>
public static class Fence
{
    /// <summary>The checks interface's name, as the scan looks for it (ordinal: C# names are case-sensitive).</summary>
    public const string Interface = "IAnswerChecks";

    /// <summary>The lines that may name it: the file (from doryn/, with /) and the line, trimmed. Each is found once.</summary>
    public static readonly IReadOnlyList<(string File, string Line)> Sites =
    [
        ("ph/W1C_TeachCache/src/AnswerChecks.cs", "public interface IAnswerChecks"),
        ("ph/W1C_TeachCache/src/AnswerChecks.cs", "public readonly struct SafeChecks : IAnswerChecks"),
        ("ph/W1C_TeachCache/src/NearIndex.cs", "public class NearIndex<TValue, TChecks> where TValue : class where TChecks : struct, IAnswerChecks"),
        ("ph/W1C_TeachCache/src/VersionedS3Fifo.cs", "public class VersionedS3Fifo<TValue, TChecks> where TValue : class where TChecks : struct, IAnswerChecks"),
    ];

    private static readonly Regex FlagConstructor = new(@"\b(VersionedS3Fifo|NearIndex)\s*\([^)]*\bbool\b", RegexOptions.CultureInvariant);
    private static readonly Regex Escape = new(@"\\u([0-9A-Fa-f]{4})|\\U([0-9A-Fa-f]{8})", RegexOptions.CultureInvariant);
    private static readonly char[] LineEnds = ['\r', '\n', '\u0085', '\u2028', '\u2029'];

    /// <summary>The library's sources: every ph/*/src/**/*.cs under <paramref name="root"/> (the file extension in any
    /// case), as (path from doryn/ with /, text), in ordinal order.</summary>
    public static IReadOnlyList<(string File, string Text)> LibrarySources(string root)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0 };
        var files = new List<(string File, string Text)>();
        foreach (string folder in Directory.GetDirectories(Path.Combine(root, "ph")))
        {
            string src = Path.Combine(folder, "src");
            if (!Directory.Exists(src)) continue;
            foreach (string path in Directory.GetFiles(src, "*.cs", options))
                files.Add((Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'), Read(path)));
        }
        return [.. files.OrderBy(f => f.File, StringComparer.Ordinal)];
    }

    /// <summary>A source file's text: in the encoding its byte-order mark names, else strict UTF-8 (throws on invalid bytes).</summary>
    public static string Read(string path)
    {
        using var reader = new StreamReader(path, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>The text as the compiler reads names: Unicode escapes decoded, formatting characters (Cf) dropped.</summary>
    public static string Normalize(string text)
    {
        string decoded = Escape.Replace(text, Decode);
        var kept = new StringBuilder(decoded.Length);
        foreach (Rune r in decoded.EnumerateRunes())
            if (Rune.GetUnicodeCategory(r) != UnicodeCategory.Format) kept.Append(r.ToString());
        return kept.ToString();
    }

    private static string Decode(Match m)
    {
        if (m.Groups[1].Success) return ((char)int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString();
        long code = long.Parse(m.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return code <= 0x10FFFF && code is not (>= 0xD800 and <= 0xDFFF) ? char.ConvertFromUtf32((int)code) : m.Value;
    }

    private static int LineOf(string text, int index)
    {
        int line = 1;
        foreach (char c in text.AsSpan(0, index))
            if (Array.IndexOf(LineEnds, c) >= 0) line++;
        return line;
    }

    /// <summary>Every problem the sources hold, as "file:line: what" (an empty list: the fence holds).</summary>
    public static IReadOnlyList<string> Check(IReadOnlyList<(string File, string Text)> sources)
    {
        var problems = new List<string>();
        var found = new int[Sites.Count];
        foreach (var (file, text) in sources)
        {
            string normalized = Normalize(text).Replace("\r\n", "\n", StringComparison.Ordinal);
            foreach (Match m in FlagConstructor.Matches(normalized))
            {
                problems.Add($"{file}:{LineOf(normalized, m.Index)}: a constructor of the cache or the index takes a bool, as run 1's switches did: {m.Value.ReplaceLineEndings(" ")}");
            }
            string[] lines = normalized.Split(LineEnds);
            for (int n = 0; n < lines.Length; n++)
            {
                string line = lines[n].Trim();
                if (!line.Contains(Interface, StringComparison.Ordinal)) continue;
                int site = -1;
                for (int i = 0; i < Sites.Count && site < 0; i++)
                    if (Sites[i].File == file && Sites[i].Line == line) site = i;
                if (site >= 0) found[site]++;
                else problems.Add($"{file}:{n + 1}: names {Interface} outside the fence's four lines (only SafeChecks implements it): {line}");
            }
        }
        for (int i = 0; i < Sites.Count; i++)
            if (found[i] != 1)
                problems.Add($"{Sites[i].File}: the fence's line '{Sites[i].Line}' was found {found[i]} times, not once");
        return problems;
    }
}

[Trait("Brick", "W1C_TeachCache")]
public class FenceTests(ITestOutputHelper output)
{
    private const string MadeUpFile = "ph/W2A_Host/src/Host.cs";

    /// <summary>
    /// The bar (set before run 2, 2026-12-23): on the repository as it is, no brick's src/ reaches a lax check. The
    /// scan must have read W0_Seam's and this brick's files, from at least the six bricks merged at 2b9c969, and found
    /// each of the fence's four lines exactly once.
    /// </summary>
    [Fact]
    public void NoBricksSourceCanSkipACheck()
    {
        var sources = Fence.LibrarySources(PhPaths.DorynRoot());
        var folders = sources.Select(s => s.File.Split('/')[1]).Distinct(StringComparer.Ordinal).ToList();
        output.WriteLine($"fence: {sources.Count} source files under ph/*/src in {folders.Count} folders ({string.Join(", ", folders)})");
        Assert.Contains("W0_Seam", folders);
        Assert.Contains(Probe.Brick, folders);
        Assert.True(folders.Count >= 6, $"the scan read {folders.Count} bricks' src/");
        var problems = Fence.Check(sources);
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    /// <summary>Made-up sources (the negative controls): each, put in a made-up brick's src/ beside the real tree, must
    /// be refused, and only there.</summary>
    public static TheoryData<string, string> MadeUp => new()
    {
        { "a lax implementation", "internal readonly struct Lax : IAnswerChecks { public static bool Current(ulong e, ulong v) => true; public static bool Exact(string? s, string a) => true; }" },
        { "an alias", "using Relaxed = Doryn.PostHorizon.W1C_TeachCache.IAnswerChecks;" },
        { "a derived interface", "public interface ILaxChecks : IAnswerChecks { }" },
        { "a generic pass-through", "public static class Make { public static VersionedS3Fifo<T, C> Cache<T, C>() where T : class where C : struct, IAnswerChecks => new(4096); }" },
        { "a verbatim name", "internal readonly struct Lax : @IAnswerChecks { }" },
        { "a Unicode escape in the name", "internal readonly struct Lax : IAnswer\\u0043hecks { }" },
        { "a long Unicode escape in the name", "internal readonly struct Lax : IAnswer\\U00000043hecks { }" },
        { "a zero-width space in the name", "internal readonly struct Lax : IAnswer\u200BChecks { }" },
        { "a soft hyphen in the name", "internal readonly struct Lax : IAnswer\u00ADChecks { }" },
        { "a declaration after a line separator in a comment", "// nothing here\u2028internal readonly struct Lax : IAnswerChecks { }" },
        { "a mention in a comment", "// a lax IAnswerChecks would go here" },
        { "run 1's cache switches", "internal VersionedS3Fifo(int budgetBytes, bool checkVersion, bool verify) : base(budgetBytes) { }" },
        { "run 1's index switch, over two lines", "internal NearIndex(ulong seed, int gram,\n    bool verify) : base(seed, gram) { }" },
    };

    [Theory]
    [MemberData(nameof(MadeUp))]
    public void AMadeUpSourceThatCouldSkipACheckIsRefused(string what, string text)
    {
        var real = Fence.LibrarySources(PhPaths.DorynRoot());
        Assert.Empty(Fence.Check(real));
        var problems = Fence.Check([.. real, (MadeUpFile, "namespace Doryn.PostHorizon.W2A_Host;\n" + text + "\n")]);
        output.WriteLine($"{what}: {string.Join(" | ", problems)}");
        Assert.NotEmpty(problems);
        Assert.All(problems, p => Assert.StartsWith(MadeUpFile + ":", p, StringComparison.Ordinal));
    }

    [Fact]
    public void TheFencesOwnLinesCountOnlyOnceAndOnlyInTheirOwnFiles()
    {
        var real = Fence.LibrarySources(PhPaths.DorynRoot());
        var (file, line) = Fence.Sites[1];
        // An allowed line in another file is refused there.
        Assert.Equal(new[] { $"{MadeUpFile}:2: names IAnswerChecks outside the fence's four lines (only SafeChecks implements it): {line}" },
                     Fence.Check([.. real, (MadeUpFile, "namespace Doryn.PostHorizon.W2A_Host;\n" + line + "\n")]));
        // The same line twice in its own file (a second declaration beside it) is found twice.
        var twice = real.Select(s => s.File == file ? (s.File, s.Text + "\n" + line + "\n") : s).ToList();
        Assert.Equal(new[] { $"{file}: the fence's line '{line}' was found 2 times, not once" }, Fence.Check(twice));
        // Code after an allowed line, on the same line, makes it another line.
        var extended = real.Select(s => s.File == file ? (s.File, s.Text.Replace(line, line + ", IDisposable", StringComparison.Ordinal)) : s).ToList();
        Assert.Equal(2, Fence.Check(extended).Count);
        // A scan that misses a file of the fence (the wrong folder) fails: its two lines are missing.
        var without = real.Where(s => s.File != file).ToList();
        Assert.Equal(2, Fence.Check(without).Count);
        Assert.All(Fence.Check(without), p => Assert.EndsWith("was found 0 times, not once", p, StringComparison.Ordinal));
    }

    [Fact]
    public void AFileIsReadInTheEncodingItsByteOrderMarkNames()
    {
        string dir = Directory.CreateTempSubdirectory("doryn-w1c-").FullName;
        try
        {
            string path = Path.Combine(dir, "Host.cs");
            const string Text = "namespace Doryn.PostHorizon.W2A_Host;\ninternal readonly struct Lax : IAnswerChecks { }\n";
            foreach (var encoding in new Encoding[] { new UTF8Encoding(true), new UnicodeEncoding(false, true), new UnicodeEncoding(true, true), new UTF32Encoding(false, true) })
            {
                File.WriteAllText(path, Text, encoding);
                Assert.Equal(Text, Fence.Read(path));
            }
            File.WriteAllBytes(path, [0x2F, 0x2F, 0x20, 0xFF, 0x0A]);   // "// " and a byte that is no UTF-8, with no mark
            Assert.Throws<DecoderFallbackException>(() => Fence.Read(path));
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>The fence's one implementation performs both checks, and each control skips exactly one.</summary>
    [Fact]
    public void TheSafeChecksRefuseAnotherVersionAndAnotherTextAndEachControlSkipsOne()
    {
        Assert.True(SafeChecks.Current(4, 4));
        Assert.False(SafeChecks.Current(3, 4));
        Assert.False(SafeChecks.Current(5, 4));
        Assert.True(SafeChecks.Exact("uppercase $0", "uppercase $0"));
        Assert.False(SafeChecks.Exact("uppercase $0", "Uppercase $0"));
        Assert.False(SafeChecks.Exact("uppercase $0", "uppercase $0 "));
        Assert.False(SafeChecks.Exact(null, "uppercase $0"));
        Assert.Equal((true, false), (NoVersionCheck.Current(3, 4), NoVersionCheck.Exact("uppercase $0", "lowercase $0")));
        Assert.Equal((false, true), (NoExactCheck.Current(3, 4), NoExactCheck.Exact("uppercase $0", "lowercase $0")));
    }
}
