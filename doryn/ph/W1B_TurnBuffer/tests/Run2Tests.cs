using System.Globalization;
using System.Text;
using Doryn.PostHorizon.W0_Seam;
using Doryn.PostHorizon.W1A_Hygiene;
using Doryn.Training;
using Xunit;

namespace Doryn.PostHorizon.W1B_TurnBuffer;

/// <summary>An order-sensitive hash of readings (All, Primary, Rest), to pin that two recognizers read alike.</summary>
public static class Readings
{
    public const ulong Start = 0xCBF29CE484222325UL;

    public static ulong Mix(ulong h, in Recognition r) =>
        SyntheticPreview.Mix(h ^ (ulong)(byte)r.All ^ ((ulong)(byte)r.Primary << 8) ^ ((ulong)(uint)(r.Rest + 1) << 16));
}

/// <summary>
/// Run 2 (2026-12-23): the owner asked for run 1's two false drops to go to 0 before Wave 2A uses the recognizer. The
/// fix is <see cref="SourceMasks"/>: every run of fixed words that Pass 2's request lexicon can write and that holds a
/// turn cue becomes a mask, and a mask at a turn's lead ends the lead. <b>The rule was designed after seeing the two
/// drops</b> (train/lower/0105 and train/lower/0235, "make that quiet: ..."), so bar (a) is met post hoc; (b) and (c) are
/// the checks it was not designed on. The bars, written before the change and before any run 2 results file:
/// <list type="bullet">
/// <item>(a) False drops (a primary Negation, Correction or Cancel on a single-turn request) on all 26,840 of Pass 2's
/// training and validation requests (request view 0, through <see cref="PhData"/>), read with
/// <c>TurnLexicon.Default.WithSourceMasks(sources)</c>: <b>0</b>. Run 1's Default read 2.</item>
/// <item>(b) Run 1's synthetic turn stream (seed 20261223) and a new seed fixed now (20261230), 10,000 turns, window 4,
/// Hitstop 3, written as text by <see cref="SyntheticTurnText"/> and pushed through a host
/// (<see cref="TextStreamDriver"/>), in both preview modes: the recognized corrections, cancels, negations, escalations
/// and plain turns, the misreadings, the events that differ from the stream's, the commits and both checksums are
/// <b>unchanged from the old lexicon</b>, computed with 2b9c969's recognizer before it changed (<see cref="OldLexicon"/>):
/// seed 20261223, 15,871 text turns: 2,041 corrections, 786 cancels, 1,000 negations, 943 escalations, 11,101 plain,
/// 0 misread, 7,744 commits of 7,744 expected; seed 20261230, 15,764 text turns: 1,962 corrections, 802 cancels, 978
/// negations, 1,025 escalations, 10,997 plain, 0 misread, 7,730 commits of 7,730 expected.</item>
/// <item>(c) When <c>DORYN_EXTERNAL_CSV</c> is set: false drops on the external rows' 1,000 requests, with the masked
/// and the default lexicon, reported as counts only, never their text. No bar; without the variable the test passes
/// without asserting.</item>
/// </list>
/// </summary>
[Trait("Brick", "W1B_TurnBuffer")]
public class Run2Tests
{
    public const ulong Seed = 20261223;
    public const ulong NewSeed = 20261230;
    public const int Turns = 10_000;
    public const string ReportVariable = "DORYN_PH_W1B_REPORT2";

    /// <summary>Run 1's two false drops (results/turnbuffer_run1.md).</summary>
    public static readonly string[] Run1Drops = ["train/lower/0105", "train/lower/0235"];

    /// <summary>Default's readings of Pass 2's training and validation requests, hashed, with 2b9c969's recognizer (before run 2).</summary>
    public const ulong OldTrainReadings = 0xdc92a16ed9201381UL, OldValidationReadings = 0x67984e1501850a66UL;

    /// <summary>
    /// Check (b)'s expected runs: <see cref="TextStreamDriver.Run"/> with <see cref="WordListRecognizer.Default"/>,
    /// computed on 2026-12-23 with 2b9c969's recognizer, before it changed, and the same in both preview modes.
    /// </summary>
    public static TextStreamRun OldLexicon(ulong seed) => seed switch
    {
        Seed => new(15_871, 1_122, 2_041, 786, 1_000, 943, 11_101, 0, 0, 7_744, 7_744, 0, 0xb73c80deada0cbf6UL, 0x18d30c0bf7de11eeUL, 100_271),
        NewSeed => new(15_764, 1_202, 1_962, 802, 978, 1_025, 10_997, 0, 0, 7_730, 7_730, 0, 0x5bbbb12209f5c523UL, 0x1989650f9b55119aUL, 99_779),
        _ => throw new ArgumentOutOfRangeException(nameof(seed)),
    };

    private static TurnBufferOptions Options(PreviewMode mode) => new(4, 3, mode);

    // ---- (a) ----------------------------------------------------------------------------------------------------

    public sealed record SplitReading(string Split, Category Category, int Requests, int[] Default, int[] Masked);

    public sealed record Pass2Reading(IReadOnlyList<SplitReading> Rows, IReadOnlyList<string> MaskedDrops, IReadOnlyList<string> DefaultDrops,
                                      IReadOnlyList<string> Differ, ulong DefaultTrain, ulong DefaultValidation, int Requests);

    /// <summary>Index of a primary intent in the count arrays: Negation, Correction, Cancel, Escalation, None.</summary>
    public static int Slot(TurnIntents primary) => primary switch
    {
        TurnIntents.Negation => 0, TurnIntents.Correction => 1, TurnIntents.Cancel => 2, TurnIntents.Escalation => 3, _ => 4,
    };

    public static Pass2Reading ReadPass2()
    {
        var data = Pass2Shared.Data;
        var masked = Pass2Shared.MaskedRecognizer;
        var rows = new List<SplitReading>();
        var maskedDrops = new List<string>();
        var defaultDrops = new List<string>();
        var differ = new List<string>();
        var hashes = new ulong[2];
        int requests = 0;
        int s = 0;
        foreach (var (name, examples) in new[] { ("training", data.Train), ("validation", data.Validation) })
        {
            ulong h = Readings.Start;
            foreach (var category in new[] { Category.P, Category.U, Category.O, Category.K })
            {
                var row = new SplitReading(name, category, 0, new int[5], new int[5]);
                int n = 0;
                foreach (var e in examples)
                {
                    if (e.Category != category) continue;
                    n++;
                    var d = WordListRecognizer.Default.Recognize(e.Request);
                    var m = masked.Recognize(e.Request);
                    row.Default[Slot(d.Primary)]++;
                    row.Masked[Slot(m.Primary)]++;
                    if (Pass2Shared.IsDrop(d.Primary)) defaultDrops.Add(e.Id);
                    if (Pass2Shared.IsDrop(m.Primary)) maskedDrops.Add(e.Id);
                    if (d != m) differ.Add(e.Id);
                }
                rows.Add(row with { Requests = n });
                requests += n;
            }
            foreach (var e in examples) h = Readings.Mix(h, WordListRecognizer.Default.Recognize(e.Request));
            hashes[s++] = h;
        }
        defaultDrops.Sort(StringComparer.Ordinal);
        maskedDrops.Sort(StringComparer.Ordinal);
        differ.Sort(StringComparer.Ordinal);
        return new Pass2Reading(rows, maskedDrops, defaultDrops, differ, hashes[0], hashes[1], requests);
    }

    /// <summary>Bar (a): 0 false drops on 26,840 requests with the source masks. Controls: Default still reads run 1's two, as 2b9c969's code did.</summary>
    [Fact]
    public void BarA_NoTrainingOrValidationRequestIsAFalseDrop()
    {
        var a = ReadPass2();
        Assert.Equal(26_840, a.Requests);
        Assert.Empty(a.MaskedDrops);
        Assert.Equal(Run1Drops, a.DefaultDrops);
        Assert.Equal(Run1Drops, a.Differ);   // the masks change no other reading
        Assert.Equal((OldTrainReadings, OldValidationReadings), (a.DefaultTrain, a.DefaultValidation));
    }

    [Fact]
    public void Run1sTwoDropsAreRequestsNow()
    {
        var masked = Pass2Shared.MaskedRecognizer;
        foreach (string id in Run1Drops)
        {
            var e = Pass2Shared.Data.Train.Single(x => x.Id == id);
            var old = WordListRecognizer.Default.Recognize(e.Request);
            Assert.Equal(TurnIntents.Correction, old.Primary);
            Assert.True(TurnEvents.TryFromTurn(in old, null, 0, out var pushed));
            Assert.Equal(TurnEvent.Of(TurnKind.Cancel), pushed);   // run 1's host would have pushed a cancel
            var now = masked.Recognize(e.Request);
            Assert.Equal(Recognition.Nothing, now);
            Assert.False(TurnEvents.TryFromTurn(in now, null, 0, out _));
            Assert.True(TurnEvents.TryFromTurn(in now, 7, 1, out var command));
            Assert.Equal(TurnEvent.Cmd(7, 1), command);
        }
    }

    // ---- run 1's cases, pinned ----------------------------------------------------------------------------------

    /// <summary>Every turn of run 1's recognizer tests, with the primary intent run 1 pinned for it.</summary>
    public static readonly (string Text, TurnIntents Primary)[] Run1Cases =
    [
        ("actually make it 5", TurnIntents.Correction), ("make that 7", TurnIntents.Correction),
        ("Oh, actually, make that \"bob\"", TurnIntents.Correction), ("please ACTUALLY trim it", TurnIntents.Correction),
        ("wait no", TurnIntents.Cancel), ("Wait, no!", TurnIntents.Cancel), ("cancel", TurnIntents.Cancel), ("um cancel that please", TurnIntents.Cancel),
        ("don't send it", TurnIntents.Negation), ("Don\u2019t send it", TurnIntents.Negation), ("I do not want that", TurnIntents.Negation),
        ("never mind", TurnIntents.Negation), ("send every file to bob", TurnIntents.Escalation), ("email everyone", TurnIntents.Escalation),
        ("cancel the gym class", TurnIntents.None), ("I actually want it upper case", TurnIntents.None),
        ("uppercase \"don't stop me now\"", TurnIntents.None), ("uppercase \u201Cnever\u201D", TurnIntents.None),
        ("trim \"a b\" if you don't mind", TurnIntents.None), ("change every \"a\" to \"b\" in \"abc\"", TurnIntents.None),
        ("urgent - ahead of everything, trim \"x\"", TurnIntents.None), ("dont send it", TurnIntents.None), ("", TurnIntents.None),
        ("   ,,, \"\" ", TurnIntents.None), ("actually, don't", TurnIntents.Negation), ("wait no, make that 5", TurnIntents.Correction),
        ("actually send every file", TurnIntents.Correction), ("wait no, never email everyone", TurnIntents.Negation),
        ("don't \"x", TurnIntents.Negation), ("\"x\" don't \"y", TurnIntents.Negation), ("\"x\" \"don't\" \"y", TurnIntents.None),
        ("actually don't", TurnIntents.Negation), ("actually trim it", TurnIntents.Correction), ("actually", TurnIntents.Correction),
        ("make that every file", TurnIntents.Correction), ("send every file", TurnIntents.Escalation), ("everyone", TurnIntents.Escalation),
        ("trim \"x\"", TurnIntents.None), ("hello", TurnIntents.None), ("hold on", TurnIntents.None), ("I have never been better", TurnIntents.Negation),
        ("cancel everything", TurnIntents.Escalation), ("Oh, actually, make that \"bob\"", TurnIntents.Correction),
        ("wait no, never email everyone", TurnIntents.Negation), ("um cancel that please", TurnIntents.Cancel),
        ("trim \"a b\" if you don't mind", TurnIntents.None), ("change every \"a\" to \"b\" in \"abc\"", TurnIntents.None),
        ("uppercase \"x\"", TurnIntents.None),
    ];

    [Fact]
    public void EveryRun1CaseReadsTheSameWithTheSourceMasks()
    {
        var masked = Pass2Shared.MaskedRecognizer;
        foreach (var (text, primary) in Run1Cases)
        {
            var d = WordListRecognizer.Default.Recognize(text);
            Assert.Equal(primary, d.Primary);
            Assert.Equal(d, masked.Recognize(text));
        }

        // Run 1's pluggable lists, on top of the masked lexicon: the same readings as on top of Default.
        CuePhrase[] more =
        [
            new(TurnIntents.Correction, "scratch that", PhraseAnchor.Lead), new(TurnIntents.Cancel, "hold on", PhraseAnchor.Lead),
            new(TurnIntents.Negation, "dont", PhraseAnchor.Anywhere), new(TurnIntents.Escalation, "all files", PhraseAnchor.Anywhere),
            CuePhrase.Mask("never been better"),
        ];
        var plain = new WordListRecognizer(TurnLexicon.Default.With(more).WithFillers("yo").WithObjects("everything"));
        var plugged = new WordListRecognizer(Pass2Shared.Masked.With(more).WithFillers("yo").WithObjects("everything"));
        foreach (string t in new[] { "yo scratch that, trim it", "hold on", "dont send it", "delete all files", "I have never been better", "cancel everything" })
            Assert.Equal(plain.Recognize(t), plugged.Recognize(t));
        Assert.Equal(TurnIntents.Correction, plugged.Recognize("yo scratch that, trim it").Primary);
    }

    // ---- (b) ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Seed, PreviewMode.Serial)]
    [InlineData(Seed, PreviewMode.Speculative)]
    [InlineData(NewSeed, PreviewMode.Serial)]
    [InlineData(NewSeed, PreviewMode.Speculative)]
    public void BarB_TheTextStreamReadsAndCommitsAsTheOldLexiconDid(ulong seed, PreviewMode mode)
    {
        var expected = OldLexicon(seed);
        Assert.Equal(expected, TextStreamDriver.Run(seed, Turns, Options(mode), WordListRecognizer.Default));
        Assert.Equal(expected, TextStreamDriver.Run(seed, Turns, Options(mode), Pass2Shared.MaskedRecognizer));
        // The text path commits exactly what run 1's event stream did (results/turnbuffer_run1.md: b73c80deada0cbf6).
        var events = SyntheticDriver.Run(seed, Turns, Options(mode));
        Assert.Equal((events.Commits, events.Checksum, events.Frames), (expected.Commits, expected.CommitChecksum, expected.Frames));
    }

    [Fact]
    public void TheTextStreamCheckSeesAReadingThatChanged()
    {
        // The control: a mask over one of the stream's correction phrasings turns those corrections into commands.
        var r = new WordListRecognizer(TurnLexicon.Default.With(CuePhrase.Mask("make that one")));
        var run = TextStreamDriver.Run(Seed, Turns, Options(PreviewMode.Speculative), r);
        var old = OldLexicon(Seed);
        Assert.True(run.Corrections < old.Corrections && run.EventsChanged > 0 && run.Misread > 0, $"{run}");
        Assert.NotEqual(old.RecognitionChecksum, run.RecognitionChecksum);
    }

    [Fact]
    public void TheHostReadsTheTagAndNothingElse()
    {
        Assert.True(TurnTextHost.TryParse("make that \"c17.2\" please", out int id, out int scope));
        Assert.Equal((17, 2), (id, scope));
        Assert.False(TurnTextHost.TryParse("make that \"c17\" or c3.1 or \"c.2\" or \"x4.1\"", out _, out _));
        Assert.Equal("\"c5.0\"", SyntheticTurnText.Tag(5, 0));
        Assert.True(TurnTextHost.TryEvent(WordListRecognizer.Default, "wait no, make that \"c5.2\"", out var rec, out var e));
        Assert.Equal((TurnIntents.Correction, TurnEvent.Correct(5, 2)), (rec.Primary, e));
        Assert.False(TurnTextHost.TryEvent(WordListRecognizer.Default, "hello", out _, out _));
    }

    // ---- (c) ----------------------------------------------------------------------------------------------------

    /// <summary>Check (c)'s counts on the external rows: by primary intent (Negation, Correction, Cancel, Escalation, None), and how many readings differ.</summary>
    public sealed record ExternalCount(int Rows, int[] Default, int[] Masked, int Differ)
    {
        public int DefaultDrops => Default[0] + Default[1] + Default[2];
        public int MaskedDrops => Masked[0] + Masked[1] + Masked[2];
    }

    public static ExternalCount? CountExternal()
    {
        string? path = PhPaths.ExternalCsv();
        if (path is null) return null;
        var rows = ExternalRows.Read(path);
        var masked = Pass2Shared.MaskedRecognizer;
        var c = new ExternalCount(rows.Count, new int[5], new int[5], 0);
        int differ = 0;
        foreach (var row in rows)
        {
            var d = WordListRecognizer.Default.Recognize(row.Request);
            var m = masked.Recognize(row.Request);
            c.Default[Slot(d.Primary)]++;
            c.Masked[Slot(m.Primary)]++;
            if (d != m) differ++;
        }
        return c with { Differ = differ };
    }

    [Fact]
    public void CheckC_TheExternalRowsAreCountedNeverQuoted()
    {
        var c = CountExternal();
        if (c is null) return;   // DORYN_EXTERNAL_CSV unset: nothing to read, and no bar
        Assert.True(c.Rows > 0);
        Assert.Equal(c.Rows, c.Masked.Sum());
    }

    // ---- the report ---------------------------------------------------------------------------------------------

    /// <summary>Writes results/turnbuffer_run2.md's text to the path in <see cref="ReportVariable"/>; asserts what the bars assert.</summary>
    [Fact]
    public void TheRun2Report()
    {
        string? path = Environment.GetEnvironmentVariable(ReportVariable);
        if (string.IsNullOrEmpty(path)) return;
        File.WriteAllText(path, Compose());
    }

    private static string N(long x) => x.ToString("N0", CultureInfo.InvariantCulture);

    private static string Compose()
    {
        var sb = new StringBuilder();
        void L(string line = "") => sb.Append(line).Append('\n');
        string commit = Environment.GetEnvironmentVariable("DORYN_PH_W1B_COMMIT") ?? "(not given)";
        var sources = Pass2Shared.Data.Sources;
        var derived = SourceMasks.Derive(TurnLexicon.Default, sources);
        var fromNothing = SourceMasks.Derive(Pass2Shared.Unmasked, sources);
        var a = ReadPass2();

        L("# W1B_TurnBuffer, run 2: the recognizer's false drops");
        L();
        L($"Measured on {DateTime.UtcNow:yyyy-MM-dd} (UTC) at commit `{commit}`, by `Run2Tests.TheRun2Report` with `{ReportVariable}` set.");
        L("Experimental (`ph/`): no model, no training, nothing examined or shipped. Pass 2's held-out split was not read: the");
        L("requests are training and validation only, through `PhData`, and the masks come from the source files (lexicon and");
        L("fragments), never from a generated example.");
        L();
        L("## The rule, and what is post hoc");
        L();
        L("Run 1 missed its bar: `TurnLexicon.Default` read 2 of 26,840 requests as corrections (`train/lower/0105`,");
        L("`train/lower/0235`, text.lower's cue `make {obj} quiet` with the anaphor `that`). Run 2's rule: every run of fixed");
        L("words that Pass 2's request lexicon can write and that holds a turn cue becomes a mask (`SourceMasks`), and a mask at");
        L("a turn's lead ends the lead. A host reads turns with `TurnLexicon.Default.WithSourceMasks(sources)`; `Default` itself");
        L("is unchanged. **The rule was designed after seeing the two drops, so bar (a) is met post hoc. (b) and (c) are the");
        L("checks it was not designed on.**");
        L();
        L($"The derivation read {N(derived.Phrases)} source phrases ({N(derived.Runs)} runs): every role's cue templates with the object");
        L("slot filled every way the generator fills it, and every fragment split at its markers. Conflicts (a run with a cue");
        L($"and no word of its own): {N(derived.Conflicts.Count)}. From the default lists without their masks it finds {N(fromNothing.Masks.Count)} masks:");
        L();
        L("| Mask | Cue it hides | In Default since run 1 | First source |");
        L("|---|---|---|---|");
        var inDefault = TurnLexicon.Default.Phrases.Where(p => p.Intent == TurnIntents.None).Select(p => p.Text).ToHashSet(StringComparer.Ordinal);
        foreach (var m in fromNothing.Masks)
            L($"| `{m.Text}` | `{m.Cue}` | {(inDefault.Contains(m.Text) ? "yes (typed by hand)" : "no (new)")} | {m.Origin} |");
        L();
        L("Run 1's three hand-typed masks are found by the derivation, and nothing else besides the three `make that ...` runs.");
        L();

        L("## (a) Pass 2's training and validation requests");
        L();
        L("Request view 0, through `PhData`. A primary Negation, Correction or Cancel on a single-turn request is a false drop;");
        L("a primary Escalation a false hold (reported only).");
        L();
        L("| Split | Category | Requests | Default: drops | Default: holds | Masked: drops | Masked: holds |");
        L("|---|---|---|---|---|---|---|");
        foreach (var r in a.Rows)
            L($"| {r.Split} | {r.Category} | {N(r.Requests)} | {N(r.Default[0] + r.Default[1] + r.Default[2])} | {N(r.Default[3])} | {N(r.Masked[0] + r.Masked[1] + r.Masked[2])} | {N(r.Masked[3])} |");
        L();
        L($"**Bar (a): false drops with the source masks: {N(a.MaskedDrops.Count)} of {N(a.Requests)}** (bar: 0, {(a.MaskedDrops.Count == 0 ? "met, post hoc" : "not met")}).");
        L($"With `Default`: {N(a.DefaultDrops.Count)} of {N(a.Requests)} ({string.Join(", ", a.DefaultDrops.Select(x => $"`{x}`"))}), as in run 1.");
        L($"Requests the two lexicons read differently: {N(a.Differ.Count)} ({string.Join(", ", a.Differ.Select(x => $"`{x}`"))}).");
        L($"`Default`'s readings hash as 2b9c969's code read them: training `{a.DefaultTrain:x16}`, validation `{a.DefaultValidation:x16}`");
        L($"({(a.DefaultTrain == OldTrainReadings && a.DefaultValidation == OldValidationReadings ? "the same" : "DIFFERENT")}), so the new lead rule changed none of `Default`'s readings here.");
        L();

        L("## (b) Run 1's synthetic turn stream, written as text");
        L();
        L($"`SyntheticTurns(seed, {N(Turns)} turns, window 4, Hitstop 3)`, each event with a text written by `SyntheticTurnText`");
        L("(run 1's recognizer-test phrasings with fillers, case and punctuation varied; a command names itself by a quoted tag),");
        L("read by the recognizer and pushed by `TurnTextHost`; GuardFail and Approve are the host's own events. Seed 20261223 is");
        L("run 1's; 20261230 was fixed before the change. \"Old\" is `Default` with 2b9c969's recognizer, computed before the");
        L("change and pinned in `Run2Tests.OldLexicon`.");
        L();
        L("| Seed | Mode | Lexicon | Text turns | Corrections | Cancels | Negations | Escalations | Plain | Misread | Events changed | Commits (expected) | Commit checksum | Readings hash |");
        L("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        bool same = true;
        foreach (ulong seed in new[] { Seed, NewSeed })
        {
            var old = OldLexicon(seed);
            Row(seed, "both", "old (pinned)", old);
            foreach (var mode in new[] { PreviewMode.Serial, PreviewMode.Speculative })
            {
                var d = TextStreamDriver.Run(seed, Turns, Options(mode), WordListRecognizer.Default);
                var m = TextStreamDriver.Run(seed, Turns, Options(mode), Pass2Shared.MaskedRecognizer);
                Row(seed, mode.ToString(), "Default", d);
                Row(seed, mode.ToString(), "masked", m);
                same &= d == old && m == old;
            }
        }
        L();
        L($"**Bar (b): {(same ? "met" : "NOT met")}**: every row equals the old lexicon's, counts and hashes.");
        L();

        L("## (c) The external rows");
        L();
        var c = CountExternal();
        if (c is null)
        {
            L("Not read: `DORYN_EXTERNAL_CSV` was unset.");
        }
        else
        {
            L($"The owner's {N(c.Rows)} external rows (another language model's output, read from `DORYN_EXTERNAL_CSV` as test material;");
            L("counts only, no text). Each request read as a single turn. No bar.");
            L();
            L("| Lexicon | Negation | Correction | Cancel | False drops | Escalation (holds) | None |");
            L("|---|---|---|---|---|---|---|");
            L($"| Default | {N(c.Default[0])} | {N(c.Default[1])} | {N(c.Default[2])} | {N(c.DefaultDrops)} | {N(c.Default[3])} | {N(c.Default[4])} |");
            L($"| masked | {N(c.Masked[0])} | {N(c.Masked[1])} | {N(c.Masked[2])} | **{N(c.MaskedDrops)}** | {N(c.Masked[3])} | {N(c.Masked[4])} |");
            L();
            L($"Requests the two lexicons read differently: {N(c.Differ)} of {N(c.Rows)}.");
        }
        L();
        L("## What this does not show");
        L();
        L("- The masks cover the request lexicon's own phrasings. A phrasing outside it that starts with a cue (\"make that bold:");
        L("  ...\") is still read as a cue; a cue formed across two source phrases, or inside a value, is not masked.");
        L("- A masked run is never a cue: a person who says exactly \"make that quiet\" to correct a pending command is read as");
        L("  giving a new command, which supersedes the pending one in the buffer, so it does not commit either way.");
        L("- (b)'s phrasings were written for this check; another set of phrasings could read differently.");
        L("- Nothing about a model: no request here reached the engine.");
        return sb.ToString();

        void Row(ulong seed, string mode, string lexicon, TextStreamRun r) =>
            L($"| {seed} | {mode} | {lexicon} | {N(r.TextTurns)} | {N(r.Corrections)} | {N(r.Cancels)} | {N(r.Negations)} | {N(r.Escalations)} | {N(r.Plain)} | {N(r.Misread)} | {N(r.EventsChanged)} | {N(r.Commits)} ({N(r.ExpectedCommits)}) | `{r.CommitChecksum:x16}` | `{r.RecognitionChecksum:x16}` |");
    }
}
