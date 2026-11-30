namespace DoraBio.Core.Training;

/// <summary>
/// A bias-corrected exponential moving average of a network's parameters (brick 48, pre-registered in PATHWAY.md).
/// After every optimizer step t = 1, 2, …: ema_t = d · ema_{t−1} + (1 − d) · w_t, starting from ema_0 = 0; the averaged
/// weights are ŵ_t = ema_t / (1 − d^t). Starting from zero and dividing by 1 − d^t weights the steps taken so far exactly
/// as a full average would, so the random starting weights never enter and there is no warmup to set. Constant weights
/// average to themselves (to rounding), and d = 0 gives the last step's weights exactly.
/// </summary>
public sealed class WeightAverage
{
    private readonly float[] _ema;
    private readonly float _keep, _take;

    /// <param name="count">Parameters in the network.</param>
    /// <param name="decay">d, at least 0 and below 1: the share of the running average kept at each step.</param>
    /// <exception cref="ArgumentOutOfRangeException">The decay is outside [0, 1).</exception>
    public WeightAverage(int count, float decay)
    {
        if (!(decay >= 0f && decay < 1f)) throw new ArgumentOutOfRangeException(nameof(decay), "The decay must be at least 0 and below 1.");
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

    /// <summary>Adds the weights after one optimizer step: ema_t = d · ema_{t−1} + (1 − d) · w_t.</summary>
    public void Update(ReadOnlySpan<float> weights)
    {
        if (weights.Length != _ema.Length) throw new ArgumentException("Weights have the wrong length.", nameof(weights));
        for (int i = 0; i < _ema.Length; i++) _ema[i] = _keep * _ema[i] + _take * weights[i];
        Steps++;
    }

    /// <summary>Writes the averaged weights ŵ_t = ema_t / (1 − d^t) into <paramref name="into"/>.</summary>
    /// <exception cref="InvalidOperationException">No step has been averaged yet.</exception>
    public void Average(Span<float> into)
    {
        if (into.Length != _ema.Length) throw new ArgumentException("Destination has the wrong length.", nameof(into));
        if (Steps == 0) throw new InvalidOperationException("No step has been averaged yet.");
        float scale = (float)(1.0 / (1.0 - Math.Pow(Decay, Steps)));
        for (int i = 0; i < _ema.Length; i++) into[i] = _ema[i] * scale;
    }
}
