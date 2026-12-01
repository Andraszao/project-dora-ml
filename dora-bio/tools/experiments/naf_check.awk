# Brick 50's selection, recomputed from the recorded validation block alone (the pre-registered rule): every row's mean
# and seed spread follow its three seeds, every "vs N0" its difference from N0's mean, every fidelity mean its seeds; each
# arm's eligibility follows the guards (FMD raw, Tribolium, BioSR+ pits at least N0 - 0.10 dB) and MreB's validation
# fidelity (spots real at least N0's, spots found at least N0's - 2.0, |s - 1| <= |s_N0 - 1| + 0.05, ratio error at most
# N0's + 0.5); the chosen arm is the highest MreB mean among the eligible arms and N0 (ties: N0, then the earlier arm).
# Prints the chosen arm; exits 1 with a message on any inconsistency.
function fail(msg) { print msg > "/dev/stderr"; bad = 1; exit 1 }
function near(a, b) { return (a - b < 0.00015 && b - a < 0.00015) }
function abs(x) { return x < 0 ? -x : x }
$2 ~ /^(primary|guard|reported)$/ && $3 ~ /^N[012]$/ {
  if (NF != 10) fail(sprintf("%s %s: %d columns, expected 10", $1, $3, NF))
  m = ($5 + $6 + $7) / 3
  sd = sqrt((($5 - m) ^ 2 + ($6 - m) ^ 2 + ($7 - m) ^ 2) / 2)
  if (!near(m, $8)) fail(sprintf("%s %s: mean %s isn't its seeds' mean %.4f", $1, $3, $8, m))
  if (!near(sd, $9)) fail(sprintf("%s %s: sd %s isn't its seeds' %.4f", $1, $3, $9, sd))
  mean[$1, $3] = $8; role[$1] = $2; rows++
  if ($3 == "N0") { if ($10 != "-") fail($1 " N0 has a vs-N0 value") }
  else {
    if (!near($10, $8 - mean[$1, "N0"])) fail(sprintf("%s %s: vs N0 %s, but %.4f - %.4f", $1, $3, $10, $8, mean[$1, "N0"]))
    if (!($3 in seen)) { seen[$3] = 1; order[++arms] = $3 }
  }
  next
}
$1 == "fid" && $2 ~ /^N/ && $3 ~ /^20[0-9][0-9]$/ { for (k = 4; k <= 7; k++) sum[$2, k] += $k; n[$2]++; next }
$1 == "fid" && $2 ~ /^N/ && $3 == "mean" {
  if (n[$2] != 3) fail($2 ": fidelity needs three seeds")
  for (k = 4; k <= 7; k++) { if (!near(sum[$2, k] / 3, $k)) fail(sprintf("%s fidelity column %d: mean %s isn't its seeds'", $2, k, $k)); fid[$2, k] = $k }
  next
}
/^eligible N/ { a = $2; sub(/:$/, "", a); word[a] = ($0 ~ /: yes$/) ? "yes" : ($0 ~ /: no \(/ ? "no" : "?"); next }
/^chosen arm:/ { recorded = $3; next }
END {
  if (bad) exit 1
  if (rows != 18 || arms != 2) fail(sprintf("%d rows and %d arms, expected 18 and 2 (6 sets x N0, N1, N2)", rows, arms))
  for (s in role) if (role[s] == "primary") p = s
  # fidelity columns: 4 slope, 5 ratio error, 6 spots found, 7 spots real
  chosen = "N0"
  for (i = 1; i <= arms; i++) {
    a = order[i]; ok = 1
    for (s in role) if (role[s] == "guard" && mean[s, a] - mean[s, "N0"] < -0.10 - 1e-9) ok = 0
    if (fid[a, 7] - fid["N0", 7] < -1e-9) ok = 0
    if (fid[a, 6] - fid["N0", 6] < -2.0 - 1e-9) ok = 0
    if (abs(fid[a, 4] - 1) > abs(fid["N0", 4] - 1) + 0.05 + 1e-9) ok = 0
    if (fid[a, 5] - fid["N0", 5] > 0.5 + 1e-9) ok = 0
    if (word[a] != (ok ? "yes" : "no")) fail(sprintf("%s's eligibility line says %s, but its numbers give %s", a, word[a], ok ? "yes" : "no"))
    if (ok && mean[p, a] > mean[p, chosen]) chosen = a
  }
  if (recorded != chosen) fail(sprintf("recorded choice %s, but the rule gives %s", recorded, chosen))
  print chosen
}
