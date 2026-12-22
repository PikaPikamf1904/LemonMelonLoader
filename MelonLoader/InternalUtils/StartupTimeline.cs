using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace MelonLoader.InternalUtils
{
    /// <summary>How long each part of the managed startup took. Logged as one line when the first frame arrives.</summary>
    internal static class StartupTimeline
    {
        private static readonly List<KeyValuePair<string, long>> Parts = new List<KeyValuePair<string, long>>();
        private static readonly Stopwatch Watch = Stopwatch.StartNew();
        private static long _last;

        /// <summary>Ends a part: the time since the previous call belongs to <paramref name="part"/>.</summary>
        internal static void Mark(string part)
        {
            long now = Watch.ElapsedMilliseconds;
            Parts.Add(new KeyValuePair<string, long>(part, now - _last));
            _last = now;
        }

        internal static string Report()
        {
            var text = new StringBuilder("[Startup] managed timeline (ms):");
            foreach (var part in Parts)
                text.Append(' ').Append(part.Key).Append('=').Append(part.Value.ToString(CultureInfo.InvariantCulture));
            text.Append(" total=").Append(_last.ToString(CultureInfo.InvariantCulture));
            Parts.Clear();
            return text.ToString();
        }
    }
}
