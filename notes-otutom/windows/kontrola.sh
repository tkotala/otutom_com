#!/usr/bin/env bash
# Kontrola kvality Windows portu NotesOtuTom – čistý překlad, testy a vektory.
# Použití: windows/kontrola.sh [--rychle]   (--rychle = bez Java vektorů)
# Stupně: 1) překlad všech projektů (0 chyb), 2) varování (hlásí počet), 3) unit + integrační testy,
#         4) křížové vektory Java↔C# (gen.sh --verify-cs), 5) zakázané vzory (NotImplemented, prázdné catch
#         v síti), 6) shrnutí. Návratový kód 0 = vše prošlo.
set -uo pipefail
cd "$(dirname "$0")"
DOTNET="${DOTNET:-$HOME/.dotnet/dotnet}"
VYSL=0
krok() { printf '\n== %s\n' "$*"; }

krok "1/5 Překlad (čistý)"
find src tests -type d \( -name obj -o -name bin \) -prune -exec rm -rf {} + 2>/dev/null
for p in src/NotesOtuTom.Core src/NotesOtuTom.Ble src/NotesOtuTom.App; do
  [ -f "$p/$(basename $p).csproj" ] || { echo "  $p – zatím neexistuje"; continue; }
  OUT=$("$DOTNET" build "$p" -c Release -nologo -v q 2>&1)
  E=$(grep -cE " error " <<<"$OUT"); W=$(grep -E " warning " <<<"$OUT" | sort -u | wc -l)
  echo "  $p: chyb $E, varování $W"
  [ "$E" -gt 0 ] && { grep -E " error " <<<"$OUT" | sort -u | head -15 | sed "s#$PWD/##"; VYSL=1; }
done

krok "2/5 Testy"
OUT=$("$DOTNET" test tests/NotesOtuTom.Core.Tests -c Release -nologo 2>&1)
grep -E "Passed!|Failed!" <<<"$OUT" | sed 's/^/  /'
grep -qE "Failed!|error" <<<"$OUT" && { grep -E "\[FAIL\]" <<<"$OUT" | sed 's/^/  /' | head -20; VYSL=1; }

if [ "${1:-}" != "--rychle" ]; then
  krok "3/5 Křížové vektory Java↔C#"
  if (cd vectors && bash gen.sh --verify-cs >/tmp/kontrola-vektory.log 2>&1); then echo "  OK"; else
    echo "  CHYBA (viz /tmp/kontrola-vektory.log)"; tail -5 /tmp/kontrola-vektory.log | sed 's/^/  /'; VYSL=1; fi
  git -C .. checkout -q -- windows/vectors/vectors.json windows/vectors/codec-vectors.json 2>/dev/null || true
fi

krok "Doplňky (balíčky v Javě)"
if bash ../tests/doplnky.sh >/tmp/kontrola-doplnky.log 2>&1; then echo "  OK"; else
  echo "  CHYBA (viz /tmp/kontrola-doplnky.log)"; tail -5 /tmp/kontrola-doplnky.log | sed 's/^/  /'; VYSL=1; fi

krok "Vysílání (uzel a webový klient)"
if bash ../tests/cast.sh >/tmp/kontrola-cast.log 2>&1; then echo "  OK"; else
  echo "  CHYBA (viz /tmp/kontrola-cast.log)"; tail -5 /tmp/kontrola-cast.log | sed 's/^/  /'; VYSL=1; fi

krok "4/5 Zakázané vzory"
N=$(grep -rnE "NotImplementedException" src --include=*.cs | wc -l); echo "  NotImplementedException: $N"
T=$(grep -rnE "TODO" src --include=*.cs | wc -l); echo "  TODO: $T (k doplnění)"
C=$(grep -rnE "catch *(\([^)]*\))? *\{ *\}" src --include=*.cs | wc -l); echo "  prázdné catch {}: $C"
[ "$N" -gt 0 ] && VYSL=1

krok "5/5 Výsledek"
[ $VYSL -eq 0 ] && echo "  ✅ PROŠLO" || echo "  ❌ NEPROŠLO"
exit $VYSL
