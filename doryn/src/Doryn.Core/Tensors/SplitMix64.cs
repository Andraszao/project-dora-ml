namespace Doryn.Tensors;

/// <summary>SplitMix64: a tiny seeded generator with the same sequence on every platform (System.Random's isn't promised).</summary>
public sealed class SplitMix64
{
    private ulong _state;

    public SplitMix64(ulong seed) => _state = seed;

    public ulong Next()
    {
        ulong z = _state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>Uniform in [0, 1), 24 random bits.</summary>
    public float NextFloat() => (Next() >> 40) * (1f / (1 << 24));

    /// <summary>Uniform in [−1, 1).</summary>
    public float NextSigned() => NextFloat() * 2f - 1f;

    /// <summary>Uniform integer in [0, n).</summary>
    public int NextInt(int n) => (int)(Next() % (ulong)n);

    public void Fill(Span<float> values, float scale)
    {
        for (int i = 0; i < values.Length; i++) values[i] = NextSigned() * scale;
    }
}
