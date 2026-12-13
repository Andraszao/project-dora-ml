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
    /// <param name="prefillRows">B-16: positions <see cref="InferenceSession.Prefill"/> may feed at once; 0 (the default)
    /// allocates nothing for it, so the arena is exactly as before.</param>
    public InferenceSession StartSession(int maxPositions, ILatentTraceSink? trace = null, bool poison = false, ArrayPool<float>? pool = null,
                                         ILatentProbe? probe = null, int prefillRows = 0)
        => new(this, maxPositions, trace, poison, pool, probe, prefillRows);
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
    private readonly ArenaSlice _rowX, _rowE, _rowH, _rowConcat, _rowNormed, _rowQ, _rowAttn, _rowTmp, _rowGate, _rowUp;   // B-16

    internal InferenceSession(RecurrentModel model, int maxPositions, ILatentTraceSink? trace, bool poison, ArrayPool<float>? pool,
                              ILatentProbe? probe = null, int prefillRows = 0)
    {
        var c = model.Config;
        if (maxPositions < 1 || maxPositions > c.MaxSeqLen)
            throw new ArgumentOutOfRangeException(nameof(maxPositions), $"must be in 1..{c.MaxSeqLen}");
        if (prefillRows < 0 || prefillRows > maxPositions)
            throw new ArgumentOutOfRangeException(nameof(prefillRows), $"must be in 0..{maxPositions}");
        _model = model;
        _trace = trace;
        _probe = probe;
        MaxPositions = maxPositions;
        PrefillRows = prefillRows;
        _arena = new ScratchArena(PlannedFloats(c, maxPositions, prefillRows), poison, pool);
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
        if (prefillRows > 0)
        {
            _rowX = _arena.Allocate(prefillRows * d);
            _rowE = _arena.Allocate(prefillRows * d);
            _rowH = _arena.Allocate(prefillRows * d);
            _rowConcat = _arena.Allocate(prefillRows * 2 * d);
            _rowNormed = _arena.Allocate(prefillRows * d);
            _rowQ = _arena.Allocate(prefillRows * c.AttnWidth);
            _rowAttn = _arena.Allocate(prefillRows * c.AttnWidth);
            _rowTmp = _arena.Allocate(prefillRows * d);
            _rowGate = _arena.Allocate(prefillRows * c.FfnDim);
            _rowUp = _arena.Allocate(prefillRows * c.FfnDim);
        }
    }

    /// <summary>Floats a session needs: exactly what the constructor allocates (the gates check the arena's high-water mark).</summary>
    public static int PlannedFloats(ModelConfig c, int maxPositions, int prefillRows = 0)
    {
        int d = c.DModel;
        int[] scratch = [d, d, d, d, 2 * d, d, d, c.AttnWidth, c.AttnWidth, c.FfnDim, c.FfnDim, maxPositions, c.VocabSize, c.VocabSize];
        long total = scratch.Sum(n => (long)ScratchArena.Align(n)) + 2L * c.TotalLayers * ScratchArena.Align(maxPositions * c.KvWidth);
        if (prefillRows > 0)
        {
            int[] rows = [d, d, d, 2 * d, d, c.AttnWidth, c.AttnWidth, d, c.FfnDim, c.FfnDim];
            total += rows.Sum(n => (long)ScratchArena.Align(prefillRows * n));
        }
        return checked((int)total);
    }

    public int MaxPositions { get; }

    /// <summary>B-16: the most positions <see cref="Prefill"/> feeds at once (0: none).</summary>
    public int PrefillRows { get; }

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
            if (t >= minSteps && Convergence.Reached(delta, h, policy.RelativeConvergence)) { reason = HaltReason.Converged; break; }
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

    /// <summary>
    /// B-16: feeds <paramref name="tokens"/> as ordinary positions (<c>thought: false</c>) from <see cref="Position"/>, with
    /// the result <see cref="Step"/> gives one token at a time, bit for bit: the same KV cache, <see cref="Logits"/> and
    /// <see cref="LastThought"/>. Each matrix is read once for the whole run (<see cref="WeightMatrix.ApplyRows"/>) and only
    /// the last position goes through the head, whose logits are the only ones a caller can read. With TokenSteps = 1 the
    /// core runs layer by layer over the run as well. With more, a position's iterations overwrite its core KV slots and
    /// the next position attends to the last of them, so the core runs one position at a time, as Step does.
    /// </summary>
    public void Prefill(ReadOnlySpan<int> tokens)
    {
        var c = _model.Config;
        var w = _model.Weights;
        int n = tokens.Length;
        if (n == 0) return;
        if (n > PrefillRows) throw new ArgumentException($"{n} tokens; this session prefills at most {PrefillRows} at once");
        if (Position + n > MaxPositions) throw new InvalidOperationException($"context full ({MaxPositions} positions)");
        foreach (int token in tokens)
            if ((uint)token >= (uint)c.VocabSize) throw new ArgumentOutOfRangeException(nameof(tokens));
        int pos0 = Position, d = c.DModel;
        var a = _arena;
        Span<float> xs = a[_rowX][..(n * d)], es = a[_rowE][..(n * d)], hs = a[_rowH][..(n * d)];
        var rows = new RowScratch
        {
            Normed = a[_rowNormed][..(n * d)], Q = a[_rowQ][..(n * c.AttnWidth)], AttnOut = a[_rowAttn][..(n * c.AttnWidth)],
            Tmp = a[_rowTmp][..(n * d)], Gate = a[_rowGate][..(n * c.FfnDim)], Up = a[_rowUp][..(n * c.FfnDim)], Scores = a[_scores],
        };

        for (int j = 0; j < n; j++) w.Embed.Span.Slice(tokens[j] * d, d).CopyTo(xs.Slice(j * d, d));
        for (int l = 0; l < c.PreludeLayers; l++)
            TransformerBlock.ForwardRows(w.Prelude[l], c, _model.Rope, rows, a[_keys[l]], a[_values[l]], pos0, n, xs);
        xs.CopyTo(es);

        Span<float> h = a[_h], hPrev = a[_hPrev];
        if (c.TokenSteps == 1)
        {
            var pairs = a[_rowConcat][..(n * 2 * d)];
            for (int j = 0; j < n; j++)
            {
                es.Slice(j * d, d).CopyTo(pairs.Slice(j * 2 * d, d));          // h₀ = e goes back in
                es.Slice(j * d, d).CopyTo(pairs.Slice(j * 2 * d + d, d));      // beside the prelude's output
            }
            w.Adapter.ApplyRows(pairs, xs, n);
            for (int l = 0; l < c.CoreLayers; l++)
            {
                int coreLayer = c.PreludeLayers + l;
                TransformerBlock.ForwardRows(w.Core[l], c, _model.Rope, rows, a[_keys[coreLayer]], a[_values[coreLayer]], pos0, n, xs);
            }
            for (int j = 0; j < n; j++) Kernels.RmsNorm(xs.Slice(j * d, d), w.StateNorm.Span, c.RmsEps, hs.Slice(j * d, d));
            es.Slice((n - 1) * d, d).CopyTo(hPrev);
            hs.Slice((n - 1) * d, d).CopyTo(h);
        }
        else
        {
            var one = new BlockScratch
            {
                Normed = a[_normed], Q = a[_q], AttnOut = a[_attnOut], Tmp = a[_tmp], Gate = a[_gate], Up = a[_up], Scores = a[_scores],
            };
            Span<float> x = a[_x], pair = a[_concat];
            for (int j = 0; j < n; j++)
            {
                var ej = es.Slice(j * d, d);
                ej.CopyTo(h);
                for (int step = 0; step < c.TokenSteps; step++)
                {
                    h.CopyTo(hPrev);
                    hPrev.CopyTo(pair.Slice(0, d));
                    ej.CopyTo(pair.Slice(d, d));
                    w.Adapter.Apply(pair, x);
                    for (int l = 0; l < c.CoreLayers; l++)
                    {
                        int coreLayer = c.PreludeLayers + l;
                        TransformerBlock.Forward(w.Core[l], c, _model.Rope, one, a[_keys[coreLayer]], a[_values[coreLayer]], pos0 + j, x);
                    }
                    Kernels.RmsNorm(x, w.StateNorm.Span, c.RmsEps, h);
                }
                h.CopyTo(hs.Slice(j * d, d));
            }
        }
        float lastHalt = DetMath.Sigmoid(Lanes.Dot(w.HaltW.Span, h) + w.HaltB);
        float lastDelta = Kernels.L2Distance(h, hPrev);

        hs.CopyTo(xs);
        for (int l = 0; l < c.CodaLayers; l++)
        {
            int codaLayer = c.PreludeLayers + c.CoreLayers + l;
            TransformerBlock.ForwardRows(w.Coda[l], c, _model.Rope, rows, a[_keys[codaLayer]], a[_values[codaLayer]], pos0, n, xs);
        }
        var final = a[_normed];
        Kernels.RmsNorm(xs.Slice((n - 1) * d, d), w.FinalNorm.Span, c.RmsEps, final);
        Kernels.MatMul(ReadOnlyTensorSpan.Vector(final), new ReadOnlyTensorSpan(w.Embed.Span, c.VocabSize, d),
                       TensorSpan.Vector(a[_logits]));

        LastThought = new ThoughtRecord(pos0 + n - 1, tokens[n - 1], c.TokenSteps, HaltReason.TokenSteps, lastHalt, lastDelta);
        Position = pos0 + n;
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
