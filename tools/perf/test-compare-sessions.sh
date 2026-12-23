#!/usr/bin/env bash
# Tests for compare-sessions.py with generated recordings.
set -uo pipefail
C="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/compare-sessions.py"; T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
pass=0; fail=0; ok(){ echo "ok: $1"; pass=$((pass+1)); }; bad(){ echo "FAIL: $1"; fail=$((fail+1)); cat "$T/out"; }
python3 -I - "$T" <<'PY'
import random, sys
def session(name, seed, base, frames=6000, extra=""):
    r = random.Random(seed)
    with open(f"{sys.argv[1]}/{name}.csv", "w") as f:
        f.write("# lemon-session 1\n# label test\n")
        drift = 0
        for i in range(frames):
            if i % 300 == 0: drift = r.gauss(0, base * .05)   # neighbouring frames are alike
            f.write(f"f,{max(1, base + drift + r.gauss(0, base * .1)):.3f}\n")
        f.write("s,60.0,1.0,1,1,1,1,0\n" + extra)
session("a1", 1, 16); session("a2", 2, 16); session("same", 3, 16); session("fast", 4, 12); session("slow", 5, 20)
session("short", 6, 16, 400); session("lost", 7, 16, extra="# dropped\n")
PY
run() { python3 -I "$C" "$@" >"$T/out" 2>&1; }
run --before "$T/a1.csv" "$T/a2.csv" --after "$T/fast.csv"; [ $? = 0 ] && grep -q "^median.*faster" "$T/out" && ok "faster is found" || bad "faster"
run --before "$T/a1.csv" "$T/a2.csv" --after "$T/slow.csv"; [ $? = 0 ] && grep -q "^median.*slower" "$T/out" && ok "slower is found" || bad "slower"
run --before "$T/a1.csv" "$T/a2.csv" --after "$T/same.csv"; [ $? = 0 ] && grep -q "^median.*no measurable" "$T/out" && ok "equal runs are not called a result" || bad "equal"
grep -q "One recording per side" "$T/out" && ok "warns about a single recording" || bad "warning"
run --before "$T/a1.csv" --after "$T/short.csv"; [ $? = 2 ] && grep -q "at least 6" "$T/out" && ok "short recording refused" || bad "short"
run --before "$T/a1.csv" --after "$T/lost.csv"; [ $? = 2 ] && grep -q "lost" "$T/out" && ok "recording with lost frames refused" || bad "lost"
run --before "$C" --after "$T/a1.csv"; [ $? = 2 ] && ok "other files refused" || bad "other"

# ab-emulator.sh with a fake adb: "b" launches are faster when, and only when, the setting is in the preferences file.
cat > "$T/adb" <<'FAKE'
#!/usr/bin/env bash
echo "$*" >> "$FAKE/calls"
case "$*" in
  *ro.kernel.qemu*) echo "${QEMU:-1}" ;;
  *MelonPreferences.cfg*) echo "$*" > "$FAKE/prefs" ;;
  *"cat "*session*) [ -n "${NOTHING:-}" ] || echo "s,5.0" ;;
  "shell ls "*) echo session-1.csv ;;
  "pull "*.csv*) if grep -q "RenderScale = 0.5" "$FAKE/prefs"; then cp "$FAKE/fast.csv" "$3"; else cp "$FAKE/a1.csv" "$3"; fi ;;
  "pull "*) echo "rendering renderScale 1 -> 0.5" > "$3" ;;
esac
FAKE
chmod +x "$T/adb"
ab() { FAKE="$T" ADB="$T/adb" SCENARIO_SLEEP=true "$(dirname "$C")/ab-emulator.sh" --set "RenderScale = 0.5" --out "$T/ab" >"$T/out" 2>&1; }
ab; [ $? = 0 ] && grep -q "^median.*faster" "$T/out" && [ "$(ls "$T/ab"/*.csv | wc -l)" = 4 ] && ok "emulator comparison alternates the setting" || bad "ab"
grep -q "RenderScale" "$T/prefs" && bad "setting left behind" || ok "setting removed afterwards"
: > "$T/calls"; QEMU=0 ab; [ $? = 2 ] && [ "$(wc -l < "$T/calls")" = 1 ] && ok "physical device refused and untouched" || bad "physical device"
NOTHING=1 ab; [ $? = 1 ] && grep -q "recorded nothing" "$T/out" && ok "a launch without a recording fails" || bad "no recording"
echo "passed=$pass failed=$fail"; [ "$fail" = 0 ]
