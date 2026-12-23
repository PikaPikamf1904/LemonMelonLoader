# NeonDrop smoke test

Shows in a few minutes whether the mod loader works on your Android device, and whether the things desktop mods and BTD Mod
Helper depend on work there. This build has **never run on Android**; it passed only the tests on the development computer. Do not publish the APK.

**It replaces NeonDrop and deletes `Internal storage/MelonLoader/com.mycompany.neondrop`** (NeonDrop's progress, mods and
settings). Nothing else on the device is changed.

## With a computer

Needed: 64-bit ARM device, Android 9 or later, 2 GB free, internet on the device, USB cable, Git for Windows (or Linux/macOS).

1. Unpack this folder. Unpack Google's free "SDK Platform-Tools" into it, so that `platform-tools/adb.exe` exists.
2. Device: Settings, About, tap "Build number" seven times; Developer options, turn on USB debugging. Connect it, unlock it, accept the question.
3. Double-click `smoke-test.cmd` (Linux/macOS: `./smoke-test.sh`) and type `yes`.
4. Keep the device unlocked. When a line starts with `>>>`, press PLAY and play for 30 seconds. The script then leaves the game and returns to it by itself.
5. Send `smoke-results.tar.gz`, also when everything passed. It holds NeonDrop's logs, screenshots of the device's screen during the test, and the device model.

The first launch prepares the game for mods; a panel shows its progress. How long that takes on a real device is not known yet;
the script waits up to 15 minutes. If a test mod crashes the game, the script names it, removes it and goes on.

## Without a computer

1. Uninstall NeonDrop and delete the folder named above. Create `MelonLoader/com.mycompany.neondrop/Mods` in the internal storage and copy the files from `mods` into it.
2. Install `NeonDrop.apk`, open it and allow storage access ("All files access" if asked).
3. Wait until the panel is gone, play for 30 seconds, close the game, open it again.
4. Send all `.log` files from `MelonLoader/com.mycompany.neondrop/MelonLoader`.

If the game closes by itself, open it once more before you copy the logs: Android's crash record is saved then.

## TROUBLE

| What you see | What to do |
|---|---|
| no device, or `unauthorized` | unlock the device and accept the USB debugging question; try another cable |
| `FAIL: install` | in Developer options, allow "Install via USB"; free storage |
| black screen for more than 15 minutes | photograph it; the script stops and collects the logs |

`./export-logs.sh` collects the logs again at any time.
