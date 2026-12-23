using Doryn.Training;

namespace Doryn.PostHorizon.W1A_Hygiene;

/// <summary>What the host does with a request: hand it on whole, or answer with <see cref="HostCapGuard.AskReply"/>.</summary>
public enum CapVerdict : byte { Proceed, Ask }

/// <summary>
/// EXPERIMENTAL (ph/README.md). A NEW host policy, not a property of the engine: the engine has no host cap
/// (REPO_MAP.md §4 and §6, item 6). <see cref="DataGenerator.MaxRequestBytes"/> only bounds the requests the generator
/// writes, so no model was ever trained on a longer one. The policy: a request longer than any the models were trained
/// on is asked about, not planned. It is never cut short and never an exception: the request goes on whole, or the
/// host answers with one fixed question. The checks allocate nothing.
/// </summary>
public static class HostCapGuard
{
    /// <summary>The engine's own constant (public), reused rather than copied: 200 UTF-8 bytes.</summary>
    public const int MaxRequestBytes = DataGenerator.MaxRequestBytes;

    /// <summary>The question the host answers an over-cap request with; at most the scorer's 120 characters.</summary>
    public const string AskText = "That request is longer than the 200 bytes I can read at once. Could you shorten it or split it up?";

    /// <summary><see cref="AskText"/> as the engine's reply (compact JSON).</summary>
    public const string AskReply = "{\"kind\":\"reply\",\"text\":\"" + AskText + "\"}";

    /// <summary>Proceed for a request of at most <see cref="MaxRequestBytes"/> UTF-8 bytes; Ask for a longer one and
    /// for none at all.</summary>
    public static CapVerdict Check(string? request) => request is not null && Within(request) ? CapVerdict.Proceed : CapVerdict.Ask;

    /// <summary>
    /// The host's answer: <paramref name="next"/>'s on the very same request (the same string, never a copy or a
    /// prefix) when it is within the cap, else <see cref="AskReply"/> without calling <paramref name="next"/>.
    /// </summary>
    public static string Answer(string? request, Func<string, string> next) =>
        Check(request) == CapVerdict.Proceed ? next(request!) : AskReply;

    /// <summary>Whether the request's UTF-8 encoding has at most <see cref="MaxRequestBytes"/> bytes.</summary>
    public static bool Within(string request)
    {
        // A UTF-16 unit takes one to three UTF-8 bytes (a surrogate pair four for its two units), so the length bounds
        // the count from both sides before anything is counted.
        if (request.Length > MaxRequestBytes) return false;
        if (request.Length * 3 <= MaxRequestBytes) return true;
        return Utf8Bytes(request, MaxRequestBytes) <= MaxRequestBytes;
    }

    /// <summary>
    /// The request's UTF-8 length, as <see cref="System.Text.Encoding.UTF8"/> counts it (a lone surrogate is written
    /// as U+FFFD, three bytes), counted over the characters without allocating. With <paramref name="stopAbove"/> the
    /// count stops as soon as it passes that many bytes, and returns what it has counted so far.
    /// </summary>
    public static int Utf8Bytes(ReadOnlySpan<char> text, int stopAbove = int.MaxValue)
    {
        int bytes = 0;
        for (int i = 0; i < text.Length && bytes <= stopAbove; i++)
        {
            char c = text[i];
            if (c < 0x80) bytes += 1;
            else if (c < 0x800) bytes += 2;
            else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { bytes += 4; i++; }
            else bytes += 3;
        }
        return bytes;
    }
}
