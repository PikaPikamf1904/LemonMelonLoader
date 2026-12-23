using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Text;
using LemonBench.Micro;
using LemonBench.Workload;
using MelonLoader.Performance.Diagnostics;

namespace LemonBench
{
    /// <summary>
    /// Usage: LemonBench [--agents 1000,5000,...] [--frames-scale 1.0] [--variants baseline,optimized,optimized-mt]
    ///                   [--sustained-seconds 0] [--micro] [--out results.md]
    ///                   [--syscall-probe PATH BUFFER LEN LINES]
    /// Runs on the host. These are desktop/server measurements, not Android device results.
    /// </summary>
    public static class Program
    {
        private sealed class RunResult
        {
            public string Variant;
            public int Agents, Frames;
            public double InitMs;
            public FrameTimeStatistics Stats;
            public double OpsPerSec, CpuCores, AllocBytesPerFrame;
            public int Gc0, Gc1, Gc2;
            public long PeakWorkingSet, ManagedHeapAfter;
            public ulong Checksum;
            public long DistanceChecks;
        }

        public static int Main(string[] args)
        {
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
            var opts = ParseArgs(args);

            if (opts.TryGetValue("syscall-probe", out var probe))
            {
                var p = probe.Split('|');
                LoaderMicroBenchmarks.LogWriterForSyscallCount(p[0], int.Parse(p[1]), int.Parse(p[2]), int.Parse(p[3]));
                return 0;
            }

            var agentCounts = (opts.GetValueOrDefault("agents") ?? "1000,5000,10000,25000,50000").Split(',').Select(int.Parse).ToArray();
            var variants = (opts.GetValueOrDefault("variants") ?? "baseline,optimized,optimized-mt").Split(',');
            var scale = double.Parse(opts.GetValueOrDefault("frames-scale") ?? "1");
            var sustained = double.Parse(opts.GetValueOrDefault("sustained-seconds") ?? "0");
            var outPath = opts.GetValueOrDefault("out");

            var md = new StringBuilder();
            md.AppendLine("# LemonBench results (host machine, not Android)");
            md.AppendLine();
            md.AppendLine($"- Date (UTC): {DateTime.UtcNow:yyyy-MM-dd HH:mm}");
            md.AppendLine($"- Runtime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}, {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}, GC server={GCSettings.IsServerGC}");
            md.AppendLine($"- OS: {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, logical CPUs: {Environment.ProcessorCount}");
            md.AppendLine();

            var results = new List<RunResult>();
            var allMatch = true;
            md.AppendLine("## Simulation workload");
            md.AppendLine();
            md.AppendLine("| Agents | Variant | Frames | Init ms | Avg ms | p50 ms | p95 ms | p99 ms | Max ms | Sim ops/s | CPU cores | Alloc B/frame | GC0/1/2 | Peak WS MiB | Checksum |");
            md.AppendLine("|---:|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---|");
            foreach (var agents in agentCounts)
            {
                var frames = Math.Max(5, (int)(FramesFor(agents) * scale));
                ulong? reference = null;
                foreach (var v in variants)
                {
                    var r = RunWorkload(v, agents, frames);
                    results.Add(r);
                    reference ??= r.Checksum;
                    var match = r.Checksum == reference;
                    allMatch &= match;
                    md.AppendLine($"| {agents} | {v} | {frames} | {r.InitMs:F1} | {r.Stats.AverageMs:F3} | {r.Stats.MedianMs:F3} | {r.Stats.P95Ms:F3} | {r.Stats.P99Ms:F3} | {r.Stats.MaxMs:F3} | {r.OpsPerSec:E3} | {r.CpuCores:F2} | {r.AllocBytesPerFrame:F0} | {r.Gc0}/{r.Gc1}/{r.Gc2} | {r.PeakWorkingSet / 1048576.0:F0} | {r.Checksum:X16}{(match ? "" : " MISMATCH")} |");
                    Console.WriteLine($"{agents,6} {v,-13} frames={frames} avg={r.Stats.AverageMs:F3}ms p95={r.Stats.P95Ms:F3}ms alloc/frame={r.AllocBytesPerFrame:F0}B gc={r.Gc0}/{r.Gc1}/{r.Gc2} checksum={r.Checksum:X16}{(match ? "" : " MISMATCH")}");
                }
            }
            md.AppendLine();
            md.AppendLine(allMatch
                ? "All variants produced identical checksums at every scale (equivalent simulation results)."
                : "**CHECKSUM MISMATCH: results are not equivalent; timing comparisons are invalid.**");
            md.AppendLine();

            md.AppendLine("### Speedup vs baseline (average frame time)");
            md.AppendLine();
            md.AppendLine("| Agents | optimized | optimized-mt |");
            md.AppendLine("|---:|---:|---:|");
            foreach (var g in results.GroupBy(r => r.Agents))
            {
                var b = g.FirstOrDefault(r => r.Variant == "baseline");
                string Sp(string name) { var o = g.FirstOrDefault(r => r.Variant == name); return b == null || o == null ? "-" : $"{b.Stats.AverageMs / o.Stats.AverageMs:F1}x"; }
                md.AppendLine($"| {g.Key} | {Sp("optimized")} | {Sp("optimized-mt")} |");
            }
            md.AppendLine();

            if (sustained > 0)
            {
                md.AppendLine($"## Sustained run ({sustained:F0} s, optimized, {agentCounts.Max()} agents)");
                md.AppendLine();
                md.AppendLine(Sustained(agentCounts.Max(), sustained));
                md.AppendLine();
            }

            if (opts.ContainsKey("micro"))
                md.Append(Micro());

            Console.WriteLine();
            Console.WriteLine(allMatch ? "EQUIVALENCE: PASS" : "EQUIVALENCE: FAIL");
            if (outPath != null)
            {
                File.WriteAllText(outPath, md.ToString());
                Console.WriteLine($"Wrote {outPath}");
            }
            return allMatch ? 0 : 2;
        }

        // Baseline is O(n^2); frame counts shrink with scale so the whole run stays within minutes.
        private static int FramesFor(int agents) => agents switch
        {
            <= 1000 => 600,
            <= 5000 => 240,
            <= 10000 => 120,
            <= 25000 => 40,
            _ => 16,
        };

        private static ISimulation Create(string variant, WorldConfig cfg) => variant switch
        {
            "baseline" => new BaselineWorld(cfg),
            "optimized" => new OptimizedWorld(cfg),
            "optimized-mt" => new OptimizedWorld(cfg, parallelTargeting: true),
            _ => throw new ArgumentException($"Unknown variant {variant}"),
        };

        private static RunResult RunWorkload(string variant, int agents, int frames)
        {
            GC.Collect(2, GCCollectionMode.Forced, true, true);
            GC.WaitForPendingFinalizers();
            var cfg = new WorldConfig { Agents = agents };

            var initSw = Stopwatch.StartNew();
            var sim = Create(variant, cfg);
            initSw.Stop();

            using var cpu = new CpuUsageSampler();
            var tracker = new FrameTimeTracker(frames);
            var g0 = GC.CollectionCount(0); var g1 = GC.CollectionCount(1); var g2 = GC.CollectionCount(2);
            var allocBefore = GC.GetTotalAllocatedBytes(true);
            cpu.Sample();
            var total = Stopwatch.StartNew();
            for (var f = 0; f < frames; f++)
            {
                var t0 = Stopwatch.GetTimestamp();
                sim.Step(f);
                tracker.Record((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency);
            }
            total.Stop();
            var cores = cpu.Sample();
            var alloc = GC.GetTotalAllocatedBytes(true) - allocBefore;

            return new RunResult
            {
                Variant = variant,
                Agents = agents,
                Frames = frames,
                InitMs = initSw.Elapsed.TotalMilliseconds,
                Stats = tracker.GetStatistics(),
                OpsPerSec = sim.Counters.Operations / total.Elapsed.TotalSeconds,
                CpuCores = cores,
                AllocBytesPerFrame = alloc / (double)frames,
                Gc0 = GC.CollectionCount(0) - g0,
                Gc1 = GC.CollectionCount(1) - g1,
                Gc2 = GC.CollectionCount(2) - g2,
                PeakWorkingSet = cpu.PeakWorkingSetBytes,
                ManagedHeapAfter = GC.GetTotalMemory(false),
                Checksum = sim.Checksum(),
                DistanceChecks = sim.Counters.DistanceChecks,
            };
        }

        private static string Sustained(int agents, double seconds)
        {
            var sim = new OptimizedWorld(new WorldConfig { Agents = agents });
            var sb = new StringBuilder();
            sb.AppendLine("| Window | Frames | Avg ms | p95 ms | p99 ms | Alloc B | GC0/1/2 |");
            sb.AppendLine("|---:|---:|---:|---:|---:|---:|---|");
            var tracker = new FrameTimeTracker(100_000);
            var total = Stopwatch.StartNew();
            var frame = 0;
            var windowSeconds = Math.Max(1, seconds / 6);
            for (var w = 1; total.Elapsed.TotalSeconds < seconds; w++)
            {
                tracker.Clear();
                var a0 = GC.GetTotalAllocatedBytes(true);
                var g0 = GC.CollectionCount(0); var g1 = GC.CollectionCount(1); var g2 = GC.CollectionCount(2);
                var windowEnd = Math.Min(seconds, w * windowSeconds);
                while (total.Elapsed.TotalSeconds < windowEnd)
                {
                    var t0 = Stopwatch.GetTimestamp();
                    sim.Step(frame++);
                    tracker.Record((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency);
                }
                var s = tracker.GetStatistics();
                sb.AppendLine($"| {w} | {s.SampleCount} | {s.AverageMs:F3} | {s.P95Ms:F3} | {s.P99Ms:F3} | {GC.GetTotalAllocatedBytes(true) - a0} | {GC.CollectionCount(0) - g0}/{GC.CollectionCount(1) - g1}/{GC.CollectionCount(2) - g2} |");
            }
            return sb.ToString();
        }

        private static string Micro()
        {
            var sb = new StringBuilder();
            sb.AppendLine("## Loader micro-benchmarks");
            sb.AppendLine();
            sb.AppendLine("### Per-frame MelonEvent dispatch (OnUpdate + OnLateUpdate + OnFixedUpdate + OnGUI, empty callbacks)");
            sb.AppendLine();
            sb.AppendLine("| Mods | Legacy: all subscribed (ns/frame) | Filtered, no overrides | Filtered, OnUpdate only |");
            sb.AppendLine("|---:|---:|---:|---:|");
            // Throwaway pass: the first measurements in a process include MelonEvent tier-up and are not representative.
            LoaderMicroBenchmarks.MelonEventDispatch(50, 200_000);
            foreach (var mods in new[] { 10, 50, 200 })
            {
                var r = LoaderMicroBenchmarks.MelonEventDispatch(mods, 200_000);
                sb.AppendLine($"| {mods} | {r.LegacyNsPerFrame:F0} | {r.FilteredNoOverridesNsPerFrame:F0} | {r.FilteredUpdateOnlyNsPerFrame:F0} |");
                Console.WriteLine($"dispatch mods={mods} legacy={r.LegacyNsPerFrame:F0}ns none={r.FilteredNoOverridesNsPerFrame:F0}ns updateOnly={r.FilteredUpdateOnlyNsPerFrame:F0}ns");
            }
            sb.AppendLine();
            sb.AppendLine("### MelonLogger file writer (FileStream BufferSize=0, AutoFlush): char buffer 1 (old) vs 4096 (new)");
            sb.AppendLine();
            sb.AppendLine("| Line chars | Lines | Old us/line | New us/line |");
            sb.AppendLine("|---:|---:|---:|---:|");
            var dir = Path.Combine(Path.GetTempPath(), "lemonbench_" + Environment.ProcessId);
            Directory.CreateDirectory(dir);
            try
            {
                foreach (var len in new[] { 80, 300, 1000 })
                {
                    var r = LoaderMicroBenchmarks.LogWriter(dir, len, 20_000);
                    sb.AppendLine($"| {len} | {r.Lines} | {r.OldUsPerLine:F2} | {r.NewUsPerLine:F2} |");
                    Console.WriteLine($"logwriter len={len} old={r.OldUsPerLine:F2}us new={r.NewUsPerLine:F2}us");
                }
            }
            finally { Directory.Delete(dir, true); }
            sb.AppendLine();
            return sb.ToString();
        }

        private static Dictionary<string, string> ParseArgs(string[] args)
        {
            var d = new Dictionary<string, string>();
            for (var i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--")) continue;
                var key = args[i][2..];
                if (key == "syscall-probe")
                {
                    d[key] = string.Join("|", args.Skip(i + 1).Take(4));
                    i += 4;
                }
                else if (i + 1 < args.Length && !args[i + 1].StartsWith("--"))
                    d[key] = args[++i];
                else
                    d[key] = "";
            }
            return d;
        }
    }
}
