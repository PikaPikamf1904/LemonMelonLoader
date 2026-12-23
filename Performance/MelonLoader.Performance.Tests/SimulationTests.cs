using System;
using System.Collections.Generic;
using System.Linq;
using MelonLoader.Performance.Simulation;
using Xunit;

namespace MelonLoader.Performance.Tests
{
    public class UniformGrid2DTests
    {
        private struct Collect : IGridVisitor
        {
            public List<int> Hits;
            public bool Visit(int index, float d2) { Hits.Add(index); return true; }
        }

        private struct CountUntil : IGridVisitor
        {
            public int Seen;
            public int Limit;
            public bool Visit(int index, float d2) => ++Seen < Limit;
        }

        private struct CountOnly : IGridVisitor
        {
            public int Seen;
            public bool Visit(int index, float d2) { Seen++; return true; }
        }

        [Theory]
        [InlineData(1, 0.5f)]
        [InlineData(7, 2.0f)]
        [InlineData(42, 10.0f)]
        public void Query_MatchesBruteForce_IncludingOutOfBoundsPoints(int seed, float cellSize)
        {
            var rng = new Random(seed);
            const int n = 3000;
            var xs = new float[n];
            var ys = new float[n];
            for (var i = 0; i < n; i++)
            {
                // 10% of points lie outside the grid bounds to exercise edge clamping.
                xs[i] = (float)((rng.NextDouble() * 120) - 10);
                ys[i] = (float)((rng.NextDouble() * 120) - 10);
            }
            var grid = new UniformGrid2D(0, 0, 100, 100, cellSize);
            grid.Build(xs, ys, n);

            for (var q = 0; q < 200; q++)
            {
                var qx = (float)((rng.NextDouble() * 140) - 20);
                var qy = (float)((rng.NextDouble() * 140) - 20);
                var r = (float)(rng.NextDouble() * 15);
                var visitor = new Collect { Hits = new List<int>() };
                grid.Query(qx, qy, r, ref visitor);

                var expected = new List<int>();
                for (var i = 0; i < n; i++)
                {
                    var dx = xs[i] - qx;
                    var dy = ys[i] - qy;
                    if ((dx * dx) + (dy * dy) <= r * r)
                        expected.Add(i);
                }
                Assert.Equal(expected, visitor.Hits.OrderBy(i => i).ToList());
                Assert.Equal(visitor.Hits.Count, visitor.Hits.Distinct().Count());
            }
        }

        [Fact]
        public void Query_StopsWhenVisitorReturnsFalse()
        {
            var xs = new float[100];
            var ys = new float[100];
            var grid = new UniformGrid2D(-1, -1, 1, 1, 0.5f);
            grid.Build(xs, ys, 100);
            var v = new CountUntil { Limit = 10 };
            grid.Query(0, 0, 1, ref v);
            Assert.Equal(10, v.Seen);
        }

        [Fact]
        public void QueryInto_CapsAtSpanLength()
        {
            var xs = Enumerable.Repeat(5f, 50).ToArray();
            var ys = Enumerable.Repeat(5f, 50).ToArray();
            var grid = new UniformGrid2D(0, 0, 10, 10, 1);
            grid.Build(xs, ys, 50);
            Span<int> buf = stackalloc int[16];
            Assert.Equal(16, grid.QueryInto(5, 5, 0.1f, buf));
            Span<int> big = stackalloc int[64];
            Assert.Equal(50, grid.QueryInto(5, 5, 0.1f, big));
        }

        [Fact]
        public void BuildAndQuery_DoNotAllocateInSteadyState()
        {
            const int n = 5000;
            var rng = new Random(3);
            var xs = new float[n];
            var ys = new float[n];
            for (var i = 0; i < n; i++) { xs[i] = (float)rng.NextDouble() * 200; ys[i] = (float)rng.NextDouble() * 200; }
            var grid = new UniformGrid2D(0, 0, 200, 200, 4);
            grid.Build(xs, ys, n); // warm-up sizes internal arrays

            var before = GC.GetAllocatedBytesForCurrentThread();
            var v = new CountOnly();
            for (var frame = 0; frame < 10; frame++)
            {
                grid.Build(xs, ys, n);
                for (var i = 0; i < 500; i++)
                    grid.Query(xs[i], ys[i], 6, ref v);
            }
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(v.Seen > 0);
            Assert.Equal(0, allocated);
        }

        [Fact]
        public void Constructor_RejectsBadArguments()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new UniformGrid2D(0, 0, 1, 1, 0));
            Assert.Throws<ArgumentException>(() => new UniformGrid2D(0, 0, 0, 1, 1));
            Assert.Throws<ArgumentException>(() => new UniformGrid2D(0, 0, 100000, 100000, 1));
        }

        [Fact]
        public void NaNPositions_DoNotThrow_AndAreNeverReturned()
        {
            var xs = new[] { float.NaN, 1f };
            var ys = new[] { 1f, 1f };
            var grid = new UniformGrid2D(0, 0, 10, 10, 1);
            grid.Build(xs, ys, 2);
            var v = new Collect { Hits = new List<int>() };
            grid.Query(1, 1, 100, ref v);
            Assert.Equal(new[] { 1 }, v.Hits);
        }
    }

    public class RingQueueTests
    {
        [Fact]
        public void PreservesFifoOrderAcrossWrapAndGrowth()
        {
            var q = new RingQueue<int>(4);
            var expected = new Queue<int>();
            var rng = new Random(11);
            var next = 0;
            for (var step = 0; step < 10000; step++)
            {
                if (rng.Next(3) != 0)
                {
                    q.Enqueue(next);
                    expected.Enqueue(next++);
                }
                else
                {
                    Assert.Equal(expected.Count > 0, q.TryDequeue(out var got));
                    if (expected.Count > 0)
                        Assert.Equal(expected.Dequeue(), got);
                }
                Assert.Equal(expected.Count, q.Count);
            }
        }

        [Fact]
        public void SteadyStateDoesNotAllocate()
        {
            var q = new RingQueue<long>(1024);
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var frame = 0; frame < 100; frame++)
            {
                for (var i = 0; i < 1000; i++) q.Enqueue(i);
                while (q.TryDequeue(out _)) { }
            }
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }
}
