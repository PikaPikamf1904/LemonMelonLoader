#!/usr/bin/env bash
# Generates a game's Il2Cpp assemblies on a computer instead of on the device: for games whose generation needs more
# memory than the device has, and to check mods (tools/mod-compat) before the game has run with the loader.
# Usage: run.sh [--offline] [--package DIR] OUTPUT_DIR APK...
#   --package  the unpacked loader package that is inside the patched APK; another build's files are generated again on
#              the device (default: newest Output/Package)
#   APK        the game's APK, all APKs of a split app; the original or the patched one. They are only read.
# Needs a .NET SDK and the .NET 8 runtime (the loader's patching library does not support .NET 10 on computers).
# Use it only with games you are allowed to modify. The result contains data derived from the game: do not publish it.
# Copy the result to the device before the first start of the patched game:
#   adb push OUTPUT_DIR/MelonLoader /sdcard/MelonLoader/PACKAGE.NAME/
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(cd "$HERE/../.." && pwd)"; BIN="$ROOT/.build/pregenerate"
OPTIONS=(); PACKAGE=""
while [ $# -gt 0 ]; do case "$1" in --offline) OPTIONS+=("$1"); shift ;; --package) PACKAGE="$2"; shift 2 ;; -*) set --; break ;; *) break ;; esac; done
[ $# -ge 2 ] || { sed -n 2,14p "$0" | sed 's/^# \{0,1\}//' >&2; exit 2; }
[ -n "$PACKAGE" ] || PACKAGE="$(ls -dt "$ROOT"/Output/Package/lemonloader-android-dev-*/ 2>/dev/null | head -1)"
: "${DOTNET_ROOT:=$HOME/.dotnet}"; [ ! -d "$DOTNET_ROOT" ] || export DOTNET_ROOT PATH="$DOTNET_ROOT:$PATH"
export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
dotnet build "$HERE" -c Release -o "$BIN" -p:BaseIntermediateOutputPath="$ROOT/.build/pregenerate-obj/" -v q >"$ROOT/.build/pregenerate.log" 2>&1 \
  || { cat "$ROOT/.build/pregenerate.log" >&2; exit 2; }
exec dotnet "$BIN/Pregenerate.dll" ${OPTIONS[@]+"${OPTIONS[@]}"} "${PACKAGE%/}/MelonLoader" "$@"
