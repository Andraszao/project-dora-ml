using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Json;
using Doryn.Automation.Planning;

namespace Doryn.Model;

public enum GenerationMode
{
    /// <summary>Free text until &lt;|eos|&gt; or the token budget.</summary>
    Chat,
    /// <summary>&lt;|plan|&gt; then one grammar-masked JSON object, always complete within the budget.</summary>
    Plan,
    /// <summary>
    /// A trace first (PATHWAY.md §4, arm A1): bytes until the model emits &lt;|plan|&gt; or
    /// <see cref="GenerationRequest.MaxTraceBytes"/> runs out (then &lt;|plan|&gt; is fed), then the JSON as in
    /// <see cref="Plan"/>.
    /// </summary>
    TracePlan,
}

public enum StopReason
{
    EndOfSequence,
    TokenBudget,
    JsonComplete,
    ContextFull,
    /// <summary>An unmasked decode chose a special token where none belongs (anything but &lt;|plan|&gt; in a trace,
    /// anything but &lt;|eos|&gt; in the JSON).</summary>
    SpecialToken,
}

/// <summary>Everything one request may set. Unset halting fields fall back to the model's config.</summary>
public sealed record GenerationRequest
{
    /// <summary>The request as written. The model reads it through its own request view (PATHWAY_NEXT §2.6), never another.</summary>
    public required string Prompt { get; init; }
    public GenerationMode Mode { get; init; } = GenerationMode.Chat;
    public int MaxNewTokens { get; init; } = 128;
    public int? MaxThoughtSteps { get; init; }
    public int? MinThoughtSteps { get; init; }
    public float? HaltThreshold { get; init; }
    public float? ConvergenceEpsilon { get; init; }
    public float Temperature { get; init; }
    public int TopK { get; init; }
    public ulong Seed { get; init; }
    /// <summary>Record every latent step at thought positions through the Logit Lens.</summary>
    public bool TraceLatent { get; init; }
    public int TraceTopK { get; init; } = 5;

    /// <summary>
    /// Plan modes: mask the JSON with the grammar (the default, as shipped). False decodes it unmasked: any token may
    /// win, &lt;|eos|&gt; ends the JSON and another special token stops the decode, and in a trace any token may win too.
    /// Training reports both (PATHWAY.md §12, 2026-12-10), to tell the model's calibration from the decoder's mask.
    /// </summary>
    public bool MaskJson { get; init; } = true;

    /// <summary>TracePlan: the longest trace, in bytes, before &lt;|plan|&gt; is fed (PATHWAY §3.3: 256).</summary>
    public int MaxTraceBytes { get; init; } = 256;

    /// <summary>
    /// B-16: plan modes with <see cref="MaskJson"/>: the schema-aware mask (<see cref="PlanGrammar"/>) in place of the
    /// JSON-syntax mask. Null, the default, keeps the mask as shipped and as T2b decodes, unchanged by one bit. Opt-in:
    /// it changes what a model can write, so an evaluation that uses it is pre-registered as its own arm first.
    /// </summary>
    public PlanSchema? Schema { get; init; }

    /// <summary>
    /// B-16: with <see cref="Schema"/>, each run of forced bytes is fed in one batched pass
    /// (<see cref="InferenceSession.Prefill"/>); false feeds them one at a time. A forced byte never calls the sampler,
    /// so both give the same result bit for bit (gate 2).
    /// </summary>
    public bool BatchedPrefill { get; init; } = true;

    /// <summary>
    /// D-retry (PATHWAY §12, 2026-12-12; Q-E): the turn after a refused first plan. Null, the default, is a first attempt,
    /// unchanged by one bit. Plan modes under the JSON mask only; the model reads its first turn again, the hint, and
    /// answers in the same mode with the same budget and thought, the budget cut to the room the context has left.
    /// </summary>
    public RetryTurn? Retry { get; init; }

    public HaltingPolicy Policy(ModelConfig c) => new HaltingPolicy(
        MaxThoughtSteps ?? c.MaxThoughtSteps,
        MinThoughtSteps ?? Math.Min(c.MinThoughtSteps, MaxThoughtSteps ?? c.MaxThoughtSteps),
        HaltThreshold ?? c.HaltThreshold,
        ConvergenceEpsilon ?? c.ConvergenceEpsilon,
        c.RelativeConvergence).Validated();
}

/// <summary>
/// D-retry's second turn (PATHWAY §12, 2026-12-12): the first turn as the model read and wrote it, then
/// <c>&lt;|eos|&gt;&lt;|user|&gt;</c>, the hint's bytes, <c>&lt;|assistant|&gt;&lt;|bot|&gt;</c>. The hint is one line of at most
/// <see cref="MaxHintBytes"/> UTF-8 bytes, fed as written (never through the request view). Nothing in the first plan is
/// repaired: the model writes its answer again.
/// </summary>
public sealed record RetryTurn
{
    public const int MaxHintBytes = 120;

    public RetryTurn(IReadOnlyList<int> firstTurn, string hint)
    {
        ArgumentNullException.ThrowIfNull(firstTurn);
        ArgumentNullException.ThrowIfNull(hint);
        int bytes = Encoding.UTF8.GetByteCount(hint);
        if (bytes is 0 or > MaxHintBytes) throw new ArgumentException($"a retry hint has 1 to {MaxHintBytes} bytes, not {bytes}");
        if (hint.Any(char.IsControl)) throw new ArgumentException("a retry hint is one line, without control characters");
        FirstTurn = [.. firstTurn];
        Hint = hint;
    }

    public IReadOnlyList<int> FirstTurn { get; }
    public string Hint { get; }

    /// <summary>The turn after <paramref name="first"/>, a plan the JSON mask completed.</summary>
    public static RetryTurn After(GenerationResult first, string hint)
    {
        if (first.Stop != StopReason.JsonComplete) throw new ArgumentException($"only a completed plan is retried, not one that stopped at {first.Stop}");
        var turn = new List<int>(first.PromptTokens) { SpecialTokens.Eot };
        if (first.TraceTokens is not null) turn.AddRange(first.TraceTokens);
        turn.Add(SpecialTokens.Plan);
        turn.AddRange(first.OutputTokens);
        return new RetryTurn(turn, hint);
    }

    /// <summary>Every token the retry reads before its own &lt;|eot|&gt;: the first turn, then the hint's turn.</summary>
    public List<int> Tokens()
    {
        var ids = new List<int>(FirstTurn) { SpecialTokens.Eos, SpecialTokens.User };
        ids.AddRange(ByteTokenizer.Encode(Hint));
        ids.Add(SpecialTokens.Assistant);
        ids.Add(SpecialTokens.Bot);
        return ids;
    }
}

/// <summary>What one request produced. <see cref="ElapsedMs"/> is the only field that varies between identical requests.</summary>
public sealed record GenerationResult
{
    public required string Text { get; init; }
    public required IReadOnlyList<int> PromptTokens { get; init; }
    public required IReadOnlyList<int> OutputTokens { get; init; }
    public required IReadOnlyList<ThoughtRecord> Thoughts { get; init; }
    public required StopReason Stop { get; init; }
    public JsonNode? Json { get; init; }

    /// <summary>The view of the prompt the model read (its config's request view): its text and, from view 1, its registers.</summary>
    public required RequestView View { get; init; }

    /// <summary>
    /// Why a finished JSON text was refused (a repeated key, a string that isn't Unicode: <see cref="JsonValues.Parse(string, int)"/>),
    /// or null. The grammar mask checks syntax only, so masked text can be refused too.
    /// </summary>
    public string? JsonError { get; init; }
    public IReadOnlyList<LatentStep>? Trace { get; init; }

    /// <summary>TracePlan: the trace's tokens (bytes), before &lt;|plan|&gt;; null in the other modes.</summary>
    public IReadOnlyList<int>? TraceTokens { get; init; }

    /// <summary>TracePlan: the trace's text; null in the other modes.</summary>
    public string? TraceText { get; init; }
    public required int Positions { get; init; }
    public required int ArenaFloats { get; init; }
    public required double ElapsedMs { get; init; }

    /// <summary>FNV-1a 64 of every deterministic output: tokens, thought records and their float bits.</summary>
    public string Fingerprint()
    {
        var h = new Tensors.Fnv64();
        foreach (int t in PromptTokens) h.Add(t);
        h.Add(-1);
        foreach (int t in OutputTokens) h.Add(t);
        h.Add((int)Stop);
        if (TraceTokens is not null)
        {
            h.Add(-2);
            foreach (int t in TraceTokens) h.Add(t);
        }
        foreach (var r in Thoughts)
        {
            h.Add(r.Position); h.Add(r.Token); h.Add(r.Steps); h.Add((int)r.Reason); h.Add(r.PHalt); h.Add(r.Delta);
        }
        return h.Hex;
    }
}

/// <summary>
/// Runs requests against a model. Stateless: each <see cref="Generate"/> opens a session (its own arena), runs the prompt
/// template, the thought at &lt;|bot|&gt;, the forced &lt;|eot|&gt; and decoding, then disposes the session.
/// </summary>
public sealed class Generator(RecurrentModel model)
{
    /// <summary>B-16: the longest run of forced bytes fed in one batched pass; a longer run takes several.</summary>
    public const int PrefillRows = 32;

    public RecurrentModel Model { get; } = model;

    /// <summary>Positions a request can use: the prompt, two forced tokens, and up to two per new token (an emitted &lt;|bot|&gt; is followed by a forced &lt;|eot|&gt;).</summary>
    public int PositionsFor(int promptTokens, int maxNewTokens) =>
        (int)Math.Min(Model.Config.MaxSeqLen, promptTokens + 2L + 2L * maxNewTokens);

    /// <summary>Whether a retry in <paramref name="mode"/> fits the context: its turns, the forced tokens and the shortest plan, <c>{}</c>.</summary>
    public bool RetryFits(RetryTurn retry, GenerationMode mode) =>
        retry.Tokens().Count + 1 + (mode == GenerationMode.Plan ? 1 : 0) + 2 <= Model.Config.MaxSeqLen;

    /// <param name="probe">B-14's seam (<see cref="ILatentProbe"/>): only <c>doryn probe-a2</c> passes one.</param>
    public GenerationResult Generate(GenerationRequest request, bool poisonArena = false, ArrayPool<float>? pool = null, ILatentProbe? probe = null)
    {
        var c = Model.Config;
        ArgumentOutOfRangeException.ThrowIfNegative(request.MaxNewTokens);
        bool planMode = request.Mode != GenerationMode.Chat;
        if (planMode && request.MaxNewTokens < 2)
            throw new ArgumentException("plan mode needs at least 2 new tokens ({})");
        ArgumentOutOfRangeException.ThrowIfNegative(request.MaxTraceBytes);
        var schema = planMode && request.MaskJson ? request.Schema : null;
        if (schema is not null && request.MaxNewTokens < schema.MinPlanBytes)
            throw new ArgumentException($"the schema mask needs at least {schema.MinPlanBytes} new tokens (the shortest plan)");
        var policy = request.Policy(c);
        var view = RequestView.Of(request.Prompt, c.RequestView);          // view 0 is the prompt itself, bit for bit
        var prompt = ByteTokenizer.PromptTemplate(view.Text);
        int extra = planMode ? 1 : 0;
        if (prompt.Count + 1 + extra > c.MaxSeqLen)
            throw new ArgumentException($"prompt is {prompt.Count} tokens; the model's context is {c.MaxSeqLen}");
        var retry = request.Retry;
        if (retry is not null)
        {
            if (!planMode || !request.MaskJson || schema is not null) throw new ArgumentException("a retry decodes a plan under the JSON mask");
            if (retry.FirstTurn.Count < prompt.Count || !retry.FirstTurn.Take(prompt.Count).SequenceEqual(prompt))
                throw new ArgumentException("the retry's first turn doesn't start with this request's prompt");
            if (!RetryFits(retry, request.Mode)) throw new ArgumentException($"the retry doesn't fit the model's context of {c.MaxSeqLen}");
            prompt = retry.Tokens();                                    // the first turn and the hint's turn, then as a first attempt
        }

        var clock = Stopwatch.StartNew();
        var trace = request.TraceLatent ? new LatentTraceRecorder(request.TraceTopK) : null;
        int traceRoom = request.Mode == GenerationMode.TracePlan ? request.MaxTraceBytes : 0;
        int positions = PositionsFor(prompt.Count + extra + traceRoom, request.MaxNewTokens);
        int prefillRows = schema is null ? 0 : Math.Min(PrefillRows, positions);
        using var session = Model.StartSession(positions, trace, poisonArena, pool, probe, prefillRows);
        var thoughts = new List<ThoughtRecord>();
        var output = new List<int>();

        void Feed(int token)
        {
            session.Step(token, thought: token == SpecialTokens.Bot, policy);
            if (session.LastThought.IsThought) thoughts.Add(session.LastThought);
        }

        foreach (int t in prompt) Feed(t);
        Feed(SpecialTokens.Eot);                                    // the thought at the template's final <|bot|> is over
        var grammar = new JsonGrammar(rootMustBeObject: true);
        if (request.Mode == GenerationMode.Plan) Feed(SpecialTokens.Plan);

        var sampler = new Sampler(request.Temperature, request.TopK, request.Seed);
        var mask = new bool[c.VocabSize];
        var work = new float[c.VocabSize];
        StopReason stop = StopReason.TokenBudget;
        bool masked = request.MaskJson;
        List<int>? traceTokens = null;
        bool ended = false;
        if (request.Mode == GenerationMode.TracePlan)
        {
            // The trace: bytes until the model writes <|plan|>; masked, nothing else may win. Out of room, <|plan|> is fed.
            traceTokens = [];
            while (traceTokens.Count < request.MaxTraceBytes)
            {
                if (masked) FillTraceMask(mask);
                else mask.AsSpan().Fill(true);
                int next = sampler.Next(session.Logits, mask, work);
                if (next == SpecialTokens.Plan) break;
                if (SpecialTokens.IsSpecial(next))
                {
                    stop = next == SpecialTokens.Eos ? StopReason.EndOfSequence : StopReason.SpecialToken;
                    ended = true;
                    break;
                }
                traceTokens.Add(next);
                if (session.Position + 1 > session.MaxPositions) { stop = StopReason.ContextFull; ended = true; break; }
                Feed(next);
            }
            if (!ended)
            {
                if (session.Position + 1 > session.MaxPositions) { stop = StopReason.ContextFull; ended = true; }
                else Feed(SpecialTokens.Plan);
            }
        }
        if (schema is not null && !ended)
        {
            // B-16: the schema mask. A forced byte (the only one the mask allows) skips the sampler, and a run of them is
            // fed in one batched pass, or one at a time: the same bytes, the same cache, the same logits after it.
            var plan = new PlanGrammar(schema, view.Version == RequestView.Raw ? null : view.Registers);
            Span<byte> run = stackalloc byte[prefillRows];
            var runTokens = new int[prefillRows];
            int made = 0;
            while (made < request.MaxNewTokens)
            {
                int left = request.MaxNewTokens - made;
                int forced = plan.ForcedRun(left, run);
                if (forced == 0)
                {
                    plan.FillMask(left, mask);
                    int chosen = sampler.Next(session.Logits, mask, work);
                    made++;
                    output.Add(chosen);
                    plan.Accept((byte)chosen);
                    if (plan.IsComplete) { stop = StopReason.JsonComplete; break; }
                    if (session.Position + 1 > session.MaxPositions) { stop = StopReason.ContextFull; break; }
                    Feed(chosen);
                    continue;
                }
                int fed = 0;
                bool finished = false;
                for (int i = 0; i < forced; i++)
                {
                    made++;
                    output.Add(run[i]);
                    plan.Accept(run[i]);
                    if (plan.IsComplete) { stop = StopReason.JsonComplete; finished = true; break; }
                    if (session.Position + fed + 1 > session.MaxPositions) { stop = StopReason.ContextFull; finished = true; break; }
                    runTokens[fed++] = run[i];
                }
                if (request.BatchedPrefill) session.Prefill(runTokens.AsSpan(0, fed));
                else for (int i = 0; i < fed; i++) Feed(runTokens[i]);
                if (finished) break;
            }
            ended = true;                                               // the v1 loop below doesn't run
        }
        // A retry's budget is cut to the room left, so the mask still closes the plan within the context.
        int budget = request.MaxNewTokens;
        if (retry is not null && !ended)
        {
            budget = Math.Min(budget, session.MaxPositions - session.Position + 1);
            if (budget < 2) { stop = StopReason.ContextFull; ended = true; }
        }
        for (int produced = 0; !ended && produced < budget; produced++)
        {
            int remaining = budget - produced;
            bool plan = planMode && masked;
            if (plan) FillJsonMask(grammar, remaining, mask);
            else if (planMode) mask.AsSpan().Fill(true);
            else FillChatMask(mask);
            int next = sampler.Next(session.Logits, mask, work);
            if (!plan && next == SpecialTokens.Eos) { stop = StopReason.EndOfSequence; break; }
            if (planMode && !plan && SpecialTokens.IsSpecial(next)) { stop = StopReason.SpecialToken; break; }
            output.Add(next);
            if (plan)
            {
                grammar.Accept((byte)next);
                if (grammar.IsComplete) { stop = StopReason.JsonComplete; break; }
            }
            bool needsEot = next == SpecialTokens.Bot;
            if (session.Position + (needsEot ? 2 : 1) > session.MaxPositions) { stop = StopReason.ContextFull; break; }
            Feed(next);
            if (needsEot) Feed(SpecialTokens.Eot);
        }

        string text = ByteTokenizer.Decode(output);
        var (json, jsonError) = FinishJson(text, stop, planMode, masked);
        return new GenerationResult
        {
            Text = text, PromptTokens = prompt, OutputTokens = output, Thoughts = thoughts, Stop = stop, Json = json, JsonError = jsonError, View = view,
            TraceTokens = traceTokens, TraceText = traceTokens is null ? null : ByteTokenizer.Decode(traceTokens),
            Trace = trace?.Steps, Positions = session.Position, ArenaFloats = session.Arena.Capacity,
            ElapsedMs = clock.Elapsed.TotalMilliseconds,
        };
    }

    /// <summary>
    /// The plan's document: parsed when the mask completed it, or when an unmasked plan ended at &lt;|eos|&gt;; otherwise
    /// none. A text the engine's parser refuses has no document, and the reason is kept.
    /// </summary>
    internal static (JsonNode? Json, string? Error) FinishJson(string text, StopReason stop, bool planMode, bool masked)
    {
        if (!(stop == StopReason.JsonComplete || (planMode && !masked && stop == StopReason.EndOfSequence))) return (null, null);
        try { return (JsonValues.Parse(text), null); }
        catch (System.Text.Json.JsonException e) { return (null, e.Message); }
    }

    /// <summary>A masked trace: any byte, and &lt;|plan|&gt; to end it.</summary>
    private static void FillTraceMask(Span<bool> mask)
    {
        mask.Clear();
        mask[..256].Fill(true);
        mask[SpecialTokens.Plan] = true;
    }

    /// <summary>Chat: any byte, &lt;|bot|&gt; (think again) and &lt;|eos|&gt;; never the template's other specials.</summary>
    private static void FillChatMask(Span<bool> mask)
    {
        mask.Clear();
        mask[..256].Fill(true);
        mask[SpecialTokens.Bot] = true;
        mask[SpecialTokens.Eos] = true;
    }

    /// <summary>Plan: bytes the grammar accepts AND that still leave room to close the document within the budget.</summary>
    public static void FillJsonMask(in JsonGrammar grammar, int remaining, Span<bool> mask)
    {
        mask.Clear();
        for (int b = 0; b < 256; b++)
        {
            int after = grammar.MinBytesToCompleteAfter((byte)b);
            mask[b] = after >= 0 && after <= remaining - 1;
        }
    }
}
