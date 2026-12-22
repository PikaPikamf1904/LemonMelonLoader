#if NET6_0_OR_GREATER
using MelonLoader.Modules;
using System;
using System.Diagnostics;
using System.IO;
using MelonLoader.Utils;

namespace MelonLoader.InternalUtils
{
    internal static class Il2CppAssemblyGenerator
    {
        public static readonly MelonModule.Info moduleInfo = new MelonModule.Info(
            $"{MelonEnvironment.GameRootDirectory}{Path.DirectorySeparatorChar}MelonLoader{Path.DirectorySeparatorChar}Dependencies{Path.DirectorySeparatorChar}Il2CppAssemblyGenerator{Path.DirectorySeparatorChar}Il2CppAssemblyGenerator.dll"
            , () => !MelonUtils.IsGameIl2Cpp());

        internal static bool Run()
        {
            // Cpp2IL and its libraries exist only in the generator's own folder, and Mono does not probe the folder of
            // the assembly that references them. Lowest priority: anything that also exists in net8 must come from
            // there, so that MelonLoader and the generator share one copy.
            string folder = Path.GetDirectoryName(moduleInfo.fullPath);
            Resolver.MelonAssemblyResolver.AddSearchDirectory(folder, 1);

            if (MelonUtils.IsGameIl2Cpp() && IsUpToDate(folder))
            {
                MelonLogger.Msg("Assembly is up to date. No Generation Needed.");
                return true;
            }

            var module = MelonModule.Load(moduleInfo);
            if (module == null)
                return true;

            Fixes.Il2CppInteropGeneratorFixes.Install();

            MelonLogger.MsgDirect("Loading Il2CppAssemblyGenerator...");
            if (MelonUtils.IsWindows)
            {
                IntPtr windowHandle = Process.GetCurrentProcess().MainWindowHandle;
                BootstrapInterop.DisableCloseButton(windowHandle);
            }
            var ret = module.SendMessage("Run");
            
            if (MelonUtils.IsWindows)
            {
                IntPtr windowHandle = Process.GetCurrentProcess().MainWindowHandle;
                BootstrapInterop.EnableCloseButton(windowHandle);
            }
            return ret is 0;
        }

        // Loading the generator and asking its web service only to find that nothing changed takes a good part of a
        // normal launch. --melonloader.agfalwayscheck restores that.
        private static bool IsUpToDate(string folder)
        {
            if (MelonLaunchOptions.Il2CppAssemblyGenerator.AlwaysCheck || MelonLaunchOptions.Il2CppAssemblyGenerator.HasOverrides)
                return false;
            try
            {
                string reason = GenerationStamp.Read(folder, MelonEnvironment.Il2CppAssembliesDirectory, UnityInformationHandler.EngineVersion.ToString(), DateTime.UtcNow);
                if (reason != null) MelonLogger.Msg($"The assembly generator has to check the game: {reason}.");
                return reason == null;
            }
            catch (Exception e) // unreadable files: let the generator decide
            {
                MelonLogger.Warning($"Could not verify the generated assemblies, the generator will: {e.Message}");
                return false;
            }
        }
    }
}
#endif