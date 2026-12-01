# Brick 47's selection, recomputed from the recorded validation block alone (the pre-registered rule): every row's mean
# is its three seeds' mean, every "vs B0" is the row's mean minus B0's, each guard line follows the guard rows, and the
# chosen arm is the highest MreB mean among the arms within 0.10 dB of B0 on every guard (ties: the earlier arm).
# Prints the chosen arm; exits 1 with a message on any inconsistency.
function fail(msg) { print msg > "/dev/stderr"; bad = 1; exit 1 }
function near(a, b) { return (a - b < 0.00015 && b - a < 0.00015) }
$2 ~ /^(primary|guard|reported)$/ && $3 ~ /^B[0-3]$/ {
  set = $1; role[set] = $2; arm = $3
  m = ($5 + $6 + $7) / 3
  if (!near(m, $8)) fail(sprintf("%s %s: mean %s isn't its seeds' mean %.4f", set, arm, $8, m))
  mean[set, arm] = $8; rows++
  if (arm == "B0") { if (NF != 8) fail(sprintf("%s B0 has a vs-B0 column", set)) }
  else {
    if (NF != 9) fail(sprintf("%s %s: no vs-B0 column", set, arm))
    if (!near($9, $8 - mean[set, "B0"])) fail(sprintf("%s %s: vs B0 %s, but %.4f - %.4f", set, arm, $9, $8, mean[set, "B0"]))
  }
  next
}
/^guards B[1-3]:/ { arm = substr($2, 1, 2); guardline[arm] = $0; next }
/^chosen arm:/ { recorded = $3; next }
END {
  if (bad) exit 1
  if (rows != 24) fail(sprintf("%d arm rows, expected 24 (6 sets x 4 arms)", rows))
  chosen = "B0"
  for (a = 1; a <= 3; a++) {
    arm = "B" a; ok = 1
    for (s in role) if (role[s] == "guard" && mean[s, arm] - mean[s, "B0"] < -0.10 - 1e-9) ok = 0
    if (!(arm in guardline)) fail("no guard line for " arm)
    if (ok != (guardline[arm] ~ /: within 0\.10 dB of B0 on every guard$/)) fail("the guard line of " arm " doesn't follow its rows")
    for (s in role) if (role[s] == "primary") p = s
    if (ok && mean[p, arm] > mean[p, chosen]) chosen = arm
  }
  if (recorded != chosen) fail(sprintf("recorded choice %s, but the rule gives %s", recorded, chosen))
  print chosen
}
