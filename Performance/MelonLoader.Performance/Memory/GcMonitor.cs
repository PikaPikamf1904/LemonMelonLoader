using System;
using System.Diagnostics;

namespace MelonLoader.Performance.Memory
{
    public enum MemoryPressureLevel
    {
        Unknown = 0,
        Normal = 1,
        Elevated = 2,
        High = 3,
        Critical = 4,
    }

    /// <summary>Point-in-time managed memory and GC counters.</summary>
    public readonly struct GcSnapshot
    {
        public readonly long Timestamp;
        public readonly int Gen0Collections;
        public readonly int Gen1Collections;
        public readonly int Gen2Collections;
        public readonly long TotalAllocatedBytes;
        public readonly long ThreadAllocatedBytes;
        public readonly long HeapSizeBytes;
        public readonly long MemoryLoadBytes;
        public readonly long HighMemoryLoadThresholdBytes;
        public readonly long TotalAvailableMemoryBytes;
        public readonly double PauseTimePercentage;

        public GcSnapshot(long timestamp, int gen0, int gen1, int gen2, long totalAllocated, long threadAllocated,
            long heapSize, long memoryLoad, long highLoadThreshold, long totalAvailable, double pausePercent)
        {
            Timestamp = timestamp;
            Gen0Collections = gen0;
            Gen1Collections = gen1;
            Gen2Collections = gen2;
            TotalAllocatedBytes = totalAllocated;
            ThreadAllocatedBytes = threadAllocated;
            HeapSizeBytes = heapSize;
            MemoryLoadBytes = memoryLoad;
            HighMemoryLoadThresholdBytes = highLoadThreshold;
            TotalAvailableMemoryBytes = totalAvailable;
            PauseTimePercentage = pausePercent;
        }

        /// <summary>Memory load as a fraction of total available memory, or NaN when the runtime does not report it.</summary>
        public double MemoryLoadRatio => TotalAvailableMemoryBytes > 0 ? (double)MemoryLoadBytes / TotalAvailableMemoryBytes : double.NaN;
    }

    /// <summary>Change between two snapshots.</summary>
    public readonly struct GcDelta
    {
        public readonly double Seconds;
        public readonly int Gen0Collections;
        public readonly int Gen1Collections;
        public readonly int Gen2Collections;
        public readonly long AllocatedBytes;

        public GcDelta(in GcSnapshot from, in GcSnapshot to)
        {
            Seconds = (to.Timestamp - from.Timestamp) / (double)Stopwatch.Frequency;
            Gen0Collections = to.Gen0Collections - from.Gen0Collections;
            Gen1Collections = to.Gen1Collections - from.Gen1Collections;
            Gen2Collections = to.Gen2Collections - from.Gen2Collections;
            AllocatedBytes = to.TotalAllocatedBytes - from.TotalAllocatedBytes;
        }

        public double AllocatedBytesPerSecond => Seconds > 0 ? AllocatedBytes / Seconds : 0;

        public override string ToString()
            => $"{Seconds:F2}s alloc={AllocatedBytes / 1024.0:F1}KiB ({AllocatedBytesPerSecond / 1024.0:F1}KiB/s) gc0={Gen0Collections} gc1={Gen1Collections} gc2={Gen2Collections}";
    }

    /// <summary>
    /// Samples GC telemetry. <see cref="Sample"/> calls <see cref="GC.GetGCMemoryInfo()"/>, which allocates a small
    /// object on .NET 8, so sample at a low rate. <see cref="SampleCounters"/> skips it and does not allocate.
    /// GCMemoryInfo describes the most recent completed GC: heap and memory-load fields are zero until the first
    /// collection, and <see cref="GcSnapshot.MemoryLoadRatio"/> is then NaN (pressure <c>Unknown</c>).
    /// Which fields are populated depends on the runtime: LemonLoader runs mods on a .NET 8 Mono-based runtime on
    /// Android, where some GCMemoryInfo values may be zero (not verified on a device).
    /// </summary>
    public sealed class GcMonitor
    {
        private readonly MemoryPressureThresholds thresholds;

        public GcMonitor(MemoryPressureThresholds thresholds = null)
        {
            this.thresholds = thresholds ?? MemoryPressureThresholds.Default;
        }

        public static GcSnapshot SampleCounters()
            => new GcSnapshot(
                Stopwatch.GetTimestamp(),
                GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2),
                GC.GetTotalAllocatedBytes(false),
                GC.GetAllocatedBytesForCurrentThread(),
                0, 0, 0, 0, double.NaN);

        public static GcSnapshot Sample()
        {
            var info = GC.GetGCMemoryInfo();
            return new GcSnapshot(
                Stopwatch.GetTimestamp(),
                GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2),
                GC.GetTotalAllocatedBytes(false),
                GC.GetAllocatedBytesForCurrentThread(),
                info.HeapSizeBytes,
                info.MemoryLoadBytes,
                info.HighMemoryLoadThresholdBytes,
                info.TotalAvailableMemoryBytes,
                info.PauseTimePercentage);
        }

        public MemoryPressureLevel Classify(in GcSnapshot snapshot) => thresholds.Classify(snapshot.MemoryLoadRatio);
    }

    /// <summary>Memory-load ratios (0..1) at which each pressure level starts.</summary>
    public sealed class MemoryPressureThresholds
    {
        public static readonly MemoryPressureThresholds Default = new(0.70, 0.85, 0.95);

        public MemoryPressureThresholds(double elevated, double high, double critical)
        {
            if (!(elevated > 0 && elevated < high && high < critical && critical <= 1))
                throw new ArgumentException("Thresholds must satisfy 0 < elevated < high < critical <= 1.");
            Elevated = elevated;
            High = high;
            Critical = critical;
        }

        public double Elevated { get; }
        public double High { get; }
        public double Critical { get; }

        public MemoryPressureLevel Classify(double loadRatio)
        {
            if (double.IsNaN(loadRatio) || loadRatio <= 0)
                return MemoryPressureLevel.Unknown;
            if (loadRatio >= Critical)
                return MemoryPressureLevel.Critical;
            if (loadRatio >= High)
                return MemoryPressureLevel.High;
            if (loadRatio >= Elevated)
                return MemoryPressureLevel.Elevated;
            return MemoryPressureLevel.Normal;
        }
    }
}
