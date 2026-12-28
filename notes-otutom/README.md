# NotesOtuTom

NotesOtuTom je malý lokální Android messenger. Nepoužívá Tor,
internetové servery ani cloud. Zařízení se hledají a spojují přímo přes místní
LAN, Tailscale nebo Bluetooth (BLE GATT).

- Autor: OtuTom, <https://otutom.com>; web aplikace <https://notes.otutom.com>
- Licence: [Apache License 2.0](LICENSE). Aplikaci smíte používat, měnit i šířit, také komerčně; při šíření musí zůstat
  soubor [NOTICE](NOTICE) s autorem a webem. Verze do 0.9.47 vyšly pod GNU GPL v3.
- Cizí knihovny a jejich licence: [third-party.txt](app/assets/licence/third-party.txt)
- Package: `com.otutom.notes`
- Minimální Android: 8.0 (API 26)
- Cílový Android: 14 (API 34)

## Funkce

- **Dlouhá historie** – chat otevře posledních 150 zpráv a starší přinačítá
  po 150 při rolování nahoru (v paměti je nejvýš 1 200 zpráv); skok na
  citovanou nebo nalezenou zprávu načte okno kolem ní; při čtení starší
  historie se vpravo dole objeví tlačítko ↓ na nejnovější zprávy. Hledání běží na
  pozadí, obnovování obrazovek počítá změny jen po zápisu do databáze.
- **Mazání zpráv** – v menu zprávy „Označit více zpráv“ (nebo v menu chatu/skupiny):
  klepáním se označí víc zpráv a smažou se najednou – jen na tomto zařízení,
  nebo u všech v konverzaci. „Vyčistit chat“ smaže celou konverzaci jen na
  tomto zařízení (smazané zprávy se synchronizací nevrátí).
- **Menu gestem** – boční menu se vysune tažením prstem zprava od levého
  okraje (levá třetina obrazovky) a zavře tažením doleva nebo klepnutím
  vedle; tlačítko ☰ zůstává.
- **Zařízení** – dřívější „Kontakty“. Tlačítko **+** dole: vzdálená výměna
  kódu/QR (oboustranně) nebo zařízení v okolí s potvrzením přes Bluetooth.
  Okolí se hledá přes LAN i BLE; nové zařízení se po Bluetooth handshaku
  objeví i tehdy, když ho LAN nevidí. Ruční adresa zůstává dostupná v režimu
  okolí. Žádost musí protistrana přijmout.
- **Zprávy** – v přímém chatu i ve skupinách mají bubliny klasický vzhled
  se zaoblenými rohy, ale vyplní celou šířku; vlastní jsou modré, cizí bílé
  a text je zarovnaný doleva. Odeslané pozvánky jsou vidět v liště skupiny
  i v seznamu skupin. U odeslaných zpráv je jedna fajvka = úspěšně odesláno,
  dvě fajvky = potvrzené doručení (ve skupině „Doručeno všem“ až po potvrzení
  od každého člena).
- **Mazání a odebrání ze skupiny** – smazání zprávy se provede na všech
  zařízeních; člena skupiny lze ze seznamu členů klepnutím odebrat a změna
  se rozšíří všem (i když bylo zařízení zrovna offline).
- **Odpovědi** – podržením zprávy lze odpovědět; nad polem pro text se objeví
  proužek s odkazem na původní zprávu, který na ni odscrolluje.
- **Fronta zpráv** – samostatná obrazovka **Fronta** v hlavním menu. Ukáže
  zprávy čekající na spojení nebo selhané; lze je znovu odeslat či smazat.
- **Poznámky a sešity** – samostatná obrazovka **Poznámky** s hledáním,
  štítky, filtrem sešitu, řazením a přepínáním seznamu/mřížky. Sešit je
  skupina, takže pozvánky, členství i synchronizace fungují jako u skupin;
  poznámky se mezi členy šifrovaně slučují podle času poslední změny.
  Editor umí nadpisy H1–H4, tučné, kurzívu, přeškrtnutí, odrážky, číslované
  seznamy, úkoly se zaškrtávacím políčkem (co řádek, to úkol; v textu
  `[ ] ` / `[x] `, splněný se přeškrtne a zůstane na místě), odkazy, vložené
  obrázky a přílohy a vzhled písma/mezer v Nastavení. Enter v seznamu založí
  další položku, Enter na prázdné ho ukončí; při odchodu s neuloženou změnou
  se editor zeptá na uložení.
- **Aktualizace** – v Nastavení lze otevřít systémový instalátor pro
  přeinstalaci na tomto zařízení, odeslat vlastní APK jako běžnou přílohu
  kontaktům se starší nebo neznámou verzí (na příjemci se objeví v osobním
  chatu s odesílatelem), vybrat konkrétní zařízení nebo APK sdílet mimo
  NotesOtuTom.
- **Plná historie** – novému členovi se po přijetí pozvánky automaticky nahraje
  zpětně celá historie skupiny (backfill).
- **Přílohy s nastavitelným limitem** – výchozí strop je 1 MB, v Nastavení
  lze ručně zadat zvlášť limit pro obrázky a zvlášť pro ostatní přílohy
  (např. `1,5 MB`, `800 kB`) a jedním klepnutím vrátit výchozí hodnoty.
  Obrázky nad limit se automaticky převedou na JPEG s co největším
  rozlišením, které se do limitu vejde; ostatní velké soubory jsou odmítnuty.
- **Fulltextové hledání** – v každém chatu (skupina i přímá zpráva), diakritika
  se ignoruje.
- **Štítky zpráv** – v kontextovém menu konkrétní zprávy (podržením) lze
  upravit její štítky. Štítky fungují i v přímém chatu a filtrují hledání.
- **Kontextové menu zprávy** – podržením zprávy se otevře nabídka jen pro tuto
  zprávu: kopírovat, odpovědět, štítky, příloha, informace a smazat. Otevřené
  menu zprávu v chatu zeleně zvýrazní a v titulku ukáže její zkrácený text,
  takže je vždy jasné, které zprávy se týká.
- **Kopírování** – každá bublina má vpravo nahoře tlačítko pro rychlé
  zkopírování zprávy.
- **Vzhled** – v Nastavení lze zvolit světlý, tmavý nebo systémový režim
  a velikost písma 80–200 % pro celou aplikaci. Změna se projeví okamžitě.
- **Živé obnovování** – otevřené obrazovky kontrolují nová data každou sekundu,
  takže se nové zprávy, kontakty i stav doručení objeví bez ručního obnovení.
- **Spojení** – LAN/Tailscale i BLE (GATT) běží souběžně a obě cesty se
  udržují trvale otevřené. Zprávy se zkoušejí doručit oběma cestami najednou;
  když jedna vypadne, druhá pokračuje bez přerušení. Připojení se automaticky
  obnovuje a v menu dole ukazuje semafor zelenou/šedou pro LAN a Bluetooth.
  Po restartu nebo aktualizaci aplikace na druhém zařízení se stará BLE
  relace pozná (nový odběr notifikací = nová relace, zápis bez odběru dostane
  signál k obnově) a spojení se naváže znovu během několika sekund. Bloky
  BLE mají nejvýš 512 B (limit GATT), takže projdou i dlouhé zprávy
  a přílohy; zaneprázdněný Bluetooth zápis se krátce opakuje.
- **Doručování zpráv** – každá zpráva se okamžitě zkouší odeslat přes LAN
  i BLE zároveň. Potvrzení přijde tou cestou, která skutečně projde; když
  zprávu doručí BLE (např. při mrtvém LAN socketu), zpráva se označí
  „Doručeno přes BLE“ a přes LAN už se znovu neposílá. Přílohy se stahují
  cestou, která je právě živá – zdravá LAN má přednost, jinak BLE.
- **Diagnostika** – v Nastavení lze diagnostické logy zapnout nebo vypnout
  a zvolit jejich složku. Verze aplikace je vidět v **O aplikaci**, v patičce
  menu i v každém diagnostickém logu.
- **Běh na pozadí** – volitelná foreground služba a obnova po restartu zařízení.

## Doplňky

Doplněk (`.notesplugin`) přidá do aplikace další sekci; stejný soubor funguje v Androidu i ve Windows. Jeho data se šifrovaně
synchronizují mezi zařízeními, se kterými ho sdílíte, bez serveru. Instalace: Nastavení → Doplňky → Nainstalovat ze souboru.

- **RSS** – čtečka kanálů RSS a Atom, přečtené se sdílí mezi zařízeními.
- **Měsíční plán** – plán, skutečnost a poznámka po dnech, průběžně jestli jste v plusu, nebo v mínusu.
- **Doplněk na míru** – napíše vám ho vaše umělá inteligence podle [návodu](web/navod/cs.md); vyzkoušený příklad je
  ve [web/priklad/meridla](web/priklad/meridla). Doplněk vidí jen svá data a při instalaci se aplikace zeptá, jestli mu důvěřujete.

Ke stažení na <https://notes.otutom.com/doplnky.html>.

## Vysílání

Telefon s Androidem spustí v místní síti vysílání s heslem nebo PINem. Ostatní otevřou adresu nebo QR kód v prohlížeči, zadají
heslo a sdílejí s ním text, odkazy a soubory; nic neinstalují. Obsah se přenáší šifrovaně a po zastavení se z telefonu smaže.
Protokol je popsaný ve [windows/spec/04-vysilani.md](windows/spec/04-vysilani.md).

## Bezpečnost

- Identita je uložena v Android Keystore, soukromý klíč se neopouští zařízení.
- Přímé zprávy: ECDH P-256 + HKDF-SHA256 + AES-256-GCM.
- Skupinové příspěvky jsou podepsané ECDSA P-256; členství řeší podepsané
  pozvánky.
- Aplikace sama nekomunikuje s žádným internetovým serverem. Dopravu tvoří
  TCP v LAN/Tailscale a Bluetooth – BLE GATT. Výjimkou jsou doplňky, které mají
  v balíčku povolené stahování (např. RSS stahuje kanály, které zadáte).

## Stavba APK

Build nevyžaduje Gradle ani AndroidX. Potřebujete Java 17, Android SDK
(compileSdk 35, build-tools 35.0.0) a podpisový keystore.

```bash
export ANDROID_SDK_ROOT=/opt/android-sdk
./build.sh
```

Výstup: `build/NotesOtuTom-<verze>.apk`.

Na GitHubu staví APK workflow `.github/workflows/notes-otutom-android.yml`
(push do `main` nebo ručně). Podepisuje release klíčem ze secrets
`ANDROID_RELEASE_KEYSTORE` (base64 jks), `ANDROID_RELEASE_PASSWORD`
a volitelně `ANDROID_RELEASE_ALIAS` (výchozí `vatra`); bez nich workflow
jen ověří testy, překlad a R8 a APK nevytvoří. Z `main` vznikne vydání
`notes-otutom-v<verze>` s APK.

Místně se podpisový klíč hledá v `~/.config/vatra/vatra.jks`, heslo v
`~/.config/vatra/keypass`. Cesty lze přepsat proměnnými prostředí
`VATRA_KEYSTORE` a `VATRA_PASSFILE`, alias klíče `VATRA_ALIAS`.

## Testy jádra

```bash
rm -rf build/test && mkdir -p build/test
javac -encoding UTF-8 -d build/test \
  $(find app/java/com/otutom/notes/core -name '*.java') \
  app/java/com/otutom/notes/data/Group.java \
  app/java/com/otutom/notes/data/Member.java \
  app/java/com/otutom/notes/data/Message.java \
  app/java/com/otutom/notes/data/SearchResult.java \
  app/java/com/otutom/notes/data/Note.java \
  app/java/com/otutom/notes/net/Codec.java \
  tests/CodecTest.java tests/CoreTest.java
java -cp build/test CodecTest
java -cp build/test CoreTest
```

## Omezení

- Bez Toru: anonymita odpovídá důvěře v LAN/Tailscale/Bluetooth.
- Přílohy mají výchozí limit 1 MB (v Nastavení zvlášť pro obrázky a ostatní
  soubory) především kvůli malé spotřebě a přenosům po Bluetooth.
