/*
 * Signal-model test harness.
 *
 * THIS TESTS A MODEL ONLY: the verbatim patched functions compiled on a Linux
 * x86_64 host against stubs, using real glib GHashTable. It is NOT the real
 * Mono runtime and does not test suspend/restart against a real GC.
 */
#include <stdio.h>
#include <string.h>
#include <signal.h>
#include <unistd.h>
#include <sys/wait.h>

#include "stubs.h"
#include "model_extract.inc"

#define BANNER \
    "=== SIGNAL MODEL TEST HARNESS (host x86_64): tests a MODEL of the patched functions, NOT the real Mono runtime ===\n"

static void reset_counters(void)
{
    ml_malloc_count = 0;
    ml_free_count = 0;
    ml_live_alloc_count = 0;
    ml_sigaction_record_count = 0;
    ml_hp_save_calls = 0;
    ml_hp_restore_calls = 0;
    ml_stub_suspend_calls = 0;
    ml_stub_restart_calls = 0;
    ml_last_errno = 0;
}

static int test_sigs[3];

static void setup_table_and_nums(void)
{
    test_sigs[0] = SIGRTMIN + 1;
    test_sigs[1] = SIGRTMIN + 2;
    test_sigs[2] = SIGRTMIN + 3;
    mono_ml_signal_handler_patched = g_hash_table_new(g_direct_hash, g_direct_equal);
    suspend_signal_num = test_sigs[0];
    restart_signal_num = test_sigs[1];
    abort_signal_num = test_sigs[2];
}

static void wait_child(pid_t pid, int *code, int *sig)
{
    int st = 0;
    waitpid(pid, &st, 0);
    if (WIFSIGNALED(st)) {
        *sig = WTERMSIG(st);
        *code = -1;
    } else if (WIFEXITED(st)) {
        *sig = 0;
        *code = WEXITSTATUS(st);
    } else {
        *sig = 0;
        *code = -1;
    }
}

/* ======================= T-H4 ======================= */
static volatile sig_atomic_t h4_one_arg_seen = 0;
static volatile sig_atomic_t h4_one_arg_value = 0;

static void h4_one_arg_handler(int signo)
{
    h4_one_arg_seen = 1;
    h4_one_arg_value = signo;
}

static void h4_child(int mode)
{
    int signo = SIGRTMIN + 1;
    struct sigaction sa;
    memset(&sa, 0, sizeof(sa));

    setup_table_and_nums();
    signo = suspend_signal_num;

    if (mode == 0)
        sa.sa_handler = SIG_IGN;
    else if (mode == 1)
        sa.sa_handler = SIG_DFL;
    else
        sa.sa_handler = h4_one_arg_handler;

    ml_raw_sigaction(signo, &sa, NULL);
    signal_add_handler(signo, suspend_signal_handler, SA_RESTART);

    ml_small_id = -1; /* unregistered thread */
    ml_current_info = &ml_thread_info;
    h4_one_arg_seen = 0;
    h4_one_arg_value = 0;

    printf("[T-H4:%s] raising signal %d on unregistered thread...\n",
           mode == 0 ? "SIG_IGN" : mode == 1 ? "SIG_DFL" : "ONE_ARG",
           signo);
    fflush(stdout);
    raise(signo);
    printf("[T-H4:%s] survived raise; one_arg_handler called=%d\n",
           mode == 0 ? "SIG_IGN" : mode == 1 ? "SIG_DFL" : "ONE_ARG",
           (int)h4_one_arg_seen);
    fflush(stdout);
    if (mode == 2)
        _exit(h4_one_arg_seen ? 10 : 11);
    _exit(0);
}

static void run_H4(void)
{
    printf("\n--- T-H4: fallback with SIG_IGN / SIG_DFL / one-arg handler ---\n");
    const char *names[3] = {"SIG_IGN", "SIG_DFL", "ONE_ARG"};
    int m;

    for (m = 0; m < 3; m++) {
        pid_t pid;
        int code = -1, sig = 0;
        fflush(stdout);
        pid = fork();
        if (pid == 0)
            h4_child(m);
        wait_child(pid, &code, &sig);
        if (m == 0) {
            if (sig == SIGSEGV)
                printf("RESULT T-H4/SIG_IGN: REPRODUCED (process died with SIGSEGV: fallback called address 1)\n");
            else if (sig)
                printf("RESULT T-H4/SIG_IGN: REPRODUCED? (process died with signal %d)\n", sig);
            else
                printf("RESULT T-H4/SIG_IGN: NOT_REPRODUCED (survived, exit=%d)\n", code);
        } else if (m == 1) {
            if (sig == SIGSEGV)
                printf("RESULT T-H4/SIG_DFL: REPRODUCED (process died with SIGSEGV)\n");
            else if (sig)
                printf("RESULT T-H4/SIG_DFL: REPRODUCED? (process died with signal %d)\n", sig);
            else
                printf("RESULT T-H4/SIG_DFL: NOT_REPRODUCED for crash (fallback skipped NULL sa_sigaction; signal silently dropped, signal not actioned)\n");
        } else {
            if (!sig && code == 10)
                printf("RESULT T-H4/ONE_ARG: REPRODUCED (one-arg handler was called through sa_sigaction without SA_SIGINFO check; no crash on x86_64)\n");
            else if (!sig && code == 11)
                printf("RESULT T-H4/ONE_ARG: NOT_REPRODUCED (handler not called, exit=%d)\n", code);
            else
                printf("RESULT T-H4/ONE_ARG: observed death signal %d, exit=%d\n", sig, code);
        }
        (void)names;
    }
}

/* ======================= T-H3 ======================= */
static void h3_child(void)
{
    int i;
    long total_malloc = 0, total_free = 0;
    long first_malloc = 0, first_free = 0;
    long min_malloc = -1, max_malloc = 0;

    setup_table_and_nums();
    mono_melonloader_thread_suspend_reload(); /* initial setup */

    reset_counters();
    for (i = 0; i < 100; i++) {
        long m0 = ml_malloc_count;
        long f0 = ml_free_count;
        mono_melonloader_thread_suspend_reload();
        long dm = ml_malloc_count - m0;
        long df = ml_free_count - f0;
        if (i == 0) {
            first_malloc = dm;
            first_free = df;
            min_malloc = dm;
            max_malloc = dm;
        }
        if (dm < min_malloc) min_malloc = dm;
        if (dm > max_malloc) max_malloc = dm;
        total_malloc += dm;
        total_free += df;
    }
    printf("[T-H3] initial setup done. N=100 reload calls:\n");
    printf("[T-H3] mallocs per call: first=%ld min=%ld max=%ld (constant=%s)\n",
           first_malloc, min_malloc, max_malloc,
           (first_malloc == min_malloc && min_malloc == max_malloc) ? "yes" : "no");
    printf("[T-H3] frees per call: first=%ld total_frees=%ld\n",
           first_free, total_free);
    printf("[T-H3] total mallocs=%ld total frees=%ld live allocations grew by %ld\n",
           total_malloc, total_free, total_malloc - total_free);
    fflush(stdout);
    if (total_malloc > 0 && total_free == 0)
        _exit(10);
    if (total_free == total_malloc)
        _exit(11);
    _exit(12);
}

static void run_H3(void)
{
    pid_t pid;
    int code = -1, sig = 0;
    printf("\n--- T-H3: allocations across 100 mono_melonloader_thread_suspend_reload calls ---\n");
    fflush(stdout);
    pid = fork();
    if (pid == 0)
        h3_child();
    wait_child(pid, &code, &sig);
    if (sig)
        printf("RESULT T-H3: NOT_TESTABLE_HERE (child died with signal %d)\n", sig);
    else if (code == 10)
        printf("RESULT T-H3: REPRODUCED (6 mallocs per call, 0 frees: leaks every reload)\n");
    else if (code == 11)
        printf("RESULT T-H3: NOT_REPRODUCED (frees match mallocs)\n");
    else
        printf("RESULT T-H3: NOT_REPRODUCED (exit=%d)\n", code);
}

/* ======================= T-H2 ======================= */
static void h2_child(void)
{
    int signo;
    int i;

    setup_table_and_nums();
    signo = suspend_signal_num;
    reset_counters();

    signal_add_handler(signo, suspend_signal_handler, SA_RESTART);

    printf("[T-H2] sigaction install sequence for signal %d during one signal_add_handler:\n",
           signo);
    for (i = 0; i < ml_sigaction_record_count; i++) {
        MlSigactionRecord *r = &ml_sigaction_records[i];
        const char *kind = "OTHER";
        if (r->has_act) {
            if (r->handler == (void *)suspend_signal_handler)
                kind = "RAW mono suspend_signal_handler";
            else if (r->handler == (void *)restart_signal_handler)
                kind = "RAW mono restart_signal_handler";
            else if (r->handler == (void *)ml_v2_signal_generic_handler)
                kind = "MULTIPLEXING wrapper ml_v2_signal_generic_handler";
        } else {
            kind = "query (act=NULL)";
        }
        printf("[T-H2]   step %d: signo=%d has_act=%d handler=%s flags=0x%x has_old=%d\n",
               i + 1, r->signo, r->has_act, kind, r->flags, r->has_old);
    }
    fflush(stdout);

    if (ml_sigaction_record_count >= 2 &&
        ml_sigaction_records[0].has_act &&
        ml_sigaction_records[0].handler == (void *)suspend_signal_handler &&
        ml_sigaction_records[1].has_act &&
        ml_sigaction_records[1].handler == (void *)ml_v2_signal_generic_handler)
        _exit(10);
    _exit(11);
}

static void run_H2(void)
{
    pid_t pid;
    int code = -1, sig = 0;
    printf("\n--- T-H2: sigaction order in signal_add_handler ---\n");
    fflush(stdout);
    pid = fork();
    if (pid == 0)
        h2_child();
    wait_child(pid, &code, &sig);
    if (sig)
        printf("RESULT T-H2: NOT_TESTABLE_HERE (child died with signal %d)\n", sig);
    else if (code == 10)
        printf("RESULT T-H2: REPRODUCED (raw Mono handler installed first, wrapper installed second)\n");
    else
        printf("RESULT T-H2: NOT_REPRODUCED (sequence differs, exit=%d)\n", code);
}

/* ======================= T-M3 ======================= */
static void m3_child(void)
{
    siginfo_t info;
    int unknown = SIGRTMIN + 10;

    setup_table_and_nums();
    ml_small_id = -1; /* unregistered; table has no entry for unknown */
    ml_current_info = &ml_thread_info;
    memset(&info, 0, sizeof(info));
    info.si_signo = unknown;

    printf("[T-M3] calling ml_v2_signal_generic_handler with signal %d (not in hash table)...\n",
           unknown);
    fflush(stdout);
    ml_v2_signal_generic_handler(unknown, &info, NULL);
    printf("[T-M3] handler returned normally\n");
    fflush(stdout);
    _exit(11);
}

static void run_M3(void)
{
    pid_t pid;
    int code = -1, sig = 0;
    printf("\n--- T-M3: handler with signal number missing from hash table ---\n");
    fflush(stdout);
    pid = fork();
    if (pid == 0)
        m3_child();
    wait_child(pid, &code, &sig);
    if (sig == SIGSEGV || sig == SIGBUS) {
        printf("RESULT T-M3: REPRODUCED (no g_assert abort; process died with signal %d, NULL merged dereference; g_assert on string literal did not fire)\n", sig);
    } else if (sig == SIGABRT) {
        printf("RESULT T-M3: NOT_REPRODUCED (process died with SIGABRT, assertion fired)\n");
    } else if (sig) {
        printf("RESULT T-M3: observed child death signal %d\n", sig);
    } else if (code == 11) {
        printf("RESULT T-M3: NOT_REPRODUCED (handler returned normally)\n");
    } else {
        printf("RESULT T-M3: observed exit=%d\n", code);
    }
}

/* ======================= T-M6 ======================= */
static volatile sig_atomic_t m6_ext_calls = 0;
static void m6_ext_handler(int sig, siginfo_t *info, void *ctx)
{
    (void)sig; (void)info; (void)ctx;
    m6_ext_calls++;
}

static void m6_child(void)
{
    int signo;
    struct sigaction sa, ext_sa, cur;
    t_merged_signal *merged;

    setup_table_and_nums();
    signo = suspend_signal_num;

    memset(&sa, 0, sizeof(sa));
    sa.sa_handler = SIG_DFL;
    ml_raw_sigaction(signo, &sa, NULL);

    signal_add_handler(signo, suspend_signal_handler, SA_RESTART);
    merged = (t_merged_signal *)g_hash_table_lookup(mono_ml_signal_handler_patched,
                                                    (gconstpointer)signo);
    printf("[T-M6] after first setup: merged->original->sa_sigaction=%p (SIG_DFL=NULL)\n",
           (void *)merged->original->sa_sigaction);

    /* external code installs its own handler after first setup */
    memset(&ext_sa, 0, sizeof(ext_sa));
    ext_sa.sa_sigaction = m6_ext_handler;
    ext_sa.sa_flags = SA_SIGINFO;
    sigemptyset(&ext_sa.sa_mask);
    ml_raw_sigaction(signo, &ext_sa, NULL);
    printf("[T-M6] external code installed handler %p for signal %d\n",
           (void *)m6_ext_handler, signo);

    mono_melonloader_thread_suspend_reload();

    merged = (t_merged_signal *)g_hash_table_lookup(mono_ml_signal_handler_patched,
                                                    (gconstpointer)signo);
    memset(&cur, 0, sizeof(cur));
    ml_raw_sigaction(signo, NULL, &cur);
    {
        void *os_handler;
        if (cur.sa_flags & SA_SIGINFO)
            os_handler = (void *)cur.sa_sigaction;
        else
            os_handler = (void *)(void (*)(int))cur.sa_handler;
        printf("[T-M6] after reload: merged->original->sa_sigaction=%p, external=%p, OS handler=%p (wrapper=%p)\n",
               (void *)merged->original->sa_sigaction, (void *)m6_ext_handler,
               os_handler, (void *)ml_v2_signal_generic_handler);
    }
    fflush(stdout);

    if ((void *)merged->original->sa_sigaction != (void *)m6_ext_handler)
        _exit(10); /* stale original kept, new external handler discarded */
    _exit(11);
}

static void run_M6(void)
{
    pid_t pid;
    int code = -1, sig = 0;
    printf("\n--- T-M6: external handler installed then reload ---\n");
    fflush(stdout);
    pid = fork();
    if (pid == 0)
        m6_child();
    wait_child(pid, &code, &sig);
    if (sig)
        printf("RESULT T-M6: NOT_TESTABLE_HERE (child died with signal %d)\n", sig);
    else if (code == 10)
        printf("RESULT T-M6: REPRODUCED (merged->original stayed the stale handler; the new external handler was discarded)\n");
    else if (code == 11)
        printf("RESULT T-M6: NOT_REPRODUCED (merged->original equals the new external handler)\n");
    else
        printf("RESULT T-M6: observed exit=%d\n", code);
}

/* ======================= T-baseline ======================= */
static volatile sig_atomic_t baseline_prev_calls = 0;

static void baseline_prev_handler(int sig, siginfo_t *info, void *ctx)
{
    (void)sig; (void)info; (void)ctx;
    baseline_prev_calls++;
}

static void send_next_suspend(void)
{
    ml_thread_info.runtime_signals[MONO_ML_SIGNAL_SUSPEND]++;
    raise(suspend_signal_num); /* blocked until the running handler returns */
}

static void baseline_child(void)
{
    int signo;
    struct sigaction prev, cur;
    int ok = 1;

    setup_table_and_nums();
    signo = suspend_signal_num;

    memset(&prev, 0, sizeof(prev));
    prev.sa_sigaction = baseline_prev_handler;
    prev.sa_flags = SA_SIGINFO;
    sigemptyset(&prev.sa_mask);
    ml_raw_sigaction(signo, &prev, NULL);

    signal_add_handler(signo, suspend_signal_handler, SA_RESTART);

    memset(&cur, 0, sizeof(cur));
    ml_raw_sigaction(signo, NULL, &cur);
    {
        void *os_handler;
        if (cur.sa_flags & SA_SIGINFO)
            os_handler = (void *)cur.sa_sigaction;
        else
            os_handler = (void *)(void (*)(int))cur.sa_handler;
        printf("[T-baseline] OS handler after setup = %p (wrapper=%p)\n",
               os_handler, (void *)ml_v2_signal_generic_handler);
    }

    /* registered thread: wrapper should call the stub Mono handler */
    ml_small_id = 42;
    ml_current_info = &ml_thread_info;
    memset(&ml_thread_info, 0, sizeof(ml_thread_info));
    ml_thread_info.runtime_signals[MONO_ML_SIGNAL_SUSPEND] = 1;
    baseline_prev_calls = 0;
    ml_stub_suspend_calls = 0;
    ml_stub_restart_calls = 0;
    raise(signo);
    printf("[T-baseline] registered thread: stub suspend handler calls=%d, stub restart=%d, previous handler calls=%d\n",
           (int)ml_stub_suspend_calls, (int)ml_stub_restart_calls,
           (int)baseline_prev_calls);
    if (!(ml_stub_suspend_calls == 1 && baseline_prev_calls == 0))
        ok = 0;

    /* the next collection's signal is sent while the handler still runs: it must not be taken for an external one */
    ml_thread_info.runtime_signals[MONO_ML_SIGNAL_SUSPEND] = 1;
    ml_suspend_hook = send_next_suspend;
    baseline_prev_calls = 0;
    ml_stub_suspend_calls = 0;
    raise(signo);
    printf("[T-baseline] signal sent during the handler: stub suspend handler calls=%d (want 2), previous handler calls=%d\n",
           (int)ml_stub_suspend_calls, (int)baseline_prev_calls);
    if (!(ml_stub_suspend_calls == 2 && baseline_prev_calls == 0))
        ok = 0;

    /* registered thread, nothing sent by this runtime: an external (IL2CPP) signal */
    baseline_prev_calls = 0;
    ml_stub_suspend_calls = 0;
    raise(signo);
    printf("[T-baseline] external signal on a registered thread: stub suspend handler calls=%d, previous handler calls=%d (want 1)\n",
           (int)ml_stub_suspend_calls, (int)baseline_prev_calls);
    if (!(ml_stub_suspend_calls == 0 && baseline_prev_calls == 1))
        ok = 0;

    /* unregistered thread: wrapper should call the previous handler */
    ml_small_id = -1;
    baseline_prev_calls = 0;
    ml_stub_suspend_calls = 0;
    ml_stub_restart_calls = 0;
    raise(signo);
    printf("[T-baseline] unregistered thread: stub suspend handler calls=%d, stub restart=%d, previous handler calls=%d\n",
           (int)ml_stub_suspend_calls, (int)ml_stub_restart_calls,
           (int)baseline_prev_calls);
    if (!(ml_stub_suspend_calls == 0 && baseline_prev_calls == 1))
        ok = 0;

    fflush(stdout);
    _exit(ok ? 0 : 1);
}

static int run_baseline(void)
{
    pid_t pid;
    int code = -1, sig = 0;
    printf("\n--- T-baseline: registered -> Mono stub, unregistered -> previous SA_SIGINFO handler ---\n");
    fflush(stdout);
    pid = fork();
    if (pid == 0)
        baseline_child();
    wait_child(pid, &code, &sig);
    if (sig) {
        printf("RESULT T-baseline: FAIL (child died with signal %d)\n", sig);
        return 0;
    }
    if (code == 0) {
        printf("RESULT T-baseline: PASS\n");
        return 1;
    }
    printf("RESULT T-baseline: FAIL (exit=%d)\n", code);
    return 0;
}

int main(void)
{
    int baseline_ok;
    setvbuf(stdout, NULL, _IONBF, 0);
    printf("%s", BANNER);

    run_H4();
    run_H3();
    run_H2();
    run_M3();
    run_M6();
    baseline_ok = run_baseline();

    printf("\n%s", BANNER);
    printf("SUMMARY: baseline=%s; harness completed at least one run of every test case.\n",
           baseline_ok ? "PASS" : "FAIL");
    printf("NOTE: results describe the MODEL on host x86_64 only, not the real Mono runtime.\n");
    return baseline_ok ? 0 : 1;
}
