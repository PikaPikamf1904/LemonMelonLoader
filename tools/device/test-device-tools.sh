#!/usr/bin/env bash
# Tests for tools/device scripts using a fake adb and synthetic logs.
# All temporary files live in a mktemp directory.

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

PASS=0
FAIL=0

pass() {
  PASS=$((PASS + 1))
  echo "ok: $1"
}

fail() {
  FAIL=$((FAIL + 1))
  echo "FAIL: $1"
}

assert_eq() { # name expected actual
  if [ "$2" = "$3" ]; then
    pass "$1"
  else
    fail "$1 (expected '$2', got '$3')"
  fi
}

assert_contains() { # name haystack needle
  if printf '%s' "$2" | grep -Fq -- "$3"; then
    pass "$1"
  else
    fail "$1 (output missing '$3')"
  fi
}

assert_not_contains() { # name haystack needle
  if printf '%s' "$2" | grep -Fq -- "$3"; then
    fail "$1 (unexpected '$3')"
  else
    pass "$1"
  fi
}

assert_file_nonempty() { # name path
  if [ -s "$2" ]; then
    pass "$1"
  else
    fail "$1 (missing or empty: $2)"
  fi
}

# ---------------------------------------------------------------------------
# Fake adb
# ---------------------------------------------------------------------------
FAKE_ADB="$TMP/fake-adb"
cat > "$FAKE_ADB" <<'FAKE_EOF'
#!/usr/bin/env bash
log="${FAKE_ADB_LOG:-/dev/null}"
printf '%s\n' "$*" >> "$log"

args=()
while [ $# -gt 0 ]; do
  case "$1" in
    -s)
      shift 2
      continue
      ;;
  esac
  args+=("$1")
  shift
done

page_size="${FAKE_ADB_PAGE_SIZE:-4096}"
abi_list="${FAKE_ADB_ABI:-arm64-v8a,armeabi-v7a,armeabi}"
primary_abi="${FAKE_ADB_PRIMARY_ABI:-${abi_list%%,*}}"
serial="${FAKE_ADB_SERIAL:-FAKESERIAL123}"
model="${FAKE_ADB_MODEL:-FakePhone 8}"
release="${FAKE_ADB_RELEASE:-14}"
sdk="${FAKE_ADB_SDK:-34}"

getprop_val() {
  case "$1" in
    ro.product.model) printf '%s\n' "$model" ;;
    ro.product.cpu.abilist) printf '%s\n' "$abi_list" ;;
    ro.product.cpu.abi) printf '%s\n' "$primary_abi" ;;
    ro.build.version.release) printf '%s\n' "$release" ;;
    ro.build.version.sdk) printf '%s\n' "$sdk" ;;
    *) printf '\n' ;;
  esac
}

print_latest() {
  if [ -n "${FAKE_ADB_LATEST_FILE:-}" ] && [ -f "${FAKE_ADB_LATEST_FILE}" ]; then
    cat "${FAKE_ADB_LATEST_FILE}"
  else
    printf '[22:40:00.100] Initialized JNI\n'
    printf '[22:40:00.200] LemonPerformance initialized\n'
  fi
}

print_bootstrap() {
  if [ -n "${FAKE_ADB_BOOTSTRAP_FILE:-}" ] && [ -f "${FAKE_ADB_BOOTSTRAP_FILE}" ]; then
    cat "${FAKE_ADB_BOOTSTRAP_FILE}"
  else
    printf '[22:40:00.050] [Dotnet] Invoking LoadStage1\n'
    printf '[22:40:00.060] [Dotnet] Invoking LoadStage2\n'
    printf '[22:40:00.070] [Dotnet] Installed thread checker\n'
    printf '[22:40:00.080] [Dotnet] Applying Mono runtime patches\n'
  fi
}

print_logcat() {
  if [ -n "${FAKE_ADB_LOGCAT_FILE:-}" ] && [ -f "${FAKE_ADB_LOGCAT_FILE}" ]; then
    cat "${FAKE_ADB_LOGCAT_FILE}"
  else
    printf '12-19 22:40:01.000  1234  1234 I MelonLoader: [Dotnet] Invoking LoadStage1\n'
    printf '12-19 22:40:01.100  1234  1234 I MelonLoader: [Dotnet] Invoking LoadStage2\n'
    printf '12-19 22:40:01.200  1234  1234 I MelonLoader: [Dotnet] Installed thread checker\n'
    printf '12-19 22:40:01.300  1234  1234 I MelonLoader: [Dotnet] Applying Mono runtime patches\n'
  fi
}

print_meminfo() {
  local counter="${FAKE_ADB_COUNTER:-}"
  local n=1
  if [ -n "$counter" ]; then
    n=$(( $(cat "$counter" 2>/dev/null || echo 0) + 1 ))
    printf '%s\n' "$n" > "$counter"
  fi
  printf '** MEMINFO in pid 4321 [app] **\n'
  printf '                   Pss  Private  Private  SwapPss\n'
  printf '  Native Heap   %d    %d        0        0\n' $((n * 1000)) $((n * 1000))
  printf '  TOTAL PSS:    %d\n' $((n * 1000))
}

cmd="${args[0]:-}"
sub=("${args[@]:1}")

case "$cmd" in
  get-state)
    if [ "${FAKE_ADB_NO_DEVICE:-0}" = "1" ]; then
      echo "error: no devices/emulators found" >&2
      exit 1
    fi
    echo "device"
    ;;
  get-serialno)
    if [ "${FAKE_ADB_NO_DEVICE:-0}" = "1" ]; then
      echo "unknown"
    else
      echo "$serial"
    fi
    ;;
  devices)
    echo "List of devices attached"
    if [ "${FAKE_ADB_NO_DEVICE:-0}" != "1" ]; then
      printf '%s\tdevice\n' "$serial"
    fi
    ;;
  shell)
    c0="${sub[0]:-}"
    case "$c0" in
      getprop)
        getprop_val "${sub[1]:-}"
        ;;
      getconf)
        echo "$page_size"
        ;;
      getenforce)
        echo "Enforcing"
        ;;
      pidof)
        echo "${FAKE_ADB_PID:-4321}"
        ;;
      dumpsys)
        print_meminfo
        ;;
      run-as)
        if [ "${FAKE_ADB_RUN_AS_FAIL:-0}" = "1" ]; then
          echo "run-as: package is not debuggable" >&2
          exit 1
        fi
        case "${sub[2]:-}" in
          true) : ;;
          cat) print_latest ;;
          *) echo "fake run-as: ${sub[*]}" >&2 ;;
        esac
        ;;
      mkdir)
        :
        ;;
      am|monkey)
        echo "Starting: Intent { cmp=${sub[*]} }"
        ;;
      *)
        echo "fake adb shell: ${sub[*]}"
        ;;
    esac
    ;;
  exec-in)
    if [ -n "${FAKE_ADB_EXEC_IN_FILE:-}" ]; then
      cat > "$FAKE_ADB_EXEC_IN_FILE"
    else
      cat >/dev/null
    fi
    ;;
  push)
    echo "fake adb push ok"
    ;;
  pull)
    remote="${sub[0]:-}"
    local_path="${sub[1]:-}"
    case "$remote" in
      */Latest-Bootstrap.log)
        if [ -n "${FAKE_ADB_BOOTSTRAP_FILE:-}" ] && [ -f "${FAKE_ADB_BOOTSTRAP_FILE}" ]; then
          cat "${FAKE_ADB_BOOTSTRAP_FILE}" > "$local_path"
        else
          printf '[22:40:00.050] [Dotnet] Invoking LoadStage1\n' > "$local_path"
          printf '[22:40:00.060] [Dotnet] Invoking LoadStage2\n' >> "$local_path"
          printf '[22:40:00.070] [Dotnet] Installed thread checker\n' >> "$local_path"
          printf '[22:40:00.080] [Dotnet] Applying Mono runtime patches\n' >> "$local_path"
        fi
        echo "$remote: 1 file pulled"
        ;;
      */Latest.log)
        if [ -n "${FAKE_ADB_LATEST_FILE:-}" ] && [ -f "${FAKE_ADB_LATEST_FILE}" ]; then
          cat "${FAKE_ADB_LATEST_FILE}" > "$local_path"
        else
          printf '[22:40:00.100] Initialized JNI\n' > "$local_path"
          printf '[22:40:00.200] LemonPerformance initialized\n' >> "$local_path"
        fi
        echo "$remote: 1 file pulled"
        ;;
      *)
        echo "adb: error: failed to stat remote object '$remote'" >&2
        exit 1
        ;;
    esac
    ;;
  logcat)
    want_clear=0
    want_dump=0
    for a in "${sub[@]}"; do
      case "$a" in
        -c) want_clear=1 ;;
        -d) want_dump=1 ;;
      esac
    done
    if [ "$want_clear" -eq 1 ]; then
      exit 0
    fi
    if [ "$want_dump" -eq 1 ]; then
      print_logcat
    fi
    ;;
  *)
    echo "fake adb: ${cmd} ${sub[*]}" >&2
    exit 1
    ;;
esac
FAKE_EOF
chmod +x "$FAKE_ADB"

# ---------------------------------------------------------------------------
# Synthetic logs
# ---------------------------------------------------------------------------
cat > "$TMP/good.logcat" <<'EOF'
12-19 22:40:01.000  1234  1234 I MelonLoader: [Dotnet] Invoking LoadStage1
12-19 22:40:01.100  1234  1234 I MelonLoader: [Dotnet] Invoking LoadStage2
12-19 22:40:01.200  1234  1234 I MelonLoader: [Dotnet] Installed thread checker
12-19 22:40:01.300  1234  1234 I MelonLoader: [Dotnet] Applying Mono runtime patches
12-19 22:40:02.000  1234  1235 I ActivityManager: Start proc 1234 for com.example.app
EOF

cat > "$TMP/good.latest" <<'EOF'
[22:40:00.000] Initialized JNI
[22:40:01.500] LemonPerformance module loaded
EOF

cat > "$TMP/good.bootstrap" <<'EOF'
[22:40:00.050] [Dotnet] Invoking LoadStage1
[22:40:00.060] [Dotnet] Invoking LoadStage2
[22:40:00.070] [Dotnet] Installed thread checker
[22:40:00.080] [Dotnet] Applying Mono runtime patches
EOF

cat > "$TMP/stage2.bootstrap" <<'EOF'
[22:40:00.060] [Dotnet] Invoking LoadStage2
EOF

cat > "$TMP/wrong_tag.logcat" <<'EOF'
12-19 22:40:01.000  1234  1234 I MelonLoader: [Dotnet] Invoking LoadStage1
12-19 22:40:01.100  1234  1234 I OtherTag: [Dotnet] Invoking LoadStage2
12-19 22:40:01.200  1234  1234 I MelonLoader: [Dotnet] Installed thread checker
12-19 22:40:01.300  1234  1234 I MelonLoader: [Dotnet] Applying Mono runtime patches
EOF

cat > "$TMP/no_perf.logcat" <<'EOF'
12-19 22:40:01.000  1234  1234 I MelonLoader: [Dotnet] Invoking LoadStage1
12-19 22:40:01.100  1234  1234 I MelonLoader: [Dotnet] Invoking LoadStage2
12-19 22:40:01.200  1234  1234 I MelonLoader: [Dotnet] Installed thread checker
12-19 22:40:01.300  1234  1234 I MelonLoader: [Dotnet] Applying Mono runtime patches
EOF

cat > "$TMP/no_perf.latest" <<'EOF'
[22:40:00.000] Initialized JNI
EOF

cat > "$TMP/sigsegv.logcat" <<'EOF'
12-19 22:40:01.000  1234  1234 I MelonLoader: [Dotnet] Invoking LoadStage1
12-19 22:40:01.100  1234  1234 I MelonLoader: [Dotnet] Invoking LoadStage2
12-19 22:40:01.200  1234  1234 I MelonLoader: [Dotnet] Installed thread checker
12-19 22:40:01.300  1234  1234 I MelonLoader: [Dotnet] Applying Mono runtime patches
F libc    : Fatal signal 11 (SIGSEGV), code 1 (SEGV_MAPERR), fault addr 0x0000000000000000 in tid 1234 (main), pid 1234 (com.example.app)
F DEBUG   : backtrace:
F DEBUG   :     #00 pc 000000000004f2b8  /apex/com.android.runtime/lib64/bionic/libc.so (abort+164)
F DEBUG   :     #01 pc 00000000000a1234  /system/lib64/libc.so (__libc_fatal+100)
F DEBUG   :     #02 pc 00000000000b2345  /system/lib64/libc.so (android_fatal_log+20)
F DEBUG   :     #03 pc 0000000000012345  /data/app/com.example.app/lib/arm64/libmelonloader.so (crash+8)
F DEBUG   :     #04 pc 0000000000023456  /data/app/com.example.app/lib/arm64/libmono.so (mono_init+16)
F DEBUG   :     #05 pc 0000000000034567  /system/lib64/libart.so (art_call+4)
EOF

cat > "$TMP/dlopen.logcat" <<'EOF'
12-19 22:40:01.000  1234  1234 I MelonLoader: [Dotnet] Invoking LoadStage1
12-19 22:40:01.100  1234  1234 I MelonLoader: [Dotnet] Invoking LoadStage2
12-19 22:40:01.200  1234  1234 I MelonLoader: [Dotnet] Installed thread checker
12-19 22:40:01.300  1234  1234 I MelonLoader: [Dotnet] Applying Mono runtime patches
12-19 22:40:01.500  1234  1234 E linker  : dlopen failed: library "/data/app/com.example.app/lib/arm64/libx.so" not found: program alignment (4096) cannot be smaller than system page size (16384)
EOF

cat > "$TMP/missing_stage2.logcat" <<'EOF'
12-19 22:40:01.000  1234  1234 I MelonLoader: [Dotnet] Invoking LoadStage1
12-19 22:40:01.200  1234  1234 I MelonLoader: [Dotnet] Installed thread checker
12-19 22:40:01.300  1234  1234 I MelonLoader: [Dotnet] Applying Mono runtime patches
EOF

cat > "$TMP/gc_warning.logcat" <<'EOF'
12-19 22:40:01.000  1234  1234 I MelonLoader: [Dotnet] Invoking LoadStage1
12-19 22:40:01.100  1234  1234 I MelonLoader: [Dotnet] Invoking LoadStage2
12-19 22:40:01.200  1234  1234 I MelonLoader: [Dotnet] Installed thread checker
12-19 22:40:01.300  1234  1234 I MelonLoader: [Dotnet] Applying Mono runtime patches
12-19 22:40:02.000  1234  1235 W art     : GC Warning: repeated allocation of very large object
EOF

# ---------------------------------------------------------------------------
# Probe tests
# ---------------------------------------------------------------------------
out="$(ADB="$FAKE_ADB" FAKE_ADB_LOG="$TMP/probe.log" bash "$SCRIPT_DIR/device-probe.sh" 2>&1)"
rc=$?
assert_eq "probe 4k exit 0" 0 "$rc"
assert_contains "probe 4k serial" "$out" "serial=FAKESERIAL123"
assert_contains "probe 4k model" "$out" "model=FakePhone 8"
assert_contains "probe 4k android_release" "$out" "android_release=14"
assert_contains "probe 4k sdk_int" "$out" "sdk_int=34"
assert_contains "probe 4k abi_list" "$out" "abi_list=arm64-v8a,armeabi-v7a,armeabi"
assert_contains "probe 4k primary_abi" "$out" "primary_abi=arm64-v8a"
assert_contains "probe 4k page_size" "$out" "page_size=4096"
assert_contains "probe 4k page_size_mode" "$out" "page_size_mode=4k"
assert_contains "probe 4k selinux" "$out" "selinux=Enforcing"
assert_contains "probe 4k ARM64_OK" "$out" "ARM64_OK"
assert_contains "probe 4k PAGE_SIZE verdict" "$out" "PAGE_SIZE=4096"
assert_not_contains "probe 4k no ARM64_MISSING" "$out" "ARM64_MISSING"

out="$(ADB="$FAKE_ADB" FAKE_ADB_LOG="$TMP/probe.log" FAKE_ADB_PAGE_SIZE=16384 bash "$SCRIPT_DIR/device-probe.sh" -s MYSERIAL 2>&1)"
rc=$?
assert_eq "probe 16k exit 0" 0 "$rc"
assert_contains "probe 16k serial override" "$out" "serial=MYSERIAL"
assert_contains "probe 16k page_size" "$out" "page_size=16384"
assert_contains "probe 16k page_size_mode" "$out" "page_size_mode=16k"
assert_contains "probe 16k ARM64_OK" "$out" "ARM64_OK"
assert_contains "probe 16k PAGE_SIZE verdict" "$out" "PAGE_SIZE=16384"

out="$(ADB="$FAKE_ADB" FAKE_ADB_LOG="$TMP/probe.log" FAKE_ADB_ABI="armeabi-v7a,armeabi" FAKE_ADB_PRIMARY_ABI="armeabi-v7a" bash "$SCRIPT_DIR/device-probe.sh" 2>&1)"
rc=$?
assert_eq "probe non-arm64 exit 1" 1 "$rc"
assert_contains "probe non-arm64 ARM64_MISSING" "$out" "ARM64_MISSING"
assert_not_contains "probe non-arm64 no ARM64_OK" "$out" "ARM64_OK"
assert_contains "probe non-arm64 abi_list" "$out" "abi_list=armeabi-v7a,armeabi"
assert_contains "probe non-arm64 primary_abi" "$out" "primary_abi=armeabi-v7a"

out="$(ADB="$TMP/no-such-adb" bash "$SCRIPT_DIR/device-probe.sh" 2>&1)"
rc=$?
assert_eq "probe adb missing exit 2" 2 "$rc"
assert_contains "probe adb missing message" "$out" "adb is not available"

out="$(ADB="$FAKE_ADB" FAKE_ADB_LOG="$TMP/probe.log" FAKE_ADB_NO_DEVICE=1 bash "$SCRIPT_DIR/device-probe.sh" 2>&1)"
rc=$?
assert_eq "probe no device exit 2" 2 "$rc"
assert_contains "probe no device message" "$out" "no connected Android device"

# Probe must never use modifying adb commands.
if grep -Eq '(^|[[:space:]])(install|uninstall|push)([[:space:]]|$)|pm[[:space:]]+clear' "$TMP/probe.log"; then
  fail "probe used no modifying adb commands"
else
  pass "probe used no modifying adb commands"
fi

# ---------------------------------------------------------------------------
# Analyzer tests
# ---------------------------------------------------------------------------
out="$(python3 "$SCRIPT_DIR/analyze-log.py" "$TMP/good.logcat" --latest-log "$TMP/good.latest" --json "$TMP/good.json" 2>&1)"
rc=$?
assert_eq "analyzer good exit 0" 0 "$rc"
assert_contains "analyzer good RESULT=PASS" "$out" "RESULT=PASS"
assert_contains "analyzer good LoadStage1" "$out" "[PASS] init_loadstage1"
assert_contains "analyzer good LoadStage2" "$out" "[PASS] loader_loadstage2"
assert_contains "analyzer good thread checker" "$out" "[PASS] loader_thread_checker"
assert_contains "analyzer good mono patches" "$out" "[PASS] loader_mono_patches"
assert_contains "analyzer good Initialized JNI" "$out" "[PASS] init_jni"
assert_contains "analyzer good LemonPerformance" "$out" "[PASS] perf_lemonperformance"
assert_contains "analyzer good pid" "$out" "MELONLOADER_PID=1234"
assert_contains "analyzer good no crash" "$out" "NATIVE_CRASH=none"
assert_contains "analyzer good reports logcat source" "$out" "source=logcat"

out="$(python3 "$SCRIPT_DIR/analyze-log.py" "$TMP/missing_stage2.logcat" \
  --latest-log "$TMP/good.latest" --bootstrap-log "$TMP/stage2.bootstrap" \
  --json "$TMP/bootstrap.json" 2>&1)"
rc=$?
assert_eq "analyzer bootstrap log exit 0" 0 "$rc"
assert_contains "analyzer bootstrap log RESULT=PASS" "$out" "RESULT=PASS"
assert_contains "analyzer bootstrap log matches LoadStage2" "$out" "[PASS] loader_loadstage2"
assert_contains "analyzer bootstrap log reports bootstrap source" "$out" "source=bootstrap_log"
bootstrap_json="$(python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); c=[x for x in d["checks"] if x["id"]=="loader_loadstage2"][0]; print("OK" if c["matched_source"]=="bootstrap_log" and d["bootstrap_log_file"] else "BAD")' "$TMP/bootstrap.json" 2>&1)"
assert_eq "analyzer bootstrap log JSON source" "OK" "$bootstrap_json"

out="$(python3 "$SCRIPT_DIR/analyze-log.py" "$TMP/wrong_tag.logcat" --latest-log "$TMP/good.latest" 2>&1)"
rc=$?
assert_eq "analyzer wrong logcat tag exit 1" 1 "$rc"
assert_contains "analyzer wrong logcat tag fails LoadStage2" "$out" "[FAIL] loader_loadstage2"
json_check="$(python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); print("OK" if d["result"]=="PASS" and d["melonloader_pid"]==1234 and d["counts"]["fail"]==0 else "BAD")' "$TMP/good.json" 2>&1)"
assert_eq "analyzer good JSON report" "OK" "$json_check"

out="$(python3 "$SCRIPT_DIR/analyze-log.py" "$TMP/no_perf.logcat" --latest-log "$TMP/no_perf.latest" 2>&1)"
rc=$?
assert_eq "analyzer recommended warn exit 0" 0 "$rc"
assert_contains "analyzer recommended WARN" "$out" "[WARN] perf_lemonperformance"
assert_contains "analyzer recommended RESULT=PASS" "$out" "RESULT=PASS"

out="$(python3 "$SCRIPT_DIR/analyze-log.py" "$TMP/sigsegv.logcat" --latest-log "$TMP/good.latest" 2>&1)"
rc=$?
assert_eq "analyzer SIGSEGV exit 1" 1 "$rc"
assert_contains "analyzer SIGSEGV RESULT=FAIL" "$out" "RESULT=FAIL"
assert_contains "analyzer SIGSEGV forbidden check" "$out" "[FAIL] crash_sigsegv"
assert_contains "analyzer SIGSEGV crash present" "$out" "NATIVE_CRASH=present"
assert_contains "analyzer SIGSEGV signal" "$out" "CRASH_SIGNAL=SIGSEGV"
assert_contains "analyzer SIGSEGV fault addr" "$out" "CRASH_FAULT_ADDR=0x0000000000000000"
assert_contains "analyzer SIGSEGV frame count" "$out" "CRASH_FRAMES=5"
assert_contains "analyzer SIGSEGV frame 1 libc" "$out" "CRASH_FRAME_1=#00 libc.so (abort+164)"
assert_contains "analyzer SIGSEGV frame 4 libmelonloader" "$out" "CRASH_FRAME_4=#03 libmelonloader.so (crash+8)"
assert_contains "analyzer SIGSEGV frame 5 libmono" "$out" "CRASH_FRAME_5=#04 libmono.so (mono_init+16)"
assert_not_contains "analyzer SIGSEGV only 5 frames" "$out" "CRASH_FRAME_6"

out="$(python3 "$SCRIPT_DIR/analyze-log.py" "$TMP/dlopen.logcat" --latest-log "$TMP/good.latest" 2>&1)"
rc=$?
assert_eq "analyzer dlopen exit 1" 1 "$rc"
assert_contains "analyzer dlopen RESULT=FAIL" "$out" "RESULT=FAIL"
assert_contains "analyzer dlopen check" "$out" "[FAIL] native_dlopen_failed"
assert_contains "analyzer page alignment check" "$out" "[FAIL] native_page_alignment"
assert_contains "analyzer library not found check" "$out" "[FAIL] dependency_library_not_found"

out="$(python3 "$SCRIPT_DIR/analyze-log.py" "$TMP/missing_stage2.logcat" --latest-log "$TMP/good.latest" 2>&1)"
rc=$?
assert_eq "analyzer missing LoadStage2 exit 1" 1 "$rc"
assert_contains "analyzer missing LoadStage2 RESULT=FAIL" "$out" "RESULT=FAIL"
assert_contains "analyzer missing LoadStage2 check" "$out" "[FAIL] loader_loadstage2"
assert_contains "analyzer missing LoadStage2 stage1 passes" "$out" "[PASS] init_loadstage1"

out="$(python3 "$SCRIPT_DIR/analyze-log.py" "$TMP/gc_warning.logcat" --latest-log "$TMP/good.latest" 2>&1)"
rc=$?
assert_eq "analyzer GC Warning exit 1" 1 "$rc"
assert_contains "analyzer GC Warning RESULT=FAIL" "$out" "RESULT=FAIL"
assert_contains "analyzer GC Warning check" "$out" "[FAIL] gc_warning"

python3 "$SCRIPT_DIR/analyze-log.py" >/dev/null 2>&1
rc=$?
assert_eq "analyzer usage missing args exit 2" 2 "$rc"

python3 "$SCRIPT_DIR/analyze-log.py" "$TMP/does-not-exist.logcat" >/dev/null 2>&1
rc=$?
assert_eq "analyzer usage missing file exit 2" 2 "$rc"

# ---------------------------------------------------------------------------
# device-run tests
# ---------------------------------------------------------------------------
mkdir -p "$TMP/pkg/dotnet" "$TMP/pkg/MelonLoader"
printf 'dummy dll\n' > "$TMP/pkg/dotnet/Test.dll"
printf 'dummy latest\n' > "$TMP/pkg/MelonLoader/Latest.log"

DRY_LOG="$TMP/dry-adb.log"
: > "$DRY_LOG"
dry_out="$(ADB="$FAKE_ADB" FAKE_ADB_LOG="$DRY_LOG" bash "$SCRIPT_DIR/device-run.sh" \
  --package-id com.example.app --activity .MainActivity \
  --pkg-dir "$TMP/pkg" --seconds 5 --out "$TMP/dry-out" -s FAKESERIAL123 2>&1)"
rc=$?
assert_eq "device-run dry run exit 0" 0 "$rc"
assert_contains "dry run prints probe" "$dry_out" "device-probe.sh"
assert_contains "dry run uses serial" "$dry_out" "-s FAKESERIAL123"
assert_contains "dry run prints run-as pre-check" "$dry_out" "shell run-as com.example.app true"
assert_contains "dry run prints remote mkdir" "$dry_out" "shell mkdir -p /sdcard/MelonLoader/com.example.app"
assert_contains "dry run prints push MelonLoader" "$dry_out" "push $TMP/pkg/MelonLoader /sdcard/MelonLoader/com.example.app/"
assert_contains "dry run prints tar exec-in" "$dry_out" "exec-in 'run-as com.example.app tar -xf - -C /data/data/com.example.app'"
assert_contains "dry run prints logcat clear" "$dry_out" "logcat -c"
assert_contains "dry run prints pidof before" "$dry_out" "shell pidof com.example.app"
assert_contains "dry run prints am start" "$dry_out" "am start -n com.example.app/.MainActivity"
assert_contains "dry run prints dumpsys meminfo" "$dry_out" "dumpsys meminfo com.example.app"
assert_contains "dry run prints logcat dump" "$dry_out" "logcat -d -v threadtime"
assert_contains "dry run prints pull Latest.log" "$dry_out" "pull /sdcard/MelonLoader/com.example.app/MelonLoader/Latest.log $TMP/dry-out/Latest.log"
assert_contains "dry run prints pull Latest-Bootstrap.log" "$dry_out" "pull /sdcard/MelonLoader/com.example.app/MelonLoader/Latest-Bootstrap.log $TMP/dry-out/Latest-Bootstrap.log"
assert_contains "dry run prints analyzer" "$dry_out" "analyze-log.py"
assert_contains "dry run passes bootstrap log to analyzer" "$dry_out" "--bootstrap-log $TMP/dry-out/Latest-Bootstrap.log"
assert_not_contains "dry run has no run-as cat" "$dry_out" "run-as com.example.app cat"
if [ -s "$DRY_LOG" ]; then
  fail "dry run did not call adb (log: $(cat "$DRY_LOG"))"
else
  pass "dry run did not call adb"
fi
if grep -Eq '(^|[[:space:]])(install|uninstall|push)([[:space:]]|$)|run-as|pm[[:space:]]+clear' "$DRY_LOG"; then
  fail "dry run called no install/uninstall/push/run-as/pm clear"
else
  pass "dry run called no install/uninstall/push/run-as/pm clear"
fi

dry_out2="$(ADB="$FAKE_ADB" FAKE_ADB_LOG="$DRY_LOG" bash "$SCRIPT_DIR/device-run.sh" \
  --package-id com.example.app --pkg-dir "$TMP/pkg" --out "$TMP/dry-out2" 2>&1)"
rc=$?
assert_eq "device-run dry run no activity exit 0" 0 "$rc"
assert_contains "dry run no activity prints monkey" "$dry_out2" "monkey -p com.example.app 1"
assert_not_contains "dry run no activity no am start" "$dry_out2" "am start"

MOD_OUT="$TMP/mod-out"
MOD_LOG="$TMP/mod-adb.log"
RECV_TAR="$TMP/received.tar"
COUNTER="$TMP/meminfo.counter"
: > "$MOD_LOG"
: > "$RECV_TAR"
mod_out="$(ADB="$FAKE_ADB" FAKE_ADB_LOG="$MOD_LOG" \
  FAKE_ADB_LOGCAT_FILE="$TMP/good.logcat" \
  FAKE_ADB_LATEST_FILE="$TMP/good.latest" \
  FAKE_ADB_BOOTSTRAP_FILE="$TMP/good.bootstrap" \
  FAKE_ADB_EXEC_IN_FILE="$RECV_TAR" \
  FAKE_ADB_COUNTER="$COUNTER" \
  bash "$SCRIPT_DIR/device-run.sh" \
  --package-id com.example.app --activity .MainActivity \
  --pkg-dir "$TMP/pkg" --seconds 0 --out "$MOD_OUT" \
  --yes-modify-device -s FAKESERIAL123 2>&1)"
rc=$?
assert_eq "device-run modify exit 0" 0 "$rc"
assert_contains "device-run modify prints RESULT=PASS" "$mod_out" "RESULT=PASS"
assert_contains "device-run modify prints ARM64_OK" "$mod_out" "ARM64_OK"

assert_file_nonempty "device-run writes logcat.txt" "$MOD_OUT/logcat.txt"
assert_file_nonempty "device-run writes Latest.log" "$MOD_OUT/Latest.log"
assert_file_nonempty "device-run writes Latest-Bootstrap.log" "$MOD_OUT/Latest-Bootstrap.log"
assert_file_nonempty "device-run writes meminfo.txt" "$MOD_OUT/meminfo.txt"
assert_file_nonempty "device-run writes meminfo-10s.txt" "$MOD_OUT/meminfo-10s.txt"
assert_file_nonempty "device-run writes pidof-before.txt" "$MOD_OUT/pidof-before.txt"
assert_file_nonempty "device-run writes pidof-after.txt" "$MOD_OUT/pidof-after.txt"
assert_file_nonempty "device-run writes report.json" "$MOD_OUT/report.json"
assert_eq "device-run pidof before value" "4321" "$(cat "$MOD_OUT/pidof-before.txt")"
assert_eq "device-run pidof after value" "4321" "$(cat "$MOD_OUT/pidof-after.txt")"
assert_contains "device-run Latest.log content" "$(cat "$MOD_OUT/Latest.log")" "Initialized JNI"
assert_contains "device-run Latest-Bootstrap.log content" "$(cat "$MOD_OUT/Latest-Bootstrap.log")" "Invoking LoadStage2"

mod_log="$(cat "$MOD_LOG")"
assert_contains "device-run called run-as pre-check" "$mod_log" "-s FAKESERIAL123 shell run-as com.example.app true"
assert_contains "device-run created remote sdcard dir" "$mod_log" "-s FAKESERIAL123 shell mkdir -p /sdcard/MelonLoader/com.example.app"
assert_contains "device-run pushed MelonLoader tree" "$mod_log" "-s FAKESERIAL123 push $TMP/pkg/MelonLoader /sdcard/MelonLoader/com.example.app/"
assert_contains "device-run called exec-in tar copy" "$mod_log" "-s FAKESERIAL123 exec-in run-as com.example.app tar -xf - -C /data/data/com.example.app"
assert_contains "device-run called logcat clear" "$mod_log" "-s FAKESERIAL123 logcat -c"
assert_contains "device-run called am start" "$mod_log" "-s FAKESERIAL123 shell am start -n com.example.app/.MainActivity"
assert_contains "device-run called dumpsys meminfo" "$mod_log" "-s FAKESERIAL123 shell dumpsys meminfo com.example.app"
assert_contains "device-run called logcat dump" "$mod_log" "-s FAKESERIAL123 logcat -d -v threadtime"
assert_contains "device-run pulled Latest.log" "$mod_log" "-s FAKESERIAL123 pull /sdcard/MelonLoader/com.example.app/MelonLoader/Latest.log $MOD_OUT/Latest.log"
assert_contains "device-run pulled Latest-Bootstrap.log" "$mod_log" "-s FAKESERIAL123 pull /sdcard/MelonLoader/com.example.app/MelonLoader/Latest-Bootstrap.log $MOD_OUT/Latest-Bootstrap.log"
assert_contains "device-run called pidof" "$mod_log" "-s FAKESERIAL123 shell pidof com.example.app"
assert_not_contains "device-run used no run-as cat for logs" "$mod_log" "run-as com.example.app cat"

if grep -Eq '(^|[[:space:]])(install|uninstall)([[:space:]]|$)|pm[[:space:]]+clear' "$MOD_LOG"; then
  fail "device-run used no install/uninstall/pm clear"
else
  pass "device-run used no install/uninstall/pm clear"
fi

tar_list="$(tar -tf "$RECV_TAR" 2>&1)"
assert_contains "device-run tar sent dotnet tree" "$tar_list" "dotnet/Test.dll"
assert_not_contains "device-run tar did not send MelonLoader tree" "$tar_list" "MelonLoader"

# Modify mode aborts on a non-arm64 device before changing it.
ABORT_LOG="$TMP/abort-adb.log"
: > "$ABORT_LOG"
abort_out="$(ADB="$FAKE_ADB" FAKE_ADB_LOG="$ABORT_LOG" \
  FAKE_ADB_ABI="armeabi-v7a,armeabi" FAKE_ADB_PRIMARY_ABI="armeabi-v7a" \
  bash "$SCRIPT_DIR/device-run.sh" \
  --package-id com.example.app --activity .MainActivity \
  --pkg-dir "$TMP/pkg" --seconds 0 --out "$TMP/abort-out" \
  --yes-modify-device 2>&1)"
rc=$?
assert_eq "device-run aborts on non-arm64 exit 1" 1 "$rc"
assert_contains "device-run abort mentions ARM64_MISSING" "$abort_out" "ARM64_MISSING"
if grep -Eq '(^|[[:space:]])(exec-in|logcat|am|monkey|dumpsys|push)([[:space:]]|$)' "$ABORT_LOG"; then
  fail "device-run abort made no modifying calls"
else
  pass "device-run abort made no modifying calls"
fi

# Modify mode aborts when run-as fails (app is not debuggable).
RUNAS_LOG="$TMP/runas-adb.log"
: > "$RUNAS_LOG"
runas_out="$(ADB="$FAKE_ADB" FAKE_ADB_LOG="$RUNAS_LOG" FAKE_ADB_RUN_AS_FAIL=1 \
  bash "$SCRIPT_DIR/device-run.sh" \
  --package-id com.example.app --activity .MainActivity \
  --pkg-dir "$TMP/pkg" --seconds 0 --out "$TMP/runas-out" \
  --yes-modify-device 2>&1)"
rc=$?
assert_eq "device-run aborts on run-as failure exit 1" 1 "$rc"
assert_contains "device-run run-as failure mentions debuggable" "$runas_out" "debuggable"
assert_contains "device-run run-as failure mentions LemonLoader-patched" "$runas_out" "LemonLoader-patched"
if grep -Eq '(^|[[:space:]])(exec-in|logcat|am|monkey|dumpsys|push)([[:space:]]|$)' "$RUNAS_LOG"; then
  fail "device-run run-as abort made no modifying calls"
else
  pass "device-run run-as abort made no modifying calls"
fi

# ---------------------------------------------------------------------------
echo "passed=$PASS failed=$FAIL"
if [ "$FAIL" -eq 0 ]; then
  exit 0
fi
exit 1
