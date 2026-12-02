# DORA quickstart for pilot users

*The bundled sample and model are synthetic (see the README): for your own data, adapt or train on it first.*

DORA denoises fluorescence microscopy images and stacks on your own computer: nothing is uploaded. This page is for the
desktop app; the command-line tool (`dora-bio`) does the same work in scripts.

## 1. Open it

DORA's downloads are not code-signed yet, so your system will warn you the first time. Each step below is a one-off.

- **Windows** (64-bit). Unzip the folder and keep its files together: `DORA.exe` is the program and `DORA.pck` its
  data (DORA, the model and the sample). Run `DORA.exe`. If SmartScreen says "Windows protected your PC", click
  **More info**, then **Run anyway**. **Smart App Control** (Windows 11) is stricter: while it is on, it blocks every
  unsigned program without a reputation, with no "Run anyway", and that includes DORA's command-line tool. Until DORA's
  builds are code-signed, a machine with Smart App Control on needs your IT department to allow DORA, or DORA run from
  its source code with Microsoft's .NET (`dotnet run --project tools/DoraBio.Cli -- …`, see the README), whose `dotnet`
  program is signed.
- **macOS** (one app for Apple silicon and Intel, macOS 11 or later). Unzip `DORA.zip`, move `DORA.app` to Applications,
  then **right-click → Open** and confirm (double-clicking only offers "Move to Bin" the first time; on macOS 15 and later,
  open it once, then allow it under **System Settings → Privacy & Security → Open Anyway**). If macOS says the app "is
  damaged", it has kept the download's quarantine flag: in Terminal, run
  `xattr -dr com.apple.quarantine /Applications/DORA.app`, then open it again. The app is ad-hoc signed, not notarized.
- **Linux** (x86-64). Run `./DORA.x86_64` (after `chmod +x DORA.x86_64` if your download lost the executable bit).

Each download is self-contained (one program on Linux and macOS; the program and its data file on Windows): no .NET,
Godot or Python to install. To check a copy works, run it once
from a terminal with `--headless -- --selfcheck` (on Windows, `DORA.console.exe --headless -- --selfcheck`): it denoises
the bundled synthetic sample and prints `DORA SELFCHECK PASSED`. That's what CI runs on each system for every build.

## 2. Denoise

1. **Open image…** and pick a TIFF (8, 16 or 32-bit; a single image or a stack) or a PNG.
   - A stack opens on its first plane; the **Plane** slider steps through the rest, one plane read at a time, so long
     movies open instantly.
   - An OME-TIFF asks what its planes are: pick **TYX** for a time-lapse, **ZYX** for a volume or **CYX** for channels,
     then **Open with these axes**. Fiji's *Save As → Tiff* writes the header DORA reads, so files saved from Fiji open
     without asking.
2. **Denoise.** Every plane goes through DORA and the classical bilateral filter (for comparison).
3. **Look at the residual** before you measure: switch the middle panel to **Residual (raw − DORA)**. Mid-gray is zero.
   It should look like grain; anything you can recognize in it (edges, outlines, texture) is signal DORA removed.
4. If the result is too smooth or too noisy for this microscope, **Adapt to sample** fine-tunes the model on the plane
   on screen, then denoises again. **Save weights** keeps the adapted model for next time.

## 3. Save

**Save result…** proposes `<your file>_denoised.tif` next to the input. It never overwrites the input. The saved file:

- is 32-bit float, in your input's intensity units (no rescaling, no 8-bit);
- keeps the input's ImageJ header (frames, slices, channels, unit, frame interval) and pixel size, so Fiji opens it
  with the same calibration;
- names the DORA version and model that made it in its TIFF *Software* tag.

Beside it, `<your file>_denoised_report.html` records what was done: the input's checksum, storage and pixel size, the
model and its settings, and the residual checks. **Open report** shows it in your browser; it needs no internet and can
be sent to a colleague as it is. Its last section is a Methods paragraph you can paste into a paper or a lab notebook:
the DORA build, the model and how it was trained, and the files' checksums, as one plain paragraph.

## 4. From Fiji (optional)

`tools/fiji/DORA_Denoise.ijm` sends the active image or hyperstack through the command-line `dora-bio` and opens the
result beside it: same channels, slices, frames and pixel size, 32-bit in the input's units, with the run's report saved
next to it (its path goes to the Log). Copy the file into `Fiji.app/plugins/` and restart Fiji; it appears as
**Plugins › DORA Denoise**. The first run asks where `dora-bio` and the model (`.bin`) are, and remembers both. Your open
image is never changed or saved. On a locked-down Windows machine the unsigned `dora-bio.exe` meets the same Smart App
Control rules as the app (above).

## 5. A watch folder (optional, command line)

On an acquisition PC, `dora-bio watch --weights MODEL.bin --in D:\acquisition --out D:\denoised` denoises each image
the microscope software finishes writing into the first folder, into the second. It waits until a file stops changing
(two checks 2 s apart; `--poll-ms` sets the gap) and, on Windows, until the software has closed it. Each result appears
under its final name only when complete, so an analysis script reading the output folder never sees half a stack.
Nothing is ever overwritten, and your raw files are never moved or changed. Add `--report` for a report beside each
result; Ctrl+C stops it. If the files arrive over a network share, use a longer `--poll-ms`, such as 10000.

## What DORA can't tell you

Without a clean reference image nobody can measure how close the output is to the truth. The residual and the report
catch the common failures (removed structure, a brightness shift); they can't prove their absence. Keep your raw data,
and compare intensities only between images denoised with the same model.

`dora-bio pair-check --first A.tif --second B.tif --weights MODEL.bin` estimates the error without a reference, from two
captures of the same still field. It failed its own test on real data that bleaches and drifts (every result says so
first), so treat it as a hint: register drifting captures first, and take its warnings seriously.
