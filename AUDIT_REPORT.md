# Audit report: LemonLoader (MelonLoader fork) for Android ARM64

Audit date: 2026-12-19. Base commit: `1ddfecd` ("Fix SSL certificates", 2026-07-08) on fork version 0.6.6.
Everything below was observed in this repository or measured in this session unless marked otherwise.
No Android device was available, so no finding is device-verified.

## Architecture (as found)

| Layer | Location | Role |
|---|---|---|
| APK entry | `Rust/MelonProxy` → `libmain.so` | Proxy that the patched APK loads; forwards to Unity's real `libmain` and loads the bootstrap. |
| Native bootstrap | `Rust/Bootstrap` → `libBootstrap.so` | `JNI_OnLoad` (`core_android.rs`): caches data dir, requests permissions, copies APK assets, starts logging. Hooks `il2cpp_init` with Dobby (`hooks/init_hook/il2cpp.rs`), then `il2cpp_runtime_invoke` until the first `Internal_ActiveSceneChanged`. |
| Managed runtime host | `base_assembly/dotnet.rs` | Loads `/data/data/<pkg>/dotnet/host/fxr/8.0.6/libhostfxr.so`, initializes .NET 8 with `MelonLoader.runtimeconfig.json`, calls `MelonLoader.NativeHost` `LoadStage1`/`LoadStage2` through function-pointer structs (`HostImports`/`HostExports`). |
| Runtime | `BaseLibs/dotnet_fixed_gc/libcoreclr.so` | .NET **8.0.6** linux-bionic build where **Mono** is statically linked (not CoreCLR, despite the name), patched for a GC fix and two `mono_melonloader_*` exports used by the bootstrap's thread checker. |
| Managed core | `MelonLoader/` (net35 + net8) | Melon lifecycle, events, preferences, logging, Harmony, resolver, `Fixes/Il2CppInteropFixes.cs` (Harmony patches on Il2CppInterop internals). |
| IL2CPP interop | `External/Il2CppInterop` (LemonLoader fork) | Generated proxy assemblies + class injection. |
| Assembly generation | `Dependencies/Il2CppAssemblyGenerator` | Runs Cpp2IL **in-process** (compiled from `External/Cpp2IL`) and Il2CppInterop generator on device. |
| Support module | `Dependencies/SupportModules/Il2Cpp` + shared `Component.cs` | Injected `SM_Component` MonoBehaviour forwarding Update/LateUpdate/FixedUpdate/OnGUI to `MelonEvents`. |
| JNI | `External/JNISharp` | Managed JNI used by `APKAssetManager` and available to mods. |
| Hooking | Dobby (native), MonoMod/HarmonyX (`External/MonoMod`, `External/HarmonyX`, ARM64 fork) | |
| Build | `cargo ndk -t arm64-v8a` (`build-*.bat`), `dotnet build`; CI workflows were deleted in `92fd9ea` | |

Threading: Unity main thread drives all Melon callbacks via `SM_Component`; the bootstrap installs a Mono thread checker
that refuses attaching threads already attached to IL2CPP (`mono_check_thread`). Logging: managed `MelonLogger` writes
`Latest.log` + a dated log (AutoFlush) and logcat via the bootstrap; the native bootstrap appends to
`Latest-Bootstrap.log` (opens the file per line, startup only).

## Findings, ranked

Impact: H/M/L. Complexity of the fix: H/M/L. Confidence that the finding is correct: H/M/L.

| # | Finding | Impact | Fix cx | Conf. | Status |
|---|---|---|---|---|---|
| 1 | 4 of 5 `.gitmodules` entries (HarmonyX, JNISharp, Il2CppInterop, Cpp2IL) had **no gitlink** in the tree: a fresh clone could not build at all. | H | L | H | **Fixed** (`7355110`, `b3c8198`), fresh-clone build tested |
| 2 | **Every .NET 8 linux-bionic runtime library is 4 KB-aligned**: Lemon's `libcoreclr.so` and the stock 8.0.6 *and* final 8.0.34 packs (`libhostfxr`, `libhostpolicy`, `libSystem.*`). They will fail to `dlopen` on 16 KB-page devices (Android 15+ hardware that ships 16 KB kernels). The .NET **10.0.16** pack is 16 KB-aligned. | H | H | H (alignment measured; device failure inferred from Android docs) | **Open**: needs .NET 10 runtime port (see HANDOFF) |
| 3 | .NET 8 reached end of support on 2026-11-10; the runtime is 8.0.6 (mid-2024) with no later security fixes. | H | H | H | Open (same work as #2) |
| 4 | Pinned-by-date Cpp2IL (Mar 2025) cannot parse IL2CPP **metadata v39** (Unity 6000.3). Cpp2IL is compiled into the generator, so the submodule commit decides support. | H | M | H | **Fixed at build level** (`b3c8198`, Cpp2IL `558ddd9`); not run against a Unity 6000.3 game |
| 5 | The commit of LemonLoader's own Il2CppInterop fork that matched the loader's AsmResolver pin lacked the upstream Unity 6 fixes (protected-page AV while scanning modules; duplicate types on Unity 6.4+). | H | M | H | **Fixed at build level** (Il2CppInterop `8aee6ca`, AsmResolver beta.5); patched members verified by tests |
| 6 | `Cargo.lock` pinned `dlopen2_derive 0.4.0`, which fails on current rustc ("Unsupported field type" in `hostfxr-sys`); `rust-toolchain.toml` said only `stable`. | H | L | H | **Fixed** (0.4.3; toolchain pinned 1.97.0) |
| 7 | `MelonLaunchOptions.Load`: inverted check (`!StartsWith("--") \|\| !StartsWith("-")`) discarded every option that takes a value (`--melonloader.maxlogs 5`, `--melonloader.agfregex=…`, …); peeked values were not consumed; repeated plain args threw on `Dictionary.Add`. | M | L | H | **Fixed** + regression test |
| 8 | Every Melon subscribed OnUpdate, OnLateUpdate, OnFixedUpdate and OnGUI even when not overridden: 4 empty delegate dispatches (with try/catch) per Melon per frame. | M | L | H | **Fixed** (opt-out `--melonloader.legacyframecallbacks`), measured |
| 9 | `SM_Component.SiblingFix` ran every frame: `gameObject.transform` and `transform` each create a new Il2CppInterop wrapper (managed allocation + native calls), then two `SetAsLastSibling` calls on the same Transform. | M | L | M (allocation per wrapper is standard Il2CppInterop behavior; not measured on device) | **Fixed**: one call on a cached Transform |
| 10 | MelonLogger file writers used a 1-char StreamWriter buffer (raised to the 128 minimum) on an unbuffered FileStream: one `write` syscall per 128 chars per file. | L–M | L | H | **Fixed**: 4096 buffer, still flushed per line; measured |
| 11 | `SM_Component` always declares `OnGUI`, so Unity runs IMGUI for it every frame even with no OnGUI subscribers. Now that #8 makes subscriber counts meaningful, OnGUI could move to a component added only when needed. | M | M | M | Proposed |
| 12 | `il2cpp_runtime_invoke` detour allocates a Rust `String` for every managed invoke (method name) until the first scene change. Startup-only. | L | L | M | Proposed |
| 13 | Static `MelonLogger.Msg` captures a `StackTrace` per call to find the calling Melon; `LoggerInstance` avoids it. | L–M | — | H | Documented (behavior kept) |
| 14 | Bootstrap file logger opens/closes `Latest-Bootstrap.log` per line. Startup-only. | L | L | H | Proposed |
| 15 | Hard-coded runtime version strings `8.0.6` in `dotnet.rs` and `utils/runtime.rs`. | L (H when porting #2) | L | H | Open, part of #2 |
| 16 | `Preload` (net20) fails on Linux MSBuild (`ResGen.exe not supported`). Desktop-Mono only; not used on Android. | L | — | H | Documented |
| 17 | Fork reports 0.6.6; upstream MelonLoader is at **0.7.3** (May 2026). No rebase attempted. | M | H | M (version from NuGet/Thunderstore listings) | Documented |
| 18 | MonoMod built from the repo root ignores its `global.json` (SDK 8.0.301) and uses the newest SDK; vendored `iced` then fails with CS0121 (duplicate nullable polyfill attributes). | M (CI) | L | H (root cause confirmed: NuGet 7.0.0 vs 6.10.0 in the restore output) | **Fixed** in `tools/build.sh` (builds from inside `External/MonoMod`) |
| 19 | The assembly generator's `HttpClientHandler` accepted every HTTPS certificate, so anyone on the network could replace what it downloads. .NET finds no root certificates on Android by itself. | H (security) | L | H (test with a local TLS server) | **Fixed** (`b18bd38`): checked against Android's root folder; expired, untrusted, self-signed, wrong-host and damaged certificates are refused |
| 20 | Il2CppInterop's trampolines passed structs as on 64-bit Windows. On ARM64 a hook on a method with a small struct, a `Vector3` or a large struct result read the wrong registers. | H | M | H (AAPCS64; layout tests on the host) | **Fixed** in `External/patches/Il2CppInterop` (`6f68519`) |
| 21 | Injected classes with reference fields were allocated as pointer-free memory, so the collector could free what only they refer to; array and field stores skipped the write barrier of the incremental collector. | H | M | H for the code, M for how often it happens | **Fixed** in the same patch |
| 22 | Every launch loaded the generator and waited for its web service, even with finished assemblies. | M | M | H | **Fixed** (`bc71fa0`), opt-out `--melonloader.agfalwayscheck` |
| 23 | Launch options were unreachable on Android (an app has no command line), so none of the opt-outs could be used on a device. | M | L | H | **Fixed**: `LaunchOptions.txt` next to `Mods`, read by Bootstrap and MelonLoader |
| 24 | Loader files were copied out of the APK by file time only: installing an older or parallel build over a newer one ran a mix of both. A failed read was taken for the end of the file. | H | L | H (code; seen while preparing the A/B benchmark) | **Fixed**: every installation copies everything once (`asset_state.rs`) |
| 25 | Closing the app while assemblies were being *re*generated left the old hash in place; the next launch took the emptied folder for complete. | H | L | H (code) | **Fixed**: the hash is cleared first; an empty folder also counts as missing |
| 26 | A web service that accepts the connection but never answers held Unity's thread for 100 s. | M | L | H (HttpClient default) | **Fixed**: 12 s per host |
| 27 | Preferences are saved on quit. Android can end an app in the background without that, so changes a mod did not save itself are lost. | L-M | M | M | **Fixed** on the host (`OnApplicationPause`, Android only; opt-out `--melonloader.nosaveonpause`); the smoke test checks it on a device |
| 28 | After generating assemblies, about 160 MB of the Cpp2IL model sometimes stayed in memory until the app closed (first launch only). Mono's collector takes stray stack values for references, and one was enough to keep the whole model. Reproduced at will by holding one reference on purpose: 173 to 230 MB. | L-M | M | H (host build of the device runtime) | **Fixed** in the Cpp2IL patch: the finished model is taken apart, so a stray reference keeps 11 to 13 MB. `assembly-generation` now holds such a reference and checks the memory, instead of failing by chance |
| 29 | `NativeHook<T>` and `MelonUtils.NativeHookAttach` did nothing on Android: a check for Wine, left over when `CoreClrDelegateFixer` was removed, returned first, and the hook still called itself attached. Mod Helper's hooks on `Bloon.Damage` and `Bloon.Degrade` depend on it. | H | L | H (host test on the device runtime) | **Fixed**; a hook that fails is now reported |
| 30 | One mod with a missing library stopped the scan, so no mod loaded. | H | L | H (same test) | **Fixed**: that mod is skipped and named |
| 31 | Mono's `Assembly.GetTypes` throws and gives no types when one class has a missing base class or interface; CoreCLR gives the others. A mod with one optional integration lost all patches, components and Mod Helper content. | H | L | H (measured on both runtimes) | **Fixed** in `MelonUtils` and `External/patches/HarmonyX/0002` |
| 32 | One component that cannot be registered (`RegisterTypeInIl2Cpp`), for example because the Android game lacks its base class, stopped all later ones and the loader's start. | H | L | H (code) | **Fixed**: reported per class. `mod-loading` tests it for both attributes and the startup queue; the same test fails on 834a9cb |
| 33 | Of two mods with the same name, one was dropped with a "cyclic dependency" message that named nothing, possibly the right one for this game. | M | L | H (same test) | **Fixed**; the real duplicate check (name and author) is unchanged |
| 34 | The second generation step ran on Unity's thread, and its model (about 1 GB) was still referenced from that stack when the game started. First launch only. | H | L | H (host: 1.3 GB in use afterwards, 126 MB with the fix) | **Fixed**: runs on its own thread and is collected, like Cpp2IL. The peak during generation (1.5 GB) is unchanged |
| 35 | The generated cross-reference data (`CallerCount`, `UsedBy`, `XrefScan`) missed references: the scan took MOVI, MRS and others for a return and stopped. It also blamed large blocks of generic code on the method before them. | M | L | H (checked against the library's unwind tables: 58,004 of 374,328 references missing before, 9 now; about 184,000 entries still belong to code behind a method, 288,000 before) | **Fixed** in the Il2CppInterop patch; the scan also takes about 7.6 s instead of 10.7 s |
| 36 | Cpp2IL wrote file offsets as method RVAs. Where the two differ (NeonDrop: by 0x4000), cached cross-references pointed to wrong addresses in the running game. | M | L | H (against the unwind tables) | **Fixed** in the Cpp2IL patch; not tried in a game |
| 37 | Finished assemblies were kept after a loader update even if the update fixed the generator. | M | L | H (code) | **Fixed**: the saved key names the generator build, so the first launch after such an update generates again |
| 38 | `APKAssetStream` ignored the read offset and short reads, copied byte by byte through JNI, returned -1 at the end, took a failed read for data, and did not close the Java stream on `Close`. | M | L | H (test on a desktop Java VM; the old build fails 8 checks) | **Fixed**; test `Runtime/tests/asset-stream` |
| 39 | `MelonUtils.ComputeSimpleSHA*Hash` read whole files into memory and shared one hash object between threads, which threw `CryptographicException`. | L | L | H (reproduced with 8 threads) | **Fixed**; same results |
| 40 | JNISharp's `NewObject` left its local reference to the finalizer thread, which JNI forbids, and printed a line per object. Only mods use it. | M | L | H (the desktop VM aborts with `-Xcheck:jni`) | **Fixed** in `External/patches/JNISharp` |
| 41 | Downloaded pre-generated assemblies were not recorded and were downloaded again each time the stamp expired (up to a week). | L | L | H (code) | **Fixed**; the download itself is not tested |
| 42 | Generation needs memory in proportion to the game (1.0-1.9 GB for three small games), so a large one may not fit on a device. | H for large games | M | M (size of BTD6 is a guess) | **Alternative**: `tools/pregenerate` runs the same generator on a computer; same files as on the device runtime for NeonDrop |

## Native-to-managed costs (per frame, IL2CPP)

Unity → injected `SM_Component.Update` (IL2CPP → managed trampoline) → `SceneHandler.OnUpdate` → `SupportModule_From.Update`
→ `MelonEvent.Invoke` → per-subscriber delegate. Before this fork's changes, every frame also did 4 to 6 additional
native transitions in `SiblingFix`. LateUpdate, FixedUpdate and OnGUI each add one trampoline. Mods calling Unity APIs
add their own transitions; utilities in `Performance/` are pure managed code and add none.

## What the audit could not verify

- Speed and memory on a device (TABLET_TESTING.md). The user reports that NeonDrop (Unity 6000.4, metadata v39) is
  playable on a tablet with an earlier build; no logs or measurements came with that.
- Unity versions other than NeonDrop's, and BTD6.
- Cost of `SiblingFix` before and after on device.
