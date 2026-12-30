# 09 – Sady zařízení (od 0.9.45)

Komu se sdílí skupina, sešit, doplněk nebo projekt úkolů najednou. Kód: `core/DeviceSets.java` = `Core/Engine/DeviceSets.cs`
(výběr, rámce, společné případy `vectors/device-sets.json`), `Engine.java` oddíl „sady zařízení“ = `Engine.DeviceSets.cs`.

## Sady
- **Moje zařízení** (`mine`) je vždy: zařízení označená oboustranně jako moje (07-stitky.md). Její zařízení se neukládají.
- Další sady mají název a vybraná zařízení, i cizí. Toto zařízení je v nové sadě předem zaškrtnuté.
- Řádky stavu vidí jen moje zařízení. Cizí člen zná podepsanou sestavu (níže); do skupin dostane obyčejnou pozvánku a potvrdí ji v chatu jako dosud.

## Řádek stavu
`kind`, `set`, `id`, `name`, `updated`, `deleted`; klíč `kind:set:id`. Platí novější `updated`, při shodě smazaný, pak větší `name`.

| kind | set | id | Význam |
|---|---|---|---|
| `s` | ID sady (32 hex) | prázdné | sada a její název (nejvýš 64 znaků) |
| `d` | ID sady | ID zařízení | zařízení v sadě |
| `g` | `mine` nebo ID sady | ID skupiny | co sada sdílí |
| `x` | prázdné | `skupina/zařízení` | zařízení bylo odebráno ručně nebo samo odešlo |
| `p` | prázdné | `skupina/zařízení` | zařízení má přístup i přímo, nejen ze sady (od 0.9.54) |

- Prostor doplňku sloučený do jiného (05-doplnky.md) se při čtení převede na ten společný.
- Čas nové změny je vždy vyšší než nejvyšší uložený, aby neprohrála kvůli opožděným hodinám.

## Použití
- Spouští se spolu se slučováním doplňků (1,5 s po startu, spojení, změně sady…). Kdo je v sadě a ve skupině chybí, dostane pozvánku od kteréhokoli
  mého zařízení, které je členem. Neplatí to, když je řádek `x` stejně starý nebo novější než zařazení zařízení i sdílení položky.
- Pozvánku od mého zařízení do toho, co sada tomuto zařízení dává, přijme aplikace sama, i když dorazila dřív než stav sady. Odmítnutou ne.
- Sada sama nikoho neodebírá. Kdo změnou sady přijde o přístup (a nedává mu ho jiná sada), na toho se obrazovka zeptá: odebrat, nebo přístup nechat.
- Odebraný kontakt zmizí ze všech pojmenovaných sad.

## DEVICE_SETS = 71
Jen mezi mými zařízeními s verzí ≥ 0.9.45. `u8 verze (1)`, `u8 druh`:
- `0` součet: `i64` = XOR otisků všech řádků (prvních 8 bajtů SHA-256 z `kind:set:id \0 name \0 updated \0 deleted`).
- `1` řádky: `u16` n, n× (`u8 kind`, `str(32) set`, `str(255) id`, `str(255) name`, `i64 updated`, `u8 deleted`), nejvýš 40 na rámec.
Součet pošlou obě strany po `MY_DEVICE`; komu nesedí, pošle všechny své řádky. Změnu dostanou ostatní moje připojená zařízení hned.

## Doplňky v Přístupech a v sadě (0.9.46)

- Doplněk se pozná podle id, ne podle jména skupiny: ta si drží jméno z doby nasdílení (Lidé = dnešní Vděčnost). Ukazuje se jméno nainstalovaného balíčku.
- Odinstalovaný doplněk se ke sdílení nenabízí. Když se jeho data ještě sdílejí, jsou zvlášť v oddíle „Odinstalované doplňky“; jdou jen ukončit, po dotazu. Samo se nic nemaže.

## Přímý přístup a vypnutí jen tady (0.9.54)
- Zařízení má vše ze svých sad, kromě toho, co se mu vypnulo (`x`), a k tomu to, co dostalo přímo.
- Přímý přístup = člen, kterého žádná sada nekryje. Jakmile ho nějaká sada krýt začne (změna sady, zařízení začne být moje), zapíše se řádek `p`, aby o přístup odebráním ze sady nepřišel. Odebrání nebo odchod ho smaže.
- Vypnutí jen tady = odebrání a řádek `x`; zapnutí `x` smaže a zařízení pozve. V sadě je u zařízení vidět „nemá: …“ s tlačítkem Vrátit.
- Starší verze řádek `p` neznají: neposílá se jim a nepočítá se jim do součtu.
- Rozpracované změny detailu zařízení drží `core/DeviceAccess.java` = `Core/Engine/DeviceAccess.cs`, společné případy `vectors/device-access.json`. Zapisují se až po Uložit.
- Moje zařízení, které druhá strana ještě nepotvrdila, nic nedává ani nekryje.

## Společné potvrzení sestavy (0.9.55)
Sada je použitelná, až o všech členech vědí a souhlasí všichni. Kód: `core/SetRoster.java` = `Core/Engine/SetRoster.cs` (čistá pravidla, společné případy
`vectors/set-roster.json`, podpisy `vectors/set-roster-signed.txt`), `Engine.java` oddíl „sestava sady“ = `Engine.SetRoster.cs`.

- **Řádky `device_sets` jsou jen potvrzený stav.** Nové zařízení (i nová sada) dostane řádek až po potvrzení, s časem `at` ze sestavy, aby ho všechna moje zařízení
  zapsala stejně. Starší verze tak dostávají jen potvrzené a součet jim sedí.
- Pozvánky a automatické přijetí vycházejí jen z platné sestavy. Co se kryje a o co kdo přijde (`Covers`, `Losses`, `Directs`), se počítá z řádků jako dosud.

### SET_ROSTER = 72, jen verze ≥ 0.9.55
`u8 verze (1)`, `u8 druh`: `0` součet `i64` (XOR prvních 8 bajtů SHA-256 těl záznamů), `1` záznamy `u16` n × (`bytes` tělo, `bytes` podpis).
Podpis ECDSA P-256/SHA-256 je nad `"notes-set-roster-1\0"` + tělo. Tělo: `u8 typ`, `str(32) sada`, `i64 rev`, `str(64) podepsaný`, `bytes klíč`, dál podle typu:
- `1` sestava: `str název`, `i64 at`, `i64 base`, `u16` × člen (`str ID`, `str jméno`, `bytes klíč`, `u8 nově přidaný`), `u16` × `str` vlastník. Otisk = SHA-256 těla. U `mine` jsou vlastníci všichni členové.
- `2` souhlas, `3` odmítnutí: `str(64)` otisk sestavy. Odmítnutí má přednost.
- `4` odebrání: `str(64)` zařízení, nebo `*` = celá sada. Podepíše ho vlastník, nebo zařízení samo.
- `5` název a jména sdílených položek pro cizí členy; `rev` = čas, platí novější.

### Co platí
- Zbývající členové sestavy = členové bez odebraných. Odebrání platí pro sestavy s `rev` ≤ jeho `rev` a také pro novější návrh, který o něm nevěděl (`base` ≤ `rev` odebrání a zařízení v něm není „nově přidané“).
- Platná je nejvyšší (`rev`, otisk) sestava, kterou potvrdili všichni zbývající a která neztrácí nikoho z předchozí platné. Čekající je nejvyšší nad ní, pokud někoho přidává.
- Sestava sama nikoho nevynechává. Ztracené nebo vypnuté zařízení proto nic nezasekne: odebere se bez jeho potvrzení a souhlasy ostatních platí dál.
- Bez dotazu se souhlasí jen tehdy, když v návrhu není nikdo, koho uživatel na tomto zařízení ještě neschválil. Kdo mezitím v sadě nebyl, ptá se znovu.
- Přebitý souběžný návrh vidí jeho autor a může ho poslat znovu.
- `mine` má pevné ID. Zařízení bere jen sestavy, kde samo je, a jen od svých zařízení. Návrh vznikne, jakmile se dvě zařízení označí navzájem; dvě skupiny mých zařízení se spojí sjednocením.
- Vyřazení z `mine` zruší označení i na ostatních mých zařízeních; vyřazené zařízení zruší svoje označení všech.
- Kdo smí co: moje sady mění jen moje zařízení (označená navzájem nebo potvrzená v `mine`); cizí sadu jen vlastník ze známé sestavy, nebo návrh, který některý vlastník potvrdil.
- Sady z dřívějška se navrhnou samy. Do potvrzení nikdo o nic nepřijde a nikdo nový nic nedostane. Verze < 0.9.55 potvrdit neumí, čeká se na aktualizaci.
