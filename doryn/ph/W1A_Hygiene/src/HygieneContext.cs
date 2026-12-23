using Doryn.PostHorizon.W0_Seam;

namespace Doryn.PostHorizon.W1A_Hygiene;

/// <summary>
/// Everything W1A's measurements read, built once: Pass 2's training and validation splits (through <see cref="PhData"/>),
/// W0's reader and the cue table of the training split, and Rule 3's lexicon of the same training requests. About ten
/// seconds. Nothing here reads the held-out split or the external rows.
/// </summary>
public sealed class HygieneContext
{
    private HygieneContext(PhData data, CueReader reader, IReadOnlyList<Reading> training, CueTable table, Rule3Lexicon lexicon) =>
        (Data, Reader, TrainingReadings, Table, Lexicon, Rule3) = (data, reader, training, table, lexicon, new Rule3Detector(table, lexicon));

    public PhData Data { get; }
    public CueReader Reader { get; }
    public IReadOnlyList<Reading> TrainingReadings { get; }

    /// <summary>The table <see cref="CueTable.OfTraining"/> builds: each training request with its gold output in view 1.</summary>
    public CueTable Table { get; }

    public Rule3Lexicon Lexicon { get; }
    public Rule3Detector Rule3 { get; }

    public static HygieneContext Load(string? dataDirectory = null)
    {
        var data = PhData.Load(dataDirectory);
        var reader = CueReader.For(data.Sources);
        var readings = data.Train.Select(e => reader.Read(e.Request)).ToList();
        // The same pairs as CueTable.OfTraining, read once and shared with the lexicon.
        var table = CueTable.Build(reader, readings.Select((r, i) => (r, data.InView(data.Train[i], CueReader.View).Output)));
        return new HygieneContext(data, reader, readings, table, Rule3Lexicon.Build(data.Sources, readings));
    }
}
