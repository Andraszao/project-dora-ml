namespace Doryn.PostHorizon.W1C_TeachCache;

/// <summary>
/// The negative controls' checks (run 2, 2026-12-23). Each skips exactly one of the two checks and keeps the other as
/// <see cref="SafeChecks"/> has it, so a control runs the library's own cache or index, compiled for this struct, with
/// one check gone: what run 1 did with constructor flags. They live here, under tests/, because the library must
/// hold no way to skip a check (FenceTests): a struct like these in any brick's src/ turns this brick red.
/// </summary>
internal readonly struct NoVersionCheck : IAnswerChecks
{
    public static bool Current(ulong entryVersion, ulong version) => true;

    public static bool Exact(string? stored, string asked) => SafeChecks.Exact(stored, asked);
}

/// <summary>The control without the exact check: a slot answers whatever text is asked on its key, and a near index
/// answers with its nearest entry.</summary>
internal readonly struct NoExactCheck : IAnswerChecks
{
    public static bool Current(ulong entryVersion, ulong version) => SafeChecks.Current(entryVersion, version);

    public static bool Exact(string? stored, string asked) => true;
}
