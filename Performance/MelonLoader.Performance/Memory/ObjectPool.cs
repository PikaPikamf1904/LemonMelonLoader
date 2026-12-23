using System;

namespace MelonLoader.Performance.Memory
{
    /// <summary>
    /// Array-backed pool for reference types. Rent/Return are O(1) and allocation-free once warm.
    /// Not thread-safe: use one pool per thread or guard it externally.
    /// </summary>
    public sealed class ObjectPool<T> where T : class
    {
        private readonly Func<T> factory;
        private readonly Action<T> onReturn;
        private readonly T[] items;
        private int count;

        public ObjectPool(Func<T> factory, int maxRetained = 256, Action<T> onReturn = null)
        {
            if (maxRetained < 1)
                throw new ArgumentOutOfRangeException(nameof(maxRetained));
            this.factory = factory ?? throw new ArgumentNullException(nameof(factory));
            this.onReturn = onReturn;
            items = new T[maxRetained];
        }

        public int Retained => count;
        public long Created { get; private set; }

        public T Rent()
        {
            if (count > 0)
            {
                var item = items[--count];
                items[count] = null;
                return item;
            }
            Created++;
            return factory();
        }

        /// <summary>Returns an item. Items beyond the retention limit are dropped for the GC.</summary>
        public void Return(T item)
        {
            if (item == null)
                return;
            onReturn?.Invoke(item);
            if (count < items.Length)
                items[count++] = item;
        }

        public void Prewarm(int amount)
        {
            amount = Math.Min(amount, items.Length);
            while (count < amount)
            {
                Created++;
                items[count++] = factory();
            }
        }
    }
}
