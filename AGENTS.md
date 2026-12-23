# Agent guide (read first)

LemonLoader: MelonLoader fork that runs mods inside Unity IL2CPP games on Android ARM64. This file is the short
version; HANDOFF.md has current state and next steps.

## Facts that save time

- Native side is Rust (`Rust/Bootstrap`, `Rust/MelonProxy`), built with `cargo ndk -t arm64-v8a`. Managed side is
  C# (`MelonLoader/` net35+net8, `Dependencies/`). The .NET runtime is a prebuilt, patched **Mono-based** .NET 8.0.6
  (`BaseLibs/dotnet_fixed_gc/libcoreclr.so`), not CoreCLR.
- Build everything: `tools/build.sh Release` (needs `ANDROID_NDK_HOME`, `DOTNET_ROOT`). Test: `tools/test.sh`.
  Details in BUILD.md.
- Always set `DOTNET_ROOT`; MonoMod's IL patcher apphost exits 131 without it.
- MonoMod needs SDK **8.0.301** exactly (its `global.json`); the rest builds with SDK 10.
- `External/*` are submodules pinned to commits that build together (DEPENDENCIES.md). AsmResolver must be the
  **same version** across MelonLoader, Il2CppInterop and Cpp2IL (currently 6.0.0-beta.5), or NuGet fails with NU1605.
- Cpp2IL is compiled into the on-device generator, so its commit decides supported IL2CPP metadata versions.
- `MelonLoader/Fixes/Il2CppInteropFixes.cs` patches Il2CppInterop internals **by name**. After bumping Il2CppInterop,
  run the tests: `Il2CppInteropPatchTargetTests` fail if a target moved.
- No Android device or Unity editor is available in the cloud container. A software-emulated Android 9 arm64 guest can
  run there (DEVICE_TESTING.md, "Emulator without KVM"). Never report emulator results as device results.
- Never end the process from managed code during startup (`Environment.Exit`): GameActivity hangs on a black screen.
- 16 KB page size: check any `.so` with `tools/verify-android-elf.sh`. The .NET 8 runtime fails it (known blocker).

## Conventions

- Keep loader changes behavior-preserving; offer a launch option to opt out (see `--melonloader.legacyframecallbacks`).
- `Performance/MelonLoader.Performance` must stay dependency-free and allocation-free on hot paths; add a
  zero-allocation test for any new hot-path API.
- Benchmarks must keep baseline and optimized simulations bit-identical (`LemonBench` exits 2 on checksum mismatch).
- `Compat/BTD-Mod-Helper` is GPL-3.0. Never copy code from it (or from GPL mods) into the Apache-2.0 loader, and never commit
  game files or assemblies generated from a game.
- Never work around licence checks, game protections or Mod Helper's banned-mod and modded-client checks.
- Preserve upstream license headers and README credits (Apache-2.0, see LICENSE.md and NOTICE.txt).
- Commit on the `claude/*` branch; never push or merge without explicit approval from the owner.

## Where things are

| Need | Look at |
|---|---|
| Startup flow | `Rust/Bootstrap/src/core_android.rs`, `hooks/init_hook/il2cpp.rs`, `base_assembly/dotnet.rs` |
| Per-frame dispatch | `Dependencies/SupportModules/Component.cs`, `MelonLoader/Melons/Events/MelonEvent.cs` |
| Launch options | `MelonLoader/MelonLaunchOptions.cs`; on Android from `LaunchOptions.txt` next to `Mods` |
| Performance library | `Performance/MelonLoader.Performance/` (ARCHITECTURE.md) |
| BTD6 mods: what is proven, matrix, test plan | BTD6_ANDROID.md, `Compat/` |
| Install into BTD6 (one step, Windows) and collect crash logs | `tools/install/` (README.txt; build with `build.sh`, test with `test.sh`) |
| Loader check with NeonDrop (optional; never ask the owner for it) | SMOKE_TEST.md |
| Will a mod work on Android? | `tools/mod-compat/run.sh --refs <Il2CppAssemblies> MOD.dll...` |
| Findings and ranking | AUDIT_REPORT.md |
| Other frameworks: what was adopted or rejected | FRAMEWORK_COMPARISON.md |
| Mod Helper findings, ranked | `Compat/BTD-Mod-Helper/AUDIT.md` (GPL-3.0 folder) |
| Numbers | BENCHMARKS.md, `Performance/Benchmarks/results/host-results.md` |
