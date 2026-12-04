"""Brick 56's reading (pre-registered in PATHWAY.md, with the note of 2026-12-04): three-seed means of every arm and the
three bars for each decision, from z-eval's unrounded per-slice and per-patch files.

  python3 -I tools/experiments/z_reading.py validation runs/b56/val
  python3 -I tools/experiments/z_reading.py test runs/b56/test docs/RESULTS.md

DIR/s<seed>/<arm>_<set>.slices.tsv and .patches.tsv (z-eval --scores / --patches), arm in z0, z1, z0r, s0, s1, set in
tribolium, planaria. Every number is a three-seed mean: each seed's mean over its slices (or, for z-flicker, over its
patches), then the mean of the three. The bars, for each decision (Noise2Void: Z1 against Z0; supervised: S1 against S0),
on each set: gain at least +0.30 dB; end slices (z = 0 and the last) at least the per-slice arm's - 0.10 dB; z-flicker at
most the per-slice arm's + 0.5 percentage points. On test, with the owner's note of 2026-12-04, a decision passes only if
its bars pass on both sets on all patches and on the patches the overlap audit (RESULTS.md's overlap blocks) doesn't
list. A decision whose arms weren't scored isn't read. The output is deterministic; RESULTS.md records it verbatim and
gate 56 re-reads it (tools/experiments/z_check.awk).
"""
import csv
import os
import re
import sys

SEEDS = (2026, 2027, 2028)
SETS = ("tribolium", "planaria")
ARMS = ("z0", "z1", "z0r", "s0", "s1")
DECISIONS = (("noise2void", "z1", "z0"), ("supervised", "s1", "s0"))
GAIN, END, FLICKER_PP = 0.30, -0.10, 0.5


def load(directory, seed, arm, short):
    base = os.path.join(directory, f"s{seed}", f"{arm}_{short}")
    if not os.path.exists(base + ".slices.tsv"):
        return None
    with open(base + ".slices.tsv", newline="") as f:
        slices = [(r["patch"], int(r["z"]), float(r["noisy"]), float(r["method"])) for r in csv.DictReader(f, delimiter="\t")]
    with open(base + ".patches.tsv", newline="") as f:
        patches = {r["patch"]: (int(r["slices"]), float(r["flicker"])) for r in csv.DictReader(f, delimiter="\t")}
    return slices, patches


def summarize(data, leave_out):
    slices, patches = data
    kept = {p: v for p, v in patches.items() if p not in leave_out}
    rows = [s for s in slices if s[0] in kept]
    ends = [s for s in rows if s[1] == 0 or s[1] == kept[s[0]][0] - 1]
    mean = lambda xs: sum(xs) / len(xs)
    return {
        "patches": len(kept), "slices": len(rows),
        "noisy": mean([s[2] for s in rows]), "noisy_end": mean([s[2] for s in ends]),
        "all": mean([s[3] for s in rows]), "end": mean([s[3] for s in ends]),
        "flicker": 100 * mean([v[1] for v in kept.values()]),
    }


def overlapping(results_md):
    """Test patches each overlap block lists (lines '  <test> ~ <train>: ...')."""
    text = open(results_md, encoding="utf-8").read()
    listed = {}
    for short in SETS:
        block = re.search(rf"<!-- overlap-{short} -->\n(.*?)<!-- /overlap-{short} -->", text, re.S)
        if not block:
            sys.exit(f"{results_md} has no overlap-{short} block")
        listed[short] = {m.group(1) for m in re.finditer(r"^  (\S+) ~ ", block.group(1), re.M)}
    return listed


def read(directory, leave_out):
    """{(short, arm): {"seeds": [per-seed summary], "mean": {...}}} for every arm scored at all three seeds."""
    table = {}
    for short in SETS:
        for arm in ARMS:
            runs = [load(directory, seed, arm, short) for seed in SEEDS]
            if all(r is None for r in runs):
                continue
            if any(r is None for r in runs):
                sys.exit(f"{arm} on {short} is scored at some seeds only")
            per_seed = [summarize(r, leave_out.get(short, set())) for r in runs]
            if len({s["patches"] for s in per_seed}) != 1:
                sys.exit(f"{arm} on {short}: the seeds score different numbers of patches")
            keys = ("noisy", "noisy_end", "all", "end", "flicker")
            table[short, arm] = {"seeds": per_seed, "mean": {k: sum(s[k] for s in per_seed) / len(SEEDS) for k in keys},
                                 "patches": per_seed[0]["patches"]}
    return table


def print_reading(title, table):
    print(title)
    print(f"{'set':<10} {'arm':<6} {'patches':>7} {'all (dB)':>9} {'end (dB)':>9} {'z-flicker (%)':>13}   all slices per seed (dB)")
    for short in SETS:
        arms = [a for a in ARMS if (short, a) in table]
        if not arms:
            continue
        m = table[short, arms[0]]["mean"]
        print(f"{short:<10} {'noisy':<6} {table[short, arms[0]]['patches']:>7} {m['noisy']:>9.4f} {m['noisy_end']:>9.4f} {'-':>13}")
        for arm in arms:
            t = table[short, arm]
            per_seed = " ".join(f"{s['all']:.4f}" for s in t["seeds"])
            print(f"{short:<10} {arm.upper():<6} {t['patches']:>7} {t['mean']['all']:>9.4f} {t['mean']['end']:>9.4f} "
                  f"{t['mean']['flicker']:>13.4f}   {per_seed}")


def bars(table, decision, new, old):
    """Each set's three differences and whether they pass; None if the decision's arms weren't scored."""
    rows = []
    for short in SETS:
        if (short, new) not in table or (short, old) not in table:
            return None
        a, b = table[short, new]["mean"], table[short, old]["mean"]
        gain, end, flicker = a["all"] - b["all"], a["end"] - b["end"], a["flicker"] - b["flicker"]
        rows.append((short, gain, end, flicker, gain >= GAIN, end >= END, flicker <= FLICKER_PP))
    return rows


def print_bars(label, table):
    verdicts = {}
    print(f"bars ({label}): gain >= +{GAIN:.2f} dB, end slices >= {END:+.2f} dB, z-flicker <= +{FLICKER_PP:.1f} pp, against the per-slice arm")
    for decision, new, old in DECISIONS:
        rows = bars(table, decision, new, old)
        if rows is None:
            continue
        for short, gain, end, flicker, ok_gain, ok_end, ok_flicker in rows:
            marks = ", ".join(f"{n} {'ok' if ok else 'FAIL'}" for n, ok in (("gain", ok_gain), ("end", ok_end), ("flicker", ok_flicker)))
            print(f"  {decision:<10} {new.upper()} - {old.upper():<3} {short:<10} gain {gain:+.4f} dB, end {end:+.4f} dB, "
                  f"z-flicker {flicker:+.4f} pp: {marks}")
        verdicts[decision] = all(r[4] and r[5] and r[6] for r in rows)
    return verdicts


def two_by_two(table):
    lines = []
    for short in SETS:
        parts = []
        if (short, "s1") in table and (short, "s0") in table:
            parts.append(f"S1 - S0 {table[short, 's1']['mean']['all'] - table[short, 's0']['mean']['all']:+.4f} dB")
        base = "z0r" if (short, "z0r") in table else "z0"
        if (short, "z1") in table and (short, base) in table:
            parts.append(f"Z1 - {base.upper()} {table[short, 'z1']['mean']['all'] - table[short, base]['mean']['all']:+.4f} dB")
        if parts:
            lines.append(f"  {short:<10} " + ", ".join(parts))
    if lines:
        print("2 x 2 reading (reported, never a gate; Z0r stands for Z0 where it trained):")
        print("\n".join(lines))


def main():
    if len(sys.argv) < 3 or sys.argv[1] not in ("validation", "test"):
        sys.exit(__doc__)
    step, directory = sys.argv[1], sys.argv[2]
    if step == "validation":
        table = read(directory, {})
        n = {short: table[short, a]["patches"] for short in SETS for a in ARMS if (short, a) in table}
        print_reading("brick 56 validation: three-seed means (seeds 2026-2028), the patches each seed's training runs held out "
                      f"({', '.join(f'{v} per seed on {k}' for k, v in n.items())}), CARE's protocol per slice", table)
        verdicts = print_bars("validation", table)
        two_by_two(table)
        for decision, *_ in DECISIONS:
            if decision in verdicts:
                print(f"validation {decision}: {'pass: its test runs once' if verdicts[decision] else 'fail: its test is not used'}")
        return
    if len(sys.argv) != 4:
        sys.exit(__doc__)
    listed = overlapping(sys.argv[3])
    full, clean = read(directory, {}), read(directory, listed)
    print_reading("brick 56 test, all patches: three-seed means (seeds 2026-2028), CARE's protocol per slice", full)
    v_full = print_bars("test, all patches", full)
    print_reading("brick 56 test, the patches the overlap audit doesn't list: three-seed means", clean)
    v_clean = print_bars("test, non-overlapping patches", clean)
    two_by_two(full)
    for decision, *_ in DECISIONS:
        if decision in v_full:
            both = v_full[decision] and v_clean[decision]
            print(f"test {decision}: all patches {'pass' if v_full[decision] else 'fail'}, non-overlapping "
                  f"{'pass' if v_clean[decision] else 'fail'}: {'adopted' if both else 'not adopted'}")


if __name__ == "__main__":
    main()
