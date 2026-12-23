#!/usr/bin/env bash
# Build the optional Capstone shared library for Android arm64-v8a with 16 KB page alignment.
# Self-contained for this repo: output defaults to ROOT/.build/capstone/libcapstone.so.
#
# Usage: tools/build-capstone.sh [tag] [out-file-or-dir]
#   tag            Capstone git tag (default: 4.0.2, the version Gee.External.Capstone 2.3.2 targets)
#   out-file-or-dir default: ROOT/.build/capstone/libcapstone.so
#                    (a directory gets libcapstone.so inside it)
#
# Env: ANDROID_NDK_HOME (required; should point to a recent NDK, r28+)
# Needs: cmake, ninja, git, network access to github.com on first clone.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
TAG="${1:-4.0.2}"
OUT_ARG="${2:-$ROOT/.build/capstone/libcapstone.so}"
REPO="https://github.com/capstone-engine/capstone.git"

if [ "${OUT_ARG##*.}" = "so" ]; then
  OUT="$OUT_ARG"
else
  OUT="${OUT_ARG%/}/libcapstone.so"
fi

NDK="${ANDROID_NDK_HOME:-}"
: "${NDK:?set ANDROID_NDK_HOME to an Android NDK r28+ install}"

WORK="$ROOT/.build"
SRC="$WORK/capstone-src"
BUILD="$WORK/capstone-build/$TAG"

if [ ! -d "$SRC/.git" ]; then
  mkdir -p "$WORK"
  git clone -q --depth 1 --branch "$TAG" "$REPO" "$SRC"
fi

# Capstone 4.x and 5.x use different CMake option names for the shared build.
if [[ "$TAG" == 4.* ]]; then
  OPTIONS=(
    -DCAPSTONE_BUILD_SHARED=ON
    -DCAPSTONE_BUILD_STATIC=OFF
    -DCAPSTONE_BUILD_STATIC_RUNTIME=OFF
    -DCAPSTONE_BUILD_TESTS=OFF
    -DCAPSTONE_BUILD_CSTOOL=OFF
  )
else
  OPTIONS=(
    -DBUILD_SHARED_LIBS=ON
    -DBUILD_STATIC_LIBS=OFF
    -DCAPSTONE_BUILD_TESTS=OFF
    -DCAPSTONE_BUILD_CSTOOL=OFF
    -DCAPSTONE_BUILD_CSTEST=OFF
  )
fi

cmake -S "$SRC" -B "$BUILD" -G Ninja \
  -DCMAKE_TOOLCHAIN_FILE="$NDK/build/cmake/android.toolchain.cmake" \
  -DANDROID_ABI=arm64-v8a -DANDROID_PLATFORM=android-21 \
  -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_SHARED_LINKER_FLAGS="-Wl,-z,max-page-size=16384 -Wl,-z,common-page-size=16384" \
  "${OPTIONS[@]}"
cmake --build "$BUILD" -j"$(nproc 2>/dev/null || echo 4)"

mkdir -p "$(dirname "$OUT")"
"$NDK/toolchains/llvm/prebuilt/linux-x86_64/bin/llvm-strip" --strip-unneeded \
  -o "$OUT" "$BUILD/libcapstone.so"

echo "built $OUT (Capstone $TAG)"
bash "$ROOT/tools/verify-android-elf.sh" "$OUT"
