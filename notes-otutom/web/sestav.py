#!/usr/bin/env python3
"""Web notes.otutom.com: texty/<jazyk>.json + navod/<jazyk>.md + statika → out/. Spuštění: web/sestav.py <složka s balíčky .notesplugin>
Jazyk se sestaví, jen když má úplné texty; zkontrolovat všechny: web/sestav.py --kontrola"""
import hashlib, html, json, os, pathlib, re, shutil, sys, zipfile
W = pathlib.Path(__file__).resolve().parent
URL = 'https://notes.otutom.com/'
JAZYKY = ['cs', 'en', 'sk', 'de', 'pl', 'fr', 'es', 'it', 'pt', 'nl', 'ro', 'sv', 'da', 'no', 'fi']
STRANKY = {'uvod': '', 'doplnky': 'plugins.html', 'vysilani': 'broadcast.html', 'github': 'github.html', 'kontakt': 'contact.html', 'soukromi': 'privacy.html'}
STRANKY_CS = {'uvod': '', 'doplnky': 'doplnky.html', 'vysilani': 'vysilani.html', 'github': 'github.html', 'kontakt': 'kontakt.html', 'soukromi': 'soukromi.html'}
REPO = 'https://github.com/tkotala/otutom_com'
TURNSTILE = os.environ.get('TURNSTILE', '0x4AAAAAAFA4QCrO4rJiGOlE')  # společný widget hostingu; zkouška místně: zkušební klíč Cloudflare
CS = json.loads((W / 'texty/cs.json').read_text())
ZNAK = re.compile(r'\{[a-z]+\}|\[|\]|\.notesplugin|https?://\S+|\b\d[\d.]*\b')

# Prohlížeč si soubory pamatuje 3 dny; otisk v adrese načte změněný hned.
OTISK = {f: f + '?' + hashlib.sha256((W / 'statika' / f).read_bytes()).hexdigest()[:8] for f in ('styl.css', 'app.js', 'kopie.js')}
OTISK['formular.js'] = 'formular/formular.js?' + hashlib.sha256((W / 'formular/formular.js').read_bytes()).hexdigest()[:8]

def chyby(j):
    """Co v překladu chybí nebo nesedí; prázdné = v pořádku."""
    p = W / f'texty/{j}.json'
    if not p.exists(): return ['chybí soubor']
    T, v = json.loads(p.read_text()), []
    for k, t in CS.items():
        if not isinstance(T.get(k), str) or not T[k].strip(): v.append(f'{k}: chybí'); continue
        if sorted(x.rstrip('.') for x in ZNAK.findall(t)) != sorted(x.rstrip('.') for x in ZNAK.findall(T[k])): v.append(f'{k}: nesedí čísla, závorky nebo zástupné znaky')
        if len(T[k]) > 2.2 * len(t) + 15 or len(T[k]) < 0.4 * len(t) - 5: v.append(f'{k}: podezřelá délka')
        if k != 'jmeno_jazyka' and len(t) > 40 and T[k] == t: v.append(f'{k}: nepřeložené')
    return v + [f'{k}: navíc' for k in T if k not in CS]

def adresa(j, s): return (STRANKY_CS if j == 'cs' else {k: f'{j}/{v}' for k, v in STRANKY.items()})[s]

def main(balicky):
    hotove = [j for j in JAZYKY if j == 'cs' or not chyby(j)]
    for j in JAZYKY:
        if j not in hotove: print('vynechávám', j, chyby(j)[:3])
    TX = {j: json.loads((W / f'texty/{j}.json').read_text()) for j in hotove}
    out = W / 'out'
    shutil.rmtree(out, ignore_errors=True)
    shutil.copytree(W / 'statika', out)
    shutil.copytree(W / 'obrazky', out / 'obrazky')
    # Tajné nastavení formuláře je jen na hostingu, do výstupu nesmí.
    shutil.copytree(W / 'formular', out / 'formular', ignore=shutil.ignore_patterns('nastaveni*.php', 'limit.json', '.gitignore', '*.md'))
    st = out / 'stazeni/doplnky'; st.mkdir(parents=True)
    (st / '.htaccess').write_text('AddType application/octet-stream .notesplugin\nOptions -Indexes\n')
    # Jazykové balíčky aplikace (<balíčky>/jazyky/<kód>.notesplugin); adresu má aplikace pevně v LangStore.
    (out / 'jazyky').mkdir(); shutil.copyfile(st / '.htaccess', out / 'jazyky/.htaccess')
    for f in sorted(pathlib.Path(balicky).glob('jazyky/*.notesplugin')):
        with zipfile.ZipFile(f) as z: assert 'podpis' in z.namelist() and json.loads(z.read('doplnek.json'))['jazyk'] == f.stem, f
        shutil.copyfile(f, out / 'jazyky' / f.name)
    B = {}
    for pid, jm in (('otutom.rss', 'rss'), ('otutom.mesic', 'mesicni-plan')):
        for f in pathlib.Path(balicky).glob('*.notesplugin'):
            with zipfile.ZipFile(f) as z:
                m = json.loads(z.read('doplnek.json'))
                if m['id'] != pid: continue
                assert 'podpis' in z.namelist(), f'{f} není podepsaný'
            assert pid not in B, f'víc verzí {pid}'
            n = f'{jm}-{m["verze"]}.notesplugin'; shutil.copyfile(f, st / n)
            B[pid] = {'soubor': 'stazeni/doplnky/' + n, 'verze': m['verze'], 'min': m['minAplikace'], 'sha': hashlib.sha256(f.read_bytes()).hexdigest()}
        assert pid in B, f'chybí {pid}'
    P = W / 'priklad/meridla'
    with zipfile.ZipFile(st / 'priklad-meridla-1.0.0.notesplugin', 'w', zipfile.ZIP_DEFLATED) as z:
        for f in sorted(P.iterdir()): z.writestr(zipfile.ZipInfo(f.name, (2026, 1, 1, 0, 0, 0)), f.read_bytes())
    priklad = '\n\n'.join(f'`{f}`\n\n```{x}\n{(P / f).read_text().strip()}\n```' for f, x in (('doplnek.json', 'json'), ('meridla.js', 'js')))
    navody = {}
    for j in hotove:
        n = W / f'navod/{j}.md'
        if n.exists():
            navody[j] = 'navod-doplnky.txt' if j == 'cs' else f'{j}/plugin-guide.txt'
            (out / navody[j]).parent.mkdir(exist_ok=True)
            # BOM: server posílá .txt bez znakové sady a prohlížeč by hádal špatně.
            (out / navody[j]).write_text('\ufeff' + n.read_text().replace('{priklad}', priklad))
    for j in hotove: stranky(out, j, TX, hotove, B, navody)
    urls = [(s, j) for s in STRANKY for j in hotove]
    alt = lambda s: ''.join(f'<xhtml:link rel="alternate" hreflang="{h}" href="{URL}{adresa(j, s)}"/>' for h, j in hrefl(hotove))
    (out / 'sitemap.xml').write_text('<?xml version="1.0" encoding="UTF-8"?>\n<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9" xmlns:xhtml="http://www.w3.org/1999/xhtml">\n'
        + ''.join(f'<url><loc>{URL}{adresa(j, s)}</loc>{alt(s)}</url>\n' for s, j in urls) + '</urlset>\n')
    print('jazyky:', ' '.join(hotove), '| souborů:', sum(f.is_file() for f in out.rglob('*')))

def rozmer(b):
    """Šířka a výška webp (ztrátový i bezeztrátový), ať stránka při načítání neskáče."""
    if b[12:16] == b'VP8 ': return int.from_bytes(b[26:28], 'little') & 0x3fff, int.from_bytes(b[28:30], 'little') & 0x3fff
    if b[12:16] == b'VP8X': return int.from_bytes(b[24:27], 'little') + 1, int.from_bytes(b[27:30], 'little') + 1
    n = int.from_bytes(b[21:25], 'little'); return (n & 0x3fff) + 1, (n >> 14 & 0x3fff) + 1

def hrefl(hotove): return [(j, j) for j in hotove] + [('x-default', 'en' if 'en' in hotove else 'cs')]

def stranky(out, j, TX, hotove, B, navody):
    T = {k: html.escape(v, quote=True) for k, v in TX[j].items()}
    z = '' if j == 'cs' else '../'
    def seznam(p, n, tag='ul'): return f'<{tag}>' + ''.join(f'<li>{T[f"{p}_{i}"]}</li>' for i in range(1, n + 1)) + f'</{tag}>'
    def sekce(nadpis, obsah, id=''): return f'<section{id and f" id={chr(34)}{id}{chr(34)}"}><h2>{T[nadpis]}</h2>{obsah}</section>'
    def obrazek(n, alt):
        # Snímky obrazovek: obrazky/<jazyk>/<název>.webp (web/obrazky.sh); jazyk bez vlastních ukáže anglické.
        f = next(f for f in (W / f'obrazky/{x}/{n}.webp' for x in (j, 'en')) if f.exists()); b = f.read_bytes(); w, h = rozmer(b)
        a = f'{z}obrazky/{f.parent.name}/{f.name}?{hashlib.sha256(b).hexdigest()[:8]}'
        return f'<a class="{n.split("-")[0]}" href="{a}"><img src="{a}" width="{w}" height="{h}" loading="lazy" alt="{alt}"></a>'
    ukazka = lambda k: sekce(f'ukaz_{k}_nadpis', f'<p>{T["ukaz_" + k]}</p><div class="ukazka">{obrazek("okno-" + k, T["alt_" + k])}{obrazek("telefon-" + k, "")}</div>')
    odkaz = lambda s: z + adresa(j, s) if adresa(j, s) else './'
    def stranka(s, titulek, meta, nadpis, podtitul, obsah, js=''):
        vyber = ''.join(f'<a lang="{x}" hreflang="{x}" href="{z}{adresa(x, s) or "./"}" onclick="sessionStorage.jazyk=1"{" aria-current=true" if x == j else ""}>{html.escape(TX[x]["jmeno_jazyka"])}</a>' for x in hotove)
        nav = ''.join(f'<a href="{odkaz(k)}"{" aria-current=page" if k == s else ""}>{T["nav_" + k]}</a>' for k in ('uvod', 'doplnky', 'vysilani', 'github', 'kontakt'))
        ostatni = [x for x in hotove if x != 'cs']
        presmeruj = '' if j != 'cs' or s != 'uvod' or not ostatni else (
            '<script>(function(){var j=(navigator.language||"").slice(0,2).toLowerCase(),l=' + json.dumps(ostatni) + ';if(j==="nb"||j==="nn")j="no";'
            + ('if(j==="sk"&&l.indexOf(j)<0)return;')
            + 'if(j!=="cs"&&!sessionStorage.jazyk&&!document.referrer.includes(location.host))location.replace((l.indexOf(j)<0?"en":j)+"/")})()</script>')
        t = f'''<!DOCTYPE html>
<html lang="{j}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>{titulek}</title><meta name="description" content="{meta}">{presmeruj}
<link rel="canonical" href="{URL}{adresa(j, s)}">{"".join(f'<link rel="alternate" hreflang="{h}" href="{URL}{adresa(x, s)}">' for h, x in hrefl(hotove))}
<meta property="og:title" content="{titulek}"><meta property="og:description" content="{meta}"><meta property="og:image" content="{URL}ikona.png">
<link rel="icon" href="{z}ikona.svg"><link rel="stylesheet" href="{z}{OTISK["styl.css"]}"></head>
<body><header><details class="jazyky"><summary>{html.escape(TX[j]["jmeno_jazyka"])}</summary><nav aria-label="{T["jazyk"]}">{vyber}</nav></details>
<img src="{z}ikona.svg" alt=""><h1>{nadpis}</h1><p>{podtitul}</p><nav class="hlavni">{nav}</nav></header>
<main>{obsah}</main>
<footer>Notes OtuTom · {T["licence"]} · <a href="{REPO}">GitHub</a> · <a href="{odkaz("uvod")}#code-signing">Code signing policy</a> · <a href="{odkaz("soukromi")}">{T["nav_soukromi"]}</a></footer>{js}</body></html>
'''
        (out / (adresa(j, s) if adresa(j, s).endswith('.html') else adresa(j, s) + 'index.html')).write_text(t)
    (out / z.replace('../', j)).mkdir(exist_ok=True)
    sh = lambda t: t.replace('GitHubu', f'<a href="{REPO}">GitHubu</a>', 1) if 'GitHubu' in t else re.sub(r'GitHub', f'<a href="{REPO}">GitHub</a>', t, count=1)
    signpath = 'Free code signing provided by <a href="https://about.signpath.io">SignPath.io</a>, certificate by <a href="https://signpath.org">SignPath Foundation</a>. Committers, reviewers and approvers: <a href="https://github.com/tkotala">tkotala</a>.'
    vlastni = 'This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.'
    karta = lambda p, jm, pro, dl: f'<div class="karta"><h2>{jm}</h2><p class="meta">{T[pro]}<br><span id="ver-{p}"></span></p><a class="tlacitko" id="dl-{p}" href="{z}stazeni/">{T[dl]}</a><div class="hash" id="sha-{p}"></div></div>'
    lite = (f'<div class="karta"><h2>Notes OtuTom Lite</h2><p>{T["lite_popis"]}</p><p class="meta">{T["windows_pro"]}' + f'<br>{T["jazyk"]}: Čeština, English'
            + f'<br><span id="ver-lite"></span></p><a class="tlacitko" id="dl-lite" href="{z}stazeni/">{T["stahnout_exe"]}</a><div class="hash" id="sha-lite"></div></div>')
    balicky_jazyku = ''.join(f', <a download lang="{x}" href="{z}jazyky/{x}.notesplugin">{html.escape(TX[x]["jmeno_jazyka"])}</a>' for x in hotove if (out / f'jazyky/{x}.notesplugin').exists())
    verze_js = f'<script>window.ZAKLAD="{z}";</script><script src="{z}{OTISK["app.js"]}"></script>'
    stranka('uvod', T['uvod_titulek'], T['uvod_meta'], 'Notes OtuTom', T['uvod_podtitul'],
        '<div class="karty">' + karta('android', 'Android', 'android_pro', 'stahnout_apk') + karta('windows', 'Windows', 'windows_pro', 'stahnout_exe') + lite + '</div>'
        + f'<section class="tahak"><h2>{T["tahak_nadpis"]}</h2><p>{T["tahak_1"]}</p><p>{T["tahak_2"]}</p><p><a class="tlacitko" href="{odkaz("doplnky")}">{T["tahak_odkaz"]}</a></p></section>'
        + ukazka('ukoly') + ukazka('zpravy') + ukazka('poznamky') + f'<p class="meta popisek">{T["ukaz_klepnutim"]}</p>'
        + sekce('hodi_nadpis', seznam('hodi', 4)) + sekce('umi_nadpis', seznam('umi', 5))
        + sekce('vys_kratce_nadpis', f'<p>{T["vys_kratce"]}</p><p><a href="{odkaz("vysilani")}">{T["vys_kratce_odkaz"]}</a></p>')
        + sekce('inst_nadpis', f'<ol><li><b>Android:</b> {T["inst_android"]}</li><li><b>Windows:</b> {T["inst_windows"]}</li><li>{T["inst_sparovat"]}</li></ol>' + f'<p class="meta">{T["jazyk"]}: Čeština, English{balicky_jazyku}</p>')
        + sekce('kod_nadpis', f'<p>{sh(T["kod_text"])}</p><p>{signpath} {T["kod_schvaleni"]}</p><p><b><a href="{odkaz("soukromi")}">{T["nav_soukromi"]}</a>:</b> {vlastni} {T["kod_soukromi"]}</p>', 'code-signing'),
        verze_js)
    def balik(pid, jm, p):
        b = B[pid]
        return (f'<div class="karta"><h2>{jm}</h2><p>{T[p + "_popis"]}</p>{seznam(p, 3)}{obrazek("okno-plan", T["alt_plan"]) if p == "plan" and j == "cs" else ""}<p class="meta">{T["verze"]} {b["verze"]}, {T["od_verze"].replace("{verze}", b["min"])}'
                + ('' if j == 'cs' else f'<br>{T["jen_cesky"]}') + f'</p><a class="tlacitko" download href="{z}{b["soubor"]}">{T["stahnout_doplnek"]}</a><div class="hash">SHA-256: {b["sha"]}</div></div>')
    navod = navody.get(j) or navody.get('en') or navody['cs']
    stranka('doplnky', T['dop_titulek'], T['dop_meta'], T['dop_nadpis'], T['dop_podtitul'],
        f'<section><h2>{T["dop_co_nadpis"]}</h2>' + ''.join(f'<p>{T[f"dop_co_{i}"]}</p>' for i in (1, 2, 3)) + '</section>'
        + f'<h2 class="mezi">{T["dop_hotove_nadpis"]}</h2><div class="karty">' + balik('otutom.rss', 'RSS', 'rss') + balik('otutom.mesic', T['plan_nazev'], 'plan') + '</div>'
        + sekce('dop_inst_nadpis', seznam('dop_inst', 3, 'ol'))
        + f'<section class="tahak" id="ai"><h2>{T["mira_nadpis"]}</h2><p>{T["mira_1"]}</p>{seznam("mira_krok", 4, "ol")}<h3>{T["mira_zadani_nadpis"]}</h3><pre id="zadani">{T["mira_zadani"].replace("{adresa}", URL + navod)}</pre>'
        + f'<p class="tlacitka"><button class="tlacitko" id="kopie" data-hotovo="{T["zkopirovano"]}">{T["kopirovat"]}</button> <a class="tlacitko druhe" download href="{z}{navod}">{T["mira_navod"]}</a> <a class="tlacitko druhe" download href="{z}stazeni/doplnky/priklad-meridla-1.0.0.notesplugin">{T["mira_priklad"]}</a></p></section>'
        + sekce('napady_nadpis', seznam('napady', 5)) + sekce('bezp_nadpis', seznam('bezp', 4)), f'<script src="{z}{OTISK["kopie.js"]}"></script>')
    stranka('vysilani', T['vys_titulek'], T['vys_meta'], T['vys_nadpis'], T['vys_podtitul'],
        sekce('vys_jak_nadpis', seznam('vys_jak', 4, 'ol')) + sekce('vys_kdy_nadpis', seznam('vys_kdy', 4)) + sekce('vys_vic_nadpis', seznam('vys_vic', 5))
        + f'<div class="karty">{lite}</div>', verze_js)
    tl = lambda url, k, druhe='': f'<a class="tlacitko{druhe}" href="{url}">{T[k]}</a>'
    stranka('github', T['gh_titulek'], T['gh_meta'], T['gh_nadpis'], T['gh_podtitul'],
        f'<section><h2>{T["gh_co_nadpis"]}</h2>{seznam("gh_co", 3)}<p class="tlacitka">{tl(REPO + "/issues/new", "gh_nove")} {tl(REPO, "gh_kod", " druhe")}</p></section>'
        + sekce('gh_chyba_nadpis', seznam('gh_chyba', 4, 'ol') + f'<p><a href="{REPO}/issues?q=is%3Aissue">{T["gh_seznam"]}</a></p>')
        + sekce('gh_navrh_nadpis', f'<p>{T["gh_navrh"]}</p>') + sekce('gh_oprava_nadpis', seznam('gh_oprava', 4, 'ol'))
        + f'<section><p>{T["gh_bez_uctu"]}</p><p>{tl(odkaz("kontakt"), "nav_kontakt")}</p></section>')
    volby = ''.join(f'<option value="{h}">{T["kon_" + k]}</option>' for h, k in (('chyba', 'chyba'), ('vylepseni', 'vylepseni'), ('zpetna-vazba', 'zpetna'), ('jine', 'jine')))
    stranka('kontakt', T['kon_titulek'], T['kon_meta'], T['kon_nadpis'], T['kon_podtitul'],
        f'<section><form id="kontakt" class="formular" method="post" action="{z}formular/odesli.php" data-ok="{T["kon_ok"]}" data-vstup="{T["kon_vstup"]}" data-overeni="{T["kon_overeni"]}" data-limit="{T["kon_limit"]}" data-chyba="{T["kon_potiz"]}">'
        f'<input type="hidden" name="jazyk" value="{j}"><label for="predmet">{T["kon_predmet"]}</label><select id="predmet" name="predmet">{volby}</select>'
        f'<label for="zprava">{T["kon_zprava"]}</label><textarea id="zprava" name="zprava" rows="8" minlength="10" maxlength="5000" required aria-describedby="rada"></textarea><p class="meta" id="rada">{T["kon_zprava_rada"]}</p>'
        f'<label for="email">{T["kon_email"]}</label><input id="email" name="email" type="email" maxlength="200" autocomplete="email">'
        f'<div class="cf-turnstile" data-sitekey="{TURNSTILE}" data-action="kontakt" data-language="{"nb" if j == "no" else j}" data-size="flexible" data-theme="light"></div>'
        f'<noscript><p class="spatne">{T["kon_bezjs"]}</p></noscript><button class="tlacitko">{T["kon_odeslat"]}</button><p id="kontakt-stav" role="status" tabindex="-1" hidden></p></form>'
        f'<p class="meta">{T["kon_udaje"]} <a href="{odkaz("soukromi")}">{T["nav_soukromi"]}</a></p></section>',
        f'<script src="{z}{OTISK["formular.js"]}"></script><script src="https://challenges.cloudflare.com/turnstile/v0/api.js" async defer></script>')
    stranka('soukromi', T['souk_titulek'], T['souk_meta'], T['souk_nadpis'], T['souk_podtitul'],
        f'<section><p>{T["souk_uvod"]}</p>{seznam("souk", 7)}<p>{T["souk_web"]} <a href="{REPO}">github.com/tkotala/otutom_com</a>.</p><p>{T["souk_formular"]}</p></section>')

if sys.argv[1:] == ['--kontrola']:
    for j in JAZYKY[1:]: print(j, chyby(j) or 'OK')
elif len(sys.argv) == 2: main(sys.argv[1])
else: raise SystemExit(__doc__)
