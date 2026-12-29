// Formulář Kontakt: odešle bez opuštění stránky, aby se při chybě neztratil napsaný text. Texty stavů jsou v data-* formuláře.
(function () {
  var f = document.getElementById('kontakt'), b = f.querySelector('button'), s = document.getElementById('kontakt-stav');
  function rekni(stav) { s.textContent = f.dataset[stav] || f.dataset.chyba; s.className = stav === 'ok' ? 'dobre' : 'spatne'; s.hidden = false; }
  f.addEventListener('submit', function (e) {
    e.preventDefault();
    b.disabled = true; s.hidden = true;
    fetch(f.action, { method: 'POST', body: new FormData(f) }).then(function (r) { return r.json(); }).then(function (o) {
      rekni(o.stav);
      if (o.stav === 'ok') f.reset();
    }).catch(function () { rekni('chyba'); }).then(function () {
      b.disabled = false; s.focus();
      if (window.turnstile) turnstile.reset(); // žeton platí jen jednou
    });
  });
})();
