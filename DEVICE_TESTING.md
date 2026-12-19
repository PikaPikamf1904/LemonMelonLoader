# Device testing with the NeonDrop fixture

**Status: none of these steps has been run on a device.** The scripts are tested against a fake adb only. Report
results as PENDING until you have run them. Everything below is run by you, on your own device; the tools never
install or uninstall an APK and never clear app data.

Fixture: NeonDrop v1.0.0 (MIT, Unity 6000.4.2f1, IL2CPP, arm64-v8a, metadata v39, package `com.mycompany.neondrop`).
Do not use paid or third-party games for this.

## 0. Prerequisites

- An ARM64 Android device with USB debugging on, and `adb` on your PATH. A 16 KB-page device (Android 15+ with the
  16 KB developer option) is the target; a 4 KB device is still a useful first check.
- The package from `tools/package.sh` (see ANDROID_VALIDATION.md), unpacked, and `tools/verify-package.sh` passing.

## 1. Probe the device (read-only)

```
tools/device/device-probe.sh            # add -s SERIAL if several devices are attached
```
Expect `ARM64_OK`, plus the page size (4096 or 16384). Exit 2 means no adb or no device.

## 2. Fetch and verify the fixture

```
tools/fixtures/fetch-fixture.sh [OUT_DIR]      # default .build/fixtures/NeonDrop.apk
```
It checks the SHA-256 and that the APK holds arm64 libs and metadata v39. The release APK is not debuggable and
carries no LemonLoader code.

## 3. Patch the APK (outside this repo)

Use the LemonLoader installer (separate repository, not run here). Give it `installer-data/lemon-data.zip` from the
package (layout `MelonLoader/`, `dotnet/`, `native/`). The installer must make the app debuggable
(`android:debuggable="true"`), because `device-run.sh` copies the runtime with `run-as`. Its bundled data pack
references runtime 8.0.6; whether it accepts our 10.0.16 layout is **unverified**, so use our data zip.

Install the patched APK yourself (`adb install`), launch it once and close it.

## 4. Dry run, then real run

```
tools/device/device-run.sh --package-id com.mycompany.neondrop --pkg-dir <unpacked package dir>
tools/device/device-run.sh --package-id com.mycompany.neondrop --pkg-dir <unpacked package dir> \
    --seconds 60 --out results/neondrop --yes-modify-device
```
The first command only prints what it would do. The second pushes `MelonLoader/` to
`/sdcard/MelonLoader/com.mycompany.neondrop/` and `dotnet/` into `/data/data/com.mycompany.neondrop/` (via `run-as`),
runs the app for the given seconds, pulls `Latest.log` and `Latest-Bootstrap.log`, records meminfo and the pid
before and after, and runs the analyzer.

## 5. Read the result

`results/neondrop/` holds the logcat, both logs and a JSON report. Analyze again at any time:
```
tools/device/analyze-log.py logcat.txt --latest-log Latest.log --bootstrap-log Latest-Bootstrap.log --json out.json
```
`RESULT=PASS` requires: `Invoking LoadStage1`, `Invoking LoadStage2`, `Applying Mono runtime patches`,
`Installed thread checker`, `Initialized JNI`, the example mod's `LemonPerformance` category. `RESULT=FAIL` is raised for
native crashes (SIGSEGV/tombstone), dlopen or alignment errors, or GC warnings. `pidof-before.txt` and `pidof-after.txt` are recorded for you to compare (a different pid means the app restarted).

## 6. Triage

| Symptom | Likely cause / next step |
|---|---|
| `run-as: Package is not debuggable` | Installer did not set debuggable; repatch. |
| dlopen error mentioning page size or alignment | A `.so` is 4 KB-aligned; run `tools/verify-package.sh`. |
| Missing `Installed thread checker` | Wrong `libcoreclr.so` (stock runtime); check `dotnet/` in the app dir. |
| `DllNotFoundException: capstone` | Only for ARMv7 games or `CPP2IL_LEGACY_ARM64`; see the optional Capstone note in ANDROID_VALIDATION.md. |
| Hang or crash during gameplay GC | Signal-handler hazards in `Runtime/patches/REVIEW-0001.md`; capture a tombstone and report. |

Please attach `results/neondrop/` (synthetic fixture only, no personal data) when reporting.
