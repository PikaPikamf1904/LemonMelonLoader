#!/usr/bin/env bash
# Runs the Harmony/MonoMod harnesses on host CoreCLR 8 and, when tools/build-host-mono.sh has been run, on a host
# build of the same .NET 10 Mono runtime the device uses (.build/host-mono). Needs tools/build.sh output.
# A missing runtime is reported as SKIPPED, never as passed.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../../.." && pwd)"
HERE="$ROOT/Runtime/tests/mono-harmony"
: "${DOTNET_ROOT:=$HOME/.dotnet}"
export DOTNET_ROOT PATH="$DOTNET_ROOT:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
LEMON_OUT="$ROOT/Output/Release/MelonLoader/net8"
[ -f "$LEMON_OUT/MelonLoader.dll" ] || { echo "mono-harmony: $LEMON_OUT/MelonLoader.dll missing; run tools/build.sh first" >&2; exit 1; }
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
for p in EmitHarness FixHarness Il2CppmscorlibStub; do
  dotnet build "$HERE/$p" -c Release -o "$T/$p" -p:LemonOut="$LEMON_OUT" -nologo -v q >"$T/$p.build.log" 2>&1 \
    || { cat "$T/$p.build.log"; exit 1; }
done
cc -shared -fPIC -o "$T/Il2CppmscorlibStub/libil2cpp.so" "$HERE/libil2cpp-stub.c"

run() { # label, then the command prefix that starts a managed app
  local label="$1"; shift
  echo "-- $label: EmitHarness"
  "$@" "$T/EmitHarness/EmitHarness.dll" | grep -v "^     "
  echo "-- $label: FixHarness"
  FIXHARNESS_STUB_DIR="$T/Il2CppmscorlibStub" "$@" "$T/FixHarness/FixHarness.dll" 2>&1 >/dev/null | grep -v "^  patched"
}

if ls "$DOTNET_ROOT/shared/Microsoft.NETCore.App" | grep -q '^8\.'; then
  run "CoreCLR 8" env DOTNET_ROLL_FORWARD=Minor dotnet
else
  echo "SKIPPED: no .NET 8 runtime in $DOTNET_ROOT (CoreCLR run not counted as passed)"
fi
MONO="$ROOT/.build/host-mono"
if [ -x "$MONO/dotnet" ]; then
  run "Mono $(ls "$MONO/shared/Microsoft.NETCore.App") (host build of the device runtime)" env DOTNET_ROOT="$MONO" "$MONO/dotnet"
else
  echo "SKIPPED: host Mono not built (tools/build-host-mono.sh); Mono run not counted as passed"
fi
echo "mono-harmony: done"
