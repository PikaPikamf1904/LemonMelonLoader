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
