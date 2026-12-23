namespace Doryn.PostHorizon.W1C_TeachCache;

/// <summary>
/// EXPERIMENTAL (ph/README.md: outside PATHWAY.md, never examined, no accuracy claim). The two checks a stored answer
/// passes before a <see cref="VersionedS3Fifo{TValue}"/> or a <see cref="NearIndex{TValue}"/> gives it out: the version
/// check (an answer put at another version answers nothing) and the exact check (an answer is given only for the
/// canonical text it was stored with). The cache and the index take their checks as a type argument constrained to a
/// struct, and the checks are static, so the JIT compiles each instantiation with its checks inlined and nothing is
/// allocated on a lookup.
/// <para>
/// <b>The fence (2026-12-23, run 2).</b> The library holds exactly one implementation, <see cref="SafeChecks"/>, and it
/// performs both checks. Run 1's negative controls (a cache without the version check, a cache or an index without
/// the exact check) are structs under ph/W1C_TeachCache/tests/, which the library can't see. The brick's FenceTests
/// read every ph/*/src/**/*.cs, the files the library is compiled from, and fail when the interface below is named on
/// any line but the four that declare it, implement it in <see cref="SafeChecks"/> and constrain the two generic
/// classes to it; so no brick's code can add a lax implementation, an alias of the interface or an interface derived
/// from it. The scan decodes Unicode escapes, drops formatting characters and splits lines where C# does, as the
/// compiler reads names.
/// </para>
/// </summary>
public interface IAnswerChecks
{
    /// <summary>Whether an answer put at <paramref name="entryVersion"/> may answer at <paramref name="version"/>.</summary>
    static abstract bool Current(ulong entryVersion, ulong version);

    /// <summary>Whether an answer stored with the canonical text <paramref name="stored"/> may answer a request for
    /// <paramref name="asked"/>.</summary>
    static abstract bool Exact(string? stored, string asked);
}

/// <summary>
/// The library's only checks, and the ones <see cref="VersionedS3Fifo{TValue}"/> and <see cref="NearIndex{TValue}"/>
/// always use: an answer is current only at the version it was put at, and exact only for the canonical text it was
/// stored with, ordinal and whole (<see cref="Id128Primitives.ExactVerify"/>; null never verifies).
/// </summary>
public readonly struct SafeChecks : IAnswerChecks
{
    public static bool Current(ulong entryVersion, ulong version) => entryVersion == version;

    public static bool Exact(string? stored, string asked) => Id128Primitives.ExactVerify(stored, asked);
}
