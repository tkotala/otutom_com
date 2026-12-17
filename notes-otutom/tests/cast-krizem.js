// Uzel Androidu (Java) a Windows (C#) proti sobě: node tests/cast-krizem.js <třídy> <CastHost.dll>
'use strict';
const { spawn } = require('child_process'), readline = require('readline'), assert = require('assert');
// Bez diakritiky: Java na Windows čte parametry v cp1252. Diakritiku v heslech hlídají vektory.
const PASSWORD = 'krizem-482913';
const hosts = [];
function start(cmd, args) {
  const p = spawn(cmd, args, { stdio: ['pipe', 'pipe', 'inherit'] }), waiting = [], ready = [];
  readline.createInterface({ input: p.stdout }).on('line', l => waiting.length ? waiting.shift()(l) : ready.push(l));
  const h = {
    line: () => ready.length ? Promise.resolve(ready.shift()) : new Promise(f => waiting.push(f)),
    say: s => p.stdin.write(s + '\n'),
    async items() {
      h.say('?');
      const out = [];
      for (let l; (l = await h.line()) !== 'END'; ) out.push(l.slice(5));
      return out.sort().join('\n');
    },
    end: () => p.kill(),
  };
  hosts.push(h);
  return h;
}
const until = async (f, what) => {
  for (const end = Date.now() + 40000; Date.now() < end; await new Promise(r => setTimeout(r, 50))) if (await f()) return;
  throw new Error('Nedočkal jsem se: ' + what);
};
function both() {
  const java = start('java', ['-Dfile.encoding=UTF-8', '-Dstdout.encoding=UTF-8', '-cp', process.argv[2],
    'com.otutom.notes.cast.CastHubTest', '--serve', PASSWORD]);
  const cs = start(process.env.DOTNET || 'dotnet', [process.argv[3], PASSWORD]);
  return [java, cs];
}
// Přes náhradu BLE: dva uzly bez sítě, jen proud s délkami zpráv. Volá vždy ten druhý.
async function air(reverse) {
  const [java, cs] = both();
  const ji = (await java.line()).split(' ')[2], ci = (await cs.line()).split(' ')[2];
  java.say('ble');
  cs.say('ble');
  const jp = (await java.line()).split(' ')[1], cp = (await cs.line()).split(' ')[1];
  await until(async () => {
    if (reverse) cs.say(`air ${ji} ${jp}`); else java.say(`air ${ci} ${cp}`);
    const [a, b] = await Promise.all([java.items(), cs.items()]);
    // Na každé straně dva texty a tři soubory; z cizích dorazí jen prázdný, ostatní jsou na BLE velké.
    return [a, b].every(x => x.split('\n').length === 5 && (x.match(/telefon\.bin\|\|-$/gm) || []).length === 1)
      && /prázdný C#\.txt\|\|[0-9a-f]{64}$/m.test(a);
  }, 'dorovnání přes BLE');
  java.say('Vzduchem žluťoučký');
  await until(async () => (await cs.items()).includes('Vzduchem žluťoučký'), 'BLE Java → C#');
  cs.say('del Vzduchem žluťoučký');
  await until(async () => !(await java.items()).includes('žluťoučký'), 'BLE smazání C# → Java');
  java.end();
  cs.end();
}
async function pair(reverse) {
  const [java, cs] = both();
  const [, jp, ji] = (await java.line()).split(' '), [, cp, ci] = (await cs.line()).split(' ');
  // Jednou volá Java C#, podruhé naopak; kdo má větší nodeId, začne až po deseti sekundách.
  if (reverse) cs.say(`meet ${ji} ${jp}`); else java.say(`meet ${ci} ${cp}`);
  // Dva texty a tři soubory; položky bez souboru mají místo otisku pomlčku, proto kontrola zvlášť.
  const full = async () => {
    const [a, b] = await Promise.all([java.items(), cs.items()]);
    return a === b && a.split('\n').length === 5 && (a.match(/\|[0-9a-f]{64}$/gm) || []).length === 3;
  };
  await until(full, 'dorovnání textů a souborů');
  java.say('Z Javy žluťoučký');
  await until(async () => (await cs.items()).includes('Z Javy žluťoučký'), 'Java → C#');
  cs.say('https://example.com/z-csharp');
  await until(async () => (await java.items()).includes('z-csharp'), 'C# → Java');
  cs.say('del Z Javy žluťoučký');
  await until(async () => !(await java.items()).includes('žluťoučký'), 'smazání C# → Java');
  java.say('stop');
  cs.say('Po odchodu');
  await until(async () => (await cs.items()).includes('Po odchodu'), 'C# běží dál');
  assert.equal((await java.items()), '', 'zastavený uzel nemá obsah');
  java.end();
  cs.end();
}
Promise.all([pair(false), pair(true), air(false), air(true)]).then(() => { console.log('cast-krizem OK'); process.exit(0); },
  e => { console.error(e); hosts.forEach(h => h.end()); process.exit(1); });
