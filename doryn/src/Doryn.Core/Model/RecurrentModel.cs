using System.Buffers;
using Doryn.Tensors;

namespace Doryn.Model;

/// <summary>
/// A loaded DORYN model: immutable weights and RoPE tables, safe to share across threads. It holds no per-request state;
/// every request runs in its own <see cref="InferenceSession"/>.
/// </summary>
public sealed class RecurrentModel
{
    public RecurrentModel(ModelWeights weights)
    {
        Weights = weights;
        Config = weights.Config.Validated();
        Rope = new RopeTable(Config.MaxSeqLen, Config.HeadDim, Config.RopeTheta);
    }

    public ModelWeights Weights { get; }
    public ModelConfig Config { get; }
    internal RopeTable Rope { get; }

    /// <param name="probe">B-14's seam (<see cref="ILatentProbe"/>): only <c>doryn probe-a2</c> passes one.</param>
    public InferenceSession StartSession(int maxPositions, ILatentTraceSink? trace = null, bool poison = false, ArrayPool<float>? pool = null,
                                         ILatentProbe? probe = null)
        => new(this, maxPositions, trace, poison, pool, probe);
}

/// <summary>
/// One request's state: the scratch arena, which holds every activation and the KV cache. Feed tokens with
/// <see cref="Step"/>; read <see cref="Logits"/> and <see cref="LastThought"/>. Disposing zeroes the arena and returns it to
/// the pool, so nothing survives the request.
/// </summary>
public sealed class InferenceSession : IDisposable
{
    private readonly RecurrentModel _model;
    private readonly ScratchArena _arena;
    private readonly ILatentTraceSink? _trace;
    private readonly ILatentProbe? _probe;
    private readonly ArenaSlice _x, _e, _h, _hPrev, _concat, _tmp, _normed, _q, _attnOut, _gate, _up, _scores, _logits, _lensLogits;
    private readonly ArenaSlice[] _keys, _values;

    internal InferenceSession(RecurrentModel model, int maxPositions, ILatentTraceSink? trace, bool poison, ArrayPool<float>? pool,
                              ILatentProbe? probe = null)
    {
        var c = model.Config;
        if (maxPositions < 1 || maxPositions > c.MaxSeqLen)
            throw new ArgumentOutOfRangeException(nameof(maxPositions), $"must be in 1..{c.MaxSeqLen}");
        _model = model;
        _trace = trace;
        _probe = probe;
        MaxPositions = maxPositions;
        _arena = new ScratchArena(PlannedFloats(c, maxPositions), poison, pool);
        int d = c.DModel;
        _x = _arena.Allocate(d);
        _e = _arena.Allocate(d);
        _h = _arena.Allocate(d);
        _hPrev = _arena.Allocate(d);
        _concat = _arena.Allocate(2 * d);
        _tmp = _arena.Allocate(d);
        _normed = _arena.Allocate(d);
        _q = _arena.Allocate(c.AttnWidth);
        _attnOut = _arena.Allocate(c.AttnWidth);
        _gate = _arena.Allocate(c.FfnDim);
        _up = _arena.Allocate(c.FfnDim);
        _scores = _arena.Allocate(maxPositions);
        _logits = _arena.Allocate(c.VocabSize);
        _lensLogits = _arena.Allocate(c.VocabSize);
        _keys = new ArenaSlice[c.TotalLayers];
        _values = new ArenaSlice[c.TotalLayers];
        for (int l = 0; l < c.TotalLayers; l++)
        {
            _keys[l] = _arena.Allocate(maxPositions * c.KvWidth);
            _values[l] = _arena.Allocate(maxPositions * c.KvWidth);
        }
    }

    /// <summary>Floats a session needs: exactly what the constructor allocates (the gates check the arena's high-water mark).</summary>
    public static int PlannedFloats(ModelConfig c, int maxPositions)
    {
        int d = c.DModel;
        int[] scratch = [d, d, d, d, 2 * d, d, d, c.AttnWidth, c.AttnWidth, c.FfnDim, c.FfnDim, maxPositions, c.VocabSize, c.VocabSize];
        long total = scratch.Sum(n => (long)ScratchArena.Align(n)) + 2L * c.TotalLayers * ScratchArena.Align(maxPositions * c.KvWidth);
        return checked((int)total);
    }

    public int MaxPositions { get; }

    /// <summary>The next position to fill (= tokens fed so far).</summary>
    public int Position { get; private set; }

    /// <summary>Logits for the token after the last one fed.</summary>
    public ReadOnlySpan<float> Logits => _arena[_logits];

    /// <summary>What the loop did at the last position fed.</summary>
    public ThoughtRecord LastThought { get; private set; }

    internal ScratchArena Arena => _arena;

    /// <summary>
    /// Feeds one token at <see cref="Position"/>: prelude, the latent loop (adaptive under <paramref name="policy"/> when
    /// <paramref name="thought"/>, otherwise TokenSteps iterations), coda and the tied head.
    /// </summary>
    public void Step(int token, bool thought, HaltingPolicy policy)
    {
        var c = _model.Config;
        var w = _model.Weights;
        if ((uint)token >= (uint)c.VocabSize) throw new ArgumentOutOfRangeException(nameof(token));
        if (Position >= MaxPositions) throw new InvalidOperationException($"context full ({MaxPositions} positions)");
        if (thought) policy.Validated();
        int pos = Position, d = c.DModel;
        var a = _arena;
        Span<float> x = a[_x], e = a[_e], h = a[_h], hPrev = a[_hPrev], concat = a[_concat];
        var scratch = new BlockScratch
        {
            Normed = a[_normed], Q = a[_q], AttnOut = a[_attnOut], Tmp = a[_tmp], Gate = a[_gate], Up = a[_up], Scores = a[_scores],
        };

        w.Embed.Span.Slice(token * d, d).CopyTo(x);
        for (int l = 0; l < c.PreludeLayers; l++)
            TransformerBlock.Forward(w.Prelude[l], c, _model.Rope, scratch, a[_keys[l]], a[_values[l]], pos, x);
        x.CopyTo(e);
        e.CopyTo(h);                                                     // h₀ = e

        int maxSteps = thought ? policy.MaxSteps : c.TokenSteps;
        int minSteps = thought ? policy.MinSteps : c.TokenSteps;
        int t = 0;
        float pHalt, delta;
        HaltReason reason;
        while (true)
        {
            t++;
            h.CopyTo(hPrev);
            if (thought && _probe is not null) _probe.Input(pos, t, hPrev);   // B-14: the state this iteration carries in
            hPrev.CopyTo(concat[..d]);                                   // the state goes back in, never through the vocabulary
            e.CopyTo(concat[d..]);                                       // and the prelude's output is re-injected every step
            w.Adapter.Apply(concat, x);
            for (int l = 0; l < c.CoreLayers; l++)
            {
                int layer = c.PreludeLayers + l;
                TransformerBlock.Forward(w.Core[l], c, _model.Rope, scratch, a[_keys[layer]], a[_values[layer]], pos, x);
            }
            Kernels.RmsNorm(x, w.StateNorm.Span, c.RmsEps, h);
            if (thought && _probe is not null) _probe.State(pos, t, h, e);
            pHalt = DetMath.Sigmoid(Lanes.Dot(w.HaltW.Span, h) + w.HaltB);
            delta = Kernels.L2Distance(h, hPrev);
            if (thought && _trace is not null) _trace.OnStep(Lens(pos, t, pHalt, delta, h));

            if (!thought)
            {
                if (t >= maxSteps) { reason = HaltReason.TokenSteps; break; }
                continue;
            }
            if (t >= minSteps && pHalt >= policy.HaltThreshold) { reason = HaltReason.HaltHead; break; }
            if (t >= minSteps && delta <= policy.ConvergenceEpsilon) { reason = HaltReason.Converged; break; }
            if (t >= maxSteps) { reason = HaltReason.MaxSteps; break; }
        }

        h.CopyTo(x);
        for (int l = 0; l < c.CodaLayers; l++)
        {
            int layer = c.PreludeLayers + c.CoreLayers + l;
            TransformerBlock.Forward(w.Coda[l], c, _model.Rope, scratch, a[_keys[layer]], a[_values[layer]], pos, x);
        }
        Kernels.RmsNorm(x, w.FinalNorm.Span, c.RmsEps, scratch.Normed);
        Kernels.MatMul(ReadOnlyTensorSpan.Vector(scratch.Normed), new ReadOnlyTensorSpan(w.Embed.Span, c.VocabSize, d),
                       TensorSpan.Vector(a[_logits]));

        LastThought = new ThoughtRecord(pos, token, t, reason, pHalt, delta);
        Position = pos + 1;
    }

    /// <summary>Logit Lens at one latent step: FinalNorm(h_t)·Embedᵀ → softmax → top-k. Uses its own scratch, so it can't change results.</summary>
    private LatentStep Lens(int pos, int step, float pHalt, float delta, ReadOnlySpan<float> h)
    {
        var c = _model.Config;
        var normed = new float[c.DModel];
        Kernels.RmsNorm(h, _model.Weights.FinalNorm.Span, c.RmsEps, normed);
        var lens = _arena[_lensLogits];
        Kernels.MatMul(ReadOnlyTensorSpan.Vector(normed), new ReadOnlyTensorSpan(_model.Weights.Embed.Span, c.VocabSize, c.DModel),
                       TensorSpan.Vector(lens));
        Kernels.Softmax(lens);
        var probs = lens.ToArray();
        var top = Enumerable.Range(0, probs.Length).Select(i => new LensToken(i, probs[i]))
            .OrderByDescending(t => t.Probability).ThenBy(t => t.Token).Take(_trace!.TopK).ToList();
        return new LatentStep(pos, step, pHalt, delta, top);
    }

    public void Dispose() => _arena.Dispose();
}
