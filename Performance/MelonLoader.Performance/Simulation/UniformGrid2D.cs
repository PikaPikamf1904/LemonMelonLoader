using System;

namespace MelonLoader.Performance.Simulation
{
    /// <summary>Receives candidate indices from a grid query. Implement on a struct so calls inline and nothing allocates.</summary>
    public interface IGridVisitor
    {
        /// <summary>Return false to stop the query early.</summary>
        bool Visit(int index, float distanceSquared);
    }

    /// <summary>
    /// Dense uniform grid over a bounded 2D area, rebuilt from scratch each frame with a counting sort
    /// (O(n + cells), no per-entity allocation). Points outside the bounds are clamped into the edge cells, so
    /// queries stay exact anywhere. After <see cref="Build"/>, queries are read-only and may run on several threads
    /// concurrently. Build itself is not thread-safe.
    /// <para>Results are visited in cell order, then insertion order within a cell. Callers that need a stable
    /// answer (for example the nearest target) should break ties by index, which makes the result independent of
    /// visit order.</para>
    /// </summary>
    public sealed class UniformGrid2D
    {
        private readonly float minX, minY, invCellSize;
        private readonly int cellsX, cellsY;
        private readonly int[] cellStart;   // length cells + 1
        private int[] cellOf = Array.Empty<int>();
        private int[] sorted = Array.Empty<int>();
        private float[] sortedX = Array.Empty<float>();
        private float[] sortedY = Array.Empty<float>();
        private int count;

        public UniformGrid2D(float minX, float minY, float maxX, float maxY, float cellSize)
        {
            if (!(cellSize > 0))
                throw new ArgumentOutOfRangeException(nameof(cellSize));
            if (!(maxX > minX && maxY > minY))
                throw new ArgumentException("Bounds must have positive size.");
            this.minX = minX;
            this.minY = minY;
            CellSize = cellSize;
            invCellSize = 1f / cellSize;
            cellsX = Math.Max(1, (int)Math.Ceiling((maxX - minX) / cellSize));
            cellsY = Math.Max(1, (int)Math.Ceiling((maxY - minY) / cellSize));
            if ((long)cellsX * cellsY > 16_777_216)
                throw new ArgumentException("Grid would exceed 16M cells; use a larger cell size.");
            cellStart = new int[(cellsX * cellsY) + 1];
        }

        public float CellSize { get; }
        public int CellsX => cellsX;
        public int CellsY => cellsY;
        public int Count => count;

        /// <summary>Indexes <paramref name="count"/> points. Arrays only grow, so steady-state rebuilds do not allocate.</summary>
        public void Build(ReadOnlySpan<float> xs, ReadOnlySpan<float> ys, int count)
        {
            if (count < 0 || count > xs.Length || count > ys.Length)
                throw new ArgumentOutOfRangeException(nameof(count));
            this.count = count;
            EnsureCapacity(count);

            var starts = cellStart;
            Array.Clear(starts, 0, starts.Length);

            for (var i = 0; i < count; i++)
            {
                var c = CellIndex(xs[i], ys[i]);
                cellOf[i] = c;
                starts[c + 1]++;
            }
            for (var c = 1; c < starts.Length; c++)
                starts[c] += starts[c - 1];

            // Scatter using a running cursor per cell. cellStart[c] is restored afterwards by shifting.
            for (var i = 0; i < count; i++)
            {
                var slot = starts[cellOf[i]]++;
                sorted[slot] = i;
                sortedX[slot] = xs[i];
                sortedY[slot] = ys[i];
            }
            for (var c = starts.Length - 1; c > 0; c--)
                starts[c] = starts[c - 1];
            starts[0] = 0;
        }

        /// <summary>Visits every point within <paramref name="radius"/> of (x, y), inclusive.</summary>
        public void Query<TVisitor>(float x, float y, float radius, ref TVisitor visitor) where TVisitor : struct, IGridVisitor
        {
            if (count == 0 || radius < 0)
                return;
            var r2 = radius * radius;
            CellRange(x - radius, minX, cellsX, out var cx0);
            CellRange(x + radius, minX, cellsX, out var cx1);
            CellRange(y - radius, minY, cellsY, out var cy0);
            CellRange(y + radius, minY, cellsY, out var cy1);

            for (var cy = cy0; cy <= cy1; cy++)
            {
                var row = cy * cellsX;
                for (var cx = cx0; cx <= cx1; cx++)
                {
                    var c = row + cx;
                    var end = cellStart[c + 1];
                    for (var s = cellStart[c]; s < end; s++)
                    {
                        var dx = sortedX[s] - x;
                        var dy = sortedY[s] - y;
                        var d2 = (dx * dx) + (dy * dy);
                        if (d2 <= r2 && !visitor.Visit(sorted[s], d2))
                            return;
                    }
                }
            }
        }

        /// <summary>Writes indices within radius into <paramref name="results"/>; returns how many were found (capped at its length).</summary>
        public int QueryInto(float x, float y, float radius, Span<int> results)
        {
            var found = 0;
            if (count == 0 || radius < 0 || results.Length == 0)
                return 0;
            var r2 = radius * radius;
            CellRange(x - radius, minX, cellsX, out var cx0);
            CellRange(x + radius, minX, cellsX, out var cx1);
            CellRange(y - radius, minY, cellsY, out var cy0);
            CellRange(y + radius, minY, cellsY, out var cy1);
            for (var cy = cy0; cy <= cy1; cy++)
            {
                for (var cx = cx0; cx <= cx1; cx++)
                {
                    var c = (cy * cellsX) + cx;
                    var end = cellStart[c + 1];
                    for (var s = cellStart[c]; s < end; s++)
                    {
                        var dx = sortedX[s] - x;
                        var dy = sortedY[s] - y;
                        if ((dx * dx) + (dy * dy) <= r2)
                        {
                            results[found++] = sorted[s];
                            if (found == results.Length)
                                return found;
                        }
                    }
                }
            }
            return found;
        }

        private int CellIndex(float x, float y)
        {
            CellRange(x, minX, cellsX, out var cx);
            CellRange(y, minY, cellsY, out var cy);
            return (cy * cellsX) + cx;
        }

        private void CellRange(float v, float min, int cells, out int cell)
        {
            var f = (v - min) * invCellSize;
            // NaN and values below the bounds go to cell 0; values above go to the last cell.
            if (!(f >= 0))
                cell = 0;
            else if (f >= cells)
                cell = cells - 1;
            else
                cell = (int)f;
        }

        private void EnsureCapacity(int n)
        {
            if (cellOf.Length >= n)
                return;
            var size = Math.Max(n, cellOf.Length * 2);
            cellOf = new int[size];
            sorted = new int[size];
            sortedX = new float[size];
            sortedY = new float[size];
        }
    }
}
