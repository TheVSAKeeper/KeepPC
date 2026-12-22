using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace KeepPC.Benchmarks.Probes;

internal static class ProbeTimeline
{
    internal readonly record struct Collection(long Index, long HeapBytes, long FragmentedBytes)
    {
        public long ObjectBytes => HeapBytes - FragmentedBytes;
    }

    // Both kinds keep returning their last completed collection. Never count the same one twice.
    private static Collection? LatestFull()
    {
        var blocking = GC.GetGCMemoryInfo(GCKind.FullBlocking);
        var background = GC.GetGCMemoryInfo(GCKind.Background);
        var info = blocking.Index > background.Index ? blocking : background;
        return info.Index == 0 ? null : new Collection(info.Index, info.HeapSizeBytes, info.FragmentedBytes);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetGuiResources(nint process, uint flags);

    internal static uint? Resources(Process process, uint flags)
    {
        uint count = GetGuiResources(process.Handle, flags);
        return count == 0 && Marshal.GetLastPInvokeError() != 0 ? null : count;
    }

    internal static async Task RecordAsync(ProbeRun run, Func<ProbeRun, Task> check)
    {
        using var output = new StreamWriter(run.FileName("timeline.jsonl")) { AutoFlush = true };
        using var process = Process.GetCurrentProcess();
        using var timer = new PeriodicTimer(MonitorFixture.Period);
        var elapsed = new ProcessTimer(process);
        int points = 0;
        long peakPrivate = 0, peakWorkingSet = 0;
        long? firstCommitted = null, lastCommitted = null;
        Collection? firstFull = null, lastFull = null;
        long initialIndex = LatestFull()?.Index ?? 0;
        int observed = 0;
        double previous = 0;

        void Record()
        {
            var cost = elapsed.Read();
            if (cost.ElapsedSeconds <= previous) return;
            previous = cost.ElapsedSeconds;
            points++;
            peakPrivate = Math.Max(peakPrivate, cost.PrivateBytes);
            peakWorkingSet = Math.Max(peakWorkingSet, process.WorkingSet64);
            var info = GC.GetGCMemoryInfo();
            long? committed = info.Index == 0 ? null : info.TotalCommittedBytes;
            firstCommitted ??= committed;
            lastCommitted = committed;
            Collection? full = LatestFull();
            if (full is { } current && current.Index > (lastFull?.Index ?? initialIndex))
            {
                firstFull ??= current;
                lastFull = current;
                observed++;
            }
            output.WriteLine(JsonSerializer.Serialize(new
            {
                cost.ElapsedSeconds,
                cost.CpuMs,
                cost.AllocatedBytes,
                cost.PrivateBytes,
                WorkingSetBytes = process.WorkingSet64,
                Handles = process.HandleCount,
                GdiObjects = Resources(process, 0),
                UserObjects = Resources(process, 1),
                ManagedBytes = GC.GetTotalMemory(forceFullCollection: false),
                CommittedBytes = committed,
                FullCollection = lastFull,
                Gen0 = GC.CollectionCount(0),
                Gen1 = GC.CollectionCount(1),
                Gen2 = GC.CollectionCount(2),
                PauseMs = GC.GetTotalPauseDuration().TotalMilliseconds,
                run.Activity
            }));
        }

        async Task PollAsync()
        {
            while (await timer.WaitForNextTickAsync().ConfigureAwait(false)) Record();
        }

        Record();
        var polling = PollAsync();
        try { await check(run); }
        finally
        {
            timer.Dispose();
            await polling;
            Record();
            run.Record("timeline", new
            {
                Points = points, PeakPrivateBytes = peakPrivate, PeakWorkingSetBytes = peakWorkingSet,
                FirstCommittedBytes = firstCommitted, LastCommittedBytes = lastCommitted,
                ObservedFullCollections = observed, FirstFull = firstFull, LastFull = lastFull
            });
        }
    }
}
