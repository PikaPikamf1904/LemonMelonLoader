# Architecture

See AUDIT_REPORT.md for the loader's original architecture (bootstrap → hostfxr → NativeHost → MelonLoader →
support module). This file describes what this fork adds and where it sits.

## Two kinds of improvement

| Kind | Where | Needs app changes? |
|---|---|---|
| **Loader overhead**: makes LemonLoader itself cheaper for every game and mod | `MelonLoader/Melons/MelonCallbackFilter.cs`, `MelonBase.RegisterCallbacks`, `Dependencies/SupportModules/Component.cs` (`SiblingFix`), `MelonLogger.CreateLogWriter`, `MelonLaunchOptions` | No |
| **Performance utilities**: library a mod opts into | `Performance/MelonLoader.Performance` | Yes: a mod must use it |

## `Performance/` layout

```
Performance/
  MelonLoader.Performance/          net8 library, zero dependencies, no MelonLoader reference
    Diagnostics/   FrameTimeTracker (+Percentile), CpuUsageSampler
    Profiling/     ProfileMarker (struct scopes, Interlocked totals), ProfileMarkers registry
    Memory/        GcMonitor (+GcSnapshot/GcDelta, MemoryPressureThresholds), ObjectPool<T>
    Scheduling/    FixedStepClock, TimeSlicedQueue<T> + FrameBudget, AdaptiveWorkloadGovernor
    Simulation/    UniformGrid2D (+IGridVisitor), RingQueue<T>
    Interop/       ThermalStatus, IThermalSource (+Null/Manual sources); JNI lives in the example mod
    Configuration/ PerformanceSettings (+Validate)
  MelonLoader.Performance.Tests/    xUnit: library, loader regressions, Il2CppInterop patch targets
  Benchmarks/LemonBench/            stress workload (baseline/optimized/optimized-mt) + loader micro-benchmarks
  Benchmarks/results/               recorded host results
  Examples/PerformanceMonitorMod/   MelonMod wiring the library to MelonPreferences and Android thermal APIs
```

The requested `Interop/` and `Benchmarks/` folders map as above. There is no separate "Simulation engine": the
library supplies building blocks, and LemonBench shows them assembled.

## Design rules

1. **No allocation on hot paths after warm-up.** Grid build/query, ring queue, frame tracker and profile scopes are
   tested for zero bytes allocated in steady state (`GC.GetAllocatedBytesForCurrentThread`).
2. **Struct visitors / processors** (`IGridVisitor`, `IWorkProcessor<T>`) with generic constraints, so calls are
   specialized and nothing boxes.
3. **Determinism where it matters.** Grid results are exact (clamped edge cells, inclusive radius); tie-breaking by
   index makes nearest-neighbor answers independent of visit order. `FixedStepClock` and `AdaptiveWorkloadGovernor`
   depend only on their inputs.
4. **Everything opt-in.** `PerformanceSettings` defaults to all modules off. The library touches no loader state.
5. **Thread safety stated per type.** Grid queries are safe concurrently after `Build`; pools/queues are single-thread;
   `ProfileMarker` totals are thread-safe.
6. **Low-rate sampling for anything that allocates or syscalls** (`GcMonitor.Sample`, `CpuUsageSampler`,
   `FrameTimeTracker.GetStatistics`).

## Loader change details

- `MelonCallbackFilter.IsOverridden(type, name)`: walks the type chain below `MelonBase` with `DeclaredOnly` lookups
  and counts only true overrides (`GetBaseDefinition().DeclaringType == typeof(MelonBase)`), so `new` methods do not
  count. Cached per type+method; any reflection error means "subscribe" (old behavior).
  `--melonloader.legacyframecallbacks` bypasses it.
- `SiblingFix`: caches the component's Transform (and its IL2CPP pointer for the ICall path) and calls
  `SetAsLastSibling` once.
- `GenerationStamp`: `UpToDate.txt` next to the generator records the hashes of the game library, generator and loader and the
  list of generated files. While they match and the stamp is young (7 days, or 1 day if the web service did not answer), PreStart
  returns without loading the generator.
- `AndroidTrust`: accepts what the platform accepts; otherwise rebuilds the chain on Android's root folder only. A wrong
  host name or a missing certificate is never accepted. Without readable roots nothing is accepted. Revocation is not checked.
- `StartupTimeline`: marks parts of startup and writes one line at the first frame.
- `MelonLogger`: 4096-char writer buffer, AutoFlush kept, so durability per line is unchanged.

## Lesson recorded from the benchmark

A lambda that captures a method parameter makes the C# compiler allocate the closure at method entry on every call,
even when the branch containing the lambda never runs. `OptimizedWorld.Step` allocated 40 B/frame until the
`Parallel.For` lambda moved to its own method.
