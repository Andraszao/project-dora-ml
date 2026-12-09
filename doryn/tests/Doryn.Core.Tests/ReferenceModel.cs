using Doryn.Model;

namespace Doryn.Tests;

/// <summary>
/// The recurrent model again, in double precision, written for clarity: plain arrays, Math.* functions, no arena, no SIMD.
/// Two loop orders: <see cref="RunPerPosition"/> (position outer, like the engine, with thought positions) and
/// <see cref="RunLayerByLayer"/> (layer outer over the whole sequence, with no cache semantics to share with the engine).
/// </summary>
internal sealed class ReferenceModel
{
    private sealed record Block(double[] AttnNorm, double[][] Wq, double[][] Wk, double[][] Wv, double[][] Wo,
                                double[] FfnNorm, double[][] W1, double[][] W3, double[][] W2);

    private readonly ModelConfig _c;
    private readonly double[][] _embed;
    private readonly Block[] _prelude, _core, _coda;
    private readonly double[][] _adapter;
    private readonly double[] _stateNorm, _haltW, _finalNorm;
    private readonly double _haltB;
    private double[][][] _k = [], _v = [];

    public ReferenceModel(ModelWeights w)
    {
        _c = w.Config;
        _embed = Rows(w.Embed.ToArray(), _c.VocabSize, _c.DModel);
        _prelude = w.Prelude.Select(Convert).ToArray();
        _core = w.Core.Select(Convert).ToArray();
        _coda = w.Coda.Select(Convert).ToArray();
        _adapter = Rows(w.Adapter.ToFloats(), w.Adapter.Rows, w.Adapter.Cols);
        _stateNorm = D(w.StateNorm.ToArray());
        _haltW = D(w.HaltW.ToArray());
        _haltB = w.HaltB;
        _finalNorm = D(w.FinalNorm.ToArray());
    }

    private static double[] D(float[] a) => a.Select(v => (double)v).ToArray();
    private static double[][] Rows(float[] a, int rows, int cols) =>
        Enumerable.Range(0, rows).Select(r => D(a.AsSpan(r * cols, cols).ToArray())).ToArray();
    private static double[][] M(WeightMatrix m) => Rows(m.ToFloats(), m.Rows, m.Cols);
    private static Block Convert(BlockWeights b) =>
        new(D(b.AttnNorm.ToArray()), M(b.Wq), M(b.Wk), M(b.Wv), M(b.Wo), D(b.FfnNorm.ToArray()), M(b.W1), M(b.W3), M(b.W2));

    private static double[] MatVec(double[][] w, double[] x) =>
        w.Select(row => row.Zip(x, (a, b) => a * b).Sum()).ToArray();

    private double[] Rms(double[] x, double[] g)
    {
        double inv = 1.0 / Math.Sqrt(x.Sum(v => v * v) / x.Length + _c.RmsEps);
        return x.Select((v, i) => v * inv * g[i]).ToArray();
    }

    private void Rope(double[] heads, int pos)
    {
        int hd = _c.HeadDim;
        for (int h = 0; h < heads.Length; h += hd)
        for (int i = 0; i < hd / 2; i++)
        {
            double a = pos * Math.Pow(_c.RopeTheta, -2.0 * i / hd);
            double x0 = heads[h + 2 * i], x1 = heads[h + 2 * i + 1];
            heads[h + 2 * i] = x0 * Math.Cos(a) - x1 * Math.Sin(a);
            heads[h + 2 * i + 1] = x0 * Math.Sin(a) + x1 * Math.Cos(a);
        }
    }

    private double[] ApplyBlock(Block b, int layer, int pos, double[] x)
    {
        int hd = _c.HeadDim, group = _c.Heads / _c.KvHeads;
        var n = Rms(x, b.AttnNorm);
        var q = MatVec(b.Wq, n);
        var k = MatVec(b.Wk, n);
        var v = MatVec(b.Wv, n);
        Rope(q, pos);
        Rope(k, pos);
        _k[layer][pos] = k;
        _v[layer][pos] = v;
        var attn = new double[_c.AttnWidth];
        for (int h = 0; h < _c.Heads; h++)
        {
            int kvo = h / group * hd;
            var s = new double[pos + 1];
            for (int j = 0; j <= pos; j++)
            {
                double dot = 0;
                for (int d = 0; d < hd; d++) dot += q[h * hd + d] * _k[layer][j][kvo + d];
                s[j] = dot / Math.Sqrt(hd);
            }
            double max = s.Max();
            var e = s.Select(z => Math.Exp(z - max)).ToArray();
            double sum = e.Sum();
            for (int j = 0; j <= pos; j++)
            for (int d = 0; d < hd; d++)
                attn[h * hd + d] += e[j] / sum * _v[layer][j][kvo + d];
        }
        var y = x.Zip(MatVec(b.Wo, attn), (a, c) => a + c).ToArray();
        n = Rms(y, b.FfnNorm);
        var g = MatVec(b.W1, n);
        var u = MatVec(b.W3, n);
        var hid = g.Select((z, i) => z / (1 + Math.Exp(-z)) * u[i]).ToArray();
        return y.Zip(MatVec(b.W2, hid), (a, c) => a + c).ToArray();
    }

    private void ResetCache(int positions)
    {
        _k = Enumerable.Range(0, _c.TotalLayers).Select(_ => new double[positions][]).ToArray();
        _v = Enumerable.Range(0, _c.TotalLayers).Select(_ => new double[positions][]).ToArray();
    }

    private double[] Logits(double[] x) => MatVec(_embed, Rms(x, _finalNorm));

    private double[] CoreStep(double[] h, double[] e, int pos)
    {
        var u = MatVec(_adapter, h.Concat(e).ToArray());
        for (int l = 0; l < _core.Length; l++) u = ApplyBlock(_core[l], _prelude.Length + l, pos, u);
        return Rms(u, _stateNorm);
    }

    /// <summary>Logits after each position. Thought positions run exactly <paramref name="thoughtSteps"/> iterations.</summary>
    public List<double[]> RunPerPosition(IReadOnlyList<int> tokens, Func<int, bool> isThought, int thoughtSteps, List<double>? pHalts = null)
    {
        ResetCache(tokens.Count);
        var result = new List<double[]>();
        for (int pos = 0; pos < tokens.Count; pos++)
        {
            var x = (double[])_embed[tokens[pos]].Clone();
            for (int l = 0; l < _prelude.Length; l++) x = ApplyBlock(_prelude[l], l, pos, x);
            var e = x;
            var h = e;
            int steps = isThought(tokens[pos]) ? thoughtSteps : _c.TokenSteps;
            for (int t = 0; t < steps; t++) h = CoreStep(h, e, pos);
            pHalts?.Add(1.0 / (1.0 + Math.Exp(-(h.Zip(_haltW, (a, b) => a * b).Sum() + _haltB))));
            x = h;
            for (int l = 0; l < _coda.Length; l++) x = ApplyBlock(_coda[l], _prelude.Length + _core.Length + l, pos, x);
            result.Add(Logits(x));
        }
        return result;
    }

    /// <summary>Logits for a sequence with no thoughts and TokenSteps = 1, computed one layer at a time over every position.</summary>
    public List<double[]> RunLayerByLayer(IReadOnlyList<int> tokens)
    {
        if (_c.TokenSteps != 1) throw new InvalidOperationException("layer-by-layer order equals the engine only for TokenSteps = 1");
        int n = tokens.Count;
        ResetCache(n);
        var x = tokens.Select(t => (double[])_embed[t].Clone()).ToArray();
        for (int l = 0; l < _prelude.Length; l++)
            for (int p = 0; p < n; p++) x[p] = ApplyBlock(_prelude[l], l, p, x[p]);
        var e = x;
        var u = e.Select(v => MatVec(_adapter, v.Concat(v).ToArray())).ToArray();
        for (int l = 0; l < _core.Length; l++)
            for (int p = 0; p < n; p++) u[p] = ApplyBlock(_core[l], _prelude.Length + l, p, u[p]);
        var h = u.Select(v => Rms(v, _stateNorm)).ToArray();
        for (int l = 0; l < _coda.Length; l++)
            for (int p = 0; p < n; p++) h[p] = ApplyBlock(_coda[l], _prelude.Length + _core.Length + l, p, h[p]);
        return h.Select(Logits).ToList();
    }
}
