#!/usr/bin/env python3
"""Regenerates the app test's fixtures (brick 42) with an independent writer, tifffile:

    python3 -I make_app_fixtures.py [OUT_DIR]   # default: this directory; needs NumPy and tifffile 2026.10.15

  calibrated_movie.tif  an ImageJ time-lapse, 6 frames of 64 x 64 uint16 (axes TYX), 0.65 um pixels, 0.5 s per frame:
                        a background of 100, a few Gaussian spots drifting by one pixel a frame, and Poisson noise
                        (independent between pixels, seed 42). The app test opens it, steps its frames, denoises, adapts
                        and saves it; gate 42 checks the saved copy keeps its header and pixel size.
  ome_z4.tif            a copy of tests/DoraBio.Core.Tests/Fixtures/ome_z4.tif (4 planes with OME-XML, axes ZYX): the
                        app must ask for its axes rather than take the planes as frames.
"""
import os
import shutil
import sys

import numpy as np
import tifffile

here = sys.argv[1] if len(sys.argv) > 1 else os.path.dirname(os.path.abspath(__file__))
rng = np.random.default_rng(42)
y, x = np.mgrid[0:64, 0:64]
spots = [(20, 18, 900), (40, 44, 1400), (12, 50, 700), (50, 14, 1100)]
frames = []
for t in range(6):
    clean = np.full((64, 64), 100.0)
    for cy, cx, peak in spots:
        clean += peak * np.exp(-((y - cy) ** 2 + (x - cx - t) ** 2) / (2 * 2.5 ** 2))
    frames.append(rng.poisson(clean).astype(np.uint16))
tifffile.imwrite(os.path.join(here, "calibrated_movie.tif"), np.stack(frames), imagej=True,
                 resolution=(1 / 0.65, 1 / 0.65), metadata={"axes": "TYX", "unit": "um", "finterval": 0.5})
source = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "..", "tests", "DoraBio.Core.Tests", "Fixtures", "ome_z4.tif")
shutil.copyfile(source, os.path.join(here, "ome_z4.tif"))
