#!/usr/bin/env bash
# Runs every NeonDrop test on a connected Android device and collects the results. Part of the tablet package.
#
#   ./run-tablet-tests.sh [--serial SERIAL] [--only "clean play ..."] [--no-benchmark] [--yes]
#
# Works in Git Bash (Windows), Linux and macOS; needs only adb. It REPLACES NeonDrop and the folder
# /sdcard/MelonLoader/com.mycompany.neondrop on the device, and touches nothing else. Exit: 0 all passed, 1 not, 2 usage.
set -uo pipefail
cd "$(dirname "$0")" || exit 2
export MSYS_NO_PATHCONV=1
ALL="clean play resume relaunch repeat compat structs https quit soak"
SERIAL=""; STAGES="$ALL"; BENCH=1; YES=0; OUT=results; PKG=com.mycompany.neondrop
while [ $# -gt 0 ]; do case "$1" in --serial) SERIAL="${2:-}"; shift ;; --only) STAGES="${2:-}"; BENCH=0; shift ;; --no-benchmark) BENCH=0 ;; --yes) YES=1 ;;
  *) sed -n 2,8p "$0" | sed 's/^# \{0,1\}//' >&2; exit 2 ;; esac; shift; done
stop() { echo "ERROR: $1" >&2; exit 2; }
if [ -z "${ADB:-}" ]; then for ADB in ./platform-tools/adb.exe ./platform-tools/adb adb; do command -v "$ADB" >/dev/null && break; done; fi
command -v "$ADB" >/dev/null || stop "adb not found. Unpack Google's SDK Platform-Tools here, so that platform-tools/adb exists."
export ADB
sha256sum -c --quiet SHA256SUMS || stop "a file is damaged; download the package again"
if [ -z "$SERIAL" ]; then
  SERIAL="$("$ADB" devices | tr -d '\r' | awk '$2 == "device" { print $1 }')"
  [ "$(wc -w <<<"$SERIAL")" = 1 ] || { "$ADB" devices; stop "connect exactly one device with USB debugging allowed, or pass --serial"; }
fi
sh_() { "$ADB" -s "$SERIAL" shell "$@" 2>/dev/null </dev/null | tr -d '\r'; }
case "$(sh_ 'getprop ro.product.cpu.abilist')" in *arm64-v8a*) ;; *) stop "the device has no 64-bit ARM support" ;; esac
FREE="$(sh_ 'df -k /data' | awk 'END { print int($4 / 1024) }')"
[ "${FREE:-0}" -ge 2048 ] || stop "only ${FREE:-0} MB free; 2 GB are needed"
echo "Device: $(sh_ 'getprop ro.product.model'), Android $(sh_ 'getprop ro.build.version.release'), $FREE MB free"
if [ $YES = 0 ]; then
  echo "This replaces NeonDrop and /sdcard/MelonLoader/$PKG on that device, including its game progress and mods."
  read -r -p "Type yes to continue: " answer; [ "$answer" = yes ] || exit 2
fi
[ ! -e "$OUT" ] || mv "$OUT" "$OUT-$(date +%Y%m%d-%H%M%S)"
mkdir -p "$OUT"
sh_ 'for p in ro.product.model ro.soc.model ro.build.version.release ro.build.version.sdk ro.build.version.security_patch ro.product.cpu.abilist; do echo "$p=$(getprop $p)"; done
  echo "page=$(getconf PAGE_SIZE)"; echo "cores=$(cat /sys/devices/system/cpu/possible)"; grep MemTotal /proc/meminfo; wm size; dumpsys battery | grep -E "level|temperature"' > "$OUT/device.txt"
cp SHA256SUMS "$OUT/"
sh_ 'svc power stayon usb'; trap "sh_ 'svc power stayon false'" EXIT
failed=0
note() { printf '%-10s %s\n' "$1" "$2" | tee -a "$OUT/summary.txt"; [ "$2" != FAIL ] || failed=1; }

for stage in $STAGES; do
  echo; echo "== $stage"
  bash ./emulator-scenario.sh "$stage" --device "$SERIAL" --apk NeonDrop-optimized.apk --mods mods --fixtures mods --minutes "${SOAK_MINUTES:-10}" --out "$OUT/$stage" 2>&1 | tee "$OUT/$stage.txt"
  if [ "${PIPESTATUS[0]}" = 0 ]; then note "$stage" PASS; else note "$stage" FAIL; [ "$stage" != clean ] || { echo "The first launch failed, so the other tests are skipped."; BENCH=0; break; }; fi
done
if [ $BENCH = 1 ]; then
  echo; echo "== benchmark (about 15 minutes; leave the device alone)"
  bash ./compare-apks.sh --before NeonDrop-baseline.apk --after NeonDrop-optimized.apk -s "$SERIAL" --out "$OUT/benchmark" 2>&1 | tee "$OUT/benchmark.txt"
  if [ "${PIPESTATUS[0]}" = 0 ]; then note benchmark PASS; else note benchmark FAIL; fi
  "$ADB" -s "$SERIAL" install -r -g NeonDrop-optimized.apk >/dev/null # the benchmark ends with the baseline installed
fi
bash ./export-logs.sh "$SERIAL" "$OUT/logs"
tar -czf tablet-results.tar.gz "$OUT"
echo; cat "$OUT/summary.txt"; echo "Send tablet-results.tar.gz from this folder."
exit $failed
