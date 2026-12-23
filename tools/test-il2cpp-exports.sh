#!/usr/bin/env bash
# Regression test for tools/check-il2cpp-exports.py: source self-check, plus two synthetic AArch64 libil2cpp.so
# builds (one complete, one without a class-injection export). Needs ANDROID_NDK_HOME for clang.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"; CHK="$ROOT/tools/check-il2cpp-exports.py"
pass=0; fail=0; ok(){ echo "ok: $1"; pass=$((pass+1)); }; bad(){ echo "FAIL: $1"; fail=$((fail+1)); }
python3 -I "$CHK" --self-check >/dev/null && ok "self-check" || bad "self-check"

CC="${ANDROID_NDK_HOME:?ANDROID_NDK_HOME}/toolchains/llvm/prebuilt/linux-x86_64/bin/aarch64-linux-android24-clang"
T="$(mktemp -d)"; trap 'rm -rf "$T"' EXIT
names() { python3 -I - "$CHK" "$1" <<'PY'
import sys, importlib.util as u
s = u.spec_from_file_location("c", sys.argv[1]); m = u.module_from_spec(s); s.loader.exec_module(m)
drop = set(sys.argv[2].split(",")) if sys.argv[2] else set()
for n in sorted((m.STARTUP | m.INJECTION | m.OPTIONAL) - drop): print(f"void {n}(void) {{}}")
PY
}
names "" > "$T/full.c"; names "il2cpp_image_get_class,il2cpp_thread_get_all_attached_threads" > "$T/partial.c"
"$CC" -shared -fPIC -o "$T/full.so" "$T/full.c"
"$CC" -shared -fPIC -o "$T/partial.so" "$T/partial.c"

out="$(python3 -I "$CHK" "$T/full.so")" && grep -q "RESULT=OK" <<<"$out" && ok "complete library passes" || bad "complete library: $out"
if out="$(python3 -I "$CHK" "$T/partial.so")"; then bad "missing injection export not detected"; else
  grep -q "injection 4/5 present; MISSING: il2cpp_image_get_class" <<<"$out" && ok "missing injection export fails" || bad "partial: $out"
  grep -q "optional  2/3 present; MISSING: il2cpp_thread_get_all_attached_threads" <<<"$out" && ok "missing optional export only reported" || bad "partial optional: $out"
fi
(cd "$T" && zip -q game.apk full.so && mkdir -p lib/arm64-v8a && cp full.so lib/arm64-v8a/libil2cpp.so && zip -q game.apk lib/arm64-v8a/libil2cpp.so)
python3 -I "$CHK" "$T/game.apk" | grep -q "RESULT=OK" && ok "reads libil2cpp.so from an APK" || bad "apk input"
echo "passed=$pass failed=$fail"; [ "$fail" = 0 ]
