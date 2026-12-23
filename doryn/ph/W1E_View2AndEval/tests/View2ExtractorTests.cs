using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Tensors;
using Xunit;

namespace Doryn.PostHorizon.W1E_View2AndEval;

/// <summary>Request view 2 on fixed requests: PATHWAY §12's fixtures, the choices PR_NOTES.md records, and the card's properties.</summary>
[Trait("Brick", "W1E_View2AndEval")]
public class View2ExtractorTests
{
    private static View2 V(string request) => View2Extractor.Of(request);

    private static string Kinds(View2 v) => string.Join(" ", v.Registers.Select(r => r.Kind));

    private static string Values(View2 v) => string.Join(" ", v.Registers.Select(r => JsonValues.ToCompact(r.Value)));

    // ---- PATHWAY's fixtures (gate 4's list) ----

    [Fact]
    public void AnOxfordCommaListIsOneListRegister()
    {
        var v = V("add up 3, 5, and 7 please");
        Assert.Equal("List", Kinds(v));
        Assert.Equal("[3,5,7]", Values(v));
        Assert.Equal("3, 5, and 7", v.Registers[0].Text);
        Assert.Equal("add up $0 please", v.Text);
        Assert.Equal(3, v.Registers[0].Members.Count);
    }

    [Fact]
    public void NegativeNumbersJoinAListAndARun()
    {
        Assert.Equal("[-3,4,5]", Values(V("sum -3, 4 and 5")));
        Assert.Equal("List", Kinds(V("sum -3, 4 and 5")));
        foreach (string run in new[] { "-3 + 4", "3 * -2", "3 - 5" })
        {
            var v = V($"evaluate {run} now");
            Assert.Equal("Run", Kinds(v));
            Assert.Equal(run, v.Registers[0].Text);
            Assert.Equal(JsonValues.ToCompact(JsonValue.Create(run)), JsonValues.ToCompact(v.Registers[0].Value));
            Assert.Equal(RegisterType.String, v.Registers[0].Type);
        }
    }

    [Theory]
    [InlineData("due on 2026-12-20 please")]
    [InlineData("pages 3-5 only")]
    [InlineData("a 3-way split of x-3")]
    [InlineData("covid-19 notes")]
    public void HyphensStayTextAsInView1(string request)
    {
        var v = V(request);
        Assert.Empty(v.Registers);
        Assert.Equal(RequestView.Of(request, 1).Text, v.Text);
    }

    [Fact]
    public void ExtraSpacesAreNoSeparatorAndSplitOnSpacesIsOne()
    {
        Assert.Empty(V("remove the extra spaces from my note").Registers);
        var v = V("split my note on spaces");
        Assert.Equal("Separator", Kinds(v));
        Assert.Equal("\" \"", Values(v));
        Assert.Equal("spaces", v.Registers[0].Text);
        Assert.Equal("split my note on $0", v.Text);
    }

    [Fact]
    public void RepeatedValuesKeepEveryOccurrence()
    {
        var list = V("sum 3, 3 and 5");
        Assert.Equal("List", Kinds(list));
        Assert.Equal("[3,3,5]", Values(list));
        Assert.Single(list.Registers);
        var desc = V("sum 5, 3 and 3");
        Assert.Equal("[5,3,3]", Values(desc));
        var scalars = V("put \"a\" in caps, then put \"a\" in lower case");
        Assert.Equal("Quoted Quoted", Kinds(scalars));
        Assert.Equal("$0 ... $1", string.Join(" ... ", scalars.Registers.Select(r => "$" + r.Index)));
        var k = V("add up 3, 5 and 7, then multiply the total by 5");
        Assert.Equal("List Number", Kinds(k));
        Assert.Equal("[3,5,7] 5", Values(k));
    }

    // ---- R5 ----

    [Theory]
    [InlineData("split it on commas", ",")]
    [InlineData("join them with semicolons", ";")]
    [InlineData("split it at dashes", "-")]
    [InlineData("join them using slashes", "/")]
    [InlineData("join them with pipes.", "|")]
    [InlineData("split it on colons, then upper", ":")]
    [InlineData("join with underscores", "_")]
    [InlineData("split it ON Commas", ",")]
    public void ASeparatorNameAfterALeadIsOneRegisterHoldingItsSymbol(string request, string symbol)
    {
        var v = V(request);
        Assert.Equal("Separator", Kinds(v));
        Assert.Equal(symbol, v.Registers[0].Value.GetValue<string>());
        Assert.Equal(request, v.Restore());
    }

    [Theory]
    [InlineData("split it upon commas")]
    [InlineData("split it on  commas")]
    [InlineData("split it oncommas")]
    [InlineData("split it on commasx")]
    [InlineData("split it by commas")]
    [InlineData("commas are fine")]
    [InlineData("split it on comma")]
    public void ANameWithoutItsLeadOrBoundaryStaysText(string request) => Assert.Empty(V(request).Registers);

    [Fact]
    public void AQuotedSymbolStaysRule2s()
    {
        var v = V("split it on \",\" now");
        Assert.Equal("Quoted", Kinds(v));
        Assert.Equal("\",\"", Values(v));
    }

    [Fact]
    public void TwoSeparatorsAreTwoRegistersNotAList()
    {
        var v = V("split x on commas, then join with dashes");
        Assert.Equal("Separator Separator", Kinds(v));
        Assert.Equal("\",\" \"-\"", Values(v));
    }

    // ---- R6's boundary and the choices around it ----

    [Theory]
    [InlineData("work out (3 + 4) * 2 now", "(3 + 4) * 2")]
    [InlineData("work out ((3 + 4) now", "(3 + 4)")]
    [InlineData("work out 3 + 4) now", "3 + 4")]
    [InlineData("work out 2 ^ 10 % 7, then stop", "2 ^ 10 % 7")]
    [InlineData("work out 1.5 / 0.25.", "1.5 / 0.25")]
    [InlineData("work out (-3 + 4) * -2", "(-3 + 4) * -2")]
    [InlineData("work out 3 + 4", "3 + 4")]
    [InlineData("3 + 4 is it", "3 + 4")]
    [InlineData("work out (3 + 4) now", "(3 + 4)")]
    [InlineData("work out 2 * (3 + 4), then stop", "2 * (3 + 4)")]
    public void ARunIsNumbersAndBracketsJoinedBySpacedOperators(string request, string run)
    {
        var v = V(request);
        Assert.Equal("Run", Kinds(v));
        Assert.Equal(run, v.Registers[0].Text);
        Assert.Equal(request, v.Restore());
    }

    [Theory]
    [InlineData("work out 3 +4 now")]
    [InlineData("work out 3+ 4 now")]
    [InlineData("work out 3  + 4 now")]
    [InlineData("work out a3 + 4 now")]
    [InlineData("work out 3 + 4x now")]
    [InlineData("work out 3 + 4.5.6 now")]
    [InlineData("work out 3 - -")]
    public void WithoutOneSpaceEachSideOrABoundaryThereIsNoRun(string request)
    {
        var v = V(request);
        Assert.DoesNotContain(v.Registers, r => r.Kind == V2Kind.Run);
        Assert.Equal(request, v.Restore());
    }

    [Fact]
    public void AnUnclosedBracketLeavesTheRunWithoutIt()
    {
        var v = V("work out (3 + 4 now");
        Assert.Equal("Run", Kinds(v));
        Assert.Equal("3 + 4", v.Registers[0].Text);
    }

    [Fact]
    public void ARunBesideANumberDoesNotMergeWithIt()
    {
        var v = V("work out 1.5 * 2, 3 and 4");
        Assert.Equal("Run List", Kinds(v));
        Assert.Equal("[3,4]", JsonValues.ToCompact(v.Registers[1].Value));
    }

    [Fact]
    public void RunsAreStringRegistersSoAdjacentRunsFormAList()
    {
        var v = V("work out 3 + 4, 5 * 6 and 7 - 1");
        Assert.Equal("List", Kinds(v));
        Assert.Equal("[\"3 + 4\",\"5 * 6\",\"7 - 1\"]", Values(v));
    }

    // ---- R7's other edges ----

    [Fact]
    public void OnlyTheThreeGapsJoinAList()
    {
        Assert.Equal("Number List", Kinds(V("sum 3,5 and 7")));
        Assert.Equal("Number Number", Kinds(V("sum 3 , 5")));
        Assert.Equal("Number Number", Kinds(V("sum 3 or 5")));
        Assert.Equal("Number Number", Kinds(V("sum 3,  5")));
        Assert.Equal("Number Number", Kinds(V("sum 3 and  5")));
        Assert.Equal("List", Kinds(V("join \"a\", \"b\", and \"c\"")));
        Assert.Equal("[\"a\",\"b\",\"c\"]", Values(V("join \"a\", \"b\", and \"c\"")));
    }

    [Fact]
    public void ListsNeverMixTypesOrTakePathsOrJson()
    {
        Assert.Equal("Quoted Number Quoted", Kinds(V("join \"a\", 3 and \"b\"")));
        Assert.Equal("Path Path", Kinds(V("read user.name and user.age")));
        Assert.Equal("Json Json", Kinds(V("merge {\"a\":1} and {\"b\":2}")));
        Assert.Equal("Json Json", Kinds(V("concat [1] and [2]")));
        Assert.Equal(RegisterType.Array, V("concat [1] and [2]").Registers[0].Type);
        Assert.True(V("concat [1] and [2]").Registers[0].IsJson);
        Assert.False(V("sum 1 and 2").Registers[0].IsJson);
        Assert.True(V("sum 1 and 2").Registers[0].IsList);
    }

    [Fact]
    public void TheCapAppliesAfterTheMerge()
    {
        string twenty = string.Join(", ", Enumerable.Range(1, 19)) + " and 20";
        var list = V("sum " + twenty);
        Assert.Equal("List", Kinds(list));
        Assert.Equal(20, list.Registers[0].Members.Count);
        string many = string.Join(" x ", Enumerable.Range(0, 18).Select(i => $"\"w{i}\""));
        var capped = V(many);
        Assert.Equal(View2Extractor.MaxRegisters, capped.Registers.Count);
        Assert.Equal(many, capped.Restore());
        Assert.EndsWith("$15 x \"w16\" x \"w17\"", capped.Text, StringComparison.Ordinal);
        string merged = string.Join(" x ", Enumerable.Range(0, 15).Select(i => $"\"w{i}\"")) + " x 1, 2 and 3 x \"z\"";
        var after = V(merged);
        Assert.Equal(View2Extractor.MaxRegisters, after.Registers.Count);
        Assert.Equal(V2Kind.List, after.Registers[15].Kind);
        Assert.EndsWith("x \"z\"", after.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnclosedQuoteEndsTheScanAsInView1()
    {
        var v = V("sum 3 and 4 then \"oops 5, 6 and 7");
        Assert.Equal("List", Kinds(v));
        Assert.Equal("[3,4]", Values(v));
        Assert.Equal("sum 3 and 4 then \"oops 5, 6 and 7", v.Restore());
    }

    [Fact]
    public void WithoutR5R6OrR7View2IsView1()
    {
        foreach (string request in new[]
        {
            "uppercase \"Hello\" then 3", "parse {\"a\": [1, 2]} and read a.b", "cron 0 9 * * 1 after 2026-01-01",
            "$5 costs \"$$\" or 4.50", "count words in \"a b\", please", "json.get user.name, 7.25 and -0.5 apart",
        })
        {
            var v2 = V(request);
            if (v2.Registers.Any(r => r.Kind is V2Kind.Separator or V2Kind.Run or V2Kind.List)) continue;
            Assert.True(Reports.SameAsView1(RequestView.Of(request, 1), v2), request);
        }
    }

    // ---- the card's properties ----

    [Fact]
    public void RestoringEveryRegisterReproducesTheRequestByteForByte()
    {
        string[] pieces = ["3", "-3", "3 + 4", "(1 - 2) * 3", "\"a b \"", "\"$1\"", "$", "$$", "$0", "{\"k\": [1, 2]}", "[1, 2]", "a.b.c",
            "on commas", "with spaces", "using pipes", ", ", " and ", ", and ", "2026-12-20", "3-5", "x", "é", "don't", "not", "never",
            "1.50", "007", "-0", "5.", "(", ")", "\"", "{", "}"];
        var rng = new SplitMix64(20261223);
        int checkedCount = 0;
        for (int t = 0; t < 4000; t++)
        {
            var sb = new StringBuilder();
            int n = 1 + rng.NextInt(9);
            for (int k = 0; k < n; k++) sb.Append(pieces[rng.NextInt(pieces.Length)]).Append(rng.NextInt(3) == 0 ? "" : " ");
            string request = sb.ToString();
            if (View2Extractor.TryOf(request).View is not { } v) continue;
            Assert.Equal(request, v.Restore());
            Assert.Equal(v.Registers.Count, v.Text.Replace("$$", "", StringComparison.Ordinal).Count(c => c == '$'));
            Assert.Equal(Enumerable.Range(0, v.Registers.Count), v.Registers.Select(r => r.Index));
            Assert.True(v.Registers.Zip(v.Registers.Skip(1)).All(p => p.First.End <= p.Second.Start));
            checkedCount++;
        }
        Assert.True(checkedCount > 3000);
    }

    [Fact]
    public void RestoreRefusesADroppedOrMisnamedRegister()
    {
        var v = V("sum 3, 5 and 7 then add 2");
        Assert.Throws<InvalidDataException>(() => View2Extractor.Restore(v.Text, v.Registers.Take(1).ToList()));
        Assert.Throws<InvalidDataException>(() => View2Extractor.Restore(v.Text.Replace("$1", "", StringComparison.Ordinal), v.Registers));
        Assert.Throws<InvalidDataException>(() => View2Extractor.Restore(v.Text.Replace("$1", "$7", StringComparison.Ordinal), v.Registers));
        Assert.Throws<InvalidDataException>(() => View2Extractor.Restore(v.Text + " $", v.Registers));
    }

    private static readonly string[] Negations = ["don't", "not", "never", "don\u2019t"];

    /// <summary>A negation word, as a whitespace-separated word with trailing punctuation stripped, outside quotes and JSON.</summary>
    private static IEnumerable<(int Start, int Length)> NegationWords(string request, View2 v)
    {
        int i = 0;
        while (i < request.Length)
        {
            if (request[i] == ' ') { i++; continue; }
            int start = i;
            while (i < request.Length && request[i] != ' ') i++;
            int end = i;
            while (end > start && ",.;:?!".Contains(request[end - 1])) end--;
            string word = request[start..end].ToLowerInvariant();
            if (Negations.Contains(word) && !v.Registers.Any(r => r.Kind is V2Kind.Quoted or V2Kind.Json && r.Start <= start && end <= r.End)
                && !v.Registers.SelectMany(r => r.Members).Any(m => m.Kind == V2Kind.Quoted && m.Start <= start && end <= m.End))
                yield return (start, end - start);
        }
    }

    [Fact]
    public void NegationWordsAreNeverAbsorbedIntoARegister()
    {
        string[] fixtures =
        [
            "sum 3, not 5 and 7", "sum 3 and not 5", "join \"a\" and never \"b\"", "work out 3 + 4 not 5 * 6",
            "split it on not commas", "split it on commas, not dashes", "don't sum 3, 4 and 5", "sum 3, 4 and don't 5",
            "never join with spaces", "work out 3 - not 4", "sum 3, 4, and not 5", "join \"a\", \"b\" and never \"c\"",
        ];
        foreach (string request in fixtures)
        {
            var v = V(request);
            var words = NegationWords(request, v).ToList();
            Assert.NotEmpty(words);
            foreach (var (start, length) in words)
                Assert.DoesNotContain(v.Registers, r => r.Start < start + length && start < r.End);
        }
        Assert.Equal("Number List", Kinds(V("sum 3, not 5 and 7")));
        Assert.Equal("Quoted Quoted", Kinds(V("join \"a\" and never \"b\"")));
    }

    [Fact]
    public void NegationWordsInsertedAnywhereStayText()
    {
        string[] bases =
        [
            "sum 3, 5, and 7 then multiply by 2", "join \"a\", \"b\" and \"c\" with dashes", "work out (3 + 4) * -2 and 5 - 1",
            "split \"x y\" on spaces, then join using pipes", "add up 1, 2, 3, 4 and 5", "evaluate 2 ^ 3 % 5, then prefix \"r\"",
        ];
        var rng = new SplitMix64(7);
        foreach (string b in bases)
        {
            var spaces = Enumerable.Range(0, b.Length).Where(i => b[i] == ' ' && !InQuotes(b, i)).ToList();
            for (int t = 0; t < 60; t++)
            {
                int at = spaces[rng.NextInt(spaces.Count)];
                string word = Negations[rng.NextInt(Negations.Length)];
                string request = b[..at] + " " + word + b[at..];
                var v = V(request);
                Assert.Equal(request, v.Restore());
                foreach (var (start, length) in NegationWords(request, v))
                    Assert.DoesNotContain(v.Registers, r => r.Start < start + length && start < r.End);
            }
        }
    }

    private static bool InQuotes(string s, int i) => s[..i].Count(c => c == '"') % 2 == 1;

    [Fact]
    public void ARequestOver200BytesIsRefusedNotTruncated()
    {
        string at200 = "sum 3 and 4 " + new string('a', 200 - 12);
        Assert.Equal(200, Encoding.UTF8.GetByteCount(at200));
        Assert.Equal(at200, V(at200).Restore());
        string at201 = at200 + "b";
        Assert.Throws<View2RefusedException>(() => V(at201));
        var (view, refusal) = View2Extractor.TryOf(at201);
        Assert.Null(view);
        Assert.Contains("201", refusal, StringComparison.Ordinal);
        string wide = new('\u00e9', 100);
        Assert.Equal(200, Encoding.UTF8.GetByteCount(wide));
        Assert.NotNull(View2Extractor.TryOf(wide).View);
        Assert.Throws<View2RefusedException>(() => V(wide + "\u00e9"));
        Assert.Throws<View2RefusedException>(() => V(new string('\u20ac', 67)));
        Assert.NotNull(View2Extractor.TryOf(new string('\u20ac', 66)).View);
    }

    [Fact]
    public void ValidThenTrapThenValidGivesTheSameResult()
    {
        string[] valid = ["sum 3, 5, and 7 then multiply by 2", "split \"a,b\" on commas, then join with dashes", "work out (3 + 4) * -2"];
        string[] traps =
        [
            new string('x', 201), "sum 1, 2, 3 then \"unclosed 4, 5 and 6", string.Join(" x ", Enumerable.Range(0, 40).Select(i => $"\"w{i}\"")),
            "{\"a\": [1, 2", "work out ((((3 + 4", "join with", "sum 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18",
        ];
        foreach (string request in valid)
        {
            string first = V(request).Describe();
            foreach (string trap in traps)
            {
                _ = View2Extractor.TryOf(trap);
                Assert.Equal(first, V(request).Describe());
            }
        }
    }

    [Fact]
    public void TheListOfAViewIsAFreshArrayEachCall()
    {
        var a = V("sum 3, 5 and 7");
        ((JsonArray)a.Registers[0].Value).Add(9);
        Assert.Equal("[3,5,7]", Values(V("sum 3, 5 and 7")));
    }
}
