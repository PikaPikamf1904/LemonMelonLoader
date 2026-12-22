// Runs the two generation steps of Dependencies/Il2CppAssemblyGenerator (Packages/Cpp2IL.cs, Packages/Il2CppInterop.cs)
// with the same options, without Android. Usage: GenHarness <libil2cpp.so> <global-metadata.dat> <unity version> <out dir>
using AsmResolver.DotNet;
using AsmResolver.DotNet.Serialized;
using AssetRipper.Primitives;
using Cpp2IL.Core;
using Cpp2IL.Core.Api;
using Cpp2IL.Core.Logging;
using Il2CppInterop.Generator;
using Il2CppInterop.Generator.Runners;

var watch = System.Diagnostics.Stopwatch.StartNew();
void Step(string text) => Console.WriteLine($"[{watch.Elapsed.TotalSeconds,6:F1} s, {Environment.WorkingSet >> 20,5} MB] {text}");
Logger.WarningLog += (l, s) => Console.WriteLine($"[{s}] {l.TrimEnd()}");
Logger.ErrorLog += (l, s) => Console.WriteLine($"ERROR [{s}] {l.TrimEnd()}");

string binary = args[0], dummyDir = Path.Combine(args[3], "dummy"), interopDir = Path.Combine(args[3], "interop");
Directory.CreateDirectory(interopDir);

// On its own thread: Mono scans stacks conservatively, and a stale slot in Main would keep the model alive.
WeakReference model = null!;
var dump = new Thread(() =>
{
    Cpp2IlApi.Init();
    Cpp2IlApi.ConfigureLib(false);
    var format = OutputFormatRegistry.GetFormat("dummydll");
    var layer = ProcessingLayerRegistry.GetById("attributeinjector");
    format.OnOutputFormatSelected();
    Cpp2IlApi.InitializeLibCpp2Il(binary, args[1], UnityVersion.Parse(args[2]));
    layer.PreProcess(Cpp2IlApi.CurrentAppContext!, [layer]);
    layer.Process(Cpp2IlApi.CurrentAppContext!);
    format.DoOutput(Cpp2IlApi.CurrentAppContext!, dummyDir);
    Cpp2IlPluginManager.CallOnFinish();
    model = new WeakReference(Cpp2IlApi.CurrentAppContext);
    Cpp2IlApi.ResetInternalState();
}, 64 << 20);
dump.Start();
dump.Join();
Step("Cpp2IL dump written");

var resolver = new Resolver();
var source = Directory.GetFiles(dummyDir, "*.dll")
    .Select(f => resolver.Add(ModuleDefinition.FromFile(f, new ModuleReaderParameters { ModuleResolver = resolver })).Assembly!)
    .ToList();
Il2CppInteropGenerator.Create(new GeneratorOptions
    {
        GameAssemblyPath = binary, Source = source, OutputDir = interopDir, UnityBaseLibsDir = null,
        Parallel = true, Il2CppPrefixMode = GeneratorOptions.PrefixMode.OptOut,
    }).AddInteropAssemblyGenerator().Run();
Step("interop assemblies written");

// Checked here, not right after the reset: idle pool workers keep stale references on their (conservatively scanned)
// stacks until they time out after 20 s.
for (int i = 0; i < 30 && model.IsAlive; i++)
{
    GC.Collect();
    GC.WaitForPendingFinalizers();
    if (model.IsAlive) Thread.Sleep(1000);
}
Step(model.IsAlive ? "the Cpp2IL model is still referenced after ResetInternalState" : "Cpp2IL model was released");

string[] required = ["Il2Cppmscorlib", "Il2CppSystem", "UnityEngine.CoreModule", "Assembly-CSharp"];
var missing = required.Where(n => !File.Exists(Path.Combine(interopDir, n + ".dll"))).ToArray();
int written = Directory.GetFiles(interopDir, "*.dll").Length;
bool ok = missing.Length == 0 && written == source.Count && !model.IsAlive;
Console.WriteLine($"{(ok ? "PASS" : "FAIL")}: {source.Count} assemblies dumped, {written} interop assemblies" +
                  (missing.Length > 0 ? "; missing " + string.Join(", ", missing) : ""));
return ok ? 0 : 1;

class Resolver : INetModuleResolver
{
    private readonly Dictionary<string, ModuleDefinition> _modules = new();
    public ModuleDefinition Add(ModuleDefinition m) => _modules[m.Name!] = m;
    public ModuleDefinition? Resolve(string name) => _modules.GetValueOrDefault(name);
}
