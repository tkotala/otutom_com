# Guide: Plugin for Notes OtuTom

This guide is intended for an artificial intelligence (or programmer) that is to write a plugin for the user for the Notes OtuTom application for Android and Windows. The names of elements, properties, and values shown in code are in Czech and must remain exactly as they are. Use only what is described here. There is nothing else in the environment.

## 1. What to deliver

One file with the `.notesplugin` extension. It is an ordinary ZIP with the following located directly in its root (not in a folder):

- `doplnek.json` – plugin description
- one `.js` file – all the code
- optionally `ikona.svg`

If you cannot create the file, write out the complete contents of all files and advise the user to select them, pack them into a ZIP, and rename the extension to `.notesplugin`. The user installs it in the application: Settings → Plugins → Install from file (Nastavení → Doplňky → Nainstalovat ze souboru).

Package limits: at most 5 MB, file names consisting only of lowercase letters without diacritics, digits, and the characters `_ . -`. Do not add a `podpis` file.

## 2. doplnek.json

UTF-8 without BOM, strict JSON without comments.

| Field | Required | Meaning |
|---|---|---|
| `id` | yes | lowercase letters, digits, period, and hyphen, e.g. `novak.nakup`; do not change it for a new version; the prefix `otutom.` is reserved |
| `nazev`, `autor` | yes | shown to the user |
| `verze` | yes | e.g. `1.0.0`; every subsequent version must be higher |
| `minAplikace` | yes | state `0.9.43` |
| `platformy` | yes | `["android", "windows"]` |
| `vstup` | yes | name of the file with the code |
| `popis` | no | one sentence |
| `opravneni` | no | array, see below |
| `sekce` | no | `{"nazev": "…", "ikona": "kniha|ruce|kalendar|film|usmev", "svg": "ikona.svg"}` |
| `kolekce` | yes with data | `[{"id": "polozky", "nazev": "Položky"}]`; `id` consisting of lowercase letters without diacritics, digits, and `_`; `vyzaduje` = list of collections on which it depends |

Permissions: `data` (storage and synchronization, needed by almost every plugin), `odkazy` (opening an https link in the browser), `rss` (downloading an RSS or Atom feed), `json` (downloading JSON from an https address). Request only what the plugin actually uses.

SVG icon: `viewBox` and 1 to 20 `path` elements with a `d` attribute, at most 32 kB. Colors are ignored; the application colors the icon.

## 3. Environment

- Pure JavaScript without libraries runs here. There is no DOM, `window`, `document`, `fetch`, `setTimeout`, `localStorage`, `import`, or `require`. You work only with the `notes` object.
- Do not use `Intl` or `toLocaleString`. Format dates and numbers yourself so that they look the same on Android and Windows.
- You do not draw the screen. The function returns its description as an object, and the application renders it with its own elements.
- After every handler (tap, change), the screen function is called again and the application redraws what has changed. A handler that returns `false` redraws nothing; use this when writing into a field.
- A single call may take at most 10 seconds.

## 4. Data

Record = collection, key, and value (JSON). Data is automatically synchronized in encrypted form between the devices with which the user shares the plugin.

- `notes.data.all(kolekce)` → array of `{key, value, updated, author}`; `updated` is time in milliseconds
- `notes.data.get(kolekce, klic)` → value, or `null`
- `notes.data.put(kolekce, klic, hodnota)` – creates or overwrites the entire record
- `notes.data.remove(kolekce, klic)`
- `notes.data.newKey()` → new random key
- `notes.local.get(klic)`, `notes.local.put(klic, hodnota)` – only on this device, e.g. the selected sorting

Principles:

- Key: at most 100 characters from `A–Z a–z 0–9 _ . : -`. Where there should be only one record (for example, one per day), derive the key from the content, e.g. `2026-01-31`; otherwise two will be created on two devices.
- Value: at most 180,000 characters. Store many small records, not one large one: when the same record is edited concurrently, the whole newer one prevails.
- The order from `all` means nothing; always sort the records yourself.
- Expect that a related record has not arrived yet or has already been deleted.
- In a new version of the plugin, it must be possible to read the data from the previous one.

## 5. Screens and windows

- `notes.section(funkce)` – main screen, call exactly once at the end of the file
- `notes.settings(funkce)` – optional settings screen
- `notes.ui.open(funkce)` – opens another screen; `notes.ui.back()` – back; `notes.ui.replace(funkce)` – replaces the current one
- `notes.ui.toast(text)` – short message
- `notes.ui.confirm({nazev, text, ano, nebezpecne, onAno})` – confirmation prompt; use it before every deletion
- `notes.ui.prompt({nazev, hodnota, napoveda, vice, onAno(text)})` – text entry; `vice: true` = more lines
- `notes.ui.date({nazev, hodnota, onAno(datum)})` – date selection, `RRRR-MM-DD`
- `notes.ui.menu({nazev, polozky: [{text, onClick}]})` – menu
- `notes.ui.copy(text)` – to the clipboard; `notes.ui.link(url)` – opens an https link (permission `odkazy`)

Only one window can be open at a time.

The screen function returns:

`{nazev, podnazev, plus: {text, onClick}, akce: [{text, ikona, onClick}], nahore: [prvky], obsah: [prvky], dole: [prvky]}`

`nazev` and `obsah` are required. `plus` is the + button at the bottom right. An action without an icon is in the ⋮ menu. `nahore` and `dole` do not scroll. Values `false`, `null`, and `undefined` are skipped in arrays, so you can write `podminka && {…}`.

## 6. Elements

Each element has `typ` and may have `klic` (unique on the screen; always include it; it preserves typing and scroll position on redraw). `barva`: `tlumena`, `varovani`, `nebezpeci`, `zelena`. `ikona`: `pridat`, `hledat`, `stitek`, `osoba`, `lide`, `upravit`, `smazat`, `hotovo`, `zavrit`, `ulozit`, `razeni`, `ukoly`, `poznamka`, `kalendar`, `pripnout`, `dalsi`, `sdilet`, `varovani`, `kniha`, `odkaz`, `nastaveni`, `zpet`, `kopirovat`, `obnovit`, `odeslat`.

| type | properties |
|---|---|
| `nadpis` | `text` |
| `text` | `text`, `styl` (`drobny`, `tucny`, `velky`, `citat`), `barva`, `onClick`, `onPodrzeni`, `radku` (at most this many lines) |
| `tlacitko` | `text`, `ikona`, `styl` (`hlavni`, `nebezpecne`), `onClick` |
| `pole` | `popisek`, `hodnota`, `napoveda`, `vice`, `ikona`, `onChange(text)`, `onHotovo(text)` |
| `datum` | `popisek`, `hodnota`, `mazat`, `onChange(RRRR-MM-DD nebo prázdný text)` |
| `vyber` | `popisek`, `hodnota`, `moznosti: [{hodnota, text}]`, `onChange(hodnota)` |
| `zaskrtnuti` | `text`, `hodnota`, `onChange(true/false)` |
| `stitky` | `posun`, `polozky: [{text, ikona, vybrano, onClick}]` – pills, for example for a filter |
| `zalozky` | `polozky: [{text, vybrano, onClick}]` |
| `seznam` | `polozky: [{klic, text, popis, ikona, znacky: [{text, barva}], zaskrtnuto, onZaskrtnout(true/false), preskrtnuto, onClick, onPodrzeni}]` |
| `tabulka` | `sloupce: [{klic, nazev, druh: 'cislo' nebo 'text', sirka}]`, `popisek`, `sirkaPopisu`, `zahlavi`, `radky: [{klic, popis, bunky: [text nebo {text, barva, tucne}]}]`, `onChange([klíč řádku, klíč sloupce, text])` |
| `karta` | `obsah: [prvky]`, `onClick` |
| `radek` | `obsah: [prvky]` next to each other |
| `prubeh` | `hodnota` from 0 to 1 |
| `prazdno` | `ikona`, `text`, `popis` – when there is nothing yet |
| `oddelovac` | – |

Pass all texts and cells as strings, not as numbers. A table without `onChange` is read-only.

## 7. Downloading

Only `https://` addresses, at most 5 MB. The result arrives later in the function; after that, the screen is redrawn.

- `notes.rss.fetch(url, funkce)` → `{ok: true, nazev, polozky: [{guid, titulek, odkaz, souhrn, autor, obrazek, publikovano}]}`
- `notes.json.fetch(url, funkce)` → `{ok: true, data}`
- on error `{ok: false, chyba}`; always show it to the user

Do not send the user's personal data in the address. Do not write any passwords or keys into the code.

## 8. Check before submission

- `doplnek.json` is valid JSON, `vstup` matches the file name, and every collection used is listed in it.
- An empty plugin shows the `prazdno` element and advises what to do.
- Deletion asks for confirmation. The plugin rejects an incorrectly entered number or date with a message and saves nothing.
- Keep a draft form in variables, and have the field's `onChange` return `false`.
- Nothing calls functions that are not in this guide.

## 9. Complete example

Meter records with consumption calculation. This example has been tested; follow its structure.

{priklad}
