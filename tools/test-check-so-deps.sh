#!/usr/bin/env bash
# Tests check-so-deps.sh with a fake llvm-readelf on PATH.
set -uo pipefail
# Hermetic: ensure the script resolves the fake tool from PATH, not a real NDK or READELF override.
unset ANDROID_NDK_HOME READELF
here="$(cd "$(dirname "$0")" && pwd)"
script="$here/check-so-deps.sh"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT

mkdir -p "$tmp/bin" "$tmp/work" "$tmp/libdir"
cat > "$tmp/bin/llvm-readelf" <<'EOF'
#!/usr/bin/env bash
# Fake llvm-readelf: prints DT_NEEDED lines from $FAKE_NEEDED_FILE.
for a in "$@"; do
  case "$a" in
    *bad.so) echo "llvm-readelf: error: bad.so: not an ELF file" >&2; exit 1 ;;
  esac
done
[ -n "${FAKE_NEEDED_FILE:-}" ] || exit 1
cat "$FAKE_NEEDED_FILE"
exit 0
EOF
chmod +x "$tmp/bin/llvm-readelf"
export PATH="$tmp/bin:$PATH"

pass=0
fail=0
check() {
  desc="$1"; expected="$2"; got="$3"
  if [ "$got" = "$expected" ]; then
    echo "PASS: $desc"
    pass=$((pass + 1))
  else
    echo "FAIL: $desc (expected [$expected], got [$got])"
    fail=$((fail + 1))
  fi
}

so="$tmp/work/app.so"
touch "$so"

# Pass case: all NDK system libraries.
cat > "$tmp/needed" <<'EOF'
 0x0000000000000001 (NEEDED)             Shared library: [libc.so]
 0x0000000000000001 (NEEDED)             Shared library: [liblog.so]
 0x0000000000000001 (NEEDED)             Shared library: [libGLESv3.so]
EOF
export FAKE_NEEDED_FILE="$tmp/needed"
out="$("$script" "$so")"; rc=$?
check "pass exit 0" 0 "$rc"
check "pass output" "OK       libc.so $so
OK       liblog.so $so
OK       libGLESv3.so $so" "$out"

# Pass case: local file next to the .so.
cat > "$tmp/needed" <<'EOF'
 0x0000000000000001 (NEEDED)             Shared library: [libfoo.so]
EOF
touch "$tmp/work/libfoo.so"
out="$("$script" "$so")"; rc=$?
check "same-dir pass exit 0" 0 "$rc"
check "same-dir pass output" "OK       libfoo.so $so" "$out"
rm -f "$tmp/work/libfoo.so"

# Missing case.
cat > "$tmp/needed" <<'EOF'
 0x0000000000000001 (NEEDED)             Shared library: [libc.so]
 0x0000000000000001 (NEEDED)             Shared library: [libmissing.so]
EOF
out="$("$script" "$so")"; rc=$?
check "missing exit 1" 1 "$rc"
check "missing output" "OK       libc.so $so
MISSING  libmissing.so $so" "$out"

# --lib-dir case.
touch "$tmp/libdir/libbar.so"
cat > "$tmp/needed" <<'EOF'
 0x0000000000000001 (NEEDED)             Shared library: [libbar.so]
EOF
out="$("$script" --lib-dir "$tmp/libdir" "$so")"; rc=$?
check "--lib-dir exit 0" 0 "$rc"
check "--lib-dir output" "OK       libbar.so $so" "$out"
out="$("$script" "$so")"; rc=$?
check "without --lib-dir exit 1" 1 "$rc"
check "without --lib-dir output" "MISSING  libbar.so $so" "$out"

# Multiple --lib-dir.
mkdir -p "$tmp/libdir2"
touch "$tmp/libdir2/libbaz.so"
cat > "$tmp/needed" <<'EOF'
 0x0000000000000001 (NEEDED)             Shared library: [libbaz.so]
EOF
out="$("$script" --lib-dir "$tmp/libdir" --lib-dir "$tmp/libdir2" "$so")"; rc=$?
check "two --lib-dir exit 0" 0 "$rc"
check "two --lib-dir output" "OK       libbaz.so $so" "$out"

# Usage errors.
"$script" >/dev/null 2>&1; rc=$?
check "no args exit 2" 2 "$rc"
"$script" --lib-dir >/dev/null 2>&1; rc=$?
check "--lib-dir without arg exit 2" 2 "$rc"
"$script" --bogus "$so" >/dev/null 2>&1; rc=$?
check "unknown option exit 2" 2 "$rc"
"$script" "$tmp/work/nope.so" >/dev/null 2>&1; rc=$?
check "missing .so file exit 2" 2 "$rc"

# Readelf failure on a non-ELF input.
bad="$tmp/work/bad.so"
touch "$bad"
cat > "$tmp/needed" <<'EOF'
 0x0000000000000001 (NEEDED)             Shared library: [libc.so]
EOF
out="$("$script" "$bad" 2>"$tmp/err")"; rc=$?
check "readelf failure exit 2" 2 "$rc"
check "readelf failure stderr" "check-so-deps.sh: cannot read ELF: $bad" "$(cat "$tmp/err")"
check "readelf failure no stdout" "" "$out"

echo "passed=$pass failed=$fail"
[ "$fail" -eq 0 ]
