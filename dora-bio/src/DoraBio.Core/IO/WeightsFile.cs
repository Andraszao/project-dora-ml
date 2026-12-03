using System.Security.Cryptography;
using System.Buffers.Binary;
using System.Text;
using DoraBio.Core.Nn;

namespace DoraBio.Core.IO;

/// <summary>Information stored alongside the parameters.</summary>
/// <param name="Config">Architecture the parameters belong to.</param>
/// <param name="ModelVersion">Format/model generation that wrote the file, e.g. "2.0.0-bio".</param>
/// <param name="Provenance">
/// Free text saying what the weights were trained on and how well they scored. Shown in the UI and by
/// <c>dora-bio info</c>, so users can tell synthetic-data weights from weights trained on their own data.
/// </param>
/// <param name="SavedUtc">When the file was written.</param>
public sealed record ModelInfo(NetConfig Config, string ModelVersion, string Provenance, DateTime SavedUtc);

/// <summary>
/// Compact binary model file (about 4 bytes per parameter, roughly 106 KB for the default network).
///
/// Layout, little-endian:
///   "DORABIO\0"                         8-byte magic
///   u16      format version (2; 3 for a noise-conditioned network; 4 for a 3-frame network; 5 for a skip-centre network;
///            6 for a network without the residual or the top skip; 7 for a NAF U-Net; 8 for a z-context network;
///            format 1 is still read)
///   string   model version, e.g. "2.0.0-bio"   (BinaryWriter length-prefixed UTF-8)
///   string   provenance: free text saying what the weights were trained on
///   i64      saved time, UTC ticks
///   u8       architecture: 0 = dilated, 1 = U-Net                    (format 2 only)
///   dilated: i32 features, i32 layer count, i32[layer count] dilations
///   U-Net:   i32 features, i32 depth
///   format 3 only: u8 conditioning (1 = noise level, FiLM), u16 generator hidden units (16)
///   format 4 only: u8 input frames (3; brick 39's spatiotemporal blind spot)
///   format 5 only: u8 input frames (2), u8 residual base (1 = the neighbours' mean; brick 40's skip-centre Noise2Noise)
///   format 6 only: u8 residual base (0 = the frame itself, 2 = none), u8 top skip (0 = removed, 1 = kept); at least one
///            of the two differs from the default (brick 46, N2V2's changes)
///   format 7 only: u8 residual base (0 or 2), u8 top skip (0 or 1), u8 blocks (1 = NAF; brick 49)
///   format 8 only: u8 input frames (3), u8 context axis (2 = Z; brick 55's 2.5D: slices z − 1, z, z + 1)
///   i32      parameter count, f32[parameter count] parameters
///   u32      CRC-32 of every preceding byte
/// Format 1 is format 2 without the architecture byte, so it always describes a dilated network (the bundled model,
/// and every file written before P4). Plain networks keep writing format 2, so their files are unchanged by Q13 and by
/// brick 39 (single-frame networks never write format 4), and 3-frame networks keep writing format 4 after brick 40: format 5
/// is written only when the residual base isn't the centre frame, so an older reader refuses such a file rather than
/// loading it as a centre-frame network that would subtract its output from the wrong plane. Format 6 follows the same
/// rule (brick 46): it is written only for a network without the residual or without the U-Net's top skip, so every
/// earlier file, and every network written without those options, is byte for byte what it was, and an older reader
/// refuses a format-6 file rather than subtracting a predicted signal from the input. Format 8 (brick 55) is format 4's
/// fields plus the context axis, written only for a z-context network: an older reader refuses it rather than stepping a
/// volume's slices as if they were frames, and a T network keeps format 4 or 5 byte for byte (a format-8 file whose axis
/// byte says T or none is refused). Formats 4 and 5 are T networks by definition; every other format is single-plane.
/// </summary>
public static class WeightsFile
{
    /// <summary>Model version written into new files. Readers accept any "2.x" version.</summary>
    public const string ModelVersion = "2.0.0-bio";
    private const ushort FormatVersion = 2, ConditionedFormat = 3, MultiFrameFormat = 4, ResidualBaseFormat = 5, N2v2Format = 6, NafFormat = 7,
        ContextFormat = 8;
    private static ReadOnlySpan<byte> Magic => "DORABIO\0"u8;

    /// <summary>Serializes the network to a stream (timestamped now).</summary>
    /// <param name="stream">Destination; written at its current position and left open.</param>
    /// <param name="net">The network whose architecture and parameters are stored.</param>
    /// <param name="provenance">What the weights were trained on (see <see cref="ModelInfo.Provenance"/>).</param>
    public static void Save(Stream stream, DenoisingNet net, string provenance)
    {
        byte[] bytes = Serialize(net, provenance, DateTime.UtcNow);
        stream.Write(bytes);
    }

    /// <summary>Saves to a file atomically, creating the directory if needed.</summary>
    /// <param name="path">Destination file; replaced only once the new file is fully written.</param>
    /// <param name="net">The network whose architecture and parameters are stored.</param>
    /// <param name="provenance">What the weights were trained on (see <see cref="ModelInfo.Provenance"/>).</param>
    public static void Save(string path, DenoisingNet net, string provenance)
    {
        // Write to a temp file and then rename, so a crash never leaves a half-written model behind.
        string fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        string temp = fullPath + ".tmp";
        File.WriteAllBytes(temp, Serialize(net, provenance, DateTime.UtcNow));
        File.Move(temp, fullPath, overwrite: true);
    }

    /// <summary>Reads and validates a weights file from disk.</summary>
    public static (DenoisingNet Net, ModelInfo Info) Load(string path) => Load(File.ReadAllBytes(path));

    /// <summary>
    /// Parses and validates an in-memory weights file: magic, CRC, version, architecture, and that the parameter
    /// count matches the architecture. Returns a ready-to-use network.
    /// </summary>
    /// <exception cref="InvalidDataException">Not a v2 weights file, corrupted, or internally inconsistent.</exception>
    public static (DenoisingNet Net, ModelInfo Info) Load(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < Magic.Length + 6 || !bytes[..Magic.Length].SequenceEqual(Magic))
            throw new InvalidDataException("Not a DoraBio weights file (bad magic). v1 .dat JSON weights cannot be loaded.");

        uint stored = BinaryPrimitives.ReadUInt32LittleEndian(bytes[^4..]);
        if (Crc32.Compute(bytes[..^4]) != stored)
            throw new InvalidDataException("Weights file is corrupted (CRC mismatch).");

        using var reader = new BinaryReader(new MemoryStream(bytes[..^4].ToArray()), Encoding.UTF8);
        reader.ReadBytes(Magic.Length);

        ushort format = reader.ReadUInt16();
        if (format is not (1 or FormatVersion or ConditionedFormat or MultiFrameFormat or ResidualBaseFormat or N2v2Format or NafFormat or ContextFormat)) throw new InvalidDataException($"Unsupported weights format version {format}.");

        string modelVersion = reader.ReadString();
        if (!modelVersion.StartsWith("2.", StringComparison.Ordinal))
            throw new InvalidDataException($"Weights are model version {modelVersion}; this build reads 2.x.");

        string provenance = reader.ReadString();
        var saved = new DateTime(reader.ReadInt64(), DateTimeKind.Utc);

        var architecture = format == 1 ? NetArchitecture.Dilated : (NetArchitecture)reader.ReadByte();
        NetConfig config;
        int features = reader.ReadInt32();
        if (architecture == NetArchitecture.UNet)
            config = NetConfig.UNet(features, reader.ReadInt32());
        else if (architecture == NetArchitecture.Dilated)
        {
            int layers = reader.ReadInt32();
            if (layers is < 2 or > 64) throw new InvalidDataException($"Implausible layer count {layers}.");
            var dilations = new int[layers];
            for (int i = 0; i < layers; i++) dilations[i] = reader.ReadInt32();
            config = new NetConfig(features, dilations);
        }
        else throw new InvalidDataException($"Unknown architecture {(int)architecture}.");
        if (format == ConditionedFormat)
        {
            var conditioning = (NetConditioning)reader.ReadByte();
            if (conditioning != NetConditioning.NoiseLevel) throw new InvalidDataException($"Unknown conditioning {(int)conditioning}.");
            int hidden = reader.ReadUInt16();
            if (hidden != DenoisingNet.FilmHidden)
                throw new InvalidDataException($"Conditioning network has {hidden} hidden units; this build supports {DenoisingNet.FilmHidden}.");
            config = config with { Conditioning = conditioning };
        }
        if (format == MultiFrameFormat)
        {
            int frames = reader.ReadByte();
            if (frames < 3) throw new InvalidDataException($"A multi-frame weights file says {frames} input frames.");
            config = config with { InputFrames = frames };
        }
        if (format == ResidualBaseFormat)
        {
            int frames = reader.ReadByte();
            var residualBase = (NetResidualBase)reader.ReadByte();
            if (residualBase != NetResidualBase.NeighbourMean)
                throw new InvalidDataException($"A format-5 weights file must name a residual base other than the centre frame; it says {(int)residualBase}.");
            config = config with { InputFrames = frames, ResidualBase = residualBase };
        }
        if (format == N2v2Format)
        {
            var residualBase = (NetResidualBase)reader.ReadByte();
            int topSkip = reader.ReadByte();
            if (residualBase is not (NetResidualBase.CentreFrame or NetResidualBase.None))
                throw new InvalidDataException($"A format-6 weights file names residual base {(int)residualBase}; it must be 0 (the frame) or 2 (none).");
            if (topSkip is not (0 or 1)) throw new InvalidDataException($"A format-6 weights file says top skip {topSkip}; it must be 0 or 1.");
            if (residualBase == NetResidualBase.CentreFrame && topSkip == 1)
                throw new InvalidDataException("A format-6 weights file must remove the residual or the top skip; this one removes neither.");
            config = config with { ResidualBase = residualBase, TopSkip = topSkip == 1 };
        }
        if (format == NafFormat)
        {
            var residualBase = (NetResidualBase)reader.ReadByte();
            int topSkip = reader.ReadByte();
            var blocks = (NetBlocks)reader.ReadByte();
            if (residualBase is not (NetResidualBase.CentreFrame or NetResidualBase.None))
                throw new InvalidDataException($"A format-7 weights file names residual base {(int)residualBase}; it must be 0 (the frame) or 2 (none).");
            if (topSkip is not (0 or 1)) throw new InvalidDataException($"A format-7 weights file says top skip {topSkip}; it must be 0 or 1.");
            if (blocks != NetBlocks.Naf) throw new InvalidDataException($"A format-7 weights file must hold a NAF U-Net (blocks 1); it says {(int)blocks}.");
            if (architecture != NetArchitecture.UNet) throw new InvalidDataException("A format-7 weights file must hold a U-Net.");
            config = config with { ResidualBase = residualBase, TopSkip = topSkip == 1, Blocks = blocks };
        }
        if (format == ContextFormat)
        {
            int frames = reader.ReadByte();
            var axis = (NetContextAxis)reader.ReadByte();
            if (frames != 3) throw new InvalidDataException($"A format-8 weights file says {frames} input planes; a z-context network takes 3.");
            if (axis != NetContextAxis.Z)
                throw new InvalidDataException(axis is NetContextAxis.T or NetContextAxis.None
                    ? $"A format-8 weights file must name the Z axis; it says {axis} ({(int)axis}), which is written as format 4 or 5 (or 2), never 8."
                    : $"A format-8 weights file names unknown context axis {(int)axis}.");
            config = NetConfig.ZContext(config);
        }
        try { config.Validate(); }
        catch (ArgumentException e) { throw new InvalidDataException($"Invalid architecture in weights file: {e.Message}"); }

        int count = reader.ReadInt32();
        int expected = DenoisingNet.CountParameters(config);
        if (count != expected)
            throw new InvalidDataException($"Weights hold {count} parameters but the stored architecture needs {expected}.");

        var parameters = new float[count];
        for (int i = 0; i < count; i++) parameters[i] = reader.ReadSingle();
        if (reader.BaseStream.Position != reader.BaseStream.Length)
            throw new InvalidDataException("Unexpected trailing data in weights file.");

        return (DenoisingNet.FromParameters(config, parameters), new ModelInfo(config, modelVersion, provenance, saved));
    }

    /// <summary>
    /// A network's content hash (brick 41): SHA-256 over its architecture and parameters as a weights file stores them,
    /// with the provenance and save time left out, so two files of the same model hash alike however and whenever they
    /// were saved. "sha256:" and 64 hex digits; <c>dora-bio info</c> prints it, and gate 8 compares the app's with the CLI's.
    /// </summary>
    public static string ContentHash(DenoisingNet net) =>
        "sha256:" + Convert.ToHexString(SHA256.HashData(Serialize(net, "", DateTime.UnixEpoch))).ToLowerInvariant();

    /// <summary>Format 6 (brick 46): a network without the residual or without the top skip.</summary>
    private static bool UsesN2v2Format(NetConfig config) => config.PredictsSignal || !config.TopSkip;

    /// <summary>Builds the complete file contents, CRC included. Internal so tests can pin the timestamp.</summary>
    internal static byte[] Serialize(DenoisingNet net, string provenance, DateTime savedUtc)
    {
        using var memory = new MemoryStream();
        using (var writer = new BinaryWriter(memory, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Magic);
            writer.Write(net.Config.AlongZ ? ContextFormat
                : net.Config.IsConditioned ? ConditionedFormat
                : net.Config.SkipsCentre ? ResidualBaseFormat
                : net.Config.IsNaf ? NafFormat
                : UsesN2v2Format(net.Config) ? N2v2Format
                : net.Config.InputFrames > 1 ? MultiFrameFormat : FormatVersion);
            writer.Write(ModelVersion);
            writer.Write(provenance ?? "");
            writer.Write(savedUtc.ToUniversalTime().Ticks);
            writer.Write((byte)net.Config.Architecture);
            writer.Write(net.Config.Features);
            if (net.Config.Architecture == NetArchitecture.UNet) writer.Write(net.Config.Depth);
            else
            {
                writer.Write(net.Config.LayerCount);
                foreach (int d in net.Config.Dilations) writer.Write(d);
            }
            if (net.Config.IsConditioned)
            {
                writer.Write((byte)net.Config.Conditioning);
                writer.Write((ushort)DenoisingNet.FilmHidden);
            }
            if (net.Config.InputFrames > 1) writer.Write((byte)net.Config.InputFrames);
            if (net.Config.AlongZ) writer.Write((byte)NetContextAxis.Z);
            if (net.Config.SkipsCentre) writer.Write((byte)net.Config.ResidualBase);
            if (net.Config.IsNaf)
            {
                writer.Write((byte)net.Config.ResidualBase);
                writer.Write((byte)(net.Config.TopSkip ? 1 : 0));
                writer.Write((byte)net.Config.Blocks);
            }
            else if (UsesN2v2Format(net.Config))
            {
                writer.Write((byte)net.Config.ResidualBase);
                writer.Write((byte)(net.Config.TopSkip ? 1 : 0));
            }
            writer.Write(net.ParameterCount);
            foreach (float p in net.Parameters) writer.Write(p);
        }
        uint crc = Crc32.Compute(memory.GetBuffer().AsSpan(0, (int)memory.Length));
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(crcBytes, crc);
        memory.Write(crcBytes);
        return memory.ToArray();
    }
}
