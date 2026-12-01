#!/usr/bin/env python3
"""Brick 47's validation reading (pre-registered in PATHWAY.md, "Bricks 46–47 pre-registration", 5f18f10).

Reads every arm's per-image validation scores (runs/b47/val/s<seed>/<arm>_<set>.tsv, written by
tools/experiments/n2v2_ablation.sh) and prints the selection block: each set's mean PSNR per seed and over the three
seeds, the guards, and the chosen arm. The rule, verbatim from the pre-registration: the chosen arm has the highest MreB
mean among the arms that lose no more than 0.10 dB to B0 on any guard (FMD raw, Tribolium, the BioSR+ pits); if that is
B0, nothing changes and the test splits are not used. The rule is applied to the printed (4-decimal) means, so gate 47
can recompute it from the block alone; a tie goes to the earlier arm, B0 first.

    python3 -I tools/experiments/n2v2_reading.py runs/b47/val
"""
import csv
import os
import sys

SETS = [
    ("deepbacs-mreb", "primary"),
    ("fmd", "guard"),
    ("mdc25-tribolium-2d", "guard"),
    ("biosr-ccps-2d", "guard"),
    ("deepbacs-nucleoid", "reported"),
    ("zerocost-care2d", "reported"),
]
ARMS = ["B0", "B1", "B2", "B3"]
SEEDS = [2026, 2027, 2028]
GUARD_DB = 0.10


def seed_mean(path):
    """(images, mean method PSNR) of one scores file."""
    with open(path, newline="", encoding="utf-8") as f:
        rows = list(csv.DictReader(f, delimiter="\t"))
    if not rows:
        sys.exit(f"{path}: no scores")
    return [r["image"] for r in rows], sum(float(r["method"]) for r in rows) / len(rows)


def main(root):
    table = {}
    for name, _ in SETS:
        for arm in ARMS:
            per_seed, counts = [], []
            for seed in SEEDS:
                images, mean = seed_mean(os.path.join(root, f"s{seed}", f"{arm}_{name}.tsv"))
                reference, _ = seed_mean(os.path.join(root, f"s{seed}", f"B0_{name}.tsv"))
                if images != reference:
                    sys.exit(f"{arm} on {name}, seed {seed}: not the images B0 was scored on")
                per_seed.append(mean)
                counts.append(len(images))
            table[name, arm] = (counts, per_seed, round(sum(per_seed) / len(per_seed), 4))

    print("brick 47 validation: mean PSNR (dB) on each training run's held-out images (FMD: its validation plan, raw)")
    print(f"{'set':<19} {'role':<8} {'arm':<3} {'images':<14} {'s2026':>8} {'s2027':>8} {'s2028':>8} {'mean':>8} {'vs B0':>8}")
    for name, role in SETS:
        b0 = table[name, "B0"][2]
        for arm in ARMS:
            counts, per_seed, mean = table[name, arm]
            delta = "" if arm == "B0" else f"{round(mean - b0, 4):+.4f}"
            print((f"{name:<19} {role:<8} {arm:<3} {'/'.join(map(str, counts)):<14} "
                   + " ".join(f"{m:8.4f}" for m in per_seed) + f" {mean:8.4f} {delta:>8}").rstrip())

    guards = [name for name, role in SETS if role == "guard"]
    primary = next(name for name, role in SETS if role == "primary")
    eligible = ["B0"]
    for arm in ARMS[1:]:
        deltas = [round(table[g, arm][2] - table[g, "B0"][2], 4) for g in guards]
        ok = all(d >= -GUARD_DB for d in deltas)
        if ok:
            eligible.append(arm)
        print(f"guards {arm}: " + ", ".join(f"{g} {d:+.4f}" for g, d in zip(guards, deltas))
              + f": {'within' if ok else 'beyond'} {GUARD_DB:.2f} dB of B0 on {'every' if ok else 'some'} guard")
    chosen = eligible[0]
    for arm in eligible[1:]:
        if table[primary, arm][2] > table[primary, chosen][2]:
            chosen = arm
    b0 = table[primary, "B0"][2]
    if chosen == "B0":
        print(f"chosen arm: B0 ({primary} mean {b0:.4f} dB; no arm within the guards is higher): "
              "nothing changes, and the test splits are not used")
    else:
        mean = table[primary, chosen][2]
        print(f"chosen arm: {chosen} ({primary} mean {mean:.4f} dB, {round(mean - b0, 4):+.4f} vs B0; the highest of "
              f"{', '.join(eligible)}, the arms within the guards): tested once against B0")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    main(sys.argv[1])
