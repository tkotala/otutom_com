#!/usr/bin/env bash
# Rychlá kontrola překladu Androidu bez APK (aapt2 + javac).
set -euo pipefail
cd "$(dirname "$0")/.."
SDK="${ANDROID_SDK_ROOT:-$HOME/Android/Sdk}"
JAR="$SDK/platforms/android-35/android.jar"
OUT=$(mktemp -d "${XDG_CACHE_HOME:-$HOME/.cache}/ak.XXXXXX")
trap 'rm -rf "$OUT"' EXIT
mkdir "$OUT/gen" "$OUT/cls"
"$SDK/build-tools/35.0.0/aapt2" compile --dir app/res -o "$OUT/res.zip"
"$SDK/build-tools/35.0.0/aapt2" link -o "$OUT/base.apk" -I "$JAR" --manifest app/AndroidManifest.xml -A app/assets \
  --java "$OUT/gen" --custom-package com.otutom.notes -R "$OUT/res.zip" --auto-add-overlay --min-sdk-version 26 --target-sdk-version 34
find app/java "$OUT/gen" -name '*.java' > "$OUT/src.txt"
javac -encoding UTF-8 -source 11 -target 11 -Xlint:-options -cp "$JAR:libs/zxing-core-3.5.3.jar" -d "$OUT/cls" @"$OUT/src.txt"
echo "Android: překlad OK"
