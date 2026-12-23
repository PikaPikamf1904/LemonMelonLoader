#!/usr/bin/env bash
# Tests for tools/device/emulator-scenario.sh with a fake adb (no emulator).
set -uo pipefail
RUN="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/emulator-scenario.sh"
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
pass=0; fail=0; ok(){ echo "ok: $1"; pass=$((pass+1)); }; bad(){ echo "FAIL: $1"; fail=$((fail+1)); }
cat > "$T/adb" <<'FAKE'
#!/usr/bin/env bash
n() { local c; c=$(($(cat "$FAKE/$1" 2>/dev/null || echo 0) + 1)); echo $c > "$FAKE/$1"; echo $c; }
echo "$*" >> "$FAKE/log"
[ "$1" != -s ] || shift 2
case "$1" in
  get-state) echo device ;;
  exec-out) if [ -n "${FROZEN:-}" ]; then echo same; else n shot; fi ;;
  shell) case "$2" in
    getprop*) echo "${QEMU:-1}" ;;
    pidof*) if [ -n "${RESTARTED:-}" ] && grep -q "keyevent 3" "$FAKE/log"; then echo 43; else echo 42; fi ;;
    "wm size") echo "Physical size: 360x640" ;;
    *"grep -c 'LemonPerf"*) if [ -n "${NOMOD:-}" ]; then echo 5; else n tel; fi ;;
    *"grep -c '"*dll*) echo "${ASM:-72}" ;;
    *native-crash.log*) [ -n "${CRASH:-}" ] && echo native-crash.log ;;
    *"first Update reached"*|*"Support Module Loaded"*|*"1 Mod loaded"*) echo yes ;;
    *"Writing assemblies"*) [ -n "${REGEN:-}" ] && echo yes ;;
    *"grep -h 'diag frames'"*) echo yes ;;
    *"grep -h 'struct probe'"*) for p in small-return small-parameters large-parameter large-return large-return-replaced injected-class injected-fields hook-cost; do
      echo "struct probe $p starting"; [ "$p" = "${BADSTRUCT:-}" ] && echo "struct probe $p FAIL x" || echo "struct probe $p OK"; done ;;
    *"grep -h 'https probe'"*) for p in trusted untrusted-issuer self-signed expired not-yet-valid wrong-host-name damaged-signature client-only system-roots; do
      [ "$p" = "${BADCERT:-}" ] && echo "https probe $p FAIL x" || echo "https probe $p OK"; done ;;
    "dumpsys activity"*) if [ -n "${STUCK:-}" ] || ! grep -q "input swipe 180 420" "$FAKE/log"; then echo "ActivityRecord{1 u0 com.mycompany.neondrop/.X t1}"; fi ;;
    *"Preferences Saved"*) [ -z "${UNSAVED:-}" ] && echo yes ;;
    *VmRSS*) echo "VmRSS: $((400000 + ${GROW:-0} * $(n rss))) kB" ;;
    "cat "*Latest.log) sed -n "/^stage_compat/,/^WANT/{s/^[^|]*|//;/\(Game\|diag\|fixture\|by Ninja\)/p}" "$RUN_SCRIPT" | grep -v "${LACKS:-nothing-lacks}"; echo "${EXTRA:-}" ;;
    *"pm install"*) echo Success ;;
  esac ;;
esac
true
FAKE
chmod +x "$T/adb"; touch "$T/ADependent.dll" "$T/FixtureStructs.dll" "$T/FixtureHttps.dll" "$T/LemonDiagnostics.dll" "$T/a.apk" "$T/PerformanceMonitorMod.dll" "$T/MelonLoader.Performance.dll"
run() { # stage; environment selects the fault
  rm -rf "$T/st"; mkdir "$T/st"
  RUN_SCRIPT="$RUN" FAKE="$T/st" ADB="$T/adb" SCENARIO_SLEEP=true "$RUN" "$1" --apk "$T/a.apk" --mods "$T" --fixtures "$T" --out "$T/out" --minutes 3 ${EXTRA_ARGS:-} >"$T/txt" 2>&1
}
expect() { local want="$1" name="$2" text="$3" rc="$4"; [ "$rc" = "$want" ] && grep -q "$text" "$T/txt" && ok "$name" || bad "$name rc=$rc: $(cat "$T/txt")"; }
run all; expect 0 "all stages pass" "PASS" $?
QEMU=0 run clean; expect 2 "refuses a physical device" "not an emulator" $?
grep -q "uninstall\|install" "$T/st/log" && bad "touched a physical device" || ok "physical device left alone"
ASM=3 run clean; expect 1 "too few assemblies" "only 3 generated" $?
FROZEN=1 run play; expect 1 "unchanged screen after PLAY" "did not change" $?
NOMOD=1 run play; expect 1 "mod callbacks stopped" "OnUpdate stopped" $?
CRASH=1 run play; expect 1 "native crash" "native-crash.log exists" $?
RESTARTED=1 run resume; expect 1 "new process after home" "died in the background" $?
REGEN=1 run relaunch; expect 1 "generation on relaunch" "generated again" $?
run compat; expect 0 "compat passes" "PASS: compat" $?
LACKS="value 42" run compat; expect 1 "a missing compat line fails" "MISSING: fixture dependent value 42" $?
EXTRA="diag probe overlay FAIL x" run compat; expect 1 "a failed probe fails" "diagnostic probe failed" $?
run structs; expect 0 "struct probes pass" "PASS: structs" $?
BADSTRUCT=large-return run structs; expect 1 "a failed struct probe fails" "7 struct probes passed" $?
run https; expect 0 "HTTPS probes pass" "PASS: https" $?
BADCERT=expired run https; expect 1 "an accepted bad certificate fails" "probes failed: expired" $?
run quit; expect 0 "quit passes" "PASS: quit" $?
STUCK=1 run quit; expect 1 "an activity that stays open fails" "still open" $?
UNSAVED=1 run quit; expect 1 "unsaved preferences fail" "not saved" $?
run soak; expect 0 "soak passes" "PASS: soak" $?
GROW=120000 run soak; expect 1 "growing memory fails" "memory grew" $?
NOMOD=1 run soak; expect 1 "soak: mod callbacks stopped" "OnUpdate stopped" $?
run repeat; expect 0 "repeated launches pass" "launch 5 of 5" $?
CRASH=1 run repeat; expect 1 "a crash during repeated launches fails" "native-crash.log exists" $?
QEMU=0 EXTRA_ARGS="--device T1" run clean; expect 0 "a named physical device is used" "PASS: clean" $?
grep -v "^-s T1" "$T/st/log" && bad "a command without the serial" || ok "every command names the device"
QEMU=0 EXTRA_ARGS="--device T1" run play; expect 0 "play asks the person" "press PLAY" $?
QEMU=0 STUCK=1 EXTRA_ARGS="--device T1" run quit; expect 1 "quit asks the person and still fails when open" "press QUIT" $?
run bogus; expect 2 "unknown stage" "Usage" $?
echo "passed=$pass failed=$fail"; [ "$fail" = 0 ]
