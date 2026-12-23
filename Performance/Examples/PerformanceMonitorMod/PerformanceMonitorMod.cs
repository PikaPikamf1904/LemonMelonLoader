using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using MelonLoader;
using MelonLoader.Performance.Configuration;
using MelonLoader.Performance.Diagnostics;
using MelonLoader.Performance.Interop;
using MelonLoader.Performance.Memory;
using MelonLoader.Performance.Scheduling;
using MelonLoader.Utils;

[assembly: MelonInfo(typeof(LemonPerformance.Example.PerformanceMonitorMod), "LemonPerformanceMonitor", "0.1.0", "LemonLoader contributors")]

namespace LemonPerformance.Example
{
    /// <summary>
    /// Example integration of MelonLoader.Performance. Measures frame time between OnUpdate calls, samples GC and
    /// thermal state at a low rate, and publishes an adaptive workload scale other mods can read. It logs one line per
    /// telemetry interval and never changes game behavior itself. All modules are off by default; enable them in
    /// UserData/MelonPreferences.cfg under [LemonPerformance].
    /// </summary>
    public sealed class PerformanceMonitorMod : MelonMod
    {
        /// <summary>Workload scale in [MinWorkloadScale, 1] for mods that opt in; 1 when adaptive workload is off.</summary>
        public static double WorkloadScale { get; private set; } = 1.0;

        /// <summary>Latest frame statistics (empty until the first telemetry interval).</summary>
        public static FrameTimeStatistics LastFrameStats { get; private set; }

        private readonly PerformanceSettings settings = new();
        private FrameTimeTracker frames;
        private GcMonitor gc;
        private GcSnapshot lastGc;
        private IThermalSource thermal = NullThermalSource.Instance;
        private AdaptiveWorkloadGovernor governor;
        private long lastFrameTimestamp, lastTelemetryTimestamp;
        private CpuUsageSampler cpu;
        private SessionRecorder session;
        private long sessionStart;
        private MelonPreferences_Entry<double> renderScale;
        private MelonPreferences_Entry<int> antiAliasing, targetFrameRate;
        private bool renderingApplied;

        public override void OnInitializeMelon()
        {
            var cat = MelonPreferences.CreateCategory("LemonPerformance", "Lemon Performance Monitor");
            settings.FrameTimeTracking = cat.CreateEntry("FrameTimeTracking", false, description: "Record frame times and log p50/p95/p99.").Value;
            settings.FrameTimeWindow = cat.CreateEntry("FrameTimeWindow", 600, description: "Frames kept for statistics.").Value;
            settings.GcTelemetry = cat.CreateEntry("GcTelemetry", false, description: "Log allocation rate and GC counts.").Value;
            settings.TelemetryIntervalSeconds = cat.CreateEntry("TelemetryIntervalSeconds", 1.0, description: "Seconds between telemetry samples.").Value;
            settings.ThermalMonitoring = cat.CreateEntry("ThermalMonitoring", false, description: "Read PowerManager thermal status via JNI (Android 10+).").Value;
            settings.AdaptiveWorkload = cat.CreateEntry("AdaptiveWorkload", false, description: "Publish WorkloadScale from frame time, thermal and memory signals.").Value;
            settings.TargetFrameMs = cat.CreateEntry("TargetFrameMs", 1000.0 / 60.0, description: "Frame-time budget for AdaptiveWorkload.").Value;
            settings.MinWorkloadScale = cat.CreateEntry("MinWorkloadScale", 0.25, description: "Lowest WorkloadScale.").Value;

            var cpuTelemetry = cat.CreateEntry("CpuTelemetry", false, description: "Log CPU use (cores) and memory in RAM.").Value;
            var recordSession = cat.CreateEntry("RecordSession", false, description: "Save every frame time to UserData/LemonPerformance/ for tools/perf/compare-sessions.py.").Value;
            var sessionLabel = cat.CreateEntry("SessionLabel", "", description: "Text stored in the recording, for example the map and round.").Value;
            renderScale = cat.CreateEntry("RenderScale", 0.0, description: "Picture resolution relative to the screen, 0.25 to 1; 0 leaves it alone. Looks blurrier, plays the same.");
            antiAliasing = cat.CreateEntry("AntiAliasing", -1, description: "Edge smoothing samples: 0, 2, 4 or 8; -1 leaves it alone.");
            targetFrameRate = cat.CreateEntry("TargetFrameRate", 0, description: "Frame rate limit; 0 leaves it alone.");

            var errors = settings.Validate();
            if (errors.Count > 0)
            {
                LoggerInstance.Warning("Invalid [LemonPerformance] settings, monitor disabled: " + string.Join(" ", errors));
                settings.FrameTimeTracking = settings.GcTelemetry = settings.ThermalMonitoring = settings.AdaptiveWorkload = false;
                return;
            }

            if (settings.FrameTimeTracking || settings.AdaptiveWorkload)
                frames = new FrameTimeTracker(settings.FrameTimeWindow);
            if (settings.GcTelemetry || settings.AdaptiveWorkload)
            {
                gc = new GcMonitor();
                lastGc = GcMonitor.Sample();
            }
            if (settings.ThermalMonitoring)
            {
                var source = new AndroidThermalSource();
                thermal = source.Available ? source : NullThermalSource.Instance;
                LoggerInstance.Msg(source.Available
                    ? $"Thermal monitoring active (SDK {source.SdkInt})."
                    : $"Thermal monitoring unavailable (SDK {source.SdkInt}); continuing without it.");
            }
            if (cpuTelemetry || recordSession)
                cpu = new CpuUsageSampler();
            if (recordSession)
                StartSession(sessionLabel);
            if (settings.AdaptiveWorkload)
                governor = new AdaptiveWorkloadGovernor(settings.TargetFrameMs, settings.MinWorkloadScale);
        }

        // Only this callback is overridden, so the loader subscribes this mod to OnUpdate alone.
        public override void OnUpdate()
        {
            if (!renderingApplied)
            {
                renderingApplied = true;
                ApplyRendering();
            }
            if (frames == null && gc == null && cpu == null && thermal is NullThermalSource)
                return;

            var now = Stopwatch.GetTimestamp();
            if (lastFrameTimestamp != 0)
            {
                var milliseconds = (now - lastFrameTimestamp) * 1000.0 / Stopwatch.Frequency;
                frames?.Record(milliseconds);
                session?.Record(milliseconds);
            }
            lastFrameTimestamp = now;

            if (lastTelemetryTimestamp == 0)
                lastTelemetryTimestamp = now;
            if (now - lastTelemetryTimestamp < settings.TelemetryIntervalSeconds * Stopwatch.Frequency)
                return;
            lastTelemetryTimestamp = now;
            Telemetry();
        }

        private void Telemetry()
        {
            var stats = frames?.GetStatistics() ?? default;
            LastFrameStats = stats;

            var memory = MemoryPressureLevel.Unknown;
            string gcText = null;
            if (gc != null)
            {
                var snap = GcMonitor.Sample();
                memory = gc.Classify(snap);
                gcText = $"{new GcDelta(lastGc, snap)} heap={snap.HeapSizeBytes / 1048576.0:F1}MiB pressure={memory}";
                lastGc = snap;
            }

            var status = thermal.GetStatus();
            if (governor != null && stats.SampleCount > 0)
                WorkloadScale = governor.Evaluate(stats.P95Ms, status, memory);

            var line = settings.FrameTimeTracking && stats.SampleCount > 0 ? $"frames {stats}" : "";
            if (settings.GcTelemetry && gcText != null) line += " | gc " + gcText;
            if (settings.ThermalMonitoring) line += $" | thermal {status} headroom={thermal.GetHeadroom(10):F2}";
            if (cpu != null)
            {
                var cores = cpu.Sample();
                var resident = cpu.WorkingSetBytes;
                line += $" | cpu {cores:F2} cores ram={resident / 1048576.0:F0}MiB";
                if (session != null)
                    SaveSession(new SessionSample(cores, resident, GC.GetTotalMemory(false), GC.GetTotalAllocatedBytes(false), GC.CollectionCount(0), (int)status));
            }
            if (governor != null) line += $" | scale {WorkloadScale:F2}";
            if (line.Length > 0)
                LoggerInstance.Msg(line.TrimStart(' ', '|'));
        }

        private void StartSession(string label)
        {
            try
            {
                var folder = Path.Combine(MelonEnvironment.UserDataDirectory, "LemonPerformance");
                Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, $"session-{DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.csv");
                session = new SessionRecorder(new StreamWriter(file), label);
                sessionStart = Stopwatch.GetTimestamp();
                LoggerInstance.Msg($"Recording frame times to {file}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LoggerInstance.Warning($"Not recording: {e.Message}"); }
        }

        private void SaveSession(in SessionSample sample)
        {
            try { session.Flush((Stopwatch.GetTimestamp() - sessionStart) / (double)Stopwatch.Frequency, sample); }
            catch (IOException e)
            {
                LoggerInstance.Warning($"Recording stopped: {e.Message}");
                session = null;
            }
        }

        private void ApplyRendering()
        {
            void Apply(string name, bool wanted, Func<string> change)
            {
                if (!wanted)
                    return;
                try { LoggerInstance.Msg($"rendering {change()}"); }
                catch (Exception e) { LoggerInstance.Warning($"rendering {name} not available: {(e is System.Reflection.TargetInvocationException ? e.InnerException : e).Message}"); }
            }
            Apply("RenderScale", renderScale.Value is >= 0.25 and <= 1, () => RenderingOptions.RenderScale(renderScale.Value));
            Apply("AntiAliasing", antiAliasing.Value is 0 or 2 or 4 or 8, () => RenderingOptions.AntiAliasing(antiAliasing.Value));
            Apply("TargetFrameRate", targetFrameRate.Value is >= 15 and <= 240, () => RenderingOptions.TargetFrameRate(targetFrameRate.Value));
        }

        public override void OnDeinitializeMelon()
        {
            session?.Dispose();
            cpu?.Dispose();
            (thermal as IDisposable)?.Dispose();
        }
    }
}
