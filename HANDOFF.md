# Handoff

Branch: `claude/dazzling-goodall-vs68os` (pushed through 8aad043, PR #1 is a draft, not merged; later commits are local
until the owner approves a push). See PROGRESS.md for the commit list.

## State

- Fresh clone + `tools/build.sh Release` builds: submodules, MonoMod, MelonLoader (net35/net8), NativeHost, Il2Cpp
  support module, Il2CppAssemblyGenerator, Performance library, example mod, and the arm64 native libs including a rebuilt
  `libdobby.so`; all pass the 16 KB and NEEDED checks. Tests: all suites pass (`tools/test.sh`, one
  uninterrupted run on 2026-12-22; 126 .NET tests).
- Dependencies were moved to Unity 6000.3-capable versions (Cpp2IL with metadata v39, Il2CppInterop with Unity 6 and
  6.4 fixes). Run against NeonDrop in an emulator only (see "Sixth run").
- Loader per-frame overhead reduced (callback filtering, cached SiblingFix); launch-option value parsing fixed.

## Current priority: mods that work on a device

- Run `SMOKE_TEST.md` on the tablet first; it replaces the hour-long TABLET_TESTING.md until it passes. Fix what fails there, repeat.
  Package: `tools/device/make-smoke-package.sh PATCHED.apk PACKAGE_DIR NAME` (fixtures built with `GAME_REFS`, see below).
- Mod-loading defects fixed on the host: AUDIT_REPORT.md 29-33. Test: `Runtime/tests/mod-loading/run.sh` runs the loader's real scan,
  patching and hook code on the device runtime. `FixtureComponents.dll` tries in NeonDrop what Mod Helper is built from.
- A function can be hooked once: a `NativeHook` on a method that Harmony has patched is refused with an error.

## Optimization round (after 834a9cb)

- Il2CppInterop patch: hooks and injected classes with structs follow the ARM64 calling convention; the IL2CPP garbage
  collector sees references held by injected classes. Host-tested; test on Android with emulator stage `structs`.
- Startup: with assemblies already generated and checked, a launch skips loading the generator and asking its web service
  (`GenerationStamp`, opt-out `--melonloader.agfalwayscheck`). `Latest.log` has a `[Startup] managed timeline` line.
- HTTPS: the generator's downloads accepted **any** certificate. Now they are checked against Android's roots (`AndroidTrust`).
- Before/after on a tablet: TABLET_TESTING.md. What has been measured where: BENCHMARKS.md.
- **None of this round's loader changes has run on Android.** The emulator stopped booting (DEVICE_TESTING.md). First thing to do
  on a tablet: the package below. The emulator is closed by the owner's decision; do not spend more time on it.
- **Tablet package:** `tools/device/make-tablet-package.sh BASELINE.apk OPTIMIZED.apk PACKAGE_DIR NAME` builds a private zip with both
  APKs (one signing key), test mods, `run-tablet-tests.sh`, `export-logs.sh` and TABLET_TESTING.md. Build the fixtures with
  `GAME_REFS=<Il2CppAssemblies> Compat/fixtures/build.sh` first. Baseline b260b8c (playable according to the user), optimized c1dbfdd.
- Review against b260b8c found and fixed mixed loader files after an APK switch, interrupted regeneration, a silent web service
  and unreachable launch options (AUDIT_REPORT.md 23-26). Open: preferences lost without a quit (27).
- Lesson: one emulated core cannot boot Android while the host is busy. Android's watchdog then restarts the system, shared storage
  fails to mount, and everything appears to hang. Leave the host idle, and wipe the guest if it happened.

## Optimization and reliability pass (after 92b1ad3)

- AUDIT_REPORT.md 28 and 34-41, numbers in BENCHMARKS.md. Host only; nothing of it has run on Android.
- The first launch after this update generates the assemblies again, even in an existing installation (37).
- Fallback if the new smoke test fails: `NeonDrop-smoke-test-92b1ad3.zip`.
- Checking a cross-reference scan: the library's unwind tables (`llvm-readelf --unwind`) give the true length of every method.

## BTD6 mod compatibility

Read BTD6_ANDROID.md first: evidence levels, matrix, root causes, test plan. Tablet status: the user reports working
NeonDrop gameplay; the "awaiting tablet confirmation" notes below are older, and no logs came with the report.
- Rebuild the port: `Compat/BTD-Mod-Helper/build.sh --game-assemblies DIR [MOD_DIR...]`; its tests: `tests/run.sh`.
  To change it, edit a clone at the pinned commit and write `git diff` to `android.patch`.
- Compile references used so far: a clone of `doombubbles/btd6-ci-dependencies` (desktop, no licence file). Keep it outside
  the repository. The real answer needs the assemblies generated on a device from an authorized copy.
- Next, once such a copy exists: LemonDiagnostics alone, scan with the generated assemblies, port, CardMonkey, others.
- With such a copy, start on a computer: `tools/pregenerate/run.sh OUT APK...`, then scan the mods against OUT.
- Next without it: a touch replacement for right-click; asking Mod Helper's maintainers whether they want the portable changes.

## First tablet run: framework resolution (fixed on the host, awaiting device confirmation)

The first patched APK failed at startup with hostfxr "not possible to find a compatible framework version": the
framework folder lacked `Microsoft.NETCore.App.deps.json` (see ANDROID_VALIDATION.md). Fixed in `build-runtime.sh`,
guarded by `tools/check-framework-layout.py`; startup now writes host diagnostics and `hostfxr-trace.log`.
Later startup stages are untested; send `Latest-Bootstrap.log` + `hostfxr-trace.log` after the next run.

## Sixth run: persistent black screen (reproduced and fixed in an Android 9 emulator, awaiting tablet confirmation)

First end-to-end runs on Android (emulator in the container; see ANDROID_VALIDATION.md "Sixth run" for evidence and
limits). Startup now completes: PreStart, Start, support module, mod, first Update, menu, touch, gameplay.
- **Black screen cause:** the generator could not load `Cpp2IL.Core.dll` (its folder was not a resolver search
  directory, and Mono does not probe it). NativeHost then called `Environment.Exit(1)` on Unity's thread, where
  GameActivity's static destructor aborts under CheckJNI and the process hangs. The folder is now searched, and a failed
  stage turns MelonLoader off for the launch instead of exiting; the game continues without mods.
- **Second freeze, found on the host:** Mono's GC could deadlock because LemonLoader's signal-sharing patch lost a suspend
  signal (`Runtime/patches/0004`, test `Runtime/tests/gc-suspend`). It is much more likely with several CPU
  cores, which a tablet has and the emulator does not. The older .NET 8 bundle comes from the same patch and probably has
  the same defect (not tested).
- `Transform.SetAsLastSibling` and `Scene.buildIndex` are stripped from NeonDrop; the support module now tolerates that.
- Startup indicator, watchdog and `startup-status.log` (`startup_monitor.rs`, `startup_status.rs`).
- Generation is faster and peaks lower (`External/patches/Cpp2IL/0001`), with unchanged output.
- Open: remaining Mono signal-patch review findings (`Runtime/patches/REVIEW-0001.md`), real-device timing and memory, Android 10+ behaviour, tagged pointers.

## Fifth run: the "touch crash" (root cause found on the host, awaiting device confirmation)

The run 4 fixes are confirmed (no HarmonyException; thunk redirect and first invoke logged). The app then died before
the first scene. Root cause (ANDROID_VALIDATION.md "Fifth run"): our test APK swapped NeonDrop's engine-code-stripped
`libunity.so` for the full UnityDependencies build. That build initialized AdaptivePerformance, whose managed side the
game had stripped, and passed a NULL method to `il2cpp_method_get_param_count`. Mono's SIGSEGV handler then called
`exit(-1)` (its Android default without signal chaining). The JNI DeleteGlobalRef abort and the touch were side
effects of that `exit`. Fixed:
- The APK keeps the game's own `libunity.so`, and `verify-apk.sh` checks every game library against the original.
- Bootstrap enables Mono signal chaining, so the first native fault reaches `native-crash.log` and the tombstone
  (opt-out `--melonloader.nomonosignalchaining`).
- The invoke detour runs PreStart/Start once and passes through instead of aborting on an unreadable name.

Emulator: `tools/device/emulator-setup.sh` (install, start, prepare) and `emulator-scenario.sh` (full end-to-end check), or
`tools/device/emulator-loop.sh` (install, launch, idle, tap, logs; original vs patched; refuses physical
devices). For an emulator inside the cloud container see DEVICE_TESTING.md "Emulator without KVM".

## Fourth tablet run: Harmony on .NET 10 Mono, export-thunk hooks (fixed on the host, awaiting device confirmation)

Managed Initialize now completes on the tablet. The run logged a Harmony `LocalBuilder` exception from
`Il2CppInteropFixes.Install` and ended soon after Initialize. Found and fixed (ANDROID_VALIDATION.md "Fourth tablet
run"):
- Inline hooks on Unity 6's one-instruction export thunks (`il2cpp_resolve_icall`, `il2cpp_runtime_invoke`)
  overwrote `il2cpp_alloc`/`il2cpp_free` and `il2cpp_runtime_class_init`/`object_init`. Hooks now follow the thunk.
- A lock race in the `il2cpp_runtime_invoke` detour could abort.
- Four Harmony/MonoMod failures on .NET 10 Mono, each reproduced on a host build of the device runtime:
  abstract `LocalBuilder`, renamed `DynamicMethod` fields, lost `modreq`, and an eager static constructor that needs
  `Il2Cppmscorlib`.

Submodule fixes live in `External/patches/` (applied by `tools/build.sh`). Host Mono: `tools/build-host-mono.sh`, test
`Runtime/tests/mono-harmony/run.sh`. Ask for `native-crash.log`, `previous-exit-info.txt` and `previous-logcat.txt` with
every failed run.

## Third tablet run: Unity 6 later stages (fixed on the host, awaiting device confirmation)

Run 2's fix is confirmed on the tablet: Mono initializes and NativeHost loads. The run then stopped at
`Failed to get function pointer: il2cpp_thread_get_all_attached_threads`. That was a regression in run 2's commit: an
eager lookup of an export Unity 6 removed, and the checker that used it never runs. The panic that followed left a black
screen. Fixed, and the later stages were audited against NeonDrop's own binaries (ANDROID_VALIDATION.md "Third tablet
run"). These problems are now fixed:
- The Unity base libraries zip is 404 for 6000.4.2, and that was fatal in PreStart.
- Two class-injection hook finders picked wrong addresses on AArch64 (a thunk and an epilogue).
- The stripped-libunity hook detoured the ELF header.
- The JNI `FindClass` call on Unity's native thread.
- `internal_failure!` aborts deterministically instead of unwinding.
- `tools/check-il2cpp-exports.py` checks a game's exports (also run by `verify-apk.sh`).

Open: the GenericMethod finder lands on the one-argument overload (harmless pass-through). Generation time and memory
on the tablet are unknown.

## Second tablet run: crash in coreclr_initialize (fixed and confirmed on the tablet)

Framework resolution now works on the tablet (hostfxr trace: 8.0.0 rolls forward to 10.0.16), then the app closes with a
black screen right after hostpolicy's `CoreCLR path = ...` line. Cause (ANDROID_VALIDATION.md): hostpolicy prints the
`HOST_RUNTIME_CONTRACT` pointer into an 18-byte buffer, so a tagged Android heap pointer loses its last hex digit (the
trace shows `0xb400007353583f1`, 15 digits), and .NET 10 Mono dereferences it. Fixed by Runtime/patches 0002 and 0003.
The bootstrap now writes `[Checkpoint]` lines and crash files (DEVICE_TESTING.md step 6). Next: install the new APK,
launch twice if it fails, send the files listed there.

## Packaging and validation (host-verified, device PENDING)

See ANDROID_VALIDATION.md. `tools/package.sh` builds a reproducible developer package, `tools/verify-package.sh`
validates it (passes on the real tarball; tamper test fails as expected). `tools/device/*` are the on-device scripts,
tested against a fake adb only. NeonDrop (MIT) is the chosen fixture. Capstone: the default ARM64 path does not use it; an optional Android 4.0.2 build
is packaged when present (`tools/build-capstone.sh`). Practical steps: DEVICE_TESTING.md (tablet-only section first). Patched APK: `tools/apk/build-test-apk.sh` (static checks only). Open: signal-handler findings are modelled, not fixed.

## .NET 10 runtime (done on the host, unverified on a device)

- The Lemon runtime patch is public: LemonLoader/runtime, branch `il2cpp-patch`, two commits on top of v8.0.6
  (`7a02b86`, `18eef9f`). It is **one** change: Mono's suspend/restart signal handlers are multiplexed with the
  previous handlers, so IL2CPP's Boehm GC (same signals) still works, plus the two `mono_melonloader_*` exports.
  This is the "GC fix". The ~90 extra `m_class_*`/`mono_md5_*` exports in Lemon's 8.0.6 binary aren't in the
  patch: the shipped 8.0.6 binary is a **Debug** build (its strings contain `linux.arm64.Debug`), which exports them.
  Nothing in this repo, unity-rs or the managed code imports them. The .NET 10 build is Release, which should also
  be faster than the Debug runtime shipped today (not measured).
- `Runtime/patches/0001-*.patch` applies unchanged to dotnet/runtime **v10.0.16**. `tools/build-runtime.sh` builds
  `mono.runtime` for linux-bionic-arm64 (about 2 minutes on 4 vCPUs) and assembles `Output/Android/dotnet/`
  (30 MB) from the stock 10.0.16 pack with the patched `libcoreclr.so`. Checks it runs: every `.so` is 16 KB-aligned,
  every NEEDED entry resolves, and the exports equal stock plus the two Lemon functions. .NET 10 ships globalization
  as its own `libSystem.Globalization.Native.so`, which is why the .NET 8 relink gap doesn't apply.
- Bootstrap: picks the newest `host/fxr/<v>` and `shared/Microsoft.NETCore.App/<v>` (`utils/dotnet_version.rs`;
  `MELONLOADER_DOTNET_VERSION` pins one), so it loads either an 8.0.6 or a 10.0.16 layout. MelonLoader's net8
  runtimeconfig now has `rollForward: LatestMajor`, so net8 assemblies run on 10.0.16. Nothing was retargeted to net10.
- Not done: the installer (LemonLoader/MelonLoaderInstaller, a separate repo) must ship `Output/Android/dotnet` plus
  `BaseLibs/openssl` (16 KB-aligned already) instead of the 8.0.6 bundle. The independent review of the patch
  (AGENT_USAGE.md) lists signal-handler issues inherited from the original; they were not changed, so behaviour
  matches the 8.0.6 runtime that is known to work.
- Unverified: actual startup on Android, the IL2CPP/Mono GC interplay on .NET 10, and 16 KB devices.

## Next steps, in order

0. Run `tools/device/device-probe.sh`, patch NeonDrop with the installer, run `tools/device/device-run.sh`
   (ANDROID_VALIDATION.md section 3). Check Capstone first.
1. Device smoke test on a 4 KB device with an authorized Unity IL2CPP APK: startup, Il2Cpp assembly generation,
   one mod with `OnUpdate`, one with none, `PerformanceMonitorMod` with telemetry on. Compare with
   `--melonloader.legacyframecallbacks`.
2. Same against a Unity 6000.3 build (metadata v39) to validate the Cpp2IL/Il2CppInterop bump. If it regresses older
   Unity versions, the previous pins are listed in DEPENDENCIES.md.
3. Run the .NET 10 layout on a 16 KB device or emulator image (Android 15+ "16 KB page size" images): push
   `Output/Android/dotnet` and the jniLibs set, confirm `mono_melonloader_set_thread_checker` logs and a GC during
   gameplay does not hang.
4. OnGUI component split (AUDIT_REPORT #11); runtime_invoke detour allocation (#12).
5. Restore CI (workflows were deleted upstream in this fork): run `tools/build.sh` + `tools/test.sh`.

## Gotchas

- Do not commit inside `External/MonoMod` or `External/HarmonyX`: put changes in `External/patches/<submodule>/` (the
  forks' commits cannot be pushed from here). `tools/apply-submodule-patches.sh --check` shows the state.
- Desktop .NET tests run on CoreCLR 8. Reflection-emit and JIT behaviour of the device (.NET 10 Mono) differs; use
  `tools/build-host-mono.sh` and `Runtime/tests/mono-harmony/run.sh`.

- Commits here were authored as the environment's git identity. Commit `7355110` was amended once to fix authorship.
- `rust-toolchain.toml` pins 1.97.0; rustup downloads it on first use.
- `GC.GetGCMemoryInfo` is all zeros before the first GC; `GcMonitor` reports pressure `Unknown` until then.
