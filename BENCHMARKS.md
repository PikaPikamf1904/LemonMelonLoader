# Benchmarks

**Every number here was measured on the host build container, not on Android.** The host has 4 vCPUs
(Intel Xeon @ 2.30 GHz, x64), runs Ubuntu 24.04.5 and .NET 8.0.34 with workstation GC. ARM64 phones differ in
clock speed, cache, big.LITTLE scheduling, thermal throttling and GC budget. Treat these figures as relative
comparisons between code paths, not as device frame times. HANDOFF.md ("Next steps") lists the device checks still to run.

Raw output is in `Performance/Benchmarks/results/host-results.md`, from the run of 2026-12-19 21:43 UTC
(`tools/test.sh --full`). To reproduce, run `tools/test.sh --full`, or run LemonBench directly:

```
dotnet run -c Release --project Performance/Benchmarks/LemonBench -- \
  --sustained-seconds 60 --micro --out Performance/Benchmarks/results/host-results.md
```

## Workload

LemonBench is an original 2D swarm simulation with two teams. Each agent finds the nearest enemy in sense
range, moves toward it, and fires projectiles; hits generate events. Three variants run the same rules:

- **baseline**: the naive approach common in mods. One class per agent, an O(n²) enemy scan that returns a new
  `List` per agent, and new objects for each projectile and event.
- **optimized**: SoA arrays, a `UniformGrid2D` per team with struct visitors, stable in-place projectile
  compaction, and `RingQueue` events. Allocation-free in steady state.
- **optimized-mt**: the optimized variant with target selection run through `Parallel.For`.

The variants share scalar math (`SimMath`) and break ties by agent id. An FNV-1a hash of the final state must
match across all three, or LemonBench exits with code 2. **All checksums matched at every scale.**

## Results: frame time

| Agents | Frames | Baseline avg / p95 / p99 ms | Optimized avg / p95 / p99 ms | Optimized-mt avg ms | Speedup (opt) |
|---:|---:|---|---|---:|---:|
| 1,000 | 600 | 1.385 / 4.640 / 7.780 | 0.153 / 0.180 / 0.263 | 0.193 | 9.1× |
| 5,000 | 240 | 24.214 / 26.712 / 28.310 | 0.447 / 0.482 / 0.497 | 0.587 | 54× |
| 10,000 | 120 | 92.416 / 110.077 / 114.038 | 1.164 / 1.186 / 1.310 | 1.510 | 79× |
| 25,000 | 40 | 479.542 / 602.659 / 609.913 | 1.917 / 1.991 / 2.255 | 1.364 | 250× |
| 50,000 | 16 | 2667.696 / 3953.222 / 4128.196 | 3.962 / 4.134 / 4.159 | 2.681 | 673× |

Medians, max values, sim operations per second, CPU cores used, peak working set and init time are in the raw
file. Most of the gain is algorithmic: the grid replaces the O(n²) scan. That is why the speedup grows with
agent count.

**Multithreading helps only at 25k agents and above.** Below that, `Parallel.For` overhead costs more than it
saves. On phones, small cores and thermal limits may move this crossover point, so measure on the device before
enabling it.

## Results: allocations and GC

| Agents | Baseline B/frame | Optimized B/frame |
|---:|---:|---:|
| 1,000 | 38,069 | 30 |
| 10,000 | 516,442 | 1,351 |
| 50,000 | 2,502,430 | 54,744 |

The optimized figures in short runs include one-time warm-up: buffers growing to their working size and JIT
tier-up. With only 16 frames at 50k agents, that one-time cost dominates the per-frame average. Steady-state
allocation is measured by the sustained run below.

No run recorded any GC (0/0/0) on the host, because the host's gen0 budget is large. A phone's gen0 budget is
smaller, so the baseline's 0.5–2.5 MB per frame would trigger frequent collections there. This is inferred, not
measured.

## Sustained run (optimized, 50k agents, 60 s, 10 s windows)

| Window | Frames | Avg ms | p95 ms | p99 ms | Alloc B | GCs |
|---:|---:|---:|---:|---:|---:|---|
| 1 | 4362 | 2.292 | 3.733 | 4.163 | 882,920 | 0 |
| 2 | 5893 | 1.696 | 1.797 | 1.892 | 64 | 0 |
| 3 | 6076 | 1.645 | 1.788 | 1.975 | 0 | 0 |
| 4 | 6198 | 1.613 | 1.689 | 1.991 | 600 | 0 |
| 5 | 6254 | 1.599 | 1.685 | 2.095 | 0 | 0 |
| 6 | 6301 | 1.587 | 1.693 | 1.890 | 0 | 0 |

Window 1 contains the warm-up. After that, each window allocates 0–600 bytes over about 6,000 frames. The
remaining bytes come from the runtime or the measurement harness, not from the simulation step; a dedicated probe
over 3,000-frame windows showed 0 B. An earlier run allocated 40 B per frame because a `Parallel.For` lambda
captured a local inside `Step`. C# hoists a captured closure to the top of the method, so it was allocated on
every call even when the parallel path was off. Moving the lambda into its own method fixed it. That fix is why
the hot-path rule in AGENTS.md requires a zero-allocation test.

## Loader micro-benchmarks

These measure the loader changes directly: the callback filter and the log buffer.

Per-frame MelonEvent dispatch, all four frame events, with empty mod callbacks (ns/frame):

| Mods | Legacy (all subscribed) | Filtered, no overrides | Filtered, OnUpdate only |
|---:|---:|---:|---:|
| 10 | 65 | 21 | 32 |
| 50 | 325 | 22 | 93 |
| 200 | 1,520 | 11 | 308 |

Mods that override no frame callbacks no longer cost anything per frame. The absolute savings are small: about
1.2 µs per frame with 200 mods. Dispatch was never a large cost; the change removes overhead that grows with mod
count. The `--melonloader.legacyframecallbacks` launch option restores the old behaviour.

MelonLogger file writer, `StreamWriter` char buffer 1 (old) vs 4096 (new), AutoFlush on (µs/line):

| Line chars | Old | New |
|---:|---:|---:|
| 80 | 0.40 | 0.34 |
| 300 | 1.04 | 0.44 |
| 1000 | 2.85 | 0.79 |

With a 1-char buffer, every character went into a separate encoder chunk. Lines are still flushed one at a
time, so the log file still reflects each line immediately.

## Assembly generation (first launch only)

NeonDrop's 65 MB `libil2cpp.so` on the host build of the device runtime (x64, Mono 10.0.16, 4 cores), two runs each, one at a time.
Not Android numbers: a tablet is slower, and how much memory it keeps depends on its own stacks.

| | 92b1ad3 | now |
|---|---|---|
| Memory in use after generation (RSS, after a collection) | 1297 / 1324 MB | 126 / 126 MB |
| Interop step | 24.5 / 24.0 s | 21.6 / 19.8 s |
| Whole generation | 35.1 / 35.0 s | 33.3 / 31.9 s, final collection included |
| Peak memory | 1.55 / 1.65 GB | 1.53 / 1.55 GB (no clear change) |
| Size of the generated folder | 57 MB | 51 MB |
| Hashing `libil2cpp.so` once (.NET 8), managed allocations | 134 ms, 66 MB | 112 ms, 0.2 MB |

## Android: before/after not measured yet

834a9cb and b18bd38 were to be compared in the emulator. That gave no usable numbers: Android kept restarting itself on the
single emulated core (DEVICE_TESTING.md, "Emulator without KVM"), so b18bd38 never got to run. One older observation, a single
cached launch of b260b8c in the emulator, is a guide to where time goes, not a benchmark: 126 s to the first frame, 17 s of
it waiting for the generator's web service, which a launch now skips when its assemblies are already checked. The comparison
is prepared for a tablet: TABLET_TESTING.md.

## Not measured

- Anything on an Android device: frame time, thermals, battery, GC on Mono/Android, or Unity frame pacing.
- Startup time of the loader itself; this needs a device and an authorized Unity 6 test app.
- Write-syscall counts for the logger. The `--syscall-probe` mode exists, but strace was not run.
