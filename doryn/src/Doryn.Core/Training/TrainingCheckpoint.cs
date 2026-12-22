using System.Runtime.InteropServices;
using System.Text;
using Doryn.Model;
using Doryn.Weights;

namespace Doryn.Training;

/// <summary>
/// A trainer's whole state in one file (T4), written through <see cref="IO.AtomicFile"/>, so a resumed run takes the
/// same steps bit for bit (gate 6). Layout, little-endian:
/// <code>
/// "DORYNCKP"  u32 version (1, 2 or 3)
/// u8 arm (0 A0, 1 A1, 2 A2, 3 A2-O, 4 A2-1)  u64 seed  i64 steps N  i32 batch  f32 λ  f32 d  string manifest
/// version 3 only: u8 schedule (1 horizon)
/// config: i32 × 13 (vocabulary, d_model, heads, KV heads, head dim, FFN, prelude/core/coda layers, context,
///   max/token/min thought steps), f32 × 4 (RMS ε, RoPE θ, τ_p, τ_δ), versions 2 and 3: f32 τ_r  u32 request view
/// i32 parameter count P
/// i64 step  |  Adam: i64 t  f64 β₁ᵗ  f64 β₂ᵗ  f32 lr  |  average: i64 t  f64 dᵗ
/// f32[P] parameters  f32[P] m  f32[P] v  f32[P] ema
/// u32 CRC-32C of every byte before it
/// </code>
/// Strings are .NET's length-prefixed UTF-8. The threads are not stored: they change no bit. Version 2 adds weight
/// format 1.1's two fields (SPEC §3); the writer writes version 1 for a config without them, byte for byte as before,
/// and the reader refuses a version 2 file whose config version 1 holds, so each trainer has one encoding. Version 3 is
/// a run of a schedule other than the fractional one (Tier 4's horizon, PATHWAY §12, 2026-12-21), with format 1.1's
/// fields whatever its config; the fractional schedule is never written as version 3, so its checkpoints keep their bytes.
/// </summary>
public static class TrainingCheckpoint
{
    private static readonly byte[] Magic = "DORYNCKP"u8.ToArray();
    private const uint Version = 3;   // the highest version this build reads

    /// <summary>The lowest version that holds <paramref name="c"/>: 2 when it uses a field of weight format 1.1, else 1.</summary>
    public static uint VersionFor(ModelConfig c) => WeightFileFormat.MinorFor(c) == 0 ? 1u : 2u;

    /// <summary>A trainer's version: 3 for a schedule other than the fractional one, else <see cref="VersionFor(ModelConfig)"/>.</summary>
    public static uint VersionFor(TrainerOptions o, ModelConfig c) => o.Schedule == TrainingSchedule.Fractional ? VersionFor(c) : 3u;

    /// <summary>Writes the trainer's state to <paramref name="path"/> (atomically).</summary>
    public static void Write(Trainer trainer, string path) => IO.AtomicFile.Write(path, Serialize(trainer));

    /// <summary>The checkpoint's bytes.</summary>
    public static byte[] Serialize(Trainer trainer)
    {
        var o = trainer.Options;
        var adam = trainer.Optimizer.State;
        var avg = trainer.Average.State;
        int p = trainer.Model.Layout.Count;
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            uint version = VersionFor(o, trainer.Model.Config);
            w.Write(Magic);
            w.Write(version);
            w.Write((byte)o.Arm);
            w.Write(o.Seed);
            w.Write(o.Steps);
            w.Write(o.BatchSize);
            w.Write(o.HaltLambda);
            w.Write(o.AverageDecay);
            w.Write(o.Manifest);
            if (version >= 3) w.Write((byte)o.Schedule);
            WriteConfig(w, trainer.Model.Config, version);
            w.Write(p);
            w.Write(trainer.Step);
            w.Write(adam.Step);
            w.Write(adam.Beta1Power);
            w.Write(adam.Beta2Power);
            w.Write(adam.LearningRate);
            w.Write(avg.Steps);
            w.Write(avg.DecayPower);
            foreach (var values in new[] { trainer.Model.Parameters, adam.M, adam.V, avg.Ema })
                w.Write(MemoryMarshal.AsBytes(values.AsSpan()));
        }
        uint crc = Crc32C.Compute(ms.GetBuffer().AsSpan(0, (int)ms.Length));
        ms.Write(BitConverter.GetBytes(crc));
        return ms.ToArray();
    }

    /// <summary>Reads a checkpoint back into a trainer that continues the run on <paramref name="train"/>.</summary>
    /// <param name="threads">Threads for the resumed run; they change no bit.</param>
    /// <exception cref="InvalidDataException">The file is not a version 1, 2 or 3 checkpoint, is truncated or fails its CRC.</exception>
    public static Trainer Read(string path, IReadOnlyList<Example> train, int threads) => Deserialize(File.ReadAllBytes(path), train, threads);

    /// <summary>The trainer a checkpoint's bytes describe.</summary>
    public static Trainer Deserialize(byte[] bytes, IReadOnlyList<Example> train, int threads)
    {
        if (bytes.Length < Magic.Length + 8 || !bytes.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new InvalidDataException("not a DORYN training checkpoint");
        uint stored = BitConverter.ToUInt32(bytes, bytes.Length - 4);
        if (Crc32C.Compute(bytes.AsSpan(0, bytes.Length - 4)) != stored) throw new InvalidDataException("the checkpoint fails its CRC-32C");
        using var r = new BinaryReader(new MemoryStream(bytes, 0, bytes.Length - 4), Encoding.UTF8);
        r.ReadBytes(Magic.Length);
        uint version = r.ReadUInt32();
        if (version is < 1 or > Version) throw new InvalidDataException($"checkpoint version {version}; this build reads 1 to {Version}");
        var options = new TrainerOptions
        {
            Arm = (Arm)r.ReadByte(), Seed = r.ReadUInt64(), Steps = r.ReadInt64(), BatchSize = r.ReadInt32(),
            HaltLambda = r.ReadSingle(), AverageDecay = r.ReadSingle(), Manifest = r.ReadString(), Threads = threads,
        };
        if (!Enum.IsDefined(options.Arm)) throw new InvalidDataException($"unknown arm {(int)options.Arm}");
        if (version >= 3)
        {
            options = options with { Schedule = (TrainingSchedule)r.ReadByte() };
            if (!Enum.IsDefined(options.Schedule) || options.Schedule == TrainingSchedule.Fractional)
                throw new InvalidDataException($"a version 3 checkpoint of schedule {(int)options.Schedule}; version 3 holds the horizon schedule");
        }
        var config = ReadConfig(r, version);
        if (version < 3)
        {
            if (VersionFor(config) != version)
                throw new InvalidDataException($"a version {version} checkpoint of a config that version {VersionFor(config)} holds");
        }
        if (train.FirstOrDefault(e => e.View != config.RequestView) is { } other)
            throw new InvalidDataException($"the checkpoint's model reads request view {config.RequestView}, and {other.Id} is in view {other.View}");
        int p = r.ReadInt32();
        long step = r.ReadInt64();
        long adamStep = r.ReadInt64();
        double b1 = r.ReadDouble(), b2 = r.ReadDouble();
        float lr = r.ReadSingle();
        long avgSteps = r.ReadInt64();
        double power = r.ReadDouble();
        var layout = new ParameterLayout(config);
        if (layout.Count != p) throw new InvalidDataException($"{p} parameters for a config of {layout.Count}");
        float[] Floats()
        {
            var a = new float[p];
            int read = r.Read(MemoryMarshal.AsBytes(a.AsSpan()));
            if (read != p * sizeof(float)) throw new InvalidDataException("the checkpoint is truncated");
            return a;
        }
        var parameters = Floats();
        var m = Floats();
        var v = Floats();
        var ema = Floats();
        if (r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException("the checkpoint has trailing bytes");
        var optimizer = new AdamOptimizer(p, lr) { ClipNorm = TrainingPlan.ClipNorm };
        optimizer.Restore(m, v, adamStep, b1, b2);
        var average = new WeightAverage(p, options.AverageDecay);
        average.Restore(ema, avgSteps, power);
        return new Trainer(new TrainableModel(layout, parameters), options, train, optimizer, average, step);
    }

    private static void WriteConfig(BinaryWriter w, ModelConfig c, uint version)
    {
        foreach (int v in new[] { c.VocabSize, c.DModel, c.Heads, c.KvHeads, c.HeadDim, c.FfnDim, c.PreludeLayers, c.CoreLayers, c.CodaLayers,
                                  c.MaxSeqLen, c.MaxThoughtSteps, c.TokenSteps, c.MinThoughtSteps })
            w.Write(v);
        foreach (float v in new[] { c.RmsEps, c.RopeTheta, c.HaltThreshold, c.ConvergenceEpsilon }) w.Write(v);
        if (version < 2) return;
        w.Write(c.RelativeConvergence);
        w.Write((uint)c.RequestView);
    }

    private static ModelConfig ReadConfig(BinaryReader r, uint version)
    {
        var i = Enumerable.Range(0, 13).Select(_ => r.ReadInt32()).ToArray();
        var f = Enumerable.Range(0, 4).Select(_ => r.ReadSingle()).ToArray();
        float tau = version >= 2 ? r.ReadSingle() : 0f;
        uint view = version >= 2 ? r.ReadUInt32() : 0u;   // all 32 bits: the config refuses a view this build lacks
        try
        {
            return new ModelConfig
            {
                VocabSize = i[0], DModel = i[1], Heads = i[2], KvHeads = i[3], HeadDim = i[4], FfnDim = i[5], PreludeLayers = i[6],
                CoreLayers = i[7], CodaLayers = i[8], MaxSeqLen = i[9], MaxThoughtSteps = i[10], TokenSteps = i[11], MinThoughtSteps = i[12],
                RmsEps = f[0], RopeTheta = f[1], HaltThreshold = f[2], ConvergenceEpsilon = f[3], RelativeConvergence = tau,
                RequestView = (int)view, WeightType = WeightDType.F32,
            }.Validated();
        }
        catch (ArgumentException e) { throw new InvalidDataException($"the checkpoint's config: {e.Message}", e); }
    }
}
