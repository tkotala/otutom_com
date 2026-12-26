# Logy (od 0.9.42)

Společná pravidla všech aplikací OtuTom; jádro `core/LogBook.java` a `Core/Engine/LogBook.cs`, stejné chování.

- Nastavení → Logy: ukládat ano/ne, kam (výchozí `Quick Share/Logy`), kolik dnů provozu nechat (7), poslat log, smazat logy tohoto zařízení.
- Soubor `<Kam>/<Aplikace>/<Zařízení> RRRR-MM-DD.log.txt` začíná hlavičkou, dál se jen připisuje; nejvýš 2 MB za den.
- Průběžně se píše jen uvnitř aplikace. Do složky nejvýš jednou za 30 minut a jen když něco přibylo; hned jen při chybě, po pádu (při dalším startu) a při poslání logu.
- Hláška lišící se jen čísly nebo adresou se za 30 minut zapíše třikrát, pak souhrnně „opakováno ještě N×“.
- Mažou se jen vlastní soubory přesně tohoto tvaru, a to po zápisu nového dne. Vypnutí logů nic nesmaže.
