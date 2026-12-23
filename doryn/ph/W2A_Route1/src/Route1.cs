using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;
using Doryn.PostHorizon.W0_Seam;
using Doryn.PostHorizon.W1A_Hygiene;
using Doryn.PostHorizon.W1C_TeachCache;
using Doryn.Training;

namespace Doryn.PostHorizon.W2A_Route1;

/// <summary>One answer Route 1 examined: its text (as given, never edited), whether it was a retry, whether it came from
/// the cache, the decode behind it (null for the table's), and who refused it (empty: accepted).</summary>
public sealed record Attempt(string Text, bool IsRetry, bool Cached, Decode? Decode, IReadOnlyList<string> RefusedBy);

/// <summary>
/// What Route 1 answered one request with. <see cref="Text"/> is the answer the engine gives, compact JSON: the plan it
/// acts on (exactly as the table or the decoder wrote it), a reply it accepted, or its own question
/// (<see cref="Route1.AskReply"/>, <see cref="HostCapGuard.AskReply"/>). <see cref="Plan"/> is set only when it acts.
/// </summary>
public sealed record RouteAnswer
{
    public required string Outcome { get; init; }
    public required string Stage { get; init; }
    public required string Text { get; init; }

    /// <summary>The request's view (null only over the host cap, where nothing reads the request).</summary>
    public RequestView? View { get; init; }

    /// <summary>The plan the engine acts on, when <see cref="Outcome"/> is <see cref="Route1.Acted"/>; otherwise null.</summary>
    public ActionsPlan? Plan { get; init; }

    /// <summary>Whether a retry was decoded.</summary>
    public bool Retried { get; init; }

    /// <summary>Who refused the first answer examined (empty when it was accepted).</summary>
    public IReadOnlyList<string> RefusedBy { get; init; } = [];

    /// <summary>Who refused the retry, when one was decoded and refused; otherwise null.</summary>
    public IReadOnlyList<string>? RetryRefusedBy { get; init; }

    /// <summary>Rule 3's words: the leading cue words no matched cue explains (definition 0).</summary>
    public IReadOnlyList<string> Unexplained { get; init; } = [];

    /// <summary>Every answer examined, in order: the table's, or the decoder's first attempt and its retry.</summary>
    public IReadOnlyList<Attempt> Attempts { get; init; } = [];

    /// <summary>The cache's version when the request was answered: the teach store's.</summary>
    public ulong CacheVersion { get; init; }

    /// <summary>UTF-8 bytes of the attempts a decoder (not the cache) produced: the model's work, one step a byte.</summary>
    public int DecodedBytes { get; init; }
}

/// <summary>
/// EXPERIMENTAL (outside PATHWAY.md: not pre-registered, never examined, no accuracy claim; ph/README.md). Route 1, one
/// request at a time, stateless but for the teach store and the decode cache, which are versioned:
/// <list type="number">
/// <item>Over 200 UTF-8 bytes, W1A's <see cref="HostCapGuard"/> asks; the request is never cut.</item>
/// <item>The teach overlay's roles (W1C's <see cref="TeachOverlayStore"/>, by its version) are the lexicon's plus every
/// taught phrase; the guards, the cue reader and the cue table are built on them (<see cref="RouteState"/>).</item>
/// <item>W0's <see cref="CueTable"/> answers when training gave the request's key exactly one output.</item>
/// <item>Otherwise the decoder, behind W1C's cache (<see cref="CachedDecoder"/>, keyed as W1C's PR_NOTES say, at the
/// store's version): a first attempt, and at most one retry after the refusal's hint.</item>
/// </list>
/// Every answer is examined before anything may run: a plan must parse, pass the chain's static checks (graph, scopes:
/// scope-free actions only, registers), Rule 3 (definition 0: <see cref="CueTable.Unexplained"/>, on plans only; a reply
/// is never refused by it) and guards G1 to G3; a reply must not be one G4 calls ungrounded. A refused answer becomes the
/// engine's question. Nothing here runs a plan or edits one: the host runs <see cref="RouteAnswer.Plan"/> when the
/// outcome is <see cref="Acted"/>, and only then.
/// </summary>
public sealed class Route1
{
    /// <summary>The engine's own question, when it can't accept an answer.</summary>
    public const string AskText = "I'm not sure what to do with that. Can you say it another way?";

    public static readonly string AskReply = JsonValues.ToCompact(new JsonObject { ["kind"] = "reply", ["text"] = AskText });

    /// <summary>Outcomes: the engine acts on a plan, asks a question, or declines (an O family's refusal).</summary>
    public const string Acted = "acted", Asked = "asked", Declined = "declined";

    /// <summary>Stages: the host cap, the cue table, the cache in front of the decoder, the decoder.</summary>
    public const string Cap = "cap", Lookup = "lookup", Cache = "cache", Model = "model";

    /// <summary>Refusals that aren't a guard or a hint category.</summary>
    public const string HostCap = "host_cap", Rule3 = "rule3", Unsure = "unsure", Workflow = "workflow";

    private readonly RouteSources _sources;
    private readonly TeachOverlayStore? _store;
    private readonly IPlanDecoder? _decoder;
    private readonly CachedDecoder? _cache;
    private RouteState _state;

    /// <param name="sources">What the route reads (<see cref="RouteSources.Of"/>).</param>
    /// <param name="decoder">The decoder (pilot A0, or a script); null: the table alone, which asks when unsure.</param>
    /// <param name="store">The teach overlay; null: the lexicon alone, at version 0.</param>
    /// <param name="cacheSeed">The cache keys' seed; null: no cache in front of the decoder.</param>
    public Route1(RouteSources sources, IPlanDecoder? decoder = null, TeachOverlayStore? store = null, ulong? cacheSeed = 0x2026_1223_0002_0A01UL,
                  int cacheBudgetBytes = VersionedS3Fifo<CachedDecoder.Entry>.DefaultBudgetBytes)
    {
        _sources = sources;
        _store = store;
        _cache = decoder is not null && cacheSeed is { } seed ? new CachedDecoder(decoder, seed, cacheBudgetBytes) : null;
        _decoder = (IPlanDecoder?)_cache ?? decoder;
        _state = store is null ? sources.BaseState : RouteState.Build(sources, store.Roles(), store.Version);
    }

    public RouteSources Sources => _sources;

    /// <summary>The cache in front of the decoder, or null.</summary>
    public CachedDecoder? DecodeCache => _cache;

    /// <summary>The state at the teach store's current version, rebuilt when a teach or a forget moved it.</summary>
    public RouteState State
    {
        get
        {
            ulong version = _store?.Version ?? 0;
            if (_state.Version != version) _state = RouteState.Build(_sources, _store!.Roles(), version);
            return _state;
        }
    }

    /// <summary>The route's answer to one request (a query but for the cache's memory, which can't change an answer).</summary>
    public RouteAnswer Answer(string? request)
    {
        var state = State;
        if (HostCapGuard.Check(request) == CapVerdict.Ask)
            return new RouteAnswer { Outcome = Asked, Stage = Cap, Text = HostCapGuard.AskReply, RefusedBy = [HostCap], CacheVersion = state.Version };
        string text = request!;
        var reading = state.Reader.Read(text);
        var unexplained = state.Table.Unexplained(reading);
        var found = state.Table.Find(reading);
        var answer = new RouteAnswer { Outcome = Asked, Stage = Lookup, Text = AskReply, View = reading.View, Unexplained = unexplained, CacheVersion = state.Version };
        if (found.Sure)
        {
            var verdict = Examine(state, text, found.Output!, reading.View, unexplained);
            var attempt = new Attempt(found.Output!, false, false, null, verdict.RefusedBy);
            return verdict.Plan is { } plan ? Accept(answer, plan, attempt) : answer with { RefusedBy = verdict.RefusedBy, Attempts = [attempt] };
        }
        if (_decoder is null) return answer with { RefusedBy = [Unsure] };

        _cache?.Advance(state.Version);
        var first = Own(_decoder.First(text), text);
        int bytes = first.Cached ? 0 : Encoding.UTF8.GetByteCount(first.Text);
        var one = Examine(state, text, first.Text, first.View, unexplained);
        var firstAttempt = new Attempt(first.Text, false, first.Cached, first, one.RefusedBy);
        answer = answer with { Stage = StageOf(first), DecodedBytes = bytes };
        if (one.Plan is { } accepted) return Accept(answer, accepted, firstAttempt);
        answer = answer with { RefusedBy = one.RefusedBy, Attempts = [firstAttempt] };
        if (one.Hint is null || _decoder.Retry(text, first, one.Hint) is not { } retry) return answer;
        retry = Own(retry, text);
        var two = Examine(state, text, retry.Text, retry.View, unexplained);
        var retryAttempt = new Attempt(retry.Text, true, retry.Cached, retry, two.RefusedBy);
        answer = answer with
        {
            Stage = StageOf(retry), Retried = true, Attempts = [firstAttempt, retryAttempt],
            DecodedBytes = bytes + (retry.Cached ? 0 : Encoding.UTF8.GetByteCount(retry.Text)),
        };
        return two.Plan is { } again ? Accept(answer, again, null) : answer with { RetryRefusedBy = two.RefusedBy };
    }

    private static string StageOf(Decode decode) => decode.Cached ? Cache : Model;

    /// <summary>A decode for another request is a bug in the decoder; the route refuses to examine it.</summary>
    private static Decode Own(Decode decode, string request) =>
        string.Equals(decode.View.Request, request, StringComparison.Ordinal) ? decode
            : throw new InvalidOperationException("the decoder answered for another request");

    /// <summary>An accepted answer: a plan acts; a reply declines when it is an O family's refusal, and asks otherwise.
    /// <paramref name="attempt"/> is appended to the attempts when given (the retry is there already).</summary>
    private RouteAnswer Accept(RouteAnswer answer, ActionPlan plan, Attempt? attempt)
    {
        var attempts = attempt is null ? answer.Attempts : [.. answer.Attempts, attempt];
        var last = attempts[^1];
        return plan switch
        {
            ActionsPlan actions => answer with { Outcome = Acted, Text = last.Text, Plan = actions, Attempts = attempts },
            ReplyPlan reply => answer with { Outcome = _sources.IsRefusal(reply.Text) ? Declined : Asked, Text = last.Text, Attempts = attempts },
            _ => throw new InvalidOperationException("only an actions plan or a reply is ever accepted"),
        };
    }

    /// <summary>An answer's plan when nothing refuses it; otherwise who refused it, and the hint a retry would read (none
    /// when Rule 3 refused it, which the request alone decides, or when it is a workflow).</summary>
    internal sealed record Verdict(ActionPlan? Plan, IReadOnlyList<string> RefusedBy, string? Hint);

    internal Verdict Examine(RouteState state, string request, string text, RequestView view, IReadOnlyList<string> unexplained)
    {
        JsonNode? json;
        try { json = JsonValues.Parse(text); }
        catch (JsonException) { return Invalid(text, view); }
        switch (ActionPlan.Parse(json, out _))
        {
            case ReplyPlan reply:
                // Rule 3 never refuses a reply: on validation it would swap a right question for a vaguer one (W0, W1A).
                if (state.Guards.G4(request, reply.Text, out var ungrounded) != false) return new Verdict(reply, [], null);
                return new Verdict(null, [nameof(Guard.G4)], HintFor(view, [ungrounded!]));
            case ActionsPlan actions:
                if (AdHocChain.Inputs(actions.Steps, view) is not ({ } inputs, _)
                    || AdHocChain.Check(_sources.Validator, AdHocChain.Build(actions.Steps, inputs)).Count > 0)
                    return Invalid(text, view);
                var refusals = state.Guards.Check(request, actions.Steps, view.Version);
                var names = new List<string>();
                if (unexplained.Count > 0) names.Add(Rule3);
                names.AddRange(refusals.Select(r => r.Guard.ToString()).Distinct());
                if (names.Count == 0) return new Verdict(actions, [], null);
                return new Verdict(null, names, unexplained.Count > 0 ? null : HintFor(view, refusals));
            case WorkflowPlan:
                return new Verdict(null, [Workflow], null);
            default:
                return Invalid(text, view);
        }
    }

    private Verdict Invalid(string text, RequestView view)
    {
        var hint = RetryHint.For(text, view, _sources.Validator);
        return new Verdict(null, [hint.Category], hint.Text);
    }

    private static string HintFor(RequestView view, IReadOnlyList<GuardRefusal> refusals) =>
        PlanGuards.HintFor(new GuardVerdict { View = view.Version, Refusals = refusals }).Text;
}
