using System; using System.Linq; using System.Reflection; using HarmonyLib;
// Runs the Harmony-based fix installers MelonLoader's Core.Initialize/Start run, including Il2CppInteropFixes.Install (the
// call that failed on the fourth tablet run), and checks how many methods each one patched. The patched methods are not
// executed. Exit code = number of failures. FIXHARNESS_STUB_DIR enables the Core.Start phase (see ../README.md).
static class Program
{
    static int Main()
    {
        Console.WriteLine($"Runtime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; Mono: {Type.GetType("Mono.RuntimeStructs") != null}");
        var ml = typeof(MelonLoader.MelonLogger).Assembly;
        var lt = typeof(MelonLoader.MelonLogger);
        var console = new System.IO.StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
        foreach (var f in new[] { "LatestLogWriter", "CachedLogWriter" })
            lt.GetField(f, BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, console);
        var core = typeof(MelonLoader.MelonLogger).Assembly.GetType("MelonLoader.Core", true);
        var hi = (MemberInfo)core.GetProperty("HarmonyInstance", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static) ?? core.GetField("HarmonyInstance", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
        var harmony = new HarmonyLib.Harmony("MelonLoader");
        if (hi is PropertyInfo pi) pi.SetValue(null, harmony); else ((FieldInfo)hi).SetValue(null, harmony);
        int failures = 0;
        // The other Harmony-based installs Core.Initialize runs before and after the Il2CppInterop fixes (no native deps).
        foreach (var name in new[] { "MelonLoader.Fixes.DotnetAssemblyLoadContextFix", "MelonLoader.Fixes.DotnetModHandlerRedirectionFix", "MelonLoader.Fixes.ForcedCultureInfo", "MelonLoader.Fixes.InstancePatchFix", "MelonLoader.Fixes.ProcessFix", "MelonLoader.PatchShield" })
        {
            int before = HarmonyLib.Harmony.GetAllPatchedMethods().Count();
            try { ml.GetType(name, true).GetMethod("Install", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static).Invoke(null, null); }
            catch (Exception e) { failures++; Console.Error.WriteLine($"FAIL {name}: {e.InnerException ?? e}"); continue; }
            Console.Error.WriteLine($"{name}.Install: {HarmonyLib.Harmony.GetAllPatchedMethods().Count() - before} methods patched");
        }
        // Phase 1 (Core.Initialize): no Il2Cpp assemblies exist yet, as on a first launch.
        var expected = new System.Collections.Generic.Dictionary<string, int>
        {
            ["MelonLoader.Fixes.Il2CppInteropFixes"] = 1,
            ["MelonLoader.Fixes.Il2CppInteropGeneratorFixes"] = 5,
            // ScriptingMethodInvoke everywhere; the two ARM64-only finder patches are skipped on other hosts.
            ["MelonLoader.Fixes.Il2CppInteropHookFinderFixes"] = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? 3 : 1,
        };
        foreach (var name in expected.Keys)
        {
            int before = HarmonyLib.Harmony.GetAllPatchedMethods().Count();
            try { ml.GetType(name, true).GetMethod("Install", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null); }
            catch (Exception e) { failures++; Console.Error.WriteLine($"FAIL {name}: {e.InnerException ?? e}"); continue; }
            int added = HarmonyLib.Harmony.GetAllPatchedMethods().Count() - before;
            Console.Error.WriteLine($"{name}.Install: {added} methods patched (expected {expected[name]})");
            if (added != expected[name]) failures++;
        }
        // The two ARM64-only hook finder patches, installed directly so an x64 host also checks they patch (and JIT) on
        // this runtime before any Il2Cpp assembly exists.
        if (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.Arm64)
        {
            var hf = ml.GetType("MelonLoader.Fixes.Il2CppInteropHookFinderFixes", true);
            var patch = hf.GetMethod("Patch", BindingFlags.NonPublic | BindingFlags.Static);
            var types = (string[])hf.GetField("PatchedHookTypes", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
            var runtimeAsm = ml.GetReferencedAssemblies().Select(Assembly.Load).First(a => a.GetName().Name == "Il2CppInterop.Runtime");
            int before = HarmonyLib.Harmony.GetAllPatchedMethods().Count();
            try
            {
                patch.Invoke(null, new object[] { runtimeAsm, types[1], "GetTypeInfoFromTypeDefinitionIndex_Prefix", "RejectUnsafeTarget_Postfix" });
                patch.Invoke(null, new object[] { runtimeAsm, types[2], "GetFieldDefaultValue_Prefix", "RejectUnsafeTarget_Postfix" });
            }
            catch (Exception e) { failures++; Console.Error.WriteLine($"FAIL ARM64 hook finder patches: {e.InnerException ?? e}"); }
            int added = HarmonyLib.Harmony.GetAllPatchedMethods().Count() - before;
            Console.Error.WriteLine($"Il2CppInteropHookFinderFixes ARM64 patches (forced): {added} methods patched (expected 2)");
            if (added != 2) failures++;
        }

        // Phase 2 (Core.Start): generated assemblies now exist. Make the stub Il2Cppmscorlib and a libil2cpp.so resolvable.
        if (Environment.GetEnvironmentVariable("FIXHARNESS_STUB_DIR") is string stub)
        {
            System.Runtime.Loader.AssemblyLoadContext.Default.Resolving += (alc, n) => n.Name == "Il2Cppmscorlib" ? alc.LoadFromAssemblyPath(System.IO.Path.Combine(stub, "Il2Cppmscorlib.dll")) : null;
            System.Runtime.InteropServices.NativeLibrary.Load(System.IO.Path.Combine(stub, "libil2cpp.so"));
            System.IO.File.Copy(System.IO.Path.Combine(stub, "libil2cpp.so"), System.IO.Path.Combine(AppContext.BaseDirectory, "libil2cpp.so"), true);
            int before = HarmonyLib.Harmony.GetAllPatchedMethods().Count();
            ml.GetType("MelonLoader.Fixes.Il2CppInteropFixes", true).GetMethod("InstallClassInjectorFixes", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);
            int added = HarmonyLib.Harmony.GetAllPatchedMethods().Count() - before;
            Console.Error.WriteLine($"MelonLoader.Fixes.Il2CppInteropFixes.InstallClassInjectorFixes: {added} methods patched");
            if (added != 5) failures++;
        }
        foreach (var m in HarmonyLib.Harmony.GetAllPatchedMethods()) Console.Error.WriteLine($"  patched {m.DeclaringType?.FullName}.{m.Name}");
        Console.Error.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILED");
        return failures;
    }
}
