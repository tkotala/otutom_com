'use strict';
// meridla: {nazev, jednotka}; odecty: {meridlo: klíč měřidla, datum: 'RRRR-MM-DD', stav: číslo}
const D = notes.data, UI = notes.ui;

const cislo = (n) => String(Math.round(n * 100) / 100).replace('.', ',');
const datum = (d) => +d.slice(8) + '. ' + +d.slice(5, 7) + '. ' + d.slice(0, 4);
const dnes = () => { const d = new Date(), n = (x) => (x < 10 ? '0' : '') + x; return d.getFullYear() + '-' + n(d.getMonth() + 1) + '-' + n(d.getDate()); };

/** Odečty jednoho měřidla od nejnovějšího. */
function odecty(meridlo) {
  return D.all('odecty').filter((r) => r.value.meridlo === meridlo)
    .map((r) => ({ klic: r.key, datum: r.value.datum, stav: r.value.stav }))
    .sort((a, b) => (a.datum < b.datum ? 1 : a.datum > b.datum ? -1 : b.stav - a.stav));
}

function uvod() {
  const l = D.all('meridla').sort((a, b) => (a.value.nazev < b.value.nazev ? -1 : 1));
  return {
    nazev: 'Měřidla',
    plus: { text: 'Přidat měřidlo', onClick: noveMeridlo },
    obsah: [
      !l.length && { typ: 'prazdno', klic: 'nic', ikona: 'kalendar', text: 'Zatím žádné měřidlo', popis: 'Přidejte první tlačítkem +.' },
      l.length > 0 && { typ: 'seznam', klic: 'meridla', polozky: l.map((m) => {
        const o = odecty(m.key)[0];
        return { klic: m.key, text: m.value.nazev, popis: o ? cislo(o.stav) + ' ' + m.value.jednotka + ' · ' + datum(o.datum) : 'bez odečtu',
          onClick: () => UI.open(() => detail(m.key)) };
      }) }]
  };
}

function noveMeridlo() {
  UI.prompt({ nazev: 'Nové měřidlo', napoveda: 'Název a jednotka, např. Voda m³', onAno: (t) => {
    const casti = t.trim().split(/\s+/);
    if (casti.length < 2) return UI.toast('Napište název i jednotku.');
    const jednotka = casti.pop();
    D.put('meridla', D.newKey(), { nazev: casti.join(' '), jednotka: jednotka });
  } });
}

function detail(klic) {
  const m = D.get('meridla', klic);
  if (!m) return { nazev: 'Měřidlo', obsah: [{ typ: 'prazdno', text: 'Měřidlo už neexistuje' }] };
  const l = odecty(klic);
  return {
    nazev: m.nazev, podnazev: m.jednotka,
    akce: [{ text: 'Smazat měřidlo', ikona: 'smazat', onClick: () => UI.confirm({ nazev: 'Smazat měřidlo?', text: 'Smažou se i všechny odečty.', ano: 'Smazat', nebezpecne: true, onAno: () => {
      l.forEach((o) => D.remove('odecty', o.klic));
      D.remove('meridla', klic);
      UI.back();
    } }) }],
    plus: { text: 'Přidat odečet', onClick: () => UI.open(novyOdecet(klic)) },
    obsah: [
      !l.length && { typ: 'prazdno', klic: 'nic', text: 'Zatím žádný odečet' },
      l.length > 0 && { typ: 'seznam', klic: 'odecty', polozky: l.map((o, i) => ({
        klic: o.klic, text: cislo(o.stav) + ' ' + m.jednotka,
        popis: datum(o.datum) + (l[i + 1] ? ' · spotřeba ' + cislo(o.stav - l[i + 1].stav) : ''),
        onPodrzeni: () => UI.menu({ nazev: datum(o.datum), polozky: [{ text: 'Smazat', onClick: () => D.remove('odecty', o.klic) }] })
      })) }]
  };
}

/** Rozepsaný formulář žije v proměnných, obrazovku z nich skládá vrácená funkce. */
function novyOdecet(meridlo) {
  let kdy = dnes(), stav = '';
  const uloz = () => {
    const n = Number(stav.replace(/\s/g, '').replace(',', '.'));
    if (!stav.trim() || !isFinite(n)) return UI.toast('Zadejte stav jako číslo.');
    D.put('odecty', D.newKey(), { meridlo: meridlo, datum: kdy, stav: n });
    UI.back();
  };
  return () => ({ nazev: 'Nový odečet', obsah: [
    { typ: 'datum', klic: 'datum', popisek: 'Datum', hodnota: kdy, onChange: (d) => { kdy = d || dnes(); } },
    { typ: 'pole', klic: 'stav', popisek: 'Stav', hodnota: stav, onChange: (t) => { stav = t; return false; }, onHotovo: (t) => { stav = t; uloz(); } },
    { typ: 'tlacitko', klic: 'ulozit', styl: 'hlavni', ikona: 'ulozit', text: 'Uložit', onClick: uloz }] });
}

notes.section(uvod);
