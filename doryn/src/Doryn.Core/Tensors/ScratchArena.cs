using System.Buffers;

namespace Doryn.Tensors;

/// <summary>A region of a <see cref="ScratchArena"/>: an offset and a length in floats. Resolve it with the arena's indexer.</summary>
/// <remarks>A handle instead of a <see cref="Span{T}"/> because spans can't be stored in fields (the KV cache keeps slices
/// across positions). A slice is only meaningful for the arena that issued it, and only until that arena is reset.</remarks>
public readonly record struct ArenaSlice(int Offset, int Length)
{
    public bool IsEmpty => Length == 0;
}

/// <summary>
/// Per-request scratch memory: one <see cref="ArrayPool{T}"/> rental, handed out by a bump pointer, zeroed on reset and
/// on dispose. Every activation and the KV cache of a request live here, so nothing a request computes survives it.
/// </summary>
/// <remarks>
/// Allocation never touches the GC heap: <see cref="Allocate"/> moves an integer. Offsets are aligned to 16 floats
/// (64 bytes) relative to the start of the rented array. In poison mode fresh slices are filled with NaN, so a kernel
/// that reads scratch before writing it turns its output NaN and fails the gates.
/// </remarks>
public sealed class ScratchArena : IDisposable
{
    public const int AlignFloats = 16;

    private readonly ArrayPool<float> _pool;
    private float[]? _buffer;
    private int _used;
    private int _highWater;

    public ScratchArena(int capacityFloats, bool poison = false, ArrayPool<float>? pool = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacityFloats);
        _pool = pool ?? ArrayPool<float>.Shared;
        Capacity = Align(capacityFloats);   // so the last slice's alignment padding always fits
        Poison = poison;
        _buffer = _pool.Rent(Math.Max(Capacity, 1));
        // A pooled array may hold another renter's data. Clear it before anything can read it.
        Array.Clear(_buffer, 0, Math.Max(Capacity, 1));
    }

    /// <summary>Floats this arena can hand out: the requested capacity rounded up to the alignment.</summary>
    public int Capacity { get; }

    /// <summary>When true, fresh slices are filled with NaN instead of zero.</summary>
    public bool Poison { get; }

    /// <summary>Floats handed out since the last reset (alignment padding included).</summary>
    public int Used => _used;

    /// <summary>The largest <see cref="Used"/> seen since construction.</summary>
    public int HighWater => _highWater;

    public bool IsDisposed => _buffer is null;

    /// <summary>Rounds a float count up to the arena's alignment.</summary>
    public static int Align(int floats) => (floats + AlignFloats - 1) / AlignFloats * AlignFloats;

    /// <summary>Hands out <paramref name="length"/> floats: zeroed, or NaN in poison mode.</summary>
    /// <exception cref="InvalidOperationException">The arena is full: the caller's capacity plan is wrong.</exception>
    public ArenaSlice Allocate(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        var buffer = Buffer;
        int start = _used;
        int end = start + Align(length);
        if (end > Capacity)
            throw new InvalidOperationException($"scratch arena exhausted: {end} floats needed, capacity {Capacity}");
        _used = end;
        if (end > _highWater) _highWater = end;
        if (Poison) buffer.AsSpan(start, length).Fill(float.NaN);
        return new ArenaSlice(start, length);
    }

    /// <summary>The memory behind <paramref name="slice"/>.</summary>
    public Span<float> this[ArenaSlice slice] => Buffer.AsSpan(slice.Offset, slice.Length);

    /// <summary>Zeroes everything handed out and starts again from offset 0. Earlier slices become invalid.</summary>
    public void Reset()
    {
        Array.Clear(Buffer, 0, _highWater);
        _used = 0;
    }

    /// <summary>True when every float this arena ever handed out is zero (what <see cref="Reset"/> promises).</summary>
    public bool IsClean()
    {
        var span = Buffer.AsSpan(0, _highWater);
        foreach (float v in span)
            if (BitConverter.SingleToInt32Bits(v) != 0) return false;
        return true;
    }

    /// <summary>Zeroes the memory and returns it to the pool.</summary>
    public void Dispose()
    {
        if (_buffer is null) return;
        Array.Clear(_buffer, 0, _highWater);
        _pool.Return(_buffer, clearArray: true);
        _buffer = null;
        _used = 0;
    }

    private float[] Buffer => _buffer ?? throw new ObjectDisposedException(nameof(ScratchArena));
}
