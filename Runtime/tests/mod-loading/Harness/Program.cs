// Runs the loader's own mod scan, registration, patching and native hook code on the device runtime, without a game.
// Usage: Harness <Output/Release/MelonLoader/net8> <base folder that contains Mods>
using System.Reflection;
using System.Reflection.Emit;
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

// A type whose registration fails is reported by name, and the types and assemblies after it are still registered.
object support = typeof(DispatchProxy).GetMethods().Single(m => m.Name == "Create" && m.GetGenericArguments().Length == 2)
    .MakeGenericMethod(T("InteropSupport").GetNestedType("Interface")!, typeof(FakeSupport)).Invoke(null, null)!;
T("InteropSupport").GetField("SMInterface", Any)!.SetValue(null, support);
foreach (string attribute in new[] { "RegisterTypeInIl2Cpp", "RegisterTypeInIl2CppWithInterfaces" })
{
    Assembly Components(string name, params string[] types)
    {
        var module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(attribute + name), AssemblyBuilderAccess.Run).DefineDynamicModule("m");
        foreach (string t in types)
        {
            var type = module.DefineType(t, TypeAttributes.Public, null, [typeof(IFixture)]);
            type.SetCustomAttribute(new CustomAttributeBuilder(T(attribute).GetConstructor(Type.EmptyTypes)!, []));
            type.CreateType();
        }
        return module.Assembly;
    }
    FakeSupport.Registered.Clear();
    try
    {
        // Queued until the game is ready, as at startup.
        T(attribute).GetField("ready", Any)!.SetValue(null, false);
        T(attribute).GetField("registrationQueue", Any)!.SetValue(null, new List<Assembly>());
        T(attribute).GetMethod("RegisterAssembly", Any)!.Invoke(null, [Components("First", "BrokenComponent", "GoodComponent")]);
        T(attribute).GetMethod("RegisterAssembly", Any)!.Invoke(null, [Components("Second", "OtherModComponent")]);
        bool waited = FakeSupport.Registered.Count == 0;
        Native.Text.Clear();
        T(attribute).GetMethod("SetReady", Any)!.Invoke(null, null);
        string found = string.Join(",", FakeSupport.Registered);
        Check($"{attribute}: components wait for the game", waited);
        Check($"{attribute}: the components after a broken one are registered (got: {found})", found == "GoodComponent,OtherModComponent");
        Check($"{attribute}: the broken one is named with its reason", Native.Text.ToString() is var log && log.Contains("'BrokenComponent'") && log.Contains("no such base class"));
    }
    catch (TargetInvocationException e) { Check($"{attribute}: a broken component does not stop the others\n" + e.InnerException, false); }
}

// Android can end an app in the background without a quit, so preferences are saved when it goes there.
try
{
    var preferences = T("MelonPreferences");
    preferences.GetMethod("CreateCategory", [typeof(string)])!.Invoke(null, ["PauseTest"]);
    object entry = preferences.GetMethods().Single(m => m.Name == "CreateEntry" && m.IsGenericMethod && m.GetParameters() is var p && p.Length == 8 && p[5].ParameterType == typeof(bool) && p[6].ParameterType == typeof(bool))
        .MakeGenericMethod(typeof(int)).Invoke(null, ["PauseTest", "Value", 1, null, null, false, false, null])!;
    var value = entry.GetType().GetProperty("Value")!;
    string file = Path.Combine(root, "UserData", "MelonPreferences.cfg");
    bool Saved(int number) { T("Core").GetMethod("Pause", Any)!.Invoke(null, null); return File.Exists(file) && File.ReadAllText(file).Contains("Value = " + number); }
    value.SetValue(entry, 41);
    Check("preferences are saved when the app goes to the background", Saved(41));
    Set("MelonLaunchOptions+Core", "NoSaveOnPause", true);
    value.SetValue(entry, 42);
    Check("--melonloader.nosaveonpause leaves that to the quit", !Saved(42));
}
catch (TargetInvocationException e) { Check("preferences are saved when the app goes to the background\n" + e.InnerException, false); }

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

public interface IFixture;

/// <summary>Stands in for Il2CppInterop: cannot register BrokenComponent.</summary>
public class FakeSupport : DispatchProxy
{
    public static readonly List<string> Registered = [];
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (!method!.Name.StartsWith("RegisterTypeInIl2CppDomain")) throw new NotSupportedException(method.Name);
        string name = ((Type)args![0]!).Name;
        if (name == "BrokenComponent") throw new TypeLoadException("no such base class");
        Registered.Add(name);
        return null;
    }
}
