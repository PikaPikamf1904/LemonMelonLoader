#!/usr/bin/env bash
# Builds libdobby.so (Dobby, Apache-2.0) for arm64-v8a with 16 KB page alignment.
#
# libBootstrap.so links against the prebuilt libdobby.so shipped inside the dobby-sys crate, but that prebuilt
# is 4 KB-aligned, so it can't be loaded on 16 KB-page devices. This script rebuilds the same Dobby commit
# (the prebuilt's version string is "Dobby-20230329-b0176de"), producing identical exports, and places the result
# next to libBootstrap.so for packaging.
#
# Usage: tools/build-dobby.sh [output-dir]   (default: jniLibs/arm64-v8a)
# Needs: ANDROID_NDK_HOME (r28+ recommended), cmake, ninja, git, network access to github.com on first run.
set -euo pipefail

DOBBY_REPO="https://github.com/jmpews/Dobby.git"
DOBBY_COMMIT="b0176de"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="${1:-$ROOT/jniLibs/arm64-v8a}"
WORK="$ROOT/.build/dobby"
: "${ANDROID_NDK_HOME:?set ANDROID_NDK_HOME}"

if [ ! -d "$WORK/src/.git" ]; then
  mkdir -p "$WORK"
  git clone -q "$DOBBY_REPO" "$WORK/src"
fi
git -C "$WORK/src" checkout -q "$DOBBY_COMMIT"

cmake -S "$WORK/src" -B "$WORK/build-arm64" -G Ninja \
  -DCMAKE_TOOLCHAIN_FILE="$ANDROID_NDK_HOME/build/cmake/android.toolchain.cmake" \
  -DANDROID_ABI=arm64-v8a -DANDROID_PLATFORM=android-21 \
  -DCMAKE_SHARED_LINKER_FLAGS="-Wl,-z,max-page-size=16384" \
  -DCMAKE_BUILD_TYPE=Release -DDOBBY_GENERATE_SHARED=ON -DDOBBY_DEBUG=OFF >/dev/null
# Only the library target: the SymbolResolver Mach-O helper targets need macOS headers.
cmake --build "$WORK/build-arm64" --target dobby

mkdir -p "$OUT"
"$ANDROID_NDK_HOME/toolchains/llvm/prebuilt/linux-x86_64/bin/llvm-strip" --strip-unneeded \
  -o "$OUT/libdobby.so" "$WORK/build-arm64/libdobby.so"
echo "built $OUT/libdobby.so (Dobby $DOBBY_COMMIT)"
