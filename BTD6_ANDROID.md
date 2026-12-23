# BTD6 mods on Android

**No mod and no part of this loader has been run in BTD6 on Android.** No legitimately acquired Android build was
available here, and none was looked for. This page keeps apart what is proven, where, and what is only expected.

## Evidence levels

| Level | What it shows | What it does not show |
|---|---|---|
| Compiles | The mod's source fits this loader and a *desktop* BTD6 58.2 reference set | That the Android game has the same classes |
| Scanned | No call in the built DLL is known to fail on Android (`tools/mod-compat`), with the same reference set | That the mod behaves correctly |
| Emulator | It ran on Android 9 arm64 in NeonDrop (MIT test game, Unity 6000.4, IL2CPP) | Anything about BTD6, or about speed on a device |
| Tablet | The user reports NeonDrop gameplay on a physical tablet | The mods below; no logs were part of the report |
| BTD6 | **Nothing has reached this level** | |

The desktop reference set is `doombubbles/btd6-ci-dependencies`: method-less assemblies that the Mod Helper's main
developer publishes so mods can be compiled in CI. It has no licence file, so it is neither copied nor redistributed here.

## Compatibility matrix

Mod Helper 3.6.15 and the current source of 12 public GPL-3.0 mods by doombubbles, 2026-12-22. "Patches" are Harmony patch
classes; every one found its target in the desktop references. "LIKELY" and "PARTIAL" are the scanner's words.

| Kind | Mod (commit) | Compiles | Scan | Patches | Emulator | Expected limits on Android |
|---|---|---|---|---|---|---|
| Diagnostics | LemonDiagnostics (this repo) | yes | PARTIAL, on purpose | 2, applied by hand | pending | none; it calls Windows functions to test that they fail cleanly |
| Performance | PerformanceMonitorMod (this repo) | yes | LIKELY | 0 | pending | settings the game stripped are reported and skipped |
| Library mod + dependent mod | `Compat/fixtures` (this repo) | yes | as intended | 2, one broken on purpose | pending | none |
| Library | BTD Mod Helper 3.6.15 + `android.patch` | yes | PARTIAL | 157 | not possible without BTD6 | see `Compat/BTD-Mod-Helper/README.md` |
| New tower | CardMonkey (de44a64) | yes | LIKELY | 0 | no | |
| New upgrades | UltimateCrosspathing (ff0f451) | yes | LIKELY | 7 | no | |
| New upgrades | PathsPlusPlus (3f627e7) | yes | LIKELY | 37 | no | its shortcuts are in the Hotkeys window |
| Gameplay change | AbilityChoice (62d6d44) | yes | LIKELY | 70 | no | abilities are switched by right-clicking an upgrade, so this may not be reachable by touch |
| Shop | BuffsInShop (9fc63b6) | yes | LIKELY | 8 | no | |
| Quality of life | FasterForward (41d1b98) | yes | LIKELY | 1 | no | speed keys are in the Hotkeys window |
| Quality of life | BetterAutoStart (9ab0883) | yes | LIKELY | 3 | no | |
| Quality of life | RetryAnywhere (d6d4a1b) | yes | LIKELY | 4 | no | |
| Quality of life | UsefulUtilities (505430f) | yes | LIKELY | 57 | no | `ModSettingHotkey` features through the Hotkeys window; those that read Shift, Ctrl or right-click directly still need a keyboard or mouse |
| Quality of life | TimeMachine (c94a939) | yes | PARTIAL | 13 | no | "open folder" button cannot start a program |
| Quality of life | CopyPasteTowers (2a29416) | yes | LIKELY | 4 | no | through the Hotkeys window |
| Quality of life | AutoNudge (ea4bf6e) | yes | LIKELY | 0 | no | through the Hotkeys window |

Mods that unlock purchases, edit profiles or give currency are out of scope and stay on Mod Helper's own ban list.

## What does not work, and why

| Unsupported | Root cause |
|---|---|
| Steam features (embedded browser, Steam patches) | The Android game contains no Steam library |
| Right-click, and keys that a mod reads directly | Mod Helper's own hotkeys (`ModSettingHotkey`) have on-screen buttons in the port; its looks and size are untested. Other keys and the second mouse button have no replacement. Whether a two-finger touch counts as a right click is untested |
| Windows libraries inside mods, kernel32/user32 calls, registry, WinForms, `System.Drawing` | No such library or API on Android. The call throws `DllNotFoundException` or `PlatformNotSupportedException`; the game keeps running if the mod catches it |
| Starting programs, opening folders | Android apps cannot start other programs this way |
| `\` in paths | An ordinary character on Android, so files get odd names in the wrong folder |
| `Environment.GetCommandLineArgs()` | Empty in the emulator; the loader's launch options come from `LaunchOptions.txt` next to `Mods`, one per line |
| `OperatingSystem.IsAndroid()` | False in this .NET build. Use `MelonUtils.CurrentPlatform` |
| Classes the Android build stripped or lacks | Unknown until assemblies are generated from the Android game |

## Open questions that need BTD6 itself

1. Does the loader start in it (Unity version, any protection)? Mod Helper's `messages.json` implies that desktop 58.2 uses Unity
   6000.0.58 or later. Generation was tried with Unity 2021.3, 6000.3 and 6000.4, the running loader only with 6000.4. If a protection stops it, the work ends there; it
   will not be worked around.
2. Does assembly generation fit in a device's memory? Measured on a computer: 1.0 GB for 85,000 methods, 1.9 GB for 139,000 and
   166,000. The desktop references of BTD6 have 389,000 in 34 of its assemblies, so several GB is a reasonable guess, and
   Android may close the game for it. `tools/pregenerate/run.sh` does this step on a computer instead.
3. Which classes differ from desktop? `tools/mod-compat/run.sh --refs <generated Il2CppAssemblies> Btd6ModHelper.dll <mods>`
   answers this in seconds.

## Testing it, when an authorized environment exists

**The short way:** `tools/install/build.sh PACKAGE` makes a folder with `install.cmd`. It prepares the game on the computer, checks the
mods against it, installs, starts, and saves the logs after a crash. If the game does not start, it tries Mod Helper alone,
then no mods, so that one run shows which of them is the cause. The steps below are the same by hand.

You need a copy of the game you are allowed to test, and a device or profile that is **not signed in to your main
account**. A modified game may break its terms of service, and the account in use can be flagged; ask Ninja Kiwi if unsure.

1. Back up anything you care about; use a profile without real progress, and stay out of co-op, races, bosses and events.
2. Start with `LemonDiagnostics.dll` alone. Its report is `UserData/LemonDiagnostics/report.txt`; every probe should be OK.
3. Take the assemblies from `tools/pregenerate/run.sh` (possible before the first start) or from the device. Scan with it, then build the port with
   `Compat/BTD-Mod-Helper/build.sh --game-assemblies`.
4. Add Mod Helper alone, then CardMonkey, then one mod at a time.

## Late-game performance (rounds 200-500)

**No improvement in BTD6 has been measured or is claimed.** What exists is the means to measure one:

- `PerformanceMonitorMod` logs frame times, garbage collection, CPU, memory and heat. All settings are off by default.
  `RecordSession = true` saves every frame time to `UserData/LemonPerformance/`.
- `tools/perf/compare-sessions.py --before A1.csv A2.csv --after B1.csv B2.csv` compares recordings and says "no measurable
  difference" unless the 95% interval excludes zero.
- `RenderScale`, `AntiAliasing` and `TargetFrameRate` lower graphics work without touching game rules.
- The spatial grid, pools and schedulers in `MelonLoader.Performance` have only been measured in simulations
  (`BENCHMARKS.md`). Whether they help depends on what BTD6 spends its time on, which needs a recording first.

Method: same map, same towers, same round, same device, starting cool; three recordings each, alternating before and after.
