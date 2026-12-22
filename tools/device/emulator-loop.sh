#!/usr/bin/env bash
# Emulator regression loop for the authorized NeonDrop fixture:
#   INSTALL -> LAUNCH -> IDLE TEST -> INPUT TEST -> CAPTURE LOGS -> SUMMARY, for the original APK and the patched APK.
#
# Usage:
#   tools/device/emulator-loop.sh --apk Output/NeonDrop-patched.apk [--original .build/apk/fixture/NeonDrop.apk]
#       [-s SERIAL] [--package-id com.mycompany.neondrop] [--startup-timeout 3600] [--idle 45] [--taps 6] [--settle 15] [--out DIR]
#       --yes-install-on-emulator
#
# Without --yes-install-on-emulator it only prints the plan. It refuses a physical device: the target must report
# ro.kernel.qemu=1 or ro.boot.qemu=1 (Android emulator). Installing a variant first uninstalls the package, because
# the original and the patched APK are signed with different keys; that removes the test app's data ON THE EMULATOR
# ONLY. It also grants the package storage access (pm grant / appops) so the loader can write its logs.
# Only use authorized applications (the MIT NeonDrop fixture). All adb calls go through ${ADB:-adb}.
#
# Output (per variant: original/, patched/): logcat.txt, exit-info.txt, alive.txt, and for the patched variant the
# loader's MelonLoader/*.log files; screen-idle.png and screen-input.png for both. summary.txt compares the two.
# The patched variant must also log "first Update reached" within --startup-timeout seconds: an app that hangs on a
# black screen stays alive, so being alive is not enough. Exit: 0 = patched finished startup and survived idle and
# input, 1 = it did not, 2 = usage/precondition error.
set -uo pipefail
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ADB_BIN="${ADB:-adb}"
APK=""; ORIG=""; SERIAL=""; PKG="com.mycompany.neondrop"; IDLE=45; STARTUP=3600; TAPS=6; SETTLE=15; OUT=""; YES=0
SLEEP_BIN="${EMULATOR_LOOP_SLEEP:-sleep}"

usage() { sed -n 2,23p "$0" | sed 's/^# \{0,1\}//' >&2; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --apk) APK="${2:-}"; shift 2 ;;
    --original) ORIG="${2:-}"; shift 2 ;;
    -s) SERIAL="${2:-}"; shift 2 ;;
    --package-id) PKG="${2:-}"; shift 2 ;;
    --startup-timeout) STARTUP="${2:-}"; shift 2 ;;
    --idle) IDLE="${2:-}"; shift 2 ;;
    --taps) TAPS="${2:-}"; shift 2 ;;
    --settle) SETTLE="${2:-}"; shift 2 ;;
    --out) OUT="${2:-}"; shift 2 ;;
    --yes-install-on-emulator) YES=1; shift ;;
    -h|--help) usage ;;
    *) echo "unknown argument: $1" >&2; usage ;;
  esac
done
[ -n "$APK" ] || usage
[ -f "$APK" ] || { echo "ERROR: no APK at $APK" >&2; exit 2; }
[ -z "$ORIG" ] || [ -f "$ORIG" ] || { echo "ERROR: no original APK at $ORIG" >&2; exit 2; }
for n in "$IDLE" "$TAPS" "$SETTLE" "$STARTUP"; do case "$n" in ''|*[!0-9]*) echo "ERROR: --startup-timeout/--idle/--taps/--settle take integers" >&2; exit 2 ;; esac; done
OUT="${OUT:-emulator-run-$(date +%Y%m%d-%H%M%S)}"

ADB_ARGS=(); [ -n "$SERIAL" ] && ADB_ARGS=(-s "$SERIAL")
adb_call() { "$ADB_BIN" "${ADB_ARGS[@]}" "$@"; }
sh_call() { adb_call shell "$@" 2>/dev/null | tr -d '\r'; }

VARIANTS=(); [ -n "$ORIG" ] && VARIANTS+=("original:$ORIG"); VARIANTS+=("patched:$APK")

if [ "$YES" != 1 ]; then
  echo "# Plan (dry run; add --yes-install-on-emulator to execute on an Android emulator)"
  for v in "${VARIANTS[@]}"; do
    echo "# $v: uninstall $PKG, install, grant storage, launch, wait for the first Update (patched, up to ${STARTUP}s), idle ${IDLE}s, tap ${TAPS}x, settle ${SETTLE}s, collect logs"
  done
  echo "# output: $OUT/"
  exit 0
fi

command -v "$ADB_BIN" >/dev/null 2>&1 || { echo "ERROR: adb not found (set ADB=/path/to/adb)" >&2; exit 2; }
state="$(adb_call get-state 2>/dev/null | tr -d '\r')"
[ "$state" = device ] || { echo "ERROR: no device in 'device' state (adb get-state: '${state:-none}')" >&2; exit 2; }
qemu="$(sh_call getprop ro.kernel.qemu)$(sh_call getprop ro.boot.qemu)"
case "$qemu" in
  *1*) ;;
  *) echo "ERROR: target is not an Android emulator (ro.kernel.qemu/ro.boot.qemu not 1); refusing to install." >&2
     echo "       This loop uninstalls and reinstalls the app, which is only done on an emulator." >&2; exit 2 ;;
esac
abi="$(sh_call getprop ro.product.cpu.abilist)"
case "$abi" in *arm64-v8a*) ;; *) echo "WARN: emulator ABI list '$abi' has no arm64-v8a; NeonDrop is arm64-only" >&2 ;; esac
mkdir -p "$OUT"
{ echo "serial=${SERIAL:-default}"; echo "abilist=$abi"; echo "sdk=$(sh_call getprop ro.build.version.sdk)";
  echo "page_size=$(sh_call getconf PAGE_SIZE)"; echo "fingerprint=$(sh_call getprop ro.build.fingerprint)"; } > "$OUT/device.txt"

# Prints reached | failed | died | timeout.
wait_startup() {
  local waited=0 logs="/sdcard/MelonLoader/$PKG/MelonLoader"
  while :; do
    if [ -n "$(sh_call grep -h -m1 "'first Update reached'" "$logs/Latest.log" "$logs/Latest-Bootstrap.log")" ]; then echo reached; return; fi
    if [ -n "$(sh_call grep -h -m1 "'MelonLoader is disabled for this launch'" "$logs/Latest-Bootstrap.log")" ]; then echo failed; return; fi
    alive || { echo died; return; }
    [ "$waited" -lt "$STARTUP" ] || { echo timeout; return; }
    "$SLEEP_BIN" 10; waited=$((waited + 10))
  done
}

alive() { [ -n "$(sh_call pidof "$PKG")" ]; }

run_variant() { # label apk
  local label="$1" apk="$2" d="$OUT/$1" w h i x y pid
  mkdir -p "$d"; : > "$d/alive.txt"
  echo "== $label: $apk"
  adb_call uninstall "$PKG" >/dev/null 2>&1 || true
  if ! adb_call install "$apk" > "$d/install.txt" 2>&1; then
    echo "install=FAILED" >> "$d/alive.txt"; echo "   install failed (see $d/install.txt)"; return
  fi
  sh_call pm grant "$PKG" android.permission.READ_EXTERNAL_STORAGE >/dev/null
  sh_call pm grant "$PKG" android.permission.WRITE_EXTERNAL_STORAGE >/dev/null
  sh_call appops set "$PKG" MANAGE_EXTERNAL_STORAGE allow >/dev/null
  adb_call logcat -c >/dev/null 2>&1 || true
  # Logs of an earlier run would satisfy the startup check.
  [ "$label" = patched ] && sh_call rm -f "/sdcard/MelonLoader/$PKG/MelonLoader/Latest.log" "/sdcard/MelonLoader/$PKG/MelonLoader/Latest-Bootstrap.log" >/dev/null
  sh_call monkey -p "$PKG" -c android.intent.category.LAUNCHER 1 >/dev/null
  "$SLEEP_BIN" 3; pid="$(sh_call pidof "$PKG")"; echo "launch_pid=${pid:-none}" >> "$d/alive.txt"
  [ "$label" = patched ] && echo "startup=$(wait_startup)" >> "$d/alive.txt"
  "$SLEEP_BIN" "$IDLE"
  adb_call exec-out screencap -p > "$d/screen-idle.png" 2>/dev/null || true
  if alive; then echo "after_idle=alive" >> "$d/alive.txt"; else echo "after_idle=dead" >> "$d/alive.txt"; fi
  read -r w h < <(sh_call wm size | sed -n 's/.*: *\([0-9]*\)x\([0-9]*\).*/\1 \2/p' | tail -1)
  w="${w:-1080}"; h="${h:-1920}"
  for ((i = 0; i < TAPS; i++)); do
    # A long press: a tap shorter than one frame can be lost at an emulator's frame rate.
    x=$((w / 2)); y=$((h / 2 + (i % 3 - 1) * h / 6))
    sh_call input swipe $x $y $x $y 1000 >/dev/null; "$SLEEP_BIN" 1
  done
  sh_call input swipe $((w / 4)) $((h / 2)) $((3 * w / 4)) $((h / 2)) 200 >/dev/null
  "$SLEEP_BIN" "$SETTLE"
  adb_call exec-out screencap -p > "$d/screen-input.png" 2>/dev/null || true
  if alive; then echo "after_input=alive" >> "$d/alive.txt"; else echo "after_input=dead" >> "$d/alive.txt"; fi
  adb_call logcat -d -v threadtime > "$d/logcat.txt" 2>/dev/null || true
  sh_call dumpsys activity exit-info "$PKG" > "$d/exit-info.txt"
  if [ "$label" = patched ]; then
    for f in Latest-Bootstrap.log Latest.log startup-status.log native-crash.log previous-exit-info.txt previous-logcat.txt hostfxr-trace.log; do
      adb_call pull "/sdcard/MelonLoader/$PKG/MelonLoader/$f" "$d/$f" >/dev/null 2>&1 || true
    done
  fi
  adb_call shell am force-stop "$PKG" >/dev/null 2>&1 || true
  sed 's/^/   /' "$d/alive.txt"
}

for v in "${VARIANTS[@]}"; do run_variant "${v%%:*}" "${v#*:}"; done

# First-failure markers, in the order they matter for diagnosis.
MARKERS='Fatal signal|JNI DETECTED ERROR|Runtime aborting|Unable to find method|Native Crash Reporting|\[Checkpoint\]|SIGSEGV|SIGABRT|Abort message|FATAL EXCEPTION'
{
  echo "NeonDrop emulator loop $(date -u +%Y-%m-%dT%H:%M:%SZ)"; cat "$OUT/device.txt"; echo
  for v in "${VARIANTS[@]}"; do
    l="${v%%:*}"; echo "[$l] $(tr '\n' ' ' < "$OUT/$l/alive.txt")"
    grep -E "$MARKERS" "$OUT/$l/logcat.txt" 2>/dev/null | grep -v '\[Checkpoint\]' | head -8 | sed 's/^/  logcat: /'
    [ -f "$OUT/$l/Latest-Bootstrap.log" ] && grep '\[Checkpoint\]' "$OUT/$l/Latest-Bootstrap.log" | tail -3 | sed 's/^/  last checkpoint: /'
  done
} > "$OUT/summary.txt"
if [ -f "$OUT/patched/logcat.txt" ] && [ -f "$SCRIPT_DIR/analyze-log.py" ]; then
  A=("$OUT/patched/logcat.txt"); [ -f "$OUT/patched/Latest.log" ] && A+=(--latest-log "$OUT/patched/Latest.log")
  [ -f "$OUT/patched/Latest-Bootstrap.log" ] && A+=(--bootstrap-log "$OUT/patched/Latest-Bootstrap.log")
  python3 "$SCRIPT_DIR/analyze-log.py" "${A[@]}" >> "$OUT/summary.txt" 2>&1 || true
fi
cat "$OUT/summary.txt"
grep -q '^startup=reached' "$OUT/patched/alive.txt" && grep -q '^after_input=alive' "$OUT/patched/alive.txt" && grep -q '^after_idle=alive' "$OUT/patched/alive.txt" && exit 0
exit 1
