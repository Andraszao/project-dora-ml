using Doryn.Model;
using Doryn.Tensors;
using Xunit;

namespace Doryn.Tests;

/// <summary>
/// B-14's seam (PATHWAY.md §12): a probe that only observes changes no bit of a decode; the states it records are the
/// loop's own (h₀ = e, and each h_t gives the trace's lens, delta and p_halt); a patch replaces only the state its
/// iteration carries in, so the iterations before it are untouched.
/// </summary>
[Trait(Bricks.Trait, Bricks.Model)]
public class LatentProbeTests
{
    private static readonly GenerationRequest Six = new()
    {
        Prompt = "add 2 and 3", MaxNewTokens = 32, Mode = GenerationMode.Plan, MinThoughtSteps = 6, MaxThoughtSteps = 6,
    };

    [Fact]
    public void AnObservingProbeChangesNothing()
    {
        var g = new Generator(Models.Tiny());
        var requests = new[]
        {
            Six,
            Six with { MinThoughtSteps = 1, MaxThoughtSteps = 4 },
            Six with { Mode = GenerationMode.TracePlan, MaxTraceBytes = 8, MinThoughtSteps = 2, MaxThoughtSteps = 2 },
        };
        foreach (var request in requests)
        {
            var plain = g.Generate(request);
            var probe = new LatentStateRecorder();
            var probed = g.Generate(request, probe: probe);
            Assert.Equal(plain.Fingerprint(), probed.Fingerprint());
            Assert.Equal(plain.Text, probed.Text);
            Assert.Equal(probed.Thoughts.Single().Steps, probe.States.Count);
            Assert.Equal(probed.Thoughts.Single().Position, probe.Position);
            Assert.Equal(0, probe.Patched);
        }
    }

    [Fact]
    public void TheRecordedStatesAreTheLoopsOwn()
    {
        var model = Models.Tiny(WeightDType.F32);
        var c = model.Config;
        var g = new Generator(model);
        var probe = new LatentStateRecorder();
        var r = g.Generate(Six with { TraceLatent = true, TraceTopK = c.VocabSize }, probe: probe);
        Assert.Equal(6, probe.States.Count);
        Assert.Equal(6, r.Trace!.Count);
        for (int t = 0; t < 6; t++)
        {
            // The Logit Lens recomputed from the recorded h_t is the trace's, bit for bit.
            var normed = new float[c.DModel];
            Kernels.RmsNorm(probe.States[t], model.Weights.FinalNorm.Span, c.RmsEps, normed);
            var lens = new float[c.VocabSize];
            Kernels.MatMul(ReadOnlyTensorSpan.Vector(normed), new ReadOnlyTensorSpan(model.Weights.Embed.Span, c.VocabSize, c.DModel),
                           TensorSpan.Vector(lens));
            Kernels.Softmax(lens);
            Assert.Equal(c.VocabSize, r.Trace[t].Top.Count);
            foreach (var token in r.Trace[t].Top) Assert.Equal(lens[token.Token], token.Probability);
            Assert.Equal(r.Trace[t].PHalt, DetMath.Sigmoid(Lanes.Dot(model.Weights.HaltW.Span, probe.States[t]) + model.Weights.HaltB));
            // Each iteration carries in the one before it; the first carries in e.
            Assert.Equal(r.Trace[t].Delta, Kernels.L2Distance(probe.States[t], t == 0 ? probe.Prelude! : probe.States[t - 1]));
        }
    }

    [Fact]
    public void APatchReplacesOnlyTheStateItsIterationCarriesIn()
    {
        var g = new Generator(Models.Tiny(WeightDType.F32));
        var a = new LatentStateRecorder();
        g.Generate(Six with { Prompt = "shout hello" }, probe: a);
        var b = new LatentStateRecorder();
        var plainB = g.Generate(Six, probe: b);
        Assert.NotEqual(a.States[4], b.States[4]);

        // B's own h₅ carried into its sixth iteration changes nothing.
        var identity = new LatentStateRecorder(6, b.States[4]);
        Assert.Equal(plainB.Fingerprint(), g.Generate(Six, probe: identity).Fingerprint());
        Assert.Equal(1, identity.Patched);

        // A's h₅: iterations 1 to 5 and e are B's own; the sixth starts from Adapter([h₅ᴬ ; e_B]).
        var patched = new LatentStateRecorder(6, a.States[4]);
        var r = g.Generate(Six, probe: patched);
        Assert.Equal(1, patched.Patched);
        Assert.Equal(b.Prelude, patched.Prelude);
        for (int t = 0; t < 5; t++) Assert.Equal(b.States[t], patched.States[t]);
        Assert.NotEqual(b.States[5], patched.States[5]);
        Assert.Equal(r.Thoughts.Single().Delta, Kernels.L2Distance(patched.States[5], a.States[4]));

        // A patch for an iteration that never runs is never applied.
        var late = new LatentStateRecorder(6, a.States[4]);
        Assert.Equal(g.Generate(Six with { MinThoughtSteps = 4, MaxThoughtSteps = 4 }).Fingerprint(),
                     g.Generate(Six with { MinThoughtSteps = 4, MaxThoughtSteps = 4 }, probe: late).Fingerprint());
        Assert.Equal(0, late.Patched);
    }

    [Fact]
    public void ARecorderReadsOneThoughtPositionAndRefusesABadPatch()
    {
        var model = Models.Tiny();
        using (var s = model.StartSession(8, probe: new LatentStateRecorder()))
        {
            s.Step(SpecialTokens.Bot, true, HaltingPolicy.Fixed(2));
            Assert.Throws<InvalidOperationException>(() => s.Step(SpecialTokens.Bot, true, HaltingPolicy.Fixed(2)));
        }
        using (var s = model.StartSession(8, probe: new LatentStateRecorder(1, new float[3])))
            Assert.Throws<ArgumentException>(() => s.Step(SpecialTokens.Bot, true, HaltingPolicy.Fixed(2)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LatentStateRecorder(0, new float[model.Config.DModel]));
    }
}
