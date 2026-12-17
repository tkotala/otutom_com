// Spuštění doplňku v Chromu se stejnou stránkou (CSP) a skriptem jako v Android WebView; data jsou prázdná.
// Argumenty: třídy Javy, balíček…   (potřebuje google-chrome a Node 22)
'use strict';
const { spawn, execFileSync } = require('child_process'), fs = require('fs'), os = require('os'), path = require('path'), assert = require('assert');
const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'doplnky-chrome-'));
const chrome = spawn('google-chrome', ['--headless=new', '--disable-gpu', '--no-first-run', '--remote-debugging-port=0',
  '--user-data-dir=' + path.join(tmp, 'profil'), 'about:blank'], { stdio: ['ignore', 'ignore', 'pipe'] });
const MOST = `window.__most = { call: function (t) { var r = JSON.parse(t);
  return JSON.stringify({ v: r[0] === 'vse' ? [] : r[0] === 'nahodne' ? '0'.repeat(32) : null }); } }; 1`;
let cdp;
(async () => {
  const endpoint = await new Promise((f, bad) => {
    let s = '';
    chrome.on('error', bad);
    chrome.stderr.on('data', (d) => { s += d; const m = /ws:\/\/\S+/.exec(s); if (m) f(m[0]); });
  });
  cdp = new WebSocket(endpoint);
  await new Promise((f) => { cdp.onopen = f; });
  const calls = new Map(), loaded = new Map();
  let n = 0;
  cdp.onmessage = (e) => {
    const m = JSON.parse(e.data);
    if (calls.has(m.id)) { calls.get(m.id)(m); calls.delete(m.id); }
    if (m.method === 'Page.loadEventFired' && loaded.has(m.sessionId)) loaded.get(m.sessionId)();
  };
  const call = (method, params, sessionId) => new Promise((f, bad) => {
    calls.set(++n, (m) => (m.error ? bad(new Error(method + ': ' + m.error.message)) : f(m.result)));
    cdp.send(JSON.stringify({ id: n, method, params: params || {}, sessionId }));
  });
  for (const balicek of process.argv.slice(3)) {
    const { page, script } = JSON.parse(execFileSync('java', ['-Dstdout.encoding=UTF-8', '-Dfile.encoding=UTF-8', '-cp', process.argv[2], 'com.otutom.notes.plugin.PluginPageMain',
      'app/assets/plugin/runtime.js', balicek], { encoding: 'utf8', maxBuffer: 1 << 26 }));
    const { targetId } = await call('Target.createTarget', { url: 'about:blank' });
    const { sessionId } = await call('Target.attachToTarget', { targetId, flatten: true });
    await call('Page.enable', {}, sessionId);
    const ready = new Promise((f) => loaded.set(sessionId, f));
    await call('Page.navigate', { url: 'data:text/html;charset=utf-8,' + encodeURIComponent(page) }, sessionId);
    await ready;
    const run = async (expression) => {
      // Ve výchozím stavu ladicí rozhraní CSP obchází, WebView ne.
      const r = await call('Runtime.evaluate', { expression, returnByValue: true, allowUnsafeEvalBlockedByCSP: false }, sessionId);
      assert.ok(!r.exceptionDetails, JSON.stringify(r.exceptionDetails));
      return r.result.value;
    };
    await run(MOST);
    const r = JSON.parse(await run(script));
    assert.equal(r.chyba, undefined, r.chyba);
    assert.ok(r.obrazovka.obsah.length);
    assert.equal(JSON.parse(await run('__notes.render()')).chyba, undefined);
    // Stránka nesmí nic načíst ani spustit vložený skript.
    assert.equal(await run(`var s = document.createElement('script'); s.textContent = 'window.unik = 1'; document.head.appendChild(s); typeof window.unik`), 'undefined');
    console.log('doplnky-chrome: OK (' + path.basename(balicek) + ')');
  }
})().then(() => 0, (e) => { console.error(e.message); return 1; }).then((code) => {
  chrome.on('close', () => { fs.rmSync(tmp, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 }); process.exit(code); });
  if (cdp && cdp.readyState === 1) cdp.send(JSON.stringify({ id: 1e9, method: 'Browser.close' })); else chrome.kill();
});
