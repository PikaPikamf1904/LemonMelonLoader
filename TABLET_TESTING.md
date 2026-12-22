# NeonDrop tablet tests

Two private test builds of NeonDrop (MIT, Unity 6000.4.2f1) that differ only in the mod loader, with scripts that test and
compare them on an Android device. Do not publish the APKs.

| File | Loader | Known so far |
|---|---|---|
| `NeonDrop-baseline.apk` | `b260b8c` | last build before the optimizations; ran completely in an Android 9 emulator |
| `NeonDrop-optimized.apk` | latest | **never started on Android**; passed the tests on the development computer and the static APK checks |

Same game, .NET 10.0.16 runtime, native libraries of the game, permissions and signing key. `SHA256SUMS` lists every file.

## Needed

- arm64 Android device (minimum Android 9 tested, in an emulator only), 2 GB free storage, more than 50 % charge.
- Internet on the device for the first launch (Unity support files).
- Computer with Git Bash (part of Git for Windows), Linux or macOS, and a USB cable.
- Google's free "SDK Platform-Tools": unpack it here, so that `platform-tools/adb` (or `adb.exe`) lies next to this file.

**The tests replace NeonDrop and delete `Internal storage/MelonLoader/com.mycompany.neondrop`**: game progress, mods and settings
of NeonDrop are lost. Nothing else on the device is changed. No protection of Android or of an app is switched off.

## Run everything (about an hour)

1. On the device: Settings, About, tap "Build number" seven times; then Developer options, turn on USB debugging. Connect
   it, unlock it and accept the question. Some makers also have a switch "Install via USB"; turn it on.
2. Let it cool, fix the brightness, close other apps, and keep it unlocked.
3. In this folder, in Git Bash:
   ```
   ./run-tablet-tests.sh
   ```
4. Watch for lines that start with `>>>`: once you play for a minute, and once you press QUIT. Otherwise leave the device alone.
5. Send `tablet-results.tar.gz`. It holds NeonDrop's logs, screenshots of NeonDrop, and the model, Android version and storage/battery state.

One test again: `./run-tablet-tests.sh --only "quit"`. Tests other than `clean` need an earlier successful `clean`.
Tests without the benchmark: `--no-benchmark`. Longer stability run: `SOAK_MINUTES=30 ./run-tablet-tests.sh --only soak`.

## What is tested, and what passes

| Test | What happens | Passes when |
|---|---|---|
| `clean` | fresh install, first launch, assembly generation (minutes; a panel shows progress) | first frame reached, 50 or more assemblies, example mod runs, no crash file |
| `play` | you play for a minute | same process, picture changed, mod still called every frame |
| `resume` | home button, then back | same process, mod still called |
| `relaunch` | second launch | first frame reached without generating again |
| `repeat` | five more launches | all reach the first frame, no crash; the startup times of each part are printed |
| `compat` | diagnostic mod, a library mod with a dependent mod, a mod for another game | Harmony on game code works, one broken patch does not stop others, Windows calls fail cleanly, the foreign mod is refused |
| `structs` | mod that hooks game methods with structs | 8 probes OK (ARM64 calling convention, fields of injected classes) |
| `https` | mod that connects to local servers with bad certificates | the trusted one is accepted; untrusted, self-signed, expired, not yet valid, wrong host, damaged and client-only ones are refused |
| `quit` | you press QUIT | window closes within 3 minutes, settings saved, the game opens again. The process may stay: Android keeps closed apps |
| `soak` | 10 minutes with touches and home/back | same process, memory grows less than 100 MB after minute 2 |
| `benchmark` | both builds in turn: baseline, optimized, optimized, baseline, three counted launches each | both could be measured. It does not judge the numbers |

Look at the screenshots too: a script cannot tell a correct picture from a wrong one.

## Reading the benchmark

`results/benchmark/summary.md` shows medians and, in brackets, lowest to highest.
`first_update_s`: start command to the loader's first frame. `startup_cpu_s`: CPU time until then, all cores together. `peak_mb`: highest
memory up to then. `idle_mb`, `idle_cpu_percent`: after and during a minute in the menu (100 is one full core).
If the ranges of both builds overlap, the difference is not shown. Expected: a shorter cached launch, because it no longer asks a
web service or loads the generator. Not expected: a visible frame rate change. NeonDrop results say nothing about BTD6.

Frame times (optional): set `RecordSession = true` under `[LemonPerformance]` in `UserData/MelonPreferences.cfg`, play the same way for 3
minutes, twice or more per build, and run `python compare-sessions.py --before b1.csv b2.csv --after a1.csv a2.csv --skip 20` on
the files from `UserData/LemonPerformance/`.

## Without a computer

Uninstall an older NeonDrop, delete the folder named above, install `NeonDrop-optimized.apk` from the file manager, allow storage access (also "All
files access" if offered) and start it. Wait for the panel to disappear, play, press QUIT, start it again. If you like, copy
`mods/LemonDiagnostics.dll` into the folder's `Mods` and start once more. Then send the folder's `MelonLoader/*.log` files.

## If something goes wrong

| What you see | What to do |
|---|---|
| `unauthorized` or no device | unlock the device and accept the USB debugging question; try another cable or USB mode "File transfer" |
| `FAIL: install` | allow "Install via USB"; free storage; with a work profile, uninstall NeonDrop there as well |
| Black screen, or the panel says "No progress" | wait 10 minutes, photograph it, then `./export-logs.sh` |
| The game closes by itself | start it once more so that Android's crash record is saved, then `./export-logs.sh` |
| "the game continues without mods" | the loader gave up on purpose; `./export-logs.sh` |
| The optimized build fails | run `adb install -r NeonDrop-baseline.apk` and start it. If that works, the optimizations are at fault; say so |
| A test failed | keep going; send the archive anyway. Its `<test>.txt` holds the reason |

To narrow a problem down, create the text file `LaunchOptions.txt` in `MelonLoader/com.mycompany.neondrop/` (next to `Mods`) with one
option per line, for example `--melonloader.agfalwayscheck` (old startup check), `--melonloader.legacyframecallbacks` or
`--melonloader.legacyil2cpphookfinders`. Only the optimized build reads this file. Delete it afterwards.
