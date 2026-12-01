#!/usr/bin/env python3
"""Brick 52's readings (pre-registered in PATHWAY.md, "Bricks 51-52 pre-registration", 6902b95).

Reads the `fidelity --sweep` files that tools/experiments/b2_recheck.sh wrote and prints a recorded block:

    python3 -I tools/experiments/b2_recheck_reading.py step1 runs/b52/step1            the bars on MreB validation
    python3 -I tools/experiments/b2_recheck_reading.py step1-reported runs/b52/step1   MreB test and CAREamics (reported)
    python3 -I tools/experiments/b2_recheck_reading.py step2 runs/b52/step2            the bars on the pits' test split
    python3 -I tools/experiments/b2_recheck_reading.py step2-reported runs/b52/step2   slope, ratio error, CAREamics

Every number is computed from the printed (6-decimal) values of the sweep tables, which the bar blocks record, so gate 52
can recompute each M1, M2, mean, bar and the verdict from the block alone:
  M1 = 2PR / (P + R) at k = 5.
  M2 = B0's net recall at k = 5 for B0. For another arm: P* = B0's precision at k = 5 (same images, same seed); net recall
       is interpolated linearly against precision between the two neighbouring sweep points that bracket P* (equality
       counts), taking the higher k's value if their precisions are equal and the highest-k crossing if there are several;
       above P* at every k: the net recall at k = 2.0; below it at every k: M2 fails.
  Means over the three seeds, rounded to 6 decimals; the bars compare the rounded means.
"""
import os
import re
import sys

SEEDS = [2026, 2027, 2028]
ARMS = ["B0", "B2"]
TOLERANCE = 0.02   # 2.0 points


def read_sweep(path):
    """(images, reference spots, {k: (precision or None, recall, chance recall, net recall)}) from a sweep file."""
    with open(path, encoding="utf-8") as f:
        lines = f.read().splitlines()
    if len(lines) < 5:
        sys.exit(f"{path}: empty or cut short")
    m = re.match(r"^.*, (\d+) images: spot curve", lines[0])
    if not m:
        sys.exit(f"{path}: not a fidelity --sweep file")
    images = int(m.group(1))
    refs = int(lines[2].split()[0])
    rows = {}
    printed_m2 = None
    for line in lines:
        m2line = re.match(r"^M2 \(net recall at precision ([\d.]+)\): (.*)$", line)
        if m2line:
            printed_m2 = (float(m2line.group(1)), None if m2line.group(2).startswith("fails") else float(m2line.group(2)))
    for line in lines[4:]:
        f = line.split()
        if len(f) == 10 and re.match(r"^\d+\.[05]$", f[0]):
            num = lambda v: None if v == "-" else float(v)
            rows[float(f[0])] = (num(f[5]), num(f[4]), num(f[7]), num(f[9]))
    if sorted(rows) != [2.0 + 0.5 * i for i in range(17)]:
        sys.exit(f"{path}: expected 17 thresholds 2.0..10.0")
    return images, refs, rows, printed_m2


def check_against_cli(path, curve, target, value):
    """B2's sweep printed the C# M2 (Fidelity.MatchedNetRecall) at B0's precision: it must agree with this reading's."""
    printed = curve[3]
    if printed is None:
        sys.exit(f"{path}: no M2 line; B2's sweeps are run with --precision-target B0's precision at k = 5")
    if abs(printed[0] - target) > 1e-12 or (printed[1] is None) != (value is None) or \
            (value is not None and abs(printed[1] - value) > 1e-5):
        sys.exit(f"{path}: the CLI's M2 {printed} disagrees with this reading's {value} at precision {target}")


def m1(rows):
    p, r = rows[5.0][0], rows[5.0][1]
    if p is None:
        return None
    return 0.0 if p + r == 0 else 2 * p * r / (p + r)


def m2(rows, target):
    """The pre-registered rule; None when M2 fails."""
    pts = [(k, rows[k][0], rows[k][3]) for k in sorted(rows) if rows[k][0] is not None]
    if not pts:
        return None
    for i in range(len(pts) - 2, -1, -1):
        (_, pa, na), (_, pb, nb) = pts[i], pts[i + 1]
        if (pa - target) * (pb - target) > 0:
            continue
        if pa == pb:
            return nb
        return na + (target - pa) * (nb - na) / (pb - pa)
    if all(p > target for _, p, _ in pts):
        return pts[0][2]
    return None


def fmt(v):
    return "fails" if v is None else f"{v:.6f}"


def bars(folder, split, title, precision_bar):
    curves = {(a, s): read_sweep(os.path.join(folder, f"{a}_s{s}_{split}.txt")) for a in ARMS for s in SEEDS}
    print(title)
    print("P = precision, NR = net recall (recall minus chance recall) at each threshold k; the reference's spots fixed at k = 5")
    cols = [(a, s) for s in SEEDS for a in ARMS]
    print(f"{'k':>5} " + " ".join(f"{a + '/' + str(s) + ' P':>11} {a + '/' + str(s) + ' NR':>11}" for a, s in cols))
    for k in sorted(curves[cols[0]][2]):
        cells = []
        for c in cols:
            p, _, _, nr = curves[c][2][k]
            cells.append(f"{'-' if p is None else f'{p:.6f}':>11} {nr:11.6f}")
        print(f"{k:5.1f} " + " ".join(cells))
    print(f"{'seed':<5} {'arm':<4} {'images':>6} {'ref spots':>9} {'recall@5':>9} {'prec@5':>9} {'chanceR@5':>9} {'M1':>9} {'M2':>9}")
    per = {}
    for s in SEEDS:
        target = curves["B0", s][2][5.0][0]
        for a in ARMS:
            images, refs, rows, _ = curves[a, s]
            if images != curves["B0", s][0] or refs != curves["B0", s][1]:
                sys.exit(f"{a} seed {s}: not the images B0 was scored on")
            v1 = m1(rows)
            v2 = rows[5.0][3] if a == "B0" else m2(rows, target)
            if a != "B0":
                check_against_cli(os.path.join(folder, f"{a}_s{s}_{split}.txt"), curves[a, s], target, v2)
            v1 = None if v1 is None else round(v1, 6)
            v2 = None if v2 is None else round(v2, 6)
            per[a, s] = (v1, v2, rows[5.0][0])
            p, r, cr, _ = rows[5.0]
            print(f"{s:<5} {a:<4} {images:>6} {refs:>9} {r:9.6f} {'-' if p is None else f'{p:.6f}':>9} {cr:9.6f} {fmt(v1):>9} {fmt(v2):>9}")
    means = {}
    for a in ARMS:
        vals1 = [per[a, s][0] for s in SEEDS]
        vals2 = [per[a, s][1] for s in SEEDS]
        precs = [per[a, s][2] for s in SEEDS]
        mean = lambda xs: None if any(x is None for x in xs) else round(sum(xs) / len(xs), 6)
        means[a] = (mean(vals1), mean(vals2), mean(precs))
        line = f"mean {a}: M1 {fmt(means[a][0])}  M2 {fmt(means[a][1])}"
        if precision_bar:
            line += f"  precision@5 {fmt(means[a][2])}"
        print(line)
    ok1 = means["B2"][0] is not None and means["B2"][0] >= means["B0"][0]
    floor = round(means["B0"][1] - TOLERANCE, 6)
    ok2 = means["B2"][1] is not None and means["B2"][1] >= floor
    print(f"bar M1: B2 {fmt(means['B2'][0])} at least B0's {fmt(means['B0'][0])}: {'pass' if ok1 else 'FAIL'}")
    print(f"bar M2: B2 {fmt(means['B2'][1])} at least B0's {fmt(means['B0'][1])} - 0.020000 = {floor:.6f}, no seed failing: "
          f"{'pass' if ok2 else 'FAIL'}")
    oks = [ok1, ok2]
    if precision_bar:
        ok3 = means["B2"][2] is not None and means["B2"][2] >= means["B0"][2]
        print(f"bar precision@5: B2 {fmt(means['B2'][2])} at least B0's {fmt(means['B0'][2])}: {'pass' if ok3 else 'FAIL'}")
        oks.append(ok3)
    return all(oks), curves


def reported(folder, split_files, title, careamics):
    print(title)
    print(f"{'what':<34} {'images':>6} {'recall@5':>9} {'prec@5':>9} {'chanceR@5':>9} {'M1':>9} {'M2 at B0 P*':>11}")
    for s in SEEDS:
        b0 = read_sweep(os.path.join(folder, f"B0_s{s}_{split_files}.txt"))
        target = b0[2][5.0][0]
        for a in ARMS:
            images, _, rows, _ = read_sweep(os.path.join(folder, f"{a}_s{s}_{split_files}.txt"))
            v2 = rows[5.0][3] if a == "B0" else m2(rows, target)
            p, r, cr, _ = rows[5.0]
            print(f"{a + ' seed ' + str(s):<34} {images:>6} {r:9.6f} {p:9.6f} {cr:9.6f} {fmt(m1(rows)):>9} {fmt(v2):>11}")
        if s == 2026 and careamics:
            images, _, rows, _ = read_sweep(os.path.join(folder, f"careamics_n2v2_s2026_{split_files}.txt"))
            p, r, cr, _ = rows[5.0]
            print(f"{'CAREamics N2V2 seed 2026 (saved)':<34} {images:>6} {r:9.6f} {p:9.6f} {cr:9.6f} {fmt(m1(rows)):>9} "
                  f"{fmt(m2(rows, target)):>11}")


def fidelity_rows(folder):
    print("slope and ratio error on the pits' test split (brick 32's `fidelity`, reported, not bars)")
    print(f"{'what':<14} {'slope':>6} {'ratio err':>9}")
    for a in ARMS:
        slopes, ratios = [], []
        for s in SEEDS:
            with open(os.path.join(folder, f"{a}_s{s}_fidelity.txt"), encoding="utf-8") as f:
                for line in f:
                    m = re.match(r"^method\s+(-?[\d.]+)\s+([\d.]+)%", line)
                    if m:
                        slopes.append(float(m.group(1)))
                        ratios.append(float(m.group(2)))
                        print(f"{a + ' seed ' + str(s):<14} {float(m.group(1)):6.2f} {float(m.group(2)):8.1f}%")
        print(f"{a + ' mean':<14} {sum(slopes) / 3:6.4f} {sum(ratios) / 3:8.4f}%")


def main(what, folder):
    if what == "step1":
        ok, _ = bars(folder, "validation", "brick 52 step 1: MreB validation (each run's held-out images), spot curves from "
                     "`fidelity --sweep` (brick 51)", precision_bar=False)
        print("step 1: pass: the pits' test split is scored once (step 2)" if ok else
              "step 1: FAIL: B2 stays not adopted, and the pits' spot fidelity stays unmeasured")
    elif what == "step1-reported":
        reported(folder, "test", "brick 52, reported only: MreB's test split (seen in brick 47) and CAREamics N2V2's saved "
                 "seed-2026 outputs; P* = B0's test precision at k = 5, same seed", careamics=True)
    elif what == "step2":
        ok, _ = bars(folder, "test", "brick 52 step 2: the BioSR+ pits' test split (576 images, scored once), spot curves "
                     "from `fidelity --sweep` (brick 51)", precision_bar=True)
        print("step 2: pass: B2 is adopted (direct adoption, owner 2026-12-01)" if ok else
              "step 2: FAIL: B2 stays not adopted")
    elif what == "step2-reported":
        fidelity_rows(folder)
        reported(folder, "test", "brick 52, reported only: CAREamics N2V2's saved seed-2026 pits outputs beside B0 and B2",
                 careamics=True)
    else:
        sys.exit(__doc__)


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2])
