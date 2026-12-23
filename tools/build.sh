#!/usr/bin/env bash
# Reproducible Linux build of LemonLoader: Android ARM64 native libs + managed assemblies.
# Usage: tools/build.sh [Release|Debug]   (env: ANDROID_NDK_HOME, DOTNET_ROOT)
set -euo pipefail
CONFIG="${1:-Release}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"

: "${DOTNET_ROOT:=$HOME/.dotnet}"
export DOTNET_ROOT PATH="$DOTNET_ROOT:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
: "${ANDROID_NDK_HOME:?Set ANDROID_NDK_HOME to an NDK r28+ install (16 KB page alignment by default)}"
export ANDROID_NDK_HOME

echo "== submodules"
git submodule update --init --recursive
"$ROOT/tools/apply-submodule-patches.sh"

echo "== MonoMod ($CONFIG)"
# Run from inside External/MonoMod so its global.json selects SDK 8.0.301. Invoked from the repo root,
# dotnet picks the newest SDK instead, and the vendored iced project then fails with CS0121 (duplicate
# nullable polyfill attributes).
(
  cd External/MonoMod
  for p in RuntimeDetour Patcher; do
    dotnet build "src/MonoMod.$p/MonoMod.$p.csproj" -c "$CONFIG"
  done
)

echo "== managed projects"
for p in \
  MelonLoader/MelonLoader.csproj \
  MelonLoader.NativeHost/MelonLoader.NativeHost.csproj \
  Dependencies/SupportModules/Il2Cpp/Il2Cpp.csproj \
  Dependencies/Il2CppAssemblyGenerator/Il2CppAssemblyGenerator.csproj \
  Performance/MelonLoader.Performance/MelonLoader.Performance.csproj \
  Performance/Examples/PerformanceMonitorMod/PerformanceMonitorMod.csproj \
  Performance/Examples/LemonDiagnostics/LemonDiagnostics.csproj ; do
  dotnet build "$p" -c "$CONFIG" -p:SolutionDir="$ROOT/"
done

echo "== native arm64-v8a"
CARGO_FLAGS=()
[ "$CONFIG" = "Release" ] && CARGO_FLAGS+=(--release)
cargo ndk -t arm64-v8a -o ./jniLibs build "${CARGO_FLAGS[@]}"

"$ROOT/tools/build-dobby.sh" "$ROOT/jniLibs/arm64-v8a"
"$ROOT/tools/verify-android-elf.sh" jniLibs/arm64-v8a/*.so
"$ROOT/tools/check-so-deps.sh" jniLibs/arm64-v8a/*.so
echo "== done: Output/$CONFIG and jniLibs/arm64-v8a"
