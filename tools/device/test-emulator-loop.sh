#!/usr/bin/env bash
# Tests for tools/device/emulator-loop.sh with a fake adb (no device, no real APK contents).
set -uo pipefail
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"; LOOP="$SCRIPT_DIR/emulator-loop.sh"
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
pass=0; fail=0; ok(){ echo "ok: $1"; pass=$((pass+1)); }; bad(){ echo "FAIL: $1"; fail=$((fail+1)); }
cat > "$T/adb" <<'FAKE'
#!/usr/bin/env bash
printf '%s\n' "$*" >> "$FAKE_LOG"
[ "${1:-}" = -s ] && shift 2
case "$1" in
  get-state) echo device ;;
  install) touch "$FAKE_STATE/installed"; echo Success ;;
  uninstall) rm -f "$FAKE_STATE/installed" ;;
  logcat) [ "${2:-}" = -d ] && cat "$FAKE_LOGCAT" ;;
  pull) printf '[Checkpoint] il2cpp_runtime_invoke hook attached\n' > "$3" ;;
  shell)
    shift
    case "$1" in
      getprop) case "$2" in ro.kernel.qemu) echo "$FAKE_QEMU" ;; ro.product.cpu.abilist) echo arm64-v8a ;; *) echo 34 ;; esac ;;
      pidof) if [ -f "$FAKE_STATE/installed" ] && [ ! -f "$FAKE_STATE/dead" ]; then echo 4242; fi ;;
      input) [ -n "${FAKE_DIE_ON_TAP:-}" ] && grep -q patched "$FAKE_LOG" && touch "$FAKE_STATE/dead"; true ;;
      grep) [ -z "${FAKE_HANG:-}" ] && case "$*" in *"first Update"*) echo "[Startup] first Update reached" ;; esac; true ;;
      wm) echo "Physical size: 1080x2400" ;;
      *) true ;;
    esac ;;
esac
FAKE
chmod +x "$T/adb"; : > "$T/patched.apk"; : > "$T/orig.apk"
printf '12-21 18:21:39.894 4504 4697 E Unity: Unable to find method X\n' > "$T/logcat"
run() { ( export ADB="$T/adb" FAKE_LOG="$T/log" FAKE_STATE="$T/st" FAKE_LOGCAT="$T/logcat" EMULATOR_LOOP_SLEEP=true; "$@" ); }
mkdir -p "$T/st"

out="$(run "$LOOP" --apk "$T/patched.apk" --out "$T/o0" 2>&1)"; rc=$?
[ $rc = 0 ] && grep -q "dry run" <<<"$out" && [ ! -s "$T/log" ] && ok "dry run touches nothing" || bad "dry run rc=$rc $out"

: > "$T/log"; out="$(FAKE_QEMU=0 run "$LOOP" --apk "$T/patched.apk" --out "$T/o1" --yes-install-on-emulator 2>&1)"; rc=$?
[ $rc = 2 ] && grep -q "not an Android emulator" <<<"$out" && ! grep -q "^install\|^uninstall" "$T/log" \
  && ok "refuses a physical device before installing" || bad "physical rc=$rc $out"

: > "$T/log"; rm -f "$T/st/"*; out="$(FAKE_QEMU=1 run "$LOOP" --apk "$T/patched.apk" --original "$T/orig.apk" --out "$T/o2" --idle 1 --taps 2 --settle 1 --yes-install-on-emulator 2>&1)"; rc=$?
[ $rc = 0 ] && grep -q "after_input=alive" "$T/o2/patched/alive.txt" && grep -q "after_idle=alive" "$T/o2/original/alive.txt" \
  && ok "original and patched both survive" || bad "alive rc=$rc $out"
grep -q "Unable to find method" "$T/o2/summary.txt" && grep -q "last checkpoint" "$T/o2/summary.txt" \
  && ok "summary carries first-failure markers and checkpoints" || bad "summary: $(cat "$T/o2/summary.txt")"
[ "$(grep -c '^install' "$T/log")" = 2 ] && [ "$(grep -c 'input swipe .* 1000$' "$T/log")" = 4 ] && ok "installs each variant, taps N times" || bad "calls: $(cat "$T/log")"

: > "$T/log"; rm -f "$T/st/"*; out="$(FAKE_QEMU=1 FAKE_DIE_ON_TAP=1 run "$LOOP" --apk "$T/patched.apk" --out "$T/o3" --idle 1 --taps 1 --settle 1 --yes-install-on-emulator 2>&1)"; rc=$?
[ $rc = 1 ] && grep -q "after_input=dead" "$T/o3/patched/alive.txt" && ok "death after input is reported (exit 1)" || bad "dead rc=$rc $out"

: > "$T/log"; rm -f "$T/st/"*; out="$(FAKE_QEMU=1 FAKE_HANG=1 run "$LOOP" --apk "$T/patched.apk" --out "$T/o4" --startup-timeout 30 --idle 1 --taps 1 --settle 1 --yes-install-on-emulator 2>&1)"; rc=$?
[ $rc = 1 ] && grep -q "startup=timeout" "$T/o4/patched/alive.txt" && grep -q "after_input=alive" "$T/o4/patched/alive.txt" \
  && ok "an app that hangs in startup but stays alive fails (exit 1)" || bad "hang rc=$rc $out"

rc=0; run "$LOOP" --apk "$T/nope.apk" >/dev/null 2>&1 || rc=$?; [ $rc = 2 ] && ok "missing APK exits 2" || bad "missing rc=$rc"
echo "passed=$pass failed=$fail"; [ "$fail" = 0 ]
