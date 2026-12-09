namespace Doryn.Tensors;

/// <summary>A row-major [Rows, Cols] view over writable floats. Rank 1 is [1, n].</summary>
public readonly ref struct TensorSpan
{
    public TensorSpan(Span<float> data, int rows, int cols)
    {
        if (rows < 0 || cols < 0 || (long)rows * cols != data.Length)
            throw new ArgumentException($"shape [{rows}, {cols}] does not match {data.Length} floats");
        Data = data;
        Rows = rows;
        Cols = cols;
    }

    public Span<float> Data { get; }
    public int Rows { get; }
    public int Cols { get; }

    public Span<float> Row(int r) => Data.Slice(r * Cols, Cols);

    public static TensorSpan Vector(Span<float> data) => new(data, 1, data.Length);

    public static implicit operator ReadOnlyTensorSpan(TensorSpan t) => new(t.Data, t.Rows, t.Cols);
}

/// <summary>A row-major [Rows, Cols] view over read-only floats.</summary>
public readonly ref struct ReadOnlyTensorSpan
{
    public ReadOnlyTensorSpan(ReadOnlySpan<float> data, int rows, int cols)
    {
        if (rows < 0 || cols < 0 || (long)rows * cols != data.Length)
            throw new ArgumentException($"shape [{rows}, {cols}] does not match {data.Length} floats");
        Data = data;
        Rows = rows;
        Cols = cols;
    }

    public ReadOnlySpan<float> Data { get; }
    public int Rows { get; }
    public int Cols { get; }

    public ReadOnlySpan<float> Row(int r) => Data.Slice(r * Cols, Cols);

    public static ReadOnlyTensorSpan Vector(ReadOnlySpan<float> data) => new(data, 1, data.Length);
}
