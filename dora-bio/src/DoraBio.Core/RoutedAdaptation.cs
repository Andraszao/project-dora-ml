using DoraBio.Core.Data;
using DoraBio.Core.Nn;
using DoraBio.Core.Training;

namespace DoraBio.Core;

/// <summary>
/// "Adapt to sample" with a routed pair (brick 42). The sample's noise check picks the network that would denoise it
/// (as <see cref="FrameDenoiser"/> routes), and that network is adapted with the blind spots it was trained with:
/// structured ones for the correlated-noise network (P3), plain ones for the main network. Without a correlated-noise
/// network, a sample with correlated noise adapts the main network with structured blind spots (one image is one
/// microscope, so no noise kinds are mixed).
/// <para>Each network keeps its own Adam state (rule 6: never a fresh optimizer per click) for as long as this object
/// lives. The host makes a new one when the sample or the model changes, so no momentum reaches an unrelated sample.</para>
/// </summary>
public sealed class RoutedAdaptation
{
    private readonly DenoisingNet _main;
    private readonly DenoisingNet? _correlated;
    private readonly float _learningRate;
    private OnlineAdapter? _mainAdapter, _correlatedAdapter;

    /// <param name="main">The main (independent-noise) network, adapted in place.</param>
    /// <param name="correlated">The correlated-noise network of a routed pair, adapted in place, or null.</param>
    /// <param name="learningRate">The adaptation step size (see <see cref="OnlineAdapter"/>).</param>
    public RoutedAdaptation(DenoisingNet main, DenoisingNet? correlated, float learningRate = 1e-4f)
    {
        _main = main;
        _correlated = correlated;
        _learningRate = learningRate;
    }

    /// <summary>What one adaptation did.</summary>
    /// <param name="Network">The network adapted: <see cref="NoiseKind.Correlated"/> only when the pair's second network was.</param>
    /// <param name="StructuredBlindSpots">Whether the blind spots were structured (the sample's noise is correlated).</param>
    /// <param name="Losses">The blind-spot loss of each step.</param>
    public sealed record Result(NoiseKind Network, bool StructuredBlindSpots, IReadOnlyList<double> Losses);

    /// <summary>Runs <paramref name="steps"/> blind-spot steps on <paramref name="normalized"/>, on the network its noise routes to.</summary>
    /// <param name="normalized">The sample on screen (one plane), normalized like every DORA input.</param>
    /// <param name="correlatedNoise">The sample's noise check (<see cref="NoiseDiagnostics"/>), or null if too small to judge.</param>
    /// <param name="steps">Optimizer steps.</param>
    /// <param name="cancellation">Checked between steps.</param>
    /// <exception cref="ArgumentException">The sample is smaller than 16×16.</exception>
    public Result Adapt(GrayImage normalized, bool? correlatedNoise, int steps, CancellationToken cancellation = default)
    {
        int patch = Math.Min(64, Math.Min(normalized.Width, normalized.Height) / 16 * 16);
        if (patch < 16) throw new ArgumentException("The image is too small to adapt on (it needs at least 16×16 pixels).");
        bool correlated = correlatedNoise == true;
        bool second = correlated && _correlated is not null;
        ref OnlineAdapter? adapter = ref second ? ref _correlatedAdapter : ref _mainAdapter;
        adapter ??= new OnlineAdapter(second ? _correlated! : _main, _learningRate, patchSize: patch);
        var losses = adapter.Adapt(normalized, Math.Max(1, steps), cancellation, correlated ? StructuredMasking.DefaultFootprint : null);
        return new Result(second ? NoiseKind.Correlated : NoiseKind.Independent, correlated, losses);
    }

    /// <summary>Optimizer steps taken on one network so far (Adam's t for it).</summary>
    public long StepsOf(NoiseKind network) =>
        (network == NoiseKind.Correlated ? _correlatedAdapter : _mainAdapter)?.OptimizerStep ?? 0;

    /// <summary>Inference workspaces held between calls, over both networks: none (each adaptation lets go of them).</summary>
    public int WorkspacesHeld => (_mainAdapter?.WorkspacesHeld ?? 0) + (_correlatedAdapter?.WorkspacesHeld ?? 0);
}
