namespace Doryn.Tests;

/// <summary>
/// Pinned output hashes. Each is the FNV-1a 64 of a fixed computation's output bits. They hold on every machine and with
/// hardware intrinsics disabled; a change here must come with a deliberate, documented change to the arithmetic.
/// </summary>
public static class Golden
{
    public const string KernelProbe = "8f54f50c0c556ffb";
}
