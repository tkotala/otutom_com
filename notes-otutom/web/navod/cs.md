# Návod: doplněk pro Notes OtuTom

Tento návod je určený pro umělou inteligenci (i programátora), která má uživateli napsat doplněk do aplikace Notes OtuTom pro Android a Windows. Používej jen to, co je zde popsané. Nic dalšího v prostředí není.

## 1. Co odevzdat

Jeden soubor s příponou `.notesplugin`. Je to obyčejný ZIP, ve kterém leží přímo v kořeni (ne ve složce):

- `doplnek.json` – popis doplňku
- jeden soubor `.js` – celý kód
- volitelně `ikona.svg`

Neumíš-li vytvořit soubor, vypiš obsah všech souborů celý a poraď uživateli, ať je označí, zabalí do ZIP a příponu přejmenuje na `.notesplugin`. Uživatel ho nainstaluje v aplikaci: Nastavení → Doplňky → Nainstalovat ze souboru.

Meze balíčku: nejvýš 5 MB, názvy souborů jen z malých písmen bez diakritiky, číslic a znaků `_ . -`. Soubor `podpis` nepřidávej.

## 2. doplnek.json

UTF-8 bez BOM, přísný JSON bez komentářů.

| Pole | Povinné | Význam |
|---|---|---|
| `id` | ano | malá písmena, číslice, tečka a pomlčka, např. `novak.nakup`; při nové verzi ho neměň; začátek `otutom.` je vyhrazený |
| `nazev`, `autor` | ano | zobrazí se uživateli |
| `verze` | ano | např. `1.0.0`; každá další verze musí být vyšší |
| `minAplikace` | ano | uveď `0.9.43` |
| `platformy` | ano | `["android", "windows"]` |
| `vstup` | ano | jméno souboru s kódem |
| `popis` | ne | jedna věta |
| `opravneni` | ne | pole, viz níže |
| `sekce` | ne | `{"nazev": "…", "ikona": "kniha|ruce|kalendar|film|usmev", "svg": "ikona.svg"}` |
| `kolekce` | s daty ano | `[{"id": "polozky", "nazev": "Položky"}]`; `id` z malých písmen bez diakritiky, číslic a `_`; `vyzaduje` = seznam kolekcí, na kterých závisí |

Oprávnění: `data` (ukládání a synchronizace, potřebuje skoro každý doplněk), `odkazy` (otevření https odkazu v prohlížeči), `rss` (stažení kanálu RSS nebo Atom), `json` (stažení JSON z https adresy). Žádej jen o to, co doplněk opravdu používá.

Ikona SVG: `viewBox` a 1 až 20 prvků `path` s atributem `d`, nejvýš 32 kB. Barvy se pomíjejí, ikonu obarví aplikace.

## 3. Prostředí

- Běží čistý JavaScript bez knihoven. Není tu DOM, `window`, `document`, `fetch`, `setTimeout`, `localStorage`, `import` ani `require`. Pracuješ jen s objektem `notes`.
- Nepoužívej `Intl` ani `toLocaleString`. Datum a čísla si formátuj sám, aby vypadaly stejně v Androidu i ve Windows.
- Obrazovku nekreslíš. Funkce vrátí její popis jako objekt a aplikace ho vykreslí vlastními prvky.
- Po každé obsluze (klepnutí, změna) se zavolá funkce obrazovky znovu a aplikace překreslí, co se změnilo. Obsluha, která vrátí `false`, nic nepřekreslí; použij to při psaní do pole.
- Jedno volání smí trvat nejvýš 10 sekund.

## 4. Data

Záznam = kolekce, klíč a hodnota (JSON). Data se sama šifrovaně synchronizují mezi zařízeními, se kterými uživatel doplněk sdílí.

- `notes.data.all(kolekce)` → pole `{key, value, updated, author}`; `updated` je čas v milisekundách
- `notes.data.get(kolekce, klic)` → hodnota, nebo `null`
- `notes.data.put(kolekce, klic, hodnota)` – založí nebo přepíše celý záznam
- `notes.data.remove(kolekce, klic)`
- `notes.data.newKey()` → nový náhodný klíč
- `notes.local.get(klic)`, `notes.local.put(klic, hodnota)` – jen v tomto zařízení, např. zvolené řazení

Zásady:

- Klíč: nejvýš 100 znaků z `A–Z a–z 0–9 _ . : -`. Kde má být záznam jen jeden (třeba jeden na den), odvoď klíč z obsahu, např. `2026-01-31`, jinak vzniknou na dvou zařízeních dva.
- Hodnota nejvýš 180 000 znaků. Ukládej mnoho malých záznamů, ne jeden velký: při současné úpravě téhož záznamu platí celý ten novější.
- Pořadí z `all` nic neznamená, vždy si záznamy seřaď.
- Počítej s tím, že související záznam ještě nedorazil nebo už je smazaný.
- V nové verzi doplňku musí jít přečíst data z té předchozí.

## 5. Obrazovky a okna

- `notes.section(funkce)` – hlavní obrazovka, zavolej právě jednou na konci souboru
- `notes.settings(funkce)` – volitelná obrazovka nastavení
- `notes.ui.open(funkce)` – otevře další obrazovku; `notes.ui.back()` – zpět; `notes.ui.replace(funkce)` – vymění současnou
- `notes.ui.toast(text)` – krátká zpráva
- `notes.ui.confirm({nazev, text, ano, nebezpecne, onAno})` – dotaz; použij ho před každým smazáním
- `notes.ui.prompt({nazev, hodnota, napoveda, vice, onAno(text)})` – zadání textu; `vice: true` = víc řádků
- `notes.ui.date({nazev, hodnota, onAno(datum)})` – výběr data, `RRRR-MM-DD`
- `notes.ui.menu({nazev, polozky: [{text, onClick}]})` – nabídka
- `notes.ui.copy(text)` – do schránky; `notes.ui.link(url)` – otevře https odkaz (oprávnění `odkazy`)

Najednou může být otevřené jen jedno okno.

Funkce obrazovky vrací:

`{nazev, podnazev, plus: {text, onClick}, akce: [{text, ikona, onClick}], nahore: [prvky], obsah: [prvky], dole: [prvky]}`

Povinné je `nazev` a `obsah`. `plus` je tlačítko + vpravo dole. Akce bez ikony je v nabídce ⋮. `nahore` a `dole` se neposouvají. Hodnoty `false`, `null` a `undefined` se v polích přeskočí, takže jde psát `podminka && {…}`.

## 6. Prvky

Každý prvek má `typ` a může mít `klic` (jedinečný na obrazovce; dávej ho vždy, drží psaní a posun při překreslení). `barva`: `tlumena`, `varovani`, `nebezpeci`, `zelena`. `ikona`: `pridat`, `hledat`, `stitek`, `osoba`, `lide`, `upravit`, `smazat`, `hotovo`, `zavrit`, `ulozit`, `razeni`, `ukoly`, `poznamka`, `kalendar`, `pripnout`, `dalsi`, `sdilet`, `varovani`, `kniha`, `odkaz`, `nastaveni`, `zpet`, `kopirovat`, `obnovit`, `odeslat`.

| typ | vlastnosti |
|---|---|
| `nadpis` | `text` |
| `text` | `text`, `styl` (`drobny`, `tucny`, `velky`, `citat`), `barva`, `onClick`, `onPodrzeni`, `radku` (nejvýš tolik řádků) |
| `tlacitko` | `text`, `ikona`, `styl` (`hlavni`, `nebezpecne`), `onClick` |
| `pole` | `popisek`, `hodnota`, `napoveda`, `vice`, `ikona`, `onChange(text)`, `onHotovo(text)` |
| `datum` | `popisek`, `hodnota`, `mazat`, `onChange(RRRR-MM-DD nebo prázdný text)` |
| `vyber` | `popisek`, `hodnota`, `moznosti: [{hodnota, text}]`, `onChange(hodnota)` |
| `zaskrtnuti` | `text`, `hodnota`, `onChange(true/false)` |
| `stitky` | `posun`, `polozky: [{text, ikona, vybrano, onClick}]` – pilulky, třeba pro filtr |
| `zalozky` | `polozky: [{text, vybrano, onClick}]` |
| `seznam` | `polozky: [{klic, text, popis, ikona, znacky: [{text, barva}], zaskrtnuto, onZaskrtnout(true/false), preskrtnuto, onClick, onPodrzeni}]` |
| `tabulka` | `sloupce: [{klic, nazev, druh: 'cislo' nebo 'text', sirka}]`, `popisek`, `sirkaPopisu`, `zahlavi`, `radky: [{klic, popis, bunky: [text nebo {text, barva, tucne}]}]`, `onChange([klíč řádku, klíč sloupce, text])` |
| `karta` | `obsah: [prvky]`, `onClick` |
| `radek` | `obsah: [prvky]` vedle sebe |
| `prubeh` | `hodnota` od 0 do 1 |
| `prazdno` | `ikona`, `text`, `popis` – když ještě nic není |
| `oddelovac` | – |

Všechny texty a buňky předávej jako řetězce, ne jako čísla. Tabulka bez `onChange` je jen ke čtení.

## 7. Stahování

Jen adresy `https://`, nejvýš 5 MB. Výsledek přijde později do funkce, po ní se obrazovka překreslí.

- `notes.rss.fetch(url, funkce)` → `{ok: true, nazev, polozky: [{guid, titulek, odkaz, souhrn, autor, obrazek, publikovano}]}`
- `notes.json.fetch(url, funkce)` → `{ok: true, data}`
- při chybě `{ok: false, chyba}`; vždy ji uživateli ukaž

Neposílej v adrese osobní údaje uživatele. Žádná hesla ani klíče do kódu nepiš.

## 8. Kontrola před odevzdáním

- `doplnek.json` je platný JSON, `vstup` odpovídá jménu souboru a každá použitá kolekce je v něm uvedená.
- Prázdný doplněk ukáže prvek `prazdno` a poradí, co udělat.
- Mazání se ptá. Chybně zadané číslo nebo datum doplněk odmítne zprávou a nic neuloží.
- Rozepsaný formulář drž v proměnných a `onChange` pole ať vrací `false`.
- Nic nevolá funkce, které v tomto návodu nejsou.

## 9. Úplný příklad

Evidence měřidel s výpočtem spotřeby. Tento příklad je vyzkoušený, drž se jeho stavby.

{priklad}
