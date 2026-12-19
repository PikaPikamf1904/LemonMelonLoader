using System;
using System.Collections.Generic;

namespace MelonLoader.Performance.Configuration
{
    /// <summary>
    /// Settings for the optional performance modules. Every module is off unless enabled, so referencing the
    /// library changes nothing by itself. A mod maps these from MelonPreferences (see the example mod).
    /// </summary>
    public sealed class PerformanceSettings
    {
        public bool FrameTimeTracking { get; set; }
        public int FrameTimeWindow { get; set; } = 600;

        public bool GcTelemetry { get; set; }
        public double TelemetryIntervalSeconds { get; set; } = 1.0;

        public bool ThermalMonitoring { get; set; }

        public bool AdaptiveWorkload { get; set; }
        public double TargetFrameMs { get; set; } = 1000.0 / 60.0;
        public double MinWorkloadScale { get; set; } = 0.25;

        public bool ProfileMarkers { get; set; }

        /// <summary>Returns a list of problems; empty when the settings are usable.</summary>
        public IReadOnlyList<string> Validate()
        {
            var errors = new List<string>();
            if (FrameTimeWindow < 1 || FrameTimeWindow > 100_000)
                errors.Add($"{nameof(FrameTimeWindow)} must be 1..100000 (was {FrameTimeWindow}).");
            if (!(TelemetryIntervalSeconds >= 0.05 && TelemetryIntervalSeconds <= 3600))
                errors.Add($"{nameof(TelemetryIntervalSeconds)} must be 0.05..3600 (was {TelemetryIntervalSeconds}).");
            if (!(TargetFrameMs > 0 && TargetFrameMs <= 1000))
                errors.Add($"{nameof(TargetFrameMs)} must be in (0, 1000] (was {TargetFrameMs}).");
            if (!(MinWorkloadScale > 0 && MinWorkloadScale <= 1))
                errors.Add($"{nameof(MinWorkloadScale)} must be in (0, 1] (was {MinWorkloadScale}).");
            return errors;
        }

        public void ThrowIfInvalid()
        {
            var errors = Validate();
            if (errors.Count > 0)
                throw new ArgumentException(string.Join(" ", errors));
        }
    }
}
