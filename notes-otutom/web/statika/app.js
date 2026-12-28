// Doplní verze, velikosti a SHA-256 z verze.json
fetch((window.ZAKLAD||'')+'verze.json?'+Date.now()).then(r=>r.json()).then(v=>{
  for(const k of ['android','windows','lite']){
    const d=v[k]; if(!d) continue;
    const a=document.getElementById('dl-'+k); if(!a) continue; a.href=(window.ZAKLAD||'')+d.soubor;
    document.getElementById('ver-'+k).textContent=d.verze+' · '+(d.velikost/1048576).toFixed(1)+' MB';
    document.getElementById('sha-'+k).textContent='SHA-256: '+d.sha256;
  }
}).catch(()=>{});
