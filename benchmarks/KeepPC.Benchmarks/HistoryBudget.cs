using System.Diagnostics;
using System.Runtime.CompilerServices;
using KeepPC.Core;
using KeepPC.Monitor;

namespace KeepPC.Benchmarks;

internal static class HistoryBudget
{
    private const int BatchSize = 400;
    private const int Batches = 9;
    private const int GpuProcesses = 36;
    private const int CpuProcesses = 11;
    private const int CpuAndIoProcesses = 8;
    private const double MaxMicroseconds = 200;
    private const int MaxAllocatedBytes = 120 * 1024;
    private const long MaxRetainedBytes = 150L * 1024 * 1024;
    private static readonly TimeSpan Period = TimeSpan.FromSeconds(1);

    public static int Check() => Run(changingCpu: false) & Run(changingCpu: true) ? 0 : 1;

    private static bool Run(bool changingCpu)
    {
        Console.WriteLine(changingCpu ? "Changing CPU rates" : "Steady CPU rates");
        var clock = new HistoryClock();
        var cpu = new CpuSummary(20, 25, 4900, 32);
        var devices = new DeviceActivity([], [new("card", 45, null)])
        {
            Traffic = new(NetworkSource.Events, NetworkTraffic.Idle)
        };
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
                {
                    ProcessGpu? gpu = null;
                    if (j < GpuProcesses)
                    {
                        int slot = (j + clock.Seconds) % 12;
                        double busy = slot == 0 ? 45 : 0;
                        gpu = new ProcessGpu(busy, $"GPU 0 · {(j % 2 == 0 ? "3D" : "Copy")}")
                        {
                            Adapters = new() { ["card"] = busy }
                        };
                    }
                    var traffic = j switch
                    {
                        0 => new NetworkTraffic(clock.Seconds * 6, 600, NetworkRole.AutomaticRelay),
                        1 or 2 or 3 => new NetworkTraffic(clock.Seconds * j, 100 * j),
                        _ => NetworkTraffic.Idle
                    };
                    // Memory is stored separately. Only CPU changes in the shared counters of three rows.
                    int index = j - GpuProcesses;
                    bool active = changingCpu && index is >= 0 and < CpuProcesses;
                    var process = processes[j];
                    rows[j] = process with
                    {
                        WorkingSetMb = j + clock.Seconds,
                        CpuPct = active ? ((index + clock.Seconds) % CpuProcesses + 1) / 10d : process.CpuPct,
                        ReadKbPerSec = active && index < CpuAndIoProcesses
                            ? process.ReadKbPerSec + clock.Seconds % 2 : process.ReadKbPerSec,
                        Gpu = gpu,
                        Traffic = traffic
                    };
                }
                target.Append(new LiveSample(DateTimeOffset.UnixEpoch.AddSeconds(clock.Seconds), Period, cpu,
                    new(64, 32, 32, 80, 35, null, null), [], rows, null, null)
                { Devices = devices });
                clock.Seconds++;
            }
        }

        AppendBatch(new SampleHistory(Period, TimeSpan.FromHours(1), clock));
        clock.Seconds = 0;
        var times = new double[Batches];
        Action<SampleHistory> append = AppendBatch;
        var (allocated, withHistory) = Measure(clock, append, times, processes.Length, changingCpu);
        long retained = withHistory - GC.GetTotalMemory(true);
        GC.KeepAlive(append);
        Array.Sort(times);
        return Within("Median batch time per sample (us)", times[Batches / 2], MaxMicroseconds)
            & Within("Allocated per sample (bytes)", (double)allocated / (Batches * BatchSize), MaxAllocatedBytes)
            & Within("Retained per hour (MiB)", retained / 1048576d, MaxRetainedBytes / 1048576d);
    }

    // The history must lose its last root between the two heap readings. Only the input and clock stay alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (long Allocated, long WithHistory) Measure(HistoryClock clock, Action<SampleHistory> appendBatch,
        double[] times, int processCount, bool changingCpu)
    {
        GC.Collect();
        var history = new SampleHistory(Period, TimeSpan.FromHours(1), clock);
        long startBytes = GC.GetAllocatedBytesForCurrentThread();
        for (int batch = 0; batch < Batches; batch++)
        {
            long start = Stopwatch.GetTimestamp();
            appendBatch(history);
            times[batch] = Stopwatch.GetElapsedTime(start).TotalMicroseconds / BatchSize;
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - startBytes;
        clock.Seconds--;
        Validate(history, processCount, changingCpu);
        long withHistory = GC.GetTotalMemory(true);
        GC.KeepAlive(history);
        return (allocated, withHistory);
    }

    // Keep temporary rankings out of the memory measurement.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Validate(SampleHistory history, int processCount, bool changingCpu)
    {
        var report = history.Read(new HistoryQuery(0, 3, 0));
        if (report.Samples.Count != Batches * BatchSize || report.Samples.Any(s => s.ProcessCount != processCount))
            throw new InvalidOperationException("Incomplete history.");
        if (report.Samples.Any(s => s.TopGraphics["card"].Length != 3 ||
            s.TopGraphics["card"].Any(p => p.Gpu?.Busy != 45 || (p.Pid - 1 + s.Sequence - 1) % 12 != 0)))
            throw new InvalidOperationException("Incorrect GPU history.");
        if (report.Samples.Any(p => p.TopNetwork.Count != 3 || p.NetworkProcesses.Count != 4 ||
            p.TopNetwork.Any(row => row.Traffic?.IsRelay != false)))
            throw new InvalidOperationException("Incorrect network history.");
        if (changingCpu && report.Samples.Any(p => !HasExpectedCpuLeaders(p)))
            throw new InvalidOperationException("Incorrect CPU history.");
    }

    private static bool HasExpectedCpuLeaders(HistoryPoint point)
    {
        if (point.TopCpu.Count != 3) return false;
        int shift = (int)((point.Sequence - 1) % CpuProcesses);
        for (int rank = 0; rank < point.TopCpu.Count; rank++)
        {
            int tenths = CpuProcesses - rank;
            int index = (tenths - 1 - shift + CpuProcesses) % CpuProcesses;
            var row = point.TopCpu[rank];
            int pid = GpuProcesses + index + 1;
            long read = pid + (index < CpuAndIoProcesses ? (point.Sequence - 1) % 2 : 0);
            if (row.Pid != pid || row.CpuRate != tenths / 10d || row.ReadRate != read) return false;
        }
        return true;
    }

    private static bool Within(string metric, double value, double limit)
    {
        bool pass = value > 0 && value <= limit;
        Console.WriteLine($"{metric}: {value:F2} / {limit:F2} {(pass ? "PASS" : "FAIL")}");
        return pass;
    }
}
