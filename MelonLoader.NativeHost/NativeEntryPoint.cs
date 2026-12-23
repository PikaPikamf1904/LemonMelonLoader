using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace MelonLoader.NativeHost
{
    public static class NativeEntryPoint
    {
        internal static HostExports Exports;

        private static bool _failed;

        /// <summary>
        /// Turns MelonLoader off for this launch; the remaining stages are skipped and the game continues without mods.
        /// The process must not be ended here: Environment.Exit runs native exit() on Unity's thread, where GameActivity's
        /// static destructor calls DeleteGlobalRef with another thread's JNIEnv. CheckJNI aborts on that and the abort
        /// waits for the UI thread, which waits for Unity's thread, so the app stays on a black screen forever.
        /// The Bootstrap's startup indicator recognises the last line (startup_status.rs, DISABLED_MARKER).
        /// </summary>
        private static void Disable(string stage, object reason)
        {
            _failed = true;
            WriteLine($"[NewEntryPoint] Caught exception invoking {stage}! {reason}");
            WriteLine("[NewEntryPoint] MelonLoader is disabled for this launch; the game continues without mods.");
        }

        [UnmanagedCallersOnly]
        unsafe static void LoadStage1(HostImports* imports)
        {
            WriteLine("[NewEntryPoint] Passing ptr to LoadAssemblyAndGetFuncPtr back to host...");
            imports->LoadAssemblyAndGetPtr = &StereoHostingApi.LoadAssemblyAndGetFuncPtr;
        }


        [UnmanagedCallersOnly]
        unsafe static void LoadStage2(HostImports* imports, HostExports* exports)
        {
            WriteLine("[NewEntryPoint] Configuring imports...");

            imports->Initialize = &Initialize;
            imports->PreStart = &PreStart;
            imports->Start = &Start;

            Exports = *exports;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static void Initialize()
        {
            bool isDefaultAlc = AssemblyLoadContext.Default == AssemblyLoadContext.GetLoadContext(Assembly.GetExecutingAssembly());
            WriteLine($"[NewEntryPoint] Initializing. In default load context: {isDefaultAlc}");

            AssemblyLoadContext.Default.Resolving += OnResolveAssembly;

            //Have to invoke through a proxy so that we don't load MelonLoader.dll before the above line
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                MelonLoaderInvoker.Initialize();
                WriteLine($"[NewEntryPoint] Initialize done in {sw.ElapsedMilliseconds} ms");
            } catch(Exception ex)
            {
                Disable("Initialize", ex);
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] {typeof(CallConvStdcall)})]
        static void PreStart()
        {
            if (_failed)
                return;

            WriteLine("[NewEntryPoint] PreStarting (Il2Cpp assembly generation runs here).");

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                int result = MelonLoaderInvoker.PreStart();
                WriteLine($"[NewEntryPoint] PreStart done in {sw.ElapsedMilliseconds} ms");
                if (result != 0)
                    Disable("PreStart", $"It returned {result}; the reason is in Latest.log.");
            } catch(Exception ex)
            {
                Disable("PreStart", ex);
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static void Start()
        {
            if (_failed)
                return;

            WriteLine("[NewEntryPoint] Starting.");

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                int result = MelonLoaderInvoker.Start();
                WriteLine($"[NewEntryPoint] Start done in {sw.ElapsedMilliseconds} ms");
                if (result != 0)
                    Disable("Start", $"It returned {result}; the reason is in Latest.log.");
            }
            catch (Exception ex)
            {
                Disable("Start", ex);
            }
        }

        private static Assembly? OnResolveAssembly(AssemblyLoadContext alc, AssemblyName name)
        {
            var ourDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!;

            var potentialDllPath = Path.Combine(ourDir, name.Name + ".dll");
            if (File.Exists(potentialDllPath))
                return alc.LoadFromAssemblyPath(potentialDllPath);

            return null;
        }

        [DllImport("libBootstrap.so", EntryPoint = "melonloader_print_string")]
        internal static extern void WriteLine(string msg);
    }
}