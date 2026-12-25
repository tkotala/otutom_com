// Společné štítky v doplňku (od 0.9.37) pro PluginRuntimeTests a tests/doplnky-runtime.js.
notes.section(function () { var T = notes.tags; return { obsah: [{ typ: 'text', text: JSON.stringify([T.list('osoby'), T.all('osoby')]) },
  { typ: 'tlacitko', onClick: function () { T.adopt('osoby', { k1: ['Rodina', 'Práce'] }); T.set('osoby', ['k1', 'k2'], 'rodina', true); T.set('osoby', 'k1', 'Práce', false); T.rename('osoby', 'Rodina', 'naši'); } },
  { typ: 'tlacitko', onClick: function () { T.set('osoby', 'a/b', 'X', true); } },
  { typ: 'tlacitko', onClick: function () { T.edit({ kolekce: 'osoby', klice: ['k1'], onHotovo: function () { notes.ui.toast('hotovo'); } }); } },
  { typ: 'tlacitko', onClick: function () { T.filter({ kolekce: 'osoby', vybrane: [T.NONE], onHotovo: function (v) { notes.ui.toast(v.join()); } }); } }] }; });
