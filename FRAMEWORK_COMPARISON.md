# Comparison with other Unity modding frameworks

Read from source on 2026-12-22, at the commits below. Nothing here was run except this repository's loader, so statements
about the others describe their code, not measured behavior. No code was copied.

| Project | Commit | Licence | Use to us |
|---|---|---|---|
| All-Of-Us-Mods/FusionCore, and its Il2CppInterop fork | bf4c69d, 0c18e38 | GPL-3.0, LGPL-3.0 | Closest relative: IL2CPP on ARM64 Android. Source of the most useful findings |
| NextBep/BepInEx.Android | 9d35aae | LGPL-2.1 | Generation cache design |
| NextBep/BepInEx.Android.Launcher | 414c9de | **none** | Ideas about features only. Without a licence its code may not be reused |
| MetaSekaiLab/UnityExplorer-Android | 5253c8e | GPL-3.0 | None: no Android or touch code found in the repository, UniverseLib is an empty submodule |
| BepInEx/BepInEx, and Il2CppInterop | 54792c7, 0d422e3 | LGPL-2.1, LGPL-3.0 | Upstream reference |
| gurrenm3/BTD-Mod-Helper | see `Compat/BTD-Mod-Helper` | GPL-3.0 | Ported as a separate patch |

## Area by area

| Area | Others | This loader | Decision |
|---|---|---|---|
| Runtime hosting | FusionCore hosts CoreCLR .NET 10 with precompiled code turned off | Patched Mono .NET 10.0.16, shares signals with Unity, 16 KB pages | Keep. Ours runs the test game; changing runtimes would discard that evidence for no shown gain |
| MonoMod and Harmony | FusionCore's fork adds an assembly bridge for X8 struct returns | Struct types are generated so the JIT applies the ARM64 rules itself | **Fixed here** in our own way, see below |
| Injected classes | FusionCore marks classes with references, aligns fields, uses the write barrier | Upstream behavior: none of the three | **Fixed here** after confirming each in the IL2CPP and Il2CppInterop source. The finding is theirs |
| Assembly loading, mod lifecycle | BepInEx: chainloader with declared dependencies | MelonLoader: assembly names plus `MelonGame` checks | Keep. BTD6 mods are written for MelonLoader |
| Startup and caching | NextBep hashes game library, base libraries, rename map and generator versions | Only the game library was compared, after loading the generator and asking a web service | **Improved**: `GenerationStamp` covers library, generator, loader, Unity version and the generated files, before any of that is loaded |
| Native memory | NextBep turns `ScanMethodRefs` off on Android | On | Keep. It fills the caller database that mods query |
| Threads | FusionCore attaches threads as needed | Attaches Unity's thread; hook finders fixed for ARM64 | Keep |
| Crash diagnostics | FusionCore reads Android's exit history and Java exceptions | Exit history, native signal reports, logcat and a startup watchdog | Already covered |
| Mod configuration, touch interface | Launcher has a config editor and log viewer outside the game | Preference files; Mod Helper has in-game settings | Useful later, after core stability |
| Isolation | FusionCore hooks Android's package and activity managers to run games in a container | Patches the user's own installed copy | Rejected. More fragile, and it hides from the game which app it runs in |
| Unity 6 | Upstream #296 and #301 repair the hook finder | `Arm64HookTargets` replaces that finder on ARM64 | Not needed. Unity 6000.5 changes class layouts (#298): future work |

## Bugs confirmed through this comparison

Il2CppInterop assumes the 64-bit Windows calling convention. On ARM64 that is wrong for structs with references:

- Up to 16 bytes, a struct travels in registers. Il2CppInterop passed an address.
- Larger results return through register X8. Il2CppInterop added a hidden first parameter, shifting all others.
- Injected classes never told IL2CPP that they hold references, so its garbage collector could free objects still in use.
- Some fields could be unaligned, and array and field writes skipped the write barrier that incremental collection needs.

In NeonDrop 8,097 generated method signatures return or take such structs (some do both, counted twice), of 138,605. In the
desktop BTD6 58.2 references it is 23,595 of 388,845. Those methods only fail when a mod hooks them.
Fix: `External/patches/Il2CppInterop`. Tests: `NativeStructTests` on the host, `emulator-scenario.sh structs` on Android.
