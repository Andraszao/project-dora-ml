#!/usr/bin/env python3
"""Brick 48's validation reading (pre-registered in PATHWAY.md, "Brick 48 pre-registration: EMA weights", de6c1bf).

Reads every arm's per-image validation scores and MreB validation fidelity (runs/b48/val/s<seed>/<arm>_<set>.tsv and
<arm>_fidelity.txt, written by tools/experiments/ema_ablation.sh) and prints the selection block: each set's mean PSNR
per seed, over the three seeds and the seeds' spread (reported, not a bar); MreB's fidelity per seed and its three-seed
means; each arm's eligibility; and the chosen arm. The rule, verbatim: an arm is eligible if, against E0, (1) FMD raw,
Tribolium and the BioSR+ pits are each at least E0 - 0.10 dB, and (2) on MreB's validation images spots real are at least
E0's, spots found at least E0's - 2.0 points, the slope has |s - 1| <= |s_E0 - 1| + 0.05, and the ratio error is at most
E0's + 0.5 points; the chosen arm has the highest MreB mean PSNR among the eligible arms and E0 (a tie goes to E0). If E0
is chosen, nothing changes and the test splits are not used. The rule is applied to the printed (4-decimal) values, so
gate 48 can recompute it from the block alone; between arms a tie goes to the earlier one.

    python3 -I tools/experiments/ema_reading.py runs/b48/val
"""
import csv
import os
import re
import statistics
import sys

SETS = [
    ("deepbacs-mreb", "primary"),
    ("fmd", "guard"),
    ("mdc25-tribolium-2d", "guard"),
    ("biosr-ccps-2d", "guard"),
    ("deepbacs-nucleoid", "reported"),
    ("zerocost-care2d", "reported"),
]
ARMS = ["E0", "E1@0.99", "E1@0.995", "E2@0.99", "E2@0.995"]
SEEDS = [2026, 2027, 2028]


def file_name(arm):
    return arm.replace("@", "_")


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


def main(root):
    table = {}
    for name, _ in SETS:
        for arm in ARMS:
            per_seed, counts = [], []
            for seed in SEEDS:
                images, mean = seed_mean(os.path.join(root, f"s{seed}", f"{file_name(arm)}_{name}.tsv"))
                reference, _ = seed_mean(os.path.join(root, f"s{seed}", f"E0_{name}.tsv"))
                if images != reference:
                    sys.exit(f"{arm} on {name}, seed {seed}: not the images E0 was scored on")
                per_seed.append(mean)
                counts.append(len(images))
            table[name, arm] = (counts, per_seed, round(sum(per_seed) / 3, 4), round(statistics.stdev(per_seed), 4))

    print("brick 48 validation: mean PSNR (dB) on each training run's held-out images (FMD: its validation plan, raw);")
    print("sd = the three seeds' standard deviation (reported, not a bar)")
    print(f"{'set':<19} {'role':<8} {'arm':<8} {'images':<14} {'s2026':>8} {'s2027':>8} {'s2028':>8} {'mean':>8} {'sd':>7} {'vs E0':>8}")
    for name, role in SETS:
        e0 = table[name, "E0"][2]
        for arm in ARMS:
            counts, per_seed, mean, sd = table[name, arm]
            delta = "-" if arm == "E0" else f"{round(mean - e0, 4):+.4f}"
            print(f"{name:<19} {role:<8} {arm:<8} {'/'.join(map(str, counts)):<14} "
                  + " ".join(f"{m:8.4f}" for m in per_seed) + f" {mean:8.4f} {sd:7.4f} {delta:>8}")

    print("deepbacs-mreb validation fidelity (brick 32's `fidelity --split validation`, as printed)")
    print(f"fid {'arm':<8} {'seed':<5} {'slope':>6} {'ratio%':>7} {'found%':>7} {'real%':>7}")
    fid = {}
    for arm in ARMS:
        rows = [fidelity(os.path.join(root, f"s{seed}", f"{file_name(arm)}_fidelity.txt")) for seed in SEEDS]
        for seed, r in zip(SEEDS, rows):
            print(f"fid {arm:<8} {seed:<5} {r[0]:6.2f} {r[1]:7.1f} {r[2]:7.1f} {r[3]:7.1f}")
        means = tuple(round(sum(r[k] for r in rows) / 3, 4) for k in range(4))
        fid[arm] = means
        print(f"fid {arm:<8} {'mean':<5} {means[0]:6.4f} {means[1]:7.4f} {means[2]:7.4f} {means[3]:7.4f}")

    guards = [name for name, role in SETS if role == "guard"]
    primary = next(name for name, role in SETS if role == "primary")
    eligible = ["E0"]
    s0, r0, f0, p0 = fid["E0"]
    for arm in ARMS[1:]:
        deltas = [round(table[g, arm][2] - table[g, "E0"][2], 4) for g in guards]
        s, r, f, p = fid[arm]
        checks = [
            ("guards", all(d >= -0.10 for d in deltas)),
            ("spots real", round(p - p0, 4) >= 0),
            ("spots found", round(f - f0, 4) >= -2.0),
            ("slope", round(abs(s - 1), 4) <= round(abs(s0 - 1) + 0.05, 4)),
            ("ratio error", round(r - r0, 4) <= 0.5),
        ]
        ok = all(c for _, c in checks)
        if ok:
            eligible.append(arm)
        failed = [n for n, c in checks if not c]
        print(f"eligible {arm}: " + ", ".join(f"{g} {d:+.4f}" for g, d in zip(guards, deltas))
              + f"; spots real {round(p - p0, 4):+.4f}, spots found {round(f - f0, 4):+.4f},"
              + f" |s-1| {abs(s - 1):.4f} vs {abs(s0 - 1) + 0.05:.4f}, ratio error {round(r - r0, 4):+.4f}: "
              + ("yes" if ok else "no (" + ", ".join(failed) + ")"))
    chosen = "E0"
    for arm in eligible[1:]:
        if table[primary, arm][2] > table[primary, chosen][2]:
            chosen = arm
    e0 = table[primary, "E0"][2]
    if chosen == "E0":
        print(f"chosen arm: E0 ({primary} mean {e0:.4f} dB; no eligible arm is higher): nothing changes, and the test splits are not used")
    else:
        mean = table[primary, chosen][2]
        print(f"chosen arm: {chosen} ({primary} mean {mean:.4f} dB, {round(mean - e0, 4):+.4f} vs E0; the highest of "
              f"{', '.join(eligible)}): tested once against E0")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    main(sys.argv[1])
