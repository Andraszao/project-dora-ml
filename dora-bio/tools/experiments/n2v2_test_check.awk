# Brick 47's test reading, recomputed from the recorded test block alone (the pre-registered bars): every row's mean is
# its seeds' mean and every "vs B0" its difference from B0's; each fidelity mean is its seeds' mean; bar 1 (MreB at least
# +0.10 dB), each of bar 2's four bounds (spots real at least B0's, spots found at least B0's - 2.0, slope within 0.05 of
# B0's, ratio error at most B0's + 0.5) and bar 3 (each guard at least -0.10 dB) say pass or FAIL as their numbers do,
# and the verdict follows all three. Prints "<arm> adopted|not-adopted"; exits 1 with a message on any inconsistency.
function fail(msg) { print msg > "/dev/stderr"; bad = 1; exit 1 }
function near(a, b) { return (a - b < 0.00015 && b - a < 0.00015) }
function word(ok) { return ok ? "pass" : "FAIL" }
$2 ~ /^(primary|guard|reported)$/ && $3 ~ /^B[0-3]$/ {
  if (!near(($5 + $6 + $7) / 3, $8)) fail(sprintf("%s %s: mean %s isn't its seeds' mean", $1, $3, $8))
  mean[$1, $3] = $8; role[$1] = $2; rows++
  if ($3 == "B0") { if (NF != 8) fail($1 " B0 has a vs-B0 column") }
  else {
    arm = $3
    if (NF != 9 || !near($9, $8 - mean[$1, "B0"])) fail(sprintf("%s %s: vs B0 %s doesn't follow", $1, $3, $9))
  }
  next
}
$1 ~ /^B[0-3]$/ && $2 ~ /^20[0-9][0-9]$/ && NF == 6 {
  for (k = 3; k <= 6; k++) { v = $k; sub(/%$/, "", v); sum[$1, k] += v }
  seeds[$1]++; next
}
$1 ~ /^B[0-3]$/ && $2 == "mean" && NF == 6 {
  if (seeds[$1] != 3) fail($1 ": fidelity needs three seeds")
  for (k = 3; k <= 6; k++) {
    v = $k; sub(/%$/, "", v); fid[$1, k] = v
    if (!near(sum[$1, k] / 3, v)) fail(sprintf("%s fidelity column %d: mean %s isn't its seeds' mean", $1, k, v))
  }
  next
}
/^bar 1:/ { line1 = $0; next }
/^bar 2:/ { line2 = $0; next }
/^bar 3:/ { line3 = $0; next }
/^verdict:/ { verdict = $2; next }
END {
  if (bad) exit 1
  if (rows != 12 || arm == "") fail(sprintf("%d arm rows, expected 12 (6 sets x B0 and one arm)", rows))
  b1 = mean["deepbacs-mreb", arm] - mean["deepbacs-mreb", "B0"] >= 0.10 - 1e-9
  # fidelity columns: 3 slope, 4 ratio error, 5 spots found, 6 spots real
  c[1] = fid[arm, 6] - fid["B0", 6] >= -1e-9
  c[2] = fid[arm, 5] - fid["B0", 5] >= -2.0 - 1e-9
  d = fid[arm, 3] - fid["B0", 3]; c[3] = (d <= 0.05 + 1e-9 && d >= -0.05 - 1e-9)
  c[4] = fid[arm, 4] - fid["B0", 4] <= 0.5 + 1e-9
  b2 = c[1] && c[2] && c[3] && c[4]
  b3 = 1
  for (s in role) if (role[s] == "guard" && mean[s, arm] - mean[s, "B0"] < -0.10 - 1e-9) b3 = 0
  if (line1 !~ (": " word(b1) "$")) fail("bar 1's line doesn't follow its numbers: " line1)
  n = split(line2, parts, "; ")
  if (n != 4) fail("bar 2 needs four bounds: " line2)
  for (k = 1; k <= 4; k++) {
    want = ": " word(c[k]) (k == 4 ? ": " word(b2) : "") "$"
    if (parts[k] !~ want) fail(sprintf("bar 2's bound %d doesn't follow its numbers: %s", k, parts[k]))
  }
  if (line3 !~ (": " word(b3) "$")) fail("bar 3's line doesn't follow its numbers: " line3)
  adopted = b1 && b2 && b3
  if ((verdict == "adopted") != adopted) fail("the verdict doesn't follow the bars")
  print arm, adopted ? "adopted" : "not-adopted"
}
