#!/usr/bin/env bash
# Tests for emulator-metrics.py with synthetic result folders.
set -uo pipefail
M="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/emulator-metrics.py"; T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
pass=0; fail=0; ok(){ echo "ok: $1"; pass=$((pass+1)); }; bad(){ echo "FAIL: $1"; fail=$((fail+1)); cat "$T/out"; }
make() { # dir total peak
  mkdir -p "$T/$1"
  printf '02:00 +0:15 stage "x" for 0:01, app memory %s MB, device\n02:00 +0:30 stage "x" for 0:01, app memory 90 MB\n02:01 +%s first Update reached; startup finished\n' "$3" "$2" > "$T/$1/relaunch-startup-status.log"
}
make a 2:00 400; make b 1:00 300; make hour 1:02:05 500; mkdir "$T/empty"
echo '[1] [Startup] managed timeline (ms): preferences=2500 mods=100 total=2600' > "$T/b/relaunch-Latest.log"
printf '1 102400\n2 204800\n3 204800\n' > "$T/b/soak-memory.txt"
want() { grep -qF -- "$2" "$T/out" && ok "$1" || bad "$1"; }
python3 -I "$M" "$T/a" "$T/b" > "$T/out" 2>&1
want "startup time" "first frame (s) | 120 | 60 | -50% |"; want "peak memory, not the last" "startup (MB) | 400 | 300 | -25% |"
want "value missing before" "preferences (s) | not recorded | 2.5 |"; want "soak memory" "highest memory (MB) | not recorded | 200 |"
python3 -I "$M" "$T/hour" "$T/a" > "$T/out" 2>&1; want "startup over an hour" "| 3725 | 120 |"
python3 -I "$M" "$T/empty" "$T/empty" > "$T/out" 2>&1 && bad "no results is an error" || ok "no results is an error"
echo "passed=$pass failed=$fail"; [ "$fail" = 0 ]
