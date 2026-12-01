namespace DoraBio.Core.Nn;

/// <summary>
/// The NAF half of <see cref="DenoisingNet"/> (<see cref="NetBlocks.Naf"/>, brick 49): the U-Net's graph with one NAFNet-style
/// block per level in place of its two 3 × 3 convolutions (Chen et al. 2022).
/// <code>
/// encoder   l = 0..D    mₗ = map(inₗ) (1 × 1 to Cₗ),  eₗ = block(mₗ)     in₀ = image, inₗ = avgpool(eₗ₋₁)   (level D: bottleneck)
/// decoder   l = D−1..0  mₗ = map([ up(dₗ₊₁) ; eₗ ]),  dₗ = block(mₗ)     d_D = e_D; no eₗ at level 0 without the top skip
/// output    r = conv3×3(d₀) (1 channel), as the U-Net's
/// block     y = x + β ⊙ pw₂( a ⊙ g ),  g = gate(dw(pw₁(LN(x)))),  a = W·box(g) + b     (local channel attention)
///           out = y + γ ⊙ pw₄( gate(pw₃(LN(y))) )                                       β = γ = 0 at the start: identity
/// </code>
/// <para>Parameters: the final convolution first (the network's only <see cref="ConvLayer"/>), then each unit in the order
/// above, a unit being its 1 × 1 map and its block; a block's parameters in the order LN₁ (g, b), pw₁, dw, attention (W, b),
/// pw₂, β, LN₂, pw₃, pw₄, γ. The attention pools over a (2r+1)² window, r = <see cref="NetConfig.NafAttentionRadius"/> of
/// the level, the same in training and inference, so tiles stay exact; <see cref="NetConfig.ReceptiveRadius"/> counts it.</para>
/// </summary>
public sealed partial class DenoisingNet
{
    private NafUnit[] _naf = [];

    /// <summary>One unit of the NAF graph: a 1 × 1 map from <see cref="In"/> to <see cref="C"/> channels and a block on C.</summary>
    private sealed record NafUnit(int Level, int In, int C, int Map, int Ln1, int Pw1, int Dw, int Att, int Pw2, int Beta,
        int Ln2, int Pw3, int Pw4, int Gamma, int End)
    {
        public int Radius => NetConfig.NafAttentionRadius(Level);
    }

    /// <summary>Lays out every unit's parameters from <paramref name="offset"/>; returns how many there are (0 unless NAF).</summary>
    private int SetUpNaf(int offset)
    {
        if (!Config.IsNaf) return 0;
        int start = offset, d = Config.Depth;
        var units = new List<NafUnit>();
        NafUnit Unit(int level, int inChannels)
        {
            int c = Channels(level), o = offset;
            int map = o; o += inChannels * c + c;
            int ln1 = o; o += 2 * c;
            int pw1 = o; o += 2 * c * c + 2 * c;
            int dw = o; o += 2 * c * 9 + 2 * c;
            int att = o; o += c * c + c;
            int pw2 = o; o += c * c + c;
            int beta = o; o += c;
            int ln2 = o; o += 2 * c;
            int pw3 = o; o += 2 * c * c + 2 * c;
            int pw4 = o; o += c * c + c;
            int gamma = o; o += c;
            offset = o;
            return new NafUnit(level, inChannels, c, map, ln1, pw1, dw, att, pw2, beta, ln2, pw3, pw4, gamma, o);
        }
        for (int l = 0; l <= d; l++) units.Add(Unit(l, l == 0 ? Config.InputFrames : Channels(l - 1)));
        for (int l = d - 1; l >= 0; l--) units.Add(Unit(l, Channels(l + 1) + SkipChannels(l)));
        _naf = units.ToArray();
        return offset - start;
    }

    private NafUnit EncUnit(int level) => _naf[level];
    private NafUnit DecUnit(int level) => _naf[Config.Depth + 1 + (Config.Depth - 1 - level)];

    /// <summary>
    /// The NAF parameters' start: 1 × 1 weights uniform in ±1/√fanIn (PyTorch's default, as NAFNet uses), the depthwise
    /// weights likewise, biases 0, each LayerNorm's gain 1 and shift 0, and β = γ = 0, so every block starts as the identity.
    /// </summary>
    private void InitializeNaf(Random rng)
    {
        foreach (var u in _naf)
        {
            void Weights(int at, int count, int fanIn)
            {
                float bound = 1f / MathF.Sqrt(fanIn);
                for (int k = 0; k < count; k++) Parameters[at + k] = (rng.NextSingle() * 2f - 1f) * bound;
            }
            int c = u.C;
            Weights(u.Map, u.In * c, u.In);
            Parameters.AsSpan(u.Ln1, c).Fill(1f);
            Weights(u.Pw1, 2 * c * c, c);
            Weights(u.Dw, 2 * c * 9, 9);
            Weights(u.Att, c * c, c);
            Weights(u.Pw2, c * c, c);
            Parameters.AsSpan(u.Ln2, c).Fill(1f);
            Weights(u.Pw3, 2 * c * c, c);
            Weights(u.Pw4, c * c, c);
        }
    }

    private void Pointwise(int offset, int inChannels, int outChannels, ReadOnlySpan<float> input, int plane, Span<float> output, Workspace ws)
    {
        if (ReferenceKernels) NafKernels.PointwiseForwardReference(ws.Active, offset, inChannels, outChannels, input, plane, output);
        else NafKernels.PointwiseForward(ws.Active, offset, inChannels, outChannels, input, plane, output);
    }

    /// <summary>Forward pass for sides that are multiples of 2^Depth; returns the final convolution's output (1 channel).</summary>
    private Span<float> ForwardNaf(ReadOnlySpan<float> input, int height, int width, Workspace ws)
    {
        ws.Ensure(height, width);
        int d = Depth;
        ReadOnlySpan<float> current = input;
        for (int l = 0; l <= d; l++)
        {
            int hl = height >> l, wl = width >> l, plane = hl * wl;
            var u = EncUnit(l);
            if (l > 0)
            {
                int hp = height >> (l - 1), wp = width >> (l - 1);
                var pooled = ws.Naf[l].MapInput.AsSpan(0, Channels(l - 1) * plane);
                Resample.AvgPool2(ws.Naf[l - 1].Output.AsSpan(0, Channels(l - 1) * hp * wp), Channels(l - 1), hp, wp, pooled);
                current = pooled;
            }
            else current.CopyTo(ws.Naf[0].MapInput);
            Unit(u, current, hl, wl, ws.Naf[l], ws);
        }
        for (int l = d - 1; l >= 0; l--)
        {
            int hl = height >> l, wl = width >> l, plane = hl * wl;
            var u = DecUnit(l);
            var buffers = ws.Naf[d + 1 + (d - 1 - l)];
            var deeper = l == d - 1 ? ws.Naf[d] : ws.Naf[d + 1 + (d - 1 - (l + 1))];
            var stacked = buffers.MapInput.AsSpan(0, u.In * plane);
            Resample.Upsample2(deeper.Output.AsSpan(0, Channels(l + 1) * (plane >> 2)), Channels(l + 1), hl >> 1, wl >> 1,
                stacked[..(Channels(l + 1) * plane)]);
            if (HasSkip(l)) ws.Naf[l].Output.AsSpan(0, Channels(l) * plane).CopyTo(stacked[(Channels(l + 1) * plane)..]);
            Unit(u, stacked, hl, wl, buffers, ws);
        }
        var final = _layers[0];
        var last = ws.Naf[2 * d].Output.AsSpan(0, Channels(0) * height * width);
        final.Pad(last, height, width, ws.Padded[0]);
        var residual = ws.Activations[0].AsSpan(0, height * width);
        ConvForward(final, ws.Padded[0], height, width, residual, ws);
        return residual;
    }

    /// <summary>One unit forward: the 1 × 1 map, then the block, every intermediate kept in <paramref name="b"/> for backward.</summary>
    private void Unit(NafUnit u, ReadOnlySpan<float> input, int h, int w, NafBuffers b, Workspace ws)
    {
        int c = u.C, plane = h * w;
        var x = b.Mapped.AsSpan(0, c * plane);
        Pointwise(u.Map, u.In, c, input, plane, x, ws);
        // First half: y = x + β ⊙ pw₂(a ⊙ g), g = gate(dw(pw₁(LN₁(x)))), a = W·box(g) + b.
        NafKernels.LayerNormForward(ws.Active, u.Ln1, c, x, plane, b.Norm1, b.Rstd1, b.Ln1);
        Pointwise(u.Pw1, c, 2 * c, b.Ln1.AsSpan(0, c * plane), plane, b.Pw1, ws);
        NafKernels.Pad1(b.Pw1.AsSpan(0, 2 * c * plane), 2 * c, h, w, b.Pw1Padded);
        if (ReferenceKernels) NafKernels.DepthwiseForwardReference(ws.Active, u.Dw, 2 * c, b.Pw1Padded, h, w, b.Dw);
        else NafKernels.DepthwiseForward(ws.Active, u.Dw, 2 * c, b.Pw1Padded, h, w, b.Dw);
        NafKernels.GateForward(b.Dw.AsSpan(0, 2 * c * plane), c, plane, b.Gate1);
        NafKernels.BoxMean(b.Gate1.AsSpan(0, c * plane), c, h, w, u.Radius, ws.NafScratchA, b.Box);
        Pointwise(u.Att, c, c, b.Box.AsSpan(0, c * plane), plane, b.Att, ws);
        for (int i = 0; i < c * plane; i++) b.Attended[i] = b.Gate1[i] * b.Att[i];
        Pointwise(u.Pw2, c, c, b.Attended.AsSpan(0, c * plane), plane, b.Pw2, ws);
        var y = b.Y.AsSpan(0, c * plane);
        x.CopyTo(y);
        for (int k = 0; k < c; k++) Simd.Axpy(ws.Active[u.Beta + k], b.Pw2.AsSpan(k * plane, plane), y.Slice(k * plane, plane));
        // Second half: out = y + γ ⊙ pw₄(gate(pw₃(LN₂(y)))).
        NafKernels.LayerNormForward(ws.Active, u.Ln2, c, y, plane, b.Norm2, b.Rstd2, b.Ln2);
        Pointwise(u.Pw3, c, 2 * c, b.Ln2.AsSpan(0, c * plane), plane, b.Pw3, ws);
        NafKernels.GateForward(b.Pw3.AsSpan(0, 2 * c * plane), c, plane, b.Gate2);
        Pointwise(u.Pw4, c, c, b.Gate2.AsSpan(0, c * plane), plane, b.Pw4, ws);
        var output = b.Output.AsSpan(0, c * plane);
        y.CopyTo(output);
        for (int k = 0; k < c; k++) Simd.Axpy(ws.Active[u.Gamma + k], b.Pw4.AsSpan(k * plane, plane), output.Slice(k * plane, plane));
    }

    /// <summary>
    /// Backward: ∂loss/∂(final output) in; every parameter's gradient added to <paramref name="gradients"/>. The decoder runs
    /// shallow to deep (each passes its upsampled half down and leaves its skip half for the encoder), then the encoder
    /// deep to shallow, each level's output gradient being the skip's plus the next level's through the pool.
    /// </summary>
    private void BackwardNaf(int height, int width, ReadOnlySpan<float> gradResidual, Span<float> gradients, Workspace ws)
    {
        int d = Depth;
        for (int i = 0; i < _naf.Length; i++)   // every unit's output gradient starts at zero: they are added into
            ws.Naf[i].GradOut.AsSpan(0, _naf[i].C * (height >> _naf[i].Level) * (width >> _naf[i].Level)).Clear();

        // Final convolution → gradient at d₀ (or at e₀ for a depth-0 graph, which validation forbids).
        var final = _layers[0];
        var decoder0 = ws.Naf[2 * d];
        var g = decoder0.GradOut.AsSpan(0, Channels(0) * height * width);
        ConvBackward(final, ws.Padded[0], gradResidual, height, width, gradients, ws.GradPadded, ws);
        g.Clear();
        final.Unpad(ws.GradPadded, height, width, g);

        for (int l = 0; l < d; l++)
        {
            int hl = height >> l, wl = width >> l, plane = hl * wl;
            var u = DecUnit(l);
            var buffers = ws.Naf[d + 1 + (d - 1 - l)];
            var gStacked = ws.NafStacked.AsSpan(0, u.In * plane);
            gStacked.Clear();
            UnitBackward(u, buffers.MapInput.AsSpan(0, u.In * plane), hl, wl, buffers, buffers.GradOut.AsSpan(0, u.C * plane), gradients, gStacked, ws);
            if (HasSkip(l)) Simd.Axpy(1f, gStacked[(Channels(l + 1) * plane)..], ws.Naf[l].GradOut.AsSpan(0, Channels(l) * plane));
            var deeper = l == d - 1 ? ws.Naf[d] : ws.Naf[d + 1 + (d - 1 - (l + 1))];
            var gDeeper = deeper.GradOut.AsSpan(0, Channels(l + 1) * (plane >> 2));
            var up = ws.NafScratchB.AsSpan(0, gDeeper.Length);
            Resample.Upsample2Backward(gStacked[..(Channels(l + 1) * plane)], Channels(l + 1), hl >> 1, wl >> 1, up);
            Simd.Axpy(1f, up, gDeeper);
        }

        for (int l = d; l >= 0; l--)
        {
            int hl = height >> l, wl = width >> l, plane = hl * wl;
            var u = EncUnit(l);
            var buffers = ws.Naf[l];
            if (l == 0)
            {
                UnitBackward(u, buffers.MapInput.AsSpan(0, u.In * plane), hl, wl, buffers, buffers.GradOut.AsSpan(0, u.C * plane), gradients, Span<float>.Empty, ws);
                break;
            }
            var gPooled = ws.NafStacked.AsSpan(0, u.In * plane);
            gPooled.Clear();
            UnitBackward(u, buffers.MapInput.AsSpan(0, u.In * plane), hl, wl, buffers, buffers.GradOut.AsSpan(0, u.C * plane), gradients, gPooled, ws);
            int hp = height >> (l - 1), wp = width >> (l - 1);
            var gPrevious = ws.NafScratchB.AsSpan(0, Channels(l - 1) * hp * wp);
            Resample.AvgPool2Backward(gPooled, Channels(l - 1), hp, wp, gPrevious);
            Simd.Axpy(1f, gPrevious, ws.Naf[l - 1].GradOut.AsSpan(0, gPrevious.Length));
        }
    }

    /// <summary>One unit backward: the block, then the map; the map's input gradient is added to <paramref name="gradInput"/> (if any).</summary>
    private void UnitBackward(NafUnit u, ReadOnlySpan<float> input, int h, int w, NafBuffers b, ReadOnlySpan<float> gradOutput,
        Span<float> gradients, Span<float> gradInput, Workspace ws)
    {
        int c = u.C, plane = h * w, n = c * plane;
        var p = ws.Active;
        var gy = ws.NafGy.AsSpan(0, n);          // ∂loss/∂y
        var gx = ws.NafGx.AsSpan(0, n);          // ∂loss/∂x (the block's input, the map's output)
        var t2 = ws.NafT2.AsSpan(0, 2 * n);      // 2c-channel scratch
        var t1 = ws.NafT1.AsSpan(0, n);          // c-channel scratch
        var t1b = ws.NafT1b.AsSpan(0, n);

        // out = y + γ ⊙ p₄: ∂γ, ∂p₄ = γ ⊙ G, ∂y = G (+ the LN₂ path below).
        gradOutput.CopyTo(gy);
        for (int k = 0; k < c; k++)
        {
            var gk = gradOutput.Slice(k * plane, plane);
            gradients[u.Gamma + k] += Simd.Dot(gk, b.Pw4.AsSpan(k * plane, plane));
            var dst = t1.Slice(k * plane, plane);
            dst.Clear();
            Simd.Axpy(p[u.Gamma + k], gk, dst);
        }
        t1b.Clear();
        NafKernels.PointwiseBackward(p, u.Pw4, c, c, b.Gate2, t1, plane, gradients, t1b);                   // → ∂gate₂
        t2.Clear();
        NafKernels.GateBackward(b.Pw3, t1b, c, plane, t2);                                                   // → ∂p₃
        t1.Clear();
        NafKernels.PointwiseBackward(p, u.Pw3, c, 2 * c, b.Ln2, t2, plane, gradients, t1);                  // → ∂LN₂ out
        NafKernels.LayerNormBackward(p, u.Ln2, c, b.Norm2, b.Rstd2, t1, plane, gradients, gy, ws.NafScratchA); // ∂y += …

        // y = x + β ⊙ p₂: ∂β, ∂p₂ = β ⊙ ∂y, ∂x = ∂y (+ the first half below).
        gy.CopyTo(gx);
        for (int k = 0; k < c; k++)
        {
            var gk = gy.Slice(k * plane, plane);
            gradients[u.Beta + k] += Simd.Dot(gk, b.Pw2.AsSpan(k * plane, plane));
            var dst = t1.Slice(k * plane, plane);
            dst.Clear();
            Simd.Axpy(p[u.Beta + k], gk, dst);
        }
        t1b.Clear();
        NafKernels.PointwiseBackward(p, u.Pw2, c, c, b.Attended, t1, plane, gradients, t1b);                // → ∂(a ⊙ g)
        // a ⊙ g: ∂g = ∂· ⊙ a, ∂a = ∂· ⊙ g.
        var gGate = ws.NafGg.AsSpan(0, n);
        for (int i = 0; i < n; i++) { gGate[i] = t1b[i] * b.Att[i]; t1[i] = t1b[i] * b.Gate1[i]; }
        t1b.Clear();
        NafKernels.PointwiseBackward(p, u.Att, c, c, b.Box, t1, plane, gradients, t1b);                     // → ∂box
        NafKernels.BoxMeanBackward(t1b, c, h, w, u.Radius, t1, ws.NafScratchA, ws.NafScratchC, gGate);      // ∂g += boxᵀ
        t2.Clear();
        NafKernels.GateBackward(b.Dw, gGate, c, plane, t2);                                                  // → ∂dw
        NafKernels.DepthwiseBackward(p, u.Dw, 2 * c, b.Pw1Padded, t2, h, w, gradients, ws.NafPadded);
        t2.Clear();
        NafKernels.Unpad1Add(ws.NafPadded, 2 * c, h, w, t2);                                                // → ∂p₁
        t1.Clear();
        NafKernels.PointwiseBackward(p, u.Pw1, c, 2 * c, b.Ln1, t2, plane, gradients, t1);                  // → ∂LN₁ out
        NafKernels.LayerNormBackward(p, u.Ln1, c, b.Norm1, b.Rstd1, t1, plane, gradients, gx, ws.NafScratchA); // ∂x += …

        NafKernels.PointwiseBackward(p, u.Map, u.In, c, input, gx, plane, gradients, gradInput);
    }

    /// <summary>One unit's forward intermediates, sized for its level at the largest image seen.</summary>
    internal sealed class NafBuffers
    {
        internal float[] MapInput = [], Mapped = [], Norm1 = [], Rstd1 = [], Ln1 = [], Pw1 = [], Pw1Padded = [], Dw = [],
            Gate1 = [], Box = [], Att = [], Attended = [], Pw2 = [], Y = [], Norm2 = [], Rstd2 = [], Ln2 = [], Pw3 = [],
            Gate2 = [], Pw4 = [], Output = [], GradOut = [];

        internal NafBuffers(int inChannels, int c, int h, int w)
        {
            int plane = h * w, n = c * plane;
            MapInput = new float[inChannels * plane];
            Mapped = new float[n]; Norm1 = new float[n]; Rstd1 = new float[plane]; Ln1 = new float[n];
            Pw1 = new float[2 * n]; Pw1Padded = new float[2 * c * (h + 2) * (w + 2)]; Dw = new float[2 * n];
            Gate1 = new float[n]; Box = new float[n]; Att = new float[n]; Attended = new float[n]; Pw2 = new float[n];
            Y = new float[n]; Norm2 = new float[n]; Rstd2 = new float[plane]; Ln2 = new float[n]; Pw3 = new float[2 * n];
            Gate2 = new float[n]; Pw4 = new float[n]; Output = new float[n]; GradOut = new float[n];
        }
    }

    public sealed partial class Workspace
    {
        private int _nafHeight, _nafWidth;

        /// <summary>NAF: per unit (encoder levels 0..D, then decoder levels D−1..0), its intermediates.</summary>
        internal NafBuffers[] Naf { get; private set; } = [];

        /// <summary>NAF backward scratch, each sized for the largest unit.</summary>
        internal float[] NafGy = [], NafGx = [], NafGg = [], NafT1 = [], NafT1b = [], NafT2 = [], NafStacked = [],
            NafScratchA = [], NafScratchB = [], NafScratchC = [], NafPadded = [];

        /// <summary>Sizes every NAF buffer for the largest height and width seen so far.</summary>
        private void EnsureNaf(int height, int width)
        {
            if (height <= _nafHeight && width <= _nafWidth) return;
            _nafHeight = Math.Max(_nafHeight, height);
            _nafWidth = Math.Max(_nafWidth, width);
            int h = _nafHeight, w = _nafWidth;
            var units = _net._naf;
            Naf = units.Select(u => new NafBuffers(u.In, u.C, h >> u.Level, w >> u.Level)).ToArray();
            int maxN = units.Max(u => u.C * (h >> u.Level) * (w >> u.Level));
            int maxIn = units.Max(u => Math.Max(u.In, u.C) * (h >> u.Level) * (w >> u.Level));
            int maxPadded = units.Max(u => 2 * u.C * ((h >> u.Level) + 2) * ((w >> u.Level) + 2));
            NafGy = new float[maxN]; NafGx = new float[maxN]; NafGg = new float[maxN];
            NafT1 = new float[maxN]; NafT1b = new float[maxN]; NafT2 = new float[2 * maxN];
            NafStacked = new float[maxIn];
            NafScratchA = new float[Math.Max(maxN, 2 * h * w)]; NafScratchB = new float[maxIn]; NafScratchC = new float[maxN];
            NafPadded = new float[maxPadded];
            var final = _net._layers[0];
            Padded = [new float[final.PaddedLength(h, w)]];
            Activations = [new float[h * w]];
            GradPadded = new float[final.PaddedLength(h, w)];
            GradA = []; GradB = [];
            LossGradient = new float[h * w];
        }
    }
}
