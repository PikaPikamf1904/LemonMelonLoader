# Android packaging and runtime validation

Status: **packaging verified on the host; every on-device check is PENDING.** No Android device, emulator or Unity
editor exists in the build container. Nothing below was run on Android, and the signal-handler results are from a
host-side model, not the real runtime.

## 1. Portable developer package

```
export ANDROID_NDK_HOME=~/android/android-ndk-r28c DOTNET_ROOT=~/.dotnet
tools/build.sh Release
SOURCE_DATE_EPOCH=<fixed> REPRODUCIBLE=1 tools/package.sh --out Output/Package   # directory + .tar.gz
tools/verify-package.sh Output/Package/lemonloader-android-dev-<version>.tar.gz
```

Contents: `jniLibs/arm64-v8a/` (libmain, libBootstrap, rebuilt libdobby, openssl), `dotnet/` (patched .NET 10.0.16 Mono
runtime), `MelonLoader/` (managed loader, dependencies, Performance library), `Examples/`, `scripts/` (device tools),
`installer-data/lemon-data.zip` (layout `MelonLoader/`, `dotnet/`, `native/`), `manifest.json` (schema 1),
`SHA256SUMS`, `PACKAGE.md`. The version is `0.6.6+<commit>` plus `+dirty` on an unclean tree.

`verify-package.sh` checks: manifest, per-file hashes, extra or missing files, SHA256SUMS, ELF is AArch64 with 16 KB
`PT_LOAD` alignment, every `DT_NEEDED` resolves to an NDK system library or a packaged library, the two Lemon exports
are in `libcoreclr.so`, host/fxr/shared-runtime versions agree, the `lemon-data.zip` layout, and that no non-Android
`runtimes/<rid>` remains. `LEMON_SKIP_ELF=1` prints SKIPPED, never PASS.

Verified on the host (this session): verifier passes on the real tarball; two builds with the same
`SOURCE_DATE_EPOCH` give byte-identical tarballs; appending one byte to `libmain.so` makes the verifier exit 1.
Suites: `tools/test-package.sh` 27/27.

### Capstone native library (optional, built from source)

Cpp2IL's `Gee.External.Capstone` (binding 2.3.2, targets **Capstone 4.0.2**) needs a native `libcapstone`, and the NuGet
package has no Android asset (its `linux-arm64` copy is glibc and cannot load on Android, so the packager drops it).
Source review (call sites cited in the worker's report, spot-checked by me): the default ARM64 path
(`NewArmV8InstructionSet`, managed Disarm) never calls Capstone. Capstone is needed only for **ARMv7** binaries or when
`CPP2IL_LEGACY_ARM64` is set; if it is missing there, generation fails with `DllNotFoundException` (no fallback).
NeonDrop is arm64, so it does not need it.

`tools/build-capstone.sh` builds Capstone 4.0.2 for arm64-v8a with the NDK (16 KB alignment, 13 binding symbols
exported, NEEDED = libm/libdl/libc; checked with `verify-android-elf.sh` and `check-so-deps.sh`). If
`.build/capstone/libcapstone.so` exists, `package.sh` ships it as an optional component (manifest
`optional_components`, `native/` in `lemon-data.zip`, and Capstone's own `LICENSE.TXT` / `LICENSE_LLVM.TXT` copied
verbatim into `THIRD_PARTY_NOTICES.txt`). Capstone **5.x is not ABI-compatible** with this binding (`cs_insn.bytes`
16 → 24, changed ARM64 structs); do not substitute it. Never `dlopen`ed on Android; the library build is not
bit-reproducible across machines (the package is reproducible given the same library file).

### Framework resolution failure (first tablet run) and fix

Symptom (`Latest-Bootstrap.log`): `il2cpp_init detour failed: It was not possible to find a compatible framework
version`. Cause, reproduced with the real hostfxr 10.0.16 on a host: the packaged
`shared/Microsoft.NETCore.App/10.0.16/` had no `Microsoft.NETCore.App.deps.json`, and hostfxr logs
`Ignoring FX version [10.0.16] without .deps.json` and exits 0x80008096. `tools/build-runtime.sh` copied only `*.dll`
from the runtime pack and dropped the pack's `Microsoft.NETCore.App.deps.json` and `.runtimeconfig.json`. The shipped
`MelonLoader.runtimeconfig.json` (net8 request, `rollForward: LatestMajor`) and the bootstrap's version selection were
**not** the problem (with the file present, the same config resolves 8.0.0 to 10.0.16). Fix: copy both manifests;
`tools/check-framework-layout.py` (run by `build-runtime.sh`, `package.sh`, `verify-package.sh` and `verify-apk.sh`)
rejects a layout without them or with a listed asset missing. Link-time static archives (`*.a`) listed in the pack's
deps.json are not shipped; the host reproduction shows hostpolicy tolerates their absence.

Diagnostics: the bootstrap writes the host view to `Latest-Bootstrap.log` and enables hostfxr tracing to
`MelonLoader/hostfxr-trace.log` (see DEVICE_TESTING.md).
Tests: `tools/test-framework-layout.sh` (13, includes the host hostfxr reproduction), `tools/test-host-diag.sh`
(19 Rust unit tests), `tools/test-package.sh` (28). **Not verified:** Android execution; whether later startup stages
(IL2CPP init, MelonLoader stages) work on the tablet.

### Crash in coreclr_initialize (second tablet run) and fix

Symptom: black screen, app closes. `Latest-Bootstrap.log` stops after `APK assets copied!` (the `[Dotnet]` lines were
`debug!` level, written only with `--melonloader.debug`). `hostfxr-trace.log` shows framework resolution succeeding
(8.0.0 -> 10.0.16), `hostfxr_get_runtime_delegate`, the runtime properties, and ends at
`CoreCLR path = '.../10.0.16/libcoreclr.so'`; hostpolicy traces nothing after a successful `coreclr_t::create`, so the
process died inside dlopen/`coreclr_initialize` or later.

Evidence in the trace: `Property HOST_RUNTIME_CONTRACT = 0xb400007353583f1` has 15 hex digits. hostpolicy
(`hostpolicy_context.cpp`) formats `&host_contract` with `snprintf(buffer, ARRAY_SIZE(buffer), "0x%zx")` into
`buffer[STRING_LENGTH("0xffffffffffffffff")]` = 18 bytes, leaving no room for the terminator, so a 16-digit pointer
loses its last digit. On Android arm64 every scudo heap pointer carries the `0xb4` tag byte and has 16 digits; desktop
pointers have at most 12 and fit, which is why this never shows elsewhere. .NET 10 Mono's `parse_properties`
(`monovm.c`) parses the value with `strtoull` and reads `contract->pinvoke_override` (offset 0x20); the shipped
libcoreclr.so does `ldr x8, [x0, #0x20]` on it unchecked, and `0x0b400007353583f1` is not a valid user address
(bits 48-55 set), so it faults. .NET 8 Mono never read `HOST_RUNTIME_CONTRACT` (diff of monovm.c 8.0.6 vs 10.0.16), and
the 8.0.6 hostpolicy has the same short buffer, which is why LemonLoader's 8.0.6 runtime was not affected. dotnet/runtime
`main` has the identical fix (`STRING_LENGTH(...) + 1`).

Fix: `Runtime/patches/0002` (hostpolicy buffer + 1; `build-runtime.sh` now builds `host.native` and ships the
patched `libhostpolicy.so`) and `0003` (Mono rejects a contract value that is not a plausible, aligned user-space
pointer instead of dereferencing it; Mono only uses `pinvoke_override` from it, which hostpolicy sets for single-file
bundles only). `tools/check-hostpolicy-contract.py` reads the size argument from the binary (stock 18, patched 19) and is
run by `build-runtime.sh`, `verify-package.sh` and `verify-apk.sh`. `Runtime/tests/runtime-contract/test.sh`
reproduces the truncation with the device value and runs Mono's check (extracted from patch 0003).

Ruled out on the host, before this: missing Mono exports (all 36 that unity-rs and the bootstrap look up exist in both
the 8.0.6 and 10.0.16 libcoreclr), the Lemon signal patch (identical to 8.0.6), and ICU loading (same code in 8 and 10).
Not tested without evidence: the signal-handler hazards in Runtime/patches/REVIEW-0001.md. The crash happens before
Mono installs its handlers. Other runtime differences from LemonLoader's 8.0.6 build: theirs is unoptimized Debug
(clang 17, 4 KB pages), ours is Release (clang 19, 16 KB).

Diagnostics added (always on, written next to the Bootstrap log; DEVICE_TESTING.md step 6):
- `[Checkpoint]` Info lines around every native step: libhostfxr load, framework resolution, runtime delegate
  (libcoreclr load + Mono init), NativeHost load, Mono patches, LoadStage1/2 and Initialize.
- A fatal-signal reporter (`native-crash.log`) that chains to the previous handler, so debuggerd still writes the
  tombstone.
- At the next launch: `previous-exit-info.txt` (ApplicationExitInfo), `previous-exit-trace.bin` (tombstone protobuf,
  Android 12+), `previous-logcat.txt`.
- `Previous-Bootstrap.log` keeps the last run's log.

The thread checker (`mono_check_thread`), which runs inside Mono's suspend-signal handler, no longer allocates, logs or
panics; behaviour is unchanged. Tests: `Runtime/tests/runtime-contract/test.sh` (15), `tools/test-host-diag.sh` (27),
`tools/test-package.sh` (28). **Not verified:** that the tablet now starts; the crash reporter and exit-info dump
running on Android (compile-checked only).

### Third tablet run: Unity 6 compatibility of the later stages

Device result: run 2's fix works. `hostfxr-trace.log` shows the full 16-digit `HOST_RUNTIME_CONTRACT`, and
`Latest-Bootstrap.log` reaches `runtime delegate ready (libcoreclr.so loaded, Mono initialized)`, NativeHost loading
and `applying Mono runtime patches`. The run then stopped with `INTERNAL FAILURE: il2cpp_init detour failed: Failed to
get function pointer: il2cpp_thread_get_all_attached_threads` and an indefinite black screen.

**Cause (a regression from run 2's commit):** `apply_mono_patches` looked that export up eagerly with `?`. Unity 6000.x
no longer exports it (NeonDrop's libil2cpp.so has 241 `il2cpp_*` exports and none of the thread-enumeration ones).
Upstream LemonLoader looked it up lazily inside the thread checker, and the checker is only called from the dead
`ml_signal_generic_handler` (REVIEW-0001 M4), not from the installed `ml_v2_signal_generic_handler`. Fix: the lookup is
optional. The checker is still installed, and the live handler's behaviour is unchanged (it never consulted it).
Nothing is faked: the export stays absent. The checker treats "unknown" exactly as before.

**Why a black screen instead of a crash:** `internal_failure!` logged and then `panic!()`ed inside the il2cpp_init
detour, unwinding a Rust panic through Unity's C++ frames (undefined behaviour). On Android it now logs, sets a
checkpoint and calls `abort()`, so the crash reporter, the tombstone and the next launch's exit record capture it, and
the app visibly closes.

Later stages, checked against NeonDrop's own binaries on the host:

| Stage | Finding | Evidence | Change |
|---|---|---|---|
| Exports | Every export Bootstrap and class injection need is present. Missing: `il2cpp_thread_get_all_attached_threads`, `il2cpp_class_get_bitmap(_size)` and `il2cpp_unity_liveness_calculation_begin/end` (lazy P/Invokes, never called) | `tools/check-il2cpp-exports.py` on NeonDrop: startup 8/8, injection 5/5, optional 2/3, lazy 176/180 | Checker added to `verify-apk.sh` and tested (`tools/test-il2cpp-exports.sh`) |
| PreStart: Unity version | Detected as 6000.4.2f1. PlayerSettings parsing fails (classdata.tpk has no 6000.4 layout), so the game name, developer and version read UNKNOWN (cosmetic, caught) | AssetsTools.NET harness on NeonDrop's data.unity3d | none |
| PreStart: Unity base libraries | `Unity-Runtime-Libraries` has only 6000.0.0-6000.0.58 (HEAD 499ad15). `6000.4.2.zip` returns 404, which was `ThrowInternalFailure` -> `Environment.Exit(1)` | `git ls-tree` of the repository | Optional package: warn, delete stale libraries, record the version (no regeneration loop), and generate without unstripping (`UnityBaseLibsDir = null`, which Il2CppInterop supports) |
| PreStart: Cpp2IL + Il2CppInterop | Full generation without Unity libraries succeeds: metadata v39, 70 assemblies, 33 s on the host | Generator harness with the shipped DLLs on NeonDrop's libil2cpp.so + global-metadata.dat | none |
| Initialize/PreStart: JNI | `APKAssetManager` and the generator call `FindClass("com/unity3d/player/UnityPlayer")` on Unity's thread. Under GameActivity that is a natively created thread, where FindClass uses the system class loader. JNISharp does not check for the pending exception, and CheckJNI (debuggable APK) aborts on the next call | Android JNI documentation; the same lookup works on the Java main thread in JNI_OnLoad (tablet log). Which thread runs il2cpp_init is not yet recorded on the device | Bootstrap caches a global reference in JNI_OnLoad (`melonloader_get_unity_player_class`). MelonLoader seeds JNISharp's class cache with it. `[Thread]` log lines record the threads |
| Start: class injection | `ScriptingMethodInvoke_Hook`: libunity.so is stripped (only `.dynsym`, no `scripting_method_invoke`), the lookup returns 0, and the hook resolved to the library's load base, detouring the ELF header | `llvm-readelf -S`/`nm -D` on NeonDrop's libunity.so; `ElfSymbolHelpers` returns 0 for a missing symbol (host test) | Returns 0, so the optional hook is skipped with a warning |
| Start: class injection | `MetadataCache::GetTypeInfoFromTypeDefinitionIndex` finder picked 0x1d93460, a 4-byte thunk to `GetAssemblyTypeHandle(image, index)`. `Image::GetType` ends in a tail call (`b`), so `JumpTargets` ran into the next function. The 1-int detour would have truncated the image pointer (SIGSEGV), and Dobby's 12-16-byte patch would have overwritten the neighbouring thunks | Disassembly of NeonDrop: `il2cpp_image_get_class` -> `Image::GetType` (`bl 0x1d93460; b 0x1d94cd4`) -> `GetTypeInfoFromHandle` -> 0x1d7cb4c (`cmn w0,#1`; `s_TypeInfoDefinitionTable[index]`) | AArch64 tail-call-aware resolver (`MelonLoader/Fixes/Arm64HookTargets.cs`), validated by the invalid-index check; 0x1d7cb4c on NeonDrop |
| Start: class injection | `Class::GetFieldDefaultValue` finder picked 0x1d8c984, an `ldr x30,[sp],#0x10; ret` epilogue in the middle of a function. Hooking it breaks every return through it and overwrites the next function | Disassembly: `Field::StaticGetValue` -> `StaticGetValueInternal` -> literal tail call `Field::GetDefaultFieldValue` (`add x1,sp,#8; bl 0x1d92b60`) -> thunk -> 0x1d7c3fc | Resolver follows that shape (unique match required) -> 0x1d7c3fc. A post-check rejects any thunk, `ret` or epilogue target |
| Start: class injection | `Class::FromIl2CppType` 0x1d8fa24, `Class::FromName` 0x1d86448, `Class::Init` 0x1d8fefc: correct | Disassembly | none |
| Start: class injection | `GenericMethod::GetMethod` (Unity 6 finder) lands on the 1-argument `GetMethod(const Il2CppGenericMethod*)` 0x1d52f30, while the detour expects 3 arguments. The detour passes all registers through, so this is harmless, but injected generic methods are not inflated | Disassembly: 0x1d52f10 is the 3-argument wrapper that builds the struct and calls 0x1d52f30 | Not changed (no crash; only matters for injected generic methods) |

The two finder fixes ran on the real bytes: a host harness maps NeonDrop's libil2cpp.so segments and runs both
Il2CppInterop's `XrefScannerLowLevel` and the compiled resolvers. Upstream returns 0x1d93460 and 0x1d8c984 (both
rejected by the post-check); ours return 0x1d7cb4c and 0x1d7c3fc. They run only on AArch64 and are patched in with
Harmony by name (`Il2CppInteropHookFinderFixes`). `--melonloader.legacyil2cpphookfinders` opts out.

Diagnostics added: NativeHost messages and stage exceptions also go to `Latest-Bootstrap.log` (`[NativeHost]`).
Initialize, PreStart and Start durations are logged. New checkpoints mark PreStart, Start and Start's return. `[Thread]`
lines give the tid and name for JNI_OnLoad, the il2cpp_init detour and PreStart/Start.

Tests: `Arm64HookTargetTests` (16; synthetic layouts with NeonDrop's instruction shapes, plus the upstream scanner
reproducing the overrun), `JniClassCacheSeedTests` (1), `tools/test-il2cpp-exports.sh` (5).
**Not verified:**
- Any of this on the tablet.
- Generation time and memory on the device.
- That Harmony patching of Il2CppInterop works under our Mono build on Android. The fourth run showed it did not; see
  "Fourth tablet run".
- The thread il2cpp_init runs on.
- Class injection end to end, which needs a running Unity player.

### Fourth tablet run: Harmony on .NET 10 Mono, and hooks on Unity 6 export thunks

Device result: run 3's fixes work. `Latest-Bootstrap.log` reaches `[NativeHost] [NewEntryPoint] Initialize done in 1573
ms` and `[Checkpoint] .NET runtime and MelonLoader initialized`. `Latest.log` shows JNI from the Bootstrap global
reference, Unity 6000.4.2f1 detected, preferences and plugins loaded. It also logged one exception from
`Il2CppInteropFixes.Install`:
`HarmonyException: IL Compile Error -> TypeInitializationException (HarmonyLib.Internal.Util.EmitterExtensions) ->
MemberAccessException: Cannot create an instance of System.Reflection.Emit.LocalBuilder because it is an abstract
class`. The log has no line after the `initialized` checkpoint (no PreStart). The line `previous exit: ... SIGABRT` in
this log is about the run before (pid 32065), not this one. native-crash.log, previous-exit-info.txt and
previous-logcat.txt were not attached, so where this run (pid 32483) ended is not recorded.

**Is the Harmony exception what killed the app?** Not directly: it was caught, and Initialize finished. But it skipped
every Il2CppInterop patch after the first, and Mono caches a failed static constructor for the process. Two other
defects fit "crashes shortly after initialization" better. Both are in native hooks installed at exactly that point:

- **Hooks on export thunks overwrite the next functions.** 179 of NeonDrop's 241 `il2cpp_*` exports are one `b`
  instruction, laid out back to back. `il2cpp_resolve_icall` (hooked by `Il2CppICallInjector` during Initialize) is
  followed by `il2cpp_alloc` and `il2cpp_free`. `il2cpp_runtime_invoke` (hooked by Bootstrap right after Initialize) is
  followed by `il2cpp_runtime_class_init` and `il2cpp_runtime_object_init`. Dobby writes 12-16 bytes, so the first
  call to any of those jumps into the middle of Dobby's branch sequence. Fix: `Rust/Bootstrap/src/hooks/arm64_target.rs`
  follows `b` thunks to the real body and refuses a body shorter than the patch, in the one function every native hook
  goes through (Bootstrap's own and the managed `NativeHookAttach`). The log says `[Hook] ... is a one-instruction
  branch thunk; hooking its target ...`. There is no opt-out: the alternative is memory corruption.
- **Lock race in the invoke hook.** `invoke_hook::hook()` held the write lock while Dobby installed the hook, and the
  detour used `try_read()`. A Unity thread calling `il2cpp_runtime_invoke` in that window got an error, which ends in
  `internal_failure!` (abort). The detour now waits for the lock.

**Harmony/MonoMod on .NET 10 Mono**, reproduced on a host build of the same runtime (`tools/build-host-mono.sh`: Mono
10.0.16 for linux-x64 from the patched source tree; its CoreLib's reflection-emit metadata matches the device's arm64
CoreLib, 339 members compared). Desktop tests ran on CoreCLR 8 and could not see any of this. Fixing each failure
exposed the next one:

| # | Failure on Mono 10.0.16 | Cause | Fix |
|---|---|---|---|
| 1 | The device exception, reproduced exactly | `LocalBuilder` is abstract since .NET 9. MonoMod's `CecilILGenerator` and HarmonyX's `EmitterExtensions` construct it by reflection | Use `RuntimeLocalBuilder` (backport of upstream MonoMod 2011243 / HarmonyX) |
| 2 | `MissingMethodException: RegisterTypeOptions.set_LogSuccess(bool)` | Mono renamed `DynamicMethod.il_info`, so MonoMod treated SRE as stubbed and generated all patches with Cecil. The Cecil import dropped `modreq(IsExternalInit)` from method signatures | Detect `_dynamicILInfo` (DynamicMethod generator, as on .NET 8 Mono); method imports keep custom modifiers |
| 3 | `InvalidOperationException: ... invalid for DynamicMethod` | `mhandle` is now `_mhandle` | Look up both names |
| 4 | `TypeInitializationException: InjectorHelpers` (`Il2Cppmscorlib` not found) | Mono's JIT runs a `beforefieldinit` static constructor while compiling a method that uses the class. Patching `ClassInjector` at Initialize ran `InjectorHelpers..cctor`, which needs the generated `Il2Cppmscorlib`. That assembly does not exist before PreStart on a first launch, and the failure stays for the process | The five ClassInjector patches install in `Core.Start` (after generation, before the support module); each patch is installed and reported on its own |

The submodules stay pinned; the fixes are `External/patches/{MonoMod,HarmonyX}/0001-*.patch`, applied by
`tools/apply-submodule-patches.sh` from `tools/build.sh`. `Runtime/tests/mono-harmony/run.sh` (in `tools/test.sh`) runs
the emit checks and MelonLoader's real fix installers on CoreCLR 8 and the host Mono build. Both report 12/12 emit
checks, and 27 patched methods across the Initialize fixes plus 5 ClassInjector patches. The two ARM64-only hook-finder
patches are also forced on the host.

**Not verified:** any of this on the tablet; MonoMod's Arm64 code paths and the Mono JIT's arm64 backend (the host is
x64); PreStart and Start end to end.

## 2. Test fixture

`tools/fixtures/fetch-fixture.sh` downloads **NeonDrop v1.0.0** (MIT licence, verified from the repository's LICENSE
file; Unity 6000.4.2f1; IL2CPP; metadata v39; arm64-v8a; package `com.mycompany.neondrop`), checks its SHA-256
(`75c6c3c56a42dc3f…bc642d55`) and that it contains arm64 libs and metadata v39. The APK is
not stored in the repo. Alternates: Decantra 1.5.3 (GPL-2.0-only, Unity 6000.3.5f2), Capybara Adventure (Apache-2.0,
Unity 2021.3, metadata v29; ad SDKs unverified). The loader's package-name blocklist does not list any of them; this was
a compatibility check, not a bypass.

Release APKs are not debuggable. LemonLoader's installer (a separate repository) patches the APK, adds
`android:debuggable="true"` and signs it with a generated certificate. `device-run.sh` needs that for `run-as`.
Installer behaviour was researched, not run; the runtime version string inside its data pack (8.0.6 vs 10.0.16) is
unverified.

## 2b. Patched test APK

`tools/apk/build-test-apk.sh` patches the fixture with this repo's package using LemonLoader's MelonLoaderInstaller
(GPL-3.0, cloned at pinned commit `ac443fc` into `.build/`, never committed) through a small driver
(`tools/apk/PatchDriver`). It supplies the Unity 6000.4.2f1 `libunity.so` (pinned SHA-256) itself, because the
installer's download step disables TLS validation and its version detection cannot read Unity 6 data. Output:
`Output/NeonDrop-patched.apk`, signed v2 with a fresh throwaway certificate (so each build has a different hash).
`tools/apk/verify-apk.sh` runs Android's `apksig` verifier (pinned jar from Google Maven), checks manifest
(`debuggable`, `extractNativeLibs`), and that the runtime, Bootstrap, main and Dobby libraries inside the APK are
byte-identical to the verified package. The installer also adds storage and microphone permissions and
`requestLegacyExternalStorage`. Libraries inside the APK are deflated, which works because `extractNativeLibs=true`.
Static checks only: **not installed or run anywhere yet.**

## 3. Device testing

Step-by-step instructions for NeonDrop: **DEVICE_TESTING.md**.

All scripts call adb through `${ADB:-adb}` and never install, uninstall or clear data.

1. `tools/device/device-probe.sh`: read-only; ABI, page size, SDK, SELinux. Exit 2 = no adb or no device.
2. User installs the LemonLoader-patched NeonDrop themselves.
3. `tools/device/device-run.sh --package-id com.mycompany.neondrop --package <dir>` is a dry run; add
   `--yes-modify-device` to push the `MelonLoader/` tree to `/sdcard/MelonLoader/<pkg>/` and `dotnet/` into
   `/data/data/<pkg>/` via `run-as`. It launches nothing it was not told to, pulls `Latest.log` and
   `Latest-Bootstrap.log`, takes meminfo snapshots, compares the pid before and after.
4. `tools/device/analyze-log.py LOGCAT --latest-log F --bootstrap-log F --json OUT` prints `RESULT=PASS|FAIL`.
   Required: `Invoking LoadStage1`, `Invoking LoadStage2`, `Applying Mono runtime patches`, `Installed thread checker`,
   `Initialized JNI`, the `LemonPerformance` mod category. Forbidden: native crash/tombstone, dlopen or alignment
   errors, GC warnings.

Tested only against a fake adb (`tools/device/test-device-tools.sh`, 135 checks). `adb exec-in` behaviour is untested.

## 4. Runtime safety

`Runtime/patches/REVIEW-0001.md` is the review of Lemon's signal-multiplexing patch. `Runtime/tests/signal-model/`
compiles verbatim extracts of the patched functions against stubs on host x86_64 (`make test`). It reproduces
H2 (raw handler installed before the wrapper), H3 (6 allocations and no frees per reload), H4 (SIG_IGN previous handler
crashes; one-arg handler is invoked through `sa_sigaction`), M3 (`g_assert` on a string literal is a no-op, giving a
NULL dereference) and M6 (later external handler discarded on reload). H4 with SIG_DFL did not crash (the signal is
dropped). **No runtime code was changed.** Fixes need a real-runtime test on a device first; the harness README
holds the test plan.

## 5. Pending on a physical device

Startup and page-size behaviour on 4 KB and 16 KB devices; ARMv7/legacy-ARM64 Capstone path on a real game binary; `run-as` copy of `dotnet/`;
GC stability under gameplay; the signal-handler hazards above on the real runtime; installer compatibility with the
10.0.16 layout.
