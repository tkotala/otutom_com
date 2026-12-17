// Zkušební doplněk pro PluginRuntimeTests (C#/Jint) a tests/doplnky-runtime.js (V8 jako ve WebView, hostitel v Javě).
var filtr = '';
function detail(key) {
  return function () {
    var o = notes.data.get('osoby', key);
    if (!o) return { nazev: 'Nenalezeno', obsah: [] };
    return { nazev: o.jmeno, obsah: [
      { typ: 'tlacitko', text: 'Přejmenovat', onClick: function () {
        notes.ui.prompt({ nazev: 'Jméno', hodnota: o.jmeno, onAno: function (t) { notes.data.put('osoby', key, { jmeno: t }); notes.ui.toast('Uloženo'); } });
      } },
      { typ: 'tlacitko', text: 'Smazat', onClick: function () {
        notes.ui.confirm({ nazev: 'Smazat?', ano: 'Smazat', nebezpecne: true, onAno: function () { notes.data.remove('osoby', key); notes.ui.back(); } });
      } }
    ] };
  };
}
notes.section(function () {
  return { nazev: 'Lidé', obsah: [
    { typ: 'pole', hodnota: filtr, onChange: function (t) { filtr = t; } },
    { typ: 'pole', hodnota: '', onChange: function () { return false; } },
    { typ: 'tlacitko', text: 'Přidat', onClick: function () { notes.data.put('osoby', notes.data.newKey(), { jmeno: 'Žofie 👩 "x"\u2028' }); } },
    { typ: 'tlacitko', text: 'Chyba', onClick: function () { throw new Error('schválně'); } },
    { typ: 'tlacitko', text: 'Cizí kolekce', onClick: function () { notes.data.all('jina'); } },
    { typ: 'tlacitko', text: 'Špatný klíč', onClick: function () { notes.data.put('osoby', 'a/b', 1); } },
    { typ: 'tlacitko', text: 'Bez hodnoty', onClick: function () { notes.data.put('osoby', 'a', undefined); } },
    { typ: 'text', text: [typeof __host, typeof fetch, typeof WebSocket, typeof XMLHttpRequest].join() },
    null, false,
    { typ: 'seznam', polozky: notes.data.all('osoby').filter(function (r) { return r.value.jmeno.indexOf(filtr) >= 0; })
      .map(function (r) { return { klic: r.key, text: r.value.jmeno, onClick: function () { notes.ui.open(detail(r.key)); } }; }) }
  ] };
});
