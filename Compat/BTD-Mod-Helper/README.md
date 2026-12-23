# BTD Mod Helper for LemonLoader (Android)

An adaptation of [BTD Mod Helper](https://github.com/gurrenm3/BTD-Mod-Helper) by gurrenm3, doombubbles and its
contributors, version 3.6.15 (commit `1ba9e4e`, for BTD6 58.2). **Everything in this folder is GPL-3.0**, like the
original (`LICENSE`); the rest of this repository is Apache-2.0. Only a patch is kept here, never upstream's code or any
game file, and the loader does not contain or depend on it. This is not an official release: do not report its problems
to the Mod Helper team.

**It has never run in BTD6.** It compiles against *desktop* BTD6 58.2 reference assemblies, and its game-independent parts
pass tests on a computer. See `BTD6_ANDROID.md` in the repository root for what is proven and what is not.

## Build

```
tools/build.sh Release     # once
Compat/BTD-Mod-Helper/build.sh --game-assemblies DIR [--source EXISTING_CLONE] [MOD_SOURCE_DIR...]
Compat/BTD-Mod-Helper/tests/run.sh --game-assemblies DIR
```

`DIR` is the `Il2CppAssemblies` folder that LemonLoader generated on your device from your own copy of the game. The
results are in `.build/btd6/port/game/Mods`. Keep generated assemblies private; they are derived from the game.

## What the patch changes

On desktop the behaviour is unchanged: every change checks `PlatformHelper.IsAndroid`, or replaces a Windows-only path
with an equivalent one.

| Area | Problem on Android | Change |
|---|---|---|
| File dialogs | `nfd.dll` is a Windows library | Not unpacked; the path setting is typed in |
| Opening links | Starts `cmd`/`explorer` | `Application.OpenURL` |
| Opening folders and files | No file manager can be started | Shows the path |
| Restart | Starts a new process | Asks the player to close and reopen the game |
| Backups, profile paths | `\` in paths created files next to the folder | `Path.Combine` |
| MP3 audio | Windows Media Foundation | Decoded by NLayer (MIT), merged into the DLL |
| FLAC, WMA, AAC, M4A | Windows Media Foundation | Refused with a message; use WAV, OGG or MP3 |
| Console | kernel32 calls | Skipped |
| Steam patches | The Android game has no Steam library | Missing Steam types are tolerated |
| Hotkeys, including those of other mods | There is no keyboard | "Hotkeys" in the in-game start menu: a Press and a Hold button for each. The start button is twice as large |
| Self-update | Would replace this port with the Windows build | Turned off, and refused if chosen by hand |

The checks against modified multiplayer clients, the banned-mods list and the banned-modders list are upstream's and
untouched.

## Not supported

| Feature | Root cause |
|---|---|
| Keys that a mod reads directly instead of through `ModSettingHotkey` | They read a keyboard. A connected keyboard is untested |
| Right-click menus, dragging Mod Helper windows by mouse | They read mouse buttons. Unity turns touches into mouse input, but whether a two-finger touch works as a right click here is untested |
| Quick Edit | Opens a desktop text editor; the text comes back unchanged, with a warning |
| Creating and building mods in the game | Needs the .NET SDK and an IDE |
| Embedded Steam browser | Steam is not part of the Android game |
