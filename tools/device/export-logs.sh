#!/usr/bin/env bash
# Copies the loader's logs of NeonDrop from a device. Changes nothing on it. Works also after a failed launch.
# Usage: ./export-logs.sh [SERIAL] [FOLDER]     (default: the only device, folder "logs")
set -uo pipefail
export MSYS_NO_PATHCONV=1
if [ -z "${ADB:-}" ]; then for ADB in ./platform-tools/adb.exe ./platform-tools/adb adb; do command -v "$ADB" >/dev/null && break; done; fi
A=("$ADB"); [ -z "${1:-}" ] || A+=(-s "$1")
OUT="${2:-logs}"; D=/sdcard/MelonLoader/com.mycompany.neondrop; mkdir -p "$OUT"
for f in Latest.log Latest-Bootstrap.log Previous-Bootstrap.log startup-status.log startup-status.previous.log native-crash.log \
  native-crash.previous.log previous-exit-info.txt previous-exit-trace.bin previous-logcat.txt hostfxr-trace.log; do
  "${A[@]}" pull "$D/MelonLoader/$f" "$OUT/$f" >/dev/null 2>&1; done
"${A[@]}" pull "$D/UserData/LemonDiagnostics/report.txt" "$OUT/diagnostics-report.txt" >/dev/null 2>&1
# Only NeonDrop's own lines: the full system log can name other apps and accounts.
uid="$("${A[@]}" shell pm list packages -U com.mycompany.neondrop 2>/dev/null | tr -d '\r' | sed -n 's/.*uid://p')"
[ -z "$uid" ] || "${A[@]}" logcat -d --uid="$uid" > "$OUT/logcat.txt" 2>/dev/null
echo "$(ls "$OUT" | wc -l | tr -d ' ') files in $OUT"
