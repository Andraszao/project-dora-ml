using System.Diagnostics;
using System.Globalization;
using System.Text;
using Doryn.PostHorizon.W0_Seam;
using Doryn.Tensors;
using Doryn.Training;
using Xunit;

namespace Doryn.PostHorizon.W1B_TurnBuffer;

/// <summary>A seeded stream of arena operations, with a checksum of every result.</summary>
public static class ArenaStream
{
    public readonly record struct Result(ArenaCounters Counters, ulong Checksum, int Ops, long ProtectedLost);

    /// <summary>More keys than slots: the arena runs under pressure.</summary>
    public const int Pressured = 96;

    /// <summary>A quarter of the slots: the load never reaches the trigger's 80%.</summary>
    public const int Unpressured = 16;

    /// <summary>
    /// Operations on keys 0..keys-1: 55% writes (values 0..3; 5% of them protected, 10% derived, 10% filler), 20%
    /// reads, 8% restores in Startup (half of them of the last key superseded), 5% seals, 5% promotions, 2% idle flags,
    /// 5% releases (the host's explicit act, protected or not); a poll after every operation. Counts the protected
    /// entries that disappeared or changed without a release.
    /// </summary>
    public static Result Run(ProtectedArena arena, ulong seed, int ops, int keys = Pressured)
    {
        if (keys < 1 || keys > Pressured) throw new ArgumentOutOfRangeException(nameof(keys));
        var rng = new SplitMix64(seed);
        ulong h = 0xCBF29CE484222325UL;
        long lost = 0;
        int lastSuperseded = 0;
        Span<int> expected = stackalloc int[Pressured];
        Span<int> seen = stackalloc int[Pressured];
        Span<ArenaEntry> live = stackalloc ArenaEntry[ProtectedArena.Capacity];
        expected.Fill(-1);
        for (int i = 0; i < ops; i++)
        {
            int key = rng.NextInt(keys);
            int op = rng.NextInt(100);
            long r;
            if (op < 55)
            {
                int pick = rng.NextInt(20);
                var flags = pick == 0 ? EntryFlags.Protected : pick < 3 ? EntryFlags.Derived : pick < 5 ? EntryFlags.Filler : EntryFlags.None;
                int value = rng.NextInt(4);
                var put = arena.Put(key, value, flags);
                r = (long)put;
                if (put == PutResult.Superseded) lastSuperseded = key;
                if (flags == EntryFlags.Protected && put is PutResult.Inserted or PutResult.InsertedAfterEviction or PutResult.Superseded or PutResult.Hit)
                    expected[key] = value;
            }
            else if (op < 75) r = arena.TryGet(key, out int v) ? v + 10 : 0;
            else if (op < 83) r = (long)arena.TryRestore(rng.NextInt(2) == 0 ? lastSuperseded : key, TurnPhase.Startup) + 20;
            else if (op < 88) { arena.Seal(); r = 30; }
            else if (op < 93) r = (long)arena.Promote(key, out _) + 40;
            else if (op < 95) { arena.SetIdle(true); r = 50; }
            else
            {
                r = arena.Release(key) ? 60 : 61;
                expected[key] = -1;
            }
            if (arena.Poll()) r += 100;
            h = SyntheticPreview.Mix(h ^ (ulong)r ^ ((ulong)(uint)i << 32));

            // Every protected entry written must still be live, protected, with its value.
            seen.Fill(-1);
            int n = arena.CopyLive(live);
            for (int k = 0; k < n; k++)
                if (live[k].Header.ProtectedBit == 1) seen[live[k].Key] = live[k].Value;
            for (int k = 0; k < keys; k++)
            {
                if (expected[k] < 0 || seen[k] == expected[k]) continue;
                lost++;
                expected[k] = -1;
            }
        }
        return new Result(arena.Counters, h, ops, lost);
    }
}

[Trait("Brick", "W1B_TurnBuffer")]
public class LongRunTests
{
    [Fact]
    public void TheHotPathAllocatesNothingPerFrame()
    {
        var effects = new CountingEffects();
        var buffer = new TurnRingBuffer(TurnBufferOptions.Default, new SyntheticPreview(), effects);
        var arena = new ProtectedArena();
        var recognizer = WordListRecognizer.Default;
        string[] turns = { "Oh, actually, make that \"bob\"", "wait no, never email everyone", "uppercase \"x\"" };
        Span<TurnEvent> events = stackalloc TurnEvent[4];

        // Warm-up: every path once, so the JIT has compiled it.
        SyntheticDriver.Drive(new SyntheticTurns(1, 2_000, 4, 3), buffer, effects, events);
        ArenaStream.Run(arena, 1, 5_000);
        foreach (var t in turns) recognizer.Recognize(t);

        buffer.Reset();
        effects.Clear();
        arena.Reset();
        var stream = new SyntheticTurns(2, 20_000, 4, 3);
        var rng = new SplitMix64(3);
        int sum = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        var run = SyntheticDriver.Drive(stream, buffer, effects, events);
        for (int i = 0; i < 50_000; i++)
        {
            arena.Put(rng.NextInt(96), rng.NextInt(4), (EntryFlags)rng.NextInt(8));
            arena.TryGet(rng.NextInt(96), out int _);
            arena.TryRestore(rng.NextInt(96), TurnPhase.Startup);
            if (rng.NextInt(10) == 0) arena.Seal();
            arena.Poll();
            sum += (int)recognizer.Recognize(turns[i % turns.Length]).All;
        }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, bytes);
        Assert.True(run.Frames > 100_000, $"{run.Frames} frames");
        Assert.Equal(run.ExpectedCommits, run.Commits);
        Assert.True(sum > 0);

        // The control: the same measurement sees an allocation when there is one.
        before = GC.GetAllocatedBytesForCurrentThread();
        object boxed = run.Frames;
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before > 0 && boxed is int);
    }

    private static ulong Checksum(ulong seed)
    {
        var turns = SyntheticDriver.Run(seed, 50_000, TurnBufferOptions.Default);
        var serial = SyntheticDriver.Run(seed, 50_000, TurnBufferOptions.Default with { Mode = PreviewMode.Serial });
        var arena = ArenaStream.Run(new ProtectedArena(), seed, 50_000);
        Assert.Equal((0L, 0L, 0L), (turns.OutsideActive, serial.OutsideActive, arena.ProtectedLost));
        return SyntheticPreview.Mix(turns.Checksum ^ SyntheticPreview.Mix(serial.Checksum) ^ (arena.Checksum << 1) ^ (ulong)turns.Frames);
    }

    [Fact]
    public void ALongSeededRunGivesTheSameChecksumTwice()
    {
        ulong first = Checksum(20261223);
        Assert.Equal(first, Checksum(20261223));
        Assert.NotEqual(first, Checksum(20261224));   // the control: the checksum does see a different run
    }

    [Fact]
    public void TheArenaStreamLosesNoProtectedEntry()
    {
        var result = ArenaStream.Run(new ProtectedArena(), 5, 50_000);
        Assert.Equal(0, result.ProtectedLost);
        var c = result.Counters;
        Assert.True(c.Evicted > 0 && c.RefusedProtected > 0 && c.Wakes > 0 && c.Superseded > 0 && c.Restored > 0, $"{c}");
        var calm = ArenaStream.Run(new ProtectedArena(), 5, 50_000, ArenaStream.Unpressured).Counters;
        Assert.True(calm.Evicted == 0 && calm.Wakes > 0 && calm.Wakes < 50_000, $"{calm}");
    }
}

/// <summary>
/// Run 1's measurement (results/turnbuffer_run1.md). The gate checks that the measurement stream commits alike in both
/// modes; with DORYN_PH_W1B_REPORT set to a path, it also times the modes, reads the recognizer over Pass 2's training and
/// validation requests (through PhData) and writes the report there. Nothing in the report is asserted beyond that.
/// </summary>
[Trait("Brick", "W1B_TurnBuffer")]
public class Run1Tests
{
    public const ulong Seed = 20261223;
    public const int Turns = 10_000;
    public const string ReportVariable = "DORYN_PH_W1B_REPORT";

    private static TurnBufferOptions Options(PreviewMode mode) => new(4, 3, mode);

    [Fact]
    public void TheMeasurementStreamCommitsAlikeInBothModes()
    {
        var serial = SyntheticDriver.Run(Seed, Turns, Options(PreviewMode.Serial));
        var spec = SyntheticDriver.Run(Seed, Turns, Options(PreviewMode.Speculative));
        Assert.Equal(serial.ExpectedCommits, serial.Commits);
        Assert.Equal((serial.Commits, serial.Checksum, serial.Frames), (spec.Commits, spec.Checksum, spec.Frames));
        Assert.Equal((0L, 0L), (serial.OutsideActive, spec.OutsideActive));

        string? path = Environment.GetEnvironmentVariable(ReportVariable);
        if (string.IsNullOrEmpty(path)) return;
        File.WriteAllText(path, Compose(serial, spec));
    }

    private static string F(double x, int digits) => x.ToString("F" + digits, CultureInfo.InvariantCulture);

    private static string N(long x) => x.ToString("N0", CultureInfo.InvariantCulture);

    private static string Pct(long part, long whole) => whole == 0 ? "n/a" : F(100.0 * part / whole, 1) + "%";

    private static string Compose(SyntheticRun serial, SyntheticRun spec)
    {
        var sb = new StringBuilder();
        string commit = Environment.GetEnvironmentVariable("DORYN_PH_W1B_COMMIT") ?? "(not given)";
        sb.AppendLine("# W1B_TurnBuffer, run 1: preview work in Serial and Speculative mode");
        sb.AppendLine();
        sb.AppendLine($"Measured on {DateTime.UtcNow:yyyy-MM-dd} (UTC) at commit `{commit}`, by `Run1Tests.TheMeasurementStreamCommitsAlikeInBothModes`");
        sb.AppendLine($"with `{ReportVariable}` set. Experimental (`ph/`): no model, no training, nothing examined or shipped. Pass 2's held-out");
        sb.AppendLine("split was not read; the recognizer's counts read training and validation only, through `PhData`.");
        sb.AppendLine();

        var stream = new SyntheticTurns(Seed, Turns, 4, 3);
        Span<TurnEvent> scratch = stackalloc TurnEvent[4];
        while (!stream.Done) stream.Next(scratch);
        sb.AppendLine("## 1. The stream");
        sb.AppendLine();
        sb.AppendLine($"`SyntheticTurns(seed {Seed}, {N(Turns)} turns, cancel window 4 frames, Hitstop 3 frames)`, through");
        sb.AppendLine("`TurnRingBuffer` with `SyntheticPreview` (1 to 4 units of work a preview, by command id) and `CountingEffects`.");
        sb.AppendLine("Command ids 1 to 48, scopes 0 to 3. Each turn is one case, drawn with the shares below; a perturbation inside");
        sb.AppendLine("the window lands 1 to 3 frames after the command; turns are separated by 1 to 4 idle frames after the last");
        sb.AppendLine($"one settles, so they don't interact. {N(spec.Frames)} frames in all.");
        sb.AppendLine();
        sb.AppendLine("| Case | Share drawn from | Turns drawn | Commits a correct buffer makes |");
        sb.AppendLine("|---|---|---|---|");
        (SyntheticCase Case, string Share, string Commits)[] cases =
        [
            (SyntheticCase.Plain, "30%", "1"), (SyntheticCase.Correction, "20%", "1 (the correction)"),
            (SyntheticCase.Negation, "10%", "0"), (SyntheticCase.Cancel, "5%", "0"), (SyntheticCase.GuardFail, "5%", "0"),
            (SyntheticCase.Supersede, "5%", "1 (the second)"), (SyntheticCase.EscalateApproved, "7%", "1, after the approval"),
            (SyntheticCase.EscalateCancelled, "3%", "0"), (SyntheticCase.DuplicateInHitstop, "10%", "1"),
            (SyntheticCase.DuplicateInStartup, "5%", "1"),
        ];
        foreach (var (c, share, commits) in cases) sb.AppendLine($"| {c} | {share} | {N(stream.Count(c))} | {commits} |");
        sb.AppendLine();

        sb.AppendLine("## 2. Preview work by mode");
        sb.AppendLine();
        sb.AppendLine("Discarded work is the preview units thrown away when a rollback (a correction, a cancel, a negation, a guard");
        sb.AppendLine("failure or a superseding command after a preview) or a drop discarded a preview; the share is discarded units over");
        sb.AppendLine("all preview units. Commit-frame units are preview units run in the frame that commits (on the commit's own path).");
        sb.AppendLine();
        sb.AppendLine("| | Serial | Speculative |");
        sb.AppendLine("|---|---|---|");
        void Row(string name, Func<SyntheticRun, string> value) => sb.AppendLine($"| {name} | {value(serial)} | {value(spec)} |");
        Row("Commits (expected)", r => $"{N(r.Commits)} ({N(r.ExpectedCommits)})");
        Row("Side effects outside Active", r => N(r.OutsideActive));
        Row("Previews run", r => N(r.Counters.Previews));
        Row("Preview units", r => N(r.Counters.PreviewUnits));
        Row("Discarded units", r => N(r.Counters.DiscardedUnits));
        Row("**Discarded share**", r => $"**{Pct(r.Counters.DiscardedUnits, r.Counters.PreviewUnits)}** ({N(r.Counters.DiscardedUnits)} of {N(r.Counters.PreviewUnits)})");
        Row("Rollbacks (events re-simulated)", r => $"{N(r.Counters.Rollbacks)} ({N(r.Counters.Replayed)})");
        Row("Commit-frame units", r => $"{N(r.Counters.CommitFrameUnits)} of {N(r.Counters.PreviewUnits)}");
        Row("Commit checksum", r => $"`{r.Checksum:x16}`");
        sb.AppendLine();
        sb.AppendLine("Both modes commit the same commands, with the same previews, in the same frames (the test asserts it). The");
        sb.AppendLine("shares are properties of this synthetic stream, whose perturbation rates were chosen, not observed: they say how");
        sb.AppendLine("the two modes trade work for latency on it, not what a conversation would cost. The earlier prototype's");
        sb.AppendLine("48-58% is its own number, not a target here.");
        sb.AppendLine();

        sb.AppendLine("## 3. Time (PROXY_WALL_CPU)");
        sb.AppendLine();
        sb.AppendLine("Wall-clock milliseconds for the whole stream, measured with `Stopwatch` in the xunit process on a shared 4-core");
        sb.AppendLine("container where other agents' builds may have been running: a proxy for CPU cost, three repetitions interleaved Serial, Speculative, after");
        sb.AppendLine("one unreported warm-up of each. Not asserted anywhere.");
        sb.AppendLine();
        var times = new double[2, 3];
        SyntheticDriver.Run(Seed, Turns, Options(PreviewMode.Serial));
        SyntheticDriver.Run(Seed, Turns, Options(PreviewMode.Speculative));
        for (int rep = 0; rep < 3; rep++)
        {
            for (int m = 0; m < 2; m++)
            {
                var sw = Stopwatch.StartNew();
                SyntheticDriver.Run(Seed, Turns, Options(m == 0 ? PreviewMode.Serial : PreviewMode.Speculative));
                times[m, rep] = sw.Elapsed.TotalMilliseconds;
            }
        }
        sb.AppendLine("| Mode | Rep 1 | Rep 2 | Rep 3 |");
        sb.AppendLine("|---|---|---|---|");
        for (int m = 0; m < 2; m++)
            sb.AppendLine($"| {(m == 0 ? "Serial" : "Speculative")} | {F(times[m, 0], 2)} ms | {F(times[m, 1], 2)} ms | {F(times[m, 2], 2)} ms |");
        sb.AppendLine();

        sb.AppendLine("## 4. The default recognizer on Pass 2's requests");
        sb.AppendLine();
        sb.AppendLine("`WordListRecognizer.Default` over every request of Pass 2's training and validation splits, in request view 0");
        sb.AppendLine("(the raw request), through `PhData`. Each request is a single turn with nothing pending, so a primary Negation,");
        sb.AppendLine("Cancel or Correction is a false drop (a host that pushed it would drop a valid request), and a primary Escalation");
        sb.AppendLine("a false hold (it would ask for an approval: safe, but a question too many). PR_NOTES.md registered the reading");
        sb.AppendLine("before this run: W2A may use the default lists unchanged only if false drops are 0 on both splits.");
        sb.AppendLine();
        var data = PhData.Load();
        sb.AppendLine("| Split | Category | Requests | Negation | Correction | Cancel | Escalation | None |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        long drops = 0;
        var dropIds = new List<string>();
        foreach (var (name, examples) in new[] { ("training", data.Train), ("validation", data.Validation) })
        {
            foreach (var category in new[] { Category.P, Category.U, Category.O, Category.K })
            {
                long n = 0, neg = 0, cor = 0, can = 0, esc = 0, none = 0;
                foreach (var e in examples)
                {
                    if (e.Category != category) continue;
                    n++;
                    var primary = WordListRecognizer.Default.Recognize(e.Request).Primary;
                    if (primary is TurnIntents.Negation or TurnIntents.Correction or TurnIntents.Cancel) dropIds.Add($"`{e.Id}` ({name}, {primary})");
                    switch (primary)
                    {
                        case TurnIntents.Negation: neg++; break;
                        case TurnIntents.Correction: cor++; break;
                        case TurnIntents.Cancel: can++; break;
                        case TurnIntents.Escalation: esc++; break;
                        default: none++; break;
                    }
                }
                drops += neg + cor + can;
                sb.AppendLine($"| {name} | {category} | {N(n)} | {N(neg)} | {N(cor)} | {N(can)} | {N(esc)} | {N(none)} |");
            }
        }
        sb.AppendLine();
        sb.AppendLine($"False drops on both splits together: **{N(drops)}** of {N(data.Train.Count + data.Validation.Count)} requests.");
        sb.AppendLine(drops == 0
            ? "The registered bar (0) is met: W2A may use the default lists unchanged on these phrasings."
            : "The registered bar (0) is not met: W2A may not use `TurnLexicon.Default` unchanged.");
        if (dropIds.Count > 0)
            sb.AppendLine($"The false drops by example id: {string.Join(", ", dropIds.Take(20))}{(dropIds.Count > 20 ? ", ..." : "")}.");
        sb.AppendLine("These counts describe word lists over a generated, closed set of phrasings; they say nothing about phrasings");
        sb.AppendLine("outside Pass 2's lexicon and fragments.");
        sb.AppendLine();

        sb.AppendLine("## 5. The arena on a seeded operation stream");
        sb.AppendLine();
        const int ops = 200_000;
        var hard = ArenaStream.Run(new ProtectedArena(), Seed, ops, ArenaStream.Pressured);
        var calm = ArenaStream.Run(new ProtectedArena(), Seed, ops, ArenaStream.Unpressured);
        sb.AppendLine($"`ArenaStream.Run(seed {Seed}, {N(ops)} operations)`, once on keys 0 to 95 (more keys than the 64 slots: under");
        sb.AppendLine("pressure) and once on keys 0 to 15 (the load never reaches 80%). 55% writes (5% of them protected, 10% derived,");
        sb.AppendLine("10% filler), 20% reads, 8% restores in Startup (half of them of the last key superseded), 5% seals, 5% promotions,");
        sb.AppendLine("2% idle flags, 5% releases (protected or not: the host's explicit act), and a poll after each.");
        sb.AppendLine();
        sb.AppendLine("| | 96 keys | 16 keys |");
        sb.AppendLine("|---|---|---|");
        void Arena(string name, Func<ArenaStream.Result, string> value) => sb.AppendLine($"| {name} | {value(hard)} | {value(calm)} |");
        Arena("Protected entries lost without a release", r => N(r.ProtectedLost));
        Arena($"Trigger wakes (of {N(ops)} polls)", r => $"{N(r.Counters.Wakes)} ({Pct(r.Counters.Wakes, ops)})");
        Arena("Inserted / hits / superseded", r => $"{N(r.Counters.Inserted)} / {N(r.Counters.Hits)} / {N(r.Counters.Superseded)}");
        Arena("Evicted / refused as protected / refused full", r => $"{N(r.Counters.Evicted)} / {N(r.Counters.RefusedProtected)} / {N(r.Counters.RefusedFull)}");
        Arena("Restored / purged / dropped from the quarantine ring", r => $"{N(r.Counters.Restored)} / {N(r.Counters.Purged)} / {N(r.Counters.QuarantineDropped)}");
        Arena("Promotions accepted / refused", r => $"{N(r.Counters.PromotionsAccepted)} / {N(r.Counters.PromotionsRefused)}");
        Arena("Releases", r => N(r.Counters.Released));
        sb.AppendLine();
        sb.AppendLine("A wake digests: it evicts unprotected entries until the load is below 80%, so under pressure the trigger wakes");
        sb.AppendLine("again once the load climbs back to 52 (or for two superseded keys, or the idle flag). On 16 keys the load never");
        sb.AppendLine("reaches 52, so every wake there is for superseded keys or the idle flag.");
        sb.AppendLine();
        sb.AppendLine("## 6. What this does not show");
        sb.AppendLine();
        sb.AppendLine("- Nothing about a model: the buffer and the arena run no model, and no request here reached the engine.");
        sb.AppendLine("- The discarded share is a function of the synthetic stream's chosen rates; another stream gives another share.");
        sb.AppendLine("- The times are wall time on a shared machine (PROXY_WALL_CPU), three repetitions; they rank nothing.");
        sb.AppendLine("- The recognizer's counts cover Pass 2's generated phrasings only; real turns will hold idioms the lists miss.");
        return sb.ToString();
    }
}
