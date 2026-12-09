using System.Diagnostics;
using System.Text.Json.Nodes;
using Doryn.Automation.Routing;
using Doryn.Model;

namespace Doryn.Bench;

/// <summary>
/// Bytes a step touches. Every latent step re-reads the adapter, the core blocks, the state norm and the halting head:
/// that set must stay cache-resident for depth to be cheap. Every position also reads the prelude, the coda and the
/// tied embedding head once.
/// </summary>
public sealed record Footprint(long WeightBytes, long PerLatentStepBytes, long PerPositionBytes, long KvBytesPerPosition, long ArenaBytes)
{
    public static Footprint Of(ModelWeights w, int maxPositions)
    {
        var c = w.Config;
        long block(BlockWeights b) => 4L * (b.AttnNorm.Length + b.FfnNorm.Length)
            + b.Wq.PayloadBytes + b.Wk.PayloadBytes + b.Wv.PayloadBytes + b.Wo.PayloadBytes
            + b.W1.PayloadBytes + b.W3.PayloadBytes + b.W2.PayloadBytes;
        long perStep = w.Adapter.PayloadBytes + w.Core.Sum(block) + 4L * (w.StateNorm.Length + w.HaltW.Length + 1);
        long perPosition = w.Prelude.Sum(block) + w.Coda.Sum(block) + 4L * (w.Embed.Length + w.FinalNorm.Length);
        long kv = 2L * 4 * c.KvWidth * c.TotalLayers;
        return new Footprint(perStep + perPosition, perStep, perPosition, kv, 4L * InferenceSession.PlannedFloats(c, maxPositions));
    }
}

/// <summary>What the bench measures at one MaxThoughtSteps value T.</summary>
public sealed record StepRun(
    int Steps, double ThoughtMs, double TimeToFirstTokenMs, double DecodeTokensPerSecond, double EndToEndTokensPerSecond,
    double DepthTimeToFirstTokenMs, double DepthDecodeTokensPerSecond, int Tokens)
{
    public double LatentStepsPerSecond => Steps / ThoughtMs * 1000;
}

public sealed record BenchOptions
{
    public IReadOnlyList<int> Steps { get; init; } = [1, 4, 8, 16, 24];
    public int Tokens { get; init; } = 32;
    public int Repeats { get; init; } = 5;
    public string Prompt { get; init; } = "Summarize the meeting notes and list the action items.";
}

/// <summary>
/// The scaling benchmark of brick 5. Single-threaded, greedy, fixed halting (exactly T latent steps) so every run does the
/// same work; each figure is the median of <see cref="BenchOptions.Repeats"/> runs after one warm-up. Decoding never
/// stops early (end-of-sequence is masked) so every run produces the same number of tokens. Accuracy is not measured:
/// the shipped weights are untrained and there is no evaluation set, so the report says so instead of a number.
/// </summary>
public static class BenchmarkRunner
{
    public static StepRun Measure(ModelWeights weights, int steps, BenchOptions o)
    {
        var model = new RecurrentModel(weights);
        var deep = new RecurrentModel(WithTokenSteps(weights, steps));
        double thought = Median(o.Repeats, () => TimeOneThought(model, o.Prompt, steps));
        int tokens = Math.Min(o.Tokens, (model.Config.MaxSeqLen - ByteTokenizer.PromptTemplate(o.Prompt).Count - 1) / 2);
        if (tokens < 1) throw new ArgumentException("the prompt leaves no room to decode in this model's context");
        var thinking = Medians(o.Repeats, () => TimeRequest(model, o.Prompt, steps, tokens));
        var depth = Medians(o.Repeats, () => TimeRequest(deep, o.Prompt, steps, tokens));
        return new StepRun(steps, thought, thinking.Ttft, tokens / thinking.Decode * 1000, tokens / (thinking.Ttft + thinking.Decode) * 1000,
                           depth.Ttft, tokens / depth.Decode * 1000, tokens);
    }

    /// <summary>The same weights with every ordinary position iterating the core <paramref name="steps"/> times (Huginn-style depth).</summary>
    public static ModelWeights WithTokenSteps(ModelWeights w, int steps)
    {
        var payloads = w.Tensors().ToDictionary(t => t.Spec.Name, t => t.Payload);
        return ModelWeights.FromTensors(w.Config with { TokenSteps = steps }, spec => payloads[spec.Name], w.Provenance, w.Trained);
    }

    /// <summary>Milliseconds for the latent loop at the template's &lt;|bot|&gt;, alone: the prompt is fed before the clock starts.</summary>
    private static double TimeOneThought(RecurrentModel model, string prompt, int steps)
    {
        var tokens = ByteTokenizer.PromptTemplate(prompt);
        using var session = model.StartSession(tokens.Count + 1);
        for (int i = 0; i < tokens.Count - 1; i++) session.Step(tokens[i], thought: false, HaltingPolicy.Fixed(1));
        long start = Stopwatch.GetTimestamp();
        session.Step(tokens[^1], thought: true, HaltingPolicy.Fixed(steps));
        return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    /// <summary>
    /// One greedy request in one session: time to first token (prompt, thought at &lt;|bot|&gt;, forced &lt;|eot|&gt;), then
    /// the decode of exactly <paramref name="tokens"/> tokens (a chosen &lt;|bot|&gt; thinks <paramref name="steps"/> steps).
    /// The session has room for two positions per token, so the count is always reached.
    /// </summary>
    private static (double Ttft, double Decode) TimeRequest(RecurrentModel model, string prompt, int steps, int tokens)
    {
        var policy = HaltingPolicy.Fixed(steps);
        var template = ByteTokenizer.PromptTemplate(prompt);
        using var session = model.StartSession(template.Count + 1 + 2 * tokens);
        long start = Stopwatch.GetTimestamp();
        foreach (int t in template) session.Step(t, t == SpecialTokens.Bot, policy);
        session.Step(SpecialTokens.Eot, thought: false, policy);
        double ttft = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        start = Stopwatch.GetTimestamp();
        for (int produced = 0; produced < tokens; produced++)
        {
            int next = GreedyChatToken(session.Logits);
            session.Step(next, next == SpecialTokens.Bot, policy);
            if (next == SpecialTokens.Bot) session.Step(SpecialTokens.Eot, false, policy);
        }
        return (ttft, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }

    /// <summary>Argmax over the 256 bytes and &lt;|bot|&gt; (lowest index on ties); end-of-sequence is never chosen.</summary>
    private static int GreedyChatToken(ReadOnlySpan<float> logits)
    {
        int best = 0;
        for (int i = 1; i < 256; i++) if (logits[i] > logits[best]) best = i;
        return logits[SpecialTokens.Bot] > logits[best] ? SpecialTokens.Bot : best;
    }

    private static double Median(int repeats, Func<double> run)
    {
        run(); // warm-up: JIT, page faults, pool
        var samples = Enumerable.Range(0, Math.Max(1, repeats)).Select(_ => run()).Order().ToArray();
        return samples[samples.Length / 2];
    }

    private static (double Ttft, double Decode) Medians(int repeats, Func<(double, double)> run)
    {
        run();
        var samples = Enumerable.Range(0, Math.Max(1, repeats)).Select(_ => run()).ToArray();
        double median(IEnumerable<double> xs) { var a = xs.Order().ToArray(); return a[a.Length / 2]; }
        return (median(samples.Select(x => x.Item1)), median(samples.Select(x => x.Item2)));
    }

    /// <summary>Tier 1 routing latency over a mixed request set: p50, p99 and max in milliseconds.</summary>
    public static (double P50, double P99, double Max, int Samples) RouterLatency(DeterministicRouter router, IReadOnlyList<string> requests, int samples = 4000)
    {
        for (int i = 0; i < 400; i++) router.Route(requests[i % requests.Count]);
        var ms = new double[samples];
        for (int i = 0; i < samples; i++)
        {
            long start = Stopwatch.GetTimestamp();
            router.Route(requests[i % requests.Count]);
            ms[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        Array.Sort(ms);
        return (ms[samples / 2], ms[(int)(samples * 0.99)], ms[^1], samples);
    }

    public static readonly string[] RouterRequests =
    [
        "what is (12.5 + 3) * 4?", "/math 2^10", """{"action":"text.upper","params":{"text":"a"}}""", "calculate max(3, 7) ^ 2",
        "count words in notes/a.txt", "shout hello there", "invoice 3 at 19.99", "next run of 0 9 * * 1-5",
        "something no rule matches, which falls through every phrase pattern to Tier 2",
    ];

    /// <summary>The whole report as JSON (the CLI's <c>bench</c> output).</summary>
    public static JsonObject Report(ModelWeights weights, string source, BenchOptions o, DeterministicRouter router, int activeWorkflows)
    {
        var machine = MachineProbe.Describe();
        long allocatedBefore = MemoryProbe.AllocatedBytes();
        var runs = o.Steps.Select(s => Measure(weights, s, o)).ToList();
        long allocated = MemoryProbe.AllocatedBytes() - allocatedBefore;
        var (p50, p99, max, samples) = RouterLatency(router, RouterRequests);
        var budget = SpeedBudget.Measure();
        var generator = new Generator(new RecurrentModel(weights));
        var fp = Footprint.Of(weights, generator.PositionsFor(ByteTokenizer.PromptTemplate(o.Prompt).Count, o.Tokens));
        long? l2 = machine.CacheBytes(2), l3 = machine.CacheBytes(3);
        string accuracyReason = weights.Trained
            ? "no evaluation set ships with DORYN yet; accuracy is not measured"
            : "the weights are untrained (synthetic or flag bit 0 clear), so accuracy would be noise; it is reported as null";
        return new JsonObject
        {
            ["doryn"] = typeof(BenchmarkRunner).Assembly.GetName().Version?.ToString(3),
            ["machine"] = new JsonObject
            {
                ["os"] = machine.Os, ["arch"] = machine.Arch, ["logical_cores"] = machine.LogicalCores, ["threads_used"] = 1,
                ["vector256_hardware"] = machine.Vector256Hardware, ["vector128_hardware"] = machine.Vector128Hardware,
                ["caches"] = new JsonArray(machine.Caches.Select(c => (JsonNode?)new JsonObject
                {
                    ["level"] = c.Level, ["type"] = c.Type, ["bytes"] = c.Bytes,
                }).ToArray()),
            },
            ["model"] = new JsonObject
            {
                ["source"] = source, ["trained"] = weights.Trained, ["dtype"] = weights.Config.WeightType.ToString(),
                ["d_model"] = weights.Config.DModel, ["layers"] = $"{weights.Config.PreludeLayers}/{weights.Config.CoreLayers}/{weights.Config.CodaLayers}",
                ["parameters"] = ModelWeights.ParameterCount(weights.Config),
            },
            ["footprint"] = new JsonObject
            {
                ["weight_bytes"] = fp.WeightBytes, ["per_latent_step_bytes"] = fp.PerLatentStepBytes,
                ["per_position_bytes"] = fp.PerPositionBytes, ["kv_bytes_per_position"] = fp.KvBytesPerPosition,
                ["arena_bytes"] = fp.ArenaBytes, ["l2_bytes"] = l2, ["l3_bytes"] = l3,
                ["latent_step_fits_l2"] = l2 is null ? null : fp.PerLatentStepBytes <= l2,
                ["latent_step_fits_l3"] = l3 is null ? null : fp.PerLatentStepBytes <= l3,
            },
            ["runs"] = new JsonArray(runs.Select(r => (JsonNode?)new JsonObject
            {
                ["max_thought_steps"] = r.Steps, ["policy"] = "fixed",
                ["thought_ms"] = Round(r.ThoughtMs), ["latent_steps_per_second"] = Round(r.LatentStepsPerSecond),
                ["marginal_ms_per_latent_step"] = r.Steps == runs[0].Steps ? null : Round((r.ThoughtMs - runs[0].ThoughtMs) / (r.Steps - runs[0].Steps), 4),
                ["time_to_first_token_ms"] = Round(r.TimeToFirstTokenMs), ["decode_tokens_per_second"] = Round(r.DecodeTokensPerSecond),
                ["end_to_end_tokens_per_second"] = Round(r.EndToEndTokensPerSecond),
                ["depth_time_to_first_token_ms"] = Round(r.DepthTimeToFirstTokenMs),
                ["depth_decode_tokens_per_second"] = Round(r.DepthDecodeTokensPerSecond), ["tokens"] = r.Tokens, ["accuracy"] = null,
            }).ToArray()),
            ["router"] = new JsonObject
            {
                ["active_workflows"] = activeWorkflows, ["samples"] = samples, ["p50_ms"] = Round(p50, 5), ["p99_ms"] = Round(p99, 5),
                ["max_ms"] = Round(max, 5), ["p99_under_1ms"] = p99 < SpeedBudget.ContractMs,
                ["reference_ms"] = Round(budget.ReferenceMs, 4), ["machine_pace"] = Round(budget.Pace, 3),
                ["slow_machine_factor"] = budget.SlowFactor, ["p99_budget_ms"] = Round(budget.BudgetMs, 3),
                ["p99_within_budget"] = p99 < budget.BudgetMs,
            },
            ["memory"] = new JsonObject
            {
                ["peak_working_set_bytes"] = MemoryProbe.PeakWorkingSetBytes(), ["managed_heap_bytes"] = MemoryProbe.ManagedHeapBytes(),
                ["allocated_bytes_during_runs"] = allocated,
            },
            ["accuracy"] = new JsonObject { ["value"] = null, ["reason"] = accuracyReason },
            ["notes"] = new JsonArray(
                "thought_ms: one <|bot|> position with exactly T latent steps (halting disabled), including that position's prelude, coda and head.",
                "marginal_ms_per_latent_step: (thought_ms(T) - thought_ms(first T)) / (T - first T): the cost of one more step.",
                "time_to_first_token_ms: prompt template, its thought at <|bot|> (T steps) and the forced <|eot|>.",
                "decode_tokens_per_second: greedy decode, ordinary positions at 1 core step; a chosen <|bot|> thinks T steps.",
                "depth_*: the same with every position iterating the core T times (Huginn-style per-token depth).",
                "single thread; medians of repeats after one warm-up; end-of-sequence masked so every run decodes the same count."),
        };
    }

    private static double Round(double v, int digits = 3) => Math.Round(v, digits, MidpointRounding.AwayFromZero);
}
