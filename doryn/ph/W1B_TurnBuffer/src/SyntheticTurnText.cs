using Doryn.Tensors;

namespace Doryn.PostHorizon.W1B_TurnBuffer;

/// <summary>What a text turn of <see cref="SyntheticTurnText"/> was written to say.</summary>
public enum TurnTextKind : byte
{
    /// <summary>A plain command: no cue.</summary>
    Command,

    /// <summary>A command whose scope widened ("send every file ..."): an escalation.</summary>
    Escalated,

    /// <summary>A correction to another command: "actually, ...", "make that ...".</summary>
    Correction,

    /// <summary>"don't", "never mind", "do not ...".</summary>
    Negation,

    /// <summary>"wait no", "cancel that".</summary>
    Cancel,
}

/// <summary>
/// Writes the events of a <see cref="SyntheticTurns"/> stream as the text turns a person would type, so that a stream
/// can run through a recognizer and a host instead of straight into the buffer (run 2's check (b)). Seeded, with its own
/// generator: the stream's events are the same as without it. A command carries its id and scope as a quoted tag,
/// <c>"c17.2"</c>, which the recognizer skips as a value and <see cref="TurnTextHost"/> reads. The phrasings are those of
/// run 1's recognizer tests, with fillers, case, punctuation and typographic apostrophes varied; GuardFail and Approve
/// are the host's own events and have no text.
/// </summary>
public sealed class SyntheticTurnText
{
    private const ulong Salt = 0x7E47_2026_1223_0B1BUL;

    private static readonly string[] Fillers = ["", "", "", "oh, ", "um ", "sorry, ", "no, ", "hmm, ", "okay, ", "wait, ", "Oh, ", "uh ", "hey, ", "please "];

    private static readonly string[] Openers = ["", "", "please ", "can you ", "ok, ", "hey, ", "now ", "Please "];

    private static readonly string[] Verbs =
    [
        "uppercase", "lowercase", "trim", "sort", "reverse", "count the words in", "save", "copy", "archive", "rename", "print",
        "summarize", "translate", "tag", "make it loud:", "make it quiet:", "title-case", "send", "email", "file",
    ];

    private static readonly string[] Objects = ["", "", "the text ", "the file ", "this: ", "my note "];

    private static readonly string[] Closers = ["", "", " now", " please", ", thanks", " for me"];

    private static readonly string[] Escalated =
    [
        "send every file in {0}", "email everyone {0}", "delete everything in {0}", "archive every note in {0}",
        "share {0} with everyone", "back up everything under {0}",
    ];

    private static readonly string[] Corrections =
    [
        "{f}actually, {c}", "{f}actually {c}", "{f}ACTUALLY, {c}", "{f}Actually: {c}", "{f}make that {t}", "{f}make that {t} instead",
        "{f}make that {t} please", "{f}make that one {t}", "{f}actually, make that {t}", "wait no, make that {t}",
        "no, actually, {c}", "Oh, actually, make that {t}",
    ];

    private static readonly string[] Negations =
    [
        "don't", "don't do that", "Don\u2019t send it", "no, don't", "never mind", "do not do that", "I do not want that",
        "please don't", "actually, don't", "oh never mind", "DON'T", "no no, don't do it",
    ];

    private static readonly string[] Cancels =
    [
        "wait no", "Wait, no!", "cancel", "cancel that", "um cancel that please", "oh wait no", "Cancel it.", "sorry, cancel this",
        "cancel now", "no, wait no", "okay cancel it",
    ];

    private readonly SplitMix64 _rng;

    public SyntheticTurnText(ulong seed) => _rng = new SplitMix64(seed ^ Salt);

    /// <summary>The quoted tag that names a command to <see cref="TurnTextHost"/>.</summary>
    public static string Tag(int id, int scope) => $"\"c{id}.{scope}\"";

    /// <summary>
    /// The text of one event and what it was written to say; false for an event that has no text (GuardFail, Approve,
    /// Escalate: the host pushes those itself).
    /// </summary>
    public bool TryRender(in TurnEvent e, out string text, out TurnTextKind kind)
    {
        switch (e.Kind)
        {
            case TurnKind.Command:
                kind = e.NeedsApproval ? TurnTextKind.Escalated : TurnTextKind.Command;
                text = e.NeedsApproval ? EscalatedCommand(e.Command, e.Scope) : Command(e.Command, e.Scope);
                return true;
            case TurnKind.Correction:
                kind = TurnTextKind.Correction;
                string c = e.NeedsApproval ? EscalatedCommand(e.Command, e.Scope) : Command(e.Command, e.Scope);
                text = Pick(Corrections).Replace("{f}", Pick(Fillers), StringComparison.Ordinal)
                    .Replace("{t}", e.NeedsApproval ? c : Tag(e.Command, e.Scope), StringComparison.Ordinal)
                    .Replace("{c}", c, StringComparison.Ordinal);
                return true;
            case TurnKind.Negation:
                kind = TurnTextKind.Negation;
                text = Pick(Negations);
                return true;
            case TurnKind.Cancel:
                kind = TurnTextKind.Cancel;
                text = Pick(Cancels);
                return true;
            default:
                kind = default;
                text = "";
                return false;
        }
    }

    private string Command(int id, int scope) => Pick(Openers) + Pick(Verbs) + " " + Pick(Objects) + Tag(id, scope) + Pick(Closers);

    private string EscalatedCommand(int id, int scope) => Pick(Openers) + string.Format(System.Globalization.CultureInfo.InvariantCulture, Pick(Escalated), Tag(id, scope));

    private string Pick(string[] list) => list[_rng.NextInt(list.Length)];

    /// <summary>The reading each kind should get: its primary intent.</summary>
    public static TurnIntents Expected(TurnTextKind kind) => kind switch
    {
        TurnTextKind.Escalated => TurnIntents.Escalation,
        TurnTextKind.Correction => TurnIntents.Correction,
        TurnTextKind.Negation => TurnIntents.Negation,
        TurnTextKind.Cancel => TurnIntents.Cancel,
        _ => TurnIntents.None,
    };
}

/// <summary>The host side of a text turn: the command it names, and the event the host pushes for it.</summary>
public static class TurnTextHost
{
    /// <summary>The first quoted tag <c>"c&lt;id&gt;.&lt;scope&gt;"</c> in <paramref name="text"/>; false when there is none.</summary>
    public static bool TryParse(ReadOnlySpan<char> text, out int id, out int scope)
    {
        for (int i = 0; i + 1 < text.Length; i++)
        {
            if (text[i] != '"' || text[i + 1] != 'c') continue;
            int k = i + 2;
            int a = Digits(text, ref k);
            if (a < 0 || k >= text.Length || text[k] != '.') continue;
            k++;
            int b = Digits(text, ref k);
            if (b < 0 || k >= text.Length || text[k] != '"') continue;
            (id, scope) = (a, b);
            return true;
        }
        (id, scope) = (0, 0);
        return false;
    }

    private static int Digits(ReadOnlySpan<char> text, ref int k)
    {
        int start = k, v = 0;
        while (k < text.Length && k - start < 6 && text[k] is >= '0' and <= '9') v = v * 10 + (text[k++] - '0');
        return k > start ? v : -1;
    }

    /// <summary>
    /// What a host pushes for one turn: the recognizer reads it, the command comes from the corrected part for a
    /// correction (<see cref="Recognition.Rest"/>) and from the whole turn otherwise, and <see cref="TurnEvents.TryFromTurn"/>
    /// makes the event. False when there is nothing to push.
    /// </summary>
    public static bool TryEvent(ITurnRecognizer recognizer, string text, out Recognition r, out TurnEvent e)
    {
        r = recognizer.Recognize(text);
        ReadOnlySpan<char> span = r.Primary == TurnIntents.Correction && r.Rest >= 0 ? text.AsSpan(r.Rest) : text;
        bool has = TryParse(span, out int id, out int scope);
        return TurnEvents.TryFromTurn(in r, has ? id : null, scope, out e);
    }
}

/// <summary>What one text run of a synthetic stream gave: how the recognizer read the turns, and what the buffer did.</summary>
public readonly record struct TextStreamRun(
    long TextTurns, long HostEvents, long Corrections, long Cancels, long Negations, long Escalations, long Plain,
    long Misread, long EventsChanged, long Commits, long ExpectedCommits, long OutsideActive, ulong CommitChecksum,
    ulong RecognitionChecksum, int Frames);

/// <summary>Runs a synthetic stream as text: each event with a text is written, read by a recognizer and pushed by the host.</summary>
public static class TextStreamDriver
{
    public static TextStreamRun Run(ulong seed, int turns, TurnBufferOptions options, ITurnRecognizer recognizer)
    {
        var stream = new SyntheticTurns(seed, turns, options.CancelWindow, options.Hitstop);
        var text = new SyntheticTurnText(seed);
        var effects = new CountingEffects();
        var buffer = new TurnRingBuffer(options, new SyntheticPreview(), effects);
        Span<TurnEvent> events = stackalloc TurnEvent[4];
        long textTurns = 0, host = 0, cor = 0, can = 0, neg = 0, esc = 0, plain = 0, misread = 0, changed = 0;
        ulong h = 0xCBF29CE484222325UL;
        int frames = 0;
        while (!stream.Done)
        {
            int n = stream.Next(events);
            for (int i = 0; i < n; i++)
            {
                if (!text.TryRender(in events[i], out string turn, out var kind))
                {
                    host++;
                    buffer.Push(in events[i]);
                    continue;
                }
                textTurns++;
                bool push = TurnTextHost.TryEvent(recognizer, turn, out var r, out var e);
                switch (r.Primary)
                {
                    case TurnIntents.Correction: cor++; break;
                    case TurnIntents.Cancel: can++; break;
                    case TurnIntents.Negation: neg++; break;
                    case TurnIntents.Escalation: esc++; break;
                    default: plain++; break;
                }
                if (r.Primary != SyntheticTurnText.Expected(kind)) misread++;
                if (!push || e != events[i]) changed++;
                h = SyntheticPreview.Mix(h ^ (ulong)(byte)r.All ^ ((ulong)(byte)r.Primary << 8) ^ ((ulong)(uint)(r.Rest + 1) << 16));
                if (push) buffer.Push(in e);
            }
            buffer.Tick();
            frames++;
        }
        while (buffer.Phase != TurnPhase.Idle)
        {
            buffer.Tick();
            frames++;
        }
        return new TextStreamRun(textTurns, host, cor, can, neg, esc, plain, misread, changed, effects.Commits, stream.ExpectedCommits,
                                 effects.OutsideActive, effects.Checksum, h, frames);
    }
}
