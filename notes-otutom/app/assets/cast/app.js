'use strict';
(() => {
  const $ = id => document.getElementById(id);
  const { T, CHUNK } = OTN;
  const MAX_FILE = 512 * 1024 * 1024, WINDOW = 8;
  const id = OTN.random(16), me = OTN.hex(id);
  const items = new Map(), files = new Map(), cards = new Map(), downloads = new Map();
  const people = { host: '', nodes: [] };
  let secret = null, ws = null, session = null, retry = 0, retryTimer = 0, toastTimer = 0;

  const toast = s => {
    $('toast').textContent = s;
    $('toast').hidden = false;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => { $('toast').hidden = true; }, 3000);
  };
  const el = (tag, cls, content) => {
    const e = document.createElement(tag);
    if (cls) e.className = cls;
    if (content !== undefined) e.textContent = content;
    return e;
  };
  // Texty v tr('…') a v index.html u data-t překládá aplikace, když stránku posílá (Lang.js).
  const tr = (s, ...a) => s.replace(/\{(\d)\}/g, (m, i) => (i < a.length ? a[i] : m));
  const button = (label, cls, run) => {
    const b = el('button', cls, label);
    b.type = 'button';
    b.onclick = run;
    return b;
  };
  const size = n => n < 1024 ? n + ' B' : n < 1048576 ? (n / 1024).toFixed(1).replace('.', ',') + ' kB'
    : (n / 1048576).toFixed(1).replace('.', ',') + ' MB';
  const when = t => new Date(t).toLocaleString(document.documentElement.lang, { day: 'numeric', month: 'numeric', hour: '2-digit', minute: '2-digit' });
  const isLink = s => /^https?:\/\/\S+$/i.test(s.trim());
  const myName = () => $('name').value.trim() || tr('Prohlížeč');

  // ------------------------------------------------------------ přihlášení a spojení
  function show(room, error) {
    $('login').hidden = room;
    $('room').hidden = !room;
    $('leave').hidden = !room;
    $('error').hidden = !error;
    $('error').textContent = error || '';
    $('connect').disabled = false;
    $('connect').textContent = tr('Připojit');
    if (!room) $('status').textContent = '';
  }

  $('login').onsubmit = async e => {
    e.preventDefault();
    const pw = $('password').value;
    if (!OTN.passwordOk(pw)) return show(false, tr('Heslo má nejméně 6 znaků.'));
    try { localStorage.setItem('otn-name', $('name').value.trim()); } catch (_) { /* soukromý režim */ }
    $('error').hidden = true;
    $('connect').disabled = true;
    secret = await OTN.secret(pw, p => { $('connect').textContent = tr('Ověřuji {0} %', Math.round(p * 100)); });
    $('connect').textContent = tr('Připojuji…');
    open();
  };
  $('reveal').onchange = () => { $('password').type = $('reveal').checked ? 'text' : 'password'; };

  function open() {
    clearTimeout(retryTimer);
    const s = new WebSocket('ws://' + location.host + '/ws'), hs = new OTN.Client(secret, id);
    let state = null;
    ws = s;
    s.binaryType = 'arraybuffer';
    s.onopen = () => s.send(hs.hello());
    s.onmessage = e => {
      if (ws !== s) return;
      const b = new Uint8Array(e.data);
      try {
        if (state) return handle(state.open(b));
        state = hs.onOffer(b);
        if (!state) return end(tr('Nesprávné heslo, nebo vysílání s tímto heslem neběží.'));
        s.send(state.confirm);
        session = state;
        retry = 0;
        $('password').value = '';
        show(true);
        status();
        send(OTN.encodeInfo(myName(), browser(), 0));
        send(OTN.encodeSummary([...items.values()]));
      } catch (err) {
        console.error(err);
        s.close();
      }
    };
    s.onclose = e => {
      if (ws !== s) return;
      session = null;
      for (const d of downloads.values()) d.fail(tr('Spojení se přerušilo.'));
      if (e.code === 4001) return end(tr('Příliš mnoho pokusů. Zkuste to za minutu.'));
      if (e.code === 4002) return end(tr('Vysílání skončilo.'));
      if ($('room').hidden) return end(tr('Nepodařilo se připojit. Běží vysílání a jste ve stejné síti?'));
      status();
      retryTimer = setTimeout(open, Math.min(15000, 1000 * 2 ** retry++));
    };
  }

  /** Konec: zapomene klíč i obsah a vrátí přihlášení. */
  function end(reason) {
    const s = ws;
    ws = session = secret = null;
    clearTimeout(retryTimer);
    if (s) s.close();
    for (const d of downloads.values()) d.fail('');
    for (const i of items.keys()) forget(i);
    items.clear();
    files.clear();
    show(false, reason);
  }
  $('leave').onclick = () => {
    if (files.size && !confirm(tr('Soubory, které odsud ještě nikdo nestáhl, zmizí. Odpojit?'))) return;
    end('');
  };
  addEventListener('pagehide', () => { if (session) { send(Uint8Array.of(T.BYE)); ws.close(); } });

  function browser() {
    const u = navigator.userAgent;
    const name = /Edg\//.test(u) ? 'Edge' : /Firefox\//.test(u) ? 'Firefox' : /Chrome\//.test(u) ? 'Chrome' : /Safari\//.test(u) ? 'Safari' : tr('prohlížeč');
    const os = /Android/.test(u) ? 'Android' : /iPhone|iPad/.test(u) ? 'iOS' : /Windows/.test(u) ? 'Windows' : /Mac/.test(u) ? 'macOS' : 'Linux';
    return name + ', ' + os;
  }
  const send = b => { if (session && ws.readyState === 1) ws.send(session.seal(b)); };
  function status() {
    const names = [people.host, ...people.nodes].filter(Boolean);
    $('status').textContent = session ? tr('Připojeno') + (names.length ? ': ' + names.join(', ') : '') : tr('Spojení se obnovuje…');
  }

  function handle(b) {
    switch (b[0]) {
      case T.INFO: people.host = OTN.decodeInfo(b).name; return status();
      case T.PEERS:
        people.nodes = OTN.decodePeers(b).slice(1).map(p => p.name);
        return status();
      case T.SUMMARY: {
        // Po výpadku se pošle jen to, co hostitel nemá.
        const theirs = new Map(OTN.decodeSummary(b).map(m => [m.id, m]));
        for (const i of items.values()) {
          const m = theirs.get(i.id);
          if (!m || OTN.newer(i, m)) send(OTN.encodeItem(i));
        }
        return;
      }
      case T.ITEM: return apply(OTN.decodeItem(b));
      case T.GET_FILE: return serve(OTN.decodeFile(b, T.GET_FILE));
      case T.CHUNK: {
        const f = OTN.decodeFile(b, T.CHUNK), d = downloads.get(f.sha);
        return d && d.chunk(f);
      }
      case T.FILE_ERROR: {
        const d = downloads.get(OTN.decodeFile(b, T.FILE_ERROR).sha);
        return d && d.missing();
      }
      case T.PING: return send(Uint8Array.of(T.PONG));
    }
  }

  // ------------------------------------------------------------ položky
  function apply(i) {
    const old = items.get(i.id);
    if (old && !OTN.newer(i, old)) return false;
    items.set(i.id, i);
    render(i);
    return true;
  }
  function put(i, itemId) {
    let version = 0;
    for (const o of items.values()) version = Math.max(version, o.version);
    const item = { id: itemId || OTN.hex(OTN.random(16)), kind: 1, deleted: false, title: '', text: '', ...i,
      version: Math.min(version + 1, Number.MAX_SAFE_INTEGER), writer: me, time: Date.now(), author: myName() };
    if (apply(item)) send(OTN.encodeItem(item));
  }
  const textItem = (s, title) => isLink(s) ? { kind: 2, text: s.trim(), title } : { kind: 1, text: s, title };

  function forget(itemId) {
    const c = cards.get(itemId);
    if (c) c.li.remove();
    cards.delete(itemId);
    $('empty').hidden = cards.size > 0;
  }
  function render(i) {
    if (i.deleted) return forget(i.id);
    let c = cards.get(i.id);
    if (!c) cards.set(i.id, c = { li: el('li') });
    if (c.editing) { c.late = true; return; }
    const li = c.li, row = el('div', 'row');
    li.replaceChildren();
    if (i.title) li.append(el('p', 'title', i.title));
    if (i.kind === 3) {
      li.append(el('p', 'meta', size(i.size)));
      row.append(button(tr('Stáhnout'), 'plain', () => download(i, li)));
    } else {
      const p = el('p', 'body' + (i.text.length > 1500 ? ' long' : ''));
      if (i.kind === 2 && isLink(i.text)) {
        const a = el('a', '', i.text);
        a.href = i.text; a.target = '_blank'; a.rel = 'noopener noreferrer';
        p.append(a);
      } else p.textContent = i.text;
      li.append(p);
      row.append(button(tr('Kopírovat'), 'plain', () => copy(i.text)), button(tr('Upravit'), 'plain', () => edit(i.id)));
    }
    row.append(button('Smazat', 'plain del', () => {
      if (confirm(tr('Smazat všem?'))) put({ kind: i.kind, deleted: true }, i.id);
    }));
    li.append(el('p', 'meta', i.author + ' · ' + when(i.time)), row);
    const next = [...cards.entries()].filter(([k]) => k !== i.id && items.get(k).time <= i.time)
      .sort((a, b) => items.get(b[0]).time - items.get(a[0]).time)[0];
    // Přesun jen když je potřeba: jinak by tlačítko pod prstem ztratilo fokus.
    if (!li.isConnected || li.nextSibling !== (next ? next[1].li : null)) $('items').insertBefore(li, next ? next[1].li : null);
    $('empty').hidden = true;
  }

  /** Úprava se ukládá průběžně, ostatní ji vidí asi do sekundy. */
  function edit(itemId) {
    const c = cards.get(itemId), i = items.get(itemId), area = el('textarea');
    c.editing = true;
    c.late = false;
    area.value = i.text;
    area.rows = Math.min(14, Math.max(4, i.text.split('\n').length + 1));
    area.maxLength = OTN.MAX_TEXT;
    area.setAttribute('aria-label', 'Upravit text');
    let saved = i.text, timer = 0;
    const save = () => {
      clearTimeout(timer);
      if (area.value === saved || !cards.has(itemId)) return;
      saved = area.value;
      put(textItem(saved, i.title), itemId);
    };
    area.oninput = () => { clearTimeout(timer); timer = setTimeout(save, 600); };
    const row = el('div', 'row');
    row.append(button('Hotovo', 'plain', () => {
      save();
      c.editing = false;
      if (cards.has(itemId)) render(items.get(itemId));
    }));
    c.li.replaceChildren(area, row);
    area.focus();
  }

  async function copy(s) {
    try {
      // Na http:// schránka v prohlížeči není, proto starší způsob přes označený text.
      if (navigator.clipboard) await navigator.clipboard.writeText(s);
      else {
        const t = el('textarea');
        t.value = s;
        document.body.append(t);
        t.select();
        const ok = document.execCommand('copy');
        t.remove();
        if (!ok) throw new Error('copy');
      }
      toast(tr('Zkopírováno'));
    } catch (_) { toast(tr('Kopírování prohlížeč nepovolil')); }
  }

  $('compose').onsubmit = e => {
    e.preventDefault();
    const s = $('text').value;
    if (!s.trim()) return;
    put(textItem(s, ''));
    $('text').value = '';
  };
  $('text').onkeydown = e => { if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) $('compose').requestSubmit(); };

  // ------------------------------------------------------------ soubory
  async function addFiles(list) {
    for (const f of list) {
      if (f.size > MAX_FILE) { toast(tr('{0} je větší než 512 MB', f.name)); continue; }
      try {
        const h = new OTN.Sha256();
        for (let o = 0; o < f.size; o += 1 << 20) {
          h.update(new Uint8Array(await f.slice(o, o + (1 << 20)).arrayBuffer()));
          toast(tr('Připravuji {0} {1} %', f.name, Math.round(Math.min(1, (o + (1 << 20)) / f.size) * 100)));
        }
        if (!secret) return;
        const sha = OTN.hex(h.digest());
        files.set(sha, f);
        put({ kind: 3, title: f.name, sha, size: f.size, mime: f.type });
        toast(tr('Přidáno: {0}', f.name));
      } catch (_) { toast(tr('Soubor nejde přečíst: {0}', f.name)); }
    }
  }
  $('pick').onclick = () => $('file').click();
  $('file').onchange = async () => { const l = [...$('file').files]; $('file').value = ''; await addFiles(l); };
  addEventListener('dragover', e => { e.preventDefault(); if (secret) document.body.classList.add('drop'); });
  addEventListener('dragleave', e => { if (!e.relatedTarget) document.body.classList.remove('drop'); });
  addEventListener('drop', e => {
    e.preventDefault();
    document.body.classList.remove('drop');
    if (!$('room').hidden) addFiles([...e.dataTransfer.files]);
  });
  addEventListener('paste', e => {
    const l = [...e.clipboardData.files];
    if (l.length && !$('room').hidden) { e.preventDefault(); addFiles(l); }
  });

  // Odpovědi musí jít v pořadí dotazů, čtení souboru je ale asynchronní – proto fronta.
  let serving = Promise.resolve();
  const serve = want => { serving = serving.then(() => reply(want)); };
  async function reply({ sha, offset }) {
    const f = files.get(sha), used = session;
    try {
      if (!f || offset > f.size) throw new Error('soubor');
      const b = new Uint8Array(await f.slice(offset, offset + CHUNK).arrayBuffer());
      if (session === used) send(OTN.encodeChunk(sha, offset, b));
    } catch (_) { if (session === used) send(OTN.encodeFileError(sha)); }
  }

  function download(i, li) {
    if (files.has(i.sha)) return saveAs(files.get(i.sha), i.title);
    if (downloads.has(i.sha) || !session) return;
    const bar = el('progress'), parts = [], hash = new OTN.Sha256(), got = new Map();
    bar.max = i.size || 1;
    bar.value = 0;
    bar.setAttribute('aria-label', tr('Stahování'));
    li.append(bar);
    let asked = 0, received = 0, waits = 0, timer = 0;
    const ask = () => {
      while (asked < Math.max(i.size, 1) && asked - received < WINDOW * CHUNK) {
        send(OTN.encodeGetFile(i.sha, asked));
        asked += CHUNK;
      }
    };
    const done = () => { clearTimeout(timer); downloads.delete(i.sha); bar.remove(); };
    const d = {
      fail(why) { done(); if (why) toast(why); },
      chunk(f) {
        got.set(f.offset, f.data);
        for (let b; (b = got.get(received)) && (b.length || !i.size); ) {
          got.delete(received);
          parts.push(b);
          hash.update(b);
          received += b.length;
          if (!i.size) break;
        }
        bar.value = received;
        if (received < i.size) return ask();
        if (OTN.hex(hash.digest()) !== i.sha) return d.fail(tr('Soubor dorazil poškozený.'));
        done();
        saveAs(new Blob(parts, { type: 'application/octet-stream' }), i.title);
      },
      missing() {
        // Hostitel soubor sám teprve stahuje od toho, kdo ho přidal.
        if (timer) return;
        if (++waits > 60) return d.fail(tr('Soubor není dostupný.'));
        timer = setTimeout(() => { timer = 0; asked = received; got.clear(); ask(); }, 2000);
      },
    };
    downloads.set(i.sha, d);
    ask();
  }
  function saveAs(blob, name) {
    const a = el('a'), url = URL.createObjectURL(blob);
    a.href = url;
    a.download = name || 'soubor';
    document.body.append(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 60000);
  }

  $('problem').hidden = true;
  try { $('name').value = localStorage.getItem('otn-name') || ''; } catch (_) { /* soukromý režim */ }
  show(false);
  $('password').focus();
})();
