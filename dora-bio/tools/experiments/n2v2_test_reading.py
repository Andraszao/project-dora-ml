#!/usr/bin/env python3
"""Brick 47's test reading (pre-registered in PATHWAY.md, "Bricks 46–47 pre-registration", 5f18f10).

Reads the test scores and MreB fidelity that tools/experiments/n2v2_test.sh wrote for B0 and the chosen arm
(runs/b47/test/s<seed>/<arm>_<set>.tsv and <arm>_fidelity.txt) and prints the test block: each set's mean PSNR per seed
and over the three seeds, MreB's fidelity per seed and its three-seed means, the three bars and the verdict. The bars,
verbatim: (1) MreB PSNR at least B0's + 0.10 dB; (2) MreB fidelity: spots real (precision) at least B0's, spots found
(recall) at least B0's − 2.0 points, slope within ±0.05 of B0's, ratio error at most B0's + 0.5 points; (3) FMD raw,
Tribolium and the BioSR+ pits each at least B0's − 0.10 dB. All three hold: the arm becomes `train --mode n2v`'s default.
Fidelity is read as `fidelity` prints it (slope to 0.01, percentages to 0.1); every comparison uses the printed means.

    python3 -I tools/experiments/n2v2_test_reading.py runs/b47/test B2
"""
import csv
import os
import re
import sys

SETS = [
    ("deepbacs-mreb", "primary"),
    ("fmd", "guard"),
    ("mdc25-tribolium-2d", "guard"),
    ("biosr-ccps-2d", "guard"),
    ("deepbacs-nucleoid", "reported"),
    ("zerocost-care2d", "reported"),
]
SEEDS = [2026, 2027, 2028]


def seed_mean(path):
    with open(path, newline="", encoding="utf-8") as f:
        rows = list(csv.DictReader(f, delimiter="\t"))
    if not rows:
        sys.exit(f"{path}: no scores")
    return [r["image"] for r in rows], sum(float(r["method"]) for r in rows) / len(rows)


def fidelity(path):
    """The method row of a `fidelity` report: (slope, ratio error %, spots found %, spots real %)."""
    with open(path, encoding="utf-8") as f:
        for line in f:
            m = re.match(r"^method\s+(-?[\d.]+)\s+([\d.]+)%\s+([\d.]+)%\s+([\d.]+)%\s*$", line)
            if m:
                return tuple(float(v) for v in m.groups())
    sys.exit(f"{path}: no method row")


def main(root, arm):
    arms = ["B0", arm]
    table = {}
    for name, _ in SETS:
        for a in arms:
            per_seed, counts = [], []
            for seed in SEEDS:
                images, mean = seed_mean(os.path.join(root, f"s{seed}", f"{a}_{name}.tsv"))
                reference, _ = seed_mean(os.path.join(root, f"s{seed}", f"B0_{name}.tsv"))
                if images != reference:
                    sys.exit(f"{a} on {name}, seed {seed}: not the images B0 was scored on")
                per_seed.append(mean)
                counts.append(len(images))
            table[name, a] = (counts, per_seed, round(sum(per_seed) / len(per_seed), 4))

    print(f"brick 47 test: {arm} against B0 on brick 44 part B's test splits (FMD: test_mix raw), mean PSNR (dB)")
    print(f"{'set':<19} {'role':<8} {'arm':<3} {'images':<14} {'s2026':>8} {'s2027':>8} {'s2028':>8} {'mean':>8} {'vs B0':>8}")
    for name, role in SETS:
        b0 = table[name, "B0"][2]
        for a in arms:
            counts, per_seed, mean = table[name, a]
            delta = "" if a == "B0" else f"{round(mean - b0, 4):+.4f}"
            print((f"{name:<19} {role:<8} {a:<3} {'/'.join(map(str, counts)):<14} "
                   + " ".join(f"{m:8.4f}" for m in per_seed) + f" {mean:8.4f} {delta:>8}").rstrip())

    print("deepbacs-mreb fidelity (brick 32's `fidelity`, as printed)")
    print(f"{'arm':<3} {'seed':<5} {'slope':>6} {'ratio err':>10} {'spots found':>12} {'spots real':>11}")
    fid = {}
    for a in arms:
        rows = [fidelity(os.path.join(root, f"s{seed}", f"{a}_fidelity.txt")) for seed in SEEDS]
        for seed, (slope, ratio, found, real) in zip(SEEDS, rows):
            print(f"{a:<3} {seed:<5} {slope:6.2f} {ratio:9.1f}% {found:11.1f}% {real:10.1f}%")
        means = tuple(round(sum(r[k] for r in rows) / 3, 4) for k in range(4))
        fid[a] = means
        print(f"{a:<3} {'mean':<5} {means[0]:6.4f} {means[1]:9.4f}% {means[2]:11.4f}% {means[3]:10.4f}%")

    primary = table["deepbacs-mreb", arm][2] - table["deepbacs-mreb", "B0"][2]
    bar1 = round(primary, 4) >= 0.10
    (s0, r0, f0, p0), (s1, r1, f1, p1) = fid["B0"], fid[arm]
    checks = [
        (f"spots real {p1:.4f}% vs B0 {p0:.4f}% (at least B0's)", round(p1 - p0, 4) >= 0),
        (f"spots found {f1:.4f}% vs B0 {f0:.4f}% (at least B0's - 2.0)", round(f1 - f0, 4) >= -2.0),
        (f"slope {s1:.4f} vs B0 {s0:.4f} (within 0.05)", abs(round(s1 - s0, 4)) <= 0.05),
        (f"ratio error {r1:.4f}% vs B0 {r0:.4f}% (at most B0's + 0.5)", round(r1 - r0, 4) <= 0.5),
    ]
    bar2 = all(ok for _, ok in checks)
    guards = [name for name, role in SETS if role == "guard"]
    deltas = [round(table[g, arm][2] - table[g, "B0"][2], 4) for g in guards]
    bar3 = all(d >= -0.10 for d in deltas)
    word = lambda ok: "pass" if ok else "FAIL"
    print(f"bar 1: deepbacs-mreb {round(primary, 4):+.4f} dB vs B0 (at least +0.10): {word(bar1)}")
    print("bar 2: " + "; ".join(f"{text}: {word(ok)}" for text, ok in checks) + f": {word(bar2)}")
    print("bar 3: " + ", ".join(f"{g} {d:+.4f}" for g, d in zip(guards, deltas)) + f" (each at least -0.10): {word(bar3)}")
    if bar1 and bar2 and bar3:
        print(f"verdict: adopted ({arm} becomes train --mode n2v's default)")
    else:
        print("verdict: not adopted (nothing changes; the numbers are recorded)")


if __name__ == "__main__":
    if len(sys.argv) != 3 or not re.fullmatch(r"B[1-3]", sys.argv[2]):
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2])
