# 03 – Objevování (LAN UDP), BLE transport, QR pozvánka a logika připojení v Engine

Tato specifikace popisuje přesný formát a chování podle skutečného kódu Android aplikace NotesOtuTom.
Všechny vícebajtové hodnoty jsou **big-endian** (Java `DataOutputStream`/`DataInputStream`, metody `Wire`).
Odkazy jsou ve tvaru `soubor:řádek` relativně ke kořeni repozitáře.

## 0. Společné kódování (`Wire`, `Crypto`)

Soubor: `app/java/com/otutom/notes/core/Wire.java`

- `u8`: 1 bajt, unsigned 0..255 (`BufOut.u8` zapisuje 1 bajt, `BufIn.u8` čte unsigned) – `Wire.java:133-136`, `Wire.java:224`.
- `u16`: 2 bajty BE – `Wire.java:138-141`, `Wire.java:225`.
- `i32`: 4 bajty BE (signed int) – `Wire.java:143-146`, `Wire.java:226`.
- `i64`: 8 bajtů BE (signed long) – `Wire.java:148-151`, `Wire.java:227`.
- `bytes`: `i32` délka + data; `BufOut.bytes(null)` zapíše délku 0 a žádná data – `Wire.java:153-160`. `BufIn.bytes(max)` odmítne délku `< 0` nebo `> max` (`IOException("bad byte length ...")`) – `Wire.java:229-235`.
- `fixed(n)`: přesně `n` bajtů bez délky – `Wire.java:237-241`.
- `raw(b)`: surově `b` bez délky – `Wire.java:162-165`.
- `str(s, max)` (přesné kódování):
  - `s == null` se bere jako `""`.
  - Volá `fitUtf8(s, max, Math.min(max, 255))`: `maxChars = max` (v UTF-16 jednotkách Java `String.length()`), `maxBytes = min(max, 255)`.
  - `fitUtf8` nejdřív ořízne na `maxChars` znaků (UTF-16 code units); pokud k oříznutí skutečně došlo (`end < s.length()`) a poslední zachovaná code unit je vysoký surrogate (`Character.isHighSurrogate(s.charAt(end-1))`), zkrátí `end` o 1 (nepůlí emoji). Je-li řetězec kratší než `maxChars`, tato kontrola neběží. Poté iteruje code pointy a spočítá UTF-8 délku (`<0x80` 1 B, `<0x800` 2 B, `<0x10000` 3 B, jinak 4 B); pokud by další code point překročil `maxBytes`, vrátí `substring(0, i)`. Výsledné bajty dostanou `byte.length` (proto vždy ≤255). Zápis: **1 bajt délky (`u8`) + UTF-8 bajty**.
  - Odkaz: `Wire.java:167-179`, `Wire.java:192-205`.
  - Příjem `BufIn.str(max)`: přečte `u8` délku `len`; pokud `len > max`, vyhodí `IOException("bad string length")` (limit je v **bajtech**); přečte `len` bajtů a dekóduje UTF-8 – `Wire.java:243-249`.
- `lstr(s, max)` (přesné kódování):
  - `s == null` → `""`.
  - Pokud `s.length() > max` (v UTF-16 code units), `s = s.substring(0, max)` (může teoreticky rozříznout surrogate pár).
  - UTF-8 bajty bez dalšího omezení; zápis **`i32` BE délka bajtů + data** – `Wire.java:181-190`.
  - Příjem `BufIn.lstr(max)`: přečte `i32` `len`; pokud `len < 0` nebo `(long)len > (long)max * 3`, vyhodí `IOException("bad long string length " + len)`; přečte `len` bajtů UTF-8 – `Wire.java:251-262`.
- `BufIn.requireEnd()`: pokud zbývají bajty, `IOException("trailing bytes")` – `Wire.java:268-270`.
- Rámec na proudu (`Wire.readRaw`/`writeRaw`): `i32` BE délka `len` (musí být `> 0` a `<= MAX_FRAME = 1_300_000`), pak `len` bajtů dat; `writeRaw` flushuje – `Wire.java:16`, `Wire.java:35-48`. `MAX_HELLO = 1024` – `Wire.java:17`. `Wire.parse`: první bajt rámce = `type` (unsigned), zbytek = payload – `Wire.java:30-33`.
- `Connection` na proudu přenáší šifrovaný rámec: `raw = type(1 B) || nonce(12 B) || AES-256-GCM ciphertext(payload || tag 16 B)`, AAD = jediný bajt `type`; po handshaku – `app/java/com/otutom/notes/net/Connection.java:150-174`, `Connection.java:176-205`.

Soubor: `app/java/com/otutom/notes/core/Crypto.java`

- `PUB_LEN = 65` (nekoprimovaný bod P-256: `0x04 || X(32) || Y(32)`), `ID_LEN = 16`, `KEY_LEN = 32`, `NONCE_LEN = 12`, `TAG_BITS = 128` – `Crypto.java:35-39`, `Crypto.java:67-76`.
- `decodePublic(pub)`: délka musí být 65 a `pub[0] == 0x04`; jinak `IllegalArgumentException`; zkonstruuje EC klíč P-256 přes `KeyFactory` – `Crypto.java:86-94`.
- `peerId(pub) = hex(SHA-256(pub)[0..15])`: 32 znaků **malými** hex písmeny – `Crypto.java:175-178`, `Crypto.java:191-200`.
- `unhex(s)`: délka musí být sudá; akceptuje hex bez ohledu na velikost písmen (`Character.digit`) – `Crypto.java:202-212`.
- `b64(b)`: `Base64.getUrlEncoder().withoutPadding()` (abeceda `A-Z a-z 0-9 - _`, bez `=`) – `Crypto.java:214-216`.
- `unb64(s)`: `Base64.getUrlDecoder().decode(s)` – `Crypto.java:218-220`.

---

## 1. LAN discovery – `net/Discovery.java`

Soubor: `app/java/com/otutom/notes/net/Discovery.java`

### 1.1 Konstanty

| Konstanta | Hodnota | Význam | Odkaz |
|---|---|---|---|
| `MAGIC` | `56 41 54 52` (ASCII `VATR`) | magie na začátku UDP paketu | `Discovery.java:22` |
| `GROUP` | `239.255.42.99` | multicast adresa | `Discovery.java:23` |
| `NetInfo.DISCOVERY_PORT` | `47822` | cílový i bind UDP port | `NetInfo.java:22`, `Discovery.java:90`, `Discovery.java:148` |
| výchozí `intervalSeconds` | `45` | jen inicializace objektu | `Discovery.java:40` |
| `setInterval(seconds)` | `max(15, seconds)` | minimum 15 s | `Discovery.java:50-52` |

Engine interval vždy přepíše: `applySettingsNow()` nastavuje `eco() ? 90 : 30` s (`Engine.java:213-216`). `Prefs.eco()` má výchozí `true` (`Prefs.java:77`), tedy ve výchozím (úsporném) režimu 90 s, v neúsporném 30 s. První oznámení se ale odešle ihned po `start()` (před jakýmkoli `setInterval`). Pro Windows implementaci je tedy vhodné vysílat ihned po startu a pak každých 30–90 s; příjemce na frekvenci nezávisí (nic nevyhodnocuje timestamp ani TTL).

### 1.2 Soket, vysílání a příjem

- `start()` – `Discovery.java:75-112`:
  - získá `WifiManager.MulticastLock("vatra-discovery")`, `setReferenceCounted(false)`, `acquire()`; chyby jen zaloguje.
  - `socket = new MulticastSocket(null)`; `setReuseAddress(true)`; `bind(new InetSocketAddress(NetInfo.DISCOVERY_PORT))` (= divoká adresa, port 47822); `setTimeToLive(1)`; `setBroadcast(true)`; `joinGroup(InetAddress.getByName("239.255.42.99"))` (chyba `joinGroup` se jen zaloguje); `setSoTimeout(2000)`.
  - spustí dva daemon thready: `vatra-udp-rx` (`receiveLoop`) a `vatra-udp-tx` (`announceLoop`).
  - při chybě `stop()` a návrat `false`.
- `announceLoop()` – `Discovery.java:128-141`: ihned zavolá `announceNow()`, poté `Thread.sleep(intervalSeconds * 1000L)` mezi opakováními.
- `announceNow()` – `Discovery.java:143-159`:
  - pokud není `running`, nic.
  - zakóduje paket `encode()`.
  - pošle UDP na `255.255.255.255:47822` (`InetAddress.getByName("255.255.255.255")`).
  - poté zkusí poslat stejný paket na `239.255.42.99:47822`; chyba multicastu se ignoruje (`catch (Throwable ignored)`), chyba broadcastu jde do vnějšího `catch` a zaloguje se.
- `receiveLoop()` – `Discovery.java:183-197`:
  - buffer 2048 bajtů; `socket.receive(p)`.
  - `decode(p.getData(), p.getLength(), p.getAddress().getHostAddress())`.
  - pokud `peer != null && !peer.id.equals(selfId)`, zavolá `callback.onPeer(peer)`.
  - `SocketTimeoutException` (2 s) se ignoruje; jiná výjimka při běhu spí 500 ms a pokračuje.
  - Každé oznámení putuje dvakrát (broadcast i multicast); pokud je `joinGroup` úspěšný, příjemce dostane stejný paket 2× a `onPeer` se zavolá 2× (merge je idempotentní). Příjemce přijímá i vlastní pakety (filtrují se až podle `peer.id.equals(selfId)`). Zdrojová IP (`p.getAddress().getHostAddress()`) se uloží jako `SeenPeer.host`; na IPv4 socketu je to tečkový zápis.
  - Pro Windows: aby příjem fungoval, musí být socket svázán na UDP 47822 s `SO_REUSEADDR` (na Windows `ExclusiveAddressUse = false`), povolen broadcast a vstup do skupiny 239.255.42.99 (TTL 1). Android posílá z téhož soketu, který je svázán na 47822, takže zdrojový port odeslaných paketů je 47822 (příjemce zdrojový port nepoužívá, port TCP bere z těla paketu).
- `stop()` – `Discovery.java:114-126`: `running=false`, zavře socket, uvolní multicast lock, přeruší thready.
- `update(name, port)` – `Discovery.java:54-57`: změní inzerované jméno a TCP port (Engine ho volá jen při přejmenování, `Engine.java:1821`; platí od dalšího oznámení, okamžité odeslání se nevynucuje).
- `setExtraAddresses(addresses)` – `Discovery.java:60-73`: `null`/prázdné → prázdný seznam; jinak z každé položky `trim()`, přeskočí `null`/prázdné/`length() > 120`/duplicity, maximálně 8 položek, uloží nemodifikovatelný seznam.

### 1.3 Formát UDP paketu (verze 1)

Kódování – `Discovery.java:161-181`: vytvoří se `Wire.BufOut(0)` (ten první zapíše bajt `0x00` jako „type“), zapíše se tělo a z výsledného pole se **zahodí první bajt** (`System.arraycopy(raw, 1, out, 0, raw.length-1)`). Skutečný UDP paket tedy **nemá** úvodní typový bajt a začíná přímo `MAGIC`.

| Pořadí | Pole | Typ / velikost | Hodnota / pravidlo |
|---:|---|---|---|
| 1 | `magic` | raw 4 B | ASCII `VATR` = `56 41 54 52` |
| 2 | `version` | `u8` (1 B) | `1` |
| 3 | `peerId` | raw 16 B | `Crypto.unhex(selfId)` – 32 hex znaků selfId (peer ID) převedených na 16 bajtů; bez délky |
| 4 | `name` | `str(64)` | `1 B délka (0..64) + UTF-8` (max 64 UTF-16 jednotek i max 64 bajtů, viz `Wire.str`) |
| 5 | `tcpPort` | `i32` BE (4 B) | TCP port zařízení (Engine předává `NetInfo.DEFAULT_PORT = 47821`) |
| 6 | `timestamp` | `i64` BE (8 B) | `System.currentTimeMillis()` při odeslání; příjemce hodnotu čte a zahazuje |
| 7 | `addressCount` | `u8` (1 B) | `min(addresses.size(), 8)` |
| 8 | `addresses` | `N × str(120)` | pro i=0..N-1: `1 B délka + UTF-8`; před `Wire.str` se řetězec ořízne na 120 UTF-16 znaků (`a.length()>120 → substring(0,120)`), `Wire.str(a,120)` navíc omezí na 120 UTF-8 bajtů a nepůlí znak |

- Maximální velikost paketu: `4 + 1 + 16 + (1+64) + 4 + 8 + 1 + 8*(1+120) = 1067 B` (minimum s prázdným jménem a 0 adresami = 35 B).
- Testovací vektor (vygenerován stejnými voláními `Wire.BufOut` jako `encode()`, v repozitáři žádný test pro Discovery není): peerId `fb3fa1051c8e5e329a144256973a8a78`, name `Tom`, port 47821, timestamp 1700000000000, jedna adresa `192.168.1.5` → paket (50 B):
  `5641545201 fb3fa1051c8e5e329a144256973a8a78 03546f6d 0000bacd 0000018bcfe56800 01 0b3139322e3136382e312e35` (mezery jen pro čitelnost; magic `56415452`, verze `01`, jméno `03`+`546f6d`, port `0000bacd`=47821, timestamp, počet adres `01`, adresa `0b`+11 B ASCII).
- Obsah `addresses` pochází z `NetInfo.advertisedAddresses(ctx, extraAddresses)` – `Discovery.java:170`. Pořadí: nejprve raw `extraAddresses` (pokud nejsou duplicitní), pak `NetInfo.localAddresses(ctx)`; výsledek je rozdělen na IPv4/nedotované a čistě IPv6 (`a.contains(":") && !a.contains(".")`), IPv4 napřed, pak ostatní – `NetInfo.java:52-61`.
- Poznámka: `extraAddresses` jsou předem trimované raw řetězce z prefs, kdežto `localAddresses` vlastní adresy normalizuje (`host` nebo `host:port`), takže stejná adresa může v seznamu teoreticky figurovat dvakrát v různé textové podobě; `advertisedAddresses` deduplikuje jen přesnou shodou řetězce – `Discovery.java:65-72`, `NetInfo.java:52-61`, `NetInfo.java:63-78`.

### 1.4 Dekódování a validace (`decode`, `Discovery.java:199-231`)

Postupně čte `Wire.BufIn(raw)`:

1. `fixed(4)` → musí být přesně `V`, `A`, `T`, `R`, jinak `null`.
2. `u8` verze → musí být `1`, jinak `null`.
3. `fixed(16)` → `Crypto.hex(...)` (malé hex) → musí odpovídat regexu `[0-9a-f]{32}`; jinak `null`. (Pro `hex()` je podmínka vždy splněna.)
4. `str(64)` jméno.
5. `i32` port → musí být `1..65535`, jinak `null`.
6. `i64` timestamp → přečte a zahodí.
7. Volitelné adresy (novější verze): pokud `in.remaining() > 0`, přečte `u8 n`, pak pro `i = 0; i < n && i < 8; i++` čte `str(120)`; prázdné přeskočí, neprázdné přidá jen pokud ještě nejsou v seznamu (porovnání přesné). Celý blok je v `try/catch (Throwable ignored)` – při chybě se použije část již načtených adres a pokračuje se. Případné další bajty za adresami se ignorují (`requireEnd` se nevolá). Pokud některý záznam má délku > 120, `str(120)` vyhodí výjimku: dosud načtené adresy se zachovají, peer se přesto přijme.
8. Výsledek `SeenPeer(id, name, null /*pub*/, host /*IP zdroje UDP*/, port, null /*btMac*/, "LAN", System.currentTimeMillis(), addresses)` – `Discovery.java:226-227`.
9. Jakákoli jiná výjimka → `null` – `Discovery.java:228-230`.

`Crypto.hex(in.fixed(16))` dává 32 malých hex znaků; `selfId` je rovněž 32 malých hex znaků (`Crypto.peerId`). Vlastní pakety se zahazují porovnáním `peer.id.equals(selfId)`.

### 1.5 Chování Engine při objevení (`Engine.java:236-261`)

Engine vytvoří `Discovery(ctx, id.id, app.prefs.name(), NetInfo.DEFAULT_PORT, callback)` a `discovery.setExtraAddresses(app.prefs.customAddresses())`.
Callback:
- `SeenPeer old = seen.get(peer.id); seen.put(peer.id, old == null ? peer : old.merge(peer));`
- `SeenPeer.merge` (`SeenPeer.java:41-55`): sloučí adresy `LinkedHashSet` (staré pak nové), jméno vezme nové jen pokud neprázdné, `pub` nové pokud non-null, `host` nové pokud non-null, `port` nové pokud >0, `btMac` nové pokud non-null, `transport` nové pokud non-null, `lastSeen = max`.
- Pokud existuje kontakt `app.db.getContact(peer.id)`: pokud `peer.addresses` neprázdné, `mergeContactEndpoints(peer.id, peer.addresses, null)`; pokud je kontakt `accepted()` a `connections.get(peer.id)` je `null` nebo `isClosed()`, zavolá `ensureConnected(peer.id)`. Poté `Bus.post(Bus.REFRESH)`.

---

## 2. Síťové informace – `net/NetInfo.java`

Soubor: `app/java/com/otutom/notes/net/NetInfo.java`

### 2.1 Porty a konstanty

| Konstanta | Hodnota | Odkaz |
|---|---|---|
| `DEFAULT_PORT` | `47821` | `NetInfo.java:21` |
| `DISCOVERY_PORT` | `47822` | `NetInfo.java:22` |

### 2.2 Seznamy adres

- `interfaceAddresses()` – `NetInfo.java:27-49`:
  - projde `NetworkInterface.getNetworkInterfaces()`; přeskočí rozhraní, která nejsou `isUp()` nebo jsou `isLoopback()`, a rozhraní, jejichž jméno začíná `"rmnet"`, `"ccmni"` nebo `"pdp"` (Android mobilní rozhraní).
  - pro každou `InetAddress` přeskočí `isLoopbackAddress()`, `isAnyLocalAddress()`, `isMulticastAddress()` a IPv6 link-local (`a instanceof Inet6Address && a.isLinkLocalAddress()`).
  - `host = a.getHostAddress()`; odstraní zónu od prvního `%` (`host = host.substring(0, pct)`), přeskočí prázdné; deduplikuje přesné řetězce se zachováním pořadí.
- `localAddresses(ctx)` – `NetInfo.java:63-78`:
  - začne `interfaceAddresses()`.
  - vezme `app.prefs.customAddresses()`; iteruje **od konce k začátku** a pro každou položku `parseHostPort(custom, DEFAULT_PORT)`; pokud `null` nebo prázdný host, přeskočí; `h = (hp.port == DEFAULT_PORT) ? hp.host : formatHostPort(hp.host, hp.port)`; pokud `h` ještě není v `out`, vloží `out.add(0, h)`. Vlastní adresy z nastavení jsou tedy na začátku v původním pořadí (před adresami rozhraní).
- `advertisedAddresses(ctx, extra)` – `NetInfo.java:52-61`:
  - vytvoří `all`: nejprve `extra` (bez duplicit přesné shody), pak `localAddresses(ctx)` (bez duplicit přesné shody).
  - rozdělí na `v4` a `other`: do `other` jde prvek, pokud `a.contains(":") && !a.contains(".")` (čistě IPv6 bez tečky), vše ostatní do `v4`; výsledek `v4 + other`.
- Poznámka `NEJASNÉ:` pořadí rozhraní a adres vrácené Javou (`NetworkInterface.getNetworkInterfaces()`, `getInetAddresses()`) není v kódu nijak tříděno a je závislé na platformě/OS; na Windows nemusí být shodné s Androidem. Rovněž názvy `rmnet*`, `ccmni*`, `pdp*` jsou Android-specifické filtry – mapování na Windows rozhraní není v kódu definováno.

### 2.3 `host:port` – `parseHostPort`, `formatHostPort`

`parseHostPort(String raw, int defaultPort)` – `NetInfo.java:129-159`:

1. `raw == null` → `null`; `s = raw.trim()`; `s.isEmpty()` → `null`.
2. Pokud `s.startsWith("tcp://")`, odstraní prvních 6 znaků (`s = s.substring(6)`). Prefix je case-sensitive.
3. Pokud `s.startsWith("[")`:
   - najde `]` (`indexOf(']')`); pokud není, `null`.
   - `host = s.substring(1, end)` (může být prázdný).
   - `p = defaultPort`; pokud `s.length() > end + 1 && s.charAt(end + 1) == ':'`, parsuje `Integer.parseInt(s.substring(end + 2))`; při výjimce `null`.
   - Pokud `host.isEmpty()` nebo `p < 1` nebo `p > 65535` → `null`; jinak `HostPort(host, p)`. (Znaky za `]`, které nezačínají `:` na `end+1`, kód ignoruje.)
4. Jinak spočítá počet dvojteček `colons = s.length() - s.replace(":", "").length()`:
   - `colons == 1`: `idx = s.lastIndexOf(':')`; `host = s.substring(0, idx)`; zkusí `p = Integer.parseInt(s.substring(idx + 1))`.
     - Úspěch: pokud `host.isEmpty()` nebo `p < 1` nebo `p > 65535` → `null`; jinak `HostPort(host, p)`.
     - `NumberFormatException`: vrátí **celé původní `s` jako host** s `defaultPort` (`new HostPort(s, defaultPort)`).
   - `colons > 1`: vrátí `HostPort(s, defaultPort)` (IPv6 bez hranatých závorek = bez portu).
   - `colons == 0`: vrátí `HostPort(s, defaultPort)`.

`formatHostPort(String host, int port)` – `NetInfo.java:161-165`:
- `host == null` → `""`.
- Pokud `host.contains(":") && !host.startsWith("[")` → `"[" + host + "]:" + port`.
- Jinak `host + ":" + port`.

`HostPort.equals` porovnává `host` bez ohledu na velikost písmen a `port`; `hashCode` používá `host.toLowerCase().hashCode()*31+port` – `HostPort.java:21-32`.

### 2.4 Tailscale, privátní IPv4, dostupnost sítě

- `isPrivateIpv4(h)` – `NetInfo.java:80-91`: `h == null` → false; `split("\\.")`, musí mít přesně 4 části; parsuje jen `p[0]`, `p[1]` jako int (ostatní části nevaliduje); vrací true pro `a == 10`, `(a == 172 && b >= 16 && b <= 31)`, `(a == 192 && b == 168)`, `a == 127`; výjimka → false.
- `isTailscaleIp(h)` – `NetInfo.java:93-105` (komentář `100.64.0.0/10 (Tailscale / CGNAT)`): `h == null` → false; `split("\\.")`, přesně 4 části; parsuje `p[0]`, `p[1]`; vrací `a == 100 && b >= 64 && b <= 127`; výjimka → false. (Stejně jako u privátní IPv4 nevaliduje hodnoty třetí/čtvrté části.)
- `hasTailscale(ctx)` – `NetInfo.java:107-110`: true, pokud některá adresa z `localAddresses(ctx)` splňuje `isTailscaleIp`.
- `networkAvailable(ctx)` – `NetInfo.java:112-127`: přes `ConnectivityManager` získá aktivní `Network` a `NetworkCapabilities`; true, pokud má transport `WIFI`, `ETHERNET`, `VPN` nebo `CELLULAR`; jinak false / výjimka false.

### 2.5 Pomocné formátování

- `shortId(id)` – `NetInfo.java:167-170`: `null` → `""`; pokud `id.length() <= 8`, vrátí celé id, jinak prvních 8 znaků.
- `fingerprintShort(pub)` – `NetInfo.java:172-175`: `Crypto.fingerprint(pub)` = SHA-256 hex velkými písmeny, po 8 znacích oddělené mezerou (`Crypto.java:180-189`); pokud délka > 24, vrátí prvních 24 znaků + `"…"`.
- `deviceAddressForDisplay(host)` – `NetInfo.java:177-180`: `null` → `""`; odstraní všechny `[` a `]`, převede na malá písmena s `Locale.ROOT`.

---

## 3. BLE transport – `net/BleTransport.java`

Soubor: `app/java/com/otutom/notes/net/BleTransport.java`

Každé zařízení vystupuje **současně** jako periferní (GATT server + advertising) i centrální (skener + GATT klient) – komentář `BleTransport.java:56-68`. Data jsou binární proud rámců `Wire` (stejný formát jako TCP); šifrování řeší `Connection` (ECDH + AES-GCM) – `BleTransport.java:60-64`. BLE je záložní kanál; LAN/Tailscale je primární, pokud je dostupná.

### 3.1 UUID a konstanty

| Konstanta | Hodnota | Odkaz |
|---|---|---|
| `SERVICE_UUID` | `6b3d2f4e-8a71-4c1d-9b62-2f7e5a1c8d41` | `BleTransport.java:72-73` |
| `RX_UUID` | `6b3d2f4e-8a71-4c1d-9b62-2f7e5a1c8d42` | `BleTransport.java:74-75` |
| `TX_UUID` | `6b3d2f4e-8a71-4c1d-9b62-2f7e5a1c8d43` | `BleTransport.java:76-77` |
| `CCCD_UUID` | `00002902-0000-1000-8000-00805f9b34fb` | `BleTransport.java:78-79` |
| `COMPANY_ID` | `0xFFFF` | `BleTransport.java:81` |
| `PREFERRED_MTU` | `517` | `BleTransport.java:82` |
| `MIN_MTU` | `23` | `BleTransport.java:83` |
| `MAX_ATTR_LEN` | `512` (max délka GATT hodnoty; Android 13+ delší zápis/notifikaci odmítne) | `BleTransport.java:84-89` |
| `WRITE_TIMEOUT_MS` | `6000` ms | `BleTransport.java:90` |
| `BUSY_RETRY_MS` | `3000` ms | `BleTransport.java:92` |
| `BUSY_RETRY_STEP_MS` | `15` ms | `BleTransport.java:93` |
| `CONNECT_TIMEOUT_MS` | `15000` ms | `BleTransport.java:94` |
| `LINK_IDLE_TIMEOUT_MS` | `300_000` ms (5 min, měřeno `SystemClock.uptimeMillis()`) | `BleTransport.java:95-100` |
| `ERROR_BUSY` | `201` (`ERROR_GATT_WRITE_REQUEST_BUSY`) | `BleTransport.java:101-102` |
| `ERROR_UNKNOWN` | `Integer.MAX_VALUE` (`2147483647`) | `BleTransport.java:103-104` |
| `SESSION_RESET` | raw 4 B `7F FF FF FF` | `BleTransport.java:105-106` |
| `SESSION_RESET_INTERVAL_MS` | `5000` ms (throttle na MAC) | `BleTransport.java:107` |
| `NEARBY_THROTTLE_MS` | `2000` ms (na MAC pro `onBleNearby`) | `BleTransport.java:108` |
| `SKIP_LOG_INTERVAL_MS` | `60_000` ms | `BleTransport.java:109` |
| throttle pokusů `connectTo` | `12_000` ms na MAC | `BleTransport.java:684-689` |
| scan fáze | počáteční čekání `2500` ms, scan `12 000` ms, pauza `8000` ms | `BleTransport.java:568`, `600-602` |
| `connectLoop` / `monitorLoop` | `25 000` ms / `30 000` ms | `BleTransport.java:845-857`, `859-891` |
| `addService` čekání | max `6` s | `BleTransport.java:308-311` |
| retry CCCD | max 3 pokusy (attempt 0,1,2), prodleva `400` ms | `BleTransport.java:773-801` |

### 3.2 GATT služba a role

**Periferní role (GATT server)** – `setupServer`, `BleTransport.java:278-320`:
- otevře `BluetoothGattServer` (`BluetoothManager.openGattServer`), přidá primární službu `SERVICE_UUID` (`SERVICE_TYPE_PRIMARY`).
- charakteristiky se přidávají v pořadí **RX, TX** (`BleTransport.java:305-306`):

| Charakteristika | UUID | Properties | Permissions | Odkaz |
|---|---|---|---|---|
| RX | `RX_UUID` | `PROPERTY_WRITE \| PROPERTY_WRITE_NO_RESPONSE` | `PERMISSION_WRITE` | `BleTransport.java:293-297` |
| TX | `TX_UUID` | `PROPERTY_NOTIFY` | `PERMISSION_READ` | `BleTransport.java:298-301` |
| TX CCCD deskriptor | `CCCD_UUID` | — | `PERMISSION_READ \| PERMISSION_WRITE` | `BleTransport.java:302-304` |

- Po `addService` čeká na `onServiceAdded` max 6 s (`CountDownLatch`); při timeoutu nebo výjimce `serverReady=false`, `monitorLoop` to zkouší znovu každých 30 s (`BleTransport.java:308-318`, `873-876`). Callback `onServiceAdded` pouze uvolní latch a zaloguje `status` (úspěch/chybu); hodnotu `status` nijak nekontroluje. Pokud callback dorazí do 6 s, nastaví se `serverReady=true` i při neúspěšném `status` a zavolá se `startAdvertising()` (`BleTransport.java:312-314`, `324-330`).
- Kanál dat: **centrální zapisuje do RX**, **periferní posílá notifikace na TX** – `BleTransport.java:60-64`.

**Centrální role (GATT klient)** – `BleTransport.java:660-841`:
- `connectTo(mac)` (`BleTransport.java:662-709`):
  - klíč = `mac.toUpperCase()`; prázdné/null ignoruje; pokud `!running`, chybí oprávnění nebo adaptér není zapnutý, jen zaloguje a vrátí.
  - Pokud existuje `centralLinks.get(key)` a není `closed`, vrátí (log nejvýš 1× za 60 s na MAC).
  - `attempts` mapa: `now = System.currentTimeMillis()`; pokud `now - last < 12_000` ms, vrátí; jinak uloží `attempts.put(key, now)`.
  - na `control` executoru: `adapter.getRemoteDevice(key)` → `dev.connectGatt(ctx, false, gattCallback, BluetoothDevice.TRANSPORT_LE)` (`autoConnect=false`); `null` → `IOException`; vytvoří `Link(key, dev, true, gatt)` (`central=true`), vloží do `centralLinks` a `gattLinks`, naplánuje `timeoutConnect(key, gatt)` na `control` executoru.
  - `timeoutConnect`: po `15 000` ms, pokud link existuje a `!ready && !closed`, zaloguje a `closeQuietly("GATT timeout")` – `BleTransport.java:711-720`.
- `onConnectionStateChange` (`BleTransport.java:722-739`): najde `Link` podle `gatt`; `connected = (newState == STATE_CONNECTED)`; pokud připojeno: `requestConnectionPriority(CONNECTION_PRIORITY_HIGH)` (chyby ignorovány), pak `requestMtu(517)`; pokud vrátí `false`, rovnou `discoverServices()`. Pokud odpojeno → `l.onDisconnected(...)` → `closeQuietly`.
- `onMtuChanged` (`BleTransport.java:741-748`): `l.setMtu(mtu)` (bez ohledu na `status`; `setMtu` clampuje minimum 23) a `l.discoverServices()`.
- `onServicesDiscovered` (`BleTransport.java:750-767`): `servicesFound=true`; pokud `status != GATT_SUCCESS` → `closeQuietly`; najde `SERVICE_UUID`; `rx = svc.getCharacteristic(RX_UUID)`; pokud `rx == null` → `closeQuietly("chybí RX charakteristika")`; nastaví `l.tx = svc.getCharacteristic(TX_UUID)` (může být null, řeší `subscribe`) a volá `subscribe(l, gatt, 0)`.
- `subscribe` (`BleTransport.java:773-801`): na začátku pokud `l == null || l.closed || l.subscribed` → return; pak znovu najde TX; pokud `null` → `closeQuietly("chybí TX charakteristika")`; `gatt.setCharacteristicNotification(tx, true)`; najde CCCD deskriptor; pokud `null` → `closeQuietly`; `cccd.setValue(BluetoothGattDescriptor.ENABLE_NOTIFICATION_VALUE)` = `{0x01, 0x00}`; `gatt.writeDescriptor(cccd)` – pokud vrátí `true`, čeká na callback `onDescriptorWrite`; pokud vrátí `false`: při `attempt >= 2` (tj. po 3. neúspěšném pokusu) `closeQuietly("writeDescriptor odmítnut")`, jinak po `400` ms na `control` executoru zkusí znovu s `attempt+1`.
- `onDescriptorWrite` (`BleTransport.java:803-815`): jen pro CCCD; pokud `status != GATT_SUCCESS` → `closeQuietly("CCCD status="+status)`; jinak `l.subscribed=true` a `l.startIfReady(true)`.
- `onCharacteristicWrite` (`BleTransport.java:817-823`): pokud RX, `l.onWriteComplete(status)` (uvolní latch čekající na potvrzení zápisu).
- `onCharacteristicChanged` – obě přetížení (starší API s `ch.getValue()` i novější s `byte[] value`) (`BleTransport.java:825-840`): pokud TX, `l.deliver(value)`.

**Periferní callbacky** – `serverCallback`, `BleTransport.java:322-418`:
- `onServiceAdded`: countDown latch, log.
- `onConnectionStateChange`:
  - `STATE_CONNECTED`: pokud existuje starý `peripheralLinks.get(mac)`, `retire("nahrazeno novým BLE spojením")`; `peripheralMtu.put(mac, 23)` (reset na minimum); log.
  - `STATE_DISCONNECTED`: odebere `peripheralLinks.remove(mac)`, `onDisconnected(...)` (zavře link), `peripheralMtu.remove(mac)`, log.
- `onMtuChanged`: `peripheralMtu.put(mac, mtu)`; pokud existuje link, `setMtu(mtu)`; log.
- `onDescriptorWriteRequest` (`BleTransport.java:361-391`):
  - pokud deskriptor není CCCD (`descriptor == null || !CCCD_UUID.equals(uuid)`), jen `respond(...)` a return.
  - `enable = value != null && value.length > 0 && (value[0] & 0x01) != 0` (stačí první bajt bit 0; druhý bajt/velikost se nekontroluje).
  - stávající `peripheralLinks.get(mac)`: vždy `old.retire(...)` (při enable `"protistrana obnovila odběr (nová relace)"`, při disable `"protistrana vypnula notifikace"`).
  - pokud `enable`, vytvoří nový link `newPeripheralLink(device)`; jinak `null`.
  - `respond(device, requestId, responseNeeded)` → pokud `responseNeeded`, `server.sendResponse(device, requestId, GATT_SUCCESS, offset 0, value null)`; chyby ignorovány (`BleTransport.java:436-443`).
  - log a pokud `l != null`, `l.startIfReady(false)`.
  - `newPeripheralLink` (`BleTransport.java:421-434`): `Link(mac, device, false /*central*/, null /*gatt*/)`; MTU převezme z `peripheralMtu.get(mac)` pokud existuje (mohl být vyjednán před CCCD), jinak zůstane 23; `l.subscribed = true`; vloží do `peripheralLinks` (případný předchozí link retire `"nahrazeno novou relací"`); log.
- `onCharacteristicWriteRequest` (`BleTransport.java:393-411`):
  - **nejdřív** `respond(device, requestId, responseNeeded)` (potvrzení GATT_SUCCESS, pokud klient chce response), i pro ne-RX charakteristiku.
  - pokud charakteristika není RX → return (data se zahodí).
  - `l = peripheralLinks.get(mac)`; pokud `l == null || l.closed || !l.subscribed` → `sendSessionReset(device, mac)` a return.
  - pokud `value != null && value.length > 0`, `l.deliver(value)` (jinak nic).
- `onNotificationSent` (`BleTransport.java:413-417`): najde link podle MAC a `l.onNotifySent(status)`.
- `sendSessionReset` (`BleTransport.java:445-464`): throttle `lastReset` per MAC na 5000 ms podle `SystemClock.uptimeMillis()`; najde TX charakteristiku služby na serveru a pošle notifikaci s hodnotou `SESSION_RESET` (`7F FF FF FF`) přes `notifyRaw`; log. Zdravé relace se nejdřív přihlásí k odběru (CCCD), takže reset dostane jen strana, která zapisuje do RX bez aktivního odběru na TX (např. stará relace po restartu serveru).
- Notifikace/západ (`notifyRaw`, `BleTransport.java:471-483`): API 33+ `notifyCharacteristicChanged(device, tx, false, value)` (confirm=false → notification, ne indication); starší API synchronizuje `legacyTxLock`, `tx.setValue(value)` a `notifyCharacteristicChanged(device, tx, false)`. Vrací kód `0` = OK, jinak kód BluetoothStatusCodes; starší API `false` → `-1`.

**Role iniciace (`BleStream.initiator`)** – `BleTransport.java:922-925`:
- `Link.initiator()` vrací `central`; tedy **centrální = initiator=true**, **periferní = initiator=false**. Engine to předá do `Connection` a do rozhodování duplicit (`Engine.java:267-271`).

**Kdy je link „připraven“ a kdo začíná HELLO** – `Link.startIfReady`, `BleTransport.java:935-950`:
- Link se předá Enginu (`listener.onBleStream`, a tím začne `Connection.startWithHello`) právě jednou (`started` CAS), a to až když je `subscribed`: centrální po úspěšném `onDescriptorWrite` (zápis CCCD), periferní hned po přijetí zápisu CCCD s bitem 0 (`onDescriptorWriteRequest`, ještě před `sendResponse`).
- Obě strany pak **ihned a nezávisle** pošlou nešifrovaný HELLO (`Wire.writeRaw`: `i32` délka + rámec typu 1); žádná strana nečeká na HELLO druhé. Příjem HELLO se čte s limitem `MAX_HELLO = 1024` (`Connection.java:116-117`). Teprve po výměně HELLO se odvodí klíče (`Connection.java:127-139`).
- Příchozí notifikace/zápisy se ukládají do `InQueue` už od vzniku linku (`deliver` kontroluje jen `closed`), takže HELLO protistrany, který dorazí dřív než se dokončí lokální inicializace, se neztratí. Windows implementace proto musí mít zaregistrovaný handler `ValueChanged` dřív, než zapíše CCCD.
- Periferní link vzniká až zápisem CCCD, nikoli připojením (`onConnectionStateChange` link nevytváří). Zápis RX bez předchozího CCCD vyvolá `SESSION_RESET` (viz 3.8).

### 3.3 Advertising a tag

**Reklama** – `startAdvertising`, `BleTransport.java:487-522`:
- podmínka: `running`, `!advertising`, adaptér zapnutý a `isMultipleAdvertisementSupported()`; jinak log a konec (zařízení zůstává jen centrální).
- `AdvertiseSettings`: `ADVERTISE_MODE_LOW_LATENCY`, `ADVERTISE_TX_POWER_MEDIUM`, `setConnectable(true)`, `setTimeout(0)`.
- `AdvertiseData`:
  - `addServiceUuid(new ParcelUuid(SERVICE_UUID))`
  - `addManufacturerData(COMPANY_ID = 0xFFFF, tagBytes(ownTag()))`
  - `setIncludeDeviceName(false)` (název zařízení se záměrně neinzeruje)
- `advertiser.startAdvertising(settings, data, advertiseCallback)`; při chybě `advertising=false`.
- `stopAdvertising` – `BleTransport.java:524-530`. `advertiseCallback`: `onStartSuccess` log; `onStartFailure` `advertising=false` a log s kódem (`BleTransport.java:532-561`). Monitor každých 30 s advertising znovu spustí, pokud `serverReady && !advertising` – `BleTransport.java:873-877`.

**Tag v reklamě a jak vzniká** – `BleTransport.java:1253-1276`:
- `ownTag()` = `tagOf(IdentityStore.get(ctx).id)`; při chybě `0`.
- `tagOf(peerId)` (`BleTransport.java:1264-1271`):
  - pokud `peerId == null || peerId.length() < 8` → `0`;
  - jinak `Long.parseLong(peerId.substring(0, 8), 16)` přetypované na `int`: tag = prvních 8 hex znaků peer ID = první 4 bajty SHA-256 veřejného klíče (peer ID je hex prvních 16 bajtů SHA-256), čtené jako big-endian 32bitové číslo; chyba parsování → `0`. Výsledek může být záporný `int`, porovnává se jen rovností.
  - Příklad: peer ID `fb3fa1051c8e5e329a144256973a8a78` → tag `0xFB3FA105` → bajty v reklamě `FB 3F A1 05`.
- `tagBytes(tag)` (`BleTransport.java:1273-1276`): 4 bajty **big-endian**: `{tag>>>24, tag>>>16, tag>>>8, tag}`.
- Skenování (`tagFrom`, `BleTransport.java:649-658`): `record.getManufacturerSpecificData(COMPANY_ID)`; pokud `null` nebo `length < 4` → `0`; jinak se použijí první 4 bajty dat (bez company ID; delší data se ořežou) jako big-endian int: `((data[0]&0xFF)<<24)|((data[1]&0xFF)<<16)|((data[2]&0xFF)<<8)|(data[3]&0xFF)`.
- `getManufacturerSpecificData(0xFFFF)` vrací jen datovou část (bez 2 bajtů company ID); na Windows odpovídá `BluetoothLEManufacturerData.Data` při `CompanyId == 0xFFFF`.
- `tag == 0` znamená „žádný/neplatný tag“ (`isKnownBleTag` vrací false pro 0; `contactIdForTag` vrací null pro 0) – `Engine.java:283-285`, `352-358`. Reklama bez manufacturer dat tedy není chyba: zařízení se bere jako „neznámé“ a Engine se (pokud nebylo v posledních 10 min objeveno) připojí a identitu zjistí z HELLO.
- Engine mapuje tag na kontakt: `contactIdForTag(tag)` projde `app.db.getContacts()`, vrátí první **accepted** kontakt, pro který `BleTransport.tagOf(ct.id) == tag`; jiné (pending) kontakty se nepovažují za známé (`Engine.java:351-358`).

`NEJASNÉ:` Přesné raw AD bajty (flags/typ záznamu, případné rozložení service UUID listu) generuje Android `AdvertiseData`/Bluetooth stack; kód specifikuje jen logický obsah: service UUID `SERVICE_UUID` a manufacturer-specific data s company ID `0xFFFF` a 4bajtovým tagem big-endian. Company ID `0xFFFF` má oba bajty `FF`, takže pořadí bajtů company ID je nerozhodné. Pro kompatibilitu musí Windows reklama obsahovat stejné service UUID a AD typu Manufacturer Specific Data (0xFF) s company ID `0xFFFF` a 4bajtovým tagem; přesná podoba dalších AD polí (flags apod.) v kódu není. Skenující Android strana filtruje jen podle service UUID (`ScanFilter.setServiceUuid`), manufacturer data pro připojení nevyžaduje (bez nich je `tag = 0`). Orientační výpočet velikosti (z BLE specifikace, ne z kódu): flags 3 B + 128bitové UUID 18 B + manufacturer 2+2+4 = 8 B = 29 B z 31 B, takže se nic dalšího (např. jméno) do reklamy nevejde; proto `setIncludeDeviceName(false)`.

### 3.4 Skenování

`scanLoop` – `BleTransport.java:566-612`:
- nejdřív `Thread.sleep(2500)` (nechá doběhnout advertising).
- cyklus: pokud adaptér null/není zapnutý/chybí oprávnění → sleep 5000 a continue; `scanner = adapter.getBluetoothLeScanner()`; pokud null → log, sleep 10000, continue.
- `ScanFilter`: pouze `setServiceUuid(new ParcelUuid(SERVICE_UUID))`.
- `ScanSettings`: `SCAN_MODE_LOW_LATENCY`, `setReportDelay(0)`.
- `scanner.startScan(singletonList(filter), settings, scanCallback)`; `scanCycles++`; log první cyklus, po chybě a každý 30. cyklus.
- `Thread.sleep(12_000)`; `stopScan()`; `Thread.sleep(8_000)`; opakuj. Při výjimce `stopScan()`, `logNext=true`, log warn, sleep 5000.
- `stopScan` – `BleTransport.java:614-619`.
- `scanCallback` (`BleTransport.java:621-647`):
  - `onScanResult`: `result == null || device == null` → return; `mac = safeAddress(device)` (velkými písmeny, při chybě `"?"` – `BleTransport.java:1278-1285`); `tag = tagFrom(result.getScanRecord())`.
  - `notedDevices` (set MAC) způsobí log při prvním spatření MAC (tag `?` pro 0, jinak hex; known/unknown podle `listener.isKnownBleTag(tag)`).
  - throttle `lastNearby` per MAC: pokud od posledního předání `< 2000` ms, return; jinak uloží `now` a zavolá `listener.onBleNearby(mac, tag, result.getRssi())`.
  - `onScanFailed`: log kód.

### 3.5 MTU a velikost bloku

- `Link.mtu` inicializačně `MIN_MTU = 23` – `BleTransport.java:905`; `setMtu(value) { mtu = Math.max(23, value); }` – `BleTransport.java:927-929`.
- `maxPayload()` = `Math.min(MAX_ATTR_LEN (512), Math.max(20, mtu - 3))` – `BleTransport.java:931-933`.
  - při MTU 23 → 20 B (ATT notify/write payload = MTU - 3)
  - při MTU 517 → `min(512, 514)` = **512 B** (strop GATT atributu)
- `sendChunk(chunk)` odmítne `chunk.length > 512` (`IOException`) – `BleTransport.java:979-983`.
- Centrální po připojení požádá `requestMtu(517)`; periferní MTU dostane z `onMtuChanged` a ukládá do `peripheralMtu` per MAC; nový periferní link převezme poslední známé MTU – `BleTransport.java:732-747`, `353-359`, `424-427`.
- `NEJASNÉ` (z kódu nevyřešitelné, ale s odvozením): v kódu se nikde nenastavuje `writeType` RX charakteristiky; API 33+ používá `gatt.writeCharacteristic(rx, chunk, rx.getWriteType())` a starší API `gatt.writeCharacteristic(rx)`. Skutečný typ tedy určuje výchozí hodnota Android třídy `BluetoothGattCharacteristic`. Z paměti znalosti AOSP (v repozitáři to ověřit nelze): konstruktor nastaví `WRITE_TYPE_NO_RESPONSE`, pokud `properties` obsahují `PROPERTY_WRITE_NO_RESPONSE`, jinak `WRITE_TYPE_DEFAULT` (s odpovědí). Protože RX má obě vlastnosti (`WRITE | WRITE_NO_RESPONSE`, `BleTransport.java:293-297`), Android centrála proti Android periferii pravděpodobně zapisuje **Write Without Response** (ATT Write Command). Spolehlivě platí jen: Android periferie přijme oba typy zápisu a na Write Request odpoví `GATT_SUCCESS` (`onCharacteristicWriteRequest`, `respond` jen když `responseNeeded`).
  - Doporučení pro kompatibilitu: Windows periferie musí RX inzerovat jako `Write | WriteWithoutResponse` a obsloužit oba typy (u WriteWithoutResponse se `Respond` nevolá); Windows centrála může zapisovat s odpovědí (`GattWriteOption.WriteWithResponse`), čímž získá potvrzení doručení bloku a řízení toku; Android periferie to přijme (viz výše).

### 3.6 Rámcování proudu přes BLE

Přenáší se **spojitý bajtový tok** tvořený rámci `Wire.writeRaw`/`Wire.readRaw` (4bajtová BE délka + data rámce, kde data rámce = typ + nonce + ciphertext). BLE vrstva nezná hranice `Wire` rámců; každý zápis/notifikace je jen blok bajtů, který se na příjemci připojí do fronty.

- Příjem (`Link.deliver`, `BleTransport.java:959-963`): ignoruje `closed`, `null`, prázdné pole; aktualizuje `lastInbound = SystemClock.uptimeMillis()`; `in.offer(Arrays.copyOf(value, value.length))`.
- `InQueue` (`BleTransport.java:1134-1187`): `LinkedBlockingQueue<byte[]>`; `offer` vloží neprázdný blok; `eof()` vloží prázdné pole jako značku konce (`EOF = new byte[0]`); `read(b,off,len)` bere bloky FIFO v pořadí příchodu a skládá je do požadovaného bufferu; po `EOF` vrací `-1`; `available()` vrací jen zbývající bajty aktuálního bloku. Prázdné bloky se do fronty neukládají.
- Výstup (`Out`, `BleTransport.java:1189-1251`):
  - `write(int b)` ukládá jednotlivé bajty do bufferu `small[32]`; při zaplnění 32 B volá `flushSmall()` (tj. `send`). To slouží ke coalescování 4bajtového délkového prefixu (`Wire.writeRaw` píše délku čtyřmi `write(int)`) s daty.
  - `write(byte[] b, off, len)`: pokud `smallLen > 0`, sloučí `small` + `b[off..]` do jednoho pole a pošle jedním `send(...)` (a vynuluje `smallLen`); jinak pošle `b` přímo. `flushSmall()` pošle zbytek `small`; `flush()` a `close()` volají `flushSmall()`.
  - `send(b, off, len)` (`BleTransport.java:1230-1240`): pokud `link.closed` → `IOException("BLE link uzavřen")`; `chunk = link.maxPayload()` se čte při každém odeslání (MTU se může změnit); cyklicky dělí na bloky velikosti `min(chunk, zbývá)` a každý volá `link.sendChunk(Array.copyOfRange(...))`.
- `sendChunk(chunk)` – `BleTransport.java:979-1037`:
  - pod `synchronized(writeLock)` (na jednom linku může být rozpracovaný nejvýš jeden blok).
  - `deadline = SystemClock.uptimeMillis() + 3000`.
  - smyčka: pokud `closed` → `IOException`; pokud `!subscribed` → `IOException("BLE notifikace nejsou zapnuté")`; vytvoří nový `CountDownLatch(1)`, nastaví `pending=latch`, `pendingStatus=-1`, `tries++`; zavolá `submit(chunk)`.
  - `submit` (`BleTransport.java:1044-1075`):
    - centrální (`central=true`): najde službu a RX; API 33+ `gatt.writeCharacteristic(rx, chunk, rx.getWriteType())`; starší `rx.setValue(chunk); gatt.writeCharacteristic(rx) ? 0 : -1`.
    - periferní (`central=false`): vezme server TX (z `server.getService(SERVICE_UUID).getCharacteristic(TX_UUID)`), `notifyRaw(server, device, tx, chunk)` (notifikace, confirm=false).
    - výjimky `IOException`/`SecurityException`/`RuntimeException` převede na `IOException`.
  - Pokud `rc == 0`: přijato, čeká na latch max `WRITE_TIMEOUT_MS = 6000` ms; timeout → `IOException("BLE zápis timeout 6000 ms")`. `pendingStatus` musí být `BluetoothGatt.GATT_SUCCESS`, jinak `IOException("BLE zápis status=...")`.
  - Pokud `rc != 0`: `pending=null`; `retryable = (rc == -1 || rc == ERROR_BUSY(201) || rc == ERROR_UNKNOWN(Integer.MAX_VALUE))`; pokud není retryable nebo `uptime >= deadline` → `IOException` (`writeCharacteristic odmítnuto` / `notifyCharacteristicChanged odmítnuto` s kódem a počtem pokusů); jinak `Thread.sleep(15)` a opakuj (bez omezení počtu pokusů, jen do 3s deadline). Latch plní `onCharacteristicWrite` (centrální) nebo `onNotificationSent` (periferní) s `pendingStatus=status` – `BleTransport.java:965-977`.
  - Během čekání lze link zavřít/retire: `pendingStatus=-1`, `latch.countDown()`; po probuzení se zkontroluje `closed`/`pendingStatus` → `IOException`.

### 3.7 Časové limity, watchdog a uzavření linku

- `Connection` (společné pro TCP i BLE) – `app/java/com/otutom/notes/net/Connection.java`:
  - handshake timeout `HANDSHAKE_TIMEOUT_MS = 25_000` ms platí pro **ne-Socket** spoje (tedy BLE): naplánuje se při `startWithHello`; pokud po 25 s `!handshaken && !closed`, zavře se `IOException("handshake timeout 25 s (BLE)")` – `Connection.java:27`, `Connection.java:102-110`.
  - pro TCP `Socket`: před odesláním HELLO `setSoTimeout(20_000)` ms; po úspěšném handshaku `setSoTimeout(135_000)` ms – `Connection.java:113-115`, `Connection.java:135-137`. Pro BLE stream se `SoTimeout` nenastavuje (blokující `InQueue`).
  - `Engine.keepaliveLoop` měří ticho přes `Connection.clock()` = `SystemClock.uptimeMillis()` (`Connection.java:35-38`), `lastActivity` se aktualizuje při každém přijatém rámci (`Connection.java:166`). Limit ticha: `eco ? 240_000 : 100_000` ms; při překročení `c.close(new IOException("peer dlouho neodpovídá"))`; jinak `c.ping()` – `Engine.java:382-433`.
  - `Connection.ping()` posílá rámec `PING(10)` s payloadem `i64 System.currentTimeMillis()`; `Engine.onFrame` na `PING` odpoví `PONG(11)` se **stejným payloadem** – `Connection.java:207-211`, `Engine.java:586-591`.
- `BleTransport.monitorLoop` (`BleTransport.java:859-891`): každých 30 s:
  - pokud adaptér null/není zapnutý: pokud `advertising`, nastaví `advertising=false` a zaloguje „adaptér vypnut, spojení se ukončují“ a smyčka pokračuje `continue` (v tomto kódu se linky v této větvi přímo neuzavírají, jen se ukončí reklama; v této iteraci se navíc přeskočí obnova serveru/reklamy i watchdog; linky uzavře až callback odpojení/Connection/Engine).
  - pokud `!serverReady` → `control.execute(setupServer)`; jinak pokud `!advertising` → `control.execute(startAdvertising)`.
  - watchdog: pro každý link `allLinks()` (centrální + periferní): pokud `!closed && now - lastInbound > 300_000` ms (uptime) → `closeQuietly("žádná data 300 s (watchdog)")`. `lastInbound` se inicializuje při vytvoření Linku a aktualizuje v `deliver` každým neprázdným blokem.
- `Link.retire(reason)` (`BleTransport.java:1081-1096`): `closed=true`, `ready=false`, `in.eof()`, probudí čekající latch s `pendingStatus=-1`, odebere link z `centralLinks`/`peripheralLinks` podle MAC, log. **Nezavírá GATT spojení** (např. když fyzické spojení nahradil nový link).
- `Link.closeQuietly(reason)` (`BleTransport.java:1098-1126`): totéž + pokud `gatt != null`, odebere z `gattLinks`, `gatt.disconnect()`, `gatt.close()`; pokud jde o periferní link a neexistuje živý centrální link se stejným MAC, zavolá `server.cancelConnection(device)`. Log.
- `BleTransport.stop()` (`BleTransport.java:237-263`): `running=false`, `stopAdvertising`, `stopScan`, `server.clearServices()`/`close()`, `serverReady=false`, zavře všechny linky (`closeQuietly("BLE zastaveno")`), vyčistí `centralLinks`, `peripheralLinks`, `gattLinks`, `attempts`, `lastNearby`, `lastSkipLog`, `lastReset`, přeruší thready.
- `BleTransport.resetAttempt(mac)` (`BleTransport.java:265-267`): `attempts.remove(mac.toUpperCase())` – používá `Engine.reconnectBluetooth` před novým `connectTo` (`Engine.java:928-934`).
- `connectLoop` (`BleTransport.java:845-857`): každých 25 s zavolá `listener.onBleTick()` (doplňování BLE spojení kontaktům; viz Engine).
- Periferní MTU mapa: při novém fyzickém spojení se nastaví 23 (`BleTransport.java:340`), `onMtuChanged` uloží nové MTU (`BleTransport.java:353-358`), `onConnectionStateChange DISCONNECTED` ji smaže (`BleTransport.java:346`).

### 3.8 `SESSION_RESET`

- Hodnota notifikace na TX: **4 bajty `0x7F 0xFF 0xFF 0xFF`** (`BleTransport.java:105-106`).
- Posílá se, když centrální zapíše data do RX, ale na serveru pro daný MAC neexistuje platný `Link`, nebo je `closed`, nebo `!subscribed` (tj. protějšek nemá aktivní odběr notifikací – typicky stará relace po restartu/aktualizaci aplikace) – `BleTransport.java:394-411`.
- Throttle `SESSION_RESET_INTERVAL_MS = 5000` ms na MAC (`SystemClock.uptimeMillis()`); posílá se přes `notifyRaw(server, device, TX, SESSION_RESET)` – `BleTransport.java:451-464`.
- Efekt u příjemce: notifikace TX se přes `Link.deliver` dostane do `InQueue`; `Connection.readLoop` volá `Wire.readRaw(in, MAX_FRAME)`; první 4 bajty `7F FF FF FF` se přečtou jako BE `i32` = `2147483647` (`0x7FFFFFFF`), což je `> MAX_FRAME (1_300_000)` (a také `> MAX_HELLO = 1024`, takže stejně dopadne i příjem HELLO), takže `readRaw` vyhodí `IOException("bad frame length 2147483647")` → Connection se uzavře a Engine se zkusí připojit znovu – `Wire.java:35-41`, `Connection.java:153`, `BleTransport.java:445-449`. Reset se neposílá periodicky, jen při zápisu do RX bez odběru.

---

## 4. QR pozvánka – `core/Invite.java`

Soubor: `app/java/com/otutom/notes/core/Invite.java`

### 4.1 Konstanty a obecný tvar

| Konstanta | Hodnota | Odkaz |
|---|---|---|
| `PREFIX` | `notesotutom://i/` | `Invite.java:20` |
| `VERSION` | `1` | `Invite.java:21` |
| `REPLY_MAGIC` | 2 bajty `'B','T'` = `0x42 0x54` | `Invite.java:22-23` |

Textový tvar: `"notesotutom://i/" + Crypto.b64(binary)` kde `Crypto.b64` je **base64url bez paddingu** (`A-Z`, `a-z`, `0-9`, `-`, `_`; žádné `=`) – `Invite.java:72-95`, `Crypto.java:214-216`.

QR kód (volitelný kontext): `Qr.encode(content, sizePx)` kóduje přesně tento text jako QR `BarcodeFormat.QR_CODE`, `CHARACTER_SET=UTF-8`, korekce `ErrorCorrectionLevel.L`, `MARGIN=2` – `app/java/com/otutom/notes/ui/Qr.java:27-34`.

### 4.2 Binární formát (před base64url)

Zápis používá `DataOutputStream` (všechna vícebajtová čísla BE); řetězce **nejsou** `Wire.str`, ale vlastní `writeString` = `u8` délka UTF-8 bajtů + UTF-8 bajty (`Invite.java:170-174`, `Invite.java:176-182`). Pořadí polí přesně (`encode`, `Invite.java:72-95`):

| Pořadí | Pole | Typ / velikost | Kódování / pravidlo |
|---:|---|---|---|
| 1 | `version` | `u8` (1 B) | `1` |
| 2 | `pub` | raw 65 B | veřejný klíč P-256 nekoprimovaně `0x04 || X(32) || Y(32)`; **bez délky** (`out.write(pub)`) |
| 3 | `name` | `u8` délka + UTF-8 | `writeString(out, name)` → `trim(name)`; `trim` viz 4.3; max 64 UTF-16 znaků (UTF-8 max 192 B) |
| 4 | `port` | `i32` BE (4 B) | `out.writeInt(port)`; Engine posílá `NetInfo.DEFAULT_PORT = 47821`; parser rozsah nekontroluje |
| 5 | `created` | `i64` BE (8 B) | `out.writeLong(created)` = `System.currentTimeMillis()` v `Invite.create`; parser nekontroluje |
| 6 | `tokenLen` | `u8` (1 B) | `token == null ? 0 : token.length` |
| 7 | `token` | raw `tokenLen` B | jen pokud `token != null`; v `create` se nevaliduje délka (Engine vždy posílá 16B nebo null); parser povoluje jen `tokenLen == 0` nebo `16` |
| 8 | `addressCount` | `u8` (1 B) | `n = min(addresses.size(), 12)` |
| 9 | `addresses` | `n × writeString` | každá adresa: `u8` délka UTF-8 + bajty; `writeString` volá `trim(s)` (tedy max 64 UTF-16 znaků i když `clean` povolil 120 znaků a parser 200 bajtů!) |
| 10 | `replyMagic` | raw 2 B | **jen pokud `isResponse()`** (tj. `replyToken != null && replyToken.length == 16`): `'B'` `'T'` = `42 54` |
| 11 | `replyToken` | raw 16 B | **jen pokud `isResponse()`**: `out.write(replyToken)` |

- Žádná délka celého binárního bloku ani kontrolní součet; celé pole jde do base64url a předpony.
- `Invite.create(pub, name, port, addresses, token [, replyToken])` – `Invite.java:57-65`:
  - spočítá `peerId = Crypto.peerId(pub)` (32 malých hex);
  - pokud `replyToken != null && replyToken.length != 16` → `IllegalArgumentException("reply token")`;
  - `name = trim(name)`, `addresses = clean(addresses)`, `created = System.currentTimeMillis()`.
- `isResponse()` – `Invite.java:67-70`: true právě když `replyToken != null && replyToken.length == 16`.
- `writeString` délka: `u8` = `Crypto.utf8(trim(s)).length`; maximální UTF-8 délka jména/adresy po `trim` 64 UTF-16 jednotek je 192 B (BMP 3B znaky) nebo 128 B (emoji), tedy vždy ≤255; pokud by nastal >255, `writeByte` by useklo (v praxi nenastane).

### 4.3 `trim`, `clean` a normalizace

- `trim(s)` – `Invite.java:148-156`:
  - `null` → `""`;
  - `s = s.trim()` (Java `String.trim()` odstraní znaky ≤ U+0020 na začátku/konci);
  - pokud `s.length() > 64` (UTF-16 code units): `end = Character.isHighSurrogate(s.charAt(63)) ? 63 : 64`; `s = s.substring(0, end)` – nepůlí emoji (surrogate pár) na pozici 63/64.
- `clean(in)` – `Invite.java:158-168`:
  - `null` → prázdný seznam;
  - pro každé `s`: pokud `s != null && !s.trim().isEmpty() && s.length() <= 120 && !out.contains(s)` → `out.add(s.trim())`, max 12 položek. Pozor: podmínka délky `<= 120` i deduplikace `!out.contains(s)` se počítá s **původním neorezaným** `s`, ale ukládá se `s.trim()`; později při `encode` se každá adresa ještě jednou `trim`ne na max 64 UTF-16 znaků.

### 4.4 Parsování (`Invite.parse`, `Invite.java:97-146`)

1. `text == null` → `IllegalArgumentException`.
2. `s = text.trim()`; pokud `!s.startsWith("notesotutom://i/")`, hledá `s.indexOf("notesotutom://i/")`; pokud nalezeno, `s = s.substring(idx)` (tolerantní jen k textu **před** prefixem; text za pozvánkou zůstane součástí base64 a parse selže na `Illegal base64 character`, ověřeno spuštěním `Invite.parse("x " + kód + " y")`; text před prefixem projde), jinak `IllegalArgumentException("prefix")`. Samotné base64 bez prefixu se **nepřijme** (komentář v kódu o „jen base64 těle“ neodpovídá chování).
3. `raw = Crypto.unb64(s.substring(PREFIX.length()).trim())`.
4. Kontrola velikosti: pokud `raw.length < 1 + PUB_LEN + 4 + 8 + 1 + 1` = `80` nebo `raw.length > 4096` → `IllegalArgumentException("size")`. (Skutečná minimální platná struktura s prázdným jménem má 81 B, protože v tomto součtu chybí bajt délky jména; 80B vstup projde kontrolou a selže až při čtení.)
5. `version = u8`; musí být `1`, jinak `IllegalArgumentException("version")`.
6. `pub = fixed 65 B`; `Crypto.decodePublic(pub)` (validace délky/`0x04`/EC bodu); chyba vyhodí výjimku.
7. `name = readString(in, 255)`: `u8 len`, pokud `len > 255` (nemůže nastat, u8 max 255) → chyba; přečte `len` B jako UTF-8.
8. `port = readInt` (i32 BE, bez kontroly rozsahu).
9. `created = readLong` (i64 BE).
10. `tokenLen = u8`; musí být `0` nebo `16`, jinak `IllegalArgumentException("token")`; přečte `tokenLen` B. Při `tokenLen == 0` je `Invite.token` **prázdné pole (`byte[0]`), ne `null`** (`Invite.java:123`; ověřeno spuštěním). Engine kontroluje jen `inv.token != null` (`Engine.java:1622`), takže prázdný token z odpovědní pozvánky ani z pozvánky bez tokenu `null` nevyvolá; implementace má prázdný token chápat jako „žádný“.
11. `n = u8`; pokud `n > 12` → `IllegalArgumentException("addresses")`; pro `i=0..n-1`: `readString(in, 200)` (`u8` délka, pokud >200 → chyba; UTF-8); prázdné adresy se do výsledku nepřidávají.
12. `replyToken`:
    - `rest = in.available()` (počet zbývajících bajtů).
    - Pokud `rest == REPLY_MAGIC.length + 16` (=18): přečte 2 B magic; pokud se nerovnají `'B','T'` → `IllegalArgumentException("trailer")`; přečte 16 B `replyToken`.
    - Jinak: **žádné** další čtení – jiná data za adresami se ignorují kvůli budoucím rozšířením (i např. 17 nebo 19 bajtů se tiše ignoruje, replyToken zůstane null).
13. `peerId = Crypto.peerId(pub)`; vrátí `Invite(peerId, pub, name, port, addrs, token, created, replyToken)`.
14. `readString` – `Invite.java:176-182`: `len = in.readUnsignedByte(); if (len > max) throw new IllegalArgumentException("string"); byte[len]; readFully; new String(b, "UTF-8")`.

Dekódování base64 (vyřešeno z chování Java `Base64.getUrlDecoder()`): přijímá abecedu `A-Za-z0-9-_`, padding `=` je volitelný (správný padding projde, špatný dá `wrong 4-byte ending unit`), jakýkoli jiný znak včetně mezery, nového řádku, `+` a `/` vyhodí `IllegalArgumentException`. Kompatibilní kódování je base64url bez paddingu dle `Crypto.b64`; při čtení doporučeno před dekódováním ořezat okolní bílé znaky (Java dělá `trim()` jen na okrajích). Parser délku `port` ani `created` nevaliduje, takže hodnoty mimo obvyklý rozsah se přijmou tak, jak jsou.

Testovací vektory pozvánky (vygenerovány spuštěním skutečného `Invite.encode()`/`Invite.parse()` z repozitáře, `created` = 1700000000000; pub = `04c7ad0429af085da8a0e65cf64dade90cf7e0777435ed0cc19d0596789cc1593c70720af9cd3f67874879b92c695cc9fa1b8d8c1bacf5fe32a95c8c0394762e07`, peer ID `fb3fa1051c8e5e329a144256973a8a78`):
- První pozvánka (name `Tom`, port 47821, adresy `192.168.1.5`, `fd7a::1`, token `a0a1a2a3a4a5a6a7a8a9aaabacadaeaf`):
  `notesotutom://i/AQTHrQQprwhdqKDmXPZNrekM9-B3dDXtDMGdBZZ4nMFZPHByCvnNP2eHSHm5LGlcyfobjYwbrPX-MqlcjAOUdi4HA1RvbQAAus0AAAGLz-VoABCgoaKjpKWmp6ipqqusra6vAgsxOTIuMTY4LjEuNQdmZDdhOjox`
- Odpověď (token `null`, `replyToken` = tentýž token, adresa `192.168.1.5`):
  `notesotutom://i/AQTHrQQprwhdqKDmXPZNrekM9-B3dDXtDMGdBZZ4nMFZPHByCvnNP2eHSHm5LGlcyfobjYwbrPX-MqlcjAOUdi4HA1RvbQAAus0AAAGLz-VoAAABCzE5Mi4xNjguMS41QlSgoaKjpKWmp6ipqqusra6v`
  (za adresou následuje trailer `42 54` + 16 B replyToken; `tokenLen` = 0 a tedy `Invite.token.length == 0`).

### 4.5 Použití v Engine (životní cyklus pozvánky)

- `Engine.start()` volá `app.db.cleanupInvites()` – maže `pending_invites` starší než 7 dní (`Engine.java:155-156`, `Db.java:489-492`).
- `Engine.createInvite()` – `Engine.java:1558-1569`:
  - `token = Crypto.random(16)`;
  - `app.db.addInvite(token, app.prefs.name())` (uloží hex tokenu a čas `created` do `pending_invites`, `INSERT OR REPLACE` – `Db.java:463-470`);
  - `Invite.create(id.pub, app.prefs.name(), NetInfo.DEFAULT_PORT (47821), NetInfo.localAddresses(ctx), token).encode()`.
- `Engine.createResponseInvite(inviteToken)` – `Engine.java:1571-1584`:
  - vyžaduje `inviteToken != null && length == 16`, jinak `IllegalArgumentException("Neplatný token pozvánky")`;
  - `Invite.create(id.pub, name, 47821, NetInfo.localAddresses(ctx), null /*token*/, inviteToken /*replyToken*/).encode()`.
- `Engine.addContactFromInvite(text)` – `Engine.java:1586-1631`:
  - `Invite.parse(text)`; pokud `inv.peerId.equals(self.id)` → `IllegalArgumentException("self")`.
  - **Odpověď (`inv.isResponse()`)**:
    - vyžaduje `app.db.hasInvite(inv.replyToken)` (token existuje a je mladší 7 dní – `Db.java:473-483`), jinak `IllegalArgumentException("invite-token")`;
    - pokud kontakt neexistuje, `addContact(..., CONTACT_ACCEPTED, inv.addresses, bt null, ...)`, jinak `acceptContact(..., inv.addresses, bt null)`;
    - `removePendingRequest`, `removeInvite(inv.replyToken)`;
    - pokud `connections.get(inv.peerId)` existuje a `handshaken`: `sendContactAccept(c)` a `acceptedConnected(c)` (plná synchronizace/APP_INFO, viz 5.4);
    - `ensureConnected(inv.peerId)`, toast, `Bus.post(REFRESH)`.
  - **První pozvánka (neodpověď)**:
    - pokud kontakt neexistuje: `addContact(..., CONTACT_PENDING, inv.addresses, bt null, token=inv.token)`;
    - jinak pokud existuje a `status == CONTACT_PENDING && inv.token != null`: `updateContactToken(inv.peerId, inv.token)` (aby šlo znovu zobrazit odpověď);
    - `ensureConnected(inv.peerId)`, log, `Bus.post(REFRESH)`.
  - Poznámka: token sám o sobě kontakt nepřijímá; přijetí vyžaduje oboustrannou výměnu (druhá strana naskenuje náš QR / přijme žádost) – komentář `Engine.java:1730-1732`.

---

## 5. Logika připojení a doručování – `net/Engine.java`

Soubor: `app/java/com/otutom/notes/net/Engine.java` (pokud není uvedeno jinak).

### 5.1 Transporty, HELLO a start sítí

- Na pozadí: `Engine.start()` spustí vlákna `vatra-tcp-server` (`acceptLoop`), `vatra-keepalive` (`keepaliveLoop`), `vatra-receipt-retry` (`receiptRetryLoop`), pak obnoví čekající potvrzení z DB a `applySettings()` – `Engine.java:120-159`.
- `hello(int flags)` – `Engine.java:435-439`: vytvoří `Wire.Hello(id.pub, app.prefs.name(), NetInfo.DEFAULT_PORT (47821), Crypto.random(16), flags)`.
  - HELLO payload (bez typu): `u16 BE VERSION=1`, `bytes pub` (i32 délka + 65 B), `str(name,64)`, `i32 tcpPort`, `bytes nonce` (16 B), `i32 flags` – `Wire.java:91-120`, `Protocol.java:5`, `Protocol.java:78-79`.
  - `FLAG_LAN = 1`, `FLAG_BT = 2` – `Protocol.java:78-79`.
- TCP server `acceptLoop` – `Engine.java:360-380`:
  - `ServerSocket` s `setReuseAddress(true)`, `bind(new InetSocketAddress(NetInfo.DEFAULT_PORT))` (port 47821 na všech rozhraních).
  - přijatý `Socket`: `setTcpNoDelay(true)`; `transport = NetInfo.isTailscaleIp(remoteHost) ? "Tailscale" : "LAN"`, `remoteHost = remote IP`, `btMac = null`, `initiator = false`, `hello(FLAG_LAN)`, `startWithHello(pool, hello)`.
- TCP odchozí `connectHost(HostPort hp, String expectPeer)` – `Engine.java:1036-1060`:
  - `new Socket()`, `setTcpNoDelay(true)`, `connect(InetSocketAddress(hp.host, hp.port), 8000)` (timeout **8000 ms**).
  - po úspěchu `Connection(socket, in, out, NetInfo.isTailscaleIp(hp.host) ? "Tailscale" : "LAN", hp.host, null, initiator=true, identity, this)`, `startWithHello(pool, hello(FLAG_LAN))`; `hostResults.put(hp.host, +now)`; vrací `true` již po otevření TCP socketu (nečeká na dokončení handshaku). Parametr `expectPeer` se v těle nepoužívá.
  - při výjimce `hostResults.put(hp.host, -now)`, zavře socket, log, vrací `false`.
  - `hostResults` používá `addressState(peerId, address)` (`Engine.java:1081-1092`): `ADDR_CONNECTED=2`, `ADDR_TRYING=1`, `ADDR_FAILED=0`; úspěch/neúspěch je kladný/záporný timestamp; negativní výsledek znamená `ADDR_FAILED` po dobu 5 minut (`now + r < 5*60_000`), jinak `TRYING`.
- BLE příchozí/odchozí přes `BleTransport`:
  - `startBluetooth()` (`Engine.java:263-327`) vytvoří `BleTransport` s listenerem:
    - `onBleStream(stream, mac, initiator)` (`Engine.java:267-275`): `new Connection(stream, stream.input(), stream.output(), "BLE", null /*remoteHost*/, mac /*btMac*/, initiator, IdentityStore.get(ctx), Engine.this)` a `c.startWithHello(pool, hello(FLAG_BT))`; při chybě `stream.close()`.
    - `isBleConnected(mac)` → `hasBleMac(mac)` (projde `bleConnections`, hledá `!closed && handshaken && mac.equalsIgnoreCase(c.btMac)`) – `Engine.java:329-336`.
    - `isKnownBleTag(tag)` → `tag != 0 && contactIdForTag(tag) != null` – `Engine.java:283-285`.
    - `onBleNearby(mac, tag, rssi)` – `Engine.java:288-314`:
      - pokud `hasBleMac(mac)` → return;
      - `pid = tag == 0 ? null : contactIdForTag(tag)`; `ct = pid == null ? null : getContact(pid)`;
      - pokud `ct != null`: pokud `ct.accepted()`: pokud se `mac` liší case-insensitive od `ct.btAddress`, `mergeContactEndpoints(pid, null, mac)` (uloží aktuální BLE adresu kvůli randomizaci MAC); pokud `!hasBleConnection(pid)`, `ble.connectTo(mac)`. Pak vždy return (i když kontakt není accepted). 
      - pokud `ct == null` (neznámé zařízení s naší službou): pokud `!recentlyDiscoveredBle(mac)`, zaloguje a `ble.connectTo(mac)` (handshake zjistí identitu; zařízení se objeví v seznamu okolí). `recentlyDiscoveredBle(mac)` (`Engine.java:338-349`) = v `seen.values()` existuje `SeenPeer` se stejným `btMac` (case-insensitive) a `now - lastSeen < 10*60_000` ms.
    - `onBleTick()` (`Engine.java:316-323`): pro každý **accepted** kontakt s neprázdným `btAddress`, pokud `!hasBleConnection(ct.id)`, zavolá `ble.connectTo(ct.btAddress)` (bez `resetAttempt`; interní throttle 12 s v `connectTo`).
  - `hasBleConnection(pid)` – `Engine.java:876-879`: `bleConnections.get(pid)` existuje, `handshaken && !isClosed()`.
  - `hasBleMac(mac)` – `Engine.java:329-336` popsáno výše.
- `applySettingsNow()` – `Engine.java:195-226`:
  - `lanEnabled()` → `startDiscovery()`, jinak `discovery.stop()`, `discovery=null`;
  - `btEnabled()` → `startBluetooth()`, jinak `ble.stop()`, `ble=null` a zavře všechny `bleConnections` s `IOException("Bluetooth vypnuto v nastavení")`;
  - pokud `discovery != null`: `setInterval(prefs.eco() ? 90 : 30)` a `setExtraAddresses(prefs.customAddresses())`;
  - log stavu; `refreshEndpoints()` (`Engine.java:229-234`): pro každé primární `connections` s existujícím accepted kontaktem a `handshaken` pošle `sendContactAccept(c)` (po změně vlastních adres).
- `Engine.stop()` (`Engine.java:161-180`): `running=false`, zavře server, `discovery.stop()`, `ble.stop()`, přeruší thready, zavře všechny `connections` i `bleConnections`, vyčistí mapy, notifikuje UI.
- `keepaliveLoop()` (`Engine.java:382-433`): každých `eco ? 60s : 30s` (sleep); pokud `lanEnabled && discovery==null` → `startDiscovery()`; pokud `btEnabled` → `startBluetooth()`; ticho/uzavření viz 3.7; pak `ping()` na živé handshakované spoje; pro všechny accepted kontakty `ensureConnected(ct.id)`; pro primární spoje s `handshaken` a transportem `BLE` zkusí `tryLanUpgrade(c.peerId)`.

### 5.2 Primární LAN vs BLE a řešení duplicit

Mapy – `Engine.java:60-63`:
- `connections`: **primární datové spojení** `peerId → Connection` (LAN/Tailscale má přednost, jinak BLE).
- `bleConnections`: trvale otevřená BLE spojení `peerId → Connection` (nejvýš jedno na peer; drží se souběžně s LAN jako záloha).
- `allConnections(peerId)` – `Engine.java:2029-2039`: vrací `connections.get(peerId)` pokud `handshaken && !closed`; pak `bleConnections.get(peerId)` pokud je jiný objekt než primární, `handshaken && !closed`. Bez duplicit.
- `sendEverywhere(peerId, type, payload)` – `Engine.java:2077-2083`: zavolá `c.send(type,payload)` na **všechny** `allConnections(peerId)`; vrací true, pokud alespoň jedno `send` vrátilo true (zařazeno k odeslání). Doručení potvrdí cesta, která skutečně projde.

**`onHandshake(Connection c, Wire.Hello hello)`** – `Engine.java:443-579`:

1. Předpoklady: Engine běží, `c.peerId != null` (odvozen z `Crypto.peerId(hello.pub)` v `Connection.startWithHello` – `Connection.java:121-122`), jinak `c.close(null)`.
2. `newBt = isBtTransport(c.transport)` (`"BLE"`), `id = IdentityStore.get(ctx)`.
3. **Větev BLE (`newBt == true`)** – `Engine.java:456-485`:
   - `oldBt = bleConnections.get(pid)`; `oldWasPrimary = oldBt != null && connections.get(pid) == oldBt`.
   - Pokud `oldBt != null && oldBt != c`:
     - `preferOutgoing = id.id.compareTo(pid) < 0` (lexikografické porovnání 32znakových hex peer ID; menší ID preferuje odchozí spojení).
     - `keepNew = c.initiator == preferOutgoing`.
     - Pokud `!keepNew`: zaloguje a `c.close(new IOException("duplicitní BLE spojení"))` a return (nové zavrženo).
     - Jinak `bleConnections.put(pid, c)`; pokud `oldWasPrimary`, `connections.put(pid, c)`; log „BLE spojení nahrazeno...“; `oldBt.close(new IOException("nahrazeno novějším BLE spojením"))`.
   - Jinak `bleConnections.put(pid, c)`.
   - Primární spojení: `primary = connections.get(pid)`; pokud `primary == null || primary.isClosed()`, `connections.put(pid, c)`. **Existující živé LAN spojení zůstává primární**; BLE se jen přidá do `bleConnections` jako záloha.
4. **Větev LAN/Tailscale (`newBt == false`)** – `Engine.java:486-509`:
   - `existing = connections.get(pid)`.
   - Pokud `existing != null && existing != c && isLanTransport(existing.transport)` (`"LAN"` nebo `"Tailscale"`):
     - (stav `existing` – zda je ještě živé / `handshaken` – se nekontroluje; i zavřené nebo nehandshakované LAN spojení spustí toto pravidlo)
     - stejné pravidlo směru: `preferOutgoing = id.id.compareTo(pid) < 0`; `keepNew = c.initiator == preferOutgoing`;
     - pokud `!keepNew`: log a `c.close(new IOException("duplicitní spojení"))`, return;
     - jinak `connections.put(pid, c)`; log „LAN spojení nahrazeno...“; `existing.close(new IOException("nahrazeno lepším spojením"))`.
   - Jinak (žádné existující primární LAN, nebo existující primární je BLE): `connections.put(pid, c)` – **handshakované LAN/Tailscale vždy převezme primární roli** (BLE zůstává v `bleConnections`).
5. `primary = connections.get(pid) == c`.
6. Aktualizace `SeenPeer` (`Engine.java:524-527`): `new SeenPeer(pid, hello.name, hello.pub, c.remoteHost, hello.tcpPort, c.btMac, c.transport, now)`; spojí s existujícím přes `old.merge(sp)`.
7. `endpoints` (`Engine.java:529-537`):
   - nejprve všechny `seen.get(pid).addresses` (inzerované adresy, např. z Discovery),
   - pokud `c.remoteHost != null && hello.tcpPort > 0`, přidá `formatHostPort(c.remoteHost, hello.tcpPort)` (pokud tam ještě není).
8. Pokud kontakt neexistuje (`ct == null`) a buď byl v `nearbyIntent` (smazán `nearbyIntent.remove(pid)`), nebo `c.remoteHost != null && manualHosts.contains(c.remoteHost)` (smazán `manualHosts.remove`) → `app.db.addContact(pid, hello.name, hello.pub, CONTACT_PENDING, endpoints, c.btMac)` (`Engine.java:538-551`).
9. Párování: pokud `c.remoteHost != null`, přesune se případné `pairings.remove("host:" + c.remoteHost)` na klíč `pid`; pokud existuje párování `pair.initiator && state == CONNECTING`, `beginPairing(c, pair)` – `Engine.java:552-560`.
10. Pokud `ct != null` (`Engine.java:561-573`):
    - `mergeContactEndpoints(pid, endpoints, c.btMac)` (do DB přidá adresy, max 20, a nastaví `bt_addr`, pokud neprázdné – `Db.java:353-369`);
    - `touchContact(pid, hello.name)`;
    - **rozhodovací větev**:
      - `primary && ct.status == CONTACT_PENDING` → `sendContactRequest(c)`;
      - jinak `primary && ct.status == CONTACT_ACCEPTED` → `acceptedConnected(c)`;
      - jinak `ct.status == CONTACT_ACCEPTED` (tj. **neprimární** accepted spojení, typicky nové BLE při existujícím LAN) → `resendUndelivered(c)`.
11. `notifyConnections()`, log, `Bus.post(CONNECTION)`, `Bus.post(REFRESH)`.

`NEJASNÉ:` identita MAC v BLE na Windows: Android používá `BluetoothDevice.getAddress()` velkými písmeny; Engine ukládá `btAddress` a porovnává `equalsIgnoreCase`, `BleTransport` klíčuje `toUpperCase()`. Windows BLE může používat Bluetooth address / device ID; mapování na tento MAC řetězec (včetně randomizovaných adres) není v kódu řešeno.

### 5.3 `onClosed` a přepnutí primárního kanálu

`onClosed(Connection c, Throwable error)` – `Engine.java:700-772`:
- pokud `c.peerId != null`:
  - pokud `isBtTransport(c.transport)` → `bleConnections.remove(pid, c)`;
  - `wasPrimary = connections.remove(pid, c)`;
  - pokud `wasPrimary`: `alt = fallbackConnection(pid, c)` (`Engine.java:2042-2048`) – jediný kandidát je `bleConnections.get(pid)` pokud `!= c && handshaken && !closed`; pokud existuje:
    - `connections.put(pid, alt)`;
    - log „výpadek ... data přebírá ...“;
    - pokud má kontakt accepted → **`acceptedConnected(alt)`** (po přepnutí na BLE se pošle plná synchronizace/APP_INFO po BLE).
  - smaže `historyIncoming` klíče začínající `pid + ":"`.
- `replaced = error != null && error.message != null && (msg.contains("duplicitní") || msg.contains("nahrazeno"))`.
- log stavu (`next`: pokud existuje jiný živý primární; jinak pro BLE „BLE se zkusí znovu navázat“; jinak „zkusí se LAN znovu; BLE zůstává připravené“ / „zkusí se LAN i BLE znovu“).
- pokud `running && pid != null && !replaced` a kontakt je accepted (`Engine.java:756-768`):
  - pokud `btLink` (uzavřelo se BLE): pokud má kontakt neprázdný `btAddress` a `!hasBleConnection(pid)` → `reconnectBluetooth(pid, ct)`;
  - jinak (uzavřelo se LAN/Tailscale): `ensureConnected(pid)`.
  - `reconnectBluetooth(peerId, ct)` (`Engine.java:928-934`): vrátí se, pokud `ct == null`, `btAddress` je null/prázdná, `ble == null` nebo už `hasBleConnection(peerId)`; jinak zavolá `ble.resetAttempt(ct.btAddress)` (smaže 12s throttle) a `ble.connectTo(ct.btAddress)`.
- `notifyConnections()`, `Bus.post(CONNECTION)`, `Bus.post(REFRESH)`.

### 5.4 Kdy se posílá `APP_INFO`, sync a co vše po připojení

**`acceptedConnected(Connection c)`** – `Engine.java:1827-1851`; volá se, když je kontakt accepted a spojení se stává **primárním** (po handshaku v `onHandshake`, po `CONTACT_ACCEPT`/přijetí žádosti, po párování, po přepnutí na BLE v `onClosed`, po `createResponseInvite`/`acceptRequest` apod.). Pořadí kroků přesně:

1. **Fronta přímých zpráv**: `app.db.getOutgoingMessages(c.peerId, 100)` = `is_group=0 AND peer_id=? AND incoming=0 AND state IN (1,2)` (`STATE_QUEUED=1`, `STATE_SENT=2`), řazeno `timestamp ASC, id ASC`, limit clamp 1..500 – `Db.java:690-702`. Pro každou zprávu:
   - `payload = textPayload(m)` (viz 5.5);
   - pošle `Protocol.TEXT(30)` po **všech** `allConnections(c.peerId)`; pokud alespoň jedno `send` vrátí true → `updateMessageState(m.id, STATE_SENT)` a `scheduleReceiptRetry(m.id)`.
2. `flushQueuedGroupPosts(c)` – `Engine.java:1899-1918`: pro každou skupinu `app.db.getGroups(0)` (jen chat skupiny, `kind=0`, řazeno `last_msg_time DESC, name COLLATE NOCASE ASC` – `Db.java:527-534`), pokud je `c.peerId` členem `MEMBER_JOINED(1)`: `getQueuedGroupPosts(groupId, selfId, 200)` = `is_group=1`, autor self, `incoming=0`, `state IN (1,4)` (`QUEUED`/`FAILED`), timestamp ASC limit clamp 1..200 (`Db.java:750-762`); pro každý `GROUP_POST` encodePostPayload(posts); `sendEverywhere(c.peerId, GROUP_POST, payload)`; pokud true → `updateMessageState(post.id, STATE_SENT)` a `scheduleReceiptRetry(post.id)`, jinak `break`.
3. `sendGroupInvitesFor(c)` – `Engine.java:2371-2378`: pro každou skupinu z `app.db.getGroups()` (všechny druhy), kde je peer člen `MEMBER_INVITED(0)` → `sendGroupInvite(g.id, c.peerId)` (rámec `GROUP_INVITE(40)` přes všechny `allConnections(peerId)`; payload `Codec.encodeInvite` – mimo rozsah této části).
4. **`syncGroups(c)`** – `Engine.java:3164-3184`: pro skupiny `getGroups(0)` (chat skupiny), kde jsou **oba** (self i peer) `MEMBER_JOINED`: sebere `gid` a `known` = `app.db.getGroupMessageIds(g.id, Protocol.MAX_SYNC_IDS = 100)` (nejnovější ID zpráv včetně smazaných `deleted_messages`, řazeno `timestamp DESC`, limit clamp 1..500 – `Db.java:1089-1103`). Pokud je seznam `gids` neprázdný, pošle `Protocol.SYNC_REQUEST(50)` s `Codec.encodeSyncRequest(gids, known)` po `c`.
   - Payload `SYNC_REQUEST` (`Codec.java:534-580`): `u8 version=1`; `u16 BE groupCount`; pro každou skupinu: `str(groupId, 64)`; `u16 BE idCount`; `idCount × 16 B` raw ID (hex ID z DB přes `Crypto.unhex`). Encoder filtruje ID jen na `id != null && id.length() == 32`, max `MAX_SYNC_IDS=100`; `groupCount` neclampuje (decoder odmítne `>100`). Decoder: `groups > 100` → chyba, `str(64)` groupId, `n > 100` → chyba, `n × fixed(16)` → hex string; `requireEnd`.
5. `sendMembersFor(c)` – `Engine.java:3147-3162`: pro každou skupinu `app.db.getGroups()` (všechny), kde jsou self i peer `MEMBER_JOINED`, pošle `Protocol.GROUP_MEMBERS(43)` s `Codec.encodeMembers(g, allMembers, priv)` – `c` (payload nese podepsaný seznam členů, formát v jiné části specifikace).
6. **`syncNotes(c)`** – `Engine.java:3293-3317`: pro sešity `getGroups(1)` (`kind=1`), kde jsou self i peer `MEMBER_JOINED`: `getAllNotes(g.id, Protocol.MAX_NOTE_SYNC_IDS = 1000)` (`notes WHERE notebook_id=? ORDER BY updated ASC LIMIT clamp 1..1000` – `Db.java:1819-1829`), sestaví seznam `(ids, updated)` a `Codec.NoteSync(g.id, ids, updated)`; pokud je seznam neprázdný, pošle `Protocol.NOTE_SYNC_REQUEST(55)` s `Codec.encodeNoteSyncRequest(list)` po `c`.
   - Payload `NOTE_SYNC_REQUEST` (`Codec.java:690-730`): `u8 version=1`; `u16 BE notebookCount` = `min(list.size(), 200)`; pro každý sešit: `str(notebookId, 64)`; `u16 BE noteCount` = `min(ids.size(), MAX_NOTE_SYNC_IDS=1000)`; pro každou poznámku: `str(noteId, 64)`, `i64 BE updated`. Decoder odmítne `count>200` nebo `noteCount>1000`, čte `str(64)` a `i64`, `requireEnd`.
7. **`sendAppInfo(c)`** – `Engine.java:3621-3629`: pošle `Protocol.APP_INFO(52)` s payloadem:
   - `u8 version = 1`;
   - `str(versionName, 32)` (`App.versionName(ctx)` z `packageInfo.versionName`, znaky i bajty max 32 dle `Wire.str`);
   - `i32 BE versionCode` (`App.versionCode(ctx)` z `packageInfo.versionCode`).
   - `handleAppInfo` (`Engine.java:3631-3642`): čte `u8 ver`; pokud `ver != 1` → tiše return (bez chyby, nečte zbytek); `str(32) version`; `i32` versionCode (hodnota se ignoruje); `requireEnd`; pokud `version.isEmpty()` return; `app.db.setContactAppVersion(c.peerId, version)`; `autoSendUpdate(c.peerId, version)`; `Bus.post(REFRESH)`.
   - `autoSendUpdate` (`Engine.java:3666-3683`): pokud je `peerVersion` neprázdná a `App.versionOlder(peerVersion, mine)` (`App.java:61-87`: porovnání částí oddělených `.`, před prvním `-` se odřízne, z každé části se odstraní nečíslice a parsuje int; chybějící části = 0; první rozdíl rozhoduje; neznámá/prázdná je starší), kontakt accepted, a není nastavený pref flag `"apk_sent:" + peerId + ":" + mine` → flag se nastaví a asynchronně `sendSelfApk(singletonList(peerId))`.
8. `requestMissingDirect(c)` – `Engine.java:1921-1929`: `getMissingDirectAttachments(c.peerId, 20)` – přímé příchozí zprávy s přílohou, která nemá stažený soubor (limit clamp v Db) → pro každou `requestAttachmentFrom(m, c.peerId)`.
9. `resendDeletes(c.peerId)` – `Engine.java:3082-3100`: pro `app.db.getDeletedRefs(300)` (smazané zprávy) pošle `Protocol.MESSAGE_DELETE(48)` s `Codec.encodeDelete(group, convId, id, selfId, now, priv)` všem `sendEverywhere(peerId, ...)`, pokud group členství peer je `MEMBER_JOINED`, nebo direct `convId == peerId`.

**`resendUndelivered(Connection conn)`** – `Engine.java:1857-1896`; volá se při handshaku **neprimárního** accepted spojení (typicky BLE dorazí, když primární je LAN) a při jiných příležitostech podle kódu:
1. přímé zprávy `getOutgoingMessages(peerId, 100)` (`state IN (1,2)`): pro každou pošle `TEXT` přes všechny `allConnections(peerId)`; pokud alespoň jedno `send` true → stav `STATE_SENT`, `scheduleReceiptRetry(m.id)`.
2. pro každou skupinu `getGroups(0)`, kde peer je `MEMBER_JOINED`:
   - `getQueuedGroupPosts(g.id, selfId, 50)` (`state IN (1,4)`, limit 50): `sendEverywhere(peerId, GROUP_POST, Codec.encodePostPayload(post))`; pokud true → state `STATE_SENT`, `scheduleReceiptRetry(post.id)`.
   - `getAwaitingGroupPosts(g.id, selfId, 50)` (`state == 2`, limit 50): pokud `!app.db.hasPostReceipt(post.id, peerId)`, pošle `sendEverywhere(peerId, GROUP_POST, Codec.encodePostPayload(post))` (bez změny stavu a bez nového schedule).
3. `requestMissingDirect(conn)`.
- `resendUndelivered` **neposílá** `APP_INFO`, group members, group invites, delete sync ani notes sync; to dělá jen `acceptedConnected`.

**Shrnutí, kdy se `APP_INFO`/sync posílá:**
- Při každém úspěšném handshaku primárního spojení s kontaktem ve stavu `CONTACT_ACCEPTED` → `acceptedConnected` → `syncGroups`, `sendMembersFor`, `syncNotes`, `sendAppInfo` (v tomto pořadí, před nimi ještě fronta zpráv, skupinové příspěvky a pozvánky do skupin; rámce se řadí do writeru spojení `c`).
- Když se kontakt právě stal accepted na existujícím primárním handshakovaném spojení (`CONTACT_ACCEPT`, vzájemná žádost, dokončení párování, odpověď na pozvánku) → `acceptedConnected`.
- Když primární LAN spojení vypadne a BLE se stane primárním (fallback v `onClosed`) → `acceptedConnected(alt)`.
- Při handshaku **neprimárního** BLE (LAN stále žije) → pouze `resendUndelivered`, **žádný** `APP_INFO`/sync.
- Při handshaku kontaktu ve stavu `CONTACT_PENDING` na primárním spojení → `sendContactRequest`, žádný `APP_INFO`/sync.

### 5.5 `ensureConnected`, pořadí adres a upgrade na LAN

`ensureConnected(String peerId)` – `Engine.java:889-925`:
1. `ct = app.db.getContact(peerId)`; pokud `ct == null || ct.removed()` → return. (`removed()` = status `CONTACT_REMOVED(2)`; pending kontakty tedy také procházejí.)
2. `primary = connections.get(peerId)`;
   `lanOk = primary != null && isLanTransport(primary.transport) && primary.handshaken && !primary.isClosed()`;
   `btOk = hasBleConnection(peerId)`;
   `wantBt = ble != null && ct.btAddress != null && !ct.btAddress.isEmpty()`.
3. Pokud `lanOk && (btOk || !wantBt)` → return. (Tedy pokud LAN běží a buď BLE není potřeba, nebo už BLE běží, hotovo. Pokud LAN běží a `wantBt && !btOk`, pokračuje se kvůli doplnění BLE zálohy.)
4. Rate limit `connectAttempts` per `peerId`: pokud `last != null && now - last < 10_000` ms → return; jinak `connectAttempts.put(peerId, now)`. `connectAttempts.remove(peerId)` dělá jen `setSavedAddresses` (`Engine.java:1094-1100`).
5. Zaloguje plán; `pool.execute`:
   - pokud `!lanOk`: pro `a` v `candidateAddresses(peerId, ct)` v pořadí:
     - `hp = NetInfo.parseHostPort(a, NetInfo.DEFAULT_PORT)`, `null` přeskočí;
     - `if (connectHost(hp, peerId)) break;` – **zastaví se při prvním úspěšném otevření TCP socketu** (i když handshake ještě neproběhl).
   - pokud `wantBt && !hasBleConnection(peerId)`: `reconnectBluetooth(peerId, ct)` (reset throttle pokusů MAC + `ble.connectTo`).

`candidateAddresses(peerId, ct)` – `Engine.java:936-960`, pořadí priorit (`LinkedHashSet`, přesná shoda textu):
1. `ct.saved` – uživatelsky uložené adresy zařízení (trim, neprázdné), v uloženém pořadí; v DB sloupec `saved_addresses` komentář „pořadí = priorita“ – `Db.java:371-376`.
2. `seen.get(peerId).addresses` – adresy inzerované/pozorované (trim, neprázdné).
3. `ct.addresses` – adresy kontaktu (trim, neprázdné).
4. `NetInfo.formatHostPort(sp.host, sp.port)` – pokud `seen` má `host != null && port > 0`.
(Výsledné adresy jdou v tomto pořadí do `parseHostPort(..., 47821)`; IPv4 se v této funkci nijak nepřesouvá dopředu, na rozdíl od `NetInfo.advertisedAddresses`/`knownAddresses`.)

`setSavedAddresses(peerId, addresses)` – `Engine.java:1094-1100`: uloží do DB `setSavedAddresses`, smaže rate-limit `connectAttempts.remove(peerId)`, zavolá `ensureConnected(peerId)`, `Bus.post(REFRESH)`.

`tryLanUpgrade(peerId)` – `Engine.java:970-991`:
- voláno z `keepaliveLoop` pro primární spojení, které je `handshaken`, `!closed`, `isBtTransport(transport)`.
- rate limit `lanUpgrades` per peer: `min = prefs.eco() ? 180_000 : 60_000` ms; pokud od posledního méně, return; jinak uloží `now`.
- `ct = getContact(peerId)`; pokud null return; `pool.execute`: zkusí `candidateAddresses(peerId, ct)` v pořadí, `parseHostPort`, `connectHost`; při prvním úspěchu `return` (nepokračuje na další adresy).
- Když se LAN spojení úspěšně handshakuje, v `onHandshake` převezme primární roli (5.2) a BLE zůstane v `bleConnections`.

`bestConnection(peerId)` (`Engine.java:2055-2070`) pro přenosy jedinou cestou (přílohy): pokud primární existuje v `allConnections` a `now - primary.lastActivity < (eco ? 150_000 : 90_000)` ms, vrátí primární; jinak vrátí spojení s nejnovějším `lastActivity` z `allConnections` (při rovnosti první v pořadí).

### 5.6 Přímé zprávy, potvrzení a opakování nedoručených

#### 5.6.1 Payload `TEXT` (typ 30)

`textPayload(Message m)` – `Engine.java:2003-2014`; výsledek `dropType` (bez typového bajtu, typ jde v `Connection.send(30, payload)`):

| Pořadí | Pole | Typ / limit | Hodnota |
|---:|---|---|---|
| 1 | `ver` | `u8` | `1` |
| 2 | `id` | `str(64)` | ID zprávy, 32 malých hex znaků (`randomId()` = `Crypto.hex(Crypto.random(16))`, `Engine.java:4098-4100`) |
| 3 | `text` | `lstr(Protocol.MAX_TEXT = 8000)` | text, `i32 BE` délka + UTF-8 (max 8000 UTF-16 znaků při odeslání) |
| 4 | `attachmentId` | `str(64)` | prázdné `""` nebo 32 hex ID přílohy |
| 5 | `attachmentName` | `str(Protocol.MAX_FILE_NAME = 200)` | prázdné nebo název |
| 6 | `attachmentSize` | `i64` BE | 0 nebo velikost přílohy (příjemce validuje `0 <= size <= MAX_ATTACHMENT = 40_000_000`, `Protocol.java:72`) |
| 7 | `attachmentMime` | `str(128)` | prázdné nebo MIME |
| 8 | `timestamp` | `i64` BE | `System.currentTimeMillis()` odeslání |
| 9 | `replyTo` | `str(128)` | prázdné nebo ID zprávy, na kterou se odpovídá |

`handleText` – `Engine.java:2185-2216`:
- vyžaduje existující accepted kontakt (`ct != null && ct.accepted()`), jinak return.
- čte stejná pole v pořadí; `requireEnd`; `id` musí odpovídat `[0-9a-f]{32}`; `attachmentId` pokud neprázdné také `[0-9a-f]{32}`; `attachmentSize < 0 || > 40_000_000` → chyba.
- pokud `isMessageDeleted(id)` → return po načtení polí, před insertem; RECEIPT se v tom případě **neposílá**.
- vytvoří `Message(... STATE_INCOMING, incoming=true)`; `insertMessage` vrací `added` (duplicita podle ID → false); `touchContact(c.peerId, c.peerName)`.
- **Vždy** po insertu (i když `added == false`, tj. duplicita) pošle zpět `Protocol.RECEIPT(32)` s `receiptPayload(id, c.transport)` po stejném spojení `c`.
- Pokud `added`: notifikace, případně stažení přílohy, `Bus.post(MESSAGE)`, `Bus.post(REFRESH)`.

#### 5.6.2 Payload `RECEIPT` (typ 32)

`receiptPayload(String id, String transport)` – `Engine.java:2020-2023`:

| Pořadí | Pole | Typ | Hodnota |
|---:|---|---|---|
| 1 | `id` | `str(64)` | ID potvrzené zprávy (bez `ver` bajtu!) |
| 2 | `flag` | `u8` | `isBtTransport(transport) ? Protocol.FLAG_BT (2) : Protocol.FLAG_LAN (1)`; `transport` je `c.transport` spojení, po kterém TEXT přišel (`"BLE"` → 2, `"LAN"`/`"Tailscale"` → 1) |

`handleReceipt` – `Engine.java:2218-2271`:
- čte `id = str(64)`; `flag = in.remaining() > 0 ? in.u8() : Protocol.FLAG_LAN` (starší verze bez `flag` → default 1); `requireEnd()`.
- `m = app.db.getMessage(id)`; pokud null return.
- **Skupinová zpráva (`m.group`)**:
  - pokud `m.incoming || c.peerId == null` return;
  - musí existovat člen `app.db.getMember(m.groupId, c.peerId)` se statusem `MEMBER_JOINED(1)`, jinak return;
  - `addPostReceipt(id, c.peerId)`;
  - spočítá `expected` = počet členů skupiny `MEMBER_JOINED` kromě self; `got` = počet těch, kteří mají post receipt; pokud `expected > 0 && got >= expected` → `updateMessageState(id, STATE_DELIVERED(3))`, `clearReceiptRetry(id)`, log; jinak pokud `m.state == STATE_DELIVERED` (členů přibylo) → `updateMessageState(id, STATE_SENT(2))`;
  - `flag` se pro skupinové potvrzení nepoužívá; `Bus.post(REFRESH)`.
- **Přímá zpráva**:
  - pokud `m.incoming || !c.peerId.equals(m.peerId)` return;
  - pokud už `m.state == STATE_DELIVERED(3) || STATE_DELIVERED_BT(5)` → return (první potvrzení vyhrává);
  - `viaBt = (flag & FLAG_BT(2)) != 0`;
  - `updateMessageState(id, viaBt ? STATE_DELIVERED_BT(5) : STATE_DELIVERED(3))`;
  - `clearReceiptRetry(id)`;
  - pokud `viaBt`, zaloguje „doručena přes ...“; `Bus.post(REFRESH)`.

#### 5.6.3 Stav zpráv a fronta

Konstanty – `Protocol.java:90-96`: `STATE_INCOMING=0`, `STATE_QUEUED=1`, `STATE_SENT=2`, `STATE_DELIVERED=3`, `STATE_FAILED=4`, `STATE_DELIVERED_BT=5`.

`sendText(peerId, text, replyTo, att)` – `Engine.java:1933-1969`:
- vyžaduje existující accepted kontakt; délka textu max `MAX_TEXT=8000` (kontrola `text.length()` v UTF-16 jednotkách).
- `id = randomId()`; případná příloha dostane vlastní `attId = randomId()`, přesune se do úložiště; vytvoří zprávu `STATE_QUEUED(1)`, `incoming=false`, `timestamp=now`; `insertMessage`.
- `sent = sendEverywhere(peerId, TEXT, textPayload(m))`; pokud true → `STATE_SENT(2)`; jinak `ensureConnected(peerId)`.
- **Vždy** `scheduleReceiptRetry(id)`; `Bus.post(REFRESH)`.

`retryMessage(id)` – `Engine.java:1971-2001`: ruční opakování; zpráva musí existovat a nebýt incoming; nastaví `STATE_QUEUED`; pro skupinu rozešle `GROUP_POST` jen členům `MEMBER_JOINED` bez post receipt; pro přímou přes všechny `allConnections(m.peerId)` `TEXT`, pokud nikdo nepřijal → `ensureConnected(m.peerId)`; pokud odesláno → `STATE_SENT`; vždy `scheduleReceiptRetry(id)`; refresh.

#### 5.6.4 Plánovač opakování potvrzení (`receiptRetries`)

- `scheduleReceiptRetry(messageId)` – `Engine.java:2090-2094`: pokud `!running || messageId == null` return; `due = System.currentTimeMillis() + 5_000`; `receiptRetries.putIfAbsent(messageId, new long[]{due, 0})`. Existující záznam se **nepřepíše** (nezresetuje se čas ani počet pokusů).
- `clearReceiptRetry(id)` – `Engine.java:2096-2098`: `receiptRetries.remove(id)`.
- Při `Engine.start()` – `Engine.java:150-154`: `app.db.getUnconfirmedOutgoing(300)` = `incoming=0 AND state=2 AND timestamp >= now - 7 dní`, řazeno `timestamp ASC, id ASC`, limit clamp 1..500 (`Db.java:720-734`), pro každé `scheduleReceiptRetry(m.id)`. (Query nezahrnuje `is_group`, takže zahrne přímé i skupinové zprávy ve stavu SENT.)
- `receiptRetryLoop()` – `Engine.java:2100-2114`: daemon vlákno; `while(running) { sleep(1500); retryPendingReceipts(); }` (výjimky jen log).
- `retryPendingReceipts()` – `Engine.java:2116-2183`:
  - pro každý entry `(id, st=long[]{due, attempts})`: pokud `now < st[0]` continue.
  - `m = app.db.getMessage(id)`; pokud `m == null || m.incoming` → `receiptRetries.remove(id, st)` a continue.
  - **Skupinová (`m.group`)**:
    - `done = (m.state == STATE_DELIVERED(3))`;
    - pokud `!done`: `payload = Codec.encodePostPayload(m)`; pro každého člena `MEMBER_JOINED` kromě self, který ještě nemá `hasPostReceipt(id, mem.peerId)`: `sendEverywhere(mem.peerId, GROUP_POST, payload)`; `sent=true` pokud alespoň jedno odesláno.
  - **Přímá**:
    - `done = (m.state == STATE_DELIVERED(3) || m.state == STATE_DELIVERED_BT(5))`;
    - pokud `!done`: **`ensureConnected(m.peerId)`** (doplní i BLE, když LAN vypadá živě) a `sent = sendEverywhere(m.peerId, TEXT, textPayload(m))`.
  - Pokud `done`: `receiptRetries.remove(id, st)` a continue.
  - Pokud `sent`: znovu načte `cur = app.db.getMessage(id)`; pokud `cur.state == STATE_QUEUED(1) || STATE_FAILED(4)` → `updateMessageState(id, STATE_SENT(2))`, `Bus.post(REFRESH)`. (Nikdy nesnižuje stav z DELIVERED apod.)
  - `attempt = (int) st[1] + 1`;
  - pokud `attempt >= 16`: log „zpráva stále bez potvrzení, přestávám opakovat“ a `receiptRetries.remove(id, st)` (zastavení); continue.
  - `delay = Math.min(60_000L, 5_000L * (1L << Math.min(attempt - 1, 3)))`; efektivní hodnoty: attempt=1 → 5 s, 2 → 10 s, 3 → 20 s, 4 → 40 s, attempt≥5 → `min(60000, 5000*8) = 40 000` ms (cap 60 s se nikdy neuplatní, protože shift je omezen na 3); `st[0] = now + delay`; `st[1] = attempt`.
  - Poznámka k počtu: počáteční naplánování je za 5 s; každé due vyvolá pokus a zvýší čítač; při dosažení 16 se záznam odstraní (tedy po 16 due pokusech / odesláních navíc).

#### 5.6.5 Kdy se opakovaně posílají nedoručené zprávy

- **Po připojení primárního spojení** (`acceptedConnected`): přímé zprávy ve stavu QUEUED/SENT (limit 100) a queued group posts (limit 200) se pošlou znovu přes všechny cesty; přímé po úspěšném `send` dostanou SENT + schedule, group queued také.
- **Po připojení další (neprimární) cesty** (`resendUndelivered`): přímé zprávy QUEUED/SENT limit 100; queued group posts `state IN (1,4)` limit 50; awaiting group posts `state=2` limit 50 bez potvrzení od daného peeru; všechny přes `sendEverywhere` (do všech dostupných cest).
- **Periodicky** `receiptRetries` (5.6.4): přímé zprávy bez DELIVERED/DELIVERED_BT → `ensureConnected` + `sendEverywhere(TEXT)`; skupinové bez DELIVERED → `GROUP_POST` jen členům bez jejich post receiptu.
- **Ručně** `retryMessage(id)`.
- `handleText`: duplicita zprávy (stejné ID) je přijata a `insertMessage` vrátí false, ale potvrzení se pošle znovu; doručení tedy řeší ID.

### 5.7 Zpracování sync požadavků (`handleSyncRequest`, `handleNoteSyncRequest`)

- `handleSyncRequest(c, payload)` – `Engine.java:3186-3224`:
  - `Codec.decodeSyncRequest(payload)` (viz 5.4); pro každý záznam `d`:
  - `peer = app.db.getMember(d.groupId, c.peerId)`; pokud `peer != null && peer.status == MEMBER_LEFT(2)` → `noticeLeftMember(d.groupId, c.peerId)` a continue;
  - pokud `peer == null || peer.status != MEMBER_JOINED(1)` → continue;
  - rate limit `syncTimes` klíč `c.peerId + ":" + d.groupId`: pokud `now - last < 15_000` ms → continue; jinak `syncTimes.put(key, now)`.
  - výběr příspěvků: pokud `d.knownIds.isEmpty()` → `app.db.getAllGroupPosts(d.groupId, 2000)` (`timestamp ASC, id ASC`, limit clamp 1..5000 – `Db.java:1155-1166`); jinak `app.db.getGroupPostsMissingNewest(d.groupId, d.knownIds, 100, d.knownIds.size() >= MAX_SYNC_IDS(100))` (kandidáti `timestamp DESC, id DESC LIMIT 600`, vyřadí známé, pokud `windowFull` a existuje nejstarší známý s `floor`, vynechá příspěvky s `m.timestamp < floor`, max 100 – `Db.java:1127-1152`).
  - `fresh = d.knownIds.isEmpty() && !posts.isEmpty()`;
  - pokud `fresh`, pošle `Protocol.GROUP_HISTORY_BEGIN(45)` s `Codec.encodeHistoryMarker(d.groupId, posts.size())` (`u8 1`, `str(groupId,64)`, `i32 count`, `Codec.java:503-509`);
  - pro každý `post`: pokud `post.signature == null` skip; `if (!c.send(Protocol.GROUP_POST(41), Codec.encodePostPayload(m))) break; sent++`;
  - pokud `fresh && !c.isClosed()`, pošle `Protocol.GROUP_HISTORY_END(46)` s `Codec.encodeHistoryMarker(d.groupId, sent)`.
- `handleNoteSyncRequest(c, payload)` – `Engine.java:3319-3340`:
  - `Codec.decodeNoteSyncRequest(payload)` (viz 5.4); pro každý sešit `s`:
  - `peer`/`me` členství; pokud peer `MEMBER_LEFT` → `noticeLeftMember` + continue; pokud `peer == null || me == null || peer.status != JOINED || me.status != JOINED` → continue;
  - `known` mapa `id → updated` z `s.ids[i]`/`s.updated[i]`;
  - pro každou lokální poznámku `getAllNotes(s.notebookId, 1000)` (řazeno `updated ASC`): pokud `known` obsahuje id a `n.updated <= knownUpdated`, continue; jinak `signed = notePayload(n)` (uložený původní podepsaný payload z `note_payloads`, jinak pokud jsem autor, znovu `Codec.encodeNote`, jinak null → skip); pokud non-null, pošle `Protocol.NOTE_DATA(54)` po `c`.

### 5.8 Další související rámce pro handshake kontaktu

Pro úplnost stejné části Engine (payload jsou bez typového bajtu, `dropType`):

- `CONTACT_REQUEST(20)` – `sendContactRequest`, `Engine.java:1697-1707`; handler `Engine.java:1709-1748`:
  - payload: `u8 ver=1`; `bytes token` (i32 délka + data; `ct.token` může být null → délka 0; handler čte `in.bytes(16)`, tedy max 16, akceptuje i délku 0..16); `str name, max64`; `i32 port` (Engine posílá 47821); `u8 n = min(addrs.size(),12)`; `n × str(addr,200)`. Handler navíc přijímá `n` a čte max `min(n,16)` adres; jako první adresu přidá `formatHostPort(c.remoteHost, port)`, pokud `remoteHost != null && port > 0`; `requireEnd`. Adresy: `NetInfo.localAddresses(ctx)`.
- `CONTACT_ACCEPT(21)` – `sendContactAccept`, `Engine.java:1750-1760`; handler `Engine.java:1762-1792`:
  - payload: `u8 ver=1`; `str name, max64`; `i32 port` (47821); `u8 n = min(addrs.size(),12)`; `n × str(addr,200)`; handler opět přečte max 16 adres a první přidá pozorovaný `remoteHost:port`, `requireEnd`. Po přijetí ověří existenci kontaktu a shodu `ct.pub` s `c.peerPub`; `acceptContact`; `acceptedConnected(c)`.
- `PROFILE(23)` – `renameSelf`, `Engine.java:1813-1825`; handler `Engine.java:1802-1811`: payload `u8 ver=1`, `str name, max64`, `requireEnd`; prázdné jméno ignorováno.
- `PING/PONG(10/11)` – `Connection.ping` / `Engine.onFrame`: `PING` payload `i64 now`; `PONG` vrátí stejný payload.

---

## 6. Testovací vektory (`tests/*.java`)

V repozitáři jsou jen `tests/CoreTest.java` a `tests/CodecTest.java`. **Pro `Discovery`, `NetInfo`, `BleTransport` a časování/opakování v `Engine` žádné testy v `tests/*.java` nejsou.** Níže jsou uvedeny relevantní hodnoty a tvrzení z existujících testů.

### 6.1 `tests/CoreTest.java` – `Wire.str`/`lstr` a binární buffer

Odkaz: `tests/CoreTest.java:13-29`, `tests/CoreTest.java:92-99`.

- `cz` se staví opakováním řetězce `"žluťoučký kůň 😀 "` dokud `cz.length() < Protocol.MAX_TEXT` (`MAX_TEXT = 8000`), `longText = cz.substring(0, Protocol.MAX_TEXT - 1)` (délka 7999 UTF-16 jednotek).
- `longName` (řetězec z testu, řádky 17-18):
  `"Příliš žluťoučký kůň úpěl ďábelské ódy – název souboru s diakritikou a ještě delším popisem, který má víc než dvě stě bajtů v kódování UTF-8, šťastně."`
- Kódování:
  ```java
  byte[] enc = new Wire.BufOut(0)
      .lstr(longText, Protocol.MAX_TEXT)
      .str(longName, Protocol.MAX_FILE_NAME)
      .str("😀😀😀", 5)
      .finish();
  ```
  (`Protocol.MAX_FILE_NAME = 200`).
- Dekódování přes `Wire.BufIn` z `Arrays.copyOfRange(enc, 1, enc.length)` (zahodí typový bajt):
  - `gotText = win.lstr(Protocol.MAX_TEXT)` → musí se rovnat `longText` (`"UTF-8 long text within char limit"`); `lstr` zapíše i32 BE délku UTF-8 a max 8000 znaků.
  - `gotName = win.str(Protocol.MAX_FILE_NAME)` → `longName.startsWith(gotName)` a `gotName.getBytes("UTF-8").length <= 200` (`"UTF-8 str cut by bytes on char boundary"`); tedy `str(200)` ořízne na max 200 bajtů i 200 UTF-16 znaků, bez rozříznutí znaku.
  - `gotEmoji = win.str(5)` → musí být přesně `"😀"` (`"UTF-8 str keeps surrogate pairs whole"`): 3× emoji = 12 bajtů / 6 UTF-16 jednotek; `maxChars=5` by dovolilo 2 emoji (=4 UTF-16 jednotky, 8 bajtů), ale `maxBytes=5` dovolí jen první emoji (4 bajty); druhý by překročil 5 B → výsledek `"😀"`.
  - `win.requireEnd()` musí projít.
- Další test bufferu (`tests/CoreTest.java:92-99`):
  ```java
  Wire.BufOut out = new Wire.BufOut(Protocol.TEXT).u16(7).bytes(Crypto.random(16)).i64(123)
      .str("žluťoučký kůň", 100).lstr("dlouhý text", 100);
  byte[] raw = out.finish();
  Wire.Frame f = Wire.parse(raw);
  Wire.BufIn in = new Wire.BufIn(f.payload);
  ```
  Tvrzení: `f.type == Protocol.TEXT (30)`, `in.u16() == 7`, `in.bytes(16).length == 16`, `in.i64() == 123`, `in.str(100).equals("žluťoučký kůň")`, `in.lstr(100).equals("dlouhý text")`, `in.remaining() == 0`. 16 náhodných bajtů `bytes` není pevný vektor, ale kódování je `i32 BE 16 + 16 B`.

### 6.2 `tests/CoreTest.java` – `Invite`

Odkaz: `tests/CoreTest.java:69-90`. Klíče `a`, `b` jsou generovány za běhu (`Crypto.generateKeyPair()`), `token = Crypto.random(16)`; `created` je `System.currentTimeMillis()` při vytvoření; délky vytvořených QR řetězců se jen vypisují (`System.out.println("invite length = " + code.length());` a `response length = ...`), v testu nejsou pevné konstanty. Test proto není statický hex vektor, ale ověřuje následující hodnoty a pravidla:

- Vstupy prvního pozvánkového QR:
  - `pub = bp` (65 B veřejný klíč B), `Crypto.peerId(bp)` je `peerId`;
  - `name = "Telefon B"`;
  - `port = 47821`;
  - `addresses = Arrays.asList("192.168.1.5", "100.101.102.103", "fd7a::1")` (3 adresy v tomto pořadí);
  - `token = Crypto.random(16)` (16 B);
  - `replyToken = null`.
- `code = Invite.create(bp, "Telefon B", 47821, addrs, token).encode()`.
- `parsed = Invite.parse(code)`; ověřuje:
  - `parsed.pub.length == 65 && Arrays.equals(parsed.pub, bp)`;
  - `parsed.peerId.equals(Crypto.peerId(bp))`;
  - `parsed.port == 47821 && parsed.addresses.size() == 3`;
  - `Arrays.equals(parsed.token, token)`;
  - `parsed.name.equals("Telefon B")`;
  - `!parsed.isResponse()` (žádný trailer `42 54` + 16 B).
- Vstupy odpovědi (druhá polovina výměny):
  - `pub = ap` (65 B veřejný klíč A), `name = "Telefon A"`, `port = 47821`, stejné 3 adresy, `token = null`, `replyToken = token` (původní 16B token);
  - `response = Invite.create(ap, "Telefon A", 47821, addrs, null, token)`.
- `responseCode = response.encode()`; `parsedResponse = Invite.parse(responseCode)`; ověřuje:
  - `parsedResponse.isResponse() == true` (trailer je přítomen: `REPLY_MAGIC 'B','T'` = `42 54` + 16 B `replyToken`);
  - `Arrays.equals(parsedResponse.replyToken, token)`;
  - `Arrays.equals(parsedResponse.pub, ap)`;
  - `parsedResponse.name.equals("Telefon A")`;
  - komentář testu: starší klient čte jen prvních pět polí a zbytek (token/addresses/trailer) ignoruje.

### 6.3 `tests/CodecTest.java` – sync a history marker (Engine sync)

Odkaz: `tests/CodecTest.java:79-87`, dále `tests/CodecTest.java:89-117` (poznámkové sešity).

- Kontextové hodnoty: `g.id = "0123456789abcdef0123456789abcdef"`, `m.id = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"`.
- `Codec.encodeSyncRequest(Arrays.asList(g.id), Arrays.asList(Arrays.asList(m.id)))` a `Codec.decodeSyncRequest(sync)`:
  - ověřuje `sd.size() == 1` a `sd.get(0).knownIds.get(0).equals(m.id)`; tedy `SYNC_REQUEST` s 1 skupinou a 1 známým 16B ID (hex `aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa`) se dekóduje zpět na stejné ID.
- `Codec.encodeHistoryMarker(g.id, 42)` a `Codec.decodeHistoryMarker(hm)`:
  - ověřuje `hd.groupId.equals(g.id)` a `hd.count == 42`; payload `u8=1`, `str(groupId,64)`, `i32=42`.
- Poznámkové sešity (`tests/CodecTest.java:89-117`):
  - `nb.id = "fedcba9876543210fedcba9876543210"`, `note.id = "11111111111111111111111111111111"`, `note.updated = now + 5` (kde `now = System.currentTimeMillis()` v testu).
  - `Codec.encodeNoteSyncRequest(Arrays.asList(new Codec.NoteSync(nb.id, Arrays.asList(note.id), Arrays.asList(note.updated))))`; `Codec.decodeNoteSyncRequest(nsync)` ověřuje `ns.size() == 1`, `ns.get(0).ids.get(0).equals(note.id)` a `ns.get(0).updated.get(0) == note.updated`; to ověřuje formát `NOTE_SYNC_REQUEST` (`u8=1`, `u16 count=1`, `str(nb.id,64)`, `u16 noteCount=1`, `str(note.id,64)`, `i64 updated`).
  - `encodeInvite`/`decodeInvite` a `encodeMembers`/`decodeMembers` pro sešit `kind=1` se týkají jiné části protokolu (pozvánky do skupin/členství), ne QR pozvánky `notesotutom://i/`.

---

## 7. Poznámky pro Windows (WinRT BLE)

Co plyne přímo z Java kódu, je označeno odkazem; co je obecná znalost platformy Windows/WinRT (nelze ověřit z repozitáře), je označeno „(WinRT, ověřit)“.

### 7.1 Role, initiator a identita linku
- **Roli určuje, kdo je GATT klient.** `Link.initiator() == central` (`BleTransport.java:925`), a `initiator` vstupuje do odvození klíčů (`Connection.java:130-132`: `initN = initiator ? hello.nonce : peer.nonce`) i do řešení duplicit (`Engine.java:462-463`). Windows tedy musí předat `initiator=true` při spojení, které sám otevřel jako GATT klient, a `false` při spojení, kde je GATT server (periferie). Chybné určení = `decrypt failed`.
- Doporučená primární role Windows = **centrální** (WinRT `BluetoothLEAdvertisementWatcher` + `BluetoothLEDevice` + `GattDeviceService`). Periferní role (`GattServiceProvider`) vyžaduje adaptér s podporou (`BluetoothAdapter.IsPeripheralRoleSupported`, WinRT, ověřit) a řada USB adaptérů ji nemá.
- **Reklama z Windows nejde zřejmě věrně napodobit**: Android reklama obsahuje service UUID i manufacturer data `0xFFFF` s 4B tagem v jednom connectable paketu. `GattServiceProvider.StartAdvertising` inzeruje službu connectable, ale manufacturer data do ní vložit nelze, a `BluetoothLEAdvertisementPublisher` (ten manufacturer data umí) je nonconnectable (WinRT, ověřit). Důsledek pro Android stranu (z kódu): reklama bez tagu → `tag = 0` → zařízení je „neznámé“ → Android se připojí (nejvýš jednou za 10 min na MAC, `Engine.java:309`, `338-349`) a identitu zjistí z HELLO; kontakt s uloženým `btAddress` se zkouší každých 25 s (`onBleTick`, `Engine.java:316-323`). Android spojení k Windows tedy funguje jen pokud je Windows viditelné s vyhledávaným service UUID a MAC (`btAddress`) je stabilní.
- **Adresa zařízení**: Android klíčuje a ukládá MAC jako velká písmena `AA:BB:CC:DD:EE:FF` (`safeAddress`, `BleTransport.java:1278-1285`) a při každé reklamě známého kontaktu přepisuje uložený `btAddress` (randomizace, `Engine.java:295-300`). WinRT pracuje s `ulong BluetoothAddress` (zformátovat na stejný tvar) a u náhodných adres je třeba napojení z čerstvé reklamy (`BluetoothLEDevice.FromBluetoothAddressAsync`, na novějších Windows s `BluetoothAddressType`, WinRT, ověřit). Windows host nemusí mít stabilní adresu, kterou by Android uložil.

### 7.2 MTU a velikost bloku
- Android centrála si žádá MTU 517 (`requestMtu(517)`), ale **to je Android API**; WinRT MTU nevyjednává explicitně: systém ho vyjedná sám a zjistí se přes `GattSession.MaxPduSize` (klient) nebo `GattSubscribedClient.MaxNotificationSize` (server) (WinRT, ověřit). Velikost bloku musí vždy být `min(512, MTU - 3)` (Android: `maxPayload()`, `BleTransport.java:931-933`) – nikdy víc než 512 B (Android 13+ delší hodnotu odmítne a `sendChunk` blok nad 512 B odmítá s `IOException`, `BleTransport.java:979-983`, což shodí link).
- **Nezarovnávat bloky na hranice rámců.** Přenos je spojitý bajtový tok (`InQueue`, `BleTransport.java:1135-1187`): Android posílá 4B délku rámce sloučenou s začátkem dat, rámec se rozdělí na bloky podle aktuálního MTU, příjemce jen skládá. Windows přijímač musí stejně: ukládat bajty do bufferu a parsovat `i32` délku + rámec (HELLO ≤ 1024 B, ostatní ≤ 1 300 000 B).
- Pokud Android jako periferie **nedostane** od Windows klienta událost změny MTU, zůstane na MTU 23 (`peripheralMtu` = 23, `BleTransport.java:340`) a bude posílat po 20 B (velmi pomalé přílohy). V logu Androidu hledat „BLE server: MTU=“. Windows by měl MTU výměnu vyvolat otevřením GATT session (`GattSession.FromDeviceIdAsync`) před prvním přístupem ke službě (WinRT, ověřit).
- **Zápisy z Windows klienta držet ≤ MTU − 3.** Android periferie neřeší prepared/long write (`preparedWrite` a `offset` v `onCharacteristicWriteRequest` se ignorují, `BleTransport.java:393-411`); WinRT `WriteValueAsync` s delší hodnotou by mohl použít dlouhý zápis (WinRT, ověřit). Proto zapisovat po blocích dle `MaxPduSize − 3`, sériově (jeden zápis rozpracovaný; Android to dělá pod `writeLock` a čeká na potvrzení až 6 s).

### 7.3 CCCD a začátek relace
- **Pořadí na klientovi:** (1) připojit, (2) najít službu `SERVICE_UUID` a charakteristiky RX/TX, (3) zaregistrovat handler `ValueChanged` na TX, (4) zapsat CCCD `0x0001` (`GattClientCharacteristicConfigurationDescriptorValue.Notify`), (5) teprve po úspěšném zápisu poslat HELLO. Notifikace od Androidu mohou dorazit hned po potvrzení CCCD (`BleTransport.java:384-391`, Android periferie vytvoří link a pošle HELLO okamžitě, bez čekání na HELLO klienta).
- **CCCD zapsat právě jednou za spojení.** Každý zápis CCCD s bitem 0 Android periferie bere jako **novou relaci**: starý link zruší (`retire`) a vytvoří nový (`BleTransport.java:370-384`); vypnutí (`0x0000`) starý link také ukončí. Windows proto nesmí CCCD přepínat ani opakovat (např. po vypnutí/zapnutí notifikací), jinak se šifrovací relace přeruší (`decrypt failed` / `expected hello`).
- RX charakteristiku Android vystavuje s `WRITE | WRITE_NO_RESPONSE` a `PERMISSION_WRITE` (bez šifrování/párování na úrovni linku); TX má `NOTIFY` a CCCD `READ|WRITE`. Párování/bonding na Windows nepoužívat; při spojení bez předchozího CCCD a se zápisem do RX Android pošle `SESSION_RESET` (3.8).
- **Windows jako periferie:** ekvivalentem CCCD zápisu je přidání klienta do `GattLocalCharacteristic.SubscribedClients` (událost `SubscribedClientsChanged`); to je okamžik, kdy se má vytvořit link a odeslat HELLO. Android centrála zapisuje CCCD vždy po připojení; WinRT ale pravděpodobně nehlásí opakovaný zápis CCCD od již přihlášeného klienta (WinRT, ověřit), takže „stará relace po restartu aplikace přes živé fyzické spojení“ se na Windows nepozná z CCCD a řeší se až `HANDSHAKE_TIMEOUT` (25 s) nebo zavřením spojení.
- Registrovat `WriteRequested` na RX a obsloužit oba typy zápisu: u Write Request odpovědět (`request.Respond()`), u Write Without Response `Respond` nevolat (WinRT, ověřit). Notifikace posílat sériově (`NotifyValueAsync`, jedna rozpracovaná; Android čeká na `onNotificationSent`/`onCharacteristicWrite` max 6 s a opakuje při „busy“ do 3 s).

### 7.4 Udržení spojení a časovače
- WinRT může spojení uzavřít, pokud na `BluetoothLEDevice`/`GattSession` nezůstane silná reference nebo nenastavíte `GattSession.MaintainConnection = true` (WinRT, ověřit). Objekty držet po celou dobu linku.
- Provoz musí běžet i bez uživatelských dat: Android zavře link bez příchozích bajtů 300 s (`LINK_IDLE_TIMEOUT_MS`) a `Engine.keepaliveLoop` zavírá spojení po tichu 100 s (neúsporný režim) / 240 s (úsporný) a posílá `PING` každých 30/60 s (`Engine.java:382-433`). Windows musí odpovídat `PONG` (stejný payload) a sám posílat `PING`.
- Časové konstanty protistrany, které Windows musí respektovat: HELLO do 25 s po vzniku linku, připojení (GATT + služby + CCCD) do 15 s, opakovaný pokus o spojení na stejný MAC nejdříve za 12 s, `SESSION_RESET` jako příchozí 4 bajty `7F FF FF FF` na začátku toku znamenají „relace neexistuje, zavři a připoj se znovu“ (parser `i32` délky to vyhodnotí jako chybu sám).
- Skenování: Android skenuje 12 s zapnuto / 8 s vypnuto (úspora baterie). Windows může `BluetoothLEAdvertisementWatcher` pustit nepřetržitě, filtr `Advertisement.ServiceUuids` = `SERVICE_UUID`, a hlášení stejné MAC omezit (Android: max 1× za 2 s).
- Duplicity: pokud se obě strany připojí současně (Android jako klient i Windows jako klient), rozhodne se v `onHandshake` podle `peerId` a `initiator` (`Engine.java:459-480`); Windows musí vytvořit jen jednu BLE `Connection` na peer v mapě stejně jako Android a při duplicitě zavřít tu, která `keepNew` nevyhovuje (`id.compareTo(pid) < 0` → ponechat odchozí).

### 7.5 UDP/TCP na Windows (doplněk ke kapitole 1)
- `255.255.255.255` na Windows s více síťovými rozhraními (Wi-Fi, Ethernet, Tailscale, Hyper-V/WSL) odejde jen jedním rozhraním; pro pokrytí odesílat paket i přes každé IPv4 rozhraní zvlášť (directed broadcast nebo svázaný odesílací soket) a multicast `239.255.42.99` nastavit `IP_MULTICAST_IF` / `JoinMulticastGroup` na každém rozhraní (Android to nedělá, je to doplněk).
- Windows Defender Firewall musí povolit příchozí UDP 47822 a TCP 47821.
- Filtr rozhraní `rmnet*`, `ccmni*`, `pdp*` (`NetInfo.java:34`) je Android specifický; na Windows vynechat adresy loopback, link-local IPv6, multicast, APIPA `169.254.x.x` (v Android kódu se APIPA nefiltruje, takže není součástí protokolu, ale nemá smysl ji inzerovat) a neaktivní rozhraní.

<!-- END -->

