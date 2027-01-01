// Společná vrstva doplňků (Android WebView i Windows Jint). Doplněk vidí jen objekt `notes`.
// Hostitel dodá __host(text) -> text a volá __notes.render() a __notes.event(id, hodnota); obojí vrací JSON:
// {obrazovka, cislo, zpet, ucinky, chyba}; cislo se mění s každou otevřenou obrazovkou. Funkce v popisu obrazovky se předávají jako {"$f": id}.
(function (g) {
  'use strict';
  var call = g.__host, jazyk = String(g.__jazyk || 'cs');
  // Síť doplňky nemají; WebView ji zakazuje i sám.
  ['__host', '__jazyk', 'RTCPeerConnection', 'webkitRTCPeerConnection', 'WebSocket', 'XMLHttpRequest', 'fetch', 'EventSource', 'Worker'].forEach(function (n) {
    try { delete g[n]; } catch (e) { /* nejde smazat, přepíše se níže */ }
    if (n in g) { try { Object.defineProperty(g, n, { value: undefined }); } catch (e) { g[n] = undefined; } }
  });

  var nextId = 1, screenHandlers = {}, dialogHandlers = {}, rssHandlers = {}, cellHandlers = [];
  var stack = [], effects = [], screenNo = 0, onBack = null, settingsRender = null, recordOpen = null, done = false;

  function screen(render) { return { f: render, no: ++screenNo }; }

  /** Zavře horní obrazovku; záznam otevřený z přehledu Doplňky tím končí a aplikace se vrátí, odkud uživatel přišel. */
  function pop(stay) { if (stack.pop().zaznam && !stay) done = true; }

  function inSettings() { return stack.some(function (x) { return x.nast; }); }

  function host() {
    var r = JSON.parse(call(JSON.stringify(Array.prototype.slice.call(arguments))));
    if (r.chyba) throw new Error(r.chyba);
    return r.v;
  }

  /** Popis bez funkcí: každá se nahradí číslem a uloží do tabulky. */
  function pack(v, table) {
    if (typeof v === 'function') { var id = nextId++; table[id] = v; return { $f: id }; }
    if (Array.isArray(v)) return v.filter(function (x) { return x !== null && x !== undefined && x !== false; })
      .map(function (x) { return pack(x, table); });
    if (v && typeof v === 'object') {
      var o = {};
      Object.keys(v).forEach(function (k) { if (v[k] !== undefined) o[k] = pack(v[k], table); });
      // Buňka tabulky a (od 0.9.37) pole se ukládají, i když se obrazovka mezitím překreslila (rychlé psaní).
      if ((v.typ === 'tabulka' || v.typ === 'pole') && typeof v.onChange === 'function') cellHandlers = cellHandlers.concat([[o.onChange.$f, v.onChange]]).slice(-100);
      return o;
    }
    return v;
  }

  function dialog(kind, options) {
    dialogHandlers = {};
    effects = effects.filter(function (e) { return e.druh === 'zprava'; });
    effects.push({ druh: kind, data: pack(options, dialogHandlers) });
  }

  function result(error, keep) {
    var out = { zpet: stack.length > 1, ucinky: effects };
    // Nastavení doplňku (od 0.9.25): aplikace ho nabídne pod ⋮, dokud v něm uživatel není.
    if (settingsRender) out.nastaveni = !inSettings();
    effects = [];
    if (done) { out.konec = true; done = false; }
    if (error) out.chyba = String(error && error.message || error);
    if (!keep) {
      screenHandlers = {};
      try {
        if (!stack.length) throw new Error('Doplněk nemá žádnou obrazovku');
        var top = stack[stack.length - 1];
        out.cislo = top.no;
        var popis = top.f();
        onBack = popis && typeof popis.onZpet === 'function' ? popis.onZpet : null;
        out.obrazovka = pack(popis, screenHandlers);
        // Účinky z vykreslení (např. notes.rss.fetch při otevření, od 0.9.26) jdou ven hned.
        if (effects.length) { out.ucinky = out.ucinky.concat(effects); effects = []; }
      } catch (e) {
        out.chyba = String(e && e.message || e);
      }
    }
    return JSON.stringify(out);
  }

  /** Účinek, na který aplikace odpoví později: obsluha přežije překreslení i dialogy (nejvýš 20 čekajících). */
  function later(kind, data, hotovo) {
    var id = nextId++;
    rssHandlers[id] = function (t) { delete rssHandlers[id]; return hotovo(JSON.parse(t)); };
    var ids = Object.keys(rssHandlers);
    if (ids.length > 20) delete rssHandlers[ids[0]];
    data.onHotovo = { $f: id };
    effects.push({ druh: kind, data: data });
  }

  var random = function () { return host('nahodne'); };

  function handler(id) {
    var f = screenHandlers[id] || dialogHandlers[id] || rssHandlers[id];
    for (var i = 0; !f && i < cellHandlers.length; i++) if (cellHandlers[i][0] === id) f = cellHandlers[i][1];
    return f;
  }

  g.notes = Object.freeze({
    /** Kód jazyka aplikace: 'cs', 'en', 'de'… (od 0.9.53; ve starší aplikaci undefined, tam je všechno česky). */
    jazyk: jazyk,
    /** Úvodní obrazovka sekce; funkce vrací {nazev, akce, obsah}. */
    section: function (render) { stack = [screen(render)]; },
    /** Obrazovka nastavení doplňku (od 0.9.25); aplikace ji otevře z ⋮ i z Nastavení → Doplňky. */
    settings: function (render) { settingsRender = render; },
    /** Otevření jednoho záznamu z přehledu Doplňky (od 0.9.40): open(kolekce, klic) ho ukáže přes notes.ui.open. */
    record: function (open) { recordOpen = open; },
    /** Jen vestavěný přehled Doplňky (prehled.js, od 0.9.40): čte záznamy zapnutých doplňků; ostatním doplňkům hostitel volání odmítne. */
    overview: Object.freeze({
      revision: function () { return host('prehled_revize'); },
      plugins: function () { return host('prehled_doplnky'); },
      records: function (id, c) { return host('prehled_zaznamy', c, id).map(function (r) { return { key: r.klic, value: JSON.parse(r.json) }; }); },
      tags: function (id, c) { return host('prehled_stitky', c, id); },
      open: function (id, c, key) { effects.push({ druh: 'zaznam', data: { doplnek: id, kolekce: c, klic: key } }); },
      menu: function (id) { effects.push({ druh: 'doplnek', data: { doplnek: id } }); },
      install: function () { effects.push({ druh: 'instalace', data: {} }); }
    }),
    /**
     * Kanál RSS/Atom (od 0.9.26, oprávnění „rss“): aplikace stáhne https adresu a zavolá hotovo(vysledek) s objektem
     * {ok, nazev, polozky: [{guid, titulek, odkaz, souhrn, autor, obrazek, publikovano}]} nebo {ok: false, chyba}. Jinou síť doplněk nemá.
     */
    rss: Object.freeze({
      fetch: function (url, hotovo) { later('rss', { adresa: String(url) }, hotovo); }
    }),
    /** JSON z https adresy (od 0.9.38, oprávnění „json“, nejvýš 5 MB): hotovo({ok, data}) nebo hotovo({ok: false, chyba}). */
    json: Object.freeze({
      fetch: function (url, hotovo) { later('json', { adresa: String(url) }, hotovo); }
    }),
    /**
     * Uživatel vybere soubor .jwpub (od 0.9.38, oprávnění „jwpub“). Doplněk dostane údaje o publikaci
     * a od 0.9.59 i seznam článků (i číslo, n název, d nadřazený řádek, v: 1 obálka, tiráž nebo obsah; chybí, když se nedá přečíst), ne text:
     * hotovo({ok, symbol, nazev, rok, cislo, typ, jazyk, clanky: [{i, n, d, v}]}), {ok: false, chyba} nebo {ok: false, zruseno: true}.
     */
    jwpub: Object.freeze({
      pick: function (hotovo) { later('jwpub', {}, hotovo); },
      /**
       * Články jedné české publikace hned a přímo z jw.org (od 0.9.61, oprávnění „jwpub“, „json“ a „data“); soubor po přečtení zmizí.
       * cislo = číslo časopisu nebo 0. hotovo dostane totéž co pick, {ok: false, neni: true} = publikace soubor nemá,
       * {ok: false, mobilni: true, velikost} = velký soubor přes mobilní data: znovu s {mobilni: true}, až to uživatel potvrdí; jinak {ok: false, chyba}.
       */
      articles: function (symbol, cislo, hotovo, moznosti) {
        later('jwpub_clanky', { symbol: String(symbol), cislo: Number(cislo) || 0, mobilni: !!(moznosti && moznosti.mobilni) }, hotovo);
      },
      /**
       * Server publikací (od 0.9.60, oprávnění „jwpub“, „json“ a „data“): tohle zařízení samo na pozadí stahuje seznam publikací a články
       * a výsledek zapisuje do kolekce doplňku. get() = {nastaveni: {cas, wifi, nabijecka, kolekce, stavy} | null, stav: {hotovo, celkem, stav, kdy, co, potiz} | null};
       * set(nastavení) zapne nebo změní, set(null) vypne.
       */
      server: Object.freeze({
        get: function () { return host('server_cti'); },
        set: function (o) { host('server_uloz', o === undefined || o === null ? null : JSON.stringify(o)); }
      })
    }),
    /**
     * Denní upozornění (od 0.9.29, oprávnění „upozorneni“): {cas: 'HH:MM', nazev, text, kolekce}. Aplikace ho v čas ukáže,
     * jen když kolekce nemá záznam s dnešním polem datum ('RRRR-MM-DD'). set(null) vypne. Platí jen v tomto zařízení.
     */
    reminder: Object.freeze({
      get: function () { return host('upozorneni_cti'); },
      set: function (o) { host('upozorneni_uloz', o === undefined || o === null ? null : JSON.stringify(o)); }
    }),
    data: Object.freeze({
      all: function (c) {
        return host('vse', c).map(function (r) {
          return { key: r.klic, value: JSON.parse(r.json), updated: r.zmeneno, author: r.autor };
        });
      },
      get: function (c, key) { var j = host('cti', c, key); return j === null ? null : JSON.parse(j); },
      put: function (c, key, value) { host('uloz', c, key, JSON.stringify(value)); return key; },
      remove: function (c, key) { host('smaz', c, key); },
      newKey: random
    }),
    /**
     * Společné štítky aplikace u záznamů doplňku (od 0.9.37, oprávnění „stitky“). Jsou osobní: jdou jen mezi zařízeními uživatele,
     * ve sdíleném doplňku je ostatní nevidí. Přejmenování a smazání kdekoli v aplikaci platí i tady.
     */
    tags: Object.freeze({
      /** Celý seznam štítků aplikace podle abecedy: [{name, count}], count = kolik záznamů kolekce ho má. */
      list: function (c) { return host('stitky_seznam', c).map(function (x) { return { name: x[0], count: x[1] }; }); },
      /** {klíč záznamu: [štítky]}, jen záznamy, které nějaký mají. */
      all: function (c) { return host('stitky_vse', c); },
      /** Zapne nebo vypne štítek u záznamů (nový název se založí); false = některý jich už má nejvyšší počet. */
      set: function (c, keys, tag, on) { return host('stitky_nastav', c, [].concat(keys), String(tag), !!on); },
      /** Přejmenuje štítek v celé aplikaci; existující cíl = sloučení. */
      rename: function (c, from, to) { host('stitky_prejmenuj', c, String(from), String(to)); },
      /** Převezme štítky, které si doplněk vedl sám: {klíč: [štítky]}, [další názvy]. Jde opakovat, nic nepřepíše. */
      adopt: function (c, tags, names) { host('stitky_prevezmi', c, tags, names || []); },
      /** Okno štítků nad záznamy: {kolekce, klice, nahled, tvary: ['poznámka', 'poznámky', 'poznámek'], onHotovo()} */
      edit: function (o) { dialog('stitky', o); },
      /** Stejné okno jako filtr: {kolekce, vybrane, tvary, onHotovo(vybrane)}; „Bez štítku“ je NONE. */
      filter: function (o) { dialog('stitky_filtr', o); },
      NONE: '\u0000bez'
    }),
    /** Jen v tomto zařízení, nikam se neposílá (rozepsaný text, zvolené řazení). put(k, null) smaže. */
    local: Object.freeze({
      get: function (key) { var j = host('mistni_cti', key); return j === null ? null : JSON.parse(j); },
      put: function (key, value) { host('mistni_uloz', key, value === undefined || value === null ? null : JSON.stringify(value)); }
    }),
    ui: Object.freeze({
      open: function (render) { stack.push(screen(render)); },
      replace: function (render) { stack[stack.length - 1] = screen(render); },
      /** back(true) u záznamu otevřeného z přehledu (od 0.9.40) zůstane v doplňku na jeho hlavní obrazovce. */
      back: function (stay) { if (stack.length > 1) pop(stay === true); },
      toast: function (text) { effects.push({ druh: 'zprava', data: String(text) }); },
      /** Otevře https odkaz mimo aplikaci; jen s oprávněním „odkazy“. */
      link: function (url) { effects.push({ druh: 'odkaz', data: String(url) }); },
      /** Text do schránky (od 0.9.17). */
      copy: function (text) { effects.push({ druh: 'kopie', data: String(text) }); },
      /** {nazev, text, ano, nebezpecne, onAno} */
      confirm: function (o) { dialog('dotaz', o); },
      /** {nazev, polozky: [{text, onClick}]} */
      menu: function (o) { dialog('nabidka', o); },
      /** {nazev, hodnota, napoveda, vice, onAno(text)} */
      prompt: function (o) { dialog('text', o); },
      /** {nazev, hodnota: 'RRRR-MM-DD', onAno(datum)} */
      date: function (o) { dialog('datum', o); }
    })
  });

  Object.defineProperty(g, '__notes', { value: Object.freeze({
    render: function () { return result(null, false); },
    /** Otevře nastavení doplňku nad aktuální obrazovkou; zpět se vrátí, kde uživatel byl. */
    settings: function () {
      if (settingsRender && !inSettings()) { var x = screen(settingsRender); x.nast = true; stack.push(x); }
      return result(null, false);
    },
    /** Ukáže jeden záznam nad hlavní obrazovkou (od 0.9.40); doplněk bez notes.record zůstane na ní. */
    record: function (c, key) {
      var n = stack.length;
      try { if (recordOpen) recordOpen(c, key); } catch (e) { return result(e, false); }
      if (stack.length > n) stack[n].zaznam = true;
      return result(null, false);
    },
    /** Obsluha, která vrátí false, obrazovku nepřekreslí (např. psaní do pole). */
    event: function (id, value) {
      if (id === 0) {
        // Obrazovka s onZpet (od 0.9.33) rozhodne sama: zeptá se, nebo zavolá notes.ui.back().
        if (onBack && stack.length > 1) { try { onBack(); return result(null, false); } catch (e) { pop(); return result(e, false); } }
        if (stack.length > 1) pop();
        return result(null, false);
      }
      var f = handler(id);
      // Klepnutí na starou podobu obrazovky: jen se překreslí.
      if (!f) return result(null, false);
      try { return result(null, f(value) === false); } catch (e) { return result(e, false); }
    },
    /** Uloží rozepsanou buňku před jinou událostí: bez překreslení, aby čísla funkcí zůstala platná. */
    commit: function (id, value) {
      var f = handler(id);
      try { if (f) f(value); return result(null, true); } catch (e) { return result(e, true); }
    }
  }) });
})(typeof globalThis === 'undefined' ? window : globalThis);
