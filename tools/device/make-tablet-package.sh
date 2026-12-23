#!/usr/bin/env bash
# Builds Output/NeonDrop-tablet-tests-<name>.zip: two APKs signed with one key, test mods, scripts, instructions, checksums.
# Usage: tools/device/make-tablet-package.sh BASELINE.apk OPTIMIZED.apk LOADER_PACKAGE_DIR NAME
# FixtureHttps/FixtureStructs and the others must be built first (Compat/fixtures/build.sh). Private: do not publish the zip.
set -euo pipefail
[ $# = 4 ] && [ -f "$1" ] && [ -f "$2" ] && [ -d "$3/Examples" ] || { sed -n 2,4p "$0" >&2; exit 2; }
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"; FIX="$ROOT/.build/fixtures-bin/mods"; N="NeonDrop-tablet-tests-$4"
W="$ROOT/.build/tablet"; rm -rf "$W"; P="$W/$N"; mkdir -p "$P/mods"
"$ROOT/tools/apk/sign-test-apk.sh" "$1" "$P/NeonDrop-baseline.apk"
"$ROOT/tools/apk/sign-test-apk.sh" "$2" "$P/NeonDrop-optimized.apk"
cp "$3"/Examples/{PerformanceMonitorMod,MelonLoader.Performance,LemonDiagnostics}.dll "$FIX"/{ADependent,AOtherGame,FixtureHelper,FixtureStructs,FixtureHttps}.dll "$P/mods/"
cp "$ROOT"/tools/device/{run-tablet-tests,emulator-scenario,export-logs}.sh "$ROOT"/tools/perf/{compare-apks.sh,compare-sessions.py} "$P/"
cp "$ROOT/TABLET_TESTING.md" "$P/README.md"; cp "$ROOT/LICENSE.md" "$ROOT/NOTICE.txt" "$P/"
(cd "$P" && find . -type f ! -name SHA256SUMS | sort | sed 's|^\./||' | xargs sha256sum > SHA256SUMS)
rm -f "$ROOT/Output/$N.zip"; (cd "$W" && zip -qr -X "$ROOT/Output/$N.zip" "$N"); (cd "$ROOT/Output" && sha256sum "$N.zip")
