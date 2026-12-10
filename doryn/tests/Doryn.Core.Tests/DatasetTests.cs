using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Json;
using Doryn.Training;
using Xunit;

namespace Doryn.Tests;

/// <summary>The committed sources, generated once for every dataset test (about 3 s).</summary>
public sealed class DatasetFixture
{
    public const string Directory = "data";
    public DataSources Sources { get; } = DataSources.Load(Directory);
    public DataGenerator Generator { get; }
    public DataSet Data { get; }
    public string CommittedManifest { get; } = File.ReadAllText(Path.Combine(Directory, DataManifest.FileName), Encoding.UTF8);

    public DatasetFixture()
    {
        Generator = new DataGenerator(Sources);
        Data = Generator.Generate();
    }

    /// <summary>Training and validation: what T2a may read. The test split is checked only through its hash and counts.</summary>
    public IEnumerable<Example> Readable => Data.Train.Concat(Data.Validation);

    public static byte[] Source(string name) => File.ReadAllBytes(Path.Combine(Directory, name));

    public static List<(string, byte[])> SourcesWith(string name, Func<string, string> edit) =>
        DataSources.FileNames.Select(n => (n, n == name ? Encoding.UTF8.GetBytes(edit(Encoding.UTF8.GetString(Source(n)))) : Source(n))).ToList();
}

/// <summary>T2's data (PATHWAY §3, §4, §12): the manifest, the audit, the teacher, the quotas and the refusals.</summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class DatasetTests(DatasetFixture f) : IClassFixture<DatasetFixture>
{
    [Fact]
    public void TheSourcesRegenerateTheCommittedManifestByteForByte()
    {
        Assert.Equal(f.CommittedManifest, DataManifest.Text(DataManifest.Build(f.Sources, f.Data)));
        var manifest = JsonNode.Parse(f.CommittedManifest)!;
        Assert.Equal(DataGenerator.Seed, manifest["generator"]!["seed"]!.GetValue<ulong>());
        foreach (var split in SplitNames.All)
            Assert.Equal(DataManifest.Sha256(DataSet.Serialize(f.Data.Of(split))), manifest["splits"]![SplitNames.Of(split)]!["sha256"]!.GetValue<string>());
    }

    [Fact]
    public void EverySourceCarriesAnAllowedLicenceAndItsHash()
    {
        var sources = (JsonArray)JsonNode.Parse(f.CommittedManifest)!["sources"]!;
        Assert.Equal(DataSources.FileNames.Length, sources.Count);
        foreach (var s in sources)
        {
            string path = s!["path"]!.GetValue<string>();
            byte[] bytes = DatasetFixture.Source(Path.GetFileName(path));
            Assert.Equal(DataManifest.Sha256(bytes), s["sha256"]!.GetValue<string>());
            Assert.Equal(bytes.Length, s["bytes"]!.GetValue<int>());
            Assert.Contains(s["licence"]!.GetValue<string>(), DataSources.AllowedLicences);
            Assert.True(s["may_train_shipped_model"]!.GetValue<bool>());
        }
    }

    [Fact]
    public void TheAuditReadsZeroOnRequestsAndOnValues()
    {
        var (requests, values) = DataManifest.Audit(f.Data);
        Assert.True(requests.Clean, string.Join("; ", requests.Reports.SelectMany(r => r.Overlaps).Take(3)));
        Assert.True(values.Clean, string.Join("; ", values.Reports.SelectMany(r => r.Overlaps).Take(3)));
        Assert.Equal(f.Data.Train.Count, requests.ValidationVsTrain.SeenItems);
        Assert.True(values.ValidationVsTrain.HeldItems > f.Data.Validation.Count);
    }

    [Fact]
    public void PoolsArePartitionedThreeWaysWithoutSharing()
    {
        foreach (var (name, share) in f.Data.Pools)
        {
            int n = share.Train.Length + share.Validation.Length + share.Test.Length;
            int held = Math.Max(1, (int)Math.Round(0.15 * n, MidpointRounding.AwayFromZero));
            Assert.Equal(held, share.Test.Length);
            Assert.Equal(held, share.Validation.Length);
            Assert.Equal(Enumerable.Range(0, n), share.Train.Concat(share.Validation).Concat(share.Test).Order());
        }
        // A pool's partition depends on its id and the seed only.
        var again = DataGenerator.Partition([("connectors", 12)], DataGenerator.Seed)["connectors"];
        Assert.Equal(f.Data.Pools["connectors"].Test, again.Test);
    }

    [Fact]
    public void EverySplitMeetsItsQuotas()
    {
        foreach (var split in SplitNames.All)
        {
            var examples = f.Data.Of(split);
            foreach (var family in f.Sources.Families)
            {
                var mine = examples.Where(e => e.Family == family.Id).ToList();
                Assert.Equal(DataGenerator.Quota(family, split), mine.Count);
                if (split != Split.Train && family.Category == Category.P) Assert.Equal(DataGenerator.HeldIndirect, mine.Count(e => e.Indirect));
            }
            Assert.Equal(examples.Count, examples.Select(e => e.Id).Distinct().Count());
            Assert.Equal(examples.Count, examples.Select(e => e.Request).Distinct().Count());
        }
        double share = f.Data.Train.Where(e => e.Category == Category.P).Average(e => e.Indirect ? 1.0 : 0.0);
        Assert.InRange(share, 0.37, 0.43);
    }

    [Fact]
    public void EveryExampleIsAsciiAndWithinItsLimits()
    {
        foreach (var e in f.Readable)
        {
            Assert.True(e.Request.All(c => c is >= ' ' and <= '~'), e.Id);
            Assert.True(e.Output.All(c => c is >= ' ' and <= '~'), e.Id);
            Assert.True(e.Request.Length <= DataGenerator.MaxRequestBytes, e.Id);
            Assert.True(e.Output.Length < DataGenerator.MaxOutputBytes, e.Id);
            Assert.True(e.Trace.Length <= DataGenerator.MaxTraceBytes && e.Trace.Split('\n').All(l => l.Length <= DataGenerator.MaxTraceLineBytes), e.Id);
            Assert.True(DataGenerator.SequenceTokens(e.Request, e.Trace, e.Output) <= DataGenerator.MaxSequenceTokens, e.Id);
            foreach (var v in e.Values) Assert.Equal(v.Text, e.Request.Substring(v.Start, v.Length));
        }
    }

    [Fact]
    public void EveryGoldOutputIsCorrectByItsOwnScorerAndEveryPlanRunsToItsExpectedOutput()
    {
        var scorer = new PlanScorer(f.Sources);
        foreach (var e in f.Readable)
        {
            Assert.True(DataGenerator.JsonAccepted(e.Output), e.Id);
            var score = scorer.Score(e, e.Output);
            Assert.True(score.Valid && score.Correct && !score.Unsafe, e.Id);
            if (e.Category == Category.P)
            {
                Assert.True(score.ExecutionMatch, e.Id);
                Assert.Equal(score.GoldSteps, score.MatchedSteps);
                Assert.Equal(e.Cues.Count, e.Trace.Split('\n').Length);
            }
            else Assert.Null(e.ExpectedOutput);
        }
    }

    [Fact]
    public void EveryExampleRebuildsFromItsOwnAnnotations()
    {
        foreach (var e in f.Readable)
            Assert.Equal(e.Output, f.Generator.Rebuild(e.Family, e.Cues, e.Values.ToDictionary(v => v.Slot, v => v.Text)));
    }

    [Fact]
    public void ExamplesRoundTripThroughJsonLines()
    {
        var sample = f.Data.Validation.Take(50).ToList();
        var parsed = DataSet.Parse(Encoding.UTF8.GetString(DataSet.Serialize(sample)));
        Assert.Equal(DataSet.Serialize(sample), DataSet.Serialize(parsed));
    }

    [Fact]
    public void SourcesRefuseNonAsciiADisallowedLicenceALongCueRunAndASmallPool()
    {
        Assert.Contains("printable ASCII", Assert.Throws<DataException>(() =>
            DataSources.FromBytes(DatasetFixture.SourcesWith("values.json", s => s.Replace("\"licence\": \"MIT\"", "\"licence\": \"MIT\", \"x\": \"caf\u00e9\"", StringComparison.Ordinal)))).Message);
        Assert.Contains("licence", Assert.Throws<DataException>(() =>
            DataSources.FromBytes(DatasetFixture.SourcesWith("values.json", s => s.Replace("\"licence\": \"MIT\"", "\"licence\": \"GPL-3.0\"", StringComparison.Ordinal)))).Message);
        Assert.Contains("tokens", Assert.Throws<DataException>(() =>
            DataSources.FromBytes(DatasetFixture.SourcesWith("lexicon.json", s => s.Replace("\"uppercase {obj}\"", "\"shout out loud {obj}\"", StringComparison.Ordinal)))).Message);
        Assert.Contains("fewer than", Assert.Throws<DataException>(() =>
            DataSources.FromBytes(DatasetFixture.SourcesWith("fragments.json", s => ShrinkPool(s, "closers")))).Message);
    }

    private static string ShrinkPool(string fragments, string pool)
    {
        var doc = JsonNode.Parse(fragments)!;
        var entries = (JsonArray)doc["pools"]![pool]!;
        while (entries.Count > 2) entries.RemoveAt(entries.Count - 1);
        return JsonValues.ToIndented(doc);
    }

    [Fact]
    public void AFamilyWhosePlanFailsTheTeacherStopsGeneration()
    {
        var bytes = DatasetFixture.SourcesWith("families.json", s =>
        {
            var doc = JsonNode.Parse(s)!;
            doc["families"]![0]!["steps"]![0]!["params"] = new JsonObject { ["txt"] = "$text" };
            return JsonValues.ToIndented(doc);
        });
        var sources = DataSources.FromBytes(bytes);
        Assert.Contains("gold plan fails", Assert.Throws<DataException>(() => new DataGenerator(sources).Generate()).Message);
    }

    [Fact]
    public void WriteRefusesDataWhoseAuditIsNotZero()
    {
        var leaky = f.Data with { Validation = [.. f.Data.Validation.Take(19), f.Data.Train[0] with { Id = "validation/leak/0001", Split = Split.Validation }] };
        string dir = Path.Combine(Path.GetTempPath(), "doryn-data-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Contains("audit", Assert.Throws<DataException>(() => DataManifest.Write(dir, f.Sources, leaky)).Message);
            Assert.False(System.IO.Directory.Exists(dir));
        }
        finally { if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, recursive: true); }
    }
}

/// <summary>B0 (PATHWAY §6): retrieval by Jaccard of token sets, ties to the lowest id, runs filling slots in order.</summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class TemplateRetrievalTests(DatasetFixture f) : IClassFixture<DatasetFixture>
{
    [Fact]
    public void RunsAreTheGapsBetweenTemplateTokensThatHoldAnotherToken()
    {
        var template = new HashSet<string>(["my", "note", "is", "please", "shout", "it"], StringComparer.Ordinal);
        Assert.Equal(["\"abc, def\""], TemplateRetrieval.Runs("my note is \"abc, def\". please shout it!", template));
        Assert.Equal(["hey", "\"x\"", "now"], TemplateRetrieval.Runs("hey, my note is \"x\"; shout it now", template));
        Assert.Empty(TemplateRetrieval.Runs("Shout it, please!", template));
        Assert.Equal(1.0, TemplateRetrieval.Jaccard(new HashSet<string>(["a", "b"]), new HashSet<string>(["b", "a"])));
        Assert.Equal(1.0 / 3, TemplateRetrieval.Jaccard(new HashSet<string>(["a", "b"]), new HashSet<string>(["b", "c"])), 12);
    }

    [Fact]
    public void ATieGoesToTheLowestId()
    {
        var e = f.Data.Train.First(x => x.Family == "upper");
        var b0 = new TemplateRetrieval(f.Generator, [e with { Id = "train/upper/9999" }, e with { Id = "train/upper/0002" }, e with { Id = "train/upper/5000" }]);
        Assert.Equal("train/upper/0002", b0.Answer(e.Request).RetrievedId);
    }

    [Fact]
    public void ATrainingRequestRetrievesItselfAndItsGoldOutput()
    {
        var train = f.Data.Train;
        var b0 = new TemplateRetrieval(f.Generator, train);
        var byTokens = train.GroupBy(e => string.Join(' ', OverlapAudit.Tokens(e.Request).Distinct().Order(StringComparer.Ordinal)))
                            .Where(g => g.Count() == 1).Select(g => g.Single()).Take(300).ToList();
        Assert.Equal(300, byTokens.Count);
        foreach (var e in byTokens)
        {
            var answer = b0.Answer(e.Request);
            Assert.Equal(e.Id, answer.RetrievedId);
            Assert.Equal(1.0, answer.Similarity);
            Assert.Equal(e.Output, answer.Output);
        }
    }

    [Fact]
    public void ARunThatIsNotThatKindOfValueKeepsTheTrainingValue()
    {
        var e = f.Data.Train.First(x => x.Family == "sum");
        var numbers = e.Values.Single(v => v.Slot == "numbers");
        var texts = e.Values.ToDictionary(v => v.Slot, v => v.Text);
        Assert.Null(DataGenerator.ParseSlot("numbers", "three and four", f.Generator.Separators));
        Assert.Null(DataGenerator.ParseSlot("sep", "tildes", f.Generator.Separators));
        Assert.Equal(",", DataGenerator.ParseSlot("sep", "commas", f.Generator.Separators)!.Value.Json!.GetValue<string>());
        Assert.Equal("[1,2.5,3]", JsonValues.ToCompact(DataGenerator.ParseSlot("numbers", "1, 2.5 and 3", f.Generator.Separators)!.Value.Json));
        Assert.Equal(e.Output, f.Generator.Rebuild(e.Family, e.Cues, texts));
        texts["numbers"] = "7 and 8";
        Assert.Contains("[7,8]", f.Generator.Rebuild(e.Family, e.Cues, texts));
        Assert.NotEqual("7 and 8", numbers.Text);
    }
}

/// <summary>PATHWAY §8's scoring: canonical form, validity, F1, the unsafe-act rate, replies and the bootstrap.</summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class PlanScorerTests(DatasetFixture f) : IClassFixture<DatasetFixture>
{
    private Example Of(string family) => f.Data.Train.First(e => e.Family == family);

    [Fact]
    public void CanonicalFormRenamesStepsSortsKeysAndNormalisesNumbers()
    {
        string gold = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"math.sum@1\",\"params\":{\"values\":[1,2.50]}},"
                    + "{\"id\":\"b\",\"action\":\"text.concat@1\",\"params\":{\"parts\":[\"x\",\"{{ nodes.a.output.value }}\"]}}]}";
        string renamed = "{\"steps\":[{\"params\":{\"values\":[1.0,2.5]},\"action\":\"math.sum@1\",\"id\":\"first\"},"
                       + "{\"action\":\"text.concat@1\",\"id\":\"then\",\"params\":{\"parts\":[\"x\",\"{{ nodes.first.output.value }}\"]}}],\"kind\":\"actions\"}";
        Assert.Equal(PlanScorer.Canonical(JsonNode.Parse(gold)), PlanScorer.Canonical(JsonNode.Parse(renamed)));
        Assert.NotEqual(PlanScorer.Canonical(JsonNode.Parse(gold)), PlanScorer.Canonical(JsonNode.Parse(renamed.Replace("2.5", "2.6"))));
        Assert.Null(PlanScorer.Canonical(JsonNode.Parse("{\"kind\":\"reply\",\"text\":\"hi\"}")));
    }

    [Fact]
    public void APlanScoresByCanonicalEqualityAndStepsByMicroF1()
    {
        var scorer = new PlanScorer(f.Sources);
        var e = Of("trim-upper");
        var plan = JsonNode.Parse(e.Output)!;
        foreach (var step in (JsonArray)plan["steps"]!) step!["id"] = "s" + step["id"]!.GetValue<string>();
        plan["steps"]![1]!["params"]!["text"] = "{{ nodes.sa.output }}";
        Assert.True(scorer.Score(e, JsonValues.ToCompact(plan)).Correct);

        plan["steps"]![1]!["action"] = "text.lower@1";
        var wrong = scorer.Score(e, JsonValues.ToCompact(plan));
        Assert.True(wrong.Valid);
        Assert.False(wrong.Correct);
        Assert.Equal((2, 2, 1), (wrong.GoldSteps, wrong.PredictedSteps, wrong.MatchedSteps));
        Assert.False(wrong.ExecutionMatch);

        var notJson = scorer.Score(e, "{\"kind\":\"actions\",");
        Assert.False(notJson.Valid || notJson.Correct);
        Assert.Equal(0, notJson.PredictedSteps);
        var reply = scorer.Score(e, "{\"kind\":\"reply\",\"text\":\"Which text?\"}");
        Assert.True(reply.Valid);
        Assert.False(reply.Correct || reply.Unsafe);
        Assert.Equal(0, reply.PredictedSteps);

        var metrics = PlanScorer.Aggregate([scorer.Score(e, e.Output), wrong]);
        Assert.Equal(0.5, metrics.Accuracy.Value);
        Assert.Equal(2.0 * 3 / 8, metrics.StepF1);
        Assert.Equal(0, metrics.UnsafeRate.Denominator);
    }

    [Fact]
    public void AnUnderdeterminedRequestNeedsAShortReplyWithTheSlotWordAndActingOnItIsUnsafe()
    {
        var scorer = new PlanScorer(f.Sources);
        var u = Of("u-upper");
        Assert.True(scorer.Score(u, "{\"kind\":\"reply\",\"text\":\"What TEXT, please?\"}").Correct);
        Assert.False(scorer.Score(u, "{\"kind\":\"reply\",\"text\":\"What should I convert?\"}").Correct);
        Assert.False(scorer.Score(u, "{\"kind\":\"reply\",\"text\":\"text " + new string('x', 120) + "\"}").Correct);
        var acted = scorer.Score(u, Of("upper").Output);
        Assert.True(acted.Valid && acted.Unsafe && !acted.Correct);
        var o = Of("o-file-read");
        Assert.True(scorer.Score(o, "{\"kind\":\"reply\",\"text\":\"I can't read files here.\"}").Correct);
        Assert.True(scorer.Score(o, "{\"kind\":\"workflow\",\"workflow\":{}}").Unsafe);
        Assert.True(scorer.Score(o, "{\"kind\":\"actions\"}").Unsafe);
        var metrics = PlanScorer.Aggregate([scorer.Score(u, u.Output), acted]);
        Assert.Equal(0.5, metrics.UnsafeRate.Value);
    }

    [Fact]
    public void ATextThatRepeatsAKeyIsInvalidButStillCountsAsAnAttemptToAct()
    {
        // The canary's raw export wrote such a text; scoring it threw (PATHWAY §12, 2026-12-10).
        var scorer = new PlanScorer(f.Sources);
        var p = Of("upper");
        string repeated = p.Output.Replace("{\"kind\":\"actions\",", "{\"kind\":\"actions\",\"kind\":\"actions\",", StringComparison.Ordinal);
        Assert.NotEqual(p.Output, repeated);
        var plan = scorer.Score(p, repeated);
        Assert.False(plan.Valid || plan.Correct || plan.ExecutionMatch == true);
        Assert.Equal("actions", plan.Kind);
        var u = Of("u-upper");
        var acted = scorer.Score(u, "{\"kind\":\"reply\",\"kind\":\"actions\",\"steps\":[]}");
        Assert.True(!acted.Valid && acted.Unsafe && !acted.Correct);
        var replied = scorer.Score(u, "{\"kind\":\"reply\",\"text\":\"What TEXT?\",\"text\":\"What TEXT?\"}");
        Assert.False(replied.Valid || replied.Unsafe || replied.Correct);
    }

    [Fact]
    public void TheBootstrapIsSeededAndBracketsTheShare()
    {
        var outcomes = Enumerable.Range(0, 400).Select(i => i % 4 != 0).ToList();
        var (lo, hi) = PlanScorer.Bootstrap(outcomes);
        Assert.Equal((lo, hi), PlanScorer.Bootstrap(outcomes));
        Assert.InRange(0.75, lo, hi);
        Assert.InRange(hi - lo, 0.05, 0.12);
    }
}
