using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Model;
using Doryn.Tensors;
using Doryn.Training;
using Xunit;

namespace Doryn.Tests;

/// <summary>
/// B-16's schema mask (<see cref="PlanGrammar"/>): which bytes may come next at each point of an ActionPlan, and the
/// fewest bytes that complete it from there. The expectations were computed by a Python mirror of the automaton
/// (2026-12-10) before this code first compiled; a random walk under tight budgets must always end in a complete plan
/// that the schema, the registry and the template grammar accept.
/// </summary>
[Trait(Bricks.Trait, Bricks.Model)]
public class PlanGrammarTests
{
    internal static readonly PlanSchema Schema = PlanSchema.AdHoc(ActionRegistry.Default());

    private const string A = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"";
    private const string B = A + "text.trim@1\",\"params\":{\"text\":\"x\"}},{\"id\":\"b\",\"action\":\"";
    private static readonly string Printable = new([.. Enumerable.Range(0x20, 0x5F).Select(b => (char)b)]);

    internal static PlanGrammar After(string prefix)
    {
        var g = new PlanGrammar(Schema);
        foreach (byte b in Encoding.ASCII.GetBytes(prefix)) g.Accept(b);
        return g;
    }

    private static string Allowed(string prefix)
    {
        var g = After(prefix);
        var allowed = new StringBuilder();
        for (int b = 0; b < 256; b++)
            if (g.CanAccept((byte)b)) allowed.Append((char)b);
        return allowed.ToString();
    }

    [Theory]
    [InlineData("", "{", 26)]
    [InlineData("{\"kind\":\"", "arw", 17)]
    [InlineData("{\"kind\":\"a", "c", 73)]
    [InlineData("{\"kind\":\"actions", "\"", 67)]
    [InlineData(A, "jmst", 36)]                                                          // scope-free actions only
    [InlineData(A + "text.", "clrstuw", 31)]
    [InlineData(A + "text.upper@1", "\"", 25)]
    [InlineData(A + "text.upper@1\",\"params\":{", "\"", 13)]
    [InlineData(A + "text.upper@1\",\"params\":{\"text\":", "\"", 6)]
    [InlineData(A + "json.merge@1\",\"params\":{\"a\":", "{", 13)]                    // no step to name yet
    [InlineData(B + "json.merge@1\",\"params\":{\"a\":", "\"{", 13)]
    [InlineData(B + "json.merge@1\",\"params\":{\"a\":\"", "{", 32)]                   // a non-string value as a string: a template
    [InlineData(B + "json.merge@1\",\"params\":{\"a\":\"{{", " ", 30)]
    [InlineData(B + "json.merge@1\",\"params\":{\"a\":\"{{ nodes.", "a", 23)]
    [InlineData(B + "json.merge@1\",\"params\":{\"a\":\"{{ nodes.a.output ", "}", 14)]
    [InlineData(B + "json.merge@1\",\"params\":{\"a\":\"{{ nodes.a.output }}", "\"", 12)]
    [InlineData(B + "text.upper@1\",\"params\":{\"text\":\"{{", " ", 23)]
    [InlineData(B + "text.trim@1\",\"params\":{\"text\":\"x\"}},{\"id\":\"c\",\"action\":\"json.get@1\",\"params\":{\"value\":\"{{ nodes.", "ab", 26)]
    [InlineData(A + "text.concat@1\",\"params\":{\"parts\":[]", ",}", 4)]
    [InlineData(A + "text.concat@1\",\"params\":{\"parts\":[],", "\"", 18)]
    [InlineData(A + "text.replace@1\",\"params\":{\"", "t", 32)]                       // declared order, required ones never skipped
    [InlineData(A + "text.replace@1\",\"params\":{\"text\":\"x\"", ",", 24)]
    [InlineData(A + "math.eval@1\",\"params\":{\"expr\":\"1\"", ",}", 4)]
    [InlineData(A + "json.stringify@1\",\"params\":{\"value\":1", ",.0123456789Ee}", 4)]
    [InlineData(A + "math.sum@1\",\"params\":{\"values\":[", "\"-0123456789[]fnt{", 5)] // no whitespace outside strings
    [InlineData(A + "text.upper@1\",\"params\":{\"text\":\"x\"}}", ",]", 2)]
    [InlineData(A + "text.upper@1\",\"params\":{\"text\":\"x\"}}]", "}", 1)]
    [InlineData("{\"kind\":\"reply\",\"text\":", "\"", 3)]
    [InlineData("{\"kind\":\"reply\",\"text\":\"hi\"", "}", 1)]
    [InlineData("{\"kind\":\"workflow\",\"workflow\":", "{", 3)]
    public void TheMaskForcesTheSchemasSpelling(string prefix, string allowed, int fewestToComplete)
    {
        Assert.Equal(allowed, Allowed(prefix));
        Assert.Equal(fewestToComplete, After(prefix).MinBytesToComplete());
    }

    [Fact]
    public void TheSchemaNamesExactlyTheScopeFreeActions()
    {
        var free = ActionRegistry.Default().All.Where(a => a.Scope == ActionScope.None).Select(a => $"{a.Name}@{a.Version}");
        Assert.Equal(free.OrderBy(r => r, StringComparer.Ordinal), Schema.References.OrderBy(r => r, StringComparer.Ordinal));
        Assert.Equal(15, Schema.References.Count);
        Assert.Throws<ArgumentException>(() => new PlanSchema([]));
    }

    [Fact]
    public void AStringOpensAReferenceOnlyWhenAStepCameBefore()
    {
        Assert.Equal(Printable.Replace("{", ""), Allowed(A + "text.upper@1\",\"params\":{\"text\":\"{"));
        Assert.Equal(Printable, Allowed(B + "text.upper@1\",\"params\":{\"text\":\"{"));
        Assert.Equal(Printable, Allowed(B + "text.upper@1\",\"params\":{\"text\":\"{{ nodes.a.output }}"));
    }

    [Fact]
    public void SixteenStepsIsTheMost()
    {
        var plan = new StringBuilder("{\"kind\":\"actions\",\"steps\":[");
        for (int i = 0; i < PlanSchema.MaxSteps; i++)
        {
            if (i > 0) plan.Append(',');
            plan.Append("{\"id\":\"").Append((char)('a' + i)).Append("\",\"action\":\"text.trim@1\",\"params\":{\"text\":\"x\"}}");
            Assert.Equal(i + 1 < PlanSchema.MaxSteps ? ",]" : "]", Allowed(plan.ToString()));
        }
    }

    [Fact]
    public void GoldShapedPlansFitABudgetOfTheirOwnLength()
    {
        string[] plans =
        [
            "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.trim@1\",\"params\":{\"text\":\"   warm socks for camping   \"}},"
                + "{\"id\":\"b\",\"action\":\"text.replace@1\",\"params\":{\"text\":\"{{ nodes.a.output }}\",\"find\":\"socks\",\"with\":\"ember\"}},"
                + "{\"id\":\"c\",\"action\":\"text.upper@1\",\"params\":{\"text\":\"{{ nodes.b.output }}\"}}]}",
            "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"json.get@1\",\"params\":{\"value\":{\"course\":{\"label\":\"tomas58\"},\"rank\":68},\"path\":\"course.label\"}}]}",
            "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"math.sum@1\",\"params\":{\"values\":[99,37]}},"
                + "{\"id\":\"b\",\"action\":\"math.eval@1\",\"params\":{\"expr\":\"total * 2\",\"variables\":{\"total\":\"{{ nodes.a.output.value }}\"}}}]}",
            "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"json.parse@1\",\"params\":{\"text\":\"{\\\"a\\\":1}\"}},"
                + "{\"id\":\"b\",\"action\":\"json.stringify@1\",\"params\":{\"value\":\"{{ nodes.a.output }}\",\"indent\":true}}]}",
            "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.concat@1\",\"params\":{\"parts\":[\"zephyr\",\"canyon\"],\"separator\":\";\"}}]}",
            "{\"kind\":\"reply\",\"text\":\"Which text should I convert to upper case? Please give it in quotes.\"}",
            "{\"kind\":\"reply\",\"text\":\"\"}",
        ];
        foreach (string plan in plans)
        {
            var bytes = Encoding.ASCII.GetBytes(plan);
            var g = new PlanGrammar(Schema);
            for (int i = 0; i < bytes.Length; i++)
            {
                int after = g.MinBytesToCompleteAfter(bytes[i]);
                Assert.True(after >= 0 && after <= bytes.Length - i - 1, $"byte {i} of {plan}: {after}");
                g.Accept(bytes[i]);
            }
            Assert.True(g.IsComplete, plan);
            Assert.False(g.CanAccept((byte)' '));
        }
    }

    [Fact]
    public void AForcedRunIsTheOnlyBytesInTurn()
    {
        var g = After(A + "text.u");
        Span<byte> run = stackalloc byte[64];
        int n = g.ForcedRun(1000, run);
        Assert.Equal("pper@1\",\"params\":{\"text\":\"", Encoding.ASCII.GetString(run[..n]));
        Assert.Equal(-1, After(A + "text.upper@1\",\"params\":{\"text\":\"").Only(1000));
        Assert.Equal(0, g.ForcedRun(1000, run[..0]));
        Assert.Equal(Encoding.ASCII.GetString(run[..4]), Encoding.ASCII.GetString(run[..n])[..4]);

        // A budget forces bytes too: with 26 left at the start, the only plan that fits is the empty reply.
        var start = new PlanGrammar(Schema);
        n = start.ForcedRun(26, run);
        Assert.Equal("{\"kind\":\"reply\",\"text\":\"\"}", Encoding.ASCII.GetString(run[..n]));
        Assert.Equal(26, Schema.MinPlanBytes);
    }

    [Fact]
    public void RandomWalksUnderTightBudgetsEndInValidPlans()
    {
        var rng = new SplitMix64(2026);
        int[] budgets = [26, 36, 52, 60, 75, 90, 120, 150, 220, 300, 500];
        var mask = new bool[256];
        var allowed = new List<int>();
        var kinds = new Dictionary<string, int>();
        for (int walk = 0; walk < 300; walk++)
        {
            int budget = budgets[rng.NextInt(budgets.Length)];
            var g = new PlanGrammar(Schema);
            var text = new StringBuilder();
            for (int produced = 0; produced < budget && !g.IsComplete; produced++)
            {
                g.FillMask(budget - produced, mask);
                allowed.Clear();
                for (int b = 0; b < 256; b++) if (mask[b]) allowed.Add(b);
                Assert.True(allowed.Count > 0, $"dead end after {text}");
                var structural = allowed.Where(b => b is '"' or '}' or ']' or ',' or ' ' or 'a').ToList();
                int pick = structural.Count > 0 && rng.NextInt(2) == 0
                    ? structural[rng.NextInt(structural.Count)]
                    : allowed[rng.NextInt(allowed.Count)];
                g.Accept((byte)pick);
                text.Append((char)pick);
            }
            Assert.True(g.IsComplete, $"{budget} bytes ran out: {text}");
            string kind = Check(text.ToString());
            kinds[kind] = kinds.GetValueOrDefault(kind) + 1;
        }
        Assert.True(kinds.GetValueOrDefault("actions") >= 30, string.Join(", ", kinds));
    }

    [Fact]
    public void AKeyRepeatedInsideAFreeValueIsNotRefused()
    {
        // The mask checks a free value (a workflow, an object parameter) as JsonGrammar does: syntax, not repeated keys.
        // The engine's parser refuses such a plan after decoding, so masked schema validity is measured, never assumed.
        foreach (string text in new[]
                 {
                     "{\"kind\":\"workflow\",\"workflow\":{\"\":0,\"\":0}}",
                     "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"json.stringify@1\",\"params\":{\"value\":{\"x\":1,\"x\":2}}}]}",
                 })
        {
            var g = new PlanGrammar(Schema);
            foreach (byte b in Encoding.ASCII.GetBytes(text))
            {
                Assert.True(g.CanAccept(b), $"refused at '{(char)b}' in {text}");
                g.Accept(b);
            }
            Assert.True(g.IsComplete);
            Assert.Equal(RepeatedKey, Check(text));
        }
    }

    private static readonly Regex Reference = new(@"^\{\{ nodes\.([a-p])\.output\S* \}\}", RegexOptions.CultureInvariant);

    /// <summary>Where a repeated key may be: inside a free value, never among the keys the mask spells itself.</summary>
    private static readonly Regex FreeValue = new(@" at \$\.(workflow|steps\[\d+\]\.params\.).*$", RegexOptions.CultureInvariant);

    private const string RepeatedKey = "repeated key in a free value";

    /// <summary>What the mask promises of a complete plan: it parses, unless a free value repeats a key; the schema
    /// accepts it; its steps are canonical; and every value fits its parameter's type or is a template naming an
    /// earlier step.</summary>
    private static string Check(string text)
    {
        JsonNode? json;
        try { json = JsonValues.Parse(text); }
        catch (System.Text.Json.JsonException e) when (e.Message.StartsWith("duplicate key", StringComparison.Ordinal))
        {
            Assert.True(FreeValue.IsMatch(e.Message), $"{text}: {e.Message}");
            return RepeatedKey;
        }
        var plan = ActionPlan.Parse(json, out var problems);
        Assert.True(plan is not null && problems.Count == 0, $"{text}: {string.Join("; ", problems)}");
        var o = (JsonObject)json!;
        string kind = o["kind"]!.GetValue<string>();
        if (kind != "actions") return kind;
        var registry = ActionRegistry.Default();
        var steps = o["steps"]!.AsArray();
        for (int i = 0; i < steps.Count; i++)
        {
            var step = (JsonObject)steps[i]!;
            Assert.Equal(["id", "action", "params"], step.Select(kv => kv.Key).ToArray());
            Assert.Equal(((char)('a' + i)).ToString(), step["id"]!.GetValue<string>());
            var action = registry.Find(step["action"]!.GetValue<string>());
            Assert.NotNull(action);
            Assert.Equal(ActionScope.None, action.Scope);
            var given = ((JsonObject)step["params"]!).ToList();
            var declared = action.Parameters.Select(p => p.Name).ToList();
            Assert.Equal(declared.Where(n => given.Any(g => g.Key == n)), given.Select(g => g.Key));
            foreach (var p in action.Parameters)
            {
                Assert.True(!p.Required || given.Any(g => g.Key == p.Name), $"{text}: {p.Name} missing");
                var value = given.FirstOrDefault(g => g.Key == p.Name).Value;
                if (value is null && given.All(g => g.Key != p.Name)) continue;
                bool isString = JsonValues.TypeOf(value) == "string";
                if (isString && p.Type is not (ParamType.String or ParamType.Any))
                {
                    var m = Reference.Match(value!.GetValue<string>());
                    Assert.True(m.Success && m.Length == value.GetValue<string>().Length, $"{text}: {p.Name} isn't one template");
                    Assert.True(m.Groups[1].Value[0] - 'a' < i, $"{text}: a template names a later step");
                }
                else Assert.True(ParamTypes.Matches(p.Type, value), $"{text}: {p.Name} isn't {p.Type}");
                if (isString && value!.GetValue<string>().StartsWith("{{", StringComparison.Ordinal))
                {
                    var m = Reference.Match(value.GetValue<string>());
                    Assert.True(m.Success && m.Groups[1].Value[0] - 'a' < i, $"{text}: {p.Name} opens a bad reference");
                }
            }
        }
        return kind;
    }
}

/// <summary>
/// The schema mask on T2's validation gold plans (B-16): every one is accepted with a budget of exactly its own length, and
/// the bytes the schema alone forces (one allowed byte, whatever the budget) are counted. The counts are a dated
/// measurement (2026-12-10, a Python mirror of the automaton): 120,701 of 187,505 bytes, 64.4%. A change to the data, the
/// registry or the automaton moves them; record the new figure with its date, never adjust it to pass.
/// </summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class SchemaMaskGoldTests(DatasetFixture f) : IClassFixture<DatasetFixture>
{
    [Fact]
    public void EveryValidationGoldPlanFitsTheSchemaAndTwoThirdsOfItsBytesAreForced()
    {
        long bytes = 0, forced = 0;
        foreach (var e in f.Data.Validation)
        {
            var text = Encoding.UTF8.GetBytes(e.Output);
            var g = new PlanGrammar(PlanGrammarTests.Schema);
            for (int i = 0; i < text.Length; i++)
            {
                int after = g.MinBytesToCompleteAfter(text[i]);
                Assert.True(after >= 0 && after <= text.Length - i - 1, $"{e.Id}: byte {i} of {e.Output}");
                if (g.Only(int.MaxValue) >= 0) forced++;
                g.Accept(text[i]);
            }
            Assert.True(g.IsComplete, e.Id);
            bytes += text.Length;
        }
        Assert.Equal(1220, f.Data.Validation.Count);
        Assert.Equal(187_505, bytes);
        Assert.Equal(120_701, forced);
    }
}
