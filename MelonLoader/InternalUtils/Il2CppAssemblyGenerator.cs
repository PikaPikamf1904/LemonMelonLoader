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
            Resolver.MelonAssemblyResolver.AddSearchDirectory(Path.GetDirectoryName(moduleInfo.fullPath), 1);

            var module = MelonModule.Load(moduleInfo);
            if (module == null)
                return true;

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
    }
}
#endif