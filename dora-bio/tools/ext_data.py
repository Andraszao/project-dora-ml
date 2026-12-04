"""External datasets: the manifest's checks, the fetcher and ATTRIBUTIONS.md (standard library only; run with python3 -I).

    python3 -I tools/ext_data.py check                 validate tools/ext_manifest.json (schema, pins, licence policy)
    python3 -I tools/ext_data.py fetch [--full] [NAME]  download, verify and unpack into data/ext/ (tools/fetch_ext.sh)
    python3 -I tools/ext_data.py verify-local [NAME]   every downloaded dataset still matches its pins
    python3 -I tools/ext_data.py attributions [--check] write (or compare) ATTRIBUTIONS.md from the manifest

Without names, fetch takes the "core" tier (small, used by the default gates); --full adds the "full" tier (tens of GB).
Each file's size and MD5 must equal Zenodo's, and its SHA-256 the pinned value when one is pinned. A file not pinned
yet is accepted on its MD5, and its SHA-256 is printed so it can be pinned. Zips are checked entry by entry before
extraction (tools/extract_zip.py). Downloaded data is untrusted: it is only hashed, unpacked and read as images, never
executed. A finished dataset is marked data/ext/NAME/.complete (one SHA-256 per file, in manifest order).

A file with "unpack": "subset" (brick 55: Planaria's archive is larger than the disk) is never stored. Its central
directory is read by HTTP range requests, then the whole archive is streamed once through MD5 and SHA-256 and only the
entries the "subset" block names are kept, each inflated in memory and checked against the central directory's size and
CRC-32 (and the central directory's bytes in the stream against the copy the selection used). Nothing is kept unless the
archive's size, MD5 (and pinned SHA-256) match. Each kept file's SHA-256 is pinned in the file "pins" names (sha256sum
format), and that list's own SHA-256 in the manifest; verify-local re-hashes every kept file against it.
"""
import hashlib
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import urllib.parse
import zlib

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MANIFEST = os.path.join(ROOT, "tools", "ext_manifest.json")
DEST = os.path.join(ROOT, "data", "ext")
ATTRIBUTIONS = os.path.join(ROOT, "ATTRIBUTIONS.md")

LICENCES = {
    "CC-BY-4.0": "https://creativecommons.org/licenses/by/4.0/",
    "CC0-1.0": "https://creativecommons.org/publicdomain/zero/1.0/",
    "CC-BY-SA-4.0": "https://creativecommons.org/licenses/by-sa/4.0/",
}
TRAINABLE = {"CC-BY-4.0", "CC0-1.0"}   # owner decision 2026-11-26: a shipped model trains only on these (and synthetic data)
REQUIRED = ("name", "tier", "licence", "use", "doi", "creators", "title", "citation", "content", "files")


def load():
    with open(MANIFEST, encoding="utf-8") as f:
        return json.load(f)


def problems(manifest):
    """Every way the manifest breaks its own rules (empty when it is sound)."""
    out, names = [], set()
    for d in manifest.get("datasets", []):
        name = d.get("name", "?")
        for key in REQUIRED:
            if key not in d:
                out.append(f"{name}: missing '{key}'")
        if not re.fullmatch(r"[a-z0-9]+(-[a-z0-9]+)*", name):
            out.append(f"{name}: names are lowercase words joined by '-'")
        if name in names:
            out.append(f"{name}: listed twice")
        names.add(name)
        if d.get("licence") not in LICENCES:
            out.append(f"{name}: unknown licence {d.get('licence')!r} (known: {', '.join(LICENCES)})")
        if d.get("use") not in ("train", "eval-only"):
            out.append(f"{name}: use must be 'train' or 'eval-only'")
        if d.get("use") == "train" and d.get("licence") not in TRAINABLE:
            out.append(f"{name}: {d.get('licence')} data may only be used for evaluation (use: eval-only)")
        separate = "fetched_by" in d
        if d.get("tier") not in (("separate",) if separate else ("core", "full")):
            out.append(f"{name}: tier must be core or full (or 'separate' with fetched_by)")
        if separate and d.get("files"):
            out.append(f"{name}: a dataset fetched by {d['fetched_by']} lists no files here")
        if not separate:
            if d.get("doi") is None or not re.fullmatch(r"10\.5281/zenodo\.[0-9]+", d.get("doi", "")):
                out.append(f"{name}: needs its Zenodo DOI (10.5281/zenodo.N)")
            if not d.get("files"):
                out.append(f"{name}: lists no files")
        seen = set()
        for f in d.get("files", []):
            label = f"{name}/{f.get('file')}"
            for inner in f.get("inner", []):   # zips inside an unpacked zip, unpacked in turn (CellBinDB nests BBBC's)
                parts = inner.split("/")
                if f.get("unpack") != "zip" or not inner.endswith(".zip") or inner.startswith("/") or ".." in parts or "" in parts:
                    out.append(f"{label}: inner archive {inner!r} must be a relative .zip path inside an unpacked zip")
            if not f.get("file") or "/" in f["file"] or f["file"] in seen or f["file"].startswith("."):
                out.append(f"{label}: file names are plain, unique and not hidden")
            seen.add(f.get("file"))
            if not isinstance(f.get("size"), int) or f["size"] <= 0:
                out.append(f"{label}: size must be a positive byte count")
            if not re.fullmatch(r"[0-9a-f]{32}", f.get("md5") or ""):
                out.append(f"{label}: needs Zenodo's MD5 (32 hex digits)")
            if f.get("sha256") is not None and not re.fullmatch(r"[0-9a-f]{64}", f["sha256"]):
                out.append(f"{label}: sha256 is 64 hex digits or null")
            if f.get("unpack") not in ("zip", "file", "subset"):
                out.append(f"{label}: unpack must be 'zip', 'file' or 'subset'")
            if f.get("unpack") == "file" and not f.get("file", "").lower().endswith((".tif", ".tiff", ".mrc")):
                out.append(f"{label}: only images are placed unpacked")
            if (f.get("unpack") == "subset") != ("subset" in f):
                out.append(f"{label}: a 'subset' block goes with unpack 'subset', and only with it")
            if "subset" in f:
                out += [f"{label}: {msg}" for msg in subset_problems(f["subset"], d.get("name", "?"))]
    return out


def subset_problems(s, name):
    """How a "subset" block breaks its rules: kept entries are images named by one number, in a pinned count."""
    out = []
    try:
        rx = re.compile(s.get("entries", ""))
        if rx.groups < 1 or not s["entries"].endswith(r"\.tif"):
            out.append("entries is a regular expression for .tif files whose last group is the number")
    except re.error:
        out.append("entries is not a regular expression")
    ranges = s.get("numbers")
    if not ranges or not all(isinstance(r, list) and len(r) == 2 and all(isinstance(x, int) for x in r) and 0 < r[0] <= r[1]
                             for r in ranges) or any(a[1] >= b[0] for a, b in zip(ranges, ranges[1:])):
        out.append("numbers are increasing, disjoint [first, last] ranges of positive integers")
    if not isinstance(s.get("count"), int) or s["count"] <= 0:
        out.append("count is the number of kept files")
    if s.get("pins") != f"tools/ext_pins/{name}.sha256":
        out.append(f"pins is tools/ext_pins/{name}.sha256")
    if s.get("pins_sha256") is not None and not re.fullmatch(r"[0-9a-f]{64}", s["pins_sha256"]):
        out.append("pins_sha256 is 64 hex digits or null")
    if s.get("pins_sha256") is not None:
        path = os.path.join(ROOT, s.get("pins", ""))
        if not os.path.isfile(path):
            out.append(f"{s.get('pins')} is missing")
        else:
            with open(path, "rb") as fh:
                blob = fh.read()
            if hashlib.sha256(blob).hexdigest() != s["pins_sha256"]:
                out.append(f"{s['pins']} does not match pins_sha256")
            elif len(read_pins(path)) != s.get("count"):
                out.append(f"{s['pins']} does not list exactly count files")
    return out


def read_pins(path):
    """A pin list in sha256sum format: {relative path: SHA-256}."""
    pins = {}
    with open(path, encoding="utf-8") as fh:
        for line in fh:
            sha, rel = line.rstrip("\n").split("  ", 1)
            pins[rel] = sha
    return pins


def subset_number(s, name):
    """The entry's number if the subset keeps it, else None."""
    m = re.fullmatch(s["entries"], name)
    if not m:
        return None
    n = int(m.group(m.re.groups))
    return n if any(lo <= n <= hi for lo, hi in s["numbers"]) else None


def record_of(d):
    return d["doi"].rsplit(".", 1)[1]


def selected(manifest, names, full):
    known = {d["name"]: d for d in manifest["datasets"]}
    for n in names:
        if n not in known:
            sys.exit(f"unknown dataset '{n}'. Known: {', '.join(known)}")
    if names:
        return [known[n] for n in names]
    return [d for d in manifest["datasets"] if d["tier"] == "core" or (full and d["tier"] == "full")]


def hashes(path):
    md5, sha = hashlib.md5(), hashlib.sha256()
    with open(path, "rb") as f:
        while chunk := f.read(1 << 22):
            md5.update(chunk)
            sha.update(chunk)
    return md5.hexdigest(), sha.hexdigest()


def url_of(d, f):
    return f"https://zenodo.org/records/{record_of(d)}/files/{urllib.parse.quote(f['file'])}?download=1"


def range_get(url, first, last):
    """Bytes first..last (inclusive) of url, by an HTTP range request that must be answered with exactly them."""
    for attempt in range(1, 5):
        r = subprocess.run(["curl", "-fsSL", "--retry", "3", "--retry-delay", "5", "-r", f"{first}-{last}", url],
                           stdout=subprocess.PIPE)
        if r.returncode == 0 and len(r.stdout) == last - first + 1:
            return r.stdout
        print(f"  … range {first}-{last}: attempt {attempt} got {len(r.stdout)} bytes; retrying")
    sys.exit(f"  ✗ could not read bytes {first}-{last} of {url}")


def central_directory(url, size):
    """(offset, raw bytes, entries) of a zip's central directory, read from its end by range requests (zip64 aware).
    Each entry: (name, method, flags, crc32, compressed size, size, local header offset)."""
    tail_len = min(size, 65536 + 22)
    tail = range_get(url, size - tail_len, size - 1)
    at = tail.rfind(b"PK\x05\x06")
    if at < 0:
        sys.exit("  ✗ no end-of-central-directory record: not a zip")
    _, _, _, total, cd_size, cd_off, _ = struct.unpack("<HHHHIIH", tail[at + 4:at + 22])
    if cd_off == 0xFFFFFFFF or cd_size == 0xFFFFFFFF or total == 0xFFFF:
        loc = tail.rfind(b"PK\x06\x07", 0, at)
        if loc < 0:
            sys.exit("  ✗ zip64 sizes without a zip64 locator")
        z64_off = struct.unpack("<Q", tail[loc + 8:loc + 16])[0]
        z64 = range_get(url, z64_off, z64_off + 55)
        if z64[:4] != b"PK\x06\x06":
            sys.exit("  ✗ the zip64 locator points at no zip64 record")
        total, cd_size, cd_off = struct.unpack("<QQQ", z64[32:56])
    cd = range_get(url, cd_off, cd_off + cd_size - 1)
    entries, p = [], 0
    while p < len(cd):
        if cd[p:p + 4] != b"PK\x01\x02":
            sys.exit(f"  ✗ central directory record {len(entries)} is malformed")
        (_, _, flag, meth, _, _, crc, csz, usz, nl, el, cl, _, _, _, off) = struct.unpack("<HHHHHHIIIHHHHHII", cd[p + 4:p + 46])
        name = cd[p + 46:p + 46 + nl].decode("utf-8")
        extra, q = cd[p + 46 + nl:p + 46 + nl + el], 0
        while q + 4 <= len(extra):
            hid, hl = struct.unpack("<HH", extra[q:q + 4])
            if hid == 1:   # zip64: the 32-bit fields that overflowed, in this order
                data, r = extra[q + 4:q + 4 + hl], 0
                if usz == 0xFFFFFFFF:
                    usz, r = struct.unpack("<Q", data[r:r + 8])[0], r + 8
                if csz == 0xFFFFFFFF:
                    csz, r = struct.unpack("<Q", data[r:r + 8])[0], r + 8
                if off == 0xFFFFFFFF:
                    off, r = struct.unpack("<Q", data[r:r + 8])[0], r + 8
            q += 4 + hl
        entries.append((name, meth, flag, crc, csz, usz, off))
        p += 46 + nl + el + cl
    if len(entries) != total:
        sys.exit(f"  ✗ central directory lists {len(entries)} entries, its end record {total}")
    return cd_off, cd, entries


def stream_subset(url, size, s, staging):
    """Streams the archive once (resuming by range on a dropped connection), returns (MD5, SHA-256, {path: SHA-256}).
    Kept entries are inflated in memory, checked against the central directory, written under staging."""
    cd_off, cd, entries = central_directory(url, size)
    wanted = sorted((e for e in entries if subset_number(s, e[0]) is not None), key=lambda e: e[6])
    if len(wanted) != s["count"]:
        sys.exit(f"  ✗ the archive has {len(wanted)} entries in the subset, the manifest pins {s['count']}")
    for e in wanted:
        if e[1] not in (0, 8):
            sys.exit(f"  ✗ {e[0]}: compression method {e[1]} (only stored and deflate are read)")
    spans = [(e[6], e) for e in wanted] + [(cd_off, None)]   # None: the central directory's own bytes
    md5, sha = hashlib.md5(), hashlib.sha256()
    kept, pos, k, cur, buf, need, attempt = {}, 0, 0, None, bytearray(), 0, 0

    def finish(e, blob):
        if blob[:4] != b"PK\x03\x04":
            sys.exit(f"  ✗ {e[0]}: no local header at its offset")
        meth, nl, el = struct.unpack("<H", blob[8:10])[0], *struct.unpack("<HH", blob[26:30])
        if blob[30:30 + nl].decode("utf-8") != e[0] or meth != e[1]:
            sys.exit(f"  ✗ {e[0]}: the local header disagrees with the central directory")
        raw = bytes(blob[30 + nl + el:])
        try:
            data = raw if meth == 0 else zlib.decompressobj(-15).decompress(raw)
        except zlib.error as err:
            sys.exit(f"  ✗ {e[0]}: does not inflate ({err})")
        if len(data) != e[5] or zlib.crc32(data) != e[3]:
            sys.exit(f"  ✗ {e[0]}: size or CRC-32 does not match the central directory")
        target = os.path.join(staging, *e[0].split("/"))
        os.makedirs(os.path.dirname(target), exist_ok=True)
        with open(target, "wb") as out:
            out.write(data)
        kept[e[0]] = hashlib.sha256(data).hexdigest()

    while pos < size:
        attempt += 1
        if attempt > 12:
            sys.exit(f"  ✗ the stream stopped at {pos} of {size} bytes too often")
        headers = os.path.join(staging, ".headers")
        cmd = ["curl", "-fsSL", "--speed-limit", "20000", "--speed-time", "120", "-D", headers, url]
        if pos:
            cmd[1:1] = ["-r", f"{pos}-"]
        proc = subprocess.Popen(cmd, stdout=subprocess.PIPE)
        first = True
        while chunk := proc.stdout.read(1 << 22):
            if first and pos:   # a resumed request must be answered from exactly where the stream stopped
                status = [l for l in open(headers, encoding="latin-1") if l.startswith("HTTP/")]
                ranges = [l for l in open(headers, encoding="latin-1") if l.lower().startswith("content-range:")]
                if not status or " 206" not in status[-1] or not ranges or not ranges[-1].split()[2].startswith(f"{pos}-"):
                    proc.kill()
                    sys.exit("  ✗ the server did not resume where the stream stopped")
            first = False
            if pos + len(chunk) > size:
                proc.kill()
                sys.exit(f"  ✗ the archive is longer than {size} bytes")
            md5.update(chunk)
            sha.update(chunk)
            base, i = pos, 0
            pos += len(chunk)
            while i < len(chunk):
                if cur is None:
                    if k >= len(spans) or spans[k][0] >= pos:
                        break
                    if spans[k][0] < base + i:
                        sys.exit("  ✗ entries overlap in the archive")
                    i, cur, buf = spans[k][0] - base, spans[k], bytearray()
                    need = len(cd) if cur[1] is None else 30
                    k += 1
                take = min(need - len(buf), len(chunk) - i)
                buf += chunk[i:i + take]
                i += take
                if len(buf) < need:
                    continue
                if cur[1] is None:
                    if bytes(buf) != cd:
                        sys.exit("  ✗ the streamed central directory differs from the one the subset was chosen from")
                    cur = None
                elif need == 30:
                    nl, el = struct.unpack("<HH", buf[26:30])
                    need = 30 + nl + el + cur[1][4]
                else:
                    finish(cur[1], buf)
                    cur = None
        proc.wait()
        print(f"  … {pos / 2**30:.2f} of {size / 2**30:.2f} GiB streamed, {len(kept)} of {len(wanted)} files kept"
              + ("" if pos >= size else f" (curl exit {proc.returncode}; resuming)"))
    if os.path.exists(os.path.join(staging, ".headers")):
        os.remove(os.path.join(staging, ".headers"))
    if k != len(spans) or cur is not None:
        sys.exit("  ✗ the stream ended before every kept entry and the central directory were read")
    return md5.hexdigest(), sha.hexdigest(), kept


def fetch_subset(d, f, target):
    """The subset of one archive, verified, into target (which ends up holding only the kept files)."""
    s = f["subset"]
    staging = os.path.join(DEST, "_downloads", d["name"] + ".subset")
    shutil.rmtree(staging, ignore_errors=True)
    os.makedirs(staging)
    md5, sha, kept = stream_subset(url_of(d, f), f["size"], s, staging)
    bad = None
    if md5 != f["md5"]:
        bad = f"MD5 {md5} is not Zenodo's {f['md5']}"
    elif f["sha256"] is not None and sha != f["sha256"]:
        bad = f"SHA-256 {sha} does not match the pinned {f['sha256']}"
    pins_path = os.path.join(ROOT, s["pins"])
    lines = "".join(f"{kept[p]}  {p}\n" for p in sorted(kept, key=lambda p: (p.rsplit("/", 1)[0], subset_number(s, p))))
    if bad is None and s["pins_sha256"] is not None:
        if read_pins(pins_path) != kept:
            bad = f"the kept files don't match {s['pins']}"
    if bad:
        shutil.rmtree(staging)
        sys.exit(f"  ✗ {d['name']}/{f['file']}: {bad}; nothing kept")
    if f["sha256"] is None:
        print(f"  ! {f['file']}: MD5 matches Zenodo; pin its SHA-256 in tools/ext_manifest.json: {sha}")
    if s["pins_sha256"] is None:
        os.makedirs(os.path.dirname(pins_path), exist_ok=True)
        with open(pins_path, "w", encoding="utf-8") as out:
            out.write(lines)
        print(f"  ! wrote {s['pins']} ({len(kept)} files); pin it in the manifest: pins_sha256 = "
              f"{hashlib.sha256(lines.encode('utf-8')).hexdigest()}")
    for top in os.listdir(staging):
        os.replace(os.path.join(staging, top), os.path.join(target, top))
    os.rmdir(staging)
    return sha


def download(d, f, part):
    url = url_of(d, f)
    if os.path.exists(part) and os.path.getsize(part) == f["size"]:
        return
    if os.path.exists(part) and os.path.getsize(part) > f["size"]:
        os.remove(part)
    for attempt in range(1, 5):
        r = subprocess.run(["curl", "-fL", "--retry", "3", "--retry-delay", "5", "-sS", "-C", "-", "-o", part, url])
        if r.returncode == 0 and os.path.getsize(part) == f["size"]:
            return
        print(f"  … attempt {attempt} stopped at {os.path.getsize(part) if os.path.exists(part) else 0} bytes; resuming")
    sys.exit(f"  ✗ {d['name']}: could not download {f['file']}")


def fetch(names, full):
    manifest = load()
    bad = problems(manifest)
    if bad:
        sys.exit("manifest problems:\n  " + "\n  ".join(bad))
    os.makedirs(DEST, exist_ok=True)
    fetched = 0
    for d in selected(manifest, names, full):
        name, target = d["name"], os.path.join(DEST, d["name"])
        if "fetched_by" in d:
            print(f"· {name}: fetched by {d['fetched_by']}")
            continue
        if os.path.exists(os.path.join(target, ".complete")):
            print(f"✓ {name} (already here)")
            continue
        total = sum(f["size"] for f in d["files"])
        print(f"↓ {name} ({total / 2**30:.2f} GiB, Zenodo record {record_of(d)})")
        if any(f["unpack"] == "subset" for f in d["files"]):
            if len(d["files"]) != 1:
                sys.exit(f"  ✗ {name}: a subset dataset has exactly one archive")
            shutil.rmtree(target, ignore_errors=True)
            os.makedirs(target)
            sha = fetch_subset(d, d["files"][0], target)
            with open(os.path.join(target, ".complete"), "w") as out:
                out.write(sha + "\n")
            images = sum(1 for _, _, fs in os.walk(target) for x in fs if x.lower().endswith(".tif"))
            print(f"  ✓ {name}: {images} image files kept from the streamed archive, verified against Zenodo's MD5 and "
                  f"the central directory's CRC-32s")
            fetched += 1
            continue
        staging = os.path.join(DEST, "_downloads", name)
        os.makedirs(staging, exist_ok=True)
        digests = []
        for f in d["files"]:
            part = os.path.join(staging, f["file"])
            download(d, f, part)
            md5, sha = hashes(part)
            if md5 != f["md5"]:
                os.remove(part)
                sys.exit(f"  ✗ {name}/{f['file']}: MD5 {md5} is not Zenodo's {f['md5']} (deleted)")
            if f["sha256"] is not None and sha != f["sha256"]:
                os.remove(part)
                sys.exit(f"  ✗ {name}/{f['file']}: SHA-256 {sha} does not match the pinned {f['sha256']} (deleted)")
            if f["sha256"] is None:
                print(f"  ! {f['file']}: MD5 matches Zenodo; pin its SHA-256 in tools/ext_manifest.json: {sha}")
            digests.append(sha)
        shutil.rmtree(target, ignore_errors=True)
        os.makedirs(target)
        for f in d["files"]:
            part = os.path.join(staging, f["file"])
            if f["unpack"] == "zip":
                r = subprocess.run([sys.executable, "-I", os.path.join(ROOT, "tools", "extract_zip.py"), part, target])
                if r.returncode != 0:
                    sys.exit(f"  ✗ {name}: {f['file']} failed the safety check; nothing kept")
                os.remove(part)
                for inner in f.get("inner", []):   # each through the same entry-by-entry check, next to where it was
                    path = os.path.join(target, *inner.split("/"))
                    if not os.path.isfile(path):
                        sys.exit(f"  ✗ {name}: {f['file']} has no {inner}")
                    r = subprocess.run([sys.executable, "-I", os.path.join(ROOT, "tools", "extract_zip.py"), path, os.path.dirname(path)])
                    if r.returncode != 0:
                        sys.exit(f"  ✗ {name}: {inner} failed the safety check; nothing kept")
                    os.remove(path)
                    shutil.rmtree(os.path.join(os.path.dirname(path), "__MACOSX"), ignore_errors=True)
            else:
                os.replace(part, os.path.join(target, f["file"]))
        shutil.rmtree(os.path.join(target, "__MACOSX"), ignore_errors=True)   # macOS resource forks, not images
        with open(os.path.join(target, ".complete"), "w") as out:
            out.write("\n".join(digests) + "\n")
        shutil.rmtree(staging)
        images = sum(1 for _, _, fs in os.walk(target) for x in fs if x.lower().endswith((".tif", ".tiff", ".mrc")))
        print(f"  ✓ {name}: {images} image files, verified against Zenodo's MD5s{' and the pinned SHA-256s' if all(f['sha256'] for f in d['files']) else ''}")
        fetched += 1
    try:
        os.rmdir(os.path.join(DEST, "_downloads"))
    except OSError:
        pass
    write_readme(manifest)
    print(f"done: {fetched} dataset(s) fetched into data/ext")


def write_readme(manifest):
    lines = ["Public datasets downloaded by tools/fetch_ext.sh. Credit the authors (see ATTRIBUTIONS.md in the DORA",
             "repository for the full list and licences). Never commit this folder.", ""]
    for d in manifest["datasets"]:
        if "fetched_by" not in d:
            lines.append(f"{d['name']:<27} {d['licence']:<11} doi:{d['doi']}  {d['title']}")
    with open(os.path.join(DEST, "README.txt"), "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")


def verify_local(names):
    """Each dataset present under data/ext must have been unpacked from exactly its pinned files."""
    manifest = load()
    present = missing = 0
    failures = []
    for d in manifest["datasets"]:
        if "fetched_by" in d or (names and d["name"] not in names):
            continue
        marker = os.path.join(DEST, d["name"], ".complete")
        if not os.path.exists(marker):
            missing += 1
            continue
        present += 1
        with open(marker) as f:
            recorded = f.read().split()
        pins = [f["sha256"] for f in d["files"]]
        if None in pins:
            failures.append(f"{d['name']} is downloaded but not fully pinned: add these SHA-256s to the manifest: {' '.join(recorded)}")
        elif recorded != pins:
            failures.append(f"{d['name']} was unpacked from files that don't match its pins (re-run tools/fetch_ext.sh {d['name']})")
        for f in d["files"]:
            if "subset" in f:   # a kept subset is re-hashed file by file: nothing missing, nothing extra, nothing changed
                msg = subset_drift(d, f["subset"])
                if msg:
                    failures.append(msg)
    for msg in failures:
        print(f">> {msg}")
    print(f"present {present} missing {missing}")
    return 1 if failures else 0


def subset_drift(d, s):
    """None if the kept files under data/ext/NAME are exactly the pinned ones, byte for byte; else what differs."""
    if s["pins_sha256"] is None:
        return f"{d['name']}: its kept files are not pinned yet (pins_sha256 is null)"
    pins = read_pins(os.path.join(ROOT, s["pins"]))
    root = os.path.join(DEST, d["name"])
    found = {os.path.relpath(os.path.join(dp, x), root).replace(os.sep, "/")
             for dp, _, fs in os.walk(root) for x in fs if not x.startswith(".")}
    if found != set(pins):
        return (f"{d['name']}: {len(set(pins) - found)} pinned files missing, {len(found - set(pins))} files not in "
                f"{s['pins']} (re-run tools/fetch_ext.sh {d['name']})")
    changed = [p for p, want in pins.items() if hashes(os.path.join(root, *p.split("/")))[1] != want]
    if changed:
        return f"{d['name']}: {len(changed)} kept files differ from their pins, first {changed[0]}"
    return None


def attributions(manifest):
    """ATTRIBUTIONS.md, generated: the datasets DORA may download, with licence, permitted use and credit."""
    out = [
        "# Data attributions",
        "",
        "<!-- Generated by tools/ext_data.py attributions from tools/ext_manifest.json. Do not edit by hand. -->",
        "",
        "DORA downloads these public datasets for training and benchmarking. None of them is in this repository.",
        "**A model DORA ships is trained only on synthetic data and on datasets marked *train* below** (licences that",
        "allow it without share-alike terms: CC BY 4.0 or CC0). Datasets marked *eval-only* are benchmarks only. When",
        "you use any of them, credit the authors as listed.",
        "",
        "| Dataset | Licence | Use | Source | Credit |",
        "|---|---|---|---|---|",
    ]
    for d in manifest["datasets"]:
        source = f"[doi:{d['doi']}](https://doi.org/{d['doi']})" if d.get("doi") else f"`{d['fetched_by']}`"
        out.append(f"| `{d['name']}` | [{d['licence']}]({LICENCES[d['licence']]}) | {d['use']} | {source} | {d['creators']} |")
    out += ["", "## Citations", ""]
    for d in manifest["datasets"]:
        content = d["content"][0].upper() + d["content"][1:]
        out.append(f"- **`{d['name']}`**: {d['title']}. {content}. Cite: {d['citation']}.")
    out += ["", "## Considered and not used", ""]
    for x in manifest.get("excluded", []):
        doi = f" (doi:{x['doi']})" if x.get("doi") else ""
        out.append(f"- **{x['name']}**{doi}: {x['reason']}.")
    return "\n".join(out) + "\n"


def main(argv):
    sys.stdout.reconfigure(line_buffering=True)   # progress shows up live in logs
    if not argv or argv[0] in ("-h", "--help"):
        print(__doc__)
        return 2
    cmd, rest = argv[0], argv[1:]
    if cmd == "check":
        manifest = load()
        bad = problems(manifest)
        for msg in bad:
            print(f">> {msg}")
        ds = [d for d in manifest["datasets"] if "fetched_by" not in d]
        files = [f for d in ds for f in d["files"]]
        size = lambda tier: sum(f["size"] for d in ds if d["tier"] == tier for f in d["files"]) / 2**30
        print(f"{len(ds)} datasets ({sum(d['tier'] == 'core' for d in ds)} core, {sum(d['tier'] == 'full' for d in ds)} full), "
              f"{len(files)} files: core {size('core'):.2f} GiB, full {size('full'):.1f} GiB; "
              f"{sum(f['sha256'] is not None for f in files)} of {len(files)} SHA-256s pinned; "
              f"{sum(d['use'] == 'train' for d in manifest['datasets'])} trainable, "
              f"{sum(d['use'] == 'eval-only' for d in manifest['datasets'])} eval-only")
        return 1 if bad else 0
    if cmd == "fetch":
        fetch([a for a in rest if a != "--full"], "--full" in rest)
        return 0
    if cmd == "verify-local":
        return verify_local(rest)
    if cmd == "attributions":
        text = attributions(load())
        if "--check" in rest:
            current = open(ATTRIBUTIONS, encoding="utf-8").read() if os.path.exists(ATTRIBUTIONS) else ""
            if current != text:
                print(">> ATTRIBUTIONS.md is out of date: run python3 -I tools/ext_data.py attributions")
                return 1
            print("ATTRIBUTIONS.md matches the manifest")
            return 0
        with open(ATTRIBUTIONS, "w", encoding="utf-8") as f:
            f.write(text)
        print(f"wrote {os.path.relpath(ATTRIBUTIONS, ROOT)}")
        return 0
    print(__doc__)
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
