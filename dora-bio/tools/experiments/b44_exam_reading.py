"""Brick 44, part D: the sealed exam's summary and reading (pre-registered in PATHWAY.md before the download).

    python3 -I tools/experiments/b44_exam_reading.py scores_dora.tsv scores_n2v.tsv scores_n2v2.tsv

Each file is `ext-eval --scores` output for the exam's test images (image, noisy, bilateral, method PSNR; CARE's
protocol). Images are named c<cell>__L<level>_p<frame>.tif. Prints the overall and per-level means, then brick 38's
reading (DORA competitive when at least the better CAREamics variant - 0.3 dB, else behind) and the three predictions:
  (1) DORA within 0.3 dB of the better CAREamics variant overall;
  (2) behind it at the lowest signal level and ahead at the highest;
  (3) DORA at least 2 dB above the bilateral filter overall.
"""
import re
import sys


def load(path):
    rows = {}
    with open(path, encoding="utf-8") as f:
        header = f.readline().rstrip("\n").split("\t")
        if header != ["image", "noisy", "bilateral", "method"]:
            sys.exit(f"{path}: not an ext-eval --scores file")
        for line in f:
            image, noisy, bilateral, method = line.rstrip("\n").split("\t")
            rows[image] = (float(noisy), float(bilateral), float(method))
    return rows


def level_of(image):
    m = re.search(r"__L(\d+)_", image)
    if not m:
        sys.exit(f"{image}: no signal level in the name")
    return int(m.group(1))


def mean(values):
    values = list(values)
    return sum(values) / len(values)


def main(dora_path, n2v_path, n2v2_path):
    dora, n2v, n2v2 = load(dora_path), load(n2v_path), load(n2v2_path)
    if set(dora) != set(n2v) or set(dora) != set(n2v2):
        sys.exit("the three score files don't cover the same test images")
    images = sorted(dora)
    levels = sorted({level_of(i) for i in images})
    overall = {
        "noisy": mean(dora[i][0] for i in images), "bilateral": mean(dora[i][1] for i in images),
        "DORA": mean(dora[i][2] for i in images), "N2V": mean(n2v[i][2] for i in images), "N2V2": mean(n2v2[i][2] for i in images),
    }
    better = "N2V2" if overall["N2V2"] > overall["N2V"] else "N2V"
    gap = overall["DORA"] - overall[better]
    print(f"sealed exam: BioSR+ microtubules, {len(images)} test images ({len(levels)} signal levels), CARE's protocol, PSNR (dB)")
    print(f"{'level':<8} {'n':>4} {'noisy':>7} {'bilateral':>9} {'DORA':>7} {'N2V':>7} {'N2V2':>7}  DORA - better")
    by_level = {}
    for lvl in levels:
        sel = [i for i in images if level_of(i) == lvl]
        row = (mean(dora[i][0] for i in sel), mean(dora[i][1] for i in sel), mean(dora[i][2] for i in sel),
               mean(n2v[i][2] for i in sel), mean(n2v2[i][2] for i in sel))
        by_level[lvl] = row[2] - (row[4] if better == "N2V2" else row[3])
        print(f"L{lvl:02d}     {len(sel):>4} {row[0]:7.2f} {row[1]:9.2f} {row[2]:7.2f} {row[3]:7.2f} {row[4]:7.2f}  {by_level[lvl]:+.2f}")
    print(f"{'all':<8} {len(images):>4} {overall['noisy']:7.2f} {overall['bilateral']:9.2f} {overall['DORA']:7.2f} "
          f"{overall['N2V']:7.2f} {overall['N2V2']:7.2f}  {gap:+.2f}")
    print(f"unrounded: DORA {overall['DORA']:.4f}, N2V {overall['N2V']:.4f}, N2V2 {overall['N2V2']:.4f}, bilateral {overall['bilateral']:.4f}; better CAREamics variant: {better}")
    reading = "competitive" if gap >= -0.3 else "behind"
    print(f"reading (brick 38's rule): {reading} (DORA - {better} = {gap:+.4f} dB)")
    p1 = gap >= -0.3
    p2 = by_level[levels[0]] < 0 < by_level[levels[-1]]
    p3 = overall["DORA"] - overall["bilateral"] >= 2
    print(f"prediction 1 (within 0.3 dB of {better} overall): {'held' if p1 else 'failed'}")
    print(f"prediction 2 (behind at L{levels[0]:02d}, ahead at L{levels[-1]:02d}): {'held' if p2 else 'failed'} "
          f"({by_level[levels[0]]:+.2f} and {by_level[levels[-1]]:+.2f} dB)")
    print(f"prediction 3 (at least 2 dB above bilateral overall): {'held' if p3 else 'failed'} ({overall['DORA'] - overall['bilateral']:+.2f} dB)")


if __name__ == "__main__":
    if len(sys.argv) != 4:
        sys.exit(__doc__)
    main(*sys.argv[1:])
