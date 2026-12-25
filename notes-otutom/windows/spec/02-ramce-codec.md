# 02 – Rámce, přenosová vrstva a kodek

Zdroj pravdy je kód v tomto repozitáři. Všechny cesty jsou relativní ke kořeni repozitáře.
Popisuje se binární formát na drátě (big-endian), payloady rámců a přesné bajty, které se podepisují.

Základní zdrojové soubory:

- `app/java/com/otutom/notes/core/Protocol.java` – čísla typů rámců, limity, příznaky a stavy.
- `app/java/com/otutom/notes/core/Wire.java` – rámování streamu, `Hello`, `BufOut`/`BufIn`, `str`/`lstr`.
- `app/java/com/otutom/notes/net/Connection.java` – HELLO handshake, šifrované rámce, PING.
- `app/java/com/otutom/notes/net/Codec.java` – serializace skupin, pozvánek, poznámek a synchronizace.
- `app/java/com/otutom/notes/net/Engine.java` – payloady sestavované přímo v Engine (TEXT, RECEIPT, kontakty, párování, soubory, APP_INFO atd.).
- `app/java/com/otutom/notes/core/Crypto.java` – veřejné klíče, peer ID, podpisy, hexy.
- `tests/CodecTest.java`, `tests/CoreTest.java` – testovací hodnoty.

## 0. Značení typů

| Zápis | Význam |
|---|---|
| `u8` | 1 bajt, bez znaménka (zapisuje se nízkých 8 bitů, čte se unsigned 0..255). |
| `u16 BE` | 2 bajty, big-endian, unsigned (Java `DataOutputStream.writeShort` / `readUnsignedShort`). |
| `i32 BE` | 4 bajty, big-endian, signed two's complement (Java `writeInt`/`readInt`). |
| `i64 BE` | 8 bajtů, big-endian, signed two's complement (Java `writeLong`/`readLong`). |
| `bytes(max)` | `i32 BE` délka `n` + `n` bajtů dat. Při kódování `null` znamená `n = 0` (žádné bajty). Při dekódování se vyžaduje `0 <= n <= max`, jinak `IOException("bad byte length " + len)`. |
| `raw` | bajty bez délkového prefixu. |
| `str(max)` | `u8` délka `n` + `n` bajtů UTF-8. Přesné chování viz kapitola 2. Při dekódování se vyžaduje `n <= max` (kontroluje se proti parametru `max`, nikoli proti 255). |
| `lstr(max)` | `i32 BE` délka `n` + `n` bajtů UTF-8. Přesné chování viz kapitola 2. Při dekódování se vyžaduje `0 <= n <= max * 3`. |
| `hex32` | řetězec 32 znaků malých hex číslic `[0-9a-f]{32}`, tedy 16 bajtů binárně. |
| `sig` | `bytes(200)` – podpis ECDSA. |

Všechna celá čísla jsou big-endian. Zdroj: `Wire.java:123-271`.

## 1. Rámcování spojení

### 1.1 Stream a délkový prefix

Každý rámec na TCP/BLE streamu je:

```text
i32 BE délka (len)
len bajtů: raw rámce
```

- `Wire.writeRaw(out, data)`: odmítne `data == null`, `data.length == 0` nebo `data.length > Wire.MAX_FRAME (1_300_000)`; zapíše `i32 BE data.length`, data a `flush()`. (`Wire.java:43-48`)
- `Wire.readRaw(in, max)`: přečte `i32 BE len`; vyžaduje `0 < len <= max`; přečte přesně `len` bajtů. (`Wire.java:35-41`, `50-56`, `66-73`)
- `Wire.MAX_FRAME = 1_300_000`; `Wire.MAX_HELLO = 1024`. (`Wire.java:16-17`)

### 1.2 HELLO (jediný nešifrovaný rámec)

HELLO se posílá jako první, ještě bez šifrování, přes `Wire.writeRaw(out, hello.encode())`. Přijímá se přes `Wire.readRaw(in, Wire.MAX_HELLO)` (max 1024 bajtů celého raw rámce). (`Connection.java:116-120`)

`Wire.Hello.encode()` vytvoří `raw`:

| Pořadí | Pole | Typ / velikost | Poznámka |
|---|---|---|---|
| 1 | typ rámce | `u8` = `Protocol.HELLO` = 1 | `BufOut(Protocol.HELLO)` (`Wire.java:93,127-131`) |
| 2 | verze | `u16 BE` = `Protocol.VERSION` = 1 | dekodér odmítne jinou (`Wire.java:94,109-110`) |
| 3 | veřejný klíč | `bytes(65)` | P-256 uncompressed: `0x04 || X(32) || Y(32)`; dekodér volá `Crypto.decodePublic`, tedy musí mít přesně 65 bajtů a první bajt `0x04` (`Wire.java:95,111-112`, `Crypto.java:35,67-94`) |
| 4 | jméno | `str(64)` | `Protocol.MAX_NAME = 64` (`Wire.java:96,113`) |
| 5 | TCP port | `i32 BE` | `Engine.hello` posílá `NetInfo.DEFAULT_PORT`; dekodér při hodnotě mimo 0..65535 vrátí 0 (`Wire.java:97,114,118`; `Engine.java:435-439`) |
| 6 | nonce | `bytes(16)` | `Engine` posílá 16 náhodných bajtů `Crypto.random(16)`; dekodér vyžaduje max 16 (`Wire.java:98,115`; `Engine.java:437-438`) |
| 7 | flags | `i32 BE` | `Protocol.FLAG_LAN = 1` nebo `Protocol.FLAG_BT = 2` (`Wire.java:99,116`; `Engine.java:271,375,437`, `Protocol.java:78-79`) |

Dekodér navíc vyžaduje `remaining() == 0` (žádné trailing bajty). (`Wire.java:117-119`)

`Wire.parse(raw)` rozdělí raw na `type = raw[0] & 0xFF` a `payload = raw[1..]`. (`Wire.java:30-33`)

### 1.3 Šifrované rámce po handshake

Po HELLO se odvozují klíče:

- `shared = ECDH P-256` (společné tajemství, `Crypto.sharedSecret`; výstup je 32bajtový shared secret JCE).
- `salt = SHA-256(initiatorNonce || responderNonce)`.
- `outInfo = UTF-8("vatra/1/" + localId + "/" + peerId)`.
- `inInfo = UTF-8("vatra/1/" + peerId + "/" + localId)`.
- `outKey = HKDF-SHA256(shared, salt, outInfo)`, `inKey = HKDF-SHA256(shared, salt, inInfo)`, každý 32 bajtů.
- `HKDF` je jednobloková varianta: `PRK = HMAC-SHA256(salt, ikm)`, výstup `HMAC-SHA256(PRK, info || 0x01)`; prázdný/null salt se nahradí 32 nulovými bajty. (`Wire.java:274-282`; `Crypto.java:126-134`)
- `localId` a `peerId` jsou 32znakové malé hex ID (viz 1.4). Iniciátor má `initN = vlastní hello.nonce`, `respN = peer.nonce`; responder naopak. Parametr `initiator` v `deriveSession` se v těle nepoužívá. (`Connection.java:127-134`; `Wire.java:274-282`)
- „Iniciátor“ = strana, která spojení otevřela: u TCP odchozí `connect` (`Engine.java:1046-1048`, `initiator = true`), strana přijímající (`accept`) má `initiator = false` (`Engine.java:372-374`); u BLE ho určuje transportní vrstva (`onBleStream(..., initiator)`, `Engine.java:267-270`). Obě strany pošlou HELLO ihned po otevření spojení (nečekají na HELLO protistrany), `Connection.java:116-117`.
- `shared` je přesně výstup JCE `KeyAgreement("ECDH").generateSecret()` pro P-256, tj. 32 bajtů X-ové souřadnice sdíleného bodu (bez další KDF). (`Crypto.java:101-106`)

Formát raw rámce po handshake (uvnitř délkového prefixu z 1.1):

| Pořadí | Pole | Typ / velikost | Poznámka |
|---|---|---|---|
| 1 | typ rámce | `u8` | hodnota z `Protocol` (viz 3) |
| 2 | nonce | 12 bajtů | náhodný `Crypto.random(12)` pro každý rámec |
| 3 | ciphertext + tag | `n + 16` bajtů | AES-256-GCM, key = `outKey`/`inKey`, nonce = 12 bajtů, AAD = jediný bajt `(byte) type`, tag 128 bitů připojený na konec (Java JCE `AES/GCM/NoPadding`) |

Celý raw rámec musí mít alespoň `1 + 12 + 16 = 29` bajtů; jinak příjemce hlásí `short frame`. Maximální délka raw rámce je `Wire.MAX_FRAME = 1_300_000` (kontroluje `writeRaw` při odesílání a `readRaw` při příjmu; platí tedy pro celý raw rámec včetně typu, nonce a tagu, takže plaintext může mít nejvýše 1_300_000 − 29 bajtů). (`Connection.java:150-174`, `176-205`; `Crypto.java:136-148`; `Wire.java:16,43-48`)

Payload předaný do `onFrame(type, payload)` je už dešifrovaný a **neobsahuje** typový bajt rámce. Typ rámce je předán zvlášť. (`Connection.java:155-167`; `Engine.java:581-698`)

### 1.4 Kryptografické konvence použité v kodeku

- Veřejný klíč: 65 bajtů `0x04 || X(32 big-endian) || Y(32 big-endian)` pro secp256r1/P-256. (`Crypto.java:35,67-94`)
- `peerId(pub) = lowercase_hex( SHA-256(pub)[0..15] )` – prvních 16 bajtů hashe, 32 hex znaků. (`Crypto.java:175-178,191-200`)
- `hex(bytes)`: malé hex znaky `0-9a-f`; `unhex(s)` přijímá i velká písmena (`Character.digit(c,16)`), vyžaduje sudou délku; neplatný znak nebo lichá délka vyhodí `IllegalArgumentException("hex")`. (`Crypto.java:191-212`)
- Podpis: ECDSA P-256 se SHA-256 (`Signature.getInstance("SHA256withECDSA")`), výstup je ASN.1 DER kódování ECDSA podpisu. `Crypto.verify` vrací `false` pro `null`/prázdný podpis a při jakékoli výjimce; jinak ověřuje DER podpis. (`Crypto.java:150-167`)
- V drátovém formátu jsou podpisy vždy jako `bytes` (i32 délka + DER bajty), dekodéry povolují max 200 bajtů.
- ID zpráv/skupin/sešitů/poznámek/příloh jsou 16 náhodných bajtů zapsané jako 32 malých hex znaků (`Engine.randomId()` = `Crypto.hex(Crypto.random(16))`). (`Engine.java:4098-4100`)

## 2. Serializace `Wire.BufOut` / `Wire.BufIn`

`Wire.BufOut(int type)` vždy nejdřív zapíše jeden typový bajt `type` (přes `DataOutputStream.writeByte`). Pokud kód volá `new Wire.BufOut(0)`, vznikne první bajt `0x00`; tento bajt se:

- **zachová** v kanonických datech pro podpis (tam je úmyslně součástí podepisovaného pole),
- **odstraní** pomocí `dropType(...)` nebo ručním `Arrays.copyOfRange(raw,1,...)` při stavbě payloadu rámce.

`dropType(byte[] withType)` (`Engine.java:4102-4107`) vrátí kopii od indexu 1; pro `null` nebo prázdné pole vrátí prázdné pole. `Codec` totéž dělá ručně (`raw.length - 1`, kopie od indexu 1). (`Wire.java:123-213`; `Codec.java:82-100,154-166,215-226`; `Engine.java:4102-4107`)

### 2.1 Jednotlivé metody `BufOut`

| Metoda | Zápis na drátě |
|---|---|
| `u8(v)` | 1 bajt: `v & 0xFF`. |
| `u16(v)` | 2 bajty big-endian: `(v >>> 8) & 0xFF`, `v & 0xFF`. |
| `i32(v)` | 4 bajty big-endian. |
| `i64(v)` | 8 bajtů big-endian. |
| `bytes(b)` | Pokud `b == null`, nahradí se prázdným polem. Zapíše `i32 BE b.length` a pak všech `b.length` bajtů. |
| `raw(b)` | Zapíše bajty `b` přímo, bez délky. |
| `str(s, max)` | Viz 2.2. |
| `lstr(s, max)` | Viz 2.2. |
| `finish()` | `flush()` a vrátí celý obsah včetně počátečního typového bajtu. |
| `size()` | Aktuální počet bajtů v bufferu. |

### 2.2 Přesné `str` a `lstr`

#### `BufOut.str(String s, int max)` (`Wire.java:167-179`, `193-205`)

1. `s == null` se nahradí `""`.
2. Zavolá se `fitUtf8(s, maxChars = max, maxBytes = Math.min(max, 255))`:
   - `end = min(s.length(), maxChars)`, kde `s.length()` je počet UTF-16 code unitů (ne Unicode code pointů).
   - Pokud `0 < end < s.length()` a `s.charAt(end - 1)` je high surrogate, `end--` (nesmí se rozříznout surrogate pár na hranici `maxChars`).
   - Iteruje code pointy od `i = 0` dokud `i < end`; pro každý spočítá UTF-8 délku `n` (1 pro `<0x80`, 2 pro `<0x800`, 3 pro `<0x10000`, jinak 4). Pokud by `bytes + n > maxBytes`, vrátí `s.substring(0, i)`; jinak přičte `n` a `i += Character.charCount(cp)`.
   - Jinak vrátí `s.substring(0, end)`.
3. Výsledek se zakóduje do UTF-8 (`StandardCharsets.UTF_8`).
4. Zapíše `u8 délka_v_bajtech` (musí být <= 255; proto omezení `maxBytes <= 255`), pak UTF-8 bajty.

Poznámka: `str` tedy ořezává **současně** na `max` UTF-16 znaků a na `min(max,255)` bajtů UTF-8, vždy na hranici code pointu. Všechna volání v kódu mají `max <= 200` (64, 80, 128, 200, 32), takže `maxBytes = max`.

#### `BufOut.lstr(String s, int max)` (`Wire.java:181-190`)

1. `s == null` se nahradí `""`.
2. Pokud `s.length() > max`, provede se `s = s.substring(0, max)` – omezení je v UTF-16 code unitech, může teoreticky rozříznout surrogate pár (kód to neřeší); osamocený surrogate pak `String.getBytes(UTF_8)` zakóduje jako jeden bajt `0x3F` (`?`). Příjemce limit kontroluje až v bajtech (`max * 3`), nikoli ve znacích.
3. Zakóduje do UTF-8.
4. Zapíše `i32 BE délka_v_bajtech` a pak UTF-8 bajty.

#### `BufIn.str(int max)` (`Wire.java:243-249`)

Přečte `u8` délku `n`; pokud `n > max`, vyhodí `IOException("bad string length")`; přečte `n` bajtů a dekóduje jako UTF-8 (`new String(b, StandardCharsets.UTF_8)`). Povoluje tedy `n` až do 255 podle bajtového parametru, bez ohledu na počet znaků.

#### `BufIn.lstr(int max)` (`Wire.java:251-262`)

Přečte `i32 BE` délku `n`; pokud `n < 0 || (long)n > (long)max * 3`, vyhodí `IOException("bad long string length " + n)`; přečte `n` bajtů a dekóduje jako UTF-8. Limit je `max * 3` bajtů, ne `max * 4`.

### 2.3 Ostatní metody `BufIn`

| Metoda | Chování |
|---|---|
| `u8()` | `readUnsignedByte()` – 0..255. |
| `u16()` | `readUnsignedShort()` – 0..65535 big-endian. |
| `i32()` | `readInt()` – signed 32-bit BE. |
| `i64()` | `readLong()` – signed 64-bit BE. |
| `bytes(max)` | Přečte `i32 BE n`; `n < 0 || n > max` → IOException; přečte přesně `n` bajtů. |
| `fixed(len)` | Přečte přesně `len` bajtů bez délky. |
| `remaining()` | Počet dosud nepřečtených bajtů (`available()`). |
| `requireEnd()` | Pokud `remaining() != 0`, vyhodí `IOException("trailing bytes")`. |

Všechny `BufIn` metody při předčasném konci vyhodí `EOFException` (přes `DataInputStream`/`readFully`). (`Wire.java:224-270`)

## 3. Konstanty `Protocol.java`

Zdroj: `app/java/com/otutom/notes/core/Protocol.java:4-99`.

### 3.1 Typy rámců

| Konstant | Hodnota | Význam / kde se používá |
|---|---:|---|
| `VERSION` | 1 | Verze protokolu (HELLO a hlavičky payloadů). |
| `HELLO` | 1 | První nešifrovaný rámec. |
| `PING` | 10 | Keepalive požadavek (payload `i64` čas v ms, viz 4.3). |
| `PONG` | 11 | Odpověď na PING (echo payloadu). |
| `CONTACT_REQUEST` | 20 | Žádost o přidání kontaktu. |
| `CONTACT_ACCEPT` | 21 | Přijetí kontaktu. |
| `CONTACT_DECLINE` | 22 | Odmítnutí žádosti. |
| `PROFILE` | 23 | Změna jména zařízení. |
| `PAIR_COMMIT` | 24 | Párování: závazek `SHA-256(...)`. |
| `PAIR_NONCE` | 25 | Párování: nonce respondera. |
| `PAIR_REVEAL` | 26 | Párování: odkrytí nonce iniciátora. |
| `PAIR_CANCEL` | 27 | Párování: zrušení. |
| `PAIR_CONFIRM` | 28 | Párování: potvrzení kódu uživatelem. |
| `CONTACT_REMOVED_FRAME` | 29 | Druhé zařízení mě odebralo. |
| `TEXT` | 30 | Přímá zpráva + metadata přílohy. |
| `ATTACH` | 31 | **NEPOUŽÍVÁ SE** – v kódu není žádná serializace ani handler. |
| `RECEIPT` | 32 | Potvrzení doručení. |
| `GROUP_INVITE` | 40 | Pozvánka do skupiny/sešitu. |
| `GROUP_POST` | 41 | Příspěvek ve skupině. |
| `GROUP_ACCEPT` | 42 | Přijetí pozvánky členem. |
| `GROUP_MEMBERS` | 43 | Podepsaný seznam členů. |
| `GROUP_LEAVE` | 44 | Odchod člena. |
| `GROUP_HISTORY_BEGIN` | 45 | Začátek dávkového backfillu historie. |
| `GROUP_HISTORY_END` | 46 | Konec backfillu historie. |
| `GROUP_KICK` | 47 | Odebrání člena ze skupiny. |
| `MESSAGE_DELETE` | 48 | Smazání zprávy na všech zařízeních. |
| `SYNC_REQUEST` | 50 | Žádost o doplnění chybějících příspěvků skupin. |
| `APP_INFO` | 52 | Verze aplikace protějšku. |
| `NOTE_DATA` | 54 | Poznámka (data + podpis). |
| `NOTE_SYNC_REQUEST` | 55 | Žádost o doplnění poznámek (sešit + známé verze). |
| `NOTE_FILE_REQUEST` | 56 | Žádost o soubor vložený v poznámce. |
| `NOTE_FILE_CHUNK` | 57 | Blok souboru poznámky. |
| `NOTE_FILE_END` | 58 | Konec souboru poznámky + SHA-256. |
| `NOTE_FILE_ERROR` | 59 | Chyba přenosu souboru poznámky. |
| `FILE_REQUEST` | 60 | Žádost o přílohu zprávy. |
| `FILE_CHUNK` | 61 | Blok přílohy zprávy. |
| `FILE_END` | 62 | Konec přílohy zprávy + SHA-256. |
| `FILE_ERROR` | 63 | Chyba přenosu přílohy zprávy. |
| `PLUGIN_*` | 64–67 | Data a balíčky doplňků (od 0.9.10), viz 05-doplnky.md. |
| `TAG_STATE` | 68 | Společné štítky: porovnání stavu (od 0.9.33), viz 07-stitky.md. |
| `TAG_DATA` | 69 | Společné štítky: změny. |
| `MY_DEVICE` | 70 | Označil jsem toto zařízení za své? |

Poznámka: `Engine.onFrame` (`Engine.java:582-698`) obsluhuje všechny uvedené typy kromě `HELLO` (řeší handshake v `Connection`) a `ATTACH` (nemá `case`, spadne do `default` a jen se zaloguje „Neznámý rámec“). `PING` → odpověď `PONG` se stejným payloadem, `PONG` se ignoruje (`Engine.java:586-591`). Libovolný neznámý typ se tedy tiše ignoruje (spojení se nezavře). Výjimka vyhozená handlerem (např. špatná verze, `requireEnd`, překročený limit) se jen zaloguje a rámec se zahodí; spojení zůstává otevřené (`Engine.java:694-697`). Před zpracováním typů TEXT, RECEIPT, SYNC_REQUEST, NOTE_SYNC_REQUEST, APP_INFO a FILE_REQUEST odešle `noticeIfRemoved` rámec `CONTACT_REMOVED_FRAME`, pokud protistrana není mezi kontakty (max jednou za 60 s na peera; `Engine.java:2601-2622`).

### 3.2 Limity

| Konstant | Hodnota | Kde se prosazuje |
|---|---:|---|
| `MAX_TEXT` | 8 000 | `lstr(MAX_TEXT)` v TEXT i GROUP_POST (`Engine.java:2006,2192`; `Codec.java:41,90,119`). |
| `MAX_NOTE_TITLE` | 200 | `str(200)` v NOTE_DATA (`Codec.java:615,640,668`). |
| `MAX_NOTE_CONTENT` | 180 000 | `lstr(180000)` v NOTE_DATA (`Codec.java:616,641,669`). |
| `MAX_NOTE_SYNC_IDS` | 1 000 | Max počet záznamů na sešit v `NOTE_SYNC_REQUEST` (`Codec.java:696,719`). |
| `MAX_NAME` | 64 | `str(64)` jména (`Codec.java:39,88,155,310,585,620,671`; `Engine.java:1702,1755,1817`). |
| `MAX_GROUP_NAME` | 80 | `str(80)` název skupiny (`Codec.java:154,174,203,221,260`). |
| `MAX_FILE_NAME` | 200 | `str(200)` jméno přílohy (`Codec.java:44,93,122`; `Engine.java:2008,2194`). |
| `DEFAULT_ATTACHMENT_LIMIT` | 1 000 000 | Výchozí uživatelský strop příloh (nastavení `Prefs`), technicky se v tomto kodeku nekontroluje jako limit rámce. |
| `MAX_ATTACHMENT` | 40 000 000 | Technický strop; dekodéry TEXT a GROUP_POST odmítnou `attSize < 0 || attSize > 40_000_000`; přijímač souborů odmítne větší přenos (`Engine.java:3552,3980`; `Codec.java:53`; `Engine.java:2202`). |
| `FILE_CHUNK_SIZE` | 16 384 | Velikost čtecího bufferu pro soubory; přijímač povoluje `bytes(FILE_CHUNK_SIZE + 1024)` = max 17 408 bajtů na blok (`Engine.java:3519,3541,3934,3968`; `Protocol.java:73`). |
| `MAX_GROUP_MEMBERS` | 100 | Max počet členů v INVITE a MEMBERS (`Codec.java:181,255`). |
| `MAX_SYNC_IDS` | 100 | Max známých ID na skupinu v SYNC_REQUEST (`Codec.java:542,573`). |
| `MAX_SYNC_SEND` | 50 | **V této části kódu se nepoužívá** (nikde v `Codec.java`/`Engine.java` pro rámce). |

### 3.3 Příznaky a stavy

| Konstant | Hodnota | Význam |
|---|---:|---|
| `FLAG_LAN` | 1 | Cesta LAN/Tailscale (HELLO flags, RECEIPT). |
| `FLAG_BT` | 2 | Cesta Bluetooth/BLE (HELLO flags, RECEIPT). |
| `CONTACT_PENDING` | 0 | Čekající žádost o kontakt. |
| `CONTACT_ACCEPTED` | 1 | Přijatý kontakt. |
| `CONTACT_REMOVED` | 2 | Odebráno druhou stranou. |
| `MEMBER_INVITED` | 0 | Člen pozvaný, ještě nepřijal. |
| `MEMBER_JOINED` | 1 | Aktivní člen. |
| `MEMBER_LEFT` | 2 | Člen odešel/odebrán. |
| `STATE_INCOMING` | 0 | Příchozí zpráva. |
| `STATE_QUEUED` | 1 | Ve frontě. |
| `STATE_SENT` | 2 | Odesláno. |
| `STATE_DELIVERED` | 3 | Doručeno (LAN potvrzenka). |
| `STATE_DELIVERED_BT` | 5 | Doručeno potvrzenkou přes BLE. |
| `STATE_FAILED` | 4 | Selhalo. |

## 4. HELLO, PING a PONG

### 4.1 HELLO payload

Payload (bez typového bajtu) je po `Wire.parse` / `Hello.decode`:

| Pořadí | Pole | Typ | Hodnota / validace |
|---|---|---|---|
| 1 | verze | `u16 BE` | musí být 1, jinak `IOException("protocol version " + ver)`. |
| 2 | pub | `bytes(65)` | 65 bajtů, `0x04` + X + Y; `Crypto.decodePublic` validuje. |
| 3 | name | `str(64)` | jméno zařízení. |
| 4 | tcpPort | `i32 BE` | sender `NetInfo.DEFAULT_PORT`; dekodér normalizuje mimo 0..65535 na 0. |
| 5 | nonce | `bytes(16)` | 16 náhodných bajtů. |
| 6 | flags | `i32 BE` | `FLAG_LAN (1)` nebo `FLAG_BT (2)`. |

Zdroj: `Wire.java:91-120`; `Engine.java:435-439`; `Connection.java:116-120`.

### 4.2 PING / PONG

`Connection.ping()` (`Connection.java:207-211`):

- Vytvoří `new Wire.BufOut(Protocol.PING).i64(System.currentTimeMillis())`, tedy raw `[0x0A][i64 BE čas_ms]`.
- Do `send(Protocol.PING, payload)` předá payload **bez** typového bajtu: `i64 BE System.currentTimeMillis()` (8 bajtů). (`Connection.java:209-210`)
- `Engine.onFrame` na `PING` pošle `PONG` se **stejným** payloadem (`c.send(Protocol.PONG, payload)`). Na `PONG` nedělá nic. (`Engine.java:586-591`)

## 5. `net/Codec.java`

Obecná pravidla:

- Všechny `Codec` metody kromě `encodePost` vracejí **payload bez typového bajtu rámce** (první bajt je obvykle `u8 1` verze). `encodePost` je výjimka: vrací bajt typu `Protocol.GROUP_POST` + payload. Engine používá `encodePostPayload`, nikoli `encodePost`. (`Codec.java:60-105`)
- Všechny kanonické bajty pro podpis začínají bajtem `0x00` z `new Wire.BufOut(0)` a pokračují `str("vatra/.../1", 64)`, tedy `u8` délka domény + ASCII doména. Tento počáteční nulový bajt je **součástí podepisovaného vstupu**. (`Codec.java:115-126,202-210,274-279,329-332,378-381,434-437,494-498,665-675`)
- Doménové řetězce:

| Konstanta | Řetězec | Bajtová délka |
|---|---|---:|
| `D_POST` | `vatra/post/1` | 12 |
| `D_INVITE` | `vatra/invite/1` | 14 |
| `D_MEMBERS` | `vatra/members/1` | 15 |
| `D_ACCEPT` | `vatra/accept/1` | 14 |
| `D_LEAVE` | `vatra/leave/1` | 13 |
| `D_KICK` | `vatra/kick/1` | 12 |
| `D_DELETE` | `vatra/delete/1` | 14 |
| `D_NOTE` | `vatra/note/1` | 12 |

(`Codec.java:19-26`)

- Společná serializace `Member` (`writeMember`/`readMember`):

| Pořadí | Pole | Typ |
|---|---|---|
| 1 | `peerId` | `str(64)` |
| 2 | `name` | `str(64)` (null → `""` při zápisu) |
| 3 | `pub` | `bytes(65)` (max 65; při čtení `in.bytes(Crypto.PUB_LEN)`) |
| 4 | `status` | `u8` |
| 5 | `joined` | `i64 BE` |

Při čtení `readMember` ověří `Crypto.peerId(pub).equals(peerId)`, jinak `IOException("member pub mismatch")`. (`Codec.java:584-597`)

### 5.1 Skupinový příspěvek – GROUP_POST = 41

#### Payload (`encodePostWithSig`, `encodePostPayload`; `Codec.java:82-105`)

| Pořadí | Pole | Typ |
|---|---|---|
| 1 | verze | `u8` = 1 |
| 2 | `groupId` | `str(64)` |
| 3 | `id` (messageId) | `str(64)` |
| 4 | `authorId` | `str(64)` |
| 5 | `authorName` | `str(64)` |
| 6 | `timestamp` | `i64 BE` |
| 7 | `text` | `lstr(8000)` (null → `""`) |
| 8 | `replyTo` | `str(128)` (null → `""`) |
| 9 | `attachmentId` | `str(64)` (null → `""`) |
| 10 | `attachmentName` | `str(200)` (null → `""`) |
| 11 | `attachmentSize` | `i64 BE` |
| 12 | `attachmentMime` | `str(128)` (null → `""`) |
| 13 | `sig` | `bytes(200)` – DER ECDSA podpis |

`encodePost(m, priv)` vrátí **`[u8 Protocol.GROUP_POST = 41]` + tento payload**. `encodePostPayload(m, priv)`, `encodePostPayload(m, sig)` a `encodePostPayload(m)` vrátí jen payload (první bajt `0x01`). `signPost(m, priv)` vrátí jen podpis (`Crypto.sign(priv, canonicalPost(m))`). (`Codec.java:60-105`)

Příspěvky se při backfillu historie a odpovědi na SYNC_REQUEST posílají znovu z databáze s původním autorovým podpisem (`encodePostPayload(m)` s `m.signature`, `Engine.java:3120,3216`), takže odesílatel rámce nemusí být autor; podpis se ověřuje proti klíči autora (`authorId`), nikoli odesílatele. Podepsaná pole se při opětovném odeslání musí zakódovat bajt po bajtu stejně jako původně (včetně ořezu `str`/`lstr`).

#### Kanonická data pro podpis (`canonicalPost`; `Codec.java:115-126`)

```text
u8 0x00
str("vatra/post/1", 64)
u8 1
str(groupId, 64)
str(id, 64)
str(authorId, 64)
str(authorName, 64)
i64 timestamp
lstr(text nebo "", 8000)
str(replyTo nebo "", 128)
str(attachmentId nebo "", 64)
str(attachmentName nebo "", 200)
i64 attachmentSize
str(attachmentMime nebo "", 128)
```

Podepisuje se celý tento blok přes `Crypto.sign(priv, canonical)` (ECDSA P-256 + SHA-256, DER). `verifyPost(m, pub)` ověřuje `m.signature` proti stejnému bloku; chyby → `false`. (`Codec.java:107-126`)

#### Dekódování (`decodePost`; `Codec.java:32-58`)

- Přečte payload v pořadí výše bez typového bajtu; vyžaduje `ver == 1`.
- `sig = in.bytes(200)`; pak `requireEnd()`.
- Validace: `groupId`, `messageId`, `authorId` musí odpovídat `[0-9a-f]{32}`; `attSize` musí být `0 <= attSize <= 40_000_000`; `attId` je buď prázdné, nebo `[0-9a-f]{32}`.
- Vrací `Message` s `attId` prázdné → `null`, `incoming = true`, `state = STATE_INCOMING`, `group = true`.

### 5.2 Pozvánka – GROUP_INVITE = 40

#### Payload (`encodeInvite`; `Codec.java:146-167`)

Nejprve se spočítá `updated = g.membersUpdated > 0 ? g.membersUpdated : System.currentTimeMillis()`. Do kanonického `Group` se doplní `updated`; podepíše se `inviteCanonical` a podpis se vloží na konec payloadu. `g.kind != 0` se připojí jako volitelný bajt na konec. `raw[0]` se sice přepíše na `GROUP_INVITE`, ale pak se zahodí, takže výstup je payload bez typového bajtu. (`Codec.java:146-167`)

| Pořadí | Pole | Typ |
|---|---|---|
| 1 | verze | `u8` = 1 |
| 2 | `group.id` | `str(64)` |
| 3 | `group.name` | `str(80)` – `MAX_GROUP_NAME` |
| 4 | `group.key` | `bytes(64)` (dekodér pak vyžaduje přesně 32 bajtů) |
| 5 | `creatorId` | `str(64)` |
| 6 | `creatorName` | `str(64)` |
| 7 | `updated` (membersUpdated) | `i64 BE` |
| 8 | `intro` | `lstr(500)` (null → `""`) |
| 9 | `memberCount` | `u16 BE` |
| 10 | `members[memberCount]` | každý `writeMember` (5 polí výše) |
| 11 | `sig` | `bytes(200)` – podpis `inviteCanonical` |
| 12 | `kind` (nepovinné) | `u8` jen pokud `kind != 0` |

#### Kanonická data (`inviteCanonical`; `Codec.java:202-210`)

```text
u8 0x00
str("vatra/invite/1", 64)
u8 1
str(group.id, 64)
str(group.name, 80)
bytes(group.key)
str(creatorId, 64)
str(creatorName, 64)
i64 membersUpdated
lstr(intro nebo "", 500)
u16 members.size()
pro každý Member:
    str(peerId, 64)
    str(name nebo "", 64)
    bytes(pub)
    u8 status
    i64 joined
pokud kind != 0:
    u8 kind
```

`verifyInvite(data, inviterPub)` ověří podpis přes tento blok; chyby → `false`. (`Codec.java:194-200`)

#### Dekódování (`decodeInvite`; `Codec.java:169-192`)

- `ver` musí být 1; čte pole v pořadí výše.
- `key = bytes(64)` a následně `key.length == 32`, jinak `IOException("group key")`.
- `n = u16`; `n > 100` (`MAX_GROUP_MEMBERS`) → `IOException("too many members")`.
- Každý člen přes `readMember(in, id)` – ověří hash `peerId` z `pub`.
- `sig = bytes(200)`; `kind = remaining() > 0 ? u8() : 0`; `requireEnd()`.
- `id` musí být `[0-9a-f]{32}`, jinak `IOException("group id")`.
- Vrací `InviteData` s `Group` (`created = System.currentTimeMillis()`, `memberCount = members.size()`, `membersUpdated = updated`, `kind = kind`) a `intro`, `signature`, `updated`.

### 5.3 Členové – GROUP_MEMBERS = 43

#### Payload (`encodeMembers`; `Codec.java:212-227`)

| Pořadí | Pole | Typ |
|---|---|---|
| 1 | verze | `u8` = 1 |
| 2 | `group.id` | `str(64)` |
| 3 | `group.membersUpdated` | `i64 BE` |
| 4 | `memberCount` | `u16 BE` |
| 5 | `members[memberCount]` | každý `writeMember` |
| 6 | `sig` | `bytes(200)` – podpis `membersCanonical` |
| 7 | `kind` (nepovinné) | `u8`, jen pokud `g.kind != 0` |
| 8 | `name` (nepovinné) | `str(80)`, jen pokud `g.kind != 0` (null → `""`) |

`kind` a `name` nejsou součástí podepisovaných dat.

#### Kanonická data (`membersCanonical`; `Codec.java:274-279`)

```text
u8 0x00
str("vatra/members/1", 64)
u8 1
str(group.id, 64)
i64 membersUpdated
u16 members.size()
pro každý Member: writeMember (peerId, name, pub, status, joined)
```

`verifyMembers(d, senderPub)` vytvoří `Group` jen s `groupId` a `membersUpdated = d.updated`, ostatní pole prázdná/nulová (včetně `kind = 0`), a ověří `d.signature` proti `membersCanonical`. `kind` a `name` se tedy neověřují. Chyby → `false`. (`Codec.java:265-272`)

#### Dekódování (`decodeMembers`; `Codec.java:248-263`)

- `ver == 1`; `groupId` = `str(64)`; `updated` = `i64`; `n = u16`, `n > 100` → chyba.
- `n` členů přes `readMember(in, groupId)`; `sig = bytes(200)`.
- `kind = remaining() > 0 ? u8() : 0`; `name = remaining() > 0 ? str(80) : null`; `requireEnd()`.
- Nekontroluje regex `groupId` ani kryptografický podpis (to dělá až `verifyMembers`).

### 5.4 Přijetí pozvánky – GROUP_ACCEPT = 42

#### Payload (`encodeAccept`; `Codec.java:281-290`)

| Pořadí | Pole | Typ |
|---|---|---|
| 1 | verze | `u8` = 1 |
| 2 | `groupId` | `str(64)` |
| 3 | `me.peerId` | `str(64)` |
| 4 | `me.name` | `str(64)` |
| 5 | `me.pub` | `bytes(65)` |
| 6 | `me.joined` | `i64 BE` |
| 7 | `sig` | `bytes(200)` – podpis `acceptCanonical` |

#### Kanonická data (`acceptCanonical`; `Codec.java:329-332`)

```text
u8 0x00
str("vatra/accept/1", 64)
u8 1
str(groupId, 64)
str(peerId, 64)
str(name, 64)
bytes(pub)
i64 joined
```

`verifyAccept(d)` dekóduje `d.member.pub` jako veřejný klíč a ověří `d.signature` proti `acceptCanonical(d.groupId, d.member)` (self-signature člena jeho vlastním klíčem). Chyby → `false`. (`Codec.java:320-332`)

#### Dekódování (`decodeAccept`; `Codec.java:304-318`)

- `ver == 1`; přečte `groupId`, `peerId`, `name`, `pub = bytes(65)`, `joined = i64`, `sig = bytes(200)`; `requireEnd()`.
- Ověří `Crypto.peerId(pub).equals(peerId)`, jinak `IOException("accept pub mismatch")`.
- Vrací `AcceptData` s `Member` (`status = MEMBER_JOINED`).

### 5.5 Odchod člena – GROUP_LEAVE = 44

#### Payload (`encodeLeave`; `Codec.java:334-342`)

| Pořadí | Pole | Typ |
|---|---|---|
| 1 | verze | `u8` = 1 |
| 2 | `groupId` | `str(64)` |
| 3 | `peerId` | `str(64)` |
| 4 | `timestamp` | `i64 BE` |
| 5 | `sig` | `bytes(200)` |

#### Kanonická data (`leaveCanonical`; `Codec.java:378-381`)

```text
u8 0x00
str("vatra/leave/1", 64)
u8 1
str(groupId, 64)
str(peerId, 64)
i64 timestamp
```

`verifyLeave(d, pub)` ověří `d.signature` proti těmto datům s dodaným klíčem; chyby → `false`. (`Codec.java:370-376`)

#### Dekódování (`decodeLeave`; `Codec.java:358-368`)

`ver == 1`; `groupId` str64; `peerId` str64; `ts` i64; `sig` bytes(200); `requireEnd()`. Bez regex validací.

### 5.6 Odebrání člena (kick) – GROUP_KICK = 47

#### Payload (`encodeKick`; `Codec.java:385-394`)

| Pořadí | Pole | Typ |
|---|---|---|
| 1 | verze | `u8` = 1 |
| 2 | `groupId` | `str(64)` |
| 3 | `targetId` | `str(64)` |
| 4 | `actorId` | `str(64)` |
| 5 | `timestamp` | `i64 BE` |
| 6 | `sig` | `bytes(200)` |

#### Kanonická data (`kickCanonical`; `Codec.java:434-437`)

```text
u8 0x00
str("vatra/kick/1", 64)
u8 1
str(groupId, 64)
str(targetId, 64)
str(actorId, 64)
i64 timestamp
```

`verifyKick(d, pub)` ověří podpis; chyby → `false`. (`Codec.java:425-432`)

#### Dekódování (`decodeKick`; `Codec.java:412-423`)

`ver == 1`; `groupId`, `targetId`, `actorId` po `str(64)`; `ts` i64; `sig` bytes(200); `requireEnd()`. Bez regex validací.

### 5.7 Smazání zprávy – MESSAGE_DELETE = 48

#### Payload (`encodeDelete`; `Codec.java:439-448`)

| Pořadí | Pole | Typ |
|---|---|---|
| 1 | verze | `u8` = 1 |
| 2 | `group` | `u8`: `1` = skupinová zpráva, `0` = přímá |
| 3 | `convId` | `str(64)` – groupId nebo peerId konverzace |
| 4 | `messageId` | `str(64)` |
| 5 | `actorId` | `str(64)` |
| 6 | `timestamp` | `i64 BE` |
| 7 | `sig` | `bytes(200)` |

#### Kanonická data (`deleteCanonical`; `Codec.java:494-498`)

```text
u8 0x00
str("vatra/delete/1", 64)
u8 1
u8 (group ? 1 : 0)
str(convId, 64)
str(messageId, 64)
str(actorId, 64)
i64 timestamp
```

`verifyDelete(d, pub)` ověří podpis; chyby → `false`. (`Codec.java:485-492`)

#### Dekódování (`decodeDelete`; `Codec.java:469-483`)

- `ver == 1`; `g = u8`, musí být `0` nebo `1` (`IOException("delete group flag")`).
- `convId`, `messageId`, `actorId` po `str(64)`; `ts` i64; `sig` bytes(200); `requireEnd()`.
- `messageId` musí odpovídat `[0-9a-f]{32}`, jinak `IOException("delete id")`.

### 5.8 Ohraničení historie – GROUP_HISTORY_BEGIN = 45 / GROUP_HISTORY_END = 46

Stejný formát payloadu pro oba typy; význam `count` se liší podle typu rámce (BEGIN = počet následujících postů, END = počet skutečně odeslaných). (`Engine.java:3108-3131,3208-3222`)

#### Payload (`encodeHistoryMarker`; `Codec.java:503-509`)

| Pořadí | Pole | Typ |
|---|---|---|
| 1 | verze | `u8` = 1 |
| 2 | `groupId` | `str(64)` |
| 3 | `count` | `i32 BE` (signed) |

Bez podpisu.

#### Dekódování (`decodeHistoryMarker`; `Codec.java:521-530`)

`ver == 1`; `groupId` = `str(64)`; `count` = `i32`; `requireEnd()`; `groupId` musí být `[0-9a-f]{32}`, jinak `IOException("bad group id")`.

### 5.9 Žádost o synchronizaci – SYNC_REQUEST = 50

#### Payload (`encodeSyncRequest`; `Codec.java:534-551`)

| Pořadí | Pole | Typ |
|---|---|---|
| 1 | verze | `u8` = 1 |
| 2 | počet skupin `groups` | `u16 BE` = `groupIds.size()` (bez zkrácení; přetečení nad 65535 se do `u16` orízlo jako Java short) |
| 3 | pro každou skupinu `i`: | |
| 3a | `groupId` | `str(64)` |
| 3b | počet známých ID `n` | `u16 BE` = počet validních ID (max `Protocol.MAX_SYNC_IDS = 100`) |
| 3c | `n` známých ID | každé **raw 16 bajtů** (žádný délkový prefix) = `Crypto.unhex(id)` |

Při sestavování se do seznamu `valid` berou jen `id != null && id.length() == 32`, max 100; `unhex` vyžaduje platné hex znaky (přijímá i velká písmena), jinak vyhodí `IllegalArgumentException`. `known.get(i)` musí existovat. (`Codec.java:534-551`)

#### Dekódování (`decodeSyncRequest`; `Codec.java:563-580`)

- `ver == 1`; `groups = u16`; `groups > 100` → `IOException("too many groups")`.
- Pro každou skupinu: `gid = str(64)` (bez regex validace); `n = u16`; `n > 100` → `IOException("too many ids")`.
- `n` krát `in.fixed(16)` → `Crypto.hex(...)` (vrací malý hex, 32 znaků).
- Na konci `requireEnd()`.
- Vrací `List<SyncData>`.

### 5.10 Poznámka – NOTE_DATA = 54

#### Payload (`encodeNotePayload`; `Codec.java:611-627`)

| Pořadí | Pole | Typ / hodnota |
|---|---|---|
| 1 | verze | `u8` = 1 |
| 2 | `notebookId` | `str(64)` |
| 3 | `id` | `str(64)` |
| 4 | `title` | `str(200)` (null → `""`) |
| 5 | `content` | `lstr(180000)` (null → `""`) |
| 6 | `updated` | `i64 BE` |
| 7 | `deleted` | `u8`: `1` pokud `n.deleted`, jinak `0` |
| 8 | `authorId` | `str(64)` |
| 9 | `authorName` | `str(64)` (null → `""`) |
| 10 | `created` | `str(32)`: `String.valueOf(n.created)` pokud `created > 0`, jinak `"0"` |
| 11 | `sig` | `bytes(200)` – podpis `noteCanonical` |

#### Kanonická data (`noteCanonical`; `Codec.java:665-675`)

```text
u8 0x00
str("vatra/note/1", 64)
u8 1
str(notebookId, 64)
str(id, 64)
str(title nebo "", 200)
lstr(content nebo "", 180000)
i64 updated
u8 (deleted ? 1 : 0)
str(authorId, 64)
str(authorName nebo "", 64)
str(created > 0 ? String.valueOf(created) : "0", 32)
```

`encodeNote(n, priv)` spočítá `sig = Crypto.sign(priv, noteCanonical(n))` a vrátí `encodeNotePayload(n, sig)`. `verifyNote(d, authorPub)` ověřuje `d.signature` proti `noteCanonical(d.note)`; chyby → `false`. (`Codec.java:629-632,657-663`)

#### Dekódování (`decodeNote`; `Codec.java:634-655`)

- `ver == 1`; čte pole v pořadí výše.
- `deleted = (in.u8() == 1)` – jiná hodnota než 1 se považuje za `false`.
- `created = Long.parseLong(in.str(32))` – nečíselný řetězec vyhodí `NumberFormatException`.
- `sig = bytes(200)`; `requireEnd()`.
- `notebookId` a `id` musí být `[0-9a-f]{32}`, jinak `IOException("note id")`.
- Vrací `NoteData(note, sig)`.

### 5.11 Synchronizace poznámek – NOTE_SYNC_REQUEST = 55

#### Payload (`encodeNoteSyncRequest`; `Codec.java:690-707`)

| Pořadí | Pole | Typ |
|---|---|---|
| 1 | verze | `u8` = 1 |
| 2 | počet sešitů | `u16 BE` = `min(list.size(), 200)` |
| 3 | pro každý sešit (prvních max 200): | |
| 3a | `notebookId` | `str(64)` |
| 3b | počet poznámek `m` | `u16 BE` = `min(s.ids.size(), 1000)` (`MAX_NOTE_SYNC_IDS`) |
| 3c | `m` záznamů: | |
| | `id` | `str(64)` |
| | `updated` | `i64 BE` |

Předpokládá se, že `s.updated.get(j)` existuje pro každé `j < m` (jinak `IndexOutOfBoundsException`). (`Codec.java:690-707`)

#### Dekódování (`decodeNoteSyncRequest`; `Codec.java:709-730`)

- `ver == 1`; `count = u16`; `count > 200` → `IOException("too many notebooks")`.
- Pro každý sešit: `notebookId = str(64)`; `m = u16`; `m > 1000` → `IOException("too many notes")`; `m` krát `id = str(64)`, `updated = i64`.
- `requireEnd()`; vrací `List<NoteSync>`.
- Bez regex validací ID.

## 6. Payloady sestavované přímo v `net/Engine.java`

Všechny níže uvedené payloady vznikají jako `dropType(new Wire.BufOut(0)...finish())` (nebo ekvivalentní kopií od indexu 1), takže **neobsahují typový bajt rámce**. První bajt payloadu je tedy první pole tabulky. (`Engine.java:4102-4107`)

### 6.1 TEXT = 30

#### Payload (`textPayload`; `Engine.java:2003-2014`)

| Pořadí | Pole | Typ | Poznámka |
|---|---|---|---|
| 1 | verze | `u8` = 1 | |
| 2 | `id` | `str(64)` | ID zprávy (32 malých hex znaků). |
| 3 | `text` | `lstr(8000)` | `null` → `""`. |
| 4 | `attachmentId` | `str(64)` | `null` → `""`. |
| 5 | `attachmentName` | `str(200)` | `null` → `""`. |
| 6 | `attachmentSize` | `i64 BE` | 0 bez přílohy. |
| 7 | `attachmentMime` | `str(128)` | `null` → `""`. |
| 8 | `timestamp` | `i64 BE` | `m.timestamp`. |
| 9 | `replyTo` | `str(128)` | `null` → `""`. |

Odesílá se `c.send(Protocol.TEXT, textPayload(m))` (`Engine.java:1959,1990-1993,2155-2156`). Pořadí polí `timestamp` a `replyTo` je jiné než u GROUP_POST (tam `replyTo` předchází příloze a `timestamp` je u ID).

#### Dekódování (`handleText`; `Engine.java:2185-2216`)

- Vyžaduje existující a accepted kontakt (`ct == null || !ct.accepted()` → return).
- Přečte `ver` (musí 1, jinak `IOException("text verze")`), `id = str(64)`, `text = lstr(8000)`, `attId = str(64)`, `attName = str(200)`, `attSize = i64`, `attMime = str(128)`, `ts = i64`, `reply = str(128)`, `requireEnd()`.
- Validace: `id` musí `[0-9a-f]{32}`; `attId` prázdné nebo `[0-9a-f]{32}`; `0 <= attSize <= 40_000_000`.
- Pokud je zpráva již označena jako smazaná (`isMessageDeleted(id)`), handler se vrátí ještě před odesláním potvrzení. Jinak pošle `RECEIPT` s `id` a příznakem cesty (i když je zpráva duplicitní a nebyla znovu vložena – potvrzení se posílá vždy po `insertMessage`); pokud byla zpráva nově vložena, zobrazí notifikaci, případně vyžádá přílohu a publikuje události. (`Engine.java:2203-2215`)

### 6.2 RECEIPT = 32

#### Payload (`receiptPayload`; `Engine.java:2020-2023`)

| Pořadí | Pole | Typ | Poznámka |
|---|---|---|---|
| 1 | `id` zprávy | `str(64)` | Bez bajtu verze. |
| 2 | `flag` | `u8` | `Protocol.FLAG_BT = 2` pokud `isBtTransport(transport)`, jinak `Protocol.FLAG_LAN = 1`. `isBtTransport` vrátí true jen pro přesný řetězec `"BLE"` (`Engine.java:966-968`). |

`RECEIPT` se posílá stejným formátem také po přijetí skupinového příspěvku `GROUP_POST` (jen pokud není součástí historického backfillu a zpráva není smazaná; `Engine.java:2835-2846`).

#### Dekódování (`handleReceipt`; `Engine.java:2218-2269`)

- Přečte `id = str(64)`.
- Pokud `remaining() > 0`, přečte `flag = u8()`; jinak `flag = FLAG_LAN (1)` (kompatibilita se staršími klienty bez cesty).
- `requireEnd()`.
- Pro přímou zprávu: `viaBt = (flag & FLAG_BT) != 0`; první potvrzení vyhrává (`STATE_DELIVERED` nebo `STATE_DELIVERED_BT`). Pro skupinový příspěvek se potvrzení eviduje podle člena a příznak cesty se nepoužívá k rozhodnutí o stavu.

### 6.3 Kontakty a profil

#### CONTACT_REQUEST = 20 (`sendContactRequest`; `Engine.java:1697-1707`)

| Pořadí | Pole | Typ | Poznámka |
|---|---|---|---|
| 1 | verze | `u8` = 1 | |
| 2 | `token` | `bytes(16)` | `ct == null ? null : ct.token`; `null` → `i32 0` (prázdné bytes); jinak obvykle 16 bajtů pozvánkového tokenu. |
| 3 | `name` | `str(64)` | `app.prefs.name()`. |
| 4 | `port` | `i32 BE` | `NetInfo.DEFAULT_PORT`. |
| 5 | `n` | `u8` | `min(localAddresses.size(), 12)`. |
| 6 | `addresses[n]` | každá `str(200)` | adresy z `NetInfo.localAddresses(ctx)`. |

Dekódování (`handleContactRequest`; `Engine.java:1709-1748`):

- `ver == 1`; `token = in.bytes(16)` (max 16, tedy povoluje i kratší/0); `name = str(64)`; `port = i32`; `n = in.u8()`.
- Do seznamu adres se nejdřív přidá `NetInfo.formatHostPort(c.remoteHost, port)`, pokud `c.remoteHost != null && port > 0`.
- Pak se čte `for (i = 0; i < n && i < 16; i++) in.str(200)` (max 16 řetězců). Pokud by `n > 16`, zbylé řetězce zůstanou nepřečtené a následující `requireEnd()` vyhodí `trailing bytes` (rámec se zahodí); odesílatel proto nikdy nesmí poslat `n > 12`.
- `requireEnd()`.
- `name`, `port` a `token` se použijí pro rozhodnutí/mutace kontaktů; `token` sám kontakt nepřijímá.

#### CONTACT_ACCEPT = 21 (`sendContactAccept`; `Engine.java:1750-1760`)

| Pořadí | Pole | Typ | Poznámka |
|---|---|---|---|
| 1 | verze | `u8` = 1 | |
| 2 | `name` | `str(64)` | |
| 3 | `port` | `i32 BE` | `NetInfo.DEFAULT_PORT`. |
| 4 | `n` | `u8` | `min(localAddresses.size(), 12)`. |
| 5 | `addresses[n]` | každá `str(200)` | |

Dekódování (`handleContactAccept`; `Engine.java:1762-1792`):

- `ver == 1`; `name = str(64)`; `port = i32`; `n = u8`; pokud `c.remoteHost != null && port > 0`, přidá `formatHostPort(c.remoteHost, port)`; pak čte max `min(n,16)` řetězců `str(200)`; `requireEnd()`.

#### CONTACT_DECLINE = 22 (`declineRequest`; `Engine.java:1660-1672`)

- Payload na drátě: přesně **1 bajt `0x01`** (`dropType(new Wire.BufOut(0).u8(1).finish())`).
- `handleContactDecline(c, payload)` payload vůbec nečte; handler jen smaže čekající žádost/kontakt. (`Engine.java:1794-1800`)

#### PROFILE = 23 (`renameSelf`; `Engine.java:1813-1825`)

| Pořadí | Pole | Typ |
|---|---|---|
| 1 | verze | `u8` = 1 |
| 2 | `name` | `str(64)` |

Sender před stavbou zařízne `name.trim()`, odmítne prázdné jméno a `name.length() > 64` (Java UTF-16 délka); pak pošle `PROFILE` všem aktuálním `connections.values()`. (`Engine.java:1813-1819`)
Dekódování (`handleProfile`; `Engine.java:1802-1811`): `ver == 1`; `name = str(64)`; `requireEnd()`; prázdné `name` ignoruje, jinak aktualizuje jméno kontaktu.

#### CONTACT_REMOVED_FRAME = 29 (`deleteContact`, `noticeIfRemoved`)

- Payload na drátě: přesně **1 bajt `0x01`** (`dropType(new Wire.BufOut(0).u8(1).finish())`). Odesílá se ve `deleteContact` všem spojením (`Engine.java:1687-1688`) a v `noticeIfRemoved` (`Engine.java:2613-2622`).
- `handleContactRemoved(c)` payload nečte; podle stavu kontaktu ho smaže nebo nastaví `CONTACT_REMOVED` a zavře spojení. (`Engine.java:2624-2639`)

### 6.4 APP_INFO = 52

#### Payload (`sendAppInfo`; `Engine.java:3621-3629`)

| Pořadí | Pole | Typ | Poznámka |
|---|---|---|---|
| 1 | verze | `u8` = 1 | |
| 2 | `versionName` | `str(32)` | `App.versionName(ctx)`. |
| 3 | `versionCode` | `i32 BE` | `App.versionCode(ctx)`. |

#### Dekódování (`handleAppInfo`; `Engine.java:3631-3642`)

Přečte `ver = u8`; pokud `ver != 1`, vrátí se (bez čtení zbytku). Dále `version = str(32)`, `in.i32()` (zahodí), `requireEnd()`. Prázdná verze → return; jinak uloží verzi kontaktu a případně automaticky pošle aktualizaci.

### 6.5 Párování – PAIR_COMMIT/NONCE/REVEAL/CANCEL/CONFIRM a kód

#### Konstanty a odvození kódu (`Engine.java:1400-1401,1496-1511`)

- `PAIR_C = UTF-8("NotesOtuTom-pair-commit")` (19 bajtů)
- `PAIR_S = UTF-8("NotesOtuTom-pair-code")` (17 bajtů)
- Vlastní nonce: `Crypto.random(32)` (32 bajtů).
- Závazek iniciátora (ale i obecně): `commit = SHA-256( PAIR_C || vlastni_pub(65) || myNonce(32) )`. (`Engine.java:1424-1425`)
- Po přijetí odkrytého nonce responder ověří: `SHA-256( PAIR_C || peer_pub(65) || nonce(32) )` proti uloženému `peerCommit` (porovnání `MessageDigest.isEqual`). (`Engine.java:1475-1488`)

Po obdržení obou noncí se spočítá (`computeCodes`; `Engine.java:1496-1505`):

```text
h = SHA-256( PAIR_S || pubI || pubR || nI || nR )
```

kde `pubI` = 65bajtový klíč iniciátora, `pubR` = 65bajtový klíč respondera, `nI` = 32bajtový nonce iniciátora, `nR` = 32bajtový nonce respondera (celkem 17+65+65+32+32 = 211 bajtů).

Pro oba účastníky se počítají dva kódy:

- `codeI = sixDigits(h, 0)`
- `codeR = sixDigits(h, 4)`

`sixDigits(h, off)` (`Engine.java:1507-1511`):

```text
v = ((h[off] & 0xFF) << 24) | ((h[off+1] & 0xFF) << 16)
  | ((h[off+2] & 0xFF) << 8) | (h[off+3] & 0xFF)
kód = "%06d" % (v % 1_000_000)
```

- `v` je unsigned 32-bitové číslo big-endian z 4 bajtů na offsetu `off`.
- Vrací desetinný řetězec přesně 6 číslic s doplněním nul zleva (locale `Locale.ROOT`).
- Iniciátor: `myCode = codeI`, `peerCode = codeR`. Responder: `myCode = codeR`, `peerCode = codeI`. (`Engine.java:1500-1502`)

Volání při výměně:
- Initiator pošle `PAIR_COMMIT`, obdrží `PAIR_NONCE` (`nonce`), pošle `PAIR_REVEAL` se svým `myNonce` a volá `computeCodes(p, selfPub, peerPub, myNonce, receivedNonce)`. (`Engine.java:1415-1431,1463-1473`)
- Responder pošle `PAIR_NONCE`, obdrží `PAIR_REVEAL` (`nonce`), ověří commit a volá `computeCodes(p, peerPub, selfPub, receivedNonce, myNonce)`. (`Engine.java:1433-1461,1475-1488`)

#### PAIR_COMMIT = 24 (`beginPairing`; `Engine.java:1427`)

| Pořadí | Pole | Typ | Poznámka |
|---|---|---|---|
| 1 | verze | `u8` = 1 | |
| 2 | `commit` | `bytes(32)` | `i32 BE` délka 32 + 32 bajtů SHA-256. |
| 3 | adresy | `u8 n` + `n × str(200)` | přidáno `withAddresses`: `n = min(advertisedAddresses.size(), 12)`, každá adresa `str(200)`; vždy se zapíše i `n = 0` (`Engine.java:1327-1334`). |

Dekódování (`handlePairCommit`; `Engine.java:1433-1461`): `in.u8()` musí 1 (`IOException("pair verze")`); `commit = in.bytes(32)` a musí mít délku 32; `theirAddresses = readAddresses(in)`. `readAddresses` (`Engine.java:1336-1348`): pokud `remaining() <= 0`, vrátí prázdný seznam; jinak `n = min(in.u8(), 12)`, čte `n × str(200)`, aplikuje `trim()`, přeskočí prázdné a duplicity; všechny výjimky spolkne. `requireEnd()` se nevolá (starší klienti bez adres jsou kompatibilní). Při souběžném zahájení zůstává iniciátorem menší ID: pokud `selfId.compareTo(pid) < 0`, handler končí. (`Engine.java:1439-1444`)

#### PAIR_NONCE = 25 (`handlePairCommit` odpověď; `Engine.java:1456`)

| Pořadí | Pole | Typ |
|---|---|---|
| 1 | verze | `u8` = 1 |
| 2 | `nonce` | `bytes(32)` (nový `myNonce` respondera) |
| 3 | adresy | `u8 n` + `n × str(200)` (stejné `withAddresses`) |

Dekódování (`handlePairNonce`; `Engine.java:1463-1473`): `in.u8() == 1`; `nonce = in.bytes(32)`; `theirAddresses = readAddresses(in)`; zpracuje jen pokud `p != null && p.initiator && p.state == WAITING && nonce.length == 32`; pošle `PAIR_REVEAL` a spočítá kódy. Bez `requireEnd()`.

#### PAIR_REVEAL = 26 (`handlePairNonce` odpověď; `Engine.java:1471`)

| Pořadí | Pole | Typ |
|---|---|---|
| 1 | verze | `u8` = 1 |
| 2 | `myNonce` | `bytes(32)` (nonce iniciátora) |

Bez adres. Dekódování (`handlePairReveal`; `Engine.java:1475-1488`): `in.u8() == 1`; `nonce = in.bytes(32)`; zpracuje jen responder ve stavu `WAITING`; ověří commit; spočítá kódy. Bez `requireEnd()`.

#### PAIR_CANCEL = 27 a PAIR_CONFIRM = 28 (`Engine.java:1242,1260,1270,1277-1284,1490-1494`)

- Payload na drátě u obou: přesně **1 bajt `0x01`** (`dropType(new Wire.BufOut(0).u8(1).finish())`).
- `handlePairCancel` a `handlePairConfirm` payload nečtou (ignorují ho), takže nepřítomnost/obsah bajtu nevalidují.
- `confirmPairing` pošle `PAIR_CONFIRM` až po správném zadání `peerCode`; `checkPairCode` po 3 špatných pokusech pošle `PAIR_CANCEL` a selže; `cancelPairing` pošle `PAIR_CANCEL`.

#### Adresy u párování – přesný zápis

`withAddresses(b)` (`Engine.java:1328-1334`) zapíše:

```text
u8 n            // n = min(advertisedAddresses.size(), 12)
n × str(200)    // jednotlivé adresy
```

`NetInfo.advertisedAddresses(ctx, app.prefs.customAddresses())` dodává řetězce adres; každý je na drátě `str(200)`, tedy max 200 UTF-8 bajtů.

### 6.6 Soubory příloh zpráv – FILE_REQUEST/CHUNK/END/ERROR (60–63)

#### FILE_REQUEST = 60 (`requestAttachmentFrom`; `Engine.java:3865-3882`)

| Pořadí | Pole | Typ | Poznámka |
|---|---|---|---|
| 1 | verze | `u8` = 1 | |
| 2 | `messageId` | `str(64)` | |
| 3 | `attachmentId` | `str(64)` | `m.attachmentId == null ? "" : m.attachmentId` |

Dekódování (`handleFileRequest`; `Engine.java:3884-3918`): `ver == 1`; `mid = str(64)`; `attId = str(64)`; `requireEnd()`. Chyby posílá jako `FILE_ERROR(mid, reason)` s důvody `"unknown message"`, `"bad attachment"`, `"forbidden"`, `"missing"`. (`Engine.java:3891-3907`)

#### FILE_CHUNK = 61 (`streamFile`; `Engine.java:3928-3962`)

| Pořadí | Pole | Typ | Poznámka |
|---|---|---|---|
| 1 | `messageId` | `str(64)` | **Bez bajtu verze.** |
| 2 | `seq` | `i32 BE` | Počíná 0, každý blok +1. |
| 3 | `chunk` | `bytes(FILE_CHUNK_SIZE + 1024)` = `bytes(17408)` max | Data bloku; odesílatel čte po `FILE_CHUNK_SIZE = 16384` bajtech, poslední blok může být kratší. Prázdný soubor pošle 0 bloků. |

Dekódování (`handleFileChunk`; `Engine.java:3964-3993`): `mid = str(64)`; `seq = i32`; `chunk = bytes(17408)`; `requireEnd()`. Pokud zpráva `mid` neexistuje, nemá přílohu nebo k ní peer nemá přístup (`mayAccess`: u skupiny aktivní člen, u přímé zprávy peer = druhá strana), odpoví se `FILE_ERROR(mid, "forbidden")` ještě před `acceptChunk` (`Engine.java:3970-3974`). `acceptChunk` (`Engine.java:3797-3819`): `seq == 0` založí nový přenos (a případný starý zahodí), jinak musí navazovat přesně `seq == nextSeq`, jinak blok zahodí; bloky od jiného peera se zahodí/nesmí míchat. Celková velikost `t.size` nesmí překročit `MAX_ATTACHMENT (40_000_000)` ani `m.attachmentSize`, pokud je `> 0`; jinak `FILE_ERROR(mid, "too large")`. (`Engine.java:3975-3986`)

#### FILE_END = 62 (`streamFile`; `Engine.java:3954-3956`)

| Pořadí | Pole | Typ | Poznámka |
|---|---|---|---|
| 1 | `messageId` | `str(64)` | Bez verze. |
| 2 | `hash` | `str(128)` | Malý hex SHA-256 celého souboru (64 znaků), vypočtený průběžně z bloků. |

Dekódování (`handleFileEnd`; `Engine.java:4013-4053`): `mid = str(64)`; `hash = str(128)`; `requireEnd()`. Ověří `actual.equalsIgnoreCase(hash)` a pokud `expected > 0`, i `t.size == t.expected`; při neshodě smaže temp, pošle `FILE_ERROR(mid, "hash mismatch")`. (`Engine.java:4033-4040`)

#### FILE_ERROR = 63 (`sendFileError`; `Engine.java:4076-4079`)

| Pořadí | Pole | Typ | Poznámka |
|---|---|---|---|
| 1 | `messageId` | `str(64)` | `mid == null ? "" : mid`. Bez verze. |
| 2 | `reason` | `str(128)` | Důvody v kódu: `"unknown message"`, `"bad attachment"`, `"forbidden"`, `"missing"`, `"send failed"`, `"too large"`, `"hash mismatch"`. |

Dekódování (`handleFileError`; `Engine.java:4055-4065`): `mid = str(64)`; `in.str(128)` (důvod se zahodí); **`requireEnd()` se nevolá** – případné trailing bajty jsou přijaty. Chyba od jiného zařízení než aktuálního odesílatele přenosu nesmí zrušit běžící přenos.

### 6.7 Soubory poznámek – NOTE_FILE_REQUEST/CHUNK/END/ERROR (56–59)

Poznámka: samotný obsah poznámky (`NOTE_DATA`) a synchronizační žádost (`NOTE_SYNC_REQUEST`) jsou v `Codec` – viz 5.10 a 5.11. Souborové rámce poznámek sestavuje přímo `Engine`.

#### NOTE_FILE_REQUEST = 56 (`requestNoteAttachment`; `Engine.java:3443-3467`)

| Pořadí | Pole | Typ | Poznámka |
|---|---|---|---|
| 1 | verze | `u8` = 1 | |
| 2 | `attachmentId` | `str(64)` | ID přílohy odkazu v poznámce. |

Dekódování (`handleNoteFileRequest`; `Engine.java:3470-3499`): `ver == 1`; `attId = str(64)`; `requireEnd()`; `attId` musí `[0-9a-f]{32}`. Kontroluje accepted kontakt a společné členství v sešitě s poznámkou obsahující `"[[o|" + attId + "|"`; jinak pošle `NOTE_FILE_ERROR(attId, "denied")` nebo `"missing"`. (`Engine.java:3471-3489,3501-3514`)

#### NOTE_FILE_CHUNK = 57 (`streamNoteFile`; `Engine.java:3516-3535`)

| Pořadí | Pole | Typ | Poznámka |
|---|---|---|---|
| 1 | `attachmentId` | `str(64)` | Bez verze. |
| 2 | `seq` | `i32 BE` | Od 0, +1. |
| 3 | `chunk` | `bytes(17408)` max | Odesílatel čte po 16384 bajtech. |

Dekódování (`handleNoteFileChunk`; `Engine.java:3537-3559`): `attId = str(64)`; `seq = i32`; `chunk = bytes(FILE_CHUNK_SIZE + 1024)`; `requireEnd()`. `attId` musí `[0-9a-f]{32}`; přenos musí být vyžádán (klíč `attId + ":" + peerId` v `noteFileRequests`); používá `acceptChunk(..., "vatra-note-")`; celková velikost max `MAX_ATTACHMENT`, jinak `NOTE_FILE_ERROR(attId, "too large")`. (`Engine.java:3537-3559`)

#### NOTE_FILE_END = 58 (`streamNoteFile`; `Engine.java:3529-3531`)

| Pořadí | Pole | Typ | Poznámka |
|---|---|---|---|
| 1 | `attachmentId` | `str(64)` | Bez verze. |
| 2 | `hash` | `str(128)` | Malý hex SHA-256 (64 znaků). |

Dekódování (`handleNoteFileEnd`; `Engine.java:3561-3585`): `attId = str(64)`; `hash = str(128)`; `requireEnd()`; porovná `actual.equalsIgnoreCase(hash)`; při neshodě temp smaže. (`Engine.java:3561-3579`)

#### NOTE_FILE_ERROR = 59 (`sendNoteFileError`; `Engine.java:3609-3613`)

| Pořadí | Pole | Typ | Poznámka |
|---|---|---|---|
| 1 | `attachmentId` | `str(64)` | `attId == null ? "" : attId`. Bez verze. |
| 2 | `reason` | `str(128)` | Důvody: `"denied"`, `"missing"`, `"send failed"`, `"too large"`. |

Dekódování (`handleNoteFileError`; `Engine.java:3587-3599`): `attId = str(64)`; `reason = str(128)`; `requireEnd()`. Pro `"missing"` nebo `"denied"` se příště tento člen přeskočí (`noteFileRequests` timestamp + 10 minut); přenos se zruší.

## 7. NEJASNÉ a chování důležité pro kompatibilitu

- **VYŘEŠENO:** `Protocol.ATTACH = 31` – v celém `app/java` (ověřeno grepem) se konstanta nikde nepoužívá; není ani `case` v `Engine.onFrame`, takže příchozí rámec 31 skončí v `default` (log „Neznámý rámec 31“, ignoruje se). Mrtvá konstanta; nová implementace ho nemá posílat.
- **VYŘEŠENO:** `Protocol.MAX_SYNC_SEND = 50` (`Protocol.java:76`) – grep nad celým `app/java` ukazuje jediný výskyt (definici); je to mrtvá konstanta bez vlivu na protokol. Skutečné limity SYNC_REQUEST jsou `MAX_SYNC_IDS = 100` ID na skupinu a max 100 skupin na dekódování.
- `encodePost` vrací bajt typu + payload, ostatní `Codec.encode*` vracejí jen payload. Engine všude používá varianty bez typu (`encodePostPayload`, `encodeInvite`, ...). (`Codec.java:60-105,146-167,212-227,281-290,334-342,385-394,439-448,503-509,534-551,611-627,690-707`; `Engine.java` výše)
- `CONTACT_DECLINE`, `CONTACT_REMOVED_FRAME`, `PAIR_CANCEL`, `PAIR_CONFIRM` mají odesílaný payload přesně `{0x01}`, ale jejich handlery payload nečtou/nevalidují. Pro kompatibilitu s Android klientem je nutné posílat `0x01`; při příjmu Android akceptuje jakýkoli payload. (`Engine.java:1242,1260,1270,1668-1669,1687-1688,1794-1800,2621,2624,1490-1494,1277-1284`)
- `PAIR_COMMIT`/`PAIR_NONCE`/`PAIR_REVEAL` dekodéry adresy na konci nevyžadují (`readAddresses` se dívá na `remaining()`), a nevolají `requireEnd()`. `withAddresses` při odesílání vždy připojí alespoň `u8 0`; pro starší klienty je tail ignorovatelný. (`Engine.java:1327-1348,1427,1456,1471`)
- `FILE_ERROR` a `handleNoteFileError` čtou jen dvě pole; `FILE_ERROR` navíc nevolá `requireEnd()`. (`Engine.java:4055-4065,3587-3599`)
- `handleNoteData` `deleted` čte jako `u8 == 1`; jiná hodnota než 0/1 se chová jako `false`. Odesílatel posílá jen 0/1. (`Codec.java:618,643,670`)
- `decodeInvite` čte volitelný `kind` jen podle `remaining() > 0`, hodnotu dále nevaliduje (v kódu je `Group.notebook()` true pouze pro `kind == 1`); `encodeInvite`/`inviteCanonical` připojí `kind` jen když `kind != 0`. (`Codec.java:161,185-190,208`; `Group.java:15,42`)
- `decodeMembers` čte volitelné `kind` a `name` podle `remaining()`, ale `verifyMembers` je do podpisu nezahrnuje; `encodeMembers` je připojí jen při `kind != 0`. (`Codec.java:219-222,259-260,267-278`)
- Dekodér `decodeAccept`/`readMember` používá `bytes(Crypto.PUB_LEN)` = max 65, ne přesně 65; hash `peerId` se ověřuje proti skutečně přijatým bajtům. Kryptografické ověření podpisu (`decodePublic`) pak 65 bajtů s `0x04` vyžaduje. (`Codec.java:311,315,592,595`; `Crypto.java:86-94`)
- `encodeSyncRequest` omezuje počet ID na skupinu na 100 a vyžaduje délku ID přesně 32 znaků, ale nekontroluje před `unhex` regex; nevalidní hex vyhodí `IllegalArgumentException`. `decodeSyncRequest` omezuje počet skupin na 100 a ID na skupinu na 100. (`Codec.java:534-580`)
- `size`/počty `u16` v `encodeInvite`/`encodeMembers`/`encodeSyncRequest` se zapisují jako Java `short` (low 16 bitů), přičemž dekodéry mají své limity (100 členů, 100 skupin). (`Codec.java:158,180-181,216,254-255,535,544,567-573`)
- Podpisy ECDSA jsou nedeterministické (JCE používá náhodné `k`), takže stejná data mohou mít různé platné DER podpisy; bajtová kompatibilita vyžaduje ověřování DER podpisu, ne shodu podpisu.

## 8. Testovací vektory z `tests/*.java`

Testy nepoužívají pevné hex bajty pro podepsané rámce (klíče, časy a podpisy jsou generované za běhu). Níže jsou všechny relevantní pevné hodnoty a kontrolované vlastnosti z `tests/CodecTest.java` a `tests/CoreTest.java`.

### 8.1 `tests/CodecTest.java`

Společné hodnoty:

- Skupina `g`: `id = "0123456789abcdef0123456789abcdef"`, `name = "Test skupina"`, `key = Crypto.random(32)`, `creatorId = aid` (Alice), `creatorName = "Alice"`, `created = now`, `memberCount = 2`, `membersUpdated = now`.
- Členové:
  - Alice: `peerId = aid`, `name = "Alice"`, `pub = ap` (65 bajtů), `status = Protocol.MEMBER_JOINED (1)`, `joined = now`.
  - Bob: `peerId = bid`, `name = "Bob"`, `pub = bp` (65 bajtů), `status = Protocol.MEMBER_INVITED (0)`, `joined = now`.
- `aid = Crypto.peerId(ap)`, `bid = Crypto.peerId(bp)` (32 malých hex znaků); `ap`/`bp` jsou 65bajtové uncompressed P-256 klíče začínající `0x04`.

Kontroly:

1. **Pozvánka (`invitePayload`)**:
   - `Codec.encodeInvite(g, members, "Ahoj", privAlice)` → `decodeInvite`: `name == "Test skupina"`, počet členů `2`; `verifyInvite(Alice pub) == true`, `verifyInvite(Bob pub) == false`.
   - Notebook varianta: `Group nb` s `id = "fedcba9876543210fedcba9876543210"`, `name = "Sešit"`, `kind = 1`, `memberCount = 1`, stejní členové; `encodeInvite(nb, members, "Sešit", privAlice)` → `decodeInvite`: `group.notebook() == true` (`kind == 1`), `verifyInvite(Alice pub) == true`.
2. **Post (`postPayload`)**:
   - `Message id = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"`, `group = true`, `groupId = g.id`, `authorId = aid`, `authorName = "Alice"`, `text = "Ahoj všem"`, `attachmentId = null`, `attachmentName = null`, `attachmentSize = 0`, `attachmentMime = null`, `timestamp = now`, `replyTo = ""`.
   - `encodePostPayload(m, privAlice)` → `decodePost`: `text == "Ahoj všem"`, `authorId == aid`; `verifyPost(Alice pub) == true`, `verifyPost(Bob pub) == false`.
3. **Accept**:
   - `encodeAccept(g, Bob, privBob)` → `decodeAccept`: `member.peerId == bid`; `verifyAccept(ad) == true` (podepsáno Bobovým klíčem a ověřeno jeho vlastním klíčem).
4. **Members**:
   - `encodeMembers(g, members, privAlice)` → `decodeMembers`: `members.size() == 2`; `verifyMembers(Alice pub) == true`.
   - Notebook varianta `encodeMembers(nb, members, privAlice)` → `decodeMembers`: `kind == 1`, `name == "Sešit"`, `verifyMembers(Alice pub) == true`.
5. **Leave**:
   - `encodeLeave(g.id, bid, now, privBob)` → `decodeLeave`; `verifyLeave(Bob pub) == true`.
6. **Kick**:
   - `encodeKick(g.id, bid, aid, now, privAlice)` → `decodeKick`: `groupId == g.id`, `targetId == bid`, `actorId == aid`; `verifyKick(Alice pub) == true`, `verifyKick(Bob pub) == false`.
   - Tamper test: `kickTampered = kick.clone(); kickTampered[5] ^= 0x01;` – buď `decodeKick` selže, nebo `verifyKick` vrátí `false` (test obojí přijímá jako odmítnutí).
7. **Delete**:
   - Skupinové: `encodeDelete(true, g.id, m.id, aid, now, privAlice)` → `decodeDelete`: `group == true`, `convId == g.id`, `messageId == m.id`; `verifyDelete(Alice pub) == true`, `verifyDelete(Bob pub) == false`.
   - Přímé: `encodeDelete(false, bid, m.id, aid, now, privAlice)` → `decodeDelete`: `group == false`, `convId == bid`.
8. **Sync request**:
   - `groupIds = [g.id]`, `known = [[m.id]]`; `encodeSyncRequest` → `decodeSyncRequest`: `size == 1`, `knownIds.get(0) == m.id` (tedy 16 raw bajtů `aa aa ...` pro `"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"`).
9. **History marker**:
   - `encodeHistoryMarker(g.id, 42)` → `decodeHistoryMarker`: `groupId == g.id`, `count == 42`.
10. **Poznámka**:
    - `Note id = "11111111111111111111111111111111"`, `notebookId = nb.id`, `title = "Nápad"`, `content = "Ahoj **světe**\n[[o|22222222222222222222222222222222|dGVzdA|dGV4dC9wbGFpbg|5]]"`, `authorId = aid`, `authorName = "Alice"`, `created = now`, `updated = now + 5`, `deleted = false`.
    - `encodeNote(note, privAlice)` → `decodeNote`: `note.title == "Nápad"`, `note.content == content`; `verifyNote(Alice pub) == true`, `verifyNote(Bob pub) == false`.
11. **Note sync request**:
    - `NoteSync(notebookId = nb.id, ids = [note.id], updated = [note.updated])`; `encodeNoteSyncRequest` → `decodeNoteSyncRequest`: `size == 1`, `ids.get(0) == note.id`, `updated.get(0) == note.updated`.

### 8.2 `tests/CoreTest.java`

Relevantní k rámcování / `Wire` / kodeku:

1. **UTF-8 limity `str` a `lstr`** (`CoreTest.java:13-29`):
   - `longText` = opakování `"žluťoučký kůň 😀 "` dokud `length() < Protocol.MAX_TEXT (8000)`, pak `substring(0, 7999)`.
   - `longName = "Příliš žluťoučký kůň úpěl ďábelské ódy – název souboru s diakritikou a ještě delším popisem, který má víc než dvě stě bajtů v kódování UTF-8, šťastně."`
   - `Wire.BufOut(0).lstr(longText, Protocol.MAX_TEXT).str(longName, Protocol.MAX_FILE_NAME).str("😀😀😀", 5).finish()`.
   - Po odebrání prvního bajtu a `BufIn`: `lstr(MAX_TEXT)` vrátí přesně `longText`; `str(MAX_FILE_NAME)` vrátí prefix `longName`, který je celý na hranici znaku a má `<= 200` bajtů UTF-8; `str(5)` vrátí přesně `"😀"` (jeden emoji = 4 bajty UTF-8, druhý by překročil `maxBytes = 5`).
   - Konkrétně zápis `str("😀😀😀", 5)` na drátě: `04 F0 9F 98 80` (délka 4 + UTF-8 jednoho emoji).
2. **HELLO / Hello** – v `CoreTest` se netestuje přímo; test veřejného klíče: `ap.length == 65`, `ap[0] == 4`, `Crypto.peerId(ap).length() == 32` (`CoreTest.java:31-36`).
3. **Binární buffer a rámec TEXT** (`CoreTest.java:92-99`):
   - `Wire.BufOut(Protocol.TEXT).u16(7).bytes(Crypto.random(16)).i64(123).str("žluťoučký kůň", 100).lstr("dlouhý text", 100).finish()`.
   - `Wire.parse(raw)` → `type == Protocol.TEXT (30)`; payload po `BufIn`: `u16() == 7`, `bytes(16).length == 16` (náhodná hodnota), `i64() == 123`, `str(100) == "žluťoučký kůň"`, `lstr(100) == "dlouhý text"`, `remaining() == 0`.
4. **CryptoSession / podpis** (`CoreTest.java:37-67`):
   - ECDH shared secret obou stran stejný; HKDF-SHA256 s libovolným `salt = Crypto.random(16)` a `info = UTF-8("info")` vrací 32bajtový klíč; AES-256-GCM s `nonce = random(12)`, AAD `{0x01}` roundtrip; tamper odmítnut; ECDSA podpis ověřen správným klíčem a odmítnut jiným; `Wire.deriveSession` vrací dva klíče po 32 bajtech.
   - Poznámka: `CoreTest` také testuje QR pozvánku (`Invite.create/parse`) – to je jiná část protokolu (QR pozvánka), ne rámce v tomto souboru.

## Import zpráv do skupiny (od 0.9.31)
Skupina → ⋮ → Import zpráv. Vzor `core/MessageImport.java` + `Engine.importMessages`, Windows `Engine/MessageImport.cs` + `Engine.ImportMessages`,
společné případy `windows/vectors/message-import.json`.
- JSON (UTF-8 bez BOM): `{"format": "notes-messages/1", "messages": [{"key", "time": ms od 1970, "text", "tags": [], "attachment": {"name", "mime", "data": base64}}]}`,
  nejvýš 40 MB a 5 000 zpráv; `tags` a `attachment` nepovinné. Celý soubor se ověří předem.
- ID zprávy = prvních 16 bajtů SHA-256 z `notes-messages/1\n<skupina>\n<key>` (příloha navíc `\nfile`): opakovaný import nic nezdvojí,
  smazané se nevrátí. Autor = kdo importuje, čas původní. Štítky jsou místní, import na dalším zařízení je jen doplní.
- Ostatním členům jde celá skupina jako historie (GROUP_HISTORY_BEGIN/END, bez upozornění). Nedoručený dluh je v Prefs `history_debts`
  a dodá se po připojení.
