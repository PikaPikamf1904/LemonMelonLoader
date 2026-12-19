#!/usr/bin/env bash
# Checks DT_NEEDED entries of Android shared libraries.
# A NEEDED name passes if it is an Android NDK public system library, or if a file
# with that name exists in a --lib-dir directory or next to the .so being checked.
# Usage: check-so-deps.sh [--lib-dir DIR]... FILE.so...
# Exit 0 if all entries pass, 1 if anything is MISSING, 2 on usage errors.
set -euo pipefail
READELF="${READELF:-}"
if [ -z "$READELF" ]; then
  if [ -n "${ANDROID_NDK_HOME:-}" ] && [ -x "$ANDROID_NDK_HOME/toolchains/llvm/prebuilt/linux-x86_64/bin/llvm-readelf" ]; then
    READELF="$ANDROID_NDK_HOME/toolchains/llvm/prebuilt/linux-x86_64/bin/llvm-readelf"
  else
    READELF="$(command -v llvm-readelf || command -v readelf || true)"
  fi
fi
if [ -z "$READELF" ]; then
  echo "check-so-deps.sh: llvm-readelf not found" >&2
  exit 2
fi

usage() {
  echo "Usage: check-so-deps.sh [--lib-dir DIR]... FILE.so..." >&2
  exit 2
}

lib_dirs=()
files=()
while [ $# -gt 0 ]; do
  case "$1" in
    --lib-dir)
      [ $# -ge 2 ] || usage
      lib_dirs+=("$2")
      shift 2
      ;;
    --lib-dir=*)
      lib_dirs+=("${1#--lib-dir=}")
      shift
      ;;
    -h|--help)
      usage
      ;;
    --)
      shift
      while [ $# -gt 0 ]; do files+=("$1"); shift; done
      ;;
    -*)
      echo "check-so-deps.sh: unknown option: $1" >&2
      usage
      ;;
    *)
      files+=("$1")
      shift
      ;;
  esac
done
[ "${#files[@]}" -gt 0 ] || usage

is_ndk_system_lib() {
  case "$1" in
    libc.so|libm.so|libdl.so|liblog.so|libandroid.so|libz.so|libEGL.so|libGLESv2.so|libGLESv3.so|libvulkan.so|libjnigraphics.so|libOpenSLES.so|libaaudio.so|libmediandk.so|libcamera2ndk.so|libnativewindow.so|libstdc++.so|libsync.so|libbinder_ndk.so|libneuralnetworks.so)
      return 0 ;;
    *)
      return 1 ;;
  esac
}

fail=0
for f in "${files[@]}"; do
  if [ ! -f "$f" ]; then
    echo "check-so-deps.sh: not a file: $f" >&2
    usage
  fi
  so_dir="$(dirname "$f")"
  if ! deps="$("$READELF" -d "$f" 2>/dev/null | awk '/\(NEEDED\)/ { if (match($0, /\[[^]]+\]/)) print substr($0, RSTART+1, RLENGTH-2) }')"; then
    echo "check-so-deps.sh: cannot read ELF: $f" >&2
    exit 2
  fi
  while IFS= read -r name; do
    [ -n "$name" ] || continue
    status=MISSING
    if is_ndk_system_lib "$name"; then
      status=OK
    elif [ -f "$so_dir/$name" ]; then
      status=OK
    else
      for d in "${lib_dirs[@]}"; do
        if [ -f "$d/$name" ]; then
          status=OK
          break
        fi
      done
    fi
    printf '%-8s %s %s\n' "$status" "$name" "$f"
    [ "$status" = OK ] || fail=1
  done <<< "$deps"
done
exit $fail
