// Static Android compatibility check for MelonLoader mods. Reads IL only; never runs or changes a mod.
//   ModCompat --refs DIR [--refs DIR]... [--absent ASSEMBLY]... [--json FILE] [--verbose] MOD.dll...
// --refs    folders with the assemblies the mod will see: MelonLoader/net8, the .NET runtime, the game's Il2CppAssemblies
// --absent  treat this game assembly as missing (for example a Steam library that a desktop reference set contains)
// Exit: 0 = no blocker in any mod, 1 = at least one BLOCKED, 2 = usage error.
using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;

var refs = new List<string>(); var absent = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
var mods = new List<string>(); string? json = null; bool verbose = false;
for (int i = 0; i < args.Length; i++)
{
    string Next() => ++i < args.Length ? args[i] : throw new ArgumentException($"{args[i - 1]} needs a value");
    try
    {
        switch (args[i])
        {
            case "--refs": refs.Add(Next()); break;
            case "--absent": absent.Add(Next()); break;
            case "--json": json = Next(); break;
            case "--verbose": verbose = true; break;
            default: mods.Add(args[i]); break;
        }
    }
    catch (ArgumentException e) { Console.Error.WriteLine(e.Message); return 2; }
}
if (mods.Count == 0 || refs.Count == 0 || refs.Any(d => !Directory.Exists(d)) || mods.Any(m => !File.Exists(m)))
{
    Console.Error.WriteLine("usage: ModCompat --refs DIR [--refs DIR]... [--absent ASSEMBLY]... [--json FILE] [--verbose] MOD.dll...");
    return 2;
}

// Mods reference each other by assembly name, which can differ from the file name (Btd6ModHelper.dll is "BloonsTD6 Mod Helper").
var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
foreach (var m in mods)
    try { using var a = AssemblyDefinition.ReadAssembly(m); byName.TryAdd(a.Name.Name, m); } catch (BadImageFormatException) { }
var reports = mods.Select(m => new Checker(m, refs, absent, byName).Run()).ToList();
foreach (var r in reports)
{
    Console.WriteLine($"{r.Mod}: {r.Verdict}  (patch classes: {r.PatchClasses}, patch classes that cannot apply: {r.BrokenPatchClasses})");
    foreach (var g in r.Findings.GroupBy(f => (f.Severity, f.Kind)).OrderBy(g => g.Key.Severity))
    {
        Console.WriteLine($"  [{g.Key.Severity}] {g.Key.Kind}: {g.Count()}");
        foreach (var f in g.Take(verbose ? int.MaxValue : 5)) Console.WriteLine($"      {f.Detail}  <- {f.Where}");
    }
}
if (json != null)
    File.WriteAllText(json, JsonSerializer.Serialize(reports, new JsonSerializerOptions { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));
return reports.Any(r => r.Verdict == Verdict.BLOCKED) ? 1 : 0;

// BLOCKED: the mod cannot load. PARTIAL: it loads, but some code fails when it is reached. LIKELY: nothing found.
// LIKELY is not "works": only a run in the game shows that.
enum Verdict { BLOCKED, PARTIAL, LIKELY }
enum Severity { Blocker, Failure, Review }
record Finding(Severity Severity, string Kind, string Detail, string Where);
record Report(string Mod, Verdict Verdict, int PatchClasses, int BrokenPatchClasses, List<Finding> Findings);

class Checker
{
    static readonly HashSet<string> WindowsLibraries = new(StringComparer.OrdinalIgnoreCase)
        { "kernel32", "user32", "gdi32", "shell32", "ole32", "advapi32", "ntdll", "winmm", "comdlg32", "dwmapi", "msvcrt", "oleaut32", "psapi", "comctl32", "uxtheme", "shlwapi", "msacm32", "mmdevapi", "avrt", "xinput1_4", "d3d11" };

    readonly string _path; readonly HashSet<string> _absent; readonly List<Finding> _findings = new();
    readonly Resolver _resolver; readonly Dictionary<string, bool> _known = new();
    readonly HashSet<string> _broken = new();

    // The class itself, or any class it derives from in this file, has a base that does not exist.
    private bool HasBrokenBase(TypeReference type)
    {
        for (; type != null; type = (type as TypeDefinition)?.BaseType)
            if (_broken.Contains(type.FullName)) return true;
        return false;
    }

    public Checker(string path, List<string> refs, HashSet<string> absent, Dictionary<string, string> mods)
    {
        _path = path; _absent = absent;
        _resolver = new Resolver(absent, mods);
        foreach (var d in refs) _resolver.AddSearchDirectory(d);
        _resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
    }

    void Add(Severity s, string kind, string detail, string where)
    {
        var f = new Finding(s, kind, detail, where);
        if (!_findings.Contains(f)) _findings.Add(f);
    }

    public Report Run()
    {
        ModuleDefinition module;
        try { module = ModuleDefinition.ReadModule(_path, new ReaderParameters { AssemblyResolver = _resolver }); }
        catch (BadImageFormatException)
        {
            Add(Severity.Blocker, "not a managed assembly", Path.GetFileName(_path), "");
            return new(Path.GetFileName(_path), Verdict.BLOCKED, 0, 0, _findings);
        }
        _resolver.Self = module.Assembly;

        if ((module.Attributes & ModuleAttributes.ILOnly) == 0 || (module.Attributes & ModuleAttributes.Required32Bit) != 0)
            Add(Severity.Blocker, "contains native x86 code", module.Name, "");
        foreach (var a in module.AssemblyReferences)
            if (_resolver.TryResolve(a) == null)
                Add(Severity.Failure, "assembly not available", a.Name, "references");

        var types = module.GetTypes().ToList();
        foreach (var t in types) CheckType(t);
        foreach (var r in module.Resources.OfType<EmbeddedResource>().Where(r => r.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
        {
            var d = r.GetResourceData();
            if (d.Length > 2 && d[0] == 'M' && d[1] == 'Z' && !IsManaged(d))
                Add(Severity.Failure, "embedded Windows library", r.Name, "resources");
        }

        var patchClasses = types.Where(t => t.CustomAttributes.Any(a => a.AttributeType.Name == "HarmonyPatch") || t.Methods.Any(m => m.CustomAttributes.Any(a => a.AttributeType.Name == "HarmonyPatch"))).ToList();
        foreach (var t in patchClasses) CheckPatch(t);

        // A mod whose main class or its base cannot be built never starts.
        foreach (var info in module.Assembly.CustomAttributes.Where(a => a.AttributeType.Name is "MelonInfoAttribute" or "MelonModInfoAttribute"))
            if (info.ConstructorArguments.FirstOrDefault().Value is TypeReference main && HasBrokenBase(main))
                Add(Severity.Blocker, "main class cannot be loaded", main.FullName, "MelonInfo");

        var verdict = _findings.Any(f => f.Severity == Severity.Blocker) ? Verdict.BLOCKED
            : _findings.Any(f => f.Severity == Severity.Failure) ? Verdict.PARTIAL : Verdict.LIKELY;
        return new(Path.GetFileName(_path), verdict, patchClasses.Count,
            patchClasses.Count(t => _broken.Contains("patch:" + t.FullName)), _findings.OrderBy(f => f.Severity).ToList());
    }

    static bool IsManaged(byte[] d)
    {
        try { ModuleDefinition.ReadModule(new MemoryStream(d)).Dispose(); return true; } catch { return false; }
    }

    void CheckType(TypeDefinition t)
    {
        // The parts the runtime needs to create the type at all.
        bool ok = true;
        if (t.BaseType != null) ok &= Need(t.BaseType, t.FullName);
        foreach (var i in t.Interfaces) ok &= Need(i.InterfaceType, t.FullName);
        foreach (var f in t.Fields) ok &= Need(f.FieldType, $"{t.FullName}.{f.Name}");
        if (!ok) _broken.Add(t.FullName);

        foreach (var m in t.Methods)
        {
            string where = $"{t.FullName}.{m.Name}";
            foreach (var p in m.Parameters) Need(p.ParameterType, where);
            Need(m.ReturnType, where);
            if (m.IsPInvokeImpl && m.PInvokeInfo != null)
            {
                var lib = m.PInvokeInfo.Module.Name; var bare = Path.GetFileNameWithoutExtension(lib);
                Add(Severity.Failure, WindowsLibraries.Contains(lib) || WindowsLibraries.Contains(bare) ? "Windows system call" : "native library without a known Android build",
                    $"{lib}!{m.PInvokeInfo.EntryPoint ?? m.Name}", where);
            }
            if (m.HasBody) CheckBody(m, where);
        }
    }

    void CheckBody(MethodDefinition m, string where)
    {
        bool usesFiles = m.Body.Instructions.Any(i => i.Operand is MethodReference { DeclaringType.FullName: "System.IO.File" or "System.IO.Directory" or "System.IO.FileInfo" or "System.IO.DirectoryInfo" });
        foreach (var v in m.Body.Variables) Need(v.VariableType, where);
        foreach (var ins in m.Body.Instructions)
        {
            switch (ins.Operand)
            {
                case MethodReference mr:
                    if (Need(mr.DeclaringType, where)) NeedMember(mr, where);
                    CheckApi(mr, where, ins.Previous?.OpCode == Mono.Cecil.Cil.OpCodes.Ldc_I4_1);
                    break;
                case FieldReference fr:
                    if (Need(fr.DeclaringType, where)) NeedMember(fr, where);
                    if (fr.DeclaringType.FullName == "UnityEngine.KeyCode") Add(Severity.Review, "keyboard input", fr.Name, where);
                    break;
                case TypeReference tr: Need(tr, where); break;
                case string s when usesFiles && s.Contains('\\') && !s.Contains("\\n"):
                    Add(Severity.Failure, "Windows path separator", $"\"{s}\"", where); break;
            }
        }
    }

    void CheckApi(MethodReference mr, string where, bool argumentIsOne)
    {
        string type = mr.DeclaringType.FullName, call = $"{type}.{mr.Name}";
        if (call == "System.Diagnostics.Process.Start") Add(Severity.Failure, "starts a desktop program", call, where);
        else if (type.StartsWith("Microsoft.Win32.Registry")) Add(Severity.Failure, "Windows registry", call, where);
        else if (type.StartsWith("System.Windows.Forms")) Add(Severity.Failure, "Windows dialog", call, where);
        else if (type.StartsWith("System.Drawing.") && mr.DeclaringType.Scope.Name.Contains("Common")) Add(Severity.Failure, "System.Drawing (Windows only)", call, where);
        else if (type == "System.Console" && mr.Name.StartsWith("Read")) Add(Severity.Failure, "console input", call, where);
        else if (type is "UnityEngine.Input" && mr.Name.StartsWith("GetKey")) Add(Severity.Review, "keyboard input", call, where);
        else if (type is "UnityEngine.Input" && mr.Name.StartsWith("GetMouseButton")) Add(Severity.Review, argumentIsOne ? "right click" : "mouse button", call, where);
        else if (type is "UnityEngine.Input" && mr.Name is "get_mouseScrollDelta" or "get_mousePosition") Add(Severity.Review, "mouse input", call, where);
        else if (type == "System.Environment" && mr.Name == "GetFolderPath") Add(Severity.Review, "desktop folder (empty on Android)", call, where);
        else if (type.StartsWith("System.Reflection.Emit.")) Add(Severity.Review, "run-time code generation", type, where);
    }

    bool Need(TypeReference? t, string where)
    {
        while (t is TypeSpecification spec && t is not GenericInstanceType) t = spec.ElementType;
        if (t is null or GenericParameter or FunctionPointerType) return true;
        if (t is GenericInstanceType g) return g.GenericArguments.Aggregate(Need(g.ElementType, where), (ok, a) => Need(a, where) && ok);
        if (_known.TryGetValue(t.FullName, out var known) && known) return true;
        TypeDefinition? def = null;
        try { def = t.Resolve(); } catch (AssemblyResolutionException) { }
        _known[t.FullName] = def != null;
        if (def == null) Add(Severity.Failure, "type not available", $"{t.FullName} ({t.Scope.Name})", where);
        return def != null;
    }

    void NeedMember(MemberReference m, string where)
    {
        if (m.DeclaringType is ArrayType || m is IMemberDefinition) return;
        object? def = null;
        try { def = m is MethodReference mr ? mr.Resolve() : ((FieldReference)m).Resolve(); }
        catch (AssemblyResolutionException) { return; } // the missing type is reported on its own
        if (def == null) { Add(Severity.Failure, "member not available", m.FullName, where); return; }
        if (def is MethodDefinition md && WindowsOnly(md)) Add(Severity.Failure, "Windows-only .NET API", m.FullName, where);
    }

    static bool WindowsOnly(MethodDefinition m)
    {
        bool Has(ICustomAttributeProvider p) => p.HasCustomAttributes && p.CustomAttributes.Any(a => a.AttributeType.Name == "SupportedOSPlatformAttribute"
            && a.ConstructorArguments.FirstOrDefault().Value is string s && s.StartsWith("windows"));
        return Has(m) || Has(m.DeclaringType) || Has(m.Module.Assembly);
    }

    // [HarmonyPatch(typeof(T), "Name")] on the class or its methods. Targets computed at run time are left alone.
    void CheckPatch(TypeDefinition t)
    {
        foreach (var owner in t.Methods.Cast<ICustomAttributeProvider>().Prepend(t))
        {
            TypeReference? target = null; string? name = null; List<TypeReference>? parameters = null; int kind = 0;
            var attributes = (owner == t ? t.CustomAttributes : t.CustomAttributes.Concat(owner.CustomAttributes)).Where(a => a.AttributeType.Name == "HarmonyPatch").ToList();
            if (owner != t && !owner.CustomAttributes.Any(a => a.AttributeType.Name == "HarmonyPatch")) continue;
            foreach (var arg in attributes.SelectMany(a => a.ConstructorArguments))
                switch (arg.Value)
                {
                    case TypeReference tr: target = tr; break;
                    case string s: name = s; break;
                    case CustomAttributeArgument[] list when list.All(x => x.Value is TypeReference): parameters = list.Select(x => (TypeReference)x.Value).ToList(); break;
                    case int n when arg.Type.Name == "MethodType": kind = n; break;
                }
            if (target == null) continue;
            if (!Need(target, t.FullName)) { _broken.Add("patch:" + t.FullName); continue; }
            var def = target.Resolve(); // Harmony: MethodType Getter = 1, Setter = 2, Constructor = 3
            string? wanted = kind switch { 1 => "get_" + name, 2 => "set_" + name, 3 => ".ctor", _ => name };
            if (wanted == null || (name == null && kind != 3)) continue;
            bool found = false;
            for (TypeDefinition? d = def; d != null && !found; )
            {
                found = d.Methods.Any(m => m.Name == wanted && (parameters == null || Same(m, parameters)));
                if (found || kind == 3) break;
                try { d = d.BaseType?.Resolve(); } catch (AssemblyResolutionException) { break; }
            }
            if (found) continue;
            _broken.Add("patch:" + t.FullName);
            Add(Severity.Failure, "patch target not available", $"{def.FullName}.{wanted}", t.FullName);
        }
    }

    static bool Same(MethodDefinition m, List<TypeReference> p) => m.Parameters.Count == p.Count
        && m.Parameters.Zip(p).All(x => Bare(x.First.ParameterType) == Bare(x.Second));
    static string Bare(TypeReference t) => t.FullName.TrimEnd('&');
}

class Resolver(HashSet<string> absent, Dictionary<string, string> mods) : DefaultAssemblyResolver
{
    public AssemblyDefinition? Self;
    public AssemblyDefinition? TryResolve(AssemblyNameReference n) { try { return Resolve(n); } catch (AssemblyResolutionException) { return null; } }
    // The one-argument overload caches and then calls this one, so this is the only place to override.
    public override AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters p)
    {
        if (absent.Contains(name.Name)) throw new AssemblyResolutionException(name);
        if (Self != null && Self.Name.Name == name.Name) return Self;
        return mods.TryGetValue(name.Name, out var file) ? AssemblyDefinition.ReadAssembly(file, new ReaderParameters { AssemblyResolver = this }) : base.Resolve(name, p);
    }
}
