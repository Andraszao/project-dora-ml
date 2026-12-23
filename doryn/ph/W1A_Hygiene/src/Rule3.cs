using Doryn.PostHorizon.W0_Seam;

namespace Doryn.PostHorizon.W1A_Hygiene;

/// <summary>
/// Rule 3's candidate definitions: "ask instead of acting when a request holds something the matched cues don't
/// explain", read in seven ways. Words are <see cref="Rule3Lexicon"/>'s; "unseen" means never in a Pass 2 training
/// request.
/// </summary>
public enum Rule3Definition
{
    /// <summary>(0) W0's rule, <see cref="CueTable.Unexplained"/>: a leading cue word that no matched cue explains,
    /// among those training never leaves unexplained.</summary>
    Unexplained,

    /// <summary>(i) any word of the request, values included, unseen in training requests.</summary>
    UnseenWord,

    /// <summary>(i′) as (i), outside the registers only (quoted, numeric, JSON and dotted-path values are not read).</summary>
    UnseenOutsideValues,

    /// <summary>(ii) an unseen word outside the registers that isn't filler. Filler is decided by the training data: a word
    /// is filler when it stands in a frame clause, one that no cue reaches and that holds no operation word.</summary>
    UnseenContentWord,

    /// <summary>(iii-a) an unmatched clause: a clause no cue reaches that holds an operation word (a cue word training never
    /// leaves in such a clause).</summary>
    UnmatchedClause,

    /// <summary>(iii-b) a candidate unknown verb: an unseen word outside the registers that is a variant
    /// (<see cref="WordVariants.IsVariant"/>) of a cue word.</summary>
    UnknownVariant,

    /// <summary>(iii) an unmatched clause or a candidate unknown verb.</summary>
    ClauseOrVariant,
}

/// <summary>Where Rule 3 may apply: to plans only (the expected policy, ph/README.md), or to replies as well.</summary>
public enum Rule3Scope : byte { PlansOnly, PlansAndReplies }

/// <summary>Each definition's evidence in one request: the words that make it fire (empty: it doesn't).</summary>
public sealed record Rule3Finding(IReadOnlyList<string> LooseHeads, IReadOnlyList<string> UnseenWords, IReadOnlyList<string> UnseenOutside,
                                  IReadOnlyList<string> UnseenContent, IReadOnlyList<string> ClauseOperationWords, IReadOnlyList<string> Variants)
{
    public bool Fires(Rule3Definition definition) => definition switch
    {
        Rule3Definition.Unexplained => LooseHeads.Count > 0,
        Rule3Definition.UnseenWord => UnseenWords.Count > 0,
        Rule3Definition.UnseenOutsideValues => UnseenOutside.Count > 0,
        Rule3Definition.UnseenContentWord => UnseenContent.Count > 0,
        Rule3Definition.UnmatchedClause => ClauseOperationWords.Count > 0,
        Rule3Definition.UnknownVariant => Variants.Count > 0,
        Rule3Definition.ClauseOrVariant => ClauseOperationWords.Count > 0 || Variants.Count > 0,
        _ => throw new ArgumentOutOfRangeException(nameof(definition)),
    };
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). Reads each of Rule 3's definitions on a request. Measured here, never enforced: nothing
/// in the engine calls it, and <see cref="Rule3Policy"/> is the helper a later wave's route may call.
/// </summary>
public sealed class Rule3Detector(CueTable table, Rule3Lexicon lexicon)
{
    public static readonly Rule3Definition[] Definitions =
    [
        Rule3Definition.Unexplained, Rule3Definition.UnseenWord, Rule3Definition.UnseenOutsideValues, Rule3Definition.UnseenContentWord,
        Rule3Definition.UnmatchedClause, Rule3Definition.UnknownVariant, Rule3Definition.ClauseOrVariant,
    ];

    /// <summary>The short name a report gives a definition: 0, i, i', ii, iii-a, iii-b, iii.</summary>
    public static string Name(Rule3Definition definition) => definition switch
    {
        Rule3Definition.Unexplained => "0",
        Rule3Definition.UnseenWord => "i",
        Rule3Definition.UnseenOutsideValues => "i'",
        Rule3Definition.UnseenContentWord => "ii",
        Rule3Definition.UnmatchedClause => "iii-a",
        Rule3Definition.UnknownVariant => "iii-b",
        Rule3Definition.ClauseOrVariant => "iii",
        _ => throw new ArgumentOutOfRangeException(nameof(definition)),
    };

    public Rule3Lexicon Lexicon => lexicon;

    public Rule3Finding Read(Reading reading) => Read(reading, lexicon.Analyze(reading));

    public Rule3Finding Read(Reading reading, RequestAnalysis analysis)
    {
        var operationClauses = new HashSet<int>();
        foreach (var w in analysis.Words)
            if (!analysis.Matched(w.Clause) && lexicon.OperationWords.Contains(w.Text)) operationClauses.Add(w.Clause);
        var unseenOutside = new List<string>();
        var content = new List<string>();
        var variants = new List<string>();
        foreach (var w in analysis.Words)
        {
            if (lexicon.Vocabulary.Contains(w.Text)) continue;
            unseenOutside.Add(w.Text);
            if (analysis.Matched(w.Clause) || operationClauses.Contains(w.Clause)) content.Add(w.Text);
            if (lexicon.CueVocabulary.Any(c => WordVariants.IsVariant(w.Text, c))) variants.Add(w.Text);
        }
        var clauseWords = analysis.Words.Where(w => operationClauses.Contains(w.Clause) && lexicon.OperationWords.Contains(w.Text)).Select(w => w.Text);
        return new Rule3Finding(
            table.Unexplained(reading),
            Distinct(analysis.RawWords.Where(w => !lexicon.RawVocabulary.Contains(w))),
            Distinct(unseenOutside), Distinct(content), Distinct(clauseWords), Distinct(variants));
    }

    private static IReadOnlyList<string> Distinct(IEnumerable<string> words) => [.. words.Distinct(StringComparer.Ordinal)];
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). Whether a route that holds a lookup's answer should ask instead, under one definition
/// and one scope. Plans only is the expected policy: on Pass 2's validation split, definition 0 never fires on a plan
/// the lookup gets right but does fire on right questions (W0's measurement), where asking would only swap a correct
/// question for a vaguer one.
/// </summary>
public static class Rule3Policy
{
    /// <summary>Whether the scope lets Rule 3 touch this answer: any answer for PlansAndReplies, an actions plan for PlansOnly.</summary>
    public static bool Applies(Rule3Scope scope, string answer) => scope == Rule3Scope.PlansAndReplies || PlanActions.IsPlan(answer);

    public static bool ShouldAsk(Rule3Finding finding, Rule3Definition definition, Rule3Scope scope, string answer) =>
        finding.Fires(definition) && Applies(scope, answer);
}
