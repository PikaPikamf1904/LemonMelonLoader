#!/usr/bin/env bash
# Tests smoke-test.sh with a fake adb.
set -uo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"; T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
pass=0; fail=0; ok(){ echo "ok: $1"; pass=$((pass+1)); }; bad(){ echo "FAIL: $1"; fail=$((fail+1)); cat "$T/txt"; }
cat > "$T/adb" <<'FAKE'
#!/usr/bin/env bash
# CRASH: name of the probe that crashes while its mod is installed. DEAD: the game dies at once. LOSE: text missing from the log.
echo "$*" >> "$F/calls"; [ "$1" != -s ] || shift 2
n() { [ -e "$F/no-$1" ]; }
crashed() { case "${CRASH:-}" in struct) ! n FixtureStructs ;; component) ! n FixtureComponents ;; *) false ;; esac; }
case "$*" in *FixtureStructs.dll*) [[ "$*" != *"rm -f"* ]] || touch "$F/no-FixtureStructs" ;; esac
case "$*" in *FixtureComponents.dll*) [[ "$*" != *"rm -f"* ]] || touch "$F/no-FixtureComponents" ;; esac
case "$*" in
  devices) printf 'List of devices attached\nT1\tdevice\n%b' "${MORE:-}" ;;
  *abilist*) echo arm64-v8a ;;
  install*) echo "${INSTALL:-Success}" ;;
  *"pidof"*) [ -n "${DEAD:-}" ] || crashed || echo 42 ;;
  *"am start"*) echo x >> "$F/starts" ;;
  "shell ls "*native-crash.log) ;;
  "shell cat "*Latest.log)
    [ -z "${DEAD:-}" ] || exit 0
    { [ "$(wc -l < "$F/starts")" != 1 ] || echo 'Writing assemblies'
    printf '%s\n' 'Support Module Loaded: x' 'diag probe harmony-il2cpp OK' 'diag probe dynamic-code OK' "Skipped 'AMissingLibrary.dll': x" "- 'BloonsTD6' by Ninja Kiwi" \
      'fixture helper sees "Fixture Dependent" from assembly "ADependent"' 'fixture dependent value 42'
    n FixtureStructs || { echo 'struct probe a starting'; [ "${CRASH:-}" = struct ] && exit; echo 'struct probe a OK'; }
    n FixtureComponents || for p in component button arrays image several-targets native-hook native-callback component-update coroutine; do
      echo "component probe $p starting"; [ "${CRASH:-}" = component ] && [ $p = image ] && exit; echo "component probe $p OK"; done
    n FixtureComponents || echo 'component probes finished'
    ! grep -q KEYCODE_HOME "$F/calls" || echo 'Preferences Saved!'
    echo '[Startup] first Update reached'; } | grep -v -- "${LOSE:-no such text}" ;;
esac
true
FAKE
chmod +x "$T/adb"
run() { rm -rf "$T/p" "$T/f"; mkdir -p "$T/p/mods" "$T/f"; cp "$HERE/smoke-test.sh" "$HERE/export-logs.sh" "$T/p/"; (cd "$T/p" && sha256sum export-logs.sh > SHA256SUMS); [ -z "${DAMAGE:-}" ] || echo >> "$T/p/export-logs.sh"
  F="$T/f" ADB="$T/adb" SCENARIO_SLEEP=true bash "$T/p/smoke-test.sh" "$@" > "$T/txt" 2>&1 < <(echo "${ANSWER:-yes}"); }
sum() { grep -qF -- "$1" "$T/p/smoke-results/summary.txt"; }
run; [ $? = 0 ] && ! grep -q FAIL "$T/txt" && sum "second launch" && sum "component coroutine OK" && [ -f "$T/p/smoke-results.tar.gz" ] && ok "all passed" || bad "all passed"
LOSE='value 42' run; [ $? = 1 ] && sum "FAIL: one broken patch" && sum "ok:   second launch" && ok "a missing result fails, the rest still runs" || bad "missing line"
LOSE='probe button' run; [ $? = 1 ] && sum "FAIL: component probe button did not run" && ok "a probe that did not run is a failure" || bad "missing probe"
CRASH=struct run; [ $? = 1 ] && sum "FAIL: the game crashed in struct probe a; going on without FixtureStructs.dll" && sum "component image OK" && ok "a crash is named and the test goes on" || bad "struct crash"
CRASH=component run; [ $? = 1 ] && sum "crashed in component probe image" && sum "ok:   component arrays OK" && sum "struct a OK" && sum "ok:   second launch" && ok "results before a crash are kept" || bad "component crash"
DEAD=1 run; [ $? = 1 ] && sum "the game closed by itself" && [ -f "$T/p/smoke-results.tar.gz" ] && ok "logs are collected when nothing starts" || bad "dead"
run; sum "ok:   mod settings are saved when you leave" && sum "ok:   the game goes on after you return" && ok "leaving and returning is checked" || bad "background"
LOSE='Preferences Saved' run; [ $? = 1 ] && sum "FAIL: mod settings are not saved" && ok "settings that are not saved are a failure" || bad "background save"
INSTALL='Failure [X]' run; [ $? = 1 ] && sum "FAIL: install" && [ ! -f "$T/f/starts" ] && ok "failed install stops" || bad "install"
ANSWER=no run; [ $? = 2 ] && ! grep -q "uninstall" "$T/f/calls" && ok "asks before replacing anything" || bad "consent"
DAMAGE=1 run; [ $? = 2 ] && [ ! -f "$T/f/calls" ] && ok "damaged file refused" || bad "damage"
MORE='T2\tdevice\n' run; [ $? = 2 ] && ok "two devices need --serial" || bad "two devices"
echo "passed=$pass failed=$fail"; [ "$fail" = 0 ]
