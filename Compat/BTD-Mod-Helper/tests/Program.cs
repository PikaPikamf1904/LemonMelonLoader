// Runs the parts of the ported Mod Helper that work without the game: PortTests <Btd6ModHelper.dll> <mp3> <assembly folder>...
// Anything that touches game or Il2Cppmscorlib types cannot run here: compile-time reference copies do not load.
// SPDX-License-Identifier: GPL-3.0-or-later (it exercises GPL code from BTD Mod Helper)
using System.Reflection;
using System.Runtime.Loader;

var folders = args.Skip(2).ToArray();
AssemblyLoadContext.Default.Resolving += (context, name) =>
    folders.Select(f => Path.Combine(f, name.Name + ".dll")).Where(File.Exists).Select(context.LoadFromAssemblyPath).FirstOrDefault();
var helper = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(args[0]));
const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
Type T(string name) => helper.GetType("BTD_Mod_Helper." + name, true)!;
int failed = 0;
void Test(string name, Action body)
{
    try { body(); Console.WriteLine("ok: " + name); }
    catch (Exception e) { failed++; Console.WriteLine($"FAIL: {name}: {(e is TargetInvocationException ? e.InnerException : e)}"); }
}
void Equal(object? want, object? got) { if (!Equals(want, got)) throw new Exception($"expected {want}, got {got}"); }

// The loader sets this at startup; here it stands for "running on Android".
var utils = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("MelonLoader")).GetType("MelonLoader.MelonUtils", true)!;
var platform = utils.GetProperty("CurrentPlatform")!;
platform.GetSetMethod(true)!.Invoke(null, [Enum.Parse(platform.PropertyType, "ANDROID")]);

Test("platform is recognised as Android", () => Equal(true, T("Api.Helpers.PlatformHelper").GetProperty("IsAndroid")!.GetValue(null)));
Test("no Windows file dialogs", () => Equal(false, T("Api.Helpers.PlatformHelper").GetProperty("HasFileDialogs", Any)!.GetValue(null)));

var getStream = T("Api.Internal.ResourceHandler").GetMethod("GetWaveStream", [typeof(Stream), typeof(string)])!;
Test("mp3 decodes in managed code", () =>
{
    using var wave = (Stream) getStream.Invoke(null, [File.OpenRead(args[1]), "mp3"])!;
    var buffer = new byte[1 << 16]; long total = 0; float peak = 0; int read;
    while ((read = wave.Read(buffer)) > 0)
    {
        total += read;
        for (int i = 0; i + 4 <= read; i += 4) peak = Math.Max(peak, Math.Abs(BitConverter.ToSingle(buffer, i)));
    }
    var seconds = total / (44100.0 * 4);
    if (seconds is < 0.9 or > 1.2 || peak is < 0.1f or > 1.1f) throw new Exception($"{seconds:F2} s, peak {peak:F2}");
});
Test("mp3 from a stream that can't seek", () =>
{
    using var wave = (Stream) getStream.Invoke(null, [new System.IO.Compression.DeflateStream(Deflate(File.ReadAllBytes(args[1])), System.IO.Compression.CompressionMode.Decompress), "mp3"])!;
    if (wave.Read(new byte[4096]) == 0) throw new Exception("no samples");
});
Test("flac is refused with an explanation", () =>
{
    try { getStream.Invoke(null, [new MemoryStream(), "flac"]); }
    catch (TargetInvocationException e) when (e.InnerException is NotSupportedException n && n.Message.Contains("wav, ogg or mp3")) { return; }
    throw new Exception("not refused");
});
Test("backups move into the new folder", () =>
{
    var root = Directory.CreateTempSubdirectory("port").FullName; string from = Path.Combine(root, "a"), to = Path.Combine(root, "b");
    Directory.CreateDirectory(from); Directory.CreateDirectory(to); File.WriteAllText(Path.Combine(from, "Profile_1.Save"), "x");
    var type = T("Api.Internal.BackupCreator");
    type.GetMethod("MoveBackupDir")!.Invoke(Activator.CreateInstance(type, from, 5L), [to]);
    int moved = Directory.GetFiles(to).Length; var stray = Directory.GetFiles(root).Length;
    Directory.Delete(root, true);
    Equal(1, moved); Equal(0, stray); // with '\\' the file landed next to the folder, as "b\Profile_1..."
});
Test("no Windows library is unpacked", () => T("Api.Helpers.FileDialogHelper").GetMethod("PrepareNativeDlls")!.Invoke(null, null));
Test("overridden hooks are found, also through a base class", () =>
{
    var find = T("Api.Internal.HookUsage").GetMethod("FindOverrides", Any)!;
    string Found(Type type) => string.Join(",", ((HashSet<string>) find.Invoke(null, [type, typeof(Hooks)])!).Order());
    Equal("", Found(typeof(NoHooks))); Equal("OnA", Found(typeof(UsesA))); Equal("OnA,OnB", Found(typeof(UsesAAndB)));
});
Test("each optional patch names exactly the hooks it calls", () =>
{
    using var module = Mono.Cecil.ModuleDefinition.ReadModule(args[0]); int patches = 0;
    foreach (var patch in module.Types)
    {
        var prepare = patch.Methods.FirstOrDefault(m => m.Name == "Prepare" && m.Body.Instructions.Any(i => i.Operand is Mono.Cecil.MethodReference { Name: "Needed" }));
        if (prepare == null) continue;
        patches++;
        var named = prepare.Body.Instructions.Select(i => i.Operand).OfType<string>().ToHashSet();
        var type = prepare.Body.Instructions.Select(i => i.Operand).OfType<Mono.Cecil.TypeReference>().First();
        var called = patch.NestedTypes.SelectMany(t => t.Methods).Concat(patch.Methods).Where(m => m.HasBody).SelectMany(m => m.Body.Instructions)
            .Select(i => i.Operand).OfType<Mono.Cecil.MethodReference>().Where(m => m.DeclaringType.Name == "BloonsTD6Mod").Select(m => m.Name).ToHashSet();
        if (type.FullName != patch.FullName || named.Count == 0 || !named.SetEquals(called))
            throw new Exception($"{patch.Name}: names {type.Name} {string.Join(",", named)}, calls {string.Join(",", called)}");
    }
    if (patches < 29) throw new Exception($"only {patches} optional patches");
});
Test("a tap on the screen looks like one key press to every mod", () =>
{
    var type = T("Api.ModOptions.VirtualKey"); var key = Activator.CreateInstance(type)!;
    bool Ask(string what, int frame) => (bool) type.GetMethod(what)!.Invoke(key, [frame])!;
    string State(int frame) => string.Join("", new[] { "JustPressed", "IsPressed", "JustReleased" }.Select(what => Ask(what, frame) ? what[4] == 'P' ? "D" : what[4] == 'R' ? "U" : "H" : "-"));
    void Do(string what, int frame) => type.GetMethod(what)!.Invoke(key, [frame]);
    void Expect(int from, params string[] states) { for (int i = 0; i < states.Length; i++) if (State(from + i) != states[i]) throw new Exception($"frame {from + i}: {State(from + i)}, not {states[i]}"); }
    Expect(0, "---", "---"); // never touched
    Do("Tap", 10); Expect(10, "---", "DH-", "--U", "---"); // nothing changes in the frame of the tap itself
    Do("ToggleHold", 20); Expect(20, "---", "DH-", "-H-", "-H-"); Do("ToggleHold", 23); Expect(23, "-H-", "--U", "---");
    Do("ToggleHold", 30); Do("ToggleHold", 30); Expect(30, "---", "---", "---"); // on and off in one frame
    Do("ToggleHold", 40); Do("Tap", 45); Expect(46, "DH-", "--U", "---"); Equal(false, type.GetProperty("Held")!.GetValue(key));
});
return failed == 0 ? 0 : 1;

static MemoryStream Deflate(byte[] data)
{
    var target = new MemoryStream();
    using (var d = new System.IO.Compression.DeflateStream(target, System.IO.Compression.CompressionLevel.Fastest, true)) d.Write(data);
    target.Position = 0; return target;
}

public class Hooks { public virtual void OnA() { } public virtual void OnB() { } }
public class NoHooks : Hooks { public new void OnA() { } public override string ToString() => ""; }
public class UsesA : Hooks { public override void OnA() { } }
public class UsesAAndB : UsesA { public override void OnB() { } }
