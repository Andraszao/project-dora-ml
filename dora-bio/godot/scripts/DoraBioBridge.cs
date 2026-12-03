using DoraBio.Core;
using DoraBio.Core.Data;
using DoraBio.Core.IO;
using DoraBio.Core.Nn;
using DoraBio.Core.Training;
using Godot;
using GodotFileAccess = Godot.FileAccess;

namespace DoraBio.GodotBridge;

/// <summary>
/// The only Godot-facing class: it connects the GDScript UI to DoraBio.Core.
///
/// Threading contract:
///   • Public methods are called from the main thread (GDScript).
///   • Heavy work (denoise, adapt, train) runs on the .NET thread pool, one job at a time (<see cref="IsBusy"/>).
///   • Every signal is emitted on the main thread via CallDeferred, so GDScript handlers can touch nodes.
///
/// From GDScript, C# members keep their PascalCase names:
///   bridge.LoadImage(path); bridge.DenoiseFinished.connect(handler)
/// </summary>
[GlobalClass]
public partial class DoraBioBridge : Node
{
    // ---- Inspector settings -----------------------------------------------------------------------

    /// <summary>Where trained or adapted weights are saved and loaded first. user:// stays writable in exported builds.</summary>
    [Export] public string UserWeightsPath { get; set; } = "user://dora_bio_weights.bin";

    /// <summary>Read-only fallback model shipped inside the project (trained on synthetic data).</summary>
    [Export] public string BundledWeightsPath { get; set; } = "res://models/dora_bio_weights.bin";

    /// <summary>Training-history JSON written by every training run started from the app.</summary>
    [Export] public string JournalPath { get; set; } = "user://dora_bio_journey.json";

    /// <summary>Tile core size for inference (see <see cref="TiledInference.DefaultTileCore"/>).</summary>
    [Export] public int TileCore { get; set; } = TiledInference.DefaultTileCore;

    /// <summary>Step size for "Adapt to sample"; kept small so adaptation refines rather than overwrites the model.</summary>
    [Export] public float AdaptLearningRate { get; set; } = 1e-4f;

    /// <summary>Where each denoise writes its result: the same float32 TIFF <c>dora-bio denoise</c> writes (brick 41).</summary>
    [Export] public string DenoisedPath { get; set; } = "user://dora_bio_denoised.tif";

    /// <summary>Where each denoise writes the bilateral baseline it is compared with.</summary>
    [Export] public string BaselinePath { get; set; } = "user://dora_bio_baseline.tif";

    /// <summary>Where each denoise writes its report (brick 42); Save writes it again beside the saved result.</summary>
    [Export] public string ReportPath { get; set; } = "user://dora_bio_report.html";

    // ---- Signals (GDScript: bridge.<Name>.connect(handler)). All are emitted on the main thread. ----

    /// <summary>The loaded model changed (startup, training, adaptation, save). <c>description</c> = <see cref="DescribeModel"/>.</summary>
    [Signal] public delegate void ModelChangedEventHandler(string description);

    /// <summary>
    /// An image was decoded and normalized. <c>raw</c> is a 32-bit float (FORMAT_RF) image of the normalized data.
    /// <c>displayLow</c>/<c>displayHigh</c> are its 0.5%/99.5% quantiles, the suggested shared display window.
    /// <c>description</c> gives name, size and raw intensity range.
    /// </summary>
    [Signal] public delegate void ImageLoadedEventHandler(Image raw, float displayLow, float displayHigh, string description);

    /// <summary>
    /// Denoising finished. <c>denoised</c> and <c>baseline</c> (bilateral) are FORMAT_RF images on the same scale as the raw image.
    /// The three <c>noise*</c> values are Immerkær noise-σ estimates (raw, DORA, bilateral), and <c>seconds</c>
    /// is the denoising run's wall-clock time (DORA and the baseline, files written).
    /// </summary>
    [Signal] public delegate void DenoiseFinishedEventHandler(Image denoised, Image baseline, float noiseRaw, float noiseDenoised, float noiseBaseline, float seconds);

    /// <summary>
    /// A training epoch finished. <c>valPsnr</c> and <c>psnrGain</c> are NaN without clean validation data.
    /// <c>events</c> is the joined milestone text (new best, plateau, target hit/raised/mastered).
    /// </summary>
    [Signal] public delegate void EpochCompletedEventHandler(int epoch, float valLoss, float valPsnr, float psnrGain, float learningRate, string events);

    /// <summary>Training ended (any reason). <c>summary</c> says why and how well; the new weights are already loaded and saved.</summary>
    [Signal] public delegate void TrainingFinishedEventHandler(string summary);

    /// <summary>
    /// Adaptation finished. Blind-spot loss at the first and last step: a drop means the model fit this sample's noise.
    /// Weights are now unsaved.
    /// </summary>
    [Signal] public delegate void AdaptFinishedEventHandler(int steps, float firstLoss, float lastLoss);

    /// <summary>A background job started (<c>busy</c> = true, <c>activity</c> names it) or ended (false, ""). Use it to disable buttons.</summary>
    [Signal] public delegate void BusyChangedEventHandler(bool busy, string activity);

    /// <summary>Informational message for the log view (may contain emoji).</summary>
    [Signal] public delegate void LogEventHandler(string message);

    /// <summary>A request failed or was refused (busy, no image, decode error…). <c>message</c> is user-facing.</summary>
    [Signal] public delegate void JobFailedEventHandler(string message);

    /// <summary>
    /// A file couldn't be opened with its own axes (an OME-XML stack, or declared axes that don't fit it). <c>message</c> is
    /// the pipeline's reason; the UI offers an axes choice and calls <see cref="LoadImageWithAxes"/> with it (brick 42).
    /// </summary>
    [Signal] public delegate void AxesNeededEventHandler(string path, string message);

    /// <summary>
    /// A plane is shown (<see cref="ShowPlane"/>, a load, a denoise). <c>raw</c>, <c>denoised</c> and <c>baseline</c> are
    /// FORMAT_RF images on one display scale (<c>denoised</c> and <c>baseline</c> are null before a denoise);
    /// <c>residual</c> is raw − denoised (or null), to be shown on ±<c>residualBound</c> (mid-gray is 0). <c>label</c>
    /// says where the plane sits, e.g. "T 3/40", or is empty for a single image.
    /// </summary>
    [Signal] public delegate void PlaneShownEventHandler(Image raw, Image denoised, Image baseline, Image residual, float residualBound, string label);

    /// <summary>
    /// A running job advanced: <c>done</c> of <c>total</c> planes of a denoise, or epochs of training (<c>what</c> says
    /// which: "plane", "epoch", or e.g. "correlated network, epoch" for routed training's second network). Before the
    /// first one, a job is loading, checking the noise and routing: the UI shows that as an indeterminate bar.
    /// </summary>
    [Signal] public delegate void ProgressEventHandler(int done, int total, string what);

    /// <summary>A result was saved (<see cref="SaveResult"/>): the float32 TIFF and its report beside it, as OS paths.</summary>
    [Signal] public delegate void ResultSavedEventHandler(string output, string report);

    // ---- State: touched only on the main thread, except that a running job reads its own captured copies ----

    private DenoisingNet _net = DenoisingNet.Create(NetConfig.Default);
    private ModelInfo? _info;
    private LoadedModel? _correlated;   // routed training's second network (correlated noise), or null
    private string _modelSource = "untrained";
    private string? _modelFile;         // the weights file _net was loaded from, as an OS path (null: res:// or untrained)
    private RoutedAdaptation? _adaptation;   // "Adapt to sample"'s optimizers; new for each loaded file and model (brick 42)
    private (long Main, long Correlated) _savedSteps;   // adaptation steps already in the saved provenance
    private NoiseKind? _lastAdapted;    // which network the last adaptation changed
    private StackViewer? _viewer;       // the loaded image or stack, read one plane at a time
    private int _plane;                 // the plane on screen
    private string? _axes;              // the axes it was opened with (null: the file's own)
    private string? _imageFile;         // the loaded file as an OS path the pipeline can open (res:// is copied to user://)
    private NoiseDiagnosis? _noise;     // the shown plane's noise check; null if it was too small to judge
    private DenoiseReportData? _lastReport;   // the last denoise's report, written again beside a saved copy
    private string? _lastReportFor;     // the input that report describes
    private string? _savedReport;       // the report of the last saved result
    private CancellationTokenSource? _cancellation;
    private Task? _job;                 // the running job, so leaving the tree can wait for it
    private bool _busy;
    private bool _unsaved;

    /// <summary>True while a denoise, adapt or training job runs. Only one job runs at a time.</summary>
    public bool IsBusy() => _busy;

    /// <summary>True once an image has been loaded successfully.</summary>
    public bool HasImage() => _viewer is not null;

    /// <summary>True after adaptation changed the weights since the last save or load.</summary>
    public bool HasUnsavedChanges() => _unsaved;

    /// <summary>
    /// The shown plane's noise check (<see cref="NoiseDiagnostics"/>): whether its noise looks independent between
    /// pixels, as Noise2Void and "Adapt to sample" assume. Empty if no image is loaded or it was too small to judge.
    /// </summary>
    public string DescribeNoise() => _noise?.ToString() ?? "";

    /// <summary>Planes in the loaded file: 1 for a single image, 0 when nothing is loaded.</summary>
    public int PlaneCount() => _viewer?.PlaneCount ?? 0;

    /// <summary>The plane on screen (0-based).</summary>
    public int CurrentPlane() => _plane;

    /// <summary>Where the plane on screen sits on each axis, e.g. "T 3/40"; empty for a single image.</summary>
    public string PlaneLabel() => _viewer?.PlaneLabel(_plane) ?? "";

    /// <summary>The loaded file as the pipeline reads it (an OS path; a res:// file's copy in user://inputs).</summary>
    public string InputFile() => _imageFile ?? "";

    /// <summary>Adaptation steps taken since this file and model were loaded, over both networks of a routed pair.</summary>
    public long AdaptationSteps() =>
        (_adaptation?.StepsOf(NoiseKind.Independent) ?? 0) + (_adaptation?.StepsOf(NoiseKind.Correlated) ?? 0);

    /// <summary>Inference workspaces the adaptation holds between clicks: 0, since each adaptation lets go of them.</summary>
    public int AdaptationWorkspacesHeld() => _adaptation?.WorkspacesHeld ?? 0;

    /// <summary>The network the last adaptation changed: "independent" (the main one), "correlated", or "" before any.</summary>
    public string LastAdaptedNetwork() => _lastAdapted?.ToString().ToLowerInvariant() ?? "";

    /// <summary>Loads weights only. Datasets load lazily, when training is requested.</summary>
    public override void _Ready() => LoadBestAvailableModel();

    /// <summary>
    /// Stops any running job when the node leaves the tree (e.g. the window closes) and waits for it, at most 10 s:
    /// a job still running when the engine shuts down would call into a torn-down Godot and crash the process.
    /// Jobs check the cancellation between tiles and steps, so the wait is short. Then closes the open files.
    /// </summary>
    public override void _ExitTree()
    {
        _cancellation?.Cancel();
        _job?.Wait(TimeSpan.FromSeconds(10));
        _viewer?.Dispose();
        _viewer = null;
    }

    /// <summary>One line about the current model, for the UI header.</summary>
    public string DescribeModel()
    {
        string provenance = _info?.Provenance ?? "untrained network: train or adapt before trusting the output";
        string routed = _correlated is null ? "" : " · + correlated-noise network";
        return $"{_modelSource} · {_net.ParameterCount:N0} params · {provenance}{routed}{(_unsaved ? " · unsaved changes" : "")}";
    }

    /// <summary>
    /// The content hash of the current main network (architecture and weights, not provenance or save time), as
    /// <c>dora-bio info</c> prints it: equal hashes mean the app and the CLI hold the same model.
    /// </summary>
    public string ModelHash() => WeightsFile.ContentHash(_net);

    /// <summary>The weights file the current model came from, as an OS path, or "" when it isn't a file on disk (inside an exported package, or untrained).</summary>
    public string ModelFile() => _modelFile ?? "";

    /// <summary>Where the last denoised image was written (float32 TIFF in the input's units), as an OS path.</summary>
    public string DenoisedFile() => ProjectSettings.GlobalizePath(DenoisedPath);

    /// <summary>Where the last bilateral baseline was written, as an OS path.</summary>
    public string BaselineFile() => ProjectSettings.GlobalizePath(BaselinePath);

    /// <summary>
    /// Loads user:// weights if they exist, else the bundled res:// model, else a fresh network.
    /// Only weights are read here. Datasets are not touched until training is requested (v1 loaded MNIST on every launch).
    /// </summary>
    public void LoadBestAvailableModel()
    {
        if (_busy) return;
        foreach (string path in new[] { UserWeightsPath, BundledWeightsPath })
        {
            if (!GodotFileAccess.FileExists(path)) continue;
            try
            {
                var (net, info) = WeightsFile.Load(GodotFileAccess.GetFileAsBytes(path));
                if (net.Config.InputFrames > 1)
                {
                    // A time-lapse model (brick 39) or a z-context model (brick 55) needs each plane's neighbours; the app
                    // works on single images, so volumes in the app stay per slice. The log names the axis it steps along.
                    WriteLog(net.Config.AlongZ
                        ? $"⚠️ {path} takes {net.Config.InputFrames} slices along Z (a z-context model); use the dora-bio CLI on volumes"
                        : $"⚠️ {path} takes {net.Config.InputFrames} frames along T (a time-lapse model); use the dora-bio CLI on stacks");
                    continue;
                }
                // Routed training (brick 41: the app trains what the CLI trains) leaves a second network beside the first.
                string companion = CompanionPath(path);
                LoadedModel? correlated = GodotFileAccess.FileExists(companion)
                    ? LoadedModelFrom(companion)
                    : null;
                SetModel(net, info, path, correlated);
                return;
            }
            catch (Exception e) when (e is InvalidDataException or ArgumentException)
            {
                WriteLog($"⚠️ could not load {path}: {e.Message}");
            }
        }
        SetModel(DenoisingNet.Create(NetConfig.Default), null, "untrained");
    }

    /// <summary>Opens an image or stack (res://, user:// or an OS path) with the file's own axes: <see cref="LoadImageWithAxes"/>.</summary>
    public bool LoadImage(string path) => LoadImageWithAxes(path, "");

    /// <summary>
    /// Opens an image or stack with declared axes (e.g. "TYX", "ZYX"; "" or "auto" for the file's own) and shows its
    /// first plane. Only that plane is decoded (<see cref="StackViewer"/>): the rest are read as the frame slider asks
    /// (<see cref="ShowPlane"/>), so a long movie costs what one frame does. When the axes can't be used as they are (an
    /// OME-XML stack, or declared axes that don't fit the file) it emits <see cref="SignalName.AxesNeeded"/> with the
    /// pipeline's reason, for the UI to offer a choice, instead of failing. A new file starts adaptation over: no
    /// optimizer momentum carries over from the previous sample. Fast enough to run synchronously.
    /// </summary>
    public bool LoadImageWithAxes(string path, string axes)
    {
        if (_busy) return false;
        string? declared = axes is "" or "auto" ? null : axes;
        StackViewer viewer;
        string file;
        try
        {
            file = OsFile(path);
            viewer = StackViewer.Open(file, declared);
        }
        catch (Exception e) when (e.Message.Contains("OME-XML", StringComparison.Ordinal) ||
                                  (declared is not null && e is InvalidDataException or ArgumentException))
        {
            EmitSignal(SignalName.AxesNeeded, path, e.Message);
            return false;
        }
        catch (Exception e)
        {
            EmitSignal(SignalName.JobFailed, $"Could not load {path}: {e.Message}");
            return false;
        }

        _viewer?.Dispose();
        _viewer = viewer;
        _imageFile = file;
        _axes = declared;
        _plane = 0;
        _adaptation = null;   // brick 42: a new sample gets fresh optimizer state (the adapted weights stay)
        _savedSteps = (0, 0);
        _lastReport = null;
        _lastReportFor = null;
        _savedReport = null;
        try
        {
            var raw = viewer.Raw(0);
            var (rawMin, rawMax) = viewer.RawUnits(0).Range();
            _noise = Diagnose(raw);
            EmitSignal(SignalName.ImageLoaded, ToGodotImage(raw), viewer.Window.Low, viewer.Window.High,
                $"{viewer.Describe()} · raw range {rawMin:0.#}–{rawMax:0.#}");
            WriteLog(_noise is null ? "🔎 noise check skipped: image too small"
                : (_noise.Correlated ? "⚠️ " : "🔎 ") + _noise);
            if (viewer.PlaneCount > 1) WriteLog($"🎞 {viewer.PlaneCount} planes ({viewer.Layout}): the frame slider steps through them, one read at a time");
            EmitPlane();
            return true;
        }
        catch (Exception e)
        {
            EmitSignal(SignalName.JobFailed, $"Could not read {path}: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// Shows plane <paramref name="plane"/> (clamped to the stack) by emitting <see cref="SignalName.PlaneShown"/>: read
    /// from the input and, after a denoise, from the files the pipeline wrote. One plane per call, nothing kept.
    /// </summary>
    public void ShowPlane(int plane)
    {
        if (_viewer is null) return;
        _plane = Math.Clamp(plane, 0, _viewer.PlaneCount - 1);
        try
        {
            _noise = Diagnose(_viewer.Raw(_plane));
            EmitPlane();
        }
        catch (Exception e)
        {
            EmitSignal(SignalName.JobFailed, $"Could not read plane {_plane + 1}: {e.Message}");
        }
    }

    /// <summary>Emits the shown plane, on the viewer's shared display scale.</summary>
    private void EmitPlane()
    {
        var viewer = _viewer!;
        var residual = viewer.Residual(_plane);
        EmitSignal(SignalName.PlaneShown, ToGodotImage(viewer.Raw(_plane)), ImageOrNil(viewer.Denoised(_plane)),
            ImageOrNil(viewer.Baseline(_plane)), ImageOrNil(residual?.Residual), residual?.Bound ?? 0f, viewer.PlaneLabel(_plane));
    }

    /// <summary>The noise check of one plane, or null when it is too small to judge.</summary>
    private static NoiseDiagnosis? Diagnose(GrayImage plane)
    {
        try { return NoiseDiagnostics.Diagnose(plane); }
        catch (ArgumentException) { return null; }
    }

    /// <summary>
    /// Runs DORA and the bilateral baseline on the loaded file (every plane of a stack) through
    /// <see cref="Pipeline.Denoise"/>, the path <c>dora-bio denoise --baseline --report</c> takes: the same routing, axes
    /// and float32 TIFFs (written to <see cref="DenoisedPath"/> and <see cref="BaselinePath"/>), byte for byte (gate 8),
    /// and the report (<see cref="ReportPath"/>). The panels then show the plane on screen from what was written.
    /// </summary>
    public void StartDenoise()
    {
        if (_viewer is null || _imageFile is null) { EmitSignal(SignalName.JobFailed, "Load an image first."); return; }
        if (_busy) { EmitSignal(SignalName.JobFailed, "DORA is busy; wait or cancel first."); return; }
        // The pipeline is about to overwrite the files the viewer shows (and Windows won't replace an open file).
        _viewer.DetachOutputs();
        var request = new DenoiseRequest
        {
            Input = _imageFile,
            Output = DenoisedFile(),
            Baseline = BaselineFile(),
            Report = ProjectSettings.GlobalizePath(ReportPath),
            Model = new LoadedModel(_net, CurrentInfo()),
            CorrelatedModel = CurrentCorrelated(),
            Axes = _axes,
            TileCore = TileCore,
        };
        var viewer = _viewer;
        RunJob("Denoising", token =>
        {
            var outcome = Pipeline.Denoise(request, line => Defer(() => WriteLog(line)), token,
                (done, total) => Defer(() => EmitSignal(SignalName.Progress, done, total, "plane")));
            return () =>
            {
                if (_viewer != viewer) return;   // can't happen (loading waits for the job), but never show a stale result
                viewer.AttachOutputs(request.Output, request.Baseline);
                _lastReport = outcome.Report;
                _lastReportFor = request.Input;
                var raw = viewer.Raw(_plane);
                var denoised = viewer.Denoised(_plane)!;
                var baseline = viewer.Baseline(_plane)!;
                EmitSignal(SignalName.DenoiseFinished, ToGodotImage(denoised), ToGodotImage(baseline),
                    (float)Metrics.EstimateNoiseSigma(raw), (float)Metrics.EstimateNoiseSigma(denoised),
                    (float)Metrics.EstimateNoiseSigma(baseline), (float)outcome.Seconds);
                EmitPlane();
            };
        });
    }

    /// <summary>The main model's info, with adaptation since the last save noted in its provenance.</summary>
    private ModelInfo CurrentInfo() =>
        WithSteps(_info ?? new ModelInfo(_net.Config, WeightsFile.ModelVersion, "untrained network", DateTime.UtcNow),
            (_adaptation?.StepsOf(NoiseKind.Independent) ?? 0) - _savedSteps.Main);

    /// <summary>The correlated-noise model of a routed pair, with its own adaptation noted, or null.</summary>
    private LoadedModel? CurrentCorrelated() => _correlated is null ? null
        : new LoadedModel(_correlated.Net, WithSteps(_correlated.Info, (_adaptation?.StepsOf(NoiseKind.Correlated) ?? 0) - _savedSteps.Correlated));

    private static ModelInfo WithSteps(ModelInfo info, long steps) =>
        steps > 0 ? info with { Provenance = $"{info.Provenance}; + {steps} online N2V steps" } : info;

    /// <summary>
    /// "Adapt to sample": self-supervised Noise2Void steps on the plane on screen, on the network its noise routes to
    /// (<see cref="RoutedAdaptation"/>: the correlated-noise network of a routed pair for correlated noise, with the
    /// structured blind spots it was trained with; otherwise the main one). Each network's optimizer state persists across
    /// clicks until another file or model is loaded. Nothing is saved until <see cref="SaveCheckpoint"/>.
    /// </summary>
    public void StartAdapt(int steps)
    {
        if (_viewer is null) { EmitSignal(SignalName.JobFailed, "Load an image first."); return; }
        if (_busy) { EmitSignal(SignalName.JobFailed, "DORA is busy; wait or cancel first."); return; }
        GrayImage plane;
        try
        {
            // Normalized as training normalizes every image: by its own percentiles.
            var raw = _viewer.RawUnits(_plane);
            plane = Normalization.Apply(raw, Normalization.FromPercentiles(raw.Pixels));
        }
        catch (Exception e)
        {
            EmitSignal(SignalName.JobFailed, $"Could not read plane {_plane + 1}: {e.Message}");
            return;
        }
        bool? correlated = Diagnose(plane)?.Correlated;
        _adaptation ??= new RoutedAdaptation(_net, _correlated?.Net, AdaptLearningRate);
        var adaptation = _adaptation;
        RunJob("Adapting to sample", token =>
        {
            var result = adaptation.Adapt(plane, correlated, Math.Max(1, steps), token);
            return () =>
            {
                _unsaved = true;
                _lastAdapted = result.Network;
                WriteLog(result.Network == NoiseKind.Correlated
                    ? "🧩 correlated noise: adapted the correlated-noise network, with its structured blind spots"
                    : result.StructuredBlindSpots
                        ? "🧩 correlated noise and no correlated-noise network: adapted the main network with structured blind spots"
                        : "🎯 independent noise: adapted the main network");
                if (result.Losses.Count > 0)
                    EmitSignal(SignalName.AdaptFinished, result.Losses.Count, (float)result.Losses[0], (float)result.Losses[^1]);
                EmitSignal(SignalName.ModelChanged, DescribeModel());
            };
        });
    }

    /// <summary>The proposed file for saving the current result: <c>&lt;stem&gt;_denoised.tif</c> beside the input.</summary>
    public string DefaultSavePath() => _imageFile is null ? "" : SaveTargets.DefaultOutput(_imageFile);

    /// <summary>The report saved with the last result (an OS path), or "" before a save: for "Open report".</summary>
    public string SavedReportPath() => _savedReport ?? "";

    /// <summary>
    /// Saves the last denoised result as <paramref name="target"/> (res://, user:// or an OS path): the float32 TIFF the
    /// pipeline wrote, which keeps the input's ImageJ header and pixel size and names its DORA build and model in its
    /// Software tag, plus the run's report beside it (<c>&lt;stem&gt;_report.html</c>). Refused if the target is the
    /// input itself (raw data is never overwritten) or isn't a .tif file.
    /// </summary>
    public bool SaveResult(string target)
    {
        if (_busy) { EmitSignal(SignalName.JobFailed, "DORA is busy; wait or cancel first."); return false; }
        if (_imageFile is null || _lastReport is null || _lastReportFor != _imageFile || !File.Exists(DenoisedFile()))
        {
            EmitSignal(SignalName.JobFailed, "Nothing to save yet: denoise first.");
            return false;
        }
        string output = ProjectSettings.GlobalizePath(target);
        if (SaveTargets.Refusal(_imageFile, output) is { } refusal)
        {
            EmitSignal(SignalName.JobFailed, $"Not saved: {refusal}");
            return false;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            File.Copy(DenoisedFile(), output, overwrite: true);   // the save dialog has asked before replacing a file
            string report = SaveTargets.ReportFor(output);
            DenoiseReport.Write(report, _lastReport with { Output = output, Baseline = null });
            _savedReport = report;
            WriteLog($"💾 saved {output} and its report {report}");
            EmitSignal(SignalName.ResultSaved, output, report);
            return true;
        }
        catch (Exception e)
        {
            EmitSignal(SignalName.JobFailed, $"Save failed: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// Fine-tunes (or, <paramref name="fromScratch"/>, trains anew) on a folder in any layout <see cref="DatasetLoader"/>
    /// understands: <c>dora-bio train --data FOLDER --epochs N --steps 30 --batch 8</c>, plus <c>--lr 3e-4</c> and the
    /// current weights as <c>--init</c> when fine-tuning (see <see cref="StartTraining"/>).
    /// </summary>
    public void StartTrainingOnFolder(string folder, int epochs, bool fromScratch)
    {
        string path = ProjectSettings.GlobalizePath(folder);
        StartTraining($"Training on {path.GetFile()}", () => new TrainRequest { Data = path, Out = "" }, epochs, fromScratch);
    }

    /// <summary>
    /// Generates synthetic fluorescence data in memory and trains on it: a demo that needs no download. The data's seed
    /// is fixed, so two runs of the demo train the same model.
    /// </summary>
    public void StartSyntheticTraining(int epochs, bool fromScratch)
    {
        StartTraining("Training on synthetic data",
            () => new TrainRequest
            {
                Dataset = SyntheticFluorescence.GenerateDataset(8, 192, seed: SyntheticSeed),
                DatasetName = "8 synthetic 192px FOVs (generated in-app)",
                Out = "",
            },
            epochs, fromScratch);
    }

    /// <summary>Seed of the synthetic demo data.</summary>
    private const int SyntheticSeed = 41;

    /// <summary>Requests cancellation of the running job (if any). Training stops after its current step and keeps its best weights.</summary>
    public void Cancel() => _cancellation?.Cancel();

    /// <summary>
    /// Saves the current weights (including online adaptation) to <see cref="UserWeightsPath"/>, and a routed pair's
    /// correlated-noise network to its <c>.correlated</c> companion (so the pair, adapted, loads together next time).
    /// </summary>
    public bool SaveCheckpoint()
    {
        if (_busy) return false;
        try
        {
            string path = ProjectSettings.GlobalizePath(UserWeightsPath);
            string companion = RoutedNoise2Void.CorrelatedPath(path);
            WeightsFile.Save(path, _net, CurrentInfo().Provenance);
            if (CurrentCorrelated() is { } second)
            {
                WeightsFile.Save(companion, second.Net, second.Info.Provenance);
                _correlated = new LoadedModel(second.Net, WeightsFile.Load(companion).Info);
            }
            else if (File.Exists(companion)) File.Delete(companion);   // never pair this network with a stale companion
            _savedSteps = (_adaptation?.StepsOf(NoiseKind.Independent) ?? 0, _adaptation?.StepsOf(NoiseKind.Correlated) ?? 0);
            _info = WeightsFile.Load(path).Info;
            _modelSource = UserWeightsPath;
            _modelFile = path;
            _unsaved = false;
            WriteLog($"💾 saved weights to {path}");
            EmitSignal(SignalName.ModelChanged, DescribeModel());
            return true;
        }
        catch (Exception e)
        {
            EmitSignal(SignalName.JobFailed, $"Save failed: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// Shared body of both training entry points: <see cref="Pipeline.Train"/>, the code behind <c>dora-bio train</c>, so
    /// the app picks the mode, recipe and routing the CLI picks (gate 8 checks the trained weights match). The app only
    /// sets what it needs: 30 steps × batch 8 per epoch (frequent progress updates), the user's epoch count, and when
    /// fine-tuning a copy of the current model (<c>--init</c>) at a lower learning rate (3e-4 rather than 1e-3). Weights
    /// are written to <see cref="UserWeightsPath"/> (and, when training is routed and finds both kinds of noise, its
    /// <c>.correlated</c> companion); the on-screen model stays as it was until training wrote new weights.
    /// </summary>
    private void StartTraining(string activity, Func<TrainRequest> data, int epochs, bool fromScratch)
    {
        string weightsPath = ProjectSettings.GlobalizePath(UserWeightsPath);
        string journalPath = ProjectSettings.GlobalizePath(JournalPath);
        var init = fromScratch ? null : _net;   // Pipeline.Train trains a copy

        RunJob(activity, token =>
        {
            // Built here, not on the main thread: generating or reading the data can take a while.
            var request = data() with
            {
                Out = weightsPath,
                Journey = journalPath,
                Epochs = Math.Max(1, epochs),
                Steps = 30,
                Batch = 8,
                LearningRate = fromScratch ? 1e-3 : 3e-4,
                InitNet = init,
            };
            int maxEpochs = request.Epochs ?? 1;
            var models = Pipeline.Train(request, line => Defer(() => WriteLog(line)),
                (kind, report) => Defer(() =>
                {
                    EmitSignal(SignalName.EpochCompleted, report.Epoch, (float)report.ValLoss,
                        (float)(report.ValPsnr ?? double.NaN), (float)(report.ValPsnrGain ?? double.NaN),
                        report.LearningRate, string.Join("  ", report.Events));
                    EmitSignal(SignalName.Progress, report.Epoch, maxEpochs,
                        kind is null ? "epoch" : $"{kind.Value.ToString().ToLowerInvariant()} network, epoch");
                }),
                token);

            var main = models[0];
            if (main.Kept is null)
                return () => EmitSignal(SignalName.TrainingFinished, $"stopped: {main.Result.StopReason} before any epoch finished; model unchanged");
            var trained = LoadedModel.Load(main.WeightsPath);
            var correlated = models.Count > 1 ? LoadedModel.Load(models[1].WeightsPath) : null;
            // A single network replaces any routed pair saved earlier: don't pair it with a stale companion on the next launch.
            string companion = RoutedNoise2Void.CorrelatedPath(weightsPath);
            if (correlated is null && File.Exists(companion)) File.Delete(companion);
            var kept = main.Kept;
            return () =>
            {
                SetModel(trained.Net, trained.Info, UserWeightsPath, correlated, main.WeightsPath);
                EmitSignal(SignalName.TrainingFinished,
                    $"stopped: {main.Result.StopReason} after {main.Result.History.Count} epochs; kept {(main.KeptLast ? "last" : "best")} epoch {kept.Epoch}" +
                    (kept.ValPsnrGain is { } g ? $" (+{g:0.00} dB over noisy)" : "") +
                    (correlated is null ? "" : "; + a correlated-noise network") +
                    $"; weights saved to {UserWeightsPath}");
            };
        });
    }

    /// <summary>Installs a model and announces it. Main thread only.</summary>
    private void SetModel(DenoisingNet net, ModelInfo? info, string source, LoadedModel? correlated = null, string? file = null)
    {
        _net = net;
        _info = info;
        _correlated = correlated;
        _modelSource = source;
        _modelFile = file ?? (source.StartsWith("res://", StringComparison.Ordinal) || source.StartsWith("user://", StringComparison.Ordinal)
            ? ProjectSettings.GlobalizePath(source) : null);
        if (_modelFile is not null && !File.Exists(_modelFile)) _modelFile = null;   // res:// inside an exported package
        _adaptation = null;   // optimizer state belongs to the previous weights
        _savedSteps = (0, 0);
        _lastAdapted = null;
        _unsaved = false;
        EmitSignal(SignalName.ModelChanged, DescribeModel());
    }

    /// <summary>The <c>.correlated</c> companion of a weights path (res://, user:// or an OS path).</summary>
    private static string CompanionPath(string path)
    {
        string file = path.GetFile();
        string stem = file.GetBaseName(), extension = file.GetExtension();
        return path[..^file.Length] + stem + ".correlated" + (extension.Length > 0 ? "." + extension : "");
    }

    /// <summary>Loads a weights file through Godot's file access, so res:// paths inside an exported package work.</summary>
    private static LoadedModel LoadedModelFrom(string path)
    {
        var (net, info) = WeightsFile.Load(GodotFileAccess.GetFileAsBytes(path));
        return new LoadedModel(net, info);
    }

    /// <summary>
    /// An OS path for an image the pipeline can open: user:// and OS paths as they are (never read whole here: a stack
    /// is read a plane at a time); a res:// file (inside the package once exported, so not a file) is copied to
    /// user://inputs first.
    /// </summary>
    private static string OsFile(string path)
    {
        if (!path.StartsWith("res://", StringComparison.Ordinal)) return ProjectSettings.GlobalizePath(path);
        byte[] bytes = GodotFileAccess.GetFileAsBytes(path);
        if (bytes.Length == 0) throw new FileNotFoundException($"Could not read {path} ({GodotFileAccess.GetOpenError()}).");
        string target = ProjectSettings.GlobalizePath("user://inputs/" + path.GetFile());
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllBytes(target, bytes);
        return target;
    }

    /// <summary>Runs <paramref name="work"/> on the thread pool, then its returned continuation on the main thread.</summary>
    private void RunJob(string activity, Func<CancellationToken, Action> work)
    {
        if (_busy) { EmitSignal(SignalName.JobFailed, "DORA is busy; wait or cancel first."); return; }
        _busy = true;
        _cancellation = new CancellationTokenSource();
        var token = _cancellation.Token;
        EmitSignal(SignalName.BusyChanged, true, activity);

        _job = Task.Run(() =>
        {
            Action onMainThread;
            try
            {
                onMainThread = work(token);
            }
            catch (OperationCanceledException)
            {
                onMainThread = () => WriteLog($"⏹ {activity} cancelled");
            }
            catch (Exception e)
            {
                onMainThread = () => EmitSignal(SignalName.JobFailed, $"{activity} failed: {e.Message}");
            }

            Defer(() =>
            {
                // Become idle *before* the continuation emits result signals, so their handlers can
                // start the next job (e.g. the UI re-denoises right after an adaptation finishes).
                _busy = false;
                _cancellation?.Dispose();
                _cancellation = null;
                EmitSignal(SignalName.BusyChanged, false, "");
                onMainThread();
            });
        });
    }

    /// <summary>Queues an action for the main thread, skipping it if this node has been freed meanwhile.</summary>
    private void Defer(Action action) => Callable.From(() =>
    {
        if (IsInstanceValid(this)) action();
    }).CallDeferred();

    private void WriteLog(string message) => EmitSignal(SignalName.Log, message);

    /// <summary>As <see cref="ToGodotImage"/> for a signal argument, or nil (GDScript null) for a panel with nothing to show yet.</summary>
    private static Variant ImageOrNil(GrayImage? image) => image is null ? default : Variant.From(ToGodotImage(image));

    /// <summary>32-bit float single-channel image: no 8-bit quantization between the model and the screen.</summary>
    private static Image ToGodotImage(GrayImage image)
    {
        var bytes = new byte[image.Length * sizeof(float)];
        Buffer.BlockCopy(image.Pixels, 0, bytes, 0, bytes.Length);
        return Image.CreateFromData(image.Width, image.Height, false, Image.Format.Rf, bytes);
    }
}
