#!/usr/bin/env bash
# Generates the Il2Cpp interop assemblies for the authorized NeonDrop fixture on the host build of the device runtime,
# with the generator DLLs that go into the APK. Covers metadata v39, output completeness, method addresses and release of both models.
# It does not cover Android (asset access, storage, assembly resolution inside MelonLoader): see tools/device/.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(cd "$HERE/../../.." && pwd)"
: "${DOTNET_ROOT:=$HOME/.dotnet}"
export DOTNET_ROOT PATH="$DOTNET_ROOT:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
APK="$ROOT/.build/apk/fixture/NeonDrop.apk"; MONO="$ROOT/.build/host-mono"
GEN="$ROOT/Output/Release/MelonLoader/Dependencies/Il2CppAssemblyGenerator"
[ -f "$APK" ] || { echo "SKIPPED: assembly-generation: fixture $APK missing (tools/apk/build-test-apk.sh fetches it)"; exit 0; }
[ -x "$MONO/dotnet" ] || { echo "SKIPPED: assembly-generation: host Mono not built (tools/build-host-mono.sh)"; exit 0; }
[ -f "$GEN/Cpp2IL.Core.dll" ] || { echo "assembly-generation: $GEN missing; run tools/build.sh first" >&2; exit 1; }
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
unzip -q -j "$APK" lib/arm64-v8a/libil2cpp.so assets/bin/Data/Managed/Metadata/global-metadata.dat -d "$T"
dotnet build "$HERE/GenHarness" -c Release -o "$T/bin" -p:GeneratorDir="$GEN" -nologo -v q >"$T/build.log" 2>&1 \
  || { cat "$T/build.log"; exit 1; }
echo "-- assembly-generation: Mono $(ls "$MONO/shared/Microsoft.NETCore.App") (host build of the device runtime)"
DOTNET_ROOT="$MONO" "$MONO/dotnet" "$T/bin/GenHarness.dll" "$T/libil2cpp.so" "$T/global-metadata.dat" 6000.4.2f1 "$T/out"
