# LemonBench results (host machine, not Android)

- Date (UTC): 2026-12-19 21:43
- Runtime: .NET 8.0.34, X64, GC server=False
- OS: Ubuntu 24.04.5 LTS, logical CPUs: 4

## Simulation workload

| Agents | Variant | Frames | Init ms | Avg ms | p50 ms | p95 ms | p99 ms | Max ms | Sim ops/s | CPU cores | Alloc B/frame | GC0/1/2 | Peak WS MiB | Checksum |
|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---|
| 1000 | baseline | 600 | 0.7 | 1.385 | 1.029 | 4.640 | 7.780 | 7.997 | 1.178E+006 | 1.02 | 38069 | 0/0/0 | 53 | 3F60D1920013715F |
| 1000 | optimized | 600 | 1.0 | 0.153 | 0.135 | 0.180 | 0.263 | 5.346 | 1.069E+007 | 0.98 | 30 | 0/0/0 | 55 | 3F60D1920013715F |
| 1000 | optimized-mt | 600 | 0.0 | 0.193 | 0.163 | 0.251 | 0.658 | 8.852 | 8.452E+006 | 1.64 | 1838 | 0/0/0 | 56 | 3F60D1920013715F |
| 5000 | baseline | 240 | 0.3 | 24.214 | 25.368 | 26.712 | 28.310 | 34.486 | 3.362E+005 | 1.00 | 241240 | 0/0/0 | 92 | DF89375DDD7C3246 |
| 5000 | optimized | 240 | 0.2 | 0.447 | 0.443 | 0.482 | 0.497 | 1.530 | 1.819E+007 | 1.02 | 342 | 0/0/0 | 92 | DF89375DDD7C3246 |
| 5000 | optimized-mt | 240 | 1.4 | 0.587 | 0.575 | 0.643 | 0.911 | 1.983 | 1.385E+007 | 2.27 | 2664 | 0/0/0 | 92 | DF89375DDD7C3246 |
| 10000 | baseline | 120 | 1.1 | 92.416 | 102.472 | 110.077 | 114.038 | 114.754 | 1.725E+005 | 1.01 | 516442 | 0/0/0 | 97 | 26EC5119E2E7CAED |
| 10000 | optimized | 120 | 0.3 | 1.164 | 1.128 | 1.186 | 1.310 | 7.789 | 1.370E+007 | 1.00 | 1351 | 0/0/0 | 98 | 26EC5119E2E7CAED |
| 10000 | optimized-mt | 120 | 0.3 | 1.510 | 1.667 | 2.071 | 2.584 | 3.186 | 1.056E+007 | 2.37 | 3633 | 0/0/0 | 98 | 26EC5119E2E7CAED |
| 25000 | baseline | 40 | 0.9 | 479.542 | 503.943 | 602.659 | 609.913 | 612.709 | 7.740E+004 | 1.00 | 1291073 | 0/0/0 | 98 | 51B2A50CE6C4BA41 |
| 25000 | optimized | 40 | 0.9 | 1.917 | 1.928 | 1.991 | 2.255 | 2.394 | 1.936E+007 | 1.04 | 10668 | 0/0/0 | 100 | 51B2A50CE6C4BA41 |
| 25000 | optimized-mt | 40 | 0.8 | 1.364 | 1.359 | 1.551 | 1.843 | 2.017 | 2.720E+007 | 1.65 | 13085 | 0/0/0 | 100 | 51B2A50CE6C4BA41 |
| 50000 | baseline | 16 | 1.8 | 2667.696 | 2831.326 | 3953.222 | 4128.196 | 4171.940 | 2.657E+004 | 1.00 | 2502430 | 0/0/0 | 99 | 51777AD7B537DC88 |
| 50000 | optimized | 16 | 1.8 | 3.962 | 4.064 | 4.134 | 4.159 | 4.165 | 1.789E+007 | 0.95 | 54744 | 0/0/0 | 102 | 51777AD7B537DC88 |
| 50000 | optimized-mt | 16 | 1.6 | 2.681 | 2.712 | 2.962 | 3.057 | 3.081 | 2.644E+007 | 1.40 | 57281 | 0/0/0 | 102 | 51777AD7B537DC88 |

All variants produced identical checksums at every scale (equivalent simulation results).

### Speedup vs baseline (average frame time)

| Agents | optimized | optimized-mt |
|---:|---:|---:|
| 1000 | 9.1x | 7.2x |
| 5000 | 54.1x | 41.2x |
| 10000 | 79.4x | 61.2x |
| 25000 | 250.2x | 351.5x |
| 50000 | 673.4x | 995.1x |

## Sustained run (60 s, optimized, 50000 agents)

| Window | Frames | Avg ms | p95 ms | p99 ms | Alloc B | GC0/1/2 |
|---:|---:|---:|---:|---:|---:|---|
| 1 | 4362 | 2.292 | 3.733 | 4.163 | 882920 | 0/0/0 |
| 2 | 5893 | 1.696 | 1.797 | 1.892 | 64 | 0/0/0 |
| 3 | 6076 | 1.645 | 1.788 | 1.975 | 0 | 0/0/0 |
| 4 | 6198 | 1.613 | 1.689 | 1.991 | 600 | 0/0/0 |
| 5 | 6254 | 1.599 | 1.685 | 2.095 | 0 | 0/0/0 |
| 6 | 6301 | 1.587 | 1.693 | 1.890 | 0 | 0/0/0 |


## Loader micro-benchmarks

### Per-frame MelonEvent dispatch (OnUpdate + OnLateUpdate + OnFixedUpdate + OnGUI, empty callbacks)

| Mods | Legacy: all subscribed (ns/frame) | Filtered, no overrides | Filtered, OnUpdate only |
|---:|---:|---:|---:|
| 10 | 65 | 21 | 32 |
| 50 | 325 | 22 | 93 |
| 200 | 1520 | 11 | 308 |

### MelonLogger file writer (FileStream BufferSize=0, AutoFlush): char buffer 1 (old) vs 4096 (new)

| Line chars | Lines | Old us/line | New us/line |
|---:|---:|---:|---:|
| 80 | 20000 | 0.40 | 0.34 |
| 300 | 20000 | 1.04 | 0.44 |
| 1000 | 20000 | 2.85 | 0.79 |

