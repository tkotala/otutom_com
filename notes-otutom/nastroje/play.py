#!/usr/bin/env python3
"""Obchod Play chce místo APK balík AAB. Proti APK z webu v něm chybí jen Shizuku a USE_EXACT_ALARM:
místo třídy ShizukuHold se překládá nastroje/play/ShizukuHold.java a z manifestu zmizí části <!-- web --> až <!-- /web -->.
  play.py manifest <soubor>                             manifest pro Play
  play.py modul <proto.apk> <classes.dex> <modul.zip>   modul pro bundletool build-bundle"""
import os, re, sys, zipfile

os.chdir(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))


def modul(proto, dex, target):
    n = 0
    with zipfile.ZipFile(proto) as src, zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as z:
        for i in src.infolist():
            if "\\" in i.orig_filename:
                sys.exit("Zpětné lomítko: " + i.orig_filename)
            z.writestr("manifest/" + i.filename if i.filename == "AndroidManifest.xml" else i.filename, src.read(i))
        z.writestr("dex/classes.dex", open(dex, "rb").read())
        for d, _, files in sorted(os.walk("app/assets")):
            for f in sorted(files):
                p = os.path.join(d, f)
                z.writestr(os.path.relpath(p, "app").replace(os.sep, "/"), open(p, "rb").read())
                n += 1
    print("modul OK, assets", n)


if sys.argv[1:2] == ["manifest"] and len(sys.argv) == 3:
    s, n = re.subn(r"[ \t]*<!-- web\b.*?<!-- /web -->\n", "", open("app/AndroidManifest.xml", encoding="utf-8").read(), flags=re.S)
    if n != 3 or "shizuku" in s.lower() or "USE_EXACT" in s:
        sys.exit("manifest: částí %d" % n)
    open(sys.argv[2], "w", encoding="utf-8").write(s)
elif sys.argv[1:2] == ["modul"] and len(sys.argv) == 5:
    modul(*sys.argv[2:])
else:
    sys.exit(__doc__)
