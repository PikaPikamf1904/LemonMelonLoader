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

echo "-- assembly-generation: tools/pregenerate"
mkdir "$T/package"; ln -s "$ROOT/Output/Release/MelonLoader" "$T/package/MelonLoader"
"$ROOT/tools/pregenerate/run.sh" --offline --package "$T/package" "$T/pre" "$APK" >"$T/pre.log" 2>&1 || { tail -20 "$T/pre.log"; exit 1; }
tail -1 "$T/pre.log"
diff <(cd "$T/out/interop" && ls) <(cd "$T/pre/MelonLoader/Il2CppAssemblies" && ls) && echo "ok: the same files as on the device runtime"
# Not a game, a missing split APK, altered metadata: refused with a reason.
mkdir -p "$T/x/lib/arm64-v8a" "$T/x/assets/bin/Data/Managed/Metadata"; echo x >"$T/x/lib/arm64-v8a/libil2cpp.so"; (cd "$T/x" && zip -qr ../no-metadata.apk .)
head -c 64 /dev/zero >"$T/x/assets/bin/Data/Managed/Metadata/global-metadata.dat"; (cd "$T/x" && zip -qr ../altered.apk .)
for bad in "no-metadata:a split APK may be missing" "altered:encrypted or altered"; do
  ! "$ROOT/tools/pregenerate/run.sh" --offline --package "$T/package" "$T/bad" "$T/${bad%%:*}.apk" >"$T/bad.log" 2>&1 && grep -q "${bad#*:}" "$T/bad.log" \
    && [ ! -e "$T/bad" ] && echo "ok: refused: ${bad#*:}" || { echo "FAIL: $bad"; cat "$T/bad.log"; exit 1; }
done
