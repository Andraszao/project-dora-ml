using Doryn.PostHorizon.W1B_TurnBuffer;
using Xunit;
using static Doryn.PostHorizon.W2A_Route1.RouteShared;

namespace Doryn.PostHorizon.W2A_Route1;

/// <summary>
/// W1B's turn buffer in front of Route 1, reading turns with W1B's word list and Pass 2's source masks, previewed by the
/// route with a scripted decoder (no model): Serial and Speculative commit the same commands with the same previews, and
/// Speculative throws more preview work away. Reported, with no bar, in results/route1_run1.md.
/// </summary>
[Trait("Brick", "W2A_Route1")]
public class TurnReadoutTests
{
    public const ulong Seed = 20261223;
    public const int Turns = 600;

    public static IReadOnlyList<string> Requests => TurnReadout.Pick([.. Data.Validation.Select(e => e.Request)], Seed);

    public static TurnReadoutRun Run(PreviewMode mode, int turns = Turns) =>
        TurnReadout.Run(Seed, turns, new TurnBufferOptions(4, 3, mode), new WordListRecognizer(TurnLexicon.Default.WithSourceMasks(Data.Sources)),
                        Requests, new RoutePreview(new Route1(Sources, Golden(), cacheSeed: null), Requests));

    [Fact]
    public void SerialAndSpeculativeCommitTheSameAndSpeculativeThrowsMoreWorkAway()
    {
        var serial = Run(PreviewMode.Serial);
        var speculative = Run(PreviewMode.Speculative);
        Assert.Equal(serial.Commits, speculative.Commits);
        Assert.Equal(serial.CommitChecksum, speculative.CommitChecksum);
        Assert.Equal(serial.Misread, speculative.Misread);
        Assert.Equal(0, serial.OutsideActive + speculative.OutsideActive);
        // Serial throws away only previews whose approval hold is then cancelled; Speculative also every corrected,
        // cancelled or superseded command's.
        Assert.True(speculative.Counters.DiscardedUnits > serial.Counters.DiscardedUnits);
        Assert.True(speculative.DiscardedShare > serial.DiscardedShare);
        Assert.True(speculative.Counters.PreviewUnits > serial.Counters.PreviewUnits);
        Assert.True(serial.Counters.PreviewUnits > serial.Counters.Previews);
        Assert.Equal(serial.TextTurns + serial.HostEvents, speculative.TextTurns + speculative.HostEvents);
    }

    [Fact]
    public void ThePreviewIsPureAndCountsTheDecodersBytes()
    {
        var decoder = Golden();
        var requests = Requests;
        var preview = new RoutePreview(new Route1(Sources, decoder, cacheSeed: null), requests);
        for (int id = 1; id <= requests.Count; id++)
        {
            var command = new TurnCommand(id, 2, false, 0, 0);
            int units = preview.Preview(in command, out var a);
            int again = preview.Preview(in command, out var b);
            Assert.Equal(units, again);
            Assert.Equal(a, b);
            var answer = new Route1(Sources, Golden(), cacheSeed: null).Answer(requests[id - 1]);
            Assert.Equal(1 + answer.DecodedBytes, units);
            if (answer.Stage == Route1.Lookup) Assert.Equal(1, units);
            else Assert.Equal(1 + answer.Attempts.Sum(x => Utf8(x.Text)), units);
        }
        Assert.True(decoder.Firsts > 0);
    }

    [Fact]
    public void ThePickIsSeededAndDistinct()
    {
        var pool = Data.Validation.Select(e => e.Request).ToList();
        Assert.Equal(TurnReadout.Pick(pool, Seed), TurnReadout.Pick(pool, Seed));
        Assert.NotEqual(TurnReadout.Pick(pool, Seed), TurnReadout.Pick(pool, Seed + 1));
        Assert.Equal(SyntheticTurns.Commands, Requests.Distinct(StringComparer.Ordinal).Count());
    }
}
