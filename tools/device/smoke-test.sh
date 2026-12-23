#!/usr/bin/env bash
# A few minutes on a connected Android device: does the loader start NeonDrop, and does what desktop mods need work?
#
#   ./smoke-test.sh [--serial SERIAL] [--yes]
#
# Works in Git Bash (Windows), Linux and macOS; needs only adb. It REPLACES NeonDrop and the folder
# /sdcard/MelonLoader/com.mycompany.neondrop on the device, and touches nothing else. Exit: 0 all passed, 1 not, 2 usage.
# A mod that crashes the game is named and removed, and the test goes on without it.
set -uo pipefail
cd "$(dirname "$0")" || exit 2
export MSYS_NO_PATHCONV=1
SERIAL=""; YES=0; PKG=com.mycompany.neondrop; WAIT="${SCENARIO_SLEEP:-sleep}"; OUT=smoke-results
while [ $# -gt 0 ]; do case "$1" in --serial) SERIAL="${2:-}"; shift ;; --yes) YES=1 ;; *) sed -n 2,8p "$0" | sed 's/^# \{0,1\}//' >&2; exit 2 ;; esac; shift; done
stop() { echo "ERROR: $1" >&2; exit 2; }
if [ -z "${ADB:-}" ]; then for ADB in ./platform-tools/adb.exe ./platform-tools/adb adb; do command -v "$ADB" >/dev/null && break; done; fi
command -v "$ADB" >/dev/null || stop "adb not found. Unpack Google's SDK Platform-Tools here, so that platform-tools/adb exists."
export ADB
sha256sum -c --quiet SHA256SUMS || stop "a file is damaged; download the package again"
if [ -z "$SERIAL" ]; then
  SERIAL="$("$ADB" devices | tr -d '\r' | awk '$2 == "device" { print $1 }')"
  [ "$(wc -w <<<"$SERIAL")" = 1 ] || { "$ADB" devices; stop "connect exactly one device with USB debugging allowed, or pass --serial"; }
fi
sh_() { "$ADB" -s "$SERIAL" shell "$@" 2>/dev/null </dev/null | tr -d '\r'; }
case "$(sh_ 'getprop ro.product.cpu.abilist')" in *arm64-v8a*) ;; *) stop "the device has no 64-bit ARM support" ;; esac
if [ $YES = 0 ]; then
  echo "This replaces NeonDrop and /sdcard/MelonLoader/$PKG on $(sh_ 'getprop ro.product.model'), including its game progress and mods."
  read -r -p "Type yes to continue: " answer; [ "$answer" = yes ] || exit 2
fi
[ ! -e "$OUT" ] || mv "$OUT" "$OUT-$(date +%Y%m%d-%H%M%S)"
mkdir -p "$OUT"
DATA="/sdcard/MelonLoader/$PKG"; LOG="$DATA/MelonLoader/Latest.log"; failed=0
say() { echo "$1" | tee -a "$OUT/summary.txt"; }
ok() { say "ok:   $1"; }
bad() { say "FAIL: $1"; failed=1; }
has() { grep -qF -- "$1" "$OUT/log.txt"; }
read_log() { sh_ "cat $LOG" > "$OUT/log.txt"; }
finish() {
  "$ADB" -s "$SERIAL" exec-out screencap -p > "$OUT/screen.png" 2>/dev/null
  bash ./export-logs.sh "$SERIAL" "$OUT/logs"; tar -czf smoke-results.tar.gz "$OUT"
  echo; [ $failed = 0 ] && echo "RESULT: all passed" || echo "RESULT: something failed"
  echo "Send smoke-results.tar.gz from this folder, also when everything passed."; exit $failed
}
# Waits until the log contains a text. 0: it does, 1: the game died, 2: too slow
wait_for() { # text, seconds
  local t=0
  while :; do
    read_log; ! has "$1" || return 0
    [ -n "$(sh_ "pidof $PKG")" ] || { read_log; return 1; }
    [ $t -lt "$2" ] || return 2
    [ $((t % 60)) != 45 ] || echo "      still working ($((t + 15)) s)"
    "$WAIT" 5; t=$((t + 5))
  done
}
launch() { sh_ "am force-stop $PKG; rm -f $LOG; am start -n $PKG/com.unity3d.player.UnityPlayerGameActivity" >/dev/null; "$WAIT" 8; }

{ for p in ro.product.model ro.soc.model ro.build.version.release ro.build.version.sdk; do echo "$p=$(sh_ "getprop $p")"; done; echo "page=$(sh_ 'getconf PAGE_SIZE')"; } > "$OUT/device.txt"
cp SHA256SUMS "$OUT/"
echo "Installing..."
sh_ "am force-stop $PKG; pm uninstall $PKG; rm -rf $DATA; mkdir -p $DATA/Mods" >/dev/null
"$ADB" -s "$SERIAL" push mods/. "$DATA/Mods/" >/dev/null || { bad "copy the mods"; finish; }
"$ADB" -s "$SERIAL" install -r -g NeonDrop.apk 2>&1 | tee "$OUT/install.txt" | grep -q Success || { bad "install (see TROUBLE in README.md)"; finish; }
sh_ "appops set $PKG MANAGE_EXTERNAL_STORAGE allow" >/dev/null # "All files access", Android 11 and later

echo "First launch. It prepares the game for mods, which takes minutes. Leave the device unlocked."
limit=900; goal="component probes finished"
while :; do
  launch; wait_for "$goal" $limit; state=$?
  # The last probe that started and has no result is the one that crashed.
  name="$(grep -oE '(struct|component) probe [a-z0-9-]+ (starting|OK|FAIL)' "$OUT/log.txt" | tail -1)"
  [ $state = 1 ] || break
  case "$name" in "struct probe "*starting) mod=FixtureStructs ;; "component probe "*starting) mod=FixtureComponents; goal="first Update reached" ;; *) break ;; esac
  [ ! -e "$OUT/crash-$mod.txt" ] || break
  bad "the game crashed in ${name% starting}; going on without $mod.dll"
  cp "$OUT/log.txt" "$OUT/crash-$mod.txt"; sh_ "rm -f $DATA/Mods/$mod.dll"; limit=300
done
case $state in 1) bad "the game closed by itself${name:+ after: $name}"; finish ;; esac
if has "first Update reached"; then ok "the game runs with the loader"; else bad "the loader did not reach the first frame"; finish; fi
"$WAIT" 10; read_log; cat "$OUT"/crash-*.txt >> "$OUT/log.txt" 2>/dev/null # with the results from before a crash

while IFS='|' read -r what text; do if has "$text"; then ok "$what"; else bad "$what (no line: $text)"; fi; done <<'WANT'
game code found by the loader|Support Module Loaded
Harmony on game code|diag probe harmony-il2cpp OK
code generation at run time|diag probe dynamic-code OK
library mod and a mod that uses it|fixture helper sees "Fixture Dependent" from assembly "ADependent"
one broken patch does not stop the next|fixture dependent value 42
mod with a missing library is skipped, the others load|Skipped 'AMissingLibrary.dll'
mod for another game is refused|'BloonsTD6' by Ninja Kiwi
WANT
for group in "component:component button arrays image several-targets native-hook native-callback component-update coroutine" \
  "struct:"; do
  kind="${group%%:*}"; lines="$(grep -E "$kind probe [a-z0-9-]+ (OK|FAIL)" "$OUT/log.txt")"
  for name in ${group#*:}; do grep -qE "$kind probe $name (OK|FAIL)" <<<"$lines" || bad "$kind probe $name did not run"; done
  while read -r line; do case "$line" in "") ;; *" OK"*) ok "$kind ${line##*probe }" ;; *) bad "$kind ${line##*probe }" ;; esac; done <<<"$lines"
  [ -n "$lines" ] || bad "no $kind probe ran"
done
"$ADB" -s "$SERIAL" exec-out screencap -p > "$OUT/first-launch.png" 2>/dev/null; cp "$OUT/log.txt" "$OUT/first-launch.txt"

echo "Second launch (should be much faster)."
sh_ "rm -f $DATA/Mods/FixtureStructs.dll $DATA/Mods/FixtureComponents.dll"
launch; wait_for "first Update reached" 180
case $? in 0) has "Writing assemblies" && bad "the second launch prepared the game again" || ok "second launch" ;; 1) bad "the game closed by itself on the second launch" ;; *) bad "the second launch did not reach the first frame in 3 minutes" ;; esac
if [ $failed = 0 ]; then echo ">>> On the device: press PLAY and play for 30 seconds."; else echo ">>> On the device: press PLAY and play for 30 seconds, if the game is open."; fi
"$WAIT" 35
[ -n "$(sh_ "pidof $PKG")" ] && ok "still running after playing" || bad "the game closed by itself while playing"
echo "Leaving the game and returning to it."
game="$(sh_ "pidof $PKG")"; saved() { read_log; grep -cF "Preferences Saved!" "$OUT/log.txt"; }; before="$(saved)"
sh_ "input keyevent KEYCODE_HOME" >/dev/null; "$WAIT" 6
[ "$(saved)" -gt "$before" ] && ok "mod settings are saved when you leave the game" || bad "mod settings are not saved when you leave the game"
sh_ "am start -n $PKG/com.unity3d.player.UnityPlayerGameActivity" >/dev/null; "$WAIT" 10
[ -n "$game" ] && [ "$(sh_ "pidof $PKG")" = "$game" ] && ok "the game goes on after you return" || bad "the game closed while it was in the background"
[ -z "$(sh_ "ls $DATA/MelonLoader/native-crash.log")" ] && ok "no crash file" || bad "a crash file exists"
finish
