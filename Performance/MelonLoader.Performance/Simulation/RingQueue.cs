using System;

namespace MelonLoader.Performance.Simulation
{
    /// <summary>
    /// FIFO queue on a power-of-two circular buffer (mask instead of modulo), with <c>in</c>/<c>ref</c> access so large
    /// event structs are not copied more than needed. It never shrinks, so after warm-up an event loop that enqueues
    /// and drains every frame does not allocate. Not thread-safe.
    /// </summary>
    public sealed class RingQueue<T>
    {
        private T[] buffer;
        private int head;
        private int count;

        public RingQueue(int initialCapacity = 256)
        {
            buffer = new T[RoundUpPow2(Math.Max(initialCapacity, 4))];
        }

        public int Count => count;
        public int Capacity => buffer.Length;

        public void Enqueue(in T item)
        {
            if (count == buffer.Length)
                Grow();
            buffer[(head + count) & (buffer.Length - 1)] = item;
            count++;
        }

        public bool TryDequeue(out T item)
        {
            if (count == 0)
            {
                item = default;
                return false;
            }
            item = buffer[head];
            buffer[head] = default;
            head = (head + 1) & (buffer.Length - 1);
            count--;
            return true;
        }

        public ref T PeekRef()
        {
            if (count == 0)
                throw new InvalidOperationException("Queue is empty.");
            return ref buffer[head];
        }

        public void Clear()
        {
            if (count > 0)
                Array.Clear(buffer, 0, buffer.Length);
            head = 0;
            count = 0;
        }

        private void Grow()
        {
            var bigger = new T[buffer.Length * 2];
            for (var i = 0; i < count; i++)
                bigger[i] = buffer[(head + i) & (buffer.Length - 1)];
            buffer = bigger;
            head = 0;
        }

        private static int RoundUpPow2(int v)
        {
            v--;
            v |= v >> 1; v |= v >> 2; v |= v >> 4; v |= v >> 8; v |= v >> 16;
            return v + 1;
        }
    }
}
