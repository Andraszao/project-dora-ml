extends Node
## Gate 42's headless test of the app at pilot level (brick 42). Build the C# assembly, then run:
##   cd godot && dotnet build && godot --headless --path . res://tests/app_test.tscn
## Drives Main.tscn the way a pilot user would: opens a calibrated ImageJ time-lapse, steps its frames (one display
## texture updated in place), denoises, looks at the residual, adapts (routed), tries to save over the input (refused),
## saves next to it with the report, opens another file (fresh optimizer), and opens an OME-XML stack through the axes
## choice. Exits 0 on success, 1 on the first failure; a watchdog fails a step that hangs. Lines starting "APP " name
## the files gate 42 checks with an independent reader.

const TIMEOUT_SECONDS := 240.0
const MOVIE := "res://tests/fixtures/calibrated_movie.tif"
const OME := "res://tests/fixtures/ome_z4.tif"

## Set by the first failure, so later checks and the watchdog don't report twice.
var _failed := false
## The last JobFailed message, for checking refusals.
var _last_failure := ""
## The raw plane of the last PlaneShown (headless Godot's dummy renderer doesn't give texture contents back).
var _last_raw: Image
## Every Progress report, as [done, total, what].
var _progress: Array = []


## Runs the whole scenario; each step awaits the bridge's real signals, as the UI does.
func _ready() -> void:
	get_tree().create_timer(TIMEOUT_SECONDS).timeout.connect(func(): _fail("timed out"))
	var main: Control = load("res://scenes/Main.tscn").instantiate()
	add_child(main)
	await get_tree().process_frame
	var bridge: Node = main.bridge
	bridge.JobFailed.connect(func(message): _last_failure = message)
	bridge.PlaneShown.connect(func(raw, _denoised, _baseline, _residual, _bound, _label): _last_raw = raw)
	bridge.Progress.connect(func(done, total, what): _progress.append([done, total, what]))

	# A stack opens on its first plane, with the slider for the rest.
	main.load_path(MOVIE)
	if not _check(bridge.HasImage() and bridge.PlaneCount() == 6, "the time-lapse opens with its 6 planes"): return
	if not _check(main.frame_row.visible and int(main.frame_slider.max_value) == 5, "the plane slider spans the 6 planes"): return
	if not _check(main.plane_label.text == "T 1/6", "the plane label says where the plane sits (%s)" % main.plane_label.text): return

	# Stepping reads one plane and updates the same texture in place: no texture per frame.
	var raw_texture: Texture2D = main.raw_view.texture
	var first: PackedByteArray = _last_raw.get_data()
	main.frame_slider.value = 3
	if not _check(bridge.CurrentPlane() == 3 and main.plane_label.text == "T 4/6", "the slider shows plane 4 (%s)" % main.plane_label.text): return
	if not _check(main.raw_view.texture == raw_texture, "the raw panel's texture is updated in place"): return
	if not _check(_last_raw.get_data() != first and _last_raw.get_width() == 64, "with the new plane's pixels"): return

	# Denoise: every plane through the pipeline; the panels show the plane on screen from the files written. The progress
	# bar moves without a value while the job loads and routes, then counts the planes.
	main._on_denoise_pressed()
	if not _check(main.progress_bar.visible and main.progress_bar.indeterminate, "the progress bar shows the job starting"): return
	await bridge.DenoiseFinished
	await get_tree().process_frame
	if not _check(_progress.size() == 6 and _progress[-1] == [6, 6, "plane"], "progress came plane by plane (%s)" % str(_progress)): return
	if not _check(not main.progress_bar.visible, "and the bar is gone when the job ends"): return
	var dora_texture: Texture2D = main.dora_view.texture
	if not _check(dora_texture != null and dora_texture.get_width() == 64, "the DORA panel shows the denoised plane"): return
	if not _check(not main.save_result_button.disabled, "Save result is enabled once there is a result"): return
	main.middle_view.select(main.MIDDLE_RESIDUAL)
	main._show_middle()
	if not _check(main.baseline_view.material == main.residual_material and main.baseline_view.texture != null,
			"the residual view uses its own zero-centred window"): return
	if not _check(main.baseline_caption.text.begins_with("Residual"), "and says so (%s)" % main.baseline_caption.text): return
	main.frame_slider.value = 1
	if not _check(main.dora_view.texture == dora_texture and main.plane_label.text == "T 2/6", "stepping after a denoise updates DORA's texture in place"): return

	# Adapt: the network this plane's noise routes to (independent: the main one); nothing held between clicks.
	bridge.StartAdapt(3)
	await bridge.AdaptFinished
	if not _check(bridge.LastAdaptedNetwork() == "independent", "adaptation went to the main network (independent noise)"): return
	if not _check(bridge.AdaptationSteps() == 3 and bridge.AdaptationWorkspacesHeld() == 0, "3 steps taken, no workspaces held after the click"): return
	await bridge.DenoiseFinished   # the UI re-denoises after adapting
	await get_tree().process_frame
	if not _check(not bridge.IsBusy(), "the bridge is idle again"): return

	# Save: never over the input; next to it as <stem>_denoised.tif, with the report beside it.
	var input: String = bridge.InputFile()
	if not _check(bridge.DefaultSavePath().ends_with("calibrated_movie_denoised.tif"), "Save proposes <stem>_denoised.tif (%s)" % bridge.DefaultSavePath()): return
	if not _check(not bridge.SaveResult(input) and _last_failure.contains("overwrite the raw data"), "saving over the input is refused (%s)" % _last_failure): return
	var target := ProjectSettings.globalize_path("user://app_test/calibrated_movie_denoised.tif")
	DirAccess.make_dir_recursive_absolute(target.get_base_dir())
	if not _check(bridge.SaveResult(target), "the result saves next to the input"): return
	var report: String = bridge.SavedReportPath()
	if not _check(FileAccess.file_exists(target) and report == target.get_basename() + "_report.html" and FileAccess.file_exists(report),
			"the report is saved beside it"): return
	if not _check(not main.open_report_button.disabled, "Open report is enabled"): return
	print("APP INPUT: ", ProjectSettings.globalize_path(MOVIE))
	print("APP SAVED: ", target)
	print("APP REPORT: ", report)
	print("APP MODEL HASH: ", bridge.ModelHash())

	# Another file: adaptation starts over (no momentum from the last sample), and a single image has no slider.
	main.load_path(main.SAMPLE_PATH)
	if not _check(bridge.AdaptationSteps() == 0, "another file starts adaptation with fresh optimizer state"): return
	if not _check(not main.frame_row.visible and bridge.PlaneCount() == 1, "a single image has no plane slider"): return

	# An OME-XML stack: refused with its own axes, then opened through the inline choice.
	main.load_path(OME)
	if not _check(main.axes_row.visible and main.axes_message.text.contains("OME-XML"), "an OME-XML stack asks for its axes"): return
	if not _check(bridge.PlaneCount() == 1, "and the previous file stays loaded meanwhile"): return
	main.axes_choice.select(2)   # ZYX
	main.open_with_chosen_axes()
	if not _check(bridge.PlaneCount() == 4 and not main.axes_row.visible, "the chosen axes open it"): return
	if not _check(main.plane_label.text == "Z 1/4", "as a volume (%s)" % main.plane_label.text): return

	print("APP TEST PASSED")
	get_tree().quit(0)


## Prints "ok: …" and returns true, or fails the run. Use as `if not _check(...): return`.
func _check(condition: bool, what: String) -> bool:
	if _failed:
		return false
	if condition:
		print("  ok: ", what)
		return true
	_fail(what)
	return false


## Reports the failure once and quits with exit code 1 (what bricks.sh gate 42 looks for).
func _fail(what: String) -> void:
	if _failed:
		return
	_failed = true
	printerr("APP TEST FAILED: ", what)
	get_tree().quit(1)
