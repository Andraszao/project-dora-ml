namespace Doryn.Training;

/// <summary>
/// Adam with bias correction and global-norm gradient clipping (PATHWAY.md §5). Ported from dora-bio's
/// <c>DoraBio.Core.Nn.AdamOptimizer</c> (MIT, same owner), with three changes for DORYN:
/// <list type="bullet">
/// <item>The bias corrections use running products of β₁ and β₂, never <c>MathF.Pow</c>, whose last bit depends on the
/// platform's libm. So a fixed gradient stream gives the same bits on every machine.</item>
/// <item>The learning rate can stay or fall, never rise (mined rule "Before any training brick": v1 multiplied it up on
/// every target it hit). A schedule that tries fails loudly.</item>
/// <item>A gradient whose norm isn't finite is refused before any state changes, so one NaN can't poison the moments.</item>
/// </list>
/// <para>Per parameter, at step t with gradient g (Kingma &amp; Ba, 2015):</para>
/// <code>
/// g ← g · min(1, c / ‖g‖₂)           global-norm clipping: one scale for the whole vector keeps its direction
/// m ← β₁·m + (1 − β₁)·g              running mean of gradients
/// v ← β₂·v + (1 − β₂)·g²             running mean of squared gradients
/// m̂ = m / (1 − β₁ᵗ),  v̂ = v / (1 − β₂ᵗ)   bias correction: m and v start at 0
/// p ← p − lr · m̂ / (√v̂ + ε)
/// </code>
/// <para>The moments persist for the optimizer's lifetime. v1 made a fresh optimizer for every feedback click, so
/// every update ran at t = 1, where Adam is about lr · sign(g) whatever the gradient's size.</para>
/// <para>Determinism: the norm is summed in double, in index order. Everything else is single IEEE float operations
/// (division and square root are correctly rounded), never fused, in a fixed order.</para>
/// </summary>
public sealed class AdamOptimizer
{
    private readonly float[] _m;
    private readonly float[] _v;
    private readonly float _beta1 = 0.9f, _beta2 = 0.999f, _epsilon = 1e-8f;
    private readonly float? _clipNorm;
    private float _learningRate;
    private double _beta1Power = 1, _beta2Power = 1;

    /// <summary>Creates an optimizer with zeroed moments for <paramref name="parameterCount"/> parameters.</summary>
    /// <param name="parameterCount">The length of every parameter and gradient vector passed to <see cref="Apply"/>.</param>
    /// <param name="learningRate">The initial step size: positive and finite. Later rates may only be lower or equal.</param>
    public AdamOptimizer(int parameterCount, float learningRate)
    {
        if (parameterCount <= 0) throw new ArgumentOutOfRangeException(nameof(parameterCount), "an optimizer needs at least one parameter");
        _learningRate = Positive(learningRate, nameof(learningRate));
        _m = new float[parameterCount];
        _v = new float[parameterCount];
    }

    /// <summary>The step size. Setting a higher value than the current one throws: the learning rate never rises.</summary>
    public float LearningRate
    {
        get => _learningRate;
        set
        {
            Positive(value, nameof(value));
            if (value > _learningRate)
                throw new InvalidOperationException($"the learning rate never rises ({_learningRate:R} → {value:R}); see PATHWAY.md §5");
            _learningRate = value;
        }
    }

    /// <summary>β₁, the decay of the gradient mean: at least 0 and below 1 (default 0.9).</summary>
    public float Beta1 { get => _beta1; init => _beta1 = Fraction(value, nameof(Beta1)); }

    /// <summary>β₂, the decay of the squared-gradient mean: at least 0 and below 1 (default 0.999).</summary>
    public float Beta2 { get => _beta2; init => _beta2 = Fraction(value, nameof(Beta2)); }

    /// <summary>ε, added to √v̂ so a parameter with no gradient history doesn't divide by zero (default 1e-8).</summary>
    public float Epsilon { get => _epsilon; init => _epsilon = Positive(value, nameof(Epsilon)); }

    /// <summary>c: if set, a gradient whose global L2 norm exceeds it is scaled down to norm c. Null: no clipping.</summary>
    public float? ClipNorm { get => _clipNorm; init => _clipNorm = value is { } c ? Positive(c, nameof(ClipNorm)) : null; }

    /// <summary>Updates applied so far (Adam's t).</summary>
    public long Step { get; private set; }

    /// <summary>The length of the parameter vector.</summary>
    public int ParameterCount => _m.Length;

    /// <summary>Applies one update in place and returns the gradient's L2 norm before clipping.</summary>
    /// <param name="parameters">Updated in place.</param>
    /// <param name="gradients">∂loss/∂parameters for this step, already averaged over the batch.</param>
    /// <exception cref="ArgumentException">A length doesn't match, or the gradient's norm is not finite (NaN or infinite).
    /// Nothing is updated then: not the parameters, the moments or the step count.</exception>
    public double Apply(Span<float> parameters, ReadOnlySpan<float> gradients)
    {
        if (parameters.Length != _m.Length || gradients.Length != _m.Length)
            throw new ArgumentException($"the optimizer has {_m.Length} parameters; got {parameters.Length} parameters and {gradients.Length} gradients");

        double normSquared = 0;
        foreach (float g in gradients) normSquared += (double)g * g;
        double norm = Math.Sqrt(normSquared);
        if (!double.IsFinite(norm))
            throw new ArgumentException("the gradient's norm is not finite (a NaN or infinite gradient); nothing was updated", nameof(gradients));
        float scale = _clipNorm is { } clip && norm > clip ? (float)(clip / norm) : 1f;

        Step++;
        _beta1Power *= _beta1;
        _beta2Power *= _beta2;
        float correction1 = (float)(1 - _beta1Power);
        float correction2 = (float)(1 - _beta2Power);
        float b1 = _beta1, b2 = _beta2, k1 = 1f - _beta1, k2 = 1f - _beta2, lr = _learningRate, eps = _epsilon;
        for (int i = 0; i < parameters.Length; i++)
        {
            float g = gradients[i] * scale;
            float m = b1 * _m[i] + k1 * g;
            float v = b2 * _v[i] + k2 * (g * g);
            _m[i] = m;
            _v[i] = v;
            float mHat = m / correction1;
            float vHat = v / correction2;
            parameters[i] -= lr * mHat / (MathF.Sqrt(vHat) + eps);
        }
        return norm;
    }

    /// <summary>
    /// Zeroes the moments, t and the running products β₁ᵗ and β₂ᵗ, and keeps the settings and the rate, so that from here
    /// on the optimizer is a fresh one at the current rate, bit for bit (A2-O, PATHWAY §12). The first update after a
    /// reset moves every parameter with a nonzero gradient by about the rate, whatever the gradient's size: a deliberate
    /// shock, which the run's log reports.
    /// </summary>
    public void Reset()
    {
        Array.Clear(_m);
        Array.Clear(_v);
        Step = 0;
        _beta1Power = 1;
        _beta2Power = 1;
    }

    /// <summary>The moments, t, the running products β₁ᵗ and β₂ᵗ and the rate, for a checkpoint (<see cref="TrainingCheckpoint"/>).</summary>
    internal (float[] M, float[] V, long Step, double Beta1Power, double Beta2Power, float LearningRate) State =>
        (_m, _v, Step, _beta1Power, _beta2Power, _learningRate);

    /// <summary>Restores the moments, t and the running products a checkpoint stored (the rate is the constructor's).</summary>
    internal void Restore(ReadOnlySpan<float> m, ReadOnlySpan<float> v, long step, double beta1Power, double beta2Power)
    {
        if (m.Length != _m.Length || v.Length != _v.Length) throw new ArgumentException("the moments have the wrong length");
        m.CopyTo(_m);
        v.CopyTo(_v);
        Step = step;
        _beta1Power = beta1Power;
        _beta2Power = beta2Power;
    }

    private static float Positive(float value, string name) =>
        value > 0 && float.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(name, $"{name} must be positive and finite; got {value:R}");

    private static float Fraction(float value, string name) =>
        value >= 0 && value < 1 ? value : throw new ArgumentOutOfRangeException(name, $"{name} must be at least 0 and below 1; got {value:R}");
}
