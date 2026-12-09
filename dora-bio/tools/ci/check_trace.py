#!/usr/bin/env python3
"""Gate 57: read `dora-bio trace` folders with the standard library alone, as an outside reader would.

For each folder: trace.json names the format and every file; each .f32 file holds exactly its shape in float32; the
output is the input minus the last layer bit for bit (or the last layer itself, for a network without the residual);
for the dilated network, the first and last convolutions recompute from what they read and parameters.f32 (3 x 3
cross-correlation, zero padding = dilation, weights [out][in][ky][kx] then biases, ReLU on every layer but the last)
to float32 rounding; and the noise check and normalization are recorded.

usage: check_trace.py DIR [DIR ...]
"""
import json
import struct
import sys
from array import array


def floats(path):
    values = array("f")
    with open(path, "rb") as f:
        data = f.read()
    if len(data) % 4:
        raise SystemExit(f"{path}: {len(data)} bytes is not a whole number of float32 values")
    values.frombytes(data)
    if sys.byteorder != "little":
        values.byteswap()
    return values


def f32(x):
    """Round a Python float (double) to float32, as C#'s float arithmetic would."""
    return struct.unpack("<f", struct.pack("<f", x))[0]


def conv(read, c_in, h, w, params, layer, relu, pixels):
    """One 3x3 dilated cross-correlation (zero padding = dilation) at the given output pixels, in double."""
    d, wo, bo, c_out = layer["dilation"], layer["weight_offset"], layer["bias_offset"], layer["channels"]
    out = {}
    for (y, x) in pixels:
        for oc in range(c_out):
            s = params[bo + oc]
            for ic in range(c_in):
                for ky in range(3):
                    yy = y + (ky - 1) * d
                    if yy < 0 or yy >= h:
                        continue
                    for kx in range(3):
                        xx = x + (kx - 1) * d
                        if 0 <= xx < w:
                            s += params[wo + ((oc * c_in + ic) * 3 + ky) * 3 + kx] * read[(ic * h + yy) * w + xx]
            out[(oc, y, x)] = max(s, 0.0) if relu else s
    return out


def check(folder):
    with open(f"{folder}/trace.json", encoding="utf-8") as f:
        meta = json.load(f)
    assert meta["format"] == "dora-bio-trace" and meta["version"] == 1, "format and version"
    h, w = meta["input"]["height"], meta["input"]["width"]
    norm = meta["input"]["normalization"]
    assert norm["high"] > norm["low"], "a normalization map with high > low"
    check_ = meta["input"]["noise_check"]
    assert check_ is None or isinstance(check_["correlated"], bool), "the noise check's verdict"
    x_in = floats(f"{folder}/{meta['input']['file_normalized']}")
    y_out = floats(f"{folder}/{meta['output_file']}")
    params = floats(f"{folder}/{meta['network']['parameters_file']}")
    assert len(x_in) == h * w and len(y_out) == h * w, "input and output are one plane each"
    assert len(params) == meta["network"]["parameter_count"], "parameters.f32 holds every parameter"

    layers = meta["layers"]
    values = []
    for i, layer in enumerate(layers):
        assert layer["index"] == i and layer["file"] == f"layer_{i:02d}_{layer['name']}.f32", f"layer {i}'s name"
        v = floats(f"{folder}/{layer['file']}")
        expected = layer["channels"] * layer["height"] * layer["width"]
        assert len(v) == expected, f"{layer['file']}: {len(v)} values, shape says {expected}"
        assert layer["height"] == h >> layer["level"] and layer["width"] == w >> layer["level"], f"{layer['file']}: size of level {layer['level']}"
        assert layer["relu"] == (i < len(layers) - 1), f"{layer['file']}: ReLU on every layer but the last"
        if layer["relu"]:
            assert min(v) >= 0, f"{layer['file']}: negative values after ReLU"
        values.append(v)

    last = values[-1]
    if meta["network"]["output_rule"] == "output = input - last layer":
        bad = sum(1 for a, r, o in zip(x_in, last, y_out) if f32(a - r) != o)
    else:
        bad = sum(1 for r, o in zip(last, y_out) if r != o)
    assert bad == 0, f"{bad} output pixels differ from the rule '{meta['network']['output_rule']}'"

    if meta["network"]["architecture"] == "dilated":
        # Every 7th pixel of the first and last layers, edges included, recomputed in double.
        pixels = [(y, x) for y in range(0, h, 7) for x in range(0, w, 7)] + [(h - 1, w - 1), (0, w - 1), (h - 1, 0)]
        worst = 0.0
        for i in (0, len(layers) - 1):
            layer = layers[i]
            read, c_in = (x_in, 1) if i == 0 else (values[i - 1], layers[i - 1]["channels"])
            assert layer["in_channels"] == c_in, f"layer {i} reads {c_in} channels"
            for (oc, y, x), s in conv(read, c_in, h, w, params, layer, layer["relu"], pixels).items():
                got = values[i][(oc * h + y) * w + x]
                worst = max(worst, abs(got - s) / max(1.0, abs(s)))
        assert worst < 1e-5, f"a recomputed layer differs by {worst:.2e} (relative)"
    print(f"{folder}: {len(layers)} layers, {meta['network']['architecture']}, output rule holds on all {h * w} pixels; "
          f"noise check {'none' if check_ is None else ('correlated' if check_['correlated'] else 'independent')}")


def main():
    if len(sys.argv) < 2:
        raise SystemExit(__doc__)
    for folder in sys.argv[1:]:
        try:
            check(folder)
        except AssertionError as e:
            raise SystemExit(f">> {folder}: {e}")
        except (OSError, KeyError, ValueError) as e:
            raise SystemExit(f">> {folder}: unreadable trace ({e})")


if __name__ == "__main__":
    main()
