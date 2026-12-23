using Doryn.Automation.Planning;

namespace Doryn.PostHorizon.W2A_Route1;

/// <summary>
/// A decoder with no model: the first attempt and the retry come from functions of the request (and, for the retry, of
/// the first attempt and the hint). It counts its calls. The route's tests use it for every refusal path, and the turn
/// buffer's readout uses it so no model runs. Like a model, it keeps the decoder contract only when its functions read
/// nothing but what <see cref="CachedDecoder.FirstKey"/> holds.
/// </summary>
public sealed class ScriptedDecoder(int view, Func<string, string> first, Func<string, string, string, string?>? retry = null, string name = "script")
    : IPlanDecoder
{
    public int View => view;

    public string Model => "scripted:" + name;

    public int Firsts { get; private set; }

    public int Retries { get; private set; }

    /// <summary>The hints the retries were given, in order.</summary>
    public List<string> Hints { get; } = [];

    public Decode First(string request)
    {
        Firsts++;
        return new Decode(first(request), RequestView.Of(request, view), null);
    }

    public Decode? Retry(string request, Decode firstAttempt, string hint)
    {
        Retries++;
        Hints.Add(hint);
        return retry?.Invoke(request, firstAttempt.Text, hint) is { } text ? new Decode(text, RequestView.Of(request, view), null) : null;
    }
}
