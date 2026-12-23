using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Automation.Routing;
using Doryn.Automation.Workflows;
using Doryn.Model;
using Doryn.Tensors;
using Xunit;

namespace Doryn.Tests;

/// <summary>
/// Request view 2 (PATHWAY §12, 2026-12-21, Tier 2; SPEC §6.1a): PATHWAY's extractor fixtures, the choices W1E recorded
/// where PATHWAY is silent, the 200-byte rule, a list register's typing in the chain's checks, and a view-2 plan from
/// Tier 2 to a Tier 3 draft. Ported from the post-horizon brick W1E's extractor tests onto the engine's API.
/// </summary>
[Trait(Bricks.Trait, Bricks.Automation)]
public class View2Tests
{
    private static RequestView V(string request) => RequestView.Of(request, 2);

    /// <summary>W1E's kind names: view 1's rules told apart by type, and view 2's three by kind.</summary>
    internal static string KindOf(Register r) => r.Kind switch
    {
        RegisterKind.ViewOne => r.Type switch
        {
            RegisterType.Object or RegisterType.Array => "Json",
            RegisterType.String => "Quoted",
            RegisterType.Number => "Number",
            _ => "Path",
        },
        var k => k.ToString(),
    };

    private static string Kinds(RequestView v) => string.Join(" ", v.Registers.Select(KindOf));

    private static string Values(RequestView v) => string.Join(" ", v.Registers.Select(r => JsonValues.ToCompact(r.Value)));

    /// <summary>
    /// The request again, from a view's text and registers: <c>$$</c> is <c>$</c>, and the k-th <c>$N</c> is the k-th
    /// register by position, whose index must be N. Anything else throws: nothing is dropped silently.
    /// </summary>
    internal static string Restore(string text, IReadOnlyList<Register> registers)
    {
        var ordered = registers.OrderBy(r => r.Start).ToList();
        var sb = new StringBuilder(text.Length);
        int next = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '$') { sb.Append(text[i]); continue; }
            if (i + 1 < text.Length && text[i + 1] == '$') { sb.Append('$'); i++; continue; }
            if (next >= ordered.Count) throw new InvalidDataException($"the text names a register at {i}, and every register is placed");
            string digits = ordered[next].Index.ToString(CultureInfo.InvariantCulture);
            if (string.CompareOrdinal(text, i + 1, digits, 0, digits.Length) != 0)
                throw new InvalidDataException($"the text at {i} doesn't name register {digits}, the next by position");
            sb.Append(ordered[next].Text);
            next++;
            i += digits.Length;
        }
        if (next != ordered.Count) throw new InvalidDataException($"{ordered.Count - next} register(s) are not in the text");
        return sb.ToString();
    }

    internal static string Restore(RequestView v) => Restore(v.Text, v.Registers);

    /// <summary>A fixed text of a view: its text, then each register's kind, span, text and compact value.</summary>
    private static string Describe(RequestView v) => v.Text + "\n" + string.Join("\n", v.Registers.Select(r => string.Create(CultureInfo.InvariantCulture,
        $"${r.Index} {KindOf(r)} {r.Start}+{r.Length} {JsonValues.ToCompact(JsonValue.Create(r.Text))} = {JsonValues.ToCompact(r.Value)} [{string.Join(", ", r.Members.Select(m => m.Text))}]")));

    // ---- the dispatch ----------------------------------------------------------------------------------------------

    [Fact]
    public void ViewTwoIsTheLatestAndAViewAboveItIsRefused()
    {
        Assert.Equal(2, RequestView.Latest);
        Assert.Equal(2, ViewTwoExtractor.Version);
        var v = V("sum 3, 5 and 7");
        Assert.Equal((2, "sum $0"), (v.Version, v.Text));
        Assert.Throws<ArgumentOutOfRangeException>(() => RequestView.Of("x", 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => RequestView.Of("x", -1));
    }

    [Fact]
    public void AListIsOneArrayRegisterWithoutATextInput()
    {
        var v = V("sum 3, 5 and 7 then merge [1, 2] with \"x\"");
        Assert.Equal("List Json Quoted", Kinds(v));
        Assert.True(v.Registers[0].IsList);
        Assert.False(v.Registers[0].IsJson);
        Assert.Equal(RegisterType.Array, v.Registers[0].Type);
        Assert.Equal(["3", "5", "7"], v.Registers[0].Members.Select(m => m.Text));
        Assert.Equal([RegisterKind.ViewOne, RegisterKind.ViewOne, RegisterKind.ViewOne], v.Registers[0].Members.Select(m => m.Kind));
        Assert.True(v.Registers[1].IsJson);
        Assert.False(v.Registers[1].IsList);
        Assert.Equal(["arg0", "arg1", "arg1_text", "arg2"], v.Names());
        var (inputs, problem) = v.Bind(["arg0", "arg1"]);
        Assert.Null(problem);
        Assert.Equal(["arg0:array:[3,5,7]", "arg1:array:[1,2]"], inputs!.Select(i => $"{i.Name}:{i.Type}:{JsonValues.ToCompact(i.Value)}"));
        Assert.Contains("isn't one of this request's registers", v.Bind(["arg0_text"]).Problem);
        // View 1 reads the same request as three numbers, an array and a string, and its registers know no kind.
        var one = RequestView.Of("sum 3, 5 and 7 then merge [1, 2] with \"x\"", 1);
        Assert.Equal("sum $0, $1 and $2 then merge $3 with $4", one.Text);
        Assert.All(one.Registers, r => Assert.Equal((RegisterKind.ViewOne, 0), (r.Kind, r.Members.Count)));
    }

    // ---- PATHWAY's fixtures (gate 4's list) --------------------------------------------------------------------------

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
            Assert.Equal("evaluate $0 now", v.Text);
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
        Assert.Equal("[5,3,3]", Values(V("sum 5, 3 and 3")));
        var scalars = V("put \"a\" in caps, then put \"a\" in lower case");
        Assert.Equal("Quoted Quoted", Kinds(scalars));
        Assert.Equal("put $0 in caps, then put $1 in lower case", scalars.Text);
        var k = V("add up 3, 5 and 7, then multiply the total by 5");
        Assert.Equal("List Number", Kinds(k));
        Assert.Equal("[3,5,7] 5", Values(k));
    }

    // ---- R5 ---------------------------------------------------------------------------------------------------------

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
        Assert.Equal(request, Restore(v));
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

    // ---- R6's boundary and the choices around it ----------------------------------------------------------------------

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
        Assert.Equal(request, Restore(v));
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
        Assert.DoesNotContain(v.Registers, r => r.Kind == RegisterKind.Run);
        Assert.Equal(request, Restore(v));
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
        Assert.Equal([RegisterKind.Run, RegisterKind.Run, RegisterKind.Run], v.Registers[0].Members.Select(m => m.Kind));
    }

    // ---- R7's other edges ---------------------------------------------------------------------------------------------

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
        Assert.Equal(16, capped.Registers.Count);
        Assert.Equal(many, Restore(capped));
        Assert.EndsWith("$15 x \"w16\" x \"w17\"", capped.Text, StringComparison.Ordinal);
        string merged = string.Join(" x ", Enumerable.Range(0, 15).Select(i => $"\"w{i}\"")) + " x 1, 2 and 3 x \"z\"";
        var after = V(merged);
        Assert.Equal(16, after.Registers.Count);
        Assert.Equal("List", KindOf(after.Registers[15]));
        Assert.EndsWith("x \"z\"", after.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnclosedQuoteEndsTheScanAsInView1()
    {
        var v = V("sum 3 and 4 then \"oops 5, 6 and 7");
        Assert.Equal("List", Kinds(v));
        Assert.Equal("[3,4]", Values(v));
        Assert.Equal("sum 3 and 4 then \"oops 5, 6 and 7", Restore(v));
    }

    /// <summary>Whether two views have the same text and the same registers: span, type and compact value.</summary>
    internal static bool SameAsView1(RequestView one, RequestView two) =>
        one.Text == two.Text && one.Registers.Count == two.Registers.Count
        && one.Registers.Zip(two.Registers).All(p => p.First.Start == p.Second.Start && p.First.Length == p.Second.Length
                                                     && p.First.Type == p.Second.Type && JsonValues.ToCompact(p.First.Value) == JsonValues.ToCompact(p.Second.Value));

    [Fact]
    public void WithoutR5R6OrR7View2IsView1()
    {
        int same = 0;
        foreach (string request in new[]
        {
            "uppercase \"Hello\" then 3", "parse {\"a\": [1, 2]} and read a.b", "cron 0 9 * * 1 after 2026-01-01",
            "$5 costs \"$$\" or 4.50", "count words in \"a b\", please", "json.get user.name, 7.25 and -0.5 apart",
        })
        {
            var v2 = V(request);
            if (v2.Registers.Any(r => r.Kind != RegisterKind.ViewOne)) continue;
            Assert.True(SameAsView1(RequestView.Of(request, 1), v2), request);
            same++;
        }
        Assert.True(same >= 4, $"{same} requests read as view 1");
    }

    // ---- properties --------------------------------------------------------------------------------------------------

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
            if (ViewTwoExtractor.Refusal(request) is not null) continue;
            var v = V(request);
            Assert.Equal(request, Restore(v));
            Assert.Equal(v.Registers.Count, v.Text.Replace("$$", "", StringComparison.Ordinal).Count(c => c == '$'));
            Assert.Equal(Enumerable.Range(0, v.Registers.Count), v.Registers.Select(r => r.Index));
            Assert.True(v.Registers.Zip(v.Registers.Skip(1)).All(p => p.First.Start + p.First.Length <= p.Second.Start));
            checkedCount++;
        }
        Assert.True(checkedCount > 3000);
    }

    [Fact]
    public void RestoreRefusesADroppedOrMisnamedRegister()
    {
        var v = V("sum 3, 5 and 7 then add 2");
        Assert.Throws<InvalidDataException>(() => Restore(v.Text, v.Registers.Take(1).ToList()));
        Assert.Throws<InvalidDataException>(() => Restore(v.Text.Replace("$1", "", StringComparison.Ordinal), v.Registers));
        Assert.Throws<InvalidDataException>(() => Restore(v.Text.Replace("$1", "$7", StringComparison.Ordinal), v.Registers));
        Assert.Throws<InvalidDataException>(() => Restore(v.Text + " $", v.Registers));
    }

    private static readonly string[] Negations = ["don't", "not", "never", "don\u2019t"];

    /// <summary>A negation word, as a whitespace-separated word with trailing punctuation stripped, outside quotes and JSON.</summary>
    private static IEnumerable<(int Start, int Length)> NegationWords(string request, RequestView v)
    {
        bool Literal(int start, int end) =>
            v.Registers.Any(r => r.Kind == RegisterKind.ViewOne && r.Type is RegisterType.String or RegisterType.Object or RegisterType.Array
                                 && r.Start <= start && end <= r.Start + r.Length)
            || v.Registers.SelectMany(r => r.Members).Any(m => m.Kind == RegisterKind.ViewOne && m.Type == RegisterType.String
                                                                && m.Start <= start && end <= m.End);
        int i = 0;
        while (i < request.Length)
        {
            if (request[i] == ' ') { i++; continue; }
            int start = i;
            while (i < request.Length && request[i] != ' ') i++;
            int end = i;
            while (end > start && ",.;:?!".Contains(request[end - 1])) end--;
            string word = request[start..end].ToLowerInvariant();
            if (Negations.Contains(word) && !Literal(start, end)) yield return (start, end - start);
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
                Assert.DoesNotContain(v.Registers, r => r.Start < start + length && start < r.Start + r.Length);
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
            var spaces = Enumerable.Range(0, b.Length).Where(i => b[i] == ' ' && b[..i].Count(c => c == '"') % 2 == 0).ToList();
            for (int t = 0; t < 60; t++)
            {
                int at = spaces[rng.NextInt(spaces.Count)];
                string request = b[..at] + " " + Negations[rng.NextInt(Negations.Length)] + b[at..];
                var v = V(request);
                Assert.Equal(request, Restore(v));
                foreach (var (start, length) in NegationWords(request, v))
                    Assert.DoesNotContain(v.Registers, r => r.Start < start + length && start < r.Start + r.Length);
            }
        }
    }

    [Fact]
    public void ARequestOver200BytesIsRefusedNotTruncated()
    {
        string at200 = "sum 3 and 4 " + new string('a', 200 - 12);
        Assert.Equal(200, Encoding.UTF8.GetByteCount(at200));
        Assert.Null(ViewTwoExtractor.Refusal(at200));
        Assert.Equal(at200, Restore(V(at200)));
        string at201 = at200 + "b";
        var refused = Assert.Throws<RequestRefusedException>(() => V(at201));
        Assert.Contains("201 UTF-8 bytes", refused.Message, StringComparison.Ordinal);
        Assert.Equal(refused.Message, ViewTwoExtractor.Refusal(at201));
        Assert.IsAssignableFrom<ArgumentException>(refused);
        string wide = new('\u00e9', 100);
        Assert.Equal(200, Encoding.UTF8.GetByteCount(wide));
        Assert.Null(ViewTwoExtractor.Refusal(wide));
        Assert.Throws<RequestRefusedException>(() => V(wide + "\u00e9"));
        Assert.Throws<RequestRefusedException>(() => V(new string('\u20ac', 67)));
        Assert.Null(ViewTwoExtractor.Refusal(new string('\u20ac', 66)));
        // Views 0 and 1 keep what they did: they read a long request.
        string long1 = "sum 3 and 4 " + new string('a', 400);
        Assert.Equal(long1, RequestView.Of(long1, 0).Text);
        Assert.Equal(2, RequestView.Of(long1, 1).Registers.Count);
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
            string first = Describe(V(request));
            foreach (string trap in traps)
            {
                try { _ = V(trap); }
                catch (RequestRefusedException) { }
                Assert.Equal(first, Describe(V(request)));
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

    // ---- a list register's type in the chain (SPEC §6.1a; PATHWAY: rule 1's arrays keep their type) ----------------

    private static IReadOnlyList<string> Findings(string request, string steps)
    {
        var plan = (ActionsPlan)ActionPlan.Parse(JsonNode.Parse($$"""{"kind":"actions","steps":{{steps}}}"""), out var problems)!;
        Assert.Empty(problems);
        var view = V(request);
        var (inputs, problem) = AdHocChain.Inputs(plan.Steps, view);
        Assert.Null(problem);
        return [.. AdHocChain.Check(Flows.Validator, AdHocChain.Build(plan.Steps, inputs!), view).Select(f => f.Message)];
    }

    [Fact]
    public void AListIsTakenOnlyAsTheWholeValueOfAnArrayParameter()
    {
        const string request = "sum 3, 5 and 7 then join \"a\" and \"b\" with [1, 2]";
        Assert.Equal("List List Json", Kinds(V(request)));
        Assert.Empty(Findings(request, """[{"id":"a","action":"math.sum","params":{"values":"{{ inputs.arg0 }}"}}]"""));
        Assert.Empty(Findings(request, """[{"id":"a","action":"text.concat","params":{"parts":"{{ inputs.arg1 }}"}}]"""));
        // Rule 1's array keeps its type: an array parameter, any, an item or a member, and its text where a string goes.
        Assert.Empty(Findings(request, """[{"id":"a","action":"math.sum","params":{"values":"{{ inputs.arg2 }}"}}]"""));
        Assert.Empty(Findings(request, """[{"id":"a","action":"json.stringify","params":{"value":"{{ inputs.arg2 }}"}}]"""));
        Assert.Empty(Findings(request, """[{"id":"a","action":"json.stringify","params":{"value":["{{ inputs.arg2 }}",{"k":"{{ inputs.arg2_text }}"}]}}]"""));
        // A list: never to any, an array item, an object member or a string.
        Assert.Equal(["node 'a'.params.value: input 'arg0' is a list; json.stringify takes a list only as a whole array parameter, not any"],
                     Findings(request, """[{"id":"a","action":"json.stringify","params":{"value":"{{ inputs.arg0 }}"}}]"""));
        Assert.Equal(["node 'a'.params.values[0]: input 'arg0' is a list; a list is read only as a whole array parameter, never as an item or a member"],
                     Findings(request, """[{"id":"a","action":"math.sum","params":{"values":["{{ inputs.arg0 }}",2]}}]"""));
        Assert.Equal(["node 'a'.params.variables.k: input 'arg0' is a list; a list is read only as a whole array parameter, never as an item or a member"],
                     Findings(request, """[{"id":"a","action":"math.eval","params":{"expr":"k","variables":{"k":"{{ inputs.arg0 }}"}}}]"""));
        Assert.Equal(["node 'a'.params.text: input 'arg1' is a list; text.upper takes a list only as a whole array parameter, not string"],
                     Findings(request, """[{"id":"a","action":"text.upper","params":{"text":"{{ inputs.arg1 }}"}}]"""));
        // Without the view, the chain can't tell a list from rule 1's array: the check is the view's.
        var plan = (ActionsPlan)ActionPlan.Parse(JsonNode.Parse("""{"kind":"actions","steps":[{"id":"a","action":"json.stringify","params":{"value":"{{ inputs.arg0 }}"}}]}"""), out _)!;
        var chain = AdHocChain.Build(plan.Steps, V(request).Bind(["arg0"]).Inputs!);
        Assert.Empty(AdHocChain.CheckRegisters(Flows.Registry, chain));
        Assert.Single(AdHocChain.CheckRegisters(Flows.Registry, chain, V(request)));
    }

    // ---- through the tiers -------------------------------------------------------------------------------------------

    private static Orchestrator Orchestrate(TempStore t, IPlanner planner) =>
        new(new DeterministicRouter(Flows.Registry, t.Gate.LoadActive().Loaded), Flows.Validator, Flows.Executor,
            ActionEnvironment.DryRun(now: t.Clock.Now), planner, t.Store);

    [Fact]
    public void AViewTwoPlanRunsOnItsListSeparatorAndRunAndCrystallizesThemAsTypedInputs()
    {
        using var t = new TempStore();
        const string total = "add up 3, 5 and 7 please";
        const string split = "split \"a;b\" on semicolons";
        const string eval = "work out (2 + 3) * 4 now";
        const string stringify = "show 3, 5 and 7 as JSON";
        string tooLong = "add up 3, 5 and 7 " + new string('x', 190);
        var planner = new ScriptedPlanner(new Dictionary<string, string>
        {
            [total] = """{"kind":"actions","steps":[{"id":"a","action":"math.sum","params":{"values":"{{ inputs.arg0 }}"}}]}""",
            [split] = """{"kind":"actions","steps":[{"id":"a","action":"text.split","params":{"text":"{{ inputs.arg0 }}","separator":"{{ inputs.arg1 }}"}}]}""",
            [eval] = """{"kind":"actions","steps":[{"id":"a","action":"math.eval","params":{"expr":"{{ inputs.arg0 }}"}}]}""",
            [stringify] = """{"kind":"actions","steps":[{"id":"a","action":"json.stringify","params":{"value":"{{ inputs.arg0 }}"}}]}""",
            [tooLong] = """{"kind":"actions","steps":[{"id":"a","action":"math.sum","params":{"values":"{{ inputs.arg0 }}"}}]}""",
        }, requestView: 2);
        var o = Orchestrate(t, planner);

        var sum = o.Handle(total);
        Assert.True(sum.Ok, sum.Error);
        Assert.Equal("{\"value\":15}", JsonValues.ToCompact(sum.Output));
        var draft = (JsonObject)JsonNode.Parse(t.Store.ReadDocument(WorkflowStage.Draft, sum.DraftId!)!)!;
        Assert.Equal("""{"arg0":{"type":"array","default":[3,5,7]}}""", JsonValues.ToCompact(draft["inputs"]));

        var parts = o.Handle(split);
        Assert.True(parts.Ok, parts.Error);
        Assert.Equal("""["a","b"]""", JsonValues.ToCompact(parts.Output));
        var value = o.Handle(eval);
        Assert.True(value.Ok, value.Error);
        Assert.Equal("{\"value\":20}", JsonValues.ToCompact(value.Output));

        // A list read where any value goes is refused before it runs; a request over 200 bytes isn't read at all.
        var refused = o.Handle(stringify);
        Assert.False(refused.Ok);
        Assert.Contains("input 'arg0' is a list", refused.Error);
        var unread = o.Handle(tooLong);
        Assert.False(unread.Ok);
        Assert.Contains("request view 2 reads at most 200", unread.Error);
    }

    [Fact]
    public void AViewTwoModelDecodesTheViewsTextAndRefusesALongRequestUndecoded()
    {
        var model = new RecurrentModel(ModelWeights.Synthetic(ModelConfig.Tiny with { RequestView = 2 }, seed: 7));
        var planner = new LatentPlanner(new Generator(model), maxNewTokens: 32, maxThoughtSteps: 2);
        var result = planner.Plan("add up 3, 5 and 7");
        Assert.Equal((2, "add up $0"), (result.View!.Version, result.View.Text));
        Assert.Equal("add up $0", result.Generation!.View!.Text);
        string tooLong = "add up 3, 5 and 7 " + new string('x', 190);
        var refused = planner.Plan(tooLong);
        Assert.Equal((null, "", null), (refused.Plan, refused.RawText, refused.Generation));
        Assert.Contains("208 UTF-8 bytes; request view 2 reads at most 200", refused.Problem);
        using var t = new TempStore();
        var reply = Orchestrate(t, planner).Handle(tooLong);
        Assert.Equal((2, "plan", false), (reply.Tier, reply.Route, reply.Ok));
    }
}
