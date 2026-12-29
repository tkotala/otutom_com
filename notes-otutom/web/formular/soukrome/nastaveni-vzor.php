<?php
// Vzor. Na hostingu ulož jako nastaveni.php do téže složky; do Gitu nepatří. Příjemce ani heslo se nikde nevypisují.
return [
    'aplikace' => 'Notes OtuTom',          // začátek předmětu mailu
    'weby' => ['notes.otutom.com'],        // odkud smí formulář přijít a pro které weby platí Turnstile
    'turnstile_tajny' => '',
    'smtp_server' => '', 'smtp_port' => 465, // 465 = TLS hned, jinak STARTTLS
    'smtp_uzivatel' => '', 'smtp_heslo' => '',
    'odesilatel' => '', 'prijemce' => '',
    'limit_adresa' => 5,                   // zpráv za hodinu z jedné IP adresy
    'limit_celkem' => 50,                  // zpráv za den dohromady
];
