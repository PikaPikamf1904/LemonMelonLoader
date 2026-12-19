using System;
using MelonLoader.Performance.Interop;
using MelonLoader.Performance.Memory;

namespace MelonLoader.Performance.Scheduling
{
    /// <summary>
    /// Turns frame-time, thermal and memory signals into a workload scale in [MinScale, 1] that a mod can apply to
    /// optional work (effects density, AI update rate, query radius, and so on). It never changes game logic itself.
    /// <para>Policy: the scale drops quickly when the p95 frame time is over budget or the device is hot or short on
    /// memory, and recovers slowly after <see cref="RecoveryEvaluations"/> consecutive healthy evaluations. The output
    /// depends only on the inputs, so it can be tested and replayed deterministically.</para>
    /// </summary>
    public sealed class AdaptiveWorkloadGovernor
    {
        private int healthyStreak;

        public AdaptiveWorkloadGovernor(double targetFrameMs, double minScale = 0.25)
        {
            if (!(targetFrameMs > 0))
                throw new ArgumentOutOfRangeException(nameof(targetFrameMs));
            if (!(minScale > 0 && minScale <= 1))
                throw new ArgumentOutOfRangeException(nameof(minScale));
            TargetFrameMs = targetFrameMs;
            MinScale = minScale;
        }

        public double TargetFrameMs { get; }
        public double MinScale { get; }
        public double Scale { get; private set; } = 1.0;

        /// <summary>Multiplier applied when over budget (default 0.85).</summary>
        public double DecreaseFactor { get; set; } = 0.85;

        /// <summary>Amount added per recovery step (default 0.05).</summary>
        public double IncreaseStep { get; set; } = 0.05;

        /// <summary>Healthy evaluations needed before each recovery step (default 3).</summary>
        public int RecoveryEvaluations { get; set; } = 3;

        /// <summary>p95 must be below TargetFrameMs * this to count as healthy (default 0.9, a hysteresis band).</summary>
        public double HealthyHeadroom { get; set; } = 0.9;

        /// <summary>Updates and returns the scale. Call at a low rate, e.g. once per FrameTimeTracker window or second.</summary>
        public double Evaluate(double p95FrameMs, ThermalStatus thermal = ThermalStatus.Unknown, MemoryPressureLevel memory = MemoryPressureLevel.Unknown)
        {
            var ceiling = CeilingFor(thermal, memory);
            var overBudget = !double.IsNaN(p95FrameMs) && p95FrameMs > TargetFrameMs;
            var healthy = !double.IsNaN(p95FrameMs) && p95FrameMs < TargetFrameMs * HealthyHeadroom;

            if (overBudget)
            {
                Scale *= DecreaseFactor;
                healthyStreak = 0;
            }
            else if (healthy)
            {
                if (++healthyStreak >= RecoveryEvaluations)
                {
                    Scale += IncreaseStep;
                    healthyStreak = 0;
                }
            }
            else
                healthyStreak = 0;

            Scale = Math.Max(MinScale, Math.Min(Scale, ceiling));
            return Scale;
        }

        public void Reset()
        {
            Scale = 1.0;
            healthyStreak = 0;
        }

        /// <summary>Upper bound imposed by thermal and memory state, never below MinScale.</summary>
        public double CeilingFor(ThermalStatus thermal, MemoryPressureLevel memory)
        {
            var t = thermal switch
            {
                ThermalStatus.Moderate => 0.85,
                ThermalStatus.Severe => 0.6,
                ThermalStatus.Critical or ThermalStatus.Emergency or ThermalStatus.Shutdown => 0.4,
                _ => 1.0,
            };
            var m = memory switch
            {
                MemoryPressureLevel.High => 0.75,
                MemoryPressureLevel.Critical => 0.5,
                _ => 1.0,
            };
            return Math.Max(MinScale, Math.Min(t, m));
        }
    }
}
