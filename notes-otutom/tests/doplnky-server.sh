#!/usr/bin/env bash
# Server publikací přes hostitele (server_cti, server_uloz): nastavení, sdílený záznam, vypnutí, oprávnění. Argumenty: třídy, balíček bez oprávnění, balíček s oprávněním.
set -euo pipefail
H=(java -XX:TieredStopAtLevel=1 -Dfile.encoding=UTF-8 -cp "$1" com.otutom.notes.plugin.PluginHostMain)
over() { [[ "$1" == *"$2"* ]] || { echo "doplnky-server: CHYBA, chybí $2 v: $1"; exit 1; }; }
over "$(echo '["server_cti"]' | "${H[@]}" "$2")" oprávnění
mapfile -t o < <(printf '%s\n' '["server_cti"]' \
  '["server_uloz","{\"cas\":\"14:00\",\"wifi\":true,\"nabijecka\":false,\"kolekce\":\"seznamy\",\"stavy\":\"stav\"}"]' '["server_cti"]' '["cti","seznamy","server"]' \
  '["server_uloz","{\"cas\":\"25:00\",\"wifi\":true,\"nabijecka\":false,\"kolekce\":\"seznamy\",\"stavy\":\"stav\"}"]' '["server_uloz","[]"]' \
  '["server_uloz",null]' '["server_cti"]' '["cti","seznamy","server"]' | "${H[@]}" "$3")
over "${o[0]}" '"nastaveni":null'
over "${o[2]}" '"cas":"14:00"'; over "${o[2]}" '"nabijecka":false'
over "${o[3]}" '14:00'; over "${o[3]}" ceka
over "${o[4]}" HH:MM; over "${o[5]}" objekt
over "${o[7]}" '"nastaveni":null'
[[ "${o[8]}" != *14:00* ]] || { echo "doplnky-server: CHYBA, po vypnutí zůstal sdílený záznam"; exit 1; }
echo 'doplnky-server: OK'
