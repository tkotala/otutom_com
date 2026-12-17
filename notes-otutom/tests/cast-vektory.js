// Webový klient proti vektorům z Javy a proti šifrám Node. Spuštění: node tests/cast-vektory.js
'use strict';
const fs = require('fs'), path = require('path'), vm = require('vm'), nodeCrypto = require('crypto'), assert = require('assert');
const root = path.join(__dirname, '..');
vm.runInThisContext(fs.readFileSync(path.join(root, 'app/assets/cast/crypto.js'), 'utf8') + ';globalThis.OTN = OTN;');
const V = JSON.parse(fs.readFileSync(path.join(root, 'windows/vectors/cast-vectors.json'), 'utf8'));
const { hex, unhex, T } = OTN;

(async () => {
  for (const n of [0, 1, 55, 56, 63, 64, 65, 1000]) {
    const b = OTN.random(n);
    assert.equal(hex(OTN.sha256(b)), nodeCrypto.createHash('sha256').update(b).digest('hex'), 'sha256 ' + n);
    const key = OTN.random(32), seq = n * 4294967297, iv = Buffer.alloc(12);
    iv.writeBigUInt64BE(BigInt(seq), 4);
    const c = nodeCrypto.createCipheriv('aes-256-gcm', key, iv);
    const want = Buffer.concat([c.update(b), c.final(), c.getAuthTag()]).toString('hex');
    const g = new OTN.Gcm(key), sealed = g.seal(b, seq);
    assert.equal(hex(sealed), want, 'gcm ' + n);
    assert.equal(hex(g.open(sealed, seq)), hex(b));
    sealed[n >> 1] ^= 1;
    assert.throws(() => g.open(sealed, seq), 'porušený rámec ' + n);
  }
  const s = new OTN.Sha256(), all = OTN.random(5000);
  for (let o = 0, n = 1; o < all.length; o += n, n = n * 3 % 197) s.update(all.subarray(o, o + n));
  assert.equal(hex(s.digest()), hex(OTN.sha256(all)), 'sha256 po částech');

  const secrets = {};
  for (const p of V.passwords) {
    secrets[p.password] = await OTN.secret(p.password);
    assert.equal(hex(secrets[p.password].w), p.w, 'heslo ' + p.password);
  }
  for (const h of V.handshakes) {
    let matched = 0;
    for (const [pw, sec] of Object.entries(secrets)) {
      const c = new OTN.Client(sec, unhex(h.idA), h.role, unhex(h.x)), session = c.onOffer(unhex(h.offer));
      if (hex(c.hello()) !== h.hello) { assert(!session, 'cizí heslo prošlo: ' + pw); continue; }
      assert.equal(hex(session.confirm), h.confirm, 'confirm');
      assert(h.framesAB.length && h.framesBA.length);
      const own = new OTN.Client(sec, unhex(h.idA), h.role, unhex(h.x)).onOffer(unhex(h.offer));
      [own.tx, own.rx] = [own.rx, own.tx];
      for (const f of h.framesAB) assert.equal(hex(session.seal(own.open(unhex(f)))), f, 'A>B');
      for (const f of h.framesBA) assert.equal(hex(own.seal(session.open(unhex(f)))), f, 'B>A');
      matched++;
    }
    assert(matched > 0, 'žádné heslo nesedělo');
  }
  const seen = {};
  for (const m of V.messages) {
    const b = unhex(m.hex);
    let out = m.hex;
    if (m.type === 'info') { const i = OTN.decodeInfo(b); out = hex(OTN.encodeInfo(i.name, i.platform, i.port)); }
    else if (m.type === 'peers') assert.equal(OTN.decodePeers(b).length, b[1] << 8 | b[2]);
    else if (m.type === 'summary') out = hex(OTN.encodeSummary(OTN.decodeSummary(b)));
    else if (m.type === 'item') out = hex(OTN.encodeItem(OTN.decodeItem(b)));
    else if (m.type === 'getFile') { const f = OTN.decodeFile(b, T.GET_FILE); out = hex(OTN.encodeGetFile(f.sha, f.offset)); }
    else if (m.type === 'chunk') { const f = OTN.decodeFile(b, T.CHUNK); out = hex(OTN.encodeChunk(f.sha, f.offset, f.data)); }
    else if (m.type === 'fileError') out = hex(OTN.encodeFileError(OTN.decodeFile(b, T.FILE_ERROR).sha));
    else if (m.type !== 'beacon') assert.fail('neznámá zpráva ' + m.type);
    assert.equal(out, m.hex, m.type);
    if (m.type !== 'beacon') assert.throws(() => {
      const t = { info: OTN.decodeInfo, peers: OTN.decodePeers, summary: OTN.decodeSummary, item: OTN.decodeItem }[m.type];
      if (t) t(b.slice(0, -1)); else OTN.decodeFile(b.slice(0, -1), b[0]);
    }, 'zkrácená zpráva ' + m.type);
    seen[m.type] = 1;
  }
  assert.equal(Object.keys(seen).length, 8, 'druhy zpráv');
  const big = new Uint8Array(nodeCrypto.randomBytes(8 << 20)), g = new OTN.Gcm(OTN.random(32));
  const speed = f => { const t = performance.now(); f(); return (8000 / (performance.now() - t)).toFixed(0) + ' MB/s'; };
  console.log('cast-vektory OK; GCM', speed(() => g.seal(big, 1)), 'SHA-256', speed(() => OTN.sha256(big)));
})().catch(e => { console.error(e); process.exit(1); });
