using System;
using System.Globalization;
using System.IO;

namespace MelonLoader.Performance.Diagnostics
{
    /// <summary>One row of slow-changing values, taken every few seconds.</summary>
    public readonly struct SessionSample
    {
        public readonly double CpuCores;
        public readonly long ResidentBytes, HeapBytes, AllocatedBytes;
        public readonly int Collections;
        public readonly int Thermal;

        public SessionSample(double cpuCores, long residentBytes, long heapBytes, long allocatedBytes, int collections, int thermal)
        {
            CpuCores = cpuCores;
            ResidentBytes = residentBytes;
            HeapBytes = heapBytes;
            AllocatedBytes = allocatedBytes;
            Collections = collections;
            Thermal = thermal;
        }
    }

    /// <summary>
    /// Writes every frame time of a play session to a text file for tools/perf/compare-sessions.py. <see cref="Record"/>
    /// only stores a number; the file is written in <see cref="Flush"/>, whose cost falls into a single frame per interval.
    /// Lines: "f,milliseconds" per frame and "s,seconds,cpu,resident,heap,allocated,collections,thermal" per flush.
    /// </summary>
    public sealed class SessionRecorder : IDisposable
    {
        private readonly TextWriter writer;
        private readonly float[] pending;
        private readonly char[] line = new char[256];
        private int count;

        public SessionRecorder(TextWriter writer, string label, int maxFramesPerFlush = 4096)
        {
            this.writer = writer ?? throw new ArgumentNullException(nameof(writer));
            if (maxFramesPerFlush < 1)
                throw new ArgumentOutOfRangeException(nameof(maxFramesPerFlush));
            pending = new float[maxFramesPerFlush];
            writer.Write("# lemon-session 1\n# label ");
            writer.Write((label ?? "").Replace('\n', ' ').Replace('\r', ' '));
            writer.Write('\n');
        }

        /// <summary>Frames that did not fit between two flushes. A session with lost frames must not be compared.</summary>
        public long Dropped { get; private set; }

        public void Record(double frameTimeMs)
        {
            if (double.IsNaN(frameTimeMs) || frameTimeMs < 0)
                return;
            if (count == pending.Length)
            {
                Dropped++;
                return;
            }
            pending[count++] = (float)frameTimeMs;
        }

        public void Flush(double seconds, in SessionSample sample)
        {
            for (var i = 0; i < count; i++)
            {
                var length = Put(0, 'f', pending[i], "F3");
                line[length] = '\n';
                writer.Write(line, 0, length + 1);
            }
            count = 0;
            var end = Put(0, 's', seconds, "F1");
            end = Put(end, null, sample.CpuCores, "F3");
            end = Put(end, null, sample.ResidentBytes);
            end = Put(end, null, sample.HeapBytes);
            end = Put(end, null, sample.AllocatedBytes);
            end = Put(end, null, sample.Collections);
            end = Put(end, null, sample.Thermal);
            line[end] = '\n';
            writer.Write(line, 0, end + 1);
            if (Dropped > 0)
                writer.Write("# dropped\n");
            writer.Flush();
        }

        // Appends an optional tag, a comma and a number; returns the new end of the line.
        private int Put<T>(int at, char? tag, T value, string format = null) where T : ISpanFormattable
        {
            if (tag != null)
                line[at++] = tag.Value;
            line[at++] = ',';
            value.TryFormat(line.AsSpan(at), out var length, format, CultureInfo.InvariantCulture);
            return at + length;
        }

        public void Dispose() => writer.Dispose();
    }
}
