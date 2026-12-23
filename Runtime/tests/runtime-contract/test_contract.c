// Host-side reproduction of the HOST_RUNTIME_CONTRACT truncation (Runtime/patches/0002, 0003).
// The helper under test is extracted from patch 0003 into lemon_helper.inc by test.sh.
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
typedef int gboolean;
#define TRUE 1
#define FALSE 0
#define SIZEOF_VOID_P 8
#define STRING_LENGTH(s) (sizeof(s) - 1)
#include "lemon_helper.inc"

static int failures;
#define CHECK(cond, msg) do { if (cond) printf("ok   %s\n", msg); else { printf("FAIL %s\n", msg); failures++; } } while (0)

static void format_ptr(char *buf, size_t size, unsigned long long p) { snprintf(buf, size, "0x%llx", p); }

static gboolean accepts(const char *text) {
    char *end = NULL;
    unsigned long long raw = strtoull(text, &end, 0);
    return lemon_is_plausible_contract_pointer(text, end, raw);
}

int main(void) {
    // A tagged scudo heap pointer whose 15 leading digits match the device trace.
    const unsigned long long device_ptr = 0xb400007353583f10ULL;
    char old_buf[STRING_LENGTH("0xffffffffffffffff")];      // hostpolicy 10.0.16
    char new_buf[STRING_LENGTH("0xffffffffffffffff") + 1];  // patch 0002 / upstream main
    format_ptr(old_buf, sizeof old_buf, device_ptr);
    format_ptr(new_buf, sizeof new_buf, device_ptr);

    CHECK(strcmp(old_buf, "0xb400007353583f1") == 0, "stock buffer truncates to the value in the device trace");
    CHECK(strtoull(new_buf, NULL, 0) == device_ptr, "patched buffer round-trips a 16-digit tagged pointer");
    CHECK(strtoull(old_buf, NULL, 0) != device_ptr, "truncated value is not the contract address");

    CHECK(!accepts(old_buf), "Mono check rejects the truncated device value");
    CHECK(accepts(new_buf), "Mono check accepts a full tagged pointer");
    CHECK(accepts("0x7ffd12345678"), "Mono check accepts an untagged user-space pointer");
    CHECK(!accepts("0x0"), "Mono check rejects zero");
    CHECK(!accepts(""), "Mono check rejects an empty value");
    CHECK(!accepts("0x7ffd12345678zz"), "Mono check rejects trailing garbage");
    CHECK(!accepts("0x7ffd12345674"), "Mono check rejects a misaligned pointer");
    CHECK(!accepts("0x0b40000735358400"), "Mono check rejects bits 48-55 set (aligned truncation case)");

    // Every possible dropped digit: a truncated tagged pointer must never be accepted.
    int accepted = 0;
    for (unsigned d = 0; d < 16; d++) {
        char buf[STRING_LENGTH("0xffffffffffffffff")];
        format_ptr(buf, sizeof buf, (device_ptr & ~0xfULL) | d);
        accepted += accepts(buf);
    }
    CHECK(accepted == 0, "no truncated variant of the device pointer is accepted");

    printf("%s (%d failure%s)\n", failures ? "FAILED" : "PASSED", failures, failures == 1 ? "" : "s");
    return failures != 0;
}
