using System;

namespace MelonLoader.Performance.Diagnostics
{
    /// <summary>Summary statistics over a window of frame times, in milliseconds.</summary>
    public readonly struct FrameTimeStatistics
    {
        public readonly int SampleCount;
        public readonly double AverageMs;
        public readonly double MedianMs;
        public readonly double P95Ms;
        public readonly double P99Ms;
        public readonly double MinMs;
        public readonly double MaxMs;

        public FrameTimeStatistics(int sampleCount, double averageMs, double medianMs, double p95Ms, double p99Ms, double minMs, double maxMs)
        {
            SampleCount = sampleCount;
            AverageMs = averageMs;
            MedianMs = medianMs;
            P95Ms = p95Ms;
            P99Ms = p99Ms;
            MinMs = minMs;
            MaxMs = maxMs;
        }

        public override string ToString()
            => $"n={SampleCount} avg={AverageMs:F3}ms p50={MedianMs:F3}ms p95={P95Ms:F3}ms p99={P99Ms:F3}ms min={MinMs:F3}ms max={MaxMs:F3}ms";
    }

    /// <summary>
    /// Fixed-capacity ring buffer of frame times. Recording is O(1) and never allocates.
    /// <see cref="GetStatistics"/> sorts a preallocated scratch copy, so it is O(n log n) but also allocation-free;
    /// call it at a low rate (for example once per second), not every frame. Not thread-safe.
    /// </summary>
    public sealed class FrameTimeTracker
    {
        private readonly double[] samples;
        private readonly double[] scratch;
        private int next;
        private int count;

        public FrameTimeTracker(int capacity = 600)
        {
            if (capacity < 1)
                throw new ArgumentOutOfRangeException(nameof(capacity));
            samples = new double[capacity];
            scratch = new double[capacity];
        }

        public int Capacity => samples.Length;
        public int Count => count;

        public void Record(double frameTimeMs)
        {
            if (double.IsNaN(frameTimeMs) || frameTimeMs < 0)
                return;
            samples[next] = frameTimeMs;
            next = (next + 1) % samples.Length;
            if (count < samples.Length)
                count++;
        }

        public void Clear()
        {
            next = 0;
            count = 0;
        }

        public FrameTimeStatistics GetStatistics()
        {
            if (count == 0)
                return default;

            // The oldest samples are overwritten in place, so the first 'count' slots always hold the window.
            Array.Copy(samples, scratch, count);
            var span = scratch.AsSpan(0, count);
            span.Sort();

            double sum = 0;
            for (var i = 0; i < span.Length; i++)
                sum += span[i];

            return new FrameTimeStatistics(
                count,
                sum / count,
                Percentile.OfSorted(span, 0.50),
                Percentile.OfSorted(span, 0.95),
                Percentile.OfSorted(span, 0.99),
                span[0],
                span[span.Length - 1]);
        }
    }

    public static class Percentile
    {
        /// <summary>
        /// Percentile of an ascending-sorted span using linear interpolation between closest ranks
        /// (the same definition as numpy's default and Excel's PERCENTILE.INC).
        /// </summary>
        public static double OfSorted(ReadOnlySpan<double> sorted, double fraction)
        {
            if (sorted.Length == 0)
                return double.NaN;
            if (fraction <= 0)
                return sorted[0];
            if (fraction >= 1)
                return sorted[sorted.Length - 1];

            var rank = fraction * (sorted.Length - 1);
            var lo = (int)Math.Floor(rank);
            var hi = Math.Min(lo + 1, sorted.Length - 1);
            var weight = rank - lo;
            return sorted[lo] + ((sorted[hi] - sorted[lo]) * weight);
        }
    }
}
