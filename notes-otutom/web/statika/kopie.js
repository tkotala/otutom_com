// Zkopíruje zadání pro umělou inteligenci.
document.getElementById('kopie').onclick = function () {
  var b = this, puvodni = b.textContent, z = document.getElementById('zadani');
  navigator.clipboard.writeText(z.textContent).then(function () {
    b.textContent = b.dataset.hotovo; setTimeout(function () { b.textContent = puvodni; }, 2000);
  }, function () { getSelection().selectAllChildren(z); });
};
