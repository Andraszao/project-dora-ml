using Doryn.Model;
using Doryn.Tensors;

namespace Doryn.Training;

/// <summary>What one sequence cost: the mean cross-entropy over its scored tokens and the halting head's mean BCE.</summary>
public readonly record struct SampleLoss(double TokenLoss, int ScoredTokens, int CorrectTokens, double HaltLoss, int HaltTargets,
                                         int HaltPositives, double Total);

/// <summary>
/// The training forward and backward pass of one sequence (PATHWAY §2, T3; §4; §5). The forward pass computes exactly
/// what <see cref="InferenceSession.Step"/> computes in F32, position by position (gate 6 compares the bits), but layer
/// by layer over runs of positions, keeping what the backward pass needs. Positions before the thought position b run
/// the core once each, b runs it <see cref="TrainingSequence.ThoughtSteps"/> times (each iteration overwriting b's slot
/// of the core caches, as the engine does), and the later positions attend to b's last iteration.
/// </summary>
/// <remarks>
/// <para>The loss is the mean cross-entropy over the scored tokens plus λ/T·Σₜ BCE(p_halt,t, yₜ), with yₜ = 1 where
/// the model's convergence rule holds at hₜ (<see cref="HaltTarget"/>): rₜ = ‖hₜ − hₜ₋₁‖₂ / ‖hₜ‖₂ ≤ τ_r when τ_r is
/// above 0, else ‖hₜ − hₜ₋₁‖₂ ≤ τ_δ. The targets come from this forward pass and are constants of the loss, and the
/// halting head's gradient stops at h (§5): it reaches halt.w and halt.b only.</para>
/// <para>Single-threaded and allocation-light: one instance per thread, its buffers grown and reused. Gradients are
/// added (+=) into the caller's buffer in one fixed order, so the same sequence and parameters give the same bits.</para>
/// </remarks>
public sealed class ModelGradient
{
    private sealed class BlockTape
    {
        public float[] XIn = [], N1 = [], Q = [], Attn = [], X1 = [], N2 = [], Gate = [], Up = [], Act = [], Probs = [], K = [], V = [];

        public void Ensure(int m, int d, int aw, int kvw, int f, int probs)
        {
            static void Grow(ref float[] a, int n) { if (a.Length < n) a = new float[n]; }
            Grow(ref XIn, m * d); Grow(ref N1, m * d); Grow(ref X1, m * d); Grow(ref N2, m * d);
            Grow(ref Q, m * aw); Grow(ref Attn, m * aw);
            Grow(ref Gate, m * f); Grow(ref Up, m * f); Grow(ref Act, m * f);
            Grow(ref Probs, probs);
            Grow(ref K, kvw); Grow(ref V, kvw);
        }
    }

    private readonly TrainableModel _model;
    private readonly ModelConfig _c;
    private readonly int _d, _aw, _kvw, _f, _vocab;
    private readonly float _haltLambda;

    private readonly BlockTape[] _prelude, _coreA, _coreC, _coda;
    private readonly List<BlockTape[]> _coreB = [];
    private float[][] _keys = [], _values = [], _dKeys = [], _dValues = [];
    private float[] _x = [], _e = [], _h = [], _concatA = [], _concatC = [], _outA = [], _outC = [], _outCoda = [], _xb = [];
    private float[] _concatB = [], _outB = [], _hb = [], _normed = [], _logits = [];
    private float[] _dX = [], _dE = [], _dConcat = [], _dNormed = [], _dLogits = [], _dCore = [], _dConcatRows = [];
    private float[] _dAct = [], _dGate = [], _dUp = [], _dN = [], _dAttn = [], _dQ = [], _work = [];
    private float[] _pHalt = [], _delta = [], _target = [];
    private int[] _scoredRows = [];

    public ModelGradient(TrainableModel model, float haltLambda)
    {
        if (!(haltLambda >= 0) || !float.IsFinite(haltLambda)) throw new ArgumentOutOfRangeException(nameof(haltLambda));
        _model = model;
        _c = model.Config;
        _d = _c.DModel;
        _aw = _c.AttnWidth;
        _kvw = _c.KvWidth;
        _f = _c.FfnDim;
        _vocab = _c.VocabSize;
        _haltLambda = haltLambda;
        static BlockTape[] Tapes(int n) => Enumerable.Range(0, n).Select(_ => new BlockTape()).ToArray();
        _prelude = Tapes(_c.PreludeLayers);
        _coreA = Tapes(_c.CoreLayers);
        _coreC = Tapes(_c.CoreLayers);
        _coda = Tapes(_c.CodaLayers);
    }

    public float HaltLambda => _haltLambda;

    /// <summary>p_halt and ‖hₜ − hₜ₋₁‖₂ at each iteration of the last sequence's thought (t = 1..T).</summary>
    public ReadOnlySpan<float> LastPHalt => _pHalt;
    public ReadOnlySpan<float> LastDelta => _delta;

    /// <summary>The halting targets yₜ (1 or 0) of the last sequence's thought (t = 1..T).</summary>
    public ReadOnlySpan<float> LastTarget => _target;

    /// <summary>
    /// yₜ, the halting head's target at iteration t: whether the model's convergence rule holds at hₜ, whose distance
    /// from hₜ₋₁ is δₜ. With τ_r above 0 (format 1.1) it is the engine's relative stop, rₜ ≤ τ_r, computed by the same
    /// code (<see cref="Convergence.Reached"/>), as PATHWAY §12's entry of 2026-12-12 fixes for Pass 2; otherwise it is
    /// T2b's δₜ ≤ τ_δ. The config allows only one rule: τ_r above 0 needs τ_δ = 0.
    /// </summary>
    public static bool HaltTarget(float delta, ReadOnlySpan<float> h, ModelConfig c) =>
        c.RelativeConvergence > 0f ? Convergence.Reached(delta, h, c.RelativeConvergence) : delta <= c.ConvergenceEpsilon;

    /// <summary>Logits of the last sequence's scored positions, in position order ([scored, vocab]).</summary>
    public ReadOnlySpan<float> LastLogits => _logits.AsSpan(0, _scoredRows.Length * _vocab);
    public ReadOnlySpan<int> LastScoredPositions => _scoredRows;

    private static void Grow(ref float[] a, int n)
    {
        if (a.Length < n) a = new float[n];
    }

    private ReadOnlySpan<float> P(int offset, int length) => _model.Parameters.AsSpan(offset, length);

    /// <summary>
    /// Runs the sequence and, when <paramref name="gradient"/> isn't empty, adds the loss's gradient into it (layout
    /// order, <see cref="ParameterLayout"/>). Returns the loss.
    /// </summary>
    public SampleLoss Run(TrainingSequence s, Span<float> gradient)
    {
        var c = _c;
        int n = s.Length, b = s.ThoughtPosition, steps = s.ThoughtSteps, d = _d;
        if (n > c.MaxSeqLen) throw new ArgumentException($"a sequence of {n} tokens exceeds the context ({c.MaxSeqLen})");
        if (b < 0 || b >= n - 1 || s.Tokens[b] != SpecialTokens.Bot) throw new ArgumentException("the thought position must hold <|bot|>");
        if (!gradient.IsEmpty && gradient.Length != _model.Layout.Count) throw new ArgumentException("gradient buffer length");
        _scoredRows = Enumerable.Range(0, n).Where(i => s.Scored[i]).ToArray();
        if (_scoredRows.Length == 0) throw new ArgumentException("a sequence needs at least one scored position");
        Prepare(n, steps);
        var L = _model.Layout;
        int pre = c.PreludeLayers, core = c.CoreLayers, coda = c.CodaLayers;

        // ---- forward ----------------------------------------------------------------------------------------------
        var x = _x.AsSpan(0, n * d);
        for (int p = 0; p < n; p++) P(L.Embed + s.Tokens[p] * d, d).CopyTo(x.Slice(p * d, d));
        for (int l = 0; l < pre; l++) BlockForward(L.Prelude[l], _prelude[l], x, _keys[l], _values[l], 0, n);
        x.CopyTo(_e);
        var e = _e.AsSpan(0, n * d);
        var h = _h.AsSpan(0, n * d);

        CoreRun(_coreA, _concatA, _outA, 0, b);

        var hb = _hb.AsSpan(0, (steps + 1) * d);
        e.Slice(b * d, d).CopyTo(hb[..d]);                                              // h₀ = e
        var xb = _xb.AsSpan(0, d);
        for (int t = 1; t <= steps; t++)
        {
            var concat = _concatB.AsSpan((t - 1) * 2 * d, 2 * d);
            hb.Slice((t - 1) * d, d).CopyTo(concat[..d]);
            e.Slice(b * d, d).CopyTo(concat[d..]);
            Kernels.MatMul(ReadOnlyTensorSpan.Vector(concat), new ReadOnlyTensorSpan(P(L.Adapter, d * 2 * d), d, 2 * d), TensorSpan.Vector(xb));
            for (int l = 0; l < core; l++)
            {
                var tape = _coreB[t - 1][l];
                BlockForward(L.Core[l], tape, xb, _keys[pre + l], _values[pre + l], b, 1);
                _keys[pre + l].AsSpan(b * _kvw, _kvw).CopyTo(tape.K);
                _values[pre + l].AsSpan(b * _kvw, _kvw).CopyTo(tape.V);
            }
            xb.CopyTo(_outB.AsSpan((t - 1) * d, d));
            var ht = hb.Slice(t * d, d);
            Kernels.RmsNorm(xb, P(L.StateNorm, d), c.RmsEps, ht);
            _pHalt[t - 1] = DetMath.Sigmoid(Lanes.Dot(P(L.HaltW, d), ht) + _model.Parameters[L.HaltB]);
            _delta[t - 1] = Kernels.L2Distance(ht, hb.Slice((t - 1) * d, d));
            _target[t - 1] = HaltTarget(_delta[t - 1], ht, c) ? 1f : 0f;
        }
        hb.Slice(steps * d, d).CopyTo(h.Slice(b * d, d));

        int c0 = b + 1, mC = n - c0;
        CoreRun(_coreC, _concatC, _outC, c0, mC);

        var xc = _outCoda.AsSpan(0, n * d);
        h.CopyTo(xc);
        for (int l = 0; l < coda; l++) BlockForward(L.Coda[l], _coda[l], xc, _keys[pre + core + l], _values[pre + core + l], 0, n);

        int scored = _scoredRows.Length;
        var normed = _normed.AsSpan(0, scored * d);
        for (int k = 0; k < scored; k++) Kernels.RmsNorm(xc.Slice(_scoredRows[k] * d, d), P(L.FinalNorm, d), c.RmsEps, normed.Slice(k * d, d));
        var logits = _logits.AsSpan(0, scored * _vocab);
        Kernels.MatMul(new ReadOnlyTensorSpan(normed, scored, d), new ReadOnlyTensorSpan(P(L.Embed, _vocab * d), _vocab, d),
                       new TensorSpan(logits, scored, _vocab));

        // ---- loss ---------------------------------------------------------------------------------------------------
        double tokenLoss = 0;
        int correct = 0;
        var dLogits = _dLogits.AsSpan(0, scored * _vocab);
        float invScored = 1f / scored;
        for (int k = 0; k < scored; k++)
        {
            var row = logits.Slice(k * _vocab, _vocab);
            int target = s.Tokens[_scoredRows[k] + 1];
            if (Kernels.ArgMax(row) == target) correct++;
            float max = row[0];
            for (int j = 1; j < row.Length; j++) if (row[j] > max) max = row[j];
            double sum = 0;
            for (int j = 0; j < row.Length; j++) sum += DetMath.ExpD((double)row[j] - max);
            tokenLoss += DetMath.LogD(sum) - ((double)row[target] - max);
            var g = dLogits.Slice(k * _vocab, _vocab);
            row.CopyTo(g);
            Kernels.Softmax(g);
            g[target] -= 1f;
            for (int j = 0; j < g.Length; j++) g[j] *= invScored;
        }
        tokenLoss /= scored;

        double haltLoss = 0;
        int positives = 0;
        for (int t = 1; t <= steps; t++)
        {
            bool y = _target[t - 1] != 0f;
            if (y) positives++;
            double z = Lanes.Dot(P(L.HaltW, d), hb.Slice(t * d, d)) + (double)_model.Parameters[L.HaltB];
            double softplus = Math.Max(z, 0) + DetMath.LogD(1 + DetMath.ExpD(-Math.Abs(z)));
            haltLoss += softplus - (y ? z : 0);
        }
        haltLoss /= steps;
        var loss = new SampleLoss(tokenLoss, scored, correct, haltLoss, steps, positives, tokenLoss + _haltLambda * haltLoss);
        if (gradient.IsEmpty) return loss;

        // ---- backward -----------------------------------------------------------------------------------------------
        var G = gradient;

        // The halting head: its gradient stops at h (no term reaches the core).
        float haltScale = _haltLambda / steps;
        for (int t = 1; t <= steps; t++)
        {
            float dz = (_pHalt[t - 1] - _target[t - 1]) * haltScale;
            Lanes.Axpy(dz, hb.Slice(t * d, d), G.Slice(L.HaltW, d));
            G[L.HaltB] += dz;
        }

        // The tied head and the final norm.
        var dNormed = _dNormed.AsSpan(0, scored * d);
        dNormed.Clear();
        Backward.MatMul(normed, P(L.Embed, _vocab * d), dLogits, dNormed, G.Slice(L.Embed, _vocab * d), scored, _vocab, d);
        var dX = _dX.AsSpan(0, n * d);
        dX.Clear();
        for (int k = 0; k < scored; k++)
        {
            int p = _scoredRows[k];
            Backward.RmsNorm(xc.Slice(p * d, d), P(L.FinalNorm, d), c.RmsEps, dNormed.Slice(k * d, d), dX.Slice(p * d, d), G.Slice(L.FinalNorm, d));
        }

        // Coda, over every position: dX becomes the gradient at h.
        for (int l = coda - 1; l >= 0; l--)
        {
            int layer = pre + core + l;
            ClearCache(layer, n);
            BlockBackward(L.Coda[l], _coda[l], dX, layer, 0, n, G);
        }
        for (int l = 0; l < core; l++) ClearCache(pre + l, n);
        var dE = _dE.AsSpan(0, n * d);
        dE.Clear();

        // Core after the thought.
        CoreBackward(_coreC, _concatC, _outC, c0, mC, dX, G);

        // The thought, last iteration first. Iteration t reads b's cache slot as it stood in iteration t.
        var dh = _dConcat.AsSpan(2 * d, d);
        dX.Slice(b * d, d).CopyTo(dh);
        var dxb = _dConcat.AsSpan(3 * d, d);
        for (int t = steps; t >= 1; t--)
        {
            dxb.Clear();
            Backward.RmsNorm(_outB.AsSpan((t - 1) * d, d), P(L.StateNorm, d), c.RmsEps, dh, dxb, G.Slice(L.StateNorm, d));
            for (int l = core - 1; l >= 0; l--)
            {
                int layer = pre + l;
                var tape = _coreB[t - 1][l];
                tape.K.AsSpan(0, _kvw).CopyTo(_keys[layer].AsSpan(b * _kvw, _kvw));
                tape.V.AsSpan(0, _kvw).CopyTo(_values[layer].AsSpan(b * _kvw, _kvw));
                BlockBackward(L.Core[l], tape, dxb, layer, b, 1, G);
                _dKeys[layer].AsSpan(b * _kvw, _kvw).Clear();                         // the slot's earlier iteration starts afresh
                _dValues[layer].AsSpan(b * _kvw, _kvw).Clear();
            }
            var dConcat = _dConcat.AsSpan(0, 2 * d);
            dConcat.Clear();
            Backward.MatMul(_concatB.AsSpan((t - 1) * 2 * d, 2 * d), P(L.Adapter, d * 2 * d), dxb, dConcat, G.Slice(L.Adapter, d * 2 * d), 1, d, 2 * d);
            Lanes.Add(dConcat[d..], dE.Slice(b * d, d));
            dConcat[..d].CopyTo(dh);
        }
        Lanes.Add(dh, dE.Slice(b * d, d));                                               // h₀ = e

        // Core before the thought.
        CoreBackward(_coreA, _concatA, _outA, 0, b, dX, G);

        // Prelude, over every position, then the embedding rows.
        dE.CopyTo(dX);
        for (int l = pre - 1; l >= 0; l--)
        {
            ClearCache(l, n);
            BlockBackward(L.Prelude[l], _prelude[l], dX, l, 0, n, G);
        }
        for (int p = 0; p < n; p++) Lanes.Add(dX.Slice(p * d, d), G.Slice(L.Embed + s.Tokens[p] * d, d));
        return loss;
    }

    // A run of positions through the adapter ([e; e]: h₀ = e) and every core layer, then the state norm into h.
    private void CoreRun(BlockTape[] tapes, float[] concatBuf, float[] outBuf, int p0, int m)
    {
        if (m == 0) return;
        var c = _c;
        var L = _model.Layout;
        int d = _d, pre = c.PreludeLayers;
        var concat = concatBuf.AsSpan(0, m * 2 * d);
        for (int i = 0; i < m; i++)
        {
            _e.AsSpan((p0 + i) * d, d).CopyTo(concat.Slice(i * 2 * d, d));
            _e.AsSpan((p0 + i) * d, d).CopyTo(concat.Slice(i * 2 * d + d, d));
        }
        var run = _x.AsSpan(0, m * d);
        Kernels.MatMul(new ReadOnlyTensorSpan(concat, m, 2 * d), new ReadOnlyTensorSpan(P(L.Adapter, d * 2 * d), d, 2 * d), new TensorSpan(run, m, d));
        for (int l = 0; l < c.CoreLayers; l++) BlockForward(L.Core[l], tapes[l], run, _keys[pre + l], _values[pre + l], p0, m);
        run.CopyTo(outBuf.AsSpan(0, m * d));
        for (int i = 0; i < m; i++) Kernels.RmsNorm(run.Slice(i * d, d), P(L.StateNorm, d), c.RmsEps, _h.AsSpan((p0 + i) * d, d));
    }

    // The backward pass of CoreRun: from the gradient at h (rows p0.. of dH) to the gradient at e (added into _dE).
    private void CoreBackward(BlockTape[] tapes, float[] concatBuf, float[] outBuf, int p0, int m, Span<float> dH, Span<float> G)
    {
        if (m == 0) return;
        var c = _c;
        var L = _model.Layout;
        int d = _d, pre = c.PreludeLayers;
        var dx = _dCore.AsSpan(0, m * d);
        dx.Clear();
        for (int i = 0; i < m; i++)
            Backward.RmsNorm(outBuf.AsSpan(i * d, d), P(L.StateNorm, d), c.RmsEps, dH.Slice((p0 + i) * d, d), dx.Slice(i * d, d), G.Slice(L.StateNorm, d));
        for (int l = c.CoreLayers - 1; l >= 0; l--) BlockBackward(L.Core[l], tapes[l], dx, pre + l, p0, m, G);
        var dConcat = _dConcatRows.AsSpan(0, m * 2 * d);
        dConcat.Clear();
        Backward.MatMul(concatBuf.AsSpan(0, m * 2 * d), P(L.Adapter, d * 2 * d), dx, dConcat, G.Slice(L.Adapter, d * 2 * d), m, d, 2 * d);
        for (int i = 0; i < m; i++)
        {
            Lanes.Add(dConcat.Slice(i * 2 * d, d), _dE.AsSpan((p0 + i) * d, d));
            Lanes.Add(dConcat.Slice(i * 2 * d + d, d), _dE.AsSpan((p0 + i) * d, d));
        }
    }

    private void ClearCache(int layer, int n)
    {
        _dKeys[layer].AsSpan(0, n * _kvw).Clear();
        _dValues[layer].AsSpan(0, n * _kvw).Clear();
    }

    private static int ProbsFloats(int heads, int p0, int m) => heads * (m * p0 + m * (m + 1) / 2);

    private void Prepare(int n, int steps)
    {
        var c = _c;
        int d = _d;
        if (_keys.Length != c.TotalLayers)
        {
            _keys = new float[c.TotalLayers][];
            _values = new float[c.TotalLayers][];
            _dKeys = new float[c.TotalLayers][];
            _dValues = new float[c.TotalLayers][];
            for (int l = 0; l < c.TotalLayers; l++) { _keys[l] = []; _values[l] = []; _dKeys[l] = []; _dValues[l] = []; }
        }
        for (int l = 0; l < c.TotalLayers; l++)
        {
            Grow(ref _keys[l], n * _kvw); Grow(ref _values[l], n * _kvw);
            Grow(ref _dKeys[l], n * _kvw); Grow(ref _dValues[l], n * _kvw);
        }
        Grow(ref _x, n * d); Grow(ref _e, n * d); Grow(ref _h, n * d);
        Grow(ref _concatA, n * 2 * d); Grow(ref _concatC, n * 2 * d); Grow(ref _outA, n * d); Grow(ref _outC, n * d);
        Grow(ref _outCoda, n * d); Grow(ref _xb, d);
        Grow(ref _concatB, steps * 2 * d); Grow(ref _outB, steps * d); Grow(ref _hb, (steps + 1) * d);
        Grow(ref _dX, n * d); Grow(ref _dE, n * d); Grow(ref _dConcat, 4 * d); Grow(ref _dCore, n * d); Grow(ref _dConcatRows, n * 2 * d);
        Grow(ref _dAct, n * _f); Grow(ref _dGate, n * _f); Grow(ref _dUp, n * _f); Grow(ref _dN, n * d);
        Grow(ref _dAttn, n * _aw); Grow(ref _dQ, n * _aw); Grow(ref _work, n);
        _pHalt = new float[steps];
        _delta = new float[steps];
        _target = new float[steps];
        while (_coreB.Count < steps) _coreB.Add(Enumerable.Range(0, c.CoreLayers).Select(_ => new BlockTape()).ToArray());
        foreach (var t in _prelude.Concat(_coda)) t.Ensure(n, d, _aw, _kvw, _f, ProbsFloats(c.Heads, 0, n));
        foreach (var t in _coreA.Concat(_coreC)) t.Ensure(n, d, _aw, _kvw, _f, ProbsFloats(c.Heads, 0, n));
        for (int s = 0; s < steps; s++)
            foreach (var t in _coreB[s]) t.Ensure(1, d, _aw, _kvw, _f, c.Heads * n);
        Grow(ref _normed, n * d); Grow(ref _logits, n * _vocab); Grow(ref _dNormed, n * d); Grow(ref _dLogits, n * _vocab);
    }

    // One block over rows p0..p0+m−1 of the sequence, in place on x ([m, d]); K and V rows p0.. are written.
    private void BlockForward(BlockOffsets o, BlockTape t, Span<float> x, float[] keys, float[] values, int p0, int m)
    {
        var c = _c;
        int d = _d, aw = _aw, kvw = _kvw, f = _f;
        x.CopyTo(t.XIn);
        for (int i = 0; i < m; i++) Kernels.RmsNorm(x.Slice(i * d, d), P(o.AttnNorm, d), c.RmsEps, t.N1.AsSpan(i * d, d));
        var n1 = new ReadOnlyTensorSpan(t.N1.AsSpan(0, m * d), m, d);
        Kernels.MatMul(n1, new ReadOnlyTensorSpan(P(o.Wq, aw * d), aw, d), new TensorSpan(t.Q.AsSpan(0, m * aw), m, aw));
        Kernels.MatMul(n1, new ReadOnlyTensorSpan(P(o.Wk, kvw * d), kvw, d), new TensorSpan(keys.AsSpan(p0 * kvw, m * kvw), m, kvw));
        Kernels.MatMul(n1, new ReadOnlyTensorSpan(P(o.Wv, kvw * d), kvw, d), new TensorSpan(values.AsSpan(p0 * kvw, m * kvw), m, kvw));
        for (int i = 0; i < m; i++)
        {
            _model.Rope.Apply(t.Q.AsSpan(i * aw, aw), p0 + i);
            _model.Rope.Apply(keys.AsSpan((p0 + i) * kvw, kvw), p0 + i);
        }
        int at = 0;
        for (int i = 0; i < m; i++)
        {
            int length = p0 + i + 1;
            Backward.AttendForward(t.Q.AsSpan(i * aw, aw), keys, values, length, c.Heads, c.KvHeads, c.HeadDim,
                                   t.Probs.AsSpan(at, c.Heads * length), t.Attn.AsSpan(i * aw, aw));
            at += c.Heads * length;
        }
        var tmp = _dN.AsSpan(0, m * d);
        Kernels.MatMul(new ReadOnlyTensorSpan(t.Attn.AsSpan(0, m * aw), m, aw), new ReadOnlyTensorSpan(P(o.Wo, d * aw), d, aw), new TensorSpan(tmp, m, d));
        for (int i = 0; i < m; i++) Lanes.Add(tmp.Slice(i * d, d), x.Slice(i * d, d));
        x.CopyTo(t.X1);
        for (int i = 0; i < m; i++) Kernels.RmsNorm(x.Slice(i * d, d), P(o.FfnNorm, d), c.RmsEps, t.N2.AsSpan(i * d, d));
        var n2 = new ReadOnlyTensorSpan(t.N2.AsSpan(0, m * d), m, d);
        Kernels.MatMul(n2, new ReadOnlyTensorSpan(P(o.W1, f * d), f, d), new TensorSpan(t.Gate.AsSpan(0, m * f), m, f));
        Kernels.MatMul(n2, new ReadOnlyTensorSpan(P(o.W3, f * d), f, d), new TensorSpan(t.Up.AsSpan(0, m * f), m, f));
        Kernels.SwiGlu(t.Gate.AsSpan(0, m * f), t.Up.AsSpan(0, m * f), t.Act.AsSpan(0, m * f));
        Kernels.MatMul(new ReadOnlyTensorSpan(t.Act.AsSpan(0, m * f), m, f), new ReadOnlyTensorSpan(P(o.W2, d * f), d, f), new TensorSpan(tmp, m, d));
        for (int i = 0; i < m; i++) Lanes.Add(tmp.Slice(i * d, d), x.Slice(i * d, d));
    }

    // The backward pass of BlockForward. dX ([m, d]) holds the gradient at the block's output and leaves holding the
    // gradient at its input. The layer's dK/dV rows p0.. must already hold every later reader's contribution.
    private void BlockBackward(BlockOffsets o, BlockTape t, Span<float> dX, int layer, int p0, int m, Span<float> G)
    {
        var c = _c;
        int d = _d, aw = _aw, kvw = _kvw, f = _f;
        var keys = _keys[layer];
        var values = _values[layer];
        var dKeys = _dKeys[layer];
        var dValues = _dValues[layer];

        var dAct = _dAct.AsSpan(0, m * f);
        dAct.Clear();
        Backward.MatMul(t.Act.AsSpan(0, m * f), P(o.W2, d * f), dX, dAct, G.Slice(o.W2, d * f), m, d, f);
        var dGate = _dGate.AsSpan(0, m * f);
        var dUp = _dUp.AsSpan(0, m * f);
        dGate.Clear();
        dUp.Clear();
        Backward.SwiGlu(t.Gate.AsSpan(0, m * f), t.Up.AsSpan(0, m * f), dAct, dGate, dUp);
        var dN = _dN.AsSpan(0, m * d);
        dN.Clear();
        Backward.MatMul(t.N2.AsSpan(0, m * d), P(o.W1, f * d), dGate, dN, G.Slice(o.W1, f * d), m, f, d);
        Backward.MatMul(t.N2.AsSpan(0, m * d), P(o.W3, f * d), dUp, dN, G.Slice(o.W3, f * d), m, f, d);
        for (int i = 0; i < m; i++)
            Backward.RmsNorm(t.X1.AsSpan(i * d, d), P(o.FfnNorm, d), c.RmsEps, dN.Slice(i * d, d), dX.Slice(i * d, d), G.Slice(o.FfnNorm, d));

        var dAttn = _dAttn.AsSpan(0, m * aw);
        dAttn.Clear();
        Backward.MatMul(t.Attn.AsSpan(0, m * aw), P(o.Wo, d * aw), dX, dAttn, G.Slice(o.Wo, d * aw), m, d, aw);
        var dQ = _dQ.AsSpan(0, m * aw);
        dQ.Clear();
        int at = 0;
        for (int i = 0; i < m; i++)
        {
            int length = p0 + i + 1;
            Backward.Attend(t.Q.AsSpan(i * aw, aw), keys, values, length, c.Heads, c.KvHeads, c.HeadDim, t.Probs.AsSpan(at, c.Heads * length),
                            dAttn.Slice(i * aw, aw), dQ.Slice(i * aw, aw), dKeys, dValues, _work);
            at += c.Heads * length;
        }
        var dK = dKeys.AsSpan(p0 * kvw, m * kvw);
        var dV = dValues.AsSpan(p0 * kvw, m * kvw);
        for (int i = 0; i < m; i++)
        {
            Backward.Rope(_model.Rope, dQ.Slice(i * aw, aw), p0 + i);
            Backward.Rope(_model.Rope, dK.Slice(i * kvw, kvw), p0 + i);
        }
        dN.Clear();
        Backward.MatMul(t.N1.AsSpan(0, m * d), P(o.Wq, aw * d), dQ, dN, G.Slice(o.Wq, aw * d), m, aw, d);
        Backward.MatMul(t.N1.AsSpan(0, m * d), P(o.Wk, kvw * d), dK, dN, G.Slice(o.Wk, kvw * d), m, kvw, d);
        Backward.MatMul(t.N1.AsSpan(0, m * d), P(o.Wv, kvw * d), dV, dN, G.Slice(o.Wv, kvw * d), m, kvw, d);
        for (int i = 0; i < m; i++)
            Backward.RmsNorm(t.XIn.AsSpan(i * d, d), P(o.AttnNorm, d), c.RmsEps, dN.Slice(i * d, d), dX.Slice(i * d, d), G.Slice(o.AttnNorm, d));
    }
}
