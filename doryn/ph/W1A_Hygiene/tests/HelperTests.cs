using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Doryn.Automation.Json;
using Doryn.PostHorizon.W0_Seam;
using Doryn.Tensors;
using Doryn.Training;
using Xunit;

namespace Doryn.PostHorizon.W1A_Hygiene;

/// <summary>Pass 2's data, W0's reader and table, and Rule 3's lexicon, built once for this brick's tests (about ten seconds).</summary>
public static class HygieneShared
{
    public const string Brick = "W1A_Hygiene";

    private static readonly Lazy<HygieneContext> Loaded = new(() => HygieneContext.Load());

    public static HygieneContext Context => Loaded.Value;
}

[Trait("Brick", "W1A_Hygiene")]
public class HostCapGuardTests
{
    /// <summary>ASCII letters, then <paramref name="units"/> copies of a named unit: é (two bytes), € (three), an emoji (a
    /// surrogate pair, four bytes for two characters) or a lone surrogate (three bytes as U+FFFD).</summary>
    private static string Make(int ascii, string unit, int units) => new string('a', ascii) + string.Concat(Enumerable.Repeat(unit switch
    {
        "" => "",
        "e-acute" => "\u00E9",
        "euro" => "\u20AC",
        "emoji" => "\U0001F600",
        "lone" => "\uD800",
        _ => throw new ArgumentException(unit),
    }, units));

    [Fact]
    public void TheCapIsTheEnginesOwnConstantAndTheAnswerIsAReply()
    {
        Assert.Equal(200, HostCapGuard.MaxRequestBytes);
        Assert.Equal(DataGenerator.MaxRequestBytes, HostCapGuard.MaxRequestBytes);
        Assert.InRange(HostCapGuard.AskText.Length, 1, DataSources.MaxReplyChars);
        var reply = (JsonObject)JsonValues.Parse(HostCapGuard.AskReply)!;
        Assert.Equal(2, reply.Count);
        Assert.Equal("reply", reply["kind"]!.GetValue<string>());
        Assert.Equal(HostCapGuard.AskText, reply["text"]!.GetValue<string>());
        Assert.False(PlanActions.IsPlan(HostCapGuard.AskReply));
    }

    /// <summary>The cap counts UTF-8 bytes, inclusive: exactly 200 proceeds, 201 is asked about, whatever the characters.</summary>
    [Theory]
    [InlineData(200, "", 0, CapVerdict.Proceed)]
    [InlineData(201, "", 0, CapVerdict.Ask)]
    [InlineData(0, "", 0, CapVerdict.Proceed)]
    [InlineData(198, "e-acute", 1, CapVerdict.Proceed)]  // 198 + 2
    [InlineData(199, "e-acute", 1, CapVerdict.Ask)]      // 199 + 2
    [InlineData(0, "e-acute", 100, CapVerdict.Proceed)]  // 100 characters, 200 bytes
    [InlineData(1, "e-acute", 100, CapVerdict.Ask)]
    [InlineData(0, "euro", 66, CapVerdict.Proceed)]      // 198 bytes
    [InlineData(0, "euro", 67, CapVerdict.Ask)]          // 201 bytes in 67 characters
    [InlineData(0, "emoji", 50, CapVerdict.Proceed)]     // 200 bytes
    [InlineData(1, "emoji", 50, CapVerdict.Ask)]
    [InlineData(0, "lone", 66, CapVerdict.Proceed)]      // 198 bytes
    [InlineData(0, "lone", 67, CapVerdict.Ask)]
    public void TheCapIsInclusiveAndCountsBytesNotCharacters(int ascii, string unit, int units, CapVerdict expected)
    {
        string request = Make(ascii, unit, units);
        Assert.Equal(expected, HostCapGuard.Check(request));
        Assert.Equal(Encoding.UTF8.GetByteCount(request) <= 200, HostCapGuard.Within(request));
    }

    [Fact]
    public void ItCountsAsTheEncoderDoes()
    {
        var rng = new SplitMix64(20261223);
        // Code units from every width, lone surrogates and pairs included, around the cap's lengths.
        char[] pool = ['a', 'Z', '7', ' ', '"', 'é', 'ß', 'Ж', '€', '中', '\uFFFD', '\uD83D', '\uDE00', '\uD800', '\uDFFF'];
        for (int n = 0; n < 2_000; n++)
        {
            var chars = new char[rng.NextInt(240)];
            for (int i = 0; i < chars.Length; i++) chars[i] = pool[rng.NextInt(pool.Length)];
            string s = new(chars);
            int bytes = Encoding.UTF8.GetByteCount(s);
            Assert.Equal(bytes, HostCapGuard.Utf8Bytes(s));
            Assert.Equal(bytes <= HostCapGuard.MaxRequestBytes, HostCapGuard.Within(s));
            Assert.True(HostCapGuard.Utf8Bytes(s, 10) <= Math.Min(bytes, 14));   // it stops soon after passing the limit
        }
    }

    [Fact]
    public void ARequestGoesOnWholeOrIsAskedAboutNeverCutAndNeverAnException()
    {
        string within = Make(150, "e-acute", 25), over = Make(150, "e-acute", 26), lone = Make(0, "lone", 80);
        string? seen = null;
        string Next(string r) { seen = r; return "planned"; }
        Assert.Equal("planned", HostCapGuard.Answer(within, Next));
        Assert.Same(within, seen);                       // the very same string: no copy, no prefix
        seen = null;
        Assert.Equal(HostCapGuard.AskReply, HostCapGuard.Answer(over, Next));
        Assert.Null(seen);                               // an over-cap request never reaches the planner
        Assert.Equal(HostCapGuard.AskReply, HostCapGuard.Answer(lone, Next));
        Assert.Null(seen);
        Assert.Equal(HostCapGuard.AskReply, HostCapGuard.Answer(null, Next));
        Assert.Equal(CapVerdict.Ask, HostCapGuard.Check(null));
        Assert.Equal(CapVerdict.Ask, HostCapGuard.Check(new string('x', 100_000)));
    }

    /// <summary>The check allocates nothing. The runtime's tier-up can allocate once on a thread, so several windows are
    /// measured and one clean window is required (as the engine's zero-allocation step test does).</summary>
    [Fact]
    public void TheCheckAllocatesNothing()
    {
        string[] requests = [Make(200, "", 0), Make(201, "", 0), Make(0, "e-acute", 100), Make(0, "euro", 67), Make(10, "emoji", 40), Make(0, "lone", 66)];
        Assert.Equal([CapVerdict.Proceed, CapVerdict.Ask, CapVerdict.Proceed, CapVerdict.Ask, CapVerdict.Proceed, CapVerdict.Proceed],
                     requests.Select(HostCapGuard.Check));
        int proceed = 0;
        long cleanest = long.MaxValue;
        for (int window = 0; window < 5; window++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1_998; i++)
                if (HostCapGuard.Check(requests[i % requests.Length]) == CapVerdict.Proceed) proceed++;
            cleanest = Math.Min(cleanest, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        Assert.Equal(0, cleanest);
        Assert.Equal(5 * 333 * 4, proceed);   // 4 of every 6 are within the cap
    }

    /// <summary>A dated measurement (2026-12-23): no Pass 2 training or validation request is over the cap, as the
    /// generator's bound promises.</summary>
    [Fact]
    public void NoPass2RequestIsOverTheCap()
    {
        var data = HygieneShared.Context.Data;
        Assert.Equal(0, data.Train.Count(e => HostCapGuard.Check(e.Request) == CapVerdict.Ask));
        Assert.Equal(0, data.Validation.Count(e => HostCapGuard.Check(e.Request) == CapVerdict.Ask));
    }
}

[Trait("Brick", "W1A_Hygiene")]
public class StaleStateHarnessTests
{
    private static readonly Func<string, string, bool> Ordinal = (a, b) => string.Equals(a, b, StringComparison.Ordinal);

    [Fact]
    public void TheLeakingControlIsCaught()
    {
        var report = StaleStateHarness.Run(new LeakingNormalizer().Normalize, ["  hello ", "trim me"], ["!shout"], Ordinal);
        Assert.False(report.Clean);
        Assert.Equal(2, report.Sequences);
        Assert.Equal(2, report.Leaks.Count);
        var leak = report.Leaks[0];
        Assert.Equal((0, 0, "  hello ", "!shout"), (leak.Valid, leak.Trap, leak.ValidInput, leak.TrapInput));
        Assert.Equal("hello", leak.Before.Value);
        Assert.Equal("SHOUT", leak.Trapped.Value);
        Assert.Equal("HELLO", leak.After.Value);
    }

    [Fact]
    public void TheResettingControlIsClean()
    {
        var control = new ResettingNormalizer();
        var report = StaleStateHarness.Run(control.Normalize, ["  hello ", "trim me", "x"], ["!shout", "!!", ""], Ordinal);
        Assert.True(report.Clean);
        Assert.Equal(9, report.Sequences);
        Assert.Equal("SHOUT", control.Normalize("!shout"));   // the trap still works: the control isn't clean by doing nothing
        Assert.Equal("after", control.Normalize("after"));
    }

    private sealed class BreaksAfterATrap
    {
        private bool _broken;

        public int Length(string s)
        {
            if (_broken) throw new InvalidOperationException("still broken");
            if (s.Length == 0) { _broken = true; throw new ArgumentException("empty"); }
            return s.Length;
        }
    }

    [Fact]
    public void AThrowIsAnOutcomeAndALeakWhenItFollowsATrap()
    {
        var report = StaleStateHarness.Run<string, int>(new BreaksAfterATrap().Length, ["abc"], [""], (a, b) => a == b);
        var leak = Assert.Single(report.Leaks);
        Assert.Equal(3, leak.Before.Value);
        Assert.True(leak.Trapped.Threw);
        Assert.Contains("ArgumentException", leak.Trapped.Error, StringComparison.Ordinal);
        Assert.True(leak.After.Threw);
        Assert.Contains("still broken", leak.After.Error, StringComparison.Ordinal);
        // A call that throws the same way before and after a trap is not a leak.
        var steady = StaleStateHarness.Run<string, int>(s => throw new FormatException("never"), ["a"], ["b"], (a, b) => a == b);
        Assert.True(steady.Clean);
    }

    [Fact]
    public void ARunNeedsInputsAndATextComparisonComparesFingerprints()
    {
        Assert.Throws<ArgumentException>(() => StaleStateHarness.Run<string, string>(s => s, [], ["t"], Ordinal));
        Assert.Throws<ArgumentException>(() => StaleStateHarness.Run<string, string>(s => s, ["v"], [], Ordinal));
        var byLength = StaleStateHarness.ByText<string>(s => s.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(byLength("abc", "xyz"));
        Assert.False(byLength("abc", "abcd"));
    }

    /// <summary>The real entry points this brick reads keep nothing between requests: the cap, W0's reader and table,
    /// and Rule 3's detector, each run over traps that are too long, empty, malformed, full of registers or not Unicode.</summary>
    [Fact]
    public void TheGuardTheLookupAndRule3KeepNoState()
    {
        var c = HygieneShared.Context;
        string[] valid = ["trim \"  a b  \" then uppercase it", "count words: \"one two three\"", "what is 2 + 3", "translate \"hi\" to french"];
        string[] traps =
        [
            new string('a', 300), "", "\uD800 trim \"x", "!!! ??? ...", "{[\"unclosed",
            string.Join(" and ", Enumerable.Range(0, 20).Select(i => $"trim \"v{i}\"")), "TRIM \"A\" THEN UPPERCASE",
        ];
        Assert.True(StaleStateHarness.Run(HostCapGuard.Check, valid, traps, (a, b) => a == b).Clean);
        string Lookup(string request)
        {
            var reading = c.Reader.Read(request);
            var found = c.Table.Find(reading);
            var f = c.Rule3.Read(reading);
            return string.Join("|", reading.Keys) + "|" + found.Level + "|" + found.Output + "|"
                + string.Join("/", Rule3Detector.Definitions.Select(d => f.Fires(d)));
        }
        var report = StaleStateHarness.Run(Lookup, valid, traps, Ordinal);
        Assert.Equal(valid.Length * traps.Length, report.Sequences);
        Assert.True(report.Clean);
    }
}

[Trait("Brick", "W1A_Hygiene")]
public class SourceScanHelperTests
{
    [Fact]
    public void ABricksFilesAreFoundFromItsOwnFolder()
    {
        var src = SourceScanHelper.BrickFiles(HygieneShared.Brick, "src");
        string folder = Path.Combine(PhPaths.BrickDirectory(HygieneShared.Brick), "src");
        Assert.All(src, f => Assert.StartsWith(folder + Path.DirectorySeparatorChar, f, StringComparison.Ordinal));
        Assert.Contains(Path.Combine(folder, "HostCapGuard.cs"), src);
        Assert.Equal(src.Order(StringComparer.Ordinal), src);
        Assert.Contains(Path.Combine(PhPaths.BrickDirectory(HygieneShared.Brick), "tests", "HelperTests.cs"), SourceScanHelper.BrickFiles(HygieneShared.Brick, "tests"));
        Assert.Throws<ArgumentException>(() => SourceScanHelper.BrickFiles(HygieneShared.Brick, "results"));
        Assert.Throws<ArgumentException>(() => SourceScanHelper.BrickFiles("../src", "src"));
        Assert.Throws<DirectoryNotFoundException>(() => SourceScanHelper.BrickFiles("W9Z_NoSuchBrick", "src"));
    }

    [Fact]
    public void AScanThatReadsFewerThanTwentyRealLinesFails()
    {
        string dir = Directory.CreateTempSubdirectory("doryn-w1a-").FullName;
        try
        {
            string Write(string name, int real, int blank)
            {
                string path = Path.Combine(dir, name);
                var lines = Enumerable.Range(1, real).Select(i => $"line {i}").Concat(Enumerable.Repeat("   ", blank)).Concat(Enumerable.Repeat("", blank));
                File.WriteAllLines(path, lines);
                return path;
            }
            string nineteen = Write("a.cs", 19, 30), one = Write("b.cs", 1, 0), twenty = Write("c.cs", 20, 0);
            var line7 = new Regex("^line 7$");
            var e = Assert.Throws<InvalidDataException>(() => SourceScanHelper.Scan([nineteen], line7));
            Assert.Contains("19", e.Message, StringComparison.Ordinal);
            var two = SourceScanHelper.Scan([nineteen, one], line7);          // lines count across the files named
            Assert.Equal(20, two.RealLines);
            var hit = Assert.Single(two.Hits);
            Assert.Equal((nineteen, 7, "line 7"), (hit.File, hit.Line, hit.Text));
            Assert.Empty(SourceScanHelper.Scan([twenty], new Regex("nothing like this")).Hits);
            Assert.Throws<InvalidDataException>(() => SourceScanHelper.Scan([Write("empty.cs", 0, 50)], line7));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ItReadsOnlyFilesNamedByFullPathOnce()
    {
        var any = new Regex("x");
        string real = SourceScanHelper.BrickFiles(HygieneShared.Brick, "src")[0];
        Assert.Throws<ArgumentException>(() => SourceScanHelper.Scan([], any));
        Assert.Throws<ArgumentException>(() => SourceScanHelper.Scan([Path.Combine("ph", HygieneShared.Brick, "src", "HostCapGuard.cs")], any));
        Assert.Throws<ArgumentException>(() => SourceScanHelper.Scan([real, real], any));
        Assert.Throws<FileNotFoundException>(() => SourceScanHelper.Scan([Path.Combine(Path.GetTempPath(), "doryn-w1a-no-such-file.cs")], any));
    }

    /// <summary>This brick's own source, scanned: no hash of a string (randomized per process), no caller-path attribute,
    /// and nothing in the host cap that could cut a request short.</summary>
    [Fact]
    public void ThisBricksSourcesKeepTheirOwnRules()
    {
        var src = SourceScanHelper.BrickFiles(HygieneShared.Brick, "src");
        var both = src.Concat(SourceScanHelper.BrickFiles(HygieneShared.Brick, "tests")).ToList();
        Assert.Empty(SourceScanHelper.Scan(src, new Regex("GetHashCode")).Hits);
        Assert.Empty(SourceScanHelper.Scan(both, new Regex("Caller" + "FilePath")).Hits);
        string guard = src.Single(f => f.EndsWith(Path.DirectorySeparatorChar + "HostCapGuard.cs", StringComparison.Ordinal));
        var scan = SourceScanHelper.Scan([guard], new Regex(@"Substring|\[\.\.|\.\.\]|Remove\(|Truncat|AsSpan\(0"));
        Assert.True(scan.RealLines >= SourceScanHelper.MinRealLines);
        Assert.Empty(scan.Hits);
    }
}

[Trait("Brick", "W1A_Hygiene")]
public class ExternalRowsTests
{
    private const string Head = "id,kind,request,answer,expected_output\n";

    [Fact]
    public void QuotedFieldsKeepCommasQuotesAndLineFeeds()
    {
        static string Q(string field) => "\"" + field.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        string plan = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.upper@1\",\"params\":{}}]}";
        string text = Head
            + "1,plan," + Q("shout \"a, b\"") + "," + Q(plan) + "," + Q("\"A, B\"") + "\n"
            + "2,ask," + Q("two\nlines?") + "," + Q("which one\nfirst?") + ",\n"
            + "3,decline,\"\",no,";
        var rows = ExternalRows.Parse(text);
        Assert.Equal(3, rows.Count);
        Assert.Equal((1, "plan", "shout \"a, b\"", "\"A, B\""), (rows[0].Id, rows[0].Kind, rows[0].Request, rows[0].ExpectedOutput));
        Assert.Equal(["text.upper@1"], rows[0].GoldActions!);
        Assert.Equal(("two\nlines?", "which one\nfirst?", ""), (rows[1].Request, rows[1].Answer, rows[1].ExpectedOutput));
        Assert.Null(rows[1].GoldActions);
        Assert.Equal(("", "no", ""), (rows[2].Request, rows[2].Answer, rows[2].ExpectedOutput));
        Assert.Equal(2, ExternalRows.Parse(Head + "1,ask,a,b,c\n2,ask,a,b,c\n").Count);   // one final line feed is allowed
    }

    [Theory]
    [InlineData("id,kind,request,answer\n1,ask,a,b\n")]                       // the header
    [InlineData("\uFEFFid,kind,request,answer,expected_output\n1,ask,a,b,c\n")]  // a byte order mark spoils the header
    [InlineData("HEAD1,ask,a,b\n")]                                         // four fields
    [InlineData("HEAD1,ask,a,b,c,d\n")]                                     // six
    [InlineData("HEAD1,ask,a,b,c\r\n")]                                     // a carriage return
    [InlineData("HEAD1,ask,a\"b,c,d\n")]                                    // a quote in an unquoted field
    [InlineData("HEAD1,ask,\"a,b,c,d\n")]                                   // a quote never closed
    [InlineData("HEAD1,ask,\"a\"x,b,c\n")]                                  // text after a closing quote
    [InlineData("HEAD1,ask,a,b,c\n\n2,ask,a,b,c\n")]                         // a blank line
    [InlineData("HEAD2,ask,a,b,c\n")]                                       // ids from 1
    [InlineData("HEAD1,ask,a,b,c\n3,ask,a,b,c\n")]                           // in order
    [InlineData("HEAD1,maybe,a,b,c\n")]                                     // a kind
    [InlineData("")]
    public void AnythingElseIsRefusedAndNeverRepaired(string text) =>
        Assert.Throws<InvalidDataException>(() => ExternalRows.Parse(text.Replace("HEAD", Head, StringComparison.Ordinal)));

    [Fact]
    public void AnErrorNamesTheRecordNeverItsText()
    {
        var e = Assert.Throws<InvalidDataException>(() => ExternalRows.Parse(Head + "1,ask,secretword,b,c\n2,ask,secretword \"x,b,c\n"));
        Assert.Contains("record 2", e.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secretword", e.Message, StringComparison.Ordinal);
        string dir = Directory.CreateTempSubdirectory("doryn-w1a-").FullName;
        try
        {
            string path = Path.Combine(dir, "rows.csv");
            File.WriteAllBytes(path, [.. Encoding.UTF8.GetBytes(Head + "1,ask,"), 0xC3, 0x28, .. Encoding.UTF8.GetBytes(",b,c\n")]);
            Assert.Throws<InvalidDataException>(() => ExternalRows.Read(path));       // not UTF-8
            File.WriteAllBytes(path, Encoding.UTF8.GetBytes(Head + "1,ask,é,b,c\n"));
            Assert.Equal("é", Assert.Single(ExternalRows.Read(path)).Request);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ThePinnedRowNumbersAreTheOwnersFlags()
    {
        Assert.Equal(45, ExternalRows.FourStepPlans.Length);
        Assert.Equal(ExternalRows.FourStepPlans.Order(), ExternalRows.FourStepPlans);
        Assert.Equal(16, ExternalRows.ConflictedAsks.Distinct().Count());
        Assert.Equal(18, ExternalRows.WrongSureRows.Length);
        Assert.Equal(ExternalRows.WrongSureRows.Order().Distinct(), ExternalRows.WrongSureRows);
        Assert.Empty(ExternalRows.FourStepPlans.Intersect(ExternalRows.ConflictedAsks));
        Assert.Empty(ExternalRows.FourStepPlans.Intersect(ExternalRows.WrongSureRows));
        Assert.Empty(ExternalRows.ConflictedAsks.Intersect(ExternalRows.WrongSureRows));
        Assert.All(ExternalRows.FourStepPlans.Concat(ExternalRows.ConflictedAsks).Concat(ExternalRows.WrongSureRows), id => Assert.InRange(id, 1, 1000));
    }

    [Fact]
    public void APlansActionsAreReadInOrderAndAnyOtherShapeIsNone()
    {
        Assert.Equal(["text.trim@1", "text.upper@1"], PlanActions.Of(
            "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.trim@1\"},{\"id\":\"b\",\"action\":\"text.upper@1\"}]}")!);
        Assert.Empty(PlanActions.Of("{\"kind\":\"actions\",\"steps\":[]}")!);
        Assert.Null(PlanActions.Of("{\"kind\":\"reply\",\"text\":\"which one?\"}"));
        Assert.Null(PlanActions.Of("which one?"));
        Assert.Null(PlanActions.Of("{\"kind\":\"actions\",\"kind\":\"actions\",\"steps\":[]}"));     // a repeated key
        Assert.Null(PlanActions.Of("{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\"}]}"));
        Assert.Null(PlanActions.Of("{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":7}]}"));
        Assert.Null(PlanActions.Of("{\"kind\":\"actions\",\"steps\":{}}"));
        Assert.Null(PlanActions.Of("[\"actions\"]"));
    }
}

[Trait("Brick", "W1A_Hygiene")]
public class WordVariantsTests
{
    [Theory]
    [InlineData("words", "wrods", 1)]       // a swap of neighbours is one edit
    [InlineData("uppercase", "upprcase", 1)]
    [InlineData("length", "lenght", 1)]
    [InlineData("trim", "trim", 0)]
    [InlineData("", "abc", 3)]
    [InlineData("kitten", "sitting", 3)]
    [InlineData("ca", "abc", 3)]            // optimal string alignment, not full Damerau: no edit inside a swapped pair
    public void TheDistanceIsOptimalStringAlignment(string a, string b, int distance)
    {
        Assert.Equal(distance, WordVariants.Distance(a, b));
        Assert.Equal(distance, WordVariants.Distance(b, a));
    }

    [Theory]
    [InlineData("stripping", "strip", true)]
    [InlineData("trimming", "trim", true)]
    [InlineData("lowercasing", "lowercase", true)]
    [InlineData("lowercased", "lowercase", true)]
    [InlineData("counts", "count", true)]
    [InlineData("tidies", "tidy", true)]
    [InlineData("parsed", "parse", true)]
    [InlineData("splitting", "split", true)]
    [InlineData("strip", "stripping", false)]   // the stem isn't an inflection of the word
    [InlineData("trip", "strip", false)]
    [InlineData("isn", "is", false)]            // a stem needs three letters
    [InlineData("showing", "show", true)]
    [InlineData("showwing", "show", false)]     // w doesn't double
    public void AnInflectionAddsOneEnding(string word, string stem, bool inflection) =>
        Assert.Equal(inflection, WordVariants.IsInflection(word, stem));

    [Fact]
    public void AMisspellingIsOneEditBetweenLongWordsThatAreNotInflections()
    {
        Assert.True(WordVariants.IsMisspelling("wrods", "words"));
        Assert.True(WordVariants.IsMisspelling("upprcase", "uppercase"));
        Assert.False(WordVariants.IsMisspelling("character", "characters"));   // an inflection, not a misspelling
        Assert.False(WordVariants.IsMisspelling("tim", "trim"));               // three letters
        Assert.False(WordVariants.IsMisspelling("words", "words"));
        Assert.False(WordVariants.IsMisspelling("wordss", "word"));            // two edits
        // Fixed, not learned: a real word one edit from a cue word counts too (validation's fresh frames hold some).
        Assert.True(WordVariants.IsMisspelling("ready", "read"));
        Assert.True(WordVariants.IsVariant("character", "characters"));
        Assert.True(WordVariants.IsVariant("counts", "count"));
        Assert.False(WordVariants.IsVariant("count", "count"));
    }
}
