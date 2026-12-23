using System;
using System.Collections.Generic;
using MelonLoader.Performance.Configuration;
using MelonLoader.Performance.Diagnostics;
using MelonLoader.Performance.Interop;
using MelonLoader.Performance.Memory;
using MelonLoader.Performance.Profiling;
using MelonLoader.Performance.Scheduling;
using Xunit;

namespace MelonLoader.Performance.Tests
{
    public class DiagnosticsTests
    {
        [Fact]
        public void Percentile_MatchesLinearInterpolationDefinition()
        {
            double[] data = { 1, 2, 3, 4 };
            Assert.Equal(2.5, Percentile.OfSorted(data, 0.5), 10);
            Assert.Equal(3.85, Percentile.OfSorted(data, 0.95), 10); // numpy.percentile([1,2,3,4], 95)
            Assert.Equal(1, Percentile.OfSorted(data, 0));
            Assert.Equal(4, Percentile.OfSorted(data, 1));
            Assert.True(double.IsNaN(Percentile.OfSorted(ReadOnlySpan<double>.Empty, 0.5)));
        }

        [Fact]
        public void FrameTimeTracker_KeepsMostRecentWindow()
        {
            var t = new FrameTimeTracker(100);
            for (var i = 1; i <= 250; i++)
                t.Record(i);
            var s = t.GetStatistics();
            Assert.Equal(100, s.SampleCount);
            Assert.Equal(151, s.MinMs);
            Assert.Equal(250, s.MaxMs);
            Assert.Equal(200.5, s.AverageMs, 10);
            Assert.Equal(200.5, s.MedianMs, 10);
        }

        [Fact]
        public void FrameTimeTracker_IgnoresInvalidSamples_AndDoesNotAllocate()
        {
            var t = new FrameTimeTracker(64);
            t.Record(double.NaN);
            t.Record(-1);
            Assert.Equal(0, t.Count);
            Assert.Equal(0, t.GetStatistics().SampleCount);

            for (var i = 0; i < 64; i++) t.Record(i);
            t.GetStatistics();
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 1000; i++) t.Record(i % 17);
            var s = t.GetStatistics();
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.Equal(64, s.SampleCount);
        }

        [Fact]
        public void ProfileMarker_ScopeRecordsAndDisabledCostsNothing()
        {
            var m = new ProfileMarker("test");
            using (m.Auto()) { }
            using (m.Auto()) { }
            Assert.Equal(2, m.Calls);

            ProfileMarker.Enabled = false;
            try
            {
                using (m.Auto()) { }
                Assert.Equal(2, m.Calls);
            }
            finally { ProfileMarker.Enabled = true; }

            Assert.Same(ProfileMarkers.Get("shared"), ProfileMarkers.Get("shared"));
            var list = new List<ProfileMarker>();
            ProfileMarkers.CopyTo(list);
            Assert.Contains(list, x => x.Name == "shared");
        }

        [Fact]
        public void GcMonitor_DeltaCountsAllocations()
        {
            var a = GcMonitor.SampleCounters();
            var junk = new byte[1 << 20];
            GC.KeepAlive(junk);
            var b = GcMonitor.SampleCounters();
            var d = new GcDelta(a, b);
            Assert.True(d.AllocatedBytes >= 1 << 20);

            // GCMemoryInfo describes the last completed GC, so it is only populated after one has run.
            GC.Collect(0);
            var c = GcMonitor.Sample();
            Assert.True(c.HeapSizeBytes > 0);
            Assert.True(c.Gen0Collections > a.Gen0Collections);
        }

        [Theory]
        [InlineData(double.NaN, MemoryPressureLevel.Unknown)]
        [InlineData(0.5, MemoryPressureLevel.Normal)]
        [InlineData(0.75, MemoryPressureLevel.Elevated)]
        [InlineData(0.9, MemoryPressureLevel.High)]
        [InlineData(0.99, MemoryPressureLevel.Critical)]
        public void MemoryPressure_Classification(double ratio, MemoryPressureLevel expected)
            => Assert.Equal(expected, MemoryPressureThresholds.Default.Classify(ratio));

        [Fact]
        public void ObjectPool_ReusesAndCapsRetention()
        {
            var resets = 0;
            var pool = new ObjectPool<List<int>>(() => new List<int>(), 2, l => { l.Clear(); resets++; });
            var a = pool.Rent();
            a.Add(1);
            pool.Return(a);
            Assert.Same(a, pool.Rent());
            Assert.Empty(a);
            pool.Return(new List<int>());
            pool.Return(new List<int>());
            pool.Return(new List<int>());
            Assert.Equal(2, pool.Retained);
            Assert.Equal(4, resets);
        }
    }

    public class SchedulingTests
    {
        [Fact]
        public void FixedStepClock_IsDeterministicAndCapsCatchUp()
        {
            var deltas = new[] { 0.016, 0.017, 0.033, 0.001, 0.5, 0.016 };
            int[] Run()
            {
                var c = new FixedStepClock(1.0 / 60.0, maxStepsPerFrame: 4);
                var r = new int[deltas.Length];
                for (var i = 0; i < deltas.Length; i++) r[i] = c.Advance(deltas[i]);
                return r;
            }
            Assert.Equal(Run(), Run());

            var clock = new FixedStepClock(0.01, maxStepsPerFrame: 3);
            Assert.Equal(3, clock.Advance(1.0));
            Assert.True(clock.DroppedSeconds > 0.9);
            Assert.InRange(clock.Alpha, 0, 1);
        }

        private struct Recorder : IWorkProcessor<int>
        {
            public List<int> Seen;
            public void Process(in int item) => Seen.Add(item);
        }

        [Fact]
        public void TimeSlicedQueue_RunsInOrderAndHonorsMinimum()
        {
            var q = new TimeSlicedQueue<int>();
            for (var i = 0; i < 100; i++) q.Enqueue(i);
            var r = new Recorder { Seen = new List<int>() };
            var done = q.Run(ref r, budgetMs: 0, minItems: 10, checkInterval: 1);
            Assert.Equal(10, done);
            done = q.Run(ref r, budgetMs: 1000);
            Assert.Equal(90, done);
            for (var i = 0; i < 100; i++) Assert.Equal(i, r.Seen[i]);
        }

        [Fact]
        public void Governor_DropsFastRecoversSlowAndRespectsCeilings()
        {
            var g = new AdaptiveWorkloadGovernor(16.6, minScale: 0.3);
            Assert.Equal(0.85, g.Evaluate(30), 10);
            for (var i = 0; i < 50; i++) g.Evaluate(40);
            Assert.Equal(0.3, g.Scale, 10);

            // Two healthy evaluations are not enough; the third recovers one step.
            g.Evaluate(10); g.Evaluate(10);
            Assert.Equal(0.3, g.Scale, 10);
            g.Evaluate(10);
            Assert.Equal(0.35, g.Scale, 10);

            // Between 90% and 100% of target: neither healthy nor over budget, streak resets.
            g.Evaluate(10); g.Evaluate(10); g.Evaluate(16);
            g.Evaluate(10);
            Assert.Equal(0.35, g.Scale, 10);

            g.Reset();
            Assert.Equal(0.6, g.Evaluate(5, ThermalStatus.Severe), 10);
            Assert.Equal(0.5, g.Evaluate(5, ThermalStatus.None, MemoryPressureLevel.Critical), 10);
        }

        [Fact]
        public void Settings_Validation()
        {
            Assert.Empty(new PerformanceSettings().Validate());
            var bad = new PerformanceSettings { FrameTimeWindow = 0, MinWorkloadScale = 2, TargetFrameMs = -1, TelemetryIntervalSeconds = 0 };
            Assert.Equal(4, bad.Validate().Count);
            Assert.Throws<ArgumentException>(() => bad.ThrowIfInvalid());
        }
    }
}
