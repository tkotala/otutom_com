#!/usr/bin/env bash
# NotesOtuTom - build bez Gradle (aapt2 + javac + d8/r8 + apksigner)
set -euo pipefail
cd "$(dirname "$0")"

SDK="${ANDROID_SDK_ROOT:-/opt/android-sdk}"
BT="$SDK/build-tools/35.0.0"
PLATFORM="$SDK/platforms/android-35/android.jar"
VERSION_CODE="${VERSION_CODE:-62}"
VERSION_NAME="${VERSION_NAME:-0.9.21}"
OUT="build/NotesOtuTom-${VERSION_NAME}.apk"

command -v java >/dev/null || { echo "Chybí Java 17"; exit 1; }
[ -f "$PLATFORM" ] || { echo "Chybí Android SDK: $PLATFORM"; exit 1; }
[ -f "$BT/aapt2" ] || { echo "Chybí build-tools 35.0.0"; exit 1; }

rm -rf build
mkdir -p build/gen build/classes build/dex

echo "== aapt2 compile =="
"$BT/aapt2" compile --dir app/res -o build/res.zip

echo "== aapt2 link =="
"$BT/aapt2" link \
  -o build/base.apk \
  -I "$PLATFORM" \
  --manifest app/AndroidManifest.xml \
  -A app/assets \
  --java build/gen \
  --custom-package com.otutom.notes \
  -R build/res.zip \
  --auto-add-overlay \
  --min-sdk-version 26 \
  --target-sdk-version 34 \
  --version-code "$VERSION_CODE" \
  --version-name "$VERSION_NAME"

echo "== javac =="
find app/java build/gen -name '*.java' > build/sources.txt
javac -encoding UTF-8 -source 11 -target 11 -Xlint:-options \
  -cp "$PLATFORM:libs/zxing-core-3.5.3.jar" \
  -d build/classes @build/sources.txt

echo "== jar =="
jar cf build/classes.jar -C build/classes .

echo "== R8 =="
set +e
java -Xmx700m -cp "$BT/lib/d8.jar" com.android.tools.r8.R8 \
  --release --min-api 26 --lib "$PLATFORM" \
  --output build/dex \
  --pg-conf proguard-rules.pro \
  build/classes.jar libs/zxing-core-3.5.3.jar > build/r8.log 2>&1
R8_RC=$?
set -e
if [ $R8_RC -ne 0 ] || [ ! -f build/dex/classes.dex ]; then
  echo "R8 selhal, používám d8 (větší APK)"
  tail -30 build/r8.log || true
  rm -rf build/dex && mkdir -p build/dex
  "$BT/d8" --release --min-api 26 --lib "$PLATFORM" \
    --output build/dex build/classes.jar libs/zxing-core-3.5.3.jar
fi

echo "== balení =="
cd build/dex
zip -q -X ../base.apk classes.dex
cd ../..
"$BT/zipalign" -f -p 4 build/base.apk build/aligned.apk

KEYSTORE="${VATRA_KEYSTORE:-${HOME}/.config/vatra/vatra.jks}"
PASSFILE="${VATRA_PASSFILE:-${HOME}/.config/vatra/keypass}"
ALIAS="${VATRA_ALIAS:-vatra}"
if [ ! -f "$KEYSTORE" ] || [ ! -f "$PASSFILE" ]; then
  echo "Chybí podpisový klíč ($KEYSTORE) nebo heslo ($PASSFILE)." >&2
  exit 1
fi
PASS="$(cat "$PASSFILE")"
"$BT/apksigner" sign \
  --ks "$KEYSTORE" --ks-pass "pass:$PASS" --key-pass "pass:$PASS" \
  --ks-key-alias "$ALIAS" --out "$OUT" build/aligned.apk
"$BT/apksigner" verify --print-certs "$OUT" | sed -n '1,6p'
ls -lh "$OUT"
echo "Hotovo: $OUT"
