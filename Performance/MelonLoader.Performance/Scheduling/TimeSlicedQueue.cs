using System;
using System.Diagnostics;
using MelonLoader.Performance.Simulation;

namespace MelonLoader.Performance.Scheduling
{
    /// <summary>A per-frame time budget measured with <see cref="Stopwatch.GetTimestamp"/>.</summary>
    public readonly struct FrameBudget
    {
        private readonly long deadline;

        private FrameBudget(long deadline) => this.deadline = deadline;

        public static FrameBudget StartNew(double milliseconds)
            => new FrameBudget(Stopwatch.GetTimestamp() + (long)(milliseconds * Stopwatch.Frequency / 1000.0));

        public bool HasTimeLeft => Stopwatch.GetTimestamp() < deadline;
    }

    /// <summary>Work item for <see cref="TimeSlicedQueue{T}"/>; implement on a struct to avoid boxing.</summary>
    public interface IWorkProcessor<T>
    {
        void Process(in T item);
    }

    /// <summary>
    /// Spreads deferred work across frames: <see cref="Run"/> processes queued items until the frame budget runs
    /// out, always processing at least <c>minItems</c> so the queue cannot starve. Items run in FIFO order, so
    /// the result is deterministic; only how many run per frame depends on timing. Not thread-safe.
    /// </summary>
    public sealed class TimeSlicedQueue<T>
    {
        private readonly RingQueue<T> queue;

        public TimeSlicedQueue(int initialCapacity = 256) => queue = new RingQueue<T>(initialCapacity);

        public int Pending => queue.Count;

        public void Enqueue(in T item) => queue.Enqueue(item);

        /// <summary>Returns the number of items processed. The budget is checked every <paramref name="checkInterval"/> items.</summary>
        public int Run<TProcessor>(ref TProcessor processor, double budgetMs, int minItems = 1, int checkInterval = 8)
            where TProcessor : struct, IWorkProcessor<T>
        {
            if (checkInterval < 1)
                throw new ArgumentOutOfRangeException(nameof(checkInterval));
            var budget = FrameBudget.StartNew(budgetMs);
            var done = 0;
            while (queue.TryDequeue(out var item))
            {
                processor.Process(item);
                done++;
                if (done >= minItems && done % checkInterval == 0 && !budget.HasTimeLeft)
                    break;
            }
            return done;
        }
    }
}
