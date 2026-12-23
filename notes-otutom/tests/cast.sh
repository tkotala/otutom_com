#!/usr/bin/env bash
# Testy Vysílání: vektory v JS, uzly v Javě; bez --bez-prohlizece i uzel v C#, Java↔C# a stránka ve skutečném Chromu.
# --bez-chromu = všechno kromě stránky (Windows v GitHub Actions).
set -euo pipefail
cd "$(dirname "$0")/.."
OUT=$(mktemp -d)
trap 'rm -rf "$OUT"' EXIT
javac -encoding UTF-8 --release 11 -Xlint:-options -d "$OUT" app/java/com/otutom/notes/core/*.java \
  app/java/com/otutom/notes/cast/*.java tests/CastHubTest.java
export DOTNET="${DOTNET:-$HOME/.dotnet/dotnet}"
if [ "${1:-}" != "--bez-prohlizece" ]; then
  "$DOTNET" build windows/tests/CastHost -c Release -nologo -v q -o "$OUT/cs" > "$OUT/cs.log" & CS=$!
fi
# Dočasné složky uzlů (Java, C#, Chrome) jen v $OUT, který trap smaže i po přerušení; dřív zůstávaly v /tmp.
# Až po spuštění dotnet build: s TMPDIR v $OUT už od buildu padal test limitů (CastHubTest.limits, 22. 12.).
mkdir "$OUT/tmp"
export TMPDIR="$OUT/tmp"
node tests/cast-vektory.js & VEKTORY=$!
java -cp "$OUT" com.otutom.notes.cast.CastHubTest
wait $VEKTORY
[ "${1:-}" = "--bez-prohlizece" ] && exit 0
wait $CS || { cat "$OUT/cs.log"; exit 1; }
node tests/cast-krizem.js "$OUT" "$OUT/cs/CastHost.dll"
[ "${1:-}" = "--bez-chromu" ] && exit 0
# Měří i zpoždění úpravy, proto až po ostatních a po jednom.
node tests/cast-klient.js "$OUT"
node tests/cast-klient.js "$OUT/cs/CastHost.dll"
