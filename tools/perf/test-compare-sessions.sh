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
echo "passed=$pass failed=$fail"; [ "$fail" = 0 ]
