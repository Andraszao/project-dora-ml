using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Routing;
using Doryn.Automation.Workflows;
using Xunit;

namespace Doryn.Tests;

/// <summary>The pieces under the workflow engine: the schema subset, exact arithmetic, cron, JSON values, templates.</summary>
[Trait(Bricks.Trait, Bricks.Automation)]
public class AutomationFoundationTests
{
    [Theory]
    [InlineData("""{"a":1,"a":2}""", "duplicate key \"a\" in the object at $")]
    [InlineData("""{"a":1,"\u0061":2}""", "duplicate key \"a\" in the object at $")]
    [InlineData("""{"x":[{"k":1},{"k":2,"k":3}]}""", "duplicate key \"k\" in the object at $.x[1]")]
    [InlineData("""{"s":["ok","\ud800"]}""", "at $.s[1] is not valid Unicode")]
    [InlineData("""{"\udc00":1}""", "at $ is not valid Unicode")]
    public void TheParserRefusesWhatSystemTextJsonWouldOnlyFailOnLater(string text, string expected)
    {
        var e = Assert.Throws<System.Text.Json.JsonException>(() => JsonValues.Parse(text));
        Assert.Contains(expected, e.Message);
    }

    [Fact]
    public void TheParserKeepsValidJsonAndRefusesOnlyWithAJsonException()
    {
        const string nested = """{"a":{"k":1},"b":{"k":"\u00e9"},"c":[{"k":2},{"k":3}]}""";
        Assert.Equal("""{"a":{"k":1},"b":{"k":"é"},"c":[{"k":2},{"k":3}]}""", JsonValues.ToCompact(JsonValues.Parse(nested)));
        Assert.Null(JsonValues.Parse("null"));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => JsonValues.Parse("[[[1]]]", maxDepth: 2));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => JsonValues.Parse("{} x"));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => JsonValues.Parse("{\"a\":\"x\ud800y\"}"));
        byte[] badName = [.. System.Text.Encoding.UTF8.GetBytes("{\"a"), 0xFF, .. System.Text.Encoding.UTF8.GetBytes("\":1}")];
        Assert.Contains("at $ is not valid Unicode", Assert.ThrowsAny<System.Text.Json.JsonException>(() => JsonValues.Parse(badName)).Message);
        byte[] badValue = [.. System.Text.Encoding.UTF8.GetBytes("{\"a\":\"x"), 0xFF, .. System.Text.Encoding.UTF8.GetBytes("\"}")];
        Assert.Contains("at $.a is not valid Unicode", Assert.ThrowsAny<System.Text.Json.JsonException>(() => JsonValues.Parse(badValue)).Message);
        Assert.Contains("duplicate key", Assert.ThrowsAny<System.Text.Json.JsonException>(
            () => JsonValues.Parse(System.Text.Encoding.UTF8.GetBytes("""{"a":1,"a":1}"""))).Message);
        Assert.Equal(["actions", "reply"], JsonValues.TopLevelStrings("""{"kind":"actions","x":{"kind":"no"},"kind":"reply","kind":2}""", "kind"));
        Assert.Empty(JsonValues.TopLevelStrings("""[{"kind":"actions"}]""", "kind"));
        Assert.Empty(JsonValues.TopLevelStrings("""{"kind":"actions",""", "kind"));
    }

    // ---- MiniJsonSchema ------------------------------------------------------------------------------------------------

    [Fact]
    public void ShippedSchemasLoadAndUseOnlyImplementedKeywords()
    {
        Assert.NotNull(MiniJsonSchema.Workflow);
        Assert.NotNull(MiniJsonSchema.ActionPlan);
    }

    [Theory]
    [InlineData("""{"type":"string","format":"email"}""", "format")]
    [InlineData("""{"anyOf":[{"type":"string"}]}""", "anyOf")]
    [InlineData("""{"properties":{"a":{"uniqueItems":true}}}""", "uniqueItems")]
    [InlineData("""{"$ref":"https://example.com/x.json"}""", "only local")]
    public void UnimplementedKeywordsAreRefusedAtLoad(string schema, string expected)
    {
        var e = Assert.Throws<SchemaException>(() => MiniJsonSchema.Parse(schema));
        Assert.Contains(expected, e.Message);
    }

    [Fact]
    public void SchemaChecksEachKeywordAndNamesTheLocation()
    {
        var schema = MiniJsonSchema.Parse("""
            {"type":"object","required":["n","s"],"additionalProperties":false,
             "properties":{"n":{"type":"integer","minimum":1,"maximum":5},"s":{"type":"string","pattern":"^[a-z]+$","maxLength":4},
                           "e":{"enum":["x","y"]},"c":{"const":3},"a":{"type":"array","maxItems":1,"items":{"type":"boolean"}}}}
            """);
        Assert.Empty(schema.Validate(JsonNode.Parse("""{"n":2,"s":"ab","e":"x","c":3.0,"a":[true]}""")));
        var errors = schema.Validate(JsonNode.Parse("""{"n":2.5,"s":"ABCDE","e":"z","c":4,"a":[1,true],"zz":1}"""));
        Assert.Contains(errors, e => e.StartsWith("$.n:") && e.Contains("integer"));
        Assert.Contains(errors, e => e.StartsWith("$.s:") && e.Contains("doesn't match"));
        Assert.Contains(errors, e => e.StartsWith("$.s:") && e.Contains("longer than 4"));
        Assert.Contains(errors, e => e.StartsWith("$.e:"));
        Assert.Contains(errors, e => e.StartsWith("$.c:"));
        Assert.Contains(errors, e => e.StartsWith("$.a:") && e.Contains("more than 1"));
        Assert.Contains(errors, e => e.StartsWith("$.a[0]:"));
        Assert.Contains(errors, e => e.StartsWith("$.zz:"));
        Assert.Contains(schema.Validate(JsonNode.Parse("""{"n":9}""")), e => e.Contains("missing required property 's'"));
        Assert.Contains(schema.Validate(JsonNode.Parse("""{"n":0,"s":"a"}""")), e => e.Contains("below the minimum"));
    }

    [Fact]
    public void OneOfNeedsExactlyOneBranch()
    {
        var schema = MiniJsonSchema.Parse("""{"oneOf":[{"type":"number"},{"type":"integer"},{"type":"string"}]}""");
        Assert.Empty(schema.Validate(JsonNode.Parse("1.5")));
        Assert.Empty(schema.Validate(JsonNode.Parse("\"s\"")));
        Assert.Contains("exactly one", Assert.Single(schema.Validate(JsonNode.Parse("2"))));
        Assert.Contains("none of the 3", Assert.Single(schema.Validate(JsonNode.Parse("true"))));
    }

    [Fact]
    public void ActionPlanSchemaAcceptsTheThreeKinds()
    {
        var s = MiniJsonSchema.ActionPlan;
        Assert.Empty(s.Validate(JsonNode.Parse("""{"kind":"reply","text":"hi"}""")));
        Assert.Empty(s.Validate(JsonNode.Parse("""{"kind":"actions","steps":[{"action":"math.eval","params":{"expr":"1+1"}}]}""")));
        Assert.Empty(s.Validate(JsonNode.Parse("""{"kind":"workflow","workflow":{}}""")));
        Assert.NotEmpty(s.Validate(JsonNode.Parse("""{"kind":"actions","steps":[]}""")));
        Assert.NotEmpty(s.Validate(JsonNode.Parse("""{"kind":"exec","code":"rm -rf /"}""")));
        Assert.NotEmpty(s.Validate(JsonNode.Parse("""{"kind":"actions","steps":[{"action":"shell.run"}]}""")));
    }

    // ---- ExactMath ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("1 + 2 * 3", "7")]
    [InlineData("(1 + 2) * 3", "9")]
    [InlineData("2 ^ 3 ^ 2", "512")]
    [InlineData("-2 ^ 2", "-4")]
    [InlineData("0.1 + 0.2", "0.3")]
    [InlineData("10 / 4", "2.5")]
    [InlineData("7 % 3", "1")]
    [InlineData("1e3 + 1", "1001")]
    [InlineData("round(2.5)", "3")]
    [InlineData("round(-2.5)", "-3")]
    [InlineData("round(1.005, 2)", "1.01")]
    [InlineData("floor(-1.5) + ceil(1.2) + abs(-4)", "4")]
    [InlineData("max(3, 9, 4) - min(2, 8)", "7")]
    [InlineData("2 ^ -2", "0.25")]
    [InlineData("100 * 1.2", "120")]
    [InlineData("10 - 2 + 3", "11")]
    [InlineData("2 * 3 % 4", "2")]
    public void ExactMathEvaluatesWithDecimalPrecedence(string expr, string expected) =>
        Assert.Equal(expected, ExactMath.Format(ExactMath.Evaluate(expr)));

    [Theory]
    [InlineData("1 / 0", "division by zero")]
    [InlineData("1 +", "end of expression")]
    [InlineData("(1 + 2", "missing ')'")]
    [InlineData("2 ^ 0.5", "integers")]
    [InlineData("sqrt(4)", "unknown")]
    [InlineData("x + 1", "unknown name 'x'")]
    [InlineData("1 2", "unexpected")]
    [InlineData("99999999999999999999 ^ 3", "too large")]
    public void ExactMathRefusesWhatItCannotDoExactly(string expr, string expected)
    {
        var e = Assert.Throws<MathException>(() => ExactMath.Evaluate(expr));
        Assert.Contains(expected, e.Message);
    }

    [Fact]
    public void ExactMathLimitsNestingAndLength()
    {
        Assert.Throws<MathException>(() => ExactMath.Evaluate(new string('(', 100) + "1" + new string(')', 100)));
        Assert.Throws<MathException>(() => ExactMath.Evaluate(string.Join("+", Enumerable.Repeat("1", 600))));
        Assert.Equal(7m, ExactMath.Evaluate("a * b + 1", new Dictionary<string, decimal> { ["a"] = 2, ["b"] = 3 }));
    }

    // ---- Cron --------------------------------------------------------------------------------------------------------------

    private static DateTimeOffset Utc(int y, int mo, int d, int h = 0, int mi = 0) => new(y, mo, d, h, mi, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("30 9 * * 1-5", "2026-01-02T10:00", "2026-01-05T09:30")] // Friday after 09:30 → Monday
    [InlineData("*/15 * * * *", "2026-01-01T00:07", "2026-01-01T00:15")]
    [InlineData("0 0 1 * *", "2026-01-31T12:00", "2026-02-01T00:00")]
    [InlineData("0 12 * * 7", "2026-01-01T00:00", "2026-01-04T12:00")] // 7 = Sunday
    [InlineData("0 12 * * 0", "2026-01-01T00:00", "2026-01-04T12:00")]
    [InlineData("0 0 13 * 5", "2026-02-01T00:00", "2026-02-06T00:00")] // Vixie: the 13th OR a Friday
    [InlineData("0 0 29 2 *", "2026-01-01T00:00", "2028-02-29T00:00")]
    [InlineData("59 23 31 12 *", "2026-12-31T23:59", "2027-12-31T23:59")]
    [InlineData("5/20 * * * *", "2026-01-01T00:06", "2026-01-01T00:25")]
    [InlineData("0 9,17 * * *", "2026-01-01T09:00", "2026-01-01T17:00")]
    public void CronNextIsTheFirstMatchingMinuteAfter(string cron, string after, string expected)
    {
        var next = Cron.Parse(cron).Next(DateTimeOffset.Parse(after + "Z"));
        Assert.Equal(DateTimeOffset.Parse(expected + "Z"), next);
    }

    [Fact]
    public void CronDayFieldsFollowVixie()
    {
        // "*/2" starts with '*', so Vixie ANDs the day fields: an odd day that is a Monday. Not Jan 7 (odd OR Monday),
        // not Jan 12 (Monday alone).
        Assert.Equal(Utc(2026, 1, 19), Cron.Parse("0 0 */2 * 1").Next(Utc(2026, 1, 6)));
        Assert.Equal(Utc(2026, 1, 7), Cron.Parse("0 0 1-31/2 * 1").Next(Utc(2026, 1, 6)));
    }

    [Theory]
    [InlineData("* * * *", "5 fields")]
    [InlineData("61 * * * *", "minute")]
    [InlineData("* 24 * * *", "hour")]
    [InlineData("* * 0 * *", "day-of-month")]
    [InlineData("* * * 13 *", "month")]
    [InlineData("* * * * 8", "day-of-week")]
    [InlineData("*/0 * * * *", "step")]
    [InlineData("5-1 * * * *", "empty range")]
    [InlineData("+5 * * * *", "minute")]
    [InlineData("0 0 30 2 *", "never fires")]
    public void CronRefusesMalformedSchedules(string cron, string expected)
    {
        Assert.False(Cron.TryParse(cron, out _, out var error));
        Assert.Contains(expected, error);
    }

    // ---- JSON values and templates ---------------------------------------------------------------------------------------

    [Fact]
    public void DeepEqualsComparesNumbersByValueAndIgnoresMemberOrder()
    {
        Assert.True(JsonValues.DeepEquals(JsonNode.Parse("""{"a":1,"b":[1.0,"x"]}"""), JsonNode.Parse("""{"b":[1,"x"],"a":1.00}""")));
        Assert.False(JsonValues.DeepEquals(JsonNode.Parse("[1,2]"), JsonNode.Parse("[2,1]")));
        Assert.False(JsonValues.DeepEquals(JsonNode.Parse("1"), JsonNode.Parse("\"1\"")));
        Assert.False(JsonValues.DeepEquals(JsonNode.Parse("""{"a":null}"""), JsonNode.Parse("{}")));
        Assert.Equal("2.5", JsonValues.ToCompact(JsonValues.Number(2.500m)));
        Assert.Equal("4", JsonValues.ToCompact(JsonValues.Number(4.0m)));
    }

    [Fact]
    public void WholeTemplatesKeepTheirTypeAndInnerTemplatesInterpolate()
    {
        var scope = new TemplateScope(new JsonObject { ["n"] = 3, ["name"] = "Ada" },
                                      new Dictionary<string, JsonNode?> { ["a"] = JsonNode.Parse("""{"list":[{"v":true}],"o":{"k":1}}""") });
        Assert.Equal("3", JsonValues.ToCompact(Templates.Resolve("{{ inputs.n }}", scope)));
        Assert.Equal("\"n=3 for Ada\"", JsonValues.ToCompact(Templates.Resolve("n={{inputs.n}} for {{ inputs.name }}", scope)));
        Assert.Equal("true", JsonValues.ToCompact(Templates.Resolve("{{ nodes.a.output.list[0].v }}", scope)));
        Assert.Equal("o={\"k\":1}", Templates.Resolve("o={{ nodes.a.output.o }}", scope)!.GetValue<string>());
        var nested = Templates.Resolve(JsonNode.Parse("""{"x":["{{ inputs.n }}", 5, null]}"""), scope);
        Assert.Equal("""{"x":[3,5,null]}""", JsonValues.ToCompact(nested));
        Assert.Throws<ActionException>(() => Templates.Resolve("{{ nodes.a.output.missing }}", scope));
        Assert.Throws<ActionException>(() => Templates.Resolve("{{ nodes.b.output }}", scope));
    }

    [Theory]
    [InlineData("{{ inputs.a + 1 }}")]
    [InlineData("{{ upper(inputs.a) }}")]
    [InlineData("{{ env.HOME }}")]
    [InlineData("{{ nodes.a.outputs }}")]
    [InlineData("{{ nodes.a.output..x }}")]
    [InlineData("{{ nodes.a.output[x] }}")]
    [InlineData("{{ inputs.a")]
    [InlineData("a }} b")]
    [InlineData("{{ nodes.a.output[0]b }}")]
    public void TemplatesHaveNoFunctionsOperatorsOrStrayBraces(string text) =>
        Assert.Throws<TemplateException>(() => Templates.Split(text));
}
