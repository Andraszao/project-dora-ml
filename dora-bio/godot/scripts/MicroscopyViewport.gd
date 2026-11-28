extends Control
## DORA v2.0-bio UI shell.
##
## This script only wires widgets to the C# DoraBioBridge. All ML state and math live in C#
## (DoraBioBridge.cs → DoraBio.Core). C# members keep their PascalCase names from GDScript,
## e.g. bridge.StartDenoise() and bridge.DenoiseFinished.connect(...).
##
## Node references are @export properties set in Main.tscn, not v1-style get_node("../...") paths,
## so moving nodes around in the editor doesn't break the wiring.
##
## Flow: Load sample/Open image → bridge.LoadImage → ImageLoaded (display window) + PlaneShown (the first plane)
##       Plane slider → bridge.ShowPlane → PlaneShown: one plane read, the same textures updated in place (brick 42)
##       Denoise → bridge.StartDenoise → BusyChanged(true) … DenoiseFinished + PlaneShown → BusyChanged(false)
##       Adapt / Train → same pattern, and the UI re-denoises automatically when they finish.
##       Save result… → bridge.SaveResult → ResultSaved (the TIFF and its report beside it) → Open report
##       A file whose axes can't be used as they are → AxesNeeded → the axes row → bridge.LoadImageWithAxes

## Bundled synthetic demo frame (512×384, uint16) used by "Load sample".
const SAMPLE_PATH := "res://samples/synthetic_cells.tif"
## Maps the single-channel float textures to gray through a shared [low, high] window.
const STRETCH_SHADER := preload("res://shaders/contrast_stretch.gdshader")

@export_group("Core")
## The C# DoraBioBridge node (all ML goes through it).
@export var bridge: Node

@export_group("Panels")
## Normalized input image.
@export var raw_view: TextureRect
## Bilateral-filter result (the classical baseline).
@export var baseline_view: TextureRect
## DORA's denoised result.
@export var dora_view: TextureRect
## Caption above the raw panel: file name, size, raw intensity range.
@export var raw_caption: Label
## Caption above the baseline panel: its estimated noise σ.
@export var baseline_caption: Label
## Caption above the DORA panel: estimated noise σ and inference time.
@export var dora_caption: Label

@export_group("Status")
## Header text describing the loaded model and its provenance.
@export var model_label: Label
## "Ready" or "Working: …" while a background job runs.
@export var status_label: Label
## Scrolling log; also mirrored to the console with emoji intact.
@export var log_view: RichTextLabel

@export_group("Controls")
@export var load_sample_button: Button
@export var open_button: Button
@export var denoise_button: Button
@export var adapt_button: Button
## Number of Noise2Void steps per "Adapt to sample" click.
@export var adapt_steps: SpinBox
@export var train_synthetic_button: Button
@export var train_folder_button: Button
## Maximum epochs for either training button.
@export var epochs_box: SpinBox
@export var cancel_button: Button
@export var save_button: Button
## Display-only gamma; never changes the data.
@export var gamma_slider: HSlider
## Picks one TIFF/PNG image (filesystem access).
@export var file_dialog: FileDialog
## Picks a training folder (noisy/+clean/, FMD raw/+gt/, or flat images).
@export var folder_dialog: FileDialog

@export_group("Stacks and results (brick 42)")
## Shown for a stack: the plane slider and where the plane sits.
@export var frame_row: Control
## Steps through a stack's planes; each step reads one plane.
@export var frame_slider: HSlider
## Where the plane on screen sits on each axis, e.g. "T 3/40".
@export var plane_label: Label
## The middle panel's content: the bilateral baseline or the residual (raw − DORA).
@export var middle_view: OptionButton
## Shown when a file's axes can't be used as they are, with the reason and a choice.
@export var axes_row: Control
## The pipeline's reason the axes are needed.
@export var axes_message: Label
## auto, TYX, ZYX or CYX.
@export var axes_choice: OptionButton
## Opens the file again with the chosen axes.
@export var axes_open_button: Button
## Saves the denoised result (float32 TIFF, the input's metadata kept) with its report beside it.
@export var save_result_button: Button
## Opens the saved result's report in the browser.
@export var open_report_button: Button
## Picks where to save the result; proposes <stem>_denoised.tif beside the input.
@export var save_dialog: FileDialog
## A running job's progress: indeterminate while it loads and routes, then planes or epochs done.
@export var progress_bar: ProgressBar

## One material shared by all three panels, so they always use the same display window.
var display_material := ShaderMaterial.new()
## The residual's own material: a window symmetric about 0 (mid-gray), ± the 99th percentile of its size, gamma 1.
var residual_material := ShaderMaterial.new()

const MIDDLE_BASELINE := 0
const MIDDLE_RESIDUAL := 1

## The last plane's baseline and residual, so switching the middle view needs no read.
var _last_baseline: Image
var _last_residual: Image
var _last_bound := 0.0
## The file waiting for an axes choice.
var _axes_path := ""
## The saved result's report, for Open report.
var _report_path := ""
## True once the loaded file has been denoised.
var _has_result := false
## The running job's name, for the status line.
var _activity := ""

## Emoji go to the console but are stripped from the on-screen log: Godot's default font has no emoji
## glyphs, and machines without a system emoji font would show empty boxes.
var _emoji := RegEx.create_from_string("[\\x{1F000}-\\x{1FAFF}\\x{2300}-\\x{23FF}\\x{2600}-\\x{27BF}\\x{2B00}-\\x{2BFF}\\x{FE0F}]\\s?")


## Connects bridge signals and widget events, then shows the bridge's current state.
func _ready() -> void:
	display_material.shader = STRETCH_SHADER
	for view in [raw_view, baseline_view, dora_view]:
		view.material = display_material
	residual_material.shader = STRETCH_SHADER
	residual_material.set_shader_parameter("gamma", 1.0)
	middle_view.add_item("Bilateral baseline", MIDDLE_BASELINE)
	middle_view.add_item("Residual (raw − DORA)", MIDDLE_RESIDUAL)
	for axes in ["auto", "TYX", "ZYX", "CYX"]:
		axes_choice.add_item(axes)

	# Bridge → UI. Every bridge signal arrives on the main thread, so handlers may touch nodes directly.
	bridge.ModelChanged.connect(_on_model_changed)
	bridge.ImageLoaded.connect(_on_image_loaded)
	bridge.DenoiseFinished.connect(_on_denoise_finished)
	# Each epoch's log line comes through bridge.Log, in the CLI's words (brick 41); EpochCompleted carries the same
	# numbers for a progress display.
	bridge.TrainingFinished.connect(_on_training_finished)
	bridge.AdaptFinished.connect(_on_adapt_finished)
	bridge.BusyChanged.connect(_on_busy_changed)
	bridge.Log.connect(log_line)
	bridge.JobFailed.connect(_on_job_failed)
	bridge.PlaneShown.connect(_on_plane_shown)
	bridge.AxesNeeded.connect(_on_axes_needed)
	bridge.ResultSaved.connect(_on_result_saved)
	bridge.Progress.connect(_on_progress)

	# UI → bridge. Long-running calls return immediately; results come back through the signals above.
	load_sample_button.pressed.connect(load_path.bind(SAMPLE_PATH))
	open_button.pressed.connect(file_dialog.popup_centered_ratio.bind(0.7))
	file_dialog.file_selected.connect(load_path)
	denoise_button.pressed.connect(_on_denoise_pressed)
	adapt_button.pressed.connect(func(): bridge.StartAdapt(int(adapt_steps.value)))
	train_synthetic_button.pressed.connect(func(): bridge.StartSyntheticTraining(int(epochs_box.value), false))
	train_folder_button.pressed.connect(folder_dialog.popup_centered_ratio.bind(0.7))
	folder_dialog.dir_selected.connect(func(dir): bridge.StartTrainingOnFolder(dir, int(epochs_box.value), false))
	cancel_button.pressed.connect(func(): bridge.Cancel())
	save_button.pressed.connect(func(): bridge.SaveCheckpoint())
	gamma_slider.value_changed.connect(func(v): display_material.set_shader_parameter("gamma", v))
	frame_slider.value_changed.connect(func(v): bridge.ShowPlane(int(v)))
	middle_view.item_selected.connect(func(_index): _show_middle())
	axes_open_button.pressed.connect(open_with_chosen_axes)
	save_result_button.pressed.connect(_on_save_result_pressed)
	save_dialog.file_selected.connect(func(path): bridge.SaveResult(path))
	open_report_button.pressed.connect(open_report)

	# The bridge's _Ready ran before ours (children are ready first), so ask for the current state.
	_on_model_changed(bridge.DescribeModel())
	_on_busy_changed(false, "")
	log_line("🧬 DORA v2.0-bio ready. Load the sample, then Denoise.")
	if "--selfcheck" in OS.get_cmdline_user_args():
		_run_selfcheck()


## `DORA --headless -- --selfcheck` (brick 42): proves an exported build works on the machine it runs on. Loads the
## bundled sample with the bundled model, denoises it through the C# pipeline, prints one line and quits with 0, or with
## 1 on any failure (a missing packaged file, a C# assembly that didn't load, a denoise that failed or hung). CI runs each
## desktop export this way on its own system.
func _run_selfcheck() -> void:
	var fail := func(why: String):
		printerr("DORA SELFCHECK FAILED: ", why)
		get_tree().quit(1)
	get_tree().create_timer(180.0).timeout.connect(fail.bind("timed out"))
	bridge.JobFailed.connect(fail)
	var model: String = bridge.DescribeModel()
	if model.begins_with("untrained"):
		fail.call("no model was packaged (%s)" % model)
		return
	load_path(SAMPLE_PATH)
	if not bridge.HasImage():
		fail.call("the bundled sample didn't load")
		return
	bridge.StartDenoise()
	var result: Array = await bridge.DenoiseFinished
	var denoised: Image = result[0]
	print("DORA SELFCHECK PASSED: %s · %d×%d denoised in %.2f s · noise σ %.4f → %.4f · model %s" % [
		OS.get_name(), denoised.get_width(), denoised.get_height(), result[5], result[2], result[3], bridge.ModelHash()])
	get_tree().quit(0)


## Loads an image or stack (res://, user:// or absolute path) with the file's own axes, and clears the results from
## any previous file. Public so tests and tools can drive the UI.
func load_path(path: String) -> void:
	_load(path, "")


## Opens the file waiting in the axes row with the axes chosen there (public for tests).
func open_with_chosen_axes() -> void:
	_load(_axes_path, axes_choice.get_item_text(axes_choice.selected))


## Loads with declared axes ("" for the file's own). A file that needs axes raises AxesNeeded instead (see below), and the
## file already on screen stays as it was. On success the load's PlaneShown has filled the raw panel and emptied the others.
func _load(path: String, axes: String) -> void:
	if bridge.LoadImageWithAxes(path, axes):
		axes_row.visible = false
		baseline_caption.text = "Bilateral baseline"
		dora_caption.text = "DORA"
		_has_result = false
		_report_path = ""
		_update_buttons(false)


## Puts an image in a panel, updating its texture in place when the size and format match (stepping through a stack
## creates no new textures), or making one otherwise.
func _show(view: TextureRect, image: Image) -> void:
	var texture := view.texture as ImageTexture
	if texture != null and texture.get_width() == image.get_width() and texture.get_height() == image.get_height() \
			and texture.get_format() == image.get_format():
		texture.update(image)
	else:
		view.texture = ImageTexture.create_from_image(image)


## Denoise button handler (also called by the smoke test).
func _on_denoise_pressed() -> void:
	bridge.StartDenoise()


## Shows the model description in the header, with the full text in a tooltip since it's usually truncated.
func _on_model_changed(description: String) -> void:
	model_label.text = description
	model_label.tooltip_text = description
	model_label.mouse_filter = Control.MOUSE_FILTER_PASS


## Sets the shared display window from the first plane's 0.5–99.5% quantiles, and the plane slider for a stack.
## One window for every plane and panel, so brightness changes between frames, or raw vs denoised, stay visible.
func _on_image_loaded(image: Image, low: float, high: float, description: String) -> void:
	_show(raw_view, image)
	display_material.set_shader_parameter("low", low)
	display_material.set_shader_parameter("high", high)
	raw_caption.text = "Raw · %s" % description
	var planes: int = bridge.PlaneCount()
	frame_row.visible = planes > 1
	frame_slider.max_value = max(planes - 1, 0)
	frame_slider.set_value_no_signal(0)
	log_line("📂 %s (display window %.3f–%.3f)" % [description, low, high])


## Shows one plane in every panel: raw, DORA and the middle view (baseline or residual), each texture updated in place.
func _on_plane_shown(raw: Image, denoised: Image, baseline: Image, residual: Image, bound: float, label: String) -> void:
	_show(raw_view, raw)
	if denoised != null:
		_show(dora_view, denoised)
	else:
		dora_view.texture = null
	_last_baseline = baseline
	_last_residual = residual
	_last_bound = bound
	plane_label.text = label
	_show_middle()


## Fills the middle panel with the chosen view: the baseline on the shared window, or the residual on its own ±bound.
func _show_middle() -> void:
	var residual: bool = middle_view.selected == MIDDLE_RESIDUAL
	baseline_view.material = residual_material if residual else display_material
	var image: Image = _last_residual if residual else _last_baseline
	if image == null:
		baseline_view.texture = null
		baseline_caption.text = "Residual (raw − DORA): denoise first" if residual else "Bilateral baseline"
		return
	_show(baseline_view, image)
	if residual:
		residual_material.set_shader_parameter("low", -_last_bound)
		residual_material.set_shader_parameter("high", _last_bound)
		baseline_caption.text = "Residual (raw − DORA) · gray = 0, ±%.4f" % _last_bound


## Offers the axes choice for a file that can't be opened with its own axes, with the pipeline's reason.
func _on_axes_needed(path: String, message: String) -> void:
	_axes_path = path
	axes_message.text = "%s: choose what its planes are, then open it again. (%s)" % [path.get_file(), message]
	axes_row.visible = true
	log_line("[color=#ffcc66]🧭 %s needs its axes: %s[/color]" % [path.get_file(), message])


## Proposes <stem>_denoised.tif beside the input; the dialog asks before replacing a file, and the bridge refuses the input.
func _on_save_result_pressed() -> void:
	save_dialog.current_path = bridge.DefaultSavePath()
	save_dialog.popup_centered_ratio(0.7)


## Remembers the saved result's report for Open report.
func _on_result_saved(output: String, report: String) -> void:
	_report_path = report
	log_line("💾 saved %s with its report %s" % [output, report.get_file()])
	_update_buttons(false)


## Opens the saved result's report in the system's browser (public for tests, which don't call it headless).
func open_report() -> void:
	if _report_path != "":
		OS.shell_open(_report_path)


## Fills the baseline and DORA panels and reports noise estimates. Lower σ is smoother, but not necessarily more faithful.
func _on_denoise_finished(denoised: Image, baseline: Image, noise_raw: float, noise_dora: float, noise_baseline: float, seconds: float) -> void:
	_has_result = true
	_show(dora_view, denoised)
	_last_baseline = baseline
	_show_middle()
	if middle_view.selected == MIDDLE_BASELINE:
		baseline_caption.text = "Bilateral baseline · est. σ %.4f" % noise_baseline
	_update_buttons(bridge.IsBusy())   # the bridge went idle (and updated the buttons) before this result arrived
	dora_caption.text = "DORA · est. σ %.4f (%.2fs)" % [noise_dora, seconds]
	log_line("✨ denoised in %.2fs · estimated noise σ: raw %.4f → bilateral %.4f, DORA %.4f" % [seconds, noise_raw, noise_baseline, noise_dora])


## Logs the outcome (the bridge's summary says whether weights were saved) and re-denoises with the new model.
func _on_training_finished(summary: String) -> void:
	log_line("🏁 training %s" % summary)
	if bridge.HasImage():
		bridge.StartDenoise()


## Logs the adaptation result and immediately shows its effect. The bridge is already idle when this signal fires.
func _on_adapt_finished(steps: int, first_loss: float, last_loss: float) -> void:
	log_line("🎯 adapted %d blind-spot steps · loss %.5f → %.5f (not saved yet)" % [steps, first_loss, last_loss])
	bridge.StartDenoise()


## Updates the status line, the progress bar and the controls for a background job. Until the job reports its first
## plane or epoch it is loading, checking the noise and routing: the bar moves without a value, so a large stack never
## looks stalled.
func _on_busy_changed(busy: bool, activity: String) -> void:
	_activity = activity
	status_label.text = ("Working: %s… (loading, checking the noise, routing)" % activity) if busy else "Ready"
	progress_bar.visible = busy
	progress_bar.indeterminate = busy
	progress_bar.value = 0
	_update_buttons(busy)


## Shows how far the running job is: planes of a denoise, or epochs of training.
func _on_progress(done: int, total: int, what: String) -> void:
	if not bridge.IsBusy():
		return   # a late report from a job that has already finished
	progress_bar.indeterminate = false
	progress_bar.max_value = max(total, 1)
	progress_bar.value = done
	status_label.text = "Working: %s… %s %d/%d" % [_activity, what, done, total]


## Shows a failed or refused request in red.
func _on_job_failed(message: String) -> void:
	log_line("[color=#ff7777]❌ %s[/color]" % message)


## While a job runs only Cancel works. Denoise and Adapt also need a loaded image.
func _update_buttons(busy: bool) -> void:
	var has_image: bool = bridge.HasImage()
	for b in [load_sample_button, open_button, train_synthetic_button, train_folder_button, save_button, axes_open_button]:
		b.disabled = busy
	denoise_button.disabled = busy or not has_image
	adapt_button.disabled = busy or not has_image
	save_result_button.disabled = busy or not _has_result
	open_report_button.disabled = busy or _report_path == ""
	cancel_button.disabled = not busy


## Writes a message to the console (as-is, BBCode rendered) and to the on-screen log (emoji stripped).
func log_line(message: String) -> void:
	print_rich(message)
	log_view.append_text(_emoji.sub(message, "", true).strip_edges() + "\n")
