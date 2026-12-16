# 01 – Kryptografie, rámcování a spojení

Zdroj pravdy je kód v tomto repozitáři. Cesty jsou relativní ke kořeni repozitáře.
Tato část popisuje přesné bajtové chování `core/Crypto.java`, `core/Wire.java` a `net/Connection.java`
(včetně toho, co z nich volá `net/Engine.java`).

Základní soubory:

- `app/java/com/otutom/notes/core/Crypto.java` – křivka, klíče, hash/HMAC/HKDF, ECDH, AES-GCM, ECDSA, random, ID a fingerprint.
- `app/java/com/otutom/notes/core/Wire.java` – rámování streamu, `Hello`, `BufOut`/`BufIn`, odvození relace.
- `app/java/com/otutom/notes/net/Connection.java` – HELLO handshake, šifrované rámce, PING, zavření, časové limity.
- `app/java/com/otutom/notes/core/Protocol.java` – čísla typů rámců, verze a limity.
- `app/java/com/otutom/notes/net/Engine.java` – vytváření `Connection`, `Hello`, keepalive smyčka a obsluha PING/PONG.
- `app/java/com/otutom/notes/net/NetInfo.java` – výchozí TCP port.
- `tests/CoreTest.java`, `tests/CodecTest.java` – testovací hodnoty.

## 0. Značení typů

| Zápis | Význam |
|---|---|
| `u8` | 1 bajt, unsigned 0..255. Při zápisu `DataOutputStream.writeByte(v)` zapíše nízkých 8 bitů. |
| `u16 BE` | 2 bajty big-endian, unsigned 0..65535 (`writeShort`/`readUnsignedShort`). |
| `i32 BE` | 4 bajty big-endian, signed two's complement (`writeInt`/`readInt`). |
| `i64 BE` | 8 bajtů big-endian, signed two's complement (`writeLong`/`readLong`). |
| `bytes(max)` | `i32 BE` délka `n` + `n` bajtů. Při kódování `null` → `n = 0`. Při dekódování `0 <= n <= max`, jinak `IOException("bad byte length " + n)`. |
| `raw` | bajty bez délkového prefixu. |
| `str(max)` | `u8` délka `n` v bajtech + `n` bajtů UTF-8; přesné chování viz 2.3. |
| `lstr(max)` | `i32 BE` délka `n` v bajtech + `n` bajtů UTF-8; přesné chování viz 2.3. |
| `sig` | `bytes(200)` – ASN.1 DER podpis ECDSA (viz 1.6). |

Všechna celá čísla jsou big-endian. Zdroj: `app/java/com/otutom/notes/core/Wire.java:123-271`.

### 0.1 Přehled konstant

| Konstanta | Hodnota | Význam | Zdroj |
|---|---:|---|---|
| `Crypto.PUB_LEN` | 65 | Délka zakódovaného veřejného klíče | `Crypto.java:35` |
| `Crypto.ID_LEN` | 16 | Počet bajtů SHA-256 použitých pro peerId | `Crypto.java:36` |
| `Crypto.KEY_LEN` | 32 | Délka symetrického klíče / HKDF výstupu | `Crypto.java:37` |
| `Crypto.NONCE_LEN` | 12 | Délka GCM nonce | `Crypto.java:38` |
| `Crypto.TAG_BITS` | 128 | Délka GCM tagu v bitech (16 bajtů) | `Crypto.java:39` |
| `Wire.MAX_FRAME` | 1 300 000 | Maximální délka raw rámce (bez 4bajtového prefixu) | `Wire.java:16` |
| `Wire.MAX_HELLO` | 1024 | Maximální délka raw HELLO rámce při příjmu | `Wire.java:17` |
| `Protocol.VERSION` | 1 | Verze protokolu v HELLO | `Protocol.java:5` |
| `Protocol.HELLO` | 1 | Typ rámce HELLO | `Protocol.java:7` |
| `Protocol.PING` | 10 | Typ rámce PING | `Protocol.java:9` |
| `Protocol.PONG` | 11 | Typ rámce PONG | `Protocol.java:10` |
| `Protocol.MAX_NAME` | 64 | Limit jména v HELLO | `Protocol.java:66` |
| `Protocol.MAX_TEXT` | 8 000 | Limit textu (používá test `BufOut.lstr`) | `Protocol.java:61` |
| `Protocol.MAX_FILE_NAME` | 200 | Limit názvu souboru (používá test `BufOut.str`) | `Protocol.java:68` |
| `Protocol.FLAG_LAN` | 1 | Příznak cesty LAN/Tailscale v HELLO | `Protocol.java:78` |
| `Protocol.FLAG_BT` | 2 | Příznak cesty Bluetooth v HELLO | `Protocol.java:79` |
| `NetInfo.DEFAULT_PORT` | 47821 | TCP port posílaný v HELLO | `NetInfo.java:21` |
| `Connection.HANDSHAKE_TIMEOUT_MS` | 25 000 ms | Timeout handshake pro ne-Socket (BLE) | `Connection.java:27` |

## 1. `core/Crypto.java`

### 1.1 Křivka a generování klíčů

- Křivka je **secp256r1 / NIST P-256** (`ECGenParameterSpec("secp256r1")`). Parametry se líně inicializují přes `AlgorithmParameters.getInstance("EC")` a jsou cachované ve `volatile ECParameterSpec ecParams`. (`Crypto.java:41-59`)
- `generateKeyPair()` používá `KeyPairGenerator.getInstance("EC")`, inicializuje `new ECGenParameterSpec("secp256r1")` se statickým `SecureRandom RNG` a vrátí `KeyPair`. (`Crypto.java:61-65`)
- Statický `SecureRandom RNG` je jediný zdroj náhody v `Crypto` a používá se pro generování klíčů, podepisování a `random(len)`. (`Crypto.java:41,63,152,171`)

### 1.2 Veřejný klíč – 65 bajtů

`Crypto.encodePublic(ECPublicKey key)` vytvoří přesně **65 bajtů**: (`Crypto.java:35,67-84`)

| Offset | Velikost | Obsah |
|---:|---:|---|
| 0 | 1 | `0x04` (uncompressed point) |
| 1 | 32 | `X` souřadnice, unsigned big-endian, zarovnaná vlevo nulami na 32 bajtů |
| 33 | 32 | `Y` souřadnice, unsigned big-endian, zarovnaná vlevo nulami na 32 bajtů |

Přesně:

```text
byte[0]      = 0x04
byte[1..33)  = X (32 B BE, doplněno zleva nulami / případný leading 0 ze BigInteger odstraněn)
byte[33..65) = Y (32 B BE, stejně)
```

`copyRight(src, dst, off, len)` kopíruje `src` zprava do cíle šířky `len`; pokud je `src` kratší, doplní zleva nuly, pokud delší (např. kladný `BigInteger.toByteArray()` má leading `0x00`), vezme posledních `len` bajtů. (`Crypto.java:71-84`)

`Crypto.decodePublic(byte[] enc)` (`Crypto.java:86-94`):

- odmítne `enc == null`, `enc.length != 65` nebo `enc[0] != 0x04` → `IllegalArgumentException("Neplatný veřejný klíč")`;
- `X = new BigInteger(1, enc[1..33))`, `Y = new BigInteger(1, enc[33..65))`;
- vytvoří `ECPublicKeySpec(new ECPoint(X, Y), ecParams())` a přes `KeyFactory.getInstance("EC").generatePublic(spec)` vrátí klíč; JCA při převodu ověří, že bod leží na zadané křivce (neplatný bod vyhodí výjimku);
- komprimované klíče (`0x02`/`0x03`) nejsou podporovány.

`Crypto.decodePrivate(byte[] pkcs8)` pouze načte PKCS#8 DER přes `PKCS8EncodedKeySpec` a `KeyFactory.getInstance("EC").generatePrivate(spec)`. (`Crypto.java:96-99`)

`IdentityStore.Identity` drží `id = Crypto.peerId(pub)`, `pub` (65 B), `priv` (`ECPrivateKey`), `pubKey` a `fingerprint = Crypto.fingerprint(pub)`. Při načtení: pokud uložené `id` neodpovídá `peerId(pub)`, **nic neodmítne**, jen zaloguje a použije vypočtené `peerId(pub)`; dále zkouší ECDH vlastního privátního a veřejného klíče a při prázdném výsledku vyhodí `IllegalStateException("key mismatch")`. (`IdentityStore.java:36-42,108-125`)

### 1.3 SHA-256, HMAC a HKDF

- `sha256(byte[] data)` = standardní `MessageDigest.getInstance("SHA-256").digest(data)`, výstup 32 bajtů. (`Crypto.java:108-114`)
- `hmac(byte[] key, byte[] data)` = `Mac.getInstance("HmacSHA256")`, `key` je klíč HMAC, `data` zpráva; výstup 32 bajtů. (`Crypto.java:116-124`)
- `hkdf(byte[] ikm, byte[] salt, byte[] info)` je **jednobloková HKDF-SHA256 s výstupem vždy 32 bajtů**; nepoužívá skutečnou víceblokovou expanzi: (`Crypto.java:126-134`)

```text
useSalt = (salt == null || salt.length == 0) ? 00 00 ... 00 (32 bajtů) : salt
PRK     = HMAC-SHA256(key = useSalt, data = ikm)              // 32 B
T1      = HMAC-SHA256(key = PRK, data = info || 0x01)         // 32 B
výstup  = T1
```

Poznámky:

- `info` musí být ne-`null` (kód přistupuje k `info.length`; `null` způsobí NPE). Volající posílají UTF-8 bajty řetězce.
- Prázdný i `null` salt se oba nahrazují 32 nulovými bajty.
- Výstupní délka není parametrem a je vždy 32 bajtů (`KEY_LEN`). Neexistuje druhý blok (`0x02`).
- Pořadí argumentů `Crypto.hmac(key, data)` je důležité: salt je klíč prvního HMAC, `ikm` jsou data.
- Výsledek je shodný se standardním HKDF-SHA256 (RFC 5869: Extract + Expand, `L = 32`, jeden blok), takže lze použít knihovní HKDF s `length = 32`; `info` se předává bez dalších prefixů.

### 1.4 ECDH

`sharedSecret(PrivateKey own, PublicKey peer)` (`Crypto.java:101-106`):

1. `KeyAgreement.getInstance("ECDH")`
2. `ka.init(own)`
3. `ka.doPhase(peer, true)`
4. `ka.generateSecret()`

Výsledkem je společný ECDH secret JCE pro P-256 (standardně 32 bajtů big-endian x-souřadnice). Kód **nekontroluje** délku ani neprovádí ruční normalizaci výstupu; výsledek se přímo použije jako IKM pro HKDF. (`Crypto.java:101-106`; `Wire.java:274-282`)

### 1.5 AES-GCM

Konstanty: klíč 32 bajtů (`KEY_LEN`), nonce 12 bajtů (`NONCE_LEN`), tag 128 bitů = 16 bajtů (`TAG_BITS`), `AAD` je volitelné pole bajtů. (`Crypto.java:37-39,136-148`)

```text
Cipher.getInstance("AES/GCM/NoPadding")
GCMParameterSpec(128, nonce)           // TAG_BITS = 128
key: SecretKeySpec(key, "AES")         // v protokolu 32 B klíč relace
AAD: pokud aad != null && aad.length > 0 -> c.updateAAD(aad)
```

- `aesGcmEncrypt(key, nonce, aad, plain)` vrací **ciphertext || 16bajtový autentizační tag** (standardní chování JCE `doFinal`, tag je připojen na konec). (`Crypto.java:136-141`)
- `aesGcmDecrypt(key, nonce, aad, cipherText)` očekává na vstupu `ciphertext || tag` a vrací plaintext; při chybě autentizace nebo jiné chybě vyhodí výjimku (např. `AEADBadTagException`). (`Crypto.java:143-148`)
- Prázdné `aad` (`null` nebo `length == 0`) se vůbec nepředává (`updateAAD` se nevolá). V `Connection` je AAD vždy jednobajtové pole `{(byte) type}`. (`Crypto.java:139,146`; `Connection.java:162,181`)
- Režim je `NoPadding`, žádný další prefix ani formát tagu není.

### 1.6 ECDSA – DER, ne raw

`sign(ECPrivateKey key, byte[] data)` (`Crypto.java:150-155`):

```text
Signature.getInstance("SHA256withECDSA")
initSign(key, RNG)
update(data)
sign()  -> ASN.1 DER kódování ECDSA podpisu (SEQUENCE { INTEGER r, INTEGER s })
```

- Jde o ECDSA nad P-256 s hašováním SHA-256, inicializované statickým `RNG`.
- Výstup je **ASN.1 DER**, nikoli raw `r || s` (64 bajtů). DER délka je proměnná (obvykle cca 70–72 B), proto je v drátovém formátu vždy `bytes(200)` / `sig = bytes(200)` (viz 0).
- `verify(ECPublicKey key, byte[] data, byte[] sig)` (`Crypto.java:157-167`):
  - `sig == null || sig.length == 0` → `false`;
  - jinak `Signature.getInstance("SHA256withECDSA")`, `initVerify(key)`, `update(data)`, `verify(sig)`;
  - jakákoli výjimka (včetně neplatného DER) → `false`.
- Kód nevyžaduje low-S normalizaci ani deterministický podpis (nonce z `RNG`), takže konkrétní bajty podpisu se mezi běhy liší. Pro kompatibilitu musí být podpis standardní DER `SHA256withECDSA`.

### 1.7 Random, peerId, fingerprint a pomocné funkce

- `random(int len)`: `new byte[len]`, `RNG.nextBytes(b)`, návrat. (`Crypto.java:169-173`)
- `peerId(byte[] pub)` (`Crypto.java:175-178`):
  - `h = SHA-256(pub)` (32 B);
  - vezme prvních `ID_LEN = 16` bajtů `h[0..16)`;
  - vrátí **malý hex** (`0-9a-f`), tedy řetězec přesně **32 znaků**.
- `fingerprint(byte[] pub)` (`Crypto.java:180-189`):
  - `h = SHA-256(pub)` (32 B);
  - `hex(h)` převede na 64 malých hex znaků, pak `.toUpperCase()` (velká písmena `A-F`, číslice beze změny);
  - po 8 znacích vkládá mezeru (mezi skupinami, ne na začátku ani na konci): 64 hex znaků = **8 skupin po 8 znacích**, 7 mezer, celkem **71 znaků**;
    Příklad struktury: `AAAAAAAA BBBBBBBB CCCCCCCC DDDDDDDD EEEEEEEE FFFFFFFF GGGGGGGG HHHHHHHH` (každé písmeno zde označuje hex znak).
- `hex(byte[] b)`: malý hex `0-9a-f`, 2 znaky na bajt. (`Crypto.java:191-200`)
- `unhex(String s)`: `null` nebo lichá délka → `IllegalArgumentException("hex")`; znaky přes `Character.digit(c, 16)` (přijímá malá i velká písmena), neplatný znak → `IllegalArgumentException("hex")`; výstup `s.length()/2` bajtů. (`Crypto.java:202-212`)
- `b64(byte[] b)`: URL-safe Base64 **bez paddingu** (`Base64.getUrlEncoder().withoutPadding()`), znaky `A-Z a-z 0-9 - _`. (`Crypto.java:214-216`)
- `unb64(String s)`: `Base64.getUrlDecoder().decode(s)`. (`Crypto.java:218-220`)
- `same(byte[] a, byte[] b)`: `MessageDigest.isEqual(a, b)`. (`Crypto.java:222-224`)
- `utf8(String s)`: `s == null ? new byte[0] : s.getBytes(StandardCharsets.UTF_8)`. (`Crypto.java:226-228`)
- `utf8(byte[] b)`: `new String(b, StandardCharsets.UTF_8)`. (`Crypto.java:230-232`)

## 2. `core/Wire.java`

### 2.1 Rámování na drátě (stream)

Každý rámec na TCP/BLE streamu (`InputStream`/`OutputStream`) má tvar:

```text
i32 BE len            // 4 bajty, délka následujícího raw rámce (bez těchto 4 bajtů)
raw[len]              // len bajtů raw rámce
```

kde `raw` rámce je:

```text
u8 type               // typ rámce (Protocol.*), pro HELLO = 1
payload[len - 1]      // obsah rámce (u HELLO nešifrovaný, po handshake šifrovaný)
```

Funkce a přesné kontroly: (`Wire.java:16-73`)

| Funkce | Chování / chyby |
|---|---|
| `writeRaw(out, data)` | Odmítne `data == null`, `data.length == 0` nebo `data.length > MAX_FRAME (1_300_000)` → `IOException("bad frame")`. Zapíše `i32 BE data.length`, pak `data`, pak `out.flush()`. Limit je vždy `MAX_FRAME`, nezávisle na volajícím. (`Wire.java:43-48`) |
| `readRaw(in, max)` | Přečte `i32 BE len` přes `readInt(in)`. Pokud `len <= 0` nebo `len > max` → `IOException("bad frame length " + len)`. Přečte přesně `len` bajtů přes `readFully` a vrátí je. Pro HELLO se volá s `max = MAX_HELLO = 1024`, pro šifrované rámce s `max = MAX_FRAME = 1_300_000`. (`Wire.java:35-41`; `Connection.java:117,153`) |
| `readInt(in)` | Přečte 4 jednotlivé bajty `a,b,c,d`; pokud je kterýkoli `< 0` (EOI), vyhodí `EOFException`. Vrátí `(a << 24) | (b << 16) | (c << 8) | d` jako signed Java `int`. (`Wire.java:50-57`) |
| `writeInt(out, v)` | Zapíše 4 bajty big-endian: `(v >>> 24) & 0xFF`, `(v >>> 16) & 0xFF`, `(v >>> 8) & 0xFF`, `v & 0xFF`. (`Wire.java:59-64`) |
| `readFully(in, buf)` | Smyčka, dokud není naplněn celý `buf`; `in.read(...) < 0` → `EOFException`. (`Wire.java:66-73`) |

Poznámka k maximální velikosti: `writeRaw` kontroluje délku celého `raw` rámce (typ + payload / nonce + ciphertext + tag) <= 1 300 000. Čtyřbajtový délkový prefix se do limitu nepočítá. Pro šifrovaný rámec je minimální `raw` délka `1 + 12 + 16 = 29` bajtů (viz 2.6).

### 2.2 `Wire.Frame` a `Wire.parse`

- `Frame` je jednoduchá dvojice `int type` a `byte[] payload`. (`Wire.java:21-28`)
- `parse(byte[] raw)` (`Wire.java:30-33`):
  - `raw == null || raw.length < 1` → `IllegalArgumentException("empty frame")`;
  - `type = raw[0] & 0xFF` (0..255);
  - `payload = Arrays.copyOfRange(raw, 1, raw.length)` (může být prázdné pole, pokud `raw.length == 1`).
- `parse` přesně oddělí typový bajt; payload, který dostane `Hello.decode` nebo `Connection`/`Engine`, typový bajt **neobsahuje**.

### 2.3 `Wire.Hello` – všechna pole a přesný formát

`Hello` nese veřejný klíč, jméno, TCP port, 16bajtový nonce a příznaky. (`Wire.java:75-121`)

`Hello.encode()` vytvoří **raw rámec včetně typového bajtu** pomocí `new BufOut(Protocol.HELLO)` (proto je prvních 8 bitů `0x01`): (`Wire.java:91-104`)

| Pořadí | Pole | Typ / velikost | Hodnota / validace při dekódování | Zdroj |
|---:|---|---|---|---|
| 1 | typ rámce | `u8` | `Protocol.HELLO = 1`; `decode` kontroluje `f.type == 1`, jinak `IOException("not hello")` | `Wire.java:93,107`, `Protocol.java:7` |
| 2 | verze | `u16 BE` | `Protocol.VERSION = 1`; jiná hodnota → `IOException("protocol version " + ver)` | `Wire.java:94,109-110` |
| 3 | veřejný klíč `pub` | `bytes(65)` (`i32 BE` délka + data) | Dekodér čte `bytes(Crypto.PUB_LEN)` (max 65) a pak volá `Crypto.decodePublic(pub)`; výsledkem tedy musí být přesně 65 B a `pub[0] == 0x04`, jinak výjimka (`IllegalArgumentException` z `decodePublic` / výjimka JCA) | `Wire.java:95,111-112`, `Crypto.java:86-94` |
| 4 | jméno `name` | `str(64)` (`u8` délka v bajtech + UTF-8) | Dekodér `str(64)`; délka bajtů `n <= 64`; při kódování se aplikuje `fitUtf8(name, 64, min(64,255)=64)` | `Wire.java:96,113`, `Wire.java:167-179` |
| 5 | TCP port `tcpPort` | `i32 BE` | Sender posílá `NetInfo.DEFAULT_PORT = 47821`; dekodér po přečtení: pokud `port < 0 || port > 65535`, nastaví `port = 0` (hodnota na drátě zůstává i32) | `Wire.java:97,114,118`, `Engine.java:437`, `NetInfo.java:21` |
| 6 | `nonce` | `bytes(16)` (`i32 BE` délka + data) | Při kódování `Engine.hello` posílá `Crypto.random(16)` (16 B). **Dekodér `bytes(16)` připouští jakoukoli délku 0..16**, nevyžaduje přesně 16 | `Wire.java:98,115`, `Engine.java:435-439` |
| 7 | `flags` | `i32 BE` | `Protocol.FLAG_LAN = 1` nebo `Protocol.FLAG_BT = 2` | `Wire.java:99,116`, `Engine.java:271,375,437`, `Protocol.java:78-79` |

Po přečtení všech polí `decode` volá `if (b.remaining() != 0) throw new IOException("hello trailing")` – žádné trailing bajty nejsou povoleny. (`Wire.java:117-119`)

Poznámky k API:

- `Hello` je immutable s public final poli `pub`, `name`, `tcpPort`, `nonce`, `flags`; konstruktor hodnoty nijak nevaliduje. (`Wire.java:76-89`)
- `Hello.encode()` chyby zabalí do `IllegalStateException`. (`Wire.java:91-104`)
- `Hello.decode(Frame f)` deklaruje `throws Exception`; chyby mohou být `IOException` i `IllegalArgumentException`/JCA výjimky z validace klíče. (`Wire.java:106-120`)
- Celý `Hello` raw rámec musí mít při příjmu délku `1 <= len <= 1024` (`readRaw(in, MAX_HELLO)`), protože délkový prefix a limit řeší `Connection`/`Wire.readRaw`, ne `Hello.decode`. (`Wire.java:17,35-41`; `Connection.java:117`)

### 2.4 `BufOut` – zápis dat

`new BufOut(int type)` (`Wire.java:123-131`) vytvoří `ByteArrayOutputStream` a `DataOutputStream` a **okamžitě zapíše 1 bajt `type & 0xFF`**. Tento typový bajt je součástí výstupu `finish()` a je potřeba ho při stavbě payloadu rámce odstranit (např. `dropType` / kopií od indexu 1). Všechny metody kromě `finish()`/`size()` vracejí `this` (řetězení). Chyby I/O (na `ByteArrayOutputStream` prakticky nenastanou) jsou zabaleny do `IllegalStateException`.

| Metoda | Přesný zápis na drátě | Zdroj |
|---|---|---|
| `BufOut(type)` | `u8` typový bajt (`writeByte(type)`, nízkých 8 bitů) | `Wire.java:127-131` |
| `u8(v)` | 1 bajt `v & 0xFF` | `Wire.java:133-136` |
| `u16(v)` | 2 bajty big-endian `(v >>> 8) & 0xFF`, `v & 0xFF` (`writeShort`) | `Wire.java:138-141` |
| `i32(v)` | 4 bajty big-endian signed (`writeInt`) | `Wire.java:143-146` |
| `i64(v)` | 8 bajtů big-endian signed (`writeLong`) | `Wire.java:148-151` |
| `bytes(b)` | Pokud `b == null`, nahradí se `new byte[0]`. Zapíše `i32 BE b.length` a pak `b.length` bajtů dat. Bez kontroly maxima. | `Wire.java:153-160` |
| `raw(b)` | Zapíše `b` přímo bez délky (`out.write(b)`); `null` není ošetřen. | `Wire.java:162-165` |
| `str(s, max)` | Viz 2.5. | `Wire.java:167-179` |
| `lstr(s, max)` | Viz 2.5. | `Wire.java:181-190` |
| `finish()` | `out.flush()`, vrátí celý obsah včetně počátečního typového bajtu jako `byte[]`. | `Wire.java:207-210` |
| `size()` | Vrátí aktuální počet bajtů v bufferu (včetně typového bajtu). | `Wire.java:212` |

`u8`/`u16`/`i32`/`i64` nijak nekontrolují rozsah hodnot; Java `DataOutputStream` zapisuje příslušný počet nízkých bitů / two's complement.

### 2.5 Přesné `str` a `lstr`

#### `BufOut.str(String s, int max)` (`Wire.java:167-179,193-205`)

1. `s == null` → `""`.
2. Zavolá `fitUtf8(s, maxChars = max, maxBytes = Math.min(max, 255))`:
   - `end = min(s.length(), maxChars)`, kde `s.length()` je počet **UTF-16 code unitů** (ne Unicode code pointů).
   - Pokud `0 < end < s.length()` a `s.charAt(end - 1)` je high surrogate, `end--` (nesmí zůstat půlený surrogate pár na hranici `maxChars`).
   - Pro `i = 0` dokud `i < end`: `cp = s.codePointAt(i)`; `n` = délka UTF-8 (`1` pro `cp < 0x80`, `2` pro `< 0x800`, `3` pro `< 0x10000`, jinak `4`). Pokud `bytes + n > maxBytes`, vrátí `s.substring(0, i)`; jinak `bytes += n`, `i += Character.charCount(cp)`.
   - Jinak vrátí `s.substring(0, end)`.
3. Výsledek převede na UTF-8 bajty (`StandardCharsets.UTF_8`).
4. Zapíše `u8` délka v bajtech (`out.writeByte(b.length)`) a pak bajty. Protože `maxBytes <= 255` (a `fitUtf8` zaručí, že výsledek nepřekročí `maxBytes`), délka se vejde do `u8`.

Shrnutí: `str` ořezává **současně** na `max` UTF-16 znaků a na `min(max, 255)` UTF-8 bajtů, vždy na hranici Unicode code pointu. Všechna volání v kódu mají `max <= 200`, takže `maxBytes = max`.

#### `BufOut.lstr(String s, int max)` (`Wire.java:181-190`)

1. `s == null` → `""`.
2. Pokud `s.length() > max`, `s = s.substring(0, max)` – limit je v UTF-16 code unitech a může teoreticky rozříznout surrogate pár (kód to neřeší).
3. Zakóduje do UTF-8.
4. Zapíše `i32 BE` délka v bajtech a pak bajty. Žádný 255bajtový strop; `max` je jen limit znaků při ořezu.

#### `BufIn.str(int max)` (`Wire.java:243-249`)

- Přečte `u8` délku `n` (`readUnsignedByte`).
- Požaduje `n <= max` (kontroluje se proti parametru `max`, ne proti 255); jinak `IOException("bad string length")`.
- Přečte přesně `n` bajtů (`readFully`) a dekóduje `new String(b, StandardCharsets.UTF_8)`. Povoluje tedy jakoukoli délku 0..min(max,255) bajtů.

#### `BufIn.lstr(int max)` (`Wire.java:251-262`)

- Přečte `i32 BE` délku `n` (`readInt`).
- Požaduje `n >= 0` a `(long) n <= (long) max * 3`; jinak `IOException("bad long string length " + n)`. Limit je **`max * 3` bajtů**, ne `max * 4` (emoji 4bajtové znaky mohou být na horní hranici odmítnuty; sender přesto ořezává na znaky).
- Přečte přesně `n` bajtů a dekóduje UTF-8.

### 2.6 `BufIn` – všechny metody

`new BufIn(byte[] data)` obalí `data` do `DataInputStream(new ByteArrayInputStream(data))` a uloží `size` (velikost dat; pole se dále v logice nepoužívá). (`Wire.java:215-222`)

| Metoda | Chování / chyba | Zdroj |
|---|---|---|
| `u8()` | `readUnsignedByte()` – 0..255. | `Wire.java:224` |
| `u16()` | `readUnsignedShort()` – 0..65535 big-endian. | `Wire.java:225` |
| `i32()` | `readInt()` – signed 32-bit big-endian. | `Wire.java:226` |
| `i64()` | `readLong()` – signed 64-bit big-endian. | `Wire.java:227` |
| `bytes(max)` | Přečte `i32 BE n`; pokud `n < 0 || n > max` → `IOException("bad byte length " + n)`; přečte přesně `n` bajtů a vrátí je. | `Wire.java:229-235` |
| `fixed(len)` | Přečte přesně `len` bajtů bez délky. | `Wire.java:237-241` |
| `str(max)` | Přečte `u8 n`; `n > max` → `IOException("bad string length")`; přečte `n` bajtů a vrátí UTF-8 `String`. | `Wire.java:243-249` |
| `lstr(max)` | Přečte `i32 n`; `n < 0 || (long)n > (long)max * 3` → `IOException("bad long string length " + n)`; přečte `n` bajtů a vrátí UTF-8 `String`. | `Wire.java:251-262` |
| `remaining()` | Počet dosud nepřečtených bajtů (`in.available()`; případná IO výjimka → 0). | `Wire.java:264-266` |
| `requireEnd()` | Pokud `remaining() != 0` → `IOException("trailing bytes")`. | `Wire.java:268-270` |

Při předčasném konci dat (`DataInputStream`/`readFully`) metody vyhodí `EOFException`. (`Wire.java:224-270`)

### 2.7 Odvození relace `Wire.deriveSession`

```java
public static byte[][] deriveSession(byte[] shared, String localId, String peerId,
                                     boolean initiator, byte[] initiatorNonce, byte[] responderNonce)
```

Zdroj: `Wire.java:273-282`.

Přesný výpočet:

```text
salt    = SHA-256( initiatorNonce || responderNonce )
outInfo = UTF-8( "vatra/1/" + localId + "/" + peerId )
inInfo  = UTF-8( "vatra/1/" + peerId  + "/" + localId )
outKey  = HKDF-SHA256(ikm = shared, salt = salt, info = outInfo)   // 32 B
inKey   = HKDF-SHA256(ikm = shared, salt = salt, info = inInfo)    // 32 B
výstup  = byte[][] { outKey, inKey }
```

- `||` je `Wire.concat`, který `null` části přeskočí (nepřidá jejich délku ani bajty). Pro normální 16bajtové nonce je salt SHA-256 ze 32 bajtů `initN || respN`. (`Wire.java:284-295`)
- `localId` a `peerId` jsou 32znakové malé hex řetězce (`Crypto.peerId`). Info jsou ASCII/UTF-8 řetězce s oddělovačem `/`.
- `outKey` je klíč, kterým **tento** účastník šifruje odchozí rámce; `inKey` je klíč, kterým dešifruje příchozí rámce. (`Connection.java:132-134,162,181`)
- Symetrie: pokud A má `localId = A`, `peerId = B`, pak A.outInfo = `"vatra/1/A/B"` a B.outInfo (když B má `localId = B`, `peerId = A`) = `"vatra/1/B/A"` = A.inInfo. Tedy A.outKey == B.inKey a A.inKey == B.outKey.
- Parametr `initiator` se v těle `deriveSession` **nepoužívá**. Směr klíčů je dán jen pořadím `localId`/`peerId` v info; pořadí noncí v saltu musí obě strany sestavit jako `initiatorNonce || responderNonce` (to dělá `Connection` podle příznaku `initiator`).

### 2.8 Šifrovaný rámec na drátě a nonce

Po handshake (viz 3) je každý rámec uvnitř délkového prefixu z 2.1:

| Pořadí | Pole | Typ / velikost | Význam | Zdroj |
|---:|---|---|---|---|
| 1 | typ rámce | `u8` | hodnota `Protocol.*` (např. 30 = TEXT, 10 = PING); je přenášen **nešifrovaně** a zároveň je AAD | `Connection.java:155,162,181-183` |
| 2 | nonce | 12 bajtů (`Crypto.NONCE_LEN`) | náhodný nonce vygenerovaný pro každý rámec `Crypto.random(12)`; přenáší se v otevřené podobě | `Connection.java:156-157,180,184` |
| 3 | ciphertext + tag | `n + 16` bajtů | `AES-256-GCM(key = outKey/inKey, nonce = 12 B, AAD = { type }, plaintext = payload)`, tag 128 bitů na konci | `Connection.java:158-162,180-185`, `Crypto.java:136-148` |

Přesná pravidla:

- **Žádné číslování/sekvenční nonce neexistuje.** Kód nepoužívá čítač ani implicitní nonce; pro každý odchozí rámec volá `Crypto.random(Crypto.NONCE_LEN)` a vygenerovaný 12bajtový nonce vloží do rámce. (`Connection.java:180-185`)
- Příjemce nonce nevaliduje proti čítači ani proti předchozím noncím; jednoduše přečte 12 bajtů z rámce a předá je do AES-GCM. (`Connection.java:155-162`)
- AAD je vždy přesně **jeden bajt** `new byte[]{(byte) type}` (stejná hodnota jako bajt 0 rámce). Typ je tedy autentizovaný, ale nikoli utajený. (`Connection.java:162,181`)
- Payload předávaný do `Host.onFrame(c, type, payload)` je už dešifrovaný a **neobsahuje** typový bajt, nonce ani tag. (`Connection.java:160-167`)
- Minimální délka `raw` rámce po handshake je `1 + 12 + 16 = 29` bajtů; `readLoop` kratší rámec odmítne `IOException("short frame")`. (`Connection.java:154`)
- Maximální délka `raw` rámce je `Wire.MAX_FRAME = 1_300_000` (kontroluje `writeRaw` při odeslání a `readRaw` při příjmu). Z toho plyne maximální plaintext payloadu `1_300_000 - 1 - 12 - 16 = 1_299_971` bajtů (odvozeno z formátu; `send()` sám před šifrováním velikost nekontroluje, příliš velký rámec odmítne až `writeRaw` ve writer vlákně a spojení se zavře). (`Wire.java:16,43-48`; `Connection.java:153,176-205`)
- Dešifrování selže (`AEADBadTagException` apod.) → `Connection` vyhodí `IOException("decrypt failed", e)` a spojení zavře. (`Connection.java:161-165,169-173`)

## 3. `net/Connection.java`

`Connection` obaluje jedno TCP nebo BLE (streamové) spojení. Konstruktor dostane `Closeable closeable`, `InputStream in`, `OutputStream out`, `String transport`, `String remoteHost`, `String btMac`, `boolean initiator`, `Identity identity` a `Host host`. (`Connection.java:82-95`)

### 3.1 Stav, vlákna a veřejná pole

- Veřejná final pole: `initiator`, `transport`, `remoteHost`, `btMac`. (`Connection.java:46-49`)
- Veřejná volatile pole: `peerId`, `peerName`, `peerPub`, `peerPort`, `accepted`, `handshaken`, `lastActivity`, `connectedAt`. (`Connection.java:67-75`)
  - `lastActivity` se inicializuje `clock()` při konstrukci; aktualizuje se až po úspěšném dešifrování příchozího rámce v `readLoop`. (`Connection.java:74,166`)
  - `connectedAt` = `System.currentTimeMillis()` při konstrukci. (`Connection.java:75`)
  - `accepted` je deklarováno, ale v celém repozitáři se mimo deklaraci nepoužívá (viz 4).
- `clock()` vrací `SystemClock.uptimeMillis()` – čas běhu CPU (spánek zařízení se nepočítá). (`Connection.java:35-38`)
- Privátní `outKey`, `inKey` (32 B každý), `volatile boolean closed`, `Thread reader`. (`Connection.java:77-80`)
- Writer: jeden `Executors.newSingleThreadExecutor` s daemon vláknem `"vatra-write"` na každé spojení; zajišťuje pořadí rámců a to, že zápis do socketu neblokuje volající vlákno. Zápisy jsou navíc synchronizované přes `writeLock`. (`Connection.java:55-65,191-199`)
- Reader: daemon vlákno `"vatra-conn-" + (peerId == null ? "?" : peerId.substring(0, 6))`, spouští `readLoop` po handshake. (`Connection.java:141-143`)
- Handshake se spouští přes `startWithHello(executor, hello)`; `start(executor)` je prázdný no-op s komentářem. (`Connection.java:97-102`)
- `Host` rozhraní: `onHandshake(Connection, Wire.Hello) throws Exception`, `onFrame(Connection, int type, byte[] payload)`, `onClosed(Connection, Throwable error)`. (`Connection.java:40-44`)

### 3.2 Handshake krok za krokem

#### 3.2.1 Vytvoření `Hello` a `Connection` volajícím (`Engine`)

Před voláním `startWithHello` vytvoří `Engine.hello(flags)` čerstvé `Wire.Hello`: (`Engine.java:435-439`)

```text
new Wire.Hello(
    id.pub,                       // 65 B veřejný klíč identity
    app.prefs.name(),             // jméno, na drátě str(64)
    NetInfo.DEFAULT_PORT,         // 47821 (i32)
    Crypto.random(16),            // nový 16bajtový nonce pro každé spojení
    flags                         // Protocol.FLAG_LAN = 1 nebo Protocol.FLAG_BT = 2
)
```

- TCP server (přijatý socket): `transport = "Tailscale"` pokud `NetInfo.isTailscaleIp(rh)`, jinak `"LAN"`, `remoteHost = rh`, `btMac = null`, `initiator = false`, flags `FLAG_LAN`. (`Engine.java:360-375`)
- TCP klient (`connectHost`): `transport` podle tailscale, `remoteHost = hp.host`, `btMac = null`, `initiator = true`, flags `FLAG_LAN`. Před tím Engine otevře socket s `setTcpNoDelay(true)` a `connect(..., 8000 ms)`. (`Engine.java:1036-1050`)
- BLE: `transport = "BLE"`, `remoteHost = null`, `btMac = mac`, `initiator` podle směru z `BleTransport`, flags `FLAG_BT`. (`Engine.java:266-272`)

#### 3.2.2 Společný průběh pro iniciátora i respondéra

Oba účastníci používají stejný kód `startWithHello`; **iniciátor ani respondér nečeká před odesláním HELLO**. Oba nejdřív odešlou své HELLO a potom čtou HELLO protější strany. (`Connection.java:102-148`)

1. **Registrace timeoutu pro ne-Socket:** Pokud `closeable` není instance `java.net.Socket` (typicky BLE stream), naplánuje se na sdíleném daemon scheduleru `TIMERS` (vlákno `"vatra-conn-timer"`) úloha za `HANDSHAKE_TIMEOUT_MS = 25_000 ms`. Po uplynutí, pokud stále `!handshaken && !closed`, zavolá `close(new IOException("handshake timeout " + (25_000/1000) + " s (" + transport + ")"))`, tedy např. `"handshake timeout 25 s (BLE)"`. Pro `Socket` se tento timer nenaplánuje. (`Connection.java:27-33,103-110`)
2. **Socket timeout během handshake:** V předaném `executor` tasku, pokud `closeable instanceof Socket`, zavolá `((Socket) closeable).setSoTimeout(20_000)` (20 s; výjimka se ignoruje). (`Connection.java:111-115`)
3. **Odeslání vlastního HELLO:** `Wire.writeRaw(out, hello.encode())` – zapíše `i32 BE` délka + raw `Hello.encode()` (začíná typovým bajtem `0x01`) a `flush()`. Jde o **jediný nešifrovaný rámec**. (`Connection.java:116`; `Wire.java:43-48,91-104`)
4. **Příjem HELLO protistrany:** `raw = Wire.readRaw(in, Wire.MAX_HELLO)` (max 1024 B raw rámce; délkový prefix `len` musí být `1..1024`), `Wire.parse(raw)` rozdělí typ a payload, ověří `f.type == Protocol.HELLO`, jinak `IOException("expected hello")`. (`Connection.java:117-119`; `Wire.java:30-41`)
5. **Dekódování a validace HELLO:** `Wire.Hello.decode(f)` ověří verzi `1`, načte a kryptograficky zvaliduje veřejný klíč (`decodePublic`), jméno `str(64)`, port `i32`, nonce `bytes(16)` (délka 0..16), flags `i32`, žádné trailing bajty a port mimo 0..65535 normalizuje na 0. (`Connection.java:120`; `Wire.java:106-120`)
6. **Uložení identity protějšku:**
   - `peerPub = peer.pub`;
   - `peerId = Crypto.peerId(peer.pub)` (SHA-256 prvních 16 B, malý hex 32 znaků);
   - `peerName = peer.name`;
   - `peerPort = peer.tcpPort`.
   (`Connection.java:121-124`; `Crypto.java:175-178`)
7. **Odmítnutí spojení se sebou:** Pokud `peerId.equals(identity.id)` → `IOException("self connection")` (spojení se zavře). (`Connection.java:125-126`)
8. **Sdílené tajemství ECDH:** `shared = Crypto.sharedSecret(identity.priv, Crypto.decodePublic(peer.pub))` – vlastní privátní klíč identity + veřejný klíč z HELLO. (`Connection.java:127-129`; `Crypto.java:101-106`)
9. **Určení rolí noncí a odvození klíčů:**
   - pokud `initiator == true`: `initN = hello.nonce` (vlastní nonce), `respN = peer.nonce` (nonce protějšku);
   - pokud `initiator == false`: `initN = peer.nonce`, `respN = hello.nonce` (vlastní nonce);
   - `keys = Wire.deriveSession(shared, identity.id, peerId, initiator, initN, respN)`;
   - `outKey = keys[0]`, `inKey = keys[1]`.
   (`Connection.java:130-134`; `Wire.java:274-282`)
10. **Post-handshake socket timeout:** Pro `Socket` nastaví `setSoTimeout(135_000)` (135 s; výjimka ignorována). (`Connection.java:135-137`)
11. **Dokončení:** `handshaken = true`; zavolá `host.onHandshake(this, peer)`. Pokud během callbacku došlo k `close` (`if (closed) return;`), reader se nespustí. Jinak spustí daemon vlákno `reader` s `readLoop()`. (`Connection.java:138-143`)
12. **Chyba v kterémkoli kroku:** vnější `catch (Throwable t)` zavolá `close(t)`. (`Connection.java:144-146`)

#### 3.2.3 Rozdíl iniciátor vs. respondér

| Aspekt | Iniciátor (`initiator = true`) | Respondér (`initiator = false`) | Zdroj |
|---|---|---|---|
| Kdo posílá HELLO první | Oba posílají své HELLO hned po startu, před čtením | Oba posílají své HELLO hned po startu, před čtením | `Connection.java:116-117` |
| Pořadí noncí v saltu | `initN = vlastní hello.nonce`, `respN = peer.nonce` | `initN = peer.nonce`, `respN = vlastní hello.nonce` | `Connection.java:130-131` |
| `outInfo` | `"vatra/1/<selfId>/<peerId>"` | `"vatra/1/<selfId>/<peerId>"` (selfId = responder) | `Wire.java:277,279` |
| `inInfo` | `"vatra/1/<peerId>/<selfId>"` | `"vatra/1/<peerId>/<selfId>"` | `Wire.java:278,280` |
| Parametr `initiator` v `deriveSession` | Předán, ale uvnitř se nepoužívá | Předán, ale uvnitř se nepoužívá | `Wire.java:274-282` |
| Význam v `Engine` | Používá se pro rozhodnutí duplicitních spojení (`preferOutgoing`/`keepNew`) | Stejně | `Engine.java:462-493` (`preferOutgoing = id.id.compareTo(pid) < 0`, `keepNew = c.initiator == preferOutgoing`) |
| Timeout handshake | Socket: `SO_TIMEOUT` 20 s; BLE: 25 s timer | Stejně | `Connection.java:103-115` |

#### 3.2.4 Ověření identity – co kód skutečně dělá

V `Connection` probíhá pouze:

1. Validace, že `pub` z HELLO je platný 65bajtový uncompressed bod P-256 (`0x04 || X || Y`) přes `Crypto.decodePublic` uvnitř `Hello.decode`; (`Wire.java:111-112`, `Crypto.java:86-94`)
2. výpočet `peerId = Crypto.peerId(peer.pub) = lowercase_hex(SHA-256(pub)[0..16))`; (`Connection.java:122`, `Crypto.java:175-178`)
3. odmítnutí `peerId == selfId` (`"self connection"`). (`Connection.java:126`)

V HELLO **není žádný podpis ani jiný důkaz vlastnictví privátního klíče** a pole `name`, `tcpPort`, `flags` nejsou kryptograficky svázána s klíčem. `Connection` samo neporovnává `peer.pub` s uloženým kontaktem; to dělá až `Engine` v aplikační logice (např. `handleContactAccept` porovnává `Crypto.same(ct.pub, c.peerPub)` a při neshodě kontakt nepřijme – `Engine.java:1782-1785`). `Engine.onHandshake` dále pracuje s `c.peerId`, `hello.name`, `hello.pub`, `hello.tcpPort` a řeší evidenci spojení/kontaktů. (`Engine.java:444-578`)

### 3.3 Šifrovaný provoz po handshake

#### Odesílání – `send(int type, byte[] payload)` (`Connection.java:176-205`)

1. Pokud `closed || !handshaken || outKey == null` → vrátí `false` (nic neodešle).
2. Vygeneruje `nonce = Crypto.random(12)` a `ct = Crypto.aesGcmEncrypt(outKey, nonce, new byte[]{(byte) type}, payload)`. `ct` obsahuje 16bajtový tag na konci.
3. Sestaví `raw`:

   ```text
   raw[0] = (byte) type
   raw[1..13) = nonce (12 B)
   raw[13..) = ct (payload.length + 16 B)
   ```

   Délka `raw` je `1 + 12 + payload.length + 16`.
4. Přidá zápis do single-thread writeru; uvnitř `synchronized (writeLock)` zavolá `Wire.writeRaw(out, raw)` (přidá `i32 BE` délku a `flush`).
5. Vrátí `true`, jakmile byl úkol vložen do writeru (ještě před skutečným zápisem). Pokud výjimka nastane při šifrování nebo při vložení do executoru, zavolá `close(t)` a vrátí `false`. Pokud selže až samotný zápis ve writer vlákně, writer úloha zavolá `close(t)`.

Pořadí rámců na drátě je zachováno díky jednomu writer vláknu na spojení; šifrování a generování nonce probíhá volající vlákno ještě před zařazením do fronty. (`Connection.java:55-65,176-205`)

#### Příjem – `readLoop()` (`Connection.java:150-174`)

1. Dokud `!closed`:
2. `raw = Wire.readRaw(in, Wire.MAX_FRAME)` – přečte `i32 BE len` a `len` bajtů, vyžaduje `0 < len <= 1_300_000`; EOF nebo chybná délka vyhodí výjimku.
3. Pokud `raw.length < 1 + Crypto.NONCE_LEN + 16` (= 29) → `IOException("short frame")`.
4. `type = raw[0] & 0xFF`; `nonce = raw[1..13)` (12 B); `ct = raw[13..end)`.
5. `payload = Crypto.aesGcmDecrypt(inKey, nonce, new byte[]{(byte) type}, ct)`. Při selhání → `IOException("decrypt failed", e)`.
6. `lastActivity = clock()`; `host.onFrame(this, type, payload)`.
7. `catch (SocketTimeoutException e) { close(e); }`, `catch (Throwable t) { close(t); }`.

Poznámka: `lastActivity` se aktualizuje **po úspěšném dešifrování** každého příchozího rámce (včetně PING/PONG), před voláním `host.onFrame`. (`Connection.java:166-167`)

### 3.4 Keepalive, PING a PONG

#### `Connection.ping()` (`Connection.java:207-211`)

- Pokud `closed || !handshaken` → nic nedělá.
- Vytvoří `new Wire.BufOut(Protocol.PING).i64(System.currentTimeMillis())`, tedy raw `[u8 0x0A][i64 BE systémový čas v ms]`.
- Z raw odstraní typový bajt (`Arrays.copyOfRange(b.finish(), 1, b.size())`) a jako payload pošle `send(Protocol.PING, payload)`.
- Na drátě tedy PING payload (po dešifrování) je přesně **8 bajtů `i64 BE System.currentTimeMillis()`**; celý šifrovaný rámec má typ `10`, náhodný 12B nonce, ciphertext+tag.

#### Obsluha v `Engine` (`Engine.java:585-591`)

```java
case Protocol.PING: {
    c.send(Protocol.PONG, payload);   // přesně stejný payload (8 B i64 BE) zpět
    break;
}
case Protocol.PONG:
    break;                            // nic dalšího
```

- PONG nese stejný payload jako přijatý PING (echo 8bajtového času), ale je to samostatný šifrovaný rámec s vlastním typem `11` a vlastním novým nonce. (`Engine.java:586-591`)
- `Engine` nespáruje PONG s konkrétním PING a neměří RTT; jakýkoli přijatý rámec aktualizuje `lastActivity`. (`Connection.java:166`; `Engine.java:590`)

#### Keepalive smyčka `Engine.keepaliveLoop()` (`Engine.java:382-433`)

- Smyčka pořád běží, dokud `running`; mezi iteracemi spí `app.prefs.eco() ? 60_000 ms : 30_000 ms`. (`Engine.java:383-388`)
- V každé iteraci spočítá `now = Connection.clock()` (`SystemClock.uptimeMillis()`) a `silentLimit = app.prefs.eco() ? 240_000 ms : 100_000 ms`. (`Engine.java:396-397`)
- Projde všechny `connections` a `bleConnections` (bez duplicit); přeskočí `closed` nebo `!handshaken`. (`Engine.java:398-403`)
- Pokud `now - c.lastActivity > silentLimit` → `c.close(new IOException("peer dlouho neodpovídá"))` a pokračuje dalším spojením. (`Engine.java:404-412`)
- Jinak zavolá `c.ping()` (výjimky ignoruje). (`Engine.java:414`)

Důsledek: při normálním režimu posílá ping každých ~30 s a spojení uzavře, když více než 100 s nepřijde žádný úspěšně dešifrovaný rámec; v eco režimu jsou hodnoty 60 s / 240 s. Ticho se měří v `uptimeMillis`, tedy pouze při probuzeném CPU. (`Connection.java:35-38`; `Engine.java:393-397`)

### 3.5 Zavření spojení a chyby

`close(Throwable reason)` (`Connection.java:213-232`):

1. Pokud již `closed` → návrat (idempotentní; první důvod vyhrává).
2. `closed = true`.
3. Zavře `closeable` (socket/BLE stream), výjimky ignoruje.
4. `writer.shutdownNow()`, výjimky ignoruje.
5. Pokud `reader != null && reader != Thread.currentThread()`, zavolá `reader.interrupt()`, výjimky ignoruje (pokud close volá sám reader, nepřerušuje se).
6. Zavolá `host.onClosed(this, reason)`, výjimky ignoruje.

- **Žádný aplikační close rámec se neposílá**; zavření je jen uzavřením transportu (`closeable.close()`), případně přerušením vláken.
- Klíče `outKey`/`inKey` se nijak explicitně nulují.
- `close(null)` je povoleno (např. `Engine` při nahrazení spojení nebo ukončení).
- `isClosed()` vrací `closed`; `input()`/`output()` vracejí `in`/`out`. (`Connection.java:234-239`)
- `readLoop` při `SocketTimeoutException` volá `close(e)`; jiné chyby (EOF, `decrypt failed`, `short frame`, výjimka z `host.onFrame` apod.) volají `close(t)`. (`Connection.java:169-173`)
- `Engine.onClosed` odstraňuje spojení z map, případně přepne na záložní cestu a zkouší reconnect; to je nad rámec samotného `Connection`. (`Engine.java:701-770`)

### 3.6 Časové limity a jejich přesné hodnoty

| Místo | Hodnota | Kdy se uplatní | Chování | Zdroj |
|---|---:|---|---|---|
| TCP connect timeout | 8 000 ms | Otevírání odchozího TCP v `Engine.connectHost` | `Socket.connect(..., 8000)`; po timeout výjimka, socket se zavře | `Engine.java:1040-1055` |
| Socket handshake read timeout | 20 000 ms | `Connection.startWithHello` pro `closeable instanceof Socket`, před odesláním HELLO | `setSoTimeout(20_000)`; v Javě se vztahuje na blokující čtení. Při vypršení při čtení HELLO → `SocketTimeoutException` → `close(t)` | `Connection.java:113-115,144-146` |
| BLE/ne-Socket handshake timeout | 25 000 ms (`HANDSHAKE_TIMEOUT_MS`) | `Connection.startWithHello`, pokud `closeable` **není** `Socket` | Scheduler po 25 s: pokud `!handshaken && !closed`, `close(IOException("handshake timeout 25 s (" + transport + ")"))` | `Connection.java:27-33,103-110` |
| Socket timeout po handshake | 135 000 ms | Po odvození klíčů, před `handshaken = true`, pro `Socket` | `setSoTimeout(135_000)`; platí pro čtení v `readLoop`; vypršení → `SocketTimeoutException` → `close(e)` | `Connection.java:135-137,150-174` |
| Keepalive interval | 30 000 ms normálně / 60 000 ms eco | `Engine.keepaliveLoop` mezi iteracemi | `Thread.sleep(eco ? 60_000 : 30_000)` | `Engine.java:382-388` |
| Silent limit | 100 000 ms normálně / 240 000 ms eco | `Engine.keepaliveLoop` před pingem | Pokud `Connection.clock() - lastActivity > silentLimit` → `close(IOException("peer dlouho neodpovídá"))` | `Engine.java:396-412` |

Poznámky:

- `Connection` sám nenastavuje timeout na zápis; `Socket.setSoTimeout` ovlivňuje čtení, nikoli blokující zápis. `Wire.writeRaw` flushuje v writer vlákně.
- Pro BLE stream (`closeable` není `Socket`) se `setSoTimeout` nenastavuje; handshake chrání 25s timer a po handshake keepalive/`close` v `Engine`.
- Handshake timer se neCanceluje; po úspěšném handshake jeho callback jen zjistí `handshaken == true` a nic neudělá.

## 4. NEJASNÉ a implementačně důležité poznámky

- **NEJASNÉ:** `Connection.accepted` (`Connection.java:71`) je veřejné `volatile boolean`, ale v celém repozitáři se mimo deklaraci nikde nenastavuje ani nečte; z kódu nelze určit jeho zamýšlený význam. Pro kompatibilitu není potřeba ho používat.
- **NEJASNÉ:** `Crypto.sharedSecret` (`Crypto.java:101-106`) neověřuje délku výstupu ECDH ani konkrétní JCE provider. Standardní Java/Android implementace P-256 vrací 32bajtový unsigned big-endian X; kód s tím počítá jen nepřímo (HKDF výstup má vždy 32 B bez ohledu na délku IKM). Pokud by měl Windows klient produkovat stejné klíče, musí použít standardní ECDH P-256 výstup (32 B big-endian X, bez hashování; v .NET např. `DeriveRawSecretAgreement`, ne `DeriveKeyMaterial` s výchozí hash KDF) a stejný HKDF postup.
- **NEJASNÉ:** Konkrétní bajty ECDSA podpisu nejsou deterministické (RNG v `sign`) a kód nevyžaduje low-S ani kanonickou délku; nelze z kódu odvodit jediný pevný podpisový vektor. Kompatibilní je standardní ASN.1 DER `SHA256withECDSA`; raw `r || s` (64 B) je nekompatibilní.
- `Wire.deriveSession` má parametr `initiator`, ale v těle se nepoužívá (`Wire.java:274-282`). Jediné, co určuje směr klíčů, jsou `localId`/`peerId` v `outInfo`/`inInfo`. To je třeba zachovat bajtově stejně.
- `Wire.Hello.decode` připouští `nonce` délky 0..16 (limit `bytes(16)`), i když `Engine.hello` vždy posílá 16 B (`Wire.java:115`; `Engine.java:437-438`). Při implementaci příjmu je potřeba toto chování dodržet (neposkytnout delší než 16 B, kratší neodmítat na úrovni `Hello.decode`).
- `BufOut.lstr` ořezává na `max` UTF-16 code unitů a může rozříznout surrogate pár; `BufIn.lstr` povoluje max `max * 3` bajtů, ne `max * 4` (`Wire.java:181-190,251-262`). Pro shodu s Androidem je nutné zachovat obě nepřesnosti.
- V HELLO není podpis ani důkaz vlastnictví privátního klíče; `Connection` ověřuje jen validitu bodu veřejného klíče a `peerId(pub) != selfId`. Aplikační ověření proti uloženému kontaktu je až v `Engine` (`Engine.java:1782-1785`).

## 5. Testovací vektory

Níže jsou hodnoty z `tests/CoreTest.java` a `tests/CodecTest.java`, které se týkají této části. Většina kryptografických testů používá čerstvě generované klíče/nonce, takže neobsahují pevné hex výstupy; uváděné jsou přesné vstupy, tvary a asserty.

### 5.1 `tests/CoreTest.java` (`CoreTest.java:13-67,92-99`)

#### UTF-8 `BufOut`/`BufIn` (`CoreTest.java:13-29`)

- `longText`:
  - vzor `"žluťoučký kůň 😀 "` (17 UTF-16 code unitů, 25 UTF-8 bajtů) se opakuje, dokud `StringBuilder.length() < Protocol.MAX_TEXT (8000)`, výsledná délka před ořezem je 8007 UTF-16 unitů;
  - `longText = cz.substring(0, Protocol.MAX_TEXT - 1)` = 7999 UTF-16 unitů, 11 763 UTF-8 bajtů (končí `"žluťoučký"`);
  - kódování `BufOut(0).lstr(longText, 8000)` a zpětné čtení `BufIn.lstr(8000)` dává přesně `longText`; `BufIn.lstr` limit je `8000 * 3 = 24 000` bajtů.
- `longName = "Příliš žluťoučký kůň úpěl ďábelské ódy – název souboru s diakritikou a ještě delším popisem, který má víc než dvě stě bajtů v kódování UTF-8, šťastně."`
  - 150 UTF-16 code unitů, 185 UTF-8 bajtů;
  - `str(longName, Protocol.MAX_FILE_NAME = 200)` → v tomto konkrétním případě se celý řetězec vejde na 200 bajtů, takže `gotName == longName` (test ověřuje `longName.startsWith(gotName)` a `gotName.getBytes("UTF-8").length <= 200`);
  - UTF-8 hex celého `longName`:
    `50c599c3ad6c69c5a120c5be6c75c5a56f75c48d6bc3bd206bc5afc58820c3ba70c49b6c20c48fc3a162656c736bc3a920c3b3647920e28093206ec3a17a657620736f75626f72752073206469616b726974696b6f752061206a65c5a174c49b2064656cc5a1c3ad6d20706f706973656d2c206b746572c3bd206dc3a12076c3ad63206e65c5be206476c49b207374c49b2062616a74c5af2076206bc3b3646f76c3a16ec3ad205554462d382c20c5a1c5a56173746ec49b2e`
- `str("😀😀😀", 5)`:
  - vstup 3 code pointy, 6 UTF-16 unitů, 12 UTF-8 bajtů;
  - `maxChars = 5`, `maxBytes = min(5,255) = 5`; první 😀 má 4 bajty a 2 UTF-16 jednotky (vejde se), druhý by způsobil `4 + 4 = 8 > 5`, takže výstup je `"😀"`;
  - bajty na drátě: `04 f0 9f 98 80` (`u8` délka 4 + UTF-8).
- Celý stream z `new Wire.BufOut(0).lstr(longText, 8000).str(longName, 200).str("😀😀😀", 5).finish()` se čte přes `new BufIn(Arrays.copyOfRange(enc, 1, enc.length))` (typový bajt `0` je odstraněn) a `win.requireEnd()` projde.

#### Kryptografie (`CoreTest.java:31-67`)

- `a = Crypto.generateKeyPair()`, `b = Crypto.generateKeyPair()` (P-256);
- `ap = Crypto.encodePublic((ECPublicKey) a.getPublic())`, `bp = ...`:
  - `ap.length == 65 && ap[0] == 4` (65 B, první bajt `0x04`);
  - `Crypto.peerId(ap).length() == 32` (32 hex znaků).
- ECDH:
  - `sa = Crypto.sharedSecret(a.getPrivate(), Crypto.decodePublic(bp))`;
  - `sb = Crypto.sharedSecret(b.getPrivate(), Crypto.decodePublic(ap))`;
  - `Arrays.equals(sa, sb)` musí být `true`.
- HKDF:
  - `salt = Crypto.random(16)`;
  - `k1 = Crypto.hkdf(sa, salt, Crypto.utf8("info"))`;
  - `k2 = Crypto.hkdf(sb, salt, Crypto.utf8("info"))`;
  - `Arrays.equals(k1, k2) && k1.length == 32`.
- AES-GCM:
  - `nonce = Crypto.random(12)`;
  - `pt = Crypto.utf8("Ahoj světe! 🔥")`;
  - `ct = Crypto.aesGcmEncrypt(k1, nonce, new byte[]{1}, pt)`;
  - `dec = Crypto.aesGcmDecrypt(k2, nonce, new byte[]{1}, ct)`;
  - `Arrays.equals(pt, dec)`;
  - tamper: `bad = ct.clone(); bad[0] ^= 1; Crypto.aesGcmDecrypt(k2, nonce, new byte[]{1}, bad)` musí vyhodit výjimku (`tamper == true`).
- ECDSA:
  - `sig = Crypto.sign((ECPrivateKey) a.getPrivate(), pt)` (SHA256withECDSA, DER, nad bajty `pt`);
  - `Crypto.verify((ECPublicKey) a.getPublic(), pt, sig) == true`;
  - `Crypto.verify((ECPublicKey) b.getPublic(), pt, sig) == false`.
- Odvození relace:
  - `keys = Wire.deriveSession(sa, Crypto.peerId(ap), Crypto.peerId(bp), true, Crypto.random(16), Crypto.random(16))`;
  - `keys[0].length == 32 && keys[1].length == 32`.

#### Binární buffer (`CoreTest.java:92-99`)

```java
Wire.BufOut out = new Wire.BufOut(Protocol.TEXT)   // typ 30 = 0x1E
        .u16(7)
        .bytes(Crypto.random(16))
        .i64(123)
        .str("žluťoučký kůň", 100)
        .lstr("dlouhý text", 100);
byte[] raw = out.finish();
Wire.Frame f = Wire.parse(raw);
Wire.BufIn in = new Wire.BufIn(f.payload);
```

Přesné bajty (kromě 16 náhodných bajtů uvnitř `bytes`):

```text
1E                              // typ Protocol.TEXT = 30
00 07                           // u16 7
00 00 00 10                     // bytes: i32 délka 16
<16 náhodných bajtů>
00 00 00 00 00 00 00 7B         // i64 123
13                              // str: u8 délka 19
c5 be 6c 75 c5 a5 6f 75 c4 8d 6b c3 bd 20 6b c5 af c5 88
                                // UTF-8 "žluťoučký kůň" (13 znaků / 19 B)
00 00 00 0C                     // lstr: i32 délka 12
64 6c 6f 75 68 c3 bd 20 74 65 78 74
                                // UTF-8 "dlouhý text" (11 znaků / 12 B)
```

- Celkem `raw` = 67 bajtů, `f.payload` = 66 bajtů, `f.type == Protocol.TEXT (30)`;
- `BufIn` přečte `u16() == 7`, `bytes(16).length == 16`, `i64() == 123`, `str(100).equals("žluťoučký kůň")`, `lstr(100).equals("dlouhý text")` a `remaining() == 0`.

### 5.2 `tests/CodecTest.java` (`CodecTest.java:14-17,25-28,...`)

`CodecTest` netestuje přímo `Hello`, `Connection` ani PING/PONG. Používá ale stejné primitiva: generuje P-256 klíče `a`, `b`, počítá `ap`, `bp` a `peerId`; podepisuje a ověřuje zprávy přes `Crypto.sign`/`Crypto.verify` (podpis DER přes kanonická data) a kontroluje, že ověření správným klíčem projde a cizím klíčem neprojde (`CodecTest.java:25-29,34-38,40-46,48-57,61-63,69-74,105-110`). Konkrétní klíče ani podpisy nejsou pevné (generují se náhodně).

Pro `Hello`, handshake, odvození klíčů v `Connection`, šifrované rámce a keepalive PING/PONG **není v `tests/*.java` žádný přímý test**.
