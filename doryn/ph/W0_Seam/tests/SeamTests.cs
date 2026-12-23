using System.Reflection;
using System.Text.Json.Nodes;
using Doryn.Training;
using Xunit;

namespace Doryn.PostHorizon.W0_Seam;

/// <summary>Pass 2's data, the reader and the table, generated once for every test of this brick (about 10 seconds).</summary>
public static class Shared
{
    public const string Brick = "W0_Seam";

    private static readonly Lazy<(PhData Data, CueReader Reader, CueTable Table)> Loaded = new(() =>
    {
        var data = PhData.Load();
        var reader = CueReader.For(data.Sources);
        return (data, reader, CueTable.OfTraining(reader, data));
    });

    public static PhData Data => Loaded.Value.Data;
    public static CueReader Reader => Loaded.Value.Reader;
    public static CueTable Table => Loaded.Value.Table;
}

[Trait("Brick", "W0_Seam")]
public class PathTests
{
    [Fact]
    public void TheDorynFolderIsFoundFromTheBinaries()
    {
        string root = PhPaths.DorynRoot();
        Assert.True(File.Exists(Path.Combine(root, "bricks.sh")));
        Assert.True(File.Exists(Path.Combine(root, "Doryn.sln")));
        Assert.True(File.Exists(Path.Combine(root, "ph", "bricks.sh")));
        Assert.Equal(Path.Combine(root, "data"), PhPaths.DataDirectory());
        Assert.Equal(root, PhPaths.DorynRoot(Path.Combine(root, "ph", Shared.Brick, "src")));
    }

    [Fact]
    public void AFolderOutsideTheRepositoryIsRefused()
    {
        string outside = Directory.CreateTempSubdirectory("doryn-ph-").FullName;
        try
        {
            Assert.Throws<DirectoryNotFoundException>(() => PhPaths.DorynRoot(outside));
            // The folder needs both marks: a solution file alone is some other project's.
            File.WriteAllText(Path.Combine(outside, "Doryn.sln"), "");
            Assert.Throws<DirectoryNotFoundException>(() => PhPaths.DorynRoot(outside));
        }
        finally { Directory.Delete(outside, true); }
    }

    [Theory]
    [InlineData("W0_Seam", true)]
    [InlineData("W1A_Hygiene", true)]
    [InlineData("W12B_x9", true)]
    [InlineData("w1a_hygiene", false)]
    [InlineData("W1A", false)]
    [InlineData("W1A_", false)]
    [InlineData("W1AB_Two", false)]
    [InlineData("../src", false)]
    [InlineData("W1A_Hygiene/..", false)]
    [InlineData("build", false)]
    [InlineData("", false)]
    public void OnlyABricksNameIsABrick(string name, bool brick)
    {
        Assert.Equal(brick, PhPaths.IsBrick(name));
        if (!brick) Assert.Throws<ArgumentException>(() => PhPaths.BrickDirectory(name));
    }

    [Fact]
    public void ABricksFolderMustExist()
    {
        Assert.Equal(Path.Combine(PhPaths.DorynRoot(), "ph", Shared.Brick), PhPaths.BrickDirectory(Shared.Brick));
        Assert.Throws<DirectoryNotFoundException>(() => PhPaths.BrickDirectory("W9Z_NoSuchBrick"));
    }

    [Fact]
    public void TheExternalRowsAreAbsentUnlessNamedAndAMissingFileIsAnError()
    {
        Assert.Equal("DORYN_EXTERNAL_CSV", PhPaths.ExternalCsvVariable);   // ph/README.md and REPO_MAP.md name it
        Assert.Null(PhPaths.ExternalCsvAt(null));
        Assert.Null(PhPaths.ExternalCsvAt(""));
        string file = Path.GetTempFileName();
        try
        {
            Assert.Equal(Path.GetFullPath(file), PhPaths.ExternalCsvAt(file));
            File.Delete(file);
            Assert.Throws<FileNotFoundException>(() => PhPaths.ExternalCsvAt(file));
        }
        finally { File.Delete(file); }
    }
}

[Trait("Brick", "W0_Seam")]
public class DataTests
{
    /// <summary>Pass 2's locked sizes (PATHWAY §12, 2026-12-14): a brick reads these two splits and no other.</summary>
    [Fact]
    public void TheDataIsPass2sTrainingAndValidationSplits()
    {
        var data = Shared.Data;
        Assert.Equal(24_640, data.Train.Count);
        Assert.Equal(2_200, data.Validation.Count);
        Assert.All(data.Train, e => Assert.Equal(Split.Train, e.Split));
        Assert.All(data.Validation, e => Assert.Equal(Split.Validation, e.Split));
        int Of(Category c) => data.Validation.Count(e => e.Category == c);
        Assert.Equal((1_300, 600, 240, 60), (Of(Category.P), Of(Category.U), Of(Category.O), Of(Category.K)));
        Assert.Empty(data.Train.Select(e => e.Id).Intersect(data.Validation.Select(e => e.Id)));
    }

    /// <summary>The seam offers the sources and two splits. A third list would be the way to the closed split.</summary>
    [Fact]
    public void NothingButTheSourcesAndTheTwoSplitsIsOffered()
    {
        var offered = typeof(PhData).GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => m is PropertyInfo or FieldInfo or MethodInfo { IsSpecialName: false }).Select(m => m.Name).Order(StringComparer.Ordinal);
        Assert.Equal(["InView", "Load", "Sources", "Train", "Validation"], offered);
    }

    [Fact]
    public void AnExampleIsReadInTheViewAsked()
    {
        var data = Shared.Data;
        var plan = data.Validation.First(e => e.Category == Category.P);
        Assert.Equal(0, plan.View);
        var registers = data.InView(plan, 1);
        Assert.Equal(1, registers.View);
        Assert.NotEqual(plan.Request, registers.Request);
        Assert.Contains("$0", registers.Request, StringComparison.Ordinal);
        Assert.Contains("{{ inputs.arg", registers.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("{{ inputs.arg", plan.Output, StringComparison.Ordinal);
    }
}

[Trait("Brick", "W0_Seam")]
public class CueReaderTests
{
    private static IEnumerable<string> Roles(Reading r) => r.Cued.Select(c => c.Role);

    [Fact]
    public void ARegisterIsBlankedSoNoCueMatchesInsideAValue()
    {
        var reader = Shared.Reader;
        var plain = reader.Read("Uppercase \"Hello World\"");
        Assert.Equal("uppercase #############", plain.Masked);
        Assert.Equal(["text.upper"], Roles(plain));
        var quoted = reader.Read("count words: \"trim this then uppercase it\"");
        Assert.Equal(["text.word_count"], Roles(quoted));
        Assert.DoesNotContain("trim", quoted.Masked, StringComparison.Ordinal);
    }

    [Fact]
    public void TheKeysGoFromTheExactOrderToSortedRolesAndTypes()
    {
        var reader = Shared.Reader;
        var a = reader.Read("trim \"a b\" and uppercase \"c d\"");
        var b = reader.Read("uppercase \"c d\" and trim \"a b\"");
        Assert.Equal(["text.trim", "text.upper"], Roles(a));
        Assert.Equal(["text.upper", "text.trim"], Roles(b));
        Assert.Equal(CueReader.Levels, a.Keys.Count);
        Assert.StartsWith("text.trim $", a.Keys[0], StringComparison.Ordinal);
        Assert.StartsWith("text.upper $", b.Keys[0], StringComparison.Ordinal);
        Assert.NotEqual(a.Keys[0], b.Keys[0]);
        Assert.StartsWith("text.trim text.upper | ", a.Keys[1], StringComparison.Ordinal);
        Assert.NotEqual(a.Keys[1], b.Keys[1]);
        Assert.Equal(a.Keys[2], b.Keys[2]);
        // A role stands where its earliest cue matches, whichever of its cues that is.
        Assert.Equal(["text.upper", "text.trim"], Roles(reader.Read("uppercase \"a\" and trim \"b\" and make \"c\" all caps")));
        // Level 0 keeps where the registers stand among the roles; level 1 only their order.
        var c = reader.Read("trim and uppercase \"a b\" \"c d\"");
        Assert.Equal(a.Keys[1], c.Keys[1]);
        Assert.NotEqual(a.Keys[0], c.Keys[0]);
    }

    [Fact]
    public void ALeadingCueWordThatNoMatchedCueExplainsIsLoose()
    {
        var reader = Shared.Reader;
        Assert.Contains("trim", reader.Heads);
        Assert.Contains("uppercase", reader.Heads);
        Assert.Empty(reader.Read("trim \"a b\"").LooseHeads);
        // A cue matches by its fixed parts, so "uppercase" alone still names its role and is explained.
        Assert.Empty(reader.Read("trim \"a b\" then uppercase").LooseHeads);
        // "replace" needs its "with" and "in": without them no cue matches, and the word is loose.
        var loose = reader.Read("trim \"a b\" then replace it");
        Assert.Equal(["text.trim"], Roles(loose));
        Assert.Equal(["replace"], loose.LooseHeads);
    }

    [Fact]
    public void ACandidateCueRereadsOnlyWhereItChangesHowTheRoleIsNamed()
    {
        var reader = Shared.Reader;
        var role = Shared.Data.Sources.Roles["text.upper"];
        var cue = role.Cues.First(c => c.Text == "uppercase {obj}");
        var trimFirst = reader.Read("trim \"a b\" and uppercase \"c d\"");
        var trimLast = reader.Read("uppercase \"c d\" and trim \"a b\"");
        Assert.False(CueReader.Rereading(cue, "text.trim")(trimFirst));   // it matches after trim's own cue: text.trim starts where it did
        Assert.True(CueReader.Rereading(cue, "text.trim")(trimLast));     // it matches before trim's own cue: text.trim would start earlier
        Assert.False(CueReader.Rereading(cue, "text.upper")(trimFirst));  // text.upper is cued exactly there already
        Assert.True(CueReader.Rereading(cue, "text.lower")(trimFirst));   // text.lower is not cued: the candidate would add it
        Assert.False(CueReader.Rereading(cue, "text.lower")(reader.Read("trim \"a b\"")));   // no match, no change
    }
}

[Trait("Brick", "W0_Seam")]
public class CueTableTests
{
    private const string Upper = "{\"kind\":\"reply\",\"text\":\"upper\"}", Trim = "{\"kind\":\"reply\",\"text\":\"trim\"}";

    [Fact]
    public void TheTableAnswersOnlyAKeyWithOneOutputAndNeverAMajority()
    {
        var reader = Shared.Reader;
        var table = CueTable.Build(reader, new (string, string)[]
        {
            ("uppercase \"a\"", Upper), ("uppercase \"b c\"", Upper),
            ("trim \"a\"", Trim), ("trim \"b\"", Trim), ("trim \"c\"", Upper),
        });
        var sure = table.Find(reader.Read("uppercase \"something else\""));
        Assert.True(sure.Sure);
        Assert.Equal((0, Upper), (sure.Level, sure.Output));
        var split = table.Find(reader.Read("trim \"zzz\""));
        Assert.False(split.Sure);
        Assert.Equal(0, split.Level);        // the key was seen, with two outputs: no answer, and no falling through
        var unseen = table.Find(reader.Read("lowercase \"a\""));
        Assert.Equal((-1, false), (unseen.Level, unseen.Sure));
    }

    [Fact]
    public void AKeyUnseenAtOneLevelIsLookedUpAtTheNext()
    {
        var reader = Shared.Reader;
        var table = CueTable.Build(reader, new (string, string)[] { ("trim \"a b\" and uppercase \"c d\"", Upper) });
        Assert.Equal(0, table.Find(reader.Read("trim \"x\" and uppercase \"y\"")).Level);
        Assert.Equal(1, table.Find(reader.Read("trim and uppercase \"x\" \"y\"")).Level);
        var sorted = table.Find(reader.Read("uppercase \"y\" and trim \"x\""));
        Assert.Equal((2, Upper), (sorted.Level, sorted.Output));
        Assert.Equal([1, 1, 1], Enumerable.Range(0, CueReader.Levels).Select(table.Count));
    }

    /// <summary>
    /// A dated measurement (2026-12-23), pinned so that the port keeps the zero-model checks' lookup: Pass 2's
    /// training split gives 469, 320 and 133 keys; 76 of the 82 leading cue words are never loose in training; and on
    /// validation the table is sure of 1,506 requests of 2,200, 1,505 of them the gold output. Rule 3 (a loose
    /// leading cue word) fires on none of the 642 plans the table gets right, and on 23 of the 564 questions it gets
    /// right: applied to a reply, it would swap a correct question for a vaguer one.
    /// </summary>
    [Fact]
    public void Pass2sTableIsTheZeroModelChecksLookup()
    {
        var (data, reader, table) = (Shared.Data, Shared.Reader, Shared.Table);
        Assert.Equal([469, 320, 133], Enumerable.Range(0, CueReader.Levels).Select(table.Count));
        Assert.Equal((82, 76), (reader.Heads.Count, table.Heads.Count));
        var by = new SortedDictionary<string, int[]>(StringComparer.Ordinal);
        foreach (var e in data.Validation)
        {
            var reading = reader.Read(e.Request);
            var found = table.Find(reading);
            if (!by.TryGetValue(e.Category.ToString(), out int[]? n)) by[e.Category.ToString()] = n = new int[4];
            n[0]++;
            if (!found.Sure) continue;
            n[1]++;
            if (found.Output != data.InView(e, CueReader.View).Output) continue;
            n[2]++;
            if (table.Unexplained(reading).Count > 0) n[3]++;
        }
        // Per category: requests / sure / sure and the gold output / of those, rule 3 fires.
        Assert.Equal("K 60/59/59/0; O 240/240/240/0; P 1300/643/642/0; U 600/564/564/23",
                     string.Join("; ", by.Select(kv => kv.Key + " " + string.Join("/", kv.Value))));
        Assert.Equal((1_506, 1_505), (by.Values.Sum(n => n[1]), by.Values.Sum(n => n[2])));
    }

    [Fact]
    public void TheTableRoundTripsThroughJsonAndRefusesAnyOtherShape()
    {
        var reader = Shared.Reader;
        var table = CueTable.Build(reader, new (string, string)[] { ("uppercase \"a\"", Upper), ("trim \"a\"", Trim), ("trim \"b\"", Upper) });
        var json = table.ToJson();
        var back = CueTable.Parse(JsonNode.Parse(json.ToJsonString()));
        Assert.Equal(json.ToJsonString(), back.ToJson().ToJsonString());
        Assert.Equal(table.Heads.Order(StringComparer.Ordinal), back.Heads.Order(StringComparer.Ordinal));
        Assert.Equal(Upper, back.Find(reader.Read("uppercase \"z\"")).Output);
        Assert.False(back.Find(reader.Read("trim \"z\"")).Sure);

        JsonObject Changed(Action<JsonObject> change) { var o = (JsonObject)JsonNode.Parse(json.ToJsonString())!; change(o); return o; }
        Assert.Throws<InvalidDataException>(() => CueTable.Parse(null));
        Assert.Throws<InvalidDataException>(() => CueTable.Parse(Changed(o => o["extra"] = 1)));
        Assert.Throws<InvalidDataException>(() => CueTable.Parse(Changed(o => o.Remove("heads"))));
        Assert.Throws<InvalidDataException>(() => CueTable.Parse(Changed(o => ((JsonArray)o["levels"]!).Add(new JsonObject()))));
        Assert.Throws<InvalidDataException>(() => CueTable.Parse(Changed(o => ((JsonArray)o["levels"]!).RemoveAt(0))));
        Assert.Throws<InvalidDataException>(() => CueTable.Parse(Changed(o => ((JsonArray)o["levels"]!)[0] = 7)));
        Assert.Throws<InvalidDataException>(() => CueTable.Parse(Changed(o => ((JsonObject)((JsonArray)o["levels"]!)[0]!)["k"] = 7)));
        Assert.Throws<InvalidDataException>(() => CueTable.Parse(Changed(o => ((JsonArray)o["heads"]!).Add("trim"))));
        Assert.Throws<InvalidDataException>(() => CueTable.Parse(Changed(o => ((JsonArray)o["heads"]!).Add(7))));
    }
}
