# Signal-model test harness

**This tests a MODEL only.** It extracts verbatim functions from
`.build/runtime-10.0.16/src/src/mono/mono/utils/mono-threads-posix-signals.c` (the patched source that `tools/build-runtime.sh` compiles) and compiles them on a Linux
x86_64 host against stubs, with real glib `GHashTable`. It is **not** the real
Mono runtime. It does not run libcoreclr, the Mono GC, or suspend/restart
against real managed threads.

## Files

- `extract.py` - extracts function bodies by name with brace matching, plus the
  `struct MergedSignalHandle` typedef and its globals, into `model_extract.inc`.
  The `.inc` file is generated; no patched code is hand-copied.
- `stubs.h` - minimal Mono/glib surface used by the extracted functions. Real
  glib is used for `GHashTable`. `MonoThreadInfo` has the fields used
  (`runtime_signals`). Small id and current thread info
  are controllable per test. Hazard pointer save/restore, stub Mono signal
  handlers, and `mono_set_errno` count calls. `THREADS_SUSPEND_DEBUG` is a no-op.
  `malloc`, `free`, and `sigaction` are wrapped with macros defined before
  `model_extract.inc`, so allocations and the order of handler installs are
  recorded.
- `harness.c` - runs each test case in a forked child and reports observations
  via `waitpid`. Findings are reported as `REPRODUCED`, `NOT_REPRODUCED`, or
  `NOT_TESTABLE_HERE`.
- `Makefile` - builds with `gcc -Wall -g -O0` and glib from `pkg-config`.
  `make test` exits 0 if the harness ran, even when findings are REPRODUCED.
  It exits non-zero only if the build breaks or the baseline test fails.

## What this proves and what it cannot

What it can show, for the extracted code as compiled on host x86_64:

- The OS handler installation order inside `signal_add_handler`.
- How many heap allocations `mono_melonloader_thread_suspend_reload` makes per
  call and whether the model frees them.
- What `melonloader_signal_handler_fallback` does when the previous disposition
  was `SIG_IGN`, `SIG_DFL`, or a one-argument `sa_handler`, using real kernel
  signal delivery (`raise`).
- What `ml_v2_signal_generic_handler` does when a signal number is missing from
  the hash table.
- Whether a reload keeps the stale `merged->original` after external code
  installs a new handler.
- That a suspend signal sent while the previous handler still runs reaches Mono,
  and that a signal Mono did not send reaches the previous handler (patch 0004).
- A baseline sanity check: registered thread -> stub Mono handler; unregistered
  thread -> previous `SA_SIGINFO` handler.

What it cannot show:

- It cannot show suspend/restart correctness against a real GC. The Mono suspend
  state machine, hazard pointers, `sigsuspend` wait/restart loop, stack scanning,
  and IL2CPP/Boehm interaction are stubbed or absent.
- It cannot show race behavior on real multi-threaded workloads (for example GLib
  hash table resizing while a handler reads it, or suspend races; see `Runtime/tests/gc-suspend` for those), nor
  Android/bionic ABI differences, nor the behavior of the real `libcoreclr.so`.
- One-argument handler ABI mismatch is undefined behavior in C; on x86_64 the
  call happened to succeed and the handler ran. Another ABI may behave
  differently.

The host build prints `-Wint-to-pointer-cast` warnings from the verbatim
extracted code (int signal numbers cast to `gpointer`). They do not stop the
build.

## Test cases and observed verdicts (model, host x86_64)

| Test | Review finding | Observed verdict |
|------|----------------|------------------|
| T-H4 | H4 fallback on bad original handler | SIG_IGN: REPRODUCED (SIGSEGV at address 1); SIG_DFL: NOT_REPRODUCED as crash (call skipped, signal dropped); one-arg handler: REPRODUCED (called without `SA_SIGINFO`, no crash on x86_64) |
| T-H3 | H3 leak per reload | REPRODUCED (6 mallocs per call, 0 frees, 600 allocated over 100 calls) |
| T-H2 | H2 two-step sigaction | NOT_REPRODUCED since patch 0004 (REPRODUCED before) |
| T-M3 | M3 `g_assert` on string literal | REPRODUCED (no assertion abort; SIGSEGV from NULL `merged` dereference) |
| T-M6 | M6 reload discards new external handler | REPRODUCED (`merged->original` stayed NULL while external handler was discarded) |
| T-baseline | sanity, M5 lost signal | PASS |

## Observed results before patch 0004 (host x86_64)

Output of `make test` (exit code 0):

```text
python3 extract.py ../../../.build/runtime-10.0.16/src/src/mono/mono/utils/mono-threads-posix-signals.c model_extract.inc
cc -Wall -g -O0 -I/usr/include/glib-2.0 -I/usr/lib/x86_64-linux-gnu/glib-2.0/include  harness.c -o signal_model_harness -lglib-2.0
./signal_model_harness
=== SIGNAL MODEL TEST HARNESS (host x86_64): tests a MODEL of the patched functions, NOT the real Mono runtime ===

--- T-H4: fallback with SIG_IGN / SIG_DFL / one-arg handler ---
[T-H4:SIG_IGN] raising signal 35 on unregistered thread...
RESULT T-H4/SIG_IGN: REPRODUCED (process died with SIGSEGV: fallback called address 1)
[T-H4:SIG_DFL] raising signal 35 on unregistered thread...
[T-H4:SIG_DFL] survived raise; one_arg_handler called=0
RESULT T-H4/SIG_DFL: NOT_REPRODUCED for crash (fallback skipped NULL sa_sigaction; signal silently dropped, signal not actioned)
[T-H4:ONE_ARG] raising signal 35 on unregistered thread...
[T-H4:ONE_ARG] survived raise; one_arg_handler called=1
RESULT T-H4/ONE_ARG: REPRODUCED (one-arg handler was called through sa_sigaction without SA_SIGINFO check; no crash on x86_64)

--- T-H3: allocations across 100 mono_melonloader_thread_suspend_reload calls ---
[T-H3] initial setup done. N=100 reload calls:
[T-H3] mallocs per call: first=6 min=6 max=6 (constant=yes)
[T-H3] frees per call: first=0 total_frees=0
[T-H3] total mallocs=600 total frees=0 live allocations grew by 600
RESULT T-H3: REPRODUCED (6 mallocs per call, 0 frees: leaks every reload)

--- T-H2: sigaction order in signal_add_handler ---
[T-H2] sigaction install sequence for signal 35 during one signal_add_handler:
[T-H2]   step 1: signo=35 has_act=1 handler=RAW mono suspend_signal_handler flags=0x10000004 has_old=1
[T-H2]   step 2: signo=35 has_act=1 handler=MULTIPLEXING wrapper ml_v2_signal_generic_handler flags=0x10000004 has_old=0
RESULT T-H2: REPRODUCED (raw Mono handler installed first, wrapper installed second)

--- T-M3: handler with signal number missing from hash table ---
[T-M3] calling ml_v2_signal_generic_handler with signal 44 (not in hash table)...
RESULT T-M3: REPRODUCED (no g_assert abort; process died with signal 11, NULL merged dereference; g_assert on string literal did not fire)

--- T-M6: external handler installed then reload ---
[T-M6] after first setup: merged->original->sa_sigaction=(nil) (SIG_DFL=NULL)
[T-M6] external code installed handler 0x55d79067f841 for signal 35
[T-M6] after reload: merged->original->sa_sigaction=(nil), external=0x55d79067f841, OS handler=0x55d79067e6f9 (wrapper=0x55d79067e6f9)
RESULT T-M6: REPRODUCED (merged->original stayed the stale handler; the new external handler was discarded)

--- T-baseline: registered -> Mono stub, unregistered -> previous SA_SIGINFO handler ---
[T-baseline] OS handler after setup = 0x55d79067e6f9 (wrapper=0x55d79067e6f9)
[T-baseline] registered thread: stub suspend handler calls=1, stub restart=0, previous handler calls=0
[T-baseline] unregistered thread: stub suspend handler calls=0, stub restart=0, previous handler calls=1
RESULT T-baseline: PASS

=== SIGNAL MODEL TEST HARNESS (host x86_64): tests a MODEL of the patched functions, NOT the real Mono runtime ===
SUMMARY: baseline=PASS; harness completed at least one run of every test case.
NOTE: results describe the MODEL on host x86_64 only, not the real Mono runtime.
EXIT=0
```

Note: the pointer addresses in T-M6 and T-baseline change on every run; the
relations shown are the observed evidence. Signal numbers 35 and 44 are
`SIGRTMIN+1` and `SIGRTMIN+10` on this host.

## Real-runtime test plan

These steps test the real patched `libcoreclr.so` on a device or Android emulator.
They are steps only, not code.

### T-H4 (fallback and bad original dispositions)

1. Build the patched Mono/IL2CPP runtime and put it in an app or test APK that
   loads `libcoreclr.so`.
2. Pick one real suspend signal (for example `SIGPWR` on Android). Before
   runtime init, set its disposition to `SIG_IGN` (through a small JNI call or
   by pausing under lldb before `mono_threads_suspend_init_signals` and calling
   `sigaction`).
3. Start Mono so the signal is installed through the multiplexer.
4. From an unregistered native thread (a thread created by the test JNI code via
   `pthread_create`) send that signal with `pthread_kill`/`kill`.
5. Observe logcat and the tombstone: a crash at address 1 reproduces the SIG_IGN
   crash. Repeat with `SIG_DFL` and with a one-argument handler that logs; check
   whether the handler runs.

### T-H3 (reload leak)

1. Enable bionic malloc debug on the emulator or device
   (`libc.debug.malloc.options=backtrace` / `libc.debug.malloc.program`), or take
   native heap dumps through `dumpsys meminfo` and `am dumpheap`.
2. In the app, call `mono_melonloader_thread_suspend_reload` a fixed number of
   times (for example 100, either through repeated scene loads or a test JNI
   call).
3. Take heap dumps before and after, or inspect malloc debug backtraces. Look for
   allocations from `signal_add_handler` that never free, matching the model's
   six allocations per reload.

### T-H2 (raw Mono handler window)

1. On a rooted emulator, trace `rt_sigaction` syscalls with strace, or add a
   temporary log line around the two `sigaction` calls in a test build of the
   patched file.
2. Trigger one `signal_add_handler` call (first init or reload) and record the
   order of the two installs. Log which function pointer is installed first.
3. To show the window has an effect, block one thread on a breakpoint between the
   two calls under lldb, send the suspend signal from another thread, and observe
   that the OS calls the raw Mono handler directly on the unregistered thread
   (tombstone or wrong handler log).

### T-M3 (missing table entry)

1. Build the patched runtime with a small test JNI function that calls
   `ml_v2_signal_generic_handler` (or install `ml_v2_signal_generic_handler` as
   the OS handler for an extra real-time signal with `sigaction` from JNI).
2. Call or send the extra signal number that was never inserted into
   `mono_ml_signal_handler_patched`.
3. Run in a forked child process or under a crash catcher. Observe logcat for an
   assertion message from GLib and the process abort. Expect a SIGSEGV instead of
   an assertion, matching the model.

### T-M6 (reload loses external handler)

1. Complete first runtime init so the merged entry exists with the original
   handler recorded.
2. From JNI, install a distinct test handler for `SIGPWR` (or the real suspend
   signal) with `SA_SIGINFO`, replacing the wrapper.
3. Call `mono_melonloader_thread_suspend_reload`.
4. Send the signal to a Mono-registered thread and to an unregistered thread.
   Use lldb breakpoints or logging in both the test handler and the IL2CPP/Mono
   path to see which handler runs. If the external test handler is never called
   and the stale original is used, M6 is reproduced.

### T-baseline (real runtime smoke check)

1. Build a test app that creates one Mono-registered thread and one plain native
   thread, installs a logging `SA_SIGINFO` handler for the suspend signal before
   Mono init, and lets Mono init install its multiplexer.
2. Send the signal to each thread and check logcat: registered thread enters
   Mono's suspend path; unregistered thread re-enters the logging handler.

### Other findings (not tested by the host model)

- **H1 / M5 (races):** run a stress test on device that loops reload on one
  thread while another thread receives suspend signals; use ThreadSanitizer if
  available, or observe hangs/crashes under long runs. On device, also check
  whether the hash table is mutated while handlers run.
- **M1 (flag OR):** inspect the installed `sa_flags` with lldb after init; check
  whether `SA_RESTART` leaks onto the abort signal and whether
  `SA_RESETHAND`/`SA_NODEFER` accumulate over reloads.
- **M2 (hazard pointer for abort signal):** compare behavior with upstream Mono
  on a stress test that sends abort/restart signals; check hazard pointer save
  counters via a debug build and observe GC stability.
- **M4 (dead function):** verify no caller references `ml_signal_generic_handler`
  in the built binary (symbol/breakpoint check).
- **M7 / L1-L5 (defensive checks, dead code, logging, fields):** use a test build
  with `G_DISABLE_ASSERT`, call reload before init to exercise failure paths, and
  inspect logs for format issues and uninitialized fields.
