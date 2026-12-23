# Performance targets

Targets are for code in this repository. "Host" means the x86_64 Linux container used for development, which is not
representative of Android device speed. Device targets are goals, not results.

| Area | Target | Status |
|---|---|---|
| Loader per-frame dispatch for Melons that override no frame callbacks | 0 delegate calls per frame | Met (host micro-benchmark: ~10 ns/frame for 4 empty events vs ~1.4 µs for 200 legacy subscribers) |
| Loader per-frame managed allocation from `SiblingFix` | 0 B/frame | Implemented (cached Transform); not measured on device |
| Log file write | 1 `write` per line per file for lines < 4096 chars, still flushed per line | Implemented; measured lower µs/line for 300+ char lines |
| `MelonLoader.Performance` hot paths | 0 B allocated in steady state | Met, asserted by tests |
| Optimized workload steady state | 0 B/frame, 0 GCs in a 60 s run at 50k agents | Met on host (see BENCHMARKS.md) |
| Simulation equivalence | Baseline and optimized produce bit-identical state checksums at every scale | Met at 1k, 5k, 10k, 25k, 50k |
| 50k agents, optimized, host | < 16.6 ms average frame (60 FPS budget) | Met on host; device unknown |
| Native libraries | 16 KB-aligned AArch64 | Met for libs built here; **not met** for the .NET 8 runtime |
| Device: 60 FPS budget at 10k agents on a 2022 flagship (e.g. Snapdragon 8 Gen 1) | Goal | Not measured: no device |
| Device: no thermal throttling to `Severe` in a 10-minute sustained run with AdaptiveWorkload on | Goal | Not measured |

## How to measure on a device (not done here)

1. Build with `tools/build.sh`, install via the LemonLoader installer into an authorized test APK.
2. In `UserData/MelonPreferences.cfg`, section `[LemonPerformance]`, set `RecordSession = true` and
   `ThermalMonitoring = true`. Every frame time goes to `UserData/LemonPerformance/session-*.csv`, with CPU, memory, GC and
   heat every `TelemetryIntervalSeconds`. Without a computer, copy the files with a file manager.
3. Change one thing at a time. Record the same scene at least twice per side, alternating, 10 minutes each, starting cool.
4. `tools/perf/compare-sessions.py --before A1.csv A2.csv --after B1.csv B2.csv`. Trust only what it calls faster or slower.
   On the emulator, `tools/perf/ab-emulator.sh` does steps 2 to 4 (its result does not carry over to a device).
5. Compare with and without `--melonloader.legacyframecallbacks` to isolate the loader change.
