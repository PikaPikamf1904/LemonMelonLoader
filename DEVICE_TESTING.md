# Device testing with the NeonDrop fixture

## Tablet only (no computer)

`Output/NeonDrop-patched.apk` is a private test build made by `tools/apk/build-test-apk.sh` (NeonDrop, MIT, patched with
this repo's LemonLoader package; debuggable; signed with a throwaway certificate). Static checks passed
(`tools/apk/verify-apk.sh`). Confirmed on the tablet: framework resolution (run 1 fix) and the Mono start-up crash in
`coreclr_initialize` (run 2 fix; the third run got past it). The user has since reported that NeonDrop starts and is
playable on the tablet.

**Diagnostic mod (useful to run once on the tablet):** copy `LemonDiagnostics.dll` to
`Internal storage/MelonLoader/com.mycompany.neondrop/Mods/`, start the game, wait half a minute and send
`UserData/LemonDiagnostics/report.txt` (in the same folder as `Mods`). It holds no personal data. Remove the DLL afterwards.

0. **Updating from an earlier test APK:** uninstall the old NeonDrop first (each build is signed with a new throwaway
   certificate, so Android refuses to update over it). Builds from b18bd38 on made in one checkout share a certificate. Then, in the file manager, delete the folder
   `Internal storage/MelonLoader/com.mycompany.neondrop` so no files from the failed run are reused.
1. Check the file first: a file-manager "checksum/properties" feature or any SHA-256 app must show the same SHA-256 the
   build reported. A different hash means a different or damaged file; do not install it.
2. Allow installs from your file manager or browser (Settings, Apps, Special access, Install unknown apps), open the
   APK and install.
3. The app asks for storage and microphone permissions (the installer adds them). Grant them. The loader writes to
   `/sdcard/MelonLoader/`, so also open Settings, Apps, NeonDrop, Permissions and allow **All files access** if it is offered.
4. Launch NeonDrop. The first start copies about 100 MB of loader files and then **generates the Il2Cpp interop
   assemblies**. A text panel in the middle of the screen shows the stage, the elapsed time, the generator's current
   step and the last error. **Keep the app open and in front** until the panel disappears; the screen stays on by itself.
   Expect several minutes. If the clock on the panel stops counting, or it says "No progress for ...", wait 10 minutes,
   then photograph the screen. "MelonLoader failed to start; the game continues without mods" means the loader gave up
   and the game runs unmodified; send the logs. Later starts skip generation. Play for a minute, then close the app.
5. **If it closes or shows a black screen: launch it a second time** (and let it close again if it does). The second
   launch writes what Android recorded about the first crash. Nothing else needs to be done.
6. In the file manager open `Internal storage/MelonLoader/com.mycompany.neondrop/MelonLoader/` and send me every file
   from this list that exists (all are text, except the `.bin`, and hold no personal data):
   - `Latest-Bootstrap.log` and `Previous-Bootstrap.log`: native startup log of this launch and of the one before.
     Lines `[Checkpoint] ...` mark each native startup step, so the last checkpoint shows where a crash happened.
   - `startup-status.log` and `startup-status.previous.log`: a status line every 15 seconds during startup, and the state of
     every thread whenever a stage makes no progress for 30 seconds.
   - `native-crash.log` / `native-crash.previous.log`: written by the loader's own crash reporter at the moment of a
     native crash: signal, fault address, registers, last checkpoint and a backtrace with library offsets.
   - `previous-exit-info.txt`: Android's record of how the previous launches ended (Android 11+), e.g.
     `reason 5 CRASH_NATIVE, status 11 (SIGSEGV)` or `reason 1 EXIT_SELF`.
   - `previous-exit-trace.bin`: Android's crash report (tombstone) for the previous native crash (Android 12+).
   - `previous-logcat.txt`: the app's own system log lines, including the previous run's (Mono and libc messages).
   - `hostfxr-trace.log`: hostfxr's trace of the .NET host (framework resolution and runtime properties).
   - `Latest.log`: managed loader log (only exists if startup got that far).
   Good signs in `Latest-Bootstrap.log`, in order: `[Checkpoint] runtime delegate ready (libcoreclr.so loaded, Mono
   initialized)`, `[Checkpoint] invoking LoadStage2`, `[NativeHost] [NewEntryPoint] Initialize done in N ms`,
   `[Checkpoint] .NET runtime and MelonLoader initialized`, `[Hook] ... is a one-instruction branch thunk; hooking its
   target ...` (expected for `il2cpp_resolve_icall` and `il2cpp_runtime_invoke` on Unity 6), `[Checkpoint]
   il2cpp_runtime_invoke hook attached; ...`, `[Checkpoint] first il2cpp_runtime_invoke call reached the hook`,
   `[Checkpoint] PreStart: ...`, `[NativeHost] [NewEntryPoint]
   PreStart done in N ms`, `[Checkpoint] Start: ...`, `[Checkpoint] Start returned; waiting for the first Update`. The
   `[Thread]` lines say which thread each stage ran on. An `[ERROR] INTERNAL FAILURE: ...` line now ends the app at once
   (it used to leave a black screen); the line says why. In `Latest.log`: `Initialized JNI`, `JNI: using Bootstrap's
   global reference to com/unity3d/player/UnityPlayer`, the two `resolved by the AArch64 tail-call-aware finder` lines,
   and a warning that Unity base libraries for 6000.4.2 are unavailable (expected: nobody publishes them).
   `Latest.log` should have no `HarmonyException` and no `Failed to patch Il2CppInterop` line.
   After a crash, also send `native-crash.log`, `previous-exit-info.txt` and `previous-logcat.txt` from the same folder
   (written on the next launch). Also say what you saw on screen and the Android version.
   Launch options go into `LaunchOptions.txt` next to `Mods`, one per line (builds after b18bd38; earlier builds cannot read any
   on Android). `--melonloader.nostartupoverlay` and `--melonloader.nostartupwatchdog` turn the panel and the watchdog
   off, `--melonloader.nohosttrace` and `--melonloader.nocrashreport` turn the trace and the crash reporter
   off, and `--melonloader.legacyil2cpphookfinders` restores Il2CppInterop's original hook finders (not needed for
   normal testing).

The sections below need a computer with adb and are optional.

## Emulator without KVM

```
tools/device/emulator-setup.sh install && tools/device/emulator-setup.sh start && tools/device/emulator-setup.sh prepare
export ADB="$(tools/device/emulator-setup.sh adb)"
tools/device/emulator-scenario.sh all --apk Output/NeonDrop-patched.apk --mods Output/Package/<dir>/Examples --out Output/emulator
```
After `all`: `structs` (IL2CPP structs in hooks), `https` (bad certificates are refused), `quit` (the game closes, saves and opens again)
and `soak --minutes N`. The first two need `--fixtures`. `Compat/fixtures/build.sh` and then stage `compat --fixtures .build/fixtures-bin/mods` check what desktop mods
need: net6/x64 binaries, Harmony on game code, a library mod with a dependent mod, and refusal of mods for other games.

The scenario covers clean install, assembly generation, mod callbacks, touch, home/resume and cached relaunch; single stages can
be run alone. The setup script makes two byte edits to its local copies of the emulator and guest kernel (explained there).

An x86-64 container without `/dev/kvm` can still run an arm64 guest in software. What worked: Android Emulator 30.0.12,
system image `android-28;default;arm64-v8a`, `-accel off -gpu swiftshader_indirect -no-window -no-audio -no-snapshot
-memory 4096 -feature -VirtioInput,-MultiDisplay,GLESDynamicVersion` (the last one gives GLES 3.0, which NeonDrop needs).
The API 30 image does not boot this way. Practical points:
- One virtual CPU and a software GPU: boot takes 4 minutes, the game runs at about 3 frames per second, and nothing about speed
  carries over to a device. `-cores 4` has no effect without KVM, and passing `-smp` to QEMU crashes this emulator version.
- **Leave the host idle while the guest boots.** With less than a full core Android's watchdog kills `system_server`. After that
  restart `sdcard` cannot mount shared storage (`failed to sdcardfs_setup`), so installs fail and `settings` or `pm` hang. It looks like
  a very slow loader but the loader is not running. Remedy: `emulator-setup.sh stop`, `wipe`, `prepare`.
- **Status 2026-12-22: the guest no longer boots reliably here**, although it did earlier the same day with the same files. Four
  boots in a row ended in a watchdog restart, three of them wiped and with an idle host. `hold-watchdog.py` (started by `start`)
  attaches a debugger to `system_server`, which the watchdog respects; it held one boot for 20 minutes, and in the next one the
  connection never got an answer. A host with `/dev/kvm` or an arm64 host, or a tablet, is the better next step.
- Do not stop `audioserver` to save CPU time: the framework restarts, with the same result.
- After booting, wait for the load to drop, set `settings put global hide_error_dialogs 1`, `settings put system
  screen_off_timeout 2147483647` and `svc power stayon true`. A dialog on top takes the focus, and Unity then does not
  run its loop: startup stays at "first il2cpp_runtime_invoke call reached the hook".
- `input` needs about 25 seconds to start; use `input swipe X Y X Y 1500` so a press spans several frames.
- Not covered: Android 10+ storage rules, tagged pointers, 16 KB pages, vendor GPU drivers, real multi-core timing.

**Status: the script-based steps below have not been run on a physical device.** The scripts are tested against a fake adb only. Report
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

## 5b. Emulator loop (arm64 Android emulator only)

From a computer with adb and a running arm64-v8a emulator (an x86_64 image cannot run NeonDrop's arm64-only libraries):
```
tools/device/emulator-loop.sh --apk Output/NeonDrop-patched.apk --original .build/apk/fixture/NeonDrop.apk \
    --startup-timeout 3600 --idle 60 --taps 6 --yes-install-on-emulator
```
For each APK it uninstalls the package, installs it, grants storage access, launches it, waits, taps the screen and
swipes, and collects logcat, `dumpsys activity exit-info` and (patched) the loader's logs into
`emulator-run-<time>/`. `summary.txt` puts the first-failure lines of both runs side by side. It refuses any target
that is not an emulator (`ro.kernel.qemu`), and without `--yes-install-on-emulator` it only prints the plan. The patched
app passes only if it logs `first Update reached` within `--startup-timeout`: a hung black screen stays alive.

## 6. Triage

| Symptom | Likely cause / next step |
|---|---|
| `run-as: Package is not debuggable` | Installer did not set debuggable; repatch. |
| dlopen error mentioning page size or alignment | A `.so` is 4 KB-aligned; run `tools/verify-package.sh`. |
| Missing `Installed thread checker` | Wrong `libcoreclr.so` (stock runtime); check `dotnet/` in the app dir. |
| `DllNotFoundException: capstone` | Only for ARMv7 games or `CPP2IL_LEGACY_ARM64`; see the optional Capstone note in ANDROID_VALIDATION.md. |
| `Unable to find method ... AdaptivePerformance`, then a crash | The APK's `libunity.so` is not the game's own; `tools/apk/verify-apk.sh` reports it. |
| `JNI DETECTED ERROR ... DeleteGlobalRef` after `exit` | Secondary: something called `exit` on the Unity thread. Look for the first fault in `native-crash.log`. |
| Hang or crash during gameplay GC | Signal-handler hazards in `Runtime/patches/REVIEW-0001.md`; capture a tombstone and report. |

Please attach `results/neondrop/` (synthetic fixture only, no personal data) when reporting.
