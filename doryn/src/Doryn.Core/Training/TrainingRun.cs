using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Json;
using Doryn.IO;
using Doryn.Model;
using Doryn.Weights;

namespace Doryn.Training;

/// <summary>
/// One arm and seed's run in its own directory (PATHWAY.md §5; T2b). <see cref="Open"/> resumes from the directory's
/// checkpoint when there is one, so a run stopped by a restart continues where its last save left it, bit for bit
/// (gate 6). The run exports the raw and averaged weights as Q8_0 <c>.dwt</c> files at <see cref="CheckpointSchedule"/>'s
/// steps, measures the F32 validation loss on a fixed sample there, and saves its state (<see cref="TrainingCheckpoint"/>,
/// then the step log and the curve) every few steps and at every export. Everything goes through <see cref="AtomicFile"/>.
/// A schedule other than the fractional one (<see cref="TrainingSchedule"/>) exports at its own steps and keeps the
/// trainer's state after each of its <see cref="TrainingPlan.KeptSteps"/> in a file of its own, <see cref="KeptFile"/>,
/// written before the run's checkpoint and never overwritten.
/// </summary>
public sealed class TrainingRun
{
    public const string CheckpointFile = "checkpoint.bin";
    public const string HistoryFile = "history.json";
    public const string SummaryFile = "summary.json";

    /// <summary>The file that keeps the trainer's state after <paramref name="step"/> steps: <c>checkpoint-01820.bin</c>.</summary>
    public static string KeptFile(long step) => $"checkpoint-{step:D5}.bin";

    private readonly JsonArray _steps;
    private readonly JsonArray _curve;
    private readonly JsonArray _resumes;

    private TrainingRun(string directory, Trainer trainer, JsonArray steps, JsonArray curve, JsonArray resumes)
    {
        Directory = directory;
        Trainer = trainer;
        _steps = steps;
        _curve = curve;
        _resumes = resumes;
    }

    /// <summary>The run's directory.</summary>
    public string Directory { get; }

    /// <summary>The trainer, at the step the run has reached.</summary>
    public Trainer Trainer { get; }

    /// <summary>The steps this run resumed at, oldest first (opening a finished run resumes nothing).</summary>
    public IReadOnlyList<long> Resumes => [.. _resumes.Select(r => r!["step"]!.GetValue<long>())];

    /// <summary>
    /// The run in <paramref name="directory"/>: resumed from its checkpoint when there is one, else a fresh trainer. A
    /// checkpoint whose settings or config differ from the ones given is refused, never continued under other settings.
    /// The step log and the curve are kept up to the checkpoint's step; entries a crash left past it are dropped,
    /// since the resumed run takes those steps again.
    /// </summary>
    /// <exception cref="InvalidDataException">The checkpoint is of another run, or unreadable.</exception>
    public static TrainingRun Open(string directory, ModelConfig config, TrainerOptions options, IReadOnlyList<Example> train)
    {
        System.IO.Directory.CreateDirectory(directory);
        config = config with { WeightType = WeightDType.F32 };
        string checkpoint = Path.Combine(directory, CheckpointFile);
        if (!File.Exists(checkpoint)) return new(directory, new Trainer(config, options, train), [], [], []);

        var trainer = TrainingCheckpoint.Read(checkpoint, train, options.Threads);
        if (trainer.Options != options)
            throw new InvalidDataException($"{checkpoint} is {Describe(trainer.Options)}; asked for {Describe(options)}");
        if (trainer.Model.Config != config) throw new InvalidDataException($"{checkpoint} has another model config");
        foreach (long kept in TrainingPlan.KeptSteps(options.Schedule).Where(k => k <= trainer.Step))
            if (!File.Exists(Path.Combine(directory, KeptFile(kept))))
                throw new InvalidDataException($"{checkpoint} is at step {trainer.Step}, and the state kept at step {kept} ({KeptFile(kept)}) is missing");
        JsonArray steps = [], curve = [], resumes = [];
        string historyPath = Path.Combine(directory, HistoryFile);
        if (File.Exists(historyPath))
        {
            var history = JsonValues.Parse(File.ReadAllText(historyPath, Encoding.UTF8))!;
            JsonArray Keep(string name, Func<long, bool> keep) =>
                [.. history[name]!.AsArray().Where(p => keep(p!["step"]!.GetValue<long>())).Select(p => p!.DeepClone())];
            steps = Keep("steps", s => s < trainer.Step);
            curve = Keep("curve", s => s <= trainer.Step);
            resumes = Keep("resumes", s => s <= trainer.Step);
        }
        if (!trainer.Finished) resumes.Add(new JsonObject { ["step"] = trainer.Step });
        return new(directory, trainer, steps, curve, resumes);
    }

    private static string Describe(TrainerOptions o) =>
        $"{TrainingPlan.Name(o.Arm)} seed {o.Seed}, {o.Steps} steps of {o.BatchSize} ({TrainingPlan.Name(o.Schedule)} schedule), λ {o.HaltLambda}, d {o.AverageDecay}, manifest {o.Manifest}";

    /// <summary>
    /// Trains until the run is finished, <paramref name="maxSteps"/> steps are taken in this call, or
    /// <paramref name="maxSeconds"/> of training pass (0: no limit), then saves.
    /// </summary>
    /// <param name="sample">The validation examples whose F32 loss is the curve.</param>
    /// <param name="exports">The fractional schedule's exports over the whole run: ⌊N·i/exports⌋ (at most N). Another
    /// schedule exports at its own steps (<see cref="CheckpointSchedule.Steps(TrainingSchedule, long, int)"/>).</param>
    /// <param name="saveEvery">Steps between saves; every export saves too.</param>
    /// <param name="evalEvery">Steps between extra curve points (0: only at step 0 and at the exports).</param>
    public void Run(IReadOnlyList<Example> sample, int exports = CheckpointSchedule.Exports, int saveEvery = 10, int evalEvery = 0,
                    long maxSteps = long.MaxValue, double maxSeconds = 0, TextWriter? log = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(saveEvery, 1);
        long n = Trainer.Options.Steps;
        var at = CheckpointSchedule.Steps(Trainer.Options.Schedule, n, exports);
        if (Trainer.Step == 0 && !_curve.Any(p => p!["step"]!.GetValue<long>() == 0))
        {
            Curve(sample, log);
            Save();
        }
        long taken = 0;
        double seconds = 0;
        bool saved = true;
        while (!Trainer.Finished && taken < maxSteps && (maxSeconds == 0 || seconds < maxSeconds))
        {
            var r = Trainer.TrainStep();
            taken++;
            seconds += r.Seconds;
            var entry = new JsonObject
            {
                ["step"] = r.Step, ["stage"] = r.Stage, ["lr"] = r.LearningRate, ["token_loss"] = Round(r.Loss.TokenLoss, 5),
                ["halt_loss"] = Round(r.Loss.HaltLoss, 5), ["halt_positives"] = r.Loss.HaltPositives, ["halt_targets"] = r.Loss.HaltTargets,
                ["grad_norm"] = Round(r.GradientNorm, 4), ["seconds"] = Round(r.Seconds, 3), ["tokens"] = r.Tokens,
            };
            // A2-O's reset is a deliberate shock (PATHWAY §12): the steps that took one say so; no other step has the key.
            if (r.OptimizerReset) entry["optimizer_reset"] = true;
            _steps.Add(entry);
            log?.WriteLine($"step {Trainer.Step}/{n}: loss {r.Loss.TokenLoss:F4}, stage {r.Stage}, lr {r.LearningRate:G4}, {r.Seconds:F2} s"
                           + (r.OptimizerReset ? ", Adam reset" : ""));
            bool export = Array.IndexOf(at, Trainer.Step) >= 0;
            if (export) Export(log);
            if (export || (evalEvery > 0 && Trainer.Step % evalEvery == 0)) Curve(sample, log);
            saved = export || Trainer.Step % saveEvery == 0;
            if (saved) Save();
        }
        if (!saved) Save();
        WriteJson(Path.Combine(Directory, SummaryFile), Summary(sample.Count));
    }

    /// <summary>Writes the raw and averaged weights at the current step.</summary>
    private void Export(TextWriter? log)
    {
        foreach (bool averaged in new[] { false, true })
        {
            var model = averaged ? Trainer.AveragedModel() : Trainer.Model;
            string path = Path.Combine(Directory, CheckpointSchedule.Name(Trainer.Step, averaged) + ".dwt");
            WeightFileWriter.Write(model.ToWeights(WeightDType.Q8_0, Trainer.Provenance(averaged), trained: true), path);
            log?.WriteLine($"exported {path}");
        }
    }

    /// <summary>The F32 loss on the validation sample, decoded as the stage of the last step taken.</summary>
    private void Curve(IReadOnlyList<Example> sample, TextWriter? log)
    {
        var arm = Trainer.Options.Arm;
        int stage = CheckpointSchedule.Stage(Trainer.Options.Schedule, arm, Trainer.Step, Trainer.Options.Steps);
        var batch = new GradientBatch(Trainer.Model, Trainer.Options.Threads, Trainer.Options.HaltLambda);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (sample.FirstOrDefault(e => e.View != Trainer.Model.Config.RequestView) is { } other)
            throw new ArgumentException($"the model reads request view {Trainer.Model.Config.RequestView}, and {other.Id} is in view {other.View}", nameof(sample));
        var loss = batch.Evaluate([.. sample.Select(e => TrainingPlan.Sequence(arm, stage, e))]);
        var point = new JsonObject
        {
            ["step"] = Trainer.Step,
            ["stage"] = stage,
            ["train_seconds"] = Round(TrainSeconds),
            ["validation_token_loss"] = Round(loss.TokenLoss, 5),
            ["validation_halt_loss"] = Round(loss.HaltLoss, 5),
            ["validation_token_accuracy"] = Round((double)loss.CorrectTokens / Math.Max(1, loss.ScoredTokens), 5),
            ["validation_halt_positives"] = loss.HaltPositives,
            ["validation_halt_targets"] = loss.HaltTargets,
            ["eval_seconds"] = Round(clock.Elapsed.TotalSeconds),
        };
        _curve.Add(point);
        log?.WriteLine($"step {Trainer.Step}: validation loss {loss.TokenLoss:F4}, token accuracy {point["validation_token_accuracy"]}");
    }

    /// <summary>
    /// A kept state first (at a kept step), then the step log and the curve, then the checkpoint: a log never lags its
    /// checkpoint, and no checkpoint passes a kept step whose state isn't kept. A kept file that exists already is never
    /// overwritten; a run that takes the step again must have written the same bytes.
    /// </summary>
    private void Save()
    {
        if (TrainingPlan.KeptSteps(Trainer.Options.Schedule).Contains(Trainer.Step))
        {
            string kept = Path.Combine(Directory, KeptFile(Trainer.Step));
            var bytes = TrainingCheckpoint.Serialize(Trainer);
            if (!File.Exists(kept)) AtomicFile.Write(kept, bytes);
            else if (!File.ReadAllBytes(kept).AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException($"{kept} holds another state of step {Trainer.Step}; a kept state is never overwritten");
        }
        WriteJson(Path.Combine(Directory, HistoryFile), new JsonObject
        {
            ["steps"] = _steps.DeepClone(), ["curve"] = _curve.DeepClone(), ["resumes"] = _resumes.DeepClone(),
        });
        TrainingCheckpoint.Write(Trainer, Path.Combine(Directory, CheckpointFile));
    }

    private double TrainSeconds => _steps.Sum(s => s!["seconds"]!.GetValue<double>());

    /// <summary>The run so far: settings, the weights' hash, time and tokens over every step taken (across resumes), the curve.</summary>
    public JsonObject Summary(int validationSample)
    {
        var o = Trainer.Options;
        var times = _steps.Select(s => s!["seconds"]!.GetValue<double>()).Order().ToList();
        double median = times.Count == 0 ? 0 : times.Count % 2 == 1 ? times[times.Count / 2] : (times[times.Count / 2 - 1] + times[times.Count / 2]) / 2;
        double trained = times.Sum();
        long tokens = _steps.Sum(s => (long)s!["tokens"]!.GetValue<int>());
        var summary = new JsonObject
        {
            ["arm"] = TrainingPlan.Name(o.Arm),
            ["seed"] = o.Seed,
            ["planned_steps"] = o.Steps,
            ["steps_taken"] = Trainer.Step,
            ["finished"] = Trainer.Finished,
            ["threads"] = o.Threads,
            ["batch"] = o.BatchSize,
            ["data_manifest"] = o.Manifest,
            ["relative_convergence"] = Trainer.Model.Config.RelativeConvergence,
            ["request_view"] = Trainer.Model.Config.RequestView,
            ["parameters"] = Trainer.Model.Layout.Count,
            ["weights_sha256"] = Trainer.Hash(Trainer.Model.Parameters),
            ["steps_logged"] = _steps.Count,
            ["train_seconds"] = Round(trained),
            ["median_step_seconds"] = Round(median, 3),
            ["tokens_per_second"] = Round(tokens / Math.Max(trained, 1e-9), 1),
            ["n_for_4_hours"] = median > 0 ? (long)Math.Floor(14400 / median) : null,
            ["curve_eval_seconds"] = Round(_curve.Sum(p => p!["eval_seconds"]!.GetValue<double>())),
            ["validation_sample"] = validationSample,
            ["resumed_at"] = new JsonArray([.. Resumes.Select(s => (JsonNode)s)]),
            ["curve"] = _curve.DeepClone(),
        };
        // Only another schedule names itself, so a fractional run's summary keeps its bytes.
        if (o.Schedule != TrainingSchedule.Fractional)
        {
            summary["schedule"] = TrainingPlan.Name(o.Schedule);
            summary["kept_steps"] = new JsonArray([.. TrainingPlan.KeptSteps(o.Schedule).Select(s => (JsonNode)s)]);
        }
        return summary;
    }

    private static double Round(double value, int digits = 2) => Math.Round(value, digits, MidpointRounding.AwayFromZero);

    private static void WriteJson(string path, JsonNode node) => AtomicFile.Write(path, Encoding.UTF8.GetBytes(JsonValues.ToIndented(node) + "\n"));
}
