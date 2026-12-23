namespace Doryn.PostHorizon.W1A_Hygiene;

/// <summary>
/// The harness's negative control, leaking on purpose: a request that starts with '!' switches on a "shout" mode that
/// nothing switches off, so every later answer comes back in capitals. <see cref="StaleStateHarness"/> must catch it,
/// or a clean report from the harness proves nothing.
/// </summary>
public sealed class LeakingNormalizer
{
    private bool _shout;

    public string Normalize(string request)
    {
        if (request.StartsWith('!')) _shout = true;
        string text = request.TrimStart('!').Trim();
        return _shout ? text.ToUpperInvariant() : text;
    }
}

/// <summary>The positive control: the same mode, cleared on the way out of every call, so nothing reaches the next
/// request. The harness must find it clean.</summary>
public sealed class ResettingNormalizer
{
    private bool _shout;

    public string Normalize(string request)
    {
        try
        {
            if (request.StartsWith('!')) _shout = true;
            string text = request.TrimStart('!').Trim();
            return _shout ? text.ToUpperInvariant() : text;
        }
        finally { _shout = false; }
    }
}
