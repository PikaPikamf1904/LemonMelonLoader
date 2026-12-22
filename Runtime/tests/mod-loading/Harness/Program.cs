// Runs the loader's own mod scan, registration, patching and native hook code on the device runtime, without a game.
// Usage: Harness <Output/Release/MelonLoader/net8> <base folder that contains Mods>
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
string net8 = Path.GetFullPath(args[0]), root = Path.GetFullPath(args[1]);
AssemblyLoadContext.Default.Resolving += (c, n) => File.Exists(Path.Combine(net8, n.Name + ".dll")) ? c.LoadFromAssemblyPath(Path.Combine(net8, n.Name + ".dll")) : null;
var loader = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(net8, "MelonLoader.dll"));
Type T(string name) => loader.GetType("MelonLoader." + name, true)!;
void Set(string type, string property, object value) => T(type).GetProperty(property, Any)!.GetSetMethod(true)!.Invoke(null, [value]);
int failed = 0;
void Check(string name, bool ok) { Console.WriteLine((ok ? "ok: " : "FAIL: ") + name); if (!ok) failed++; }

// What Bootstrap and the game provide on a device.
Directory.CreateDirectory(Path.Combine(root, "MelonLoader", "net8"));
Directory.CreateDirectory(Path.Combine(root, "UserData"));
Set("Utils.MelonEnvironment", "MelonLoaderDirectory", Path.Combine(root, "MelonLoader"));
Set("Utils.MelonEnvironment", "GameRootDirectory", root);
Set("MelonUtils", "CurrentGameAttribute", Activator.CreateInstance(T("MelonGameAttribute"), "MyCompany", "NeonDrop")!);
Set("MelonUtils", "CurrentPlatform", Enum.Parse(T("MelonUtils").GetProperty("CurrentPlatform")!.PropertyType, "ANDROID"));
Set("MelonUtils", "CurrentDomain", Enum.Parse(T("MelonUtils").GetProperty("CurrentDomain")!.PropertyType, "IL2CPP"));
unsafe
{
    delegate* unmanaged<IntPtr, void> log = &Native.Log;
    delegate* unmanaged<IntPtr*, IntPtr, void> attach = &Native.Attach, detach = &Native.Detach;
    void Pointer(string field, void* value) => T("BootstrapInterop").GetField(field, Any)!.SetValue(null, (IntPtr)value);
    Pointer("LogConsole", log); Pointer("HookAttach", attach); Pointer("HookDetach", detach);
}
T("MelonLogger").GetMethod("Setup", Any)!.Invoke(null, null);
void Invoke(string type, string evt) { var e = T(type).GetField(evt, Any)!.GetValue(null)!; e.GetType().GetMethod("Invoke", Type.EmptyTypes)!.Invoke(e, null); }

try
{
    T("Resolver.MelonAssemblyResolver").GetMethod("Setup", Any)!.Invoke(null, null);
    T("Melons.MelonFolderHandler").GetMethod("Scan", Any)!.MakeGenericMethod(T("MelonMod")).Invoke(null, [Path.Combine(root, "Mods")]);
    Check("the scan survives a mod whose library is missing", true);
}
catch (TargetInvocationException e) { Check("the scan survives a mod whose library is missing\n" + e.InnerException, false); }
Invoke("MelonEvents", "MelonHarmonyInit"); Invoke("MelonEvents", "OnApplicationStart"); Invoke("MelonEvents", "OnApplicationLateStart");
string text = Native.Text.ToString();
Check("the mod with the missing library is named", text.Contains("Skipped 'AMissingLibrary.dll'"));
Check("the helper finds a mod that was loaded before it", text.Contains("fixture helper sees \"Fixture Dependent\" from assembly \"ADependent\""));
Check("one broken patch is skipped", text.Contains("fixture skipped BrokenPatch"));
Check("the patches after it work, although an optional class of that mod cannot be loaded", text.Contains("fixture dependent value 42"));
Check("the mod for another game is refused", text.Contains("'BloonsTD6' by Ninja Kiwi") && !text.Contains("from assembly \"AOtherGame\""));

// One such file must not break type searches through all assemblies.
AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(root, "Mods", "AMissingLibrary.dll"));
var harmony = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("0Harmony"));
try { Check("Harmony searches types past an unloadable assembly", harmony.GetType("HarmonyLib.AccessTools")!.GetMethod("TypeByName")!.Invoke(null, ["No.Such.Type"]) == null); }
catch (TargetInvocationException e) { Check("Harmony searches types past an unloadable assembly\n" + e.InnerException, false); }

// RegisterTypeInIl2Cpp: a type that cannot be registered (here: no game at all) is reported and does not throw.
try
{
    T("RegisterTypeInIl2Cpp").GetField("ready", Any)!.SetValue(null, true);
    T("RegisterTypeInIl2Cpp").GetMethod("RegisterAssembly", Any)!.Invoke(null, [typeof(Native).Assembly]);
    T("RegisterTypeInIl2Cpp").GetMethod("RegisterAssembly", Any)!.Invoke(null, [AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(root, "Mods", "AMissingLibrary.dll"))]);
    Check("component registration survives an unloadable assembly", true);
}
catch (TargetInvocationException e) { Check("component registration survives an unloadable assembly\n" + e.InnerException, false); }

var hookType = T("NativeUtils.NativeHook`1").MakeGenericType(typeof(Native.Callback));
object Hook(long target) { var h = Activator.CreateInstance(hookType, (IntPtr)target, (IntPtr)0x2000)!; hookType.GetMethod("Attach")!.Invoke(h, null); return h; }
var hook = Hook(0x1000);
unsafe { Check("a mod's native hook reaches Bootstrap", Native.Attached == 1 && (bool)hookType.GetProperty("IsHooked")!.GetValue(hook)! && (IntPtr)hookType.GetProperty("TrampolineHandle")!.GetValue(hook)! == Native.Trampoline); }
hookType.GetMethod("Detach")!.Invoke(hook, null);
Check("and is removed again", Native.Detached == 1);
Check("a hook that fails is not reported as attached", !(bool)hookType.GetProperty("IsHooked")!.GetValue(Hook(0xBAD))!);
if (failed > 0) Console.WriteLine(Native.Text);
Console.WriteLine($"mod-loading on .NET {Environment.Version} ({(Type.GetType("Mono.Runtime") != null || Type.GetType("Mono.RuntimeStructs") != null ? "Mono" : "CoreCLR")}): failed={failed}");
Environment.Exit(failed == 0 ? 0 : 1);

static unsafe class Native
{
    public delegate void Callback();
    public static readonly System.Text.StringBuilder Text = new();
    public static int Attached, Detached;
    public static IntPtr Trampoline => (IntPtr)(delegate* unmanaged<void>)&Original;
    [UnmanagedCallersOnly] public static void Original() { }
    [UnmanagedCallersOnly] public static void Log(IntPtr text) => Text.AppendLine(Marshal.PtrToStringUTF8(text));
    [UnmanagedCallersOnly] public static void Attach(IntPtr* target, IntPtr detour) { if (*target == 0xBAD) return; Attached++; *target = Trampoline; }
    [UnmanagedCallersOnly] public static void Detach(IntPtr* target, IntPtr detour) { if (*target == 0x1000) Detached++; }
}
