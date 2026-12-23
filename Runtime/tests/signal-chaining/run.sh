#!/usr/bin/env bash
# Host test: Mono signal chaining (see chain-test.c). Needs .build/host-mono (tools/build-host-mono.sh); without it the
# test reports SKIPPED, never passed.
set -uo pipefail
ROOT="$(cd "$(dirname "$0")/../../.." && pwd)"; HERE="$ROOT/Runtime/tests/signal-chaining"
FW="$(ls -d "$ROOT"/.build/host-mono/shared/Microsoft.NETCore.App/*/ 2>/dev/null | head -1)"; FW="${FW%/}"
if [ -z "$FW" ] || [ ! -f "$FW/libcoreclr.so" ]; then echo "SKIPPED: no host Mono in .build/host-mono"; exit 0; fi
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
cc -O0 -o "$T/chain-test" "$HERE/chain-test.c" -ldl || exit 1
pass=0; fail=0; ok(){ echo "ok: $1"; pass=$((pass+1)); }; bad(){ echo "FAIL: $1"; fail=$((fail+1)); }
out="$("$T/chain-test" "$FW/libcoreclr.so" "$FW" chain 2>&1)"; rc=$?
[ $rc = 42 ] && grep -q CHAINED <<<"$out" && ok "with chaining, a native SIGSEGV reaches the previous handler" \
  || bad "chain rc=$rc: $(tail -5 <<<"$out")"
out="$("$T/chain-test" "$FW/libcoreclr.so" "$FW" nochain 2>&1)"; rc=$?
[ $rc != 42 ] && ! grep -q CHAINED <<<"$out" && grep -q "Native Crash Reporting" <<<"$out" \
  && ok "without chaining, Mono swallows it (rc=$rc, previous handler never runs)" || bad "nochain rc=$rc: $(tail -5 <<<"$out")"
echo "passed=$pass failed=$fail"; [ "$fail" = 0 ]
