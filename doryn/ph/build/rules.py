#!/usr/bin/env python3
"""The static rules of post-horizon bricks (ph/README.md), and their planted bugs. No .NET needed.

  rules.py check ROOT            every rule over every brick under ROOT/ph; exit 1 on a problem
  rules.py selfcheck ROOT        each rule must trip on its own fixture, and each structural rule on a made-up tree
  rules.py bricks ROOT           the bricks' names, one a line
  rules.py count ROOT BRICK      how many bugs BRICK's mutations.txt plants
  rules.py file ROOT BRICK N     the file bug N changes (from 1), relative to ROOT
  rules.py plant ROOT BRICK N    plant bug N in the tree under ROOT

ROOT is the doryn/ folder. A rule reads lines, comments included, as bricks.sh's own greps do: a comment that spells a
forbidden call trips the rule too, so describe it in other words.
"""
import os
import re
import sys
import tempfile

BRICK = re.compile(r"^W[0-9]+[A-Z]?_[A-Za-z0-9]+$")
NOT_BRICKS = {"build"}                      # ph/build holds the two project files and this script
NAMESPACE = re.compile(r"^\s*namespace\s+([A-Za-z_][\w.]*)\s*(;|\{|$)", re.M)
TRAIT = re.compile(r"Trait\(\s*\"Brick\"\s*,\s*([^)]*?)\s*\)")
TEST_METHOD = re.compile(r"\[(Fact|Theory)\b")
ROUND = re.compile(r"\b(Math|MathF|decimal)\.Round\(")

# id -> (where it applies, pattern, what to do instead). "src" is a brick's src/, "both" adds its tests/.
LINE_RULES = {
    "file-write": ("src", re.compile(
        r"\bFile\.(WriteAll\w*|AppendAll\w*|AppendText|Copy|Move|Replace|Create\w*|OpenWrite)\b"
        r"|FileMode\.(Create|CreateNew|Append|OpenOrCreate|Truncate)\b|\bnew StreamWriter\("),
        "write files through Doryn.IO.AtomicFile"),
    "json-parse": ("src", re.compile(
        r"\bJson(Node|Document|Element)\.Parse\w*|\bJsonSerializer\.Deserialize\w*|\bUtf8JsonReader\b"),
        "parse JSON with JsonValues.Parse"),
    "closed-split": ("both", re.compile(
        r"\.Test\b|\btest\.jsonl\b|\"test\"|runs/pass2/exam"),
        "read training and validation only (PhData); the held-out split and its exam's outputs stay closed"),
    "random": ("both", re.compile(r"\bnew\s+Random\b|\bRandom\.Shared\b|\bSystem\.Random\b"),
               "use SplitMix64 with an explicit seed"),
    "clock": ("src", re.compile(
        r"\bDateTime(Offset)?\.(Now|UtcNow|Today)\b|\bEnvironment\.TickCount|\bGuid\.NewGuid\("),
        "take time and ids from the caller; a result may not depend on the clock"),
    "pragma": ("both", re.compile(r"#pragma\s+warning\s+disable|\bSuppressMessage\b"),
               "fix the warning"),
    "native": ("both", re.compile(r"\bDllImport\b|\bLibraryImport\b|\bextern\s"), "managed code only"),
    "reflection": ("src", re.compile(
        r"\bSystem\.Reflection\b|\.Get(Method|Property|Field|Member)s?\(|\bActivator\.CreateInstance\b|\bdynamic\s"),
        "no reflection in a brick's code"),
    "process": ("src", re.compile(r"\bProcess\.Start\b|\bProcessStartInfo\b"), "a brick's code starts no process"),
    "network": ("src", re.compile(r"\bHttpClient\b|\bSocket\b|\bTcpClient\b|\bWebRequest\b"), "offline only"),
}
TEXT_RULES = ["namespace", "trait", "rounding"]
ALLOWED_PACKAGES = {"Microsoft.NET.Test.Sdk", "xunit", "xunit.runner.visualstudio"}


def scan_text(brick, kind, text):
    """The rules one source file trips: a list of (rule id, line number or 0, detail). kind is 'src' or 'tests'."""
    found = []
    lines = text.split("\n")
    for rule, (where, pattern, instead) in LINE_RULES.items():
        if where == "src" and kind != "src":
            continue
        for n, line in enumerate(lines, 1):
            if pattern.search(line):
                found.append((rule, n, instead))
    for n, line in enumerate(lines, 1):
        if ROUND.search(line) and "MidpointRounding" not in line:
            found.append(("rounding", n, "pass a MidpointRounding on the same line"))
    want = "Doryn.PostHorizon." + brick
    spaces = NAMESPACE.findall(text)
    if len(spaces) != 1 or spaces[0][1] != ";" or not (spaces[0][0] == want or spaces[0][0].startswith(want + ".")):
        found.append(("namespace", 0, f"exactly one file-scoped 'namespace {want};' (or a namespace below it)"))
    traits = TRAIT.findall(text)
    for value in traits:
        if value != f'"{brick}"':
            found.append(("trait", 0, f'Trait("Brick", {value}) must be the literal Trait("Brick", "{brick}")'))
    if kind == "tests" and TEST_METHOD.search(text) and not traits:
        found.append(("trait", 0, f'a file with tests needs [Trait("Brick", "{brick}")] on each test class'))
    if kind == "src" and traits:
        found.append(("trait", 0, "a Brick trait belongs in tests/"))
    return found


def bricks(root):
    """(names, problems): the brick folders under ROOT/ph, sorted."""
    ph = os.path.join(root, "ph")
    names, problems = [], []
    for name in sorted(os.listdir(ph)):
        if not os.path.isdir(os.path.join(ph, name)) or name in NOT_BRICKS:
            continue
        if BRICK.match(name):
            names.append(name)
        else:
            problems.append(f"ph/{name}: not a brick's folder (W<wave><letter>_<Name>, as in W1A_Hygiene)")
    if not names:
        problems.append("ph/: no brick")
    return names, problems


def sources(root, brick, kind):
    top = os.path.join(root, "ph", brick, kind)
    out = []
    for folder, dirs, files in os.walk(top):
        dirs[:] = sorted(d for d in dirs if d not in ("bin", "obj"))
        out += [os.path.join(folder, f) for f in sorted(files) if f.endswith(".cs")]
    return out


def mutations(root, brick):
    """(entries, problems). An entry is (file relative to ROOT, old, new). Lines: file|old|new, # comments, blanks."""
    path = os.path.join(root, "ph", brick, "mutations.txt")
    entries, problems = [], []
    if not os.path.isfile(path):
        return entries, [f"ph/{brick}: no mutations.txt (a gate that can't fail proves nothing)"]
    for n, line in enumerate(open(path, encoding="utf-8").read().split("\n"), 1):
        if not line.strip() or line.lstrip().startswith("#"):
            continue
        where = f"ph/{brick}/mutations.txt line {n}"
        parts = line.split("|")
        if len(parts) != 3:
            problems.append(f"{where}: needs exactly 2 | separators (file|text|replacement), has {len(parts) - 1}")
            continue
        file, old, new = parts
        if "\\" in line:
            problems.append(f"{where}: no backslash in a planted bug")
        elif not file.startswith("src/") or ".." in file.split("/") or os.path.isabs(file):
            problems.append(f"{where}: a planted bug changes a file under the brick's own src/, not {file!r}")
        elif not os.path.isfile(os.path.join(root, "ph", brick, file)):
            problems.append(f"{where}: no file ph/{brick}/{file}")
        elif old == new or not old:
            problems.append(f"{where}: the replacement must differ from a text that isn't empty")
        else:
            count = open(os.path.join(root, "ph", brick, file), encoding="utf-8").read().count(old)
            if count != 1:
                problems.append(f"{where}: text found {count} times in {file} (need exactly 1)")
            else:
                entries.append((os.path.join("ph", brick, file), old, new))
    if not entries and not problems:
        problems.append(f"ph/{brick}/mutations.txt: plants no bug")
    return entries, problems


def packages(root):
    problems = []
    for project, allowed in (("Doryn.PostHorizon", set()), ("Doryn.PostHorizon.Tests", ALLOWED_PACKAGES)):
        path = os.path.join(root, "ph", "build", project, project + ".csproj")
        if not os.path.isfile(path):
            problems.append(f"ph/build/{project}/{project}.csproj is missing")
            continue
        for name in re.findall(r"<PackageReference\s+Include=\"([^\"]+)\"", open(path, encoding="utf-8").read()):
            if name not in allowed:
                problems.append(f"ph/build/{project}/{project}.csproj references the package {name}")
    return problems


def check(root):
    names, problems = bricks(root)
    problems += packages(root)
    files = 0
    for brick in names:
        tests = sources(root, brick, "tests")
        if not tests:
            problems.append(f"ph/{brick}: no tests/*.cs (a brick is its gate)")
        for kind in ("src", "tests"):
            for path in sources(root, brick, kind):
                files += 1
                rel = os.path.relpath(path, root)
                for rule, line, detail in scan_text(brick, kind, open(path, encoding="utf-8").read()):
                    problems.append(f"{rel}{':' + str(line) if line else ''}: [{rule}] {detail}")
        problems += mutations(root, brick)[1]
    return names, files, problems


def selfcheck(root):
    """Every rule must be able to fail: each on its fixture, each structural rule on a tree made here."""
    problems, seen = [], set()
    fixtures = os.path.join(root, "ph", "W0_Seam", "rule-fixtures")
    header = re.compile(r"^// as: (src|tests); trips: ([a-z-]+)$")
    for name in sorted(os.listdir(fixtures)) if os.path.isdir(fixtures) else []:
        text = open(os.path.join(fixtures, name), encoding="utf-8").read()
        first, _, body = text.partition("\n")
        m = header.match(first)
        if not m:
            problems.append(f"rule fixture {name}: first line must be '// as: src|tests; trips: <rule>|none'")
            continue
        kind, want = m.groups()
        got = sorted({rule for rule, _, _ in scan_text("W0_Seam", kind, body)})
        if got != ([] if want == "none" else [want]):
            problems.append(f"rule fixture {name}: trips {got or 'nothing'}, expected {want}")
        seen.add(want)
    for rule in list(LINE_RULES) + TEXT_RULES + ["none"]:
        if rule not in seen:
            problems.append(f"rule '{rule}' has no fixture in ph/W0_Seam/rule-fixtures: it could stop working unnoticed")

    def tree(files):
        top = tempfile.mkdtemp(prefix="doryn-ph-rules.")
        for rel, text in files.items():
            path = os.path.join(top, rel)
            os.makedirs(os.path.dirname(path), exist_ok=True)
            open(path, "w", encoding="utf-8").write(text)
        return top

    good_src = "namespace Doryn.PostHorizon.W9Z_Fake;\npublic static class A { public const int One = 1; }\n"
    good_test = ("using Xunit;\nnamespace Doryn.PostHorizon.W9Z_Fake;\n"
                 "[Trait(\"Brick\", \"W9Z_Fake\")]\npublic class T { [Fact] public void F() { } }\n")
    lib = "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>\n"
    base = {
        "ph/build/Doryn.PostHorizon/Doryn.PostHorizon.csproj": lib,
        "ph/build/Doryn.PostHorizon.Tests/Doryn.PostHorizon.Tests.csproj": lib,
        "ph/W9Z_Fake/src/A.cs": good_src,
        "ph/W9Z_Fake/tests/T.cs": good_test,
        "ph/W9Z_Fake/mutations.txt": "# a comment\n\nsrc/A.cs|One = 1|One = 2\n",
    }
    cases = [
        ("a clean tree", {}, None),
        ("a folder that is no brick", {"ph/notes/x.txt": "x"}, "not a brick's folder"),
        ("a brick without tests", {"ph/W9Z_Fake/tests/T.cs": None}, "no tests/*.cs"),
        ("a brick without mutations.txt", {"ph/W9Z_Fake/mutations.txt": None}, "no mutations.txt"),
        ("a mutations.txt that plants nothing", {"ph/W9Z_Fake/mutations.txt": "# nothing\n"}, "plants no bug"),
        ("a bug with three separators", {"ph/W9Z_Fake/mutations.txt": "src/A.cs|One = 1|One = 2|x\n"}, "exactly 2 |"),
        ("a bug in a missing file", {"ph/W9Z_Fake/mutations.txt": "src/B.cs|One = 1|One = 2\n"}, "no file"),
        ("a bug outside src/", {"ph/W9Z_Fake/mutations.txt": "tests/T.cs|F()|G()\n"}, "under the brick's own src/"),
        ("a bug that climbs out", {"ph/W9Z_Fake/mutations.txt": "src/../../W0_Seam/src/A.cs|a|b\n"}, "under the brick's own src/"),
        ("a bug whose text is absent", {"ph/W9Z_Fake/mutations.txt": "src/A.cs|One = 7|One = 2\n"}, "found 0 times"),
        ("a bug whose text repeats", {"ph/W9Z_Fake/mutations.txt": "src/A.cs|public|private\n"}, "found 2 times"),
        ("a bug that changes nothing", {"ph/W9Z_Fake/mutations.txt": "src/A.cs|One = 1|One = 1\n"}, "must differ"),
        ("a bug with a backslash", {"ph/W9Z_Fake/mutations.txt": "src/A.cs|One = 1|One = '\\\\0'\n"}, "no backslash"),
        ("a package in the library", {"ph/build/Doryn.PostHorizon/Doryn.PostHorizon.csproj":
                                      "<Project><ItemGroup><PackageReference Include=\"Newtonsoft.Json\" /></ItemGroup></Project>"},
         "references the package Newtonsoft.Json"),
        ("a second brick's namespace", {"ph/W9Z_Fake/src/A.cs": good_src.replace("W9Z_Fake", "W0_Seam")}, "[namespace]"),
        ("another brick's trait", {"ph/W9Z_Fake/tests/T.cs": good_test.replace("\"W9Z_Fake\")", "\"W0_Seam\")")}, "[trait]"),
    ]
    for label, change, expect in cases:
        files = dict(base)
        for rel, text in change.items():
            if text is None:
                files.pop(rel)
            else:
                files[rel] = text
        top = tree(files)
        try:
            found = check(top)[2]
        finally:
            for folder, dirs, names in os.walk(top, topdown=False):
                for n in names:
                    os.remove(os.path.join(folder, n))
                os.rmdir(folder)
        if expect is None and found:
            problems.append(f"rule self-check, {label}: reported {found}")
        if expect is not None and not any(expect in p for p in found):
            problems.append(f"rule self-check, {label}: passed (expected a problem with '{expect}')")
    return problems, len(seen), len(cases)


def main(argv):
    if len(argv) < 3:
        print(__doc__)
        return 64
    command, root = argv[1], argv[2]
    if command == "check":
        names, files, problems = check(root)
        for p in problems:
            print(">> " + p)
        if not problems:
            total = sum(len(mutations(root, b)[0]) for b in names)
            print(f">> rules hold: {len(names)} bricks, {files} source files, {total} planted bugs can be planted")
        return 1 if problems else 0
    if command == "selfcheck":
        problems, fixtures, cases = selfcheck(root)
        for p in problems:
            print(">> " + p)
        if not problems:
            print(f">> every rule can fail: its fixture ({fixtures} kinds) and {cases} made-up trees read as expected")
        return 1 if problems else 0
    if command == "bricks":
        names, problems = bricks(root)
        for p in problems:
            print(">> " + p, file=sys.stderr)
        print("\n".join(names))
        return 1 if problems else 0
    if command in ("count", "file", "plant") and len(argv) >= 4:
        entries, problems = mutations(root, argv[3])
        if problems:
            for p in problems:
                print(">> " + p, file=sys.stderr)
            return 1
        if command == "count":
            print(len(entries))
            return 0
        if len(argv) < 5 or not argv[4].isdigit() or not 1 <= int(argv[4]) <= len(entries):
            print(f">> bug number must be 1..{len(entries)}", file=sys.stderr)
            return 64
        file, old, new = entries[int(argv[4]) - 1]
        if command == "file":
            print(file)
            return 0
        path = os.path.join(root, file)
        text = open(path, encoding="utf-8").read()
        open(path, "w", encoding="utf-8").write(text.replace(old, new))
        return 0
    print(__doc__)
    return 64


if __name__ == "__main__":
    sys.exit(main(sys.argv))
