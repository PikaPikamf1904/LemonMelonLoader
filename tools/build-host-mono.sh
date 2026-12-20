#!/usr/bin/env bash
# Builds the .NET 10 Mono runtime (libcoreclr.so = Mono, System.Private.CoreLib) for linux-x64 from the same patched
# dotnet/runtime tree tools/build-runtime.sh uses for Android, and assembles a host dotnet root in .build/host-mono:
# the host's Microsoft.NETCore.App/<ver> with libcoreclr.so and System.Private.CoreLib.dll replaced by the Mono build.
# This lets Runtime/tests/mono-harmony run Harmony/MonoMod on the device's runtime flavour without a device. The
# managed emit surface of this CoreLib matches the device's arm64 one; native code (JIT backend, Dobby) differs.
# Needs: tools/build-runtime.sh run once (source tree), the same runtime version installed in DOTNET_ROOT, cmake,
# ninja, clang/gcc. Takes a few minutes.
set -euo pipefail
VERSION="${DOTNET_RUNTIME_VERSION:-10.0.16}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SRC="$ROOT/.build/runtime-$VERSION/src"
: "${DOTNET_ROOT:=$HOME/.dotnet}"
[ -x "$SRC/build.sh" ] || { echo "no runtime source at $SRC; run tools/build-runtime.sh first" >&2; exit 1; }
FX="$DOTNET_ROOT/shared/Microsoft.NETCore.App/$VERSION"
[ -d "$FX" ] || { echo "host runtime $VERSION not installed in $DOTNET_ROOT" >&2; exit 1; }
(cd "$SRC" && env -u DOTNET_ROOT ./build.sh mono.runtime+mono.corelib -os linux -arch x64 -c Release)
BIN="$SRC/artifacts/bin/mono/linux.x64.Release"
OUT="$ROOT/.build/host-mono"
rm -rf "$OUT"; mkdir -p "$OUT/shared/Microsoft.NETCore.App"
cp -a "$DOTNET_ROOT/dotnet" "$DOTNET_ROOT/host" "$OUT/"
cp -a "$FX" "$OUT/shared/Microsoft.NETCore.App/"
cp "$BIN/libcoreclr.so" "$BIN/System.Private.CoreLib.dll" "$OUT/shared/Microsoft.NETCore.App/$VERSION/"
echo "host Mono root: $OUT"
