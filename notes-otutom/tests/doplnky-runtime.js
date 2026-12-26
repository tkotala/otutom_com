// runtime.js ve V8 (stejný engine jako Android WebView) proti hostiteli v Javě. Argumenty: třídy, balíček.
const fs = require('fs'), vm = require('vm'), assert = require('assert'), { spawn, execFileSync } = require('child_process');
const dir = fs.mkdtempSync(require('os').tmpdir() + '/doplnky-');
execFileSync('mkfifo', [dir + '/in', dir + '/out']);
const java = spawn('sh', ['-c', 'exec java -cp "$1" com.otutom.notes.plugin.PluginHostMain "$2" < "$3/in" > "$3/out"', 'sh', process.argv[2], process.argv[3], dir], { stdio: ['ignore', 'ignore', 'inherit'] });
const w = fs.openSync(dir + '/in', 'w'), r = fs.openSync(dir + '/out', 'r');
function host(t) {
  fs.writeSync(w, t + '\n');
  const parts = [], b = Buffer.alloc(65536);
  do { const n = fs.readSync(r, b); if (!n) throw new Error('Java skončila'); parts.push(Buffer.from(b.subarray(0, n))); } while (parts[parts.length - 1].at(-1) !== 10);
  return Buffer.concat(parts).toString('utf8');
}
try {
  const ctx = vm.createContext({ __host: host, fetch() {}, WebSocket() {}, XMLHttpRequest() {} });
  vm.runInContext(fs.readFileSync('app/assets/plugin/runtime.js', 'utf8'), ctx);
  vm.runInContext(fs.readFileSync('windows/vectors/plugin-runtime.js', 'utf8'), ctx);
  const ev = (f, v) => JSON.parse(vm.runInContext(`__notes.event(${typeof f === 'number' ? f : f.$f},${JSON.stringify(v === undefined ? null : v)})`, ctx));
  const render = () => JSON.parse(vm.runInContext('__notes.render()', ctx));
  let s = render(), body = () => s.obrazovka.obsah;
  assert.equal(s.chyba, undefined);
  assert.equal(body()[7].text, 'undefined,undefined,undefined,undefined');
  s = ev(body()[2].onClick);
  assert.equal(body()[8].polozky[0].text, 'Žofie 👩 "x"\u2028');
  assert.match(body()[8].polozky[0].klic, /^[0-9a-f]{32}$/);
  assert.equal(ev(body()[1].onChange, 'x').obrazovka, undefined);
  s = ev(body()[0].onChange, 'nic\u2029\'"');
  assert.equal(body()[8].polozky.length, 0);
  s = ev(body()[0].onChange, '');
  for (const [i, part] of [[3, 'schválně'], [4, 'kolekci jina'], [5, 'klíč'], [6, 'hodnota']]) {
    s = ev(body()[i].onClick);
    assert.ok(s.chyba.includes(part), s.chyba);
  }
  const stale = body()[2].onClick;
  s = ev(body()[8].polozky[0].onClick);
  assert.ok(s.zpet);
  s = ev(stale);
  s = ev(body()[0].onClick);
  const d = s.ucinky[0];
  assert.equal(d.druh, 'text');
  render();
  s = ev(d.data.onAno, 'Eva');
  assert.equal(s.obrazovka.nazev, 'Eva');
  assert.deepEqual(s.ucinky, [{ druh: 'zprava', data: 'Uloženo' }]);
  s = ev(body()[1].onClick);
  s = ev(s.ucinky[0].data.onAno);
  assert.equal(s.zpet, false);
  assert.equal(body()[8].polozky.length, 0);
  vm.runInContext("notes.section(function () { return { obsah: [{ typ: 'tlacitko', onClick: function () { notes.ui.link('https://example.org/'); } }] }; })", ctx);
  assert.deepEqual(ev(render().obrazovka.obsah[0].onClick).ucinky, [{ druh: 'odkaz', data: 'https://example.org/' }]);
  vm.runInContext("notes.section(function () { return { odKonce: true, dole: [{ typ: 'tlacitko', onClick: function () { notes.ui.copy('a\\nb'); } }], obsah: [] }; })", ctx);
  assert.deepEqual(ev(render().obrazovka.dole[0].onClick).ucinky, [{ druh: 'kopie', data: 'a\nb' }]);
  // Rychlé psaní: další znaky přijdou se starým číslem funkce a nesmí se ztratit; staré klepnutí se dál neprovede.
  vm.runInContext("var psano = '', klepnuto = 0; notes.section(function () { return { obsah: [{ typ: 'pole', hodnota: psano, onChange: function (t) { psano = t; } }, { typ: 'tlacitko', onClick: function () { klepnuto++; } }] }; })", ctx);
  const pole = render().obrazovka.obsah;
  ev(pole[0].onChange, 'z'); ev(pole[0].onChange, 'za');
  assert.equal(ev(pole[0].onChange, 'zav').obrazovka.obsah[0].hodnota, 'zav');
  ev(pole[1].onClick); assert.equal(vm.runInContext('klepnuto', ctx), 0);
  // Tabulka: buňka se uloží i se starým číslem funkce; commit nepřekreslí, takže ostatní čísla platí dál.
  vm.runInContext("var bunky = [], klik = 0; notes.section(function () { return { obsah: [{ typ: 'tabulka', onChange: function (v) { bunky.push(v.join('|')); } }, { typ: 'tlacitko', onClick: function () { klik++; } }] }; })", ctx);
  const t1 = render().obrazovka.obsah, commit = (f, v) => JSON.parse(vm.runInContext(`__notes.commit(${f.$f},${JSON.stringify(v)})`, ctx));
  assert.equal(commit(t1[0].onChange, ['1', 'a', 'x']).obrazovka, undefined);
  ev(t1[1].onClick);
  assert.equal(vm.runInContext('klik', ctx), 1);
  assert.ok(ev(t1[0].onChange, ['2', 'a', 'y']).obrazovka);
  assert.equal(vm.runInContext('bunky.join()', ctx), '1|a|x,2|a|y');
  ev(t1[1].onClick);
  assert.equal(vm.runInContext('klik', ctx), 1);
  // onZpet (od 0.9.33): Zpět rozhodne obrazovka; chyba v něm uživatele neuvězní.
  vm.runInContext("var zmena = true; function form() { return { nazev: 'F', obsah: [], onZpet: function () { if (zmena) notes.ui.confirm({ nazev: 'Uložit?', onNe: function () { zmena = false; } }); else notes.ui.back(); } }; } function vada() { return { nazev: 'V', obsah: [], onZpet: function () { throw new Error('schválně'); } }; } notes.section(function () { return { nazev: 'A', obsah: [form, vada].map(function (f) { return { typ: 'tlacitko', onClick: function () { notes.ui.open(f); } }; }) }; })", ctx);
  s = ev(render().obrazovka.obsah[0].onClick);
  s = ev(0);
  assert.equal(s.obrazovka.nazev, 'F');
  assert.equal(s.ucinky[0].data.nazev, 'Uložit?');
  ev(s.ucinky[0].data.onNe);
  s = ev(0);
  assert.equal(s.obrazovka.nazev, 'A');
  ev(s.obrazovka.obsah[1].onClick);
  s = ev(0);
  assert.equal(s.obrazovka.nazev, 'A');
  assert.ok(s.chyba.includes('schválně'));
  // Společné štítky (od 0.9.37).
  vm.runInContext(fs.readFileSync('windows/vectors/plugin-tags.js', 'utf8'), ctx);
  s = render();
  assert.equal(body()[0].text, '[[],{}]');
  s = ev(body()[1].onClick);
  assert.equal(body()[0].text, '[[{"name":"Naši","count":2}],{"k1":["Naši"],"k2":["Naši"]}]');
  assert.ok(ev(body()[2].onClick).chyba.includes('klíč'));
  s = render(); s = ev(body()[3].onClick);
  assert.deepEqual([s.ucinky[0].druh, s.ucinky[0].data.kolekce, s.ucinky[0].data.klice], ['stitky', 'osoby', ['k1']]);
  assert.deepEqual(ev(s.ucinky[0].data.onHotovo).ucinky, [{ druh: 'zprava', data: 'hotovo' }]);
  s = render(); s = ev(body()[4].onClick);
  assert.deepEqual([s.ucinky[0].druh, s.ucinky[0].data.vybrane], ['stitky_filtr', ['\u0000bez']]);
  assert.deepEqual(ev(s.ucinky[0].data.onHotovo, ['A', 'B']).ucinky, [{ druh: 'zprava', data: 'A,B' }]);
  // Záznam z přehledu Doplňky (od 0.9.40): Zpět z něj aplikaci řekne, že končí; back(true) v doplňku zůstane. Cizí doplněk přehled číst nesmí.
  vm.runInContext("var otevren = []; notes.section(function () { return { nazev: 'S', obsah: [{ typ: 'tlacitko', onClick: function () { notes.overview.plugins(); } }] }; }); notes.record(function (k, id) { otevren.push(k + '/' + id); notes.ui.open(function () { return { nazev: 'Z', obsah: [{ typ: 'tlacitko', onClick: function () { notes.ui.back(true); } }] }; }); })", ctx);
  assert.ok(ev(render().obrazovka.obsah[0].onClick).chyba.includes('přehledu'));
  const zaznam = () => JSON.parse(vm.runInContext("__notes.record('osoby', 'k1')", ctx));
  s = zaznam(); assert.deepEqual([s.obrazovka.nazev, s.zpet, s.konec], ['Z', true, undefined]);
  s = ev(0); assert.deepEqual([s.obrazovka.nazev, s.konec], ['S', true]); assert.equal(render().konec, undefined);
  s = zaznam(); s = ev(s.obrazovka.obsah[0].onClick); assert.deepEqual([s.obrazovka.nazev, s.konec], ['S', undefined]);
  console.log('doplnky-runtime: OK');
} finally {
  java.kill();
  fs.rmSync(dir, { recursive: true });
}
