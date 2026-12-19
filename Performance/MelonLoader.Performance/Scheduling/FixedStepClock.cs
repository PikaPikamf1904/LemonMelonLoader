using System;

namespace MelonLoader.Performance.Scheduling
{
    /// <summary>
    /// Fixed-timestep accumulator for deterministic simulation. Given the same sequence of frame deltas it always
    /// produces the same number of steps, independent of how fast each step runs. <see cref="MaxStepsPerFrame"/>
    /// caps catch-up work (the "spiral of death"); dropped time is counted in <see cref="DroppedSeconds"/>.
    /// </summary>
    public sealed class FixedStepClock
    {
        private double accumulator;

        public FixedStepClock(double stepSeconds, int maxStepsPerFrame = 5)
        {
            if (!(stepSeconds > 0))
                throw new ArgumentOutOfRangeException(nameof(stepSeconds));
            if (maxStepsPerFrame < 1)
                throw new ArgumentOutOfRangeException(nameof(maxStepsPerFrame));
            StepSeconds = stepSeconds;
            MaxStepsPerFrame = maxStepsPerFrame;
        }

        public double StepSeconds { get; }
        public int MaxStepsPerFrame { get; }
        public long TotalSteps { get; private set; }
        public double DroppedSeconds { get; private set; }

        /// <summary>Fraction of a step left in the accumulator, for render interpolation (0..1).</summary>
        public double Alpha => accumulator / StepSeconds;

        /// <summary>Adds a frame's elapsed time and returns how many fixed steps to run now.</summary>
        public int Advance(double deltaSeconds)
        {
            if (deltaSeconds > 0)
                accumulator += deltaSeconds;

            var steps = (int)Math.Min(MaxStepsPerFrame, Math.Floor(accumulator / StepSeconds));
            accumulator -= steps * StepSeconds;

            if (accumulator >= StepSeconds)
            {
                // Over the cap: keep only the partial step, record the rest as dropped.
                var keep = accumulator % StepSeconds;
                DroppedSeconds += accumulator - keep;
                accumulator = keep;
            }

            TotalSteps += steps;
            return steps;
        }

        public void Reset()
        {
            accumulator = 0;
            TotalSteps = 0;
            DroppedSeconds = 0;
        }
    }
}
