namespace DoraBio.Core.Nn;

/// <summary>
/// One convolution of a <see cref="NetTrace"/> (brick 57): what the layer wrote during the forward pass, with where its
/// weights live, so an outside reader can recompute the layer from the one before it.
/// </summary>
/// <param name="Index">Position in the network's parameter order (0 = the first convolution).</param>
/// <param name="Name">conv0 … conv6 for the dilated network; enc0a, enc0b, …, dec0b and final for a U-Net
/// (<c>a</c> and <c>b</c> are a level's first and second convolution).</param>
/// <param name="InChannels">Channels the layer read per pixel (a U-Net decoder's first layer reads the upsampled level
/// below stacked on the skip, in that order).</param>
/// <param name="Channels">Channels the layer wrote per pixel.</param>
/// <param name="Height">Rows of the layer's output (the plane's height divided by 2^<paramref name="Level"/>).</param>
/// <param name="Width">Columns of the layer's output.</param>
/// <param name="Level">U-Net resolution level (0 = full resolution, l = 1/2^l); always 0 for the dilated network.</param>
/// <param name="Dilation">Tap spacing of the 3 × 3 kernel (1 everywhere in a U-Net).</param>
/// <param name="WeightOffset">Index of the layer's first weight in <see cref="DenoisingNet.Parameters"/>; weights are laid
/// out [out channel][in channel][ky][kx], 3 × 3 taps, cross-correlation with zero padding of <paramref name="Dilation"/>.</param>
/// <param name="BiasOffset">Index of the layer's first bias (one per output channel, right after its weights).</param>
/// <param name="Relu">True when ReLU was applied to the output (every layer but the last).</param>
/// <param name="Values">The output, [Channels, Height, Width], channel-major then row-major, exactly as the network held it
/// (after ReLU where <paramref name="Relu"/> is true; the last layer's is the raw residual, or the signal without one).</param>
public sealed record TracedLayer(int Index, string Name, int InChannels, int Channels, int Height, int Width, int Level,
    int Dilation, int WeightOffset, int BiasOffset, bool Relu, float[] Values);

/// <summary>Everything one forward pass of a single-plane network computed (brick 57), for reading its hidden layers.</summary>
/// <param name="Height">The plane's height in pixels.</param>
/// <param name="Width">The plane's width in pixels.</param>
/// <param name="Input">The normalized plane the network was given, row-major.</param>
/// <param name="Layers">Every convolution in parameter order.</param>
/// <param name="Output">The denoised plane in the normalized domain: bit for bit what <see cref="DenoisingNet.Predict"/>
/// returns for the same input.</param>
public sealed record NetTrace(int Height, int Width, float[] Input, IReadOnlyList<TracedLayer> Layers, float[] Output);

public sealed partial class DenoisingNet
{
    /// <summary>
    /// Brick 57: throws, in plain words, unless a network of this architecture can be traced. Covered: single-plane,
    /// unconditioned networks, the dilated stack and the convolution U-Net (N2V2's included). FiLM conditioning folds the
    /// frame's condition into the weights, NAF blocks keep state outside the convolutions, and multi-frame networks read
    /// neighbouring planes, so none of them has activations an export of the convolutions alone describes.
    /// </summary>
    /// <param name="config">The architecture to check.</param>
    /// <exception cref="ArgumentException">The network can't be traced, and why.</exception>
    public static void EnsureTraceable(NetConfig config)
    {
        if (config.IsNaf)
            throw new ArgumentException("A NAF U-Net can't be traced: its blocks aren't convolutions alone. Trace the dilated network or a convolution U-Net.");
        if (config.IsConditioned)
            throw new ArgumentException("A noise-conditioned (FiLM) network can't be traced: its effective weights change with each frame's noise level.");
        if (config.WindowFrames != 1)
            throw new ArgumentException("Only single-plane networks can be traced; this one reads neighbouring frames or slices.");
    }

    /// <summary>
    /// Brick 57: one forward pass that keeps every layer's output (<see cref="NetTrace"/>), for probing what the hidden
    /// channels carry. It runs the same kernels as <see cref="Predict"/> on the whole plane at once (no tiling) and copies
    /// each layer's buffer out of the workspace after the pass; nothing in the pass changes, so the trace's output equals
    /// <see cref="Predict"/>'s bit for bit and, by exact tiling, <see cref="TiledInference"/>'s.
    /// </summary>
    /// <param name="input">The normalized plane, row-major, height × width values.</param>
    /// <param name="height">Plane height; a multiple of 2^Depth for a U-Net (crop first: padding would add pixels the
    /// layers then carry).</param>
    /// <param name="width">Plane width, likewise.</param>
    /// <param name="workspace">This thread's scratch buffers.</param>
    /// <returns>The input, every layer's output and the denoised plane.</returns>
    /// <exception cref="ArgumentException">The network can't be traced (<see cref="EnsureTraceable"/>), the input has the
    /// wrong length, or a U-Net's sides aren't aligned.</exception>
    public NetTrace Trace(ReadOnlySpan<float> input, int height, int width, Workspace workspace)
    {
        EnsureTraceable(Config);
        CheckInput(input, height, width);
        int a = Config.TileAlignment;
        if (height % a != 0 || width % a != 0)
            throw new ArgumentException($"A depth-{Config.Depth} U-Net is traced on sides that are multiples of {a}; " +
                                        $"this plane is {width}×{height}. Crop it to a multiple of {a} first.");

        var residual = Forward(input, height, width, workspace, float.NaN);
        var output = new float[height * width];
        if (Config.PredictsSignal) residual.CopyTo(output);
        else
            for (int i = 0; i < output.Length; i++)
                output[i] = input[i] - residual[i];   // Predict's expression, so the two agree bit for bit

        bool unet = Config.Architecture == NetArchitecture.UNet;
        var layers = new TracedLayer[_layers.Length];
        for (int l = 0; l < _layers.Length; l++)
        {
            var layer = _layers[l];
            int level = unet ? LevelOf(l) : 0;
            int h = height >> level, w = width >> level;
            layers[l] = new TracedLayer(l, LayerName(l), layer.InChannels, layer.OutChannels, h, w, level, layer.Dilation,
                layer.WeightOffset, layer.BiasOffset, Relu: l < _layers.Length - 1,
                workspace.Activations[l].AsSpan(0, layer.OutChannels * h * w).ToArray());
        }
        return new NetTrace(height, width, input.ToArray(), layers, output);
    }

    /// <summary>A layer's name in a trace: conv{i} (dilated), or enc{l}a/b, dec{l}a/b and final (U-Net).</summary>
    private string LayerName(int layer)
    {
        if (Config.Architecture != NetArchitecture.UNet) return $"conv{layer}";
        if (layer == FinalLayer) return "final";
        char k = layer % 2 == 0 ? 'a' : 'b';   // Enc(l, k) = 2l + k and Dec(l, k) = 2(D + 1) + 2(D − 1 − l) + k: both even at k = 0
        return layer < 2 * (Depth + 1) ? $"enc{layer / 2}{k}" : $"dec{LevelOf(layer)}{k}";
    }
}
