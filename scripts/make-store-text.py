"""Writes each Store listing as one plain-text file to copy from: artifacts/store/text/<lang>.txt.

Usage: python scripts/make-store-text.py
Reads store/listing.md (English) and store/listings/<lang>.md. Each field sits under a divider line, in the order Partner
Center asks for them: product name, description, what's new, product features, screenshot captions, search terms, short
description, copyright, license terms, developer (English also: short title, trailer title). Features, captions and search
terms are one per line without numbers, so each line is one box. The folder is rebuilt each run. Run
scripts/check-store-listings.py first; this script only rearranges, it doesn't check limits.
"""
import importlib.util
import re
import shutil
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
_spec = importlib.util.spec_from_file_location("check", ROOT / "scripts" / "check-store-listings.py")
check = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(check)

OUT = ROOT / "artifacts" / "store" / "text"


def by_prefix(found, prefix):
    match = [b for h, b in found if h.startswith(prefix)]
    return check.body(match[0]) if match else None


def numbered(text):
    return re.findall(r"^\d+\.\s+(.+)$", text, flags=re.M)


def block(title, text):
    return f"──────── {title} ────────\n{text.strip()}\n"


def listing(path, english):
    found = check.sections(path.read_text(encoding="utf-8"))
    get = (lambda prefix: by_prefix(found, prefix))
    terms = [t.strip() for t in get("Search terms").split(",") if t.strip()]
    blocks = [
        block("Product name", "Hotline AI"),
        block("Description", get("Description")),
        block("What's new in this version", get("What's new in this version")),
        block("Product features (one box per line)", "\n".join(numbered(get("Product features")))),
        block("Screenshot captions (screenshot 1 to 4, one per line)", "\n".join(numbered(get("Screenshot captions")))),
        block("Search terms (one box per line)", "\n".join(terms)),
        block("Short description", get("Short description")),
        block("Copyright and trademark info", get("Copyright and trademark info")),
        block("Additional license terms", get("Additional license terms")),
        block("Developed by", get("Developed by")),
    ]
    if english:
        trailer = get("Trailer")
        blocks += [block("Short title (entered once)", get("Short title")),
                   block("Trailer title (entered once)", trailer.split("\n\n")[1] if trailer else "")]
    return "\n".join(blocks)


def main():
    if OUT.exists():
        shutil.rmtree(OUT)
    OUT.mkdir(parents=True)
    (OUT / "en.txt").write_text(listing(ROOT / "store" / "listing.md", english=True), encoding="utf-8")
    for path in sorted((ROOT / "store" / "listings").glob("*.md")):
        (OUT / f"{path.stem}.txt").write_text(listing(path, english=False), encoding="utf-8")
    print(f"{OUT}: {len(list(OUT.iterdir()))} files")


if __name__ == "__main__":
    main()
