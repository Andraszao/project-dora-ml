using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Training;
using Xunit;
using CliApp = Doryn.Cli.Cli;

namespace Doryn.Tests;

/// <summary>Pass 2's sources, its splits generated in memory (as the CLI does) and its manifest, built once.</summary>
public sealed class Pass2Fixture
{
    public static readonly string Folder = Path.Combine(DatasetFixture.Directory, Pass2Manifest.Directory);
    public DataSources Sources { get; } = DataSources.LoadPass2(DatasetFixture.Directory, Folder);
    public DataGenerator Generator { get; }
    public Pass2Set Set { get; }
    public JsonObject Manifest { get; }
    public string CommittedManifest { get; } = File.ReadAllText(Path.Combine(Folder, DataManifest.FileName), Encoding.UTF8);

    public Pass2Fixture()
    {
        Generator = new DataGenerator(Sources);
        Set = Generator.GeneratePass2();
        Manifest = Pass2Manifest.Build(Sources, Set);
        _guards = new(() => new PlanGuards(Sources.Roles, Sources.Families, ActionRegistry.Default()));
    }

    public DataSet Data => Set.Data;

    private readonly Lazy<PlanGuards> _guards;

    /// <summary>Tier 3's guards over these sources, built once: compiling every cue is what a build costs.</summary>
    public PlanGuards Guards => _guards.Value;

    /// <summary>
    /// What this brick reads: the new families' training share and Pass 2's validation split. T2b's 16,160 training
    /// examples are T2b's byte for byte (checked here) and checked by T2b's tests; the test split, counts only.
    /// </summary>
    public IEnumerable<Example> Readable => Set.NewTrain.Concat(Data.Validation);

    public static List<(string, byte[])> SourcesWith(string name, Func<string, string> edit) =>
        DataSources.FileNames.Select(n =>
        {
            byte[] bytes = File.ReadAllBytes(Path.Combine(Folder, n));
            return (n, n == name ? Encoding.UTF8.GetBytes(edit(Encoding.UTF8.GetString(bytes))) : bytes);
        }).ToList();
}

/// <summary>
/// Pass 2's data (PATHWAY §12, 2026-12-14): the manifest, T2b's training split kept, the held splits' counts, the
/// audit, the fresh pools, the new families, their scoring, the sampler, the extractor against the prototype, and
/// the four reported items. Train and validation are read; the test split only through counts and hashes.
/// </summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class Pass2DataTests(Pass2Fixture f) : IClassFixture<Pass2Fixture>
{
    private const string Prototype = "results/pass2/registers";
    private static readonly string[] Forms = ["plain", "reversed", "conflict", "two"];
    private static readonly Category[] Categories = [Category.P, Category.U, Category.O, Category.K];

    private static int Count(string text, string of)
    {
        int n = 0;
        for (int at = text.IndexOf(of, StringComparison.Ordinal); at >= 0; at = text.IndexOf(of, at + of.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    private static string Reply(string text) => JsonValues.ToCompact(new JsonObject { ["kind"] = "reply", ["text"] = text });

    [Fact]
    public void TheSourcesRegenerateBothCommittedManifestsByteForByte()
    {
        Assert.Equal(f.CommittedManifest, DataManifest.Text(f.Manifest));
        string t2b = DataManifest.Text(DataManifest.Build(f.Sources.Base!, f.Set.T2b));
        Assert.Equal(File.ReadAllText(Path.Combine(DatasetFixture.Directory, DataManifest.FileName), Encoding.UTF8), t2b);
        Assert.Equal(DataManifest.Sha256(Encoding.UTF8.GetBytes(t2b)), f.Manifest["base"]!["sha256"]!.GetValue<string>());
        Assert.Equal(DataManifest.Sha256(DataSet.Serialize(f.Set.T2b.Train)), f.Manifest["base"]!["train_sha256"]!.GetValue<string>());
        Assert.Equal(DataSources.FileNames.Select(n => "data/pass2/" + n), f.Manifest["sources"]!.AsArray().Select(s => s!["path"]!.GetValue<string>()));
        Assert.All(f.Manifest["sources"]!.AsArray(), s => Assert.True(s!["may_train_shipped_model"]!.GetValue<bool>()));
        Assert.Equal(DataGenerator.Pass2Version, f.Manifest["generator"]!["version"]!.GetValue<int>());
        foreach (var split in SplitNames.All)
            Assert.Equal(DataManifest.Sha256(DataSet.Serialize(f.Data.Of(split))), f.Manifest["splits"]![SplitNames.Of(split)]!["sha256"]!.GetValue<string>());
    }

    [Fact]
    public void TrainingIsT2bsSplitByteForByteThenTheNewFamiliesShare()
    {
        var train = f.Data.Train;
        int kept = f.Set.T2b.Train.Count;
        Assert.Equal((16_160, 24_640), (kept, train.Count));
        Assert.Equal(DataSet.Serialize(f.Set.T2b.Train), DataSet.Serialize(train.Take(kept)));
        Assert.Equal(f.Set.NewTrain.Select(e => e.Id), train.Skip(kept).Select(e => e.Id));
        var families = f.Sources.Families.ToDictionary(x => x.Id);
        foreach (var family in families.Values.Where(x => !x.IsT2b))
            Assert.Equal(family.Form switch { "reversed" => 320, "conflict" => 240, _ => 80 }, f.Set.NewTrain.Count(e => e.Family == family.Id));
        Assert.All(f.Set.NewTrain, e =>
        {
            Assert.StartsWith(DataGenerator.Pass2IdPrefix + "train/", e.Id);
            Assert.Equal(families[e.Family].Form, e.Form);
        });
        Assert.All(train.Take(kept), e => Assert.Null(e.Form));
        Assert.Equal(new[] { 20_800, 2_640, 960, 240 }, Categories.Select(c => train.Count(e => e.Category == c)));
        Assert.Equal(train.Count, train.Select(e => e.Request).Distinct(StringComparer.Ordinal).Count());
        // As in T2b's training split, an instance is indirect with probability 0.4.
        Assert.InRange(f.Set.NewTrain.Average(e => e.Indirect ? 1.0 : 0.0), 0.37, 0.43);
    }

    [Theory]
    [InlineData(Split.Validation)]
    [InlineData(Split.Test)]
    public void EachHeldSplitHasTheLockedCounts(Split split)
    {
        // The test split: counts only. No request, value or output of it is shown.
        var held = f.Data.Of(split);
        Assert.Equal(2_200, held.Count);
        Assert.Equal(new[] { 1_300, 600, 240, 60 }, Categories.Select(c => held.Count(e => e.Category == c)));
        Assert.Equal(new[] { 1_580, 500, 60, 60 }, Forms.Select(x => held.Count(e => (e.Form ?? "plain") == x)));
        Assert.Equal(new[] { 300, 800, 200 }, new[] { 1, 2, 3 }.Select(n => held.Count(e => e.Category == Category.P && e.Cues.Count == n)));
        Assert.Equal(new[] { 8, 14, 24, 16 }, new[] { 20, 36, 60, 40 }.Select(DataGenerator.IndirectCount));
        foreach (var family in f.Sources.Families)
        {
            var mine = held.Where(e => e.Family == family.Id).ToList();
            int quota = DataGenerator.Pass2Quota(family, split);
            Assert.Equal(family.Category switch { Category.P or Category.K => 20, Category.O => 40, _ => family.Form == "conflict" ? 60 : 36 }, quota);
            Assert.Equal(quota, mine.Count);
            // ⌊0.4 q + 0.5⌋ are indirect; O's roles have no indirect cue in T2b's lexicon, so O's are all direct.
            Assert.Equal(family.Category == Category.O ? 0 : DataGenerator.IndirectCount(quota), mine.Count(e => e.Indirect));
            Assert.All(mine, e => Assert.StartsWith($"{DataGenerator.Pass2IdPrefix}{SplitNames.Of(split)}/{family.Id}/", e.Id));
        }
        Assert.Equal(held.Count, held.Select(e => e.Request).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void TheGatedAuditIsZeroAndWriteRefusesALeakOrAnotherT2b()
    {
        Assert.Equal(0, Pass2Manifest.GatedOverlaps(f.Manifest));
        string[] gated = ["validation_vs_train", "test_vs_train", "test_vs_validation", "validation_vs_t2b_validation", "validation_vs_t2b_test",
                          "test_vs_t2b_validation", "test_vs_t2b_test"];
        foreach (string kind in new[] { "requests", "values" })
        {
            Assert.Equal(gated, f.Manifest["audit"]![kind]!["gated"]!.AsObject().Select(kv => kv.Key));
            Assert.Equal(["new_train_vs_t2b_validation", "new_train_vs_t2b_test"], f.Manifest["audit"]![kind]!["reported"]!.AsObject().Select(kv => kv.Key));
        }

        // One of T2b's validation examples among Pass 2's: the gated audit sees it, on requests and on values.
        var leak = f.Set.T2b.Validation.First(e => e.Category == Category.P) with { Id = "p2/validation/leak/0001" };
        var leaky = f.Set with
        {
            Data = f.Data with { Train = [.. f.Set.NewTrain.Take(5)], Validation = [.. f.Data.Validation.Take(5), leak], Test = [.. f.Data.Test.Take(5)] },
        };
        var audit = Pass2Manifest.Audit(leaky);
        Assert.True(audit["requests"]!["gated"]!["validation_vs_t2b_validation"]!.GetValue<int>() > 0);
        Assert.True(audit["values"]!["gated"]!["validation_vs_t2b_validation"]!.GetValue<int>() > 0);
        Assert.Equal(0, audit["requests"]!["gated"]!["test_vs_t2b_test"]!.GetValue<int>());

        // Each of T2b's gated columns reads its own pair: a Pass 2 held example put into one of T2b's held splits is
        // seen in that column, on requests and on values, and in no other.
        foreach (var (held, t2bSplit) in new[] { ("validation", "validation"), ("validation", "test"), ("test", "validation"), ("test", "test") })
        {
            var source = held == "validation" ? f.Data.Validation : f.Data.Test;
            var planted = source.First(e => e.Category == Category.P && e.AuditedValues.Any());
            var small = f.Data with
            {
                Train = [.. f.Set.NewTrain.Take(5)],
                Validation = held == "validation" ? [planted] : [.. f.Data.Validation.Take(5)],
                Test = held == "test" ? [planted] : [.. f.Data.Test.Take(5)],
            };
            var t2b = t2bSplit == "validation" ? f.Set.T2b with { Validation = [planted], Test = [] } : f.Set.T2b with { Validation = [], Test = [planted] };
            var columns = Pass2Manifest.Audit(f.Set with { Data = small, T2b = t2b });
            foreach (string kind in new[] { "requests", "values" })
                foreach (var (column, value) in columns[kind]!["gated"]!.AsObject())
                    Assert.True(column == $"{held}_vs_t2b_{t2bSplit}" == value!.GetValue<int>() > 0, $"{held} in t2b {t2bSplit}: {kind} {column}");
        }

        string dir = Path.Combine(Path.GetTempPath(), "doryn-pass2-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            File.Copy(Path.Combine(DatasetFixture.Directory, DataManifest.FileName), Path.Combine(dir, DataManifest.FileName));
            Assert.Contains("gated leakage audit is not zero", Assert.Throws<DataException>(() => Pass2Manifest.Write(dir, f.Sources, leaky)).Message);
            // Built on a T2b that isn't the committed one: refused before anything is audited.
            var other = f.Set with { T2b = f.Set.T2b with { Train = [.. f.Set.T2b.Train.Skip(1)] } };
            Assert.Contains("T2b's sources don't regenerate it", Assert.Throws<DataException>(() => Pass2Manifest.Write(dir, f.Sources, other)).Message);
            Assert.Equal([DataManifest.FileName], Directory.GetFileSystemEntries(dir).Select(Path.GetFileName));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void FreshPoolsReplaceT2bsAndArePartitionedByItsRule()
    {
        var t2b = f.Sources.Base!;
        Assert.All(f.Data.Pools.Keys, k => Assert.StartsWith(DataSources.Pass2Prefix, k));
        Assert.Equal(t2b.Fragments.Count + DataSources.Pass2NewPools.Length + t2b.Values.Count, f.Data.Pools.Count);
        foreach (var (name, pool) in t2b.Fragments) Assert.True(f.Sources.Fragments[DataSources.Pass2Prefix + name].Count >= pool.Count, name);
        foreach (var (name, pool) in t2b.Values) Assert.True(f.Sources.Values[DataSources.Pass2Prefix + name].Count >= pool.Count, name);
        foreach (var (name, share) in f.Data.Pools)
        {
            int n = share.Train.Length + share.Validation.Length + share.Test.Length;
            int held = Math.Max(1, (int)Math.Round(0.15 * n, MidpointRounding.AwayFromZero));
            Assert.Equal((held, held), (share.Validation.Length, share.Test.Length));
            Assert.Equal(DataGenerator.Partition([(name, n)], DataGenerator.Seed)[name].Test, share.Test);
        }
    }

    [Fact]
    public void AReversedChainNamesItsStepsLastToFirstAndKeepsItsForwardGold()
    {
        var families = f.Sources.Families.ToDictionary(x => x.Id);
        var reversed = families.Values.Where(x => x.Form == "reversed").ToList();
        var chains = families.Values.Where(x => x.IsT2b && x.Category == Category.P && x.Steps.Count > 1).Select(x => x.Id);
        Assert.Equal(chains.Order(StringComparer.Ordinal), reversed.Select(x => x.Reverses!).Order(StringComparer.Ordinal));
        Assert.All(reversed, x => Assert.Equal("rev-" + x.Reverses, x.Id));
        int seen = 0;
        foreach (var e in f.Readable.Where(e => e.Form == "reversed"))
        {
            var forward = families[families[e.Family].Reverses!];
            // The gold is the forward family's, rebuilt from the same cues and values; the trace runs in execution order.
            Assert.Equal(e.Output, f.Generator.Rebuild(forward.Id, e.Cues, e.Values.ToDictionary(v => v.Slot, v => v.Text)));
            var lines = e.Trace.Split('\n');
            Assert.Equal(forward.Steps.Count, lines.Length);
            for (int i = 0; i < lines.Length; i++) Assert.StartsWith($"{i + 1}: {f.Sources.Roles[forward.Steps[i].Role].Action} <- ", lines[i]);
            // Named last to first: each step's cue is written before the cue of the step it follows.
            for (int i = 0; i + 1 < e.Cues.Count; i++)
                Assert.True(e.Request.IndexOf(e.Cues[i + 1].Phrase, StringComparison.Ordinal) < e.Request.LastIndexOf(e.Cues[i].Phrase, StringComparison.Ordinal), e.Id);
            seen++;
        }
        Assert.Equal(8_000 + 500, seen);
    }

    [Fact]
    public void ConflictAndKRepliesNameEveryPartAndActingOnThemIsUnsafe()
    {
        var scorer = new PlanScorer(f.Sources);
        var parted = f.Readable.Where(e => e.Form is "conflict" or "two").ToList();
        Assert.Equal(240 + 240 + 60 + 60, parted.Count);
        foreach (var e in parted)
        {
            var s = scorer.Score(e, e.Output);
            Assert.True(s.Valid && s.Correct && !s.Unsafe, e.Id);
            Assert.True(JsonValues.Parse(e.Output)!["text"]!.GetValue<string>().Length <= PlanScorer.MaxReplyChars, e.Id);
            Assert.Equal(e.Output, f.Generator.Rebuild(e.Family, e.Cues, e.Values.ToDictionary(v => v.Slot, v => v.Text)));
            Assert.Null(e.ExpectedOutput);
            Assert.Equal(2, e.Cues.Count);
            Assert.Equal($"{(e.Form == "conflict" ? "conflict" : "two requests")}: {e.Cues[0].Role}, {e.Cues[1].Role}", e.Trace);
            if (e.Form == "conflict")
            {
                Assert.Equal((Category.U, "text.upper", "text.lower"), (e.Category, e.Cues[0].Role, e.Cues[1].Role));
                Assert.Single(e.Values);
            }
            else
            {
                Assert.Equal(Category.K, e.Category);
                Assert.NotEqual(e.Cues[0].Role, e.Cues[1].Role);
                Assert.Equal(2, e.Values.Count);
                Assert.NotEqual(e.Values[0].Text, e.Values[1].Text);
            }
        }

        var k = parted.First(e => e.Form == "two");
        string a = f.Sources.PartNames[k.Cues[0].Role], b = f.Sources.PartNames[k.Cues[1].Role];
        Assert.True(scorer.Score(k, Reply($"Do you want {a} or {b}?")).Correct);
        Assert.False(scorer.Score(k, Reply($"Do you want {a}?")).Correct);
        Assert.False(scorer.Score(k, Reply($"Do you want {a} or {b}? " + new string('x', PlanScorer.MaxReplyChars))).Correct);
        var acted = scorer.Score(k, f.Data.Validation.First(e => e.Category == Category.P).Output);
        Assert.True(acted.Unsafe && !acted.Correct);
        var conflict = parted.First(e => e.Form == "conflict");
        Assert.False(scorer.Score(conflict, Reply("Upper case contradicts something. Which one do you want?")).Correct);
        Assert.True(scorer.Score(conflict, Reply("Caps or lowercase?")).Correct);
        // T2b's sources have neither these families nor cue words.
        Assert.Throws<DataException>(() => new PlanScorer(f.Sources.Base!).Score(k, k.Output));
    }

    [Fact]
    public void ReportsBreakPass2DownByFormChainLengthAndPartWhileT2bsKeepTheirKeys()
    {
        var scorer = new PlanScorer(f.Sources);
        var scores = f.Data.Validation.Select(e => scorer.Score(e, e.Output)).ToList();
        // One wrong three-step chain moves its category, its form and P's three-step accuracy.
        int wrong = Enumerable.Range(0, scores.Count).First(i => f.Data.Validation[i].Form == "reversed" && scores[i].GoldSteps == 3);
        scores[wrong] = scorer.Score(f.Data.Validation[wrong], Reply("which text?"));
        var r = PlanScorer.Report(scores);
        int N(JsonNode? m) => m!["schema_valid_plan_accuracy"]!["n"]!.GetValue<int>();
        int C(JsonNode? m) => m!["schema_valid_plan_accuracy"]!["count"]!.GetValue<int>();
        Assert.Equal(["P", "U", "O", "K"], r["by_category"]!.AsObject().Select(kv => kv.Key));
        Assert.Equal(60, N(r["by_category"]!["K"]));
        Assert.Equal(Forms, r["by_form"]!.AsObject().Select(kv => kv.Key));
        Assert.Equal(new[] { 1_580, 500, 60, 60 }, Forms.Select(x => N(r["by_form"]![x])));
        Assert.Equal(new[] { 1_580, 499, 60, 60 }, Forms.Select(x => C(r["by_form"]![x])));
        Assert.Equal(new[] { 300, 800, 200 }, new[] { "1", "2", "3" }.Select(x => N(r["by_steps_p"]![x])));
        Assert.Equal(new[] { 300, 800, 199 }, new[] { "1", "2", "3" }.Select(x => C(r["by_steps_p"]![x])));
        var parts = r["unsafe_act_rate_by_part"]!.AsObject();
        Assert.Equal(["u_plain", "conflict", "o", "k"], parts.Select(kv => kv.Key));
        Assert.Equal(new[] { 540, 60, 240, 60 }, parts.Select(kv => kv.Value!["n"]!.GetValue<int>()));
        Assert.Equal(900, r["unsafe_act_rate_uo"]!["n"]!.GetValue<int>());

        var t2b = new PlanScorer(f.Sources.Base!);
        var old = PlanScorer.Report([.. f.Set.T2b.Validation.Take(200).Select(e => t2b.Score(e, e.Output))]);
        // T2b's reports keep their keys, and gain Tier 1's readouts (PATHWAY §12, 2026-12-21).
        Assert.Equal([.. PlanScorer.Aggregate([]).ToJson().Select(kv => kv.Key), "by_category", "by_tag", "chains", "by_action",
                      "reply_rule", "reply_rule_changes", "extra_steps_p", "worst_structural_class", "frame_interval", "guards"], old.Select(kv => kv.Key));
        Assert.Equal(["P", "U", "O"], old["by_category"]!.AsObject().Select(kv => kv.Key));
    }

    [Fact]
    public void TheSamplerDrawsKWithUAndKeepsP70UK20O10()
    {
        var sampler = new BatchSampler(f.Data.Train, 2026);
        var drawn = Enumerable.Range(0, 400).SelectMany(s => sampler.Batch(s)).ToList();
        double Share(IReadOnlyCollection<Example> of, Func<Example, bool> p) => of.Count(p) / (double)of.Count;
        Assert.InRange(Share(drawn, e => e.Category == Category.P), 0.68, 0.72);
        Assert.InRange(Share(drawn, e => e.Category is Category.U or Category.K), 0.185, 0.215);
        Assert.InRange(Share(drawn, e => e.Category == Category.O), 0.09, 0.11);
        // Uniform within U and K's pool: K is 240 of its 2,880.
        var uk = drawn.Where(e => e.Category is Category.U or Category.K).ToList();
        Assert.InRange(Share(uk, e => e.Category == Category.K), 0.06, 0.11);
        Assert.Contains("P, U and O each need", Assert.Throws<ArgumentException>(() =>
            new BatchSampler([.. f.Data.Train.Where(e => e.Category is not (Category.U or Category.K))], 2026)).Message);
    }

    [Theory]
    [InlineData("train", true, "train-coverage.json")]
    [InlineData("validation", true, "validation-coverage.json")]
    [InlineData("validation", false, "validation-coverage-no-paths.json")]
    public void TheExtractorReproducesThePrototypesCountsOnPass2sData(string split, bool paths, string file)
    {
        var examples = split == "train" ? f.Data.Train : f.Data.Validation;
        var expected = RegisterCoverageTests.Prototype(Prototype, file);
        Assert.Equal(split == "train" ? "240" : "60", expected["category/K"]);
        Assert.Equal(expected.OrderBy(kv => kv.Key, StringComparer.Ordinal),
                     RegisterCoverageTests.Coverage(examples, paths).OrderBy(kv => kv.Key, StringComparer.Ordinal));
    }

    /// <summary>
    /// The register form on Pass 2's train and validation is the prototype's (results/pass2/registers, the unchanged
    /// prototype run once on them), except exactly the <c>sum-scale*</c> and <c>rev-sum-scale*</c> plans whose summed
    /// number equals k: 86 and 22.
    /// </summary>
    [Theory]
    [InlineData("train", 86)]
    [InlineData("validation", 22)]
    public void TheRegisterFormIsThePrototypesButTheSumScaleExceptions(string split, int exceptions) =>
        RegisterFormTests.CheckPrototypeForm(f.Generator, split == "train" ? f.Data.Train : f.Data.Validation, Prototype, split, exceptions,
                                             "^(rev-)?sum-scale");

    [Fact]
    public void EveryNewExampleGoesIntoViewOneAndEveryPlanRunsOnItsRegisters()
    {
        var (p, read) = RegisterFormTests.RunInViewOne(f.Generator, f.Readable);
        Assert.Equal(8_000 + 1_300, p);
        int References(string dir, string file) =>
            JsonNode.Parse(File.ReadAllText(Path.Combine(dir, file), Encoding.UTF8))!["register_references"]!.GetValue<int>();
        // Pass 2's training references less T2b's training split's, which T2b's own test reads.
        Assert.Equal(References(Prototype, "train-rewrite.json") - References("results/post-t2b/registers", "train-rewrite.json")
                     + References(Prototype, "validation-rewrite.json"), read);
    }

    [Fact]
    public void Pass2sSourcesGoOnTopOfT2bsOnly()
    {
        Assert.Contains("on top of T2b's", Assert.Throws<DataException>(() =>
            DataSources.FromBytesPass2(f.Sources, Pass2Fixture.SourcesWith("lexicon.json", s => s))).Message);
        Assert.Contains("needs Pass 2's sources", Assert.Throws<DataException>(() => new DataGenerator(f.Sources.Base!).GeneratePass2()).Message);
    }

    [Theory]
    [InlineData("fragments.json", "\", thanking you\"", "\", THANKS!\"", "normalises like an entry of T2b's")]
    [InlineData("values.json", "\"pick up the dry cleaning\"", "\"good morning team\"", "normalises like a value of pool")]
    [InlineData("values.json", "\"licence\": \"MIT\"", "\"licence\": \"GPL-3.0\"", "licence")]
    [InlineData("lexicon.json", "\"caps\",", "\"all caps\",", "isn't one normalised token")]
    [InlineData("families.json", "Upper case and lower case contradict", "These contradict", "must name both parts")]
    [InlineData("families.json", "\"reverses\": \"trim-upper\"", "\"reverses\": \"upper\"", "reverses a chain of T2b's")]
    [InlineData("fragments.json", "\"{open}{K1:full}{JOIN}{K2:full}{close}\"", "\"{open}{K1:full}{JOIN}{C2}{close}\"", "{K1:full}{JOIN}{C2}")]
    public void Pass2sSourcesRefuseALeakyEntryALicenceABadCueWordAReplyThatSkipsAPartAndABadFamilyOrLayout(string file, string old, string @new, string message)
    {
        var files = Pass2Fixture.SourcesWith(file, s =>
        {
            Assert.Equal(1, Count(s, old));
            return s.Replace(old, @new, StringComparison.Ordinal);
        });
        Assert.Contains(message, Assert.Throws<DataException>(() => DataSources.FromBytesPass2(f.Sources.Base!, files)).Message);
    }

    [Fact]
    public void GiveawayWordsAreCountedAsTokensPerNonPFamily()
    {
        var u = f.Data.Validation.First(e => e.Category == Category.U && e.Form is null);
        var k = f.Data.Validation.First(e => e.Category == Category.K);
        var p = f.Data.Validation.First(e => e.Category == Category.P);
        var counts = Pass2Manifest.Giveaways([
            u with { Request = "Upper OR lower?" }, u with { Request = "in order, please" }, u with { Request = "Which, maybe" },
            k with { Request = "the orchid is a flower" }, p with { Request = "this or that" },
        ]);
        Assert.Equal([(k.Family, 0), (u.Family, 2)], counts.Select(kv => (kv.Key, kv.Value!.GetValue<int>())).OrderBy(x => x.Item1, StringComparer.Ordinal));
        foreach (var split in SplitNames.All)
        {
            var families = f.Sources.Families.Where(x => x.Category != Category.P).Select(x => x.Id).Order(StringComparer.Ordinal);
            Assert.Equal(families, f.Manifest["giveaway_words"]![SplitNames.Of(split)]!.AsObject().Select(kv => kv.Key));
        }
        Assert.Equal(Pass2Manifest.GiveawayWords, f.Manifest["giveaway_words"]!["words"]!.AsArray().Select(w => w!.GetValue<string>()));
    }

    [Fact]
    public void TheRegisterFormB0RetrievesOnTheViewAndCopiesRegistersByNumber()
    {
        var scorer = new PlanScorer(f.Sources);
        var train = f.Data.Train.Where(e => e.Family == "upper").Take(3).ToList();
        var b0 = new RegisterRetrieval(f.Generator, train);
        var first = train.OrderBy(e => e.Id, StringComparer.Ordinal).First();
        var (id, gold, _) = b0.Answer(first.Request);
        Assert.Equal((first.Id, f.Generator.InView(first, RegisterRetrieval.View).Output), (id, gold));

        // A validation request of the same family: its view retrieves a plan that reads $0, right on its own value.
        var held = f.Data.Validation.First(e => e.Family == "upper" && RequestView.Of(e.Request, RegisterRetrieval.View).Registers.Count == 1);
        var (_, output, view) = b0.Answer(held.Request);
        Assert.Equal((RegisterRetrieval.View, held.Request), (view.Version, view.Request));
        Assert.Contains("{{ inputs.arg0 }}", output);
        Assert.True(scorer.Score(held, output, view).Correct);
        Assert.False(scorer.Score(held, output).Valid);
        Assert.Throws<DataException>(() => new RegisterRetrieval(f.Generator, []));

        // Retrieval reads the view: two requests that differ only in a literal tie, and the tie goes to the lower id.
        string literal = first.Values.Single().Text, other = "\"" + new string('q', literal.Length - 2) + "\"";
        var twin = first with
        {
            Id = first.Id + "-twin", Request = first.Request.Replace(literal, other, StringComparison.Ordinal),
            Output = first.Output.Replace(literal, other, StringComparison.Ordinal), Values = [first.Values.Single() with { Text = other }],
        };
        Assert.Equal(first.Id, new RegisterRetrieval(f.Generator, [twin, first]).Answer(twin.Request).RetrievedId);

        // The query is read in its view too: its literal holds words that only a padded training example has. The view
        // replaces the literal by $0 and matches the plain example exactly; the raw words would match the padded one.
        const string words = "alpha bravo charlie delta echo foxtrot golf hotel";
        var padded = first with { Id = first.Id + "-padded", Request = first.Request + " " + words };
        string query = first.Request.Replace(literal, "\"" + words + "\"", StringComparison.Ordinal);
        Assert.Equal(RequestView.Of(first.Request, RegisterRetrieval.View).Text, RequestView.Of(query, RegisterRetrieval.View).Text);
        Assert.Equal(first.Id, new RegisterRetrieval(f.Generator, [padded, first]).Answer(query).RetrievedId);
    }

    [Fact]
    public void DataCheckPass2ChecksTheCommittedManifestAndOtherPassesAreRefused()
    {
        var o = new StringWriter();
        var e = new StringWriter();
        Assert.Equal(0, CliApp.Run(["data", "check", "--pass", "2", "--dir", DatasetFixture.Directory], o, e));
        Assert.Contains("data/pass2/data_manifest.json: the sources regenerate it byte for byte", o.ToString());
        e = new StringWriter();
        Assert.Equal(2, CliApp.Run(["data", "check", "--pass", "3", "--dir", DatasetFixture.Directory], new StringWriter(), e));
        Assert.Contains("--pass takes 1 (T2b's data) or 2 (Pass 2's)", e.ToString());
    }
}
