# Handoff

Branch: `claude/dazzling-goodall-vs68os` (local commits; not pushed, not merged). See PROGRESS.md for the commit list.

## State

- Fresh clone + `tools/build.sh Release` builds: submodules, MonoMod, MelonLoader (net35/net8), NativeHost, Il2Cpp
  support module, Il2CppAssemblyGenerator, Performance library, example mod, and both arm64 native libs, which pass the
  16 KB check. Tests: 44/44 pass (`tools/test.sh`).
- Dependencies were moved to Unity 6000.3-capable versions (Cpp2IL with metadata v39, Il2CppInterop with Unity 6 and
  6.4 fixes). **Built only, not run against a game.**
- Loader per-frame overhead reduced (callback filtering, cached SiblingFix); launch-option value parsing fixed.

## Top blocker: the .NET runtime (16 KB pages and .NET 8 EOL)

Measured: Lemon's `libcoreclr.so` and every stock .NET 8 linux-bionic-arm64 runtime library (8.0.6 and final 8.0.34)
have 4 KB PT_LOAD alignment. The stock **10.0.16** linux-bionic-arm64 pack is 16 KB-aligned throughout.

What a .NET 10 port needs (from diffing Lemon's build against stock 8.0.6):
1. Mono source patches re-applied to .NET 10's Mono:
   - exports `mono_melonloader_thread_suspend_reload`, `mono_melonloader_set_thread_checker` (used by
     `Rust/Bootstrap/src/base_assembly/dotnet.rs` and `hooks/invoke_hook/il2cpp.rs`);
   - ~90 `m_class_*` accessors exported (MONO_API) that stock does not export;
   - the GC fix (credited to SirCoolness in README). The patch source is **not** in this repository; only patched
     binaries (`libmonosgen-2.0.a` and components differ from stock). Find the original runtime fork/patch first.
2. Build linux-bionic-arm64 Mono runtime from dotnet/runtime `release/10.0` with the patches. A 16 KB link is the
   default for .NET 10.
3. Replace hard-coded `8.0.6` in `base_assembly/dotnet.rs` (hostfxr path) and `utils/runtime.rs` (libcoreclr path),
   retarget `MelonLoader.NativeHost`/net8 projects to net10, update the runtimeconfig and the installer.
4. Verify on a 16 KB device or emulator image (Android 15+ "16 KB page size" system images).

Relink experiment (scratch, not committed): linking Lemon's `libmonosgen-2.0.a` + real component archives with NDK
r26d and `-z max-page-size=16384` reproduces the original's exact 1,422 dynamic exports, but omits the statically
linked System.Globalization.Native objects (36 `GlobalizationNative_*` plus ICU pointer shims), which no published
pack ships as an archive. Since `libhostfxr`/`libhostpolicy`/`libSystem.*` are also 4 KB-aligned in every .NET 8 pack,
a relinked `libcoreclr.so` alone would not make .NET 8 load on 16 KB devices. Not pursued further.

## Next steps, in order

1. Device smoke test on a 4 KB device with an authorized Unity IL2CPP APK: startup, Il2Cpp assembly generation,
   one mod with `OnUpdate`, one with none, `PerformanceMonitorMod` with telemetry on. Compare with
   `--melonloader.legacyframecallbacks`.
2. Same against a Unity 6000.3 build (metadata v39) to validate the Cpp2IL/Il2CppInterop bump. If it regresses older
   Unity versions, the previous pins are listed in DEPENDENCIES.md.
3. .NET 10 runtime port (above).
4. OnGUI component split (AUDIT_REPORT #11); runtime_invoke detour allocation (#12).
5. Restore CI (workflows were deleted upstream in this fork): run `tools/build.sh` + `tools/test.sh`.

## Gotchas

- Commits here were authored as the environment's git identity. Commit `7355110` was amended once to fix authorship.
- `rust-toolchain.toml` pins 1.97.0; rustup downloads it on first use.
- `GC.GetGCMemoryInfo` is all zeros before the first GC; `GcMonitor` reports pressure `Unknown` until then.
