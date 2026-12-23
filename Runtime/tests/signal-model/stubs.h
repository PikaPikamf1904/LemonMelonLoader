/*
 * Minimal Mono/glib stubs for the signal-model test harness.
 *
 * THIS IS A MODEL, NOT THE REAL MONO RUNTIME.
 * Real glib is used for GHashTable. Mono types and helpers are stubbed.
 * Macros for malloc/free/sigaction are defined at the bottom, AFTER the real
 * libc functions are captured, so that model_extract.inc (included after this
 * header) records allocations and sigaction install order.
 */
#ifndef SIGNAL_MODEL_STUBS_H
#define SIGNAL_MODEL_STUBS_H

#include <glib.h>
#include <errno.h>
#include <pthread.h>
#include <signal.h>
#include <stddef.h>
#include <stdlib.h>
#include <string.h>

/* ---- MonoThreadInfo stub: only fields used by the extracted functions ---- */
enum {
    MONO_ML_SIGNAL_SUSPEND = 0,
    MONO_ML_SIGNAL_RESTART = 1,
    MONO_ML_SIGNAL_ABORT = 2,
    MONO_ML_SIGNAL_COUNT = 3
};

typedef struct MonoThreadInfo {
    gint32 runtime_signals[MONO_ML_SIGNAL_COUNT];
} MonoThreadInfo;

static gint32 mono_atomic_load_i32(volatile gint32 *p) { return __atomic_load_n(p, __ATOMIC_SEQ_CST); }
static gint32 mono_atomic_dec_i32(volatile gint32 *p) { return __atomic_sub_fetch(p, 1, __ATOMIC_SEQ_CST); }

/* ---- THREADS_SUSPEND_DEBUG: no-op ---- */
#define THREADS_SUSPEND_DEBUG(...) ((void)0)

/* ---- tracking state ---- */
typedef struct MlSigactionRecord {
    int signo;
    int has_act;
    void *handler;
    int flags;
    int has_old;
} MlSigactionRecord;

#define ML_MAX_RECORDS 8192
static MlSigactionRecord ml_sigaction_records[ML_MAX_RECORDS];
static int ml_sigaction_record_count = 0;
static int ml_record_sigaction_enabled = 1;

static long ml_malloc_count = 0;
static long ml_free_count = 0;
static long ml_live_alloc_count = 0;

static long ml_hp_save_calls = 0;
static long ml_hp_restore_calls = 0;
static volatile sig_atomic_t ml_stub_suspend_calls = 0;
static volatile sig_atomic_t ml_stub_restart_calls = 0;
static int ml_last_errno = 0;

/* ---- controllable per-test Mono state ---- */
static MonoThreadInfo ml_thread_info;
static MonoThreadInfo *ml_current_info = &ml_thread_info;
static int ml_small_id = -1;

/* ---- real libc wrappers (defined before macros) ---- */
static int ml_raw_sigaction(int signo, const struct sigaction *act, struct sigaction *oldact)
{
    return sigaction(signo, act, oldact);
}

static void *ml_tracked_malloc(size_t sz)
{
    ml_malloc_count++;
    ml_live_alloc_count++;
    return malloc(sz);
}

static void ml_tracked_free(void *p)
{
    ml_free_count++;
    ml_live_alloc_count--;
    free(p);
}

static int ml_tracked_sigaction(int signo, const struct sigaction *act, struct sigaction *oldact)
{
    if (ml_record_sigaction_enabled && ml_sigaction_record_count < ML_MAX_RECORDS) {
        MlSigactionRecord *r = &ml_sigaction_records[ml_sigaction_record_count++];
        r->signo = signo;
        r->has_act = (act != NULL);
        r->handler = NULL;
        r->flags = 0;
        r->has_old = (oldact != NULL);
        if (act) {
            r->flags = act->sa_flags;
            if (act->sa_flags & SA_SIGINFO)
                r->handler = (void *)act->sa_sigaction;
            else
                r->handler = (void *)act->sa_handler;
        }
    }
    return ml_raw_sigaction(signo, act, oldact);
}

/* ---- stubbed Mono API used by extracted functions ---- */
static MonoThreadInfo *mono_thread_info_current(void)
{
    return ml_current_info;
}

static int mono_thread_info_get_small_id(void)
{
    return ml_small_id;
}

static unsigned long mono_native_thread_id_get(void)
{
    return (unsigned long)pthread_self();
}

static int mono_hazard_pointer_save_for_signal_handler(void)
{
    ml_hp_save_calls++;
    return 0;
}

static void mono_hazard_pointer_restore_for_signal_handler(int idx)
{
    (void)idx;
    ml_hp_restore_calls++;
}

static void mono_set_errno(int e)
{
    ml_last_errno = e;
}

static gboolean mono_is_registered_thread(void)
{
    return mono_thread_info_get_small_id() != -1;
}

/* Runs once inside the stub suspend handler, like another thread acting right after the resume notification. */
static void (*ml_suspend_hook)(void) = NULL;

static void suspend_signal_handler(int _dummy, siginfo_t *_info, void *context)
{
    (void)_dummy;
    (void)_info;
    (void)context;
    ml_stub_suspend_calls++;
    if (ml_suspend_hook) {
        void (*hook)(void) = ml_suspend_hook;
        ml_suspend_hook = NULL;
        hook();
    }
}

static void restart_signal_handler(int _dummy, siginfo_t *_info, void *context)
{
    (void)_dummy;
    (void)_info;
    (void)context;
    ml_stub_restart_calls++;
}

/* ---- macros that capture allocations and sigaction order ---- */
#define malloc(sz) ml_tracked_malloc(sz)
#define free(p) ml_tracked_free(p)
#define sigaction(signo, act, oldact) ml_tracked_sigaction((signo), (act), (oldact))

#endif /* SIGNAL_MODEL_STUBS_H */
