#!/usr/bin/env python3
"""Společné případy serveru publikací (JwServerTest.java, JwServerTests.cs) spočítané nezávisle na obou: python3 tests/jwserver-pripady.py > windows/vectors/jwserver.json"""
import hashlib, json, sys
M = 2**64 - 1
def vi(l):
    b = b''
    for x in l:
        while x > 127: b += bytes([x & 127]); x >>= 7
        b += bytes([x | 128])
    return b.hex()
def mix(z):
    z = ((z ^ (z >> 30)) * 0xbf58476d1ce4e5b9) & M; z = ((z ^ (z >> 27)) * 0x94d049bb133111eb) & M
    return z ^ (z >> 31)
def fnv(s):
    h = 0xcbf29ce484222325
    for c in s.encode(): h = ((h ^ c) * 0x100000001b3) & M
    return h
def rejstrik(texty):   # {číslo článku: text} -> řádky jako v SearchIndexDocument
    w = {}
    for u in sorted(texty):
        for p, s in enumerate(texty[u].split()): w.setdefault(s, {}).setdefault(u, []).append(p)
    out = []
    for s, d in w.items():
        us = sorted(d); out.append([s, vi([u - (us[i - 1] if i else 0) for i, u in enumerate(us)]), vi([len(d[u]) for u in us]), vi([p for u in us for p in d[u]])])
    return out
def otisky(texty): return {str(u): 'r%016x%x' % (sum(mix((fnv(s) + p * 0x9e3779b97f4a7c15) & M) for p, s in enumerate(t.split())) & M, len(t.split())) for u, t in texty.items()}
def b36(n):
    s = ''
    while True:
        s = '0123456789abcdefghijklmnopqrstuvwxyz'[n % 36] + s; n //= 36
        if not n: return s
P = []
def pripad(op, vstup, ven):
    if op == 'nastaveni': vstup = [None if x is None else json.dumps(x) for x in vstup]   # jako text
    P.append({'op': op, 'vstup': vstup, 'vystup': ven})
T = {0: 'Na začátku bylo slovo a slovo bylo u Boha', 3: 'slovo ' * 200 + 'žluťoučký kůň 𝄞', 4: 'a b', 900: 'konec'}
pripad('otisk', rejstrik(T), otisky(T)); pripad('otisk', rejstrik(T)[::-1], otisky(T))      # na pořadí řádků nezáleží
T2 = dict(T); T2[4] = 'b a'; pripad('otisk', rejstrik(T2), otisky(T2)); assert otisky(T)['4'] != otisky(T2)['4']
for spatne in (['a', '81', '82', '81'], ['a', '81', '81', '8182'], ['a', '01', '81', '81'], ['a', '8181', '81', '81'], ['a', '81', '81', '010101010181']): pripad('otisk', [spatne], None)
for h in ('', '00ff10'): pripad('obsah', h, 'o' + hashlib.sha256(bytes.fromhex(h)).hexdigest()[:16])
st = [[1, 'A', 'x', '', 0], [2, 'B', 'y', '2026-12-01', 1], [3, 'C', 'z', '', 0]]
pripad('sloucit', {'stare': st, 'nove': [[1, 'A2', 'x'], [2, 'B', 'y'], [3, 'C', 'z']], 'sledovat': True}, [False, [['', 0], ['2026-12-01', 1], ['', 0]]])
pripad('sloucit', {'stare': st, 'nove': [[1, 'A', 'x1'], [2, 'B', 'y1'], [3, 'C', 'z'], [4, 'D', 'q']], 'sledovat': True}, [True, [['2027-01-02', 0], ['2027-01-02', 0], ['', 0], ['2027-01-02', 1]]])
pripad('sloucit', {'stare': st, 'nove': [[1, 'A', 'x'], [2, 'B', 'y']], 'sledovat': True}, [True, [['', 0], ['2026-12-01', 1]]])
pripad('sloucit', {'stare': st, 'nove': [[1, 'A', 'jiny'], [2, 'B', 'jiny'], [4, 'D', 'q']], 'sledovat': False}, [False, [['', 0], ['2026-12-01', 1], ['', 0]]])
pripad('sloucit', {'stare': [], 'nove': [[1, 'A', 'x']], 'sledovat': False}, [False, [['', 0]]])
# číslo, název, název v obsahu, nadpis, třída -> [název, nadpis]
for v, o in [([5, 'T', ' <b>K&amp;L</b>\n m ', 'N&#225;d', '40'], ['K&L m', 'Nád']), ([5, 'T', '', None, None], ['T', '']), ([5, 'T', 'x', '', '39'], None),
             ([5, 'T', 'x', '', '18'], None), ([5, 'T', 'x', '', '68'], None), ([5, '', ' ', '', '40'], None), ([0, 'T', 'x', '', '40'], None)]: pripad('clanek', v, o)
pripad('zaznamy', {'soubor': 'w-2026', 'pub': {'w_20260200': [[1, 'A "1"', 'x', '', 0], [2, 'B', 'y', '2027-01-01', 1]], 'w_20260100': [[7, 'C', 'x', '', 0], [8, 'D', 'x', '', 0]], 'w_20260300': [[9, 'sám', 'x', '', 0]]}},
       {'c.w-2026': {'d': {'w_20260100': [{'i': 7, 'n': 'C'}, {'i': 8, 'n': 'D'}], 'w_20260200': [{'i': 1, 'n': 'A "1"'}, {'i': 2, 'n': 'B', 'z': '2027-01-01', 'j': 1}]}}})
pripad('zaznamy', {'soubor': 'lff', 'pub': {'lff': [[9, 'sám', 'x', '', 0]]}}, {})
kde = {'5': 'b', '6': 'b', '40': '=a', '41': 'b', '1102027001': 'w-2027'}
jm, kusy, pred, minule = sorted(set(kde.values())), [], 0, None
for i, s in sorted((int(a), b) for a, b in kde.items()):
    if s != minule: kusy.append(b36(i - pred) + '.' + b36(jm.index(s))); pred, minule = i, s
pripad('rozsahy', kde, {'s': ' '.join(jm), 't': ' '.join(kusy)}); pripad('rozsahy', {}, {'s': '', 't': ''})
# zkratka, číslo, druh, název, název čísla, obálka, řada, rok, počet článků, změna
R = [['w', 20260200, 14, 'Strážná věž', 'Strážná věž, únor 2026', 'Strážná věž,  únor 2026', 'Strážná věž', 0, 9, '2027-01-02'], ['w', 19970108, 14, 'Strážná věž', '', 'Proč?', 'Strážná věž', 1997, 0, ''],
     ['lff', 0, 2, 'Žijte <i>navždy</i>', 'x', 'y', 'z', 2021, 1, ''], ['nwt', 0, 1, 'Bible', '', '', '', 2019, 0, ''], ['xx', 0, 99, 'Jiné', '', '', '', -1, 3, '']]
pripad('katalog', R, {'k.1': {'p': [{'s': 'nwt', 't': 1, 'r': 2019, 'n': 'Bible'}]}, 'k.2': {'p': [{'s': 'lff', 't': 2, 'r': 2021, 'n': 'Žijte navždy'}]},
    'k.14.1990': {'p': [{'s': 'w', 't': 14, 'r': 1997, 'n': 'Strážná věž', 'c': 19970108, 'o': 'Proč?'}]},
    'k.14.2020': {'p': [{'s': 'w', 't': 14, 'r': 2026, 'n': 'Strážná věž, únor 2026', 'c': 20260200, 'a': 9, 'z': '2027-01-02'}]}, 'k.99': {'p': [{'s': 'xx', 't': 99, 'r': 0, 'n': 'Jiné', 'a': 3}]},
    'katalog': {'dily': ['k.1', 'k.2', 'k.14.1990', 'k.14.2020', 'k.99'], 'kategorie': [[1, 'Bible'], [2, 'Knihy'], [4, 'Brožury'], [10, 'Letáky a pozvánky'], [22, 'Série článků'], [14, 'Strážná věž'], [13, 'Probuďte se!'],
        [30, 'Pracovní sešity'], [7, 'Služba Království'], [31, 'Programy'], [6, 'Studijní nástroje'], [17, 'Manuály a pokyny'], [99, 'Ostatní (99)']], 'rady': {'w': [14, 'Strážná věž']}, 'pocet': 5}})
for r in (['a/b', 0, 2, 'X', '', '', '', 1], ['', 0, 2, 'X', '', '', '', 1], ['a', 0, 2, ' ', '', '', '', 1]): pripad('katalog-radek', r, None)
O = [['lff', 0, 2, 'L', '', '', '', 2021], ['w', 20250100, 14, 'W', '', '', '', 0], ['w', 20261200, 14, 'W', '', '', '', 0], ['w', 20260100, 14, 'W', '', '', '', 0], ['g', 20260100, 13, 'G', '', '', '', 0], ['nwt', 0, 1, 'B', '', '', '', 2030]]
pripad('poradi', {'pub': O, 'rozectene': []}, ['g_20260100', 'w_20261200', 'w_20260100', 'w_20250100', 'lff'])
pripad('poradi', {'pub': O, 'rozectene': ['w_20250100', 'nwt']}, ['w_20250100', 'g_20260100', 'w_20261200', 'w_20260100', 'lff'])
Z = 'https://app.jw-cdn.org/catalogs/publications/v4/'
for v, o in (('{"version":1,"current":"0c0ba9d3-5c2e-4a6b-9f3e-1a2b3c4d5e6f"}', Z + '0c0ba9d3-5c2e-4a6b-9f3e-1a2b3c4d5e6f/catalog.db.gz'), ('{"current":"../../x/abcdefgh"}', None), ('{}', None), ('[]', None), ('<html>', None)): pripad('adresa-katalogu', v, o)
L = 'https://b.jw-cdn.org/apis/pub-media/GETPUBMEDIALINKS?pub=%s&langwritten=B&fileformat=JWPUB&output=json'
pripad('adresa-odkazu', ['w', 20260200], L % 'w' + '&issue=20260200'); pripad('adresa-odkazu', ['lff', 0], L % 'lff')
f = lambda u, j='B': json.dumps({'files': {j: {'JWPUB': [{'file': {'url': u, 'checksum': 'x'}}]}}})
dobra = 'https://cfp2.jw-cdn.org/a/67f0d5/1/o/w_B_202602.jwpub'
for v, o in ((f(dobra), dobra), (f('http://cfp2.jw-cdn.org/a'), None), (f('https://jw-cdn.org.zly.cz/a'), None), (f('https://zly.cz/jw.org/a'), None), (f(dobra, 'E'), None), ('{"files":[]}', None), ('', None)): pripad('adresa-souboru', v, o)
s = lambda i, od: json.dumps({'id': i, 'od': od})
for a, b, o in ((s('a', 5), s('b', 6), True), (s('b', 6), s('a', 5), False), (s('a', 5), s('a', 9), False), (s('a', 5), s('b', 5), True), (s('b', 5), s('a', 5), False), (s('a', 5), None, False), (s('a', 5), '{"x":1}', False)): pripad('nahrazen', [a, b], o)
for c, t, o in (('03:00', '2027-01-01T02:59', '2027-01-01T03:00'), ('03:00', '2027-01-01T03:00', '2027-01-02T03:00'), ('23:30', '2027-12-31T23:45', '2028-01-01T23:30')): pripad('pristi', [c, t], o)
D = {'cas': '03:00', 'wifi': True, 'nabijecka': True, 'kolekce': 'seznamy', 'stavy': '', 'id': 'n', 'od': 77}
pripad('nastaveni', [{'kolekce': 'seznamy'}, None], D)
pripad('nastaveni', [{'kolekce': 'seznamy', 'cas': '4:05', 'wifi': False, 'nabijecka': False, 'stavy': 'stav', 'id': 'podvrh', 'od': 1}, None], dict(D, cas='04:05', wifi=False, nabijecka=False, stavy='stav'))
pripad('nastaveni', [{'kolekce': 'seznamy'}, dict(D, id='stary', od=5)], dict(D, id='stary', od=5)); pripad('nastaveni', [{'kolekce': 'seznamy'}, dict(D, id='stary', od=5, kolekce='stav')], D)
for v in ({}, {'kolekce': 'cizi'}, {'kolekce': 'seznamy', 'cas': '25:00'}, {'kolekce': 'seznamy', 'cas': 3}, {'kolekce': 'seznamy', 'stavy': 'cizi'}, []): pripad('nastaveni', [v, None], None)
for a, b, o in ((1499, 0, False), (1500, 0, True), (2267, 2280, True), (2267, 2288, False)): pripad('uplny', [a, b], o)
for v, o in (('{"stav":"rozecteno"}', True), ('{"stav":"docteno"}', False), ('x', False)): pripad('rozectena', v, o)
json.dump(P, sys.stdout, ensure_ascii=False, indent=0); print()
