using System.Runtime.CompilerServices;

namespace Doryn.Tensors;

/// <summary>
/// Transcendental functions built only from IEEE +, −, ×, ÷ and exact bit manipulation, so every platform computes the
/// same bits. <see cref="MathF.Exp(float)"/>, <see cref="Math.Sin(double)"/> etc. call the platform's C library, whose
/// last-place rounding differs between operating systems and CPUs.
/// </summary>
/// <remarks>
/// Float <see cref="Exp(float)"/> is Cephes' expf (Cody–Waite reduction by ln 2, degree-6 polynomial), within 2 ulp.
/// The double functions only build tables (RoPE angles), within a few ulp of the libm results.
/// </remarks>
public static class DetMath
{
    // ---- float ---------------------------------------------------------------------------------------------------

    private const float Log2Ef = 1.44269504088896341f;
    private const float Ln2HiF = 0.693359375f;       // 9 significant bits: n · Ln2HiF is exact for |n| ≤ 2^15
    private const float Ln2LoF = -2.12194440e-4f;
    private const float ExpMaxF = 88.72283905206835f;
    private const float ExpMinF = -103.972077083991796f;

    /// <summary>e^x for float, deterministic on every platform.</summary>
    public static float Exp(float x)
    {
        if (float.IsNaN(x)) return x;
        if (x > ExpMaxF) return float.PositiveInfinity;
        if (x < ExpMinF) return 0f;

        float t = x * Log2Ef;
        int n = (int)(t >= 0f ? t + 0.5f : t - 0.5f);
        float fn = n;
        float r = x - fn * Ln2HiF;
        r -= fn * Ln2LoF;

        float p = 1.9875691500e-4f;
        p = p * r + 1.3981999507e-3f;
        p = p * r + 8.3334519073e-3f;
        p = p * r + 4.1665795894e-2f;
        p = p * r + 1.6666665459e-1f;
        p = p * r + 5.0000001201e-1f;
        float e = p * (r * r) + r + 1f;

        return ScaleByPow2(e, n);
    }

    /// <summary>1 / (1 + e^−x).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Sigmoid(float x) => 1f / (1f + Exp(-x));

    /// <summary>x · sigmoid(x) (SiLU, also called swish).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float SiLU(float x) => x / (1f + Exp(-x));

    /// <summary>e · 2^n for n in [−152, 128], with the exponent split so no intermediate overflows.</summary>
    private static float ScaleByPow2(float e, int n)
    {
        if (n > 127) return e * 2f * Pow2F(n - 1);
        if (n < -126) return e * Pow2F(n + 100) * Pow2F(-100);
        return e * Pow2F(n);
    }

    private static float Pow2F(int k) => BitConverter.Int32BitsToSingle((k + 127) << 23);

    // ---- double (tables only) ------------------------------------------------------------------------------------

    private const double Ln2Hi = 6.93147180369123816490e-01;   // fdlibm's split of ln 2
    private const double Ln2Lo = 1.90821492927058770002e-10;
    private const double InvLn2 = 1.44269504088896338700e+00;

    /// <summary>e^x for double, for |x| ≤ 700.</summary>
    public static double ExpD(double x)
    {
        if (double.IsNaN(x)) return x;
        if (x > 709.0) return double.PositiveInfinity;
        if (x < -708.0) return 0.0;
        double t = x * InvLn2;
        long n = (long)(t >= 0 ? t + 0.5 : t - 0.5);
        double r = (x - n * Ln2Hi) - n * Ln2Lo;      // |r| ≤ 0.347
        // Taylor series to r^15/15!: the remainder is below 2^-60 relative for |r| ≤ 0.347.
        double term = 1.0, sum = 1.0;
        for (int k = 1; k <= 15; k++)
        {
            term = term * r / k;
            sum += term;
        }
        return sum * BitConverter.Int64BitsToDouble((n + 1023) << 52);
    }

    /// <summary>Natural log for positive normal doubles.</summary>
    public static double LogD(double x)
    {
        if (double.IsNaN(x) || x < 0) return double.NaN;
        if (x == 0) return double.NegativeInfinity;
        if (double.IsPositiveInfinity(x)) return x;
        if (!double.IsNormal(x)) throw new ArgumentOutOfRangeException(nameof(x), "subnormal input");

        long bits = BitConverter.DoubleToInt64Bits(x);
        int e = (int)((bits >> 52) & 0x7FF) - 1023;
        double m = BitConverter.Int64BitsToDouble((bits & 0x000F_FFFF_FFFF_FFFFL) | 0x3FF0_0000_0000_0000L); // [1, 2)
        if (m > 1.4142135623730951) { m *= 0.5; e++; }                                                   // [√½, √2)
        // ln m = 2 atanh(s), s = (m − 1)/(m + 1), |s| ≤ 0.1716: the series to s^41 is far below one ulp.
        double s = (m - 1.0) / (m + 1.0);
        double s2 = s * s, power = s, sum = 0.0;
        for (int k = 1; k <= 41; k += 2)
        {
            sum += power / k;
            power *= s2;
        }
        return (e * Ln2Hi + 2.0 * sum) + e * Ln2Lo;
    }

    // π/2 split three ways (fdlibm's pio2_1, pio2_2, pio2_3): k · PiO2A is exact for |k| < 2^20.
    private const double PiO2A = 1.57079632673412561417e+00;
    private const double PiO2B = 6.07710050630396597660e-11;
    private const double PiO2C = 2.02226624879595063154e-21;
    private const double InvPiO2 = 6.36619772367581382433e-01;

    /// <summary>sin x for |x| ≤ 2^19.</summary>
    public static double SinD(double x) => SinCos(x, wantCos: false);

    /// <summary>cos x for |x| ≤ 2^19.</summary>
    public static double CosD(double x) => SinCos(x, wantCos: true);

    private static double SinCos(double x, bool wantCos)
    {
        if (double.IsNaN(x) || double.IsInfinity(x)) return double.NaN;
        if (Math.Abs(x) > 524288.0) throw new ArgumentOutOfRangeException(nameof(x), "|x| > 2^19");
        double t = x * InvPiO2;
        long k = (long)(t >= 0 ? t + 0.5 : t - 0.5);
        double r = ((x - k * PiO2A) - k * PiO2B) - k * PiO2C;   // |r| ≤ π/4 (plus rounding)
        int quadrant = (int)(k & 3);
        if (wantCos) quadrant = (quadrant + 1) & 3;              // cos x = sin(x + π/2)
        return quadrant switch
        {
            0 => SinPoly(r),
            1 => CosPoly(r),
            2 => -SinPoly(r),
            _ => -CosPoly(r),
        };
    }

    private static double SinPoly(double r)
    {
        // r − r³/3! + … to r^21/21!: for |r| ≤ π/4 the remainder is below 1e-25.
        double r2 = r * r, term = r, sum = r;
        for (int k = 3; k <= 21; k += 2)
        {
            term = -term * r2 / ((k - 1) * k);
            sum += term;
        }
        return sum;
    }

    private static double CosPoly(double r)
    {
        double r2 = r * r, term = 1.0, sum = 1.0;
        for (int k = 2; k <= 22; k += 2)
        {
            term = -term * r2 / ((k - 1) * k);
            sum += term;
        }
        return sum;
    }
}
