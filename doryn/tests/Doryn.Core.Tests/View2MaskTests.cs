using System.Text;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Model;
using Doryn.Tensors;
using Xunit;

namespace Doryn.Tests;

/// <summary>
/// B-16's schema mask with a view-2 request's registers (PATHWAY §12, 2026-12-21, "Types"): a list register is offered
/// only as the whole value of an array parameter, never to <c>any</c>, array items, object members or a string, and has
/// no text input; rule 1's arrays keep their offers. Random walks end in plans whose registers bind and pass the chain's
/// checks with the view's list typing, so the mask and the chain agree.
/// </summary>
[Trait(Bricks.Trait, Bricks.Model)]
public class View2MaskTests
{
    // arg0 a list, arg1 rule 1's array, arg2 a string, arg3 a separator, arg4 a run
    private const string Request = "sum 3, 5 and 7 then merge [1, 2] with \"x\" split on commas and work out 2 * (3 + 4)";
    private static readonly RequestView View = RequestView.Of(Request, 2);

    private const string A = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"";

    private static string Allowed(string prefix)
    {
        var g = new PlanGrammar(PlanGrammarTests.Schema, View.Registers);
        foreach (byte b in Encoding.ASCII.GetBytes(prefix)) g.Accept(b);
        var allowed = new StringBuilder();
        for (int b = 0; b < 256; b++)
            if (g.CanAccept((byte)b)) allowed.Append((char)b);
        return allowed.ToString();
    }

    [Fact]
    public void TheRequestHoldsEachKindOfRegister()
    {
        Assert.Equal([RegisterKind.List, RegisterKind.ViewOne, RegisterKind.ViewOne, RegisterKind.Separator, RegisterKind.Run],
                     View.Registers.Select(r => r.Kind));
        Assert.Equal([RegisterType.Array, RegisterType.Array, RegisterType.String, RegisterType.String, RegisterType.String],
                     View.Registers.Select(r => r.Type));
    }

    [Theory]
    // An array parameter's whole value: the list and rule 1's array.
    [InlineData(A + "math.sum@1\",\"params\":{\"values\":\"{{ inputs.arg", "01")]
    [InlineData(A + "text.concat@1\",\"params\":{\"parts\":\"{{ inputs.arg", "01")]
    // An array item, an object member and any: every register but the list.
    [InlineData(A + "math.sum@1\",\"params\":{\"values\":[\"{{ inputs.arg", "1234")]
    [InlineData(A + "math.eval@1\",\"params\":{\"expr\":\"k\",\"variables\":{\"k\":\"{{ inputs.arg", "1234")]
    [InlineData(A + "json.stringify@1\",\"params\":{\"value\":\"{{ inputs.arg", "1234")]
    // A string: string registers (a separator, a run) and rule 1's array's text, never the list.
    [InlineData(A + "text.upper@1\",\"params\":{\"text\":\"{{ inputs.arg", "1234")]
    [InlineData(A + "math.eval@1\",\"params\":{\"expr\":\"{{ inputs.arg", "1234")]
    public void AListIsOfferedOnlyAsTheWholeValueOfAnArrayParameter(string prefix, string digits) => Assert.Equal(digits, Allowed(prefix));

    [Fact]
    public void AListHasNoTextInput()
    {
        Assert.Equal(" ", Allowed(A + "math.sum@1\",\"params\":{\"values\":\"{{ inputs.arg0"));
        Assert.Equal(" ", Allowed(A + "math.sum@1\",\"params\":{\"values\":\"{{ inputs.arg1"));
        Assert.Equal("_", Allowed(A + "text.upper@1\",\"params\":{\"text\":\"{{ inputs.arg1"));
    }

    [Fact]
    public void RandomWalksEndInPlansWhoseRegistersBindAndPassTheChainsChecks()
    {
        var rng = new SplitMix64(2028);
        int[] budgets = [36, 60, 90, 120, 160, 220, 300, 500];
        var mask = new bool[256];
        var allowed = new List<int>();
        int actions = 0, lists = 0;
        for (int walk = 0; walk < 400; walk++)
        {
            int budget = budgets[rng.NextInt(budgets.Length)];
            var g = new PlanGrammar(PlanGrammarTests.Schema, View.Registers);
            var text = new StringBuilder();
            for (int produced = 0; produced < budget && !g.IsComplete; produced++)
            {
                g.FillMask(budget - produced, mask);
                allowed.Clear();
                for (int b = 0; b < 256; b++) if (mask[b]) allowed.Add(b);
                Assert.True(allowed.Count > 0, $"dead end after {text}");
                var structural = allowed.Where(b => b is '"' or '}' or ']' or ',' or '{' or 'a' or 'i' or '[' or '0').ToList();
                int pick = structural.Count > 0 && rng.NextInt(3) > 0 ? structural[rng.NextInt(structural.Count)] : allowed[rng.NextInt(allowed.Count)];
                g.Accept((byte)pick);
                text.Append((char)pick);
            }
            Assert.True(g.IsComplete, $"{budget} bytes ran out: {text}");
            System.Text.Json.Nodes.JsonNode? json;
            try { json = JsonValues.Parse(text.ToString()); }
            catch (System.Text.Json.JsonException) { continue; }
            if (ActionPlan.Parse(json, out var problems) is not ActionsPlan plan) { Assert.Empty(problems); continue; }
            actions++;
            var read = AdHocChain.InputsRead(plan.Steps);
            if (read.Contains("arg0")) lists++;
            var (inputs, problem) = View.Bind(read);
            Assert.True(inputs is not null, $"{text}: {problem}");
            var findings = AdHocChain.CheckRegisters(ActionRegistry.Default(), AdHocChain.Build(plan.Steps, inputs!), View);
            Assert.True(findings.Count == 0, $"{text}: {string.Join("; ", findings)}");
        }
        Assert.True(actions >= 60 && lists >= 5, $"{actions} actions plans, {lists} reading the list");
    }
}
