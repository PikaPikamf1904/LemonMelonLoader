# Signal-model test harness (MODEL ONLY, host x86_64; not the real Mono runtime).
INPUT ?= ../../../.build/runtime-10.0.16/src/src/mono/mono/utils/mono-threads-posix-signals.c  # written by tools/build-runtime.sh (patch applied)
CC ?= gcc
CFLAGS ?= -Wall -g -O0
GLIB_CFLAGS := $(shell pkg-config --cflags glib-2.0)
GLIB_LIBS := $(shell pkg-config --libs glib-2.0)

all: signal_model_harness

model_extract.inc: extract.py $(INPUT)
	python3 extract.py $(INPUT) model_extract.inc

signal_model_harness: harness.c stubs.h model_extract.inc
	$(CC) $(CFLAGS) $(GLIB_CFLAGS) harness.c -o signal_model_harness $(GLIB_LIBS)

# Exit 0 when the harness ran (even if findings are REPRODUCED).
# Exit non-zero only if the build breaks or the baseline test fails.
test: signal_model_harness
	./signal_model_harness

clean:
	rm -f signal_model_harness model_extract.inc

.PHONY: all test clean
