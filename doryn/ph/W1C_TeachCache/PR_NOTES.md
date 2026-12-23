# W1C_TeachCache: PR notes

EXPERIMENTAL (`doryn/ph/README.md`): outside `PATHWAY.md`, never examined, no accuracy claim. A host-layer teach
store and cache that W2A may later put in front of the engine. **Nothing in the engine uses it**, and nothing here
trains, decodes or changes a weight. Namespace `Doryn.PostHorizon.W1C_TeachCache`.

Starting material: `route1-wip/Experimental/Teaching.cs` (the phrase checks: the CSV row shape, `Malformed`, the
pattern identity of a phrase) and `ExperimentalPack.cs` (a format, a version and a note that says what the file is).
Both were rewritten for this namespace; neither is copied whole.

## Shared-file requests

Run 1: none. Run 2 (2026-12-23) asks for one, optional, made between waves if the owner approves it.

1. **The fence as a static rule.** `FenceTests` (below) runs when this brick's tests run: the full `./ph/bricks.sh`,
   the self-test and CI. A branch that runs only its own gate (`./ph/bricks.sh W2A_Host`) doesn't run it, and would
   learn of a lax implementation only at the merge. The same check as a rule in `ph/build/rules.py` runs in every
   gate, before the build. Exact change:

   ```diff
   --- a/doryn/ph/build/rules.py
   +++ b/doryn/ph/build/rules.py
   @@
    import os
    import re
    import sys
    import tempfile
   +import unicodedata
   @@
   -TEXT_RULES = ["namespace", "trait", "rounding"]
   +TEXT_RULES = ["namespace", "trait", "rounding", "answer-checks"]
   +ESCAPE = re.compile(r"\\u([0-9A-Fa-f]{4})|\\U([0-9A-Fa-f]{8})")
   +
   +
   +def compiler_text(text):
   +    """The text as C# compares names: Unicode escapes decoded, formatting characters (Cf) dropped."""
   +    def decode(m):
   +        code = int(m.group(1) or m.group(2), 16)
   +        return chr(code) if code <= 0x10FFFF else m.group(0)
   +    return "".join(c for c in ESCAPE.sub(decode, text) if unicodedata.category(c) != "Cf")
   @@ def scan_text(brick, kind, text):
        for n, line in enumerate(lines, 1):
            if ROUND.search(line) and "MidpointRounding" not in line:
                found.append(("rounding", n, "pass a MidpointRounding on the same line"))
   +    if kind == "src" and brick != "W1C_TeachCache":
   +        for n, line in enumerate(re.split("\r\n|[\r\n\x85\u2028\u2029]", compiler_text(text)), 1):
   +            if "IAnswerChecks" in line:
   +                found.append(("answer-checks", n, "only W1C_TeachCache's SafeChecks implements the cache's checks"
   +                                                  " (ph/W1C_TeachCache/PR_NOTES.md)"))
   ```

   and a fixture, `ph/W0_Seam/rule-fixtures/answer-checks.txt`:

   ```
   // as: src; trips: answer-checks
   namespace Doryn.PostHorizon.W0_Seam;
   internal readonly struct Lax : Doryn.PostHorizon.W1C_TeachCache.IAnswerChecks { }
   ```

   W1C's own src is left to `FenceTests`, which knows its four allowed lines. Tried on a scratch copy of `ph/`
   (2026-12-23): the rule self-check reads 15 kinds, the tree as committed passes, and a made-up file in another
   brick's src/ that names the interface through an escape, or after U+2028 with a zero-width space in the name,
   trips it. Until it is made, whoever merges a Wave 2 branch runs the full `./ph/bricks.sh` (every brick's tests),
   not only that branch's brick.

## The API W2A would call

```csharp
// Once per process: what phrases are checked against (Pass 2's roles, source hashes, registry, training readings).
var context = TeachContext.Of(PhData.Load());               // or new TeachContext(lexicon, sources, registry, readings)

// The store: create, or load (refuses anything ToJson didn't write; see the format below).
var store = File.Exists(path) ? TeachOverlayStore.Load(path, context) : TeachOverlayStore.Create(context, seed);

// Bulk teaching: a query, then a command. The report teaches nothing; Apply refuses any report with a conflict,
// with no row, from another store or from another version of this one.
TeachReport report = store.CheckCsv(csvText);               // deterministic: report.ToJson() is byte-stable
if (report.Clean) { store.Apply(report); store.Save(path); } // Save writes through Doryn.IO.AtomicFile

store.Teach("blorp {obj}", "text.upper", derived: 0);       // one row: Check then Apply; throws with the report
store.Forget("blorp {obj}");                                // one edit; refuses an untaught phrase (did you mean)

// Reading: the lexicon's roles with each taught phrase appended as one more cue of its role.
IReadOnlyDictionary<string, Role> roles = store.Roles();    // for CueReader / PlanGuards
TaughtPhrase? t = store.Find(phrase);                       // exact cue pattern only
var hints = store.Near(phrase);                             // SimHash suggestions, never answers

// The cache in front of an expensive answer (a decode, a disk read). Take the store's version before each lookup.
var cache = new VersionedS3Fifo<Plan>();                    // 64 KiB: 775 answers (78 small, 697 main), 697 ghosts
cache.Advance(store.Version);
var key = Hash128.Of(canonical, keySeed);                   // canonical: everything the answer depends on (below)
if (!cache.TryGet(key, canonical, out var plan)) { plan = Decode(...); cache.Put(key, canonical, plan); }
```

Other public pieces: `Uuid128` (a 128-bit value, ordered by `Hi` then `Lo`, strict `Parse`), `Uuid7Builder`
(UUIDv7-style ids from a caller-supplied 48-bit tick, a 26-bit counter and a seeded 48-bit tail; refuses a tick
that goes back), `SimHash128` (seeded, over lower-cased letter-or-digit tokens and their 1..gram-grams, 2 by
default; `Distance` pops both halves), `Id128Primitives.ExactVerify` / `Admits`, `CapabilityMask` (a bit per
`name@version` of `ActionRegistry`, `ScopeFree` = every action with `Scope == ActionScope.None`, 15 of the 20 in the
default registry), and `NearIndex<T>` (verified near lookup: answers only from an entry whose text is the asked one).

**Run 2 (2026-12-23): the fence.** The calls above are unchanged. What changed underneath, before and after:

```csharp
// Before (run 1): one class each, with internal switches that any brick's src/ could call (all bricks are one library).
new VersionedS3Fifo<Plan>(budgetBytes);                                   // both checks
new VersionedS3Fifo<Plan>(budgetBytes, checkVersion: false, verify: true); // internal: serves a slot of any version
new NearIndex<T>(seed, gram);                                             // verified
new NearIndex<T>(seed, gram, verify: false);                              // internal: the nearest entry answers

// After (run 2): the same public constructors; the checks are a struct type argument, and the library holds one.
new VersionedS3Fifo<Plan>(budgetBytes);   // sealed, derives from VersionedS3Fifo<Plan, SafeChecks>
new NearIndex<T>(seed, gram);             // sealed, derives from NearIndex<T, SafeChecks>
// public interface IAnswerChecks { static abstract bool Current(ulong entryVersion, ulong version);
//                                  static abstract bool Exact(string? stored, string asked); }
// public readonly struct SafeChecks : IAnswerChecks   (version equal; ExactVerify): the library's only one
// VersionedS3Fifo<TValue, TChecks> and NearIndex<TValue, TChecks>: public classes with internal constructors, so
// the tests can build their controls (NoVersionCheck, NoExactCheck, structs in tests/Controls.cs).
```

Every member W2A calls (`TryGet`, `Put`, `Advance`, `Where`, the counters, `Plan`, the constants, `Find`, `Within`,
`TextOf`, `ValueOf`, `HashOf`) keeps its name, signature and behaviour; run 1's numbers come back exactly
(`results/teachcache_run2.md`). **W2A's code must not name `IAnswerChecks`**: hold the cache as
`VersionedS3Fifo<Plan>` and the index as `NearIndex<T>`. `FenceTests` reads every `ph/*/src/**/*.cs` and refuses any
line that names the interface outside its four lines in this brick (its declaration, `SafeChecks`, the two generic
classes' constraints), so an implementation, an alias, a derived interface or a generic pass-through elsewhere turns
this brick red; it reads names as the compiler does (escapes decoded, formatting characters dropped, C#'s line ends).
It also refuses a `bool` on a constructor of either class, run 1's shape.

One thing the fence does not cover: `NearIndex.ValueOf(entry)` gives any entry's value, for suggestions (the store's
`Near`). A caller who answers with `ValueOf(found.Nearest)` skips the verifier by its own hand. W2A answers only
from `Find(...).Value` and `TryGet`.

**The cache key.** `REPO_MAP.md` §6 item 15 asks that a cached plan be keyed on everything it depends on. With this
cache, W2A should put the request view, the weights' SHA-256 and the request (in that view) into the canonical text,
and take `store.Version` as the cache's version (the taught cues). A different weights file is then a different key
and never a hit; a teach or forget invalidates every answer at once.

## The store's JSON format, version 1

```json
{
  "format": "doryn-ph-teach-overlay",
  "version": 1,
  "note": "EXPERIMENTAL (doryn/ph/W1C_TeachCache): taught phrases, no weights, no training data. Written by TeachOverlayStore; don't edit it.",
  "sources": { "<data path>": "<sha256>", "...": "..." },
  "seed": "0000000000000007",
  "log": [
    { "id": "<uuid128>", "version": 1, "op": "teach", "phrase": "blorp {obj}", "role": "text.upper", "derived": 0 },
    { "id": "<uuid128>", "version": 1, "op": "teach", "phrase": "zib {obj}", "role": "text.lower", "derived": 0 },
    { "id": "<uuid128>", "version": 2, "op": "forget", "phrase": "zib {obj}" }
  ]
}
```

- Exactly these keys, in this order when written (indented by `JsonValues.ToIndented`, one trailing newline, UTF-8
  without a byte-order mark). A teach record has exactly `id, version, op, phrase, role, derived`; a forget record
  exactly `id, version, op, phrase`.
- `version` is the format version, a plain integer; this build reads 1 and refuses any other (including `1.0` and
  `"1"`). `sources` must equal the context's (every Pass 2 and T2b source file's path and SHA-256): a store checked
  against other data is refused, to be taught again. `seed` is 16 lower-case hex digits.
- `log` is append-only. Each record's `version` is the store's edit number: a batch's rows share one, a forget has its
  own, and they count 1, 2, 3, … with no gap. `id` is `Uuid7Builder.Next(version)` from the seed, so the ids are
  checked on load; `derived` is always 0 (a store holds only phrases a person confirmed).
- Loading replays the log through the same checks as teaching (`Check`, then the forget rules), so a file that
  teaches a lexicon cue, a phrase twice or a machine-produced row, or forgets an untaught phrase, is refused. Nothing
  is repaired. JSON is parsed only by `JsonValues.Parse` (repeated keys and non-Unicode refused).

## The CSV batch

Header `phrase,role,derived`; RFC 4180 quoting; LF or CRLF; at most 10,000 rows; nothing trimmed. `role` is a lexicon
role name (the target), `derived` is `0` (a person confirmed the row) or `1` (a machine produced it). Each row gets
its first conflict, in this order: `malformed` (the record, the phrase by Route 1's rules and 200 UTF-8 bytes, an
empty role, derived not 0/1), `derived`, `unknown_role` (with a did-you-mean), `not_scope_free` (an out-of-scope role,
an action the registry doesn't hold, or one with a scope), `lexicon_collision`, `contradicting_target` (two roles for
one pattern in the batch, or another role than the one taught), `duplicate` (an earlier row, or already taught),
`rereads_training` (the phrase would move the roles a Pass 2 training request is read with). A broken header or an
empty file is one `malformed` conflict at row 0. The report lists conflicts by row and is identical on every run.

## Departures from the card, and why

1. **"Static arrays"** is read as arrays allocated once per cache instance, in the constructor (a `static` field
   would make every cache share one budget). Nothing is allocated per `TryGet`, `Put` or `Advance` (measured).
2. **The forced collision** is made through the public API: two different canonical texts put under one 128-bit key
   (so both 64-bit halves collide). A key equal in one half only is a different key to the index, and is tested as
   such. A genuine SimHash collision of all 128 bits is also tested: two texts that list the same words in another
   order give the same bigram SimHash (trigrams too; four-grams tell them apart).
3. **The negative controls** (verifier off, version check off) are an `internal` constructor flag each, visible to the
   tests only. The public constructors always verify and always check versions. (Run 1. Run 2 removed the flags:
   every brick compiles into one library, so `internal` reached every brick's code. See below.)
4. **The cache is generic** (`VersionedS3Fifo<TValue> where TValue : class`). The budget counts its own arrays, with
   references at 8 bytes; the texts and answers they point to belong to the caller and are not counted. Dead ghost
   entries (a key that came back through the ghost list) count until the ring drops them.
5. **The CSV's target column is `role`** (a lexicon role), not a raw action: a taught phrase is one more cue of a role,
   and the role names its action. Conflict kinds beyond the card's (`unknown_role`, `not_scope_free`,
   `rereads_training`, and `derived` as its own kind) were added because each is a way a row can be wrong that the
   card's kinds don't name.
6. **One version per accepted command.** A clean batch is one edit (its rows share a version; their ids count within
   that tick); a forget is another. A refused batch changes nothing, not even the version.
7. **The JSON holds an append-only log**, not a snapshot, so a load can replay it through the same checks and verify
   every id against the seed.
8. **`rereads_training` reads Pass 2's training split once, under the lexicon alone**, and the readings stay valid
   after any number of teaches: a phrase is accepted only if it moves no training request's roles, so it leaves every
   reading as it was (argument in `TeachContext`'s doc comment). Validation is never used by the store.
9. **An added measurement** on Pass 2's validation split (`NearHitMeasurementTests`): training's view-1 texts and
   gold outputs in a `NearIndex`, asked with every validation request. Its control's bar was first "misroutes within
   16 bits"; the first look (2026-12-23) found 1 near hit within 16 bits, with the right output, so the bar was moved
   to the nearest entry at any distance and the radii widened to 128. The verified index's bar (never answers from
   another text) was not moved. Disclosed here and in the results file.
10. **`Uuid128`'s constructor parameters are `hi` and `lo`** (the card writes `Uuid128(ulong Hi, ulong Lo)`, a record
    shape): a plain `readonly struct` with properties, to keep `==` and `GetHashCode` allocation-free and explicit.
11. **The S3-FIFO trace's bars were set before the first run** (in the test's doc comment): on seeds 1 and 2, S3-FIFO
    misses at most half as many hot requests as an LRU of the same number of answers, keeps at least 45 of the top 50
    hot keys through the last scan where the LRU keeps at most 5, and no scan key is ever a hit.

## Departures from the card, run 2 (2026-12-23, "fence the unsafe controls")

1. **The shape is the card's suggestion, made concrete.** One interface for both checks (`IAnswerChecks`: the cache
   uses both, the index only the exact check), with `static abstract` members, so a strategy is a type with no
   instance and no field; a `struct` constraint, so the JIT compiles each instantiation with its checks inlined (0
   bytes per operation, measured as in run 1). The generic classes keep the names (`VersionedS3Fifo<TValue, TChecks>`,
   `NearIndex<TValue, TChecks>`), and the public one-argument classes derive from their `SafeChecks` instantiation,
   so W2A's calls don't change. Why not something else: the other shape considered was no hook at all, with the
   controls imitated in tests (a cache never advanced serves like one without the version check; asking with the
   slot's own text, like one without the exact check; `Find(...).Nearest`, like an index without the verifier). It
   was rejected because a control would then no longer run the library's own code with one check removed, which is
   what makes it a falsification of that code; here it does, so run 1's numbers return by construction.
2. **The index's `Find` was rewritten** to accept the nearest entry that passes the exact check, where run 1 took the
   first exact entry, or the nearest entry when the flag was off. The answers are the same: with `SafeChecks` only
   the entry that holds the asked text passes (texts are unique, at distance 0); with the control every entry passes,
   so the nearest answers, the lowest on a tie, as run 1's flag did. The pinned counts confirm it.
3. **The guard is this brick's own scan, not W1A's `SourceScanHelper`.** The helper reads lines as
   `File.ReadAllLines` splits them and decodes nothing, and the .NET 8 compiler (SDK 8.0.134, a probe outside the
   repository, 2026-12-23) accepts the interface's name written with a `\u` escape or a zero-width space inside it,
   and a declaration after U+2028 inside a `//` comment. The guard reads source, not the compiled assembly, because
   the brief rules out reflection.
4. **"Otherwise reaches an unsafe path"** is read as: any line that names the interface outside the four allowed
   lines (which covers aliases, derived interfaces and generic pass-throughs), and run 1's shape, a `bool` on a
   constructor of either class. New code in this brick's own classes that skips a check without either is caught by
   the behaviour tests and the planted bugs, not by the scan; and a caller answering from a suggestion is not
   covered (above).
5. **Run 1's numbers are pinned** in the tests (the card's bar for item 3, written in their doc comments before
   commit 1). A pin of an earlier run proves reproduction only; run 1's own bars stay beside it.
6. **Planted bugs, 27 to 34.** The four whose text moved (the verifier skipped in `TryGet`, in `Put` and in the
   index, the version check dropped in `TryGet`) plant the same bug at the same place: the call is skipped by an
   `&& Hits < 0` that never holds, or the index compares the entry with itself. Seven are new: a lax implementation
   in a file that had none, the public cache bound to a lax struct, the public index bound to one through a derived
   interface, a lax struct behind an alias, run 1's constructor flag back, and `SafeChecks` weakened in each check.

## Not done

- Nothing is wired into the engine or the CLI (by design: W2A decides).
- The owner's external rows were not read; every CSV here is synthetic, made-up words.
- Run 2: the fence is a test of this brick (see the shared-file request); `ValueOf` stays public for suggestions.
