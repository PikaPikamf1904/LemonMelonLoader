using System;
using System.Diagnostics;

namespace MelonLoader.Performance.Diagnostics
{
    /// <summary>
    /// Process CPU utilization between two samples: process CPU time divided by wall time.
    /// A value of 1.0 means one core fully busy; divide by <see cref="Environment.ProcessorCount"/> for a 0..1 share
    /// of the whole device. Each <see cref="Sample"/> refreshes the cached Process object; call it at a low rate.
    /// </summary>
    public sealed class CpuUsageSampler : IDisposable
    {
        private readonly Process process = Process.GetCurrentProcess();
        private TimeSpan lastCpu;
        private long lastTimestamp;

        public CpuUsageSampler()
        {
            lastCpu = process.TotalProcessorTime;
            lastTimestamp = Stopwatch.GetTimestamp();
        }

        /// <summary>Cores used since the previous sample (or since construction).</summary>
        public double Sample()
        {
            process.Refresh();
            var cpu = process.TotalProcessorTime;
            var now = Stopwatch.GetTimestamp();
            var wallSeconds = (now - lastTimestamp) / (double)Stopwatch.Frequency;
            var cpuSeconds = (cpu - lastCpu).TotalSeconds;
            lastCpu = cpu;
            lastTimestamp = now;
            return wallSeconds <= 0 ? 0 : cpuSeconds / wallSeconds;
        }

        public long WorkingSetBytes
        {
            get
            {
                process.Refresh();
                return process.WorkingSet64;
            }
        }

        public long PeakWorkingSetBytes
        {
            get
            {
                process.Refresh();
                return process.PeakWorkingSet64;
            }
        }

        public void Dispose() => process.Dispose();
    }
}
