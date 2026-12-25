"""Check that the bundled Japanese font has a glyph for every character used in the translations.

  python tools/check_glyphs.py <font.otf>

Prints the characters the font cannot show (with the terms that use them) and exits with 1 if
there are any. Text that the game's own fonts show is skipped: ASCII, texts that stay as they are in
English, and the names of other languages in their own script. Needs only the standard library.
"""
import argparse
import os
import struct
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import translations  # noqa: E402

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8")


def read_cmap(path):
    """Set of code points the font maps to a real glyph (OpenType cmap formats 4 and 12)."""
    with open(path, "rb") as f:
        data = f.read()
    num_tables = struct.unpack_from(">H", data, 4)[0]
    tables = {}
    for i in range(num_tables):
        tag, _, offset, length = struct.unpack_from(">4sIII", data, 12 + 16 * i)
        tables[tag] = (offset, length)
    base = tables[b"cmap"][0]
    _, count = struct.unpack_from(">HH", data, base)
    subtables = {}
    for i in range(count):
        platform, encoding, offset = struct.unpack_from(">HHI", data, base + 4 + 8 * i)
        subtables[(platform, encoding)] = base + offset

    for key in ((3, 10), (0, 6), (0, 4)):
        if key in subtables:
            start = subtables[key]
            if struct.unpack_from(">H", data, start)[0] == 12:
                n_groups = struct.unpack_from(">I", data, start + 12)[0]
                cps = set()
                for g in range(n_groups):
                    first, last, glyph = struct.unpack_from(">III", data, start + 16 + 12 * g)
                    if glyph == 0:
                        first += 1
                    cps.update(range(first, last + 1))
                return cps

    for key in ((3, 1), (0, 3)):
        if key in subtables:
            start = subtables[key]
            seg2 = struct.unpack_from(">H", data, start + 6)[0]
            seg = seg2 // 2
            ends = struct.unpack_from(">%dH" % seg, data, start + 14)
            starts = struct.unpack_from(">%dH" % seg, data, start + 16 + seg2)
            deltas = struct.unpack_from(">%dh" % seg, data, start + 16 + 2 * seg2)
            ro_pos = start + 16 + 3 * seg2
            range_offsets = struct.unpack_from(">%dH" % seg, data, ro_pos)
            cps = set()
            for i in range(seg):
                for cp in range(starts[i], ends[i] + 1):
                    if cp == 0xFFFF:
                        continue
                    if range_offsets[i] == 0:
                        glyph = (cp + deltas[i]) & 0xFFFF
                    else:
                        pos = ro_pos + 2 * i + range_offsets[i] + 2 * (cp - starts[i])
                        glyph = struct.unpack_from(">H", data, pos)[0]
                        if glyph:
                            glyph = (glyph + deltas[i]) & 0xFFFF
                    if glyph:
                        cps.add(cp)
            return cps
    raise ValueError("no usable cmap subtable in " + path)


LANGUAGE_LIST = "Menu/Preferences/Language/"


def text_in_bundled_font(term, ja):
    if ja == translations.SAME:
        return ""
    if term.startswith(LANGUAGE_LIST):
        return ja.split(" (")[0]  # 韓国語 (한국어)
    return ja


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("font")
    font = ap.parse_args().font
    covered = read_cmap(font)
    tr = translations.read_translations()
    missing = {}
    for term, e in tr.items():
        for ch in text_in_bundled_font(term, e["ja"]):
            if ord(ch) >= 0x80 and ord(ch) not in covered:
                missing.setdefault(ch, []).append(term)
    if not missing:
        print("glyphs OK: every character used in %d translations is in %s" % (len(tr), os.path.basename(font)))
        return 0
    print("characters missing from %s:" % os.path.basename(font))
    for ch, terms in sorted(missing.items()):
        print("  U+%04X %s  (%d) e.g. %s" % (ord(ch), ch, len(terms), ", ".join(terms[:3])))
    return 1


if __name__ == "__main__":
    sys.exit(main())
