"""Checks store/listing.md and store/listings/*.md against Partner Center's limits.

Usage: python scripts/check-store-listings.py [store/listings/<lang>.md ...]   (default: English and every language)
Each file needs six sections after its title, in Partner Center's order: Description, What's new, Product features,
Screenshot captions, Search terms, Short description, then Copyright and trademark info, Additional license terms and Developed by, which are
the same English text as store/listing.md in every file. The headings are English in every file (Partner Center's field names); only the text
under them is translated. Exit code 1 when any file breaks a limit.
"""
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
ENGLISH = {"short": "Short description", "desc": "Description (", "new": "What's new in this version",
           "features": "Product features", "captions": "Screenshot captions", "terms": "Search terms"}
ORDER = ["desc", "new", "features", "captions", "terms", "short"] # Partner Center's order: Short description sits near the end
HEADINGS = ["Description", "What's new in this version", "Product features", "Screenshot captions", "Search terms",
            "Short description"]
# Pasted as they are in every language (legal text and a name), after the six translated sections.
SHARED = ["Copyright and trademark info", "Additional license terms", "Developed by"]


def sections(text):
    parts = re.split(r"^## (.+)$", text, flags=re.M)
    return [(parts[i].strip(), parts[i + 1].strip()) for i in range(1, len(parts), 2)]


def body(text):
    return re.sub(r"<!--.*?-->", "", text, flags=re.S).strip()


def check(path):
    text = path.read_text(encoding="utf-8")
    found = sections(text)
    if path.name == "listing.md":
        by_key = {}
        for key, start in ENGLISH.items():
            match = [b for h, b in found if h.startswith(start)]
            by_key[key] = match[0] if match else None
    else:
        if [h for h, _ in found] != HEADINGS + SHARED:
            return [f"headings must be English, in order: {', '.join(HEADINGS + SHARED)} (found {', '.join(h for h, _ in found)})"]
        english = dict(sections((ROOT / "store" / "listing.md").read_text(encoding="utf-8")))
        for h, b in found[len(HEADINGS):]:
            if b != english.get(h, "").strip():
                return [f"section {h} differs from store/listing.md (it is pasted unchanged in every language)"]
        by_key = dict(zip(ORDER, (b for _, b in found)))
    problems = []
    for key in ORDER:
        if not by_key.get(key):
            problems.append(f"missing section: {ENGLISH[key]}")
    if problems:
        return problems
    short, desc, new = body(by_key["short"]), body(by_key["desc"]), body(by_key["new"])
    if len(short) > 270: problems.append(f"short description {len(short)} > 270 characters")
    if len(desc) > 10000: problems.append(f"description {len(desc)} > 10000 characters")
    if len(new) > 1500: problems.append(f"what's new {len(new)} > 1500 characters")
    features = re.findall(r"^\d+\.\s+(.+)$", body(by_key["features"]), flags=re.M)
    if len(features) != 20: problems.append(f"{len(features)} product features, expected 20")
    for n, f in enumerate(features, 1):
        if len(f) > 200: problems.append(f"feature {n}: {len(f)} > 200 characters")
    captions = re.findall(r"^\d+\.\s+(.+)$", body(by_key["captions"]), flags=re.M)
    if len(captions) != 4: problems.append(f"{len(captions)} screenshot captions, expected 4")
    for n, c in enumerate(captions, 1):
        if len(c) > 200: problems.append(f"caption {n}: {len(c)} > 200 characters")
    terms = [t.strip() for t in body(by_key["terms"]).split(",") if t.strip()]
    if len(terms) > 7: problems.append(f"{len(terms)} search terms > 7")
    for t in terms:
        if len(t) > 40: problems.append(f"search term over 40 characters: {t}")
    words = sum(len(t.split()) for t in terms)
    if words > 21: problems.append(f"search terms have {words} words > 21")
    for brand in ("Hotline AI",):
        if brand not in desc: problems.append(f"description lacks '{brand}'")
    return problems


def main(args):
    files = [Path(a) for a in args] or [ROOT / "store/listing.md", *sorted((ROOT / "store/listings").glob("*.md"))]
    bad = 0
    for f in files:
        problems = check(f)
        print(f"{'FAIL' if problems else 'ok  '} {f.name}" + "".join(f"\n     {p}" for p in problems))
        bad += bool(problems)
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
