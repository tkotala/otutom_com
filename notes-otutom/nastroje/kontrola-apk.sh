#!/usr/bin/env bash
# kontrola-apk.sh <apk>: obsah hotového APK. Sestavení na Windows ukládá podsložky assets se zpětným lomítkem a aplikace je pak nenajde (0.9.33–0.9.35).
set -euo pipefail
cd "$(dirname "$0")/.."
python3 -I - "$1" <<'P'
import os, sys, zipfile
z = zipfile.ZipFile(sys.argv[1])
names = [i.orig_filename for i in z.infolist()]
err = [f"zpětné lomítko: {n}" for n in names if "\\" in n]
err += [f"dvakrát: {n}" for n in sorted(set(names)) if names.count(n) > 1]
want = {os.path.relpath(os.path.join(d, f), "app").replace(os.sep, "/") for d, _, fs in os.walk("app/assets") for f in fs}
need = {"assets/plugin/runtime.js", "assets/cast/index.html", "assets/cast/app.js", "assets/cast/crypto.js", "assets/cast/style.css"}
err += [f"chybí v projektu: {n}" for n in sorted(need - want)]
for n in sorted(want):
    if n not in names: err.append(f"chybí: {n}")
    elif z.read(n) != open("app/" + n, "rb").read(): err.append(f"jiný obsah: {n}")
err += [f"navíc: {n}" for n in names if n.startswith("assets/") and n not in want]
err += [f"chybí: {n}" for n in ("AndroidManifest.xml", "classes.dex", "resources.arsc") if n not in names]
if err: sys.exit("APK je vadné:\n" + "\n".join(err))
print(f"Obsah APK OK ({len(names)} souborů, assets {len(want)})")
P
