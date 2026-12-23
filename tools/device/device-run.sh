#!/usr/bin/env bash
# Run a device test against an ALREADY installed, debuggable app.
# This script never installs or uninstalls an APK and never clears app data.
# All adb calls go through ${ADB:-adb}.

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ADB_BIN="${ADB:-adb}"

PKG=""
ACT=""
SERIAL=""
PKG_DIR="."
SECONDS_WAIT=60
OUT_DIR=""
YES_MODIFY=0

usage() {
  cat >&2 <<'EOF'
Usage: device-run.sh --package-id PKG [--activity ACT] [-s SERIAL]
                     [--pkg-dir DIR] [--seconds N] [--out DIR]
                     [--yes-modify-device]
EOF
  exit 2
}

while [ $# -gt 0 ]; do
  case "$1" in
    --package-id)
      [ $# -ge 2 ] || usage
      PKG="$2"
      shift 2
      ;;
    --activity)
      [ $# -ge 2 ] || usage
      ACT="$2"
      shift 2
      ;;
    -s)
      [ $# -ge 2 ] || usage
      SERIAL="$2"
      shift 2
      ;;
    --pkg-dir)
      [ $# -ge 2 ] || usage
      PKG_DIR="$2"
      shift 2
      ;;
    --seconds)
      [ $# -ge 2 ] || usage
      SECONDS_WAIT="$2"
      shift 2
      ;;
    --out)
      [ $# -ge 2 ] || usage
      OUT_DIR="$2"
      shift 2
      ;;
    --yes-modify-device)
      YES_MODIFY=1
      shift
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

if [ -z "$PKG" ]; then
  echo "ERROR: --package-id is required" >&2
  usage
fi

case "$SECONDS_WAIT" in
  ''|*[!0-9]*)
    echo "ERROR: --seconds must be a non-negative integer" >&2
    exit 2
    ;;
esac

if [ -z "$OUT_DIR" ]; then
  OUT_DIR="./device-out-$(date +%Y%m%d-%H%M%S)"
fi

ADB_ARGS=()
if [ -n "$SERIAL" ]; then
  ADB_ARGS=(-s "$SERIAL")
fi

adb_call() {
  "$ADB_BIN" "${ADB_ARGS[@]}" "$@"
}

PROBE_CMD=(bash "$SCRIPT_DIR/device-probe.sh")
if [ -n "$SERIAL" ]; then
  PROBE_CMD+=(-s "$SERIAL")
fi

# Device paths.
# Loader files live on external storage and do not need run-as.
# Only the .NET runtime lives in app-private storage and needs run-as.
REMOTE_ROOT="/sdcard/MelonLoader/$PKG"
REMOTE_MELON="$REMOTE_ROOT/MelonLoader"
REMOTE_LATEST="$REMOTE_MELON/Latest.log"
REMOTE_BOOTSTRAP="$REMOTE_MELON/Latest-Bootstrap.log"
APP_DATA="/data/data/$PKG"

if [ "$YES_MODIFY" -eq 1 ]; then
  missing=""
  if [ ! -d "$PKG_DIR/dotnet" ]; then
    missing="$missing dotnet/"
  fi
  if [ ! -d "$PKG_DIR/MelonLoader" ]; then
    missing="$missing MelonLoader/"
  fi
  if [ -n "$missing" ]; then
    echo "ERROR: --pkg-dir '$PKG_DIR' is missing:$missing" >&2
    exit 2
  fi
fi

# Quote one argument for display (only when needed).
shq() {
  local arg="$1"
  case "$arg" in
    ""|*[!A-Za-z0-9_./:@%+=,-]*)
      printf "'%s'" "$(printf '%s' "$arg" | sed "s/'/'\\\\''/g")"
      ;;
    *)
      printf '%s' "$arg"
      ;;
  esac
}

cmd_str() {
  local out="" arg
  for arg in "$@"; do
    if [ -z "$out" ]; then
      out="$(shq "$arg")"
    else
      out="$out $(shq "$arg")"
    fi
  done
  printf '%s' "$out"
}

# Dry run: print commands only, do not call adb or touch the device.
if [ "$YES_MODIFY" -eq 0 ]; then
  echo "# DRY RUN: no device changes are made. Re-run with --yes-modify-device to execute."
  echo "# 1. Probe device (read-only)"
  printf 'ADB=%s %s\n' "$(shq "${ADB:-adb}")" "$(cmd_str "${PROBE_CMD[@]}")"
  echo "# 2. Pre-check: app must be debuggable so run-as works"
  echo "$(cmd_str "$ADB_BIN" "${ADB_ARGS[@]}" shell run-as "$PKG" true)"
  echo "# 3. Create output directory"
  echo "$(cmd_str mkdir -p "$OUT_DIR")"
  echo "# 4. Push MelonLoader tree to /sdcard/MelonLoader/$PKG/ (no run-as)"
  echo "$(cmd_str "$ADB_BIN" "${ADB_ARGS[@]}" shell mkdir -p "$REMOTE_ROOT")"
  echo "$(cmd_str "$ADB_BIN" "${ADB_ARGS[@]}" push "$PKG_DIR/MelonLoader" "$REMOTE_ROOT/")"
  echo "# 5. Copy only dotnet tree into $APP_DATA (needs run-as)"
  printf '%s | %s\n' \
    "$(cmd_str tar -C "$PKG_DIR" -cf - dotnet)" \
    "$(cmd_str "$ADB_BIN" "${ADB_ARGS[@]}" exec-in "run-as $PKG tar -xf - -C $APP_DATA")"
  echo "# 6. Clear logcat"
  echo "$(cmd_str "$ADB_BIN" "${ADB_ARGS[@]}" logcat -c)"
  echo "# 7. Record pid before launch"
  printf '%s > %s\n' \
    "$(cmd_str "$ADB_BIN" "${ADB_ARGS[@]}" shell pidof "$PKG")" \
    "$(cmd_str "$OUT_DIR/pidof-before.txt")"
  echo "# 8. Launch app"
  if [ -n "$ACT" ]; then
    echo "$(cmd_str "$ADB_BIN" "${ADB_ARGS[@]}" shell am start -n "$PKG/$ACT")"
  else
    echo "$(cmd_str "$ADB_BIN" "${ADB_ARGS[@]}" shell monkey -p "$PKG" 1)"
  fi
  echo "# 9. Wait and capture meminfo (at 10s and at the end)"
  if [ "$SECONDS_WAIT" -ge 10 ]; then
    echo "sleep 10"
    printf '%s > %s\n' \
      "$(cmd_str "$ADB_BIN" "${ADB_ARGS[@]}" shell dumpsys meminfo "$PKG")" \
      "$(cmd_str "$OUT_DIR/meminfo-10s.txt")"
    if [ $((SECONDS_WAIT - 10)) -gt 0 ]; then
      echo "sleep $((SECONDS_WAIT - 10))"
    fi
  else
    if [ "$SECONDS_WAIT" -gt 0 ]; then
      echo "sleep ${SECONDS_WAIT}"
    fi
    printf '%s > %s\n' \
      "$(cmd_str "$ADB_BIN" "${ADB_ARGS[@]}" shell dumpsys meminfo "$PKG")" \
      "$(cmd_str "$OUT_DIR/meminfo-10s.txt")"
  fi
  printf '%s > %s\n' \
    "$(cmd_str "$ADB_BIN" "${ADB_ARGS[@]}" shell dumpsys meminfo "$PKG")" \
    "$(cmd_str "$OUT_DIR/meminfo.txt")"
  echo "# 10. Record pid after run"
  printf '%s > %s\n' \
    "$(cmd_str "$ADB_BIN" "${ADB_ARGS[@]}" shell pidof "$PKG")" \
    "$(cmd_str "$OUT_DIR/pidof-after.txt")"
  echo "# 11. Collect logcat and logs from /sdcard (no run-as for logs)"
  printf '%s > %s\n' \
    "$(cmd_str "$ADB_BIN" "${ADB_ARGS[@]}" logcat -d -v threadtime)" \
    "$(cmd_str "$OUT_DIR/logcat.txt")"
  echo "$(cmd_str "$ADB_BIN" "${ADB_ARGS[@]}" pull "$REMOTE_LATEST" "$OUT_DIR/Latest.log")"
  echo "$(cmd_str "$ADB_BIN" "${ADB_ARGS[@]}" pull "$REMOTE_BOOTSTRAP" "$OUT_DIR/Latest-Bootstrap.log")"
  echo "# 12. Analyze results"
  echo "$(cmd_str python3 "$SCRIPT_DIR/analyze-log.py" "$OUT_DIR/logcat.txt" \
    --latest-log "$OUT_DIR/Latest.log" \
    --bootstrap-log "$OUT_DIR/Latest-Bootstrap.log" \
    --json "$OUT_DIR/report.json")"
  exit 0
fi

set -o pipefail

echo "# Step 1: probing device (read-only)"
probe_rc=0
"${PROBE_CMD[@]}" || probe_rc=$?
if [ "$probe_rc" -ne 0 ]; then
  echo "ERROR: device probe failed (exit $probe_rc); aborting before changing the device." >&2
  exit "$probe_rc"
fi

echo "# Step 2: pre-checking run-as (app must be debuggable)"
if ! adb_call shell run-as "$PKG" true >/dev/null 2>&1; then
  echo "ERROR: 'adb shell run-as $PKG true' failed. The app must be a debuggable, LemonLoader-patched build (android:debuggable=true). An unpatched release APK does not allow run-as." >&2
  exit 1
fi

mkdir -p "$OUT_DIR"

echo "# Step 3: pushing MelonLoader tree to $REMOTE_ROOT/ (no run-as)"
if ! adb_call shell mkdir -p "$REMOTE_ROOT"; then
  echo "WARN: mkdir on /sdcard returned non-zero" >&2
fi
if ! adb_call push "$PKG_DIR/MelonLoader" "$REMOTE_ROOT/"; then
  echo "ERROR: failed to push MelonLoader tree to $REMOTE_ROOT/" >&2
  exit 1
fi

echo "# Step 4: copying only dotnet tree into $APP_DATA (run-as)"
if ! tar -C "$PKG_DIR" -cf - dotnet | \
    "$ADB_BIN" "${ADB_ARGS[@]}" exec-in "run-as $PKG tar -xf - -C $APP_DATA"; then
  echo "ERROR: failed to copy dotnet tree into $APP_DATA" >&2
  exit 1
fi

echo "# Step 5: clearing logcat"
if ! adb_call logcat -c; then
  echo "WARN: adb logcat -c returned non-zero" >&2
fi

pidof_before="$(adb_call shell pidof "$PKG" 2>/dev/null | tr -d '\r' | tr '\n' ' ' | sed 's/[[:space:]]*$//')" || true
printf '%s\n' "$pidof_before" > "$OUT_DIR/pidof-before.txt"

echo "# Step 6: launching app"
if [ -n "$ACT" ]; then
  adb_call shell am start -n "$PKG/$ACT" || echo "WARN: am start returned non-zero" >&2
else
  adb_call shell monkey -p "$PKG" 1 || echo "WARN: monkey returned non-zero" >&2
fi

capture_meminfo() {
  adb_call shell dumpsys meminfo "$PKG" 2>/dev/null | tr -d '\r' > "$1"
}

echo "# Step 7: waiting ${SECONDS_WAIT}s and capturing meminfo"
if [ "$SECONDS_WAIT" -ge 10 ]; then
  sleep 10
  capture_meminfo "$OUT_DIR/meminfo-10s.txt"
  rem=$((SECONDS_WAIT - 10))
  if [ "$rem" -gt 0 ]; then
    sleep "$rem"
  fi
else
  if [ "$SECONDS_WAIT" -gt 0 ]; then
    sleep "$SECONDS_WAIT"
  fi
  capture_meminfo "$OUT_DIR/meminfo-10s.txt"
fi
capture_meminfo "$OUT_DIR/meminfo.txt"

pidof_after="$(adb_call shell pidof "$PKG" 2>/dev/null | tr -d '\r' | tr '\n' ' ' | sed 's/[[:space:]]*$//')" || true
printf '%s\n' "$pidof_after" > "$OUT_DIR/pidof-after.txt"
echo "PID_BEFORE=${pidof_before:-none}"
echo "PID_AFTER=${pidof_after:-none}"
if [ -n "$pidof_before" ] && [ -z "$pidof_after" ]; then
  echo "NOTE: process is not running after the test (possible crash)."
elif [ -n "$pidof_before" ] && [ -n "$pidof_after" ] && [ "$pidof_before" != "$pidof_after" ]; then
  echo "NOTE: process pid changed after the test (possible restart)."
fi

echo "# Step 8: collecting logcat and logs from /sdcard"
adb_call logcat -d -v threadtime > "$OUT_DIR/logcat.txt" 2>/dev/null || true

LATEST_FILE="$OUT_DIR/Latest.log"
if ! adb_call pull "$REMOTE_LATEST" "$LATEST_FILE" >/dev/null 2>&1; then
  rm -f "$LATEST_FILE"
fi

BOOTSTRAP_FILE="$OUT_DIR/Latest-Bootstrap.log"
if ! adb_call pull "$REMOTE_BOOTSTRAP" "$BOOTSTRAP_FILE" >/dev/null 2>&1; then
  rm -f "$BOOTSTRAP_FILE"
fi

echo "# Step 9: analyzing logs"
ANALYZER_ARGS=("$OUT_DIR/logcat.txt")
if [ -s "$LATEST_FILE" ]; then
  ANALYZER_ARGS+=(--latest-log "$LATEST_FILE")
else
  rm -f "$LATEST_FILE"
fi
if [ -s "$BOOTSTRAP_FILE" ]; then
  ANALYZER_ARGS+=(--bootstrap-log "$BOOTSTRAP_FILE")
else
  rm -f "$BOOTSTRAP_FILE"
fi
ANALYZER_ARGS+=(--json "$OUT_DIR/report.json")

python3 "$SCRIPT_DIR/analyze-log.py" "${ANALYZER_ARGS[@]}"
rc=$?
exit "$rc"
