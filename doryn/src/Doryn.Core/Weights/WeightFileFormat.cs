using Doryn.Model;

namespace Doryn.Weights;

/// <summary>Why a .dwt file was refused. Every refusal names one of these.</summary>
public enum WeightFileError
{
    BigEndianHost,
    Truncated,
    BadMagic,
    UnsupportedVersion,
    HeaderChecksum,
    HeaderField,
    SizeMismatch,
    BadConfig,
    TableChecksum,
    TensorName,
    TensorDType,
    TensorShape,
    TensorOffset,
    TensorChecksum,
    NonZeroPadding,
}

/// <summary>A .dwt file that breaks a rule of SPEC.md §3.</summary>
public sealed class WeightFileException(WeightFileError error, string message)
    : IOException($"{error}: {message}")
{
    public WeightFileError Error { get; } = error;
}

/// <summary>The byte layout of .dwt formats 1.0 and 1.1 (SPEC.md §3). Offsets here are the spec's tables, one for one.</summary>
public static class WeightFileFormat
{
    public static ReadOnlySpan<byte> Magic => "DORYNWT\0"u8;
    public const ushort Major = 1;
    /// <summary>The newest minor this build reads. The writer writes the lowest minor that holds a model (<see cref="MinorFor"/>).</summary>
    public const ushort Minor = 1;
    public const int HeaderSize = 256;
    public const int EntrySize = 64;
    public const int NameBytes = 40;
    public const int ProvenanceBytes = 64;
    public const int Alignment = 64;
    public const uint FlagTrained = 1;

    // Header field offsets (SPEC.md §3.2).
    public const int OffMagic = 0, OffMajor = 8, OffMinor = 10, OffHeaderSize = 12, OffFileSize = 16, OffFlags = 24,
                     OffTensorCount = 28, OffTableOffset = 32, OffDataOffset = 40, OffTableCrc = 48, OffWeightDType = 52,
                     OffVocab = 56, OffDModel = 60, OffHeads = 64, OffKvHeads = 68, OffHeadDim = 72, OffFfn = 76,
                     OffPrelude = 80, OffCore = 84, OffCoda = 88, OffMaxSeq = 92, OffMaxThought = 96, OffTokenSteps = 100,
                     OffRmsEps = 104, OffRopeTheta = 108, OffHaltThreshold = 112, OffConvergence = 116, OffTokenizer = 120,
                     OffMinThought = 124, OffProvenance = 128, OffRequestView = 192, OffRelativeConvergence = 196,
                     OffReserved = 200, OffHeaderCrc = 252;

    // Tensor table entry offsets (SPEC.md §3.3).
    public const int EntName = 0, EntDType = 40, EntRank = 41, EntReserved = 42, EntRows = 44, EntCols = 48, EntCrc = 52, EntOffset = 56;

    /// <summary>
    /// The lowest minor that holds <paramref name="c"/>: 1.1 only when it uses a 1.1 field (a request view or τ_r), so a
    /// model that uses neither is written as 1.0, byte for byte as before 1.1, and older readers still read it.
    /// </summary>
    public static ushort MinorFor(ModelConfig c) =>
        c.RequestView == 0 && BitConverter.SingleToInt32Bits(c.RelativeConvergence) == 0 ? (ushort)0 : (ushort)1;

    public static long Align(long n) => (n + Alignment - 1) / Alignment * Alignment;

    public static long DataOffset(int tensorCount) => Align(HeaderSize + (long)EntrySize * tensorCount);

    /// <summary>Stored dtype of a canonical tensor in a file whose matrices are <paramref name="weights"/>.</summary>
    public static WeightDType DTypeOf(TensorSpec spec, WeightDType weights) => spec.IsWeightMatrix ? weights : WeightDType.F32;

    public static long PayloadBytes(TensorSpec spec, WeightDType dtype) =>
        dtype == WeightDType.F32 ? 4 * spec.Elements : Tensors.Q8_0.PayloadBytes(spec.Rows, spec.Cols);
}
