using Doryn.Tensors;
using Doryn.Training;
using Xunit;

namespace Doryn.Tests;

/// <summary>B-11's leakage audit (PATHWAY.md §3.5): normalisation, windows, short texts, separators, every split pair.</summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class OverlapAuditTests
{
    private static AuditItem[] Items(string prefix, params string[] texts) =>
        texts.Select((t, i) => new AuditItem($"{prefix}{i}", t)).ToArray();

    private static OverlapReport Audit(string held, string seen, int n = OverlapAudit.RequestN) =>
        OverlapAudit.Compare("test", Items("x", held), "train", Items("t", seen), n);

    [Fact]
    public void TokensAreLowerCaseRunsOfLettersAndDigitsWithFullWidthFolded()
    {
        Assert.Equal(["upper", "case", "the", "text", "please"], OverlapAudit.Tokens("Upper-CASE the ＴＥＸＴ,\u3000please!"));
        // No NFKC (PATHWAY.md §12): a superscript separates, and a combining mark stays in its token.
        Assert.Equal(["x", "cafe\u0301", "42"], OverlapAudit.Tokens("x² cafe\u0301 (42)"));
        Assert.Empty(OverlapAudit.Tokens(" -- !? "));
    }

    [Fact]
    public void GramsAreTheDistinctWindowsInTextOrderOrTheWholeShortText()
    {
        Assert.Equal(["a b c d", "b c d e"], OverlapAudit.Grams("a b c d e", 4));
        Assert.Equal(["a b c d"], OverlapAudit.Grams("A, b; c. D!", 4));
        Assert.Equal(["a b c"], OverlapAudit.Grams("a b c", 4));
        Assert.Equal(["a b", "b a"], OverlapAudit.Grams("a b a b a b", 2));
        Assert.Equal(["hello world again"], OverlapAudit.Grams("Hello, world... again", OverlapAudit.WholeText));
    }

    [Fact]
    public void FourSharedTokensAnywhereAreAnOverlapAndThreeAreNot()
    {
        var report = Audit("please shout this text to me", "kindly shout this text to everyone");
        var overlap = Assert.Single(report.Overlaps);
        Assert.Equal(new Overlap("x0", "t0", "shout this text to", 1), overlap);
        Assert.False(report.Clean);

        Assert.True(Audit("convert the text to capitals", "turn the text to upper case").Clean);
    }

    [Fact]
    public void TheLastWindowOfEitherTextCounts()
    {
        Assert.False(Audit("first of all do a b c d", "a b c d").Clean);   // the seen text is exactly one window
        Assert.Equal("three four five six", Assert.Single(Audit("one two three four five six", "nine three four five six").Overlaps).Gram);
    }

    [Fact]
    public void CaseWidthAndPunctuationDoNotHideAnOverlap()
    {
        Assert.False(Audit("UPPERCASE the words: Hello World!", "uppercase the words hello world").Clean);
        Assert.False(Audit("ＭＡＫＥ ＩＴ ＬＯＵＤ ＮＯＷ", "make it loud now").Clean);
    }

    [Fact]
    public void TokenBoundariesSurviveTheJoin()
    {
        Assert.True(Audit("ab c d e", "a bc d e").Clean);
        Assert.True(Audit("ab c", "a bc").Clean);
    }

    [Fact]
    public void AShortTextIsComparedWhole()
    {
        Assert.Equal("uppercase it", Assert.Single(Audit("Uppercase it!", "uppercase it").Overlaps).Gram);
        Assert.True(Audit("please uppercase it", "uppercase it").Clean);   // containment isn't flagged (PATHWAY.md §3.5)
    }

    [Fact]
    public void TheValueAuditFlagsOnlyEqualValues()
    {
        var values = OverlapAudit.Compare("test", Items("x", "Hello, World", "hello world again", "42"),
                                          "train", Items("t", "hello world", "4 2"), OverlapAudit.WholeText);
        Assert.Equal(["x0"], values.OverlappingHeld);
    }

    [Fact]
    public void EverySplitPairIsAudited()
    {
        var train = Items("t", "a b c d e", "f g h i");
        var validation = Items("v", "q a b c d", "r s t u");
        var test = Items("x", "w f g h i", "r s t u now", "nothing shared here at all");
        var audit = OverlapAudit.Splits(train, validation, test, OverlapAudit.RequestN);
        Assert.Equal(["v0"], audit.ValidationVsTrain.OverlappingHeld);
        Assert.Equal(["x0"], audit.TestVsTrain.OverlappingHeld);
        Assert.Equal(["x1"], audit.TestVsValidation.OverlappingHeld);
        Assert.False(audit.Clean);

        Assert.True(OverlapAudit.Splits(Items("t", "a b c d"), Items("v", "e f g h"), Items("x", "i j k l"), 4).Clean);
    }

    [Fact]
    public void FindingsAreOrderedAndCountSharedGrams()
    {
        var report = OverlapAudit.Compare("test", Items("x", "k l m n o p", "a b c d e f"),
                                          "train", Items("t", "zz k l m n", "b c d e f g", "a b c d"), 4);
        Assert.Equal([("x0", "t0", "k l m n", 1), ("x1", "t1", "b c d e", 2), ("x1", "t2", "a b c d", 1)],
                     report.Overlaps.Select(o => (o.Held, o.Seen, o.Gram, o.Shared)));
    }

    [Fact]
    public void TheAuditRefusesWhatItCannotCheck()
    {
        Assert.Throws<ArgumentException>(() => OverlapAudit.Grams("?!", 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => OverlapAudit.Grams("a b", 0));
        Assert.Throws<ArgumentException>(() => OverlapAudit.Compare("test", Items("x", "a", "b").Select(i => i with { Id = "same" }).ToArray(),
                                                                    "train", Items("t", "c"), 4));
        Assert.Throws<ArgumentException>(() => OverlapAudit.Compare("test", [new AuditItem("", "a")], "train", Items("t", "c"), 4));
        Assert.Throws<ArgumentException>(() => OverlapAudit.Splits(Items("e", "a b"), Items("e", "c d"), Items("x", "e f"), 4));
    }
}

/// <summary>
/// B-11's optimizer (PATHWAY.md §5): Adam against a double-precision reference of its equations, bias correction,
/// moments that persist (v1's bug), global-norm clipping, a learning rate that can't rise, non-finite gradients refused,
/// and a pinned hash so the arithmetic can't change by accident.
/// </summary>
[Trait(Bricks.Trait, Bricks.Training)]
public class AdamOptimizerTests
{
    /// <summary>Kingma and Ba's update in double, with the same clipping rule, as an independent reference.</summary>
    private sealed class Reference(int n, double b1, double b2, double eps, double? clip)
    {
        public readonly double[] M = new double[n], V = new double[n];
        public int T;

        public void Apply(double[] p, ReadOnlySpan<float> gradient, double lr)
        {
            double norm = 0;
            foreach (float g in gradient) norm += (double)g * g;
            norm = Math.Sqrt(norm);
            double scale = clip is { } c && norm > c ? c / norm : 1;
            T++;
            for (int i = 0; i < p.Length; i++)
            {
                double g = gradient[i] * scale;
                M[i] = b1 * M[i] + (1 - b1) * g;
                V[i] = b2 * V[i] + (1 - b2) * g * g;
                double mHat = M[i] / (1 - Math.Pow(b1, T)), vHat = V[i] / (1 - Math.Pow(b2, T));
                p[i] -= lr * mHat / (Math.Sqrt(vHat) + eps);
            }
        }
    }

    /// <summary>Step t's gradient: seeded values whose size cycles over three orders of magnitude, so clipping both acts and doesn't.</summary>
    private static float[] Gradient(SplitMix64 rng, int n, int step)
    {
        var g = new float[n];
        rng.Fill(g, step % 3 == 0 ? 0.01f : step % 3 == 1 ? 1f : 50f);
        return g;
    }

    [Fact]
    public void FollowsTheDoublePrecisionReferenceThroughClippingAndALoweredRate()
    {
        const int n = 64;
        var rng = new SplitMix64(5);
        var p = new float[n];
        rng.Fill(p, 1f);
        var q = p.Select(x => (double)x).ToArray();
        var adam = new AdamOptimizer(n, 0.01f) { ClipNorm = 1f };
        var reference = new Reference(n, adam.Beta1, adam.Beta2, adam.Epsilon, 1.0);
        for (int step = 0; step < 60; step++)
        {
            if (step == 30) adam.LearningRate = 0.004f;
            var g = Gradient(rng, n, step);
            adam.Apply(p, g);
            reference.Apply(q, g, adam.LearningRate);
            for (int i = 0; i < n; i++)
                Assert.True(Math.Abs(p[i] - q[i]) < 2e-5, $"step {step + 1}, parameter {i}: {p[i]:R} against the reference's {q[i]:R}");
        }
        Assert.Equal(60, adam.Step);
    }

    [Fact]
    public void TheFirstStepMovesEachParameterByTheLearningRateWhateverTheGradientsSize()
    {
        // Bias correction makes m̂ = g and v̂ = g² at t = 1, so the step is lr · g / (|g| + ε): about lr, for any |g|.
        var p = new float[] { 0, 0, 0, 0 };
        var adam = new AdamOptimizer(4, 1e-3f);
        adam.Apply(p, [1e-2f, -1e3f, 0.5f, 0f]);
        Assert.Equal(-1e-3f, p[0], 1e-8f);
        Assert.Equal(1e-3f, p[1], 1e-8f);
        Assert.Equal(-1e-3f, p[2], 1e-8f);
        Assert.Equal(0f, p[3]);
    }

    [Fact]
    public void TheMomentsPersistBetweenSteps()
    {
        // v1 made a fresh optimizer for every feedback click. Here two optimizers that saw different first gradients
        // must take different second steps on the same gradient.
        float[] SecondStep(float first)
        {
            var p = new float[] { 0f, 0f };
            var adam = new AdamOptimizer(2, 1e-2f);
            adam.Apply(p, [first, first]);
            var before = (float[])p.Clone();
            adam.Apply(p, [1f, 1f]);
            return [p[0] - before[0], p[1] - before[1]];
        }
        Assert.NotEqual(SecondStep(-1f)[0], SecondStep(1f)[0]);
    }

    [Fact]
    public void ClippingRescalesOnlyGradientsAboveTheNormAndKeepsTheirDirection()
    {
        const int n = 16;
        var start = new float[n];
        new SplitMix64(3).Fill(start, 1f);

        // Below the norm: bit for bit what an optimizer without clipping does.
        var clipped = (float[])start.Clone();
        var plain = (float[])start.Clone();
        var a = new AdamOptimizer(n, 1e-2f) { ClipNorm = 100f };
        var b = new AdamOptimizer(n, 1e-2f);
        var rng = new SplitMix64(4);
        for (int step = 0; step < 5; step++)
        {
            var g = new float[n];
            rng.Fill(g, 1f);
            a.Apply(clipped, g);
            b.Apply(plain, g);
        }
        Assert.Equal(plain, clipped);

        // Above the norm: what an optimizer without clipping does with the gradient scaled to norm 1 first.
        clipped = (float[])start.Clone();
        plain = (float[])start.Clone();
        a = new AdamOptimizer(n, 1e-2f) { ClipNorm = 1f };
        b = new AdamOptimizer(n, 1e-2f);
        rng = new SplitMix64(4);
        float[] sizes = [10f, 300f, 2f, 45f, 7f];
        foreach (float size in sizes)
        {
            var g = new float[n];
            rng.Fill(g, size);
            double norm = a.Apply(clipped, g);
            Assert.True(norm > 1);
            b.Apply(plain, g.Select(x => (float)(x / norm)).ToArray());
        }
        for (int i = 0; i < n; i++) Assert.Equal(plain[i], clipped[i], 1e-6f);

        Assert.Equal(5.0, new AdamOptimizer(2, 1e-3f) { ClipNorm = 1f }.Apply(new float[2], [3f, 4f]), 12);
    }

    [Fact]
    public void TheLearningRateCanFallButNeverRise()
    {
        var adam = new AdamOptimizer(1, 1e-3f);
        adam.LearningRate = 1e-3f;
        adam.LearningRate = 5e-4f;
        var refused = Assert.Throws<InvalidOperationException>(() => adam.LearningRate = 6e-4f);
        Assert.Contains("never rises", refused.Message);
        Assert.Equal(5e-4f, adam.LearningRate);
        foreach (float bad in new[] { 0f, -1e-3f, float.NaN, float.PositiveInfinity })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => adam.LearningRate = bad);
            Assert.Throws<ArgumentOutOfRangeException>(() => new AdamOptimizer(1, bad));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => new AdamOptimizer(1, 1e-3f) { Beta1 = 1f });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AdamOptimizer(1, 1e-3f) { ClipNorm = 0f });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AdamOptimizer(0, 1e-3f));
    }

    [Fact]
    public void ANonFiniteGradientIsRefusedBeforeAnythingChanges()
    {
        foreach (float poison in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            var p = new float[] { 1f, 2f, 3f };
            var adam = new AdamOptimizer(3, 1e-2f) { ClipNorm = 1f };
            Assert.Throws<ArgumentException>(() => adam.Apply(p, [0.5f, poison, 0.5f]));
            Assert.Equal([1f, 2f, 3f], p);
            Assert.Equal(0, adam.Step);

            // The refused call left no trace: the next step is a fresh optimizer's first step.
            var fresh = new float[] { 1f, 2f, 3f };
            new AdamOptimizer(3, 1e-2f) { ClipNorm = 1f }.Apply(fresh, [0.5f, -0.25f, 0.5f]);
            adam.Apply(p, [0.5f, -0.25f, 0.5f]);
            Assert.Equal(fresh, p);
        }
        Assert.Throws<ArgumentException>(() => new AdamOptimizer(3, 1e-3f).Apply(new float[3], new float[2]));
    }

    /// <summary>
    /// A2-O (PATHWAY §12, 2026-12-12): after a reset the optimizer is a fresh one at the current rate, bit for bit, on
    /// the same weights and for every later step. The settings and the rate survive it, and the rate still can't rise.
    /// </summary>
    [Fact]
    public void AResetOptimizerIsAFreshOneOnTheSameWeights()
    {
        const int n = 300;
        var rng = new SplitMix64(17);
        var p = new float[n];
        rng.Fill(p, 1f);
        AdamOptimizer Make(float lr) => new(n, lr) { ClipNorm = 1f, Beta1 = 0.8f, Beta2 = 0.99f, Epsilon = 1e-6f };
        var adam = Make(1e-2f);
        for (int step = 0; step < 7; step++) adam.Apply(p, Gradient(rng, n, step));
        adam.LearningRate = 4e-3f;
        adam.Reset();
        var (m, v, t, b1, b2, lr) = adam.State;
        Assert.Equal((0L, 1.0, 1.0, 4e-3f), (t, b1, b2, lr));
        Assert.All(m.Concat(v), x => Assert.Equal(0, BitConverter.SingleToInt32Bits(x)));
        Assert.Equal((1f, 0.8f, 0.99f, 1e-6f), (adam.ClipNorm, adam.Beta1, adam.Beta2, adam.Epsilon));

        var fresh = Make(4e-3f);
        var q = (float[])p.Clone();
        static int[] Bits(float[] a) => [.. a.Select(BitConverter.SingleToInt32Bits)];
        for (int step = 0; step < 5; step++)
        {
            var g = Gradient(rng, n, step);
            Assert.Equal(fresh.Apply(q, g), adam.Apply(p, g));
            Assert.Equal(Bits(q), Bits(p));
        }
        var (fm, fv, ft, fb1, fb2, _) = fresh.State;
        (m, v, t, b1, b2, _) = adam.State;
        Assert.Equal(Bits(fm), Bits(m));
        Assert.Equal(Bits(fv), Bits(v));
        Assert.Equal((5L, 5L, fb1, fb2), (ft, t, b1, b2));
        Assert.Throws<InvalidOperationException>(() => adam.LearningRate = 5e-3f);
    }

    [Fact]
    public void TwoHundredStepsGiveThePinnedBits()
    {
        const int n = 1000;
        var rng = new SplitMix64(11);
        var p = new float[n];
        rng.Fill(p, 1f);
        var adam = new AdamOptimizer(n, 1e-3f) { ClipNorm = 1f };
        for (int step = 0; step < 200; step++)
        {
            if (step == 100) adam.LearningRate = 5e-4f;
            if (step == 150) adam.LearningRate = 1e-4f;
            adam.Apply(p, Gradient(rng, n, step));
        }
        var hash = new Fnv64();
        hash.Add(p);
        Assert.Equal(Golden.Adam, hash.Value.ToString("x16"));
    }
}
