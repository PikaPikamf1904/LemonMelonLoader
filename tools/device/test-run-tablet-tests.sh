#!/usr/bin/env bash
# Tests for run-tablet-tests.sh and export-logs.sh with a fake adb and fake test scripts.
set -uo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"; T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
pass=0; fail=0; ok(){ echo "ok: $1"; pass=$((pass+1)); }; bad(){ echo "FAIL: $1"; fail=$((fail+1)); cat "$T/txt"; }
cat > "$T/adb" <<'FAKE'
#!/usr/bin/env bash
echo "$*" >> "$F/log"; [ "$1" != -s ] || shift 2
case "$1 ${2:-}" in
  devices*) printf 'List of devices attached\nT1\tdevice\n%b' "${MORE:-}" ;;
  *abilist*) echo "${ABI:-arm64-v8a,armeabi-v7a}" ;;
  "shell df"*) printf 'Filesystem 1K-blocks Used Available Use%% Mounted\n/dev/x 9 9 %s 1%% /data\n' "${FREE:-9999999}" ;;
  pull*) case "$2" in *Latest.log) echo log > "$3" ;; *) exit 1 ;; esac ;;
esac
true
FAKE
printf '#!/bin/bash\necho "$*" >> "$F/stages"; [ "$1" != "${BADSTAGE:-}" ]\n' > "$T/scenario"; chmod +x "$T/adb"
run() { rm -rf "$T/p" "$T/f"; mkdir "$T/p" "$T/f"; cp "$HERE/run-tablet-tests.sh" "$HERE/export-logs.sh" "$T/p/"; cp "$T/scenario" "$T/p/emulator-scenario.sh"; cp "$T/scenario" "$T/p/compare-apks.sh"
  (cd "$T/p" && sha256sum emulator-scenario.sh > SHA256SUMS); [ -z "${DAMAGE:-}" ] || echo >> "$T/p/emulator-scenario.sh"
  F="$T/f" ADB="$T/adb" bash "$T/p/run-tablet-tests.sh" "$@" > "$T/txt" 2>&1 < <(echo "${ANSWER:-yes}"); }
run; [ $? = 0 ] && [ "$(grep -c PASS "$T/p/results/summary.txt")" = 11 ] && ok "ten stages and the benchmark" || bad "all pass"
tar -tzf "$T/p/tablet-results.tar.gz" | grep -q "logs/Latest.log" && ok "logs are in the archive" || bad "archive"
tail -1 "$T/f/log" | grep -q "stayon false" && grep -q "install -r -g NeonDrop-optimized.apk" "$T/f/log" && ok "leaves the optimized build and the screen setting as it should" || bad "final state"
BADSTAGE=quit run; [ $? = 1 ] && grep -q "quit *FAIL" "$T/p/results/summary.txt" && grep -q "soak *PASS" "$T/p/results/summary.txt" && ok "one failure does not hide the others" || bad "failed stage"
BADSTAGE=clean run; [ $? = 1 ] && [ "$(wc -l < "$T/f/stages")" = 1 ] && [ -f "$T/p/tablet-results.tar.gz" ] && ok "failed first launch stops, logs are kept" || bad "failed clean"
run --only "quit soak"; [ $? = 0 ] && [ "$(wc -l < "$T/f/stages")" = 2 ] && ok "selected stages only" || bad "--only"
ANSWER=no run; [ $? = 2 ] && [ ! -f "$T/f/stages" ] && ok "asks before replacing anything" || bad "consent"
DAMAGE=1 run; [ $? = 2 ] && [ ! -f "$T/f/log" ] && ok "damaged file refused" || bad "damage"
MORE='T2\tdevice\n' run; [ $? = 2 ] && ok "two devices need --serial" || bad "two devices"
ABI=armeabi-v7a run; [ $? = 2 ] && ok "32-bit device refused" || bad "abi"
FREE=1000 run; [ $? = 2 ] && [ ! -f "$T/f/stages" ] && ok "too little storage refused" || bad "storage"
echo "passed=$pass failed=$fail"; [ "$fail" = 0 ]
