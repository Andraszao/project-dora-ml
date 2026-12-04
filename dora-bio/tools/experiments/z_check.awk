# Gate 56: brick 56's validation or test block (tools/experiments/z_reading.py), recomputed from its own numbers.
#   awk -f tools/experiments/z_check.awk BLOCK
# Each arm's three-seed mean must be the mean of its printed seeds; each bar line's differences must follow the printed
# arm means (to the 4-decimal rounding) and its marks the pre-registered bars (gain >= +0.30 dB, end slices >= -0.10 dB,
# z-flicker <= +0.5 pp, on each set); each verdict line must follow its bar lines (on test, the owner's note of 2026-12-04:
# both readings must pass). Prints one line per decision, "<decision> <pass|fail>" (validation) or
# "<decision> <adopted|not-adopted>" (test); exits 1 with the reason on any inconsistency.
function fail(msg) { print "z_check: " msg > "/dev/stderr"; bad = 1; exit 1 }
function near(a, b) { return (a - b <= 0.00025 && b - a <= 0.00025) }
function num(s) { gsub(/[^-+0-9.]/, "", s); return s + 0 }

/^brick 56 validation:/ { section = "validation"; kind = "validation"; next }
/^brick 56 test, all patches/ { section = "all"; kind = "test"; next }
/^brick 56 test, the patches the overlap audit/ { section = "clean"; kind = "test"; next }

# An arm's row: set, arm, patches, all, end, z-flicker, then its three seeds' all-slice means.
/^(tribolium|planaria) / && $2 ~ /^(Z0|Z1|Z0R|S0|S1)$/ {
  if (NF != 9) fail("arm row with " NF " fields: " $0)
  if (!near(($7 + $8 + $9) / 3, $4)) fail($1 " " $2 " (" section "): " $4 " isn't the mean of its seeds " $7 ", " $8 ", " $9)
  all[section, $1, $2] = $4; end[section, $1, $2] = $5; flick[section, $1, $2] = $6
  next
}

/^bars \(/ { bars = section; next }

# A bar line: decision, NEW, -, OLD, set, gain, value, dB,, end, value, dB,, z-flicker, value, pp:, marks.
/^  (noise2void|supervised) / {
  d = $1; new = $2; old = $4; s = $5; g = num($7); e = num($10); f = num($13)
  if (!((bars, s, new) in all) || !((bars, s, old) in all)) fail("bar line without its arms: " $0)
  if (!near(all[bars, s, new] - all[bars, s, old], g)) fail(d " " s " (" bars "): gain " g " doesn't follow the arm means")
  if (!near(end[bars, s, new] - end[bars, s, old], e)) fail(d " " s " (" bars "): end " e " doesn't follow the arm means")
  if (!near(flick[bars, s, new] - flick[bars, s, old], f)) fail(d " " s " (" bars "): z-flicker " f " doesn't follow the arm means")
  want = "gain " (g >= 0.30 ? "ok" : "FAIL") ", end " (e >= -0.10 ? "ok" : "FAIL") ", flicker " (f <= 0.5 ? "ok" : "FAIL")
  have = $0; sub(/.*pp: /, "", have)
  if (have != want) fail(d " " s " (" bars "): marks '" have "', the bars give '" want "'")
  sets[bars, d]++
  if (!(g >= 0.30 && e >= -0.10 && f <= 0.5)) failed[bars, d] = 1
  next
}

/^validation (noise2void|supervised): / {
  d = $2; sub(/:$/, "", d)
  if (sets["validation", d] != 2) fail(d ": validation needs a bar line on each set")
  want = ((("validation", d) in failed) ? "fail" : "pass")
  if ($3 != want ":") fail(d ": validation reads '" $3 "', its bars give '" want "'")
  verdict[d] = want; order[++n] = d
  next
}

/^test (noise2void|supervised): / {
  d = $2; sub(/:$/, "", d)
  if (sets["all", d] != 2 || sets["clean", d] != 2) fail(d ": test needs a bar line on each set in both readings")
  a = ((("all", d) in failed) ? "fail" : "pass"); c = ((("clean", d) in failed) ? "fail" : "pass")
  want = "test " d ": all patches " a ", non-overlapping " c ": " (a == "pass" && c == "pass" ? "adopted" : "not adopted")
  if ($0 != want) fail(d ": '" $0 "', its bars give '" want "'")
  verdict[d] = (a == "pass" && c == "pass" ? "adopted" : "not-adopted"); order[++n] = d
  next
}

END {
  if (bad) exit 1
  if (n == 0) { print "z_check: no verdict line" > "/dev/stderr"; exit 1 }
  for (i = 1; i <= n; i++) print order[i], verdict[order[i]]
}
