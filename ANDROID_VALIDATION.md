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
Suites: `tools/test-package.sh` 21/21.

### Known gap: Capstone native library

Cpp2IL's `Gee.External.Capstone` needs a native `libcapstone`. The only Linux ARM64 copy in the tree is a glibc build
(needs `libc.so.6`), which cannot load on Android, so the packager now drops it (only `linux-bionic-arm64`, `linux`,
`unix`, `any` RIDs are kept). The first verification run caught this. Whether the on-device generator actually calls
Capstone is **not established**; if it does, an Android build of Capstone is required. Check this first on device.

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

## 3. Device testing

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

Startup and page-size behaviour on 4 KB and 16 KB devices; whether Capstone is needed; `run-as` copy of `dotnet/`;
GC stability under gameplay; the signal-handler hazards above on the real runtime; installer compatibility with the
10.0.16 layout.
