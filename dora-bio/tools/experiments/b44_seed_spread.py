"""Brick 44, part B, post-hoc readout (the owner's question, asked before the runs finished; not part of the
pre-registered reading): whose seeds make an interval wide, DORA's or CAREamics'?

    python3 -I tools/experiments/b44_seed_spread.py runs/b44/seeds/scores

For each set and method: the mean PSNR of each seed (2026, 2027, 2028) over every test image, their spread (max - min)
and standard deviation, from the same unrounded score files `dora-bio seed-bootstrap` reads. Then, per set (the owner's
follow-up), the standard error of DORA - better CAREamics split into its two sources: the images (the seed-averaged
per-image differences, sd / sqrt(n)) and the seeds (the three per-seed mean differences, sd / sqrt(3)); and DORA's own
seed sd, for the set's mean and, averaged over images, for a single image. The better variant is chosen as
seed-bootstrap chooses it (the higher mean over seeds and images).
"""
import statistics
import sys
from pathlib import Path

SETS = ["fmd", "deepbacs-mreb", "deepbacs-nucleoid", "zerocost-care2d", "mdc25-tribolium-2d", "biosr-ccps-2d"]
SEEDS = [2026, 2027, 2028]
METHODS = [("dora", "DORA"), ("n2v", "N2V"), ("n2v2", "N2V2")]


def per_image(path: Path) -> dict:
    """One score file's method PSNR by image name."""
    with path.open(encoding="utf-8") as f:
        header = f.readline().rstrip("\n").split("\t")
        if header != ["image", "noisy", "bilateral", "method"]:
            sys.exit(f"{path}: not a --scores file")
        return {fields[0]: float(fields[3]) for fields in (line.rstrip("\n").split("\t") for line in f)}


def mean_psnr(path: Path) -> float:
    values = list(per_image(path).values())
    return sum(values) / len(values)


def main(root: str) -> None:
    base = Path(root)
    print("post-hoc: each method's mean PSNR per seed (2026 / 2027 / 2028), its spread and sd over the seeds (dB)")
    print(f"{'set':<20} {'method':<6} {'2026':>8} {'2027':>8} {'2028':>8} {'spread':>7} {'sd':>6}")
    for s in SETS:
        for key, name in METHODS:
            means = [mean_psnr(base / f"s{seed}" / f"{key}_{s}.tsv") for seed in SEEDS]
            print(f"{s:<20} {name:<6} {means[0]:8.3f} {means[1]:8.3f} {means[2]:8.3f} {max(means) - min(means):7.3f} "
                  f"{statistics.stdev(means):6.3f}")
    print()
    print("post-hoc: DORA - better CAREamics, its standard error from the images and from the seeds; DORA's seed sd for")
    print("the set's mean and for a single image (averaged over images) (dB)")
    print(f"{'set':<20} {'n':>5} {'better':>6} {'SE images':>9} {'SE seeds':>8} {'seeds/img':>9} {'DORA sd set':>11} {'DORA sd image':>13}")
    for s in SETS:
        runs = {key: [per_image(base / f"s{seed}" / f"{key}_{s}.tsv") for seed in SEEDS] for key, _ in METHODS}
        images = sorted(runs["dora"][0])
        if any(sorted(r) != images for rs in runs.values() for r in rs):
            sys.exit(f"{s}: the score files don't cover the same test images")
        overall = {key: statistics.fmean(statistics.fmean(r.values()) for r in rs) for key, rs in runs.items()}
        better = "n2v2" if overall["n2v2"] > overall["n2v"] else "n2v"
        diff = [[runs["dora"][k][i] - runs[better][k][i] for i in images] for k in range(len(SEEDS))]
        se_seeds = statistics.stdev(statistics.fmean(row) for row in diff) / len(SEEDS) ** 0.5
        se_images = statistics.stdev(statistics.fmean(row[j] for row in diff) for j in range(len(images))) / len(images) ** 0.5
        sd_set = statistics.stdev(statistics.fmean(r.values()) for r in runs["dora"])
        sd_image = statistics.fmean(statistics.stdev(r[i] for r in runs["dora"]) for i in images)
        print(f"{s:<20} {len(images):>5} {dict(METHODS)[better]:>6} {se_images:9.3f} {se_seeds:8.3f} {se_seeds / se_images:9.2f} "
              f"{sd_set:11.3f} {sd_image:13.3f}")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    main(sys.argv[1])
