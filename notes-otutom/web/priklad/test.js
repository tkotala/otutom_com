// Zkouška ukázkového doplňku se skutečným runtime.js: node web/priklad/test.js
const fs = require('fs'), vm = require('vm'), assert = require('assert'), path = require('path');
const cti = (p) => fs.readFileSync(path.join(__dirname, p), 'utf8');
const db = { meridla: new Map(), odecty: new Map() };
let n = 0;
const ops = {
  nahodne: () => (++n).toString(16).padStart(32, '0'),
  vse: (c) => [...db[c]].map(([klic, json]) => ({ klic, json, zmeneno: 1, autor: 'A' })),
  cti: (c, k) => (db[c].has(k) ? db[c].get(k) : null),
  uloz: (c, k, j) => { db[c].set(k, j); return null; },
  smaz: (c, k) => { db[c].delete(k); return null; }
};
const ctx = vm.createContext({ __host: (t) => { const [op, ...a] = JSON.parse(t); return JSON.stringify({ v: ops[op](...a) }); } });
vm.runInContext(cti('../../app/assets/plugin/runtime.js'), ctx);
vm.runInContext(cti('meridla/meridla.js'), ctx);
let s, ucinky;
const prijmi = (t) => { const r = JSON.parse(t); assert.equal(r.chyba, undefined, r.chyba); ucinky = r.ucinky; if (r.obrazovka) s = r.obrazovka; };
const ev = (f, v) => prijmi(vm.runInContext(`__notes.event(${f.$f},${JSON.stringify(v === undefined ? null : v)})`, ctx));
const prvek = (typ) => s.obsah.find((p) => p.typ === typ);
prijmi(vm.runInContext('__notes.render()', ctx));
assert.ok(prvek('prazdno'));
ev(s.plus.onClick); ev(ucinky[0].data.onAno, 'Voda');
assert.equal(ucinky[0].druh, 'zprava');
ev(s.plus.onClick); ev(ucinky[0].data.onAno, 'Studená voda m³');
assert.equal(prvek('seznam').polozky[0].text, 'Studená voda');
ev(prvek('seznam').polozky[0].onClick);
for (const [d, x] of [['2026-01-01', '100'], ['2026-02-01', '112,5']]) {
  ev(s.plus.onClick); ev(prvek('datum').onChange, d); ev(prvek('pole').onChange, 'x'); ev(prvek('tlacitko').onClick);
  assert.equal(s.nazev, 'Nový odečet'); // nečíselný stav se neuloží
  ev(prvek('pole').onHotovo, x);
}
assert.deepEqual(prvek('seznam').polozky.map((p) => p.popis), ['1. 2. 2026 · spotřeba 12,5', '1. 1. 2026']);
ev(s.akce[0].onClick); ev(ucinky[0].data.onAno);
assert.ok(prvek('prazdno') && !db.meridla.size && !db.odecty.size);
console.log('ukázkový doplněk OK');
