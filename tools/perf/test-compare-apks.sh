#!/usr/bin/env bash
# Tests for compare-apks.sh with a fake adb.
set -uo pipefail
RUN="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/compare-apks.sh"; T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
pass=0; fail=0; ok(){ echo "ok: $1"; pass=$((pass+1)); }; bad(){ echo "FAIL: $1"; fail=$((fail+1)); cat "$T/txt"; }
cat > "$T/adb" <<'FAKE'
#!/usr/bin/env bash
echo "$*" >> "$F/log"
case "$1" in
  get-state) echo "${STATE:-device}" ;;
  install) [ -n "${REFUSE:-}" ] && echo "Failure [INSTALL_FAILED_UPDATE_INCOMPATIBLE]" || { echo Success; echo "$4" > "$F/apk"; } ;;
  shell) case "$2" in
    *"date +"*) echo 23:59:58.500000000 ;;
    *"first Update"*) grep -q old "$F/apk" && echo "[00:00:18.500] [Startup] first Update reached" || echo "[05:30:08.500] [Startup] first Update reached" ;;
    pidof*) [ -n "${DEAD:-}" ] || echo 42 ;;
    *stat) c=$(($(cat "$F/c" 2>/dev/null || echo 0) + 600)); echo $c > "$F/c"; echo "42 (a (b) c) S 1 2 3 4 5 6 7 8 9 10 $c 0 11 12" ;;
    *VmHWM*) echo "VmHWM:	  512000 kB" ;; *VmRSS*) echo "VmRSS:	  409600 kB" ;;
    *model*) echo "Fake Tablet" ;;
  esac ;;
esac
true
FAKE
chmod +x "$T/adb"; touch "$T/old.apk" "$T/new.apk"
run() { rm -rf "$T/f" "$T/out"; mkdir "$T/f"; F="$T/f" ADB="$T/adb" SCENARIO_SLEEP=true "$RUN" --before "$T/old.apk" --after "$T/new.apk" --out "$T/out" --runs 2 --seconds 60 >"$T/txt" 2>&1; }
run; [ $? = 0 ] && grep -qF "| first_update_s | 20 (20-20) | 10 (10-10) | -50% |" "$T/txt" && ok "table, also across midnight and in another time zone" || bad "table"
grep -qF "| peak_mb | 500 (500-500)" "$T/txt" && grep -qF "| idle_cpu_percent | 10 (10-10)" "$T/txt" && ok "memory and CPU" || bad "memory and CPU"
[ "$(grep -c '^before\|^after' "$T/out/results.csv")" = 8 ] && ok "two rounds of two runs per build" || bad "run count"
[ "$(grep -o 'install -r -g .*/[a-z]*' "$T/f/log" | sed 's|.*/||' | tr '\n' ' ')" = "old new new old " ] && ok "order turns around" || bad "order"
grep -qE "uninstall|pm clear|rm -rf? [^;]*(Mods|UserData|Il2CppAssemblies)" "$T/f/log" && bad "touched user data" || ok "never uninstalls or deletes user data"
REFUSE=1 run; [ $? = 1 ] && grep -q "install refused" "$T/txt" && ok "refused install stops" || bad "refused install"
DEAD=1 run; [ $? = 1 ] && grep -q "app died" "$T/txt" && ok "a dead app stops" || bad "dead app"
STATE=unauthorized run; [ $? = 2 ] && ok "no authorized device" || bad "no device"
echo "passed=$pass failed=$fail"; [ "$fail" = 0 ]
