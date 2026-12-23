using System.Text;
using Doryn.Automation.Planning;
using Doryn.Model;
using Doryn.Training;

namespace Doryn.PostHorizon.W1D_LossMask;

/// <summary>
/// EXPERIMENTAL (ph/README.md). The invariant that makes a schema-forced loss mask safe, checked against the
/// decoder's own loop (<see cref="DecoderReplay"/>) rather than the builder: the mask scores nothing
/// <see cref="TrainingSequence.Build"/> doesn't, and each position it drops predicts a byte of the output, found after
/// the sequence's own &lt;|plan|&gt;, that the decoder writes as a forced byte. A dropped reply-or-actions byte, action
/// choice, parameter value, reply text or K slot, trace byte, &lt;|plan|&gt; or &lt;|eos|&gt; is a problem.
/// </summary>
public static class LossMaskIntegrity
{
    /// <summary>Every problem with <paramref name="scored"/> as a loss mask for <paramref name="built"/>; none when it is safe.</summary>
    public static IReadOnlyList<string> Problems(TrainingSequence built, IReadOnlyList<bool> scored, string output, RequestView view,
                                                 int budget = SchemaForcedMaskBuilder.DecoderBudget, PlanSchema? schema = null)
    {
        var problems = new List<string>();
        var tokens = built.Tokens;
        if (scored.Count != tokens.Length) return [$"the mask has {scored.Count} positions and the sequence {tokens.Length}"];
        var bytes = Encoding.UTF8.GetBytes(output);
        int plan = Array.LastIndexOf(tokens, SpecialTokens.Plan);
        if (plan < 0 || plan + 1 + bytes.Length + 1 != tokens.Length || tokens[^1] != SpecialTokens.Eos
            || !tokens.AsSpan(plan + 1, bytes.Length).SequenceEqual(bytes.Select(b => (int)b).ToArray()))
            return ["the sequence doesn't end with <|plan|>, this output and <|eos|>"];
        bool[] forced;
        try { forced = DecoderReplay.Forced(output, view, budget, schema); }
        catch (InvalidDataException e) { return [$"the decoder can't write this output: {e.Message}"]; }
        for (int p = 0; p < tokens.Length; p++)
        {
            if (scored[p] && !built.Scored[p]) problems.Add($"position {p} is scored, and Build leaves it out");
            if (scored[p] || !built.Scored[p]) continue;
            int j = p - plan;                                       // the output byte position p predicts
            if (j < 0 || j >= bytes.Length) problems.Add($"position {p} predicts token {tokens[p + 1]}, not an output byte");
            else if (!forced[j]) problems.Add($"position {p} predicts output byte {j} (0x{bytes[j]:X2}), which the decoder doesn't force");
        }
        return problems;
    }

    /// <summary>Throws <see cref="InvalidDataException"/> with the first problems when the mask isn't safe.</summary>
    public static void Check(TrainingSequence built, IReadOnlyList<bool> scored, string output, RequestView view,
                             int budget = SchemaForcedMaskBuilder.DecoderBudget, PlanSchema? schema = null)
    {
        var problems = Problems(built, scored, output, view, budget, schema);
        if (problems.Count > 0)
            throw new InvalidDataException($"unsafe loss mask ({problems.Count} problems): {string.Join("; ", problems.Take(3))}");
    }
}
