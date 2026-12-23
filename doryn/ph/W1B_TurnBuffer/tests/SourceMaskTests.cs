using Doryn.PostHorizon.W0_Seam;
using Xunit;

namespace Doryn.PostHorizon.W1B_TurnBuffer;

/// <summary>Pass 2's training and validation data, loaded once for this brick's tests (about 8 seconds), and the lexicon run 2 reads them with.</summary>
public static class Pass2Shared
{
    private static readonly Lazy<PhData> LoadedData = new(() => PhData.Load());
    private static readonly Lazy<TurnLexicon> LoadedMasked = new(() => TurnLexicon.Default.WithSourceMasks(Data.Sources));

    public static PhData Data => LoadedData.Value;

    /// <summary><see cref="TurnLexicon.Default"/> with the masks derived from Pass 2's sources.</summary>
    public static TurnLexicon Masked => LoadedMasked.Value;

    public static WordListRecognizer MaskedRecognizer => new(Masked);

    /// <summary>The default lexicon without its three hand-typed masks: what run 1 would have had without reading data/.</summary>
    public static TurnLexicon Unmasked => new(
        TurnLexicon.Default.Phrases.Where(p => p.Intent != TurnIntents.None), TurnLexicon.Default.Fillers, TurnLexicon.Default.Objects);

    public static bool IsDrop(TurnIntents primary) => primary is TurnIntents.Negation or TurnIntents.Correction or TurnIntents.Cancel;
}

/// <summary>
/// Run 2's rule, tested on made-up phrases (no data) and then on Pass 2's sources: every run of fixed words the request
/// lexicon can write that holds a turn cue becomes a mask (<see cref="SourceMasks"/>), and a mask at a turn's lead ends
/// the lead (<see cref="WordListRecognizer"/>). Each rule has a negative control.
/// </summary>
[Trait("Brick", "W1B_TurnBuffer")]
public class SourceMaskTests
{
    private static SourcePhrase P(string origin, params string[] runs) => new(origin, runs);

    private static string[] Texts(SourceMasks m) => m.Masks.Select(x => x.Text).ToArray();

    // ---- the recognizer: a mask at the lead ends the lead ---------------------------------------------------------

    [Fact]
    public void AMaskAtTheLeadEndsTheLead()
    {
        var r = new WordListRecognizer(TurnLexicon.Default.With(CuePhrase.Mask("make that quiet")));
        Assert.Equal(Recognition.Nothing, r.Recognize("make that quiet: \"x\""));
        Assert.Equal(Recognition.Nothing, r.Recognize("please make that quiet: \"x\""));     // after a filler too
        Assert.Equal(Recognition.Nothing, r.Recognize("Make THAT quiet pronto"));
        // A lead phrase before the mask still counts, and the corrected request starts after it, with the mask's words.
        const string both = "Oh, actually, make that quiet: \"x\"";
        var b = r.Recognize(both);
        Assert.Equal((TurnIntents.Correction, TurnIntents.Correction), (b.All, b.Primary));
        Assert.Equal(", make that quiet: \"x\"", both[b.Rest..]);
        // Controls: what the mask doesn't cover is still a correction.
        Assert.Equal(" 7", "make that 7"[r.Recognize("make that 7").Rest..]);
        Assert.Equal(TurnIntents.Correction, r.Recognize("make that quieter").Primary);
        Assert.Equal(TurnIntents.Correction, r.Recognize("make that \"quiet\"").Primary);     // a quoted value is no word
        Assert.Equal(TurnIntents.Correction, r.Recognize("make that loud").Primary);
        // And without the mask, the request is read as a correction (run 1's false drop).
        Assert.Equal(TurnIntents.Correction, WordListRecognizer.Default.Recognize("make that quiet: \"x\"").Primary);
    }

    [Fact]
    public void DefaultReadsAsInRun1BecauseNoneOfItsMasksCanStartALead()
    {
        // The lead now stops at a mask. That changes nothing for Default: each of its masks starts with a word that is
        // neither a filler nor the first word of a lead or alone phrase, where run 1's lead loop stopped anyway.
        var d = TurnLexicon.Default;
        var leadFirst = d.Phrases.Where(p => p.Intent != TurnIntents.None && p.Anchor != PhraseAnchor.Anywhere).Select(p => p.Text.Split(' ')[0]).ToHashSet();
        var masks = d.Phrases.Where(p => p.Intent == TurnIntents.None).ToList();
        Assert.Equal(3, masks.Count);
        foreach (var m in masks)
        {
            string first = m.Text.Split(' ')[0];
            Assert.DoesNotContain(first, d.Fillers);
            Assert.DoesNotContain(first, leadFirst);
        }
    }

    // ---- the derivation -----------------------------------------------------------------------------------------

    [Fact]
    public void ARunWithACueBecomesAMaskOfTheWholeRunAndOnlyThen()
    {
        var m = SourceMasks.Derive(Pass2Shared.Unmasked, new[]
        {
            P("t1", "make that quiet"), P("t2", " - ahead of everything, "), P("t3", "Make THAT Loud", " in "),
            P("control: the object is a phrase and a value", "make the text", " quiet"),
            P("control: whole words only", "whenever free,"), P("control: no cue", "please", " now"),
        });
        Assert.Equal(new[] { "ahead of everything", "make that loud", "make that quiet" }, Texts(m));
        Assert.Empty(m.Conflicts);
        Assert.Equal((6, 9), (m.Phrases, m.Runs));
        Assert.Equal(("make that", "t1", 1), (m.Masks[2].Cue, m.Masks[2].Origin, m.Masks[2].Origins));
        Assert.Equal("everything", m.Masks[0].Cue);
    }

    [Fact]
    public void ALeadCueInsideARunIsFoundBecauseARunsPlaceInARequestVaries()
    {
        var m = SourceMasks.Derive(TurnLexicon.Default, new[] { P("t", "i actually need"), P("t", "go on, cancel the gym class"), P("control", "i need") });
        Assert.Equal(new[] { "go on cancel the gym class", "i actually need" }, Texts(m));
    }

    [Fact]
    public void ARunOfCueWordsFillersAndObjectsIsAConflictNotAMask()
    {
        var m = SourceMasks.Derive(TurnLexicon.Default, new[] { P("a", "please cancel it"), P("b", "never"), P("c", "um, wait no"), P("d", "Never!") });
        Assert.Empty(m.Masks);
        Assert.Equal(new[] { "never", "please cancel it", "um wait no" }, m.Conflicts.Select(c => c.Run).ToArray());
        Assert.Equal("b", m.Conflicts[0].Origin);
        var ex = Assert.Throws<InvalidOperationException>(() => m.ToLexicon());
        Assert.Contains("'never'", ex.Message);

        // Control: a run with a word of its own is a mask, and the lexicon keeps the cue for every other turn.
        var ok = SourceMasks.Derive(TurnLexicon.Default, new[] { P("e", "never been better"), P("f", "cancel the gym class") });
        Assert.Equal(new[] { "cancel the gym class", "never been better" }, Texts(ok));
        Assert.Empty(ok.Conflicts);
        var r = new WordListRecognizer(ok.ToLexicon());
        Assert.Equal(TurnIntents.None, r.Recognize("I have never been better").Primary);
        Assert.Equal(TurnIntents.Negation, WordListRecognizer.Default.Recognize("I have never been better").Primary);
        Assert.Equal(TurnIntents.Negation, r.Recognize("never mind").Primary);
        Assert.Equal(TurnIntents.Cancel, r.Recognize("um cancel that please").Primary);
    }

    [Fact]
    public void AMaskIsDerivedOnceAndNotForWhatTheLexiconAlreadyMasks()
    {
        var m = SourceMasks.Derive(TurnLexicon.Default, new[]
        {
            P("x", " if you don't mind"), P("w", "so trim it if you don't mind"), P("y", "make that quiet"), P("z", "Make that quiet"),
        });
        Assert.Equal(new[] { "make that quiet" }, Texts(m));
        Assert.Equal(("y", 2), (m.Masks[0].Origin, m.Masks[0].Origins));
        Assert.Equal(TurnLexicon.Default.Phrases.Count + 1, m.ToLexicon().Phrases.Count);
    }

    [Fact]
    public void FragmentsSplitAtTheirMarkers()
    {
        Assert.Equal(new[] { "here is ", ": ", ". " }, SourceMasks.SplitAtMarkers("here is {objp}: {val}. {S1:ana}{REST}{close}"));
        Assert.Equal(new[] { " - ahead of everything, " }, SourceMasks.SplitAtMarkers(" - ahead of everything, "));
        Assert.Equal(new[] { "a", "b" }, SourceMasks.SplitAtMarkers("{open}a{x}b"));
        Assert.Equal(new[] { "a {b" }, SourceMasks.SplitAtMarkers("a {b"));     // an unclosed brace is text
        Assert.Equal(new[] { "make", "that", "all", "caps" }, SourceMasks.Words("Make THAT, all-caps"));
    }

    // ---- on Pass 2's sources ------------------------------------------------------------------------------------

    [Fact]
    public void PhrasesFillTheObjectSlotEveryWayTheGeneratorDoes()
    {
        var phrases = SourceMasks.PhrasesOf(Pass2Shared.Data.Sources);
        List<IReadOnlyList<string>> Of(string cue) =>
            phrases.Where(p => p.Origin.StartsWith($"role text.lower, cue '{cue}'", StringComparison.Ordinal)).Select(p => p.Runs).ToList();
        var quiet = Of("make {obj} quiet");
        Assert.Contains(quiet, r => r.SequenceEqual(new[] { "make ", " quiet" }));              // bare: a value
        Assert.Contains(quiet, r => r.SequenceEqual(new[] { "make the text", " quiet" }));      // full: a phrase, then a value
        Assert.Contains(quiet, r => r.SequenceEqual(new[] { "make that quiet" }));              // ana: an anaphor
        Assert.Contains(quiet, r => r.SequenceEqual(new[] { "make the result quiet" }));        // a later step's anaphor
        Assert.Contains(quiet, r => r.SequenceEqual(new[] { "make the text quiet" }));          // objp: the phrase alone
        var split = phrases.Where(p => p.Origin.StartsWith("role text.split, cue 'split {obj} on {sep}'", StringComparison.Ordinal)).ToList();
        Assert.Contains(split, p => p.Runs.SequenceEqual(new[] { "split ", " on commas" }));   // a separator by its name
        Assert.Contains(phrases, p => p.Origin.StartsWith("fragment closers[", StringComparison.Ordinal) && p.Runs.SequenceEqual(new[] { " if you don't mind" }));
        Assert.True(SourceMasks.IsObjectWordPool("p2.anaphors.value") && SourceMasks.IsObjectWordPool("objp.text") && !SourceMasks.IsObjectWordPool("openers"));
    }

    /// <summary>
    /// The falsification of the derivation: from the default lists without their masks, it finds exactly run 1's three
    /// hand-typed masks (found by reading data/ before run 1) and the three "make that ..." runs of text.upper and
    /// text.lower, and nothing else; from Default, only the three new ones. No run of Pass 2's sources conflicts.
    /// </summary>
    [Fact]
    public void FromPass2sSourcesTheDerivationFindsRun1sMasksAndTheMakeThatRuns()
    {
        var sources = Pass2Shared.Data.Sources;
        var all = SourceMasks.Derive(Pass2Shared.Unmasked, sources);
        Assert.Equal(new[] { "ahead of everything", "change every", "if you don't mind", "make that all caps", "make that loud", "make that quiet" }, Texts(all));
        Assert.Empty(all.Conflicts);
        var added = SourceMasks.Derive(TurnLexicon.Default, sources);
        Assert.Equal(new[] { "make that all caps", "make that loud", "make that quiet" }, Texts(added));
        Assert.Empty(added.Conflicts);
        Assert.Equal(TurnLexicon.Default.Phrases.Count + 3, Pass2Shared.Masked.Phrases.Count);
        Assert.True(added.Phrases > 80_000 && added.Runs > added.Phrases, $"{added.Phrases} phrases, {added.Runs} runs");
    }
}
