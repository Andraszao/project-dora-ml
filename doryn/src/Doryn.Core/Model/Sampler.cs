using Doryn.Tensors;

namespace Doryn.Model;

/// <summary>
/// Picks the next token: greedy at temperature 0 (lowest index wins ties), otherwise temperature + optional top-k with a
/// seeded <see cref="SplitMix64"/>. Deterministic for a fixed seed.
/// </summary>
public sealed class Sampler
{
    private readonly float _temperature;
    private readonly int _topK;
    private readonly SplitMix64 _rng;

    public Sampler(float temperature, int topK, ulong seed)
    {
        if (!(temperature >= 0) || !float.IsFinite(temperature)) throw new ArgumentException("temperature must be ≥ 0");
        ArgumentOutOfRangeException.ThrowIfNegative(topK);
        _temperature = temperature;
        _topK = topK;
        _rng = new SplitMix64(seed);
    }

    /// <summary>
    /// The next token among those <paramref name="allowed"/> (empty = all). <paramref name="work"/> needs one float per logit.
    /// </summary>
    public int Next(ReadOnlySpan<float> logits, ReadOnlySpan<bool> allowed, Span<float> work)
    {
        bool masked = !allowed.IsEmpty;
        if (masked && allowed.Length != logits.Length) throw new ArgumentException("mask length mismatch");
        int best = -1;
        for (int i = 0; i < logits.Length; i++)
            if ((!masked || allowed[i]) && (best < 0 || logits[i] > logits[best])) best = i;
        if (best < 0) throw new InvalidOperationException("the mask allows no token");
        if (_temperature == 0f) return best;

        var p = work[..logits.Length];
        for (int i = 0; i < p.Length; i++)
            p[i] = !masked || allowed[i] ? logits[i] / _temperature : float.NegativeInfinity;
        if (_topK > 0 && _topK < p.Length)
        {
            // Keep values ≥ the k-th largest (ties at the boundary are all kept: deterministic, possibly > k).
            float kth = KthLargest(p, _topK);
            for (int i = 0; i < p.Length; i++) if (p[i] < kth) p[i] = float.NegativeInfinity;
        }
        Kernels.Softmax(p);
        float r = _rng.NextFloat(), cumulative = 0f;
        int last = best;
        for (int i = 0; i < p.Length; i++)
        {
            if (p[i] <= 0f) continue;
            last = i;
            cumulative += p[i];
            if (r < cumulative) return i;
        }
        return last;
    }

    private static float KthLargest(ReadOnlySpan<float> values, int k)
    {
        // Selection by repeated maximum below the previous one: O(k·n), fine for k ≤ vocab = 264.
        float bound = float.PositiveInfinity, kth = float.NegativeInfinity;
        int taken = 0;
        while (taken < k)
        {
            float max = float.NegativeInfinity;
            int count = 0;
            foreach (float v in values)
            {
                if (v >= bound) continue;
                if (v > max) { max = v; count = 1; }
                else if (v == max) count++;
            }
            if (float.IsNegativeInfinity(max)) break;
            kth = max;
            taken += count;
            bound = max;
        }
        return kth;
    }
}
