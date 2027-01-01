# 05 – Data doplňků (od 0.9.10)

Vzor: `PluginCodec.java`, `Engine.java` (oddíl „doplňky“). Windows: `PluginCodec.cs`, `Engine.Plugins.cs`.
Vektory: `pluginRecords`, `pluginSyncs`, `pluginBad` v `windows/vectors/codec-vectors.json`.

## Prostor
- Data doplňku leží v prostoru (32 hex). Prostor bez skupiny je jen místní.
- Sdílením vznikne skupina `kind = 2` se stejným id, takže dřívější podpisy platí dál. Pozvánky, členové, odchod
  a odebrání jsou stejné jako u skupin a sešitů. Spravují se i v Zařízení → Přístupy, kde jde čekající pozvánku poslat znovu.
- Sdílení se otevírá z Nastavení → Doplňky i ikonou na úvodní obrazovce sekce (od 0.9.11); tu přidává aplikace každému
  doplňku s oprávněním `data`. Má-li už obrazovka dvě ikony, je pod ⋮.
- Pozvánka se pošle jen zařízení, které se v APP_INFO ohlásilo verzí 0.9.10 nebo novější; jinak počká.

## PLUGIN_DATA = 64
`u8 1 · str space · str plugin · str kolekce · str klíč · lstr json · i64 updated · u8 smazáno · str authorId ·
str authorName · bytes podpis`. Podepisuje se `str "vatra/plugin/1"` a stejná pole bez podpisu.
- plugin `[a-z0-9][a-z0-9.-]{0,63}`, kolekce `[a-z0-9_]{1,32}`, klíč `[A-Za-z0-9_.:-]{1,100}`, json nejvýš 180 000 znaků,
  `updated > 0`. Co nevyhovuje, se odmítne, nic se nezkracuje (kromě jména autora). Smazaný záznam má prázdný json.
- Otisk = prvních 8 bajtů SHA-256 podepisovaných dat. Platí vyšší `updated`, při shodě vyšší otisk (bajtově bez znaménka).
- Přijme se jen od člena; autor musí být známý člen (i bývalý). Čas víc než 24 h v budoucnosti se odmítne.

## PLUGIN_SYNC_REQUEST = 65
`u8 1 · str space · str plugin · str after · str until · u16 počet · (str pozice · i64 updated · 8 B otisk)*`
- Pozice = `kolekce/klíč`, řadí se podle ASCII. Žádost popisuje úsek `(after, until]`, prázdné = od začátku / do konce,
  nejvýš 2000 záznamů, vzestupně bez opakování.
- Příjemce pošle své novější nebo chybějící záznamy z úseku. Má-li protistrana něco novějšího, odpoví svou žádostí
  o tentýž úsek, takže data doputují i k tomu, kdo zatím nemá nic.
- Posílá se po spojení a po přijetí pozvánky (obě strany).

## PLUGIN_VERSIONS = 66 (od 0.9.14)
`u8 1 · str space · u16 počet · (str plugin · str verze)*`, nejvýš 50. Jen doplňky, které prostor používají.
- Posílá se členům po spojení, po přijetí pozvánky a po instalaci doplňku.

## PLUGIN_WANT = 67 (od 0.9.14)
`u8 1 · str space · str plugin · str mojeVerze` (prázdná = nemám). Posílá ten, komu doplněk chybí nebo ho má starší.
- Protistrana pošle balíček jako přílohu `.notesplugin` zprávou do chatu, jednou na zařízení, doplněk a verzi.
- Příloha se instaluje klepnutím, vždy se stejným ověřením a dotazem jako z Nastavení. Sama se nic neinstaluje.

## Sdílená data na přijímající straně (od 0.9.14)
- Nemá-li doplněk ve svém prostoru žádná platná data, přejde na sdílený prostor, kde jeho data jsou, sám.
- Má-li vlastní data a s nikým je nesdílí, aplikace se jednou zeptá, jestli je sloučit se sdílenými (`JoinPluginSpace`). Sdílí-li je už s někým, nic se nemění.

## Jedna společná sada dat doplňku (mezi mými zařízeními od 0.9.43, s ostatními od 0.9.45)
Vzor: `PluginSpaces.java/.cs` (výběr, vektory `plugin-spaces.json`), `Engine.java` oddíl „slučování prostorů“, `Engine.PluginMerge.cs`.
- Moje zařízení = přijatý kontakt označený oboustranně (07-stitky.md). Prostor je „vlastní“, když jsou všichni členové i pozvaní moje zařízení
  a každý, kdo už přijal, má verzi ≥ 0.9.43. Vlastní prostory téhož doplňku a jeho dosavadní místní prostor se sloučí do toho sdíleného s nejmenším ID.
- Ostatní prostory téhož doplňku se sloučí, když mají přesně stejné členy i pozvané a každý, kdo přijal, má verzi ≥ 0.9.45 (od 0.9.45).
  Nikdo se tak nedozví nic, co s ním už sdílené není. Je-li v jednom někdo navíc, zůstanou zvlášť a sloučí je jen uživatel („Sloučit se sdílenými daty“).
  Místní data, která se zatím s nikým nesdílejí, přejdou samy jen mezi moje zařízení; s ostatními po souhlasu, prázdný doplněk přejde rovnou.
- Přístupy ukazují doplněk jednou: místní data se nenabízejí zařízení, které už s námi nějakou sadu doplňku sdílí.
- Převod: záznam (i smazaný) se do cíle zapíše, jen když tam chybí nebo je starší. `updated` a jméno autora zůstanou, podepíše ho převádějící zařízení. Převádí každé
  zařízení samo, výsledek je stejný a jde opakovat. Štítky (`d`) se převedou stejně. Úkoly se neslučují, každý projekt je samostatný prostor.
- Zdroj zůstane celý jako záloha; tabulka `plugin_merged` (space_id → into_id) ho skryje a přesměruje na něj čtení i zápis. Přepsaný záznam cíle je v `plugin_backup`.
- Členové zdroje, které cíl nezná, se do cíle pozvou. Pozvánku do prostoru, kde jsou jen moje zařízení, přijme aplikace sama; odmítnutou nebo opuštěnou ne.
- Odebrání zařízení a smazání dat platí i pro sloučené prostory. Odebrané moje zařízení, a od 0.9.45 každé, jehož data se do prostoru sloučila
  (příznak `plugin_own_in:<prostor>`), si nechá samostatnou kopii dat doplňku.
- Spouští se 1,5 s po startu, spojení, `APP_INFO`, `MY_DEVICE`, přijetí pozvánky, instalaci doplňku a po datech nebo štítcích z prostoru, který není společný.

## Balíček .notesplugin
Vzor: `plugin/PluginPackage.java`, `plugin/PluginStore.java`; Windows `Plugins/`. Společné případy: `windows/vectors/plugin-manifests.json`.
- Zip s `doplnek.json` (UTF-8 bez BOM, přísný JSON). Nejvýš 5 MB, rozbaleno 10 MB, 200 souborů; názvy jen malá písmena
  bez diakritiky, číslice, `_ . -` a `/`. Balíček se nerozbaluje na disk.
- Povinné: `id`, `nazev`, `verze`, `autor`, `minAplikace`, `platformy` (`android`, `windows`), `vstup` (soubor JS v balíčku).
  Nepovinné: `popis`, `opravneni` (`data`; od 0.9.12 `odkazy`), `sekce.nazev`, `kolekce` (`id`, `nazev`, `vyzaduje`).
  Neznámé pole se přeskočí, neznámé oprávnění balíček odmítne.
- Od 0.9.40: kolekce smí mít `vypis` = jak se její záznamy ukážou v sekci Doplňky: `text` [pole], `cas`, `nadpis`,
  `odkazy {pole: kolekce}` (záznam patří k jinému, jeho text je nadpis), `stitkyZ` (pole z `odkazy`, od kterého přebírá štítky),
  `misto: true` (text může začínat celou kapitolou), `jenOdkaz: true` (sám se nevypisuje). Bez `vypis` se kolekce v sekci neukáže.
- Stav vedle balíčku: zapnuto a prostor dat. Odinstalace bez smazání dat ho ponechá. Starší verzi nelze nainstalovat přes novější.
- Dva druhy doplňků. **Od autora aplikace:** soubor `podpis` = ECDSA P-256/SHA-256 (DER) klíčem autora nad textem
  `vatra/plugin-package/1\n` a řádky `název:sha256hex\n` všech ostatních souborů podle ASCII. **Cizí:** bez `podpis`.
  Vadný podpis balíček odmítne. Id `otutom.*` smí mít právě jen podepsané, cizí tedy doplněk autora nenahradí.
- Cizí: při instalaci i aktualizaci dotaz „Důvěřujete doplňku …? Není od autora aplikace.“, v Nastavení drobné upozornění.
- Sestavení a podpis: `nastroje/doplnek.sh složka výstup.notesplugin [klíč]`. Vzorky: `windows/vectors/plugin-signed.json`
  (testovací klíč). Soukromý klíč autora do repa nepatří.

## Načtení dat ze souboru
Nastavení → Doplňky → nabídka doplňku. Vzor `plugin/PluginImport.java`, Windows `Plugins/PluginImport.cs`, společné případy
`windows/vectors/plugin-imports.json`.
- JSON (UTF-8 bez BOM): `{"format": "notes-plugin-data/1", "plugin": id, "records": [{"collection", "key", "json": "text JSON"}]}`,
  nejvýš 20 MB a 20 000 záznamů. Neznámé pole se přeskočí.
- Celý soubor se ověří předem (doplněk, kolekce z manifestu, klíče, hodnoty, opakování); jediná chyba = nic se nenačte.
- Stejný klíč se přepíše, i když je v doplňku novější úprava. Shodný záznam se vynechá, ostatní záznamy zůstanou.

## Běh doplňku
Společné `app/assets/plugin/runtime.js` (objekt `notes`); Android `PluginRuntime.java` (WebView bez sítě a souborů), Windows
`PluginRuntime.cs` (Jint). Jediný most je `PluginHost`: jen kolekce z manifestu. Limit 10 s, pak se doplněk zastaví.
- `notes.section(fn)`, `notes.data.all/get/put/remove/newKey`, `notes.ui.open/replace/back/toast/confirm/menu/prompt/date`.
- Obrazovka je popis `{nazev, akce, obsah: [{typ, …}]}`, vykreslí ji aplikace nativně. Funkce se předají jako `{"$f": id}`,
  klepnutí = `__notes.event(id, hodnota)`, id 0 = zpět. Obsluha, která vrátí `false`, nepřekresluje.
- `notes.settings(fn)` (od 0.9.25) = obrazovka nastavení doplňku. Odpověď pak má `nastaveni: true` (nabídnout) / `false` (už v něm je);
  aplikace ji ukáže pod ⋮ v sekci doplňku a v Nastavení → Doplňky → doplněk → Nastavení doplňku (Android si to pamatuje v `plugin_settings_<id>`).
  `__notes.settings()` ji otevře nad aktuální obrazovkou, zpět vrátí, kde uživatel byl. Test: `PluginRuntimeTests.SettingsScreen`.
- `notes.local.get/put` = místní hodnoty doplňku (rozepsaný text, řazení), nikam se neposílají, nejvýš 1 MB dohromady.
- Odpověď: `{obrazovka?, cislo, zpet, ucinky: [{druh: zprava|dotaz|nabidka|text|datum, data}], chyba?}`.
- Stránka WebView má CSP `default-src 'none'; script-src 'unsafe-eval'`: kód doplňku se spouští z textu, nic jiného se nenačte.
  `tests/doplnky-chrome.js` ji zkouší ve skutečném Chromu, samotné V8 CSP nehlídá.
- Testy: `PluginRuntimeTests.cs` (Jint) a `tests/doplnky-runtime.js` (V8 + hostitel v Javě), stejný scénář `windows/vectors/plugin-runtime.js`.

## Prvky obrazovky
Vzor: `PluginScreen.java` + `PluginActivity.java`; Windows `Views/Plugins/`. Společné: `klic` (totožnost prvku při překreslení),
`barva` = `tlumena | varovani | nebezpeci | zelena`, `ikona` = jméno ze `PluginScreen.icon`.
- Obrazovka: `nazev`, `podnazev`, `onNazev`, `plus {text, onClick}`, `akce [{text, ikona?, vybrano?, onClick}]` (bez ikony pod ⋮), `obsah`.
- `nadpis {text}`, `text {text, styl: drobny|tucny|velky, znacky, onClick, onPodrzeni, onUkol(řádek)}` (`znacky` = zápis poznámek),
  `tlacitko {text, ikona, styl: hlavni|nebezpecne, popisek, onClick}` (bez textu jen ikona), `oddelovac`, `prubeh {hodnota 0–1}`,
  `prazdno {ikona, text, popis}`.
- `pole {popisek, hodnota, napoveda, vice, ikona, onChange(text), onHotovo(text)}`, `datum {popisek, hodnota, mazat, onChange(RRRR-MM-DD nebo "")}`,
  `vyber {popisek, hodnota, moznosti [{hodnota, text}], onChange}`, `zaskrtnuti {text, hodnota, onChange(bool)}`.
- `stitky {posun, polozky [{text, ikona, vybrano, onClick}]}`, `zalozky {polozky [{text, vybrano, onClick}]}`, `karta {zvyraznit, onClick, obsah}`,
  `radek {obsah}` (tlačítka podle textu, ostatní si dělí zbytek).
- `seznam {polozky [{text, popis, avatar | ikona, znacky [{text, ikona, barva, onClick}], zaskrtnuto, onZaskrtnout(bool), vybrano,
  preskrtnuto, akce {ikona, text, onClick}, onClick, onPodrzeni}]}`. Podržení = na Windows pravé tlačítko.
- `notes.ui.link(url)` (od 0.9.12, oprávnění `odkazy`) otevře odkaz mimo aplikaci, jen `https://`. Účinek `odkaz`, data = adresa.
- Od 0.9.19: `sekce.ikona` = ikona v menu: `kniha`, `ruce`, `kalendar`, `film`, od 0.9.21 `usmev` (😃) (jiná nebo žádná = obecná ikona doplňku).
- Od 0.9.27: `sekce.svg` = vlastní ikona sekce, soubor v balíčku (např. `ikona.svg`, nejvýš 32 kB): `viewBox` + 1–20 prvků `path d`
  (jen čísla a příkazy MLHVCSQTAZ), `fill-rule="evenodd"` kdekoli = sudý–lichý, jinak nonzero; barvy pomíjí, obarví ji aplikace.
  Neplatný soubor = balíček se nenačte. Starší aplikace klíč pomíjí, proto nechat i `sekce.ikona`. `SvgIcon.java/.cs`, `SvgDrawable`, `PluginIcons`.
- Od 0.9.17: obrazovka `nahore`, `dole` = prvky pevně nad a pod posuvným obsahem, `odKonce` = chat (otevře se u konce a drží tam, dokud uživatel
  neodroluje; při čtení starších drží první viditelný prvek; hodnota může být číslo, jeho změna skočí na konec). `text` styl `citat`, `karta` `onPodrzeni`, `pole` `nizke` (víceřádkové od jednoho řádku,
  na Windows odešle Ctrl + Enter přes `onHotovo`), ikony `kopirovat`, `odeslat`. `notes.ui.copy(text)` = schránka, účinek `kopie`.
- Od 0.9.18: `tabulka {sloupce: [{klic, nazev, druh: 'cislo'|'text', sirka}], popisek, sirkaPopisu, zahlavi, radky: [{klic, popis, styl: 'sedy'|'dnes',
  bunky: ['text' | {text, barva, tucne}]}], kRadku, onChange([radek, sloupec, text])}`. Bez `onChange` jen ke čtení. Buňka se odešle, když z ní
  uživatel odejde; Enter přejde o řádek níž. Před každou jinou událostí aplikace rozepsanou buňku uloží přes `__notes.commit` (bez překreslení),
  proto `onChange` nesmí spoléhat na stav, který si zapamatoval při vykreslení.
- Od 0.9.26: `notes.rss.fetch(url, hotovo)` s oprávněním `rss`: účinek `rss {adresa, onHotovo}`, aplikace stáhne jen https (nejvýš 5 MB, 20 s,
  přesměrování mimo https = chyba), rozebere `RssFeed` (RSS 2.0/Atom, bez DTD; vektory `windows/vectors/rss`) a pošle text JSON
  `{ok, nazev, polozky: [{guid, titulek, odkaz, souhrn, autor, obrazek, publikovano}]}` / `{ok: false, chyba}`. Obsluha přežije překreslení. Ikona `obnovit`.
- Od 0.9.38: `notes.json.fetch(url, hotovo)` s oprávněním `json` = účinek `json {adresa, onHotovo}`, stejná pravidla stahování jako u `rss`;
  odpověď `{ok, data}` / `{ok: false, chyba}` (`JsonFeed`). `notes.jwpub.pick(hotovo)` s oprávněním `jwpub` = účinek `jwpub {onHotovo}`: uživatel
  vybere soubor .jwpub, aplikace přečte jen `manifest.json` (nejvýš 1 MB) a pošle `{ok, symbol, nazev, rok, cislo, typ, jazyk}` / `{ok: false, chyba}` /
  `{ok: false, zruseno: true}`. U časopisů (`cislo` > 0) je `symbol` bez roku (`w97` → `w`). `JwPub`, vektory `windows/vectors/jwpub.json`.
- Od 0.9.59: výsledek `notes.jwpub.pick` má navíc `clanky: [{i, n, d, v}]` z tabulky Document v databázi publikace (`contents` → `*.db`): `i` = číslo článku
  (docid v odkazech), `n` = název, `d` = nadřazený řádek, `v: 1` = obálka, tiráž nebo obsah. Když databáze přečíst nejde, pole chybí a zbytek platí.
  Databáze je jen po dobu čtení v dočasném souboru, text článků se nečte. Vektory `jwpub-clanky.json`, `jwpub-vzor*.jwpub`.
- Od 0.9.26: `text` `radku` = nejvýš tolik řádků, zbytek se zkrátí „…“ (starší verze vlastnost nezná a ukáže celý text).
- Od 0.9.33: `text` `radku` + `posuv: true` = celý text, vidět je nejvýš tolik řádků a zbytek se posune (starší verze ho zkrátí „…“).
- Od 0.9.33: obrazovka `onZpet()` = Zpět (tlačítko, gesto, šipka) nezavře obrazovku, ale zavolá funkci; ta se zeptá, nebo zavolá
  `notes.ui.back()`. Když skončí chybou, obrazovka se zavře. Starší verze vlastnost nezná a obrazovku zavře.
- Od 0.9.37: `notes.tags` s oprávněním `stitky` (a `data`) = společné štítky aplikace u záznamů doplňku, viz 07-stitky.md:
  `list(kolekce)` → `[{name, count}]`, `all(kolekce)` → `{klíč: [štítky]}`, `set(kolekce, klíče, štítek, ano)`, `rename(kolekce, z, na)` (v celé aplikaci), `adopt(kolekce, {klíč: [štítky]}, [názvy])`,
  `edit({kolekce, klice, nahled, tvary, onHotovo()})` a `filter({kolekce, vybrane, tvary, onHotovo(vybrane)})` otevřou okno štítků aplikace
  (účinky `stitky`, `stitky_filtr`), `NONE` = „Bez štítku“. Starší aplikace balíček s tímto oprávněním odmítne, proto `minAplikace` 0.9.37.
- Od 0.9.37: `karta` a `text` bez `onClick` umí `onDvojklik` (dvojí klepnutí, dvojklik mimo tlačítka). Jednořádkové `pole` s ikonou `hledat`
  má na konci křížek, který ho vymaže (`onChange('')`).
- Od 0.9.39: `text` `odkazy: true` = adresy http(s) v textu (`Links`, vektory `links.json`) otevře klepnutí samo; jinam platí obsluha prvku.
- Od 0.9.40: `notes.record(open(kolekce, klic))` = ukázat jeden záznam nad hlavní obrazovkou (volá `__notes.record` ze sekce Doplňky). Zpět z něj
  vrátí výstup `konec: true` a aplikace se vrátí do sekce; `notes.ui.back(true)` v doplňku zůstane.
- Od 0.9.40: sekce Doplňky (klíč menu `doplnky`) = vestavěný doplněk `otutom.doplnky` (`app/assets/plugin/prehled.js`, stejný na obou platformách)
  se záložkami Štítky (od 0.9.41 seznam s hledáním a počty, klepnutí otevře záznamy štítku), Verše a Doplňky. Jen on má `notes.overview` (volání `prehled_*`: `revize`, `doplnky`, `zaznamy`, `stitky`), pouze ke čtení
  a jen pro zapnuté doplňky; ostatním je aplikace odmítne. Testy: `tests/prehled-test.js`, `PluginRuntimeTests`.
- Od 0.9.20: `text` `vpravo` = zarovnání doprava; v `radek` zabere jen svou šířku (jako tlačítko), např. čas vpravo nahoře v kartě.
- Od 0.9.22: nepotvrzenou pozvánku ke sdílení doplňku (group_invites kind=2, název = název doplňku) nabídne aplikace hned po otevření doplňku.
- Účinky: `dotaz {nazev, text, ano, ne?, nebezpecne, onAno, onNe}`, `nabidka {nazev, polozky}`, `text {nazev, napoveda, hodnota, vice, onAno}`, `datum`.
- Překreslení: nezměněné prvky zůstávají, jiné `cislo` = nová obrazovka (posun se při návratu obnoví). Hodnota pole z popisu platí vždy,
  jen se nepoužije odpověď starší než poslední napsaný znak. Neznámý prvek se ukáže jako upozornění na novější verzi.

Přejetí mezi sekcemi (Android, od 0.9.42): první `zalozky` na obrazovce (nejdřív v `nahore`, pak v `obsah`) jde přepnout přejetím kdekoli v obsahu; doleva další, doprava předchozí, bez smyčky.
Aplikace jen zavolá `onClick` sousední záložky. Na první záložce patří přejetí doprava bočnímu menu; prvek, který se sám posouvá vodorovně, má přednost.
