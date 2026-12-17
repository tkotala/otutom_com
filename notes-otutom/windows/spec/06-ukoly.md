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
`RRRR-MM-DD[ HH:MM[-HH:MM]][ opakovač][ -posun]`, opakovač `+`, `++` nebo `.+` s číslem a `h d w m y`. Posun je u upozornění předstih, u termínu zpoždění.
- Splnění opakovaného úkolu posune časy a stav nechá. Bez opakovače zapíše DONE a uzavření.
- Agenda: 7 dní ze všech projektů, jen nesplněné. Prošlé upozornění je v „Po termínu“, prošlý termín u dneška.
- Upozorňuje jen `up`: v daný čas, celodenní v 9:00. Ručně zadaný minulý čas neupozorní, zmeškaný při vypnutém zařízení ano.
  Android drží v systému jen nejbližší budík, Windows kontroluje každých 15 s.
- Sbalení a otevřený projekt jsou jen místní.
- Nahoře jsou dvě pilulky: Agenda a projekt (otevřený, v Agendě naposledy otevřený). Od dvou projektů má pilulka projektu šipku, která otevře okno se seznamem; nový projekt se pak zakládá tam (od 0.9.16).

## Soubor doplňku zvenku
- Android přijme `.notesplugin` přes Sdílet a Otevřít v jiné aplikaci, Windows poklepáním, argumentem nebo přetažením do okna. Vždy stejné ověření a dotaz.
