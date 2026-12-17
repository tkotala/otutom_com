// Stránka Vysílání ve dvou skutečných prohlížečích proti hostiteli v Javě.
// Spuštění: node tests/cast-klient.js <složka s přeloženými třídami | CastHost.dll>   (potřebuje google-chrome a Node 22)
'use strict';
const { spawn } = require('child_process'), fs = require('fs'), os = require('os'), path = require('path');
const assert = require('assert'), crypto = require('crypto'), readline = require('readline');
const PASSWORD = 'klíč 🔑 domů';
const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'cast-klient-'));
// Hostitel: složka s třídami Javy, nebo CastHost.dll (C#).
const dll = process.argv[2].endsWith('.dll');
const host = spawn(dll ? process.env.DOTNET || 'dotnet' : 'java', dll ? [process.argv[2], PASSWORD] : ['-Dfile.encoding=UTF-8',
  '-Dstdout.encoding=UTF-8', '-cp', process.argv[2], 'com.otutom.notes.cast.CastHubTest', '--serve', PASSWORD], { cwd: path.join(__dirname, '..'), stdio: ['pipe', 'pipe', 'inherit'] });
const chrome = spawn('google-chrome', ['--headless=new', '--disable-gpu', '--no-first-run', '--remote-debugging-port=0',
  '--user-data-dir=' + path.join(tmp, 'profil'), 'about:blank'], { stdio: ['ignore', 'ignore', 'pipe'] });
const lines = readline.createInterface({ input: host.stdout }), waiting = [], ready = [];
lines.on('line', l => waiting.length ? waiting.shift()(l) : ready.push(l));
const line = () => ready.length ? Promise.resolve(ready.shift()) : new Promise(f => waiting.push(f));
const hostItems = async () => {
  host.stdin.write('?\n');
  const out = [];
  for (let l; (l = await line()) !== 'END'; ) out.push(l.slice(5).split('|'));
  return out;
};
const until = async (f, what) => {
  for (const end = Date.now() + 40000; Date.now() < end; await new Promise(r => setTimeout(r, 50))) {
    const v = await f();
    if (v) return v;
  }
  throw new Error('Nedočkal jsem se: ' + what);
};

let cdp;
(async () => {
  const port = (await line()).split(' ')[1], url = 'http://127.0.0.1:' + port + '/';
  const endpoint = await new Promise(f => {
    let s = '';
    chrome.stderr.on('data', d => { s += d; const m = /ws:\/\/\S+/.exec(s); if (m) f(m[0]); });
  });
  cdp = new WebSocket(endpoint);
  const calls = new Map(), errors = [];
  let n = 0;
  await new Promise(f => { cdp.onopen = f; });
  cdp.onmessage = e => {
    const m = JSON.parse(e.data);
    if (calls.has(m.id)) { calls.get(m.id)(m); calls.delete(m.id); }
    if (m.method === 'Runtime.exceptionThrown') errors.push(m.params.exceptionDetails.exception?.description || m.params.exceptionDetails.text);
    if (m.method === 'Log.entryAdded' && m.params.entry.level === 'error') errors.push(m.params.entry.text);
    if (m.method === 'Page.javascriptDialogOpening') call('Page.handleJavaScriptDialog', { accept: true }, m.sessionId);
  };
  const call = (method, params = {}, sessionId) => new Promise((f, bad) => {
    calls.set(++n, m => m.error ? bad(new Error(method + ': ' + m.error.message)) : f(m.result));
    cdp.send(JSON.stringify({ id: n, method, params, sessionId }));
  });
  async function page(name, password, width) {
    const { targetId } = await call('Target.createTarget', { url: 'about:blank' });
    const { sessionId } = await call('Target.attachToTarget', { targetId, flatten: true });
    const dir = path.join(tmp, name);
    for (const d of ['Runtime', 'Log', 'Page', 'DOM']) await call(d + '.enable', {}, sessionId);
    await call('Emulation.setDeviceMetricsOverride', { width, height: 800, deviceScaleFactor: 1, mobile: false }, sessionId);
    const p = {
      dir, call: (m, a) => call(m, a, sessionId),
      async run(code) {
        const r = await call('Runtime.evaluate', { expression: code, awaitPromise: true, returnByValue: true }, sessionId);
        if (r.exceptionDetails) throw new Error(r.exceptionDetails.exception?.description || code);
        return r.result.value;
      },
      until: (code, what) => until(() => p.run(code), name + ': ' + what).catch(async e => {
        throw new Error(e.message + '\nstránka: ' + await p.run("document.body.innerText") + '\nkonzole: ' + errors.join('\n'));
      }),
      click: label => p.run(`[...document.querySelectorAll('button')].find(b => b.textContent === ${JSON.stringify(label)} && b.offsetParent).click()`),
      async upload(file) {
        const { root } = await call('DOM.getDocument', {}, sessionId);
        const { nodeId } = await call('DOM.querySelector', { nodeId: root.nodeId, selector: '#file' }, sessionId);
        await call('DOM.setFileInputFiles', { nodeId, files: [file] }, sessionId);
      },
    };
    await call('Browser.setDownloadBehavior', { behavior: 'allow', downloadPath: tmp });
    await call('Page.navigate', { url }, sessionId);
    await p.until("document.readyState === 'complete' && !!document.getElementById('login') && !document.getElementById('login').hidden", 'přihlášení');
    await p.run(`document.getElementById('name').value = ${JSON.stringify(name)}; document.getElementById('password').value = ${JSON.stringify(password)}; document.getElementById('login').requestSubmit()`);
    return p;
  }
  const text = p => p.run("document.getElementById('items').innerText");
  const add = (p, s) => p.run(`document.getElementById('text').value = ${JSON.stringify(s)}; document.getElementById('compose').requestSubmit()`);

  const a = await page('Počítač', PASSWORD, 1280), b = await page('Mobil', PASSWORD, 360);
  for (const p of [a, b]) await p.until("document.getElementById('items').innerText.includes('Ahoj z telefonu 🐎')", 'obsah hostitele');
  assert(await a.run('!window.isSecureContext || location.hostname === "127.0.0.1"'));
  const wrong = await page('Cizí', 'špatné heslo', 360);
  await wrong.until("document.getElementById('error').textContent.includes('Nesprávné heslo')", 'nesprávné heslo');
  assert(!(await text(wrong)), 'cizí nic nevidí');

  await add(a, 'Z počítače\n<b>tučně</b>');
  await add(a, 'https://example.com/?q=žluť');
  await b.until("document.getElementById('items').innerText.includes('<b>tučně</b>') && document.querySelector('#items a')?.target === '_blank'", 'text a odkaz');
  host.stdin.write('Později z telefonu\n');
  for (const p of [a, b]) await p.until("document.getElementById('items').innerText.includes('Později z telefonu')", 'živý text');
  assert((await hostItems()).some(i => i[0] === 'Počítač' && i[2] === 'Z počítače\\n<b>tučně</b>'), 'hostitel má text');

  await b.run("[...document.querySelectorAll('li')].find(l => l.innerText.includes('Později')).querySelectorAll('button')[1].click()");
  await b.run("{ const t = document.querySelector('li textarea'); t.value = 'Upraveno na mobilu'; t.dispatchEvent(new Event('input')); }");
  const started = Date.now();
  await a.until("document.getElementById('items').innerText.includes('Upraveno na mobilu')", 'průběžná úprava');
  const delay = Date.now() - started;
  assert(delay < 2000, 'úprava dorazila za ' + delay + ' ms');
  await b.click('Hotovo');
  await a.run("[...document.querySelectorAll('li')].find(l => l.innerText.includes('Upraveno')).querySelector('.del').click()");
  await b.until("!document.getElementById('items').innerText.includes('Upraveno na mobilu')", 'smazání');

  const data = crypto.randomBytes(2 * 1024 * 1024 + 77), file = path.join(tmp, 'zdroj příloha.bin');
  const sha = x => crypto.createHash('sha256').update(x).digest('hex');
  fs.writeFileSync(file, data);
  await a.upload(file);
  await until(async () => (await hostItems()).some(i => i[1] === 'zdroj příloha.bin' && i[3] === sha(data)), 'soubor u hostitele');
  const fetchFile = async (p, name) => {
    fs.rmSync(path.join(tmp, name), { force: true });
    await p.run(`[...document.querySelectorAll('li')].find(l => l.innerText.includes(${JSON.stringify(name)})).querySelector('button').click()`);
    return until(() => fs.existsSync(path.join(tmp, name)) && fs.readFileSync(path.join(tmp, name)), 'stažení ' + name);
  };
  await b.until("document.getElementById('items').innerText.includes('zdroj příloha.bin')", 'soubor v seznamu');
  assert.equal(sha(await fetchFile(b, 'zdroj příloha.bin')), sha(data), 'stažený soubor z prohlížeče');
  const phone = (await hostItems()).find(i => i[1] === 'telefon.bin');
  assert.equal(sha(await fetchFile(b, 'telefon.bin')), phone[3], 'stažený soubor z telefonu');

  for (const p of [a, b]) {
    const m = await p.run(`({ over: document.documentElement.scrollWidth - document.documentElement.clientWidth, font: getComputedStyle(document.querySelector('.body')).fontSize,
      small: [...document.querySelectorAll('button')].filter(x => x.offsetParent && x.offsetHeight < 44).map(x => x.textContent + ' ' + x.offsetHeight),
      wide: [...document.querySelectorAll('body *')].filter(x => x.getBoundingClientRect().right > document.documentElement.clientWidth + 1).map(x => x.tagName + '.' + x.className) })`);
    assert.equal(JSON.stringify(m), JSON.stringify({ over: 0, font: '16px', small: [], wide: [] }), 'rozvržení');
  }
  host.stdin.write('stop\n');
  for (const p of [a, b]) await p.until("document.getElementById('error').textContent === 'Vysílání skončilo.' && !document.querySelector('#items li')", 'konec vysílání');
  assert.deepEqual(errors, [], 'chyby v konzoli');
  console.log('cast-klient ' + (dll ? 'C#' : 'Java') + ' OK, úprava za ' + delay + ' ms');
})().then(() => 0, e => { console.error(e); return 1; }).then(code => {
  host.kill();
  // Řádné zavření počká i na pomocné procesy, jinak by profil nešel smazat.
  chrome.on('close', () => { fs.rmSync(tmp, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 }); process.exit(code); });
  if (cdp && cdp.readyState === 1) cdp.send(JSON.stringify({ id: 1e9, method: 'Browser.close' })); else chrome.kill();
});
