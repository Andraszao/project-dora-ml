using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.PostHorizon.W0_Seam;
using Doryn.Tensors;
using Doryn.Training;
using Xunit;
using Xunit.Abstractions;

namespace Doryn.PostHorizon.W1C_TeachCache;

/// <summary>Synthetic batches only: made-up words, never the owner's external rows.</summary>
public static class Batches
{
    /// <summary>
    /// One row of each conflict kind, two clean rows (1 and 5), and the broken records the reader must survive. The
    /// expected report, row by row, is <see cref="ConflictKinds"/>.
    /// </summary>
    public static readonly string Conflicting = string.Join("\n",
        "phrase,role,derived",
        "blorp {obj},text.upper,0",
        "blorp {obj},text.upper,0",
        "zib {obj},text.trim,0",
        "{obj} zib,text.lower,0",
        "\"quux, {obj}\",text.trim,0",
        "Frob {obj},text.trim,0",
        "frob \"x\" {obj},text.trim,0",
        "frob {obj},text.trim",
        "frob {obj},text.trim,yes",
        "",
        "glark {obj},text.uper,0",
        "snarf {obj},file.write,0",
        "uppercase {obj},text.lower,0",
        "convert {obj},text.lower,0",
        "wibble {obj},text.length,1",
        "frob " + new string('x', 200) + " {obj},text.trim,0",
        "\"unclosed {obj},text.trim,0",
        "");

    public static readonly (int Row, string Kind)[] ConflictKinds =
    [
        (2, TeachOverlayStore.Duplicate), (3, TeachOverlayStore.ContradictingTarget), (4, TeachOverlayStore.ContradictingTarget),
        (6, TeachOverlayStore.Malformed), (7, TeachOverlayStore.Malformed), (8, TeachOverlayStore.Malformed), (9, TeachOverlayStore.Malformed),
        (10, TeachOverlayStore.Malformed), (11, TeachOverlayStore.UnknownRole), (12, TeachOverlayStore.NotScopeFree),
        (13, TeachOverlayStore.LexiconCollision), (14, TeachOverlayStore.RereadsTraining), (15, TeachOverlayStore.Derived),
        (16, TeachOverlayStore.Malformed), (17, TeachOverlayStore.Malformed),
    ];

    public const string Clean = "phrase,role,derived\r\nblorp {obj},text.upper,0\r\n\"quux, {obj}\",text.trim,0\r\nzib {obj},text.lower,0\r\n";
}

[Trait("Brick", "W1C_TeachCache")]
public class TeachStoreTests
{
    private static TeachOverlayStore Store(ulong seed = 7) => TeachOverlayStore.Create(TeachData.Context, seed);

    private static TeachRow Row(string phrase, string role, int derived = 0, int row = 1) => new(row, row + 1, phrase, role, derived);

    [Fact]
    public void ATaughtPhraseIsOneMoreCueOfItsRoleAndNothingElseChanges()
    {
        var store = Store();
        int lexiconCues = TeachData.Context.Lexicon["text.upper"].Cues.Count;
        Assert.Equal(1UL, store.Teach("blorp {obj}", "text.upper", 0));
        Assert.Equal(1UL, store.Version);
        var taught = Assert.Single(store.Entries);
        Assert.Equal(("blorp {obj}", "text.upper", 1UL), (taught.Phrase, taught.Role, taught.Version));
        Assert.True(Uuid7Builder.IsV7(taught.Id));
        Assert.Equal((1UL, 0u), (Uuid7Builder.TickOf(taught.Id), Uuid7Builder.CounterOf(taught.Id)));
        // A phrase is its pattern: the placeholder's place doesn't make another phrase. A longer phrase is another one.
        Assert.Same(taught, store.Find("{obj} blorp"));
        Assert.Null(store.Find("blorp it {obj}"));
        Assert.Null(store.Find("Blorp {obj}"));
        var roles = store.Roles();
        Assert.Equal(lexiconCues + 1, roles["text.upper"].Cues.Count);
        Assert.Equal("blorp {obj}", roles["text.upper"].Cues[^1].Text);
        Assert.Equal(lexiconCues, TeachData.Context.Lexicon["text.upper"].Cues.Count);
        var reader = new CueReader(roles, new PlanGuards(roles, TeachData.Data.Sources.Families, ActionRegistry.Default()));
        Assert.Equal(["text.upper"], reader.Read("blorp \"hello there\"").Cued.Select(c => c.Role));
        Assert.Empty(CueReader.For(TeachData.Data.Sources).Read("blorp \"hello there\"").Cued);
        Assert.Equal(taught, store.Near("blorp {obj}", 0).Single().Entry);
    }

    [Fact]
    public void APhraseAMachineProducedIsRefused()
    {
        var store = Store();
        var e = Assert.Throws<InvalidOperationException>(() => store.Teach("wibble {obj}", "text.length", 1));
        Assert.Contains("derived = 1", e.Message, StringComparison.Ordinal);
        Assert.Equal(0UL, store.Version);
        Assert.Empty(store.Entries);
        Assert.Empty(store.Log);
        var report = store.Check([Row("wibble {obj}", "text.length", derived: 1)]);
        Assert.Equal(TeachOverlayStore.Derived, Assert.Single(report.Conflicts).Kind);
        Assert.Equal(TeachOverlayStore.Malformed, Assert.Single(store.Check([Row("wibble {obj}", "text.length", derived: 2)]).Conflicts).Kind);
        // The same phrase confirmed by a person is taught.
        Assert.Equal(1UL, store.Teach("wibble {obj}", "text.length", 0));
    }

    [Fact]
    public void TheCsvReportNamesEveryConflictRowByRowAndTeachesNothing()
    {
        var store = Store();
        var report = store.CheckCsv(Batches.Conflicting);
        Assert.Equal(Batches.ConflictKinds, report.Conflicts.Select(c => (c.Row, c.Kind)));
        Assert.All(report.Conflicts.Where(c => c.Row < 17), c => Assert.Equal(c.Row + 1, c.Line));
        Assert.Equal(12, report.Rows.Count);
        string Detail(int row) => report.Conflicts.Single(c => c.Row == row).Detail;
        Assert.Equal("row 1 gives the same phrase and role", Detail(2));
        Assert.Equal("the batch gives this phrase 2 roles: text.lower, text.trim", Detail(3));
        Assert.Contains("capital", Detail(6), StringComparison.Ordinal);
        Assert.Contains("quote inside a field", Detail(7), StringComparison.Ordinal);
        Assert.Contains("2 fields", Detail(8), StringComparison.Ordinal);
        Assert.Contains("derived is 0", Detail(9), StringComparison.Ordinal);
        Assert.Equal("an empty line", Detail(10));
        Assert.Contains("did you mean text.upper", Detail(11), StringComparison.Ordinal);
        Assert.Contains("runs no action", Detail(12), StringComparison.Ordinal);
        Assert.Equal("the phrase is a lexicon cue of text.upper", Detail(13));
        Assert.StartsWith("the phrase would change the roles ", Detail(14), StringComparison.Ordinal);
        Assert.Contains("at most 200", Detail(16), StringComparison.Ordinal);
        Assert.Equal("a quote is never closed", Detail(17));
        Assert.False(report.Clean);
        Assert.Throws<InvalidOperationException>(() => store.Apply(report));
        Assert.Equal(0UL, store.Version);
        Assert.Empty(store.Entries);
        // The same batch gives the same report, byte for byte.
        Assert.Equal(JsonValues.ToCompact(report.ToJson()), JsonValues.ToCompact(store.CheckCsv(Batches.Conflicting).ToJson()));
    }

    [Fact]
    public void ACleanBatchIsTaughtAsOneEditInRowOrder()
    {
        var store = Store();
        var report = store.CheckCsv(Batches.Clean);
        Assert.True(report.Clean);
        Assert.Equal(1UL, store.Apply(report));
        Assert.Equal(["blorp {obj}", "quux, {obj}", "zib {obj}"], store.Entries.Select(t => t.Phrase));
        Assert.Equal([0u, 1u, 2u], store.Entries.Select(t => Uuid7Builder.CounterOf(t.Id)));
        Assert.All(store.Entries, t => Assert.Equal(1UL, Uuid7Builder.TickOf(t.Id)));
        // A report is applied once: the store has moved on.
        Assert.Throws<InvalidOperationException>(() => store.Apply(report));
    }

    [Fact]
    public void TheStoresOwnPhrasesAreCheckedToo()
    {
        var store = Store();
        store.Teach("blorp {obj}", "text.upper", 0);
        var same = store.Check([Row("{obj} blorp", "text.upper"), Row("zib {obj}", "text.trim", row: 2)]);
        Assert.Equal((1, TeachOverlayStore.Duplicate, "the phrase is already taught to text.upper"),
                     (Assert.Single(same.Conflicts).Row, same.Conflicts[0].Kind, same.Conflicts[0].Detail));
        var other = store.Check([Row("blorp {obj}", "text.lower"), Row("zib {obj}", "text.trim", row: 2)]);
        Assert.Equal((1, TeachOverlayStore.ContradictingTarget, "the phrase is taught to text.upper; forget it first"),
                     (Assert.Single(other.Conflicts).Row, other.Conflicts[0].Kind, other.Conflicts[0].Detail));
        // Within one batch, two rows of one pattern with two roles contradict each other, whatever the store holds.
        var both = store.Check([Row("{obj} blorp", "text.upper"), Row("blorp {obj}", "text.lower", row: 2)]);
        Assert.Equal([TeachOverlayStore.ContradictingTarget, TeachOverlayStore.ContradictingTarget], both.Conflicts.Select(c => c.Kind));
    }

    [Fact]
    public void AReportFromAnotherVersionOrAnotherStoreIsRefused()
    {
        var store = Store();
        var early = store.Check([Row("blorp {obj}", "text.upper")]);
        store.Teach("zib {obj}", "text.lower", 0);
        var e = Assert.Throws<InvalidOperationException>(() => store.Apply(early));
        Assert.Contains("checked at version 0", e.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => store.Apply(Store().Check([Row("blorp {obj}", "text.upper")])));
        Assert.Throws<InvalidOperationException>(() => store.Apply(store.Check([])));
        Assert.Equal(1UL, store.Version);
    }

    [Fact]
    public void ForgettingIsAnEditAndAnUntaughtPhraseIsRefused()
    {
        var store = Store();
        store.Teach("blorp {obj}", "text.upper", 0);
        store.Teach("zib {obj}", "text.lower", 0);
        Assert.Equal(3UL, store.Forget("{obj} blorp"));
        Assert.Null(store.Find("blorp {obj}"));
        Assert.Equal(["zib {obj}"], store.Entries.Select(t => t.Phrase));
        var e = Assert.Throws<InvalidOperationException>(() => store.Forget("zab {obj}"));
        Assert.Contains("did you mean zib {obj}", e.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => store.Forget("blorp {obj}"));
        Assert.Equal(3UL, store.Version);
        Assert.Equal(["teach", "teach", "forget"], store.Log.Select(r => r.Op));
        Assert.Equal(4UL, store.Teach("blorp {obj}", "text.trim", 0));
    }

    [Fact]
    public void ARoleThatRunsAScopedOrUnknownActionIsRefused()
    {
        var lexicon = TeachData.Context.Lexicon.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        lexicon["file.write.taught"] = new Role("file.write.taught", "file.write@1", []);
        lexicon["text.shout"] = new Role("text.shout", "text.shout@1", []);
        var context = new TeachContext(lexicon, TeachData.Context.Sources, ActionRegistry.Default(), TeachData.Context.Training);
        var store = TeachOverlayStore.Create(context, 1);
        var report = store.Check([Row("snarf {obj}", "file.write.taught"), Row("snarf {obj}", "text.shout", row: 2), Row("blorp {obj}", "text.upper", row: 3)]);
        Assert.Equal([(1, TeachOverlayStore.NotScopeFree), (2, TeachOverlayStore.NotScopeFree)], report.Conflicts.Select(c => (c.Row, c.Kind)));
        Assert.Contains("has a scope", report.Conflicts[0].Detail, StringComparison.Ordinal);
        Assert.Contains("registry doesn't hold", report.Conflicts[1].Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "the first line must be the header phrase,role,derived")]
    [InlineData("phrase,role\nblorp {obj},text.upper\n", "the first line must be the header phrase,role,derived")]
    [InlineData("\"phrase\",role,derived,\nblorp {obj},text.upper,0\n", "the first line must be the header phrase,role,derived")]
    [InlineData("phrase,role,derived\n", "the file has a header and no row")]
    public void ABrokenHeaderOrAnEmptyFileIsRefusedWhole(string csv, string why)
    {
        var report = Store().CheckCsv(csv);
        var conflict = Assert.Single(report.Conflicts);
        Assert.Equal((0, TeachOverlayStore.Malformed, why), (conflict.Row, conflict.Kind, conflict.Detail));
        Assert.Empty(report.Rows);
    }

    [Fact]
    public void QuotedFieldsFollowRfc4180AndNothingIsTrimmed()
    {
        var (rows, problems) = TeachCsv.Parse("phrase,role,derived\n\"say \"\"hi\"\" to {obj}\",text.upper,0\n blorp {obj},text.upper,0\n\"a\"b,text.upper,0\n");
        Assert.Equal(["say \"hi\" to {obj}", " blorp {obj}"], rows.Select(r => r.Phrase));
        Assert.Equal((3, "text after a closing quote"), (Assert.Single(problems).Row, problems[0].Detail));
        Assert.Equal(TeachOverlayStore.Malformed, Store().Check([rows[1]]).Conflicts.Single().Kind);   // a leading space is refused, not trimmed
    }
}

[Trait("Brick", "W1C_TeachCache")]
public class TeachPersistenceTests
{
    private static TeachOverlayStore Edited(ulong seed = 7)
    {
        var store = TeachOverlayStore.Create(TeachData.Context, seed);
        store.Apply(store.CheckCsv("phrase,role,derived\nblorp {obj},text.upper,0\nzib {obj},text.lower,0\n"));
        store.Teach("frob {obj}", "text.trim", 0);
        store.Forget("zib {obj}");
        return store;
    }

    private static string WithFile(Func<string, string> body)
    {
        var dir = Directory.CreateTempSubdirectory("doryn-w1c-");
        try { return body(Path.Combine(dir.FullName, "taught.json")); }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void TheStoreRoundTripsThroughItsFileAndGoesOnAsIfNeverSaved()
    {
        var store = Edited();
        WithFile(path =>
        {
            store.Save(path);
            string text = File.ReadAllText(path);
            Assert.EndsWith("}\n", text, StringComparison.Ordinal);
            var back = TeachOverlayStore.Load(path, TeachData.Context);
            Assert.Equal(text, JsonValues.ToIndented(back.ToJson()) + "\n");
            Assert.Equal((3UL, 7UL), (back.Version, back.Seed));
            Assert.Equal(store.Entries, back.Entries);
            Assert.Equal(store.Log, back.Log);
            Assert.Equal(store.Teach("glark {obj}", "text.length", 0), back.Teach("glark {obj}", "text.length", 0));
            Assert.Equal(store.Entries[^1].Id, back.Entries[^1].Id);
            return text;
        });
        var json = (JsonObject)JsonNode.Parse(JsonValues.ToCompact(Edited().ToJson()))!;
        Assert.Equal(["format", "version", "note", "sources", "seed", "log"], json.Select(p => p.Key));
        Assert.Equal("doryn-ph-teach-overlay", (string)json["format"]!);
        Assert.Equal(1, (int)json["version"]!);
        Assert.Equal("0000000000000007", (string)json["seed"]!);
        var log = (JsonArray)json["log"]!;
        Assert.Equal(4, log.Count);
        Assert.Equal(["id", "version", "op", "phrase", "role", "derived"], ((JsonObject)log[0]!).Select(p => p.Key));
        Assert.Equal(["id", "version", "op", "phrase"], ((JsonObject)log[3]!).Select(p => p.Key));
        Assert.Equal([1, 1, 2, 3], log.Select(r => (int)r!["version"]!));
    }

    [Fact]
    public void TwoStoresWithOneSeedWriteTheSameBytesAndAnotherSeedOnlyOtherIds()
    {
        string a = JsonValues.ToIndented(Edited(7).ToJson()), b = JsonValues.ToIndented(Edited(7).ToJson());
        Assert.Equal(a, b);
        var other = Edited(8);
        Assert.NotEqual(a, JsonValues.ToIndented(other.ToJson()));
        Assert.Equal(Edited(7).Log.Select(r => (r.Version, r.Op, r.Phrase, r.Role)), other.Log.Select(r => (r.Version, r.Op, r.Phrase, r.Role)));
    }

    public static IEnumerable<object[]> Tampered()
    {
        JsonObject Record(JsonObject o, int i) => (JsonObject)((JsonArray)o["log"]!)[i]!;
        var cases = new (string Name, Action<JsonObject> Edit)[]
        {
            ("an extra key", o => o["extra"] = 1),
            ("a missing key", o => o.Remove("note")),
            ("another format", o => o["format"] = "doryn-experimental-pack"),
            ("format version 2", o => o["version"] = 2),
            ("the version as text", o => o["version"] = "1"),
            ("the version as 1.0", o => o["version"] = 1.0m),
            ("a note that isn't text", o => o["note"] = 1),
            ("other sources", o => ((JsonObject)o["sources"]!)["data/other.json"] = "00"),
            ("a short seed", o => o["seed"] = "7"),
            ("a seed in capitals", o => o["seed"] = "000000000000000A"),
            ("a log that isn't an array", o => o["log"] = new JsonObject()),
            ("an unknown op", o => Record(o, 0)["op"] = "delete"),
            ("a record with an extra key", o => Record(o, 0)["note"] = "x"),
            ("a record without its role", o => Record(o, 0).Remove("role")),
            ("a machine-produced record", o => Record(o, 1)["derived"] = 1),
            ("a version that skips one", o => Record(o, 3)["version"] = 4),
            ("a version 0", o => Record(o, 0)["version"] = 0),
            ("an id from another tail", o => Record(o, 2)["id"] = Flip((string)Record(o, 2)["id"]!)),
            ("an id that isn't one", o => Record(o, 2)["id"] = "not an id"),
            ("two records swapped", o => { var log = (JsonArray)o["log"]!; var first = log[0]!.DeepClone(); log[0] = log[1]!.DeepClone(); log[1] = first; }),
            ("a lexicon cue taught", o => Record(o, 2)["phrase"] = "uppercase {obj}"),
            ("a phrase taught twice", o => Record(o, 1)["phrase"] = "{obj} blorp"),
            ("a forget of a phrase never taught", o => Record(o, 3)["phrase"] = "glark {obj}"),
        };
        return cases.Select(c => new object[] { c.Name, c.Edit });
    }

    private static string Flip(string id) => id[..^1] + (id[^1] == '0' ? '1' : '0');

    [Theory]
    [MemberData(nameof(Tampered))]
    public void AFileThatIsntWhatTheStoreWritesIsRefused(string name, Action<JsonObject> edit)
    {
        var json = (JsonObject)JsonNode.Parse(JsonValues.ToCompact(Edited().ToJson()))!;
        edit(json);
        Assert.NotNull(name);
        Assert.Throws<InvalidDataException>(() => TeachOverlayStore.Parse(JsonNode.Parse(json.ToJsonString()), TeachData.Context));
        // The untouched file still loads.
        TeachOverlayStore.Parse(JsonNode.Parse(JsonValues.ToCompact(Edited().ToJson())), TeachData.Context);
    }

    [Fact]
    public void BytesThatArentTheStoresJsonAreRefused()
    {
        string good = JsonValues.ToIndented(Edited().ToJson()) + "\n";
        WithFile(path =>
        {
            void Refused(byte[] bytes)
            {
                File.WriteAllBytes(path, bytes);
                Assert.Throws<InvalidDataException>(() => TeachOverlayStore.Load(path, TeachData.Context));
            }
            Refused([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(good)]);
            Refused([.. Encoding.UTF8.GetBytes(good[..^3]), 0xFF, .. Encoding.UTF8.GetBytes(good[^3..])]);
            Refused(Encoding.UTF8.GetBytes(good.Replace("\"format\": ", "\"format\": \"x\",\n  \"format\": ", StringComparison.Ordinal)));
            Refused(Encoding.UTF8.GetBytes("{"));
            File.WriteAllBytes(path, Encoding.UTF8.GetBytes(good));
            Assert.Equal(3UL, TeachOverlayStore.Load(path, TeachData.Context).Version);
            return good;
        });
    }
}

[Trait("Brick", "W1C_TeachCache")]
public class TeachTrapTests(ITestOutputHelper output)
{
    [Fact]
    public void ValidThenTrapThenValidGivesTheSameAnswer()
    {
        var store = TeachOverlayStore.Create(TeachData.Context, 3);
        store.Teach("blorp {obj}", "text.upper", 0);
        string Answer() => $"{store.Version} {store.Find("blorp {obj}")?.Role} {JsonValues.ToCompact(store.ToJson())}";
        string first = Answer();
        Assert.Throws<InvalidOperationException>(() => store.Apply(store.CheckCsv(Batches.Conflicting)));
        Assert.Throws<InvalidOperationException>(() => store.Teach("wibble {obj}", "text.length", 1));
        Assert.Throws<InvalidOperationException>(() => store.Teach("uppercase {obj}", "text.lower", 0));
        Assert.Throws<InvalidOperationException>(() => store.Teach("blorp {obj}", "text.lower", 0));
        Assert.Throws<InvalidOperationException>(() => store.Teach("convert {obj}", "text.lower", 0));
        Assert.Throws<InvalidOperationException>(() => store.Forget("glark {obj}"));
        Assert.Null(store.Find("blorp {obj} quickly"));
        var tampered = store.ToJson();
        ((JsonObject)((JsonArray)tampered["log"]!)[0]!)["derived"] = 1;
        Assert.Throws<InvalidDataException>(() => TeachOverlayStore.Parse(JsonNode.Parse(tampered.ToJsonString()), TeachData.Context));
        Assert.Equal(first, Answer());
    }

    /// <summary>
    /// A cache in front of the store, keyed by phrase, answering with the role the store routes it to. 3,000 lookups
    /// (seeded) over six phrases with an edit every 150 (a teach or a forget, 19 in all). The cache takes the store's
    /// version before each lookup: no answer it serves is stale. The control ignores versions and serves stale ones.
    /// <para>
    /// Run 2's bar (2026-12-23, set before run 2): the fenced code reproduces run 1's numbers exactly, with the control
    /// compiled with the tests' <see cref="NoVersionCheck"/> instead of run 1's constructor flag. Run 1: 19 edits;
    /// versioned 2,880 served, 0 stale; control 2,994 served, 964 stale. Pinned below; run 1's own bars stay.
    /// </para>
    /// </summary>
    [Fact]
    public void AnEditInvalidatesTheCacheInFrontOfTheStore()
    {
        string[] phrases = ["blorp {obj}", "zib {obj}", "frob {obj}", "glark {obj}", "quux {obj}", "snorkel {obj}"];
        string[] roles = ["text.upper", "text.lower", "text.trim", "text.length"];
        (int Served, int Stale, ulong Version) Run<TChecks>(VersionedS3Fifo<string, TChecks> cache) where TChecks : struct, IAnswerChecks
        {
            var store = TeachOverlayStore.Create(TeachData.Context, 5);
            var rng = new SplitMix64(12);
            int served = 0, stale = 0;
            for (int i = 0; i < 3_000; i++)
            {
                if (i > 0 && i % 150 == 0)
                {
                    string p = phrases[rng.NextInt(phrases.Length)];
                    if (store.Find(p) is null) store.Teach(p, roles[rng.NextInt(roles.Length)], 0);
                    else store.Forget(p);
                }
                cache.Advance(store.Version);
                string phrase = phrases[rng.NextInt(phrases.Length)], truth = store.Find(phrase)?.Role ?? "not taught";
                var key = Hash128.Of(phrase, 6);
                if (cache.TryGet(key, phrase, out string? answer))
                {
                    served++;
                    if (answer != truth) stale++;
                }
                else cache.Put(key, phrase, truth);
            }
            return (served, stale, store.Version);
        }
        var versioned = Run(new VersionedS3Fifo<string>());
        var control = Run(new VersionedS3Fifo<string, NoVersionCheck>(VersionedS3Fifo<string>.DefaultBudgetBytes));
        output.WriteLine($"store and cache, 3000 lookups, {versioned.Version} edits: versioned served {versioned.Served}, stale {versioned.Stale}; "
                         + $"unversioned control served {control.Served}, stale {control.Stale}");
        Assert.Equal(19UL, versioned.Version);
        Assert.Equal(0, versioned.Stale);
        Assert.True(versioned.Served > 2_000);
        Assert.True(control.Stale > 0);
        // Run 2's bar: run 1's numbers, exactly.
        Assert.Equal((2_880, 0, 19UL), versioned);
        Assert.Equal((2_994, 964, 19UL), control);
    }
}
