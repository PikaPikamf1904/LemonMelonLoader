# Mod Helper audit for Android

Mod Helper 3.6.15, GPL-3.0. Read from source and checked by compiling and by `tests/`. **Nothing was measured in BTD6.**
Impact is therefore a judgement from what the code does and how often it is called. Effort: S under an hour, M a day, L more.

## Findings, most important first

| # | Finding | Severity | Performance impact | Confidence | Effort | State |
|---|---|---|---|---|---|---|
| 1 | Mod Helper hooks game methods for every mod callback, even when no installed mod uses it. The hot ones run per projectile, shot, bloon and cash pickup, and each call crosses from native to managed code and wraps its arguments | High | High in late rounds, if BTD6 behaves as the code suggests | High that the calls happen, unknown share of frame time | M | Fixed: 29 patches install only if a mod overrides their callback |
| 2 | On ARM64, hooks on methods that take or return structs with references received wrong values | High | none | High (source) | M | Fixed in the loader, `External/patches/Il2CppInterop` |
| 3 | Windows-only parts: native dialogs, self-updater, mp3/flac, console, Steam | High (exceptions at startup) | Low | High | M | Guarded on Android |
| 4 | Each custom tower's hotkey was looked up three times per frame | Low | Medium with many custom towers | High | S | Fixed: once |
| 5 | Key names were split and parsed as an enum on every use | Low | Low, allocates | High | S | Fixed: cached |
| 6 | `ModWindow.Update` built LINQ queries and an immutable list every frame | Low | Low, allocates | High | S | Fixed: plain loops |
| 7 | Downloads an XML documentation file that only a desktop code editor uses | Low | Startup network traffic | High | S | Fixed: skipped on Android |
| 8 | `BloonModel_HasTag` turns a string from native to managed on every call | Low | Medium, called often | Medium | M | Left: the "All" tag needs it |
| 9 | `RoundSetChanger.OnUpdate` reads the menu name each frame, in menus only | Low | Low | High | S | Left: no effect during play |
| 10 | Hotkeys and right-click have no touch replacement | Medium | none | High | L | **Hotkeys fixed**: a "Hotkeys" window in the start menu has a Press and a Hold button for each; key logic tested, layout not. Right-click open |
| 11 | The mod browser's downloads | Unknown | Startup network traffic | Low | M | Reviewed: folders and names are right for Android. It offers mods built for desktop MelonLoader 0.7 without a check against this loader (0.6.6), and, as upstream, does not check the HTTP status. Build mods from source until released ones are tested |

Finding 1 matters only if no installed mod uses the callback. None of the 12 test mods uses the weapon, projectile, bloon
creation, attack, cash or pointer callbacks. A mod registered later gets the skipped patches at that moment.

## Dead code

| Candidate | Evidence | Decision |
|---|---|---|
| `SessionData.DestroyedBloons` | Never filled | Kept: public, a mod may read it |
| `Bloon_Initialize` prefix | Does nothing | Kept: only installed when needed now |
| `GameModel_GetBloon` postfix | Empty on purpose, so the patch shows errors | Kept |
| Updater, dialogs, Steam, console, mp3/flac | Unreachable on Android | Kept in the source so the patch stays small and Windows still works |

No public or reflection-visible member was removed: published mods are compiled against them, and a missing member only shows
up when that code runs. What was removed is work, not code.
