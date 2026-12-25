#!/usr/bin/env bash
# Balíčky a správa doplňků v Javě (totéž v C# je v PluginStoreTests).
set -euo pipefail
cd "$(dirname "$0")/.."
OUT=$(mktemp -d)
trap 'rm -rf "$OUT"' EXIT
javac -encoding UTF-8 --release 11 -Xlint:-options -d "$OUT/c" app/java/com/otutom/notes/core/*.java \
  app/java/com/otutom/notes/plugin/{PluginPackage,PluginStore,PluginHost,PluginImport,PluginReminder,SvgIcon}.java \
  tests/PluginStoreTest.java tests/PluginHostMain.java tests/PluginPageMain.java
java -Dfile.encoding=UTF-8 -cp "$OUT/c" com.otutom.notes.plugin.PluginStoreTest \
  windows/vectors/plugin-manifests.json windows/vectors/plugin-signed.json "$OUT" windows/vectors/plugin-imports.json
# Běh doplňku: runtime.js ve V8, hostitel v Javě.
mkdir "$OUT/d"
cp windows/vectors/plugin-runtime.js "$OUT/d/main.js"
echo '{"id":"jan.lide","nazev":"L","verze":"1","autor":"A","minAplikace":"0.9.10","platformy":["android"],"opravneni":["data","stitky"],"vstup":"main.js","kolekce":[{"id":"osoby","nazev":"Osoby"}]}' > "$OUT/d/doplnek.json"
nastroje/doplnek.sh "$OUT/d" "$OUT/d.notesplugin" >/dev/null
node tests/doplnky-runtime.js "$OUT/c" "$OUT/d.notesplugin"
# Stejná stránka a skript jako ve WebView, ve skutečném Chromu (CSP v samotném V8 neplatí).
node tests/doplnky-chrome.js "$OUT/c" "$OUT/d.notesplugin" "$@"

# Sekce Úkoly: stejné případy jako v C#.
javac -encoding UTF-8 -d "$OUT" app/java/com/otutom/notes/core/Json.java app/java/com/otutom/notes/tasks/{Agenda,QuietHours,Task,TaskTime,TaskTree}.java tests/TasksTest.java
java -Dfile.encoding=UTF-8 -cp "$OUT" com.otutom.notes.tasks.TasksTest windows/vectors/tasks.json
javac -encoding UTF-8 -d "$OUT" app/java/com/otutom/notes/core/Json.java app/java/com/otutom/notes/plugin/RssFeed.java tests/RssTest.java
java -Dfile.encoding=UTF-8 -cp "$OUT" com.otutom.notes.plugin.RssTest windows/vectors/rss
javac -encoding UTF-8 -d "$OUT" app/java/com/otutom/notes/plugin/SvgIcon.java tests/SvgIconTest.java
java -Djava.awt.headless=true -Dfile.encoding=UTF-8 -cp "$OUT" com.otutom.notes.plugin.SvgIconTest
javac -encoding UTF-8 -d "$OUT" app/java/com/otutom/notes/core/*.java app/java/com/otutom/notes/plugin/{PluginPackage,PluginReminder,SvgIcon}.java tests/PluginReminderTest.java
java -Dfile.encoding=UTF-8 -cp "$OUT" com.otutom.notes.plugin.PluginReminderTest windows/vectors/plugin-reminder.json
javac -encoding UTF-8 -d "$OUT" app/java/com/otutom/notes/core/{Json,MenuLayout}.java tests/MenuLayoutTest.java
java -Dfile.encoding=UTF-8 -cp "$OUT" com.otutom.notes.core.MenuLayoutTest windows/vectors/menu-layout.json
javac -encoding UTF-8 -d "$OUT" app/java/com/otutom/notes/core/*.java tests/MessageImportTest.java
java -Dfile.encoding=UTF-8 -cp "$OUT" com.otutom.notes.core.MessageImportTest windows/vectors/message-import.json
javac -encoding UTF-8 -d "$OUT" app/java/com/otutom/notes/core/{Json,TagList}.java tests/TagListTest.java
java -Dfile.encoding=UTF-8 -cp "$OUT" com.otutom.notes.core.TagListTest windows/vectors/tag-list.json
javac -encoding UTF-8 -d "$OUT" app/java/com/otutom/notes/core/*.java tests/TagSyncTest.java
java -Dfile.encoding=UTF-8 -cp "$OUT" com.otutom.notes.core.TagSyncTest windows/vectors/tag-sync.json windows/vectors/tag-edit.json windows/vectors/tag-hash.txt
javac -encoding UTF-8 -d "$OUT" app/java/com/otutom/notes/core/RunHistory.java tests/RunHistoryTest.java
java -Dfile.encoding=UTF-8 -cp "$OUT" com.otutom.notes.core.RunHistoryTest
