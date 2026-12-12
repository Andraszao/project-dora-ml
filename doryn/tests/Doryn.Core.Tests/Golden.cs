namespace Doryn.Tests;

/// <summary>
/// Pinned output hashes. Each is the FNV-1a 64 of a fixed computation's output bits. They hold on every machine and with
/// hardware intrinsics disabled; a change here must come with a deliberate, documented change to the arithmetic.
/// </summary>
public static class Golden
{
    public const string KernelProbe = "8f54f50c0c556ffb";
    public const string TinyChat = "9322fd08fd0c2058";
    public const string TinyPlan = "3619035376181950";
    public const string TinySampled = "720cdeaa67262aaf";
    public const string TinyDwt = "3b3757bb84b6a238";
    public const string Adam = "687bda448c50d5ef";
}
