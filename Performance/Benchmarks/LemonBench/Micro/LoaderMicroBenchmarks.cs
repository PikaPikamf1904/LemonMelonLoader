using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using MelonLoader;

namespace LemonBench.Micro
{
    /// <summary>
    /// Host-side measurements of the two loader code paths changed in this fork that can run without Unity:
    /// per-frame MelonEvent dispatch (callback filtering) and MelonLogger's file writer configuration.
    /// </summary>
    public static class LoaderMicroBenchmarks
    {
        private sealed class EmptyCallbacks
        {
            public void OnUpdate() { }
        }

        public readonly struct DispatchResult
        {
            public readonly int Mods;
            public readonly double LegacyNsPerFrame, FilteredNoOverridesNsPerFrame, FilteredUpdateOnlyNsPerFrame;
            public DispatchResult(int mods, double legacy, double none, double updateOnly)
            {
                Mods = mods; LegacyNsPerFrame = legacy; FilteredNoOverridesNsPerFrame = none; FilteredUpdateOnlyNsPerFrame = updateOnly;
            }
        }

        /// <summary>
        /// Frame = invoke OnUpdate, OnLateUpdate, OnFixedUpdate, OnGUI once each (FixedUpdate and OnGUI can run more
        /// or less than once per frame in Unity; one each is the simplest comparable unit).
        /// Legacy: every mod subscribed to all four. Filtered: mods override nothing / override only OnUpdate.
        /// </summary>
        public static DispatchResult MelonEventDispatch(int mods, int frames)
        {
            MelonEvent[] MakeEvents(int perEvent0, int perEvent1to3)
            {
                var evs = new[] { new MelonEvent(), new MelonEvent(), new MelonEvent(), new MelonEvent() };
                for (var e = 0; e < 4; e++)
                {
                    var count = e == 0 ? perEvent0 : perEvent1to3;
                    for (var m = 0; m < count; m++)
                        evs[e].Subscribe(new EmptyCallbacks().OnUpdate);
                }
                return evs;
            }

            double Measure(MelonEvent[] evs)
            {
                for (var w = 0; w < frames; w++) Frame(evs); // full-length warm-up so tiered JIT settles
                var sw = Stopwatch.StartNew();
                for (var f = 0; f < frames; f++) Frame(evs);
                sw.Stop();
                return sw.Elapsed.TotalMilliseconds * 1e6 / frames;
            }

            static void Frame(MelonEvent[] evs)
            {
                evs[0].Invoke(); evs[1].Invoke(); evs[2].Invoke(); evs[3].Invoke();
            }

            var legacy = Measure(MakeEvents(mods, mods));
            var none = Measure(MakeEvents(0, 0));
            var updateOnly = Measure(MakeEvents(mods, 0));
            return new DispatchResult(mods, legacy, none, updateOnly);
        }

        public readonly struct LogWriterResult
        {
            public readonly int LineLength, Lines;
            public readonly double OldUsPerLine, NewUsPerLine;
            public LogWriterResult(int len, int lines, double oldUs, double newUs)
            {
                LineLength = len; Lines = lines; OldUsPerLine = oldUs; NewUsPerLine = newUs;
            }
        }

        /// <summary>Replicates MelonLogger's writer: FileStream with BufferSize 0, StreamWriter AutoFlush, char buffer 1 (old) or 4096 (new).</summary>
        public static LogWriterResult LogWriter(string directory, int lineLength, int lines)
        {
            var line = new string('x', lineLength);
            double Run(int bufferSize)
            {
                var path = Path.Combine(directory, $"bench_{bufferSize}_{lineLength}.log");
                using var stream = File.Open(path, new FileStreamOptions { Access = FileAccess.ReadWrite, BufferSize = 0, Mode = FileMode.Create, Share = FileShare.ReadWrite });
                using var writer = new StreamWriter(stream, Encoding.UTF8, bufferSize) { AutoFlush = true };
                for (var i = 0; i < 200; i++) writer.WriteLine(line);
                var sw = Stopwatch.StartNew();
                for (var i = 0; i < lines; i++) writer.WriteLine(line);
                sw.Stop();
                return sw.Elapsed.TotalMilliseconds * 1000.0 / lines;
            }
            // Interleave to reduce drift from filesystem caching.
            var oldA = Run(1); var newA = Run(4096); var oldB = Run(1); var newB = Run(4096);
            return new LogWriterResult(lineLength, lines, Math.Min(oldA, oldB), Math.Min(newA, newB));
        }

        /// <summary>Writes lines with the given buffer and returns nothing; used under strace to count write syscalls.</summary>
        public static void LogWriterForSyscallCount(string path, int bufferSize, int lineLength, int lines)
        {
            var line = new string('x', lineLength);
            using var stream = File.Open(path, new FileStreamOptions { Access = FileAccess.ReadWrite, BufferSize = 0, Mode = FileMode.Create, Share = FileShare.ReadWrite });
            using var writer = new StreamWriter(stream, Encoding.UTF8, bufferSize) { AutoFlush = true };
            for (var i = 0; i < lines; i++) writer.WriteLine(line);
        }
    }
}
