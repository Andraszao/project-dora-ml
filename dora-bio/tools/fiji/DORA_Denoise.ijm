// DORA_Denoise.ijm: denoise the active image or hyperstack in Fiji / ImageJ with DORA's command-line tool (brick 43).
//
// Install: copy this file into Fiji.app/plugins/ (or any folder under it) and restart Fiji: it appears as
// Plugins › DORA Denoise. Or open it and press Run.
//
// It saves a copy of the active image to a temporary TIFF (ImageJ's header keeps channels, slices, frames and the pixel
// size), runs `dora-bio denoise` on it, and opens the result: 32-bit, in the input's intensity units, with the same
// dimensions, calibration and display ranges. The run's HTML report is written beside the result and its path goes to
// the Log. The active image itself is never changed or saved.
//
// The first run asks where the dora-bio executable and the model (.bin: the one the app ships, or one `dora-bio train`
// made) are, and remembers both. For scripting and headless runs (no dialog is ever shown when arguments are given):
//   java -Djava.awt.headless=true -jar ij.jar -batch DORA_Denoise.ijm "in=IMAGE.tif dora=PATH weights=MODEL.bin"
// Arguments (values without spaces): in=FILE (open this instead of using the active image), dora=PATH, weights=PATH,
// correlated=PATH (a routed pair's second model, for noise correlated between pixels), out=FOLDER (default: ImageJ's
// temp folder).

args = getArgument();
scripted = false;
if (args != "") scripted = true;

dora = option(args, "dora", call("ij.Prefs.get", "dora.path", ""));
if (dora == "" || !File.exists(dora)) {
	if (scripted) exit("DORA: dora=PATH to the dora-bio executable is needed (no dialogs when arguments are given).");
	dora = File.openDialog("Where is the dora-bio executable?");
	if (dora == "") exit();
}
weights = option(args, "weights", call("ij.Prefs.get", "dora.weights", ""));
if (weights == "" || !File.exists(weights)) {
	if (scripted) exit("DORA: weights=PATH to a DORA model (.bin) is needed (no dialogs when arguments are given).");
	weights = File.openDialog("Which DORA model (.bin)?");
	if (weights == "") exit();
}
correlated = option(args, "correlated", "");
if (correlated != "" && !File.exists(correlated)) exit("DORA: no model at correlated=" + correlated);
if (!scripted) { call("ij.Prefs.set", "dora.path", dora); call("ij.Prefs.set", "dora.weights", weights); }

inputFile = option(args, "in", "");
if (inputFile != "") {
	if (!File.exists(inputFile)) exit("DORA: no image at in=" + inputFile);
	open(inputFile);
}
if (nImages == 0) exit("DORA: open an image or stack first.");

folder = option(args, "out", getDirectory("temp"));
if (!endsWith(folder, File.separator) && !endsWith(folder, "/")) folder = folder + File.separator;
if (!File.isDirectory(folder)) exit("DORA: no folder at out=" + folder);

source = getImageID();
title = getTitle();
base = File.getNameWithoutExtension(title);
stem = replace(base, "[^A-Za-z0-9._-]", "_");
stamp = d2s(getTime(), 0);
input = folder + "dora_in_" + stamp + ".tif";
output = folder + stem + "_denoised_" + stamp + ".tif";
report = folder + stem + "_denoised_" + stamp + "_report.html";

// A duplicate is saved, so the open image keeps its title, path and unsaved state.
wasBatch = is("Batch Mode");
setBatchMode(true);
run("Duplicate...", "title=dora_copy duplicate");
saveAs("Tiff", input);
close();
setBatchMode(wasBatch);

// --errors-to-stdout: exec() returns only standard output, so dora-bio's error message would otherwise be lost.
showStatus("DORA: denoising " + title + "...");
if (correlated == "")
	said = exec(dora, "denoise", "--errors-to-stdout", "--weights", weights, "--in", input, "--out", output, "--report", report);
else
	said = exec(dora, "denoise", "--errors-to-stdout", "--weights", weights, "--weights-correlated", correlated, "--in", input, "--out", output, "--report", report);
deleted = File.delete(input);
if (!File.exists(output)) exit("DORA could not denoise " + title + ":\n \n" + said);
print(said);

// The output is in the input's units, so the input's display range shows both alike (one per channel).
selectImage(source);
Stack.getDimensions(width, height, channels, slices, frames);
mins = newArray(channels);
maxs = newArray(channels);
for (c = 1; c <= channels; c++) {
	if (channels > 1) Stack.setChannel(c);
	getMinAndMax(lo, hi);
	mins[c - 1] = lo;
	maxs[c - 1] = hi;
}
open(output);
rename(base + "_denoised");
for (c = 1; c <= channels; c++) {
	if (channels > 1) Stack.setChannel(c);
	setMinAndMax(mins[c - 1], maxs[c - 1]);
}
if (channels > 1) Stack.setChannel(1);
print("DORA: " + title + " -> " + output);
print("DORA report: " + report);

// The value of key=VALUE in the arguments (spaces separate them; values may not contain spaces), else the fallback.
function option(args, key, fallback) {
	parts = split(args, " ");
	for (i = 0; i < parts.length; i++)
		if (startsWith(parts[i], key + "=")) return substring(parts[i], lengthOf(key) + 1);
	return fallback;
}
