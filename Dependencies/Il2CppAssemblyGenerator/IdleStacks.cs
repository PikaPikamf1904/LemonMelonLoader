using System;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace MelonLoader.Il2CppAssemblyGenerator;

/// <summary>
/// Makes a large object graph collectable on Mono, which scans thread stacks conservatively: any stale pointer left in the
/// frames of an idle thread keeps the object it points to, and with it the whole graph, alive. Pool workers and the
/// finalizer thread go idle right on top of the work they just did, so they usually hold such pointers.
/// </summary>
internal static class IdleStacks
{
    private const int ScrubBytes = 128 * 1024;
    private const int MaxRounds = 10;

    /// <summary>
    /// Runs the work on a thread of its own, whose stack goes away with it, and then collects what the work was about.
    /// </summary>
    internal static void Run(string name, Action<WeakReference> work)
    {
        ExceptionDispatchInfo error = null;
        WeakReference target = new(null);
        var worker = new Thread(() =>
        {
            try { work(target); }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
        }, 64 << 20) { Name = name };
        worker.Start();
        worker.Join();
        CollectUntilReleased(target);
        error?.Throw();
    }

    /// <summary>
    /// Overwrites the unused stack of the pool workers, the finalizer thread and the caller, and collects, until the
    /// target is gone. Gives up after a few seconds: that costs memory, nothing else.
    /// </summary>
    internal static void CollectUntilReleased(WeakReference target)
    {
        for (int i = 0; i < MaxRounds && target.IsAlive; i++)
        {
            ScrubWorkers();
            CreateGarbageWithFinalizer();
            Scrub();
            GC.Collect();
            GC.WaitForPendingFinalizers(); // also lets go of what only waited for its own finalizer
        }
        GC.Collect();
    }

    private static void ScrubWorkers()
    {
        int count = ThreadPool.ThreadCount;
        if (count == 0)
            return;

        // Every worker waits for the others, so that each one takes exactly one item. The limits only matter when the pool
        // is busy with something else or just retired a worker; the scrub is then incomplete, which costs memory only.
        var arrived = new CountdownEvent(count);
        var finished = new CountdownEvent(count);
        for (int i = 0; i < count; i++)
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                Scrub();
                arrived.Signal();
                arrived.Wait(100);
                finished.Signal();
            }, null);
        }
        finished.Wait(500);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CreateGarbageWithFinalizer() => _ = new ScrubsWhenFinalized();

    private sealed class ScrubsWhenFinalized
    {
        ~ScrubsWhenFinalized() => Scrub();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Scrub()
    {
        Span<byte> unused = stackalloc byte[ScrubBytes];
        unused.Clear();
        Consume(unused);
    }

    // Keeps the JIT from dropping the write to memory that is never read.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Consume(Span<byte> memory) => Volatile.Write(ref memory[0], 0);
}
