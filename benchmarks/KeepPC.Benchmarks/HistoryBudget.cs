using System.Diagnostics;
using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Benchmarks;

internal static class HistoryBudget
{
    private const int BatchSize = 400;
    private const int Batches = 9;
    private const double MaxMicroseconds = 200;
    private const int MaxAllocatedBytes = 120 * 1024;
    private const long MaxRetainedBytes = 150L * 1024 * 1024;
    private static readonly TimeSpan Period = TimeSpan.FromSeconds(1);

    private sealed class Clock : TimeProvider
    {
        public int Seconds { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    public static int Check()
    {
        var clock = new Clock();
        var cpu = new CpuSummary(20, 25, 4900, 32);
        var processes = Enumerable.Range(1, 330).Select(pid =>
            new ProcessLiveEntry(pid, 0, $"app-{pid}", "", true, 0, pid, pid, 100, 4, pid, pid, 0, 0)
            {
                StartedAtUtc = DateTimeOffset.UnixEpoch,
                HasCpuRate = true,
                HasReadRate = true,
                HasWriteRate = true
            }).ToArray();

        void AppendBatch(SampleHistory target)
        {
            for (int i = 0; i < BatchSize; i++)
            {
                var rows = new ProcessLiveEntry[processes.Length];
                for (int j = 0; j < rows.Length; j++)
                    rows[j] = processes[j] with { WorkingSetMb = j + clock.Seconds };
                target.Append(new LiveSample(DateTimeOffset.UnixEpoch.AddSeconds(clock.Seconds), Period, cpu,
                    new(64, 32, 32, 80, 35, null, null), [], rows, null, null));
                clock.Seconds++;
            }
        }

        AppendBatch(new SampleHistory(Period, TimeSpan.FromHours(1), clock));
        clock.Seconds = 0;
        var times = new double[Batches];
        long baseline = GC.GetTotalMemory(true);
        var history = new SampleHistory(Period, TimeSpan.FromHours(1), clock);
        long startBytes = GC.GetAllocatedBytesForCurrentThread();
        for (int batch = 0; batch < Batches; batch++)
        {
            long start = Stopwatch.GetTimestamp();
            AppendBatch(history);
            times[batch] = Stopwatch.GetElapsedTime(start).TotalMicroseconds / BatchSize;
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - startBytes;
        long retained = GC.GetTotalMemory(true) - baseline;
        clock.Seconds--;
        var report = history.Read(new HistoryQuery(0, 1, 1));
        if (report.Samples.Count != Batches * BatchSize || report.Samples.Any(s => s.ProcessCount != processes.Length))
            throw new InvalidOperationException("Incomplete history.");
        Array.Sort(times);
        bool passed = Within("Median batch time per sample (us)", times[Batches / 2], MaxMicroseconds)
            & Within("Allocated per sample (bytes)", (double)allocated / (Batches * BatchSize), MaxAllocatedBytes)
            & Within("Retained per hour (MiB)", retained / 1048576d, MaxRetainedBytes / 1048576d);
        return passed ? 0 : 1;
    }

    private static bool Within(string metric, double value, double limit)
    {
        bool pass = value > 0 && value <= limit;
        Console.WriteLine($"{metric}: {value:F2} / {limit:F2} {(pass ? "PASS" : "FAIL")}");
        return pass;
    }
}
