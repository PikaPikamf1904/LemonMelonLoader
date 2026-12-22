#!/usr/bin/env bash
# The loader's mod scan, registration, Harmony patches and native hooks with the fixture mods, on CoreCLR and on the host
# build of the device runtime. Needs tools/build.sh output. A missing runtime is SKIPPED, never passed.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(cd "$HERE/../../.." && pwd)"; MONO="$ROOT/.build/host-mono"
: "${DOTNET_ROOT:=$HOME/.dotnet}"; export DOTNET_ROOT PATH="$DOTNET_ROOT:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
"$ROOT/Compat/fixtures/build.sh" >"$T/fixtures.log" 2>&1 || { cat "$T/fixtures.log"; exit 1; }
dotnet build "$HERE/Harness" -c Release -o "$T/bin" -nologo -v q >"$T/build.log" 2>&1 || { cat "$T/build.log"; exit 1; }
run() { mkdir -p "$T/$1/Mods"; cp "$ROOT"/.build/fixtures-bin/mods/{ADependent,AMissingLibrary,AOtherGame,FixtureHelper}.dll "$T/$1/Mods/"; "${@:2}" "$T/bin/Harness.dll" "$ROOT/Output/Release/MelonLoader/net8" "$T/$1"; }
rc=0
if ls "$DOTNET_ROOT/shared/Microsoft.NETCore.App" | grep -q '^8\.'; then run coreclr env DOTNET_ROLL_FORWARD=Minor dotnet || rc=1; else echo "SKIPPED: mod-loading on CoreCLR: no .NET 8 runtime in $DOTNET_ROOT"; fi
if [ -x "$MONO/dotnet" ]; then run mono env DOTNET_ROLL_FORWARD=LatestMajor DOTNET_ROOT="$MONO" "$MONO/dotnet" || rc=1; else echo "SKIPPED: mod-loading on Mono: host Mono not built (tools/build-host-mono.sh)"; fi
exit $rc
