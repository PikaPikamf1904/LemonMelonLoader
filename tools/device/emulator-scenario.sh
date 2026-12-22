#!/usr/bin/env bash
# Checks a patched NeonDrop APK end to end on the emulator. Each stage can be run alone, in this order:
#   clean      uninstall, delete the loader's files, install, first launch: assembly generation up to the first Update
#   play       press PLAY and tap in the game; the example mod must keep logging
#   resume     home button, then back: same process, mod still logging
#   relaunch   restart with cached assemblies: first Update again, no generation
#   compat     restart with LemonDiagnostics and the fixture mods (Compat/fixtures/build.sh): what desktop mods need works
#   structs    restart with FixtureStructs.dll: hooks and injected classes with IL2CPP structs work (ARM64 rules)
#   soak       play for --minutes (default 10) with touches and home/back: no crash, no restart, no memory growth
#   https      restart with FixtureHttps.dll: the loader's HTTPS check refuses every kind of bad certificate
#   quit       restart, press QUIT: the activity closes, preferences are saved, and the game starts again afterwards
#   repeat     --count launches (default 5) with cached assemblies: every one reaches the first Update
#   all        clean, play, resume, relaunch
#
# Usage: ADB=$(tools/device/emulator-setup.sh adb) tools/device/emulator-scenario.sh STAGE --apk FILE --mods DIR --out DIR
#   --mods: folder with PerformanceMonitorMod.dll, MelonLoader.Performance.dll and, for compat, LemonDiagnostics.dll (the
#           package's Examples/); compat, structs and https also need --fixtures .build/fixtures-bin/mods
# "clean" takes 30-45 minutes in software emulation. Screenshots (*.png) and logs go to --out; look at the screenshots,
# the script cannot judge a picture. Refuses anything but an emulator, unless --device SERIAL names a physical device; "clean"
# then replaces NeonDrop and its folder in /sdcard/MelonLoader on it, and play and quit ask you to press the buttons. Exit: 0 passed, 1 failed, 2 usage.
set -uo pipefail
STAGE="${1:-}"; [ $# -gt 0 ] && shift
APK=""; MODS=""; OUT=""; FIXTURES=""; MINUTES=10; COUNT=5; SERIAL=""; PKG=com.mycompany.neondrop
while [ $# -ge 2 ]; do case "$1" in --apk) APK="$2" ;; --mods) MODS="$2" ;; --out) OUT="$2" ;; --fixtures) FIXTURES="$2" ;; --minutes) MINUTES="$2" ;; --count) COUNT="$2" ;; --device) SERIAL="$2" ;; *) break ;; esac; shift 2; done
case "$STAGE" in clean|play|resume|relaunch|compat|structs|https|quit|repeat|soak|all) ;; *) STAGE="" ;; esac
[ -n "$STAGE" ] && [ -n "$OUT" ] && [ $# = 0 ] || { sed -n 2,22p "$0" | sed 's/^# \{0,1\}//' >&2; exit 2; }
export MSYS_NO_PATHCONV=1 # Git Bash would rewrite /sdcard to a Windows path; local paths must be relative there
A=("${ADB:-adb}"); [ -z "$SERIAL" ] || A+=(-s "$SERIAL"); WAIT="${SCENARIO_SLEEP:-sleep}"
DATA="/sdcard/MelonLoader/$PKG"; LOGS="$DATA/MelonLoader"; ACTIVITY="$PKG/com.unity3d.player.UnityPlayerGameActivity"
sh_() { "${A[@]}" shell "$@" 2>/dev/null | tr -d '\r'; }
ok() { echo "ok: $1"; }
die() { echo "FAIL: $1"; collect; exit 1; }
shot() { "${A[@]}" exec-out screencap -p > "$OUT/$1.png"; }
collect() { for f in Latest.log Latest-Bootstrap.log startup-status.log native-crash.log; do "${A[@]}" pull "$LOGS/$f" "$OUT/$STAGE-$f" >/dev/null 2>&1; done; }
app_pid() { sh_ "pidof $PKG"; }
telemetry() { sh_ "grep -c 'LemonPerformanceMonitor. frames' $LOGS/Latest.log"; }
no_crash() { [ -z "$(sh_ "ls $LOGS/native-crash.log")" ] || die "native-crash.log exists"; }

wait_update() { # seconds
  local t=0
  until [ -n "$(sh_ "grep -h 'first Update reached' $LOGS/Latest.log")" ]; do
    [ -n "$(app_pid)" ] || die "the app died during startup"
    [ -z "$(sh_ "grep -h 'MelonLoader is disabled for this launch' $LOGS/Latest-Bootstrap.log")" ] || die "the loader turned itself off"
    [ $t -lt "$1" ] || die "no first Update after $1 s"
    "$WAIT" 15; t=$((t + 15))
  done
}

wait_telemetry() { # text; the mod's OnUpdate must run again
  local before t=0; before="$(telemetry)"
  until [ "$(telemetry)" -gt "${before:-0}" ] 2>/dev/null; do
    [ $t -lt 180 ] || die "$1: the mod's OnUpdate stopped"
    "$WAIT" 5; t=$((t + 5))
  done
  ok "$1"
}

check_mod() {
  [ -n "$(sh_ "grep -h 'Support Module Loaded' $LOGS/Latest.log")" ] || die "no support module"
  [ -n "$(sh_ "grep -h '1 Mod loaded' $LOGS/Latest.log")" ] || die "the example mod was not loaded"
  ok "support module and example mod loaded"
}

# The example mod logs nothing by default, and the checks need its per-frame log lines.
telemetry_on() {
  sh_ "mkdir -p $DATA/UserData; printf '[LemonPerformance]\nFrameTimeTracking = true\nGcTelemetry = true\nTelemetryIntervalSeconds = 5.0\n' > $DATA/UserData/MelonPreferences.cfg" >/dev/null
}

launch() { sh_ "logcat -c; rm -f $LOGS/Latest.log $LOGS/Latest-Bootstrap.log; am start -n $ACTIVITY" >/dev/null; "$WAIT" 15; }

stage_clean() {
  [ -f "$APK" ] && [ -f "$MODS/PerformanceMonitorMod.dll" ] || { echo "ERROR: clean needs --apk and --mods" >&2; exit 2; }
  sh_ "am force-stop $PKG; pm uninstall $PKG; rm -rf $DATA; mkdir -p $DATA/Mods" >/dev/null
  "${A[@]}" push "$MODS/PerformanceMonitorMod.dll" "$MODS/MelonLoader.Performance.dll" "$DATA/Mods/" >/dev/null || die "push mods"
  "${A[@]}" push "$APK" /data/local/tmp/scenario.apk >/dev/null || die "push APK"
  case "$(sh_ "pm install -g /data/local/tmp/scenario.apk; rm /data/local/tmp/scenario.apk")" in *Success*) ;; *) die "install" ;; esac
  sh_ "appops set $PKG MANAGE_EXTERNAL_STORAGE allow" >/dev/null # "All files access", Android 11 and later
  telemetry_on; launch; wait_update 5400; ok "clean install: first Update reached"
  local n; n="$(sh_ "ls $LOGS/Il2CppAssemblies | grep -c '\\.dll'")"
  [ "${n:-0}" -ge 50 ] || die "only ${n:-0} generated assemblies"; ok "$n assemblies generated"
  check_mod; wait_telemetry "mod callbacks running"; no_crash; shot clean
}

stage_play() {
  local p w h; p="$(app_pid)"; [ -n "$p" ] || die "the app is not running"
  IFS=x read -r w h < <(sh_ "wm size" | sed -n 's/.*: *//p' | tail -1)
  shot play-before
  if [ -n "$SERIAL" ]; then
    echo ">>> On the device: press PLAY and play for a minute, then leave the game open."; "$WAIT" 75; shot play-after
    [ "$(app_pid)" = "$p" ] || die "the app died during play"
    cmp -s "$OUT/play-before.png" "$OUT/play-after.png" && die "the screen did not change"
    wait_telemetry "alive after a minute of play, mod callbacks running"; no_crash; return
  fi
  # Long presses: at an emulator's frame rate a short tap can fall between two frames.
  sh_ "input swipe $((w / 2)) $((h / 2)) $((w / 2)) $((h / 2)) 1500" >/dev/null; shot play-started
  sh_ "for x in 3 5 7; do input swipe \$((x * $w / 10)) $((h * 3 / 4)) \$((x * $w / 10)) $((h * 3 / 4)) 500; done" >/dev/null
  shot play-after
  [ "$(app_pid)" = "$p" ] || die "the app died during play"
  cmp -s "$OUT/play-before.png" "$OUT/play-started.png" && die "the screen did not change after PLAY"
  wait_telemetry "alive after touch input, mod callbacks running"; no_crash
}

stage_resume() {
  local p; p="$(app_pid)"; [ -n "$p" ] || die "the app is not running"
  sh_ "input keyevent 3" >/dev/null; "$WAIT" 15; [ "$(app_pid)" = "$p" ] || die "the app died in the background"
  sh_ "am start -n $ACTIVITY" >/dev/null; "$WAIT" 20; [ "$(app_pid)" = "$p" ] || die "the app was restarted, not resumed"
  wait_telemetry "home and back in the same process, mod callbacks running"; no_crash; shot resume
}

stage_relaunch() {
  sh_ "am force-stop $PKG" >/dev/null; telemetry_on; launch; wait_update 1200
  [ -z "$(sh_ "grep -h 'Writing assemblies' $LOGS/Latest.log")" ] || die "assemblies were generated again"
  ok "relaunch: first Update with cached assemblies"; check_mod; wait_telemetry "mod callbacks running"; no_crash; shot relaunch
}

stage_compat() {
  local f=LemonDiagnostics.dll x=(ADependent.dll AOtherGame.dll FixtureHelper.dll) p t=0 text
  [ -f "$MODS/$f" ] && [ -f "$FIXTURES/${x[0]}" ] || { echo "ERROR: compat needs --mods with $f and --fixtures" >&2; exit 2; }
  sh_ "am force-stop $PKG" >/dev/null; telemetry_on
  "${A[@]}" push "$MODS/$f" "${x[@]/#/$FIXTURES/}" "$DATA/Mods/" >/dev/null || die "push mods"
  launch; wait_update 1200
  until [ -n "$(sh_ "grep -h 'diag frames' $LOGS/Latest.log")" ]; do [ $t -lt 300 ] || die "no diagnostic frame report"; "$WAIT" 10; t=$((t + 10)); done
  shot compat; collect; text="$(sh_ "cat $LOGS/Latest.log")"
  sh_ "cd $DATA/Mods && rm -f $f ${x[*]}" >/dev/null # the other stages expect exactly one mod
  while IFS='|' read -r what want; do
    grep -qF -- "$want" <<<"$text" && ok "$what" || { echo "MISSING: $want"; p=1; }
  done <<'WANT'
game identified|Game Name: NeonDrop
developer identified|Game Developer: MyCompany
net6 x64 mod binary runs|diag callback first-update
Harmony on managed code|diag probe harmony-managed OK
Harmony on game code|diag probe harmony-il2cpp OK
run-time code generation|diag probe dynamic-code OK
Windows call fails cleanly|diag probe windows-call OK not available
starting a program fails cleanly|diag probe start-program OK not available
overlay drawn|diag probe overlay OK
helper found under its assembly name|fixture helper sees "Fixture Dependent" from assembly "ADependent"
one broken patch is skipped|fixture skipped BrokenPatch
the next patch still works|fixture dependent value 42
mod for another game refused|'BloonsTD6' by Ninja Kiwi
WANT
  [ -z "${p:-}" ] || die "compatibility checks missing"
  if grep -E 'probe .* FAIL' <<<"$text"; then die "a diagnostic probe failed"; fi
  no_crash
}

stage_structs() {
  local f=FixtureStructs.dll t=0 text n
  [ -f "$FIXTURES/$f" ] || { echo "ERROR: structs needs --fixtures with $f (GAME_REFS=... Compat/fixtures/build.sh)" >&2; exit 2; }
  sh_ "am force-stop $PKG" >/dev/null; telemetry_on
  "${A[@]}" push "$FIXTURES/$f" "$DATA/Mods/" >/dev/null || die "push mod"
  launch
  until text="$(sh_ "grep -h 'struct probe' $LOGS/Latest.log")"; grep -q 'hook-cost \(OK\|FAIL\)' <<<"$text"; do
    [ -n "$(app_pid)" ] || { echo "$text"; sh_ "rm -f $DATA/Mods/$f"; die "the app died in: $(tail -1 <<<"$text")"; }
    [ $t -lt 1200 ] || { sh_ "rm -f $DATA/Mods/$f"; die "the struct probes did not finish"; }
    "$WAIT" 10; t=$((t + 10))
  done
  sh_ "rm -f $DATA/Mods/$f" >/dev/null
  grep -v starting <<<"$text"
  n="$(grep -c ' OK' <<<"$text")"
  ! grep -q ' FAIL' <<<"$text" && [ "$n" -ge 8 ] || die "$n struct probes passed, 8 expected"
  wait_update 600; no_crash; ok "$n struct probes"
}

stage_https() {
  local f=FixtureHttps.dll t=0 text c missing=""
  [ -f "$FIXTURES/$f" ] || { echo "ERROR: https needs --fixtures with $f" >&2; exit 2; }
  sh_ "am force-stop $PKG" >/dev/null; telemetry_on
  "${A[@]}" push "$FIXTURES/$f" "$DATA/Mods/" >/dev/null || die "push mod"
  launch
  until text="$(sh_ "grep -h 'https probe' $LOGS/Latest.log")"; grep -q 'client-only' <<<"$text" && grep -q 'system-roots' <<<"$text"; do
    [ -n "$(app_pid)" ] && [ $t -lt 1200 ] || { echo "$text"; sh_ "rm -f $DATA/Mods/$f"; die "the HTTPS probes did not finish"; }
    "$WAIT" 10; t=$((t + 10))
  done
  sh_ "rm -f $DATA/Mods/$f" >/dev/null; echo "$text"
  for c in trusted untrusted-issuer self-signed expired not-yet-valid wrong-host-name damaged-signature client-only system-roots; do
    grep -q "https probe $c OK" <<<"$text" || missing="$missing $c"
  done
  [ -z "$missing" ] || die "HTTPS probes failed:$missing"
  wait_update 600; no_crash; ok "9 HTTPS probes"
}

shown() { sh_ "dumpsys activity activities" | grep -q "ActivityRecord{[^}]*$PKG/"; }

stage_quit() {
  local p new w h t=0
  sh_ "am force-stop $PKG" >/dev/null; telemetry_on; launch; wait_update 1200; wait_telemetry "mod callbacks running"
  p="$(app_pid)"; shown || die "the activity is not listed before QUIT"
  IFS=x read -r w h < <(sh_ "wm size" | sed -n 's/.*: *//p' | tail -1); shot quit-before
  if [ -n "$SERIAL" ]; then echo ">>> On the device: press QUIT in NeonDrop's menu now (3 minutes)."
  else sh_ "input swipe $((w / 2)) $((h * 21 / 32)) $((w / 2)) $((h * 21 / 32)) 1500" >/dev/null; fi
  while shown; do [ $t -lt 180 ] || { shot quit-after; die "the activity is still open $t s after QUIT"; }; "$WAIT" 5; t=$((t + 5)); done
  shot quit-after; ok "activity closed within $t s of QUIT"
  [ -n "$(sh_ "grep -h 'Preferences Saved' $LOGS/Latest.log")" ] || die "preferences were not saved"; ok "preferences saved"
  "$WAIT" 15; collect; no_crash
  # Android may keep the process of a closed app; what matters is that the game can be opened again.
  new="$(app_pid)"; echo "process after QUIT: ${new:-ended}"
  sh_ "am start -n $ACTIVITY" >/dev/null; "$WAIT" 30; new="$(app_pid)"; [ -n "$new" ] || die "the app died when opened again"
  [ "$new" = "$p" ] && echo "opened again in the same process" || wait_update 1200
  wait_telemetry "opened again after QUIT, mod callbacks running"; no_crash; shot quit-reopened
}

stage_repeat() {
  local i=0 line
  telemetry_on
  while [ $i -lt "$COUNT" ]; do
    i=$((i + 1)); sh_ "am force-stop $PKG" >/dev/null; "$WAIT" 3
    launch; wait_update 1200; no_crash
    [ -z "$(sh_ "grep -h 'Writing assemblies' $LOGS/Latest.log")" ] || die "launch $i generated assemblies again"
    line="$(sh_ "grep -h 'managed timeline' $LOGS/Latest.log")"; ok "launch $i of $COUNT ${line##*timeline }"
  done
}

rss_kb() { sh_ "grep VmRSS /proc/$1/status" | tr -dc 0-9; }

stage_soak() {
  local p w h i=0 first="" kb; p="$(app_pid)"; [ -n "$p" ] || die "the app is not running"
  IFS=x read -r w h < <(sh_ "wm size" | sed -n 's/.*: *//p' | tail -1)
  : > "$OUT/soak-memory.txt"
  while [ $i -lt "$MINUTES" ]; do
    i=$((i + 1))
    # The center holds PLAY in the menu, so a finished round starts again.
    sh_ "input swipe $((w / 2)) $((h / 2)) $((w / 2)) $((h / 2)) 1000; for x in 3 7 5; do input swipe \$((x * $w / 10)) $((h * 3 / 4)) \$((x * $w / 10)) $((h * 3 / 4)) 500; done" >/dev/null
    [ $((i % 5)) != 0 ] || sh_ "input keyevent 3; sleep 5; am start -n $ACTIVITY" >/dev/null
    "$WAIT" 45
    [ "$(app_pid)" = "$p" ] || die "the app died after $i minutes"
    kb="$(rss_kb "$p")"; echo "$i $kb" >> "$OUT/soak-memory.txt"
    [ $i -ne 2 ] || first="$kb" # the first minute still loads game content
    wait_telemetry "minute $i: $((${kb:-0} / 1024)) MB"
  done
  no_crash; shot soak
  [ -z "$first" ] || [ "$kb" -le $((first + 102400)) ] || die "memory grew from $((first / 1024)) to $((kb / 1024)) MB"
}

[ "$("${A[@]}" get-state 2>/dev/null | tr -d '\r')" = device ] || { echo "ERROR: no device" >&2; exit 2; }
[ -n "$SERIAL" ] || case "$(sh_ "getprop ro.kernel.qemu; getprop ro.boot.qemu")" in *1*) ;; *) echo "ERROR: not an emulator; refusing (a physical device needs --device SERIAL)" >&2; exit 2 ;; esac
mkdir -p "$OUT"
if [ "$STAGE" = all ]; then for STAGE in clean play resume relaunch; do "stage_$STAGE"; collect; done; else "stage_$STAGE"; collect; fi
echo "PASS: $STAGE"
