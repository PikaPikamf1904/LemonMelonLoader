#!/usr/bin/env bash
# Compares two builds of the NeonDrop test APK on one device: launch time, memory and CPU, alternating before/after.
#
#   tools/perf/compare-apks.sh --before OLD.apk --after NEW.apk --out DIR [-s SERIAL] [--rounds 2] [--runs 3] [--seconds 60]
#
# Works on a tablet (USB debugging on) and on the emulator, from Linux, macOS or Git Bash on Windows; needs only adb.
# It installs over the existing app and never uninstalls it or clears its data: saves, mods and generated assemblies stay.
# Only the loader's own program files are deleted at each switch, because the loader does not replace files that are newer
# than its build. NeonDrop only. If the installed app has another signature, the install is refused and nothing changes.
# Each round measures both builds: one launch that is not counted, then --runs launches; --seconds in the menu after each.
# Results: DIR/results.csv, and a table of medians. Exit: 0 measured, 1 a run failed, 2 usage.
set -uo pipefail
export MSYS_NO_PATHCONV=1 # Git Bash would rewrite /sdcard to a Windows path
BEFORE=""; AFTER=""; OUT=""; ROUNDS=2; RUNS=3; SECS=60; LIMIT=3600; SERIAL=""
while [ $# -ge 2 ]; do case "$1" in --before) BEFORE="$2" ;; --after) AFTER="$2" ;; --out) OUT="$2" ;; --rounds) ROUNDS="$2" ;;
  --runs) RUNS="$2" ;; --seconds) SECS="$2" ;; --limit) LIMIT="$2" ;; -s) SERIAL="$2" ;; *) break ;; esac; shift 2; done
[ $# = 0 ] && [ -n "$OUT" ] && [ -f "$BEFORE" ] && [ -f "$AFTER" ] || { sed -n 2,13p "$0" | sed 's/^# \{0,1\}//' >&2; exit 2; }
A=("${ADB:-adb}"); [ -z "$SERIAL" ] || A+=(-s "$SERIAL")
PAUSE="${SCENARIO_SLEEP:-sleep}"; PKG=com.mycompany.neondrop; ML="/sdcard/MelonLoader/$PKG/MelonLoader"
sh_() { "${A[@]}" shell "$@" 2>/dev/null </dev/null | tr -d '\r'; }
die() { echo "FAIL: $1" >&2; exit 1; }
[ "$("${A[@]}" get-state 2>/dev/null | tr -d '\r')" = device ] || { echo "ERROR: no single authorized device; see adb devices, or pass -s SERIAL" >&2; exit 2; }
mkdir -p "$OUT"; CSV="$OUT/results.csv"
KIND=device; case "$(sh_ 'getprop ro.kernel.qemu; getprop ro.boot.qemu')" in *1*) KIND=emulator ;; esac
sh_ 'getprop ro.product.model; getprop ro.build.version.release; getconf PAGE_SIZE; dumpsys battery | grep -E "level|temperature|powered"' > "$OUT/$KIND.txt"
echo "build,round,run,first_update_s,startup_cpu_s,peak_mb,idle_mb,idle_cpu_percent" > "$CSV"

first_update() { sh_ "grep -h 'first Update reached' $ML/Latest.log" | sed -n 's/^\[\([0-9:.]*\)\].*/\1/p' | head -1; }
cpu() { sh_ "cat /proc/$1/stat" | sed 's/.*) //' | awk '{print $12 + $13}'; } # clock ticks, 100 per second on Android
status() { sh_ "grep $2 /proc/$1/status" | tr -dc 0-9; }

launch() { # leaves P (process) and T0 (clock before the start)
  sh_ "am force-stop $PKG; rm -f $ML/Latest.log"; "$PAUSE" 5
  T0="$(sh_ "date +%H:%M:%S.%N; am start -n $PKG/com.unity3d.player.UnityPlayerGameActivity >/dev/null" | head -1)"
  local t=0 host; host="$(date +%s)"
  until UP="$(first_update)"; [ -n "$UP" ]; do
    [ $t -lt "$LIMIT" ] || die "$1: no first frame after $LIMIT s"
    "$PAUSE" 3; t=$((t + 3))
    P="$(sh_ "pidof $PKG")"; [ -n "$P" ] || [ $t -lt 60 ] || die "$1: the app is not running"
  done
  WAITED=$(($(date +%s) - host))
  P="$(sh_ "pidof $PKG")"; [ -n "$P" ] || die "$1: the app died"
}

install() { # build, apk
  sh_ "am force-stop $PKG"
  "${A[@]}" install -r -g "$2" 2>&1 | grep -q Success || die "$1: install refused (another signature? nothing was removed)"
  sh_ "appops set $PKG MANAGE_EXTERNAL_STORAGE allow" # "All files access" on Android 11+, where the loader keeps its files
  # Config.cfg and Il2CppAssemblies are results of the generator, not program files; without them it would run again.
  sh_ "cd $ML && rm -rf net8 net35 Dependencies/SupportModules && find Dependencies/Il2CppAssemblyGenerator -type f ! -name '*.cfg' -exec rm -f {} +"
}

measure() { # build round run
  launch "$1"
  local took c0 c1 peak idle
# The log may use another time zone than the shell. Zones differ by quarter hours, so take the rest of that and add
  # the quarter hours this computer waited.
  took="$(awk -v a="$T0" -v b="$UP" -v w="$WAITED" 'function s(t, p) { split(t, p, ":"); return p[1] * 3600 + p[2] * 60 + p[3] }
    BEGIN { d = (s(b) - s(a) + 86400) % 900; if (w > d) d += 900 * int((w - d) / 900 + 0.5); printf "%.2f", d }')"
  c0="$(cpu "$P")"; peak="$(status "$P" VmHWM)"
  "$PAUSE" "$SECS"
  [ "$(sh_ "pidof $PKG")" = "$P" ] || die "$1: the app died while idle"
  c1="$(cpu "$P")"; idle="$(status "$P" VmRSS)"
  awk -v OFS=, -v b="$1" -v r="$2" -v n="$3" -v t="$took" -v c0="$c0" -v c1="$c1" -v p="$peak" -v i="$idle" -v s="$SECS" \
    'BEGIN { print b, r, n, t, sprintf("%.2f", c0 / 100), int(p / 1024), int(i / 1024), sprintf("%.1f", c1 > c0 && s > 0 ? (c1 - c0) / s : 0) }' | tee -a "$CSV"
  "${A[@]}" pull "$ML/Latest.log" "$OUT/$1-$2-$3.log" >/dev/null 2>&1
}

for round in $(seq "$ROUNDS"); do
  # The order turns around each round, so warming up or a filling cache does not always favor the same build.
  if [ $((round % 2)) = 1 ]; then order="before after"; else order="after before"; fi
  for build in $order; do
    if [ $build = before ]; then install before "$BEFORE"; else install after "$AFTER"; fi
    launch "$build"; echo "$build round $round: warmed up"
    for run in $(seq "$RUNS"); do measure "$build" "$round" "$run"; done
  done
done
sh_ "am force-stop $PKG"

echo; echo "Measured on: $KIND ($(head -1 "$OUT/$KIND.txt")). Medians, lowest-highest."
[ $KIND = device ] || echo "Emulator results do not predict a device."
awk -F, 'NR == 1 { for (i = 4; i <= NF; i++) name[i] = $i; cols = NF; next } { n[$1]++; for (i = 4; i <= NF; i++) v[$1, i, n[$1]] = $i + 0 }
function med(b, c, k, i, j, x, a) { k = n[b]; for (i = 1; i <= k; i++) { x = v[b, c, i]; for (j = i - 1; j > 0 && a[j] > x; j--) a[j + 1] = a[j]; a[j + 1] = x }
  lo = a[1]; hi = a[k]; return k % 2 ? a[(k + 1) / 2] : (a[k / 2] + a[k / 2 + 1]) / 2 }
END { print "| | before | after | change |"; print "|---|---|---|---|"
  for (c = 4; c <= cols; c++) { x = med("before", c); xs = lo "-" hi; y = med("after", c); ys = lo "-" hi
    printf "| %s | %s (%s) | %s (%s) | %s |\n", name[c], x, xs, y, ys, x ? sprintf("%+.0f%%", (y - x) / x * 100) : "" } }' "$CSV" | tee "$OUT/summary.md"
