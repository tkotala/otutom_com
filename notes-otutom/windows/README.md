# NotesOtuTom pro Windows

Desktopová verze NotesOtuTom (C# / .NET 8, WPF, BLE přes WinRT), bajtově kompatibilní s Android aplikací.

- `spec/` – specifikace protokolu odvozená z Java kódu (zdroj pravdy je Java v `app/`)
- `src/NotesOtuTom.Core` – krypto, rámce, codec, pozvánky (bez UI)
- `src/NotesOtuTom.App` – aplikace WPF (síť, SQLite, BLE, obrazovky)
- `tests/` – testy jádra, vektory převzaté z `tests/*.java`
- `installer/NotesOtuTom.iss` – Inno Setup 6 instalátor

## Sestavení

Automaticky v GitHub Actions `.github/workflows/notes-otutom-windows.yml` (windows-latest): testy jádra,
`dotnet publish` do `windows/out`, instalátor a při pushi předběžné vydání
`win-v<verze>` s přiloženým `NotesOtuTom-Setup-<verze>.exe`. Verze se bere z
`<Version>` v `windows/src/NotesOtuTom.App/NotesOtuTom.App.csproj`.

Místně (Windows, .NET 8 SDK + Inno Setup 6):

```powershell
dotnet test windows/tests/NotesOtuTom.Core.Tests -c Release
dotnet publish windows/src/NotesOtuTom.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o windows/out
ISCC.exe /DAppVersion=0.9.0 windows\installer\NotesOtuTom.iss
```

Výsledkem je `windows/out/NotesOtuTom-Setup-<verze>.exe`.

## Instalace

Spusťte `NotesOtuTom-Setup-<verze>.exe`. Instalace je jen pro aktuálního uživatele
bez admin práv do `%LOCALAPPDATA%\Programs\NotesOtuTom`, vytvoří zástupce v nabídce
Start (volitelně na ploše). Volitelně lze zapnout spouštění po přihlášení
(HKCU Run) a přidání firewallových pravidel pro TCP 47821 a UDP 47822 v privátní
síti – ta vyžadují potvrzení UAC (instalátor sám běží bez admin práv).

Odinstalace data v `%LOCALAPPDATA%\NotesOtuTom` (identita, kontakty, zprávy)
nesmaže, pouze se zeptá, zda je má smazat.
