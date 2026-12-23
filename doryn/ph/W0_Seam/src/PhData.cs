using Doryn.Training;

namespace Doryn.PostHorizon.W0_Seam;

/// <summary>
/// Pass 2's data as a post-horizon brick may read it: the training and validation splits, generated in memory from the
/// committed sources. The held-out third split is not offered here, and ph/bricks.sh refuses brick code that names it:
/// Pass 2's was read once, by its exam, and stays closed (PATHWAY §9).
/// </summary>
public sealed class PhData
{
    private readonly DataGenerator _generator;

    private PhData(DataSources sources, DataGenerator generator, IReadOnlyList<Example> train, IReadOnlyList<Example> validation) =>
        (Sources, _generator, Train, Validation) = (sources, generator, train, validation);

    /// <summary>Pass 2's sources: the lexicon's roles and cues, the families with their gold replies, the pools.</summary>
    public DataSources Sources { get; }

    public IReadOnlyList<Example> Train { get; }

    public IReadOnlyList<Example> Validation { get; }

    /// <summary>Generates the splits from <paramref name="dataDirectory"/> (default: the repository's data/). About 8 seconds.</summary>
    public static PhData Load(string? dataDirectory = null)
    {
        string dir = dataDirectory ?? PhPaths.DataDirectory();
        var sources = DataSources.LoadPass2(dir, Path.Combine(dir, Pass2Manifest.Directory));
        var generator = new DataGenerator(sources);
        var data = generator.GeneratePass2().Data;
        return new PhData(sources, generator, data.Train, data.Validation);
    }

    /// <summary>The example as a model of that request view reads it: 0 is the raw request, 1 the argument registers (SPEC §6.1a).</summary>
    public Example InView(Example example, int view) => _generator.InView(example, view);
}
