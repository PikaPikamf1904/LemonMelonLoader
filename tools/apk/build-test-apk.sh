#!/usr/bin/env bash
# Build a patched, signed NeonDrop (MIT) test APK carrying this repo's LemonLoader package, then verify it.
# Usage: tools/apk/build-test-apk.sh [PACKAGE_DIR]   (default: newest Output/Package/lemonloader-android-dev-*/)
# Output: Output/NeonDrop-patched.apk (private test artifact; do not publish without the owner's approval).
#
# The patcher is LemonLoader/MelonLoaderInstaller (GPL-3.0). It is cloned at a pinned commit into .build/ and is
# never committed or redistributed here. It signs with a new certificate each run; sign-test-apk.sh then replaces
# that signature, so builds from the same checkout can be installed over each other.
# Uses only public downloads; no accounts or credentials.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(cd "$HERE/../.." && pwd)"; cd "$ROOT"
: "${DOTNET_ROOT:=$HOME/.dotnet}"; export DOTNET_ROOT PATH="$DOTNET_ROOT:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
PKGID=com.mycompany.neondrop; UNITY=6000.4.2f1; UNITY_DEPS_TAG=6000.4.2
INSTALLER_COMMIT=ac443fc; UNITY_LIB_SHA=0102fb7725d672238f95dfd0a90e502f2d5ab590fb36e504fc289ed3c1a03adf
# Newest package by modification time (names embed commit hashes, which do not sort by age).
PKGDIR="${1:-$(ls -dt Output/Package/lemonloader-android-dev-*/ 2>/dev/null | head -1)}"; PKGDIR="${PKGDIR%/}"
[ -f "$PKGDIR/installer-data/lemon-data.zip" ] || { echo "no package at '$PKGDIR' (run tools/package.sh first)" >&2; exit 2; }
tools/verify-package.sh "$PKGDIR" >/dev/null || { echo "package does not verify" >&2; exit 1; }
HEAD_SHA="$(git rev-parse --short HEAD 2>/dev/null || echo unknown)"
case "$PKGDIR" in *"+$HEAD_SHA"*) ;; *) echo "WARNING: package '$PKGDIR' was not built from the current commit ($HEAD_SHA)" >&2 ;; esac

W=.build/apk; rm -rf "$W/job"; mkdir -p "$W/job/in" "$W/udeps/arm64-v8a"
tools/fixtures/fetch-fixture.sh "$W/fixture"            # SHA-256 + content checks
cp "$W/fixture/NeonDrop.apk" "$W/job/in/target.apk"; cp "$PKGDIR/installer-data/lemon-data.zip" "$W/job/in/"

# The installer always writes a libunity.so over the game's: it downloads one (its download step disables TLS
# certificate validation) unless it is given a local "Unity dependencies" zip. We give it a zip holding the game's
# OWN libunity.so, so the engine library stays byte-identical. The UnityDependencies build is the full engine of the
# same Unity version, while NeonDrop ships an engine-code-stripped libunity.so; with the full one the engine
# initialized AdaptivePerformance, whose managed side the game had stripped, logged "Unable to find method
# AutoInitializeAdaptivePerformanceManaged", called il2cpp_method_get_param_count(NULL) and crashed (device round 5).
# Set LEMON_TEST_UNITY_DEPS_LIBUNITY=1 only to reproduce that old behaviour; verify-apk.sh then fails on purpose.
rm -rf "$W/udeps"; mkdir -p "$W/udeps/arm64-v8a"; LIB="$W/udeps/arm64-v8a/libunity.so"
if [ "${LEMON_TEST_UNITY_DEPS_LIBUNITY:-0}" = 1 ]; then
  curl -fsSL -o "$LIB" "https://github.com/LavaGang/MelonLoader.UnityDependencies/releases/download/$UNITY_DEPS_TAG/libunity.so.arm64-v8a"
  [ "$(sha256sum "$LIB" | cut -d' ' -f1)" = "$UNITY_LIB_SHA" ] || { echo "libunity hash mismatch" >&2; exit 1; }
else
  unzip -p "$W/fixture/NeonDrop.apk" lib/arm64-v8a/libunity.so > "$LIB"
  [ -s "$LIB" ] || { echo "fixture has no lib/arm64-v8a/libunity.so" >&2; exit 1; }
fi
(cd "$W/udeps" && rm -f ../job/in/unity-deps.zip && zip -qr "../job/in/unity-deps.zip" arm64-v8a)

if [ ! -d "$W/installer/.git" ]; then git clone -q https://github.com/LemonLoader/MelonLoaderInstaller.git "$W/installer"; fi
git -C "$W/installer" checkout -q "$INSTALLER_COMMIT"
dotnet build "$HERE/PatchDriver" -c Release -p:InstallerDir="$ROOT/$W/installer" -o "$W/driver" >/dev/null
dotnet "$W/driver/PatchDriver.dll" "$ROOT/$W/job" "$PKGID" "$UNITY" | tail -8

mkdir -p Output; tools/apk/sign-test-apk.sh "$W/job/out/base.apk" Output/NeonDrop-patched.apk
tools/apk/verify-apk.sh Output/NeonDrop-patched.apk "$PKGDIR" "$PKGID" "$W/fixture/NeonDrop.apk"
