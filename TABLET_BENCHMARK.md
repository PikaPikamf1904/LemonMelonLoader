# Benchmark on a physical tablet

Emulator timings say nothing about a tablet. This procedure measures two builds of the NeonDrop test app on the tablet
itself. **It has not been run on a tablet yet**; the script is tested with a fake adb only.

| File | Build | SHA-256 |
|---|---|---|
| `NeonDrop-before-834a9cb.apk` | checkpoint before this round of optimizations | `962df472a20e46bfd241e7281df6b48a43347016fc7b0c284968ad72b2c69afe` |
| `NeonDrop-after-b18bd38.apk` | current loader | `873bf47e9f72baf26ce35157c0f8be04ec21b2d6de2e1886413debc579068991` |

Same game, same .NET runtime, same signature; only the loader differs. Both are private test builds: do not publish them.

**The "after" build has not run on Android yet** (state of 2026-12-22): it passed the tests on the development computer and
the static APK checks only. If it fails to start, that is a result too: send the logs listed in DEVICE_TESTING.md, step 6.

## Part 1: launch time, memory and CPU (computer with adb, about 20 minutes)

1. On the computer: Git (for Git Bash on Windows) and Google's free "SDK Platform-Tools" (`adb`).
2. On the tablet: turn on USB debugging, connect it, accept the question. `adb devices` must list it as `device`.
3. **Once:** uninstall a NeonDrop from an earlier test build, because it has another signature. This deletes the game's own
   progress. Files in `Internal storage/MelonLoader/com.mycompany.neondrop` stay.
4. Charge to at least 50 %, unplug other chargers, close other apps, fixed brightness, let the tablet cool for 10 minutes.
   Keep the screen on and unlocked during the run.
5. In Git Bash, in the folder with the files:
   ```
   ./compare-apks.sh --before NeonDrop-before-834a9cb.apk --after NeonDrop-after-b18bd38.apk --out results
   ```
   With several devices connected add `-s SERIAL`. If `adb` is not on the PATH: `ADB=/c/path/to/adb.exe ./compare-apks.sh ...`

The first launch generates assemblies and takes several minutes; it is not counted. Then the script alternates the builds
(before, after, after, before), three counted launches each time with a minute in the menu, and prints a table:

| Column | Meaning |
|---|---|
| `first_update_s` | from the start command to the loader's first frame |
| `startup_cpu_s` | CPU time the app used up to then, all cores together |
| `peak_mb`, `idle_mb` | highest memory (RSS) up to the first frame, and memory after the minute in the menu |
| `idle_cpu_percent` | CPU use during that minute; 100 is one full core |

The ranges show the spread. If the ranges of before and after overlap, treat the difference as not shown and use more
`--rounds`. The script changes only the NeonDrop app, its permission for shared storage, and the loader's own program files.

## Part 2: frame times (works without a computer)

1. Copy `PerformanceMonitorMod.dll` and `MelonLoader.Performance.dll` (the package's `Examples/`) to
   `Internal storage/MelonLoader/com.mycompany.neondrop/Mods/` and start the game once.
2. In `UserData/MelonPreferences.cfg` next to `Mods`, under `[LemonPerformance]`, set `RecordSession = true` and
   `SessionLabel = "before"` (or `"after"`), then start the game again.
3. Play the same way for 3 minutes, close the game, and repeat at least twice per build, alternating the builds.
   Before Part 2, switch builds with Part 1's script, or uninstall and delete the `MelonLoader` folder of the app.
4. Compare the files from `UserData/LemonPerformance/`:
   `python compare-sessions.py --before b1.csv b2.csv --after a1.csv a2.csv --skip 20`

NeonDrop with one mod does little per frame, so expect no visible frame rate change; this part checks for a regression.

## What to send back

`results/` as a whole (logs hold no personal data), the session files, and the tablet model. Do not read BTD6 numbers
into any of this: BTD6 has not been run.
