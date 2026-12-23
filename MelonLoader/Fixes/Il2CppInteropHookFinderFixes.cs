#if NET6_0_OR_GREATER
using System;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;

namespace MelonLoader.Fixes
{
    /// <summary>
    /// Makes Il2CppInterop's class-injection hook finders safe on AArch64 Unity 6 builds (found on NeonDrop,
    /// Unity 6000.4.2f1; see ANDROID_VALIDATION.md "Class-injection hook targets"):
    /// <list type="bullet">
    /// <item>ScriptingMethodInvoke_Hook: on a libunity.so without the scripting_method_invoke symbol (release
    /// builds strip .symtab) the original returned the library's load base and detoured the ELF header. Now it
    /// returns 0, so the optional hook is skipped with a warning.</item>
    /// <item>MetadataCache_GetTypeInfoFromTypeDefinitionIndex_Hook and Class_GetFieldDefaultValue_Hook: resolved
    /// with <see cref="Arm64HookTargets"/>; if that finds nothing, the original finder runs, and its result is
    /// rejected (hook skipped) if it is a thunk, a return or an epilogue rather than a function body.</item>
    /// </list>
    /// Opt out with --melonloader.legacyil2cpphookfinders.
    /// </summary>
    internal static unsafe class Il2CppInteropHookFinderFixes
    {
        private const string ScriptingMethodInvokeSymbol =
            "_Z23scripting_method_invoke18ScriptingMethodPtr18ScriptingObjectPtrR18ScriptingArgumentsP21ScriptingExceptionPtrb";

        private static readonly MelonLogger.Instance _logger = new("Il2CppInterop");

        internal static readonly string[] PatchedHookTypes =
        {
            "Il2CppInterop.Runtime.Injection.Hooks.ScriptingMethodInvoke_Hook",
            "Il2CppInterop.Runtime.Injection.Hooks.MetadataCache_GetTypeInfoFromTypeDefinitionIndex_Hook",
            "Il2CppInterop.Runtime.Injection.Hooks.Class_GetFieldDefaultValue_Hook",
        };

        private static MethodInfo _findLoadBias;
        private static MethodInfo _resolveFileRelativeSymbol;

        internal static void Install()
        {
            if (MelonLaunchOptions.Core.LegacyIl2CppHookFinders)
            {
                _logger.Msg("Il2CppInterop hook finder fixes disabled (--melonloader.legacyil2cpphookfinders)");
                return;
            }

            try
            {
                Assembly runtime = typeof(ClassInjector).Assembly;
                Type elf = runtime.GetType("Il2CppInterop.Runtime.Injection.ElfSymbolHelpers")
                    ?? throw new Exception("Failed to get ElfSymbolHelpers");
                _findLoadBias = elf.GetMethod("FindLoadBias", BindingFlags.Public | BindingFlags.Static)
                    ?? throw new Exception("Failed to get ElfSymbolHelpers.FindLoadBias");
                _resolveFileRelativeSymbol = elf.GetMethod("ResolveFileRelativeSymbol", BindingFlags.Public | BindingFlags.Static)
                    ?? throw new Exception("Failed to get ElfSymbolHelpers.ResolveFileRelativeSymbol");

                Patch(runtime, PatchedHookTypes[0], nameof(ScriptingMethodInvoke_Prefix), null);
                if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
                {
                    Patch(runtime, PatchedHookTypes[1], nameof(GetTypeInfoFromTypeDefinitionIndex_Prefix), nameof(RejectUnsafeTarget_Postfix));
                    Patch(runtime, PatchedHookTypes[2], nameof(GetFieldDefaultValue_Prefix), nameof(RejectUnsafeTarget_Postfix));
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"Failed to install Il2CppInterop hook finder fixes: {ex}");
            }
        }

        private static void Patch(Assembly runtime, string typeName, string prefix, string postfix)
        {
            Type hookType = runtime.GetType(typeName) ?? throw new Exception($"Failed to get {typeName}");
            MethodInfo target = hookType.GetMethod("FindTargetMethod", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes)
                ?? throw new Exception($"Failed to get {typeName}.FindTargetMethod");
            Core.HarmonyInstance.Patch(target,
                prefix == null ? null : new HarmonyMethod(typeof(Il2CppInteropHookFinderFixes).GetMethod(prefix, BindingFlags.NonPublic | BindingFlags.Static)),
                postfix == null ? null : new HarmonyMethod(typeof(Il2CppInteropHookFinderFixes).GetMethod(postfix, BindingFlags.NonPublic | BindingFlags.Static)));
        }

        private static uint Read(long address) => *(uint*)address;

        private static long Export(string name)
            => System.Runtime.InteropServices.NativeLibrary.TryGetExport(System.Runtime.InteropServices.NativeLibrary.Load("libil2cpp.so"), name, out IntPtr p) ? (long)p : 0;

        // Same computation as ScriptingMethodInvoke_Hook.FindTargetMethod, except that a missing symbol (or module)
        // yields 0 instead of "load bias + 0".
        private static bool ScriptingMethodInvoke_Prefix(ref IntPtr __result)
        {
            __result = IntPtr.Zero;
            try
            {
                object[] args = { "libunity.so", null };
                _findLoadBias.Invoke(null, args);
                string path = args[1] as string;
                if (string.IsNullOrEmpty(path))
                {
                    _logger.Warning("ScriptingMethodInvoke hook skipped: libunity.so is not mapped from a file");
                    return false;
                }

                IntPtr handle = System.Runtime.InteropServices.NativeLibrary.Load("libunity.so");
                if (!System.Runtime.InteropServices.NativeLibrary.TryGetExport(handle, "JNI_OnLoad", out IntPtr jniOnLoad) || jniOnLoad == IntPtr.Zero)
                {
                    _logger.Warning("ScriptingMethodInvoke hook skipped: libunity.so has no JNI_OnLoad export");
                    return false;
                }

                long jniFile = (long)(IntPtr)_resolveFileRelativeSymbol.Invoke(null, new object[] { path, "JNI_OnLoad" });
                long targetFile = (long)(IntPtr)_resolveFileRelativeSymbol.Invoke(null, new object[] { path, ScriptingMethodInvokeSymbol });
                if (jniFile == 0 || targetFile == 0)
                {
                    _logger.Warning("ScriptingMethodInvoke hook skipped: scripting_method_invoke is not in libunity.so's symbol tables " +
                                    "(stripped release build); null-method calls are not guarded");
                    return false;
                }

                __result = (IntPtr)((long)jniOnLoad - jniFile + targetFile);
            }
            catch (Exception ex)
            {
                _logger.Warning($"ScriptingMethodInvoke hook skipped: {ex.GetType().Name}: {ex.Message}");
                __result = IntPtr.Zero;
            }
            return false;
        }

        private static bool GetTypeInfoFromTypeDefinitionIndex_Prefix(ref IntPtr __result)
            => Resolve("MetadataCache::GetTypeInfoFromTypeDefinitionIndex", "il2cpp_image_get_class",
                Arm64HookTargets.FindGetTypeInfoFromTypeDefinitionIndex, ref __result);

        private static bool GetFieldDefaultValue_Prefix(ref IntPtr __result)
            => Resolve("Class::GetFieldDefaultValue", "il2cpp_field_static_get_value",
                Arm64HookTargets.FindClassGetFieldDefaultValue, ref __result);

        private static bool Resolve(string name, string export, Func<Arm64HookTargets.ReadInsn, long, long> finder, ref IntPtr __result)
        {
            try
            {
                long api = Export(export);
                long found = finder(Read, api);
                if (found != 0)
                {
                    _logger.Msg($"{name} resolved by the AArch64 tail-call-aware finder: 0x{found:X}");
                    __result = (IntPtr)found;
                    return false;
                }
                _logger.Warning($"{name}: AArch64 finder did not match this build; using Il2CppInterop's finder");
            }
            catch (Exception ex)
            {
                _logger.Warning($"{name}: AArch64 finder failed ({ex.GetType().Name}: {ex.Message}); using Il2CppInterop's finder");
            }
            return true;
        }

        private static void RejectUnsafeTarget_Postfix(ref IntPtr __result)
        {
            if (__result == IntPtr.Zero) return;
            if (!Arm64HookTargets.IsUnsafeDetourSite(Read, (long)__result)) return;
            _logger.Error($"Rejected hook target 0x{(long)__result:X}: it is a thunk, return or epilogue, not a function body. " +
                          "The hook is skipped instead of corrupting code.");
            __result = IntPtr.Zero;
        }
    }
}
#endif
