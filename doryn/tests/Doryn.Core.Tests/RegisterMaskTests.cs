using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Model;
using Doryn.Tensors;
using Xunit;

namespace Doryn.Tests;

/// <summary>
/// The schema mask with a view-1 request's registers (PATHWAY_NEXT §2.6, §7 item 5): a register is offered only as a
/// whole string value, only if it exists and only where its type fits, by §2.6's table; strings nested inside a
/// parameter's object or array take any register; <c>{{ inputs.</c> inside a longer string is refused; and the fewest
/// bytes to complete stay exact, so register-form plans fit a budget of their own length and random walks end in plans
/// whose registers bind and pass the chain's checks.
/// </summary>
[Trait(Bricks.Trait, Bricks.Model)]
public class RegisterMaskTests
{
    // arg0 string, arg1 object, arg2 array, arg3 number, arg4 path
    private const string Request = "upper \"hello\" then merge {\"a\":1} with [1,2] then 7 and config.port";
    private static readonly IReadOnlyList<Register> Registers = RequestView.Of(Request, 1).Registers;

    private const string A = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"";
    private const string B = A + "text.trim@1\",\"params\":{\"text\":\"x\"}},{\"id\":\"b\",\"action\":\"";
    private const string Printable = " !\"#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~";   // 0x20–0x7E

    private static PlanGrammar After(string prefix, IReadOnlyList<Register>? registers, PlanSchema? schema = null)
    {
        var g = new PlanGrammar(schema ?? PlanGrammarTests.Schema, registers);
        foreach (byte b in Encoding.ASCII.GetBytes(prefix)) g.Accept(b);
        return g;
    }

    private static string Allowed(string prefix, IReadOnlyList<Register>? registers = null, PlanSchema? schema = null)
    {
        var g = After(prefix, registers ?? Registers, schema);
        var allowed = new StringBuilder();
        for (int b = 0; b < 256; b++)
            if (g.CanAccept((byte)b)) allowed.Append((char)b);
        return allowed.ToString();
    }

    private static string Forced(string prefix)
    {
        Span<byte> run = stackalloc byte[64];
        int n = After(prefix, Registers).ForcedRun(1000, run);
        return Encoding.ASCII.GetString(run[..n]);
    }

    [Fact]
    public void TheRegistersAreFiveTypes()
    {
        Assert.Equal([RegisterType.String, RegisterType.Object, RegisterType.Array, RegisterType.Number, RegisterType.Path],
                     Registers.Select(r => r.Type));
    }

    [Theory]
    // A string parameter: string and path registers, and a JSON register's text. In the first step, inputs is the only root.
    [InlineData(A + "text.upper@1\",\"params\":{\"text\":\"{{", " inputs.arg", "0124")]
    [InlineData(A + "text.upper@1\",\"params\":{\"text\":\"{{ inputs.arg1", "_text }}\"}}", ",]")]
    [InlineData(A + "text.upper@1\",\"params\":{\"text\":\"{{ inputs.arg0", " }}\"}}", ",]")]
    // An object, an array: only that type's registers, as a whole string.
    [InlineData(A + "json.merge@1\",\"params\":{\"a\":\"", "{{ inputs.arg1 }}\",\"b\":", "\"{")]
    [InlineData(A + "math.sum@1\",\"params\":{\"values\":\"", "{{ inputs.arg2 }}\"}}", ",]")]
    // An array literal's items and an object literal's members: every register, and a JSON register's text.
    [InlineData(A + "math.sum@1\",\"params\":{\"values\":[\"{{", " inputs.arg", "01234")]
    [InlineData(A + "math.eval@1\",\"params\":{\"expr\":\"k\",\"variables\":{\"k\":\"{{", " inputs.arg", "01234")]
    [InlineData(A + "math.sum@1\",\"params\":{\"values\":[\"{{ inputs.arg2", "", " _")]
    // After a step, a template's root is chosen: a node's output or a register.
    [InlineData(B + "text.upper@1\",\"params\":{\"text\":\"{{", " ", "in")]
    [InlineData(B + "json.merge@1\",\"params\":{\"a\":\"{{ ", "", "in")]
    [InlineData(B + "math.sum@1\",\"params\":{\"values\":[\"{{ nodes.a.output }}", "", Printable)]
    public void ARegisterIsOfferedOnlyWhereItsTypeFits(string prefix, string forced, string allowedAfter)
    {
        Assert.Equal(forced, Forced(prefix));
        Assert.Equal(allowedAfter, Allowed(prefix + forced));
    }

    /// <summary>No registered action takes an integer, so a test action stands in for one.</summary>
    private sealed class Count() : AtomicAction("test.count", "test action: an integer and a number", ActionScope.None,
                                                Req("times", ParamType.Integer), Req("x", ParamType.Number))
    {
        public override JsonNode? Execute(JsonObject p, ActionContext c) => null;
    }

    [Fact]
    public void AnIntegerParameterIsOfferedOnlyIntegralNumbers()
    {
        var registers = RequestView.Of("count 7 by 2.5 for \"x\"", 1).Registers;
        Assert.Equal([RegisterType.Number, RegisterType.Number, RegisterType.String], registers.Select(r => r.Type));
        var schema = new PlanSchema([new Count()]);
        string times = A + "test.count@1\",\"params\":{\"times\":\"{{ inputs.arg";
        Assert.Equal("0", Allowed(times, registers, schema));                             // 7, not 2.5 or "x"
        Assert.Equal("01", Allowed(times + "0 }}\",\"x\":\"{{ inputs.arg", registers, schema));   // a number takes both
    }

    [Fact]
    public void ANodesRootIsAsB16BuiltIt()
    {
        // After "nodes." the one earlier step's id is forced, then a path; a register's choice ends at its quote.
        Assert.Equal("odes.a.output", Forced(B + "json.merge@1\",\"params\":{\"a\":\"{{ n"));
        string path = new([.. Printable.Where(c => c is not ('"' or '\\' or '{' or '}'))]);
        Assert.Equal(path, Allowed(B + "json.merge@1\",\"params\":{\"a\":\"{{ nodes.a.output"));
        Assert.Equal("nputs.arg1 }}\",\"b\":", Forced(B + "json.merge@1\",\"params\":{\"a\":\"{{ i"));
    }

    [Fact]
    public void WithoutAFittingRegisterNoTemplateOpens()
    {
        // json.stringify's indent is a boolean: no register fits, and the first step has no node to name.
        Assert.Equal("ft", Allowed(A + "json.stringify@1\",\"params\":{\"value\":1,\"indent\":"));
        // A view-1 request with no registers: as view 0, except nested strings can't open a template either.
        IReadOnlyList<Register> none = [];
        Assert.Equal("{", Allowed(A + "json.merge@1\",\"params\":{\"a\":", none));
        Assert.Equal(Printable.Replace("{", ""), Allowed(A + "text.upper@1\",\"params\":{\"text\":\"{", none));
        Assert.Equal(Printable.Replace("{", ""), Allowed(A + "math.sum@1\",\"params\":{\"values\":[\"{", none));
        // With registers, the first step's string may open one; a view-0 model's may not (B-16, unchanged).
        Assert.Equal(Printable, Allowed(A + "text.upper@1\",\"params\":{\"text\":\"{"));
        Assert.Equal("\"{", Allowed(A + "json.merge@1\",\"params\":{\"a\":"));
        var viewZero = new PlanGrammar(PlanGrammarTests.Schema, null);
        foreach (byte b in Encoding.ASCII.GetBytes(A + "text.upper@1\",\"params\":{\"text\":\"{")) viewZero.Accept(b);
        Assert.False(viewZero.CanAccept((byte)'{'));
    }

    [Theory]
    [InlineData(A + "text.upper@1\",\"params\":{\"text\":\"x{{ inputs")]
    [InlineData(A + "text.upper@1\",\"params\":{\"text\":\"x{{inputs")]
    [InlineData(A + "text.upper@1\",\"params\":{\"text\":\"x {{   inputs")]
    [InlineData(A + "text.upper@1\",\"params\":{\"text\":\"x{{{ inputs")]
    [InlineData(A + "math.sum@1\",\"params\":{\"values\":[\"x{{ inputs")]
    [InlineData(B + "text.upper@1\",\"params\":{\"text\":\"{{ nodes.a.output }} and {{ inputs")]
    public void ARegisterInsideALongerStringIsRefused(string prefix)
    {
        Assert.False(After(prefix, Registers).CanAccept((byte)'.'));
        Assert.True(After(prefix.Replace("inputs", "inputz"), Registers).CanAccept((byte)'.'));
        Assert.True(After(prefix, null).CanAccept((byte)'.'));                 // view 0's mask leaves free text free
    }

    [Fact]
    public void RegisterFormPlansFitABudgetOfTheirOwnLength()
    {
        string[] plans =
        [
            "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.upper@1\",\"params\":{\"text\":\"{{ inputs.arg0 }}\"}}]}",
            "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"json.merge@1\",\"params\":{\"a\":\"{{ inputs.arg1 }}\",\"b\":{\"c\":\"{{ inputs.arg3 }}\"}}}]}",
            "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"math.sum@1\",\"params\":{\"values\":[\"{{ inputs.arg3 }}\",2]}},"
                + "{\"id\":\"b\",\"action\":\"math.eval@1\",\"params\":{\"expr\":\"total / k\",\"variables\":{\"total\":\"{{ nodes.a.output.value }}\",\"k\":\"{{ inputs.arg3 }}\"}}}]}",
            "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"json.parse@1\",\"params\":{\"text\":\"{{ inputs.arg1_text }}\"}},"
                + "{\"id\":\"b\",\"action\":\"json.get@1\",\"params\":{\"value\":\"{{ nodes.a.output }}\",\"path\":\"{{ inputs.arg4 }}\"}}]}",
            "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.concat@1\",\"params\":{\"parts\":\"{{ inputs.arg2 }}\",\"separator\":\"{{ inputs.arg0 }}\"}}]}",
            "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"json.stringify@1\",\"params\":{\"value\":[[\"{{ inputs.arg2_text }}\"],{\"k\":[\"x\"]}]}}]}",
        ];
        foreach (string plan in plans)
        {
            var bytes = Encoding.ASCII.GetBytes(plan);
            var g = new PlanGrammar(PlanGrammarTests.Schema, Registers);
            for (int i = 0; i < bytes.Length; i++)
            {
                int after = g.MinBytesToCompleteAfter(bytes[i]);
                Assert.True(after >= 0 && after <= bytes.Length - i - 1, $"byte {i} ('{(char)bytes[i]}') of {plan}: {after}");
                g.Accept(bytes[i]);
            }
            Assert.True(g.IsComplete, plan);
        }
    }

    [Fact]
    public void RandomWalksEndInPlansWhoseRegistersBindAndPassTheChainsChecks()
    {
        var rng = new SplitMix64(2027);
        int[] budgets = [36, 60, 90, 120, 160, 220, 300, 500];
        var mask = new bool[256];
        var allowed = new List<int>();
        int actions = 0, reading = 0;
        var view = RequestView.Of(Request, 1);
        for (int walk = 0; walk < 400; walk++)
        {
            int budget = budgets[rng.NextInt(budgets.Length)];
            var g = new PlanGrammar(PlanGrammarTests.Schema, Registers);
            var text = new StringBuilder();
            for (int produced = 0; produced < budget && !g.IsComplete; produced++)
            {
                g.FillMask(budget - produced, mask);
                allowed.Clear();
                for (int b = 0; b < 256; b++) if (mask[b]) allowed.Add(b);
                Assert.True(allowed.Count > 0, $"dead end after {text}");
                // Lean towards structure and templates, so walks reach registers often.
                var structural = allowed.Where(b => b is '"' or '}' or ']' or ',' or '{' or 'a' or 'i' or '[').ToList();
                int pick = structural.Count > 0 && rng.NextInt(3) > 0 ? structural[rng.NextInt(structural.Count)] : allowed[rng.NextInt(allowed.Count)];
                g.Accept((byte)pick);
                text.Append((char)pick);
            }
            Assert.True(g.IsComplete, $"{budget} bytes ran out: {text}");
            JsonNode? json;
            try { json = JsonValues.Parse(text.ToString()); }
            catch (System.Text.Json.JsonException) { continue; }               // a key repeated in a free value (B-16)
            if (ActionPlan.Parse(json, out var problems) is not ActionsPlan plan) { Assert.Empty(problems); continue; }
            actions++;
            var read = AdHocChain.InputsRead(plan.Steps);
            if (read.Count > 0) reading++;
            var (inputs, problem) = view.Bind(read);
            Assert.True(inputs is not null, $"{text}: {problem}");
            var findings = AdHocChain.CheckRegisters(ActionRegistry.Default(), AdHocChain.Build(plan.Steps, inputs!));
            Assert.True(findings.Count == 0, $"{text}: {string.Join("; ", findings)}");
        }
        Assert.True(actions >= 60 && reading >= 30, $"{actions} actions plans, {reading} reading registers");
    }
}
