"""Splits the Store listings into one plain-text file per Partner Center box, for Ctrl+A, Ctrl+C.

Usage: python scripts/make-store-text.py
Reads store/listing.md (English) and store/listings/<lang>.md; writes artifacts/store/text/<lang>/ with the files numbered in
the order Partner Center asks for them: product name, description, what's new, the 20 features, the 4 screenshot captions,
the 7 search terms, short description, copyright, license terms, developer (English also: short title, trailer title).
The folder is rebuilt each run. Run scripts/check-store-listings.py first; this script only splits, it doesn't check limits.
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


def write(folder, name, text):
    (folder / f"{name}.txt").write_text(text.strip() + "\n", encoding="utf-8")


def split(path, folder, english):
    found = check.sections(path.read_text(encoding="utf-8"))
    get = (lambda prefix: by_prefix(found, prefix))
    folder.mkdir(parents=True, exist_ok=True)
    write(folder, "01 Product name", "Hotline AI")
    write(folder, "02 Description", get("Description"))
    write(folder, "03 What's new in this version", get("What's new in this version"))
    for n, feature in enumerate(numbered(get("Product features")), 1):
        write(folder, f"04 Product feature {n:02}", feature)
    for n, caption in enumerate(numbered(get("Screenshot captions")), 1):
        write(folder, f"05 Screenshot caption {n}", caption)
    for n, term in enumerate([t.strip() for t in get("Search terms").split(",") if t.strip()], 1):
        write(folder, f"06 Search term {n}", term)
    write(folder, "07 Short description", get("Short description"))
    for n, heading in enumerate(["Copyright and trademark info", "Additional license terms", "Developed by"], 8):
        write(folder, f"{n:02} {heading}", get(heading))
    if english:
        write(folder, "11 Short title", get("Short title"))
        trailer = get("Trailer")
        write(folder, "12 Trailer title", trailer.split("\n\n")[1] if trailer else "")


def main():
    if OUT.exists():
        shutil.rmtree(OUT)
    split(ROOT / "store" / "listing.md", OUT / "en", english=True)
    for path in sorted((ROOT / "store" / "listings").glob("*.md")):
        split(path, OUT / path.stem, english=False)
    print(f"{OUT}: {len(list(OUT.iterdir()))} languages")


if __name__ == "__main__":
    main()
