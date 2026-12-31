using System.Diagnostics;
using KeepPC.Monitor;
using static KeepPC.Benchmarks.Probes.ProbeRun;

namespace KeepPC.Benchmarks.Probes;

internal static class UsageProbe
{
    internal static Task RunAsync(ProbeRun run)
    {
        foreach (int count in new[] { 330, 520 })
        {
            var rows = MonitorFixture.Processes(count).Select(row => row with
            {
                SessionId = 1,
                Pid = row.Pid + 10,
                Name = $"app-{row.Pid % 100}"
            }).ToArray();
            var folder = Directory.CreateTempSubdirectory("KeepPC-usage-");
            try
            {
                using var store = new UsageStore(folder.FullName);
                store.Open();
                void Measure(bool enabled, int pass)
                {
                    var clock = new HistoryClock();
                    var history = new SampleHistory(MonitorFixture.Period, TimeSpan.FromMinutes(15), clock);
                    int resolved = 0;
                    var usage = enabled ? new UsageHistory(history.SessionId, 1, MonitorFixture.Period,
                        TimeSpan.FromMinutes(15), (pid, _) => { resolved++; return ((pid - 10) % 100).ToString("X64"); }) : null;
                    using var process = Process.GetCurrentProcess();
                    long before = GC.GetTotalMemory(true);
                    var cpu = process.TotalProcessorTime;
                    var timer = new ThreadTimer();
                    long bytes = 0;
                    int writes = 0;
                    var start = DateTimeOffset.UnixEpoch.AddDays(1).ToLocalTime().Date.AddHours(10);
                    for (int i = 0; i <= 3600; i++)
                    {
                        clock.Seconds = i;
                        var sample = MonitorFixture.Sample(i, rows);
                        history.Append(sample);
                        if (usage == null) continue;
                        usage.Append(rows, new DateTimeOffset(start.AddSeconds(i)), history.LastSequence,
                            new(i * 1000L, i * TimeSpan.TicksPerSecond, 11, []));
                        if (i == 0 || i % 60 != 0) continue;
                        foreach (var date in usage.Dirty)
                        {
                            store.Write(date, usage.Days[date]);
                            bytes += folder.GetFiles("usage-*.json").Single().Length;
                            writes++;
                        }
                        usage.Dirty.Clear();
                    }
                    var cost = timer.Read();
                    process.Refresh();
                    var cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds;
                    long retained = GC.GetTotalMemory(true) - before;
                    var summary = usage?.Read(UsagePeriod.All, DateOnly.FromDateTime(start));
                    Require(history.LastSequence == 3601 && (!enabled || resolved == count && writes == 60 &&
                        summary?.Rows.Length == 100 && summary.Rows.All(row =>
                            row.Total == TimeSpan.FromHours(1) && row.Intervals.Length == 1)), "Неверные итоги за час.");
                    if (pass > 0) run.Record($"rows-{count}-{pass}", new
                    {
                        Enabled = enabled,
                        cost.ElapsedMs,
                        cost.ThreadBytes,
                        CpuMs = cpuMs,
                        Retained = retained,
                        Writes = writes,
                        FileBytes = bytes,
                        Resolved = resolved
                    });
                    GC.KeepAlive(history);
                    GC.KeepAlive(usage);
                }
                Measure(true, 0);
                Measure(false, 1);
                Measure(true, 2);
                Measure(true, 3);
                Measure(false, 4);
            }
            finally { folder.Delete(true); }
        }
        return Task.CompletedTask;
    }
}
