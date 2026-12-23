#!/usr/bin/env bash
# Builds the LemonLoader-patched .NET 10 Mono runtime for Android arm64 and assembles a `dotnet/` folder in the
# layout the bootstrap loads from /data/data/<package>/dotnet:
#
#   dotnet/host/fxr/<ver>/libhostfxr.so
#   dotnet/shared/Microsoft.NETCore.App/<ver>/{Microsoft.NETCore.App.deps.json, Microsoft.NETCore.App.runtimeconfig.json,
#                                              libcoreclr.so, System.Private.CoreLib.dll, *.dll, lib*.so}
#
# Everything comes from the stock Microsoft.NETCore.App.Runtime.linux-bionic-arm64 pack (nuget.org), except
# libcoreclr.so and libhostpolicy.so, which are rebuilt from dotnet/runtime with Runtime/patches applied:
#   0001  Mono thread-suspend signal multiplexing with IL2CPP (LemonLoader)
#   0002  hostpolicy: HOST_RUNTIME_CONTRACT buffer one character short (truncated tagged pointers on Android)
#   0003  Mono: ignore an implausible HOST_RUNTIME_CONTRACT value instead of dereferencing it
#   0004  Mono: count shared suspend signals, so that back-to-back collections cannot lose one (deadlock)
# None of them changes managed code, so the stock System.Private.CoreLib.dll still matches.
#
# Usage: tools/build-runtime.sh [output-dir]      (default: Output/Android/dotnet)
# Needs: ANDROID_NDK_HOME (r28+), git, curl, unzip, cmake, ninja, python3; ~2 GB disk and network on first run.
set -euo pipefail

VERSION="${DOTNET_RUNTIME_VERSION:-10.0.16}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="${1:-$ROOT/Output/Android/dotnet}"
WORK="$ROOT/.build/runtime-$VERSION"
RID=linux-bionic-arm64
: "${ANDROID_NDK_HOME:?set ANDROID_NDK_HOME}"
export ANDROID_NDK_ROOT="$ANDROID_NDK_HOME"

mkdir -p "$WORK"

echo "== dotnet/runtime v$VERSION + Lemon patches"
SRC="$WORK/src"
if [ ! -d "$SRC/.git" ]; then
  GIT_LFS_SKIP_SMUDGE=1 git clone -q --depth 1 --branch "v$VERSION" --filter=blob:none \
    https://github.com/dotnet/runtime "$SRC"
fi
git -C "$SRC" checkout -q -- .
for p in "$ROOT"/Runtime/patches/*.patch; do
  git -C "$SRC" apply "$p"
  echo "applied $(basename "$p")"
done

echo "== build mono.runtime ($RID)"
# The runtime repo selects its own SDK via global.json; a DOTNET_ROOT pointing elsewhere confuses it.
(cd "$SRC" && env -u DOTNET_ROOT ./build.sh mono.runtime -os linux-bionic -arch arm64 -c Release)
CORECLR="$SRC/artifacts/bin/mono/linux.arm64.Release/libcoreclr.so"

echo "== build host.native ($RID)"
(cd "$SRC" && env -u DOTNET_ROOT ./build.sh host.native -os linux-bionic -arch arm64 -c Release)
HOSTPOLICY="$SRC/artifacts/bin/$RID.Release/corehost/libhostpolicy.so"

echo "== stock runtime pack $VERSION"
PACK="$WORK/pack"
if [ ! -d "$PACK/runtimes" ]; then
  id="microsoft.netcore.app.runtime.$RID"
  curl -sSfL -o "$WORK/pack.nupkg" "https://api.nuget.org/v3-flatcontainer/$id/$VERSION/$id.$VERSION.nupkg"
  unzip -q -o "$WORK/pack.nupkg" -d "$PACK"
fi
NATIVE="$PACK/runtimes/$RID/native"
MANAGED="$PACK/runtimes/$RID/lib/net${VERSION%%.*}.0"

echo "== assemble $OUT"
FX="$OUT/shared/Microsoft.NETCore.App/$VERSION"
rm -rf "$OUT"
mkdir -p "$OUT/host/fxr/$VERSION" "$FX"
cp "$NATIVE/libhostfxr.so" "$OUT/host/fxr/$VERSION/"
cp "$MANAGED"/*.dll "$FX/"
# hostfxr ignores a framework version directory that has no Microsoft.NETCore.App.deps.json ("Ignoring FX version
# [x] without .deps.json" -> "It was not possible to find any compatible framework version"), and hostpolicy builds
# the assembly list from it. Both manifests ship in the pack next to the assemblies; copying only *.dll lost them.
for manifest in Microsoft.NETCore.App.deps.json Microsoft.NETCore.App.runtimeconfig.json; do
  [ -f "$MANAGED/$manifest" ] || { echo "runtime pack is missing $manifest" >&2; exit 1; }
  cp "$MANAGED/$manifest" "$FX/"
done
cp "$NATIVE/System.Private.CoreLib.dll" "$FX/"
cp "$NATIVE"/libSystem.*.so "$FX/"
cp "$CORECLR" "$FX/libcoreclr.so"
cp "$HOSTPOLICY" "$FX/libhostpolicy.so"

echo "== verify"
"$ROOT/tools/check-framework-layout.py" "$OUT"
"$ROOT/tools/verify-android-elf.sh" "$OUT/host/fxr/$VERSION"/*.so "$FX"/*.so
"$ROOT/tools/check-so-deps.sh" "$OUT/host/fxr/$VERSION"/*.so "$FX"/*.so
nm="$ANDROID_NDK_HOME/toolchains/llvm/prebuilt/linux-x86_64/bin/llvm-nm"
exports="$("$nm" -D --defined-only "$FX/libcoreclr.so")"   # captured first: grep -q + pipefail = SIGPIPE false negative
for sym in mono_melonloader_set_thread_checker mono_melonloader_thread_suspend_reload; do
  grep -q " $sym\$" <<< "$exports" || { echo "missing export $sym" >&2; exit 1; }
done
# Patch 0002: snprintf must get a 19-byte buffer ("0x" + 16 hex digits + NUL) for the contract pointer.
"$ROOT/tools/check-hostpolicy-contract.py" "$FX/libhostpolicy.so"
echo "built $OUT (runtime $VERSION, patched libcoreclr.so and libhostpolicy.so)"
