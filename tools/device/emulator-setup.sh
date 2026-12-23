#!/usr/bin/env bash
# Android emulator for machines without KVM (cloud containers): Android 9 arm64 in software emulation.
#
#   tools/device/emulator-setup.sh install    download (about 680 MB, checksums pinned), unpack, create the AVD
#   tools/device/emulator-setup.sh start      start it in the background; the first boot takes about 4 minutes
#   tools/device/emulator-setup.sh prepare    wait for the boot, then settings the game needs (focus, screen on)
#   tools/device/emulator-setup.sh status     one line
#   tools/device/emulator-setup.sh stop       shut it down (the installed app and its data are kept)
#   tools/device/emulator-setup.sh wipe       like start, with an empty data partition
#
# Files: $EMULATOR_HOME (default .build/emulator, about 7 GB once booted). Port: $EMULATOR_PORT (default 5554).
# Other scripts use it with ADB="$(tools/device/emulator-setup.sh adb)": an adb that reconnects when the slow guest
# shows as offline, and only ever talks to this emulator. Newer emulators refuse arm64 guests on x86-64, and the
# API 30 image does not boot this way, so keep these versions.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
E="${EMULATOR_HOME:-$ROOT/.build/emulator}"; PORT="${EMULATOR_PORT:-5554}"; AVD=lemon28
BASE=https://dl.google.com/android/repository
export ANDROID_SDK_ROOT="$E/sdk" ANDROID_AVD_HOME="$E/avd"
A="$E/adb"

fetch() { # url sha256 target-dir
  local f; f="$E/dl/$(basename "$1")"
  if [ ! -e "$3" ]; then
    [ -f "$f" ] || { curl -sSfL --retry 3 -o "$f.part" "$BASE/$1" && mv "$f.part" "$f"; }
    echo "$2  $f" | sha256sum -c --quiet - || { rm -f "$f"; echo "ERROR: checksum mismatch: $1" >&2; return 1; }
    mkdir -p "$(dirname "$3")"; unzip -q -o "$f" -d "$(dirname "$3")"
    rm -f "$f"
  fi
}

# Two byte edits to the local copies; without them the guest does not boot or its media services crash in a loop.
patch_copies() {
  python3 -I - "$E/sdk/emulator/qemu/linux-x86_64/qemu-system-aarch64-headless" \
    "$E/sdk/system-images/android-28/default/arm64-v8a/kernel-ranchu" <<'PY'
import os, sys
def edit(path, offset, old, new):
    data = bytearray(open(path, 'rb').read())
    offset = data.find(old) if offset is None else offset
    if data[offset:offset + len(new)] == new or (offset < 0 and data.find(new) >= 0):
        return
    if offset < 0 or data[offset:offset + len(old)] != old:
        sys.exit(f'ERROR: unexpected content in {path}')
    data[offset:offset + len(new)] = new
    mode = os.stat(path).st_mode
    open(path + '.new', 'wb').write(data); os.chmod(path + '.new', mode); os.replace(path + '.new', path)
# QEMU's code generator miscompiles guest vector code when the host has AVX: always take its non-AVX path (je -> jmp).
edit(sys.argv[1], 0x394b7, b'\x74\x24', b'\xeb\x24')
# This emulator reads the kernel version from the file and does not accept 4.4.302.
edit(sys.argv[2], None, b'Linux version 4.4.302', b'Linux version 4.4.124')
PY
}

install() {
  mkdir -p "$E/dl" "$E/sdk/platforms" "$E/avd/$AVD.avd"
  fetch emulator-linux-6466327.zip 879ed7bbfa6390ce628a17ede5b23803c885d9804d46d32fea00e6dbe985d507 "$E/sdk/emulator" & local p1=$!
  fetch platform-tools_r37.0.4-linux.zip dc3b78d8707b2163a510bc6a4715315e7735df71282d5112544fceeb96ad9ec8 "$E/sdk/platform-tools" & local p2=$!
  fetch sys-img/android/arm64-v8a-28_r02.zip 86844d2edf6ba7c7f11261f6be3fb37788c985cfcf3b8924cfe9f57a1ccbc0a9 "$E/sdk/system-images/android-28/default/arm64-v8a" & local p3=$!
  wait $p1; wait $p2; wait $p3
  patch_copies
  printf 'avd.ini.encoding=UTF-8\npath=%s\ntarget=android-28\n' "$E/avd/$AVD.avd" > "$E/avd/$AVD.ini"
  # A small screen: every pixel is drawn in software.
  cat > "$E/avd/$AVD.avd/config.ini" <<CFG
AvdId=$AVD
abi.type=arm64-v8a
hw.cpu.arch=arm64
hw.cpu.ncore=4
hw.ramSize=4096
vm.heapSize=512
hw.lcd.width=360
hw.lcd.height=640
hw.lcd.density=120
hw.lcd.vsync=20
hw.gpu.enabled=yes
hw.gpu.mode=swiftshader_indirect
hw.keyboard=yes
hw.audioInput=no
hw.audioOutput=no
hw.camera.back=none
hw.camera.front=none
hw.gps=no
hw.accelerometer=no
hw.gyroscope=no
hw.sensors.orientation=no
hw.sensors.proximity=no
hw.sensors.light=no
hw.sensors.pressure=no
hw.sensors.humidity=no
hw.sensors.magnetic_field=no
hw.sensors.temperature=no
disk.dataPartition.size=6G
image.sysdir.1=system-images/android-28/default/arm64-v8a/
tag.id=default
showDeviceFrame=no
fastboot.forceColdBoot=yes
CFG
  cat > "$A" <<ADB
#!/usr/bin/env bash
D="$E/sdk/platform-tools/adb"
for _ in 1 2 3 4 5 6; do
  [ "\$(timeout 5 "\$D" -s emulator-$PORT get-state 2>/dev/null)" = device ] && break
  timeout 5 "\$D" reconnect offline >/dev/null 2>&1; sleep 3
done
exec "\$D" -s emulator-$PORT "\$@"
ADB
  chmod +x "$A"; echo "installed in $E"
}

pid() { local p; p="$(cat "$E/emulator.pid" 2>/dev/null)" && [ -n "$p" ] && grep -qa "$AVD" "/proc/$p/cmdline" 2>/dev/null && echo "$p"; }

start() {
  [ -x "$A" ] || { echo "ERROR: run '$0 install' first" >&2; exit 2; }
  if p="$(pid)"; then echo "already running (pid $p)"; return; fi
  # GLESDynamicVersion gives GLES 3.0, which NeonDrop needs. The emulator execs qemu, so the pid stays valid.
  setsid nohup "$E/sdk/emulator/emulator" -avd $AVD -no-window -no-audio -no-boot-anim -no-snapshot "$@" -accel off \
    -gpu swiftshader_indirect -memory 4096 -cores 4 -port "$PORT" -feature -VirtioInput,-MultiDisplay,GLESDynamicVersion \
    > "$E/emulator.log" 2>&1 < /dev/null &
  echo $! > "$E/emulator.pid"; echo "started (pid $!), log $E/emulator.log"
  # Emulation is too slow for Android's watchdog, which would restart the system again and again. Ends with the emulator.
  setsid nohup "$ROOT/tools/device/hold-watchdog.py" "$A" "emulator-$PORT" > "$E/hold-watchdog.log" 2>&1 < /dev/null &
}

prepare() {
  local t=0
  until [ "$(timeout 40 "$A" shell getprop sys.boot_completed 2>/dev/null | tr -d '\r')" = 1 ]; do
    pid >/dev/null || { echo "ERROR: the emulator is not running; see $E/emulator.log" >&2; exit 1; }
    sleep 5; t=$((t + 5)); [ $t -lt 1200 ] || { echo "ERROR: not booted after 20 minutes" >&2; exit 1; }
  done
  "$A" root >/dev/null; sleep 3
  # A dialog on top takes the window focus, and Unity does not run its loop without it.
  # On a busy host Android's watchdog restarts the system over and over, and these commands then wait forever.
  local rc=0; timeout 900 "$A" shell 'settings put global hide_error_dialogs 1; settings put system screen_off_timeout 2147483647
    svc power stayon true; input keyevent 224; wm dismiss-keyguard; logcat -G 8M
    for p in messaging calendar deskclock email printspooler traceur contacts gallery3d music quicksearchbox camera2 \
             bluetooth stk smspush managedprovisioning providers.calendar inputmethod.latin; do
      pm disable-user --user 0 com.android.$p; done' >/dev/null 2>&1 || rc=$?
  [ $rc != 124 ] || { echo "ERROR: Android does not respond (restarting?). Leave the host idle and use: stop, wipe, prepare" >&2; exit 1; }
  # The slow boot can leave a "System UI isn't responding" dialog in front. Restarting its process closes it.
  t=0
  while "$A" shell dumpsys window 2>/dev/null | grep "mCurrentFocus" | grep -q "Not Responding\|Application Error"; do
    "$A" shell 'kill $(pidof com.android.systemui)' || true; sleep 15; t=$((t + 1))
    [ $t -lt 10 ] || { echo "ERROR: a system dialog keeps the focus" >&2; exit 1; }
  done
  # After a slow boot the shared storage can appear minutes after "boot completed".
  t=0
  until "$A" shell 'mkdir -p /sdcard/MelonLoader && ls -d /sdcard/MelonLoader' 2>/dev/null | grep -q '^/sdcard'; do
    sleep 5; t=$((t + 5)); [ $t -lt 600 ] || { echo "ERROR: no shared storage; Android restarted during boot. Use: stop, wipe, prepare" >&2; exit 1; }
  done
  echo "ready: $("$A" shell uptime | tr -d '\r')"
}

case "${1:-}" in
  install) install ;;
  start) start ;;
  wipe) start -wipe-data ;;
  prepare) prepare ;;
  adb) echo "$A" ;;
  status) if p="$(pid)"; then echo "running (pid $p), boot_completed=$(timeout 40 "$A" shell getprop sys.boot_completed 2>/dev/null | tr -d '\r')"; else echo "not running"; exit 1; fi ;;
  stop) p="$(pid)" || { echo "not running"; exit 0; }
        timeout 60 "$A" shell sync || true; timeout 20 "$A" emu kill || true
        for _ in $(seq 30); do pid >/dev/null || { echo stopped; exit 0; }; sleep 1; done; kill "$p"; echo "killed $p" ;;
  *) sed -n 2,15p "$0" | sed 's/^# \{0,1\}//' >&2; exit 2 ;;
esac
