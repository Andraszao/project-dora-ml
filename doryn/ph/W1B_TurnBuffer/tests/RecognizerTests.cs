using Xunit;

namespace Doryn.PostHorizon.W1B_TurnBuffer;

[Trait("Brick", "W1B_TurnBuffer")]
public class RecognizerTests
{
    private static Recognition Read(string text) => WordListRecognizer.Default.Recognize(text);

    [Theory]
    [InlineData("actually make it 5", TurnIntents.Correction, " make it 5")]
    [InlineData("make that 7", TurnIntents.Correction, " 7")]
    [InlineData("Oh, actually, make that \"bob\"", TurnIntents.Correction, " \"bob\"")]
    [InlineData("please ACTUALLY trim it", TurnIntents.Correction, " trim it")]
    [InlineData("wait no", TurnIntents.Cancel, null)]
    [InlineData("Wait, no!", TurnIntents.Cancel, null)]
    [InlineData("cancel", TurnIntents.Cancel, null)]
    [InlineData("um cancel that please", TurnIntents.Cancel, null)]
    [InlineData("don't send it", TurnIntents.Negation, null)]
    [InlineData("Don\u2019t send it", TurnIntents.Negation, null)]
    [InlineData("I do not want that", TurnIntents.Negation, null)]
    [InlineData("never mind", TurnIntents.Negation, null)]
    [InlineData("send every file to bob", TurnIntents.Escalation, null)]
    [InlineData("email everyone", TurnIntents.Escalation, null)]
    public void TheCardsWordsAreRecognized(string text, TurnIntents primary, string? rest)
    {
        var r = Read(text);
        Assert.Equal(primary, r.Primary);
        Assert.True(r.Has(primary));
        if (rest is null) Assert.Equal(-1, r.Rest);
        else Assert.Equal(rest, text[r.Rest..]);
    }

    [Theory]
    [InlineData("cancel the gym class")]                         // "cancel" counts only alone: here it is a command
    [InlineData("I actually want it upper case")]                // "actually" counts only at the start
    [InlineData("uppercase \"don't stop me now\"")]               // a quoted value is not a cue
    [InlineData("uppercase \u201Cnever\u201D")]
    [InlineData("trim \"a b\" if you don't mind")]                // a masked idiom
    [InlineData("change every \"a\" to \"b\" in \"abc\"")]        // text.replace's own cue
    [InlineData("urgent - ahead of everything, trim \"x\"")]
    [InlineData("dont send it")]                                 // not in the default lists (W2A may add it)
    [InlineData("")]
    [InlineData("   ,,, \"\" ")]
    public void OtherTurnsAreNotCues(string text) => Assert.Equal(Recognition.Nothing, Read(text));

    [Fact]
    public void ThePrimaryIntentFollowsThePrecedence()
    {
        var both = Read("actually, don't");
        Assert.Equal((TurnIntents.Negation, TurnIntents.Negation | TurnIntents.Correction), (both.Primary, both.All));
        var correction = Read("wait no, make that 5");
        Assert.Equal((TurnIntents.Correction, TurnIntents.Correction | TurnIntents.Cancel), (correction.Primary, correction.All));
        Assert.Equal(" 5", "wait no, make that 5"[correction.Rest..]);
        var widened = Read("actually send every file");
        Assert.Equal((TurnIntents.Correction, TurnIntents.Correction | TurnIntents.Escalation), (widened.Primary, widened.All));
        var held = Read("wait no, never email everyone");
        Assert.Equal(TurnIntents.Negation, held.Primary);
        Assert.Equal(TurnIntents.Cancel | TurnIntents.Negation | TurnIntents.Escalation, held.All);
    }

    [Fact]
    public void AnUnpairedQuoteHidesNothing()
    {
        Assert.Equal(TurnIntents.Negation, Read("don't \"x").Primary);
        Assert.Equal(TurnIntents.Negation, Read("\"x\" don't \"y").Primary);
        Assert.Equal(TurnIntents.None, Read("\"x\" \"don't\" \"y").Primary);
    }

    [Fact]
    public void TheWordListsArePluggable()
    {
        var lexicon = TurnLexicon.Default.With(
                new CuePhrase(TurnIntents.Correction, "scratch that", PhraseAnchor.Lead),
                new CuePhrase(TurnIntents.Cancel, "hold on", PhraseAnchor.Lead),
                new CuePhrase(TurnIntents.Negation, "dont", PhraseAnchor.Anywhere),
                new CuePhrase(TurnIntents.Escalation, "all files", PhraseAnchor.Anywhere),
                CuePhrase.Mask("never been better"))
            .WithFillers("yo")
            .WithObjects("everything");
        var r = new WordListRecognizer(lexicon);
        Assert.Equal(TurnIntents.Correction, r.Recognize("yo scratch that, trim it").Primary);
        Assert.Equal(TurnIntents.Cancel, r.Recognize("hold on").Primary);
        Assert.Equal(TurnIntents.Negation, r.Recognize("dont send it").Primary);
        Assert.Equal(TurnIntents.Escalation, r.Recognize("delete all files").Primary);
        Assert.Equal(TurnIntents.None, r.Recognize("I have never been better").Primary);
        Assert.Equal(TurnIntents.Cancel, r.Recognize("cancel everything").Primary);
        // The default is unchanged.
        Assert.Equal(TurnIntents.None, Read("hold on").Primary);
        Assert.Equal(TurnIntents.Escalation, Read("cancel everything").Primary);
        Assert.Equal(TurnIntents.Negation, Read("I have never been better").Primary);
    }

    [Fact]
    public void AListEntryNotInNormalFormIsRefusedNeverRepaired()
    {
        var d = TurnLexicon.Default;
        Assert.Throws<ArgumentException>(() => d.With(new CuePhrase(TurnIntents.Cancel, "Stop", PhraseAnchor.Lead)));
        Assert.Throws<ArgumentException>(() => d.With(new CuePhrase(TurnIntents.Cancel, "stop  it", PhraseAnchor.Lead)));
        Assert.Throws<ArgumentException>(() => d.With(new CuePhrase(TurnIntents.Cancel, " stop", PhraseAnchor.Lead)));
        Assert.Throws<ArgumentException>(() => d.With(new CuePhrase(TurnIntents.Cancel, "stop!", PhraseAnchor.Lead)));
        Assert.Throws<ArgumentException>(() => d.With(new CuePhrase(TurnIntents.Negation, "don\u2019t", PhraseAnchor.Anywhere)));
        Assert.Throws<ArgumentException>(() => d.With(new CuePhrase(TurnIntents.Cancel, "", PhraseAnchor.Lead)));
        Assert.Throws<ArgumentException>(() => d.With(new CuePhrase(TurnIntents.Cancel, "never", PhraseAnchor.Lead)));   // listed twice
        Assert.Throws<ArgumentException>(() => d.With(new CuePhrase(TurnIntents.Cancel | TurnIntents.Negation, "stop", PhraseAnchor.Lead)));
        Assert.Throws<ArgumentException>(() => d.With(new CuePhrase(TurnIntents.None, "stop", PhraseAnchor.Lead)));
        Assert.Throws<ArgumentException>(() => d.With(new CuePhrase(TurnIntents.Cancel, "stop", (PhraseAnchor)9)));
        Assert.Throws<ArgumentException>(() => d.WithFillers("two words"));
        Assert.Throws<ArgumentException>(() => d.WithFillers("oh"));
        Assert.Throws<ArgumentException>(() => d.WithObjects("It"));
    }

    [Fact]
    public void ReadingATurnAllocatesNothing()
    {
        string[] turns =
        {
            "Oh, actually, make that \"bob\"", "Don\u2019t send it", "wait no, never email everyone", "um cancel that please",
            "trim \"a b\" if you don't mind", "change every \"a\" to \"b\" in \"abc\"", "uppercase \"x\"", "",
        };
        var r = WordListRecognizer.Default;
        int sum = 0;
        foreach (var t in turns) sum += (int)r.Recognize(t).All;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int k = 0; k < 1_000; k++)
            foreach (var t in turns) sum += (int)r.Recognize(t).All;
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.True(sum > 0);
    }

    [Fact]
    public void ATurnBecomesTheEventItSays()
    {
        static TurnEvent Of(string text, int? command)
        {
            var r = WordListRecognizer.Default.Recognize(text);
            Assert.True(TurnEvents.TryFromTurn(in r, command, 2, out var e));
            return e;
        }
        Assert.Equal(TurnEvent.Of(TurnKind.Negation), Of("actually don't", 5));
        Assert.Equal(TurnEvent.Correct(5, 2), Of("actually trim it", 5));
        Assert.Equal(TurnEvent.Of(TurnKind.Cancel), Of("actually", null));
        Assert.Equal(TurnEvent.Correct(5, 2, TurnFlags.NeedsApproval), Of("make that every file", 5));
        Assert.Equal(TurnEvent.Of(TurnKind.Cancel), Of("wait no", 5));
        Assert.Equal(TurnEvent.Cmd(6, 2, TurnFlags.NeedsApproval), Of("send every file", 6));
        Assert.Equal(TurnEvent.Of(TurnKind.Escalate), Of("everyone", null));
        Assert.Equal(TurnEvent.Cmd(7, 2), Of("trim \"x\"", 7));
        var none = WordListRecognizer.Default.Recognize("hello");
        Assert.False(TurnEvents.TryFromTurn(in none, null, 0, out _));
        Assert.Throws<ArgumentException>(() => TurnEvent.Of(TurnKind.Command));
    }
}
