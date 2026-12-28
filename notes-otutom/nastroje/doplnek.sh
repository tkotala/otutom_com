#!/usr/bin/env bash
# Sestaví a případně podepíše doplněk: nastroje/doplnek.sh složka výstup.notesplugin [klíč.pkcs8]
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT=$(mktemp -d)
trap 'rm -rf "$OUT"' EXIT
javac -encoding UTF-8 -d "$OUT" "$ROOT"/app/java/com/otutom/notes/core/*.java \
  "$ROOT"/app/java/com/otutom/notes/plugin/{PluginPackage,LangStore,SvgIcon}.java "$ROOT"/nastroje/PodepsatDoplnek.java
java -Dfile.encoding=UTF-8 -cp "$OUT" PodepsatDoplnek "$@"
