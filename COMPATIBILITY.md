# Compatibility

Status legend: **Built**: compiles/links here. **Tested (host)**: exercised by host tests. **Unverified**: not run on
a device or against a real game. Nothing in this table has been run on Android hardware in this repository.

| Target | Status | Notes |
|---|---|---|
| Android ARM64 (`arm64-v8a`) native libs | Built | `libBootstrap.so`, `libmain.so`, `libdobby.so`: AArch64, all PT_LOAD aligned to 16 KB (NDK r28c default). Checked by `tools/verify-android-elf.sh`. |
| Android 16 KB page-size devices | Built / Unverified | With the .NET 10.0.16 layout from `tools/build-runtime.sh`, every shipped `.so` (loader, Dobby, runtime, openssl) is 16 KB-aligned. The bundled .NET 8.0.6 runtime remains 4 KB-aligned and can't load on these devices. Not run on a 16 KB device. |
| Android 4 KB page-size devices | Unverified | Same runtime as upstream LemonLoader 0.6.6; loader changes here are managed-only plus a lockfile fix. |
| Android API level | Unverified | Rust `ndk` crate built with `api-level-23`; Rust target default API for `aarch64-linux-android`. Thermal example needs API 29 (status) / 30 (headroom), degrades to Unknown below. |
| Unity 6000.3.x, IL2CPP metadata v39 | Built (generator) / Unverified | Cpp2IL `558ddd9` contains the v39 reader; Il2CppInterop `8aee6ca` contains the Unity 6 / 6.4 fixes. Not run against a 6000.3 game. |
| Unity 2019–2022 IL2CPP | Unverified | No intentional change. The Cpp2IL/Il2CppInterop bump could regress older games; test before release. |
| .NET runtime | .NET 10.0.16 (built) or 8.0.6 (bundled, EOL 2026-11-10) | Mono linux-bionic with Lemon's signal-multiplexing patch and `mono_melonloader_*` exports (`Runtime/patches`). The bootstrap loads the newest version present; net8 MelonLoader rolls forward (`LatestMajor`). The 10.0.16 build doesn't export the extra `m_class_*` symbols the 8.0.6 binary had; nothing imports them. Unverified on a device. |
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


## .NET runtime folder requirements (hostfxr)

A `shared/Microsoft.NETCore.App/<version>/` folder is only considered by hostfxr if it contains
`Microsoft.NETCore.App.deps.json`; `libhostpolicy.so`, `libcoreclr.so`, `System.Private.CoreLib.dll` and every asset the
deps.json lists (except link-time `*.a`) must also be present. `tools/check-framework-layout.py` enforces this. The
managed loader still targets net8; `MelonLoader.runtimeconfig.json` uses `rollForward: LatestMajor` so it runs on 10.0.x.
