<?php
/** Odeslání jednoho textového mailu přes SMTP. Vrací '' nebo krok, kde to selhalo; nikdy adresu, heslo ani odpověď serveru. */
declare(strict_types=1);

function formular_mail(array $n, string $predmet, string $telo, string $odpovedet): string
{
    $tls = (int) $n['smtp_port'] === 465;
    $s = @stream_socket_client(($tls ? 'ssl://' : 'tcp://') . $n['smtp_server'] . ':' . (int) $n['smtp_port'], $c, $t, 10);
    if (!$s) return 'spojení';
    stream_set_timeout($s, 15);
    $cti = static function () use ($s): string {
        do { $r = fgets($s, 1024); } while ($r !== false && strlen($r) > 3 && $r[3] === '-');
        return $r === false ? '' : substr($r, 0, 3);
    };
    $pis = static function (string $co, string $ceka) use ($s, $cti): bool { fwrite($s, $co . "\r\n"); return $cti() === $ceka; };
    $web = $n['weby'][0];
    $kroky = static function () use ($s, $n, $tls, $web, $cti, $pis, $predmet, $telo, $odpovedet): string {
        if ($cti() !== '220' || !$pis("EHLO $web", '250')) return 'uvítání';
        if (!$tls && (!$pis('STARTTLS', '220') || !@stream_socket_enable_crypto($s, true, STREAM_CRYPTO_METHOD_TLS_CLIENT) || !$pis("EHLO $web", '250'))) return 'šifrování';
        if (!$pis('AUTH LOGIN', '334') || !$pis(base64_encode($n['smtp_uzivatel']), '334') || !$pis(base64_encode($n['smtp_heslo']), '235')) return 'přihlášení';
        if (!$pis('MAIL FROM:<' . $n['odesilatel'] . '>', '250')) return 'odesílatel';
        if (!$pis('RCPT TO:<' . $n['prijemce'] . '>', '250')) return 'příjemce';
        if (!$pis('DATA', '354')) return 'data';
        $kod = static fn(string $x): string => '=?UTF-8?B?' . base64_encode($x) . '?=';
        $h = ['From: ' . $kod($n['aplikace'] . ' – web') . ' <' . $n['odesilatel'] . '>', 'To: <' . $n['prijemce'] . '>', 'Subject: ' . $kod($predmet),
            'Date: ' . date('r'), 'Message-ID: <' . bin2hex(random_bytes(12)) . "@$web>", 'MIME-Version: 1.0',
            'Content-Type: text/plain; charset=UTF-8', 'Content-Transfer-Encoding: base64'];
        if ($odpovedet !== '') $h[] = "Reply-To: <$odpovedet>";
        return $pis(implode("\r\n", $h) . "\r\n\r\n" . chunk_split(base64_encode($telo), 76, "\r\n") . '.', '250') ? '' : 'předání';
    };
    $chyba = $kroky();
    @fwrite($s, "QUIT\r\n");
    fclose($s);
    return $chyba;
}
