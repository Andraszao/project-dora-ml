using System.Text;
using Doryn.Model;

namespace Doryn.Training;

/// <summary>
/// One training sequence (PATHWAY §4): the prompt template, whose final &lt;|bot|&gt; is the thought position, then
/// &lt;|eot|&gt;, the trace text (if any), &lt;|plan|&gt;, the JSON and &lt;|eos|&gt;. <see cref="Scored"/>[i] says
/// whether position i's prediction of token i + 1 is in the loss: every token after &lt;|eot|&gt;, except a
/// &lt;|plan|&gt; that no trace precedes, which is fed as the shipped plan mode feeds it.
/// </summary>
public sealed record TrainingSequence
{
    public required int[] Tokens { get; init; }
    public required int ThoughtPosition { get; init; }
    public required int ThoughtSteps { get; init; }
    public required bool[] Scored { get; init; }

    public int Length => Tokens.Length;
    public int ScoredCount => Scored.Count(s => s);

    /// <param name="trace">The trace text that precedes the plan; empty for none (A0, and A2's last stage).</param>
    /// <param name="thoughtSteps">Core iterations at &lt;|bot|&gt;: 1 for A0, A1 and A2-1, 2k at A2's stage k ≥ 1.</param>
    public static TrainingSequence Build(string request, string trace, string output, int thoughtSteps)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(thoughtSteps, 1);
        var tokens = ByteTokenizer.PromptTemplate(request);
        int bot = tokens.Count - 1;
        tokens.Add(SpecialTokens.Eot);
        int eot = tokens.Count - 1;
        tokens.AddRange(ByteTokenizer.Encode(trace));
        tokens.Add(SpecialTokens.Plan);
        int plan = tokens.Count - 1;
        tokens.AddRange(ByteTokenizer.Encode(output));
        tokens.Add(SpecialTokens.Eos);
        var scored = new bool[tokens.Count];
        for (int i = eot; i < tokens.Count - 1; i++) scored[i] = true;
        if (trace.Length == 0) scored[plan - 1] = false;           // <|plan|> right after <|eot|> is fed, not predicted
        return new TrainingSequence { Tokens = [.. tokens], ThoughtPosition = bot, ThoughtSteps = thoughtSteps, Scored = scored };
    }

    /// <summary>The trace without its first <paramref name="drop"/> lines (A2's stage k drops k).</summary>
    public static string DropLines(string trace, int drop)
    {
        var lines = trace.Split('\n');
        return drop >= lines.Length ? "" : string.Join('\n', lines.Skip(drop));
    }

    public string Describe() => Encoding.ASCII.GetString(Tokens.Select(t => t < 128 ? (byte)t : (byte)'#').ToArray());
}
