using System.Diagnostics;
using System.Text.Json;

namespace KeepPC.Benchmarks.Probes;

internal static class ProbeTimeline
{
    internal static async Task RecordAsync(ProbeRun run, Func<ProbeRun, Task> check)
    {
        using var output = new StreamWriter(run.FileName("timeline.jsonl")) { AutoFlush = true };
        using var process = Process.GetCurrentProcess();
        using var timer = new PeriodicTimer(MonitorFixture.Period);
        var elapsed = new ProcessTimer(process);
        int points = 0;
        long peakPrivate = 0, peakWorkingSet = 0;
        double previous = 0;

        void Record()
        {
            var cost = elapsed.Read();
            if (cost.ElapsedSeconds <= previous) return;
            previous = cost.ElapsedSeconds;
            points++;
            peakPrivate = Math.Max(peakPrivate, cost.PrivateBytes);
            peakWorkingSet = Math.Max(peakWorkingSet, process.WorkingSet64);
            output.WriteLine(JsonSerializer.Serialize(new
            {
                cost.ElapsedSeconds,
                cost.CpuMs,
                cost.AllocatedBytes,
                cost.PrivateBytes,
                WorkingSetBytes = process.WorkingSet64,
                Handles = process.HandleCount,
                ManagedBytes = GC.GetTotalMemory(forceFullCollection: false),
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
            run.Record("timeline", new { Points = points, PeakPrivateBytes = peakPrivate, PeakWorkingSetBytes = peakWorkingSet });
        }
    }
}
