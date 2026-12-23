// Installs the loader into a game copy the user may modify, starts it, and saves the logs if it crashes.
//   Installer install      [--game PACKAGE.NAME] [--offline] [--yes]
//     --offline  goes on without the Unity libraries that restore methods missing from the game
//   Installer export-logs  [--game PACKAGE.NAME]
// Folders next to app/: game (the APK files), mods (installed), work (results, reused by the next run).
// It never uninstalls anything, never works around a protection, and never touches accounts or saved games.
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MelonLoader.Installer.Core;
using MelonLoader.Installer.Core.Utilities.Signing;
using QuestPatcher.Axml;

string app = AppContext.BaseDirectory, home = Path.GetFullPath(Path.Combine(app, ".."));
string game = "com.ninjakiwi.bloonstd6"; bool yes = false, offline = false; string? command = null;
for (int i = 0; i < args.Length; i++)
    switch (args[i])
    {
        case "--game" when i + 1 < args.Length: game = args[++i]; break;
        case "--offline": offline = true; break;
        case "--yes": yes = true; break;
        case "install" or "export-logs" when command == null: command = args[i]; break;
        default: Console.Error.WriteLine("usage: Installer install|export-logs [--game PACKAGE.NAME] [--offline] [--yes]"); return 2;
    }
string work = Path.Combine(home, "work");
Directory.CreateDirectory(work);
Out.File = Path.Combine(work, "installer.log");
if (command != "export-logs") File.Delete(Out.File);
try
{
    var device = new Device(app, game, yes);
    if (command == "export-logs") { device.Connect(); device.SaveLogs(home, "logs"); return 0; }
    return new Install(app, home, work, game, yes, offline, device).Run();
}
catch (Stop e) { Out.Line("\nSTOPPED: " + e.Message); return 1; }
catch (Exception e) { Out.Line("\nSTOPPED by an unexpected error. Send work/installer.log.\n" + e); return 1; }

class Stop(string message) : Exception(message);

static class Out
{
    public static string File = "";
    public static void Line(string text) { Console.WriteLine(text); Note(text); }
    public static void Note(string text) => System.IO.File.AppendAllText(File, text + "\n");
    public static bool Ask(string question, bool yes)
    {
        Out.Line(question);
        if (yes) return true;
        Console.Write("Type yes to continue: ");
        return Console.ReadLine()?.Trim().ToLowerInvariant() == "yes";
    }
}

class Logger : IPatchLogger { public void Log(string text) => Out.Note(text); }

class Install(string app, string home, string work, string game, bool yes, bool offline, Device device)
{
    const string Il2Cpp = "lib/arm64-v8a/libil2cpp.so", Unity = "lib/arm64-v8a/libunity.so";
    readonly string _data = Path.Combine(app, "lemon-data.zip"), _patched = Path.Combine(work, "patched"), _assemblies = Path.Combine(work, "assemblies");

    public int Run()
    {
        device.Connect();
        string[] apks = GameFiles();
        foreach (string apk in apks) Check(apk);
        Prepare(apks);
        string[] mods = UsableMods();
        device.RemoveOriginal();
        Out.Line("Installing the game with the loader...");
        device.Install(Directory.GetFiles(_patched, "*.apk"));
        device.Copy(Path.Combine(_assemblies, "MelonLoader"), mods);
        return device.Play(home, mods);
    }

    string[] GameFiles()
    {
        string folder = Path.Combine(home, "game");
        Directory.CreateDirectory(folder);
        string[] apks = Directory.GetFiles(folder, "*.apk");
        if (apks.Length > 0) return apks;
        if (!device.Installed) throw new Stop($"no game found. Put the APK file, or all APK files, of your copy into the folder \"game\", or install the game on the device.");
        if (device.IsOurs) throw new Stop("the game on the device already has the loader, and the original APK files are no longer in the folder \"game\". Put them back there to install again.");
        if (!Out.Ask($"The folder \"game\" is empty. Copy {game} from your device? Only do this with a copy that you are allowed to modify.", yes)) throw new Stop("nothing was changed.");
        return device.PullGame(folder);
    }

    // Reads the file only.
    void Check(string apk)
    {
        string name = Path.GetFileName(apk);
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(apk); } catch (InvalidDataException) { throw new Stop($"{name} is damaged or not an APK file."); }
        using (zip)
        {
            string? package = Manifest(zip).Attributes.FirstOrDefault(a => a.Name == "package")?.Value as string;
            if (package != game) throw new Stop($"{name} is {package}, not {game}.");
            if (zip.GetEntry("assets/lemon_patch_date.txt") != null) throw new Stop($"{name} already contains a loader. Use the original file.");
            if (zip.Entries.Any(e => e.Name.StartsWith("libpairip", StringComparison.Ordinal)))
                throw new Stop("this copy has Google Play's automatic protection against modification. It is not supported, and the installer does not work around it.");
        }
    }

    void Prepare(string[] apks)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string file in apks.OrderBy(f => f, StringComparer.Ordinal).Append(_data)) { using var stream = File.OpenRead(file); sha.AppendData(SHA256.HashData(stream)); }
        string key = Convert.ToHexString(sha.GetHashAndReset()), done = Path.Combine(work, "prepared.txt");
        if (File.Exists(done) && File.ReadAllText(done) == key) { Out.Line("Using the files prepared by the last run."); return; }
        File.Delete(done);
        string loader = Path.Combine(work, "loader");
        foreach (string folder in new[] { _patched, _assemblies, loader }) if (Directory.Exists(folder)) Directory.Delete(folder, true);
        ZipFile.ExtractToDirectory(_data, loader);

        Out.Line("Preparing the game for mods on this computer. This takes a few minutes and several GB of memory...");
        if (Tool("Pregenerate", [.. offline ? new[] { "--offline" } : [], Path.Combine(loader, "MelonLoader"), _assemblies, .. apks], out string text) != 0)
            throw new Stop(text.Split('\n').LastOrDefault(l => l.StartsWith("ERROR: "))?[7..].Trim() ?? "the game could not be prepared. Send work/installer.log.");
        Out.Line("Adding the loader to the game...");
        Patch(apks);
        File.WriteAllText(done, key);
    }

    void Patch(string[] apks)
    {
        string temp = Path.Combine(work, "temp");
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
        string input = Directory.CreateDirectory(Path.Combine(temp, "in")).FullName;
        string library = Holder(apks, Il2Cpp);
        string[] bases = apks.Where(a => { using var zip = ZipFile.OpenRead(a); return Manifest(zip).Attributes.All(x => x.Name != "split"); }).ToArray();
        if (bases.Length != 1) throw new Stop("the folder \"game\" must hold the files of one version of one copy.");
        string main = bases[0];
        if (Holder(apks, Unity) != library) throw new Stop("libunity.so and libil2cpp.so are in different files; this is not supported.");
        // The loader's libraries are stored compressed, so Android must unpack them. The patcher sets this for split games only.
        string start = Path.Combine(input, "base.apk");
        File.Copy(main, start);
        if (main == library) ExtractLibraries(start);
        // The patcher replaces libunity.so. It gets the game's own, so that the game keeps its engine.
        string engine = Path.Combine(input, "unity.zip"), data = Path.Combine(input, "lemon-data.zip");
        using (var from = ZipFile.OpenRead(library)) using (var to = ZipFile.Open(engine, ZipArchiveMode.Create))
        using (var source = from.GetEntry(Unity)!.Open()) using (var target = to.CreateEntry("arm64-v8a/libunity.so", CompressionLevel.Fastest).Open()) source.CopyTo(target);
        File.Copy(_data, data); // the patcher deletes it
        Directory.CreateDirectory(_patched);
        bool split = main != library;
        string[] others = apks.Where(a => a != main && a != library).ToArray();
        string version = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(Path.Combine(_assemblies, "MelonLoader", "Dependencies", "Il2CppAssemblyGenerator", "Config.cfg")), "UnityVersion = \"(.+?)\"").Groups[1].Value;
        var arguments = new PatchArguments(start, split ? library : "", others, _patched, Path.Combine(temp, "patch"), data, engine, AssetRipper.Primitives.UnityVersion.Parse(version), game, split);
        if (!new Patcher(arguments, new Logger()).Run()) throw new Stop("the loader could not be added to the game. Send work/installer.log.");

        // Android accepts an update, which keeps the game's data, only with the same key. The patcher makes a new one each time.
        var signer = new APKSigner(Key(), new Logger());
        foreach (string apk in Directory.GetFiles(_patched, "*.apk")) signer.Sign(apk);
        string name = split ? Path.GetFileName(library) : "base.apk";
        using (var before = ZipFile.OpenRead(library)) using (var after = ZipFile.OpenRead(Path.Combine(_patched, name)))
            foreach (var entry in before.Entries.Where(e => e.FullName.StartsWith("lib/arm64-v8a/", StringComparison.Ordinal) && e.Name is not ("libmain.so" or "")))
                if (after.GetEntry(entry.FullName) is not { } kept || kept.Crc32 != entry.Crc32) throw new Stop($"{entry.Name} was changed by patching.");
        Directory.Delete(temp, true);
    }

    static string Holder(string[] apks, string entry) => apks.FirstOrDefault(a => { using var zip = ZipFile.OpenRead(a); return zip.GetEntry(entry) != null; })
        ?? throw new Stop($"{entry} is in none of the APK files. If your copy consists of several files, put all of them into the folder \"game\".");

    static AxmlElement Manifest(ZipArchive zip)
    {
        using var stream = (zip.GetEntry("AndroidManifest.xml") ?? throw new Stop("a file in the folder \"game\" is not an APK file.")).Open();
        var memory = new MemoryStream(); stream.CopyTo(memory); memory.Position = 0;
        return AxmlLoader.LoadDocument(memory);
    }

    static void ExtractLibraries(string apk)
    {
        using var zip = ZipFile.Open(apk, ZipArchiveMode.Update);
        var manifest = Manifest(zip);
        var application = manifest.Children.Single(c => c.Name == "application");
        application.Attributes.RemoveAll(a => a.Name == "extractNativeLibs");
        application.Attributes.Add(new AxmlAttribute("extractNativeLibs", new Uri("http://schemas.android.com/apk/res/android"), 0x010104ea, true));
        var saved = new MemoryStream(); AxmlSaver.SaveDocument(saved, manifest);
        using var stream = zip.GetEntry("AndroidManifest.xml")!.Open();
        stream.SetLength(0); saved.Position = 0; saved.CopyTo(stream);
    }

    // Made on this computer and kept for this user only, so that a newer installer can update the game.
    static string Key()
    {
        string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "LemonLoader", "signing-key.pem");
        if (File.Exists(file)) return File.ReadAllText(file);
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=LemonLoader local build", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.Create(request.SubjectName, X509SignatureGenerator.CreateForRSA(rsa, RSASignaturePadding.Pkcs1), DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(30), [1]);
        string pem = certificate.ExportCertificatePem() + "\n" + rsa.ExportRSAPrivateKeyPem() + "\n";
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, pem);
        return pem;
    }

    // Leaves out mods that cannot load in this version of the game. The others are not proven to work.
    string[] UsableMods()
    {
        string folder = Path.Combine(home, "mods"), report = Path.Combine(work, "mods.json");
        Directory.CreateDirectory(folder);
        string[] mods = Directory.GetFiles(folder, "*.dll");
        if (mods.Length == 0) return mods;
        Out.Line($"Checking {mods.Length} mods against this version of the game...");
        string loader = Path.Combine(work, "loader"), runtime = Directory.GetDirectories(Path.Combine(loader, "dotnet", "shared", "Microsoft.NETCore.App")).Single();
        File.Delete(report);
        Tool("ModCompat", ["--refs", Path.Combine(loader, "MelonLoader", "net8"), "--refs", runtime, "--refs", Path.Combine(_assemblies, "MelonLoader", "Il2CppAssemblies"), "--json", report, .. mods], out _);
        if (!File.Exists(report)) throw new Stop("the mods could not be checked. Send work/installer.log.");
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(report));
        var results = json.RootElement.EnumerateArray().Select(r => (Broken: r.GetProperty("BrokenPatchClasses").GetInt32(), Verdict: r.GetProperty("Verdict").GetString())).ToArray();
        var usable = new List<string>();
        for (int i = 0; i < mods.Length; i++)
        {
            string name = Path.GetFileName(mods[i]);
            if (results[i].Verdict == "BLOCKED") { Out.Line($"  {name}: left out, it cannot load in this version (details: work/installer.log)"); continue; }
            if (results[i].Broken > 0) Out.Line($"  {name}: {results[i].Broken} of its patches do not fit this version; parts of it will not work");
            usable.Add(mods[i]);
        }
        return [.. usable];
    }

    int Tool(string name, IEnumerable<string> arguments, out string text) =>
        Run(Path.Combine(app, OperatingSystem.IsWindows() ? name + ".exe" : name), arguments, out text);
    static int Run(string file, IEnumerable<string> arguments, out string text)
    {
        int code = Command.Run(file, arguments, out text);
        Out.Note(text);
        return code;
    }
}

static class Command
{
    public static int Run(string file, IEnumerable<string> arguments, out string text, int seconds = 3600)
    {
        var info = new System.Diagnostics.ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8 };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(info)!;
        var all = new System.Text.StringBuilder();
        void Add(object _, System.Diagnostics.DataReceivedEventArgs e) { if (e.Data != null) lock (all) all.Append(e.Data).Append('\n'); }
        process.OutputDataReceived += Add; process.ErrorDataReceived += Add;
        process.BeginOutputReadLine(); process.BeginErrorReadLine();
        if (!process.WaitForExit(TimeSpan.FromSeconds(seconds))) { process.Kill(true); text = all + "timed out"; return -1; }
        process.WaitForExit();
        lock (all) text = all.ToString();
        return process.ExitCode;
    }
}
