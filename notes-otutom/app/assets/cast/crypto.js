'use strict';
/*
 * Protokol otn-cast/1 pro prohlížeč (windows/spec/04-vysilani.md).
 * Stránka jde po http://IP, kde prohlížeč WebCrypto nedává, proto vlastní SHA-256, AES-GCM a P-256.
 * Shodu s Javou a C# hlídá tests/cast-vektory.js.
 */
const OTN = (() => {
  const VERSION = 1, NODE = 16, POINT = 65, CHUNK = 65536, MAX_TEXT = 200000, ROUNDS = 100000;
  const T = { HELLO: 1, OFFER: 2, CONFIRM: 3, INFO: 16, PEERS: 17, SUMMARY: 18, ITEM: 19, GET_FILE: 20,
    CHUNK: 21, FILE_ERROR: 22, PING: 23, PONG: 24, BYE: 25 };
  const utf8 = s => new TextEncoder().encode(s);
  const text = b => new TextDecoder().decode(b);
  const hex = b => Array.from(b, x => x.toString(16).padStart(2, '0')).join('');
  const unhex = s => Uint8Array.from(s.match(/../g) || [], x => parseInt(x, 16));
  const random = n => crypto.getRandomValues(new Uint8Array(n));
  const concat = (...p) => {
    const out = new Uint8Array(p.reduce((n, x) => n + x.length, 0));
    let o = 0;
    for (const x of p) { out.set(x, o); o += x.length; }
    return out;
  };
  const same = (a, b) => {
    let d = a.length ^ b.length;
    for (let i = 0; i < a.length; i++) d |= a[i] ^ b[i];
    return d === 0;
  };

  // ------------------------------------------------------------ SHA-256
  const K = new Int32Array(64), H0 = new Int32Array(8);
  for (let n = 2, i = 0; i < 64; n++) {
    let prime = true;
    for (let d = 2; d * d <= n; d++) if (n % d === 0) prime = false;
    if (!prime) continue;
    const frac = x => ((x - Math.floor(x)) * 4294967296) | 0;
    if (i < 8) H0[i] = frac(Math.sqrt(n));
    K[i++] = frac(Math.cbrt(n));
  }
  const W = new Int32Array(64);

  /** Zpracuje blok, jehož 16 slov je ve W. */
  function block(h) {
    for (let i = 16; i < 64; i++) {
      const x = W[i - 15], y = W[i - 2];
      W[i] = W[i - 16] + W[i - 7] + ((x >>> 7 | x << 25) ^ (x >>> 18 | x << 14) ^ x >>> 3)
        + ((y >>> 17 | y << 15) ^ (y >>> 19 | y << 13) ^ y >>> 10) | 0;
    }
    let a = h[0], b = h[1], c = h[2], d = h[3], e = h[4], f = h[5], g = h[6], k = h[7];
    for (let i = 0; i < 64; i++) {
      const t = k + ((e >>> 6 | e << 26) ^ (e >>> 11 | e << 21) ^ (e >>> 25 | e << 7)) + (g ^ e & (f ^ g)) + K[i] + W[i] | 0;
      const u = ((a >>> 2 | a << 30) ^ (a >>> 13 | a << 19) ^ (a >>> 22 | a << 10)) + (a & b | c & (a | b)) | 0;
      k = g; g = f; f = e; e = d + t | 0; d = c; c = b; b = a; a = t + u | 0;
    }
    h[0] += a; h[1] += b; h[2] += c; h[3] += d; h[4] += e; h[5] += f; h[6] += g; h[7] += k;
  }

  class Sha256 {
    constructor(state, length) {
      this.h = Int32Array.from(state || H0);
      this.n = length || 0;
      this.buf = new Uint8Array(64);
    }
    update(b) {
      let i = 0, at = this.n % 64;
      this.n += b.length;
      if (at) {
        const take = Math.min(64 - at, b.length);
        this.buf.set(b.subarray(0, take), at);
        i = take;
        if (at + take < 64) return this;
        this.words(this.buf, 0);
      }
      for (; i + 64 <= b.length; i += 64) this.words(b, i);
      if (i < b.length) this.buf.set(b.subarray(i), 0);
      return this;
    }
    words(b, o) {
      for (let j = 0; j < 16; j++, o += 4) W[j] = b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3];
      block(this.h);
    }
    digest() {
      const n = this.n, pad = new Uint8Array((n % 64 < 56 ? 64 : 128) - n % 64);
      pad[0] = 0x80;
      new DataView(pad.buffer).setBigUint64(pad.length - 8, BigInt(n) * 8n);
      this.update(pad);
      return be(this.h);
    }
  }
  const be = h => {
    const out = new Uint8Array(h.length * 4), v = new DataView(out.buffer);
    h.forEach((x, i) => v.setInt32(i * 4, x));
    return out;
  };
  const sha256 = b => new Sha256().update(b).digest();

  function hmacPads(key) {
    const k = new Uint8Array(64);
    k.set(key.length > 64 ? sha256(key) : key);
    return [new Sha256().update(k.map(x => x ^ 0x36)), new Sha256().update(k.map(x => x ^ 0x5c))];
  }
  function hmac(key, msg) {
    const [i, o] = hmacPads(key);
    return o.update(i.update(msg).digest()).digest();
  }
  const hkdf = (ikm, info) => hmac(hmac(new Uint8Array(32), ikm), concat(info, [1]));

  /** Pustí ke slovu stránku. setTimeout by karta v pozadí zpomalila na sekundu. */
  const pause = () => new Promise(f => {
    const c = new MessageChannel();
    c.port1.onmessage = () => { c.port1.close(); f(); };
    c.port2.postMessage(0);
  });

  /** PBKDF2 po částech, aby stránka nezamrzla; tick(0..1) hlásí průběh. */
  async function pbkdf2(password, salt, rounds, len, tick) {
    const [inner, outer] = hmacPads(password), out = new Uint8Array(Math.ceil(len / 32) * 32);
    const total = out.length / 32 * rounds, h = new Int32Array(8);
    const short = (pad, words) => {
      for (let i = 0; i < 8; i++) W[i] = words[i];
      W[8] = 0x80000000; W[15] = 768;
      for (let i = 9; i < 15; i++) W[i] = 0;
      h.set(pad.h);
      block(h);
    };
    for (let b = 0; b * 32 < out.length; b++) {
      const first = hmac(password, concat(salt, [0, 0, 0, b + 1])), v = new DataView(first.buffer);
      const u = new Int32Array(8);
      for (let i = 0; i < 8; i++) u[i] = v.getInt32(i * 4);
      const t = Int32Array.from(u);
      for (let r = 1; r < rounds; r++) {
        short(inner, u);
        u.set(h);
        short(outer, u);
        u.set(h);
        for (let i = 0; i < 8; i++) t[i] ^= u[i];
        if (r % 4000 === 0 && tick) { tick((b * rounds + r) / total); await pause(); }
      }
      out.set(be(t), b * 32);
    }
    return out.subarray(0, len);
  }

  // ------------------------------------------------------------ AES-256-GCM
  const S = new Uint8Array(256), TE = [0, 1, 2, 3].map(() => new Int32Array(256));
  (() => {
    let p = 1, q = 1;
    do {
      p = (p ^ p << 1 ^ (p & 0x80 ? 0x11b : 0)) & 0xff;
      q ^= q << 1; q ^= q << 2; q ^= q << 4; q &= 0xff;
      if (q & 0x80) q ^= 0x09;
      const x = q ^ (q << 1 | q >> 7) ^ (q << 2 | q >> 6) ^ (q << 3 | q >> 5) ^ (q << 4 | q >> 4);
      S[p] = (x ^ 0x63) & 0xff;
    } while (p !== 1);
    S[0] = 0x63;
    for (let i = 0; i < 256; i++) {
      const s = S[i], d = (s << 1 ^ (s & 0x80 ? 0x11b : 0)) & 0xff, w = d << 24 | s << 16 | s << 8 | s ^ d;
      for (let j = 0; j < 4; j++) TE[j][i] = j ? w >>> 8 * j | w << 32 - 8 * j : w;
    }
  })();
  const T0 = TE[0], T1 = TE[1], T2 = TE[2], T3 = TE[3];
  const REDUCE = new Int32Array(256);
  for (let i = 0; i < 256; i++) {
    let r = 0;
    for (let b = 0; b < 8; b++) if (i >> b & 1) r ^= 0xe1000000 >>> 7 - b;
    REDUCE[i] = r;
  }

  class Gcm {
    constructor(key) {
      const w = this.w = new Int32Array(60), v = new DataView(key.buffer, key.byteOffset, 32);
      for (let i = 0; i < 8; i++) w[i] = v.getInt32(i * 4);
      for (let i = 8, rc = 1; i < 60; i++) {
        let t = w[i - 1];
        if (i % 8 === 0) { t = this.sub(t << 8 | t >>> 24) ^ rc << 24; rc <<= 1; }
        else if (i % 8 === 4) t = this.sub(t);
        w[i] = w[i - 8] ^ t;
      }
      this.o = new Int32Array(4);
      this.aes(0, 0, 0, 0);
      // m[b] = b * H; násobky jednotlivých bitů vzniknou posunem, zbytek součtem.
      const m = this.m = new Int32Array(1024);
      let [a, b, c, d] = this.o;
      for (let i = 128; i; i >>= 1) {
        m.set([a, b, c, d], i * 4);
        const carry = d & 1;
        d = d >>> 1 | c << 31; c = c >>> 1 | b << 31; b = b >>> 1 | a << 31; a = a >>> 1 ^ (carry ? 0xe1000000 : 0);
      }
      for (let i = 2; i < 256; i <<= 1) for (let j = 1; j < i; j++) for (let k = 0; k < 4; k++) {
        m[(i + j) * 4 + k] = m[i * 4 + k] ^ m[j * 4 + k];
      }
    }
    sub(t) { return S[t >>> 24] << 24 | S[t >>> 16 & 255] << 16 | S[t >>> 8 & 255] << 8 | S[t & 255]; }
    aes(a, b, c, d) {
      const w = this.w;
      a ^= w[0]; b ^= w[1]; c ^= w[2]; d ^= w[3];
      let i = 4;
      for (; i < 56; i += 4) {
        const e = T0[a >>> 24] ^ T1[b >>> 16 & 255] ^ T2[c >>> 8 & 255] ^ T3[d & 255] ^ w[i];
        const f = T0[b >>> 24] ^ T1[c >>> 16 & 255] ^ T2[d >>> 8 & 255] ^ T3[a & 255] ^ w[i + 1];
        const g = T0[c >>> 24] ^ T1[d >>> 16 & 255] ^ T2[a >>> 8 & 255] ^ T3[b & 255] ^ w[i + 2];
        d = T0[d >>> 24] ^ T1[a >>> 16 & 255] ^ T2[b >>> 8 & 255] ^ T3[c & 255] ^ w[i + 3];
        a = e; b = f; c = g;
      }
      const o = this.o;
      o[0] = (S[a >>> 24] << 24 | S[b >>> 16 & 255] << 16 | S[c >>> 8 & 255] << 8 | S[d & 255]) ^ w[56];
      o[1] = (S[b >>> 24] << 24 | S[c >>> 16 & 255] << 16 | S[d >>> 8 & 255] << 8 | S[a & 255]) ^ w[57];
      o[2] = (S[c >>> 24] << 24 | S[d >>> 16 & 255] << 16 | S[a >>> 8 & 255] << 8 | S[b & 255]) ^ w[58];
      o[3] = (S[d >>> 24] << 24 | S[a >>> 16 & 255] << 16 | S[b >>> 8 & 255] << 8 | S[c & 255]) ^ w[59];
    }
    /** Značka pro šifrový text (bez AAD). n = pořadí zprávy. Vše v jedné smyčce kvůli rychlosti. */
    tag(data, n) {
      const m = this.m, len = data.length, y = new Uint8Array(16);
      let a = 0, b = 0, c = 0, d = 0;
      for (let i = 0; i < len + 16; i += 16) {
        if (i >= len) {
          if (i - len >= 16) break;
          d ^= len * 8;
        } else {
          let p = data, o = i;
          if (i + 16 > len) { p = y; y.set(data.subarray(i)); o = 0; }
          a ^= p[o] << 24 | p[o + 1] << 16 | p[o + 2] << 8 | p[o + 3];
          b ^= p[o + 4] << 24 | p[o + 5] << 16 | p[o + 6] << 8 | p[o + 7];
          c ^= p[o + 8] << 24 | p[o + 9] << 16 | p[o + 10] << 8 | p[o + 11];
          d ^= p[o + 12] << 24 | p[o + 13] << 16 | p[o + 14] << 8 | p[o + 15];
        }
        let x = (d & 255) << 2, e = m[x], f = m[x + 1], g = m[x + 2], h = m[x + 3];
        for (let j = 14; j >= 0; j--) {
          const w = j > 11 ? d : j > 7 ? c : j > 3 ? b : a, r = REDUCE[h & 255];
          x = (w >>> 24 - ((j & 3) << 3) & 255) << 2;
          h = (h >>> 8 | g << 24) ^ m[x + 3];
          g = (g >>> 8 | f << 24) ^ m[x + 2];
          f = (f >>> 8 | e << 24) ^ m[x + 1];
          e = e >>> 8 ^ r ^ m[x];
        }
        a = e; b = f; c = g; d = h;
      }
      this.aes(0, n / 4294967296 | 0, n | 0, 1);
      const o = this.o;
      return be([a ^ o[0], b ^ o[1], c ^ o[2], d ^ o[3]]);
    }
    /** Šifra v režimu čítače; stejná pro oba směry. Kola AES jsou rozepsaná tady kvůli rychlosti. */
    ctr(src, n, out) {
      const w = this.w, t0 = T0, t1 = T1, t2 = T2, t3 = T3, sb = S, len = src.length, whole = len - len % 16;
      const a0 = w[0], b0 = n / 4294967296 ^ w[1], c0 = n ^ w[2], d0 = w[3];
      for (let i = 0, count = 2; i < whole; i += 16, count++) {
        let a = a0, b = b0, c = c0, d = count ^ d0;
        for (let k = 4; k < 56; k += 4) {
          const e = t0[a >>> 24] ^ t1[b >>> 16 & 255] ^ t2[c >>> 8 & 255] ^ t3[d & 255] ^ w[k];
          const f = t0[b >>> 24] ^ t1[c >>> 16 & 255] ^ t2[d >>> 8 & 255] ^ t3[a & 255] ^ w[k + 1];
          const g = t0[c >>> 24] ^ t1[d >>> 16 & 255] ^ t2[a >>> 8 & 255] ^ t3[b & 255] ^ w[k + 2];
          d = t0[d >>> 24] ^ t1[a >>> 16 & 255] ^ t2[b >>> 8 & 255] ^ t3[c & 255] ^ w[k + 3];
          a = e; b = f; c = g;
        }
        const e = w[56], f = w[57], g = w[58], h = w[59];
        out[i] = src[i] ^ sb[a >>> 24] ^ e >>> 24;
        out[i + 1] = src[i + 1] ^ sb[b >>> 16 & 255] ^ e >>> 16;
        out[i + 2] = src[i + 2] ^ sb[c >>> 8 & 255] ^ e >>> 8;
        out[i + 3] = src[i + 3] ^ sb[d & 255] ^ e;
        out[i + 4] = src[i + 4] ^ sb[b >>> 24] ^ f >>> 24;
        out[i + 5] = src[i + 5] ^ sb[c >>> 16 & 255] ^ f >>> 16;
        out[i + 6] = src[i + 6] ^ sb[d >>> 8 & 255] ^ f >>> 8;
        out[i + 7] = src[i + 7] ^ sb[a & 255] ^ f;
        out[i + 8] = src[i + 8] ^ sb[c >>> 24] ^ g >>> 24;
        out[i + 9] = src[i + 9] ^ sb[d >>> 16 & 255] ^ g >>> 16;
        out[i + 10] = src[i + 10] ^ sb[a >>> 8 & 255] ^ g >>> 8;
        out[i + 11] = src[i + 11] ^ sb[b & 255] ^ g;
        out[i + 12] = src[i + 12] ^ sb[d >>> 24] ^ h >>> 24;
        out[i + 13] = src[i + 13] ^ sb[a >>> 16 & 255] ^ h >>> 16;
        out[i + 14] = src[i + 14] ^ sb[b >>> 8 & 255] ^ h >>> 8;
        out[i + 15] = src[i + 15] ^ sb[c & 255] ^ h;
      }
      if (whole < len) {
        this.aes(0, n / 4294967296 | 0, n | 0, whole / 16 + 2);
        for (let i = whole; i < len; i++) out[i] = src[i] ^ this.o[i - whole >> 2] >>> 24 - 8 * (i & 3);
      }
    }
    seal(plain, n) {
      const out = new Uint8Array(plain.length + 16), body = out.subarray(0, plain.length);
      this.ctr(plain, n, body);
      out.set(this.tag(body, n), plain.length);
      return out;
    }
    open(frame, n) {
      const body = frame.subarray(0, frame.length - 16);
      if (frame.length < 16 || !same(this.tag(body, n), frame.subarray(frame.length - 16))) throw new Error('porušená zpráva');
      const out = new Uint8Array(body.length);
      this.ctr(body, n, out);
      return out;
    }
  }

  // ------------------------------------------------------------ P-256 a SPAKE2
  const P = 0xffffffff00000001000000000000000000000000ffffffffffffffffffffffffn;
  const N = 0xffffffff00000000ffffffffffffffffbce6faada7179e84f3b9cac2fc632551n;
  const B = 0x5ac635d8aa3a93e7b3ebbd55769886bc651d06b0cc53b0f63bce3c3e27d2604bn;
  const mod = (x, m = P) => { const r = x % m; return r < 0n ? r + m : r; };
  const inv = a => {
    let [x, y, u, v] = [mod(a), P, 1n, 0n];
    while (x) { const q = y / x; [y, x, v, u] = [x, y - q * x, u, v - q * u]; }
    return mod(v);
  };
  const rhs = x => mod((x * x - 3n) * x + B);
  const toBig = b => BigInt('0x' + (hex(b) || '0'));
  const fromBig = x => unhex(x.toString(16).padStart(64, '0'));
  const decompress = (odd, x) => {
    let r = 1n, b = rhs(x);
    for (let e = P + 1n >> 2n; e; e >>= 1n) { if (e & 1n) r = r * b % P; b = b * b % P; }
    return [x, (r & 1n) === odd ? r : P - r];
  };
  const G = [0x6b17d1f2e12c4247f8bce6e563a440f277037d812deb33a0f4a13945d898c296n,
    0x4fe342e2fe1a7f9b8ee7eb4a7c0f9e162bce33576b315ececbb6406837bf51f5n];
  const PM = decompress(0n, 0x886e2f97ace46e55ba9dd7242579f2993b64e16ef3dcab95afd497333d8fa12fn);
  const PN = decompress(1n, 0xd8bbd6c639c62937b04d997f38c3770719c629d7014d49a24b4f98baa1292b49n);

  const dbl = p => {
    if (!p || !p[1]) return null;
    const [x, y, z] = p, zz = z * z % P, yy = y * y % P, s = 4n * x * yy % P, m = 3n * (x - zz) * (x + zz) % P;
    const x3 = mod(m * m - 2n * s);
    return [x3, mod(m * (s - x3) - 8n * yy * yy), mod(2n * y * z)];
  };
  const add = (p, q) => {
    if (!p) return [q[0], q[1], 1n];
    const [x, y, z] = p, zz = z * z % P, h = mod(q[0] * zz - x), r = mod(q[1] * zz % P * z - y);
    if (!h) return r ? null : dbl(p);
    const hh = h * h % P, hhh = hh * h % P, v = x * hh % P, x3 = mod(r * r - hhh - 2n * v);
    return [x3, mod(r * (v - x3) - y * hhh), z * h % P];
  };
  const affine = p => {
    if (!p) throw new Error('neplatný bod');
    const i = inv(p[2]), ii = i * i % P;
    return [p[0] * ii % P, p[1] * ii % P * i % P];
  };
  const mul = (p, k) => {
    let r = null;
    for (let i = k.toString(2), j = 0; j < i.length; j++) {
      r = dbl(r);
      if (i[j] === '1') r = add(r, p);
    }
    return affine(r);
  };
  const encode = p => concat([4], fromBig(p[0]), fromBig(p[1]));
  const decode = b => {
    const x = toBig(b.subarray(1, 33)), y = toBig(b.subarray(33, 65));
    if (b.length !== POINT || b[0] !== 4 || x >= P || y >= P || y * y % P !== rhs(x)) throw new Error('neplatný bod');
    return [x, y];
  };

  const normalize = s => s.replace(/^[ \t\r\n]+|[ \t\r\n]+$/g, '').normalize('NFC');
  const passwordOk = s => [...normalize(s)].length >= 6;

  /** Tajemství kanálu; počítá se jednou při přihlášení. */
  async function secret(password, tick) {
    const dk = await pbkdf2(utf8(normalize(password)), utf8('otn-cast/1/kanal'), ROUNDS, 40, tick);
    const w = toBig(dk) % N;
    return { w: fromBig(w), wM: mul(PM, w), wN: mul(PN, w) };
  }

  /** Připojující se strana (A). */
  class Client {
    constructor(sec, id, role = 1, x) {
      this.sec = sec; this.id = id; this.role = role;
      do { this.x = x ? toBig(x) : toBig(random(32)); } while (!this.x || this.x >= N);
      this.pA = encode(affine(add([...mul(G, this.x), 1n], sec.wM)));
    }
    hello() { return concat([T.HELLO, VERSION], this.id, [this.role], this.pA); }
    /** Vrátí spojení, nebo null, když heslo nesedí s žádným kanálem. */
    onOffer(msg) {
      const r = new Reader(msg, T.OFFER);
      if (r.u8() !== VERSION) throw new Error('jiná verze protokolu');
      const peer = r.raw(NODE), count = r.u8();
      if (count < 1 || count > 4 || same(peer, this.id)) throw new Error('nabídka kanálů');
      let found = null;
      for (let i = 0; i < count; i++) {
        const pB = r.raw(POINT), cB = r.raw(32);
        if (found) continue;
        const k = this.keys(peer, pB);
        if (same(k.cB, cB)) found = new Session(k.ke, concat([T.CONFIRM, i], k.cA), peer);
      }
      r.end();
      return found;
    }
    keys(peer, pB) {
      const [nx, ny] = this.sec.wN;
      const k = mul(affine(add([...decode(pB), 1n], [nx, P - ny])), this.x);
      const tt = concat(...[this.id, peer, this.pA, pB, encode(k), this.sec.w]
        .flatMap(b => [Uint8Array.of(b.length, 0, 0, 0, 0, 0, 0, 0), b]));
      const h = sha256(tt), kc = hkdf(h.subarray(16), concat(utf8('ConfirmationKeysotn-cast/1'), [this.role]));
      return { ke: h.slice(0, 16), cA: hmac(kc.subarray(0, 16), tt), cB: hmac(kc.subarray(16), tt) };
    }
  }

  class Session {
    constructor(ke, confirm, peer) {
      this.confirm = confirm; this.peer = peer;
      this.tx = new Gcm(hkdf(ke, utf8('otn-cast/1 A>B')));
      this.rx = new Gcm(hkdf(ke, utf8('otn-cast/1 B>A')));
      this.sent = this.received = 0;
    }
    seal(b) { return this.tx.seal(b, this.sent++); }
    open(b) { const p = this.rx.open(b, this.received); this.received++; return p; }
  }

  // ------------------------------------------------------------ zprávy
  class Reader {
    constructor(b, type) {
      this.b = b; this.o = 0;
      this.v = new DataView(b.buffer, b.byteOffset, b.length);
      if (this.u8() !== type) throw new Error('typ zprávy');
    }
    raw(n) {
      if (n < 0 || this.o + n > this.b.length) throw new Error('krátká zpráva');
      this.o += n;
      return this.b.slice(this.o - n, this.o);
    }
    u8() { return this.raw(1)[0]; }
    u16() { this.raw(2); return this.v.getUint16(this.o - 2); }
    i32() { this.raw(4); return this.v.getInt32(this.o - 4); }
    num() {
      this.raw(8);
      const n = Number(this.v.getBigInt64(this.o - 8));
      if (n < 0 || n > Number.MAX_SAFE_INTEGER) throw new Error('číslo mimo rozsah');
      return n;
    }
    str() { return text(this.raw(this.u8())); }
    lstr() { const n = this.i32(); if (n > MAX_TEXT * 3) throw new Error('dlouhý text'); return text(this.raw(n)); }
    end() { if (this.o !== this.b.length) throw new Error('přebytek dat'); }
  }
  const u16 = n => [n >> 8 & 255, n & 255];
  const i32 = n => [n >> 24 & 255, n >> 16 & 255, n >> 8 & 255, n & 255];
  const i64 = n => [...i32(Math.floor(n / 4294967296)), ...i32(n | 0)];
  /** Zkrátí na max znaků a 255 bajtů, nikdy uprostřed znaku. */
  const str = (s, max) => {
    let out = '', bytes = 0;
    for (const c of s) {
      const n = utf8(c).length;
      if (out.length + c.length > max || bytes + n > Math.min(max, 255)) break;
      out += c; bytes += n;
    }
    return [bytes, ...utf8(out)];
  };

  const encodeInfo = (name, platform, port) =>
    Uint8Array.from([T.INFO, ...str(name, 64), ...str(platform, 64), ...u16(port)]);
  function decodeInfo(b) {
    const r = new Reader(b, T.INFO), v = { name: r.str(), platform: r.str(), port: r.u16() };
    r.end();
    return v;
  }
  function decodePeers(b) {
    const r = new Reader(b, T.PEERS), out = [];
    for (let n = r.u16(); n; n--) {
      const p = { id: hex(r.raw(NODE)), name: r.str(), addresses: [] };
      for (let a = r.u8(); a; a--) p.addresses.push(r.str());
      p.ble = r.str(); p.age = r.i32();
      out.push(p);
    }
    r.end();
    return out;
  }
  const encodeSummary = items => concat([T.SUMMARY], u16(items.length),
    ...items.flatMap(i => [unhex(i.id), i64(i.version), unhex(i.writer)]));
  function decodeSummary(b) {
    const r = new Reader(b, T.SUMMARY), out = [];
    for (let n = r.u16(); n; n--) out.push({ id: hex(r.raw(NODE)), version: r.num(), writer: hex(r.raw(NODE)) });
    r.end();
    return out;
  }
  function encodeItem(i) {
    const head = [Uint8Array.of(T.ITEM), unhex(i.id), [i.kind, i.deleted ? 1 : 0], i64(i.version), unhex(i.writer),
      i64(i.time), str(i.author, 64)];
    if (i.deleted) return concat(...head);
    const body = utf8(i.text.slice(0, MAX_TEXT));
    const file = i.kind === 3 ? [unhex(i.sha), i64(i.size), str(i.mime, 64)] : [];
    return concat(...head, str(i.title, 200), i32(body.length), body, ...file);
  }
  function decodeItem(b) {
    const r = new Reader(b, T.ITEM);
    const i = { id: hex(r.raw(NODE)), kind: r.u8(), deleted: r.u8() === 1, version: r.num(), writer: hex(r.raw(NODE)),
      time: r.num(), author: r.str(), title: '', text: '' };
    if (i.kind < 1 || i.kind > 3) throw new Error('druh položky');
    if (!i.deleted) {
      i.title = r.str(); i.text = r.lstr();
      if (i.kind === 3) { i.sha = hex(r.raw(32)); i.size = r.num(); i.mime = r.str(); }
    }
    r.end();
    return i;
  }
  const encodeGetFile = (sha, offset) => concat([T.GET_FILE], unhex(sha), i64(offset));
  const encodeChunk = (sha, offset, data) => concat([T.CHUNK], unhex(sha), i64(offset), i32(data.length), data);
  function decodeFile(b, type) {
    const r = new Reader(b, type), v = { sha: hex(r.raw(32)) };
    if (type !== T.FILE_ERROR) v.offset = r.num();
    if (type === T.CHUNK) v.data = r.raw(r.i32());
    r.end();
    return v;
  }
  const encodeFileError = sha => concat([T.FILE_ERROR], unhex(sha));
  const newer = (a, b) => a.version !== b.version ? a.version > b.version : a.writer > b.writer;

  return { T, CHUNK, MAX_TEXT, utf8, hex, unhex, random, sha256, Sha256, Gcm, secret, passwordOk, Client, newer,
    encodeInfo, decodeInfo, decodePeers, encodeSummary, decodeSummary, encodeItem, decodeItem,
    encodeGetFile, encodeChunk, decodeFile, encodeFileError };
})();
