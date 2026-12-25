# 07 – Společné štítky mých zařízení (od 0.9.33)

Jeden seznam štítků pro celou aplikaci (chaty, skupiny, poznámky). Seznam i přiřazení se synchronizují mezi zařízeními jednoho
člověka, nezávisle na členství ve skupině nebo sešitu. Kód: `core/TagSync.java` = `Core/Engine/TagSync.cs`, okno štítků
`core/TagEdit.java` = `TagEdit.cs`; společné případy `vectors/tag-sync.json`, `tag-edit.json`, `tag-hash.txt`.

## Moje zařízení
- Rámce štítků jdou jen protějšku, který je přijatý kontakt, má aplikaci ≥ 0.9.33 a **obě strany** se navzájem označily za své.
- `MY_DEVICE = 70`: `u8 verze (1)`, `u8 1/0`. Posílá se po každém `APP_INFO` a hned při změně označení.
- Neoznačenému zařízení se neposílá nic než tato odpověď ano/ne; jeho rámce štítků se zahodí.

## Řádek stavu
| Pole | Význam |
|---|---|
| kind | `m` přiřazení ke zprávě, `n` k poznámce, `d` k záznamu doplňku (od 0.9.37), `t` název v seznamu |
| id | ID zprávy nebo poznámky; u `d` `prostor/doplněk/kolekce/klíč`; u `t` prázdné |
| tag | text štítku; `key` = totéž malými písmeny, znak po znaku |
| to | jen u smazaného názvu: na co se přejmenoval |
| updated | čas změny v ms; `1` = štítek z doby před synchronizací |
| deleted | smazáno (řádek zůstává) |

- `pos` = prvních 16 bajtů SHA-256 z `kind \0 id \0 key` (hex). `hash` = prvních 8 bajtů SHA-256 (i64 BE) z
  `kind \0 id \0 tag \0 to \0 updated \0 deleted(1/0)`.
- Platí novější `updated`; při shodě smazaný, pak větší `tag`, pak větší `to`.
- Smazaný název smaže všechna starší přiřazení, s `to` je převede. Platí i pro přiřazení, která dorazí později.
- Řádky s `updated` víc než 24 h v budoucnu a s neplatnou délkou se zahodí.
- Smazání zprávy jen v tomto zařízení štítky nesmaže. Štítek k neznámé zprávě se uloží a ukáže se, až zpráva dorazí.

## Porovnání: TAG_STATE = 68
`u8 verze (1)`, `u8 druh`. Přihrádka = první bajt `pos` (256). Součet = XOR otisků.

| Druh | Obsah | Odpověď |
|---|---|---|
| 0 SUM | `i64` součet všeho | při neshodě SUMS |
| 1 SUMS | 256× `i64` | za každou odlišnou přihrádku KNOWN |
| 2 KNOWN | `u8` přihrádka, `u16` n, n× (`pos` 16 B, `i64 updated`, `i64 hash`), nejvýš 2000 | novější řádky v TAG_DATA, chybějící ve WANT |
| 3 WANT | `u16` n, n× `pos` | TAG_DATA |

Začíná zařízení s menším ID: po přijetí `MY_DEVICE` a po vlastním označení.

## Změny: TAG_DATA = 69
`u8 verze (1)`, `u16` n, n× (`u8 kind`, `str(64) id` (u `d` `str(255)`), `str(255) tag`, `str(255) to`, `i64 updated`, `u8 deleted`). Odesílatel dává nejvýš
40 řádků na rámec, aby prošly i přes Bluetooth. Příjemce pošle zpět, co z přijatého teprve vyplynulo (převod starších přiřazení),
a vše změněné předá ostatním svým zařízením.

## Štítky záznamů doplňků (od 0.9.37)
- Řádky `d` se posílají a počítají do součtů jen u protějšku ≥ 0.9.37. Starší je nezná, proto se mu součty počítají bez nich.
- Čtou se rovnou ze stavu spojeného s `plugin_data`: smazaný záznam se nepočítá a po obnovení má štítky zpět.
- Doplněk je používá přes `notes.tags` (05-doplnky.md). Jsou osobní, členům sdíleného doplňku se neposílají.
- Převzetí štítků, které si doplněk vedl sám (`adopt`): čas `1`, jde opakovat a řádek, který už existuje (i smazaný), nechá být. Když je název
  ve společném seznamu smazaný, převezme se s aktuálním časem, aby se štítek neztratil. Případy `prevzeti` v `vectors/tag-sync.json`.
