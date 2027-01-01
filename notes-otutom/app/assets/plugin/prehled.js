// Sekce Doplňky (od 0.9.40): záznamy ze všech zapnutých doplňků podle štítků a podle biblických veršů a seznam doplňků.
// Je součástí aplikace a běží jako doplněk (stejné obrazovky na Androidu i ve Windows). Data čte aplikace (notes.overview), nic v nich nemění.
// Které kolekce se vypisují, říká doplnek.json doplňku u kolekce polem `vypis`:
//   text: [pole s textem], cas: pole s datem, nadpis: pole s nadpisem, odkazy: {pole: kolekce} = záznam patří k jinému (jeho první text je nadpis),
//   stitkyZ: pole z odkazů, od kterého záznam přebírá štítky, misto: true = text může začínat celou kapitolou („Eze 44 …“), jenOdkaz: true = sám se nevypisuje.
'use strict';
const O = notes.overview, UI = notes.ui, L = notes.local;
const NARAZ = 40, DLOUHY = 400;
const dve = (n) => (n < 10 ? '0' : '') + n;
// Texty v tr('…') před spuštěním překládá aplikace (Lang.js). Názvy biblických knih zůstávají česky, podle nich se verše poznávají.
const tr = (s, ...a) => s.replace(/\{(\d)\}/g, (m, i) => (i < a.length ? a[i] : m));
const zaznamu = (n) => tr('Záznamy: {0}', n), zminek = (n) => tr('Zmínky: {0}', n);
const drobne = (text) => ({ typ: 'text', styl: 'drobny', barva: 'tlumena', text: text });

// ------------------------------------------------------------------ biblická místa (shodně s doplňky Čtení Bible a JW Library)
/** Název, zkratka a počty veršů v kapitolách (nwt13). */
const KNIHY = [
  ['1. Mojžíšova', '1Mo', [31,25,24,26,32,22,24,22,29,32,32,20,18,24,21,16,27,33,38,18,34,24,20,67,34,35,46,22,35,43,55,32,20,31,29,43,36,30,23,23,57,38,34,34,28,34,31,22,33,26]],
  ['2. Mojžíšova', '2Mo', [22,25,22,31,23,30,25,32,35,29,10,51,22,31,27,36,16,27,25,26,36,31,33,18,40,37,21,43,46,38,18,35,23,35,35,38,29,31,43,38]],
  ['3. Mojžíšova', '3Mo', [17,16,17,35,19,30,38,36,24,20,47,8,59,57,33,34,16,30,37,27,24,33,44,23,55,46,34]],
  ['4. Mojžíšova', '4Mo', [54,34,51,49,31,27,89,26,23,36,35,16,33,45,41,50,13,32,22,29,35,41,30,25,18,65,23,31,40,16,54,42,56,29,34,13]],
  ['5. Mojžíšova', '5Mo', [46,37,29,49,33,25,26,20,29,22,32,32,18,29,23,22,20,22,21,20,23,30,25,22,19,19,26,68,29,20,30,52,29,12]],
  ['Jozue', 'Joz', [18,24,17,24,15,27,26,35,27,43,23,24,33,15,63,10,18,28,51,9,45,34,16,33]],
  ['Soudci', 'Sd', [36,23,31,24,31,40,25,35,57,18,40,15,25,20,20,31,13,31,30,48,25]],
  ['Rut', 'Rut', [22,23,18,22]],
  ['1. Samuelova', '1Sa', [28,36,21,22,12,21,17,22,27,27,15,25,23,52,35,23,58,30,24,42,15,23,29,22,44,25,12,25,11,31,13]],
  ['2. Samuelova', '2Sa', [27,32,39,12,25,23,29,18,13,19,27,31,39,33,37,23,29,33,43,26,22,51,39,25]],
  ['1. Královská', '1Kr', [53,46,28,34,18,38,51,66,28,29,43,33,34,31,34,34,24,46,21,43,29,53]],
  ['2. Královská', '2Kr', [18,25,27,44,27,33,20,29,37,36,21,21,25,29,38,20,41,37,37,21,26,20,37,20,30]],
  ['1. Paralipomenon', '1Pa', [54,55,24,43,26,81,40,40,44,14,47,40,14,17,29,43,27,17,19,8,30,19,32,31,31,32,34,21,30]],
  ['2. Paralipomenon', '2Pa', [17,18,17,22,14,42,22,18,31,19,23,16,22,15,19,14,19,34,11,37,20,12,21,27,28,23,9,27,36,27,21,33,25,33,27,23]],
  ['Ezra', 'Ezr', [11,70,13,24,17,22,28,36,15,44]],
  ['Nehemjáš', 'Ne', [11,20,32,23,19,19,73,18,38,39,36,47,31]],
  ['Ester', 'Es', [22,23,15,17,14,14,10,17,32,3]],
  ['Job', 'Job', [22,13,26,21,27,30,21,22,35,22,20,25,28,22,35,22,16,21,29,29,34,30,17,25,6,14,23,28,25,31,40,22,33,37,16,33,24,41,30,24,34,17]],
  ['Žalmy', 'Ža', [6,12,8,8,12,10,17,9,20,18,7,8,6,7,5,11,15,50,14,9,13,31,6,10,22,12,14,9,11,12,24,11,22,22,28,12,40,22,13,17,13,11,5,26,17,11,9,14,20,23,19,9,6,7,23,13,11,11,17,12,8,12,11,10,13,20,7,35,36,5,24,20,28,23,10,12,20,72,13,19,16,8,18,12,13,17,7,18,52,17,16,15,5,23,11,13,12,9,9,5,8,28,22,35,45,48,43,13,31,7,10,10,9,8,18,19,2,29,176,7,8,9,4,8,5,6,5,6,8,8,3,18,3,3,21,26,9,8,24,13,10,7,12,15,21,10,20,14,9,6]],
  ['Přísloví', 'Př', [33,22,35,27,23,35,27,36,18,32,31,28,25,35,33,33,28,24,29,30,31,29,35,34,28,28,27,28,27,33,31]],
  ['Kazatel', 'Ka', [18,26,22,16,20,12,29,17,18,20,10,14]],
  ['Šalomounova píseň', 'Pís', [17,17,11,16,16,13,13,14]],
  ['Izajáš', 'Iz', [31,22,26,6,30,13,25,22,21,34,16,6,22,32,9,14,14,7,25,6,17,25,18,23,12,21,13,29,24,33,9,20,24,17,10,22,38,22,8,31,29,25,28,28,25,13,15,22,26,11,23,15,12,17,13,12,21,14,21,22,11,12,19,12,25,24]],
  ['Jeremjáš', 'Jer', [19,37,25,31,31,30,34,22,26,25,23,17,27,22,21,21,27,23,15,18,14,30,40,10,38,24,22,17,32,24,40,44,26,22,19,32,21,28,18,16,18,22,13,30,5,28,7,47,39,46,64,34]],
  ['Nářky', 'Ná', [22,22,66,22,22]],
  ['Ezekiel', 'Eze', [28,10,27,17,17,14,27,18,11,22,25,28,23,23,8,63,24,32,14,49,32,31,49,27,17,21,36,26,21,26,18,32,33,31,15,38,28,23,29,49,26,20,27,31,25,24,23,35]],
  ['Daniel', 'Da', [21,49,30,37,31,28,28,27,27,21,45,13]],
  ['Ozeáš', 'Oz', [11,23,5,19,15,11,16,14,17,15,12,14,16,9]],
  ['Joel', 'Joe', [20,32,21]],
  ['Amos', 'Am', [15,16,15,13,27,14,17,14,15]],
  ['Obadjáš', 'Ob', [21]],
  ['Jonáš', 'Jon', [17,10,10,11]],
  ['Micheáš', 'Mi', [16,13,12,13,15,16,20]],
  ['Nahum', 'Na', [15,13,19]],
  ['Habakuk', 'Hab', [17,20,19]],
  ['Sefanjáš', 'Sef', [18,15,20]],
  ['Ageus', 'Ag', [15,23]],
  ['Zecharjáš', 'Ze', [21,13,10,14,11,15,14,23,17,12,17,14,9,21]],
  ['Malachiáš', 'Mal', [14,17,18,6]],
  ['Matouš', 'Mt', [25,23,17,25,48,34,29,34,38,42,30,50,58,36,39,28,27,35,30,34,46,46,39,51,46,75,66,20]],
  ['Marek', 'Mr', [45,28,35,41,43,56,37,38,50,52,33,44,37,72,47,8]],
  ['Lukáš', 'Lk', [80,52,38,44,39,49,50,56,62,42,54,59,35,35,32,31,37,43,48,47,38,71,56,53]],
  ['Jan', 'Jan', [51,25,36,54,47,71,52,59,41,42,57,50,38,31,27,33,26,40,42,31,25]],
  ['Skutky', 'Sk', [26,47,26,37,42,15,60,40,43,48,30,25,52,28,41,40,34,28,41,38,40,30,35,27,27,32,44,31]],
  ['Římanům', 'Ří', [32,29,31,25,21,23,25,39,33,21,36,21,14,23,33,27]],
  ['1. Korinťanům', '1Ko', [31,16,23,21,13,20,40,13,27,33,34,31,13,40,58,24]],
  ['2. Korinťanům', '2Ko', [24,17,18,18,21,18,16,24,15,18,33,21,14]],
  ['Galaťanům', 'Ga', [24,21,29,31,26,18]],
  ['Efezanům', 'Ef', [23,22,21,32,33,24]],
  ['Filipanům', 'Flp', [30,30,21,23]],
  ['Kolosanům', 'Kol', [29,23,25,18]],
  ['1. Tesaloničanům', '1Te', [10,20,13,18,28]],
  ['2. Tesaloničanům', '2Te', [12,17,18]],
  ['1. Timoteovi', '1Ti', [20,15,16,16,25,21]],
  ['2. Timoteovi', '2Ti', [18,26,17,22]],
  ['Titovi', 'Tit', [16,15,15]],
  ['Filemonovi', 'Flm', [25]],
  ['Hebrejcům', 'Heb', [14,18,19,16,14,20,28,13,28,39,40,29,25]],
  ['Jakub', 'Jk', [27,26,18,17,20]],
  ['1. Petra', '1Pe', [25,25,22,19,14]],
  ['2. Petra', '2Pe', [21,22,18]],
  ['1. Jana', '1Ja', [10,29,24,21,21]],
  ['2. Jana', '2Ja', [13]],
  ['3. Jana', '3Ja', [14]],
  ['Juda', 'Juda', [25]],
  ['Zjevení', 'Zj', [20,29,22,11,14,17,17,13,21,11,19,17,18,20,8,21,18,24,21,15,27,21]]
];

const versu = (kniha, kapitola) => KNIHY[kniha - 1][2][kapitola - 1];
const plati = (kniha, kapitola) => !!KNIHY[kniha - 1] && kapitola >= 1 && kapitola <= KNIHY[kniha - 1][2].length;
const bezZnamenek = (t) => t.toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/[\s.]/g, '');
const JMENA = KNIHY.map((k) => [bezZnamenek(k[1]), bezZnamenek(k[0])]);
/** Zkratka, název, nebo jednoznačný začátek názvu; 0 = neznámá kniha. */
function kniha(t) {
  const h = bezZnamenek(t), presne = JMENA.findIndex((j) => j[0] === h || j[1] === h);
  if (presne >= 0) return presne + 1;
  const zacatek = JMENA.map((j, i) => (h.length > 1 && j[1].indexOf(h) === 0 ? i + 1 : 0)).filter(Boolean);
  return zacatek.length === 1 ? zacatek[0] : 0;
}

/** „1Mo 24:8“, „Eze 44“, „Mt 5:3-12“ nebo „Mt 5:43–6:2“ na začátku zprávy. Vrací místo a zbytek textu, {chyba}, nebo null. */
function rozbor(zprava) {
  const m = /^\s*(?:📖\s*)?([1-5]?\.?\s*[^\W\d_]+\.?(?:\s+pisen)?)\s*(\d{1,3})(?:(?:\s*:\s*|,)(\d{1,3})(?:\s*[-–—]\s*(?:(\d{1,3})\s*:\s*)?(\d{1,3}))?((?:\s*,\s*\d{1,3}(?:\s*[-–—]\s*\d{1,3})?)*))?(?![\d:])[ \t]*/i.exec(zprava.replace(/[À-ž]/g, (z) => z.normalize('NFD').charAt(0)));
  if (!m) return null;
  const k = kniha(m[1]);
  if (!k) return null;
  const r = { kniha: k, kapitola: +m[2], od: m[3] ? +m[3] : 0, doKapitola: +(m[4] || m[2]), po: +(m[5] || m[3] || 0), text: zprava.slice(m[0].length).replace(/^\s*\n/, '').trim(),
    // Další verše za čárkou („Eze 34:1, 2“, „1Mo 1:6, 10–12“) patří do kapitoly, kde pasáž končí.
    dalsi: (m[6] || '').split(',').filter((x) => x.trim()).map((x) => { const v = x.split(/[-–—]/).map((y) => +y.trim()); return [v[0], v[1] || v[0]]; }) };
  // Knihy s jedinou kapitolou se uvádějí i bez ní: „Juda 5“.
  if (KNIHY[k - 1][2].length === 1 && !r.od && r.kapitola > 1) { r.od = r.po = r.kapitola; r.kapitola = r.doKapitola = 1; }
  const n = KNIHY[k - 1][1];
  if (!plati(k, r.kapitola) || !plati(k, r.doKapitola)) return { chyba: n + ' má kapitoly 1 až ' + KNIHY[k - 1][2].length };
  for (const x of r.od || m[3] ? [[r.kapitola, r.od], [r.doKapitola, r.po]] : []) if (x[1] < 1 || x[1] > versu(k, x[0])) return { chyba: n + ' ' + x[0] + ' má verše 1 až ' + versu(k, x[0]) };
  if (r.doKapitola < r.kapitola || (r.doKapitola === r.kapitola && r.po < r.od)) return { chyba: 'Konec pasáže je před začátkem' };
  for (const x of r.dalsi) {
    if (x[0] < 1 || x[1] > versu(k, r.doKapitola)) return { chyba: n + ' ' + r.doKapitola + ' má verše 1 až ' + versu(k, r.doKapitola) };
    if (x[1] < x[0]) return { chyba: 'Konec pasáže je před začátkem' };
  }
  return r;
}

function mistoText(r) {
  return KNIHY[r.kniha - 1][1] + ' ' + r.kapitola + (r.od ? ':' + r.od + (r.doKapitola !== r.kapitola ? '–' + r.doKapitola + ':' + r.po : r.po !== r.od ? '–' + r.po : '') : '')
    + (r.dalsi || []).map((x) => ', ' + x[0] + (x[1] !== x[0] ? '–' + x[1] : '')).join('');
}
function adresa(r) {
  const bod = (k, v) => dve(r.kniha) + ('00' + k).slice(-3) + ('00' + v).slice(-3), a = bod(r.kapitola, r.od), b = r.od ? bod(r.doKapitola, Math.max(r.po, ...(r.dalsi || []).map((x) => x[1]))) : bod(r.kapitola, 999);
  return 'https://www.jw.org/finder?srcid=jwlshare&wtlocale=B&prefer=lang&bible=' + (a === b ? a : a + '-' + b) + '&pub=nwt';
}


/** Řádek poznámky začínající místem („Mt 5:3-12“, „Eze 44“): {místo, zbytek řádku}; samotná kapitola jen na celém řádku, ať se nechytá běžný text. */
function mistoRadku(radek) {
  const r = rozbor(radek);
  return r && !r.chyba && (r.od || !r.text) ? r : null;
}

// ------------------------------------------------------------------ data
const retez = (x) => (typeof x === 'string' ? x : '');
/** Značky zápisu (tučně, nadpis, úkol) se ve výpisu neukazují. */
const cisty = (t) => t.replace(/\*\*/g, '').replace(/^#+\s+/gm, '').replace(/^(\s*)(?:[-*]\s+)?\[ \] /gm, '$1☐ ').replace(/^(\s*)(?:[-*]\s+)?\[[xX]\] /gm, '$1☑ ').trim();
function kdy(t) {
  const m = /^(\d{4})-(\d\d)-(\d\d)(T.*)?$/.exec(t);
  if (!m) return '';
  if (!m[4]) return +m[3] + '. ' + +m[2] + '. ' + m[1];
  const d = new Date(t);
  return isNaN(d.getTime()) ? '' : d.getDate() + '. ' + (d.getMonth() + 1) + '. ' + d.getFullYear() + ' ' + dve(d.getHours()) + ':' + dve(d.getMinutes());
}

/** Místa na začátku řádků; ke každému patří text až k dalšímu místu. */
function mista(text, volne) {
  const out = [];
  text.split('\n').forEach((radek, i) => {
    const t = radek.replace(/^[\s\-*•#>]+/, '').replace(/\*\*/g, '');
    let r = /\d/.test(t.slice(0, 40)) ? (volne && i === 0 ? rozbor(t) : mistoRadku(t)) : null;
    if (r && r.chyba) r = null;
    if (r) out.push({ r: r, text: r.text ? [r.text] : [] });
    else if (out.length) out[out.length - 1].text.push(radek);
  });
  return out.map((x) => ({ r: x.r, text: cisty(x.text.join('\n')) }));
}

let data = null;
function nacti() {
  // Zapnutí, vypnutí, instalace a odinstalace záznamy nemění, seznam doplňků ano.
  const doplnky = O.plugins(), zaznamy = [], rev = O.revision() + doplnky.map((p) => '|' + p.id + ' ' + p.verze + ' ' + p.zapnuto).join('');
  if (data && data.rev === rev) return data;
  doplnky.filter((p) => p.zapnuto).forEach((p) => {
    const m = JSON.parse(p.manifest), vypis = {}, radky = {}, stitky = {}, maStitky = (m.opravneni || []).indexOf('stitky') >= 0;
    (m.kolekce || []).forEach((k) => {
      if (!k.vypis || !Array.isArray(k.vypis.text)) return;
      vypis[k.id] = k.vypis;
      radky[k.id] = {};
      O.records(p.id, k.id).forEach((x) => { if (x.value && typeof x.value === 'object') radky[k.id][x.key] = x.value; });
      stitky[k.id] = maStitky ? O.tags(p.id, k.id) : {};
    });
    Object.keys(vypis).forEach((k) => {
      const v = vypis[k], odkazy = v.odkazy || {};
      if (v.jenOdkaz) return;
      Object.keys(radky[k]).forEach((klic) => {
        const z = radky[k][klic], text = v.text.map((f) => retez(z[f])).filter(Boolean).join('\n'), nadpis = v.nadpis ? [retez(z[v.nadpis])] : [];
        let st = stitky[k][klic] || [];
        Object.keys(odkazy).forEach((f) => {
          const c = odkazy[f], cil = typeof z[f] === 'string' && radky[c] && radky[c][z[f]];
          if (!cil) return;
          nadpis.push(retez(cil[vypis[c].text[0]]));
          if (v.stitkyZ === f) st = st.concat((stitky[c][z[f]] || []).filter((n) => st.indexOf(n) < 0));
        });
        if (text.trim()) zaznamy.push({ p: p, kolekce: k, klic: klic, id: p.id + '/' + k + '/' + klic, surovy: text, text: cisty(text), nadpis: nadpis.filter(Boolean).join(', '), cas: retez(z[v.cas]), st: st, volne: !!v.misto });
      });
    });
  });
  zaznamy.sort((a, b) => (a.cas < b.cas ? 1 : a.cas > b.cas ? -1 : a.id < b.id ? -1 : 1));
  data = { rev: rev, doplnky: doplnky, zaznamy: zaznamy, zminky: null };
  return data;
}
/** Zmínky veršů podle knih: {číslo knihy: [{z, r, text, kapitoly}]} v pořadí veršů. Počítají se až pro záložku Verše. */
function zminky() {
  const d = nacti();
  if (d.zminky) return d.zminky;
  const o = {};
  d.zaznamy.forEach((z) => mista(z.surovy, z.volne).forEach((m, i) => {
    const kapitoly = [];
    for (let k = m.r.kapitola; k <= m.r.doKapitola; k++) kapitoly.push(k);
    (o[m.r.kniha] = o[m.r.kniha] || []).push({ z: z, r: m.r, text: m.text, kapitoly: kapitoly, id: z.id + '/' + i });
  }));
  Object.keys(o).forEach((k) => o[k].sort((a, b) => a.r.kapitola - b.r.kapitola || a.r.od - b.r.od || (a.z.cas < b.z.cas ? 1 : -1)));
  d.zminky = o;
  return o;
}

// ------------------------------------------------------------------ obrazovky
const ZALOZKY = [['stitky', tr('Štítky')], ['verse', tr('Verše')], ['doplnky', tr('Doplňky')]];
/** Kde uživatel byl: po návratu ze záznamu i po novém otevření pokračuje tam. */
const S = Object.assign({ zalozka: O.plugins().length ? 'stitky' : 'doplnky', stitky: [], kniha: 0, kapitola: 0 }, L.get('stav') || {});
let ulozeno = JSON.stringify(S), pocet = NARAZ;
const uloz = () => { const t = JSON.stringify(S); if (t !== ulozeno) { ulozeno = t; L.put('stav', S); } };
const zkrat = (t) => (t.length > DLOUHY ? t.slice(0, Math.max(t.lastIndexOf(' ', DLOUHY), DLOUHY - 40)) + ' …' : t);
const dalsi = (n) => n > pocet && { typ: 'tlacitko', klic: 'dalsi', text: tr('Zobrazit další ({0})', n - pocet), onClick: () => { pocet += NARAZ; } };
const otevri = (z) => () => O.open(z.p.id, z.kolekce, z.klic);
const hlavicka = (z) => ({ typ: 'radek', klic: 'hlava', obsah: [Object.assign(drobne(z.p.sekce || z.p.nazev), { klic: 'zdroj' }), Object.assign(drobne(kdy(z.cas)), { klic: 'cas', vpravo: true })] });

/** Seznam štítků: hledání bez ohledu na diakritiku a velikost písmen, abecedně, u každého počet záznamů. */
let hledat = '';
function stitky() {
  const pocty = {};
  nacti().zaznamy.forEach((z) => z.st.forEach((n) => { pocty[n] = (pocty[n] || 0) + 1; }));
  const vse = Object.keys(pocty), q = bezZnamenek(hledat), l = vse.filter((n) => bezZnamenek(n).indexOf(q) >= 0).sort((a, b) => a.localeCompare(b, 'cs'));
  if (!vse.length) return [{ typ: 'prazdno', klic: 'prazdno', ikona: 'stitek', text: tr('Žádný záznam v doplňcích nemá štítek') }];
  if (!l.length) return [{ typ: 'prazdno', klic: 'nic', ikona: 'hledat', text: tr('Žádný štítek neodpovídá hledání') }];
  return [{ typ: 'seznam', klic: 'seznam', polozky: l.map((n) => ({ klic: 's' + n, ikona: 'stitek', text: n, popis: zaznamu(pocty[n]),
    onClick: () => { S.stitky = [n]; pocet = NARAZ; UI.open(stitekObr); } })) }];
}
/** Záznamy vybraného štítku; další štítky, které se u nich vyskytují, výběr zúží. */
function stitekObr() {
  const pocty = {}, l = nacti().zaznamy.filter((z) => z.st.length), vse = {};
  l.forEach((z) => z.st.forEach((n) => { vse[n] = 1; }));
  // Štítek mezitím smazaný nebo přejmenovaný z výběru zmizí.
  S.stitky = S.stitky.filter((n) => vse[n]);
  uloz();
  if (!S.stitky.length) return { nazev: tr('Štítky'), obsah: [{ typ: 'prazdno', klic: 'prazdno', ikona: 'stitek', text: tr('Štítek už žádný záznam nemá') }] };
  const vybrane = l.filter((z) => S.stitky.every((n) => z.st.indexOf(n) >= 0));
  vybrane.forEach((z) => z.st.forEach((n) => { pocty[n] = (pocty[n] || 0) + 1; }));
  const pridej = (n) => () => { S.stitky = S.stitky.concat([n]); pocet = NARAZ; };
  const uber = (n) => () => { S.stitky = S.stitky.filter((x) => x !== n); pocet = NARAZ; if (!S.stitky.length) UI.back(); };
  const nabidka = Object.keys(pocty).filter((n) => S.stitky.indexOf(n) < 0).sort((a, b) => a.localeCompare(b, 'cs'));
  return { nazev: S.stitky.join(', '), podnazev: zaznamu(vybrane.length),
    nahore: [{ typ: 'stitky', klic: 'vyber', posun: true, polozky: S.stitky.map((n) => ({ text: n, ikona: 'zavrit', vybrano: true, onClick: uber(n) }))
      .concat(nabidka.map((n) => ({ text: n + ' (' + pocty[n] + ')', ikona: 'stitek', onClick: pridej(n) }))) }],
    obsah: vybrane.slice(0, pocet).map((z) => ({ typ: 'karta', klic: z.id, onClick: otevri(z), obsah: [
      hlavicka(z),
      z.nadpis && { typ: 'text', klic: 'nadpis', styl: 'tucny', text: z.nadpis },
      { typ: 'text', klic: 'text', text: zkrat(z.text) },
      { typ: 'stitky', klic: 'stitky', polozky: z.st.map((n) => ({ text: n, ikona: 'stitek', vybrano: S.stitky.indexOf(n) >= 0, onClick: S.stitky.indexOf(n) >= 0 ? otevri(z) : pridej(n) })) }] }))
      .concat([dalsi(vybrane.length)]) };
}

function verse() {
  const o = zminky(), knihy = Object.keys(o).map(Number).sort((a, b) => a - b);
  if (!knihy.length) return [{ typ: 'prazdno', klic: 'prazdno', ikona: 'kniha', text: tr('Zatím žádné verše'), popis: tr('Ukážou se tu záznamy z doplňků, kde řádek začíná veršem, třeba „1Mo 24:8“.') }];
  return [{ typ: 'seznam', klic: 'knihy', polozky: knihy.map((k) => ({ klic: 'k' + k, ikona: 'kniha', text: KNIHY[k - 1][0], popis: zminek(o[k].length),
    onClick: () => { S.kniha = k; S.kapitola = 0; pocet = NARAZ; UI.open(knihaObr); } })) }];
}
function knihaObr() {
  const l = zminky()[S.kniha] || [], kapitoly = {};
  l.forEach((m) => m.kapitoly.forEach((k) => { kapitoly[k] = (kapitoly[k] || 0) + 1; }));
  if (!kapitoly[S.kapitola]) S.kapitola = 0;
  uloz();
  const videt = S.kapitola ? l.filter((m) => m.kapitoly.indexOf(S.kapitola) >= 0) : l, vyber = (k) => () => { S.kapitola = k; pocet = NARAZ; };
  return { nazev: KNIHY[S.kniha - 1][0], podnazev: zminek(videt.length), obsah: [
    { typ: 'stitky', klic: 'kapitoly', polozky: [{ text: tr('Vše'), vybrano: !S.kapitola, onClick: vyber(0) }]
      .concat(Object.keys(kapitoly).map(Number).sort((a, b) => a - b).map((k) => ({ text: String(k), vybrano: S.kapitola === k, onClick: vyber(k) }))) }]
    .concat(videt.slice(0, pocet).map((m) => ({ typ: 'karta', klic: m.id, onClick: otevri(m.z), obsah: [
      hlavicka(m.z),
      { typ: 'text', klic: 'misto', styl: 'tucny', barva: 'zelena', text: '📖 ' + mistoText(m.r), onClick: () => UI.link(adresa(m.r)) },
      m.z.nadpis && Object.assign(drobne(m.z.nadpis), { klic: 'nadpis' }),
      m.text && { typ: 'text', klic: 'text', text: zkrat(m.text) }] })), [dalsi(videt.length),
      !l.length && { typ: 'prazdno', klic: 'prazdno', ikona: 'kniha', text: tr('Zatím žádné verše') }]) };
}

function doplnky() {
  const l = nacti().doplnky;
  return [l.length && { typ: 'seznam', klic: 'doplnky', polozky: l.map((p) => ({ klic: p.id, text: p.nazev,
    popis: p.verze + ' · ' + p.autor + (p.zapnuto ? '' : ' · ' + tr('vypnuto')) + (p.cizi ? '\n⚠ ' + tr('Není od autora aplikace') : ''), onClick: () => O.menu(p.id) })) },
  { typ: 'tlacitko', klic: 'instalovat', ikona: 'pridat', text: tr('Nainstalovat ze souboru'), onClick: () => O.install() }];
}

notes.section(() => {
  S.kniha = S.kapitola = 0;
  S.stitky = [];
  const obsah = { stitky: stitky, verse: verse, doplnky: doplnky }[S.zalozka]();
  uloz();
  const hledani = S.zalozka === 'stitky' && obsah[0].klic !== 'prazdno' && { typ: 'pole', klic: 'hledat', ikona: 'hledat', napoveda: tr('Hledat štítek'), hodnota: hledat, onChange: (t) => { hledat = t; } };
  return { nazev: tr('Doplňky'), obsah: obsah,
    nahore: [{ typ: 'zalozky', klic: 'zalozky', polozky: ZALOZKY.map((z) => ({ text: z[1], vybrano: S.zalozka === z[0], onClick: () => { S.zalozka = z[0]; pocet = NARAZ; } })) }, hledani] };
});
if (S.zalozka === 'verse' && S.kniha) UI.open(knihaObr);
else if (S.zalozka === 'stitky' && S.stitky.length) UI.open(stitekObr);
