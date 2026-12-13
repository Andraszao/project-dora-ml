using System.Buffers;
using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using Doryn.Model;
using static Doryn.Weights.WeightFileFormat;

namespace Doryn.Weights;

/// <summary>One validated tensor table entry.</summary>
public sealed record TensorEntry(string Name, WeightDType DType, int Rank, int Rows, int Cols, long Offset, long Bytes, uint Crc);

/// <summary>
/// A validated .dwt file and the model it holds. Tensor payloads are zero-copy views of the file's bytes: memory-mapped
/// read-only (<see cref="OpenMapped"/>) or a pinned array (<see cref="FromBytes"/>). Every rule of SPEC.md §3 is checked before
/// any tensor is exposed. Dispose only after every request using <see cref="Weights"/> has finished: afterwards the
/// tensors throw <see cref="ObjectDisposedException"/> when touched.
/// </summary>
public sealed unsafe class WeightFile : IDisposable
{
    private MemoryMappedFile? _map;
    private MemoryMappedViewAccessor? _view;
    private GCHandle _pin;
    private byte* _base;

    private WeightFile() { }

    public ModelWeights Weights { get; private set; } = null!;
    public IReadOnlyList<TensorEntry> Entries { get; private set; } = [];
    public long FileSize { get; private set; }

    /// <summary>The file's own minor version (the header's format_minor), not the reader's newest.</summary>
    public int FormatMinor { get; private set; }
    public bool IsMapped => _map is not null;
    public bool IsDisposed { get; private set; }

    /// <summary>Maps <paramref name="path"/> read-only and validates it, checksums included.</summary>
    public static WeightFile OpenMapped(string path)
    {
        RequireLittleEndian();
        var file = new WeightFile();
        try
        {
            long length = new FileInfo(path).Length;
            if (length < HeaderSize) throw new WeightFileException(WeightFileError.Truncated, $"{length} bytes; the header alone is {HeaderSize}");
            file._map = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
            file._view = file._map.CreateViewAccessor(0, length, MemoryMappedFileAccess.Read);
            byte* p = null;
            file._view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
            file._base = p + file._view.PointerOffset;
            file.Load(length);
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>Validates <paramref name="bytes"/> in place (pinned, not copied). Don't change the array while the result is alive.</summary>
    public static WeightFile FromBytes(byte[] bytes)
    {
        RequireLittleEndian();
        var file = new WeightFile();
        try
        {
            file._pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            file._base = (byte*)file._pin.AddrOfPinnedObject();
            file.Load(bytes.LongLength);
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        if (_view is not null)
        {
            if (_base is not null) _view.SafeMemoryMappedViewHandle.ReleasePointer();
            _view.Dispose();
        }
        _map?.Dispose();
        if (_pin.IsAllocated) _pin.Free();
        _base = null;
    }

    private static void RequireLittleEndian()
    {
        if (!BitConverter.IsLittleEndian)
            throw new WeightFileException(WeightFileError.BigEndianHost, ".dwt files are little-endian; this host is not");
    }

    private void Load(long length)
    {
        if (length > int.MaxValue) throw new WeightFileException(WeightFileError.HeaderField, "files over 2 GiB need a later format");
        var bytes = new ReadOnlySpan<byte>(_base, (int)length);
        var (config, provenance, trained, minor) = ReadHeader(bytes);
        FormatMinor = minor;
        var specs = ModelWeights.Specs(config);
        Entries = ReadTable(bytes, config, specs);
        FileSize = length;
        int next = 0;
        Weights = ModelWeights.FromTensors(config, spec =>
        {
            var e = Entries[next++];
            byte* at = _base + e.Offset;
            if (e.DType == WeightDType.F32)
                return TensorPayload.Floats(new MappedMemory<float>(this, (float*)at, checked((int)spec.Elements)).Memory);
            int n = checked((int)spec.Elements);
            return new TensorPayload(WeightDType.Q8_0, default,
                                     new MappedMemory<sbyte>(this, (sbyte*)at, n).Memory,
                                     new MappedMemory<float>(this, (float*)(at + n), n / Tensors.Q8_0.BlockSize).Memory);
        }, provenance, trained);
    }

    private static (ModelConfig Config, string Provenance, bool Trained, int Minor) ReadHeader(ReadOnlySpan<byte> f)
    {
        if (f.Length < HeaderSize) throw new WeightFileException(WeightFileError.Truncated, $"{f.Length} bytes; the header alone is {HeaderSize}");
        var h = f[..HeaderSize];
        if (!h[..8].SequenceEqual(Magic)) throw new WeightFileException(WeightFileError.BadMagic, "not a DORYN weight file");
        ushort major = U16(h, OffMajor), minor = U16(h, OffMinor);
        if (major != Major || minor > Minor)
            throw new WeightFileException(WeightFileError.UnsupportedVersion, $"format {major}.{minor}; this reader reads {Major}.0–{Major}.{Minor}");
        uint headerCrc = U32(h, OffHeaderCrc);
        if (Crc32C.Compute(h[..OffHeaderCrc]) != headerCrc)
            throw new WeightFileException(WeightFileError.HeaderChecksum, "the header's CRC-32C doesn't match");

        if (U32(h, OffHeaderSize) != HeaderSize) throw new WeightFileException(WeightFileError.HeaderField, "header_size must be 256");
        if (U64(h, OffFileSize) != (ulong)f.Length)
            throw new WeightFileException(WeightFileError.SizeMismatch, $"header says {U64(h, OffFileSize)} bytes; the file has {f.Length}");
        uint flags = U32(h, OffFlags);
        if ((flags & ~FlagTrained) != 0) throw new WeightFileException(WeightFileError.HeaderField, $"unknown flag bits 0x{flags:X}");
        if (U32(h, OffTokenizer) != ByteTokenizer.Kind) throw new WeightFileException(WeightFileError.BadConfig, $"tokenizer kind {U32(h, OffTokenizer)}; this reader knows 1");
        // Format 1.0 has no 1.1 field: all of 192–251 is reserved there, so a 1.0 header can't carry a 1.1 value.
        int reservedFrom = minor == 0 ? OffRequestView : OffReserved;
        if (h[reservedFrom..OffHeaderCrc].IndexOfAnyExcept((byte)0) >= 0)
            throw new WeightFileException(WeightFileError.NonZeroPadding, $"format 1.{minor}'s reserved header bytes ({reservedFrom}–{OffHeaderCrc - 1}) must be zero");
        string provenance = ReadProvenance(h.Slice(OffProvenance, ProvenanceBytes));

        uint dtype = U32(h, OffWeightDType);
        if (dtype > 1) throw new WeightFileException(WeightFileError.BadConfig, $"weight dtype {dtype}");
        var config = new ModelConfig
        {
            WeightType = (WeightDType)dtype, VocabSize = I32(h, OffVocab), DModel = I32(h, OffDModel), Heads = I32(h, OffHeads),
            KvHeads = I32(h, OffKvHeads), HeadDim = I32(h, OffHeadDim), FfnDim = I32(h, OffFfn), PreludeLayers = I32(h, OffPrelude),
            CoreLayers = I32(h, OffCore), CodaLayers = I32(h, OffCoda), MaxSeqLen = I32(h, OffMaxSeq),
            MaxThoughtSteps = I32(h, OffMaxThought), TokenSteps = I32(h, OffTokenSteps), MinThoughtSteps = I32(h, OffMinThought),
            RmsEps = F32(h, OffRmsEps), RopeTheta = F32(h, OffRopeTheta), HaltThreshold = F32(h, OffHaltThreshold),
            ConvergenceEpsilon = F32(h, OffConvergence), RequestView = (int)U32(h, OffRequestView),   // all 32 bits, unclamped
            RelativeConvergence = F32(h, OffRelativeConvergence),
        };
        if (config.Problem() is { } problem) throw new WeightFileException(WeightFileError.BadConfig, problem);
        // One model, one encoding: the writer writes the lowest minor that holds the model, and a reader accepts only that.
        if (minor != MinorFor(config))
            throw new WeightFileException(WeightFileError.HeaderField, $"format 1.{minor} for a model that format 1.{MinorFor(config)} holds");

        int count = ModelWeights.Specs(config).Count;
        if (U32(h, OffTensorCount) != (uint)count)
            throw new WeightFileException(WeightFileError.HeaderField, $"tensor_count {U32(h, OffTensorCount)}; this config has {count}");
        if (U64(h, OffTableOffset) != HeaderSize) throw new WeightFileException(WeightFileError.HeaderField, "table_offset must be 256");
        if (U64(h, OffDataOffset) != (ulong)DataOffset(count)) throw new WeightFileException(WeightFileError.HeaderField, "data_offset is wrong");
        long tableEnd = HeaderSize + (long)EntrySize * count;
        if (DataOffset(count) > f.Length) throw new WeightFileException(WeightFileError.Truncated, "the tensor table runs past the end of the file");
        if (Crc32C.Compute(f[HeaderSize..(int)tableEnd]) != U32(h, OffTableCrc))
            throw new WeightFileException(WeightFileError.TableChecksum, "the tensor table's CRC-32C doesn't match");
        if (f[(int)tableEnd..(int)DataOffset(count)].IndexOfAnyExcept((byte)0) >= 0)
            throw new WeightFileException(WeightFileError.NonZeroPadding, "padding after the tensor table must be zero");
        return (config, provenance, (flags & FlagTrained) != 0, minor);
    }

    private static string ReadProvenance(ReadOnlySpan<byte> field)
    {
        int end = field.IndexOf((byte)0);
        if (end < 0) throw new WeightFileException(WeightFileError.HeaderField, "provenance must end in a zero byte");
        if (field[end..].IndexOfAnyExcept((byte)0) >= 0)
            throw new WeightFileException(WeightFileError.NonZeroPadding, "bytes after the provenance text must be zero");
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(field[..end]);
        }
        catch (DecoderFallbackException)
        {
            throw new WeightFileException(WeightFileError.HeaderField, "provenance is not valid UTF-8");
        }
    }

    private static List<TensorEntry> ReadTable(ReadOnlySpan<byte> f, ModelConfig config, IReadOnlyList<TensorSpec> specs)
    {
        var entries = new List<TensorEntry>(specs.Count);
        Span<byte> expectedName = stackalloc byte[NameBytes];
        long cursor = DataOffset(specs.Count);
        for (int i = 0; i < specs.Count; i++)
        {
            var spec = specs[i];
            var e = f.Slice(HeaderSize + i * EntrySize, EntrySize);
            expectedName.Clear();
            Encoding.UTF8.GetBytes(spec.Name, expectedName);
            if (!e[..NameBytes].SequenceEqual(expectedName))
                throw new WeightFileException(WeightFileError.TensorName, $"entry {i} is '{Encoding.UTF8.GetString(e[..NameBytes]).TrimEnd('\0')}', expected '{spec.Name}'");
            var dtype = DTypeOf(spec, config.WeightType);
            if (e[EntDType] != (byte)dtype) throw new WeightFileException(WeightFileError.TensorDType, $"{spec.Name}: dtype {e[EntDType]}, expected {(byte)dtype}");
            if (e[EntRank] != spec.Rank || U32(e, EntRows) != (uint)spec.Rows || U32(e, EntCols) != (uint)spec.Cols)
                throw new WeightFileException(WeightFileError.TensorShape, $"{spec.Name}: rank {e[EntRank]} [{U32(e, EntRows)}, {U32(e, EntCols)}], expected rank {spec.Rank} [{spec.Rows}, {spec.Cols}]");
            if (U16(e, EntReserved) != 0) throw new WeightFileException(WeightFileError.NonZeroPadding, $"{spec.Name}: reserved bytes must be zero");
            if (U64(e, EntOffset) != (ulong)cursor)
                throw new WeightFileException(WeightFileError.TensorOffset, $"{spec.Name}: offset {U64(e, EntOffset)}, expected {cursor}");
            long bytes = PayloadBytes(spec, dtype);
            long end = cursor + bytes, next = Align(end);
            if (next > f.Length) throw new WeightFileException(WeightFileError.Truncated, $"{spec.Name} runs past the end of the file");
            var payload = f.Slice((int)cursor, (int)bytes);
            uint crc = U32(e, EntCrc);
            if (Crc32C.Compute(payload) != crc) throw new WeightFileException(WeightFileError.TensorChecksum, $"{spec.Name}: payload CRC-32C doesn't match");
            if (f[(int)end..(int)next].IndexOfAnyExcept((byte)0) >= 0)
                throw new WeightFileException(WeightFileError.NonZeroPadding, $"padding after {spec.Name} must be zero");
            entries.Add(new TensorEntry(spec.Name, dtype, spec.Rank, spec.Rows, spec.Cols, cursor, bytes, crc));
            cursor = next;
        }
        if (cursor != f.Length) throw new WeightFileException(WeightFileError.SizeMismatch, $"tensors end at {cursor}; the file has {f.Length} bytes");
        return entries;
    }

    private static ushort U16(ReadOnlySpan<byte> s, int at) => BinaryPrimitives.ReadUInt16LittleEndian(s[at..]);
    private static uint U32(ReadOnlySpan<byte> s, int at) => BinaryPrimitives.ReadUInt32LittleEndian(s[at..]);
    private static int I32(ReadOnlySpan<byte> s, int at) => (int)Math.Min(U32(s, at), int.MaxValue);
    private static ulong U64(ReadOnlySpan<byte> s, int at) => BinaryPrimitives.ReadUInt64LittleEndian(s[at..]);
    private static float F32(ReadOnlySpan<byte> s, int at) => BinaryPrimitives.ReadSingleLittleEndian(s[at..]);

    /// <summary>A Memory&lt;T&gt; over the file's bytes that refuses to hand out spans once the file is disposed.</summary>
    private sealed class MappedMemory<T>(WeightFile owner, T* pointer, int length) : MemoryManager<T> where T : unmanaged
    {
        public override Span<T> GetSpan()
        {
            ObjectDisposedException.ThrowIf(owner.IsDisposed, owner);
            return new Span<T>(pointer, length);
        }

        public override MemoryHandle Pin(int elementIndex = 0)
        {
            ObjectDisposedException.ThrowIf(owner.IsDisposed, owner);
            return new MemoryHandle(pointer + elementIndex);
        }

        public override void Unpin() { }
        protected override void Dispose(bool disposing) { }
    }
}
