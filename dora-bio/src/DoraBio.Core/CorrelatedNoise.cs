using DoraBio.Core.Data;

namespace DoraBio.Core;

/// <summary>N3's estimate on one frame: the corrected variance, the attenuation it divided by, and the noise check behind it.</summary>
/// <param name="Variance">σ²_N3 = σ²_N2 / α, in the frame's units.</param>
/// <param name="ImmerkaerVariance">σ²_N2, Immerkær's σ̂² of the same frame.</param>
/// <param name="Alpha">α, the share of the noise variance Immerkær sees (1 when the noise check couldn't judge the frame).</param>
/// <param name="Diagnosis">The noise check's reading the correlations came from (null when the frame has too few tiles).</param>
public sealed record CorrelatedNoiseEstimate(double Variance, double ImmerkaerVariance, double Alpha, NoiseDiagnosis? Diagnosis);

/// <summary>
/// Q3b's N3 (pre-registered in PATHWAY.md, row 54): Immerkær's noise estimate corrected for the noise's correlation between
/// neighbouring pixels.
/// <para>
/// Immerkær's mask is the outer product of a = [1 −2 1] with itself, so its response to white noise of variance σ² has
/// variance σ² · Σa² · Σa² = 36 σ², which <see cref="Metrics.EstimateNoiseSigma"/> divides out. For noise whose
/// correlation is separable, R(dx, dy) = ρx(dx) · ρy(dy), the response's variance is σ² · g_x · g_y, with per axis
/// <code>g = Σ_ij a_i a_j ρ(|i − j|) = 6 − 8 ρ₁ + 2 ρ₂</code>
/// (the three taps give 1 + 4 + 1 at lag 0, 2 · (−2 − 2) at lag 1 and 2 · 1 at lag 2). Immerkær therefore reads
/// σ² · α with α = g_x g_y / 36, and σ²_N3 = σ²_N2 / α undoes it. On FMD's widefield frames (ρ₁ ≈ 0.6) α is about 0.07:
/// Immerkær sees a fourteenth of the noise variance there, which is why Q3's blend leaned back toward the input at raw.
/// </para>
/// </summary>
/// <remarks>
/// The correlations come from the noise check (<see cref="NoiseDiagnostics"/>) on the same frame: (Right1, Right2) for x and
/// (Down1, Down2) for y. Its 16 px tiles bias them low, ρ₂ most, but ρ₂'s coefficient is a quarter of ρ₁'s. Each g is clamped
/// at 0 before the product, so two negative gains (ρ₁ near 1) can't multiply into a spurious positive α, and α is floored at
/// <see cref="AlphaFloor"/>, which caps the correction at 20× in variance (√20 ≈ 4.47× in noise SD) where the formula is
/// ill-conditioned. There is no ceiling: α above 1 (negative ρ̂₁) lowers the estimate, as it should for anti-correlated
/// noise, which Immerkær overestimates. Correlations don't depend on units, and Immerkær's σ scales with them, so σ²_N3 is
/// in the frame's own units, like σ²_N2.
/// </remarks>
public static class CorrelatedNoise
{
    /// <summary>α never goes below this (owner, call 1): the correction is at most 20× in variance.</summary>
    public const double AlphaFloor = 0.05;

    /// <summary>One axis's gain g = 6 − 8 ρ₁ + 2 ρ₂, clamped at 0.</summary>
    /// <param name="rho1">The correlation at one pixel along the axis.</param>
    /// <param name="rho2">The correlation at two pixels along the axis.</param>
    public static double AxisGain(double rho1, double rho2) => Math.Max(0.0, 6 - 8 * rho1 + 2 * rho2);

    /// <summary>α = max(<see cref="AlphaFloor"/>, g_x · g_y / 36), each g clamped at 0 first. With every ρ at 0 it is exactly 1.</summary>
    /// <param name="right1">ρ₁ along x.</param>
    /// <param name="right2">ρ₂ along x.</param>
    /// <param name="down1">ρ₁ along y.</param>
    /// <param name="down2">ρ₂ along y.</param>
    public static double Attenuation(double right1, double right2, double down1, double down2) =>
        Math.Max(AlphaFloor, AxisGain(right1, right2) * AxisGain(down1, down2) / 36);

    /// <summary>α from a noise check's reading.</summary>
    /// <param name="d">The noise check on the frame.</param>
    public static double Attenuation(NoiseDiagnosis d) => Attenuation(d.Right1, d.Right2, d.Down1, d.Down2);

    /// <summary>
    /// N3 on one frame: Immerkær's σ̂² divided by α from the noise check on the same frame. A frame the noise check can't judge
    /// (too few tiles) keeps Immerkær's estimate (α = 1).
    /// </summary>
    /// <param name="frame">The frame, in any units (the blend passes it normalized).</param>
    public static CorrelatedNoiseEstimate Estimate(GrayImage frame)
    {
        double sigma = Metrics.EstimateNoiseSigma(frame);
        double immerkaer = sigma * sigma;
        NoiseDiagnosis? d = null;
        double alpha = 1.0;
        try
        {
            d = NoiseDiagnostics.Diagnose(frame);
            alpha = Attenuation(d);
        }
        catch (ArgumentException) { }
        return new CorrelatedNoiseEstimate(immerkaer / alpha, immerkaer, alpha, d);
    }
}
