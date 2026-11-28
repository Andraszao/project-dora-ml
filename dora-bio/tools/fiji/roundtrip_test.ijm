// Gate 43's headless round trip for DORA_Denoise.ijm (brick 43). Run by bricks.sh, not by users:
//   java -Djava.awt.headless=true -jar ij.jar -batch roundtrip_test.ijm "dir=FOLDER/ macro=DORA_Denoise.ijm dora=PATH weights=MODEL.bin"
// ImageJ itself writes a calibrated 16-bit hyperstack (2 channels, 3 slices, 2 frames), the macro denoises it through
// dora-bio, and this reopens the result and prints both images' dimensions, calibration and bit depth for the gate.

args = getArgument();
dir = option(args, "dir");
setBatchMode(true);
newImage("hyper", "16-bit grayscale-mode", 96, 80, 2, 3, 2);
run("Properties...", "channels=2 slices=3 frames=2 pixel_width=0.13 pixel_height=0.13 voxel_depth=0.5 unit=micron");
run("Macro...", "code=[v = 400 + 300 * (sin(x / 6) * cos(y / 9) + 1) + 40 * z] stack");
run("Add Specified Noise...", "stack standard=60");
saveAs("Tiff", dir + "hyper.tif");
print("roundtrip in:  " + describe());
close("*");

runMacro(option(args, "macro"), "in=" + dir + "hyper.tif dora=" + option(args, "dora") + " weights=" + option(args, "weights") + " out=" + dir);
close("*");
list = getFileList(dir);
found = "";
for (i = 0; i < list.length; i++)
	if (startsWith(list[i], "hyper_denoised_") && endsWith(list[i], ".tif")) found = dir + list[i];
if (found == "") exit("roundtrip: no denoised file in " + dir);
open(found);
print("roundtrip out: " + describe());
for (i = 0; i < list.length; i++)
	if (startsWith(list[i], "hyper_denoised_") && endsWith(list[i], "_report.html")) print("roundtrip report: " + list[i]);

function describe() {
	Stack.getDimensions(w, h, c, z, t);
	getVoxelSize(pw, ph, pd, unit);
	return "" + w + "x" + h + " c" + c + " z" + z + " t" + t + " pixel " + d2s(pw, 4) + " " + unit + " depth " + d2s(pd, 4) + " " + bitDepth() + "-bit";
}

function option(args, key) {
	parts = split(args, " ");
	for (i = 0; i < parts.length; i++)
		if (startsWith(parts[i], key + "=")) return substring(parts[i], lengthOf(key) + 1);
	exit("roundtrip: missing " + key + "=");
}
