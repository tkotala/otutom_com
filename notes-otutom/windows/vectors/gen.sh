#!/usr/bin/env bash
# Přeloží Java jádro (bez Androidu) + generátory a vytvoří vectors.json a codec-vectors.json.
# Volitelně (--verify-cs) ověří v Javě podpisy a rámce z C# (zapisují je testy do cs-sigs.txt a cs-codec.txt).
set -euo pipefail
cd "$(dirname "$0")"
OUT=build
rm -rf "$OUT"; mkdir -p "$OUT"
APP=../../app/java/com/otutom/notes
CORE=$APP/core
javac -encoding UTF-8 -d "$OUT" "$CORE"/Crypto.java "$CORE"/Wire.java "$CORE"/Protocol.java "$CORE"/Invite.java \
  "$APP"/data/Group.java "$APP"/data/Member.java "$APP"/data/Message.java "$APP"/data/Note.java "$APP"/net/Codec.java \
  "$APP"/data/PluginRecord.java "$APP"/net/PluginCodec.java \
  GenVectors.java GenCodecVectors.java Verify.java VerifyCodec.java \
  "$CORE"/Spake2.java "$CORE"/Cast.java cast/GenCastVectors.java
java -Dfile.encoding=UTF-8 -cp "$OUT" GenVectors vectors.json
java -Dfile.encoding=UTF-8 -cp "$OUT" GenCodecVectors codec-vectors.json
java -Dfile.encoding=UTF-8 -cp "$OUT" com.otutom.notes.core.GenCastVectors spake2-rfc9382.txt cast-vectors.json
if [ "${1:-}" = "--verify-cs" ]; then
  DOTNET="${DOTNET:-$HOME/.dotnet/dotnet}"
  "$DOTNET" test ../tests/NotesOtuTom.Core.Tests -v q --filter "FullyQualifiedName~VectorTests"
  java -cp "$OUT" Verify cs-sigs.txt
  java -Dfile.encoding=UTF-8 -cp "$OUT" VerifyCodec cs-codec.txt
fi
