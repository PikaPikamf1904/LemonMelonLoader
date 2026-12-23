using System.IO.Compression;

// The connected Android device, through Google's adb.
class Device(string app, string game, bool yes)
{
    string _adb = "", _serial = "";
    readonly string _folder = $"/sdcard/MelonLoader/{game}";
    readonly double _pace = double.TryParse(Environment.GetEnvironmentVariable("INSTALLER_TEST_PACE"), out double p) ? p : 1; // tests do not wait

    void Wait(double seconds) => Thread.Sleep(TimeSpan.FromSeconds(seconds * _pace));
    int Adb(IEnumerable<string> arguments, out string text, int seconds = 1800) => Command.Run(_adb, new[] { "-s", _serial }.Concat(arguments), out text, seconds);
    string Shell(string command) { Adb(["shell", command], out string text, 60); return text.Trim(); }
    bool Connected => Adb(["get-state"], out string state, 20) == 0 && state.Contains("device");

    public bool Installed => Shell($"pm path {game}").Contains("package:");
    // Only a debuggable app allows this; the patcher makes the game debuggable, the original is not.
    public bool IsOurs => Shell($"run-as {game} echo yes").EndsWith("yes", StringComparison.Ordinal);

    public void Connect()
    {
        FindAdb();
        // Started without redirected output: on Windows its server would keep the pipe open and the installer would wait forever.
        var start = new System.Diagnostics.ProcessStartInfo(_adb) { UseShellExecute = false }; start.ArgumentList.Add("start-server");
        using (var server = System.Diagnostics.Process.Start(start)!) server.WaitForExit(30000);
        for (bool told = false; ; told = true)
        {
            Command.Run(_adb, ["devices"], out string list, 30);
            var lines = list.Split('\n').Select(l => l.Split('\t', StringSplitOptions.TrimEntries)).Where(l => l.Length == 2).ToArray();
            if (lines.Count(l => l[1] == "device") == 1) { _serial = lines.Single(l => l[1] == "device")[0]; break; }
            if (lines.Count(l => l[1] == "device") > 1) throw new Stop("more than one device is connected. Leave only one.");
            if (!told) Out.Line(lines.Any(l => l[1] == "unauthorized") ? "Unlock the device and allow USB debugging for this computer..." : "Connect the device by USB and turn on USB debugging (see README.txt). Waiting...");
            if (yes) throw new Stop("no device is connected.");
            Wait(3);
        }
        if (!Shell("getprop ro.product.cpu.abilist").Contains("arm64-v8a")) throw new Stop("the device has no 64-bit ARM processor.");
        if (int.TryParse(Shell("getprop ro.build.version.sdk"), out int api) && api < 28) throw new Stop("Android 9 or later is needed.");
        if (Shell("getconf PAGE_SIZE") is var page && page.Length > 0 && page != "4096" && int.TryParse(page, out _)) Out.Line($"Note: this device uses memory pages of {page} bytes; the loader was only made for this, never run on it.");
    }

    void FindAdb()
    {
        string file = OperatingSystem.IsWindows() ? "adb.exe" : "adb", own = Path.Combine(app, "platform-tools", file);
        var places = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(p => p.Length > 0).Select(p => Path.Combine(p, file))
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk", "platform-tools", file));
        _adb = Environment.GetEnvironmentVariable("ADB") is { Length: > 0 } given ? given : File.Exists(own) ? own : places.FirstOrDefault(File.Exists) ?? "";
        if (_adb.Length > 0) return;
        if (!OperatingSystem.IsWindows()) throw new Stop("adb was not found. Install Google's Android SDK Platform-Tools.");
        if (!Out.Ask("Google's adb is needed to reach the device. Download it (about 8 MB) from dl.google.com? Its terms: https://developer.android.com/studio/terms", yes)) throw new Stop("nothing was changed.");
        string zip = Path.Combine(app, "platform-tools.zip");
        using (var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            try { File.WriteAllBytes(zip, client.GetByteArrayAsync("https://dl.google.com/android/repository/platform-tools-latest-windows.zip").GetAwaiter().GetResult()); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { throw new Stop("adb could not be downloaded: " + e.Message); }
        ZipFile.ExtractToDirectory(zip, app, true);
        File.Delete(zip);
        _adb = own;
    }

    public string[] PullGame(string folder)
    {
        Out.Line("Copying the game from the device...");
        foreach (string line in Shell($"pm path {game}").Split('\n').Where(l => l.StartsWith("package:", StringComparison.Ordinal)))
        {
            string path = line["package:".Length..].Trim();
            string target = Path.Combine(folder, path[(path.LastIndexOf('/') + 1)..]);
            if (Adb(["pull", path, target], out string text) == 0) continue;
            foreach (string part in Directory.GetFiles(folder, "*.apk")) File.Delete(part); // half a game must not be used by the next run
            throw new Stop("the game could not be copied: " + text.Trim());
        }
        return Directory.GetFiles(folder, "*.apk");
    }

    // The original has another signature. Android does not let a modified copy replace it.
    public void RemoveOriginal()
    {
        if (!Installed || IsOurs) return;
        for (int i = 0; i < 100 && Installed && !IsOurs; i++)
        {
            Out.Line("""

                The original game is installed on the device. Android does not allow it and the modded copy side by side.
                Uninstalling the original DELETES its progress on this device. Make sure you can do without it, then
                uninstall it on the device yourself. This installer will not do it for you.
                """);
            if (yes) throw new Stop("the original game is still installed.");
            Console.Write("Press Enter when it is uninstalled, or type stop: ");
            if (Console.ReadLine() is null or "stop") throw new Stop("nothing on the device was changed. The next run continues from here.");
        }
    }

    public void Install(string[] apks)
    {
        if (Adb([apks.Length == 1 ? "install" : "install-multiple", "-r", .. apks], out string text) != 0 || !text.Contains("Success"))
        {
            Out.Note(text);
            throw new Stop(text switch
            {
                _ when text.Contains("UPDATE_INCOMPATIBLE") => "a copy of the game with another signature is installed. Uninstalling it deletes its progress on this device; do it yourself if that is all right, then start again.",
                _ when text.Contains("INSUFFICIENT_STORAGE") => "the device has too little free storage.",
                _ when text.Contains("USER_RESTRICTED") => "the device refused. Unlock it, allow \"Install via USB\" in Developer options, and start again.",
                _ when text.Contains("VERSION_DOWNGRADE") => "the device has a newer version of the game than the folder \"game\".",
                _ => "Android refused the game: " + text.Trim(),
            });
        }
        // What the loader would ask for at its first start. "All files access" exists on Android 11 and later.
        Shell($"pm grant {game} android.permission.READ_EXTERNAL_STORAGE; pm grant {game} android.permission.WRITE_EXTERNAL_STORAGE; appops set {game} MANAGE_EXTERNAL_STORAGE allow");
    }

    public void Copy(string assemblies, string[] mods)
    {
        Out.Line($"Copying the prepared files and {mods.Length} mods...");
        Shell($"am force-stop {game}; mkdir -p {_folder}/Mods; rm -rf {_folder}/MelonLoader/Il2CppAssemblies");
        if (Adb(["push", assemblies, _folder + "/"], out string text) != 0) throw new Stop("copying to the device failed: " + text.Trim());
        foreach (string mod in mods)
            if (Adb(["push", mod, _folder + "/Mods/"], out text) != 0) throw new Stop($"copying {Path.GetFileName(mod)} failed: " + text.Trim());
    }

    // Starts the game. If it does not get through its start, the logs are saved and it is tried with fewer mods, so that
    // the logs show whether a mod, Mod Helper or the loader is the cause, and the game is left in a state that starts.
    public int Play(string home, string[] mods)
    {
        var names = mods.Select(m => Path.GetFileName(m)!).ToArray();
        const string helper = "Btd6ModHelper.dll";
        var stages = new List<(string Name, string[] Keep)> { ($"{names.Length} mods", names) };
        if (names.Contains(helper) && names.Length > 1) stages.Add(("Mod Helper only", [helper]));
        if (names.Length > 0) stages.Add(("no mods", []));
        string? zip = null;
        foreach (var (name, keep) in stages)
        {
            if (keep != names)
            {
                Out.Line($"Trying again with {name}...");
                Shell($"mkdir -p {_folder}/Mods-disabled; " + string.Join("; ", names.Except(keep).Select(n => $"mv -f \"{_folder}/Mods/{n}\" {_folder}/Mods-disabled/")));
            }
            string? problem = Start();
            if (problem == null)
            {
                if (zip == null) Out.Line("\nThe game is running with its mods. The first start can still take a while to reach the menu.");
                else Out.Line($"\nThe game starts with {name}, but not with more. The other mods are in {_folder}/Mods-disabled on the device.\nSend {Path.GetFileName(zip)}.");
                return Watch(home, zip == null ? 0 : 1);
            }
            Out.Line($"The game {problem} with {name}.");
            zip = SaveLogs(home, "crash");
            if (!Connected) throw new Stop("the device is no longer connected.");
        }
        Out.Line($"\nThe game does not start with the loader. Send the crash files from this folder.");
        return 1;
    }

    bool Running => Shell($"pidof {game}").Length > 0;
    bool Has(string text) => Shell($"grep -cF '{text}' {_folder}/MelonLoader/Latest.log") is var n && int.TryParse(n, out int count) && count > 0;

    string? Start()
    {
        Out.Line("Starting the game. Leave the device unlocked...");
        Shell($"am force-stop {game}; rm -f {_folder}/MelonLoader/Latest.log; monkey -p {game} -c android.intent.category.LAUNCHER 1");
        Wait(10);
        for (int seconds = 0; seconds < 900; seconds += 5)
        {
            if (Has("first Update reached")) { Wait(15); return Running || !Connected ? null : "closed by itself right after its start"; }
            if (!Running) return Connected ? "closed by itself during its start" : throw new Stop("the device was disconnected.");
            if (seconds % 60 == 55) Out.Line($"  still starting ({seconds + 5} s)");
            Wait(5);
        }
        return "did not start within 15 minutes";
    }

    int Watch(string home, int code)
    {
        if (yes) return code;
        Out.Line("Leave this window open while you play: if the game crashes, its logs are saved here. You can also close it now.");
        while (Running) Wait(5);
        if (!Connected) { Out.Line("The device was disconnected. After a crash, run export-logs."); return code; }
        if (Shell($"ls {_folder}/MelonLoader/native-crash.log").Contains("No such") && !Crashed()) { Out.Line("The game was closed."); return code; }
        Out.Line("The game crashed.");
        SaveLogs(home, "crash");
        return 1;
    }

    // The newest exit record; reasons 4 to 7: crash, native crash, not responding, failed start.
    bool Crashed() => System.Text.RegularExpressions.Regex.Match(Shell($"dumpsys activity exit-info {game}"), @"reason=(\d+)") is { Success: true } m && m.Groups[1].Value is "4" or "5" or "6" or "7";

    // Copies only this game's logs. The full system log can name other apps and accounts.
    public string SaveLogs(string home, string kind)
    {
        string name = $"{kind}-{DateTime.Now:yyyyMMdd-HHmmss}", folder = Path.Combine(home, "work", name);
        Directory.CreateDirectory(folder);
        foreach (string file in new[] { "Latest.log", "Latest-Bootstrap.log", "Previous-Bootstrap.log", "startup-status.log", "startup-status.previous.log", "native-crash.log", "native-crash.previous.log",
            "previous-exit-info.txt", "previous-exit-trace.bin", "previous-logcat.txt", "hostfxr-trace.log" })
            Adb(["pull", $"{_folder}/MelonLoader/{file}", Path.Combine(folder, file)], out _, 60);
        Adb(["pull", $"{_folder}/CrashReports", folder], out _, 60);
        string uid = System.Text.RegularExpressions.Regex.Match(Shell($"pm list packages -U {game}"), @$"package:{System.Text.RegularExpressions.Regex.Escape(game)} uid:(\d+)").Groups[1].Value;
        if (uid.Length > 0) { Adb(["logcat", "-d", "-b", "main,system,crash", $"--uid={uid}"], out string log, 60); File.WriteAllText(Path.Combine(folder, "logcat.txt"), log); }
        File.WriteAllText(Path.Combine(folder, "exit-info.txt"), Shell($"dumpsys activity exit-info {game}"));
        File.WriteAllText(Path.Combine(folder, "device.txt"), string.Join("\n", new[] { "ro.product.model", "ro.soc.model", "ro.build.version.release", "ro.build.version.sdk" }.Select(p => p + "=" + Shell("getprop " + p)))
            + "\n" + Shell("head -1 /proc/meminfo") + "\ngame " + Shell($"dumpsys package {game} | grep -m1 versionName") + "\nmods:\n" + Shell($"ls {_folder}/Mods"));
        if (File.Exists(Out.File)) File.WriteAllText(Path.Combine(folder, "installer.log"), File.ReadAllText(Out.File) // without the computer user's name
            .Replace(home, "<folder>").Replace(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) is { Length: > 0 } user ? user : home, "<user>"));
        string zip = Path.Combine(home, name + ".zip");
        File.Delete(zip);
        ZipFile.CreateFromDirectory(folder, zip);
        Directory.Delete(folder, true);
        Out.Line($"Logs saved: {Path.GetFileName(zip)}");
        return zip;
    }
}
