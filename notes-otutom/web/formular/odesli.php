<?php
/**
 * Formulář Kontakt: POST predmet, zprava, email (nepovinný), jazyk, cf-turnstile-response → JSON {"stav": …}.
 * ok | vstup | overeni | limit | chyba. Text zprávy ani adresy se neukládají a nejdou do logu; limit drží jen otisk IP adresy.
 */
declare(strict_types=1);
require __DIR__ . '/smtp.php';

const PREDMETY = ['chyba' => 'Chyba', 'vylepseni' => 'Vylepšení', 'zpetna-vazba' => 'Zpětná vazba', 'jine' => 'Jiné'];

function konec(string $stav, int $kod = 200): never
{
    http_response_code($kod);
    header('Content-Type: application/json; charset=utf-8');
    header('Cache-Control: no-store');
    header('X-Content-Type-Options: nosniff');
    exit(json_encode(['stav' => $stav]));
}

function pole(string $k, int $max): string
{
    $v = $_POST[$k] ?? '';
    if (!is_string($v) || !mb_check_encoding($v, 'UTF-8')) konec('vstup', 400);
    $v = trim(str_replace("\r\n", "\n", $v));
    if (mb_strlen($v) > $max) konec('vstup', 400);
    return $v;
}

/** Turnstile: když se Cloudflare neozve nebo cokoli nesedí, zpráva neprojde. */
function overeno(array $n, string $ip): bool
{
    $zeton = $_POST['cf-turnstile-response'] ?? '';
    if (!is_string($zeton) || $zeton === '' || strlen($zeton) > 2048) return false;
    $c = curl_init('https://challenges.cloudflare.com/turnstile/v0/siteverify');
    curl_setopt_array($c, [CURLOPT_RETURNTRANSFER => true, CURLOPT_POST => true, CURLOPT_TIMEOUT => 8,
        CURLOPT_POSTFIELDS => http_build_query(['secret' => $n['turnstile_tajny'], 'response' => $zeton, 'remoteip' => $ip])]);
    $d = json_decode((string) curl_exec($c), true);
    return is_array($d) && ($d['success'] ?? false) === true && in_array($d['hostname'] ?? '', $n['weby'], true)
        && (!empty($n['zkouska']) || ($d['action'] ?? '') === 'kontakt');
}

/** Započítá pokus; false = limit je vyčerpaný. */
function volno(array $n, string $ip): bool
{
    $f = @fopen(__DIR__ . '/soukrome/limit.json', 'c+');
    if (!$f || !flock($f, LOCK_EX)) { error_log('formular: limit nejde zapsat'); konec('chyba', 503); }
    $l = json_decode((string) stream_get_contents($f), true) ?: [];
    $ted = time();
    $l = array_values(array_filter($l, static fn($x) => $x[0] > $ted - 86400));
    $kdo = substr(hash_hmac('sha256', $ip, $n['turnstile_tajny']), 0, 16);
    $jeho = count(array_filter($l, static fn($x) => $x[1] === $kdo && $x[0] > $ted - 3600));
    $ok = $jeho < $n['limit_adresa'] && count($l) < $n['limit_celkem'];
    if ($ok) $l[] = [$ted, $kdo];
    rewind($f); ftruncate($f, 0); fwrite($f, json_encode($l)); fclose($f);
    return $ok;
}

if (($_SERVER['REQUEST_METHOD'] ?? '') !== 'POST') { header('Allow: POST'); konec('vstup', 405); }
$n = is_file(__DIR__ . '/soukrome/nastaveni.php') ? include __DIR__ . '/soukrome/nastaveni.php' : [];
if (empty($n['prijemce']) || empty($n['smtp_heslo']) || empty($n['turnstile_tajny'])) { error_log('formular: chybí nastavení'); konec('chyba', 503); }
if (!in_array(parse_url($_SERVER['HTTP_ORIGIN'] ?? '', PHP_URL_HOST), $n['weby'], true) && empty($n['zkouska'])) konec('overeni', 403);

$predmet = PREDMETY[pole('predmet', 20)] ?? konec('vstup', 400);
$zprava = pole('zprava', 5000);
$email = pole('email', 200);
if (mb_strlen($zprava) < 10 || ($email !== '' && filter_var($email, FILTER_VALIDATE_EMAIL) === false)) konec('vstup', 400);
$jazyk = preg_match('/^[a-z]{2}$/', pole('jazyk', 5)) ? $_POST['jazyk'] : '?';
$ip = (string) ($_SERVER['REMOTE_ADDR'] ?? '');
if (!overeno($n, $ip)) konec('overeni', 403);
if (!volno($n, $ip)) konec('limit', 429);

$krok = formular_mail($n, $n['aplikace'] . ': ' . $predmet, $zprava . "\n\n--\nWeb " . $n['weby'][0] . ", jazyk $jazyk\nOdpověď: " . ($email !== '' ? $email : 'bez adresy') . "\n", $email);
if ($krok !== '') { error_log('formular: mail neodešel, krok ' . $krok); konec('chyba', 502); }
konec('ok');
