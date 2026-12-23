#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# Runs the ported Mod Helper's game-independent parts on this computer. Needs a finished build.sh run, whose inputs
# cannot be kept in this repository; without one the tests are SKIPPED, which is not a pass.
# Usage: run.sh --game-assemblies DIR [--work DIR]
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(cd "$HERE/../../.." && pwd)"; WORK="$ROOT/.build/btd6/port"; GAME=""
while [ $# -gt 0 ]; do case "$1" in --game-assemblies) GAME="$2"; shift 2 ;; --work) WORK="$2"; shift 2 ;; *) sed -n 3,6p "$0"; exit 2 ;; esac; done
DLL="$WORK/game/Mods/Btd6ModHelper.dll"
[ -f "$DLL" ] && [ -d "$GAME" ] || { echo "SKIPPED: port tests (run ../build.sh first and pass --game-assemblies)"; exit 0; }
command -v ffmpeg >/dev/null || { echo "SKIPPED: port tests (ffmpeg is needed to make the test sound)"; exit 0; }
: "${DOTNET_ROOT:=$HOME/.dotnet}"; export DOTNET_ROOT PATH="$DOTNET_ROOT:$PATH" DOTNET_NOLOGO=1
OUT="$ROOT/.build/btd6/porttests"; mkdir -p "$OUT"
ffmpeg -v error -y -f lavfi -i "sine=frequency=440:duration=1:sample_rate=44100" -af volume=4 -ac 1 -c:a libmp3lame "$OUT/tone.mp3"
dotnet build "$HERE" -c Release -o "$OUT" -p:BaseIntermediateOutputPath="$ROOT/.build/btd6/porttests-obj/" -v q >"$OUT.log" 2>&1 || { cat "$OUT.log"; exit 1; }
dotnet "$OUT/PortTests.dll" "$DLL" "$OUT/tone.mp3" "$ROOT/Output/Release/MelonLoader/net8" "$GAME"
