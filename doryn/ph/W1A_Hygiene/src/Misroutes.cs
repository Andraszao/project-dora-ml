using Doryn.PostHorizon.W0_Seam;
using Doryn.Training;

namespace Doryn.PostHorizon.W1A_Hygiene;

/// <summary>
/// Why a sure lookup answer has the wrong actions. The labels are checked in this order and the first that holds is
/// the label; the card's <c>unknown_second_verb</c> splits into <see cref="MisspelledCueWord"/> and
/// <see cref="InflectedCueWord"/>, because the unknown word is not always a verb (a misspelled noun names an
/// operation too). The definitions were written after the 18 external rows had been read, so they describe those rows;
/// they were not chosen in advance.
/// </summary>
public enum MisrouteLabel
{
    /// <summary>A negation word (<see cref="Misroutes.NegationWords"/>) with a cue word among the next three words of
    /// its clause: the request says not to do something.</summary>
    Negation,

    /// <summary>The reading cues a role whose action the gold plan doesn't use (or that has none), so the lookup's key
    /// names an operation the request doesn't ask for.</summary>
    SpuriousCue,

    /// <summary>A gold step's action has no cued role, and the request holds a word unseen in training (outside the
    /// registers) that is a misspelling (<see cref="WordVariants.IsMisspelling"/>) of a word of that action's cues.</summary>
    MisspelledCueWord,

    /// <summary>A gold step's action has no cued role, and the request holds an unseen word that is an inflection of one
    /// of that action's cue heads (the leading word of one of its cues).</summary>
    InflectedCueWord,

    /// <summary>A gold step's action has no cued role, and neither of the two above holds: the operation is asked for in
    /// words training knows, in a phrasing no cue of its role matches (another cue's words, a cue's head without the
    /// rest of the cue, an object left implicit).</summary>
    UnknownCueSynonym,

    /// <summary>None of the above: every gold action is cued and every cued role is in the gold plan (an order or a
    /// count the key doesn't carry).</summary>
    Other,
}

/// <summary>EXPERIMENTAL (ph/README.md). Labels a wrong sure lookup answer (see <see cref="MisrouteLabel"/>).</summary>
public static class Misroutes
{
    /// <summary>The negation words: a closed list, since training holds no negated request to learn one from.</summary>
    public static readonly string[] NegationWords = ["not", "no", "never", "don't", "dont", "without", "except", "skip"];

    public static string Name(MisrouteLabel label) => label switch
    {
        MisrouteLabel.Negation => "negation",
        MisrouteLabel.SpuriousCue => "spurious_cue",
        MisrouteLabel.MisspelledCueWord => "misspelled_cue_word",
        MisrouteLabel.InflectedCueWord => "inflected_cue_word",
        MisrouteLabel.UnknownCueSynonym => "unknown_cue_synonym",
        MisrouteLabel.Other => "other",
        _ => throw new ArgumentOutOfRangeException(nameof(label)),
    };

    /// <summary>The label of a request whose gold plan has <paramref name="gold"/>'s actions, read by
    /// <paramref name="reading"/> and analysed by <paramref name="lexicon"/> over <paramref name="sources"/>' roles.</summary>
    public static MisrouteLabel Classify(DataSources sources, Rule3Lexicon lexicon, Reading reading, IReadOnlyList<string> gold)
    {
        var analysis = lexicon.Analyze(reading);
        var words = analysis.Words;
        for (int i = 0; i < words.Count; i++)
        {
            if (!NegationWords.Contains(words[i].Text, StringComparer.Ordinal)) continue;
            for (int j = i + 1; j < words.Count && j <= i + 3 && words[j].Clause == words[i].Clause; j++)
                if (lexicon.CueVocabulary.Contains(words[j].Text)) return MisrouteLabel.Negation;
        }
        var cuedActions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, role) in reading.Cued)
        {
            string? action = sources.Roles[role].Action;
            if (action is null || !gold.Contains(action, StringComparer.Ordinal)) return MisrouteLabel.SpuriousCue;
            cuedActions.Add(action);
        }
        var missed = sources.Roles.Values.Where(r => r.Action is not null && gold.Contains(r.Action, StringComparer.Ordinal) && !cuedActions.Contains(r.Action))
            .Select(r => r.Name).ToList();
        if (missed.Count == 0) return MisrouteLabel.Other;
        var unseen = words.Select(w => w.Text).Where(w => !lexicon.Vocabulary.Contains(w)).Distinct(StringComparer.Ordinal).ToList();
        if (unseen.Any(w => missed.Any(role => lexicon.RoleWords[role].Any(c => WordVariants.IsMisspelling(w, c)))))
            return MisrouteLabel.MisspelledCueWord;
        if (unseen.Any(w => missed.Any(role => lexicon.RoleHeads[role].Any(h => WordVariants.IsInflection(w, h)))))
            return MisrouteLabel.InflectedCueWord;
        return MisrouteLabel.UnknownCueSynonym;
    }
}
