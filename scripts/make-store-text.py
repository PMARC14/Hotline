"""Writes the Store listings as one page of copy boxes: artifacts/store/listing.html (open it in a browser).

Usage: python scripts/make-store-text.py
Reads store/listing.md (English) and store/listings/<lang>.md. Pick a language at the top; every Partner Center box is its
own read-only text box, in the order Partner Center asks for them (product name, description, what's new, each product
feature, each screenshot caption, each search term, short description, copyright, license terms, developer; English also
short title and trailer title). Click a box and Ctrl+A selects only that box; or press its Copy button. Run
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

OUT = ROOT / "artifacts" / "store" / "listing.html"


def by_prefix(found, prefix):
    match = [b for h, b in found if h.startswith(prefix)]
    return check.body(match[0]) if match else None


def numbered(text):
    return re.findall(r"^\d+\.\s+(.+)$", text, flags=re.M)


def unwrap(text):
    """The .md sources wrap at about 120 characters; Partner Center keeps every line break, so join the wrapped lines back.
    Kept: blank lines, a line starting a bullet (•), an ALL-CAPS heading and the line after it. An indented line continues
    the bullet above it."""
    if not text:
        return text
    lines, out = text.split("\n"), []
    for line in lines:
        caps = lambda l: l.strip() and l.strip() == l.strip().upper() and any(c.isalpha() for c in l)
        if out and out[-1].strip() and line.strip():
            prev = out[-1]
            continues = line[:1].isspace() or (
                not line.lstrip().startswith("•") and not prev.lstrip().startswith("•") and not caps(prev) and not caps(line))
            if continues:
                out[-1] = prev.rstrip() + " " + line.strip()
                continue
        out.append(line.rstrip())
    return "\n".join(out)


def fields(path, english):
    """(group, label, text) for every Partner Center box, in Partner Center's order."""
    found = check.sections(path.read_text(encoding="utf-8"))
    get = (lambda prefix: by_prefix(found, prefix))
    out = [("Product name", "Product name", "Hotline AI"),
           ("Description", "Description", get("Description")),
           ("What's new in this version", "What's new in this version", get("What's new in this version"))]
    out += [("Product features", f"Feature {n}", t) for n, t in enumerate(numbered(get("Product features")), 1)]
    out += [("Screenshot captions", f"Screenshot {n}", t) for n, t in enumerate(numbered(get("Screenshot captions")), 1)]
    out += [("Search terms", f"Search term {n}", t)
            for n, t in enumerate([t.strip() for t in get("Search terms").split(",") if t.strip()], 1)]
    out += [(h, h, get(h)) for h in ["Short description", "Copyright and trademark info", "Additional license terms", "Developed by"]]
    if english:
        trailer = get("Trailer")
        out += [("Entered once", "Short title", get("Short title")),
                ("Entered once", "Trailer title", trailer.split("\n\n")[1] if trailer else "")]
    return [(g, label, unwrap(text)) for g, label, text in out]


PAGE = """<!DOCTYPE html>
<html><head><meta charset="utf-8"><title>Hotline AI: Store listing text</title>
<style>
 body { font: 14px/1.4 "Segoe UI", sans-serif; background: #1c1b22; color: #eee; margin: 0 auto; max-width: 980px; padding: 16px 24px 80px; }
 header { position: sticky; top: 0; background: #1c1b22; padding: 10px 0; border-bottom: 1px solid #444; z-index: 1; }
 select { font-size: 15px; padding: 4px 8px; }
 h2 { font-size: 15px; margin: 22px 0 6px; color: #c9a7ff; }
 .box { display: grid; grid-template-columns: 150px 1fr 70px; gap: 8px; align-items: start; margin: 4px 0; }
 .box label { padding-top: 6px; color: #aaa; }
 textarea { width: 100%; box-sizing: border-box; resize: vertical; font: inherit; background: #2a2833; color: #fff; border: 1px solid #555; border-radius: 4px; padding: 5px 7px; }
 textarea:focus { outline: 2px solid #8a5cff; }
 button { padding: 5px 8px; background: #3b3548; color: #fff; border: 1px solid #666; border-radius: 4px; cursor: pointer; }
 button.done { background: #2f6b3a; }
 .lang { display: none; } .lang.on { display: block; }
 small { color: #888; }
</style></head><body>
<header>Language <select id="pick">__OPTIONS__</select>
 <small>Click a box: it selects all of it (Ctrl+A stays inside the box). Or press Copy.</small></header>
__LANGS__
<script>
 const pick = document.getElementById('pick');
 const show = () => document.querySelectorAll('.lang').forEach(d => d.classList.toggle('on', d.id === pick.value));
 pick.onchange = show; show();
 document.querySelectorAll('textarea').forEach(t => {
   t.addEventListener('focus', () => t.select());
 });
 document.querySelectorAll('button').forEach(b => b.onclick = async () => {
   const t = b.parentElement.querySelector('textarea');
   try { await navigator.clipboard.writeText(t.value); } catch { t.select(); document.execCommand('copy'); }
   b.textContent = 'Copied'; b.classList.add('done');
 });
</script></body></html>
"""


def page(listings):
    from html import escape
    options, langs = [], []
    for tag, name, items in listings:
        options.append(f'<option value="{tag}">{escape(name)}</option>')
        parts, group = [f'<div class="lang" id="{tag}">'], None
        for g, label, text in items:
            if g != group:
                parts.append(f"<h2>{escape(g)}</h2>")
                group = g
            # Sized from the text, not measured: boxes of hidden languages measure as zero. One line, two for a long
            # paragraph, five (scroll or drag for more) for several paragraphs.
            text = text or ""
            rows = 5 if "\n" in text.strip() else 2 if len(text) > 110 else 1
            parts.append(f'<div class="box"><label>{escape(label)}</label><textarea readonly rows="{rows}">{escape(text or "")}</textarea>'
                         '<button type="button">Copy</button></div>')
        parts.append("</div>")
        langs.append("\n".join(parts))
    return PAGE.replace("__OPTIONS__", "".join(options)).replace("__LANGS__", "\n".join(langs))


NAMES = {"de": "German", "es": "Spanish", "fr": "French", "hi": "Hindi", "id": "Indonesian", "it": "Italian", "ja": "Japanese",
         "ko": "Korean", "nl": "Dutch", "pl": "Polish", "pt-BR": "Portuguese (Brazil)", "tr": "Turkish", "uk": "Ukrainian",
         "vi": "Vietnamese", "zh-Hans": "Chinese (Simplified)", "zh-Hant": "Chinese (Traditional)"}


def main():
    listings = [("en", "English (United States)", fields(ROOT / "store" / "listing.md", english=True))]
    for path in sorted((ROOT / "store" / "listings").glob("*.md"), key=lambda p: NAMES.get(p.stem, p.stem)):
        listings.append((path.stem, NAMES.get(path.stem, path.stem), fields(path, english=False)))
    OUT.parent.mkdir(parents=True, exist_ok=True)
    OUT.write_text(page(listings), encoding="utf-8")
    old = OUT.parent / "text"  # the earlier per-language text files
    if old.is_dir():
        shutil.rmtree(old)
    print(OUT)


if __name__ == "__main__":
    main()
