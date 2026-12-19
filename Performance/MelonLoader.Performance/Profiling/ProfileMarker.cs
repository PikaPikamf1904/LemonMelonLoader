using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace MelonLoader.Performance.Profiling
{
    /// <summary>
    /// A named timing accumulator. <c>using (marker.Auto()) { ... }</c> records elapsed time with two
    /// <see cref="Stopwatch.GetTimestamp"/> calls and no allocation. Totals use Interlocked, so markers may be
    /// hit from several threads. When <see cref="Enabled"/> is false the scope costs one branch.
    /// </summary>
    public sealed class ProfileMarker
    {
        private long totalTicks;
        private long calls;
        private long maxTicks;

        public ProfileMarker(string name) => Name = name ?? throw new ArgumentNullException(nameof(name));

        public string Name { get; }

        /// <summary>Global switch for all markers.</summary>
        public static bool Enabled { get; set; } = true;

        public long Calls => Interlocked.Read(ref calls);
        public double TotalMs => Interlocked.Read(ref totalTicks) * 1000.0 / Stopwatch.Frequency;
        public double MaxMs => Interlocked.Read(ref maxTicks) * 1000.0 / Stopwatch.Frequency;
        public double AverageMs => Calls == 0 ? 0 : TotalMs / Calls;

        public Scope Auto() => new Scope(Enabled ? this : null);

        public void Record(long elapsedTicks)
        {
            Interlocked.Add(ref totalTicks, elapsedTicks);
            Interlocked.Increment(ref calls);
            long seen;
            while (elapsedTicks > (seen = Interlocked.Read(ref maxTicks)))
            {
                if (Interlocked.CompareExchange(ref maxTicks, elapsedTicks, seen) == seen)
                    break;
            }
        }

        public void Reset()
        {
            Interlocked.Exchange(ref totalTicks, 0);
            Interlocked.Exchange(ref calls, 0);
            Interlocked.Exchange(ref maxTicks, 0);
        }

        public override string ToString() => $"{Name}: calls={Calls} total={TotalMs:F3}ms avg={AverageMs:F4}ms max={MaxMs:F3}ms";

        public readonly struct Scope : IDisposable
        {
            private readonly ProfileMarker marker;
            private readonly long start;

            internal Scope(ProfileMarker marker)
            {
                this.marker = marker;
                start = marker == null ? 0 : Stopwatch.GetTimestamp();
            }

            public void Dispose() => marker?.Record(Stopwatch.GetTimestamp() - start);
        }
    }

    /// <summary>Registry so markers created by different mods can be reported together.</summary>
    public static class ProfileMarkers
    {
        private static readonly Dictionary<string, ProfileMarker> markers = new();

        public static ProfileMarker Get(string name)
        {
            lock (markers)
            {
                if (!markers.TryGetValue(name, out var marker))
                    markers[name] = marker = new ProfileMarker(name);
                return marker;
            }
        }

        /// <summary>Copies the registered markers into <paramref name="destination"/> (cleared first).</summary>
        public static void CopyTo(List<ProfileMarker> destination)
        {
            destination.Clear();
            lock (markers)
                destination.AddRange(markers.Values);
        }

        public static void ResetAll()
        {
            lock (markers)
            {
                foreach (var marker in markers.Values)
                    marker.Reset();
            }
        }
    }
}
