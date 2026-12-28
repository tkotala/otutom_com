# OtuTom – open source aplikace

Veřejný repozitář aplikací z [otutom.com](https://otutom.com). Každý projekt má
vlastní složku a vlastní workflow v `.github/workflows/`.

| Projekt | Platformy | Web |
|---|---|---|
| [Notes OtuTom](notes-otutom/) | Android, Windows | https://notes.otutom.com |

## Soukromá a veřejná verze

Vývoj probíhá v soukromém repozitáři projektu. Do tohoto veřejného repozitáře
se při každém vydání zveřejní **úplný zdrojový kód** vydané verze (bez
rozpracovaných větví a interních poznámek). Oficiální APK a instalátory pro
Windows se staví **jen zde** v GitHub Actions z tohoto veřejného kódu, takže
každý soubor ke stažení odpovídá kódu, který je tu vidět.

## Licence

[Apache License 2.0](LICENSE). Aplikace smíte používat, měnit i šířit, také komerčně; při šíření musí zůstat soubor
[NOTICE](NOTICE) s autorem a webem. Verze Notes OtuTom do 0.9.47 vyšly pod GNU GPL v3.
Cizí knihovny a jejich licence: [third-party.txt](notes-otutom/app/assets/licence/third-party.txt).

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

- Committers and reviewers: [tkotala](https://github.com/tkotala)
- Approvers: [tkotala](https://github.com/tkotala)

Podepisují se jen instalátory pro Windows sestavené v GitHub Actions z tohoto
repozitáře; každé podepsání ručně schvaluje správce. APK pro Android je
podepsané vlastním klíčem vývojáře.

### Privacy policy

This program will not transfer any information to other networked systems
unless specifically requested by the user or the person installing or
operating it.

Notes OtuTom komunikuje jen přímo mezi zařízeními, která uživatel sám spáruje
(místní síť, Tailscale, Bluetooth). Nepoužívá žádný server, cloud, analytiku
ani reklamy.
