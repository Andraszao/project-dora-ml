# Brick 48's selection, recomputed from the recorded validation block alone (the pre-registered rule): every row's mean
# and seed spread follow its three seeds, every "vs E0" its difference from E0's mean, every fidelity mean its seeds; each
# arm's eligibility follows the guards (FMD raw, Tribolium, BioSR+ pits at least E0 - 0.10 dB) and MreB's validation
# fidelity (spots real at least E0's, spots found at least E0's - 2.0, |s - 1| <= |s_E0 - 1| + 0.05, ratio error at most
# E0's + 0.5); the chosen arm is the highest MreB mean among the eligible arms and E0 (ties: the earlier). Prints the
# chosen arm; exits 1 with a message on any inconsistency.
function fail(msg) { print msg > "/dev/stderr"; bad = 1; exit 1 }
function near(a, b) { return (a - b < 0.00015 && b - a < 0.00015) }
function abs(x) { return x < 0 ? -x : x }
$2 ~ /^(primary|guard|reported)$/ && $3 ~ /^E[012](@[0-9.]+)?$/ {
  if (NF != 10) fail(sprintf("%s %s: %d columns, expected 10", $1, $3, NF))
  m = ($5 + $6 + $7) / 3
  sd = sqrt((($5 - m) ^ 2 + ($6 - m) ^ 2 + ($7 - m) ^ 2) / 2)
  if (!near(m, $8)) fail(sprintf("%s %s: mean %s isn't its seeds' mean %.4f", $1, $3, $8, m))
  if (!near(sd, $9)) fail(sprintf("%s %s: sd %s isn't its seeds' %.4f", $1, $3, $9, sd))
  mean[$1, $3] = $8; role[$1] = $2; rows++
  if ($3 == "E0") { if ($10 != "-") fail($1 " E0 has a vs-E0 value") }
  else {
    if (!near($10, $8 - mean[$1, "E0"])) fail(sprintf("%s %s: vs E0 %s, but %.4f - %.4f", $1, $3, $10, $8, mean[$1, "E0"]))
    if (!($3 in seen)) { seen[$3] = 1; order[++arms] = $3 }
  }
  next
}
$1 == "fid" && $2 ~ /^E/ && $3 ~ /^20[0-9][0-9]$/ { for (k = 4; k <= 7; k++) sum[$2, k] += $k; n[$2]++; next }
$1 == "fid" && $2 ~ /^E/ && $3 == "mean" {
  if (n[$2] != 3) fail($2 ": fidelity needs three seeds")
  for (k = 4; k <= 7; k++) { if (!near(sum[$2, k] / 3, $k)) fail(sprintf("%s fidelity column %d: mean %s isn't its seeds'", $2, k, $k)); fid[$2, k] = $k }
  next
}
/^eligible E/ { a = $2; sub(/:$/, "", a); word[a] = ($0 ~ /: yes$/) ? "yes" : ($0 ~ /: no \(/ ? "no" : "?"); next }
/^chosen arm:/ { recorded = $3; next }
END {
  if (bad) exit 1
  if (rows != 30 || arms != 4) fail(sprintf("%d rows and %d arms, expected 30 and 4 (6 sets x E0 + 4 arms)", rows, arms))
  for (s in role) if (role[s] == "primary") p = s
  # fidelity columns: 4 slope, 5 ratio error, 6 spots found, 7 spots real
  chosen = "E0"
  for (i = 1; i <= arms; i++) {
    a = order[i]; ok = 1
    for (s in role) if (role[s] == "guard" && mean[s, a] - mean[s, "E0"] < -0.10 - 1e-9) ok = 0
    if (fid[a, 7] - fid["E0", 7] < -1e-9) ok = 0
    if (fid[a, 6] - fid["E0", 6] < -2.0 - 1e-9) ok = 0
    if (abs(fid[a, 4] - 1) > abs(fid["E0", 4] - 1) + 0.05 + 1e-9) ok = 0
    if (fid[a, 5] - fid["E0", 5] > 0.5 + 1e-9) ok = 0
    if (word[a] != (ok ? "yes" : "no")) fail(sprintf("%s's eligibility line says %s, but its numbers give %s", a, word[a], ok ? "yes" : "no"))
    if (ok && mean[p, a] > mean[p, chosen]) chosen = a
  }
  if (recorded != chosen) fail(sprintf("recorded choice %s, but the rule gives %s", recorded, chosen))
  print chosen
}
