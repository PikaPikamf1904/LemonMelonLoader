#!/usr/bin/env bash
# Static Android compatibility check for mods, against this repo's loader and Android runtime.
# Usage: run.sh --refs GAME_IL2CPPASSEMBLIES [other ModCompat options] MOD.dll...   (options: see Program.cs)
# Pass mods that depend on each other together. Use the Il2CppAssemblies folder generated on the Android device: a
# desktop set can contain classes that the Android game lacks.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(cd "$HERE/../.." && pwd)"; BIN="$ROOT/.build/mod-compat"
: "${DOTNET_ROOT:=$HOME/.dotnet}"; export DOTNET_ROOT PATH="$DOTNET_ROOT:$PATH" DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
if [ ! -f "$BIN/ModCompat.dll" ] || [ "$HERE/Program.cs" -nt "$BIN/ModCompat.dll" ]; then
  dotnet build "$HERE" -c Release -o "$BIN" -p:BaseIntermediateOutputPath="$ROOT/.build/mod-compat-obj/" -v q >"$ROOT/.build/mod-compat.log" 2>&1 \
    || { cat "$ROOT/.build/mod-compat.log" >&2; exit 2; }
fi
RUNTIME="$(ls -d "$ROOT"/Output/Android/dotnet/shared/Microsoft.NETCore.App/* 2>/dev/null | tail -1)"
[ -n "$RUNTIME" ] && [ -d "$ROOT/Output/Release/MelonLoader/net8" ] || { echo "run.sh: build the loader and runtime first (BUILD.md)" >&2; exit 2; }
exec dotnet "$BIN/ModCompat.dll" --refs "$ROOT/Output/Release/MelonLoader/net8" --refs "$RUNTIME" "$@"
