"""Compile translation/ja/*.json into the plugin's translation_ja.tsv.

  python tools/build_runtime.py <output path>

The runtime file contains only term keys, source hashes and Japanese text. Terms whose text stays
the same as in English are left out (the game then shows its own English text).

Nothing is written if a translation has a mistake, for example a damaged placeholder.
"""
import argparse
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import translations  # noqa: E402

if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("output")
    out_path = ap.parse_args().output
    bad = translations.print_problems()
    if bad:
        print("%d errors in translation/ja, nothing written" % bad)
        return 1
    tr = translations.read_translations()
    lines = ["# TPH-JapanesePatch translation data (term, source hash, Japanese)"]
    for term in sorted(tr):
        e = tr[term]
        if e["ja"] == translations.SAME:
            continue
        lines.append("%s\t%s\t%s" % (term, e["src"], translations.esc(e["ja"])))
    os.makedirs(os.path.dirname(os.path.abspath(out_path)), exist_ok=True)
    translations.write_files({out_path: "\n".join(lines) + "\n"})
    print("wrote %d entries to %s (%d kept in English)" % (len(lines) - 1, out_path, len(tr) - len(lines) + 1))
    return 0


if __name__ == "__main__":
    sys.exit(main())
