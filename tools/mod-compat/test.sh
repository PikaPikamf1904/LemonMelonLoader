#!/usr/bin/env bash
# Tests for the mod compatibility check, with the fixture mods and the diagnostic mod.
set -uo pipefail
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"; cd "$ROOT"; T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
pass=0; fail=0; ok(){ echo "ok: $1"; pass=$((pass+1)); }; bad(){ echo "FAIL: $1"; fail=$((fail+1)); cat "$T/out"; }
Compat/fixtures/build.sh >"$T/out" 2>&1 || { bad "fixture build"; exit 1; }
M=.build/fixtures-bin/mods
run() { tools/mod-compat/run.sh "$@" >"$T/out" 2>&1; }
run $M/ADependent.dll $M/FixtureHelper.dll; [ $? = 0 ] && grep -q "^ADependent.dll: PARTIAL" "$T/out" && ok "a mod finds its helper by assembly name" || bad "helper"
grep -q "NoSuchMethod  <- FixtureDependent.BrokenPatch" "$T/out" && ok "patch without a target is reported" || bad "patch target"
grep -q "patch classes: 2, patch classes that cannot apply: 1" "$T/out" && ok "the working patch is not reported" || bad "patch count"
grep -q "^FixtureHelper.dll: LIKELY" "$T/out" && ok "clean mod" || bad "clean mod"
run $M/ADependent.dll; [ $? = 1 ] && grep -q "main class cannot be loaded" "$T/out" && ok "missing helper blocks the mod" || bad "missing helper"
run --absent MelonLoader $M/FixtureHelper.dll; [ $? = 1 ] && ok "--absent hides an assembly" || bad "absent"
run Output/Release/Examples/LemonDiagnostics.dll; [ $? = 0 ] && grep -q "kernel32.dll!GetProcessHeap" "$T/out" && grep -q "Process.Start" "$T/out" && ok "desktop calls are found" || bad "desktop calls"
if [ -n "$(ls .build/btd6/port/game/Mods/AbilityChoice.dll 2>/dev/null)" ] && [ -n "${GAME_REFS:-}" ]; then
  run --refs "$GAME_REFS" .build/btd6/port/game/Mods/{AbilityChoice,Btd6ModHelper}.dll; grep -q "right click" "$T/out" && ok "right click is found" || bad "right click"
else echo "SKIPPED: right click (set GAME_REFS and build the port)"; fi
printf 'MZ not a mod' > "$T/x.dll"; run "$T/x.dll"; [ $? = 1 ] && grep -q "not a managed assembly" "$T/out" && ok "native library refused" || bad "native"
run --refs /nonexistent "$T/x.dll"; [ $? = 2 ] && ok "bad arguments" || bad "arguments"
echo "passed=$pass failed=$fail"; [ "$fail" = 0 ]
