#if NET6_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Reflection;
using AsmResolver.DotNet;
using Il2CppInterop.Generator.Contexts;
using Il2CppInterop.Generator.Extensions;

#pragma warning disable CS8632

namespace MelonLoader.Fixes
{
    /// <summary>
    /// The fixes for Il2CppInterop's generator. They are apart from <see cref="Il2CppInteropFixes"/> and installed only
    /// when the generator is about to run, because merely mentioning its types loads it and its libraries.
    /// </summary>
    internal static class Il2CppInteropGeneratorFixes
    {
        private static readonly Dictionary<RewriteGlobalContext, Dictionary<string, AssemblyRewriteContext>> _assemblyLookup = new();

        private static MethodInfo _emitObjectToPointer;
        private static MethodInfo _emitObjectToPointer_Prefix;
        private static MethodInfo _rewriteGlobalContext_AddAssemblyContext;
        private static MethodInfo _rewriteGlobalContext_AddAssemblyContext_Postfix;
        private static MethodInfo _rewriteGlobalContext_Dispose;
        private static MethodInfo _rewriteGlobalContext_Dispose_Prefix;
        private static MethodInfo _rewriteGlobalContext_GetNewAssemblyForOriginal;
        private static MethodInfo _rewriteGlobalContext_GetNewAssemblyForOriginal_Prefix;
        private static MethodInfo _rewriteGlobalContext_TryGetNewTypeForOriginal;
        private static MethodInfo _rewriteGlobalContext_TryGetNewTypeForOriginal_Prefix;

        internal static void Install()
        {
            try
            {
                Type thisType = typeof(Il2CppInteropGeneratorFixes);
                Type ilGeneratorEx = typeof(ILGeneratorEx);
                Type rewriteGlobalContextType = typeof(RewriteGlobalContext);

                _emitObjectToPointer = ilGeneratorEx.GetMethod("EmitObjectToPointer", BindingFlags.Public | BindingFlags.Static);
                if (_emitObjectToPointer == null)
                    throw new Exception("Failed to get ILGeneratorEx.EmitObjectToPointer");

                _rewriteGlobalContext_AddAssemblyContext = rewriteGlobalContextType.GetMethod("AddAssemblyContext", 
                    BindingFlags.NonPublic | BindingFlags.Instance);
                if (_rewriteGlobalContext_AddAssemblyContext == null)
                    throw new Exception("Failed to get RewriteGlobalContext.AddAssemblyContext");

                _rewriteGlobalContext_Dispose = rewriteGlobalContextType.GetMethod("Dispose",
                    BindingFlags.Public | BindingFlags.Instance);
                if (_rewriteGlobalContext_Dispose == null)
                    throw new Exception("Failed to get RewriteGlobalContext.Dispose");

                _rewriteGlobalContext_GetNewAssemblyForOriginal = rewriteGlobalContextType.GetMethod("GetNewAssemblyForOriginal",
                    BindingFlags.Public | BindingFlags.Instance);
                if (_rewriteGlobalContext_GetNewAssemblyForOriginal == null)
                    throw new Exception("Failed to get RewriteGlobalContext.GetNewAssemblyForOriginal");

                _rewriteGlobalContext_TryGetNewTypeForOriginal = rewriteGlobalContextType.GetMethod("TryGetNewTypeForOriginal",
                    BindingFlags.Public | BindingFlags.Instance);
                if (_rewriteGlobalContext_TryGetNewTypeForOriginal == null)
                    throw new Exception("Failed to get RewriteGlobalContext.TryGetNewTypeForOriginal");

                _emitObjectToPointer_Prefix = thisType.GetMethod(nameof(EmitObjectToPointer_Prefix), BindingFlags.NonPublic | BindingFlags.Static);
                _rewriteGlobalContext_AddAssemblyContext_Postfix = thisType.GetMethod(nameof(RewriteGlobalContext_AddAssemblyContext_Postfix), BindingFlags.NonPublic | BindingFlags.Static);
                _rewriteGlobalContext_Dispose_Prefix = thisType.GetMethod(nameof(RewriteGlobalContext_Dispose_Prefix), BindingFlags.NonPublic | BindingFlags.Static);
                _rewriteGlobalContext_GetNewAssemblyForOriginal_Prefix = thisType.GetMethod(nameof(RewriteGlobalContext_GetNewAssemblyForOriginal_Prefix), BindingFlags.NonPublic | BindingFlags.Static);
                _rewriteGlobalContext_TryGetNewTypeForOriginal_Prefix = thisType.GetMethod(nameof(RewriteGlobalContext_TryGetNewTypeForOriginal_Prefix), BindingFlags.NonPublic | BindingFlags.Static);

                Il2CppInteropFixes.PatchAll("Il2CppInterop generator fixes",
                [
                    new Il2CppInteropFixes.PatchSpec("ILGeneratorEx.EmitObjectToPointer", _emitObjectToPointer, _emitObjectToPointer_Prefix, null, null),
                    new Il2CppInteropFixes.PatchSpec("RewriteGlobalContext.AddAssemblyContext", _rewriteGlobalContext_AddAssemblyContext, null, _rewriteGlobalContext_AddAssemblyContext_Postfix, null),
                    new Il2CppInteropFixes.PatchSpec("RewriteGlobalContext.Dispose", _rewriteGlobalContext_Dispose, _rewriteGlobalContext_Dispose_Prefix, null, null),
                    new Il2CppInteropFixes.PatchSpec("RewriteGlobalContext.GetNewAssemblyForOriginal", _rewriteGlobalContext_GetNewAssemblyForOriginal, _rewriteGlobalContext_GetNewAssemblyForOriginal_Prefix, null, null),
                    new Il2CppInteropFixes.PatchSpec("RewriteGlobalContext.TryGetNewTypeForOriginal", _rewriteGlobalContext_TryGetNewTypeForOriginal, _rewriteGlobalContext_TryGetNewTypeForOriginal_Prefix, null, null),
                ]);
            }
            catch (Exception e)
            {
                MelonLogger.Error(e);
            }
        }

        private static bool EmitObjectToPointer_Prefix(bool __7, ref bool __8)
        {
            __8 = __7;

            return true;
        }

        private static void RewriteGlobalContext_AddAssemblyContext_Postfix(RewriteGlobalContext __instance,
            AssemblyRewriteContext __1)
        {
            if ((__instance == null)
                || (__1 == null)
                || __1.OriginalAssembly == null)
                return;

            if (!_assemblyLookup.TryGetValue(__instance, out Dictionary<string, AssemblyRewriteContext> contexts)
                || (contexts == null))
                contexts = _assemblyLookup[__instance] = new();

            string assemblyName = __1.OriginalAssembly.Name;
            if (string.IsNullOrEmpty(assemblyName))
                return;

            contexts[assemblyName] = __1;
            //MelonDebug.Msg($"[RewriteGlobalContext] Added: {assemblyName}");
        }

        private static bool RewriteGlobalContext_Dispose_Prefix(RewriteGlobalContext __instance)
        {
            if ((__instance == null)
                || !_assemblyLookup.ContainsKey(__instance)
                || !_assemblyLookup.Remove(__instance, out Dictionary<string, AssemblyRewriteContext> contexts)
                || (contexts == null))
                return true;

            contexts.Clear();
            return true;
        }

        private static bool RewriteGlobalContext_GetNewAssemblyForOriginal_Prefix(RewriteGlobalContext __instance,
            AssemblyDefinition __0,
            ref AssemblyRewriteContext __result)
        {
            if ((__instance == null)
                || (__0 == null)
                || !_assemblyLookup.TryGetValue(__instance, out Dictionary<string, AssemblyRewriteContext> contexts)
                || (contexts == null))
                return true;

            string assemblyName = __0.Name;
            if (contexts.TryGetValue(assemblyName, out __result))
            {
                //MelonDebug.Msg($"[RewriteGlobalContext] Found: {assemblyName}");
                return false;
            }

            if (assemblyName.StartsWith("Il2Cpp"))
                assemblyName = assemblyName.Remove(0, 6);
            else
                assemblyName = $"Il2Cpp{assemblyName}";

            if (contexts.TryGetValue(assemblyName, out __result))
            {
                //MelonDebug.Msg($"[RewriteGlobalContext] Found: {assemblyName}");
                return false;
            }

            return true;
        }

        private static bool RewriteGlobalContext_TryGetNewTypeForOriginal_Prefix(RewriteGlobalContext __instance,
            TypeDefinition __0,
            ref TypeRewriteContext? __result)
        {
            if ((__instance == null)
                || (__0 == null)
                || (__0.DeclaringModule == null)
                || (__0.DeclaringModule.Assembly == null)
                || !_assemblyLookup.TryGetValue(__instance, out Dictionary<string, AssemblyRewriteContext> contexts)
                || (contexts == null))
                return true;

            string assemblyName = __0.DeclaringModule.Assembly.Name;
            if (string.IsNullOrEmpty(assemblyName)) 
                return false;

            AssemblyRewriteContext rewriteContext = null;
            if (contexts.TryGetValue(assemblyName, out rewriteContext))
            {
                //MelonDebug.Msg($"[RewriteGlobalContext] Found: {assemblyName}");
                __result = rewriteContext.TryGetContextForOriginalType(__0);
                return false;
            }

            if (assemblyName.StartsWith("Il2Cpp"))
                assemblyName = assemblyName.Remove(0, 6);
            else
                assemblyName = $"Il2Cpp{assemblyName}";
            if (contexts.TryGetValue(assemblyName, out rewriteContext))
            {
                //MelonDebug.Msg($"[RewriteGlobalContext] Found: {assemblyName}");
                __result = rewriteContext.TryGetContextForOriginalType(__0);
                return false;
            }

            return true;
        }
    }
}
#endif
