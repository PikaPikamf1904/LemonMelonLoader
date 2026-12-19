namespace MelonLoader.Performance.Interop
{
    /// <summary>Same values as android.os.PowerManager THERMAL_STATUS_* (API 29+).</summary>
    public enum ThermalStatus
    {
        Unknown = -1,
        None = 0,
        Light = 1,
        Moderate = 2,
        Severe = 3,
        Critical = 4,
        Emergency = 5,
        Shutdown = 6,
    }

    /// <summary>
    /// Source of device thermal state. The library has no JNI dependency; a LemonLoader mod supplies an
    /// implementation (see Performance/Examples/PerformanceMonitorMod for a JNI-based one using
    /// PowerManager.getCurrentThermalStatus and getThermalHeadroom).
    /// </summary>
    public interface IThermalSource
    {
        ThermalStatus GetStatus();

        /// <summary>
        /// Android's thermal headroom forecast (1.0 = throttling threshold) for the given horizon, or NaN when
        /// unavailable. Android rate-limits this call (about once per second); implementations should cache.
        /// </summary>
        float GetHeadroom(int forecastSeconds);
    }

    /// <summary>Thermal source for hosts without thermal data (desktop tests, older Android).</summary>
    public sealed class NullThermalSource : IThermalSource
    {
        public static readonly NullThermalSource Instance = new();
        public ThermalStatus GetStatus() => ThermalStatus.Unknown;
        public float GetHeadroom(int forecastSeconds) => float.NaN;
    }

    /// <summary>Thermal source whose values are set by code, for tests and replaying recorded traces.</summary>
    public sealed class ManualThermalSource : IThermalSource
    {
        public ThermalStatus Status { get; set; } = ThermalStatus.None;
        public float Headroom { get; set; } = float.NaN;
        public ThermalStatus GetStatus() => Status;
        public float GetHeadroom(int forecastSeconds) => Headroom;
    }
}
