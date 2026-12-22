#!/usr/bin/env bash
# Builds Output/NeonDrop-smoke-test-<name>.zip: one APK, test mods, script, instructions, checksums.
# Usage: tools/device/make-smoke-package.sh PATCHED.apk LOADER_PACKAGE_DIR NAME
# Build the fixtures first: GAME_REFS=... Compat/fixtures/build.sh. Private: do not publish the zip.
set -euo pipefail
[ $# = 3 ] && [ -f "$1" ] && [ -d "$2/Examples" ] || { sed -n 2,4p "$0" >&2; exit 2; }
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"; FIX="$ROOT/.build/fixtures-bin/mods"; N="NeonDrop-smoke-test-$3"
W="$ROOT/.build/smoke"; rm -rf "$W"; P="$W/$N"; mkdir -p "$P/mods"
"$ROOT/tools/apk/sign-test-apk.sh" "$1" "$P/NeonDrop.apk"
cp "$2/Examples/LemonDiagnostics.dll" "$FIX"/{ADependent,AMissingLibrary,AOtherGame,FixtureHelper,FixtureStructs,FixtureComponents}.dll "$P/mods/"
cp "$ROOT"/tools/device/{smoke-test.sh,smoke-test.cmd,export-logs.sh} "$P/"
cp "$ROOT/SMOKE_TEST.md" "$P/README.md"; cp "$ROOT/LICENSE.md" "$ROOT/NOTICE.txt" "$P/"
(cd "$P" && find . -type f ! -name SHA256SUMS | sort | sed 's|^\./||' | xargs sha256sum > SHA256SUMS)
rm -f "$ROOT/Output/$N.zip"; (cd "$W" && zip -qr -X "$ROOT/Output/$N.zip" "$N"); (cd "$ROOT/Output" && sha256sum "$N.zip")
