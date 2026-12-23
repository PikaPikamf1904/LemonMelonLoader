using System;
using System.Collections.Generic;
using System.IO;

namespace MelonLoader
{
    public static class MelonLaunchOptions
    {
        private static Dictionary<string, Action> WithoutArg = new Dictionary<string, Action>();
        private static Dictionary<string, Action<string>> WithArg = new Dictionary<string, Action<string>>();
        private static string[] _cmd;

         /// <summary>
         /// Dictionary of all Arguments with value (if found) that were not used by MelonLoader
         /// <para>
         /// <b>Key</b> is the argument, <b>Value</b> is the value for the argument, <c>null</c> if not found
         /// </para>
         /// </summary>
        public static Dictionary<string, string> ExternalArguments { get; private set; } = new Dictionary<string, string>();
        public static Dictionary<string, string> InternalArguments { get; private set; } = new Dictionary<string, string>();

        /// <summary>
        /// Array of All Command Line Arguments
        /// </summary>
        public static string[] CommandLineArgs
        {
            get
            {
                if (_cmd == null)
                    _cmd = Environment.GetCommandLineArgs();
                return _cmd;
            }
        }

        static MelonLaunchOptions()
        {
            Core.Setup();
            Console.Setup();
            Cpp2IL.Setup();
            Il2CppAssemblyGenerator.Setup();
            Logger.Setup();
        }

        internal const string FileName = "LaunchOptions.txt";

        /// <summary>
        /// Adds the options of a text file, one per line, with a value after "="; "#" starts a comment line. Android starts
        /// apps without a command line. Bootstrap reads the same file (launch_options.rs). Call before <see cref="Load"/>.
        /// </summary>
        internal static void AddFile(string path)
        {
            string[] lines;
            try
            {
                if (!File.Exists(path))
                    return;
                lines = File.ReadAllLines(path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return; } // start without them

            var all = new List<string>(CommandLineArgs);
            foreach (string line in lines)
            {
                string option = line.Trim();
                if (option.Length > 0 && option[0] != '#')
                    all.Add(option);
            }
            _cmd = all.ToArray();
        }

        internal static void Load()
        {
            LemonEnumerator<string> argEnumerator = new LemonEnumerator<string>(CommandLineArgs);
            while (argEnumerator.MoveNext())
            {
                string fullcmd = argEnumerator.Current;
                if (string.IsNullOrEmpty(fullcmd))
                    continue;

                // Parse Prefix
                string noPrefixCmd = fullcmd;
                if (noPrefixCmd.StartsWith("--"))
                    noPrefixCmd = noPrefixCmd.Remove(0, 2);
                else if (noPrefixCmd.StartsWith("-"))
                    noPrefixCmd = noPrefixCmd.Remove(0, 1);
                else
                {
                    // Unknown Command, Add it to Dictionary
                    ExternalArguments[noPrefixCmd] = null;
                    continue;
                }

                // Parse Argumentless Commands
                if (WithoutArg.TryGetValue(noPrefixCmd, out Action withoutArgFunc))
                {
                    InternalArguments[noPrefixCmd] = null;
                    withoutArgFunc();
                    continue;
                }

                // Parse Argument
                string cmdArg = null;
                if (noPrefixCmd.Contains("="))
                {
                    string[] split = noPrefixCmd.Split(new[] { '=' }, 2);
                    noPrefixCmd = split[0];
                    cmdArg = split[1];
                }
                else if (argEnumerator.Peek(out string nextToken)
                    && !string.IsNullOrEmpty(nextToken)
                    && !nextToken.StartsWith("-"))
                {
                    // The value is the following token, so consume it.
                    cmdArg = nextToken;
                    argEnumerator.MoveNext();
                }

                if (string.IsNullOrEmpty(cmdArg))
                {
                    // Unknown Command, Add it to Dictionary
                    ExternalArguments[noPrefixCmd] = null;
                    continue;
                }

                // Parse Argument Commands
                if (WithArg.TryGetValue(noPrefixCmd, out Action<string> withArgFunc))
                {
                    InternalArguments[noPrefixCmd] = cmdArg;
                    withArgFunc(cmdArg);
                    continue;
                }

                // Unknown Command with Argument, Add it to Dictionary
                ExternalArguments[noPrefixCmd] = cmdArg;
            }
        }

        #region Args

        public static class Core
        {
            public enum LoadModeEnum
            {
                NORMAL,
                DEV,
                BOTH
            }

            public static LoadModeEnum LoadMode_Plugins { get; internal set; }
            public static LoadModeEnum LoadMode_Mods { get; internal set; }
            public static bool QuitFix { get; internal set; }
            public static bool StartScreen { get; internal set; } = true;
            public static string UnityVersion { get; internal set; }
            public static bool IsDebug { get; internal set; }
            public static bool UserWantsDebugger { get; internal set; }

            /// <summary>
            /// When true, every Melon subscribes OnUpdate/OnLateUpdate/OnGUI/OnFixedUpdate even when it does not override them (pre-0.6.6-perf behavior).
            /// </summary>
            public static bool LegacyFrameCallbacks { get; internal set; }

            /// <summary>Do not save preferences when Android puts the app in the background, only on quit.</summary>
            public static bool NoSaveOnPause { get; internal set; }

            /// <summary>
            /// When true, Il2CppInterop's class-injection hook finders run unmodified (no AArch64 tail-call-aware resolver,
            /// no rejection of thunk/epilogue targets, no stripped-libunity check). See Fixes/Il2CppInteropHookFinderFixes.cs.
            /// </summary>
            public static bool LegacyIl2CppHookFinders { get; internal set; }

            internal static void Setup()
            {
                WithoutArg["quitfix"] = () => QuitFix = true;
                WithoutArg["melonloader.disablestartscreen"] = () => StartScreen = false;
                WithArg["melonloader.loadmodeplugins"] = (string arg) =>
                {
                    if (int.TryParse(arg, out int valueint))
                        LoadMode_Plugins = (LoadModeEnum)MelonUtils.Clamp(valueint, (int)LoadModeEnum.NORMAL, (int)LoadModeEnum.BOTH);
                };
                WithArg["melonloader.loadmodemods"] = (string arg) =>
                {
                    if (int.TryParse(arg, out int valueint))
                        LoadMode_Mods = (LoadModeEnum)MelonUtils.Clamp(valueint, (int)LoadModeEnum.NORMAL, (int)LoadModeEnum.BOTH);
                };
                WithArg["melonloader.unityversion"] = (string arg) => UnityVersion = arg;
                WithoutArg["melonloader.debug"] = () => IsDebug = true;
                WithoutArg["melonloader.launchdebugger"] = () => UserWantsDebugger = true;
                WithoutArg["melonloader.legacyframecallbacks"] = () => LegacyFrameCallbacks = true;
                WithoutArg["melonloader.nosaveonpause"] = () => NoSaveOnPause = true;
                WithoutArg["melonloader.legacyil2cpphookfinders"] = () => LegacyIl2CppHookFinders = true;
            }
        }

        public static class Console
        {
            public enum DisplayMode
            {
                NORMAL,
                MAGENTA,
                RAINBOW,
                RANDOMRAINBOW,
                LEMON
            };

            public static DisplayMode Mode { get; internal set; }
            public static bool CleanUnityLogs { get; internal set; } = true;
            public static bool ShouldSetTitle { get; internal set; } = true;
            public static bool AlwaysOnTop { get; internal set; }
            public static bool ShouldHide { get; internal set; }
            public static bool HideWarnings { get; internal set; }

            internal static void Setup()
            {
                WithoutArg["melonloader.disableunityclc"] = () => CleanUnityLogs = false;
                WithoutArg["melonloader.consoledst"] = () => ShouldSetTitle = false;
                WithoutArg["melonloader.consoleontop"] = () => AlwaysOnTop = true;
                WithoutArg["melonloader.hideconsole"] = () => ShouldHide = true;
                WithoutArg["melonloader.hidewarnings"] = () => HideWarnings = true;

                WithArg["melonloader.consolemode"] = (string arg) =>
                {
                    if (int.TryParse(arg, out int valueint))
                        Mode = (DisplayMode)MelonUtils.Clamp(valueint, (int)DisplayMode.NORMAL, (int)DisplayMode.LEMON);
                };
            }
        }

        public static class Cpp2IL
        {
            public static bool CallAnalyzer { get; internal set; }
            public static bool NativeMethodDetector { get; internal set; }

            internal static void Setup()
            {
                WithoutArg["cpp2il.callanalyzer"] = () => CallAnalyzer = true;
                WithoutArg["cpp2il.nativemethoddetector"] = () => NativeMethodDetector = true;
            }
        }

        public static class Il2CppAssemblyGenerator
        {
            public static bool ForceRegeneration { get; internal set; }
            public static bool OfflineMode { get; internal set; }
            public static string ForceVersion_Dumper { get; internal set; }
            public static string ForceRegex { get; internal set; }

            /// <summary>Load the generator and contact its web service on every launch, as before.</summary>
            public static bool AlwaysCheck { get; internal set; }

            internal static bool HasOverrides => ForceRegeneration || !string.IsNullOrEmpty(ForceVersion_Dumper) || !string.IsNullOrEmpty(ForceRegex);

            internal static void Setup()
            {
                WithoutArg["melonloader.agfoffline"] = () => OfflineMode = true;
                WithoutArg["melonloader.agfregenerate"] = () => ForceRegeneration = true;
                WithoutArg["melonloader.agfalwayscheck"] = () => AlwaysCheck = true;
                WithArg["melonloader.agfvdumper"] = (string arg) => ForceVersion_Dumper = arg;
                WithArg["melonloader.agfregex"] = (string arg) => ForceRegex = arg;
            }
        }

        public static class Logger
        {
            public static int MaxLogs { get; internal set; } = 10;
            public static int MaxWarnings { get; internal set; } = 10;
            public static int MaxErrors { get; internal set; } = 10;

            internal static void Setup()
            {
                WithArg["melonloader.maxlogs"] = (string arg) =>
                {
                    if (int.TryParse(arg, out int valueint))
                        MaxLogs = valueint;
                };
                WithArg["melonloader.maxwarnings"] = (string arg) =>
                {
                    if (int.TryParse(arg, out int valueint))
                        MaxWarnings = valueint;
                };
                WithArg["melonloader.maxerrors"] = (string arg) =>
                {
                    if (int.TryParse(arg, out int valueint))
                        MaxErrors = valueint;
                };
            }
        }

        #endregion Args
    }
}
