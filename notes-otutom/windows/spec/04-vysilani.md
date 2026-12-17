# Vysílání (Android) a Lite (Windows) – protokol `otn-cast/1`

Uzel: `cast/CastHub.java` + `cast/WebSocket.java` (bez Android API), webový klient `app/assets/cast` (společný i pro Lite).
Testy: `tests/cast.sh`.

Implementace protokolu: `core/Spake2.java` + `core/Cast.java`, `NotesOtuTom.Core/Spake2.cs` + `Cast.cs`.
Vektory: `vectors/spake2-rfc9382.txt` (RFC 9382, příloha B) a `vectors/cast-vectors.json` (`vectors/gen.sh`).
Čísla jsou big-endian. `str` = u8 délka + UTF-8, `lstr` a `bytes` = i32 délka + data (stejné jako `Wire.BufOut`).

## Kanál = heslo
- Úprava hesla: oříznout na krajích mezeru, tabulátor, CR a LF; převést na Unicode NFC. Nejméně 6 znaků.
- `w = PBKDF2-HMAC-SHA256(heslo, "otn-cast/1/kanal", 100 000 kol, 40 B) mod n` (n = řád P-256).
- Na jednom portu (6847) mohou být až 4 kanály; každý má vlastní heslo a vlastní obsah.

## Hledání
- UDP 6847, broadcast i multicast 239.255.68.47: `"OTN1"`, u8 verze, nodeId (16 B), u16 TCP port = 23 B.
- nodeId je náhodné pro každé spuštění. **Oznámení nenese nic odvozeného z hesla**: i dvoubajtová značka by
  z milionu šestimístných PINů nechala asi 15 možností a omezení pokusů by ztratilo smysl.
- Kdo slyší cizí uzel, zkusí se připojit. Začíná uzel s menším nodeId; když se do 10 s nepřipojí, zkusí to i druhý.

## Navázání (WebSocket `/ws`, binární zprávy)
| Zpráva | Směr | Obsah |
|---|---|---|
| HELLO `01` | A→B | u8 verze, nodeId A, u8 role (0 uzel, 1 prohlížeč), pA (65 B) |
| OFFER `02` | B→A | u8 verze, nodeId B, u8 počet (1–4), pro každý kanál pB (65 B) + cB (32 B) |
| CONFIRM `03` | A→B | u8 pořadí kanálu, cA (32 B) |

SPAKE2 P256-SHA256-HKDF-HMAC podle RFC 9382; identity = syrová nodeId A a B, AAD = `"otn-cast/1"` + u8 role.
A hledá kanál, u kterého sedí cB; když žádný, spojení zavře. Teprve po CONFIRM začíná šifrovaná část.

Důvod zavření WebSocketu: 4001 = vyčerpané pokusy (pošle se místo OFFER), 4002 = kanál skončil.

**Dvojí spojení:** když se dva uzly připojí navzájem naráz, zůstane spojení, které začal menší nodeId; spojení,
na kterém 20 s nic nepřišlo, nahradí nové. Prohlížeč má nodeId na každé načtení stránky nové.

**Omezení pokusů (povinné, jinak krátký PIN nechrání):**
- B počítá každé HELLO bez platného CONFIRM jako neúspěch: nejvýš 5 za minutu z jedné IP a 30 za 10 minut celkem.
- A omezuje i odchozí automatické pokusy (falešný uzel může v OFFER zkusit 4 hesla naráz): po neúspěchu čeká
  30 s a dvojnásobek až do 1 h, celkem nejvýš 10 neúspěchů za hodinu. Po změně hesla začíná znovu.

## Šifrování
- `K(A→B) = HKDF(Ke, info "otn-cast/1 A>B")`, `K(B→A) = HKDF(Ke, info "otn-cast/1 B>A")`, 32 B.
- Jedna zpráva WebSocketu = AES-256-GCM(klíč směru, nonce = 4×0 + u64 pořadí od 0). Rámec nejvýš 1 MiB.
- Chyba ověření (poškození, opakování, přehození) = zavřít spojení.

## Zprávy
| Typ | Obsah |
|---|---|
| INFO `10` | str jméno, str platforma, u16 port |
| PEERS `11` | u16 počet × (nodeId, str jméno, u8 počet × str adresa, str BLE, i32 stáří v sekundách) |
| SUMMARY `12` | u16 počet (≤ 10 000) × (id, i64 verze, writer) |
| ITEM `13` | id, u8 druh (1 text, 2 odkaz, 3 soubor), u8 smazáno, i64 verze, writer, i64 čas, str autor; nesmazané dál str název, lstr text; soubor dál sha256, i64 velikost, str typ |
| GET_FILE `14` | sha256, i64 od bajtu |
| CHUNK `15` | sha256, i64 od bajtu, bytes (≤ 64 KiB) |
| FILE_ERROR `16` | sha256 |
| PING `17`, PONG `18`, BYE `19` | – |

Neznámý typ se přeskočí. Čísla verzí, časů a velikostí jsou 0 až 2^53−1 (přesná i v JavaScriptu).

## Dorovnání obsahu
- Po navázání obě strany pošlou INFO, PEERS, SUMMARY; druhá strana pošle ITEM, které má novější nebo navíc.
- Nová verze = nejvyšší známá verze v kanálu + 1, writer = nodeId uzlu, který změnu udělal.
- Platí vyšší verze, při shodě vyšší writer (bajtově, bez znaménka). Přijatá novější položka se pošle všem ostatním
  spojením; starší nebo stejná se zahodí, takže se zprávy nezacyklí. Smazání je také verze.
- Soubor se po stažení ověří podle sha256.
- Na jeden GET_FILE přijde právě jeden CHUNK (min(64 KiB, zbytek)) nebo FILE_ERROR, **v pořadí dotazů**; naráz nejvýš
  8 nevyřízených dotazů (víc než 32 = zavřít). Prázdný soubor se vyžádá jedním dotazem a přijde prázdný CHUNK.
- Otisk, který v kanálu žádná položka nemá, dostane FILE_ERROR (jinak by šly číst soubory jiného kanálu).
- Uzly stahují soubory samy (nejmenší první, nejvýš 512 MB, na disku musí zbýt 100 MB); po FILE_ERROR zkusí za 5 s znovu.
- PING každých 15 s, bez příjmu 45 s se spojení zavře. Texty kanálu nejvýš 16 MB.

## Přenos přes BLE (jen mezi uzly)
- Druhá instance stávajícího BLE přenosu (`BleTransport` / `WinBleTransport`) s vlastními UUID, aby se nepletla s párovanými
  zařízeními: služba `6b3d2f4e-8a71-4c1d-9b62-2f7e5a1c8d51`, RX `…8d52`, TX `…8d53`. Reklama nese první 4 bajty nodeId
  (náhodné pro spuštění, nic z hesla).
- `StreamPipe`: zprávy jako u WebSocketu, každá s předponou i32 délka; délka 0 = řádné zavření (důvod se nepřenáší).
  Navázání, šifrování, limity pokusů i zprávy jsou stejné; pro limit pokusů je adresa `ble:<MAC>` (MAC se mění, drží to
  celkový limit 30 za 10 minut).
- Začíná uzel s menším začátkem nodeId, druhý až po 10 s. Jedno spojení nese jeden kanál a mezi dvěma uzly je přes BLE
  jen jedno; při jiném hesle se kanály střídají, každý se svým čekáním po neúspěchu.
- Přednost má síť: uzlu připojenému v kterémkoli kanálu, nebo prvních 20 s slyšenému v síti, se přes BLE nevolá. Síťové adresy
  si uzly řeknou v PEERS i přes BLE; jakmile síťové spojení vznikne, BLE spojení téhož kanálu se zavře.
- Soubory přes BLE jen do 2 MB, nejvýš 2 nevyřízené GET_FILE; bez příjmu se spojení zavírá až po 90 s.
- V Androidu se řídí přepínačem Bluetooth v nastavení a potřebuje oprávnění „zařízení v okolí“.

## Známá omezení
- Stránka pro prohlížeč jde po nešifrovaném HTTP. Obsah i heslo chrání SPAKE2 proti odposlechu, ne však proti
  útočníkovi, který v síti přepíše samotnou stránku. V nedůvěryhodné síti používat aplikaci.
- Uzel přijme a vytáčí jen místní adresy (privátní, link-local, 100.64/10, fc00::/7 a vlastní podsítě), ne internet.
- Server přijme jen `Host` s IP adresou a `Origin` shodný s `Host` (ochrana proti cizím webům a DNS rebindingu).
