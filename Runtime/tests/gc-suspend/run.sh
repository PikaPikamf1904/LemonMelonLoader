#!/usr/bin/env bash
# Stress test for Runtime/patches/0004 on the host build of the device runtime: back-to-back collections must not lose a
# suspend signal. Before the patch every run hung within seconds. Host only: IL2CPP's GC, which shares these signals on
# Android, is not part of it.
set -uo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(cd "$HERE/../../.." && pwd)"; MONO="$ROOT/.build/host-mono"
: "${DOTNET_ROOT:=$HOME/.dotnet}"
export DOTNET_ROOT PATH="$DOTNET_ROOT:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
[ -x "$MONO/dotnet" ] || { echo "SKIPPED: gc-suspend: host Mono not built (tools/build-host-mono.sh)"; exit 0; }
[ "$(nproc)" -ge 2 ] || { echo "SKIPPED: gc-suspend: needs at least 2 CPUs"; exit 0; }
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
cp "$HERE"/GcSuspend/* "$T/"
dotnet build "$T/GcSuspend.csproj" -c Release -o "$T/bin" -nologo -v q >"$T/build.log" 2>&1 || { cat "$T/build.log"; exit 1; }
for collectors in 2 4 8; do
  DOTNET_ROOT="$MONO" timeout -s KILL 30 "$MONO/dotnet" "$T/bin/GcSuspend.dll" 5 "$collectors" \
    || { echo "FAIL: gc-suspend: hung or crashed with $collectors collecting threads"; exit 1; }
done
echo "PASS: gc-suspend"
