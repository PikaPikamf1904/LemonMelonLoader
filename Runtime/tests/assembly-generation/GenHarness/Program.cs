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
using MelonLoader.Il2CppAssemblyGenerator;

int failed = 0;
var watch = System.Diagnostics.Stopwatch.StartNew();
void Step(string text) => Console.WriteLine($"[{watch.Elapsed.TotalSeconds,6:F1} s, {Environment.WorkingSet >> 20,5} MB] {text}");
Logger.WarningLog += (l, s) => Console.WriteLine($"[{s}] {l.TrimEnd()}");
Logger.ErrorLog += (l, s) => Console.WriteLine($"ERROR [{s}] {l.TrimEnd()}");

string binary = args[0], dummyDir = Path.Combine(args[3], "dummy"), interopDir = Path.Combine(args[3], "interop");
Directory.CreateDirectory(interopDir);

// The same steps as Packages/Cpp2IL.cs: on its own thread, whose stack disappears with it, then collected.
// Mono scans stacks conservatively, so now and then a stale pointer into the model survives. One is held on purpose here:
// it may keep a few objects, not the model.
object? held = null;
IdleStacks.Run("ML-Cpp2IL", model =>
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
    model.Target = Cpp2IlApi.CurrentAppContext;
    held = Cpp2IlApi.CurrentAppContext!.AllTypes.First(t => t.Name == "String").Methods.First(m => m.UnderlyingPointer != 0);
    Cpp2IlApi.ResetInternalState();
});
Step("Cpp2IL dump written");
Released("the Cpp2IL model, with a reference to one of its methods left");
GC.KeepAlive(held);

// "RVA" counts from where the library is loaded, "Offset" from the start of the file. In this library they differ.
var (segmentAddress, segmentOffset) = CodeSegment(binary);
int addresses = 0, wrong = 0;
foreach (var attribute in ModuleDefinition.FromFile(Path.Combine(dummyDir, "Assembly-CSharp.dll")).GetAllTypes().SelectMany(t => t.Methods).SelectMany(m => m.CustomAttributes))
{
    if (attribute.Constructor?.DeclaringType?.Name != "AddressAttribute") continue;
    long Value(string name) => Convert.ToInt64(attribute.Signature!.NamedArguments.First(a => a.MemberName == name).Argument.Element!.ToString(), 16);
    addresses++;
    if (Value("RVA") - Value("Offset") != segmentAddress - segmentOffset) wrong++;
}
Check($"{addresses} method addresses, {wrong} not where the library has them in memory", addresses > 0 && wrong == 0 && segmentAddress != segmentOffset);

int count = 0;
IdleStacks.Run("ML-Interop", model =>
{
    var resolver = new Resolver();
    var source = Directory.GetFiles(dummyDir, "*.dll")
        .Select(f => resolver.Add(ModuleDefinition.FromFile(f, new ModuleReaderParameters { ModuleResolver = resolver })).Assembly!)
        .ToList();
    model.Target = source[0];
    count = source.Count;
    Il2CppInteropGenerator.Create(new GeneratorOptions
        {
            GameAssemblyPath = binary, Source = source, OutputDir = interopDir, UnityBaseLibsDir = null,
            Parallel = true, Il2CppPrefixMode = GeneratorOptions.PrefixMode.OptOut,
        }).AddInteropAssemblyGenerator().Run();
});
Step("interop assemblies written");
Released("the interop model");

string[] required = ["Il2Cppmscorlib", "Il2CppSystem", "UnityEngine.CoreModule", "Assembly-CSharp"];
var missing = required.Where(n => !File.Exists(Path.Combine(interopDir, n + ".dll"))).ToArray();
int written = Directory.GetFiles(interopDir, "*.dll").Length;
Check($"{count} assemblies dumped, {written} interop assemblies" + (missing.Length > 0 ? "; missing " + string.Join(", ", missing) : ""), missing.Length == 0 && written == count);
Console.WriteLine(failed == 0 ? "PASS" : $"FAIL: {failed}");
return failed == 0 ? 0 : 1;

void Check(string text, bool ok) { Console.WriteLine($"{(ok ? "ok" : "FAIL")}: {text}"); if (!ok) failed++; }
void Released(string what) { long left = GC.GetTotalMemory(true) >> 20; Check($"released {what}: {left} MB of managed memory in use", left < 64); }

static (long Address, long Offset) CodeSegment(string library)
{
    using var reader = new BinaryReader(File.OpenRead(library));
    reader.BaseStream.Position = 0x20; long table = reader.ReadInt64();
    reader.BaseStream.Position = 0x38; int entries = reader.ReadUInt16();
    for (int i = 0; i < entries; i++)
    {
        reader.BaseStream.Position = table + 56 * i;
        if (reader.ReadUInt32() != 1 || (reader.ReadUInt32() & 1) == 0) continue; // PT_LOAD, executable
        long offset = reader.ReadInt64();
        return (reader.ReadInt64(), offset);
    }
    throw new InvalidDataException("no code segment");
}

class Resolver : INetModuleResolver
{
    private readonly Dictionary<string, ModuleDefinition> _modules = new();
    public ModuleDefinition Add(ModuleDefinition m) => _modules[m.Name!] = m;
    public ModuleDefinition? Resolve(string name) => _modules.GetValueOrDefault(name);
}
