"""The Japanese translations (translation/ja), and the checks that need nothing else.

The files translation/ja/<Category>.json contain
  { "<term>": { "src": "<hash of the English text>", "ja": "<Japanese>" }, ... }

The English text belongs to the game's rights holders, so it is never stored in this repository: "src"
is only the beginning of its MD5, and "ja" is "=" if the text stays as it is in English.

Two files hold text that is not part of the game's localisation data (the plugin replaces it in the
running game):
  Labels.json   labels typed straight into the game's menus: "Labels/<parent object>/<object>"
  Code.json     messages written in the game's code: "Code/<class>.<method>/<description>"
"""
import hashlib
import json
import os
import re

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TR_DIR = os.path.join(ROOT, "translation", "ja")

# Stored instead of a "translation" that is identical to the English text (key names, song titles,
# asset paths ...), so that the repository never contains the game's English text.
SAME = "="

TAG_RX = re.compile(r"</?[A-Za-z][^<>]*>")
PLURAL_RX = re.compile(r"\[i2p_[A-Za-z]+\]")
SPEC_RX = re.compile(r"\[i2s_[A-Za-z]+\]")
# Placeholders as the game reads them, and texts that look like one but are not ("{[名前]}", "{0").
GOOD_PH_RX = re.compile(r"\{\[[A-Za-z0-9_/]+\]\}|\{\d+[^{}]*\}")
TAG_NAME_RX = re.compile(r"</?([A-Za-z]+)")
UNPAIRED_TAGS = ("alpha", "br", "sprite")
# Characters that nobody types on purpose: control characters and halves of a surrogate pair.
INVISIBLE_RX = re.compile("[\x00-\x08\x0b\x0c\x0e-\x1f\x7f-\x9f\ud800-\udfff\ufeff\ufffd]")
HASH_RX = re.compile(r"[0-9a-f]{10}")
# Terms of the two files that are not part of the game's localisation data.
OUTSIDE_SOURCE = {
    "Labels": re.compile(r"Labels/[^/]+/.+"),
    "Code": re.compile(r"Code/[^/]+\.[^/.]+/[^/]+"),
}


def md5_10(text):
    return hashlib.md5(text.encode("utf-8")).hexdigest()[:10]


def esc(s):
    return s.replace("\\", "\\\\").replace("\t", "\\t").replace("\r", "\\r").replace("\n", "\\n")


def _reject_duplicates(pairs):
    data = dict(pairs)
    if len(data) != len(pairs):
        keys = [key for key, _ in pairs]
        raise ValueError("the key %s is there twice" % next(repr(k) for k in keys if keys.count(k) > 1))
    return data


def load_json(path):
    """Ends the program with a message if the file cannot be used. A key that is there twice is an
    error: Python would silently take the last one."""
    try:
        with open(path, encoding="utf-8-sig") as f:
            return json.load(f, object_pairs_hook=_reject_duplicates)
    except (OSError, ValueError) as e:
        raise SystemExit("error: %s: %s" % (path, e))


def write_files(texts):
    """Writes {path: text}. An error or an interruption leaves the old file, never a part of the new one."""
    encoded = {path: text.encode("utf-8") for path, text in texts.items()}
    for path, data in encoded.items():
        with open(path + ".tmp", "wb") as f:
            f.write(data)
        os.replace(path + ".tmp", path)


def category(term):
    cat = term.split("/")[0].strip() or "Misc"
    return re.sub(r"[^A-Za-z0-9_-]", "_", cat)


def read_translations():
    """term -> {"src", "ja"}, exactly as it is in translation/ja."""
    tr = {}
    if not os.path.isdir(TR_DIR):
        return tr
    for name in sorted(os.listdir(TR_DIR)):
        if not name.endswith(".json"):
            continue
        path = os.path.join(TR_DIR, name)
        for term, e in load_json(path).items():
            # Each term has one place, so that no translation can hide another one.
            if category(term) + ".json" != name:
                raise SystemExit("error: %s: %r belongs in %s.json" % (path, term, category(term)))
            if not isinstance(e, dict) or sorted(e) != ["ja", "src"] or not all(isinstance(v, str) for v in e.values()):
                raise SystemExit('error: %s: %r needs a text for "src" and "ja", and nothing else' % (path, term))
            tr[term] = e
    return tr


def tags_are_nested(text):
    """True if every tag is closed, and in the right order."""
    opened = []
    for tag in TAG_RX.findall(text):
        name = TAG_NAME_RX.match(tag).group(1).lower()
        if tag.startswith("</"):
            if not opened or opened.pop() != name:
                return False
        elif name not in UNPAIRED_TAGS:
            opened.append(name)
    return not opened


def text_problems(ja):
    """Mistakes that can be seen without the English text."""
    problems = []
    if not ja.strip():
        problems.append("empty translation")
    if ja.strip() == "＝":
        problems.append("the mark for a text that stays as it is in English is a half-width =")
    invisible = sorted(set(INVISIBLE_RX.findall(ja)))
    if invisible:
        problems.append("contains the character %s" % ", ".join("U+%04X" % ord(ch) for ch in invisible))
    rest = GOOD_PH_RX.sub("", ja)
    if "{" in rest or "}" in rest:
        problems.append("a placeholder is damaged")
    if not tags_are_nested(ja) or "<" in TAG_RX.sub("", ja):
        problems.append("a tag is damaged or not closed")
    rest = SPEC_RX.sub("", PLURAL_RX.sub("", rest))
    if "[i2" in rest or rest.count("[") != rest.count("]"):
        problems.append("a marker in [ ] is damaged")
    return problems


def entry_problems(term, entry):
    """Mistakes in an entry of translation/ja that can be seen without the English text."""
    if entry["ja"] == SAME or (entry["ja"] == "" and category(term) == "Code"):
        problems = []  # the game's code puts spaces between words, which Japanese does not need
    else:
        problems = text_problems(entry["ja"])
        if md5_10(entry["ja"]) == entry["src"]:
            problems.append("this is the English text; write %s instead" % SAME)
    if not HASH_RX.fullmatch(entry["src"]):
        problems.append('"src" has to be the first 10 digits of the MD5 of the English text')
    if term != term.strip() or re.search(r"[\t\r\n]", term):
        problems.append("the term contains spaces or line breaks that do not belong there")
    key_rx = OUTSIDE_SOURCE.get(category(term))
    if key_rx and not key_rx.fullmatch(term):
        problems.append("the term does not have the form %s" % key_rx.pattern)
    return problems


def print_problems():
    """Prints the mistakes in translation/ja that can be seen without the English text. Returns their number."""
    problems = [(term, p) for term, e in read_translations().items() for p in entry_problems(term, e)]
    for term, problem in problems:
        print("[error] %s: %s" % (term, problem))
    return len(problems)
