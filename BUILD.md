# Build

Verified on Linux x86_64 (container), 2026-12-19. Windows `build-*.bat` scripts are unchanged and untested here.

## Prerequisites

| Need | How it was installed here |
|---|---|
| .NET SDK 8.0.301 (exact band, MonoMod `global.json`) | `dotnet-install.sh --version 8.0.301 --install-dir ~/.dotnet` |
| .NET SDK 10.0.x | `dotnet-install.sh --channel 10.0 --install-dir ~/.dotnet` |
| Rust 1.97.0 + `aarch64-linux-android` | `rust-toolchain.toml` (rustup installs on first use) |
| cargo-ndk | `cargo install cargo-ndk --locked` |
| Android NDK r28 or newer | unzip `android-ndk-r28c-linux.zip`; set `ANDROID_NDK_HOME` |

Set `DOTNET_ROOT` to the SDK folder. Without it MonoMod's IL patcher apphost cannot find the runtime and exits 131.

## One command

```bash
export ANDROID_NDK_HOME=$HOME/android/android-ndk-r28c DOTNET_ROOT=$HOME/.dotnet
tools/build.sh Release      # submodules + External/patches, MonoMod, managed projects, arm64 native libs + Dobby, ELF/NEEDED checks
tools/build-runtime.sh      # patched .NET 10.0.16 Mono runtime -> Output/Android/dotnet (about 2 min after first clone)
tools/build-host-mono.sh    # optional: the same Mono runtime for linux-x64 -> .build/host-mono (a few minutes)
tools/test.sh               # host tests (Mono harness skipped without .build/host-mono) + quick benchmark check
tools/test.sh --full        # full 1k..50k benchmark, writes Performance/Benchmarks/results/host-results.md
```

`tools/build.sh` applies `External/patches/<submodule>/*.patch` (`tools/apply-submodule-patches.sh`; skips patches
already applied, fails on one that does not apply). `tools/build.sh` exits non-zero if `tools/verify-android-elf.sh` finds a non-AArch64 or non-16 KB-aligned library, or
`tools/check-so-deps.sh` finds a NEEDED library that is neither an NDK system library nor packaged alongside.
`tools/build-runtime.sh` clones dotnet/runtime v10.0.16 (blobless, ~1.2 GB) into `.build/`, applies
`Runtime/patches/*.patch`, builds the `mono.runtime` and `host.native` subsets (patched `libcoreclr.so` and `libhostpolicy.so`) with the repo's own SDK (it unsets `DOTNET_ROOT`), and
combines the result with the stock `Microsoft.NETCore.App.Runtime.linux-bionic-arm64` pack from nuget.org.

## Outputs

| Path | Content |
|---|---|
| `jniLibs/arm64-v8a/libBootstrap.so`, `libmain.so` | Native loader |
| `jniLibs/arm64-v8a/libdobby.so` | Dobby `b0176de`, rebuilt from source by `tools/build-dobby.sh` with 16 KB alignment (the prebuilt in `dobby-sys` is 4 KB). Exports identical to the prebuilt. |
| `Output/Release/MelonLoader/net8/` | `MelonLoader.dll` and dependencies |
| `Output/Release/MelonLoader/Dependencies/...` | Il2Cpp support module, Il2CppAssemblyGenerator |
| `Output/Release/MelonLoader/Performance/MelonLoader.Performance.dll` | Performance library |
| `Output/Release/Examples/PerformanceMonitorMod.dll` | Example mod (ship it with `MelonLoader.Performance.dll`) |
| `Performance/Benchmarks/LemonBench/bin/Release/net8.0/LemonBench` | Host benchmark |

Runtime folder check: `tools/check-framework-layout.py Output/Android/dotnet`.

Developer package: `tools/package.sh` then `tools/verify-package.sh` (see ANDROID_VALIDATION.md).

These outputs are not committed. Packaging into an APK is done by the LemonLoader installer, which is not in this
repository.

## Known build issues

- `Dependencies/SupportModules/Preload` (net20) fails on Linux: `ResGen.exe not supported on .NET Core MSBuild`.
  Desktop Mono only; not built by `tools/build.sh`.
- Compatibility layers (`Dependencies/CompatibilityLayers/*`) were not built in this session.
- `dotnet` picks its SDK from the *current directory's* `global.json`. Building MonoMod from the repo root
  therefore uses SDK 10, and vendored `iced` fails with CS0121 (duplicate nullable attributes). `tools/build.sh`
  runs the MonoMod step from inside `External/MonoMod` so SDK 8.0.301 is used. Do the same when building by hand.
