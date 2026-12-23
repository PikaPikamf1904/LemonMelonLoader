# Progress

Branch `claude/dazzling-goodall-vs68os`, based on `1ddfecd`. **None of this is pushed or merged.**
Phases and status below. "Done" means implemented here and checked with the command named. Nothing has run
on an Android device.

| Phase | Status | Evidence |
|---|---|---|
| 1. Audit + upstream/Unity 6/NDK/16 KB research | Done | AUDIT_REPORT.md (18 ranked findings), COMPATIBILITY.md |
| 2. Reproducible baseline build | Done | Pinned submodules, Rust toolchain, Cargo.lock; `tools/build.sh` from a fresh clone (BUILD.md) |
| 3. Performance architecture | Done | `Performance/MelonLoader.Performance` (ARCHITECTURE.md) |
| 4a. ARM64 build + 16 KB check | Done for loader, Dobby and the .NET 10 runtime layout | `tools/verify-android-elf.sh`, `tools/check-so-deps.sh` |
| 4b. Unity 6 interop | Done (dependency level) | Il2CppInterop `8aee6ca`, Cpp2IL `558ddd9` (metadata v39) |
| 4c. Diagnostics | Done | FrameTimeTracker, CpuUsageSampler, GcMonitor, ProfileMarker |
| 4d. Allocation / runtime overhead in loader | Done | Callback filter, cached Transform, 4 KB log buffer |
| 4e. Simulation/scheduling utilities | Done | UniformGrid2D, RingQueue, FixedStepClock, TimeSlicedQueue, AdaptiveWorkloadGovernor |
| 4f. Regression tests | Done | 44 xUnit tests incl. Il2CppInterop patch-target checks |
| 5. Stress workload + benchmarks | Done (host only) | LemonBench; BENCHMARKS.md |
| 6. Prior recovery research | Not repeated, as instructed | n/a |
| 7. Validation | Host done; **device validation not possible here** | HANDOFF.md lists the device checklist |
| 8. Packaging | Scripts done; no APK/installer produced | `tools/build.sh`, `tools/test.sh` |

## Commits (local)

1. `7355110` Restore reproducible builds and trim per-frame loader overhead
2. `da3d422` Add MelonLoader.Performance library, tests, benchmark and example mod
3. `b3c8198` Move to Unity 6-capable Il2CppInterop and metadata v39 Cpp2IL
4. `13e17e4` Add project docs and build MonoMod with its pinned SDK
5. `fc1be34` Record final host benchmark run and add BENCHMARKS.md

Phase 2:

6. `9866772` Add native dependency checker and record Freebuff worker setup
7. `afea5d5` Build libdobby.so from source with 16 KB alignment
8. `f25b64c` Port LemonLoader's Mono patch to .NET 10 and build a 16 KB-aligned runtime
9. Docs update (this commit)

Phase 3 (packaging and validation; uncommitted until the commit below):

10. Packaging, verifier, device scripts, fixture fetcher, signal-model harness, ANDROID_VALIDATION.md.

11. Patched NeonDrop test APK build and verification scripts (`tools/apk/`); APK delivered privately; not run on a device.

12. Framework resolution fix (deps.json), layout checker, host diagnostics and hostfxr trace, regression tests; new APK. Host-verified only.

13. Second tablet failure (black screen after hostfxr): truncated `HOST_RUNTIME_CONTRACT` pointer crashes .NET 10 Mono in
    `coreclr_initialize`. Runtime patches 0002 (hostpolicy buffer, same fix as upstream main) and 0003 (Mono validates
    the pointer); always-written startup checkpoints; crash capture (native-crash.log, previous-exit-info, tombstone,
    logcat); signal-safe thread checker; new APK. Host-verified only.

14. Third tablet run (run 2's fix confirmed; then `il2cpp_thread_get_all_attached_threads` missing on Unity 6): optional
    export lookup; `internal_failure!` aborts on Android; later-stage audit on NeonDrop's binaries. Fixes:
    - UnityDependencies is optional (no 6000.4 zip upstream).
    - AArch64 resolvers for two Il2CppInterop hook finders, plus a thunk/epilogue rejection check.
    - The stripped-libunity hook is skipped.
    - JNI `UnityPlayer` class cached in JNI_OnLoad.
    - Export inventory checker.
    - NativeHost lines, stage durations and threads in Latest-Bootstrap.log.

    New APK. Host-verified only.

15. Fourth tablet run (managed Initialize completes; Harmony `LocalBuilder` exception, then the app ends):
    - Native hooks follow Unity 6 `b` export thunks instead of overwriting the next exports (`il2cpp_resolve_icall`,
      `il2cpp_runtime_invoke`); too-short bodies are refused.
    - `il2cpp_runtime_invoke` detour lock race (abort) fixed.
    - MonoMod/HarmonyX patches for .NET 9+ Mono (`External/patches/`): RuntimeLocalBuilder, `_dynamicILInfo`/`_mhandle`,
      custom modifiers on imported methods.
    - ClassInjector patches deferred to Start; each Il2CppInterop patch installed independently.
    - Host Mono 10.0.16 build and Harmony harness test (`Runtime/tests/mono-harmony`).
    - New checkpoints: invoke hook attached, first `il2cpp_runtime_invoke` call.

    New APK. Host-verified only.

16. Fifth run (run 4 fixes confirmed; then SIGABRT from CheckJNI after a touch, before the first scene). Root cause:
    the test APK replaced the game's engine-stripped `libunity.so` with the full UnityDependencies build. That build
    called `il2cpp_method_get_param_count(NULL)` for stripped AdaptivePerformance code, Mono's handler then called
    `exit(-1)`, and a GameTextInput destructor hit CheckJNI.
    - `build-test-apk.sh` keeps the game's `libunity.so`; `check-game-libs.py` (in `verify-apk.sh`) guards every game lib.
    - Bootstrap enables `mono_set_signal_chaining` before Mono starts (opt-out `--melonloader.nomonosignalchaining`);
      host test `Runtime/tests/signal-chaining` on Mono 10.0.16.
    - Invoke detour: one-shot start, pass-through on unreadable names, no panic on a missing runtime export.
    - `tools/device/emulator-loop.sh` + fake-adb test; not run (no adb or emulator reachable from the container).

    New APK. Host-verified only.

17. Sixth run (persistent black screen), first runs on Android itself (Android 9 arm64 emulator in the container):
    - Generator folder added to the resolver: `Cpp2IL.Core` was never loadable on a device.
    - NativeHost and `Assertion` no longer call `Environment.Exit`; a failed stage disables MelonLoader for the launch.
    - Startup indicator, stall watchdog, `startup-status.log`; screen kept on while the indicator shows.
    - Support module tolerates stripped `SetAsLastSibling` / `Scene.buildIndex`; its exceptions are logged as errors.
    - Legacy storage permission on Android 9/10 (was a panic); atomic first-launch file copy.
    - RemoteAPI lookup limited (10 s connect, 15 s total) instead of up to 100 s per host.
    - Cpp2IL patch: generic method bodies read lazily, model released before interop generation
      (own thread, `Dismantle`, `IdleStacks`).
    - Runtime patch 0004: suspend signals shared with IL2CPP are counted; one could be lost before (GC deadlock).
      Test `Runtime/tests/gc-suspend`.
    - New test `Runtime/tests/assembly-generation` (host Mono, NeonDrop).
    - `emulator-loop.sh` requires the first Update; an app hanging on a black screen no longer passes.

18. BTD6 mod compatibility (BTD6_ANDROID.md). Nothing has run in BTD6: no legitimate Android build is available here.
    - Game name, developer and version are known on Unity versions newer than the class database (they were UNKNOWN, which
      switched off `MelonGame` checks); the libraries that many mods reference are shipped.
    - `LemonDiagnostics` mod, fixture mods shaped like Mod Helper and a dependent mod, emulator stage `compat`.
    - `tools/mod-compat`: static check of mods against the Android runtime and a game's generated assemblies.
    - `Compat/BTD-Mod-Helper`: GPL-3.0 patch for Mod Helper 3.6.15; it and 12 public mods compile against desktop references.
    - Performance monitor: session recording, CPU/memory, optional rendering settings; `tools/perf` compares recordings.

19. Optimization and compatibility round (local commits after 834a9cb).
    - Il2CppInterop: ARM64 struct calling convention, collector-visible references in injected classes, write barriers.
    - Startup: generation stamp, startup timeline; generator-only patches load only with the generator.
    - HTTPS certificates of downloads are verified (they were all accepted before).
    - Mod Helper port: 29 patch classes install only when a mod uses their hook; hotkeys cached; `AUDIT.md` with dead-code table.
    - FRAMEWORK_COMPARISON.md; emulator stages `structs`, `https`, `quit`, `soak`; `compare-apks.sh` and TABLET_TESTING.md.
    - Review of the round: `asset_state.rs`, generation hash cleared first, 12 s web limit, `LaunchOptions.txt`; tablet test package.

20. Mod-loading fixes and smoke test (local).
    - Native hooks work on Android; one broken mod, class or component no longer stops the others (AUDIT_REPORT.md 29-33).
    - `Runtime/tests/mod-loading`, `FixtureComponents`, `smoke-test.sh` with SMOKE_TEST.md.
21. Optimization and reliability pass, host only: generation no longer leaves its models in memory (28, 34), complete and correctly addressed
    cross-references (35, 36), asset reading, hashing and JNI fixes (38-40), regression tests for component registration (32).
22. Compatibility work without BTD6, host only: on-screen hotkeys in the Mod Helper port, preferences saved in the background (27),
    `tools/pregenerate` (42; tried with Unity 2021.3, 6000.3, 6000.4), leave-and-return step in the smoke test.
23. One-step installer for Windows (`tools/install`), tested with NeonDrop as one APK and split, a stand-in for the device, and
    under Wine; never on a real device. The loader writes one shareable file per crash (`CrashReports/`).

## Open blockers

- BTD6: needs an authorized build and test profile from the user. Everything about the game itself is an assumption.

- Tablet: NeonDrop gameplay is confirmed by the user, but there are no logs or measurements from it. The
  installer (separate repo) still ships the 4 KB-aligned .NET 8.0.6 bundle.
- Capstone: optional Android 4.0.2 build available (ARMv7 or CPP2IL_LEGACY_ARM64 only); never loaded on a device.
- Device-run scripts, `run-tablet-tests.sh` included, are only tested against a fake adb.
- Preload project does not build on Linux (ResGen); not needed for Android.
- Frame timing, heat and memory are unmeasured on hardware.
