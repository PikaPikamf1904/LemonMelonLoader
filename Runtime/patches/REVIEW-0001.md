<!--
Independent review of 0001-lemon-il2cpp-signal-multiplexing.patch, written by Freebuff (DeepSeek V4.1 Flash) on
2026-12-19 from the patch and the patched v10.0.16 file only (it did not build or run anything).

Verified by the integrating agent: the quoted lines match the patched file; H2 (two-step sigaction), H4 (fallback
calls sa_sigaction without checking SIG_DFL/SIG_IGN/SA_SIGINFO) and M3 (g_assert on a string literal is a no-op)
are real. Correction: H3's "leaks on every scene load" overstates it, because Rust/Bootstrap calls
mono_melonloader_thread_suspend_reload once, right after unhooking il2cpp_runtime_invoke.

Status: NOT applied. All findings are inherited from the 8.0.6 patch that ships today, so the .NET 10 port keeps that
behaviour. Fixing them changes signal handling between two GCs and needs device testing first (HANDOFF.md).

Update 2026-12-22: patch 0004 fixes M5 (it is not only a data race: it loses suspend signals and deadlocks the GC, seen on
the host) and H2. The other findings are still open.
-->

# Review: Mono/IL2CPP signal multiplexing patch

Files reviewed:

- `review/0001-lemon-il2cpp-signal-multiplexing.patch`
- `review/mono-threads-posix-signals.patched-v10.c` (line numbers below refer to this file)

I did not build or run this code. The findings come from reading the patch and the patched file. Parts of the patch touch other files (`mono-threads-posix.c`, `mono-threads.h`, public headers); I mention them only where they affect behaviour in the `.c` file. I write UNSURE where I cannot verify an assumption without the rest of the tree or a running process.

## Summary

| ID | Lines | Severity | Topic |
|----|-------|----------|-------|
| H1 | 214-217 (also 278-281) | High | GLib hash table lookup inside signal handler; unsynchronised mutation from reload |
| H2 | 331-362 | High | `sigaction` installs the raw Mono handler before the multiplexer; signal can bypass the wrapper |
| H3 | 331-354, 474-480 | High | Memory leaks on every `mono_melonloader_thread_suspend_reload` call |
| H4 | 204-206, 339-340 | High | Fallback calls `original->sa_sigaction` without checking `SA_SIGINFO` or `SIG_DFL`/`SIG_IGN` |
| M1 | 359 | Medium | `sa_flags` merged by blind OR; old `SA_RESTART`/`SA_RESETHAND`/`SA_NODEFER` leak into wrapper |
| M2 | 230-234, 264-265 | Medium | Hazard pointer saved only for `suspend_signal_num`, not `abort_signal_num` |
| M3 | 214-215, 278-279 | Medium | `g_assert("string literal")` never fires; missing entry causes NULL dereference; asserts/logging in handler are not async-signal-safe |
| M4 | 272-326 (also 67-82, 287) | Medium | `ml_signal_generic_handler` is dead code with latent bugs; `CheckThread` API is never used by the live path |
| M5 | 237-242, 256-258 | Medium | Plain data race on `suspend_source` / `suspend_source_locked` between sender thread and signal handler |
| M6 | 344-354 | Medium | Reload discards a newly installed external handler and keeps the stale original |
| M7 | 331-332, 339-340, 345-354, 356-359 | Medium | Unchecked `malloc`; `old_sa` uninitialised if `sigaction` fails and `g_assert` is compiled out; `merged->new` uninitialised between insert and assignment |
| L1 | 191-192, 290, 316, 320-322 | Low | Dead labels and no-op statement |
| L2 | 75, 101-114, 203, 222-261, 351 | Low | Logging in handler (conditionally unsafe, UNSURE); `%p` format with `int` |
| L3 | 167-169 | Low | `mono_threads.h` field initialisation not visible; UNSURE if new `MonoThreadInfo` fields are zeroed |
| L4 | 152, 191 | Low | `THREADS_SUSPEND_DEBUG` format strings with missing arguments (pre-existing pattern) |

---

## High severity

### H1. GLib hash table is read inside the signal handler and mutated from normal threads

**Lines:** 214-217 (live wrapper), 278-281 (dead copy). Mutation at 344-352 and 425.

**Problem:** `ml_v2_signal_generic_handler` calls `g_hash_table_contains` and `g_hash_table_lookup` while running in a signal handler. These are GLib functions. GLib does not mark hash tables as async-signal-safe. More concretely, `signal_add_handler` on the reload path reads and inserts into the same table (lines 344-348) without blocking the managed signals in other threads and without any lock. A lookup on another thread that runs while `g_hash_table_insert` triggers a resize can read arrays that GLib is freeing.

**Failure scenario:** Thread A calls `mono_melonloader_thread_suspend_reload` for the first time after another signal was added, causing `g_hash_table_insert` to allocate and rehash. At the same time thread B receives `SIGPWR`; the signal handler walks the old bucket array while GLib has freed it. The handler reads freed memory, gets a garbage `merged` pointer, and jumps to a garbage function pointer at line 253. Crash or arbitrary code execution.

**Minimal fix:** Do not use `GHashTable` in the signal path. Signal numbers are small and fixed (the code already asserts `< 32` on Android at lines 467-470). Use fixed static arrays indexed by signal number, for example:

```c
static struct sigaction merged_new[NSIG];
static struct sigaction merged_original[NSIG];
static volatile sig_atomic_t merged_present[NSIG];
```

Fill the entry completely before installing the wrapper, and never free or resize it. On reload, update the entry for that signal, not a table structure. If a hash table is kept, fill all entries and stop mutating the table after installing any handler; that still does not fix reload updates unless the array approach is used.

---

### H2. Raw Mono handler is installed temporarily, so signals can bypass the multiplexer

**Lines:** 339 and 361 (with 357). Reload path: 477-479.

**Problem:** `signal_add_handler` does two `sigaction` calls:

1. Line 339: `sigaction(signo, managed_sa, old_sa)` installs the raw Mono handler (`suspend_signal_handler` or `restart_signal_handler`).
2. Line 361: `sigaction(signo, &sa, NULL)` replaces it with `ml_v2_signal_generic_handler`.

Between these two calls, the OS handler is the raw Mono handler. This happens on the first install and on every reload.

**Failure scenario A (first install):** Mono performs `mono_threads_suspend_init_signals`. Line 339 installs `suspend_signal_handler` for `SIGPWR`, replacing IL2CPP's handler. Before line 361 runs, an IL2CPP thread receives `SIGPWR` from the Boehm GC. The kernel calls `suspend_signal_handler` directly. That function calls `mono_thread_info_current()` on an unregistered IL2CPP thread. The line 101 debug format string dereferences `current->native_handle`; even with debug off, later code uses `current` as a valid `MonoThreadInfo`. NULL pointer dereference or stack corruption on a foreign thread.

**Failure scenario B (reload):** `mono_melonloader_thread_suspend_reload` calls `signal_add_handler` three times. During each call, between 339 and 361, an external IL2CPP suspend signal delivered to a Mono-registered IL2CPP thread goes straight to the Mono handler, with no fallback to `merged->original`. The thread can suspend for Mono but the wrong runtime receives or misses the notification, or the handler calls `sigsuspend` and waits for a Mono restart that never matches the external suspend. Hang or wrong-stack scan.

**Minimal fix:** Never install `managed_sa` as the OS handler. Query the current action with `sigaction(signo, NULL, old_sa)`, update the merged entry, then install the wrapper once:

```c
ret = sigaction (signo, NULL, old_sa);
/* fill merged entry; preserve old_sa if it is not our wrapper */
struct sigaction sa = {0};
sa.sa_sigaction = ml_v2_signal_generic_handler;
sigfillset (&sa.sa_mask);
sa.sa_flags = SA_SIGINFO | flags | (old_sa->sa_flags & SA_ONSTACK);
ret = sigaction (signo, &sa, NULL);
```

Also update all three signals in one place while the relevant signals are blocked, or document that the reload must be called from a single-threaded phase before Mono threads run.

---

### H3. Repeated `mono_melonloader_thread_suspend_reload` leaks memory every time

**Lines:** 331-332, 344-354, 474-480.

**Problem:** `signal_add_handler` allocates two `struct sigaction` objects on every call (lines 331-332) and one `t_merged_signal` on the first call (line 345). On every later call for the same signal:

- Line 350 looks up the existing `merged`, and line 351 only logs.
- The new `old_sa` allocated at line 332 is never stored and never freed. On reload line 339 fills it with the previous handler (usually `ml_v2_signal_generic_handler`) and then the pointer is dropped at line 354/363.
- Line 354 overwrites `merged->new` with the new `managed_sa`; the previous `managed_sa` allocation is never freed.
- `merged->original` is never freed (this one is intentional for process lifetime, but the per-reload allocations are not).

**Failure scenario:** Unity/IL2CPP calls `mono_melonloader_thread_suspend_reload` after each scene load or each runtime reinit. One suspend signal reload leaks at least two `struct sigaction` allocations (one `old_sa` and one old `merged->new`); a full reload of three signals leaks six allocations each call. Over a long session with frequent reloads this grows without bound.

**Minimal fix:** Store the `struct sigaction` values directly in `t_merged_signal` (no per-call `malloc`). If heap allocation is kept, on the existing-key path free the old `old_sa` and the old `merged->new` before replacing them. Also check `malloc` results (see M7).

```c
struct MergedSignalHandle {
    struct sigaction new_action;
    struct sigaction original;
};
```

With values by copy, `merged->new_action = *managed_sa;` cannot leak and cannot produce a NULL `merged->new` pointer.

---

### H4. Fallback calls `original->sa_sigaction` even when the original handler was `SIG_DFL`, `SIG_IGN`, or not `SA_SIGINFO`

**Lines:** 204-206 (`melonloader_signal_handler_fallback`), 339-346.

**Problem:** `melonloader_signal_handler_fallback` checks only `if (merged->original->sa_sigaction)`. `struct sigaction` is a union: when the old handler was `SIG_DFL` (0), `sa_sigaction` is a NULL pointer; when it was `SIG_IGN` (1), `sa_sigaction` is the integer 1; when it was set through `sa_handler`, the function has one argument, not three. The fallback also ignores `original->sa_flags & SA_SIGINFO`.

**Failure scenario:** A signal is delivered to a thread that the wrapper routes to the "external" path before IL2CPP/Boehm has installed its own handler (for example during startup, or if Boehm uses `SIG_IGN` on a signal that Mono also picked). `merged->original->sa_sigaction` is `NULL` or `(void*)1`; line 205 calls it with three arguments. Jump to address 0 or 1: fatal crash in the signal handler. If the original was a one-argument `sa_handler`, the ABI mismatch is wrong on some ABIs (extra arguments are usually harmless on ARM64/x86-64, but the call type is wrong and is undefined behaviour in C).

**Minimal fix:** Check `SA_SIGINFO` and the special values:

```c
static void
melonloader_signal_handler_fallback (t_merged_signal *merged, int signo,
                                     siginfo_t *info, void *context)
{
    struct sigaction *orig = merged->original;
    if (orig->sa_flags & SA_SIGINFO) {
        if (orig->sa_sigaction != NULL &&
            orig->sa_sigaction != (void (*)(int)) SIG_DFL &&
            orig->sa_sigaction != (void (*)(int)) SIG_IGN)
            orig->sa_sigaction (signo, info, context);
    } else if (orig->sa_handler != SIG_DFL && orig->sa_handler != SIG_IGN &&
               orig->sa_handler != NULL) {
        orig->sa_handler (signo);
    }
    /* For SIG_DFL, decide explicitly: re-raise with default disposition or ignore. */
}
```

Also require `old_sa` to be initialised successfully before storing it as `merged->original` (see M7).

---

## Medium severity

### M1. `sa_flags` are merged with a blind OR

**Line:** 359 (`sa.sa_flags = managed_sa->sa_flags | old_sa->sa_flags;`)

**Problem:** The wrapper takes every flag from the old external handler. On Android IL2CPP/Boehm installs its handler with `SA_RESTART` (UNSURE about the exact Unity/Boehm flag set, but `SA_RESTART`/`SA_ONSTACK`/`SA_SIGINFO` are typical). The abort signal is deliberately installed with `flags == 0` (comment at lines 453-456 and call at line 456) so that `SIGTTIN` interrupts blocking syscalls. Line 359 ORs in `old_sa->sa_flags` after `managed_sa->sa_flags = SA_SIGINFO | 0`, so `SA_RESTART` from the external handler is added to the abort signal too.

Concrete consequences:

- **Abort broken:** `SA_RESTART` on `abort_signal_num` makes the kernel restart the interrupted syscall instead of returning `EINTR`; Mono's `syscall_break_signal`/abort path no longer breaks blocking syscalls. Threads can remain blocked and abort/suspend waits.
- **`SA_RESETHAND`:** If the old handler had `SA_RESETHAND`, after the first delivery the kernel resets the handler to `SIG_DFL`, permanently removing the multiplexer. All later Mono and IL2CPP signals use the default action (possibly terminate the process).
- **`SA_NODEFER`:** If the old handler had `SA_NODEFER`, the suspend signal itself is not blocked inside the handler. A second signal can nest inside `sigsuspend` or the state machine, corrupting hazard pointers and the suspend state.
- Repeated reloads (with the current two-`sigaction` design) keep ORing the previous merged flags, so flags can only accumulate and never be cleared.

**Minimal fix:** Do not copy all old flags. Build the flag set explicitly from the requested flags and preserve only flags that must follow the old handler, normally `SA_ONSTACK`:

```c
sa.sa_flags = SA_SIGINFO | flags | (old_sa->sa_flags & SA_ONSTACK);
```

Never propagate `SA_RESTART` unless the caller passed it, and never propagate `SA_RESETHAND` or `SA_NODEFER`. If the old handler used `SA_ONSTACK` and IL2CPP installed an alternate signal stack with `sigaltstack`, keeping `SA_ONSTACK` is important; otherwise the wrapper runs on the normal stack. UNSURE whether Mono set up an alt stack on Android; preserving `SA_ONSTACK` is the conservative choice.

---

### M2. Hazard pointer is not saved for the abort signal

**Lines:** 230-234 and 264-265 (vs. old handler removed at 97-193 and old save/restore in the patch deletion).

**Problem:** The removed upstream `suspend_signal_handler` saved and restored the hazard pointer unconditionally, because it is registered for both `suspend_signal_num` and `abort_signal_num` (lines 433 and 456 use the same `suspend_signal_handler`). The new wrapper computes:

```c
gboolean shouldSaveHandler = info->si_signo == suspend_signal_num;
```

`abort_signal_num` is `SIGTTIN` on Android (line 369). When `SIGTTIN` is delivered through the wrapper, `shouldSaveHandler` is FALSE, so `mono_hazard_pointer_save_for_signal_handler()` is not called, while `suspend_signal_handler` still runs. If `current->syscall_break_signal` is FALSE (race, duplicate signal, or a non-abort use of that signal), the handler runs the full suspend state machine and can call Mono runtime callbacks that use hazard pointers. Even on the normal abort path, `mono_threads_notify_initiator_of_abort` runs without the hazard pointer save that upstream provided. The exact functions in those paths that touch hazard pointers are in files not provided, so whether this causes a real stale-pointer scan is UNSURE; the asymmetry with upstream is definite.

**Failure scenario:** Thread T is inside a hazard-pointer critical section (for example a lock-free table lookup) when `SIGTTIN` arrives. Upstream saved the hazard pointer before running the handler so a GC scanning T saw consistent state and so the handler did not disturb the slot. With the patch the slot is not saved; if the handler path stores or clears hazard pointers, the pointer can be lost or overwritten. GC then reclaims an object still in use, or the hazard pointer slot is left wrong after `sigreturn`.

**Minimal fix:** Save and restore for any signal whose `merged->new->sa_sigaction == suspend_signal_handler` (covers suspend and abort), or simply save for both `suspend_signal_num` and `abort_signal_num`:

```c
gboolean shouldSaveHandler =
    info->si_signo == suspend_signal_num || info->si_signo == abort_signal_num;
int hp_save_index = -1;
```

Also initialise `hp_save_index` (currently uninitialised at line 230; it is only read under the same `if`, so this is latent, not an active bug, but initialising is cheap).

---

### M3. Assertions on string literals never fire; missing entry leads to NULL dereference; assertions and GLib logging in handlers are not async-signal-safe

**Lines:** 214-215, 278-279; other assertions in handler code at 249, 300, 128.

**Problem A:** Both live and dead wrappers do:

```c
if (!g_hash_table_contains(mono_ml_signal_handler_patched, (gconstpointer) info->si_signo))
    g_assert("signal should not be handled");
```

`g_assert` expects a boolean expression. A string literal is a non-NULL pointer, so the expression is always true. The assertion can never fail. If the check is meant to abort when the entry is missing, it does nothing. After it, `g_hash_table_lookup` returns `NULL` and the code dereferences `merged`:

- Line 224 → line 204: `merged->original` reads from address near 0 (crash).
- Line 249: `merged->new` reads from address near 0 (crash).

With `G_DISABLE_ASSERT` the `g_assert` expands to nothing at all.

**Problem B:** Even if the assertion were written correctly (`g_assert_not_reached()`), GLib assertion failure calls `g_log`/`g_assertion_message`, which uses `malloc`, stdio, and locks. That is not async-signal-safe. The same applies to the assertions at lines 249 and 300 when they fire, and to `g_assert` at line 128 in `suspend_signal_handler` (pre-existing upstream code, but now also reachable through the new wrapper). In a signal handler these calls can deadlock (for example, if the interrupted thread held the malloc lock or stderr lock).

**Failure scenario:** A signal reaches the wrapper for a signum whose entry is missing (for example the table was corrupted, or a future change installs the wrapper for another signal without adding a table entry). The `g_assert("...")` passes silently. Then `g_hash_table_lookup` returns NULL and line 204/249 crashes. In an assert-enabled build, if an assertion does fail, the handler calls `g_log`, which tries to allocate memory and write to stderr; if the signal interrupted a malloc or stdio operation on that thread, it deadlocks inside the signal handler.

**Minimal fix:**

- Handle a missing entry defensively without assertions: if `merged == NULL`, return (or re-raise with default disposition); do not call `g_assert` with a string literal.
- Replace `g_assert("...")` with `g_assert_not_reached ()` only where a hard failure is acceptable outside signal context. Inside signal handlers, avoid GLib assertions entirely; check pointers and route to a safe fallback.
- In `ml_v2_signal_generic_handler`, combine `contains` and `lookup` into one `lookup` and check for NULL once.

---

### M4. `ml_signal_generic_handler` is dead code and contains several latent bugs; the thread checker API is unused by the live handler

**Lines:** 272-326 (dead function), 67-82 (checker), 287 (only caller of checker), 357 (installed handler is `ml_v2_signal_generic_handler`).

**Problem:** `signal_add_handler` always installs `ml_v2_signal_generic_handler` at line 357. Nothing calls `ml_signal_generic_handler`. It is compiled (non-static, so no unused-function warning) but never registered or invoked. `mono_melonloader_set_thread_checker` stores a callback that is only read by `mono_il2cpp_check_current_thread` at line 73, which is only called from the dead function at line 287. So a caller that sets the checker gets no behaviour change in the live path. UNSURE whether this is an intentional leftover from an earlier design; as written it is dead.

Latent bugs inside the dead function if it were ever wired up:

- Line 274 sets `hp_save_index = -1`; line 324 calls `mono_hazard_pointer_restore_for_signal_handler(hp_save_index)` without ever calling the matching save. Restoring with index `-1` is wrong (UNSURE what the API does with -1; likely out-of-bounds access on the hazard pointer array) and can corrupt memory.
- Line 297 early `return` skips both hazard pointer restore and `mono_set_errno(old_errno)` at 325.
- Line 303 calls the Mono handler, then line 305 `mono_thread_info_lookup(native_tid)` may return NULL; lines 309 and 311 pass `current` to functions without a NULL check.
- If `currentState == STATE_RUNNING` after the Mono handler already ran (line 303), line 313 jumps to `il2cpp_end:` and line 295 calls the original IL2CPP handler as well: double handling of one signal.
- Otherwise execution falls through line 314 to line 316 `mono_end:` and line 318 calls the Mono handler a second time for the same signal. Line 320 jumps directly to line 322 `done1:`, so both labels are pointless.
- `isMain` (lines 307-309) is computed and never read (unused variable warning in builds that enable it).
- `il2cpp_end` calls `merged->original->sa_sigaction` with the same missing checks as H4.

**Failure scenario (if the function is ever enabled):** A suspend signal triggers the Mono handler twice. The first call notifies the initiator and may block until restart; the second call re-enters the state machine and assert or corrupts state. The hazard pointer restore with `-1` writes outside the hazard pointer array when the signal is delivered.

**Minimal fix:** Delete `ml_signal_generic_handler`, `mono_il2cpp_check_current_thread`, the `mini_current_thread_checker` variable, and either export `mono_melonloader_set_thread_checker` only when it is wired into `ml_v2_signal_generic_handler` or remove that API from the patch. If the checker is meant to decide Mono vs IL2CPP in the live handler, add the `small_id < 0` and checker test to `ml_v2_signal_generic_handler` deliberately and test it. If the dead function is kept, fix all items above (save before restore, restore errno on every exit, NULL checks, one handler call per signal, remove dead labels).

---

### M5. Data race on `suspend_source` and `suspend_source_locked`

**Lines:** 237-242, 256-258. Sender side is in the patch's change to `mono-threads-posix.c` (function `mono_threads_pthread_kill`, around patch lines 171-180).

**Problem:** `suspend_source` and `suspend_source_locked` are plain fields of `MonoThreadInfo`. Thread A (`mono_threads_pthread_kill`) writes `info->suspend_source = MONO_THREAD_SUSPEND_SOURCE_RUNTIME` and reads `info->suspend_source_locked`. The target thread B reads and writes the same fields inside `ml_v2_signal_generic_handler`, which runs as a signal handler on thread B. There is no atomic operation, no release/acquire barrier, and no lock. In C this is a data race (undefined behaviour on the compiler level), and the signal can interrupt thread A or B at any instruction.

**Failure scenario A (Mono suspend routed to IL2CPP or vice versa):** Thread A sets `B->suspend_source = RUNTIME`, then calls `kill(B, SIGPWR)`. If `suspend_source` is not published with a barrier before the signal, B's handler can observe the old value `DEFAULT`/`EXTERNAL` even though A already wrote `RUNTIME` (in practice the `kill` syscall usually orders memory, but the C code has no atomic semantics and the compiler is free to reorder or cache fields). B then routes Mono's own suspend signal to the IL2CPP original handler. Mono's suspend initiator waits for an acknowledgement from B that never arrives; the process hangs. The reverse race (an external IL2CPP signal observed after a stale `RUNTIME` write) routes an IL2CPP suspend into Mono's suspend handler, which blocks the IL2CPP thread in `sigsuspend` and waits for a Mono restart; IL2CPP's restart may be misrouted or the thread is left suspended under the wrong runtime.

**Failure scenario B (two senders):** Mono runtime and IL2CPP both send a suspend signal to the same registered thread at the same time. Both share one `suspend_source` field and one `suspend_source_locked` flag. The second sender sees `locked == TRUE` and takes the assert branch (`g_assert(info->suspend_source == RUNTIME)`, patch line 177) or overwrites the first sender's source. One of the two suspensions is attributed to the wrong runtime; one initiator never gets its notification.

**Failure scenario C (loss of lock flag):** B's handler reads `suspend_source_locked` at line 237 while A writes or reads it; a signal delivered between line 239 (set TRUE) and line 253 (call handler) makes the nested signal handling see an inconsistent authority state. Nested restart works only because the outer wrapper set the flag before blocking in `sigsuspend`; the code has no formal memory ordering for that flag either.

**Minimal fix:** Make both fields atomic and use explicit ordering:

- Sender: write source with release semantics (`g_atomic_int_set (&info->suspend_source, ...)`) before `kill`/`pthread_kill`.
- Handler: read with acquire semantics (`g_atomic_int_get`). For the lock flag, use a compare-and-swap (`g_atomic_int_compare_and_exchange`) instead of a test-then-set, so nested delivery cannot both become authority.
- Keep the "one shared source per thread" limitation in mind: with only one field, simultaneous Mono and IL2CPP signals cannot be distinguished. A per-sender token or checking the signal's `si_code`/`si_pid` (if senders use different mechanisms) could help, but the minimal fix is correct atomics plus documenting that concurrent suspends from two runtimes on one thread are unsupported or serialized with a per-thread decision under the atomic flag.

Note: `MONO_THREAD_SUSPEND_SOURCE_DEFAULT` and `MONO_THREAD_SUSPEND_SOURCE_EXTERNAL` are both `0` in the patch's header change. Therefore the `case MONO_THREAD_SUSPEND_SOURCE_EXTERNAL:` at line 243 matches the default value too. That may be intentional (default signals go to IL2CPP), but the enum duplication is confusing and prevents adding a distinct default case later. Suggest giving them different values or keeping only one name (UNSURE about intended semantics).

---

### M6. Reload captures a new external handler in `old_sa` but throws it away and keeps the stale `original`

**Lines:** 339, 344-354.

**Problem:** On reload, `signal_add_handler` line 339 stores the current OS handler in `old_sa`. If the current handler is our own `ml_v2_signal_generic_handler` (normal case), this is expected: `merged->original` must stay the original external handler. But if IL2CPP reinstalled its Boehm handler after Mono's init (or another runtime handler replaced ours), line 339 captures that new IL2CPP handler in `old_sa`. Then line 344 finds the key already present, takes the `else` branches at 349-352, and never stores `old_sa` anywhere. `merged->original` still points to the handler that was present at first init (possibly `SIG_DFL` or an old IL2CPP handler). The newly installed IL2CPP handler is lost when line 361 overwrites the OS handler with our wrapper, and `old_sa` is leaked.

**Failure scenario:** At startup, Mono installs its wrapper while IL2CPP had `SIG_DFL` for `SIGPWR` (`merged->original->sa_sigaction == NULL`). Later Unity IL2CPP installs its Boehm suspend handler `boehm_suspend_handler` and calls `mono_melonloader_thread_suspend_reload` to re-establish multiplexing. Reload captures `boehm_suspend_handler` in `old_sa`, discards it, and installs the wrapper. Next IL2CPP GC suspends a Mono-registered thread: the wrapper takes the external path (H4/M6) and calls the stale `merged->original` (NULL or old handler), not `boehm_suspend_handler`. IL2CPP GC thread waits for an acknowledgement that never comes, or the process crashes on a NULL call.

**Minimal fix:** Distinguish "old handler is already our wrapper" from "old handler is another runtime's handler" using the wrapper function address:

```c
if (old_sa->sa_sigaction == ml_v2_signal_generic_handler) {
    /* old_sa is our own wrapper; keep merged->original */
} else {
    /* a new external handler was installed (or first init) */
    merged->original = *old_sa;   /* value copy, or store pointer after freeing old */
}
```

Careful: after the first reload when the old handler is our wrapper, the union `sa_sigaction` equals `ml_v2_signal_generic_handler` only if the OS reports the same function pointer; on POSIX it does. Do this comparison only when `old_sa->sa_flags & SA_SIGINFO`. Do it before installing the new wrapper.

---

### M7. Unchecked allocations and partially initialised `sigaction` on failure

**Lines:** 331-332, 339-340, 345, 348, 354, 356-359.

**Problems:**

1. **Unchecked `malloc`:** `managed_sa = malloc(...)` and `old_sa = malloc(...)` at lines 331-332 and `merged = malloc(...)` at line 345 are dereferenced without a NULL check. Under memory pressure, `managed_sa` is NULL and line 335 writes through NULL.

2. **`old_sa` uninitialised if `sigaction` fails:** `old_sa` is allocated without zeroing. Line 339 calls `sigaction(signo, managed_sa, old_sa)`. If it returns -1, line 340 has only `g_assert(ret != -1)`. In builds with `G_DISABLE_ASSERT` (and with NDEBUG/`g_assert` compiled out), execution continues. At line 346/359 `old_sa` contains garbage: `merged->original` becomes a garbage pointer and `old_sa->sa_flags` is garbage. Even in assert-enabled builds, the process aborts in normal code rather than returning an error. A realistic failure case is calling `mono_melonloader_thread_suspend_reload` before `mono_threads_suspend_init_signals`: the signal numbers are still `-1` (lines 51-53), so `sigaction(-1, ...)` fails.

3. **`merged->new` uninitialised between insert and assignment:** Line 348 inserts `merged` into the hash table before line 354 sets `merged->new = managed_sa`. If another thread (or the same thread on a reload racing with a signal) looks up the entry in that window, `merged->new` is an indeterminate pointer from `malloc`; line 249/253 can call it. On the first call the wrapper is not installed until line 361, so a plain single-thread first init does not expose this, but a concurrent `mono_melonloader_thread_suspend_reload`/second init can.

4. **`struct sigaction sa` (line 356) is not zero-initialised:** `sa_sigaction`, `sa_mask`, and `sa_flags` are set; other fields (for example `sa_restorer` on glibc/Linux) are left indeterminate. The original upstream code also did this, and on glibc/bionic the libc or kernel fills the restorer, so this may be benign. I mark it UNSURE; zero-initialising `struct sigaction sa = {0};` is trivial and removes the doubt.

**Failure scenario:** A caller invokes `mono_melonloader_thread_suspend_reload` before Mono signal init (or after a failed init). `signal_add_handler(-1, ...)` fails; with asserts off, `old_sa` contains uninitialised heap bytes, `merged->original` points to garbage, and the next signal at line 204 calls a garbage function pointer. Or under OOM, line 335 dereferences NULL and crashes during init.

**Minimal fix:**

```c
if (!managed_sa || !old_sa) { free(...); return; } /* or return gboolean */
memset(old_sa, 0, sizeof(*old_sa));
ret = sigaction(signo, NULL, old_sa);
if (ret == -1) { free(...); return; }
...
merged = g_new0(t_merged_signal, 1);
/* assign new and original before publishing/inserting */
g_hash_table_insert(...);
struct sigaction sa = {0};
```

Also guard `mono_melonloader_thread_suspend_reload` with `if (suspend_signal_num < 0 || restart_signal_num < 0 || abort_signal_num < 0) return;` or return an error code. Better: eliminate the heap allocations by storing `struct sigaction` by value in the merged entry (helps H3 and this finding together).

---

## Low severity / dead code / precision notes

### L1. Dead labels and no-op statements

**Lines:** 191-192, 290, 316, 320-322.

- `done:` at line 191 is followed by `(void*)0;` (line 192), a statement with no effect. It is a leftover from the removed error/hazard-pointer restoration. The two `goto done` in `suspend_signal_handler` (106, 130) now jump to an empty block; the wrapper does the errno/hazard pointer cleanup. Remove the label and the no-op, or restore meaningful cleanup if the handler is ever called directly.
- In the dead function `ml_signal_generic_handler`: `mono_end:` at line 316 has no `goto` referencing it; `goto done1` at line 320 jumps to `done1:` on the very next line (322). Remove both labels and the `goto`.

### L2. Logging and format issues inside signal handlers

**Lines:** 75, 101, 104, 109, 114, 133, 152, 164, 171, 203, 222, 228, 244, 251, 259, 261; line 351.

- `THREADS_SUSPEND_DEBUG(...)` is called in the live signal handler (through `ml_v2_signal_generic_handler` and the handlers it calls). The definition is in `mono-threads-debug.h`, which is not in the provided files. If it expands to `g_print`, `fprintf`, or `printf` when enabled, it is not async-signal-safe (stdio locks, malloc, locale). **UNSURE** how it is defined; verify before shipping debug builds. In release builds it is probably a no-op macro (I cannot confirm from the files here).
- Line 351: `THREADS_SUSPEND_DEBUG("[%p] handler already loader", signo);` passes an `int` for `%p`. Undefined behaviour in a debug build; should be `%d`. (Also the message spelling "loader" is likely meant to be "loaded".)
- Lines 164 and 171: `"[%p] suspend signal start"` and `"[%p] suspend signal end"` have `%p` with no argument. Undefined behaviour when debug is enabled. (These come from the original upstream file, but the patch re-indents/moves the handler.)
- Line 152 has `%p` and one argument, fine; line 114 etc. fine.

### L3. New `MonoThreadInfo` fields may be uninitialised

**Line:** 237, 242 (fields added by the patch to `mono-threads.h`).

`MonoThreadInfo` now has `gboolean suspend_source_locked;` and `MonoThreadSuspendSource suspend_source;`. The allocation code (`mono-threads.c`) is not in the provided files. If it allocates `MonoThreadInfo` with `g_new`/`malloc` rather than `g_new0`/`calloc`, existing thread infos have garbage in these fields. Then line 237 may treat an arbitrary value as locked (skipping reset) and line 242 switches on garbage; non-zero garbage takes the Mono path, zero takes the external path. **UNSURE** whether allocation zeroes the struct. Verify and, if needed, assign both fields in the thread-info initialisation function (or use `g_new0`) as part of this patch.

### L4. Integer-to-pointer key casts

**Lines:** 214, 217, 278, 281, 344, 348, 350.

The code casts `int` signal numbers directly to `gpointer`/`gconstpointer` (for example `(gpointer) signo`). GLib provides `GINT_TO_POINTER`/`GPOINTER_TO_INT` for this; the direct cast is implementation-defined in C and can trigger `-Wint-to-pointer-cast` on some toolchains. Not a runtime bug on the target Android ABIs, but clean it up for portability. Signal numbers are positive, so there is no collision with key 0 issues.

### L5. Public function declarations use empty parameter lists

**Line:** 474 (`void mono_melonloader_thread_suspend_reload() {`)

In C, `()` means "unspecified parameters", not "no parameters". The patch's header declaration also uses `()`. Use `(void)` for the definition and declaration to match C style and get prototype checking. The same applies to the internal `melonloader_signal_handler_fallback` if it has no prototype; it is non-static (line 200) and lacks an `extern` declaration, so `-Wmissing-prototypes` may warn depending on build flags. Minor.

---

## Items checked with no bug found (for completeness)

- **Live wrapper errno path:** `ml_v2_signal_generic_handler` captures `old_errno` at line 212 before any GLib/logging call, and every return path reaches `done:` at line 267 and calls `mono_set_errno(old_errno)` at line 268. The `!isRegistered` path (221-225) also goes to `done` and restores errno. This part is correct. The two handlers it calls (`suspend_signal_handler`, `restart_signal_handler`) no longer save errno themselves, but when reached through the wrapper that is fine. They are not safe if called directly (the H2 raw-install window), and the dead `ml_signal_generic_handler` misses errno restoration at line 297.
- **Live wrapper hazard pointer path for the suspend signal:** save at 234 and restore at 264-265 are matched on all registered-thread paths for `suspend_signal_num`. The nested restart delivery through `sigsuspend` does not save or restore hazard pointers (correct, `restart_signal_handler` does not need it), and `sa_mask` is filled to prevent other nested signals. The problem is only the missing abort-signal save (M2).
- **Pinned/preset signal number retrieval:** unchanged from upstream.
- **`mono_threads_suspend_init_signals` sets up `suspend_signal_mask`/`suspend_ack_signal_mask` before installing the restart handler**; no obvious init order bug there beyond the two-`sigaction` window (H2).
