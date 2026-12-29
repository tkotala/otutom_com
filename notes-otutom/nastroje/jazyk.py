#!/usr/bin/env python3
"""Překlad textů aplikace: texty/aplikace.json (zdroj) → texty/<jazyk>.json (klíč → překlad) → jazykový balíček.
  jazyk.py zadani <jazyk> <složka>   části po 60 textech, jen co v texty/<jazyk>.json chybí nebo nesedí
  jazyk.py prevzit <jazyk> <složka>  přidá přeložené části (cast-NN.<jazyk>.json), vadné texty vynechá a vypíše
  jazyk.py kontrola [<jazyk>]        1 = něco chybí nebo nesedí
  jazyk.py balicek <jazyk> <soubor>  {"kod","mnozne","nazev","verze","texty":{český text: překlad}}; jen celý a bez chyb
  jazyk.py pribalit                  balíčky všech hotových jazyků do app/assets/jazyk (po každé změně textů a verze)
  jazyk.py doplnek <jazyk> <složka>  podklad pro nastroje/doplnek.sh: doplnek.json + jazyk.json"""
import collections, glob, json, os, re, sys

os.chdir(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
PART = 60
# Pravidlo množného čísla (Lang.form) a počet tvarů; ostatní jazyky mají dva.
RULES = {"sk": "cs", "cs": "cs", "pl": "pl", "ru": "ru", "uk": "ru", "be": "ru", "sr": "ru", "hr": "ru", "bs": "ru", "lt": "lt", "lv": "lv",
         "ro": "ro", "sl": "sl", "ar": "ar", "fr": "fr", "pt-br": "fr", "hy": "fr", "fa": "fr", "hi": "fr", "bn": "fr",
         **{k: "ja" for k in "ja ko zh zh-hant th vi id ms lo my km".split()}}
FORMS = {"cs": 3, "pl": 3, "ru": 3, "lt": 3, "ro": 3, "sl": 4, "ar": 6, "ja": 1}
TITLES = dict(re.findall(r'\{"([a-z-]+)", "([^"]+)"\}', open("app/java/com/otutom/notes/plugin/LangStore.java", encoding="utf-8").read()), en="English")
VERSION = re.search(r'versionName="([\d.]+)"', open("app/AndroidManifest.xml", encoding="utf-8").read())[1]
NAMES = ["Notes OtuTom", "Tailscale", "Bluetooth", "Android", "Windows", "GitHub", "SHA-256", ".notesplugin", "QR", "PIN", "Wi-Fi", "Samsung"]
SRC = json.load(open("texty/aplikace.json", encoding="utf-8"))


def forms(lang):
    return FORMS.get(RULES.get(lang, ""), 2)


def problem(key, t, lang):
    cs = SRC[key]["cs"]
    if not isinstance(t, str) or not t.strip():
        return "chybí"
    if key.startswith("n_"):
        n = len(t.split("|"))
        return None if n == forms(lang) and all(x.strip() for x in t.split("|")) else "tvarů %d místo %d" % (n, forms(lang))
    slots = lambda s: collections.Counter(re.findall(r"\{\d\}", s))
    if set(slots(cs)) != set(slots(t)):
        return "nesedí značky {0}"
    if (cs.count("{{"), cs.count("}}")) != (t.count("{{"), t.count("}}")):
        return "nesedí dvojité závorky"
    if cs.count("\n") != t.count("\n"):
        return "nesedí odřádkování"
    if (cs[0].isspace(), cs[-1].isspace()) != (t[0].isspace(), t[-1].isspace()):
        return "nesedí mezera na kraji"
    for x in NAMES:
        if x in cs and x not in t:
            return "chybí název " + x
    if len(t) > 2.6 * len(cs) + 20:
        return "podezřele dlouhé"
    if len(cs) > 25 and t == cs and (lang != "sk" or re.search("[ěřů]", t)):  # slovensky může být správně totéž
        return "nepřeložené"
    if lang != "sk" and re.search("[ěřů]", t):
        return "zbyla čeština"
    return None


def load(lang):
    p = "texty/%s.json" % lang
    return json.load(open(p, encoding="utf-8")) if os.path.exists(p) else {}


def check(lang):
    t = load(lang)
    bad = [(k, problem(k, t.get(k), lang)) for k in SRC]
    return [(k, p) for k, p in bad if p] + [(k, "navíc") for k in t if k not in SRC]


def write(path, data):
    open(path, "w", encoding="utf-8").write(json.dumps(data, ensure_ascii=False, indent=1) + "\n")


cmd, args = (sys.argv[1] if len(sys.argv) > 1 else ""), sys.argv[2:]
if cmd == "zadani" and len(args) == 2:
    lang, d = args
    os.makedirs(d, exist_ok=True)
    if glob.glob(d + "/cast-*.json"):
        sys.exit("ve složce už části jsou, dej prázdnou")
    keys = [k for k, p in check(lang) if p != "navíc"]
    keys.sort(key=lambda k: SRC[k]["kde"][-1])  # texty z jedné obrazovky pohromadě
    for i in range(0, len(keys), PART):
        write("%s/cast-%02d.json" % (d, i // PART + 1), {k: SRC[k]["cs"] for k in keys[i:i + PART]})
    print("textů %d, částí %d, tvarů množného čísla %d" % (len(keys), -(-len(keys) // PART), forms(lang)))
elif cmd == "prevzit" and len(args) == 2:
    lang, d = args
    t, bad = load(lang), 0
    for f in sorted(glob.glob("%s/cast-*.%s.json" % (d, lang))):
        for k, v in json.load(open(f, encoding="utf-8")).items():
            p = problem(k, v, lang) if k in SRC else "neznámý klíč"
            if p:
                bad += 1
                print(os.path.basename(f), k, p, "|", SRC.get(k, {}).get("cs", ""), "→", v)
            else:
                t[k] = v
    write("texty/%s.json" % lang, {k: t[k] for k in SRC if k in t})
    print("hotovo %d z %d, vadných %d" % (len([k for k in SRC if k in t]), len(SRC), bad))
elif cmd == "kontrola":
    langs = args or sorted(os.path.basename(f)[:-5] for f in glob.glob("texty/*.json") if not f.endswith("aplikace.json"))
    bad = 0
    for lang in langs:
        c = check(lang)
        bad += len(c)
        print(lang, "OK" if not c else "%d chyb" % len(c))
        for k, p in c[:20]:
            print("  ", k, p)
    sys.exit(1 if bad else 0)
elif cmd == "pribalit":
    ready = re.search(r"READY = Arrays.asList\((.*?)\)", open("app/java/com/otutom/notes/plugin/LangStore.java", encoding="utf-8").read())[1]
    for lang in ["en"] + re.findall(r'"([a-z-]+)"', ready):
        if os.system("%s nastroje/jazyk.py balicek %s app/assets/jazyk/%s.json" % (sys.executable, lang, lang)):
            sys.exit(1)
elif cmd in ("balicek", "doplnek") and len(args) == 2:
    lang, out = args
    c = check(lang)
    if c:
        sys.exit("%s: %d chyb, první %s" % (lang, len(c), c[0]))
    t = load(lang)
    if cmd == "doplnek":
        os.makedirs(out)
        write(out + "/doplnek.json", {"id": "otutom.jazyk." + lang, "nazev": TITLES[lang], "verze": VERSION, "autor": "OtuTom", "popis": "Notes OtuTom",
                                      "minAplikace": "0.9.49", "platformy": ["android", "windows"], "jazyk": lang, "vstup": "jazyk.json"})
        out += "/jazyk.json"
    write(out, {"kod": lang, "mnozne": RULES.get(lang, lang), "nazev": TITLES[lang], "verze": VERSION, "texty": {v["cs"]: t[k] for k, v in SRC.items()}})
    print(out, os.path.getsize(out), "B")
else:
    sys.exit(__doc__)
