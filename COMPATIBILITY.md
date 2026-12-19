# Compatibility

Status legend: **Built**: compiles/links here. **Tested (host)**: exercised by host tests. **Unverified**: not run on
a device or against a real game. Nothing in this table has been run on Android hardware in this repository.

| Target | Status | Notes |
|---|---|---|
| Android ARM64 (`arm64-v8a`) native libs | Built | `libBootstrap.so`, `libmain.so`: AArch64, all PT_LOAD aligned to 16 KB (NDK r28c default). Checked by `tools/verify-android-elf.sh`. |
| Android 16 KB page-size devices | **Blocked** | The .NET 8 runtime (`libcoreclr.so` and all stock .NET 8 linux-bionic libs, through 8.0.34) is 4 KB-aligned. .NET 10.0.16 linux-bionic is 16 KB-aligned. Needs the runtime port in HANDOFF.md. |
| Android 4 KB page-size devices | Unverified | Same runtime as upstream LemonLoader 0.6.6; loader changes here are managed-only plus a lockfile fix. |
| Android API level | Unverified | Rust `ndk` crate built with `api-level-23`; Rust target default API for `aarch64-linux-android`. Thermal example needs API 29 (status) / 30 (headroom), degrades to Unknown below. |
| Unity 6000.3.x, IL2CPP metadata v39 | Built (generator) / Unverified | Cpp2IL `558ddd9` contains the v39 reader; Il2CppInterop `8aee6ca` contains the Unity 6 / 6.4 fixes. Not run against a 6000.3 game. |
| Unity 2019–2022 IL2CPP | Unverified | No intentional change. The Cpp2IL/Il2CppInterop bump could regress older games; test before release. |
| .NET runtime | .NET 8.0.6 (EOL 2026-11-10) | Mono-based linux-bionic build with Lemon patches (GC fix, `mono_melonloader_*` exports, ~90 exported `m_class_*` accessors). |
| Mods targeting `net8` | Built | `MelonLoader.Performance` targets net8, no extra dependencies. |
| Mono (non-IL2CPP) Unity games | Unverified | `SupportModules/Mono` builds; `Preload` (net20) does not build on Linux MSBuild. |

## Toolchain compatibility

| Tool | Verified version | Notes |
|---|---|---|
| Rust | 1.97.0 (`rust-toolchain.toml`) | Needs `dlopen2_derive >= 0.4.1` (lockfile has 0.4.3). |
| Android NDK | r28c (28.2.13676358) | r28+ emits 16 KB-aligned arm64 libraries by default. r26d also installed for the runtime relink experiment. |
| cargo-ndk | see DEPENDENCIES.md | |
| .NET SDK | 8.0.301 (MonoMod `global.json`), 10.0.405 (everything else) | Requires `DOTNET_ROOT` set when SDKs are user-installed, or MonoMod's IL patcher exits 131. |

## Behavior changes a mod could notice

- Melons that do not override `OnUpdate`/`OnLateUpdate`/`OnFixedUpdate`/`OnGUI` no longer appear in those events'
  `GetSubscribers()`. Calls are unaffected (the base methods are empty). Restore the old subscription set with
  `--melonloader.legacyframecallbacks`.
- Launch options that take a value now actually parse (`--melonloader.maxlogs 5`, `--melonloader.agfregex=...`, ...).
  Previously they were silently ignored and appeared in `ExternalArguments`.
