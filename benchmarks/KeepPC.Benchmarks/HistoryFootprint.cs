using System.Runtime.CompilerServices;
using KeepPC.Monitor;

namespace KeepPC.Benchmarks;

internal static class HistoryFootprint
{
    internal static long Measure(Func<SampleHistory> capture)
    {
        long live = WithHistory(capture, out var owner);
        long released = live - GC.GetTotalMemory(forceFullCollection: true);
        // Keep the input and the reporting objects rooted on both sides of the comparison.
        GC.KeepAlive(capture);
        if (owner.IsAlive || released <= 0)
            throw new InvalidOperationException("Не удалось измерить освобождение памяти истории.");
        return released;
    }

    // Exit the frame that owns the only strong reference before the second collection.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long WithHistory(Func<SampleHistory> capture, out WeakReference owner)
    {
        var history = capture();
        owner = new WeakReference(history);
        long live = GC.GetTotalMemory(forceFullCollection: true);
        GC.KeepAlive(history);
        return live;
    }
}
