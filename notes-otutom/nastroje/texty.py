#!/usr/bin/env python3
"""Sebere české texty aplikace (strings.xml, Lang.t v Javě, Lang.T v C#) do texty/aplikace.json: klíč → text a kde se používá.
  texty.py             přepíše texty/aplikace.json
  texty.py --kontrola  jen ověří, že soubor odpovídá kódu a že značky {0} sedí s počtem hodnot"""
import collections, hashlib, html, json, os, re, sys

os.chdir(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
LIT = r'"((?:\\.|[^"\\])*)"'
CALL = re.compile(r'\bLang\.[Tt]\(\s*' + LIT + r'\s*([,)])')
COUNT = re.compile(r'\bLang\.[Nn]\(.+?,\s*' + LIT + r',\s*' + LIT + r',\s*' + LIT + r'\)')
ANY = re.compile(r'\bLang\.[Tt]\(\s*(?!")')
texts = collections.OrderedDict()
errors = []


def add(key, text, where):
    if not re.search(r"[^\W\d_]", re.sub(r"\{\d\}", "", text)) or text == "Notes OtuTom":
        return
    t = texts.setdefault(text, {"klic": key, "kde": []})
    if where not in t["kde"]:
        t["kde"].append(where)


def unescape(s):
    return re.sub(r"\\(u[0-9a-fA-F]{4}|.)", lambda m: chr(int(m[1][1:], 16)) if m[1][0] == "u" and len(m[1]) == 5
                  else {"n": "\n", "t": "\t", "r": "\r"}.get(m[1], m[1]), s)


def key(text):
    return "t_" + hashlib.sha1(text.encode()).hexdigest()[:10]


def resource(raw):
    s = html.unescape(re.sub(r"<!\[CDATA\[(.*?)\]\]>", r"\1", raw, flags=re.S))
    if not re.match(r'^".*"$', s, re.S):
        s = re.sub(r"\s+", " ", s).strip()
    s = unescape(s.strip('"') if s.startswith('"') else s)
    if re.search(r"%\d\$[sd]", s):
        s = re.sub(r"%(\d)\$[sd]", lambda m: "{%d}" % (int(m[1]) - 1), s).replace("%%", "%")
    return s


xml = re.sub(r"<!--.*?-->", "", open("app/res/values/strings.xml", encoding="utf-8").read(), flags=re.S)
for m in re.finditer(r'<string name="(\w+)"([^>]*)>(.*?)</string>', xml, re.S):
    if 'translatable="false"' not in m[2]:
        add(m[1], resource(m[3]), "android")
for m in re.finditer(r'<string-array name="(\w+)">(.*?)</string-array>', xml, re.S):
    for i, x in enumerate(re.findall(r"<item>(.*?)</item>", m[2], re.S)):
        add("%s_%d" % (m[1], i), resource(x), "android")
for root, ext in (("app/java", ".java"), ("windows/src", ".cs")):
    for d, ds, fs in sorted(os.walk(root)):
        ds[:] = sorted(x for x in ds if x not in ("bin", "obj"))
        for f in sorted(fs):
            if not f.endswith(ext) or f in ("Lang.java", "Lang.cs"):
                continue
            src = open(os.path.join(d, f), encoding="utf-8").read()
            line = lambda i: "%s:%d" % (f, src.count("\n", 0, i) + 1)
            for m in CALL.finditer(src):
                s = unescape(m[1])
                slots = set(re.findall(r"(?<!\{)\{(\d+)\}", s))
                if slots and m[2] == ")" and "string.Format(" not in src[src.rfind("\n", 0, m.start()):m.start()]:
                    errors.append(line(m.start()) + " značky bez hodnot: " + s)
                if m[2] == "," and not slots:
                    errors.append(line(m.start()) + " hodnoty bez značek: " + s)
                add(key(s), s, f)
            for m in COUNT.finditer(src):
                s = "|".join(unescape(x) for x in m.groups())
                add("n_" + key(s)[2:], s, f)
            for m in ANY.finditer(src):
                errors.append(line(m.start()) + " Lang bez přímého textu")
for f in ("app/assets/cast/app.js", "app/assets/cast/index.html", "app/assets/plugin/prehled.js"):
    src = open(f, encoding="utf-8").read()
    for s in re.findall(r" data-t>([^<]*)<", src) if f.endswith(".html") else re.findall(r"\btr\('((?:[^'\\]|\\.)*)'", src):
        add(key(s), s, os.path.basename(f))
out = json.dumps({v["klic"]: {"cs": k, "kde": v["kde"]} for k, v in texts.items()}, ensure_ascii=False, indent=1) + "\n"
if len({v["klic"] for v in texts.values()}) != len(texts):
    errors.append("dva texty mají stejný klíč")
path = "texty/aplikace.json"
if "--kontrola" in sys.argv:
    if not os.path.exists(path) or open(path, encoding="utf-8").read() != out:
        errors.append(path + " neodpovídá kódu, spusť nastroje/texty.py")
elif not errors:
    open(path, "w", encoding="utf-8").write(out)
print("textů: %d, znaků: %d" % (len(texts), sum(map(len, texts))))
print("\n".join(errors))
sys.exit(1 if errors else 0)
