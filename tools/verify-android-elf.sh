#!/usr/bin/env bash
# Checks Android shared libraries: AArch64, and every PT_LOAD segment aligned to >= 16 KB
# (required for Android 15+ 16 KB page-size devices and Google Play since Nov 2025).
# Usage: tools/verify-android-elf.sh lib1.so [lib2.so ...]   Exit 1 if any check fails.
set -uo pipefail
READELF="${READELF:-}"
if [ -z "$READELF" ]; then
  if [ -n "${ANDROID_NDK_HOME:-}" ] && [ -x "$ANDROID_NDK_HOME/toolchains/llvm/prebuilt/linux-x86_64/bin/llvm-readelf" ]; then
    READELF="$ANDROID_NDK_HOME/toolchains/llvm/prebuilt/linux-x86_64/bin/llvm-readelf"
  else
    READELF="$(command -v llvm-readelf || command -v readelf)"
  fi
fi
fail=0
for f in "$@"; do
  machine=$("$READELF" -h "$f" 2>/dev/null | awk -F: '/Machine/{gsub(/^ +/,"",$2); print $2}')
  min_align=$("$READELF" -lW "$f" 2>/dev/null | awk '$1=="LOAD"{print $NF}' | while read -r a; do printf "%d\n" "$a"; done | sort -n | head -1)
  status=OK
  [ "$machine" != "AArch64" ] && status="FAIL(machine=$machine)"
  if [ -z "$min_align" ] || [ "$min_align" -lt 16384 ]; then status="FAIL(align=${min_align:-none})"; fi
  printf '%-8s align=%-7s %s\n' "$status" "${min_align:-?}" "$f"
  [ "$status" = OK ] || fail=1
done
exit $fail
