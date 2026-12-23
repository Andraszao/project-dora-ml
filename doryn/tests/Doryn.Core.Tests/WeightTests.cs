using System.Buffers.Binary;
using System.Text;
using Doryn.Model;
using Doryn.Tensors;
using Doryn.Weights;
using Xunit;
using static Doryn.Weights.WeightFileFormat;

namespace Doryn.Tests;

[Trait(Bricks.Trait, Bricks.Weights)]
public class Crc32CTests
{
    private static uint Bitwise(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0x82F63B78u : crc >> 1;
        }
        return ~crc;
    }

    [Fact]
    public void CheckValueAndBitwiseReference()
    {
        Assert.Equal(0xE3069283u, Crc32C.Compute("123456789"u8));
        Assert.Equal(0u, Crc32C.Compute([]));
        var rng = new SplitMix64(1);
        for (int n = 0; n <= 70; n++)
        {
            var data = new byte[n];
            for (int i = 0; i < n; i++) data[i] = (byte)rng.Next();
            Assert.Equal(Bitwise(data), Crc32C.Compute(data));
        }
    }
}

[Trait(Bricks.Trait, Bricks.Weights)]
public class WeightFileTests
{
    private static ModelWeights TinyWeights(WeightDType dtype = WeightDType.Q8_0) =>
        ModelWeights.Synthetic(ModelConfig.Tiny with { WeightType = dtype }, 1);

    /// <summary>A model that only format 1.1 holds: τ_r above 0 (and ε 0, so that one convergence rule applies).</summary>
    private static ModelWeights TauWeights(float tau = 0.02f) =>
        ModelWeights.Synthetic(ModelConfig.Tiny with { ConvergenceEpsilon = 0f, RelativeConvergence = tau }, 1);

    private static readonly GenerationRequest Probe = new() { Prompt = "What is 17 * 23?", MaxNewTokens = 24 };

    /// <summary>Recomputes the header and table CRCs after a deliberate edit, so the semantic rule (not the checksum) must catch it.</summary>
    private static void Reseal(byte[] f)
    {
        int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(f.AsSpan(OffTensorCount));
        BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(OffTableCrc), Crc32C.Compute(f.AsSpan(HeaderSize, EntrySize * count)));
        BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(OffHeaderCrc), Crc32C.Compute(f.AsSpan(0, OffHeaderCrc)));
    }

    private static WeightFileError Refusal(byte[] f)
    {
        var e = Assert.Throws<WeightFileException>(() => WeightFile.FromBytes(f).Dispose());
        return e.Error;
    }

    [Theory]
    [InlineData(WeightDType.F32)]
    [InlineData(WeightDType.Q8_0)]
    public void RoundTripIsBitExactAndRunsIdentically(WeightDType dtype)
    {
        var weights = TinyWeights(dtype);
        var bytes = WeightFileWriter.Serialize(weights);
        using var file = WeightFile.FromBytes(bytes);
        Assert.Equal(weights.Config, file.Weights.Config);
        Assert.Equal(weights.Provenance, file.Weights.Provenance);
        Assert.False(file.Weights.Trained);
        foreach (var ((specA, a), (specB, b)) in weights.Tensors().Zip(file.Weights.Tensors()))
        {
            Assert.Equal(specA, specB);
            Assert.Equal(a.DType, b.DType);
            Assert.True(a.F32.Span.SequenceEqual(b.F32.Span), specA.Name);
            Assert.True(a.Quants.Span.SequenceEqual(b.Quants.Span), specA.Name);
            Assert.True(a.Scales.Span.SequenceEqual(b.Scales.Span), specA.Name);
        }
        Assert.Equal(new Generator(new RecurrentModel(weights)).Generate(Probe).Fingerprint(),
                     new Generator(new RecurrentModel(file.Weights)).Generate(Probe).Fingerprint());
        Assert.Equal(bytes, WeightFileWriter.Serialize(file.Weights));     // re-serializing the loaded model is byte-identical
    }

    [Fact]
    public void TheSerializedTinyModelIsPinned()
    {
        var h = new Fnv64();
        foreach (byte b in WeightFileWriter.Serialize(TinyWeights())) h.Add(b);
        Assert.Equal(Golden.TinyDwt, h.Hex);
    }

    [Fact]
    public void HeaderFieldsSitWhereTheSpecSays()
    {
        var c = ModelConfig.Tiny;
        var f = WeightFileWriter.Serialize(TinyWeights());
        Assert.Equal("DORYNWT\0"u8.ToArray(), f[..8]);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(f.AsSpan(8)));
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(f.AsSpan(10)));
        Assert.Equal(256u, BinaryPrimitives.ReadUInt32LittleEndian(f.AsSpan(12)));
        Assert.Equal((ulong)f.Length, BinaryPrimitives.ReadUInt64LittleEndian(f.AsSpan(16)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(f.AsSpan(52)));                 // Q8_0
        Assert.Equal((uint)c.DModel, BinaryPrimitives.ReadUInt32LittleEndian(f.AsSpan(60)));
        Assert.Equal((uint)c.MaxThoughtSteps, BinaryPrimitives.ReadUInt32LittleEndian(f.AsSpan(96)));
        Assert.Equal(c.RopeTheta, BinaryPrimitives.ReadSingleLittleEndian(f.AsSpan(108)));
        Assert.StartsWith("synthetic seed=1", Encoding.UTF8.GetString(f, 128, 64));
        Assert.True(f.AsSpan(192, 60).IndexOfAnyExcept((byte)0) < 0);                         // 1.0: 192–251 reserved, zero
        Assert.Equal(Crc32C.Compute(f.AsSpan(0, 252)), BinaryPrimitives.ReadUInt32LittleEndian(f.AsSpan(252)));
        Assert.Equal("embed\0"u8.ToArray(), f[256..262]);
        Assert.Equal(0L, f.Length % 64);
        using var file = WeightFile.FromBytes(f);
        Assert.All(file.Entries, e => Assert.Equal(0L, e.Offset % 64));
    }

    [Fact]
    public void EveryCorruptedByteIsRefused()
    {
        RefusesEveryCorruptedByte(WeightFileWriter.Serialize(TinyWeights()));        // format 1.0
        RefusesEveryCorruptedByte(WeightFileWriter.Serialize(TauWeights()));         // format 1.1
    }

    private static void RefusesEveryCorruptedByte(byte[] f)
    {
        // Every byte of a valid file is covered by a checksum or a must-be-zero rule. Flip all header and table bytes, every
        // padding byte, and a sample of payload bytes: each flip must be refused.
        using (var ok = WeightFile.FromBytes(f)) Assert.NotEmpty(ok.Entries);
        var positions = new List<int>();
        using (var file = WeightFile.FromBytes((byte[])f.Clone()))
        {
            positions.AddRange(Enumerable.Range(0, (int)DataOffset(file.Entries.Count)));
            foreach (var e in file.Entries)
                for (long p = e.Offset + e.Bytes; p < Align(e.Offset + e.Bytes); p++) positions.Add((int)p);
            var rng = new SplitMix64(3);
            foreach (var e in file.Entries)
                for (int k = 0; k < Math.Min(64, (int)e.Bytes); k++) positions.Add((int)(e.Offset + (long)(rng.Next() % (ulong)e.Bytes)));
        }
        var flipRng = new SplitMix64(4);
        int refused = 0;
        foreach (int p in positions)
        {
            byte original = f[p];
            f[p] ^= (byte)(1 + flipRng.NextInt(255));
            Refusal(f);
            f[p] = original;
            refused++;
        }
        Assert.True(refused > 2000, $"only {refused} positions tried");
        using var restored = WeightFile.FromBytes(f);                  // the restored file still loads
    }

    [Fact]
    public void LengthChangesAreRefused()
    {
        var f = WeightFileWriter.Serialize(TinyWeights());
        Assert.Equal(WeightFileError.SizeMismatch, Refusal(f[..^1]));
        Assert.Equal(WeightFileError.SizeMismatch, Refusal([.. f, 0]));
        Assert.Equal(WeightFileError.Truncated, Refusal(f[..100]));
        Assert.Equal(WeightFileError.BadMagic, Refusal(Encoding.ASCII.GetBytes(new string('x', 300))));
    }

    [Fact]
    public void SemanticRulesHoldEvenWithValidChecksums()
    {
        var good = WeightFileWriter.Serialize(TinyWeights());
        byte[] Edit(Action<byte[]> change)
        {
            var f = (byte[])good.Clone();
            change(f);
            Reseal(f);
            return f;
        }
        int entry0 = HeaderSize, entry1 = HeaderSize + EntrySize;
        Assert.Equal(WeightFileError.UnsupportedVersion, Refusal(Edit(f => f[OffMajor] = 2)));
        Assert.Equal(WeightFileError.UnsupportedVersion, Refusal(Edit(f => f[OffMinor] = 2)));
        Assert.Equal(WeightFileError.HeaderField, Refusal(Edit(f => f[OffFlags] = 2)));
        Assert.Equal(WeightFileError.BadConfig, Refusal(Edit(f => BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(OffDModel), 48))));
        Assert.Equal(WeightFileError.BadConfig, Refusal(Edit(f => BinaryPrimitives.WriteSingleLittleEndian(f.AsSpan(OffHaltThreshold), float.NaN))));
        Assert.Equal(WeightFileError.BadConfig, Refusal(Edit(f => f[OffTokenizer] = 2)));
        Assert.Equal(WeightFileError.NonZeroPadding, Refusal(Edit(f => f[OffReserved + 3] = 1)));
        Assert.Equal(WeightFileError.NonZeroPadding, Refusal(Edit(f => f[OffProvenance + 60] = (byte)'x')));
        Assert.Equal(WeightFileError.TensorName, Refusal(Edit(f => f[entry1] = (byte)'q')));
        Assert.Equal(WeightFileError.TensorDType, Refusal(Edit(f => f[entry0 + EntDType] = 1)));
        Assert.Equal(WeightFileError.TensorShape, Refusal(Edit(f => f[entry0 + EntRows] += 1)));
        Assert.Equal(WeightFileError.TensorOffset, Refusal(Edit(f => f[entry1 + EntOffset] += 64)));
        Assert.Equal(WeightFileError.TensorChecksum, Refusal(Edit(f => f[entry1 + EntCrc] ^= 1)));
        // A file written for another config can't pose as this one: the counts and shapes follow the header.
        var f32 = WeightFileWriter.Serialize(TinyWeights(WeightDType.F32));
        Assert.Equal(WeightFileError.TensorDType, Refusal(EditOther(f32)));

        static byte[] EditOther(byte[] other)
        {
            var f = (byte[])other.Clone();
            BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(OffWeightDType), 1);    // claims Q8_0, holds F32 matrices
            Reseal(f);
            return f;
        }
    }

    [Fact]
    public void TheWriterWritesTheLowestMinorThatHoldsTheModel()
    {
        Assert.Equal(0, MinorFor(ModelConfig.Tiny));
        Assert.Equal(1, MinorFor(TauWeights().Config));
        Assert.Equal(1, MinorFor(ModelConfig.Tiny with { RequestView = 1 }));
        // A model that uses no 1.1 field is written as 1.0, with all of 192–251 zero, and reads back as view 0 and τ_r 0.
        var f10 = WeightFileWriter.Serialize(TinyWeights());
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(f10.AsSpan(OffMinor)));
        Assert.True(f10.AsSpan(OffRequestView, OffHeaderCrc - OffRequestView).IndexOfAnyExcept((byte)0) < 0);
        using (var file = WeightFile.FromBytes(f10))
        {
            Assert.Equal(0, file.FormatMinor);
            Assert.Equal(0, file.Weights.Config.RequestView);
            Assert.Equal(0, BitConverter.SingleToInt32Bits(file.Weights.Config.RelativeConvergence));
        }
        // A τ_r model needs 1.1: view 0 at 192, τ_r at 196, and 200–251 still zero.
        var f11 = WeightFileWriter.Serialize(TauWeights());
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(f11.AsSpan(OffMinor)));
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(f11.AsSpan(192)));
        Assert.Equal(0.02f, BinaryPrimitives.ReadSingleLittleEndian(f11.AsSpan(196)));
        Assert.True(f11.AsSpan(200, 52).IndexOfAnyExcept((byte)0) < 0);
        Assert.Equal(f10.Length, f11.Length);
        using var tau = WeightFile.FromBytes(f11);
        Assert.Equal(1, tau.FormatMinor);
        Assert.Equal(TauWeights().Config, tau.Weights.Config);
        Assert.Equal(f11, WeightFileWriter.Serialize(tau.Weights));
    }

    [Fact]
    public void TheNewFieldsSitAtBytes192And196()
    {
        // Values that no default and no fixture holds: the request view at 192 (u32 LE) and τ_r at 196 (f32 LE).
        var h = new byte[HeaderSize];
        WeightFileWriter.WriteConfig(h, ModelConfig.Tiny with { RequestView = 0x01020304, ConvergenceEpsilon = 0f, RelativeConvergence = 0.25f });
        Assert.Equal(new byte[] { 4, 3, 2, 1 }, h[192..196]);
        Assert.Equal(0.25f, BinaryPrimitives.ReadSingleLittleEndian(h.AsSpan(196)));
        Assert.True(h.AsSpan(200, 52).IndexOfAnyExcept((byte)0) < 0);
        // The reader takes the config's values from the same bytes, all 32 bits of the view.
        var f = WeightFileWriter.Serialize(TauWeights());
        string Refused(Action<byte[]> change)
        {
            var g = (byte[])f.Clone();
            change(g);
            Reseal(g);
            var e = Assert.Throws<WeightFileException>(() => WeightFile.FromBytes(g).Dispose());
            Assert.Equal(WeightFileError.BadConfig, e.Error);
            return e.Message;
        }
        Assert.StartsWith("BadConfig: request_view 7 isn't implemented", Refused(g => g[192] = 7));
        Assert.StartsWith("BadConfig: request_view 4294967295 isn't implemented", Refused(g => g.AsSpan(192, 4).Fill(0xFF)));
        var quarter = (byte[])f.Clone();
        BinaryPrimitives.WriteSingleLittleEndian(quarter.AsSpan(196), 0.25f);
        Reseal(quarter);
        using var file = WeightFile.FromBytes(quarter);
        Assert.Equal(0.25f, file.Weights.Config.RelativeConvergence);
        Assert.Equal(0, file.Weights.Config.RequestView);
    }

    [Fact]
    public void EachMinorHasItsOwnReservedBytesAndOneEncoding()
    {
        var f10 = WeightFileWriter.Serialize(TinyWeights());
        var f11 = WeightFileWriter.Serialize(TauWeights());
        static byte[] Edit(byte[] good, Action<byte[]> change)
        {
            var f = (byte[])good.Clone();
            change(f);
            Reseal(f);
            return f;
        }
        // 1.0 has no 1.1 field: any value in 192–199 is padding there, as is the rest up to 251.
        foreach (int at in new[] { 192, 195, 196, 199, 200, 251 })
            Assert.Equal(WeightFileError.NonZeroPadding, Refusal(Edit(f10, f => f[at] = 1)));
        // 1.1's reserved bytes are 200–251.
        foreach (int at in new[] { 200, 223, 251 })
            Assert.Equal(WeightFileError.NonZeroPadding, Refusal(Edit(f11, f => f[at] = 1)));
        // One model, one encoding: a 1.1 header for a model that 1.0 holds is refused, not read as 1.0.
        Assert.Equal(WeightFileError.HeaderField, Refusal(Edit(f10, f => f[OffMinor] = 1)));
        Assert.Equal(WeightFileError.HeaderField, Refusal(Edit(f11, f => BinaryPrimitives.WriteSingleLittleEndian(f.AsSpan(196), 0f))));
        Assert.Equal(WeightFileError.NonZeroPadding, Refusal(Edit(f11, f => f[OffMinor] = 0)));
        Assert.Equal(WeightFileError.UnsupportedVersion, Refusal(Edit(f11, f => f[OffMinor] = 2)));
        // τ_r's range and the one-rule check hold in a header as in a config.
        foreach (float bad in new[] { 1f, -0f, -0.5f, float.NaN, float.PositiveInfinity })
            Assert.Equal(WeightFileError.BadConfig, Refusal(Edit(f11, f => BinaryPrimitives.WriteSingleLittleEndian(f.AsSpan(196), bad))));
        Assert.Equal(WeightFileError.BadConfig, Refusal(Edit(f11, f => BinaryPrimitives.WriteSingleLittleEndian(f.AsSpan(OffConvergence), 1e-3f))));
    }

    [Fact]
    public void MappedFilesServeTheSameModelAndRefuseUseAfterDispose()
    {
        var weights = TinyWeights();
        string dir = Path.Combine(Path.GetTempPath(), "doryn-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "tiny.dwt");
            WeightFileWriter.Write(weights, path);
            Assert.Single(Directory.GetFiles(dir));                     // the temporary file was renamed away
            var file = WeightFile.OpenMapped(path);
            Assert.True(file.IsMapped);
            var model = new RecurrentModel(file.Weights);
            Assert.Equal(new Generator(new RecurrentModel(weights)).Generate(Probe).Fingerprint(), new Generator(model).Generate(Probe).Fingerprint());
            file.Dispose();
            Assert.Throws<ObjectDisposedException>(() => new Generator(model).Generate(Probe));

            File.WriteAllBytes(path, new byte[10]);
            Assert.Equal(WeightFileError.Truncated, Assert.Throws<WeightFileException>(() => WeightFile.OpenMapped(path)).Error);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ProvenanceRules()
    {
        var w = TinyWeights();
        var trained = ModelWeights.FromTensors(w.Config, s => w.Tensors().First(t => t.Spec.Name == s.Name).Payload, "run 7 — ünïcode", trained: true);
        using var file = WeightFile.FromBytes(WeightFileWriter.Serialize(trained));
        Assert.True(file.Weights.Trained);
        Assert.Equal("run 7 — ünïcode", file.Weights.Provenance);
        var tooLong = ModelWeights.FromTensors(w.Config, s => w.Tensors().First(t => t.Spec.Name == s.Name).Payload, new string('p', 64), false);
        Assert.Throws<ArgumentException>(() => WeightFileWriter.Serialize(tooLong));
    }
}

/// <summary>B-1: the one durable writer. The flush to the device must happen before the rename makes the file visible.</summary>
[Trait(Bricks.Trait, Bricks.Weights)]
public class AtomicFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "doryn-atomic-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>Records every Flush(bool) and what the target held at that moment.</summary>
    private sealed class RecordingStream(string path, string target, List<(bool ToDisk, string? TargetThen)> log)
        : FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)
    {
        public override void Flush(bool flushToDisk)
        {
            log.Add((flushToDisk, File.Exists(target) ? File.ReadAllText(target) : null));
            base.Flush(flushToDisk);
        }
    }

    private sealed class FailingStream(string path) : FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)
    {
        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("disk full (simulated)");
    }

    [Fact]
    public void FlushesToTheDeviceBeforeTheRename()
    {
        string target = Path.Combine(_dir, "w.json");
        Doryn.IO.AtomicFile.WriteText(target, "old");
        var log = new List<(bool ToDisk, string? TargetThen)>();
        Doryn.IO.AtomicFile.Write(target, Encoding.UTF8.GetBytes("new"), p => new RecordingStream(p, target, log));
        Assert.Contains(log, f => f.ToDisk && f.TargetThen == "old");
        Assert.Equal("new", File.ReadAllText(target));
        Assert.Equal(["w.json"], Directory.EnumerateFileSystemEntries(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public void AFailedWriteLeavesTheTargetAndNoTemporaryFile()
    {
        string target = Path.Combine(_dir, "w.json");
        Doryn.IO.AtomicFile.WriteText(target, "old");
        Assert.Throws<IOException>(() => Doryn.IO.AtomicFile.Write(target, Encoding.UTF8.GetBytes("new"), p => new FailingStream(p)));
        Assert.Equal("old", File.ReadAllText(target));
        Assert.Equal(["w.json"], Directory.EnumerateFileSystemEntries(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public void NeverDeletesATemporaryNameItDidNotCreate()
    {
        string target = Path.Combine(_dir, "w.json");
        Doryn.IO.AtomicFile.WriteText(target, "old");
        string squatter = Path.Combine(_dir, "someone-elses.tmp");
        File.WriteAllText(squatter, "not ours");
        Assert.Throws<IOException>(() => Doryn.IO.AtomicFile.Write(target, Encoding.UTF8.GetBytes("new"),
            _ => new FileStream(squatter, FileMode.CreateNew, FileAccess.Write, FileShare.None)));
        Assert.Equal("not ours", File.ReadAllText(squatter));
        Assert.Equal("old", File.ReadAllText(target));
    }

    [Fact]
    public void CreatesMissingDirectoriesAndNeverReusesATemporaryName()
    {
        string target = Path.Combine(_dir, "a", "b", "w.bin");
        Doryn.IO.AtomicFile.Write(target, new byte[] { 1, 2, 3 });
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(target));
        Assert.NotEqual(Doryn.IO.AtomicFile.TempPath(target), Doryn.IO.AtomicFile.TempPath(target));
        Assert.Equal(Path.GetDirectoryName(target), Path.GetDirectoryName(Doryn.IO.AtomicFile.TempPath(target)));
    }
}

/// <summary>
/// B-5: every shipped .dwt minor version has a committed fixture whose SHA-256 this gate pins, and the current reader
/// must still read each one into exactly the model it was written from (SPEC.md §3.5). The fixtures' header values are
/// distinct from the defaults (and min_thought_steps from tokenizer_kind), so a moved field can't read back right. The
/// one exception (SPEC.md §3.5, rule 3) is 1.1's first fixture: its request view is the default 0, and its ε is 0, which
/// τ_r requires; <see cref="WeightFileTests"/> pins bytes 192 and 196 with values that aren't zero. The registers brick
/// (PATHWAY_NEXT §7 item 5) added 1.1's second fixture, with request view 1, a new file beside the first.
/// </summary>
[Trait(Bricks.Trait, Bricks.Weights)]
public class FormatFixtureTests
{
    private static readonly ModelConfig Config10 = new()
    {
        DModel = 32, Heads = 1, KvHeads = 1, HeadDim = 32, FfnDim = 64,
        PreludeLayers = 1, CoreLayers = 1, CodaLayers = 1, MaxSeqLen = 48,
        MaxThoughtSteps = 7, TokenSteps = 3, MinThoughtSteps = 2,
        RmsEps = 1e-6f, RopeTheta = 500f, HaltThreshold = 0.75f, ConvergenceEpsilon = 0.01f,
        WeightType = WeightDType.Q8_0,
    };

    private static readonly ModelConfig Config11 = Config10 with { ConvergenceEpsilon = 0f, RelativeConvergence = 0.02f };

    /// <summary>
    /// Each committed fixture: its minor, its file, the config it was written from and its SHA-256. A new fixture appends
    /// one row; none is ever edited. Every shipped minor has at least one.
    /// </summary>
    public static readonly (int Minor, string File, ModelConfig Config, string Sha256)[] Fixtures =
    [
        (0, "format-1.0.dwt", Config10, "84fc8ee1756d84378d50745ecdc2dc0fdaa1e375dc081c4df0b6139309acbe98"),
        // τ_r, the rule's value (PATHWAY §12), and view 0
        (1, "format-1.1.dwt", Config11, "660dc286b108de5e1db9937d8d59f1ce5bd2c819b106f585001661707c94dbbf"),
        // τ_r and view 1, §2.6's registers (PATHWAY_NEXT §7 item 5)
        (1, "format-1.1-view1.dwt", Config11 with { RequestView = 1 }, "06b855e81469ddee9e4f3966d37f02af79d58982d1d81cff72a2dc9873623309"),
        // τ_r and view 2, PATHWAY §12's lists, runs and separator names (2026-12-21; W2B)
        (1, "format-1.1-view2.dwt", Config11 with { RequestView = 2 }, "77d98a8643107e59782968dcd7b9884e97dea972c2a84e28a1e6d9841277ff22"),
    ];

    public const ulong Seed = 7;

    private static string FixturePath(string file) => Path.Combine(AppContext.BaseDirectory, "Fixtures", file);

    [Fact]
    public void EveryShippedMinorHasAPinnedFixture()
    {
        // Run once with DORYN_WRITE_FIXTURES=1 to create a new fixture in the source tree; it never overwrites one.
        if (Environment.GetEnvironmentVariable("DORYN_WRITE_FIXTURES") == "1")
            foreach (var (_, name, config, _) in Fixtures)
            {
                string source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../Fixtures", name));
                if (!File.Exists(source)) File.WriteAllBytes(source, WeightFileWriter.Serialize(ModelWeights.Synthetic(config, Seed)));
            }
        for (int minor = 0; minor <= WeightFileFormat.Minor; minor++)
            Assert.True(Fixtures.Any(x => x.Minor == minor), $"format 1.{minor} has no fixture");
        Assert.True(Fixtures.All(x => x.Minor <= WeightFileFormat.Minor), "a fixture for a minor this build doesn't ship");
        Assert.Equal(Fixtures.Length, Fixtures.Select(x => x.Config).Distinct().Count());
        foreach (var (_, name, _, sha256) in Fixtures)
        {
            Assert.True(File.Exists(FixturePath(name)), $"{name} is missing");
            Assert.Equal(sha256, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(FixturePath(name)))).ToLowerInvariant());
        }
        Assert.Equal(Fixtures.Select(x => x.File).Order(StringComparer.Ordinal),
                     Directory.GetFiles(Path.GetDirectoryName(FixturePath(Fixtures[0].File))!, "format-*.dwt").Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void TheCurrentReaderReadsEveryFixtureIntoTheModelItWasWrittenFrom()
    {
        foreach (var (minor, name, config, _) in Fixtures)
        {
            var expected = ModelWeights.Synthetic(config, Seed);
            using var file = WeightFile.FromBytes(File.ReadAllBytes(FixturePath(name)));
            Assert.Equal(minor, file.FormatMinor);
            Assert.Equal(config, file.Weights.Config);
            Assert.Equal($"synthetic seed={Seed} (untrained)", file.Weights.Provenance);
            Assert.False(file.Weights.Trained);
            foreach (var ((spec, a), (_, b)) in expected.Tensors().Zip(file.Weights.Tensors()))
            {
                Assert.True(a.F32.Span.SequenceEqual(b.F32.Span), spec.Name);
                Assert.True(a.Quants.Span.SequenceEqual(b.Quants.Span), spec.Name);
                Assert.True(a.Scales.Span.SequenceEqual(b.Scales.Span), spec.Name);
            }
        }
    }

    [Fact]
    public void TheCurrentWriterReproducesEveryFixture()
    {
        // The writer writes the lowest minor that holds a model, so each fixture's model comes back as its own minor's
        // bytes: a 1.0 model is still written as 1.0, bit for bit.
        foreach (var (minor, name, config, _) in Fixtures)
        {
            var bytes = WeightFileWriter.Serialize(ModelWeights.Synthetic(config, Seed));
            Assert.Equal(File.ReadAllBytes(FixturePath(name)), bytes);
            Assert.Equal(minor, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(OffMinor)));
            Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(OffTokenizer)));
            Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(OffMinThought)));
        }
    }
}
