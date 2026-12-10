namespace Doryn.Model;

/// <summary>
/// B-14's seam into the latent loop at thought positions (PATHWAY.md §12, 2026-12-10: the two analyses of A2's thought).
/// Only <c>doryn probe-a2</c> passes one; every request path, <c>select</c> and <c>exam</c> pass none. Without a probe, or
/// with one that only observes, every decode is bit for bit what <see cref="Generator"/> gives (gate 2 checks both).
/// The iteration count needs no seam: <see cref="GenerationRequest.MinThoughtSteps"/> = <see cref="GenerationRequest.MaxThoughtSteps"/>
/// = k fixes it.
/// </summary>
public interface ILatentProbe
{
    /// <summary>
    /// Before iteration <paramref name="step"/> (1-based) reads the state it carries in: h_{step−1}, with h₀ = e. The probe
    /// may overwrite <paramref name="state"/>; the iteration then computes u_step = Adapter([state ; e]) from it.
    /// </summary>
    void Input(int position, int step, Span<float> state);

    /// <summary>
    /// After iteration <paramref name="step"/> has computed h_step = StateNorm(core(u_step)). <paramref name="prelude"/> is
    /// e, the prelude's output at the position, which every iteration re-injects.
    /// </summary>
    void State(int position, int step, ReadOnlySpan<float> state, ReadOnlySpan<float> prelude);
}

/// <summary>
/// Records the prelude output e and every iteration's state h_t at the request's one thought position, and can replace
/// the state that one iteration reads. One recorder serves one request, like <see cref="LatentTraceRecorder"/>.
/// </summary>
public sealed class LatentStateRecorder : ILatentProbe
{
    private readonly List<float[]> _states = [];
    private readonly float[]? _patch;
    private readonly int _patchStep;

    /// <summary>Observes only.</summary>
    public LatentStateRecorder() { }

    /// <param name="patchStep">The iteration (1-based) whose carried-in state is replaced.</param>
    /// <param name="patch">The state it reads instead (copied).</param>
    public LatentStateRecorder(int patchStep, ReadOnlySpan<float> patch)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(patchStep, 1);
        if (patch.IsEmpty) throw new ArgumentException("an empty patch", nameof(patch));
        _patchStep = patchStep;
        _patch = patch.ToArray();
    }

    /// <summary>The thought position, once one iteration has run.</summary>
    public int? Position { get; private set; }

    /// <summary>e at the thought position.</summary>
    public float[]? Prelude { get; private set; }

    /// <summary>h_1, h_2, … in order.</summary>
    public IReadOnlyList<float[]> States => _states;

    /// <summary>How many times the patch was applied: 1 when the patched iteration ran, 0 when the loop stopped before it.</summary>
    public int Patched { get; private set; }

    public void Input(int position, int step, Span<float> state)
    {
        if (_patch is null || step != _patchStep) return;
        if (_patch.Length != state.Length) throw new ArgumentException($"the patch has {_patch.Length} values; the state has {state.Length}");
        _patch.CopyTo(state);
        Patched++;
    }

    public void State(int position, int step, ReadOnlySpan<float> state, ReadOnlySpan<float> prelude)
    {
        if (Position is int p && p != position)
            throw new InvalidOperationException($"a second thought position ({position} after {p}); a recorder reads one");
        if (step != _states.Count + 1) throw new InvalidOperationException($"iteration {step} after {_states.Count}");
        Position = position;
        Prelude ??= prelude.ToArray();
        _states.Add(state.ToArray());
    }
}
