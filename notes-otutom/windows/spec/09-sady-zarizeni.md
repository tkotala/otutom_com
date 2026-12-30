# 09 – Sady zařízení (od 0.9.45)

Komu se sdílí skupina, sešit, doplněk nebo projekt úkolů najednou. Kód: `core/DeviceSets.java` = `Core/Engine/DeviceSets.cs`
(výběr, rámce, společné případy `vectors/device-sets.json`), `Engine.java` oddíl „sady zařízení“ = `Engine.DeviceSets.cs`.

## Sady
- **Moje zařízení** (`mine`) je vždy: zařízení označená oboustranně jako moje (07-stitky.md). Její zařízení se neukládají.
- Další sady mají název a vybraná zařízení, i cizí. Toto zařízení je v nové sadě předem zaškrtnuté.
- O sadách vědí jen moje zařízení. Cizí dostane obyčejnou pozvánku a potvrdí ji v chatu jako dosud.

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
