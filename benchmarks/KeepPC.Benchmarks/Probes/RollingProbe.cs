using System.Runtime.CompilerServices;
using KeepPC.Core;
using KeepPC.Monitor;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class RollingProbe
{
    private const int Hour = 3600;

    internal static Task RunAsync(ProbeRun run)
    {
        var clock = new HistoryClock();
        var history = new SampleHistory(MonitorFixture.Period, TimeSpan.FromHours(1), clock);
        var rows = MonitorFixture.Processes();
        LiveSample Frame(int second)
        {
            var processes = new ProcessLiveEntry[rows.Length];
            int shift = second / 11 % rows.Length;
            for (int i = 0; i < rows.Length; i++)
                processes[(i + shift) % rows.Length] = Current(rows[i], second);
            return MonitorFixture.Sample(second, processes);
        }

        long baseline = GC.GetTotalMemory(true);
        var retained = new List<long>();
        int[] pids = [17, 29, 311];
        for (int hour = 0; hour < 24; hour++)
        {
            run.Measure($"hour-{hour + 1}", () => clock.Advance(history, Hour, Frame));
            CheckHour(history, hour * Hour, rows, pids[hour % pids.Length]);
            retained.Add(GC.GetTotalMemory(true) - baseline);
        }
        clock.Seconds += Hour;
        var end = history.Read(new HistoryQuery(0, 1, 0), latestOnly: true);
        Require(end.Samples.Count == 0 && end.LatestProcesses == null && end.OldestAvailableSequence == 24 * Hour + 1,
            "После истечения окна остались данные.");
        run.Record("dataset", new
        {
            Samples = end.LastSequence,
            ProcessCount = rows.Length,
            RetainedManagedBytes = retained,
            AfterExpiryBytes = GC.GetTotalMemory(true) - baseline
        });
        GC.KeepAlive(history);
        return Task.CompletedTask;
    }

    private static ProcessLiveEntry Current(ProcessLiveEntry row, int second)
    {
        int pid = row.Pid;
        int phase = (second - 1) / Hour % 6;
        return row with
        {
            StartedAtUtc = pid % 29 == 0 ? null : DateTimeOffset.UnixEpoch.AddSeconds(pid % 17 == 0 ? second / 43 * 43 : 0),
            WorkingSetMb = pid + second % 400 / 10d,
            PrivateMemoryMb = (pid * 3 + second % 500) / 10d + (pid == 17 && phase == 3 ? 0.001 : 0),
            CpuPct = phase == 1 || pid % 5 == 1 ? (second + pid) % 9 / 100d : 0
        };
    }

    // Drop the materialized report before measuring retained history.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckHour(SampleHistory history, int start, ProcessLiveEntry[] rows, int pid)
    {
        var report = history.Read(new HistoryQuery(0, 1, pid));
        Require(report.OldestAvailableSequence == start + 1 && report.LastSequence == start + Hour &&
            report.Samples.Count == Hour, "Неверные границы часового окна.");
        for (int i = 0; i < Hour; i++)
        {
            int second = start + i + 1;
            var point = report.Samples[i];
            Require(point.Sequence == second && point.ProcessCount == rows.Length &&
                point.CapturedAtUtc == DateTimeOffset.UnixEpoch.AddSeconds(second) &&
                point.TopMemory.Single() == Current(rows[pid - 1], second), $"Потеряны данные за секунду {second}.");
        }
    }
}
