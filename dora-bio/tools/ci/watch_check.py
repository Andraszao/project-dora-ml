#!/usr/bin/env python3
"""Gate 53's helpers for `dora-bio watch` (brick 53). Standard library only.

  watch_check.py copy SRC DST CHUNKS PAUSE_S     write SRC to DST in CHUNKS pieces, flushing each and pausing between
                                                 them, as acquisition software does
  watch_check.py reader DIR STOP OUT NAME=PAGES...
                                                 until the file STOP exists, poll DIR every few milliseconds; every
                                                 visible (not hidden) .tif it ever sees must already be a complete TIFF
                                                 whose page count is the one given for its name. Writes one line per
                                                 file to OUT ("ok NAME PAGES" or "BAD NAME why") and exits 1 on any BAD.

A "complete TIFF" here: a classic little- or big-endian TIFF whose IFD chain ends, whose every strip lies inside the
file, with the expected number of pages. A half-written file fails one of those.
"""
import os
import struct
import sys
import time


def pages(path):
    """Number of pages of a complete classic TIFF; raises ValueError for anything else."""
    with open(path, "rb") as f:
        data = f.read()
    if len(data) < 8:
        raise ValueError(f"{len(data)} bytes")
    order = {b"II": "<", b"MM": ">"}.get(data[:2])
    if order is None or struct.unpack(order + "H", data[2:4])[0] != 42:
        raise ValueError("not a classic TIFF header")
    offset = struct.unpack(order + "I", data[4:8])[0]
    count, seen = 0, set()
    sizes = {1: 1, 2: 1, 3: 2, 4: 4, 5: 8, 6: 1, 7: 1, 8: 2, 9: 4, 10: 8, 11: 4, 12: 8, 16: 8}

    def values(tag_type, n, field):
        size = sizes.get(tag_type, 1) * n
        start = field if size > 4 else None
        if start is None:
            raw = field_bytes
        else:
            if start + size > len(data):
                raise ValueError("a tag's values lie past the end of the file")
            raw = data[start:start + size]
        fmt = {3: "H", 4: "I", 16: "Q"}.get(tag_type)
        return list(struct.unpack(order + fmt * n, raw[: struct.calcsize(fmt) * n])) if fmt else []

    while offset:
        if offset in seen or offset + 2 > len(data):
            raise ValueError("an IFD lies past the end of the file")
        seen.add(offset)
        n = struct.unpack(order + "H", data[offset:offset + 2])[0]
        end = offset + 2 + 12 * n + 4
        if end > len(data):
            raise ValueError("an IFD runs past the end of the file")
        tags = {}
        for k in range(n):
            entry = data[offset + 2 + 12 * k: offset + 14 + 12 * k]
            tag, tag_type, number = struct.unpack(order + "HHI", entry[:8])
            field_bytes = entry[8:12]
            field = struct.unpack(order + "I", field_bytes)[0]
            if tag in (273, 279):
                tags[tag] = values(tag_type, number, field)
        offsets, counts = tags.get(273, []), tags.get(279, [])
        if not offsets or len(offsets) != len(counts):
            raise ValueError("a page without strips")
        if any(o + c > len(data) for o, c in zip(offsets, counts)):
            raise ValueError("a strip lies past the end of the file")
        count += 1
        offset = struct.unpack(order + "I", data[end - 4:end])[0]
    return count


def copy(src, dst, chunks, pause):
    with open(src, "rb") as f:
        data = f.read()
    step = -(-len(data) // chunks)
    with open(dst, "wb") as out:
        for k in range(0, len(data), step):
            out.write(data[k:k + step])
            out.flush()
            os.fsync(out.fileno())
            time.sleep(pause)


def reader(folder, stop, out, expected):
    verdicts = {}
    while True:
        last = os.path.exists(stop)
        for name in sorted(os.listdir(folder)):
            if name.startswith(".") or not name.lower().endswith(".tif") or name in verdicts:
                continue
            path = os.path.join(folder, name)
            try:
                found = pages(path)
            except ValueError as e:
                verdicts[name] = f"BAD {name} incomplete when first seen: {e}"
                continue
            except OSError:
                continue
            want = expected.get(name)
            verdicts[name] = f"ok {name} {found}" if want is None or found == want else f"BAD {name} {found} pages, {want} expected"
        if last:
            break
        time.sleep(0.003)
    with open(out, "w") as f:
        for line in verdicts.values():
            f.write(line + "\n")
    return 1 if any(v.startswith("BAD") for v in verdicts.values()) else 0


def main(argv):
    if len(argv) == 6 and argv[1] == "copy":
        copy(argv[2], argv[3], int(argv[4]), float(argv[5]))
        return 0
    if len(argv) >= 5 and argv[1] == "reader":
        expected = {k: int(v) for k, v in (a.split("=", 1) for a in argv[5:])}
        return reader(argv[2], argv[3], argv[4], expected)
    if len(argv) == 3 and argv[1] == "pages":
        print(pages(argv[2]))
        return 0
    print(__doc__, file=sys.stderr)
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv))
