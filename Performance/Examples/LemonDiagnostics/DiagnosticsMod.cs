using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using HarmonyLib;
using MelonLoader;
using MelonLoader.InternalUtils;
using MelonLoader.Utils;

[assembly: MelonInfo(typeof(LemonDiagnostics.DiagnosticsMod), "LemonDiagnostics", "0.1.0", "LemonLoader contributors")]
[assembly: MelonGame]

namespace LemonDiagnostics
{
    /// <summary>
    /// Shows which parts of the mod environment work in the running game: lifecycle callbacks, Harmony, scenes, overlay,
    /// and the desktop-only calls that existing mods make. It only observes: no game value is changed, no save data is
    /// opened and nothing is sent anywhere. Results go to the log (lines starting with "diag ") and to
    /// UserData/LemonDiagnostics/report.txt. Game types are found at run time, so the same file works in any IL2CPP game.
    /// </summary>
    public sealed class DiagnosticsMod : MelonMod
    {
        private const double ReportSeconds = 10;

        private MelonPreferences_Entry<bool> overlay;
        private string reportPath;
        private readonly StringBuilder report = new();
        private int updates, lateUpdates, fixedUpdates, guiCalls, scenes;
        private long firstUpdate, lastReport, lastFrame, worstFrame;
        private int updatesAtReport;
        private string overlayText = "LemonDiagnostics";
        private Action<string> drawOverlay;
        private bool overlayTried;
        private static int il2cppPostfixCalls;

        public override void OnEarlyInitializeMelon() => Line("callback early-initialize");

        public override void OnInitializeMelon()
        {
            var category = MelonPreferences.CreateCategory("LemonDiagnostics", "Lemon Diagnostics");
            overlay = category.CreateEntry("Overlay", true, description: "Draw frame rate and callback counts on the screen.");
            Line("callback initialize");

            Line($"game {UnityInformationHandler.GameDeveloper} / {UnityInformationHandler.GameName} {UnityInformationHandler.GameVersion}");
            Line($"unity {UnityInformationHandler.EngineVersion}");
            Line($"runtime {RuntimeInformation.FrameworkDescription} {RuntimeInformation.ProcessArchitecture} cores={Environment.ProcessorCount}");
            Line($"loader {typeof(MelonMod).Assembly.GetName().Version} platform={MelonUtils.CurrentPlatform} wine={MelonUtils.IsUnderWineOrSteamProton()}");
            Line($"mod-binary {RuntimeInformation.FrameworkDescription.Split(' ')[0]} built for {typeof(DiagnosticsMod).Assembly.GetCustomAttribute<System.Runtime.Versioning.TargetFrameworkAttribute>()?.FrameworkName}");

            Probe("user-data", () =>
            {
                var folder = Path.Combine(MelonEnvironment.UserDataDirectory, "LemonDiagnostics");
                Directory.CreateDirectory(folder);
                reportPath = Path.Combine(folder, "report.txt");
                File.WriteAllText(reportPath, "");
                return "writable";
            });
            Probe("command-line", () => $"{Environment.GetCommandLineArgs().Length} arguments");
            Probe("documents-folder", () => $"\"{Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)}\"");
            Probe("culture", () => $"\"{CultureInfo.CurrentCulture.Name}\" {1.5.ToString(CultureInfo.CurrentCulture)}");
            Probe("dynamic-code", () => Expression.Lambda<Func<int>>(Expression.Add(Expression.Constant(40), Expression.Constant(2))).Compile()() == 42 ? "expression trees compile" : throw new Exception("wrong result"));
            // What desktop mods do on Windows. The useful answer here is a clean exception instead of a crash.
            Expect<DllNotFoundException>("windows-call", () => GetProcessHeap());
            Expect<System.ComponentModel.Win32Exception>("start-program", () => Process.Start(new ProcessStartInfo("cmd.exe") { UseShellExecute = false }));
            Probe("harmony-managed", HarmonyManaged);
        }

        public override void OnLateInitializeMelon()
        {
            Line("callback late-initialize");
            Probe("harmony-il2cpp", HarmonyIl2Cpp);
        }

        public override void OnSceneWasLoaded(int buildIndex, string sceneName)
        {
            scenes++;
            Line($"callback scene-loaded {buildIndex} \"{sceneName}\"");
        }

        public override void OnSceneWasInitialized(int buildIndex, string sceneName) => Line($"callback scene-initialized {buildIndex} \"{sceneName}\"");

        public override void OnUpdate()
        {
            var now = Stopwatch.GetTimestamp();
            if (updates++ == 0)
            {
                firstUpdate = lastReport = lastFrame = now;
                Line("callback first-update");
            }
            worstFrame = Math.Max(worstFrame, now - lastFrame);
            lastFrame = now;
            if (now - lastReport < ReportSeconds * Stopwatch.Frequency)
                return;

            var seconds = (now - lastReport) / (double)Stopwatch.Frequency;
            var fps = (updates - updatesAtReport) / seconds;
            overlayText = FormattableString.Invariant($"{fps:F1} fps, worst {worstFrame * 1000.0 / Stopwatch.Frequency:F0} ms, heap {GC.GetTotalMemory(false) / 1048576} MB");
            Line(FormattableString.Invariant($"frames up={(now - firstUpdate) / (double)Stopwatch.Frequency:F0}s update={updates} late={lateUpdates} fixed={fixedUpdates} gui={guiCalls} scenes={scenes} il2cpp-postfix={il2cppPostfixCalls} | {overlayText}"));
            updatesAtReport = updates;
            worstFrame = 0;
            lastReport = now;
        }

        public override void OnLateUpdate() => lateUpdates++;
        public override void OnFixedUpdate() => fixedUpdates++;

        public override void OnGUI()
        {
            guiCalls++;
            if (!overlay.Value)
                return;
            if (!overlayTried)
            {
                overlayTried = true;
                Probe("overlay", FindOverlay);
            }
            if (drawOverlay == null)
                return;
            try { drawOverlay(overlayText); }
            catch (Exception e)
            {
                drawOverlay = null;
                Line($"probe overlay FAIL {Describe(e)}");
            }
        }

        public override void OnApplicationQuit() => Line("callback application-quit");
        public override void OnPreferencesSaved() => Line("callback preferences-saved");

        private static Type GameType(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name, false)).FirstOrDefault(t => t != null)
            ?? throw new TypeLoadException($"{name} is not in this game");

        // GUI.Label(Rect, string) as a compiled delegate; many games strip the immediate-mode GUI.
        private string FindOverlay()
        {
            // The GUI assembly is only loaded once something uses it.
            Assembly.Load("UnityEngine.IMGUIModule");
            Type gui = GameType("UnityEngine.GUI"), rect = GameType("UnityEngine.Rect");
            var label = gui.GetMethod("Label", new[] { rect, typeof(string) }) ?? throw new MissingMethodException("GUI.Label(Rect, string)");
            var text = Expression.Parameter(typeof(string));
            var area = Expression.New(rect.GetConstructor(new[] { typeof(float), typeof(float), typeof(float), typeof(float) })!,
                Expression.Constant(24f), Expression.Constant(24f), Expression.Constant(900f), Expression.Constant(60f));
            var draw = Expression.Lambda<Action<string>>(Expression.Call(label, area, text), text).Compile();
            draw(overlayText);
            drawOverlay = draw;
            return "GUI.Label drawn";
        }

        private string HarmonyManaged()
        {
            var target = typeof(DiagnosticsMod).GetMethod(nameof(Target), BindingFlags.NonPublic | BindingFlags.Static);
            HarmonyInstance.Patch(target, postfix: new HarmonyMethod(typeof(DiagnosticsMod), nameof(TargetPostfix)));
            var result = Target(20);
            return result == 42 ? "postfix changed the result" : throw new Exception($"expected 42, got {result}");
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static int Target(int x) => x + 1;
        private static void TargetPostfix(ref int __result) => __result *= 2;

        // Patches a read-only getter of the game's own Unity code: the kind of patch every gameplay mod depends on.
        private string HarmonyIl2Cpp()
        {
            var getter = AccessTools.PropertyGetter(GameType("UnityEngine.Time"), "frameCount") ?? throw new MissingMethodException("Time.frameCount");
            HarmonyInstance.Patch(getter, postfix: new HarmonyMethod(typeof(DiagnosticsMod), nameof(FrameCountPostfix)));
            var before = il2cppPostfixCalls;
            var frame = getter.Invoke(null, null);
            return il2cppPostfixCalls > before ? $"postfix ran, frame {frame}" : throw new Exception("the patch was applied but did not run");
        }

        private static void FrameCountPostfix() => il2cppPostfixCalls++;

        private void Probe(string name, Func<string> probe)
        {
            string result;
            try { result = "OK " + probe(); }
            catch (Exception e) { result = "FAIL " + Describe(e); }
            Line($"probe {name} {result}");
        }

        private void Expect<T>(string name, Action action) where T : Exception
        {
            string result;
            try { action(); result = "OK available"; }
            catch (T e) { result = $"OK not available, reported as {e.GetType().Name}"; }
            catch (Exception e) { result = "FAIL " + Describe(e); }
            Line($"probe {name} {result}");
        }

        private static string Describe(Exception e)
        {
            while (e is TargetInvocationException or TypeInitializationException && e.InnerException != null) e = e.InnerException;
            return $"{e.GetType().Name}: {e.Message.Split('\n')[0]}";
        }

        private void Line(string text)
        {
            LoggerInstance.Msg("diag " + text);
            report.Append(text).Append('\n');
            if (reportPath == null)
                return;
            try { File.AppendAllText(reportPath, report.ToString()); report.Clear(); }
            catch (IOException) { reportPath = null; }
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetProcessHeap();
    }
}
