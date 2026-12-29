#!/usr/bin/env bash
# web/obrazky.sh <jazyk>…: snímky z ~/.cache/okno-web a ~/.cache/telefon-web zmenší do web/obrazky/<jazyk>/*.webp
set -euo pipefail
cd "$(dirname "$0")"
for l in "$@"; do mkdir -p obrazky/$l
  while read -r jm okno telefon; do
    [ ! -f ~/.cache/okno-web/$l/$okno.png ] || convert ~/.cache/okno-web/$l/$okno.png -strip -resize 1200x -quality 86 obrazky/$l/okno-$jm.webp
    [ ! -f ~/.cache/telefon-web/$l/$telefon.png ] || convert ~/.cache/telefon-web/$l/$telefon.png -strip -resize 540x -quality 86 obrazky/$l/telefon-$jm.webp
  done <<< $'ukoly ukoly ukoly\nzpravy skupina skupina\npoznamky poznamka poznamka\nplan plan -'
done
du -sh obrazky
