#!/usr/bin/env bash
# Balíčky a správa doplňků v Javě (totéž v C# je v PluginStoreTests) a další části aplikace bez Androidu.
# Překlad jednou, pak všechny části souběžně; výpis každé je pohromadě, chyba kterékoli = chyba celku.
set -euo pipefail
cd "$(dirname "$0")/.."
OUT=$(mktemp -d)
trap 'rm -rf "$OUT"' EXIT
V=windows/vectors P=com.otutom.notes
mkdir "$OUT/d" "$OUT/l"
javac -encoding UTF-8 --release 11 -Xlint:-options -d "$OUT/c" app/java/com/otutom/notes/core/*.java \
  app/java/com/otutom/notes/plugin/{PluginPackage,PluginStore,PluginHost,PluginImport,PluginReminder,LangStore,SvgIcon,RssFeed,JsonFeed,JwPub,JwServer}.java \
  app/java/com/otutom/notes/tasks/{Agenda,QuietHours,Task,TaskTime,TaskTree}.java nastroje/PodepsatDoplnek.java \
  tests/{PluginStoreTest,PluginHostMain,PluginPageMain,TasksTest,RssTest,JwPubTest,JwServerTest,LinksTest,PluginReminderTest,MenuLayoutTest,MessageImportTest,TagListTest,TagSyncTest,RunHistoryTest,LogBookTest,PluginSpacesTest,DeviceSetsTest,SetRosterTest,BackoffTest,LangTest,LangStoreTest}.java
# SvgIconTest potřebuje java.awt, proto bez --release.
javac -encoding UTF-8 -cp "$OUT/c" -d "$OUT/c" tests/SvgIconTest.java
J=(java -XX:TieredStopAtLevel=1 -Djava.awt.headless=true -Dfile.encoding=UTF-8 -cp "$OUT/c")
cp $V/plugin-runtime.js "$OUT/d/main.js"
echo '{"id":"jan.lide","nazev":"L","verze":"1","autor":"A","minAplikace":"0.9.10","platformy":["android"],"opravneni":["data","stitky"],"vstup":"main.js","kolekce":[{"id":"osoby","nazev":"Osoby"}]}' > "$OUT/d/doplnek.json"
"${J[@]}" PodepsatDoplnek "$OUT/d" "$OUT/d.notesplugin" >/dev/null
mkdir "$OUT/s"; echo 'notes.section(function () {})' > "$OUT/s/main.js"
echo '{"id":"jan.jw","nazev":"J","verze":"1","autor":"A","minAplikace":"0.9.60","platformy":["android"],"opravneni":["data","json","jwpub"],"json":["b.jw-cdn.org"],"vstup":"main.js","kolekce":[{"id":"seznamy","nazev":"S"},{"id":"stav","nazev":"T"}]}' > "$OUT/s/doplnek.json"
"${J[@]}" PodepsatDoplnek "$OUT/s" "$OUT/s.notesplugin" >/dev/null
N=()
t() { local n=$1; shift; N+=("$n"); { if "$@" > "$OUT/l/$n" 2>&1; then echo 0; else echo 1; fi > "$OUT/l/$n.kod"; } & }
t PluginStore "${J[@]}" $P.plugin.PluginStoreTest $V/plugin-manifests.json $V/plugin-signed.json "$OUT" $V/plugin-imports.json
# Běh doplňku: runtime.js ve V8, hostitel v Javě.
t runtime node tests/doplnky-runtime.js "$OUT/c" "$OUT/d.notesplugin"
t server bash tests/doplnky-server.sh "$OUT/c" "$OUT/d.notesplugin" "$OUT/s.notesplugin"
# Přehled Doplňky (součást aplikace).
t prehled node tests/prehled-test.js
# Stejná stránka a skript jako ve WebView, ve skutečném Chromu (CSP v samotném V8 neplatí).
t chrome node tests/doplnky-chrome.js "$OUT/c" "$OUT/d.notesplugin" "$@"
# Stejné případy jako v C#.
t Tasks "${J[@]}" $P.tasks.TasksTest $V/tasks.json
t Rss "${J[@]}" $P.plugin.RssTest $V/rss
t JwPub "${J[@]}" $P.plugin.JwPubTest $V/jwpub.json
t JwServer "${J[@]}" $P.plugin.JwServerTest $V/jwserver.json
t Links "${J[@]}" $P.core.LinksTest $V/links.json
t SvgIcon "${J[@]}" $P.plugin.SvgIconTest
t PluginReminder "${J[@]}" $P.plugin.PluginReminderTest $V/plugin-reminder.json
t MenuLayout "${J[@]}" $P.core.MenuLayoutTest $V/menu-layout.json
t MessageImport "${J[@]}" $P.core.MessageImportTest $V/message-import.json
t TagList "${J[@]}" $P.core.TagListTest $V/tag-list.json
t TagSync "${J[@]}" $P.core.TagSyncTest $V/tag-sync.json $V/tag-edit.json $V/tag-hash.txt
t PluginSpaces "${J[@]}" $P.core.PluginSpacesTest $V/plugin-spaces.json
t DeviceSets "${J[@]}" $P.core.DeviceSetsTest $V/device-sets.json
t SetRoster "${J[@]}" $P.core.SetRosterTest $V/set-roster.json $V/set-roster-signed.txt
t Backoff "${J[@]}" $P.core.BackoffTest
t Lang "${J[@]}" $P.core.LangTest
t LangStore "${J[@]}" $P.plugin.LangStoreTest app/assets/jazyk/en.json
t RunHistory "${J[@]}" $P.core.RunHistoryTest
# Jednotné logy (stejně LogBookTests.cs).
t LogBook "${J[@]}" $P.core.LogBookTest
wait
spatne=0
for n in "${N[@]}"; do
  cat "$OUT/l/$n"
  [ "$(cat "$OUT/l/$n.kod")" = 0 ] || { echo "CHYBA: $n"; spatne=1; }
done
[ $spatne = 0 ] && echo "Všech ${#N[@]} částí OK"
exit $spatne
