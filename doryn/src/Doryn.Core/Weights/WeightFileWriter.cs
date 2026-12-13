using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Doryn.Model;
using static Doryn.Weights.WeightFileFormat;

namespace Doryn.Weights;

/// <summary>Serializes a model to .dwt format 1.0. The output is a pure function of the weights (no timestamps).</summary>
public static class WeightFileWriter
{
    /// <summary>Writes <paramref name="weights"/> to <paramref name="path"/> durably (<see cref="IO.AtomicFile"/>).</summary>
    public static void Write(ModelWeights weights, string path) => IO.AtomicFile.Write(path, Serialize(weights));

    public static byte[] Serialize(ModelWeights weights)
    {
        var c = weights.Config.Validated();
        var tensors = weights.Tensors().ToList();
        long dataOffset = DataOffset(tensors.Count);

        // Lay out payloads: each starts 64-aligned; the file ends at the last payload rounded up to 64.
        var offsets = new long[tensors.Count];
        long cursor = dataOffset;
        for (int i = 0; i < tensors.Count; i++)
        {
            offsets[i] = cursor;
            cursor = Align(cursor + PayloadBytes(tensors[i].Spec, tensors[i].Payload.DType));
        }
        long fileSize = cursor;
        var file = new byte[checked((int)fileSize)];

        // Payloads and the table.
        var table = file.AsSpan(HeaderSize, EntrySize * tensors.Count);
        for (int i = 0; i < tensors.Count; i++)
        {
            var (spec, payload) = tensors[i];
            var dst = file.AsSpan((int)offsets[i], (int)PayloadBytes(spec, payload.DType));
            if (payload.DType == WeightDType.F32)
                MemoryMarshal.AsBytes(payload.F32.Span).CopyTo(dst);
            else
            {
                var quants = MemoryMarshal.AsBytes(payload.Quants.Span);
                quants.CopyTo(dst);
                MemoryMarshal.AsBytes(payload.Scales.Span).CopyTo(dst[quants.Length..]);
            }
            var e = table.Slice(i * EntrySize, EntrySize);
            int nameLength = Encoding.UTF8.GetBytes(spec.Name, e[..NameBytes]);
            if (nameLength >= NameBytes) throw new InvalidOperationException($"tensor name too long: {spec.Name}");
            e[EntDType] = (byte)payload.DType;
            e[EntRank] = (byte)spec.Rank;
            BinaryPrimitives.WriteUInt32LittleEndian(e[EntRows..], (uint)spec.Rows);
            BinaryPrimitives.WriteUInt32LittleEndian(e[EntCols..], (uint)spec.Cols);
            BinaryPrimitives.WriteUInt32LittleEndian(e[EntCrc..], Crc32C.Compute(dst));
            BinaryPrimitives.WriteUInt64LittleEndian(e[EntOffset..], (ulong)offsets[i]);
        }

        // The header.
        var h = file.AsSpan(0, HeaderSize);
        Magic.CopyTo(h);
        BinaryPrimitives.WriteUInt16LittleEndian(h[OffMajor..], Major);
        BinaryPrimitives.WriteUInt16LittleEndian(h[OffMinor..], MinorFor(c));
        BinaryPrimitives.WriteUInt32LittleEndian(h[OffHeaderSize..], HeaderSize);
        BinaryPrimitives.WriteUInt64LittleEndian(h[OffFileSize..], (ulong)fileSize);
        BinaryPrimitives.WriteUInt32LittleEndian(h[OffFlags..], weights.Trained ? FlagTrained : 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(h[OffTensorCount..], (uint)tensors.Count);
        BinaryPrimitives.WriteUInt64LittleEndian(h[OffTableOffset..], HeaderSize);
        BinaryPrimitives.WriteUInt64LittleEndian(h[OffDataOffset..], (ulong)dataOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(h[OffTableCrc..], Crc32C.Compute(table));
        WriteConfig(h, c);
        WriteProvenance(h.Slice(OffProvenance, ProvenanceBytes), weights.Provenance);
        BinaryPrimitives.WriteUInt32LittleEndian(h[OffHeaderCrc..], Crc32C.Compute(h[..OffHeaderCrc]));
        return file;
    }

    internal static void WriteConfig(Span<byte> h, ModelConfig c)
    {
        (int At, int Value)[] integers =
        [
            (OffWeightDType, (int)c.WeightType), (OffVocab, c.VocabSize), (OffDModel, c.DModel), (OffHeads, c.Heads),
            (OffKvHeads, c.KvHeads), (OffHeadDim, c.HeadDim), (OffFfn, c.FfnDim), (OffPrelude, c.PreludeLayers),
            (OffCore, c.CoreLayers), (OffCoda, c.CodaLayers), (OffMaxSeq, c.MaxSeqLen), (OffMaxThought, c.MaxThoughtSteps),
            (OffTokenSteps, c.TokenSteps), (OffTokenizer, ByteTokenizer.Kind), (OffMinThought, c.MinThoughtSteps),
            (OffRequestView, c.RequestView),   // 1.1; zero in a model that 1.0 holds, so its bytes are 1.0's reserved zeros
        ];
        foreach (var (at, value) in integers) BinaryPrimitives.WriteUInt32LittleEndian(h[at..], (uint)value);
        (int At, float Value)[] reals =
        [
            (OffRmsEps, c.RmsEps), (OffRopeTheta, c.RopeTheta), (OffHaltThreshold, c.HaltThreshold), (OffConvergence, c.ConvergenceEpsilon),
            (OffRelativeConvergence, c.RelativeConvergence),   // 1.1, as above
        ];
        foreach (var (at, value) in reals) BinaryPrimitives.WriteSingleLittleEndian(h[at..], value);
    }

    private static void WriteProvenance(Span<byte> field, string provenance)
    {
        if (provenance.Contains('\0')) throw new ArgumentException("provenance can't contain NUL");
        if (Encoding.UTF8.GetByteCount(provenance) > ProvenanceBytes - 1)
            throw new ArgumentException($"provenance is longer than {ProvenanceBytes - 1} UTF-8 bytes");
        Encoding.UTF8.GetBytes(provenance, field);
    }
}
