# Brick 52's bars, recomputed from a recorded b2-step block alone (step 1 or step 2), by the pre-registered rule as
# tools/experiments/b2_recheck_reading.py applies it to the printed 6-decimal values:
#   M1 = 2PR / (P + R) at k = 5, from each seed's recall@5 and prec@5 (which must be the curve's P at k = 5);
#   B0's M2 = its net recall at k = 5 (from the curve); B2's M2 = its net recall at P* = B0's prec@5, interpolated against
#   precision between the two neighbouring sweep points that bracket P* (equality counts), the highest-k crossing, the
#   higher k's value if the two precisions are equal; above P* at every k: the net recall at k = 2; otherwise it fails;
#   means over the three seeds, rounded to 6 decimals; bar M1: B2's mean at least B0's; bar M2: B2's mean at least
#   B0's - 0.02, with no seed failing; step 2 adds bar precision@5: B2's mean at least B0's.
# Prints "step N pass" or "step N fail"; exits 1 with a message on any inconsistency.
function fail(msg) { print msg > "/dev/stderr"; bad = 1; exit 1 }
function near(a, b) { return (a - b <= 1.5e-6 && b - a <= 1.5e-6) }
function r6(x) { return sprintf("%.6f", x) + 0 }
function m2(a, s, target,   i, n, pa, pb, na, nb, kk) {
  n = 0
  for (i = 1; i <= nk; i++) if (P[a, s, ks[i]] != "-") kk[++n] = ks[i]
  for (i = n - 1; i >= 1; i--) {
    pa = P[a, s, kk[i]] + 0; pb = P[a, s, kk[i + 1]] + 0; na = NETR[a, s, kk[i]] + 0; nb = NETR[a, s, kk[i + 1]] + 0
    if ((pa - target) * (pb - target) > 0) continue
    if (pa == pb) return nb
    return na + (target - pa) * (nb - na) / (pb - pa)
  }
  if (n == 0) return "fails"
  for (i = 1; i <= n; i++) if (P[a, s, kk[i]] + 0 <= target) return "fails"
  return NETR[a, s, kk[1]] + 0
}
# The curve table: k, then precision and net recall for B0 and B2 of each seed, 2026 to 2028.
$1 ~ /^[0-9]+\.[05]$/ && NF == 13 {
  ks[++nk] = $1
  for (c = 0; c < 3; c++) {
    s = 2026 + c
    P["B0", s, $1] = $(2 + 4 * c); NETR["B0", s, $1] = $(3 + 4 * c)
    P["B2", s, $1] = $(4 + 4 * c); NETR["B2", s, $1] = $(5 + 4 * c)
  }
  next
}
$1 ~ /^20[0-9][0-9]$/ && ($2 == "B0" || $2 == "B2") && NF == 9 { R[$2, $1] = $5; PR[$2, $1] = $6; M1[$2, $1] = $8; M2[$2, $1] = $9; rows++; next }
/^mean B[02]: / { a = substr($2, 1, 2); MM1[a] = $4; MM2[a] = $6; if ($7 == "precision@5") { MP[a] = $8; precision_bar = 1 }; next }
/^bar M1: / { W1 = $NF; next }
/^bar M2: / { W2 = $NF; next }
/^bar precision@5: / { W3 = $NF; next }
/^step [12]: / { step = substr($2, 1, 1); word = $3; sub(/:$/, "", word); next }
END {
  if (bad) exit 1
  if (nk != 17 || rows != 6 || step == "") fail(sprintf("%d curve rows, %d seed rows and step '%s': expected 17, 6 and a step line", nk, rows, step))
  if (step == 2 && !precision_bar) fail("step 2's block needs the precision bar")
  for (c = 0; c < 3; c++) {
    s = 2026 + c
    target = PR["B0", s] + 0
    for (j = 0; j < 2; j++) {
      a = j ? "B2" : "B0"
      if (PR[a, s] != P[a, s, "5.0"]) fail(sprintf("%s %d: prec@5 %s isn't the curve's %s", a, s, PR[a, s], P[a, s, "5.0"]))
      p = PR[a, s] + 0; r = R[a, s] + 0
      e1 = (p + r == 0) ? 0 : 2 * p * r / (p + r)
      if (!near(e1, M1[a, s])) fail(sprintf("%s %d: M1 %s, but 2PR / (P + R) = %.6f", a, s, M1[a, s], e1))
      e2 = (a == "B0") ? NETR["B0", s, "5.0"] + 0 : m2(a, s, target)
      if (e2 == "fails") { if (M2[a, s] != "fails") fail(sprintf("%s %d: M2 must fail, not %s", a, s, M2[a, s])) }
      else if (M2[a, s] == "fails" || !near(e2, M2[a, s])) fail(sprintf("%s %d: M2 %s, but the rule gives %.6f", a, s, M2[a, s], e2))
    }
  }
  for (j = 0; j < 2; j++) {
    a = j ? "B2" : "B0"
    if (!near(r6((M1[a, 2026] + M1[a, 2027] + M1[a, 2028]) / 3), MM1[a])) fail(a ": the M1 mean isn't its seeds'")
    if (M2[a, 2026] == "fails" || M2[a, 2027] == "fails" || M2[a, 2028] == "fails") { if (MM2[a] != "fails") fail(a ": a seed fails, so M2's mean must") }
    else if (!near(r6((M2[a, 2026] + M2[a, 2027] + M2[a, 2028]) / 3), MM2[a])) fail(a ": the M2 mean isn't its seeds'")
    if (precision_bar && !near(r6((PR[a, 2026] + PR[a, 2027] + PR[a, 2028]) / 3), MP[a])) fail(a ": the precision@5 mean isn't its seeds'")
  }
  ok1 = MM1["B2"] >= MM1["B0"]
  floor = r6(MM2["B0"] - 0.02)
  ok2 = MM2["B2"] != "fails" && MM2["B2"] >= floor
  ok3 = !precision_bar || MP["B2"] >= MP["B0"]
  if (W1 != (ok1 ? "pass" : "FAIL")) fail("bar M1 says " W1 ", but its numbers give " (ok1 ? "pass" : "FAIL"))
  if (W2 != (ok2 ? "pass" : "FAIL")) fail("bar M2 says " W2 ", but its numbers give " (ok2 ? "pass" : "FAIL"))
  if (precision_bar && W3 != (ok3 ? "pass" : "FAIL")) fail("bar precision@5 says " W3 ", but its numbers give " (ok3 ? "pass" : "FAIL"))
  ok = ok1 && ok2 && ok3
  if (word != (ok ? "pass" : "FAIL")) fail("step " step " says " word ", but its bars give " (ok ? "pass" : "FAIL"))
  print "step " step " " (ok ? "pass" : "fail")
}
