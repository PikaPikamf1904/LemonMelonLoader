// Runs the loader's own assembly generator on a computer, for a game whose generation needs more memory than the device
// has. It reads two libraries and one header from the APK and changes nothing in it.
// Usage: Pregenerate [--offline] <MelonLoader folder of a loader package> <output folder> <APK, or all APKs of a split app>...
// Result: <output>/MelonLoader, to be copied into /sdcard/MelonLoader/<package name>/ on the device.
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.RegularExpressions;

bool offline = args.Contains("--offline"); args = args.Where(a => a != "--offline").ToArray();
if (args.Length < 3) { Console.Error.WriteLine("usage: Pregenerate [--offline] <MelonLoader folder of the package> <output folder> <APK>..."); return 2; }
const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
string package = Path.GetFullPath(args[0]), root = Path.GetFullPath(args[1]);
string melon = Path.Combine(root, "MelonLoader"), generator = Path.Combine(melon, "Dependencies", "Il2CppAssemblyGenerator");
string net8 = Path.Combine(package, "net8"), sourceGenerator = Path.Combine(package, "Dependencies", "Il2CppAssemblyGenerator");
if (!File.Exists(Path.Combine(net8, "MelonLoader.dll")) || !File.Exists(Path.Combine(sourceGenerator, "Il2CppAssemblyGenerator.dll")))
    return Stop($"{package} is not the MelonLoader folder of a loader package");
if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any()) return Stop($"{root} is not empty");

string work = Directory.CreateTempSubdirectory("pregenerate").FullName;
try
{
    string library = Path.Combine(work, "libil2cpp.so");
    byte[]? metadata = null; string? unity = null;
    foreach (string apk in args[2..])
    {
        using var zip = ZipFile.OpenRead(apk);
        zip.GetEntry("lib/arm64-v8a/libil2cpp.so")?.ExtractToFile(library);
        metadata ??= Read(zip, "assets/bin/Data/Managed/Metadata/global-metadata.dat", int.MaxValue);
        foreach (string file in new[] { "data.unity3d", "globalgamemanagers", "mainData" })
            unity ??= Version(Read(zip, "assets/bin/Data/" + file, 256));
    }
    if (!File.Exists(library)) return Stop("no lib/arm64-v8a/libil2cpp.so in these files: not a 64-bit IL2CPP game, or a split APK is missing");
    if (metadata == null) return Stop("no global-metadata.dat in these files: a split APK may be missing");
    // The device checks this too and could not start such a game; it is not worked around.
    if (metadata.Length < 8 || BitConverter.ToUInt32(metadata) != 0xFAB11BAF) return Stop("global-metadata.dat is encrypted or altered; this game is not supported");
    if (unity == null) return Stop("the Unity version could not be read");
    Console.WriteLine($"Unity {unity}, metadata version {BitConverter.ToInt32(metadata, 4)}, game library {new FileInfo(library).Length >> 20} MB");

    string[] folders = [net8, sourceGenerator];
    AssemblyLoadContext.Default.Resolving += (context, name) =>
        folders.Select(f => Path.Combine(f, name.Name + ".dll")).Where(File.Exists).Select(context.LoadFromAssemblyPath).FirstOrDefault();
    var loader = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(net8, "MelonLoader.dll"));
    var tool = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(sourceGenerator, "Il2CppAssemblyGenerator.dll"));
    Type L(string name) => loader.GetType("MelonLoader." + name, true)!;
    void Set(Type type, string name, object value)
    {
        if (type.GetProperty(name, Any) is { } property) property.GetSetMethod(true)!.Invoke(null, [value]);
        else (type.GetField(name, Any) ?? throw new MissingFieldException(type.Name, name)).SetValue(null, value);
    }

    // What the loader has set up on a device before it starts the generator.
    foreach (string folder in new[] { generator, Path.Combine(melon, "net8"), Path.Combine(root, "UserData") }) Directory.CreateDirectory(folder);
    Set(L("Utils.MelonEnvironment"), "MelonLoaderDirectory", melon);
    Set(L("Utils.MelonEnvironment"), "GameRootDirectory", work);
    unsafe { delegate* unmanaged<IntPtr, void> log = &Log; Set(L("BootstrapInterop"), "LogConsole", (IntPtr)log); }
    L("MelonLogger").GetMethod("Setup", Any)!.Invoke(null, null);
    var versionProperty = L("InternalUtils.UnityInformationHandler").GetProperty("EngineVersion")!;
    versionProperty.GetSetMethod(true)!.Invoke(null, [versionProperty.PropertyType.GetMethod("Parse", [typeof(string)])!.Invoke(null, [unity])]);
    Set(L("InternalUtils.UnityInformationHandler"), "GameName", "unknown");
    var harmony = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("0Harmony")).GetType("HarmonyLib.Harmony", true)!;
    Set(L("Core"), "HarmonyInstance", Activator.CreateInstance(harmony, "Pregenerate")!);
    L("Fixes.Il2CppInteropGeneratorFixes").GetMethod("Install", Any)!.Invoke(null, null);
    if (LogText.All.ToString().Contains("Failed to patch")) return Stop("the loader's generator fixes could not be applied; the result would differ from the device's");

    var core = tool.GetType("MelonLoader.Il2CppAssemblyGenerator.Core", true)!;
    var logger = L("MelonLogger").GetNestedType("Instance")!;
    Set(core, "Logger", Activator.CreateInstance(logger, "Generator")!);
    Set(core, "BasePath", generator);
    Set(core, "GameAssemblyPath", library);
    Set(core, "ManagedPath", Path.Combine(melon, "Dependencies", "Mono"));
    Set(core, "webClient", new HttpClient { Timeout = TimeSpan.FromMinutes(5) });
    Set(core, "ReadMetadata", () => metadata);
    // Whether the loader's web service has a name map for this game is asked on the device; if it has, that wins.
    Set(L("MelonLaunchOptions+Il2CppAssemblyGenerator"), "OfflineMode", true);
    if (!offline && UnityLibraries(generator, Regex.Match(unity, @"^\d+\.\d+\.\d+").Value) is { } problem) return Stop(problem);

    object result = core.GetMethod("CheckAndGenerate", Any)!.Invoke(null, null)!;
    if (result is not 0) return Stop("the generator failed");
    // Ask the generator again, as the device will: it must accept what is there and write nothing.
    string assemblies = Path.Combine(melon, "Il2CppAssemblies", "Il2Cppmscorlib.dll");
    var written = File.GetLastWriteTimeUtc(assemblies);
    Set(core, "AssemblyGenerationNeeded", false);
    if (core.GetMethod("CheckAndGenerate", Any)!.Invoke(null, null) is not 0 || (bool)core.GetField("AssemblyGenerationNeeded", Any)!.GetValue(null)! || File.GetLastWriteTimeUtc(assemblies) != written)
        return Stop("the generator does not accept its own result; the device would generate again");
    foreach (string leftover in new[] { "Cpp2IL", "Il2CppInterop" })
        if (Directory.Exists(Path.Combine(generator, leftover))) Directory.Delete(Path.Combine(generator, leftover), true);
    // Windows does not delete open files.
    foreach (var stream in L("MelonLogger").GetFields(Any).Where(f => f.IsStatic).Select(f => f.GetValue(null)).OfType<IDisposable>().OrderBy(s => s is Stream)) stream.Dispose(); // writers first
    Directory.Delete(Path.Combine(root, "UserData"), true);
    foreach (string log in new[] { "Latest.log", "Logs" }) // this run's, not the device's
        if (Directory.Exists(Path.Combine(melon, log))) Directory.Delete(Path.Combine(melon, log), true); else File.Delete(Path.Combine(melon, log));
    foreach (string empty in Directory.GetDirectories(melon, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
        if (!Directory.EnumerateFileSystemEntries(empty).Any()) Directory.Delete(empty);
    using var process = System.Diagnostics.Process.GetCurrentProcess();
    Console.WriteLine($"PREGENERATED {Directory.GetFiles(Path.Combine(melon, "Il2CppAssemblies"), "*.dll").Length} assemblies in {melon} (peak memory {process.PeakWorkingSet64 >> 20} MB)");
    return 0;
}
finally { Directory.Delete(work, true); }

// The generator uses this file instead of downloading it. It restores Unity methods that the game was built without.
static string? UnityLibraries(string folder, string version)
{
    string url = $"https://github.com/LavaGang/Unity-Runtime-Libraries/raw/master/{version}.zip";
    using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
    client.DefaultRequestHeaders.Add("User-Agent", "LemonLoader-pregenerate");
    try
    {
        using var response = client.GetAsync(url).GetAwaiter().GetResult();
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) { Console.WriteLine($"No Unity libraries are published for {version}; continuing without them, as the device does."); return null; }
        response.EnsureSuccessStatusCode();
        File.WriteAllBytes(Path.Combine(folder, $"UnityDependencies_{version}.zip"), response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult());
        return null;
    }
    catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return $"{url}: {e.Message} (--offline goes on without them; Unity methods missing from the game then stay missing)"; }
}

static byte[]? Read(ZipArchive zip, string name, int limit)
{
    if (zip.GetEntry(name) is not { } entry) return null;
    var data = new byte[Math.Min(entry.Length, limit)];
    using var stream = entry.Open();
    stream.ReadExactly(data);
    return data;
}

// Both file kinds name the version in their header, in plain text. In a bundle, an older format version comes first.
static string? Version(byte[]? head) =>
    head == null ? null : Regex.Match(System.Text.Encoding.Latin1.GetString(head), @"\d{1,4}\.\d+\.\d+[abfp]\d+") is { Success: true } m ? m.Value : null;

[UnmanagedCallersOnly] static void Log(IntPtr text)
{
    string line = Marshal.PtrToStringUTF8(text) ?? "";
    Console.WriteLine(line);
    lock (LogText.All) LogText.All.AppendLine(line);
}

int Stop(string why) { Console.Error.WriteLine("ERROR: " + why); return 1; }

static class LogText { public static readonly System.Text.StringBuilder All = new(); }
