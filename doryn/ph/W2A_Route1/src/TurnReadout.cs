using System.Text;
using Doryn.PostHorizon.W1B_TurnBuffer;
using Doryn.Tensors;

namespace Doryn.PostHorizon.W2A_Route1;

/// <summary>
/// Route 1 as the turn buffer's preview: command <c>c</c> (1 to <see cref="SyntheticTurns.Commands"/>) is request
/// <c>c - 1</c> of a fixed list, previewed by asking the route. A preview's work is one unit for examining the answer
/// plus one unit for each UTF-8 byte the decoder produced. Pure only over a route without a cache and with a pure
/// decoder (a script), which is how the readout builds it.
/// </summary>
public sealed class RoutePreview(Route1 route, IReadOnlyList<string> requests) : ITurnPreview
{
    public int Preview(in TurnCommand command, out PreviewState state)
    {
        var answer = route.Answer(requests[command.Id - 1]);
        ulong h = 0xCBF29CE484222325UL;
        foreach (byte b in Encoding.UTF8.GetBytes(answer.Outcome + "\n" + answer.Text))
            h = (h ^ b) * 0x100000001B3UL;
        state = new PreviewState(command.Id, command.Scope, h ^ (uint)command.Scope);
        return 1 + answer.DecodedBytes;
    }
}

/// <summary>What one readout run gave, in one preview mode.</summary>
public readonly record struct TurnReadoutRun(
    PreviewMode Mode, long TextTurns, long HostEvents, long Misread, long EventsChanged, long Commits, long ExpectedCommits,
    long OutsideActive, ulong CommitChecksum, TurnCounters Counters, int Frames)
{
    public double DiscardedShare => Counters.PreviewUnits == 0 ? 0 : (double)Counters.DiscardedUnits / Counters.PreviewUnits;
}

/// <summary>
/// The readout of W1B's turn buffer in front of Route 1 (the card's item 5): W1B's seeded turn stream, whose command
/// turns are written as real Pass 2 requests and read by a recognizer (the card's: W1B's word list with Pass 2's source
/// masks), previewed by Route 1 with a scripted decoder (no model), in Serial or Speculative mode. The host reads a
/// command turn by its whole text and a correction by the text after the correction phrase (<see cref="Recognition.Rest"/>),
/// each looked up among the requests; escalations, guard failures and approvals are the host's own events. Reported only.
/// </summary>
public static class TurnReadout
{
    private const ulong Salt = 0x2026_1223_0002_0A02UL;

    /// <summary>The correction phrases a corrected request is written after.</summary>
    public static readonly string[] CorrectionLeads =
        ["actually, ", "actually ", "Actually: ", "oh, actually, ", "no, actually, ", "make that ", "wait no, make that ", "sorry, actually, "];

    /// <summary><see cref="SyntheticTurns.Commands"/> distinct requests, drawn from <paramref name="pool"/> by a seeded shuffle.</summary>
    public static IReadOnlyList<string> Pick(IReadOnlyList<string> pool, ulong seed)
    {
        var distinct = pool.Distinct(StringComparer.Ordinal).ToArray();
        if (distinct.Length < SyntheticTurns.Commands) throw new ArgumentException($"the readout needs {SyntheticTurns.Commands} distinct requests");
        var rng = new SplitMix64(seed ^ Salt);
        for (int i = distinct.Length - 1; i > 0; i--)
        {
            int j = rng.NextInt(i + 1);
            (distinct[i], distinct[j]) = (distinct[j], distinct[i]);
        }
        return distinct[..SyntheticTurns.Commands];
    }

    public static TurnReadoutRun Run(ulong seed, int turns, TurnBufferOptions options, ITurnRecognizer recognizer, IReadOnlyList<string> requests,
                                     ITurnPreview preview)
    {
        if (requests.Count != SyntheticTurns.Commands) throw new ArgumentException($"the readout reads {SyntheticTurns.Commands} requests");
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < requests.Count; i++) ids.Add(requests[i], i + 1);
        var stream = new SyntheticTurns(seed, turns, options.CancelWindow, options.Hitstop);
        var words = new SyntheticTurnText(seed);
        var leads = new SplitMix64(seed ^ Salt);
        var effects = new CountingEffects();
        var buffer = new TurnRingBuffer(options, preview, effects);
        Span<TurnEvent> events = stackalloc TurnEvent[4];
        long textTurns = 0, host = 0, misread = 0, changed = 0;
        int frames = 0;
        while (!stream.Done)
        {
            int n = stream.Next(events);
            for (int i = 0; i < n; i++)
            {
                var drawn = events[i];
                string text;
                TurnIntents expected;
                switch (drawn.Kind)
                {
                    case TurnKind.Command when !drawn.NeedsApproval:
                        text = requests[drawn.Command - 1];
                        expected = TurnIntents.None;
                        break;
                    case TurnKind.Correction when !drawn.NeedsApproval:
                        text = CorrectionLeads[leads.NextInt(CorrectionLeads.Length)] + requests[drawn.Command - 1];
                        expected = TurnIntents.Correction;
                        break;
                    case TurnKind.Negation or TurnKind.Cancel:
                        words.TryRender(in drawn, out text, out var kind);
                        expected = SyntheticTurnText.Expected(kind);
                        break;
                    default:
                        host++;
                        buffer.Push(in drawn);
                        continue;
                }
                textTurns++;
                var r = recognizer.Recognize(text);
                if (r.Primary != expected) misread++;
                int? command = Lookup(ids, r.Primary == TurnIntents.Correction && r.Rest >= 0 ? text[r.Rest..] : text);
                bool push = TurnEvents.TryFromTurn(in r, command, drawn.Scope, out var e);
                if (!push || e != drawn) changed++;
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
        return new TurnReadoutRun(options.Mode, textTurns, host, misread, changed, effects.Commits, stream.ExpectedCommits, effects.OutsideActive,
                                  effects.Checksum, buffer.Counters, frames);
    }

    /// <summary>The request a turn names: its text after any separator the correction phrase left, exactly.</summary>
    private static int? Lookup(Dictionary<string, int> ids, string text)
    {
        string named = text.TrimStart(' ', ',', ':');
        return ids.TryGetValue(named, out int id) ? id : null;
    }
}
