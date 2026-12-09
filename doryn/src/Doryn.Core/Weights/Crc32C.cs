using System.Buffers.Binary;
using System.Numerics;

namespace Doryn.Weights;

/// <summary>
/// CRC-32C (Castagnoli: reflected polynomial 0x82F63B78, init and final xor 0xFFFFFFFF) on top of
/// <see cref="BitOperations.Crc32C(uint, ulong)"/>, which uses the CPU's instruction where there is one.
/// Check value: "123456789" → 0xE3069283.
/// </summary>
public static class Crc32C
{
    public static uint Compute(ReadOnlySpan<byte> data) => ~Append(0xFFFFFFFFu, data);

    /// <summary>Folds <paramref name="data"/> into a running (pre-inversion) CRC state.</summary>
    public static uint Append(uint state, ReadOnlySpan<byte> data)
    {
        int i = 0;
        for (; i <= data.Length - 8; i += 8)
            state = BitOperations.Crc32C(state, BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(i, 8)));
        for (; i < data.Length; i++)
            state = BitOperations.Crc32C(state, data[i]);
        return state;
    }
}
