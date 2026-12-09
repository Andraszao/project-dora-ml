namespace DoraBio.Core.Data;

/// <summary>Knobs for <see cref="SyntheticFluorescence"/>. Photon counts are per pixel at the brightest structure.</summary>
public sealed record SyntheticOptions
{
    /// <summary>
    /// Expected photons per pixel at signal level 1.0. This is the main difficulty knob: shot-noise SNR is
    /// about √photons, so 25 gives SNR ≈ 5 at the brightest structures and much less in dim ones.
    /// </summary>
    public double PeakPhotons { get; init; } = 25;

    /// <summary>Camera read-noise standard deviation in ADU, added on top of shot noise.</summary>
    public double ReadNoiseAdu { get; init; } = 2.0;

    /// <summary>Camera baseline (dark offset) in ADU, as real sCMOS/CCD cameras add.</summary>
    public double CameraOffsetAdu { get; init; } = 100;

    /// <summary>ADU recorded per detected photon.</summary>
    public double GainAduPerPhoton { get; init; } = 1.0;

    /// <summary>Strength of the smooth background glow, as a fraction of peak signal.</summary>
    public double Autofluorescence { get; init; } = 0.08;

    /// <summary>Number of soft-edged elliptical cell bodies with brighter cores.</summary>
    public int Cells { get; init; } = 6;

    /// <summary>Number of thin wandering filaments (about 1 px wide; the hardest structure to preserve).</summary>
    public int Filaments { get; init; } = 10;

    /// <summary>Number of small bright Gaussian spots (vesicle- or puncta-like).</summary>
    public int Puncta { get; init; } = 40;
}

/// <summary>
/// Procedural fluorescence-like scenes with physically motivated Poisson–Gaussian noise
/// (photon shot noise plus camera read noise), for tests, demos and smoke-training.
///
/// This is SYNTHETIC data. It looks loosely like widefield images of cells (soft cell bodies, bright
/// puncta, thin filaments, a smooth autofluorescence background), but it is not a substitute for real
/// microscope data. Weights trained on it should be labeled as such.
/// </summary>
public static class SyntheticFluorescence
{
    /// <summary>A noisy 16-bit-range frame and its noise-free expectation, both in camera units (ADU).</summary>
    /// <param name="Noisy">What a camera would record: integer ADU, clipped to the 16-bit range.</param>
    /// <param name="Clean">The expected value of each pixel (offset + gain × expected photons): the ideal denoising target.</param>
    public sealed record Frame(GrayImage Noisy, GrayImage Clean);

    /// <summary>Renders one scene and simulates its noisy acquisition. The same seed always gives the same frame.</summary>
    /// <param name="width">Frame width in pixels.</param>
    /// <param name="height">Frame height in pixels.</param>
    /// <param name="seed">Controls both the scene layout and the noise draw.</param>
    /// <param name="options">Scene and camera parameters; defaults if null.</param>
    public static Frame Generate(int width, int height, int seed, SyntheticOptions? options = null)
    {
        var o = options ?? new SyntheticOptions();
        var rng = new Random(seed);
        var signal = RenderSignal(width, height, rng, o);
        return Acquire(signal, width, height, rng, o);
    }

    /// <summary>
    /// A time-lapse of one scene (brick 39): every frame has its own noise draw, and with <paramref name="driftPerFrame"/>
    /// the whole scene moves that many pixels to the right per frame (whole pixels, so no interpolation blurs the truth).
    /// 0 gives a still sequence, where neighbouring frames differ only in their noise.
    /// </summary>
    /// <param name="width">Frame width in pixels.</param>
    /// <param name="height">Frame height in pixels.</param>
    /// <param name="frames">Number of frames (at least 1).</param>
    /// <param name="seed">Controls the scene and every frame's noise.</param>
    /// <param name="driftPerFrame">Pixels the scene moves right per frame (0 or more).</param>
    /// <param name="options">Scene and camera parameters; defaults if null.</param>
    public static List<Frame> GenerateSequence(int width, int height, int frames, int seed, int driftPerFrame = 0, SyntheticOptions? options = null)
    {
        if (frames < 1) throw new ArgumentOutOfRangeException(nameof(frames));
        if (driftPerFrame < 0) throw new ArgumentOutOfRangeException(nameof(driftPerFrame));
        var o = options ?? new SyntheticOptions();
        int fullWidth = width + driftPerFrame * (frames - 1);
        var scene = RenderSignal(fullWidth, height, new Random(seed), o);
        var result = new List<Frame>(frames);
        var window = new double[width * height];
        for (int t = 0; t < frames; t++)
        {
            // Frame t shows the scene from x0 on; x0 falls by the drift each frame, so content moves right.
            int x0 = driftPerFrame * (frames - 1 - t);
            for (int y = 0; y < height; y++)
                Array.Copy(scene, y * fullWidth + x0, window, y * width, width);
            result.Add(Acquire(window, width, height, new Random(unchecked(seed * 31 + 104729 * (t + 1))), o));
        }
        return result;
    }

    /// <summary>
    /// Two captures of one still scene (brick 43's two-capture check), each with its own noise draw. With a shift, the
    /// second capture shows the scene moved by (<paramref name="shiftX"/>, <paramref name="shiftY"/>) pixels, rendered at
    /// the moved positions (no interpolation), so sub-pixel stage drift is simulated exactly: content at x in the first
    /// capture is at x + shift in the second.
    /// </summary>
    /// <param name="width">Frame width in pixels.</param>
    /// <param name="height">Frame height in pixels.</param>
    /// <param name="seed">Controls the scene and both noise draws.</param>
    /// <param name="shiftX">Horizontal shift of the second capture's scene, in pixels (any real value).</param>
    /// <param name="shiftY">Vertical shift of the second capture's scene, in pixels.</param>
    /// <param name="options">Scene and camera parameters; defaults if null.</param>
    public static (Frame First, Frame Second) GeneratePair(int width, int height, int seed, double shiftX = 0, double shiftY = 0,
        SyntheticOptions? options = null)
    {
        var o = options ?? new SyntheticOptions();
        var first = RenderSignal(width, height, new Random(seed), o);
        var second = shiftX == 0 && shiftY == 0 ? first : RenderSignal(width, height, new Random(seed), o, shiftX, shiftY);
        return (Acquire(first, width, height, new Random(unchecked(seed * 31 + 104729)), o),
                Acquire(second, width, height, new Random(unchecked(seed * 31 + 2 * 104729)), o));
    }

    /// <summary>
    /// Brick 55: a volume of one still scene whose noise is correlated along Z with known strength, for the z noise checks.
    /// Per pixel the expected value is λ = 100 + peak photons · signal (a floor of 100 keeps every pixel's variance known),
    /// and slice z records λ + √λ · n_z, where n is unit-variance Gaussian noise, AR(1) along Z,
    /// n_z = ρ_z · n_{z−1} + √(1 − ρ_z²) · e_z, and each innovation e_z AR(1) along x with coefficient ρ_x (independent
    /// rows; ρ_x = 0: independent pixels). So corr(n(x, y, z), n(x, y, z + 1)) = ρ_z exactly, and the residual
    /// (noisy − λ) / √λ that <see cref="NoiseResidual"/> computes is n itself. Values are float, never rounded or clipped.
    /// Clean = λ. SYNTHETIC data.
    /// </summary>
    /// <param name="width">Slice width in pixels.</param>
    /// <param name="height">Slice height in pixels.</param>
    /// <param name="slices">Number of slices (at least 1).</param>
    /// <param name="seed">Controls the scene and every slice's noise.</param>
    /// <param name="rhoZ">Correlation of the noise one slice apart at the same pixel (−1 &lt; ρ_z &lt; 1).</param>
    /// <param name="rhoX">Correlation of the noise one pixel apart along x within a slice (0 ≤ ρ_x &lt; 1).</param>
    /// <param name="options">Scene parameters (only the signal's); defaults if null.</param>
    public static List<Frame> GenerateAxialVolume(int width, int height, int slices, int seed, double rhoZ, double rhoX = 0, SyntheticOptions? options = null)
    {
        if (slices < 1) throw new ArgumentOutOfRangeException(nameof(slices));
        if (!(Math.Abs(rhoZ) < 1)) throw new ArgumentOutOfRangeException(nameof(rhoZ));
        if (!(rhoX >= 0 && rhoX < 1)) throw new ArgumentOutOfRangeException(nameof(rhoX));
        var o = options ?? new SyntheticOptions();
        var signal = RenderSignal(width, height, new Random(seed), o);
        var lambda = signal.Select(s => 100 + o.PeakPhotons * Math.Max(0, s)).ToArray();
        var rng = new Random(unchecked(seed * 31 + 7));
        var n = new double[width * height];
        double keepZ = Math.Sqrt(1 - rhoZ * rhoZ), keepX = Math.Sqrt(1 - rhoX * rhoX);
        var result = new List<Frame>(slices);
        for (int z = 0; z < slices; z++)
        {
            var noisy = new GrayImage(width, height);
            var clean = new GrayImage(width, height);
            for (int y = 0; y < height; y++)
            {
                double e = 0;
                for (int x = 0; x < width; x++)
                {
                    double w = SampleGaussian(rng);
                    e = x == 0 ? w : rhoX * e + keepX * w;   // unit variance along the row
                    int i = y * width + x;
                    n[i] = z == 0 ? e : rhoZ * n[i] + keepZ * e;
                    noisy.Pixels[i] = (float)(lambda[i] + Math.Sqrt(lambda[i]) * n[i]);
                    clean.Pixels[i] = (float)lambda[i];
                }
            }
            result.Add(new Frame(noisy, clean));
        }
        return result;
    }

    /// <summary>One scene under two noise draws that differ only in their spatial correlation (brick 57).</summary>
    /// <param name="Independent">Pixel-independent noise.</param>
    /// <param name="Correlated">The same innovations filtered into noise correlated between neighbouring pixels.</param>
    public sealed record NoisePair(Frame Independent, Frame Correlated);

    /// <summary>
    /// Brick 57: a matched pair for asking whether a network can tell correlated noise from independent noise. One scene,
    /// and per pixel the expected value λ = 100 + peak photons · signal (as <see cref="GenerateAxialVolume"/>: a floor of
    /// 100 keeps every pixel's variance known). Both frames record λ + √λ · n with unit-variance Gaussian n built from the
    /// same white innovations w: the independent frame's n is w itself; the correlated frame's n is w filtered by a
    /// stationary AR(1) along x, e(x) = ρ_x · e(x − 1) + √(1 − ρ_x²) · w(x), then along y the same way with ρ_y, starting
    /// each row and column from its first value. So both have variance λ at every pixel, the same scene, the same draws,
    /// and corr(n(x, y), n(x + dx, y + dy)) = ρ_x^|dx| · ρ_y^|dy| in the correlated frame and 0 in the other: the frames
    /// differ in correlation and nothing else. With ρ_x = ρ_y = 0 the two frames are equal bit for bit. Values are float,
    /// never rounded or clipped. Clean = λ. SYNTHETIC data.
    /// </summary>
    /// <param name="width">Frame width in pixels.</param>
    /// <param name="height">Frame height in pixels.</param>
    /// <param name="seed">Controls the scene and the innovations.</param>
    /// <param name="rhoX">Correlation one pixel apart along x in the correlated frame (0 ≤ ρ_x &lt; 1).</param>
    /// <param name="rhoY">Correlation one pixel apart along y (0 ≤ ρ_y &lt; 1).</param>
    /// <param name="options">Scene parameters (only the signal's: density and peak photons); defaults if null.</param>
    public static NoisePair GenerateNoisePair(int width, int height, int seed, double rhoX, double rhoY, SyntheticOptions? options = null)
    {
        if (width < 1 || height < 1) throw new ArgumentOutOfRangeException(nameof(width));
        if (!(rhoX >= 0 && rhoX < 1)) throw new ArgumentOutOfRangeException(nameof(rhoX), "rho_x must lie in [0, 1).");
        if (!(rhoY >= 0 && rhoY < 1)) throw new ArgumentOutOfRangeException(nameof(rhoY), "rho_y must lie in [0, 1).");
        var o = options ?? new SyntheticOptions();
        var signal = RenderSignal(width, height, new Random(seed), o);
        var rng = new Random(unchecked(seed * 31 + 57));
        int n = width * height;
        var white = new double[n];
        for (int i = 0; i < n; i++) white[i] = SampleGaussian(rng);

        // Along x, row by row (rows independent), then along y, column by column: each pass keeps unit variance because
        // its first value is unscaled and every later one adds √(1 − ρ²) of a unit-variance input to ρ times the last.
        double keepX = Math.Sqrt(1 - rhoX * rhoX), keepY = Math.Sqrt(1 - rhoY * rhoY);
        var alongX = new double[n];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                alongX[i] = x == 0 ? white[i] : rhoX * alongX[i - 1] + keepX * white[i];
            }
        var correlated = new double[n];
        for (int x = 0; x < width; x++)
            for (int y = 0; y < height; y++)
            {
                int i = y * width + x;
                correlated[i] = y == 0 ? alongX[i] : rhoY * correlated[i - width] + keepY * alongX[i];
            }

        Frame Record(double[] noise)
        {
            var noisy = new GrayImage(width, height);
            var clean = new GrayImage(width, height);
            for (int i = 0; i < n; i++)
            {
                double lambda = 100 + o.PeakPhotons * Math.Max(0, signal[i]);
                noisy.Pixels[i] = (float)(lambda + Math.Sqrt(lambda) * noise[i]);
                clean.Pixels[i] = (float)lambda;
            }
            return new Frame(noisy, clean);
        }
        return new NoisePair(Record(white), Record(correlated));
    }

    private static Frame Acquire(double[] signal, int width, int height, Random rng, SyntheticOptions o)
    {
        // Acquisition model per pixel:  ADU = offset + gain · Poisson(λ) + Normal(0, readNoise²),  λ = signal · peakPhotons.
        // Shot noise grows with brightness (variance = λ), so bright structures are noisier in absolute terms
        // but cleaner relative to their signal. This signal-dependent noise is what makes real fluorescence hard.
        var noisy = new GrayImage(width, height);
        var clean = new GrayImage(width, height);
        for (int i = 0; i < signal.Length; i++)
        {
            double lambda = Math.Max(0, signal[i]) * o.PeakPhotons;
            double photons = SamplePoisson(lambda, rng);
            double adu = o.CameraOffsetAdu + o.GainAduPerPhoton * photons + o.ReadNoiseAdu * SampleGaussian(rng);
            noisy.Pixels[i] = (float)Math.Clamp(Math.Round(adu), 0, ushort.MaxValue);   // what a 16-bit camera records
            clean.Pixels[i] = (float)(o.CameraOffsetAdu + o.GainAduPerPhoton * lambda);
        }
        return new Frame(noisy, clean);
    }

    /// <summary>Generates <paramref name="count"/> independent FOVs as normalized <see cref="ImagePair"/>s.</summary>
    public static List<ImagePair> GenerateDataset(int count, int size, int seed, SyntheticOptions? options = null)
    {
        var result = new List<ImagePair>(count);
        for (int i = 0; i < count; i++)
        {
            var frame = Generate(size, size, seed + 7919 * i, options);
            var (pair, _) = new ImagePair(frame.Noisy, frame.Clean, $"synthetic-{i:D3}", $"synthetic-{i:D3}").Normalize();
            result.Add(pair);
        }
        return result;
    }

    /// <summary>Noise-free intensity field, roughly in [0, 1].</summary>
    /// <remarks>
    /// (<paramref name="ox"/>, <paramref name="oy"/>) moves every structure's position, drawing the same random numbers
    /// in the same order, so the same seed gives the same scene displaced by exactly that much.
    /// </remarks>
    private static double[] RenderSignal(int width, int height, Random rng, SyntheticOptions o, double ox = 0, double oy = 0)
    {
        var field = new double[width * height];
        double scale = Math.Min(width, height);

        // Smooth autofluorescence: a constant floor plus a few very wide blobs.
        for (int i = 0; i < field.Length; i++) field[i] = o.Autofluorescence * 0.5;
        for (int k = 0; k < 3; k++)
            AddGaussian(field, width, height, rng.NextDouble() * width + ox, rng.NextDouble() * height + oy,
                        scale * (0.25 + 0.25 * rng.NextDouble()), o.Autofluorescence);

        for (int c = 0; c < o.Cells; c++) AddCell(field, width, height, rng, scale, ox, oy);
        for (int f = 0; f < o.Filaments; f++) AddFilament(field, width, height, rng, scale, ox, oy);
        for (int p = 0; p < o.Puncta; p++)
            AddGaussian(field, width, height, rng.NextDouble() * width + ox, rng.NextDouble() * height + oy,
                        0.8 + 0.7 * rng.NextDouble(), 0.5 + 0.5 * rng.NextDouble());

        for (int i = 0; i < field.Length; i++) field[i] = Math.Min(field[i], 1.2);
        return field;
    }

    private static void AddCell(double[] field, int width, int height, Random rng, double scale, double ox, double oy)
    {
        double cx = rng.NextDouble() * width + ox, cy = rng.NextDouble() * height + oy;
        double rx = scale * (0.06 + 0.09 * rng.NextDouble());
        double ry = rx * (0.6 + 0.6 * rng.NextDouble());
        double angle = rng.NextDouble() * Math.PI;
        double cos = Math.Cos(angle), sin = Math.Sin(angle);
        double body = 0.25 + 0.15 * rng.NextDouble();
        double reach = Math.Max(rx, ry) * 1.4;

        ForEachPixelNear(width, height, cx, cy, reach, (x, y, i) =>
        {
            double dx = x - cx, dy = y - cy;
            double u = (dx * cos + dy * sin) / rx, v = (-dx * sin + dy * cos) / ry;
            double r = Math.Sqrt(u * u + v * v);
            double membrane = 1.0 / (1.0 + Math.Exp((r - 1.0) / 0.08));   // soft-edged body
            double nucleus = Math.Exp(-r * r / (2 * 0.22 * 0.22));         // brighter core
            field[i] += body * membrane + 0.3 * nucleus;
        });
    }

    private static void AddFilament(double[] field, int width, int height, Random rng, double scale, double ox, double oy)
    {
        double x = rng.NextDouble() * width + ox, y = rng.NextDouble() * height + oy;
        double heading = rng.NextDouble() * 2 * Math.PI;
        double amplitude = 0.35 + 0.35 * rng.NextDouble();
        int steps = (int)(scale * (0.3 + 0.5 * rng.NextDouble()));
        const double sigma = 0.8;

        for (int s = 0; s < steps; s++)
        {
            ForEachPixelNear(width, height, x, y, 3 * sigma, (px, py, i) =>
            {
                double d2 = (px - x) * (px - x) + (py - y) * (py - y);
                field[i] = Math.Max(field[i], field[i] * 0.5 + amplitude * Math.Exp(-d2 / (2 * sigma * sigma)));
            });
            heading += 0.15 * SampleGaussian(rng);
            x += Math.Cos(heading);
            y += Math.Sin(heading);
        }
    }

    private static void AddGaussian(double[] field, int width, int height, double cx, double cy, double sigma, double amplitude) =>
        ForEachPixelNear(width, height, cx, cy, 3.5 * sigma, (x, y, i) =>
        {
            double d2 = (x - cx) * (x - cx) + (y - cy) * (y - cy);
            field[i] += amplitude * Math.Exp(-d2 / (2 * sigma * sigma));
        });

    private static void ForEachPixelNear(int width, int height, double cx, double cy, double radius, Action<int, int, int> visit)
    {
        int x0 = Math.Max(0, (int)Math.Floor(cx - radius)), x1 = Math.Min(width - 1, (int)Math.Ceiling(cx + radius));
        int y0 = Math.Max(0, (int)Math.Floor(cy - radius)), y1 = Math.Min(height - 1, (int)Math.Ceiling(cy + radius));
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                visit(x, y, y * width + x);
    }

    internal static double SampleGaussian(Random rng)
    {
        // Box–Muller; 1 − U avoids log(0).
        double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }

    internal static double SamplePoisson(double lambda, Random rng)
    {
        if (lambda <= 0) return 0;
        if (lambda > 60)   // normal approximation is accurate here and avoids long loops
            return Math.Max(0, Math.Round(lambda + Math.Sqrt(lambda) * SampleGaussian(rng)));

        // Knuth's multiplication method.
        double limit = Math.Exp(-lambda), product = 1.0;
        int k = 0;
        do { k++; product *= rng.NextDouble(); } while (product > limit);
        return k - 1;
    }
}
