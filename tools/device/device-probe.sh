#!/usr/bin/env bash
# Read-only probe of a connected Android device.
# Never installs, pushes, clears data, or changes settings.
# All adb calls go through ${ADB:-adb}.

ADB_BIN="${ADB:-adb}"
SERIAL=""

usage() {
  echo "Usage: $0 [-s SERIAL]" >&2
  exit 2
}

while [ $# -gt 0 ]; do
  case "$1" in
    -s)
      [ $# -ge 2 ] || usage
      SERIAL="$2"
      shift 2
      ;;
    -h|--help)
      usage
      ;;
    *)
      echo "ERROR: unknown argument: $1" >&2
      usage
      ;;
  esac
done

if ! command -v "$ADB_BIN" >/dev/null 2>&1; then
  echo "ERROR: adb is not available ('$ADB_BIN' not found). Install adb or set ADB." >&2
  exit 2
fi

ADB_ARGS=()
if [ -n "$SERIAL" ]; then
  ADB_ARGS=(-s "$SERIAL")
fi

adb_call() {
  "$ADB_BIN" "${ADB_ARGS[@]}" "$@"
}

state="$(adb_call get-state 2>/dev/null | tr -d '\r' | head -n 1)"
if [ "$state" != "device" ]; then
  echo "ERROR: no connected Android device is available${SERIAL:+ for serial $SERIAL}. Check 'adb devices'." >&2
  exit 2
fi

if [ -z "$SERIAL" ]; then
  SERIAL="$(adb_call get-serialno 2>/dev/null | tr -d '\r' | head -n 1)"
  if [ -z "$SERIAL" ] || [ "$SERIAL" = "unknown" ]; then
    SERIAL="$(adb_call devices 2>/dev/null | tr -d '\r' | awk 'NR>1 && $2=="device" {print $1; exit}')"
  fi
fi

getprop_val() {
  adb_call shell getprop "$1" 2>/dev/null | tr -d '\r' | head -n 1
}

model="$(getprop_val ro.product.model)"
android_release="$(getprop_val ro.build.version.release)"
sdk_int="$(getprop_val ro.build.version.sdk)"
abi_list="$(getprop_val ro.product.cpu.abilist)"
primary_abi="$(getprop_val ro.product.cpu.abi)"
page_size="$(adb_call shell getconf PAGE_SIZE 2>/dev/null | tr -d '\r' | head -n 1)"
selinux="$(adb_call shell getenforce 2>/dev/null | tr -d '\r' | head -n 1)"

case "$page_size" in
  4096) page_size_mode="4k" ;;
  16384) page_size_mode="16k" ;;
  *) page_size_mode="unknown" ;;
esac

arm64_present=0
if printf '%s\n' "$abi_list" | tr ',' '\n' | sed 's/^[[:space:]]*//;s/[[:space:]]*$//' | grep -qx 'arm64-v8a'; then
  arm64_present=1
fi

echo "serial=${SERIAL}"
echo "model=${model}"
echo "android_release=${android_release}"
echo "sdk_int=${sdk_int}"
echo "abi_list=${abi_list}"
echo "primary_abi=${primary_abi}"
echo "page_size=${page_size}"
echo "page_size_mode=${page_size_mode}"
echo "selinux=${selinux}"

if [ "$arm64_present" -eq 1 ]; then
  echo "ARM64_OK"
else
  echo "ARM64_MISSING"
fi
echo "PAGE_SIZE=${page_size}"

if [ "$arm64_present" -eq 1 ]; then
  exit 0
fi
exit 1
