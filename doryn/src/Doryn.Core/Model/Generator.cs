using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Doryn.Model;

public enum GenerationMode
{
    /// <summary>Free text until &lt;|eos|&gt; or the token budget.</summary>
    Chat,
    /// <summary>&lt;|plan|&gt; then one grammar-masked JSON object, always complete within the budget.</summary>
    Plan,
}

public enum StopReason
{
    EndOfSequence,
    TokenBudget,
    JsonComplete,
    ContextFull,
}

/// <summary>Everything one request may set. Unset halting fields fall back to the model's config.</summary>
public sealed record GenerationRequest
{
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

    public HaltingPolicy Policy(ModelConfig c) => new HaltingPolicy(
        MaxThoughtSteps ?? c.MaxThoughtSteps,
        MinThoughtSteps ?? Math.Min(c.MinThoughtSteps, MaxThoughtSteps ?? c.MaxThoughtSteps),
        HaltThreshold ?? c.HaltThreshold,
        ConvergenceEpsilon ?? c.ConvergenceEpsilon).Validated();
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
    public IReadOnlyList<LatentStep>? Trace { get; init; }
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
    public RecurrentModel Model { get; } = model;

    /// <summary>Positions a request can use: the prompt, two forced tokens, and up to two per new token (an emitted &lt;|bot|&gt; is followed by a forced &lt;|eot|&gt;).</summary>
    public int PositionsFor(int promptTokens, int maxNewTokens) =>
        (int)Math.Min(Model.Config.MaxSeqLen, promptTokens + 2L + 2L * maxNewTokens);

    public GenerationResult Generate(GenerationRequest request, bool poisonArena = false, ArrayPool<float>? pool = null)
    {
        var c = Model.Config;
        ArgumentOutOfRangeException.ThrowIfNegative(request.MaxNewTokens);
        if (request.Mode == GenerationMode.Plan && request.MaxNewTokens < 2)
            throw new ArgumentException("plan mode needs at least 2 new tokens ({})");
        var policy = request.Policy(c);
        var prompt = ByteTokenizer.PromptTemplate(request.Prompt);
        int extra = request.Mode == GenerationMode.Plan ? 1 : 0;
        if (prompt.Count + 1 + extra > c.MaxSeqLen)
            throw new ArgumentException($"prompt is {prompt.Count} tokens; the model's context is {c.MaxSeqLen}");

        var clock = Stopwatch.StartNew();
        var trace = request.TraceLatent ? new LatentTraceRecorder(request.TraceTopK) : null;
        int positions = PositionsFor(prompt.Count + extra, request.MaxNewTokens);
        using var session = Model.StartSession(positions, trace, poisonArena, pool);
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
        for (int produced = 0; produced < request.MaxNewTokens; produced++)
        {
            int remaining = request.MaxNewTokens - produced;
            bool plan = request.Mode == GenerationMode.Plan;
            if (plan) FillJsonMask(grammar, remaining, mask);
            else FillChatMask(mask);
            int next = sampler.Next(session.Logits, mask, work);
            if (!plan && next == SpecialTokens.Eos) { stop = StopReason.EndOfSequence; break; }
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
        JsonNode? json = null;
        if (stop == StopReason.JsonComplete) json = JsonNode.Parse(Encoding.UTF8.GetBytes(text));
        return new GenerationResult
        {
            Text = text, PromptTokens = prompt, OutputTokens = output, Thoughts = thoughts, Stop = stop, Json = json,
            Trace = trace?.Steps, Positions = session.Position, ArenaFloats = session.Arena.Capacity,
            ElapsedMs = clock.Elapsed.TotalMilliseconds,
        };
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
