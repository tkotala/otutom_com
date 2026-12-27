# 06 – Úkoly (od 0.9.15)

Vzor: balíček `tasks/`, `service/TaskReminders.java`, `ui/TasksPanel.java`. Windows: `Core/Tasks`, `App/Views/Tasks`.
Společné případy: `windows/vectors/tasks.json` (`tests/TasksTest.java`, `TasksTests.cs`). Chování podle Orgzly, kód vlastní.

## Uložení
- Projekt = prostor podle 05-doplnky.md s plugin id `otutom.ukoly`. Synchronizace i sdílení jsou stejné jako u doplňků, nejsou potřeba nové rámce.
  Balíček doplňku k němu neexistuje, proto se neposílá a v Přístupech má vlastní oddíl Úkoly.
- `projekt/p` = `{"nazev"}`. `ukol/<32 hex>` = `n` název, `t` text, `r` rodič, `p` pořadí, `s` stav (prázdný, TODO, NEXT, DONE),
  `pr` priorita A–Z, `ti` štítky `a:b`, `pl` termín, `up` upozornění, `uz` uzavřeno. Prázdné položky se vynechávají, neplatné se čtou jako prázdné.
- Pořadí je text `[0-9a-z]*` řazený bajtově; vložení mezi dva sourozence mění jen vkládaný úkol. Chybějící rodič = kořen, kruh se rozpojí u nejmenšího id.

## Čas
`RRRR-MM-DD[ HH:MM[-HH:MM]][ opakovač][ -posun][ ~opakované upozornění]`, opakovač `+`, `++` nebo `.+` s číslem a `h d w m y`. Posun je u upozornění předstih, u termínu zpoždění.
- Od 0.9.25 aplikace zapisuje jen opakovač `++` (dialog volbu režimu nemá); `+` a `.+` ze starších záznamů dál fungují.
  Dialog nemá čas ukončení ani zpoždění, uložené hodnoty zůstanou. Posun termínu dělá akce Odložit (`Task.postponed`, vektory `odlozeni`).
- `~N[smh]` (od 0.9.25, jen u upozornění, mimo Org): po prvním upozornění znovu každých N s/min/h (nejméně 10 s), dokud úkol není splněn
  (`TaskTime.alarmAfter`, vektory `opakovane`).
- Splnění opakovaného úkolu posune časy a stav nechá. Bez opakovače zapíše DONE a uzavření.
- Agenda: 7 dní ze všech projektů, jen nesplněné. Prošlé upozornění i prošlý termín opakovaného úkolu (od 0.9.25) jsou v „Po termínu“, jiný prošlý termín u dneška.
  Opakovaný úkol je jen jednou (od 0.9.26): zpožděný Po termínu, jinak v nejbližším dni; červeně jen Po termínu a dnes.
- Upozorňuje jen `up`: v daný čas, celodenní v 9:00. Ručně zadaný minulý čas neupozorní, zmeškaný při vypnutém zařízení ano.
  Android drží v systému jen nejbližší budík, Windows kontroluje každých 10 s.
- Noční klid (od 0.9.25, Nastavení): předvolba `quiet_hours` = pravidla `dny HH:MM-HH:MM` oddělená `;`, dny bity po=1 … ne=64,
  konec před začátkem = přes půlnoc, stejné časy = celý den (`QuietHours.release`, vektory `klid`). V klidu se neukáže nic (zprávy, žádosti,
  úkoly; párování ano) a poslední kontrola úkolů se neposune, takže po konci klidu přijde, co mezitím mělo přijít; oznámení zpráv se zadrží.
- Nový úkol (od 0.9.25): formulář bez voleb stavu, pod textem tlačítka Termín a Upozornění.
  Od 0.9.28 má nový úkol výchozí termín Dnes (i v projektu); tlačítko Smazat v dialogu Termín ho zruší.
- Tlačítka po přejetí (od 0.9.25, `ui/TaskSwipe.java`, Windows `Views/Tasks/TaskSwipe.cs`): předvolby `task_swipe_{project|agenda}_{left|right}`
  = jména akcí oddělená mezerou (done due remind postpone edit show new-above new-under new-below move-up move-down move-left move-right delete).
  Android: jediná vybraná akce proběhne hned po přejetí, žádná = přejetí nic nedělá. Ikony jsou od 0.9.44 na straně, kam se přejíždí
  (doprava = vpravo, doleva = vlevo s odsazením podle úrovně); co se nevejde, pokračuje na dalším řádku. Windows: sada „doprava“ na řádku pod myší, obě sady v nabídce
  pravého tlačítka. Odložit nabídne +15 min, +1 h, +3 h, zítra, týden, vlastní čas. Nastavení Úkolů: ⋮ v Agendě, menu projektu, Nastavení → Doplňky → Úkoly.
- Sbalení a otevřený projekt jsou jen místní.
- Nahoře jsou dvě pilulky: Agenda a projekt (otevřený, v Agendě naposledy otevřený). Od dvou projektů má pilulka projektu šipku, která otevře okno se seznamem; nový projekt se pak zakládá tam (od 0.9.16).

## Soubor doplňku zvenku
- Android přijme `.notesplugin` přes Sdílet a Otevřít v jiné aplikaci, Windows poklepáním, argumentem nebo přetažením do okna. Vždy stejné ověření a dotaz.
