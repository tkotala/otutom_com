// Vestavěný přehled Doplňky (prehled.js) v Node: štítky napříč doplňky, verše, návrat ze záznamu. Hostitel je v paměti.
const fs = require('fs'), vm = require('vm'), assert = require('assert');
const vypis = (k, v, dalsi) => Object.assign({ id: k, nazev: k, vypis: v }, dalsi);
const DOPLNKY = [
  { id: 'otutom.bible', nazev: 'Čtení Bible', kolekce: [vypis('poznamky', { text: ['text'], cas: 'cas', misto: true })] },
  { id: 'otutom.jw', nazev: 'JW Library', kolekce: [vypis('poznamky', { text: ['text'], cas: 'cas', nadpis: 'pubNazev' }), { id: 'stav', nazev: 'Stav' }] },
  { id: 'otutom.lide', nazev: 'Vděčnost', kolekce: [vypis('osoby', { text: ['jmeno'] }), vypis('stitky', { text: ['nazev'], jenOdkaz: true }),
    vypis('poznamky', { text: ['text'], cas: 'datum', odkazy: { osoba: 'osoby', stitek: 'stitky' }, stitkyZ: 'stitek' })] },
  { id: 'jan.stary', nazev: 'Bez výpisu', kolekce: [{ id: 'x', nazev: 'x' }], cizi: true },
  { id: 'otutom.vypnuty', nazev: 'Vypnutý', kolekce: [vypis('a', { text: ['t'] })], zapnuto: false }];
const DATA = {
  'otutom.bible/poznamky': { b1: { text: 'Mt 5:3-12\nBlahoslavenství', cas: '2026-12-20T08:00:00.000Z' }, b2: { text: 'Eze 44 celá kapitola', cas: '2026-12-21T08:00:00.000Z' }, b3: { text: 'bez verše', cas: '2026-12-01T08:00:00.000Z' } },
  'otutom.jw/poznamky': { j1: { text: 'Úvod\nMt 5:3 hned na řádku\npokračování\nMt 6:33\nV textu Mt 7:1 se nepočítá\nJan 5 rohlíků\nŽalm 83:18', cas: '2026-12-22T08:00:00.000Z', pubNazev: 'Strážná věž' } },
  'otutom.lide/osoby': { o1: { jmeno: 'Eva' } }, 'otutom.lide/stitky': { s1: { nazev: 'Rodina' } },
  'otutom.lide/poznamky': { p1: { text: '- **1Mo 24:8** díky', datum: '2026-12-24', osoba: 'o1' }, p2: { text: '# Sešli jsme se\n[ ] zavolat', datum: '2026-12-23', stitek: 's1' }, p3: { text: 'Mt 5:43–6:2 přes dvě kapitoly', datum: '2026-12-10', osoba: 'pryc' }, p4: { osoba: 'o1' } } };
const STITKY = { 'otutom.bible/poznamky': { b1: ['Naděje', 'Rodina'] }, 'otutom.jw/poznamky': { j1: ['Naděje'] }, 'otutom.lide/osoby': { o1: ['Rodina'] }, 'otutom.lide/stitky': { s1: ['Rodina'] } };
function spust(mistni, doplnky = DOPLNKY) {
  let revize = 1, cteni = 0;
  const ops = {
    prehled_revize: () => String(revize), prehled_doplnky: () => doplnky.map((p) => ({ id: p.id, nazev: p.nazev, sekce: '', verze: '1.0', autor: 'OtuTom', cizi: !!p.cizi, zapnuto: p.zapnuto !== false, manifest: JSON.stringify({ opravneni: ['data', 'stitky'], kolekce: p.kolekce }) })),
    prehled_zaznamy: (c, id) => { cteni++; assert.notEqual(id, 'otutom.vypnuty'); return Object.entries(DATA[id + '/' + c]).map(([klic, v]) => ({ klic, json: JSON.stringify(v) })); },
    prehled_stitky: (c, id) => STITKY[id + '/' + c] || {},
    mistni_cti: (k) => mistni[k] || null, mistni_uloz: (k, j) => { mistni[k] = j; return null; } };
  const ctx = vm.createContext({ __host: (t) => { const [op, ...a] = JSON.parse(t); assert.ok(ops[op], op); return JSON.stringify({ v: ops[op](...a) }); } });
  vm.runInContext(fs.readFileSync('app/assets/plugin/runtime.js', 'utf8'), ctx);
  vm.runInContext(fs.readFileSync('app/assets/plugin/prehled.js', 'utf8'), ctx);
  const t = { cteni: () => cteni, zmena: () => { revize++; } };
  const prijmi = (r) => { assert.equal(r.chyba, undefined, r.chyba); t.ucinky = r.ucinky; t.zpet = r.zpet; t.s = r.obrazovka; t.vse = [].concat(t.s.nahore || [], t.s.obsah); return t; };
  t.kresli = () => prijmi(JSON.parse(vm.runInContext('__notes.render()', ctx)));
  t.ev = (f, v) => prijmi(JSON.parse(vm.runInContext(`__notes.event(${f ? f.$f : 0},${JSON.stringify(v === undefined ? null : v)})`, ctx)));
  t.klic = (k) => { const x = t.vse.find((o) => o.klic === k); assert.ok(x, k + ' chybí: ' + JSON.stringify(t.vse).slice(0, 500)); return x; };
  t.pol = (k, text) => { const x = t.klic(k).polozky.find((o) => o.text === text); assert.ok(x, text + ': ' + t.klic(k).polozky.map((o) => o.text)); return t.ev(x.onClick); };
  t.karty = () => t.vse.filter((o) => o.typ === 'karta').map((o) => o.klic);
  return t.kresli();
}
const mistni = {}, t = spust(mistni), texty = (k) => t.klic(k).polozky.map((o) => o.text);
// Štítky: poznámka bere štítek od štítku, ke kterému patří; vypnutý doplněk se nečte.
assert.deepEqual(texty('zalozky'), ['Štítky', 'Verše', 'Doplňky']);
const seznam = () => t.klic('seznam').polozky.map((o) => [o.text, o.popis]);
assert.deepEqual(seznam(), [['Naděje', 'Záznamy: 2'], ['Rodina', 'Záznamy: 3']]); assert.deepEqual(t.karty(), []);
t.ev(t.klic('hledat').onChange, 'NADEJ'); assert.deepEqual(seznam(), [['Naděje', 'Záznamy: 2']]);
t.ev(t.klic('hledat').onChange, 'xyz'); t.klic('nic'); t.klic('hledat'); t.ev(t.klic('hledat').onChange, 'rod');
t.pol('seznam', 'Rodina'); assert.ok(t.zpet); assert.equal(t.s.nazev, 'Rodina');
assert.deepEqual(t.karty(), ['otutom.lide/poznamky/p2', 'otutom.bible/poznamky/b1', 'otutom.lide/osoby/o1']);
assert.equal(t.s.podnazev, 'Záznamy: 3'); assert.equal(t.vse.find((o) => o.klic === 'otutom.lide/poznamky/p2').obsah.find((o) => o.klic === 'text').text, 'Sešli jsme se\n☐ zavolat');
assert.deepEqual(texty('vyber'), ['Rodina', 'Naděje (1)']);
t.pol('vyber', 'Naděje (1)'); assert.deepEqual(t.karty(), ['otutom.bible/poznamky/b1']);
t.ev(t.klic('otutom.bible/poznamky/b1').onClick);
assert.deepEqual(t.ucinky, [{ druh: 'zaznam', data: { doplnek: 'otutom.bible', kolekce: 'poznamky', klic: 'b1' } }]);
assert.deepEqual(JSON.parse(mistni.stav).stitky, ['Rodina', 'Naděje']);
// Nové spuštění pokračuje ve stejném výběru; odebrání posledního štítku i Zpět vrátí seznam i s hledáním.
const w = spust(Object.assign({}, mistni)); assert.equal(w.s.nazev, 'Rodina, Naděje'); w.pol('vyber', 'Naděje'); w.pol('vyber', 'Rodina'); w.klic('seznam');
t.ev(null); assert.equal(t.klic('hledat').hodnota, 'rod'); assert.deepEqual(seznam(), [['Rodina', 'Záznamy: 3']]); assert.deepEqual(JSON.parse(mistni.stav).stitky, []);
t.ev(t.klic('hledat').onChange, '');
const pred = t.cteni(); t.kresli(); assert.equal(t.cteni(), pred); t.zmena(); t.kresli(); assert.ok(t.cteni() > pred);
// Verše: jen na začátku řádku, pasáž přes dvě kapitoly je v obou.
t.pol('zalozky', 'Verše');
assert.deepEqual(t.klic('knihy').polozky.map((o) => [o.text, o.popis]), [['1. Mojžíšova', 'Zmínky: 1'], ['Žalmy', 'Zmínky: 1'], ['Ezekiel', 'Zmínky: 1'], ['Matouš', 'Zmínky: 4']]);
t.pol('knihy', 'Matouš');
assert.ok(t.zpet); assert.deepEqual(texty('kapitoly'), ['Vše', '5', '6']);
assert.deepEqual(t.karty(), ['otutom.jw/poznamky/j1/0', 'otutom.bible/poznamky/b1/0', 'otutom.lide/poznamky/p3/0', 'otutom.jw/poznamky/j1/1']);
const j = t.klic('otutom.jw/poznamky/j1/0').obsah;
assert.equal(j.find((o) => o.klic === 'text').text, 'hned na řádku\npokračování'); assert.equal(j.find((o) => o.klic === 'nadpis').text, 'Strážná věž');
t.pol('kapitoly', '6'); assert.deepEqual(t.karty(), ['otutom.lide/poznamky/p3/0', 'otutom.jw/poznamky/j1/1']);
t.ev(t.klic('otutom.jw/poznamky/j1/1').obsah.find((o) => o.klic === 'misto').onClick);
assert.equal(t.ucinky[0].druh, 'odkaz'); assert.ok(t.ucinky[0].data.includes('bible=40006033&'));
// Nové spuštění (Windows po návratu ze záznamu) pokračuje ve stejné knize a kapitole.
const u = spust(mistni); assert.equal(u.s.nazev, 'Matouš'); assert.deepEqual(u.karty(), ['otutom.lide/poznamky/p3/0', 'otutom.jw/poznamky/j1/1']);
u.ev(null); assert.equal(u.s.nazev, 'Doplňky'); assert.equal(JSON.parse(mistni.stav).kniha, 0);
u.pol('zalozky', 'Doplňky');
assert.deepEqual(u.klic('doplnky').polozky.map((o) => o.popis), ['1.0 · OtuTom', '1.0 · OtuTom', '1.0 · OtuTom', '1.0 · OtuTom\n⚠ Není od autora aplikace', '1.0 · OtuTom · vypnuto']);
u.pol('doplnky', 'JW Library'); assert.deepEqual(u.ucinky, [{ druh: 'doplnek', data: { doplnek: 'otutom.jw' } }]);
u.ev(u.klic('instalovat').onClick); assert.equal(u.ucinky[0].druh, 'instalace');
// Vypnutí a odinstalace záznamy nemění, seznam se přesto hned překreslí. Tak ho otevírá Nastavení → Doplňky.
const sada = DOPLNKY.map((x) => Object.assign({}, x)), v = spust({ stav: '{"zalozka":"doplnky"}' }, sada), jw = () => v.klic('doplnky').polozky.find((o) => o.klic === 'otutom.jw');
sada[1].zapnuto = false; v.kresli(); assert.equal(jw().popis, '1.0 · OtuTom · vypnuto'); sada.splice(1, 1); v.kresli(); assert.equal(jw(), undefined);
// Bez doplňků se otevře rovnou seznam.
const p = spust({}, []); p.klic('instalovat'); p.pol('zalozky', 'Verše'); p.klic('prazdno'); p.pol('zalozky', 'Štítky'); p.klic('prazdno');
console.log('prehled: OK');
