namespace Doryn.Training;

/// <summary>
/// A bias-corrected exponential moving average of the parameters (PATHWAY.md §5, d = 0.999). Ported from dora-bio's
/// <c>DoraBio.Core.Training.WeightAverage</c> (MIT, same owner), with one change for DORYN: dᵗ is a running product in
/// double, never <c>Math.Pow</c>, whose last bit depends on the platform's libm (the rule <see cref="AdamOptimizer"/>
/// follows for its bias corrections).
/// <para>After every optimizer step t = 1, 2, …: ema_t = d · ema_{t−1} + (1 − d) · w_t, starting from ema_0 = 0; the
/// averaged weights are ŵ_t = ema_t / (1 − dᵗ). Starting from zero and dividing by 1 − dᵗ weights the steps taken so
/// far exactly as a full average would, so the random starting weights never enter and there is no warmup to set.
/// Constant weights average to themselves (to rounding), and d = 0 gives the last step's weights exactly.</para>
/// </summary>
public sealed class WeightAverage
{
    private readonly float[] _ema;
    private readonly float _keep, _take;
    private double _decayPower = 1;

    /// <param name="count">Parameters in the model.</param>
    /// <param name="decay">d, at least 0 and below 1: the share of the running average kept at each step.</param>
    /// <exception cref="ArgumentOutOfRangeException">The decay is outside [0, 1), or the count isn't positive.</exception>
    public WeightAverage(int count, float decay)
    {
        if (!(decay >= 0f && decay < 1f)) throw new ArgumentOutOfRangeException(nameof(decay), "the decay must be at least 0 and below 1");
        if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
        _ema = new float[count];
        Decay = decay;
        _keep = decay;
        _take = 1f - decay;
    }

    /// <summary>The decay d.</summary>
    public float Decay { get; }

    /// <summary>Steps averaged so far (t).</summary>
    public long Steps { get; private set; }

    /// <summary>The length of the parameter vector.</summary>
    public int Count => _ema.Length;

    /// <summary>Adds the weights after one optimizer step: ema_t = d · ema_{t−1} + (1 − d) · w_t.</summary>
    public void Update(ReadOnlySpan<float> weights)
    {
        if (weights.Length != _ema.Length) throw new ArgumentException("the weights have the wrong length", nameof(weights));
        for (int i = 0; i < _ema.Length; i++) _ema[i] = _keep * _ema[i] + _take * weights[i];
        Steps++;
        _decayPower *= Decay;
    }

    /// <summary>Writes the averaged weights ŵ_t = ema_t / (1 − dᵗ) into <paramref name="into"/>.</summary>
    /// <exception cref="InvalidOperationException">No step has been averaged yet.</exception>
    public void Average(Span<float> into)
    {
        if (into.Length != _ema.Length) throw new ArgumentException("the destination has the wrong length", nameof(into));
        if (Steps == 0) throw new InvalidOperationException("no step has been averaged yet");
        float scale = (float)(1.0 / (1.0 - _decayPower));
        for (int i = 0; i < _ema.Length; i++) into[i] = _ema[i] * scale;
    }

    /// <summary>The running sum ema_t and dᵗ, for a checkpoint (<see cref="TrainingCheckpoint"/>).</summary>
    internal (float[] Ema, long Steps, double DecayPower) State => (_ema, Steps, _decayPower);

    /// <summary>Restores what <see cref="State"/> returned.</summary>
    internal void Restore(ReadOnlySpan<float> ema, long steps, double decayPower)
    {
        if (ema.Length != _ema.Length) throw new ArgumentException("the average has the wrong length", nameof(ema));
        ema.CopyTo(_ema);
        Steps = steps;
        _decayPower = decayPower;
    }
}
