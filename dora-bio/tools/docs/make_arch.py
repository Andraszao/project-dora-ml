"""DORA v2 architecture sheet: two landscape A4 pages (the system, the default denoising model).

    python3 -I tools/docs/make_arch.py docs/architecture.pdf --weights W.bin --weights-correlated W.correlated.bin

Run from dora-bio/ after `dotnet build tools/DoraBio.Cli -c Release`. The two weights files are any pair the routed
Noise2Void default trains (`dora-bio train --mode n2v` on data with both kinds of noise gives `W.bin` and
`W.correlated.bin`; brick 44 used runs/q19/fmd_unet_indep.bin and runs/p3/n2v_corr.bin). The numbers on page 2
(architecture, parameter counts, receptive fields, the recipe) come from `dora-bio info` at run time, the gate count from
bricks.sh, and the stamp from git: the commit checked out, marked when the code differs from it. The layout is placed by
hand for a depth-2 U-Net and a 7-layer dilated network; anything else stops with a message instead of drawing a wrong
picture. Needs reportlab and the DejaVu fonts. Not a gate: CI doesn't run it.
"""
import re
import subprocess
import sys
from reportlab.lib.pagesizes import A4, landscape
from reportlab.pdfgen import canvas
from reportlab.platypus import Paragraph
from reportlab.lib.styles import ParagraphStyle
from reportlab.lib.colors import HexColor
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont

pdfmetrics.registerFont(TTFont("Sans", "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"))
pdfmetrics.registerFont(TTFont("Sans-Bold", "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"))
from reportlab.pdfbase.pdfmetrics import registerFontFamily
registerFontFamily("Sans", normal="Sans", bold="Sans-Bold", italic="Sans", boldItalic="Sans-Bold")

CLI = ["dotnet", "tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll"]


def run(args):
    return subprocess.run(args, check=True, capture_output=True, text=True).stdout.strip()


def describe(weights):
    """`dora-bio info --weights`: the architecture line and the parameter count."""
    out = run(CLI + ["info", "--weights", weights])
    fields = {k.strip(): v for k, v in (line.split(" : ", 1) for line in out.splitlines() if " : " in line)}
    return fields["architecture"].strip(), int(fields["parameters"].strip().replace(",", ""))


def facts(weights, correlated):
    """Every number the pages print, read from the code's own tools."""
    unet_arch, unet_params = describe(weights)
    dil_arch, dil_params = describe(correlated)
    m = re.fullmatch(r"U-Net, depth (\d+), ([\d→]+) features, (\d+) conv layers, receptive field up to (\d+)px", unet_arch)
    if not m:
        sys.exit(f"{weights}: not a plain U-Net ({unet_arch})")
    depth, feats, unet_layers, unet_rf = int(m[1]), [int(x) for x in m[2].split("→")], int(m[3]), int(m[4])
    m = re.fullmatch(r"(\d+) conv layers × (\d+) features, dilations \[([\d,]+)\], receptive field (\d+)px", dil_arch)
    if not m:
        sys.exit(f"{correlated}: not a plain dilated network ({dil_arch})")
    dil_layers, dil_feats, dils, dil_rf = int(m[1]), int(m[2]), [int(x) for x in m[3].split(",")], int(m[4])
    if depth != 2 or dil_layers != 7:
        sys.exit(f"the layout is drawn for a depth-2 U-Net and 7 dilated layers, not depth {depth} and {dil_layers} layers")
    route = run(CLI + ["info", "--default-n2v-route"])
    m = re.fullmatch(r"auto: independent → unet(\d+) select=(\w+) patience=(\d+) keep=(\w+); "
                     r"correlated → dilated(\d+) struct=([\w-]+) select=(\w+) patience=(\d+) keep=(\w+)", route)
    if not m:
        sys.exit(f"the routed default isn't the one this sheet describes: {route}")
    if int(m[1]) != feats[0] or int(m[5]) != dil_feats:
        sys.exit(f"the weights ({feats[0]}, {dil_feats} features) aren't the routed default's ({m[1]}, {m[5]})")
    gates = len(re.findall(r"^gate_\d+\(\)", open("bricks.sh", encoding="utf-8").read(), re.M))
    commit = run(["git", "rev-parse", "--short", "HEAD"])
    dirty = subprocess.run(["git", "diff", "--quiet", "HEAD", "--", "src", "tools/DoraBio.Cli", "godot", "bricks.sh"]).returncode
    return dict(depth=depth, feats=feats, unet_layers=unet_layers, unet_rf=unet_rf, unet_params=unet_params,
                dil_layers=dil_layers, dil_feats=dil_feats, dils=dils, dil_rf=dil_rf, dil_params=dil_params,
                unet_keep=m[4], unet_patience=int(m[3]), struct=m[6], dil_keep=m[9], dil_patience=int(m[8]),
                route=route, gates=gates, stamp=commit + (" plus uncommitted changes" if dirty else ""))


W, H = landscape(A4)
INK = HexColor("#1f2933")
MUTED = HexColor("#52606d")
LINE = HexColor("#7b8794")
FILL = {
    "entry": (HexColor("#fff4e0"), HexColor("#c9862c")),
    "pipe": (HexColor("#e3ecfa"), HexColor("#3d6bb3")),
    "core": (HexColor("#f5f7fa"), HexColor("#9aa5b1")),
    "mod": (HexColor("#ffffff"), HexColor("#7b8794")),
    "out": (HexColor("#e6f4ea"), HexColor("#3f8f5a")),
    "gate": (HexColor("#eeeef6"), HexColor("#6c6ca8")),
    "unet": (HexColor("#e3ecfa"), HexColor("#3d6bb3")),
    "dil": (HexColor("#fbe9e7"), HexColor("#b5523b")),
    "step": (HexColor("#ffffff"), HexColor("#7b8794")),
}

TITLE = ParagraphStyle("t", fontName="Sans-Bold", fontSize=9, leading=11, textColor=INK)
BODY = ParagraphStyle("b", fontName="Sans", fontSize=7.3, leading=9.1, textColor=INK)
SMALL = ParagraphStyle("s", fontName="Sans", fontSize=6.6, leading=8.2, textColor=MUTED)


def box(c, x, y, w, h, kind, title=None, lines=(), pad=6, radius=5, style=BODY):
    fill, stroke = FILL[kind]
    c.setFillColor(fill); c.setStrokeColor(stroke); c.setLineWidth(1)
    c.roundRect(x, y, w, h, radius, stroke=1, fill=1)
    top = y + h - pad
    for text, st in ([(title, TITLE)] if title else []) + [(l, style) for l in lines]:
        p = Paragraph(text, st)
        _, ph = p.wrap(w - 2 * pad, h)
        top -= ph
        if top < y + pad - 1:
            sys.exit(f"text overflows box '{title}': {text[:40]}")
        p.drawOn(c, x + pad, top)
        top -= 2.5


def arrow(c, x1, y1, x2, y2, color=LINE, width=1.2, head=5):
    import math
    c.setStrokeColor(color); c.setFillColor(color); c.setLineWidth(width)
    a = math.atan2(y2 - y1, x2 - x1)
    bx, by = x2 - head * math.cos(a), y2 - head * math.sin(a)
    c.line(x1, y1, bx, by)
    p = c.beginPath()
    p.moveTo(x2, y2)
    p.lineTo(bx + head * 0.55 * math.sin(a), by - head * 0.55 * math.cos(a))
    p.lineTo(bx - head * 0.55 * math.sin(a), by + head * 0.55 * math.cos(a))
    p.close()
    c.drawPath(p, stroke=0, fill=1)


def heading(c, title, subtitle):
    c.setFillColor(INK); c.setFont("Sans-Bold", 15); c.drawString(30, H - 36, title)
    c.setFillColor(MUTED); c.setFont("Sans", 8); c.drawString(30, H - 50, subtitle)


def footer(c, text, page):
    p = Paragraph(text, SMALL)
    _, ph = p.wrap(W - 100, 40)
    p.drawOn(c, 30, 12)
    c.setFillColor(MUTED); c.setFont("Sans", 6.6); c.drawRightString(W - 30, 12, f"{page} / 2")


def page_system(c, f):
    heading(c, "DORA v2 (dora-bio): system architecture",
            f"How the pieces fit together. Generated from commit {f['stamp']}. Dependencies point toward the core.")

    # Row 1: entry points
    y1, h1, bw = 450, 76, 248
    xs = [30, 297, 564]
    box(c, xs[0], y1, bw, h1, "entry", "Fiji / ImageJ macro",
        ["<font face='Sans-Bold'>tools/fiji/DORA_Denoise.ijm</font>",
         "Sends the active image or hyperstack through the dora-bio executable and back, with the same "
         "dimensions and calibration and the report beside it."])
    box(c, xs[1], y1, bw, h1, "entry", "dora-bio command line",
        ["<font face='Sans-Bold'>tools/DoraBio.Cli</font>, also built as one self-contained executable",
         "denoise, train, info, diagnose, the evaluation commands and more. Only maps its options to a "
         "DenoiseRequest or TrainRequest: it makes no decisions of its own."])
    box(c, xs[2], y1, bw, h1, "entry", "Desktop app (Godot 4.5 .NET)",
        ["<font face='Sans-Bold'>godot/</font>: MicroscopyViewport.gd and Main.tscn (viewer, plane slider, "
         "Residual view, Adapt to sample, Save result)",
         "DoraBioBridge.cs is the only Godot↔core boundary: jobs run on the thread pool, results return "
         "through CallDeferred."])
    arrow(c, xs[0] + bw, y1 + h1 / 2, xs[1], y1 + h1 / 2)
    c.setFillColor(MUTED); c.setFont("Sans", 6.4); c.drawCentredString((xs[0] + bw + xs[1]) / 2, y1 + h1 / 2 + 4, "runs")

    # Row 2: Pipeline
    py, ph = 386, 46
    box(c, 150, py, W - 300, ph, "pipe", "Pipeline.cs: the one entry point",
        ["Pipeline.Denoise and Pipeline.Train decide the mode, recipe, routing, axes and what is written, so the app "
         "and the command line can't drift apart. Gate 8 checks that the app's outputs are byte-identical to the CLI's."])
    for x in (xs[1] + bw / 2, xs[2] + bw / 2):
        arrow(c, x, y1, x if 150 < x < W - 150 else W / 2, py + ph)

    # Row 3: core container with six modules
    cy0, cy1 = 160, 372
    arrow(c, W / 2, py, W / 2, cy1)
    fill, stroke = FILL["core"]
    c.setFillColor(fill); c.setStrokeColor(stroke); c.setLineWidth(1)
    c.roundRect(30, cy0, W - 60, cy1 - cy0, 6, stroke=1, fill=1)
    c.setFillColor(INK); c.setFont("Sans-Bold", 9.5); c.drawString(40, cy1 - 15, "DoraBio.Core")
    c.setFillColor(MUTED); c.setFont("Sans", 7.3)
    c.drawString(118, cy1 - 15, "net8.0 · pure C# with SIMD row kernels · no Godot, no NuGet packages, no ML framework")
    gap, mh = 10, 84
    mw = (W - 60 - 20 - 2 * gap) / 3   # three modules with 10 pt inside the container on both sides
    mx = [40, 40 + mw + gap, 40 + 2 * (mw + gap)]
    ra, rb = cy1 - 24 - mh, cy1 - 24 - 2 * mh - gap
    box(c, mx[0], ra, mw, mh, "mod", "Inference",
        ["<b>FrameDenoiser</b>: one path for every frame (a single image, a stack page, a folder file), streamed page by page",
         "<b>TiledInference</b>: tiled output equals whole-image output · <b>BilateralBaseline</b>"])
    box(c, mx[1], ra, mw, mh, "mod", "Training",
        ["<b>Trainer</b> and <b>ValidationSet</b> (held out by field of view) · <b>RoutedNoise2Void</b>: "
         "the default recipe since Q20",
         "<b>OnlineAdapter</b>: Adapt to sample, optimizer state kept · <b>JourneyLog</b>"])
    box(c, mx[2], ra, mw, mh, "mod", "Checks and reports",
        ["<b>NoiseDiagnostics</b>: the noise check · <b>NoiseCalibration</b> · <b>ResidualCheck</b> and "
         "<b>DenoiseReport</b> (one HTML page)",
         "<b>PairCheck</b> · <b>Metrics</b> and the benchmarks"])
    box(c, mx[0], rb, mw, mh, "mod", "Nn",
        ["<b>ConvLayer</b>: 3×3 dilated convolutions; register-blocked and 512-bit kernels bit-identical to the reference",
         "<b>DenoisingNet</b>: dilated stack, U-Net, FiLM · <b>Resample</b> · <b>Adam</b>"])
    box(c, mx[1], rb, mw, mh, "mod", "Data",
        ["Percentile normalization, Anscombe transform, blind spots and structured footprints, patch sampler",
         "FMD and public datasets, synthetic fluorescence, time-lapse sequences"])
    box(c, mx[2], rb, mw, mh, "mod", "IO",
        ["TIFF and BigTIFF (LZW, Deflate, PackBits), PNG, MRC · <b>ImageStack</b>: axes from ImageJ or tifffile metadata",
         "Streamed TIFF stack writer · <b>WeightsFile</b> (formats 1–5, CRC-32)"])

    # Row 4: outputs and gates
    oy, oh = 40, 76
    box(c, 30, oy, 500, oh, "out", "Outputs",
        ["Denoised float32 TIFF: ImageJ header and pixel size kept; DORA's build, model and mode in the Software tag",
         "Bilateral baseline TIFF · a self-contained HTML report · weights <b>.bin</b> (plus <b>.correlated.bin</b> "
         "after routed training)"])
    box(c, 542, oy, W - 572, oh, "gate", "Gates (bricks.sh)",
        [f"{f['gates']} ordered gates (0–{f['gates'] - 1}) and a planted-bug self-test. GitHub Actions runs them with headless Godot and "
         "checks the CLI and app builds on Linux, Windows and macOS."])
    arrow(c, 280, cy0, 280, oy + oh)
    footer(c, "Images are float end to end (no 8-bit anywhere in the data path). The bundled sample and model are synthetic.", 1)


def page_model(c, f):
    heading(c, "The denoising model: routed Noise2Void (DORA's default since Q20)",
            "With a routed model, each frame goes to one of two networks by a noise check made from the noisy image alone: no ground truth.")

    # Top: inference flow
    ty, th = 398, 88
    xs = [30, 157, 284, 436, 588, 715]
    cw = 112
    box(c, xs[0], ty, cw, th, "step", "Noisy frame",
        ["One image, a stack page or a folder file, in float32"])
    box(c, xs[1], ty, cw, th, "step", "Normalize",
        ["Each frame by its own percentiles"])
    box(c, xs[2], ty, 137, th, "step", "Noise check",
        ["16×16 tiles, best-fit plane removed, the flattest quarter kept; median correlation between neighbouring pixels"])
    sh = 41
    box(c, xs[3], ty + th - sh, 137, sh, "unet", "Independent noise", ["→ U-Net"])
    box(c, xs[3], ty, 137, sh, "dil", "Correlated noise", ["→ dilated network"])
    box(c, xs[4], ty, cw, th, "step", "Tiled inference",
        ["Margin = receptive radius, so the tiled output equals the whole-image output"])
    box(c, xs[5], ty, W - 30 - xs[5], th, "step", "Output",
        ["denoised = input − predicted noise, then the inverse normalization: original units"])
    mid = ty + th / 2
    arrow(c, xs[0] + cw, mid, xs[1], mid)
    arrow(c, xs[1] + cw, mid, xs[2], mid)
    arrow(c, xs[2] + 137, mid, xs[3], ty + th - sh / 2)
    arrow(c, xs[2] + 137, mid, xs[3], ty + sh / 2)
    arrow(c, xs[3] + 137, ty + th - sh / 2, xs[4], mid)
    arrow(c, xs[3] + 137, ty + sh / 2, xs[4], mid)
    arrow(c, xs[4] + cw, mid, xs[5], mid)

    def panel(x, y, w, h, kind, title, text):
        fill, stroke = FILL[kind]
        c.setFillColor(fill); c.setStrokeColor(stroke); c.setLineWidth(1); c.roundRect(x, y, w, h, 6, stroke=1, fill=1)
        c.setFillColor(INK); c.setFont("Sans-Bold", 10); c.drawString(x + 10, y + h - 18, title)
        p = Paragraph(text, BODY)
        _, ph = p.wrap(w - 20, 120)
        p.drawOn(c, x + 10, y + h - 26 - ph)
        return stroke

    # Bottom left: dilated network
    lx, ly, lw, lh = 432, 46, W - 30 - 432, 322
    stroke = panel(lx, ly, lw, lh, "dil", "Dilated residual CNN (correlated noise)",
                   "Each block is a 3×3 convolution with the dilation shown; ReLU after every layer but the last, which is "
                   f"linear and predicts the noise.<br/><b>{f['dil_layers']} layers × {f['dil_feats']} features · "
                   f"{f['dil_params']:,} parameters · receptive field {f['dil_rf']} px</b>"
                   f"<br/>Trained with {f['struct']} structured blind spots (they also hide the correlated neighbours); the "
                   f"{f['dil_keep']} epoch is kept (patience {f['dil_patience']}).")
    dil = f["dils"]
    bx0, by0, bwid, bhgt, bgap = lx + 30, ly + 72, 32, 110, 8
    am = by0 + 22
    c.setFont("Sans", 7)
    for i, d in enumerate(dil):
        x = bx0 + i * (bwid + bgap)
        last = i == len(dil) - 1
        c.setFillColor(HexColor("#ffffff")); c.setStrokeColor(stroke); c.setLineWidth(1)
        c.rect(x, by0, bwid, bhgt * (0.45 if last else 1), stroke=1, fill=1)
        c.setFillColor(INK)
        c.drawCentredString(x + bwid / 2, by0 + (bhgt * 0.45 if last else bhgt) + 6, f"d = {d}")
        c.drawCentredString(x + bwid / 2, by0 - 10, "1 ch" if last else f"{f['dil_feats']} ch")
        if i:
            arrow(c, x - bgap, am, x, am, width=0.8, head=3.5)
    c.setFillColor(INK); c.setFont("Sans", 7); c.drawString(lx + 10, am - 3, "in")
    arrow(c, lx + 22, am, bx0, am, width=0.8, head=3.5)
    lastx = bx0 + 6 * (bwid + bgap) + bwid
    arrow(c, lastx, am, lastx + 26, am, width=0.8, head=3.5)
    c.setFillColor(INK); c.setFont("Sans", 7)
    c.drawString(lastx + 30, am - 2, "predicted")
    c.drawString(lastx + 30, am - 11, "noise")

    # Bottom right: U-Net
    rx, ry, rw, rh = 30, 46, 380, 322
    stroke = panel(rx, ry, rw, rh, "unet", "U-Net (independent noise)",
                   "Two 3×3 convolutions with ReLU per level (dilation 1), average pooling down, upsampling back up, skip "
                   f"connections that stack channels; the final convolution is linear.<br/><b>{'→'.join(map(str, f['feats']))} "
                   f"features · depth {f['depth']} · {f['unet_layers']} conv layers · {f['unet_params']:,} parameters · "
                   f"receptive field up to {f['unet_rf']} px</b><br/>Trained with plain blind spots under Q2's rule C: "
                   f"every epoch of the budget (patience {f['unet_patience']}), the {f['unet_keep']} epoch kept, no ground "
                   "truth in the choice.")
    lvl_y = [ry + 172, ry + 112, ry + 52]   # level 0, 1, 2
    ch, ew, bh = f["feats"], [44, 52, 60], 26
    ex, dx = rx + 104, rx + rw - 50 - 60
    for l in range(3):
        bw_, x_enc = ew[l], ex + l * 22
        c.setFillColor(HexColor("#ffffff")); c.setStrokeColor(stroke); c.setLineWidth(1)
        c.rect(x_enc, lvl_y[l], bw_, bh, stroke=1, fill=1)
        c.setFillColor(INK); c.setFont("Sans", 7)
        c.drawCentredString(x_enc + bw_ / 2, lvl_y[l] + 10, f"{ch[l]} ch")
        c.setFillColor(MUTED)
        c.drawRightString(x_enc - 5, lvl_y[l] + 10, ["level 0 (full size)", "level 1 (½)", "level 2 (¼, bottleneck)"][l])
        if l < 2:
            x_dec = dx - l * 22
            c.setFillColor(HexColor("#ffffff")); c.setStrokeColor(stroke)
            c.rect(x_dec, lvl_y[l], bw_, bh, stroke=1, fill=1)
            c.setFillColor(INK); c.drawCentredString(x_dec + bw_ / 2, lvl_y[l] + 10, f"{ch[l]} ch")
            c.setStrokeColor(LINE); c.setDash(3, 2)
            arrow(c, x_enc + bw_, lvl_y[l] + bh / 2, x_dec, lvl_y[l] + bh / 2, width=0.8, head=3.5)
            c.setDash()
            c.setFillColor(MUTED); c.setFont("Sans", 6.4)
            c.drawCentredString((x_enc + bw_ + x_dec) / 2, lvl_y[l] + bh / 2 + 3, "skip")
    c.setFont("Sans", 6.4)
    for l in range(2):
        x1, x2 = ex + l * 22 + 14, ex + (l + 1) * 22 + 14
        arrow(c, x1, lvl_y[l], x2, lvl_y[l + 1] + bh, width=0.8, head=3.5)
        c.setFillColor(MUTED); c.drawRightString(x1 - 2, (lvl_y[l] + lvl_y[l + 1] + bh) / 2 - 2, "avg-pool")
    ux1, uy1, ux2, uy2 = ex + 44 + ew[2], lvl_y[2] + bh / 2, dx - 22 + ew[1] / 2, lvl_y[1]
    arrow(c, ux1, uy1, ux2, uy2, width=0.8, head=3.5)
    c.setFillColor(MUTED); c.drawString((ux1 + ux2) / 2 + 6, (uy1 + uy2) / 2 - 8, "upsample")
    vx1, vy1, vx2, vy2 = dx - 22 + ew[1] - 10, lvl_y[1] + bh, dx + ew[0] - 8, lvl_y[0]
    arrow(c, vx1, vy1, vx2, vy2, width=0.8, head=3.5)
    c.drawString(max(vx1, vx2) + 4, (vy1 + vy2) / 2 - 2, "upsample")
    c.setFillColor(INK); c.setFont("Sans", 7)
    c.drawString(ex - 46, lvl_y[0] + bh + 14, "in (1 ch)")
    arrow(c, ex - 14, lvl_y[0] + bh + 12, ex + 10, lvl_y[0] + bh, width=0.8, head=3.5)
    c.drawRightString(rx + rw - 10, lvl_y[0] + bh + 16, "final 3×3 conv → predicted noise (1 ch)")
    arrow(c, dx + ew[0] / 2, lvl_y[0] + bh, dx + ew[0] / 2, lvl_y[0] + bh + 13, width=0.8, head=3.5)

    footer(c, "Routing happens per training image (RoutedNoise2Void) and per denoised frame (--weights-correlated); a kind "
              "with too few images joins the other. Not shown (opt-in or other modes): supervised training, variance "
              "stabilization, noise conditioning (FiLM), time-lapse modes. Recipe (<font face='Sans-Bold'>dora-bio info "
              f"--default-n2v-route</font>): {f['route']}", 2)


def main(argv):
    if len(argv) != 5 or argv[1] != "--weights" or argv[3] != "--weights-correlated":
        sys.exit(__doc__)
    f = facts(argv[2], argv[4])
    c = canvas.Canvas(argv[0], pagesize=landscape(A4), invariant=1)
    c.setTitle("DORA v2 architecture"); c.setAuthor("Project DORA")
    c.setSubject(f"dora-bio system and model architecture, generated from commit {f['stamp']}")
    page_system(c, f); c.showPage()
    page_model(c, f); c.showPage()
    c.save()


if __name__ == "__main__":
    main(sys.argv[1:])
