"""Brick 44, part C: the recorded block, from the run files (pre-registered in PATHWAY.md, with its amendment).

    python3 -I tools/experiments/b44_documented_reading.py runs/b44/documented runs/b44/seeds/scores \
        runs/scoreboard runs/b44/seeds/s2027 runs/b44/seeds/s2028

The first argument is b44_documented.sh's output (each run's timing.json and unrounded --scores file), the second part
B's score files (DORA's three seeds), the last three the folders holding DORA's training logs for seeds 2026 (brick
38's runs), 2027 and 2028 (part B's). Per run: epochs finished, training seconds, epoch 1 against the median of epochs
2 onward (completed runs), the projection that stopped it (stopped runs), and its mean PSNR over the test images. Per
set: DORA's three-seed mean (seed 2026 beside it, as context), the better documented variant (the higher mean), the
difference DORA - better, and the reading by part B's 0.3 dB rule without an interval: competitive at -0.3 dB or more,
behind below. CARE 2D is reported, not read (Q20). A set with a run the 4-hour rule stopped is not read: that run's
score is the model's at the cutoff, not as documented. Training times: DORA's three-seed mean (the "routed training
done in" line of each log) against each documented run's.
"""
import json
import re
import statistics
import sys
from pathlib import Path

# Part C's sets in b44_documented.sh's order, with part B's name for each (FMD's raw level is part B's "fmd").
SETS = [("deepbacs-nucleoid", "deepbacs-nucleoid"), ("deepbacs-mreb", "deepbacs-mreb"),
        ("zerocost-care2d", "zerocost-care2d"), ("fmd-raw", "fmd"), ("biosr-ccps-2d", "biosr-ccps-2d"),
        ("mdc25-tribolium-2d", "mdc25-tribolium-2d")]
VARIANTS = [("n2v", "N2V"), ("n2v2", "N2V2")]
SEEDS = [2026, 2027, 2028]
REPORTED_ONLY = {"zerocost-care2d"}   # Q20: in every table, never read
CAP_HOURS = 4.0
LINE = -0.3


def per_image(path: Path) -> dict:
    """One --scores file's method PSNR by image name."""
    with path.open(encoding="utf-8") as f:
        header = f.readline().rstrip("\n").split("\t")
        if header != ["image", "noisy", "bilateral", "method"]:
            sys.exit(f"{path}: not a --scores file")
        return {fields[0]: float(fields[3]) for fields in (line.rstrip("\n").split("\t") for line in f)}


def mean(values) -> float:
    values = list(values)
    return sum(values) / len(values)


def dora_seconds(log: Path) -> int:
    """DORA's routed training time from its log ("routed training done in MM:SS")."""
    found = re.findall(r"routed training done in (\d+):(\d\d)", log.read_text(encoding="utf-8"))
    if len(found) != 1:
        sys.exit(f"{log}: expected one 'routed training done in' line, found {len(found)}")
    minutes, seconds = found[0]
    return int(minutes) * 60 + int(seconds)


def main(documented: str, seed_scores: str, log_dirs: list) -> None:
    out = Path(documented)
    scores = Path(seed_scores)
    if len(log_dirs) != len(SEEDS):
        sys.exit("give DORA's log folders for seeds 2026, 2027 and 2028")
    print("part C: CAREamics 0.3.5 as documented (BSD68 example: patch 64, batch 64, 100 epochs, steps per epoch from the")
    print("data; prediction tiled 128, overlap 48), seed 2026, this CPU; a run whose first epoch projects 100 epochs past")
    print("4 h stops after it, and its score is at cutoff, not as documented, and not read")
    print(f"{'set':<20} {'run':<5} {'epochs':>6} {'train s':>8} {'epoch 1 s':>9} {'median 2+':>9} {'ratio':>6} "
          f"{'100 epochs':>10} {'PSNR dB':>8}")
    runs = {}
    for d, b in SETS:
        for v, name in VARIANTS:
            t = json.loads((out / f"careamics_{v}" / d / "timing.json").read_text(encoding="utf-8"))
            if not t.get("documented") or t["epochs"] != 100 or t["batch"] != 64 or t["patch"] != 64 or t["seed"] != 2026:
                sys.exit(f"{d} {v}: timing.json isn't a documented seed-2026 run")
            e = t["epoch_seconds"]
            if len(e) != t["epochs_done"]:
                sys.exit(f"{d} {v}: {len(e)} epoch times for {t['epochs_done']} epochs")
            psnr = mean(per_image(out / f"scores_{v}_{d}.tsv").values())
            stopped = bool(t["stopped_at_cap"])
            if stopped != (t["epochs_done"] < 100) or stopped != (t["projected_seconds"] > CAP_HOURS * 3600):
                sys.exit(f"{d} {v}: the stop flag, epochs done and projection disagree")
            runs[d, v] = (t, psnr, stopped)
            if stopped:
                ratio, median, projected = "-", "-", f"{t['projected_seconds'] / 3600:.1f} h"
                label = " at cutoff"
            else:
                m = statistics.median(e[1:])
                ratio, median, projected = f"{e[0] / m:.2f}", f"{m:.1f}", "run"
                label = ""
            print(f"{b:<20} {name:<5} {t['epochs_done']:>6} {t['train_seconds']:>8.1f} {e[0]:>9.1f} {median:>9} "
                  f"{ratio:>6} {projected:>10} {psnr:>8.4f}{label}")
    print()
    print("per set: DORA's three-seed mean (part B's score files) - the better documented variant; competitive at -0.3 dB")
    print("or more, behind below, no interval")
    for d, b in SETS:
        seeds = [per_image(scores / f"s{s}" / f"dora_{b}.tsv") for s in SEEDS]
        if any(set(x) != set(seeds[0]) for x in seeds):
            sys.exit(f"{b}: DORA's seeds score different images")
        dora = mean(mean(x[k] for x in seeds) for k in seeds[0])
        dora_2026 = mean(seeds[0].values())
        same = per_image(out / f"scores_n2v_{d}.tsv")
        if set(same) != set(seeds[0]):
            sys.exit(f"{d}: the documented runs score other images than part B")
        dora_time = mean(dora_seconds(Path(dir_) / f"dora_{b}.train.log") for dir_ in log_dirs)
        stopped = [name for v, name in VARIANTS if runs[d, v][2]]
        docs = ", ".join(f"{name} {runs[d, v][1]:.4f}" + (f" (at cutoff, {runs[d, v][0]['epochs_done']} of 100 epochs)"
                                                         if runs[d, v][2] else "") for v, name in VARIANTS)
        times = ", ".join(f"{name} {runs[d, v][0]['train_seconds']:.0f} s "
                          + (f"(stopped after {runs[d, v][0]['epochs_done']} epoch)" if runs[d, v][2]
                             else f"({runs[d, v][0]['train_seconds'] / dora_time:.1f}x)") for v, name in VARIANTS)
        print(f"set {b}: {len(seeds[0])} test images; DORA {dora:.4f} (seed 2026: {dora_2026:.4f})")
        print(f"training: DORA {dora_time:.0f} s (three-seed mean); documented {times}")
        if stopped:
            projected = ", ".join(f"{name} {runs[d, v][0]['projected_seconds'] / 3600:.1f} h"
                                  for v, name in VARIANTS if runs[d, v][2])
            print(f"documented {docs}")
            print(f"reading: not run as documented (projected {projected}), not read")
            continue
        v_best, best = max(VARIANTS, key=lambda vn: runs[d, vn[0]][1])
        gap = dora - runs[d, v_best][1]
        print(f"documented {docs}; better: {best}; DORA - {best} = {gap:+.4f} dB")
        if d in REPORTED_ONLY:
            print("reading: reported, not read (Q20)")
        else:
            print(f"reading: {'competitive' if gap >= LINE - 1e-9 else 'behind'}")


if __name__ == "__main__":
    if len(sys.argv) != 6:
        sys.exit(__doc__)
    main(sys.argv[1], sys.argv[2], sys.argv[3:])
