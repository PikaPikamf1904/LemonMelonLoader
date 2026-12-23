#!/usr/bin/env bash
# Measures one PerformanceMonitorMod setting in the running game (NeonDrop's menu) on the emulator: alternating launches
# without (a) and with (b) the setting, then compare-sessions.py. The game must be installed with cached assemblies and
# PerformanceMonitorMod in Mods (tools/device/emulator-scenario.sh clean). Settings are left at the "a" state.
# Usage: ADB=$(tools/device/emulator-setup.sh adb) tools/perf/ab-emulator.sh --set "RenderScale = 0.5" --out DIR [--runs 2] [--seconds 90]
# Emulator frame times say nothing about a device; the result shows direction in this environment only.
# Exit: 0 compared, 1 a run failed, 2 usage.
set -uo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; SET=""; OUT=""; RUNS=2; SECONDS_EACH=90; WAIT="${SCENARIO_SLEEP:-sleep}"
while [ $# -ge 2 ]; do case "$1" in --set) SET="$2" ;; --out) OUT="$2" ;; --runs) RUNS="$2" ;; --seconds) SECONDS_EACH="$2" ;; *) break ;; esac; shift 2; done
[ -n "$SET" ] && [ -n "$OUT" ] && [ $# = 0 ] || { sed -n 2,8p "$0" >&2; exit 2; }
ADB_BIN="${ADB:-adb}"; PKG=com.mycompany.neondrop; DATA=/sdcard/MelonLoader/$PKG; REC=$DATA/UserData/LemonPerformance
sh_() { "$ADB_BIN" shell "$@" 2>/dev/null </dev/null | tr -d '\r'; }
[ "$(sh_ 'getprop ro.kernel.qemu')" = 1 ] || { echo "ERROR: not an emulator" >&2; exit 2; }
prefs() { sh_ "mkdir -p $DATA/UserData; printf '[LemonPerformance]\nFrameTimeTracking = true\nGcTelemetry = true\nTelemetryIntervalSeconds = 5.0\n$1\n' > $DATA/UserData/MelonPreferences.cfg"; }
trap 'sh_ "am force-stop $PKG"; prefs ""' EXIT
mkdir -p "$OUT"
one() { # name, extra settings
  local t=0 file
  sh_ "am force-stop $PKG; rm -f $REC/session-*.csv"
  prefs "RecordSession = true\nSessionLabel = \"$1\"\n$2"
  sh_ "am start -n $PKG/com.unity3d.player.UnityPlayerGameActivity" >/dev/null
  until sh_ "cat $REC/session-*.csv" | grep -q '^s,'; do
    [ $t -lt 900 ] || { echo "FAIL: $1 recorded nothing in 900 s"; exit 1; }
    "$WAIT" 10; t=$((t + 10))
  done
  "$WAIT" "$((SECONDS_EACH + 10))"
  file="$(sh_ "ls $REC" | tail -1)"; "$ADB_BIN" pull "$REC/$file" "$OUT/$1.csv" >/dev/null || exit 1
  "$ADB_BIN" pull "$DATA/MelonLoader/Latest.log" "$OUT/$1.log" >/dev/null
  echo "$1: $(grep -c '^f,' "$OUT/$1.csv") frames; $(grep -ho 'rendering .*' "$OUT/$1.log" | tr '\n' ' ')"
}
for i in $(seq "$RUNS"); do one "a$i" ""; one "b$i" "$SET"; done
python3 -I "$HERE/compare-sessions.py" --before "$OUT"/a?.csv --after "$OUT"/b?.csv | tee "$OUT/result.txt"
exit "${PIPESTATUS[0]}"
