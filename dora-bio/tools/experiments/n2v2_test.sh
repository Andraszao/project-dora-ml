#!/usr/bin/env bash
# Brick 47's test (pre-registered in PATHWAY.md, "Bricks 46–47 pre-registration", 5f18f10): once, and only if
# validation (runs/b47/validation.txt, from n2v2_ablation.sh) chose an arm other than B0, that arm against B0 on brick 44
# part B's test splits, three-seed means:
#   1. MreB PSNR at least B0's + 0.10 dB;
#   2. MreB fidelity (brick 32's `fidelity`): spots real at least B0's, spots found at least B0's − 2.0 points, slope
#      within ±0.05 of B0's, ratio error at most B0's + 0.5 points;
#   3. FMD raw, Tribolium and the BioSR+ pits each at least B0's − 0.10 dB.
# B0's test scores are part B's (runs/b44/seeds/scores), the same models; MreB's and FMD's are rescored here and must
# match them exactly. Where the chosen arm's model is B0's (B2 on a structured-only set), its scores are B0's.
#   tools/experiments/n2v2_test.sh      needs data/fmd, data/ext, part B's runs and runs/b47
# Output: runs/b47/test/ (per-image scores, fidelity, test.txt = the reading; Q28 readout in q28.txt).
set -euo pipefail
cd "$(dirname "$0")/../.."
OUT=runs/b47 PB=runs/b44/seeds/scores
T="$OUT/test"
arm="$(sed -n 's/^chosen arm: \(B[0-3]\) .*/\1/p' "$OUT/validation.txt")"
[[ -n "$arm" ]] || { echo "runs/b47/validation.txt names no chosen arm" >&2; exit 1; }
[[ "$arm" != B0 ]] || { echo "validation chose B0: nothing changes, and the test splits are not used"; exit 0; }
[[ -s "$T/test.txt" ]] && { cat "$T/test.txt"; exit 0; }   # single-shot: a finished test is never rerun
mkdir -p "$T"
dotnet build tools/DoraBio.Cli -c Release -v q >/dev/null
CLI=(dotnet tools/DoraBio.Cli/bin/Release/net8.0/dora-bio.dll)
SETS=(fmd deepbacs-mreb deepbacs-nucleoid zerocost-care2d mdc25-tribolium-2d biosr-ccps-2d)
SEEDS=(2026 2027 2028)
declare -A STRUCTURED=()
while read -r d; do STRUCTURED[$d]=1; done < <(sed -n 's/^\([^:]*\): B0.s noise check.*(structured only)$/\1/p' "$OUT/routing.txt")

b0_dir() { [[ "$1" == 2026 ]] && echo runs/scoreboard || echo "runs/b44/seeds/s$1"; }
model_dir() {   # model_dir <arm> <seed> <set>, as in n2v2_ablation.sh
  local a="$1" seed="$2" d="$3"
  if [[ -n "${STRUCTURED[$d]:-}" && "$a" == B2 ]]; then a=B0; fi
  if [[ -n "${STRUCTURED[$d]:-}" && "$a" == B3 ]]; then a=B1; fi
  [[ "$a" == B0 ]] && b0_dir "$seed" || echo "$OUT/s$seed/$a"
}
weights_args() {
  local args=(--weights "$1/dora_$2.bin")
  [[ -f "$1/dora_$2.correlated.bin" ]] && args+=(--weights-correlated "$1/dora_$2.correlated.bin")
  echo "${args[@]}"
}
score() {   # score <set> <dir> <tsv>
  local d="$1" tsv="$3" w; read -ra w <<<"$(weights_args "$2" "$1")"
  if [[ "$d" == fmd ]]; then "${CLI[@]}" fmd-eval "${w[@]}" --root data/fmd --levels raw --scores "$tsv" >/dev/null
  else "${CLI[@]}" ext-eval --dataset "$d" "${w[@]}" --scores "$tsv" >/dev/null; fi
}

# 1. PSNR on the test splits.
for seed in "${SEEDS[@]}"; do
  s="$T/s$seed"; mkdir -p "$s"
  for d in "${SETS[@]}"; do
    cp "$PB/s$seed/dora_$d.tsv" "$s/B0_$d.tsv"
    if [[ "$d" == fmd || "$d" == deepbacs-mreb ]]; then   # B0 rescored: part B's scores must come back exactly
      score "$d" "$(b0_dir "$seed")" "$s/B0_$d.rescored.tsv"
      cmp -s "$s/B0_$d.tsv" "$s/B0_$d.rescored.tsv" || { echo "B0 seed $seed on $d doesn't rescore as part B recorded" >&2; exit 1; }
    fi
    dir="$(model_dir "$arm" "$seed" "$d")"
    if [[ "$dir" == "$(b0_dir "$seed")" ]]; then cp "$s/B0_$d.tsv" "$s/${arm}_$d.tsv"   # the same model as B0
    else score "$d" "$dir" "$s/${arm}_$d.tsv"; fi
  done
  # 2. MreB fidelity, both arms.
  for a in B0 "$arm"; do
    read -ra w <<<"$(weights_args "$(model_dir "$a" "$seed" deepbacs-mreb)" deepbacs-mreb)"
    "${CLI[@]}" fidelity --dataset deepbacs-mreb "${w[@]}" > "$s/${a}_fidelity.txt"
  done
done

# 3. The reading, by the pre-registered bars.
python3 -I tools/experiments/n2v2_test_reading.py "$T" "$arm" > "$T/test.txt.tmp"
mv "$T/test.txt.tmp" "$T/test.txt"

# 4. Q28 (reported, not a gate): the chosen arm on MreB against CAREamics N2V and N2V2's part B runs, read as part B was.
"${CLI[@]}" seed-bootstrap --set deepbacs-mreb \
  --dora "$T/s2026/${arm}_deepbacs-mreb.tsv,$T/s2027/${arm}_deepbacs-mreb.tsv,$T/s2028/${arm}_deepbacs-mreb.tsv" \
  --n2v "$PB/s2026/n2v_deepbacs-mreb.tsv,$PB/s2027/n2v_deepbacs-mreb.tsv,$PB/s2028/n2v_deepbacs-mreb.tsv" \
  --n2v2 "$PB/s2026/n2v2_deepbacs-mreb.tsv,$PB/s2027/n2v2_deepbacs-mreb.tsv,$PB/s2028/n2v2_deepbacs-mreb.tsv" > "$T/q28.txt"
cat "$T/test.txt" "$T/q28.txt"
