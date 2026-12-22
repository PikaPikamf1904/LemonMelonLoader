# Dependencies

## Submodules (`External/`, pinned by gitlink)

| Path | Commit | Source | Why this commit |
|---|---|---|---|
| `External/MonoMod` | `a4c64d2` | LemonLoader/MonoMod (ARM64 work) | Unchanged |
| `External/HarmonyX` | `86d5341` | LemonLoader/HarmonyX | Fork HEAD; gitlink was missing |
| `External/JNISharp` | `630d276` | LemonLoader/JNISharp | Fork HEAD (2026-07-08); gitlink was missing |
| `External/Il2CppInterop` | `8aee6ca` | LemonLoader/Il2CppInterop | Fork HEAD: Unity 6 protected-page fix, Unity 6.4 duplicate-type fix, stripping-crash patch. Needs AsmResolver beta.5 |
| `External/Cpp2IL` | `558ddd9` | SamboyCoding/Cpp2IL | Newest commit with metadata v39 support that still uses AsmResolver 6.0.0-beta.5 and a Disarm build on nuget.org. Cpp2IL master (2026-11) needs Disarm `master.117`, which is not on nuget.org |

`External/patches/MonoMod/0001-net9-mono-reflection-emit.patch` and `External/patches/HarmonyX/0001-net9-runtime-local-builder.patch`
are applied on top of those commits by `tools/apply-submodule-patches.sh` (run by `tools/build.sh`); see
ANDROID_VALIDATION.md "Fourth tablet run". `External/patches/Cpp2IL/0001-lazy-generic-method-bodies-and-full-reset.patch`
reads concrete generic method bodies on first use (building the model on host Mono: 18.5 s to 1.5 s for NeonDrop) and makes
`ResetInternalState` release the model; the generated assemblies are semantically identical (all 70 compared).
`External/patches/JNISharp/0001-new-object-local-reference.patch` fixes a reference released on the wrong thread.
`External/patches/Il2CppInterop/0001-arm64-structs-and-gc-safety.patch` gives hooks and injected classes the ARM64 calling
convention for structs with references, and keeps objects that only an injected class or managed array write refers to alive
(FRAMEWORK_COMPARISON.md). One patch, because both changes touch `ClassInjector.cs` and patches are checked one by one.

Previously buildable set, kept for reference: Il2CppInterop `631db44` + Cpp2IL `3eb40ca` + AsmResolver beta.2 (no v39, no Unity 6.4 fix).

## Key NuGet packages

| Package | Version | Used by |
|---|---|---|
| AsmResolver.DotNet | 6.0.0-beta.5 (was beta.2) | MelonLoader, Il2CppInterop, Cpp2IL |
| Disarm | 2022.1.0-master.99 | Cpp2IL (ARM64 disassembly) |
| Iced | 1.21.0 | Il2Cpp support module, generator |
| Mono.Cecil | 0.11.5 | Il2Cpp support module, generator |
| Samboy063.Tomlet | 5.3.1 / 5.4.0 (Mono module) | Preferences |
| AssetRipper.VersionUtilities | 1.5.0 | Unity version parsing |
| AssetsTools.NET | 3.0.0 | Unity version detection |
| xunit 2.9.2, Microsoft.NET.Test.Sdk 17.11.1 | test only | `Performance/MelonLoader.Performance.Tests` |

`MelonLoader.Performance` itself has **no** package dependencies.

## Rust crates (changed)

| Crate | Change |
|---|---|
| `dlopen2_derive` | 0.4.0 → 0.4.3 (lockfile only). 0.4.0 fails to compile on current rustc. |

Other notable crates (unchanged): `netcorehost 0.17.0` (+ `nethost-sys` git patch), `dobby-rs` (git), `unity-rs` (git,
TrevTV/Ferrex `mono-thread-checking`), `jni 0.21.1`, `ndk 0.9.0`.

## Binary dependencies in the repo (`BaseLibs/`)

| File | What | Concern |
|---|---|---|
| `dotnet_fixed_gc/libcoreclr.so` (+ `.dbg`) | .NET 8.0.6 linux-bionic, Mono statically linked, Lemon patches. Built with NDK r26 clang 17.0.2 / LLD 17 | **4 KB-aligned**; .NET 8 is EOL |
| `dotnet_fixed_gc/libmonosgen-2.0.a`, `libmono-component-*.a` | The patched static archives (differ from stock 8.0.6) | Relinking them with 16 KB alignment reproduces the original's 1,422 exports, but System.Globalization.Native objects are not included and the other runtime libs are 4 KB anyway |
| `openssl/libssl.so`, `libcrypto.so` | OpenSSL for Android | 64 KB-aligned (OK) |
| `net6/*.dll` | Newtonsoft.Json, Il2Cpp AssetBundle/ImageConversion managers | Copied into the net8 loader output; many mods reference them. |

`libdobby.so` (NEEDED by `libBootstrap.so`): `dobby-sys` links against a prebuilt `dobby_libraries/android/arm64/libdobby.so`
(version string `Dobby-20230329-b0176de`, 4 KB-aligned). `tools/build-dobby.sh` rebuilds jmpews/Dobby at `b0176de`
with NDK r28c and `-z max-page-size=16384`; the result has the same exported symbols, NEEDED list and SONAME, and is
what gets packaged. `tools/check-so-deps.sh` confirms every NEEDED entry of the packaged `.so` set resolves.

## .NET 10 runtime (built, not in the repo)

| Input | Version | Notes |
|---|---|---|
| dotnet/runtime source | `v10.0.16` (`e90aefe`) | Cloned by `tools/build-runtime.sh`; SDK 10.0.115 and Arcade from its `global.json`. |
| `Runtime/patches/0001-lemon-il2cpp-signal-multiplexing.patch` | LemonLoader/runtime `il2cpp-patch` (`7a02b86`, `18eef9f`) | Applies to v10.0.16 with line offsets only. MIT (dotnet/runtime). |
| `Microsoft.NETCore.App.Runtime.linux-bionic-arm64` | 10.0.16 (nuget.org) | Managed libraries, CoreLib, hostfxr, hostpolicy, `libSystem.*.so`. |

## Tools used (exact versions)

| Tool | Version |
|---|---|
| rustc / cargo | 1.97.0 (2026-07-07) / 1.97.0 |
| cargo-ndk | 4.1.2 |
| Android NDK | r28c (28.2.13676358); r26d for the relink experiment |
| .NET SDK | 8.0.301, 8.0.428, 10.0.405 |
| .NET runtimes (host) | 8.0.6, 8.0.34, 10.0.16 |
| OpenJDK | 21.0.13.1 (present, not needed) |
