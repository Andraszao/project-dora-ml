using Doryn.Tensors;

namespace Doryn.Training;

/// <summary>What one batch cost, summed in sample order.</summary>
public readonly record struct BatchLoss(double TokenLoss, double HaltLoss, double Total, int ScoredTokens, int CorrectTokens, int HaltTargets,
                                        int HaltPositives, int Samples);

/// <summary>
/// One batch's gradient (PATHWAY §5, "Determinism"). Each sample's gradient goes into its own buffer; up to
/// <see cref="Threads"/> samples run at once, each on its own <see cref="ModelGradient"/>. The buffers are added into
/// the sum in sample order, then the sum is scaled by 1/B. Threads only change which buffer a sample borrows, never the
/// order of any addition, so a batch gives the same bits on 1, 2 or 4 threads.
/// </summary>
public sealed class GradientBatch
{
    private readonly ModelGradient[] _workers;
    private readonly float[][] _buffers;

    public GradientBatch(TrainableModel model, int threads, float haltLambda)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(threads, 1);
        Model = model;
        Threads = threads;
        _workers = Enumerable.Range(0, threads).Select(_ => new ModelGradient(model, haltLambda)).ToArray();
        _buffers = Enumerable.Range(0, threads).Select(_ => new float[model.Layout.Count]).ToArray();
    }

    public TrainableModel Model { get; }
    public int Threads { get; }

    /// <summary>Writes (1/B)·Σ gradients into <paramref name="gradient"/>, summed in sample order, and returns the mean losses.</summary>
    public BatchLoss Compute(IReadOnlyList<TrainingSequence> batch, float[] gradient)
    {
        if (batch.Count == 0) throw new ArgumentException("an empty batch");
        if (gradient.Length != Model.Layout.Count) throw new ArgumentException("gradient buffer length");
        Array.Clear(gradient);
        var losses = new SampleLoss[batch.Count];
        for (int start = 0; start < batch.Count; start += Threads)
        {
            int count = Math.Min(Threads, batch.Count - start);
            if (count == 1) Run(0, start);
            else Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = count }, k => Run(k, start + k));
            for (int k = 0; k < count; k++) Lanes.Add(_buffers[k], gradient);           // sample order
        }
        float scale = 1f / batch.Count;
        for (int i = 0; i < gradient.Length; i++) gradient[i] *= scale;

        double token = 0, halt = 0, total = 0;
        int scored = 0, correct = 0, targets = 0, positives = 0;
        foreach (var l in losses)
        {
            token += l.TokenLoss;
            halt += l.HaltLoss;
            total += l.Total;
            scored += l.ScoredTokens;
            correct += l.CorrectTokens;
            targets += l.HaltTargets;
            positives += l.HaltPositives;
        }
        int b = batch.Count;
        return new BatchLoss(token / b, halt / b, total / b, scored, correct, targets, positives, b);

        void Run(int worker, int sample)
        {
            Array.Clear(_buffers[worker]);
            losses[sample] = _workers[worker].Run(batch[sample], _buffers[worker]);
        }
    }

    /// <summary>The mean loss over sequences without a gradient (validation loss), in sample order.</summary>
    public BatchLoss Evaluate(IReadOnlyList<TrainingSequence> sequences)
    {
        var losses = new SampleLoss[sequences.Count];
        Parallel.For(0, Threads, new ParallelOptions { MaxDegreeOfParallelism = Threads }, w =>
        {
            for (int i = w; i < sequences.Count; i += Threads) losses[i] = _workers[w].Run(sequences[i], Span<float>.Empty);
        });
        double token = 0, halt = 0, total = 0;
        int scored = 0, correct = 0, targets = 0, positives = 0;
        foreach (var l in losses)
        {
            token += l.TokenLoss;
            halt += l.HaltLoss;
            total += l.Total;
            scored += l.ScoredTokens;
            correct += l.CorrectTokens;
            targets += l.HaltTargets;
            positives += l.HaltPositives;
        }
        int n = Math.Max(1, sequences.Count);
        return new BatchLoss(token / n, halt / n, total / n, scored, correct, targets, positives, sequences.Count);
    }
}
