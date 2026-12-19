# LemonBench results (host machine, not Android)

- Date (UTC): 2026-12-19 21:02
- Runtime: .NET 8.0.34, X64, GC server=False
- OS: Ubuntu 24.04.5 LTS, logical CPUs: 4

## Simulation workload

| Agents | Variant | Frames | Init ms | Avg ms | p50 ms | p95 ms | p99 ms | Max ms | Sim ops/s | CPU cores | Alloc B/frame | GC0/1/2 | Peak WS MiB | Checksum |
|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---|
| 1000 | baseline | 600 | 0.7 | 1.254 | 0.867 | 4.421 | 7.242 | 7.468 | 1.301E+006 | 1.02 | 38069 | 0/0/0 | 53 | 3F60D1920013715F |
| 1000 | optimized | 600 | 0.9 | 0.150 | 0.132 | 0.176 | 0.257 | 5.260 | 1.090E+007 | 1.00 | 70 | 0/0/0 | 55 | 3F60D1920013715F |
| 1000 | optimized-mt | 600 | 0.0 | 0.166 | 0.152 | 0.180 | 0.195 | 8.154 | 9.802E+006 | 1.40 | 1840 | 0/0/0 | 56 | 3F60D1920013715F |
| 5000 | baseline | 240 | 0.2 | 19.207 | 20.291 | 20.768 | 21.823 | 24.285 | 4.238E+005 | 1.01 | 241240 | 0/0/0 | 92 | DF89375DDD7C3246 |
| 5000 | optimized | 240 | 0.2 | 0.448 | 0.441 | 0.483 | 0.523 | 1.643 | 1.817E+007 | 1.02 | 382 | 0/0/0 | 92 | DF89375DDD7C3246 |
| 5000 | optimized-mt | 240 | 1.5 | 0.708 | 0.679 | 0.926 | 1.237 | 1.349 | 1.150E+007 | 2.29 | 2694 | 0/0/0 | 92 | DF89375DDD7C3246 |
| 10000 | baseline | 120 | 1.3 | 71.824 | 80.227 | 82.585 | 84.462 | 87.969 | 2.220E+005 | 1.01 | 516442 | 0/0/0 | 97 | 26EC5119E2E7CAED |
| 10000 | optimized | 120 | 0.4 | 1.153 | 1.115 | 1.184 | 1.275 | 7.768 | 1.383E+007 | 1.01 | 1391 | 0/0/0 | 97 | 26EC5119E2E7CAED |
| 10000 | optimized-mt | 120 | 0.3 | 1.625 | 1.592 | 1.883 | 2.103 | 3.044 | 9.812E+006 | 2.26 | 3675 | 0/0/0 | 97 | 26EC5119E2E7CAED |
| 25000 | baseline | 40 | 1.1 | 490.049 | 529.910 | 601.217 | 628.933 | 645.047 | 7.574E+004 | 1.00 | 1291073 | 0/0/0 | 98 | 51B2A50CE6C4BA41 |
| 25000 | optimized | 40 | 1.0 | 2.032 | 2.021 | 2.348 | 2.396 | 2.408 | 1.826E+007 | 1.11 | 10708 | 0/0/0 | 99 | 51B2A50CE6C4BA41 |
| 25000 | optimized-mt | 40 | 0.8 | 1.491 | 1.405 | 2.162 | 2.904 | 3.114 | 2.489E+007 | 1.67 | 13043 | 0/0/0 | 99 | 51B2A50CE6C4BA41 |
| 50000 | baseline | 16 | 1.9 | 3055.361 | 3772.373 | 3944.327 | 3980.236 | 3989.213 | 2.320E+004 | 1.00 | 2502430 | 0/0/0 | 99 | 51777AD7B537DC88 |
| 50000 | optimized | 16 | 2.0 | 4.287 | 4.356 | 4.568 | 4.578 | 4.581 | 1.653E+007 | 0.87 | 54844 | 0/0/0 | 102 | 51777AD7B537DC88 |
| 50000 | optimized-mt | 16 | 1.5 | 3.146 | 3.180 | 3.590 | 3.621 | 3.629 | 2.253E+007 | 1.59 | 57324 | 0/0/0 | 102 | 51777AD7B537DC88 |

All variants produced identical checksums at every scale (equivalent simulation results).

### Speedup vs baseline (average frame time)

| Agents | optimized | optimized-mt |
|---:|---:|---:|
| 1000 | 8.4x | 7.5x |
| 5000 | 42.9x | 27.1x |
| 10000 | 62.3x | 44.2x |
| 25000 | 241.1x | 328.7x |
| 50000 | 712.7x | 971.2x |

## Sustained run (60 s, optimized, 50000 agents)

| Window | Frames | Avg ms | p95 ms | p99 ms | Alloc B | GC0/1/2 |
|---:|---:|---:|---:|---:|---:|---|
| 1 | 4112 | 2.431 | 4.044 | 4.469 | 1047360 | 0/0/0 |
| 2 | 5725 | 1.746 | 1.875 | 2.129 | 229000 | 0/0/0 |
| 3 | 6313 | 1.583 | 1.711 | 1.885 | 252520 | 0/0/0 |
| 4 | 6563 | 1.523 | 1.618 | 1.825 | 262520 | 0/0/0 |
| 5 | 6452 | 1.550 | 1.630 | 1.763 | 258080 | 0/0/0 |
| 6 | 6160 | 1.623 | 1.798 | 2.177 | 246400 | 0/0/0 |


## Loader micro-benchmarks

### Per-frame MelonEvent dispatch (OnUpdate + OnLateUpdate + OnFixedUpdate + OnGUI, empty callbacks)

| Mods | Legacy: all subscribed (ns/frame) | Filtered, no overrides | Filtered, OnUpdate only |
|---:|---:|---:|---:|
| 10 | 714 | 10 | 22 |
| 50 | 300 | 10 | 89 |
| 200 | 1461 | 10 | 276 |

### MelonLogger file writer (FileStream BufferSize=0, AutoFlush): char buffer 1 (old) vs 4096 (new)

| Line chars | Lines | Old us/line | New us/line |
|---:|---:|---:|---:|
| 80 | 20000 | 0.33 | 0.33 |
| 300 | 20000 | 1.04 | 0.42 |
| 1000 | 20000 | 2.81 | 0.74 |

