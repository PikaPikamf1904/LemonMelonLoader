#!/usr/bin/env bash
# Reads real Java streams with the loader's APK asset reader, on a desktop Java VM. Needs tools/build.sh output.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(cd "$HERE/../../.." && pwd)"; LOADER="${LOADER_DIR:-$ROOT/Output/Release/MelonLoader/net8}"
: "${DOTNET_ROOT:=$HOME/.dotnet}"; export DOTNET_ROOT PATH="$DOTNET_ROOT:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
command -v java >/dev/null || { echo "SKIPPED: asset-stream: no Java"; exit 0; }
JVM="$(dirname "$(dirname "$(readlink -f "$(command -v java)")")")/lib/server/libjvm.so"
[ -f "$JVM" ] || { echo "SKIPPED: asset-stream: $JVM missing"; exit 0; }
ls "$DOTNET_ROOT/shared/Microsoft.NETCore.App" | grep -q '^8\.' || { echo "SKIPPED: asset-stream: no .NET 8 runtime in $DOTNET_ROOT"; exit 0; }
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
dotnet build "$HERE/Harness" -c Release -o "$T/bin" -p:LoaderDir="$LOADER" -nologo -v q >"$T/build.log" 2>&1 || { cat "$T/build.log"; exit 1; }
head -c 20000000 /dev/urandom >"$T/large"
rc=0; timeout 100 dotnet "$T/bin/Harness.dll" "$JVM" "$T/large" >"$T/run.log" 2>&1 || rc=$?
# -Xcheck:jni also prints advice with stack traces about JNISharp; a real misuse aborts, and then everything is shown.
if [ $rc -eq 0 ]; then grep -E '^(ok|FAIL|asset-stream|[0-9]+ MB in)' "$T/run.log"; else cat "$T/run.log"; fi
exit $rc
