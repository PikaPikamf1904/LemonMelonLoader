/* Host check of what Bootstrap relies on: with mono_set_signal_chaining(1) called before Mono starts, a SIGSEGV in
 * native (non-JIT) code reaches the handler that was installed before Mono's. Without it, Mono reports the crash
 * itself and ends the process (abort() on Linux; exit(-1) on Android, mini-posix.c mono_post_native_crash_handler).
 * Usage: chain-test LIBCORECLR CORELIB_DIR chain|nochain */
#include <dlfcn.h>
#include <signal.h>
#include <stdio.h>
#include <string.h>
#include <unistd.h>

static void previous_handler(int sig, siginfo_t *info, void *ctx) {
    (void)info; (void)ctx;
    static const char msg[] = "CHAINED: previous SIGSEGV handler ran\n";
    if (sig == SIGSEGV) write(1, msg, sizeof msg - 1);
    _exit(42);
}

int main(int argc, char **argv) {
    if (argc != 4) { fprintf(stderr, "usage: %s LIBCORECLR CORELIB_DIR chain|nochain\n", argv[0]); return 2; }
    struct sigaction sa; memset(&sa, 0, sizeof sa);
    sa.sa_sigaction = previous_handler; sa.sa_flags = SA_SIGINFO | SA_ONSTACK; sigemptyset(&sa.sa_mask);
    sigaction(SIGSEGV, &sa, NULL);

    void *lib = dlopen(argv[1], RTLD_NOW | RTLD_GLOBAL);
    if (!lib) { fprintf(stderr, "dlopen: %s\n", dlerror()); return 2; }
    void (*set_chaining)(int) = (void (*)(int))dlsym(lib, "mono_set_signal_chaining");
    void (*set_path)(const char *) = (void (*)(const char *))dlsym(lib, "mono_set_assemblies_path");
    void *(*jit_init)(const char *) = (void *(*)(const char *))dlsym(lib, "mono_jit_init");
    if (!set_chaining || !set_path || !jit_init) { fprintf(stderr, "missing exports\n"); return 2; }
    if (strcmp(argv[3], "chain") == 0) set_chaining(1);
    set_path(argv[2]);
    if (!jit_init("chain-test")) { fprintf(stderr, "mono_jit_init failed\n"); return 2; }
    printf("mono initialized; faulting in native code\n"); fflush(stdout);
    *(volatile int *)0x10 = 1;
    printf("NOT REACHED\n");
    return 3;
}
