using System.Text;
using Doryn.Automation.Actions;
using Doryn.Automation.Planning;
using Doryn.Model;
using Doryn.PostHorizon.W0_Seam;
using Doryn.Training;

namespace Doryn.PostHorizon.W1D_LossMask;

/// <summary>One example's sequence as <see cref="TrainingSequence.Build"/> makes it, and the same sequence with the schema-forced loss mask.</summary>
/// <param name="Example">The example in the view the model trains in (<see cref="PhData.InView"/>).</param>
/// <param name="View">The request view the decoder's grammar reads: <see cref="RequestView.Of"/> of the generated request.</param>
/// <param name="Built">The engine's sequence, scored as <see cref="TrainingSequence.Build"/> scores it.</param>
/// <param name="Forced">Per byte of the output (UTF-8): whether the decoder's grammar allows only that byte there.</param>
/// <param name="Masked">The same tokens with <see cref="TrainingSequence.Scored"/> replaced by the loss mask.</param>
public sealed record MaskedSequence(Example Example, RequestView View, TrainingSequence Built, bool[] Forced, TrainingSequence Masked);

/// <summary>
/// EXPERIMENTAL (ph/README.md: outside PATHWAY.md, not pre-registered, trains nothing, supports no accuracy claim).
/// "Selective" loss masking (the owner's roadmap; HyFunc): a gold output's bytes that the decoder's schema mask writes
/// without reading the model leave the loss, and every other position <see cref="TrainingSequence.Build"/> scores stays.
/// </summary>
/// <remarks>
/// <para>A byte is forced when the decoder's grammar allows exactly that one byte there:
/// <see cref="PlanGrammar.Only"/> with the budget left, as <c>Generator</c> steps it under <c>eval --mask schema</c>
/// (a <see cref="PlanGrammar"/> over <see cref="PlanSchema.AdHoc"/> of the default registry, the view-1 request's
/// registers or none in view 0, <see cref="DecoderBudget"/> bytes). So the kind's first byte, each action name up to
/// the byte that makes it unique, each parameter value, whether another step follows, and every byte of a reply's text
/// (the two filled slots of a K template included) stay scored. The safety invariant is checked by
/// <see cref="LossMaskIntegrity"/>, independently of this class: a position leaves the loss only if it predicts an
/// output byte that the decoder's own loop (<see cref="DecoderReplay"/>) writes without sampling.</para>
/// <para>The end of the sequence stays scored. The grammar is an automaton over bytes 0 to 255; &lt;|eos|&gt; is none
/// of them, and no <see cref="PlanGrammar.Only"/> call ever names it. Under the schema and JSON masks the decode stops
/// when the plan is complete and never reads that prediction, so dropping it would be safe there, but the unmasked
/// readout (<c>eval --decode both</c>) ends its JSON at &lt;|eos|&gt;: one position a sequence keeps it trained.</para>
/// <para>The trace (A1, A2's stages) and the &lt;|plan|&gt; that ends it are not under the plan grammar (the trace
/// mask allows any byte), so they stay scored. Only output bytes can leave the loss.</para>
/// </remarks>
public static class SchemaForcedMaskBuilder
{
    /// <summary>The decoder's budget: the longest JSON an evaluation decodes (<see cref="PlanEvaluation.MaxJsonTokens"/>).</summary>
    public const int DecoderBudget = PlanEvaluation.MaxJsonTokens;

    /// <summary>The schema of the decoder's mask (<c>eval --mask schema</c>): the default registry's scope-free actions.</summary>
    public static PlanSchema Schema { get; } = PlanSchema.AdHoc(ActionRegistry.Default());

    /// <summary>The grammar the decoder starts for a request read in <paramref name="view"/>: the registers from view 1 on, none in view 0.</summary>
    public static PlanGrammar Grammar(RequestView view, PlanSchema? schema = null) =>
        new(schema ?? Schema, view.Version == RequestView.Raw ? null : view.Registers);

    /// <summary>
    /// Per byte of <paramref name="output"/> (UTF-8): whether the grammar allows only that byte, with
    /// <paramref name="budget"/> less the bytes before it left. Refuses an output the grammar doesn't accept whole
    /// within the budget: a gold output the decoder can't write has no forced bytes to drop.
    /// </summary>
    public static bool[] ForcedBytes(string output, RequestView view, int budget = DecoderBudget, PlanSchema? schema = null)
    {
        var bytes = Encoding.UTF8.GetBytes(output);
        var grammar = Grammar(view, schema);
        var forced = new bool[bytes.Length];
        for (int i = 0; i < bytes.Length; i++)
        {
            int left = budget - i;
            int after = grammar.MinBytesToCompleteAfter(bytes[i]);
            if (after < 0 || after > left - 1)
                throw new InvalidDataException($"byte {i} (0x{bytes[i]:X2}) of the output doesn't fit the decoder's grammar with {left} bytes left");
            forced[i] = grammar.Only(left) == bytes[i];
            grammar.Accept(bytes[i]);
        }
        if (!grammar.IsComplete) throw new InvalidDataException("the output ends before the grammar's plan is complete");
        return forced;
    }

    /// <summary>
    /// Where output byte 0 is predicted: the position of the &lt;|plan|&gt; before the output. <paramref name="built"/>
    /// ends with the output's bytes and &lt;|eos|&gt;, as <see cref="TrainingSequence.Build"/> writes it.
    /// </summary>
    public static int FirstOutputPrediction(TrainingSequence built, int outputBytes) => built.Length - 2 - outputBytes;

    /// <summary>
    /// The loss mask: <see cref="TrainingSequence.Scored"/> of <paramref name="built"/>, less each position whose
    /// target is a forced output byte. With <paramref name="on"/> false it is <see cref="TrainingSequence.Scored"/> itself.
    /// </summary>
    public static bool[] Scored(TrainingSequence built, IReadOnlyList<bool> forced, bool on = true)
    {
        var scored = (bool[])built.Scored.Clone();
        if (!on) return scored;
        int first = FirstOutputPrediction(built, forced.Count);
        if (first < 0 || built.Tokens[first] != SpecialTokens.Plan || built.Tokens[^1] != SpecialTokens.Eos)
            throw new ArgumentException("the sequence doesn't end with <|plan|>, an output of this length and <|eos|>", nameof(built));
        for (int j = 0; j < forced.Count; j++)
            if (forced[j]) scored[first + j] = false;
        return scored;
    }

    /// <summary>
    /// <see cref="Scored"/>, refused unless <see cref="LossMaskIntegrity"/> finds every dropped position forced by the
    /// decoder's grammar. Use this for forced flags that came from anywhere but <see cref="ForcedBytes"/>.
    /// </summary>
    public static bool[] Apply(TrainingSequence built, IReadOnlyList<bool> forced, string output, RequestView view,
                               int budget = DecoderBudget, PlanSchema? schema = null)
    {
        var scored = Scored(built, forced);
        LossMaskIntegrity.Check(built, scored, output, view, budget, schema);
        return scored;
    }

    /// <summary>
    /// One generated example (view 0, from <see cref="PhData"/>) as an arm trains on it in request view
    /// <paramref name="view"/>, with its loss mask built and checked. With <paramref name="on"/> false the mask is
    /// <see cref="TrainingSequence.Build"/>'s own.
    /// </summary>
    public static MaskedSequence For(PhData data, Example generated, int view, Arm arm = Arm.A0, int stage = 0, bool on = true,
                                     int budget = DecoderBudget)
    {
        if (generated.View != RequestView.Raw) throw new ArgumentException($"{generated.Id}: give the generated example (view 0)", nameof(generated));
        var example = data.InView(generated, view);
        var requestView = RequestView.Of(generated.Request, view);
        if (requestView.Text != example.Request) throw new InvalidDataException($"{generated.Id}: the view's text isn't the request the model trains on");
        var built = TrainingPlan.Sequence(arm, stage, example);
        var forced = ForcedBytes(example.Output, requestView, budget);
        var scored = on ? Apply(built, forced, example.Output, requestView, budget) : Scored(built, forced, on: false);
        return new MaskedSequence(example, requestView, built, forced, built with { Scored = scored });
    }
}
