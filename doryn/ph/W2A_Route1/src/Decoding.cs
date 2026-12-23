using System.Globalization;
using System.Text;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.Model;
using Doryn.PostHorizon.W1C_TeachCache;
using Doryn.Training;

namespace Doryn.PostHorizon.W2A_Route1;

/// <summary>
/// One decoded attempt: its text, the request view it was decoded for, the generation behind it (null from a script),
/// and whether it came from the cache in front of the decoder (<see cref="CachedDecoder"/>).
/// </summary>
public sealed record Decode(string Text, RequestView View, GenerationResult? Generation, bool Cached = false);

/// <summary>
/// EXPERIMENTAL (ph/README.md: outside PATHWAY.md, never examined, no accuracy claim). The model's side of Route 1: a
/// first attempt, and one retry after a hint. Ported from the parked route1-wip planner (the owner's MIT code).
/// <para>
/// The contract the cache relies on: <see cref="First"/> is a function of the request's view alone, its text and its
/// registers' indices, types and integer flags (<see cref="CachedDecoder.FirstKey"/>); <see cref="Retry"/> is a function
/// of that, the first attempt's text and the hint. <see cref="Model"/> names everything else a decode depends on (the
/// weights and the decoding settings). The engine's generator meets it: it reads the view's text, and the schema mask
/// reads the registers' types and integer flags, nothing else of the request.
/// </para>
/// </summary>
public interface IPlanDecoder
{
    /// <summary>The request view the decoder's model reads (its weights' header).</summary>
    int View { get; }

    /// <summary>What decodes, as part of every cache key: the weights' SHA-256 and the decoding settings for a model.</summary>
    string Model { get; }

    Decode First(string request);

    /// <summary>The retry after <paramref name="hint"/>, or null when none can be decoded (the first attempt didn't
    /// complete, or the two turns don't fit the context).</summary>
    Decode? Retry(string request, Decode first, string hint);
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). Pilot A0 as the decoder, set as arm A0 decodes (PATHWAY §6) and as Tier 4's readings
/// were decoded: plan mode, exactly <see cref="TrainingPlan.DecodeIterations"/> thought iterations (one), greedy, the
/// generator's own output budget. The first attempt runs under B-16's schema mask with batched prefill; the retry runs
/// under the JSON mask, the only mask a retry takes (D-retry), after the hint. It never reads the held-out split and
/// never writes anything.
/// </summary>
public sealed class A0Decoder : IPlanDecoder
{
    private readonly Generator _generator;
    private readonly PlanSchema _schema;

    /// <param name="model">The weights, opened by the caller (never copied into the repository).</param>
    /// <param name="weightsSha256">The weights file's SHA-256, in lower-case hex: part of every cache key.</param>
    /// <param name="schema">The schema mask's schema (<see cref="PlanSchema.AdHoc"/> over the registry).</param>
    public A0Decoder(RecurrentModel model, string weightsSha256, PlanSchema schema)
    {
        if (weightsSha256.Length != 64 || !weightsSha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
            throw new ArgumentException("the weights' SHA-256 is 64 lower-case hexadecimal digits", nameof(weightsSha256));
        _generator = new Generator(model);
        _schema = schema;
        View = model.Config.RequestView;
        Model = "A0 plan greedy first=schema retry=json sha256=" + weightsSha256;
    }

    public int View { get; }

    public string Model { get; }

    /// <summary>The first attempt's request: what <see cref="PlanEvaluation.Request"/> builds for arm A0, stage 0, masked,
    /// with the schema mask (the tests compare the two).</summary>
    public static GenerationRequest FirstRequest(string request, PlanSchema? schema)
    {
        var (min, max) = TrainingPlan.DecodeIterations(Arm.A0, 0);
        return new GenerationRequest
        {
            Prompt = request, Mode = GenerationMode.Plan, MaskJson = true, Schema = schema, BatchedPrefill = true,
            MaxNewTokens = PlanEvaluation.MaxJsonTokens, MaxTraceBytes = DataGenerator.MaxTraceBytes,
            MaxThoughtSteps = max, MinThoughtSteps = min, Temperature = 0,
        };
    }

    /// <summary>The retry's request: the same, under the JSON mask, after <paramref name="turn"/>.</summary>
    public static GenerationRequest RetryRequest(string request, RetryTurn turn) => FirstRequest(request, null) with { Retry = turn };

    public Decode First(string request)
    {
        var result = _generator.Generate(FirstRequest(request, _schema));
        return new Decode(result.Text, result.View, result);
    }

    public Decode? Retry(string request, Decode first, string hint)
    {
        if (first.Generation is not { Stop: StopReason.JsonComplete } generation) return null;
        var turn = RetryTurn.After(generation, hint);
        if (!_generator.RetryFits(turn, GenerationMode.Plan)) return null;
        var result = _generator.Generate(RetryRequest(request, turn));
        return new Decode(result.Text, result.View, result);
    }
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). W1C's <see cref="VersionedS3Fifo{TValue}"/> in front of a decoder. A decode is cached
/// under a canonical text that holds everything it depends on (REPO_MAP §6, item 15; W1C's PR_NOTES): the decoder's
/// <see cref="IPlanDecoder.Model"/> (the weights' SHA-256 and the settings), the request view's version, its registers'
/// indices, types and integer flags, and its text; a retry's adds the first attempt's text and the hint. The cache's
/// version is the teach store's (<see cref="Advance"/>), so a teach or a forget invalidates every decode at once. A hit is
/// served only for exactly the same canonical text (the cache's own check), as the decode it holds, with the asking
/// request's view: nothing is edited.
/// </summary>
public sealed class CachedDecoder : IPlanDecoder
{
    public const string KeyFormat = "doryn-ph-w2a-decode/1";

    /// <summary>A cached attempt; a retry that couldn't be decoded is cached as null.</summary>
    public sealed record Entry(Decode? Decode);

    private readonly IPlanDecoder _inner;
    private readonly ulong _seed;

    public CachedDecoder(IPlanDecoder inner, ulong keySeed, int budgetBytes = VersionedS3Fifo<Entry>.DefaultBudgetBytes)
    {
        _inner = inner;
        _seed = keySeed;
        Cache = new VersionedS3Fifo<Entry>(budgetBytes);
    }

    public int View => _inner.View;

    public string Model => _inner.Model;

    /// <summary>The cache, for its counters (hits, misses, stale and collision refusals).</summary>
    public VersionedS3Fifo<Entry> Cache { get; }

    /// <summary>The version decodes are cached and served at: the teach store's.</summary>
    public ulong Version => Cache.Version;

    public void Advance(ulong version) => Cache.Advance(version);

    /// <summary>The canonical text of a first attempt: everything <see cref="IPlanDecoder.First"/> depends on, the view's
    /// text last (so the text before it can't be ambiguous).</summary>
    public static string FirstKey(string model, RequestView view)
    {
        var sb = new StringBuilder(KeyFormat).Append("\nfirst\nmodel=").Append(model.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(model)
            .Append("\nview=").Append(view.Version.ToString(CultureInfo.InvariantCulture)).Append("\nregisters=");
        foreach (var r in view.Registers)
            sb.Append(r.Index.ToString(CultureInfo.InvariantCulture)).Append(':').Append(r.Type.ToString()).Append(':')
              .Append(JsonValues.IsInteger(r.Value) ? '1' : '0').Append(';');
        return sb.Append("\ntext=").Append(view.Text).ToString();
    }

    /// <summary>The canonical text of a retry: the hint and the first attempt's text (each with its length), then the
    /// first attempt's own key.</summary>
    public static string RetryKey(string model, RequestView view, string firstText, string hint) =>
        KeyFormat + "\nretry\nhint=" + hint.Length.ToString(CultureInfo.InvariantCulture) + ":" + hint
        + "\nfirst=" + firstText.Length.ToString(CultureInfo.InvariantCulture) + ":" + firstText + "\n" + FirstKey(model, view);

    public Decode First(string request)
    {
        var view = RequestView.Of(request, View);
        string canonical = FirstKey(Model, view);
        var key = Hash128.Of(canonical, _seed);
        if (Cache.TryGet(key, canonical, out var hit)) return hit.Decode! with { View = view, Cached = true };
        var made = Checked(_inner.First(request), request);
        Cache.Put(key, canonical, new Entry(made));
        return made;
    }

    public Decode? Retry(string request, Decode first, string hint)
    {
        var view = RequestView.Of(request, View);
        string canonical = RetryKey(Model, view, first.Text, hint);
        var key = Hash128.Of(canonical, _seed);
        if (Cache.TryGet(key, canonical, out var hit)) return hit.Decode is null ? null : hit.Decode with { View = view, Cached = true };
        var made = _inner.Retry(request, first, hint);
        if (made is not null) Checked(made, request);
        Cache.Put(key, canonical, new Entry(made));
        return made;
    }

    /// <summary>A decode of another request, or in another view, is a bug in the decoder: refused, never cached.</summary>
    private Decode Checked(Decode made, string request)
    {
        if (!string.Equals(made.View.Request, request, StringComparison.Ordinal) || made.View.Version != View)
            throw new InvalidOperationException("the decoder answered for another request or view");
        return made;
    }
}
