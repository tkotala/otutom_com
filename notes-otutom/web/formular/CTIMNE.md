# Formulář Kontakt (společný základ webů aplikací OtuTom)
Složka se zkopíruje na web beze změny jako `formular/`. Liší se jen nastavení a texty stránky.
- `odesli.php` přijme `predmet` (chyba, vylepseni, zpetna-vazba, jine), `zprava` (10–5000 znaků), `email` (nepovinný), `jazyk`, `cf-turnstile-response`. Vrátí JSON `{"stav": "ok|vstup|overeni|limit|chyba"}`.
- Předmět mailu = `aplikace` z nastavení + volba česky. Bez platného Turnstile (účel `kontakt`, web ze seznamu `weby`) nic neodejde.
- `soukrome/nastaveni.php` (vzor vedle) vznikne jen na hostingu, nikdy v Gitu ani ve výstupu sestavení. Složku chrání `.htaccess`; po nahrání ověřit, že `soukrome/…` vrací 403.
- `soukrome/limit.json` drží 24 hodin jen otisk IP adresy. Do logu jde jen krok, kde odeslání selhalo.
- Stránka: `<form id="kontakt" action="…/formular/odesli.php" data-ok data-vstup data-overeni data-limit data-chyba>`, uvnitř tlačítko, `<p id="kontakt-stav" role="status" tabindex="-1" hidden>` a `<div class="cf-turnstile" data-action="kontakt">`; vzor v `web/sestav.py` (stranka „kontakt“), styl `.formular` ve `statika/styl.css`.
- Zkouška místně: `php -d opcache.enable=0 -S localhost:8099`, zkušební klíče Cloudflare a `'zkouska' => true` (nehlídá účel ani původ, na web nepatří). Bez vypnuté opcache platí staré nastavení ještě pár sekund.
