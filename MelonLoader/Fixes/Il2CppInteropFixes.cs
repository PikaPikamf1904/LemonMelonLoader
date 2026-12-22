#if NET6_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.Runtime;
using Il2CppInterop.Runtime.Runtime.VersionSpecific.Class;
using Il2CppInterop.Runtime.Runtime.VersionSpecific.MethodInfo;
using Il2CppInterop.Runtime.Runtime.VersionSpecific.Type;
using HarmonyLib;
using System.IO;
using MelonLoader.Utils;
using Il2CppInterop.HarmonySupport;

#pragma warning disable CS8632

namespace MelonLoader.Fixes
{
    // fixes: https://github.com/BepInEx/Il2CppInterop/pull/103
    // fixes: https://github.com/BepInEx/Il2CppInterop/issues/135
    // reverts: https://github.com/BepInEx/Il2CppInterop/commit/18e58ef5db42a71d6012ab0387b107a4132101eb
    // fixes the rest of: https://github.com/BepInEx/Il2CppInterop/pull/134
    internal unsafe static class Il2CppInteropFixes
    {
        private static MelonLogger.Instance _logger = new("Il2CppInterop");

        private static Dictionary<IntPtr, Type> _typeLookup = new();
        private static Dictionary<string, Type> _typeNameLookup = new();

        private static MethodInfo _getType;
        private static MethodInfo _fixedFindType;
        private static MethodInfo _fixedAddTypeToLookup;
        private static MethodInfo _rewriteType;
        private static MethodInfo _rewriteType_Prefix;
        private static MethodInfo _systemTypeFromIl2CppType;
        private static MethodInfo _systemTypeFromIl2CppType_Prefix;
        private static MethodInfo _systemTypeFromIl2CppType_Transpiler;
        private static MethodInfo _injectorHelpers_AddTypeToLookup;
        private static MethodInfo _registerTypeInIl2Cpp;
        private static MethodInfo _registerTypeInIl2Cpp_Transpiler;
        private static MethodInfo _isTypeSupported;
        private static MethodInfo _isTypeSupported_Transpiler;
        private static MethodInfo _convertMethodInfo;
        private static MethodInfo _convertMethodInfo_Transpiler;
        private static MethodInfo _getIl2CppTypeFullName;
        private static MethodInfo _fixedIsByRef;
        private static MethodInfo _get_IsByRef;
        private static MethodInfo _fixedFindAbstractMethods;
        private static MethodInfo _reportException;
        private static MethodInfo _reportException_Prefix;

        internal sealed record PatchSpec(string Name, MethodBase Original, MethodInfo Prefix, MethodInfo Postfix, MethodInfo Transpiler);

        private static PatchSpec[] _classInjectorPatches;

        /// <summary>Installs the ClassInjector fixes. Called from Core.Start after Il2Cpp assembly generation and
        /// before the support module injects its types. Does nothing if Install failed before preparing them.</summary>
        internal static void InstallClassInjectorFixes()
        {
            var patches = _classInjectorPatches;
            _classInjectorPatches = null;
            if (patches != null)
                PatchAll("Il2CppInterop ClassInjector fixes", patches);
        }

        /// <returns>The number of patches installed.</returns>
        internal static int PatchAll(string group, IReadOnlyList<PatchSpec> patches)
        {
            int ok = 0;
            foreach (var p in patches)
            {
                try
                {
                    MelonDebug.Msg($"Patching Il2CppInterop {p.Name}...");
                    Core.HarmonyInstance.Patch(p.Original,
                        p.Prefix != null ? new HarmonyMethod(p.Prefix) : null,
                        p.Postfix != null ? new HarmonyMethod(p.Postfix) : null,
                        p.Transpiler != null ? new HarmonyMethod(p.Transpiler) : null);
                    ok++;
                }
                catch (Exception e)
                {
                    _logger.Error($"Failed to patch Il2CppInterop {p.Name}: {e}");
                }
            }
            if (ok == patches.Count)
                MelonDebug.Msg($"{group}: {ok}/{patches.Count} patches installed");
            else
                _logger.Warning($"{group}: {ok}/{patches.Count} patches installed");
            return ok;
        }

        internal static void Install()
        {
            try
            {
                Type typeType = typeof(Type);
                Type thisType = typeof(Il2CppInteropFixes);
                Type classInjectorType = typeof(ClassInjector);
                Type il2cppType = typeof(IL2CPP);
                Type harmonySupportType = typeof(HarmonySupport);

                Type injectorHelpersType = classInjectorType.Assembly.GetType("Il2CppInterop.Runtime.Injection.InjectorHelpers");
                if (injectorHelpersType == null)
                    throw new Exception("Failed to get InjectorHelpers");

                Type detourMethodPatcherType = harmonySupportType.Assembly.GetType("Il2CppInterop.HarmonySupport.Il2CppDetourMethodPatcher");
                if (detourMethodPatcherType == null)
                    throw new Exception("Failed to get Il2CppDetourMethodPatcher");

                _systemTypeFromIl2CppType = classInjectorType.GetMethod("SystemTypeFromIl2CppType", BindingFlags.NonPublic | BindingFlags.Static);
                if (_systemTypeFromIl2CppType == null)
                    throw new Exception("Failed to get ClassInjector.SystemTypeFromIl2CppType");

                _getIl2CppTypeFullName = classInjectorType.GetMethod("GetIl2CppTypeFullName", BindingFlags.NonPublic | BindingFlags.Static);
                if (_getIl2CppTypeFullName == null)
                    throw new Exception("Failed to get ClassInjector.GetIl2CppTypeFullName");

                _rewriteType = classInjectorType.GetMethod("RewriteType", BindingFlags.NonPublic | BindingFlags.Static);
                if (_rewriteType == null)
                    throw new Exception("Failed to get ClassInjector.RewriteType");

                _registerTypeInIl2Cpp = classInjectorType.GetMethod("RegisterTypeInIl2Cpp",
                    BindingFlags.Public | BindingFlags.Static, 
                    [typeof(Type), typeof(RegisterTypeOptions)]);
                if (_registerTypeInIl2Cpp == null)
                    throw new Exception("Failed to get ClassInjector.RegisterTypeInIl2Cpp");

                _isTypeSupported = classInjectorType.GetMethod("IsTypeSupported", BindingFlags.NonPublic | BindingFlags.Static);
                if (_isTypeSupported == null)
                    throw new Exception("Failed to get ClassInjector.IsTypeSupported");

                _convertMethodInfo = classInjectorType.GetMethod("ConvertMethodInfo", BindingFlags.NonPublic | BindingFlags.Static);
                if (_convertMethodInfo == null)
                    throw new Exception("Failed to get ClassInjector.ConvertMethodInfo");

                _injectorHelpers_AddTypeToLookup = injectorHelpersType.GetMethod("AddTypeToLookup", 
                    BindingFlags.NonPublic | BindingFlags.Static, 
                    [typeof(Type), typeof(IntPtr)]);
                if (_injectorHelpers_AddTypeToLookup == null)
                    throw new Exception("Failed to get InjectorHelpers.AddTypeToLookup");

                _getType = typeType.GetMethod("GetType", BindingFlags.Public | BindingFlags.Static, [typeof(string)]);
                if (_getType == null)
                    throw new Exception("Failed to get Type.GetType");

                _get_IsByRef = typeType.GetProperty("IsByRef", BindingFlags.Public | BindingFlags.Instance)?.GetGetMethod();
                if (_get_IsByRef == null)
                    throw new Exception("Failed to get Type.IsByRef.get");

                _reportException = detourMethodPatcherType.GetMethod("ReportException",
                    BindingFlags.NonPublic | BindingFlags.Static);
                if (_reportException == null)
                    throw new Exception("Failed to get Il2CppDetourMethodPatcher.ReportException");

                _fixedFindType = thisType.GetMethod(nameof(FixedFindType), BindingFlags.NonPublic | BindingFlags.Static);
                _fixedAddTypeToLookup = thisType.GetMethod(nameof(FixedAddTypeToLookup), BindingFlags.NonPublic | BindingFlags.Static);
                _fixedIsByRef = thisType.GetMethod(nameof(FixedIsByRef), BindingFlags.NonPublic | BindingFlags.Static);
                _fixedFindAbstractMethods = thisType.GetMethod(nameof(FixedFindAbstractMethods), BindingFlags.NonPublic | BindingFlags.Static);
                _systemTypeFromIl2CppType_Prefix = thisType.GetMethod(nameof(SystemTypeFromIl2CppType_Prefix), BindingFlags.NonPublic | BindingFlags.Static);
                _systemTypeFromIl2CppType_Transpiler = thisType.GetMethod(nameof(SystemTypeFromIl2CppType_Transpiler), BindingFlags.NonPublic | BindingFlags.Static);
                _rewriteType_Prefix = thisType.GetMethod(nameof(RewriteType_Prefix), BindingFlags.NonPublic | BindingFlags.Static);
                _registerTypeInIl2Cpp_Transpiler = thisType.GetMethod(nameof(RegisterTypeInIl2Cpp_Transpiler), BindingFlags.NonPublic | BindingFlags.Static);
                _isTypeSupported_Transpiler = thisType.GetMethod(nameof(IsTypeSupported_Transpiler), BindingFlags.NonPublic | BindingFlags.Static);
                _convertMethodInfo_Transpiler = thisType.GetMethod(nameof(ConvertMethodInfo_Transpiler), BindingFlags.NonPublic | BindingFlags.Static);
                _reportException_Prefix = thisType.GetMethod(nameof(ReportException_Prefix), BindingFlags.NonPublic | BindingFlags.Static);

                // Each patch is installed on its own: one failure used to skip every patch after it.
                // ClassInjector patches are deferred to InstallClassInjectorFixes (called from Core.Start once the
                // Il2Cpp assemblies exist): Mono's JIT runs InjectorHelpers' static constructor while compiling the
                // patched method, and that constructor needs Il2Cppmscorlib, which a first launch generates only in
                // PreStart. A failed static constructor stays failed for the whole process.
                _classInjectorPatches =
                [
                    new("ClassInjector.SystemTypeFromIl2CppType", _systemTypeFromIl2CppType, _systemTypeFromIl2CppType_Prefix, null, _systemTypeFromIl2CppType_Transpiler),
                    new("ClassInjector.RegisterTypeInIl2Cpp", _registerTypeInIl2Cpp, null, null, _registerTypeInIl2Cpp_Transpiler),
                    new("ClassInjector.IsTypeSupported", _isTypeSupported, null, null, _isTypeSupported_Transpiler),
                    new("ClassInjector.RewriteType", _rewriteType, _rewriteType_Prefix, null, null),
                    new("ClassInjector.ConvertMethodInfo", _convertMethodInfo, null, null, _convertMethodInfo_Transpiler),
                ];

                PatchAll("Il2CppInterop Harmony support fixes",
                [
                    new("Il2CppDetourMethodPatcher.ReportException", _reportException, _reportException_Prefix, null, null),
                ]);
            }
            catch (Exception e)
            {
                MelonLogger.Error(e);
            }
        }

        internal static void Shutdown()
        {
            if (_typeLookup != null)
            {
                if (_typeLookup.Count > 0)
                    _typeLookup.Clear();
                _typeLookup = null;
            }
        }

        private static bool FixedIsByRef(Type type)
            => (type != null) && (type.IsByRef || type.IsPointer);

        internal static Type FixedFindType(string typeFullName)
        {
            if (string.IsNullOrEmpty(typeFullName))
                return null;

            if (_typeNameLookup.TryGetValue(typeFullName, out Type result))
                return result;

            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a == null)
                    continue;

                result = a.GetValidType($"Il2Cpp.{typeFullName}");
                if (result == null)
                    result = a.GetValidType($"Il2Cpp{typeFullName}");
                if (result == null)
                    result = a.GetValidType(typeFullName);

                if (result != null)
                {
                    _typeNameLookup[result.FullName] = result;
                    return result;
                }
            }

            return null;
        }

        private static void FixedAddTypeToLookup(Type type, IntPtr typePointer)
        {
            if ((type == null)
                || (typePointer == IntPtr.Zero))
                return;

            _injectorHelpers_AddTypeToLookup.Invoke(null, [type, typePointer]);

            typePointer = IL2CPP.il2cpp_class_get_type(typePointer);
            if (typePointer !=  IntPtr.Zero)
                _typeLookup.Add(typePointer, type);
        }

        private static bool ReportException_Prefix(Exception __0)
        {
            _logger.Error("During invoking native->managed trampoline", __0);

            return false;
        }

        private static bool RewriteType_Prefix(Type __0, ref Type __result)
        {
            if (__0 == null)
                return true;

            if (__0 == typeof(void*))
            {
                __result = __0;
                return false;
            }

            return true;
        }

        private static bool SystemTypeFromIl2CppType_Prefix(Il2CppTypeStruct* __0, ref Type __result)
        {
            if ((IntPtr)__0 == IntPtr.Zero)
                return false;
			
            INativeTypeStruct wrappedType = UnityVersionHandler.Wrap(__0);
            if ((IntPtr)wrappedType.TypePointer == IntPtr.Zero)
                return false;
			
            if (_typeLookup.TryGetValue((IntPtr)wrappedType.TypePointer, out Type type))
            {
                __result = (Type)_rewriteType.Invoke(null, [type]);
                return false;
            }

            IntPtr klass = IL2CPP.il2cpp_class_from_type((IntPtr)wrappedType.TypePointer);
            if (klass == IntPtr.Zero)
                return true;

            IntPtr image = IL2CPP.il2cpp_class_get_image(klass);
            if (image == IntPtr.Zero)
                return true;

            IntPtr klassNamespace = IL2CPP.il2cpp_class_get_namespace(klass);
            if (klassNamespace == IntPtr.Zero)
                return true;

            IntPtr klassName = IL2CPP.il2cpp_class_get_name(klass);
            if (klassName == IntPtr.Zero)
                return true;

            string klassNameStr = Marshal.PtrToStringAnsi(klassName);
            if (string.IsNullOrEmpty(klassNameStr))
                return true;

            string fullTypeName = klassNameStr;
            if (klassNamespace != IntPtr.Zero)
            {
                string klassNamespaceStr = Marshal.PtrToStringAnsi(klassNamespace);
                if (!string.IsNullOrEmpty(klassNamespaceStr))
                    fullTypeName = $"{klassNamespaceStr}.{klassNameStr}";
            }

            IntPtr fileName = IL2CPP.il2cpp_image_get_filename(image);
            if (fileName == IntPtr.Zero)
                return true;

            string fileNameStr = Marshal.PtrToStringAnsi(fileName);
            if (string.IsNullOrEmpty(fileNameStr))
                return true;

            string il2cppAssemblyPath = Path.Combine(MelonEnvironment.Il2CppAssembliesDirectory, fileNameStr);
            if (!File.Exists(il2cppAssemblyPath))
                il2cppAssemblyPath = Path.Combine(MelonEnvironment.Il2CppAssembliesDirectory, $"Il2Cpp{fileNameStr}");
            if (File.Exists(il2cppAssemblyPath))
            {
                Assembly asm = Assembly.LoadFrom(il2cppAssemblyPath);
                if (asm != null)
                {
                    __result = asm.GetType($"Il2Cpp.{fullTypeName}");
                    if (__result == null)
                        __result = asm.GetType($"Il2Cpp{fullTypeName}");
                    if (__result == null)
                        __result = asm.GetType(fullTypeName);
                    if (__result != null)
                        return false;
                }
            }

            return true;
        }

        private static IEnumerable<CodeInstruction> SystemTypeFromIl2CppType_Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            bool found = false;
            foreach (CodeInstruction instruction in instructions)
            {
                if (!found 
                    && instruction.Calls(_getType))
                {
                    found = true;
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = _fixedFindType;

                    MelonDebug.Msg("Patched Il2CppInterop ClassInjector.SystemTypeFromIl2CppType -> Type.GetType");
                }

                yield return instruction;
            }
        }

        private static IEnumerable<CodeInstruction> RegisterTypeInIl2Cpp_Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            bool found = false;
            bool found2 = false;
            foreach (CodeInstruction instruction in instructions)
            {
                if (!found 
                    && instruction.Calls(_injectorHelpers_AddTypeToLookup))
                {
                    found = true;
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = _fixedAddTypeToLookup;
                    MelonDebug.Msg("Patched Il2CppInterop ClassInjector.RegisterTypeInIl2Cpp -> InjectorHelpers.AddTypeToLookup");
                }

                if (!found2
                    && instruction.ToString()
                    .Contains("FindAbstractMethods"))
                {
                    found2 = true;
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = _fixedFindAbstractMethods;
                    MelonDebug.Msg("Patched Il2CppInterop ClassInjector.RegisterTypeInIl2Cpp -> FindAbstractMethods");
                }

                yield return instruction;
            }
        }


        private static IEnumerable<CodeInstruction> ConvertMethodInfo_Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            bool found = false;
            foreach (CodeInstruction instruction in instructions)
            {
                if (!found
                    && instruction.Calls(_get_IsByRef))
                {
                    found = true;
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = _fixedIsByRef;
                    MelonDebug.Msg("Patched Il2CppInterop ClassInjector.ConvertMethodInfo -> Type.IsByRef");
                }

                yield return instruction;
            }
        }

        private static IEnumerable<CodeInstruction> IsTypeSupported_Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            bool found = false;
            foreach (CodeInstruction instruction in instructions)
            {
                if (!found
                    && instruction.Calls(_get_IsByRef))
                {
                    found = true;
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = _fixedIsByRef;
                    MelonDebug.Msg("Patched Il2CppInterop ClassInjector.IsTypeSupported -> Type.IsByRef");
                }

                yield return instruction;
            }
        }

        private static void FixedFindAbstractMethods(List<INativeMethodInfoStruct> list, INativeClassStruct klass)
        {
            if (klass.Parent != default) FixedFindAbstractMethods(list, UnityVersionHandler.Wrap(klass.Parent));

            for (var i = 0; i < klass.MethodCount; i++)
            {
                var baseMethod = UnityVersionHandler.Wrap(klass.Methods[i]);
                var name = Marshal.PtrToStringAnsi(baseMethod.Name)!;

                if (baseMethod.Flags.HasFlag(Il2CppMethodFlags.METHOD_ATTRIBUTE_ABSTRACT))
                    list.Add(baseMethod);
                else
                {
                    var existing = list.SingleOrDefault(m =>
                    {
                        if (Marshal.PtrToStringAnsi(m.Name) != name) return false;
                        if (m.ParametersCount != baseMethod.ParametersCount) return false;

                        for (var i = 0; i < m.ParametersCount; i++)
                        {
                            var parameterName = IL2CPP.il2cpp_method_get_param_name(baseMethod.Pointer, (uint)i);
                            var otherParameterName = IL2CPP.il2cpp_method_get_param_name(m.Pointer, (uint)i);

                            var parameterInfo = UnityVersionHandler.Wrap(baseMethod.Parameters, i);
                            var otherParameterInfo = UnityVersionHandler.Wrap(m.Parameters, i);

                            if (Marshal.PtrToStringAnsi(parameterName) != Marshal.PtrToStringAnsi(otherParameterName))
                                return false;

                            string parameterTypeName = (string)_getIl2CppTypeFullName.Invoke(null, [(IntPtr)parameterInfo.ParameterType]);
                            string otherParameterTypeName = (string)_getIl2CppTypeFullName.Invoke(null, [(IntPtr)otherParameterInfo.ParameterType]);

                            if ((parameterTypeName != $"Il2Cpp.{otherParameterTypeName}")
                                && (parameterTypeName != $"Il2Cpp{otherParameterTypeName}")
                                && ($"Il2Cpp.{parameterTypeName}" != otherParameterTypeName)
                                && ($"Il2Cpp{parameterTypeName}" != otherParameterTypeName)
                                && ($"Il2Cpp.{parameterTypeName}" != $"Il2Cpp.{otherParameterTypeName}")
                                && ($"Il2Cpp{parameterTypeName}" != $"Il2Cpp{otherParameterTypeName}")
                                && (parameterTypeName != otherParameterTypeName))
                                return false;
                        }

                        return true;
                    });

                    if (existing != null)
                        list.Remove(existing);
                }
            }
        }
    }
}
#endif