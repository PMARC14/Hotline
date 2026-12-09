# Inserts translated strings into every Strings.<lang>.resx.
# Usage: python scripts/insert-translations.py src/Hotline.Core/Text/Localization <file.json>...
# Each JSON file is {lang: {key: text}}. Escapes & < >, checks {0} placeholders against English, inserts each key after its
# English predecessor, replaces keys that exist, and prints missing keys and bad placeholders.
import json, re, sys, os
loc = sys.argv[1]
files = sys.argv[2:]
tr = {}
for f in files:
    tr.update(json.load(open(f, encoding='utf-8')))
pat = re.compile(r'  <data name="([^"]+)"[^>]*><value>(.*?)</value></data>\r?\n', re.S)
en = open(os.path.join(loc, 'Strings.resx'), encoding='utf-8').read()
en_items = [(m.group(1), m.group(2)) for m in pat.finditer(en)]
en_map = dict(en_items)
order = [k for k, _ in en_items]

def esc(s):
    return s.replace('&', '&amp;').replace('<', '&lt;').replace('>', '&gt;')

def ph(s):
    return sorted(re.findall(r'\{\d\}', s))

bad = []
for tag, keys in tr.items():
    path = os.path.join(loc, f'Strings.{tag}.resx')
    s = open(path, encoding='utf-8').read()
    nl = '\r\n' if '\r\n' in s else '\n'
    present = {m.group(1) for m in pat.finditer(s)}
    for key, text in keys.items():
        assert key in en_map, (tag, key)
        if ph(text) != ph(en_map[key]):
            bad.append((tag, key, text)); continue
        val = esc(text).replace('\n', nl)
        line = f'  <data name="{key}" xml:space="preserve"><value>{val}</value></data>{nl}'
        if key in present:
            m = re.search(r'  <data name="' + re.escape(key) + r'"[^>]*><value>.*?</value></data>\r?\n', s, re.S)
            s = s[:m.start()] + line + s[m.end():]
            continue
        i = order.index(key)
        anchor = None
        for prev in reversed(order[:i]):
            if prev in present:
                anchor = prev; break
        m = re.search(r'  <data name="' + re.escape(anchor) + r'"[^>]*><value>.*?</value></data>\r?\n', s, re.S)
        s = s[:m.end()] + line + s[m.end():]
        present.add(key)
    open(path, 'w', encoding='utf-8', newline='').write(s)
    missing = set(order) - present
    print(tag, 'missing:', sorted(missing))
print('bad placeholders:', bad)
