using System.Globalization;
using System.Text;
using Doryn.Automation.Planning;
using Doryn.IO;
using Doryn.PostHorizon.W0_Seam;
using Doryn.Training;

namespace Doryn.PostHorizon.W1D_LossMask;

/// <summary>One view's and one category's counts over a split (A0's sequences: no trace).</summary>
/// <param name="Outputs">Gold outputs.</param>
/// <param name="OutputBytes">Their UTF-8 bytes: the scored output bytes, since <see cref="TrainingSequence.Build"/> scores every one.</param>
/// <param name="Masked">Bytes the mask drops: forced at the decoder's budget.</param>
/// <param name="ForcedUnbounded">Bytes the grammar forces with no budget at all (B-16's definition, <c>Only(int.MaxValue)</c>).</param>
/// <param name="Agree">Bytes where the builder and the decoder's replay (<see cref="DecoderReplay"/>) mark the same.</param>
/// <param name="OutputsAgreeing">Outputs whose every byte agrees.</param>
/// <param name="Unsafe">Sequences whose mask <see cref="LossMaskIntegrity"/> refuses.</param>
/// <param name="ScoredPositions">Positions <see cref="TrainingSequence.Build"/> scores: the output bytes and &lt;|eos|&gt;.</param>
/// <param name="MaskedPositions">Positions the mask scores.</param>
/// <param name="Shares">Each output's share of masked bytes, for the median.</param>
public sealed record MaskCounts(int Outputs, long OutputBytes, long Masked, long ForcedUnbounded, long Agree, int OutputsAgreeing, int Unsafe,
                                long ScoredPositions, long MaskedPositions, IReadOnlyList<double> Shares)
{
    public static MaskCounts Empty { get; } = new(0, 0, 0, 0, 0, 0, 0, 0, 0, []);

    public MaskCounts Add(MaskCounts o) => new(Outputs + o.Outputs, OutputBytes + o.OutputBytes, Masked + o.Masked, ForcedUnbounded + o.ForcedUnbounded,
                                              Agree + o.Agree, OutputsAgreeing + o.OutputsAgreeing, Unsafe + o.Unsafe,
                                              ScoredPositions + o.ScoredPositions, MaskedPositions + o.MaskedPositions, [.. Shares, .. o.Shares]);

    /// <summary>The median of the per-output shares (the mean of the middle two for an even count).</summary>
    public double MedianShare()
    {
        if (Shares.Count == 0) return double.NaN;
        var sorted = Shares.Order().ToArray();
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }
}

/// <summary>
/// EXPERIMENTAL (ph/README.md). The schema-forced loss mask measured over Pass 2's validation split in the request
/// views asked: how many scored output bytes it drops, by category, beside the bytes the grammar forces with no budget
/// and the agreement with the decoder's replay. A dated measurement of gold data, not of any model.
/// </summary>
public sealed class LossMaskMeasurement
{
    public static readonly Category[] Categories = [Category.P, Category.U, Category.O, Category.K];

    private LossMaskMeasurement(IReadOnlyDictionary<(int View, Category Category), MaskCounts> counts, IReadOnlyList<int> views) =>
        (Counts, Views) = (counts, views);

    public IReadOnlyDictionary<(int View, Category Category), MaskCounts> Counts { get; }
    public IReadOnlyList<int> Views { get; }

    public MaskCounts Total(int view) => Categories.Aggregate(MaskCounts.Empty, (sum, c) => sum.Add(Counts[(view, c)]));

    /// <summary>One example's counts in one view: A0's sequence, the mask, the unbounded forced bytes, the replay.</summary>
    public static MaskCounts One(PhData data, Example generated, int view)
    {
        var example = data.InView(generated, view);
        var requestView = RequestView.Of(generated.Request, view);
        var built = TrainingPlan.Sequence(Arm.A0, 0, example);
        var forced = SchemaForcedMaskBuilder.ForcedBytes(example.Output, requestView);
        var scored = SchemaForcedMaskBuilder.Scored(built, forced);
        var unbounded = SchemaForcedMaskBuilder.ForcedBytes(example.Output, requestView, int.MaxValue);
        var replay = DecoderReplay.Forced(example.Output, requestView, SchemaForcedMaskBuilder.DecoderBudget);
        int bytes = forced.Length, masked = forced.Count(f => f), agree = 0;
        for (int i = 0; i < bytes; i++) if (forced[i] == replay[i]) agree++;
        bool safe = LossMaskIntegrity.Problems(built, scored, example.Output, requestView).Count == 0;
        return new MaskCounts(1, bytes, masked, unbounded.Count(f => f), agree, agree == bytes ? 1 : 0, safe ? 0 : 1,
                              built.ScoredCount, scored.Count(s => s), [bytes == 0 ? 0 : (double)masked / bytes]);
    }

    /// <summary>Every validation example in every view asked, in the split's order.</summary>
    public static LossMaskMeasurement Of(PhData data, IReadOnlyList<int> views)
    {
        var counts = new Dictionary<(int, Category), MaskCounts>();
        foreach (int view in views)
        {
            foreach (var c in Categories) counts[(view, c)] = MaskCounts.Empty;
            foreach (var e in data.Validation) counts[(view, e.Category)] = counts[(view, e.Category)].Add(One(data, e, view));
        }
        return new LossMaskMeasurement(counts, views);
    }

    private static string Pct(long part, long whole) => whole == 0 ? "n/a" : (100.0 * part / whole).ToString("F1", CultureInfo.InvariantCulture) + "%";

    private static string Pct(double share) => double.IsNaN(share) ? "n/a" : (100.0 * share).ToString("F1", CultureInfo.InvariantCulture) + "%";

    private static string N(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>The measurement as Markdown tables, one a view, dated <paramref name="date"/> by the caller.</summary>
    public string ToMarkdown(string date)
    {
        var sb = new StringBuilder();
        foreach (int view in Views)
        {
            sb.Append(CultureInfo.InvariantCulture, $"### Request view {view} ({date}, Pass 2 validation, A0's sequences)\n\n");
            sb.Append("| Category | Outputs | Scored output bytes | Masked out | Share | Median per output | Forced, no budget | Agree with the decoder's replay | Integrity refusals | A0 scored positions: Build → mask |\n");
            sb.Append("|---|---:|---:|---:|---:|---:|---:|---:|---:|---|\n");
            foreach (var (name, k) in Categories.Select(c => (c.ToString(), Counts[(view, c)])).Append(("Total", Total(view))))
                sb.Append(CultureInfo.InvariantCulture,
                    $"| {name} | {N(k.Outputs)} | {N(k.OutputBytes)} | {N(k.Masked)} | {Pct(k.Masked, k.OutputBytes)} | {Pct(k.MedianShare())} | {N(k.ForcedUnbounded)} ({Pct(k.ForcedUnbounded, k.OutputBytes)}) | {N(k.Agree)} of {N(k.OutputBytes)} bytes, {N(k.OutputsAgreeing)} of {N(k.Outputs)} outputs | {N(k.Unsafe)} | {N(k.ScoredPositions)} → {N(k.MaskedPositions)} ({Pct(k.ScoredPositions - k.MaskedPositions, k.ScoredPositions)} dropped) |\n");
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>Writes <paramref name="text"/> to <paramref name="path"/> through <see cref="AtomicFile"/>.</summary>
    public static void Write(string path, string text) => AtomicFile.WriteText(path, text);
}
