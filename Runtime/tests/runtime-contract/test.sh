#!/usr/bin/env bash
# Checks Runtime/patches/0002 and 0003 on the host: reproduces the truncated HOST_RUNTIME_CONTRACT value from the
# device trace and runs Mono's new pointer check (extracted from patch 0003) against it.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
patches="$here/../../patches"
work="$(mktemp -d)"; trap 'rm -rf "$work"' EXIT

grep -q '^+.*STRING_LENGTH("0xffffffffffffffff") + 1\]' "$patches/0002-hostpolicy-runtime-contract-buffer.patch" \
  || { echo "FAIL patch 0002 does not size the buffer with + 1"; exit 1; }
echo "ok   patch 0002 sizes the buffer with + 1"

# The added helper is the block of '+' lines from its signature to the closing brace.
awk '/^\+static gboolean$/ {grab=1} grab && /^\+/ {print substr($0, 2)} grab && /^\+}$/ {exit}' \
  "$patches/0003-mono-validate-runtime-contract-pointer.patch" > "$work/lemon_helper.inc"
grep -q lemon_is_plausible_contract_pointer "$work/lemon_helper.inc" || { echo "FAIL helper not found in patch 0003"; exit 1; }

${CC:-cc} -std=c11 -Wall -Wextra -Werror -I"$work" -o "$work/test_contract" "$here/test_contract.c"
"$work/test_contract"

# The built binaries, when present (tools/build-runtime.sh): stock hostpolicy must fail the check, ours must pass.
root="$here/../../.."
check="$root/tools/check-hostpolicy-contract.py"
stock="$root/.build/runtime-10.0.16/pack/runtimes/linux-bionic-arm64/native/libhostpolicy.so"
ours="$root/Output/Android/dotnet/shared/Microsoft.NETCore.App/10.0.16/libhostpolicy.so"
if [ -f "$stock" ] && [ -f "$ours" ]; then
  rc=0; python3 -I "$check" "$stock" >/dev/null || rc=$?
  [ "$rc" = 1 ] || { echo "FAIL checker should reject stock hostpolicy (exit $rc)"; exit 1; }
  echo "ok   checker rejects the stock 10.0.16 libhostpolicy.so (18-byte buffer)"
  python3 -I "$check" "$ours" >/dev/null || { echo "FAIL checker rejects our libhostpolicy.so"; exit 1; }
  echo "ok   checker accepts the patched libhostpolicy.so (19-byte buffer)"
else
  echo "SKIPPED binary checks: run tools/build-runtime.sh first (not counted as passed)"
fi
