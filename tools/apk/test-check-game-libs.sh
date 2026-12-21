#!/usr/bin/env bash
# Regression test for tools/apk/check-game-libs.py with synthetic APK zips (no real game data).
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"; CHK="$ROOT/tools/apk/check-game-libs.py"
pass=0; fail=0; ok(){ echo "ok: $1"; pass=$((pass+1)); }; bad(){ echo "FAIL: $1"; fail=$((fail+1)); }
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
mk() { # mk NAME libunity-content libmain-content [extra]
  local d="$T/$1"; mkdir -p "$d/lib/arm64-v8a"
  printf '%s' "$2" > "$d/lib/arm64-v8a/libunity.so"; printf '%s' "$3" > "$d/lib/arm64-v8a/libmain.so"
  printf 'il2cpp' > "$d/lib/arm64-v8a/libil2cpp.so"; [ -n "${4:-}" ] && printf 'x' > "$d/lib/arm64-v8a/$4"
  (cd "$d" && zip -qr "../$1.apk" lib)
}
mk orig game-unity game-main
mk same game-unity lemon-main libBootstrap.so
mk swapped udeps-unity lemon-main
mkdir -p "$T/gone/lib/arm64-v8a" && printf 'x' > "$T/gone/lib/arm64-v8a/libmain.so" && (cd "$T/gone" && zip -qr ../gone.apk lib)
out="$(python3 -I "$CHK" "$T/orig.apk" "$T/same.apk")" && grep -q "unchanged: 2/2" <<<"$out" \
  && ok "libmain replaced, loader libs added: passes" || bad "same: $out"
if out="$(python3 -I "$CHK" "$T/orig.apk" "$T/swapped.apk")"; then bad "swapped libunity not detected"; else
  grep -q "CHANGED lib/arm64-v8a/libunity.so: replaced" <<<"$out" && ok "swapped libunity.so fails" || bad "swapped: $out"; fi
if out="$(python3 -I "$CHK" "$T/orig.apk" "$T/gone.apk")"; then bad "missing libs not detected"; else
  grep -q "libil2cpp.so: missing" <<<"$out" && ok "missing game library fails" || bad "gone: $out"; fi
python3 -I "$CHK" "$T/orig.apk" "$T/swapped.apk" --replaceable libunity.so >/dev/null && ok "--replaceable allows a name" \
  || bad "--replaceable"
rc=0; python3 -I "$CHK" "$T/orig.apk" 2>/dev/null || rc=$?; [ "$rc" = 2 ] && ok "usage error exits 2" || bad "usage rc=$rc"
echo "passed=$pass failed=$fail"; [ "$fail" = 0 ]
