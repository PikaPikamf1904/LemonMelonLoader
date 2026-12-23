#!/usr/bin/env bash
# Tests the one-step installer with NeonDrop (MIT test game), as one APK and split as Google Play does, and a stand-in
# for the device. The APKs, their signatures and the prepared files are real; nothing runs on Android.
# Usage: tools/install/test.sh [LOADER_PACKAGE_DIR]   (default: newest). OFFLINE= also downloads the Unity libraries.
set -u
HERE="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(cd "$HERE/../.." && pwd)"; cd "$ROOT"
unset JAVA_TOOL_OPTIONS _JAVA_OPTIONS
: "${DOTNET_ROOT:=$HOME/.dotnet}"; export DOTNET_ROOT PATH="$DOTNET_ROOT:$PATH" DOTNET_NOLOGO=1
PKG="${1:-$(ls -dt Output/Package/lemonloader-android-dev-*/ 2>/dev/null | head -1)}"; GAME="$ROOT/.build/apk/fixture/NeonDrop.apk"; FIX="$ROOT/.build/fixtures-bin/mods"
[ -f "$GAME" ] && [ -f "$FIX/ADependent.dll" ] && [ -d "$PKG" ] || { echo "SKIPPED: needs a package, tools/fixtures/fetch-fixture.sh and Compat/fixtures/build.sh" >&2; exit 0; }
T="$(mktemp -d "$ROOT/.build/install-test.XXXX")"; trap 'rm -rf "$T"' EXIT
fail=0; check() { if eval "$2" >/dev/null 2>&1; then echo "ok: $1"; else echo "FAIL: $1"; fail=1; tail -5 "$T/out.txt"; fi; }
mkdir "$T/mods"; cp "$FIX"/{ADependent,FixtureHelper,AMissingLibrary}.dll "$T/mods/"
tools/install/build.sh "${PKG%/}" --rid linux-x64 --mods "$T/mods" --out "$T/kit" > "$T/build.txt" 2>&1 || { cat "$T/build.txt"; exit 1; }
K="$T/kit"; mv "$K"/more-mods/* "$K/mods/"
export ADB="$HERE/test/adb" INSTALLER_TEST_PACE=0 XDG_DATA_HOME="$T/user" FAKE="$T/device"
new_device() { rm -rf "$FAKE"; mkdir -p "$FAKE/sdcard" "$FAKE/apks"; }
run() { "$K/app/Installer" "$1" --game com.mycompany.neondrop --yes ${OFFLINE---offline} > "$T/out.txt" 2>&1; }
D="$FAKE/sdcard/MelonLoader/com.mycompany.neondrop"
. tools/apk/apksig.sh; mkdir -p "$T/apksig"; javac -cp "$JAR" -d "$T/apksig" tools/apk/Verify.java 2>/dev/null
signed() { java -cp "$JAR:$T/apksig" Verify "$1" 28 2>/dev/null; } # Android 9, the oldest the installer accepts

new_device; run install; check "no game: says so" '[ $? = 1 ]; grep -q "no game found" "$T/out.txt"'
cp "$GAME" "$K/game/"
echo '- one APK'
run install; code=$?; check "installs and starts" '[ $code = 0 ] && grep -q "running with its mods" "$T/out.txt"'
cp "$K/work/patched/base.apk" "$T/first.apk"; signed "$T/first.apk" > "$T/sig1"
check "whole APK check (signature, payload, game libraries unchanged)" 'tools/apk/verify-apk.sh "$T/first.apk" "${PKG%/}" com.mycompany.neondrop "$GAME"'
check "the prepared files and the usable mods are on the device" '[ -f "$D/MelonLoader/Il2CppAssemblies/Assembly-CSharp.dll" ] && [ -f "$D/MelonLoader/Dependencies/Il2CppAssemblyGenerator/Config.cfg" ] && [ -f "$D/Mods/ADependent.dll" ]'
check "a mod that cannot load is left out" 'grep -q "AMissingLibrary.dll: left out" "$T/out.txt" && [ ! -e "$D/Mods/AMissingLibrary.dll" ]'
check "nothing is uninstalled, and only storage access is granted" '! grep -q "uninstall\|RECORD_AUDIO\|pm clear" "$FAKE/calls"'
mkdir -p "$D/UserData"; echo mine > "$D/UserData/settings"; run install; code=$?
check "second run: reuses the files and keeps the settings" '[ $code = 0 ] && grep -q "prepared by the last run" "$T/out.txt" && [ -f "$D/UserData/settings" ]'
echo '- crashes'
echo ADependent.dll > "$FAKE/crash-with"; run install; code=$?
check "a crashing mod: logs saved, game left without mods" '[ $code = 1 ] && grep -q "starts with no mods" "$T/out.txt" && [ -f "$D/Mods-disabled/ADependent.dll" ] && ls "$K"/crash-*.zip'
check "the saved logs" 'unzip -l "$(ls "$K"/crash-*.zip | head -1)" | grep -c "Latest.log\|logcat.txt\|exit-info.txt\|device.txt\|installer.log" | grep -qx 5'
echo loader > "$FAKE/crash-with"; run install; code=$?; check "a loader that does not start is reported as that" '[ $code = 1 ] && grep -q "does not start with the loader" "$T/out.txt"'
mkdir -p "$D/CrashReports"; echo x > "$D/CrashReports/crash-1.txt"; run export-logs; code=$?; check "export-logs" '[ $code = 0 ] && unzip -l "$K"/logs-*.zip | grep -q CrashReports/crash-1.txt'
echo '- split app, copied from the device'
CORE="$ROOT/.build/apk/installer"; dotnet build tools/install/test/SplitApp -c Release -p:InstallerDir="$CORE" -o "$T/split" -v q > "$T/build.txt" 2>&1 || { tail -5 "$T/build.txt"; fail=1; }
new_device; dotnet "$T/split/SplitApp.dll" "$GAME" "$FAKE/apks"; rm "$K"/game/*; touch "$FAKE/original"
run install; code=$?; check "copies the game, then waits for the user to remove the original" '[ $code = 1 ] && [ "$(ls "$K/game" | wc -l)" = 2 ] && grep -q "uninstall it on the device yourself" "$T/out.txt" && ! grep -q "^install" "$FAKE/calls"'
rm "$FAKE/original"; run install; code=$?; check "then installs all files together" '[ $code = 0 ] && grep -q "^install-multiple -r .*base.apk.*split_config\|^install-multiple -r .*split_config.*base.apk" "$FAKE/calls"'
L="$K/work/patched/split_config.arm64_v8a.apk"; signed "$K/work/patched/base.apk" > "$T/sig2"; signed "$L" > "$T/sig3"
check "both files verify and have the same key as the first install" 'grep -q verified=true "$T/sig2" && grep -q verified=true "$T/sig3" && [ "$(grep signer= "$T/sig1")" = "$(grep signer= "$T/sig2")" ] && [ "$(grep signer= "$T/sig2")" = "$(grep signer= "$T/sig3")" ] && grep -q signer= "$T/sig1"'
check "the loader is in the right file, the game libraries are unchanged" 'unzip -l "$L" | grep -q lib/arm64-v8a/libBootstrap.so && unzip -l "$K/work/patched/base.apk" | grep -q assets/MelonLoader/ && python3 -I tools/apk/check-game-libs.py "$FAKE/apks/split_config.arm64_v8a.apk" "$L"'
echo '- refusals'
rm "$K/game/split_config.arm64_v8a.apk"; run install; check "a missing split" 'grep -q "STOPPED.*libil2cpp" "$T/out.txt"'
rm "$K"/game/*; cp "$GAME" "$K/game/g.apk"; mkdir -p "$T/lib/arm64-v8a"; echo x > "$T/lib/arm64-v8a/libpairipcore.so"; (cd "$T" && zip -q "$K/game/g.apk" lib/arm64-v8a/libpairipcore.so)
: > "$FAKE/calls"; run install; check "a protected copy" 'grep -q "STOPPED.*protection" "$T/out.txt" && ! grep -q "^install" "$FAKE/calls"'
cp "$T/first.apk" "$K/game/g.apk"; run install; check "a copy that already has the loader" 'grep -q "already contains a loader" "$T/out.txt"'
cp "$GAME" "$K/game/g.apk"; "$K/app/Installer" install --yes > "$T/out.txt" 2>&1; check "another game" 'grep -q "is com.mycompany.neondrop, not com.ninjakiwi.bloonstd6" "$T/out.txt"'
[ $fail = 0 ] && echo "INSTALLER: PASS" || { echo "INSTALLER: FAIL"; exit 1; }
